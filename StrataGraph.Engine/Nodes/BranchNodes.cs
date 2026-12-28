using System.Globalization;
using System.Linq;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// The branching primitives: they take the booleans the <c>compare.*</c> and <c>logic.*</c> nodes
/// produce and use them to route <i>other</i> values through the graph. Comparing two values is only
/// half the job â€” these nodes are the other half: they act on the result.
/// </summary>
/// <remarks>
/// Two shapes of branching live here:
/// <list type="bullet">
/// <item><description>
/// <b>Control flow</b> (<c>flow.branch</c>, <c>flow.clamp</c>): a boolean <i>test</i> picks between
/// values. Null is data â€” an absent or null input is an absent branch, never a fault â€” so a branch
/// nobody wired stays null and a <see cref="CoalesceNode"/> downstream can pick whichever branch
/// actually has data.
/// </description></item>
/// <item><description>
/// <b>Data flow</b> (<c>flow.switch</c>): a boolean <i>mask</i> chooses between two values
/// <i>per element</i>. The mask's rank and shape are preserved, so one scalar mask broadcasts over a
/// grid and one grid mask selects a whole grid.
/// </description></item>
/// </list>
/// Every port that carries the selected value is Any-typed (<c>T[*]</c>-free), so these nodes work on
/// a scalar, an array, or a plug field of any element type without a variant per type or rank.
/// </remarks>
internal static class BranchOps
{
    /// <summary>Reads an Any-typed input as a value, treating an absent or null slot as "no data" (null).</summary>
    public static object? Any(EvaluationContext ctx, string name)
        => ctx.TryGetInput<object>(name, out var value) ? value : null;

    /// <summary>
    /// Reads a boolean input as a flat mask of its elements, in row-major order (the same view the
    /// <c>compare.*</c>/<c>logic.*</c> and <c>seq.*</c> nodes use). A scalar is a one-element mask; an
    /// absent or null input is an empty mask, so there is nothing to select with.
    /// </summary>
    public static bool[] Mask(object? condition)
    {
        if (condition is null) return Array.Empty<bool>();
        var shape = PlugField.ShapeOf(condition);
        if (shape.Length == 0)
            return new[] { ToBool(PlugField.ScalarOf(condition)) };

        long total = 1;
        foreach (var length in shape) total *= length;
        var mask = new bool[total];
        var index = new int[shape.Length];
        for (long n = 0; n < total; n++)
        {
            mask[n] = ToBool(PlugField.IndexAt(condition, index));
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return mask;
    }

    /// <summary>Reads a boolean parameter slot (an inline value, a pin to a global, or a wire).</summary>
    public static bool Flag(EvaluationContext ctx, string name)
        => ctx.TryGetInput<object>(name, out var value) && value is not null
            ? ToBool(value)
            : false;

    /// <summary>A boolean input read as a single scalar test: a scalar directly, an array by its first element.</summary>
    public static bool Test(EvaluationContext ctx, string name)
    {
        var value = Any(ctx, name);
        if (value is null) return false;
        var shape = PlugField.ShapeOf(value);
        return shape.Length == 0
            ? ToBool(PlugField.ScalarOf(value))
            : ToBool(PlugField.IndexAt(value, new int[shape.Length]));
    }

    private static bool ToBool(object? element)
        => element is bool flag ? flag : Convert.ToBoolean(element, CultureInfo.InvariantCulture);

    /// <summary>Reads a value as a boolean (the engine's conversion rule: a <c>bool</c> as-is, anything <see cref="IConvertible"/> through its invariant culture).</summary>
    public static bool AsBool(object? element) => ToBool(element);

    /// <summary>
    /// The message a node raises when a null input is the reason it produced nothing. Shared so a test can
    /// assert on <i>why</i> a node nulled rather than merely that it did.
    /// </summary>
    public const string NullConditionMessage = "null or unconnected";
}

/// <summary>
/// Routes a value by a boolean test: the test is reported on the <c>condition</c> output, the two
/// candidates are re-emitted on the <c>true</c>/<c>false</c> outputs, and the value the test picked is
/// re-emitted on <c>value</c>. This is the branching half of the comparison family â€” <c>compare.*</c>
/// decides, <c>flow.branch</c> acts on the decision.
/// </summary>
/// <remarks>
/// The test is read at whatever rank it arrives (a scalar <c>bool</c>, a <c>bool[]</c>, a <c>bool[,]</c>,
/// a mask field). A branch that is not wired is null, never a fault â€” the graph's null-as-data convention
/// â€” so a <see cref="CoalesceNode"/> downstream can pick whichever branch actually has data.
/// </remarks>
public sealed class BranchNode : Node
{
    internal BranchNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var condition = BranchOps.Any(ctx, "condition");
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
            MarkNulled(BranchOps.NullConditionMessage);
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(outputs);
        }

