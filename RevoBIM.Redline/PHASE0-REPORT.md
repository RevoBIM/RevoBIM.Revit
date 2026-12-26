# Phase 0 report: the risky parts

26 December 2026. Tested on Drew's five drawings: two 6-page A1 PDF sets, one A0 Revit sheet (rotated 90 degrees, 174,000 lines, 3,768 picture slivers) and two DWGs.

**Not finished until Drew agrees.** Nothing has been looked at in Bluebeam or Acrobat, and neither was found on this PC.

| Part | Answer | Still open |
| --- | --- | --- |
| PDFium | **Yes** | - |
| PDFsharp markups | **Yes, so far** | Bluebeam and Acrobat |
| Inverted copies | **Yes, with one spec change** | Bluebeam, Acrobat, scans, AutoCAD plots |
| Vector snip | **Yes** | More drawings |
| DWG reading | **Yes for reading** | Drawing them is Phase 7 |

The spec asked for 10 PDFs and 10 to 20 DWGs. There were 3 and 2, with no scan, AutoCAD plot, layered, signed or protected PDF, and none with transparent hatches.

## 1. Reuse

| Need | Found | Use |
| --- | --- | --- |
| Window, shrink, message box | `RevoBIM.FamilyRecipes\src\UI\Ui.cs`, `Theme.xaml` | Yes. Needs the colours in section 6, a floating bar, and shrinking a dialog's owner |
| Auto theme | `RevoBIM.Revit\Helpers\SystemTheme.cs` | Yes, see proposal 4 |
| Easter egg | `Helpers\SlowClickCounter.cs` | Yes, already linked by another app |
| Excel | `Helpers\XlsxZip.cs`, with a writer per tool | The zip step is shared. The sheet writing needs one common version |
| PDF pages | `Previews.cs` | Not enough: it reopens the file for every picture. Written new with a worker and tiles |
| PDF linework | `PdfVectors.cs` | Not enough: it drops colour, widths and clips, and makes text into words. Written new |
| DWG | `DwgImport.cs`; `RevoBIM.MarkupToRvt\RevoBIM.DwgReader` | Starting point for Phase 7. It leaves out hatch patterns and linetypes |
| Canvas, tracer, colour picker, email draft | Family Recipes | Colour picker and email yes. The canvas is built for small symbols, not A0 sheets |

`pdfium.dll` and `ACadSharp.dll` are used from the Family Recipes folder, not copied. **Proposed home for shared code:** a `RevoBIM.Shared\` folder linked into each app, moved there when Phase 1 first needs it.

## 2. PDFium

20 files (the samples and copies made from them), 50 rounds, 4,000 tiles, in four processes: no crash. Memory levelled off at 25 to 76 MB in each, and handles stayed level.

| | A1 set | A0 sheet | Target |
| --- | --- | --- | --- |
| Open and first full view | 8 ms | about 0.65 s | 2 s |
| Eight sharp tiles, page kept open | 4 ms | about 150 ms | - |

## 3. Markups

Cloud, arrow, callout and vector symbol on the first page of all 3 PDFs, at all four rotations: 12 files. In each, the drawing underneath is pixel for pixel the same, the text is the same, and words and symbols read upright. Offset crop boxes are covered by the bench.

## 4. Inverted copies

Keep colours and Full invert on all 13 pages. Every page took its normal route. Originals unchanged by hash. Text, page sizes and markup counts equal. No plain white paper left on any page.

| File | Time, with checks | Size, keep colours |
| --- | --- | --- |
| A1 sets | 0.6 s and 1.5 s | 303 to 341 KB, 1026 to 1045 KB |
| A0 sheet | 3.1 s | 1860 to 2171 KB |

On the A0 sheet, faint grey background linework stays faint. The rule keeps it so.

## 5. Vector snip

Cassette unit, supply diffuser, roof fan, a flow bubble with text, and a heading, lifted as linework. All five match the sheet with no pixel more than one out, at 12 times size. Text became outlines. Symbols are 1 to 4 KB, and hold nothing from outside the box.

## 6. DWG

| | plan-1 | plan-2 |
| --- | --- | --- |
| Read in | 0.6 s | 1.4 s |
| In model space | 19,538 | 11,035 |
| Drawable objects not recognised | none | none |
| Missing | 1 xref, 3 SHX fonts plus a linetype font | none of note |

Both are AutoCAD 2018 format, in millimetres. About half of plan-1 is hatches or arcs. Both sit millions of units from the origin, so the local origin in the spec is needed. The unread items are display settings, not linework. It also holds 2 pasted OLE objects, which would go in Warnings.

## Changes to the spec to agree

1. **Pictures on white follow the colour rule.** The spec leaves pictures alone. The A0 sheet's shaded view was exported as pictures with the white paper in them, so the copy stayed white. Now a picture with a white edge, or a quarter white, is recoloured, with any tile touching it. Photographs are left alone. The effect: colours in shaded views and logos change too, so dark purple becomes pink.
2. **Leftover white is amber.** Over 0.2% of the paper still white is noted; over 10% sends the page to the overlay.
3. **Keep white masks inside a snip by default.** Clearing them brought back a hidden line in the flow bubble.
4. **Auto theme follows Windows.** That is the house rule in `SystemTheme.cs` for every other tool. The spec says Revit's canvas.
5. **On-screen dark paper by tile works.** It takes about 0.1 s for a whole sheet and differs from the saved file on at most 1.5% of drawn pixels. It must use the pale fill step as well.

## Bench

`dotnet run --project tests`: 53 checks pass. `-- --selftest`: 28 deliberate breaks, all noticed. Not every one of the 53 has a break of its own yet.

## To check by hand

In `samples\private\out\` on Drew's PC:

- `marks\`: open the `a0-riser_marked_...` and `a1-set_marked_...` files in Bluebeam and Acrobat. Clouds, callouts and the symbol should look right, and each should select, move and edit as a normal markup.
- `dark\`: the `_Dark` files, on screen and printed. Search for a word on each.
