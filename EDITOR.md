# StrataGraph · Field editor and workflows

Extract the Windows x64 ZIP to a writable folder. Install the **.NET 10 Desktop Runtime for Windows x64**. Keep the executables, libraries and `Workflows` directory together.

| Program | Use |
| --- | --- |
| StrataGraph.Editor.exe | Edit field projects, run workflows and inspect terrain. |
| StrataGraph.exe | Design workflows. **Field editor…** opens the field editor with access to a snapshot of the current graph. |
| StrataGraph.Cli.exe | Run named workflows from scripts. This executable has a distinct name in the combined bundle to avoid a filename collision with the graph editor on Windows. |

## What's new

**New** starts an empty project. Use **Import… → Create flat height** to choose width, height and starting elevation. You can add a new grid to any open project. A blank project can also be saved and reopened.

For a quick live-field demonstration, use **Import… → Battlezone terrain with preview** and choose **Samples/Valley.ter**. Expand the group and select **Quantized [live] → Edit settings…**. Set the step to 5. Re-select **Terrain → height32** to paint the source, leaving **Quantized** selected as the 3D height. The mesh follows the source and settings. The ordinary **Battlezone terrain** importer remains available without a preview.

**Delete…** and the Delete key in the field tree work on an individual grid, scalar, subgroup or entire run. The confirmation counts affected entries and identifies dependent live fields, even in another group. Cancel to keep them, or duplicate a live field first to preserve an independent copy. Undo restores the original objects, order, settings and links. Deleting an optional TER field leaves its original data in the run's export template. To clear that data in an export, paint the desired values before exporting. Deleting the entire run removes its template from the project. Source files on disk are untouched.

## Try the sample

1. Start **StrataGraph.Editor.exe**. Use **Import… → Battlezone terrain**, set the group name to **Valley** and use **Map** to browse to **Samples/Valley.ter**. The synthetic map contains no game assets. **Open…** loads saved `.sgproj` projects.
2. Expand **Valley → Values**. The sample reports version 6, width 192, height 128 and spacing 2. Click a value to see its type in the status bar. The last selected grid remains the editing target.
3. Select **Valley → Terrain → height32**. Choose **Raise**, set the amount to 5 and drag on the map. Release to rebuild the mesh and record a single undo step. **Ctrl+Z** and **Ctrl+Y** undo and redo.
4. Choose **Create field… → Quantized preview**. Keep the default ten levels, minimum 0 and step 10. The upper pane keeps the editable source. The lower pane shows heights rounded to 0, 10, …, 90. Paint the source again to see the preview update.
5. To commit the result, select **Quantized [live]**, click **Duplicate as editable field**, then **Replace another field…**. Choose **Valley/Terrain/height32** and review the type conversion. The target keeps its ID, location, world scale and export bindings. Undo restores its previous samples. The editable copy remains in **Working**.
6. Select the original height again. **Create field… → Raise copy** makes an independent editable result in a new group. It can be used for replacement directly. **Choose registered tool… → Raise brush** applies a local edit to the active field on each click.
7. Use **Export… → Write Battlezone terrain**. Select **Valley** under **Auto-fill from group**. Review the version and assignments, then choose a new destination. To inspect the result, import that file into a second group and optionally check **Add as read-only reference**.
8. Save the project. Keep `Map.sgproj` and its sibling `Map.sgproj.data` folder together. Reopen the manifest to recover the groups, values, original map bytes, editable samples and live quantization links.

## Navigation and editing

| Gesture | Effect |
| --- | --- |
| Wheel | Zoom the view under the pointer. |
| Right drag | Pan in 2D or orbit in 3D. |
| Middle drag or Shift + right drag | Pan the 3D camera and its pivot across the map. |
| WASD + arrows | Enable the checkbox, then use WASD to pan relative to the camera and the arrows to turn and tilt. Keyboard navigation pauses while typing. Right-click the view to return focus. |
| Fit | Reset both cameras. |
| Shift + left click | Sample the active grid. |
| Esc | Cancel the current stroke or request workflow cancellation. |

**3D height** selects the mesh source independently of the active field. For example, keep **height32** as the mesh, select **Clusters/layer0**, enable **Grid** and set the brush radius to zero. Paint indices from 0 to 15. **Surface material** uses texture assignments and masks. **Load material textures…** accepts a folder of numbered PNGs from 0.png through 15.png. Missing images use a palette. **Active field** displays the selected raster on the terrain.

