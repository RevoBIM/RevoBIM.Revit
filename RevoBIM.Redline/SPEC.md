# RevoBIM Redline: build specification

Version 2, 25 December 2026. Replaces the A2Review version.

**What changed from version 1**

- Renamed RevoBIM Redline, and moved into the `RevoBIM.Revit` repository as its own app.
- RevoBIM look, window behaviour, settings, logging and bench rules throughout (section 6).
- New: **Tool Palette**, filled by snipping from the drawing (5.3).
- New: **dark paper** on screen (5.4), and **saving inverted copies**, one or a batch (5.5).
- Fewer outside libraries, to match the other apps (section 4).
- Issues are stored as files in a folder instead of a database, so synced folders are safer.

## 1. Goal

One Windows app for reviewing 2D drawings, with the same tools for PDF and DWG, a tool palette built from the drawings themselves, and a screen snipping tool that turns captures into tracked issues.

**User:** Drew, on A0/A1 sheets, consultant DWGs, Revit, Navisworks and point clouds.

**Out of scope:** live multi-user sessions, cloud, mobile, web, full CAD drafting, dynamic block editing, Civil 3D and AutoCAD MEP objects, 3D PDF, certified signatures, opening RVT files.

## 2. Main workflows

1. Open a consultant's PDF on dark paper, cloud the problems, save and send. It opens correctly in Bluebeam and Acrobat, on white paper as normal.
2. Snip a symbol off the legend, save it to the palette, then place it again and again on any drawing.
3. Pick a folder of PDFs and save an inverted copy of each.
4. Press a hotkey in Revit, snip a clash, mark it up, save it as an issue on a drawing.
5. Overlay revision P02 on P01 and see what changed.
6. Open a DWG and use the same tools, leaving the DWG untouched.

## 3. Architecture

```
RevoBIM.Redline\
  src\
    Core\      geometry, markup model, palette, undo, scale, issues, colour rule. No WPF
    Pdf\       PDFium reading and drawing, annotation writing, inverted save
    Dwg\       DWG and DXF reading, drawing, light edits
    Capture\   screen capture, hotkeys, OCR, history
    UI\        chrome, theme, canvas, windows, panels
    Data\      default palette sets, service list, stamps
    Native\    bundled DLLs
  tests\       the bench
  tools\       publish.ps1
  samples\private\   real drawings, git-ignored
```

### Interfaces

| Interface | Job |
| --- | --- |
| `IReviewDocument` | An open file: pages or layouts, layers, warnings |
| `IReviewPage` | Size, units, scale, transform, draw a region at a zoom |
| `IGeometrySource` | Optional. Linework and text in a region, snap points |
| `ITextSource` | Optional. Text with positions, search |
| `IMarkupStore` | Load and save markups |
| `IEditableDrawing` | Optional. DWG light edits only |

Tools look for the optional interfaces and hide what isn't available. They never check the file type. `IGeometrySource` is what lets the palette and snapping work the same on PDF and DWG.

### Coordinates

- `double` throughout. PDF: points in unrotated page space. DWG: drawing units.
- One tested transform class handles page rotation, crop box offset, `UserUnit` and the flipped Y axis.
- DWGs can sit at large site coordinates. Subtract a local origin before drawing, or lines jitter.

### Markups

Fields: id, type, page or layout, geometry, style, subject, comment, author, dates, status, custom fields, issue id, palette item id.

Types: text, callout, cloud, rectangle, ellipse, line, arrow, polyline, polygon, pen, highlight, stamp, image, **symbol** (placed from the palette), length, area, count.

- **PDF:** standard annotations inside the file, each with its own appearance, so any viewer shows them. App-only data goes in a private key that survives a round trip.
- **DWG:** a file beside it, `<name>.dwg.redline.json`, with the DWG's hash. Warn if the drawing has changed since.

## 4. Reuse and libraries

**Phase 0 starts with a reuse report.** Read these before writing anything new. They are named from project notes, not from reading the code, so confirm each one.

| From | Use |
| --- | --- |
| `RevoBIM.FamilyRecipes`: `UI\Ui.cs` | XAML loading, theme, `Chrome`, drawer, message window |
| `Core\Previews.cs`, `Core\PdfVectors.cs`, `src\Native\pdfium.dll` | PDF pages and linework |
| `Core\DwgImport.cs`, `src\Native\ACadSharp.dll` | DWG and DXF |
| `Core\Tracer.cs`, `UI\SketchCanvas.cs`, `Core\SketchDraw.cs` | Linework from pictures, canvas, drawing |
| `UI\ColourPicker.cs`, `Core\RequestMail.cs` | Colour picker, unsent email draft |
| The repository's existing Excel writer, if there is one | Excel export with no Excel installed |
| `RevoBIM.MarkupToRvt` | Matching shapes, later. It is .NET Framework 4.8, so check before sharing code |

