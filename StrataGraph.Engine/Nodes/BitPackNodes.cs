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

    /// <summary>The bit width of an unsigned integer type (its value space); 0 when it is not one.</summary>
    private static int BitCount(Type type) => type switch
    {
        _ when type == typeof(UInt4) => 4,
        _ when Type.GetTypeCode(type) is TypeCode.Byte => 8,
        _ when Type.GetTypeCode(type) is TypeCode.UInt16 => 16,
        _ when Type.GetTypeCode(type) is TypeCode.UInt32 => 32,
        _ when Type.GetTypeCode(type) is TypeCode.UInt64 => 64,
        _ => 0,
    };

    /// <summary>
    /// Packs a Bool array (whose last dimension is <paramref name="bits"/>) into values of
    /// <paramref name="target"/>, dropping that last dimension (see the class remarks for the shape rule).
    /// </summary>
    public static object Pack(global::System.Array source, Type target, int bits)
    {
        int rank = source.Rank;
        if (source.GetType().GetElementType() != typeof(bool))
            throw new ArgumentException($"Expected a Bool array, but got {source.GetType().Name}.", nameof(source));
        int bitDimension = source.GetLength(rank - 1);
        if (bitDimension != bits)
            throw new ArgumentException(
                $"Expected {bits} booleans per value, but the last dimension has {bitDimension}.", nameof(source));

        int outRank = rank - 1;
        if (outRank == 0)
        {
            var one = new bool[bits];
            for (int i = 0; i < bits; i++) one[i] = AsBool(source.GetValue(new[] { i }));
            return MakeValue(one, target, bits);
        }

        var lengths = new int[outRank];
        for (int d = 0; d < outRank; d++) lengths[d] = source.GetLength(d);
        var output = global::System.Array.CreateInstance(target, lengths);
        var index = new int[outRank];
        long total = 1;
        foreach (var length in lengths) total *= length;
        for (long n = 0; n < total; n++)
        {
            var packed = new bool[bits];
            for (int b = 0; b < bits; b++)
                packed[b] = AsBool(source.GetValue(WithLast(index, b)));
            output.SetValue(MakeValue(packed, target, bits), index);
            // Advance the row-major index over the remaining (outer) dimensions.
            for (int d = outRank - 1; d >= 0; d--)
            {
                if (++index[d] < lengths[d]) break;
                index[d] = 0;
            }
        }
        return output;
    }

    private static int[] WithLast(int[] head, int last)
    {
        var index = new int[head.Length + 1];
        global::System.Array.Copy(head, index, head.Length);
        index[head.Length] = last;
        return index;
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
        if (!ctx.TryGetInput<object>("bits", out var value) || value is null)
            return NullValue(); // no data -> null output, the node reports nulled

        object packed;
        try
        {
            packed = Pack(value);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidCastException)
        {
            throw new InvalidOperationException(
                $"Cannot pack bits into {TypeDisplay.Name(_target)}: {ex.Message}", ex);
        }
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = packed });
    }

    private object Pack(object value)
    {
        // Normalize to a native bool array (works for bool[]/bool[,] and IPlugFieldN<bool>), then pack.
        if (!Types.PlugField.TryShape(value, out int dim, out Type? element) || element != typeof(bool) || dim < 1)
            throw new ArgumentException(
                $"Expected a Bool array of at least one dimension, but got {TypeDisplay.Name(value.GetType())}.");
        var boolArray = value is global::System.Array native && native.GetType().GetElementType() == typeof(bool)
            ? native
            : (global::System.Array)Types.PlugField.Materialize(value, typeof(bool));
        return BitPack.Pack(boolArray, _target, _bits);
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
        $"Packs {_bits} booleans into one {TypeDisplay.Name(_target)}: the last dimension of a Bool array must be {_bits} (bit 0 is the first element). bool[{_bits}] → {_target}; bool[a,{_bits}] → {_target}[a]; bool[a,b,{_bits}] → {_target}[a,b].";

    public override IReadOnlyList<PortSpec> Inputs => new[]
    {
        PortSpec.Any("bits", $"A Bool array whose last dimension is {_bits} (one {_bits}-bit value per element of the remaining dimensions)."),
    };

    public override IReadOnlyList<PortSpec> Outputs => new[]
    {
        new PortSpec("value", _target, $"The packed value(s) as {TypeDisplay.Name(_target)} — one fewer dimension than the input array."),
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