namespace StrataGraph.Engine.Core;

/// <summary>
/// Implemented by node types whose string output the canvas can render as a read-only text strip and
/// open in a full-size preview window. This capability marker (mirroring <see cref="IImagePreviewNodeType"/>)
/// replaces hard-coded node-id checks in the UI, so any node (built-in or plugin) can opt in.
/// </summary>
public interface IStringPreviewNodeType
{
    /// <summary>The name of the port carrying the text to preview (a <see cref="string"/>).</summary>
    string TextOutput { get; }
}