If code is used by two apps, propose where the shared copy should live. Don't paste a second copy.

| Need | Choice | Licence | State |
| --- | --- | --- | --- |
| PDF drawing, text, linework | `pdfium.dll` with our own bindings | BSD / Apache-2.0 | Already bundled |
| DWG and DXF | `ACadSharp.dll` | MIT | Already bundled |
| Writing PDFs and reports | `PDFsharp` | MIT | **New. Needs Drew's yes** |
| OCR | Built into Windows | - | No package |
| Canvas | WPF drawing first | - | `SkiaSharp` (MIT) only if Phase 7 proves WPF too slow |
| Docking, MVVM toolkit, database | None | - | House panels, house wiring, files |

### Known risks

- **R1. PDFium** can't create line, polyline or polygon annotations, which clouds and arrows need. Use it to draw, and PDFsharp to write.
- **R2. PDFsharp** rewrites the whole file and may refuse some. Test on real drawings. If a file can't be saved safely, offer a side file or a flattened copy.
- **R3. DWG quality.** ACadSharp reads the data; we draw it. Expect gaps in SHX fonts, linetypes, hatches, plot styles, xrefs and proxy objects. Phase 7 decides if it is good enough. The paid route is the Open Design Alliance SDK.
- **R4. Large sheets.** Draw visible tiles only, with a limited cache.
- **R5. Signed or protected PDFs.** Detect, warn, and save only as a copy. Never remove protection.
- **R6. Synced folders** (ACC Desktop Connector, OneDrive). Files may be placeholders that need downloading. Write to a local temp folder first, then copy in and check the result.

## 5. Features

**M** = version 1. **S** = should have. **L** = later.

### 5.1 Viewer

- M: Tabs, thumbnails, bookmarks, recent files, drag and drop
- M: Zoom to cursor, middle-button pan, fit page, fit width, zoom window, rotate view
- M: Search with highlighted results; PDF layers on and off; Properties and Warnings panels
- M: Print to scale, including A3 reductions. Prints original colours unless **Print dark** is ticked
- S: Split view with linked pan and zoom

### 5.2 Markups

- M: Every type in section 3: select, move, resize, edit, copy, delete, undo, redo
- M: Markups list: sort, filter, group, click to zoom, status and comments
- M: Stamps with user, date, project, sheet and revision
- M: Shortcuts that can be changed
- S: Markups list to Excel; flatten and unflatten

### 5.3 Tool Palette

A panel of reusable symbols and markups, in named sets. Filling it must be as quick as taking a snip.

#### Making an item from the drawing

1. Press **Snip to palette** on the toolbar, or its shortcut.
2. Drag a box round the symbol. Hold **Shift** to draw a many-sided outline instead.
3. A small editor opens with the snip already cleaned up. Press **Enter** to save it, or adjust it first.
4. It appears in the palette, selected, ready to place.

**The snip is real linework, not a picture.** Lines, fills and text in the box are copied as vectors, so the item stays sharp at any zoom and can be recoloured. Text becomes outlines, so fonts never go missing.

| In the editor | What it does | Default |
| --- | --- | --- |
| Lines crossing the edge | Leave out, cut at the edge, or keep whole | Leave out |
| Click a line in the preview | Drops it from the item, or brings it back | All kept |
| Trim | Shrinks the box to the linework | On |
| Remove white background | White fills and masks become clear | Off (agreed 26 December 2026: masks can hide linework) |
| Colour | Keep, one colour, or pick a service | Keep |
| Size when placed | **Real size**, which follows the drawing scale, or **paper size** | Real size if the scale is set, otherwise paper size |
| Insertion point | Centre, corner, or a snapped point | Centre |
| Name, set, subject, notes | The subject is used for counts and the markups list | Last set used |

- **Scans have no linework.** Then the snip is saved as a picture with its white made clear, and the editor says so.
- **Nothing outside the snip is stored.** Don't embed the page and clip it: the rest of the sheet would still be inside the item and every PDF it is placed on.

#### Other ways in

- M: Right-click any markup, or several, then **Add to palette**. Or drag them onto the panel.
- M: From the screen snip history, as a picture
- S: From a DWG block, by clicking one

