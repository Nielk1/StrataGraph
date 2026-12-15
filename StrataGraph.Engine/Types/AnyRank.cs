using StrataGraph.Engine.Core;

namespace StrataGraph.Engine.Types;

/// <summary>
/// The rank-agnostic element type of a plug: <c>AnyRank&lt;bool&gt;</c> (displayed <c>Bool[*]</c>) flows a
/// <c>bool</c>, a <c>bool[]</c>, a <c>bool[,]</c> — any number of dimensions of the same element — through
/// <b>one</b> plug instead of a per-rank node for each. It is the plug's *declared* type (a
/// <see cref="PortSpec.DataType"/>), not a value wrapper: the real value still flows raw (a <c>T</c>, a
/// <c>T[]</c>, a <c>T[,]</c>) and the graph simply treats the plug as accepting/producing any rank of <c>T</c>.
/// </summary>
/// <remarks>
/// Because it erases the array rank, this is what stops data-processing nodes from exploding into a
/// <c>T</c>/<c>T[]</c>/<c>T[,]</c>… variant per dimension. It is reserved for processing nodes (a value
/// node must still create a concrete type). When a <c>T[*]</c> feeds a concrete <c>T</c>/<c>T[]</c>/<c>T[,]</c>
/// port the rank is coerced at consume time (<see cref="AnyRank.Coerce"/>); a concrete <c>T[]</c> into a
/// <c>T[,]</c> has no such magic and is still rejected (<see cref="Graph.PortTypesCompatible"/>).
/// </remarks>
public readonly struct AnyRank<T>
{
    // Intentionally holds nothing: it is the plug's declared type, and the actual value flows raw.
}

/// <summary>Introspection and rank coercion for <see cref="AnyRank{T}"/> plugs ("T[*]").</summary>
public static class AnyRank
{
    private static readonly Type Open = typeof(AnyRank<>);

    /// <summary>True when <paramref name="type"/> is an <c>AnyRank&lt;T&gt;</c> plug type.</summary>
    public static bool IsAnyRankType(Type? type)
        => type is not null && type.IsGenericType && type.GetGenericTypeDefinition() == Open;

    /// <summary>The element <c>T</c> of an <c>AnyRank&lt;T&gt;</c> type; null when it is not one.</summary>
    public static Type? ElementOf(Type? type)
        => IsAnyRankType(type) ? type.GetGenericArguments()[0] : null;

    /// <summary>Builds the <c>AnyRank&lt;element&gt;</c> plug type for a concrete element type.</summary>
    public static Type Make(Type element)
        => Open.MakeGenericType(element ?? throw new ArgumentNullException(nameof(element)));

    /// <summary>
    /// The leaf element type of a value/port type: the element of a native array or a plug field, the
    /// <c>T</c> of an <c>AnyRank&lt;T&gt;</c>, or the type itself when it is already a leaf (a scalar).
    /// <c>LeafElement(AnyRank&lt;bool&gt;)</c> and <c>LeafElement(bool[,])</c> are both <c>bool</c>.
    /// </summary>
    public static Type? LeafElement(Type? type)
    {
        if (type is null) return null;
        if (IsAnyRankType(type)) return type.GetGenericArguments()[0];
        if (type.IsArray) return type.GetElementType();
        if (PlugField.TryShape(type, out _, out Type? element)) return element; // a scalar → itself, a field → its element
        return type;
    }

    /// <summary>The array rank a port type names: 0 for a scalar, N for a native array or an <c>IPlugFieldN</c> element.</summary>
    public static int RankOf(Type? type)
    {
        if (type is null) return 0;
        if (type.IsArray) return type.GetArrayRank();
        if (PlugField.TryShape(type, out int dim, out _)) return dim;
        return 0;
    }

    /// <summary>
    /// Re-expresses a runtime <paramref name="value"/> (a scalar or array of any rank of one element type)
    /// at <paramref name="targetRank"/>:
    /// <list type="bullet">
    /// <item>higher→lower <b>takes the first element</b> along the extra leading dimensions (a <c>T[,]</c>→<c>T</c> is <c>[0,0]</c>, →<c>T[]</c> is row 0);</item>
    /// <item>lower→higher <b>broadcasts</b>, giving each new leading dimension a size of one (a <c>T</c>→<c>T[,]</c> is a 1×1 map; a <c>T[]</c>→<c>T[,]</c> is a single row).</item>
    /// </list>
    /// The element type is unchanged. Returns the value unchanged when it is already at <paramref name="targetRank"/>
    /// (and null stays null).
    /// </summary>
    public static object? Coerce(object? value, int targetRank)
    {
        if (value is null) return null;
        if (targetRank < 0) throw new ArgumentOutOfRangeException(nameof(targetRank), targetRank, "A rank must be non-negative.");

        var shape = PlugField.ShapeOf(value);
        int sourceRank = shape.Length;
        if (sourceRank == targetRank) return value;
        return sourceRank > targetRank
            ? SliceLeading(value, shape, targetRank)
            : BroadcastLeading(value, shape, targetRank);
    }

    /// <summary>Takes the first element along the extra leading dimensions, yielding the last <paramref name="targetRank"/> dims.</summary>
    private static object SliceLeading(object value, int[] sourceShape, int targetRank)
    {
        int sourceRank = sourceShape.Length;
        int drop = sourceRank - targetRank;
        var targetShape = new int[targetRank];
        Array.Copy(sourceShape, drop, targetShape, 0, targetRank);
        return Build(value, targetShape, index =>
        {
            var sourceIndex = new int[sourceRank];      // the dropped leading dims stay 0
            Array.Copy(index, 0, sourceIndex, drop, targetRank);
            return PlugField.IndexAt(value, sourceIndex);
        });
    }

    /// <summary>Broadcasts: each new leading dimension has size one, the existing dims are preserved in order.</summary>
    private static object BroadcastLeading(object value, int[] sourceShape, int targetRank)
    {
        int sourceRank = sourceShape.Length;
        int pad = targetRank - sourceRank;
        var targetShape = new int[targetRank];
        Array.Copy(sourceShape, 0, targetShape, pad, sourceRank);
        for (int d = 0; d < pad; d++) targetShape[d] = 1;
        return Build(value, targetShape, index =>
        {
            var sourceIndex = new int[sourceRank];
            Array.Copy(index, pad, sourceIndex, 0, sourceRank);   // the size-one leading dims are all 0
            return PlugField.IndexAt(value, sourceIndex);
        });
    }

    /// <summary>Builds a native array of <paramref name="targetShape"/> (a scalar when the shape is empty), each cell read via <paramref name="read"/>.</summary>
    private static object Build(object source, int[] targetShape, Func<int[], object?> read)
    {
        if (targetShape.Length == 0)
            return read(Array.Empty<int>());    // scalar target: the single (broadcast or first) element

        var elementType = ElementTypeOf(source);
        var target = global::System.Array.CreateInstance(elementType, targetShape);
        var index = new int[targetShape.Length];
        long total = 1;
        foreach (var len in targetShape) total *= len;
        for (long n = 0; n < total; n++)
        {
            target.SetValue(read(index), index);
            for (int d = targetShape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < targetShape[d]) break;
                index[d] = 0;
            }
        }
        return target;
    }

    /// <summary>The element type of a value: a native array's element, a field's element, or a scalar's own type.</summary>
    private static Type ElementTypeOf(object value)
    {
        if (value is global::System.Array array) return array.GetType().GetElementType()!;
        if (PlugField.TryFieldInfo(value, out _, out Type? element)) return element!;
        return value.GetType();
    }
}