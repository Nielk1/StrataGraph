using System.Globalization;
using StrataGraph.Engine.Core;

namespace StrataGraph.Documents;

/// <summary>One coordinate frame per import run. All lengths are meters except origins in grid indices.</summary>
public sealed record SurfaceCalibration(double Spacing, double Granularity, double FirstX, double FirstZ,
    int RowDirection, int? Columns, int? Rows)
{
    public const string SpacingRole = "surface.spacing";
    public const string GranularityRole = "surface.granularity";

    public static SurfaceCalibration Read(IEnumerable<Scalar> values)
    {
        var roles = new Dictionary<string,double>();
        foreach (var value in values)
        {
            if (value.Semantic is not (SpacingRole or GranularityRole or "surface.width" or "surface.height"
                or "surface.minX" or "surface.maxZ" or "surface.firstZ" or "surface.rowDirection")) continue;
            if (!double.TryParse(value.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                || !double.IsFinite(number) || !roles.TryAdd(value.Semantic,number))
                throw new InvalidDataException($"Expected one finite value for {value.Semantic}.");
        }
        int? Extent(string role)
        {
            if (!roles.TryGetValue(role,out double n)) return null;
            if (n < 1 || n > int.MaxValue || n != Math.Truncate(n))
                throw new InvalidDataException($"{role} must be a positive integer.");
            return (int)n;
        }
        var pitch = roles.GetValueOrDefault(SpacingRole,1);
        var unit = roles.GetValueOrDefault(GranularityRole,1);
        if (pitch<=0 || unit<=0) throw new InvalidDataException("Spacing and height units must be positive.");
        var descending = roles.TryGetValue("surface.maxZ",out double exclusive);
        var direction = roles.GetValueOrDefault("surface.rowDirection",descending ? -1 : 1);
        if (direction is not (-1 or 1) || descending && (direction!= -1 || roles.ContainsKey("surface.firstZ")))
            throw new InvalidDataException("Use an exclusive maxZ or a firstZ with row direction +1 or -1.");
        return new(pitch,unit,roles.GetValueOrDefault("surface.minX"),
            descending ? exclusive-1 : roles.GetValueOrDefault("surface.firstZ"),(int)direction,
            Extent("surface.width"),Extent("surface.height"));
    }

    public Domain Project(OutputMetadata output,int width,int height)
    {
        var sampling = output.Sampling;
        if (sampling is not ("" or "vertices" or "cells"))
            throw new InvalidDataException($"Unknown sampling '{sampling}'.");
        if (sampling=="vertices" && (Columns is int w && w!=width || Rows is int h && h!=height))
            throw new InvalidDataException($"Vertex grid {width} × {height} disagrees with the declared dimensions.");
        bool cells = sampling=="cells";
        if (cells && (Columns == null || Rows == null || Columns % width!=0 || Rows % height!=0))
            throw new InvalidDataException("Centered cells must divide surface.width and surface.height into whole blocks.");
        int sx = cells ? Columns!.Value/width : 1, sz = cells ? Rows!.Value/height : 1;
        return new(cells ? "Cells" : sampling=="vertices" ? "Vertices" : "Samples",
            (FirstX+(sx-1)*.5)*Spacing, (FirstZ+RowDirection*(sz-1)*.5)*Spacing,
            sx*Spacing, RowDirection*sz*Spacing, Granularity, sx);
    }
}
