using System.Linq;
using System.Numerics;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Generic split/compose nodes for <see cref="IPlugField3D{T}"/> vector fields, created reflectively for every
/// numeric element type the engine already uses (see <see cref="VectorNodeRegistration"/>). A split
/// node takes one vector field and emits its component channels — <c>x</c>, <c>y</c>, <c>z</c>, <c>w</c> —
/// and a compose node takes those channels back and weaves them into a vector field. These replace
/// the old hand-written colour split/compose nodes: we split vectors, not colours. A vector field's
/// channels are <see cref="IPlugField2D{T}"/> maps (e.g. a 3-component field splits into three 2D channels).
/// </summary>

/// <summary>Component channel names, index 0..3 (x, y, z, w).</summary>
internal static class VectorChannels
{
    private static readonly string[] Names = { "x", "y", "z", "w" };

    public static string Name(int index) => Names[index];

    public static string[] UpTo(int count) => Names.Take(count).ToArray();
}

/// <summary>The single "vector" output of a compose node (null when there is no data).</summary>
internal static class VectorOutputs
{
    public static ValueTask<IReadOnlyDictionary<string, object?>> Vector(object? map)
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["vector"] = map });
}

/// <summary>Splits a vector field (<see cref="IPlugField3D{T}"/>, last dimension = components) into its 2D channels (x, y, z, w).</summary>
public sealed class VectorSplitNode<T> : Node where T : struct
{
    private readonly int _components;

    internal VectorSplitNode(NodeType type, int components) : base(type) => _components = components;

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (ctx.TryGetInput<IPlugField3D<T>>("vector", out var vector) && vector is not null)
        {
            int rows = vector.D0, cols = vector.D1;
            for (int i = 0; i < _components; i++)
            {
                var channel = new T[rows, cols];
                for (int y = 0; y < rows; y++)
                    for (int x = 0; x < cols; x++)
                        channel[y, x] = vector[y, x, i];
                outputs[VectorChannels.Name(i)] = new PlugAdapter2D<T>(channel);
            }
        }
        else
            for (int i = 0; i < _components; i++)
                outputs[VectorChannels.Name(i)] = null;
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(outputs);
    }
}

/// <summary>The node type for <see cref="VectorSplitNode{T}"/>: a vector field in, one channel field per component out.</summary>
public sealed class VectorSplitNodeType<T> : NodeType where T : struct
{
    private readonly int _components;
    private readonly IReadOnlyList<PortSpec> _outputs;

    public VectorSplitNodeType(string id, int components) : base(id)
    {
        _components = components;
        _outputs = VectorChannels.UpTo(components)
            .Select(n => new PortSpec(n, typeof(IPlugField2D<T>), $"{n} channel."))
            .ToArray();
        // The "vector" input is a 3D field whose component count is data (not type), so label it from the node.
        Inputs[0].DisplayType = TypeDisplay.VectorName(components, typeof(T));
    }

    public override string Name => $"Split Vector{_components}D<{TypeDisplay.Name(typeof(T))}>";

    public override string? Description =>
        $"Splits a {_components}-component vector field into its {string.Join(", ", VectorChannels.UpTo(_components))} channels.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("vector", typeof(IPlugField3D<T>), "The vector field to split."),
    };

    public override IReadOnlyList<PortSpec> Outputs => _outputs;

    public override Node Create() => new VectorSplitNode<T>(this, _components);
}

/// <summary>Composes 2D channel fields (<see cref="IPlugField2D{T}"/>) into a vector field, keeping the channels contiguous in one 3D buffer.</summary>
public sealed class VectorComposeNode<T> : Node where T : struct
{
    private readonly int _components;

    internal VectorComposeNode(NodeType type, int components) : base(type) => _components = components;

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var channels = new IPlugField2D<T>[_components];
        for (int i = 0; i < _components; i++)
        {
            if (!ctx.TryGetInput<IPlugField2D<T>>(VectorChannels.Name(i), out var channel) || channel is null)
                return VectorOutputs.Vector(null); // no data -> null vector
            channels[i] = channel;
        }

