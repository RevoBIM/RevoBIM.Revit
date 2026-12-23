using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RevoBIM.FamilyRecipes.Core
{
    /// <summary>What an underlay file holds: a picture, or linework for a drawing. Centre origin, y up.</summary>
    public sealed class UnderlayContent
    {
        public double Width, Height; public BitmapSource Picture; public List<SketchItem> Lines;

        public static UnderlayContent Load(string path, int page)
        {
            if (DwgImport.Handles(path))
            {
                var lines = DwgImport.Read(path); var b = Geo.Bounds(lines.SelectMany(i => i.IsText ? i.Points : Geo.Outline(i)));
                return new UnderlayContent { Lines = lines, Width = b.Width, Height = b.Height };
            }
            var bmp = Previews.Render(path, page, path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? 2400 : 3000);
            if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) { var s = Pdf.SizeMm(path, page); return new UnderlayContent { Picture = bmp, Width = s.Width, Height = s.Height }; }
            return new UnderlayContent { Picture = bmp, Width = bmp.PixelWidth, Height = bmp.PixelHeight };
        }
    }

    /// <summary>
    /// Turns an underlay into linework. DWG and vector PDF give the exact geometry in the file;
    /// a picture or scanned PDF is thinned to centre lines and fitted, so it needs a look afterwards.
    /// </summary>
    public static class Tracer
    {
        public const int Limit = 3000;
        public sealed class Result { public List<SketchItem> Items = new List<SketchItem>(); public bool Exact; public bool Cut; }

        /// <param name="box">The part to trace, in sketch millimetres.</param>
        public static Result Trace(string path, Underlay u, UnderlayContent content, Rect box)
        {
            var r = new Result { Exact = true }; var m = u.ToSketch(); List<SketchItem> raw = null;
            if (content.Lines != null) raw = content.Lines.Select(i => i.Copy()).ToList();
            else if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                raw = Pdf.Vectors(path, u.Page);
                foreach (var i in raw) i.Transform(m);
                raw = Inside(raw, box);
                if (raw.Count(i => !i.IsText) == 0) raw = null; else m = Matrix.Identity;
            }
            if (raw == null)
            {
                r.Exact = false;
                raw = FromPicture(content, u, box); m = Matrix.Identity;
            }
            if (m != Matrix.Identity) { foreach (var i in raw) i.Transform(m); raw = Inside(raw, box); }
            raw = Clean(raw, path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? Math.Max(1, u.Scale) : 1);
            r.Cut = raw.Count > Limit; r.Items = raw.Take(Limit).ToList();
            return r;
        }

        static List<SketchItem> Inside(List<SketchItem> items, Rect box)
        {
            var wide = Rect.Inflate(box, 1e-6, 1e-6);
            return items.Where(i => (i.IsText ? i.Points : Geo.Outline(i)).All(wide.Contains)).ToList();
        }

        /// <summary>Drops specks and repeats, and joins pieces of the same straight line.</summary>
        static List<SketchItem> Clean(List<SketchItem> items, double by)
        {
            var small = 0.05 * by; var seen = new HashSet<string>(); var others = new List<SketchItem>(); var lines = new List<SketchItem>();
            foreach (var i in items)
            {
                if (i.Kind == ItemKind.Line && Geo.Dist(i.Points[0], i.Points[1]) < small) continue;
                if (i.Kind == ItemKind.Circle && i.Radius < small) continue;
                Func<Point, string> k = p => Math.Round(p.X / by, 2) + "," + Math.Round(p.Y / by, 2);
                var ends = i.Points.Select(k).ToList(); if (i.Kind == ItemKind.Line) ends.Sort(StringComparer.Ordinal);
                if (!seen.Add(i.Kind + "|" + string.Join("|", ends) + "|" + Math.Round(i.Radius / by, 2) + "|" + i.Text)) continue;
                (i.Kind == ItemKind.Line ? lines : others).Add(i);
            }
            var joined = true;
            while (joined && lines.Count < 1500)
            {
                joined = false;
                for (var a = 0; a < lines.Count && !joined; a++)
                    for (var b = a + 1; b < lines.Count && !joined; b++)
                    {
                        var j = Join(lines[a], lines[b], 0.03 * by); if (j == null) continue;
                        lines[a] = j; lines.RemoveAt(b); joined = true;
                    }
            }
            return lines.Concat(others).ToList();
        }

        static SketchItem Join(SketchItem x, SketchItem y, double tol)
        {
            Point a = x.Points[0], b = x.Points[1], c = y.Points[0], d = y.Points[1];
            Point p, q, far1, far2;
            if (Geo.Dist(b, c) < tol) { far1 = a; p = b; q = c; far2 = d; } else if (Geo.Dist(b, d) < tol) { far1 = a; p = b; q = d; far2 = c; }
            else if (Geo.Dist(a, c) < tol) { far1 = b; p = a; q = c; far2 = d; } else if (Geo.Dist(a, d) < tol) { far1 = b; p = a; q = d; far2 = c; } else return null;
            var v1 = p - far1; var v2 = far2 - q; if (v1.Length < 1e-9 || v2.Length < 1e-9) return null;
            v1.Normalize(); v2.Normalize();
            return Vector.Multiply(v1, v2) > 0.9999 ? SketchItem.Line(far1, far2, x.Style) : null;
        }

        // ---- pictures ----

        static List<SketchItem> FromPicture(UnderlayContent content, Underlay u, Rect box)
        {
            var bmp = new FormatConvertedBitmap(content.Picture, PixelFormats.Gray8, null, 0);
            int fullW = bmp.PixelWidth, fullH = bmp.PixelHeight; double perPx = content.Width / fullW;
            var back = u.ToSketch(); var fwd = back; back.Invert();
            // The box in picture pixels.
            var corners = new[] { box.TopLeft, box.TopRight, box.BottomLeft, box.BottomRight }.Select(p => { var q = back.Transform(p); return new Point(q.X / perPx + fullW / 2.0, fullH / 2.0 - q.Y / perPx); });
            var area = Rect.Intersect(Geo.Bounds(corners), new Rect(0, 0, fullW, fullH));
            if (area.IsEmpty || area.Width < 3 || area.Height < 3) return new List<SketchItem>();
            var crop = new CroppedBitmap(bmp, new Int32Rect((int)area.X, (int)area.Y, Math.Max(1, (int)area.Width), Math.Max(1, (int)area.Height)));
            var shrink = Math.Min(1.0, 1000.0 / Math.Max(crop.PixelWidth, crop.PixelHeight));
            BitmapSource small = shrink < 1 ? (BitmapSource)new FormatConvertedBitmap(new TransformedBitmap(crop, new ScaleTransform(shrink, shrink)), PixelFormats.Gray8, null, 0) : crop;
            int w = small.PixelWidth, h = small.PixelHeight, stride = (w + 3) / 4 * 4; var px = new byte[stride * h]; small.CopyPixels(px, stride, 0);
            var chains = Vectorise(px, w, h, stride);
            Func<Point, Point> map = p => fwd.Transform(new Point(((int)area.X + (p.X + 0.5) / shrink - fullW / 2.0) * perPx, (fullH / 2.0 - ((int)area.Y + (p.Y + 0.5) / shrink)) * perPx));
            var scale = perPx / shrink * u.Scale;
            foreach (var i in chains) { i.Points = i.Points.Select(map).ToList(); i.Radius *= scale; }
            return chains;
        }

        /// <summary>Threshold, thin to one pixel, follow the lines, then fit circles, arcs and straight runs. Works in pixels.</summary>
        public static List<SketchItem> Vectorise(byte[] px, int w, int h, int stride)
        {
            var dark = new bool[w + 2, h + 2]; var cut = Otsu(px, w, h, stride);
            for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) dark[x + 1, y + 1] = px[y * stride + x] <= cut;
            Thin(dark, w, h);
            int[] dx = { 0, 1, 1, 1, 0, -1, -1, -1 }, dy = { -1, -1, 0, 1, 1, 1, 0, -1 };
            Func<int, int, int> crossings = (x, y) => { var n = 0; for (var k = 0; k < 8; k++) if (!dark[x + dx[k], y + dy[k]] && dark[x + dx[(k + 1) % 8], y + dy[(k + 1) % 8]]) n++; return n; };
            Func<int, int, int> count = (x, y) => { var n = 0; for (var k = 0; k < 8; k++) if (dark[x + dx[k], y + dy[k]]) n++; return n; };
            var node = new bool[w + 2, h + 2]; var used = new bool[w + 2, h + 2];
            for (var y = 1; y <= h; y++) for (var x = 1; x <= w; x++) if (dark[x, y]) { var c = crossings(x, y); node[x, y] = c != 2 || count(x, y) > 4; }
            var chains = new List<List<Point>>();
            Action<int, int, int, int> follow = (sx, sy, nx, ny) =>
            {
                var chain = new List<Point> { new Point(sx - 1, sy - 1) }; int px0 = sx, py0 = sy, x = nx, y = ny;
                while (true)
                {
                    chain.Add(new Point(x - 1, y - 1));
                    if (node[x, y]) break;
                    used[x, y] = true; int bx = -1, by = -1, best = 99;
                    for (var k = 0; k < 8; k++)
                    {
                        int tx = x + dx[k], ty = y + dy[k]; if (!dark[tx, ty] || (tx == px0 && ty == py0) || (used[tx, ty] && !node[tx, ty])) continue;
                        // Do not double back round the corner of the pixel just left, unless it is a junction.
                        var near = Math.Abs(tx - px0) <= 1 && Math.Abs(ty - py0) <= 1; var rank = (node[tx, ty] ? 0 : 2) + (k % 2) + (near ? 10 : 0);
                        if (rank < best) { best = rank; bx = tx; by = ty; }
                    }
                    if (bx < 0) break;
                    px0 = x; py0 = y; x = bx; y = by;
                }
                chains.Add(chain);
            };
            for (var y = 1; y <= h; y++) for (var x = 1; x <= w; x++) if (dark[x, y] && node[x, y])
                        for (var k = 0; k < 8; k++) { int nx = x + dx[k], ny = y + dy[k]; if (dark[nx, ny] && !node[nx, ny] && !used[nx, ny]) follow(x, y, nx, ny); }
            for (var y = 1; y <= h; y++) for (var x = 1; x <= w; x++) if (dark[x, y] && !node[x, y] && !used[x, y])
                    {   // a closed loop with no junctions
                        node[x, y] = true;
                        for (var k = 0; k < 8; k++) { int nx = x + dx[k], ny = y + dy[k]; if (dark[nx, ny] && !used[nx, ny] && !node[nx, ny]) { follow(x, y, nx, ny); break; } }
                    }

            var size = Math.Max(w, h); double tol = Math.Max(1.6, size * 0.0025), speck = Math.Max(5, size * 0.012); var items = new List<SketchItem>();
            foreach (var c in chains)
            {
                var closed = Geo.Dist(c[0], c[c.Count - 1]) < 2.5 && c.Count > 12; var length = 0.0; for (var i = 1; i < c.Count; i++) length += Geo.Dist(c[i - 1], c[i]);
                if (length < speck) continue;
                Point centre; double radius;
                var straight = Geo.Simplify(c, tol);
                var off = straight.Count > 3 || closed ? Geo.FitCircle(c, out centre, out radius) : Fail(out centre, out radius);
                if (off < tol * 1.3 && radius < size * 2 && (closed || straight.Count > 3))
                {
                    if (closed) items.Add(SketchItem.Circle(centre, radius, LineStyle.Default)); else items.Add(SketchItem.Arc(c[0], c[c.Count / 2], c[c.Count - 1], LineStyle.Default));
                    continue;
                }
                if (closed)
                {   // start at a real corner, or the seam leaves a kink half way along a side
                    var far = 0; for (var i = 0; i < c.Count; i++) if (Geo.Dist(c[i], centre) > Geo.Dist(c[far], centre)) far = i;
                    var turned = c.Skip(far).Concat(c.Skip(1).Take(far)).ToList(); straight = Geo.Simplify(turned, tol);
                }
                for (var i = 1; i < straight.Count; i++) items.Add(SketchItem.Line(straight[i - 1], straight[i], LineStyle.Default));
            }
            return Square(Rounds(items, tol * 1.6), Math.Max(3, size * 0.008));
        }

        /// <summary>A circle touched by lines comes apart into arcs at the junctions. Puts whole ones back together.</summary>
        static List<SketchItem> Rounds(List<SketchItem> items, double tol)
        {
            var arcs = items.Where(i => i.Kind == ItemKind.Arc).ToList();
            while (arcs.Count > 0)
            {
                Point c, c2; double r, r2; var first = arcs[0]; arcs.RemoveAt(0); if (!Geo.Circle(first.Points[0], first.Points[1], first.Points[2], out c, out r)) continue;
                var same = arcs.Where(a => Geo.Circle(a.Points[0], a.Points[1], a.Points[2], out c2, out r2) && Geo.Dist(c, c2) < Math.Max(tol, r * 0.04) && Math.Abs(r - r2) < Math.Max(tol, r * 0.04)).ToList();
                same.Add(first); var points = same.SelectMany(a => Geo.ArcPoints(a.Points, 24)).ToList(); var length = same.Sum(a => { var p = Geo.ArcPoints(a.Points, 24); return Enumerable.Range(1, 24).Sum(i => Geo.Dist(p[i - 1], p[i])); });
                if (same.Count < 2 || length < 2 * Math.PI * r * 0.9 || Geo.FitCircle(points, out c, out r) > tol * 2) continue;
                foreach (var a in same) { items.Remove(a); arcs.Remove(a); }
                items.Add(SketchItem.Circle(c, r, LineStyle.Default));
            }
            return items;
        }
        static double Fail(out Point c, out double r) { c = new Point(); r = 0; return double.MaxValue; }

        /// <summary>Straightens lines that are nearly level or upright and closes small gaps between ends.</summary>
        static List<SketchItem> Square(List<SketchItem> items, double gap)
        {
            var lines = items.Where(i => i.Kind == ItemKind.Line).ToList();
            foreach (var pass in new[] { 0, 1 })
            {
                foreach (var l in lines)
                {
                    var d = l.Points[1] - l.Points[0]; var slope = Math.Min(Math.Abs(d.X), Math.Abs(d.Y)) / Math.Max(1e-9, Math.Max(Math.Abs(d.X), Math.Abs(d.Y)));
                    if (slope > 0.035) continue; // two degrees
                    var mid = Geo.Mid(l.Points[0], l.Points[1]);
                    l.Points = Math.Abs(d.X) > Math.Abs(d.Y) ? l.Points.Select(p => new Point(p.X, mid.Y)).ToList() : l.Points.Select(p => new Point(mid.X, p.Y)).ToList();
                }
                // Coordinates that nearly agree become the same, which closes the corners.
                foreach (var axis in new[] { 0, 1 })
                {
                    var all = lines.SelectMany(l => new[] { Tuple.Create(l, 0), Tuple.Create(l, 1) }).OrderBy(t => axis == 0 ? t.Item1.Points[t.Item2].X : t.Item1.Points[t.Item2].Y).ToList();
                    for (var i = 0; i < all.Count;)
                    {
                        var j = i + 1; Func<int, double> at = k => axis == 0 ? all[k].Item1.Points[all[k].Item2].X : all[k].Item1.Points[all[k].Item2].Y;
                        while (j < all.Count && at(j) - at(i) < gap) j++;
                        var mean = Enumerable.Range(i, j - i).Average(at);
                        for (var k = i; k < j; k++) { var p = all[k].Item1.Points[all[k].Item2]; all[k].Item1.Points[all[k].Item2] = axis == 0 ? new Point(mean, p.Y) : new Point(p.X, mean); }
                        i = j;
                    }
                }
            }
            return items.Where(i => i.Kind != ItemKind.Line || Geo.Dist(i.Points[0], i.Points[1]) > 1).ToList();
        }

        static int Otsu(byte[] px, int w, int h, int stride)
        {
            var hist = new double[256]; for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) hist[px[y * stride + x]]++;
            double total = w * h, sum = 0, below = 0, sumB = 0, best = -1; var cut = 127; for (var i = 0; i < 256; i++) sum += i * hist[i];
            for (var i = 0; i < 256; i++)
            {
                below += hist[i]; if (below == 0) continue; var above = total - below; if (above == 0) break;
                sumB += i * hist[i]; var gap = sumB / below - (sum - sumB) / above; var score = below * above * gap * gap;
                if (score > best) { best = score; cut = i; }
            }
            return cut;
        }

        /// <summary>Zhang-Suen thinning.</summary>
        static void Thin(bool[,] d, int w, int h)
        {
            var changed = true; var kill = new List<int>();
            while (changed)
            {
                changed = false;
                for (var step = 0; step < 2; step++)
                {
                    kill.Clear();
                    for (var y = 1; y <= h; y++) for (var x = 1; x <= w; x++)
                        {
                            if (!d[x, y]) continue;
                            bool p2 = d[x, y - 1], p3 = d[x + 1, y - 1], p4 = d[x + 1, y], p5 = d[x + 1, y + 1], p6 = d[x, y + 1], p7 = d[x - 1, y + 1], p8 = d[x - 1, y], p9 = d[x - 1, y - 1];
                            int n = B(p2) + B(p3) + B(p4) + B(p5) + B(p6) + B(p7) + B(p8) + B(p9); if (n < 2 || n > 6) continue;
                            int s = C(p2, p3) + C(p3, p4) + C(p4, p5) + C(p5, p6) + C(p6, p7) + C(p7, p8) + C(p8, p9) + C(p9, p2); if (s != 1) continue;
                            if (step == 0 ? !(p2 && p4 && p6) && !(p4 && p6 && p8) : !(p2 && p4 && p8) && !(p2 && p6 && p8)) kill.Add(y * (w + 2) + x);
                        }
                    foreach (var k in kill) d[k % (w + 2), k / (w + 2)] = false;
                    if (kill.Count > 0) changed = true;
                }
            }
        }
        static int B(bool b) { return b ? 1 : 0; }
        static int C(bool a, bool b) { return !a && b ? 1 : 0; }
    }
}
