using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using PdfSharp.Pdf;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>
    /// Writes markups as standard PDF annotations, each with its own appearance, so any viewer shows the same thing.
    /// Points are in page coordinates. The appearance is drawn in the same coordinates (its box is the annotation's rectangle), so nothing is scaled;
    /// words and symbols are turned to read the right way up on a rotated page.
    /// </summary>
    public sealed class AnnotationWriter(PdfDocument doc, PdfPage page, string author)
    {
        static string N(double v) => PdfItems.N(v);
        static string P(Point p) => N(p.X) + " " + N(p.Y) + " ";
        PdfArray Numbers(params double[] v) => new(doc, v.Select(n => (PdfItem)new PdfReal(n)).ToArray());
        PdfArray Numbers(IEnumerable<Point> p) => Numbers(p.SelectMany(q => new[] { q.X, q.Y }).ToArray());

        /// <summary>From a direction as seen (x right, y up) to the page's own.</summary>
        Vector Seen(double x, double y) => (((page.Rotate % 360) + 360) % 360) switch { 90 => new Vector(-y, x), 180 => new Vector(-x, -y), 270 => new Vector(y, -x), _ => new Vector(x, y) };
        string Upright(Point at) { var x = Seen(1, 0); var y = Seen(0, 1); return $"{N(x.X)} {N(x.Y)} {N(y.X)} {N(y.Y)} {P(at)}cm "; }

        public PdfDictionary Cloud(IReadOnlyList<Point> corners, Rgb colour, double width, double bump, string comment)
        {
            var area = 0.0; for (var i = 0; i < corners.Count; i++) { Point a = corners[i], b = corners[(i + 1) % corners.Count]; area += a.X * b.Y - b.X * a.Y; }
            var ring = area > 0 ? corners.ToList() : corners.Reverse().ToList(); // anticlockwise, so every bump faces out
            var s = new StringBuilder(PdfItems.Rgb(colour, true) + $" {N(width)} w 1 J 1 j "); var first = true;
            for (var i = 0; i < ring.Count; i++)
            {
                Point a = ring[i], b = ring[(i + 1) % ring.Count]; var along = b - a; var count = Math.Max(1, (int)Math.Round(along.Length / (bump * 2))); var half = along / count / 2; var outward = new Vector(half.Y, -half.X); const double k = 0.5523;
                for (var n = 0; n < count; n++)
                {
                    Point p = a + half * (2 * n), top = p + half + outward, q = p + half * 2; if (first) { s.Append(P(p) + "m "); first = false; }
                    s.Append(P(p + outward * k) + P(top - half * k) + P(top) + "c " + P(top + half * k) + P(q + outward * k) + P(q) + "c ");
                }
            }
            var d = Add("/Polygon", Bounds(corners, bump * 1.2 + width), s + "h S", colour, comment, "Cloud");
            d.Elements["/Vertices"] = Numbers(corners); d.Elements.SetName("/IT", "/PolygonCloud"); Style(d, width);
            var be = new PdfDictionary(doc); be.Elements.SetName("/S", "/C"); be.Elements["/I"] = new PdfInteger(2); d.Elements["/BE"] = be; return d;
        }

        public PdfDictionary Arrow(Point from, Point to, Rgb colour, double width, string comment)
        {
            var d = Add("/Line", Bounds([from, to], width * 6), $"{PdfItems.Rgb(colour, true)} {PdfItems.Rgb(colour, false)} {N(width)} w {ArrowLine(from, to, width)}", colour, comment, "Arrow");
            d.Elements["/L"] = Numbers([from, to]); d.Elements["/LE"] = new PdfArray(doc, new PdfName("/None"), new PdfName("/ClosedArrow")); d.Elements["/IC"] = Numbers(colour.R, colour.G, colour.B); d.Elements.SetName("/IT", "/LineArrow"); Style(d, width); return d;
        }

        static string ArrowLine(Point from, Point to, double width)
        {
            var u = from - to; if (u.Length < 1e-6) return ""; u.Normalize(); var side = new Vector(-u.Y, u.X); var foot = to + u * width * 5;
            return P(from) + "m " + P(foot) + "l S " + P(to) + "m " + P(foot + side * width * 1.8) + "l " + P(foot - side * width * 1.8) + "l h f ";
        }

        /// <summary>The box is width by height as seen, with at as its top left as seen.</summary>
        public PdfDictionary Callout(Point target, Point at, double width, double height, double size, Rgb colour, string words)
        {
            Vector right = Seen(width, 0), down = Seen(0, -height); Point[] box = [at, at + right, at + right + down, at + down];
            var middle = at + down / 2; var from = (target - middle) * right > 0 ? middle + right : middle; var s = new StringBuilder($"{PdfItems.Rgb(colour, true)} {PdfItems.Rgb(colour, false)} 1.5 w ");
            s.Append(ArrowLine(from, target, 1.5)); s.Append("1 g " + P(box[0]) + "m " + P(box[1]) + "l " + P(box[2]) + "l " + P(box[3]) + "l h B " + PdfItems.Rgb(colour, false) + " q " + Upright(at));
            var lines = words.Split('\n'); for (var i = 0; i < lines.Length; i++) s.Append($"BT /Helv {N(size)} Tf {N(size * 0.4)} {N(-size * (1.2 + 1.2 * i))} Td {Words(lines[i])} Tj ET ");
            s.Append('Q'); var text = Bounds(box, 1); var all = Bounds([.. box, target], 12); var d = Add("/FreeText", all, s.ToString(), colour, words, "Callout", Font());
            d.Elements["/CL"] = Numbers([target, from]); d.Elements.SetName("/LE", "/ClosedArrow"); d.Elements.SetName("/IT", "/FreeTextCallout"); d.Elements.SetString("/DA", $"{PdfItems.Rgb(colour, false)} /Helv {N(size)} Tf"); Style(d, 1.5);
            d.Elements["/RD"] = Numbers(text.Left - all.Left, text.Top - all.Top, all.Right - text.Right, all.Bottom - text.Bottom); return d;
        }

        /// <summary>A palette symbol as a stamp with vector artwork.</summary>
        public PdfDictionary Symbol(VectorItem item, Point at, double scale, string subject)
        {
            double w = item.Width * scale / 2, h = item.Height * scale / 2, edge = item.Paths.Select(p => p.Width).DefaultIfEmpty(0).Max() * scale / 2 + 0.5; Vector x = Seen(w, 0), y = Seen(0, h);
            var d = Add("/Stamp", Bounds([at + x + y, at + x - y, at - x + y, at - x - y], edge), "q " + Upright(at) + $"{N(scale)} 0 0 {N(scale)} 0 0 cm " + item.Content(false) + "Q", new Rgb(0, 0, 0), "", subject); d.Elements.SetName("/Name", "/RevoBIMSymbol"); return d;
        }

        static Rect Bounds(IEnumerable<Point> points, double edge) { var r = Rect.Empty; foreach (var p in points) r.Union(p); r.Inflate(edge, edge); return r; }
        static string Words(string s) => "(" + new string(s.Select(c => c < 256 ? c : '?').ToArray()).Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")";
        void Style(PdfDictionary d, double width) { var b = new PdfDictionary(doc); b.Elements.SetName("/S", "/S"); b.Elements["/W"] = new PdfReal(width); d.Elements["/BS"] = b; }

        PdfDictionary Font()
        {
            var f = new PdfDictionary(doc); f.Elements.SetName("/Type", "/Font"); f.Elements.SetName("/Subtype", "/Type1"); f.Elements.SetName("/BaseFont", "/Helvetica"); f.Elements.SetName("/Encoding", "/WinAnsiEncoding");
            var list = new PdfDictionary(doc); list.Elements["/Helv"] = f; var r = new PdfDictionary(doc); r.Elements["/Font"] = list; return r;
        }

        PdfDictionary Add(string kind, Rect r, string drawing, Rgb colour, string comment, string subject, PdfDictionary? resources = null)
        {
            var look = PdfItems.NewStream(doc, Encoding.Latin1.GetBytes(drawing)); look.Elements.SetName("/Type", "/XObject"); look.Elements.SetName("/Subtype", "/Form"); look.Elements["/BBox"] = Numbers(r.Left, r.Top, r.Right, r.Bottom); look.Elements["/Resources"] = resources ?? new PdfDictionary(doc);
            var ap = new PdfDictionary(doc); ap.Elements["/N"] = look.Reference!; var d = new PdfDictionary(doc); var e = d.Elements; var now = "D:" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "Z";
            e.SetName("/Type", "/Annot"); e.SetName("/Subtype", kind); e["/Rect"] = Numbers(r.Left, r.Top, r.Right, r.Bottom); e["/AP"] = ap; e["/F"] = new PdfInteger(4); e["/C"] = Numbers(colour.R, colour.G, colour.B);
            e.SetString("/NM", Guid.NewGuid().ToString()); e.SetString("/T", author); e.SetString("/Subj", subject); e.SetString("/Contents", comment); e.SetString("/M", now); e.SetString("/CreationDate", now); if (page.Reference != null) e["/P"] = page.Reference;
            doc.Internals.AddObject(d);
            if (page.Elements["/Annots"].Real() is not PdfArray list) page.Elements["/Annots"] = list = new PdfArray(doc);
            list.Elements.Add(d.Reference!); return d;
        }
    }
}
