using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;

namespace StrataGraph.Engine.Workflow;

/// <summary>
/// A registered workflow template: the stable id its <see cref="WorkflowNodeType"/> references, plus
/// the port shape a boxed instance materializes — one input port per global (the workflow's named
/// inputs) and one output port per named output (the workflow's <see cref="INamedOutputNodeType"/>
/// nodes). The shape is fixed at creation time, so a template change requires re-boxing.
/// </summary>
public sealed class WorkflowNodeTemplate
{
    public WorkflowNodeTemplate(string id, string name, string? description, IReadOnlyList<PortSpec> inputs, IReadOnlyList<PortSpec> outputs)
    {
        Id = string.IsNullOrWhiteSpace(id) ? throw new ArgumentException("Workflow node type id must not be empty.", nameof(id)) : id;
        Name = string.IsNullOrWhiteSpace(name) ? id : name;
        Description = description;
        Inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        Outputs = outputs ?? throw new ArgumentNullException(nameof(outputs));
    }

    /// <summary>The stable type id stamped into saved workflow files (unique per template).</summary>
    public string Id { get; }

    /// <summary>The display name shown in the editor.</summary>
    public string Name { get; }

    public string? Description { get; }

    /// <summary>One port spec per global of the boxed workflow, in the workflow's declaration order.</summary>
    public IReadOnlyList<PortSpec> Inputs { get; }

    /// <summary>One port spec per named output of the boxed workflow, in declaration order.</summary>
    public IReadOnlyList<PortSpec> Outputs { get; }

    /// <summary>
    /// Creates a fresh, independent graph instance of the boxed workflow. The factory is supplied by the
    /// host (it materializes the template's nodes, connections and globals); the template itself holds
    /// only the stable identity and the port shape.
    /// </summary>
    public Func<Graph> Template { get; set; } = () => throw new NotSupportedException("The workflow node template has no graph factory.");

    /// <summary>Produces a fresh, independent instance of the boxed workflow's graph.</summary>
    public Graph Create() => Template();
}

/// <summary>
/// The catalog of boxed-workflow templates (id → <see cref="WorkflowNodeTemplate"/>), the bridge between
/// the on-disk workflow pool (<see cref="WorkflowRegistryStore"/>) and the editor graph. Each template
/// yields a distinct <see cref="WorkflowNodeType"/> whose per-instance port shape is materialized from
/// the template, so one palette entry can box any number of registered workflows. The template registry
/// also detects reference cycles: a workflow whose own boxed node references itself — directly or
/// transitively — must not be addable to the graph.
/// </summary>
public sealed class WorkflowNodeTemplateRegistry
{
    private readonly Dictionary<string, WorkflowNodeTemplate> _templates = new(StringComparer.Ordinal);

    public int Count => _templates.Count;

    public void Add(WorkflowNodeTemplate template)
    {
        if (template is null) throw new ArgumentNullException(nameof(template));
        if (!_templates.TryAdd(template.Id, template))
            throw new ArgumentException($"A workflow node template with id '{template.Id}' is already registered.", nameof(template));
    }

    public WorkflowNodeTemplate Get(string id)
        => _templates.TryGetValue(id ?? throw new ArgumentNullException(nameof(id)), out var template)
            ? template
            : throw new UnknownWorkflowException(id);

    public WorkflowNodeTemplate this[string id] => Get(id);

    public bool Contains(string id) => id is not null && _templates.ContainsKey(id);

    public IEnumerable<WorkflowNodeTemplate> All => _templates.Values;

    /// <summary>The template ids referenced (as sub-workflows) by <paramref name="graph"/>.</summary>
    public static IEnumerable<string> GetReferencedTemplateIds(Graph graph)
    {
        if (graph is null) yield break;
        foreach (var node in graph.Nodes)
            if (node.Type is IWorkflowReference reference)
                yield return reference.ReferencedWorkflowId;
    }

