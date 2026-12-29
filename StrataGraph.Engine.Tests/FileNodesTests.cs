using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The file-path family: a settable path source (<c>file.path</c>) and the two existence probes
/// (<c>file.exists</c>, <c>file.directory.exists</c>). Each path input is a settable slot (inline, a pin
/// to a global, or a wire), so these tests drive it every way a path can reach a node.
/// </summary>
public class FileNodesTests
{
    private static NodeRegistry Registry => StandardNodes.Create();

    // -- Registration / discovery -----------------------------------------------------------

    [Fact]
    public void FilePathFamily_IsDiscoveredAndRegistered()
    {
        var registry = Registry;
        Assert.True(registry.Contains("file.path"));
        Assert.True(registry.Contains("file.exists"));
        Assert.True(registry.Contains("file.directory.exists"));

        Assert.Equal("File Path", registry["file.path"].Name);
        Assert.Equal("File Exists", registry["file.exists"].Name);
        Assert.Equal("Directory Exists", registry["file.directory.exists"].Name);
    }

    [Fact]
    public void FilePathFamily_ExistenceNodesTakeAStringPathAndProduceABool()
    {
        var registry = Registry;
        foreach (var id in new[] { "file.exists", "file.directory.exists" })
        {
            var type = registry[id];
            Assert.Single(type.Inputs);
            Assert.Equal("path", type.Inputs[0].Name);
            Assert.Equal(typeof(string), type.Inputs[0].DataType);
            Assert.Single(type.Outputs);
            Assert.Equal("exists", type.Outputs[0].Name);
            Assert.Equal(typeof(bool), type.Outputs[0].DataType);
        }
    }

    [Fact]
    public void FilePathNode_PathInputCarriesAFilePathEditorWithTheFilter()
    {
        // The filter lives on the node's path editor (the same mechanism the import nodes use), so the
        // browse dialog honours it. These nodes default to "*".
        var type = Registry["file.path"];
        var editor = Assert.IsType<FilePathEditor>(type.Inputs[0].Editor);
        Assert.Equal("*", editor.Filter);
        Assert.False(editor.IsSave);
        Assert.False(editor.IsDirectory);
    }

    // -- file.path ---------------------------------------------------------------------------

    [Fact]
    public async Task FilePath_PassesItsInlinePathThrough()
    {
        var graph = new Graph();
        var node = graph.AddNode(Registry["file.path"].Create());
        node.SetValue("path", "C:/some/file.ter");
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        Assert.Equal("C:/some/file.ter", evaluator.TryGetOutput(node, "path"));
    }

    [Fact]
    public async Task FilePath_ResolvesAPathPinnedToAGlobal()
    {
        var graph = new Graph();
        graph.AddGlobal(new GlobalVariable { Name = "src", DataType = typeof(string), Value = "pinned.ter" });
        var node = graph.AddNode(Registry["file.path"].Create());
        node.SetPin("path", "src");
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        Assert.Equal("pinned.ter", evaluator.TryGetOutput(node, "path"));
    }

    [Fact]
    public async Task FilePath_PassesTheDefaultEmptyPath_WhenUnset()
    {
        // The path slot declares an empty-string default (the Node constructor seeds it), so an unset
        // slot yields "" rather than null — a path is data, not a hard requirement, so it never faults.
        var graph = new Graph();
        var node = graph.AddNode(Registry["file.path"].Create());
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        Assert.Equal("", evaluator.TryGetOutput(node, "path"));
    }

    // -- file.exists / file.directory.exists ---------------------------------------------------

    [Fact]
    public async Task FileExists_ReportsTrueForAnExistingFile_FalseOtherwise()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".dat");
        await File.WriteAllTextAsync(path, "x");
        try
        {
            Assert.True(await Probe("file.exists", path));
            Assert.False(await Probe("file.exists", path + ".missing"));
            Assert.False(await Probe("file.exists", ""));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task DirectoryExists_ReportsTrueForAnExistingDirectory_FalseForAFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            Assert.True(await Probe("file.directory.exists", dir));
            Assert.False(await Probe("file.directory.exists", Path.Combine(dir, "nope")));

            var file = Path.Combine(dir, "f.dat");
            await File.WriteAllTextAsync(file, "x");
            Assert.False(await Probe("file.directory.exists", file));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ExistenceNodes_AcceptAPathWiredFromUpstream()
    {
        // The path can also arrive over a wire, not just inline: a file.path source feeding an exists probe.
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".dat");
        await File.WriteAllTextAsync(path, "x");
        try
        {
            var graph = new Graph();
            var source = graph.AddNode(Registry["file.path"].Create());
            source.SetValue("path", path);
            var probe = graph.AddNode(Registry["file.exists"].Create());
            graph.Connect(source.Output<string>("path"), probe.Input<string>("path"));
            var evaluator = new GraphEvaluator(graph);
            await evaluator.PullNodeAsync(probe);
            Assert.Equal(true, evaluator.TryGetOutput(probe, "exists"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Runs a node whose "path" is set inline to <paramref name="path"/> and returns its "exists" output.</summary>
    private static async Task<bool> Probe(string typeId, string path)
    {
        var graph = new Graph();
        var node = graph.AddNode(Registry[typeId].Create());
        node.SetValue("path", path);
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        return (bool)evaluator.TryGetOutput(node, "exists")!;
    }
}