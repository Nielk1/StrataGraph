using StrataGraph.Engine.Core;

namespace StrataGraph.Engine.Evaluation;

/// <summary>
/// The evaluation-time environment handed to <see cref="Node.ComputeAsync"/>:
/// pull the value an upstream node produced for an input, or inspect the run's cancellation state.
/// </summary>
public sealed class EvaluationContext
{
    private readonly Node _node;
    private readonly GraphEvaluator _evaluator;
    private readonly EvaluationSession _session;

    internal EvaluationContext(Node node, GraphEvaluator evaluator, EvaluationSession session)
    {
        _node = node;
        _evaluator = evaluator;
        _session = session;
    }

    /// <summary>The node being computed.</summary>
    public Node Node => _node;

    /// <summary>The run's (linked) cancellation token.</summary>
    public CancellationToken CancellationToken => _session.Token;

    /// <summary>Resolves the value of an input slot: the connected upstream's value, else its pin/inline value. Throws when there is no value.</summary>
    public object? GetInput(string portName)
    {
        var value = ResolveInput(portName);
        if (value is null)
            throw new NodeConfigurationException(_node, $"Node '{_node.Id}' requested input '{portName}', but it has no value (it is not connected, or the connected value is null).");
        return value;
    }

    /// <summary>
    /// Like <see cref="GetInput(string)"/>, but typed: a runtime value of another type is converted when
    /// possible (this is how an Any-typed input feeds a typed consumer); when it can't be, the failure
    /// names both the expected and the actual type.
    /// </summary>
    public T GetInput<T>(string portName)
    {
        object? value = CoerceAnyRank(portName, GetInput(portName), typeof(T));
        if (value is T typed)
            return typed;
        try
        {
            return (T)ValueConvert.Change(value, typeof(T))!;
        }
        catch (Exception ex)
        {
            throw new NodeConfigurationException(_node,
                $"'{_node.Id}.{portName}' expects {TypeDisplay.Name(typeof(T))}, but the connected value is {TypeDisplay.Name(value!.GetType())}.",
                ex);
        }
    }

    /// <summary>Resolves an input slot's value; returns false (and default) when there is none.</summary>
    public bool TryGetInput<T>(string portName, out T value)
    {
        var raw = CoerceAnyRank(portName, ResolveInput(portName), typeof(T));
        if (raw is null) { value = default!; return false; }
        if (raw is T typed) { value = typed; return true; }
        try { value = (T)ValueConvert.Change(raw, typeof(T))!; return true; }
        catch { value = default!; return false; }
    }

    /// <summary>
    /// When the input's value comes from a rank-agnostic plug (T[*]), re-expresses its rank to <paramref name="target"/>
    /// — higher→lower takes the first element, lower→higher broadcasts — so a <c>Bool[*]</c> can feed a concrete
    /// <c>bool</c>, <c>bool[]</c> or <c>bool[,]</c>. A value from a concrete plug is returned unchanged (its rank
    /// must already match), and null stays null.
    /// </summary>
    private object? CoerceAnyRank(string portName, object? value, Type target)
    {
        if (value is null) return value;
        // A rank-agnostic read (object, or a T[*]) handles the value's own rank at read time (via PlugField),
        // so it must get the raw value — coercing to RankOf(object)==0 would collapse an array to a scalar.
        if (target == typeof(object) || Types.AnyRank.IsAnyRankType(target)) return value;
        var input = _node.Inputs.OfType<InputPort>().FirstOrDefault(p => p.Name == portName);
        if (input?.Upstream is { } upstream && Types.AnyRank.IsAnyRankType(upstream.DataType))
            return Types.AnyRank.Coerce(value, Types.AnyRank.RankOf(target));
        return value;
    }

    /// <summary>The connected upstream's value, or the slot's configured (pin/inline) value when unconnected; null when there is none.</summary>
    private object? ResolveInput(string portName)
    {
        var input = _node.Inputs.OfType<InputPort>().FirstOrDefault(p => p.Name == portName);
        if (input is null)
            return null;
        if (input.Upstream is { } upstream)
            return _evaluator.GetCachedValue(upstream.Owner, upstream.Name);
        return _node.GetValue(portName);
    }
}
