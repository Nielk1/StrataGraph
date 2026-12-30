using Bz2ZoneFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>
/// Shared plumbing for the Battlezone zoned-terrain companion import nodes (HGT / LGT / HG2 / MAT).
/// Each concrete node resolves its file source (a <c>path</c> wins, otherwise a <c>stream</c>), reads
/// the raw bytes, and hands them to <see cref="ReadZones"/>/<see cref="ReadLight"/> to produce the flat
/// zone stack. The file's last-write time/length participate in the cache stamp, so an edited file is
/// picked up automatically.
/// </summary>
public abstract class ZoneImportNodeBase : Node
{
    /// <summary>Reads the file bytes into the node's stack outputs. Called on a background thread.</summary>
    protected abstract IReadOnlyDictionary<string, object?> BuildOutputs(byte[] data, EvaluationContext ctx);

    internal ZoneImportNodeBase(NodeType type) : base(type) { }

    public override object? GetContentFingerprint()
    {
        var path = GetValue<string>("path");
        if (!string.IsNullOrWhiteSpace(path))
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : "missing-file";
        }
        // A stream source has no stable on-disk identity; key off whether one is present so a cache entry
        // distinguishes "stream supplied" from "nothing supplied".
        return GetValue<Types.StreamValue>("stream") is not null ? "stream" : "empty";
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        // Resolve the source: a file path wins when present, otherwise a stream, otherwise there is no input.
        var path = ctx.TryGetInput<string>("path", out var p) ? p : null;
        byte[]? data = null;
        Stream? stream = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!File.Exists(path))
                throw new NodeConfigurationException(this, $"{Type.Name}: zone file not found: {path}");
            data = File.ReadAllBytes(path);
        }
        else if (ctx.TryGetInput<Types.StreamValue>("stream", out var streamValue) && streamValue is { } sv && sv.HasContent)
        {
            stream = sv.Stream;
        }
        else
        {
            throw new NodeConfigurationException(this, $"{Type.Name}: no zone input — neither a 'path' nor a 'stream' was provided.");
        }

        var task = Task.Run(() =>
        {
            if (stream != null)
            {
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                data = buffer.ToArray();
            }
            cancellation.ThrowIfCancellationRequested();
            return (IReadOnlyDictionary<string, object?>)BuildOutputs(data!, ctx);
        }, cancellation);

        return new ValueTask<IReadOnlyDictionary<string, object?>>(task);
    }

    /// <summary>
    /// Lays a header-less run of zone samples out as a flat zone stack <c>[numZones, edge, edge]</c>,
    /// row-major: zone <c>z</c> occupies samples <c>[z*edge, (z+1)*edge)</c> along the flattened grid, and within a
    /// zone the sample is indexed <c>[y, x]</c> (row-major). <paramref name="zoneCols"/> and <paramref name="zoneRows"/>
    /// give the zone grid; the stack's leading dimension is their product. Only the two element types the zone
    /// formats use (<see cref="ushort"/>, <see cref="byte"/>) are supported; the element size is derived from <typeparamref name="T"/>.
    /// </summary>
    protected static T[,,] ReadZones<T>(byte[] data, int zoneEdge, int zoneCols, int zoneRows)
        where T : unmanaged
    {
        if (zoneEdge <= 0) throw new ArgumentOutOfRangeException(nameof(zoneEdge));
        if (zoneCols <= 0) throw new ArgumentOutOfRangeException(nameof(zoneCols));
        if (zoneRows <= 0) throw new ArgumentOutOfRangeException(nameof(zoneRows));

        int elementSize = ElementSizeOf<T>();
        long zoneEdgeSq = (long)zoneEdge * zoneEdge;
        long expected = zoneEdgeSq * zoneCols * zoneRows * elementSize;
        if (data.Length < expected)
            throw new InvalidDataException($"Zone data is {data.Length} bytes; expected at least {expected} for a {zoneCols}x{zoneRows} grid of {zoneEdge}x{zoneEdge} {typeof(T).Name} zones.");

        var stack = new T[zoneCols * zoneRows, zoneEdge, zoneEdge];
        int offset = 0;
        for (int zone = 0; zone < stack.GetLength(0); zone++)
            for (int y = 0; y < zoneEdge; y++)
                for (int x = 0; x < zoneEdge; x++)
                {
                    stack[zone, y, x] = ReadElement<T>(data, ref offset);
                }
        return stack;
    }

    /// <summary>The on-disk size in bytes of an element of type <typeparamref name="T"/> (the zone formats use 2 for ushort, 1 for byte).</summary>
    private static int ElementSizeOf<T>() where T : unmanaged
        => typeof(T) == typeof(ushort) ? 2 : typeof(T) == typeof(byte) ? 1 : throw new NotSupportedException($"Unsupported zone element type {typeof(T).Name}.");

    /// <summary>Reads one little-endian element of type <typeparamref name="T"/> from the flat byte run, advancing <paramref name="offset"/>.</summary>
    private static T ReadElement<T>(byte[] data, ref int offset) where T : unmanaged
    {
        // Only the two element types the zone formats use (ushort, byte) are supported.
        if (typeof(T) == typeof(ushort))
        {
            var value = (ushort)(data[offset] | (data[offset + 1] << 8));
            offset += 2;
            return System.Runtime.CompilerServices.Unsafe.As<ushort, T>(ref value);
        }
        if (typeof(T) == typeof(byte))
        {
            var value = data[offset];
            offset += 1;
            return System.Runtime.CompilerServices.Unsafe.As<byte, T>(ref value);
        }
        throw new NotSupportedException($"Unsupported zone element type {typeof(T).Name}.");
    }
}

