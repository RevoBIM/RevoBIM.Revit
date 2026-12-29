using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;

namespace RevoBIM.Redline.Core
{
    public enum Modify { Move, Copy, Rotate, Scale, Mirror, Offset, Trim, Extend }

    /// <summary>The drafting commands. Everything is in page coordinates, and each gives new markups or null when it can't be done.</summary>
    public static class MarkModify
    {
        public const double Mm = 72 / 25.4;
        static double Cross(Vector a, Vector b) => a.X * b.Y - a.Y * b.X;
        static Rect Around(IEnumerable<Point> p) { var r = Rect.Empty; foreach (var q in p) r.Union(q); return r; }
        static Point[] Corners(Rect r) => [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];
        static Point[] Round(Rect r) => Enumerable.Range(0, 72).Select(i => { var a = i * Math.PI / 36; return new Point(r.X + r.Width / 2 * (1 + Math.Cos(a)), r.Y + r.Height / 2 * (1 + Math.Sin(a))); }).ToArray();

        // ---- turning, scaling and mirroring ----

        /// <summary>Words stay upright and only change place. A box that is no longer square to the page becomes a polygon.</summary>
        static Markup Through(Markup m, Func<Point, Point> to, double size = 1)
        {
            if (!m.Boxed) return m with { Points = m.Points.Select(to).ToArray() };
            var box = new Rect(m.Points[^2], m.Points[^1]); var middle = to(new Point(box.X + box.Width / 2, box.Y + box.Height / 2)); var half = new Vector(box.Width, box.Height) * (size / 2); Point[] moved = [middle - half, middle + half];
            if (m.Wordy) return m with { Size = Math.Clamp(m.Size * size, 1, 1000), Points = m.Kind == MarkKind.Callout ? [to(m.Points[0]), .. moved] : moved };
            var q = Corners(box).Select(to).ToArray(); var r = Around(q); if (q.All(p => Math.Min(p.X - r.Left, r.Right - p.X) < 0.01 && Math.Min(p.Y - r.Top, r.Bottom - p.Y) < 0.01)) return m with { Points = [r.TopLeft, r.BottomRight] };
            return m.Kind switch { MarkKind.Highlight => m with { Points = moved }, MarkKind.Ellipse => m with { Kind = MarkKind.Polygon, Points = Round(box).Select(to).ToArray() }, _ => m with { Kind = MarkKind.Polygon, Points = q } };
        }

        /// <param name="angle">Radians, anticlockwise.</param>
        public static Markup Rotate(Markup m, Point about, double angle) { double c = Math.Cos(angle), s = Math.Sin(angle); return Through(m, p => { var v = p - about; return about + new Vector(v.X * c - v.Y * s, v.X * s + v.Y * c); }); }
        public static Markup Scale(Markup m, Point about, double factor) => Through(m, p => about + (p - about) * factor, factor);
        public static Markup Mirror(Markup m, Point a, Point b) { var u = b - a; u.Normalize(); return Through(m, p => { var v = p - a; return a + u * (2 * (v * u)) - v; }); }

        // ---- trimming, extending, offsetting and joining ----

        /// <summary>A markup as straight pieces, or null for kinds that can't be cut.</summary>
        static (Point[] Points, bool Closed)? Path(Markup m) => m.Kind switch
        {
            MarkKind.Line or MarkKind.Arrow or MarkKind.Polyline or MarkKind.Pen => (m.Points, false), MarkKind.Polygon => (m.Points, true), MarkKind.Rectangle => (Corners(new Rect(m.Points[0], m.Points[1])), true), MarkKind.Ellipse => (Round(new Rect(m.Points[0], m.Points[1])), true), _ => null,
        };

        static IEnumerable<(Point A, Point B)> Edges(Markup m)
        {
            var (p, closed) = Path(m) ?? (m.Kind == MarkKind.Cloud ? Shape.Of(m, 0).Outline() : Corners(new Rect(m.Points[^2], m.Points[^1])), true); for (var i = 0; i + 1 < p.Length; i++) yield return (p[i], p[i + 1]); if (closed && p.Length > 2) yield return (p[^1], p[0]);
        }

        /// <summary>Where a + d*t meets the piece from c to e: t, or null.</summary>
        static double? Meet(Point a, Vector d, Point c, Point e) { var f = e - c; var k = Cross(d, f); if (Math.Abs(k) < 1e-12) return null; var v = c - a; var u = Cross(v, d) / k; return u < -1e-9 || u > 1 + 1e-9 ? null : Cross(v, f) / k; }

