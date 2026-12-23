# Markup to RVT: build brief

Version 3, 23 December 2026. First called PDF to RVT. Nothing is built yet.

Version 3 is fitted to the RevoBIM.Revit repository after reading CoordScape's link code. Not everything named here has been read; where something is only taken from `CONVERSION.md` or project notes, it says so.

## 1. What it is

Drew selects plans in Revit and sends them to a Windows app. Each plan gets its own PDF or DWG, lined up to the grids. The app and Claude work out what is drawn, Drew corrects it, and the add-in builds it as real elements. Existing services can be pulled in, edited on the plan and pushed back.

**Four rules everything else follows**

1. **Code measures, Claude interprets.** Positions come from the drawing's own lines. Claude names, groups and judges; it never supplies a coordinate.
2. **Claude never writes to Revit.** It fills in a build list. Fixed, tested code builds from that list.
3. **Drew's corrections are locked.** Claude can question them, not change them.
4. **Missing is a question, never a guess.** An item without a size, height or family cannot be built until it is answered or given a default Drew chose.

## 2. The workflow

### Step 1: Send plans from Revit
- Select plans in the Project Browser, or tick them in a list, and press the ribbon button.
- Per plan, a **snapshot**: view id, name, level, scale, crop and direction (so rotated plans work); grids and levels; the plan's background linework, linked models included.
- Per project, a **catalogue**: system types, duct / pipe / tray / wall types and sizes, loaded families and types with pictures, worksets, phases.
- Floor and ceiling plans first. Sections and elevations later, as a source of heights.

### Step 2: Link the drawings
- The left panel lists the plans sent. Drop a PDF or DWG on each, or drop them all and let the app suggest matches from file names and title blocks. Drew confirms.
- Pick the page. Draw a box round the plan if the sheet also holds legends, details or a second plan.
- A plan can take more than one drawing, for floors split across match lines.

### Step 3: Align and scale

| Tool | What it does |
|---|---|
| **Auto grids** | Finds grid bubbles, matches their names to Revit's, and fits all of them at once |
| **Two points** | Two points on the drawing, then the same two on the plan. Snaps to intersections, ends and corners |
| **Common elements** | For drawings without grids: match columns, cores or wall corners |
| **Set scale** | From the sheet scale, a known dimension, or DWG units |
| **Fine tune** | Nudge, rotate, and a fade slider between drawing and Revit |
| **Copy alignment** | Use one sheet's fit on others with the same layout, then check each |

- Show the **error in mm at every matched grid**. Starting limits, to tune on real drawings: green to 10 mm, amber to 25 mm, red above.
- Always check with a third point that was not used for the fit.
- Scale is the same in X and Y. If the drawing is stretched more one way, say so; do not hide it.
- **Accept** locks the alignment. Nothing is scanned before that.

### Step 4: Choose discipline and sub-discipline
Ventilation, then supply / extract / fresh air / exhaust, and so on. This decides what the scan looks for, the categories offered and the defaults: types, systems, workset, heights, insulation. Saved as a **profile** for later jobs. One drawing can be run again for another discipline.

### Step 5: Scan and mark up

**Ducts**
- Pick one example line or colour, or let the scan suggest which linework is ductwork.
- Works on single-line runs, and on double lines by pairing the edges into a centreline.
- Sizes are found in nearby text and leaders: `800x400`, `800 x 400`, `Ø315`, `315 dia`. A size carries along the run until a reducer or a new size.
- The preview is a **double line at true width**. Drag points and edges, split, join, delete, redraw, change size, set height, mark set-ups and set-downs.
- On double-line drawings the drawn width is compared with the size text. A mismatch is flagged.

