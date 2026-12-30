using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Bz2TerFile;
using Xunit;

namespace StrataGraph.Engine.Tests.Battlezone;

/// <summary>
/// The BZ2 stored-normal packing (one byte per vertex = an index into the 256-entry pitch/yaw
/// table) and the nodes that convert it: Normal Decode (byte -> Float32 RGB map), Normal Encode
/// (Float32 RGB map -> byte) and Normal Generate (height map -> Float32 RGB map).
/// </summary>
[Trait("Category", "Battlezone")]
public class NormalMapTests
{
    [Fact]
    public void StoredNormalTable_MatchesTheBZ2Layout()
    {
        var t = TerrainMath.StoredNormalTable;
        Assert.Equal(256, t.Length);

        // Every entry is a unit vector pointing upward (terrain normals never dip below the horizon).
        foreach (var n in t)
        {
            double len = Math.Sqrt((double)n.X * n.X + (double)n.Y * n.Y + (double)n.Z * n.Z);
            Assert.InRange(len, 0.999, 1.001);
            Assert.True(n.Y > 0);
        }

        // Index 0: first pitch (-15π/32), yaw 0 -> (0, +sin(15π/32), +cos(15π/32)) — nearly straight up.
        double p0 = Math.PI * 15 / 32;
        Assert.InRange(t[0].X, -1e-6, 1e-6);
        Assert.InRange(t[0].Y, (float)Math.Sin(p0) - 1e-4f, (float)Math.Sin(p0) + 1e-4f);
        Assert.InRange(t[0].Z, (float)Math.Cos(p0) - 1e-4f, (float)Math.Cos(p0) + 1e-4f);

        // Index 32: start of row 1 — pitch -13π/32 and the zigzag half-step yaw offset (π/32).
        double p1 = Math.PI * 13 / 32, y1 = Math.PI / 32;
        Assert.InRange(t[32].X, (float)(Math.Sin(y1) * Math.Cos(p1)) - 1e-4f, (float)(Math.Sin(y1) * Math.Cos(p1)) + 1e-4f);
        Assert.InRange(t[32].Y, (float)Math.Sin(p1) - 1e-4f, (float)Math.Sin(p1) + 1e-4f);
        Assert.InRange(t[32].Z, (float)(Math.Cos(y1) * Math.Cos(p1)) - 1e-4f, (float)(Math.Cos(y1) * Math.Cos(p1)) + 1e-4f);
    }

    [Fact]
    public void EncodeDecode_RoundTrips_EveryStoredByte()
    {
        for (int b = 0; b < 256; b++)
        {
            var n = TerrainMath.DecodeStoredNormal((byte)b);
            Assert.Equal((byte)b, TerrainMath.EncodeStoredNormal(n.X, n.Y, n.Z));
        }
    }

    [Fact]
    public void Encode_KeepsTheDirection_WithinQuantization()
    {
        // Unnormalized inputs on purpose: the decoded direction must stay close to the input
        // (within the table's ~11°/22.5° quantization).
        (float x, float y, float z)[] directions = { (0.3f, 1.0f, 0.2f), (1f, 0.5f, 0f), (0f, 0.5f, -0.8f), (0.2f, 0.1f, 0.2f) };
        foreach (var (x, y, z) in directions)
        {
            var n = TerrainMath.DecodeStoredNormal(TerrainMath.EncodeStoredNormal(x, y, z));
            double inLen = Math.Sqrt((double)x * x + y * y + z * z);
            double dot = ((double)n.X * x + n.Y * y + n.Z * z) / inLen; // table entries are unit vectors
            Assert.InRange(dot, 0.99, 1.001);
        }
    }

    private static Node SingleMapSource(string id, string portName, object map)
        => new TestFunctionNodeType(id, null,
            new[] { new PortSpec(portName, map.GetType()) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { [portName] = map })).Create();

