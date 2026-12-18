namespace StrataGraph.Engine.Core;

/// <summary>How strongly a node type matches the palette filter text (see <see cref="PaletteMatch"/>).</summary>
public enum NodeMatch
{
    /// <summary>No match — the node is filtered out of the palette entirely.</summary>
    None = 0,
    /// <summary>A weak match: only the node's description contains the filter text (shown dimmed).</summary>
    Weak = 1,
    /// <summary>A strong match: the node's name or category contains the filter text (shown in full).</summary>
    Strong = 2,
}

/// <summary>
/// Decides how a node type matches the palette filter text, so the node palette can show full / dimmed /
/// hidden entries. Matching is a plain case-insensitive substring search, split into three tiers:
/// a name or category hit is a strong match; a description-only hit is a weak match; a miss hides the
/// node. An empty filter matches nothing (every node is shown at full strength).
/// </summary>
public static class PaletteMatch
{
    /// <summary>How strongly <paramref name="type"/> matches <paramref name="filter"/> (case-insensitive substring).</summary>
    public static NodeMatch Filter(NodeType type, string? filter)
    {
        if (type is null) throw new ArgumentNullException(nameof(type));
        var text = filter?.Trim();
        if (string.IsNullOrEmpty(text)) return NodeMatch.Strong;   // no filter: everything is a full match

        return Contains(type.Group, text) || Contains(type.PaletteName, text) ? NodeMatch.Strong
             : Contains(type.PaletteDescription ?? string.Empty, text) ? NodeMatch.Weak
             : NodeMatch.None;
    }

    private static bool Contains(string? haystack, string needle) =>
        haystack?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;
}