namespace StrataGraph.Engine.Core;

/// <summary>
/// A produced, self-contained file payload that exists to be written to disk by a generic save node
/// (a "Save File" node). Decoupling "produce the content" (a domain node) from "choose a path and write it"
/// (a generic node) lets a workflow expose a file's bytes as a named output, so a headless host can decide
/// where to write them. The concrete type is data-specific (e.g. <see cref="Types.TerContent"/>); a save node
/// only needs these two members to persist it.
/// </summary>
public interface ISavable
{
    /// <summary>The full file content, ready to be written verbatim to disk.</summary>
    byte[] ToBytes();

    /// <summary>The conventional file extension (no leading dot), e.g. "ter" — a hint a save node may apply when the path has none.</summary>
    string? SuggestedExtension { get; }
}