Paint sets a value, including RGB colors in `#RRGGBB` form. Raise and Lower adjust each sample once per stroke. Smooth uses a pre-stroke neighborhood. A rectangular selection clips brush edits. Full-field creation uses the entire input. Replacing a field requires two different editable fields of equal dimensions. Numeric conversions round and clamp where needed. Other element types must match.

## World scale

| Source | Horizontal meters per vertex interval | Meters per height unit |
| --- | ---: | ---: |
| Generic fields | 1 | 1 |
| BZ2 TER versions 0–3 | 8 | 0.1 |
| BZCC TER versions 4–6 | 2 | 1 |

The default for newly imported integer TER heights is 0.1 m per unit. A height of 120 represents 12 m. V2 projects keep their previously saved calibration. For a v2 map still using the old default, set **m / height unit** to **0.1** and apply it once.

**World scale** edits project metadata. Enter positive values for **Spacing (m)** and **m / height unit**, then **Apply scale to group**. For example, a height difference of 40 at 0.25 m per unit gives 10 m of relief. The group preserves the relative alignment of vertex and cluster grids. The two TER defaults both yield a 32 m cluster pitch. Live previews follow their source. Independent snapshots keep the scale they had at creation.

At vertical exaggeration 1, the mesh uses a common scale across all three axes. Changing the exaggeration slider affects only the view. Neither setting rewrites raw samples. **Battlezone terrain** reads grid settings from a matching or explicitly selected TRN. **Battlezone terrain with preview** uses the format defaults.

## Describe a surface in the workflow

Open a copy of **Battlezone terrain** in the graph editor. Rename the height32 Output to **Ground**, set its folder to **Landscape/Geometry** and leave its binding as `height32`. Import Valley. The editable field appears at **Valley → Landscape → Geometry → Ground** and the TER exporter still selects it for height32. Remove an Output to omit that entry. An unconnected or null result contributes nothing. Keep output names unique across the run, even in different folders.

An **Output** passes the original value through to downstream nodes. Its optional text inputs describe how a document host should use that value. Enter a literal, pin a global or connect a string calculation. The runner keeps these descriptions separate from the values returned to the CLI. They are evaluated on creation and excluded from saved live calculations.

| Input | Meaning |
| --- | --- |
| folder | Relative path below the run. A blank folder places fields directly under the run and scalars in **Values**. |
| semantic | Role of the value. See the semantic tables below for the strings the editor interprets. |
| binding | Stable key for exporter auto-fill and material lookups. Use a unique key within the run. |
| sampling | `vertices` checks the declared dimensions. `cells` centers each sample over a rectangular block of vertices. A blank setting skips dimension checks. |
| topology | Geometry provider ID for this field. The initial default is `grid.nw-se`. |
| material | Optional material provider ID. The TER height outputs use `battlezone.ter`. |

### Semantic strings the editor interprets

Semantics are namespaced strings stored on each field and scalar descriptor. Only a known set drives behavior; anything else survives save and reload as an inert label. A field Output with a blank semantic inherits it from its parent live source, or from the field the run was based on, or `core.field` — the generic fallback the editor never acts on. Unknown semantics degrade gracefully: a host that does not understand them still shows the underlying data.

| Semantic | Kind | Meaning |
| --- | --- | --- |
| `core.elevation` | field | Preferred height. The editor opens a project with the first elevation field as the active selection and uses it for the 3D mesh and stamp previews. The new-project height field starts with this semantic. |
| `core.color` | field | Vertex color. Selecting the **Active field** 3D display mode paints the mesh from the first `core.color` field of the height run. |
| `core.field` | field | Generic placeholder for grids with no declared role. Assigned automatically; never interpreted. |
| `core.template` | field | Marks the run's original file as its opaque template, captured as bytes for `@template`. A run accepts at most one; a savable output named `template` with a blank semantic also qualifies. |
| `surface.spacing` | scalar | Calibration role. See the table below. |
| `surface.granularity` | scalar | Calibration role. See the table below. |
| `surface.width`, `surface.height`, `surface.minX`, `surface.firstZ`, `surface.maxZ`, `surface.rowDirection` | scalar | Calibration roles. See the table below. |
| `surface.diagonal` | field | Per-quad mask consumed by the `grid.mask` topology. A nonzero value at the top-left sample of a quad switches it to NE–SW. The editor warns when the Geometry menu offers `grid.mask` for a height run without this field. |

### Calibration

