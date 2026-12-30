using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Bz2ZoneFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>Keep the packed two-byte cell (including unused bits). Decode only when a channel is read.</summary>
public readonly record struct MatCell(ushort Raw)
{
    public MatEntry Entry => MatEntry.Decode(Raw);
}

/// <summary>Optional BZ1 companions share file discovery, stream support and cache invalidation.</summary>
public abstract class ZoneImportNodeBase(NodeType type, string? extension = null) : Node(type)
{
    internal static PortSpec MapInput() => new("map", typeof(string), null, new FilePathEditor(),
        "Optional map file. Look for a same-stem companion when no explicit path or stream is supplied.");

    private string? ResolvePath(string? path, string? map)
    {
        if (!string.IsNullOrWhiteSpace(path)) return path;
        if (extension == null || string.IsNullOrWhiteSpace(map)) return null;
        var candidate = Path.GetFullPath(Path.ChangeExtension(map, extension));
        if (File.Exists(candidate)) return candidate;
        // Game archives often mix extension case, even when unpacked on a case-sensitive system.
        var directory = Path.GetDirectoryName(candidate)!;
        if (!Directory.Exists(directory)) return null;
        var name = Path.GetFileName(candidate);
        return Directory.EnumerateFiles(directory)
            .Where(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).FirstOrDefault();
    }

    public override object? GetContentFingerprint()
    {
        var path = ResolvePath(GetValue<string>("path"), extension == null ? null : GetValue<string>("map"));
        if (path == null) return GetValue<StreamValue>("stream") is null ? "empty" : "stream";
        var file = new FileInfo(path);
        return file.Exists ? (path, file.LastWriteTimeUtc.Ticks, file.Length) : "missing-file";
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
        => new(Task.Run(() => ReadSource(ctx, cancellation), cancellation));

    private IReadOnlyDictionary<string, object?> ReadSource(EvaluationContext ctx, CancellationToken cancellation)
    {
        ctx.TryGetInput<string>("path", out var path);
        // StreamValue.HasContent consumes a byte. Read from the current position and leave the stream open.
        if (string.IsNullOrWhiteSpace(path) && ctx.TryGetInput<StreamValue>("stream", out var source) && source != null)
        {
            if (source.Stream.CanSeek) return Read(source.Stream, ctx);
            using var buffer = new MemoryStream();
            source.Stream.CopyTo(buffer);
            cancellation.ThrowIfCancellationRequested();
            buffer.Position = 0;
            return Read(buffer, ctx);
        }

        ctx.TryGetInput<string>("map", out var map);
        path = ResolvePath(path, map);
        if (path == null && extension != null) return new Dictionary<string, object?>();
        if (path == null || !File.Exists(path))
            throw new NodeConfigurationException(this, $"{Type.Name}: file not found or no input supplied: {path}");
        using var input = File.OpenRead(path);
        return Read(input, ctx);
    }

    protected abstract IReadOnlyDictionary<string, object?> Read(Stream input, EvaluationContext ctx);
}

/// <summary>Headerless data determines a count, never a shape. Read every complete zone before layout.</summary>
internal sealed class ZoneStackImport<T>(NodeType type, string extension, int defaultEdge)
    : ZoneImportNodeBase(type, extension) where T : unmanaged
{
    protected override IReadOnlyDictionary<string, object?> Read(Stream input, EvaluationContext ctx)
    {
        int edge = ctx.TryGetInput<int>("zoneEdge", out var supplied) ? supplied : defaultEdge;
        int size = System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
        long bytes = (long)edge * edge * size;
        long length = input.Length - input.Position;
        if (length > Array.MaxLength)
            throw new NodeConfigurationException(this, $"{Type.Name}: {length} bytes exceed the supported stack size.");
        if (edge <= 0 || length <= 0 || length % bytes != 0)
            throw new NodeConfigurationException(this,
                $"{Type.Name}: {length} bytes must contain whole {edge}×{edge} zones ({bytes} bytes each).");

        int count = (int)(length / bytes);
        var stack = new T[count, edge, edge];
        var cells = MemoryMarshal.CreateSpan(ref stack[0, 0, 0], stack.Length);
        // Fill the final stack directly. Only pipes with unknown length need a temporary buffer.
        var remaining = MemoryMarshal.AsBytes(cells);
        while (!remaining.IsEmpty)
        {
            ctx.CancellationToken.ThrowIfCancellationRequested();
            int chunk = Math.Min(remaining.Length, 1024 * 1024);
            input.ReadExactly(remaining[..chunk]);
            remaining = remaining[chunk..];
        }
        // Only byte, ushort and packed MatCell are used here. All multi-byte words are little-endian.
        if (size == 2 && !BitConverter.IsLittleEndian)
        {
            var words = MemoryMarshal.Cast<T, ushort>(cells);
            BinaryPrimitives.ReverseEndianness(words, words);
        }
        return new Dictionary<string, object?>
        {
            ["stack"] = new PlugAdapter3D<T>(stack), ["numZones"] = count, ["zoneEdge"] = edge
        };
    }
}

public abstract class ZoneStackImportType<T> : NodeType where T : unmanaged
{
    private readonly string _extension;
    private readonly int _edge;

