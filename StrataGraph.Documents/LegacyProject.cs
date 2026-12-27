using System.Text.Json.Nodes;
using Bz2TerFile;

namespace StrataGraph.Documents;

/// <summary>Compatibility boundary for the format-specific project schema used before v4.</summary>
internal static class LegacyProject
{
    internal static void UpgradeNames(JsonObject manifest)
    {
        if (manifest["Runs"] is JsonArray runs)
            foreach (var job in runs)
            {
                job!["HasTemplate"] = job["Terrain"]?.GetValue<bool>() ?? false;
                if (job["Terrain"]?.GetValue<bool>() != true || job["Scalars"] is not JsonArray scalars) continue;
                foreach (var s in scalars)
                    s!["Semantic"] = s["Name"]?.GetValue<string>() switch
                    {
                        "spacing" => SurfaceCalibration.SpacingRole,
                        "granularity" => SurfaceCalibration.GranularityRole,
                        _ => ""
                    };
            }
        if (manifest["Fields"] is JsonArray fields)
            foreach (var field in fields)
                if (field!["TerSlot"] is JsonValue slot)
                    field["Binding"] = slot.GetValue<string>();
    }

    internal static DocumentRun ReadV1(string directory)
    {
        var bytes = File.ReadAllBytes(Path.Combine(directory,"source.ter"));
        var map = TerFileBase.Read(bytes);
        return new DocumentRun(Guid.NewGuid(),"Original TER",
            [Scalar.From("version",(int)map.Version),Scalar.From("width",map.Width),Scalar.From("height",map.Height)],true)
            { Template=bytes };
    }

    internal static Descriptor UpgradeField(Descriptor field, DocumentRun? run, bool firstVersion)
    {
        if (run is not { HasTemplate:true } || field.Binding==null) return field;
        var old = int.TryParse(run.Value("version"),out int v) && v < 4;
        var d = field.Domain;
        if (firstVersion)
        {
            double scale = old ? 8 : 2;
            d = d with { X=d.X*scale,Z=d.Z*scale,Dx=d.Dx*scale,Dz=d.Dz*scale,Granularity=old ? .1 : 1 };
        }
        if (d.Name=="Clusters") d=d with { Name="Cells",ColumnStride=old ? 4 : 16 };
        return field with { RunId=run.Id, Domain=d, Material="battlezone.ter" };
    }
}