#### Placing

- M: Click an item, and it follows the cursor. Click to place, and keep clicking for more. **R** turns it 90 degrees, **F** flips it, **Esc** stops.
- M: Placed as a standard PDF stamp with vector artwork, so it shows in Bluebeam and Acrobat
- M: Each placed item counts by subject in the markups list. Exports to Excel.
- S: Changing an item offers to update copies already placed on open drawings. It never happens by itself.
- L: **Find all like this** on the sheet, listed for checking before anything is counted

#### Organising

- M: Sets with drag to reorder, search, thumbnail size, Recent, and Favourites
- M: Rename, duplicate, edit, move, delete with undo
- M: Export and import a set as one `.rbpalette` file. Files from other people are untrusted: check them like any opened file.
- S: A shared read-only folder of sets for the company
- S: Starter sets by service, using the existing RevoBIM service names and colours
- Stored in `%APPDATA%\RevoBIM\Redline\Palettes\<set>\`, one file per item, written to a temp name then moved

### 5.4 Dark paper on screen

- M: One button on the canvas toolbar and **Ctrl+I**, cycling **Original, Dark, Follow theme**. Remembered.
- M: It changes the screen only. The file, saved markup colours and prints stay as they are.
- M: Dark paper is **RGB 18-18-18** by default, the same as Canvas Changer. It can be changed in Settings.
- M: **Keep colours** (default) or **Full invert**
- M: Unfilled markups and palette symbols use the same rule on screen, so a black symbol isn't lost on dark paper
- M: On screen every pixel follows the rule, pale fill step included, pictures too. In a saved copy photographs are left alone, and pictures drawn on white paper follow the rule (agreed 26 December 2026).
- Applied to finished tiles on the worker, so switching doesn't redraw the PDF. The cache keeps each mode apart.
- The same button works on DWGs.

#### The colour rule

Whites become the paper colour, blacks become white, and colours keep their hue.

```
h, l, s = HSL of the original colour          p = paper level (18/255)
l = p + (1 - p) * (1 - l)
if s > 0.15: raise l until contrast with the paper is at least 4.5 to 1
pale fills (original l > 0.6): lower l until white on top reads at 3 to 1
```

These came from a test on paper 18-18-18, before the pale fill step was added. Use them as bench cases for lines and text.

| Original | On dark paper | Contrast |
| --- | --- | --- |
| Black | `#FFFFFF` | 18.7 |
| White | `#121212` | paper |
| Red `255,0,0` | `#FF1212` | 4.8 |
| Blue `0,0,255` | `#6969FF` | 4.5 |
| Green `0,128,0` | `#88FF88` | 14.9 |
| Orange `255,128,0` | `#FF8812` | 7.9 |
| Mid grey | `#888888` | 5.3 |

Don't use the PDF "luminosity" method instead. It was tried: blue came out almost white and a yellow highlight disappeared.

### 5.5 Save inverted, one or many

**Save inverted copy** on the File menu does the open drawing. **Invert PDFs** opens the batch window. One engine does both.

#### The batch window

- M: Add files, a folder with or without subfolders, or all open tabs. Drag and drop works.
- M: Table: tick, file, pages, size, state, notes. Sort and filter like every RevoBIM table.
- M: Options: Keep colours or Full invert, paper colour, pages, and what to do with markups
- M: Before and after preview of the selected file, with a slider
- M: Output: beside the original with `_Dark` added (default), a subfolder, or a chosen folder that keeps the subfolder layout. The button shows the count: **Invert 24 PDFs**.
- M: **Originals are never changed.** If the output already exists: skip (default), add a number, or replace after a warning.
- M: Runs in the background with progress for each file. **Cancel** stops after the current file. One failure never stops the rest.
- M: Finishes silently: footer count and an **Open folder** button. The results window opens only if something was skipped or needs a look.
- S: Named option templates; run from the Windows right-click menu

| State | Means |
| --- | --- |
| Green | Saved and checked |
| Amber | Saved, but look at it: a page used a fallback |
| Red | Not saved, with the reason |
| Grey | Skipped: already dark, protected, signed or exists |

#### How each page is converted

Try in this order, page by page, and record which was used.

