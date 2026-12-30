namespace StrataGraph.Engine.Types;

/// <summary>Element-wise operations on scalars, rectangular arrays and plug fields.</summary>
public static class Broadcast
{
    /// <summary>
    /// Align trailing axes, repeating missing axes and length-one axes. The callback gets one
    /// scalar per operand. Its argument buffer is reused and must not be retained or modified.
    /// A null operand is a scalar null. Callers decide how to handle missing inputs.
    /// </summary>
    public static object? Map(Type element, IReadOnlyList<object?> operands, Func<object?[], object?> apply,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (operands.Count == 0) throw new ArgumentException("Supply at least one operand.", nameof(operands));
        var shapes = operands.Select(v => v is null ? Array.Empty<int>() : PlugField.ShapeOf(v)).ToArray();
        var shape = CommonShape(shapes);
        var values = new object?[operands.Count];
        var indices = new int[operands.Count][];
        bool field = false;
        for (int i = 0; i < operands.Count; i++)
        {
            if (operands[i] is not { } value) continue;
            if (shapes[i].Length == 0)
                values[i] = PlugField.ScalarOf(value);
            else
            {
                field |= PlugField.TryFieldInfo(value, out _, out _);
                indices[i] = new int[shapes[i].Length];
            }
        }
        if (shape.Length == 0) return apply(values);

        var output = Array.CreateInstance(element, shape);
        var index = new int[shape.Length];
        for (long n = 0; n < output.LongLength; n++)
        {
            if ((n & 1023) == 0) cancellation.ThrowIfCancellationRequested();
            for (int i = 0; i < operands.Count; i++)
            {
                if (indices[i] is not { } source) continue;
                int offset = shape.Length - source.Length;
                for (int d = 0; d < source.Length; d++)
                    source[d] = shapes[i][d] == 1 ? 0 : index[offset + d];
                values[i] = PlugField.IndexAt(operands[i]!, source);
            }
            output.SetValue(apply(values), index);
            Advance(index, shape);
        }
        return field && shape.Length <= 3 ? PlugField.Wrap(output) : output;
    }

    private static int[] CommonShape(int[][] shapes)
    {
        int rank = shapes.Max(s => s.Length);
        var result = Enumerable.Repeat(1, rank).ToArray();
        foreach (var shape in shapes)
        {
            int offset = rank - shape.Length;
            for (int d = 0; d < shape.Length; d++)
            {
                if (shape[d] == 1) continue;
                ref int length = ref result[offset + d];
                if (length != 1 && length != shape[d])
                {
                    var sizes = shapes.Select(s => s.Length == 0 ? "scalar" : $"[{string.Join(",", s)}]");
                    throw new InvalidOperationException($"Incompatible operand shapes {string.Join(" and ", sizes)}. " +
                        $"Axis {offset + d} has lengths {length} and {shape[d]}.");
                }
                length = shape[d]; // A zero-length axis stays empty when paired with one.
            }
        }
        return result;
    }

    /// <summary>Visit one operand in row-major order. Allows short-circuit reductions over lazy fields.</summary>
    public static IEnumerable<object?> Elements(object value)
    {
        var shape = PlugField.ShapeOf(value);
        if (shape.Length == 0)
        {
            yield return PlugField.ScalarOf(value);
            yield break;
        }
        if (shape.Contains(0)) yield break;
        var index = new int[shape.Length];
        do { yield return PlugField.IndexAt(value, index); }
        while (Advance(index, shape));
    }

    private static bool Advance(int[] index, int[] shape)
    {
        for (int d = shape.Length - 1; d >= 0; d--)
        {
            if (++index[d] < shape[d]) return true;
            index[d] = 0;
        }
        return false;
    }
}
