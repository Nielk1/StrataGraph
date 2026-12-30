using Bz2TerFile;
using Bz2ZoneFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes.Battlezone;

[NodeExport]
public sealed class ZoneHeuristicNodeType() : NodeType("battlezone.zone.heuristic")
{
    public override string Group => "Battlezone";
    public override string Name => "BZ1 Zone Layout";
    public override string Description => "Use TRN bounds or rank zone grids by shared HGT, LGT and MAT seam continuity.";
    public override IReadOnlyList<PortSpec> Inputs { get; } =
    [
        new("hgt", typeof(IPlugField3D<ushort>), "Optional raw HGT stack."),
        new("lgt", typeof(IPlugField3D<byte>), "Optional lighting stack."),
        new("mat", typeof(IPlugField3D<MatCell>), "Optional material stack."),
        new("width", typeof(int), 0, new NumberEditor(), "TRN Size/Width in meters. Zero means unknown."),
        new("depth", typeof(int), 0, new NumberEditor(), "TRN Size/Depth in meters. Zero means unknown."),
        new("minX", typeof(int), 0, new NumberEditor(), "TRN Size/MinX in meters."),
        new("minZ", typeof(int), 0, new NumberEditor(), "TRN Size/MinZ in meters."),
        new("minEdge", typeof(int), 1, new NumberEditor(), "Minimum zones on each axis when guessing.")
    ];
    public override IReadOnlyList<PortSpec> Outputs { get; } =
    [
        new("zoneCols", typeof(int), "Zones east-west."),
        new("zoneRows", typeof(int), "Zones north-south."),
        new("numZones", typeof(int), "Total zones in each supplied stack."),
        new("source", typeof(string), "TRN, count, heuristic or ambiguous."),
        new("score", typeof(double), "Normalized lead over the runner-up (0 for ties, 1 for a forced layout)."),
        new("width", typeof(int), "Full-resolution grid width in samples."),
        new("height", typeof(int), "Full-resolution grid height in samples."),
        new("minX", typeof(double), "Western edge in full-resolution grid units."),
        new("maxZ", typeof(double), "Exclusive northern edge in full-resolution grid units.")
    ];
    public override Node Create() => new ZoneHeuristicNode(this);
}

internal sealed class ZoneHeuristicNode(NodeType type) : Node(type)
{
    private const int Spacing = 10;
    private const int Edge = ZoneFile<ushort>.Bz1ZoneEdge;
    private const int ZoneMeters = Edge * Spacing;

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
        => new(Task.Run(() => Resolve(ctx, cancellation), cancellation));

