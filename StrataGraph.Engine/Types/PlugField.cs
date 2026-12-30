namespace StrataGraph.Engine.Types;

/// <summary>
/// A uniform, dimensionality-typed view of a numeric plug value. The family has one interface per
/// array dimensionality — <see cref="IPlugField{T}"/> (0D, a single value), <see cref="IPlugField1D{T}"/>
/// (a <c>T[]</c>), <see cref="IPlugField2D{T}"/> (a <c>T[,]</c>) and <see cref="IPlugField3D{T}"/> (a <c>T[,,]</c>) —
/// where <typeparamref name="T"/> is the element type (e.g. <c>float</c>, <c>UInt4</c>).
/// </summary>
/// <remarks>
/// The contract is <b>read-only</b> by design: an implementer only exposes a shape and a get
/// indexer. That is exactly what a "calculated" or "lazy" field needs (it can compute each element
/// on demand), while the plain <see cref="PlugAdapter0D{T}"/>…<see cref="PlugAdapter3D{T}"/> adapters cover the
/// ordinary case by wrapping a native array directly. For display and type-checking an
/// <c>IPlugFieldN&lt;T&gt;</c> is treated as the native <c>T</c>/<c>T[]</c>/<c>T[,]</c>/<c>T[,,]</c> of the same
/// element (see <see cref="Core.TypeDisplay"/> and <see cref="Core.Graph"/>).
/// </remarks>
public interface IPlugField<T>
{
    /// <summary>The single 0D value.</summary>
    T Value { get; }
}

/// <summary>A 1D field over a <c>T[]</c>.</summary>
public interface IPlugField1D<T>
{
    /// <summary>Number of elements.</summary>
    int Length { get; }

    /// <summary>The element at <paramref name="index"/>.</summary>
    T this[int index] { get; }
}

/// <summary>A 2D field over a <c>T[,]</c> (row <see cref="Rows"/>, column <see cref="Cols"/>, indexed [y, x]).</summary>
public interface IPlugField2D<T>
{
    /// <summary>Number of rows.</summary>
    int Rows { get; }

    /// <summary>Number of columns.</summary>
    int Cols { get; }

    /// <summary>The element at row <paramref name="y"/>, column <paramref name="x"/>.</summary>
    T this[int y, int x] { get; }
}

/// <summary>A 3D field over a <c>T[,,]</c> (dimensions <see cref="D0"/>, <see cref="D1"/>, <see cref="D2"/>, indexed [d0, d1, d2]).</summary>
public interface IPlugField3D<T>
{
    /// <summary>Length of the first dimension.</summary>
    int D0 { get; }

    /// <summary>Length of the second dimension.</summary>
    int D1 { get; }

    /// <summary>Length of the third dimension.</summary>
    int D2 { get; }

    /// <summary>The element at <paramref name="d0"/>/<paramref name="d1"/>/<paramref name="d2"/>.</summary>
    T this[int d0, int d1, int d2] { get; }
}

/// <summary>The ordinary-case <see cref="IPlugField{T}"/>: it wraps a single value, stored directly.</summary>
public sealed class PlugAdapter0D<T> : IPlugField<T>
{
    /// <inheritdoc/>
    public T Value { get; }

    public PlugAdapter0D(T value) => Value = value;
}

/// <summary>The ordinary-case <see cref="IPlugField1D{T}"/>: it wraps a <c>T[]</c> and stores it directly.</summary>
public sealed class PlugAdapter1D<T> : IPlugField1D<T>
{
    private readonly T[] _data;

    public PlugAdapter1D(T[] data) => _data = data ?? throw new ArgumentNullException(nameof(data));

    /// <inheritdoc/>
    public int Length => _data.Length;

    /// <inheritdoc/>
    public T this[int index] => _data[index];
}

/// <summary>The ordinary-case <see cref="IPlugField2D{T}"/>: it wraps a <c>T[,]</c> and stores it directly.</summary>
public sealed class PlugAdapter2D<T> : IPlugField2D<T>
{
    private readonly T[,] _data;

    public PlugAdapter2D(T[,] data) => _data = data ?? throw new ArgumentNullException(nameof(data));

    /// <inheritdoc/>
    public int Rows => _data.GetLength(0);

    /// <inheritdoc/>
    public int Cols => _data.GetLength(1);

    /// <inheritdoc/>
    public T this[int y, int x] => _data[y, x];
}

