using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.MepLink
{
    /// <summary>
    /// MEP Link - settings (port of the settings part of mep_link_core.py). Plain key=value text at %APPDATA%\RevoBIM\mep_link.txt,
    /// shared with the pyRevit version. A missing or damaged file falls back to the defaults key by key.
    /// </summary>
    public static class MlSettings
    {
        /// <summary>The tool's version: pyRevit 2.4.0, ported. 2.5.1: joints that hold when the run is moved.</summary>
        public const string Version = "2.5.1";

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "riser_angle", "90" },        // 90 / 45 / a number
            { "corner_angle", "90" },
            { "align_mode", "xy" },         // xy / z / both
            { "report", "problems" },       // problems / always / never
            { "keep_going", "yes" },        // keep picking pairs until Escape
        };

        public static string SettingsPath() { return Path.Combine(RevoBuild.DataDir(), "mep_link.txt"); }
        public static string DebugPath() { return Path.Combine(RevoBuild.DataDir(), "mep_link_debug.txt"); }
        public static string ErrorPath() { return Path.Combine(RevoBuild.DataDir(), "mep_link_last_error.txt"); }

        public static Dictionary<string, string> Load()
        {
            var values = new Dictionary<string, string>(Defaults);
            try
            {
                if (!File.Exists(SettingsPath())) return values;
                foreach (string raw in File.ReadAllLines(SettingsPath(), Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.IndexOf('=') < 0) continue;
                    int eq = line.IndexOf('=');
                    string key = line.Substring(0, eq).Trim();
                    if (values.ContainsKey(key)) values[key] = line.Substring(eq + 1).Trim();
                }
            }
            catch (Exception)
            {
            }
            return values;
        }

        public static bool Save(Dictionary<string, string> values)
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                var sb = new StringBuilder("# RevoBIM PY - MEP Link settings\n");
                foreach (string key in values.Keys.OrderBy(k => k, StringComparer.Ordinal)) sb.Append(key).Append('=').Append(values[key]).Append('\n');
                File.WriteAllText(SettingsPath(), sb.ToString(), new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string Get(Dictionary<string, string> values, string key)
        {
            string v;
            if (values != null && values.TryGetValue(key, out v)) return v;
            return Defaults.TryGetValue(key, out v) ? v : "";
        }

        /// <summary>To the nearest five degrees, kept inside 5 - 90.</summary>
        public static double RoundAngle(double angle)
        {
            double stepped = Math.Round(angle / MlEngine.AngleStep, MidpointRounding.AwayFromZero) * MlEngine.AngleStep;
            return Math.Max(MlEngine.AngleStep, Math.Min(90.0, stepped));
        }

        /// <summary>An angle setting as a number, rounded to five degrees, so a file edited by hand cannot put an odd angle into the model.</summary>
        public static double Angle(Dictionary<string, string> values, string key)
        {
            double angle;
            if (!double.TryParse(Get(values, key).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out angle)) return 90.0;
            if (angle <= 0 || angle > 90) return 90.0;
            return RoundAngle(angle);
        }

        /// <summary>Python's "{0:g}" for the angles and numbers written back.</summary>
        public static string G(double value)
        {
            return value.ToString("0.#####", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The per-run debug file: build line, the settings, then one line per pick pair and every quiet failure.</summary>
    public sealed class MlLog
    {
        private readonly StringBuilder text = new StringBuilder();

        public MlLog(string command, Dictionary<string, string> settings)
        {
            Add("MEP Link v" + MlSettings.Version + " | " + command + " | " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            Add(RevoBuild.Info());
            Add("settings: " + string.Join(" ", settings.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)));
        }

        public void Add(string line) { text.Append(line).Append('\n'); }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(MlSettings.DebugPath(), text.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>Dismisses Revit's dialogs while the tool tries a connection that may be rolled back; the outcome is reported once at the end.</summary>
    internal sealed class MlQuietFailures : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            IList<FailureMessageAccessor> messages;
            try { messages = accessor.GetFailureMessages(); } catch (Exception) { return FailureProcessingResult.Continue; }
            bool hasError = false;
            foreach (FailureMessageAccessor failure in messages)
            {
                FailureSeverity severity;
                try { severity = failure.GetSeverity(); } catch (Exception) { severity = FailureSeverity.Warning; }
                if (severity == FailureSeverity.Warning)
                {
                    try { accessor.DeleteWarning(failure); } catch (Exception) { }
                }
                else hasError = true;
            }
            return hasError ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }

    /// <summary>Straight pipes, ducts, cable trays and conduits only.</summary>
    internal sealed class MlCurveFilter : ISelectionFilter
    {
        public bool AllowElement(Element element) { return MlEngine.IsMepCurve(element); }
        public bool AllowReference(Reference reference, XYZ position) { return false; }
    }

    /// <summary>
    /// MEP Link - geometry, connectivity and the routines behind Riser Link, Corner Link and Centreline Snap (port of
    /// mep_link_core.py 2.4.0). One engine per command run, pointed at the active document.
    /// </summary>
    public sealed class MlEngine
    {
        public const double Ft = 304.8;
        public static double Mm(double value) { return value / Ft; }
        public static double FtToMm(double value) { return value * Ft; }

        private static readonly double TolAlign = Mm(2.0);      // max X-Y offset still counted as "aligned"
        private static readonly double TolFlat = Mm(1.0);       // max rise still counted as "level"
        private static readonly double TolConn = Mm(10.0);      // connector search radius
        private static readonly double TolSnap = Mm(30.0);      // how far a connector may be snapped to close a joint
        private static readonly double SizeTol = Mm(0.5);       // sizes this close are the same size
        private static readonly double MinLen = Mm(10.0);       // shortest straight worth creating at all
        private const double ParallelDot = 0.9995;              // dot product above which two runs are parallel
        private const double GapStartFactor = 2.0;              // opening guess for a straight, x the profile
        private const double GapStartMinMm = 250.0;
        private const int GapAttempts = 5;

        /// <summary>Angles to fall back through when the set one cannot make the level change; all multiples of five.</summary>
        private static readonly double[] FallbackAngles = { 60.0, 45.0, 40.0, 35.0, 30.0, 25.0, 20.0, 15.0, 10.0, 5.0 };
        public const double AngleStep = 5.0;

        private static readonly BuiltInParameter[] SizeParams =
        {
            BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, BuiltInParameter.RBS_CURVE_WIDTH_PARAM,
            BuiltInParameter.RBS_CURVE_HEIGHT_PARAM, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM,
        };

        private readonly Document doc;
        private readonly UIDocument uidoc;
        private readonly MlLog log;

        public MlEngine(UIDocument uidoc, MlLog log)
        {
            this.uidoc = uidoc;
            doc = uidoc.Document;
            this.log = log;
        }

        private void Debug(string message) { if (log != null) log.Add("  debug: " + message); }

        private static string F0(double v) { return v.ToString("0", CultureInfo.InvariantCulture); }
        private static string F1(double v) { return v.ToString("0.0", CultureInfo.InvariantCulture); }

        public static string AngleText(double angle) { return MlSettings.G(Math.Round(angle, 2)); }

        public static bool IsMepCurve(Element element)
        {
            return element is Pipe || element is Duct || element is CableTray || element is Conduit;
        }

        // ------------------------------------------------------------------ transactions

        /// <summary>A started transaction that will not stop to ask about warnings.</summary>
        private Transaction QuietTransaction(string name)
        {
            var trans = new Transaction(doc, name);
            trans.Start();
            try
            {
                FailureHandlingOptions options = trans.GetFailureHandlingOptions();
                options = options.SetFailuresPreprocessor(new MlQuietFailures());
                options = options.SetClearAfterRollback(true);
                trans.SetFailureHandlingOptions(options);
            }
            catch (Exception err)
            {
                Debug("could not attach the failure handler: " + err.Message);
            }
            return trans;
        }

        private static void RollBack(Transaction trans)
        {
            try { if (trans.GetStatus() == TransactionStatus.Started) trans.RollBack(); } catch (Exception) { }
        }

        // ------------------------------------------------------------------ selection

        /// <summary>One element, or null if Escape was pressed.</summary>
        public Element Pick(string prompt)
        {
            try
            {
                Reference reference = uidoc.Selection.PickObject(ObjectType.Element, new MlCurveFilter(), prompt);
                return doc.GetElement(reference.ElementId);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return null;
            }
            catch (Exception err)
            {
                Debug("pick failed: " + err.Message);
                return null;
            }
        }

        // ------------------------------------------------------------------ geometry

        /// <summary>The element's LocationCurve as a straight Line, or null.</summary>
        public static Line GetLine(Element element)
        {
            try
            {
                var loc = element.Location as LocationCurve;
                return loc == null ? null : loc.Curve as Line;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static XYZ PlanDirection(Line line)
        {
            XYZ d = line.Direction;
            var v = new XYZ(d.X, d.Y, 0);
            return v.GetLength() < 1.0e-9 ? null : v.Normalize();
        }

        private static bool IsLevel(Line line) { return Math.Abs(line.GetEndPoint(0).Z - line.GetEndPoint(1).Z) < TolFlat; }

        public static string ElementKind(Element element)
        {
            if (element is Pipe) return "Pipe";
            if (element is Duct) return "Duct";
            if (element is CableTray) return "Cable Tray";
            if (element is Conduit) return "Conduit";
            return "Element";
        }

        /// <summary>The two points where two infinite 3D lines come closest (the real common perpendicular), or null when parallel.</summary>
        private static Tuple<XYZ, XYZ, double> ClosestPoints(Line a, Line b)
        {
            XYZ p = a.GetEndPoint(0), u = a.Direction.Normalize();
            XYZ q = b.GetEndPoint(0), v = b.Direction.Normalize();
            XYZ w = p - q;
            double bb = u.DotProduct(v), d = u.DotProduct(w), e = v.DotProduct(w);
            double denom = 1.0 - bb * bb;
            if (Math.Abs(denom) < 1.0e-9) return null;
            double s = (bb * e - d) / denom;
            double t = (e - bb * d) / denom;
            XYZ pa = p + u.Multiply(s), pb = q + v.Multiply(t);
            return Tuple.Create(pa, pb, pa.DistanceTo(pb));
        }

        private static double ParamOn(Line line, XYZ point) { return (point - line.GetEndPoint(0)).DotProduct(line.Direction.Normalize()); }

        private static double[] Span(Line line)
        {
            double a = ParamOn(line, line.GetEndPoint(0)), b = ParamOn(line, line.GetEndPoint(1));
            return a <= b ? new[] { a, b } : new[] { b, a };
        }

        private static XYZ PointOn(Line line, double t) { return line.GetEndPoint(0) + line.Direction.Normalize().Multiply(t); }

        private static double TurnBetween(XYZ dirIn, XYZ dirOut)
        {
            double dot = Math.Max(-1.0, Math.Min(1.0, dirIn.Normalize().DotProduct(dirOut.Normalize())));
            return Math.Acos(dot) * 180.0 / Math.PI;
        }

        // ------------------------------------------------------------------ sizes and profiles

        private static List<double> SizeKey(Element element)
        {
            var values = new List<double>();
            foreach (BuiltInParameter bip in SizeParams)
            {
                Parameter param = null;
                try { param = element.get_Parameter(bip); } catch (Exception) { }
                if (param == null) continue;
                double value = param.AsDouble();
                if (value > 0) values.Add(value);
            }
            return values;
        }

        /// <summary>The same size to within half a millimetre (a derived equivalent diameter can differ in its last decimal).</summary>
        private static bool SizesMatch(Element a, Element b)
        {
            List<double> ka = SizeKey(a).OrderBy(x => x).ToList(), kb = SizeKey(b).OrderBy(x => x).ToList();
            if (ka.Count != kb.Count) return false;
            for (int i = 0; i < ka.Count; i++) if (Math.Abs(ka[i] - kb[i]) > SizeTol) return false;
            return true;
        }

        public static string SizeText(Element element)
        {
            var dims = new List<double>();
            foreach (BuiltInParameter bip in new[] { BuiltInParameter.RBS_CURVE_WIDTH_PARAM, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM,
                                                    BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM })
            {
                Parameter param = null;
                try { param = element.get_Parameter(bip); } catch (Exception) { }
                if (param != null && param.AsDouble() > 0) dims.Add(param.AsDouble());
            }
            if (dims.Count == 0)
            {
                foreach (BuiltInParameter bip in new[] { BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM })
                {
                    Parameter param = null;
                    try { param = element.get_Parameter(bip); } catch (Exception) { }
                    if (param != null && param.AsDouble() > 0)
                    {
                        dims.Add(param.AsDouble());
                        break;
                    }
                }
            }
            if (dims.Count == 0) return "unknown size";
            return string.Join(" x ", dims.Select(v => F0(FtToMm(v)) + "mm"));
        }

        private static double ProfileSpan(Element element)
        {
            List<double> sizes = SizeKey(element);
            return sizes.Count > 0 ? sizes.Max() : Mm(50.0);
        }

        // ------------------------------------------------------------------ connectors

        /// <summary>Connectors of an MEP curve or of a fitting family instance.</summary>
        public static List<Connector> GetConnectors(Element element)
        {
            var list = new List<Connector>();
            if (element == null) return list;
            ConnectorManager manager = null;
            try { manager = (element as MEPCurve)?.ConnectorManager; } catch (Exception) { }
            if (manager == null)
            {
                try { manager = (element as FamilyInstance)?.MEPModel?.ConnectorManager; } catch (Exception) { }
            }
            if (manager == null) return list;
            try
            {
                foreach (Connector c in manager.Connectors) list.Add(c);
            }
            catch (Exception)
            {
            }
            return list;
        }

        private static Connector ConnectorAt(Element element, XYZ point, double tolerance)
        {
            Connector best = null;
            double bestDist = 1.0e9;
            foreach (Connector conn in GetConnectors(element))
            {
                double dist;
                try { dist = conn.Origin.DistanceTo(point); } catch (Exception) { continue; }
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = conn;
                }
            }
            return best != null && bestDist <= tolerance ? best : null;
        }

        private static Connector ConnectorAt(Element element, XYZ point) { return ConnectorAt(element, point, TolConn); }

        /// <summary>
        /// The connectors of other elements this one is physically joined to. A pipe or duct end also reads as "connected" through
        /// the logical link to its own system, which joins nothing: that link is left out, so an end held only by it counts as open.
        /// </summary>
        private static List<Connector> Partners(Connector conn)
        {
            var list = new List<Connector>();
            try
            {
                if (conn == null || !conn.IsConnected) return list;
                ElementId own = conn.Owner.Id;
                foreach (Connector r in conn.AllRefs)
                {
                    try
                    {
                        if (r.Owner == null || r.Owner.Id == own || r.Owner is MEPSystem) continue;
                        if (r.ConnectorType == ConnectorType.Logical) continue;
                        list.Add(r);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return list;
        }

        private static void FreeConnectorAt(Element element, XYZ point)
        {
            Connector conn = ConnectorAt(element, point, TolConn);
            if (conn == null) return;
            foreach (Connector r in Partners(conn))
            {
                try { conn.DisconnectFrom(r); } catch (Exception) { }
            }
        }

        /// <summary>An end with nothing physically joined to it.</summary>
        private static bool IsOpen(Connector conn)
        {
            try
            {
                if (conn.ConnectorType != ConnectorType.End) return false;
                return Partners(conn).Count == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Fresh, currently-open connectors: always read again, since a Regenerate makes held handles stale.</summary>
        private static List<Connector> OpenConnectors(Element element)
        {
            return GetConnectors(element).Where(IsOpen).ToList();
        }

        private static Tuple<Element, Connector, double> NearestOpen(IEnumerable<Element> elements, XYZ target, double tolerance)
        {
            Element bestEl = null;
            Connector bestConn = null;
            double bestDist = 1.0e9;
            foreach (Element element in elements)
            {
                foreach (Connector conn in OpenConnectors(element))
                {
                    double dist;
                    try { dist = conn.Origin.DistanceTo(target); } catch (Exception) { continue; }
                    if (dist < bestDist)
                    {
                        bestEl = element;
                        bestConn = conn;
                        bestDist = dist;
                    }
                }
            }
            if (bestConn != null && bestDist <= tolerance) return Tuple.Create(bestEl, bestConn, bestDist);
            return Tuple.Create((Element)null, (Connector)null, 1.0e9);
        }

        /// <summary>Close one open joint at target. Every handle is re-read after anything that changes the document.</summary>
        private bool JoinOne(Element fitting, XYZ target, List<Element> straights)
        {
            Tuple<Element, Connector, double> found = NearestOpen(straights, target, TolSnap);
            Element element = found.Item1;
            Connector conn = found.Item2;
            if (conn == null) return false;

            // a bend trims the straight back to its own face, and sometimes stops a few millimetres short of it
            if (found.Item3 > Mm(0.2))
            {
                if (!SnapEnd(element, conn.Origin, target)) return false;
                doc.Regenerate();
                conn = ConnectorAt(element, target, TolSnap);
                if (conn == null || !IsOpen(conn)) return false;
            }

            Connector fConn = ConnectorAt(fitting, target, TolSnap);
            if (fConn == null || !IsOpen(fConn)) return false;
            try
            {
                fConn.ConnectTo(conn);
                return true;
            }
            catch (Exception err)
            {
                Debug("could not close a joint: " + err.Message);
                return false;
            }
        }

        /// <summary>
        /// Make the run a real system, not just parts that touch. Cable tray elbows in particular are often left merely coincident.
        /// Each open fitting connector is closed in turn, repeated while it is still making progress.
        /// </summary>
        private int CloseJoints(List<Element> straights, List<Element> fittings)
        {
            int joined = 0;
            for (int pass = 0; pass < 3; pass++)
            {
                // positions first, handles second - the positions survive a regenerate
                var targets = new List<Tuple<Element, XYZ>>();
                foreach (Element fitting in fittings)
                {
                    if (fitting == null) continue;
                    foreach (Connector conn in OpenConnectors(fitting))
                    {
                        try { targets.Add(Tuple.Create(fitting, conn.Origin)); } catch (Exception) { }
                    }
                }
                if (targets.Count == 0) break;
                int made = 0;
                foreach (Tuple<Element, XYZ> t in targets)
                {
                    if (JoinOne(t.Item1, t.Item2, straights))
                    {
                        made++;
                        doc.Regenerate();
                    }
                }
                joined += made;
                if (made == 0) break;
            }

            // anything left over - two straights meeting with no fitting between them
            for (int pass = 0; pass < 2; pass++)
            {
                int made = 0;
                var pairs = new List<Tuple<ElementId, XYZ>>();
                foreach (Element element in straights)
                {
                    foreach (Connector conn in OpenConnectors(element))
                    {
                        try { pairs.Add(Tuple.Create(element.Id, conn.Origin)); } catch (Exception) { }
                    }
                }
                foreach (Tuple<ElementId, XYZ> pair in pairs)
                {
                    foreach (Element element in straights)
                    {
                        if (element.Id == pair.Item1) continue;
                        Connector b = ConnectorAt(element, pair.Item2, Mm(1.5));
                        if (b == null || !IsOpen(b)) continue;
                        Element owner = doc.GetElement(pair.Item1);
                        Connector a = ConnectorAt(owner, pair.Item2, Mm(1.5));
                        if (a == null || !IsOpen(a)) continue;
                        try
                        {
                            a.ConnectTo(b);
                            made++;
                            doc.Regenerate();
                        }
                        catch (Exception)
                        {
                        }
                        break;
                    }
                }
                joined += made;
                if (made == 0) break;
            }
            return joined;
        }

        /// <summary>Stretch a straight along its own axis so one end lands on toPoint.</summary>
        private bool SnapEnd(Element element, XYZ fromPoint, XYZ toPoint)
        {
            Line line = GetLine(element);
            if (line == null) return false;
            XYZ start = line.GetEndPoint(0), end = line.GetEndPoint(1);
            try
            {
                Line newLine = start.DistanceTo(fromPoint) <= end.DistanceTo(fromPoint)
                    ? Line.CreateBound(toPoint, end)
                    : Line.CreateBound(start, toPoint);
                if (newLine.Length < MinLen) return false;
                ((LocationCurve)element.Location).Curve = newLine;
                return true;
            }
            catch (Exception err)
            {
                Debug("could not snap an end: " + err.Message);
                return false;
            }
        }

        /// <summary>Is element genuinely joined to other, asked of the model itself.</summary>
        private static bool ConnectedTo(Element element, Element other)
        {
            foreach (Connector conn in GetConnectors(element))
            {
                foreach (Connector r in Partners(conn))
                {
                    try { if (r.Owner.Id == other.Id) return true; } catch (Exception) { }
                }
            }
            return false;
        }

        /// <summary>
        /// Re-draw a straight between the end it keeps and its new end, in the direction it already runs. Drawn the other way round
        /// its two end connectors swap places, and whatever was joined at the kept end is left holding the wrong end of it.
        /// </summary>
        private static void SetEnds(Element element, XYZ keep, XYZ moved)
        {
            Line line = GetLine(element);
            bool keepIsStart = line == null || line.GetEndPoint(0).DistanceTo(keep) <= line.GetEndPoint(1).DistanceTo(keep);
            ((LocationCurve)element.Location).Curve = keepIsStart ? Line.CreateBound(keep, moved) : Line.CreateBound(moved, keep);
        }

        /// <summary>What is physically joined at one end of an element: (owner, where its connector is), to check or re-make later.</summary>
        private static List<Tuple<ElementId, XYZ>> JoinedAt(Element element, XYZ point)
        {
            var list = new List<Tuple<ElementId, XYZ>>();
            foreach (Connector r in Partners(ConnectorAt(element, point, TolConn)))
            {
                try { list.Add(Tuple.Create(r.Owner.Id, r.Origin)); } catch (Exception) { }
            }
            return list;
        }

        /// <summary>The kept end of a picked run must still hold what it held before; a joint that came apart is made again. Returns how many are lost.</summary>
        private int KeepFarJoints(Element element, XYZ point, List<Tuple<ElementId, XYZ>> before)
        {
            int lost = 0;
            foreach (Tuple<ElementId, XYZ> was in before)
            {
                Element other = doc.GetElement(was.Item1);
                if (other == null) continue;
                if (ConnectedTo(element, other)) continue;
                Connector mine = ConnectorAt(element, point, TolConn), theirs = ConnectorAt(other, was.Item2, TolConn);
                bool made = false;
                if (mine != null && theirs != null && IsOpen(mine))
                {
                    try
                    {
                        mine.ConnectTo(theirs);
                        made = true;
                    }
                    catch (Exception err)
                    {
                        Debug("could not re-make the joint to " + was.Item1.Value + ": " + err.Message);
                    }
                }
                Debug("far end of " + element.Id.Value + " had let go of " + was.Item1.Value + (made ? ": joined again" : ": NOT joined again"));
                if (!made) lost++;
            }
            return lost;
        }

        /// <summary>
        /// A joint Revit calls connected while the two connectors sit apart behaves like loose parts when the run is moved. Where a
        /// straight stops short of (or runs past) the fitting it is joined to, along its own axis, it is let go, set on the
        /// fitting's face and joined again.
        /// </summary>
        private int TightenJoints(List<Element> straights, List<Element> fittings)
        {
            var straightIds = new HashSet<ElementId>(straights.Select(s => s.Id));
            var loose = new List<Tuple<Element, XYZ, ElementId, XYZ>>();    // fitting, its face, the straight, the straight's end
            foreach (Element fitting in fittings)
            {
                if (fitting == null) continue;
                foreach (Connector conn in GetConnectors(fitting))
                {
                    foreach (Connector r in Partners(conn))
                    {
                        try
                        {
                            if (!straightIds.Contains(r.Owner.Id)) continue;
                            double gap = conn.Origin.DistanceTo(r.Origin);
                            if (gap > Mm(0.2) && gap <= TolSnap) loose.Add(Tuple.Create(fitting, conn.Origin, r.Owner.Id, r.Origin));
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
            }
            int tightened = 0;
            foreach (Tuple<Element, XYZ, ElementId, XYZ> one in loose)
            {
                Element straight = doc.GetElement(one.Item3);
                Line line = GetLine(straight);
                if (line == null) continue;
                // only along the straight's own axis: a sideways gap would skew it
                XYZ along = line.Direction.Normalize(), off = one.Item2 - line.GetEndPoint(0);
                if ((off - along.Multiply(off.DotProduct(along))).GetLength() > Mm(0.2)) continue;
                Connector f = ConnectorAt(one.Item1, one.Item2, Mm(0.5)), s = ConnectorAt(straight, one.Item4, Mm(0.5));
                if (f == null || s == null) continue;
                try
                {
                    f.DisconnectFrom(s);
                    bool moved = SnapEnd(straight, one.Item4, one.Item2);
                    doc.Regenerate();
                    f = ConnectorAt(one.Item1, one.Item2, Mm(0.5));
                    s = ConnectorAt(straight, moved ? one.Item2 : one.Item4, Mm(0.5));
                    if (f != null && s != null && !f.IsConnectedTo(s)) f.ConnectTo(s);
                    doc.Regenerate();
                    if (moved) tightened++;
                }
                catch (Exception err)
                {
                    Debug("could not tighten a joint: " + err.Message);
                }
            }
            return tightened;
        }

        /// <summary>One debug line per fitting: what each of its ends is joined to and how far apart the two connectors sit.</summary>
        private void JointReport(List<Element> fittings)
        {
            foreach (Element fitting in fittings)
            {
                if (fitting == null) continue;
                var parts = new List<string>();
                foreach (Connector conn in GetConnectors(fitting))
                {
                    try
                    {
                        List<Connector> joined = Partners(conn);
                        if (joined.Count == 0) parts.Add("OPEN");
                        foreach (Connector r in joined)
                        {
                            XYZ z1 = conn.CoordinateSystem.BasisZ, z2 = r.CoordinateSystem.BasisZ;
                            parts.Add(ElementKind(r.Owner) + " " + r.Owner.Id.Value + " gap " + FtToMm(conn.Origin.DistanceTo(r.Origin)).ToString("0.00", CultureInfo.InvariantCulture) +
                                      "mm facing " + z1.DotProduct(z2).ToString("0.000", CultureInfo.InvariantCulture));
                        }
                    }
                    catch (Exception err)
                    {
                        parts.Add("unreadable (" + err.Message + ")");
                    }
                }
                Debug("joint: fitting " + fitting.Id.Value + " \"" + fitting.Name + "\" -> " + string.Join(" | ", parts));
            }
        }

        /// <summary>Every fitting joined on every side, and to at least two real neighbours (tested from both ends).</summary>
        private static bool FullyConnected(List<Element> straights, List<Element> fittings)
        {
            foreach (Element element in straights)
            {
                Line line = GetLine(element);
                if (line == null || line.Length < Mm(1.0)) return false;
            }
            var neighbours = straights.Concat(fittings.Where(f => f != null)).ToList();
            foreach (Element fitting in fittings)
            {
                if (fitting == null) return false;
                List<Connector> connectors = GetConnectors(fitting);
                if (connectors.Count == 0) return false;
                if (connectors.Any(IsOpen)) return false;
                int joined = 0;
                foreach (Element other in neighbours)
                {
                    if (other.Id == fitting.Id) continue;
                    if (ConnectedTo(fitting, other)) joined++;
                }
                if (joined < 2) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ creating elements

        private int? SourceWorksetId(Element element)
        {
            if (!doc.IsWorkshared) return null;
            try
            {
                Parameter param = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                return param == null ? (int?)null : param.AsInteger();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void ApplyWorkset(Element element, int? worksetId)
        {
            if (element == null || worksetId == null) return;
            try
            {
                Parameter param = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                if (param != null && !param.IsReadOnly) param.Set(worksetId.Value);
            }
            catch (Exception err)
            {
                Debug("workset failed: " + err.Message);
            }
        }

        /// <summary>A copy of source (type, system, size, service type, parameters kept) between two points, squared up if rectangular.</summary>
        private Element CopyAsLine(Element source, XYZ pStart, XYZ pEnd, int? worksetId, Element reference = null)
        {
            ICollection<ElementId> newIds;
            try { newIds = ElementTransformUtils.CopyElement(doc, source.Id, XYZ.Zero); }
            catch (Exception) { newIds = ElementTransformUtils.CopyElement(doc, source.Id, new XYZ(pStart.X, pStart.Y, pStart.Z)); }
            Element element = doc.GetElement(newIds.First());
            ((LocationCurve)element.Location).Curve = Line.CreateBound(pStart, pEnd);
            doc.Regenerate();

            reference = reference ?? source;
            SetProfileRotation(element, ProfileAxis(reference));
            SquareUpProfile(element, reference);
            doc.Regenerate();

            ApplyWorkset(element, worksetId);
            return element;
        }

        /// <summary>The width direction of a rectangular element, from a connector.</summary>
        private static XYZ ProfileAxis(Element element)
        {
            foreach (Connector conn in GetConnectors(element))
            {
                try { if (conn.Shape == ConnectorProfileType.Round) return null; } catch (Exception) { }
                try { return conn.CoordinateSystem.BasisX; } catch (Exception) { }
            }
            return null;
        }

        private static Connector RectConnector(Element element)
        {
            foreach (Connector conn in GetConnectors(element))
            {
                try { if (conn.Shape != ConnectorProfileType.Round) return conn; } catch (Exception) { }
            }
            return null;
        }

        /// <summary>True when the profile has no orientation at all, so a bend may turn in any plane.</summary>
        private static bool IsRound(Element element) { return RectConnector(element) == null; }

        /// <summary>'round', 'rect', or null where the element gives nothing to read.</summary>
        private static string ProfileShape(Element element)
        {
            foreach (Connector conn in GetConnectors(element))
            {
                try { return conn.Shape == ConnectorProfileType.Round ? "round" : "rect"; } catch (Exception) { }
            }
            return null;
        }

        /// <summary>Round to round, or rectangular to rectangular. No shape transition is placed, so a mismatch is refused.</summary>
        private static bool ShapesMatch(Element a, Element b)
        {
            string sa = ProfileShape(a), sb = ProfileShape(b);
            if (sa == null || sb == null) return true;      // nothing to read, let Revit decide
            return sa == sb;
        }

        private string TypeName(Element element)
        {
            try { return doc.GetElement(element.GetTypeId()).Name; } catch (Exception) { return "its own type"; }
        }

        /// <summary>The angle between two runs measured in plan, in degrees.</summary>
        private static double PlanTurnBetween(Line a, Line b)
        {
            XYZ da = PlanDirection(a), db = PlanDirection(b);
            if (da == null || db == null) return 0.0;
            double dot = Math.Max(-1.0, Math.Min(1.0, Math.Abs(da.DotProduct(db))));
            return Math.Acos(dot) * 180.0 / Math.PI;
        }

        /// <summary>Spin a rectangular element about its own axis to match targetDir. Only while the element is still free.</summary>
        private bool SetProfileRotation(Element element, XYZ targetDir)
        {
            if (element == null || targetDir == null) return false;
            Line line = GetLine(element);
            if (line == null) return false;
            XYZ pStart = line.GetEndPoint(0), pEnd = line.GetEndPoint(1);
            Connector conn = ConnectorAt(element, pStart, Mm(150.0)) ?? ConnectorAt(element, pEnd, Mm(150.0));
            if (conn == null) return false;
            try { if (conn.Shape == ConnectorProfileType.Round) return false; } catch (Exception) { }

            XYZ axis = (pEnd - pStart).Normalize();
            Func<XYZ, XYZ> perpendicular = vector =>
            {
                XYZ flat = vector - axis.Multiply(vector.DotProduct(axis));
                return flat.GetLength() < 1.0e-7 ? null : flat.Normalize();
            };
            XYZ current;
            try { current = perpendicular(conn.CoordinateSystem.BasisX); } catch (Exception) { return false; }
            XYZ target = perpendicular(targetDir);
            if (current == null || target == null) return false;

            double angle = Math.Atan2(current.CrossProduct(target).DotProduct(axis), current.DotProduct(target));
            while (angle > Math.PI / 2.0 + 1.0e-9) angle -= Math.PI;
            while (angle <= -Math.PI / 2.0 - 1.0e-9) angle += Math.PI;
            if (Math.Abs(angle) < 0.05 * Math.PI / 180.0) return false;
            try
            {
                ElementTransformUtils.RotateElement(doc, element.Id, Line.CreateBound(pStart, pEnd), angle);
                return true;
            }
            catch (Exception err)
            {
                Debug("profile rotation failed: " + err.Message);
                return false;
            }
        }

        /// <summary>Turn a leg 90 degrees more if its width and height came out swapped (Revit will not elbow 400x200 to 200x400).</summary>
        private bool SquareUpProfile(Element element, Element reference)
        {
            Connector conn = RectConnector(element), refConn = RectConnector(reference);
            if (conn == null || refConn == null) return false;
            double width, height, refWidth, refHeight;
            try
            {
                width = conn.Width;
                height = conn.Height;
                refWidth = refConn.Width;
                refHeight = refConn.Height;
            }
            catch (Exception)
            {
                return false;
            }
            if (Math.Abs(width - refWidth) <= SizeTol && Math.Abs(height - refHeight) <= SizeTol) return false;
            if (Math.Abs(width - refHeight) > SizeTol || Math.Abs(height - refWidth) > SizeTol) return false;
            Line line = GetLine(element);
            if (line == null) return false;
            try
            {
                ElementTransformUtils.RotateElement(doc, element.Id, Line.CreateBound(line.GetEndPoint(0), line.GetEndPoint(1)), Math.PI / 2.0);
                return true;
            }
            catch (Exception err)
            {
                Debug("could not square up the profile: " + err.Message);
                return false;
            }
        }

        private Element BuildElbow(Element a, Element b, XYZ point)
        {
            Connector ca = ConnectorAt(a, point), cb = ConnectorAt(b, point);
            if (ca == null || cb == null) return null;
            try { return doc.Create.NewElbowFitting(ca, cb); }
            catch (Exception err)
            {
                Debug("elbow failed: " + err.Message);
                return null;
            }
        }

        private Element BuildTransition(Element a, Element b, XYZ point)
        {
            Connector ca = ConnectorAt(a, point), cb = ConnectorAt(b, point);
            if (ca == null || cb == null) return null;
            try { return doc.Create.NewTransitionFitting(ca, cb); }
            catch (Exception err)
            {
                Debug("transition failed: " + err.Message);
                return null;
            }
        }

        // ------------------------------------------------------------------ validation shared by Riser Link and Corner Link

        /// <summary>Everything created is a copy of the first pick, so a type difference is said out loud.</summary>
        private string TypeNote(Element a, Element b)
        {
            if (a.GetTypeId() == b.GetTypeId()) return "";
            return " The two are different types, so the new lengths and fittings took \"" + TypeName(a) + "\" from the first pick.";
        }

        private static string CheckPair(Element a, Element b)
        {
            if (a.Id == b.Id) return "That is the same element twice.";
            if (a.GetType() != b.GetType())
                return "These are different categories (" + ElementKind(a) + " and " + ElementKind(b) + "). Pick two elements of the same service.";
            if (!ShapesMatch(a, b))
                return "One of these is round and the other is rectangular. No shape transition is placed, so put one in by hand and link to that.";
            if (GetLine(a) == null || GetLine(b) == null) return "Both picks must be straight runs (not fittings or flex).";
            return null;
        }

        // ------------------------------------------------------------------ the route builder

        /// <summary>
        /// A chain of points to run straights along, built inside one transaction. Everything is built, then measured; if any
        /// straight vanished, any fitting is missing or any joint is open, the whole transaction is rolled back.
        /// </summary>
        private sealed class Route
        {
            private readonly MlEngine engine;
            private readonly Element el1, el2;
            private readonly string name;
            private readonly int? worksetId;
            public readonly bool SameSize;

            public Route(MlEngine engine, Element el1, Element el2, string name)
            {
                this.engine = engine;
                this.el1 = el1;
                this.el2 = el2;
                this.name = name;
                worksetId = engine.SourceWorksetId(el1);
                SameSize = SizesMatch(el1, el2);
            }

            /// <summary>end1 / end2 are the far ends kept; points are the bend positions, in order from element one to two. Missing: -1 = rejected.</summary>
            public bool Build(XYZ end1, List<XYZ> points, XYZ end2, double reducerGap, out int missing)
            {
                missing = 0;
                Document doc = engine.doc;
                XYZ first = points[0], last = points[points.Count - 1];

                // hold element two back if a reducer has to fit in front of it
                XYZ target2 = last;
                if (!SameSize && reducerGap > 0)
                {
                    XYZ toward = end2 - last;
                    if (toward.GetLength() > 1.0e-7) target2 = last + toward.Normalize().Multiply(reducerGap);
                }

                Transaction trans = engine.QuietTransaction(name);
                try
                {
                    // what the kept ends are joined to now, so the rest of each run still moves with it afterwards
                    List<Tuple<ElementId, XYZ>> far1 = JoinedAt(el1, end1), far2 = JoinedAt(el2, end2);
                    FreeConnectorAt(el1, NearestEnd(el1, first));
                    FreeConnectorAt(el2, NearestEnd(el2, last));
                    SetEnds(el1, end1, first);
                    SetEnds(el2, end2, target2);
                    doc.Regenerate();

                    var straights = new List<Element> { el1, el2 };
                    var chain = new List<Element> { el1 };
                    for (int i = 0; i < points.Count - 1; i++)
                    {
                        Element leg = engine.CopyAsLine(el1, points[i], points[i + 1], worksetId);
                        straights.Add(leg);
                        chain.Add(leg);
                    }
                    Element stub = null;
                    if (!SameSize && target2.DistanceTo(last) > Mm(1.0))
                    {
                        stub = engine.CopyAsLine(el1, last, target2, worksetId);
                        straights.Add(stub);
                        chain.Add(stub);
                    }
                    chain.Add(el2);

                    var fittings = new List<Element>();
                    for (int i = 0; i < chain.Count - 1; i++)
                    {
                        XYZ point = i < points.Count ? points[i] : target2;
                        if (stub != null && i == chain.Count - 2) fittings.Add(engine.BuildTransition(chain[i], chain[i + 1], target2));
                        else fittings.Add(engine.BuildElbow(chain[i], chain[i + 1], point));
                        doc.Regenerate();
                    }
                    foreach (Element fitting in fittings) engine.ApplyWorkset(fitting, worksetId);

                    int joined = engine.CloseJoints(straights, fittings);
                    doc.Regenerate();
                    int tightened = engine.TightenJoints(straights, fittings);
                    joined += engine.CloseJoints(straights, fittings);      // anything a tightening let go of and could not take back
                    doc.Regenerate();
                    int lost = engine.KeepFarJoints(el1, end1, far1) + engine.KeepFarJoints(el2, end2, far2);

                    if (lost > 0 || !FullyConnected(straights, fittings))
                    {
                        engine.JointReport(fittings);
                        RollBack(trans);
                        missing = fittings.Count(f => f == null);
                        engine.Debug("route " + name + ": " + points.Count + " bend(s), " + missing + " fitting(s) missing, " + joined + " joint(s) closed, " +
                                     (lost > 0 ? lost + " joint(s) to the rest of the run lost" : "not fully connected") + " - rolled back");
                        return false;
                    }
                    engine.JointReport(fittings);
                    TransactionStatus status = trans.Commit();
                    if (status != TransactionStatus.Committed)
                    {
                        RollBack(trans);
                        engine.Debug("route " + name + ": Revit did not keep it (" + status + ")");
                        missing = -1;
                        return false;
                    }
                    engine.Debug("route " + name + ": " + points.Count + " bend(s), " + joined + " joint(s) closed, " + tightened + " tightened, " +
                                 (far1.Count + far2.Count) + " joint(s) to the rest of the run kept, committed");
                    return true;
                }
                catch (Exception err)
                {
                    RollBack(trans);
                    engine.Debug("route failed: " + err.Message);
                    missing = -1;
                    return false;
                }
                finally
                {
                    trans.Dispose();
                }
            }
        }

        private static XYZ NearestEnd(Element element, XYZ point)
        {
            Line line = GetLine(element);
            if (line == null) return point;
            XYZ start = line.GetEndPoint(0), end = line.GetEndPoint(1);
            return start.DistanceTo(point) <= end.DistanceTo(point) ? start : end;
        }

        private static string FailureText(int missing, Element el1, string extra = "")
        {
            if (missing < 0) return "Nothing was changed - Revit rejected the connection. " + extra;
            if (missing > 0)
                return "Nothing was changed. Revit would not place " + missing + " of the fittings - check the type's routing preferences. " + extra;
            return "Nothing was changed. The fittings would not sit in the space available, or would not connect. " + extra +
                   "Try a shallower angle, move the " + ElementKind(el1).ToLowerInvariant() + "s further apart, or lengthen them.";
        }

        // ------------------------------------------------------------------ Riser Link

        /// <summary>Horizontal distance a connecting leg covers at the given angle.</summary>
        private static double LegRun(double rise, double angle)
        {
            if (angle >= 89.95) return 0.0;
            return Math.Abs(rise) / Math.Tan(angle * Math.PI / 180.0);
        }

        /// <summary>Two parallel runs on the same X-Y line at different levels. True when linked; message says what happened either way.</summary>
        public bool RiserLinkPair(Element el1, Element el2, double angle, out string message)
        {
            message = CheckPair(el1, el2);
            if (message != null) return false;

            Line line1 = GetLine(el1), line2 = GetLine(el2);
            if (!IsLevel(line1) || !IsLevel(line2))
            {
                message = "Riser Link expects two level runs. One of these is sloped - use Corner Link, which handles slopes.";
                return false;
            }
            XYZ dir1 = PlanDirection(line1), dir2 = PlanDirection(line2);
            if (dir1 == null || dir2 == null)
            {
                message = "One of these is already vertical.";
                return false;
            }
            if (Math.Abs(dir1.DotProduct(dir2)) < ParallelDot)
            {
                message = "These are not parallel in plan. Use Corner Link, or Centreline Snap them first.";
                return false;
            }

            XYZ origin = line1.GetEndPoint(0);
            Func<XYZ, double> paramOf = p => (p.X - origin.X) * dir1.X + (p.Y - origin.Y) * dir1.Y;
            Func<XYZ, double> offsetOf = p =>
            {
                double vx = p.X - origin.X, vy = p.Y - origin.Y;
                double t = vx * dir1.X + vy * dir1.Y;
                return Math.Sqrt(Math.Pow(vx - t * dir1.X, 2) + Math.Pow(vy - t * dir1.Y, 2));
            };
            foreach (XYZ pt in new[] { line2.GetEndPoint(0), line2.GetEndPoint(1) })
            {
                if (offsetOf(pt) > TolAlign)
                {
                    message = "These are not on the same X-Y line (offset " + F0(FtToMm(offsetOf(pt))) +
                              "mm). Use Centreline Snap first, or Corner Link, which does not need them aligned.";
                    return false;
                }
            }

            double z1 = line1.GetEndPoint(0).Z, z2 = line2.GetEndPoint(0).Z;
            double dz = z2 - z1;
            if (Math.Abs(dz) < TolFlat)
            {
                message = "These are at the same level - nothing to link. Drag them together in plan instead.";
                return false;
            }

            double a0 = paramOf(line1.GetEndPoint(0)), a1 = paramOf(line1.GetEndPoint(1));
            double b0 = paramOf(line2.GetEndPoint(0)), b1 = paramOf(line2.GetEndPoint(1));
            double aLo = Math.Min(a0, a1), aHi = Math.Max(a0, a1), bLo = Math.Min(b0, b1), bHi = Math.Max(b0, b1);

            double meet;
            bool firstIsLow;
            if (bLo >= aHi)
            {
                meet = (aHi + bLo) / 2.0;
                firstIsLow = true;
            }
            else if (aLo >= bHi)
            {
                meet = (bHi + aLo) / 2.0;
                firstIsLow = false;
            }
            else
            {
                meet = (Math.Max(aLo, bLo) + Math.Min(aHi, bHi)) / 2.0;
                firstIsLow = (aLo + aHi) <= (bLo + bHi);
            }

            angle = MlSettings.RoundAngle(angle);
            double half = LegRun(dz, angle) / 2.0;
            double t1 = firstIsLow ? meet - half : meet + half;
            double t2 = firstIsLow ? meet + half : meet - half;
            double far1 = firstIsLow ? aLo : aHi;
            double far2 = firstIsLow ? bHi : bLo;

            if (Math.Abs(t1 - far1) < MinLen || Math.Abs(t2 - far2) < MinLen)
            {
                message = "There is no length left to work with at " + AngleText(angle) + " degrees - the rise is " + F0(Math.Abs(FtToMm(dz))) +
                          "mm and the leg needs " + F0(FtToMm(LegRun(dz, angle))) + "mm of run. Move them apart, lengthen them, or use a steeper angle.";
                return false;
            }

            Func<double, double, XYZ> at = (t, z) => new XYZ(origin.X + dir1.X * t, origin.Y + dir1.Y * t, z);

            var route = new Route(this, el1, el2, "RevoBIM - Riser Link");
            double gap = Math.Min(Math.Max(ProfileSpan(el1), ProfileSpan(el2)) * 2.0, Math.Abs(t2 - far2) - MinLen);
            int missing = 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                double reducerGap = route.SameSize ? 0.0 : Math.Max(gap, MinLen);
                if (route.Build(at(far1, z1), new List<XYZ> { at(t1, z1), at(t2, z2) }, at(far2, z2), reducerGap, out missing))
                {
                    string note = route.SameSize ? "" : " and a reducer";
                    message = "Linked and connected with " + AngleText(angle) + " degree bends" + note + "." + TypeNote(el1, el2);
                    return true;
                }
                if (route.SameSize) break;
                gap *= 2.0;
                if (gap > Math.Abs(t2 - far2) - MinLen) break;
            }
            message = FailureText(missing, el1);
            return false;
        }

        // ------------------------------------------------------------------ Corner Link

        /// <summary>
        /// Two runs at any rotation, slope or level. 1: the axes meet - one bend. 2: they pass - the common perpendicular is the
        /// leg, two bends (round profiles, or no turn in plan). 3: run past, set up or down at the angle, land, then turn.
        /// </summary>
        public bool CornerLinkPair(Element el1, Element el2, double angle, out string message)
        {
            message = CheckPair(el1, el2);
            if (message != null) return false;

            Line line1 = GetLine(el1), line2 = GetLine(el2);
            XYZ d1 = line1.Direction.Normalize(), d2 = line2.Direction.Normalize();
            if (Math.Abs(d1.DotProduct(d2)) > ParallelDot)
            {
                message = "These run in the same direction, so there is no corner to make. Use Riser Link instead.";
                return false;
            }
            Tuple<XYZ, XYZ, double> found = ClosestPoints(line1, line2);
            if (found == null)
            {
                message = "Could not work out how these two axes relate.";
                return false;
            }
            XYZ foot1 = found.Item1, foot2 = found.Item2;
            double gapBetween = found.Item3;

            double[] a = Span(line1), b = Span(line2);
            double t1 = ParamOn(line1, foot1), t2 = ParamOn(line2, foot2);

            // keep whichever end of each element is further from the meeting point
            double far1 = Math.Abs(a[0] - t1) > Math.Abs(a[1] - t1) ? a[0] : a[1];
            double far2 = Math.Abs(b[0] - t2) > Math.Abs(b[1] - t2) ? b[0] : b[1];
            XYZ end1 = PointOn(line1, far1), end2 = PointOn(line2, far2);

            if (Math.Abs(t1 - far1) < MinLen || Math.Abs(t2 - far2) < MinLen)
            {
                message = "The meeting point falls outside these elements - there is nothing to trim back to. Move them so their axes cross, or lengthen them.";
                return false;
            }

            var route = new Route(this, el1, el2, "RevoBIM - Corner Link");
            double reducer = route.SameSize ? 0.0 : Math.Max(ProfileSpan(el1), ProfileSpan(el2)) * 2.0;
            int missing;

            // 1. the axes meet: one bend
            if (gapBetween < TolAlign)
            {
                var meet = new XYZ((foot1.X + foot2.X) / 2.0, (foot1.Y + foot2.Y) / 2.0, (foot1.Z + foot2.Z) / 2.0);
                if (route.Build(end1, new List<XYZ> { meet }, end2, reducer, out missing))
                {
                    message = "Trimmed to a single " + F0(TurnBetween(d1, d2)) + " degree bend." + TypeNote(el1, el2);
                    return true;
                }
                message = FailureText(missing, el1);
                return false;
            }

            // 2. the shortest link: two bends. Only for a profile that can turn freely - a vertical leg between two level runs that
            //    point different ways in plan would make one bend drop and turn at once, which a tray or rectangular duct cannot.
            double turnInPlan = PlanTurnBetween(line1, line2);
            bool directIsValid = IsRound(el1) || turnInPlan < 0.5;
            Debug("corner: gap " + F0(FtToMm(gapBetween)) + "mm, plan turn " + F1(turnInPlan) + " deg, direct leg " + (directIsValid ? "tried" : "not an option"));
            if (directIsValid)
            {
                if (route.Build(end1, new List<XYZ> { foot1, foot2 }, end2, reducer, out missing))
                {
                    message = "Connected on the shortest link between them - a " + F0(FtToMm(gapBetween)) + "mm leg with a bend each end." + TypeNote(el1, el2);
                    return true;
                }
            }

            // 3. straight, set up or down, straight, then turn: four straights and three bends
            double length1 = Math.Abs(t1 - far1);
            double length2 = Math.Abs(t2 - far2);
            double sign1 = t1 > far1 ? 1.0 : -1.0;
            XYZ landingDir = PlanDirection(line1) ?? d1;

            angle = MlSettings.RoundAngle(angle);
            var angles = new List<double> { angle };
            angles.AddRange(FallbackAngles.Where(x => x < angle - 0.01));
            int bestMissing = 0;
            bool triedAny = false;

            foreach (double tryAngle in angles)
            {
                double run = LegRun(gapBetween, tryAngle);
                double maxGap = Math.Min((length1 - run) / 2.0, length2);
                if (maxGap < MinLen) continue;      // no room to run past at this angle

                triedAny = true;
                double gap = Math.Min(Math.Max(ProfileSpan(el1) * GapStartFactor, Mm(GapStartMinMm)), maxGap);
                for (int attempt = 0; attempt < GapAttempts; attempt++)
                {
                    XYZ back = PointOn(line1, t1 - sign1 * (run + gap));
                    XYZ top = foot2 + landingDir.Multiply(-sign1 * gap);
                    if (route.Build(end1, new List<XYZ> { back, top, foot2 }, end2, reducer, out missing))
                    {
                        string note = "";
                        if (Math.Abs(tryAngle - angle) > 0.01)
                            note = " The set " + AngleText(angle) + " degree angle would not make a " + F0(FtToMm(gapBetween)) +
                                   "mm level change with room for the fittings, so " + AngleText(tryAngle) + " degrees was used instead.";
                        message = "Connected with a " + F0(FtToMm(gap)) + "mm straight, a " + AngleText(tryAngle) + " degree set " +
                                  (foot2.Z < foot1.Z ? "down" : "up") + ", a " + F0(FtToMm(gap)) + "mm landing and then the corner bend." +
                                  note + TypeNote(el1, el2);
                        return true;
                    }
                    bestMissing = missing;
                    double newGap = Math.Min(gap * 1.6, maxGap);
                    if (newGap <= gap + Mm(5.0)) break;
                    gap = newGap;
                }
            }

            if (!triedAny)
            {
                message = "These are too short to make the corner. The level change is " + F0(FtToMm(gapBetween)) +
                          "mm and there is not enough length to run past it and come back, at any angle. Lengthen them or move them apart.";
                return false;
            }

            string extra = "The level change is " + F0(FtToMm(gapBetween)) + "mm. ";
            if (!directIsValid)
                extra += "A direct leg was not an option here - the two runs point different ways in plan and a " +
                         ElementKind(el1).ToLowerInvariant() + " cannot drop and turn in one bend. ";
            message = FailureText(bestMissing, el1, extra);
            return false;
        }

        // ------------------------------------------------------------------ Centreline Snap

        /// <summary>Rotation that makes tgt parallel to ref, the short way: (angle, axis) or null.</summary>
        private static Tuple<double, Line> ParallelRotation(Line refLine, Line tgtLine, string mode)
        {
            XYZ mid = tgtLine.Evaluate(0.5, true);
            if (mode == "xy")
            {
                XYZ dRef = PlanDirection(refLine), dTgt = PlanDirection(tgtLine);
                if (dRef == null || dTgt == null) return null;
                if (dRef.DotProduct(dTgt) < 0) dRef = dRef.Negate();
                double ang = Math.Atan2(dTgt.CrossProduct(dRef).Z, dTgt.DotProduct(dRef));
                if (Math.Abs(ang) < 1.0e-6) return null;
                return Tuple.Create(ang, Line.CreateBound(mid, new XYZ(mid.X, mid.Y, mid.Z + 1.0)));
            }
            XYZ r = refLine.Direction.Normalize(), g = tgtLine.Direction.Normalize();
            if (r.DotProduct(g) < 0) r = r.Negate();
            XYZ cross = g.CrossProduct(r);
            if (cross.GetLength() < 1.0e-7) return null;
            double angle = Math.Atan2(cross.GetLength(), g.DotProduct(r));
            if (Math.Abs(angle) < 1.0e-6) return null;
            return Tuple.Create(angle, Line.CreateBound(mid, mid.Add(cross.Normalize())));
        }

        /// <summary>Rotate target parallel to ref, then set it on ref's centreline.</summary>
        public bool SnapPair(Element refEl, Element targetEl, string mode, out string message)
        {
            Line refLine = GetLine(refEl), tgtLine = GetLine(targetEl);
            if (refLine == null || tgtLine == null)
            {
                message = "Both picks must be straight runs (not fittings or flex).";
                return false;
            }
            if (refEl.Id == targetEl.Id)
            {
                message = "That is the same element twice.";
                return false;
            }

            double turned = 0.0, moved = 0.0;
            using (Transaction trans = QuietTransaction("RevoBIM - Centreline Snap"))
            {
                try
                {
                    if (targetEl.Pinned) targetEl.Pinned = false;

                    if (mode == "xy" || mode == "both")
                    {
                        Tuple<double, Line> rot = ParallelRotation(refLine, tgtLine, mode);
                        if (rot != null)
                        {
                            ElementTransformUtils.RotateElement(doc, targetEl.Id, rot.Item2, rot.Item1);
                            doc.Regenerate();
                            turned = rot.Item1 * 180.0 / Math.PI;
                            tgtLine = GetLine(targetEl);
                        }
                    }

                    Line centreline = Line.CreateUnbound(refLine.GetEndPoint(0), refLine.Direction);
                    XYZ mid = tgtLine.Evaluate(0.5, true);
                    XYZ vector = centreline.Project(mid).XYZPoint - mid;
                    if (mode == "xy") vector = new XYZ(vector.X, vector.Y, 0);
                    else if (mode == "z") vector = new XYZ(0, 0, vector.Z);

                    if (vector.GetLength() >= Mm(0.1))
                    {
                        ElementTransformUtils.MoveElement(doc, targetEl.Id, vector);
                        doc.Regenerate();
                        moved = FtToMm(vector.GetLength());
                    }
                    trans.Commit();
                }
                catch (Exception err)
                {
                    RollBack(trans);
                    message = "Nothing was changed - the element could not be moved: " + err.Message + "\nIt may be held by a connected fitting.";
                    return false;
                }
            }

            if (turned == 0.0 && moved == 0.0)
            {
                message = "Already aligned.";
                return true;
            }
            var parts = new List<string>();
            if (turned != 0.0) parts.Add("rotated " + F1(Math.Abs(turned)) + " degrees parallel");
            if (moved != 0.0) parts.Add("moved " + F0(moved) + "mm onto the centreline");
            string text = string.Join(" and ", parts);
            message = char.ToUpperInvariant(text[0]) + text.Substring(1) + ".";
            return true;
        }

        // ------------------------------------------------------------------ the pick loop the buttons call

        public delegate bool PairAction(Element a, Element b, out string message);

        /// <summary>Pick pairs and run action on each. Escape ends it. Returns how many worked; problems collects the messages.</summary>
        public int RunPairLoop(PairAction action, string prompt1, string prompt2, string title, bool keepGoing, List<string> problems)
        {
            int done = 0;
            // What was selected before the button (or handed over by CoordScape): one is the first of the pair, two are the pair.
            var before = new List<Element>();
            try
            {
                var filter = new MlCurveFilter();
                foreach (ElementId id in RevoBIM.Helpers.Preselect.Get(uidoc))
                {
                    Element one = doc.GetElement(id);
                    if (one != null && filter.AllowElement(one)) before.Add(one);
                }
                if (before.Count > 2) before.Clear();
                if (log != null && before.Count > 0) log.Add("using the selection: " + string.Join(", ", before.Select(e => ElementKind(e) + " " + e.Id.Value)));
            }
            catch (Exception err) { Debug("the selection could not be read: " + err.Message); before.Clear(); }
            while (true)
            {
                Element el1 = before.Count > 0 ? before[0] : Pick(prompt1);
                if (el1 == null) break;
                if (before.Count > 0) { try { uidoc.Selection.SetElementIds(new List<ElementId> { el1.Id }); } catch (Exception) { } }
                Element el2 = before.Count > 1 ? before[1] : Pick(prompt2);
                before.Clear();
                if (el2 == null) break;

                string message;
                bool ok;
                try
                {
                    ok = action(el1, el2, out message);
                }
                catch (Exception err)
                {
                    ok = false;
                    message = "Nothing was changed - " + err.Message;
                    Debug(err.ToString());
                }
                if (log != null)
                    log.Add("pair: " + ElementKind(el1) + " " + el1.Id.Value + " (" + SizeText(el1) + ") -> " + ElementKind(el2) + " " + el2.Id.Value +
                            " (" + SizeText(el2) + "): " + (ok ? "ok" : "refused") + " | " + (message ?? "").Replace("\n", " "));
                if (ok) done++;
                else
                {
                    problems.Add(message);
                    TaskDialog.Show(title, message);
                }
                if (!keepGoing) break;
            }
            return done;
        }

        /// <summary>
        /// Say how it went, by the 'report' setting. By default a run where everything worked says nothing at all, which is the
        /// point of driving it from a keyboard shortcut.
        /// </summary>
        public static void Report(int done, List<string> problems, string verb, Dictionary<string, string> settings, string title)
        {
            string mode = MlSettings.Get(settings, "report");
            if (mode == "never") return;
            if (mode == "problems" && problems.Count == 0) return;
            if (done == 0 && problems.Count == 0) return;

            var lines = new List<string> { verb + " " + Plural(done, "element") + "." };
            if (problems.Count > 0)
            {
                lines.Add("");
                lines.Add(Plural(problems.Count, "pick") + " left alone:");
                foreach (string message in problems.Take(8)) lines.Add("  - " + message.Replace("\n", " "));
                if (problems.Count > 8) lines.Add("  - and " + (problems.Count - 8) + " more");
            }
            TaskDialog.Show(title, string.Join("\n", lines));
        }

        private static string Plural(int count, string noun) { return count + " " + noun + (count == 1 ? "" : "s"); }
    }
}
