using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests.Battlezone;

[Trait("Category", "Battlezone")]
public class ImportPipelineTests(TerrainFixtures maps) : IClassFixture<TerrainFixtures>
{
    /// <summary>
    /// Builds the reported pipeline for a TER file: Import -> (Extents + Rasterize) for both the
    /// Int16 and the float height -> Coalesce over the two images. Returns the Int16-branch image
    /// (pulled directly) and the coalesced result.
    /// </summary>
    private static async Task<(ImageMap8? int16Image, ImageMap8? floatImage, ImageMap8? coalesced)> RunImportPipeline(string file)
    {
        var registry = StandardNodes.Create();
        var graph = new Graph();
        var import = graph.AddNode(registry["battlezone.ter.import"].Create());
        import.SetValue("path", file);

        // Int16 branch.
        var ext16 = graph.AddNode(registry["extents.int16"].Create());
        var ras16 = graph.AddNode(registry["rasterize.int16"].Create());
        graph.Connect(import.Output<IPlugField2D<Int16>>("height16"), ext16.Input<AnyRank<Int16>>("value"));
        graph.Connect(ext16.Output<Int16>("min"), ras16.Input<Int16>("min"));
        graph.Connect(ext16.Output<Int16>("max"), ras16.Input<Int16>("max"));
        graph.Connect(import.Output<IPlugField2D<Int16>>("height16"), ras16.Input<Int16[,]>("value"));

        // Float branch.
        var ext32 = graph.AddNode(registry["extents.float32"].Create());
        var ras32 = graph.AddNode(registry["rasterize.float32"].Create());
        graph.Connect(import.Output<IPlugField2D<float>>("height32"), ext32.Input<AnyRank<float>>("value"));
        graph.Connect(ext32.Output<float>("min"), ras32.Input<float>("min"));
        graph.Connect(ext32.Output<float>("max"), ras32.Input<float>("max"));
        graph.Connect(import.Output<IPlugField2D<float>>("height32"), ras32.Input<float[,]>("value"));

        var coalesce = graph.AddNode(registry["null.coalesce"].Create());
        graph.Connect(ras16.Output<ImageMap8>("image"), coalesce.Input<object>("value"));
        graph.Connect(ras32.Output<ImageMap8>("image"), coalesce.Input<object>("fallback"));

        var evaluator = new GraphEvaluator(graph);
        var int16Image = await evaluator.PullAsync<ImageMap8>(ras16.Output<ImageMap8>("image"));
        var floatImage = await evaluator.PullAsync<ImageMap8>(ras32.Output<ImageMap8>("image"));
        var coalesced = await evaluator.PullAsync<object>(coalesce.Output<object>("value")) as ImageMap8;
        return (int16Image, floatImage, coalesced);
    }

    [Fact]
    public async Task Import_BZ2_NullFloatBranch_CoalesceYieldsInt16Image()
    {
        // BZ2 file: height16 has data, height32 is null — the null branch must not abort the run.
        var (int16Image, floatImage, coalesced) = await RunImportPipeline(maps.Integer);

        Assert.NotNull(int16Image);
        Assert.Null(floatImage);
        Assert.NotNull(coalesced);
        Assert.Same(int16Image, coalesced); // coalesce picked the branch that has data
    }

    [Fact]
    public async Task Import_BZCC_NullInt16Branch_CoalesceYieldsFloatImage()
    {
        // BZCC file: height32 has data, height16 is null — mirror of the BZ2 case.
        var (int16Image, floatImage, coalesced) = await RunImportPipeline(maps.Floating);

        Assert.Null(int16Image);
        Assert.NotNull(floatImage);
        Assert.NotNull(coalesced);
        Assert.Same(floatImage, coalesced); // coalesce fell back to the branch that has data
    }
}
