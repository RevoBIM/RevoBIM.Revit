# Revit Family Recipes: options and C# build brief

First called Family Batch Builder. Updated 22 December 2026.

**Decided:** the tool is called Revit Family Recipes. It is for Drew only for now, using his own Claude Code; a version for others may come later. Family requests from the Family Catalogue will feed it later.

**Built (0.3.0):** the Windows app up to the approved recipe, as one project on .NET 8 (it also runs on newer .NET). Where this brief says `FamilyBatch.App` and `FamilyBatch.Core`, that is now `src/` in the RevitFamilyRecipes folder. **Not built:** the Revit add-in, sections 6 and 7. The live list of tasks is `CLAUDE.md` in the same folder.

## 1. The answer

Yes, it can be built. The recommended design is:

- A **Windows app (C#, WPF)** holds the queue. One card per family, with images, PDFs and notes dropped on it.
- **Claude reads the files and returns a recipe**: structured JSON listing dimensions, parameters, solids, connectors and symbol lines. Claude does not write Revit code in the normal route.
- **Drew approves the dimension table** before anything is built.
- A **C# Revit add-in builds the .rfa** from the recipe with fixed, tested code, flexes it, and reports back to the app.
- **pyRevit / MCP is a second lane**, for families the recipe cannot describe.

Why a recipe instead of letting Claude write a script for each family: a script is a new, untested program every time. A recipe always runs through the same builder, so a fix made for one family fixes every later one. It can also be checked, edited and re-run without paying for Claude again.

## 2. Options compared

| | A. Recipe + C# builder | B. Claude agent over pyRevit MCP | C. Claude writes a script, pyRevit runs it | D. Autodesk's own MCP server |
|---|---|---|---|---|
| How it works | Claude returns JSON; our add-in builds it | Claude drives Revit live, call by call | One .py per family, run by `pyrevit run` | Claude Desktop drives Revit |
| Repeatable | High | Low | Medium | Low |
| Unusual shapes | Limited to what the builder supports | Best | Good | Not established |
| Unattended batch | Good | Weak: long sessions, can wander | Fair: pyRevit's journal route can stop on a prompt | Not designed for it |
| Revit versions | 2023-2027 (we compile them) | Depends on the server | Whatever pyRevit is attached to | 2027.2 only |
| Needs pyRevit | No | Yes | Yes | No |
| Verdict | **Build this** | **Add later as lane 2** | Fallback only | Rule out for now |

Also ruled out: Autodesk's cloud Automation API. It avoids opening Revit, but needs an Autodesk developer account and sign-in, which breaks the "no login" aim.

### Existing projects worth reading first

- **ArchSmarter FamFab** (github.com/kilkellym/ArchSmarterFamFab, MIT). C# add-in: image -> Claude -> JSON -> Revit geometry. Closest match to option A and proof the idea works. Its README says it takes one image, has no connectors or nested families, and leaves dimensions and constraints to be added by hand. Those gaps are exactly what MEP needs. Read its schema and generator; keep the MIT notice if any code is reused.
- **RVTSS** (lobehub.com/mcp/souhaibsmadi42-rvtss_mcp, MIT). pyRevit MCP server with family tools: templates, parameters, parametric box, dimensions, flex test, save. The page lists no tool for creating connectors in a family. Candidate for lane 2.

## 3. "No login": what is and isn't possible

The app itself needs no account and no server. **Claude always needs credentials**, so build three interchangeable providers behind one interface, `IRecipeProvider`:

| Provider | Setup | Use for |
|---|---|---|
| **Claude Code** (default for Drew) | Claude Code installed and already signed in. The app runs `claude -p` and never sees the login | Drew's own PC |
| **API key** | Key pasted once, stored in Windows Credential Manager. Billed per use | Colleagues, or anything distributed |
| **Manual** | None. The app exports a prompt and files; the user runs them in a Claude chat and imports the JSON | Zero setup; also the best way to test |

Rules from Anthropic's Claude Code legal page (read 22 December 2026):

- Developers building products should use API keys.
- An app may not offer Claude.ai login, route requests through users' plan credentials on their behalf, or store or handle those credentials.
- A person may sign in to the unmodified Claude Code program with their own plan.
- Shipping Claude Code inside a product brings extra conditions.

So: personal use through Drew's own Claude Code looks like the ordinary case. If the tool goes to other companies, switch them to API keys and re-read that page first. Do not bundle Claude Code; detect it.

Claude Code details that affect the code:

- `--output-format json` with `--json-schema` returns the recipe in `structured_output`. Check `is_error` and that `structured_output` exists.
- `--bare` ignores the plan login and needs an API key. The docs say bare will become the default for `-p` later, so keep the provider swappable.
- Allow only the `Read` tool, with the job folder as the working directory. Datasheets are untrusted input and must not be able to trigger anything.
- Pass the prompt on stdin and the arguments through `ProcessStartInfo.ArgumentList`. Keep the schema compact, as Windows limits command-line length.

**Cost by API key (estimate, not measured):** about 30,000 tokens in and 8,000 out per read is roughly $0.28 on Opus 5.6 ($4 / $20 per million) or $0.14 on Sonnet 5.6 ($2 / $10). Allow two or three reads per family. Log the real figure per job.

## 4. Architecture

```
FamilyBatch.App (WPF, .NET 10)
   queue, review, settings, recipe providers
        |  named pipe (JSON messages) + job folder on disk
FamilyBatch.Revit (add-in, one build per runtime)
   pipe listener -> ExternalEvent -> builder -> flex -> save -> report
        |
FamilyBatch.Core (shared, no Revit references)
   recipe classes, validation, units, job state, settings
```

| Project | Target | Covers |
|---|---|---|
| Core | netstandard2.0 | everything |
| App | net10.0-windows | the desktop app |
| Revit | net48 | Revit 2023, 2024 |
| Revit | net8.0-windows | Revit 2025, 2026 |
| Revit | net10.0-windows | Revit 2027 |

- Compile each Revit target against the **oldest** version it covers.
- Autodesk is moving Revit 2025/2026 from .NET 8 to .NET 10. Test the net8 build on updated installs.
- Revit 2027 changed the all-users add-in folder. Use the per-user folder or check the 2027 notes.
- The .NET 10 SDK is needed alongside the installed .NET 8 SDK.

**Reuse:** the Family Harvester's `Core/Revit/UI` split, its `BIM_Family_*` stamping and `PreviewViewId` thumbnail save; the Family Catalogue's planned named-pipe link; the RevoBIM theme, shrink-to-drawer and dark/light behaviour from `claude/RevoBIM theme reference.md`. Settings and logs go in `%APPDATA%\RevoBIM\family_batch_builder.*`.

**Why a named pipe, not pyRevit Routes, for lane 1:** Routes is documented as a draft with no authentication. A pipe can be restricted to the current Windows user. If lane 2 uses Routes, bind it to 127.0.0.1 and set a token.

### Job folder (the source of truth, so a crash loses nothing)

```
Jobs\<job>\
   inputs\          original images, PDFs, DXF
   recipe.v1.json   what Claude returned
   recipe.json      after Drew's edits
   build.json       result per step, flex results, warnings
   out\<Family>.rfa, preview.png
```

States: `Draft -> Reading -> NeedsReview -> Approved -> Building -> Built / BuiltWithWarnings / Failed`.
Claude reads can run in parallel (default 2). Revit builds run strictly one at a time.

## 5. The recipe

Rules that matter more than the exact field names:

1. **All lengths in mm.** The builder converts once, at the Revit boundary (`mm / 304.8`).
2. **Every dimension carries its evidence**: file, page, the text read, and `read`, `calculated` or `assumed`.
3. **Missing is allowed, guessing is not.** An unknown value is `null` plus an entry in `questions`. The app will not approve a family with an open question.
4. **Geometry refers to named planes, never raw coordinates**, so parameters drive it.
5. **Schema version** in every file.

```json
{
  "schema": 1,
  "family": {
    "name": "BGL_MEQ_VEN_Example Unit",
    "category": "OST_MechanicalEquipment",
    "host": "none",
    "template": "Metric Mechanical Equipment.rft"
  },
  "parameters": [
    { "name": "BIM_Length", "kind": "length", "instance": false, "value": 1000,
      "evidence": { "file": "datasheet.pdf", "page": 2, "text": "A = 1000", "basis": "read" } },
    { "name": "BIM_Width", "kind": "length", "instance": false, "value": 650,
      "evidence": { "file": "datasheet.pdf", "page": 2, "text": "B = 650", "basis": "read" } },
    { "name": "BIM_Height", "kind": "length", "instance": false, "value": 270,
      "evidence": { "file": "datasheet.pdf", "page": 2, "text": "H = 270", "basis": "read" } },
    { "name": "BIM_Spigot Diameter", "kind": "length", "instance": false, "value": 200,
      "evidence": { "file": "datasheet.pdf", "page": 2, "text": "dia. 200", "basis": "read" } },
    { "name": "BIM_Spigot Length", "kind": "length", "instance": false, "value": null,
      "evidence": null }
  ],
  "planes": [
    { "id": "left",   "axis": "x", "centredPairWith": "right", "parameter": "BIM_Length" },
    { "id": "front",  "axis": "y", "centredPairWith": "back",  "parameter": "BIM_Width" },
    { "id": "top",    "axis": "z", "from": "level", "parameter": "BIM_Height" },
    { "id": "midZ",   "axis": "z", "equalBetween": ["level", "top"] }
  ],
  "solids": [
    { "id": "body", "type": "box", "x": ["left", "right"], "y": ["front", "back"],
      "z": ["level", "top"], "subcategory": "Body", "detail": ["medium", "fine"] },
    { "id": "spigot1", "type": "cylinder", "startFace": "right", "direction": "+x",
      "centre": { "y": "centreFB", "z": "midZ" },
      "diameter": "BIM_Spigot Diameter", "length": "BIM_Spigot Length" }
  ],
  "connectors": [
    { "id": "supply", "domain": "duct", "shape": "round", "hostSolid": "spigot1", "face": "end",
      "system": "Global", "flow": "Bidirectional", "diameter": "BIM_Spigot Diameter",
      "description": "Supply Air" }
  ],
  "symbols": [],
  "types": [ { "name": "Standard", "values": {} } ],
  "questions": [
    { "field": "BIM_Spigot Length", "ask": "Spigot length is not dimensioned on the sheet." }
  ]
}
```

Built-in plane ids, always present: `level`, `centreLR`, `centreFB`. This sample is deliberately not buildable yet: the spigot length is missing, so the app must hold it at NeedsReview.

### Version 1 shapes

Box, cylinder, extruded profile, revolve, void cut, and a nested family by name. Sweeps, blends and swept blends come later. Anything else is reported as "not supported by the recipe" and offered to lane 2; never silently simplified.

### Archetypes

Give Claude a short list of known patterns to fill in before it invents a layout. This should be the biggest single gain in reliability.

- Box unit with spigots (MVHR, AHU, FCU)
- Inline round or rectangular item (attenuator, damper, valve)
- Face-based plate with back box (socket, switch, detector)
- Ceiling item with neck (grille, diffuser)
- Vessel with pipe connections (cylinder, buffer, pump)

Include **house rules** in the prompt: BGL_ naming, `BIM_` parameters, shared parameter GUIDs, subcategories, materials. Attach one good existing recipe per archetype as an example.

## 6. Building in Revit

Order for each family, one new family document per job:

1. `NewFamilyDocument(template)`; set the category; load shared parameters.
2. Parameters and starting values, then formulas.
3. Reference planes; equality and labelled dimensions. `Regenerate()`.
4. Solids; **lock faces to planes** with alignments. `Regenerate()`.
5. Connectors last, linked to their diameter / width / height parameters.
6. Symbol lines, subcategories, visibility by view and detail level.
7. Types.
8. **Flex test**, then reset, stamp, thumbnail, save, close.

**Flex test:** set each driving length to about 80% and 125%, then change several together. After each, regenerate and measure solids and connectors against the expected position. Do it in a transaction that is rolled back. A family that builds but fails to flex is `BuiltWithWarnings`, never `Built`.

### Already learned in the MVHR build (21 December, Revit 2023)

- Connectors inside a non-shared nested family are no use to the host. Put them in the host family.
- A host connector **can** sit on a nested spigot's end face, with no hidden boxes or extra planes. The working code is in `Update MVHR v4` in `ClaudeBuilder.extension`: it tries instance-face and rebuilt symbol-face references and checks where the connector landed. Port it, including the check.
- `CONNECTOR_DIAMETER` was linked to the family parameter with `AssociateElementParameterToFamilyParameter`.
- Collar size should follow spigot size through a formula, not be fixed.
- A clearance zone depth had to be guessed at 600. That is what `questions` is for.
- A Revit 2024 family could not be read from 2023. **Families do not go backwards**, so build in the oldest version needed.

### Running unattended

- Launch the chosen `Revit.exe`; wait for the add-in to announce itself on the pipe. Use a time-out.
- Do all Revit work through `ExternalEvent`. Check the `Raise()` result; never clear the queue on Pending.
- Handle dialogs through `DialogBoxShowing` and warnings through `IFailuresPreprocessor`. Log every one that was dismissed.
- Sign the add-in, or Revit's security prompt will stop the first launch.
- One failure must not stop the batch. Close the document without saving and carry on.
- Restart Revit every 25 families (setting) and resume from the job folder.
- Never close a Revit session the app did not start.
- Check that family templates are installed for each version, and let the user pick the folder.

## 7. Symbols

| Kind | How | Verdict |
|---|---|---|
| Plan / elevation lines inside a 3D family | `NewSymbolicCurve` on a subcategory; 3D hidden at coarse, symbol shown | Version 1 |
| Generic annotation or detail item | Lines, arcs, filled regions and fixed text in an annotation template | Version 1 |
| Annotation nested in a 3D family (sockets, detectors) | Build the symbol first, then load and place it in the parent | Version 1; makes the queue dependency-aware |
| Tags with live labels | No API route for creating a label was found. Nest a small label family and link its parameter, or start from template tags that already contain the labels | Unproven; test early |

**Built in 0.2.0 and 0.3.0: Sketch symbol.** Drew draws the symbol, or makes the linework from a DWG, DXF, PDF or picture, and places text and labels. The builder uses that linework exactly; Claude only matches each label to a parameter. The build rules, and the label workaround still to be proved, are in `CLAUDE.md` task 4.

Source quality order for symbols: **sketch, then DWG or DXF, then vector PDF, then image.** Exact lines can be read from the first two in code, with Claude only naming and grouping them. From an image Claude has to redraw, so always show it over the original for approval.

**Annotation or detail item:** a generic annotation keeps its size on paper; a detail item scales with the model, can stretch with parameters and can be nested in the family. The tool suggests one from the category and Drew decides. Line styles he creates become object styles with their colour, weight and pattern.

A symbol card needs its own fields: size on paper, origin point, line style, and whether it scales with the view.

## 8. The app window

*Early sketch. The window Drew then asked for, and that was built in 0.1.0, replaces it: a master list, an Add family page and a recipe page. File names above also changed: basis\ and symbols\ replace inputs\, and recipe.claude.json replaces recipe.v1.json.*

- **Left:** queue with thumbnail, name, category, state and warning count. Drop a folder to make one card per subfolder.
- **Middle:** the datasheet viewer. Clicking a dimension jumps to the page it came from.
- **Right, tabs:** Dimensions (value, source, confidence, editable), Solids, Connectors, Symbols, Log.
- **Family or Symbol** switch on each card; target Revit version; output folder; archetype override.
- **Buttons:** Read all, Approve, Build approved, Stop after current, Retry failed.
- **First-run check:** Revit versions found, add-in loaded, templates found, Claude provider working, pyRevit found (only needed for lane 2).
- House theme, dark/light button and shrink drawer, top right. Version in the usual place.

## 9. Build order for the C# builder

Each stage must work in live Revit before the next starts.

**Stage 0: prove the risky part.** Core + add-in only, no Claude and no app. A ribbon button loads a hand-written `recipe.json` and builds one box with one spigot and one connector, then flexes it. Run in Revit 2023 and one of 2025-2027.
*Pass: every flex measurement is within 0.5 mm.*

**Stage 1: batch.** App shell, job folder, named pipe, Revit launcher, ten hand-written recipes in a row, one of them deliberately broken.
*Pass: nine built, one failed with a clear reason, no clicks in Revit.*

**Stage 2: Claude.** Manual provider first, then Claude Code, then API key. Review screen with evidence.
*Pass: on five real datasheets, every value marked "read" matches the sheet, and missing values appear as questions.*

**Stage 3: symbols.** Symbolic lines, generic annotations, nested symbols, DXF and vector PDF input.

**Stage 4: extras.** Lane 2 through pyRevit MCP, multiple types from a size table, hand-off to the Family Catalogue.

The app parts of Stages 1 and 2 are done. Next is `CLAUDE.md` task 1, then Stage 0. The prompt to paste is at the end of `CLAUDE.md`.

## 10. Decisions for Drew

1. **Oldest Revit version to build in?** Default: 2023, opened upwards for newer projects.
2. ~~Who will use it?~~ Decided: Drew only for now.
3. **First three test families?** Suggested: the MVHR (known flex results), a socket with a plan symbol, and a grille.
4. **Does RevoBIM Nightshift already run Revit unattended?** It is on Drew's PC but not in the project notes. If it does, reuse its launcher.

## 11. Not proven yet

- The app has been run under Wine, not on real Windows or with the real Claude Code. Nothing in Revit has been compiled or run; Stage 0 exists to test it.
- Locking arbitrary faces to planes through the API is the likeliest thing to fail; box and cylinder first.
- How accurately Claude reads poor scans is unknown. Organic shapes (WCs, basins, pump casings) will be simplified at best.
- Costs are estimates.

## Sources

- Claude Code non-interactive mode: https://code.claude.com/docs/en/headless.md
- Claude Code legal and compliance: https://code.claude.com/docs/en/legal-and-compliance
- Claude pricing: https://platform.claude.com/docs/en/about-claude/pricing
- FamFab: https://github.com/kilkellym/ArchSmarterFamFab
- RVTSS: https://lobehub.com/mcp/souhaibsmadi42-rvtss_mcp
- pyRevit batch run: https://pyrevitlabs.notion.site/Batch-Process-Revit-Models-d2c336a656684e2ebbc12371b70ac109
- pyRevit Routes: https://pyrevitlabs.notion.site/pyRevit-Routes-HTTP-API-79ef6d4a77b04aca9be6f4e46ffa728e
- Revit Public MCP Server setup: https://help.autodesk.com/cloudhelp/ENU/ADSKMCP-RevitMcp/files/ADSKMCP_RevitMcp_setting_up_revit_mcp_server_html.html
- Revit 2027 API changes: https://rvtdocs.com/2027/whats-new/
- Revit 2025/2026 move to .NET 10: https://aps.autodesk.com/blog/call-preview-testing-revit-20262025-migration-net-10
- MVHR build: project chat "Revit family build request", 21 December 2026
