using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// A named terminal that designates one of a workflow's outputs (the mirror of a <see cref="ValueNode"/>):
/// wire the value you want to expose into its Any <c>value</c> input, give it a <c>name</c>, and it becomes
/// part of the workflow's named output contract. A <c>WorkflowRunner</c> collects these by name, and a
/// sub-workflow node derives its outputs from its child's <see cref="OutputNode"/>s.
/// </summary>
public sealed class OutputNode : Node
{
    internal OutputNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        object? value = ctx.TryGetInput("value", out object v) ? v : null;
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value });
    }
}

/// <summary>The type of an <see cref="OutputNode"/>: name a workflow's output and expose any value as it.</summary>
[NodeExport]
public sealed class OutputNodeType : NodeType, INamedOutputNodeType
{
    public OutputNodeType() : base("meta.output") { }

    public override string Name => "Output";
    public override string Group => "Outputs";
    public override string? Description => "Designates a named output of the workflow: wire the value to expose into its input and set its name. Collected by the runner and by a sub-workflow node.";

    public string NameParameter => "name";
    public string ValueOutput => "value";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("name", typeof(string), "output", new TextEditor(), "The name of this workflow output (used by the runner and by sub-workflows)."),
        PortSpec.Any("value", "The value this output exposes; wire any node's output here."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        PortSpec.Any("value", "The exposed value (a passthrough of the input, so it can also be read downstream)."),
    };

    public override Node Create() => new OutputNode(this);
}