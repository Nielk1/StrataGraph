using System.Linq;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Rank-agnostic sequence helpers behind the <c>seq.*</c> Linq-ish collection nodes. A value of any rank
/// (a scalar, a <c>T[]</c>, a <c>T[,]</c>, a plug field, …) is viewed as a flat sequence of its elements in
/// row-major order; a scalar is a one-element sequence. Null is null-as-data: an absent/null input is an
/// empty sequence, and reductions over an empty sequence yield null rather than aborting the run.
/// </summary>
internal static class SeqOps
{
    /// <summary>
    /// Views <paramref name="value"/> as a flat sequence of its elements in row-major order. A null value is an
    /// empty sequence; a scalar (0D plug) is a single-element sequence; an array or plug field yields one entry
    /// per element. Null elements are preserved (they stay null in the result).
    /// </summary>
    public static object?[] Flatten(object? value)
    {
        if (value is null) return Array.Empty<object?>();
        var shape = PlugField.ShapeOf(value);
        if (shape.Length == 0)
            return new object?[] { PlugField.ScalarOf(value) };

        var index = new int[shape.Length];
        long total = 1;
        foreach (var length in shape) total *= length;
        var parts = new object?[total];
        for (long n = 0; n < total; n++)
        {
            parts[n] = PlugField.IndexAt(value, index);
            for (int d = shape.Length - 1; d >= 0; d--)
            {
                if (++index[d] < shape[d]) break;
                index[d] = 0;
            }
        }
        return parts;
    }

    /// <summary>The element count of a value's sequence view (0 for null).</summary>
    public static int Count(object? value) => Flatten(value).Length;

    /// <summary>The first element, or null for an empty sequence.</summary>
    public static object? First(object? value)
    {
        var elements = Flatten(value);
        return elements.Length == 0 ? null : elements[0];
    }

    /// <summary>The last element, or null for an empty sequence.</summary>
    public static object? Last(object? value)
    {
        var elements = Flatten(value);
        return elements.Length == 0 ? null : elements[^1];
    }

    /// <summary>The sum of the elements, coerced to a common double; null for an empty sequence (null elements skipped).</summary>
    public static object? Sum(object? value)
    {
        double sum = 0; var any = false;
        foreach (var element in Flatten(value))
        {
            if (element is null) continue;
            sum += ToDouble(element); any = true;
        }
        return any ? sum : (object?)null;
    }

    /// <summary>The smallest element (by <see cref="IComparable"/>), or null for an empty sequence.</summary>
    public static object? Min(object? value)
    {
        object? best = null; var found = false;
        foreach (var element in Flatten(value))
        {
            if (element is null) continue;
            if (!found || Compare(element, best) < 0) { best = element; found = true; }
        }
        return best;
    }

    /// <summary>The largest element (by <see cref="IComparable"/>), or null for an empty sequence.</summary>
    public static object? Max(object? value)
    {
        object? best = null; var found = false;
        foreach (var element in Flatten(value))
        {
            if (element is null) continue;
            if (!found || Compare(element, best) > 0) { best = element; found = true; }
        }
        return best;
    }

    /// <summary>The first <paramref name="count"/> elements (clamped to the sequence length), as an array.</summary>
    public static object Take(object? value, int count)
        => ToArray(Flatten(value).Take(Math.Max(0, count)).ToArray(), ElementTypeOf(value));

    /// <summary>All but the first <paramref name="count"/> elements (clamped), as an array.</summary>
    public static object Skip(object? value, int count)
        => ToArray(Flatten(value).Skip(Math.Max(0, count)).ToArray(), ElementTypeOf(value));

    /// <summary>The elements in reverse order, as an array.</summary>
    public static object Reverse(object? value)
        => ToArray(Flatten(value).Reverse().ToArray(), ElementTypeOf(value));

    /// <summary>The distinct elements, in first-occurrence order, as an array.</summary>
    public static object Distinct(object? value)
        => ToArray(Flatten(value).Distinct().ToArray(), ElementTypeOf(value));

    /// <summary>A generated sequence <c>[start, start+1, …, start+count-1]</c>, as an <c>int[]</c>.</summary>
    public static object Range(int start, int count)
    {
        count = Math.Max(0, count);
        var result = new int[count];
        for (int i = 0; i < count; i++) result[i] = start + i;
        return result;
    }

