using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using RevoBIM.Tools.FamilyCatalogue;
using RevoBIM.Tools.FamilyHarvester;

namespace RevoBIM.Tools.FamilyManagementPlacer
{
    /// <summary>
    /// Family Management Placer, pure logic (port of fmp_core.py v2.0.1): version, defaults, the settings file,
    /// scale arithmetic, palettes, the family tree, the column layout cursor and the request the ExternalEvent runs.
    /// Nothing here touches the Revit API or WPF.
    /// </summary>
    public static class FmpCore
    {
        public const string Version = "2.3.0";
        public const string ToolName = "Family Management Placer";
        public const string ToolKey = "family_management_placer";

        /// <summary>Millimetres to Revit internal feet.</summary>
        public const double Mm = 1.0 / 304.8;

        // Distances are stored at 1:100. Tag offsets are quoted at 1:1 in the UI and the heading height at 1:50.
        public const double TagVAt1To1 = 10.0;
        public const double TagHAt1To1 = 20.0;
        public const double HeadAt1To50 = 1500.0;

        public static readonly string[] ScaledKeys = { "family_tag_offset", "type_tag_offset", "family_spacing", "column_spacing", "heading_offset" };
        public static readonly double[] ScaleSteps = { 100.0, 50.0, 25.0, 10.0, 1.0 };
        public static readonly string[] ThemeModes = { "follow", "dark", "light" };

        // ---- settings ------------------------------------------------------------------------------

        /// <summary>The settings, as the pyRevit tool kept them (same keys, same file).</summary>
        public sealed class Settings
        {
            public double FamilyTagOffset = TagVAt1To1 * 100.0;
            public double TypeTagOffset = TagHAt1To1 * 100.0;
            public double FamilySpacing = 1000.0;
            public double ColumnSpacing = 10000.0;
            public double HeadingOffset = HeadAt1To50 * 2.0;
            public double GroupGap = 100.0;
            public string WorksetName = "";
            public string FamilyTag = "";
            public string TypeTag = "";
            public bool DoTagging = true;
            public bool ShowHeadings = true;
            public string HeadingStyle = "";
            public bool ShowResults;
            public bool KeepOpen;
            /// <summary>Put every placed family at 0 mm from the view's level (elevation and offsets zeroed). Off by default.</summary>
            public bool ZeroElevation;
            public string Theme = "follow";

            public Settings Clone() { return (Settings)MemberwiseClone(); }

            public double GetScaled(string key)
            {
                switch (key)
                {
                    case "family_tag_offset": return FamilyTagOffset;
                    case "type_tag_offset": return TypeTagOffset;
                    case "family_spacing": return FamilySpacing;
                    case "column_spacing": return ColumnSpacing;
                    default: return HeadingOffset;
                }
            }

            public void SetScaled(string key, double value)
            {
                switch (key)
                {
                    case "family_tag_offset": FamilyTagOffset = value; break;
                    case "type_tag_offset": TypeTagOffset = value; break;
                    case "family_spacing": FamilySpacing = value; break;
                    case "column_spacing": ColumnSpacing = value; break;
                    default: HeadingOffset = value; break;
                }
            }

            /// <summary>Moves every scaled distance from one view scale to another. A hand edit survives and the round trip is exact.</summary>
            public void Rescale(double oldScale, double newScale)
            {
                double oldF = oldScale / 100.0, newF = newScale / 100.0;
                if (oldF <= 0 || newF <= 0) return;
                foreach (string key in ScaledKeys) SetScaled(key, GetScaled(key) / oldF * newF);
            }

            /// <summary>Defaults with every distance at the given view scale.</summary>
            public static Settings ScaledDefaults(double scale)
            {
                var s = new Settings();
                s.Rescale(100.0, scale);
                return s;
            }
        }

        /// <summary>Tidy number for a text box: 1000.0 gives "1000", 12.5 gives "12.5".</summary>
        public static string FmtNum(double v)
        {
            if (Math.Abs(v - Math.Round(v)) < 1e-6) return ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
            string text = v.ToString("0.000", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
            return text;
        }

        /// <summary>Blank or rubbish gives the fallback; anything under the minimum is raised to it.</summary>
        public static double ToFloat(string text, double fallback, double minimum = 1.0)
        {
            double v;
            if (!double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)
                && !double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out v)) return fallback;
            if (double.IsNaN(v) || double.IsInfinity(v)) return fallback;
            return Math.Max(v, minimum);
        }

