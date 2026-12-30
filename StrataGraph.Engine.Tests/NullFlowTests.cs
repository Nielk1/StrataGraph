using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>Missing data propagates through an unused graph branch without aborting evaluation.</summary>
public class NullFlowTests
{
    private static Node NullInt16Source(Graph graph)
        => graph.AddNode(new TestFunctionNodeType("test.nullint16", null,
            new[] { new PortSpec("value", typeof(Int16[,])) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null })).Create());

    [Fact]
    public async Task Extents_NullInput_EmitsNullMinMax_WithoutThrowing()
    {
        var graph = new Graph();
        var registry = TestGraphs.NumericRegistry();
        var source = NullInt16Source(graph);
        var extents = graph.AddNode(registry["extents.int16"].Create());
        graph.Connect(source.Output<Int16[,]>("value"), extents.Input<AnyRank<Int16>>("value"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(extents); // throws if the node faults on the null input
        Assert.Null(evaluator.TryGetOutput(extents, "min"));
        Assert.Null(evaluator.TryGetOutput(extents, "max"));
    }

    [Fact]
    public async Task Extents_NullInput_FeedsRasterize_WhichEmitsNullImage_WithoutThrowing()
    {
        // The dead branch of the pipeline: null array -> Extents (null min/max) -> Rasterize (null image).
        var graph = new Graph();
        var registry = TestGraphs.NumericRegistry();
        var source = NullInt16Source(graph);
        var extents = graph.AddNode(registry["extents.int16"].Create());
        var rasterize = graph.AddNode(registry["rasterize.int16"].Create());
        graph.Connect(source.Output<Int16[,]>("value"), extents.Input<AnyRank<Int16>>("value"));
        graph.Connect(extents.Output<Int16>("min"), rasterize.Input<Int16>("min"));
        graph.Connect(extents.Output<Int16>("max"), rasterize.Input<Int16>("max"));
        graph.Connect(source.Output<Int16[,]>("value"), rasterize.Input<Int16[,]>("value"));

        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(rasterize.Output<ImageMap8>("image"));
        Assert.Null(image);
    }

    [Fact]
    public async Task ImagePreview_NullImage_PassesNullThrough_WithoutThrowing()
    {
        // A null ImageMap8 (e.g. the dead branch of a rasterize pair) must pass through, not abort.
        var nullImage = new TestFunctionNodeType("test.nullimage", null,
            new[] { new PortSpec("value", typeof(ImageMap8)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null }));

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(nullImage.Create());
        var preview = graph.AddNode(registry["image.preview"].Create());
        graph.Connect(source.Output<ImageMap8>("value"), preview.Input<ImageMap8>("image"));

        var image = await new GraphEvaluator(graph).PullAsync<ImageMap8>(preview.Output<ImageMap8>("image"));
        Assert.Null(image);
    }
}
