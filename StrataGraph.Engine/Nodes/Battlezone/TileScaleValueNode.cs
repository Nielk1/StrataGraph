using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>
/// The scale factor a <see cref="TileScale"/> member names, derived from the member's <i>name</i>
/// rather than its underlying file index: the underlying byte is the TER v6 scale <b>index</b> (0-7),
/// but the value the game actually applies is what the name describes — Half → 0.5, OneAndHalf → 1.5,
/// Two → 2.0, ThreeQuarters → 0.75, and so on. This is a specialized enum converter: the value comes
/// from the name, so it stays correct even though the file index and the scale are unrelated (Half is
/// index 6 but factor 0.5; Eight is index 4 but factor 8.0).
/// </summary>
internal static class TileScaleValue
{
    /// <summary>The whole-number scale words (name → factor).</summary>
    private static readonly Dictionary<string, float> Whole = new(StringComparer.Ordinal)
    {
        ["One"] = 1f,
        ["Double"] = 2f, ["Two"] = 2f,
        ["Triple"] = 3f, ["Three"] = 3f,
        ["Quadruple"] = 4f, ["Four"] = 4f,
        ["Five"] = 5f, ["Six"] = 6f, ["Seven"] = 7f,
        ["Eight"] = 8f, ["Nine"] = 9f, ["Ten"] = 10f,
    };

    /// <summary>The scale factor named by <paramref name="name"/> (e.g. "Half" → 0.5, "Two" → 2.0).</summary>
    public static float FromName(string name)
    {
        // "<Word>Quarters" → <Word> × ¼   (ThreeQuarters → 0.75)
        if (name.EndsWith("Quarters", StringComparison.Ordinal) && name.Length > "Quarters".Length)
            return Word(name[..^"Quarters".Length]) * 0.25f;
        if (name == "Quarter") return 0.25f;
        // "<Word>AndHalf" → <Word> + ½     (OneAndHalf → 1.5)
        if (name.EndsWith("AndHalf", StringComparison.Ordinal) && name.Length > "AndHalf".Length)
            return Word(name[..^"AndHalf".Length]) + 0.5f;
        if (name == "Half") return 0.5f;
        return Word(name);
    }

    private static float Word(string word)
        => Whole.TryGetValue(word, out var value)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(word), $"'{word}' does not name a scale factor.");

    /// <summary>The scale factor of a boxed <see cref="TileScale"/>; faults on any other value.</summary>
    public static float Value(object scale)
        => scale is TileScale s
            ? FromName(s.ToString())
            : throw new InvalidCastException($"'{scale}' ({scale?.GetType().Name}) is not a TileScale.");

    /// <summary>Maps every element of a <see cref="TileScale"/> array (any rank) to its scale factor, preserving shape.</summary>
    public static global::System.Array ToFloat(global::System.Array source)
    {
        int rank = source.Rank;
        var lengths = new int[rank];
        for (int d = 0; d < rank; d++)
            lengths[d] = source.GetLength(d);
        var target = global::System.Array.CreateInstance(typeof(float), lengths);
        var index = new int[rank];
        foreach (var element in source)
        {
            target.SetValue(Value(element!), index);
            // Advance the row-major multi-dimensional index (the enumeration order).
            for (int d = rank - 1; d >= 0; d--)
            {
                if (++index[d] < lengths[d]) break;
                index[d] = 0;
            }
        }
        return target;
    }
}

/// <summary>
/// Converts a <see cref="TileScale"/> (or a <see cref="TileScale"/> array of any rank) to its tiling
/// scale factor as a <see cref="float"/>, preserving shape. Null (or an absent value) passes through
/// as null, and the node reports it as nulled. A value that is not a <see cref="TileScale"/> faults
/// the node red.
/// </summary>
public sealed class TileScaleValueNode : Node
{
    internal TileScaleValueNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<object>("scale", out var value) || value is null)
            return NullValue(); // no data -> null output, the node reports nulled

        object converted;
        try
        {
            converted = Types.PlugField.TryFieldInfo(value, out _, out _)
                ? Types.PlugField.MaterializeLike(value, typeof(float), v => TileScaleValue.Value(v!))
                : value is global::System.Array array
                    ? TileScaleValue.ToFloat(array)
                    : TileScaleValue.Value(value);
        }
        catch (Exception ex) when (ex is InvalidCastException or ArgumentOutOfRangeException)
        {
            throw new InvalidOperationException(
                $"Cannot convert {TypeDisplay.Name(value.GetType())} to a scale factor: {ex.Message}", ex);
        }
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = converted });
    }

    private static ValueTask<IReadOnlyDictionary<string, object?>> NullValue()
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null });
}

/// <summary>
/// The "battlezone.tilescale.float" node type: a <see cref="TileScale"/> (scalar or any-rank array)
/// in, its tiling scale factor as a <see cref="float"/> (same shape) out. It lives in the Battlezone
/// group because <see cref="TileScale"/> is a BZ2/BZCC (TER v6) concept.
/// </summary>
[NodeExport]
public sealed class TileScaleValueNodeType : NodeType
{
    public TileScaleValueNodeType() : base("battlezone.tilescale.float") { }

    public override string Name => $"TileScale to {TypeDisplay.Name(typeof(float))}";

    public override string? Description =>
        "Converts a TileScale to its tiling scale factor as a Float32, derived from the member name (Half → 0.5, Two → 2.0, ThreeQuarters → 0.75, …). Accepts a TileScale or a TileScale array of any rank and returns the same shape.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        // T[*]: the input rank is whatever the value carries — a TileScale, a TileScale[]/[,] or a TileScale field —
        // so one node serves every dimension, and the label reads "TileScale[*]" instead of the generic "Any".
        PortSpec.AnyRank("scale", typeof(TileScale), "A TileScale, or a TileScale array of any rank (e.g. a TER Import 'scale' output)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        // T[*]: the output rank tracks the input (a TileScale in → a Float32 out, a TileScale[,] in → a Float32[,] out),
        // so one node serves every dimension. Display: "Float32[*]".
        PortSpec.AnyRank("value", typeof(float), "The tiling scale factor as a Float32, at the same rank as the input."),
    };

    public override Node Create() => new TileScaleValueNode(this);
}