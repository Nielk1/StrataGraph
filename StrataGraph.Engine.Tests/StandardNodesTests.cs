using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

public class StandardNodesTests
{
    [Fact]
    public void Palette_KeepsPerTypeExtentsAndRasterizeVariants()
    {
        var registry = StandardNodes.Create();
        var expected = new List<string>
        {
            "value.string", "value.int", "value.float", "value.bool",
            "value.previewcolormode", "value.imageformat", "value.upsamplemode", "value.uvmode", "value.tilesymmetry", "value.tilescale",
            "battlezone.ter.import", "battlezone.ter.export", "battlezone.upsample",
            "battlezone.ter.normal.decode", "battlezone.ter.normal.encode", "battlezone.ter.normal.generate",
            "null.isnull", "null.coalesce",
            "extents.int16", "extents.int32", "extents.uint8", "extents.uint4", "extents.float32",
            "rasterize.int16", "rasterize.int32", "rasterize.uint8", "rasterize.uint4", "rasterize.float32",
            "rasterize.rgb24.int16", "rasterize.rgb24.int32", "rasterize.rgb24.uint8", "rasterize.rgb24.uint4", "rasterize.rgb24.float32",
            "rasterize.rgba32.int16", "rasterize.rgba32.int32", "rasterize.rgba32.uint8", "rasterize.rgba32.uint4", "rasterize.rgba32.float32",
            "image.decompose", "image.preview", "image.save",
            "meta.note",
            "color.split.rgb24", "color.compose.rgb24",
            "color.split.rgba32", "color.compose.rgba32",
            "color.split.rgbf32", "color.compose.rgbf32",
            "color.split.rgbaf32", "color.compose.rgbaf32",
            "cast.int16", "cast.int32", "cast.uint8", "cast.uint4", "cast.float32",
        };

        Assert.Equal(expected.OrderBy(x => x), registry.All.Select(t => t.Id).OrderBy(x => x));
    }

    [Fact]
    public void ExtentsVariants_TakeAndProduceComparableElementTypes()
    {
        var registry = StandardNodes.Create();
        var extents = registry["extents.uint4"];
        Assert.Equal(typeof(UInt4[,]), extents.Inputs[0].DataType);
        Assert.Equal(typeof(UInt4), extents.Outputs[0].DataType);
        Assert.Equal(typeof(UInt4), extents.Outputs[1].DataType);
    }
}