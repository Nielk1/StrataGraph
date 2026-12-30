using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Documents.Tests;

[Collection("Workflow registry")]
public sealed class WorkflowPlanTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_dir,true);

    [Theory]
    [InlineData("flow.inrange", true)]
    [InlineData("bool.not", false)]
    public void FieldChoiceChecksWildcardElement(string id, bool expected)
    {
        var doc = FieldDocument.NewHeight(4, 4);
        var graph = new Graph();
        var source = graph.AddNode(new DocumentFieldNodeType().Create());
        var operation = graph.AddNode(StandardNodes.Create()[id].Create());
        graph.Connect(source.Output<object>("value"), (InputPort)operation.GetPort("value"));
        var plan = new WorkflowPlan(doc, doc.Fields[0], graph);
        Assert.Equal(expected, plan.Accepts("@active", doc.Fields[0]));
    }

    [Fact]
    public void RegistryAndCategoryRoundTrip()
    {
        var registry = StandardNodes.Create();
        WorkflowRegistryStore.UseRegistryDirectoryForTests(_dir);
        try
        {
            foreach (var kind in Enum.GetValues<WorkflowCategory>())
            {
                var graph = TestWorkflows.Load("Raise");
                Assert.Equal(WorkflowCategory.General, graph.Category); // Legacy file without a category.
                graph.Category = kind;
                WorkflowRegistryStore.Save(kind.ToString(), graph);
            }
            foreach (var kind in Enum.GetValues<WorkflowCategory>())
            {
                var file = Assert.Single(WorkflowRegistryStore.List(kind));
                Assert.Equal(kind.ToString(), file.Key);
                var graph = WorkflowRegistryStore.Load(file.Key, registry, issue => throw new InvalidDataException(issue))!;
                Assert.Equal(kind, graph.Clone().Category);
                var copy = WorkflowSerializer.Deserialize(WorkflowSerializer.Serialize(graph), registry);
                Assert.Equal(graph.Nodes.Select(n => (n.Id, n.Type.Id)), copy.Nodes.Select(n => (n.Id, n.Type.Id)));
                Assert.Equal(graph.Connections.Select(c => (c.Source.FullName, c.Target.FullName)),
                    copy.Connections.Select(c => (c.Source.FullName, c.Target.FullName)));
            }
        }
        finally { WorkflowRegistryStore.UseRegistryDirectoryForTests(null); }
    }

    [Fact]
    public async Task ImportInstructionsStayOnTheFormAndOnlyRelevantInputsReachTheRecipe()
    {
        var doc = new FieldDocument();
        var graph = TestWorkflows.Load("Create noise with live offset");
        graph.Instructions = "Select grid dimensions.";
        graph.Globals.Single(g => g.Name == "Amount").Description = "Offset in sample units.";
        var plan = new WorkflowPlan(doc, null, graph);
        Assert.Equal(graph.Instructions, plan.Graph.Instructions);
        await plan.CreateAsync("Run");

        var recipe = doc.Find("Result").Spec.Recipe!;
        var fragment = WorkflowSerializer.Deserialize(recipe.Workflow, StandardNodes.Create());
        Assert.Null(fragment.Instructions);
        var input = Assert.Single(fragment.Globals);
        Assert.Equal("Amount", input.Name);
        Assert.Equal("Offset in sample units.", input.Description);
    }

    [Fact]
    public async Task LiveQuantizationDuplicateReplaceAndUndo()
    {
        var doc=FieldDocument.NewHeight(16,12);
        var h=doc.Fields[0];
        using (var e=doc.Begin("paint")) { e.Set(h,1,1,16f); e.Commit(); }
        var plan=new WorkflowPlan(doc,h,TestWorkflows.Load("Quantized preview"));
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
        var derive=new WorkflowPlan(doc,h,TestWorkflows.Load("Raise copy"));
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
            var source=graph.AddNode(StandardNodes.Create()["value.string.file"].Create());
            source.SetPin("value",k);
            var output=graph.AddNode(new OutputNodeType().Create());
            output.SetValue("name",k);
            graph.Connect(source.Output<string>("value"),output.Input<object>("value"));
        }
        var plan=new WorkflowPlan(doc,null,graph);
        var input = Path.Combine(_dir, "input.txt");
        File.WriteAllText(input, "test");
        Assert.All(plan.Graph.Globals, g => Assert.IsType<FilePathEditor>(g.EffectiveEditor));
        plan.Graph.Globals[0].Value=input;
        await plan.CreateAsync("Parameters");
        string project=Path.Combine(_dir,"params.sgproj");
        ProjectStore.Save(doc,project);
        doc=ProjectStore.Load(project);
        Assert.Empty(doc.Fields);
        Assert.Equal(input,doc.Runs[0].Value("First"));
        Assert.Equal("",doc.Runs[0].Value("Second"));
    }
}
