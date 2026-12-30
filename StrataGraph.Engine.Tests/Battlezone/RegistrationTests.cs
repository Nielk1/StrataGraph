using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests.Battlezone;

[Trait("Category", "Battlezone")]
public class RegistrationTests
{
    [Fact]
    public void TerrainNodesExposeTheirPaletteGroupAndVectorTypes()
    {
        var registry = StandardNodes.Create();
        Assert.Equal("Battlezone", registry["battlezone.ter.import"].Group);
        Assert.Equal("Battlezone", registry["battlezone.upsample"].Group);
        Assert.Equal("Battlezone", registry["battlezone.ter.normal.decode"].Group);

        // A colour map (TER import) and a normal map are 3-component fields: same array type, named by their node.
        var import = registry["battlezone.ter.import"].Create();
        Assert.Equal("Vector3D<UInt8>[,]", import.Outputs.Single(p => p.Name == "color").DisplayType);

        var decode = registry["battlezone.ter.normal.decode"].Create();
        Assert.Equal("Vector3D<Float32>[*]", decode.Outputs.Single(p => p.Name == "normal").DisplayType);
    }

    [Theory]
    [InlineData(typeof(UVMode))]
    [InlineData(typeof(TileSymmetry))]
    [InlineData(typeof(TileScale))]
    public void TerrainEnumPortsContributeEditableValues(Type type)
    {
        var registry = StandardNodes.Create();
        var node = registry[ValueNodeRegistration.IdFor(type)!];
        Assert.Equal(type, node.Inputs.Single().DataType);
        Assert.Equal(type, node.Outputs.Single().DataType);
        Assert.IsType<EnumEditor>(node.Inputs.Single().Editor);
    }
}