/// <summary>
/// Reads a BZ1 <c>.HGT</c> zoned-height file — a header-less flat run of <see cref="ushort"/> elevation
/// samples at a fixed <see cref="ZoneFile{T}.Bz1ZoneEdge"/> (128) zone edge — and exposes it as a flat
/// zone stack <c>[numZones, edge, edge]</c>. The zone grid (east-west / north-south) is not stored in the
/// file, so it is supplied by the <c>zoneCols</c>/<c>zoneRows</c> inputs (typically driven by
/// <c>battlezone.zone.{hgt,mat,lgt}.heuristic</c>).
/// </summary>
public sealed class HgtImportNode : ZoneImportNodeBase
{
    internal HgtImportNode(NodeType type) : base(type) { }

    protected override IReadOnlyDictionary<string, object?> BuildOutputs(byte[] data, EvaluationContext ctx)
    {
        var zoneCols = Math.Max(1, ctx.TryGetInput<int>("zoneCols", out var cols) ? cols : 1);
        var zoneRows = Math.Max(1, ctx.TryGetInput<int>("zoneRows", out var rows) ? rows : 1);
        var stack = ReadZones<ushort>(data, ZoneFile<ushort>.Bz1ZoneEdge, zoneCols, zoneRows);
        return ZoneStackOutputs.Build(stack, ZoneFile<ushort>.Bz1ZoneEdge, zoneCols, zoneRows);
    }
}

/// <summary>
/// Reads a BZ1 <c>.LGT</c> light file — a header-less flat grid of single-byte light-luma samples — and
/// exposes it as a flat zone stack <c>[numZones, edge, edge]</c>. Unlike the elevation/material formats the
/// light grid is not fixed at a 128 edge, so the grid dimensions are supplied by the caller: the stack is
/// laid out as <c>zoneRows</c> rows × <c>zoneCols</c> columns of zones, each <c>zoneEdge × zoneEdge</c>.
/// </summary>
public sealed class LgtImportNode : ZoneImportNodeBase
{
    internal LgtImportNode(NodeType type) : base(type) { }

