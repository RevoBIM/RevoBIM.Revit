using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RevoBIM.Tools.CloudView;

namespace RevoBIM.Tools.CloudManager
{
    /// <summary>What part of the clouds is showing: a zone, and a run of storeys between two levels. Empty = no limit.</summary>
    public sealed class CmgState
    {
        public string ZoneId = "";
        /// <summary>UniqueId of the level the range starts at, and of the level it stops at. Empty = open that way.</summary>
        public string Bottom = "", Top = "";

        public bool HasRange => Bottom.Length > 0 || Top.Length > 0;
        public bool Empty => ZoneId.Length == 0 && !HasRange;

        public CmgState Copy() => new CmgState { ZoneId = ZoneId, Bottom = Bottom, Top = Top };

        public bool Same(CmgState o) => o != null && ZoneId == o.ZoneId && Bottom == o.Bottom && Top == o.Top;

        public override string ToString() => "zone '" + ZoneId + "', from '" + Bottom + "' to '" + Top + "'";
    }

    /// <summary>
    /// One thing saved in the model: a zone (planes whose normals point at what is kept, in model feet), a preset (a zone
    /// with a run of storeys) or a look (how the clouds are drawn in a view).
    /// </summary>
    public sealed class CmgRecord
    {
        public const string Zone = "zone", Preset = "preset", Look = "look";

        public string Type = Zone, Id = "", Name = "", From = "";
        public List<CutPlane> Planes = new List<CutPlane>();
        public CmgState State = new CmgState();
        public string Mode = "NoOverride";
        public bool Halftone;
        public int Weight;
        /// <summary>UniqueIds of the clouds a look hides.</summary>
        public List<string> Hidden = new List<string>();
        /// <summary>Revit's id of the element holding the record; -1 until it is written.</summary>
        public long StorageId = -1;

        public static CmgRecord New(string type, string name) =>
            new CmgRecord { Type = type, Name = name, Id = Guid.NewGuid().ToString("N").Substring(0, 12) };

