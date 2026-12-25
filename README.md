StrataGraph
================

Node based terrain editor for multiple games utilizing node graph interface similar to visual shader tools.

Supported Game Formats:
* Battlezone II & Battlezone Combat Commander
  * TER - Terrain
    * Version 0 (BZ2)
    * Version 1 (BZ2)
    * Version 2 (BZ2)
    * Version 3 (BZ2)
    * Version 4 (BZCC)
    * Version 5 (BZCC)
    * Version 6 (BZCC)

## Field editor and portable workflows

Open **Field editor…** from the workflow toolbar or launch **StrataGraph.Editor**. Choose **Import… → Battlezone terrain** and select `Samples/Valley.ter`. Use **New** for an empty project and **Open…** for saved field projects. Try **Battlezone terrain with preview** for a live quantized layer, or **Create flat height** for a grid of your own. See the [editor guide](EDITOR.md) for grouped imports, derived fields, map navigation, scale, export bindings and workflow authoring.

With the .NET 10 SDK installed on Windows, run `./publish-portable.ps1` in PowerShell to publish both editors and the CLI to a fresh folder with one shared `Workflows` registry. The bundle requires the x64 .NET 10 Desktop Runtime.
