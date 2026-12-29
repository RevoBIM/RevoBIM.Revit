using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.Pdf;

namespace RevoBIM.Redline.Tests
{
    static class Survey
    {
        public static void Png(Raster r, string path) => Png(BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgr32, null, r.Pixels, r.Width * 4), path);
        public static void Png(BitmapSource b, string path)
        {
            var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); using var f = File.Create(path); e.Save(f);
        }

        public static PdfItem? Real(PdfItem? i) => i is PdfReference r ? r.Value : i;

        public static void Run(string folder, string outDir)
        {
            foreach (var path in Directory.GetFiles(folder, "*.pdf"))
            {
                Console.WriteLine("=== " + Path.GetFileName(path));
                using (var f = new PdfFile(path))
                    for (var i = 0; i < f.PageCount; i++)
                    {
                        var s = f.Size(i); if (i < 3) Png(f.RenderWhole(i, 2000 / s.Width), Path.Combine(outDir, Path.GetFileNameWithoutExtension(path) + "_" + (i + 1) + ".png"));
                        if (i < 6) Console.WriteLine($"  page {i + 1}: {s.Width / 72 * 25.4:0} x {s.Height / 72 * 25.4:0} mm, text {f.Text(i).Length}, annots {string.Join(",", f.Annotations(i).GroupBy(k => k).Select(g => g.Key + "x" + g.Count()))}");
                    }
                using var doc = PdfReader.Open(path, PdfDocumentOpenMode.Modify);
                Console.WriteLine($"  producer '{doc.Info.Producer}' creator '{doc.Info.Creator}' v{doc.Version} pages {doc.PageCount} catalog {string.Join(" ", doc.Internals.Catalog.Elements.Keys)}");
                var kinds = new SortedDictionary<string, int>(); void Tick(string k) { kinds.TryGetValue(k, out var n); kinds[k] = n + 1; }
                foreach (var o in doc.Internals.GetAllObjects())
                    if (o is PdfDictionary d)
                    {
                        var sub = d.Elements.GetName("/Subtype"); if (sub != "") Tick(d.Elements.GetName("/Type") + sub + (sub == "/Image" ? $" {Real(d.Elements["/ColorSpace"])?.ToString()?.Split('\n')[0]} bpc{d.Elements.GetInteger("/BitsPerComponent")} mask{d.Elements["/ImageMask"]} f{d.Elements["/Filter"]}" : ""));
                        if (d.Elements.ContainsKey("/PatternType")) Tick("Pattern" + d.Elements.GetInteger("/PatternType") + " paint" + d.Elements.GetInteger("/PaintType"));
                        if (d.Elements.ContainsKey("/ShadingType")) Tick("Shading" + d.Elements.GetInteger("/ShadingType"));
                        if (d.Elements.ContainsKey("/BM")) Tick("BM " + Real(d.Elements["/BM"]));
                        foreach (var k in new[] { "/ca", "/CA" }) if (d.Elements.ContainsKey(k) && d.Elements.GetReal(k) < 1) Tick("transparent " + k);
                        if (d.Elements.ContainsKey("/SMask") && sub != "/Image") Tick("SMask " + Real(d.Elements["/SMask"])?.GetType().Name);
                    }
                foreach (var k in kinds) Console.WriteLine($"  {k.Value,6} {k.Key}");
                foreach (var page in doc.Pages.Cast<PdfPage>().Take(3))
                {
                    var bytes = page.Contents.Elements.OfType<PdfReference>().Select(r => ((PdfDictionary)r.Value).Stream.UnfilteredValue).SelectMany(b => b.Append((byte)'\n')).ToArray();
                    Console.WriteLine($"  rotate {page.Rotate} media {page.MediaBox} crop {page.Elements["/CropBox"]} userunit {page.Elements["/UserUnit"]} content {bytes.Length}");
                    var ops = ContentReader.Read(bytes);
                    Console.WriteLine("    " + string.Join(" ", ops.GroupBy(o => o.Name).OrderByDescending(g => g.Count()).Select(g => g.Key + ":" + g.Count())));
                    foreach (var g in ops.Where(o => o.Name == "BI").GroupBy(o => System.Text.RegularExpressions.Regex.Replace(o.Raw[..o.Raw.IndexOf("ID")], @"\s+", " ")).OrderByDescending(g => g.Count()).Take(8)) Console.WriteLine($"    inline {g.Count()} {g.Key}");
                    Console.WriteLine("    colours " + string.Join(", ", ops.Where(o => o.Name is "rg" or "RG" or "g" or "G" or "k").GroupBy(o => o.Raw).OrderByDescending(g => g.Count()).Take(24).Select(g => g.Key + " x" + g.Count())));
                    var cs = Real(page.Resources.Elements["/ColorSpace"]) as PdfDictionary;
                    if (cs != null) foreach (var k in cs.Elements.Keys.Take(12)) Console.WriteLine("    " + k + " " + (Real(cs.Elements[k])?.ToString() ?? "").Replace("\n", " "));
                }
            }
        }
    }

    static class Program
    {
        static int Main(string[] args)
        {
            // Its own home before anything reads settings, so the real ones are never touched. A window needs an STA thread.
            var home = Path.Combine(Path.GetTempPath(), "redline-bench-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(home); Environment.SetEnvironmentVariable("REDLINE_HOME", home); var code = 1;
            var t = new System.Threading.Thread(() => { System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext()); code = Go(args); }); t.SetApartmentState(System.Threading.ApartmentState.STA); t.Start(); t.Join();
            try { Directory.Delete(home, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("Left behind: " + home); }
            return code;
        }

        static int Go(string[] args)
        {
            var root = AppContext.BaseDirectory; while (!File.Exists(Path.Combine(root, "tests", "Bench.csproj"))) root = Path.GetDirectoryName(root.TrimEnd('\\'))!;
            var only = args.FirstOrDefault(a => a.StartsWith("only="))?[5..] ?? ""; var part = int.Parse(args.FirstOrDefault(a => a.StartsWith("part="))?[5..] ?? "0"); var samples = Path.Combine(root, "samples", "private"); var outDir = Path.Combine(samples, "out");
            if (args.Length == 0) return Checks.Run();
            if (args.Contains("--selftest")) return Checks.Selftest(root, only);
            if (args.Contains("print")) PrintProof.Run(samples, Path.Combine(outDir, "print"), only);
            if (args.Contains("panels")) Panels.Run(samples, Path.Combine(outDir, "panels"));
            if (args.Contains("window")) Tour.Run(samples, Path.Combine(outDir, "window"), only);
            if (args.Contains("speed")) Speed.Run(samples, only); if (args.Contains("tools")) Checks.MarkPictures(System.IO.Path.Combine(samples, "a1-set.pdf"), System.IO.Path.Combine(samples, "out", "tools")); if (args.Contains("saves")) Checks.RealSaves(samples, System.IO.Path.Combine(samples, "out", "saves")); if (args.Contains("engines")) Speed.Engines(samples, only);
            if (args.Contains("survey")) Survey.Run(samples, Path.Combine(outDir, "survey"));
            if (args.Contains("dark")) Prove.Dark(samples, Path.Combine(outDir, "dark"), only);
            if (args.Contains("snips")) Checks.SnipPictures(samples, Path.Combine(outDir, "snips"));
            if (args.Contains("snip")) Prove.Snip(samples, Path.Combine(outDir, "snip"));
            if (args.Contains("marks")) Prove.Marks(samples, Path.Combine(outDir, "marks"));
            if (args.Contains("dwg")) Prove.Dwg(samples);
            if (args.Contains("stress")) Prove.Stress(samples, outDir, 50, part);
            return 0;
        }
    }
}
