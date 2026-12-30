# Working with scalar, array and field plugs

## Reading a graph

**Rank** is the number of axes. **Shape** gives the length of each axis. A grid with two rows and three columns has rank 2 and shape `[2,3]`. In StrataGraph the first grid index selects the row, the second selects the column.

| Plug | What can flow through it |
| --- | --- |
| `Bool` | One boolean decision |
| `Bool[]` | A row of booleans |
| `Bool[,]` | A rectangular boolean grid |
| `Bool[*]` | A boolean scalar, or a rectangular array or field of booleans at any rank |
| `Any` | A value whose element type and rank can both be unknown until evaluation |

The star leaves **rank** open. The element type still matters. For example, **File Exists** takes `String[*]` and returns `Bool[*]`. Give it a single path and you get a single boolean. Give it a `String[,,]` of shape `[2,3,4]` and you get a boolean at each of those 24 positions. Blank, null and missing paths give false.

A vector counts as one element. A two-dimensional grid of RGB triples has rank 2, with three components in each element. Jagged arrays such as `bool[][]` have array-valued elements. Use rectangular arrays such as `bool[,]` for a mask.

## Making a decision from a mask

Suppose three files produce `[true, false, true]`. Connect **File Exists** to the operation that expresses the question you want to ask.

| Goal | Node | Result |
| --- | --- | --- |
| Require every file | All (AND), `logic.all` | `false` |
| Require at least one file | Any (OR), `logic.any` | `true` |
| Decide once from the first path | Branch, `flow.branch` | The entire true candidate |
| Pick a value for each path | Switch, `flow.switch` | With candidates 1 and 0, `[1,0,1]` |
| Combine with another condition at each position | And, `logic.and` | With scalar false, `[false,false,false]` |

All and Any return a scalar `Bool`. Each stops reading once its answer is known. An empty mask gives true for All and false for Any. A missing input gives null for either reduction. Branch accepts a mask directly for compatibility and uses the first element. Its `condition` output records that one decision. With no first element it selects neither candidate. Switch keeps its original mask on `condition` and broadcasts both candidates with it.

## Combining shapes

For element-wise nodes, align the axes from the **right**. The largest input rank determines the output rank. Each missing leading axis repeats across the corresponding output axis. An explicit axis of length 1 repeats in the same way. Every other length on a given axis must agree. A zero length paired with 1 stays zero.

| Input shapes | Output shape | Interpretation |
| --- | --- | --- |
| scalar and scalar | scalar | One operation |
| scalar and `[5]` | `[5]` | Use the scalar five times |
| `[3]` and `[2,3]` | `[2,3]` | Use the row twice |
| `[2,1]` and `[3]` | `[2,3]` | Combine a column and a row |
| `[2,3]` and `[4,2,3]` | `[4,2,3]` | Use the grid in each of four planes |
| `[0,3]` and `[3]` | `[0,3]` | No cells to evaluate |
| `[2]` and `[2,3]` | Error | The last axis cannot be both 2 and 3 |

For example, adding the row `[1,2,3]` to the column `[[10],[20]]` produces `[[11,12,13],[21,22,23]]`. Inputs can be swapped without changing the shape. Repetition never cycles through mismatched lengths or resamples terrain.

These rules apply to arithmetic, comparisons, range bounds, binary logic, Switch, vector composition, string concatenation, path extension changes and the operands selected by a bit-packing pattern. Unary operations such as Trim and Not preserve the input shape. Sequence operations have their own contracts. Join consumes elements in row-major order and returns a single string. Split produces one flat row. Extents returns two scalars. Is Null and Coalesce inspect whole values. Generators, rasterizers, file importers and writers retain their declared shapes where the operation requires them.

## Wiring and runtime adaptation

The graph checks declarations when you draw a wire and again during validation. Known conflicting ranks and incompatible element types fail early. A native array and a plug field of the same rank and element can share a wire. A declared interface can accept implementations. A typed wildcard checks the element type even when the rank is unknown. Use a Cast node to change a known numeric element type. A fully dynamic `Any` port defers checks to the consumer.

When a `T[*]` output reaches a concrete input the engine adapts **only that input's view**, before the node reads it. Other wires still see the complete upstream value.

| Wire | Effect |
| --- | --- |
| `T[,]` to `T[*]` | Keep the grid |
| `T[*]` to `T[*]` or `Any` | Keep the actual rank |
| `T[*]` to `T` | Read the first value, e.g. `[0,0]` for a grid |
| `T[*]` to `T[]` with a grid | Take row zero |
| `T[*]` to `T[,]` with a row | Add a leading axis of length one, giving `[1,N]` |
| `T[]` to `T` or `T[,]` | Reject the direct wire because both ranks are fixed |
| `String[*]` to `Bool` | Reject the element mismatch |

