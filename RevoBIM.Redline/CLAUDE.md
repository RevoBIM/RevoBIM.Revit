# RevoBIM Redline: rules for Claude Code

WPF app for reviewing 2D drawings, PDF and DWG, with the same tools for both. Read `SPEC.md` before planning any work. The user is Drew, a building services Revit modeller.

The tool is called **RevoBIM Redline** everywhere: app, window title, ribbon button, Start menu, installer. (First called A2Review, then RevoBIM Review; Drew chose Redline on 26 December 2026. Do not use the old names.)

## Where it sits

Part of the `RevoBIM.Revit` repository, in its own folder `RevoBIM.Redline\`, like `RevoBIM.FamilyRecipes` and `RevoBIM.Catalogue`. Its own exe and its own solution. Never compile it into `RevoBIM.Revit.dll`.

**The repository's own `CLAUDE.md` holds the house rules and wins** on Revit code, ribbon, git and installer. This file covers only this folder. If the two disagree on anything else, ask Drew.

## Working with Drew

- One phase at a time, in the order in `SPEC.md`. Stop after each for Drew to try it.
- Start a phase with a short plan. End it with what works, what doesn't, and what to check by hand.
- Diagnose from the debug log first. Fix without long back-and-forth. Say which bench check proves each fix.
- Ask before adding a package or DLL, changing the architecture, or dropping a requirement.
- If `SPEC.md` is wrong or impractical, say so and propose a change. Never work around it quietly.
- Keep `PROGRESS.md` current: phase, decisions, known issues.

## Build

- C#, WPF, `net10.0-windows10.0.19041.0`, x64, nullable on. Drew has Visual Studio Community 2026.
- `dotnet build`, then `dotnet run --project tests` for the bench, then `Build.cmd`.
- `tools\publish.ps1` in the style of the other apps, with `-Deploy`.
- Bump `<Version>` and `CHANGELOG.md` with every release. The version shown top right is read from the assembly, never typed into XAML.

## Never break these

1. **Never damage the drawing.** Write to a temp file, reopen it to check it, then swap it in and keep a backup. Inverted copies and DWG edits always go to a new file.
2. **Never drop content silently.** Anything that can't be read, drawn or converted is listed in Warnings with a count and type.
3. **Never show a measurement without a set scale.** Say "Not calibrated".
4. **Shared tools don't know the file type.** Markup, palette, snip, measure, compare and issue code never uses PDFium, PDFsharp or ACadSharp types.
5. **Tools work in document coordinates, as `double`.** Screen pixels are never saved.
6. **PDFium is not thread-safe.** Every call goes through a worker, never the UI thread. Each loaded copy of the library has one worker of its own: `pdfium.dll` reads, `engines\pdfium1..6.dll` only draw tiles (`Pdf\PdfPainters.cs`).
7. **Dark paper on screen never changes the file.** Colours are changed for display only. Saved markup colours stay as picked.
8. **A palette item holds only what was snipped.** Never store the whole page clipped to a box; the rest of the drawing would still be inside it.
9. **Licences:** MIT, BSD, Apache-2.0 and Ms-PL only. No GPL or AGPL, which rules out Greenshot source, MuPDF, iText and LibreDWG. List every dependency in `THIRD-PARTY-NOTICES.md`.
10. **No Bluebeam or Greenshot** names, icons, artwork, text, layouts or code.
11. **Works offline.** No telemetry. No drawing content sent anywhere.
12. **Every opened file is untrusted.** A corrupt file shows an error, never a crash.

## Command line

`Redline.exe <files>` opens PDFs and pictures. `--snip` runs the snipping helper (`--snip now` also takes one), `--snip-stop` ends it, `--snip-on` / `--snip-off` set it and its start with Windows, `--register` / `--unregister` tell Windows about PDF files. None of these opens the window. Before replacing an installed 0.5 or later, run `--snip-stop`: the helper keeps its files open.

A new command goes in `Commands.All` (`src\Core\Shortcuts.cs`) with its two letters and tip, and in `MainWindow.Run`. Buttons get their note from `Tip(button, id)`, never a tooltip typed in place.

## House standards

Details and colour values are in `SPEC.md` section 6. In short:

- Every window goes through the shared `Chrome`: icon, **RevoBIM** in blue, **Redline** in orange, chips, Auto / Dark / Light, version, shrink, full screen, close.
- Shrink slides the window down like a drawer to a floating top bar. The button becomes a green up arrow. `Ctrl+Shift+H` does both. Every window has it, prompts included.
- XAML is embedded and loaded at run time: no `x:Class`, no events in XAML. Wire them in code.
- `DynamicResource` for every brush. Both palettes hold exactly the same keys. No fixed colour in a layout.
- Retemplate every control that draws a surface. No white bits in dark mode.
- Tools finish silently: footer status, not a "done" box. A results window only when something needs a look.
- Destructive or wide-reaching actions show exactly what they will do first.
- Settings: `%APPDATA%\RevoBIM\redline.txt`, plain `key=value`, split on the first `=`, with a version and migrations. A damaged file falls back key by key.
- Debug log: `%APPDATA%\RevoBIM\redline_debug.txt`, on by default, with a Debug tick and Copy debug in the footer.
- Logo easter egg: three slow clicks on RevoBIM, as in the other apps.
- Escape never closes the tool.

## Bench

- Logic with no window goes in plain functions, tested against a table of cases.
- Every bug fixed gets a check. Every check must be proved by breaking the code on purpose (`--selftest`). A missing anchor fails the selftest; it is never skipped.
- The bench sets its own home folder first, so real settings, palettes and projects are never touched.
- Never commit real project drawings. `samples\private\` is git-ignored.
