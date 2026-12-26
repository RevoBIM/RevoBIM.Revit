# Progress

**Phase 1 (viewer) is built: version 0.2.0, for Drew to try.** Phase 2 has not been started. Phase 0 is done; see `PHASE0-REPORT.md`.

## Phase 1

Done: house window, theme, shrink, canvas, tiles, tabs, page strip, recent files, search, dark paper, `tools\publish.ps1`, `Build.cmd`, bookmarks, layers, Info (properties and warnings), print to scale, Settings window, one window at a time, Revit button (add-in 0.195.0), installer entry.

Not tried: a paper print on a real printer, a real drawing with layers or bookmarks (the bench makes its own), the button inside Revit, the installer run through.

## Decisions

- 26 December 2026, Drew: the name is RevoBIM Redline. PDFsharp may be added.
- 26 December 2026, Drew: start Phase 1, going with the five spec changes in `PHASE0-REPORT.md` until seen on screen. `SPEC.md` has them.
- Defaults from `SPEC.md` section 11 used unless Drew says otherwise: `_Dark` beside the original, button on Sheet Tools, tools are cloud, callout, stamp, length and overlay.
- Muted text is `#AEB4BB` in dark and `#4F5968` in light, a little stronger than the spec's: those read at 4.2 and 4.3 to 1 on the window and toolbar, under the 4.5 the bench asks for.
- Control styles, the Windows theme reader and the slow click counter are linked from the other apps (`src\Shared.props`), not copied. `Ui.cs` is Redline's own: Family Recipes' one is tied to its settings and colours.
- PDFium has no switch for layers. A copy in memory with the layers set is opened in its place (`PdfDetails.With`), and `IReviewDocument.Look` goes up so old tiles are not used.
- Prints go to the printer as pictures, a piece at a time, at up to 600 dots an inch (400 above A3). Sending the lines themselves was left out: sheets with see-through parts can need over 1 GB and come out blank.
- Fonts missing from a file are a warning only when Windows does not have them either.
- Page views draw at the exact zoom once the wheel stops, so lines are always sharp. Until then the last tiles are stretched.

## Waiting on Drew

- A day's use of the viewer on real sheets.
- Checks in PDF-XChange, and in Bluebeam or Acrobat where someone has them.
- More samples: a scan, an AutoCAD plot, a PDF with layers, one with transparent hatches, a protected one, more DWGs.

## Known issues

- On screen, dark paper changes every pixel, photographs included. The saved dark copy leaves photographs alone.
- Thin coloured lines look dim on dark paper when a big sheet is zoomed right out: their soft edges are pale, and pale colours are kept low. They come up when zoomed in.
- Text in a print is a picture, so a print to PDF can't be searched.
- `VectorItem` is in `src\Pdf`. It has to move to `src\Core` before the palette is built, since shared tools must not know the file type.
- A symbol placed as a stamp still leaves out its white masks (spec change 3). To change with the palette.
- Forms that borrow their page's resources, mesh shadings, Lab colours and blend modes other than Normal take the overlay route.
- Signed PDFs are a warning in Info; nothing is saved yet that could break one. Markups inside a dark copy that would be lost on dark paper are not lifted yet. Both belong to Phase 2.
- Some bench checks have no deliberate break of their own.

## Running the proofs

`dotnet run --project tests -- window`, `dark`, `snip`, `marks`, `dwg`, `stress`, `survey`, `print` or `panels`. `print` sends real sheets to "Microsoft Print to PDF" and compares what comes out; `panels` saves pictures of the panels and windows. They read `samples\private\` and write to its `out\` folder. `snip` and `marks` need `legend-set.pdf`. `window` opens the real window off the screen on each PDF, times it and saves pictures.
