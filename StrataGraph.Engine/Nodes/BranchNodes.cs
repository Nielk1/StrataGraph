using System.Globalization;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

internal static class BranchOps
{
    /// <summary>Reads an Any-typed input as a value, treating an absent or null slot as "no data" (null).</summary>
    public static object? Any(EvaluationContext ctx, string name)
        => ctx.TryGetInput<object>(name, out var value) ? value : null;

    public static bool AsBool(object? element)
        => element is bool flag ? flag : Convert.ToBoolean(element, CultureInfo.InvariantCulture);

    /// <summary>
    /// The message a node raises when a null input is the reason it produced nothing. Shared so a test can
    /// assert on <i>why</i> a node nulled rather than merely that it did.
    /// </summary>
    public const string NullConditionMessage = "null or unconnected";
}

/// <summary>One decision, using the first element of a mask for compatibility with existing graphs.</summary>
public sealed class BranchNode : Node
{
    internal BranchNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var condition = AnyRank.Coerce(BranchOps.Any(ctx, "condition"), 0);
        var trueValue = BranchOps.Any(ctx, "true");
        var falseValue = BranchOps.Any(ctx, "false");

        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["true"] = trueValue,
            ["false"] = falseValue,
        };

        // An absent or null test is not "false": it means nothing has decided yet, so no branch is taken
        // and the value passes through untouched rather than silently choosing one candidate.
        if (condition is null)
        {
            outputs["condition"] = null;
            outputs["value"] = null;
            MarkNulled(BranchOps.NullConditionMessage + " or empty");
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(outputs);
        }

        var test = BranchOps.AsBool(PlugField.ScalarOf(condition));
        outputs["condition"] = test;
        outputs["value"] = test ? trueValue : falseValue;
        MarkSuccess($"Took the {(test ? "true" : "false")} branch.");
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(outputs);
    }
}

/// <summary>The node type of a <see cref="BranchNode"/>.</summary>
[NodeExport]
public sealed class BranchNodeType : NodeType
{
    public BranchNodeType() : base("flow.branch") { }

    public override string Group => "Flow";
    public override string Name => "Branch";
    public override string? Description =>
        "Choose one whole value using the first boolean. An empty or missing condition selects neither. " +
        "Use All or Any to reduce the whole mask, or Switch to choose per element.";
    public override string? PaletteDescription => "Branch: route a value by a boolean test.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("condition", typeof(bool), "The test: a Bool, or a Bool[*] mask (its first element decides)."),
        PortSpec.Any("true", "The value used when the test holds."),
        PortSpec.Any("false", "The value used when the test does not hold."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.Any("value", "The branch the test selected (whatever type it carried)."),
        new PortSpec("condition", typeof(bool), "The single decision, or null for an empty or absent condition."),
        PortSpec.Any("true", "The true branch, re-emitted for inspection or re-use."),
        PortSpec.Any("false", "The false branch, re-emitted for inspection or re-use."),
    };

    public override Node Create() => new BranchNode(this);
}

/// <summary>
/// Chooses between two values element by element, using a boolean mask: the result takes each element of
/// <c>whenTrue</c> where the mask holds and each element of <c>whenFalse</c> where it does not. Where this
/// differs from <see cref="BranchNode"/> is that the choice is made <b>per element</b> instead of once for
/// the whole value.
/// </summary>
public sealed class SwitchNode : Node
{
    internal SwitchNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var mask = BranchOps.Any(ctx, "condition");
        var whenTrue = BranchOps.Any(ctx, "whenTrue");
        var whenFalse = BranchOps.Any(ctx, "whenFalse");

        // Without a mask there is nothing to switch on: pass a candidate through rather than guessing.
        if (mask is null)
        {
            MarkNulled("The 'condition' mask is null or unconnected; nothing was selected.");
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["value"] = whenTrue ?? whenFalse,
                    ["condition"] = null,
                });
        }

        var element = ElementTypeOf(whenTrue) ?? ElementTypeOf(whenFalse) ?? typeof(object);
        var result = Broadcast.Map(element, [mask, whenTrue, whenFalse],
            cell => BranchOps.AsBool(cell[0]) ? cell[1] : cell[2], cancellation);

        MarkSuccess();
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = result, ["condition"] = mask });
    }

    private static Type? ElementTypeOf(object? value)
        => value is global::System.Array array ? array.GetType().GetElementType()
           : value is not null && PlugField.TryFieldInfo(value, out _, out Type? element) ? element
           : value?.GetType();
}

