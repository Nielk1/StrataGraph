using Bz2TerFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes.Battlezone;

/// <summary>Serializes Battlezone TER file content (BZ2 v0-3 or BZCC v4-6) from graph data into a savable value.</summary>
public sealed class TerSerializeNode : Node
{
    internal TerSerializeNode(NodeType type) : base(type) { }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        int version = ctx.GetInput<int>("version");
        if (version is < 0 or > 6)
            throw new NodeConfigurationException(this, $"Parameter 'version' must be 0-6 (got {version}).");

        var isBz2 = version < 4;
        var has16 = ctx.TryGetInput<Int16[,]>("height16", out var h16);
        var has32 = ctx.TryGetInput<float[,]>("height32", out var h32);
        if (isBz2 && !has16)
            throw new NodeConfigurationException(this, $"Writing version {version} (BZ2) requires a 'height16' input.");
        if (!isBz2 && !has32)
            throw new NodeConfigurationException(this, $"Writing version {version} (BZCC) requires a 'height32' input.");

        var height = isBz2 ? (System.Array)h16! : (System.Array)h32!;
        int rows = height.GetLength(0), cols = height.GetLength(1);
        int clusterSize = isBz2 ? 4 : 16;
        int tileRows = rows / clusterSize, tileCols = cols / clusterSize;
        if (tileRows < 1 || tileCols < 1)
            throw new NodeConfigurationException(this, $"Grid {cols}x{rows} is smaller than one {clusterSize}x{clusterSize} cluster.");

        var hasNormal = ctx.TryGetInput<byte[,]>("normal", out var normal);
        var hasColor = ctx.TryGetInput<IPlugField2D<Vector3D<byte>>>("color", out var color);
        var hasAlpha1 = ctx.TryGetInput<byte[,]>("alpha1", out var alpha1);
        var hasAlpha2 = ctx.TryGetInput<byte[,]>("alpha2", out var alpha2);
        var hasAlpha3 = ctx.TryGetInput<byte[,]>("alpha3", out var alpha3);
        var tileLayers = new UInt4[,]?[TerFileBase.TILE_LAYERS];
        var uvModes = new UVMode[,]?[TerFileBase.TILE_LAYERS];
        var symmetries = new TileSymmetry[,]?[TerFileBase.TILE_LAYERS];
        var scales = new TileScale[,]?[TerFileBase.TILE_LAYERS];
        for (int layer = 0; layer < TerFileBase.TILE_LAYERS; layer++)
        {
            ctx.TryGetInput<UInt4[,]>($"layer{layer}", out tileLayers[layer]);
            ctx.TryGetInput<UVMode[,]>($"uvMode{layer}", out uvModes[layer]);
            ctx.TryGetInput<TileSymmetry[,]>($"symmetry{layer}", out symmetries[layer]);
            ctx.TryGetInput<TileScale[,]>($"scale{layer}", out scales[layer]);
        }
        var hasCliff = ctx.TryGetInput<bool[,]>("cliff", out var cliff);
        var hasWater = ctx.TryGetInput<bool[,]>("water", out var water);
        var hasBuilding = ctx.TryGetInput<bool[,]>("building", out var building);
        var hasLava = ctx.TryGetInput<bool[,]>("lava", out var lava);
        var hasSloped = ctx.TryGetInput<bool[,]>("sloped", out var sloped);

        if ((uvModes.Any(m => m is not null) || symmetries.Any(m => m is not null) || scales.Any(m => m is not null)) && version < 6)
            throw new NodeConfigurationException(this, "The uvMode/symmetry/scale inputs require version 6: LayerConfig is stored only in TER v6 files.");
        if ((hasCliff || hasWater || hasBuilding || hasLava || hasSloped) && version == 0)
            throw new NodeConfigurationException(this, "Version 0 files store no cell data: remove the cell flag inputs.");

