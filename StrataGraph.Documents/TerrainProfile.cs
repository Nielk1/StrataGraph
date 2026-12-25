using Bz2TerFile;
using StrataGraph.Engine.Nodes.Battlezone;
using StrataGraph.Engine.Types;
using StrataGraph.Engine.Workflow;
using StrataGraph.Engine.Nodes;

namespace StrataGraph.Documents;

/// <summary>TER resource conventions shared by headless callers and the workflow host.</summary>
public static class TerrainProfile
{
    public static FieldDocument Import(byte[] bytes)
    {
        var ter = TerFileBase.Read(bytes);
        var outputs = new Dictionary<string,object?>(TerImportNode.BuildOutputs(ter))
        {
            ["version"]=(int)ter.Version, ["width"]=ter.Width, ["height"]=ter.Height,
            ["template"]=new TerContent((byte[])bytes.Clone(),(int)ter.Version),
            ["spacing"]=ter.Version < 4 ? 8f : 2f, ["granularity"]=ter.Version < 4 ? 0.1f : 1f
        };
        var doc = new FieldDocument();
        WorkflowPlan.Insert(doc, "Terrain", outputs, null, false, null, doc.Revision);
        return doc;
    }

    public static byte[] Export(FieldDocument doc)
    {
        var source = doc.Runs.Single(job => job.Terrain);
        var graph = WorkflowRegistryStore.Load("Write Battlezone terrain",StandardNodes.Create())
            ?? throw new InvalidOperationException("The Battlezone exporter is missing from Workflows.");
        var plan = new WorkflowPlan(doc,doc.Fields.First(f => f.Spec.RunId == source.Id),graph,source);
        return plan.ExportAsync().GetAwaiter().GetResult().Data;
    }

    internal static (Domain Domain,string Group,string Semantic) Describe(TerFileBase ter,string key,
        Array data,double spacing,double granularity)
    {
        var size = ter.CLUSTER_SIZE;
        bool cluster = data.GetLength(1) == ter.Width/size && data.GetLength(0) == ter.Height/size;
        if (!cluster && (data.GetLength(1) != ter.Width || data.GetLength(0) != ter.Height))
            throw new InvalidDataException($"Unexpected layout for terrain output {key}.");
        double offset = cluster ? (size-1)*.5 : 0;
        double stride = spacing*(cluster ? size : 1);
        var domain = new Domain(cluster ? "Clusters" : "Vertices", (ter.GridMinX+offset)*spacing,
            (ter.GridMaxZ-1-offset)*spacing,stride,-stride,granularity);
        string group = cluster ? "Clusters" : data is bool[,] ? "Flags" : "Terrain";
        string semantic = key.StartsWith("height") ? "core.elevation" : key == "color" ? "core.color" :
            key.StartsWith("alpha") ? "core.opacity" : key.StartsWith("layer") ? "core.material-index" : "battlezone."+key;
        return (domain,group,semantic);
    }
}
