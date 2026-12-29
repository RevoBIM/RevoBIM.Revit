# Progress

**The markup tools of Phase 3 are built, with drafting tools and a comments panel, and so is a first part of the snipping in Phase 4: version 0.5.0, for Drew to try.** Drew asked for them, and for a faster canvas, before Phase 2 (saved dark copies), which has not been started. Phases 0 and 1 are done; see `PHASE0-REPORT.md`.

## Phase 3, part 1

Done: eleven tools, properties, undo, copy and paste, the Markups list, Save and Save as with checks and backups, recovery, printing with markups, the canvas on the graphics card, several PDF engines.

0.4.0 adds the drafting tools, ortho and polar, typed lengths, and the Comments panel (reading replies and statuses, hiding, export).

0.5.0 adds two-letter shortcuts, the folding side panel, clouds by arc radius, pictures and folding groups in Comments, screen snips (the hot key, a region, Edit, Copy, Save as, extra canvas) and the link to PDF files in Windows.

Not built: window, full-screen and repeat snips, blur, numbered steps, reading words in a snip, palette, stamps, symbols, measuring, writing replies and statuses, changing another program's markups, snapping to the ends of lines, trimming to the drawing's own lines.

Measured by Drew on 0.4.0: most moves 84 to 98 frames a second, two at 42 to 49; the slowest single frames took 34 to 245 ms.

Not tried: snipping by hand, on two monitors with different scaling; choosing Redline for PDFs in Windows; changing one of our markups in PDF-XChange or Bluebeam, the tools by hand with a real mouse.

## Phase 1

Done: house window, theme, shrink, canvas, tiles, tabs, page strip, recent files, search, dark paper, `tools\publish.ps1`, `Build.cmd`, bookmarks, layers, Info (properties and warnings), print to scale, Settings window, one window at a time, Revit button (add-in 0.195.0), installer entry.

Not tried: a paper print on a real printer, a real drawing with layers or bookmarks (the bench makes its own), the button inside Revit, the installer run through.

## Decisions

- 29 December 2026: the snipping helper is the same exe started with `--snip`, with no WPF window, so it stays small and works with Redline closed. Anything that replaces the files asks it to stop first with `--snip-stop`. It is written from scratch; no Greenshot code, names or artwork.
- A snip is a one-page PDF with the picture's own pixels, marked `/RevoBIMSnip`. Extra canvas is a bigger MediaBox, so the picture and markups never move. It is part of undo and is saved with the markups.
- A snip shows in its own colours whatever the paper setting; CA changes only that tab.
- Windows does not let a program make itself the default for PDFs. `--register` offers it, and the user confirms in Windows Settings.

- 26 December 2026: typed lengths are mm on paper, and the prompt says so. Real sizes wait for a set scale (rule 3).
- Hiding a comment never changes the file. Our own are left off the canvas; other programs' are taken out of the copy the page is drawn from, which draws the page again.
- The self-test stops a broken copy after 2 minutes: one break made the bench hang for good. Five checks that did not notice their break were made stricter.

- 26 December 2026: rule 6 now reads one worker for each loaded copy of PDFium. A screen of tiles took 176/79/63/80 ms with one engine and 118/48/31/15 ms with six (m2000, at four zooms); 411/191/96/63 against 276/112/32/31 (a0-riser). Each copy adds 8 MB on disk.
- Our own markups carry a private copy of themselves (`/RevoBIMMark`) and a seal. If another program has moved or changed one, the seal no longer fits and it is left as that program drew it.
- The window draws markups itself, so they are taken out of the copy that PDFium draws. Prints use a copy with them in.
- The window and the PDF writer both draw from `Core\MarkShape.cs`, and a check compares the two pictures.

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
- Signed PDFs are a warning in Info; saving into one is refused, and Save as makes a copy. Markups inside a dark copy that would be lost on dark paper are not lifted yet. Both belong to Phase 2.
- Some bench checks have no deliberate break of their own.

## Running the proofs

`dotnet run --project tests -- window`, `dark`, `snip`, `marks`, `dwg`, `stress`, `survey`, `print` or `panels`. `print` sends real sheets to "Microsoft Print to PDF" and compares what comes out; `panels` saves pictures of the panels and windows. They read `samples\private\` and write to its `out\` folder. `snip` and `marks` need `legend-set.pdf`. `window` opens the real window off the screen on each PDF, times it and saves pictures.
