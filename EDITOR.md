# StrataGraph Field Editor

The WPF editor opens independently or from **Field editor…** in the node graph toolbar. The Windows x64 preview requires the .NET 10 Desktop Runtime. Extract it before running **StrataGraph.Editor.exe**. Keep the DLLs beside the executable.

## Try a map in five minutes

1. Open **Samples/Valley.ter**, a synthetic 192 × 128 V6 map. It has four material slots, three masks, water flags and a 12 × 8 cluster grid. It contains no game assets.
2. Select **Terrain/height32**, choose **Raise**, set the amount to 5 and paint in either pane. The raster updates while dragging. Release to update the mesh and record one undo step. Use **Ctrl+Z** and **Ctrl+Y** to undo and redo.
3. Set levels to 10, minimum to 0 and step to 10. Click **Add live preview**. The top view still edits floating point values. The lower view now shows the nearest of 0, 10, …, 90. Edit the source again. Select the preview in the field list and use **Bake preview into source** only if you want to commit that quantization. Bake is undoable.
4. Select **Clusters/layer0**, enable **Grid** and switch **3D appearance** to **TER material IDs + alpha**. Set the radius to zero and paint an index from 0 through 15. Try the UV, symmetry and scale grids. **Load TER textures…** accepts a directory of numbered PNGs from 0.png to 15.png. Missing images use colors keyed to material ID. Textures are session settings.
5. Reselect **Terrain/height32**, choose **Select** and drag a rectangle. Load **Samples/Raise.sgwf**, adjust Amount and click **Apply as filter**. Only the selection changes. Clear the selection, choose **Workflow**, set the radius to 6 and click once to stamp the same graph locally.
6. Load **Samples/RenderHeight.sgwf** on the height field and click **Export workflow file…** to create a PNG. The same graph runs in the graph window with its Perlin fallback.
7. Save as a field project. Close, reopen and use **Export TER…** to write a separate map. This export uses the native TER bindings. Reference fields, copies and previews are independent unless you explicitly bake or write their results into native fields.

## Working in the editor

- Use the mouse wheel to zoom and right drag to pan the raster or orbit the terrain. **Fit** resets both views. The splitter resizes the panes. Shift-click reads the sample into the value control. Esc cancels a stroke or a running workflow.
- Paint sets an exact value. RGB accepts #RRGGBB. Raise and Lower adjust a sample once per stroke. Smooth averages available neighbors in a 3 × 3 window from the pre-stroke field. Brush radii are in active-field samples. Selections clip edits and reset on field changes.
- The active field controls editing in both views. **3D height** independently chooses the elevation source. For example, edit an alpha mask with the original heights as geometry. **Active field** drapes the raster over that geometry.
- **Add reference…** imports a read-only snapshot of another project or TER. Set the 3D height to its elevation and leave the target active in 2D to compare. Sampling uses each field's signed domain transform. The editor assumes compatible world units. It does not infer a registration between unrelated games.
- **New** creates a Float32 height grid. For a new map without an imported TER, use a serialization workflow to produce a game file. Direct TER export needs an original map.

## Connecting workflows

Use **Inputs → Document Field** in the graph editor. Set its field key to `@active`, a unique short name, a qualified path such as `Terrain/height32`, or a persistent field GUID from the manifest. The field key can be pinned to a string global. Supply a wire on **fallback** for independent graph or CLI execution.

Connect results to named **Output** nodes. In the editor, choose **Use graph** to take a snapshot from the graph window or **Load .sgwf…** to load a saved built-in workflow. Refresh the snapshot after graph changes. The parameter boxes edit the snapshot's globals with invariant numeric formatting. Only run trusted workflows. Saved workflows with custom registered subgraphs need the graph host to resolve those nodes.

| Action | Contract |
| --- | --- |
| Apply as filter | Output named Result or @active targets the active field. Other names select fields by key. Outputs must match target type and dimensions. One transaction covers all writes. |
| Add outputs as fields | Each named 2D output becomes a new editable field under Results. Different resolutions cover the active field's footprint. Check the inherited semantic when crossing data types. |
| Workflow tool | Click to run on a clipped square plus padding. Only the circle inside the selection is committed. Inputs must use the same grid. Return the entire padded array. Global normalization and other nonlocal filters belong in full-field mode. |
| Export workflow file | Return one named ImageMap8 or ISavable. The editor encodes PNG or writes the supplied payload. The file dialog chooses the destination. |

