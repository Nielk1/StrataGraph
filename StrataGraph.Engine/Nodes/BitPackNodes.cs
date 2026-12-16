using System.Numerics;
using System.Reflection;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Packs numeric values into unsigned integers and discovers the packable unsigned types. Each input is a
/// "value" (any non-negative number, scalar or array, any rank). The first input is a pack <i>pattern</i>: an
/// ordered list of "valueIndex:bitWidth" segments, most-significant first (e.g. "3:1|2:1|1:1|0:1" takes one bit
/// each of values 3, 2, 1 and 0), where a value's <b>lowest</b> bitWidth bits are used. A blank pattern is the
/// default: the least-significant bit of every value, in input order (value 0 -> bit 0, value 1 -> bit 1, and so
/// on). Packing is element-wise, so the output carries the highest input rank with lower-rank values broadcast.
/// </summary>
internal static class BitPack
{
    /// <summary>
    /// The unsigned integer types with a countable value space, each paired with its bit width - the number of
    /// value inputs its packer offers. The bit width is <i>derived</i> from the type, and a type is included only
    /// when it is an unsigned integer with a finite value space, so the family tracks the types rather than a
    /// hard-coded width list.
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
    /// The number of contiguous bits, counted from the least-significant bit, that span the type's whole value
    /// space - i.e. its <c>MaxValue</c> is exactly that many low-order 1-bits (byte = 8, UInt4 = 4). Returns 0
    /// when the type is not an <i>unsigned</i> integer with a gapless value space: a signed type reaches below
    /// zero, a floating-point type is not integral, and a max value that is not one less than a power of two
    /// leaves holes. The width is <i>derived</i> from the type's own static <c>MinValue</c>/<c>MaxValue</c>
    /// (read the same way <see cref="NumberMinMax"/> does) rather than hard-coded per type, so it works for any
    /// number type - including <see cref="UInt4"/>, which only implements <c>INumber&lt;T&gt;</c> and so cannot
    /// be recognised by the integer/unsigned interfaces.
    /// </summary>
    public static int BitCount(Type type)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        if (!type.IsValueType) return 0;
        if (!ImplementsGenericInterface(type, typeof(INumber<>))) return 0;      // a number type at all

        object? min = GetStatic(type, "MinValue");
        object? max = GetStatic(type, "MaxValue");
        if (min is null || max is null) return 0;

        if (!IsNonNegative(min, out ulong low) || low != 0) return 0;
        if (!IsNonNegative(max, out ulong high)) return 0;

