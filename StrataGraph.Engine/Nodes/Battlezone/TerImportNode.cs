using Bz2TerFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>
/// Reads a Battlezone TER file (BZ2 v0-3 or BZCC v4-6) and exposes its data as typed outputs.
/// The file's last-write time/length participate in the cache stamp, so an edited file is picked up.
/// </summary>
public sealed class TerImportNode : Node
{
    internal TerImportNode(NodeType type) : base(type) { }

    /// <summary>
    /// All-null outputs for the soft-fail passthrough: every output port is null so conditional
    /// flows can detect the empty input (the node shows blue rather than red).
    /// </summary>
    private static IReadOnlyDictionary<string, object?> EmptyOutputs()
    {
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var spec in TerImportNodeType.OutputSpecs) outputs[spec.Name] = null;
        return outputs;
    }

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
        // (A Standard In source is null in UI mode, so the stream check is last — see StreamValue/StandardStreams.)
        var path = ctx.TryGetInput<string>("path", out var p) ? p : null;
        byte[]? data = null;
        Stream? stream = null;
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!File.Exists(path))
                throw new NodeConfigurationException(this, $"TER file not found: {path}");
            data = File.ReadAllBytes(path);
        }
        else if (ctx.TryGetInput<Types.StreamValue>("stream", out var streamValue) && streamValue is { } sv && sv.HasContent)
        {
            stream = sv.Stream;
        }
        else
        {
            // No source at all: a soft fail. Pass null on for every output so conditional flows can
            // detect the empty input (the node shows blue rather than red).
            MarkNulled("No input supplied: neither a 'path' nor a 'stream' was provided.");
            return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(EmptyOutputs());
        }

        var task = Task.Run(() =>
        {
            if (stream != null)
            {
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                data = buffer.ToArray();
            }
            var ter = TerFileBase.Read(data!);
            cancellation.ThrowIfCancellationRequested();
            var outputs = new Dictionary<string, object?>(BuildOutputs(ter))
            {
                ["template"] = new TerContent(data!, (int)ter.Version),
                ["version"] = (int)ter.Version,
                ["width"] = ter.Width, ["height"] = ter.Height,
                ["gridMinX"] = (int)ter.GridMinX, ["gridMaxZ"] = (int)ter.GridMaxZ,
            };
            return (IReadOnlyDictionary<string,object?>)outputs;
        }, cancellation);

        return new ValueTask<IReadOnlyDictionary<string, object?>>(task);
    }

    public static IReadOnlyDictionary<string, object?> BuildOutputs(TerFileBase ter)
    {
        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["height16"] = Flip<Int16>(ter is BZ2TerFile bz2 ? bz2.HeightMap : null),
            ["height32"] = Flip<float>(ter is BZCCTerFile bzcc ? bzcc.HeightMap : null),
            ["normal"] = Flip<byte>(ter is BZ2TerFile { } bz2n ? bz2n.NormalMap : null),
            ["layer0"] = Flip<UInt4>(ToUInt4Map(ter.GetTextureLayerMap(0))),
            ["layer1"] = Flip<UInt4>(ToUInt4Map(ter.GetTextureLayerMap(1))),
            ["layer2"] = Flip<UInt4>(ToUInt4Map(ter.GetTextureLayerMap(2))),
            ["layer3"] = Flip<UInt4>(ToUInt4Map(ter.GetTextureLayerMap(3))),
            ["color"] = ToColorMap(ter.ColorMap) is { } color ? Transformed2D<Vector3D<byte>>.FlipY(color) : null,
            ["alpha1"] = Flip<byte>(ter.Alpha[0]),
            ["alpha2"] = Flip<byte>(ter.Alpha[1]),
            ["alpha3"] = Flip<byte>(ter.Alpha[2]),
            ["cliff"] = ter.Version == 0 ? null : Flip<bool>(ToFlagMap(ter.Cell, CellType.Cliff)),
            ["water"] = ter.Version == 0 ? null : Flip<bool>(ToFlagMap(ter.Cell, CellType.Water)),
            ["building"] = ter.Version == 0 ? null : Flip<bool>(ToFlagMap(ter.Cell, CellType.Building)),
            ["lava"] = ter.Version == 0 ? null : Flip<bool>(ToFlagMap(ter.Cell, CellType.Lava)),
            ["sloped"] = ter.Version == 0 ? null : Flip<bool>(ToFlagMap(ter.Cell, CellType.Sloped)),
        };
        // Per-layer tile transforms (UV mode, orientation, scale) exist only in TER v6; null
        // otherwise, so Coalesce/IsNull workflows keep working on v0-5 files.
        bool haveLayerConfig = ter.Version >= 6;
        for (int layer = 0; layer < TerFileBase.TILE_LAYERS; layer++)
        {
            var config = haveLayerConfig ? ter.LayerConfig[layer] : null;
            outputs[$"uvMode{layer}"] = config is { } uv ? Flip<UVMode>(ToEnumArray(uv, b => (UVMode)((b >> 6) & 0x3))) : null;
            outputs[$"symmetry{layer}"] = config is { } sym ? Flip<TileSymmetry>(ToEnumArray(sym, b => (TileSymmetry)((b >> 3) & 0x7))) : null;
            outputs[$"scale{layer}"] = config is { } sc ? Flip<TileScale>(ToEnumArray(sc, b => (TileScale)(b & 0x7))) : null;
        }
        return outputs;
    }

    // ---- map converters (moved from the old editor's BattlezoneTerNode) ----

    public static UInt4[,]? ToUInt4Map(byte[,]? source)
    {
        if (source is null) return null;
        int h = source.GetLength(0), w = source.GetLength(1);
        var result = new UInt4[h, w];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                result[y, x] = new UInt4(source[y, x]);
        return result;
    }

    public static IPlugField2D<Vector3D<byte>>? ToColorMap(Color24[,]? source)
    {
        if (source is null) return null;
        int h = source.GetLength(0), w = source.GetLength(1);
        var rgb = new Vector3D<byte>[h, w];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = source[y, x];
                rgb[y, x] = new Vector3D<byte>(c.R, c.G, c.B);
            }
        return new PlugAdapter2D<Vector3D<byte>>(rgb);
    }

    /// <summary>Unpacks one bit of the per-vertex <see cref="CellType"/> into a per-vertex boolean map.</summary>
    public static bool[,] ToFlagMap(CellType[,] source, CellType flag)
    {
        int h = source.GetLength(0), w = source.GetLength(1);
        var map = new bool[h, w];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                map[y, x] = source[y, x].HasFlag(flag);
        return map;
    }

    /// <summary>Decodes one field of the per-cluster LayerConfig byte into a per-cluster enum grid.</summary>
    public static T[,] ToEnumArray<T>(byte[,] source, Func<byte, T> decode) where T : Enum
    {
        int h = source.GetLength(0), w = source.GetLength(1);
        var map = new T[h, w];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                map[y, x] = decode(source[y, x]);
        return map;
    }

    /// <summary>
    /// Presents a native 2D map as a Y-flipped <see cref="IPlugField2D{T}"/> view: StrataGraph's top-first
    /// orientation, which is the TER file's rows in reverse (row 0 here is the TER file's last row).
    /// Zero-copy and lazy — the underlying array is shared. Null stays null.
    /// </summary>
    private static IPlugField2D<T>? Flip<T>(T[,]? map)
        => map is { } m ? Transformed2D<T>.FlipY(new PlugAdapter2D<T>(m)) : null;
}

