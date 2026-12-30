using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

public class StandardNodesTests
{
    [Fact]
    public void DefinitionsCreateIndependentNodesWithStableIds()
    {
        var registry = StandardNodes.Create();
        foreach (var type in registry.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(type.Id));
            Assert.Same(type, registry[type.Id]);
            Assert.NotSame(type.Create(), type.Create());
        }
    }

    [Fact]
    public void ExtentsVariants_TakeAndProduceComparableElementTypes()
    {
        var registry = TestGraphs.NumericRegistry();
        var extents = registry["extents.uint4"];
        Assert.Equal(typeof(AnyRank<UInt4>), extents.Inputs[0].DataType);
        Assert.Equal(typeof(UInt4), extents.Outputs[0].DataType);
        Assert.Equal(typeof(UInt4), extents.Outputs[1].DataType);
    }
}