# Markup to RVT: build brief

Version 4, 23 December 2026. The tool is called **Markup to RVT**, everywhere: app, window title, ribbon button, Start menu. (First called PDF to RVT; do not use that name.)

**Decided by Drew:** it is a **separate Windows app**, not a Revit window and not a mode in the Revit Viewer. Plans are pushed to it from Revit, all the modelling work is done in it, and the result is pushed back. Revit's side is only a button, the link and the builder. What has been built so far is in this folder's `CLAUDE.md`.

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
- Per project, the **catalogue**: everything the project has to model with (below).
- The button opens the app if it is closed, or adds the plans to the job already open in it.
- Floor and ceiling plans first. Sections and elevations later, as a source of heights.

#### The catalogue: all the project's content and systems, in the app
Nothing in the app is typed from memory or hard-coded. Every type, size, system and family offered comes from the open project.

| From Revit | In the app |
|---|---|
| Duct and pipe **system types**, with classification, abbreviation and colour, and the systems already in the model | Offered when a system is assigned to a colour on the drawing (step 5). A switch shows runs in the drawing's colours or the project's own system colours |
| Duct, flex duct, pipe, cable tray and conduit **types**, with their routing preferences and allowed sizes | Choose the type; see which bend, takeoff and reducer it will use; sizes not in the project are flagged |
| **All loaded families and types** that can be placed, by category, with picture, size, connectors and how each is hosted | Family browser with search, category filter and favourites, used by smart select and for placing by hand |
| Insulation and lining types, materials | Profile defaults |
| Levels, grids, worksets, phases, rooms and spaces | Alignment, heights, where new elements go |

- It covers **every category from the start**, not only ventilation, so later disciplines need no new link.
- Read once per project, then only what has changed. Pictures come as they are needed, so a large project does not hold up the first push.
- **Refresh** brings in a family or type loaded in Revit since. Kept with the job, so work can go on with Revit closed; the app then says how old the list is.
- Checked again at the push: a type deleted since is a question, never swapped silently.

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

**Systems: by the colour on the drawing** (decided by Drew, 23 December: systems are set in the app, not in Revit)
- The app lists every colour found on the ductwork, with a swatch and how many runs use it. Drew assigns a system to each colour once: blue is Supply Air, green is Extract Air.
- Every duct of that colour gets that system, and so do the fittings, flex and air terminals joined to it. Changing the colour's system changes them all.
- The systems offered are the project's own system types, from the catalogue.
- The colour is read by code from the linework. Claude may suggest a system for a colour from the legend; Drew confirms it.
- A colour with no system is a question, and its ducts are not pushed.
- One run can be given another system by hand, and is then locked. Joined runs with different systems are flagged.
- Drawings with no useful colours (black and white, or one colour): assign by layer, or by selecting runs.
- The colour list is saved with the profile, so the next drawing from the same consultant starts filled in.

**Air terminals, accessories and equipment: smart select**
0. Where symbols are tagged (`SG 006`, `EG 012`, `LVR 001`), the app lists each tag once with its count, and Drew picks a **family and type per tag** in the app (decided 23 December: air terminals differ, and the family is chosen in the markup tool). All with that tag take it. One can be changed by hand. Untagged symbols, or tags still `TBC`, go through the steps below.
1. Click or box one symbol on the drawing.
2. The app finds every matching shape, turned and mirrored ones too. This is geometry matching in code, not Claude.
3. Claude suggests what it is, from the shape, nearby text and the legend.
4. Drew confirms the category, then picks a **family and type loaded in the live project**, with picture and search.
5. Untick any wrong matches. The rest are ready to place, turned as drawn.
6. The match is saved to the **symbol library**, so the next drawing from the same consultant starts recognised.

A family that is not loaded is shown as a question. Loading it from the Family Catalogue can come later.

**Heights**
- Some drawings give heights from the **slab above** and not the floor ("50 mm from slab", "25 mm in ensuites"). A height therefore also says what it is measured from: the level, or the underside of the slab. The slab's underside is read from the model, linked structure included; where none is found it is a question.
- Read from notes where they exist (`BOD 2700`, `FFL+3000`), otherwise the profile's default for that system. Starting default: 2700.
- Each height records what it means: bottom, centre or top.
- Runs that cross at the same height are flagged.

