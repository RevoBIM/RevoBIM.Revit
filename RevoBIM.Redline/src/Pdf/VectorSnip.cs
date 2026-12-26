using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>'m' and 'l' have one point, 'c' has three, 'h' has none.</summary>
    public readonly record struct Seg(char Kind, Point A = default, Point B = default, Point C = default)
    {
        public IEnumerable<Point> Points => Kind == 'h' ? [] : Kind == 'c' ? [A, B, C] : [A];
        public Seg Moved(Matrix m) => new(Kind, m.Transform(A), m.Transform(B), m.Transform(C));
    }

    public sealed record VectorPath(List<Seg> Segs, Rgb? Fill, bool EvenOdd, Rgb? Stroke, double Width, int Cap, int Join, double[] Dash, List<List<Seg>> Clips)
    {
        public bool IsWhiteFill => Stroke == null && Fill is { R: > 0.98, G: > 0.98, B: > 0.98 };
        public IEnumerable<Point> Points => Segs.SelectMany(s => s.Points);
    }

    /// <summary>Real linework lifted from a drawing, in points from the item's middle, y up. It holds nothing from outside the box it was snipped with.</summary>
    public sealed record VectorItem(List<VectorPath> Paths, double Width, double Height, List<string> Notes)
    {
        public string Content(bool masks = true)
        {
            var s = new StringBuilder(); static string P(Point p) => PdfItems.N(p.X) + " " + PdfItems.N(p.Y) + " ";
            foreach (var p in Paths)
            {
                if (!masks && p.IsWhiteFill) continue;
                s.Append("q "); foreach (var c in p.Clips) { Shape(c); s.Append("W n "); }
                if (p.Fill is { } f) s.Append(PdfItems.Rgb(f, false)).Append(' ');
                if (p.Stroke is { } k) s.Append(PdfItems.Rgb(k, true)).Append($" {PdfItems.N(p.Width)} w {p.Cap} J {p.Join} j [{string.Join(' ', p.Dash.Select(PdfItems.N))}] 0 d ");
                Shape(p.Segs);
                s.Append((p.Fill != null, p.Stroke != null) switch { (true, true) => p.EvenOdd ? "B*" : "B", (true, false) => p.EvenOdd ? "f*" : "f", _ => "S" }).Append(" Q\n");
            }
            return s.ToString();
            void Shape(List<Seg> segs) { foreach (var g in segs) s.Append(g.Kind == 'h' ? "h " : g.Kind == 'c' ? P(g.A) + P(g.B) + P(g.C) + "c " : P(g.A) + g.Kind + " "); }
        }
    }

    public static class VectorSnip
    {
        /// <param name="box">In page coordinates. Anything that crosses its edge is left out.</param>
        public static VectorItem Lift(PdfFile file, int index, Rect box) => file.OnPage(index, page =>
        {
            var found = new List<VectorPath>(); var notes = new List<string>(); var skipped = 0; var text = Native.FPDFText_LoadPage(page); var letters = Letters(text);
            try
            {
                for (var i = 0; i < Native.FPDFPage_CountObjects(page); i++) Take(Native.FPDFPage_GetObject(page, i), Matrix.Identity, 0);

                void Take(IntPtr o, Matrix parent, int depth)
                {
                    if (o == IntPtr.Zero || depth > 12) return;
                    var m = Native.FPDFPageObj_GetMatrix(o, out var f) != 0 ? Matrix.Multiply(f.ToMatrix(), parent) : parent;
                    switch (Native.FPDFPageObj_GetType(o))
                    {
                        case 1: foreach (var n in letters.GetValueOrDefault(o, [])) Letter(o, n, parent); break;
                        case 2: Shape(o, m, parent); break;
                        case 3: if (Native.FPDFPageObj_GetBounds(o, out var l, out var b, out var r, out var t) != 0 && Rect.Transform(new Rect(new Point(l, b), new Point(r, t)), parent).IntersectsWith(box)) notes.Add("a picture was left out"); break;
                        case 4: notes.Add("the page has shading, which was left out"); break;
                        case 5: for (uint n = 0; n < Native.FPDFFormObj_CountObjects(o); n++) Take(Native.FPDFFormObj_GetObject(o, n), m, depth + 1); break;
                    }
                }

                void Shape(IntPtr o, Matrix m, Matrix parent)
                {
                    if (Native.FPDFPath_GetDrawMode(o, out var fill, out var stroke) == 0 || (fill == 0 && stroke == 0)) return;
                    var segs = Segments(Native.FPDFPath_CountSegments(o), n => Native.FPDFPath_GetPathSegment(o, n), m); var keep = new List<Seg>(); var around = false; var clips = Clips(o, parent); var whole = Bounds(segs.SelectMany(s => s.Points));
                    // A clip that cuts nothing off is dropped. A plain box that fills a clip is that clip's shape: print drivers draw arrowheads so.
                    clips.RemoveAll(c => IsBox(c) && Bounds(c.SelectMany(s => s.Points)) is var r && Grown(r).Contains(whole));
                    if (clips.Count > 0 && stroke == 0 && IsBox(segs) && clips.FindIndex(c => Grown(whole).Contains(Bounds(c.SelectMany(s => s.Points)))) is >= 0 and var at) { segs = clips[at]; clips.RemoveAt(at); }
                    if (clips.Any(c => !box.Contains(Bounds(c.SelectMany(s => s.Points))))) { if (whole.IntersectsWith(box) && clips.All(c => Bounds(c.SelectMany(s => s.Points)).IntersectsWith(box))) skipped++; return; }
                    foreach (var run in Runs(segs))
                    {
                        var bounds = Bounds(run.SelectMany(s => s.Points)); if (!bounds.IntersectsWith(box)) continue;
                        if (box.Contains(bounds)) keep.AddRange(run); else { skipped++; around |= fill != 0 && bounds.Contains(box); }
                    }
                    if (keep.Count == 0 || around) return;
                    float width = 0; Native.FPDFPageObj_GetStrokeWidth(o, out width); var scale = Math.Sqrt(Math.Abs(m.Determinant)); var dash = new float[Math.Max(0, Native.FPDFPageObj_GetDashCount(o))];
                    if (dash.Length > 0) Native.FPDFPageObj_GetDashArray(o, dash, (UIntPtr)(uint)dash.Length);
                    found.Add(new VectorPath(keep, fill != 0 ? Colour(o, false) : null, fill == 1, stroke != 0 ? Colour(o, true) : null, width * scale, Math.Max(0, Native.FPDFPageObj_GetLineCap(o)), Math.Max(0, Native.FPDFPageObj_GetLineJoin(o)), dash.Select(d => d * scale).ToArray(), clips));
                }

                void Letter(IntPtr o, int n, Matrix parent)
                {
                    if (Native.FPDFTextObj_GetTextRenderMode(o) == 3 || Native.FPDFText_GetCharOrigin(text, n, out var x, out var y) == 0) return;
                    if (!box.Contains(new Point(x, y)) || Native.FPDFTextObj_GetFontSize(o, out var size) == 0 || Native.FPDFText_GetMatrix(text, n, out var tm) == 0) return;
                    var letter = Native.FPDFText_GetUnicode(text, n); if (letter <= 32) return;
                    var glyph = Native.FPDFFont_GetGlyphPath(Native.FPDFTextObj_GetFont(o), letter, size); if (glyph == IntPtr.Zero) { notes.Add("the letter '" + (char)letter + "' has no outline"); return; }
                    // Outlines come one unit high, whatever size is asked for.
                    var place = new Matrix(tm.A * size, tm.B * size, tm.C * size, tm.D * size, x, y); var segs = Segments(Native.FPDFGlyphPath_CountGlyphSegments(glyph), k => Native.FPDFGlyphPath_GetGlyphPathSegment(glyph, k), place);
                    if (segs.Count == 0) return;
                    if (!box.Contains(Bounds(segs.SelectMany(s => s.Points)))) { skipped++; return; }
                    found.Add(new VectorPath(segs, Colour(o, false), false, null, 0, 0, 0, [], []));
                }
            }
            finally { if (text != IntPtr.Zero) Native.FPDFText_ClosePage(text); }
            if (skipped > 0) notes.Add(skipped + " pieces crossed the edge and were left out");
            var all = Bounds(found.Where(p => !p.IsWhiteFill).SelectMany(p => p.Points)); if (all.IsEmpty) return new VectorItem([], 0, 0, notes);
            var middle = Matrix.Identity; middle.Translate(-(all.X + all.Width / 2), -(all.Y + all.Height / 2));
            return new VectorItem(found.Select(p => p with { Segs = p.Segs.Select(s => s.Moved(middle)).ToList(), Clips = p.Clips.Select(c => c.Select(s => s.Moved(middle)).ToList()).ToList() }).ToList(), all.Width, all.Height, notes.Distinct().ToList());
        });

        static Rect Grown(Rect r) { r.Inflate(0.05, 0.05); return r; }

        static List<List<Seg>> Clips(IntPtr o, Matrix parent)
        {
            var clip = Native.FPDFPageObj_GetClipPath(o); var list = new List<List<Seg>>(); if (clip == IntPtr.Zero) return list;
            for (var i = 0; i < Native.FPDFClipPath_CountPaths(clip); i++) { var path = i; var segs = Segments(Native.FPDFClipPath_CountPathSegments(clip, i), n => Native.FPDFClipPath_GetPathSegment(clip, path, n), parent); if (segs.Count > 0) list.Add(segs); }
            return list;
        }

        /// <summary>One loop whose every side runs along x or y and which fills its own bounds.</summary>
        static bool IsBox(List<Seg> segs)
        {
            if (segs.Any(s => s.Kind == 'c') || segs.Count(s => s.Kind == 'm') != 1) return false;
            var p = segs.SelectMany(s => s.Points).ToList(); if (p.Count is < 4 or > 5) return false; var b = Bounds(p);
            return p.All(q => (Math.Abs(q.X - b.Left) < 0.01 || Math.Abs(q.X - b.Right) < 0.01) && (Math.Abs(q.Y - b.Top) < 0.01 || Math.Abs(q.Y - b.Bottom) < 0.01)) && p.Select(q => (Math.Round(q.X, 1), Math.Round(q.Y, 1))).Distinct().Count() == 4;
        }

        static Dictionary<IntPtr, List<int>> Letters(IntPtr text)
        {
            var by = new Dictionary<IntPtr, List<int>>(); if (text == IntPtr.Zero) return by;
            for (var i = 0; i < Native.FPDFText_CountChars(text); i++) { var o = Native.FPDFText_GetTextObject(text, i); if (o == IntPtr.Zero) continue; if (!by.TryGetValue(o, out var list)) by[o] = list = []; list.Add(i); }
            return by;
        }

        static List<Seg> Segments(int count, Func<int, IntPtr> get, Matrix m)
        {
            var list = new List<Seg>(); var curve = new List<Point>();
            for (var i = 0; i < count; i++)
            {
                var s = get(i); if (s == IntPtr.Zero || Native.FPDFPathSegment_GetPoint(s, out var x, out var y) == 0) continue;
                var p = m.Transform(new Point(x, y));
                switch (Native.FPDFPathSegment_GetType(s))
                {
                    case 2: list.Add(new Seg('m', p)); curve.Clear(); break;
                    case 0: list.Add(new Seg('l', p)); break;
                    case 1: curve.Add(p); if (curve.Count == 3) { list.Add(new Seg('c', curve[0], curve[1], curve[2])); curve.Clear(); } break;
                }
                if (Native.FPDFPathSegment_GetClose(s) != 0) list.Add(new Seg('h'));
            }
            return list;
        }

        static IEnumerable<List<Seg>> Runs(List<Seg> segs)
        {
            var run = new List<Seg>();
            foreach (var s in segs) { if (s.Kind == 'm' && run.Count > 0) { yield return run; run = []; } run.Add(s); }
            if (run.Count > 0) yield return run;
        }

        static Rect Bounds(IEnumerable<Point> points) { var r = Rect.Empty; foreach (var p in points) r.Union(p); return r; }

        static Rgb Colour(IntPtr o, bool stroke)
        {
            uint r, g, b, a; if (stroke) Native.FPDFPageObj_GetStrokeColor(o, out r, out g, out b, out a); else Native.FPDFPageObj_GetFillColor(o, out r, out g, out b, out a);
            return Rgb.From((int)r, (int)g, (int)b);
        }
    }
}
