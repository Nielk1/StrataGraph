using System.Globalization;
using StrataGraph.Engine.Core;
using StrataGraph.Engine.Workflow;

namespace StrataGraph.Engine.Evaluation;

/// <summary>The outcome of a <see cref="WorkflowRunner"/> run: how many nodes ran, any problems, and the named outputs.</summary>
public sealed class RunResult
{
    public int TotalNodes { get; set; }
    public int RanNodes { get; set; }
    public List<string> Errors { get; } = new();

    /// <summary>The workflow's named outputs, keyed by each <see cref="INamedOutputNodeType"/> node's name.</summary>
    public Dictionary<string, object?> Outputs { get; } = new(StringComparer.Ordinal);

    /// <summary>Presentation hints keyed by the same output names. Never emitted as extra CLI results.</summary>
    public Dictionary<string, OutputMetadata> Metadata { get; } = new(StringComparer.Ordinal);

    /// <summary>How many nodes ended <see cref="NodeStatus.Failed"/> (red) — a node threw or was forced red.</summary>
    public int FailedNodes { get; internal set; }

    /// <summary>How many nodes ended <see cref="NodeStatus.Nulled"/> (blue) — they ran but produced nothing usable.</summary>
    public int NulledNodes { get; internal set; }

    public bool Success => Errors.Count == 0;
}

/// <summary>
/// The engine's single, UI-agnostic run path: bind a set of named inputs to a graph's globals, evaluate
/// every node (reporting per-node problems rather than aborting the whole run), and collect the graph's
/// named outputs. The editor's Run, a CLI host, and a sub-workflow node all call this, so there is exactly
/// one way a graph is executed.
/// </summary>
public static class WorkflowRunner
{
    /// <summary>Runs <paramref name="graph"/> with the given named inputs, using a fresh, throwaway evaluator (one-shot runs).</summary>
    public static Task<RunResult> RunAsync(Graph graph, IReadOnlyDictionary<string, object?>? inputs = null, CancellationToken cancellation = default)
        => RunAsync(graph, new GraphEvaluator(graph), inputs, cancellation);

    /// <summary>
    /// Runs <paramref name="graph"/> through the supplied <paramref name="evaluator"/> so a host can keep its
    /// result cache warm across runs — the editor passes its own evaluator so its live previews read the very
    /// instance this run populated (<c>GraphEvaluator</c> caches per instance, and <c>TryGetOutput</c> reads it).
    /// Binds the named inputs to globals, evaluates every node (reporting per-node problems rather than aborting
    /// the run), and collects the graph's named outputs.
    /// </summary>
    public static async Task<RunResult> RunAsync(Graph graph, GraphEvaluator evaluator, IReadOnlyDictionary<string, object?>? inputs = null, CancellationToken cancellation = default)
    {
        if (graph is null) throw new ArgumentNullException(nameof(graph));
        if (evaluator is null) throw new ArgumentNullException(nameof(evaluator));
        var result = new RunResult { TotalNodes = graph.Nodes.Count };

        if (inputs is not null)
        {
            foreach (var (name, value) in inputs)
            {
                var global = graph.Globals.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
                if (global is null)
                {
                    result.Errors.Add($"Unknown input '{name}'.");
                    continue;
                }
                try
                {
                    global.Value = Coerce(value, global.DataType);
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"Input '{name}': {ex.GetBaseException().Message}");
                }
            }
        }

        // A fresh run starts clean (the last run's colours must not outlive their results).
        foreach (var node in graph.Nodes)
            node.ClearState();

        foreach (var node in graph.Nodes.ToList())
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                await evaluator.PullNodeAsync(node, cancellation).ConfigureAwait(false);
                result.RanNodes++;
                // Tally the display outcome the evaluator settled on (an explicit node mark wins over the
                // default heuristic), so a host can map red/blue to its own exit-code policy.
                switch (node.Status)
                {
                    case NodeStatus.Failed: result.FailedNodes++; break;
                    case NodeStatus.Nulled: result.NulledNodes++; break;
                }
            }
            catch (Exception ex)
            {
                result.Errors.Add($"'{node.Id}': {ex.GetBaseException().Message}");
                result.FailedNodes++;
            }
        }

        foreach (var node in graph.Nodes)
        {
            if (node.Type is not INamedOutputNodeType output) continue;
            var name = node.GetValue<string>(output.NameParameter);
            if (string.IsNullOrWhiteSpace(name)) continue;
            result.Outputs[name] = evaluator.TryGetOutput(node, output.ValueOutput);
            if (node.Type is IDescribedOutput described)
            {
                string Read(string key)
                {
                    var input = node.Inputs.OfType<InputPort>().Single(p=>p.Name==key);
                    var value = input.Upstream is { } from
                        ? evaluator.TryGetOutput(from.Owner,from.Name) : node.GetValue(key);
                    return (value as string)?.Trim() ?? "";
                }
                try { result.Metadata[name] = described.Describe(Read); }
                catch (Exception e) { result.Errors.Add($"Output '{name}': {e.Message}"); }
            }
        }

        return result;
    }

    /// <summary>Runs a registered workflow by id (a fresh instance) with the given named inputs.</summary>
    public static Task<RunResult> RunAsync(WorkflowRegistry registry, string workflowId, IReadOnlyDictionary<string, object?>? inputs = null, CancellationToken cancellation = default)
    {
        if (registry is null) throw new ArgumentNullException(nameof(registry));
        return RunAsync(registry.Get(workflowId).Create(), inputs, cancellation);
    }

    /// <summary>Coerces an input value to a global's type (string/number/bool as-is, enum names or numbers, otherwise via <see cref="ValueConvert"/>).</summary>
    private static object? Coerce(object? value, Type type)
    {
        if (value is null) return null;
        if (type.IsInstanceOfType(value)) return value;
        if (type.IsEnum)
            return value is string enumName
                ? Enum.Parse(type, enumName, ignoreCase: true)
                : Enum.ToObject(type, Convert.ToInt64(value, CultureInfo.InvariantCulture));
        return ValueConvert.Change(value, type)!;
    }
}