        if (high == ulong.MaxValue) return 64;
        ulong count = high + 1;
        return count > 0 && (count & (count - 1)) == 0 ? 63 - BitOperations.LeadingZeroCount(count) : 0;
    }

    private static bool ImplementsGenericInterface(Type type, Type interfaceDefinition)
        => type.GetInterfaces().Any(iface =>
            iface.IsGenericType
            && iface.GetGenericTypeDefinition() == interfaceDefinition
            && iface.GetGenericArguments()[0] == type);

    private static object? GetStatic(Type type, string name)
        => type.GetField(name, BindingFlags.Public | BindingFlags.Static)?.GetValue(null);

    private static bool IsNonNegative(object value, out ulong result)
    {
        try { result = ((IConvertible)value).ToUInt64(System.Globalization.CultureInfo.InvariantCulture); return true; }
        catch { result = 0; return false; }
    }

    /// <summary>
    /// Parses a pack <paramref name="pattern"/> into an ordered list of (value index, bit width) segments,
    /// most-significant first, plus their total bit count. A segment is "valueIndex:bitWidth"; segments are
    /// separated by '|'. A blank <paramref name="pattern"/> is the default: each of the <paramref name="valueCount"/>
    /// values contributes its single least-significant bit, in input order (value 0 -> bit 0, value 1 -> bit 1).
    /// </summary>
    /// <exception cref="FormatException">A segment is malformed (not "index:width") or none were provided.</exception>
    /// <exception cref="ArgumentException">A value index is out of range, a bit width is zero, or the total exceeds the target.</exception>
    public static (List<(int index, int width)> segments, int totalWidth) ParsePattern(string? pattern, int valueCount, int targetBits)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            var defaultSegments = new List<(int index, int width)>();
            for (int i = valueCount - 1; i >= 0; i--)
                defaultSegments.Add((i, 1));   // most-significant first: value{N-1} ... value 0, one bit each
            return (defaultSegments, valueCount);
        }

        var segments = new List<(int index, int width)>();
        int totalWidth = 0;
        foreach (var rawSegment in pattern.Split('|'))
        {
            var segment = rawSegment.Trim();
            if (segment.Length == 0) continue;
            var parts = segment.Split(':');
            if (parts.Length != 2)
                throw new FormatException($"Pattern segment '{segment}' must be 'valueIndex:bitWidth'.");
            if (!int.TryParse(parts[0].Trim(), out int index) || index < 0 || index >= valueCount)
                throw new ArgumentException($"Pattern segment '{segment}': the value index must be 0..{valueCount - 1}.");
            if (!int.TryParse(parts[1].Trim(), out int width) || width <= 0)
                throw new ArgumentException($"Pattern segment '{segment}': the bit width must be at least 1.");
            segments.Add((index, width));
            totalWidth += width;
        }
        if (segments.Count == 0)
            throw new FormatException("The pattern has no segments; use 'valueIndex:bitWidth' (e.g. '1:4|0:4') or leave it blank for the default.");
        if (totalWidth > targetBits)
            throw new ArgumentException($"The pattern packs {totalWidth} bits, more than the target's {targetBits}.");
        return (segments, totalWidth);
    }

    /// <summary>
    /// Packs the <paramref name="values"/> into values of <paramref name="target"/> per the <paramref name="pattern"/>.
    /// The output rank is the highest rank among the values the pattern uses; every lower-rank value - a scalar,
    /// or a shorter array - is broadcast to that shape, and each cell's values are combined into one target value
    /// (most-significant pattern segment first). A null value contributes zero bits and carries no shape.
    /// </summary>
    public static object PackValues(string? pattern, object?[] values, Type target, int valueCount)
    {
        var (segments, _) = ParsePattern(pattern, valueCount, BitCount(target));

        int targetRank = 0;
        var targetShape = Array.Empty<int>();
        foreach (var (valueIndex, _) in segments)
        {
            var value = values[valueIndex];
            if (value is null) continue;
            var shape = Types.PlugField.ShapeOf(value);
            if (shape.Length > targetRank)
            {
                targetRank = shape.Length;
                targetShape = shape;
            }
        }

        // Every used value is a scalar (a value or a 0D field): one packed value.
        if (targetRank == 0)
            return MakeValue(Assemble(segments, values, Array.Empty<int>()), target);

        var output = global::System.Array.CreateInstance(target, targetShape);
        var index = new int[targetRank];
        long total = 1;
        foreach (var length in targetShape) total *= length;
        for (long n = 0; n < total; n++)
        {
            output.SetValue(MakeValue(Assemble(segments, values, index), target), index);
            for (int d = targetRank - 1; d >= 0; d--)
            {
                if (++index[d] < targetShape[d]) break;
                index[d] = 0;
            }
        }
        return output;
    }

    /// <summary>
    /// Combines the pattern's segments at one <paramref name="cell"/> into a single unsigned integer,
    /// most-significant first: segment (valueIndex, width) takes the <c>width</c> lowest bits of value
    /// <c>valueIndex</c> at that cell and places them at the segment's bit position.
    /// </summary>
    private static ulong Assemble(List<(int index, int width)> segments, object?[] values, int[] cell)
    {
        int total = 0;
        foreach (var (_, width) in segments) total += width;
        int position = total;
        ulong packed = 0;
        foreach (var (valueIndex, width) in segments)   // most-significant first
        {
            position -= width;
            ulong bits = ExtractBits(values[valueIndex], cell, width);
            packed |= bits << position;
        }
        return packed;
    }

    /// <summary>
    /// The <paramref name="width"/> lowest bits of a value at <paramref name="cell"/>: a null value contributes
    /// zero, a scalar (value or 0D field) broadcasts to every cell, and an array or field view is read through
    /// the shared <see cref="PlugField"/> projection, trailing-index aligned to the output shape.
    /// </summary>
    private static ulong ExtractBits(object? value, int[] cell, int width)
    {
        if (value is null) return 0;

        object? element;
        var shape = Types.PlugField.ShapeOf(value);
        if (shape.Length == 0)
            element = Types.PlugField.ScalarOf(value);   // a plain scalar, or a 0D field - one value
        else
        {
            if (shape.Length > cell.Length)
                throw new ArgumentException($"A value has {shape.Length} dimensions, more than the output's {cell.Length}.");
            var valueIndex = new int[shape.Length];
            Array.Copy(cell, cell.Length - shape.Length, valueIndex, 0, shape.Length);
            element = Types.PlugField.IndexAt(value, valueIndex);
        }

        ulong number;
        try
        {
            number = ((IConvertible)element!).ToUInt64(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch
        {
            throw new InvalidCastException($"A packed value must be a non-negative integer, but got {element?.GetType().Name ?? "null"}.");
        }
        ulong mask = width >= 64 ? ulong.MaxValue : (1UL << width) - 1;
        return number & mask;
    }

    /// <summary>Builds the target value from a packed unsigned integer (which fits the target's bit width).</summary>
    private static object MakeValue(ulong value, Type target)
    {
        if (target == typeof(UInt4)) return new UInt4((byte)value);
        if (target == typeof(byte)) return (byte)value;
        if (target == typeof(ushort)) return (ushort)value;
        if (target == typeof(uint)) return (uint)value;
        if (target == typeof(ulong)) return value;
        throw new ArgumentException($"Cannot pack values into {target.Name}.", nameof(target));
    }
}

/// <summary>
/// Packs numeric values into an unsigned integer using a pack pattern. The first input is the pattern string;
/// the remaining inputs are the values (any non-negative number, scalar or array). A blank pattern is the
/// default (the least-significant bit of every value, in input order). All values absent passes through as null.
/// </summary>
public sealed class BitPackNode : Node
{
    private readonly Type _target;
    private readonly int _values;

    internal BitPackNode(NodeType type, Type target, int values) : base(type)
    {
        _target = target;
        _values = values;
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();

        string? pattern = ctx.TryGetInput<string>("pattern", out var p) ? p : null;

        object?[] values = new object?[_values];
        for (int i = 0; i < _values; i++)
            values[i] = ctx.TryGetInput<object>($"value{i}", out var value) ? value : null;
        if (values.All(v => v is null))
            return NullValue(); // no data -> null output, the node reports nulled

        object packed;
        try
        {
            packed = BitPack.PackValues(pattern, values, _target, _values);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidCastException)
        {
            throw new InvalidOperationException($"Cannot pack values into {TypeDisplay.Name(_target)}: {ex.Message}", ex);
        }
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = packed });
    }

    private static ValueTask<IReadOnlyDictionary<string, object?>> NullValue()
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null });
}

