using Bz2TerFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Documents.Tests;

public sealed class LiveFieldTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();
    private string Project => Path.Combine(_folder.FullName,"work.sgproj");
    public void Dispose() => _folder.Delete(true);
    private static Graph Load(string name) => WorkflowRegistryStore.Load(name,StandardNodes.Create(),
        issue=>throw new InvalidDataException(issue))!;
    private static void Paint(FieldDocument doc, Field f, object value)
    {
        using var e = doc.Begin("paint");
        e.Set(f,0,0,value);
        e.Commit();
    }

    [Theory]
    [InlineData(3)]
    [InlineData(6)]
    public async Task ImportedLiveGridSurvivesMissingOriginalAndReactsToSettings(int version)
    {
        var path = Path.Combine(_folder.FullName,"source.ter");
        TerFileBase t = version==3 ? new BZ2TerFile(3,0,0,16,16) : new BZCCTerFile(6,0,0,16,16);
        for(int y=0;y<16;y++) for(int x=0;x<16;x++) t.ColorMap[y,x]=new Color24(0,1,2);
        t.Write(path);
        var doc = new FieldDocument();
        var plan = new WorkflowPlan(doc,null,Load("Battlezone terrain with preview"));
        plan.Graph.Globals.Single(g=>g.Name=="Terrain").Value=path;
        await plan.CreateAsync("Original");
        File.Delete(path);
        var q=doc.Find("Quantized");
        var source=doc.Find(version==3 ? "height16" : "height32");
        Assert.Same(source,Assert.Single(q.Sources));
        Assert.False(q.Editable);
        Assert.DoesNotContain(q.Parameters,p=>p.Name=="Terrain");
        Paint(doc,source,version==3 ? (object)(short)17 : 17f);
        Assert.Equal(20d,q[0,0]);
        doc.UpdateParameters(q,new Dictionary<string,string>{{"Step","4"}});
        Assert.Equal(16d,q[0,0]);
        doc.Undo();
        Assert.Equal(20d,q[0,0]);
        doc.Redo();
        ProjectStore.Save(doc,Project);
        doc=ProjectStore.Load(Project);
        q=doc.Find("Quantized");
        Assert.Equal(16d,q[0,0]);
        Paint(doc,q.Root,version==3 ? (object)(short)7 : 7f);
        Assert.Equal(8d,q[0,0]);
        Assert.Equal(version==3 ? .1 : 1,q.Spec.Domain.Granularity);
        Assert.Equal((uint)version,TerFileBase.Read(await TerrainWorkflows.Export(doc)).Version);
    }

    [Fact]
    public async Task ReverseNodeOrderAndMultiStageRecipeFollowInputAndUndo()
    {
        var g=Load("Create noise with live offset");
        var q=g.AddNode(new QuantizeNodeType().Create());
        var output=g.AddNode(new OutputNodeType().Create());
        output.SetValue("name","Final");
        g.Connect(g["result"].Output<object>("value"),q.Input<object>("source"));
        g.Connect(q.Output<object>("result"),output.Input<object>("value"));
        g.Nodes.Reverse();
        var doc=new FieldDocument();
        await new WorkflowPlan(doc,null,g).CreateAsync("Run");
        var original=doc.Find("Height");
        var adjusted=doc.Find("Result");
        var final=doc.Find("Final");
        Paint(doc,original,13f);
        Assert.Equal(13.25f,adjusted[0,0]);
        Assert.Equal(10d,final[0,0]);
        doc.UpdateParameters(adjusted,new Dictionary<string,string>{{"Amount","4"}});
        Assert.Equal(17f,adjusted[0,0]);
        Assert.Equal(20d,final[0,0]);
        doc.Undo();
        Assert.Equal(10d,final[0,0]);
        doc.Redo();
        ProjectStore.Save(doc,Project);
        var loaded=ProjectStore.Load(Project);
        Paint(loaded,loaded.Find("Height"),21f);
        Assert.Equal(25f,loaded.Find("Result")[0,0]);
        Assert.Equal(30d,loaded.Find("Final")[0,0]);
    }

    [Fact]
    public void ChangesInvalidateDescendantsAndKeepEditableCopiesFixed()
    {
        var doc=FieldDocument.NewHeight(10,10);
        var h=doc.Fields[0];
        Paint(doc,h,16f);
        Field q,child,copy;
        using (var edit=doc.Begin("build"))
        {
            q=edit.Quantize(h,10,0,10);
            child=edit.Quantize(q,50,0,1);
            copy=edit.Add("Working","fixed",q.Snapshot());
            edit.Commit();
        }
        Assert.Equal(20d,child[0,0]);
        doc.UpdateParameters(q,new Dictionary<string,string>{{"Levels","3"},{"Step","4"},{"Minimum","1"}});
        Assert.Equal(9d,child[0,0]);
        Assert.Empty(copy.Parameters);
        Assert.Equal(20d,copy[0,0]);
        Assert.Throws<ArgumentException>(()=>doc.UpdateParameters(q,new Dictionary<string,string>{{"Step","0"}}));
        Assert.Equal(9d,child[0,0]);
        doc.Undo();
        Assert.Equal(20d,child[0,0]);
        doc.Redo();
        Assert.Equal(9d,child[0,0]);
        Assert.Equal(new[]{q,child},doc.IncludingDependents([q]));
        doc.Delete([q]);
        Assert.Equal(new[]{h,copy},doc.Fields);
        doc.Undo();
        Assert.Equal(new[]{h,q,child,copy},doc.Fields);
        Assert.Equal(9d,child[0,0]);
        doc.Redo();
        Assert.Equal(new[]{h,copy},doc.Fields);
    }

    [Fact]
    public async Task DeleteAcrossRunsAndSaveEmptyProject()
    {
        var doc=await TerrainWorkflows.Import(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"Valley.ter")));
        var run=Assert.Single(doc.Runs);
        var source=doc.Find("height32");
        await new WorkflowPlan(doc,source,Load("Quantized preview")).CreateAsync("Levels");
        var preview=doc.Find("Quantized");
        doc.Delete([],run.Id,["width"]);
        Assert.Null(doc.Runs.First().Value("width"));
        doc.Undo();
        Assert.Equal("192",doc.Runs.First().Value("width"));
        doc.Delete([source]);
        Assert.DoesNotContain(preview,doc.Fields);
        Assert.Single(doc.Runs);
        Assert.True(doc.Find("layer0").Editable);
        doc.Undo();
        Assert.Contains(preview,doc.Fields);
        doc.Delete([],run.Id,wholeRun:true);
        Assert.Empty(doc.Runs);
        Assert.Empty(doc.Fields);
        ProjectStore.Save(doc,Project);
        Assert.Empty(ProjectStore.Load(Project).Fields);
        doc.Undo();
        Assert.True(doc.HasTemplates);
        Assert.Contains(preview,doc.Fields);
    }

    [Fact]
    public async Task MultipleSourceFieldsInvalidateAndDeleteOnlyTheirConsumers()
    {
        var g=Load("Create flat height");
        foreach (var setting in g.Globals.Where(p=>p.Name!="Elevation")) setting.Value=8;
        var registry=StandardNodes.Create();
        var second = g.AddNode(registry["field.flat"].Create());
        second.SetValue("width",8);
        second.SetValue("height",8);
        second.SetValue("value",3f);
        var other=g.AddNode(new OutputNodeType().Create());
        other.SetValue("name","Other");
        g.Connect(second.Output<StrataGraph.Engine.Types.IPlugField2D<float>>("field"),other.Input<object>("value"));
        var add=g.AddNode(registry["math.add.float32"].Create());
        var sum=g.AddNode(new OutputNodeType().Create());
        sum.SetValue("name","Sum");
        g.Connect(g["output"].Output<object>("value"),add.Input<object>("a"));
        g.Connect(other.Output<object>("value"),add.Input<object>("b"));
        g.Connect(add.Outputs.OfType<OutputPort>().Single(),sum.Input<object>("value"));
        var doc=new FieldDocument();
        await new WorkflowPlan(doc,null,g).CreateAsync("Two inputs");
        var a=doc.Find("Height");
        var b=doc.Find("Other");
        var total=doc.Find("Sum");
        Assert.Equal(3f,total[0,0]);
        Paint(doc,a,8f);
        Assert.Equal(11f,total[0,0]);
        Paint(doc,b,-1f);
        Assert.Equal(7f,total[0,0]);
        doc.Delete([b]);
        Assert.Same(a,Assert.Single(doc.Fields));
        doc.Undo();
        Assert.Equal(7f,total[0,0]);
        doc.Undo();
        Assert.Equal(11f,total[0,0]);
        ProjectStore.Save(doc,Project);
        var loaded=ProjectStore.Load(Project);
        Assert.Equal(11f,loaded.Find("Sum")[0,0]);
    }

    [Fact]
    public async Task LiveRecipesRejectExternalNodesInEditedManifests()
    {
        var doc=new FieldDocument();
        await new WorkflowPlan(doc,null,Load("Create noise with live offset")).CreateAsync("Test");
        ProjectStore.Save(doc,Project);
        var json=File.ReadAllText(Project);
        Assert.Contains("math.add.float32",json);
        File.WriteAllText(Project,json.Replace("math.add.float32","file.save"));
        Assert.Throws<InvalidDataException>(()=>ProjectStore.Load(Project));
    }

    [Fact]
    public async Task FixedReferenceHasNoRuntimeParametersOrDependencies()
    {
        var doc=new FieldDocument();
        await new WorkflowPlan(doc,null,Load("Create noise with live offset")).CreateAsync("Compare",true);
        var copy=doc.Find("Result");
        Assert.False(copy.Editable);
        Assert.Empty(copy.Sources);
        Assert.Empty(copy.Parameters);
        doc.Delete([doc.Find("Height")]);
        Assert.Same(copy,Assert.Single(doc.Fields));
    }
}
