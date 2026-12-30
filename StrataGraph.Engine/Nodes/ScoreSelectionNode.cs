using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;

namespace StrataGraph.Engine.Nodes;

[NodeExport]
public sealed class ScoreSelectionNodeType() : NodeType("flow.selectscore")
{
    public override string Group => "Flow";
    public override string Name => "Select by Score";
    public override string Description => "Pick the highest (or lowest) finite score. Ties favor the first slot. Chain score and value for more candidates.";
    public override IReadOnlyList<PortSpec> Inputs { get; } =
    [
        new("score1", typeof(double), "First score. Unconnected scores are skipped."),
        PortSpec.Any("value1", "First payload."),
        new("score2", typeof(double), "Second score."),
        PortSpec.Any("value2", "Second payload."),
        new("score3", typeof(double), "Third score."),
        PortSpec.Any("value3", "Third payload."),
        new("lowest", typeof(bool), false, new BooleanEditor(), "Choose the smallest score instead.")
    ];
    public override IReadOnlyList<PortSpec> Outputs { get; } =
    [
        PortSpec.Any("value", "Winning payload, passed through unchanged."),
        new("score", typeof(double), "Winning score."),
        new("index", typeof(int), "Winning slot (1–3). All outputs are null without a finite score.")
    ];

    public override Node Create() => new ScoreSelectionNode(this);

    private sealed class ScoreSelectionNode(NodeType type) : Node(type)
    {
        public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            bool lowest = ctx.GetInput<bool>("lowest");
            int winner = 0;
            double best = 0;
            for (int i = 1; i <= 3; i++)
            {
                if (!ctx.TryGetInput<double>($"score{i}", out var score) || !double.IsFinite(score)) continue;
                if (winner == 0 || (lowest ? score < best : score > best))
                {
                    best = score;
                    winner = i;
                }
            }

            var outputs = new Dictionary<string, object?>();
            if (winner != 0)
            {
                outputs["value"] = BranchOps.Any(ctx, $"value{winner}");
                outputs["score"] = best;
                outputs["index"] = winner;
            }
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(outputs);
        }
    }
}