    protected override IReadOnlyDictionary<string, object?> BuildOutputs(byte[] data, EvaluationContext ctx)
    {
        var zoneCols = Math.Max(1, ctx.TryGetInput<int>("zoneCols", out var cols) ? cols : 1);
        var zoneRows = Math.Max(1, ctx.TryGetInput<int>("zoneRows", out var rows) ? rows : 1);
        var zoneEdge = Math.Max(1, ctx.TryGetInput<int>("zoneEdge", out var edge) ? edge : 1);
        var stack = ReadZones<byte>(data, zoneEdge, zoneCols, zoneRows);
        return ZoneStackOutputs.Build(stack, zoneEdge, zoneCols, zoneRows);
    }
}

/// <summary>
/// Reads a BZ98R <c>.HG2</c> zoned-height file — a fixed 12-byte <see cref="Hg2Header"/> followed by a flat
/// run of <see cref="ushort"/> elevation samples — and exposes it as a flat zone stack
/// <c>[numZones, edge, edge]</c>. The zone grid is stored in the header, so it is emitted as
/// <c>zoneCols</c>/<c>zoneRows</c> outputs and needs no heuristic.
/// </summary>
public sealed class Hg2ImportNode : ZoneImportNodeBase
{
    internal Hg2ImportNode(NodeType type) : base(type) { }

    protected override IReadOnlyDictionary<string, object?> BuildOutputs(byte[] data, EvaluationContext ctx)
    {
        var file = new Hg2File();
        file.ReadFrom(data);
        var zoneEdge = file.ZoneEdge;
        var (zoneCols, zoneRows) = file.ZoneGrid;
        // ReadUShortZones lays the samples out as a single [rows, cols] grid; re-shape it into the flat
        // [numZones, edge, edge] stack so every import node produces the same stack shape.
        var stack = ReshapeToStack(file.Samples, zoneEdge, zoneCols, zoneRows);
        var outputs = new Dictionary<string, object?>(ZoneStackOutputs.Build(stack, zoneEdge, zoneCols, zoneRows))
        {
            ["structureVersion"] = (int)file.Header.StructureVersion,
            ["zoneBits"] = (int)file.Header.ZoneBits,
            ["mapVersion"] = (int)file.Header.MapVersion,
        };
        return outputs;
    }

    /// <summary>Splits a flat <c>[rows, cols]</c> sample grid into a <c>[numZones, edge, edge]</c> stack.</summary>
    private static T[,,] ReshapeToStack<T>(T[,] samples, int zoneEdge, int zoneCols, int zoneRows)
        where T : unmanaged
    {
        if (samples.GetLength(0) != zoneRows * zoneEdge || samples.GetLength(1) != zoneCols * zoneEdge)
            throw new InvalidDataException($"HG2 sample grid is {samples.GetLength(0)}x{samples.GetLength(1)}; expected {zoneRows * zoneEdge}x{zoneCols * zoneEdge} for a {zoneCols}x{zoneRows} grid of {zoneEdge}x{zoneEdge} zones.");
        var stack = new T[zoneCols * zoneRows, zoneEdge, zoneEdge];
        for (int zone = 0; zone < zoneCols * zoneRows; zone++)
        {
            // The flat zone index maps to a 2D grid position: zoneRow = zone / zoneCols, zoneCol = zone % zoneCols.
            int zoneRow = zone / zoneCols;
            int zoneCol = zone % zoneCols;
            for (int y = 0; y < zoneEdge; y++)
                for (int x = 0; x < zoneEdge; x++)
                    stack[zone, y, x] = samples[zoneRow * zoneEdge + y, zoneCol * zoneEdge + x];
        }
        return stack;
    }
}

/// <summary>
/// Reads a BZ1 <c>.MAT</c> zoned-material file — a header-less flat run of <see cref="ushort"/> material-zone
/// indices at a fixed <see cref="ZoneFile{T}.Bz1MaterialEdge"/> (64) zone edge — and exposes it both as a flat
/// zone stack <c>[numZones, edge, edge]</c> and as the five decoded bitfield stacks of each material index
/// (Base / Next / Variant / Cap / Rotation, see <see cref="MatEntry"/>). Rotation is surfaced as a
/// <see cref="TileSymmetry"/> (the eight square symmetries), matching the TER node's orientation convention.
/// </summary>
public sealed class MatImportNode : ZoneImportNodeBase
{
    internal MatImportNode(NodeType type) : base(type) { }

