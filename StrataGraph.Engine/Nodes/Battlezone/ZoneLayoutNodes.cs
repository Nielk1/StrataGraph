using Bz2TerFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>Translate a grid address directly into a zone and two local coordinates.</summary>
internal sealed class ZoneGridView<T> : IPlugField2D<T>
{
    private readonly IPlugField3D<T> _stack;
    private readonly int _zoneCols;
    private readonly int _edge;

    public ZoneGridView(IPlugField3D<T> stack, int zoneCols, int zoneRows)
    {
        if (zoneCols <= 0 || zoneRows <= 0 || (long)zoneCols * zoneRows != stack.D0 ||
            stack.D1 <= 0 || stack.D1 != stack.D2)
            throw new ArgumentException($"Cannot arrange [{stack.D0},{stack.D1},{stack.D2}] as {zoneCols}×{zoneRows} square zones.");
        _stack = stack;
        _zoneCols = zoneCols;
        _edge = stack.D1;
        Rows = checked(zoneRows * _edge);
        Cols = checked(zoneCols * _edge);
    }

    public int Rows { get; }
    public int Cols { get; }
    public T this[int y, int x]
    {
        get
        {
            // Out-of-range x would otherwise alias a valid point in the next zone row.
            if ((uint)y >= (uint)Rows || (uint)x >= (uint)Cols) throw new IndexOutOfRangeException();
            return _stack[y / _edge * _zoneCols + x / _edge, y % _edge, x % _edge];
        }
    }
}

internal sealed class ZoneUnstackNode<T>(NodeType type) : Node(type)
{
    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var result = new Dictionary<string, object?>();
        if (ctx.TryGetInput<object>("stack", out _))
        {
            var stack = ctx.GetInput<IPlugField3D<T>>("stack");
            IPlugField2D<T> grid;
            try
            {
                grid = new ZoneGridView<T>(stack, ctx.GetInput<int>("zoneCols"), ctx.GetInput<int>("zoneRows"));
            }
            catch (ArgumentException ex) { throw new NodeConfigurationException(this, ex.Message, ex); }
            result["grid"] = ctx.GetInput<bool>("flipY") ? Transformed2D<T>.FlipY(grid) : grid;
            result["width"] = grid.Cols;
            result["height"] = grid.Rows;
        }
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(result);
    }
}

public abstract class ZoneUnstackType<T>(string id, string format) : NodeType(id)
{
    public override string Name => $"BZ Zone Unstack ({format})";
    public override string Group => "Battlezone";
    public override string Description => "View a zone stack as a 2D field without copying. Enable flipY for north-up documents.";
    public override IReadOnlyList<PortSpec> Inputs { get; } =
    [
        new("stack", typeof(IPlugField3D<T>), "File-order zones. Absent layers pass through as null."),
        new("zoneCols", typeof(int), 1, new NumberEditor(), "Number of zones east-west."),
        new("zoneRows", typeof(int), 1, new NumberEditor(), "Number of zones north-south."),
        new("flipY", typeof(bool), false, new BooleanEditor(), "Place north at the top across the entire grid.")
    ];
    public override IReadOnlyList<PortSpec> Outputs { get; } =
    [
        new("grid", typeof(IPlugField2D<T>), "Read-only grid [row, column]."),
        new("width", typeof(int), "Columns in samples."),
        new("height", typeof(int), "Rows in samples.")
    ];
    public override Node Create() => new ZoneUnstackNode<T>(this);
}

[NodeExport]
public sealed class ZoneUnstackNodeType() : ZoneUnstackType<ushort>("battlezone.zone.unstack", "HGT/HG2");

[NodeExport]
public sealed class LightUnstackNodeType() : ZoneUnstackType<byte>("battlezone.zone.unstack.lgt", "LGT");

[NodeExport]
public sealed class MaterialUnstackNodeType() : ZoneUnstackType<MatCell>("battlezone.zone.unstack.mat", "MAT");

/// <summary>Channel selectors compose with the grid view. Unused channels cost no per-cell work.</summary>
internal sealed class ZoneChannel<T, TResult>(IPlugField2D<T> grid, Func<T, TResult> select) : IPlugField2D<TResult>
{
    public int Rows => grid.Rows;
    public int Cols => grid.Cols;
    public TResult this[int y, int x] => select(grid[y, x]);
}

public abstract class ZoneSplitType<T>(string id) : NodeType(id)
{
    private readonly List<PortSpec> _outputs = [];
    private readonly Dictionary<string, Func<IPlugField2D<T>, object?>> _selectors = new();

    protected void Channel<TResult>(string name, string description, Func<T, TResult> select)
    {
        _outputs.Add(new(name, typeof(IPlugField2D<TResult>), description));
        _selectors.Add(name, grid => new ZoneChannel<T, TResult>(grid, select));
    }

    public override string Group => "Battlezone";
    public override IReadOnlyList<PortSpec> Inputs { get; } = [new("grid", typeof(IPlugField2D<T>), "Unstacked grid.")];
    public override IReadOnlyList<PortSpec> Outputs => _outputs;
    public override Node Create() => new SplitNode(this);

    private sealed class SplitNode(ZoneSplitType<T> type) : Node(type)
    {
        public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!ctx.TryGetInput<object>("grid", out _))
                return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>());
            var grid = ctx.GetInput<IPlugField2D<T>>("grid");
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                type._selectors.ToDictionary(pair => pair.Key, pair => pair.Value(grid)));
        }
    }
}

[NodeExport]
public sealed class MatSplitNodeType : ZoneSplitType<MatCell>
{
    public override string Name => "BZ1 MAT Split";
    public override string Description => "Decode material pairs and tile orientation from packed MAT cells.";

    public MatSplitNodeType() : base("battlezone.zone.mat.split")
    {
        Channel("base", "Primary texture.", cell => cell.Entry.Base);
        Channel("next", "Secondary texture.", cell => cell.Entry.Next);
        Channel("variant", "Texture variant.", cell => cell.Entry.Variant);
        Channel("cap", "Cap bit (set for diagonal tiles).", cell => cell.Entry.Cap);
        Channel("flip", "Flip before rotation.", cell => cell.Entry.Flip);
        Channel("rotation", "Counterclockwise quarter turns.", cell => cell.Entry.Rotation);
        Channel("symmetry", "Combined flip and rotation.", cell =>
        {
            var entry = cell.Entry;
            // MAT mixes 12..15 mirror along a diagonal instead of the cap tile's axis.
            if (!entry.Flip) return (TileSymmetry)entry.Rotation;
            return (TileSymmetry)(4 + ((entry.Rotation + (entry.Cap ? 1 : 0)) % 4));
        });
    }
}

[NodeExport]
public sealed class HgtSplitNodeType : ZoneSplitType<ushort>
{
    public override string Name => "BZ1 HGT Split";
    public override string Description => "Separate the 12-bit elevation in decimeters from the coplanarity flags.";

    public HgtSplitNodeType() : base("battlezone.zone.hgt.split")
    {
        Channel("elevation", "Height in decimeters.", word => (ushort)(word & TerrainMath.HgtToHg2.ElevationMask));
        Channel("squares", "Coplanar squares.", word => (word & 0x4000) != 0);
        Channel("triangles", "Coplanar triangles.", word => (word & 0x8000) != 0);
    }
}
