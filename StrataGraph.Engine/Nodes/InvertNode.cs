using System.Globalization;
using System.Numerics;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// The flip-across-an-axis filter (increment 8): every cell of the input field is reflected about a flip
/// point on the value axis — <c>out = 2·flip − in</c>. For a greyscale float image spanning 0.0..1.0 the
/// natural flip point is 0.5 (an exact tonal negative, <c>out = 1 − in</c>); for a 0..15 <see cref="UInt4"/>
/// channel it is 7.5, and so on for any <see cref="INumber{T}"/> element.
/// </summary>
/// <remarks>
/// This is the general "value-axis invert" the filter role wants: it depends only on the field's values, not
/// its extent, so it is a whole-field transform with no coordinate semantics. The flip point is a settable
/// slot defaulting to null ("auto"): when left unset it is the centre of the field's <b>own</b> value range
/// (scanned from the elements — a 0..1 field auto-flips to 0.5); any other value is taken literally.
/// The input is a rank-agnostic Any plug, so one node serves every element type; the output is the matching
/// Any-rank plug. A null input is "no data", not an error: the null propagates downstream (the same
/// null-tolerance the math/extents nodes use, so a coalesce can pick the live branch).
/// </remarks>
[NodeExport]
public sealed class InvertNode : Node
{
    internal InvertNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();

        // A null (or absent) input is "no data", not an error: emit null so the null propagates downstream.
        if (!ctx.TryGetInput<object>("value", out var value) || value is null)
        {
            MarkNulled("The input value is null — nothing to invert.");
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null });
        }

        // The flip point: the slot default is null ("auto"); an explicit value is taken literally.
        // "Auto" means the centre of the field's OWN value range (a 0..1 greyscale field auto-flips to
        // 0.5), computed by scanning the elements — not the element type's bounds (float's type-range
        // centre is ~0, which would be meaningless for a [0,1] image).
        var element = ElementOf(value);
        var flipRaw = ctx.Node.GetRawValue("flip");
        double flipPoint = flipRaw is null
            ? DataCentre(value, element)
            : Convert.ToDouble(flipRaw, CultureInfo.InvariantCulture);

        var inverted = FieldOps.Invert(value, flipPoint, element);
        MarkSuccess($"Inverted through flip point {flipPoint.ToString(CultureInfo.InvariantCulture)}.");
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = inverted });
    }

    /// <summary>
    /// The leaf element type of a value: a plug field's element, an array's element, or the scalar type
    /// itself. This is what lets one invert node serve a scalar, a <c>T[]</c>, a <c>T[,]</c>, or a field.
    /// </summary>
    private static Type ElementOf(object value)
    {
        if (value.GetType().IsArray) return value.GetType().GetElementType()!;
        if (PlugField.TryShape(value, out _, out Type? element)) return element ?? value.GetType();
        return value.GetType();
    }

    /// <summary>
    /// The centre of the field's own value range: (dataMin + dataMax) / 2, scanned from the elements.
    /// A scalar's centre is itself; an empty field centres on 0. This is what makes a 0..1 greyscale
    /// field auto-flip to 0.5 (the exact tonal negative) without any type-level knowledge.
    /// </summary>
    private static double DataCentre(object value, Type element)
    {
        var shape = PlugField.ShapeOf(value);
        if (shape.Length == 0)
        {
            var scalar = PlugField.ScalarOf(value)!;
            return Convert.ToDouble(scalar, CultureInfo.InvariantCulture);
        }

        // Scan the elements for min/max in the element's own type (exact for integers), then centre.
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        var index = new int[shape.Length];
        long total = 1;
        foreach (var len in shape) total *= len;
        for (long n = 0; n < total; n++)
        {
            var source = PlugField.IndexAt(value, index)!;
            var asDouble = Convert.ToDouble(source, CultureInfo.InvariantCulture);
            if (asDouble < min) min = asDouble;
            if (asDouble > max) max = asDouble;
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        if (double.IsPositiveInfinity(min) || double.IsNegativeInfinity(max)) return 0.0;
        return (min + max) / 2.0;
    }
}

