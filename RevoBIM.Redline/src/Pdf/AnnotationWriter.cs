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
        Vector Seen(double x, double y) => Shape.Seen(page.Rotate, x, y);
        string Upright(Point at) { var x = Seen(1, 0); var y = Seen(0, 1); return $"{N(x.X)} {N(x.Y)} {N(y.X)} {N(y.Y)} {P(at)}cm "; }

        public PdfDictionary Cloud(IReadOnlyList<Point> corners, Rgb colour, double width, double bump, string comment) => Write(new Markup { Kind = MarkKind.Cloud, Points = corners.ToArray(), Colour = colour, Width = width, Size = bump, Comment = comment, Author = author });
        public PdfDictionary Arrow(Point from, Point to, Rgb colour, double width, string comment) => Write(new Markup { Kind = MarkKind.Arrow, Points = [from, to], Colour = colour, Width = width, Comment = comment, Author = author });

        /// <summary>The box is width by height as seen, with at as its top left as seen.</summary>
        public PdfDictionary Callout(Point target, Point at, double width, double height, double size, Rgb colour, string words) =>
            Write(new Markup { Kind = MarkKind.Callout, Points = [target, at, at + Seen(width, -height)], Colour = colour, Fill = new Rgb(1, 1, 1), Width = 1.5, Size = size, Words = words, Author = author });

        /// <summary>Any markup, with what other programs need to change it and what Redline needs to read it back.</summary>
        public PdfDictionary Write(Markup m)
        {
            var shape = Shape.Of(m, page.Rotate); var s = new StringBuilder(m.Opacity < 1 ? "/Gs gs " : "").Append($"{N(m.Width)} w 1 J 1 j ");
            foreach (var f in shape.Figures)
            {
                if (f.Line is { } line) s.Append(PdfItems.Rgb(line, true)).Append(' '); if (f.Inside is { } inside) s.Append(PdfItems.Rgb(inside, false)).Append(' ');
                foreach (var t in f.Steps) s.Append(t.Op switch { 'M' => P(t.A) + "m ", 'L' => P(t.A) + "l ", 'C' => P(t.A) + P(t.B) + P(t.C) + "c ", _ => "h " });
                s.Append(f.Line != null && f.Inside != null ? "B " : f.Line != null ? "S " : f.Inside != null ? "f " : "n ");
            }
            if (shape.Lines.Count > 0) s.Append(PdfItems.Rgb(m.Colour, false)).Append(' ');
            foreach (var (at, text) in shape.Lines) s.Append($"BT /Helv {N(m.Size)} Tf {N(shape.Right.X)} {N(shape.Right.Y)} {N(-shape.Down.X)} {N(-shape.Down.Y)} {P(at)}Tm {Words(text)} Tj ET ");
            var res = m.Wordy ? Font() : new PdfDictionary(doc);
            if (m.Opacity < 1) { var gs = new PdfDictionary(doc); gs.Elements["/CA"] = new PdfReal(m.Opacity); gs.Elements["/ca"] = new PdfReal(m.Opacity); var all = new PdfDictionary(doc); all.Elements["/Gs"] = gs; res.Elements["/ExtGState"] = all; }

            var kind = m.Kind switch { MarkKind.Cloud or MarkKind.Polygon => "/Polygon", MarkKind.Arrow or MarkKind.Line => "/Line", MarkKind.Rectangle => "/Square", MarkKind.Ellipse => "/Circle", MarkKind.Polyline => "/PolyLine", MarkKind.Pen => "/Ink", MarkKind.Highlight => "/Highlight", _ => "/FreeText" };
            var d = Add(kind, shape.Bounds, s.ToString().TrimEnd(), m.Colour, m.Wordy ? m.Words : m.Comment, m.Kind.ToString(), res); var e = d.Elements; var r = shape.Bounds;
            e.SetString("/NM", m.Id); e.SetString("/T", m.Author); e.SetString("/CreationDate", "D:" + m.Made.ToUniversalTime().ToString("yyyyMMddHHmmss") + "Z"); if (m.Opacity < 1) e["/CA"] = new PdfReal(m.Opacity);
            if (m.Fill is { } fill && !m.Wordy) e["/IC"] = Numbers(fill.R, fill.G, fill.B); if (m.Kind != MarkKind.Highlight) Style(d, m.Kind == MarkKind.Text ? 0 : m.Width);
            switch (m.Kind)
            {
                case MarkKind.Cloud: e["/Vertices"] = Numbers(m.Points); e.SetName("/IT", "/PolygonCloud"); var be = new PdfDictionary(doc); be.Elements.SetName("/S", "/C"); be.Elements["/I"] = new PdfInteger(2); e["/BE"] = be; break;
                case MarkKind.Polygon: case MarkKind.Polyline: e["/Vertices"] = Numbers(m.Points); break;
                case MarkKind.Line: e["/L"] = Numbers(m.Points); break;
                case MarkKind.Arrow: e["/L"] = Numbers(m.Points); e["/LE"] = new PdfArray(doc, new PdfName("/None"), new PdfName("/ClosedArrow")); e["/IC"] = Numbers(m.Colour.R, m.Colour.G, m.Colour.B); e.SetName("/IT", "/LineArrow"); break;
                case MarkKind.Pen: e["/InkList"] = new PdfArray(doc, Numbers(m.Points)); break;
                case MarkKind.Highlight: var h = new Rect(m.Points[0], m.Points[1]); e["/QuadPoints"] = Numbers(h.Left, h.Bottom, h.Right, h.Bottom, h.Left, h.Top, h.Right, h.Top); break;
                default:
                    var b = new Rect(m.Points[^2], m.Points[^1]); e["/RD"] = Numbers(Math.Max(0, b.Left - r.Left), Math.Max(0, b.Top - r.Top), Math.Max(0, r.Right - b.Right), Math.Max(0, r.Bottom - b.Bottom)); if (!m.Wordy) break;
                    e.SetString("/DA", $"{PdfItems.Rgb(m.Colour, false)} /Helv {N(m.Size)} Tf"); if (m.Fill is { } back) e["/C"] = Numbers(back.R, back.G, back.B); else e.Remove("/C"); // for words, C is the paper behind them, not the ink
                    if (m.Kind == MarkKind.Text) break; var (at, w, tall) = Shape.Box(m, page.Rotate); var middle = at + shape.Down * (tall / 2);
                    e["/CL"] = Numbers([m.Points[0], (m.Points[0] - middle) * shape.Right > w / 2 ? middle + shape.Right * w : middle]); e.SetName("/LE", "/ClosedArrow"); e.SetName("/IT", "/FreeTextCallout"); break;
            }
            PdfMarks.Sign(d, m); return d;
        }
        /// <summary>A palette symbol as a stamp with vector artwork.</summary>
        public PdfDictionary Symbol(VectorItem item, Point at, double scale, string subject)
        {
            double w = item.Width * scale / 2, h = item.Height * scale / 2, edge = item.Paths.Select(p => p.Width).DefaultIfEmpty(0).Max() * scale / 2 + 0.5; Vector x = Seen(w, 0), y = Seen(0, h);
            var d = Add("/Stamp", Bounds([at + x + y, at + x - y, at - x + y, at - x - y], edge), "q " + Upright(at) + $"{N(scale)} 0 0 {N(scale)} 0 0 cm " + item.Content(false) + "Q", new Rgb(0, 0, 0), "", subject); d.Elements.SetName("/Name", "/RevoBIMSymbol"); return d;
        }

        static Rect Bounds(IEnumerable<Point> points, double edge) { var r = Rect.Empty; foreach (var p in points) r.Union(p); r.Inflate(edge, edge); return r; }
        static string Words(string s) => "(" + new string(s.Select(c => Lettering.Code(c) is >= 0 and var n ? (char)n : '?').ToArray()).Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")";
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
