using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace RevoBIM.Redline.Core
{
    /// <summary>M and L use A, C is a curve through A and B to C, Z closes.</summary>
    public readonly record struct Step(char Op, Point A = default, Point B = default, Point C = default);
    public sealed record Figure(List<Step> Steps, Rgb? Line, Rgb? Inside);

    /// <summary>
    /// The lines, fills and words a markup is made of, in page coordinates. The window and the PDF writer both draw from this and nothing else, so a saved markup looks like the one that was drawn.
    /// </summary>
    public sealed record Shape(List<Figure> Figures, List<(Point At, string Text)> Lines, Vector Right, Vector Down, Rect Bounds)
    {
        const double Round = 0.5522847498;

        /// <summary>From a direction as seen (x right, y up) to the page's own.</summary>
        public static Vector Seen(int rotate, double x, double y) => (((rotate % 360) + 360) % 360) switch { 90 => new Vector(-y, x), 180 => new Vector(-x, -y), 270 => new Vector(y, -x), _ => new Vector(x, y) };

        /// <param name="rotate">The page's own rotation, so that words read the right way up.</param>
        public static Shape Of(Markup m, int rotate)
        {
            var figures = new List<Figure>(); var lines = new List<(Point, string)>(); var p = m.Points; Vector right = Seen(rotate, 1, 0), down = Seen(rotate, 0, -1); var r = m.Boxed ? new Rect(p[^2], p[^1]) : default;
            switch (m.Kind)
            {
                case MarkKind.Arrow: Arrow(figures, p[0], p[1], m.Width, m.Colour); break;
                case MarkKind.Line: case MarkKind.Polyline: case MarkKind.Pen: figures.Add(new(Path(p, false), m.Colour, null)); break;
                case MarkKind.Polygon: figures.Add(new(Path(p, true), m.Colour, m.Fill)); break;
                case MarkKind.Cloud: figures.Add(new(Cloud(p, Math.Max(1, m.Size)), m.Colour, m.Fill)); break;
                case MarkKind.Rectangle: figures.Add(new(Path([r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft], true), m.Colour, m.Fill)); break;
                case MarkKind.Highlight: figures.Add(new(Path([r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft], true), null, m.Colour)); break;
                case MarkKind.Ellipse:
                    Point c = new(r.X + r.Width / 2, r.Y + r.Height / 2); Vector x = new(r.Width / 2, 0), y = new(0, r.Height / 2), kx = x * Round, ky = y * Round;
                    figures.Add(new([new('M', c + x), new('C', c + x + ky, c + y + kx, c + y), new('C', c + y - kx, c - x + ky, c - x), new('C', c - x - ky, c - y - kx, c - y), new('C', c - y + kx, c + x - ky, c + x), new('Z')], m.Colour, m.Fill)); break;
                default:
                    var (at, w, h) = Box(m, rotate); Point[] box = [at, at + right * w, at + right * w + down * h, at + down * h];
                    if (m.Kind == MarkKind.Callout) { var middle = at + down * (h / 2); Arrow(figures, (p[0] - middle) * right > w / 2 ? middle + right * w : middle, p[0], m.Width, m.Colour); }
                    if (m.Fill != null || m.Kind == MarkKind.Callout) figures.Add(new(Path(box, true), m.Kind == MarkKind.Callout ? m.Colour : null, m.Fill));
                    var n = 0; foreach (var line in Lettering.Wrap(m.Words, m.Size, w - m.Size * 0.8)) lines.Add((at + right * (m.Size * 0.4) + down * (m.Size * (1.2 + 1.2 * n++)), line)); break;
            }
            var bounds = m.Boxed && m.Kind != MarkKind.Callout ? r : Rect.Empty; foreach (var s in figures.SelectMany(f => f.Steps)) if (s.Op != 'Z') { bounds.Union(s.A); if (s.Op == 'C') { bounds.Union(s.B); bounds.Union(s.C); } }
            if (bounds.IsEmpty) bounds = new Rect(p[0], p[^1]); bounds.Inflate(m.Width / 2 + 1, m.Width / 2 + 1); return new Shape(figures, lines, right, down, bounds);
        }

        static List<Step> Path(IReadOnlyList<Point> p, bool close) { var s = new List<Step>(p.Count + 1); for (var i = 0; i < p.Count; i++) s.Add(new(i == 0 ? 'M' : 'L', p[i])); if (close) s.Add(new('Z')); return s; }

        static void Arrow(List<Figure> to, Point from, Point tip, double width, Rgb colour)
        {
            var u = from - tip; var far = u.Length; if (far < 1e-6) return; u.Normalize(); var side = new Vector(-u.Y, u.X); var head = Math.Min(Math.Max(width, 0.5) * 5, far); var foot = tip + u * head;
            to.Add(new([new('M', from), new('L', foot)], colour, null)); to.Add(new([new('M', tip), new('L', foot + side * (head * 0.36)), new('L', foot - side * (head * 0.36)), new('Z')], null, colour));
        }

        static List<Step> Cloud(IReadOnlyList<Point> corners, double bump)
        {
            var area = 0.0; for (var i = 0; i < corners.Count; i++) { Point a = corners[i], b = corners[(i + 1) % corners.Count]; area += a.X * b.Y - b.X * a.Y; }
            var ring = area > 0 ? corners.ToList() : Enumerable.Reverse(corners).ToList(); var s = new List<Step>(); // anticlockwise, so every bump faces out
            for (var i = 0; i < ring.Count; i++)
            {
                Point a = ring[i], b = ring[(i + 1) % ring.Count]; var along = b - a; if (along.Length < 1e-6) continue; var count = (int)Math.Clamp(Math.Round(along.Length / (bump * 2)), 1, 2000); var half = along / count / 2; var outward = new Vector(half.Y, -half.X);
                for (var n = 0; n < count; n++) { Point p = a + half * (2 * n), top = p + half + outward, q = p + half * 2; if (s.Count == 0) s.Add(new('M', p)); s.Add(new('C', p + outward * Round, top - half * Round, top)); s.Add(new('C', top + half * Round, q + outward * Round, q)); }
            }
            if (s.Count > 0) s.Add(new('Z')); return s;
        }

        /// <summary>A box of words: its top left as seen, and its width and height as seen.</summary>
        public static (Point At, double Width, double Height) Box(Markup m, int rotate)
        {
            Vector right = Seen(rotate, 1, 0), down = Seen(rotate, 0, -1), a = (Vector)m.Points[^2], b = (Vector)m.Points[^1]; double l = Math.Min(a * right, b * right), t = Math.Min(a * down, b * down); return ((Point)(right * l + down * t), Math.Abs((b - a) * right), Math.Abs((b - a) * down));
        }

        /// <summary>The same box, as tall as its words need.</summary>
        public static Markup Fitted(Markup m, int rotate)
        {
            if (!m.Wordy) return m; var (at, w, _) = Box(m, rotate); w = Math.Max(w, m.Size * 2); var h = m.Size * (1.2 * Lettering.Wrap(m.Words, m.Size, w - m.Size * 0.8).Count + 0.6); var far = at + Seen(rotate, 1, 0) * w + Seen(rotate, 0, -1) * h; return m with { Points = [.. m.Points.SkipLast(2), at, far] };
        }

        // ---- finding ----

        static IEnumerable<List<Point>> Flat(Figure f)
        {
            var line = new List<Point>();
            foreach (var s in f.Steps)
                if (s.Op == 'M') { if (line.Count > 0) yield return line; line = [s.A]; }
                else if (s.Op == 'L') line.Add(s.A);
                else if (s.Op == 'Z') { if (line.Count > 0) line.Add(line[0]); }
                else { var from = line[^1]; for (var i = 1; i <= 8; i++) { double t = i / 8.0, u = 1 - t; line.Add((Point)((Vector)from * (u * u * u) + (Vector)s.A * (3 * u * u * t) + (Vector)s.B * (3 * u * t * t) + (Vector)s.C * (t * t * t))); } }
            if (line.Count > 0) yield return line;
        }

        internal Point[] Outline() => Figures.SelectMany(Flat).SelectMany(l => l).ToArray();

        /// <summary>True when any line, or a box of words, is partly inside r.</summary>
        internal bool Touches(Rect r)
        {
            if (Figures.Count == 0) return r.IntersectsWith(Bounds);
            foreach (var line in Figures.SelectMany(Flat)) for (var i = 0; i + 1 < line.Count; i++)
            {
                double low = 0, high = 1; var d = line[i + 1] - line[i]; var hit = true; foreach (var (from, by, least, most) in new[] { (line[i].X, d.X, r.Left, r.Right), (line[i].Y, d.Y, r.Top, r.Bottom) })
                { if (Math.Abs(by) < 1e-12) { hit &= from >= least && from <= most; continue; } double a = (least - from) / by, b = (most - from) / by; low = Math.Max(low, Math.Min(a, b)); high = Math.Min(high, Math.Max(a, b)); }
                if (hit && low <= high) return true;
            }
            return false;
        }

        /// <summary>True when p is on a line, or inside anything filled or holding words.</summary>
        public bool Hit(Point p, double near)
        {
            var wide = Bounds; wide.Inflate(near, near); if (!wide.Contains(p)) return false; if (Lines.Count > 0 && Figures.Count == 0) return true;
            foreach (var f in Figures)
                foreach (var line in Flat(f))
                {
                    var inside = false;
                    for (var i = 0; i + 1 < line.Count; i++)
                    {
                        Point a = line[i], b = line[i + 1]; if (MarkEdit.Off(p, a, b) <= near) return true;
                        if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
                    }
                    if (inside && f.Inside != null) return true;
                }
            return false;
        }
    }

    /// <summary>Moving and stretching. Each gives a new markup.</summary>
    public static class MarkEdit
    {
        static Point[] Corners(Rect r) => [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];
        static Rect Around(Point[] p) { var r = Rect.Empty; foreach (var q in p) r.Union(q); return r; }

        /// <summary>How far p is from the line a to b.</summary>
        public static double Off(Point p, Point a, Point b) { var ab = b - a; var t = ab.LengthSquared < 1e-12 ? 0 : Math.Clamp((p - a) * ab / ab.LengthSquared, 0, 1); return (p - (a + ab * t)).Length; }

        public static Markup Move(Markup m, Vector by) => m with { Points = m.Points.Select(p => p + by).ToArray() };

        public static Point[] Handles(Markup m) => m.Kind switch { MarkKind.Callout => [m.Points[0], .. Corners(new Rect(m.Points[1], m.Points[2]))], MarkKind.Pen => Corners(Around(m.Points)), _ when m.Boxed => Corners(new Rect(m.Points[0], m.Points[1])), _ => m.Points };

        public static Markup Drag(Markup m, int handle, Point to)
        {
            if (m.Kind == MarkKind.Callout) return handle == 0 ? m with { Points = [to, m.Points[1], m.Points[2]] } : m with { Points = [m.Points[0], Handles(m)[1 + (handle + 1) % 4], to] };
            if (m.Boxed) return m with { Points = [Handles(m)[(handle + 2) % 4], to] };
            if (m.Kind == MarkKind.Cloud && IsBox(m.Points)) // stays a box
            {
                var p = m.Points.ToArray(); int next = (handle + 1) % 4, far = (handle + 2) % 4, last = (handle + 3) % 4; var across = Math.Abs(p[handle].Y - p[next].Y) < 0.01; p[handle] = to;
                p[next] = across ? new Point(p[far].X, to.Y) : new Point(to.X, p[far].Y); p[last] = across ? new Point(to.X, p[far].Y) : new Point(p[far].X, to.Y); return m with { Points = p };
            }
            if (m.Kind != MarkKind.Pen) { var p = m.Points.ToArray(); p[handle] = to; return m with { Points = p }; }
            Point from = Handles(m)[handle], still = Handles(m)[(handle + 2) % 4]; double kx = Math.Abs(from.X - still.X) < 1e-6 ? 1 : (to.X - still.X) / (from.X - still.X), ky = Math.Abs(from.Y - still.Y) < 1e-6 ? 1 : (to.Y - still.Y) / (from.Y - still.Y);
            return m with { Points = m.Points.Select(p => new Point(still.X + (p.X - still.X) * kx, still.Y + (p.Y - still.Y) * ky)).ToArray() };
        }

        static bool IsBox(Point[] p) { if (p.Length != 4) return false; var r = Around(p); return r.Width > 0.01 && r.Height > 0.01 && p.All(q => (Math.Abs(q.X - r.Left) < 0.01 || Math.Abs(q.X - r.Right) < 0.01) && (Math.Abs(q.Y - r.Top) < 0.01 || Math.Abs(q.Y - r.Bottom) < 0.01)) && Math.Abs((p[2] - p[0]).X) > 0.01 && Math.Abs((p[2] - p[0]).Y) > 0.01; }

        /// <summary>With Shift: lines at 45 degree steps, boxes square.</summary>
        public static Point Straight(Point from, Point to, bool box)
        {
            var v = to - from; if (box) { var s = Math.Max(Math.Abs(v.X), Math.Abs(v.Y)); return from + new Vector(v.X < 0 ? -s : s, v.Y < 0 ? -s : s); }
            var a = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * Math.PI / 4; return from + new Vector(Math.Cos(a), Math.Sin(a)) * v.Length;
        }

        /// <summary>A pen line without the points that make no difference.</summary>
        public static Point[] Thin(IReadOnlyList<Point> p, double off)
        {
            if (p.Count < 3) return p.ToArray(); var keep = new bool[p.Count]; keep[0] = keep[^1] = true; var todo = new Stack<(int, int)>(); todo.Push((0, p.Count - 1));
            while (todo.TryPop(out var part))
            {
                var (a, b) = part; double worst = off; var at = -1; for (var i = a + 1; i < b; i++) { var far = Off(p[i], p[a], p[b]); if (far > worst) { worst = far; at = i; } }
                if (at > 0) { keep[at] = true; todo.Push((a, at)); todo.Push((at, b)); }
            }
            return p.Where((_, i) => keep[i]).ToArray();
        }
    }

    /// <summary>Widths of Helvetica, which every PDF reader has and Arial matches, so words break in the same places everywhere.</summary>
    public static class Lettering
    {
        static readonly int[] Widths = [278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556, 1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556, 333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584];
        public static double Width(string s, double size) => s.Sum(c => c is >= ' ' and <= '~' ? Widths[c - ' '] : 556) * size / 1000;

        public static List<string> Wrap(string words, double size, double width)
        {
            var lines = new List<string>();
            foreach (var part in words.Replace("\r", "").Replace('\t', ' ').Split('\n'))
            {
                var line = "";
                foreach (var word in part.Split(' '))
                {
                    var next = line == "" ? word : line + " " + word; if (line == "" || Width(next, size) <= width) line = next; else { lines.Add(line); line = word; }
                    while (line.Length > 1 && Width(line, size) > width) { var n = line.Length - 1; while (n > 1 && Width(line.Substring(0, n), size) > width) n--; lines.Add(line.Substring(0, n)); line = line.Substring(n); } // a word longer than the box
                }
                lines.Add(line);
            }
            return lines;
        }

        /// <summary>Windows Western 128 to 159. A space is a place with no letter.</summary>
        const string Upper = "\u20ac \u201a\u0192\u201e\u2026\u2020\u2021\u02c6\u2030\u0160\u2039\u0152 \u017d  \u2018\u2019\u201c\u201d\u2022\u2013\u2014\u02dc\u2122\u0161\u203a\u0153 \u017e\u0178";
        /// <summary>The letter's place in Windows Western, or -1 when a standard PDF font hasn't got it.</summary>
        public static int Code(char c) => c < 128 || c is >= '\u00a0' and <= '\u00ff' ? c : Upper.IndexOf(c) is >= 0 and var i ? 128 + i : -1;
        public static string Missing(string words) => new(words.Where(c => c >= ' ' && Code(c) < 0).Distinct().ToArray());
    }
}
