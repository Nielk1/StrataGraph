using StrataGraph.Engine.Core;

namespace StrataGraph.Engine.Types;

/// <summary>
/// A self-contained, <see cref="ISavable"/> payload of raw bytes produced by an import node so a generic
/// save node (or a headless host) can write the source file back to a path of its choosing. Used for the
/// binary companion formats (WAT/SKY/zone files) that the TER node's <see cref="TerContent"/> covers for TER.
/// </summary>
public sealed class RawContent : ISavable
{
    public RawContent(byte[] bytes, string? extension = null)
    {
        Bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
        Extension = extension;
    }

    /// <summary>The serialized bytes.</summary>
    public byte[] Bytes { get; }

    /// <summary>The suggested file extension (without the dot), e.g. "wat" or "hgt".</summary>
    public string? Extension { get; }

    public byte[] ToBytes() => Bytes;
    public string? SuggestedExtension => Extension;
}