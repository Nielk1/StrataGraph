using System.Collections.Concurrent;
using System.Numerics;
using StrataGraph.Engine.Core;
using System.Globalization;
using System.Linq;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>The binary math operations a math node can perform.</summary>
public enum MathBinaryOp { Add, Subtract, Multiply, Divide, Modulo }

/// <summary>The unary math operations a math node can perform.</summary>
public enum MathUnaryOp { Negate, Absolute }

/// <summary>
/// Element-wise math over rank-agnostic values (<c>T</c>, <c>T[]</c>, <c>T[,]</c>, a plug field, …), coercing
/// each element to the node's declared output element type <typeparamref name="T"/>. A scalar operand
/// broadcasts to the other's shape; otherwise the two operand shapes must match. This is the "one node per
/// element type, any rank" core behind the math palette: the result is always the node's declared type
/// (C#-style — the declared output type wins), and a non-numeric element raises a conversion fault.
/// </summary>
public static class MathOps
{
    /// <summary>Applies <paramref name="op"/> element-wise to two rank-agnostic numeric values, coercing each element to <typeparamref name="T"/>.</summary>
    public static object Binary<T>(object a, object b, Func<T, T, T> op)
    {
        var shapeA = PlugField.ShapeOf(a);
        var shapeB = PlugField.ShapeOf(b);
        int[] shape; bool scalarA = false, scalarB = false;
        if (SameShape(shapeA, shapeB)) { shape = shapeA; scalarA = scalarB = false; }
        else if (shapeA.Length == 0) { shape = shapeB; scalarA = true; }
        else if (shapeB.Length == 0) { shape = shapeA; scalarB = true; }
        else throw new InvalidOperationException($"Incompatible operand shapes {Describe(shapeA)} and {Describe(shapeB)}.");

        bool wasField = PlugField.TryFieldInfo(a, out _, out _) || PlugField.TryFieldInfo(b, out _, out _);
        if (shape.Length == 0)
            return op(Coerce<T>(a), Coerce<T>(b));

        var target = global::System.Array.CreateInstance(typeof(T), shape);
        var index = new int[shape.Length];
        long total = 1;
        foreach (var len in shape) total *= len;
        for (long n = 0; n < total; n++)
        {
            target.SetValue(op(Coerce<T>(scalarA ? a : PlugField.IndexAt(a, index)!),
                             Coerce<T>(scalarB ? b : PlugField.IndexAt(b, index)!)), index);
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return wasField && shape.Length <= 3 ? PlugField.Wrap(target) : target;
    }

    /// <summary>Applies <paramref name="op"/> element-wise to a rank-agnostic numeric value, coercing each element to <typeparamref name="T"/>.</summary>
    public static object Unary<T>(object value, Func<T, T> op)
    {
        var shape = PlugField.ShapeOf(value);
        bool wasField = PlugField.TryFieldInfo(value, out _, out _);
        if (shape.Length == 0)
            return op(Coerce<T>(value));

        var target = global::System.Array.CreateInstance(typeof(T), shape);
        var index = new int[shape.Length];
        long total = 1;
        foreach (var len in shape) total *= len;
        for (long n = 0; n < total; n++)
        {
            target.SetValue(op(Coerce<T>(PlugField.IndexAt(value, index)!)), index);
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return wasField && shape.Length <= 3 ? PlugField.Wrap(target) : target;
    }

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

    private static bool SameShape(int[] a, int[] b)
        => a.Length == b.Length && a.Zip(b).All(pair => pair.First == pair.Second);

    private static string Describe(int[] shape) => shape.Length == 0 ? "scalar" : string.Join(" x ", shape);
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
