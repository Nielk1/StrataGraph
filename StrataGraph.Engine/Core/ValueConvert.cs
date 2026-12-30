namespace StrataGraph.Engine.Core;

/// <summary>
/// The engine's single value-conversion bridge. The BCL's <see cref="Convert.ChangeType"/> cannot
/// <i>target</i> a custom struct such as <see cref="Types.UInt4"/> (it routes through the <b>source</b>'s
/// <c>IConvertible.ToType</c>, which only knows the built-in TypeCodes — so
/// <c>ChangeType("7", typeof(UInt4))</c> throws even though UInt4 implements IConvertible). Every
/// conversion site (Node.SetValue, pin resolution, EvaluationContext input fetching, workflow loading,
/// the editor UI) therefore goes through here: numeric conversions use the destination's scalar capabilities, arrays are converted element-wise preserving shape, and everything else
/// falls back to <see cref="Convert.ChangeType"/>.
/// </summary>
public static class ValueConvert
{
    /// <summary>Converts <paramref name="value"/> to <paramref name="to"/> (null stays null; arrays element-wise, preserving shape).</summary>
    public static object? Change(object? value, Type to)
    {
        if (to is null) throw new ArgumentNullException(nameof(to));
        if (value is null)
            return !Types.AnyRank.IsAnyRankType(to) && to.IsValueType && Nullable.GetUnderlyingType(to) is null
                ? Activator.CreateInstance(to)
                : null;
        if (to.IsInstanceOfType(value)) return value;

        // A plug field and its native array are interchangeable: read the source element-by-element,
        // convert to the target element when needed, and present in the target's form (a native array,
        // or the matching ordinary adapter). This is what lets a float[,] / IPlugField2D&lt;float&gt; /
        // a lazy field all flow through the same plug.
        if (Types.PlugField.TryShape(to, out int targetDim, out Type? targetElement)
            && Types.PlugField.TryShape(value, out int sourceDim, out Type? sourceElement)
            && sourceDim == targetDim && targetElement is not null)
        {
            // The receiving interface is read-only. A matching native array can back
            // its adapter directly, including a zone stack that may never be flattened.
            if (value is Array && sourceElement == targetElement && Types.PlugField.FieldDim(to) >= 1)
                return Types.PlugField.Wrap(value);

            var converter = sourceElement == targetElement
                ? null
                : (Func<object?, object?>)(v => Nodes.CastConvert.Element(v!, targetElement!));
            object native = Types.PlugField.Materialize(value, targetElement!, converter);
            if (Types.PlugField.FieldDim(to) >= 0)
                return Types.PlugField.Wrap(native);
            return native;
        }

        // The marker constrains only the element type. Preserve the supplied rank.
        if (Types.AnyRank.ElementOf(to) is { } element)
        {
            Types.PlugField.TryShape(value, out _, out var actual);
            if (actual == element) return value;
            return Types.PlugField.MaterializeLike(value, element, v => Nodes.CastConvert.Element(v!, element));
        }

        if (value is IConvertible convertible && Nodes.CastConvert.TryElement(convertible, to, out var result))
            return result;
        return Convert.ChangeType(value, to, System.Globalization.CultureInfo.InvariantCulture);
    }
}