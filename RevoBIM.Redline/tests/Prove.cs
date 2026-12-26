using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.Pdf;
using Point = System.Windows.Point;

namespace RevoBIM.Redline.Tests
{
    /// <summary>The Phase 0 proofs, run on the real drawings in samples\private.</summary>
    static class Prove
    {
        static string Stem(string p) => Path.GetFileNameWithoutExtension(p);
        static byte Max(byte[] p, int i) => Math.Max(p[i], Math.Max(p[i + 1], p[i + 2]));
        static byte Min(byte[] p, int i) => Math.Min(p[i], Math.Min(p[i + 1], p[i + 2]));

        /// <summary>Share of plain white that became paper, and of solid black that became white. Only pixels whose neighbours match, so soft edges don't count.</summary>
        public static (double White, double Black, long Blacks) Compare(Raster a, Raster b, int paper = 18)
        {
            long white = 0, whiteOk = 0, black = 0, blackOk = 0;
            for (var y = 1; y < a.Height - 1; y++) for (var x = 1; x < a.Width - 1; x++)
            {
                var i = (y * a.Width + x) * 4; int[] near = [i, i - 4, i + 4, i - a.Width * 4, i + a.Width * 4];
                if (near.All(n => Min(a.Pixels, n) == 255)) { white++; if (Max(b.Pixels, i) <= paper + 2 && Min(b.Pixels, i) >= paper - 2) whiteOk++; }
                else if (near.All(n => Max(a.Pixels, n) <= 4)) { black++; if (Min(b.Pixels, i) >= 250) blackOk++; }
            }
            return (white == 0 ? 1 : (double)whiteOk / white, black == 0 ? 1 : (double)blackOk / black, black);
        }

