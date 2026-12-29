using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using Xunit;

namespace StrataGraph.Engine.Tests;

public class NodeDiscoveryTests
{
    [Fact]
    public void DiscoveryReturnsConstructibleExports()
    {
        var types = NodeDiscovery.Discover(typeof(StandardNodes).Assembly);
        Assert.Contains(typeof(OutputNodeType), types);
        foreach (var type in types)
        {
            var definition = Assert.IsAssignableFrom<NodeType>(Activator.CreateInstance(type));
            Assert.Same(definition, definition.Create().Type);
        }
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
    public void DiscoveredDefinitionsResolveByStableId()
    {
        var registry = StandardNodes.Create();
        foreach (var type in NodeDiscovery.Discover(typeof(StandardNodes).Assembly))
        {
            var definition = (NodeType)Activator.CreateInstance(type)!;
            Assert.Equal(type, registry[definition.Id].GetType());
        }
    }

    [Fact]
    public void Group_ComesFromTheNodeType()
    {
        var registry = StandardNodes.Create();
        Assert.Equal("Values", registry["value.int32"].Group);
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