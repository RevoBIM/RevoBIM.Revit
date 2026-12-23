# Revit Family Recipes: handoff to Claude Code

WPF app for one user (Drew). Read `README.md` for what it does and `docs/Brief.md` for the full plan and the Revit build rules. This file says what is true now and what to do next.

## State
- Version 0.6.0. `src/` is the app, `tests/` the bench. No NuGet packages; keep it that way unless Drew agrees. Two bundled files in `src/Native`: `pdfium.dll` (PDF) and `ACadSharp.dll` (DWG and DXF; MIT, version 3.8.95, compiled unmodified from github.com/DomCR/ACadSharp because NuGet was blocked). Swapping the second for the NuGet package is fine if Drew agrees.
- Written in a cloud session on Linux. The C# was compiled with the .NET 8 compiler against the real WPF assemblies and the app was run under Wine: all 171 bench checks passed, one of them a line drawn with a real mouse.
- **Task 1, 23 December 2026, on Drew's PC:** built with the .NET 11 SDK with no fixes needed; `Build.cmd` works; the bench passes on real Windows (170 checks; the 171st, the real mouse one, only runs with `RFR_SHOTS` set and something to move the mouse, and was not run). `tools\publish.ps1` and the **Family Recipes** button (`Commands\FamilyRecipesCommand.cs`, add-in 0.181.0) are in. The button has not been pressed in Revit yet, and the checks by hand in task 1 are still Drew's to do.
- **Never yet done:** run with the real Claude Code, or built anything in Revit.