**When the ductwork is already modelled: apply the comments** (decided by Drew, 23 December, for the first example)
- The existing ducts, fittings, accessories and terminals on the plan are pulled as **elements**, with their id, size, height and system, and shown over the drawing. The drawing's own ductwork is not scanned into new ducts: that would build everything twice.
- The app lists every comment with its place. Claude proposes what each one means and which pulled element it is about, by number; Drew accepts, corrects or rejects it.
- An accepted comment becomes a change to those elements: remove, move, flip, resize, change height, change family or type, or a new piece joined to what is there. A comment that asks something, or whose element is not certain, is a question.
- Heights, systems and types come from the model unless a comment changes them.
- Where the drawing and the model differ and no comment says why, it is listed for Drew and nothing is changed.
- A removal is always shown by name in the push summary, with what it leaves open at the ends.
- Each comment keeps its state: to do, accepted, done in Revit, refused, or not for the model.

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

### What the first example showed (23 December 2026)
Two A0 sheets at 1:50 covering one lower ground floor, read with the bundled `pdfium.dll`:
- **The ductwork is in the drawing, not in the markups.** It is vector linework with exact colours: extract `0099CC`, dirty extract (EX) `BD2E00`, fresh air intake `0000FF`, supply `66CC00`, equipment `FF00FF`. Ducts are double lines with a dashed centreline; walls and furniture are greys.
- **The markups are review comments** (26 on one sheet, 105 on the other): text boxes, callouts, clouds, circles, pencil. Their blue is also `0000FF`, the same as fresh air intake, so markups must be kept apart from the drawing by kind, never by colour.
- **Comments change what is to be built**: omit, move, flip, a new route drawn in pencil. The app lists each comment with its place; Claude proposes what it means; Drew accepts or rejects it; it is ticked off when done. The wide red pencil strokes look like comments already dealt with: ask Drew.
- **The text is real text.** Sizes carry the system (`150ø EX`, `200ø S`), which checks the system given by the colour. A mismatch is flagged.
- **No grids are shown.** Alignment has to work from wall corners, with the 1:50 scale as a check.
- One plan, two sheets, joined at a match line. The strip hatched beside the match line repeats the other sheet and must not be built twice.
- The sheet also holds details, legends and a key plan with the same colours. Only what is inside the box drawn round the plan is scanned.
- The legend gives colour to system, so it can suggest the system table.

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

### Shape
**A separate Windows app using the same link pattern** (decided). The Revit Viewer is a 3D web page; this needs a precise 2D drawing canvas, snapping and PDF / DWG reading. It has its own exe, icon and Start menu shortcut, and opens without Revit to carry on with a saved job.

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
job.json, catalogue.json, favourites.json
link.json, asks\, answers\  how the app and Revit talk
pictures\<id>.png           family pictures, as they are needed
views\<view>\plan.json     the plan: level, scale, direction, crop, grids, rooms
views\<view>\lines_*.mrl   its linework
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
| **1a. The app and the push** | The Markup to RVT app itself: window, saved jobs, Revit link. Push several selected plans; each shows its Revit background, grids and existing ducts. The whole catalogue, with the family browser | Three plans pushed at once from a real project appear in the app. Every system type, duct type and placeable family in the project is listed, counts matching Revit's. A family loaded afterwards appears on Refresh |
| **1b. Link and align** | PDF and DWG under each plan, all alignment tools | Three real drawings within 10 mm at a grid not used for the fit |
| **2. Ducts by hand** | Double-line preview, editing, push, pull, conflict choice | One real floor traced and built without touching the JSON. A duct moved in Revit shows as changed after a pull |
| **2b. Comments on a modelled floor** | Read the PDF's comments as objects, list them with their place, link each to pulled elements, push the accepted changes. Meanings chosen by hand, or proposed by Claude. The list, the meanings and Claude's link are written (app 0.3.0); the push is not | On the first example, every comment is listed once and in place, and ten accepted ones of different kinds land on the right elements with their connections kept |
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
- Getting a plan's background out of Revit. Written in stage 1a with Revit's 2D exporter instead of a DWG export: it gives model coordinates directly, with each line's category, link and colour. Each send checks itself against the model; not yet run in Revit.
- Speed on busy drawings, and how much plan usage a full floor takes.
- How accurate the scan is. Promise no figure until stage 3 measures it.

## 12. Decisions for Drew
1. ~~Bottom or centre?~~ Decided: 2700 is to the bottom of duct. Is it the same for every system?
2. ~~Separate app?~~ Decided: yes.
3. Three to five real drawings: a marked-up PDF, a CAD-made PDF and a DWG. Needed for stage 1b.
4. ~~Is the ductwork on the first example already modelled?~~ Decided 23 December: yes, the comments are applied to it. So pull and comments (stage 2b) come before the scan (stage 3).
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
