namespace StrataGraph.Cli;

/// <summary>
/// The CLI's exit-code policy, mapped from a run's outcome. Keeping it here (rather than a local function in
/// <c>Program.cs</c>) makes it unit-testable and gives one place to reason about the 0/1/2 contract.
/// </summary>
public static class ExitCodes
{
    /// <summary>Success: the run completed, and any null/deadened outputs are the expected "turn off" signal.</summary>
    public const int Success = 0;
    /// <summary>Node errors occurred (red nodes), but there is still usable output.</summary>
    public const int NodeErrorsWithOutput = 1;
    /// <summary>Outputs were expected but none occurred (every named output is null — the nodes were mapped but never activated, or were deadened to blue).</summary>
    public const int NoExpectedOutputs = 2;

    /// <summary>
    /// Maps a run to its exit code: 2 when outputs were mapped but none occurred (all named outputs null),
    /// 1 when node errors occurred but there is still usable output, 0 otherwise (success, including some
    /// deadened/null outputs — nulls are the "turn off" signal, so a partially-null result is normal).
    /// </summary>
    public static int FromRun(CliRunResult result)
    {
        var run = result.Run;
        var usableOutputs = run.Outputs.Values.Count(v => v is not null);

        // No outputs occurred but outputs were mapped: the nodes never produced anything usable (blue/deadened).
        if (run.Outputs.Count > 0 && usableOutputs == 0)
            return NoExpectedOutputs;

        // Node errors occurred but there is still usable output (red nodes alongside a partial result).
        if (run.Errors.Count > 0)
            return NodeErrorsWithOutput;

        return Success;
    }
}