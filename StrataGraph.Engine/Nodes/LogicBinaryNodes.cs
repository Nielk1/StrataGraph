using System.Globalization;
using System.Linq;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Element-wise boolean logic over rank-agnostic values (<c>bool</c>, <c>bool[]</c>, <c>bool[,]</c>, a plug
/// field, …). A scalar operand broadcasts to the other's shape; otherwise the two operand shapes must match.
/// </summary>
public static class LogicOps
{
    /// <summary>Applies <paramref name="op"/> element-wise to two rank-agnostic boolean values.</summary>
    public static object BinaryBool(object a, object b, Func<bool, bool, bool> op)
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
            return op(ToBool(a), ToBool(b));

        var target = global::System.Array.CreateInstance(typeof(bool), shape);
        var index = new int[shape.Length];
        long total = 1;
        foreach (var len in shape) total *= len;
        for (long n = 0; n < total; n++)
        {
            target.SetValue(op(ToBool(scalarA ? a : PlugField.IndexAt(a, index)!),
                             ToBool(scalarB ? b : PlugField.IndexAt(b, index)!)), index);
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return wasField && shape.Length <= 3 ? PlugField.Wrap(target) : target;
    }

    private static bool ToBool(object? element)
        => element is bool b ? b : Convert.ToBoolean(element, CultureInfo.InvariantCulture);

    private static bool SameShape(int[] a, int[] b)
        => a.Length == b.Length && a.Zip(b).All(pair => pair.First == pair.Second);

    private static string Describe(int[] shape) => shape.Length == 0 ? "scalar" : string.Join(" x ", shape);
}

/// <summary>A binary boolean-logic node: two <c>Bool[*]</c> operands, one <c>Bool[*]</c> result.</summary>
public sealed class BinaryBoolNode : Node
{
    private readonly Func<bool, bool, bool> _op;

    internal BinaryBoolNode(NodeType type, Func<bool, bool, bool> op) : base(type)
    {
        _op = op;
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<object>("a", out var a) || a is null || !ctx.TryGetInput<object>("b", out var b) || b is null)
            return Null();
        var result = LogicOps.BinaryBool(a, b, _op);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = result });
    }

    private static ValueTask<IReadOnlyDictionary<string, object?>> Null()
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null });
}

/// <summary>The type of a binary boolean-logic node (And/Or/Xor): <c>Bool[*]</c> operands in, a <c>Bool[*]</c> result out.</summary>
public abstract class BinaryBoolNodeType : NodeType
{
    private readonly string _name;
    private readonly string _description;
    private readonly Func<bool, bool, bool> _op;

    public BinaryBoolNodeType(string id, string name, string description, Func<bool, bool, bool> op) : base(id)
    {
        _name = name;
        _description = description;
        _op = op;
    }

    public override string Group => "Logic";
    public override string Name => _name;
    public override string? Description =>
        $"{_description} Operands may be a scalar, an array, or any rank (Bool[*]); a scalar broadcasts to the " +
        $"other's shape. The result is Bool at the inputs' rank.";
    public override string? PaletteDescription => $"{Name}: element-wise, any rank.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("a", typeof(bool), "First operand (Bool, any rank)."),
        PortSpec.AnyRank("b", typeof(bool), "Second operand (Bool, any rank; a scalar broadcasts)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(bool), "The result, at the same rank as the inputs."),
    };

    public override Node Create() => new BinaryBoolNode(this, _op);
}

/// <summary>The type of the "And" node: logical AND of two booleans, element-wise at any rank.</summary>
[NodeExport]
public sealed class AndNodeType : BinaryBoolNodeType
{
    public AndNodeType() : base("logic.and", "And", "Logical AND of two values (true only when both are true).", (a, b) => a && b) { }
}

/// <summary>The type of the "Or" node: logical OR of two booleans, element-wise at any rank.</summary>
[NodeExport]
public sealed class OrNodeType : BinaryBoolNodeType
{
    public OrNodeType() : base("logic.or", "Or", "Logical OR of two values (true when either is true).", (a, b) => a || b) { }
}

/// <summary>The type of the "Xor" node: logical exclusive-OR of two booleans, element-wise at any rank.</summary>
[NodeExport]
public sealed class XorNodeType : BinaryBoolNodeType
{
    public XorNodeType() : base("logic.xor", "Xor", "Logical exclusive-OR of two values (true when exactly one is true).", (a, b) => a != b) { }
}