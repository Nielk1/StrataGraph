using StrataGraph.Cli;

// The command-line host: `stratagraph <workflow> --input=value ...`.
//
// The first bare (non --flag) token names the registered workflow to run; every --name=value (or
// --name value) token binds to that workflow's same-named global, coerced to the global's declared type.
// Outputs are out of scope for now (see docs/CLI_OUTPUTS_PROPOSAL.md): the workflow produces its results
// by writing files, driven by the string values of its path-like globals.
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

    foreach (var problem in result.Problems)
        Console.Error.WriteLine($"warning: {problem}");
    foreach (var error in result.Run.Errors)
        Console.Error.WriteLine($"error: {error}");

    // Outputs are intentionally not surfaced yet (see docs/CLI_OUTPUTS_PROPOSAL.md).
    Console.Error.WriteLine($"ran '{workflowName}': {result.Run.RanNodes}/{result.Run.TotalNodes} nodes, {result.Run.Errors.Count} error(s).");
    return result.Run.Success && result.Problems.Count == 0 ? 0 : 1;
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
    Console.Error.WriteLine("usage: stratagraph <workflow> [--global=value | --global value] ...");
    Console.Error.WriteLine();
    Console.Error.WriteLine("  <workflow>            the registered workflow to run (by name).");
    Console.Error.WriteLine("  --global=value         binds the value to the workflow's global of that name,");
    Console.Error.WriteLine("                         coerced to the global's declared type.");
    Console.Error.WriteLine("  --global value         same, with the value as the next token.");
    Console.Error.WriteLine();
    Console.Error.WriteLine("example: stratagraph process-dem --input=\"C:\\data\\dem.tif\" --threshold=42");
}