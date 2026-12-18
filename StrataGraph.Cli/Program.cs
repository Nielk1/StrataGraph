using System.Text.Json;
using StrataGraph.Cli;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Nodes;

// The command-line host: `stratagraph <workflow> [--[in:|i:]name=value] [--[out:|o:]name=value] ...`.
//
// The first bare (non --flag) token names the registered workflow to run. Input bindings (a bare --name, or
// --in:/--i:) bind to that workflow's same-named global, coerced to the global's declared type. Output
// bindings (--out:/--o:) request which named outputs to surface on standard output. Diagnostics (warnings,
// errors, the run summary) go to standard error; the JSON carrier of the requested outputs goes to standard
// output, so a caller can pipe/redirect it cleanly. See docs/CLI_IO_PROPOSAL.md.

// Give the engine a standard-input/output pair so a Standard In source node is live in CLI mode (it is null in
// UI mode). Console.OpenStandardInput/Output are the process's real pipes, so a workflow can read stdin and
// write stdout as a "fire hose of bytes".
StandardStreams.StandardInput = Console.IsInputRedirected ? Console.OpenStandardInput() : null;
StandardStreams.StandardOutput = Console.OpenStandardOutput();

var (workflowName, bindings) = ResolveWorkflowAndBindings(args);

if (workflowName is null)
{
    PrintUsage();
    return 2;
}

try
{
    var runner = new CliRunner();
    var result = runner.Run(workflowName, bindings);

    // Diagnostics to stderr — never mixed into the stdout carrier, so a caller can redirect stdout to a file.
    foreach (var problem in result.Problems)
        Console.Error.WriteLine($"warning: {problem}");
    foreach (var error in result.Run.Errors)
        Console.Error.WriteLine($"error: {error}");
    Console.Error.WriteLine($"ran '{workflowName}': {result.Run.RanNodes}/{result.Run.TotalNodes} nodes, {result.Run.Errors.Count} error(s).");

    // The carrier is the machine-readable result: one JSON object of the requested (or all) named outputs,
    // written to stdout. Simple values are inline; complex payloads are reference descriptors.
    var carrier = OutputCarrier.Build(result.Run.Outputs, result.RequestedOutputs);
    using (var writer = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true })
        writer.WriteLine(JsonSerializer.Serialize(carrier, new JsonSerializerOptions { WriteIndented = true }));

    return ExitCodes.FromRun(result);
}
catch (UnknownWorkflowException ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"error: {ex.GetBaseException().Message}");
    return 1;
}

/// <summary>
/// Splits the raw command line into the workflow name (the first bare, non-flag token) and the
/// <c>--name=value</c> bindings that follow. The workflow name is positional, so it is found here rather
/// than through <see cref="GlobalArgumentParser"/>, which only yields the named bindings.
/// </summary>
static (string? WorkflowName, IReadOnlyList<GlobalArgumentParser.Argument> Bindings) ResolveWorkflowAndBindings(string[] args)
{
    string? workflowName = null;
    for (int i = 0; i < args.Length; i++)
    {
        var token = args[i];
        if (token.Length >= 2 && token[0] == '-' && token[1] == '-')
        {
            // A --flag token: if it has no inline '=', its value is the next bare token (consumed here so it
            // is not mistaken for the workflow name).
            var body = token[2..];
            if (!body.Contains('=') && i + 1 < args.Length && !IsFlag(args[i + 1]))
                i++; // skip the value token
            continue;
        }
        if (token.Length == 0) continue;
        // The first bare token is the workflow name; later bare tokens are ignored (not global bindings).
        workflowName ??= token;
    }
    return (workflowName, GlobalArgumentParser.Parse(args));
}

static bool IsFlag(string token) => token.Length >= 2 && token[0] == '-' && token[1] == '-';

static void PrintUsage()
{
    Console.Error.WriteLine("usage: stratagraph <workflow> [--[in:|i:]global=value | --[out:|o:]name=value] ...");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  <workflow>                the registered workflow to run (by name).");
    Console.Error.WriteLine("  --[in:|i:]global=value   binds the value to the workflow's global of that name,");
    Console.Error.WriteLine("                            coerced to the global's declared type. A bare --global is an input.");
    Console.Error.WriteLine("  --[out:|o:]name=value     requests the named output (the value is ignored; it selects what to surface).");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  exit 0: success (some outputs may be null — nulls are the 'turn off' signal).");
    Console.Error.WriteLine("  exit 1: node errors occurred, but there is still usable output.");
    Console.Error.WriteLine("  exit 2: no usage / outputs were expected but none occurred.");
    Console.Error.WriteLine();
    Console.Error.WriteLine("example: stratagraph process-dem --input=\"C:\\data\\dem.tif\" --threshold=42 --out:result");
}