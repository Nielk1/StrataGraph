using System.Globalization;
using System.Linq;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Element-wise comparison over rank-agnostic numeric values (<c>T</c>, <c>T[]</c>, <c>T[,]</c>, a plug field, …).
/// Both operands are coerced to <c>double</c> for a common comparison (so any two numeric types are comparable);
/// a scalar operand broadcasts to the other's shape; otherwise the two operand shapes must match.
/// </summary>
public static class CompareOps
{
    /// <summary>Applies <paramref name="op"/> element-wise to two rank-agnostic numeric values, returning a <c>bool</c> value at the common rank.</summary>
    public static object Binary(object a, object b, Func<double, double, bool> op)
    {
        var shapeA = PlugField.ShapeOf(a);
        var shapeB = PlugField.ShapeOf(b);
        int[] shape; bool scalarA = false, scalarB = false;
        if (SameShape(shapeA, shapeB)) { shape = shapeA; }
        else if (shapeA.Length == 0) { shape = shapeB; scalarA = true; }
        else if (shapeB.Length == 0) { shape = shapeA; scalarB = true; }
        else throw new InvalidOperationException($"Incompatible operand shapes {Describe(shapeA)} and {Describe(shapeB)}.");

        bool wasField = PlugField.TryFieldInfo(a, out _, out _) || PlugField.TryFieldInfo(b, out _, out _);
        if (shape.Length == 0)
            return op(ToDouble(a), ToDouble(b));

        var target = global::System.Array.CreateInstance(typeof(bool), shape);
        var index = new int[shape.Length];
        long total = 1;
        foreach (var len in shape) total *= len;
        for (long n = 0; n < total; n++)
        {
            target.SetValue(op(ToDouble(scalarA ? a : PlugField.IndexAt(a, index)!),
                              ToDouble(scalarB ? b : PlugField.IndexAt(b, index)!)), index);
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return wasField && shape.Length <= 3 ? PlugField.Wrap(target) : target;
    }

    private static double ToDouble(object? element)
        => element is IConvertible c
            ? c.ToDouble(CultureInfo.InvariantCulture)
            : throw new InvalidCastException($"Cannot convert a value of {element?.GetType().Name} to a number for comparison.");

    private static bool SameShape(int[] a, int[] b)
        => a.Length == b.Length && a.Zip(b).All(pair => pair.First == pair.Second);

    private static string Describe(int[] shape) => shape.Length == 0 ? "scalar" : string.Join(" x ", shape);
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
        $"{_description} Operands may be any numeric type and any rank (scalar, array, or field); a scalar " +
        $"broadcasts to the other's shape. The result is Bool at the inputs' rank.";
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
