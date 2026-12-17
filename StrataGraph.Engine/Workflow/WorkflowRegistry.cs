using StrataGraph.Engine.Core;

namespace StrataGraph.Engine.Workflow;

/// <summary>
/// A registered, reusable workflow: a stable id plus a factory that produces a fresh graph instance.
/// The factory (not a shared <see cref="Graph"/>) is what lets one workflow be instantiated many times —
/// as a sub-workflow node, or re-run by a <c>WorkflowRunner</c> — without the instances sharing state.
/// Named <c>WorkflowEntry</c> (not <c>Workflow</c>) to avoid colliding with the enclosing
/// <c>StrataGraph.Engine.Workflow</c> namespace for consumers in sibling <c>Engine.*</c> namespaces.
/// </summary>
public sealed class WorkflowEntry
{
    public WorkflowEntry(string id, string name, string? description, Func<Graph> template)
    {
        Id = string.IsNullOrWhiteSpace(id) ? throw new ArgumentException("Workflow id must not be empty.", nameof(id)) : id;
        Name = string.IsNullOrWhiteSpace(name) ? id : name;
        Description = description;
        Template = template ?? throw new ArgumentNullException(nameof(template));
    }

    public string Id { get; }
    public string Name { get; }
    public string? Description { get; }

    /// <summary>Produces a fresh, independent instance of this workflow's graph.</summary>
    public Func<Graph> Template { get; }

    public Graph Create() => Template();
}

/// <summary>
/// The catalog of reusable workflows (id → <see cref="WorkflowEntry"/>). This is the "built-in workflow list"
/// the editor's Workflows tab and the sub-workflow node both draw from, so a workflow is referenced by a
/// stable id rather than a filesystem path. It can also detect reference cycles among workflows.
/// </summary>
public sealed class WorkflowRegistry
{
    private readonly Dictionary<string, WorkflowEntry> _workflows = new(StringComparer.Ordinal);

    public int Count => _workflows.Count;

    public void Add(WorkflowEntry workflow)
    {
        if (workflow is null) throw new ArgumentNullException(nameof(workflow));
        if (!_workflows.TryAdd(workflow.Id, workflow))
            throw new ArgumentException($"A workflow with id '{workflow.Id}' is already registered.", nameof(workflow));
    }

    public WorkflowEntry Get(string id)
        => _workflows.TryGetValue(id ?? throw new ArgumentNullException(nameof(id)), out var workflow)
            ? workflow
            : throw new UnknownWorkflowException(id);

    public WorkflowEntry this[string id] => Get(id);

    public bool Contains(string id) => id is not null && _workflows.ContainsKey(id);

    public IEnumerable<WorkflowEntry> All => _workflows.Values;

    /// <summary>The ids of the workflows referenced (as sub-workflows) by <paramref name="graph"/>.</summary>
    public static IEnumerable<string> GetReferencedWorkflowIds(Graph graph)
    {
        if (graph is null) yield break;
        foreach (var node in graph.Nodes)
            if (node.Type is IWorkflowReference reference)
                yield return reference.ReferencedWorkflowId;
    }

    /// <summary>Whether <paramref name="id"/> references itself transitively through other workflows.</summary>
    public bool HasCycle(string id)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        return Visit(id, visited);

        bool Visit(string current, HashSet<string> visited)
        {
            if (!visited.Add(current)) return true;          // already on the path: a cycle
            if (!Contains(current)) return false;            // unknown workflow: no further references
            foreach (var referenced in GetReferencedWorkflowIds(Get(current).Create()))
                if (Visit(referenced, visited)) return true;
            return false;
        }
    }
}