        if (hasNormal && (normal!.GetLength(0) != rows || normal.GetLength(1) != cols))
            throw new NodeConfigurationException(this, $"'normal' grid {normal.GetLength(1)}x{normal.GetLength(0)} does not match the height grid {cols}x{rows}.");
        for (int layer = 0; layer < TerFileBase.TILE_LAYERS; layer++)
        {
            if (tileLayers[layer] is { } tile && (tile.GetLength(0) != tileRows || tile.GetLength(1) != tileCols))
                throw new NodeConfigurationException(this, $"'layer{layer}' is {tile.GetLength(1)}x{tile.GetLength(0)} clusters, but version {version} expects {tileCols}x{tileRows} (cluster size {clusterSize}). Resample the cluster map first.");
            if (uvModes[layer] is { } uv && (uv.GetLength(0) != tileRows || uv.GetLength(1) != tileCols))
                throw new NodeConfigurationException(this, $"'uvMode{layer}' is {uv.GetLength(1)}x{uv.GetLength(0)} clusters, but version {version} expects {tileCols}x{tileRows}.");
            if (symmetries[layer] is { } sym && (sym.GetLength(0) != tileRows || sym.GetLength(1) != tileCols))
                throw new NodeConfigurationException(this, $"'symmetry{layer}' is {sym.GetLength(1)}x{sym.GetLength(0)} clusters, but version {version} expects {tileCols}x{tileRows}.");
            if (scales[layer] is { } sc && (sc.GetLength(0) != tileRows || sc.GetLength(1) != tileCols))
                throw new NodeConfigurationException(this, $"'scale{layer}' is {sc.GetLength(1)}x{sc.GetLength(0)} clusters, but version {version} expects {tileCols}x{tileRows}.");
        }
        if (cliff is { } cliffGrid && (cliffGrid.GetLength(0) != rows || cliffGrid.GetLength(1) != cols))
            throw new NodeConfigurationException(this, $"'cliff' grid {cliffGrid.GetLength(1)}x{cliffGrid.GetLength(0)} does not match the height grid {cols}x{rows}.");
        if (water is { } waterGrid && (waterGrid.GetLength(0) != rows || waterGrid.GetLength(1) != cols))
            throw new NodeConfigurationException(this, $"'water' grid {waterGrid.GetLength(1)}x{waterGrid.GetLength(0)} does not match the height grid {cols}x{rows}.");
        if (building is { } buildingGrid && (buildingGrid.GetLength(0) != rows || buildingGrid.GetLength(1) != cols))
            throw new NodeConfigurationException(this, $"'building' grid {buildingGrid.GetLength(1)}x{buildingGrid.GetLength(0)} does not match the height grid {cols}x{rows}.");
        if (lava is { } lavaGrid && (lavaGrid.GetLength(0) != rows || lavaGrid.GetLength(1) != cols))
            throw new NodeConfigurationException(this, $"'lava' grid {lavaGrid.GetLength(1)}x{lavaGrid.GetLength(0)} does not match the height grid {cols}x{rows}.");
        if (sloped is { } slopedGrid && (slopedGrid.GetLength(0) != rows || slopedGrid.GetLength(1) != cols))
            throw new NodeConfigurationException(this, $"'sloped' grid {slopedGrid.GetLength(1)}x{slopedGrid.GetLength(0)} does not match the height grid {cols}x{rows}.");
        if (hasColor && (color!.Cols != cols || color.Rows != rows))
            throw new NodeConfigurationException(this, $"'color' map {color.Cols}x{color.Rows} does not match the height grid {cols}x{rows}.");
        if (hasAlpha1 && (alpha1!.GetLength(0) != rows || alpha1.GetLength(1) != cols))
            throw new NodeConfigurationException(this, $"'alpha1' grid {alpha1.GetLength(1)}x{alpha1.GetLength(0)} does not match the height grid {cols}x{rows}.");
        if (hasAlpha2 && (alpha2!.GetLength(0) != rows || alpha2.GetLength(1) != cols))
            throw new NodeConfigurationException(this, $"'alpha2' grid {alpha2.GetLength(1)}x{alpha2.GetLength(0)} does not match the height grid {cols}x{rows}.");
        if (hasAlpha3 && (alpha3!.GetLength(0) != rows || alpha3.GetLength(1) != cols))
            throw new NodeConfigurationException(this, $"'alpha3' grid {alpha3.GetLength(1)}x{alpha3.GetLength(0)} does not match the height grid {cols}x{rows}.");

