using System.Reflection;

namespace StrataGraph.Engine.Core;

/// <summary>
/// Marks a <b>static</b> method as a node-registration factory. The method must have the signature
/// <c>static IEnumerable&lt;NodeType&gt; Name(ISet&lt;string&gt; existingIds, Type[] inputTypes, Type[] outputTypes)</c>:
/// An optional fourth <c>PortSpec[]</c> parameter supplies the actual input declarations,
/// including their editors. The three-parameter plugin contract remains valid.
/// Each factory is handed the ids already registered (so it can skip duplicates) and the data types currently in
/// use on the registered nodes' input and output ports, and it yields the node types it wants to add.
/// <see cref="NodeRegistration.Build"/> drives these across assemblies to a fixed point: a factory can
/// emit a node for a type that only becomes visible once another factory's node (or a singleton) puts
/// that type on a port, and the pass repeats until a full one adds nothing. This replaces the old
/// per-type <c>[NodeFactory]</c> mechanism and the hard-coded family lists with a single, fully
/// dynamic, reflection-driven protocol.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
public sealed class NodeRegistrationAttribute : Attribute { }

/// <summary>
/// Builds a <see cref="NodeRegistry"/> purely by reflection:
/// <list type="number">
/// <item>singleton node types are discovered via <c>[NodeExport]</c> (<see cref="NodeDiscovery"/>);</item>
/// <item>the <c>[NodeRegistration]</c> factories (see <see cref="NodeRegistrationAttribute"/>) are run once
/// with empty type arrays, then re-run with the input/output types in use after each pass, until a full
/// pass adds nothing (a cycle cap guards against a misbehaving factory).</item>
/// </list>
/// A faulty factory is skipped rather than allowed to break the rest of the palette.
/// </summary>
public static class NodeRegistration
{
    /// <summary>Safety bound on the fixed-point loop; well-behaved registries stabilise in a few passes.</summary>
    private const int MaxCycles = 32;

    public static NodeRegistry Build(params Assembly[] assemblies)
    {
        if (assemblies is null) throw new ArgumentNullException(nameof(assemblies));

        var registry = new NodeRegistry();
        var existing = new HashSet<string>(StringComparer.Ordinal);

        // 1. Singleton node types (reflection-discovered; not type-parameterized).
        foreach (var type in NodeDiscovery.Discover(assemblies))
            RegisterNew(registry, existing, (NodeType)Activator.CreateInstance(type)!);

        // 2. Type-driven factories, to a fixed point.
        var factories = Discover(assemblies);

        // Pass 1: empty type arrays (a factory may still emit type-independent base nodes).
        RunPass(factories, existing, registry, Type.EmptyTypes, Type.EmptyTypes);

        // Passes 2..N: seed each pass with the types the registered nodes now use on their ports.
        for (var cycle = 0; cycle < MaxCycles; cycle++)
        {
            (var inputs, var outputs) = PortTypesInUse(registry);
            if (!RunPass(factories, existing, registry, inputs, outputs))
                break;
        }

        return registry;
    }

    /// <summary>Runs every factory once against a single type-array snapshot; true when any new node was registered.</summary>
    private static bool RunPass(IReadOnlyList<MethodInfo> factories, ISet<string> existing, NodeRegistry registry, Type[] inputs, Type[] outputs)
    {
        var added = false;
        var slots = registry.All.SelectMany(n => n.Inputs).ToArray();
        foreach (var method in factories)
        {
            try
            {
                object[] args = method.GetParameters().Length == 4
                    ? [existing, inputs, outputs, slots] : [existing, inputs, outputs];
                if (method.Invoke(null, args) is not IEnumerable<NodeType> candidates)
                    continue;
                // Enumerating is where an iterator-style factory executes (and may throw) — inside the try.
                foreach (var nodeType in candidates)
                    if (RegisterNew(registry, existing, nodeType))
                        added = true;
            }
            catch
            {
                // A faulty factory (throwing on invocation or while enumerating) must not break the palette.
                continue;
            }
        }

        return added;
    }

    private static bool RegisterNew(NodeRegistry registry, ISet<string> existing, NodeType? nodeType)
    {
        if (nodeType is null || existing.Contains(nodeType.Id)) return false;
        existing.Add(nodeType.Id);
        registry.Register(nodeType);
        return true;
    }

    /// <summary>The <c>[NodeRegistration]</c> methods of the given assemblies, in a stable order.</summary>
    private static List<MethodInfo> Discover(Assembly[] assemblies)
    {
        var factories = new List<MethodInfo>();
        var seen = new HashSet<MethodBase>();
        foreach (var assembly in assemblies)
        {
            if (assembly is null) continue;

            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t is not null).Cast<Type>().ToArray(); }

            foreach (var type in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
                foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    .OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => m.MetadataToken))
                {
                    if (method.GetCustomAttribute<NodeRegistrationAttribute>(inherit: false) is null) continue;
                    if (!IsRegistrationFactory(method) || !seen.Add(method)) continue;
                    factories.Add(method);
                }
        }
        return factories;
    }

    /// <summary>Validate the factory signature, including the optional input declarations.</summary>
    private static bool IsRegistrationFactory(MethodInfo method)
    {
        var p = method.GetParameters();
        return method.IsStatic && !method.IsGenericMethod
            && method.ReturnType == typeof(IEnumerable<NodeType>)
            && (p.Length == 3 || p.Length == 4 && p[3].ParameterType == typeof(PortSpec[]))
            && p[0].ParameterType == typeof(ISet<string>)
            && p[1].ParameterType == typeof(Type[])
            && p[2].ParameterType == typeof(Type[]);
    }

    /// <summary>
    /// Adds <paramref name="type"/> (and, recursively, its element and generic-argument types — a
    /// <c>T[,]</c> port contributes both <c>T[,]</c> and <c>T</c>, and a generic <c>G&lt;A,B&gt;</c>
    /// contributes its arguments) to <paramref name="set"/>. Any-typed (<c>object</c>) ports contribute
    /// nothing. Shared by the registration fixed-point loop and global name resolution, so both
    /// see the same flattened view of a type.
    /// </summary>
    public static void FlattenTypes(HashSet<Type> set, Type? type)
    {
        if (type is null || type == typeof(object) || type.IsGenericTypeDefinition || type.IsGenericParameter) return;
        set.Add(type);
        var element = type.GetElementType();
        if (element is not null && element != typeof(object)) FlattenTypes(set, element);
        if (type.IsGenericType)
            foreach (var arg in type.GetGenericArguments())
                FlattenTypes(set, arg);
    }

    /// <summary>
    /// The data types in use on the registered nodes' input and output ports, each ordered for
    /// determinism. A <c>T[,]</c> port contributes both <c>T[,]</c> and <c>T</c>; a generic
    /// <c>G&lt;A,B&gt;</c> contributes its arguments. Any-typed (<c>object</c>) ports contribute nothing.
    /// </summary>
    private static (Type[] inputs, Type[] outputs) PortTypesInUse(NodeRegistry registry)
    {
        var inputs = new HashSet<Type>();
        var outputs = new HashSet<Type>();
        foreach (var nodeType in registry.All)
        {
            foreach (var spec in nodeType.Inputs) FlattenTypes(inputs, spec.DataType);
            foreach (var spec in nodeType.Outputs) FlattenTypes(outputs, spec.DataType);
        }
        return (
            inputs.OrderBy(t => t.FullName, StringComparer.Ordinal).ToArray(),
            outputs.OrderBy(t => t.FullName, StringComparer.Ordinal).ToArray());
    }

}