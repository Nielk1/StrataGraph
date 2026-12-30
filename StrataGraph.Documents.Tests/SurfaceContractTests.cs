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
    public async Task ArbitraryNamesAndWiredHintsSurviveSerializationWithoutChangingData()
    {
        var graph=TestWorkflows.Load("Create flat height");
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
        var doc = new FieldDocument();
        var graph = TestWorkflows.Load("Create flat height");
        graph["output"].SetValue("material", "test.stone");
        graph["output"].SetValue("binding", "source");
        await new WorkflowPlan(doc, null, graph).CreateAsync("Surface");
        var field = doc.Find("Height");
        Assert.Equal("source", field.Spec.Binding);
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
        var graph=TestWorkflows.Load("Create flat height");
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
        var graph=TestWorkflows.Load("Create flat height");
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
        var graph=TestWorkflows.Load("Create flat height");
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
        var g=TestWorkflows.Load("Create noise with live offset");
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
}