    protected override IReadOnlyDictionary<string, object?> BuildOutputs(byte[] data, EvaluationContext ctx)
    {
        var zoneCols = Math.Max(1, ctx.TryGetInput<int>("zoneCols", out var cols) ? cols : 1);
        var zoneRows = Math.Max(1, ctx.TryGetInput<int>("zoneRows", out var rows) ? rows : 1);
        var edge = ZoneFile<ushort>.Bz1MaterialEdge;
        var stack = ReadZones<ushort>(data, edge, zoneCols, zoneRows);

        var outputs = new Dictionary<string, object?>(ZoneStackOutputs.Build(stack, edge, zoneCols, zoneRows));

        // Decompose each raw material index into its five bitfields, preserving the [numZones, edge, edge] shape.
        var numZones = stack.GetLength(0);
        var baseIdx = new int[numZones, edge, edge];
        var nextIdx = new int[numZones, edge, edge];
        var variant = new int[numZones, edge, edge];
        var cap = new bool[numZones, edge, edge];
        var symmetry = new TileSymmetry[numZones, edge, edge];

        for (int zone = 0; zone < numZones; zone++)
            for (int y = 0; y < edge; y++)
                for (int x = 0; x < edge; x++)
                {
                    var entry = MatEntry.Decode(stack[zone, y, x]);
                    baseIdx[zone, y, x] = entry.Base;
                    nextIdx[zone, y, x] = entry.Next;
                    variant[zone, y, x] = entry.Variant;
                    cap[zone, y, x] = entry.Cap;
                    symmetry[zone, y, x] = MatSymmetry(entry);
                }

        outputs["base"] = new PlugAdapter3D<int>(baseIdx);
        outputs["next"] = new PlugAdapter3D<int>(nextIdx);
        outputs["variant"] = new PlugAdapter3D<int>(variant);
        outputs["cap"] = new PlugAdapter3D<bool>(cap);
        outputs["symmetry"] = new PlugAdapter3D<TileSymmetry>(symmetry);
        return outputs;
    }

    /// <summary>
    /// Maps a decoded material entry's rotation/flip bits onto the <see cref="TileSymmetry"/> the TER node uses.
    /// The MAT format stores a 2-bit 90° rotation and a single flip bit; the eight square symmetries are
    /// reached by combining them (rotation selects the quarter-turn, flip selects the mirror).
    /// </summary>
    private static TileSymmetry MatSymmetry(MatEntry entry) => entry.Flip
        ? entry.Rotation switch
        {
            0 => TileSymmetry.Mirror,
            1 => TileSymmetry.MirrorRotate90,
            2 => TileSymmetry.MirrorRotate180,
            _ => TileSymmetry.MirrorRotate270,
        }
        : entry.Rotation switch
        {
            0 => TileSymmetry.Identity,
            1 => TileSymmetry.Rotate90,
            2 => TileSymmetry.Rotate180,
            _ => TileSymmetry.Rotate270,
        };
}

/// <summary>
/// Shared output builder for the zone-stack import nodes: the flat <c>[numZones, edge, edge]</c> stack plus
/// its layout metadata (zone edge, zone grid, and the derived sample-grid width/height).
/// </summary>
public static class ZoneStackOutputs
{
    public static IReadOnlyDictionary<string, object?> Build<T>(T[,,] stack, int zoneEdge, int zoneCols, int zoneRows)
        where T : unmanaged => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["stack"] = new PlugAdapter3D<T>(stack),
            ["zoneCols"] = zoneCols,
            ["zoneRows"] = zoneRows,
            ["zoneEdge"] = zoneEdge,
            ["width"] = zoneCols * zoneEdge,
            ["height"] = zoneRows * zoneEdge,
            ["numZones"] = stack.GetLength(0),
        };
}