1. **Recolour.** Rewrite the colours in the page's drawing instructions with the rule in 5.4, and put a paper-coloured rectangle behind. Lines stay vector, text stays searchable. The normal route for Keep colours.
2. **Overlay.** White behind, the page, a white rectangle in Difference blend, then a paper-coloured one in Lighten blend. The normal route for Full invert. As a fallback for Keep colours it changes the hues (red to cyan), so mark the page amber.
   A recoloured page with some white paper left is amber. With a lot left it takes the overlay (agreed 26 December 2026).
3. **Picture.** Only if Drew picks it as the fallback. Text and linework are lost, so mark it amber.

**Recolour must handle:**

- `g G rg RG k K` and `cs CS sc SC scn SCN`, including ICC, indexed and spot colours
- Forms inside forms, each changed once only. Tiling patterns and shadings.
- Lines drawn with no colour set, which are black by default: start each page in white
- One-bit images that act as masks, which take the current colour
- Existing blend modes. **Multiply highlights go wrong on dark paper**, so use the fallback if they can't be converted.
- Anything it doesn't know: use the fallback. Never guess, never half convert a page.

**Markups in the copy:** keep them live (default), lifting only unfilled ones that would be lost on dark paper. Or flatten them into the drawing.

**Check every file before calling it green.** Reopen it and compare with the original: page count, sizes, rotation, text, links, bookmarks, layers and markups. The paper must be dark, and each page must match the on-screen preview within a tolerance.

**Mark each copy** with a private tag holding the original's name and hash. The app shows "Dark copy of ..." and won't invert it twice.

**Tested so far (25 December 2026).** A Python prototype, on one made-up three-page drawing with coloured services, a white mask, a rotated page, an offset crop box, a picture and a live markup:

- Recolour: page sizes kept, text found once as in the original, markup untouched.
- Overlay, Full invert: matched the calculated colours, file size 5.0 KB to 6.3 KB.
- Overlay with a second colour pass to keep hues: **doubled the searchable text**. Don't use it.
- **Not tested:** real drawings, layers, C#, PDFsharp, Bluebeam, Acrobat or printing.

### 5.6 Screen snipping

- M: Tray icon and global hotkeys that can be changed, with a clash warning. Works with the main window shrunk.
- M: Region, window, full screen, last region, delay. Correct on monitors with different scaling.
- M: Quick editor with the same markup tools, plus blur, crop and numbered steps
- M: Send to clipboard, file, open drawing, palette or new issue
- M: Searchable history by project, with a limit on how long it is kept
- M: Snip from a drawing at a chosen DPI, recording file, sheet, revision, page and position. Uses the paper colour on screen, or original if ticked.
- S: Copy text from a snip (OCR); pin a snip on top
- L: Scrolling capture; short recording

**Redaction must destroy what is underneath**, in every saved version.

### 5.7 Measuring

- M: Set scale by two points or by choice (1:50) with a page size check. Separate scales for details on one sheet.
- M: Length, polylength, area, count, with labels. Snap to line ends and intersections.
- S: Totals by subject to Excel; rises and drops added to runs
- L: Fill an enclosed area

DWGs use drawing units, and ask if they are missing. Show a standing note: figured dimensions take priority.

### 5.8 Issues

- M: Number, title, description, type (clash, RFI, comment, defect), status, priority, project, level, grid, service, assigned to, due date, linked drawing and position, images, comments, history
- M: Create from a snip, a markup or a point. **Go to** reopens the drawing at the spot. Pins show on drawings.
- M: Register with filters, Excel export, PDF report with images and company logo
- S: Word report; BCF export, noting that 2D issues carry no 3D camera
- L: Fill in view, level and element ids from Revit through the add-in

Stored as a project folder: one file per issue plus its images. Version 1 is for one person at a time. Lock the project while open and warn if someone else has it.

### 5.9 Compare and pages

- M: Overlay two pages in two colours. Line up automatically where possible, always by two or three points by hand.
- M: Highlight differences with a tolerance, and turn one into a cloud
- M: Combine, split, extract, insert, delete, reorder and rotate pages
- S: Compare whole sets by sheet number; carry markups to a new revision for checking; PDF against DWG

### 5.10 Other batch tools

- S: Batch stamp and print; read sheet number, title and revision from the title block
- S: Issue check: naming, revision mismatch, missing or duplicate sheets, to Excel
- S: Automatic links between sheet references

### 5.11 DWG

- M: Open DWG and DXF, model and layouts, layers. Lines, arcs, splines, text, blocks, attributes, hatches, dimensions, viewports.
- M: Warnings for missing xrefs and fonts, proxy objects, anything not drawn
- M: Every shared tool, including palette snips and dark paper
- S: Xref mapping; plot styles; light edits (text, attributes, layer, move, copy, delete) to a new file only
- After a DWG edit, reopen and compare counts by type. If they don't match, say so.