Each import run defines one coordinate frame. The semantic on a scalar Output assigns its role regardless of its name or folder. Supply each role at most once. To calibrate a new grid, add two numeric value nodes and wire each to its own Output. Give one the value 8 and semantic `surface.spacing`, and the other 0.1 and `surface.granularity`. An integer sample of 120 then draws at 12 m, with 8 m between neighboring vertices. For later file overrides, connect the chosen value from the graph to the same Output.

| Scalar semantic | Unit and default |
| --- | --- |
| `surface.spacing` | Positive meters per vertex interval, default 1 |
| `surface.granularity` | Positive meters per stored height unit, default 1 |
| `surface.width`, `surface.height` | Vertex columns and rows. Required for cells, optional for vertices |
| `surface.minX` | First column in grid units, default 0 |
| `surface.firstZ`, `surface.rowDirection` | First row in grid units, default 0. Direction +1 or −1, default +1 |
| `surface.maxZ` | Alternative exclusive top bound. Row zero is at maxZ − 1 and subsequent rows descend |

A 192 × 128 vertex grid and a 12 × 8 cell grid give 16 × 16 samples per cell. The first cell center is 7.5 vertex intervals along both array axes from the first vertex. Partial blocks are rejected. The resolved origin, signed steps and height unit belong to the field descriptor. Applying scale rewrites the `surface.spacing` and `surface.granularity` scalars and rescales the aligned fields in the group. Removing a scalar later leaves the resolved field calibration intact.

Existing graphs with no hints still produce generic fields. To retain the grouped TER tree and calibration in a custom copy of an older importer, copy the declarations from the updated bundled workflow. A single `core.template` output can capture a savable file as opaque bytes for `@template`. The legacy savable output named `template` also works. Only the format adapter interprets the file during export. The editor can import grids without this output.

### Surface geometry and materials

Choose **Geometry of selected 3D height** to change and save the split independently of the current paint target. The grid providers use array coordinates, with the first row at the top.

| Provider | Split |
| --- | --- |
| `grid.nw-se` | Top left to bottom right |
| `grid.ne-sw` | Top right to bottom left |
| `grid.checkerboard` | Alternate by the parity of the source column plus row |
| `grid.mask` | Use a field with semantic `surface.diagonal` in the source run. A nonzero value at the top-left sample switches that quad to NE–SW. Missing samples use NW–SE. |

The preview samples original indices even on a reduced mesh. A reduced quad uses the rule for its first sample. Use a full-resolution mesh for exact per-cell analysis. Unknown provider IDs survive save and reload. The view falls back to the standard grid or the active raster.

Register an `ISurfaceGeometry` with `Surface.Geometry` at host startup. For a split formula, register a `GridGeometry` with a predicate. For a different tessellation, build a mesh from `SurfaceRequest` and return positions in meters, triangle indices and normalized grid coordinates for texture sampling and brush picking. Register an `ISurfaceMaterial` with `Surface.Materials` to supply a world-space color sampler independently. The WPF viewport still picks against a 2D grid and renders triangles. A voxel editor would also need volume storage and a different picking model.

## Pinning inputs and adding scalar types

Pin an input in **Selected** to expose it in **Globals**. Type `$Name` in a text or numeric slot and press Enter to bind an existing global by name. The pinned plug supplies the type and editor, including open, save or directory mode and the filter. A plain string input can share a path global. Compatible file pickers combine their filters. For different concrete types or conflicting picker modes, use separate globals or wire an explicit conversion. An Any input leaves the type unconstrained.

The **Values** palette includes plain strings and the file pickers discovered on registered node inputs. These nodes all use `value` for the input and output. Loading an older workflow upgrades `file.path` and its `path` wires in memory. The next save writes canonical IDs. Keep a copy of the old file if you still need to open it with an older executable.

For a new node or plugin, declare the actual scalar or field type on a port. Pass the plugin assembly to `StandardNodes.Create`. The registry repeats discovery as factories expose new types. Existing factories receive the registered IDs and input and output type arrays. An optional fourth `PortSpec[]` argument provides the input declarations and editor descriptors.

