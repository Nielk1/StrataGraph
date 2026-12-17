using StrataGraph.Engine.Core;
using StrataGraph.Engine.Evaluation;
using StrataGraph.Engine.Types;

namespace StrataGraph.Engine.Nodes;

/// <summary>
/// A binary math node: two Any-typed operands, one typed <c>T[*]</c> result. C#-style casting — the result is
/// the node's declared element type <c>T</c> and each operand is coerced to it; a non-numeric operand (or a
/// divide/modulo by zero) raises a runtime fault. A scalar operand broadcasts to the other's rank.
/// </summary>
public sealed class BinaryMathNode : Node
{
    private readonly Type _to;
    private readonly MathBinaryOp _op;

    internal BinaryMathNode(NodeType type, Type to, MathBinaryOp op) : base(type)
    {
        _to = to;
        _op = op;
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<object>("a", out var a) || a is null || !ctx.TryGetInput<object>("b", out var b) || b is null)
            return Null();
        var result = MathDispatch.Binary(a, b, _to, _op);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = result });
    }

    private static ValueTask<IReadOnlyDictionary<string, object?>> Null()
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null });
}

/// <summary>A unary math node: one Any-typed operand, one typed <c>T[*]</c> result.</summary>
public sealed class UnaryMathNode : Node
{
    private readonly Type _to;
    private readonly MathUnaryOp _op;

    internal UnaryMathNode(NodeType type, Type to, MathUnaryOp op) : base(type)
    {
        _to = to;
        _op = op;
    }

    public override ValueTask<IReadOnlyDictionary<string, object?>> ComputeAsync(EvaluationContext ctx, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!ctx.TryGetInput<object>("value", out var value) || value is null)
            return Null();
        var result = MathDispatch.Unary(value, _to, _op);
        return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = result });
    }

    private static ValueTask<IReadOnlyDictionary<string, object?>> Null()
        => ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = null });
}

/// <summary>The type of a binary math node: two Any operands in, a declared-element-type <c>[*]</c> result out.</summary>
public sealed class BinaryMathNodeType : NodeType
{
    private readonly Type _to;
    private readonly MathBinaryOp _op;
    private readonly string _name;
    private readonly string _description;
    private readonly IReadOnlyList<PortSpec> _outputs;

    public BinaryMathNodeType(string id, string name, Type to, MathBinaryOp op, string description) : base(id)
    {
        _to = to;
        _op = op;
        _name = name;
        _description = description;
        _outputs = new[] { PortSpec.AnyRank("value", _to, $"The result as {TypeDisplay.Name(_to)}, at the same rank as the inputs.") };
    }

    public override string Group => "Math";
    public override string Name => _name;
    public override string? Description =>
        $"{_description} Operands may be any numeric type and any rank (scalar, array, or field); a scalar " +
        $"broadcasts to the other's shape. The result is {TypeDisplay.Name(_to)}, at the inputs' rank.";
    public override string? PaletteDescription => $"{Name}: element-wise, any rank, as {TypeDisplay.Name(_to)}.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.Any("a", "First operand (any numeric type, any rank)."),
        PortSpec.Any("b", "Second operand (any numeric type, any rank; a scalar broadcasts to the other's shape)."),
    };

    public override IReadOnlyList<PortSpec> Outputs => _outputs;

    public override Node Create() => new BinaryMathNode(this, _to, _op);
}

/// <summary>The type of a unary math node: one Any operand in, a declared-element-type <c>[*]</c> result out.</summary>
public sealed class UnaryMathNodeType : NodeType
{
    private readonly Type _to;
    private readonly MathUnaryOp _op;
    private readonly string _name;
    private readonly string _description;
    private readonly IReadOnlyList<PortSpec> _outputs;

