using System.Numerics;
using System.Reflection;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Packs booleans into unsigned integers and discovers the packable unsigned types. A value's bits
/// occupy its <b>last</b> dimension (bit 0 is the first element, least significant); packing drops that
/// dimension, so <c>bool[N]</c> → one value, <c>bool[a,N]</c> → <c>T[a]</c>, <c>bool[a,b,N]</c> →
/// <c>T[a,b]</c>. "Countable" means the type is an unsigned integer with a finite, known bit width —
/// that width is exactly the number of booleans its packer consumes.
/// </summary>
internal static class BitPack
{
    /// <summary>
    /// The unsigned integer types with a countable value space, each paired with its bit width — the
    /// number of boolean inputs its packer consumes. The bit width is <i>derived</i> from the type, and
    /// a type is included only when it is an unsigned integer with a finite value space, so the family
    /// tracks the types rather than a hard-coded width list.
    /// </summary>
    public static IEnumerable<(Type type, int bits)> PackableUnsignedInts()
    {
        foreach (var type in CandidateUnsignedInts())
        {
            var bits = BitCount(type);
            if (bits is > 0 and <= 64)
                yield return (type, bits);
        }
    }

    private static IEnumerable<Type> CandidateUnsignedInts()
    {
        yield return typeof(UInt4);
        yield return typeof(byte);
        yield return typeof(ushort);
        yield return typeof(uint);
        yield return typeof(ulong);
    }

    /// <summary>
    /// The number of contiguous bits, counted from the least-significant bit, that span the type's whole
    /// value space — i.e. its <c>MaxValue</c> is exactly that many low-order 1-bits (byte → 8, UInt4 → 4).
    /// Returns 0 when the type is not an <i>unsigned</i> integer with a gapless value space: a signed type
    /// reaches below zero, a floating-point type is not integral, and a max value that is not one less than
    /// a power of two leaves holes. The width is <i>derived</i> from the type's own static
    /// <c>MinValue</c>/<c>MaxValue</c> (read the same way <see cref="NumberMinMax"/> does) rather than
    /// hard-coded per type, so it works for any number type — including <see cref="UInt4"/>, which only
    /// implements <c>INumber&lt;T&gt;</c> and so cannot be recognised by the integer/unsigned interfaces.
    /// </summary>
    public static int BitCount(Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        if (!type.IsValueType) return 0;
        if (!ImplementsGenericInterface(type, typeof(INumber<>))) return 0;      // a number type at all

        object? min = GetStatic(type, "MinValue");
        object? max = GetStatic(type, "MaxValue");
        if (min is null || max is null) return 0;

        // Unsigned: the value space starts at zero. A signed type reaches below zero (a ToUInt64 conversion of
        // a negative value throws), so a MinValue that is not a non-negative ulong means "not unsigned".
        if (!IsNonNegative(min, out ulong low) || low != 0) return 0;
        if (!IsNonNegative(max, out ulong high)) return 0;

        // A solid block of low-order bits means MaxValue == 2^bits - 1, i.e. the value-space size (MaxValue + 1)
        // is a power of two. The widest 64-bit type's MaxValue + 1 wraps to 0, so it is handled separately.
        if (high == ulong.MaxValue) return 64;
        ulong count = high + 1;
        return count > 0 && (count & (count - 1)) == 0 ? 63 - BitOperations.LeadingZeroCount(count) : 0;
    }

    /// <summary>
    /// True when <paramref name="type"/> implements the open generic <paramref name="interfaceDefinition"/>
    /// closed over itself (e.g. <c>INumber&lt;byte&gt;</c>). Reflects over the type's own interfaces rather than
    /// building the closed generic, which would throw for types that do not satisfy its constraint.
    /// </summary>
    private static bool ImplementsGenericInterface(Type type, Type interfaceDefinition)
        => type.GetInterfaces().Any(iface =>
            iface.IsGenericType
            && iface.GetGenericTypeDefinition() == interfaceDefinition
            && iface.GetGenericArguments()[0] == type);

