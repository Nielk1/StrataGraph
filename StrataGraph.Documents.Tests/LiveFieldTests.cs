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
    private static void Paint(FieldDocument doc, Field f, object value)
    {
        using var e = doc.Begin("paint");
        e.Set(f,0,0,value);
        e.Commit();
    }

    [Fact]
    public async Task ReverseNodeOrderAndMultiStageRecipeFollowInputAndUndo()
    {
        var g=TestWorkflows.Load("Create noise with live offset");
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
    public async Task MultipleSourceFieldsInvalidateAndDeleteOnlyTheirConsumers()
    {
        var g=TestWorkflows.Load("Create flat height");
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
        await new WorkflowPlan(doc,null,TestWorkflows.Load("Create noise with live offset")).CreateAsync("Test");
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
        await new WorkflowPlan(doc,null,TestWorkflows.Load("Create noise with live offset")).CreateAsync("Compare",true);
        var copy=doc.Find("Result");
        Assert.False(copy.Editable);
        Assert.Empty(copy.Sources);
        Assert.Empty(copy.Parameters);
        doc.Delete([doc.Find("Height")]);
        Assert.Same(copy,Assert.Single(doc.Fields));
    }
}
