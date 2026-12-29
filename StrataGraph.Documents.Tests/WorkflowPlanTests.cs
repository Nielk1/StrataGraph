using Bz2TerFile;
using System.Text.Json.Nodes;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Documents.Tests;

public sealed class WorkflowPlanTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_dir,true);
    private static Graph Graph(string name) => WorkflowRegistryStore.Load(name,StandardNodes.Create(), msg=>throw new InvalidDataException(msg))!;
    private static string Valley => Path.Combine(AppContext.BaseDirectory,"Valley.ter");
    private static async Task<DocumentRun> Import(FieldDocument doc,string path)
    {
        var plan=new WorkflowPlan(doc,null,Graph("Battlezone terrain"));
        var parameter=plan.Graph.Globals.Single(g=>g.Name=="Terrain");
        Assert.IsType<FilePathEditor>(parameter.Editor);
        parameter.Value=path;
        return await plan.CreateAsync("Map");
    }

    [Fact]
    public void DeployedRegistryAndCategoryRoundTrip()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory,"Workflows"),WorkflowRegistryStore.GetRegistryDirectory());
        foreach (var kind in Enum.GetValues<WorkflowCategory>())
        {
            var files=WorkflowRegistryStore.List(kind);
            Assert.NotEmpty(files);
            foreach (var file in files)
            {
                var raw=JsonNode.Parse(File.ReadAllText(file.FilePath))!;
                var g=Graph(file.Name);
                foreach (var node in raw["Nodes"]!.AsArray())
                    Assert.Equal(node!["Type"]!.GetValue<string>(),g[node["Id"]!.GetValue<string>()].Type.Id);
                foreach (var global in raw["Globals"]?.AsArray() ?? new JsonArray())
                {
                    var actual=g.Globals.Single(x=>x.Name==global!["Name"]!.GetValue<string>());
                    Assert.Equal(TypeDisplay.Token(actual.DataType),global!["Type"]!.GetValue<string>());
                }
                Assert.Equal(kind,g.Category);
                var path=Path.Combine(_dir,"copy.sgwf");
                WorkflowSerializer.Save(g,path);
                var copy=WorkflowSerializer.Load(path,StandardNodes.Create(),issue=>throw new InvalidDataException(issue));
                Assert.Equal(kind,copy.Clone().Category);
                Assert.Equal(g.Nodes.Select(n=>(n.Id,n.Type.Id)),copy.Nodes.Select(n=>(n.Id,n.Type.Id)));
            }
        }
        Assert.Equal(WorkflowCategory.General,FieldWorkflows.Load(Path.Combine(AppContext.BaseDirectory,"Raise.sgwf")).Category);
    }

    [Fact]
    public async Task OldProjectAcquiresTerrainGroupAndMetersOnFirstLoad()
    {
        var original = File.ReadAllBytes(Valley);
        var doc = await TerrainWorkflows.Import(original);
        var path = Path.Combine(_dir,"v1.sgproj");
        ProjectStore.Save(doc,path);
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        manifest["Version"] = 1;
        manifest["Terrain"] = true;
        manifest.Remove("Runs");
        var folder = Path.Combine(path + ".data",Guid.Parse(manifest["Generation"]!.ToString()).ToString("N"));
        File.Move(Directory.GetFiles(folder,"*.source").Single(),Path.Combine(folder,"source.ter"));
        foreach (var field in manifest["Fields"]!.AsArray())
        {
            field!.AsObject().Remove("RunId");
            field["TerSlot"]=field["Binding"]?.DeepClone();
            field.AsObject().Remove("Binding");
            field.AsObject().Remove("Material");
            field.AsObject().Remove("Topology");
            var domain = field["Domain"]!.AsObject();
            domain.Remove("Granularity");
            domain.Remove("ColumnStride");
            if (domain["Name"]!.ToString()=="Cells") domain["Name"]="Clusters";
            foreach (var k in new[]{"X","Z","Dx","Dz"}) domain[k] = domain[k]!.GetValue<double>() / 2;
        }
        File.WriteAllText(path,manifest.ToJsonString());
        var migrated = ProjectStore.Load(path);
        Assert.Equal("6",Assert.Single(migrated.Runs).Value("version"));
        Assert.Equal(doc.Find("height32").Spec.Domain,migrated.Find("height32").Spec.Domain);
        ProjectStore.Save(migrated,path);
        Assert.Equal(original,await TerrainWorkflows.Export(ProjectStore.Load(path)));
    }

    [Fact]
    public async Task TwoImportsPersistIndependentlyAndExportWithRemapping()
    {
        var doc=new FieldDocument();
        var first=await Import(doc,Valley);
        var second=await Import(doc,Valley);
        Assert.NotEqual(first.Id,second.Id);
        Assert.NotEqual(first.Title,second.Title);
        Assert.Equal("6",first.Value("version"));
        Assert.Equal("192",second.Value("width"));
        Assert.Equal("128",second.Value("height"));
        Assert.Throws<InvalidOperationException>(()=>doc.Find("height32"));
        var h=doc.Fields.First(f=>f.Spec.RunId==first.Id && f.Spec.Name=="height32");
        Assert.Equal(2,h.Spec.Domain.Dx);
        Assert.Equal(-2,h.Spec.Domain.Dz);
        using (var e=doc.Begin("change"))
        {
            e.Set(h,10,9,321.5f);
            e.Commit();
        }
        string file=Path.Combine(_dir,"map.sgproj");
        ProjectStore.Save(doc,file);
        doc=ProjectStore.Load(file);
        Assert.Equal(2,doc.Runs.Count);
        Assert.Equal("192",doc.Runs[0].Value("width"));
        var plan=new WorkflowPlan(doc,null,Graph("Write Battlezone terrain"),doc.Runs[1]);
        Assert.Equal(6,plan.Graph.Globals.Single().Value);
        Assert.Equal(second.Id,plan.Inputs["height32"]!.Spec.RunId);
        Assert.Equal(File.ReadAllBytes(Valley),(await plan.ExportAsync()).Data);
        plan.Inputs["height32"]=doc.Fields.First(f=>f.Spec.Id==h.Spec.Id);
        var edited=(BZCCTerFile)TerFileBase.Read((await plan.ExportAsync()).Data);
        Assert.Equal(321.5f,edited.HeightMap[118,10]);
        Assert.Equal(-96,edited.GridMinX);
    }

    [Fact]
    public async Task UnassignedOptionalInputsKeepMatchingTemplateData()
    {
        var doc = new FieldDocument();
        var run = await Import(doc, Valley);
        var plan = new WorkflowPlan(doc, null, Graph("Write Battlezone terrain"), run);
        foreach (var key in new[] { "color", "water", "layer0", "layer1", "symmetry0", "scale1", "uvMode2" })
        {
            Assert.NotNull(plan.Inputs[key]);
            plan.Inputs[key] = null;
        }
        Assert.Equal(File.ReadAllBytes(Valley), (await plan.ExportAsync()).Data);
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
        TerFileBase t = v < 4 ? new BZ2TerFile((uint)v,0,0,16,16) : new BZCCTerFile((uint)v,0,0,16,16);
        for (int y=0;y<16;y++) for(int x=0;x<16;x++) t.ColorMap[y,x]=new Color24(13,80,90);
        string path=Path.Combine(_dir,"original.ter");
        t.Write(path);
        var doc=new FieldDocument();
        await Import(doc,path);
        var height=doc.Find(v<4?"height16":"height32");
        var cluster=doc.Find("layer0");
        Assert.Equal(v<4?8:2,height.Spec.Domain.Dx);
        Assert.Equal(v < 4 ? 0.1 : 1,height.Spec.Domain.Granularity);
        Assert.Equal(32,cluster.Spec.Domain.Dx);
        Assert.Equal(File.ReadAllBytes(path),await TerrainWorkflows.Export(doc));
        using(var change=doc.Begin("scale"))
        {
            change.SetScale(cluster,5,.25);
            change.Commit();
        }
        Assert.Equal(5,height.Spec.Domain.Dx);
        Assert.Equal(1,height.Spec.Domain.Elevation(4));
        var corner=height.Spec.Domain.World(0,0);
        Assert.Equal(v==0 ? (-40d,35d) : (0d,75d),corner);
        Assert.Equal((0,0),cluster.Spec.Domain.Nearest(corner.X,corner.Z));
        Assert.Equal("5",doc.Runs[0].Value("spacing"));
        Assert.Equal(v<4?20:80,cluster.Spec.Domain.Dx);
        doc.Undo();
        Assert.Equal(32,cluster.Spec.Domain.Dx);
        Assert.Equal(v<4?"8":"2",doc.Runs[0].Value("spacing"));
        doc.Undo();
        Assert.Empty(doc.Fields);
        Assert.Empty(doc.Runs);
        doc.Redo();
        doc.Redo();
        string project=Path.Combine(_dir,"test.sgproj");
        ProjectStore.Save(doc,project);
        var loaded=ProjectStore.Load(project);
        Assert.Equal(.25,loaded.Find(height.Spec.Name).Spec.Domain.Granularity);
        Assert.Equal(File.ReadAllBytes(path),await TerrainWorkflows.Export(loaded));
    }

    [Fact]
    public async Task LiveQuantizationDuplicateReplaceAndUndo()
    {
        var doc=FieldDocument.NewHeight(16,12);
        var h=doc.Fields[0];
        using (var e=doc.Begin("paint")) { e.Set(h,1,1,16f); e.Commit(); }
        var plan=new WorkflowPlan(doc,h,Graph("Quantized preview"));
        await plan.CreateAsync("Preview");
        var q=doc.Find("Quantized");
        Assert.False(q.Editable);
        Assert.False(doc.CanReplace(q,h));
        Assert.Equal(20d,q[1,1]);
        Field copy;
        using (var e=doc.Begin("duplicate"))
        {
            copy=e.Add("Work","Duplicate",q.Snapshot(),q.Spec.Domain,q.Spec.Semantic);
            e.Commit();
        }
        using (var e=doc.Begin("paint")) { e.Set(h,1,1,37f); e.Commit(); }
        Assert.Equal(40d,q[1,1]);
        Assert.Equal(20d,copy[1,1]);
        var id=h.Spec.Id;
        doc.ReplaceFrom(copy,h);
        Assert.Equal(id,h.Spec.Id);
        Assert.Equal(20f,h[1,1]);
        doc.Undo();
        Assert.Equal(37f,h[1,1]);
        Assert.Equal(40d,q[1,1]);
        var derive=new WorkflowPlan(doc,h,Graph("Raise copy"));
        await derive.CreateAsync("Adjusted");
        Assert.Equal(42f,doc.Find("Result")[1,1]);
        Assert.Equal(37f,h[1,1]);
    }

    [Fact]
    public async Task ScalarOnlyProjectAndMultipleOptionalFiles()
    {
        var doc=new FieldDocument();
        var graph=new Graph { Name="Inputs",Category=WorkflowCategory.Importer };
        foreach (var k in new[]{"First","Second"})
        {
            graph.AddGlobal(new GlobalVariable { Name=k,DataType=typeof(string),Value="",Editor=new FilePathEditor() });
            var source=graph.AddNode(StandardNodes.Create()["value.string"].Create());
            source.SetPin("value",k);
            var output=graph.AddNode(new OutputNodeType().Create());
            output.SetValue("name",k);
            graph.Connect(source.Output<string>("value"),output.Input<object>("value"));
        }
        var plan=new WorkflowPlan(doc,null,graph);
        plan.Graph.Globals[0].Value=Valley;
        await plan.CreateAsync("Parameters");
        string project=Path.Combine(_dir,"params.sgproj");
        ProjectStore.Save(doc,project);
        doc=ProjectStore.Load(project);
        Assert.Empty(doc.Fields);
        Assert.Equal(Valley,doc.Runs[0].Value("First"));
        Assert.Equal("",doc.Runs[0].Value("Second"));
    }
}
