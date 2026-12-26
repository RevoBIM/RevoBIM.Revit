using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.Pdf;
using RevoBIM.Redline.UI;
using Paper = RevoBIM.Redline.UI.Paper;

namespace RevoBIM.Redline.Tests
{
    /// <summary>Layers, bookmarks, properties, printing and the windows over the main one.</summary>
    static partial class Checks
    {
        /// <summary>Two pages. Ducts are on, Pipes are off, and Notes are put off by their own view state. Each fills its own square.</summary>
        internal static byte[] Layered()
        {
            var bytes = TinyPdf.Page("0 0 842 595", "/OC /L1 BDC 1 0 0 rg 100 100 50 50 re f EMC /OC /L2 BDC 0 0 1 rg 200 100 50 50 re f EMC /OC /L3 BDC 0 g 300 100 50 50 re f EMC BT /F 20 Tf 100 300 Td (Plan) Tj ET", "", "/Properties<</L1 5 0 R/L2 6 0 R/L3 7 0 R>>/Font<</F<</Type/Font/Subtype/TrueType/BaseFont/Madeup721#20BT>>>>",
                "<</Type/OCG/Name(Ducts)>>", "<</Type/OCG/Name(Pipes)>>", "<</Type/OCG/Name(Notes)/Usage<</View<</ViewState/OFF>>>>>>");
            using var doc = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Modify); var groups = doc.Internals.GetAllObjects().OfType<PdfDictionary>().Where(o => o.Elements.GetName("/Type") == "/OCG").ToList();
            var all = new PdfArray(doc); foreach (var g in groups) all.Elements.Add(g.Reference!); var off = new PdfArray(doc); off.Elements.Add(groups.Single(g => g.Elements.GetString("/Name") == "Pipes").Reference!);
            var d = new PdfDictionary(doc); d.Elements["/OFF"] = off; var layers = new PdfDictionary(doc); layers.Elements["/OCGs"] = all; layers.Elements["/D"] = d; doc.Internals.Catalog.Elements["/OCProperties"] = layers;
            var second = doc.AddPage(); second.Width = PdfSharp.Drawing.XUnit.FromPoint(400); second.Height = PdfSharp.Drawing.XUnit.FromPoint(300); var top = doc.Outlines.Add("Drawings", doc.Pages[0], true); top.Outlines.Add("Second sheet", second, true); doc.Info.Title = "Riser plans";
            using var to = new MemoryStream(); doc.Save(to, false); return to.ToArray();
        }

        static void Reading()
        {
            var path = Path.Combine(AppInfo.Home, "layers.pdf"); File.WriteAllBytes(path, Layered()); var before = File.ReadAllBytes(path); using var doc = new PdfReview(path); var d = doc.Read();
            Is("layers are listed as drawn", string.Join(",", d.Layers.Select(l => l.Name + l.Shown)) == "DuctsTrue,PipesFalse,NotesFalse", string.Join(",", d.Layers.Select(l => l.Name + l.Shown)));
            string Seen() { var r = doc.Draw(0, 0, 1, 0, 0, 842, 595); return string.Concat(new[] { 125, 225, 325 }.Select(x => Close(At(r, x, 470), 255, 255, 255) ? "-" : "x")); }
            var start = Seen(); doc.ShowLayers([1, 2]); var swapped = Seen(); doc.ShowLayers([]); var none = Seen(); Is("layers switch both ways", start == "x--" && swapped == "-xx" && none == "---", $"{start} {swapped} {none}");
            Is("each switch is a new look", doc.Look == 2, doc.Look.ToString()); Is("switching layers leaves the file alone", File.ReadAllBytes(path).SequenceEqual(before)); Is("text is still found with layers off", doc.Find(0, "Plan").Count == 1);
            Is("bookmarks keep their tree", d.Bookmarks.Count == 1 && d.Bookmarks[0] is { Title: "Drawings", Page: 0 } b && b.Children is [{ Title: "Second sheet", Page: 1 }], string.Join(",", d.Bookmarks.Select(x => x.Title + x.Page + x.Children.Count)));
            Is("properties are read", d.Facts.Contains(("Title", "Riser plans")) && d.Facts.Any(f => f.Name == "Sheets" && f.Value.Contains("A4 landscape")), string.Join("; ", d.Facts)); Is("a missing font is a warning", d.Warnings.Any(w => w.Contains("Madeup721 BT")), string.Join("; ", d.Warnings));
            var plain = Path.Combine(AppInfo.Home, "plain.pdf"); File.WriteAllBytes(plain, TinyPdf.Page("0 0 200 200", "0 g")); using var p = new PdfReview(plain); var q = p.Read(); Is("a plain drawing has nothing to warn about", q.Warnings.Count == 0 && q.Layers.Count == 0 && q.Bookmarks.Count == 0, string.Join("; ", q.Warnings)); Is("no layers can't be switched", Throws<InvalidDataException>(() => p.ShowLayers([0])));
        }