/// <summary>The "battlezone.zone.hgt.import" node type: reads a BZ1 <c>.HGT</c> zoned-height file.</summary>
[NodeExport]
public sealed class HgtImportNodeType : NodeType
{
    public HgtImportNodeType() : base("battlezone.zone.hgt.import") { }

    public override string Name => "BZ1 HGT Import";
    public override string? Description => "Reads a BZ1 zoned-height file (.HGT): a header-less run of ushort elevation samples in 128×128 zones. The zone grid is not stored, so supply zoneCols/zoneRows (e.g. from battlezone.zone.hgt.heuristic).";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), null, new FilePathEditor { IsSave = false, Filter = "HGT files (*.hgt)|*.hgt|All files (*.*)|*.*" }, "Path to the .HGT file."),
        PortSpec.Any("stream", "An alternative to 'path': a stream of zone-file bytes (e.g. from a Standard In source)."),
        new PortSpec("zoneCols", typeof(int), 1, new NumberEditor(), "Number of zones east-west."),
        new PortSpec("zoneRows", typeof(int), 1, new NumberEditor(), "Number of zones north-south."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("stack", typeof(IPlugField3D<ushort>), "Flat zone stack [numZones, edge, edge]."),
        new PortSpec("zoneCols", typeof(int), "Number of zones east-west."),
        new PortSpec("zoneRows", typeof(int), "Number of zones north-south."),
        new PortSpec("zoneEdge", typeof(int), "Samples per zone edge (128)."),
        new PortSpec("width", typeof(int), "Sample-grid width in samples (zoneCols × zoneEdge)."),
        new PortSpec("height", typeof(int), "Sample-grid height in samples (zoneRows × zoneEdge)."),
        new PortSpec("numZones", typeof(int), "Number of zones in the stack."),
    };

    public override Node Create() => new HgtImportNode(this);
}

/// <summary>The "battlezone.zone.lgt.import" node type: reads a BZ1 <c>.LGT</c> light file.</summary>
[NodeExport]
public sealed class LgtImportNodeType : NodeType
{
    public LgtImportNodeType() : base("battlezone.zone.lgt.import") { }

    public override string Name => "BZ1 LGT Import";
    public override string? Description => "Reads a BZ1 light file (.LGT): a header-less grid of single-byte light-luma samples. The grid dimensions are not stored, so supply zoneEdge/zoneCols/zoneRows.";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), null, new FilePathEditor { IsSave = false, Filter = "LGT files (*.lgt)|*.lgt|All files (*.*)|*.*" }, "Path to the .LGT file."),
        PortSpec.Any("stream", "An alternative to 'path': a stream of zone-file bytes (e.g. from a Standard In source)."),
        new PortSpec("zoneEdge", typeof(int), 128, new NumberEditor(), "Samples per zone edge."),
        new PortSpec("zoneCols", typeof(int), 1, new NumberEditor(), "Number of zones east-west."),
        new PortSpec("zoneRows", typeof(int), 1, new NumberEditor(), "Number of zones north-south."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("stack", typeof(IPlugField3D<byte>), "Flat zone stack [numZones, edge, edge]."),
        new PortSpec("zoneCols", typeof(int), "Number of zones east-west."),
        new PortSpec("zoneRows", typeof(int), "Number of zones north-south."),
        new PortSpec("zoneEdge", typeof(int), "Samples per zone edge."),
        new PortSpec("width", typeof(int), "Sample-grid width in samples (zoneCols × zoneEdge)."),
        new PortSpec("height", typeof(int), "Sample-grid height in samples (zoneRows × zoneEdge)."),
        new PortSpec("numZones", typeof(int), "Number of zones in the stack."),
    };

    public override Node Create() => new LgtImportNode(this);
}

/// <summary>The "battlezone.zone.hg2.import" node type: reads a BZ98R <c>.HG2</c> zoned-height file.</summary>
[NodeExport]
public sealed class Hg2ImportNodeType : NodeType
{
    public Hg2ImportNodeType() : base("battlezone.zone.hg2.import") { }

