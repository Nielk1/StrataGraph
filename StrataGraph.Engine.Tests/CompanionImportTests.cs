using System.Text;
using Bz2SkyFile;
using Bz2WatFile;
using Bz2ZoneFile;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// Exercises the BZMapTools companion-format import nodes (WAT, SKY, zone files) through the graph
/// evaluator, mirroring the way <see cref="TerImportExportTests"/> drives the TER import node.
/// </summary>
public class CompanionImportTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("bzcompanion-tests-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { /* best effort */ }
    }

    private static uint FourC(char a, char b, char c, char d) =>
        (uint)a | ((uint)b << 8) | ((uint)c << 16) | ((uint)d << 24);

    private static byte[] Chunk(uint type, byte[] payload)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.Default, leaveOpen: true);
        w.Write(type);
        w.Write(payload.Length);
        w.Write(payload);
        return ms.ToArray();
    }

    private static byte[] BuildSkyInfoPayload()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.Default, leaveOpen: true);
        w.Write(0.25f); w.Write(0.5f); w.Write(0.75f); w.Write(1f); // fogColor
        w.Write(100f); w.Write(200f); w.Write(1000f);                 // FogStart/End/VisibilityRange
        w.Write(0f); w.Write(0f); w.Write(0f); w.Write(0f);            // sun scalars
        w.Write(1f); w.Write(1f); w.Write(1f); w.Write(1f);            // SunColor
        w.Write(1f); w.Write(1f); w.Write(1f); w.Write(1f);            // AmbientColor
        w.Write(2);                                                     // SkyType
        w.Write(0f);                                                        // SkyHeight
        w.Write(new byte[32]);                                           // SkyTextureName
        w.Write(new byte[4]);                                              // SkyColor
        w.Write(0);                                                            // SkyModulate
        w.Write(new byte[32]);                                           // SunTextureName
        w.Write(0f); w.Write(0f);                                           // USpeed, VSpeed
        w.Write(0f);                                                        // TileSize
        w.Write(0x23);                                                       // SkyFlags
        w.Write(0f); w.Write(0f);                                           // PlanetDistance, PlanetAzim
        w.Write(0.5f);                                                       // FogBreak
        w.Write(0f); w.Write(0f); w.Write(0f);                           // SunSize, SunDistance, FloatDummy
        w.Write(0); w.Write(0); w.Write(0); w.Write(0);                   // IntDummy
        return ms.ToArray();
    }

    private static byte[] BuildWat()
    {
        var wat = new WatFile { GridMinX = 0, GridMinZ = 0, GridMaxX = 4, GridMaxZ = 3 };
        wat.Layers[0].LayerHeight = 12.5f;
        wat.Layers[0].LayerDamage = 3f;
        wat.Layers[0].WaterTexture = Encoding.UTF8.GetBytes("water1");
        wat.Layers[0].WaterDir = 2;
        wat.Layers[0].WaterRepeat = 5;
        wat.Layers[0].DoReflect = true;
        wat.Layers[1].LayerHeight = -4f;
        var grid = new byte[3, 4];
        for (int z = 0; z < 3; z++) for (int x = 0; x < 4; x++) grid[z, x] = (byte)((z * 4 + x) % 3);
        wat.WaterIndex = grid;
        return wat.ToBytes();
    }

    private static byte[] BuildSky()
    {
        using var ms = new MemoryStream();
        Append(ms, Chunk(FourC('S', 'K', 'Y', '_'), BitConverter.GetBytes(SkyFile.CurrentVersion)));
        Append(ms, Chunk(FourC('S', 'K', 'Y', '1'), BuildSkyInfoPayload()));
        Append(ms, Chunk(FourC('F', 'L', 'A', 'G'), BitConverter.GetBytes(0x23)));
        return ms.ToArray();
    }

    private static void Append(MemoryStream ms, byte[] data) => ms.Write(data, 0, data.Length);

    private (Graph graph, Node import) MakeGraph(string nodeTypeId, string path, params (string Name, object Value)[] extra)
    {
        var graph = new Graph();
        var import = graph.AddNode(StandardNodes.Create()[nodeTypeId].Create());
        import.SetValue("path", path);
        foreach (var (name, value) in extra) import.SetValue(name, value);
        return (graph, import);
    }

    // ---- WAT -----------------------------------------------------------------------------

    [Fact]
    public async Task WatImport_ExposesLayersAndIndexGrid()
    {
        var path = Path.Combine(_tempDir, "map.wat");
        File.WriteAllBytes(path, BuildWat());

        var (graph, import) = MakeGraph("battlezone.wat.import", path);
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(WatFile.CurrentVersion, await evaluator.PullAsync<int>(import.Output<int>("version")));
        Assert.Equal(4, await evaluator.PullAsync<int>(import.Output<int>("width")));
        Assert.Equal(3, await evaluator.PullAsync<int>(import.Output<int>("height")));
        Assert.Equal(12.5f, await evaluator.PullAsync<float>(import.Output<float>("layerHeight0")));
        Assert.Equal(3f, await evaluator.PullAsync<float>(import.Output<float>("layerDamage0")));
        Assert.Equal("water1", await evaluator.PullAsync<string>(import.Output<string>("waterTexture0")));
        Assert.Equal(2, await evaluator.PullAsync<int>(import.Output<int>("waterDir0")));
        Assert.True(await evaluator.PullAsync<bool>(import.Output<bool>("doReflect0")));
        Assert.Equal(-4f, await evaluator.PullAsync<float>(import.Output<float>("layerHeight1")));

        var index = await evaluator.PullAsync<IPlugField2D<byte>>(import.Output<IPlugField2D<byte>>("waterIndex"));
        Assert.NotNull(index);
        Assert.Equal(3, index!.Rows);
        Assert.Equal(4, index.Cols);
        Assert.Equal((byte)0, index[0, 0]);
    }

    [Fact]
    public async Task WatImport_FileNotFound_Throws()
    {
        var missing = Path.Combine(_tempDir, "nope.wat");
        var (graph, import) = MakeGraph("battlezone.wat.import", missing);
        var ex = await Record.ExceptionAsync(async () =>
            await new GraphEvaluator(graph).PullAsync<int>(import.Output<int>("version")));
        Assert.IsType<NodeConfigurationException>(ex);
    }

    // ---- SKY ---------------------------------------------------------------------------------

    [Fact]
    public async Task SkyImport_ExposesInfoAndFlags()
    {
        var path = Path.Combine(_tempDir, "map.sky");
        File.WriteAllBytes(path, BuildSky());

        var (graph, import) = MakeGraph("battlezone.sky.import", path);
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(SkyFile.CurrentVersion, await evaluator.PullAsync<int>(import.Output<int>("version")));
        Assert.Equal(0x23, await evaluator.PullAsync<int>(import.Output<int>("skyFlags")));
        Assert.Equal(100f, await evaluator.PullAsync<float>(import.Output<float>("fogStart")));
        Assert.Equal(200f, await evaluator.PullAsync<float>(import.Output<float>("fogEnd")));
        Assert.Equal(1000f, await evaluator.PullAsync<float>(import.Output<float>("visibilityRange")));
        Assert.Equal(2, await evaluator.PullAsync<int>(import.Output<int>("skyType")));
        Assert.Equal(3, await evaluator.PullAsync<int>(import.Output<int>("chunkCount")));
    }

    [Fact]
    public async Task SkyImport_FileNotFound_Throws()
    {
        var missing = Path.Combine(_tempDir, "nope.sky");
        var (graph, import) = MakeGraph("battlezone.sky.import", missing);
        var ex = await Record.ExceptionAsync(async () =>
            await new GraphEvaluator(graph).PullAsync<int>(import.Output<int>("version")));
        Assert.IsType<NodeConfigurationException>(ex);
    }

    // ---- Zone files (HGT / HG2 / MAT / LGT) --------------------------------------------------

    [Fact]
    public async Task HgtImport_ExposesZoneStack()
    {
        const int edge = ZoneFile<ushort>.Bz1ZoneEdge; // 128
        var samples = new ushort[edge, edge];
        for (int y = 0; y < edge; y++) for (int x = 0; x < edge; x++) samples[y, x] = (ushort)(x + y);
        var path = Path.Combine(_tempDir, "map.hgt");
        File.WriteAllBytes(path, ZoneFile<ushort>.WriteUShortZones(samples));

        var (graph, import) = MakeGraph("battlezone.zone.hgt.import", path, ("zoneCols", 1), ("zoneRows", 1));
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(edge, await evaluator.PullAsync<int>(import.Output<int>("width")));
        Assert.Equal(edge, await evaluator.PullAsync<int>(import.Output<int>("height")));
        Assert.Equal(1, await evaluator.PullAsync<int>(import.Output<int>("numZones")));
        var stack = evaluator.TryGetOutput(import, "stack") as IPlugField3D<ushort>;
        Assert.NotNull(stack);
        Assert.Equal(1, stack!.D0);
        Assert.Equal(edge, stack.D1);
        Assert.Equal(edge, stack.D2);
        Assert.Equal((ushort)0, stack[0, 0, 0]);
        Assert.Equal((ushort)(edge - 1 + edge - 1), stack[0, edge - 1, edge - 1]);
    }

    [Fact]
    public async Task Hg2Import_ExposesHeaderAndZoneStack()
    {
        var file = new Hg2File();
        file.Header.StructureVersion = 1;
        file.Header.ZoneBits = 7;
        file.Header.MapWidth = 2;
        file.Header.MapDepth = 1;
        file.Header.MapVersion = 10;
        int edge = 1 << 7;
        var samples = new ushort[edge, edge * 2];
        for (int y = 0; y < edge; y++) for (int x = 0; x < edge * 2; x++) samples[y, x] = (ushort)(x ^ y);
        file.Samples = samples;

        var path = Path.Combine(_tempDir, "map.hg2");
        File.WriteAllBytes(path, file.ToBytes());

        var (graph, import) = MakeGraph("battlezone.zone.hg2.import", path);
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(edge * 2, await evaluator.PullAsync<int>(import.Output<int>("width")));
        Assert.Equal(edge, await evaluator.PullAsync<int>(import.Output<int>("height")));
        Assert.Equal(7, await evaluator.PullAsync<int>(import.Output<int>("zoneBits")));
        Assert.Equal(2, await evaluator.PullAsync<int>(import.Output<int>("zoneCols")));
        Assert.Equal(1, await evaluator.PullAsync<int>(import.Output<int>("zoneRows")));
        Assert.Equal(10, await evaluator.PullAsync<int>(import.Output<int>("mapVersion")));
        var stack = evaluator.TryGetOutput(import, "stack") as IPlugField3D<ushort>;
        Assert.NotNull(stack);
        Assert.Equal(2, stack!.D0); // 2 zones east-west
        Assert.Equal(edge, stack.D1);
        Assert.Equal(edge, stack.D2);
    }

    [Fact]
    public async Task MatImport_ExposesDecomposedBitfields()
    {
        const int edge = ZoneFile<ushort>.Bz1MaterialEdge; // 64
        // Encode a known material index: Base=1 (bits 12-15), Next=2 (bits 8-11), Var=3, Cap=1, Flip=1, Rot=2.
        ushort raw = (ushort)((1 << 12) | (2 << 8) | (1 << 7) | (1 << 6) | (2 << 4) | 3);
        var samples = new ushort[edge, edge];
        for (int y = 0; y < edge; y++) for (int x = 0; x < edge; x++) samples[y, x] = raw;
        var path = Path.Combine(_tempDir, "map.mat");
        File.WriteAllBytes(path, ZoneFile<ushort>.WriteUShortZones(samples));

        var (graph, import) = MakeGraph("battlezone.zone.mat.import", path, ("zoneCols", 1), ("zoneRows", 1));
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(edge, await evaluator.PullAsync<int>(import.Output<int>("width")));
        Assert.Equal(edge, await evaluator.PullAsync<int>(import.Output<int>("height")));
        var stack = evaluator.TryGetOutput(import, "stack") as IPlugField3D<ushort>;
        Assert.NotNull(stack);
        Assert.Equal(raw, stack![0, 0, 0]);
        // The five decomposition outputs must each reflect the encoded bitfields.
        Assert.Equal(1, (int)(evaluator.TryGetOutput(import, "base") as IPlugField3D<int>)![0, 0, 0]);
        Assert.Equal(2, (int)(evaluator.TryGetOutput(import, "next") as IPlugField3D<int>)![0, 0, 0]);
        Assert.Equal(3, (int)(evaluator.TryGetOutput(import, "variant") as IPlugField3D<int>)![0, 0, 0]);
        Assert.True((bool)(evaluator.TryGetOutput(import, "cap") as IPlugField3D<bool>)![0, 0, 0]);
        // Rot=2, Flip=1 → MirrorRotate180.
        Assert.Equal(TileSymmetry.MirrorRotate180, (evaluator.TryGetOutput(import, "symmetry") as IPlugField3D<TileSymmetry>)![0, 0, 0]);
    }

    [Fact]
    public async Task LgtImport_ExposesZoneStack()
    {
        const int cols = 40, rows = 30, edge = 10;
        var samples = new byte[rows, cols];
        for (int y = 0; y < rows; y++) for (int x = 0; x < cols; x++) samples[y, x] = (byte)((x * 7 + y * 3) & 0xFF);
        var path = Path.Combine(_tempDir, "map.lgt");
        File.WriteAllBytes(path, ZoneFile<byte>.WriteByteGrid(samples));

        // The LGT grid is zoneRows × zoneCols of zoneEdge×zoneEdge zones; 40×30 = 4×3 zones of 10×10.
        var (graph, import) = MakeGraph("battlezone.zone.lgt.import", path, ("zoneEdge", edge), ("zoneCols", cols / edge), ("zoneRows", rows / edge));
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(cols, await evaluator.PullAsync<int>(import.Output<int>("width")));
        Assert.Equal(rows, await evaluator.PullAsync<int>(import.Output<int>("height")));
        var stack = evaluator.TryGetOutput(import, "stack") as IPlugField3D<byte>;
        Assert.NotNull(stack);
        Assert.Equal((cols / edge) * (rows / edge), stack!.D0);
        Assert.Equal(edge, stack.D1);
        Assert.Equal(edge, stack.D2);
        Assert.Equal(samples[0, 0], stack[0, 0, 0]);
    }
    // ---- Zone layout (unstack / heuristic) ------------------------------------------------------

    [Fact]
    public async Task ZoneUnstack_CollapsesStackToGrid()
    {
        // The HGT format uses a fixed 128 edge, so a 2×1 zone grid is a 256×128 sample grid.
        const int edge = ZoneFile<ushort>.Bz1ZoneEdge; // 128
        const int zoneCols = 2, zoneRows = 1;
        var samples = new ushort[zoneRows * edge, zoneCols * edge];
        for (int y = 0; y < zoneRows * edge; y++) for (int x = 0; x < zoneCols * edge; x++) samples[y, x] = (ushort)(y * zoneCols * edge + x);
        var path = Path.Combine(_tempDir, "unstack.hgt");
        File.WriteAllBytes(path, ZoneFile<ushort>.WriteUShortZones(samples));

        var graph = new Graph();
        var import = graph.AddNode(StandardNodes.Create()["battlezone.zone.hgt.import"].Create());
        import.SetValue("path", path);
        import.SetValue("zoneCols", zoneCols);
        import.SetValue("zoneRows", zoneRows);
        var unstack = graph.AddNode(StandardNodes.Create()["battlezone.zone.unstack"].Create());
        unstack.SetValue("zoneCols", zoneCols);
        unstack.SetValue("zoneRows", zoneRows);
        graph.Connect(import.Output<IPlugField3D<ushort>>("stack"), unstack.Input<IPlugField3D<ushort>>("stack"));

        var evaluator = new GraphEvaluator(graph);
        Assert.Equal(zoneCols * edge, await evaluator.PullAsync<int>(unstack.Output<int>("width")));
        Assert.Equal(zoneRows * edge, await evaluator.PullAsync<int>(unstack.Output<int>("height")));
        var grid = evaluator.TryGetOutput(unstack, "grid") as IPlugField2D<ushort>;
        Assert.NotNull(grid);
        Assert.Equal(zoneRows * edge, grid!.Rows);
        Assert.Equal(zoneCols * edge, grid.Cols);
        // samples[y, x] = y * (zoneCols*edge) + x (row-major); the flat run is split into edge×edge zones.
        // grid[0, 0] is the first sample (zone 0, y=0, x=0 → 0); the last sample of the grid is
        // samples[zoneRows*edge - 1, zoneCols*edge - 1] = (zoneRows*edge - 1) * (zoneCols*edge) + (zoneCols*edge - 1).
        Assert.Equal((ushort)0, grid[0, 0]);
        Assert.Equal((ushort)((zoneRows * edge - 1) * (zoneCols * edge) + (zoneCols * edge - 1)), grid[zoneRows * edge - 1, zoneCols * edge - 1]);
    }

    [Fact]
    public async Task ZoneHeuristic_InfersZoneGrid()
    {
        // The HGT format uses a fixed 128 edge, so a 2×3 zone grid is a 384×256 sample grid (6 zones).
        const int edge = ZoneFile<ushort>.Bz1ZoneEdge; // 128
        const int zoneCols = 2, zoneRows = 3;
        var samples = new ushort[zoneRows * edge, zoneCols * edge];
        for (int y = 0; y < zoneRows * edge; y++) for (int x = 0; x < zoneCols * edge; x++) samples[y, x] = (ushort)(x + y);
        var path = Path.Combine(_tempDir, "heuristic.hgt");
        File.WriteAllBytes(path, ZoneFile<ushort>.WriteUShortZones(samples));

        var graph = new Graph();
        var import = graph.AddNode(StandardNodes.Create()["battlezone.zone.hgt.import"].Create());
        import.SetValue("path", path);
        import.SetValue("zoneCols", zoneCols);
        import.SetValue("zoneRows", zoneRows);
        var heuristic = graph.AddNode(StandardNodes.Create()["battlezone.zone.heuristic"].Create());
        heuristic.SetValue("zoneEdge", edge);
        heuristic.SetValue("sampleKind", "height");
        graph.Connect(import.Output<IPlugField3D<ushort>>("stack"), heuristic.Input<IPlugField3D<ushort>>("stack"));

        var evaluator = new GraphEvaluator(graph);
        var cols = await evaluator.PullAsync<int>(heuristic.Output<int>("zoneCols"));
        var rows = await evaluator.PullAsync<int>(heuristic.Output<int>("zoneRows"));
        // The arrangement is unique up to transposition; the product must equal the zone count.
        Assert.Equal(zoneCols * zoneRows, cols * rows);
    }

    // ---- BZ1/BZ98R TRN import (Bz1TrnFile.Trn1File) ------------------------------------------------------

    [Fact]
    public async Task Trn1Import_ExposesLayerAndSizeKeys()
    {
        var trn = new Bz1TrnFile.Trn1File();
        trn.SetLayer(0, new Bz1TrnFile.Trn1File.TerrainLayer(100, 200, 10, 30, 3));
        trn.Set("Size", "MinX", 10);
        trn.Set("Size", "MinZ", 20);
        trn.Set("Size", "Width", 1280);
        trn.Set("Size", "Depth", 640);
        trn.Set("Size", "Height", 12.5f);
        var path = Path.Combine(_tempDir, "mission.trn");
        trn.Write(path);

        var (graph, import) = MakeGraph("battlezone.trn1.import", path);
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(100, await evaluator.PullAsync<int>(import.Output<int>("Layer0/ElevationStart")));
        Assert.Equal(200, await evaluator.PullAsync<int>(import.Output<int>("Layer0/ElevationEnd")));
        Assert.Equal(3, await evaluator.PullAsync<int>(import.Output<int>("Layer0/Material")));
        Assert.Equal(10, await evaluator.PullAsync<int>(import.Output<int>("Size/MinX")));
        Assert.Equal(20, await evaluator.PullAsync<int>(import.Output<int>("Size/MinZ")));
        Assert.Equal(1280, await evaluator.PullAsync<int>(import.Output<int>("Size/Width")));
        Assert.Equal(640, await evaluator.PullAsync<int>(import.Output<int>("Size/Depth")));
        Assert.Equal(12.5f, await evaluator.PullAsync<float>(import.Output<float>("Size/Height")));
    }

    // ---- BZ2/BZCC TRN import (Bz2TrnFile.Trn2File) --------------------------------------------------------

    [Fact]
    public async Task Trn2Import_ExposesSizeKeys()
    {
        var trn = new Bz2TrnFile.Trn2File();
        trn.SizeWidth = 2048;
        trn.SizeDepth = 1024;
        trn.SizeMinX = -1024;
        trn.SizeMinZ = -512;
        trn.SizeMetersPerGrid = 4.0f;
        trn.SizeHeightGranularity = 0.25f;
        var path = Path.Combine(_tempDir, "mission-bz2.trn");
        trn.Write(path);

        var (graph, import) = MakeGraph("battlezone.trn2.import", path);
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(4.0f, await evaluator.PullAsync<float>(import.Output<float>("Size/MetersPerGrid")));
        Assert.Equal(0.25f, await evaluator.PullAsync<float>(import.Output<float>("Size/HeightGranularity")));
    }
}