    /// <summary>A public static field's value — how <see cref="NumberMinMax"/> reads <c>MinValue</c>/<c>MaxValue</c>.</summary>
    private static object? GetStatic(Type type, string name)
        => type.GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null);

    /// <summary>
    /// True when <paramref name="value"/> is a non-negative number that fits in a <see cref="ulong"/>, returning
    /// it as <paramref name="result"/>; a signed or out-of-range value fails and yields 0.
    /// </summary>
    private static bool IsNonNegative(object value, out ulong result)
    {
        try { result = ((IConvertible)value).ToUInt64(System.Globalization.CultureInfo.InvariantCulture); return true; }
        catch { result = 0; return false; }
    }

    /// <summary>
    /// Packs the <paramref name="count"/> per-bit boolean values into values of <paramref name="target"/>.
    /// The output rank is the highest rank among the inputs (the "largest input dimension"); every lower-rank
    /// bit — a scalar, or a shorter array — is broadcast to that shape, and the bits are combined element by
    /// element (bit 0 is <c>bits[0]</c>, the least significant). A null bit is treated as all-false.
    /// </summary>
    public static object PackBits(object?[] bits, Type target, int count)
    {
        int targetRank = 0;
        var targetShape = Array.Empty<int>();
        foreach (var bit in bits)
        {
            if (bit is null) continue;
            var shape = Types.PlugField.ShapeOf(bit);
            if (shape.Length > targetRank)
            {
                targetRank = shape.Length;
                targetShape = shape;
            }
        }

        // Every bit is a scalar (a value or a 0D field): one packed value.
        if (targetRank == 0)
        {
            var one = new bool[count];
            for (int b = 0; b < count; b++) one[b] = ReadBit(bits[b], Array.Empty<int>());
            return MakeValue(one, target, count);
        }

        var output = global::System.Array.CreateInstance(target, targetShape);
        var index = new int[targetRank];
        long total = 1;
        foreach (var length in targetShape) total *= length;
        for (long n = 0; n < total; n++)
        {
            var one = new bool[count];
            for (int b = 0; b < count; b++)
                one[b] = ReadBit(bits[b], index);
            output.SetValue(MakeValue(one, target, count), index);
            for (int d = targetRank - 1; d >= 0; d--)
            {
                if (++index[d] < targetShape[d]) break;
                index[d] = 0;
            }
        }
        return output;
    }

    /// <summary>
    /// Reads one bit of a per-bit value at <paramref name="index"/>: a scalar (value or 0D field) broadcasts to
    /// every cell, a null is false, and a 1D/2D/3D array or <see cref="IPlugFieldN{T}"/> view (e.g. the
    /// <see cref="Transformed2D{T}"/> Y-flipped maps the TER import emits) is read through the shared
    /// <see cref="PlugField"/> projection, trailing-index aligned to the output shape.
    /// </summary>
    private static bool ReadBit(object? bit, int[] index)
    {
        if (bit is null) return false;
        if (bit is bool scalar) return scalar;

        var shape = Types.PlugField.ShapeOf(bit);
        if (shape.Length == 0)
            return AsBool(Types.PlugField.ScalarOf(bit));   // a 0D field (IPlugField&lt;bool&gt;) — one value
        if (shape.Length > index.Length)
            throw new ArgumentException($"A bit has {shape.Length} dimensions, more than the output's {index.Length}.");
        var bitIndex = new int[shape.Length];
        Array.Copy(index, index.Length - shape.Length, bitIndex, 0, shape.Length);
        return AsBool(Types.PlugField.IndexAt(bit, bitIndex));
    }

    /// <summary>Reads a boxed element of a Bool array; faults (red) on a non-bool value.</summary>
    private static bool AsBool(object? value)
        => value is bool b ? b : throw new InvalidCastException($"Expected a Bool value, but got {value?.GetType().Name ?? "null"}.");

    /// <summary>Builds the target value from a run of booleans (bit 0 is the first element).</summary>
    private static object MakeValue(bool[] bits, Type target, int count)
    {
        long value = 0;
        for (int i = 0; i < count; i++)
            if (bits[i]) value |= 1L << i;
        if (target == typeof(UInt4)) return new UInt4((byte)value);
        if (target == typeof(byte)) return (byte)value;
        if (target == typeof(ushort)) return (ushort)value;
        if (target == typeof(uint)) return (uint)value;
        if (target == typeof(ulong)) return (ulong)value;
        throw new ArgumentException($"Cannot pack bits into {target.Name}.", nameof(target));
    }
}

