using System.Text.Json.Nodes;
using Bz2TerFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Documents.Tests.Battlezone;

[Collection("Workflow registry")]
[Trait("Category", "Battlezone")]
public sealed class TerrainDocumentTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private string Project => Path.Combine(_dir, "map.sgproj");
    public TerrainDocumentTests() => WorkflowRegistryStore.UseRegistryDirectoryForTests(
        Path.Combine(AppContext.BaseDirectory, "Battlezone", "Fixtures"));

    public void Dispose()
    {
        WorkflowRegistryStore.UseRegistryDirectoryForTests(null);
        Directory.Delete(_dir, true);
    }

    [Fact]
    public void ImporterRoundTripsWithItsBoxAndFilePickers()
    {
        var original = TerrainWorkflows.Importer();
        var path = Path.Combine(_dir, "roundtrip.sgwf");
        WorkflowSerializer.Save(original, path);
        var copy = WorkflowSerializer.Load(path, StandardNodes.Create(), issue => throw new InvalidDataException(issue));

        Assert.Equal(WorkflowCategory.Importer, copy.Category);
        Assert.Equal(original.Nodes.Select(n => (n.Id, n.Type.Id)), copy.Nodes.Select(n => (n.Id, n.Type.Id)));
        Assert.Equal(original.Connections.Select(c => (c.Source.FullName, c.Target.FullName)),
            copy.Connections.Select(c => (c.Source.FullName, c.Target.FullName)));
        Assert.Contains(copy.Nodes, n => n is WorkflowNode);
        foreach (var name in new[] { "Map", "TER", "TRN" })
        {
            var global = copy.Globals.Single(g => g.Name == name);
            Assert.IsType<FilePathEditor>(global.EffectiveEditor);
            Assert.Contains(copy.Nodes.SelectMany(n => n.Inputs.OfType<InputPort>()), p => p.Pin?.Name == name);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompanionFileCalibratesTheImportedSurface(bool discoverFromMap)
    {
        var path = Sample;
        var companion = Path.ChangeExtension(path, ".trn");
        new Bz2TrnFile.Trn2File { SizeMetersPerGrid = 4f, SizeHeightGranularity = .25f }.Write(companion);
        var graph = TerrainWorkflows.Importer();
        var terrain = graph.Globals.Single(g => g.Name == "TER");
        var settings = graph.Globals.Single(g => g.Name == "TRN");
        Assert.Contains("*.ter", Assert.IsType<FilePathEditor>(terrain.EffectiveEditor).DialogFilter);
        Assert.Contains("*.trn", Assert.IsType<FilePathEditor>(settings.EffectiveEditor).DialogFilter);
        if (discoverFromMap)
            graph.Globals.Single(g => g.Name == "Map").Value = path;
        else
        {
            terrain.Value = path;
            settings.Value = companion;
        }

        var doc = new FieldDocument();
        await new WorkflowPlan(doc, null, graph).CreateAsync("Calibrated");
        var domain = doc.Find("height32").Spec.Domain;
        Assert.Equal(1d, domain.VertexSpacing);
        Assert.Equal(2.5d, domain.Granularity);
    }

    private string Sample
    {
        get
        {
            var path = Path.Combine(_dir, "generated.ter");
            if (File.Exists(path)) return path;
            // Rectangular map with a nonzero origin and distinct samples to expose flipped coordinates.
            var map = new BZCCTerFile(6, -96, -64, 96, 64);
            for (int y = 0; y < map.Height; y++)
                for (int x = 0; x < map.Width; x++)
                {
                    map.HeightMap[y, x] = x - 2 * y + .25f;
                    map.ColorMap[y, x] = new Color24((byte)x, (byte)y, 127);
                    map.Alpha[1][y, x] = (byte)(x + y);
                }
            map.Cell[2, 3] = (CellType)2;
            map.Info[1, 0] = 0xDA520FA1;
            map.LayerConfig[1][1, 0] = 0x37;
            map.Write(path);
            return path;
        }
    }

    private static void Paint(FieldDocument doc, Field field, object value)
    {
        using var edit = doc.Begin("paint");
        edit.Set(field, 0, 0, value);
        edit.Commit();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task TerrainRoundTrip(int version)
    {
        TerFileBase ter = version < 4 ? new BZ2TerFile((uint)version, -4, -4, 4, 4) :
            new BZCCTerFile((uint)version, -16, -16, 16, 16);
        for (int y = 0; y < ter.Height; y++)
            for (int x = 0; x < ter.Width; x++) ter.ColorMap[y, x] = new Color24((byte)y, (byte)x, 253);
        ter.Info[1, 0] = 0xDA520FA1;
        ter.Alpha[1][ter.Height - 1, 0] = 244;
        ter.LayerConfig[1][1, 0] = 0x37;
        ter.Cell[ter.Height - 1, 0] = (CellType)0x80;
        var bytes = ter.WriteToBytes();
        if (version < 3)
        {
            int start = version == 0 ? 0 : 16;
            bytes[start + 150] = 0xCC;
            bytes[start + 250] |= 0xE0;
            if (version == 2) bytes[start + 279] = 0xAE;
        }
        var doc = await TerrainWorkflows.Import(bytes);
        ProjectStore.Save(doc, Project);
        doc = ProjectStore.Load(Project);
        Assert.Equal(bytes, await TerrainWorkflows.Export(doc));
        Assert.Equal((byte)244, doc.Find("alpha2")[0, 0]);
        Assert.Equal(new UInt4(10), doc.Find("layer1")[0, 0]);
        using (var edit = doc.Begin("Multi"))
        {
            edit.Set(doc.Find("layer1"), 0, 0, new UInt4(3));
            edit.Set(doc.Find("alpha2"), 0, 0, (byte)58);
            if (version > 0) edit.Set(doc.Find("water"), 0, 0, true);
            if (version == 6) edit.Set(doc.Find("uvMode1"), 0, 0, UVMode.Triplanar);
            if (version >= 4) edit.Set(doc.Find("height32"), 0, 0, 4.5f);
            else edit.Set(doc.Find("height16"), 0, 0, (short)-141);
            edit.Commit();
        }
        var exported = await TerrainWorkflows.Export(doc);
        var after = TerFileBase.Read(exported);
        if (version < 3)
        {
            int start = version == 0 ? 0 : 16;
            Assert.Equal(0xCC, exported[start + 150]);
            Assert.Equal(0xE0, exported[start + 250] & 0xF0);
            if (version == 2) Assert.Equal(0xAE, exported[start + 279]);
        }
        Assert.Equal(version < 3 ? 0xF31u : 0xDA520F31u, after.Info[1, 0]);
        if (version > 0)
        {
            Assert.Equal(ter.GridMinX, after.GridMinX);
            Assert.Equal((CellType)0x82, after.Cell[ter.Height - 1, 0]);
        }
        if (version == 6) Assert.Equal(0xB7, after.LayerConfig[1][1, 0]);
        Assert.Equal(58, after.Alpha[1][ter.Height - 1, 0]);
        if (version >= 4) Assert.Equal(4.5f, ((BZCCTerFile)after).HeightMap[ter.Height - 1, 0]);
        else Assert.Equal(-141, ((BZ2TerFile)after).HeightMap[ter.Height - 1, 0]);
        doc.Undo();
        Assert.False(doc.Dirty);
        Assert.Equal(bytes, await TerrainWorkflows.Export(doc));
        doc.Redo();
        Assert.Equal(exported, await TerrainWorkflows.Export(doc));
    }

    [Fact]
    public async Task GeneratedMapFromImportThroughWorkflowAndProject()
    {
        var path = Sample;
        var doc = await TerrainWorkflows.Import(File.ReadAllBytes(path));
        var field = doc.Find("height32");
        float before = (float)field[145, 32];
        var graph = TestWorkflows.Load("Raise");
        var run = await FieldWorkflows.EvaluateAsync(doc, field, graph);
        run.Apply(selection: new Area(145, 32, 1, 1));
        ProjectStore.Save(doc, Project);
        var restored = ProjectStore.Load(Project);
        var edited = await TerrainWorkflows.Import(await TerrainWorkflows.Export(restored));
        Assert.Equal(before + 5f, edited.Find("height32")[145, 32]);
        Assert.Equal(field[145, 33], edited.Find("height32")[145, 33]);
        Assert.Equal(doc.Find("symmetry0")[6, 3], edited.Find("symmetry0")[6, 3]);
    }

    [Fact]
    public async Task OldProjectAcquiresTerrainGroupAndMetersOnFirstLoad()
    {
        var original = File.ReadAllBytes(Sample);
        var doc = await TerrainWorkflows.Import(original);
        var path = Path.Combine(_dir, "v1.sgproj");
        ProjectStore.Save(doc, path);
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        manifest["Version"] = 1;
        manifest["Terrain"] = true;
        manifest.Remove("Runs");
        var folder = Path.Combine(path + ".data", Guid.Parse(manifest["Generation"]!.ToString()).ToString("N"));
        File.Move(Directory.GetFiles(folder, "*.source").Single(), Path.Combine(folder, "source.ter"));
        foreach (var field in manifest["Fields"]!.AsArray())
        {
            field!.AsObject().Remove("RunId");
            field["TerSlot"] = field["Binding"]?.DeepClone();
            field.AsObject().Remove("Binding");
            field.AsObject().Remove("Material");
            field.AsObject().Remove("Topology");
            var domain = field["Domain"]!.AsObject();
            domain.Remove("Granularity");
            domain.Remove("ColumnStride");
            if (domain["Name"]!.ToString() == "Cells") domain["Name"] = "Clusters";
            foreach (var k in new[] { "X", "Z", "Dx", "Dz" }) domain[k] = domain[k]!.GetValue<double>() / 2;
        }
        File.WriteAllText(path, manifest.ToJsonString());
        var migrated = ProjectStore.Load(path);
        Assert.Equal("6", Assert.Single(migrated.Runs).Value("version"));
        Assert.Equal(doc.Find("height32").Spec.Domain, migrated.Find("height32").Spec.Domain);
        ProjectStore.Save(migrated, path);
        Assert.Equal(original, await TerrainWorkflows.Export(ProjectStore.Load(path)));
    }

    [Fact]
    public async Task TwoImportsPersistIndependentlyAndExportWithRemapping()
    {
        var doc = new FieldDocument();
        var first = await TerrainWorkflows.Import(doc, Sample);
        var second = await TerrainWorkflows.Import(doc, Sample);
        Assert.NotEqual(first.Id, second.Id);
        Assert.NotEqual(first.Title, second.Title);
        Assert.Equal("6", first.Value("version"));
        Assert.Equal("192", second.Value("width"));
        Assert.Equal("128", second.Value("height"));
        Assert.Throws<InvalidOperationException>(() => doc.Find("height32"));
        var h = doc.Fields.First(f => f.Spec.RunId == first.Id && f.Spec.Name == "height32");
        Assert.Equal(2, h.Spec.Domain.Dx);
        Assert.Equal(-2, h.Spec.Domain.Dz);
        using (var e = doc.Begin("change"))
        {
            e.Set(h, 10, 9, 321.5f);
            e.Commit();
        }
        string file = Path.Combine(_dir, "map.sgproj");
        ProjectStore.Save(doc, file);
        doc = ProjectStore.Load(file);
        Assert.Equal(2, doc.Runs.Count);
        Assert.Equal("192", doc.Runs[0].Value("width"));
        var plan = new WorkflowPlan(doc, null, TerrainWorkflows.Exporter(), doc.Runs[1]);
        Assert.Equal(6, plan.Graph.Globals.Single().Value);
        Assert.Equal(second.Id, plan.Inputs["height32"]!.Spec.RunId);
        Assert.Equal(File.ReadAllBytes(Sample), (await plan.ExportAsync()).Data);
        plan.Inputs["height32"] = doc.Fields.First(f => f.Spec.Id == h.Spec.Id);
        var edited = (BZCCTerFile)TerFileBase.Read((await plan.ExportAsync()).Data);
        Assert.Equal(321.5f, edited.HeightMap[118, 10]);
        Assert.Equal(-96, edited.GridMinX);
    }

    [Fact]
    public async Task UnassignedOptionalInputsKeepMatchingTemplateData()
    {
        var doc = new FieldDocument();
        var run = await TerrainWorkflows.Import(doc, Sample);
        var plan = new WorkflowPlan(doc, null, TerrainWorkflows.Exporter(), run);
        foreach (var key in new[] { "color", "water", "layer0", "layer1", "symmetry0", "scale1", "uvMode2" })
        {
            Assert.NotNull(plan.Inputs[key]);
            plan.Inputs[key] = null;
        }
        Assert.Equal(File.ReadAllBytes(Sample), (await plan.ExportAsync()).Data);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task NativeImportExportAndPhysicalUnits(int v)
    {
        TerFileBase t = v < 4 ? new BZ2TerFile((uint)v, 0, 0, 16, 16) : new BZCCTerFile((uint)v, 0, 0, 16, 16);
        for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) t.ColorMap[y, x] = new Color24(13, 80, 90);
        string path = Path.Combine(_dir, "original.ter");
        t.Write(path);
        var doc = new FieldDocument();
        await TerrainWorkflows.Import(doc, path);
        var height = doc.Find(v < 4 ? "height16" : "height32");
        var cluster = doc.Find("layer0");
        Assert.Equal(v < 4 ? 8 : 2, height.Spec.Domain.Dx);
        Assert.Equal(v < 4 ? 0.1 : 1, height.Spec.Domain.Granularity);
        Assert.Equal(32, cluster.Spec.Domain.Dx);
        Assert.Equal(File.ReadAllBytes(path), await TerrainWorkflows.Export(doc));
        using (var change = doc.Begin("scale"))
        {
            change.SetScale(cluster, 5, .25);
            change.Commit();
        }
        Assert.Equal(5, height.Spec.Domain.Dx);
        Assert.Equal(1, height.Spec.Domain.Elevation(4));
        var corner = height.Spec.Domain.World(0, 0);
        Assert.Equal(v == 0 ? (-40d, 35d) : (0d, 75d), corner);
        Assert.Equal((0, 0), cluster.Spec.Domain.Nearest(corner.X, corner.Z));
        Assert.Equal("5", doc.Runs[0].Value("spacing"));
        Assert.Equal(v < 4 ? 20 : 80, cluster.Spec.Domain.Dx);
        doc.Undo();
        Assert.Equal(32, cluster.Spec.Domain.Dx);
        Assert.Equal(v < 4 ? "8" : "2", doc.Runs[0].Value("spacing"));
        doc.Undo();
        Assert.Empty(doc.Fields);
        Assert.Empty(doc.Runs);
        doc.Redo();
        doc.Redo();
        string project = Path.Combine(_dir, "test.sgproj");
        ProjectStore.Save(doc, project);
        var loaded = ProjectStore.Load(project);
        Assert.Equal(.25, loaded.Find(height.Spec.Name).Spec.Domain.Granularity);
        Assert.Equal(File.ReadAllBytes(path), await TerrainWorkflows.Export(loaded));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public async Task ImportedLiveGridSurvivesMissingOriginalAndReactsToSettings(int version)
    {
        var path = Path.Combine(_dir, "source.ter");
        TerFileBase t = version == 3 ? new BZ2TerFile(3, 0, 0, 16, 16) : new BZCCTerFile(6, 0, 0, 16, 16);
        for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) t.ColorMap[y, x] = new Color24(0, 1, 2);
        t.Write(path);
        var doc = new FieldDocument();
        var plan = new WorkflowPlan(doc, null, TerrainWorkflows.Importer(preview: true));
        plan.Graph.Globals.Single(g => g.Name == "TER").Value = path;
        await plan.CreateAsync("Original");
        File.Delete(path);
        var q = doc.Find("Quantized");
        var source = doc.Find(version == 3 ? "height16" : "height32");
        Assert.Same(source, Assert.Single(q.Sources));
        Assert.False(q.Editable);
        Assert.DoesNotContain(q.Parameters, p => p.Name == "TER");
        Paint(doc, source, version == 3 ? (object)(short)17 : 17f);
        Assert.Equal(20d, q[0, 0]);
        doc.UpdateParameters(q, new Dictionary<string, string> { { "Step", "4" } });
        Assert.Equal(16d, q[0, 0]);
        doc.Undo();
        Assert.Equal(20d, q[0, 0]);
        doc.Redo();
        ProjectStore.Save(doc, Project);
        doc = ProjectStore.Load(Project);
        q = doc.Find("Quantized");
        Assert.Equal(16d, q[0, 0]);
        Paint(doc, q.Root, version == 3 ? (object)(short)7 : 7f);
        Assert.Equal(8d, q[0, 0]);
        Assert.Equal(version == 3 ? .1 : 1, q.Spec.Domain.Granularity);
        Assert.Equal((uint)version, TerFileBase.Read(await TerrainWorkflows.Export(doc)).Version);
    }

    [Fact]
    public async Task DeleteAcrossRunsAndSaveEmptyProject()
    {
        var doc = await TerrainWorkflows.Import(File.ReadAllBytes(Sample));
        var run = Assert.Single(doc.Runs);
        var source = doc.Find("height32");
        await new WorkflowPlan(doc, source, TestWorkflows.Load("Quantized preview")).CreateAsync("Levels");
        var preview = doc.Find("Quantized");
        doc.Delete([], run.Id, ["width"]);
        Assert.Null(doc.Runs.First().Value("width"));
        doc.Undo();
        Assert.Equal("192", doc.Runs.First().Value("width"));
        doc.Delete([source]);
        Assert.DoesNotContain(preview, doc.Fields);
        Assert.Single(doc.Runs);
        Assert.True(doc.Find("layer0").Editable);
        doc.Undo();
        Assert.Contains(preview, doc.Fields);
        doc.Delete([], run.Id, wholeRun: true);
        Assert.Empty(doc.Runs);
        Assert.Empty(doc.Fields);
        ProjectStore.Save(doc, Project);
        Assert.Empty(ProjectStore.Load(Project).Fields);
        doc.Undo();
        Assert.True(doc.HasTemplates);
        Assert.Contains(preview, doc.Fields);
    }

    [Fact]
    public async Task OutputsDrivePresentationEvenWhenTheFileTemplateIsOmitted()
    {
        var graph = TerrainWorkflows.Importer();
        graph.RemoveNode(graph["outtemplate"]);
        graph.Globals.Single(g => g.Name == "TER").Value = Sample;
        var height = graph["outheight32"];
        height.SetValue("name", "Bedrock");
        height.SetValue("folder", "Map/Surface");
        graph["outspacing"].SetValue("name", "Pitch");
        var doc = new FieldDocument();
        var run = await new WorkflowPlan(doc, null, graph).CreateAsync("Example");
        Assert.False(run.HasTemplate);
        var field = doc.Find("Example/Map/Surface/Bedrock");
        Assert.Equal("core.elevation", field.Spec.Semantic);
        Assert.Equal("battlezone.ter", field.Spec.Material);
        Assert.Equal((-192d, 126d), field.Spec.Domain.World(0, 0));
        Assert.Equal(2, field.Spec.Domain.VertexSpacing);
        Assert.Equal(32, doc.Find("Example/Clusters/layer0").Spec.Domain.Dx);
        Assert.Equal("Example/Flags/water", doc.Find("water").Path);
        Assert.Equal("Example/Terrain/alpha2", doc.Find("alpha2").Path);
        var export = new WorkflowPlan(doc, field, TerrainWorkflows.Exporter());
        Assert.Same(field, export.Inputs["height32"]);
        using (var e = doc.Begin("Calibrate"))
        {
            e.SetScale(doc.Find("layer0"), 3, .25);
            e.Commit();
        }
        Assert.Equal("3", doc.Runs.Single().Value("Pitch"));
        Assert.Equal(48, doc.Find("layer0").Spec.Domain.Dx);
        doc.Undo();
        Assert.Equal("2", doc.Runs.Single().Value("Pitch"));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task OlderRunsKeepTheirAlignmentAndOpaqueTemplate(int version)
    {
        var bytes = File.ReadAllBytes(Sample);
        var doc = await TerrainWorkflows.Import(bytes);
        ProjectStore.Save(doc, Project);
        var manifest = JsonNode.Parse(File.ReadAllText(Project))!.AsObject();
        manifest["Version"] = version;
        manifest["Terrain"] = true;
        var folder = Path.Combine(Project + ".data", Guid.Parse(manifest["Generation"]!.ToString()).ToString("N"));
        var file = Directory.GetFiles(folder, "*.source").Single();
        File.Move(file, Path.ChangeExtension(file, "ter"));
        var job = manifest["Runs"]![0]!.AsObject();
        job["Terrain"] = true;
        job.Remove("HasTemplate");
        foreach (var s in job["Scalars"]!.AsArray())
        {
            foreach (var k in new[] { "Semantic", "Folder", "Binding" }) s!.AsObject().Remove(k);
        }
        foreach (var n in manifest["Fields"]!.AsArray())
        {
            var f = n!.AsObject();
            f["TerSlot"] = f["Binding"]?.DeepClone();
            foreach (var k in new[] { "Binding", "Material", "Topology" }) f.Remove(k);
            var d = f["Domain"]!.AsObject();
            d.Remove("ColumnStride");
            if (d["Name"]!.ToString() == "Cells") d["Name"] = "Clusters";
        }
        File.WriteAllText(Project, manifest.ToJsonString());
        doc = ProjectStore.Load(Project);
        Assert.Equal("Values", doc.Runs.Single().Scalars.First().Folder);
        Assert.Equal("battlezone.ter", doc.Find("height32").Spec.Material);
        Assert.Equal(2, doc.Find("layer0").Spec.Domain.VertexSpacing);
        ProjectStore.Save(doc, Project);
        Assert.Equal(bytes, await TerrainWorkflows.Export(ProjectStore.Load(Project)));
    }
}
