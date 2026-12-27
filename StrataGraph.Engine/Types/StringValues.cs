using StrataGraph.Engine.Core;

namespace StrataGraph.Engine.Types;

/// <summary>
/// The rank-agnostic string helpers behind the <c>String[*]</c> string nodes: one operation is written
/// once per <i>element</i>, and applying it to a value yields the same rank back — a scalar stays a
/// scalar, a <c>string[]</c> becomes a <c>string[]</c>, a <c>string[,]</c> a <c>string[,]</c>, and a
/// plug field keeps its shape. This is the string counterpart of the numeric element-wise helpers
/// (see <see cref="PlugField"/> and <see cref="AnyRank"/>): a node declares its ports
/// <c>String[*]</c> and never has to know how many dimensions the data carries.
/// </summary>
public static class StringValues
{
    /// <summary>
    /// Applies <paramref name="operation"/> to every element of <paramref name="value"/> (a scalar, an
    /// array of any rank, or a plug field), yielding a value of the <b>same rank</b>. A scalar stays a
    /// scalar; an array or field keeps its shape. <c>null</c> elements stay <c>null</c> rather than
    /// becoming the empty string, so null data keeps flowing through a graph instead of aborting it.
    /// </summary>
    public static object? Map(object? value, Func<string?, string?> operation)
    {
        if (value is null) return null;

        var shape = PlugField.ShapeOf(value);
        if (shape.Length == 0)
            return operation((string?)PlugField.ScalarOf(value));

        // Build the result with the value's own element type, so a string[,]-in yields a string[,]-out.
        var elementType = AnyRank.LeafElement(value.GetType()) ?? typeof(string);
        var target = global::System.Array.CreateInstance(elementType, shape);
        var index = new int[shape.Length];
        long total = 1;
        foreach (var length in shape) total *= length;
        for (long n = 0; n < total; n++)
        {
            target.SetValue(operation((string?)PlugField.IndexAt(value, index)), index);
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        // A plug field in yields the matching field out (a native array yields a native array), the same
        // kind-preserving rule the cast/extent nodes use.
        return PlugField.TryFieldInfo(value, out _, out _) && shape.Length is >= 1 and <= 3
            ? PlugField.Wrap(target)
            : target;
    }
}