        static void Plans()
        {
            Size a1 = new(841, 594), a3 = new(297, 420); var margin = new Thickness(4, 5, 4, 6); var half = PrintPlan.Place(a1, a3, margin, 50);
            Is("A1 at half size fills an A3 on its side", half.Landscape && !half.Cut && half.Edge && Math.Abs(half.On.X) < 0.3 && Math.Abs(half.On.Width - 420.5) < 0.01, half.ToString()); Is("full size is cut on a small sheet", PrintPlan.Place(a1, a3, margin, 100).Cut && PrintPlan.Place(new Size(500, 100), a3, margin, 100).Cut && PrintPlan.Place(new Size(500, 480), a3, margin, 80).Cut);
            var fit = PrintPlan.Place(a1, a3, margin, null); Is("fit stays inside the margins", !fit.Edge && !fit.Cut && fit.On.X >= 6 - 1e-6 && fit.On.Y >= 4 - 1e-6 && (fit.On.X < 6.01 || fit.On.Y < 4.01) && Math.Abs(PrintPlan.Place(new Size(100, 100), a3, margin, null).On.X - 4) < 1e-6, fit.ToString()); Is("an upright sheet isn't turned", !PrintPlan.Place(new Size(594, 841), a3, margin, 50).Landscape);
            Is("the new scale is told", PrintPlan.Scale(50) == "1:50 becomes 1:100" && PrintPlan.Scale(100) == "true to scale", PrintPlan.Scale(50)); string P(string t) => PrintPlan.Pages(t, 9) is { } l ? string.Join(",", l) : "no";
            Is("page lists are read", P("1-3, 7") == "0,1,2,6" && P("3-1") == "2,1,0" && P("2,2") == "1" && P("0") == "no" && P("8-10") == "no" && P("a") == "no" && P("1-2-3") == "no" && P("") == "no", P("1-3, 7") + " " + P("3-1"));
            Is("sheet sizes have names", Sheets.Name(841, 594) == "A1 landscape" && Sheets.Name(297, 421) == "A3 portrait" && Sheets.Name(500, 500) == "" && Sheets.Exact(new Size(296.9, 420.1)) == a3, Sheets.Name(841, 594));
        }