/// <summary>The node type of a <see cref="SwitchNode"/>.</summary>
[NodeExport]
public sealed class SwitchNodeType : NodeType
{
    public SwitchNodeType() : base("flow.switch") { }

    public override string Group => "Flow";
    public override string Name => "Switch";
    public override string? Description =>
        "Broadcast the mask and both candidates to a common shape. Select whenTrue or whenFalse at each position.";
    public override string? PaletteDescription => "Switch: element-wise select by a boolean mask.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("condition", typeof(bool), "The mask: a Bool, or a Bool[*] mask over the elements."),
        PortSpec.Any("whenTrue", "The value(s) used where the mask holds."),
        PortSpec.Any("whenFalse", "The value(s) used where the mask does not hold."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.Any("value", "The selected value(s), at the highest input rank."),
        PortSpec.AnyRank("condition", typeof(bool), "The mask as it was read (null when there was none)."),
    };

    public override Node Create() => new SwitchNode(this);
}

/// <summary>
/// Tests each element of a value against a numeric band (<c>minimum ≤ value ≤ maximum</c>) and reports the
/// outcome as a boolean mask. This is the range half of branching: it turns "is this number in this band?"
/// into the <c>Bool[*]</c> mask the <c>flow.*</c> nodes consume.
/// </summary>
/// <remarks>
/// Both bounds are settable inline (or pinned to a global, or wired), so the same node covers "is this height
/// under water?", "is this value inside the playfield?" and so on without editing the graph. The band is
/// inclusive at both ends. An absent or null input yields null rather than faulting, so a dead branch can still
/// flow into a <see cref="CoalesceNode"/>.
/// </remarks>
public sealed class ClampNode : Node
{
    private readonly bool _invert;

    internal ClampNode(NodeType type, bool invert) : base(type)
    {
        _invert = invert;
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var value = BranchOps.Any(ctx, "value");
        if (value is null)
        {
            MarkNulled("The 'value' input is null or unconnected.");
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["inRange"] = null });
        }

        var mask = CompareOps.InBand(ctx, value, _invert);

        MarkSuccess();
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["inRange"] = mask });
    }
}

/// <summary>The node type of a <see cref="ClampNode"/>: a numeric band test, optionally inverted.</summary>
[NodeExport]
public sealed class ClampNodeType : NodeType
{
    private readonly bool _invert;

    /// <summary>Creates the band-test node type; <paramref name="invert"/> reports its complement instead.</summary>
    public ClampNodeType(string id, string name, string description, string paletteDescription, bool invert)
        : base(id)
    {
        _invert = invert;
        Name = name;
        Description = description;
        PaletteDescription = paletteDescription;
    }

    public override string Group => "Flow";
    public override string Name { get; }
    public override string? Description { get; }
    public override string? PaletteDescription { get; }

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(double), "The value(s) to test: a scalar, an array, or a field of any rank."),
        new PortSpec("minimum", typeof(AnyRank<double>), 0d, new NumberEditor(), "The band's lower bound (inclusive)."),
        new PortSpec("maximum", typeof(AnyRank<double>), 1d, new NumberEditor(), "The band's upper bound (inclusive)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("inRange", typeof(bool), "True where the value falls inside the band, at the highest input rank."),
    };

    public override Node Create() => new ClampNode(this, _invert);
}

/// <summary>
/// The node-registration factory for the band-test family: the "In Range" node plus its inverted
/// "Not In Range" companion, which reports the complement (handy as a conditional branch on a numeric
/// range â€” see <see cref="ClampNode"/>).
/// </summary>
public static class ClampNodeRegistration
{
    [NodeRegistration]
    public static IEnumerable<NodeType> Register(ISet<string> existingIds, Type[] inputTypes, Type[] outputTypes)
    {
        foreach (var (id, name, description, palette, invert) in new[]
        {
            ("flow.inrange", "In Range", "True where each value falls inside the band [minimum, maximum].",
                "In Range: a numeric band test, any rank.", false),
            ("flow.notinrange", "Not In Range", "True where each value falls outside the band [minimum, maximum].",
                "Not In Range: the complement of a numeric band test.", true),
        })
        {
            var nodeType = new ClampNodeType(id, name, description, palette, invert);
            if (!existingIds.Contains(nodeType.Id)) yield return nodeType;
        }
    }
}
