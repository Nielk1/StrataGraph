using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests.Battlezone;

/// <summary>
/// The "battlezone.tilescale.float" node: a specialized enum converter that maps a TileScale to its
/// tiling scale factor as a Float32, derived from the member name (Half → 0.5, Two → 2.0, …), for a
/// scalar or an array of any rank.
/// </summary>
[Trait("Category", "Battlezone")]
public class TileScaleValueTests
{
    private const string NodeId = "battlezone.tilescale.float";

    private static Node Source(string id, object? value)
        => new TestFunctionNodeType(id, null,
            new[] { PortSpec.Any("value") }, // an Any source: connects to the TileScale[*] input, and the node validates the value at compute time
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create();

    private static async Task<object?> Pull(object? value)
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(Source("test.scaleinput", value));
        var node = graph.AddNode(registry[NodeId].Create());
        graph.Connect(source.Output<object>("value"), node.Input<AnyRank<TileScale>>("scale"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        return evaluator.TryGetOutput(node, "value");
    }

    [Fact]
    public void Registry_HasATileScaleValueNodeInTheBattlezoneGroup()
    {
        var registry = StandardNodes.Create();
        var node = registry[NodeId];
        Assert.Equal("Battlezone", node.Group);
        Assert.Equal(typeof(AnyRank<TileScale>), node.Inputs[0].DataType); // takes a TileScale at any rank (scalar, array, or field)
        Assert.Equal(typeof(AnyRank<float>), node.Outputs[0].DataType);
    }

    [Fact]
    public async Task Scalar_EachMemberMapsToItsNamedFactor()
    {
        Assert.Equal(1.0f, await Pull(TileScale.One));
        Assert.Equal(1.5f, await Pull(TileScale.OneAndHalf));
        Assert.Equal(2.0f, await Pull(TileScale.Two));
        Assert.Equal(4.0f, await Pull(TileScale.Four));
        Assert.Equal(8.0f, await Pull(TileScale.Eight));
        Assert.Equal(0.25f, await Pull(TileScale.Quarter));
        Assert.Equal(0.5f, await Pull(TileScale.Half));
        Assert.Equal(0.75f, await Pull(TileScale.ThreeQuarters));
    }

    [Fact]
    public async Task Array1D_MapsElementWisePreservingShape()
    {
        var input = new TileScale[] { TileScale.Half, TileScale.Two, TileScale.Quarter };
        Assert.Equal(new float[] { 0.5f, 2.0f, 0.25f }, await Pull(input));
    }

    [Fact]
    public async Task Array2D_MapsElementWisePreservingShape()
    {
        var input = new TileScale[2, 2] { { TileScale.One, TileScale.Half }, { TileScale.Two, TileScale.ThreeQuarters } };
        Assert.Equal(new float[2, 2] { { 1.0f, 0.5f }, { 2.0f, 0.75f } }, await Pull(input));
    }

    [Fact]
    public async Task Null_PassesThroughNull()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(Source("test.scaleinput", null));
        var node = graph.AddNode(registry[NodeId].Create());
        graph.Connect(source.Output<object>("value"), node.Input<AnyRank<TileScale>>("scale"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        Assert.Null(evaluator.TryGetOutput(node, "value"));
        Assert.Equal(NodeStatus.Nulled, node.Status);
    }

    [Fact]
    public async Task NonTileScale_ScalarFailsNodeRed()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(Source("test.scaleinput", 5)); // an int is not a TileScale
        var node = graph.AddNode(registry[NodeId].Create());
        graph.Connect(source.Output<object>("value"), node.Input<AnyRank<TileScale>>("scale"));
        var evaluator = new GraphEvaluator(graph);
        var ex = await Record.ExceptionAsync(async () => await evaluator.PullNodeAsync(node));
        Assert.IsType<NodeEvaluationException>(ex);
        Assert.Equal(NodeStatus.Failed, node.Status);
    }
}