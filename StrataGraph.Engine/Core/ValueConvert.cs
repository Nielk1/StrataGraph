namespace StrataGraph.Engine.Core;

/// <summary>
/// The engine's single value-conversion bridge. The BCL's <see cref="Convert.ChangeType"/> cannot
/// <i>target</i> a custom struct such as <see cref="Types.UInt4"/> (it routes through the <b>source</b>'s
/// <c>IConvertible.ToType</c>, which only knows the built-in TypeCodes — so
/// <c>ChangeType("7", typeof(UInt4))</c> throws even though UInt4 implements IConvertible). Every
/// conversion site (Node.SetValue, pin resolution, EvaluationContext input fetching, workflow loading,
/// the editor UI) therefore goes through here: the engine's numeric converter table (which knows
/// UInt4) is tried first, arrays are converted element-wise preserving shape, and everything else
/// falls back to <see cref="Convert.ChangeType"/>.
/// </summary>
public static class ValueConvert
{
    /// <summary>Converts <paramref name="value"/> to <paramref name="to"/> (null stays null; arrays element-wise, preserving shape).</summary>
    public static object? Change(object? value, Type to)
    {
        if (to is null) throw new ArgumentNullException(nameof(to));
        if (value is null)
            return to.IsValueType && Nullable.GetUnderlyingType(to) is null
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
            var converter = sourceElement == targetElement
                ? null
                : (Func<object?, object?>)(v => Nodes.CastConvert.Element(v!, targetElement!));
            object native = Types.PlugField.Materialize(value, targetElement!, converter);
            if (Types.PlugField.FieldDim(to) >= 0)
                return Types.PlugField.Wrap(native);
            return native;
        }

        if (value is System.Array array && to.IsArray)
            return Nodes.CastConvert.CastArray(array, to.GetElementType()!);
        if (value is IConvertible convertible && Nodes.CastConvert.TryElement(convertible, to, out var result))
            return result;
        return Convert.ChangeType(value, to, System.Globalization.CultureInfo.InvariantCulture);
    }
}