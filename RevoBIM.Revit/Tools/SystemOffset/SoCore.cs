using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.SystemOffset
{
    /// <summary>
    /// One offset, break, route or clash: what happened. Two lists, and the difference decides whether the user ever sees a
    /// window - notes are what happened (a clean offset produces several and stays silent), problems are what did not go the way
    /// it should.
    /// </summary>
    public sealed class SoRecord
    {
        public bool Ok;
        public long ElementId;
        public string Kind = "";
        public List<string> Notes = new List<string>();
        public List<string> Problems = new List<string>();
        public List<long> Created = new List<long>();
        public string Reason = "";
        public double DistanceMm;
        public double AngleDeg = 45.0;
        public string Direction = "";
        public string Mode = SoModel.ModeJog;
        public int Fittings;

        public void Note(string text) { Notes.Add(text); }
        public void Problem(string text) { Problems.Add(text); }

        public SoRecord Copy()
        {
            var other = (SoRecord)MemberwiseClone();
            other.Notes = new List<string>(Notes);
            other.Problems = new List<string>(Problems);
            other.Created = new List<long>(Created);
            return other;
        }

        public string Describe()
        {
            return (Ok ? "ok" : "refused") + " | " + Kind + " " + ElementId + " | mode " + Mode +
                   (Mode != "click" ? " | " + SoCore.F0(DistanceMm) + "mm " + Direction + " at " + SoCore.G(AngleDeg) + " deg" : "") +
                   " | fittings " + Fittings + " | created " + string.Join(",", Created) +
                   (string.IsNullOrEmpty(Reason) ? "" : " | reason: " + Reason.Replace("\n", " ")) +
                   (Problems.Count > 0 ? " | problems: " + string.Join(" / ", Problems) : "") +
                   (Notes.Count > 0 ? " | notes: " + string.Join(" / ", Notes) : "");
        }
    }

    /// <summary>The whole offset worked out, or why it cannot be done (plan_offset).</summary>
    public sealed class SoPlan
    {
        public bool Ok;
        public string Reason = "";
        public double DistanceMm, AngleDeg, RunBackMm, MiddleMm, SpanMm, NeededMm;
        public int Bends;
        public bool Square;
    }

    /// <summary>A run on, a rise and a landing fitted into the room there is (fit_level_change).</summary>
    public sealed class SoFit
    {
        public bool Ok;
        public string Reason = "";
        public double LeadMm, AngleDeg, RiseRunMm, LandingMm;
        public List<string> Changed = new List<string>();
    }

    /// <summary>Where the next corner goes, or why it cannot (plan_corner).</summary>
    public sealed class SoStep
    {
        public bool Ok;
        public string Reason = "";
        public bool Straight;
        public XYZ Corner, Target, Direction;
        public double AngleDeg, KeptMm, LegMm;
    }

    /// <summary>Which way to go round a clash, and how far (choose_escape).</summary>
    public sealed class SoEscape
    {
        public string Direction;
        public double DistanceMm;
        public bool Preferred;
        public double CheapestMm;
    }

    /// <summary>
    /// System Offset - version, settings and the offset arithmetic (port of so_core.py 5.5.0). Settings are plain key=value text at
    /// %APPDATA%\RevoBIM\system_offset.txt, shared with the pyRevit version. Pure arithmetic on XYZ; nothing here writes the model.
    /// </summary>
    public static class SoCore
    {
        public const string Version = "5.5.1";
        public const string ToolName = "System Offset";

        public const double MmPerFt = 304.8;
        public static double MmToFt(double value) { return value / MmPerFt; }
        public static double FtToMm(double value) { return value * MmPerFt; }

        public const double MinSegmentMm = 10.0;     // shortest straight piece allowed
        public const double ConnTolMm = 25.0;        // connector search radius
        public const double AngleStep = 5.0;         // bend angles are multiples of five degrees
        public const double ParallelTol = 1.0e-6;
        public const double RoundMm = 5.0;
        public const double MinOffsetMm = 25.0;
        public static readonly double[] AllowedAngles = { 22.5, 30.0, 45.0, 60.0, 90.0 };
        public static readonly string[] Directions = { "up", "down", "left", "right" };

        public const double MinLegMm = MinSegmentMm;
        public const double StraightTolMm = 5.0;
        public const double ParallelDeg = 0.5;
        public const double FlatGrade = 0.0005;     // below this a run counts as level (1:2000)

        public static string F0(double v) { return v.ToString("0", CultureInfo.InvariantCulture); }
        public static string F1(double v) { return v.ToString("0.0", CultureInfo.InvariantCulture); }
        public static string F2(double v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
        public static string G(double v) { return v.ToString("0.######", CultureInfo.InvariantCulture); }

        // ------------------------------------------------------------------ settings

        public const int SettingsVersion = 5;

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", SettingsVersion.ToString(CultureInfo.InvariantCulture) },
            { "width_factor", "1.0" },
            { "angle", "45" },
            { "theme", "revit" },
            // Clash Offset's own, set in that tool's window where the number can be seen against the clash
            { "clash_clearance", "50" },
            { "clash_lead", "100" },
        };

        /// <summary>v4 dropped the direction, distance mode and reporting keys; the width factor has moved twice.</summary>
        private static readonly Dictionary<int, string[]> Migrations = new Dictionary<int, string[]>
        {
            { 4, new[] { "width_factor", "angle" } },
            { 5, new[] { "width_factor" } },
        };

        public static string SettingsPath() { return Path.Combine(RevoBuild.DataDir(), "system_offset.txt"); }
        public static string DebugPath(string tool) { return Path.Combine(RevoBuild.DataDir(), tool + "_debug.txt"); }
        public static string ErrorPath(string tool) { return Path.Combine(RevoBuild.DataDir(), tool + "_last_error.txt"); }

        public static Dictionary<string, string> LoadSettings()
        {
            var values = new Dictionary<string, string>(Defaults);
            var found = new Dictionary<string, string>();
            try
            {
                if (!File.Exists(SettingsPath())) return values;
                foreach (string raw in File.ReadAllText(SettingsPath(), Encoding.UTF8).Split('\n'))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.IndexOf('=') < 0) continue;
                    int eq = line.IndexOf('=');
                    found[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            catch (Exception)
            {
                return values;
            }
            int was;
            string saved;
            if (!found.TryGetValue("settings_version", out saved) || !int.TryParse(string.IsNullOrEmpty(saved) ? "0" : saved, out was)) was = 0;
            var reset = new HashSet<string>();
            foreach (KeyValuePair<int, string[]> m in Migrations)
                if (was < m.Key) foreach (string key in m.Value) reset.Add(key);
            foreach (string key in Defaults.Keys)
            {
                if (reset.Contains(key)) continue;
                if (found.ContainsKey(key)) values[key] = found[key];
            }
            values["settings_version"] = SettingsVersion.ToString(CultureInfo.InvariantCulture);
            return values;
        }

        public static bool SaveSettings(Dictionary<string, string> values)
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                var merged = new Dictionary<string, string>(Defaults);
                if (values != null) foreach (KeyValuePair<string, string> p in values) merged[p.Key] = p.Value;
                merged["settings_version"] = SettingsVersion.ToString(CultureInfo.InvariantCulture);
                var lines = new List<string> { "# RevoBIM System Offset settings", "# One key=value per line. Delete a line to take its default." };
                foreach (string key in merged.Keys.OrderBy(k => k, StringComparer.Ordinal)) lines.Add(key + "=" + merged[key]);
                File.WriteAllText(SettingsPath(), string.Join("\n", lines) + "\n", new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string Get(Dictionary<string, string> settings, string key)
        {
            string v;
            if (settings != null && settings.TryGetValue(key, out v)) return v ?? "";
            return Defaults.TryGetValue(key, out v) ? v : "";
        }

        public static double AsFloat(string value, double fallback)
        {
            double v;
            return double.TryParse((value ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public static string Describe(Dictionary<string, string> settings)
        {
            return string.Join(" ", settings.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value));
        }

        // ------------------------------------------------------------------ arithmetic

        /// <summary>Bend angles are multiples of five degrees, held between the smallest and largest the tool offers.</summary>
        public static double SnapAngle(double number)
        {
            if (double.IsNaN(number)) return 45.0;
            number = Math.Round(number / AngleStep, MidpointRounding.ToEven) * AngleStep;
            if (number < AllowedAngles[0]) return AllowedAngles[0];
            if (number > 90.0) return 90.0;
            return number;
        }

        public static double SnapAngle(string value)
        {
            double number;
            if (!double.TryParse((value ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number)) return 45.0;
            return SnapAngle(number);
        }

        /// <summary>Round an offset distance up to the nearest step.</summary>
        public static double RoundTo(double valueMm, double stepMm)
        {
            if (stepMm <= 0) return valueMm;
            return Math.Ceiling(valueMm / stepMm) * stepMm;
        }

        /// <summary>Each bend eats d / tan(a) of run along the axis: zero at 90 degrees, d at 45.</summary>
        public static double RunBackMm(double distanceMm, double angleDeg)
        {
            if (angleDeg >= 90.0 - 1.0e-9) return 0.0;
            double tangent = Math.Tan(angleDeg * Math.PI / 180.0);
            if (Math.Abs(tangent) < ParallelTol) return 0.0;
            return Math.Abs(distanceMm / tangent);
        }

        /// <summary>How far apart the two clicks have to be. A jog pays twice, a break once.</summary>
        public static double MinimumSpanMm(double distanceMm, double angleDeg, double minSegmentMm = MinSegmentMm, int bends = 2)
        {
            return bends * RunBackMm(distanceMm, angleDeg) + minSegmentMm;
        }

        public static SoPlan PlanOffset(double distanceMm, double angleDeg, double spanMm, double minSegmentMm = MinSegmentMm, int bends = 2)
        {
            double distance = Math.Abs(distanceMm), angle = SnapAngle(angleDeg), span = Math.Abs(spanMm);
            if (distance <= 0.0) return new SoPlan { Ok = false, Reason = "The offset distance works out at zero." };
            double needed = MinimumSpanMm(distance, angle, minSegmentMm, bends);
            // tan(45 degrees) is 0.9999999999999999: a run with exactly enough room must not be refused
            if (span < needed - 1.0e-6)
                return new SoPlan
                {
                    Ok = false,
                    NeededMm = needed,
                    SpanMm = span,
                    Reason = "The two clicks are " + F0(span) + "mm apart and a " + F0(distance) + "mm offset at " + F0(angle) + " degrees needs " +
                             F0(needed) + "mm. Move them " + F0(needed - span) + "mm further apart, drop the offset, or use 90 degree bends.",
                };
            double back = RunBackMm(distance, angle);
            return new SoPlan
            {
                Ok = true, DistanceMm = distance, AngleDeg = angle, RunBackMm = back, Bends = bends, MiddleMm = span - bends * back,
                SpanMm = span, Square = angle >= 90.0 - 1.0e-9,
            };
        }

        /// <summary>The distance the prompt opens with: a multiple of the service's width, rounded up onto the 5mm grid, never under the floor.</summary>
        public static double OffsetDistanceMm(Dictionary<string, string> settings, double widthMm)
        {
            double factor = AsFloat(Get(settings, "width_factor"), 1.0);
            double raw = factor * widthMm;
            if (raw < MinOffsetMm) raw = MinOffsetMm;
            return RoundTo(raw, RoundMm);
        }

        /// <summary>The largest offset the two clicks leave room for; null for a square offset (no limit).</summary>
        public static double? MaxOffsetMm(double spanMm, double angleDeg, int bends = 2)
        {
            double angle = SnapAngle(angleDeg);
            if (angle >= 90.0 - 1.0e-9) return null;
            double room = spanMm - MinSegmentMm;
            if (room <= 0.0) return 0.0;
            return room * Math.Tan(angle * Math.PI / 180.0) / bends;
        }

        /// <summary>Are these run directions all parallel (sign ignored)? worst is the worst angle between them, in degrees.</summary>
        public static bool AxesParallel(IEnumerable<XYZ> axes, out double worstDeg, double toleranceDeg = ParallelDeg)
        {
            List<XYZ> list = axes.Where(a => a != null).ToList();
            worstDeg = 0.0;
            if (list.Count < 2) return true;
            double limit = Math.Cos(toleranceDeg * Math.PI / 180.0);
            double worst = 1.0;
            foreach (XYZ other in list.Skip(1))
            {
                double dot = Math.Abs(list[0].DotProduct(other));
                if (dot < worst) worst = dot;
            }
            worst = Math.Max(-1.0, Math.Min(1.0, worst));
            worstDeg = Math.Acos(worst) * 180.0 / Math.PI;
            return worst >= limit;
        }

        /// <summary>Where two lines in a plane cross, or null where they are parallel.</summary>
        public static XYZ IntersectInPlane(XYZ pointA, XYZ directionA, XYZ pointB, XYZ directionB, XYZ normal)
        {
            double across = directionA.CrossProduct(directionB).DotProduct(normal);
            if (Math.Abs(across) < ParallelTol) return null;
            XYZ offset = pointB - pointA;
            double along = offset.CrossProduct(directionB).DotProduct(normal) / across;
            return pointA + directionA.Multiply(along);
        }

        /// <summary>Rise per unit of PLAN length (what a fall of 1:60 means). Null for a vertical run.</summary>
        public static double? Gradient(XYZ axis, XYZ up)
        {
            double rise = axis.DotProduct(up);
            XYZ flat = axis - up.Multiply(rise);
            double length = flat.GetLength();
            if (length < ParallelTol) return null;
            return rise / length;
        }

        public static bool IsSloped(double? grade) { return grade != null && Math.Abs(grade.Value) > FlatGrade; }

        /// <summary>Give a plan position its level, falling from a start.</summary>
        public static XYZ WithFall(XYZ start, XYZ planPoint, XYZ up, double grade)
        {
            XYZ across = planPoint - start;
            across = across - up.Multiply(across.DotProduct(up));
            return start + across + up.Multiply(across.GetLength() * grade);
        }

        /// <summary>How far low a true-gradient jog would arrive: 2d(1/sin - 1/tan) of extra plan length at the gradient.</summary>
        public static double JogFallShortfall(double distanceMm, double angleDeg, double? grade)
        {
            if (!IsSloped(grade)) return 0.0;
            double angle = SnapAngle(angleDeg) * Math.PI / 180.0;
            if (Math.Abs(Math.Sin(angle)) < ParallelTol) return 0.0;
            double extra = 2.0 * Math.Abs(distanceMm) * (1.0 / Math.Sin(angle) - 1.0 / Math.Tan(angle));
            return Math.Abs(grade.Value) * extra;
        }

        /// <summary>A fall as engineers write it.</summary>
        public static string DescribeGradient(double? grade)
        {
            if (!IsSloped(grade)) return "level";
            return "1:" + F0(1.0 / Math.Abs(grade.Value));
        }

        /// <summary>Where a run ends after gaining a height at an angle: height / tan(angle) of plan run.</summary>
        public static XYZ RiseStep(XYZ start, XYZ planDirection, XYZ up, double heightMm, double angleDeg, bool goingUp)
        {
            double angle = angleDeg == 0 ? 45.0 : angleDeg;
            double riseMm = Math.Abs(heightMm) * (goingUp ? 1.0 : -1.0);
            double planMm = 0.0;
            if (angle < 90.0 - 1.0e-9)
            {
                double tangent = Math.Tan(angle * Math.PI / 180.0);
                if (Math.Abs(tangent) > ParallelTol) planMm = Math.Abs(heightMm) / tangent;
            }
            return start + planDirection.Multiply(MmToFt(planMm)) + up.Multiply(MmToFt(riseMm));
        }

        public static double SnapToRange(double angleDeg)
        {
            if (double.IsNaN(angleDeg)) return 45.0;
            return Math.Max(1.0, Math.Min(90.0, angleDeg));
        }

        /// <summary>How much run a rise eats, in plan.</summary>
        public static double RisePlanRunMm(double heightMm, double angleDeg)
        {
            double angle = angleDeg == 0 ? 45.0 : angleDeg;
            if (angle >= 90.0 - 1.0e-9) return 0.0;
            double tangent = Math.Tan(angle * Math.PI / 180.0);
            if (Math.Abs(tangent) < ParallelTol) return 0.0;
            return Math.Abs(heightMm) / tangent;
        }

        /// <summary>
        /// Fit a run on, a rise and a landing into the room there is. The height is never given up: the run on shortens, then the
        /// angle steepens up to a square riser. Only a click with less than two short pieces' worth of room is refused.
        /// </summary>
        public static SoFit FitLevelChange(double totalMm, double heightMm, double angleDeg, double leadMm, double minMm = MinLegMm)
        {
            double height = Math.Abs(heightMm), angle = SnapToRange(angleDeg), lead = Math.Max(0.0, leadMm), floor = minMm;
            if (totalMm < 2.0 * floor)
                return new SoFit { Ok = false, Reason = "The click is only " + F0(totalMm) + "mm along the run, which is not enough to turn in at all. Click further along." };
            var fit = new SoFit { Ok = true };
            double run = RisePlanRunMm(height, angle);
            if (run > totalMm - 2.0 * floor + 1.0e-9)
            {
                double room = totalMm - 2.0 * floor;
                angle = Math.Min(90.0, Math.Atan2(height, room) * 180.0 / Math.PI);
                run = RisePlanRunMm(height, angle);
                fit.Changed.Add("steepened to " + F1(angle) + " degrees");
            }
            double spare = totalMm - run;
            if (lead + floor > spare + 1.0e-9)
            {
                lead = Math.Max(0.0, spare - floor);
                fit.Changed.Add("ran on " + F0(lead) + "mm instead");
            }
            fit.LeadMm = lead;
            fit.AngleDeg = angle;
            fit.RiseRunMm = run;
            fit.LandingMm = spare - lead;
            return fit;
        }

        // ------------------------------------------------------------------ clashes

        /// <summary>What a clash should be walked around, by the shape of the thing in the way. A preference, not a rule.</summary>
        public static readonly Dictionary<string, string[]> EscapeOrder = new Dictionary<string, string[]>
        {
            { "column", new[] { "left", "right", "down", "up" } },
            { "beam", new[] { "down", "up", "left", "right" } },
            { "slab", new[] { "down", "up", "left", "right" } },
            { "wall", new[] { "left", "right", "up", "down" } },
            { "service", new[] { "down", "up", "left", "right" } },
            { "", new[] { "down", "up", "left", "right" } },
        };

        /// <summary>How much dearer than the cheapest way out a preferred one may be and still be taken.</summary>
        public const double EscapeTolerance = 0.35;

        /// <summary>How far a set of points reaches, either way along a line (mm from the origin), or null.</summary>
        public static double[] SpanAlong(IList<XYZ> points, XYZ origin, XYZ direction)
        {
            if (points == null || points.Count == 0) return null;
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (XYZ point in points)
            {
                double r = (point - origin).DotProduct(direction);
                if (r < lo) lo = r;
                if (r > hi) hi = r;
            }
            return new[] { FtToMm(lo), FtToMm(hi) };
        }

        /// <summary>How far a service's own body sticks out, one way (a 600 x 300 duct is 150 up and 300 sideways).</summary>
        public static double? HalfExtent(IList<XYZ> points, XYZ centre, XYZ direction)
        {
            double[] reach = SpanAlong(points, centre, direction);
            if (reach == null) return null;
            return Math.Max(0.0, reach[1]);
        }

        /// <summary>Which way to go round, and how far: the preferred way for the shape, unless it costs far more than the cheapest.</summary>
        public static SoEscape ChooseEscape(Dictionary<string, double?> required, string kind, double tolerance = EscapeTolerance)
        {
            var viable = (required ?? new Dictionary<string, double?>()).Where(p => p.Value != null && p.Value.Value > 0.0)
                                                                         .ToDictionary(p => p.Key, p => p.Value.Value);
            if (viable.Count == 0) return null;
            double cheapest = viable.Values.Min();
            double limit = cheapest * (1.0 + tolerance) + 1.0;
            string[] order;
            if (!EscapeOrder.TryGetValue(kind ?? "", out order)) order = EscapeOrder[""];
            foreach (string key in order)
                if (viable.ContainsKey(key) && viable[key] <= limit)
                    return new SoEscape { Direction = key, DistanceMm = viable[key], Preferred = true, CheapestMm = cheapest };
            string best = viable.OrderBy(p => p.Value).First().Key;
            return new SoEscape { Direction = best, DistanceMm = viable[best], Preferred = false, CheapestMm = cheapest };
        }

        /// <summary>Where to cut so the offset middle clears the obstruction: back by a bend's worth plus the lead each side.</summary>
        public static double[] ClashCuts(double alongMinMm, double alongMaxMm, double distanceMm, double angleDeg, double leadMm)
        {
            double back = RunBackMm(distanceMm, angleDeg);
            return new[] { alongMinMm - leadMm - back, alongMaxMm + leadMm + back };
        }

        /// <summary>Which of two pieces lies behind and which ahead, measured (BreakCurve does not say which half it returns).</summary>
        public static int[] HalvesInOrder(XYZ firstPoint, XYZ secondPoint, XYZ origin, XYZ direction)
        {
            double first = (firstPoint - origin).DotProduct(direction), second = (secondPoint - origin).DotProduct(direction);
            return first <= second ? new[] { 0, 1 } : new[] { 1, 0 };
        }

        /// <summary>"Forwards" along a run is the way it reads on screen: left to right, then bottom to top.</summary>
        public static XYZ TravelDirection(XYZ axis, XYZ screenRight, XYZ screenUp)
        {
            foreach (XYZ reference in new[] { screenRight, screenUp })
            {
                if (reference == null) continue;
                double along = axis.DotProduct(reference);
                if (Math.Abs(along) > 1.0e-6) return along > 0 ? axis : axis.Negate();
            }
            return axis;
        }

        /// <summary>The vector to the right of somebody walking the run, or null for a vertical run.</summary>
        public static XYZ SideOfTravel(XYZ axis, XYZ upWorld, XYZ screenRight, XYZ screenUp)
        {
            XYZ forwards = TravelDirection(axis, screenRight, screenUp);
            XYZ side = forwards.CrossProduct(upWorld);
            if (side.GetLength() < ParallelTol) return null;
            return side.Normalize();
        }

        /// <summary>
        /// One corner of a route, offset sideways: both legs shifted square to themselves and the corner where they cross, so the
        /// outer strand of a bank turns later than the inner one and the diagonals keep the spacing.
        /// </summary>
        public static XYZ OffsetCorner(XYZ corner, XYZ legIn, XYZ legOut, XYZ normal, double lateral, double throughPlane = 0.0)
        {
            XYZ first = corner + normal.CrossProduct(legIn).Multiply(lateral);
            XYZ second = corner + normal.CrossProduct(legOut).Multiply(lateral);
            XYZ crossing = IntersectInPlane(first, legIn, second, legOut, normal) ?? first;
            return crossing + normal.Multiply(throughPlane);
        }

        /// <summary>A free end of a route, offset sideways.</summary>
        public static XYZ OffsetEnd(XYZ point, XYZ leg, XYZ normal, double lateral, double throughPlane = 0.0)
        {
            return point + normal.CrossProduct(leg).Multiply(lateral) + normal.Multiply(throughPlane);
        }

        /// <summary>Every corner of a route, offset sideways. legs holds one more than corners.</summary>
        public static List<XYZ> BankCorners(IList<XYZ> corners, IList<XYZ> legs, XYZ normal, double lateral, double throughPlane = 0.0)
        {
            var list = new List<XYZ>();
            for (int i = 0; i < corners.Count; i++) list.Add(OffsetCorner(corners[i], legs[i], legs[i + 1], normal, lateral, throughPlane));
            return list;
        }

        /// <summary>A run's position in a bank, split into the part in the routing plane (lateral) and square out of it.</summary>
        public static void BankSplit(XYZ offset, XYZ direction, XYZ sideways, XYZ normal, out double lateral, out double throughPlane)
        {
            XYZ square = offset - direction.Multiply(offset.DotProduct(direction));
            lateral = square.DotProduct(sideways);
            throughPlane = square.DotProduct(normal);
        }

        /// <summary>One strand of a bank, beside the leader: the offset corner and the offset end.</summary>
        public static XYZ[] StrandRoute(XYZ corner, XYZ target, XYZ legIn, XYZ legOut, XYZ normal, double lateral, double throughPlane)
        {
            return new[] { OffsetCorner(corner, legIn, legOut, normal, lateral, throughPlane), OffsetEnd(target, legOut, normal, lateral, throughPlane) };
        }

        /// <summary>
        /// Where the next corner goes, or why it cannot. The corner is the click projected back onto the length's own axis, set back
        /// by sideways / tan(angle) for a bend under 90 degrees; with a length given, the click only sets the corner and the side.
        /// </summary>
        public static SoStep PlanCorner(XYZ anchorStart, XYZ direction, XYZ target, double angleDeg = 90.0, double? legMm = null)
        {
            double angle = angleDeg == 0 ? 90.0 : angleDeg;
            double reach = (target - anchorStart).DotProduct(direction);
            XYZ sideways = target - (anchorStart + direction.Multiply(reach));
            double sidewaysMm = FtToMm(sideways.GetLength());

            if (legMm != null && legMm.Value != 0)
            {
                double keptMm = FtToMm(reach);
                if (keptMm < MinLegMm) return new SoStep { Ok = false, KeptMm = keptMm, Reason = NoRoom(keptMm, angle, 0.0) };
                XYZ corner = anchorStart + direction.Multiply(reach);
                if (sidewaysMm < StraightTolMm)
                {
                    XYZ ahead = corner + direction.Multiply(MmToFt(legMm.Value));
                    return new SoStep { Ok = true, Straight = true, Corner = ahead, Target = ahead, Direction = direction, AngleDeg = angle, KeptMm = keptMm, LegMm = legMm.Value };
                }
                double radians = angle * Math.PI / 180.0;
                XYZ turned = direction.Multiply(Math.Cos(radians)) + sideways.Normalize().Multiply(Math.Sin(radians));
                return new SoStep
                {
                    Ok = true, Straight = false, Corner = corner, Target = corner + turned.Multiply(MmToFt(legMm.Value)), Direction = turned.Normalize(),
                    AngleDeg = angle, KeptMm = keptMm, LegMm = legMm.Value,
                };
            }

            if (sidewaysMm < StraightTolMm)
            {
                double keptMm = FtToMm(reach);
                if (keptMm < MinLegMm) return new SoStep { Ok = false, KeptMm = keptMm, Reason = NoRoom(keptMm, angle, 0.0) };
                return new SoStep { Ok = true, Straight = true, Corner = target, Target = target, Direction = direction, AngleDeg = angle, KeptMm = keptMm, LegMm = 0.0 };
            }
            if (sidewaysMm < MinLegMm)
                return new SoStep
                {
                    Ok = false, KeptMm = FtToMm(reach), LegMm = sidewaysMm,
                    Reason = "That is only " + F0(sidewaysMm) + "mm off the run - too short a leg to bend into. Click further out, or straight along it.",
                };

            // a turn of less than a right angle has to start BEFORE the click's own station, by sideways / tan(angle)
            double backMm = 0.0;
            if (angle < 90.0 - 1.0e-9)
            {
                double tangent = Math.Tan(angle * Math.PI / 180.0);
                if (Math.Abs(tangent) > ParallelTol) backMm = sidewaysMm / tangent;
            }
            XYZ cornerPoint = anchorStart + direction.Multiply(reach - MmToFt(backMm));
            double kept = FtToMm(reach) - backMm;
            if (kept < MinLegMm) return new SoStep { Ok = false, KeptMm = kept, LegMm = sidewaysMm, Reason = NoRoom(kept, angle, backMm) };
            XYZ leg = target - cornerPoint;
            return new SoStep
            {
                Ok = true, Straight = false, Corner = cornerPoint, Target = target, Direction = leg.Normalize(), AngleDeg = angle, KeptMm = kept,
                LegMm = FtToMm(leg.GetLength()),
            };
        }

        private static string NoRoom(double keptMm, double angle, double backMm)
        {
            if (backMm > 0.0)
                return "A " + angle.ToString("0.###", CultureInfo.InvariantCulture) + " degree bend has to start " + F0(backMm) + "mm before the click to arrive at it, which leaves " +
                       F0(keptMm) + "mm of run - a bend needs " + F0(MinLegMm) + "mm to sit on. Click further along, or take a squarer angle.";
            return "That corner would land " + F0(keptMm) + "mm from the start of the length it has to cut, and a bend needs at least " + F0(MinLegMm) +
                   "mm to sit on. Click further along.";
        }

        /// <summary>Only a refusal or a real problem opens the results window; notes never do.</summary>
        public static bool NeedsReporting(IEnumerable<SoRecord> records)
        {
            return (records ?? Enumerable.Empty<SoRecord>()).Any(r => !r.Ok || r.Problems.Count > 0);
        }

        public static List<SoRecord> WorthShowing(IEnumerable<SoRecord> records)
        {
            return (records ?? Enumerable.Empty<SoRecord>()).Where(r => !r.Ok || r.Problems.Count > 0).ToList();
        }

        public static string DescribeRun(double distanceMm, double angleDeg, string direction)
        {
            return F0(distanceMm) + "mm " + direction + " at " + F0(angleDeg) + " degrees";
        }
    }
}
