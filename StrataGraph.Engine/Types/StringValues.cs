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
        => Map(value, operation, default);

    internal static object? Map(object? value, Func<string?, string?> operation, CancellationToken cancellation)
    {
        if (value is null) return null;

        return Broadcast.Map(typeof(string), [value], cell => operation((string?)cell[0]), cancellation);
    }
}
