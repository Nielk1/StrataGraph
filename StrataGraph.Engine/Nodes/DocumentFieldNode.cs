using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;

namespace StrataGraph.Engine.Nodes;

/// <summary>Bound once on a private graph clone. Field buffers are never written into workflow JSON.</summary>
public sealed class DocumentFieldNode(NodeType type) : Node(type)
{
    private object? _bound;
    private bool _hasBinding;
    public void Bind(object? value) { _hasBinding = true; _bound = value; }
    public override object? GetContentFingerprint() => _bound;

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        object? value = _bound;
        if (!_hasBinding && !ctx.TryGetInput("fallback", out value))
            throw new NodeConfigurationException(this, "Run from the field editor or connect a fallback field.");
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?> { ["value"] = value });
    }
}

[NodeExport]
public sealed class DocumentFieldNodeType() : NodeType("document.field")
{
    public override string Name => "Document Field";
    public override string Group => "Inputs";
    public override string Description => "Field editor input. Use @active, a field name, Group/Name or a field ID. Wire a fallback for graph and CLI runs.";
    public override IReadOnlyList<PortSpec> Inputs { get; } =
        [new PortSpec("field", typeof(string), "@active", new TextEditor()), PortSpec.Any("fallback")];
    public override IReadOnlyList<PortSpec> Outputs { get; } = [PortSpec.Any("value")];
    public override Node Create() => new DocumentFieldNode(this);
}
