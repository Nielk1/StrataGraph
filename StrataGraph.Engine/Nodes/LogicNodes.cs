using System.Globalization;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Inverts every boolean it receives. Its ports are <c>Bool[*]</c> (a rank-agnostic plug,
/// <see cref="AnyRank{bool}"/>), so this ONE node handles a scalar <c>bool</c>, a <c>bool[]</c>, a <c>bool[,]</c>,
/// or any number of dimensions: it reads whatever rank the input is, negates each element, and emits the same
/// rank — instead of a separate Not node per array dimension.
/// </summary>
public sealed class NotNode : Node
{
    internal NotNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<object>("value", out var value) || value is null)
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null });

        var result = MapBool(value, b => !b);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = result });
    }

    /// <summary>Maps every element of a rank-agnostic bool value (scalar, array, or plug field) with <paramref name="map"/>, preserving its shape.</summary>
    private static object MapBool(object value, Func<bool, bool> map)
    {
        var shape = Types.PlugField.ShapeOf(value);
        if (shape.Length == 0)
            return map(ToBool(Types.PlugField.Materialize(value, typeof(bool))));   // a scalar, or a 0D field: one value

        bool wasField = Types.PlugField.TryFieldInfo(value, out _, out _);
        int rank = shape.Length;
        var target = global::System.Array.CreateInstance(typeof(bool), shape);
        var index = new int[rank];
        long total = 1;
        foreach (var len in shape) total *= len;
        for (long n = 0; n < total; n++)
        {
            target.SetValue(map(ToBool(Types.PlugField.IndexAt(value, index)!)), index);
            for (int d = rank - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return wasField && rank <= 3 ? Types.PlugField.Wrap(target) : target;   // a field input → a field output; otherwise a native array
    }

    private static bool ToBool(object? element)
        => element is bool b ? b : Convert.ToBoolean(element, CultureInfo.InvariantCulture);
}

/// <summary>The type of a <see cref="NotNode"/>: <c>Bool[*]</c> in, the inverted <c>Bool[*]</c> out.</summary>
[NodeExport]
public sealed class NotNodeType : NodeType
{
    public NotNodeType() : base("bool.not") { }

    public override string Group => "Logic";

    public override string Name => "Not";

    public override string? Description =>
        "Inverts every Bool it receives — a scalar, an array, or any rank (Bool[*]) — emitting the same rank.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(bool), "The Bool, Bool[], Bool[,], … to invert."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(bool), "The inverted value, at the same rank as the input."),
    };

    public override Node Create() => new NotNode(this);
}