- Use `TypeDisplay.Name` for labels, `TypeDisplay.Token` for serialized scalar types and `TypeDisplay.Id` for generated ID segments. A float uses `Float32` and `float32`. Plugin tokens include the assembly name and full type name.
- A numeric struct implements `INumber<T>` and `IConvertible`. Implement checked creation, invariant parsing and numeric conversions. Supply public static `MinValue` and `MaxValue` fields or properties for range-based operations. Bit packing accepts contiguous unsigned ranges up to 64 bits. Persistent document blobs still require a reviewed layout in `Samples`.
- Declare an editor on the input's `PortSpec`. Use `ValueNodeRegistration.IdFor(type, editor)` to find its Value node. A configurable editor can expose a stable `VariantId` and a separate palette `Label`. File picker IDs use mode and filter patterns, so translating the dialog captions leaves workflows intact. A new visual control still needs a UI implementation in each host.

## Local registry and CLI

Each host resolves `Workflows` relative to its executable. The combined package shares one folder. Separate Visual Studio output folders each have their own copy. To migrate old workflows, copy your `.sgwf` files and any matching `.meta.json` descriptions into the new folder. Keep unique filenames across categories and back up edits before updating the package. Older graphs default to **General**.

In the graph editor, use the **Workflows** tab to load an entry. Set **Current workflow category**, then **Save to registry…** under a new name to keep the original. The category is serialized in the graph. Reopen the field editor's workflow picker to see changes.

**Box as node** saves a reference to the selected workflow by its registry filename without the extension. When sharing a parent workflow, include its child workflows in the receiving program's `Workflows` folder under the same names. Open rebuilds each box from the child's globals and named outputs before reconnecting the wires. A missing child or a reference cycle stops the load so you cannot accidentally save an incomplete parent over the original.

| Category | Bundled workflows | Contract |
| --- | --- | --- |
| General | Noise preview, Highest Score of 3 | Regular graphs and CLI automation. |
| Importer | Battlezone HGT, Battlezone terrain, Battlezone terrain with preview, Create flat height, Create noise, Create noise with live offset | Globals supply files or parameters. Each run creates a new group. |
| Exporter | Write Battlezone terrain, Render height PNG | Return one named image or savable file. The editor asks for the destination after evaluation. |
| Derived | Quantized preview, Raise copy | Return named arrays or scalar values in a new group. Direct quantization and supported output chains stay live. Independent array results are editable snapshots. |
| Tool | Raise brush | Return a padded grid matching the input. A click commits the circular footprint, clipped to the selection. |

For example, run the bundled CLI from the extracted directory in PowerShell.

```powershell
.\StrataGraph.Cli.exe "Noise preview"
.\StrataGraph.Cli.exe "Battlezone terrain" --Map=".\Samples\Valley.ter" --out:version --out:width --out:spacing
```

The second command returns version 6, width 192 and spacing 2 in stdout JSON. The CLI still accepts registered workflows by name. Graphs that need document fields require appropriate fallback branches to run outside the editor.

## Importing a Battlezone 1 map

Choose **Import → Battlezone HGT**. Set **Map** to any file with the map's base name. The importer finds matching HGT, LGT, MAT and TRN files, including mixed-case extensions. An explicit path takes priority over discovery. To import just one layer or ignore a suspect TRN, leave **Map** blank and choose the files individually. At least one HGT, LGT or MAT is required.

Inspect **Layout** before editing. The CLI can report the same decision without printing the fields.

```powershell
.\StrataGraph.Cli.exe "Battlezone HGT" --Map=".\Maps\example.hgt" --out:zoneCols --out:zoneRows --out:source --out:score
```

| Source | How the grid was chosen |
| --- | --- |
| TRN | The BZ1 sidecar gives `[Size]` Width and Depth in meters. Each zone spans 1,280 meters. One valid axis fixes the other from the zone count. Height is a separate reference value. |
| count | Only one factor pair fits the count and minimum edge. |
| heuristic | The chosen grid has the lowest combined seam cost. |
| ambiguous | Multiple layouts tied. The importer picks the closest to square, then the wider grid. Check the result and reimport with a TRN if needed. |

Missing or zero extents allow inference. Fractional zones, trailing bytes, conflicting counts and inconsistent bounds fail the import. The score is a normalized lead over the second-best candidate. A tie scores zero and a forced grid scores one. Treat it as a ranking aid. For example, six identical zones alone cannot distinguish 2×3 from 3×2.

### Building or upgrading a graph