/// <summary>The ordinary-case <see cref="IPlugField3D{T}"/>: it wraps a <c>T[,,]</c> and stores it directly.</summary>
public sealed class PlugAdapter3D<T> : IPlugField3D<T>
{
    private readonly T[,,] _data;

    public PlugAdapter3D(T[,,] data) => _data = data ?? throw new ArgumentNullException(nameof(data));

    /// <inheritdoc/>
    public int D0 => _data.GetLength(0);

    /// <inheritdoc/>
    public int D1 => _data.GetLength(1);

    /// <inheritdoc/>
    public int D2 => _data.GetLength(2);

    /// <inheritdoc/>
    public T this[int d0, int d1, int d2] => _data[d0, d1, d2];
}

/// <summary>
/// Reflection helpers that treat a plug value — a native scalar/array <i>or</i> an
/// <c>IPlugFieldN&lt;T&gt;</c> — uniformly as a (dimensionality, element) shape. This is what lets a
/// field and its native array be interchangeable for display, type-checking and conversion.
/// </summary>
public static class PlugField
{
    /// <summary>The dimensionality of a <see cref="IPlugField{T}"/>-family type (0-3); -1 when it is not one.</summary>
    public static int FieldDim(Type? type)
    {
        if (type is not { IsGenericType: true }) return -1;
        var def = type.GetGenericTypeDefinition();
        if (def == typeof(IPlugField<>)) return 0;
        if (def == typeof(IPlugField1D<>)) return 1;
        if (def == typeof(IPlugField2D<>)) return 2;
        if (def == typeof(IPlugField3D<>)) return 3;
        return -1;
    }

    /// <summary>
    /// The (dimensionality, element) shape of a declared <paramref name="type"/>: a scalar → (0, T),
    /// a <c>T[]</c>/<c>T[,]</c>/<c>T[,,]</c> → (rank, T), or an <c>IPlugFieldN&lt;T&gt;</c> → (N, T).
    /// Returns false when the type has no concrete shape (a wildcard rank or open generic).
    /// </summary>
    public static bool TryShape(Type? type, out int dim, out Type? element)
    {
        dim = -1;
        element = null;
        if (type is null || type.IsGenericParameter || type.IsGenericTypeDefinition || AnyRank.IsAnyRankType(type)) return false;
        if (type.IsArray && type.GetElementType() is { } arrayElement)
        {
            dim = type.GetArrayRank();
            element = arrayElement;
            return true;
        }
        var fd = FieldDim(type);
        if (fd >= 0)
        {
            dim = fd;
            element = type.GetGenericArguments()[0];
            return true;
        }
        dim = 0;
        element = type;
        return true;
    }

    /// <summary>The (dimensionality, element) shape of a runtime <paramref name="value"/> (false for null).</summary>
    public static bool TryShape(object? value, out int dim, out Type? element)
    {
        if (value is null)
        {
            dim = -1;
            element = null;
            return false;
        }
        if (TryFieldInfo(value, out int fd, out Type? fe))
        {
            dim = fd;
            element = fe;
            return true;
        }
        if (value is global::System.Array arr) { dim = arr.Rank; element = arr.GetType().GetElementType(); return true; }
        dim = 0;
        element = value.GetType();
        return true;
    }

    // Discover the contract once per runtime type. Calling through the interface also
    // works with explicit implementations and avoids reflection per sample.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, Reader> Readers = new();

    private static Reader For(object value) => Readers.GetValue(value.GetType(), static type =>
    {
        foreach (var contract in type.GetInterfaces())
        {
            int rank = FieldDim(contract);
            if (rank < 0) continue;
            var element = contract.GenericTypeArguments[0];
            return (Reader)Activator.CreateInstance(typeof(FieldReader<>).MakeGenericType(element), rank)!;
        }
        return new Reader(-1, null);
    });

    private class Reader(int rank, Type? element)
    {
        public int Rank => rank;
        public Type? Element => element;
        public virtual int[] Shape(object value) => [];
        public virtual object? Read(object value, int[] index) => value;
    }

    private sealed class FieldReader<T>(int rank) : Reader(rank, typeof(T))
    {
        public override int[] Shape(object value) => Rank switch
        {
            1 => [((IPlugField1D<T>)value).Length],
            2 => [((IPlugField2D<T>)value).Rows, ((IPlugField2D<T>)value).Cols],
            3 => [((IPlugField3D<T>)value).D0, ((IPlugField3D<T>)value).D1, ((IPlugField3D<T>)value).D2],
            _ => []
        };

