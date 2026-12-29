using Bz2TerFile;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Documents.Tests;

public sealed class DocumentTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private string Project => Path.Combine(_root,"map.sgproj");
    public void Dispose() => Directory.Delete(_root,true);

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
        TerFileBase ter = version < 4 ? new BZ2TerFile((uint)version,-4,-4,4,4) :
            new BZCCTerFile((uint)version,-16,-16,16,16);
        for (int y = 0; y < ter.Height; y++)
            for (int x = 0; x < ter.Width; x++) ter.ColorMap[y,x] = new Color24((byte)y,(byte)x,253);
        ter.Info[1,0] = 0xDA520FA1;
        ter.Alpha[1][ter.Height-1,0] = 244;
        ter.LayerConfig[1][1,0] = 0x37;
        ter.Cell[ter.Height-1,0] = (CellType)0x80;
        var bytes = ter.WriteToBytes();
        if (version < 3)
        {
            int start = version == 0 ? 0 : 16;
            bytes[start+150] = 0xCC;
            bytes[start+250] |= 0xE0;
            if (version == 2) bytes[start+279] = 0xAE;
        }
        var doc = await TerrainWorkflows.Import(bytes);
        ProjectStore.Save(doc, Project);
        doc = ProjectStore.Load(Project);
        Assert.Equal(bytes, await TerrainWorkflows.Export(doc));
        Assert.Equal((byte)244,doc.Find("alpha2")[0,0]);
        Assert.Equal(new UInt4(10),doc.Find("layer1")[0,0]);
        using (var edit = doc.Begin("Multi"))
        {
            edit.Set(doc.Find("layer1"),0,0,new UInt4(3));
            edit.Set(doc.Find("alpha2"),0,0,(byte)58);
            if (version > 0) edit.Set(doc.Find("water"),0,0,true);
            if (version == 6) edit.Set(doc.Find("uvMode1"),0,0,UVMode.Triplanar);
            if (version >= 4) edit.Set(doc.Find("height32"),0,0,4.5f);
            else edit.Set(doc.Find("height16"),0,0,(short)-141);
            edit.Commit();
        }
        var exported = await TerrainWorkflows.Export(doc);
        var after = TerFileBase.Read(exported);
        if (version < 3)
        {
            int start = version == 0 ? 0 : 16;
            Assert.Equal(0xCC,exported[start+150]);
            Assert.Equal(0xE0,exported[start+250]&0xF0);
            if (version == 2) Assert.Equal(0xAE,exported[start+279]);
        }
        Assert.Equal(version < 3 ? 0xF31u : 0xDA520F31u, after.Info[1,0]);
        if (version > 0)
        {
            Assert.Equal(ter.GridMinX,after.GridMinX);
            Assert.Equal((CellType)0x82,after.Cell[ter.Height-1,0]);
        }
        if (version == 6) Assert.Equal(0xB7,after.LayerConfig[1][1,0]);
        Assert.Equal(58,after.Alpha[1][ter.Height-1,0]);
        if (version >= 4) Assert.Equal(4.5f,((BZCCTerFile)after).HeightMap[ter.Height-1,0]);
        else Assert.Equal(-141,((BZ2TerFile)after).HeightMap[ter.Height-1,0]);
        doc.Undo();
        Assert.False(doc.Dirty);
        Assert.Equal(bytes,await TerrainWorkflows.Export(doc));
        doc.Redo();
        Assert.Equal(exported,await TerrainWorkflows.Export(doc));
    }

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
        var graph = FieldWorkflows.Load(Path.Combine(AppContext.BaseDirectory,"Raise.sgwf"));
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
        var graph = FieldWorkflows.Load(Path.Combine(AppContext.BaseDirectory,"RenderHeight.sgwf"));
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
        var graph = FieldWorkflows.Load(Path.Combine(AppContext.BaseDirectory,"Raise.sgwf"));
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

    [Fact]
    public async Task ValleySampleFromImportThroughWorkflowAndProject()
    {
        var path = Path.Combine(AppContext.BaseDirectory,"Valley.ter");
        var doc = await TerrainWorkflows.Import(File.ReadAllBytes(path));
        var field = doc.Find("height32");
        float before = (float)field[145,32];
        var graph = FieldWorkflows.Load(Path.Combine(AppContext.BaseDirectory,"Raise.sgwf"));
        var run = await FieldWorkflows.EvaluateAsync(doc,field,graph);
        run.Apply(selection:new Area(145,32,1,1));
        ProjectStore.Save(doc,Project);
        var restored = ProjectStore.Load(Project);
        var edited = await TerrainWorkflows.Import(await TerrainWorkflows.Export(restored));
        Assert.Equal(before+5f,edited.Find("height32")[145,32]);
        Assert.Equal(field[145,33],edited.Find("height32")[145,33]);
        Assert.Equal(doc.Find("symmetry0")[6,3],edited.Find("symmetry0")[6,3]);
    }
}
