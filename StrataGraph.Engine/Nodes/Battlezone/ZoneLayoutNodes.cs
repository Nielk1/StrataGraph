using Bz2TerFile;
using Bz2ZoneFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>
/// Collapses a flat zone stack <c>[numZones, edge, edge]</c> into the flattened 2D sample grid it
/// represents: the zone grid (<c>zoneCols</c> × <c>zoneRows</c>) is laid out row-major, so zone
/// <c>(row, col)</c> maps to the sample block <c>[row*edge, (row+1)*edge) × [col*edge, (col+1)*edge)</c>.
/// The zone-grid dimensions come from the heuristic (<c>battlezone.zone.{hgt,mat,lgt}.heuristic</c>) or the TRN node.
/// </summary>
public sealed class ZoneUnstackNode : Node
{
    internal ZoneUnstackNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        var task = Task.Run<IReadOnlyDictionary<string, object?>>(() =>
        {
            cancellation.ThrowIfCancellationRequested();
            var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);

            // A native T[,,] flows into an IPlugField3D<T> port through ValueConvert (plug fields are
            // interchangeable with their native array), so one typed read covers both representations.
            if (ctx.TryGetInput<IPlugField3D<ushort>>("stack", out var stack16))
            {
                var (cols, rows) = ResolveGrid(ctx);
                var grid = Unstack(stack16, cols, rows);
                outputs["grid"] = new PlugAdapter2D<ushort>(grid);
                outputs["width"] = grid.GetLength(1);
                outputs["height"] = grid.GetLength(0);
            }
            else if (ctx.TryGetInput<IPlugField3D<byte>>("stack", out var stack8))
            {
                var (cols, rows) = ResolveGrid(ctx);
                var grid = Unstack(stack8, cols, rows);
                outputs["grid"] = new PlugAdapter2D<byte>(grid);
                outputs["width"] = grid.GetLength(1);
                outputs["height"] = grid.GetLength(0);
            }
            else
            {
                throw new NodeConfigurationException(this, $"{Type.Name}: no zone stack input ('stack') was provided.");
            }

            return (IReadOnlyDictionary<string, object?>)outputs;
        }, cancellation);

        return new ValueTask<IReadOnlyDictionary<string, object?>>(task);
    }

    private static (int Cols, int Rows) ResolveGrid(EvaluationContext ctx)
    {
        var cols = ctx.TryGetInput<int>("zoneCols", out var c) ? c : 1;
        var rows = ctx.TryGetInput<int>("zoneRows", out var r) ? r : 1;
        if (cols <= 0) throw new NodeConfigurationException(null!, "zoneCols must be ≥ 1.");
        if (rows <= 0) throw new NodeConfigurationException(null!, "zoneRows must be ≥ 1.");
        return (cols, rows);
    }

    private static T[,] Unstack<T>(IPlugField3D<T> stack, int zoneCols, int zoneRows)
    {
        int numZones = stack.D0;
        if (numZones != zoneCols * zoneRows)
            throw new NodeConfigurationException(null!, $"Zone stack has {numZones} zones; expected {zoneCols}x{zoneRows} = {zoneCols * zoneRows}.");
        int edge = stack.D1;
        if (stack.D2 != edge)
            throw new NodeConfigurationException(null!, $"Zone stack is not square: [{numZones}, {stack.D1}, {stack.D2}].");

        var grid = new T[zoneRows * edge, zoneCols * edge];
        for (int zone = 0; zone < numZones; zone++)
        {
            int zoneRow = zone / zoneCols;
            int zoneCol = zone % zoneCols;
            for (int y = 0; y < edge; y++)
                for (int x = 0; x < edge; x++)
                    grid[zoneRow * edge + y, zoneCol * edge + x] = stack[zone, y, x];
        }
        return grid;
    }
}

/// <summary>The "battlezone.zone.unstack" node type: collapses a flat zone stack into a 2D sample grid.</summary>
[NodeExport]
public sealed class ZoneUnstackNodeType : NodeType
{
    public ZoneUnstackNodeType() : base("battlezone.zone.unstack") { }

    public override string Name => "BZ Zone Unstack";
    public override string? Description => "Collapses a flat zone stack [numZones, edge, edge] into the flattened 2D sample grid it represents, using the zone-grid dimensions (zoneCols/zoneRows).";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("stack", typeof(IPlugField3D<ushort>), "The flat zone stack [numZones, edge, edge]."),
        new PortSpec("zoneCols", typeof(int), 1, new NumberEditor(), "Number of zones east-west."),
        new PortSpec("zoneRows", typeof(int), 1, new NumberEditor(), "Number of zones north-south."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("grid", typeof(IPlugField2D<ushort>), "The flattened 2D sample grid [rows, cols]."),
        new PortSpec("width", typeof(int), "Grid width in samples (zoneCols × edge)."),
        new PortSpec("height", typeof(int), "Grid height in samples (zoneRows × edge)."),
    };

    public override Node Create() => new ZoneUnstackNode(this);
}