        if (rows % clusterSize != 0 || cols % clusterSize != 0 || (version == 0 && rows != cols))
            throw new NodeConfigurationException(this, "TER dimensions must be whole clusters. V0 maps must be square.");
        byte[]? original = ctx.TryGetInput<ISavable>("template", out var source) ? source.ToBytes() : null;
        var template = original == null ? null : TerFileBase.Read(original);
        if (template != null && (template.Version != version || template.Width != cols || template.Height != rows)) template = null;
        if (template == null && (rows > short.MaxValue || cols > short.MaxValue))
            throw new NodeConfigurationException(this, "New map dimensions exceed signed TER bounds.");
        TerFileBase ter = template ?? (isBz2
            ? new BZ2TerFile((uint)version, 0, 0, (short)cols, (short)rows)
            : new BZCCTerFile((uint)version, 0, 0, (short)cols, (short)rows));

        var writeTask = Task.Run(() =>
        {
            cancellation.ThrowIfCancellationRequested();
            var baseline = template?.WriteToBytes();
            if (ter is BZ2TerFile bz2)
            {
                CopyUnflip(h16!, bz2.HeightMap);
                if (hasNormal) CopyUnflip(normal!, bz2.NormalMap);
            }
            else if (ter is BZCCTerFile bzcc)
            {
                CopyUnflip(h32!, bzcc.HeightMap);
            }
            // Tile indices -> per-cluster info words (v0-2 stores them as nibbles in the legacy
            // tile block; v3+ writes the word). Keep visibility, owner and build bits when a matching template exists.
            for (int y = 0; y < tileRows; y++)
                for (int x = 0; x < tileCols; x++)
                {
                    uint word = ter.Info[tileRows - 1 - y, x];
                    for (int layer = 0; layer < tileLayers.Length; layer++)
                    {
                        if (tileLayers[layer] is not { } tile) continue;
                        int shift = 4 * layer;
                        word = (word & ~(0xfu << shift)) | ((uint)tile[y,x] << shift);
                    }
                    ter.Info[tileRows - 1 - y, x] = word;
                }
            if (hasColor)
            {
                for (int y = 0; y < rows; y++)
                    for (int x = 0; x < cols; x++)
                        ter.ColorMap[rows - 1 - y, x] = new Color24(color![y, x].X, color[y, x].Y, color[y, x].Z);
            }
            else if (template == null)
            {
                // A fresh TerFileBase has null Color24 elements; the writer dereferences them, so default to black.
                var black = new Color24(0, 0, 0);
                for (int y = 0; y < rows; y++)
                    for (int x = 0; x < cols; x++)
                        ter.ColorMap[rows - 1 - y, x] = black;
            }
            if (hasAlpha1) CopyUnflip(alpha1!, ter.Alpha[0]);
            if (hasAlpha2) CopyUnflip(alpha2!, ter.Alpha[1]);
            if (hasAlpha3) CopyUnflip(alpha3!, ter.Alpha[2]);
            // Only replace explicitly supplied bits. An unassigned input keeps its template value.
            if (hasCliff || hasWater || hasBuilding || hasLava || hasSloped)
            {
                var mask = (hasCliff ? CellType.Cliff : 0) | (hasWater ? CellType.Water : 0)
                    | (hasBuilding ? CellType.Building : 0) | (hasLava ? CellType.Lava : 0)
                    | (hasSloped ? CellType.Sloped : 0);
                for (int y = 0; y < rows; y++)
                    for (int x = 0; x < cols; x++)
                    {
                        byte cellValue = (byte)(ter.Cell[rows - 1 - y, x] & ~mask);
                        if (hasCliff && cliff![y, x]) cellValue |= (byte)CellType.Cliff;
                        if (hasWater && water![y, x]) cellValue |= (byte)CellType.Water;
                        if (hasBuilding && building![y, x]) cellValue |= (byte)CellType.Building;
                        if (hasLava && lava![y, x]) cellValue |= (byte)CellType.Lava;
                        if (hasSloped && sloped![y, x]) cellValue |= (byte)CellType.Sloped;
                        ter.Cell[rows - 1 - y, x] = (CellType)cellValue;
                    }
            }

            // Layer config (v6) -> per-cluster MMRRRTTT byte decoded from the enum maps.
            for (int layer = 0; layer < TerFileBase.TILE_LAYERS; layer++)
            {
                if (uvModes[layer] is null && symmetries[layer] is null && scales[layer] is null)
                    continue;
                for (int y = 0; y < tileRows; y++)
                    for (int x = 0; x < tileCols; x++)
                    {
                        byte config = ter.LayerConfig[layer][tileRows - 1 - y, x];
                        if (uvModes[layer] is { } uv) config = (byte)((config & 0x3f) | ((byte)uv[y, x] << 6));
                        if (symmetries[layer] is { } sym) config = (byte)((config & 0xc7) | ((byte)sym[y, x] << 3));
                        if (scales[layer] is { } sc) config = (byte)((config & 0xf8) | (byte)sc[y, x]);
                        ter.LayerConfig[layer][tileRows - 1 - y, x] = config;
                    }
            }
            return baseline == null ? ter.WriteToBytes() : Preserve(ter, original!, baseline);
        }, cancellation);

