using System.Globalization;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Element-wise boolean logic over rank-agnostic values (<c>bool</c>, <c>bool[]</c>, <c>bool[,]</c>, a plug
/// field, …). A missing or singleton axis repeats to match the other operand.
/// </summary>
public static class LogicOps
{
    /// <summary>Applies <paramref name="op"/> element-wise to two rank-agnostic boolean values.</summary>
    public static object BinaryBool(object a, object b, Func<bool, bool, bool> op)
        => Broadcast.Map(typeof(bool), [a, b], cell => op(ToBool(cell[0]), ToBool(cell[1])))!;

    private static bool ToBool(object? element)
        => element is bool b ? b : Convert.ToBoolean(element, CultureInfo.InvariantCulture);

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
        $"{_description} Missing leading axes and length-one axes repeat to match the other input.";
    public override string? PaletteDescription => $"{Name}: element-wise, any rank.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("a", typeof(bool), "First operand (Bool, any rank)."),
        PortSpec.AnyRank("b", typeof(bool), "Second operand (Bool, any rank; a scalar broadcasts)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(bool), "The result, at the highest input rank."),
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