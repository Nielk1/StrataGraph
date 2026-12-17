namespace StrataGraph.Engine.Core;

/// <summary>
/// Implemented by node types that designate one of a workflow's <i>named outputs</i> — the mirror of
/// a global (a named input). This capability marker (mirroring <see cref="IImagePreviewNodeType"/>)
/// lets the <c>WorkflowRunner</c> collect a graph's declared outputs by name without depending on the
/// concrete node type, and is the exact mechanism a sub-workflow node's outputs are derived from.
/// </summary>
public interface INamedOutputNodeType
{
    /// <summary>The input parameter that carries this output's name (a <see cref="string"/>).</summary>
    string NameParameter { get; }

    /// <summary>The output port that carries this output's value (read after a run).</summary>
    string ValueOutput { get; }
}