    public override string Name => "BZ98R HG2 Import";
    public override string? Description => "Reads a BZ98R zoned-height file (.HG2): a 12-byte header (zone bits + zone grid) followed by a run of ushort elevation samples. The zone grid is stored in the header.";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), null, new FilePathEditor { IsSave = false, Filter = "HG2 files (*.hg2)|*.hg2|All files (*.*)|*.*" }, "Path to the .HG2 file."),
        PortSpec.Any("stream", "An alternative to 'path': a stream of zone-file bytes (e.g. from a Standard In source)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("stack", typeof(IPlugField3D<ushort>), "Flat zone stack [numZones, edge, edge]."),
        new PortSpec("zoneCols", typeof(int), "Number of zones east-west (from the header)."),
        new PortSpec("zoneRows", typeof(int), "Number of zones north-south (from the header)."),
        new PortSpec("zoneEdge", typeof(int), "Samples per zone edge (1 << zoneBits)."),
        new PortSpec("width", typeof(int), "Sample-grid width in samples (zoneCols × zoneEdge)."),
        new PortSpec("height", typeof(int), "Sample-grid height in samples (zoneRows × zoneEdge)."),
        new PortSpec("numZones", typeof(int), "Number of zones in the stack."),
        new PortSpec("structureVersion", typeof(int), "The header's structure version."),
        new PortSpec("zoneBits", typeof(int), "The header's zone size in bits (7 = 128, 8 = 256)."),
        new PortSpec("mapVersion", typeof(int), "The header's map revision number."),
    };

    public override Node Create() => new Hg2ImportNode(this);
}

/// <summary>The "battlezone.zone.mat.import" node type: reads a BZ1 <c>.MAT</c> zoned-material file.</summary>
[NodeExport]
public sealed class MatImportNodeType : NodeType
{
    public MatImportNodeType() : base("battlezone.zone.mat.import") { }

    public override string Name => "BZ1 MAT Import";
    public override string? Description => "Reads a BZ1 zoned-material file (.MAT): a header-less run of ushort material-zone indices in 64×64 zones, decomposed into Base/Next/Variant/Cap/Rotation bitfields. The zone grid is not stored, so supply zoneCols/zoneRows.";
    public override string Group => "Battlezone";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), null, new FilePathEditor { IsSave = false, Filter = "MAT files (*.mat)|*.mat|All files (*.*)|*.*" }, "Path to the .MAT file."),
        PortSpec.Any("stream", "An alternative to 'path': a stream of zone-file bytes (e.g. from a Standard In source)."),
        new PortSpec("zoneCols", typeof(int), 1, new NumberEditor(), "Number of zones east-west."),
        new PortSpec("zoneRows", typeof(int), 1, new NumberEditor(), "Number of zones north-south."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("stack", typeof(IPlugField3D<ushort>), "Flat zone stack [numZones, edge, edge] of raw material indices."),
        new PortSpec("zoneCols", typeof(int), "Number of zones east-west."),
        new PortSpec("zoneRows", typeof(int), "Number of zones north-south."),
        new PortSpec("zoneEdge", typeof(int), "Samples per zone edge (64)."),
        new PortSpec("width", typeof(int), "Sample-grid width in samples (zoneCols × zoneEdge)."),
        new PortSpec("height", typeof(int), "Sample-grid height in samples (zoneRows × zoneEdge)."),
        new PortSpec("numZones", typeof(int), "Number of zones in the stack."),
        new PortSpec("base", typeof(IPlugField3D<int>), "Base texture index per sample (bits 12-15)."),
        new PortSpec("next", typeof(IPlugField3D<int>), "Bordering (next) texture index per sample (bits 8-11)."),
        new PortSpec("variant", typeof(IPlugField3D<int>), "Texture variant per sample (bits 0-1)."),
        new PortSpec("cap", typeof(IPlugField3D<bool>), "Cap/diagonal flag per sample (bit 7)."),
        new PortSpec("symmetry", typeof(IPlugField3D<TileSymmetry>), "Tile orientation per sample (rotation bits 4-5 + flip bit 6)."),
    };

    public override Node Create() => new MatImportNode(this);
}