The editor clones the graph, disconnects bound fallback branches, keeps the named outputs and their upstream nodes and runs the existing WorkflowRunner. This keeps unrelated graph sinks out of the edit. Use top-level Document Field nodes. Direct save nodes on a filter path are rejected. Snapshot creation and committing occur on the document thread. Evaluation runs on a worker and a revision check rejects stale changes.

## Project format and implementation

Keep **Map.sgproj** and **Map.sgproj.data/** together. Copy both when moving a project. Use Save As when renaming. The v1 JSON manifest lists IDs, types, roles, signed sample spacing, origin, dimensions, TER bindings and quantization dependencies. The sidecar contains a generation directory of little-endian, row-major uncompressed blobs, plus the original TER if present. Derived fields rebuild lazily. Save publishes the new generation by replacing the manifest last. Undo history, selections, cameras, loaded graphs and texture folders are session-local.

| Project | Responsibility |
| --- | --- |
| StrataGraph.Engine | Document Field node, existing graph runner and shared TER import conversion |
| StrataGraph.Documents | Typed fields, brush logic, domain transforms, project I/O, TER adapter, workflow bridge and history |
| StrataGraph.Editor | WPF application, raster and grid canvas, terrain viewport, material preview and tool interactions |
| StrataGraph.Documents.Tests | Headless regression tests and generated TER fixtures |

The document owns its arrays. Read an element as field[x,y], use Read&lt;T&gt;() for the engine's [y,x] plug interface, or take a Snapshot for isolated work. Edits capture 32 × 32 tiles on first write, support multiple fields and roll back on disposal without Commit. History retains up to 64 edits. Derived fields currently implement uniform quantization. The source revision invalidates their caches.

TER import uses the bundled BZMapTools and the graph's top-first conversion. Native heights remain signed Int16 or Float32. Export starts from the original source, masks individual flags and texture slots, and preserves the source bounds. V6 uses the supplied codec's high two bits for UV mode, middle three for symmetry and low three for scale. Unchanged exports return the original bytes. Modified maps are reserialized, with additional handling for legacy spare bytes. Check a copy in-game before replacing a production map. Height edits do not regenerate cached normals, slopes or flags automatically.

## Build and verification

On Windows with the .NET 10 SDK, open StrataGraph.sln or run these commands from the solution directory.

```powershell
dotnet build StrataGraph.sln -c Release
dotnet test StrataGraph.Documents.Tests -c Release
dotnet run --project StrataGraph.Editor
dotnet run --project StrataGraph
```

The original engine tests also expect test/workflow.sgwf, test/TERR 3/river.ter and test/TERR 5/hotshot.ter outside the supplied source archive. The new tests use generated maps and the included rectangular sample.

## Scope of this implementation

This is a first working slice. The WPF surface uses a mesh capped at 193 samples per axis and a CPU-generated material preview capped at 768 pixels per axis. Picking maps back to the full field. Vertical relief is normalized for display. Blending, anti-tiling, triplanar mapping and wall projection are illustrative. They have not been calibrated against the game shaders. The bundled reader also leaves the draft outer compression flag unsupported.

Large maps can pause the UI during loading, saving, full-field refresh and mesh rebuilding. Smooth takes a whole-field snapshot. Workflow brushes currently stamp once per click. The profile is implemented in C# for TER. General profile discovery, persistent workflow-derived fields, object editing, comparison overlays, automatic normal regeneration and GPU shaders remain future work.

## Verification for this build

Cross-built on Linux with the .NET 10.0.100 SDK and Windows desktop targeting enabled. The full nine-project Release solution built with zero errors. Existing nullable and test analyzer warnings remain. The standalone Windows x64 app was published as a framework-dependent GUI executable. WPF interaction and game rendering were not run on Windows.

| Suite | Passed | Failed |
| --- | ---: | ---: |
| Documents | 14 | 0 |
| CLI | 33 | 0 |
| Engine | 287 | 17 |
| Original engine baseline from the supplied ZIP | 287 | 17 |

The failing engine test names matched the baseline exactly. Sixteen failures require the three omitted fixtures. One filename test expects Windows-invalid punctuation to be stripped on Linux. No original tests were disabled. The two palette test files now expect the added Document Field node.

Headless checks cover generated TER versions 0–6, grid bounds, spare bits, vertical orientation, V6 settings, project persistence, corrupt blob rejection, transactions, rollback, stale workflow results, masked stamps, PNG and fallback execution. The rectangular Valley sample is tested through import, a selected-area graph edit, save, reopen, export and reimport.

For Windows smoke testing, follow the seven steps above, then check that a 3D click lands on the same sample as a 2D click, an interrupted stroke rolls back, and closing a dirty project prompts for a save. Check the material preview against the game before using it for UV decisions.
