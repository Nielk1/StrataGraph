using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The node-registration factory mechanism: a data type used on a node's ports lets a
/// <c>[NodeRegistration]</c> factory emit companion node types, iterating to a fixed point — across
/// assemblies, so one plugin's node types can trigger another plugin's factories. A faulty factory
/// must not break the palette, and factory-emitted nodes must not leak into a registry that does not
/// scan the factory's assembly.
/// </summary>
public class NodeFactoriesTests
{
    // -- "Plugin" fixtures: the test assembly plays the role of a plugin assembly. --

    public enum PluginColor { Red, Green, Blue }
    public enum PluginSize { Small, Large }

    /// <summary>A discovered node that uses <see cref="PluginColor"/> on its ports — the trigger.</summary>
    [NodeExport]
    public sealed class PluginColorNodeType : NodeType
    {
        public PluginColorNodeType() : base("plugin.color") { }
        public override string Name => "Plugin Color";
        public override IReadOnlyList<PortSpec> Inputs { get; } = new[] { new PortSpec("color", typeof(PluginColor)) };
        public override IReadOnlyList<PortSpec> Outputs { get; } = new[] { new PortSpec("color", typeof(PluginColor)) };
        public override Node Create() => throw new NotSupportedException("Test fixture: only registered, never run.");
    }

    /// <summary>Created when PluginColor appears; exposes PluginSize — the next link in the chain.</summary>
    public sealed class PluginSizerNodeType : NodeType
    {
        public PluginSizerNodeType() : base("plugin.sizer") { }
        public override string Name => "Plugin Sizer";
        public override IReadOnlyList<PortSpec> Inputs { get; } = new[] { new PortSpec("size", typeof(PluginSize)) };
        public override Node Create() => throw new NotSupportedException("Test fixture: only registered, never run.");
    }

    /// <summary>Created when PluginSize appears — only reachable on a second factory cycle.</summary>
    public sealed class PluginSizerUserNodeType : NodeType
    {
        public PluginSizerUserNodeType() : base("plugin.sizeruser") { }
        public override string Name => "Plugin Sizer User";
        public override IReadOnlyList<PortSpec> Outputs { get; } = new[] { new PortSpec("user", typeof(PluginSize)) };
        public override Node Create() => throw new NotSupportedException("Test fixture: only registered, never run.");
    }

    /// <summary>Emits a sizer when <see cref="PluginColor"/> shows up on a port; exposes <see cref="PluginSize"/> — the next link in the chain.</summary>
    [NodeRegistration]
    public static IEnumerable<NodeType> RegisterSizerForColor(ISet<string> existing, Type[] inputTypes, Type[] outputTypes)
    {
        if (existing.Contains("plugin.sizer")) yield break;
        if (inputTypes.Concat(outputTypes).Contains(typeof(PluginColor)))
            yield return new PluginSizerNodeType();
    }

    /// <summary>Emits a sizer-user when <see cref="PluginSize"/> shows up on a port — only reachable on a later pass.</summary>
    [NodeRegistration]
    public static IEnumerable<NodeType> RegisterSizerUserForSize(ISet<string> existing, Type[] inputTypes, Type[] outputTypes)
    {
        if (existing.Contains("plugin.sizeruser")) yield break;
        if (inputTypes.Concat(outputTypes).Contains(typeof(PluginSize)))
            yield return new PluginSizerUserNodeType();
    }

    /// <summary>A factory that throws: it must not break the rest of the palette.</summary>
    [NodeRegistration]
    public static IEnumerable<NodeType> BrokenFactory(ISet<string> existing, Type[] inputTypes, Type[] outputTypes)
    {
        if (inputTypes.Concat(outputTypes).Contains(typeof(PluginColor)))
            throw new InvalidOperationException("A factory that must not break the palette.");
        yield break;
    }

    // -- Tests --

    [Fact]
    public void BuiltinEnumsOnPorts_GetValueNodes()
    {
        var registry = StandardNodes.Create();
        // UVMode & co. appear (as UVMode[,]) on the TER import/export ports -> value nodes are created.
        Assert.True(registry.Contains("value.uvmode"));
        Assert.True(registry.Contains("value.tilesymmetry"));
        Assert.True(registry.Contains("value.tilescale"));

        var uvmode = registry["value.uvmode"];
        Assert.Equal(typeof(UVMode), uvmode.Inputs[0].DataType);
        Assert.Equal(typeof(UVMode), uvmode.Outputs[0].DataType);
        // and it carries the enum editor, like the other value nodes.
        Assert.IsType<EnumEditor>(uvmode.Inputs[0].Editor);
    }

    [Fact]
    public void PluginType_OnAPort_TriggersCompanionNodesAcrossCycles()
    {
        var pluginAssembly = typeof(PluginColorNodeType).Assembly;
        var registry = StandardNodes.Create(pluginAssembly);

        // Cycle 1: PluginColor (on plugin.color's ports) triggers:
        Assert.True(registry.Contains("plugin.sizer")); // a factory in the "plugin" assembly
        Assert.True(registry.Contains(ValueNodeRegistration.IdFor(typeof(PluginColor))!)); // the engine's built-in enum factory

        // Cycle 2: plugin.sizer exposes PluginSize -> triggers only on a later cycle:
        Assert.True(registry.Contains("plugin.sizeruser"));
        Assert.True(registry.Contains(ValueNodeRegistration.IdFor(typeof(PluginSize))!));
    }

    [Fact]
    public void BrokenFactory_DoesNotBreakTheRest()
    {
        var registry = StandardNodes.Create(typeof(PluginColorNodeType).Assembly);
        // The throwing factory above runs for PluginColor; the other factories must still have run.
        Assert.True(registry.Contains("plugin.sizer"));
        Assert.True(registry.Contains(ValueNodeRegistration.IdFor(typeof(PluginColor))!));
        Assert.True(registry.Contains("plugin.sizeruser"));
    }

    [Fact]
    public void FactoryCreatedNodes_DoNotLeakIntoTheBuiltinRegistry()
    {
        var registry = StandardNodes.Create(); // engine assembly only
        Assert.False(registry.Contains("plugin.color"));
        Assert.False(registry.Contains(ValueNodeRegistration.IdFor(typeof(PluginColor))!));
        Assert.False(registry.Contains("plugin.sizer"));
    }
}