        var test = BranchOps.Test(ctx, "condition");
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
        "Routes a value by a boolean test: emits the true branch when the test holds and the false branch " +
        "when it does not. The test may be a scalar Bool or a Bool[*] mask; an unconnected or null test takes " +
        "no branch, so both candidates pass through and nothing is selected.";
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
        PortSpec.AnyRank("condition", typeof(bool), "The test as it was read (null when there was none)."),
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
/// <remarks>
/// The mask drives the result's shape: a scalar mask selects one of the two operands outright, while a mask
/// of the operands' rank selects element by element. The mask need not match the operands â€” a scalar mask
/// broadcasts over a grid, and an all-false mask yields the false operand everywhere â€” but the operands must
/// be mutually compatible (the same shape rules <see cref="CompareOps.Binary"/> applies).
/// </remarks>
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

        // Flatten the mask once (a scalar mask is a one-element mask). An empty mask means the input was an
        // empty array â€” there was nothing to select with â€” so no value is chosen.
        var holds = BranchOps.Mask(mask);
        if (holds.Length == 0)
        {
            MarkNulled("The 'condition' mask is empty; nothing was selected.");
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null, ["condition"] = null });
        }

        // The result is read at the mask's shape when it has one, and at the operands' otherwise: a scalar mask
        // broadcasts over operands of any rank, and a scalar operand broadcasts across the mask.
        var shape = Broadcast(PlugField.ShapeOf(mask), ShapeOf(whenTrue), ShapeOf(whenFalse));
        var result = shape.Length == 0
            ? holds[0] ? whenTrue! : whenFalse!    // a scalar mask over scalar operands: one value, no array
            : Select(mask, whenTrue, whenFalse, holds, shape);

        MarkSuccess();
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = result, ["condition"] = mask });
    }

    /// <summary>
    /// Builds the selected array at <paramref name="shape"/>: each cell takes the element of the chosen
    /// operand at that index, broadcasting any operand that is smaller or a scalar.
    /// </summary>
    /// <remarks>
    /// The mask is broadcast to the result's shape rather than indexed by it: a scalar mask carries one
    /// value that applies to every cell, so reading <c>holds[n]</c> directly would run off the end as soon
    /// as the result has more cells than the mask does.
    /// </remarks>
    private static object Select(object mask, object? whenTrue, object? whenFalse, bool[] holds, int[] shape)
    {
        // A scalar mask over scalar operands: the mask has no shape to read, so there is no array to build.
        if (shape.Length == 0)
            return holds[0] ? whenTrue! : whenFalse!;

        // Keep the mask's kind (a field in, a field out) so a field pipeline stays a field.
        bool wasField = PlugField.TryFieldInfo(mask, out _, out _);
        var elementType = ElementTypeOf(whenTrue) ?? ElementTypeOf(whenFalse) ?? typeof(object);
        var target = global::System.Array.CreateInstance(elementType, shape);
        var index = new int[shape.Length];
        long total = 1;
        foreach (var length in shape) total *= length;
        for (long n = 0; n < total; n++)
        {
            // The mask is read at the result's shape, broadcasting its own: a scalar mask holds for every
            // cell, a shorter one repeats along the leading axes (see Holds).
            var chosen = Holds(mask, shape, index) ? whenTrue : whenFalse;
            target.SetValue(chosen is null ? null : ReadAt(chosen!, shape, index), index);
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return wasField && shape.Length <= 3 ? PlugField.Wrap(target) : target;
    }

    /// <summary>
    /// Whether the mask holds at <paramref name="index"/> within a result of <paramref name="shape"/>. The
    /// mask's own dimensions are its <b>trailing</b> axes, so a scalar mask holds for every cell and a mask
    /// with fewer dimensions broadcasts across the result's leading ones.
    /// </summary>
    private static bool Holds(object mask, int[] shape, int[] index)
    {
        var maskShape = PlugField.ShapeOf(mask);
        if (maskShape.Length == shape.Length)
            return BranchOps.AsBool(PlugField.IndexAt(mask, index));
        if (maskShape.Length == 0)
            return BranchOps.AsBool(PlugField.ScalarOf(mask));

        // Fewer dimensions than the result: read the mask at the trailing axes only.
        var source = new int[maskShape.Length];
        Array.Copy(index, shape.Length - maskShape.Length, source, 0, maskShape.Length);
        return BranchOps.AsBool(PlugField.IndexAt(mask, source));
    }

    /// <summary>The shape of a value: empty for null, so an absent operand broadcasts as a scalar.</summary>
    private static int[] ShapeOf(object? value) => value is null ? Array.Empty<int>() : PlugField.ShapeOf(value);

    /// <summary>
    /// Reads <paramref name="value"/> at <paramref name="index"/> within a <paramref name="shape"/> that the
    /// value may be smaller than: each of the value's own dimensions maps to the <b>trailing</b> axes of the
    /// target, so a scalar reads as itself everywhere and a short operand broadcasts across the leading ones.
    /// </summary>
    private static object? ReadAt(object value, int[] shape, int[] index)
    {
        var own = ShapeOf(value);
        if (own.Length == 0) return value;
        if (own.Length == shape.Length) return PlugField.IndexAt(value, index);

        // The value's axes are the target's trailing axes; any leading axis is size one, so index 0 fits.
        var source = new int[own.Length];
        Array.Copy(index, shape.Length - own.Length, source, 0, own.Length);
        return PlugField.IndexAt(value, source);
    }

    private static Type? ElementTypeOf(object? value)
        => value is global::System.Array array ? array.GetType().GetElementType()
           : value is not null && PlugField.TryFieldInfo(value, out _, out Type? element) ? element
           : value?.GetType();

    /// <summary>
    /// The shape the mask and both operands are read at. The mask's shape wins when it has one; otherwise the
    /// first non-scalar operand's does. Each operand is then either a scalar (which broadcasts) or must match.
    /// </summary>
    private static int[] Broadcast(int[] mask, int[] trueShape, int[] falseShape)
    {
        var shape = mask.Length != 0 ? mask
                  : trueShape.Length != 0 ? trueShape
                  : falseShape;
        if (shape.Length == 0) return shape;     // every operand is a scalar: the result is one value

        // A mask that matches neither operand cannot select anything, so say so rather than guess a shape.
        if (mask.Length != 0 && !Same(shape, mask) && !Same(trueShape, mask) && !Same(falseShape, mask))
            throw new InvalidOperationException(
                $"The mask shape {Describe(mask)} matches neither operand ({Describe(trueShape)}, {Describe(falseShape)}).");

        foreach (var other in new[] { mask, trueShape, falseShape })
            if (other.Length != 0 && !Same(shape, other))
                throw new InvalidOperationException(
                    $"Incompatible operand shapes {Describe(shape)} and {Describe(other)}.");
        return shape;
    }

    private static bool Same(int[] a, int[] b)
        => a.Length == b.Length && !a.Where((length, i) => length != b[i]).Any();

    private static string Describe(int[] shape) => shape.Length == 0 ? "scalar" : string.Join(" x ", shape);
}