**Air terminals, accessories and equipment: smart select**
1. Click or box one symbol on the drawing.
2. The app finds every matching shape, turned and mirrored ones too. This is geometry matching in code, not Claude.
3. Claude suggests what it is, from the shape, nearby text and the legend.
4. Drew confirms the category, then picks a **family and type loaded in the live project**, with picture and search.
5. Untick any wrong matches. The rest are ready to place, turned as drawn.
6. The match is saved to the **symbol library**, so the next drawing from the same consultant starts recognised.

A family that is not loaded is shown as a question. Loading it from the Family Catalogue can come later.

**Heights**
- Read from notes where they exist (`BOD 2700`, `FFL+3000`), otherwise the profile's default for that system. Starting default: 2700.
- Each height records what it means: bottom, centre or top.
- Runs that cross at the same height are flagged.

### Step 6: Claude's second pass
Press **Go**. Claude reviews the corrected layout and lists its findings: size jumps without a reducer, dead ends, terminals not joined, missing heights, odd systems, symbols missed. Each is accept or reject. Nothing changes silently.

### Step 7: Push
- Summary first: counts by category, open questions, anything that will be skipped.
- The add-in checks the grids and levels have not moved since the snapshot, then builds.
- Results return to the app: green built, amber built with a warning, red refused with Revit's own message. Click one to find it on the drawing or in Revit.

### Pull, and changes on both sides
- **Pull** brings the chosen categories already on the plan into the app at true size, to see, join to and edit.
- Every item shows its state: new, changed here, changed in Revit, in step, or deleted on one side.
- **Changed on both sides:** show both versions and let Drew choose. Never overwrite silently.
- A pull is safe at any time. A push only ever comes from a button.
- Items this tool did not make can be edited, but only the changed properties are written back. Elements in linked models are read-only.

## 3. Colours in the preview
Green = confident. Amber = check. Red = question to answer. Blue outline = locked by Drew. Each state also has an icon, because drawings are full of colour already.

## 4. PDF and DWG
Both become the **same internal linework** (lines, arcs, text, colour, layer, block), so every later tool works on either.

| Source | What helps | What to watch |
|---|---|---|
| **DWG / DXF** | Real layers, text, blocks. A block name finds every copy at once | Units and origin can be wrong. Xrefs may be missing. Objects from AutoCAD MEP or similar may need exporting to plain AutoCAD first |
| **PDF with markups** | Each markup is usually its own object, with points, colour and text | Flattened markups become ordinary lines |
| **Vector PDF** | Exact lines, often layers | Some CAD fonts plot as lines, so sizes are not text. Send a crop to Claude to read |
| **Scan** | Usable as an underlay | No exact lines. Trace by hand, Claude reads sizes |

The app says which kind each file is as soon as it is dropped in. Use the DWG whenever there is a choice.

## 5. Claude
- The app runs Drew's own signed-in **Claude Code** (`claude -p`), as Revit Family Recipes is written to do (`src\Core\ClaudeReader.cs`, not yet run with the real program). It never asks for, reads or stores a login.
- Signed in that way, usage comes off Drew's plan limits (Anthropic help page, update of 7 October 2026). Scan by region, keep results, never re-send what has not changed, and show usage per drawing.
- If other people use the tool, switch them to API keys and re-read Anthropic's Claude Code legal page first.
- **Claude receives** an image of the region and a list of numbered candidates from the code (run 14, text 52, symbol group 3).
- **Claude returns** JSON that refers only to those numbers: which text sizes which run, what a symbol is, the system, a confidence and a short reason. Any number it invents is rejected.
- `Read` tool only, in the job folder.
- **Project rules** Drew saves ("blue is supply", "sizes are W x H") go with every request. That is how corrections carry forward; Claude does not learn from them by itself.
- Drawing content goes to Anthropic: check client confidentiality terms. Everything must also work by hand with Claude switched off.

## 6. How it fits this repository

