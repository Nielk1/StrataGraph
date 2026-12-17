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

    /// <summary>Coerces a single element to <typeparamref name="T"/> via the engine's numeric converter table (which knows <see cref="UInt4"/>).</summary>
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

/// <summary>
/// Dispatches a math operation to the declared element type's natural operators (C# semantics): the small
/// integer types widen to <c>int</c> for the arithmetic and are cast back to the declared type; the wider
/// integers, floating-point and the custom <see cref="UInt4"/> use their own operators. Out-of-range integer
/// results and divide/modulo by zero surface as the corresponding runtime fault (the evaluator marks the run failed).
/// </summary>
public static class MathDispatch
{
    /// <summary>Applies a binary math operation, dispatching on the target element type.</summary>
    public static object Binary(object a, object b, Type to, MathBinaryOp op)
        => to switch
        {
            Type t when t == typeof(sbyte) => MathOps.Binary(a, b, (Func<sbyte, sbyte, sbyte>)((x, y) => (sbyte)Int(op, x, y))),
            Type t when t == typeof(byte) => MathOps.Binary(a, b, (Func<byte, byte, byte>)((x, y) => (byte)Int(op, x, y))),
            Type t when t == typeof(short) => MathOps.Binary(a, b, (Func<short, short, short>)((x, y) => (short)Int(op, x, y))),
            Type t when t == typeof(int) => MathOps.Binary(a, b, (Func<int, int, int>)((x, y) => Int(op, x, y))),
            Type t when t == typeof(uint) => MathOps.Binary(a, b, (Func<uint, uint, uint>)((x, y) => UInt(op, x, y))),
            Type t when t == typeof(ulong) => MathOps.Binary(a, b, (Func<ulong, ulong, ulong>)((x, y) => ULong(op, x, y))),
            Type t when t == typeof(float) => MathOps.Binary(a, b, (Func<float, float, float>)((x, y) => F(op, x, y))),
            Type t when t == typeof(double) => MathOps.Binary(a, b, (Func<double, double, double>)((x, y) => D(op, x, y))),
            Type t when t == typeof(UInt4) => MathOps.Binary(a, b, (Func<UInt4, UInt4, UInt4>)((x, y) => U4(op, x, y))),
            _ => throw new NotSupportedException($"Unsupported math element type '{to.Name}'.")
        };

    /// <summary>Applies a unary math operation, dispatching on the target element type (unsigned types' Absolute is the identity).</summary>
    public static object Unary(object value, Type to, MathUnaryOp op)
        => to switch
        {
            Type t when t == typeof(sbyte) => MathOps.Unary(value, (Func<sbyte, sbyte>)((x) => (sbyte)(op == MathUnaryOp.Negate ? -x : Math.Abs(x)))),
            Type t when t == typeof(byte) => MathOps.Unary(value, (Func<byte, byte>)((x) => op == MathUnaryOp.Negate ? (byte)(0 - x) : x)),
            Type t when t == typeof(short) => MathOps.Unary(value, (Func<short, short>)((x) => (short)(op == MathUnaryOp.Negate ? -x : Math.Abs(x)))),
            Type t when t == typeof(int) => MathOps.Unary(value, (Func<int, int>)((x) => op == MathUnaryOp.Negate ? -x : Math.Abs(x))),
            Type t when t == typeof(uint) => MathOps.Unary(value, (Func<uint, uint>)((x) => op == MathUnaryOp.Negate ? 0 - x : x)),
            Type t when t == typeof(ulong) => MathOps.Unary(value, (Func<ulong, ulong>)((x) => op == MathUnaryOp.Negate ? 0 - x : x)),
            Type t when t == typeof(float) => MathOps.Unary(value, (Func<float, float>)((x) => op == MathUnaryOp.Negate ? -x : Math.Abs(x))),
            Type t when t == typeof(double) => MathOps.Unary(value, (Func<double, double>)((x) => op == MathUnaryOp.Negate ? -x : Math.Abs(x))),
            Type t when t == typeof(UInt4) => MathOps.Unary(value, (Func<UInt4, UInt4>)((x) => op == MathUnaryOp.Negate ? -x : x)),
            _ => throw new NotSupportedException($"Unsupported math element type '{to.Name}'.")
        };
    private static int Int(MathBinaryOp op, int x, int y)
        => op switch
        {
            MathBinaryOp.Add => x + y,
            MathBinaryOp.Subtract => x - y,
            MathBinaryOp.Multiply => x * y,
            MathBinaryOp.Divide => x / y,
            MathBinaryOp.Modulo => x % y,
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown binary math operation.")
        };

    private static uint UInt(MathBinaryOp op, uint x, uint y)
        => op switch
        {
            MathBinaryOp.Add => x + y,
            MathBinaryOp.Subtract => x - y,
            MathBinaryOp.Multiply => x * y,
            MathBinaryOp.Divide => x / y,
            MathBinaryOp.Modulo => x % y,
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown binary math operation.")
        };

    private static ulong ULong(MathBinaryOp op, ulong x, ulong y)
        => op switch
        {
            MathBinaryOp.Add => x + y,
            MathBinaryOp.Subtract => x - y,
            MathBinaryOp.Multiply => x * y,
            MathBinaryOp.Divide => x / y,
            MathBinaryOp.Modulo => x % y,
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown binary math operation.")
        };

    private static float F(MathBinaryOp op, float x, float y)
        => op switch
        {
            MathBinaryOp.Add => x + y,
            MathBinaryOp.Subtract => x - y,
            MathBinaryOp.Multiply => x * y,
            MathBinaryOp.Divide => x / y,
            MathBinaryOp.Modulo => x % y,
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown binary math operation.")
        };

    private static double D(MathBinaryOp op, double x, double y)
        => op switch
        {
            MathBinaryOp.Add => x + y,
            MathBinaryOp.Subtract => x - y,
            MathBinaryOp.Multiply => x * y,
            MathBinaryOp.Divide => x / y,
            MathBinaryOp.Modulo => x % y,
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown binary math operation.")
        };

    private static UInt4 U4(MathBinaryOp op, UInt4 x, UInt4 y)
        => op switch
        {
            MathBinaryOp.Add => x + y,
            MathBinaryOp.Subtract => x - y,
            MathBinaryOp.Multiply => x * y,
            MathBinaryOp.Divide => x / y,
            MathBinaryOp.Modulo => x % y,
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown binary math operation.")
        };
}