    private IReadOnlyDictionary<string, object?> Resolve(EvaluationContext ctx, CancellationToken cancellation)
    {
        int count = 0;
        IPlugField3D<T>? Read<T>(string key)
        {
            if (!ctx.TryGetInput<object>(key, out _)) return null;
            var stack = ctx.GetInput<IPlugField3D<T>>(key);
            if (stack.D0 <= 0 || stack.D1 <= 0 || stack.D1 != stack.D2)
                throw new NodeConfigurationException(this, $"{key} must contain nonempty square zones.");
            if (count != 0 && count != stack.D0)
                throw new NodeConfigurationException(this, $"{key} contains {stack.D0} zones. Expected {count} to match the other layers.");
            count = stack.D0;
            return stack;
        }

        var hgt = Read<ushort>("hgt");
        var lgt = Read<byte>("lgt");
        var mat = Read<MatCell>("mat");
        if (count == 0) throw new NodeConfigurationException(this, "Supply at least one HGT, LGT or MAT file.");

        int Optional(string key) => ctx.TryGetInput<object>(key, out _) ? ctx.GetInput<int>(key) : 0;
        int Dimension(string key)
        {
            int meters = Optional(key);
            if (meters < 0 || meters % ZoneMeters != 0)
                throw new NodeConfigurationException(this, $"TRN {key} must be a multiple of {ZoneMeters} meters or zero.");
            return meters / ZoneMeters;
        }

        int cols = Dimension("width"), rows = Dimension("depth");
        string source;
        double score = 1;
        if (cols != 0 || rows != 0)
        {
            if (cols == 0) cols = count / rows;
            else if (rows == 0) rows = count / cols;
            if ((long)cols * rows != count)
                throw new NodeConfigurationException(this, $"TRN bounds imply {cols}×{rows} zones, inconsistent with {count} zones.");
            source = "TRN";
        }
        else
        {
            int minimum = ctx.GetInput<int>("minEdge");
            if (minimum < 1) throw new NodeConfigurationException(this, "minEdge must be positive.");
            var candidates = new List<Candidate>();
            for (int i = minimum; i <= count / i; i++)
            {
                if (count % i != 0) continue;
                candidates.Add(new(count / i, i));
                if (i != count / i) candidates.Add(new(i, count / i));
            }
            if (candidates.Count == 0) throw new NodeConfigurationException(this, $"No layout of {count} zones satisfies minEdge {minimum}.");
            if (candidates.Count > 1)
            {
                const int mask = TerrainMath.HgtToHg2.ElevationMask;
                Accumulate(hgt, candidates, (a, b) => Math.Abs((a & mask) - (b & mask)), cancellation);
                Accumulate(lgt, candidates, (a, b) => Math.Abs(a - b), cancellation);
                Accumulate(mat, candidates, MaterialDistance, cancellation);
            }

            var ranked = candidates.OrderBy(c => c.Cost).ThenBy(c => Math.Abs(c.Cols - c.Rows)).ThenByDescending(c => c.Cols).ToArray();
            cols = ranked[0].Cols;
            rows = ranked[0].Rows;
            if (ranked.Length > 1)
                score = (ranked[1].Cost - ranked[0].Cost) / Math.Max(1, ranked[1].Cost);
            source = ranked.Length == 1 ? "count" : score == 0 ? "ambiguous" : "heuristic";
        }

        MarkSuccess($"{cols}×{rows} zones ({source}).");
        return new Dictionary<string, object?>
        {
            ["zoneCols"] = cols, ["zoneRows"] = rows, ["numZones"] = count,
            ["score"] = score, ["source"] = source,
            ["width"] = checked(cols * Edge), ["height"] = checked(rows * Edge),
            ["minX"] = (double)Optional("minX") / Spacing,
            ["maxZ"] = (double)Optional("minZ") / Spacing + rows * Edge
        };
    }

    private sealed class Candidate(int cols, int rows)
    {
        public int Cols => cols;
        public int Rows => rows;
        public double Cost { get; set; }
    }

    private static int MaterialDistance(MatCell left, MatCell right)
    {
        var a = left.Entry;
        var b = right.Entry;
        // Categorical distance. Texture variants, rotation and the order of a blend are irrelevant.
        if ((a.Base == b.Base && a.Next == b.Next) || (a.Base == b.Next && a.Next == b.Base)) return 0;
        return a.Base == b.Base || a.Base == b.Next || a.Next == b.Base || a.Next == b.Next ? 1 : 2;
    }

    private static void Accumulate<T>(IPlugField3D<T>? stack, List<Candidate> candidates,
        Func<T, T, int> distance, CancellationToken cancellation)
    {
        if (stack == null) return;
        int edge = stack.D1, last = edge - 1;
        // Compare real joins only. Estimate ordinary variation from the parallel lines just
        // inside both borders, so a smooth slope isn't penalized for having a steeper axis.
        double Cost(Candidate candidate)
        {
            long excess = 0;
            int joins = 0;
            for (int z = 0; z < stack.D0; z++)
            {
                cancellation.ThrowIfCancellationRequested();
                if ((z + 1) % candidate.Cols != 0) Join(z, z + 1, true);
                if (z + candidate.Cols < stack.D0) Join(z, z + candidate.Cols, false);
            }
            return (double)excess / joins;

            void Join(int a, int b, bool horizontal)
            {
                long seam = 0, interior = 0;
                for (int i = 0; i < edge; i++)
                {
                    T At(int zone, int offset) => horizontal ? stack[zone, i, offset] : stack[zone, offset, i];
                    T end = At(a, last), start = At(b, 0);
                    seam += distance(end, start);
                    if (edge > 1) interior += distance(end, At(a, last - 1)) + distance(start, At(b, 1));
                }
                excess += Math.Max(0, 2 * seam - interior);
                joins++;
            }
        }

        // Compare each candidate on the same scale across layers. A uniform layer adds no
        // preference. A full sample step per join sets a floor against amplifying tiny noise.
        var costs = candidates.Select(Cost).ToArray();
        double scale = Math.Max(2.0 * edge, costs.Max());
        for (int i = 0; i < candidates.Count; i++) candidates[i].Cost += costs[i] / scale;
    }
}