    protected ZoneStackImportType(string extension, int edge, bool customEdge = false)
        : base($"battlezone.zone.{extension}.import")
    {
        _extension = extension;
        _edge = edge;
        string label = extension.ToUpperInvariant();
        Name = $"BZ1 {label} Import";
        var inputs = new List<PortSpec>
        {
            new("path", typeof(string), null, new FilePathEditor { Filter = $"{label} files (*.{extension})|*.{extension}|All files (*.*)|*.*" },
                $"Explicit {label} file. Leave blank to use a stream or Map."),
            PortSpec.Any("stream", "Optional source of zone bytes."),
            ZoneImportNodeBase.MapInput()
        };
        if (customEdge) inputs.Add(new("zoneEdge", typeof(int), edge, new NumberEditor(), "Samples per zone edge."));
        Inputs = inputs;
    }

    public override string Name { get; }
    public override string Group => "Battlezone";
    public override string Description => $"Reads every {_edge}×{_edge} {_extension.ToUpperInvariant()} zone in file order. No source returns null.";
    public override IReadOnlyList<PortSpec> Inputs { get; }
    public override IReadOnlyList<PortSpec> Outputs { get; } =
    [
        new("stack", typeof(IPlugField3D<T>), "File order [zone, south-to-north row, west-to-east column]."),
        new("numZones", typeof(int), "Number of complete zones."),
        new("zoneEdge", typeof(int), "Samples per zone edge.")
    ];

    public override Node Create() => new ZoneStackImport<T>(this, _extension, _edge);
}

[NodeExport]
public sealed class HgtImportNodeType() : ZoneStackImportType<ushort>("hgt", ZoneFile<ushort>.Bz1ZoneEdge);

[NodeExport]
public sealed class LgtImportNodeType() : ZoneStackImportType<byte>("lgt", ZoneFile<byte>.Bz1ZoneEdge, customEdge: true);

[NodeExport]
public sealed class MatImportNodeType() : ZoneStackImportType<MatCell>("mat", ZoneFile<ushort>.Bz1MaterialEdge);

/// <summary>
/// Reads a BZ98R <c>.HG2</c> zoned-height file — a fixed 12-byte <see cref="Hg2Header"/> followed by a flat
/// run of <see cref="ushort"/> elevation samples — and exposes it as a flat zone stack
/// <c>[numZones, edge, edge]</c>. The zone grid is stored in the header, so it is emitted as
/// <c>zoneCols</c>/<c>zoneRows</c> outputs and needs no heuristic.
/// </summary>
public sealed class Hg2ImportNode : ZoneImportNodeBase
{
    internal Hg2ImportNode(NodeType type) : base(type) { }

    protected override IReadOnlyDictionary<string, object?> Read(Stream input, EvaluationContext ctx)
    {
        var file = new Hg2File();
        var data = new byte[checked((int)(input.Length - input.Position))];
        input.ReadExactly(data);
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
/// Shared output builder for HG2: the flat <c>[numZones, edge, edge]</c> stack plus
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
