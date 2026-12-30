using System.Linq;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Vector components belong to each element, independent of the axes of the field.
/// </summary>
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

        try
        {
            var result = Broadcast.Map(typeof(V), channels, cell =>
            {
                V vector = default;
                for (int c = 0; c < components; c++)
                    vector[c] = (T)cell[c]!;
                return vector;
            }, cancellation);
            return VectorOutputs.Vector(result);
        }
        catch (InvalidOperationException ex)
        {
            throw new NodeConfigurationException(this, ex.Message, ex);
        }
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
        $"Composes its {string.Join(", ", VectorChannels.UpTo(default(V).Count))} channels (broadcast to a common shape) into a {default(V).Count}-component vector, at any rank.";

    public override IReadOnlyList<PortSpec> Inputs => _inputs;

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("vector", typeof(V), "The composed vector, at the highest channel rank."),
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
        => $"{operation}.vector{components}d[,].{TypeDisplay.Id(element)}[,]";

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
        if (!ScalarTypes.IsNumber(component)) return null;
        if (ComponentCount(vector) is not (2 or 3 or 4)) return null;
        return Create(typeof(VectorSplitNodeType<,>), component, vector, Id("split", ComponentCount(vector), component));
    }

    /// <summary>The compose node type for <paramref name="component"/> and <paramref name="vector"/>; null if unsupported.</summary>
    public static NodeType? ComposeFor(Type component, Type vector)
    {
        if (!ScalarTypes.IsNumber(component)) return null;
        if (ComponentCount(vector) is not (2 or 3 or 4)) return null;
        return Create(typeof(VectorComposeNodeType<,>), component, vector, Id("compose", ComponentCount(vector), component));
    }
}

/// <summary>
/// The node-registration factory for the vector split/compose families: for every numeric element type in
/// use, a split and a compose node are emitted in each
/// dimension 2, 3 and 4 (see <see cref="NodeRegistrationAttribute"/>).
/// </summary>
public static class VectorNodeRegistration
{
    private static Type? ElementOf(Type? type)
    {
        if (AnyRank.LeafElement(type) is not { } element || element.IsGenericParameter) return null;
        // A vector element (Vector2D/3D/4D<T>) contributes its component type.
        var definition = element.IsGenericType ? element.GetGenericTypeDefinition() : null;
        if (definition is { } def
            && (def == typeof(Vector2D<>) || def == typeof(Vector3D<>) || def == typeof(Vector4D<>)))
            element = element.GetGenericArguments()[0];
        return ScalarTypes.IsNumber(element) ? element : null;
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