/// <summary>
/// Shared plumbing for the three zone-grid heuristic nodes (MAT / HGT / LGT). Each concrete node fixes
/// the sample element type and the <see cref="TerrainMath.ZoneSampleKind"/> used for the similarity
/// comparison — the kind is implied by which node is used, so there is no <c>sampleKind</c> parameter.
/// The node splits the flat sample run into every exact factor pair of its zone count and ranks the
/// arrangements by how well the implied neighbouring zones agree, supplying the <c>zoneCols</c>/<c>zoneRows</c>
/// that the header-less import nodes and the unstack node need.
/// </summary>
public abstract class ZoneHeuristicNodeBase : Node
{
    /// <summary>The sample element type this node consumes (<see cref="ushort"/> for MAT/HGT, <see cref="byte"/> for LGT).</summary>
    protected abstract Type StackElementType { get; }

    /// <summary>The format-specific similarity comparison this node applies.</summary>
    protected abstract TerrainMath.ZoneSampleKind Kind { get; }

    /// <summary>Flattens the connected <c>[numZones, edge, edge]</c> stack into its row-major sample run.</summary>
    protected abstract ReadOnlySpan<T> FlattenStack<T>(IPlugField3D<T> stack) where T : unmanaged;

    internal ZoneHeuristicNodeBase(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        var task = Task.Run<IReadOnlyDictionary<string, object?>>(() =>
        {
            cancellation.ThrowIfCancellationRequested();

            int zoneEdge = Math.Max(1, ctx.TryGetInput<int>("zoneEdge", out var edge) ? edge : 1);
            int minEdge = Math.Max(1, ctx.TryGetInput<int>("minEdge", out var me) ? me : 1);

            // A native T[,,] flows into an IPlugField3D<T> port through ValueConvert, so one typed read
            // covers both representations. The element type is fixed by this node, so the stack is read
            // as whichever representation matches; the sample kind is implied by the concrete node.
            TerrainMath.ZoneGrid grid;
            if (StackElementType == typeof(ushort) && ctx.TryGetInput<IPlugField3D<ushort>>("stack", out var stack16))
            {
                var run = FlattenStack(stack16);
                grid = TerrainMath.GuessZoneDimensions(run, zoneEdge, Kind, minEdge);
            }
            else if (StackElementType == typeof(byte) && ctx.TryGetInput<IPlugField3D<byte>>("stack", out var stack8))
            {
                var run = FlattenStack(stack8);
                grid = TerrainMath.GuessZoneDimensions(run, zoneEdge, Kind, minEdge);
            }
            else
            {
                throw new NodeConfigurationException(this, $"{Type.Name}: no zone stack input ('stack') was provided.");
            }

            var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["zoneCols"] = grid.Cols,
                ["zoneRows"] = grid.Rows,
                ["score"] = grid.Score,
                ["numZones"] = grid.TotalZones,
            };
            return (IReadOnlyDictionary<string, object?>)outputs;
        }, cancellation);

        return new ValueTask<IReadOnlyDictionary<string, object?>>(task);
    }
}

/// <summary>Flattens a <c>[numZones, edge, edge]</c> plug field into its row-major sample run.</summary>
internal static class ZoneHeuristicFlattener
{
    public static ReadOnlySpan<T> Flatten<T>(IPlugField3D<T> stack) where T : unmanaged
    {
        int numZones = stack.D0, edge = stack.D1;
        var run = new T[numZones * edge * edge];
        int offset = 0;
        for (int zone = 0; zone < numZones; zone++)
            for (int y = 0; y < edge; y++)
                for (int x = 0; x < edge; x++)
                    run[offset++] = stack[zone, y, x];
        return run;
    }
}

/// <summary>The MAT heuristic node: reads a 16-bit material stack and scores it as <see cref="TerrainMath.ZoneSampleKind.Material"/>.</summary>
public sealed class ZoneMatHeuristicNode : ZoneHeuristicNodeBase
{
    internal ZoneMatHeuristicNode(NodeType type) : base(type) { }

    protected override Type StackElementType => typeof(ushort);
    protected override TerrainMath.ZoneSampleKind Kind => TerrainMath.ZoneSampleKind.Material;

    protected override ReadOnlySpan<T> FlattenStack<T>(IPlugField3D<T> stack)
        => ZoneHeuristicFlattener.Flatten(stack);
}

/// <summary>The HGT heuristic node: reads a 16-bit elevation stack and scores it as <see cref="TerrainMath.ZoneSampleKind.Height"/>.</summary>
public sealed class ZoneHgtHeuristicNode : ZoneHeuristicNodeBase
{
    internal ZoneHgtHeuristicNode(NodeType type) : base(type) { }

    protected override Type StackElementType => typeof(ushort);
    protected override TerrainMath.ZoneSampleKind Kind => TerrainMath.ZoneSampleKind.Height;

    protected override ReadOnlySpan<T> FlattenStack<T>(IPlugField3D<T> stack)
        => ZoneHeuristicFlattener.Flatten(stack);
}

/// <summary>The LGT heuristic node: reads an 8-bit light stack and scores it as <see cref="TerrainMath.ZoneSampleKind.Light"/>.</summary>
public sealed class ZoneLgtHeuristicNode : ZoneHeuristicNodeBase
{
    internal ZoneLgtHeuristicNode(NodeType type) : base(type) { }