        static double Nearest(Point[] p, Point to, out double off)
        {
            var best = 0.0; off = double.MaxValue; for (var i = 0; i + 1 < p.Length; i++) { var d = p[i + 1] - p[i]; var t = d.LengthSquared < 1e-12 ? 0 : Math.Clamp((to - p[i]) * d / d.LengthSquared, 0, 1); var far = (to - (p[i] + d * t)).Length; if (far < off) { off = far; best = i + t; } } return best;
        }

        static List<Point> Piece(Point[] p, double from, double to)
        {
            Point At(double t) { var i = Math.Min((int)t, p.Length - 2); return p[i] + (p[i + 1] - p[i]) * (t - i); }
            var list = new List<Point> { At(from) }; for (var i = (int)Math.Floor(from) + 1; i < to; i++) list.Add(p[i]); list.Add(At(to)); return list.Where((q, i) => i == 0 || (q - list[i - 1]).Length > 1e-6).ToList();
        }

        /// <summary>Takes out the part that was picked, between the nearest markups crossing it. Null when nothing crosses it there.</summary>
        public static List<Markup>? Trim(Markup m, IEnumerable<Markup> others, Point pick)
        {
            if (Path(m) is not { } path) return null; var p = path.Closed ? [.. path.Points, path.Points[0]] : path.Points; double end = p.Length - 1, at = Nearest(p, pick, out _); var hits = new List<double>();
            foreach (var (c, e) in others.SelectMany(Edges)) for (var i = 0; i + 1 < p.Length; i++) if (Meet(p[i], p[i + 1] - p[i], c, e) is >= -1e-9 and <= 1 + 1e-9 and var t) hits.Add(i + Math.Clamp(t, 0, 1));
            if (!path.Closed) hits.RemoveAll(h => h < 1e-6 || h > end - 1e-6); hits = hits.Order().ToList(); var parts = new List<(List<Point> Points, bool Last)>();
            if (path.Closed)
            {
                if (hits.Count < 2 || hits[^1] - hits[0] < 1e-6) return null; double low = hits.LastOrDefault(h => h <= at, hits[^1]), high = hits.FirstOrDefault(h => h > at, hits[0]);
                parts.Add((high < low ? Piece(p, high, low) : [.. Piece(p, high, end), .. Piece(p, 0, low).Skip(1)], false));
            }
            else
            {
                double low = hits.LastOrDefault(h => h <= at, -1), high = hits.FirstOrDefault(h => h > at, -1); if (low < 0 && high < 0) return null;
                if (low >= 0) parts.Add((Piece(p, 0, low), false)); if (high >= 0) parts.Add((Piece(p, high, end), true));
            }
            var made = new List<Markup>(); foreach (var (points, last) in parts.Where(x => x.Points.Count > 1)) made.Add(m with { Id = made.Count == 0 ? m.Id : Guid.NewGuid().ToString(), Fill = null, Points = points.ToArray(), Kind = m.Kind == MarkKind.Pen ? MarkKind.Pen : m.Kind == MarkKind.Arrow && last ? MarkKind.Arrow : points.Count == 2 ? MarkKind.Line : MarkKind.Polyline });
            return made;
        }

        /// <summary>Lengthens the end nearest the pick to the first markup in its way.</summary>
        public static Markup? Extend(Markup m, IEnumerable<Markup> others, Point pick)
        {
            if (m.Kind is not (MarkKind.Line or MarkKind.Arrow or MarkKind.Polyline)) return null; var first = (pick - m.Points[0]).Length < (pick - m.Points[^1]).Length; Point end = first ? m.Points[0] : m.Points[^1], from = first ? m.Points[1] : m.Points[^2]; var d = end - from; if (d.Length < 1e-6) return null; d.Normalize();
            var far = others.SelectMany(Edges).Select(x => Meet(end, d, x.A, x.B)).Where(t => t > 1e-6).Min(); if (far is not { } go) return null; var p = m.Points.ToArray(); p[first ? 0 : ^1] = end + d * go; return m with { Points = p };
        }

