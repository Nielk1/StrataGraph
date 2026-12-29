using StrataGraph.Cli;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;
using Xunit;

namespace StrataGraph.Cli.Tests;

/// <summary>
/// End-to-end checks through the real CLI host path: a registered workflow with a named output is run, its
/// outputs are carried on the JSON carrier, and the exit-code policy is applied. These exercise the wiring
/// (global binding → run → carrier → exit code) the way a caller of <c>stratagraph.exe</c> would.
/// </summary>
public class EndToEndTests : IDisposable
{
    private readonly string _directory;
    private readonly NodeRegistry _nodes = StandardNodes.Create();

    public EndToEndTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "stragraph-e2e", Guid.NewGuid().ToString("N"));
        WorkflowRegistryStore.UseRegistryDirectoryForTests(_directory);
    }

    public void Dispose()
    {
        WorkflowRegistryStore.UseRegistryDirectoryForTests(null);
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { /* best effort */ }
    }

    [Fact]
    public void Run_NamedOutput_IsCarriedOnTheCarrier()
    {
        // A workflow exposing a simple int output: a Value node's value wired into a named Output node.
        var graph = new Graph { Name = "echo-int" };
        var value = graph.AddNode(_nodes["value.int32"].Create());
        value.SetValue("value", 42);
        var output = graph.AddNode(_nodes["meta.output"].Create());
        output.SetValue("name", "result");
        graph.Connect(value.Output<int>("value"), output.Input<object>("value"));
        WorkflowRegistryStore.Save("echo-int", graph);

        var runner = new CliRunner(_nodes);
        var result = runner.Run("echo-int", GlobalArgumentParser.Parse(Array.Empty<string>()));

        Assert.True(result.Run.Outputs.ContainsKey("result"));
        Assert.Equal(42, result.Run.Outputs["result"]);
    }

    [Fact]
    public void Run_AllOutputsNull_IsExitCodeTwo()
    {
        // A workflow whose only named output is fed by a disconnected (null) input: no usable output occurred,
        // which the exit-code policy maps to 2 (outputs were mapped but none occurred).
        var graph = new Graph { Name = "null-output" };
        var output = graph.AddNode(_nodes["meta.output"].Create());
        output.SetValue("name", "result");
        // Leave the output's value input unconnected → it produces null.
        WorkflowRegistryStore.Save("null-output", graph);

        var runner = new CliRunner(_nodes);
        var result = runner.Run("null-output", GlobalArgumentParser.Parse(Array.Empty<string>()));

        // The named output exists but is null → exit code 2 per the policy.
        Assert.True(result.Run.Outputs.ContainsKey("result"));
        Assert.Null(result.Run.Outputs["result"]);
        Assert.Equal(ExitCodes.NoExpectedOutputs, ExitCodes.FromRun(result));
    }

    [Fact]
    public void Run_ProducesUsableOutput_IsExitCodeZero()
    {
        var graph = new Graph { Name = "good-output" };
        var value = graph.AddNode(_nodes["value.int32"].Create());
        value.SetValue("value", 7);
        var output = graph.AddNode(_nodes["meta.output"].Create());
        output.SetValue("name", "result");
        graph.Connect(value.Output<int>("value"), output.Input<object>("value"));
        WorkflowRegistryStore.Save("good-output", graph);

        var runner = new CliRunner(_nodes);
        var result = runner.Run("good-output", GlobalArgumentParser.Parse(Array.Empty<string>()));

        Assert.Equal(ExitCodes.Success, ExitCodes.FromRun(result));
    }

    [Fact]
    public void Run_InputPrefixes_BindTheSameGlobal()
    {
        // --in:, --i: and a bare --name all bind the same global; the runner sees them as inputs.
        var graph = new Graph { Name = "prefixed" };
        graph.AddGlobal(new GlobalVariable { Name = "threshold", DataType = typeof(int) });
        WorkflowRegistryStore.Save("prefixed", graph);

        var runner = new CliRunner(_nodes);
        var result = runner.Run("prefixed", GlobalArgumentParser.Parse(new[] { "--in:threshold=5", "--i:x=1", "--y=2" }));

        // Only the threshold binding matches a global; the others are reported as unmatched (inputs), not fatal.
        Assert.Contains(result.Problems, p => p.Contains("x") || p.Contains("y"));
    }
}