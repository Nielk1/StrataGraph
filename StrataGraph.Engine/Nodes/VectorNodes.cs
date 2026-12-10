using System.Linq;
using System.Numerics;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Generic split/compose nodes for <see cref="VectorMap{T}"/> maps, created reflectively for every
/// numeric element type the engine already uses (see <see cref="VectorNodeRegistration"/>). A split
/// node takes one vector map and emits its component channels — <c>x</c>, <c>y</c>, <c>z</c>, <c>w</c> —
/// and a compose node takes those channels back and interleaves them into a vector map. These replace
/// the old hand-written colour split/compose nodes: we split vectors, not colours. The component
/// channels are <c>T[,]</c> maps (e.g. a <see cref="Vector3D{T}"/> splits into three <c>T[,]</c>); the
/// scalar-component variant is a natural follow-up once a scalar vector type exists.
/// </summary>

/// <summary>Component channel names, index 0..3 (x, y, z, w).</summary>
internal static class VectorChannels
{
    private static readonly string[] Names = { "x", "y", "z", "w" };

    public static string Name(int index) => Names[index];

    public static string[] UpTo(int count) => Names.Take(count).ToArray();
}

/// <summary>Interleaves <paramref name="stride"/> same-sized <c>T[,]</c> channels into one row-major <c>T[]</c> payload.</summary>
internal static class VectorMapChannels
{
    public static T[] Combine<T>(int w, int h, int stride, System.Array[] channels)
    {
        var data = new T[w * h * stride];
        int i = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                for (int c = 0; c < stride; c++)
                {
                    var value = channels[c]!.GetValue(new[] { y, x });
                    data[i * stride + c] = (T)value!;
                }
                i++;
            }
        return data;
    }
}

/// <summary>The single "vector" output of a compose node (null when there is no data).</summary>
internal static class VectorOutputs
{
    public static ValueTask<IReadOnlyDictionary<string, object?>> Vector(object? map)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["vector"] = map });
}

/// <summary>Splits a <see cref="VectorMap{T}"/> into its component channels (x, y, z, w).</summary>
public sealed class VectorSplitNode<T, V> : Node
    where T : struct, INumber<T>
    where V : VectorMap<T>
{
    private readonly int _components;

    internal VectorSplitNode(NodeType type, int components) : base(type) => _components = components;

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (ctx.TryGetInput<V>("vector", out var vector) && vector is not null)
            for (int i = 0; i < _components; i++)
                outputs[VectorChannels.Name(i)] = vector.GetChannel(i);
        else
            for (int i = 0; i < _components; i++)
                outputs[VectorChannels.Name(i)] = null;
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(outputs);
    }
}

/// <summary>The node type for <see cref="VectorSplitNode{T,V}"/>.</summary>
public sealed class VectorSplitNodeType<T, V> : NodeType
    where T : struct, INumber<T>
    where V : VectorMap<T>
{
    private readonly int _components;
    private readonly IReadOnlyList<PortSpec> _outputs;

    public VectorSplitNodeType(string id, int components) : base(id)
    {
        _components = components;
        _outputs = VectorChannels.UpTo(components)
            .Select(n => new PortSpec(n, typeof(T).MakeArrayType(2), $"{n} channel."))
            .ToArray();
    }

    public override string Name => $"Split {TypeDisplay.Name(typeof(V))}";

    public override string? Description =>
        $"Splits a {TypeDisplay.Name(typeof(V))} map into its {string.Join(", ", VectorChannels.UpTo(_components))} channels.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("vector", typeof(V), $"The {TypeDisplay.Name(typeof(V))} map to split."),
    };

    public override IReadOnlyList<PortSpec> Outputs => _outputs;

    public override Node Create() => new VectorSplitNode<T, V>(this, _components);
}