        /// <param name="to">The side it goes on, and how far too when distance is null.</param>
        public static Markup? Offset(Markup m, Point to, double? distance)
        {
            if (m.Kind == MarkKind.Pen || m.Wordy || m.Kind == MarkKind.Highlight) return null; var closed = m.Kind is MarkKind.Cloud || Path(m)!.Value.Closed; var p = m.Kind == MarkKind.Cloud ? m.Points : Path(m)!.Value.Points; Point[] ring = closed ? [.. p, p[0]] : p; var at = Nearest(ring, to, out var off); var by = distance ?? off; if (by < 0.01) return null; var next = m with { Id = Guid.NewGuid().ToString(), Made = DateTime.UtcNow };
            if (m.Kind is MarkKind.Rectangle or MarkKind.Ellipse)
            {
                var r = new Rect(m.Points[0], m.Points[1]); var inside = m.Kind == MarkKind.Rectangle ? r.Contains(to) : Math.Pow((to.X - r.X - r.Width / 2) / (r.Width / 2), 2) + Math.Pow((to.Y - r.Y - r.Height / 2) / (r.Height / 2), 2) < 1; if (inside) by = -by; if (r.Width + 2 * by < 0.1 || r.Height + 2 * by < 0.1) return null; r.Inflate(by, by); return next with { Points = [r.TopLeft, r.BottomRight] };
            }
            var seg = Math.Min((int)at, ring.Length - 2); var side = Cross(ring[seg + 1] - ring[seg], to - ring[seg]) >= 0 ? by : -by; var lines = new List<(Point A, Vector D)>();
            for (var i = 0; i + 1 < ring.Length; i++) { var d = ring[i + 1] - ring[i]; if (d.Length < 1e-6) continue; d.Normalize(); lines.Add((ring[i] + new Vector(-d.Y, d.X) * side, d)); if (i + 2 == ring.Length && !closed) lines.Add((ring[i + 1] + new Vector(-d.Y, d.X) * side, d)); }
            static Point Corner((Point A, Vector D) a, (Point A, Vector D) b) { var k = Cross(a.D, b.D); return Math.Abs(k) < 1e-6 ? b.A : a.A + a.D * (Cross(b.A - a.A, b.D) / k); }
            var q = new List<Point>(); if (closed) for (var i = 0; i < lines.Count; i++) q.Add(Corner(lines[(i + lines.Count - 1) % lines.Count], lines[i])); else { q.Add(lines[0].A); for (var i = 1; i < lines.Count - 1; i++) q.Add(Corner(lines[i - 1], lines[i])); q.Add(lines[^1].A); }
            for (var i = 0; i < (closed ? q.Count : q.Count - 1); i++) if ((q[(i + 1) % q.Count] - q[i]) * lines[i].D <= 0) return null; // so far in that a side has turned inside out
            return next with { Points = q.ToArray() };
        }

        /// <summary>Lines whose ends touch become one polyline, or a polygon when they close.</summary>
        public static Markup? Join(IReadOnlyList<Markup> marks, double near)
        {
            if (marks.Count < 2 || marks.Any(m => m.Kind is not (MarkKind.Line or MarkKind.Arrow or MarkKind.Polyline))) return null; var left = marks.Skip(1).Select(m => m.Points).ToList(); var p = marks[0].Points.ToList();
            while (left.Count > 0)
            {
                var found = false; for (var i = 0; i < left.Count && !found; i++) foreach (var q in new[] { left[i], left[i].Reverse().ToArray() })
                { if ((q[0] - p[^1]).Length <= near) p.AddRange(q.Skip(1)); else if ((q[^1] - p[0]).Length <= near) p.InsertRange(0, q.SkipLast(1)); else continue; left.RemoveAt(i); found = true; break; }
                if (!found) return null;
            }
            var closes = p.Count > 3 && (p[0] - p[^1]).Length <= near; if (closes) p.RemoveAt(p.Count - 1); return marks[0] with { Kind = closes ? MarkKind.Polygon : MarkKind.Polyline, Points = p.ToArray() };
        }

        // ---- ortho, polar and typed distances ----

        /// <summary>Turns to the nearest step (degrees) round from, keeping how far along it the point is. Left alone when further off than within.</summary>
        public static Point Steer(Point from, Point to, double step, double within, out bool held)
        {
            var v = to - from; held = false; if (v.Length < 1e-9) return to; var angle = Math.Atan2(v.Y, v.X) * 180 / Math.PI; var near = Math.Round(angle / step) * step; if (Math.Abs(angle - near) > within) return to;
            held = true; var r = near * Math.PI / 180; var u = new Vector(Math.Cos(r), Math.Sin(r)); return from + u * (v * u);
        }

        /// <summary>"50" is a distance, "50&lt;30" a distance and an angle, "30,20" across and up. Dots for decimals.</summary>
        public static (double A, double? B, char How)? Typed(string s)
        {
            var how = s.Contains('<') ? '<' : s.Contains(',') ? ',' : ' '; var parts = how == ' ' ? [s] : s.Split(how); var n = new List<double>();
            foreach (var x in parts) if (double.TryParse(x, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) && Math.Abs(v) <= 1e5) n.Add(v); else return null;
            return n.Count == (how == ' ' ? 1 : 2) ? (n[0], how == ' ' ? null : n[1], how) : null;
        }
    }

    /// <summary>A reply, or a status somebody gave.</summary>
    public sealed record Reply(string Author, string Words, DateTime? When);

    /// <summary>One line of the comments list, from any program.</summary>
    /// <param name="Id">Our own markup's, or null.</param>
    public sealed record Comment(string? Id, OtherMark? Other, int Page, string Kind, string Author, string Words, DateTime? When, string Status, IReadOnlyList<Reply> Replies);

