using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.FabTools
{
    /// <summary>
    /// Shared by the tools in the Fabrication Tools folder (Health Check, Split, Cut-In, Rotate / Flip, Resize / Change
    /// Service, Offset, Spool / Section, Spec Setter): settings files, debug logs, finding fabrication parts by scope,
    /// connectors, runs and picks. Every tool keeps its own version, settings file and debug file in %APPDATA%\RevoBIM.
    /// </summary>
    public static class Fab
    {
        public const double MmPerFt = 304.8;

        public static double Ft(double mm) { return mm / MmPerFt; }
        public static double Mm(double ft) { return ft * MmPerFt; }
        public static string F(double mm) { return mm.ToString("0.#", CultureInfo.InvariantCulture); }

        public static string Pt(XYZ p)
        {
            return p == null ? "-" : "(" + F(Mm(p.X)) + ", " + F(Mm(p.Y)) + ", " + F(Mm(p.Z)) + ")";
        }

        // ------------------------------------------------------------------ parts

        public static bool IsPart(Element e) { return e is FabricationPart; }

        public static bool IsHanger(FabricationPart p)
        {
            try { return p.IsAHanger(); } catch (Exception) { return false; }
        }

        public static bool IsStraight(FabricationPart p)
        {
            try { return p.IsAStraight(); } catch (Exception) { return false; }
        }

        public static bool IsTap(FabricationPart p)
        {
            try { return p.IsATap(); } catch (Exception) { return false; }
        }

        public static string Kind(FabricationPart p)
        {
            if (IsHanger(p)) return "hanger";
            if (IsStraight(p)) return "straight";
            if (IsTap(p)) return "tap";
            return "fitting";
        }

        public static string Name(FabricationPart p)
        {
            try { return p.Name; } catch (Exception) { return "?"; }
        }

        /// <summary>Which fabrication categories a scope collects. Hangers are their own category.</summary>
        public sealed class Cats
        {
            public bool Duct = true, Pipe = true, Containment = true, Hangers;

            public List<BuiltInCategory> List()
            {
                var l = new List<BuiltInCategory>();
                if (Duct) l.Add(BuiltInCategory.OST_FabricationDuctwork);
                if (Pipe) l.Add(BuiltInCategory.OST_FabricationPipework);
                if (Containment) l.Add(BuiltInCategory.OST_FabricationContainment);
                if (Hangers) l.Add(BuiltInCategory.OST_FabricationHangers);
                return l;
            }
        }

        public enum Scope { Selection, ActiveView, Project, Level }

        /// <summary>Fabrication parts of the given categories in the project, the active view or on one floor.</summary>
        public static List<FabricationPart> Collect(Document doc, View view, Scope scope, ElementId levelId, Cats cats, ICollection<ElementId> selection = null)
        {
            var result = new List<FabricationPart>();
            List<BuiltInCategory> list = cats.List();
            if (list.Count == 0) return result;
            if (scope == Scope.Selection)
            {
                foreach (ElementId id in selection ?? new List<ElementId>())
                {
                    var p = doc.GetElement(id) as FabricationPart;
                    if (p != null && p.Category != null && list.Contains(p.Category.BuiltInCategory)) result.Add(p);
                }
                return result;
            }
            FilteredElementCollector col = scope == Scope.ActiveView && view != null
                ? new FilteredElementCollector(doc, view.Id)
                : new FilteredElementCollector(doc);
            col = col.WherePasses(new ElementMulticategoryFilter(list)).WhereElementIsNotElementType();
            foreach (Element e in col)
            {
                var p = e as FabricationPart;
                if (p == null) continue;
                if (scope == Scope.Level && LevelOf(doc, p) != levelId) continue;
                result.Add(p);
            }
            return result;
        }

        /// <summary>The floor a part belongs to: its own level, else the highest level at or below its middle.</summary>
        public static ElementId LevelOf(Document doc, Element e)
        {
            try
            {
                if (e.LevelId != null && e.LevelId != ElementId.InvalidElementId) return e.LevelId;
            }
            catch (Exception) { }
            BoundingBoxXYZ bb = e.get_BoundingBox(null);
            if (bb == null) return ElementId.InvalidElementId;
            double z = (bb.Min.Z + bb.Max.Z) / 2;
            Level best = null;
            foreach (Level l in Levels(doc))
                if (l.Elevation <= z + 1e-6) best = l;
            return best == null ? ElementId.InvalidElementId : best.Id;
        }

        public static List<Level> Levels(Document doc)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).ToList();
        }

        public static string LevelName(Document doc, ElementId id)
        {
            if (id == null || id == ElementId.InvalidElementId) return "-";
            Element l = doc.GetElement(id);
            return l == null ? "-" : l.Name;
        }

        // ------------------------------------------------------------------ connectors

        public static List<Connector> Ends(FabricationPart p, bool openOnly = false)
        {
            var list = new List<Connector>();
            try
            {
                foreach (Connector c in p.ConnectorManager.Connectors)
                {
                    if (c.ConnectorType != ConnectorType.End) continue;
                    if (openOnly && c.IsConnected) continue;
                    list.Add(c);
                }
            }
            catch (Exception) { }
            return list;
        }

        public static int ConnectedEnds(FabricationPart p)
        {
            return Ends(p).Count(c => c.IsConnected);
        }

        /// <summary>The parts on the other side of p's connected ends.</summary>
        public static List<Element> Neighbours(Element e)
        {
            var list = new List<Element>();
            ConnectorManager cm = Manager(e);
            if (cm == null) return list;
            foreach (Connector c in cm.Connectors)
            {
                if (!c.IsConnected) continue;
                foreach (Connector r in c.AllRefs)
                {
                    Element o = r.Owner;
                    if (o != null && o.Id != e.Id && !list.Any(x => x.Id == o.Id)) list.Add(o);
                }
            }
            return list;
        }

        public static ConnectorManager Manager(Element e)
        {
            try
            {
                if (e is FabricationPart) return ((FabricationPart)e).ConnectorManager;
                if (e is MEPCurve) return ((MEPCurve)e).ConnectorManager;
                if (e is FamilyInstance) return ((FamilyInstance)e).MEPModel?.ConnectorManager;
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>The two end points of a straight, for splitting and cutting in along it.</summary>
        public static bool Axis(FabricationPart straight, out XYZ a, out XYZ b)
        {
            a = b = null;
            List<Connector> ends = Ends(straight);
            if (ends.Count < 2) return false;
            a = ends[0].Origin;
            b = ends[1].Origin;
            return a.DistanceTo(b) > 1e-6;
        }

        /// <summary>The point on segment ab nearest p (clamped to the segment).</summary>
        public static XYZ Project(XYZ a, XYZ b, XYZ p)
        {
            XYZ d = b - a;
            double len2 = d.DotProduct(d);
            if (len2 < 1e-12) return a;
            double t = Math.Max(0, Math.Min(1, (p - a).DotProduct(d) / len2));
            return a + d.Multiply(t);
        }

        /// <summary>The size an end shows: (width, depth) in feet, a round end giving its diameter twice.</summary>
        public static void EndSize(Connector c, out double w, out double h)
        {
            w = h = 0;
            try
            {
                if (c.Shape == ConnectorProfileType.Round) { w = h = c.Radius * 2; return; }
                w = c.Width;
                h = c.Height;
            }
            catch (Exception) { }
        }

        /// <summary>The largest side or diameter of a part's first end, in mm.</summary>
        public static double LargestSideMm(FabricationPart p)
        {
            Connector c = Ends(p).FirstOrDefault();
            if (c == null) return 0;
            double w, h;
            EndSize(c, out w, out h);
            return Mm(Math.Max(w, h));
        }

        /// <summary>Every part reached from the seeds through connected connectors (fabrication parts only), seeds first.</summary>
        public static List<FabricationPart> Run(Document doc, IEnumerable<FabricationPart> seeds, int max = 20000)
        {
            var seen = new HashSet<ElementId>();
            var order = new List<FabricationPart>();
            var todo = new Queue<FabricationPart>();
            foreach (FabricationPart s in seeds)
                if (seen.Add(s.Id)) { todo.Enqueue(s); }
            while (todo.Count > 0 && order.Count < max)
            {
                FabricationPart p = todo.Dequeue();
                order.Add(p);
                foreach (Element n in Neighbours(p))
                {
                    var fp = n as FabricationPart;
                    if (fp != null && !IsHanger(fp) && seen.Add(fp.Id)) todo.Enqueue(fp);
                }
            }
            return order;
        }

        /// <summary>
        /// Pairs of parts whose open ends are within maxMm of each other and face each other (or touch), closest first.
        /// For the tools that rejoin what they broke (Resize / Change Service, Offset).
        /// </summary>
        public static List<KeyValuePair<FabricationPart, FabricationPart>> NearPairs(IEnumerable<FabricationPart> parts, double maxMm)
        {
            var ends = new List<KeyValuePair<FabricationPart, Connector>>();
            foreach (FabricationPart p in parts)
                if (!IsHanger(p))
                    foreach (Connector c in Ends(p, true)) ends.Add(new KeyValuePair<FabricationPart, Connector>(p, c));
            var found = new List<Tuple<double, FabricationPart, FabricationPart>>();
            double max = Ft(maxMm);
            for (int i = 0; i < ends.Count; i++)
                for (int j = i + 1; j < ends.Count; j++)
                {
                    if (ends[i].Key.Id == ends[j].Key.Id) continue;
                    double d = ends[i].Value.Origin.DistanceTo(ends[j].Value.Origin);
                    if (d > max) continue;
                    double facing = ends[i].Value.CoordinateSystem.BasisZ.DotProduct(ends[j].Value.CoordinateSystem.BasisZ);
                    if (facing > -0.5 && d > Ft(5)) continue;
                    found.Add(Tuple.Create(d, ends[i].Key, ends[j].Key));
                }
            var used = new HashSet<string>();
            var pairs = new List<KeyValuePair<FabricationPart, FabricationPart>>();
            foreach (var f in found.OrderBy(f => f.Item1))
            {
                string k = f.Item2.Id.Value < f.Item3.Id.Value ? f.Item2.Id + "-" + f.Item3.Id : f.Item3.Id + "-" + f.Item2.Id;
                if (used.Add(k)) pairs.Add(new KeyValuePair<FabricationPart, FabricationPart>(f.Item2, f.Item3));
            }
            return pairs;
        }

        /// <summary>Fabrication parts (not hangers) whose bounding boxes touch the box round the given parts, grown by growMm.</summary>
        public static List<FabricationPart> Around(Document doc, IEnumerable<ElementId> ids, double growMm)
        {
            XYZ min = null, max = null;
            foreach (ElementId id in ids)
            {
                Element e = doc.GetElement(id);
                BoundingBoxXYZ bb = e == null ? null : e.get_BoundingBox(null);
                if (bb == null) continue;
                min = min == null ? bb.Min : new XYZ(Math.Min(min.X, bb.Min.X), Math.Min(min.Y, bb.Min.Y), Math.Min(min.Z, bb.Min.Z));
                max = max == null ? bb.Max : new XYZ(Math.Max(max.X, bb.Max.X), Math.Max(max.Y, bb.Max.Y), Math.Max(max.Z, bb.Max.Z));
            }
            if (min == null) return new List<FabricationPart>();
            XYZ g = new XYZ(Ft(growMm), Ft(growMm), Ft(growMm));
            var filter = new BoundingBoxIntersectsFilter(new Outline(min - g, max + g));
            return new FilteredElementCollector(doc).OfClass(typeof(FabricationPart)).WherePasses(filter)
                       .Cast<FabricationPart>().Where(p => !IsHanger(p)).ToList();
        }

        // ------------------------------------------------------------------ the fabrication configuration

        public static FabricationConfiguration Config(Document doc)
        {
            try { return FabricationConfiguration.GetFabricationConfiguration(doc); } catch (Exception) { return null; }
        }

        /// <summary>The loaded services, by name.</summary>
        public static List<FabricationService> Services(Document doc)
        {
            FabricationConfiguration cfg = Config(doc);
            if (cfg == null) return new List<FabricationService>();
            try { return cfg.GetAllLoadedServices().OrderBy(s => s.Name).ToList(); } catch (Exception) { return new List<FabricationService>(); }
        }

        /// <summary>Every button of a service, palette by palette.</summary>
        public static List<FabricationServiceButton> Buttons(FabricationService s)
        {
            var list = new List<FabricationServiceButton>();
            if (s == null) return list;
            int palettes = 1;
            try { palettes = Math.Max(1, s.PaletteCount); } catch (Exception) { }
            for (int p = 0; p < palettes; p++)
            {
                int n = 0;
                try { n = s.GetButtonCount(p); } catch (Exception) { }
                for (int i = 0; i < n; i++)
                {
                    try { list.Add(s.GetButton(p, i)); } catch (Exception) { }
                }
            }
            return list;
        }

        public static string PaletteName(FabricationService s, int palette)
        {
            try { return s.GetPaletteName(palette); } catch (Exception) { return "Palette " + (palette + 1); }
        }

        // ------------------------------------------------------------------ picks

        public sealed class PartFilter : ISelectionFilter
        {
            private readonly Func<FabricationPart, bool> _ok;
            public PartFilter(Func<FabricationPart, bool> ok) { _ok = ok; }
            public bool AllowElement(Element e) { var p = e as FabricationPart; return p != null && _ok(p); }
            public bool AllowReference(Reference r, XYZ p) { return true; }
        }

        /// <summary>One pick; null on Escape. point is where on the element the click landed (may be null).</summary>
        public static FabricationPart Pick(UIDocument uidoc, Func<FabricationPart, bool> ok, string prompt, out XYZ point, bool onElement = false)
        {
            point = null;
            try
            {
                Reference r = uidoc.Selection.PickObject(onElement ? ObjectType.PointOnElement : ObjectType.Element, new PartFilter(ok), prompt);
                point = r.GlobalPoint;
                return uidoc.Document.GetElement(r) as FabricationPart;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return null;
            }
        }

        public static List<FabricationPart> PickMany(UIDocument uidoc, Func<FabricationPart, bool> ok, string prompt)
        {
            try
            {
                IList<Reference> refs = uidoc.Selection.PickObjects(ObjectType.Element, new PartFilter(ok), prompt);
                return refs.Select(r => uidoc.Document.GetElement(r) as FabricationPart).Where(p => p != null).ToList();
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return new List<FabricationPart>();
            }
        }

        /// <summary>The current selection's fabrication parts passing ok.</summary>
        public static List<FabricationPart> Selected(UIDocument uidoc, Func<FabricationPart, bool> ok)
        {
            return uidoc.Selection.GetElementIds().Select(id => uidoc.Document.GetElement(id) as FabricationPart)
                        .Where(p => p != null && ok(p)).ToList();
        }

        // ------------------------------------------------------------------ transactions

        /// <summary>Starts t with Revit's warnings deleted, so a run is not stopped by a warning box.</summary>
        public static void Quiet(Transaction t)
        {
            FailureHandlingOptions o = t.GetFailureHandlingOptions();
            o.SetFailuresPreprocessor(new WarningSwallower());
            o.SetClearAfterRollback(true);
            t.SetFailureHandlingOptions(o);
        }

        public sealed class WarningSwallower : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
            {
                foreach (FailureMessageAccessor f in fa.GetFailureMessages())
                    if (f.GetSeverity() == FailureSeverity.Warning) fa.DeleteWarning(f);
                return FailureProcessingResult.Continue;
            }
        }
    }

    /// <summary>A tool's settings: plain key=value lines in %APPDATA%\RevoBIM\&lt;file&gt;.</summary>
    public sealed class FabSettings
    {
        private readonly string _path;
        private readonly Dictionary<string, string> _v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public FabSettings(string file, params string[] defaults)
        {
            _path = Path.Combine(RevoBuild.DataDir(), file);
            for (int i = 0; i + 1 < defaults.Length; i += 2) _v[defaults[i]] = defaults[i + 1];
            try
            {
                if (!File.Exists(_path)) return;
                foreach (string raw in File.ReadAllLines(_path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq > 0) _v[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            catch (Exception) { }
        }

        public string Path_ { get { return _path; } }

        public string Get(string key, string fallback = "")
        {
            string v;
            return _v.TryGetValue(key, out v) ? v : fallback;
        }

        public double Num(string key, double fallback)
        {
            double d;
            return double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : fallback;
        }

        public bool On(string key, bool fallback = false)
        {
            string v = Get(key, null);
            if (v == null) return fallback;
            return v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        public void Set(string key, string value) { _v[key] = value ?? ""; }
        public void Set(string key, double value) { _v[key] = value.ToString(CultureInfo.InvariantCulture); }
        public void Set(string key, bool value) { _v[key] = value ? "1" : "0"; }

        /// <summary>Keys starting with prefix, in file order of their numeric suffix (rule1, rule2...).</summary>
        public List<string> Series(string prefix)
        {
            return _v.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(k => { int n; return int.TryParse(k.Substring(prefix.Length), out n) ? n : int.MaxValue; })
                     .Select(k => _v[k]).ToList();
        }

        public void ClearSeries(string prefix)
        {
            foreach (string k in _v.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList()) _v.Remove(k);
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                var sb = new StringBuilder("# RevoBIM fabrication tool settings\r\n");
                foreach (KeyValuePair<string, string> kv in _v) sb.Append(kv.Key).Append('=').Append(kv.Value).Append("\r\n");
                File.WriteAllText(_path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }
    }

    /// <summary>A tool's debug log, restarted each run, opening with the tool and build line.</summary>
    public sealed class FabLog
    {
        private readonly string _path;
        private bool _started;

        public FabLog(string file, string tool, string version)
        {
            _path = Path.Combine(RevoBuild.DataDir(), file);
            Write("build: " + tool + " " + version + " | " + RevoBuild.Info());
            Write("time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        }

        public string Path_ { get { return _path; } }

        public void Write(string line)
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                if (_started) File.AppendAllText(_path, line + "\r\n", new UTF8Encoding(false));
                else File.WriteAllText(_path, line + "\r\n", new UTF8Encoding(false));
                _started = true;
            }
            catch (Exception) { }
        }

        /// <summary>Writes a failure to &lt;tool&gt;_last_error.txt and shows it.</summary>
        public static void Fail(string tool, string file, string stage, Exception err)
        {
            string text = tool + " stopped while " + stage + ".\n\n" + err;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(Path.Combine(RevoBuild.DataDir(), file), text + "\n\n" + RevoBuild.Info(), new UTF8Encoding(false));
            }
            catch (Exception) { }
            try { TaskDialog.Show("RevoBIM " + tool, text); } catch (Exception) { }
        }
    }
}