### What CoordScape already gives us (from its code)
- **The link is files, not a named pipe.** Revit writes a `.live` file and the viewer watches it. The viewer writes a `.do` file (`CsAsk`: verb, ids, text); a `FileSystemWatcher` raises an `ExternalEvent`; Revit writes the answer to `.done` (`CsAnswer`). Files are written whole, then moved into place.
- `DocumentChanged` collects the ids added, changed and deleted. This is the base for "changed in Revit".
- `CsEdits` has verbs for families with pictures, place, move, copy, rotate, split, rejoin, parameters, show in Revit and undo. It asks again what is allowed before changing anything.
- `CsLive.cs` is compiled into both sides and never touches the Revit API. Follow that pattern.

`CONVERSION.md` lists CoordScape 1.12.0 as **not yet tried in Revit**. Ask Drew which parts he has seen work before relying on them.

### What it does not do
- `CsSession` is built round a `View3D`: a plan is turned away or the last 3D view used instead. Plans need their own snapshot.
- It has no verb to create ducts, fittings or takeoffs.
- It takes one ask at a time through one file. A push of a whole floor needs a build list file and one ask that names it.

### Suggested shape
**A separate app using the same link pattern**, not a mode in the Revit Viewer. The viewer is a 3D web page; this needs a precise 2D drawing canvas, snapping and PDF / DWG reading. To be confirmed with Drew in stage 0.

