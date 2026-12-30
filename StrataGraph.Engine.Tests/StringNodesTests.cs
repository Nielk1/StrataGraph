using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Types;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The string family beyond "To String"/"String Preview": the rank-agnostic <c>string.*</c> nodes
/// (path ops, join/split/concat/trim). Every value port is <c>String[*]</c>, so one node serves a
/// scalar, an array, or a plug field — the operation is applied element-wise and the result comes
/// back at the input's rank. These tests drive the nodes through a real <see cref="GraphEvaluator"/>.
/// </summary>
public class StringNodesTests
{
    private static NodeRegistry Registry = StandardNodes.Create();

    /// <summary>A source node carrying <paramref name="value"/> on its "value" output (String[*]).</summary>
    private static Node Source(Graph graph, object? value)
        => graph.AddNode(new TestFunctionNodeType("test.src",
            null,
            new[] { PortSpec.AnyRank("value", typeof(string)) },
            (ctx, ct) => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = value })).Create());

    /// <summary>
    /// Runs a single-input string node on <paramref name="value"/> and returns its first output.
    /// <paramref name="configure"/> may set the node's inline parameters (e.g. "separator").
    /// </summary>
    private static async Task<object?> Pull(string typeId, object? value, Action<Node>? configure = null)
    {
        var graph = new Graph();
        var src = Source(graph, value);
        var node = graph.AddNode(Registry[typeId].Create());
        configure?.Invoke(node);
        graph.Connect(src.Output<AnyRank<string>>("value"), node.Input<AnyRank<string>>("value"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(node);
        return evaluator.TryGetOutput(node, node.Outputs[0].Name);
    }

    [Fact]
    public void Registry_ContainsEveryStringNode()
    {
        foreach (var id in new[]
        {
            "string.convert", "string.preview",
            "string.path.split", "string.path.join", "string.path.directory", "string.path.filename",
            "string.path.extension", "string.path.changeextension", "string.path.basename", "string.path.fullpath", "string.path.tempfilename",
            "string.join", "string.split", "string.concat",
            "string.trim", "string.trimstart", "string.trimend",
        })
            Assert.True(Registry.Contains(id), $"expected '{id}' to be registered");

        // Every string node lives in the "Text" palette group.
        Assert.All(Registry.All.Where(t => t.Id.StartsWith("string", StringComparison.Ordinal)),
            t => Assert.Equal("Text", t.Group));
    }

    [Fact]
    public async Task Trim_family_TrimWhitespace_elementwise()
    {
        Assert.Equal("hi", await Pull("string.trim", "  hi  "));
        Assert.Equal("hi  ", await Pull("string.trimstart", "  hi  "));
        Assert.Equal("  hi", await Pull("string.trimend", "  hi  "));

        // Element-wise over an array, preserving rank.
        Assert.Equal(new[] { "a", "b" }, (string[]?)await Pull("string.trim", new[] { " a ", " b " }));
    }

    [Fact]
    public async Task Trim_NullElements_StayNull()
    {
        // null-in/null-out: a null element stays null rather than becoming "".
        var array = Assert.IsType<string[]>(await Pull("string.trim", new string?[] { null, " x " }));
        Assert.Null(array[0]);
        Assert.Equal("x", array[1]);
    }

    [Fact]
    public async Task SplitPath_UsesPlatformSeparators_byDefault()
    {
        var sep = System.IO.Path.DirectorySeparatorChar.ToString();
        var parts = (string[]?)await Pull("string.path.split", $"C:{sep}dir{sep}file.txt");
        Assert.NotNull(parts);
        Assert.Contains("file.txt", parts);
        Assert.Contains("dir", parts);
    }

    [Fact]
    public async Task SplitPath_SplitsOnExplicitSeparators()
    {
        var parts = (string[]?)await Pull("string.path.split", "a,b,c",
            n => n.SetValue("separators", new[] { "," }));
        Assert.Equal(new[] { "a", "b", "c" }, parts);
    }

    [Fact]
    public async Task JoinPath_JoinsSegments_withPlatformSeparator()
    {
        var joined = (string?)await Pull("string.path.join", new[] { "a", "b", "c" });
        Assert.Equal(string.Join(System.IO.Path.DirectorySeparatorChar.ToString(), "a", "b", "c"), joined);
    }

    [Fact]
    public async Task PathOps_ExtractComponents()
    {
        var sep = System.IO.Path.DirectorySeparatorChar;
        var path = $"dir{sep}file.txt";

        // Element-wise over a 1-element array: the result keeps the input's rank (String[*] in, String[*] out).
        var dir = Assert.IsType<string[]>(await Pull("string.path.directory", new[] { path }));
        Assert.Equal("dir", dir[0]); // Path.GetDirectoryName drops the separator

        var ext = Assert.IsType<string[]>(await Pull("string.path.extension", new[] { path }));
        Assert.Equal(".txt", ext[0]);

        var baseName = Assert.IsType<string[]>(await Pull("string.path.basename", new[] { path }));
        Assert.Equal("file", baseName[0]);

        var fileName = Assert.IsType<string[]>(await Pull("string.path.filename", new[] { path }));
        Assert.Equal("file.txt", fileName[0]);
    }

    [Fact]
    public async Task ChangeExtension_ReplacesExtension_elementwise()
    {
        // A leading dot is optional: ".txt" and "txt" are equivalent (Path.ChangeExtension's own rule).
        Assert.Equal("file.md", await Pull("string.path.changeextension", "file.txt",
            n => n.SetValue("extension", ".md")));
        Assert.Equal("file.md", await Pull("string.path.changeextension", "file.txt",
            n => n.SetValue("extension", "md")));

        // Element-wise over an array, preserving rank.
        var changed = Assert.IsType<string[]>(await Pull("string.path.changeextension",
            new[] { "a.txt", "b.log" }, n => n.SetValue("extension", ".dat")));
        Assert.Equal(new[] { "a.dat", "b.dat" }, changed);

        // An empty or unset extension removes the extension entirely (no dangling dot).
        Assert.Equal("file", await Pull("string.path.changeextension", "file.txt",
            n => n.SetValue("extension", string.Empty)));
        Assert.Equal("file", await Pull("string.path.changeextension", "file.txt"));
    }

    [Fact]
    public async Task ChangeExtension_NullElements_StayNull()
    {
        // null-in/null-out: a null element stays null rather than becoming a changed path.
        var changed = Assert.IsType<string[]>(await Pull("string.path.changeextension",
            new string?[] { null, "a.txt" }, n => n.SetValue("extension", ".dat")));
        Assert.Null(changed[0]);
        Assert.Equal("a.dat", changed[1]);
    }

    [Fact]
    public async Task FullPath_ResolvesToAnExistingAbsoluteRoot()
    {
        var resolved = (string?)await Pull("string.path.fullpath", ".");
        Assert.False(string.IsNullOrEmpty(resolved));
        Assert.True(System.IO.Path.IsPathRooted(resolved));
    }

    [Fact]
    public async Task TempFilename_IsAUniquePath()
    {
        var created = new List<string>();
        async Task<string[]> Generate(object input)
        {
            var paths = Assert.IsType<string[]>(await Pull("string.path.tempfilename", input));
            created.AddRange(paths);
            return paths;
        }

        try
        {
            var first = Assert.Single(await Generate("seed"));
            var second = Assert.Single(await Generate("seed"));
            Assert.NotEqual(first, second);
            Assert.Equal(2, (await Generate(new[] { "a", "b" })).Length);
            Assert.All(created, path => Assert.True(File.Exists(path)));
        }
        finally
        {
            foreach (var path in created) File.Delete(path);
        }
    }

    [Fact]
    public async Task Join_JoinsArrayElements_withSeparator()
    {
        Assert.Equal("a-b-c", await Pull("string.join", new[] { "a", "b", "c" },
            n => n.SetValue("separator", "-")));
        // A scalar yields one element: joining a single string is the empty-separator identity.
        Assert.Equal("solo", await Pull("string.join", "solo", n => n.SetValue("separator", "-")));
    }

    [Fact]
    public async Task Split_SplitsElements_intoFlatArray()
    {
        var parts = (string[]?)await Pull("string.split", new[] { "a,b", "c" },
            n => n.SetValue("separator", ","));
        Assert.Equal(new[] { "a", "b", "c" }, parts);
    }

    [Fact]
    public async Task Concat_JoinsTwoInputs_elementwise()
    {
        var graph = new Graph();
        var concat = graph.AddNode(Registry["string.concat"].Create());
        var left = Source(graph, new[] { "a", "b" });
        var right = Source(graph, new[] { "1", "2" });
        graph.Connect(left.Output<AnyRank<string>>("value"), concat.Input<AnyRank<string>>("value"));
        graph.Connect(right.Output<AnyRank<string>>("value"), concat.Input<AnyRank<string>>("other"));
        var evaluator = new GraphEvaluator(graph);
        await evaluator.PullNodeAsync(concat);
        Assert.Equal(new[] { "a1", "b2" }, (string[]?)evaluator.TryGetOutput(concat, "text"));
    }
}