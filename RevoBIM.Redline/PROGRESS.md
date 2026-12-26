# Progress

**Phase 1 (viewer), first part built: version 0.1.0, for Drew to try.** Phase 0 is done; see `PHASE0-REPORT.md`.

## Phase 1

Done: house window, theme, shrink, canvas, tiles, tabs, page strip, recent files, search, dark paper, `tools\publish.ps1`, `Build.cmd`.

Still to do, all M items of Phase 1: bookmarks, PDF layers, Properties and Warnings panels, print to scale, Settings window (paper colour and cache size are only in `redline.txt` for now), Revit button, installer entry, `CONVERSION.md` row.

## Decisions

- 26 December 2026, Drew: the name is RevoBIM Redline. PDFsharp may be added.
- 26 December 2026, Drew: start Phase 1, going with the five spec changes in `PHASE0-REPORT.md` until seen on screen. `SPEC.md` has them.
- Defaults from `SPEC.md` section 11 used unless Drew says otherwise: `_Dark` beside the original, button on Sheet Tools, tools are cloud, callout, stamp, length and overlay.
- Muted text is `#AEB4BB` in dark and `#4F5968` in light, a little stronger than the spec's: those read at 4.2 and 4.3 to 1 on the window and toolbar, under the 4.5 the bench asks for.
- Control styles, the Windows theme reader and the slow click counter are linked from the other apps (`src\Shared.props`), not copied. `Ui.cs` is Redline's own: Family Recipes' one is tied to its settings and colours.
- Page views draw at the exact zoom once the wheel stops, so lines are always sharp. Until then the last tiles are stretched.

## Waiting on Drew

- A day's use of the viewer on real sheets.
- Checks in PDF-XChange, and in Bluebeam or Acrobat where someone has them.
- More samples: a scan, an AutoCAD plot, a PDF with layers, one with transparent hatches, a protected one, more DWGs.

## Known issues

- On screen, dark paper changes every pixel, photographs included. The saved dark copy leaves photographs alone.
- Thin coloured lines look dim on dark paper when a big sheet is zoomed right out: their soft edges are pale, and pale colours are kept low. They come up when zoomed in.
- Each start of the app is its own window. Bringing an open one forward comes with the Revit button.
- `VectorItem` is in `src\Pdf`. It has to move to `src\Core` before the palette is built, since shared tools must not know the file type.
- A symbol placed as a stamp still leaves out its white masks (spec change 3). To change with the palette.
- Forms that borrow their page's resources, mesh shadings, Lab colours and blend modes other than Normal take the overlay route.
- Signed PDFs are not detected yet. Markups inside a dark copy that would be lost on dark paper are not lifted yet. Both belong to Phase 2.
- Some bench checks have no deliberate break of their own.

## Running the proofs

`dotnet run --project tests -- window`, `dark`, `snip`, `marks`, `dwg`, `stress` or `survey`. They read `samples\private\` and write to its `out\` folder. `snip` and `marks` need `legend-set.pdf`. `window` opens the real window off the screen on each PDF, times it and saves pictures.
