# Progress

**Phase 0: built and run, waiting for Drew to agree `PHASE0-REPORT.md`.** Phase 1 (viewer) not started. There is no app window yet.

## Decisions

- 26 December 2026, Drew: the name is RevoBIM Redline. PDFsharp may be added.
- Defaults from `SPEC.md` section 11 used unless Drew says otherwise: `_Dark` beside the original, button on Sheet Tools, tools are cloud, callout, stamp, length and overlay.

## Waiting on Drew

- The five spec changes in `PHASE0-REPORT.md`. The code already does 1 and 2.
- Checks in Bluebeam and Acrobat.
- More samples: a scan, an AutoCAD plot, a PDF with layers, one with transparent hatches, a protected one, more DWGs.

## Known issues

- `VectorItem` is in `src\Pdf`. It has to move to `src\Core` before the palette is built, since shared tools must not know the file type.
- A symbol placed as a stamp leaves out its white masks (spec change 3).
- Forms that borrow their page's resources, mesh shadings, Lab colours and blend modes other than Normal take the overlay route.
- Signed PDFs are not detected yet. Markups inside a dark copy that would be lost on dark paper are not lifted yet. Both belong to Phase 2.
- Some bench checks have no deliberate break of their own.

## Running the proofs

`dotnet run --project tests -- dark`, `snip`, `marks`, `dwg`, `stress` or `survey`. They read `samples\private\` and write to its `out\` folder. `snip` and `marks` need `legend-set.pdf`.