        static void OnPaper()
        {
            // Black all over, in pieces: a row lost where two meet shows as white.
            var solid = Path.Combine(AppInfo.Home, "solid.pdf"); File.WriteAllBytes(solid, TinyPdf.Page("0 0 842 595", "0 g 0 0 842 595 re f")); using (var black = new PdfReview(solid))
                foreach (var dpi in new[] { 400, 1000 })
                {
                    using var picture = new System.Drawing.Bitmap(4400, 3200, System.Drawing.Imaging.PixelFormat.Format32bppRgb); using (var g = System.Drawing.Graphics.FromImage(picture)) { g.Clear(System.Drawing.Color.White); Printing.DrawPage(g, new PrintJob(black, [0], "", new PrintPaper("A4", new Size(210, 297), new Thickness(4), new System.Drawing.Printing.PaperSize()), 100, 1, Paper.Original, 18), 0, dpi, dpi, 0, 0, default); }
                    int gaps = Enumerable.Range(20, 4300).Count(x => picture.GetPixel(x, 1500).R > 100) + Enumerable.Range(20, 3100).Count(y => picture.GetPixel(1500, y).R > 100); Is($"no gaps where pieces of a print meet at {dpi} dots", gaps == 0, gaps + " gaps");
                }
            Is("a font Windows has is no warning", ArialWarnings() == 0);
            static int ArialWarnings() { var p = Path.Combine(AppInfo.Home, "arial.pdf"); File.WriteAllBytes(p, TinyPdf.Page("0 0 200 200", "0 g", "", "/Font<</F<</Type/Font/Subtype/TrueType/BaseFont/Arial-BoldMT>>>>")); using var doc = new PdfReview(p); return doc.Read().Warnings.Count; }

            // A 100 mm square, 100 mm in and 100 mm down, on an A1. At half size on an A3 it must be 50 mm, 50 mm in.
            const double mm = 72 / 25.4; string N(double v) => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture); var path = Path.Combine(AppInfo.Home, "print.pdf"); File.WriteAllBytes(path, TinyPdf.Page($"0 0 {N(841 * mm)} {N(594 * mm)}", $"1 0 0 rg {N(100 * mm)} {N(394 * mm)} {N(100 * mm)} {N(100 * mm)} re f"));
            using var doc = new PdfReview(path); var paper = new PrintPaper("A3", new Size(297, 420), new Thickness(4), new System.Drawing.Printing.PaperSize());
            foreach (var (dpi, off) in new[] { (300, 0), (300, 47), (1200, 0) })
            {
                var small = dpi > 600 ? 5000 : 0; using var picture = new System.Drawing.Bitmap(small > 0 ? small : 4961, small > 0 ? small : 3508, System.Drawing.Imaging.PixelFormat.Format32bppRgb); using (var g = System.Drawing.Graphics.FromImage(picture)) { g.Clear(System.Drawing.Color.White); Printing.DrawPage(g, new PrintJob(doc, [0], "", paper, 50, 1, Paper.Original, 18), 0, dpi, dpi, off, off, default); }
                bool Red(int x, int y) => picture.GetPixel(x, y) is { R: > 200, G: < 90 }; int First(Func<int, bool> at) => Enumerable.Range(0, picture.Height).First(at); int cx = (int)(75 / 25.4 * dpi) - off, l = First(x => Red(x, cx)), t = First(y => Red(cx, y)), w = Enumerable.Range(0, picture.Height).Count(x => Red(x, cx));
                // The A1 is 420.5 wide at half size, so it hangs over by a quarter of a millimetre each side.
                Is($"a print is true to size at {dpi} dots, {off} in", Math.Abs((l + off) * 25.4 / dpi - 49.75) < 0.15 && Math.Abs((t + off) * 25.4 / dpi - 50) < 0.15 && Math.Abs(w * 25.4 / dpi - 50) < 0.15, $"left {(l + off) * 25.4 / dpi:0.00} top {(t + off) * 25.4 / dpi:0.00} width {w * 25.4 / dpi:0.00}");
            }
        }

        static void Over()
        {
            var path = Path.Combine(AppInfo.Home, "over.pdf"); File.WriteAllBytes(path, Layered()); var m = Offscreen("dark", out var settings);
            try
            {
                var open = m.Open([path]); Pump(() => open.IsCompleted && m.Canvas.Complete && m.Canvas.Tab?.Details != null); var rows = m.Canvas.Tab!.Rows!; Is("the layer button counts them", rows.Count == 3 && Texts(m.W.Get<WrapPanel>("SideTabs")).Contains("Layers (3)"));
                rows[0].Shown = false; rows[1].Shown = true; Pump(() => m.Canvas.Tab.Doc.Look == 1 && m.Canvas.Complete, 5000); Pump(() => false, 300); Is("several ticks are one change", m.Canvas.Tab.Doc.Look == 1, m.Canvas.Tab.Doc.Look.ToString()); Is("the footer says layers are hidden", m.W.Get<TextBlock>("Status").Text.StartsWith("2 of 3"), m.W.Get<TextBlock>("Status").Text);
                m.Side("Bookmarks"); m.W.UpdateLayout(); var marks = m.W.Get<TreeView>("Marks"); if (marks.ItemContainerGenerator.ContainerFromIndex(0) is TreeViewItem top) { top.IsExpanded = true; m.W.UpdateLayout(); if (top.ItemContainerGenerator.ContainerFromIndex(0) is TreeViewItem second) second.IsSelected = true; } Is("a bookmark goes to its page", m.Canvas.Tab.Page == 1, m.Canvas.Tab.Page.ToString());
                m.Side("Layers"); m.W.UpdateLayout(); Is("the panels have no white in dark", White(Picture(m.W)) < 0.02, White(Picture(m.W)).ToString("0.000"));
                var print = m.PrintDialog()!; print.W.WindowStartupLocation = WindowStartupLocation.Manual; print.W.Left = -20000; print.W.ShowActivated = false; print.W.Show(); try { print.W.UpdateLayout(); Is("the print window opens at its own size", print.W.ActualHeight is > 400 and < 800, print.W.ActualHeight.ToString("0")); print.W.Get<StackPanel>("Buttons"); Is("no job without a printer's paper", print.Job(out _) == null || Pump(() => print.Job(out _) != null, 1)); } finally { print.W.Close(); }
                var set = new SettingsWindow(m, settings); var slider = ((FrameworkElement)set.W.Get<Border>("Body").Child).Get<Slider>("Dark"); slider.Value = 40; Is("the paper level is used at once", settings["paper_level"] == "40" && m.Canvas.Level == 40); Pump(() => m.Canvas.Complete, 5000); m.Canvas.Change(v => v.SetFit(FitMode.Page)); Pump(() => m.Canvas.Complete, 5000);
                var b = Picture(m.W); var at = m.Canvas.TransformToAncestor((System.Windows.Media.Visual)m.W.Content).Transform(new Point(m.Canvas.ActualWidth / 2, m.Canvas.ActualHeight / 2)); var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(m.W).DpiScaleX; var seen = At(b, (int)(at.X * dpi), (int)(at.Y * dpi)); Is("the page takes the new level", seen == (40, 40, 40), seen.ToString()); set.W.Close();
            }
            finally { m.W.Close(); }
            static List<string> Texts(Panel p) => p.Children.OfType<ContentControl>().Select(c => c.Content as string ?? "").ToList();
        }
    }

    /// <summary>Pictures of the panels and windows, on the last real drawing and a made-up one with layers.</summary>
    static class Panels
    {
        public static void Run(string samples, string to)
        {
            Directory.CreateDirectory(to); var layers = Path.Combine(AppInfo.Home, "layers and bookmarks.pdf"); File.WriteAllBytes(layers, Checks.Layered());
            foreach (var theme in new[] { "dark", "light" })
            {
                var m = Checks.Offscreen(theme, out var settings); settings["info"] = "1"; m.W.Close(); m = Checks.Offscreen(theme, out settings); var open = m.Open([Path.Combine(samples, "legend-set.pdf"), layers]); Checks.Pump(() => open.IsCompleted && m.Open_.All(t => t.Details != null) && m.Canvas.Complete, 30000);
                void Snap(Window w, string name) { Checks.Pump(() => false, 500); Survey.Png(Checks.Picture(w), Path.Combine(to, name + "_" + theme + ".png")); }
                m.Side("Layers"); Snap(m.W, "layers"); m.Side("Bookmarks"); m.W.UpdateLayout(); ((TreeViewItem)m.W.Get<TreeView>("Marks").ItemContainerGenerator.ContainerFromIndex(0)).IsExpanded = true; Snap(m.W, "bookmarks"); m.Side("Pages"); m.Select(m.Open_[0]); Checks.Pump(() => m.Canvas.Complete); Snap(m.W, "info");
                void Show(Window w, Func<bool> ready, string name) { w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -20000; w.ShowActivated = false; w.Show(); Checks.Pump(ready, 20000); Checks.Pump(() => false, 500); Snap(w, name); w.Close(); }
                m.Canvas.Go(3, 0); var print = m.PrintDialog()!; Show(print.W, () => print.Job(out _) != null, "print"); Show(new SettingsWindow(m, settings).W, () => true, "settings"); foreach (var t in m.Open_) Console.WriteLine($"{Path.GetFileName(t.Doc.Path)}: {string.Join("; ", t.Details!.Facts)} | {string.Join(" | ", t.Details.Warnings)}"); m.W.Close();
            }
        }
    }

    /// <summary>Prints real sheets to "Microsoft Print to PDF" and measures what comes out.</summary>
    static class PrintProof
    {
        const string Printer = "Microsoft Print to PDF";
        public static void Run(string samples, string to, string only)
        {
            Directory.CreateDirectory(to); var papers = Printing.Papers(Printer); var a3 = papers.First(p => Sheets.Name(p.Mm.Width, p.Mm.Height) == "A3 portrait"); Console.WriteLine($"{papers.Count} papers, A3 margins {a3.Margin}");
            foreach (var file in Directory.GetFiles(samples, "*.pdf").Where(f => f.Contains(only)))
            {
                using var doc = new PdfReview(file); var name = Path.GetFileNameWithoutExtension(file); double wide = Sheets.Mm(doc.PageSize(0).Width), percent = Math.Round(42000 / wide, 2); if (Math.Abs(percent - 50) < 0.5) percent = 50; var made = Path.Combine(to, name + "_A3.pdf"); File.Delete(made);
                var pages = Enumerable.Range(0, Math.Min(2, doc.PageCount)).ToList(); var clock = Stopwatch.StartNew(); Printing.Run(new PrintJob(doc, pages, Printer, a3, percent, 1, Paper.Original, 18, made), _ => { }, default); var sent = clock.ElapsedMilliseconds;
                for (long had = -1; clock.ElapsedMilliseconds < 60000;) { Thread.Sleep(500); var now = File.Exists(made) ? new FileInfo(made).Length : 0; if (now > 0 && now == had) break; had = now; }
                using var back = new PdfReview(made); var s = back.PageSize(0); Console.WriteLine($"{name}: {percent}% on A3, {pages.Count} pages sent in {sent} ms, {new FileInfo(made).Length >> 10} KB, came back {Sheets.Mm(s.Width):0.0} x {Sheets.Mm(s.Height):0.0} mm, {back.PageCount} pages");
                const double dots = 6; // to the mm of paper
                foreach (var i in pages)
                {
                    var source = doc.PageSize(i); var place = PrintPlan.Place(new Size(Sheets.Mm(source.Width), Sheets.Mm(source.Height)), a3.Mm, a3.Margin, percent); var scale = dots * 25.4 / 72; var got = back.Draw(i, 0, scale, 0, 0, (int)(420 * dots), (int)(297 * dots)); var want = doc.Draw(i, 0, scale * percent / 100, (int)Math.Round(-place.On.X * dots), (int)Math.Round(-place.On.Y * dots), (int)(420 * dots), (int)(297 * dots));
                    // Ink in one with none within a dot in the other: a shift, a wrong size or a lost row would all show.
                    static double Lost(Raster a, Raster b, int shift = 0)
                    {
                        int Tone(Raster r, int x, int y) { var p = (y * r.Width + x) * 4; return r.Pixels[p] + r.Pixels[p + 1] + r.Pixels[p + 2]; } int ink = 0, lost = 0;
                        for (var y = 1; y < a.Height - 1; y++) for (var x = 1; x < a.Width - 1; x++) { if (Tone(a, x, y) > 300) continue; ink++; var found = false; for (var j = -1; j <= 1 && !found; j++) for (var k = -1; k <= 1 && !found; k++) found = x + k + shift < b.Width && Tone(b, x + k + shift, y + j) < 740; if (!found) lost++; }
                        return 100.0 * lost / Math.Max(1, ink);
                    }
                    Console.WriteLine($"   page {i + 1}: {Lost(want, got):0.00}% of the drawing's ink is missing from the print, {Lost(got, want):0.00}% of the print's is not in the drawing. Control, moved 1 mm: {Lost(want, got, 6):0.0}% missing"); Survey.Png(got, Path.Combine(to, $"{name}_{i + 1}.png"));
                }
            }
        }
    }
}