    /// <summary>A sequence of <paramref name="count"/> copies of <paramref name="value"/>, as an array.</summary>
    public static object Repeat(object? value, int count)
        => ToArray(Enumerable.Repeat(value, Math.Max(0, count)).ToArray(), value?.GetType() ?? typeof(object));

    /// <summary>
    /// The element type a sequence node should present its result as: the input's element type when it has one
    /// (so a <c>float[]</c> in yields a <c>float[]</c> out), otherwise <see cref="object"/> (e.g. an empty or
    /// null input, or a generator with no input to inspect).
    /// </summary>
    private static Type ElementTypeOf(object? value)
    {
        if (value is null) return typeof(object);
        if (PlugField.TryShape(value, out int dim, out Type? element) && dim >= 0 && element is not null)
            return element;
        return typeof(object);
    }

    private static double ToDouble(object element)
        => element is IConvertible c
            ? c.ToDouble(System.Globalization.CultureInfo.InvariantCulture)
            : throw new InvalidCastException($"Cannot convert a value of {element.GetType().Name} to a number.");

    private static int Compare(object a, object? b)
        => a is IComparable comparable && b is not null
            ? comparable.CompareTo(b)
            : throw new InvalidOperationException("Sequence elements must be mutually comparable for Min/Max.");

    /// <summary>
    /// Builds a native array of the elements, using the first non-null element's type as the element type (so a
    /// sequence of <c>float</c> yields a <c>float[]</c>, not an <c>object[]</c>); falls back to <c>object[]</c>.
    /// </summary>
    private static object ToArray(object?[] elements)
        => ToArray(elements, typeof(object));

    /// <summary>
    /// Builds a native array of <paramref name="elements"/> typed as <paramref name="elementType"/> (falling back
    /// to <c>object</c> when null), converting each element to the target type. Used by the generators that know
    /// their element type up front (e.g. <c>seq.range</c> → <c>int[]</c>), so an empty result is still correctly typed.
    /// </summary>
    private static object ToArray(object?[] elements, Type elementType)
    {
        var array = global::System.Array.CreateInstance(elementType, elements.Length);
        for (int i = 0; i < elements.Length; i++)
            array.SetValue(ValueConvert.Change(elements[i], elementType), i);
        return array;
    }
}

/// <summary>
/// A sequence node whose computation is a body function: the node type supplies the ports and the body; the
/// node just runs it. Keeps the <c>seq.*</c> node types terse (each is a few lines of ports + a lambda).
/// </summary>
public sealed class SequenceFunctionNode : Node
{
    private readonly Func<EvaluationContext, CancellationToken, ValueTask<IReadOnlyDictionary<string, object?>>> _body;

    internal SequenceFunctionNode(NodeType type, Func<EvaluationContext, CancellationToken, ValueTask<IReadOnlyDictionary<string, object?>>> body)
        : base(type)
    {
        _body = body;
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
        => _body(ctx, cancellation);
}

/// <summary>
/// Base of the <c>seq.*</c> Linq-ish collection nodes: every one lives in the "Sequence" palette group and is
/// built from an id, a display name, a description, its ports, and a computation body. The value port is Any
/// (a rank-agnostic sequence: scalar, array or plug field); reductions read it through <see cref="SeqOps"/>.
/// </summary>
public abstract class SequenceFunctionNodeType : NodeType
{
    private readonly string _name;
    private readonly string? _description;
    private readonly IReadOnlyList<PortSpec> _inputs;
    private readonly IReadOnlyList<PortSpec> _outputs;
    private readonly Func<EvaluationContext, CancellationToken, ValueTask<IReadOnlyDictionary<string, object?>>> _body;

    protected SequenceFunctionNodeType(
        string id, string name, string? description,
        IReadOnlyList<PortSpec> inputs, IReadOnlyList<PortSpec> outputs,
        Func<EvaluationContext, CancellationToken, ValueTask<IReadOnlyDictionary<string, object?>>> body)
        : base(id)
    {
        _name = name;
        _description = description;
        _inputs = inputs;
        _outputs = outputs;
        _body = body;
    }