1. Connect each supplied importer's `stack` to **BZ1 Zone Layout** (`battlezone.zone.heuristic`). It replaces the three format-specific heuristic nodes. The headerless importers derive `numZones` from file length. Remove old `zoneCols` and `zoneRows` parameters and take the grid dimensions from Layout. Connect TRN Size/Width, Size/Depth, Size/MinX and Size/MinZ directly in meters.
2. Feed the same columns and rows to each typed **BZ Zone Unstack**. Choose HGT/HG2 for UInt16, LGT for UInt8 and MAT for MatCell. Enable **flipY** to put north at the top. Legacy UInt16 unstack nodes retain their file-order default.
3. Use **BZ1 HGT Split** for elevation and coplanarity flags. Use **BZ1 MAT Split** after unstacking to extract base, next, variant, cap, flip and rotation. The optional symmetry output combines the orientation bits. The importer's MAT stack carries packed cells throughout layout. Material cells cover 2×2 full-resolution samples, so use `cells` sampling for their outputs and `vertices` for elevation and light.
4. The workflow supplies 10 meters per sample, 0.1 meters per elevation unit and the signed map origin. Absent layers produce null outputs and contribute no document fields.

Each candidate uses the same ordered factor pair across all layers. For each shared boundary, the scorer compares differences across the join to changes one sample inside each zone. It averages excess discontinuity per join, normalizes the costs within each layer and sums them. Elevation uses the low 12 bits, lighting uses luma, and material distance compares unordered texture pairs. Flat layers give no preference. Valid TRN bounds bypass seam reads entirely.

The engine retains a stack indexed by `[zone, localY, localX]`. A read-only `IPlugField2D<T>` maps grid coordinates into the stack. The north-up view flips the full grid, including the order of zone rows. Splitting channels also uses lazy indexers. A consumer requesting a native array, including the editor creating an editable snapshot, materializes the requested field.

For other graphs, **Flow → Select by Score** accepts up to three Float64 scores and arbitrary payloads. It returns the selected payload, score and one-based slot. It skips missing and nonfinite scores, keeps the earliest tie and can select the lowest score. Chain score and payload into another selector for more candidates. The bundled **Highest Score of 3** workflow preserves its existing inputs and output.

## Building a live field in a workflow

Use **StrataGraph.exe → Workflows** and load **Create noise with live offset**. Its first named **Output**, Height, creates an editable grid. The output plug on Height feeds a Float32 Add node. The other operand is a float value pinned to Amount. A second named **Output**, Result, collects the sum. When imported, Result becomes a read-only child of the same group. It tracks Height through its persistent ID. Select Result and choose **Edit settings…** to change Amount independently for this instance. Width, height and seed are import-only settings. Pin parameters inside the calculation to expose them in its settings dialog. The graph editor's Globals tab now uses **Browse…** for file or folder globals.

You can branch from one output or combine several same-size grids and chain the results. Each named 2D output forms a boundary. To get two independent editable results, wire each result from its upstream calculation without feeding the first named Output into the second. **Duplicate as editable field** takes a fixed snapshot with no runtime settings or source dependencies. Choosing **Add as read-only reference** imports frozen snapshots.

The document saves a compact recipe for direct quantization. More general chains retain the calculation between output boundaries and the globals used by that calculation. Supported operations include math, comparison, logic, branching, conversion, null handling, extents, quantization, value, vector and packing nodes. Results must keep their sample type and the first source's 2D dimensions. Use pinned simple globals for parameters, and feed each grid through a named Output before combining it. File access, streams, boxed workflows and plugin nodes are excluded from saved live calculations. The importer can still use files upstream of a named Output. Live updates use whole-grid evaluation and can take time for large maps.

### Comparing and branching

A `Bool[*]` plug carries one boolean or a mask of any rank. See [Working with scalar, array and field plugs](ANY-RANK.md) for examples, wiring rules and implementation guidance.

Comparisons return one boolean per position. The operands align on their trailing axes. A row repeats across a grid and a scalar repeats across every element. **Between**, **In Range** and **Not In Range** also accept wired bounds. The bounds are inclusive and a minimum greater than its maximum reports an error.

- **And**, **Or** and **Xor** combine two inputs element by element. **Not** inverts each element.
- **All (AND)** and **Any (OR)** reduce a complete mask to one decision. Use these before Branch to require every path or at least one path to exist.
- **Branch** makes one decision using the first boolean and passes the entire chosen candidate to `value`. An empty or absent condition selects neither candidate.
- **Switch** chooses between `whenTrue` and `whenFalse` at each position in the combined shape. If its mask is missing, it passes through the first available candidate.

## Authoring a workflow

