using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Documents.Tests.Battlezone;

internal static class TerrainWorkflows
{
    private static Graph Load(string name) => WorkflowRegistryStore.Load(name, StandardNodes.Create(),
        issue => throw new InvalidDataException(issue)) ?? throw new FileNotFoundException(name);

    public static Graph Exporter() => Load("Write Battlezone terrain");

    public static Graph Importer(bool preview = false)
    {
        var graph = Load("Battlezone terrain");
        if (!preview) return graph;

        // Extend the same calibrated graph for both integer and floating-point inputs.
        var pick = graph.AddNode(StandardNodes.Create()["null.coalesce"].Create());
        var quantize = graph.AddNode(new QuantizeNodeType().Create());
        var output = graph.AddNode(new OutputNodeType().Create());
        output.SetValue("name", "Quantized");
        output.SetValue("semantic", "core.elevation");
        foreach (var (slot, name) in new[] { ("levels", "Levels"), ("minimum", "Minimum"), ("step", "Step") })
        {
            graph.AddGlobal(new GlobalVariable { Name = name, Value = quantize.GetValue(slot) });
            quantize.SetPin(slot, name);
        }
        graph.Connect(graph["outheight16"].Output<object>("value"), pick.Input<object>("value"));
        graph.Connect(graph["outheight32"].Output<object>("value"), pick.Input<object>("fallback"));
        graph.Connect(pick.Output<object>("value"), quantize.Input<object>("source"));
        graph.Connect(quantize.Output<object>("result"), output.Input<object>("value"));
        return graph;
    }

    public static async Task<DocumentRun> Import(FieldDocument doc, string path)
    {
        var plan = new WorkflowPlan(doc, null, Importer());
        var terrain = plan.Graph.Globals.Single(g => g.Name == "TER");
        Assert.Contains("*.ter", Assert.IsType<FilePathEditor>(terrain.EffectiveEditor).DialogFilter);
        terrain.Value = path;
        return await plan.CreateAsync("Map");
    }

    public static async Task<FieldDocument> Import(byte[] bytes)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "source.ter");
            await File.WriteAllBytesAsync(path, bytes);
            var doc = new FieldDocument();
            await Import(doc, path);
            return doc;
        }
        finally { folder.Delete(true); }
    }

    public static async Task<byte[]> Export(FieldDocument doc)
    {
        var plan = new WorkflowPlan(doc, null, Exporter(), doc.Runs.Single(r => r.HasTemplate));
        return (await plan.ExportAsync()).Data;
    }
}
