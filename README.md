StrataGraph
===========

A node-based terrain editor for multiple games, using a node-graph interface similar to
visual shader tools.

## Supported game formats

* **Battlezone II** and **Battlezone: Combat Commander**
  * **TER** — terrain
    * Version 0 (BZ2)
    * Version 1 (BZ2)
    * Version 2 (BZ2)
    * Version 3 (BZ2)
    * Version 4 (BZCC)
    * Version 5 (BZCC)
    * Version 6 (BZCC)
  * **TRN** — mission / terrain configuration (BZ2 / BZCC)
  * **WAT** — water layers
  * **SKY** — atmosphere / sky
  * **ATM** — legacy atmosphere (predecessor of SKY)
* **Battlezone** (original) and **BZ98R**
  * **TRN** — mission configuration (BZ1 / BZ98R)
  * **HGT / MAT / LGT** — zoned terrain height / material / lighting

## Dependencies

* [`BZMapTools`](Deps/BZMapTools) - parsers for the Battlezone map data formats.

## Field editor and portable workflows
*This section may be inaccurate as the Editor's design is in flux.*

Open **Field editor…** from the workflow toolbar or launch **StrataGraph.Editor**. Choose
**Import… → Battlezone terrain** and select `Samples/Valley.ter`. Use **New** for an empty
project and **Open…** for saved field projects. Try **Battlezone terrain with preview** for
a live quantized layer, or **Create flat height** for a grid of your own. See the
[editor guide](EDITOR.md) for grouped imports, derived fields, map navigation, scale, export
bindings and workflow authoring.

With the .NET 10 SDK installed on Windows, run `./publish-portable.ps1` in PowerShell to
publish both editors and the CLI to a fresh folder with one shared `Workflows` registry. The
bundle requires the x64 .NET 10 Desktop Runtime.