## Where it sits
Part of the `RevoBIM.Revit` repository, in `RevoBIM.FamilyRecipes\`, like `RevoBIM.Catalogue` and `RevoBIM.NightShift`. The repository's own `CLAUDE.md` holds the house rules and wins on Revit code, ribbon, git and installer. This file covers only this folder; paths here are relative to it.

- The window is its own exe because it needs .NET 10, while the add-in for Revit 2023 and 2024 is .NET Framework 4.8. Do not compile it into `RevoBIM.Revit.dll`. The user opens it from a ribbon button in the add-in, and the Revit builder (task 4) lives in the add-in.
- In the RevoBIM Tools installer since 0.4.1, as its "recipes" task, with .NET inside it. Not in `RevoBIM.Revit.sln`.
- `source\repos\RevitFamilyRecipes`, beside the repository, is an older copy put there by mistake on 23 December 2026. Never work in it.

## Layout
| File | Job |
|---|---|
| `Core/Models.cs` | Job, settings, disciplines, log |
| `Core/JobStore.cs` | One folder per family; `.familyrequest` export and import; `Rules.Problem` |
| `Core/Previews.cs` | PDF pages through `pdfium.dll`, images |
| `Core/Recipe.cs` | recipe.json, its checks and edits |
| `Core/ClaudeReader.cs` | Runs `claude -p`; behind `IRecipeProvider` |
| `Core/Sketch.cs`, `SketchDraw.cs` | Symbol model (`.symbol` JSON), all drawing, the PNG beside it |
| `Core/Tracer.cs`, `DwgImport.cs`, `PdfVectors.cs`, `SketchImport.cs` | Underlays and linework from DWG, PDF and pictures |
| `Core/Sketches.cs` | Describes sketches to Claude; puts the exact sketch into the recipe |
| `Core/SymbolBuild.cs` | Suggests annotation or detail item, stretches sizes (`Flex`), writes `build`, `objectStyles` and `sizes` for the builder |
| `Core/RequestMail.cs` | Unsent `.eml` draft for a request |
| `UI/SketchCanvas.cs`, `SketchWindow.*` | The Sketch symbol window |
| `UI/CategoryIcons.cs` | Category symbols, and discipline icons and colours, drawn from the Catalogue's `FcIcons.cs`, which both project files link. Never copy or redraw them; `FcIcons.cs` must keep needing nothing but `FcCore.Hangers` |
| `UI/ColourPicker.cs` | Swatch, palette and RGB box |
| `UI/RequestWindow.cs` | Request form, opened with `--request` |
| `UI/Ui.cs` | XAML loading, theme, window chrome and drawer, message window |
| `UI/MainWindow.*`, `EditorView.*`, `AttachmentPane.*`, `RecipeView.*` | List, Add family, file columns, recipe check |
| `Data/` | disciplines.json, prompt.md, recipe.schema.json |

## Rules to keep
- XAML is embedded and loaded at run time, so there is no `x:Class` and no events in XAML. Wire them in code.
- `DynamicResource` for every brush. Brush keys end in `Fill`, style keys in `Style`; they share one dictionary, so never the same name.
- Every window goes through `Chrome` (theme button, version, shrink, close at top right).
- A family's folder is the truth. Files are written to a temp name, then moved.
- The tool never asks for, reads or stores a Claude login. Claude gets the `Read` tool only: datasheets are untrusted.
- `.familyrequest` files come from other people. Keep the checks in `JobStore.Import`.
- Claude never redraws a sketch. It returns only `labels` (symbol file, label id, parameter); `Sketches.Into` adds the linework to `symbols[].sketch`.
- Sketches are y up with the origin at the insertion point. A generic annotation is in paper mm; everything else is in real mm (`SymbolSketch.RealSize`). Text sizes, line weights, dash patterns and wrap widths are always paper mm. Saving writes a new file, so Cancel is always safe.
- Missing sizes are questions, never guesses.
- The bench must set `RFR_HOME` to a temp folder before anything else, so real jobs are never touched. Add a check for each bug fixed.
- Bump `<Version>` and `CHANGELOG.md` with every release.

## Do these in order. Stop after each for Drew to look.

### 1. Build and prove it on Windows
`dotnet build`, then `dotnet run --project tests`, then `Build.cmd`. Fix what breaks. Check by hand: dropping files from Explorer, dragging from Outlook, Paste snip after Win+Shift+S, a real datasheet over 20 pages, a second monitor at another scale, F11 and the shrink button. In Sketch symbol: every tool, typed lengths, box select both ways, undo, wheel zoom and middle-button pan; one of Drew's own DWG symbols, one CAD-made PDF and one scan through **Make linework from it**. DWGs were only tested with a file written by ACadSharp itself, so real AutoCAD files matter here.

Then add `tools\publish.ps1` in the style of `RevoBIM.Catalogue\tools\publish.ps1` (build, bench, copy to `publish\`; `-Deploy` copies to `%AppData%\RevoBIM\FamilyRecipesApp\`), and a **Family Recipes** button on the add-in's Family Tools panel that opens the deployed exe, or says how to get it if it is missing. Follow how the add-in opens its other apps. Icon: `src\Assets\icon.png`, with a dark version to match the other tools. Build all five Revit configurations.

### 2. Real discipline groups and icons (done 23 December 2026, 0.6.0; Drew still to look)
- `src/Data/disciplines.json` follows the Catalogue: names and order from `FcTree.DisciplineOrder` (`FcCore.cs`), what goes where from `TsCore.cs` (Transfer Single). If either changes, change it here too; the bench holds the expected list.
- Icons and colours are not in the file: `DisciplineIcons` takes them from the linked `FcIcons.cs` by name, and the colours are the `Catalogue...Fill` brushes in `Ui.cs`, copied from `FcTheme.cs`.
- Left out: Tags (not built from datasheets, and labels are unproven) and categories only Revit itself makes. Fire Protection is only under Mechanical & Plumbing, as in the library.
- `Disciplines.Settle` moves a saved family or a request to the discipline that holds its category.

### 3. First real recipe
Run one simple family with a real datasheet. Confirm: `--json-schema` works with the installed Claude Code; `--allowedTools` and `--disallowedTools` behave; PDFs are read; the evidence page numbers are right. Improve `prompt.md` from what comes back. Then try five varied datasheets and compare every value by eye.

### 4. Revit builder (Stage 0 in `docs/Brief.md`)
Build it as a tool in the existing `RevoBIM.Revit` add-in (`Commands\`, `Tools\FamilyRecipes\`), following that repository's `CLAUDE.md`, rather than as a second add-in. A ribbon button loads an approved `recipe.json`, builds one box with one spigot and one connector, flexes it and writes `build.json`. Prove it in Revit 2023 and one newer version before adding shapes. Add the thin button to the RevoBIM ribbon tab.

#### Sketched symbols (after the box works)
Each drawn symbol in the recipe carries everything needed: `build` (what to make), `objectStyles`, `sizes`, and `sketch` (the exact items). Do not work anything out again from the drawing.

**What to make** (`build.familyType`)
| Type | Template and units | Notes |
|---|---|---|
| generic annotation | Generic Annotation, paper mm | Never stretched |
| detail item | Detail Item, real mm | Reference planes and parameters |
| symbolic lines | Drawn in the family itself with `NewSymbolicCurve`, real mm, in the view named by `hostView` | Planes are the family's own |

- Convert with mm / 304.8. No other scaling. `drawnAtScale` is only how it was previewed.
- `insideFamily` true: load the symbol family into the host, place it at the origin in `hostView` (plan, front or side) and show it only at the ticked detail levels. False: save it as its own family beside the host.
- Autodesk's rules on nesting: annotations take only annotations; detail items take detail items and generic annotations; model families take all of them.

**Line styles** (`objectStyles`)
- `subcategory` null is the category itself. Otherwise find or make the subcategory with `Categories.NewSubcategory`, then set `LineColor`, `SetLineWeight(n, GraphicsStyleType.Projection)` and `SetLinePatternId`.
- Items name their style in `Style`; match it to `style`, then give the curve that subcategory's projection graphics style.
- Make a `LinePatternElement` from `patternSegments` (dash, space, dot; sizes in paper mm). Reuse one of the same name only if its segments match, otherwise add a number to the name.
- `builtIn` OST_InvisibleLines is Revit's own style; never create it.
- Filled regions: `Fill` is the colour of a solid `FilledRegionType`; make one type per colour. `Masking` true is a masking region.
- **Check in a project:** load the family into a project that already has a subcategory of the same name. Revit is expected to keep the project's settings, so the colour may differ there. Tell Drew what happens.

**Stretching** (`sizes`)
- For each plane make a reference plane at `at` on `axis`. `bothSides` true: a second plane at minus `at`, an equality dimension through the centre plane, and one dimension across both labelled with the parameter. False: one labelled dimension from the centre plane.
- Lock every line end that lies on a plane (within 0.01 mm) to it. The middle of an arc keeps its place between its ends.
- `FollowX` / `FollowY` on an item ("plane id" then + or -): the whole item keeps its shape and its distance from that plane (- is the twin). Lock it with a fixed dimension.
- A circle entry in `sizes` is a diameter label.
- Inside a family, link the nested symbol's parameter to the host parameter of the same name with `AssociateElementParameterToFamilyParameter`. Type and instance must allow it: a nested instance parameter is the safest.
- Flex to 80% and 125% and compare each line with `Flex.To`, which is the reference for what should happen. Locking detail lines through the API is unproven; do one rectangle first.

**Text and labels**
- Text becomes text notes with a text type of the same settings. **Check text height first:** the app treats Revit's text size as the height of the capitals. Print one 2.5 mm text from Revit, compare it with the sketch, and correct `SketchDraw` if it differs.
- **Labels: prove this before building on it.** No Revit API call was found that creates a label. Autodesk's documented manual workaround is to nest a small annotation family that holds one label, then link its parameter to the host family's parameter. Try the same through the API: Drew makes one label family by hand per text type and justification; the builder loads it, places it at the label position and links the parameter. A detail item cannot hold a label directly, so it needs this route anyway. If it cannot be linked, stop and show Drew. Never replace a label with fixed text silently.
- A label's prefix, suffix, spaces and break may need to live in the nested family too.
- Delete the template's instruction note.

### 5. Join them up
Named pipe between app and add-in; launch the Revit version chosen in the footer; build approved recipes one at a time; set `JobStatus.Built`; add an output folder setting. Then remove the "stops at the recipe" wording from the Build prompt. `RevoBIM.NightShift` and `Tools\NightShift\` in `RevoBIM.Revit` already start Revit with a job and do the work in the add-in; reuse that way of working if it suits.

### 6. Family request in the Family Catalogue (done 23 December 2026, not yet tried by Drew)
- Drew chose the email route: the `.familyrequest` is attached to a draft, up to 20 MB, to the address in `FcRequest.To` (the Catalogue's `FcCore.cs`). `--folder` still works if a shared folder is wanted later.
- The hook is now `RevoBIM.Revit\Tools\FamilyCatalogue\FcRequestForm.cs`, compiled into the add-in and the Catalogue app; `FcRequestUi.Start` in `FcExtras.cs` is the button. Without the deployed exe it falls back to the checklist email.
- `Rules.RequestMissing` is the one list of what a request must have. `JobStore.CheckPackage` is the trial import before the email opens.
- Still to do: test on a colleague's PC, and in the new Outlook, which may open the draft as a received message.
## First prompt for Drew to paste
> Read RevoBIM.FamilyRecipes\CLAUDE.md and its docs\Brief.md. Do task 1 only: build it, run the bench, fix anything that fails, add the publish script and the Family Recipes ribbon button, then open the app so I can try it. Commit when it all builds, and tell me what you changed. Do not start task 2 until I say so.
