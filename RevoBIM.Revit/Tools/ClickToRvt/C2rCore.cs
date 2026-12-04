using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RevoBIM.Tools.ClickToRvt
{
    /// <summary>A 3D vector in millimetres (model coordinates). v_unit of a zero vector is the zero vector, as in c2r_core.</summary>
    public struct Vec : IEquatable<Vec>
    {
        public readonly double X, Y, Z;

        public Vec(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double this[int i] => i == 0 ? X : (i == 1 ? Y : Z);

        public static Vec operator +(Vec a, Vec b) => new Vec(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec operator -(Vec a, Vec b) => new Vec(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec operator *(Vec a, double s) => new Vec(a.X * s, a.Y * s, a.Z * s);
        public static Vec operator -(Vec a) => new Vec(-a.X, -a.Y, -a.Z);

        public double Dot(Vec b) => X * b.X + Y * b.Y + Z * b.Z;
        public Vec Cross(Vec b) => new Vec(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
        public double Len() => Math.Sqrt(Dot(this));

        public Vec Unit()
        {
            double n = Len();
            if (n < 1e-12) return new Vec(0, 0, 0);
            return new Vec(X / n, Y / n, Z / n);
        }

        public double Dist(Vec b) => (this - b).Len();

        public bool Equals(Vec o) => X == o.X && Y == o.Y && Z == o.Z;
        public override bool Equals(object obj) => obj is Vec && Equals((Vec)obj);
        public override int GetHashCode() => X.GetHashCode() ^ (Y.GetHashCode() * 397) ^ (Z.GetHashCode() * 7919);

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:0}, {1:0}, {2:0})", X, Y, Z);
        }

        public string Dir()
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:0.###}, {1:0.###}, {2:0.###})", X, Y, Z);
        }
    }

    /// <summary>A plane as (normal, origin); the normal points to the side that is kept.</summary>
    public struct NPlane
    {
        public readonly Vec N, O;

        public NPlane(Vec n, Vec o)
        {
            N = n;
            O = o;
        }
    }

    /// <summary>An oriented box, optionally cut down by extra planes; in a perspective view a pyramid from the eye.</summary>
    public sealed class Region
    {
        public Vec C;
        public Vec[] Ax;
        public double[] H;
        public List<NPlane> Extra = new List<NPlane>();
        /// <summary>Perspective only: the eye, the side tangents (left, right, bottom, top), depths (near, far) and the view's own limits.</summary>
        public Vec? Eye;
        public double[] Tan;
        public double[] Depth;
        public List<NPlane> Limits = new List<NPlane>();
    }

    /// <summary>Raised with a message the status line can show as it is.</summary>
    public sealed class RecogniseError : Exception
    {
        public RecogniseError(string message) : base(message)
        {
        }
    }

    /// <summary>The cloud answered in a way the tool cannot place in the model.</summary>
    public sealed class CloudError : Exception
    {
        public CloudError(string message) : base(message)
        {
        }
    }

    /// <summary>A cell of a 2D occupancy grid.</summary>
    public struct Cell : IEquatable<Cell>, IComparable<Cell>
    {
        public readonly int I, J;

        public Cell(int i, int j)
        {
            I = i;
            J = j;
        }

        public bool Equals(Cell o) => I == o.I && J == o.J;
        public override bool Equals(object obj) => obj is Cell && Equals((Cell)obj);
        public override int GetHashCode() => I * 73856093 ^ J * 19349663;
        public int CompareTo(Cell o) => I != o.I ? I.CompareTo(o.I) : J.CompareTo(o.J);
        public override string ToString() => "(" + I + ", " + J + ")";
    }

    /// <summary>Spatial hash for radius searches.</summary>
    public sealed class Grid
    {
        public readonly List<Vec> Pts;
        public readonly double CellSize;
        private readonly double inv;
        private readonly Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>();

        public Grid(List<Vec> pts, double cell)
        {
            Pts = pts;
            CellSize = cell;
            inv = 1.0 / cell;
            for (int i = 0; i < pts.Count; i++)
            {
                long k = Key(pts[i]);
                List<int> lst;
                if (!cells.TryGetValue(k, out lst)) cells[k] = lst = new List<int>();
                lst.Add(i);
            }
        }

        private static long Pack(int x, int y, int z)
        {
            return ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF);
        }

        private void KeyOf(Vec p, out int x, out int y, out int z)
        {
            x = (int)Math.Floor(p.X * inv);
            y = (int)Math.Floor(p.Y * inv);
            z = (int)Math.Floor(p.Z * inv);
        }

        private long Key(Vec p)
        {
            int x, y, z;
            KeyOf(p, out x, out y, out z);
            return Pack(x, y, z);
        }

        public List<int> Near(Vec p, double r)
        {
            double rr = r * r;
            int n = (int)Math.Ceiling(r * inv);
            int kx, ky, kz;
            KeyOf(p, out kx, out ky, out kz);
            var output = new List<int>();
            for (int dx = -n; dx <= n; dx++)
            for (int dy = -n; dy <= n; dy++)
            for (int dz = -n; dz <= n; dz++)
            {
                List<int> lst;
                if (!cells.TryGetValue(Pack(kx + dx, ky + dy, kz + dz), out lst)) continue;
                foreach (int i in lst)
                {
                    Vec q = Pts[i];
                    double ex = q.X - p.X, ey = q.Y - p.Y, ez = q.Z - p.Z;
                    if (ex * ex + ey * ey + ez * ez <= rr) output.Add(i);
                }
            }
            return output;
        }

        public int? Nearest(Vec p, double r)
        {
            int? best = null;
            double bd = double.MaxValue;
            foreach (int i in Near(p, r))
            {
                double d = Pts[i].Dist(p);
                if (best == null || d < bd)
                {
                    bd = d;
                    best = i;
                }
            }
            return best;
        }
    }

    /// <summary>
    /// Click to RVT Element - the pure part: vectors, shape fitting, regions of space, the mapping from a point cloud's own
    /// coordinates to the model, sizing and type snapping, settings. No Revit API. Port of c2r_core.py.
    /// All lengths are millimetres; points are model (internal) coordinates converted to mm.
    /// </summary>
    public static partial class C2rCore
    {
        public const double MmPerFt = 304.8;
        public static readonly Vec ZUp = new Vec(0, 0, 1);

        // =====================================================================
        // kinds
        // =====================================================================

        /// <summary>key, label, group, glyph (16 x 16 stroked path).</summary>
        public static readonly string[][] Kinds =
        {
            new[] { "pipe", "Pipe", "MEP", "M2,6 L14,6 M2,10 L14,10 M2,6 L2,10 M14,6 L14,10" },
            new[] { "duct", "Duct", "MEP", "M2,4 L14,4 L14,12 L2,12 Z" },
            new[] { "tray", "Cable tray", "MEP", "M2,5 L2,11 L14,11 L14,5" },
            new[] { "conduit", "Conduit", "MEP", "M2,8 L14,8 M2,6 L2,10 M14,6 L14,10" },
            new[] { "wall", "Wall", "Architecture", "M3,2 L13,2 L13,14 L3,14 Z M3,6 L13,6 M3,10 L13,10" },
            new[] { "floor", "Floor", "Architecture", "M1,11 L15,11 L15,14 L1,14 Z" },
            new[] { "ceiling", "Ceiling", "Architecture", "M1,2 L15,2 L15,5 L1,5 Z" },
            new[] { "column", "Column", "Structure", "M5,1 L11,1 L11,15 L5,15 Z" },
            new[] { "beam", "Beam", "Structure", "M1,5 L15,5 L15,11 L1,11 Z M1,8 L15,8" },
        };

        public static readonly List<string> KindKeys = Kinds.Select(k => k[0]).ToList();

        public static string KindLabel(string key)
        {
            foreach (string[] k in Kinds)
                if (k[0] == key) return k[1];
            return key;
        }

        public static readonly Dictionary<string, string> GroupAccent = new Dictionary<string, string>
        {
            { "MEP", "Blue" }, { "Architecture", "Orange" }, { "Structure", "GreenGlyph" },
        };

        // =====================================================================
        // linear algebra
        // =====================================================================

        /// <summary>Eigen decomposition of a symmetric 3x3 (cyclic Jacobi). Values and vectors sorted by value, largest first.</summary>
        public static void EigSym3(double[,] m, out double[] values, out Vec[] vectors)
        {
            var a = (double[,])m.Clone();
            var v = new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            int[][] pairs = { new[] { 0, 1 }, new[] { 0, 2 }, new[] { 1, 2 } };
            for (int sweep = 0; sweep < 60; sweep++)
            {
                double off = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
                double scale = Math.Abs(a[0, 0]) + Math.Abs(a[1, 1]) + Math.Abs(a[2, 2]) + 1e-300;
                if (off <= 1e-14 * scale) break;
                foreach (int[] pq in pairs)
                {
                    int p = pq[0], q = pq[1];
                    double apq = a[p, q];
                    if (Math.Abs(apq) < 1e-300) continue;
                    double theta = (a[q, q] - a[p, p]) / (2.0 * apq);
                    double sign = theta >= 0 ? 1.0 : -1.0;
                    double t = sign / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1.0));
                    double c = 1.0 / Math.Sqrt(t * t + 1.0);
                    double s = t * c;
                    for (int k = 0; k < 3; k++)
                    {
                        double akp = a[k, p], akq = a[k, q];
                        a[k, p] = c * akp - s * akq;
                        a[k, q] = s * akp + c * akq;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double apk = a[p, k], aqk = a[q, k];
                        a[p, k] = c * apk - s * aqk;
                        a[q, k] = s * apk + c * aqk;
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        double vkp = v[k, p], vkq = v[k, q];
                        v[k, p] = c * vkp - s * vkq;
                        v[k, q] = s * vkp + c * vkq;
                    }
                }
            }
            double[] vals = { a[0, 0], a[1, 1], a[2, 2] };
            Vec[] vecs = { new Vec(v[0, 0], v[1, 0], v[2, 0]), new Vec(v[0, 1], v[1, 1], v[2, 1]), new Vec(v[0, 2], v[1, 2], v[2, 2]) };
            int[] order = new[] { 0, 1, 2 }.OrderBy(i => -vals[i]).ToArray();
            values = order.Select(i => vals[i]).ToArray();
            vectors = order.Select(i => vecs[i].Unit()).ToArray();
        }

        /// <summary>Gaussian elimination with partial pivoting; null when singular.</summary>
        public static double[] Solve3(double[,] A, double[] b)
        {
            var m = new double[3, 4];
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++) m[r, c] = A[r, c];
                m[r, 3] = b[r];
            }
            for (int col = 0; col < 3; col++)
            {
                int piv = col;
                for (int r = col; r < 3; r++)
                    if (Math.Abs(m[r, col]) > Math.Abs(m[piv, col])) piv = r;
                if (Math.Abs(m[piv, col]) < 1e-14) return null;
                for (int c = 0; c < 4; c++)
                {
                    double tmp = m[col, c];
                    m[col, c] = m[piv, c];
                    m[piv, c] = tmp;
                }
                for (int r = 0; r < 3; r++)
                {
                    if (r == col) continue;
                    double f = m[r, col] / m[col, col];
                    for (int c = col; c < 4; c++) m[r, c] -= f * m[col, c];
                }
            }
            return new[] { m[0, 3] / m[0, 0], m[1, 3] / m[1, 1], m[2, 3] / m[2, 2] };
        }

        public static Vec Mean3(IList<Vec> pts)
        {
            double sx = 0, sy = 0, sz = 0;
            foreach (Vec p in pts)
            {
                sx += p.X;
                sy += p.Y;
                sz += p.Z;
            }
            double n = pts.Count;
            return new Vec(sx / n, sy / n, sz / n);
        }

        /// <summary>Mean, values and vectors of a point set, largest variance first.</summary>
        public static Vec Pca(IList<Vec> pts, out double[] values, out Vec[] vectors)
        {
            Vec m = Mean3(pts);
            double xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
            foreach (Vec p in pts)
            {
                double dx = p.X - m.X, dy = p.Y - m.Y, dz = p.Z - m.Z;
                xx += dx * dx;
                xy += dx * dy;
                xz += dx * dz;
                yy += dy * dy;
                yz += dy * dz;
                zz += dz * dz;
            }
            double n = pts.Count;
            EigSym3(new[,] { { xx / n, xy / n, xz / n }, { xy / n, yy / n, yz / n }, { xz / n, yz / n, zz / n } }, out values, out vectors);
            return m;
        }

        /// <summary>q in 0..1 on an unsorted list.</summary>
        public static double Percentile(IEnumerable<double> values, double q)
        {
            List<double> s = values.ToList();
            if (s.Count == 0) return 0.0;
            s.Sort();
            if (s.Count == 1) return s[0];
            double x = q * (s.Count - 1);
            int i = (int)Math.Floor(x);
            if (i >= s.Count - 1) return s[s.Count - 1];
            double f = x - i;
            return s[i] * (1.0 - f) + s[i + 1] * f;
        }

        // =====================================================================
        // oriented boxes
        // =====================================================================

        public static Region MakeBox(Vec centre, IList<Vec> axes, double[] half, IEnumerable<NPlane> extra = null)
        {
            return new Region
            {
                C = centre,
                Ax = axes.Select(a => a.Unit()).ToArray(),
                H = (double[])half.Clone(),
                Extra = extra == null ? new List<NPlane>() : extra.ToList(),
            };
        }

        public static Region Aabb(Vec centre, double[] half)
        {
            return MakeBox(centre, new[] { new Vec(1, 0, 0), new Vec(0, 1, 0), new Vec(0, 0, 1) }, half);
        }

        public static Vec ToLocal(Region box, Vec p)
        {
            Vec d = p - box.C;
            return new Vec(d.Dot(box.Ax[0]), d.Dot(box.Ax[1]), d.Dot(box.Ax[2]));
        }

        public static bool InBox(Region box, Vec p, double pad = 0.0)
        {
            Vec loc = ToLocal(box, p);
            if (!(Math.Abs(loc.X) <= box.H[0] + pad && Math.Abs(loc.Y) <= box.H[1] + pad && Math.Abs(loc.Z) <= box.H[2] + pad)) return false;
            foreach (NPlane pl in box.Extra)
                if ((p - pl.O).Dot(pl.N) < -pad) return false;
            return true;
        }

        /// <summary>Planes with normals pointing into the region: the six faces of the box, then any extra planes.</summary>
        public static List<NPlane> BoxPlanes(Region box)
        {
            var output = new List<NPlane>();
            for (int k = 0; k < 3; k++)
            {
                Vec a = box.Ax[k];
                double h = box.H[k];
                output.Add(new NPlane(a, box.C - a * h));
                output.Add(new NPlane(a * -1.0, box.C + a * h));
            }
            foreach (NPlane pl in box.Extra) output.Add(new NPlane(pl.N.Unit(), pl.O));
            return output;
        }

        /// <summary>
        /// How far inside the region p is: the distance to the nearest face (negative outside). Faces square to skip are left out.
        /// With along, only the faces a line through p in that direction would run into count, measured along it.
        /// </summary>
        public static double InsideDistance(Region box, Vec p, Vec? skip = null, double skipCos = 0.7, Vec? along = null)
        {
            double? best = null;
            foreach (NPlane pl in BoxPlanes(box))
            {
                if (skip != null && Math.Abs(pl.N.Dot(skip.Value)) > skipCos) continue;
                double d = (p - pl.O).Dot(pl.N);
                if (along != null)
                {
                    double c = Math.Abs(pl.N.Dot(along.Value));
                    if (c < 0.5) continue;
                    d = d / c;
                }
                if (best == null || d < best.Value) best = d;
            }
            return best ?? 1e9;
        }

        /// <summary>The region behind a rectangle dragged on the screen: corners a and b, the view's right / up / into directions, depth d0..d1.</summary>
        public static Region FenceRegion(Vec a, Vec b, Vec right, Vec up, Vec into, double d0, double d1, IEnumerable<NPlane> extra = null)
        {
            double r0 = Math.Min(a.Dot(right), b.Dot(right)), r1 = Math.Max(a.Dot(right), b.Dot(right));
            double u0 = Math.Min(a.Dot(up), b.Dot(up)), u1 = Math.Max(a.Dot(up), b.Dot(up));
            Vec centre = right * ((r0 + r1) / 2.0) + up * ((u0 + u1) / 2.0) + into * ((d0 + d1) / 2.0);
            return MakeBox(centre, new[] { right, up, into }, new[] { (r1 - r0) / 2.0, (u1 - u0) / 2.0, (d1 - d0) / 2.0 }, extra);
        }

        /// <summary>The pyramid from the eye through the rectangle's corners a and b, between two depths (perspective views).</summary>
        public static Region FrustumRegion(Vec eye, Vec a, Vec b, Vec right, Vec up, Vec fwd, double near, double far, IEnumerable<NPlane> extra = null)
        {
            Func<Vec, double[]> tans = p =>
            {
                Vec d = p - eye;
                double z = d.Dot(fwd);
                if (z <= 1e-6) throw new CloudError("The box could not be read in this perspective view - it came back behind the camera");
                return new[] { d.Dot(right) / z, d.Dot(up) / z };
            };
            double[] ta = tans(a), tb = tans(b);
            return Frustum(eye, new[] { Math.Min(ta[0], tb[0]), Math.Max(ta[0], tb[0]), Math.Min(ta[1], tb[1]), Math.Max(ta[1], tb[1]) },
                right, up, fwd, near, far, extra);
        }

        /// <summary>A pyramid from the eye between two depths, sides given as tangents (left, right, bottom, top).</summary>
        public static Region Frustum(Vec eye, double[] tan, Vec right, Vec up, Vec fwd, double near, double far, IEnumerable<NPlane> extra = null)
        {
            double x0 = tan[0], x1 = tan[1], y0 = tan[2], y1 = tan[3];
            near = Math.Max(near, 1.0);
            far = Math.Max(far, near + 1.0);
            double loX = Math.Min(near * x0, far * x0), hiX = Math.Max(near * x1, far * x1);
            double loY = Math.Min(near * y0, far * y0), hiY = Math.Max(near * y1, far * y1);
            Vec centre = eye + (fwd * ((near + far) / 2.0) + (right * ((loX + hiX) / 2.0) + up * ((loY + hiY) / 2.0)));
            List<NPlane> limits = extra == null ? new List<NPlane>() : extra.ToList();
            var sides = new List<NPlane>
            {
                new NPlane((right - fwd * x0).Unit(), eye), new NPlane((fwd * x1 - right).Unit(), eye),
                new NPlane((up - fwd * y0).Unit(), eye), new NPlane((fwd * y1 - up).Unit(), eye),
            };
            Region box = MakeBox(centre, new[] { right, up, fwd }, new[] { (hiX - loX) / 2.0, (hiY - loY) / 2.0, (far - near) / 2.0 }, sides.Concat(limits));
            box.Eye = eye;
            box.Tan = new[] { x0, x1, y0, y1 };
            box.Depth = new[] { near, far };
            box.Limits = limits;
            return box;
        }

        public const double FocusBin = 100.0;    // mm of depth per step when looking for what is nearest
        public const double FocusGap = 400.0;    // this much empty depth behind it ends what was selected
        public const double FocusShare = 0.05;   // of the fullest step, as seen from the eye, to count as something

        /// <summary>
        /// In a perspective view what was meant is the nearest thing of any substance and whatever carries on behind it without
        /// a gap. (near, far) from the eye, or null when there is nothing to go on.
        /// </summary>
        public static double[] FocusDepth(IList<Vec> pts, Region region)
        {
            Vec eye = region.Eye.Value;
            Vec fwd = region.Ax[2];
            double near = region.Depth[0], far = region.Depth[1];
            var bins = new Dictionary<long, double>();
            foreach (Vec p in pts)
            {
                double z = (p - eye).Dot(fwd);
                if (z < 1.0) continue;
                long k = (long)Math.Floor(z / FocusBin);
                double w;
                bins.TryGetValue(k, out w);
                bins[k] = w + 1.0e6 / (z * z);   // the same thing twice as far away shows a quarter the size
            }
            if (bins.Count == 0) return null;
            double peak = bins.Values.Max();
            List<long> keys = bins.Keys.OrderBy(k => k).ToList();
            long start = keys.First(k => bins[k] >= FocusShare * peak);
            long gap = (long)Math.Ceiling(FocusGap / FocusBin);
            long end = start;
            for (long k = start + 1; k <= keys[keys.Count - 1]; k++)
            {
                double w;
                bins.TryGetValue(k, out w);
                if (w >= 0.2 * FocusShare * peak) end = k;
                else if (k - end >= gap) break;
            }
            return new[] { Math.Max(near, start * FocusBin - 150.0), Math.Min(far, (end + 1) * FocusBin + 150.0) };
        }

        /// <summary>
        /// Read the points a box selects. fence(region, spacing) gives points and the spacing used. A perspective box is probed
        /// coarsely first to find what is nearest, then read properly over that depth alone.
        /// </summary>
        public static List<Vec> ReadSelection(Func<Region, double, Tuple<List<Vec>, double>> fence, ref Region region, double spacingMm,
            out double spacingUsed, Action<string> log = null)
        {
            Action<string> L = log ?? (m => { });
            if (region.Eye != null)
            {
                List<Vec> probe = fence(region, Math.Max(40.0, spacingMm)).Item1;
                double[] focus = FocusDepth(probe, region);
                if (focus != null)
                {
                    L(string.Format(CultureInfo.InvariantCulture,
                        "selection: {0} points in the whole depth; kept to what is nearest, {1:0} to {2:0} mm from the eye (the cloud runs on to {3:0})",
                        probe.Count, focus[0], focus[1], region.Depth[1]));
                    region = Refocus(region, focus[0], focus[1]);
                }
            }
            Tuple<List<Vec>, double> got = fence(region, spacingMm);
            spacingUsed = got.Item2;
            return got.Item1;
        }

        /// <summary>The same pyramid cut down to a depth range.</summary>
        public static Region Refocus(Region region, double near, double far)
        {
            return Frustum(region.Eye.Value, region.Tan, region.Ax[0], region.Ax[1], region.Ax[2], near, far, region.Limits);
        }

        /// <summary>Where p sits across the selection as seen on the screen: 0 in the middle of the box, 1 at its edge.</summary>
        public static double OffCentre(Region region, Vec p)
        {
            Vec[] ax = region.Ax;
            if (region.Eye == null)
            {
                Vec loc = ToLocal(region, p);
                return Math.Min(1.0, Math.Max(Math.Abs(loc.X) / Math.Max(region.H[0], 1.0), Math.Abs(loc.Y) / Math.Max(region.H[1], 1.0)));
            }
            Vec d = p - region.Eye.Value;
            double z = d.Dot(ax[2]);
            if (z <= 1e-6) return 1.0;
            double x0 = region.Tan[0], x1 = region.Tan[1], y0 = region.Tan[2], y1 = region.Tan[3];
            double mx = Math.Abs(d.Dot(ax[0]) / z - (x0 + x1) / 2.0) / Math.Max((x1 - x0) / 2.0, 1e-9);
            double my = Math.Abs(d.Dot(ax[1]) / z - (y0 + y1) / 2.0) / Math.Max((y1 - y0) / 2.0, 1e-9);
            return Math.Min(1.0, Math.Max(mx, my));
        }

        /// <summary>The direction the selection is looked along: the view's own, or in perspective the line from the eye through the box.</summary>
        public static Vec SightLine(Region region, ViewInfo view)
        {
            if (region.Eye == null) return view.Dir;
            double x0 = region.Tan[0], x1 = region.Tan[1], y0 = region.Tan[2], y1 = region.Tan[3];
            Vec[] ax = region.Ax;
            return (ax[2] + (ax[0] * ((x0 + x1) / 2.0) + ax[1] * ((y0 + y1) / 2.0))).Unit();
        }

        /// <summary>A view an element can sensibly be kept square to: looking straight down, up or dead level, and not a perspective.</summary>
        public static bool ViewIsSquare(ViewInfo view)
        {
            if (view.Perspective) return false;
            double dz = Math.Abs(view.Dir.Z);
            return dz > Math.Cos(2.0 * Math.PI / 180.0) || dz < Math.Sin(2.0 * Math.PI / 180.0);
        }

        /// <summary>
        /// After a selection, wait for the next one? Only when the last one placed something or missed in a way another box can
        /// fix - and never when the answer came back at once.
        /// </summary>
        public static bool ShouldRearm(RunResult res, bool keepSelecting, bool stopped, double seconds)
        {
            if (!keepSelecting || stopped || res.Cancelled) return false;
            if (!string.IsNullOrEmpty(res.Error)) return res.Retry && seconds >= 0.6;
            return res.Placed != null;
        }

        public static List<Vec> BoxCorners(Region box)
        {
            var output = new List<Vec>();
            foreach (double i in new[] { -1.0, 1.0 })
            foreach (double j in new[] { -1.0, 1.0 })
            foreach (double k in new[] { -1.0, 1.0 })
                output.Add(box.C + (box.Ax[0] * (i * box.H[0]) + (box.Ax[1] * (j * box.H[1]) + box.Ax[2] * (k * box.H[2]))));
            return output;
        }

        /// <summary>Axis-aligned (lo, hi) of the box itself (extras ignored).</summary>
        public static void BoxBounds(Region box, out Vec lo, out Vec hi)
        {
            List<Vec> cs = BoxCorners(box);
            lo = new Vec(cs.Min(c => c.X), cs.Min(c => c.Y), cs.Min(c => c.Z));
            hi = new Vec(cs.Max(c => c.X), cs.Max(c => c.Y), cs.Max(c => c.Z));
        }

        public static List<NPlane> FlipPlanes(IEnumerable<NPlane> planes) => planes.Select(p => new NPlane(p.N * -1.0, p.O)).ToList();

        /// <summary>Right-handed (a, s, t). Not vertical: s horizontal, t up; vertical: s follows the hint (a face normal).</summary>
        public static Vec[] FrameForAxis(Vec a, Vec? hint = null)
        {
            a = a.Unit();
            if (Math.Abs(a.Z) < 0.9)
            {
                Vec s0 = ZUp.Cross(a).Unit();
                return new[] { a, s0, a.Cross(s0) };
            }
            Vec h = hint ?? new Vec(1, 0, 0);
            h = h - a * h.Dot(a);
            if (h.Len() < 0.3) h = a.Cross(new Vec(0, 1, 0));
            Vec s = h.Unit();
            return new[] { a, s, a.Cross(s) };
        }

        // =====================================================================
        // point sets
        // =====================================================================

        /// <summary>One point per cell, first come first kept.</summary>
        public static List<Vec> Voxel(IEnumerable<Vec> pts, double cell)
        {
            double inv = 1.0 / cell;
            var seen = new HashSet<Tuple<long, long, long>>();
            var output = new List<Vec>();
            foreach (Vec p in pts)
            {
                var k = Tuple.Create((long)Math.Floor(p.X * inv), (long)Math.Floor(p.Y * inv), (long)Math.Floor(p.Z * inv));
                if (seen.Add(k)) output.Add(p);
            }
            return output;
        }

        /// <summary>Indices in members reachable from seed in hops no longer than gap.</summary>
        public static HashSet<int> Connected(Grid grid, ICollection<int> members, int? seed, double gap)
        {
            var output = new HashSet<int>();
            if (seed == null || !members.Contains(seed.Value)) return output;
            output.Add(seed.Value);
            var stack = new Stack<int>();
            stack.Push(seed.Value);
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                foreach (int j in grid.Near(grid.Pts[i], gap))
                {
                    if (members.Contains(j) && output.Add(j)) stack.Push(j);
                }
            }
            return output;
        }

        public static Vec? NormalAt(Grid grid, Vec p, double r)
        {
            List<int> idx = grid.Near(p, r);
            if (idx.Count < 6) return null;
            double[] vals;
            Vec[] vecs;
            Pca(idx.Select(i => grid.Pts[i]).ToList(), out vals, out vecs);
            return vecs[2];
        }

        // =====================================================================
        // 2D fits
        // =====================================================================

        public sealed class CircleResult
        {
            public double Cx, Cy, R, Rms, Cov;
            public int N;
        }

        public static double[] CircleKasa(IList<double[]> pts2)
        {
            int n = pts2.Count;
            if (n < 3) return null;
            double mx = pts2.Sum(p => p[0]) / n, my = pts2.Sum(p => p[1]) / n;
            double suu = 0, suv = 0, svv = 0, su = 0, sv = 0, b0 = 0, b1 = 0, b2 = 0;
            foreach (double[] p in pts2)
            {
                double u = p[0] - mx, v = p[1] - my, w = u * u + v * v;
                suu += u * u;
                suv += u * v;
                svv += v * v;
                su += u;
                sv += v;
                b0 -= u * w;
                b1 -= v * w;
                b2 -= w;
            }
            double[] sol = Solve3(new[,] { { suu, suv, su }, { suv, svv, sv }, { su, sv, (double)n } }, new[] { b0, b1, b2 });
            if (sol == null) return null;
            double cx = -sol[0] / 2.0, cy = -sol[1] / 2.0;
            double r2 = cx * cx + cy * cy - sol[2];
            if (r2 <= 0) return null;
            return new[] { cx + mx, cy + my, Math.Sqrt(r2) };
        }

        /// <summary>Gauss-Newton on the true distance, from a Kasa start.</summary>
        public static double[] CircleGeometric(IList<double[]> pts2, double[] init, int iters = 10)
        {
            double cx = init[0], cy = init[1], r = init[2];
            for (int it = 0; it < iters; it++)
            {
                var jtj = new double[3, 3];
                var jtr = new double[3];
                foreach (double[] p in pts2)
                {
                    double dx = p[0] - cx, dy = p[1] - cy;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d < 1e-9) continue;
                    double res = d - r;
                    double[] j = { -dx / d, -dy / d, -1.0 };
                    for (int a = 0; a < 3; a++)
                    {
                        jtr[a] += j[a] * res;
                        for (int b = 0; b < 3; b++) jtj[a, b] += j[a] * j[b];
                    }
                }
                double[] step = Solve3(jtj, new[] { -jtr[0], -jtr[1], -jtr[2] });
                if (step == null) break;
                cx += step[0];
                cy += step[1];
                r += step[2];
                if (Math.Abs(step[0]) + Math.Abs(step[1]) + Math.Abs(step[2]) < 1e-4) break;
            }
            return new[] { cx, cy, Math.Abs(r) };
        }

        /// <summary>Degrees of arc the points cover round the centre.</summary>
        public static double ArcCoverage(IList<double[]> pts2, double cx, double cy)
        {
            if (pts2.Count < 3) return 0.0;
            List<double> angs = pts2.Select(p => Math.Atan2(p[1] - cy, p[0] - cx) * 180.0 / Math.PI).OrderBy(x => x).ToList();
            double gap = 360.0 - (angs[angs.Count - 1] - angs[0]);
            for (int i = 1; i < angs.Count; i++)
            {
                double g = angs[i] - angs[i - 1];
                if (g > gap) gap = g;
            }
            return 360.0 - gap;
        }

        /// <summary>Robust circle: Kasa start, geometric refine, trimmed rounds.</summary>
        public static CircleResult CircleFit(IList<double[]> pts2, int trims = 3, double keep = 0.8)
        {
            double[] c = CircleKasa(pts2);
            if (c == null) return null;
            c = CircleGeometric(pts2, c);
            List<double[]> cur = pts2.ToList();
            for (int t = 0; t < trims; t++)
            {
                if (cur.Count < 12) break;
                double cx0 = c[0], cy0 = c[1], r0 = c[2];
                cur = cur.OrderBy(p => Math.Abs(Math.Sqrt((p[0] - cx0) * (p[0] - cx0) + (p[1] - cy0) * (p[1] - cy0)) - r0)).ToList();
                cur = cur.Take(Math.Max(8, (int)(cur.Count * keep))).ToList();
                c = CircleGeometric(cur, c);
            }
            double cx = c[0], cy = c[1], r = c[2];
            double se = 0;
            foreach (double[] p in cur)
            {
                double e = Math.Sqrt((p[0] - cx) * (p[0] - cx) + (p[1] - cy) * (p[1] - cy)) - r;
                se += e * e;
            }
            return new CircleResult
            {
                Cx = cx, Cy = cy, R = r, Rms = Math.Sqrt(se / Math.Max(1, cur.Count)), Cov = ArcCoverage(cur, cx, cy), N = cur.Count,
            };
        }

        public static List<double[]> Hull2(IEnumerable<double[]> pts)
        {
            List<double[]> p = pts.Select(a => Tuple.Create(Math.Round(a[0], 3), Math.Round(a[1], 3))).Distinct()
                                  .OrderBy(t => t.Item1).ThenBy(t => t.Item2).Select(t => new[] { t.Item1, t.Item2 }).ToList();
            if (p.Count < 3) return p;
            Func<double[], double[], double[], double> cr = (o, a, b) => (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
            var lower = new List<double[]>();
            foreach (double[] q in p)
            {
                while (lower.Count >= 2 && cr(lower[lower.Count - 2], lower[lower.Count - 1], q) <= 0) lower.RemoveAt(lower.Count - 1);
                lower.Add(q);
            }
            var upper = new List<double[]>();
            for (int i = p.Count - 1; i >= 0; i--)
            {
                double[] q = p[i];
                while (upper.Count >= 2 && cr(upper[upper.Count - 2], upper[upper.Count - 1], q) <= 0) upper.RemoveAt(upper.Count - 1);
                upper.Add(q);
            }
            lower.RemoveAt(lower.Count - 1);
            upper.RemoveAt(upper.Count - 1);
            return lower.Concat(upper).ToList();
        }

        public sealed class RectResult
        {
            public double Cx, Cy, W, H, Angle;
        }

        /// <summary>Orientation from the hull (rotating calipers), extents from trimmed percentiles.</summary>
        public static RectResult MinAreaRect(IList<double[]> pts2, double trim = 0.01)
        {
            List<double[]> h = Hull2(pts2);
            double bestAng = 0.0;
            if (h.Count >= 3)
            {
                double? best = null;
                for (int i = 0; i < h.Count; i++)
                {
                    double[] p = h[i], q = h[(i + 1) % h.Count];
                    double ang = Math.Atan2(q[1] - p[1], q[0] - p[0]);
                    double c0 = Math.Cos(ang), s0 = Math.Sin(ang);
                    double umin = double.MaxValue, umax = double.MinValue, vmin = double.MaxValue, vmax = double.MinValue;
                    foreach (double[] xy in h)
                    {
                        double u = xy[0] * c0 + xy[1] * s0, v = -xy[0] * s0 + xy[1] * c0;
                        umin = Math.Min(umin, u);
                        umax = Math.Max(umax, u);
                        vmin = Math.Min(vmin, v);
                        vmax = Math.Max(vmax, v);
                    }
                    double area = (umax - umin) * (vmax - vmin);
                    if (best == null || area < best.Value)
                    {
                        best = area;
                        bestAng = ang;
                    }
                }
            }
            // fold into -45..45 degrees so "width" is the side nearest the x axis
            while (bestAng > Math.PI / 4) bestAng -= Math.PI / 2;
            while (bestAng <= -Math.PI / 4) bestAng += Math.PI / 2;
            double c = Math.Cos(bestAng), s = Math.Sin(bestAng);
            List<double> us = pts2.Select(xy => xy[0] * c + xy[1] * s).ToList();
            List<double> vs = pts2.Select(xy => -xy[0] * s + xy[1] * c).ToList();
            double u0 = Percentile(us, trim), u1 = Percentile(us, 1.0 - trim);
            double w0 = Percentile(vs, trim), w1 = Percentile(vs, 1.0 - trim);
            double cu = (u0 + u1) / 2.0, cv = (w0 + w1) / 2.0;
            return new RectResult { Cx = cu * c - cv * s, Cy = cu * s + cv * c, W = u1 - u0, H = w1 - w0, Angle = bestAng };
        }

        /// <summary>RMS distance from each point to the nearest edge of a rectangle.</summary>
        public static double RectRms(IList<double[]> pts2, double cx, double cy, double w, double h, double angle)
        {
            if (pts2.Count == 0) return 0.0;
            double c = Math.Cos(angle), s = Math.Sin(angle), se = 0;
            foreach (double[] p in pts2)
            {
                double dx = p[0] - cx, dy = p[1] - cy;
                double u = Math.Abs(dx * c + dy * s), v = Math.Abs(-dx * s + dy * c);
                double e = Math.Min(Math.Abs(u - w / 2.0), Math.Abs(v - h / 2.0));
                if (u > w / 2.0 && v > h / 2.0) e = Math.Sqrt((u - w / 2.0) * (u - w / 2.0) + (v - h / 2.0) * (v - h / 2.0));
                se += e * e;
            }
            return Math.Sqrt(se / pts2.Count);
        }

        // =====================================================================
        // 2D occupancy grids
        // =====================================================================

        /// <summary>Cells reachable from seed stepping up to reach cells (Chebyshev).</summary>
        public static HashSet<Cell> Flood2(ICollection<Cell> cells, Cell seed, int reach = 1)
        {
            var output = new HashSet<Cell>();
            if (!cells.Contains(seed)) return output;
            output.Add(seed);
            var stack = new Stack<Cell>();
            stack.Push(seed);
            while (stack.Count > 0)
            {
                Cell c = stack.Pop();
                for (int di = -reach; di <= reach; di++)
                for (int dj = -reach; dj <= reach; dj++)
                {
                    var k = new Cell(c.I + di, c.J + dj);
                    if (cells.Contains(k) && output.Add(k)) stack.Push(k);
                }
            }
            return output;
        }

        public static HashSet<Cell> Flood4(ICollection<Cell> cells, Cell seed)
        {
            var output = new HashSet<Cell>();
            if (!cells.Contains(seed)) return output;
            output.Add(seed);
            var stack = new Stack<Cell>();
            stack.Push(seed);
            while (stack.Count > 0)
            {
                Cell c = stack.Pop();
                foreach (Cell k in new[] { new Cell(c.I + 1, c.J), new Cell(c.I - 1, c.J), new Cell(c.I, c.J + 1), new Cell(c.I, c.J - 1) })
                    if (cells.Contains(k) && output.Add(k)) stack.Push(k);
            }
            return output;
        }

        public static HashSet<Cell> Dilate(ICollection<Cell> cells, int n)
        {
            var output = new HashSet<Cell>(cells);
            foreach (Cell c in cells)
                for (int di = -n; di <= n; di++)
                for (int dj = -n; dj <= n; dj++)
                    output.Add(new Cell(c.I + di, c.J + dj));
            return output;
        }

        public static HashSet<Cell> Erode(ICollection<Cell> cells, int n)
        {
            var output = new HashSet<Cell>();
            foreach (Cell c in cells)
            {
                bool ok = true;
                for (int di = -n; di <= n && ok; di++)
                for (int dj = -n; dj <= n; dj++)
                {
                    if (!cells.Contains(new Cell(c.I + di, c.J + dj)))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok) output.Add(c);
            }
            return output;
        }

        public static Cell? NearestCell(ICollection<Cell> cells, Cell target, int reach)
        {
            Cell? best = null;
            int bd = int.MaxValue;
            for (int di = -reach; di <= reach; di++)
            for (int dj = -reach; dj <= reach; dj++)
            {
                var k = new Cell(target.I + di, target.J + dj);
                if (!cells.Contains(k)) continue;
                int d = di * di + dj * dj;
                if (best == null || d < bd)
                {
                    bd = d;
                    best = k;
                }
            }
            return best;
        }

        public static HashSet<Cell> FillHoles(ICollection<Cell> cells)
        {
            if (cells.Count == 0) return new HashSet<Cell>();
            int i0 = cells.Min(c => c.I) - 1, i1 = cells.Max(c => c.I) + 1, j0 = cells.Min(c => c.J) - 1, j1 = cells.Max(c => c.J) + 1;
            var outside = new HashSet<Cell> { new Cell(i0, j0) };
            var stack = new Stack<Cell>();
            stack.Push(new Cell(i0, j0));
            while (stack.Count > 0)
            {
                Cell c = stack.Pop();
                foreach (Cell k in new[] { new Cell(c.I + 1, c.J), new Cell(c.I - 1, c.J), new Cell(c.I, c.J + 1), new Cell(c.I, c.J - 1) })
                {
                    if (k.I >= i0 && k.I <= i1 && k.J >= j0 && k.J <= j1 && !cells.Contains(k) && outside.Add(k)) stack.Push(k);
                }
            }
            var output = new HashSet<Cell>(cells);
            for (int i = i0; i <= i1; i++)
            for (int j = j0; j <= j1; j++)
                if (!outside.Contains(new Cell(i, j))) output.Add(new Cell(i, j));
            return output;
        }

        /// <summary>Fill one cell wherever two filled cells only touch at a corner, so the outline is a simple loop.</summary>
        public static HashSet<Cell> RemovePinches(ICollection<Cell> input)
        {
            var cells = new HashSet<Cell>(input);
            for (int round = 0; round < 50; round++)
            {
                bool changed = false;
                var verts = new HashSet<Cell>();
                foreach (Cell c in cells)
                    for (int a = 0; a <= 1; a++)
                    for (int b = 0; b <= 1; b++)
                        verts.Add(new Cell(c.I + a, c.J + b));
                foreach (Cell v in verts)
                {
                    bool A = cells.Contains(new Cell(v.I - 1, v.J - 1)), B = cells.Contains(new Cell(v.I, v.J - 1));
                    bool C = cells.Contains(new Cell(v.I - 1, v.J)), D = cells.Contains(new Cell(v.I, v.J));
                    if (A && D && !B && !C)
                    {
                        cells.Add(new Cell(v.I, v.J - 1));
                        changed = true;
                    }
                    else if (B && C && !A && !D)
                    {
                        cells.Add(new Cell(v.I - 1, v.J - 1));
                        changed = true;
                    }
                }
                if (!changed) break;
            }
            return cells;
        }

        /// <summary>Outer boundary of a hole-free, pinch-free cell set as grid vertices, counter-clockwise, collinear points removed.</summary>
        public static List<Cell> GridOutline(ICollection<Cell> cells)
        {
            var nxt = new Dictionary<Cell, Cell>();
            foreach (Cell c in cells)
            {
                int i = c.I, j = c.J;
                if (!cells.Contains(new Cell(i, j - 1))) nxt[new Cell(i, j)] = new Cell(i + 1, j);
                if (!cells.Contains(new Cell(i + 1, j))) nxt[new Cell(i + 1, j)] = new Cell(i + 1, j + 1);
                if (!cells.Contains(new Cell(i, j + 1))) nxt[new Cell(i + 1, j + 1)] = new Cell(i, j + 1);
                if (!cells.Contains(new Cell(i - 1, j))) nxt[new Cell(i, j + 1)] = new Cell(i, j);
            }
            if (nxt.Count == 0) return new List<Cell>();
            Cell start = nxt.Keys.Min();
            var loop = new List<Cell> { start };
            Cell cur = nxt[start];
            int guard = 0;
            while (!cur.Equals(start) && guard < 100000)
            {
                loop.Add(cur);
                Cell nx;
                if (!nxt.TryGetValue(cur, out nx)) return new List<Cell>();
                cur = nx;
                guard++;
            }
            var output = new List<Cell>();
            int n = loop.Count;
            for (int k = 0; k < n; k++)
            {
                Cell p = loop[(k - 1 + n) % n], q = loop[k], r = loop[(k + 1) % n];
                if ((q.I - p.I) * (r.J - q.J) - (q.J - p.J) * (r.I - q.I) != 0) output.Add(q);
            }
            return output;
        }

        /// <summary>Move every edge of a counter-clockwise right-angled polygon inward by d.</summary>
        public static List<double[]> InsetOrthogonal(IList<double[]> poly, double d)
        {
            int n = poly.Count;
            var output = new List<double[]>();
            for (int k = 0; k < n; k++)
            {
                double[] p = poly[(k - 1 + n) % n], q = poly[k], r = poly[(k + 1) % n];
                Vec d1 = new Vec(q[0] - p[0], q[1] - p[1], 0).Unit(), d2 = new Vec(r[0] - q[0], r[1] - q[1], 0).Unit();
                output.Add(new[] { q[0] + d * (-d1.Y - d2.Y), q[1] + d * (d1.X + d2.X) });
            }
            return output;
        }

        public static double PolygonArea(IList<double[]> poly)
        {
            double a = 0;
            int n = poly.Count;
            for (int k = 0; k < n; k++)
            {
                double[] p0 = poly[(k - 1 + n) % n], p1 = poly[k];
                a += p0[0] * p1[1] - p1[0] * p0[1];
            }
            return a / 2.0;
        }

        // =====================================================================
        // levels
        // =====================================================================

        /// <summary>Highest level at or below z (the lowest when none is).</summary>
        public static LevelInfo LevelBelow(IList<LevelInfo> levels, double z, double tol = 1.0)
        {
            if (levels == null || levels.Count == 0) return null;
            List<LevelInfo> s = levels.OrderBy(l => l.Elevation).ToList();
            LevelInfo best = s[0];
            foreach (LevelInfo l in s)
                if (l.Elevation <= z + tol) best = l;
            return best;
        }

        public static LevelInfo LevelAbove(IList<LevelInfo> levels, double z, double tol = 1.0)
        {
            if (levels == null) return null;
            return levels.OrderBy(l => l.Elevation).FirstOrDefault(l => l.Elevation > z + tol);
        }

        // =====================================================================
        // from the cloud's own coordinates to the model
        // =====================================================================
        // GetPoints takes its filter in model coordinates and hands back points "in the coordinates of the cloud": the scan's
        // own units before the type's Scale and the instance transform. Which apply, and in which order, is worked out from the
        // answer itself: the points asked for were inside a known region, so the right mapping puts them back inside it.

        public static readonly double FtPerM = 1000.0 / MmPerFt;
        public static readonly string[] FilterVariants = { "model", "model flipped", "instance", "instance flipped" };

        /// <summary>T^-1 of a point (feet): T is origin, basisX, basisY, basisZ.</summary>
        private static Vec InversePoint(Vec[] T, Vec pFt)
        {
            Vec o = T[0], bx = T[1], by = T[2], bz = T[3];
            Vec d = pFt - o;
            double[] sol = Solve3(new[,] { { bx.X, by.X, bz.X }, { bx.Y, by.Y, bz.Y }, { bx.Z, by.Z, bz.Z } }, new[] { d.X, d.Y, d.Z });
            return sol != null ? new Vec(sol[0], sol[1], sol[2]) : d;
        }

        /// <summary>The region's planes (model mm, normals in) as one variant of the filter would hand them to the cloud.</summary>
        public static List<NPlane> PosePlanes(List<NPlane> planes, string variant, Vec[] T)
        {
            if (variant.Contains("flipped")) planes = FlipPlanes(planes);
            if (!variant.StartsWith("instance")) return planes.Select(p => new NPlane(p.N.Unit(), p.O)).ToList();
            var output = new List<NPlane>();
            Vec zero = InversePoint(T, new Vec(0, 0, 0));
            foreach (NPlane p in planes)
            {
                Vec tip = InversePoint(T, p.N);
                Vec nn = (tip - zero).Unit();
                Vec oo = InversePoint(T, p.O * (1.0 / MmPerFt));
                output.Add(new NPlane(nn, oo * MmPerFt));
            }
            return output;
        }

        /// <summary>A way of carrying raw cloud points into the model.</summary>
        public sealed class Mapping
        {
            public string Label;
            public double Scale;
            /// <summary>1: transform(scale x point); 2: scale x transform(point); 0: scale x point.</summary>
            public int Mode;
        }

        private static string G(double v) => v.ToString("G6", CultureInfo.InvariantCulture);

        public static List<Mapping> MappingCandidates(double scale)
        {
            var scales = new List<double>();
            foreach (double v in new[] { scale, FtPerM, 1.0, FtPerM / 1000.0, FtPerM / 100.0, 1.0 / 12.0 })
            {
                if (v <= 0 || double.IsNaN(v) || scales.Any(t => Math.Abs(v - t) <= 1e-4 * t)) continue;
                scales.Add(v);
            }
            var output = new List<Mapping>();
            foreach (double v in scales)
            {
                output.Add(new Mapping { Label = "transform(" + G(v) + " x point)", Scale = v, Mode = 1 });
                if (Math.Abs(v - 1.0) > 1e-9) output.Add(new Mapping { Label = G(v) + " x transform(point)", Scale = v, Mode = 2 });
                output.Add(new Mapping { Label = G(v) + " x point", Scale = v, Mode = 0 });
            }
            return output;
        }

        /// <summary>Raw cloud coordinates to model mm. T is the instance transform (origin, basisX, basisY, basisZ) in feet.</summary>
        public static List<Vec> MapPoints(IList<Vec> raw, Mapping mapping, Vec[] T)
        {
            double k = MmPerFt;
            var output = new List<Vec>(raw.Count);
            if (mapping.Mode == 0)
            {
                double f = mapping.Scale * k;
                foreach (Vec p in raw) output.Add(p * f);
                return output;
            }
            Vec o = T[0], bx = T[1], by = T[2], bz = T[3];
            double pre = mapping.Mode == 1 ? mapping.Scale : 1.0;
            double post = (mapping.Mode == 2 ? mapping.Scale : 1.0) * k;
            foreach (Vec r in raw)
            {
                double x = r.X * pre, y = r.Y * pre, z = r.Z * pre;
                output.Add(new Vec((o.X + bx.X * x + by.X * y + bz.X * z) * post,
                                   (o.Y + bx.Y * x + by.Y * y + bz.Y * z) * post,
                                   (o.Z + bx.Z * x + by.Z * y + bz.Z * z) * post));
            }
            return output;
        }

        public static double FractionInside(Region region, IList<Vec> pts, double pad)
        {
            if (pts.Count == 0) return 0.0;
            return pts.Count(p => InBox(region, p, pad)) / (double)pts.Count;
        }

        /// <summary>
        /// Find how this cloud answers. query(variant) returns the raw points of the region with the filter posed that way.
        /// Null when no variant returned a point; CloudError when points came back but no mapping puts them in the region.
        /// </summary>
        public static Tuple<string, Mapping, double> Calibrate(Func<string, List<Vec>> query, Region region, Vec[] T, double scale, Action<string> log = null)
        {
            Action<string> L = log ?? (m => { });
            double bestFrac = -1;
            string bestVariant = null;
            Mapping bestMap = null;
            Vec bestFirst = default(Vec);
            var notes = new List<string>();
            foreach (string variant in FilterVariants)
            {
                List<Vec> raw = query(variant);
                if (raw == null || raw.Count == 0)
                {
                    notes.Add(variant + ": no points");
                    continue;
                }
                int step = Math.Max(1, raw.Count / 200);
                var sample = new List<Vec>();
                for (int i = 0; i < raw.Count; i += step) sample.Add(raw[i]);
                double topFrac = -1;
                Mapping topMap = null;
                foreach (Mapping mp in MappingCandidates(scale))
                {
                    double frac = FractionInside(region, MapPoints(sample, mp, T), 60.0);
                    if (topMap == null || frac > topFrac + 1e-9)
                    {
                        topFrac = frac;
                        topMap = mp;
                    }
                    if (frac >= 0.9) break;
                }
                notes.Add(string.Format(CultureInfo.InvariantCulture, "{0}: {1} pts, best {2} puts {3:0}% in the region", variant, raw.Count, topMap.Label, topFrac * 100.0));
                if (bestVariant == null || topFrac > bestFrac + 1e-9)
                {
                    bestFrac = topFrac;
                    bestVariant = variant;
                    bestMap = topMap;
                    bestFirst = sample[0];
                }
                if (topFrac >= 0.9) break;
            }
            foreach (string n in notes) L("calibrate: " + n);
            if (bestVariant == null) return null;
            if (bestFrac < 0.6)
                throw new CloudError(string.Format(CultureInfo.InvariantCulture,
                    "The cloud returned points the tool cannot place in the model (best mapping puts {0:0}% in the selection; first raw point ({1:0.###}, {2:0.###}, {3:0.###}))",
                    bestFrac * 100.0, bestFirst.X, bestFirst.Y, bestFirst.Z));
            return Tuple.Create(bestVariant, bestMap, bestFrac);
        }

        // =====================================================================
        // density
        // =====================================================================

        /// <summary>Median distance to the nearest neighbour - how dense the scan is here.</summary>
        public static double LocalSpacing(Grid g, int sample = 60)
        {
            int n = g.Pts.Count;
            if (n < 3) return 5.0;
            int step = Math.Max(1, n / sample);
            var picks = new List<int>();
            for (int i = 0; i < n; i += step) picks.Add(i);
            foreach (double reach in new[] { 60.0, 180.0, 500.0 })
            {
                var ds = new List<double>();
                foreach (int k in picks)
                {
                    Vec p = g.Pts[k];
                    double? best = null;
                    foreach (int i in g.Near(p, reach))
                    {
                        if (i == k) continue;
                        double d = g.Pts[i].Dist(p);
                        if (d > 1e-6 && (best == null || d < best.Value)) best = d;
                    }
                    if (best != null) ds.Add(best.Value);
                }
                if (ds.Count >= 0.5 * picks.Count) return Math.Max(2.0, Percentile(ds, 0.5));
            }
            return 500.0;
        }

        // =====================================================================
        // tracing a straight run along its axis
        // =====================================================================

        /// <summary>Walk the axis both ways from the fitted stretch [s0, s1] while the profile keeps finding points. (s0, s1) along a from C.</summary>
        public static double[] TraceRun(Func<Region, double, List<Vec>> harvest, Vec C, Vec[] frame, double halfS, double halfT,
            Func<double, double, bool> onProfile, double s0, double s1, C2rSettings st, Action<string> log)
        {
            Vec a = frame[0], s = frame[1], t = frame[2];
            double step = st.Num("trace_step_mm"), gap = st.Num("trace_gap_mm"), maxlen = st.Num("trace_max_m") * 1000.0;
            double spacing = Math.Max(st.Num("spacing_mm"), 8.0);
            const double binw = 50.0;
            double[] ends = { s0, s1 };
            foreach (double direction in new[] { 1.0, -1.0 })
            {
                double cur = direction > 0 ? ends[1] : ends[0];
                while (ends[1] - ends[0] < maxlen)
                {
                    double mid = cur + direction * step / 2.0;
                    Region box = MakeBox(C + a * mid, new[] { a, s, t }, new[] { step / 2.0, halfS, halfT });
                    List<Vec> pts = harvest(box, spacing);
                    var hits = new List<double>();
                    foreach (Vec p in pts)
                    {
                        Vec d = p - C;
                        if (!onProfile(d.Dot(s), d.Dot(t))) continue;
                        double x = (d.Dot(a) - cur) * direction;
                        if (x >= -binw && x <= step) hits.Add(x);
                    }
                    if (hits.Count == 0) break;
                    var bins = new HashSet<int>(hits.Select(x => (int)Math.Floor(Math.Max(0.0, x) / binw)));
                    int nb = (int)Math.Floor(step / binw);
                    int last = -1, misses = 0;
                    for (int k = 0; k < nb; k++)
                    {
                        if (bins.Contains(k))
                        {
                            last = k;
                            misses = 0;
                        }
                        else
                        {
                            misses++;
                            if (misses * binw > gap) break;
                        }
                    }
                    if (last < 0) break;
                    double reach = hits.Where(x => (int)Math.Floor(Math.Max(0.0, x) / binw) <= last).Max();
                    reach = Math.Min(reach, step);
                    if (reach <= 1.0) break;
                    cur = cur + direction * reach;
                    if (direction > 0) ends[1] = Math.Max(ends[1], cur);
                    else ends[0] = Math.Min(ends[0], cur);
                    if (reach < step - gap) break;
                }
            }
            ends[0] = Math.Max(ends[0], ends[1] - maxlen);
            log(string.Format(CultureInfo.InvariantCulture, "trace: {0:0} mm to {1:0} mm along the axis", ends[0], ends[1]));
            return ends;
        }

        /// <summary>Square a nearly level run to level and a nearly plumb one to plumb; a consistent direction (+x, then +y, then up).</summary>
        public static Vec SnapAxis(Vec a, double deg)
        {
            a = a.Unit();
            double lim = Math.Sin(deg * Math.PI / 180.0);
            if (Math.Abs(a.Z) > Math.Cos(deg * Math.PI / 180.0)) return new Vec(0, 0, 1);
            if (Math.Abs(a.Z) < lim) a = new Vec(a.X, a.Y, 0).Unit();
            if (a.Z < -1e-6 || (Math.Abs(a.Z) <= 1e-6 && (a.X < -1e-6 || (Math.Abs(a.X) <= 1e-6 && a.Y < 0)))) a = a * -1.0;
            return a;
        }

        public static List<double[]> RectPoly(double cx, double cy, double w, double h, double ang)
        {
            double c = Math.Cos(ang), s = Math.Sin(ang);
            var output = new List<double[]>();
            foreach (double[] d in new[] { new[] { -w / 2, -h / 2 }, new[] { w / 2, -h / 2 }, new[] { w / 2, h / 2 }, new[] { -w / 2, h / 2 } })
                output.Add(new[] { cx + d[0] * c - d[1] * s, cy + d[0] * s + d[1] * c });
            return output;
        }

        // =====================================================================
        // walls
        // =====================================================================

        /// <summary>Strongest 10 mm band of points between lo and hi (mm off the face) that spreads like a face; its offset or null.</summary>
        private static double? PlanePeak(IList<double> ds, IList<double> hs, IList<double> zs, double lo, double hi, int need)
        {
            var bins = new Dictionary<int, List<int>>();
            for (int k = 0; k < ds.Count; k++)
            {
                double d = ds[k];
                if (d < lo || d > hi) continue;
                int b = (int)Math.Floor(d / 10.0);
                List<int> l;
                if (!bins.TryGetValue(b, out l)) bins[b] = l = new List<int>();
                l.Add(k);
            }
            double? best = null;
            int bc = 0;
            foreach (var kv in bins)
            {
                List<int> nextBin;
                var merged = new List<int>(kv.Value);
                if (bins.TryGetValue(kv.Key + 1, out nextBin)) merged.AddRange(nextBin);
                if (merged.Count < Math.Max(need, bc + 1)) continue;
                List<double> hv = merged.Select(k => hs[k]).ToList(), zv = merged.Select(k => zs[k]).ToList();
                if (hv.Max() - hv.Min() < 200 || zv.Max() - zv.Min() < 200) continue;
                bc = merged.Count;
                best = merged.Sum(k => ds[k]) / merged.Count;
            }
            return best;
        }

        /// <summary>Which side of the face the wall body is on (+1 along n, -1 against) and its thickness if the other face was scanned.</summary>
        public static double WallSideAndThickness(IList<Vec> pts, Vec c, Vec n, Vec h, int faceCount, IList<double> widths, out double? thickness)
        {
            var ds = new List<double>();
            var hs = new List<double>();
            var zs = new List<double>();
            foreach (Vec p in pts)
            {
                Vec d = p - c;
                ds.Add(d.Dot(n));
                hs.Add(d.Dot(h));
                zs.Add(d.Z);
            }
            int need = Math.Max(20, (int)(0.2 * faceCount));
            double? front = PlanePeak(ds, hs, zs, 50.0, 650.0, need);
            double? back = PlanePeak(ds.Select(x => -x).ToList(), hs, zs, 50.0, 650.0, need);
            if (front != null && back != null && widths != null && widths.Count > 0)
            {
                double ef = widths.Min(w => Math.Abs(front.Value - w)), eb = widths.Min(w => Math.Abs(back.Value - w));
                if (ef <= eb) back = null;
                else front = null;
            }
            if (front != null && back == null)
            {
                thickness = front;
                return 1.0;
            }
            if (back != null && front == null)
            {
                thickness = back;
                return -1.0;
            }
            int nf = ds.Count(x => x >= 40.0 && x <= 650.0), nbk = ds.Count(x => x >= -650.0 && x <= -40.0);
            thickness = null;
            return nf < nbk ? 1.0 : -1.0;
        }

        // =====================================================================
        // floors and ceilings
        // =====================================================================

        /// <summary>Keep the points of cells that lie flat (a wall through the thin slab band spreads over the whole band height).</summary>
        public static List<Vec> FlatPoints(IList<Vec> pts, double cell, double band)
        {
            var zs = new Dictionary<Cell, List<double>>();
            Func<Vec, Cell> key = p => new Cell((int)Math.Floor(p.X / cell), (int)Math.Floor(p.Y / cell));
            foreach (Vec p in pts)
            {
                Cell k = key(p);
                List<double> l;
                if (!zs.TryGetValue(k, out l)) zs[k] = l = new List<double>();
                l.Add(p.Z);
            }
            var good = new HashSet<Cell>();
            double lim = 0.45 * band;
            foreach (var kv in zs)
            {
                List<double> v = kv.Value;
                if (v.Count < 2) continue;
                double m = v.Average();
                double sd = Math.Sqrt(v.Sum(z => (z - m) * (z - m)) / v.Count);
                if (sd < lim) good.Add(kv.Key);
            }
            return pts.Where(p => good.Contains(key(p))).ToList();
        }
    }
}