## 6. RevoBIM look and behaviour

These come from the RevoBIM theme and table references in the Claude project "Pyrevit RevoBIM". If the repository already has them in C#, use that code.

### Window

- Borderless, rounded (radius 6). Header, left to right: icon, **RevoBIM** in blue about 20 px bold, **Redline** in orange about 15 px beneath, a space, Settings, theme chip, version (muted, 11 px), shrink, full screen, close (red on hover).
- Use `WindowChrome`, as Family Management Placer does, not `AllowsTransparency`. The look is the same, WPF resizes it natively, and a large drawing canvas needs the speed.
- Footer: status on the left, main action bottom right, Debug tick and Copy debug.
- Full screen by the bounds of the window's own monitor, not `Maximized`. F11, double-click on the header and the button all agree.
- Section headings have a 4 px tick: blue for the main group, orange for the second.

### Shrink to taskbar, on every window

- Slides down like a drawer to the bottom of its own screen, leaving the top bar floating about 8 px above the taskbar. The button becomes a **green up arrow** that slides it back.
- `Ctrl+Shift+H` both ways. While shrunk: Esc, Enter, F11 or a double-click reopen it. The bar can be dragged, and opens from where it is.
- Move `Top` by hand on a timer (15 ms, 0.28 s, ease out). No Storyboard. Release animations, relax `MinHeight` and `SizeToContent`, and put them back on opening.
- A dialog takes its owner down with it. A dialog that opens while its owner is shrunk centres on the screen.
- The button stays live while a batch is running.
- Not on the capture overlay or a pinned snip, which are not windows in this sense.

### Theme

- Chip cycles **Auto, Dark, Light**, saved as `follow`, `dark`, `light`. Auto is the default.
- **Auto follows Windows**, as the other tools do, then dark if Windows will not say (agreed 26 December 2026).
- The chip is for the window. Paper colour has its own button (5.4), unless that is set to Follow theme.