    public UnaryMathNodeType(string id, string name, Type to, MathUnaryOp op, string description) : base(id)
    {
        _to = to;
        _op = op;
        _name = name;
        _description = description;
        _outputs = new[] { PortSpec.AnyRank("value", _to, $"The result as {TypeDisplay.Name(_to)}, at the same rank as the input.") };
    }

    public override string Group => "Math";
    public override string Name => _name;
    public override string? Description =>
        $"{_description} The operand may be any numeric type and any rank (scalar, array, or field). " +
        $"The result is {TypeDisplay.Name(_to)}, at the input's rank.";
    public override string? PaletteDescription => $"{Name}: element-wise, any rank, as {TypeDisplay.Name(_to)}.";

    public override IReadOnlyList<PortSpec> Inputs { get; } = new[]
    {
        PortSpec.Any("value", "The operand (any numeric type, any rank)."),
    };

    public override IReadOnlyList<PortSpec> Outputs => _outputs;

    public override Node Create() => new UnaryMathNode(this, _to, _op);
}

/// <summary>Creates the math node types for a declared element type (one per operation, "math.&lt;op&gt;.&lt;type&gt;").</summary>
public static class MathNodeTypes
{
    private static string Seg(Type to) => TypeDisplay.Name(to).ToLowerInvariant();
    private static string Type(Type to) => TypeDisplay.Name(to);

    public static NodeType Add(Type to) => new BinaryMathNodeType($"math.add.{Seg(to)}", $"Add ({Type(to)})", to, MathBinaryOp.Add, "Adds two values element-wise.");
    public static NodeType Subtract(Type to) => new BinaryMathNodeType($"math.subtract.{Seg(to)}", $"Subtract ({Type(to)})", to, MathBinaryOp.Subtract, "Subtracts the second value from the first, element-wise.");
    public static NodeType Multiply(Type to) => new BinaryMathNodeType($"math.multiply.{Seg(to)}", $"Multiply ({Type(to)})", to, MathBinaryOp.Multiply, "Multiplies two values element-wise.");
    public static NodeType Divide(Type to) => new BinaryMathNodeType($"math.divide.{Seg(to)}", $"Divide ({Type(to)})", to, MathBinaryOp.Divide, "Divides the first value by the second, element-wise.");
    public static NodeType Modulo(Type to) => new BinaryMathNodeType($"math.modulo.{Seg(to)}", $"Modulo ({Type(to)})", to, MathBinaryOp.Modulo, "The remainder of the first value divided by the second, element-wise.");
    public static NodeType Negate(Type to) => new UnaryMathNodeType($"math.negate.{Seg(to)}", $"Negate ({Type(to)})", to, MathUnaryOp.Negate, "Negates a value element-wise.");
    public static NodeType Absolute(Type to) => new UnaryMathNodeType($"math.absolute.{Seg(to)}", $"Absolute ({Type(to)})", to, MathUnaryOp.Absolute, "The absolute value, element-wise.");

    /// <summary>Every math node type for a declared element type, in a stable order.</summary>
    public static NodeType[] All(Type to) =>
    [
        Add(to), Subtract(to), Multiply(to), Divide(to), Modulo(to), Negate(to), Absolute(to),
    ];
}

/// <summary>
/// The node-registration factory for the math family: one of each operation per in-use element type the engine
/// can convert to (see <see cref="NodeRegistrationAttribute"/>), so the palette carries e.g. "Add (Float32)"
/// and "Add (Int16)" once a Float32 and an Int16 are both in use.
/// </summary>
public static class MathNodeRegistration
{
    [NodeRegistration]
    public static IEnumerable<NodeType> Register(ISet<string> existingIds, Type[] inputTypes, Type[] outputTypes)
    {
        foreach (var to in inputTypes.Concat(outputTypes).Distinct())
        {
            if (!CastConvert.Supports(to)) continue;
            foreach (var nodeType in MathNodeTypes.All(to))
            {
                if (existingIds.Contains(nodeType.Id)) continue;
                yield return nodeType;
            }
        }
    }
}
