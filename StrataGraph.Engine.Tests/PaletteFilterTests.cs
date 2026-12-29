using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The node palette filter: a text box filters the palette by category, node name and description,
/// with three match tiers (name/category = strong, description-only = weak, miss = hidden).
/// </summary>
public class PaletteFilterTests
{
    private static NodeType Type(string id) => StandardNodes.Create()[id];

    [Fact]
    public void EmptyFilter_MatchesEverythingStrongly()
    {
        Assert.Equal(NodeMatch.Strong, PaletteMatch.Filter(Type("value.float32"), ""));
        Assert.Equal(NodeMatch.Strong, PaletteMatch.Filter(Type("value.float32"), "   "));
        Assert.Equal(NodeMatch.Strong, PaletteMatch.Filter(Type("value.float32"), null));
    }

    [Fact]
    public void NameMatch_IsStrong()
    {
        // "Value (Float32)" — the name contains "float".
        Assert.Equal(NodeMatch.Strong, PaletteMatch.Filter(Type("value.float32"), "float"));
        Assert.Equal(NodeMatch.Strong, PaletteMatch.Filter(Type("value.float32"), "Float"));   // case-insensitive
        Assert.Equal(NodeMatch.Strong, PaletteMatch.Filter(Type("value.float32"), "value"));   // also in the id-derived group
    }

    [Fact]
    public void CategoryMatch_IsStrong()
    {
        // "null.isnull" lives in the "Null Handling" category — filtering by the category shows it in full.
        Assert.Equal(NodeMatch.Strong, PaletteMatch.Filter(Type("null.isnull"), "null"));
        Assert.Equal(NodeMatch.Strong, PaletteMatch.Filter(Type("null.isnull"), "handling"));
    }

    [Fact]
    public void DescriptionOnlyMatch_IsWeak()
    {
        // "cast.float32" is named "To Float32" in the "Cast" category — neither contains "convert" or
        // "scalar", but its description does. A description-only hit is a weak (dimmed) match.
        var type = Type("cast.float32");
        Assert.DoesNotContain("convert", type.PaletteName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("convert", type.Group, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("converts", type.PaletteDescription ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(NodeMatch.Weak, PaletteMatch.Filter(type, "convert"));
        Assert.Equal(NodeMatch.Weak, PaletteMatch.Filter(type, "scalar"));
    }

    [Fact]
    public void NoMatch_IsNone()
    {
        Assert.Equal(NodeMatch.None, PaletteMatch.Filter(Type("value.float32"), "zzzznotanode"));
    }

    [Fact]
    public void Filter_IsCaseInsensitive()
    {
        Assert.Equal(PaletteMatch.Filter(Type("value.float32"), "FLOAT"),
                     PaletteMatch.Filter(Type("value.float32"), "float"));
    }

    [Fact]
    public void Filter_TrimsSurroundingWhitespace()
    {
        Assert.Equal(NodeMatch.Strong, PaletteMatch.Filter(Type("value.float32"), "  float  "));
    }
}