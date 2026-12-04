using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RevoBIM.Tools.ClickToRvt
{
    /// <summary>
    /// Click to RVT Element - what is in a selection of scan points. Flat surfaces first (histograms along the vertical and the
    /// favoured horizontal normals, split into connected patches); a wall is the biggest upright patch, a floor or ceiling
    /// the biggest level one; a run shows up as long narrow strips, and is found by projecting the points along candidate
    /// axes onto a section, where a circle or rectangle is fitted. On Auto the kind that explains the selection wins.
    /// No Revit API. Port of c2r_fit.py.
    /// </summary>
    public static class C2rFit
    {
        private const int MaxFit = 8000;
        private const int MaxCircle = 400;
        private const double Fringe = 0.2;    // a section cell with under this share of the usual hits is fringe, not the run
        private const double Minor = 0.15;    // a cluster under this share of the biggest is left out of the sizing
        private const int MaxNormals = 600;

        private static readonly Vec ZUp = C2rCore.ZUp;
        private static double Rad(double deg) => deg * Math.PI / 180.0;
        private static double Pct(IEnumerable<double> v, double q) => C2rCore.Percentile(v, q);
        private static double PMod(double a, double m) => ((a % m) + m) % m;
        private static string F(string fmt, params object[] args) => string.Format(CultureInfo.InvariantCulture, fmt, args);

        // =====================================================================
        // working state
        // =====================================================================

        public sealed class Ctx
        {
            public List<Vec> F;
            public Grid G;
            public double Sp, Tol;
            public List<KeyValuePair<int, Vec>> Normals = new List<KeyValuePair<int, Vec>>();
            public Vec O;
            public double GSection;
            public bool Vote;
        }

        public sealed class Patch
        {
            public Vec N, E1, E2, E, C;
            public double Off, L, W, A0, A1, B0, B1, Area;
            public List<int> Idx;
            public int Count;
        }

        public sealed class Planes
        {
            public List<Patch> H = new List<Patch>();
            public List<Patch> V = new List<Patch>();
        }

        /// <summary>What a component of a section is left with to be fitted again.</summary>
        public sealed class Again
        {
            public List<int> Mem;
            public double[] Xs, Us, Vs;
            public HashSet<Cell> Comp;
            public HashSet<int> PRow, PCol;
        }

        public sealed class Fit
        {
            public string Mode;
            public List<int> Idx, On;
            public int LeftOut;
            public int[] Voted;
            public double R, Cu, Cv, Rms, Cov, Size, Quality;
            public C2rCore.RectResult Rect;
            public double W, H;
            public int NFaces;
            public bool OneFace, Sheet, Hugs, SlabAbove, SlabBelow, WallSide, KeptSurfaces;
            public double Xa, Xb, OffCentre, Score;
            public Vec C, A, S, T;
            public int Count;
            public List<double[]> Pts2;
            public Again Again;
            public string Why;
        }

        // =====================================================================
        // preparation
        // =====================================================================

        /// <summary>Thin the points to a workable number, index them, measure how dense they are and estimate normals on a sample.</summary>
        public static Ctx Prepare(List<Vec> pts, C2rSettings st, Action<string> log = null, bool normals = true)
        {
            List<Vec> Fp = pts;
            double cell = 0.0;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (Fp.Count <= MaxFit) break;
                // points on surfaces thin as the square of the cell
                cell = Math.Max(6.0, cell != 0 ? cell : 6.0) * Math.Max(1.15, 1.08 * Math.Sqrt(Fp.Count / (double)MaxFit));
                Fp = C2rCore.Voxel(pts, cell);
            }
            var g = new Grid(Fp, 30.0);
            double sp = C2rCore.LocalSpacing(g);
            if (sp > 12.0) g = new Grid(Fp, 2.5 * sp);
            var output = new Ctx { F = Fp, G = g, Sp = sp, Tol = Math.Max(3.0, st.Num("noise_mm")), O = C2rCore.Mean3(Fp) };
            if (normals)
            {
                double rn = Math.Max(30.0, 3.2 * sp);
                int step = Math.Max(1, Fp.Count / MaxNormals);
                for (int i = 0; i < Fp.Count; i += step)
                {
                    List<int> idx = g.Near(Fp[i], rn);
                    if (idx.Count < 6) continue;
                    double[] vals;
                    Vec[] vecs;
                    C2rCore.Pca(idx.Select(k => Fp[k]).ToList(), out vals, out vecs);
                    output.Normals.Add(new KeyValuePair<int, Vec>(i, vecs[2]));
                }
            }
            if (log != null)
                log(F("fit: {0} pts thinned to {1} (cell {2:0} mm), about {3:0} mm apart, {4} normals", pts.Count, Fp.Count, cell, sp, output.Normals.Count));
            return output;
        }

        /// <summary>One direction for a line: up first, then +x, then +y.</summary>
        private static Vec Canon(Vec a)
        {
            a = a.Unit();
            if (a.Z < -1e-6 || (Math.Abs(a.Z) <= 1e-6 && (a.X < -1e-6 || (Math.Abs(a.X) <= 1e-6 && a.Y < 0)))) a = a * -1.0;
            return a;
        }

        private static Vec? Horizontal(Vec v)
        {
            var h = new Vec(v.X, v.Y, 0.0);
            return h.Len() > 0.3 ? h.Unit() : (Vec?)null;
        }

        /// <summary>Horizontal directions upright surfaces face, strongest first: from the normals, then from the view.</summary>
        public static List<Vec> Azimuths(Ctx ctx, ViewInfo view, int limit = 5)
        {
            var hs = new List<double>();
            var bins = new int[60];
            foreach (var kv in ctx.Normals)
            {
                Vec n = kv.Value;
                if (Math.Abs(n.Z) < 0.35)
                {
                    double ang = PMod(Math.Atan2(n.Y, n.X), Math.PI);
                    hs.Add(ang);
                    bins[((int)(ang / Math.PI * 60.0)) % 60]++;
                }
            }
            var output = new List<Vec>();
            Action<Vec?> add = v =>
            {
                if (v == null) return;
                foreach (Vec w in output)
                    if (Math.Abs(v.Value.Dot(w)) > Math.Cos(Rad(4.0))) return;
                output.Add(v.Value);
            };
            if (hs.Count >= 8)
            {
                var sm = new int[60];
                for (int k = 0; k < 60; k++) sm[k] = bins[(k + 59) % 60] + bins[k] + bins[(k + 1) % 60];
                var taken = new List<int>();
                foreach (int k in Enumerable.Range(0, 60).OrderBy(b => -sm[b]))
                {
                    if (sm[k] < Math.Max(6, 0.08 * hs.Count) || taken.Count >= 3) break;
                    if (taken.Any(j => Math.Min(PMod(k - j, 60), PMod(j - k, 60)) <= 3)) continue;
                    taken.Add(k);
                    double c = (k + 0.5) * Math.PI / 60.0;
                    double sx = 0, sy = 0;
                    foreach (double a in hs)
                    {
                        double d = PMod(a - c + Math.PI / 2.0, Math.PI) - Math.PI / 2.0;
                        if (Math.Abs(d) < Rad(6.0))
                        {
                            sx += Math.Cos(2.0 * a);
                            sy += Math.Sin(2.0 * a);
                        }
                    }
                    double ang = 0.5 * Math.Atan2(sy, sx);
                    add(new Vec(Math.Cos(ang), Math.Sin(ang), 0.0));
                }
            }
            foreach (Vec v in output.ToList()) add(new Vec(-v.Y, v.X, 0.0));
            foreach (Vec key in new[] { view.Right, view.Up, view.Dir })
            {
                Vec? h = Horizontal(key);
                if (h != null)
                {
                    add(h);
                    add(new Vec(-h.Value.Y, h.Value.X, 0.0));
                }
            }
            if (output.Count == 0) output = new List<Vec> { new Vec(1, 0, 0), new Vec(0, 1, 0) };
            return output.Take(limit).ToList();
        }

        // =====================================================================
        // planes and their patches
        // =====================================================================

        /// <summary>Offsets where many points share one value of q: (offset, count).</summary>
        public static List<double[]> OffsetPeaks(IList<double> q, double tol, int minCount, int limit = 5)
        {
            const double bw = 10.0;
            var bins = new Dictionary<int, int>();
            foreach (double v in q)
            {
                int b = (int)Math.Floor(v / bw);
                int c;
                bins.TryGetValue(b, out c);
                bins[b] = c + 1;
            }
            int w = Math.Max(1, (int)Math.Ceiling(tol / bw));
            var score = new Dictionary<int, int>();
            foreach (int b in bins.Keys)
            {
                int t = 0;
                for (int k = -w; k <= w; k++)
                {
                    int c;
                    if (bins.TryGetValue(b + k, out c)) t += c;
                }
                score[b] = t;
            }
            var output = new List<int[]>();
            foreach (int b in score.Keys.OrderBy(k => -score[k]).ThenBy(k => k))
            {
                if (score[b] < minCount || output.Count >= limit) break;
                if (output.Any(o => Math.Abs(b - o[0]) <= 2 * w + 1)) continue;
                output.Add(new[] { b, score[b] });
            }
            return output.Select(o => new[] { (o[0] + 0.5) * bw, (double)o[1] }).ToList();
        }

        private static double? RefineLevel(IList<double> q, double off, double tol)
        {
            foreach (double w in new[] { Math.Max(40.0, 4.0 * tol), Math.Max(20.0, 2.5 * tol) })
            {
                List<double> sel = q.Where(v => Math.Abs(v - off) < w).ToList();
                if (sel.Count < 12) return null;
                off = Pct(sel, 0.5);
            }
            return off;
        }

        /// <summary>Turn an upright plane onto the line its points draw in plan.</summary>
        private static Tuple<Vec, double> RefineUpright(List<Vec> Fp, Vec n, double off, double tol)
        {
            foreach (double w in new[] { Math.Max(40.0, 4.0 * tol), Math.Max(20.0, 2.5 * tol) })
            {
                double nx = n.X, ny = n.Y, o = off;
                List<Vec> sel = Fp.Where(p => Math.Abs(p.X * nx + p.Y * ny - o) < w).ToList();
                if (sel.Count < 12) return null;
                double k = sel.Count;
                double mx = sel.Sum(p => p.X) / k, my = sel.Sum(p => p.Y) / k;
                double sxx = 0, sxy = 0, syy = 0;
                foreach (Vec p in sel)
                {
                    double dx = p.X - mx, dy = p.Y - my;
                    sxx += dx * dx;
                    sxy += dx * dy;
                    syy += dy * dy;
                }
                double tr = sxx + syy, det = sxx * syy - sxy * sxy;
                double disc = Math.Sqrt(Math.Max(0.0, tr * tr / 4.0 - det));
                double l1 = tr / 2.0 + disc, l2 = tr / 2.0 - disc;
                if (l1 > 0 && l2 / l1 < 0.5)
                {
                    double ang = 0.5 * Math.Atan2(2.0 * sxy, sxx - syy);
                    var nn = new Vec(-Math.Sin(ang), Math.Cos(ang), 0.0);
                    if (nn.Dot(n) < 0) nn = nn * -1.0;
                    if (nn.Dot(n) > Math.Cos(Rad(15.0))) n = nn;
                }
                Vec n2 = n;
                off = Pct(sel.Select(p => p.X * n2.X + p.Y * n2.Y), 0.5);
            }
            return Tuple.Create(n, off);
        }

        private static List<HashSet<Cell>> Components(IEnumerable<Cell> cells, int reach)
        {
            var left = new HashSet<Cell>(cells);
            var output = new List<HashSet<Cell>>();
            while (left.Count > 0)
            {
                Cell seed = left.First();
                HashSet<Cell> comp = C2rCore.Flood2(left, seed, reach);
                left.ExceptWith(comp);
                output.Add(comp);
            }
            return output;
        }

        /// <summary>Split a plane's points into connected patches and measure each.</summary>
        public static List<Patch> Patches(List<Vec> Fp, Vec n, double off, IList<int> idx, double sp, int minPts = 20)
        {
            Vec e1, e2;
            if (Math.Abs(n.Z) > 0.9)
            {
                e1 = new Vec(1, 0, 0);
                e2 = new Vec(0, 1, 0);
            }
            else
            {
                e1 = ZUp.Cross(n).Unit();
                e2 = ZUp;
            }
            double cell = Math.Max(50.0, 3.0 * sp);
            var cells = new Dictionary<Cell, List<double[]>>();
            foreach (int i in idx)
            {
                Vec p = Fp[i];
                double a = p.Dot(e1), b = p.Dot(e2);
                var k = new Cell((int)Math.Floor(a / cell), (int)Math.Floor(b / cell));
                List<double[]> l;
                if (!cells.TryGetValue(k, out l)) cells[k] = l = new List<double[]>();
                l.Add(new[] { i, a, b });
            }
            var output = new List<Patch>();
            foreach (HashSet<Cell> comp in Components(cells.Keys, 1))
            {
                var mem = new List<double[]>();
                foreach (Cell k in comp) mem.AddRange(cells[k]);
                if (mem.Count < minPts) continue;
                double cnt = mem.Count;
                double ma = mem.Sum(m => m[1]) / cnt, mb = mem.Sum(m => m[2]) / cnt;
                double saa = 0, sab = 0, sbb = 0;
                foreach (double[] m in mem)
                {
                    double da = m[1] - ma, db = m[2] - mb;
                    saa += da * da;
                    sab += da * db;
                    sbb += db * db;
                }
                double ang = 0.5 * Math.Atan2(2.0 * sab, saa - sbb);
                double ca = Math.Cos(ang), sa = Math.Sin(ang);
                List<double> along = mem.Select(m => (m[1] - ma) * ca + (m[2] - mb) * sa).ToList();
                List<double> across = mem.Select(m => -(m[1] - ma) * sa + (m[2] - mb) * ca).ToList();
                double Lp = Pct(along, 0.99) - Pct(along, 0.01);
                double Wp = Pct(across, 0.99) - Pct(across, 0.01);
                if (Wp > Lp)
                {
                    double t = Lp;
                    Lp = Wp;
                    Wp = t;
                    double ca2 = -sa, sa2 = ca;
                    ca = ca2;
                    sa = sa2;
                }
                List<double> aa = mem.Select(m => m[1]).ToList(), bb = mem.Select(m => m[2]).ToList();
                output.Add(new Patch
                {
                    N = n, Off = off, Idx = mem.Select(m => (int)m[0]).ToList(), E1 = e1, E2 = e2, L = Lp, W = Wp,
                    E = Canon(e1 * ca + e2 * sa), C = e1 * ma + e2 * mb + n * off,
                    A0 = Pct(aa, 0.005), A1 = Pct(aa, 0.995), B0 = Pct(bb, 0.005), B1 = Pct(bb, 0.995),
                    Area = comp.Count * cell * cell, Count = mem.Count,
                });
            }
            return output.OrderBy(p => -p.Count).ToList();
        }

        /// <summary>Level patches and upright patches, biggest first.</summary>
        public static Planes FindPlanes(Ctx ctx, ViewInfo view, Action<string> log = null)
        {
            Action<string> L = log ?? (m => { });
            List<Vec> Fp = ctx.F;
            double tol = ctx.Tol;
            int N = Fp.Count;
            int minc = Math.Max(25, (int)(0.02 * N));
            double band = Math.Max(tol, 8.0);
            var output = new Planes();
            List<double> zs = Fp.Select(p => p.Z).ToList();
            foreach (double[] pk in OffsetPeaks(zs, tol, minc))
            {
                double? off = RefineLevel(zs, pk[0], tol);
                if (off == null) continue;
                var idx = new List<int>();
                for (int i = 0; i < N; i++)
                    if (Math.Abs(zs[i] - off.Value) < band) idx.Add(i);
                output.H.AddRange(Patches(Fp, ZUp, off.Value, idx, ctx.Sp));
            }
            foreach (Vec n in Azimuths(ctx, view))
            {
                List<double> q = Fp.Select(p => p.X * n.X + p.Y * n.Y).ToList();
                foreach (double[] pk in OffsetPeaks(q, tol, minc))
                {
                    Tuple<Vec, double> rf = RefineUpright(Fp, n, pk[0], tol);
                    if (rf == null) continue;
                    Vec n2 = rf.Item1;
                    double off2 = rf.Item2;
                    var idx = new List<int>();
                    for (int i = 0; i < N; i++)
                        if (Math.Abs(Fp[i].X * n2.X + Fp[i].Y * n2.Y - off2) < band) idx.Add(i);
                    foreach (Patch pt in Patches(Fp, n2, off2, idx, ctx.Sp))
                    {
                        bool dup = false;
                        for (int oi = 0; oi < output.V.Count; oi++)
                        {
                            Patch other = output.V[oi];
                            if (Math.Abs(other.N.Dot(pt.N)) > Math.Cos(Rad(3.0)) && Math.Abs((other.C - pt.C).Dot(pt.N)) < 2.5 * band &&
                                other.C.Dist(pt.C) < 0.5 * Math.Max(pt.L, 200.0))
                            {
                                dup = true;
                                if (pt.Count > other.Count) output.V[oi] = pt;
                                break;
                            }
                        }
                        if (!dup) output.V.Add(pt);
                    }
                }
            }
            output.H = output.H.OrderBy(p => -p.Count).ToList();
            output.V = output.V.OrderBy(p => -p.Count).ToList();
            L(F("fit: {0} level patches, {1} upright patches", output.H.Count, output.V.Count));
            foreach (Patch p in output.H.Take(3).Concat(output.V.Take(4)))
                L(F("  patch {0}: {1} pts, {2:0} x {3:0} mm", Math.Abs(p.N.Z) > 0.9 ? "level" : "upright", p.Count, p.L, p.W));
            return output;
        }

        // =====================================================================
        // runs: sections along a candidate axis
        // =====================================================================

        /// <summary>Directions a run in the selection might take, likeliest first. want: null, vertical or horizontal.</summary>
        public static List<KeyValuePair<Vec, string>> AxisCandidates(Ctx ctx, Planes planes, ViewInfo view, string want = null)
        {
            var output = new List<KeyValuePair<Vec, string>>();
            Action<Vec?, string> add = (a0, why) =>
            {
                if (a0 == null || a0.Value.Len() < 0.5) return;
                Vec a = Canon(a0.Value);
                if (want == "vertical" && Math.Abs(a.Z) < 0.9) return;
                if (want == "horizontal" && Math.Abs(a.Z) > 0.5) return;
                foreach (var b in output)
                    if (Math.Abs(a.Dot(b.Key)) > Math.Cos(Rad(2.5))) return;
                output.Add(new KeyValuePair<Vec, string>(a, why));
            };
            List<Patch> strips = planes.H.Concat(planes.V).Where(p => p.L >= 2.5 * p.W && p.L >= 250.0).OrderBy(p => -p.Count).ToList();
            foreach (Patch p in strips.Take(6)) add(p.E, "strip");
            add(ZUp, "vertical");
            add(view.Dir, "view dir");
            add(view.Right, "view right");
            add(view.Up, "view up");
            foreach (Vec n in Azimuths(ctx, view, 3))
            {
                add(n, "across a face");
                add(new Vec(-n.Y, n.X, 0.0), "along a face");
            }
            List<Vec> ns = ctx.Normals.Select(kv => kv.Value).ToList();
            var votes = new Dictionary<Tuple<int, int, int>, double[]>();
            var voteOrder = new List<Tuple<int, int, int>>();
            int kk = ns.Count;
            if (kk >= 12)
            {
                for (int i = 0; i < Math.Min(kk, 250); i++)
                {
                    int j = (i * 7 + 3) % kk;
                    Vec c = ns[i].Cross(ns[j]);
                    if (c.Len() < 0.4) continue;
                    c = Canon(c);
                    var key = Tuple.Create((int)C2rCore.PyRound(c.X * 8), (int)C2rCore.PyRound(c.Y * 8), (int)C2rCore.PyRound(c.Z * 8));
                    double[] v;
                    if (!votes.TryGetValue(key, out v))
                    {
                        votes[key] = v = new double[4];
                        voteOrder.Add(key);
                    }
                    v[0] += 1;
                    v[1] += c.X;
                    v[2] += c.Y;
                    v[3] += c.Z;
                }
                foreach (var key in voteOrder.OrderBy(q => -votes[q][0]).Take(2))
                {
                    double[] v = votes[key];
                    if (v[0] >= 4) add(new Vec(v[1], v[2], v[3]), "crossed normals");
                }
            }
            return output;
        }

        /// <summary>The longest stretch of xs with no hole wider than gap: (lo, hi).</summary>
        private static double[] Stretch(IList<double> xs, double gap)
        {
            if (xs.Count == 0) return new[] { 0.0, 0.0 };
            List<double> s = xs.OrderBy(x => x).ToList();
            double[] best = { s[0], s[0] };
            double lo = s[0], prev = s[0];
            for (int i = 1; i < s.Count; i++)
            {
                double v = s[i];
                if (v - prev > gap)
                {
                    if (prev - lo > best[1] - best[0]) best = new[] { lo, prev };
                    lo = v;
                }
                prev = v;
            }
            if (prev - lo > best[1] - best[0]) best = new[] { lo, prev };
            return best;
        }

        /// <summary>How many sides of a rectangle have points along them.</summary>
        private static int Faces(IList<double[]> pts2, C2rCore.RectResult rect, double tol)
        {
            double c = Math.Cos(rect.Angle), s = Math.Sin(rect.Angle);
            double W = rect.W, H = rect.H;
            double band = Math.Max(1.5 * tol, 12.0);
            var sides = new Dictionary<string, List<double>> { { "b", new List<double>() }, { "t", new List<double>() }, { "l", new List<double>() }, { "r", new List<double>() } };
            foreach (double[] p in pts2)
            {
                double dx = p[0] - rect.Cx, dy = p[1] - rect.Cy;
                double u = dx * c + dy * s, v = -dx * s + dy * c;
                if (Math.Abs(v + H / 2.0) < band) sides["b"].Add(u);
                if (Math.Abs(v - H / 2.0) < band) sides["t"].Add(u);
                if (Math.Abs(u + W / 2.0) < band) sides["l"].Add(v);
                if (Math.Abs(u - W / 2.0) < band) sides["r"].Add(v);
            }
            int need = Math.Max(6, (int)(0.06 * pts2.Count));
            var seen = new Dictionary<string, bool>();
            foreach (var ks in new[] { Tuple.Create("b", W), Tuple.Create("t", W), Tuple.Create("l", H), Tuple.Create("r", H) })
            {
                List<double> vals = sides[ks.Item1];
                double span = ks.Item2;
                seen[ks.Item1] = vals.Count >= need && span > 2.0 * band && (vals.Max() - vals.Min()) >= 0.6 * span;
            }
            if (H < 3.0 * band)   // too thin to tell the top from the bottom
            {
                seen["t"] = false;
                seen["l"] = seen["r"] = false;
            }
            if (W < 3.0 * band)
            {
                seen["r"] = false;
                seen["b"] = seen["t"] = false;
            }
            return seen.Values.Count(x => x);
        }

        /// <summary>Move each side of a rectangle onto the face that is there (the middle of the points along it).</summary>
        private static C2rCore.RectResult TrueSides(IList<double[]> pts2, C2rCore.RectResult rect, double tol)
        {
            double c = Math.Cos(rect.Angle), s = Math.Sin(rect.Angle);
            double W = rect.W, H = rect.H;
            double band = Math.Max(2.5 * tol, 15.0);
            var loc = new List<double[]>(pts2.Count);
            foreach (double[] p in pts2)
            {
                double dx = p[0] - rect.Cx, dy = p[1] - rect.Cy;
                loc.Add(new[] { dx * c + dy * s, -dx * s + dy * c });
            }
            int need = Math.Max(6, (int)(0.05 * loc.Count));
            var edges = new Dictionary<string, double>();
            foreach (var e in new[] { Tuple.Create("l", -W / 2.0, H, 0), Tuple.Create("r", W / 2.0, H, 0), Tuple.Create("b", -H / 2.0, W, 1), Tuple.Create("t", H / 2.0, W, 1) })
            {
                string key = e.Item1;
                double at = e.Item2, span = e.Item3;
                int axis = e.Item4, other = 1 - axis;
                List<double[]> nearEdge = loc.Where(p => Math.Abs(p[axis] - at) < band).ToList();
                if (nearEdge.Count >= need && span > 2.0 * band)
                {
                    List<double> run = nearEdge.Select(p => p[other]).ToList();
                    if (run.Max() - run.Min() >= 0.6 * span)
                    {
                        edges[key] = Pct(nearEdge.Select(p => p[axis]), 0.5);
                        continue;
                    }
                }
                edges[key] = at;
            }
            if (W < 3.0 * band)
            {
                edges["l"] = -W / 2.0;
                edges["r"] = W / 2.0;
            }
            if (H < 3.0 * band)
            {
                edges["b"] = -H / 2.0;
                edges["t"] = H / 2.0;
            }
            double w = edges["r"] - edges["l"], h = edges["t"] - edges["b"];
            if (w <= 0 || h <= 0) return rect;
            double mu = (edges["r"] + edges["l"]) / 2.0, mv = (edges["t"] + edges["b"]) / 2.0;
            return new C2rCore.RectResult { Cx = rect.Cx + mu * c - mv * s, Cy = rect.Cy + mu * s + mv * c, W = w, H = h, Angle = rect.Angle };
        }

        private sealed class LineEnds
        {
            public int Lo, Hi;
            public bool AtLo, AtHi;
        }

        /// <summary>
        /// Project the points along a onto a section and fit the best circle (round) and / or rectangle (rect) to what a
        /// straight run would leave there. A mode with no fit is absent.
        /// </summary>
        public static Dictionary<string, Fit> ScanAxis(Ctx ctx, Region region, ViewInfo view, Vec a0, IList<string> modes, C2rSettings st, Vec? hint = null)
        {
            List<Vec> Fp = ctx.F;
            double sp = ctx.Sp;
            Vec O = ctx.O;
            Vec[] frame = C2rCore.FrameForAxis(a0, hint);
            Vec a = frame[0], s = frame[1], t = frame[2];
            int N = Fp.Count;
            var xs = new double[N];
            var us = new double[N];
            var vs = new double[N];
            for (int n = 0; n < N; n++)
            {
                Vec d = Fp[n] - O;
                xs[n] = d.Dot(a);
                us[n] = d.Dot(s);
                vs[n] = d.Dot(t);
            }
            var output = new Dictionary<string, Fit>();
            double x0 = Pct(xs, 0.005), x1 = Pct(xs, 0.995);
            double length = x1 - x0;
            if (length < 120.0) return output;
            double lam = Math.Max(150.0, Math.Min(500.0, length / 6.0));
            int need = length >= 3.0 * lam ? 3 : 2;
            double g = Math.Max(8.0, Math.Min(20.0, 1.6 * sp));
            ctx.GSection = g;
            var cells = new Dictionary<Cell, HashSet<int>>();
            var keys = new Cell[N];
            for (int n = 0; n < N; n++)
            {
                var k = new Cell((int)Math.Floor(us[n] / g), (int)Math.Floor(vs[n] / g));
                keys[n] = k;
                int sl = (int)Math.Floor((xs[n] - x0) / lam);
                if (sl < 0) sl = 0;
                HashSet<int> m;
                if (!cells.TryGetValue(k, out m)) cells[k] = m = new HashSet<int>();
                m.Add(sl);
            }
            var solid = new HashSet<Cell>(cells.Where(kv => kv.Value.Count >= need).Select(kv => kv.Key));
            if (solid.Count == 0) return output;
            // surfaces that cross the whole selection: a row or column of the section that runs out to the sides of the region at both ends
            double xm = (x0 + x1) / 2.0;
            Vec bas = O + a * xm;
            double margin = g + 4.0;   // a surface that crosses the box has points right up to its side
            Func<int, int, Vec> at = (i, j) => bas + (s * ((i + 0.5) * g) + t * ((j + 0.5) * g));
            var rows = new Dictionary<int, List<int>>();
            var cols = new Dictionary<int, List<int>>();
            foreach (Cell c in solid)
            {
                List<int> l;
                if (!rows.TryGetValue(c.J, out l)) rows[c.J] = l = new List<int>();
                l.Add(c.I);
                if (!cols.TryGetValue(c.I, out l)) cols[c.I] = l = new List<int>();
                l.Add(c.J);
            }
            Func<Dictionary<int, List<int>>, bool, Dictionary<int, LineEnds>> ends = (lines, row) =>
            {
                var o = new Dictionary<int, LineEnds>();
                foreach (var kv in lines)
                {
                    List<int> lst = kv.Value;
                    int lo = lst.Min(), hi = lst.Max();
                    if (lst.Count >= 8 && lst.Count >= 0.5 * (hi - lo + 1))
                    {
                        Vec pLo = row ? at(lo, kv.Key) : at(kv.Key, lo);
                        Vec pHi = row ? at(hi, kv.Key) : at(kv.Key, hi);
                        Vec run = row ? s : t;
                        o[kv.Key] = new LineEnds
                        {
                            Lo = lo, Hi = hi,
                            AtLo = C2rCore.InsideDistance(region, pLo, a, along: run) <= margin,
                            AtHi = C2rCore.InsideDistance(region, pHi, a, along: run) <= margin,
                        };
                    }
                }
                return o;
            };
            Dictionary<int, LineEnds> rline = ends(rows, true), cline = ends(cols, false);
            var prow = new HashSet<int>(rline.Where(e => e.Value.AtLo && e.Value.AtHi).Select(e => e.Key));
            var pcol = new HashSet<int>(cline.Where(e => e.Value.AtLo && e.Value.AtHi).Select(e => e.Key));
            // two surfaces meeting in a corner: each runs out of the selection at one end and into the other surface at its other end
            foreach (var rj in rline)
            {
                LineEnds e = rj.Value;
                if (e.AtLo == e.AtHi) continue;
                int inner = e.AtLo ? e.Hi : e.Lo;
                foreach (var ci in cline)
                {
                    LineEnds f = ci.Value;
                    if (Math.Abs(ci.Key - inner) <= 3 && f.Lo - 3 <= rj.Key && rj.Key <= f.Hi + 3 && (f.AtLo || f.AtHi))
                    {
                        prow.Add(rj.Key);
                        pcol.Add(ci.Key);
                    }
                }
            }
            var found = new Dictionary<string, Fit>();
            foreach (bool strip in new[] { true, false })
            {
                HashSet<Cell> usable;
                if (strip)
                {
                    if (prow.Count == 0 && pcol.Count == 0) continue;
                    var drow = new HashSet<int>(prow);
                    var dcol = new HashSet<int>(pcol);
                    foreach (int j in prow)
                    {
                        drow.Add(j - 1);
                        drow.Add(j + 1);
                    }
                    foreach (int i in pcol)
                    {
                        dcol.Add(i - 1);
                        dcol.Add(i + 1);
                    }
                    usable = new HashSet<Cell>(solid.Where(k => !drow.Contains(k.J) && !dcol.Contains(k.I)));
                }
                else
                {
                    if ((prow.Count > 0 || pcol.Count > 0) && modes.All(m => m == "rect" && found.ContainsKey(m + "|1") && !Weak(found[m + "|1"])))
                        continue;   // setting the surfaces aside worked: no need to look with them left in
                    usable = solid;
                }
                List<HashSet<Cell>> comps = Components(usable, 2);
                var owner = new Dictionary<Cell, int>();
                for (int ci = 0; ci < comps.Count; ci++)
                    foreach (Cell k in comps[ci])
                        owner[k] = ci;
                var members = comps.Select(c => new List<int>()).ToList();
                for (int n = 0; n < N; n++)
                {
                    int ci;
                    if (owner.TryGetValue(keys[n], out ci)) members[ci].Add(n);
                }
                for (int ci = 0; ci < comps.Count; ci++)
                {
                    List<int> mem = members[ci];
                    if (mem.Count < 20) continue;
                    foreach (string mode in modes)
                    {
                        Fit fit = FitComponent(ctx, region, a, s, t, mem, xs, us, vs, mode, st, comps[ci], prow, pcol);
                        if (fit == null) continue;
                        fit.KeptSurfaces = !strip && (prow.Count > 0 || pcol.Count > 0);
                        string key = mode + (strip ? "|1" : "|0");
                        Fit cur;
                        if (!found.TryGetValue(key, out cur) || fit.Score > cur.Score) found[key] = fit;
                    }
                }
            }
            foreach (string mode in modes)
            {
                Fit clean, whole;
                found.TryGetValue(mode + "|1", out clean);
                found.TryGetValue(mode + "|0", out whole);
                Fit pick = clean;
                if (clean == null) pick = whole;
                else if (whole != null)
                {
                    if (mode == "round")
                    {
                        // a circle either holds or it does not: take the one with more of the points on it
                        if (whole.Score > clean.Score) pick = whole;
                    }
                    else if (Weak(clean) && !Weak(whole))
                    {
                        pick = whole;
                    }
                }
                if (pick != null)
                {
                    pick.A = a;
                    pick.S = s;
                    pick.T = t;
                    output[mode] = pick;
                }
            }
            return output;
        }

        /// <summary>A rectangle known by one face only: worth a look with the surfaces crossing the selection left in.</summary>
        private static bool Weak(Fit fit)
        {
            return fit.Mode == "rect" && fit.NFaces <= 1;
        }

        /// <summary>Do the faces of this rectangle run out through the sides of the selection?</summary>
        private static bool Hugs(Ctx ctx, Region region, Vec a, Vec s, Vec t, List<int> mem, IList<double[]> pts2, C2rCore.RectResult rect, double tol)
        {
            List<Vec> Fp = ctx.F;
            double c = Math.Cos(rect.Angle), sn = Math.Sin(rect.Angle);
            Vec du = s * c + t * sn;      // along the bottom and top faces
            Vec dv = s * -sn + t * c;     // along the side faces
            double band = Math.Max(2.5 * tol, 15.0);
            int step = Math.Max(1, mem.Count / 400);
            int seenH = 0, seenV = 0, nearH = 0, nearV = 0;
            for (int k = 0; k < mem.Count; k += step)
            {
                double dx = pts2[k][0] - rect.Cx, dy = pts2[k][1] - rect.Cy;
                double uu = dx * c + dy * sn, vv = -dx * sn + dy * c;
                bool horiz;
                Vec run;
                if (Math.Abs(Math.Abs(vv) - rect.H / 2.0) < band)
                {
                    horiz = true;
                    run = du;
                }
                else if (Math.Abs(Math.Abs(uu) - rect.W / 2.0) < band)
                {
                    horiz = false;
                    run = dv;
                }
                else continue;
                if (horiz) seenH++;
                else seenV++;
                // a face that carries on through the side of the box has points right up to it
                if (C2rCore.InsideDistance(region, Fp[mem[k]], a, along: run) <= 15.0)
                {
                    if (horiz) nearH++;
                    else nearV++;
                }
            }
            if (seenH >= 20 && nearH >= Math.Max(2, (int)Math.Ceiling(0.01 * seenH))) return true;
            if (seenV >= 20 && nearV >= Math.Max(2, (int)Math.Ceiling(0.01 * seenV))) return true;
            return false;
        }

        /// <summary>
        /// Size a run on the bulk of its points: thin fringe cells set aside, the biggest cluster kept with any other at least
        /// MINOR of its size. Returns (points kept, points left out).
        /// </summary>
        private static Tuple<List<int>, int> MainCluster(List<int> mem, double[] us, double[] vs, double g)
        {
            var cells = new Dictionary<Cell, List<int>>();
            foreach (int n in mem)
            {
                var k = new Cell((int)Math.Floor(us[n] / g), (int)Math.Floor(vs[n] / g));
                List<int> l;
                if (!cells.TryGetValue(k, out l)) cells[k] = l = new List<int>();
                l.Add(n);
            }
            if (cells.Count < 4) return Tuple.Create(mem, 0);
            List<int> counts = cells.Values.Select(v => v.Count).OrderBy(x => x).ToList();
            double floor = Fringe * counts[counts.Count / 2];
            List<Cell> dense = cells.Where(kv => kv.Value.Count >= floor).Select(kv => kv.Key).ToList();
            List<HashSet<Cell>> groups = Components(dense, 2);
            if (groups.Count == 0) return Tuple.Create(mem, 0);
            List<int> sizes = groups.Select(grp => grp.Sum(k => cells[k].Count)).ToList();
            int top = sizes.Max();
            var kept = new HashSet<Cell>();
            for (int i = 0; i < groups.Count; i++)
                if (sizes[i] >= Minor * top) kept.UnionWith(groups[i]);
            // a face thins out towards its edge: the thin cells touching the bulk are still the run
            for (int ring = 0; ring < 2; ring++)
            {
                var edge = new HashSet<Cell>();
                foreach (Cell k in cells.Keys)
                {
                    if (kept.Contains(k)) continue;
                    bool touch = false;
                    for (int di = -1; di <= 1 && !touch; di++)
                    for (int dj = -1; dj <= 1; dj++)
                        if (kept.Contains(new Cell(k.I + di, k.J + dj)))
                        {
                            touch = true;
                            break;
                        }
                    if (touch) edge.Add(k);
                }
                kept.UnionWith(edge);
            }
            var keep = new List<int>();
            foreach (Cell k in kept) keep.AddRange(cells[k]);
            if (keep.Count < 0.5 * mem.Count) return Tuple.Create(mem, 0);   // nothing stands out as the bulk: size it on all of it
            return Tuple.Create(keep, mem.Count - keep.Count);
        }

        /// <summary>Indices of the biggest group of values within width of each other.</summary>
        private static List<int> VoteGroup(IList<double> values, double width)
        {
            List<int> order = Enumerable.Range(0, values.Count).OrderBy(i => values[i]).ToList();
            var best = new List<int>();
            for (int i = 0; i < order.Count; i++)
            {
                var grp = new List<int> { order[i] };
                for (int j = i + 1; j < order.Count; j++)
                {
                    if (values[order[j]] - values[order[i]] > width) break;
                    grp.Add(order[j]);
                }
                if (grp.Count > best.Count) best = grp;
            }
            return best;
        }

        private static List<List<int>> Slices(List<int> mem, double[] xs, int pieces)
        {
            double lo = mem.Min(n => xs[n]), hi = mem.Max(n => xs[n]);
            double span = Math.Max(hi - lo, 1e-6);
            var output = Enumerable.Range(0, pieces).Select(k => new List<int>()).ToList();
            foreach (int n in mem) output[Math.Min(pieces - 1, (int)((xs[n] - lo) / span * pieces))].Add(n);
            return output;
        }

        /// <summary>Measure the circle slice by slice and take the size most slices agree on: (r, cu, cv, agreeing, measured) or null.</summary>
        private static double[] VoteRound(List<int> mem, double[] xs, double[] us, double[] vs, double r0, double tol)
        {
            double span = mem.Max(n => xs[n]) - mem.Min(n => xs[n]);
            int pieces = (int)Math.Min(10.0, Math.Min(Math.Floor(span / 200.0), mem.Count / 40));
            if (pieces < 3) return null;
            var rs = new List<double>();
            var cs = new List<double[]>();
            foreach (List<int> part in Slices(mem, xs, pieces))
            {
                if (part.Count < 25) continue;
                List<double[]> pts = part.Select(n => new[] { us[n], vs[n] }).ToList();
                int stride = Math.Max(1, pts.Count / 150);
                C2rCore.CircleResult f = C2rCore.CircleFit(pts.Where((p, i) => i % stride == 0).ToList());
                if (f == null || f.Cov < 90.0 || !(0.5 * r0 <= f.R && f.R <= 1.7 * r0)) continue;
                // a slice only has a say if it is a circle in its own right
                if (f.Rms > Math.Max(1.2 * tol, Math.Min(0.15 * f.R, 2.5 * tol))) continue;
                double band = Math.Max(1.5 * tol, Math.Min(0.1 * f.R, 2.5 * tol));
                int hit = pts.Count(q => Math.Abs(Math.Sqrt((q[0] - f.Cx) * (q[0] - f.Cx) + (q[1] - f.Cy) * (q[1] - f.Cy)) - f.R) < band);
                if (hit < 0.65 * pts.Count) continue;
                rs.Add(f.R);
                cs.Add(new[] { f.Cx, f.Cy });
            }
            if (rs.Count < 3) return null;
            List<int> grp = VoteGroup(rs, Math.Max(0.5 * tol, 0.05 * r0));
            if (grp.Count < Math.Max(2, (int)Math.Ceiling(0.4 * rs.Count))) return null;
            double k = grp.Count;
            return new[] { grp.Sum(i => rs[i]) / k, grp.Sum(i => cs[i][0]) / k, grp.Sum(i => cs[i][1]) / k, grp.Count, rs.Count };
        }

        /// <summary>Width and height slice by slice, each taken where most slices agree: (rect, agreeing, measured) or null.</summary>
        private static Tuple<C2rCore.RectResult, int, int> VoteRect(List<int> mem, double[] xs, double[] us, double[] vs, C2rCore.RectResult rect, double tol)
        {
            double span = mem.Max(n => xs[n]) - mem.Min(n => xs[n]);
            int pieces = (int)Math.Min(8.0, Math.Min(Math.Floor(span / 250.0), mem.Count / 80));
            if (pieces < 3) return null;
            double c = Math.Cos(rect.Angle), sn = Math.Sin(rect.Angle);
            var found = new List<C2rCore.RectResult>();
            foreach (List<int> part in Slices(mem, xs, pieces))
            {
                if (part.Count < 50) continue;
                var loc = new List<double[]>();
                foreach (int n in part)
                {
                    double dx = us[n] - rect.Cx, dy = vs[n] - rect.Cy;
                    loc.Add(new[] { dx * c + dy * sn, -dx * sn + dy * c });
                }
                List<double> uu = loc.Select(q => q[0]).ToList(), vv = loc.Select(q => q[1]).ToList();
                double u0 = Pct(uu, 0.01), u1 = Pct(uu, 0.99), w0 = Pct(vv, 0.01), w1 = Pct(vv, 0.99);
                found.Add(TrueSides(loc, new C2rCore.RectResult { Cx = (u0 + u1) / 2.0, Cy = (w0 + w1) / 2.0, W = u1 - u0, H = w1 - w0, Angle = 0.0 }, tol));
            }
            if (found.Count < 3) return null;
            int need = Math.Max(2, (int)Math.Ceiling(0.4 * found.Count));
            List<int> gw = VoteGroup(found.Select(f => f.W).ToList(), Math.Max(tol, 0.04 * rect.W));
            List<int> gh = VoteGroup(found.Select(f => f.H).ToList(), Math.Max(tol, 0.04 * rect.H));
            if (gw.Count < need || gh.Count < need) return null;
            double w = gw.Sum(i => found[i].W) / gw.Count, h = gh.Sum(i => found[i].H) / gh.Count;
            double mu = gw.Sum(i => found[i].Cx) / gw.Count, mv = gh.Sum(i => found[i].Cy) / gh.Count;
            return Tuple.Create(new C2rCore.RectResult { Cx = rect.Cx + mu * c - mv * sn, Cy = rect.Cy + mu * sn + mv * c, W = w, H = h, Angle = rect.Angle },
                Math.Min(gw.Count, gh.Count), found.Count);
        }

        private static Fit FitComponent(Ctx ctx, Region region, Vec a, Vec s, Vec t, List<int> mem0, double[] xs, double[] us, double[] vs, string mode,
            C2rSettings st, HashSet<Cell> comp, HashSet<int> prow, HashSet<int> pcol)
        {
            double tol = ctx.Tol;
            Vec O = ctx.O;
            var again = new Again { Mem = mem0, Xs = xs, Us = us, Vs = vs, Comp = comp, PRow = prow, PCol = pcol };
            bool majority = st["majority"] == "1";
            List<int> mem = mem0;
            int leftOut = 0;
            if (majority)
            {
                Tuple<List<int>, int> mc = MainCluster(mem, us, vs, ctx.GSection);
                mem = mc.Item1;
                leftOut = mc.Item2;
            }
            if (mem.Count < 20) return null;
            List<double[]> pts2 = mem.Select(n => new[] { us[n], vs[n] }).ToList();
            var output = new Fit { Mode = mode, Idx = mem, LeftOut = leftOut, Voted = null };
            bool vertical = Math.Abs(a.Z) > 0.99;
            int count;
            List<double> along;
            if (mode == "round")
            {
                double du = pts2.Max(p => p[0]) - pts2.Min(p => p[0]);
                double dv = pts2.Max(p => p[1]) - pts2.Min(p => p[1]);
                if (Math.Max(du, dv) > 1700.0 || Math.Max(du, dv) > 6.0 * Math.Max(Math.Min(du, dv), 2.0 * tol)) return null;   // too big or too thin to be an arc of a pipe
                int stride = Math.Max(1, pts2.Count / MaxCircle);
                C2rCore.CircleResult fit = C2rCore.CircleFit(pts2.Where((p, i) => i % stride == 0).ToList());
                if (fit == null || !(3.0 <= fit.R && fit.R <= 800.0)) return null;
                double r = fit.R;
                if (fit.Cov < 75.0) return null;
                double tolc = Math.Max(1.5 * tol, Math.Min(0.1 * r, 2.5 * tol));
                double cu = fit.Cx, cv = fit.Cy, rms = fit.Rms;
                Func<double, double, double, double, List<int>> onCircle = (rr, cuu, cvv, tc) =>
                    mem.Where(n => Math.Abs(Math.Sqrt((us[n] - cuu) * (us[n] - cuu) + (vs[n] - cvv) * (vs[n] - cvv)) - rr) < tc).ToList();
                List<int> on = onCircle(r, cu, cv, tolc);
                bool holds = rms <= Math.Max(1.2 * tol, Math.Min(0.15 * r, 2.5 * tol)) && on.Count >= 15 && on.Count >= 0.65 * mem.Count;
                double[] voted = null;
                if (majority && (ctx.Vote || (!holds && on.Count >= 0.35 * mem.Count))) voted = VoteRound(mem, xs, us, vs, r, tol);
                if (voted != null && holds && Math.Abs(voted[0] - r) <= Math.Max(0.5 * tol, 0.05 * r))
                {
                    // the slices say what the whole run says: the whole run has more points behind it
                    output.Voted = new[] { (int)voted[3], (int)voted[4] };
                    voted = null;
                }
                if (voted != null)
                {
                    // most of the run agrees on a size and it is not what all of it together says: that is its size
                    r = voted[0];
                    cu = voted[1];
                    cv = voted[2];
                    tolc = Math.Max(1.5 * tol, Math.Min(0.1 * r, 2.5 * tol));
                    on = onCircle(r, cu, cv, tolc);
                    if (on.Count < 15 || on.Count < (holds ? 0.65 : 0.4) * mem.Count) return null;
                    double se = 0;
                    foreach (int n in on)
                    {
                        double e = Math.Sqrt((us[n] - cu) * (us[n] - cu) + (vs[n] - cv) * (vs[n] - cv)) - r;
                        se += e * e;
                    }
                    rms = Math.Sqrt(se / on.Count);
                    output.Voted = new[] { (int)voted[3], (int)voted[4] };
                }
                else if (!holds)
                {
                    return null;
                }
                output.R = r;
                output.Cu = cu;
                output.Cv = cv;
                output.Rms = rms;
                output.Cov = fit.Cov;
                output.On = on;
                output.Size = 2.0 * r;
                output.Quality = Math.Min(1.0, fit.Cov / 160.0);
                count = on.Count;
                // its length is everything round its centre line, lagging and fittings included
                double rr2 = r, cu2 = cu, cv2 = cv, tc2 = tolc;
                along = mem0.Where(n => Math.Sqrt((us[n] - cu2) * (us[n] - cu2) + (vs[n] - cv2) * (vs[n] - cv2)) < 2.2 * rr2 + tc2).Select(n => xs[n]).ToList();
            }
            else
            {
                C2rCore.RectResult rect;
                if (vertical)
                {
                    rect = C2rCore.MinAreaRect(pts2);
                }
                else
                {
                    List<double> uu = pts2.Select(p => p[0]).ToList(), vv = pts2.Select(p => p[1]).ToList();
                    double u0 = Pct(uu, 0.01), u1 = Pct(uu, 0.99), w0 = Pct(vv, 0.01), w1 = Pct(vv, 0.99);
                    rect = new C2rCore.RectResult { Cx = (u0 + u1) / 2.0, Cy = (w0 + w1) / 2.0, W = u1 - u0, H = w1 - w0, Angle = 0.0 };
                }
                rect = TrueSides(pts2, rect, tol);
                if (majority && ctx.Vote)
                {
                    Tuple<C2rCore.RectResult, int, int> voted = VoteRect(mem, xs, us, vs, rect, tol);
                    if (voted != null)
                    {
                        output.Voted = new[] { voted.Item2, voted.Item3 };
                        // slices that say what the whole run says change nothing: the whole run has more points behind it
                        if (Math.Abs(voted.Item1.W - rect.W) > Math.Max(tol, 0.04 * rect.W) || Math.Abs(voted.Item1.H - rect.H) > Math.Max(tol, 0.04 * rect.H))
                            rect = voted.Item1;
                    }
                }
                List<int> js = comp.Select(k => k.J).ToList(), is_ = comp.Select(k => k.I).ToList();
                double g = ctx.GSection;
                int maxJ = js.Max(), minJ = js.Min(), maxI = is_.Max(), minI = is_.Min();
                List<int> above = new[] { 1, 2, 3, 4 }.Where(d => prow.Contains(maxJ + d)).ToList();
                if (above.Count > 0 && above[0] <= 2 && !vertical)
                {
                    // it runs right up to the slab: its top is the slab, not where the points thin out
                    double top = (maxJ + above[0] + 0.5) * g;
                    double bottom = rect.Cy - rect.H / 2.0;
                    if (top > bottom)
                    {
                        rect = new C2rCore.RectResult { Cx = rect.Cx, Cy = (top + bottom) / 2.0, W = rect.W, H = top - bottom, Angle = rect.Angle };
                    }
                }
                double W = rect.W, H = rect.H;
                double big = Math.Max(W, H), small = Math.Min(W, H);
                if (big < 40.0 || big > 3000.0) return null;
                int nf = Faces(pts2, rect, tol);
                bool sheet = small < 25.0 && big > 1300.0;
                output.Rect = rect;
                output.W = W;
                output.H = H;
                output.Cu = rect.Cx;
                output.Cv = rect.Cy;
                output.Rms = C2rCore.RectRms(pts2, rect.Cx, rect.Cy, W, H, rect.Angle);
                output.NFaces = nf;
                output.OneFace = nf <= 1 && small < 40.0;
                output.Sheet = sheet;
                output.On = mem;
                output.Hugs = Hugs(ctx, region, a, s, t, mem, pts2, rect, tol);
                output.Size = big;
                output.Quality = (sheet ? 0.2 : 1.0) * (0.6 + 0.2 * Math.Min(nf, 2));
                count = mem.Count;
                output.SlabAbove = above.Count > 0;
                output.SlabBelow = new[] { 1, 2, 3, 4 }.Any(d => prow.Contains(minJ - d));
                output.WallSide = new[] { 1, 2, 3, 4 }.Any(d => pcol.Contains(minI - d) || pcol.Contains(maxI + d));
                along = mem.Select(n => xs[n]).ToList();
            }
            double[] xab = Stretch(along, Math.Max(st.Num("trace_gap_mm"), 150.0));
            if (xab[1] - xab[0] < 100.0) return null;
            output.Xa = xab[0];
            output.Xb = xab[1];
            Vec C = O + (s * output.Cu + t * output.Cv);
            output.C = C;
            Vec mid = C + a * ((xab[0] + xab[1]) / 2.0);
            double m = C2rCore.OffCentre(region, mid);
            output.OffCentre = m;
            output.Count = count;
            output.Pts2 = pts2.Select(p => new[] { p[0] - output.Cu, p[1] - output.Cv }).ToList();
            output.Score = count * output.Quality * (1.0 - 0.5 * m * m);
            output.Again = again;
            return output;
        }

        /// <summary>The best straight run of each section shape in the selection.</summary>
        public static Dictionary<string, Fit> BestRuns(Ctx ctx, Planes planes, Region region, ViewInfo view, IList<string> modes, C2rSettings st,
            string want = null, Action<string> log = null)
        {
            Action<string> L = log ?? (m => { });
            Vec? hint = null;
            List<Vec> az = Azimuths(ctx, view, 1);
            if (az.Count > 0) hint = az[0];
            var best = new Dictionary<string, Fit>();
            foreach (var cand in AxisCandidates(ctx, planes, view, want))
            {
                Dictionary<string, Fit> fits = ScanAxis(ctx, region, view, cand.Key, modes, st, hint);
                foreach (var kv in fits)
                {
                    kv.Value.Why = cand.Value;
                    Fit cur;
                    if (!best.TryGetValue(kv.Key, out cur) || kv.Value.Score > cur.Score) best[kv.Key] = kv.Value;
                }
            }
            foreach (string mode in best.Keys.ToList())
            {
                Fit b = TrueUp(ctx, region, view, best[mode], mode, st, want, hint);
                // the run is settled: size it again slice by slice, on what most of its length agrees
                Again ag = b.Again;
                ctx.Vote = true;
                Fit sized;
                try
                {
                    sized = FitComponent(ctx, region, b.A, b.S, b.T, ag.Mem, ag.Xs, ag.Us, ag.Vs, mode, st, ag.Comp, ag.PRow, ag.PCol);
                }
                finally
                {
                    ctx.Vote = false;
                }
                if (sized != null && st["majority"] == "1")
                {
                    sized.A = b.A;
                    sized.S = b.S;
                    sized.T = b.T;
                    sized.Why = b.Why;
                    sized.KeptSurfaces = b.KeptSurfaces;
                    b = sized;
                }
                best[mode] = b;
                L(F("fit: {0} run along ({1:0.000}, {2:0.000}, {3:0.000}) [{4}]: {5}, {6} pts, rms {7:0.0}, {8:0} mm long{9}{10}",
                    mode, b.A.X, b.A.Y, b.A.Z, b.Why,
                    mode == "round" ? F("dia {0:0}, {1:0} deg of arc", 2 * b.R, b.Cov) : F("{0:0} x {1:0}, {2} faces", b.W, b.H, b.NFaces),
                    b.Count, b.Rms, b.Xb - b.Xa,
                    b.Voted != null ? F(", sized on {0} of {1} slices", b.Voted[0], b.Voted[1]) : "",
                    b.LeftOut != 0 ? F(", {0} stray pts left out", b.LeftOut) : ""));
            }
            return best;
        }

        /// <summary>True the axis up on the points the fit kept, then square it to level or plumb when the squared fit holds as well.</summary>
        private static Fit TrueUp(Ctx ctx, Region region, ViewInfo view, Fit best, string mode, C2rSettings st, string want, Vec? hint)
        {
            List<Vec> Fp = ctx.F;
            for (int round = 0; round < 2; round++)
            {
                List<int> on = best.On;
                if ((best.Xb - best.Xa) < 4.0 * best.Size || on.Count < 30) break;
                double[] vals;
                Vec[] vecs;
                C2rCore.Pca(on.Select(n => Fp[n]).ToList(), out vals, out vecs);
                Vec a2 = Canon(vecs[0]);
                if (Math.Abs(a2.Dot(best.A)) < Math.Cos(Rad(8.0))) break;
                if (want == "vertical" && Math.Abs(a2.Z) < 0.9) break;
                Fit fit;
                ScanAxis(ctx, region, view, a2, new[] { mode }, st, hint).TryGetValue(mode, out fit);
                if (fit == null || fit.Score < 0.9 * best.Score) break;
                fit.Why = best.Why;
                bool moved = Math.Abs(a2.Dot(best.A)) < Math.Cos(Rad(0.3));
                best = fit;
                if (!moved) break;
            }
            Vec snapped = C2rCore.SnapAxis(best.A, st.Num("snap_axis_deg"));
            if (snapped.Dot(best.A) < 0.0) snapped = snapped * -1.0;   // the same line the other way round: the fit's ends are measured along its own direction
            double off = snapped.Cross(best.A).Len();
            if (off < Math.Sin(Rad(0.05)))
            {
                Vec[] fr = C2rCore.FrameForAxis(snapped, hint);   // a hair off: no need to look again
                best.A = fr[0];
                best.S = fr[1];
                best.T = fr[2];
            }
            else
            {
                Fit fit;
                ScanAxis(ctx, region, view, snapped, new[] { mode }, st, hint).TryGetValue(mode, out fit);
                if (fit != null && fit.Score >= 0.7 * best.Score)
                {
                    fit.Why = best.Why;
                    best = fit;
                }
            }
            return best;
        }

        /// <summary>A fitted run as the record the type chooser and the creators use.</summary>
        public static Rec RunRecord(Fit fit, C2rSettings st)
        {
            Vec a = fit.A, s = fit.S, t = fit.T;
            Vec C = fit.C;
            int stride = Math.Max(1, fit.Pts2.Count / 700);
            List<double[]> strided = fit.Pts2.Where((p, i) => i % stride == 0).ToList();
            var rec = new Rec
            {
                Axis = a, Frame = new[] { a, s, t }, C = C, P0 = C + a * fit.Xa, P1 = C + a * fit.Xb, Vertical = Math.Abs(a.Z) > 0.99,
                Rms = fit.Rms, Npts = fit.Count, OffCentre = fit.OffCentre, KeptSurfaces = fit.KeptSurfaces, Voted = fit.Voted, LeftOut = fit.LeftOut,
            };
            if (fit.Mode == "round")
            {
                double r = fit.R;
                List<double[]> circle = Enumerable.Range(0, 48).Select(k => new[] { r * Math.Cos(k * Math.PI / 24), r * Math.Sin(k * Math.PI / 24) }).ToList();
                rec.Shape = "round";
                rec.D = 2.0 * r;
                rec.Cov = fit.Cov;
                rec.Preview = new Preview { Pts = strided, Shapes = new List<List<double[]>> { circle }, Caption = "Section across the run" };
            }
            else
            {
                C2rCore.RectResult rect = fit.Rect;
                rec.Shape = "rect";
                rec.W = fit.W;
                rec.H = fit.H;
                rec.Angle = rect.Angle;
                rec.SlabAbove = fit.SlabAbove;
                rec.SlabBelow = fit.SlabBelow;
                rec.WallSide = fit.WallSide;
                rec.OneFace = fit.OneFace;
                rec.NFaces = fit.NFaces;
                rec.Preview = new Preview
                {
                    Pts = strided, Shapes = new List<List<double[]>> { C2rCore.RectPoly(0.0, 0.0, fit.W, fit.H, rect.Angle) },
                    Caption = "Section across the run (surfaces behind it set aside)",
                };
            }
            return rec;
        }

        /// <summary>The selection was read coarsely; read the run itself again at full density and size it from that.</summary>
        public static Rec SharpenRun(Rec rec, Func<Region, double, List<Vec>> harvest, Region region, ViewInfo view, C2rSettings st, Action<string> log = null)
        {
            Action<string> L = log ?? (m => { });
            Vec a = rec.Frame[0], s = rec.Frame[1], t = rec.Frame[2];
            double hs = rec.Shape == "round" ? rec.D / 2.0 + 80.0 : Math.Max(rec.W, rec.H) / 2.0 + 80.0;
            double ht = hs;
            double length = rec.P0.Dist(rec.P1);
            Vec mid = (rec.P0 + rec.P1) * 0.5;
            Region box = C2rCore.MakeBox(mid, new[] { a, s, t }, new[] { length / 2.0, hs, ht }, C2rCore.BoxPlanes(region));
            List<Vec> pts = harvest(box, st.Num("spacing_mm"));
            if (pts.Count < 60) return rec;
            Ctx ctx = Prepare(pts, st, null, false);
            ctx.Vote = true;
            string mode = rec.Shape == "round" ? "round" : "rect";
            Fit fit;
            ScanAxis(ctx, box, view, a, new[] { mode }, st, s).TryGetValue(mode, out fit);
            if (fit == null) return rec;
            Rec nw = RunRecord(fit, st);
            if (rec.Shape == "round")
            {
                if (Math.Abs(nw.D - rec.D) > 0.35 * rec.D + 10.0) return rec;
                L(F("fit: sharpened on {0} pts at {1:0} mm: dia {2:0} -> {3:0}", pts.Count, ctx.Sp, rec.D, nw.D));
            }
            else
            {
                if (Math.Abs(nw.W - rec.W) > 0.35 * rec.W + 20.0 || Math.Abs(nw.H - rec.H) > 0.35 * rec.H + 20.0) return rec;
                L(F("fit: sharpened on {0} pts at {1:0} mm: {2:0} x {3:0} -> {4:0} x {5:0}", pts.Count, ctx.Sp, rec.W, rec.H, nw.W, nw.H));
            }
            nw.OffCentre = rec.OffCentre;
            nw.KeptSurfaces = rec.KeptSurfaces;
            return nw;
        }

        /// <summary>Keep a run square to the view it was selected in; it keeps its size and its middle, only its direction is trued.</summary>
        public static Rec SquareRun(Rec rec, ViewInfo view, C2rSettings st, Action<string> log = null)
        {
            Action<string> L = log ?? (m => { });
            Vec a = rec.Axis;
            Vec d = view.Dir;
            double along = a.Dot(d);
            Vec a2 = Math.Abs(along) > Math.Cos(Rad(45.0)) ? (along > 0 ? d : d * -1.0) : (a - d * along).Unit();
            a2 = C2rCore.SnapAxis(a2, st.Num("snap_axis_deg"));
            if (a2.Dot(a) < 0.0) a2 = a2 * -1.0;
            double turn = Math.Asin(Math.Min(1.0, a.Cross(a2).Len())) * 180.0 / Math.PI;
            if (turn < 0.01) return rec;
            Vec mid = (rec.P0 + rec.P1) * 0.5;
            double half = rec.P0.Dist(rec.P1) / 2.0 * Math.Abs(a.Dot(a2));
            Vec[] frame = C2rCore.FrameForAxis(a2, rec.Frame[1]);
            rec.Axis = frame[0];
            rec.Frame = frame;
            rec.C = mid;
            rec.P0 = mid - frame[0] * half;
            rec.P1 = mid + frame[0] * half;
            rec.Vertical = Math.Abs(frame[0].Z) > 0.99;
            rec.Squared = turn;
            L(F("fit: kept square to the view - turned {0:0.00} degrees to ({1:0.000}, {2:0.000}, {3:0.000}), middle held at ({4:0}, {5:0}, {6:0})",
                turn, frame[0].X, frame[0].Y, frame[0].Z, mid.X, mid.Y, mid.Z));
            return rec;
        }

        /// <summary>Carry a run on past the ends of the selection while the cloud does.</summary>
        public static Rec FollowRun(Rec rec, Func<Region, double, List<Vec>> harvest, C2rSettings st, Action<string> log = null)
        {
            Action<string> L = log ?? (m => { });
            Vec a = rec.Frame[0], s = rec.Frame[1], t = rec.Frame[2];
            Vec C = rec.C;
            double s0 = (rec.P0 - C).Dot(a), s1 = (rec.P1 - C).Dot(a);
            double tol = Math.Max(3.0, st.Num("noise_mm"));
            Func<double, double, bool> onProfile;
            double half;
            if (rec.Shape == "round")
            {
                double r = rec.D / 2.0;
                double tolc = Math.Max(tol, 0.1 * r);
                onProfile = (u, v) => Math.Abs(Math.Sqrt(u * u + v * v) - r) < tolc;
                half = r + 3.0 * tolc + 20.0;
            }
            else
            {
                double W = rec.W, H = rec.H;
                double ca = Math.Cos(rec.Angle), sa = Math.Sin(rec.Angle);
                double pad = tol + 10.0;
                onProfile = (u, v) =>
                {
                    double uu = u * ca + v * sa, vv = -u * sa + v * ca;
                    return Math.Abs(uu) <= W / 2.0 + pad && Math.Abs(vv) <= H / 2.0 + pad;
                };
                half = Math.Max(W, H) / 2.0 + 80.0;
            }
            double[] ends = C2rCore.TraceRun(harvest, C, new[] { a, s, t }, half, half, onProfile, s0, s1, st, L);
            rec.P0 = C + a * ends[0];
            rec.P1 = C + a * ends[1];
            return rec;
        }

        // =====================================================================
        // walls
        // =====================================================================

        /// <summary>Follow a wall face up and down from the selection: (base, top) or null.</summary>
        public static double[] WallHeightProbe(Func<Region, double, List<Vec>> harvest, Vec c, Vec n, Vec h, double halfLen, double tol, Action<string> log = null)
        {
            Action<string> L = log ?? (m => { });
            Region box = C2rCore.MakeBox(c, new[] { h, n, ZUp }, new[] { Math.Max(halfLen, 150.0), Math.Max(40.0, 3.0 * tol), 4500.0 });
            List<Vec> pts = harvest(box, 40.0);
            if (pts.Count < 50) return null;
            const double cell = 100.0;
            var cells = new Dictionary<Cell, List<double>>();
            foreach (Vec p in pts)
            {
                double u = (p - c).Dot(h);
                var k = new Cell((int)Math.Floor(u / cell), (int)Math.Floor(p.Z / cell));
                List<double> l;
                if (!cells.TryGetValue(k, out l)) cells[k] = l = new List<double>();
                l.Add(p.Z);
            }
            Cell? seed = C2rCore.NearestCell(cells.Keys, new Cell(0, (int)Math.Floor(c.Z / cell)), 4);
            if (seed == null) return null;
            HashSet<Cell> comp = C2rCore.Flood2(new HashSet<Cell>(cells.Keys), seed.Value, 2);
            var zs = new List<double>();
            foreach (Cell k in comp) zs.AddRange(cells[k]);
            double z0 = Pct(zs, 0.002), z1 = Pct(zs, 0.998);
            L(F("fit: wall face followed from z {0:0} to {1:0}", z0, z1));
            return new[] { z0, z1 };
        }

        public static Rec BestWall(Ctx ctx, Planes planes, Region region, ViewInfo view, IList<LevelInfo> levels, C2rSettings st, IList<double> widths = null,
            Func<Region, double, List<Vec>> harvest = null, bool strict = false, Action<string> log = null)
        {
            Action<string> L = log ?? (m => { });
            List<Vec> Fp = ctx.F;
            double tol = ctx.Tol;
            List<double> zs = Fp.Select(p => p.Z).ToList();
            double zspan = Pct(zs, 0.99) - Pct(zs, 0.01);
            var ok = new List<Patch>();
            foreach (Patch p in planes.V)
            {
                double len = p.A1 - p.A0, height = p.B1 - p.B0;
                if (len < 300.0 || p.Count < 30) continue;
                if (strict)
                {
                    bool tall = height >= 1000.0 || (height >= 0.7 * zspan && len >= 600.0);
                    if (!tall || len < 500.0) continue;
                }
                ok.Add(p);
            }
            if (ok.Count == 0) return null;
            Patch face = ok.First(p => p.Area == ok.Max(q => q.Area));
            Vec n = face.N, h = face.E1;
            double length = face.A1 - face.A0;
            double? thickness = null;
            Vec? body = null;
            bool foundInSelection = false;
            var others = new List<KeyValuePair<double, Patch>>();
            foreach (Patch p in planes.V)
            {
                if (ReferenceEquals(p, face) || Math.Abs(p.N.Dot(n)) < Math.Cos(Rad(4.0))) continue;
                double d = (p.C - face.C).Dot(n);
                if (!(50.0 <= Math.Abs(d) && Math.Abs(d) <= 650.0) || p.Count < 0.2 * face.Count) continue;
                if ((p.B1 - p.B0) < 0.5 * (face.B1 - face.B0) || p.Area < 0.3 * face.Area) continue;   // a pipe or a skirting in front of the wall, not its other face
                double lo = Math.Max(p.E1.Dot(h) > 0 ? p.A0 : -p.A1, face.A0);
                double hi = Math.Min(p.E1.Dot(h) > 0 ? p.A1 : -p.A0, face.A1);
                if (hi - lo < 0.5 * Math.Min(length, p.A1 - p.A0)) continue;
                others.Add(new KeyValuePair<double, Patch>(d, p));
            }
            if (others.Count > 0)
            {
                // several faces behind the one selected: the wall's own is the one with the most points on it
                int mostCount = others.Max(o => o.Value.Count);
                double d = others.First(o => o.Value.Count == mostCount).Key;
                thickness = Math.Abs(d);
                body = n * (d > 0 ? 1.0 : -1.0);
                foundInSelection = true;
            }
            double midA = (face.A0 + face.A1) / 2.0, midB = (face.B0 + face.B1) / 2.0;
            Vec cmid = h * midA + n * face.Off + ZUp * midB;
            double looking = n.Dot(view.Dir);
            if (body == null && harvest != null)
            {
                List<Vec> local = harvest(C2rCore.MakeBox(cmid, new[] { h, n, ZUp }, new[] { Math.Min(300.0, Math.Max(150.0, length / 2.0)), 700.0, 400.0 }),
                    Math.Max(st.Num("spacing_mm"), 8.0));
                if (local.Count >= 30)
                {
                    int fc = local.Count(p => Math.Abs((p - cmid).Dot(n)) < 2.0 * tol + 4.0);
                    double? thick;
                    double side = C2rCore.WallSideAndThickness(local, cmid, n, h, fc, widths, out thick);
                    thickness = thick;
                    if (thick != null || Math.Abs(looking) <= 0.5) body = n * side;
                }
            }
            if (body == null && Math.Abs(looking) > 0.5)
            {
                // looking at one face with nothing to say where the other is: the wall is behind what you see
                body = n * (looking > 0 ? 1.0 : -1.0);
            }
            if (body == null)
            {
                int front = 0, back = 0;
                foreach (Vec p in Fp)
                {
                    double d = p.Dot(n) - face.Off;
                    if (40.0 <= d && d <= 650.0) front++;
                    else if (-650.0 <= d && d <= -40.0) back++;
                }
                body = n * (front < back ? 1.0 : -1.0);
            }
            double bas = face.B0, top = face.B1;
            if (st["wall_height"] == "levels")
            {
                LevelInfo lvl = C2rCore.LevelBelow(levels, midB);
                if (lvl != null)
                {
                    bas = lvl.Elevation;
                    LevelInfo above = C2rCore.LevelAbove(levels, lvl.Elevation);
                    top = above != null ? above.Elevation : Math.Max(top, bas + 2400.0);
                }
            }
            else if (harvest != null)
            {
                double[] probe = WallHeightProbe(harvest, cmid, n, h, length / 2.0, tol, L);
                if (probe != null && probe[1] - probe[0] > top - bas)
                {
                    bas = probe[0];
                    top = probe[1];
                }
            }
            Vec aPt = h * face.A0 + n * face.Off, bPt = h * face.A1 + n * face.Off;
            int stride = Math.Max(1, face.Idx.Count / 700);
            var pts2 = new List<double[]>();
            for (int i = 0; i < face.Idx.Count; i += stride)
            {
                Vec p = Fp[face.Idx[i]];
                pts2.Add(new[] { p.Dot(h) - face.A0, p.Z - bas });
            }
            L(F("fit: wall {0:0} mm long, z {1:0} to {2:0}, thickness {3}, {4} pts", length, bas, top,
                thickness != null && thickness.Value != 0 ? F("{0:0} mm", thickness.Value) : "not scanned", face.Count));
            return new Rec
            {
                Shape = "wall", FaceA = new Vec(aPt.X, aPt.Y, bas), FaceB = new Vec(bPt.X, bPt.Y, bas), Body = body.Value, Thickness = thickness,
                BaseZ = bas, TopZ = top, Length = length, Npts = face.Count, Rms = PlaneRms(Fp, face), BothFaces = foundInSelection,
                Preview = new Preview
                {
                    Pts = pts2,
                    Shapes = new List<List<double[]>> { new List<double[]> { new[] { 0.0, 0.0 }, new[] { length, 0.0 }, new[] { length, top - bas }, new[] { 0.0, top - bas } } },
                    Caption = "Wall face seen square on",
                },
            };
        }

        private static double PlaneRms(List<Vec> Fp, Patch patch)
        {
            double se = 0;
            foreach (int i in patch.Idx)
            {
                double e = Fp[i].Dot(patch.N) - patch.Off;
                se += e * e;
            }
            return Math.Sqrt(se / Math.Max(1, patch.Idx.Count));
        }

        // =====================================================================
        // floors and ceilings
        // =====================================================================

        /// <summary>pick: null, floor or ceiling - which level surface to take when the selection holds more than one; want fixes what it is called.</summary>
        public static Rec BestSlab(Ctx ctx, Planes planes, Region region, ViewInfo view, IList<LevelInfo> levels, C2rSettings st, string want = null,
            bool strict = false, Action<string> log = null, string pick = null)
        {
            Action<string> L = log ?? (m => { });
            List<Vec> Fp = ctx.F;
            if (pick == null) pick = want;
            List<Patch> hp = planes.H.Where(p => p.Count >= 30).ToList();
            if (strict) hp = hp.Where(p => p.W >= 1000.0).ToList();
            if (hp.Count == 0) return null;
            int topCount = hp.Max(p => p.Count);
            List<Patch> strong = hp.Where(p => p.Count >= 0.35 * topCount).ToList();
            Patch patch;
            if (pick == "floor") patch = strong.First(p => p.Off == strong.Min(q => q.Off));
            else if (pick == "ceiling") patch = strong.First(p => p.Off == strong.Max(q => q.Off));
            else patch = hp.First(p => p.Area == hp.Max(q => q.Area));
            double z0 = patch.Off;
            double cell = st.Num("slab_cell_mm");
            List<Vec> pts = patch.Idx.Select(i => Fp[i]).ToList();
            if (pts.Count < 30) return null;
            double ox = patch.C.X, oy = patch.C.Y;
            for (int attempt = 0; attempt < 3; attempt++)   // coarsen the grid until a full cell holds enough points to judge
            {
                var counts0 = new Dictionary<Cell, int>();
                foreach (Vec p in pts)
                {
                    var k = new Cell((int)Math.Floor((p.X - ox) / cell), (int)Math.Floor((p.Y - oy) / cell));
                    int c;
                    counts0.TryGetValue(k, out c);
                    counts0[k] = c + 1;
                }
                double typical0 = Pct(counts0.Values.Select(v => (double)v), 0.5);
                if (typical0 >= 8) break;
                cell = Math.Ceiling(cell * Math.Sqrt(8.0 / Math.Max(typical0, 1.0)) / 50.0) * 50.0;
            }
            double cellF = cell;
            Func<double, double[], Tuple<HashSet<Cell>, double[]>> build = (ang, phase) =>
            {
                // a cell belongs to the slab when it is about as full as the rest, so an edge falls on the same grid line all the way along.
                // The grid is slid to where fewest cells are half full.
                double ca = Math.Cos(ang), sa = Math.Sin(ang);
                List<double[]> uv = pts.Select(p => new[] { (p.X - ox) * ca + (p.Y - oy) * sa, -(p.X - ox) * sa + (p.Y - oy) * ca }).ToList();
                var phases = phase != null ? new List<double[]> { phase } : (from a in Enumerable.Range(0, 3) from b in Enumerable.Range(0, 3) select new[] { a / 3.0, b / 3.0 }).ToList();
                Tuple<int, double[], Dictionary<Cell, int>, double> bestPh = null;
                foreach (double[] ph in phases)
                {
                    var counts = new Dictionary<Cell, int>();
                    foreach (double[] q in uv)
                    {
                        var k = new Cell((int)Math.Floor(q[0] / cellF - ph[0]), (int)Math.Floor(q[1] / cellF - ph[1]));
                        int c;
                        counts.TryGetValue(k, out c);
                        counts[k] = c + 1;
                    }
                    double typical = Pct(counts.Values.Select(v => (double)v), 0.5);
                    int unsure = counts.Values.Count(c => 0.3 * typical <= c && c < 0.7 * typical);
                    if (bestPh == null || unsure < bestPh.Item1) bestPh = Tuple.Create(unsure, ph, counts, typical);
                }
                var cellsSet = new HashSet<Cell>(bestPh.Item3.Where(kv => kv.Value >= 0.5 * bestPh.Item4).Select(kv => kv.Key));
                cellsSet = C2rCore.Erode(C2rCore.Dilate(cellsSet, 1), 1);
                Cell? seed = C2rCore.NearestCell(cellsSet, new Cell(0, 0), 6);
                if (seed == null) return Tuple.Create(new HashSet<Cell>(), bestPh.Item2);
                return Tuple.Create(C2rCore.Flood4(cellsSet, seed.Value), bestPh.Item2);
            };
            HashSet<Cell> comp = build(0.0, new[] { 0.0, 0.0 }).Item1;
            if (comp.Count == 0) return null;
            C2rCore.RectResult rr = C2rCore.MinAreaRect(comp.Select(c => new[] { (c.I + 0.5) * cellF, (c.J + 0.5) * cellF }).ToList());
            double angle = rr.Angle;
            Tuple<HashSet<Cell>, double[]> built = build(angle, null);
            comp = built.Item1;
            double[] phs = built.Item2;
            if (comp.Count == 0) return null;
            comp = C2rCore.RemovePinches(C2rCore.FillHoles(comp));
            List<Cell> outline = C2rCore.GridOutline(comp);
            if (outline.Count < 4) return null;
            double cA = Math.Cos(angle), sA = Math.Sin(angle);
            Func<int, int, double[]> world = (i, j) =>
            {
                double u = (i + phs[0]) * cellF, v = (j + phs[1]) * cellF;
                return new[] { ox + u * cA - v * sA, oy + u * sA + v * cA };
            };
            List<double[]> loop = outline.Select(c => world(c.I, c.J)).ToList();
            int i0 = comp.Min(c => c.I), i1 = comp.Max(c => c.I) + 1, j0 = comp.Min(c => c.J), j1 = comp.Max(c => c.J) + 1;
            var rectLoop = new List<double[]> { world(i0, j0), world(i1, j0), world(i1, j1), world(i0, j1) };
            string which;
            if (want == "floor" || want == "ceiling")
            {
                which = want;
            }
            else
            {
                int above = Fp.Count(p => 60.0 < p.Z - z0 && p.Z - z0 < 600.0);
                int below = Fp.Count(p => 60.0 < z0 - p.Z && z0 - p.Z < 600.0);
                LevelInfo lvl = C2rCore.LevelBelow(levels, z0 + 50.0);
                bool nearLevel = lvl != null && Math.Abs(z0 - lvl.Elevation) < 600.0;
                if (above > 1.5 * below + 20) which = "floor";
                else if (below > 1.5 * above + 20) which = "ceiling";
                else which = nearLevel ? "floor" : "ceiling";
            }
            double area = Math.Abs(C2rCore.PolygonArea(loop)) / 1e6;
            L(F("fit: {0} at z {1:0}, {2} corners, {3:0.0} m2, {4} pts, {5:0} mm grid", which, z0, loop.Count, area, pts.Count, cellF));
            return new Rec
            {
                Shape = "slab", Which = which, Z = z0, Loop = loop, RectLoop = rectLoop, AreaM2 = area, Npts = pts.Count, Rms = PlaneRms(Fp, patch),
                Preview = new Preview
                {
                    Pts = comp.Take(900).Select(c => new[] { (c.I + 0.5) * cellF, (c.J + 0.5) * cellF }).ToList(),
                    Shapes = new List<List<double[]>> { outline.Select(c => new[] { c.I * cellF, c.J * cellF }).ToList() },
                    Caption = "Slab outline in plan",
                },
            };
        }

        // =====================================================================
        // the whole selection
        // =====================================================================

        private static readonly Dictionary<string, string> NotFound = new Dictionary<string, string>
        {
            { "pipe", "No pipe found in the selection" }, { "conduit", "No conduit found in the selection" },
            { "duct", "No duct found in the selection" }, { "tray", "No cable tray found in the selection" },
            { "beam", "No beam found in the selection" }, { "column", "No column found in the selection" },
            { "wall", "No wall face found in the selection" }, { "floor", "No floor found in the selection" },
            { "ceiling", "No ceiling found in the selection" },
        };

        private const string Hint = " - draw the box round one stretch of it with a little room either side";

        private static bool RunOk(Fit fit, int N, bool strict)
        {
            if (fit == null) return false;
            double length = fit.Xb - fit.Xa;
            if (fit.Mode == "round")
            {
                if (!strict) return true;
                return fit.Cov >= 100.0 && length >= 1.5 * fit.Size && fit.Count >= Math.Max(30, 0.03 * N);
            }
            if (fit.Sheet) return false;
            if (!strict) return true;
            return (fit.NFaces >= 2 || length >= 2.0 * fit.Size) && fit.Count >= Math.Max(40, 0.04 * N);
        }

        private sealed class Scored
        {
            public double Rank, Score;
            public Rec Rec;
        }

        /// <summary>
        /// What the selected points are. kind is auto or one of the kind keys. Returns records, likeliest first; raises
        /// RecogniseError with a message for the status line when nothing fits.
        /// </summary>
        public static List<Rec> FitSelection(List<Vec> pts, Region region, ViewInfo view0, string kind, IList<LevelInfo> levels, C2rSettings st,
            IList<double> widths = null, Func<Region, double, List<Vec>> harvest = null, bool follow = false, Action<string> log = null, bool square = false)
        {
            Action<string> L = log ?? (m => { });
            if (pts.Count < 30) throw new RecogniseError("Only " + pts.Count + " scan points in the selection - is the cloud visible there?");
            ViewInfo view = view0.Copy();
            view.Dir = C2rCore.SightLine(region, view0);
            bool squaring = square && C2rCore.ViewIsSquare(view);
            if (square && !squaring)
                L("fit: this view is " + (view.Perspective ? "a perspective" : "looking at an angle") + " - runs are placed as measured, not squared to it");
            Ctx ctx = Prepare(pts, st, L);
            int N = ctx.F.Count;
            Planes planes = FindPlanes(ctx, view, L);
            bool auto = kind == "auto";
            var scored = new List<Scored>();
            var modes = new List<string>();
            if (auto || kind == "pipe" || kind == "conduit" || kind == "duct") modes.Add("round");
            if (auto || kind == "duct" || kind == "tray" || kind == "beam" || kind == "column") modes.Add("rect");
            if (modes.Count > 0)
            {
                string want = kind == "column" ? "vertical" : (kind == "beam" || kind == "tray") ? "horizontal" : null;
                Dictionary<string, Fit> fits = BestRuns(ctx, planes, region, view, modes, st, want, L);
                Fit fit;
                fits.TryGetValue("round", out fit);
                if (RunOk(fit, N, auto)) scored.Add(new Scored { Rank = fit.OffCentre < 0.6 ? 100.0 : 70.0, Score = fit.Score, Rec = RunRecord(fit, st) });
                fits.TryGetValue("rect", out fit);
                if (RunOk(fit, N, auto))
                {
                    bool central = fit.OffCentre < 0.6;
                    double rank;
                    if (fit.KeptSurfaces || fit.Hugs || (fit.NFaces <= 2 && Math.Min(fit.W, fit.H) > 800.0)) rank = 50.0;   // could be the surfaces crossing the selection
                    else if (fit.NFaces >= 2) rank = central ? 90.0 : 55.0;
                    else rank = central ? 60.0 : 50.0;
                    scored.Add(new Scored { Rank = rank, Score = fit.Score, Rec = RunRecord(fit, st) });
                }
            }
            if (auto || kind == "wall")
            {
                Rec rec = BestWall(ctx, planes, region, view, levels, st, widths, harvest, auto, L);
                if (rec != null) scored.Add(new Scored { Rank = rec.BothFaces ? 80.0 : 68.0, Score = rec.Npts, Rec = rec });
            }
            if (auto)
            {
                Rec rec = BestSlab(ctx, planes, region, view, levels, st, null, true, L);
                if (rec != null)
                {
                    scored.Add(new Scored { Rank = 64.0, Score = rec.Npts, Rec = rec });
                    foreach (string pk in new[] { "floor", "ceiling" })
                    {
                        Rec other = BestSlab(ctx, planes, region, view, levels, st, null, true, null, pk);
                        if (other != null && Math.Abs(other.Z - rec.Z) > 300.0 && !scored.Any(sc => sc.Rec.Shape == "slab" && Math.Abs(sc.Rec.Z - other.Z) < 300.0))
                            scored.Add(new Scored { Rank = 62.0, Score = other.Npts, Rec = other });
                    }
                }
            }
            else if (kind == "floor" || kind == "ceiling")
            {
                Rec rec = BestSlab(ctx, planes, region, view, levels, st, kind, false, L);
                if (rec != null) scored.Add(new Scored { Rank = 64.0, Score = rec.Npts, Rec = rec });
            }
            if (!auto && kind == "duct" && scored.Count > 1)
            {
                scored = scored.OrderBy(sc => -sc.Score).ToList();   // round or rectangular: whichever holds more points
                double top = scored[0].Score;
                scored = scored.Where(sc => sc.Score >= 0.5 * top).ToList();
            }
            else
            {
                scored = scored.OrderBy(sc => -sc.Rank).ThenBy(sc => -sc.Score).ToList();
                if (auto)
                {
                    foreach (Scored sc in scored)
                        if (sc.Rank < 60.0) L("fit: " + C2rCore.Describe(sc.Rec) + " set aside on Auto - it could be the surfaces crossing the box");
                    scored = scored.Where(sc => sc.Rank >= 60.0).ToList();   // Auto answers only when it is fairly sure
                }
            }
            double limit = st.Num("max_rms_mm");
            var recs = new List<Rec>();
            double? worst = null;
            foreach (Scored sc in scored)
            {
                Rec rec = sc.Rec;
                if ((rec.Shape == "round" || rec.Shape == "rect") && harvest != null)
                {
                    if (ctx.Sp > 1.6 * st.Num("spacing_mm")) rec = SharpenRun(rec, harvest, region, view, st, L);
                }
                if (rec.Shape == "round" || rec.Shape == "rect")
                {
                    if (squaring) rec = SquareRun(rec, view, st, L);
                    if (follow && harvest != null) rec = FollowRun(rec, harvest, st, L);
                }
                if (rec.Rms > limit)
                {
                    worst = rec.Rms;
                    L(F("fit: {0} set aside, fit error {1:0.0} mm is over the {2:0} mm limit", rec.Shape, rec.Rms, limit));
                    continue;
                }
                rec.SelPts = pts.Count;
                recs.Add(rec);
            }
            if (recs.Count > 0) return recs;
            if (worst != null)
                throw new RecogniseError(F("Fit error {0:0} mm is over the {1:0} mm limit - select a cleaner stretch, or raise the limit in Settings", worst.Value, limit));
            if (auto) throw new RecogniseError("Nothing recognisable in the selection (" + pts.Count + " points)" + Hint + ", or say what it is");
            string nf;
            if (!NotFound.TryGetValue(kind, out nf)) nf = "Nothing found";
            throw new RecogniseError(nf + " (" + pts.Count + " points)" + Hint);
        }

        /// <summary>Every way the records could be placed, best first; each candidate carries the record it came from.</summary>
        public static List<Candidate> Rank(List<Rec> recs, Catalogue cat, Opts opts, C2rSettings st)
        {
            var output = new List<Candidate>();
            for (int i = 0; i < recs.Count; i++)
            {
                foreach (Candidate c in C2rCore.Candidates(recs[i], cat, opts, st))
                {
                    c.Rec = recs[i];
                    c.OrderRec = i;
                    output.Add(c);
                }
            }
            return output.OrderBy(c => c.OrderRec).ThenBy(c => c.Score).ToList();
        }
    }
}
