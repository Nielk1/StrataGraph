using StrataGraph.Cli;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Cli.Tests;

/// <summary>
/// The CLI host's run path: load a registered workflow by name, bind command-line arguments to its globals
/// (coerced to each global's declared type), and run it. Outputs are out of scope; the workflow produces
/// its results by writing files, driven by the string values of its path-like globals.
/// </summary>
public class CliRunnerTests : IDisposable
{
    private readonly string _directory;

    public CliRunnerTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "stragraph-cli-tests", Guid.NewGuid().ToString("N"));
        WorkflowRegistryStore.UseRegistryDirectoryForTests(_directory);
    }

    public void Dispose()
    {
        WorkflowRegistryStore.UseRegistryDirectoryForTests(null);
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { /* best effort */ }
    }

    /// <summary>
    /// A workflow with two globals — a string (<c>input</c>) and an int (<c>threshold</c>) — so a test can
    /// observe both the string and the typed coercion the runner performs.
    /// </summary>
    private static Graph MakeWorkflowWithGlobals()
    {
        var graph = new Graph { Name = "process-dem" };
        graph.Globals.Add(new GlobalVariable { Name = "input", DataType = typeof(string) });
        graph.Globals.Add(new GlobalVariable { Name = "threshold", DataType = typeof(int) });
        return graph;
    }

    [Fact]
    public void Run_BindsStringAndIntGlobals_FromArguments()
    {
        WorkflowRegistryStore.Save("process-dem", MakeWorkflowWithGlobals());
        var runner = new CliRunner();

        var result = runner.Run("process-dem", GlobalArgumentParser.Parse(new[]
        {
            "--input=C:\\data\\dem.tif",
            "--threshold=42",
        }));

        Assert.Empty(result.Problems);
        Assert.True(result.Run.Success);
    }

    [Fact]
    public void Run_UnknownGlobal_IsReportedAsProblem_NotFatal()
    {
        WorkflowRegistryStore.Save("process-dem", MakeWorkflowWithGlobals());
        var runner = new CliRunner();

        var result = runner.Run("process-dem", GlobalArgumentParser.Parse(new[] { "--nosuch=1", "--threshold=7" }));

        Assert.Contains(result.Problems, p => p.Contains("nosuch"));
    }

    [Fact]
    public void Run_UnparseableValue_IsReportedAsProblem_NotFatal()
    {
        WorkflowRegistryStore.Save("process-dem", MakeWorkflowWithGlobals());
        var runner = new CliRunner();

        // "not-a-number" cannot coerce to the int 'threshold' global.
        var result = runner.Run("process-dem", GlobalArgumentParser.Parse(new[] { "--threshold=not-a-number" }));

        Assert.Contains(result.Problems, p => p.Contains("threshold"));
    }

    [Fact]
    public void Run_UnknownWorkflow_Throws()
    {
        var runner = new CliRunner();

        Assert.Throws<UnknownWorkflowException>(() =>
            runner.Run("does-not-exist", GlobalArgumentParser.Parse(Array.Empty<string>())));
    }

    [Fact]
    public void Run_CoercesEnumGlobal_FromName()
    {
        // A global whose type is an enum binds from its name (case-insensitive), proving the string-parsing
        // path reaches typed globals, not just strings.
        var graph = new Graph { Name = "enum-workflow" };
        graph.Globals.Add(new GlobalVariable { Name = "mode", DataType = typeof(PreviewColorMode) });
        WorkflowRegistryStore.Save("enum-workflow", graph);

        var runner = new CliRunner();
        var result = runner.Run("enum-workflow", GlobalArgumentParser.Parse(new[] { "--mode=Greyscale" }));

        Assert.Empty(result.Problems);
    }
}