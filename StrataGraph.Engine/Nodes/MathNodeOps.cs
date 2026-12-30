using System.Collections.Concurrent;
using System.Numerics;
using StrataGraph.Engine.Core;
using System.Globalization;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>The binary math operations a math node can perform.</summary>
public enum MathBinaryOp { Add, Subtract, Multiply, Divide, Modulo }

/// <summary>The unary math operations a math node can perform.</summary>
public enum MathUnaryOp { Negate, Absolute }

/// <summary>
/// Element-wise math over rank-agnostic values (<c>T</c>, <c>T[]</c>, <c>T[,]</c>, a plug field, …), coercing
/// each element to the declared output element type and broadcasting compatible axes. This is the "one node per
/// element type, any rank" core behind the math palette: the result is always the node's declared type
/// (C#-style — the declared output type wins), and a non-numeric element raises a conversion fault.
/// </summary>
public static class MathOps
{
    /// <summary>Applies <paramref name="op"/> element-wise to two rank-agnostic numeric values, coercing each element to <typeparamref name="T"/>.</summary>
    public static object Binary<T>(object a, object b, Func<T, T, T> op)
        => Broadcast.Map(typeof(T), [a, b], cell => op(Coerce<T>(cell[0]!), Coerce<T>(cell[1]!)))!;

    /// <summary>Applies <paramref name="op"/> element-wise to a rank-agnostic numeric value, coercing each element to <typeparamref name="T"/>.</summary>
    public static object Unary<T>(object value, Func<T, T> op)
        => Broadcast.Map(typeof(T), [value], cell => op(Coerce<T>(cell[0]!)))!;

    /// <summary>Coerces a single element to <typeparamref name="T"/> through the shared numeric conversion path.</summary>
    private static T Coerce<T>(object element)
    {
        if (element is T t) return t;
        if (element is IConvertible convertible && CastConvert.TryElement(convertible, typeof(T), out var result))
            return (T)result!;
        if (element is IConvertible conv)
            return (T)Convert.ChangeType(conv, typeof(T), CultureInfo.InvariantCulture);
        throw new InvalidCastException($"Cannot convert an element of {element.GetType().Name} to {typeof(T).Name}.");
    }

}

/// <summary>Close the generic arithmetic implementation once per declared element type.</summary>
public static class MathDispatch
{
    private interface IOperations
    {
        object Binary(object a, object b, MathBinaryOp op);
        object Unary(object value, MathUnaryOp op);
    }

    private sealed class Operations<T> : IOperations where T : struct, INumber<T>
    {
        public object Binary(object a, object b, MathBinaryOp op) => MathOps.Binary<T>(a, b, op switch
        {
            MathBinaryOp.Add => static (x, y) => x + y,
            MathBinaryOp.Subtract => static (x, y) => x - y,
            MathBinaryOp.Multiply => static (x, y) => x * y,
            MathBinaryOp.Divide => static (x, y) => x / y,
            MathBinaryOp.Modulo => static (x, y) => x % y,
            _ => throw new ArgumentOutOfRangeException(nameof(op))
        });

        public object Unary(object value, MathUnaryOp op) => MathOps.Unary<T>(value, op switch
        {
            MathUnaryOp.Negate => static x => -x,
            MathUnaryOp.Absolute => static x => T.Abs(x),
            _ => throw new ArgumentOutOfRangeException(nameof(op))
        });
    }

    private static readonly ConcurrentDictionary<Type, IOperations> Cache = new();
    private static IOperations For(Type type) => Cache.GetOrAdd(type, static t =>
        ScalarTypes.IsNumber(t) ? (IOperations)Activator.CreateInstance(typeof(Operations<>).MakeGenericType(t))!
            : throw new NotSupportedException($"Unsupported math element type '{t.Name}'."));

    public static object Binary(object a, object b, Type to, MathBinaryOp op) => For(to).Binary(a, b, op);
    public static object Unary(object value, Type to, MathUnaryOp op) => For(to).Unary(value, op);
}
