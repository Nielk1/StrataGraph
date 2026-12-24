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
            "battlezone.ter.import", "battlezone.ter.serialize", "battlezone.upsample",
            "battlezone.ter.normal.decode", "battlezone.ter.normal.encode", "battlezone.ter.normal.generate",
            "battlezone.tilescale.float",
            "null.isnull", "null.coalesce",
            "noise.perlin2d",
            "bool.not",
            "extents.int16", "extents.int32", "extents.uint8", "extents.uint32", "extents.uint4", "extents.float32",
            "rasterize.int16", "rasterize.int32", "rasterize.uint8", "rasterize.uint32", "rasterize.uint4", "rasterize.float32",
            "rasterize.rgb24.int16", "rasterize.rgb24.int32", "rasterize.rgb24.uint8", "rasterize.rgb24.uint32", "rasterize.rgb24.uint4", "rasterize.rgb24.float32",
            "rasterize.rgba32.int16", "rasterize.rgba32.int32", "rasterize.rgba32.uint8", "rasterize.rgba32.uint32", "rasterize.rgba32.uint4", "rasterize.rgba32.float32",
            "image.decompose", "image.preview", "image.save", "file.save",
            "string.convert", "string.preview",
            "meta.note", "meta.output", "document.field", "field.quantize",
            "io.stdin", "io.stream.hascontent", "io.stream.save",
            "split.vector2d[,].int16[,]", "compose.vector2d[,].int16[,]",
            "split.vector3d[,].int16[,]", "compose.vector3d[,].int16[,]",
            "split.vector4d[,].int16[,]", "compose.vector4d[,].int16[,]",
            "split.vector2d[,].int32[,]", "compose.vector2d[,].int32[,]",
            "split.vector3d[,].int32[,]", "compose.vector3d[,].int32[,]",
            "split.vector4d[,].int32[,]", "compose.vector4d[,].int32[,]",
            "split.vector2d[,].uint8[,]", "compose.vector2d[,].uint8[,]",
            "split.vector3d[,].uint8[,]", "compose.vector3d[,].uint8[,]",
            "split.vector4d[,].uint8[,]", "compose.vector4d[,].uint8[,]",
            "split.vector2d[,].uint32[,]", "compose.vector2d[,].uint32[,]",
            "split.vector3d[,].uint32[,]", "compose.vector3d[,].uint32[,]",
            "split.vector4d[,].uint32[,]", "compose.vector4d[,].uint32[,]",
            "split.vector2d[,].uint4[,]", "compose.vector2d[,].uint4[,]",
            "split.vector3d[,].uint4[,]", "compose.vector3d[,].uint4[,]",
            "split.vector4d[,].uint4[,]", "compose.vector4d[,].uint4[,]",
            "split.vector2d[,].float32[,]", "compose.vector2d[,].float32[,]",
            "split.vector3d[,].float32[,]", "compose.vector3d[,].float32[,]",
            "split.vector4d[,].float32[,]", "compose.vector4d[,].float32[,]",
            "cast.int16", "cast.int32", "cast.uint8", "cast.uint32", "cast.uint4", "cast.float32",
            "pack.uint4", "pack.uint8", "pack.uint16", "pack.uint32", "pack.uint64",
            "pack.bitstring.uint4", "pack.bitstring.uint8", "pack.bitstring.uint16", "pack.bitstring.uint32", "pack.bitstring.uint64",
            "dimensions2",
            "logic.and", "logic.or", "logic.xor",
            "compare.equal", "compare.notequal", "compare.less", "compare.lessorequal", "compare.greater", "compare.greaterequal",
            "math.add.uint8", "math.subtract.uint8", "math.multiply.uint8", "math.divide.uint8", "math.modulo.uint8", "math.negate.uint8", "math.absolute.uint8",
            "math.add.int16", "math.subtract.int16", "math.multiply.int16", "math.divide.int16", "math.modulo.int16", "math.negate.int16", "math.absolute.int16",
            "math.add.int32", "math.subtract.int32", "math.multiply.int32", "math.divide.int32", "math.modulo.int32", "math.negate.int32", "math.absolute.int32",
            "math.add.uint32", "math.subtract.uint32", "math.multiply.uint32", "math.divide.uint32", "math.modulo.uint32", "math.negate.uint32", "math.absolute.uint32",
            "math.add.uint4", "math.subtract.uint4", "math.multiply.uint4", "math.divide.uint4", "math.modulo.uint4", "math.negate.uint4", "math.absolute.uint4",
            "math.add.float32", "math.subtract.float32", "math.multiply.float32", "math.divide.float32", "math.modulo.float32", "math.negate.float32", "math.absolute.float32",
        };

        Assert.Equal(expected.OrderBy(x => x), registry.All.Select(t => t.Id).OrderBy(x => x));
    }

    [Fact]
    public void ExtentsVariants_TakeAndProduceComparableElementTypes()
    {
        var registry = StandardNodes.Create();
        var extents = registry["extents.uint4"];
        Assert.Equal(typeof(AnyRank<UInt4>), extents.Inputs[0].DataType);
        Assert.Equal(typeof(UInt4), extents.Outputs[0].DataType);
        Assert.Equal(typeof(UInt4), extents.Outputs[1].DataType);
    }
}