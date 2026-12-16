using System.Linq;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Generic split/compose nodes for vector fields, created reflectively for every numeric element type
/// the engine already uses (see <see cref="VectorNodeRegistration"/>). A vector field is a <b>2D</b> grid
/// of fixed-count vectors — an <see cref="IPlugField2D{T}"/> whose element is a
/// <see cref="Vector2D{T}"/>/<see cref="Vector3D{T}"/>/<see cref="Vector4D{T}"/> — so a colour map is
/// <c>IPlugField2D&lt;Vector3D&lt;byte&gt;&gt;</c> (a 2D grid of three-byte vectors), not a 3D array of bytes.
/// A split node takes one such field and emits its component channels (<c>x</c>, <c>y</c>, <c>z</c>, <c>w</c>),
/// each a scalar <see cref="IPlugField2D{T}"/> map; a compose node takes those channels back and weaves them
/// into a vector field. These replace the old hand-written colour split/compose nodes: we split vectors, not
/// colours.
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

/// <summary>Splits a vector field (<see cref="IPlugField2D{T}"/> of an <see cref="IVector{T}"/>) into its scalar channels (x, y, z, w), one <see cref="IPlugField2D{T}"/> per component.</summary>
public sealed class VectorSplitNode<T, V> : Node where T : struct where V : struct, IVector<T>
{
    internal VectorSplitNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        int components = default(V).Count;
        if (ctx.TryGetInput<object>("vector", out var vector) && vector is not null)
        {
            // A rank-agnostic per-entry split: each vector element yields its i-th component, preserving the input's
            // rank and kind (a Vector → a scalar T, a V[,] → a T[,], a vector field → a T field, …).
            for (int i = 0; i < components; i++)
            {
                var channel = Types.PlugField.MaterializeLike(vector, typeof(T), v => ((V)v!)[i]);
                outputs[VectorChannels.Name(i)] = channel;
            }
        }
        else
            for (int i = 0; i < components; i++)
                outputs[VectorChannels.Name(i)] = null;
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(outputs);
    }
}

/// <summary>The node type for <see cref="VectorSplitNode{T, V}"/>: a vector field in, one channel field per component out.</summary>
public sealed class VectorSplitNodeType<T, V> : NodeType where T : struct where V : struct, IVector<T>
{
    private readonly IReadOnlyList<PortSpec> _outputs;

    public VectorSplitNodeType(string id) : base(id)
    {
        _outputs = VectorChannels.UpTo(default(V).Count)
            .Select(n => PortSpec.AnyRank(n, typeof(T), $"{n} channel."))
            .ToArray();
    }

    public override string Name => $"Decompose {TypeDisplay.Name(typeof(V))}";

    public override string Group => "Vector";

    public override string? Description =>
        $"Splits a {default(V).Count}-component vector into its {string.Join(", ", VectorChannels.UpTo(default(V).Count))} channels, at any rank.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("vector", typeof(V), "The vector to split (a vector, an array of vectors, or a vector field — any rank)."),
    };

    public override IReadOnlyList<PortSpec> Outputs => _outputs;

    public override Node Create() => new VectorSplitNode<T, V>(this);
}

/// <summary>Composes scalar channel fields (<see cref="IPlugField2D{T}"/>) into a vector field, weaving the channels into one 2D grid of <see cref="IVector{T}"/> elements.</summary>
public sealed class VectorComposeNode<T, V> : Node where T : struct where V : struct, IVector<T>
{
    internal VectorComposeNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        int components = default(V).Count;
        var channels = new object?[components];
        for (int i = 0; i < components; i++)
        {
            if (!ctx.TryGetInput<object>(VectorChannels.Name(i), out var channel) || channel is null)
                return VectorOutputs.Vector(null); // any channel missing -> null vector
            channels[i] = channel;
        }

        // A rank-agnostic per-entry compose: at each cell, weave the channels' elements into one vector,
        // preserving the channels' rank (a scalar → a Vector, a T[,] → a V[,], a T field → a V field, …).
        // All channels must share a shape (as before, generalized from 2D to any rank).
        var shape = Types.PlugField.ShapeOf(channels[0]!);
        for (int i = 1; i < components; i++)
            if (!Types.PlugField.ShapeOf(channels[i]!).SequenceEqual(shape))
                throw new NodeConfigurationException(this, "All channels must be the same size.");

        if (shape.Length == 0)
        {
            V vector = default;
            for (int c = 0; c < components; c++)
                vector[c] = (T)Types.PlugField.ScalarOf(channels[c]!)!;
            return VectorOutputs.Vector(vector);
        }

        var field = global::System.Array.CreateInstance(typeof(V), shape);
        var index = new int[shape.Length];
        long total = 1;
        foreach (var len in shape) total *= len;
        for (long n = 0; n < total; n++)
        {
            V vector = default;
            for (int c = 0; c < components; c++)
                vector[c] = (T)Types.PlugField.IndexAt(channels[c]!, index)!;
            field.SetValue(vector, index);
            for (int d = shape.Length - 1; d >= 0; d--) { if (++index[d] < shape[d]) break; index[d] = 0; }
        }
        // Preserve the channels' kind: field channels → a vector field, array channels → a vector array.
        object result = channels.Any(c => c is not null && Types.PlugField.TryFieldInfo(c, out _, out _))
            ? Types.PlugField.Wrap(field)
            : field;
        return VectorOutputs.Vector(result);
    }
}

/// <summary>The node type for <see cref="VectorComposeNode{T, V}"/>: one channel field per component in, a vector field out.</summary>
public sealed class VectorComposeNodeType<T, V> : NodeType where T : struct where V : struct, IVector<T>
{
    private readonly IReadOnlyList<PortSpec> _inputs;