        public override object? Read(object value, int[] index) => Rank switch
        {
            0 => ((IPlugField<T>)value).Value,
            1 => ((IPlugField1D<T>)value)[index[0]],
            2 => ((IPlugField2D<T>)value)[index[0], index[1]],
            3 => ((IPlugField3D<T>)value)[index[0], index[1], index[2]],
            _ => throw new InvalidOperationException()
        };
    }

    /// <summary>The field dimensionality (0-3) and element type exposed by the runtime value.</summary>
    public static bool TryFieldInfo(object value, out int dim, out Type? element)
    {
        var reader = For(value);
        dim = reader.Rank;
        element = reader.Element;
        return dim >= 0;
    }

    /// <summary>The row-major lengths of a runtime value (empty for a 0D scalar).</summary>
    public static int[] ShapeOf(object value) => value is Array array
        ? Enumerable.Range(0, array.Rank).Select(array.GetLength).ToArray()
        : For(value).Shape(value);

    /// <summary>Read one sample at the supplied coordinates, including [] for a scalar.</summary>
    public static object? IndexAt(object value, int[] index) => value is Array array
        ? array.GetValue(index)
        : For(value).Read(value, index);

    /// <summary>Unwrap a 0D field. Other values keep their original shape.</summary>
    public static object? ScalarOf(object value)
    {
        var reader = For(value);
        return reader.Rank == 0 ? reader.Read(value, []) : value;
    }

    /// <summary>
    /// Materializes a runtime value (array or field) into a fresh native array of <paramref name="targetElement"/>
    /// with the same shape, reading element by element. An optional <paramref name="convert"/> is applied to each
    /// element (e.g. an element-type cast). Returns a scalar (not an array) when the value is 0D.
    /// </summary>
    public static object Materialize(object value, Type targetElement, Func<object?, object?>? convert = null)
    {
        var shape = ShapeOf(value);
        if (shape.Length == 0)
        {
            var scalar = ScalarOf(value);
            return convert is null ? scalar! : convert(scalar)!;
        }

        var target = global::System.Array.CreateInstance(targetElement, shape);
        var index = new int[shape.Length];
        long total = 1;
        foreach (var len in shape) total *= len;
        for (long n = 0; n < total; n++)
        {
            object? source = IndexAt(value, index);
            object? destination = convert is null || source is null ? source : convert(source);
            target.SetValue(destination, index);
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return target;
    }

    /// <summary>
    /// Like <see cref="Materialize"/>, but preserves the value's <b>kind</b>: a rank 1-3 input that is a plug
    /// field (an <see cref="IPlugField1D{T}"/>/2D/3D, e.g. a TER Import output) yields the matching field of the new
    /// element, while an array input yields an array and a scalar a scalar. This keeps the existing field-based
    /// pipelines flowing fields (a colour/normal field maps to a field of the new element) instead of silently
    /// switching to a native array. A rank 0 (scalar) value always yields a scalar.
    /// </summary>
    public static object MaterializeLike(object value, Type targetElement, Func<object?, object?>? convert = null)
    {
        bool wasField = TryFieldInfo(value, out int dim, out _);
        object result = Materialize(value, targetElement, convert);
        return wasField && dim is 1 or 2 or 3 && result is global::System.Array ? Wrap(result) : result;
    }

    /// <summary>
    /// Wraps a native scalar/array into the matching ordinary adapter (<see cref="PlugAdapter0D{T}"/>…
    /// <see cref="PlugAdapter3D{T}"/>). A value that is already a field is returned unchanged.
    /// </summary>
    public static object Wrap(object value)
    {
        if (TryFieldInfo(value, out _, out _))
            return value;

        if (value is global::System.Array arr)
        {
            var elementType = arr.GetType().GetElementType()!;
            Type open = arr.Rank switch
            {
                1 => typeof(PlugAdapter1D<>),
                2 => typeof(PlugAdapter2D<>),
                3 => typeof(PlugAdapter3D<>),
                _ => throw new ArgumentException($"Cannot wrap a rank-{arr.Rank} array into a plug field.", nameof(value)),
            };
            var adapterType = open.MakeGenericType(elementType);
            return adapterType.GetConstructor(new[] { arr.GetType() })!.Invoke(new[] { value });
        }

        var scalarAdapter = typeof(PlugAdapter0D<>).MakeGenericType(value.GetType());
        return scalarAdapter.GetConstructor(new[] { value.GetType() })!.Invoke(new[] { value });
    }
}