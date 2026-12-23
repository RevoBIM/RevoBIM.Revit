# Revit Family Recipes

Queue up Revit families with their datasheets and symbols, have Claude turn each into a recipe, check it, then build them in Revit.

**Version 0.6.0 stops at the checked recipe. The Revit builder is the next stage.**

## Build it
1. Unzip somewhere outside OneDrive or Desktop Connector.
2. Double click `Build.cmd`. It needs a .NET SDK, 10 or newer, and an internet connection the first time.
3. The tool opens. The .exe is in the `App` folder; copy that whole folder wherever you like.

Or open `RevitFamilyRecipes.sln` in Visual Studio and press F5.

For the **Family Recipes** button in Revit (RevoBIM tab, Family Tools), run `tools\publish.ps1 -Deploy`. It runs the bench, then puts the tool where the button looks: `%APPDATA%\RevoBIM\FamilyRecipesApp`.

## Before the first build of families
Claude Code must be installed and signed in: run `claude` once in a terminal. If `ANTHROPIC_API_KEY` is set on the PC, Claude Code may bill that key instead of your plan.

## Sketch a symbol
On the family page, press **Sketch symbol**. Where the green lines cross is the insertion point.

- **Build as** sets what it becomes. A generic annotation is drawn in paper millimetres and stays the same size on the sheet. A detail item is drawn at real size and can stretch. The tool suggests one from the category.
- **Edit styles** opens the line styles: colour, weight, pattern, and New style. They become Revit object styles.
- To make a detail item stretch, use **Ref plane** (RP) on the edge that moves and give it a parameter. Type a new **Size now** to test it. Set **Follows** on arrows and labels that should ride along with an edge.

- Shortcuts are as in Revit: MD modify, LI line, TX text, DE delete, ZE zoom to fit. Type a length while drawing, hold Shift for straight, Space to turn.
- To trace a file, attach it to the family first, then pick it under **Underlay**. Set its width, or press **Scale by two points** and type the true distance.
- **Make linework from it** is exact for DWG, DXF and PDFs exported from CAD. For scans and pictures it is a trace, so check it.
- A **Label** shows a sample value here. Its "What it is for" note is what Claude reads to choose the parameter.

## Requests from the Family Catalogue
**Request content** in the Family Catalogue (the app, and the large and docked windows in Revit) opens the request form. It is this tool, started with `--request` from `%APPDATA%\RevoBIM\FamilyRecipesApp`; a PC without it gets the old checklist email. When the form is complete it writes a `.familyrequest` file and opens an email with it attached. Save the attachment, then drag it onto the list here or use **Import request**.

Requests made on a PC are kept in its `%APPDATA%\RevoBIM\Family requests`.

## Where things are kept
| What | Where |
|---|---|
| Families, files and recipes | `%APPDATA%\RevoBIM\RevitFamilyRecipes\Jobs` |
| Settings | `%APPDATA%\RevoBIM\revit_family_recipes.txt` |
| Debug log | `%APPDATA%\RevoBIM\revit_family_recipes_debug.txt` |
| Discipline list and icons | `disciplines.json` beside the .exe, editable without a rebuild |

## Shortcuts
Ctrl+N add, Ctrl+V paste a snip, Ctrl+wheel zoom, F11 full screen, Ctrl+Shift+H shrink, Esc back.