/// <summary>The "battlezone.ter.import" node type.</summary>
[NodeExport]
public sealed class TerImportNodeType : NodeType
{
    public TerImportNodeType() : base("battlezone.ter.import") { }

    public override string Name => "BZ2/BZCC TER Import";
    public override string? Description => "Reads a BZ2 (v0-3) or BZCC (v4-6) .TER file from disk.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("path", typeof(string), null, new FilePathEditor { IsSave = false, Filter = "TER files (*.ter)|*.ter|All files (*.*)|*.*" }, "Path to the .TER file."),
        PortSpec.Any("stream", "An alternative to 'path': a stream of TER bytes (e.g. from a Standard In source)."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = OutputSpecs;

    internal static IReadOnlyList<PortSpec> OutputSpecs = new[]
    {
        new PortSpec("template", typeof(TerContent), "Original bytes for same-version export."),
        new PortSpec("version", typeof(int)), new PortSpec("width", typeof(int)), new PortSpec("height", typeof(int)),
        new PortSpec("gridMinX", typeof(int)), new PortSpec("gridMaxZ", typeof(int)),
        new PortSpec("height16", typeof(IPlugField2D<Int16>), "BZ2 vertex heights (Int16, null for BZCC files)."),
        new PortSpec("height32", typeof(IPlugField2D<float>), "BZCC vertex heights (Float32, null for BZ2 files)."),
        new PortSpec("normal", typeof(IPlugField2D<byte>), "BZ2 vertex normals (UInt8, null for BZCC files)."),
        new PortSpec("layer0", typeof(IPlugField2D<UInt4>), "Texture index map, layer 0 (cluster space)."),
        new PortSpec("layer1", typeof(IPlugField2D<UInt4>), "Texture index map, layer 1 (cluster space)."),
        new PortSpec("layer2", typeof(IPlugField2D<UInt4>), "Texture index map, layer 2 (cluster space)."),
        new PortSpec("layer3", typeof(IPlugField2D<UInt4>), "Texture index map, layer 3 (cluster space)."),
        new PortSpec("color", typeof(IPlugField2D<Vector3D<byte>>), "Vertex colors."),
        new PortSpec("alpha1", typeof(IPlugField2D<byte>), "Alpha of tile layer 1 (UInt8)."),
        new PortSpec("alpha2", typeof(IPlugField2D<byte>), "Alpha of tile layer 2 (UInt8)."),
        new PortSpec("alpha3", typeof(IPlugField2D<byte>), "Alpha of tile layer 3 (UInt8)."),
        new PortSpec("cliff", typeof(IPlugField2D<bool>), "Cells flagged as cliff (vertex space)."),
        new PortSpec("water", typeof(IPlugField2D<bool>), "Cells flagged as water (vertex space)."),
        new PortSpec("building", typeof(IPlugField2D<bool>), "Cells flagged as building (vertex space)."),
        new PortSpec("lava", typeof(IPlugField2D<bool>), "Cells flagged as lava (vertex space)."),
        new PortSpec("sloped", typeof(IPlugField2D<bool>), "Cells flagged as sloped (vertex space)."),
        new PortSpec("uvMode0", typeof(IPlugField2D<UVMode>), "UV mode of layer 0 per cluster (v6 only; null otherwise)."),
        new PortSpec("uvMode1", typeof(IPlugField2D<UVMode>), "UV mode of layer 1 per cluster (v6 only; null otherwise)."),
        new PortSpec("uvMode2", typeof(IPlugField2D<UVMode>), "UV mode of layer 2 per cluster (v6 only; null otherwise)."),
        new PortSpec("uvMode3", typeof(IPlugField2D<UVMode>), "UV mode of layer 3 per cluster (v6 only; null otherwise)."),
        new PortSpec("symmetry0", typeof(IPlugField2D<TileSymmetry>), "Orientation of layer 0 per cluster (v6 only; null otherwise)."),
        new PortSpec("symmetry1", typeof(IPlugField2D<TileSymmetry>), "Orientation of layer 1 per cluster (v6 only; null otherwise)."),
        new PortSpec("symmetry2", typeof(IPlugField2D<TileSymmetry>), "Orientation of layer 2 per cluster (v6 only; null otherwise)."),
        new PortSpec("symmetry3", typeof(IPlugField2D<TileSymmetry>), "Orientation of layer 3 per cluster (v6 only; null otherwise)."),
        new PortSpec("scale0", typeof(IPlugField2D<TileScale>), "Tiling scale of layer 0 per cluster (v6 only; null otherwise)."),
        new PortSpec("scale1", typeof(IPlugField2D<TileScale>), "Tiling scale of layer 1 per cluster (v6 only; null otherwise)."),
        new PortSpec("scale2", typeof(IPlugField2D<TileScale>), "Tiling scale of layer 2 per cluster (v6 only; null otherwise)."),
        new PortSpec("scale3", typeof(IPlugField2D<TileScale>), "Tiling scale of layer 3 per cluster (v6 only; null otherwise)."),
    };

    public override Node Create() => new TerImportNode(this);
}
