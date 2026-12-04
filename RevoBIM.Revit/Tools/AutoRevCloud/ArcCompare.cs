using System;
using System.Collections.Generic;
using System.Linq;

namespace RevoBIM.Tools.AutoRevCloud
{
    /// <summary>
    /// One element reduced to what the comparison needs. Everything is in feet and in HOST coordinates: the link's
    /// elements are put through the link transform before they get here, so both sides are one space.
    /// </summary>
    public sealed class ArcItem
    {
        public string Key = "";                 // UniqueId
        public long Eid;
        public string Category = "";
        public string Type = "";
        public double[] Centre;                 // bounding box centre
        public double[] Size;                   // bounding box sides
        public double[][] Ends;                 // location curve ends, or the location point twice
        public double? Rot;                     // location point rotation
        public double[][] Basis;                // a family instance's own X and Z axes
        public int? Flips;                      // hand flipped 1, facing flipped 2
        public Dictionary<string, string> Params;
    }

    /// <summary>One thing that changed. Centre is where it is now; Was is where it was in the link.</summary>
    public sealed class ArcChange
    {
        public string Kind;
        public string Key = "";
        public long Eid;
        public string Category = "";
        public string Type = "";
        public double[] Centre;
        public double[] Size;
        public double[] Was;
        public double[] WasSize;
        public double MovedBy;
        public List<string> ParamsChanged;
    }

    /// <summary>Changes that sit close enough together to share a cloud, with the box that cloud is drawn on (view feet).</summary>
    public sealed class ArcGroup
    {
        public double[] Box;
        public List<ArcChange> Members = new List<ArcChange>();
    }

    /// <summary>
    /// The comparison rules, the grouping and the wording of a cloud's comment. No Revit in here.
    /// Port of arc_compare.py, with the spatial method folded in as an automatic pass over whatever the ids left over.
    /// </summary>
    public static class ArcCompare
    {
        public const string Added = "added";
        public const string Removed = "removed";
        public const string Moved = "moved";
        public const string Resized = "resized";
        public const string Rotated = "rotated";
        public const string Flipped = "flipped";
        public const string Retyped = "retyped";
        public const string Altered = "altered";      // one of the listed parameters changed
        public const string Modified = "modified";    // the shape changed inside the same box

        // the most significant thing that happened to an element is what gets reported for it
        private static readonly string[] KindOrder = { Removed, Added, Moved, Resized, Rotated, Flipped, Retyped, Altered, Modified };

