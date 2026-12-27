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
    public async Task ZoneImport_Hgt_ExposesSamples()
    {
        const int edge = ZoneFile<ushort>.Bz1ZoneEdge; // 128
        var samples = new ushort[edge, edge];
        for (int y = 0; y < edge; y++) for (int x = 0; x < edge; x++) samples[y, x] = (ushort)(x + y);
        var path = Path.Combine(_tempDir, "map.hgt");
        File.WriteAllBytes(path, ZoneFile<ushort>.WriteUShortZones(samples));

        var (graph, import) = MakeGraph("battlezone.zone.import", path, ("format", "hgt"), ("zoneCols", 1), ("zoneRows", 1));
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(edge, await evaluator.PullAsync<int>(import.Output<int>("width")));
        Assert.Equal(edge, await evaluator.PullAsync<int>(import.Output<int>("height")));
        var field = evaluator.TryGetOutput(import, "samples") as IPlugField2D<ushort>;
        Assert.NotNull(field);
        Assert.Equal(edge, field!.Rows);
        Assert.Equal(edge, field.Cols);
        Assert.Equal((ushort)0, field[0, 0]);
        Assert.Equal((ushort)(edge - 1 + edge - 1), field[edge - 1, edge - 1]);
    }

    [Fact]
    public async Task ZoneImport_Hg2_ExposesHeaderAndSamples()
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

        var (graph, import) = MakeGraph("battlezone.zone.import", path, ("format", "hg2"));
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(edge * 2, await evaluator.PullAsync<int>(import.Output<int>("width")));
        Assert.Equal(edge, await evaluator.PullAsync<int>(import.Output<int>("height")));
        Assert.Equal(7, await evaluator.PullAsync<int>(import.Output<int>("zoneBits")));
        Assert.Equal(2, await evaluator.PullAsync<int>(import.Output<int>("zoneCols")));
        Assert.Equal(1, await evaluator.PullAsync<int>(import.Output<int>("zoneRows")));
        Assert.Equal(10, await evaluator.PullAsync<int>(import.Output<int>("mapVersion")));
    }

    [Fact]
    public async Task ZoneImport_Mat_ExposesSamples()
    {
        const int edge = ZoneFile<ushort>.Bz1MaterialEdge; // 64
        var samples = new ushort[edge, edge];
        for (int y = 0; y < edge; y++) for (int x = 0; x < edge; x++) samples[y, x] = (ushort)((x + y) % 8);
        var path = Path.Combine(_tempDir, "map.mat");
        File.WriteAllBytes(path, ZoneFile<ushort>.WriteUShortZones(samples));

        var (graph, import) = MakeGraph("battlezone.zone.import", path, ("format", "mat"), ("zoneCols", 1), ("zoneRows", 1));
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(edge, await evaluator.PullAsync<int>(import.Output<int>("width")));
        Assert.Equal(edge, await evaluator.PullAsync<int>(import.Output<int>("height")));
        var field = evaluator.TryGetOutput(import, "samples") as IPlugField2D<ushort>;
        Assert.NotNull(field);
        Assert.Equal((ushort)0, field![0, 0]);
    }

    [Fact]
    public async Task ZoneImport_Lgt_ExposesSamples()
    {
        const int cols = 40, rows = 30;
        var samples = new byte[rows, cols];
        for (int y = 0; y < rows; y++) for (int x = 0; x < cols; x++) samples[y, x] = (byte)((x * 7 + y * 3) & 0xFF);
        var path = Path.Combine(_tempDir, "map.lgt");
        File.WriteAllBytes(path, ZoneFile<byte>.WriteByteGrid(samples));

        var (graph, import) = MakeGraph("battlezone.zone.import", path, ("format", "lgt"), ("gridCols", cols), ("gridRows", rows));
        var evaluator = new GraphEvaluator(graph);

        Assert.Equal(cols, await evaluator.PullAsync<int>(import.Output<int>("width")));
        Assert.Equal(rows, await evaluator.PullAsync<int>(import.Output<int>("height")));
        // The 'samples' port is object-typed (it carries IPlugField2D<byte> for lgt); read it via TryGetOutput.
        var field = evaluator.TryGetOutput(import, "samples") as IPlugField2D<byte>;
        Assert.NotNull(field);
        Assert.Equal(rows, field!.Rows);
        Assert.Equal(cols, field.Cols);
    }

    [Fact]
    public async Task ZoneImport_UnknownFormat_Throws()
    {
        var path = Path.Combine(_tempDir, "map.xyz");
        File.WriteAllBytes(path, new byte[64]);
        var (graph, import) = MakeGraph("battlezone.zone.import", path, ("format", "xyz"));
        var ex = await Record.ExceptionAsync(async () =>
            await new GraphEvaluator(graph).PullAsync<int>(import.Output<int>("width")));
        Assert.IsType<NodeConfigurationException>(ex);
    }
}