/// <summary>Composes the component channels (x, y, z, w) into a <see cref="VectorMap{T}"/> (all the same size).</summary>
public sealed class VectorComposeNode<T, V> : Node
    where T : struct, INumber<T>
    where V : VectorMap<T>
{
    private readonly int _components;

    internal VectorComposeNode(NodeType type, int components) : base(type) => _components = components;

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var channels = new System.Array[_components];
        for (int i = 0; i < _components; i++)
        {
            if (!ctx.TryGetInput<T[,]>(VectorChannels.Name(i), out var channel) || channel is null)
                return VectorOutputs.Vector(null); // no data -> null vector
            channels[i] = channel;
        }

        int h = channels[0].GetLength(0), w = channels[0].GetLength(1);
        for (int i = 1; i < _components; i++)
            if (channels[i].GetLength(0) != h || channels[i].GetLength(1) != w)
                throw new NodeConfigurationException(this, "All channels must be the same size.");

        var vector = (V)Activator.CreateInstance(typeof(V), w, h,
            VectorMapChannels.Combine<T>(w, h, _components, channels))!;
        return VectorOutputs.Vector(vector);
    }
}

/// <summary>The node type for <see cref="VectorComposeNode{T,V}"/>.</summary>
public sealed class VectorComposeNodeType<T, V> : NodeType
    where T : struct, INumber<T>
    where V : VectorMap<T>
{
    private readonly int _components;
    private readonly IReadOnlyList<PortSpec> _inputs;

    public VectorComposeNodeType(string id, int components) : base(id)
    {
        _components = components;
        _inputs = VectorChannels.UpTo(components)
            .Select(n => new PortSpec(n, typeof(T).MakeArrayType(2), $"{n} channel."))
            .ToArray();
    }

    public override string Name => $"Compose {TypeDisplay.Name(typeof(V))}";

    public override string? Description =>
        $"Composes its {string.Join(", ", VectorChannels.UpTo(_components))} channels (same size) into a {TypeDisplay.Name(typeof(V))} map.";

    public override IReadOnlyList<PortSpec> Inputs => _inputs;

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("vector", typeof(V), $"The composed {TypeDisplay.Name(typeof(V))} map."),
    };

    public override Node Create() => new VectorComposeNode<T, V>(this, _components);
}

/// <summary>
/// Run-time construction of the generic split/compose node types for a concrete numeric element type.
/// C# generics cannot be formed from a <see cref="Type"/> at run time, so each supported element type is
/// selected explicitly — the same approach as <c>RasterizeNodeTypes</c>. The dimension (2, 3 or 4) picks
/// the concrete vector map type (<see cref="Vector2D{T}"/>/<see cref="Vector3D{T}"/>/<see cref="Vector4D{T}"/>).
/// </summary>
public static class VectorNodeTypes
{
    /// <summary>The id for a map-vector node: e.g. <c>split.vector3d[,].float32[,]</c>.</summary>
    public static string Id(string operation, int components, Type element)
        => $"{operation}.vector{components}d[,].{StandardNodes.RasterizeShortName(element)!}[,]";

    /// <summary>The split node type for <paramref name="element"/> and dimension <paramref name="components"/> (2, 3 or 4); null if unsupported.</summary>
    public static NodeType? SplitFor(Type element, int components)
    {
        if (StandardNodes.RasterizeShortName(element) is null || components is < 2 or > 4) return null;
        var id = Id("split", components, element);
        if (element == typeof(Int8)) return SplitForCore<Int8>(components, id);
        if (element == typeof(Int16)) return SplitForCore<Int16>(components, id);
        if (element == typeof(Int32)) return SplitForCore<Int32>(components, id);
        if (element == typeof(UInt8)) return SplitForCore<UInt8>(components, id);
        if (element == typeof(UInt32)) return SplitForCore<UInt32>(components, id);
        if (element == typeof(UInt4)) return SplitForCore<UInt4>(components, id);
        if (element == typeof(float)) return SplitForCore<float>(components, id);
        if (element == typeof(double)) return SplitForCore<double>(components, id);
        return null;
    }

