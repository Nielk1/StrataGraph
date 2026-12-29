using System.Text.Json.Nodes;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Documents.Tests;

public sealed class SurfaceContractTests : IDisposable
{
    private readonly DirectoryInfo _folder=Directory.CreateTempSubdirectory();
    private string Project => Path.Combine(_folder.FullName,"test.sgproj");
    private static string Sample => Path.Combine(AppContext.BaseDirectory,"Valley.ter");
    private static Graph Load(string name) => WorkflowRegistryStore.Load(name,StandardNodes.Create(),
        issue=>throw new InvalidDataException(issue))!;
    public void Dispose() => _folder.Delete(true);

    private static Node Number(Graph graph,string name,string role,float value)
    {
        var node=graph.AddNode(StandardNodes.Create()["value.float32"].Create());
        node.SetValue("value",value);
        var output=graph.AddNode(new OutputNodeType().Create());
        output.SetValue("name",name);
        output.SetValue("semantic",role);
        output.SetValue("folder","Settings/Physical units");
        graph.Connect(node.Output<float>("value"),output.Input<object>("value"));
        return output;
    }

    [Fact]
    public async Task OutputsDrivePresentationEvenWhenTheFileTemplateIsOmitted()
    {
        var graph=Load("Battlezone terrain");
        graph.RemoveNode(graph["outtemplate"]);
        graph.Globals.Single(g=>g.Name=="Terrain").Value=Sample;
        var height=graph["outheight32"];
        height.SetValue("name","Bedrock");
        height.SetValue("folder","Map/Surface");
        graph["outspacing"].SetValue("name","Pitch");
        var doc=new FieldDocument();
        var run=await new WorkflowPlan(doc,null,graph).CreateAsync("Example");
        Assert.False(run.HasTemplate);
        var field=doc.Find("Example/Map/Surface/Bedrock");
        Assert.Equal("core.elevation",field.Spec.Semantic);
        Assert.Equal("battlezone.ter",field.Spec.Material);
        Assert.Equal((-192d,126d),field.Spec.Domain.World(0,0));
        Assert.Equal(2,field.Spec.Domain.VertexSpacing);
        Assert.Equal(32,doc.Find("Example/Clusters/layer0").Spec.Domain.Dx);
        Assert.Equal("Example/Flags/water",doc.Find("water").Path);
        Assert.Equal("Example/Terrain/alpha2",doc.Find("alpha2").Path);
        var export=new WorkflowPlan(doc,field,Load("Write Battlezone terrain"));
        Assert.Same(field,export.Inputs["height32"]);
        using (var e=doc.Begin("Calibrate"))
        {
            e.SetScale(doc.Find("layer0"),3,.25);
            e.Commit();
        }
        Assert.Equal("3",doc.Runs.Single().Value("Pitch"));
        Assert.Equal(48,doc.Find("layer0").Spec.Domain.Dx);
        doc.Undo();
        Assert.Equal("2",doc.Runs.Single().Value("Pitch"));
    }

    [Fact]
    public async Task ArbitraryNamesAndWiredHintsSurviveSerializationWithoutChangingData()
    {
        var graph=Load("Create flat height");
        graph.Globals.Single(g=>g.Name=="Elevation").Value=24f;
        var output=graph["output"];
        output.SetValue("name","Shelf");
        output.SetValue("topology","grid.ne-sw");
        output.SetValue("material","test.stone");
        var folder=graph.AddNode(StandardNodes.Create()["value.string"].Create());
        folder.SetValue("value","Rock/Samples");
        graph.Connect(folder.Output<string>("value"),output.Input<string>("folder"));
        Number(graph,"Pitch","surface.spacing",3);
        Number(graph,"Unit","surface.granularity",.125f);
        Number(graph,"spacing","",1000); // An unrelated scalar cannot override a declared role.
        var copy=WorkflowSerializer.Deserialize(WorkflowSerializer.Serialize(graph),StandardNodes.Create());
        var result=await WorkflowRunner.RunAsync(copy);
        Assert.True(result.Success);
        Assert.IsAssignableFrom<IPlugField2D<float>>(result.Outputs["Shelf"]);
        Assert.Equal("Rock/Samples",result.Metadata["Shelf"].Folder);
        var doc=new FieldDocument();
        await new WorkflowPlan(doc,null,copy).CreateAsync("Synthetic");
        ProjectStore.Save(doc,Project);
        doc=ProjectStore.Load(Project);
        var field=doc.Find("Synthetic/Rock/Samples/Shelf");
        Assert.Equal("Settings/Physical units",doc.Runs.Single().Scalars.Single(s=>s.Name=="Pitch").Folder);
        Assert.Equal("test.stone",field.Spec.Material);
        Assert.Equal("grid.ne-sw",field.Spec.Topology);
        Assert.Equal(24f,field[1,1]);
        Assert.Equal(3,field.Spec.Domain.Elevation(field.Number(1,1)));
        Assert.Equal((3d,3d),field.Spec.Domain.World(1,1));
        Assert.Equal("1000",doc.Runs.Single().Value("spacing"));
    }

