using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Nodes;
using StrataGraph.Engine.Workflow;

namespace StrataGraph.Cli;

/// <summary>
/// The command-line host's run path: loads a registered workflow by name, binds command-line arguments to
/// its global inputs (coercing each raw string to the global's declared type), and runs it through the
/// engine's single <see cref="WorkflowRunner"/> path. Keeping the binding here — rather than in
/// <see cref="GlobalArgumentParser"/> — means the parser stays type-agnostic (it only produces name/value
/// pairs) while the runner owns the string-to-typed-value conversion the globals require.
/// </summary>
public sealed class CliRunner
{
    private readonly NodeRegistry _nodeRegistry;

    /// <summary>Creates a runner over a fresh built-in node registry (the standard node set).</summary>
    public CliRunner() : this(StandardNodes.Create()) { }

    /// <summary>Creates a runner over a supplied node registry (tests, or a host adding plugin nodes).</summary>
    public CliRunner(NodeRegistry nodeRegistry)
    {
        _nodeRegistry = nodeRegistry ?? throw new ArgumentNullException(nameof(nodeRegistry));
    }

    /// <summary>
    /// Runs the registered workflow <paramref name="workflowName"/>, binding each parsed argument to the
    /// same-named global (coerced to that global's type). Returns the engine's <see cref="RunResult"/> plus
    /// any binding problems (an argument matching no global, or a value that would not parse to its
    /// global's type). Problems are reported, not thrown, so a stray argument never hides the run's result.
    /// </summary>
    public CliRunResult Run(string workflowName, IReadOnlyList<GlobalArgumentParser.Argument> arguments, CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(workflowName))
            throw new ArgumentException("Workflow name must not be empty.", nameof(workflowName));
        if (arguments is null) throw new ArgumentNullException(nameof(arguments));

        // Load a fresh instance of the workflow. The registry store resolves sub-workflow nodes by id and
        // reports (rather than throws on) unresolvable references, so a workflow with an optional
        // sub-workflow still loads.
        var graph = WorkflowRegistryStore.Load(workflowName, _nodeRegistry);
        if (graph is null)
            throw new UnknownWorkflowException(workflowName);

        var problems = new List<string>();
        var inputs = BindInputs(graph, arguments, problems);
        var result = WorkflowRunner.RunAsync(graph, inputs, cancellation).GetAwaiter().GetResult();
        // Output-direction arguments (--out:/--o:) name the workflow outputs the caller wants surfaced;
        // an empty set means "surface every named output" (decided by the host, in Program.cs).
        var requestedOutputs = arguments.Where(a => a.Direction == ArgumentDirection.Output)
                                        .Select(a => a.Name)
                                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new CliRunResult(result, problems, requestedOutputs);
    }

    /// <summary>
    /// Binds each <see cref="ArgumentDirection.Input"/> argument to the workflow's same-named global, coercing
    /// the raw string to the global's declared type. A name that matches no global, or a value that will not
    /// parse, is recorded in <paramref name="problems"/> rather than thrown. Output-direction arguments are
    /// ignored here — they request outputs, they never bind a global.
    /// </summary>
    private static Dictionary<string, object?> BindInputs(
        Graph graph, IReadOnlyList<GlobalArgumentParser.Argument> arguments, List<string> problems)
    {
        var inputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var argument in arguments)
        {
            if (argument.Direction != ArgumentDirection.Input)
                continue; // output-direction arguments request outputs; they are not global bindings
            var global = graph.Globals.FirstOrDefault(g => string.Equals(g.Name, argument.Name, StringComparison.OrdinalIgnoreCase));
            if (global is null)
            {
                problems.Add($"Argument '{argument.Name}' does not match any global in workflow '{graph.Name}'.");
                continue;
            }
            var value = Coerce(argument.Name, argument.Value, global.DataType);
            if (value is ParseFailure failure)
            {
                problems.Add(failure.Message);
                continue;
            }
            inputs[global.Name] = value;
        }
        return inputs;
    }

    /// <summary>
    /// Coerces a raw command-line string to a global's declared type, returning a <see cref="ParseFailure"/>
    /// (rather than throwing) when the value cannot be parsed, so the host can report it alongside the run.
    /// Mirrors <see cref="WorkflowRunner"/>'s coercion: strings/bools/numbers parse from their text forms,
    /// enums parse from a member name (case-insensitive), and anything else goes through
    /// <see cref="ValueConvert"/> (which knows the engine's numeric types).
    /// </summary>
    private static object? Coerce(string globalName, string raw, Type targetType)
    {
        try
        {
            if (targetType.IsEnum)
                return Enum.Parse(targetType, raw, ignoreCase: true);
            return ValueConvert.Change(raw, targetType);
        }
        catch (Exception ex)
        {
            return new ParseFailure($"Global '{globalName}' could not be read as {targetType.Name}: {ex.GetBaseException().Message}");
        }
    }

    private readonly record struct ParseFailure(string Message);
}

/// <summary>
/// A <see cref="CliRunner.Run"/> outcome: the engine's run result, any argument-binding problems, and the
/// set of output names the caller requested (an <c>--out:</c>/<c>--o:</c> argument). An empty requested set
/// means "surface every named output".
/// </summary>
public readonly record struct CliRunResult(
    RunResult Run,
    IReadOnlyList<string> Problems,
    IReadOnlySet<string> RequestedOutputs);