        public static void Dark(string folder, string outDir, string only)
        {
            Directory.CreateDirectory(outDir);
            foreach (var path in Directory.GetFiles(folder, "*.pdf").Where(p => p.Contains(only))) foreach (var mode in Enum.GetValues<DarkMode>())
            {
                var before = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))); var target = Path.Combine(outDir, Stem(path) + (mode == DarkMode.KeepColours ? "_Dark" : "_Inverted") + ".pdf"); var clock = Stopwatch.StartNew();
                DarkResult r; try { r = DarkCopy.Save(path, target, mode); } catch (Exception ex) { Console.WriteLine($"FAILED {Stem(path)} {mode}: {ex}"); continue; }
                Console.WriteLine($"{Stem(path)} {mode}: {clock.ElapsedMilliseconds} ms, {new FileInfo(path).Length / 1024} KB to {(File.Exists(target) ? new FileInfo(target).Length / 1024 : 0)} KB, original {(before == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) ? "unchanged" : "CHANGED")}, problems: {(r.Problems.Count == 0 ? "none" : string.Join("; ", r.Problems))}");
                if (r.Problems.Count > 0) continue;
                using var a = new PdfFile(path); using var b = new PdfFile(target);
                foreach (var p in r.Pages)
                {
                    var scale = 2000 / a.Size(p.Number - 1).Width; var y = b.RenderWhole(p.Number - 1, scale); var c = Compare(a.RenderWhole(p.Number - 1, scale), y);
                    Console.WriteLine($"   page {p.Number} {p.Route} {p.Note} pictures {p.Pictures}: white to paper {c.White:P2}, black to white {c.Black:P2} of {c.Blacks}"); if (mode == DarkMode.KeepColours)
                    {
                        // What the screen would show if finished tiles were recoloured, against the recoloured file itself.
                        var tile = a.RenderWhole(p.Number - 1, scale); var rgb = new byte[tile.Width * tile.Height * 3]; for (var i = 0; i < tile.Width * tile.Height; i++) { rgb[i * 3] = tile.Pixels[i * 4 + 2]; rgb[i * 3 + 1] = tile.Pixels[i * 4 + 1]; rgb[i * 3 + 2] = tile.Pixels[i * 4]; }
                        var ticks = Stopwatch.StartNew(); new Pictures(ColourRule.DefaultPaper).Map(rgb); var ms = ticks.ElapsedMilliseconds; long far = 0, ink = 0; for (var i = 0; i < tile.Width * tile.Height; i++) { if (Min(tile.Pixels, i * 4) < 250) ink++; if (Math.Abs(rgb[i * 3] - y.Pixels[i * 4 + 2]) > 40 || Math.Abs(rgb[i * 3 + 1] - y.Pixels[i * 4 + 1]) > 40 || Math.Abs(rgb[i * 3 + 2] - y.Pixels[i * 4]) > 40) { far++; } }
                        Console.WriteLine($"      recolouring the finished tile instead: {ms} ms, {(double)far / Math.Max(1, ink):P1} of drawn pixels clearly differ from the file");
                    }
                    Survey.Png(y, Path.Combine(outDir, Stem(target) + "_" + p.Number + ".png"));
                }
            }
        }

        public static void Marks(string folder, string outDir)
        {
            Directory.CreateDirectory(outDir);
            VectorItem symbol; using (var f = new PdfFile(Path.Combine(folder, "legend-set.pdf"))) symbol = VectorSnip.Lift(f, 1, Legend(f, Symbols[0].Box));
            foreach (var path in Directory.GetFiles(folder, "*.pdf")) foreach (var turn in new[] { 0, 90, 180, 270 })
            {
                using var doc = PdfReader.Open(new MemoryStream(File.ReadAllBytes(path)), PdfDocumentOpenMode.Modify); var page = doc.Pages[0]; page.Elements.SetInteger("/Rotate", (page.Rotate + turn) % 360);
                using var plainStream = new MemoryStream(); doc.Save(plainStream, false); var plain = plainStream.ToArray();
                using var doc2 = PdfReader.Open(new MemoryStream(plain), PdfDocumentOpenMode.Modify); page = doc2.Pages[0]; var box = page.MediaBox; var t = new PageTransform(box.X1, box.Y1, box.X2, box.Y2, page.Rotate);
                Point At(double x, double y) { var p = t.ToPage(t.Width * x, t.Height * y); return new Point(p.X, p.Y); }
                var w = new AnnotationWriter(doc2, page, "Redline test"); var red = Rgb.From(220, 30, 30);
                w.Cloud([At(.1, .1), At(.3, .1), At(.3, .25), At(.1, .25)], red, 2, 9, "Clash here"); w.Arrow(At(.4, .3), At(.32, .2), red, 3, "This one");
                w.Callout(At(.5, .5), At(.55, .55), 260, 60, 18, red, "Move duct 150 up\nto clear the beam (typ)"); w.Symbol(symbol, At(.7, .3), 4, "Cassette unit");
                var target = Path.Combine(outDir, Stem(path) + "_marked_" + page.Rotate + ".pdf"); doc2.Save(target);
                using var a = new PdfFile(plain); using var b = new PdfFile(target); var size = a.Size(0); var scale = 1600 / size.Width; Raster x0 = a.RenderWhole(0, scale), y0 = b.RenderWhole(0, scale), bare = b.RenderWhole(0, scale, false);
                Console.WriteLine($"{Path.GetFileName(target)}: annotations {string.Join(",", b.Annotations(0))}, text same {a.Text(0) == b.Text(0)}, drawing underneath identical {x0.Pixels.SequenceEqual(bare.Pixels)}, marks visible {!x0.Pixels.SequenceEqual(y0.Pixels)}, sizes {t.Width:0}x{t.Height:0} / {size.Width:0}x{size.Height:0}");
                Survey.Png(y0, Path.ChangeExtension(target, ".png"));
            }
        }

        // Boxes in the 2000-pixel-wide survey picture of the legend sheet.
        static readonly (string Name, Rect Box)[] Symbols = [("Cassette unit", new Rect(122, 664, 44, 43)), ("Supply diffuser", new Rect(119, 505, 46, 47)), ("Roof fan", new Rect(130, 783, 28, 26)), ("Flow bubble with text", new Rect(283, 491.2, 28, 26)), ("Heading text", new Rect(112, 598, 375, 20))];
        static Rect Legend(PdfFile f, Rect seen)
        {
            var s = f.Size(1); var k = s.Width / 2000; var t = new PageTransform(0, 0, s.Width, s.Height, 0); var a = t.ToPage(seen.Left * k, seen.Top * k); var b = t.ToPage(seen.Right * k, seen.Bottom * k); return new Rect(new Point(a.X, a.Y), new Point(b.X, b.Y));
        }

        public static void Snip(string folder, string outDir)
        {
            using var f = new PdfFile(Path.Combine(folder, "legend-set.pdf")); const double zoom = 12; var size = f.Size(1);
            foreach (var (name, seen) in Symbols)
            {
                var box = Legend(f, seen); var item = VectorSnip.Lift(f, 1, box);
                Console.WriteLine($"{name}: {item.Paths.Count} pieces ({item.Paths.Count(p => p.IsWhiteFill)} white), {item.Paths.Sum(p => p.Segs.Count)} segments, {item.Width / 72 * 25.4:0.0} x {item.Height / 72 * 25.4:0.0} mm, {item.Content().Length} bytes; {string.Join("; ", item.Notes)}");
                if (item.Paths.Count == 0) continue;
                // The same bit of the sheet, and the item alone on an empty page of the same size.
                int wide = (int)(box.Width * zoom), high = (int)(box.Height * zoom); var original = f.Render(1, zoom, (int)Math.Round(box.Left * zoom), (int)Math.Round((size.Height - box.Bottom) * zoom), wide, high);
                foreach (var masks in new[] { true, false })
                {
                    // Lined up on the darkest extent of both, since the item has been moved to its own middle.
                    using var alone = new PdfFile(TinyPdf.Page($"0 0 {PdfItems.N(box.Width)} {PdfItems.N(box.Height)}", $"1 0 0 1 {PdfItems.N(box.Width / 2)} {PdfItems.N(box.Height / 2)} cm " + item.Content(masks))); var copy = alone.Render(0, zoom, 0, 0, wide, high);
                    var (sx, sy) = Shift(original, copy); int dx = sx, dy = sy; long ink = 0, wrong = 0, best = long.MaxValue;
                    for (var i = -2; i <= 2; i++) for (var j = -2; j <= 2; j++) { long sum = 0; for (var y = 0; y < high; y += 2) for (var x = 0; x < wide; x += 2) sum += Math.Abs(Grey(original, x, y) - Grey(copy, x - sx - i, y - sy - j)); if (sum < best) { best = sum; dx = sx + i; dy = sy + j; } }
                    bool Near(Raster r, int x, int y, bool dark) { for (var i = -1; i <= 1; i++) for (var j = -1; j <= 1; j++) if (Grey(r, x + i, y + j) < 128 == dark) return true; return false; }
                    for (var y = 0; y < high; y++) for (var x = 0; x < wide; x++) { int u = Grey(original, x, y), v = Grey(copy, x - dx, y - dy); if (u < 128) ink++; if (u < 128 != v < 128 && !(Near(copy, x - dx, y - dy, u < 128) && Near(original, x, y, v < 128))) wrong++; }
                    Console.WriteLine($"   {(masks ? "with white masks" : "white removed")}: {wrong} of {ink} dark pixels differ by more than a pixel ({(double)wrong / Math.Max(1, ink):P1})"); Survey.Png(copy, Path.Combine(outDir, name + (masks ? "_item.png" : "_item_clear.png")));
                }
                Survey.Png(original, Path.Combine(outDir, name + "_sheet.png"));
            }
        }
        static int Grey(Raster r, int x, int y) { if (x < 0 || y < 0 || x >= r.Width || y >= r.Height) return 255; var i = (y * r.Width + x) * 4; return (r.Pixels[i] + r.Pixels[i + 1] + r.Pixels[i + 2]) / 3; }
        static (int, int) Shift(Raster a, Raster b)
        {
            static (int L, int T) First(Raster r) { int l = r.Width, t = r.Height; for (var y = 0; y < r.Height; y++) for (var x = 0; x < r.Width; x++) if (Grey(r, x, y) < 128) { l = Math.Min(l, x); t = Math.Min(t, y); } return (l, t); }
            var p = First(a); var q = First(b); return (p.L - q.L, p.T - q.T);
        }

        public static void Stress(string folder, string outDir, int rounds, int part)
        {
            var files = Directory.GetFiles(folder, "*.pdf").Concat(Directory.GetFiles(outDir, "*.pdf", SearchOption.AllDirectories)).Order().Take(20).Where((_, i) => part == 0 || i % 4 == part - 1).ToArray(); var me = Process.GetCurrentProcess(); var clock = Stopwatch.StartNew(); long tiles = 0; double slowest = 0;
            Console.WriteLine($"{files.Length} files, {rounds} rounds");
            for (var n = 1; n <= rounds; n++)
            {
                foreach (var path in files)
                {
                    using var f = new PdfFile(path); var s = f.Size(0);
                    for (var k = 0; k < 4; k++) { var one = Stopwatch.StartNew(); f.Render(0, 1.5, (int)(s.Width * 1.5 * (k % 2) / 2), (int)(s.Height * 1.5 * (k / 2) / 2), 512, 512); tiles++; slowest = Math.Max(slowest, one.Elapsed.TotalMilliseconds); }
                }
                if (n == 1 || n % 10 == 0) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); me.Refresh(); Console.WriteLine($"   round {n}: {me.PrivateMemorySize64 / 1048576} MB private, {me.HandleCount} handles, {clock.Elapsed.TotalSeconds:0} s"); }
            }
            Console.WriteLine($"   {tiles} tiles, slowest {slowest:0} ms");
            foreach (var path in Directory.GetFiles(folder, "*.pdf"))
            {
                var bytes = File.ReadAllBytes(path); clock.Restart(); using var f = new PdfFile(bytes); var s = f.Size(0); var open = clock.ElapsedMilliseconds; f.RenderWhole(0, 1800 / s.Width); var whole = clock.ElapsedMilliseconds;
                clock.Restart(); f.OnPage(0, p => { for (var k = 0; k < 8; k++) PdfFile.Draw(p, 2, (k % 4) * 512, (k / 4) * 512, 512, 512, true); return 0; });
                Console.WriteLine($"   {Stem(path)}: open {open} ms, first whole view {whole} ms, 8 sharp tiles with the page kept open {clock.ElapsedMilliseconds} ms");
            }
        }

        public static void Dwg(string folder)
        {
            foreach (var path in Directory.GetFiles(folder, "*.dwg"))
            {
                Console.WriteLine("=== " + Path.GetFileName(path)); var said = new List<string>(); var clock = Stopwatch.StartNew(); CadDocument doc;
                try { using var r = new DwgReader(path, (_, e) => said.Add(e.NotificationType + ": " + e.Message)); r.Configuration.KeepUnknownEntities = true; doc = r.Read(); } catch (Exception ex) { Console.WriteLine("  FAILED " + ex); continue; }
                Console.WriteLine($"  read in {clock.ElapsedMilliseconds} ms, {doc.Header.VersionString}, units {doc.Header.InsUnits}, extents {doc.Header.ModelSpaceExtMin} to {doc.Header.ModelSpaceExtMax}");
                foreach (var g in doc.Entities.GroupBy(e => e.GetType().Name).OrderByDescending(g => g.Count())) Console.WriteLine($"    model {g.Count(),6} {g.Key}");
                foreach (var g in doc.BlockRecords.Where(b => !b.Name.StartsWith("*Model")).SelectMany(b => b.Entities).GroupBy(e => e.GetType().Name).OrderByDescending(g => g.Count())) Console.WriteLine($"    blocks and layouts {g.Count(),6} {g.Key}");
                Console.WriteLine($"  layers {doc.Layers.Count()}, blocks {doc.BlockRecords.Count()}, layouts {string.Join(", ", doc.Layouts?.Select(l => l.Name + " (" + (l.AssociatedBlock?.Entities.Count() ?? 0) + ")") ?? [])}");
                Console.WriteLine($"  linetypes {string.Join(", ", doc.LineTypes.Select(l => l.Name).Take(20))}");
                Console.WriteLine($"  xrefs {string.Join(", ", doc.BlockRecords.Where(b => b.Flags.HasFlag(ACadSharp.Blocks.BlockTypeFlags.XRef) || b.Flags.HasFlag(ACadSharp.Blocks.BlockTypeFlags.XRefOverlay)).Select(b => b.Name + " <" + b.BlockEntity.XRefPath + "> " + b.Entities.Count()))}");
                var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts); Console.WriteLine($"  fonts {string.Join(", ", doc.TextStyles.Select(s => s.Filename + (s.BigFontFilename is { Length: > 0 } b ? "+" + b : "") + (File.Exists(Path.Combine(fonts, s.Filename ?? "?")) ? "" : " (not in Windows)")).Distinct())}");
                foreach (var g in said.GroupBy(s => System.Text.RegularExpressions.Regex.Replace(s, @"[0-9A-F]*\d[0-9A-F]*", "#")).OrderByDescending(g => g.Count()).Take(20)) Console.WriteLine($"    note {g.Count(),5} {(g.Key.Length > 170 ? g.Key[..170] : g.Key)}");
            }
        }
    }
}