    public sealed record CommentGroup(string Name, List<Comment> Items);

    public static class Comments
    {
        public static List<Comment> All(IEnumerable<Markup> ours, IEnumerable<OtherMark> others, IReadOnlyDictionary<string, List<Reply>> replies) =>
            ours.Select(m => new Comment(m.Id, null, m.Page, m.Kind.ToString(), m.Author, m.Wordy ? m.Words : m.Comment, m.Made.ToLocalTime(), "", replies.TryGetValue(m.Id, out var r) ? r : []))
                .Concat(others.Select(o => new Comment(null, o, o.Page, o.Kind, o.Author, o.Comment, o.When, o.Status, o.Replies))).ToList();

        /// <param name="by">person, date, page, kind or status.</param>
        /// <param name="order">Inside a group: new or old first, or page.</param>
        public static List<CommentGroup> Group(IEnumerable<Comment> all, string by, DateTime today, string order = "new")
        {
            static string Who(Comment c) => c.Author.Trim() == "" ? "No name" : c.Author.Trim();
            string Day(DateTime? d) => d is not { } x ? "No date" : x.Date == today.Date ? "Today" : x.Date == today.Date.AddDays(-1) ? "Yesterday" : x.ToString("d MMMM yyyy", CultureInfo.CurrentCulture);
            var sorted = (order == "old" ? all.OrderBy(c => c.When ?? DateTime.MaxValue) : order == "page" ? all.OrderBy(c => c.Page).ThenByDescending(c => c.When ?? DateTime.MinValue) : all.OrderByDescending(c => c.When ?? DateTime.MinValue)).ToList(); return by switch
            {
                "date" => (order == "old" ? sorted.GroupBy(c => c.When?.Date).OrderBy(g => g.Key ?? DateTime.MaxValue) : sorted.GroupBy(c => c.When?.Date).OrderByDescending(g => g.Key ?? DateTime.MinValue)).Select(g => new CommentGroup(Day(g.Key), g.ToList())).ToList(),
                "page" => sorted.GroupBy(c => c.Page).OrderBy(g => g.Key).Select(g => new CommentGroup("Page " + (g.Key + 1), g.ToList())).ToList(),
                "kind" => sorted.GroupBy(c => c.Kind).OrderBy(g => g.Key).Select(g => new CommentGroup(g.Key, g.ToList())).ToList(),
                "status" => sorted.GroupBy(c => c.Status).OrderBy(g => g.Key).Select(g => new CommentGroup(g.Key == "" ? "No status" : g.Key, g.ToList())).ToList(),
                _ => sorted.GroupBy(Who, StringComparer.CurrentCultureIgnoreCase).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).Select(g => new CommentGroup(g.Key, g.ToList())).ToList(),
            };
        }

        /// <summary>For Excel. A cell that would run as a formula is made into text.</summary>
        public static string Csv(IEnumerable<Comment> all)
        {
            static string Cell(string s) { if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s; return "\"" + s.Replace("\"", "\"\"") + "\""; } static string When(DateTime? d) => d?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "";
            return string.Join("\r\n", all.Select(c => string.Join(",", new[] { (c.Page + 1).ToString(), c.Author, When(c.When), c.Kind, c.Words, c.Status, string.Join("\n", c.Replies.Select(r => $"{r.Author} {When(r.When)}: {r.Words}")) }.Select(Cell))).Prepend("Page,Person,Date,Kind,Comment,Status,Replies")) + "\r\n";
        }

        /// <summary>A PDF date, "D:20261216143000+13'00'", in this PC's time.</summary>
        public static DateTime? Date(string s)
        {
            if (s.StartsWith("D:")) s = s[2..]; var digits = new string(s.TakeWhile(char.IsAsciiDigit).ToArray()); if (digits.Length is < 4 or > 14) return null; var rest = s[digits.Length..]; digits += "00000101000000"[digits.Length..]; // a date may stop after the year, the month and so on
            if (!DateTime.TryParseExact(digits, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) || d.Year < 1980) return null; if (rest == "") return d; if (rest[0] == 'Z') return DateTime.SpecifyKind(d, DateTimeKind.Utc).ToLocalTime();
            var zone = rest[1..].Split('\'', ':'); if (rest[0] is not ('+' or '-') || !int.TryParse(zone[0], out var h) || h > 14) return d; var min = zone.Length > 1 && int.TryParse(zone[1], out var x) && x < 60 ? x : 0; var off = new TimeSpan(h, min, 0); return DateTime.SpecifyKind(rest[0] == '+' ? d - off : d + off, DateTimeKind.Utc).ToLocalTime();
        }
    }
}