        int rows = channels[0].Rows, cols = channels[0].Cols;
        for (int i = 1; i < _components; i++)
            if (channels[i].Rows != rows || channels[i].Cols != cols)
                throw new NodeConfigurationException(this, "All channels must be the same size.");

        var vector = new T[rows, cols, _components];
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
                for (int c = 0; c < _components; c++)
                    vector[y, x, c] = channels[c][y, x];
        return VectorOutputs.Vector(new PlugAdapter3D<T>(vector));
    }
}

/// <summary>The node type for <see cref="VectorComposeNode{T}"/>: one channel field per component in, a vector field out.</summary>
public sealed class VectorComposeNodeType<T> : NodeType where T : struct
{
    private readonly int _components;
    private readonly IReadOnlyList<PortSpec> _inputs;

    public VectorComposeNodeType(string id, int components) : base(id)
    {
        _components = components;
        _inputs = VectorChannels.UpTo(components)
            .Select(n => new PortSpec(n, typeof(IPlugField2D<T>), $"{n} channel."))
            .ToArray();
        // The "vector" output is a 3D field whose component count is data (not type), so label it from the node.
        Outputs[0].DisplayType = TypeDisplay.VectorName(components, typeof(T));
    }

    public override string Name => $"Compose Vector{_components}D<{TypeDisplay.Name(typeof(T))}>";

    public override string? Description =>
        $"Composes its {string.Join(", ", VectorChannels.UpTo(_components))} channels (same size) into a {_components}-component vector field.";

    public override IReadOnlyList<PortSpec> Inputs => _inputs;

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("vector", typeof(IPlugField3D<T>), "The composed vector field."),
    };

    public override Node Create() => new VectorComposeNode<T>(this, _components);
}

/// <summary>
/// Run-time construction of the generic split/compose node types for a concrete numeric element type.
/// C# generics cannot be formed from a <see cref="Type"/> at run time, so each supported element type is
/// selected explicitly — the same approach as <c>RasterizeNodeTypes</c>. The dimension (2, 3 or 4) is the
/// component count of the <see cref="IPlugField3D{T}"/> vector field the nodes split and compose.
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

    private static NodeType SplitForCore<T>(int components, string id) where T : struct
        => components switch
        {
            2 => new VectorSplitNodeType<T>(id, 2),
            3 => new VectorSplitNodeType<T>(id, 3),
            4 => new VectorSplitNodeType<T>(id, 4),
            _ => throw new ArgumentOutOfRangeException(nameof(components), components, "Vector fields have 2, 3 or 4 components."),
        };

    private static NodeType ComposeForCore<T>(int components, string id) where T : struct
        => components switch
        {
            2 => new VectorComposeNodeType<T>(id, 2),
            3 => new VectorComposeNodeType<T>(id, 3),
            4 => new VectorComposeNodeType<T>(id, 4),
            _ => throw new ArgumentOutOfRangeException(nameof(components), components, "Vector fields have 2, 3 or 4 components."),
        };
}

/// <summary>
/// The node-registration factory for the vector split/compose families: for every numeric element type
/// in use (a <see cref="IPlugField2D{T}"/> channel or a <see cref="IPlugField3D{T}"/> field on some port),
/// a split and a compose node are emitted in each dimension 2, 3 and 4 (see <see cref="NodeRegistrationAttribute"/>).
/// </summary>
public static class VectorNodeRegistration
{
    /// <summary>The numeric element type a plug-field port type refers to (its element for a 2D channel or a 3D vector field), or null.</summary>
    private static Type? ElementOf(Type? type)
    {
        if (type is null || type.IsGenericParameter) return null;
        if (!PlugField.TryShape(type, out int dim, out Type? element) || element is null) return null;
        if (dim is not (2 or 3)) return null; // only 2D channel arrays and 3D vector fields participate.
        return StandardNodes.RasterizeShortName(element) is not null ? element : null;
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
