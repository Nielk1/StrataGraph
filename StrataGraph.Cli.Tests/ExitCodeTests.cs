using StrataGraph.Engine.Evaluation;
using Xunit;

namespace StrataGraph.Cli.Tests;

/// <summary>
/// The CLI's exit-code policy, unit-tested directly against a hand-built <see cref="RunResult"/>: 0 success
/// (including some null outputs), 1 node errors with usable output, 2 outputs expected but none occurred.
/// </summary>
public class ExitCodeTests
{
    [Fact]
    public void FromRun_NoOutputs_IsSuccess()
    {
        // A workflow with no named outputs at all: nothing to be "missing", so success.
        var run = new RunResult { TotalNodes = 1, RanNodes = 1 };
        Assert.Equal(ExitCodes.Success, ExitCodes.FromRun(new CliRunResult(run, Array.Empty<string>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase))));
    }

    [Fact]
    public void FromRun_SomeNullOutputs_IsSuccess()
    {
        // Some outputs null, some usable: nulls are the "turn off" signal, so this is success (code 0).
        var run = new RunResult { TotalNodes = 2, RanNodes = 2 };
        run.Outputs["good"] = 42;
        run.Outputs["dead"] = null;
        Assert.Equal(ExitCodes.Success, ExitCodes.FromRun(new CliRunResult(run, Array.Empty<string>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase))));
    }

    [Fact]
    public void FromRun_AllOutputsNull_IsTwo()
    {
        // Every named output is null: outputs were mapped but none occurred -> code 2.
        var run = new RunResult { TotalNodes = 1, RanNodes = 1 };
        run.Outputs["result"] = null;
        Assert.Equal(ExitCodes.NoExpectedOutputs, ExitCodes.FromRun(new CliRunResult(run, Array.Empty<string>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase))));
    }

    [Fact]
    public void FromRun_ErrorsWithUsableOutput_IsOne()
    {
        // A node errored (red) but another produced usable output -> code 1.
        var run = new RunResult { TotalNodes = 2, RanNodes = 1 };
        run.Errors.Add("'broken': boom");
        run.Outputs["good"] = 7;
        Assert.Equal(ExitCodes.NodeErrorsWithOutput, ExitCodes.FromRun(new CliRunResult(run, Array.Empty<string>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase))));
    }
}