In the workflow editor, open **Globals** and use **Workflow instructions** for guidance that applies to the whole form. The Editor displays it above the inputs, even when there are no globals. Use the **Description** below a global for units, limits or conditions specific to that input. It moves with the global and also describes that input when you box the workflow.

Both fields accept multiline plain text. The workflow stores them as optional `Instructions` on the graph and `Description` on each global in the `.sgwf` file. Blank text is omitted. The registry summary stays in `.meta.json`. Guidance adds no CLI arguments or ports.

- Expose one global per file or parameter. File-path editors get individual browse controls. The graph must handle optional paths left blank.
- In **Battlezone terrain**, **Map** looks for matching `.ter` and `.trn` files in the same folder. Each match takes priority over the corresponding manual path. To choose files yourself, leave **Map** blank, select **TER** and optionally select **TRN**. Without a TRN, the importer uses format defaults.
- Use **Document Field** with `@active`, a field name, a qualified path or a field GUID. Give each user-selectable role a distinct key. A fallback connection supplies data when running independently. Editor bindings override that connection. An unassigned editor input supplies null.
- Use named **Output** nodes with unique names. A 2D result becomes a field. A simple rank-zero value becomes a typed entry under **Values**. Null outputs are skipped. The built-in TER importer also returns a hidden `template` for the original file. A matching exporter reads it through `@template`.
- Export auto-fill checks bindings before matching names in the chosen group. Matching scalar bindings or names initialize globals such as `version`. Switching groups resets the suggested bindings. Review the assignments afterward. Fields from another group may be selected explicitly. The serializer checks required height inputs and dimensions. Use **height16** for BZ2 and **height32** for BZCC.
- With the same version and dimensions, the TER exporter retains source bounds and preserves unassigned optional inputs from the template. Changing version or dimensions creates a fresh map. Convert the fields and cluster resolution before changing format. Replacing a field copies samples by index, without resampling.
- **Load .sgwf…** loads a graph from disk. **Use graph** takes a snapshot from the workflow window. Refresh the snapshot after editing the graph. Use top-level Document Field nodes, named outputs and trusted workflows. Standalone graph loading resolves boxed workflows from the local registry. Their internal nodes must be available to the host.

## Implementation and limits

The engine runs the same graph format in each host. The document layer owns the arrays, per-run IDs, scalars, template bytes and undo history. A workflow plan clones the graph, snapshots bound inputs and evaluates the dependencies of named outputs. Direct save nodes on that path are rejected. Creation commits as one edit if the revision still matches. Undo history, cameras, selections and texture folders are session-local.

The v4 project manifest references little-endian row-major uncompressed blobs in a generation folder. Live quantization stores its recipe. Each imported TER has its own original file. Save publishes the manifest last. V1 through v3 projects open in this build and are written as v4 on the next save. Use **Save as…** for a separate copy if you need to keep using the older editor.

The WPF mesh samples up to 193 points per axis. Picking maps back to the full grid. The CPU material preview samples up to 768 pixels per axis and approximates game UV modes. Large operations can pause the UI. The editor does not regenerate cached terrain normals, slopes or flags after height edits. Check exported copies in-game before replacing production maps.

## Build and test

With the .NET 10 SDK on Windows, run the following in the source directory.

```powershell
dotnet build StrataGraph.sln -c Release
dotnet test StrataGraph.Documents.Tests -c Release
dotnet test StrataGraph.Cli.Tests -c Release
dotnet test StrataGraph.Engine.Tests -c Release
.\publish-portable.ps1 -Destination .\artifacts\win-x64
```

The publish script uses an empty destination so it cannot overwrite a custom registry. The ordinary CLI project build retains the original `stratagraph` assembly name.

The engine tests generate deterministic integer and floating-point TER maps. Workflow tests load the shipped graphs. Discovery tests cover constructibility, stable IDs, plugin isolation and port behavior without fixing the size of the palette. Document tests exercise graph dependency chains, deleting and restoring dependents, frozen copies, live settings, scalar-only projects, blank projects and multi-map export.

The Windows x64 applications were cross-built on Linux. For Windows smoke testing, verify the selected row stays readable when focus leaves the field tree. Enable navigation, click the 3D view and hold an arrow key. Confirm the camera moves and the tree selection stays put. Tab to a text box to check caret movement. In the workflow editor load Battlezone terrain, open Globals and verify the TER picker filters TER files. Check Up, Down and Remove with more than one global. Save a copy with multiline instructions and an input description. Open it under Import, check the line breaks, then switch workflows and verify the guidance changes.
