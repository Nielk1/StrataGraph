using System.Linq;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Outputs the size of each dimension of a value (as int32), up to the node's documented rank. A scalar
/// yields 1 on every dimension; a 1-D array of <c>n</c> yields <c>n</c> on its first dimension (and 1 on any
/// further documented dimensions); a 2-D array yields its two sizes, and so on. A value with more dimensions
/// than the node documents contributes only its leading (documented) dimensions.
/// (A small, deliberate oddity: one node per rank, each taking a single Any input.)
/// </summary>
public sealed class DimensionsNode : Node
{
    private readonly int _dims;

    internal DimensionsNode(NodeType type, int dims) : base(type)
    {
        _dims = dims;
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (ctx.TryGetInput<object>("value", out var input) && input is not null)
        {
            var shape = PlugField.ShapeOf(input);
            for (int d = 0; d < _dims; d++)
                outputs[$"dim{d}"] = d < shape.Length ? shape[d] : 1;
        }
        else
        {
            for (int d = 0; d < _dims; d++)
                outputs[$"dim{d}"] = null;
        }
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(outputs);
    }
}

/// <summary>The type of a <see cref="DimensionsNode"/> at a fixed documented rank (<paramref name="dims"/> dimensions).</summary>
public sealed class DimensionsNodeType : NodeType
{
    private readonly int _dims;
    private readonly IReadOnlyList<PortSpec> _outputs;

    public DimensionsNodeType(string id, int dims) : base(id)
    {
        if (dims < 1) throw new ArgumentOutOfRangeException(nameof(dims), dims, "A Dimensions node documents at least one dimension.");
        _dims = dims;
        _outputs = Enumerable.Range(0, dims)
            .Select(d => new PortSpec($"dim{d}", typeof(int), $"The size of dimension {d} of the value (1 when it has no such dimension)."))
            .ToArray();
    }

    public override string Name => $"Dimensions{RankSuffix(_dims)}";

    /// <summary>The palette category (the id "dimensions{N}" has no family dot, so it would otherwise fall into "Other").</summary>
    public override string Group => "Dimensions";

    public override string? Description =>
        $"The size of each dimension of the value, as int32, up to this node's {_dims} documented dimension(s). " +
        $"A missing dimension reports 1 (so a scalar is all 1s); a value with more dimensions than this node " +
        $"documents contributes only its leading ones.";

    public override string? PaletteDescription => $"Dimension sizes (first {_dims}) of any value, as int32.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.Any("value", "Any value: a scalar, an array, or a plug field."),
    };

    public override IReadOnlyList<PortSpec> Outputs => _outputs;

    public override Node Create() => new DimensionsNode(this, _dims);

    /// <summary>The array-rank suffix for a dimensionality: 1 → "[]", 2 → "[,]", 3 → "[,,]", …</summary>
    private static string RankSuffix(int dims) => $"[{new string(',', dims - 1)}]";
}

/// <summary>
/// The node-registration factory for the Dimensions family: one node per array rank present in the workflow
/// (rank ≥ 1; a scalar is ignored) — e.g. a <c>Dimensions[]</c> when a 1-D array is in use and a
/// <c>Dimensions[,]</c> when a 2-D array is in use.
/// </summary>
public static class DimensionsNodeRegistration
{
    [NodeRegistration]
    public static IEnumerable<NodeType> Register(ISet<string> existingIds, Type[] inputTypes, Type[] outputTypes)
    {
        var ranks = new HashSet<int>();
        foreach (var type in inputTypes.Concat(outputTypes).Distinct())
        {
            var rank = AnyRank.RankOf(type);
            if (rank >= 1) ranks.Add(rank);
        }
        foreach (var rank in ranks.OrderBy(r => r))
        {
            var nodeType = new DimensionsNodeType($"dimensions{rank}", rank);
            if (existingIds.Contains(nodeType.Id)) continue;
            yield return nodeType;
        }
    }
}