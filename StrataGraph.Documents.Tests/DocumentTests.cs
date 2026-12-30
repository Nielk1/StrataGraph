using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Documents.Tests;

public sealed class DocumentTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private string Project => Path.Combine(_root,"map.sgproj");
    public void Dispose() => Directory.Delete(_root,true);

    private static (FieldDocument,Field) Create()
    {
        var doc = new FieldDocument();
        using var edit = doc.Begin("New");
        var f = edit.Add("Work","h",new float[34,67],new Domain("Map",10,20,2,-2));
        edit.Commit();
        return (doc,f);
    }

    [Fact]
    public void StrokeAndDerivation()
    {
        var (doc,f) = Create();
        using var e = doc.Begin("Preview");
        var preview = e.Quantize(f,10,0,10);
        e.Commit();
        Assert.Equal(0d,preview[30,33]);
        using (var stroke = new BrushStroke(doc,f,BrushMode.Raise,1,16f,new Area(28,30,38,4)))
        {
            stroke.Move(0,33);
            stroke.Move(66,33);
            stroke.Commit();
        }
        Assert.Equal(16f,f[30,33]);
        Assert.Equal(0f,f[66,33]);
        Assert.Equal(20d,preview[30,33]);
        doc.Undo();
        Assert.Equal(0d,preview[30,33]);
        doc.Redo();
        ProjectStore.Save(doc,Project);
        ProjectStore.Save(doc,Project);
        var reopened = ProjectStore.Load(Project);
        Assert.Equal(20d,reopened.Find(preview.Path)[30,33]);
        Assert.Equal((30,33),f.Spec.Domain.Nearest(70,-46));
        Assert.Equal(f.Spec.Id,reopened.Fields[0].Spec.Id);
    }

    [Fact]
    public void RollbackAndReference()
    {
        var (doc,f) = Create();
        using (var e = doc.Begin("Aborted"))
        {
            var r = e.Add("Ref","h",f.Snapshot(),reference:true);
            e.Set(f,66,33,8f);
            Assert.Throws<InvalidOperationException>(() => e.Set(r,0,0,1f));
        }
        Assert.Single(doc.Fields);
        Assert.Equal(0f,f[66,33]);
        Assert.Throws<OverflowException>(() => Samples.Parse(typeof(UInt4),"16"));
        Assert.Equal(UInt4.MaxValue, Samples.ConvertNumber(typeof(UInt4), 17));
        Assert.Equal(UInt4.MinValue, Samples.ConvertNumber(typeof(UInt4), -1));
        Assert.Equal(new UInt4(7), Samples.ConvertNumber(typeof(UInt4), 6.75));
    }

    [Fact]
    public async Task WorkflowBrushAndStaleResult()
    {
        var (doc,f) = Create();
        var graph = TestWorkflows.Load("Raise");
        var whole = await FieldWorkflows.EvaluateAsync(doc,f,graph);
        var local = await FieldWorkflows.EvaluateAsync(doc,f,graph,Area.Around(1,2,3,f));
        local.Apply(dab:(1,2,1));
        Assert.Equal(5f,f[1,2]);
        Assert.Equal(0f,f[2,3]);
        Assert.Throws<InvalidOperationException>(() => whole.Apply());
        doc.Undo();
        (await FieldWorkflows.EvaluateAsync(doc,f,graph)).Apply();
        Assert.Equal(5f,f[66,33]);
        Assert.Equal(5f,f[1,2]);
    }

    [Fact]
    public async Task WorkflowExportUsesRasterizer()
    {
        var (doc,f) = Create();
        var graph = TestWorkflows.Load("RenderHeight");
        var standalone = await Engine.Evaluation.WorkflowRunner.RunAsync(graph);
        Assert.True(standalone.Success);
        Assert.Equal(128,Assert.IsType<ImageMap8>(standalone.Outputs["Height"]).W);
        var file = await FieldWorkflows.ExportAsync(doc,f,graph);
        Assert.Equal(67,System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(file.Data.AsSpan(16,4)));
        var after = await StrataGraph.Engine.Evaluation.WorkflowRunner.RunAsync(graph);
        Assert.Equal(128,Assert.IsType<ImageMap8>(after.Outputs["Height"]).W);
        Assert.Equal("png", file.Extension);
        Assert.Equal(new byte[] { 137,80,78,71 }, file.Data[..4]);
    }

    [Fact]
    public async Task InvalidSecondOutputRollsBackFirst()
    {
        var (doc,f) = Create();
        var graph = TestWorkflows.Load("Raise");
        var wrong = graph.AddNode(new Engine.Nodes.OutputNodeType().Create());
        wrong.SetValue("name","Missing");
        graph.Connect((Engine.Core.OutputPort)graph["add"].Outputs.Single(),
            (Engine.Core.InputPort)wrong.Inputs.Single(port => port.Name == "value"));
        var output = await FieldWorkflows.EvaluateAsync(doc,f,graph);
        Assert.Throws<InvalidOperationException>(() => output.Apply());
        Assert.Equal(0f,f[0,0]);
        Assert.Equal(0f,f[66,33]);
    }

    [Fact]
    public void RejectCorruptBlob()
    {
        var (doc,_) = Create();
        ProjectStore.Save(doc,Project);
        File.WriteAllBytes(Directory.GetFiles(_root,"*.bin",SearchOption.AllDirectories).Single(),[1]);
        Assert.Throws<InvalidDataException>(() => ProjectStore.Load(Project));
    }
}