/// <summary>
/// The element-wise field operations the general field tools share: rank-agnostic, preserving the input's
/// shape (a scalar stays scalar, an array stays an array, a plug field stays a plug field). Kept separate
/// from the nodes so a test — or a future node — can reuse the arithmetic without a graph.
/// </summary>
public static class FieldOps
{
    /// <summary>
    /// Reflects every element of <paramref name="value"/> about the flip point on the value axis:
    /// <c>out = 2·flip − in</c>, computed in the element's own type so integer exactness is preserved
    /// (no double rounding for ints). The result carries the same shape as the input (and the same
    /// field-ness: a plug field in yields a plug field out).
    /// </summary>
    /// <param name="value">The field to invert (any rank: a scalar, an array, or a plug field).</param>
    /// <param name="flipPoint">The reflection centre on the value axis (a greyscale 0..1 field uses 0.5).</param>
    /// <param name="element">The element type to produce (the reflected result's element).</param>
    public static object Invert(object value, double flipPoint, Type element)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(element);

        var shape = PlugField.ShapeOf(value);
        bool wasField = PlugField.TryFieldInfo(value, out _, out _);

        // A scalar: reflect the single value directly (no array machinery).
        if (shape.Length == 0)
        {
            var scalar = PlugField.ScalarOf(value)!;
            return PlugField.Wrap(ReflectScalar(scalar, flipPoint, element));
        }

        var target = global::System.Array.CreateInstance(element, shape);
        var index = new int[shape.Length];
        long total = 1;
        foreach (var len in shape) total *= len;
        for (long n = 0; n < total; n++)
        {
            var source = PlugField.IndexAt(value, index)!;
            target.SetValue(ReflectScalar(source, flipPoint, element), index);
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return wasField ? PlugField.Wrap(target) : target;
    }

    /// <summary>
    /// Reflects one scalar element about the flip point: <c>out = 2·flip − in</c>, computed in the
    /// element's own type. The engine's element types are the ones the math family covers (float, double,
    /// the unsigned/signed integers, and <see cref="UInt4"/>); anything else throws a clear fault.
    /// </summary>
    private static object ReflectScalar(object source, double flipPoint, Type element)
    {
        if (element == typeof(float))
        {
            var flip = (float)flipPoint; var x = (float)source;
            return flip + flip - x;
        }
        if (element == typeof(double))
        {
            var flip = (double)flipPoint; var x = (double)source;
            return flip + flip - x;
        }
        if (element == typeof(int))
        {
            var flip = (int)flipPoint; var x = (int)source;
            return flip + flip - x;
        }
        if (element == typeof(uint))
        {
            var flip = (uint)flipPoint; var x = (uint)source;
            return flip + flip - x;
        }
        if (element == typeof(byte))
        {
            var flip = (byte)flipPoint; var x = (byte)source;
            return (byte)(flip + flip - x);
        }
        if (element == typeof(short))
        {
            var flip = (short)flipPoint; var x = (short)source;
            return (short)(flip + flip - x);
        }
        if (element == typeof(UInt4))
        {
            var flip = (UInt4)(byte)flipPoint; var x = (UInt4)source;
            // UInt4 arithmetic is modular (mod 16); the reflection stays within 0..15 for in-range inputs.
            return flip + flip - x;
        }
        throw new NotSupportedException($"Unsupported invert element type '{element.Name}'.");
    }
}

/// <summary>The type of an <see cref="InvertNode"/>: the flip-across-an-axis filter over a rank-agnostic numeric plug.</summary>
[NodeExport]
public sealed class InvertNodeType : NodeType
{
    public const string DefaultId = "field.invert";

    public InvertNodeType() : this(DefaultId) { }

    public InvertNodeType(string id) : base(id) { }

    public override string Name => "Invert (Flip Axis)";
    public override string Group => "Filters";
    public override string? Description =>
        "Reflects every cell of a field through a flip point on the value axis (out = min + max - in). For a 0..1 greyscale field the flip point is 0.5; leave it unset to auto-centre on the element's own range.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.Any("value", "The field to invert (Any plug, any rank, numeric element)."),
        new PortSpec("flip", typeof(double), null, new NumberEditor(), "The flip point on the value axis. Null (default) auto-centres on the element's min/max range; any value is taken literally."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(float), "The inverted field — same rank as the input."),
    };

    public override Node Create() => new InvertNode(this);
}

