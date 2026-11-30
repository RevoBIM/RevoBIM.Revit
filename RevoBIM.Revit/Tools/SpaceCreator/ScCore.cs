using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevoBIM.Tools.SpaceCreator
{
    /// <summary>
    /// Space Creator: version, remembered settings and the pick log (port of the settings and logging half of
    /// lib/revobim/space_creator_core.py). Settings are plain key=value text at %APPDATA%\RevoBIM\space_creator.txt,
    /// the same file the pyRevit tool used; Defaults is also the whitelist.
    /// </summary>
    public static class ScSettings
    {
        /// <summary>The C# port of pyRevit Space Creator 4.0.0.</summary>
        public const string Version = "4.0.1";

        /// <summary>Rooms per transaction (sc_context.CHUNK_SIZE).</summary>
        public const int ChunkSize = 25;

        public const string NoneWorkset = "(none - do not assign)";

        public static readonly string[] Keys =
        {
            "scope", "room_source", "create_separation_lines", "clear_existing", "push_to_ceiling",
            "inherit_room_name", "workset_name", "boundary_mode", "theme",
        };

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "scope", "current_view" },          // current_view | all_project
            { "room_source", "both" },            // host | links | both
            { "create_separation_lines", "1" },
            { "clear_existing", "0" },
            { "push_to_ceiling", "0" },
            { "inherit_room_name", "1" },
            { "workset_name", "" },
            { "boundary_mode", "lines" },         // lines | native (manual tab)
            { "theme", "follow" },                // follow | dark | light
        };

        public static string Dir()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(root)) root = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(root, "RevoBIM");
        }

        public static string SettingsPath() { return Path.Combine(Dir(), "space_creator.txt"); }
        public static string PickLogPath() { return Path.Combine(Dir(), "space_creator_pick.log"); }
        public static string ErrorPath() { return Path.Combine(Dir(), "space_creator_last_error.txt"); }

        public static Dictionary<string, string> Load()
        {
            var settings = new Dictionary<string, string>(Defaults);
            try
            {
                string path = SettingsPath();
                if (!File.Exists(path)) return settings;
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.IndexOf('=') < 0) continue;
                    int at = line.IndexOf('=');
                    string key = line.Substring(0, at).Trim();
                    if (Defaults.ContainsKey(key)) settings[key] = line.Substring(at + 1).Trim();
                }
            }
            catch (Exception)
            {
            }
            return settings;
        }

        public static void Save(Dictionary<string, string> settings)
        {
            try
            {
                Directory.CreateDirectory(Dir());
                var lines = new List<string>();
                foreach (string key in Keys)
                {
                    string value;
                    if (!settings.TryGetValue(key, out value) || value == null) value = Defaults[key];
                    lines.Add(key + "=" + value.Replace("\r", " ").Replace("\n", " "));
                }
                File.WriteAllText(SettingsPath(), string.Join("\n", lines), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static string Get(string key)
        {
            string value;
            return Load().TryGetValue(key, out value) ? value : "";
        }

        public static void Set(string key, string value)
        {
            Dictionary<string, string> settings = Load();
            settings[key] = value ?? "";
            Save(settings);
        }

        /// <summary>Which build is running: tool version, add-in version, the DLL and when it was written.</summary>
        public static string BuildInfo()
        {
            try
            {
                System.Reflection.Assembly asm = typeof(ScSettings).Assembly;
                string path = asm.Location;
                string written = File.Exists(path) ? File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "?";
                return "Space Creator v" + Version + ", add-in " + asm.GetName().Version + ", DLL " + path + " (" + written + ")";
            }
            catch (Exception)
            {
                return "Space Creator v" + Version;
            }
        }
    }

    /// <summary>
    /// The pick log (core.log_pick): every line goes to %APPDATA%\RevoBIM\space_creator_pick.log and to any registered
    /// sink, so the window's Debug log shows the same record. The first line of a session names the build.
    /// </summary>
    public static class ScLog
    {
        private static readonly List<Action<string>> Sinks = new List<Action<string>>();
        private static bool headerWritten;

        public static void AddSink(Action<string> sink)
        {
            if (sink != null && !Sinks.Contains(sink)) Sinks.Add(sink);
        }

        public static void ClearSinks()
        {
            Sinks.Clear();
        }

        public static void Write(string message)
        {
            string text = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + message;
            try
            {
                Directory.CreateDirectory(ScSettings.Dir());
                var sb = new StringBuilder();
                if (!headerWritten)
                {
                    headerWritten = true;
                    try
                    {
                        var info = new FileInfo(ScSettings.PickLogPath());
                        if (info.Exists && info.Length > 2 * 1024 * 1024) info.Delete();
                    }
                    catch (Exception)
                    {
                    }
                    sb.Append("---- ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("  ")
                      .Append(ScSettings.BuildInfo()).Append('\n');
                }
                sb.Append(text).Append('\n');
                File.AppendAllText(ScSettings.PickLogPath(), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            foreach (Action<string> sink in Sinks.ToList())
            {
                try
                {
                    sink(text);
                }
                catch (Exception)
                {
                }
            }
        }
    }

    /// <summary>A place rooms are read from: this model ("host") or one loaded link (key = link instance id).</summary>
    public sealed class RoomSource
    {
        public string Key;
        public string Label;
        public RevitLinkInstance Link;
        public Document LinkDoc;
    }

    /// <summary>A room in a link, with its location point in host coordinates (get_linked_room_records).</summary>
    public sealed class LinkedRecord
    {
        public RevitLinkInstance Link;
        public string LinkTitle;
        public Room Room;
        public Transform Transform;
        public XYZ HostPoint;
        public string Level;
    }

    /// <summary>One row of the From List window (list_all_linked_rooms).</summary>
    public sealed class RoomEntry
    {
        public RevitLinkInstance Link;
        public string LinkTitle;
        public Room Room;
        public ElementId RoomId;
        public string Level;
        public double Elevation;
        public string Number;
        public string Name;
    }

    /// <summary>A band of host elevations (feet); either end null means unbounded. A null Band means every level.</summary>
    public sealed class Band
    {
        public double? Low;
        public double? High;

        public Band(double? low, double? high)
        {
            Low = low;
            High = high;
        }

        public bool Unbounded
        {
            get { return Low == null && High == null; }
        }
    }

    /// <summary>
    /// Room and space logic shared by the three tabs (port of lib/revobim/space_creator_core.py). Every write here
    /// must be called inside a transaction the caller owns.
    /// </summary>
    public static class ScCore
    {
        public const double MmPerFoot = 304.8;
        public const double DefaultTolerance = 0.0026;      // ~1/32", Revit's short curve tolerance
        public const double CollinearTolerance = 1.0e-6;
        public const double LevelBucket = 1.0;              // ft, bucket width for matching spaces to levels
        public const double BoxClickTolerance = 0.02;       // ft; below this a drag is really a click
        public const double LevelBand = 4.0;                // ft; fallback band when a view range cannot be read
        public const double BandPadding = 1.0;              // ft; slack added to a view range for base offsets

        // ------------------------------------------------------------------ cross-version helpers

        /// <summary>
        /// A level's elevation in the same coordinates as geometry. Level.Elevation follows the level's Elevation Base
        /// (often the Survey Point); ProjectElevation is the internal one points are compared against.
        /// </summary>
        public static double? LevelElevation(Level level)
        {
            if (level == null) return null;
            try
            {
                return level.ProjectElevation;
            }
            catch (Exception)
            {
            }
            try
            {
                return level.Elevation;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static long IdValue(ElementId id)
        {
            return id == null ? 0 : id.Value;
        }

        public static int Mm(double feet)
        {
            try
            {
                return (int)Math.Round(feet * MmPerFoot, MidpointRounding.AwayFromZero);
            }
            catch (Exception)
            {
                return 0;
            }
        }

        public static double Feet(double millimetres)
        {
            return millimetres / MmPerFoot;
        }

        public static string Str(double value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        public static Level RoomLevel(SpatialElement room)
        {
            try
            {
                return room.Level;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static XYZ LocationPoint(Element element)
        {
            try
            {
                var loc = element.Location as LocationPoint;
                return loc == null ? null : loc.Point;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static double SafeArea(SpatialElement element)
        {
            try
            {
                return element.Area;
            }
            catch (Exception)
            {
                return 0.0;
            }
        }

        public static string DocTitle(Document doc, string fallback = "link")
        {
            try
            {
                return doc.Title;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        // ------------------------------------------------------------------ names and numbers

        /// <summary>The room / space name, by the built-in parameter Revit shows first, then the element's name.</summary>
        public static string ElementName(Element element)
        {
            if (element == null) return "";
            try
            {
                Parameter p = element.get_Parameter(BuiltInParameter.ROOM_NAME);
                if (p != null)
                {
                    string v = p.AsString();
                    if (!string.IsNullOrEmpty(v)) return v;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                string v = element.Name;
                if (!string.IsNullOrEmpty(v)) return v;
            }
            catch (Exception)
            {
            }
            try
            {
                Parameter p = element.LookupParameter("Name");
                if (p != null) return p.AsString() ?? "";
            }
            catch (Exception)
            {
            }
            return "";
        }

        public static string RoomNumber(Element element)
        {
            if (element == null) return "";
            try
            {
                Parameter p = element.get_Parameter(BuiltInParameter.ROOM_NUMBER);
                if (p != null)
                {
                    string v = p.AsString();
                    if (!string.IsNullOrEmpty(v)) return v;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                var spatial = element as SpatialElement;
                if (spatial != null && !string.IsNullOrEmpty(spatial.Number)) return spatial.Number;
            }
            catch (Exception)
            {
            }
            try
            {
                Parameter p = element.LookupParameter("Number");
                if (p != null) return p.AsString() ?? "";
            }
            catch (Exception)
            {
            }
            return "";
        }

        public static bool SetElementName(Element element, string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            try
            {
                Parameter p = element.get_Parameter(BuiltInParameter.ROOM_NAME);
                if (p != null && !p.IsReadOnly)
                {
                    p.Set(value);
                    return true;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                element.Name = value;
                return true;
            }
            catch (Exception)
            {
            }
            return false;
        }

        public static bool InheritNameFromRoom(Element space, Element room)
        {
            string name = ElementName(room);
            if (string.IsNullOrEmpty(name)) return false;
            return SetElementName(space, name);
        }

        /// <summary>Sorts "R10" after "R9" (_natural_key): a run of digits compares as a number, after any letter.</summary>
        public static int NaturalCompare(string a, string b)
        {
            List<object[]> ka = NaturalKey(a), kb = NaturalKey(b);
            int n = Math.Min(ka.Count, kb.Count);
            for (int i = 0; i < n; i++)
            {
                int c = ((int)ka[i][0]).CompareTo((int)kb[i][0]);
                if (c != 0) return c;
                c = ((long)ka[i][1]).CompareTo((long)kb[i][1]);
                if (c != 0) return c;
                c = string.CompareOrdinal((string)ka[i][2], (string)kb[i][2]);
                if (c != 0) return c;
            }
            return ka.Count.CompareTo(kb.Count);
        }

        private static List<object[]> NaturalKey(string text)
        {
            var parts = new List<object[]>();
            string digits = "";
            foreach (char ch in text ?? "")
            {
                if (char.IsDigit(ch))
                {
                    digits += ch;
                    continue;
                }
                if (digits.Length > 0)
                {
                    parts.Add(new object[] { 1, ParseLong(digits), "" });
                    digits = "";
                }
                parts.Add(new object[] { 0, 0L, char.ToLowerInvariant(ch).ToString() });
            }
            if (digits.Length > 0) parts.Add(new object[] { 1, ParseLong(digits), "" });
            return parts;
        }

        private static long ParseLong(string digits)
        {
            long v;
            return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out v) ? v : long.MaxValue;
        }

        public static string Lower(string text)
        {
            return (text ?? "").ToLowerInvariant();
        }

        // ------------------------------------------------------------------ worksets

        /// <summary>User worksets as (name, id), sorted by name; empty on a model that is not workshared.</summary>
        public static List<KeyValuePair<string, WorksetId>> UserWorksets(Document doc)
        {
            var result = new List<KeyValuePair<string, WorksetId>>();
            try
            {
                if (!doc.IsWorkshared) return result;
                foreach (Workset ws in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
                    result.Add(new KeyValuePair<string, WorksetId>(ws.Name, ws.Id));
            }
            catch (Exception)
            {
            }
            result.Sort((x, y) => string.Compare(Lower(x.Key), Lower(y.Key), StringComparison.Ordinal));
            return result;
        }

        public static bool SetElementWorkset(Element element, WorksetId worksetId)
        {
            if (worksetId == null) return false;
            try
            {
                Parameter p = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                if (p != null && !p.IsReadOnly)
                {
                    p.Set(worksetId.IntegerValue);
                    return true;
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        // ------------------------------------------------------------------ temporary room visibility

        /// <summary>
        /// Sets every link in the view to By Host View so the host's now-visible room categories reach the linked rooms.
        /// Returns what to restore; error is the first refusal. Must be called inside a transaction.
        /// </summary>
        public static List<KeyValuePair<ElementId, object>> ForceLinksByHostView(Document doc, View view, out string error)
        {
            var restore = new List<KeyValuePair<ElementId, object>>();
            error = null;
#if REVIT2023
            // Revit 2023 has no per-view link display overrides (RevitLinkGraphicsSettings arrived in 2024): links keep
            // their own setting, and only the room categories are turned on for the pick.
            return restore;
#else
            List<Element> links;
            try
            {
                links = new FilteredElementCollector(doc, view.Id).OfClass(typeof(RevitLinkInstance)).ToElements().ToList();
            }
            catch (Exception ex)
            {
                error = "could not list links: " + ex.Message;
                return restore;
            }
            foreach (Element link in links)
            {
                RevitLinkGraphicsSettings current;
                try
                {
                    current = view.GetLinkOverrides(link.Id);
                }
                catch (Exception)
                {
                    continue;
                }
                try
                {
                    if (current != null && current.LinkVisibilityType == LinkVisibility.ByHostView) continue;
                }
                catch (Exception)
                {
                }
                try
                {
                    var wanted = new RevitLinkGraphicsSettings();
                    wanted.LinkVisibilityType = LinkVisibility.ByHostView;
                    view.SetLinkOverrides(link.Id, wanted);
                    restore.Add(new KeyValuePair<ElementId, object>(link.Id, current));
                }
                catch (Exception ex)
                {
                    if (error == null) error = ex.Message;
                }
            }
            return restore;
#endif
        }

        public static void RestoreLinkOverrides(View view, List<KeyValuePair<ElementId, object>> restore)
        {
#if !REVIT2023
            foreach (var entry in restore)
            {
                try
                {
                    var settings = entry.Value as RevitLinkGraphicsSettings;
                    if (settings != null) view.SetLinkOverrides(entry.Key, settings);
                    else view.RemoveLinkOverrides(entry.Key);
                }
                catch (Exception)
                {
                }
            }
#endif
        }

        /// <summary>
        /// Turns Rooms, Room Reference, Room Interior Fill and RVT Links on in the view where hidden. Returns what to
        /// turn back off. Must be called inside a transaction.
        /// </summary>
        public static List<ElementId> ShowRoomCategories(Document doc, View view, out string error)
        {
            var restore = new List<ElementId>();
            error = null;
            var cats = new[]
            {
                new KeyValuePair<string, BuiltInCategory>("OST_Rooms", BuiltInCategory.OST_Rooms),
                new KeyValuePair<string, BuiltInCategory>("OST_RoomReference", BuiltInCategory.OST_RoomReference),
                new KeyValuePair<string, BuiltInCategory>("OST_RoomInteriorFill", BuiltInCategory.OST_RoomInteriorFill),
                new KeyValuePair<string, BuiltInCategory>("OST_RvtLinks", BuiltInCategory.OST_RvtLinks),
            };
            foreach (var entry in cats)
            {
                Category category = null;
                try
                {
                    category = Category.GetCategory(doc, entry.Value);
                }
                catch (Exception)
                {
                }
                if (category == null) continue;
                bool hidden;
                try
                {
                    hidden = view.GetCategoryHidden(category.Id);
                }
                catch (Exception)
                {
                    continue;
                }
                if (!hidden) continue;
                try
                {
                    view.SetCategoryHidden(category.Id, false);
                    restore.Add(category.Id);
                }
                catch (Exception ex)
                {
                    if (error == null) error = entry.Key + ": " + ex.Message;
                }
            }
            return restore;
        }

        public static void RestoreCategoryVisibility(View view, List<ElementId> restore)
        {
            foreach (ElementId id in restore)
            {
                try
                {
                    view.SetCategoryHidden(id, true);
                }
                catch (Exception)
                {
                }
            }
        }

        // ------------------------------------------------------------------ room collection

        /// <summary>Placed rooms (area above zero); scope "current_view" reads the active view, anything else the project.</summary>
        public static List<Room> GetRooms(Document doc, string scope, View activeView)
        {
            var rooms = new List<Room>();
            try
            {
                FilteredElementCollector collector = scope == "current_view" && activeView != null
                    ? new FilteredElementCollector(doc, activeView.Id)
                    : new FilteredElementCollector(doc);
                foreach (Element el in collector.OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType())
                {
                    var room = el as Room;
                    if (room != null && SafeArea(room) > 0) rooms.Add(room);
                }
            }
            catch (Exception)
            {
            }
            return rooms;
        }

        public static void ExistingSpacesAndLines(Document doc, string scope, View activeView, out List<ElementId> spaces, out List<ElementId> lines)
        {
            spaces = new List<ElementId>();
            lines = new List<ElementId>();
            try
            {
                bool inView = scope == "current_view" && activeView != null;
                FilteredElementCollector c1 = inView ? new FilteredElementCollector(doc, activeView.Id) : new FilteredElementCollector(doc);
                FilteredElementCollector c2 = inView ? new FilteredElementCollector(doc, activeView.Id) : new FilteredElementCollector(doc);
                spaces.AddRange(c1.OfCategory(BuiltInCategory.OST_MEPSpaces).WhereElementIsNotElementType().ToElementIds());
                lines.AddRange(c2.OfCategory(BuiltInCategory.OST_MEPSpaceSeparationLines).WhereElementIsNotElementType().ToElementIds());
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Every placed space in the document - project-wide, so a room spaced elsewhere is not spaced twice.</summary>
        public static List<SpatialElement> AllSpaces(Document doc)
        {
            var spaces = new List<SpatialElement>();
            try
            {
                foreach (Element el in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_MEPSpaces).WhereElementIsNotElementType())
                {
                    var sp = el as SpatialElement;
                    if (sp == null) continue;
                    double area;
                    try
                    {
                        area = sp.Area;
                    }
                    catch (Exception)
                    {
                        spaces.Add(sp);
                        continue;
                    }
                    if (area > 0) spaces.Add(sp);
                }
            }
            catch (Exception)
            {
            }
            return spaces;
        }

        public static List<KeyValuePair<RevitLinkInstance, Document>> LoadedLinks(Document doc)
        {
            var result = new List<KeyValuePair<RevitLinkInstance, Document>>();
            try
            {
                foreach (RevitLinkInstance link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    Document linkDoc = null;
                    try
                    {
                        linkDoc = link.GetLinkDocument();
                    }
                    catch (Exception)
                    {
                    }
                    if (linkDoc != null) result.Add(new KeyValuePair<RevitLinkInstance, Document>(link, linkDoc));
                }
            }
            catch (Exception)
            {
            }
            return result;
        }

        public static List<Room> LinkRooms(Document linkDoc)
        {
            return GetRooms(linkDoc, "all_project", null);
        }

        // ------------------------------------------------------------------ space separation lines

        private static double ShortCurveTolerance(Document doc)
        {
            try
            {
                double v = doc.Application.ShortCurveTolerance;
                if (v > 0) return v;
            }
            catch (Exception)
            {
            }
            return DefaultTolerance;
        }

        private static bool PtsEqual(XYZ a, XYZ b, double tol)
        {
            try
            {
                return a.DistanceTo(b) <= tol;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// The curve with its ends (and an arc's middle) moved onto the z plane: NewSpaceBoundaryLines rejects a curve
        /// that is not on its sketch plane.
        /// </summary>
        private static Curve FlattenCurve(Curve curve, double z)
        {
            try
            {
                XYZ p0 = curve.GetEndPoint(0), p1 = curve.GetEndPoint(1);
                var f0 = new XYZ(p0.X, p0.Y, z);
                var f1 = new XYZ(p1.X, p1.Y, z);
                if (curve is Line) return Line.CreateBound(f0, f1);
                XYZ mid = curve.Evaluate(0.5, true);
                // Arc.Create(end0, end1, pointOnArc). The pyRevit call passed the middle as the second end, which drew a
                // different arc; this is the arc the room actually has.
                return Arc.Create(f0, f1, new XYZ(mid.X, mid.Y, z));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Curve TryMerge(Curve a, Curve b, double tol)
        {
            var la = a as Line;
            var lb = b as Line;
            if (la == null || lb == null) return null;
            if (!PtsEqual(la.GetEndPoint(1), lb.GetEndPoint(0), tol)) return null;
            try
            {
                XYZ da = la.Direction, db = lb.Direction;
                if (da.CrossProduct(db).GetLength() > CollinearTolerance) return null;
                if (da.DotProduct(db) < 0) return null;
                return Line.CreateBound(la.GetEndPoint(0), lb.GetEndPoint(1));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static List<Curve> MergeCollinear(List<Curve> chain, double tol, bool closed)
        {
            if (chain.Count == 0) return chain;
            var merged = new List<Curve> { chain[0] };
            for (int i = 1; i < chain.Count; i++)
            {
                Curve combined = TryMerge(merged[merged.Count - 1], chain[i], tol);
                if (combined != null) merged[merged.Count - 1] = combined;
                else merged.Add(chain[i]);
            }
            // the seam where the loop closes is a join like any other
            if (closed && merged.Count > 1)
            {
                Curve combined = TryMerge(merged[merged.Count - 1], merged[0], tol);
                if (combined != null)
                {
                    merged[0] = combined;
                    merged.RemoveAt(merged.Count - 1);
                }
            }
            return merged;
        }

        /// <summary>Orders curves end to end, bridges gaps, closes the loop and merges collinear runs into one perimeter.</summary>
        public static List<Curve> StitchCurveLoop(IEnumerable<Curve> curves, double tol, bool closeLoop)
        {
            var remaining = new List<Curve>();
            foreach (Curve c in curves)
            {
                if (c == null) continue;
                try
                {
                    if (c.Length <= tol) continue;
                }
                catch (Exception)
                {
                }
                remaining.Add(c);
            }
            if (remaining.Count == 0) return new List<Curve>();

            var chain = new List<Curve> { remaining[0] };
            remaining.RemoveAt(0);
            while (remaining.Count > 0)
            {
                XYZ end = chain[chain.Count - 1].GetEndPoint(1);
                int matchedIndex = -1;
                Curve matched = null;
                for (int i = 0; i < remaining.Count; i++)
                {
                    Curve c = remaining[i];
                    if (PtsEqual(end, c.GetEndPoint(0), tol))
                    {
                        matchedIndex = i;
                        matched = c;
                        break;
                    }
                    if (PtsEqual(end, c.GetEndPoint(1), tol))
                    {
                        try
                        {
                            matched = c.CreateReversed();
                            matchedIndex = i;
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        break;
                    }
                }

                if (matched == null)
                {
                    // nothing joins on: bridge to the nearest remaining end rather than abandon the rest
                    int bestIndex = -1;
                    Curve best = null;
                    double bestDistance = double.MaxValue;
                    for (int i = 0; i < remaining.Count; i++)
                    {
                        foreach (bool reversed in new[] { false, true })
                        {
                            try
                            {
                                Curve candidate = reversed ? remaining[i].CreateReversed() : remaining[i];
                                double d = end.DistanceTo(candidate.GetEndPoint(0));
                                if (d < bestDistance)
                                {
                                    bestDistance = d;
                                    bestIndex = i;
                                    best = candidate;
                                }
                            }
                            catch (Exception)
                            {
                            }
                        }
                    }
                    if (best == null) break;
                    if (bestDistance > tol)
                    {
                        try
                        {
                            chain.Add(Line.CreateBound(end, best.GetEndPoint(0)));
                        }
                        catch (Exception)
                        {
                        }
                    }
                    chain.Add(best);
                    remaining.RemoveAt(bestIndex);
                }
                else
                {
                    chain.Add(matched);
                    remaining.RemoveAt(matchedIndex);
                }
            }

            if (closeLoop && chain.Count > 1)
            {
                XYZ start = chain[0].GetEndPoint(0), last = chain[chain.Count - 1].GetEndPoint(1);
                try
                {
                    if (start.DistanceTo(last) > tol) chain.Add(Line.CreateBound(last, start));
                }
                catch (Exception)
                {
                }
            }
            return MergeCollinear(chain, tol, closeLoop);
        }

        /// <summary>
        /// Draws each loop as one continuous run of space separation lines on one sketch plane per level (cached). With
        /// a level the plane is that level's and the curves are flattened to its elevation: a separation line only bounds
        /// a space on its own level. Returns the loops drawn; error is the first refusal.
        /// </summary>
        private static int DrawStitchedLoops(Document doc, List<List<Curve>> loops, double elevation, View view, Level level,
                                             Dictionary<string, SketchPlane> planeCache, out string error)
        {
            error = null;
            if (level != null)
            {
                double? resolved = LevelElevation(level);
                if (resolved != null) elevation = resolved.Value;
            }
            if (planeCache == null) planeCache = new Dictionary<string, SketchPlane>();
            string cacheKey = level != null
                ? "level:" + IdValue(level.Id)
                : "elev:" + ((long)Math.Round(elevation * 1000.0)).ToString(CultureInfo.InvariantCulture);
            SketchPlane plane;
            if (!planeCache.TryGetValue(cacheKey, out plane) || plane == null)
            {
                plane = null;
                if (level != null)
                {
                    try
                    {
                        plane = SketchPlane.Create(doc, level.Id);
                    }
                    catch (Exception)
                    {
                        plane = null;
                    }
                }
                if (plane == null)
                {
                    try
                    {
                        plane = SketchPlane.Create(doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, new XYZ(0, 0, elevation)));
                    }
                    catch (Exception ex)
                    {
                        error = "could not create sketch plane: " + ex.Message;
                        return 0;
                    }
                }
                planeCache[cacheKey] = plane;
            }

            double tol = ShortCurveTolerance(doc);
            int drawn = 0;
            foreach (List<Curve> curves in loops)
            {
                var flat = new List<Curve>();
                foreach (Curve c in curves)
                {
                    Curve f = FlattenCurve(c, elevation);
                    if (f != null) flat.Add(f);
                }
                List<Curve> stitched = StitchCurveLoop(flat, tol, true);
                if (stitched.Count == 0) continue;
                var array = new CurveArray();
                foreach (Curve c in stitched)
                {
                    try
                    {
                        array.Append(c);
                    }
                    catch (Exception)
                    {
                    }
                }
                if (array.Size == 0) continue;
                try
                {
                    doc.Create.NewSpaceBoundaryLines(plane, array, view);
                    drawn++;
                }
                catch (Exception ex)
                {
                    if (error == null) error = ex.Message;
                }
            }
            return drawn;
        }

        /// <summary>One closed run of separation lines round each boundary loop of a room in this model.</summary>
        public static int SeparationLinesForRoom(Document doc, Room room, View view, Dictionary<string, SketchPlane> planeCache, out string error)
        {
            error = null;
            IList<IList<BoundarySegment>> loops;
            try
            {
                loops = room.GetBoundarySegments(new SpatialElementBoundaryOptions());
            }
            catch (Exception ex)
            {
                error = "could not read room boundary: " + ex.Message;
                return 0;
            }
            if (loops == null || loops.Count == 0)
            {
                error = "room has no boundary segments";
                return 0;
            }
            Level level = RoomLevel(room);
            double elevation = LevelElevation(level) ?? 0.0;
            var curveLoops = new List<List<Curve>>();
            foreach (IList<BoundarySegment> loop in loops)
            {
                var curves = new List<Curve>();
                foreach (BoundarySegment seg in loop)
                {
                    try
                    {
                        curves.Add(seg.GetCurve());
                    }
                    catch (Exception)
                    {
                    }
                }
                if (curves.Count > 0) curveLoops.Add(curves);
            }
            return DrawStitchedLoops(doc, curveLoops, elevation, view, level, planeCache, out error);
        }

        /// <summary>The same for loops already in host coordinates (a linked room); pass the host level the space goes on.</summary>
        public static int SeparationLinesForLoops(Document doc, List<List<Curve>> loops, double elevation, View view, Level level,
                                                  Dictionary<string, SketchPlane> planeCache, out string error)
        {
            return DrawStitchedLoops(doc, loops, elevation, view, level, planeCache, out error);
        }

        /// <summary>A linked room's boundary loops transformed into host coordinates.</summary>
        public static List<List<Curve>> LinkedRoomCurveLoops(Room room, Transform transform)
        {
            var result = new List<List<Curve>>();
            IList<IList<BoundarySegment>> loops;
            try
            {
                loops = room.GetBoundarySegments(new SpatialElementBoundaryOptions());
            }
            catch (Exception)
            {
                return result;
            }
            if (loops == null) return result;
            foreach (IList<BoundarySegment> loop in loops)
            {
                var curves = new List<Curve>();
                foreach (BoundarySegment seg in loop)
                {
                    try
                    {
                        curves.Add(seg.GetCurve().CreateTransformed(transform));
                    }
                    catch (Exception)
                    {
                    }
                }
                if (curves.Count > 0) result.Add(curves);
            }
            return result;
        }

        // ------------------------------------------------------------------ plan containment

        /// <summary>The room's boundary loops as (x, y) polygons in its own document, arcs tessellated. Cached per room.</summary>
        public static List<List<double[]>> RoomLoopsXY(Room room, Dictionary<Room, List<List<double[]>>> cache)
        {
            List<List<double[]>> loops;
            if (cache != null && cache.TryGetValue(room, out loops)) return loops;
            loops = new List<List<double[]>>();
            try
            {
                foreach (IList<BoundarySegment> loop in room.GetBoundarySegments(new SpatialElementBoundaryOptions()))
                {
                    var points = new List<double[]>();
                    foreach (BoundarySegment seg in loop)
                    {
                        Curve curve;
                        try
                        {
                            curve = seg.GetCurve();
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        try
                        {
                            foreach (XYZ p in curve.Tessellate()) points.Add(new[] { p.X, p.Y });
                        }
                        catch (Exception)
                        {
                            try
                            {
                                XYZ p0 = curve.GetEndPoint(0), p1 = curve.GetEndPoint(1);
                                points.Add(new[] { p0.X, p0.Y });
                                points.Add(new[] { p1.X, p1.Y });
                            }
                            catch (Exception)
                            {
                            }
                        }
                    }
                    if (points.Count >= 3) loops.Add(points);
                }
            }
            catch (Exception)
            {
                loops = new List<List<double[]>>();
            }
            if (cache != null) cache[room] = loops;
            return loops;
        }

        /// <summary>Even-odd point in polygon across every loop at once, so a room with a hole (a core) comes out right.</summary>
        public static bool PointInLoopsXY(double x, double y, List<List<double[]>> loops)
        {
            bool inside = false;
            foreach (List<double[]> points in loops)
            {
                int count = points.Count;
                int j = count - 1;
                for (int i = 0; i < count; i++)
                {
                    double xi = points[i][0], yi = points[i][1], xj = points[j][0], yj = points[j][1];
                    if ((yi > y) != (yj > y))
                    {
                        double dy = yj - yi;
                        if (dy != 0)
                        {
                            double cross = (xj - xi) * (y - yi) / dy + xi;
                            if (x < cross) inside = !inside;
                        }
                    }
                    j = i;
                }
            }
            return inside;
        }

        /// <summary>
        /// (x, y), in the room's own document, inside its plan boundary. Two dimensional on purpose: IsPointInRoom tests
        /// the 3D volume, which base and limit offsets can put a sensible point outside of.
        /// </summary>
        public static bool RoomContainsXY(Room room, double x, double y, Dictionary<Room, List<List<double[]>>> cache)
        {
            List<List<double[]>> loops = RoomLoopsXY(room, cache);
            return loops.Count > 0 && PointInLoopsXY(x, y, loops);
        }

        private static bool XYInBox(BoundingBoxXYZ box, double x, double y)
        {
            return box.Min.X <= x && x <= box.Max.X && box.Min.Y <= y && y <= box.Max.Y;
        }

        private static BoundingBoxXYZ Box(Element e)
        {
            try
            {
                return e.get_BoundingBox(null);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Dictionary<int, List<XYZ>> SpacePointsByLevel(List<SpatialElement> spaces)
        {
            var buckets = new Dictionary<int, List<XYZ>>();
            foreach (SpatialElement space in spaces)
            {
                XYZ point = LocationPoint(space);
                if (point == null) continue;
                double elevation = LevelElevation(RoomLevel(space)) ?? point.Z;
                int key = (int)Math.Round(elevation / LevelBucket, MidpointRounding.ToEven);
                List<XYZ> list;
                if (!buckets.TryGetValue(key, out list)) buckets[key] = list = new List<XYZ>();
                list.Add(point);
            }
            return buckets;
        }

        private static List<XYZ> Candidates(Dictionary<int, List<XYZ>> buckets, double elevation)
        {
            int key = (int)Math.Round(elevation / LevelBucket, MidpointRounding.ToEven);
            var list = new List<XYZ>();
            for (int off = -1; off <= 1; off++)
            {
                List<XYZ> got;
                if (buckets.TryGetValue(key + off, out got)) list.AddRange(got);
            }
            return list;
        }

        /// <summary>Splits rooms into those with no space inside them yet and those that have one (2D, by space points).</summary>
        public static void RoomsWithoutSpaces(Document doc, List<Room> rooms, List<SpatialElement> spaces, out List<Room> unplaced, out List<Room> placed)
        {
            if (spaces == null) spaces = AllSpaces(doc);
            Dictionary<int, List<XYZ>> buckets = SpacePointsByLevel(spaces);
            var cache = new Dictionary<Room, List<List<double[]>>>();
            unplaced = new List<Room>();
            placed = new List<Room>();
            foreach (Room room in rooms)
            {
                double elevation = LevelElevation(RoomLevel(room)) ?? 0.0;
                List<XYZ> candidates = Candidates(buckets, elevation);
                if (candidates.Count == 0)
                {
                    unplaced.Add(room);
                    continue;
                }
                BoundingBoxXYZ box = Box(room);
                bool has = false;
                foreach (XYZ p in candidates)
                {
                    if (box != null && !XYInBox(box, p.X, p.Y)) continue;
                    try
                    {
                        if (RoomContainsXY(room, p.X, p.Y, cache))
                        {
                            has = true;
                            break;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
                if (has) placed.Add(room);
                else unplaced.Add(room);
            }
        }

        /// <summary>Every room in every loaded link with its host point; "current_view" narrows to the view's level.</summary>
        public static List<LinkedRecord> LinkedRoomRecords(Document doc, string scope, View activeView)
        {
            var records = new List<LinkedRecord>();
            foreach (var pair in LoadedLinks(doc))
            {
                Transform transform;
                try
                {
                    transform = pair.Key.GetTotalTransform();
                }
                catch (Exception)
                {
                    continue;
                }
                string title = DocTitle(pair.Value);
                foreach (Room room in LinkRooms(pair.Value))
                {
                    XYZ point = LocationPoint(room);
                    if (point == null) continue;
                    XYZ host;
                    try
                    {
                        host = transform.OfPoint(point);
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    Level level = RoomLevel(room);
                    records.Add(new LinkedRecord
                    {
                        Link = pair.Key,
                        LinkTitle = title,
                        Room = room,
                        Transform = transform,
                        HostPoint = host,
                        Level = level == null ? "" : level.Name,
                    });
                }
            }
            if (scope == "current_view")
            {
                double? elevation = ViewLevelElevation(activeView);
                if (elevation != null) records = records.Where(r => Math.Abs(r.HostPoint.Z - elevation.Value) <= LevelBucket).ToList();
            }
            return records;
        }

        /// <summary>The linked-room form of RoomsWithoutSpaces: each space point goes back through the link's inverse.</summary>
        public static void LinkedRecordsWithoutSpaces(Document doc, List<LinkedRecord> records, List<SpatialElement> spaces,
                                                      out List<LinkedRecord> unplaced, out List<LinkedRecord> placed)
        {
            if (spaces == null) spaces = AllSpaces(doc);
            Dictionary<int, List<XYZ>> buckets = SpacePointsByLevel(spaces);
            var cache = new Dictionary<Room, List<List<double[]>>>();
            unplaced = new List<LinkedRecord>();
            placed = new List<LinkedRecord>();
            foreach (LinkedRecord record in records)
            {
                List<XYZ> candidates = Candidates(buckets, record.HostPoint.Z);
                if (candidates.Count == 0)
                {
                    unplaced.Add(record);
                    continue;
                }
                Transform inverse;
                try
                {
                    inverse = record.Transform.Inverse;
                }
                catch (Exception)
                {
                    unplaced.Add(record);
                    continue;
                }
                bool has = false;
                foreach (XYZ p in candidates)
                {
                    try
                    {
                        XYZ local = inverse.OfPoint(p);
                        if (RoomContainsXY(record.Room, local.X, local.Y, cache))
                        {
                            has = true;
                            break;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
                if (has) placed.Add(record);
                else unplaced.Add(record);
            }
        }

        /// <summary>(level, number, name) of a made space, for the results list.</summary>
        public static string[] DescribeSpace(SpatialElement space, Room room)
        {
            string level = "";
            Level rl = RoomLevel(room);
            if (rl != null) level = rl.Name;
            if (string.IsNullOrEmpty(level))
            {
                Level sl = RoomLevel(space);
                if (sl != null) level = sl.Name;
            }
            return new[] { level, RoomNumber(space), ElementName(space) };
        }

        /// <summary>Every room available: this model's first, then every loaded link's, sorted by source, level, number, name.</summary>
        public static List<RoomEntry> ListAllRooms(Document doc)
        {
            var result = new List<RoomEntry>();
            foreach (Room room in GetRooms(doc, "all_project", null)) result.Add(Entry(null, "This model", room));
            foreach (var pair in LoadedLinks(doc))
            {
                string title = DocTitle(pair.Value);
                foreach (Room room in LinkRooms(pair.Value)) result.Add(Entry(pair.Key, title, room));
            }
            result.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(Lower(a.LinkTitle), Lower(b.LinkTitle));
                if (c != 0) return c;
                c = a.Elevation.CompareTo(b.Elevation);
                if (c != 0) return c;
                c = NaturalCompare(a.Number, b.Number);
                if (c != 0) return c;
                return string.CompareOrdinal(Lower(a.Name), Lower(b.Name));
            });
            return result;
        }

        private static RoomEntry Entry(RevitLinkInstance link, string title, Room room)
        {
            Level level = RoomLevel(room);
            return new RoomEntry
            {
                Link = link,
                LinkTitle = title,
                Room = room,
                RoomId = room.Id,
                Level = level == null ? "" : level.Name,
                Elevation = LevelElevation(level) ?? 0.0,
                Number = RoomNumber(room),
                Name = ElementName(room),
            };
        }

        // ------------------------------------------------------------------ sources and elevation bands

        public static List<RoomSource> RoomSources(Document doc)
        {
            var sources = new List<RoomSource> { new RoomSource { Key = "host", Label = "This model", Link = null, LinkDoc = doc } };
            foreach (var pair in LoadedLinks(doc))
            {
                sources.Add(new RoomSource
                {
                    Key = IdValue(pair.Key.Id).ToString(CultureInfo.InvariantCulture),
                    Label = DocTitle(pair.Value),
                    Link = pair.Key,
                    LinkDoc = pair.Value,
                });
            }
            return sources;
        }

        /// <summary>key is "all", "host" or a link instance id.</summary>
        public static List<RoomSource> FilterSources(List<RoomSource> sources, string key)
        {
            if (key == "all") return new List<RoomSource>(sources);
            return sources.Where(s => s.Key == key).ToList();
        }

        public static double? ViewLevelElevation(View view)
        {
            try
            {
                Level level = view == null ? null : view.GenLevel;
                if (level != null) return LevelElevation(level);
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>
        /// The elevations a plan view shows, from its view range, padded by BandPadding: a coordination plan is often set
        /// to a level far above the rooms it displays, so the view's own level is not good enough.
        /// </summary>
        public static Band ViewElevationBand(View view)
        {
            var plan = view as ViewPlan;
            if (plan == null) return new Band(null, null);
            PlanViewRange range;
            Document vdoc;
            try
            {
                range = plan.GetViewRange();
                vdoc = plan.Document;
            }
            catch (Exception)
            {
                return new Band(null, null);
            }
            Func<PlanViewPlane, double?> planeElevation = which =>
            {
                try
                {
                    ElementId levelId = range.GetLevelId(which);
                    var level = vdoc.GetElement(levelId) as Level;
                    if (level == null) return null;
                    double? b = LevelElevation(level);
                    return b == null ? (double?)null : b.Value + range.GetOffset(which);
                }
                catch (Exception)
                {
                    return null;
                }
            };
            double? top = planeElevation(PlanViewPlane.TopClipPlane);
            double? bottom = planeElevation(PlanViewPlane.BottomClipPlane);
            double? depth = planeElevation(PlanViewPlane.ViewDepthPlane);
            var lows = new List<double>();
            if (bottom != null) lows.Add(bottom.Value);
            if (depth != null) lows.Add(depth.Value);
            double? low = lows.Count > 0 ? lows.Min() : (double?)null;
            if (low != null) low = low - BandPadding;
            if (top != null) top = top + BandPadding;
            return new Band(low, top);
        }

        /// <summary>The view range if readable, else the view's level plus or minus LevelBand, else every level.</summary>
        public static Band BandForView(View view)
        {
            Band band = ViewElevationBand(view);
            if (!band.Unbounded) return band;
            double? elevation = ViewLevelElevation(view);
            if (elevation == null) return new Band(null, null);
            return new Band(elevation - LevelBand, elevation + LevelBand);
        }

        public static Band BandForElevation(double? elevation)
        {
            if (elevation == null) return new Band(null, null);
            return new Band(elevation - LevelBand, elevation + LevelBand);
        }

        public static string DescribeBand(Band band)
        {
            if (band == null || band.Unbounded) return "every level";
            Func<double?, string> mm = v => v == null ? "unbounded" : ((int)(v.Value * MmPerFoot)).ToString(CultureInfo.InvariantCulture) + "mm";
            return mm(band.Low) + " to " + mm(band.High);
        }

        private static XYZ RoomHostPoint(Room room, RevitLinkInstance link)
        {
            XYZ point = LocationPoint(room);
            if (point == null || link == null) return point;
            try
            {
                return link.GetTotalTransform().OfPoint(point);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static double? RoomElevation(Room room, RevitLinkInstance link)
        {
            XYZ point = RoomHostPoint(room, link);
            if (point != null) return point.Z;
            double? elevation = LevelElevation(RoomLevel(room));
            if (elevation == null || link == null) return elevation;
            try
            {
                return link.GetTotalTransform().OfPoint(new XYZ(0, 0, elevation.Value)).Z;
            }
            catch (Exception)
            {
                return elevation;
            }
        }

        private static bool InBand(Room room, RevitLinkInstance link, Band band)
        {
            if (band == null || band.Unbounded) return true;
            double? elevation = RoomElevation(room, link);
            if (elevation == null) return true;
            if (band.Low != null && elevation.Value < band.Low.Value) return false;
            if (band.High != null && elevation.Value > band.High.Value) return false;
            return true;
        }

        /// <summary>Every level across the sources as (name, host elevation), sorted by elevation, one per elevation.</summary>
        public static List<KeyValuePair<string, double>> SourceLevels(List<RoomSource> sources)
        {
            var seen = new Dictionary<long, KeyValuePair<string, double>>();
            foreach (RoomSource source in sources)
            {
                IEnumerable<Level> levels;
                try
                {
                    levels = new FilteredElementCollector(source.LinkDoc).OfClass(typeof(Level)).Cast<Level>().ToList();
                }
                catch (Exception)
                {
                    continue;
                }
                foreach (Level level in levels)
                {
                    double? e = LevelElevation(level);
                    if (e == null) continue;
                    double elevation = e.Value;
                    if (source.Link != null)
                    {
                        try
                        {
                            elevation = source.Link.GetTotalTransform().OfPoint(new XYZ(0, 0, elevation)).Z;
                        }
                        catch (Exception)
                        {
                        }
                    }
                    string name = ElementName(level);
                    if (string.IsNullOrEmpty(name)) name = "Level";
                    long key = (long)Math.Round(elevation * 1000.0);
                    if (!seen.ContainsKey(key)) seen[key] = new KeyValuePair<string, double>(name, elevation);
                }
            }
            return seen.Values.OrderBy(p => p.Value).ToList();
        }

        private static List<Room> CachedRooms(RoomSource source, Dictionary<string, List<Room>> roomCache)
        {
            List<Room> rooms;
            if (!roomCache.TryGetValue(source.Key, out rooms))
            {
                rooms = source.Link == null ? GetRooms(source.LinkDoc, "all_project", null) : LinkRooms(source.LinkDoc);
                roomCache[source.Key] = rooms;
            }
            return rooms;
        }

        /// <summary>
        /// Rooms selected by a plan rectangle: every room whose location point is inside it, plus the room containing its
        /// centre (a small box dragged inside one large room). Only rooms inside the band count.
        /// </summary>
        public static List<KeyValuePair<RevitLinkInstance, Room>> RoomsInBox(List<RoomSource> sources, XYZ min, XYZ max,
            Dictionary<string, List<Room>> roomCache, Dictionary<Room, List<List<double[]>>> loopCache, Band band)
        {
            double lowX = Math.Min(min.X, max.X), highX = Math.Max(min.X, max.X);
            double lowY = Math.Min(min.Y, max.Y), highY = Math.Max(min.Y, max.Y);
            var found = new List<KeyValuePair<RevitLinkInstance, Room>>();
            var seen = new HashSet<string>();
            foreach (RoomSource source in sources)
            {
                foreach (Room room in CachedRooms(source, roomCache))
                {
                    if (!InBand(room, source.Link, band)) continue;
                    XYZ p = RoomHostPoint(room, source.Link);
                    if (p == null) continue;
                    if (lowX <= p.X && p.X <= highX && lowY <= p.Y && p.Y <= highY)
                    {
                        string marker = source.Key + "|" + IdValue(room.Id);
                        if (seen.Add(marker)) found.Add(new KeyValuePair<RevitLinkInstance, Room>(source.Link, room));
                    }
                }
            }
            var centre = new XYZ((lowX + highX) / 2.0, (lowY + highY) / 2.0, 0.0);
            RevitLinkInstance link;
            Room hit = FindRoomInSources(sources, centre, roomCache, loopCache, band, out link);
            if (hit != null)
            {
                string key = link == null ? "host" : IdValue(link.Id).ToString(CultureInfo.InvariantCulture);
                if (seen.Add(key + "|" + IdValue(hit.Id))) found.Add(new KeyValuePair<RevitLinkInstance, Room>(link, hit));
            }
            return found;
        }

        public static bool IsClickNotBox(XYZ min, XYZ max)
        {
            return Math.Abs(max.X - min.X) < BoxClickTolerance && Math.Abs(max.Y - min.Y) < BoxClickTolerance;
        }

        /// <summary>
        /// Point in room across the sources, for a click. Where several rooms contain the point (they stack), the highest
        /// inside the band wins: the storey a plan view is showing.
        /// </summary>
        public static Room FindRoomInSources(List<RoomSource> sources, XYZ hostPoint, Dictionary<string, List<Room>> roomCache,
                                             Dictionary<Room, List<List<double[]>>> loopCache, Band band, out RevitLinkInstance bestLink)
        {
            bestLink = null;
            Room best = null;
            double? bestElevation = null;
            foreach (RoomSource source in sources)
            {
                List<Room> rooms = CachedRooms(source, roomCache);
                RevitLinkInstance link = source.Link;
                XYZ local = hostPoint;
                if (link != null)
                {
                    try
                    {
                        local = link.GetTotalTransform().Inverse.OfPoint(hostPoint);
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                }
                foreach (Room room in rooms)
                {
                    if (!InBand(room, link, band)) continue;
                    BoundingBoxXYZ box = Box(room);
                    if (box != null && !XYInBox(box, local.X, local.Y)) continue;
                    try
                    {
                        if (!RoomContainsXY(room, local.X, local.Y, loopCache)) continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    double? elevation = RoomElevation(room, link);
                    if (elevation == null)
                    {
                        bestLink = link;
                        return room;
                    }
                    if (bestElevation == null || elevation.Value > bestElevation.Value)
                    {
                        bestElevation = elevation;
                        best = room;
                        bestLink = link;
                    }
                }
            }
            return best;
        }

        /// <summary>How many rooms the sources hold; fills the cache as it goes.</summary>
        public static int CountRooms(List<RoomSource> sources, Dictionary<string, List<Room>> roomCache)
        {
            int total = 0;
            foreach (RoomSource source in sources) total += CachedRooms(source, roomCache).Count;
            return total;
        }

        // ------------------------------------------------------------------ diagnosis and warnings

        private static string Safe(Func<object> call, string fallback = "")
        {
            try
            {
                object v = call();
                return v == null ? fallback : Convert.ToString(v, CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                return "<error: " + ex.Message + ">";
            }
        }

        /// <summary>A plain-language account of what the tool can and cannot see (Diagnose).</summary>
        public static List<string> DiagnoseRooms(Document doc, View activeView, string sourceKey)
        {
            var lines = new List<string>();
            lines.Add(ScSettings.BuildInfo());
            lines.Add("");
            lines.Add("ACTIVE VIEW");
            lines.Add("  Name: " + Safe(() => activeView.Name));
            lines.Add("  Type: " + Safe(() => activeView.ViewType.ToString()));
            lines.Add("  Template applied: " + Safe(() => IdValue(activeView.ViewTemplateId) > 0 ? "True" : "False"));
            lines.Add("  Detail level: " + Safe(() => activeView.DetailLevel.ToString()));
            try
            {
                Level level = activeView.GenLevel;
                lines.Add("  Associated level: " + (level != null ? level.Name : "none (not a plan view)"));
            }
            catch (Exception)
            {
                lines.Add("  Associated level: none (not a plan view)");
            }
            lines.Add("");

            lines.Add("ROOMS IN THIS MODEL");
            List<Room> hostRooms = GetRooms(doc, "all_project", null);
            lines.Add("  Placed rooms found: " + hostRooms.Count);
            lines.Add("");

            lines.Add("REVIT LINKS");
            int allLinks = 0;
            try
            {
                allLinks = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).GetElementCount();
            }
            catch (Exception ex)
            {
                lines.Add("  Could not list links: " + ex.Message);
            }
            lines.Add("  Link instances in the model: " + allLinks);
            var loaded = LoadedLinks(doc);
            lines.Add("  Of those, with a loaded document: " + loaded.Count);
            if (allLinks > 0 && loaded.Count == 0)
            {
                lines.Add("  >> Every link is unloaded. Rooms cannot be read from an");
                lines.Add("     unloaded link - reload it in Manage > Manage Links.");
            }
            lines.Add("");

            int totalLinkRooms = 0;
            foreach (var pair in loaded)
            {
                RevitLinkInstance link = pair.Key;
                Document linkDoc = pair.Value;
                lines.Add("  LINK: " + Safe(() => linkDoc.Title, "link"));
                lines.Add("    Link instance id: " + IdValue(link.Id));
                int raw = 0;
                try
                {
                    raw = new FilteredElementCollector(linkDoc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().GetElementCount();
                }
                catch (Exception ex)
                {
                    lines.Add("    Could not collect rooms: " + ex.Message);
                }
                List<Room> placed = LinkRooms(linkDoc);
                totalLinkRooms += placed.Count;
                lines.Add("    Room elements of any kind: " + raw);
                lines.Add("    Placed rooms (area greater than zero): " + placed.Count);
                if (raw > 0 && placed.Count == 0)
                {
                    lines.Add("    >> Rooms exist but none are placed or enclosed.");
                    lines.Add("       An unplaced or unenclosed room has no area and");
                    lines.Add("       cannot have a space made from it.");
                }
                foreach (Room room in placed.Take(3))
                {
                    string name = ElementName(room);
                    if (string.IsNullOrEmpty(name)) name = "(unnamed)";
                    string where;
                    try
                    {
                        XYZ p = link.GetTotalTransform().OfPoint(LocationPoint(room));
                        where = "host X " + (int)(p.X * MmPerFoot) + "mm, Y " + (int)(p.Y * MmPerFoot) + "mm, Z " + (int)(p.Z * MmPerFoot) + "mm";
                    }
                    catch (Exception ex)
                    {
                        where = "no location (" + ex.Message + ")";
                    }
                    lines.Add("      e.g. " + name + " at " + where);
                }
                lines.Add("");
            }

            lines.Add("SELECTED SOURCE");
            List<RoomSource> sources = FilterSources(RoomSources(doc), sourceKey);
            if (sources.Count == 0) lines.Add("  The chosen source no longer exists - reopen the tool.");
            foreach (RoomSource s in sources) lines.Add("  " + s.Label);
            lines.Add("");

            lines.Add("SUMMARY");
            lines.Add("  Rooms available to this model: " + hostRooms.Count);
            lines.Add("  Rooms available across loaded links: " + totalLinkRooms);
            if (hostRooms.Count + totalLinkRooms == 0)
            {
                lines.Add("  >> Nothing can be selected because no placed rooms were");
                lines.Add("     found anywhere. This is a model question, not a view");
                lines.Add("     question - visibility settings cannot affect it.");
            }
            else
            {
                lines.Add("  Rooms were found, so From List will work even if");
                lines.Add("  selecting in the view does not.");
            }
            lines.Add("");
            lines.Add("Log file: " + ScSettings.PickLogPath());
            return lines;
        }

        /// <summary>A warning when Spaces or Space Separation lines are hidden in the view, else "".</summary>
        public static string SpaceVisibilityWarning(Document doc, View view)
        {
            var hidden = new List<string>();
            var cats = new[]
            {
                new KeyValuePair<string, BuiltInCategory>("Spaces", BuiltInCategory.OST_MEPSpaces),
                new KeyValuePair<string, BuiltInCategory>("Space separation lines", BuiltInCategory.OST_MEPSpaceSeparationLines),
            };
            foreach (var entry in cats)
            {
                try
                {
                    Category category = Category.GetCategory(doc, entry.Value);
                    if (category != null && view.GetCategoryHidden(category.Id)) hidden.Add(entry.Key);
                }
                catch (Exception)
                {
                }
            }
            if (hidden.Count == 0) return "";
            return string.Join(" / ", hidden) + " are HIDDEN in this view - anything created will not be visible here until the category is " +
                   "turned on in Visibility/Graphics.";
        }

        /// <summary>Attaches the warning swallower to a started transaction ("not in a properly enclosed region" is a warning).</summary>
        public static void SuppressWarnings(Transaction t)
        {
            try
            {
                FailureHandlingOptions options = t.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(new WarningSwallower());
                options.SetClearAfterRollback(true);
                t.SetFailureHandlingOptions(options);
            }
            catch (Exception)
            {
            }
        }

        public static bool SpaceIsEnclosed(SpatialElement space)
        {
            return SafeArea(space) > 0;
        }

        /// <summary>Space separation lines whose midpoint is inside the loops at roughly the elevation.</summary>
        public static List<ElementId> SeparationLinesInLoops(Document doc, List<List<double[]>> loops, double? elevation, double tolerance = 2.0)
        {
            var found = new List<ElementId>();
            if (loops == null || loops.Count == 0) return found;
            IEnumerable<Element> lines;
            try
            {
                lines = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_MEPSpaceSeparationLines).WhereElementIsNotElementType().ToElements();
            }
            catch (Exception)
            {
                return found;
            }
            foreach (Element el in lines)
            {
                XYZ mid;
                try
                {
                    var ce = el as CurveElement;
                    Curve curve = ce == null ? null : ce.GeometryCurve;
                    if (curve == null) continue;
                    mid = curve.Evaluate(0.5, true);
                }
                catch (Exception)
                {
                    continue;
                }
                if (elevation != null && Math.Abs(mid.Z - elevation.Value) > tolerance) continue;
                if (PointInLoopsXY(mid.X, mid.Y, loops)) found.Add(el.Id);
            }
            return found;
        }

        // ------------------------------------------------------------------ creating spaces

        private static Phase LastPhase(Document doc)
        {
            try
            {
                Phase last = null;
                foreach (Phase p in doc.Phases) last = p;
                return last;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// A space at the point: the Level overload first, then the Level + Phase overload with the document's last phase
        /// (pyRevit tried a Phase + point overload Revit does not have, so its fallback always failed). error says why not.
        /// </summary>
        public static SpatialElement CreateSpaceAt(Document doc, Level level, XYZ point, out string error)
        {
            error = null;
            if (point == null)
            {
                error = "no location point";
                return null;
            }
            var uv = new UV(point.X, point.Y);
            var errors = new List<string>();
            if (level != null)
            {
                try
                {
                    SpatialElement space = doc.Create.NewSpace(level, uv);
                    if (space != null) return space;
                }
                catch (Exception ex)
                {
                    errors.Add("level: " + ex.Message);
                }
                Phase phase = LastPhase(doc);
                if (phase != null)
                {
                    try
                    {
                        SpatialElement space = doc.Create.NewSpace(level, phase, uv);
                        if (space != null) return space;
                    }
                    catch (Exception ex)
                    {
                        errors.Add("phase: " + ex.Message);
                    }
                }
                else errors.Add("no document phase available");
            }
            else errors.Add("no level");
            error = errors.Count > 0 ? string.Join("; ", errors) : "NewSpace returned nothing";
            return null;
        }

        public static SpatialElement CreateSpaceForRoom(Document doc, Room room, out string error)
        {
            return CreateSpaceAt(doc, RoomLevel(room), LocationPoint(room), out error);
        }

        // ------------------------------------------------------------------ push to the underside of the floor above

        private static Level LevelAbove(Document doc, Level level)
        {
            double here = LevelElevation(level) ?? 0.0;
            List<Level> levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
            levels.Sort((a, b) => (LevelElevation(a) ?? 0.0).CompareTo(LevelElevation(b) ?? 0.0));
            foreach (Level l in levels)
                if ((LevelElevation(l) ?? 0.0) > here + 0.01 && IdValue(l.Id) != IdValue(level.Id)) return l;
            return null;
        }

        /// <summary>The lowest underside (bounding box) of a floor visible from the upper level whose plan box holds the point.</summary>
        private static double? FloorUndersideNear(Document doc, Level upper, XYZ point)
        {
            if (upper == null) return null;
            IEnumerable<Element> floors;
            try
            {
                floors = new FilteredElementCollector(doc, upper.Id).OfClass(typeof(Floor)).ToElements();
            }
            catch (Exception)
            {
                // a Level is not a view: this is the route the pyRevit tool always ended up on
                floors = new FilteredElementCollector(doc).OfClass(typeof(Floor)).ToElements();
            }
            double? best = null;
            foreach (Element floor in floors)
            {
                BoundingBoxXYZ box = Box(floor);
                if (box == null || !XYInBox(box, point.X, point.Y)) continue;
                double underside = box.Min.Z;
                if (best == null || underside < best.Value) best = underside;
            }
            return best;
        }

        /// <summary>Sets Upper Limit to the level above and Limit Offset down to the floor underside there. Returns ok; message says why not.</summary>
        public static bool PushSpaceToCeilingAt(Document doc, Element space, Level level, XYZ point, out string message)
        {
            message = "";
            if (level == null)
            {
                message = "no level";
                return false;
            }
            if (point == null)
            {
                message = "no location point";
                return false;
            }
            Level upper = LevelAbove(doc, level);
            if (upper == null)
            {
                message = "no level above";
                return false;
            }
            double? underside = FloorUndersideNear(doc, upper, point);
            if (underside == null)
            {
                message = "no floor found above";
                return false;
            }
            Parameter upperParam = space.get_Parameter(BuiltInParameter.ROOM_UPPER_LEVEL) ?? space.LookupParameter("Upper Limit");
            Parameter offsetParam = space.get_Parameter(BuiltInParameter.ROOM_UPPER_OFFSET) ?? space.LookupParameter("Limit Offset");
            if (upperParam == null || offsetParam == null)
            {
                message = "upper limit parameters not found";
                return false;
            }
            try
            {
                upperParam.Set(upper.Id);
                offsetParam.Set(underside.Value - (LevelElevation(upper) ?? 0.0));
                message = "set to underside of floor on " + upper.Name;
                return true;
            }
            catch (Exception ex)
            {
                message = "failed: " + ex.Message;
                return false;
            }
        }

        public static bool PushSpaceToCeiling(Document doc, Element space, Room room, out string message)
        {
            return PushSpaceToCeilingAt(doc, space, RoomLevel(room), LocationPoint(room), out message);
        }

        /// <summary>The host level nearest a Z.</summary>
        public static Level HostLevelForZ(List<Level> levels, double z)
        {
            Level best = null;
            double bestDiff = double.MaxValue;
            foreach (Level l in levels)
            {
                double? e = LevelElevation(l);
                if (e == null) continue;
                double diff = Math.Abs(e.Value - z);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    best = l;
                }
            }
            return best;
        }

        public static List<Level> HostLevels(Document doc)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
        }
    }

    /// <summary>
    /// Deletes warnings raised during a run: "Space is not in a properly enclosed region" is a warning and would otherwise
    /// stop a batch with a dialog per space. The run reports unenclosed spaces itself.
    /// </summary>
    public sealed class WarningSwallower : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            try
            {
                accessor.DeleteAllWarnings();
            }
            catch (Exception)
            {
            }
            return FailureProcessingResult.Continue;
        }
    }
}