    public VectorComposeNodeType(string id) : base(id)
    {
        _inputs = VectorChannels.UpTo(default(V).Count)
            .Select(n => PortSpec.AnyRank(n, typeof(T), $"{n} channel."))
            .ToArray();
    }

    public override string Name => $"Compose {TypeDisplay.Name(typeof(V))}";

    public override string Group => "Vector";

    public override string? Description =>
        $"Composes its {string.Join(", ", VectorChannels.UpTo(default(V).Count))} channels (same size) into a {default(V).Count}-component vector, at any rank.";

    public override IReadOnlyList<PortSpec> Inputs => _inputs;

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("vector", typeof(V), "The composed vector, at the same rank as the channels."),
    };

    public override Node Create() => new VectorComposeNode<T, V>(this);
}

/// <summary>
/// Run-time construction of the generic split/compose node types for a concrete component type and
/// vector shape. C# generics cannot be formed from a <see cref="Type"/> at run time, so the vector type
/// (<see cref="Vector2D{T}"/>/<see cref="Vector3D{T}"/>/<see cref="Vector4D{T}"/>) and its component type are
/// selected explicitly (see <c>RasterizeNodeTypes</c>). The dimension (2, 3 or 4) is the component count of
/// the vector element.
/// </summary>
public static class VectorNodeTypes
{
    /// <summary>The id for a vector split/compose node: e.g. <c>split.vector3d[,].uint8[,]</c>.</summary>
    public static string Id(string operation, int components, Type element)
        => $"{operation}.vector{components}d[,].{StandardNodes.RasterizeShortName(element)!}[,]";

    /// <summary>The <see cref="Vector2D{T}"/>/<see cref="Vector3D{T}"/>/<see cref="Vector4D{T}"/> closed generic type for <paramref name="components"/> of <paramref name="component"/>.</summary>
    public static Type VectorType(int components, Type component) => components switch
    {
        2 => typeof(Vector2D<>).MakeGenericType(component),
        3 => typeof(Vector3D<>).MakeGenericType(component),
        4 => typeof(Vector4D<>).MakeGenericType(component),
        _ => throw new ArgumentOutOfRangeException(nameof(components), components, "Vector fields have 2, 3 or 4 components."),
    };

    private static int ComponentCount(Type vector)
    {
        var definition = vector.GetGenericTypeDefinition();
        if (definition == typeof(Vector2D<>)) return 2;
        if (definition == typeof(Vector3D<>)) return 3;
        if (definition == typeof(Vector4D<>)) return 4;
        throw new ArgumentException("Not a Vector2D/Vector3D/Vector4D type.", nameof(vector));
    }

    private static NodeType Create(Type openNodeType, Type component, Type vector, string id)
        => (NodeType)openNodeType
            .MakeGenericType(component, vector)
            .GetConstructor(new[] { typeof(string) })!
            .Invoke(new object[] { id })!;

    /// <summary>The split node type for <paramref name="component"/> and <paramref name="vector"/>; null if unsupported.</summary>
    public static NodeType? SplitFor(Type component, Type vector)
    {
        if (StandardNodes.RasterizeShortName(component) is null) return null;
        if (ComponentCount(vector) is not (2 or 3 or 4)) return null;
        return Create(typeof(VectorSplitNodeType<,>), component, vector, Id("split", ComponentCount(vector), component));
    }

    /// <summary>The compose node type for <paramref name="component"/> and <paramref name="vector"/>; null if unsupported.</summary>
    public static NodeType? ComposeFor(Type component, Type vector)
    {
        if (StandardNodes.RasterizeShortName(component) is null) return null;
        if (ComponentCount(vector) is not (2 or 3 or 4)) return null;
        return Create(typeof(VectorComposeNodeType<,>), component, vector, Id("compose", ComponentCount(vector), component));
    }
}

/// <summary>
/// The node-registration factory for the vector split/compose families: for every numeric element type in
/// use (the channel/component type of some 2D port), a split and a compose node are emitted in each
/// dimension 2, 3 and 4 (see <see cref="NodeRegistrationAttribute"/>).
/// </summary>
public static class VectorNodeRegistration
{
    /// <summary>
    /// The scalar element a type participates with as a vector/channel field, or null: for a 2D field, its
    /// element — which, if it is a <see cref="Vector2D{T}"/>/<see cref="Vector3D{T}"/>/<see cref="Vector4D{T}"/>,
    /// is unwrapped to that vector's component type.
    /// </summary>
    private static Type? ElementOf(Type? type)
    {
        if (type is null || type.IsGenericParameter) return null;
        Type element = type;
        bool isCandidate = false;
        // Peel a rank-agnostic plug (T[*]) or a 2D field down to its element (a vector or a scalar channel).
        if (AnyRank.IsAnyRankType(element))
        {
            element = AnyRank.ElementOf(element)!;
            isCandidate = true;
        }
        else if (PlugField.TryShape(element, out int dim, out Type? f) && dim == 2)
        {
            element = f!;
            isCandidate = true;
        }
        if (!isCandidate) return null;
        // A vector element (Vector2D/3D/4D<T>) contributes its component type.
        var definition = element.IsGenericType ? element.GetGenericTypeDefinition() : null;
        if (definition is { } def
            && (def == typeof(Vector2D<>) || def == typeof(Vector3D<>) || def == typeof(Vector4D<>)))
            element = element.GetGenericArguments()[0];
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
                var vector = VectorNodeTypes.VectorType(components, element);
                var split = VectorNodeTypes.SplitFor(element, vector);
                var compose = VectorNodeTypes.ComposeFor(element, vector);
                if (split is not null && !existingIds.Contains(split.Id)) yield return split;
                if (compose is not null && !existingIds.Contains(compose.Id)) yield return compose;
            }
        }
    }
}
