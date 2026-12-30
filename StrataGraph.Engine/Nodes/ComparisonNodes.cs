using System.Globalization;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Element-wise comparison over rank-agnostic numeric values (<c>T</c>, <c>T[]</c>, <c>T[,]</c>, a plug field, …).
/// Both operands are coerced to <c>double</c> for a common comparison (so any two numeric types are comparable);
/// a missing or singleton axis repeats to match the other operand.
/// </summary>
public static class CompareOps
{
    /// <summary>Applies <paramref name="op"/> element-wise to two rank-agnostic numeric values, returning a <c>bool</c> value at the common rank.</summary>
    public static object Binary(object a, object b, Func<double, double, bool> op)
        => Broadcast.Map(typeof(bool), [a, b], cell => op(ToDouble(cell[0]), ToDouble(cell[1])))!;

    internal static object InBand(EvaluationContext ctx, object value, bool invert)
    {
        var minimum = ctx.GetInput("minimum");
        var maximum = ctx.GetInput("maximum");
        return Broadcast.Map(typeof(bool), [value, minimum, maximum], cell =>
        {
            var number = ToDouble(cell[0]);
            var low = ToDouble(cell[1]);
            var high = ToDouble(cell[2]);
            if (low > high)
                throw new NodeConfigurationException(ctx.Node,
                    $"The band is empty: minimum {low} is greater than maximum {high}.");
            return (number >= low && number <= high) ^ invert;
        }, ctx.CancellationToken)!;
    }

    private static double ToDouble(object? element)
        => element is IConvertible c
            ? c.ToDouble(CultureInfo.InvariantCulture)
            : throw new InvalidCastException($"Cannot convert a value of {element?.GetType().Name} to a number for comparison.");

}

/// <summary>A comparison node: two Any-typed numeric operands, one <c>Bool[*]</c> result.</summary>
public sealed class ComparisonNode : Node
{
    private readonly Func<double, double, bool> _op;

    internal ComparisonNode(NodeType type, Func<double, double, bool> op) : base(type)
    {
        _op = op;
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<object>("a", out var a) || a is null || !ctx.TryGetInput<object>("b", out var b) || b is null)
            return Null();
        var result = CompareOps.Binary(a, b, _op);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = result });
    }

    private static ValueTask<IReadOnlyDictionary<string, object?>> Null()
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null });
}

/// <summary>The type of a comparison node: two Any numeric operands in, a <c>Bool[*]</c> result out.</summary>
public abstract class ComparisonNodeType : NodeType
{
    private readonly string _name;
    private readonly string _description;
    private readonly Func<double, double, bool> _op;

    protected ComparisonNodeType(string id, string name, string description, Func<double, double, bool> op) : base(id)
    {
        _name = name;
        _description = description;
        _op = op;
    }

    public override string Group => "Compare";
    public override string Name => _name;
    public override string? Description =>
        $"{_description} Numeric operands broadcast over missing leading axes and length-one axes.";
    public override string? PaletteDescription => $"{Name}: element-wise, any rank, of two numbers.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.Any("a", "First operand (any numeric type, any rank)."),
        PortSpec.Any("b", "Second operand (any numeric type, any rank; a scalar broadcasts)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(bool), "True where the comparison holds, at the inputs' rank."),
    };

    public override Node Create() => new ComparisonNode(this, _op);
}

/// <summary>The type of the "Equal" node: true where the two values are equal, element-wise at any rank.</summary>
[NodeExport]
public sealed class EqualNodeType : ComparisonNodeType
{
    public EqualNodeType() : base("compare.equal", "Equal", "True where the two values are equal.", (a, b) => a == b) { }
}

/// <summary>The type of the "Not Equal" node: true where the two values differ, element-wise at any rank.</summary>
[NodeExport]
public sealed class NotEqualNodeType : ComparisonNodeType
{
    public NotEqualNodeType() : base("compare.notequal", "Not Equal", "True where the two values differ.", (a, b) => a != b) { }
}

/// <summary>The type of the "Less Than" node: true where the first is less than the second, element-wise at any rank.</summary>
[NodeExport]
public sealed class LessNodeType : ComparisonNodeType
{
    public LessNodeType() : base("compare.less", "Less Than", "True where the first value is less than the second.", (a, b) => a < b) { }
}

/// <summary>The type of the "Less Than Or Equal" node: true where the first is at most the second, element-wise at any rank.</summary>
[NodeExport]
public sealed class LessOrEqualNodeType : ComparisonNodeType
{
    public LessOrEqualNodeType() : base("compare.lessorequal", "Less Than Or Equal", "True where the first value is at most the second.", (a, b) => a <= b) { }
}

/// <summary>The type of the "Greater Than" node: true where the first is greater than the second, element-wise at any rank.</summary>
[NodeExport]
public sealed class GreaterNodeType : ComparisonNodeType
{
    public GreaterNodeType() : base("compare.greater", "Greater Than", "True where the first value is greater than the second.", (a, b) => a > b) { }
}

/// <summary>The type of the "Greater Than Or Equal" node: true where the first is at least the second, element-wise at any rank.</summary>
[NodeExport]
public sealed class GreaterOrEqualNodeType : ComparisonNodeType
{
    public GreaterOrEqualNodeType() : base("compare.greaterequal", "Greater Than Or Equal", "True where the first value is at least the second.", (a, b) => a >= b) { }
}

/// <summary>
/// The "Between" comparison node: true where a value falls inside an inclusive band
/// (<c>minimum ≤ value ≤ maximum</c>), element-wise at any rank. This is the two-bound form of the
/// pairwise comparisons above — one node instead of an <c>And</c> of a Less-Or-Equal and a
/// Greater-Or-Equal — and it takes its bounds as settable parameters rather than as a second wire, so
/// "is this height under water?" is a single node.
/// </summary>
[NodeExport]
public sealed class BetweenNodeType : NodeType
{
    public BetweenNodeType() : base("compare.between") { }

    public override string Group => "Compare";
    public override string Name => "Between";
    public override string? Description =>
        "True where each value falls inside the inclusive band [minimum, maximum]. The operand may be any " +
        "numeric type and any rank (scalar, array, or field); the bounds are settable, pinnable or wireable, " +
        "and the result is Bool at the highest input rank.";
    public override string? PaletteDescription => "Between: an inclusive numeric band test, any rank.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.Any("value", "The value to test (any numeric type, any rank)."),
        new PortSpec("minimum", typeof(AnyRank<double>), 0d, new NumberEditor(), "The band's lower bound (inclusive)."),
        new PortSpec("maximum", typeof(AnyRank<double>), 1d, new NumberEditor(), "The band's upper bound (inclusive)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(bool), "True where the value is inside the band, at the highest input rank."),
    };

    public override Node Create() => new BetweenNode(this);
}

/// <summary>The node behind <see cref="BetweenNodeType"/>: an inclusive band test over any-rank numerics.</summary>
public sealed class BetweenNode : Node
{
    internal BetweenNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<object>("value", out var value) || value is null)
            return Null();

        var result = CompareOps.InBand(ctx, value, false);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = result });
    }

    private static ValueTask<IReadOnlyDictionary<string, object?>> Null()
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null });
}
