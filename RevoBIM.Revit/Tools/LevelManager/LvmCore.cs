using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RevoBIM.Tools.LevelManager
{
    /// <summary>A level as the tool sees it: id, name, project elevation and the elevation Revit shows (feet).</summary>
    public sealed class LvmLevel
    {
        public long Id;
        public string Name = "";
        public double Proj;
        public double Disp;
    }

    /// <summary>One element on a level (port of the element dict in lvm_revit.element_info).</summary>
    public sealed class LvmElement
    {
        public long Id;
        public long Level;
        public string Category = "";
        public string Family = "";
        public string Type = "";
        public string Name = "";
        public string Workset = "";
        public double? Z;
        public double? ZDisp;
        /// <summary>The level parameter written to change the level (a BuiltInParameter name or "name:Xxx"); null when it cannot change.</summary>
        public string Route;
        public bool Assignable = true;
        public string Note = "";
        public Dictionary<string, string> Params = new Dictionary<string, string>();
    }

    /// <summary>One row of the table on screen.</summary>
    public sealed class LvmRow
    {
        public string Key;
        public string Kind;
        public int Depth;
        public long Level;
        public long Eid;
        public string Arrow;
        public string Tick;
        public string State;
        public readonly Dictionary<string, string> Cells = new Dictionary<string, string>();

        public string Get(string key)
        {
            switch (key)
            {
                case "key": return Key;
                case "kind": return Kind;
                case "arrow": return Arrow;
                case "tick": return Tick;
                case "state": return State;
                case "indent": return (Depth * 16).ToString(CultureInfo.InvariantCulture);
            }
            string v;
            return Cells.TryGetValue(key, out v) ? v ?? "" : "";
        }
    }

    /// <summary>
    /// Level Manager - version, settings, palettes and every rule (port of lvm_core.py, v1.3.0). No Revit and no WPF here,
    /// so every decision the tool takes sits in one place.
    /// </summary>
    public static class LvmCore
    {
        /// <summary>The tool's own version (pyRevit 1.3.0, ported as 1.3.1).</summary>
        public const string Version = "1.3.2";

        public const string ToolName = "Level Manager";
        public const string SettingsName = "level_manager.txt";
        public const string DebugName = "level_manager_debug.txt";
        public const string ErrorName = "level_manager_error.txt";
        public const int SettingsVersion = 1;

        public const double MmPerFt = 304.8;
        public const double MoveTolFt = 0.5 / MmPerFt;     // half a millimetre counts as moved
        public const int Chunk = 40;                       // elements per transaction
        public const int BigRun = 2000;                    // ask before a run this large
        public const string Blank = "(blank)";
        public const string Dot = "  ·  ";

        public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // =========================================================================
        // Settings
        // =========================================================================

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", SettingsVersion.ToString(CultureInfo.InvariantCulture) },
            { "theme", "auto" },      // auto / dark / light
            { "debug", "0" },         // off by default
            { "params", "" },         // extra parameter columns, | separated
            { "tab", "manage" },      // manage / autoset - the tab it opens on
            { "left", "" },
            { "top", "" },
            { "width", "1240" },
            { "height", "760" },
        };

        public static string SettingsDir()
        {
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(baseDir)) baseDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(baseDir, "RevoBIM");
        }

        public static string SettingsPath(string name = SettingsName)
        {
            return Path.Combine(SettingsDir(), name);
        }

        /// <summary>key=value lines, split on the first = only. Unknown keys dropped, damaged lines ignored, every missing key defaults.</summary>
        public static Dictionary<string, string> ParseSettings(string text)
        {
            var output = new Dictionary<string, string>(Defaults);
            var found = new Dictionary<string, string>();
            foreach (string raw in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.IndexOf('=') < 0) continue;
                int eq = line.IndexOf('=');
                string key = line.Substring(0, eq).Trim();
                if (Defaults.ContainsKey(key)) found[key] = line.Substring(eq + 1).Trim();
            }
            foreach (var kv in found) output[kv.Key] = kv.Value;
            output["settings_version"] = SettingsVersion.ToString(Inv);
            if (output["theme"] != "auto" && output["theme"] != "dark" && output["theme"] != "light") output["theme"] = "auto";
            if (output["debug"] != "0" && output["debug"] != "1") output["debug"] = "0";
            return output;
        }

        public static string DumpSettings(Dictionary<string, string> settings)
        {
            var lines = new List<string> { "# RevoBIM Level Manager settings" };
            foreach (string key in Defaults.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                string value;
                if (!settings.TryGetValue(key, out value) || value == null) value = Defaults[key];
                value = value.Replace("\r", " ").Replace("\n", " ");
                lines.Add(key + "=" + value);
            }
            return string.Join("\n", lines) + "\n";
        }

        public static Dictionary<string, string> LoadSettings()
        {
            try
            {
                return ParseSettings(File.ReadAllText(SettingsPath(), Encoding.UTF8));
            }
            catch (Exception)
            {
                return new Dictionary<string, string>(Defaults);
            }
        }

        public static bool SaveSettings(Dictionary<string, string> settings)
        {
            try
            {
                Directory.CreateDirectory(SettingsDir());
                File.WriteAllText(SettingsPath(), DumpSettings(settings), new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static List<string> SplitParams(string text)
        {
            var output = new List<string>();
            foreach (string part in (text ?? "").Split('|'))
            {
                string p = part.Trim();
                if (p.Length > 0 && !output.Contains(p)) output.Add(p);
            }
            return output;
        }

        public static string JoinParams(IEnumerable<string> names)
        {
            return string.Join("|", names.Where(n => !string.IsNullOrWhiteSpace(n)));
        }

        public static string Setting(Dictionary<string, string> settings, string key)
        {
            string v;
            if (settings != null && settings.TryGetValue(key, out v) && v != null) return v;
            return Defaults.TryGetValue(key, out v) ? v : "";
        }

        // =========================================================================
        // Theme
        // =========================================================================

        /// <summary>Dark = Revit's own dark theme, sampled from its dark Project Browser (as the other RevoBIM tools).</summary>
        public static readonly Dictionary<string, string> PaletteDark = new Dictionary<string, string>
        {
            { "Bg", "#3C4454" }, { "Card", "#343C4A" }, { "Field", "#2D3441" }, { "Bar", "#222933" }, { "Strip", "#1B1F24" },
            { "Edge", "#4E5665" }, { "Frame", "#515C6B" }, { "Text", "#EEF0F4" }, { "Muted", "#A4AAB1" }, { "Dim", "#7B8290" },
            { "Blue", "#5AAEEB" }, { "Orange", "#E8912D" }, { "Green", "#3FA75A" }, { "GreenHover", "#4EC06D" },
            { "Red", "#F07A75" }, { "RedFill", "#C0392B" }, { "Select", "#3A7392" }, { "Hover", "#444E5E" },
            { "LevelRow", "#34435A" }, { "CatRow", "#323C48" }, { "GridLine", "#3A4250" },
            { "OnAccent", "#FFFFFF" }, { "OnBlue", "#0E2233" }, { "Violet", "#B49BF0" },
        };

        public static readonly Dictionary<string, string> PaletteLight = new Dictionary<string, string>
        {
            { "Bg", "#F3F3F5" }, { "Card", "#FFFFFF" }, { "Field", "#FFFFFF" }, { "Bar", "#E6E6EA" }, { "Strip", "#D9DCE3" },
            { "Edge", "#C8C8CE" }, { "Frame", "#B4B4BC" }, { "Text", "#1E1E22" }, { "Muted", "#5F5F68" }, { "Dim", "#A0A0A8" },
            { "Blue", "#1B72BE" }, { "Orange", "#B96A12" }, { "Green", "#2E8546" }, { "GreenHover", "#379C53" },
            { "Red", "#C0392B" }, { "RedFill", "#C0392B" }, { "Select", "#CFE3F5" }, { "Hover", "#E8EEF5" },
            { "LevelRow", "#DCE9F6" }, { "CatRow", "#EFEFF3" }, { "GridLine", "#E2E2E7" },
            { "OnAccent", "#FFFFFF" }, { "OnBlue", "#FFFFFF" }, { "Violet", "#6A4FC2" },
        };

        public static string NextThemeMode(string mode)
        {
            if (mode == "auto") return "dark";
            if (mode == "dark") return "light";
            return "auto";
        }

        /// <summary>'auto' follows Revit's canvas; canvas unreadable (null) means dark.</summary>
        public static string ResolveTheme(string mode, bool? canvasDark)
        {
            if (mode == "dark") return "dark";
            if (mode == "light") return "light";
            if (canvasDark == null) return "dark";
            return canvasDark.Value ? "dark" : "light";
        }

        public static Dictionary<string, string> PaletteFor(string mode, bool? canvasDark)
        {
            return ResolveTheme(mode, canvasDark) == "dark" ? PaletteDark : PaletteLight;
        }

        public static string ThemeLabel(string mode)
        {
            if (mode == "dark") return "Dark";
            if (mode == "light") return "Light";
            return "Auto";
        }

        public static bool ColourIsDark(int red, int green, int blue)
        {
            return 0.2126 * red + 0.7152 * green + 0.0722 * blue < 128;
        }

        /// <summary>Line icons: 16-unit paths on a 16x16 canvas, stroked with the button colour.</summary>
        public static readonly Dictionary<string, string> Icons = new Dictionary<string, string>
        {
            { "theme", "M8,2 A6,6 0 1 0 8,14 A6,6 0 1 0 8,2 Z M8,2 L8,14" },
            { "search", "M7,2.5 A4.5,4.5 0 1 0 7,11.5 A4.5,4.5 0 1 0 7,2.5 Z M10.3,10.3 L14,14" },
            { "expand", "M3,5 L8,10 L13,5" },
            { "collapse", "M3,10 L8,5 L13,10" },
            { "levels", "M2,4 L14,4 M2,8 L14,8 M2,12 L14,12" },
            { "clear", "M3,3 L13,13 M13,3 L3,13" },
            { "plus", "M8,2.5 L8,13.5 M2.5,8 L13.5,8" },
            { "refresh", "M13,8 A5,5 0 1 1 11.5,4.5 M11.8,1.8 L11.8,4.8 L8.8,4.8" },
            { "select", "M3,2 L3,13 L6,10 L8.5,14.5 L10.2,13.6 L7.8,9.2 L12,9.2 Z" },
            { "assign", "M2,12 L14,12 M2,4 L14,4 M8,11 L8,5.5 M5.5,8 L8,5.5 L10.5,8" },
            { "copy", "M5,5 L13,5 L13,14 L5,14 Z M3,11 L3,2 L10,2" },
            { "untick", "M2.5,2.5 L13.5,2.5 L13.5,13.5 L2.5,13.5 Z" },
            { "fromrevit", "M2,8 L10,8 M7,5 L10,8 L7,11 M12,2.5 L14,2.5 L14,13.5 L12,13.5" },
            { "caret", "M4,6 L8,10 L12,6" },
            { "manage", "M2,3.5 L14,3.5 M2,8 L14,8 M2,12.5 L14,12.5 M4,3.5 L4,12.5" },
            { "autoset", "M2,12.5 L14,12.5 M2,3.5 L9,3.5 M12,2 L12,10 M9.5,7.5 L12,10 L14.5,7.5" },
            { "pick", "M3,2 L3,13 L6,10 L8.5,14.5 L10.2,13.6 L7.8,9.2 L12,9.2 Z" },
            { "setlevel", "M2,13 L14,13 M8,11 L8,3 M4.5,6.5 L8,3 L11.5,6.5" },
            { "close", "M4,4 L12,12 M12,4 L4,12" },
            { "cube", "M8,1.5 L14,4.8 L14,11.2 L8,14.5 L2,11.2 L2,4.8 Z M2,4.8 L8,8 L14,4.8 M8,8 L8,14.5" },
            { "delete", "M3,4 L13,4 M6,4 L6,2.5 L10,2.5 L10,4 M4.5,4 L5.3,14 L10.7,14 L11.5,4 M7,6.5 L7,11.5 M9,6.5 L9,11.5" },
        };

        public const string ArrowRight = "M0,0 L5,4 L0,8 Z";
        public const string ArrowDown = "M0,0 L8,0 L4,5 Z";
        public const string ArrowNone = "M0,0";

        // =========================================================================
        // Text helpers
        // =========================================================================

        private static readonly Regex Num = new Regex(@"(\d+)", RegexOptions.Compiled);

        /// <summary>Natural order ("Level 2" before "Level 10"), as lvm_core.natural_key.</summary>
        public static int NaturalCompare(string a, string b)
        {
            string[] pa = Num.Split((a ?? "").ToLowerInvariant());
            string[] pb = Num.Split((b ?? "").ToLowerInvariant());
            int n = Math.Min(pa.Length, pb.Length);
            for (int i = 0; i < n; i++)
            {
                int c = ComparePart(pa[i], pb[i]);
                if (c != 0) return c;
            }
            return pa.Length.CompareTo(pb.Length);
        }

        private static bool IsDigits(string s)
        {
            if (s.Length == 0) return false;
            foreach (char ch in s)
                if (ch < '0' || ch > '9') return false;
            return true;
        }

        private static int ComparePart(string x, string y)
        {
            bool dx = IsDigits(x), dy = IsDigits(y);
            if (dx && dy)
            {
                string tx = x.TrimStart('0'), ty = y.TrimStart('0');
                if (tx.Length != ty.Length) return tx.Length.CompareTo(ty.Length);
                return string.CompareOrdinal(tx, ty);
            }
            if (dx) return -1;   // (0, n, "") before (1, 0, text)
            if (dy) return 1;
            return string.CompareOrdinal(x, y);
        }

        public static readonly IComparer<string> Natural = Comparer<string>.Create(NaturalCompare);

        /// <summary>Feet to a whole-millimetre string, never "-0".</summary>
        public static string FmtMm(double? feet)
        {
            if (feet == null || double.IsNaN(feet.Value) || double.IsInfinity(feet.Value)) return "";
            long value = (long)Math.Round(feet.Value * MmPerFt, MidpointRounding.AwayFromZero);
            return value.ToString(Inv);
        }

        public static string FmtCount(int shown, int total, bool filtered)
        {
            if (filtered && shown != total) return shown.ToString(Inv) + " of " + total.ToString(Inv);
            return total.ToString(Inv);
        }

        public static string Thousands(long n)
        {
            return n.ToString("#,0", Inv);
        }

        public static string Plural(long n)
        {
            return n == 1 ? "" : "s";
        }

        public static string[] Words(string text)
        {
            return (text ?? "").ToLowerInvariant().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        public static bool AllWords(string hay, string terms)
        {
            string h = (hay ?? "").ToLowerInvariant();
            foreach (string t in Words(terms))
                if (h.IndexOf(t, StringComparison.Ordinal) < 0) return false;
            return true;
        }

        public static IEnumerable<List<T>> Chunks<T>(List<T> items, int size)
        {
            size = Math.Max(1, size);
            for (int start = 0; start < items.Count; start += size)
                yield return items.GetRange(start, Math.Min(size, items.Count - start));
        }

        // =========================================================================
        // How a level association is held, per kind of element
        // =========================================================================
        // Each route is the BuiltInParameter (looked up by name at call time) that holds the level, and the offsets that
        // keep the element where it is when the level changes. The first route that exists and is writable is used.

        public static readonly KeyValuePair<string, string[]>[] Routes =
        {
            R("RBS_START_LEVEL_PARAM", "RBS_OFFSET_PARAM"),                                     // pipes, ducts, trays, conduit
            R("WALL_BASE_CONSTRAINT", "WALL_BASE_OFFSET"),                                      // walls
            R("FAMILY_BASE_LEVEL_PARAM", "FAMILY_BASE_LEVEL_OFFSET_PARAM"),                     // columns
            R("INSTANCE_REFERENCE_LEVEL_PARAM", "STRUCTURAL_BEAM_END0_ELEVATION+STRUCTURAL_BEAM_END1_ELEVATION", "Z_OFFSET_VALUE"), // framing
            R("STAIRS_BASE_LEVEL_PARAM", "STAIRS_BASE_OFFSET"),                                 // stairs
            R("STAIRS_RAILING_BASE_LEVEL_PARAM", "STAIRS_RAILING_HEIGHT_OFFSET"),               // railings
            R("ROOF_BASE_LEVEL_PARAM", "ROOF_LEVEL_OFFSET_PARAM"),                              // roofs
            R("GROUP_LEVEL_PARAM", "GROUP_OFFSET_FROM_LEVEL"),                                  // model groups
            R("FABRICATION_LEVEL_PARAM", "FABRICATION_OFFSET_PARAM"),                           // fabrication parts
            R("FAMILY_LEVEL_PARAM", "INSTANCE_ELEVATION_PARAM", "INSTANCE_FREE_HOST_OFFSET_PARAM"), // families
            R("LEVEL_PARAM", "FLOOR_HEIGHTABOVELEVEL_PARAM", "CEILING_HEIGHTABOVELEVEL_PARAM"), // floors, ceilings
            R("INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM"),                                            // face / work plane hosted
            R("name:Reference Level", "name:Middle Elevation", "name:Offset"),
            R("name:Base Level", "name:Base Offset"),
            R("name:Level", "name:Elevation from Level", "name:Offset from Host", "name:Height Offset From Level"),
            R("name:Schedule Level"),
        };

        private static KeyValuePair<string, string[]> R(string route, params string[] offsets)
        {
            return new KeyValuePair<string, string[]>(route, offsets);
        }

        public static readonly string[] GenericOffsets = { "INSTANCE_ELEVATION_PARAM", "INSTANCE_FREE_HOST_OFFSET_PARAM" };

        public static IEnumerable<string> RouteNames()
        {
            return Routes.Select(r => r.Key);
        }

        /// <summary>An offset entry may name several parameters joined by '+', set together (a beam's two end offsets).</summary>
        public static List<string> OffsetMembers(string entry)
        {
            return (entry ?? "").Split('+').Where(p => p.Length > 0).ToList();
        }

        public static List<string> OffsetsFor(string route)
        {
            foreach (var r in Routes)
            {
                if (r.Key != route) continue;
                var output = new List<string>(r.Value);
                foreach (string extra in GenericOffsets)
                    if (!output.Contains(extra)) output.Add(extra);
                return output;
            }
            return new List<string>(GenericOffsets);
        }

        private static readonly Dictionary<string, string> RouteLabels = new Dictionary<string, string>
        {
            { "RBS_START_LEVEL_PARAM", "Reference Level" }, { "WALL_BASE_CONSTRAINT", "Base Constraint" },
            { "FAMILY_BASE_LEVEL_PARAM", "Base Level" }, { "INSTANCE_REFERENCE_LEVEL_PARAM", "Reference Level" },
            { "STAIRS_BASE_LEVEL_PARAM", "Base Level" }, { "STAIRS_RAILING_BASE_LEVEL_PARAM", "Base Level" },
            { "ROOF_BASE_LEVEL_PARAM", "Base Level" }, { "GROUP_LEVEL_PARAM", "Reference Level" },
            { "FABRICATION_LEVEL_PARAM", "Reference Level" }, { "FAMILY_LEVEL_PARAM", "Level" }, { "LEVEL_PARAM", "Level" },
            { "INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM", "Schedule Level" },
        };

        /// <summary>Human name for the parameter a route writes.</summary>
        public static string RouteLabel(string route)
        {
            if (route != null && route.StartsWith("name:", StringComparison.Ordinal)) return route.Substring(5);
            string label;
            return route != null && RouteLabels.TryGetValue(route, out label) ? label : route ?? "";
        }

        /// <summary>Categories never listed: datums, view furniture, sketches, links.</summary>
        public static readonly string[] ExcludedCategories =
        {
            "OST_Levels", "OST_Grids", "OST_RvtLinks", "OST_Cameras", "OST_Viewers", "OST_SectionBox", "OST_SketchLines", "OST_CLines",
            "OST_VolumeOfInterest", "OST_Matchline", "OST_IOSSketchGrid", "OST_RoomSeparationLines", "OST_MEPSpaceSeparationLines",
            "OST_AreaSchemeLines", "OST_PointClouds", "OST_RasterImages", "OST_ProjectBasePoint", "OST_SharedBasePoint",
            "OST_InternalOrigin", "OST_ImportObjectStyles", "OST_Elev", "OST_ReferenceViewer", "OST_DSR_LeaderTickMarkStyleId",
        };

        // =========================================================================
        // Geometry comparison
        // =========================================================================

        /// <summary>Largest coordinate change between two snapshots.</summary>
        public static double Deviation(double[] before, double[] after)
        {
            if (before == null && after == null) return 0.0;
            if (before == null || after == null) return 1.0e9;
            if (before.Length != after.Length) return 1.0e9;
            double worst = 0.0;
            for (int i = 0; i < before.Length; i++)
            {
                double diff = Math.Abs(before[i] - after[i]);
                if (diff > worst) worst = diff;
            }
            return worst;
        }

        public static bool HasMoved(double[] before, double[] after)
        {
            return Deviation(before, after) > MoveTolFt;
        }

        /// <summary>Vertical shift of a snapshot's anchor (its first point).</summary>
        public static double ZShift(double[] before, double[] after)
        {
            if (before == null || after == null || before.Length < 3 || after.Length < 3) return 0.0;
            return after[2] - before[2];
        }

        public static double XyShift(double[] before, double[] after)
        {
            if (before == null || after == null || before.Length < 3 || after.Length < 3) return 0.0;
            double dx = after[0] - before[0], dy = after[1] - before[1];
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public static double CompensatedOffset(double offsetNow, double dz)
        {
            return offsetNow - dz;
        }

        // =========================================================================
        // The table model
        // =========================================================================

        public sealed class Column
        {
            public string Key, Heading;
            public double MinWidth, Weight;
            public bool Filterable, Numeric;
        }

        public static readonly Column[] Columns =
        {
            new Column { Key = "name", Heading = "Level / Category / Element", MinWidth = 280, Weight = 3.0, Filterable = true },
            new Column { Key = "count", Heading = "Count", MinWidth = 74, Weight = 0.6, Numeric = true },
            new Column { Key = "id", Heading = "Element ID", MinWidth = 86, Weight = 0.7, Filterable = true, Numeric = true },
            new Column { Key = "family", Heading = "Family", MinWidth = 130, Weight = 1.4, Filterable = true },
            new Column { Key = "type", Heading = "Type", MinWidth = 130, Weight = 1.4, Filterable = true },
            new Column { Key = "workset", Heading = "Workset", MinWidth = 110, Weight = 1.0, Filterable = true },
            new Column { Key = "elev", Heading = "Elevation (mm)", MinWidth = 104, Weight = 0.8, Filterable = true, Numeric = true },
            new Column { Key = "above", Heading = "Above level (mm)", MinWidth = 112, Weight = 0.8, Filterable = true, Numeric = true },
            new Column { Key = "note", Heading = "Note", MinWidth = 140, Weight = 1.2, Filterable = true },
        };

        public static readonly HashSet<string> NumericKeys = new HashSet<string> { "id", "elev", "above", "count" };

        public static string ParamKey(string name) { return "p:" + (name ?? ""); }
        public static bool IsParamKey(string key) { return (key ?? "").StartsWith("p:", StringComparison.Ordinal); }
        public static string ParamName(string key) { return (key ?? "").Length >= 2 ? key.Substring(2) : ""; }

        public static string LevelKey(long lid) { return "L|" + lid.ToString(Inv); }
        public static string CatKey(long lid, string cat) { return "C|" + lid.ToString(Inv) + "|" + (cat ?? ""); }
        public static string ElemKey(long eid) { return "E|" + eid.ToString(Inv); }

        /// <summary>(kind, level id, category, element id) from a row key; kind null when the key is not one.</summary>
        public static void ParseKey(string key, out string kind, out long lid, out string cat, out long eid)
        {
            kind = null;
            lid = 0;
            cat = null;
            eid = 0;
            string[] parts = (key ?? "").Split(new[] { '|' }, 3);
            try
            {
                if (parts[0] == "L" && parts.Length >= 2)
                {
                    lid = long.Parse(parts[1], Inv);
                    kind = "L";
                }
                else if (parts[0] == "C" && parts.Length >= 3)
                {
                    lid = long.Parse(parts[1], Inv);
                    cat = parts[2];
                    kind = "C";
                }
                else if (parts[0] == "E" && parts.Length >= 2)
                {
                    eid = long.Parse(parts[1], Inv);
                    kind = "E";
                }
            }
            catch (Exception)
            {
                kind = null;
            }
        }

        public static string KindOf(string key)
        {
            string kind, cat;
            long lid, eid;
            ParseKey(key, out kind, out lid, out cat, out eid);
            return kind;
        }

        /// <summary>A sort key: (rank, number, text) compared in that order, as lvm_core.Model.sort_value.</summary>
        private struct SortKey
        {
            public int Rank;
            public double Number;
            public string Text;
        }

        private static int CompareSortKey(SortKey a, SortKey b)
        {
            int c = a.Rank.CompareTo(b.Rank);
            if (c != 0) return c;
            c = a.Number.CompareTo(b.Number);
            if (c != 0) return c;
            return NaturalCompare(a.Text, b.Text);
        }

        /// <summary>Levels, the elements on them, ticks, filters and sort. No WPF (port of lvm_core.Model).</summary>
        public sealed class Model
        {
            public List<LvmLevel> Levels = new List<LvmLevel>();
            public Dictionary<long, LvmLevel> LevelById = new Dictionary<long, LvmLevel>();
            public Dictionary<long, LvmElement> Elements = new Dictionary<long, LvmElement>();
            public Dictionary<long, Dictionary<string, List<long>>> ByLevel = new Dictionary<long, Dictionary<string, List<long>>>();
            public HashSet<long> Ticked = new HashSet<long>();
            public HashSet<string> Expanded = new HashSet<string>();
            public HashSet<string> FilterCollapsed = new HashSet<string>();
            public Dictionary<string, string> ColFilters = new Dictionary<string, string>();
            public Dictionary<string, HashSet<string>> ValFilters = new Dictionary<string, HashSet<string>>();
            public string Search = "";
            public List<KeyValuePair<string, bool>> SortStack = new List<KeyValuePair<string, bool>>();
            public List<string> ParamCols;
            public bool ShowWorkset = true;
            public int LastMatch;
            private Dictionary<long, string> hay = new Dictionary<long, string>();

            public Model(List<LvmLevel> levels, List<LvmElement> elements, List<string> parameters)
            {
                ParamCols = new List<string>(parameters ?? new List<string>());
                Load(levels, elements);
            }

            public void Load(List<LvmLevel> levels, List<LvmElement> elements)
            {
                Levels = levels.OrderBy(lv => lv.Proj).ThenBy(lv => lv.Name, Natural).ToList();
                LevelById = new Dictionary<long, LvmLevel>();
                foreach (LvmLevel lv in Levels) LevelById[lv.Id] = lv;
                Elements = new Dictionary<long, LvmElement>();
                ByLevel = new Dictionary<long, Dictionary<string, List<long>>>();
                foreach (LvmLevel lv in Levels) ByLevel[lv.Id] = new Dictionary<string, List<long>>();
                foreach (LvmElement info in elements)
                {
                    if (!LevelById.ContainsKey(info.Level)) continue;
                    Elements[info.Id] = info;
                    Dictionary<string, List<long>> cats = ByLevel[info.Level];
                    string cat = string.IsNullOrEmpty(info.Category) ? "(no category)" : info.Category;
                    List<long> list;
                    if (!cats.TryGetValue(cat, out list)) cats[cat] = list = new List<long>();
                    list.Add(info.Id);
                }
                Ticked = new HashSet<long>(Ticked.Where(i => Elements.ContainsKey(i)));
                hay = new Dictionary<long, string>();
            }

            /// <summary>Forget the search text built per element (columns or values changed).</summary>
            public void ResetCache()
            {
                hay = new Dictionary<long, string>();
            }

            public int Total()
            {
                return Elements.Count;
            }

            public void SetParamValues(string name, Dictionary<long, string> values)
            {
                foreach (var kv in Elements)
                {
                    string v;
                    kv.Value.Params[name] = values.TryGetValue(kv.Key, out v) ? v ?? "" : "";
                }
                hay = new Dictionary<long, string>();
            }

            // ---- values ------------------------------------------------------
            public string Value(LvmElement info, string key)
            {
                if (IsParamKey(key))
                {
                    string v;
                    return info.Params.TryGetValue(ParamName(key), out v) ? v ?? "" : "";
                }
                switch (key)
                {
                    case "id": return info.Id.ToString(Inv);
                    case "elev": return FmtMm(info.ZDisp);
                    case "above":
                        LvmLevel lv;
                        if (!LevelById.TryGetValue(info.Level, out lv) || info.Z == null) return "";
                        return FmtMm(info.Z.Value - lv.Proj);
                    case "name": return info.Name ?? "";
                    case "family": return info.Family ?? "";
                    case "type": return info.Type ?? "";
                    case "workset": return info.Workset ?? "";
                    case "note": return info.Note ?? "";
                    case "category": return info.Category ?? "";
                }
                return "";
            }

            private SortKey SortValue(LvmElement info, string key)
            {
                string text = Value(info, key);
                if (NumericKeys.Contains(key))
                {
                    double d;
                    if (double.TryParse(text, NumberStyles.Float, Inv, out d)) return new SortKey { Rank = 0, Number = d, Text = "" };
                    return new SortKey { Rank = 1, Number = 0.0, Text = text };
                }
                return new SortKey { Rank = 0, Number = 0.0, Text = text };
            }

            public List<string> VisibleKeys()
            {
                var keys = Columns.Select(c => c.Key).Where(k => k != "workset" || ShowWorkset).ToList();
                keys.Remove("note");
                keys.AddRange(ParamCols.Select(ParamKey));
                keys.Add("note");
                return keys;
            }

            // ---- filtering -----------------------------------------------------
            public bool FilterActive()
            {
                if (!string.IsNullOrWhiteSpace(Search)) return true;
                foreach (string text in ColFilters.Values)
                    if (!string.IsNullOrWhiteSpace(text)) return true;
                foreach (HashSet<string> allowed in ValFilters.Values)
                    if (allowed != null) return true;
                return false;
            }

            private string Haystack(LvmElement info)
            {
                string cached;
                if (hay.TryGetValue(info.Id, out cached)) return cached;
                LvmLevel lv;
                var parts = new List<string> { LevelById.TryGetValue(info.Level, out lv) ? lv.Name : "", info.Category ?? "" };
                foreach (string key in VisibleKeys())
                {
                    if (key == "count") continue;
                    parts.Add(Value(info, key));
                }
                string text = string.Join(" ", parts).ToLowerInvariant();
                hay[info.Id] = text;
                return text;
            }

            public bool Passes(LvmElement info, string exclude = null)
            {
                string[] terms = Words(Search);
                if (terms.Length > 0)
                {
                    string h = Haystack(info);
                    foreach (string t in terms)
                        if (h.IndexOf(t, StringComparison.Ordinal) < 0) return false;
                }
                foreach (var kv in ColFilters)
                {
                    if (kv.Key == exclude) continue;
                    string[] ws = Words(kv.Value);
                    if (ws.Length == 0) continue;
                    string value = Value(info, kv.Key).ToLowerInvariant();
                    foreach (string t in ws)
                        if (value.IndexOf(t, StringComparison.Ordinal) < 0) return false;
                }
                foreach (var kv in ValFilters)
                {
                    if (kv.Key == exclude || kv.Value == null) continue;
                    string value = Value(info, kv.Key);
                    if (value.Length == 0) value = Blank;
                    if (!kv.Value.Contains(value)) return false;
                }
                return true;
            }

            /// <summary>Distinct values for a column's tick list; the column's own filter is left out, so a value it hides can come back.</summary>
            public List<string> ValuesFor(string key, int limit = 3000)
            {
                var seen = new HashSet<string>();
                foreach (LvmElement info in Elements.Values)
                {
                    if (!Passes(info, key)) continue;
                    string v = Value(info, key);
                    seen.Add(v.Length == 0 ? Blank : v);
                    if (seen.Count >= limit) break;
                }
                return seen.OrderBy(v => v == Blank ? 1 : 0).ThenBy(v => v, Natural).ToList();
            }

            public void ClearFilters()
            {
                Search = "";
                ColFilters = new Dictionary<string, string>();
                ValFilters = new Dictionary<string, HashSet<string>>();
                FilterCollapsed = new HashSet<string>();
            }

            // ---- sorting -------------------------------------------------------
            public void ClickSort(string key, bool shift)
            {
                for (int i = 0; i < SortStack.Count; i++)
                {
                    if (SortStack[i].Key != key) continue;
                    bool desc = SortStack[i].Value;
                    if (shift) SortStack[i] = new KeyValuePair<string, bool>(key, !desc);
                    else if (SortStack.Count == 1) SortStack = new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(key, !desc) };
                    else SortStack = new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(key, false) };
                    return;
                }
                if (shift && SortStack.Count < 6) SortStack.Add(new KeyValuePair<string, bool>(key, false));
                else SortStack = new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(key, false) };
            }

            public string SortBadge(string key)
            {
                for (int i = 0; i < SortStack.Count; i++)
                    if (SortStack[i].Key == key)
                        return (i + 1).ToString(Inv) + (SortStack[i].Value ? "▼" : "▲");
                return "";
            }

            public List<LvmElement> Ordered(List<long> ids)
            {
                // stable sorts, last sort level first, as Python's list.sort
                List<LvmElement> infos = ids.Select(i => Elements[i]).OrderBy(r => r.Name ?? "", Natural).ThenBy(r => r.Id).ToList();
                var keyComparer = Comparer<SortKey>.Create(CompareSortKey);
                for (int level = SortStack.Count - 1; level >= 0; level--)
                {
                    string key = SortStack[level].Key;
                    bool desc = SortStack[level].Value;
                    infos = desc
                        ? infos.OrderByDescending(r => SortValue(r, key), keyComparer).ToList()
                        : infos.OrderBy(r => SortValue(r, key), keyComparer).ToList();
                    infos = infos.OrderBy(r => Value(r, key).Length == 0 ? 1 : 0).ToList();   // blanks last
                }
                return infos;
            }

            // ---- tree ----------------------------------------------------------
            public bool IsOpen(string key)
            {
                if (FilterActive()) return !FilterCollapsed.Contains(key);
                return Expanded.Contains(key);
            }

            public void ToggleOpen(string key)
            {
                if (FilterActive())
                {
                    if (!FilterCollapsed.Remove(key)) FilterCollapsed.Add(key);
                    return;
                }
                if (!Expanded.Remove(key)) Expanded.Add(key);
            }

            public void ExpandAll(bool categories)
            {
                FilterCollapsed = new HashSet<string>();
                foreach (LvmLevel lv in Levels)
                {
                    Expanded.Add(LevelKey(lv.Id));
                    if (categories)
                        foreach (string cat in ByLevel[lv.Id].Keys) Expanded.Add(CatKey(lv.Id, cat));
                }
            }

            public void CollapseAll()
            {
                Expanded = new HashSet<string>();
                if (FilterActive())
                    foreach (LvmLevel lv in Levels) FilterCollapsed.Add(LevelKey(lv.Id));
            }

            public List<long> VisibleIds(long lid, string cat = null)
            {
                var output = new List<long>();
                Dictionary<string, List<long>> cats;
                if (!ByLevel.TryGetValue(lid, out cats)) return output;
                IEnumerable<string> names = cat != null ? new[] { cat } : (IEnumerable<string>)cats.Keys.ToList();
                foreach (string name in names)
                {
                    List<long> list;
                    if (!cats.TryGetValue(name, out list)) continue;
                    foreach (long eid in list)
                        if (Passes(Elements[eid])) output.Add(eid);
                }
                return output;
            }

            public string TickState(ICollection<long> ids)
            {
                if (ids == null || ids.Count == 0) return "0";
                int hit = 0;
                foreach (long i in ids)
                    if (Ticked.Contains(i)) hit++;
                if (hit == 0) return "0";
                return hit == ids.Count ? "1" : "p";
            }

            /// <summary>The rows on screen, in order.</summary>
            public List<LvmRow> Rows()
            {
                var output = new List<LvmRow>();
                bool filtered = FilterActive();
                LastMatch = 0;
                List<string> keys = VisibleKeys();
                foreach (LvmLevel lv in Levels)
                {
                    long lid = lv.Id;
                    string lkey = LevelKey(lid);
                    Dictionary<string, List<long>> cats = ByLevel[lid];
                    int total = cats.Values.Sum(v => v.Count);
                    var visByCat = new Dictionary<string, List<long>>();
                    foreach (string name in cats.Keys) visByCat[name] = VisibleIds(lid, name);
                    int shown = visByCat.Values.Sum(v => v.Count);
                    LastMatch += shown;
                    var allVis = visByCat.Values.SelectMany(v => v).ToList();
                    bool lopen = IsOpen(lkey) && (shown > 0 || !filtered);
                    var lrow = new LvmRow
                    {
                        Key = lkey, Kind = "L", Depth = 0, Level = lid,
                        Arrow = total > 0 ? (lopen ? ArrowDown : ArrowRight) : ArrowNone,
                        Tick = TickState(allVis), State = "ok",
                    };
                    lrow.Cells["name"] = lv.Name ?? "";
                    lrow.Cells["count"] = FmtCount(shown, total, filtered);
                    lrow.Cells["elev"] = FmtMm(lv.Disp);
                    lrow.Cells["id"] = lid.ToString(Inv);
                    output.Add(lrow);
                    if (!lopen) continue;
                    foreach (string name in cats.Keys.OrderBy(n => n, Natural))
                    {
                        List<long> vis = visByCat[name];
                        if (vis.Count == 0) continue;
                        string ckey = CatKey(lid, name);
                        bool copen = IsOpen(ckey);
                        var crow = new LvmRow
                        {
                            Key = ckey, Kind = "C", Depth = 1, Level = lid,
                            Arrow = copen ? ArrowDown : ArrowRight, Tick = TickState(vis), State = "ok",
                        };
                        crow.Cells["name"] = name;
                        crow.Cells["count"] = FmtCount(vis.Count, cats[name].Count, filtered);
                        output.Add(crow);
                        if (!copen) continue;
                        foreach (LvmElement info in Ordered(vis))
                        {
                            var row = new LvmRow
                            {
                                Key = ElemKey(info.Id), Kind = "E", Depth = 2, Level = lid, Eid = info.Id, Arrow = ArrowNone,
                                Tick = Ticked.Contains(info.Id) ? "1" : "0", State = info.Assignable ? "ok" : "locked",
                            };
                            foreach (string key in keys)
                            {
                                if (key == "count") continue;
                                row.Cells[key] = Value(info, key);
                            }
                            output.Add(row);
                        }
                    }
                }
                return output;
            }

            // ---- ticks and selection -------------------------------------------
            public List<long> IdsForKey(string key)
            {
                string kind, cat;
                long lid, eid;
                ParseKey(key, out kind, out lid, out cat, out eid);
                if (kind == "E") return Elements.ContainsKey(eid) ? new List<long> { eid } : new List<long>();
                if (kind == "L") return VisibleIds(lid);
                if (kind == "C") return VisibleIds(lid, cat);
                return new List<long>();
            }

            /// <summary>Tick or untick a row; ticking a highlighted row applies to every highlighted row.</summary>
            public int ToggleTick(string key, ICollection<string> highlighted)
            {
                var keys = new List<string> { key };
                if (highlighted != null && highlighted.Contains(key)) keys = highlighted.ToList();
                var ids = new HashSet<long>();
                foreach (string k in keys)
                    foreach (long i in IdsForKey(k)) ids.Add(i);
                if (ids.Count == 0) return 0;
                if (TickState(ids) == "1")
                    foreach (long i in ids) Ticked.Remove(i);
                else
                    foreach (long i in ids) Ticked.Add(i);
                return ids.Count;
            }

            public int TickIds(IEnumerable<long> ids)
            {
                int n = 0;
                foreach (long i in ids)
                {
                    if (!Elements.ContainsKey(i)) continue;
                    Ticked.Add(i);
                    n++;
                }
                return n;
            }

            public void UntickAll()
            {
                Ticked = new HashSet<long>();
            }

            /// <summary>What Assign acts on: everything ticked plus the highlighted rows.</summary>
            public List<long> Selection(IEnumerable<string> highlighted)
            {
                var output = new HashSet<long>(Ticked);
                if (highlighted != null)
                    foreach (string key in highlighted)
                        foreach (long i in IdsForKey(key)) output.Add(i);
                return output.OrderBy(i => i).ToList();
            }

            public void OpenLevelsOf(IEnumerable<long> ids)
            {
                foreach (long i in ids)
                {
                    LvmElement info;
                    if (!Elements.TryGetValue(i, out info)) continue;
                    Expanded.Add(LevelKey(info.Level));
                    Expanded.Add(CatKey(info.Level, string.IsNullOrEmpty(info.Category) ? "(no category)" : info.Category));
                }
            }

            public string LevelName(long lid, string fallback = "?")
            {
                LvmLevel lv;
                return LevelById.TryGetValue(lid, out lv) ? lv.Name : fallback;
            }
        }

        // =========================================================================
        // Assigning a level
        // =========================================================================

        public sealed class Plan
        {
            public readonly List<long> Do = new List<long>();
            public readonly List<long> Already = new List<long>();
            public readonly List<KeyValuePair<long, string>> Locked = new List<KeyValuePair<long, string>>();
            public readonly List<KeyValuePair<long, string>> None = new List<KeyValuePair<long, string>>();
            public readonly HashSet<long> Levels = new HashSet<long>();
        }

        private static bool CanChange(LvmElement info)
        {
            return info.Assignable && !string.IsNullOrEmpty(info.Route);
        }

        /// <summary>Split a selection into what will change and what will not.</summary>
        public static Plan PlanAssign(Model model, IEnumerable<long> ids, long target)
        {
            var plan = new Plan();
            foreach (long i in ids)
            {
                LvmElement info;
                if (!model.Elements.TryGetValue(i, out info)) continue;
                plan.Levels.Add(info.Level);
                if (info.Level == target) plan.Already.Add(i);
                else if (!CanChange(info)) plan.Locked.Add(new KeyValuePair<long, string>(i, string.IsNullOrEmpty(info.Note) ? "Level cannot be changed" : info.Note));
                else plan.Do.Add(i);
            }
            return plan;
        }

        /// <summary>PlanAssign for elements read straight from a Revit selection (Level Autoset); adds None for elements on no level.</summary>
        public static Plan PlanInfos(IEnumerable<LvmElement> infos, long? target)
        {
            var plan = new Plan();
            foreach (LvmElement info in infos)
            {
                if (info.Level == 0)
                {
                    plan.None.Add(new KeyValuePair<long, string>(info.Id, string.IsNullOrEmpty(info.Note) ? "Not associated with a level" : info.Note));
                    continue;
                }
                plan.Levels.Add(info.Level);
                if (target != null && info.Level == target.Value) plan.Already.Add(info.Id);
                else if (!CanChange(info)) plan.Locked.Add(new KeyValuePair<long, string>(info.Id, string.IsNullOrEmpty(info.Note) ? "Level cannot be changed" : info.Note));
                else plan.Do.Add(info.Id);
            }
            return plan;
        }

        /// <summary>The preview line on the Level Autoset tab.</summary>
        public static string AutosetSummary(Dictionary<long, LvmLevel> levelById, Plan plan, long? target)
        {
            if (target == null) return "Pick the level to set.";
            LvmLevel lv;
            string name = levelById.TryGetValue(target.Value, out lv) ? lv.Name : "?";
            int n = plan.Do.Count;
            var parts = new List<string>();
            if (n > 0) parts.Add(Thousands(n) + " element" + Plural(n) + " will be set to " + name + " - nothing moves");
            else parts.Add("Nothing to change on " + name);
            if (plan.Already.Count > 0) parts.Add(Thousands(plan.Already.Count) + " already on it");
            if (plan.Locked.Count > 0) parts.Add(Thousands(plan.Locked.Count) + " cannot change level");
            if (plan.None.Count > 0) parts.Add(Thousands(plan.None.Count) + " have no level");
            return string.Join(", ", parts) + ".";
        }

        public sealed class Breakdown
        {
            public string Category;
            public int Total, Can, Cannot;
        }

        /// <summary>Rows for the selection list: category, total, can change, cannot.</summary>
        public static List<Breakdown> SelectionBreakdown(IEnumerable<LvmElement> infos)
        {
            var rows = new Dictionary<string, int[]>();
            foreach (LvmElement info in infos)
            {
                string cat = string.IsNullOrEmpty(info.Category) ? "(no category)" : info.Category;
                int[] row;
                if (!rows.TryGetValue(cat, out row)) rows[cat] = row = new int[2];
                row[0]++;
                if (info.Level != 0 && CanChange(info)) row[1]++;
            }
            return rows.Keys.OrderBy(k => k, Natural)
                       .Select(k => new Breakdown { Category = k, Total = rows[k][0], Can = rows[k][1], Cannot = rows[k][0] - rows[k][1] })
                       .ToList();
        }

        public static Dictionary<long, int> LevelCounts(IEnumerable<LvmElement> infos)
        {
            var output = new Dictionary<long, int>();
            foreach (LvmElement info in infos)
            {
                if (info.Level == 0) continue;
                int c;
                output.TryGetValue(info.Level, out c);
                output[info.Level] = c + 1;
            }
            return output;
        }

        public static string PlanSummary(Model model, Plan plan, long target)
        {
            var parts = new List<string> { "Assign " + Thousands(plan.Do.Count) + " element" + Plural(plan.Do.Count) + " to " + model.LevelName(target) };
            if (plan.Already.Count > 0) parts.Add(Thousands(plan.Already.Count) + " already on it");
            if (plan.Locked.Count > 0) parts.Add(Thousands(plan.Locked.Count) + " cannot be changed");
            return string.Join(" - ", parts) + ".";
        }

        /// <summary>One element to change: its id and the level parameter that holds it.</summary>
        public sealed class Item
        {
            public long Id;
            public string Route;
        }

        public sealed class AssignResult
        {
            public List<long> Done = new List<long>();
            public readonly List<KeyValuePair<long, string>> Refused = new List<KeyValuePair<long, string>>();
            public readonly List<KeyValuePair<long, string>> Skipped = new List<KeyValuePair<long, string>>();
            public Dictionary<long, List<string>> Compensated = new Dictionary<long, List<string>>();
            public bool RolledBack;
            public List<KeyValuePair<long, double>> Moved = new List<KeyValuePair<long, double>>();
            public readonly List<string> Errors = new List<string>();
        }

        /// <summary>The Revit side the assign algorithm drives (LvmRevit.Adapter); ids are numbers.</summary>
        public interface IAdapter
        {
            void Checkout(List<long> ids, out List<long> held, out List<KeyValuePair<long, string>> refused);
            List<long> Neighbours(long id);
            double[] Snapshot(long id);
            bool SetLevel(long id, string route, long target);
            List<string> Compensate(long id, string route, double dz);
            bool Move(long id, double dz);
            void Regenerate();
            void Begin(string name);
            bool Commit();
            void Rollback();
            List<string> LastErrors();
            void GroupStart(string name);
            void GroupCommit();
            void GroupRollback();
            /// <summary>status "ok", "blocked", "error" or "commit"; ids deleted (or the protected ids it would take); errors.</summary>
            string DeleteLevel(long level, HashSet<long> protect, out List<long> ids, out List<string> errors);
            long LevelOf(long id, string route);
        }

        private sealed class BatchOutcome
        {
            public string Status;
            public List<KeyValuePair<long, string>> Failed = new List<KeyValuePair<long, string>>();
            public List<Item> Changed = new List<Item>();
            public List<KeyValuePair<long, double>> Bad = new List<KeyValuePair<long, double>>();
            public Dictionary<long, List<string>> Comp = new Dictionary<long, List<string>>();
            public List<string> Errors = new List<string>();
        }

        /// <summary>
        /// Change one batch inside one transaction, measuring before and after. Change the level, regenerate, measure; if it
        /// moved, put its offset back by the amount it moved; if it still moved, move it back; if anything in the batch or
        /// joined to it is still out, the whole batch rolls back. Status "ok", "moved", "commit" or "none".
        /// </summary>
        private static BatchOutcome TryBatch(IAdapter api, List<Item> chunk, long target, Action<string> log)
        {
            var watch = new List<long>();
            foreach (Item item in chunk)
            {
                if (!watch.Contains(item.Id)) watch.Add(item.Id);
                foreach (long n in api.Neighbours(item.Id))
                    if (!watch.Contains(n)) watch.Add(n);
            }
            var before = new Dictionary<long, double[]>();
            foreach (long i in watch) before[i] = api.Snapshot(i);
            var output = new BatchOutcome();
            api.Begin("RevoBIM Level Manager - assign level");
            foreach (Item item in chunk)
            {
                bool ok;
                string reason;
                try
                {
                    ok = api.SetLevel(item.Id, item.Route, target);
                    reason = "Revit would not set " + RouteLabel(item.Route);
                }
                catch (Exception ex)
                {
                    ok = false;
                    reason = "Revit refused: " + ex.Message;
                }
                if (ok) output.Changed.Add(item);
                else output.Failed.Add(new KeyValuePair<long, string>(item.Id, reason));
            }
            if (output.Changed.Count == 0)
            {
                api.Rollback();
                output.Status = "none";
                return output;
            }
            api.Regenerate();
            var movers = new List<Item>();
            foreach (Item item in output.Changed)
            {
                long i = item.Id;
                double[] now = api.Snapshot(i);
                if (!HasMoved(before[i], now)) continue;
                movers.Add(item);
                if (XyShift(before[i], now) > MoveTolFt)
                {
                    log("  " + i.ToString(Inv) + " moved sideways after the level change");
                    continue;
                }
                double dz = ZShift(before[i], now);
                List<string> used = api.Compensate(i, item.Route, dz);
                output.Comp[i] = new List<string>(used);
                log("  " + i.ToString(Inv) + " moved " + FmtMm(dz) + "mm; offset put back via " + (used.Count > 0 ? string.Join(", ", used) : "nothing"));
            }
            if (movers.Count > 0)
            {
                api.Regenerate();
                var still = new List<long>();
                foreach (Item item in movers)
                {
                    long i = item.Id;
                    double[] now = api.Snapshot(i);
                    if (HasMoved(before[i], now) && XyShift(before[i], now) <= MoveTolFt)
                    {
                        double dz = ZShift(before[i], now);
                        if (api.Move(i, -dz))
                        {
                            List<string> comp;
                            if (!output.Comp.TryGetValue(i, out comp)) output.Comp[i] = comp = new List<string>();
                            comp.Add("moved back");
                            still.Add(i);
                            log("  " + i.ToString(Inv) + " still " + FmtMm(dz) + "mm out; moved back");
                        }
                    }
                }
                if (still.Count > 0) api.Regenerate();
            }
            foreach (long i in watch)
            {
                double d = Deviation(before[i], api.Snapshot(i));
                if (d > MoveTolFt) output.Bad.Add(new KeyValuePair<long, double>(i, d));
            }
            if (output.Bad.Count > 0)
            {
                api.Rollback();
                output.Status = "moved";
                return output;
            }
            if (!api.Commit())
            {
                output.Errors = new List<string>(api.LastErrors());
                output.Status = "commit";
                return output;
            }
            output.Status = "ok";
            return output;
        }

        /// <summary>
        /// Associate every item with the target level without moving anything. Nothing is kept unless the final measurement of
        /// every element, and everything joined to it, matches where it started.
        /// </summary>
        public static AssignResult AssignLevels(IAdapter api, List<Item> items, long target, Action<int, int> progress = null, Action<string> log = null)
        {
            log = log ?? (s => { });
            progress = progress ?? ((a, b) => { });
            var res = new AssignResult();
            List<long> heldList;
            List<KeyValuePair<long, string>> refused;
            api.Checkout(items.Select(it => it.Id).ToList(), out heldList, out refused);
            var held = new HashSet<long>(heldList);
            res.Skipped.AddRange(refused);
            List<Item> work = items.Where(it => held.Contains(it.Id)).ToList();
            if (work.Count == 0) return res;
            var baseline = new Dictionary<long, double[]>();
            foreach (Item it in work)
            {
                baseline[it.Id] = api.Snapshot(it.Id);
                foreach (long n in api.Neighbours(it.Id))
                    if (!baseline.ContainsKey(n)) baseline[n] = api.Snapshot(n);
            }
            api.GroupStart("RevoBIM Level Manager - assign level");
            var doneIds = new List<long>();
            int total = work.Count, count = 0;
            try
            {
                foreach (List<Item> chunk in Chunks(work, Chunk))
                {
                    BatchOutcome outcome = TryBatch(api, chunk, target, log);
                    res.Refused.AddRange(outcome.Failed);
                    if (outcome.Status == "ok")
                    {
                        foreach (Item it in outcome.Changed) doneIds.Add(it.Id);
                        foreach (var kv in outcome.Comp) res.Compensated[kv.Key] = kv.Value;
                    }
                    else if (outcome.Status != "none")
                    {
                        log("batch of " + chunk.Count.ToString(Inv) + " not kept (" + outcome.Status + "); one at a time");
                        var failedIds = new HashSet<long>(outcome.Failed.Select(f => f.Key));
                        foreach (Item it in chunk)
                        {
                            if (failedIds.Contains(it.Id)) continue;
                            BatchOutcome one = TryBatch(api, new List<Item> { it }, target, log);
                            res.Refused.AddRange(one.Failed);
                            if (one.Status == "ok")
                            {
                                doneIds.Add(it.Id);
                                foreach (var kv in one.Comp) res.Compensated[kv.Key] = kv.Value;
                            }
                            else if (one.Status == "moved")
                            {
                                var own = one.Bad.Where(b => b.Key == it.Id).ToList();
                                string why = own.Count > 0
                                    ? "would move " + FmtMm(own[0].Value) + "mm - its offset could not hold it in place"
                                    : "changing its level moved a connected element (" + string.Join(", ", one.Bad.Select(b => b.Key.ToString(Inv))) + ")";
                                res.Refused.Add(new KeyValuePair<long, string>(it.Id, why));
                            }
                            else if (one.Status == "commit")
                            {
                                List<string> errs = one.Errors.Count > 0 ? one.Errors : new List<string> { "Revit rolled the change back" };
                                res.Refused.Add(new KeyValuePair<long, string>(it.Id, "Revit refused: " + string.Join("; ", errs)));
                            }
                        }
                    }
                    count += chunk.Count;
                    progress(count, total);
                }
                // proof: every change on the target level, then - last word - everything where it started
                var routeOf = work.ToDictionary(it => it.Id, it => it.Route);
                var notOn = doneIds.Where(i => api.LevelOf(i, routeOf.ContainsKey(i) ? routeOf[i] : null) != target).ToList();
                foreach (long i in notOn) res.Refused.Add(new KeyValuePair<long, string>(i, "level did not change when read back"));
                var notOnSet = new HashSet<long>(notOn);
                doneIds = doneIds.Where(i => !notOnSet.Contains(i)).ToList();
                var moved = new List<KeyValuePair<long, double>>();
                foreach (var kv in baseline)
                {
                    double d = Deviation(kv.Value, api.Snapshot(kv.Key));
                    if (d > MoveTolFt) moved.Add(new KeyValuePair<long, double>(kv.Key, d));
                }
                if (moved.Count > 0)
                {
                    api.GroupRollback();
                    res.RolledBack = true;
                    res.Moved = moved;
                    foreach (long i in doneIds) res.Refused.Add(new KeyValuePair<long, string>(i, "nothing kept - run rolled back"));
                    res.Compensated = new Dictionary<long, List<string>>();
                    log("proof failed: " + moved.Count.ToString(Inv) + " element(s) out of place; whole run rolled back");
                }
                else
                {
                    api.GroupCommit();
                    res.Done = doneIds;
                }
            }
            catch (Exception ex)
            {
                try
                {
                    api.GroupRollback();
                }
                catch (Exception)
                {
                }
                res.RolledBack = true;
                res.Errors.Add(ex.Message);
                res.Done = new List<long>();
                log("assign failed: " + ex);
            }
            return res;
        }

        public static string ResultSummary(AssignResult res)
        {
            if (res.RolledBack)
            {
                if (res.Moved.Count > 0)
                    return "Nothing changed - " + res.Moved.Count.ToString(Inv) + " element(s) would have moved, so the run was rolled back.";
                return "Nothing changed - the run hit an error and was rolled back.";
            }
            var parts = new List<string> { Thousands(res.Done.Count) + " element" + Plural(res.Done.Count) + " reassigned" };
            if (res.Refused.Count > 0) parts.Add(res.Refused.Count.ToString(Inv) + " refused");
            if (res.Skipped.Count > 0) parts.Add(res.Skipped.Count.ToString(Inv) + " not borrowed");
            return string.Join(", ", parts) + ". Nothing moved.";
        }

        public static bool NeedsALook(AssignResult res)
        {
            return res.RolledBack || res.Refused.Count > 0 || res.Skipped.Count > 0 || res.Errors.Count > 0;
        }

        // =========================================================================
        // Deleting a level
        // =========================================================================

        /// <summary>The level to delete: exactly one level row highlighted.</summary>
        public static long? SingleLevel(IEnumerable<string> highlighted)
        {
            var lids = new List<long>();
            foreach (string key in highlighted ?? Array.Empty<string>())
            {
                string kind, cat;
                long lid, eid;
                ParseKey(key, out kind, out lid, out cat, out eid);
                if (kind == "L" && !lids.Contains(lid)) lids.Add(lid);
            }
            return lids.Count == 1 ? lids[0] : (long?)null;
        }

        public sealed class PreviewItem
        {
            public long Id;
            public string Kind = "other";
            public string Name = "";
            public string Sheet = "";
        }

        /// <summary>Revit's own answer to "what goes with this level": doc.Delete in a transaction that was rolled back.</summary>
        public sealed class Preview
        {
            public List<PreviewItem> Items = new List<PreviewItem>();
            public bool ActiveBlocked;
            public string ActiveName = "";
            public string Error = "";
        }

        public sealed class Impact
        {
            public List<long> Moving = new List<long>();
            public List<string> Views = new List<string>();
            public List<string> Sheets = new List<string>();
            /// <summary>(id, name, why) of each element that cannot change level and goes with the level.</summary>
            public List<Tuple<long, string, string>> Lost = new List<Tuple<long, string, string>>();
            public int Other;
            public int SheetsDeleted, SheetsAffected;
            public bool Blocked;
            public string ActiveName = "";
            public string Error = "";
        }

        /// <summary>What deleting `source` does, from Revit's own answer. Elements the tool can move are moved first, so they are not lost.</summary>
        public static Impact DeleteImpact(Model model, long source, Preview preview)
        {
            var impact = new Impact();
            Dictionary<string, List<long>> cats;
            if (model.ByLevel.TryGetValue(source, out cats))
                foreach (List<long> ids in cats.Values)
                    foreach (long i in ids)
                        if (CanChange(model.Elements[i])) impact.Moving.Add(i);
            var movingSet = new HashSet<long>(impact.Moving);
            foreach (PreviewItem item in preview.Items)
            {
                switch (item.Kind)
                {
                    case "view":
                        impact.Views.Add(item.Name ?? "");
                        break;
                    case "viewport":
                        if (!string.IsNullOrEmpty(item.Sheet) && !impact.Sheets.Contains(item.Sheet)) impact.Sheets.Add(item.Sheet);
                        break;
                    case "sheet":
                        impact.Sheets.Add((item.Name ?? "") + " (deleted)");
                        break;
                    case "model":
                        if (!movingSet.Contains(item.Id))
                        {
                            LvmElement info;
                            string why = model.Elements.TryGetValue(item.Id, out info) ? info.Note : "";
                            impact.Lost.Add(Tuple.Create(item.Id, item.Name ?? "", string.IsNullOrEmpty(why) ? "cannot change level" : why));
                        }
                        break;
                    default:
                        impact.Other++;
                        break;
                }
            }
            impact.Views = impact.Views.OrderBy(v => v, Natural).ToList();
            impact.Sheets = impact.Sheets.OrderBy(v => v, Natural).ToList();
            impact.SheetsDeleted = impact.Sheets.Count(s => s.EndsWith("(deleted)", StringComparison.Ordinal));
            impact.SheetsAffected = impact.Sheets.Count - impact.SheetsDeleted;
            impact.Blocked = preview.ActiveBlocked;   // set even when Items is empty
            impact.ActiveName = preview.ActiveName ?? "";
            impact.Error = preview.Error ?? "";
            return impact;
        }

        public static List<string> ImpactLines(Model model, long source, long? target, Impact impact, int limit = 8)
        {
            string lv = model.LevelName(source);
            string tg = target != null ? model.LevelName(target.Value, "(pick a level)") : "(pick a level)";
            Func<IEnumerable<string>, string> few = names =>
            {
                List<string> list = names.ToList();
                if (list.Count > limit) return string.Join(", ", list.Take(limit)) + " and " + (list.Count - limit).ToString(Inv) + " more";
                return string.Join(", ", list);
            };
            var output = new List<string>();
            if (impact.Moving.Count > 0)
                output.Add(Thousands(impact.Moving.Count) + " element" + Plural(impact.Moving.Count) + " move to " + tg + " - nothing moves in the model.");
            else
                output.Add("No elements to move - the level is empty of anything that can change level.");
            if (impact.Lost.Count > 0)
                output.Add(impact.Lost.Count.ToString(Inv) + " element" + Plural(impact.Lost.Count) + " cannot change level and will be DELETED with " + lv + ": " +
                           few(impact.Lost.Select(t => t.Item2 + " (" + t.Item1.ToString(Inv) + ")")) + ".");
            if (impact.Views.Count > 0)
                output.Add(impact.Views.Count.ToString(Inv) + " view" + Plural(impact.Views.Count) + " will be deleted: " + few(impact.Views) + ".");
            else
                output.Add("No views will be deleted.");
            output.Add("Sheets deleted: " + impact.SheetsDeleted.ToString(Inv) + ".");
            if (impact.SheetsAffected > 0)
                output.Add(impact.SheetsAffected.ToString(Inv) + " sheet" + Plural(impact.SheetsAffected) + " lose" + (impact.SheetsAffected == 1 ? "s" : "") +
                           " a view: " + few(impact.Sheets.Where(s => !s.EndsWith("(deleted)", StringComparison.Ordinal))) + ".");
            if (impact.Other > 0)
                output.Add(impact.Other.ToString(Inv) + " other item" + Plural(impact.Other) + " go with them (tags, dimensions, sketch planes).");
            return output;
        }

        public sealed class DeleteResult
        {
            public bool Ok;
            public AssignResult Assign;
            public List<long> Deleted = new List<long>();
            public List<long> Blocked = new List<long>();
            public string Reason = "";
            public List<string> Errors = new List<string>();
        }

        /// <summary>
        /// Move everything that can move to `target`, then delete `source` - all inside one TransactionGroup, so it is all or
        /// nothing. Refused (everything rolled back) if Revit would still take any moved element with the level.
        /// </summary>
        public static DeleteResult DeleteLevel(IAdapter api, List<Item> items, long source, long? target, Action<int, int> progress = null, Action<string> log = null)
        {
            log = log ?? (s => { });
            var res = new DeleteResult();
            api.GroupStart("RevoBIM Level Manager - delete level");
            try
            {
                AssignResult r = AssignLevels(api, items, target ?? 0, progress, log);
                res.Assign = r;
                if (r.RolledBack || r.Refused.Count > 0 || r.Skipped.Count > 0)
                {
                    api.GroupRollback();
                    if (r.Skipped.Count > 0 && r.Refused.Count == 0 && !r.RolledBack)
                        res.Reason = r.Skipped.Count.ToString(Inv) + " element(s) are owned by another user, so they could not move and the level was not deleted - nothing changed.";
                    else
                        res.Reason = "Not every element could move to the new level, so the level was not deleted - nothing changed.";
                    return res;
                }
                List<long> ids;
                List<string> errors;
                string status = api.DeleteLevel(source, new HashSet<long>(items.Select(it => it.Id)), out ids, out errors);
                if (status == "blocked")
                {
                    api.GroupRollback();
                    res.Blocked = ids;
                    res.Reason = "Revit would still delete " + ids.Count.ToString(Inv) + " moved element(s) with the level - nothing changed.";
                    return res;
                }
                if (status != "ok")
                {
                    api.GroupRollback();
                    res.Errors = new List<string>(errors);
                    res.Reason = "Revit refused to delete the level: " + (errors.Count > 0 ? string.Join("; ", errors) : "no reason given");
                    return res;
                }
                api.GroupCommit();
                res.Ok = true;
                res.Deleted = ids;
                log("deleted level " + source.ToString(Inv) + ": " + ids.Count.ToString(Inv) + " element(s) went with it");
            }
            catch (Exception ex)
            {
                try
                {
                    api.GroupRollback();
                }
                catch (Exception)
                {
                }
                res.Errors.Add(ex.Message);
                res.Reason = "The delete hit an error and was rolled back: " + ex.Message;
                log("delete failed: " + ex);
            }
            return res;
        }

        // =========================================================================
        // Isolate in 3D
        // =========================================================================

        public const double SectionMarginMm = 300;

        /// <summary>One box round every (min, max) given, grown by the margin; null when there is none.</summary>
        public static double[][] BoxAround(IEnumerable<double[][]> boxes, double marginFt)
        {
            List<double[][]> list = boxes.Where(b => b != null).ToList();
            if (list.Count == 0) return null;
            var lo = new double[3];
            var hi = new double[3];
            for (int k = 0; k < 3; k++)
            {
                lo[k] = list.Min(b => b[0][k]) - marginFt;
                hi[k] = list.Max(b => b[1][k]) + marginFt;
            }
            return new[] { lo, hi };
        }

        /// <summary>Revit's default 3D view names, the user's own first on a workshared model.</summary>
        public static List<string> Default3dNames(string username)
        {
            var output = new List<string>();
            if (!string.IsNullOrEmpty(username)) output.Add("{3D - " + username + "}");
            output.Add("{3D}");
            return output;
        }

        // =========================================================================
        // Debug table
        // =========================================================================

        /// <summary>Plain fixed-width table for the debug log.</summary>
        public static string DebugTable(List<string[]> rows, string[] headings)
        {
            var widths = headings.Select(h => h.Length).ToArray();
            foreach (string[] row in rows)
                for (int i = 0; i < row.Length && i < widths.Length; i++)
                    widths[i] = Math.Min(60, Math.Max(widths[i], (row[i] ?? "").Length));
            Func<string[], string> line = cells =>
            {
                var parts = new List<string>();
                for (int i = 0; i < cells.Length && i < widths.Length; i++)
                {
                    string c = cells[i] ?? "";
                    if (c.Length > widths[i]) c = c.Substring(0, widths[i]);
                    parts.Add(c.PadRight(widths[i]));
                }
                return string.Join(" | ", parts);
            };
            var output = new List<string> { line(headings), string.Join("-+-", widths.Select(w => new string('=', w))) };
            foreach (string[] row in rows) output.Add(line(row));
            return string.Join("\n", output);
        }

        // =========================================================================
        // Debug log and build info
        // =========================================================================

        public static string BuildInfo()
        {
            try
            {
                System.Reflection.Assembly asm = typeof(LvmCore).Assembly;
                string path = asm.Location;
                string written = File.Exists(path) ? File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm", Inv) : "?";
                return "Level Manager v" + Version + ", add-in " + asm.GetName().Version + ", DLL " + path + " (" + written + ")";
            }
            catch (Exception)
            {
                return "Level Manager v" + Version;
            }
        }

        public static bool WriteText(string name, string text)
        {
            try
            {
                Directory.CreateDirectory(SettingsDir());
                File.WriteAllText(Path.Combine(SettingsDir(), name), text ?? "", new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string ReadText(string name)
        {
            try
            {
                return File.ReadAllText(Path.Combine(SettingsDir(), name), Encoding.UTF8);
            }
            catch (Exception)
            {
                return "";
            }
        }
    }
}