        return CompleteAsync(writeTask, version);
    }

    private static byte[] Preserve(TerFileBase ter, byte[] original, byte[] baseline)
    {
        var bytes = ter.WriteToBytes();
        if (bytes.AsSpan().SequenceEqual(baseline)) return (byte[])original.Clone();
        if (ter.Version < 3)
        {
            // Legacy clusters have fixed offsets. Keep unused alpha, build bytes, high tile
            // nibbles and untouched duplicate edge samples exactly as supplied.
            int start = ter.Version == 0 ? 0 : 16;
            int stride = ter.Version switch { 0 => 254, 1 => 279, _ => 280 };
            if (bytes.Length != original.Length) throw new InvalidDataException("Unexpected legacy TER length.");
            for (int i = start; i < bytes.Length; i++)
            {
                int offset = (i-start) % stride;
                if (offset is >= 250 and <= 253) bytes[i] |= (byte)(original[i] & 0xf0);
                else if (offset < 50)
                {
                    int pair = i - (offset & 1);
                    if (bytes.AsSpan(pair,2).SequenceEqual(baseline.AsSpan(pair,2)))
                        original.AsSpan(pair,2).CopyTo(bytes.AsSpan(pair,2));
                    i++;
                }
                else if (baseline[i] == bytes[i]) bytes[i] = original[i];
            }
        }
        return bytes;
    }

    private static async ValueTask<IReadOnlyDictionary<string, object?>> CompleteAsync(Task<byte[]> writeTask, int version)
    {
        var bytes = await writeTask.ConfigureAwait(false);
        return new Dictionary<string, object?>(StringComparer.Ordinal) { ["data"] = new TerContent(bytes, version) };
    }

    private static void Copy<T>(T[,] source, T[,] destination)
    {
        int rows = source.GetLength(0), cols = source.GetLength(1);
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
                destination[y, x] = source[y, x];
    }

    /// <summary>
    /// Copies <paramref name="source"/> (top-first, StrataGraph orientation) into
    /// <paramref name="destination"/> with the Y axis un-flipped, so a TER file receives rows in
    /// its native order.  The inverse of <see cref="Transformed2D{T}.FlipY"/>.
    /// </summary>
    private static void CopyUnflip<T>(T[,] source, T[,] destination)
    {
        int rows = source.GetLength(0), cols = source.GetLength(1);
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
                destination[rows - 1 - y, x] = source[y, x];
    }

}

/// <summary>The "battlezone.ter.serialize" node type: graph data in, a savable .TER file (BZ2 or BZCC) out.</summary>
[NodeExport]
public sealed class TerSerializeNodeType : NodeType
{
    public TerSerializeNodeType() : base("battlezone.ter.serialize") { }