    protected override Type StackElementType => typeof(byte);
    protected override TerrainMath.ZoneSampleKind Kind => TerrainMath.ZoneSampleKind.Light;

    protected override ReadOnlySpan<T> FlattenStack<T>(IPlugField3D<T> stack)
        => ZoneHeuristicFlattener.Flatten(stack);
}

/// <summary>The "battlezone.zone.mat.heuristic" node type: infers the zone-grid dimensions of a header-less BZ1 <c>.MAT</c> file.</summary>
[NodeExport]
public sealed class ZoneMatHeuristicNodeType : NodeType
{
    public ZoneMatHeuristicNodeType() : base("battlezone.zone.mat.heuristic") { }

    public override string Name => "BZ MAT Zone Heuristic";
    public override string? Description => "Infers the zone-grid dimensions (east-west / north-south) of a header-less BZ1 .MAT material file by ranking every factor pair of its zone count by material adjacency similarity. Supplies the zoneCols/zoneRows the header-less import and unstack nodes need.";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("stack", typeof(IPlugField3D<ushort>), "The flat material zone stack [numZones, edge, edge] (ushort)."),
        new PortSpec("zoneEdge", typeof(int), ZoneFile<ushort>.Bz1MaterialEdge, new NumberEditor(), "Samples per zone edge (64 for MAT)."),
        new PortSpec("minEdge", typeof(int), 1, new NumberEditor(), "Smallest acceptable zone-grid edge (columns or rows)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("zoneCols", typeof(int), "Number of zones east-west."),
        new PortSpec("zoneRows", typeof(int), "Number of zones north-south."),
        new PortSpec("score", typeof(double), "The heuristic confidence score (higher is more likely)."),
        new PortSpec("numZones", typeof(int), "Total number of zones (zoneCols × zoneRows)."),
    };

    public override Node Create() => new ZoneMatHeuristicNode(this);
}

/// <summary>The "battlezone.zone.hgt.heuristic" node type: infers the zone-grid dimensions of a header-less BZ1 <c>.HGT</c> file.</summary>
[NodeExport]
public sealed class ZoneHgtHeuristicNodeType : NodeType
{
    public ZoneHgtHeuristicNodeType() : base("battlezone.zone.hgt.heuristic") { }

    public override string Name => "BZ HGT Zone Heuristic";
    public override string? Description => "Infers the zone-grid dimensions (east-west / north-south) of a header-less BZ1 .HGT height file by ranking every factor pair of its zone count by height adjacency similarity. Supplies the zoneCols/zoneRows the header-less import and unstack nodes need.";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("stack", typeof(IPlugField3D<ushort>), "The flat height zone stack [numZones, edge, edge] (ushort)."),
        new PortSpec("zoneEdge", typeof(int), ZoneFile<ushort>.Bz1ZoneEdge, new NumberEditor(), "Samples per zone edge (128 for HGT)."),
        new PortSpec("minEdge", typeof(int), 1, new NumberEditor(), "Smallest acceptable zone-grid edge (columns or rows)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("zoneCols", typeof(int), "Number of zones east-west."),
        new PortSpec("zoneRows", typeof(int), "Number of zones north-south."),
        new PortSpec("score", typeof(double), "The heuristic confidence score (higher is more likely)."),
        new PortSpec("numZones", typeof(int), "Total number of zones (zoneCols × zoneRows)."),
    };

    public override Node Create() => new ZoneHgtHeuristicNode(this);
}

/// <summary>The "battlezone.zone.lgt.heuristic" node type: infers the zone-grid dimensions of a header-less BZ1 <c>.LGT</c> file.</summary>
[NodeExport]
public sealed class ZoneLgtHeuristicNodeType : NodeType
{
    public ZoneLgtHeuristicNodeType() : base("battlezone.zone.lgt.heuristic") { }

    public override string Name => "BZ LGT Zone Heuristic";
    public override string? Description => "Infers the zone-grid dimensions (east-west / north-south) of a header-less BZ1 .LGT light file by ranking every factor pair of its zone count by light-luma adjacency similarity. Supplies the zoneCols/zoneRows the header-less import and unstack nodes need.";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("stack", typeof(IPlugField3D<byte>), "The flat light zone stack [numZones, edge, edge] (byte)."),
        new PortSpec("zoneEdge", typeof(int), 128, new NumberEditor(), "Samples per zone edge (128 for LGT)."),
        new PortSpec("minEdge", typeof(int), 1, new NumberEditor(), "Smallest acceptable zone-grid edge (columns or rows)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("zoneCols", typeof(int), "Number of zones east-west."),
        new PortSpec("zoneRows", typeof(int), "Number of zones north-south."),
        new PortSpec("score", typeof(double), "The heuristic confidence score (higher is more likely)."),
        new PortSpec("numZones", typeof(int), "Total number of zones (zoneCols × zoneRows)."),
    };

    public override Node Create() => new ZoneLgtHeuristicNode(this);
}