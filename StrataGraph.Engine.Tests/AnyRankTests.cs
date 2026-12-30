using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The rank-agnostic plug (T[*]): one <c>Bool[*]</c> node serves a <c>bool</c>, a <c>bool[]</c>, a <c>bool[,]</c>,
/// and so on. Covers the type/display/coercion core, the connection rules, and a <see cref="NotNode"/>
/// (<c>Bool[*]</c> in, <c>Bool[*]</c> out) end-to-end — including the rank coercion a <c>Bool[*]</c> gets when
/// it feeds a concrete <c>bool</c> (first element) or <c>bool[,]</c> (broadcast).
/// </summary>
public class AnyRankTests
{
    // -- Core: the marker type, display, and rank coercion ------------------------------------

    [Fact]
    public void Marker_MakeAndExtractElement()
    {
        Assert.Equal(typeof(AnyRank<bool>), AnyRank.Make(typeof(bool)));
        Assert.True(AnyRank.IsAnyRankType(typeof(AnyRank<bool>)));
        Assert.False(AnyRank.IsAnyRankType(typeof(bool)));
        Assert.Equal(typeof(bool), AnyRank.ElementOf(typeof(AnyRank<bool>)));
        Assert.Null(AnyRank.ElementOf(typeof(bool)));
    }

    [Fact]
    public void Display_ShowsElementAndStar()
    {
        Assert.Equal("Bool[*]", TypeDisplay.Name(typeof(AnyRank<bool>)));
        Assert.Equal("Float32[*]", TypeDisplay.Name(typeof(AnyRank<float>)));
        Assert.Equal("Vector3D<UInt8>[*]", TypeDisplay.Name(typeof(AnyRank<Vector3D<byte>>)));
    }

    [Fact]
    public void LeafElement_UnifiesScalarArrayAndPlug()
    {
        Assert.Equal(typeof(bool), AnyRank.LeafElement(typeof(AnyRank<bool>)));
        Assert.Equal(typeof(bool), AnyRank.LeafElement(typeof(bool)));
        Assert.Equal(typeof(bool), AnyRank.LeafElement(typeof(bool[])));
        Assert.Equal(typeof(bool), AnyRank.LeafElement(typeof(bool[,])));
        Assert.Equal(typeof(bool), AnyRank.LeafElement(typeof(IPlugField2D<bool>)));
    }

    [Fact]
    public void Coerce_SameRankIsIdentity()
    {
        var scalar = true;
        Assert.Equal(scalar, AnyRank.Coerce(scalar, 0));   // a value type: equal (boxing precludes Same)
        var array = new[] { true, false };
        Assert.Same(array, AnyRank.Coerce(array, 1));       // a reference: the very same array, no copy
        Assert.Null(AnyRank.Coerce(null, 2));
    }

    [Fact]
    public void Coerce_DownTakesFirstElement()
    {
        var map = new bool[2, 3] { { true, false, true }, { false, true, false } };
        var row = (bool[])AnyRank.Coerce(map, 1)!;      // row 0
        Assert.Equal(new[] { true, false, true }, row);
        Assert.Equal(true, AnyRank.Coerce(map, 0));      // [0, 0]
    }

    [Fact]
    public void Coerce_UpBroadcasts()
    {
        var filled = (bool[,])AnyRank.Coerce(false, 2)!;   // a 1×1 of the scalar
        Assert.Equal(new bool[1, 1] { { false } }, filled);

        var stripe = (bool[,])AnyRank.Coerce(new[] { true, false, true }, 2)!;   // a single row
        Assert.Equal(new bool[1, 3] { { true, false, true } }, stripe);
    }

    // -- Connection rules ------------------------------------------------------------------------

    [Fact]
    public void Connection_AnyRankFlowsWithAnyRankOfSameElement()
    {
        var target = In(typeof(AnyRank<bool>));
        Assert.True(Graph.PortTypesCompatible(Out(typeof(bool)), target));
        Assert.True(Graph.PortTypesCompatible(Out(typeof(bool[])), target));
        Assert.True(Graph.PortTypesCompatible(Out(typeof(bool[,])), target));
        Assert.True(Graph.PortTypesCompatible(Out(typeof(AnyRank<bool>)), target));
        // and the other direction
        Assert.True(Graph.PortTypesCompatible(Out(typeof(AnyRank<bool>)), In(typeof(bool))));
        Assert.True(Graph.PortTypesCompatible(Out(typeof(AnyRank<bool>)), In(typeof(bool[,]))));
    }

    [Fact]
    public void Connection_AnyRankRejectsDifferentElement()
    {
        Assert.False(Graph.PortTypesCompatible(Out(typeof(AnyRank<bool>)), In(typeof(int[]))));
        Assert.False(Graph.PortTypesCompatible(Out(typeof(AnyRank<float>)), In(typeof(bool))));
    }

    [Fact]
    public void Connection_ConcreteCrossRankStillRejected()
    {
        // no [*] plug → no magic: a concrete bool[] does NOT feed a concrete bool[,]
        Assert.False(Graph.PortTypesCompatible(Out(typeof(bool[])), In(typeof(bool[,]))));
        Assert.False(Graph.PortTypesCompatible(Out(typeof(bool)), In(typeof(bool[]))));
        Assert.False(Graph.PortTypesCompatible(Out(typeof(bool[])), In(typeof(bool))));
        Assert.True(Graph.PortTypesCompatible(Out(typeof(IPlugField3D<bool>)), In(typeof(AnyRank<bool>))));
        Assert.True(Graph.PortTypesCompatible(Out(typeof(AnyRank<bool>)), In(typeof(IPlugField3D<bool>))));
        Assert.Equal(-1, AnyRank.RankOf(typeof(AnyRank<bool>)));
        Assert.False(PlugField.TryShape(typeof(AnyRank<bool>), out _, out _));
    }