/// <summary>The node type of a <see cref="SwitchNode"/>.</summary>
[NodeExport]
public sealed class SwitchNodeType : NodeType
{
    public SwitchNodeType() : base("flow.switch") { }

    public override string Group => "Flow";
    public override string Name => "Switch";
    public override string? Description =>
        "Element-wise select: takes each element of 'whenTrue' where the mask holds and each element of " +
        "'whenFalse' where it does not. A scalar mask selects one whole operand; a mask of the operands' rank " +
        "selects element by element.";
    public override string? PaletteDescription => "Switch: element-wise select by a boolean mask.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("condition", typeof(bool), "The mask: a Bool, or a Bool[*] mask over the elements."),
        PortSpec.Any("whenTrue", "The value(s) used where the mask holds."),
        PortSpec.Any("whenFalse", "The value(s) used where the mask does not hold."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.Any("value", "The selected value(s), at the mask's rank."),
        PortSpec.AnyRank("condition", typeof(bool), "The mask as it was read (null when there was none)."),
    };

    public override Node Create() => new SwitchNode(this);
}

/// <summary>
/// Tests each element of a value against a numeric band (<c>minimum â‰¤ value â‰¤ maximum</c>) and reports the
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

        double minimum = ToDouble(BranchOps.Any(ctx, "minimum"));
        double maximum = ToDouble(BranchOps.Any(ctx, "maximum"));
        if (minimum > maximum)
            throw new NodeConfigurationException(this,
                $"The band is empty: minimum {minimum} is greater than maximum {maximum}.");

        // Element-wise over whatever rank the value carries (a scalar, an array, or a field), preserving it.
        var shape = PlugField.ShapeOf(value);
        object mask = shape.Length == 0
            ? Test(PlugField.ScalarOf(value), minimum, maximum)
            : Map(value, shape, element => Test(element, minimum, maximum));

        MarkSuccess();
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["inRange"] = mask });
    }

    /// <summary>Whether one element falls inside the inclusive band, inverted when the node inverts.</summary>
    private bool Test(object? element, double minimum, double maximum)
    {
        var value = ToDouble(element);
        // NaN is never in range: every comparison against it is false, which is the useful answer here.
        return (value >= minimum && value <= maximum) ^ _invert;
    }

    private static double ToDouble(object? element)
        => element is IConvertible convertible
            ? convertible.ToDouble(CultureInfo.InvariantCulture)
            : throw new InvalidCastException($"Cannot convert a value of {element?.GetType().Name} to a number.");

    /// <summary>Maps every element of a rank-agnostic value to a <c>bool</c>, preserving its shape.</summary>
    private object Map(object value, int[] shape, Func<object?, bool> map)
    {
        bool wasField = PlugField.TryFieldInfo(value, out _, out _);
        var target = global::System.Array.CreateInstance(typeof(bool), shape);
        var index = new int[shape.Length];
        long total = 1;
        foreach (var length in shape) total *= length;
        for (long n = 0; n < total; n++)
        {
            target.SetValue(map(PlugField.IndexAt(value, index)), index);
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return wasField && shape.Length <= 3 ? PlugField.Wrap(target) : target;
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
        new PortSpec("minimum", typeof(double), 0d, new NumberEditor(), "The band's lower bound (inclusive)."),
        new PortSpec("maximum", typeof(double), 1d, new NumberEditor(), "The band's upper bound (inclusive)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("inRange", typeof(bool), "True where the value falls inside the band, at the input's rank."),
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