        public static double Distance(double[] a, double[] b)
        {
            double dx = a[0] - b[0], dy = a[1] - b[1], dz = a[2] - b[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public static double MaxSideChange(double[] a, double[] b)
        {
            return Math.Max(Math.Abs(a[0] - b[0]), Math.Max(Math.Abs(a[1] - b[1]), Math.Abs(a[2] - b[2])));
        }

        /// <summary>
        /// How far the furthest end has moved, compared both ways round: an element redrawn from its far end has
        /// its ends swapped and is not a change.
        /// </summary>
        public static double EndsMoved(double[][] now, double[][] before)
        {
            if (now == null || before == null) return 0.0;
            double straight = Math.Max(Distance(now[0], before[0]), Distance(now[1], before[1]));
            double swapped = Math.Max(Distance(now[0], before[1]), Distance(now[1], before[0]));
            return Math.Min(straight, swapped);
        }

        /// <summary>Have the element's own axes turned by more than tol radians? Covers a turn about any axis.</summary>
        public static bool BasisChanged(double[][] now, double[][] before, double tol)
        {
            if (now == null || before == null) return false;
            double limit = Math.Cos(Math.Max(tol, 0.0));
            for (int i = 0; i < 2; i++)
            {
                double dot = now[i][0] * before[i][0] + now[i][1] * before[i][1] + now[i][2] * before[i][2];
                if (dot < limit) return true;
            }
            return false;
        }

        public static bool AngleChanged(double? now, double? before, double tol)
        {
            if (now == null || before == null) return false;
            double difference = Math.Abs(now.Value - before.Value) % (2.0 * Math.PI);
            if (difference > Math.PI) difference = 2.0 * Math.PI - difference;
            return difference > tol;
        }

        /// <summary>The names whose value differs. Only names both sides carry are compared.</summary>
        public static List<string> ParamsChanged(Dictionary<string, string> now, Dictionary<string, string> before)
        {
            var result = new List<string>();
            if (now == null || before == null) return result;
            foreach (string name in now.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                string old;
                if (before.TryGetValue(name, out old) && now[name] != old) result.Add(name);
            }
            return result;
        }

        public static ArcChange Make(string kind, ArcItem item, double amount, ArcItem was)
        {
            return new ArcChange
            {
                Kind = kind,
                Key = item.Key,
                Eid = item.Eid,
                Category = item.Category,
                Type = item.Type,
                Centre = item.Centre,
                Size = item.Size,
                Was = was == null ? null : was.Centre,
                WasSize = was == null ? null : was.Size,
                MovedBy = amount,
            };
        }

        /// <summary>
        /// What happened to one element between the link and now, or null when it is the same to within the
        /// tolerances. The end points catch what a box cannot: a run re-routed inside the same envelope.
        /// </summary>
        public static ArcChange ComparePair(ArcItem now, ArcItem old, double moveTol, double sizeTol, double angleTol)
        {
            double shift = Distance(now.Centre, old.Centre);
            double grew = MaxSideChange(now.Size, old.Size);
            double endShift = EndsMoved(now.Ends, old.Ends);
            if (Math.Max(shift, endShift) > moveTol) return Make(Moved, now, Math.Max(shift, endShift), old);
            if (grew > sizeTol) return Make(Resized, now, grew, old);
            if (AngleChanged(now.Rot, old.Rot, angleTol) || BasisChanged(now.Basis, old.Basis, angleTol)) return Make(Rotated, now, 0.0, old);
            if (now.Flips != null && old.Flips != null && now.Flips != old.Flips) return Make(Flipped, now, 0.0, old);
            if (!string.Equals(now.Type, old.Type, StringComparison.Ordinal)) return Make(Retyped, now, 0.0, old);
            List<string> differing = ParamsChanged(now.Params, old.Params);
            if (differing.Count > 0)
            {
                ArcChange change = Make(Altered, now, 0.0, old);
                change.ParamsChanged = differing;
                return change;
            }
            return null;
        }

        // ------------------------------------------------------------------
        //  what the ids left over: the same thing in the same place
        // ------------------------------------------------------------------

        private static long Cell(double value, double size)
        {
            return (long)Math.Floor(value / size);
        }

        private static string CellKey(long x, long y, long z)
        {
            return x + "," + y + "," + z;
        }

        /// <summary>Same category and type, in the same place, the same size: the same element as far as a drawing goes.</summary>
        public static bool SameThing(ArcItem a, ArcItem b, double tol, double sizeTol)
        {
            if (!string.Equals(a.Category, b.Category, StringComparison.Ordinal)) return false;
            if (!string.Equals(a.Type, b.Type, StringComparison.Ordinal)) return false;
            if (Distance(a.Centre, b.Centre) > tol) return false;
            if (MaxSideChange(a.Size, b.Size) > sizeTol) return false;
            if (a.Ends != null && b.Ends != null && EndsMoved(a.Ends, b.Ends) > tol) return false;
            return true;
        }

        /// <summary>
        /// Takes out of both lists every new element that has a like-for-like element in the same place among the
        /// removed ones: deleted and redrawn where it was, or a model whose ids do not correspond at all. Neither is a
        /// change on a drawing. Bucketed by position, so it is never every element against every element.
        /// Returns how many pairs were taken out.
        /// </summary>
        public static int DropRedrawn(List<ArcItem> added, List<ArcItem> removed, double tol, double sizeTol)
        {
            if (added.Count == 0 || removed.Count == 0) return 0;
            double bucket = Math.Max(tol, 0.01);
            var index = new Dictionary<string, List<int>>();
            for (int i = 0; i < removed.Count; i++)
            {
                double[] c = removed[i].Centre;
                string key = CellKey(Cell(c[0], bucket), Cell(c[1], bucket), Cell(c[2], bucket));
                List<int> list;
                if (!index.TryGetValue(key, out list)) index[key] = list = new List<int>();
                list.Add(i);
            }
            var claimed = new HashSet<int>();
            var keptAdded = new List<ArcItem>();
            foreach (ArcItem item in added)
            {
                long cx = Cell(item.Centre[0], bucket), cy = Cell(item.Centre[1], bucket), cz = Cell(item.Centre[2], bucket);
                int found = -1;
                for (long dx = -1; dx <= 1 && found < 0; dx++)
                    for (long dy = -1; dy <= 1 && found < 0; dy++)
                        for (long dz = -1; dz <= 1 && found < 0; dz++)
                        {
                            List<int> list;
                            if (!index.TryGetValue(CellKey(cx + dx, cy + dy, cz + dz), out list)) continue;
                            foreach (int i in list)
                            {
                                if (claimed.Contains(i) || !SameThing(item, removed[i], tol, sizeTol)) continue;
                                found = i;
                                break;
                            }
                        }
                if (found < 0) keptAdded.Add(item);
                else claimed.Add(found);
            }
            if (claimed.Count == 0) return 0;
            var keptRemoved = new List<ArcItem>();
            for (int i = 0; i < removed.Count; i++)
                if (!claimed.Contains(i)) keptRemoved.Add(removed[i]);
            added.Clear();
            added.AddRange(keptAdded);
            removed.Clear();
            removed.AddRange(keptRemoved);
            return claimed.Count;
        }

        // ------------------------------------------------------------------
        //  projecting into the view
        // ------------------------------------------------------------------

        /// <summary>A model point in the view's own 2D frame, in feet.</summary>
        public static double[] Project(double[] point, double[] origin, double[] right, double[] up)
        {
            double dx = point[0] - origin[0], dy = point[1] - origin[1], dz = point[2] - origin[2];
            return new[] { dx * right[0] + dy * right[1] + dz * right[2], dx * up[0] + dy * up[1] + dz * up[2] };
        }

        private static double[] OneBox(double[] centre, double[] size, double[] origin, double[] right, double[] up)
        {
            double[] c = Project(centre, origin, right, up);
            double halfU = (Math.Abs(size[0] * right[0]) + Math.Abs(size[1] * right[1]) + Math.Abs(size[2] * right[2])) / 2.0;
            double halfV = (Math.Abs(size[0] * up[0]) + Math.Abs(size[1] * up[1]) + Math.Abs(size[2] * up[2])) / 2.0;
            return new[] { c[0] - halfU, c[1] - halfV, c[0] + halfU, c[1] + halfV };
        }

        /// <summary>
        /// The change's extent in view coordinates (u0, v0, u1, v1). Where the element was somewhere else in the link the
        /// box covers both positions: a cloud has to enclose where it went and where it left. limit is the view's crop:
        /// a position that is off the drawing is left out, so something that came in from outside the crop is clouded
        /// where it is, not right across the sheet to the crop's edge.
        /// </summary>
        public static double[] ItemBox(ArcChange change, double[] origin, double[] right, double[] up, double[] limit = null)
        {
            double[] box = OneBox(change.Centre, change.Size, origin, right, up);
            if (change.Was == null) return box;
            double[] was = OneBox(change.Was, change.WasSize ?? change.Size, origin, right, up);
            if (limit != null)
            {
                bool nowOn = BoxesTouch(box, limit, 0.0), wasOn = BoxesTouch(was, limit, 0.0);
                if (nowOn && !wasOn) return box;
                if (wasOn && !nowOn) return was;
            }
            return UnionBox(box, was);
        }

        /// <summary>
        /// Would this change show on the drawing this view makes? Only a move or a resize is judged, by how far it
        /// moved as projected onto the view: a pipe that went 300 straight up looks the same on a plan.
        /// </summary>
        public static bool VisibleInView(ArcChange change, double[] origin, double[] right, double[] up, double tol)
        {
            if (change.Kind != Moved && change.Kind != Resized) return true;
            if (change.Was == null) return true;
            double[] nowBox = OneBox(change.Centre, change.Size, origin, right, up);
            double[] wasBox = OneBox(change.Was, change.WasSize ?? change.Size, origin, right, up);
            double shift = 0.0;
            for (int i = 0; i < 4; i++) shift = Math.Max(shift, Math.Abs(nowBox[i] - wasBox[i]));
            return shift > tol;
        }

        public static double[] GrowBox(double[] box, double amount)
        {
            return new[] { box[0] - amount, box[1] - amount, box[2] + amount, box[3] + amount };
        }

        public static bool BoxesTouch(double[] a, double[] b, double gap)
        {
            return !(a[2] + gap < b[0] || b[2] + gap < a[0] || a[3] + gap < b[1] || b[3] + gap < a[1]);
        }

        public static double[] UnionBox(double[] a, double[] b)
        {
            return new[] { Math.Min(a[0], b[0]), Math.Min(a[1], b[1]), Math.Max(a[2], b[2]), Math.Max(a[3], b[3]) };
        }

        /// <summary>The part of a box inside a limit, or null when nothing of it is.</summary>
        public static double[] ClampBox(double[] box, double[] limit)
        {
            double[] result = { Math.Max(box[0], limit[0]), Math.Max(box[1], limit[1]), Math.Min(box[2], limit[2]), Math.Min(box[3], limit[3]) };
            return result[2] <= result[0] || result[3] <= result[1] ? null : result;
        }

        /// <summary>
        /// Groups the changes whose boxes come within gap of each other. Merging is transitive and repeated until
        /// nothing more merges, so a chain of changes along a run becomes one cloud. Largest group first.
        /// </summary>
        public static List<ArcGroup> Cluster(List<ArcChange> changes, List<double[]> boxes, double gap)
        {
            var groups = new List<ArcGroup>();
            for (int i = 0; i < changes.Count; i++)
            {
                var group = new ArcGroup { Box = boxes[i] };
                group.Members.Add(changes[i]);
                groups.Add(group);
            }
            bool merged = true;
            while (merged)
            {
                merged = false;
                var done = new List<ArcGroup>();
                var pending = new List<ArcGroup>(groups);
                while (pending.Count > 0)
                {
                    ArcGroup current = pending[0];
                    var rest = new List<ArcGroup>();
                    for (int i = 1; i < pending.Count; i++)
                    {
                        ArcGroup other = pending[i];
                        if (BoxesTouch(current.Box, other.Box, gap))
                        {
                            current.Box = UnionBox(current.Box, other.Box);
                            current.Members.AddRange(other.Members);
                            merged = true;
                        }
                        else rest.Add(other);
                    }
                    pending = rest;
                    done.Add(current);
                }
                groups = done;
            }
            return groups.OrderByDescending(g => g.Members.Count).ToList();
        }

        // ------------------------------------------------------------------
        //  which way the cloud's arcs bulge
        // ------------------------------------------------------------------

        /// <summary>Twice the signed area of a closed loop; positive is counter-clockwise.</summary>
        public static double LoopSignedArea(IList<double[]> points)
        {
            if (points.Count < 3) return 0.0;
            double total = 0.0;
            for (int i = 0; i < points.Count; i++)
            {
                double[] a = points[i], b = points[(i + 1) % points.Count];
                total += a[0] * b[1] - b[0] * a[1];
            }
            return total;
        }

        /// <summary>True when the loop has to be reversed to wind the way asked for.</summary>
        public static bool ShouldReverse(IList<double[]> points, bool wantCcw)
        {
            double area = LoopSignedArea(points);
            if (area == 0.0) return false;
            return (area > 0.0) != wantCcw;
        }

        // ------------------------------------------------------------------
        //  describing a cloud
        // ------------------------------------------------------------------

        private static readonly Dictionary<string, string> Singulars = new Dictionary<string, string>
        {
            { "pipes", "pipe" }, { "ducts", "duct" }, { "cable trays", "cable tray" }, { "conduits", "conduit" },
            { "wires", "wire" }, { "lines", "line" }, { "air terminals", "air terminal" }, { "sprinklers", "sprinkler" },
            { "pipe fittings", "pipe fitting" }, { "duct fittings", "duct fitting" },
            { "pipe accessories", "pipe accessory" }, { "duct accessories", "duct accessory" },
            { "cable tray fittings", "cable tray fitting" }, { "conduit fittings", "conduit fitting" },
            { "mechanical equipment", "mechanical equipment" }, { "electrical equipment", "electrical equipment" },
            { "electrical fixtures", "electrical fixture" }, { "lighting fixtures", "lighting fixture" },
            { "lighting devices", "lighting device" }, { "data devices", "data device" },
            { "fire alarm devices", "fire alarm device" }, { "communication devices", "communication device" },
            { "security devices", "security device" }, { "plumbing fixtures", "plumbing fixture" },
            { "generic models", "generic model" }, { "detail items", "detail item" },
            { "specialty equipment", "specialty equipment" }, { "flex pipes", "flex pipe" }, { "flex ducts", "flex duct" },
        };

        /// <summary>"Pipes" gives "pipe": Revit's category names are plural, and a comment about one of them reads better singular.</summary>
        public static string Singular(string category)
        {
            string lowered = (category ?? "").Trim().ToLowerInvariant();
            if (lowered.Length == 0) return "element";
            string special;
            if (Singulars.TryGetValue(lowered, out special)) return special;
            if (lowered.EndsWith("ies", StringComparison.Ordinal)) return lowered.Substring(0, lowered.Length - 3) + "y";
            if (lowered.EndsWith("ses", StringComparison.Ordinal) || lowered.EndsWith("xes", StringComparison.Ordinal))
                return lowered.Substring(0, lowered.Length - 2);
            if (lowered.EndsWith("s", StringComparison.Ordinal)) return lowered.Substring(0, lowered.Length - 1);
            return lowered;
        }

        private static string PluralName(string name)
        {
            if (name.EndsWith("equipment", StringComparison.Ordinal)) return name;
            if (name.EndsWith("y", StringComparison.Ordinal) && !name.EndsWith("ay", StringComparison.Ordinal) &&
                !name.EndsWith("ey", StringComparison.Ordinal) && !name.EndsWith("oy", StringComparison.Ordinal) &&
                !name.EndsWith("uy", StringComparison.Ordinal))
                return name.Substring(0, name.Length - 1) + "ies";
            if (name.EndsWith("s", StringComparison.Ordinal) || name.EndsWith("x", StringComparison.Ordinal) ||
                name.EndsWith("ch", StringComparison.Ordinal) || name.EndsWith("sh", StringComparison.Ordinal))
                return name + "es";
            return name + "s";
        }

        /// <summary>
        /// A short comment for a cloud, "3 pipes moved, cable tray added": grouped by category and kind, most numerous
        /// first, kept to what fits a schedule column.
        /// </summary>
        public static string Describe(List<ArcChange> changes, int limit)
        {
            if (changes == null || changes.Count == 0) return "";
            var counts = new Dictionary<string, int>();
            var order = new List<string[]>();
            foreach (ArcChange change in changes)
            {
                string key = change.Category + "\n" + change.Kind;
                int n;
                if (counts.TryGetValue(key, out n)) counts[key] = n + 1;
                else
                {
                    counts[key] = 1;
                    order.Add(new[] { change.Category, change.Kind });
                }
            }
            Func<string[], int> count = pair => counts[pair[0] + "\n" + pair[1]];
            Func<string[], int> place = pair =>
            {
                int i = Array.IndexOf(KindOrder, pair[1]);
                return i < 0 ? KindOrder.Length : i;
            };
            List<string[]> ranked = order.OrderByDescending(count).ThenBy(place).ThenBy(pair => pair[0], StringComparer.Ordinal).ToList();

            var parts = new List<string>();
            foreach (string[] pair in ranked.Take(Math.Max(1, limit)))
            {
                int n = count(pair);
                string name = Singular(pair[0]);
                string part = n > 1 ? n + " " + PluralName(name) + " " + pair[1] : name + " " + pair[1];
                if (pair[1] == Altered)
                {
                    var fields = new List<string>();
                    foreach (ArcChange change in changes)
                    {
                        if (change.Category != pair[0] || change.Kind != pair[1] || change.ParamsChanged == null) continue;
                        foreach (string field in change.ParamsChanged)
                            if (!fields.Contains(field)) fields.Add(field);
                    }
                    if (fields.Count > 0) part += " (" + string.Join(", ", fields.Take(2)) + ")";
                }
                parts.Add(part);
            }
            if (ranked.Count > limit) parts.Add("and " + (ranked.Count - limit) + " more");
            string text = string.Join(", ", parts);
            return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
        }
    }
}
