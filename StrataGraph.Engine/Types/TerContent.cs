using StrataGraph.Engine.Core;

namespace StrataGraph.Engine.Types;

/// <summary>
/// The serialized content of a Battlezone .TER file (BZ2 or BZCC) — a self-contained, <see cref="ISavable"/>
/// payload produced by the TER serialize node so a generic save node (or a headless host) can write it to a
/// path of its choosing.
/// </summary>
public sealed class TerContent : ISavable
{
    public TerContent(byte[] bytes, int version)
    {
        Bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
        Version = version;
    }

    /// <summary>The serialized .TER bytes.</summary>
    public byte[] Bytes { get; }

    /// <summary>The TER version the content was serialized as (0-3 = BZ2, 4-6 = BZCC).</summary>
    public int Version { get; }

    public byte[] ToBytes() => Bytes;
    public string? SuggestedExtension => "ter";
}