/// <summary>
/// The type of a <see cref="BitPackNode"/>: a pack pattern plus one "value" input per bit of the target, out to
/// one packed value per row of the highest input rank. One per unsigned integer type
/// (<see cref="BitPackNodeRegistration"/>).
/// </summary>
public sealed class BitPackNodeType : NodeType
{
    private readonly Type _target;
    private readonly int _values;
    private readonly IReadOnlyList<PortSpec> _inputs;

    public BitPackNodeType(string id, Type target, int values) : base(id)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _values = values;

        var inputs = new List<PortSpec>
        {
            new PortSpec("pattern", typeof(string), null, new TextEditor(),
                "How to pack the values: 'valueIndex:bitWidth' segments, most-significant first, e.g. '1:4|0:4' (value 1's low bits, then value 0's). Blank = the least-significant bit of each value, in input order."),
        };
        for (int n = 0; n < _values; n++)
            inputs.Add(PortSpec.Any($"value{n}", $"Value {n} - any non-negative number, scalar or array; the pattern selects which of its bits are used."));
        _inputs = inputs;
    }

    public override string Name => $"Pack {TypeDisplay.Name(_target)}";

    public override string? Description =>
        $"Packs numeric values into one {TypeDisplay.Name(_target)} using a pattern: each 'valueIndex:bitWidth' segment (most-significant first) takes that value's low bits. Blank pattern = the least-significant bit of every value, in input order (value 0 -> bit 0, value 1 -> bit 1, and so on).";

    public override IReadOnlyList<PortSpec> Inputs => _inputs;

    public override IReadOnlyList<PortSpec> Outputs => new[]
    {
        PortSpec.AnyRank("value", _target, $"The packed value(s) as {TypeDisplay.Name(_target)}, one per cell at the highest input rank."),
    };

    public override Node Create() => new BitPackNode(this, _target, _values);
}

/// <summary>
/// The node-registration factory for value-pack nodes: one "Pack {type}" node per unsigned integer type with a
/// countable value space (see <see cref="BitPack.PackableUnsignedInts"/> and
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