        private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        private static string Clean(string s) => (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

        public string ToText()
        {
            var sb = new StringBuilder();
            Action<string, string> line = (k, v) => sb.Append(k).Append('=').Append(Clean(v)).Append('\n');
            line("v", "1");
            line("type", Type);
            line("id", Id);
            line("name", Name);
            if (Type == Zone)
            {
                line("from", From);
                line("planes", string.Join(";", Planes.Select(p => string.Join(",",
                    new[] { p.Normal.X, p.Normal.Y, p.Normal.Z, p.Origin.X, p.Origin.Y, p.Origin.Z }.Select(N)))));
            }
            else if (Type == Preset)
            {
                line("zone", State.ZoneId);
                line("bottom", State.Bottom);
                line("top", State.Top);
            }
            else
            {
                line("mode", Mode);
                line("halftone", Halftone ? "1" : "0");
                line("weight", Weight.ToString(CultureInfo.InvariantCulture));
                line("hidden", string.Join(";", Hidden));
            }
            return sb.ToString();
        }

        /// <summary>Null when the text is not a record this version can read.</summary>
        public static CmgRecord FromText(string text)
        {
            var d = new Dictionary<string, string>();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                int i = raw.IndexOf('=');
                if (i > 0) d[raw.Substring(0, i)] = raw.Substring(i + 1).Trim();
            }
            Func<string, string> get = k => d.TryGetValue(k, out string v) ? v : "";
            var r = new CmgRecord { Type = get("type"), Id = get("id"), Name = get("name"), From = get("from") };
            if (r.Id.Length == 0 || (r.Type != Zone && r.Type != Preset && r.Type != Look)) return null;
            if (r.Type == Zone)
            {
                foreach (string part in get("planes").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] t = part.Split(',');
                    var v = new double[6];
                    if (t.Length != 6) return null;
                    for (int i = 0; i < 6; i++)
                        if (!CvCore.TryNumber(t[i], out v[i])) return null;
                    r.Planes.Add(new CutPlane(new V3(v[0], v[1], v[2]), new V3(v[3], v[4], v[5])));
                }
                if (r.Planes.Count == 0) return null;
            }
            r.State = new CmgState { ZoneId = get("zone"), Bottom = get("bottom"), Top = get("top") };
            if (get("mode").Length > 0) r.Mode = get("mode");
            r.Halftone = get("halftone") == "1";
            int w;
            if (int.TryParse(get("weight"), NumberStyles.Integer, CultureInfo.InvariantCulture, out w)) r.Weight = Math.Max(0, Math.Min(16, w));
            r.Hidden = get("hidden").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            return r;
        }
    }

    public sealed class CmgLevel
    {
        public string Uid, Name;
        public double Z;
    }

    /// <summary>One clickable storey of the pane: from a level up to the next one. An empty uid is an open end.</summary>
    public sealed class CmgBand
    {
        public string Name, Bottom = "", Top = "", Height = "";
        /// <summary>False when no cloud reaches this height (from the clouds' own extents).</summary>
        public bool HasCloud = true;
    }

    public sealed class CmgCloud
    {
        public long Id;
        public string Uid, Name;
        public bool Hidden, CanHide;
    }

    /// <summary>Everything the pane draws, read in one go inside Revit. No Revit types, so the pane can be drawn without it.</summary>
    public sealed class CmgSnap
    {
        public bool HasProject, CanShow;
        public string Project = "", View = "";
        public List<CmgCloud> Clouds = new List<CmgCloud>();
        /// <summary>Lowest first.</summary>
        public List<CmgBand> Bands = new List<CmgBand>();
        public List<CmgRecord> Records = new List<CmgRecord>();
        public CmgState State = new CmgState();
        public bool CanUndo, CanRedo;
        public string Mode = "NoOverride";
        public bool Halftone;
        public int Weight;
        public string Warning = "";
        public int CleanerSteps;
        public List<string> ScopeBoxes = new List<string>();
        /// <summary>The state remembered from the last session, when nothing is applied now.</summary>
        public CmgState Last;
        public string Message = "";
        public bool Bad;

        public IEnumerable<CmgRecord> Of(string type) =>
            Records.Where(r => r.Type == type).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Cloud Manager's logic with no Revit API: storeys, zone shapes, what planes leave of a box, undo and the remembered state.</summary>
    public static class CmgCore
    {
        public const string Tool = "manager";
        public const string Scans = "Scans";
        public const int MaxWeight = 16;

        // ------------------------------------------------------------------ storeys

        /// <summary>The storeys between the levels (lowest first), with an open one above the top level and, where a cloud goes below the lowest level, one under it.</summary>
        public static List<CmgBand> Bands(IEnumerable<CmgLevel> levels, double? cloudLo, double? cloudHi)
        {
            var output = new List<CmgBand>();
            List<CmgLevel> ls = levels.OrderBy(l => l.Z).ToList();
            if (ls.Count == 0) return output;
            double lo = cloudLo ?? double.NegativeInfinity, hi = cloudHi ?? double.PositiveInfinity;
            if (cloudLo != null && lo < ls[0].Z - CvCore.MmToFt(300))
                output.Add(new CmgBand { Name = "Below " + ls[0].Name, Top = ls[0].Uid });
            for (int i = 0; i < ls.Count; i++)
            {
                bool last = i == ls.Count - 1;
                double top = last ? double.PositiveInfinity : ls[i + 1].Z;
                output.Add(new CmgBand
                {
                    Name = last ? ls[i].Name + " and above" : ls[i].Name,
                    Bottom = ls[i].Uid,
                    Top = last ? "" : ls[i + 1].Uid,
                    Height = last ? "" : (CvCore.FtToMm(top - ls[i].Z) / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " m",
                    HasCloud = hi >= ls[i].Z && lo <= top,
                });
            }
            return output;
        }

        /// <summary>(first, last) storey of a state, or null when it has no range or a level has gone.</summary>
        public static int[] Picked(IList<CmgBand> bands, CmgState state)
        {
            if (!state.HasRange || bands.Count == 0) return null;
            int a = state.Bottom.Length == 0 ? 0 : IndexOf(bands, b => b.Bottom == state.Bottom);
            int z = state.Top.Length == 0 ? bands.Count - 1 : IndexOf(bands, b => b.Top == state.Top);
            return a < 0 || z < 0 || a > z ? null : new[] { a, z };
        }

        private static int IndexOf(IList<CmgBand> bands, Func<CmgBand, bool> test)
        {
            for (int i = 0; i < bands.Count; i++)
                if (test(bands[i])) return i;
            return -1;
        }

        /// <summary>The state with storeys a to b picked (either way round). Every storey picked is no limit at all.</summary>
        public static CmgState WithBands(CmgState state, IList<CmgBand> bands, int a, int b)
        {
            CmgState s = state.Copy();
            int lo = Math.Max(0, Math.Min(a, b)), hi = Math.Min(bands.Count - 1, Math.Max(a, b));
            s.Bottom = lo == 0 && hi == bands.Count - 1 ? "" : bands[lo].Bottom;
            s.Top = lo == 0 && hi == bands.Count - 1 ? "" : bands[hi].Top;
            return s;
        }

        // ------------------------------------------------------------------ shapes

        public static List<CutPlane> HeightPlanes(double? lo, double? hi)
        {
            var output = new List<CutPlane>();
            if (lo != null) output.Add(new CutPlane(new V3(0, 0, 1), new V3(0, 0, lo.Value)));
            if (hi != null) output.Add(new CutPlane(new V3(0, 0, -1), new V3(0, 0, hi.Value)));
            return output;
        }

        /// <summary>The convex outline round points in plan, anticlockwise. Corners within 1 mm of a straight line are dropped.</summary>
        public static List<V3> Hull(IEnumerable<V3> points)
        {
            List<V3> p = points.Select(q => new V3(q.X, q.Y, 0)).OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
            if (p.Count < 3) return p;
            double tol = CvCore.MmToFt(1);
            Func<IEnumerable<V3>, List<V3>> half = seq =>
            {
                var h = new List<V3>();
                foreach (V3 q in seq)
                {
                    while (h.Count >= 2)
                    {
                        V3 a = h[h.Count - 2], b = h[h.Count - 1], ab = b - a, aq = q - a;
                        double len = aq.Norm();
                        // how far b stands out to the right of the line a-q
                        double outBy = len < 1e-9 ? 0 : (ab.X * aq.Y - ab.Y * aq.X) / len;
                        if (outBy > tol) break;
                        h.RemoveAt(h.Count - 1);
                    }
                    h.Add(q);
                }
                h.RemoveAt(h.Count - 1);
                return h;
            };
            List<V3> low = half(p), high = half(Enumerable.Reverse(p));
            return low.Concat(high).ToList();
        }

        /// <summary>Upright planes round the outline of the points, pushed out by pad, with optional floor and ceiling heights.</summary>
        public static List<CutPlane> OutlinePlanes(IEnumerable<V3> points, double pad, double? lo, double? hi)
        {
            List<V3> h = Hull(points);
            double area = 0;
            for (int i = 0; i < h.Count; i++)
            {
                V3 a = h[i], b = h[(i + 1) % h.Count];
                area += (a.X * b.Y - b.X * a.Y) / 2.0;
            }
            if (h.Count < 3 || area < CvCore.MmToFt(50) * CvCore.MmToFt(50)) throw new CvUserError("the outline is too small or a straight line");
            if (lo != null && hi != null && hi.Value - lo.Value < CvCore.MmToFt(10)) throw new CvUserError("the zone has no height");
            var output = new List<CutPlane>();
            for (int i = 0; i < h.Count; i++)
            {
                V3 a = h[i], b = h[(i + 1) % h.Count];
                V3 d = (b - a).Unit();
                var inward = new V3(-d.Y, d.X, 0);
                output.Add(new CutPlane(inward, a - inward * pad));
            }
            output.AddRange(HeightPlanes(lo, hi));
            return output;
        }

        /// <summary>The extents of what the planes leave of a box, or null when they leave nothing.</summary>
        public static Box Extent(IEnumerable<CutPlane> planes, Box within)
        {
            List<CutPlane> all = planes.Concat(CvCore.BoxPlanes(within.Min, within.Max)).ToList();
            V3? min = null, max = null;
            double tol = CvCore.MmToFt(0.5);
            for (int i = 0; i < all.Count; i++)
            for (int j = i + 1; j < all.Count; j++)
            {
                V3 cross = all[i].Normal.Cross(all[j].Normal);
                if (cross.Norm() < 1e-6) continue;
                for (int k = j + 1; k < all.Count; k++)
                {
                    double det = cross.Dot(all[k].Normal);
                    if (Math.Abs(det) < 1e-6) continue;
                    double a = all[i].Normal.Dot(all[i].Origin), b = all[j].Normal.Dot(all[j].Origin), c = all[k].Normal.Dot(all[k].Origin);
                    V3 p = (all[j].Normal.Cross(all[k].Normal) * a + all[k].Normal.Cross(all[i].Normal) * b + cross * c) * (1.0 / det);
                    if (!Keeps(all, p, tol)) continue;
                    min = min == null ? p : new V3(Math.Min(min.Value.X, p.X), Math.Min(min.Value.Y, p.Y), Math.Min(min.Value.Z, p.Z));
                    max = max == null ? p : new V3(Math.Max(max.Value.X, p.X), Math.Max(max.Value.Y, p.Y), Math.Max(max.Value.Z, p.Z));
                }
            }
            return min == null ? null : new Box(min.Value, max.Value);
        }

        public static bool Keeps(IEnumerable<CutPlane> planes, V3 p, double tol = 1e-6) => planes.All(c => c.Normal.Dot(p - c.Origin) >= -tol);

        // ------------------------------------------------------------------ names

        /// <summary>The name itself, or with the first free number after it.</summary>
        public static string FreeName(string wanted, IEnumerable<string> taken)
        {
            var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
            string name = string.IsNullOrWhiteSpace(wanted) ? "Zone" : wanted.Trim();
            if (!used.Contains(name)) return name;
            for (int i = 2; ; i++)
                if (!used.Contains(name + " " + i)) return name + " " + i;
        }

        public static string ModeLabel(string mode)
        {
            if (mode == Scans) return "By scan";
            if (mode == "NoOverride") return "As scanned";
            return CvCore.ModeLabel(mode);
        }

        // ------------------------------------------------------------------ the remembered state
        // Which zone is showing belongs to the person, not the model, so it is kept in their own file: model, zone, bottom, top.

        public static string Remember(string text, string model, CmgState state, int keep = 60)
        {
            List<string> lines = (text ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0 && l.Split('\t')[0] != model).ToList();
            if (!state.Empty) lines.Insert(0, string.Join("\t", new[] { model, state.ZoneId, state.Bottom, state.Top }));
            return string.Concat(lines.Take(keep).Select(l => l + "\n"));
        }

        public static CmgState Recall(string text, string model)
        {
            foreach (string l in (text ?? "").Split('\n'))
            {
                string[] t = l.TrimEnd('\r').Split('\t');
                if (t.Length == 4 && t[0] == model) return new CmgState { ZoneId = t[1], Bottom = t[2], Top = t[3] };
            }
            return null;
        }
    }
}
