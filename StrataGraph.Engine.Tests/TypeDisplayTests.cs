using System.Linq;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

public class TypeDisplayTests
{
    [Fact]
    public void Name_MapsClrAliasesToFriendlyNames()
    {
        Assert.Equal("Float32", TypeDisplay.Name(typeof(Single)));
        Assert.Equal("Float64", TypeDisplay.Name(typeof(Double)));
        Assert.Equal("UInt4", TypeDisplay.Name(typeof(UInt4)));
        Assert.Equal("UInt8", TypeDisplay.Name(typeof(Byte)));
        Assert.Equal("UInt16", TypeDisplay.Name(typeof(UInt16)));
        Assert.Equal("UInt32", TypeDisplay.Name(typeof(UInt32)));
        Assert.Equal("UInt64", TypeDisplay.Name(typeof(UInt64)));
        Assert.Equal("Int8", TypeDisplay.Name(typeof(SByte)));
        Assert.Equal("Int16", TypeDisplay.Name(typeof(Int16)));
        Assert.Equal("Int32", TypeDisplay.Name(typeof(Int32)));
        Assert.Equal("Int64", TypeDisplay.Name(typeof(Int64)));
        Assert.Equal("Bool", TypeDisplay.Name(typeof(Boolean)));
        
        Assert.Equal("String", TypeDisplay.Name(typeof(String)));

        Assert.Equal("Float32[,]", TypeDisplay.Name(typeof(Single[,])));
        Assert.Equal("Float64[,]", TypeDisplay.Name(typeof(Double[,])));
        Assert.Equal("UInt4[,]", TypeDisplay.Name(typeof(UInt4[,])));
        Assert.Equal("UInt8[,]", TypeDisplay.Name(typeof(Byte[,])));
        Assert.Equal("UInt16[,]", TypeDisplay.Name(typeof(UInt16[,])));
        Assert.Equal("UInt32[,]", TypeDisplay.Name(typeof(UInt32[,])));
        Assert.Equal("UInt64[,]", TypeDisplay.Name(typeof(UInt64[,])));
        Assert.Equal("Int8[,]", TypeDisplay.Name(typeof(SByte[,])));
        Assert.Equal("Int16[,]", TypeDisplay.Name(typeof(Int16[,])));
        Assert.Equal("Int32[,]", TypeDisplay.Name(typeof(Int32[,])));
        Assert.Equal("Int64[,]", TypeDisplay.Name(typeof(Int64[,])));
        Assert.Equal("Bool[,]", TypeDisplay.Name(typeof(Boolean[,])));
    }

    [Fact]
    public void GenericNodeNames_AreTypeSpecific()
    {
        var registry = StandardNodes.Create();
        Assert.Equal("Extents (Int16)", registry["extents.int16"].Name);
        Assert.Equal("Extents (Float32)", registry["extents.float32"].Name);
        Assert.Equal("Rasterize (Int16)", registry["rasterize.int16"].Name);
        Assert.Equal("Rasterize (Float32)", registry["rasterize.float32"].Name);
        Assert.Equal("Value (Float32)", registry["value.float32"].Name);
        Assert.Equal("Value (String)", registry["value.string"].Name);
    }

    [Fact]
    public void DistinctGenericTypes_HaveDistinctNames()
    {
        var registry = StandardNodes.Create();
        Assert.NotEqual(registry["extents.int16"].Name, registry["extents.float32"].Name);
        Assert.NotEqual(registry["rasterize.uint4"].Name, registry["rasterize.uint8"].Name);
        Assert.NotEqual(registry["value.float32"].Name, registry["value.int32"].Name);
    }

    [Fact]
    public void VectorName_FormatsAsAGridOfVectors()
    {
        Assert.Equal("Vector2D<UInt8>[,]", TypeDisplay.VectorName(2, typeof(byte)));
        Assert.Equal("Vector3D<UInt8>[,]", TypeDisplay.VectorName(3, typeof(byte)));
        Assert.Equal("Vector4D<Float32>[,]", TypeDisplay.VectorName(4, typeof(float)));
    }

    [Fact]
    public void VectorPortLabels_ComeFromTheNodeNotTheSharedArrayType()
    {
        var registry = StandardNodes.Create();

        // A 3-component and a 4-component field are distinguishable by type (IPlugField2D<Vector3D<byte>> vs <Vector4D<byte>>).
        var split3 = registry["split.vector3d[,].uint8[,]"].Create();
        Assert.Equal("Vector3D<UInt8>[*]", split3.Inputs.Single(p => p.Name == "vector").DisplayType);

        var split4 = registry["split.vector4d[,].uint8[,]"].Create();
        Assert.Equal("Vector4D<UInt8>[*]", split4.Inputs.Single(p => p.Name == "vector").DisplayType);

        var compose3 = registry["compose.vector3d[,].float32[,]"].Create();
        Assert.Equal("Vector3D<Float32>[*]", compose3.Outputs.Single(p => p.Name == "vector").DisplayType);

        // A colour map (TER import) and a normal map are 3-component fields: same array type, named by their node.
        var import = registry["battlezone.ter.import"].Create();
        Assert.Equal("Vector3D<UInt8>[,]", import.Outputs.Single(p => p.Name == "color").DisplayType);

        var decode = registry["battlezone.ter.normal.decode"].Create();
        Assert.Equal("Vector3D<Float32>[*]", decode.Outputs.Single(p => p.Name == "normal").DisplayType);

        // A non-vector 2D channel port still derives its label from the array type.
        Assert.Equal("UInt8[*]", split3.Outputs.Single(p => p.Name == "x").DisplayType);
    }
}