Dropping an empty axis yields null. A required read reports a missing value. An optional read can supply a fallback. When adding axes, a single wire has no second operand to supply a larger size. Only an element-wise operation with other inputs can expand the new axes further.

## Implementing a node

1. Declare a concrete output when its rank is guaranteed. Use `PortSpec.AnyRank("value", typeof(bool))` for a wire that carries booleans at any rank. Use `PortSpec.Any` for a genuinely dynamic element type, such as the candidates of Switch.
2. For an editable bulk input, declare the wire type and supply a scalar default and editor. For example, `new PortSpec("path", typeof(AnyRank<string>), "", new FilePathEditor())`. The editor, pin binding, Value node discovery and workflow loader use `PortSpec.LiteralType` for the scalar. Supply arrays through wires. The workflow format stores scalar settings.
3. Read a bulk input with `ctx.GetInput("value")` or `ctx.TryGetInput<object>`. A declaration such as `AnyRank<bool>` is a marker. Runtime values are scalars, arrays or plug fields. Use `node.Input<AnyRank<bool>>("value")` for exact C# port lookup. To pull a bulk result directly, let C# infer the overload in `await evaluator.PullAsync(node.Output<AnyRank<bool>>("value"))`.
4. Define missing-input behavior before mapping. Use `Broadcast.Map` for pointwise work. Its callback receives one scalar per operand in order. The same scratch buffer is reused across cells, so never store or modify it. Return the declared element type. Use `Broadcast.Elements` for a reduction that can stop early.
5. Expose the actual result contract. An operation may take a wildcard input and return a fixed shape. A reduction over all booleans returns `Bool`. A node that explicitly extracts one plane would return `T[,]`.

The body of a two-input boolean node can use the following pattern inside `ComputeAsync`.

```csharp
var left = ctx.GetInput("a");
var right = ctx.GetInput("b");
var result = Broadcast.Map(typeof(bool), [left, right],
    cell => (bool)cell[0]! && (bool)cell[1]!, cancellation);
return ValueTask.FromResult<IReadOnlyDictionary<string, object?>>(
    new Dictionary<string, object?> { ["value"] = result });
```

### Maintenance map

| Location under StrataGraph.Engine | Responsibility |
| --- | --- |
| `Core/Specs.cs`, `Core/Graph.cs` | Wire declarations, literal types, pin inheritance and connection checks |
| `Types/AnyRank.cs`, `Evaluation/EvaluationContext.cs` | Wildcard rank detection and adaptation at the receiving input |
| `Types/PlugField.cs` | Runtime shape and sample access, including lazy and explicitly implemented plug fields |
| `Types/Broadcast.cs` | Common shape, row-major traversal, singleton projection and reduction iteration |
| `Core/ValueConvert.cs` | Element conversion while preserving rank for wildcard targets |
| `Core/NodeRegistration.cs`, `Nodes/DimensionsNode.cs` | Discover concrete types and ranks for generated node variants |

`AnyRank.RankOf` returns -1 for a wildcard. `PlugField.TryShape(Type, ...)` cannot infer its shape. Use the runtime value for shape queries. Arrays can have any rectangular rank supported by .NET. The current plug field interfaces cover ranks 0 through 3. A mapped result with a non-scalar field operand retains a field adapter at ranks 1–3. Higher ranks use native arrays. The field editor still requires 2D grids or scalar document outputs.

Register nodes with `[NodeExport]` or a `[NodeRegistration]` factory. Preserve existing IDs when widening declarations. Discovery sees the concrete ranks named by installed nodes, but a pipeline can produce a new combination of rank and element type at runtime. Avoid enumerating every such combination. For example, a 3D string source can yield a 3D boolean mask even if no source declares `Bool[,,]`.

### Regression checks

Start with `StrataGraph.Engine.Tests/BroadcastTests.cs` and `AnyRankTests.cs`. Test actual concrete source ports, unequal ranks in both orders, scalar identity, incompatible lengths, an empty axis, a lazy field and a rank above three. Verify that an untyped read of a fixed input sees its adapted value while another consumer still gets the original data. For editable inputs, save and reload pinned globals and scalar literals. Run the whole solution with `dotnet test StrataGraph.sln` after initializing submodules.
