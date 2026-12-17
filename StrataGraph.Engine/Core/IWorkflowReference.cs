namespace StrataGraph.Engine.Core;

/// <summary>
/// Implemented by node types that reference another workflow by id (e.g. a sub-workflow node).
/// This lets a <c>WorkflowRegistry</c> detect reference cycles (a workflow containing itself, directly
/// or transitively) without depending on the concrete node type — the same capability-marker pattern as
/// <see cref="INamedOutputNodeType"/> and <see cref="IImagePreviewNodeType"/>.
/// </summary>
public interface IWorkflowReference
{
    /// <summary>The id of the referenced workflow.</summary>
    string ReferencedWorkflowId { get; }
}