    /// <summary>
    /// Whether boxing template <paramref name="id"/> into the current graph would create a reference cycle:
    /// true when the boxed workflow — followed transitively through other boxed workflows — reaches
    /// <paramref name="id"/> again (a workflow that contains itself, directly or transitively), or when a
    /// workflow-node type already present in <paramref name="graph"/> references <paramref name="id"/> in a
    /// way that would close a loop. A template not yet registered is treated as an unresolvable leaf (no
    /// further references).
    /// </summary>
    public bool HasCycle(string id, Graph graph)
    {
        // The references already present in the graph are additional path sources: if any of them can
        // reach <paramref name="id"/> back, adding a node of type <paramref name="id"/> closes a cycle.
        // The boxed workflow <paramref name="id"/> itself is the primary path source (a workflow that
        // contains itself is a cycle regardless of the graph).
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var referenced in GetReferencedTemplateIds(graph))
            if (Visit(referenced, visited)) return true;
        return Visit(id, visited);

        bool Visit(string current, HashSet<string> visited)
        {
            if (!visited.Add(current)) return true;                 // already on the path: a cycle
            if (!Contains(current)) return false;                    // unknown template: no further references
            // The boxed workflow's own graph: its workflow-node types are the next references to follow.
            Graph instance;
            try { instance = Get(current).Create(); }
            catch (Exception ex) when (ex is NotSupportedException or UnknownWorkflowException) { return false; }
            foreach (var referenced in GetReferencedTemplateIds(instance))
                if (Visit(referenced, visited)) return true;
            return false;
        }
    }
}

/// <summary>
/// The node type of a boxed workflow: a single, self-contained node whose input ports are the workflow's
/// globals and whose output ports are the workflow's named outputs. One type instance is created per
/// template (per boxed workflow), so each workflow's ports are materialized exactly once and shared by
/// all of its nodes — the shape is fixed at creation time (a template change requires re-boxing).
/// </summary>
public sealed class WorkflowNodeType : NodeType, IWorkflowReference
{
    private readonly WorkflowNodeTemplate _template;

    public WorkflowNodeType(WorkflowNodeTemplate template)
        : base(template?.Id ?? throw new ArgumentNullException(nameof(template)))
    {
        _template = template;
    }

    /// <summary>The template this type was materialized from.</summary>
    public WorkflowNodeTemplate Template => _template;

    /// <summary>The id of the boxed workflow (the template id).</summary>
    public string ReferencedWorkflowId => _template.Id;

    public override string Name => _template.Name;
    public override string Group => "Workflows";
    public override string? Description => _template.Description
        ?? "A boxed workflow: its globals are input pins, its named outputs are output plugs.";

    public override IReadOnlyList<PortSpec> Inputs => _template.Inputs;
    public override IReadOnlyList<PortSpec> Outputs => _template.Outputs;

    public override Node Create() => new WorkflowNode(this);
}

/// <summary>
/// A node that boxes a registered workflow: its input ports are the workflow's globals and its output
/// ports are the workflow's named outputs. At compute time it binds each pinned input to the same-named
/// global of the parent graph, runs the boxed workflow through <see cref="WorkflowRunner"/> (the engine's
/// single run path), and exposes the workflow's named outputs as its own output ports.
/// </summary>
public sealed class WorkflowNode : Node
{
    internal WorkflowNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Type is not WorkflowNodeType workflowType)
            throw new NodeConfigurationException(this, "WorkflowNode requires a WorkflowNodeType.");
        var template = workflowType.Template;
        var graph = Graph ?? throw new NodeConfigurationException(this, "The workflow node has no graph.");

        // Each pinned input pin is bound to the same-named global of the parent graph, so a boxed
        // workflow reads its inputs from the enclosing graph exactly as a global would.
        var inputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var spec in Type.Inputs)
        {
            var pin = GetRawValue(spec.Name) as GlobalReference;
            if (pin is null) continue;
            var global = graph.Globals.FirstOrDefault(g => string.Equals(g.Name, pin.Name, StringComparison.Ordinal))
                ?? throw new MissingGlobalVariableException(pin.Name, this);
            inputs[spec.Name] = global.Value;
        }

        var result = WorkflowRunner.RunAsync(template.Create(), inputs, cancellation);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(result.GetAwaiter().GetResult().Outputs);
    }
}