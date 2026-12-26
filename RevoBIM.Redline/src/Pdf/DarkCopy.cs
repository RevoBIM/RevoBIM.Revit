using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    public enum DarkMode { KeepColours, FullInvert }
    public enum DarkRoute { Recolour, Overlay }
    public sealed record DarkPage(int Number, DarkRoute Route, string Note, int Pictures);
    public sealed record DarkResult(List<DarkPage> Pages, List<string> Problems);

    /// <summary>Saves an inverted copy. The original is only ever read; the copy is written beside its final name, checked, then moved into place.</summary>
    public static class DarkCopy
    {
        public const string Tag = "/RevoBIMRedline";

        public static DarkResult Save(string source, string target, DarkMode mode, double paper = ColourRule.DefaultPaper)
        {
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("A dark copy can't replace the original.");
            var bytes = File.ReadAllBytes(source); var made = Make(bytes, Path.GetFileName(source), mode, paper, out var pages); var white = WhiteLeft(bytes, made, paper); static List<int> Bad(List<double> w) => Enumerable.Range(1, w.Count).Where(n => w[n - 1] > 0.1).ToList();
            if (Bad(white).Count > 0 && mode == DarkMode.KeepColours) { made = Make(bytes, Path.GetFileName(source), mode, paper, out pages, Bad(white)); white = WhiteLeft(bytes, made, paper); }
            for (var i = 0; i < pages.Count && i < white.Count; i++) if (white[i] > 0.002 && pages[i].Note == "") pages[i] = pages[i] with { Note = $"{white[i]:P1} of the paper is still white" };
            var problems = Check(bytes, made); problems.AddRange(Bad(white).Select(n => "page " + n + ": the paper is still white"));
            if (problems.Count > 0) return new DarkResult(pages, problems);
            var temp = target + ".part"; File.WriteAllBytes(temp, made); File.Move(temp, target, true);
            return new DarkResult(pages, problems);
        }

        public static byte[] Make(byte[] source, string name, DarkMode mode, double paper, out List<DarkPage> pages, List<int>? cover = null)
        {
            using var doc = PdfReader.Open(new MemoryStream(source), PdfDocumentOpenMode.Modify);
            if (doc.Internals.Catalog.Elements.ContainsKey(Tag)) throw new InvalidDataException("This is already a dark copy.");
            var recolour = new Recolour(doc, paper); pages = [];
            for (var i = 0; i < doc.PageCount; i++)
            {
                var page = doc.Pages[i]; var note = "";
                if (cover?.Contains(i + 1) == true) note = "a picture covers the page";
                else if (mode == DarkMode.KeepColours)
                    try { Redraw(doc, page, recolour, paper); pages.Add(new DarkPage(i + 1, DarkRoute.Recolour, "", recolour.Pictures)); continue; }
                    catch (NotConvertible ex) { note = ex.Message; }
                Cover(doc, page, paper); pages.Add(new DarkPage(i + 1, DarkRoute.Overlay, note, 0));
            }
            var tag = new PdfDictionary(doc); tag.Elements.SetString("/DarkCopyOf", name); tag.Elements.SetString("/Sha256", Convert.ToHexString(SHA256.HashData(source))); doc.Internals.Catalog.Elements[Tag] = tag;
            using var to = new MemoryStream(); doc.Save(to, false); return to.ToArray();
        }

        static List<PdfDictionary> Contents(PdfPage page) => page.Elements["/Contents"].Real() switch
        {
            PdfArray a => a.Elements.Select(e => e.Real()).OfType<PdfDictionary>().ToList(), PdfDictionary d => [d], _ => [],
        };

        static byte[] Joined(PdfPage page) => Contents(page).SelectMany(d => PdfItems.Bytes(d).Append((byte)'\n')).ToArray();
        static PdfDictionary ResourcesOf(PdfDocument doc, PdfPage page) => page.Elements["/Resources"].Real() as PdfDictionary ?? new PdfDictionary(doc);
        static string Sheet(PdfPage page) { var b = page.MediaBox; return $"{PdfItems.N(Math.Min(b.X1, b.X2))} {PdfItems.N(Math.Min(b.Y1, b.Y2))} {PdfItems.N(Math.Abs(b.X2 - b.X1))} {PdfItems.N(Math.Abs(b.Y2 - b.Y1))} re f"; }

        static void Redraw(PdfDocument doc, PdfPage page, Recolour recolour, double paper)
        {
            var had = ResourcesOf(doc, page); var drawing = recolour.Page(Joined(page), had); var pictures = recolour.Pictures; var resources = recolour.Resources(had);
            // Everything that can fail has been done. Only now is the page touched.
            var start = Encoding.Latin1.GetBytes($"q {PdfItems.N(paper)} g {Sheet(page)} Q\nq\n");
            page.Elements["/Resources"] = resources; page.Elements["/Contents"] = PdfItems.NewStream(doc, [.. start, .. drawing, (byte)'Q', (byte)'\n']).Reference!;
        }

        /// <summary>White, the page, white in Difference, then the paper in Lighten. The page's own instructions are not rewritten.</summary>
        static void Cover(PdfDocument doc, PdfPage page, double paper)
        {
            var open = 0; foreach (var op in ContentReader.Read(Joined(page))) open += op.Name == "q" ? 1 : op.Name == "Q" && open > 0 ? -1 : 0;
            var resources = ResourcesOf(doc, page).Clone(); var states = resources.Elements["/ExtGState"].Real() is PdfDictionary g ? g.Clone() : new PdfDictionary(doc);
            foreach (var (name, mode) in new[] { ("/RbDifference", "/Difference"), ("/RbLighten", "/Lighten") })
            { var s = new PdfDictionary(doc); s.Elements.SetName("/BM", mode); s.Elements["/ca"] = new PdfInteger(1); s.Elements["/SMask"] = new PdfName("/None"); states.Elements[name] = s; }
            resources.Elements["/ExtGState"] = states; page.Elements["/Resources"] = resources;
            var group = new PdfDictionary(doc); group.Elements.SetName("/S", "/Transparency"); group.Elements.SetName("/CS", "/DeviceRGB"); page.Elements["/Group"] = group;
            var list = new PdfArray(doc); list.Elements.Add(PdfItems.NewStream(doc, Encoding.Latin1.GetBytes($"q 1 g {Sheet(page)} Q\nq\n")).Reference!);
            foreach (var c in Contents(page)) if (c.Reference != null) list.Elements.Add(c.Reference);
            var end = string.Concat(Enumerable.Repeat("Q\n", open + 1)); list.Elements.Add(PdfItems.NewStream(doc, Encoding.Latin1.GetBytes($"\n{end}q /RbDifference gs 1 g {Sheet(page)} Q\nq /RbLighten gs {PdfItems.N(paper)} g {Sheet(page)} Q\n")).Reference!);
            page.Elements["/Contents"] = list;
        }

        /// <summary>For each page, the share of plain white that did not become the paper colour.</summary>
        public static List<double> WhiteLeft(byte[] before, byte[] after, double paper)
        {
            var left = new List<double>(); using var a = new PdfFile(before); using var b = new PdfFile(after); if (a.PageCount != b.PageCount) return left; var dark = (int)Math.Round(paper * 255);
            for (var i = 0; i < a.PageCount; i++)
            {
                var scale = 700 / Math.Max(1, a.Size(i).Width); byte[] p = a.RenderWhole(i, scale, false).Pixels, q = b.RenderWhole(i, scale, false).Pixels; if (p.Length != q.Length) { left.Add(1); continue; } long white = 0, ok = 0;
                for (var k = 0; k < p.Length; k += 4) if (p[k] == 255 && p[k + 1] == 255 && p[k + 2] == 255) { white++; if (Math.Abs(q[k] - dark) < 4 && Math.Abs(q[k + 1] - dark) < 4 && Math.Abs(q[k + 2] - dark) < 4) ok++; }
                left.Add(white == 0 ? 0 : 1 - (double)ok / white);
            }
            return left;
        }

        /// <summary>Reopens the copy and compares it with the original. Anything in the list means it must not be saved as good.</summary>
        public static List<string> Check(byte[] before, byte[] after)
        {
            var bad = new List<string>();
            using var a = new PdfFile(before); using var b = new PdfFile(after);
            if (a.PageCount != b.PageCount) { bad.Add($"{a.PageCount} pages became {b.PageCount}"); return bad; }
            if (a.Bookmarks() != b.Bookmarks()) bad.Add("bookmarks changed");
            for (var i = 0; i < a.PageCount; i++)
            {
                var n = "page " + (i + 1) + ": "; System.Windows.Size p = a.Size(i), q = b.Size(i);
                if (Math.Abs(p.Width - q.Width) > 0.01 || Math.Abs(p.Height - q.Height) > 0.01) bad.Add(n + "size changed");
                if (a.Text(i) != b.Text(i)) bad.Add(n + "text changed");
                if (!a.Annotations(i).SequenceEqual(b.Annotations(i))) bad.Add(n + "markups or links changed");
            }
            return bad;
        }
    }
}