    /// <summary>The compose node type for <paramref name="element"/> and dimension <paramref name="components"/> (2, 3 or 4); null if unsupported.</summary>
    public static NodeType? ComposeFor(Type element, int components)
    {
        if (StandardNodes.RasterizeShortName(element) is null || components is < 2 or > 4) return null;
        var id = Id("compose", components, element);
        if (element == typeof(Int8)) return ComposeForCore<Int8>(components, id);
        if (element == typeof(Int16)) return ComposeForCore<Int16>(components, id);
        if (element == typeof(Int32)) return ComposeForCore<Int32>(components, id);
        if (element == typeof(UInt8)) return ComposeForCore<UInt8>(components, id);
        if (element == typeof(UInt32)) return ComposeForCore<UInt32>(components, id);
        if (element == typeof(UInt4)) return ComposeForCore<UInt4>(components, id);
        if (element == typeof(float)) return ComposeForCore<float>(components, id);
        if (element == typeof(double)) return ComposeForCore<double>(components, id);
        return null;
    }

    private static NodeType SplitForCore<T>(int components, string id) where T : struct, INumber<T>
        => components switch
        {
            2 => new VectorSplitNodeType<T, Vector2D<T>>(id, 2),
            3 => new VectorSplitNodeType<T, Vector3D<T>>(id, 3),
            4 => new VectorSplitNodeType<T, Vector4D<T>>(id, 4),
            _ => throw new ArgumentOutOfRangeException(nameof(components), components, "Vector maps have 2, 3 or 4 components."),
        };

    private static NodeType ComposeForCore<T>(int components, string id) where T : struct, INumber<T>
        => components switch
        {
            2 => new VectorComposeNodeType<T, Vector2D<T>>(id, 2),
            3 => new VectorComposeNodeType<T, Vector3D<T>>(id, 3),
            4 => new VectorComposeNodeType<T, Vector4D<T>>(id, 4),
            _ => throw new ArgumentOutOfRangeException(nameof(components), components, "Vector maps have 2, 3 or 4 components."),
        };
}

/// <summary>
/// The node-registration factory for the vector split/compose families: for every numeric element type
/// in use (a <c>T[,]</c> channel or a <see cref="VectorMap{T}"/> map on some port), a split and a compose
/// node are emitted in each dimension 2, 3 and 4 (see <see cref="NodeRegistrationAttribute"/>).
/// </summary>
public static class VectorNodeRegistration
{
    /// <summary>The numeric element type a port type refers to (its element for a <c>T[,]</c> or a <see cref="VectorMap{T}"/>), or null.</summary>
    private static Type? ElementOf(Type? type)
    {
        if (type is null || type.IsGenericParameter) return null;

        if (type.IsArray && type.GetArrayRank() == 2)
        {
            var element = type.GetElementType();
            if (element is null) return null;
            return StandardNodes.RasterizeShortName(element) is not null ? element : null;
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            if (definition == typeof(VectorMap<>) || definition == typeof(Vector2D<>) || definition == typeof(Vector3D<>) || definition == typeof(Vector4D<>))
            {
                var element = type.GetGenericArguments()[0];
                return StandardNodes.RasterizeShortName(element) is not null ? element : null;
            }
        }

        return null;
    }

    [NodeRegistration]
    public static IEnumerable<NodeType> Register(ISet<string> existingIds, Type[] inputTypes, Type[] outputTypes)
    {
        var elements = new HashSet<Type>();
        foreach (var type in inputTypes.Concat(outputTypes).Distinct())
        {
            var element = ElementOf(type);
            if (element is not null) elements.Add(element);
        }

        foreach (var element in elements.OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            for (int components = 2; components <= 4; components++)
            {
                var split = VectorNodeTypes.SplitFor(element, components);
                var compose = VectorNodeTypes.ComposeFor(element, components);
                if (split is not null && !existingIds.Contains(split.Id)) yield return split;
                if (compose is not null && !existingIds.Contains(compose.Id)) yield return compose;
            }
        }
    }
}
