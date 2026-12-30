using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Documents.Tests.Battlezone;

[Trait("Category", "Battlezone")]
public sealed class ZoneWorkflowTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private string FilePath(string extension) => Path.Combine(_dir, "map." + extension);

    private WorkflowPlan Plan(FieldDocument doc)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Workflows", "Battlezone HGT.sgwf");
        var graph = WorkflowSerializer.Load(path, StandardNodes.Create(), issue => throw new InvalidDataException(issue));
        Assert.Equal(WorkflowCategory.Importer, graph.Category);
        Assert.All(graph.Globals, g => Assert.IsType<FilePathEditor>(g.EffectiveEditor));
        return new WorkflowPlan(doc, null, graph);
    }

    // Write six complete zones in southwest-first file order, with continuous joins
    // only at the correct stride. Each layer independently identifies the 2×3 map.
    private void Write(string extension)
    {
        using var writer = new BinaryWriter(File.Create(FilePath(extension)));
        int edge = extension == "mat" ? 64 : 128;
        for (int z = 0; z < 6; z++)
            for (int y = 0; y < edge; y++)
                for (int x = 0; x < edge; x++)
                {
                    int east = z % 2 * edge + x, north = z / 2 * edge + y;
                    if (extension == "HGT") writer.Write((ushort)((east + 3 * north) | ((z & 3) << 14)));
                    else if (extension == "lgt") writer.Write((byte)((east + 4) / 8 + 3 * ((north + 4) / 8)));
                    else
                    {
                        int material = ((east + 4) / 16 + 3 * ((north + 4) / 16)) % 14;
                        writer.Write((ushort)(material * 0x1100 + (x & 3)));
                    }
                }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public async Task EveryNonemptySubsetResolvesOneNorthUpGrid(int mask)
    {
        bool height = (mask & 1) != 0, light = (mask & 2) != 0, material = (mask & 4) != 0;
        if (height) Write("HGT");
        if (light) Write("lgt");
        if (material) Write("mat");
        var doc = new FieldDocument();
        var plan = Plan(doc);
        plan.Graph.Globals.Single(g => g.Name == "Map").Value = FilePath(height ? "HGT" : light ? "lgt" : "mat");
        var run = await plan.CreateAsync("Map");
        Assert.Equal("heuristic", run.Value("source"));
        Assert.Equal("2", run.Value("zoneCols"));
        Assert.Equal("3", run.Value("zoneRows"));
        Assert.Equal(height, doc.Fields.Any(f => f.Spec.Name == "elevation"));
        Assert.Equal(light, doc.Fields.Any(f => f.Spec.Name == "light"));
        Assert.Equal(material, doc.Fields.Any(f => f.Spec.Name == "base"));
        if (height)
        {
            var grid = doc.Find("elevation");
            Assert.Equal("core.elevation", grid.Spec.Semantic);
            Assert.True(grid.Editable);
            Assert.Equal((256, 384), (grid.Width, grid.Height));
            Assert.Equal(1149d, grid.Number(0, 0));
            Assert.Equal(255d, grid.Number(255, 383));
            Assert.Equal((0d, 3830d), grid.Spec.Domain.World(0, 0));
            Assert.Equal(.1, grid.Spec.Domain.Granularity);
            Assert.True((bool)doc.Find("coplanarSquares")[255, 383]);
        }
        if (light) Assert.Equal(144d, doc.Find("light").Number(0, 0));
        if (material)
        {
            var grid = doc.Find("base");
            Assert.Equal((128, 192), (grid.Width, grid.Height));
            Assert.Equal((20d, -20d), (grid.Spec.Domain.Dx, grid.Spec.Domain.Dz));
            Assert.Equal(8d, grid.Number(0, 0));
            Assert.Equal(3d, doc.Find("variant").Number(127, 191));
        }
    }

    [Theory]
    [InlineData("Width=3840\nDepth=2560", "TRN", 3)]
    [InlineData("Depth=2560", "TRN", 3)]
    [InlineData("Width=3840", "TRN", 3)]
    [InlineData("Height=3840", "heuristic", 2)]
    public async Task ExplicitSidecarUsesWorldBoundsAndIgnoresReferenceHeight(string size, string source, int cols)
    {
        Write("HGT");
        File.WriteAllText(FilePath("trn"), $"[Size]\nMinX=-1280.0 ; west\nMinZ=-2560\n{size}\n");
        var doc = new FieldDocument();
        var plan = Plan(doc);
        plan.Graph.Globals.Single(g => g.Name == "HGT").Value = FilePath("HGT");
        plan.Graph.Globals.Single(g => g.Name == "TRN").Value = FilePath("trn");
        var run = await plan.CreateAsync("Map");
        Assert.Equal(source, run.Value("source"));
        var grid = doc.Find("elevation");
        Assert.Equal(128 * cols, grid.Width);
        Assert.Equal((-1280d, -2560d), grid.Spec.Domain.World(0, grid.Height - 1));
    }

    [Fact]
    public async Task MissingLayersCannotCreateAMetadataOnlyDocument()
    {
        var doc = new FieldDocument();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Plan(doc).CreateAsync("Map"));
        Assert.Contains("at least one", error.Message);
        Assert.Empty(doc.Runs);
    }
}