    [Fact]
    public async Task SnapshotsAndCombinedUndoPreserveSurfaceProperties()
    {
        var doc=await TerrainWorkflows.Import(File.ReadAllBytes(Sample));
        var field=doc.Find("height32");
        var before=field.Spec;
        using (var edit=doc.Begin("change scale and topology"))
        {
            edit.SetScale(field,4,.25);
            edit.SetTopology(field,"grid.ne-sw");
            edit.Commit();
        }
        var next=field.Spec;
        doc.Undo();
        Assert.Equal(before,field.Spec);
        doc.Redo();
        Assert.Equal(next,field.Spec);
        using var copy=doc.Begin("snapshot");
        var snapshot=copy.AddSnapshot("Working","Independent",field);
        copy.Commit();
        Assert.Equal(next.Domain,snapshot.Spec.Domain);
        Assert.Equal(next.Topology,snapshot.Spec.Topology);
        Assert.Equal(next.Material,snapshot.Spec.Material);
        Assert.Null(snapshot.Spec.Binding);
        Assert.Null(snapshot.Spec.RunId);
        Assert.True(snapshot.Editable);
    }

    [Fact]
    public async Task UnannotatedWorkflowStillProducesPlainFields()
    {
        var graph=Load("Create flat height");
        graph["output"].SetValue("semantic","");
        graph["output"].SetValue("sampling","");
        Number(graph,"granularity","",8);
        var doc=new FieldDocument();
        await new WorkflowPlan(doc,null,graph).CreateAsync("Unannotated");
        var field=doc.Find("Unannotated/Height");
        Assert.Equal("core.field",field.Spec.Semantic);
        Assert.Equal(new Domain("Samples"),field.Spec.Domain);
        Assert.True(field.Editable);
    }

    [Theory]
    [InlineData("surface.spacing",0)]
    [InlineData("surface.granularity",-1)]
    [InlineData("surface.width",7.5f)]
    public async Task BadCalibrationIsAtomic(string key,float value)
    {
        var graph=Load("Create flat height");
        Number(graph,"Setting",key,value);
        var doc=new FieldDocument();
        await Assert.ThrowsAsync<InvalidDataException>(()=>new WorkflowPlan(doc,null,graph).CreateAsync("Bad"));
        Assert.Empty(doc.Fields);
        Assert.Empty(doc.Runs);
        Assert.False(doc.CanUndo);
    }

    [Fact]
    public async Task InvalidCellLayoutRollsBackRunAndEarlierFields()
    {
        var graph=Load("Create flat height");
        graph["output"].SetValue("sampling","cells");
        Number(graph,"Columns","surface.width",257);
        Number(graph,"Rows","surface.height",256);
        var doc=new FieldDocument();
        await Assert.ThrowsAsync<InvalidDataException>(()=>new WorkflowPlan(doc,null,graph).CreateAsync("Bad"));
        Assert.Empty(doc.Runs);
        Assert.False(doc.Dirty);
    }