| Role | Dark (Revit's own) | Light |
| --- | --- | --- |
| Title bar, footer | `#222933` | `#DCE1E8` |
| Window body | `#3C4454` | `#E8ECF1` |
| Panel | `#343C4A` | `#F4F6F9` |
| Fields | `#2D3441` | `#FFFFFF` |
| Toolbar strip | `#1B1F24` | `#CDD4DD` |
| Table headings, chips | `#323C48` | `#E0E5EB` |
| Selection | `#3A7392` | `#CFE2F6` |
| Edge | `#515C6B` | `#C3CBD6` |
| Text | `#EEF0F4` | `#1C2330` |
| Muted text | `#A4AAB1` | `#55606F` |
| Blue | `#5AAEEB` | `#1B72BE` |
| Orange | `#E8912D` | `#B96A12` |
| Green | `#3FA75A` | `#2E8546` |
| Red | `#D9534F` | `#B5342A` |

- Text on blue or green needs its own key: navy `#0E2233` in dark, white in light.
- Bake the dark values in as defaults so nothing flashes on opening.
- Bench: both palettes have the same keys, and text contrast is checked on every background. Adjust a value if it fails, and tell Drew.

### Tables

Used by the markups list, issue register and Invert PDFs.

- Every heading has a search box and an Excel-style tick filter. A filtered heading turns orange.
- Natural sort (P-9 before P-10), Shift-click for more levels, groups that collapse.
- Nothing moves or vanishes while a cell is being edited. F5 catches the view up.
- Columns share the width with a minimum. Splitters have star-sized columns on both sides.
- Paint only the rows on screen.

### Layout and icon

- Drawing takes most of the window. Tools on the left; **Palette** and Properties on the right; lists along the bottom. Every panel resizes and folds away, and is remembered.
- Icon: square and flat, blue and orange. A drawing sheet, half light and half dark, with an orange review cloud. Light and dark versions. Drawn by script like the others.

### Revit button

- A **Redline** button in the RevoBIM add-in opens the app, or brings it forward, or says how to get it if missing. Follow how the add-in opens its other apps.
- Builds for **Revit 2023, 2024, 2025, 2026 and 2027**.
- Also needs the usual release steps: installer entry, `tools\publish.ps1`, a row in `CONVERSION.md`, the easter egg.

## 7. Targets

Measure on Drew's PC with real drawings.

| Item | Target |
| --- | --- |
| Typical A1 vector PDF, first view | Under 2 seconds |
| Pan and zoom | Never freezes; rough first, sharp follows |
| Switching dark paper | Under 200 ms for what is on screen |
| Snip to palette, box to saved item | Two actions: drag, Enter |
| Hotkey to capture overlay | Under 300 ms |
| Tile cache | 1 GB by default, can be changed |
| Recovery after a crash | At most 60 seconds lost |

## 8. Phases

Each ends with a usable app. Stop after each for Drew to try.

### Phase 0: prove the risky parts

1. Reuse report from section 4.
2. PDFium: open, draw tiles and close 20 PDFs, 50 times each. No crash, no steady memory growth.
3. PDFsharp: write a cloud, arrow, callout and vector stamp to 10 real PDFs. Check in Bluebeam and Acrobat, including rotated pages.
4. **Inverted save:** recolour and overlay on 10 real PDFs: Revit exports, AutoCAD plots, scans, and one with transparent hatches. Record the route used and problems for each. Check in Bluebeam and Acrobat.
5. **Vector snip:** lift three legend symbols from real PDFs as linework.
6. ACadSharp: read 10 to 20 real DWGs. Counts by type, unread objects, missing fonts and xrefs.

**Done when** `PHASE0-REPORT.md` says yes, no or alternative for each, and Drew agrees.

### Phase 1: viewer

House window, theme, shrink, canvas, tiles, tabs, search, print, **dark paper**, Revit button.
**Done when** Drew has used it for a day on real A0/A1 drawings in both themes, with no white bits. Transform checks pass for all four rotations and offset crop boxes.

### Phase 2: save inverted, one and batch

**Done when** a real folder of at least 50 mixed PDFs runs unattended, originals are byte for byte unchanged, every green file looks right in Bluebeam and Acrobat, and cancel and a deliberately broken file both behave.

### Phase 3: markups and Tool Palette

**Done when** markups look right in Bluebeam and Acrobat and the other way round, unknown annotations survive a save, and Drew has built a set of 20 symbols from his own legends and placed them on a drawing at a different scale.

### Phase 4: screen snipping

**Done when** it replaces Greenshot for Drew's daily work on his own monitors.

### Phase 5: issues

**Done when** a snip from Revit becomes an issue, shows in a report, and Go to returns to the right spot.

### Phase 6: measuring and compare

**Done when** measured lengths match figured dimensions within an agreed tolerance, and a known list of changes between two revisions is found.

**This is version 1.0.** Installer and short user guide.

### Phase 7: DWG review

**Done when** sample DWGs match PDFs plotted from AutoCAD, or every difference is listed in Warnings. Otherwise price the paid SDK.

### Phase 8: the S items, in the order Drew chooses

## 9. Bench

- Transforms, geometry, scale, undo, settings, drawer positions (including a monitor above the main one)
- The colour rule against the table in 5.4, plus contrast for every service colour
- Save and reopen every markup type on every page rotation
- Inverted save: originals unchanged by hash, text count equal, no double inversion, unknown content goes to the fallback
- Palette: the item holds nothing from outside the snip, and real size is right between 1:50 and 1:100
- Truncated, encrypted, empty and wrongly named files
- Every check broken on purpose and proved to fail

## 10. Before sharing or selling it

Legal advice on name, trademarks and licences. Complete third-party notices. A code signing certificate. Terms saying measurements, compare results and inverted copies need checking, and that an inverted copy is not the issued drawing.

## 11. Questions for Drew, at the start of Phase 0

| Question | Default |
| --- | --- |
| Is PDFsharp (MIT) all right as a new dependency? | Yes: the bundled PDFium can't create clouds or arrows |
| Which 3 to 5 Bluebeam tools do you use daily? | Cloud, callout, stamp, length, overlay |
| Which panel should the Redline button go on? | Sheet Tools, C# add-in only |
| Inverted file name? | `_Dark` added, beside the original |
| Where are 10 to 20 sample PDFs and DWGs? | `samples\private\` |

## 12. First prompt to paste

> Read the repository's CLAUDE.md, then RevoBIM.Redline\CLAUDE.md and RevoBIM.Redline\SPEC.md in full. Ask me the questions in section 11. Then plan Phase 0 only and wait for my yes before writing code.

For later phases:

> Read RevoBIM.Redline\CLAUDE.md, SPEC.md and PROGRESS.md. Plan Phase N, list anything in the spec you'd change from what we've learned, and wait for my yes.