    [Fact]
    public async Task DecodeNode_ByteMap_BecomesRgbMap()
    {
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(SingleMapSource("test.storednormals", "stored", new byte[2, 2] { { 0, 1 }, { 32, 33 } }));
        var decode = graph.AddNode(registry["battlezone.ter.normal.decode"].Create());
        graph.Connect(source.Output<byte[,]>("stored"), decode.Input<AnyRank<byte>>("stored"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(decode);
        var normal = (Vector3D<float>[,])evaluator.TryGetOutput(decode, "normal");

        int[] indices = { 0, 1, 32, 33 };
        for (int i = 0; i < 4; i++)
        {
            var expected = TerrainMath.StoredNormalTable[indices[i]];
            int y = i / 2, x = i % 2;
            Assert.Equal(expected.X, normal![y, x].X, 5);       // R = X
            Assert.Equal(expected.Y, normal[y, x].Y, 5);        // G = Y
            Assert.Equal(expected.Z, normal[y, x].Z, 5);        // B = Z
        }
    }

    [Fact]
    public async Task EncodeNode_RgbMap_BecomesByteMap()
    {
        int[] indices = { 5, 6, 97, 98 };
        var table = TerrainMath.StoredNormalTable;
        var rgb = new float[2 * 2 * 3];
        for (int i = 0; i < 4; i++)
        {
            rgb[i * 3] = table[indices[i]].X;
            rgb[i * 3 + 1] = table[indices[i]].Y;
            rgb[i * 3 + 2] = table[indices[i]].Z;
        }
        var data = new Vector3D<float>[2, 2];
        for (int i = 0; i < 4; i++)
        {
            data[i / 2, i % 2][0] = rgb[i * 3];
            data[i / 2, i % 2][1] = rgb[i * 3 + 1];
            data[i / 2, i % 2][2] = rgb[i * 3 + 2];
        }
        var map = new PlugAdapter2D<Vector3D<float>>(data);

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(new TestFunctionNodeType("test.rgbnormals", null,
            new[] { new PortSpec("normal", typeof(IPlugField2D<Vector3D<float>>)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["normal"] = map })).Create());
        var encode = graph.AddNode(registry["battlezone.ter.normal.encode"].Create());
        graph.Connect(source.Output<IPlugField2D<Vector3D<float>>>("normal"), encode.Input<AnyRank<Vector3D<float>>>("normal"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(encode);
        var stored = (IPlugField2D<byte>)evaluator.TryGetOutput(encode, "stored");
        for (int i = 0; i < 4; i++)
            Assert.Equal(indices[i], stored![i / 2, i % 2]);
    }

    [Fact]
    public async Task DecodeThenEncode_Chain_RoundTrips_EachStoredByte()
    {
        // byte -> normal (decode) -> byte (encode): the decode's T[*] output feeds the encode's T[*] input
        // directly. This is the AnyRank-to-AnyRank chain — the encode reads its input raw (object), so the
        // decode's array value must flow through un-coerced (the coercion fix). Every stored byte round-trips.
        var stored = new byte[,] { { 5, 6 }, { 97, 98 } };
        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(SingleMapSource("test.chainstored", "stored", stored));
        var decode = graph.AddNode(registry["battlezone.ter.normal.decode"].Create());
        var encode = graph.AddNode(registry["battlezone.ter.normal.encode"].Create());
        graph.Connect(source.Output<byte[,]>("stored"), decode.Input<AnyRank<byte>>("stored"));
        graph.Connect(decode.Output<AnyRank<Vector3D<float>>>("normal"), encode.Input<AnyRank<Vector3D<float>>>("normal"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(encode);
        var result = (byte[,])evaluator.TryGetOutput(encode, "stored");
        Assert.Equal(stored, result);
    }

    [Fact]
    public async Task GenerateNode_FlatMap_IsStraightUp()
    {
        var flat = new float[4, 4];
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
                flat[y, x] = 100f;

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(SingleMapSource("test.flatheights", "height", flat));
        var gen = graph.AddNode(registry["battlezone.ter.normal.generate"].Create());
        graph.Connect(source.Output<float[,]>("height"), gen.Input<float[,]>("height"));

        var evaluator = new GraphEvaluator(graph);
        var normal = await evaluator.PullAsync<IPlugField2D<Vector3D<float>>>(gen.Output<IPlugField2D<Vector3D<float>>>("normal"));

        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 4; x++)
            {
                Assert.InRange(normal![y, x].X, -1e-3f, 1e-3f);      // R (X)
                Assert.InRange(normal[y, x].Z, -1e-3f, 1e-3f);       // B (Z)
                Assert.InRange(normal[y, x].Y, 0.999f, 1.001f);      // G (Y, up)
            }
    }

    [Fact]
    public async Task GenerateNode_SlopeRisingInZ_TiltsNormalTowardMinusZ()
    {
        var height = new float[8, 8];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                height[y, x] = 10f * y; // steep slope, rising toward +z

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(SingleMapSource("test.slope", "height", height));
        var gen = graph.AddNode(registry["battlezone.ter.normal.generate"].Create());
        graph.Connect(source.Output<float[,]>("height"), gen.Input<float[,]>("height"));

        var normal = await new GraphEvaluator(graph).PullAsync<IPlugField2D<Vector3D<float>>>(gen.Output<IPlugField2D<Vector3D<float>>>("normal"));
        int vx = 4, vz = 4; // vertex (x=4, z=4) of the 8x8 map
        Assert.InRange(normal![vz, vx].Z, -1f, -0.5f);   // B (Z): faces downhill (toward -z)
        Assert.InRange(normal[vz, vx].Y, 0.05f, 0.5f);   // G (Y): still upward, but strongly tilted
        Assert.InRange(normal[vz, vx].X, -1e-3f, 1e-3f); // R (X): no x-slope
    }

    [Fact]
    public async Task NormalDecode_NullInput_EmitsNullOutputs_WithoutThrowing()
    {
        var nullSource = new TestFunctionNodeType("test.nullstored", null,
            new[] { new PortSpec("stored", typeof(byte[,])) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["stored"] = null }));

        var graph = new Graph();
        var registry = StandardNodes.Create();
        var source = graph.AddNode(nullSource.Create());
        var decode = graph.AddNode(registry["battlezone.ter.normal.decode"].Create());
        graph.Connect(source.Output<byte[,]>("stored"), decode.Input<AnyRank<byte>>("stored"));

        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(decode);
        Assert.Null(evaluator.TryGetOutput(decode, "normal"));
    }

    [Fact]
    public void BZCC_NamesAndRegistration()
    {
        var registry = StandardNodes.Create();
        Assert.Equal("BZ2/BZCC TER Import", registry["battlezone.ter.import"].Name);
        Assert.Equal("BZ2/BZCC TER Serialize", registry["battlezone.ter.serialize"].Name);
        Assert.Equal("BZ2/BZCC Normal Decode", registry["battlezone.ter.normal.decode"].Name);
        Assert.Equal("BZ2/BZCC Normal Encode", registry["battlezone.ter.normal.encode"].Name);
        Assert.Equal("BZ2/BZCC Normal Generate", registry["battlezone.ter.normal.generate"].Name);
    }
}
