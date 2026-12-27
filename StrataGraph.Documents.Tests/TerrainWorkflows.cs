using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;

namespace StrataGraph.Documents.Tests;

// Exercise the same deployed workflow as the editor, including its declared tree and template.
internal static class TerrainWorkflows
{
    public static async Task<FieldDocument> Import(byte[] bytes)
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path,bytes);
            var doc = new FieldDocument();
            var graph = WorkflowRegistryStore.Load("Battlezone terrain",StandardNodes.Create())!;
            var plan = new WorkflowPlan(doc,null,graph);
            plan.Graph.Globals.Single(g=>g.Name=="Terrain").Value=path;
            await plan.CreateAsync("Map");
            return doc;
        }
        finally { File.Delete(path); }
    }

    public static async Task<byte[]> Export(FieldDocument doc)
    {
        var graph = WorkflowRegistryStore.Load("Write Battlezone terrain",StandardNodes.Create())!;
        var plan = new WorkflowPlan(doc,null,graph,doc.Runs.Single(r=>r.HasTemplate));
        return (await plan.ExportAsync()).Data;
    }
}