    public override string Name => "BZ2/BZCC TER Serialize";
    public override string? Description => "Serializes a BZ2 (v0-3) or BZCC (v4-6) .TER file's content into a savable value — connect it to a Save File node to write it to disk.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        new PortSpec("height16", typeof(Int16[,]), "BZ2 vertex heights (required for BZ2 output)."),
        new PortSpec("height32", typeof(float[,]), "BZCC vertex heights (required for BZCC output)."),
        new PortSpec("normal", typeof(byte[,]), "BZ2 vertex normals (optional)."),
        new PortSpec("layer0", typeof(UInt4[,]), "Tile indices for layer 0 (cluster space, optional)."),
        new PortSpec("layer1", typeof(UInt4[,]), "Tile indices for layer 1 (cluster space, optional)."),
        new PortSpec("layer2", typeof(UInt4[,]), "Tile indices for layer 2 (cluster space, optional)."),
        new PortSpec("layer3", typeof(UInt4[,]), "Tile indices for layer 3 (cluster space, optional)."),
        new PortSpec("color", typeof(IPlugField2D<Vector3D<byte>>), "Vertex colors (optional)."),
        new PortSpec("alpha1", typeof(byte[,]), "Alpha of tile layer 1 (UInt8[,], optional)."),
        new PortSpec("alpha2", typeof(byte[,]), "Alpha of tile layer 2 (UInt8[,], optional)."),
        new PortSpec("alpha3", typeof(byte[,]), "Alpha of tile layer 3 (UInt8[,], optional)."),
        new PortSpec("cliff", typeof(bool[,]), "Cells flagged as cliff (optional)."),
        new PortSpec("water", typeof(bool[,]), "Cells flagged as water (optional)."),
        new PortSpec("building", typeof(bool[,]), "Cells flagged as building (optional)."),
        new PortSpec("lava", typeof(bool[,]), "Cells flagged as lava (optional)."),
        new PortSpec("sloped", typeof(bool[,]), "Cells flagged as sloped (optional)."),
        new PortSpec("uvMode0", typeof(UVMode[,]), "UV mode of layer 0 (v6 only; cluster space)."),
        new PortSpec("uvMode1", typeof(UVMode[,]), "UV mode of layer 1 (v6 only; cluster space)."),
        new PortSpec("uvMode2", typeof(UVMode[,]), "UV mode of layer 2 (v6 only; cluster space)."),
        new PortSpec("uvMode3", typeof(UVMode[,]), "UV mode of layer 3 (v6 only; cluster space)."),
        new PortSpec("symmetry0", typeof(TileSymmetry[,]), "Orientation of layer 0 (v6 only; cluster space)."),
        new PortSpec("symmetry1", typeof(TileSymmetry[,]), "Orientation of layer 1 (v6 only; cluster space)."),
        new PortSpec("symmetry2", typeof(TileSymmetry[,]), "Orientation of layer 2 (v6 only; cluster space)."),
        new PortSpec("symmetry3", typeof(TileSymmetry[,]), "Orientation of layer 3 (v6 only; cluster space)."),
        new PortSpec("scale0", typeof(TileScale[,]), "Tiling scale of layer 0 (v6 only; cluster space)."),
        new PortSpec("scale1", typeof(TileScale[,]), "Tiling scale of layer 1 (v6 only; cluster space)."),
        new PortSpec("scale2", typeof(TileScale[,]), "Tiling scale of layer 2 (v6 only; cluster space)."),
        new PortSpec("scale3", typeof(TileScale[,]), "Tiling scale of layer 3 (v6 only; cluster space)."),
        new PortSpec("template", typeof(ISavable), "Optional original TER with matching dimensions and version."),
        new PortSpec("version", typeof(int), 3, new NumberEditor(), "TER version: 0-3 = BZ2, 4-6 = BZCC."),
    };

    public override IReadOnlyList<PortSpec> Outputs { get; } = new[]
    {
        new PortSpec("data", typeof(ISavable), "The serialized .TER content (a savable value — feed it to a Save File node)."),
    };

    public override Node Create() => new TerSerializeNode(this);
}