| Part | Where |
|---|---|
| App: .NET Framework 4.8, WPF, own solution, as the other apps | `RevoBIM.MarkupToRvt\` |
| Logic with no Revit and no window, with a `--selftest` | the app's `Core\` |
| Add-in side | `RevoBIM.Revit\Tools\MarkupToRvt\` |
| Shared, Revit-free: link, build list, answers | `Tools\MarkupToRvt\`, linked into the app |

At release it also needs: a line in `installer\tools.txt`, an installer task, a `tools\publish.ps1`, a row in `CONVERSION.md`, and the logo easter egg.

### Job folder
Keeps the work, so a crash loses nothing: `%AppData%\RevoBIM\MarkupToRvt\Jobs\<project>\`

```
snapshot.json, catalogue.json
views\<view>\source\       copy of the PDF or DWG
views\<view>\align.json
views\<view>\claude.json   what Claude returned
views\<view>\build.json    the approved list
views\<view>\result.json   what Revit did
```

### Build list (sketch)
Revit internal coordinates in mm, converted once at the Revit boundary (`mm / 304.8`).

```json
{
  "schema": 1,
  "view": "<UniqueId>",
  "items": [
    { "id": "D-014", "kind": "duct", "system": "Supply Air", "type": "<duct type>",
      "size": { "w": 800, "h": 400, "basis": "read", "from": "text 52" },
      "height": { "mm": 2700, "ref": "bottom", "basis": "default" },
      "points": [[12500, 8200], [18900, 8200]],
      "confidence": "high", "locked": false },
    { "id": "T-003", "kind": "airTerminal", "family": "<family>", "type": "<type>",
      "at": [18900, 9400], "rotation": 90, "joins": "D-014", "locked": true }
  ],
  "questions": [ { "item": "D-021", "ask": "No size found near this run." } ]
}
```

### Reuse

| From | Use |
|---|---|
| `Tools\CoordScape\` | The link, change tracking, family list with pictures, placing, parameters |
| `Tools\ClickToRvt\` (`C2rBuild`, `C2rConnect`) | Creating and joining ducts, pipes, trays, walls and more at the nearest project type and size |
| `Tools\Extend3D\ExtEngine`, `Tools\MepLink\MlCore`, `Tools\SystemOffset\SoModel`, `Tools\MatchOffset\MosModel` | These files contain duct creation or elbow, takeoff or reducer calls. Read them before writing any fitting code |
| `Tools\DuctAccessoryResize\` | Finding and writing size parameters; `W x H` turned round |
| `Tools\MepSystemManager\` | Batch, halve on refusal, retry once, read back at the end |
| `Tools\ClashAnalysis\` | Checking changes for clashes |
| `Helpers\RevoTransaction.cs`, `ModelGuard.cs` | Every change to the model |
| `RevitFamilyRecipes` repository, beside this one: `PdfVectors`, `DwgImport`, `Tracer`, `Previews`, `SketchCanvas`, `ClaudeReader` | PDF, DWG, canvas and Claude. Written for **.NET 8**, so check each file and its two libraries (`pdfium.dll`, `ACadSharp.dll`) work on .NET Framework 4.8 before choosing it |

## 7. Building in Revit
1. Levels and grids (only when building from 2D).
2. Straight runs.
3. Equipment, then air terminals.
4. Bends, reducers and takeoffs from the type's routing preferences. Branches take off the uncut main. If the duct type's preferred junction is not a tap, say so.
5. Accessories: cut the run, place, join, prove the join.
6. Read everything back: size, height, system, connected.

- One `TransactionGroup` per plan, so one undo. A sub-transaction per junction, so one refusal costs one junction.
- Every element is stamped with its build list id in Extensible Storage. **A revised drawing updates, adds or offers to delete**; it never duplicates. Anything changed in Revit since is asked about.
- Elements go on the workset in the profile.
- A family that needs a face or ceiling and finds none is placed on the level if it allows that, otherwise reported.

## 8. Disciplines, in order

| Discipline | Builds | Extra problem |
|---|---|---|
| Ventilation | Ducts, terminals, accessories, equipment | Heights, tight fittings |
| Pipework and drainage | Pipes, valves, equipment | Single-line only, falls, risers |
| Electrical | Fixtures, lighting, boards, tray | Mostly symbols, so suits smart select. Wall hosting. Circuits later |
| Structure | Columns, beams, slabs, walls | Sizes often in schedules |
| Architecture | Walls, doors, windows, floors, ceilings, roofs | Storey, sill and head heights are not on a plan. Roofs need sections |

**Building from 2D only:** start from an empty project. The first drawing sets the grids, Drew types the levels, each floor aligns to those grids. Heights come from sections, elevations or Drew. Expect a good base model, not a finished architectural one.

## 9. The window
- **Left:** plans, each with its drawing, state and number of open questions.
- **Middle:** canvas. Revit background, drawing and preview as three layers with fade sliders. Wheel zoom, middle-button pan.
- **Right:** changes with the step: Align, Discipline, Scan, Review, Push. The selected item's properties below.
- **Bottom:** Revit link, Claude state, progress, and one main button for the next step.
- **Top right:** dark / light button (Auto follows Revit's canvas), version, shrink, full screen, close. Shrink slides the window down to a floating top bar and its button turns into a green up arrow. Every window has it.
- RevoBIM theme as the other tools. Undo for everything.

## 10. Build order
Each stage must work in Revit before the next starts.

| Stage | Build | Pass |
|---|---|---|
| **0. Prove Revit** | Report on reuse. Then a hand-written build list: three ducts at 2700, a bend, a takeoff, a reducer, one air terminal | Joined in 2024, sizes and heights read back right, one undo removes it. Then 2023 and one of 2025-2027 |
| **1. Send and align** | Snapshot, catalogue, PDF and DWG, all alignment tools, pull existing ducts to look at | Three real drawings within 10 mm at a grid not used for the fit |
| **2. Ducts by hand** | Double-line preview, editing, push, pull, conflict choice | One real floor traced and built without touching the JSON. A duct moved in Revit shows as changed after a pull |
| **3. Ducts by scan** | Run tracing and size matching in code | On five real drawings, record how many runs and sizes are right before correction |
| **4. Claude** | First and second pass, questions, project rules | Better than stage 3 on the same five, with no change to a locked item |
| **5. Smart select** | Shape matching, family picker, symbol library, terminals, accessories, equipment | Every copy of three symbols found on a real drawing, wrong matches listed |
| **6. Revisions** | Update from a new issue of a drawing | No duplicates, Revit edits kept |
| **7. More disciplines** | Pipework, electrical, structure, architecture, building from 2D | One at a time, same tests |
| **8. Design review** | Section 13: resize, then add, then reroute | On one finished floor the calculated figures are right, and accepted resizes land on the existing elements with their connections kept |

Stages 0 to 2 already give a useful tool. Stage 8 needs only stages 0 to 2 and the Claude link from stage 4, so it can come earlier if Drew wants.

## 11. Not proven yet
- Fittings, takeoffs and inline accessories through the API, on this template's duct types. Stage 0 tests it.
- The Family Recipes PDF and DWG code on real drawings, and on .NET Framework 4.8.
- Whether it reads PDF markup objects as well as page lines.
- Getting a plan's background out of Revit. Try a DWG export of the view first and prove its coordinates match.
- Speed on busy drawings, and how much plan usage a full floor takes.
- How accurate the scan is. Promise no figure until stage 3 measures it.

## 12. Decisions for Drew
1. The duct type, supply system type and air terminal family and type to test with.
2. Is 2700 to the bottom or centre of duct, and the same for every system?
3. Three to five real drawings: a marked-up PDF, a CAD-made PDF and a DWG.
4. Separate app, or a mode in the Revit Viewer? Suggested: separate.
5. For design review: is Drew the designer on these jobs, or modelling someone else's design?

## 13. Design review (later)
Works on what is **already modelled**, no markup needed. Pull a system or floor, let Claude review it, accept suggestions on the plan, push the changes to the **same Revit elements**.

1. **Pull** the plan plus what it does not show: sizes, heights, airflow, lengths, fittings, connections, spaces, ceiling heights, nearby structure and services.
2. **Check readiness.** List missing airflow, open ends and unconnected parts first. Without airflow, sizing advice is off, not guessed.
3. **Code calculates** velocity, pressure loss, critical path, balance and aspect ratio. The pyRevit tool Duct Analysis has this maths. It has not been converted here; ask Drew for it.
4. **Claude judges** what matters, why, and what to change.
5. **Suggestions show on the plan**, old in outline and new in colour, with figures before and after, the rule and its source, confidence, and knock-on effects.
6. **Accept, edit or reject.** Figures are worked out again after each, and suggestions it affects are refreshed.
7. **Push.** Elements are changed, not deleted and redrawn, so ids, tags and parameters are kept where Revit allows. Anything replaced is listed.

| Change | Examples | Difficulty |
|---|---|---|
| **Resize** | Velocity too high, oversized, poor aspect ratio | Lowest |
| **Add or swap** | Missing balancing damper or access door, gentler bend, better takeoff | Medium |
| **Move or reroute** | Shorter index run, fewer bends, avoiding a clash | Highest. Everything joined on has to follow |

**Rules**
- Every number comes from code, never from Claude.
- Limits come from a rules file Drew approves: limit, where it applies, source, edition, date checked. Claude can propose a rule; it is not used until approved. Client limits override it.
- Say which is which: a standard's requirement, good practice, or Claude's opinion.
- CIBSE and similar guides are licensed. Store limits and references, not copied text.
- It advises; it does not sign off. Fire and smoke dampers, pressurisation and other life-safety items are flagged for the responsible designer and never applied automatically.
- Check accepted changes for clashes before pushing.
- Log each suggestion, the decision, who made it and when. Export it as a change list. If the design is someone else's, that list is the default output and push stays locked until they agree.

## Sources
- Claude plan usage with `claude -p`: https://support.claude.com/en/articles/15036540-use-the-claude-agent-sdk-with-your-claude-plan
- This repository: `CLAUDE.md`, `CONVERSION.md`, `Tools\CoordScape\`, read 23 December 2026
- Claude project notes: Revit Family Recipes, Family Batch Builder - brief, Duct Analysis, Duct Accessory Resize