/// <summary>
/// Packs a Bool array (last dimension = the target's bit count) into one value per row of the remaining
/// dimensions. Null (or an absent value) passes through as null, and the node reports it as nulled. A
/// value that is not a Bool array, or whose last dimension is not the bit count, faults the node red.
/// </summary>
public sealed class BitPackNode : Node
{
    private readonly Type _target;
    private readonly int _bits;

    internal BitPackNode(NodeType type, Type target, int bits) : base(type)
    {
        _target = target;
        _bits = bits;
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        object?[] bits = new object?[_bits];
        for (int i = 0; i < _bits; i++)
            bits[i] = ctx.TryGetInput<object>($"bit{i}", out var bit) ? bit : null;
        if (bits.All(b => b is null))
            return NullValue(); // no data -> null output, the node reports nulled

        object packed;
        try
        {
            packed = BitPack.PackBits(bits, _target, _bits);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidCastException)
        {
            throw new InvalidOperationException(
                $"Cannot pack bits into {TypeDisplay.Name(_target)}: {ex.Message}", ex);
        }
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = packed });
    }

    private static ValueTask<IReadOnlyDictionary<string, object?>> NullValue()
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null });
}

/// <summary>
/// The type of a <see cref="BitPackNode"/>: a Bool array (last dimension = the bit count) in, one
/// packed value per row of the remaining dimensions out. One per unsigned integer type
/// (<see cref="BitPackNodeRegistration"/>).
/// </summary>
public sealed class BitPackNodeType : NodeType
{
    private readonly Type _target;
    private readonly int _bits;

    public BitPackNodeType(string id, Type target, int bits) : base(id)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _bits = bits;
    }

    public override string Name => $"Pack {TypeDisplay.Name(_target)}";

    public override string? Description =>
        $"Packs {_bits} booleans (bit 0 is the least significant) into one {TypeDisplay.Name(_target)}. Each bit is a Bool[*] — a scalar, an array, or any rank — and the output carries the highest input rank, with lower-rank bits broadcast (three scalars and one Bool[] yield a {_target}[]).";

    public override IReadOnlyList<PortSpec> Inputs =>
        Enumerable.Range(0, _bits).Select(n => PortSpec.AnyRank($"bit{n}", typeof(bool), $"Bit {n}, least-significant first — a Bool, Bool[], or any rank.")).ToArray();

    public override IReadOnlyList<PortSpec> Outputs => new[]
    {
        PortSpec.AnyRank("value", _target, $"The packed value(s) as {TypeDisplay.Name(_target)}, one per cell at the highest input rank."),
    };

    public override Node Create() => new BitPackNode(this, _target, _bits);
}

/// <summary>
/// The node-registration factory for bit-pack nodes: one "Pack {type}" node per unsigned integer type
/// with a countable value space (see <see cref="BitPack.PackableUnsignedInts"/> and
/// <see cref="NodeRegistrationAttribute"/>).
/// </summary>
public static class BitPackNodeRegistration
{
    [NodeRegistration]
    public static IEnumerable<NodeType> Register(ISet<string> existingIds, Type[] inputTypes, Type[] outputTypes)
    {
        foreach (var (type, bits) in BitPack.PackableUnsignedInts())
        {
            var nodeType = new BitPackNodeType($"pack.{TypeDisplay.Name(type).ToLowerInvariant()}", type, bits);
            if (existingIds.Contains(nodeType.Id)) continue;
            yield return nodeType;
        }
    }
}