        /// <summary>The scale list: the standard steps plus the view's own scale when it is not one of them, largest first.</summary>
        public static List<double> ScaleChoices(double viewScale)
        {
            var values = new List<double>(ScaleSteps);
            bool found = false;
            foreach (double v in values) if (Math.Abs(viewScale - v) < 1e-6) found = true;
            if (viewScale > 0 && !found) values.Add(viewScale);
            values.Sort((a, b) => b.CompareTo(a));
            return values;
        }

        public static string NextTheme(string mode)
        {
            int i = Array.IndexOf(ThemeModes, mode);
            return i < 0 ? ThemeModes[0] : ThemeModes[(i + 1) % ThemeModes.Length];
        }

        public static string ThemeLabel(string mode)
        {
            return mode == "dark" ? "Dark" : mode == "light" ? "Light" : "Auto";
        }

        public static string SettingsDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM");
        }

        public static string SettingsPath() { return Path.Combine(SettingsDir(), ToolKey + ".txt"); }
        public static string ErrorPath() { return Path.Combine(SettingsDir(), "family_management_placer_error.txt"); }
        public static string DebugPath() { return Path.Combine(SettingsDir(), "family_management_placer_debug.txt"); }

        /// <summary>key=value lines to settings. Unknown keys and damaged lines are ignored one by one, never the whole file.</summary>
        public static Settings ParseSettings(string text, Settings into = null)
        {
            Settings s = into ?? new Settings();
            foreach (string raw in (text ?? "").Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.IndexOf('=') < 0) continue;
                int at = line.IndexOf('=');
                string key = line.Substring(0, at).Trim();
                string val = line.Substring(at + 1).Trim();
                try
                {
                    switch (key)
                    {
                        case "workset_name": s.WorksetName = val; break;
                        case "family_tag": s.FamilyTag = val; break;
                        case "type_tag": s.TypeTag = val; break;
                        case "heading_style": s.HeadingStyle = val; break;
                        case "do_tagging": s.DoTagging = IsTrue(val); break;
                        case "show_headings": s.ShowHeadings = IsTrue(val); break;
                        case "show_results": s.ShowResults = IsTrue(val); break;
                        case "keep_open": s.KeepOpen = IsTrue(val); break;
                        case "zero_elevation": s.ZeroElevation = IsTrue(val); break;
                        case "group_gap": s.GroupGap = ToFloat(val, s.GroupGap, 0.0); break;
                        case "theme": if (Array.IndexOf(ThemeModes, val) >= 0) s.Theme = val; break;
                    }
                }
                catch (Exception)
                {
                }
            }
            return s;
        }

        private static bool IsTrue(string v)
        {
            v = (v ?? "").Trim().ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }

        /// <summary>Only the remembered keys are written; the scaled distances always restart from the defaults.</summary>
        public static string FormatSettings(Settings s)
        {
            var sb = new StringBuilder();
            sb.Append("# RevoBIM | ").Append(ToolName).Append(" v").Append(Version).Append('\n');
            sb.Append("workset_name=").Append(Flat(s.WorksetName)).Append('\n');
            sb.Append("family_tag=").Append(Flat(s.FamilyTag)).Append('\n');
            sb.Append("type_tag=").Append(Flat(s.TypeTag)).Append('\n');
            sb.Append("do_tagging=").Append(s.DoTagging ? "1" : "0").Append('\n');
            sb.Append("show_headings=").Append(s.ShowHeadings ? "1" : "0").Append('\n');
            sb.Append("heading_style=").Append(Flat(s.HeadingStyle)).Append('\n');
            sb.Append("group_gap=").Append(FmtNum(s.GroupGap)).Append('\n');
            sb.Append("show_results=").Append(s.ShowResults ? "1" : "0").Append('\n');
            sb.Append("keep_open=").Append(s.KeepOpen ? "1" : "0").Append('\n');
            sb.Append("zero_elevation=").Append(s.ZeroElevation ? "1" : "0").Append('\n');
            sb.Append("theme=").Append(s.Theme).Append('\n');
            return sb.ToString();
        }

        private static string Flat(string v) { return (v ?? "").Replace('\n', ' ').Replace('\r', ' '); }

        public static Settings LoadSettings()
        {
            var s = new Settings();
            try
            {
                string path = SettingsPath();
                if (File.Exists(path)) ParseSettings(File.ReadAllText(path, new UTF8Encoding(false)), s);
            }
            catch (Exception)
            {
            }
            return s;
        }

        public static bool SaveSettings(Settings s)
        {
            try
            {
                Directory.CreateDirectory(SettingsDir());
                File.WriteAllText(SettingsPath(), FormatSettings(s), new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string BuildInfo()
        {
            try
            {
                Assembly assembly = typeof(FmpCore).Assembly;
                string path = assembly.Location, written = "", date = "", revit = "";
                try
                {
                    written = File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss");
                }
                catch (Exception)
                {
                }
                foreach (AssemblyMetadataAttribute meta in assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false))
                {
                    if (meta.Key == "BuildDate") date = meta.Value;
                    if (meta.Key == "RevitVersion") revit = meta.Value;
                }
                string info = assembly.GetName().Version == null ? "?" : assembly.GetName().Version.ToString(3);
                return "add-in " + info + " | built " + date + " | Revit " + revit + " build | " + path + " (written " + written + ")";
            }
            catch (Exception)
            {
                return "build info unavailable";
            }
        }

        // ---- palettes (both carry exactly the same keys) -------------------------------------------

        public static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "WindowBg", "#3C4454" }, { "Panel", "#343C4A" }, { "Sunken", "#2D3441" }, { "Input", "#2D3441" },
            { "HeadBar", "#222933" }, { "Strip", "#1B1F24" }, { "Line", "#515C6B" }, { "Edge", "#8790A0" },
            { "Hover", "#444E5E" }, { "BtnFill", "#465063" }, { "BtnFillHover", "#535E73" }, { "Thumb", "#5A6476" },
            { "Text", "#EEF0F4" }, { "Muted", "#A4AAB1" }, { "Blue", "#5AAEEB" }, { "BlueHover", "#7CC0F0" },
            { "Orange", "#F0912D" }, { "Green", "#4EC06D" }, { "GreenHover", "#6BD186" }, { "Red", "#D9534F" },
            { "Sel", "#3A7392" }, { "OnAccent", "#0E2233" },
        };

        public static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "WindowBg", "#E8ECF1" }, { "Panel", "#F4F6F9" }, { "Sunken", "#FFFFFF" }, { "Input", "#FFFFFF" },
            { "HeadBar", "#DCE1E8" }, { "Strip", "#CDD4DD" }, { "Line", "#C3CBD6" }, { "Edge", "#8A94A3" },
            { "Hover", "#E2E8F0" }, { "BtnFill", "#E4E9EF" }, { "BtnFillHover", "#D6DEE8" }, { "Thumb", "#B5BECB" },
            { "Text", "#1C2330" }, { "Muted", "#55606F" }, { "Blue", "#1B72BE" }, { "BlueHover", "#2A84D2" },
            { "Orange", "#B96A12" }, { "Green", "#2E8546" }, { "GreenHover", "#38A055" }, { "Red", "#B5342A" },
            { "Sel", "#CFE2F6" }, { "OnAccent", "#FFFFFF" },
        };

        public static Dictionary<string, string> Palette(string name) { return name == "light" ? Light : Dark; }

        // ---- family tree (Category, Family, Type) --------------------------------------------------

        public sealed class TypeNode
        {
            public string Name;
            public object SymbolId;           // ElementId, kept untyped so this file stays Revit-free
            public bool Checked;
            public object Row, Cb;
            public TypeNode(string name, object symbolId) { Name = string.IsNullOrEmpty(name) ? "<unnamed>" : name; SymbolId = symbolId; }
        }

        public sealed class FamilyNode
        {
            public string Name;
            public List<TypeNode> Types;
            public bool Expanded;
            public object Row, Cb, Glyph;
            public FamilyNode(string name, List<TypeNode> types) { Name = string.IsNullOrEmpty(name) ? "<unnamed>" : name; Types = types; }
            public bool? State() { return TriState(Types); }
            public void SetAll(bool value) { foreach (TypeNode t in Types) t.Checked = value; }
        }

        public sealed class CatNode
        {
            public string Name;
            public List<FamilyNode> Families;
            public bool Expanded;
            public object Row, Cb, Glyph;
            /// <summary>The Family Catalogue's discipline heading and System Families folder (FhvGroups.Classify), set by the harvest.</summary>
            public string Discipline = FcCore.NoDiscipline;
            public bool System;
            public CatNode(string name, List<FamilyNode> families) { Name = string.IsNullOrEmpty(name) ? "<unnamed>" : name; Families = families; }

            public List<TypeNode> AllTypes()
            {
                var all = new List<TypeNode>();
                foreach (FamilyNode f in Families) all.AddRange(f.Types);
                return all;
            }

            public bool? State() { return TriState(AllTypes()); }
            public void SetAll(bool value) { foreach (FamilyNode f in Families) f.SetAll(value); }
        }

        /// <summary>
        /// A discipline heading, or the System Families folder inside one: the Family Catalogue's tree (FcTree), so the two
        /// tools file a category in the same place. The folder holds the categories FhvGroups counts as system families.
        /// </summary>
        public sealed class GroupNode
        {
            public string Name, Discipline;
            public bool IsFolder;
            public bool Expanded = true;
            public List<CatNode> Cats = new List<CatNode>();
            public GroupNode Folder;
            public object Row, Cb, Glyph;

            public List<CatNode> AllCats()
            {
                var all = new List<CatNode>(Cats);
                if (Folder != null) all.AddRange(Folder.Cats);
                return all;
            }

            public List<TypeNode> AllTypes()
            {
                var all = new List<TypeNode>();
                foreach (CatNode c in AllCats()) all.AddRange(c.AllTypes());
                return all;
            }

            public bool? State() { return TriState(AllTypes()); }
            public void SetAll(bool value) { foreach (CatNode c in AllCats()) c.SetAll(value); }
        }

        /// <summary>
        /// The categories under their disciplines, in the catalogue's order (FcTree.DisciplineOrder, then by name), each
        /// discipline's own categories first and its System Families folder last, as the catalogue lists them.
        /// </summary>
        public static List<GroupNode> Organise(IEnumerable<CatNode> cats)
        {
            StringComparer cmp = StringComparer.OrdinalIgnoreCase;
            var groups = new List<GroupNode>();
            foreach (IGrouping<string, CatNode> d in cats.GroupBy(c => c.Discipline, cmp)
                                                        .OrderBy(g => FcTree.DisciplineRank(g.Key)).ThenBy(g => g.Key, cmp))
            {
                var g = new GroupNode { Name = d.Key, Discipline = d.Key };
                g.Cats.AddRange(d.Where(c => !c.System).OrderBy(c => c.Name, cmp));
                List<CatNode> system = d.Where(c => c.System).OrderBy(c => c.Name, cmp).ToList();
                if (system.Count > 0)
                {
                    g.Folder = new GroupNode { Name = PathRules.SystemFolder, Discipline = d.Key, IsFolder = true };
                    g.Folder.Cats.AddRange(system);
                }
                groups.Add(g);
            }
            return groups;
        }

        /// <summary>Every category in the order the tree shows them, which is also the order they are placed in.</summary>
        public static List<CatNode> Flatten(IEnumerable<GroupNode> groups)
        {
            var all = new List<CatNode>();
            foreach (GroupNode g in groups) all.AddRange(g.AllCats());
            return all;
        }

        /// <summary>True when every type is ticked, false when none is, null between (a WPF CheckBox shows the dash).</summary>
        public static bool? TriState(List<TypeNode> types)
        {
            int on = 0;
            foreach (TypeNode t in types) if (t.Checked) on++;
            if (on == 0) return false;
            if (on == types.Count) return true;
            return null;
        }

        public static bool Matches(string needle, CatNode cat, FamilyNode fam)
        {
            string n = (needle ?? "").Trim().ToLowerInvariant();
            if (n.Length == 0) return true;
            if (cat.Name.ToLowerInvariant().Contains(n) || fam.Name.ToLowerInvariant().Contains(n)) return true;
            foreach (TypeNode t in fam.Types) if (t.Name.ToLowerInvariant().Contains(n)) return true;
            return false;
        }

        public sealed class FamilyGroup
        {
            public string Name;
            public List<object> SymbolIds = new List<object>();
        }

        public sealed class CategoryGroup
        {
            public string Name;
            public List<FamilyGroup> Families = new List<FamilyGroup>();
        }

        /// <summary>The ticked types in display order.</summary>
        public static List<CategoryGroup> Selection(IEnumerable<CatNode> cats)
        {
            var groups = new List<CategoryGroup>();
            foreach (CatNode cat in cats)
            {
                var group = new CategoryGroup { Name = cat.Name };
                foreach (FamilyNode fam in cat.Families)
                {
                    var fg = new FamilyGroup { Name = fam.Name };
                    foreach (TypeNode t in fam.Types) if (t.Checked) fg.SymbolIds.Add(t.SymbolId);
                    if (fg.SymbolIds.Count > 0) group.Families.Add(fg);
                }
                if (group.Families.Count > 0) groups.Add(group);
            }
            return groups;
        }

        public static void SelectionCounts(List<CategoryGroup> groups, out int cats, out int fams, out int types)
        {
            cats = groups.Count;
            fams = 0;
            types = 0;
            foreach (CategoryGroup g in groups)
            {
                fams += g.Families.Count;
                foreach (FamilyGroup f in g.Families) types += f.SymbolIds.Count;
            }
        }

        // ---- layout --------------------------------------------------------------------------------

        /// <summary>
        /// Walks down one category column. A row is consumed only when Revit actually places the instance
        /// (Advance), so a refused type leaves no hole. Each new family after the first drops by the group gap,
        /// where the family tag above the group sits.
        /// </summary>
        public sealed class ColumnCursor
        {
            private readonly double vert, gap;
            private int row;
            private double drop;
            private int families;

            public ColumnCursor(double vertFt, double gapFt) { vert = vertFt; gap = gapFt; }

            public void BeginFamily()
            {
                if (families > 0) drop += gap;
                families++;
            }

            /// <summary>Vertical offset from the pick for the next instance, in feet.</summary>
            public double Offset() { return -(row * vert) - drop; }

            public void Advance() { row++; }
        }

        /// <summary>Everything the ExternalEvent needs, read off the window at Run.</summary>
        public sealed class PlacementRequest
        {
            public string ToolVersion = Version;
            public List<CategoryGroup> Groups = new List<CategoryGroup>();
            public string Kind;
            public double Scale = 100.0;
            public string WorksetName = "";
            public bool DoTagging = true;
            public bool ShowHeadings = true;
            public string HeadingStyle = "";
            public bool ShowResults;
            public bool KeepOpen;
            public bool ZeroElevation;
            public object FamilyTagId;
            public object TypeTagId;
            public double GroupGap = 100.0;
            public double FamilyTagOffset, TypeTagOffset, FamilySpacing, ColumnSpacing, HeadingOffset;
        }
    }

    /// <summary>The debug file: a section per window open (tool version, build, Revit, document), then compact "prefix:" lines.</summary>
    public static class FmpLog
    {
        private const long MaxBytes = 2L * 1024 * 1024;
        private static readonly object Gate = new object();
        private static bool started;

        public static void Begin(string revitVersion, string document)
        {
            lock (Gate)
            {
                started = true;
                bool restart = false;
                try
                {
                    string path = FmpCore.DebugPath();
                    restart = File.Exists(path) && new FileInfo(path).Length > MaxBytes;
                }
                catch (Exception)
                {
                }
                Append(restart,
                    "=== Family Management Placer " + FmpCore.Version + " (" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ") ===",
                    "build: " + FmpCore.BuildInfo(),
                    "revit: " + revitVersion + " | document: " + document);
            }
        }

        public static void Write(string line)
        {
            lock (Gate)
            {
                if (!started) return;
                Append(false, DateTime.Now.ToString("HH:mm:ss.fff") + " " + line);
            }
        }

        private static void Append(bool overwrite, params string[] lines)
        {
            try
            {
                Directory.CreateDirectory(FmpCore.SettingsDir());
                string text = string.Join("\r\n", lines) + "\r\n";
                if (overwrite) File.WriteAllText(FmpCore.DebugPath(), text, new UTF8Encoding(false));
                else File.AppendAllText(FmpCore.DebugPath(), text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}