    // -- Not node (Bool[*] in, Bool[*] out) ------------------------------------------------------

    [Fact]
    public async Task Not_ScalarInverts()
    {
        var graph = new Graph();
        var source = BoolScalarSource(graph, true);
        var not = graph.AddNode(StandardNodes.Create()["bool.not"].Create());
        graph.Connect(source.Output<bool>("value"), not.Input<AnyRank<bool>>("value"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(not);
        Assert.False((bool)evaluator.TryGetOutput(not, "value")!);
    }

    [Fact]
    public async Task Not_1DInvertsEach()
    {
        var graph = new Graph();
        var source = BoolArraySource(graph, new[] { true, false, true });
        var not = graph.AddNode(StandardNodes.Create()["bool.not"].Create());
        graph.Connect(source.Output<bool[]>("value"), not.Input<AnyRank<bool>>("value"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(not);
        Assert.Equal(new[] { false, true, false }, (bool[])evaluator.TryGetOutput(not, "value")!);
    }

    [Fact]
    public async Task Not_2DInvertsEach()
    {
        var graph = new Graph();
        var source = BoolMapSource(graph, new bool[2, 2] { { true, false }, { false, true } });
        var not = graph.AddNode(StandardNodes.Create()["bool.not"].Create());
        graph.Connect(source.Output<bool[,]>("value"), not.Input<AnyRank<bool>>("value"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(not);
        Assert.Equal(new bool[2, 2] { { false, true }, { true, false } }, (bool[,])evaluator.TryGetOutput(not, "value")!);
    }

    [Fact]
    public async Task Not_ArrayFeedsScalar_TakesFirstElement()
    {
        var graph = new Graph();
        var source = BoolArraySource(graph, new[] { true, false });
        var not = graph.AddNode(StandardNodes.Create()["bool.not"].Create());
        var consumer = BoolScalarConsumer(graph);
        graph.Connect(source.Output<bool[]>("value"), not.Input<AnyRank<bool>>("value"));
        graph.Connect(not.Output<AnyRank<bool>>("value"), consumer.Input<bool>("in"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(consumer);
        // Not flipped {true, false} → {false, true}; the scalar consumer takes the first: false
        Assert.False((bool)evaluator.TryGetOutput(consumer, "out")!);
    }

    [Fact]
    public async Task Not_ScalarFeedsMap_Broadcasts()
    {
        var graph = new Graph();
        var source = BoolScalarSource(graph, true);
        var not = graph.AddNode(StandardNodes.Create()["bool.not"].Create());
        var consumer = BoolMapConsumer(graph);
        graph.Connect(source.Output<bool>("value"), not.Input<AnyRank<bool>>("value"));
        graph.Connect(not.Output<AnyRank<bool>>("value"), consumer.Input<bool[,]>("in"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(consumer);
        // Not flipped true → false; the map consumer broadcasts it to a 1×1 map
        Assert.Equal(new bool[1, 1] { { false } }, (bool[,])evaluator.TryGetOutput(consumer, "out")!);
    }

    [Fact]
    public void Registry_HasOneNotNode()
    {
        var registry = StandardNodes.Create();
        Assert.True(registry.Contains("bool.not"));
        var type = registry["bool.not"];
        Assert.Equal("Not", type.Name);
        Assert.Equal(typeof(AnyRank<bool>), type.Inputs[0].DataType);
        Assert.Equal(typeof(AnyRank<bool>), type.Outputs[0].DataType);
        Assert.Equal("Bool[*]", type.Inputs[0].TypeName);
    }

    // -- test node helpers -----------------------------------------------------------------------

    private static Node BoolScalarSource(Graph graph, bool value)
        => graph.AddNode(new TestFunctionNodeType("test.bool", null, new[] { new PortSpec("value", typeof(bool)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create());

    private static Node BoolArraySource(Graph graph, bool[] value)
        => graph.AddNode(new TestFunctionNodeType("test.boolarr", null, new[] { new PortSpec("value", typeof(bool[])) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create());

    private static Node BoolMapSource(Graph graph, bool[,] value)
        => graph.AddNode(new TestFunctionNodeType("test.boolmap", null, new[] { new PortSpec("value", typeof(bool[,])) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create());

    private static Node BoolScalarConsumer(Graph graph)
        => graph.AddNode(new TestFunctionNodeType("test.bscalar", new[] { new PortSpec("in", typeof(bool)) },
            new[] { new PortSpec("out", typeof(bool)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["out"] = ctx.GetInput<bool>("in") })).Create());

    private static Node BoolMapConsumer(Graph graph)
        => graph.AddNode(new TestFunctionNodeType("test.bmap", new[] { new PortSpec("in", typeof(bool[,])) },
            new[] { new PortSpec("out", typeof(bool[,])) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["out"] = ctx.GetInput<bool[,]>("in") })).Create());

    private static readonly Node _owner = new TestFunctionNodeType("test.fake", null, null,
        (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal))).Create();

    private static Port Out(Type dataType) => new TestOutputPort(dataType);
    private static Port In(Type dataType) => new TestInputPort(dataType);

    private sealed class TestOutputPort : OutputPort
    {
        internal TestOutputPort(Type dataType) : base("out", dataType, _owner) { }
    }

    private sealed class TestInputPort : InputPort
    {
        internal TestInputPort(Type dataType) : base("in", dataType, _owner) { }
    }
}