    [Fact]
    public void GridGeometryPreservesPhysicalScaleAndActualSampleCoordinates()
    {
        var doc=new FieldDocument();
        using var edit=doc.Begin("fixture");
        var field=edit.Add("Grid","H",new short[,]{{10,20,30,40},{30,40,50,60}},new Domain("Vertices",-8,10,8,-8,.1));
        edit.Commit();
        var registry=new SurfaceGeometries();
        var request=new SurfaceRequest(doc,field,3);
        var a=registry.Resolve("grid.nw-se").Build(request);
        Assert.Equal(new SurfaceVertex(-8,1,10,0,0),a.Vertices[0]);
        Assert.Equal(new SurfaceVertex(8,3,10,2d/3,0),a.Vertices[1]);
        Assert.Equal(new SurfaceVertex(16,6,2,1,1),a.Vertices[^1]);
        Assert.Equal(new[]{0,3,4,0,4,1},a.Indices[..6]);
        var b=registry.Resolve("grid.ne-sw").Build(request);
        Assert.Equal(new[]{0,3,1,1,3,4},b.Indices[..6]);
        var full=registry.Resolve("grid.checkerboard").Build(new SurfaceRequest(doc,field));
        Assert.Equal(new[]{0,4,5,0,5,1,1,5,2,2,5,6},full.Indices[..12]);
        Assert.Equal(a.Vertices,b.Vertices);
    }

    [Fact]
    public async Task DataDrivenSplitsRespondToMaskEditsAndCustomProvidersRemainOptional()
    {
        var g=Load("Create noise with live offset");
        g["result"].SetValue("semantic","surface.diagonal");
        g["output"].SetValue("topology","grid.mask");
        var doc=new FieldDocument();
        await new WorkflowPlan(doc,null,g).CreateAsync("Grid");
        var f=doc.Find("Height");
        var geometry=new SurfaceGeometries();
        int[] First() => geometry.Resolve(f.Spec.Topology).Build(new(doc,f,2)).Indices;
        using (var e=doc.Begin("reset")) { e.Set(f,0,0,-.25f); e.Commit(); }
        Assert.Equal(new[]{0,2,3,0,3,1},First());
        using (var e=doc.Begin("paint")) { e.Set(f,0,0,1f); e.Commit(); }
        Assert.Equal(new[]{0,2,1,1,2,3},First());
        using (var e=doc.Begin("select provider")) { e.SetTopology(f,"test.custom"); e.Commit(); }
        doc.Undo();
        Assert.Equal("grid.mask",f.Spec.Topology);
        doc.Redo();
        ProjectStore.Save(doc,Project);
        f=ProjectStore.Load(Project).Find("Height");
        Assert.Equal("test.custom",f.Spec.Topology);
        Assert.Equal(SurfaceGeometries.Default,geometry.Resolve(f.Spec.Topology).Id);
        geometry.Register(new GridGeometry("test.custom",(_,x,y)=>x==y));
        Assert.Equal("test.custom",geometry.Resolve(f.Spec.Topology).Id);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task OlderRunsKeepTheirAlignmentAndOpaqueTemplate(int version)
    {
        var bytes=File.ReadAllBytes(Sample);
        var doc=await TerrainWorkflows.Import(bytes);
        ProjectStore.Save(doc,Project);
        var manifest=JsonNode.Parse(File.ReadAllText(Project))!.AsObject();
        manifest["Version"]=version;
        manifest["Terrain"]=true;
        var folder=Path.Combine(Project+".data",Guid.Parse(manifest["Generation"]!.ToString()).ToString("N"));
        var file=Directory.GetFiles(folder,"*.source").Single();
        File.Move(file,Path.ChangeExtension(file,"ter"));
        var job=manifest["Runs"]![0]!.AsObject();
        job["Terrain"]=true;
        job.Remove("HasTemplate");
        foreach (var s in job["Scalars"]!.AsArray())
        {
            foreach (var k in new[]{"Semantic","Folder","Binding"}) s!.AsObject().Remove(k);
        }
        foreach (var n in manifest["Fields"]!.AsArray())
        {
            var f=n!.AsObject();
            f["TerSlot"]=f["Binding"]?.DeepClone();
            foreach (var k in new[]{"Binding","Material","Topology"}) f.Remove(k);
            var d=f["Domain"]!.AsObject();
            d.Remove("ColumnStride");
            if (d["Name"]!.ToString()=="Cells") d["Name"]="Clusters";
        }
        File.WriteAllText(Project,manifest.ToJsonString());
        doc=ProjectStore.Load(Project);
        Assert.Equal("Values",doc.Runs.Single().Scalars.First().Folder);
        Assert.Equal("battlezone.ter",doc.Find("height32").Spec.Material);
        Assert.Equal(2,doc.Find("layer0").Spec.Domain.VertexSpacing);
        ProjectStore.Save(doc,Project);
        Assert.Equal(bytes,await TerrainWorkflows.Export(ProjectStore.Load(Project)));
    }
}
