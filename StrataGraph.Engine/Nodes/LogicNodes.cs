using System.Globalization;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// Inverts every boolean it receives. Its ports are <c>Bool[*]</c> (a rank-agnostic plug,
/// <see cref="AnyRank{bool}"/>), so this ONE node handles a scalar <c>bool</c>, a <c>bool[]</c>, a <c>bool[,]</c>,
/// or any number of dimensions: it reads whatever rank the input is, negates each element, and emits the same
/// rank — instead of a separate Not node per array dimension.
/// </summary>
public sealed class NotNode : Node
{
    internal NotNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<object>("value", out var value) || value is null)
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null });

        var result = Broadcast.Map(typeof(bool), [value], cell => !ToBool(cell[0]), cancellation);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = result });
    }

    private static bool ToBool(object? element)
        => element is bool b ? b : Convert.ToBoolean(element, CultureInfo.InvariantCulture);
}

/// <summary>The type of a <see cref="NotNode"/>: <c>Bool[*]</c> in, the inverted <c>Bool[*]</c> out.</summary>
[NodeExport]
public sealed class NotNodeType : NodeType
{
    public NotNodeType() : base("bool.not") { }

    public override string Group => "Logic";

    public override string Name => "Not";

    public override string? Description =>
        "Inverts every Bool it receives — a scalar, an array, or any rank (Bool[*]) — emitting the same rank.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(bool), "The Bool, Bool[], Bool[,], … to invert."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.AnyRank("value", typeof(bool), "The inverted value, at the same rank as the input."),
    };

    public override Node Create() => new NotNode(this);
}

/// <summary>Reduce an entire mask to one decision, stopping at the first decisive element.</summary>
public sealed class BooleanReductionNode(NodeType type, bool all) : Node(type)
{
    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        bool? result = null;
        if (ctx.TryGetInput<object>("value", out var value))
        {
            result = all;
            foreach (var element in Broadcast.Elements(value))
            {
                cancellation.ThrowIfCancellationRequested();
                if (element is not bool flag)
                    throw new NodeConfigurationException(this, "Expected a boolean value or mask.");
                if (flag == all) continue;
                result = flag;
                break;
            }
        }
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?> { ["value"] = result });
    }
}

public abstract class BooleanReductionNodeType(string id, bool all) : NodeType(id)
{
    public override string Group => "Logic";
    public override string Name => all ? "All (AND)" : "Any (OR)";
    public override string Description => all
        ? "True if every element is true. An empty mask gives true. Missing input gives null."
        : "True if at least one element is true. An empty mask gives false. Missing input gives null.";
    public override IReadOnlyList<PortSpec> Inputs { get; } = [PortSpec.AnyRank("value", typeof(bool))];
    public override IReadOnlyList<PortSpec> Outputs { get; } = [new PortSpec("value", typeof(bool))];
    public override Node Create() => new BooleanReductionNode(this, all);
}

[NodeExport]
public sealed class AllNodeType() : BooleanReductionNodeType("logic.all", true);

[NodeExport]
public sealed class AnyNodeType() : BooleanReductionNodeType("logic.any", false);
