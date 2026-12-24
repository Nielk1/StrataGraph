using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using Xunit;

namespace StrataGraph.Engine.Tests;

public class NodeDiscoveryTests
{
    [Fact]
    public void Discover_FindsExactlyTheExportedSingletonTypes()
    {
        var names = NodeDiscovery.Discover(typeof(StandardNodes).Assembly)
                                .Select(t => t.Name)
                                .OrderBy(x => x, StringComparer.Ordinal)
                                .ToList();
        Assert.Equal(new[]
        {
            "AndNodeType", "CoalesceNodeType", "DocumentFieldNodeType", "EqualNodeType", "GreaterNodeType", "GreaterOrEqualNodeType",
            "ImageDecomposeNodeType", "ImagePreviewNodeType", "IsNullNodeType", "LessNodeType", "LessOrEqualNodeType",
            "NormalDecodeNodeType", "NormalEncodeNodeType", "NormalGenerateNodeType",
            "NotEqualNodeType", "NotNodeType", "OrNodeType", "OutputNodeType", "PerlinNodeType", "QuantizeNodeType", "SaveFileNodeType", "SaveImageNodeType", "StandardInputStreamNodeType", "StreamHasContentNodeType", "StreamSaveNodeType", "StringPreviewNodeType",
            "TerImportNodeType", "TerSerializeNodeType", "TextNodeType",
            "TileScaleValueNodeType", "ToStringNodeType", "UpsampleNodeType", "XorNodeType",
        }, names);
    }

    [Fact]
    public void Discover_IsStableAndDeduplicatedAcrossAssemblies()
    {
        var assembly = typeof(StandardNodes).Assembly;
        var once = NodeDiscovery.Discover(assembly).Select(t => t.FullName).ToList();
        var twice = NodeDiscovery.Discover(assembly, assembly).Select(t => t.FullName).ToList();
        Assert.Equal(once, twice);
    }

    [Fact]
    public void StandardNodes_ContainsDiscoveredTypesPlusFamilies()
    {
        var registry = StandardNodes.Create();
        // 32 discovered singletons (including Document Field and Quantize) (the original 16 + the 9 rank-agnostic logic/comparison nodes: And, Or,
        // Xor, Equal, Not Equal, Less Than, Less Than Or Equal, Greater Than, Greater Than Or Equal
        // + the Output node that designates a workflow's named outputs + the generic Save File node
        // + the 3 stream nodes: Standard In, Stream Has Content, Stream Save)
        // + 10 value nodes (string/int/float/bool + the six enums in use)
        // + 6 extents + 6 scalar + 6 RGB24 + 6 RGBA32 rasterizers + 6 casts — one per element type
        //   in use (byte, short, int, UInt4, float, and now uint: the bit packers' outputs introduce
        //   uint, which pulls in its whole companion family)
        // + 36 split/compose (6 element types x 3 dimensions (2D/3D/4D) x split/compose)
        // + 5 bit packers (one per unsigned integer: UInt4/8/16/32/64)
        // + 5 bitstring packers (a "Bit Pack (bitstring)" twin, one per unsigned integer)
        // + 1 Dimensions node (dimensions2, for the 2-D arrays the built-ins use)
        // + 42 math nodes (7 operations x 6 element types in use: Add/Subtract/Multiply/Divide/Modulo/
        //   Negate/Absolute, each Any-in -> typed-out)
        // + 1 Perlin noise source (noise.perlin2d)
        Assert.Equal(32 + 10 + 6 + 6 + 6 + 6 + 6 + 36 + 5 + 5 + 1 + 42 + 1, registry.Count);
    }

    [Fact]
    public void Group_ComesFromTheNodeType()
    {
        var registry = StandardNodes.Create();
        Assert.Equal("Values", registry["value.int"].Group);
        Assert.Equal("Null Handling", registry["null.isnull"].Group);
        Assert.Equal("Null Handling", registry["null.coalesce"].Group);
        Assert.Equal("Meta", registry["meta.note"].Group);
        Assert.Equal("Battlezone", registry["battlezone.ter.import"].Group);
        Assert.Equal("Battlezone", registry["battlezone.upsample"].Group);
        Assert.Equal("Battlezone", registry["battlezone.ter.normal.decode"].Group);
        Assert.Equal("Extents", registry["extents.int16"].Group);
        Assert.Equal("Rasterize", registry["rasterize.int16"].Group);
        Assert.Equal("Image", registry["image.preview"].Group);
        Assert.Equal("Vector", registry["split.vector3d[,].uint8[,]"].Group);
        Assert.Equal("Cast", registry["cast.float32"].Group);
    }

    [Fact]
    public void ImagePreview_CapabilityIsExposedByTheNodeType()
    {
        var registry = StandardNodes.Create();
        Assert.True(registry["image.preview"] is IImagePreviewNodeType);
        Assert.Equal("image", ((IImagePreviewNodeType)registry["image.preview"]).ImageOutput);
        Assert.False(registry["image.save"] is IImagePreviewNodeType);
    }
}

/// <summary>A stand-in for a node type that lives in a plugin assembly.</summary>
[NodeExport]
public sealed class PluginNodeType : NodeType
{
    public PluginNodeType() : base("plugin.example") { }

    public override string Name => "Plugin Example";

    public override string Group => "Plugins";

    public override Node Create() => throw new NotSupportedException("The test plugin node is only registered, never run.");
}

public class PluginRegistrationTests
{
    [Fact]
    public void Nodes_FromAnExtraAssembly_AreRegistered()
    {
        var registry = StandardNodes.Create(typeof(PluginNodeType).Assembly);
        var type = registry["plugin.example"];
        Assert.Equal("Plugin Example", type.Name);
        Assert.Equal("Plugins", type.Group);
    }

    [Fact]
    public void Extra_Assembly_Nodes_DoNotLeakIntoTheBuiltinRegistry()
    {
        Assert.False(StandardNodes.Create().Contains("plugin.example"));
    }
}