    public override string Name => _name;
    public override string? Description => _description;
    public override string Group => "Sequence";
    public override IReadOnlyList<PortSpec> Inputs => _inputs;
    public override IReadOnlyList<PortSpec> Outputs => _outputs;
    public override Node Create() => new SequenceFunctionNode(this, _body);
/// <summary>The "seq.count" node: the number of elements in a sequence, as an int.</summary>
[NodeExport]
public sealed class SeqCountNodeType : SequenceFunctionNodeType
{
    public SeqCountNodeType() : base("seq.count", "Count", "The number of elements in a sequence (a scalar counts as one).",
        new[] { PortSpec.Any("value", "The sequence (any rank: scalar, array or plug field).") },
        new[] { new PortSpec("count", typeof(int), "The element count.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("count", SeqOps.Count(SeqNodeHelpers.Pick(ctx)))); }) { }
}

/// <summary>The "seq.first" node: the first element of a sequence (Any), or null when empty.</summary>
[NodeExport]
public sealed class SeqFirstNodeType : SequenceFunctionNodeType
{
    public SeqFirstNodeType() : base("seq.first", "First", "The first element of a sequence; null when the sequence is empty.",
        new[] { PortSpec.Any("value", "The sequence (any rank).") },
        new[] { PortSpec.Any("value", "The first element (Any); null when empty.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("value", SeqOps.First(SeqNodeHelpers.Pick(ctx)))); }) { }
}

/// <summary>The "seq.last" node: the last element of a sequence (Any), or null when empty.</summary>
[NodeExport]
public sealed class SeqLastNodeType : SequenceFunctionNodeType
{
    public SeqLastNodeType() : base("seq.last", "Last", "The last element of a sequence; null when the sequence is empty.",
        new[] { PortSpec.Any("value", "The sequence (any rank).") },
        new[] { PortSpec.Any("value", "The last element (Any); null when empty.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("value", SeqOps.Last(SeqNodeHelpers.Pick(ctx)))); }) { }
}

/// <summary>The "seq.sum" node: the sum of a sequence's elements (as a double), or null when empty.</summary>
[NodeExport]
public sealed class SeqSumNodeType : SequenceFunctionNodeType
{
    public SeqSumNodeType() : base("seq.sum", "Sum", "The sum of a sequence's elements (coerced to a common double); null when empty.",
        new[] { PortSpec.Any("value", "The sequence of numbers (any rank).") },
        new[] { new PortSpec("sum", typeof(double), "The sum (double); null when empty.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("sum", SeqOps.Sum(SeqNodeHelpers.Pick(ctx)))); }) { }
}

/// <summary>The "seq.min" node: the smallest element of a sequence (Any), or null when empty.</summary>
[NodeExport]
public sealed class SeqMinNodeType : SequenceFunctionNodeType
{
    public SeqMinNodeType() : base("seq.min", "Min", "The smallest element of a sequence (elements must be mutually comparable); null when empty.",
        new[] { PortSpec.Any("value", "The sequence (any rank).") },
        new[] { PortSpec.Any("value", "The smallest element (Any); null when empty.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("value", SeqOps.Min(SeqNodeHelpers.Pick(ctx)))); }) { }
}

/// <summary>The "seq.max" node: the largest element of a sequence (Any), or null when empty.</summary>
[NodeExport]
public sealed class SeqMaxNodeType : SequenceFunctionNodeType
{
    public SeqMaxNodeType() : base("seq.max", "Max", "The largest element of a sequence (elements must be mutually comparable); null when empty.",
        new[] { PortSpec.Any("value", "The sequence (any rank).") },
        new[] { PortSpec.Any("value", "The largest element (Any); null when empty.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("value", SeqOps.Max(SeqNodeHelpers.Pick(ctx)))); }) { }
}

/// <summary>The "seq.take" node: the first N elements of a sequence, as an array.</summary>
[NodeExport]
public sealed class SeqTakeNodeType : SequenceFunctionNodeType
{
    public SeqTakeNodeType() : base("seq.take", "Take", "The first N elements of a sequence (N is clamped to the sequence length), as an array.",
        new[] { PortSpec.Any("value", "The sequence (any rank)."),
                new PortSpec("count", typeof(int), 1, new NumberEditor(), "How many elements to take.") },
        new[] { new PortSpec("values", typeof(object), "The taken elements, as an array.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("values", SeqOps.Take(SeqNodeHelpers.Pick(ctx), SeqNodeHelpers.Int(ctx, "count")))); }) { }
}

/// <summary>The "seq.skip" node: all but the first N elements of a sequence, as an array.</summary>
[NodeExport]
public sealed class SeqSkipNodeType : SequenceFunctionNodeType
{
    public SeqSkipNodeType() : base("seq.skip", "Skip", "All but the first N elements of a sequence (N is clamped to the sequence length), as an array.",
        new[] { PortSpec.Any("value", "The sequence (any rank)."),
                new PortSpec("count", typeof(int), 1, new NumberEditor(), "How many elements to skip.") },
        new[] { new PortSpec("values", typeof(object), "The remaining elements, as an array.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("values", SeqOps.Skip(SeqNodeHelpers.Pick(ctx), SeqNodeHelpers.Int(ctx, "count")))); }) { }
}

/// <summary>The "seq.reverse" node: a sequence's elements in reverse order, as an array.</summary>
[NodeExport]
public sealed class SeqReverseNodeType : SequenceFunctionNodeType
{
    public SeqReverseNodeType() : base("seq.reverse", "Reverse", "A sequence's elements in reverse order, as an array.",
        new[] { PortSpec.Any("value", "The sequence (any rank).") },
        new[] { new PortSpec("values", typeof(object), "The reversed elements, as an array.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("values", SeqOps.Reverse(SeqNodeHelpers.Pick(ctx)))); }) { }
}

/// <summary>The "seq.distinct" node: a sequence's distinct elements, in first-occurrence order, as an array.</summary>
[NodeExport]
public sealed class SeqDistinctNodeType : SequenceFunctionNodeType
{
    public SeqDistinctNodeType() : base("seq.distinct", "Distinct", "A sequence's distinct elements, in first-occurrence order, as an array.",
        new[] { PortSpec.Any("value", "The sequence (any rank).") },
        new[] { new PortSpec("values", typeof(object), "The distinct elements, as an array.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("values", SeqOps.Distinct(SeqNodeHelpers.Pick(ctx)))); }) { }
}

/// <summary>The "seq.range" node: a generated [start, start+1, …] sequence, as an int[].</summary>
[NodeExport]
public sealed class SeqRangeNodeType : SequenceFunctionNodeType
{
    public SeqRangeNodeType() : base("seq.range", "Range", "A generated sequence [start, start+1, …, start+count-1], as an int[].",
        new[] { new PortSpec("start", typeof(int), 0, new NumberEditor(), "The first value."),
                new PortSpec("count", typeof(int), 10, new NumberEditor(), "How many values.") },
        new[] { new PortSpec("values", typeof(int[]), "The generated sequence.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("values", SeqOps.Range(SeqNodeHelpers.Int(ctx, "start"), SeqNodeHelpers.Int(ctx, "count")))); }) { }
}

/// <summary>The "seq.repeat" node: a sequence of N copies of a value, as an array.</summary>
[NodeExport]
public sealed class SeqRepeatNodeType : SequenceFunctionNodeType
{
    public SeqRepeatNodeType() : base("seq.repeat", "Repeat", "A sequence of N copies of a value, as an array.",
        new[] { PortSpec.Any("value", "The value to repeat."),
                new PortSpec("count", typeof(int), 1, new NumberEditor(), "How many copies.") },
        new[] { new PortSpec("values", typeof(object), "The repeated values, as an array.") },
        (ctx, ct) => { ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(SeqNodeHelpers.One("values", SeqOps.Repeat(SeqNodeHelpers.Pick(ctx), SeqNodeHelpers.Int(ctx, "count")))); }) { }
}

/// <summary>Shared helpers for the <c>seq.*</c> node bodies: read an Any input, read an int parameter, wrap a result.</summary>
internal static class SeqNodeHelpers
{
    /// <summary>The raw "value" input (null when absent or null).</summary>
    public static object? Pick(EvaluationContext ctx)
        => ctx.TryGetInput<object>("value", out var value) ? value : null;

    /// <summary>An int parameter slot (inline, pinned or wired); 0 when absent.</summary>
    public static int Int(EvaluationContext ctx, string name)
        => ctx.TryGetInput<object>(name, out var value) && value is not null
            ? System.Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture)
            : 0;

    /// <summary>A single-output result dictionary.</summary>
    public static IReadOnlyDictionary<string, object?> One(string name, object? value)
        => new Dictionary<string, object?>(StringComparer.Ordinal) { [name] = value };
}
}