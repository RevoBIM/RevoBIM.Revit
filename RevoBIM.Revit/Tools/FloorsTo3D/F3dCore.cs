using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.FloorsTo3D
{
    /// <summary>
    /// Floors to 3D: a 3D view of each floor, from the plan views picked. This file holds the Revit-free parts: what the
    /// window shows, the settings, the names and the height of each section box. Heights are millimetres from the
    /// project's internal origin; offsets are signed as in Revit's view range (negative is below the level).
    /// </summary>
    public static class F3dCore
    {
        public const string ToolName = "Floors to 3D";
        public const string Version = "1.1.0";
        public const double MmPerFoot = 304.8;
        /// <summary>A section box thinner than this (mm) is taken as a mistake.</summary>
        public const double MinHeightMm = 10.0;

        /// <summary>A number typed in a box: a comma or a point for the decimals. Null when it is not a number.</summary>
        public static double? Number(string text)
        {
            double value;
            string s = (text ?? "").Trim().Replace(',', '.');
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return null;
            if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > 1e7) return null;
            return value;
        }

        public static string Mm(double value)
        {
            return Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);
        }

        /// <summary>An elevation as it goes in a name: +3.500, 0.000, -1.200 (metres).</summary>
        public static string Metres(double mm)
        {
            return (Math.Round(mm / 1000.0, 3)).ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture);
        }

        /// <summary>Revit refuses these characters in a view name.</summary>
        public static string CleanName(string name)
        {
            var text = new StringBuilder();
            foreach (char c in name ?? "")
                text.Append(char.IsControl(c) || "\\:{}[]|;<>?`~".IndexOf(c) >= 0 ? '-' : c);
            return text.ToString().Trim();
        }

        /// <summary>The name, or the name with the first free number after it.</summary>
        public static string FreeName(string name, ICollection<string> taken)
        {
            if (!taken.Contains(name)) return name;
            for (int i = 1; ; i++)
            {
                string next = name + " (" + i.ToString(CultureInfo.InvariantCulture) + ")";
                if (!taken.Contains(next)) return next;
            }
        }

        /// <summary>
        /// The next level at least <paramref name="gapMm"/> above (or below), so a structural or ceiling level just
        /// beside a floor's own is not taken for the next floor. Null when there is none. Levels are in height order.
        /// </summary>
        public static F3dLevel Next(IList<F3dLevel> levels, F3dLevel from, bool up, double gapMm)
        {
            double gap = Math.Max(gapMm, 1.0);
            return up
                ? levels.FirstOrDefault(l => l.Mm >= from.Mm + gap)
                : levels.LastOrDefault(l => l.Mm <= from.Mm - gap);
        }

        /// <summary>Fills in what the user has not changed by hand on each row, then says what each row will do.</summary>
        public static void Refresh(IList<F3dRow> rows, F3dProject project, F3dOptions o)
        {
            foreach (F3dRow row in rows.Where(r => !r.Done))
            {
                F3dLevel own = row.View.Level;
                if (!row.BottomEdited)
                {
                    F3dLevel below = o.BottomFrom == F3dOptions.Below ? Next(project.Levels, own, false, o.LevelGapMm) : null;
                    row.SetBottom(below ?? own, o.BottomMm);
                }
                if (!row.TopEdited)
                {
                    if (o.TopFrom == F3dOptions.Above)
                    {
                        F3dLevel above = Next(project.Levels, own, true, o.LevelGapMm);
                        row.SetTop(above ?? own, above != null ? o.TopMm : o.NoLevelAboveMm + o.TopMm);
                    }
                    else row.SetTop(own, o.TopMm);
                }
                if (!row.TemplateEdited) row.SetTemplate(o.Template ?? project.Templates.FirstOrDefault());
                if (!row.NameEdited) row.SetName(BaseName(row.View, o));
            }

            // two views of one floor would give one name twice: those also say which view they are from
            foreach (IGrouping<string, F3dRow> same in rows.Where(r => !r.Done && !r.NameEdited)
                                                           .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
                foreach (F3dRow row in same.Where(r => !string.Equals(r.View.Name, r.View.Level.Name, StringComparison.OrdinalIgnoreCase)).ToList())
                    if (o.NameBy != F3dOptions.ByView && o.NameBy != F3dOptions.ByLevelAndView)
                        row.SetName(CleanName(row.Name + (o.Separator.Length == 0 ? " " : o.Separator) + row.View.Name));

            var taken = new HashSet<string>(project.Names3D, StringComparer.OrdinalIgnoreCase);
            var here = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (F3dRow row in rows.Where(r => !r.Done)) Judge(row, taken, here, o);
        }

        private static string BaseName(F3dView view, F3dOptions o)
        {
            string level = view.Level.Name;
            string text;
            if (o.NameBy == F3dOptions.ByView) text = view.Name;
            else if (o.NameBy == F3dOptions.ByLevelAndElevation) text = level + " " + Metres(view.Level.ShownMm);
            else if (o.NameBy == F3dOptions.ByLevelAndView) text = level + (o.Separator.Length == 0 ? " " : o.Separator) + view.Name;
            else text = level;
            string prefix = (o.Prefix ?? "").Trim();
            return CleanName(prefix.Length == 0 ? text : prefix + o.Separator + text);
        }

        /// <summary>
        /// What Create will do with a row: its final name, or why it cannot be made. <paramref name="taken"/> is every
        /// name in use, <paramref name="here"/> those given to rows of this run (never updated by another row).
        /// </summary>
        private static void Judge(F3dRow row, HashSet<string> taken, HashSet<string> here, F3dOptions o)
        {
            row.Plan = F3dPlan.None;
            double? bottom = row.BottomLevel == null ? null : row.BottomLevel.Mm + Number(row.BottomText);
            double? top = row.TopLevel == null ? null : row.TopLevel.Mm + Number(row.TopText);
            string name = CleanName(row.Name);
            if (name.Length == 0) { row.Say("red", "Give it a name"); return; }
            if (bottom == null || top == null) { row.Say("red", "An offset is not a number"); return; }
            if (top.Value - bottom.Value < MinHeightMm) { row.Say("red", "The top is not above the bottom"); return; }
            row.BottomAtMm = bottom.Value;
            row.TopAtMm = top.Value;
            string height = Mm(top.Value - bottom.Value) + " mm high";
            if (!here.Contains(name) && taken.Contains(name))
            {
                if (o.IfExists == F3dOptions.Skip) { row.Say("orange", "Already there: skipped"); return; }
                if (o.IfExists == F3dOptions.Update)
                {
                    row.FinalName = name;
                    row.Plan = F3dPlan.Update;
                    here.Add(name);
                    row.Say("orange", "Updates the existing view, " + height);
                    return;
                }
            }
            row.FinalName = FreeName(name, taken);
            row.Plan = F3dPlan.Create;
            taken.Add(row.FinalName);
            here.Add(row.FinalName);
            if (row.FinalName == name) row.Say("", "New, " + height);
            else row.Say("orange", "Name in use: will be " + row.FinalName);
        }

        /// <summary>The view that best stands for a floor: a main floor plan, one named as its level, then the shortest name.</summary>
        public static F3dView BestOfFloor(IEnumerable<F3dView> views)
        {
            return views.OrderBy(v => v.Dependent ? 1 : 0)
                        .ThenBy(v => v.Kind == "Floor plan" ? 0 : v.Kind == "Structural plan" ? 1 : 2)
                        .ThenBy(v => string.Equals(v.Name, v.Level.Name, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                        .ThenBy(v => v.Name.Length).FirstOrDefault();
        }
    }

    /// <summary>
    /// The list on the left: the views in one run, or under the folders the Project Browser puts them in. Folders come before
    /// the views beside them; views keep level order. A folder object is reused, so it stays shut or open.
    /// </summary>
    public static class F3dTree
    {
        /// <param name="all">Open every folder, whatever the user shut (a search is on).</param>
        public static List<object> Build(IList<F3dView> views, bool grouped, IDictionary<string, F3dFolder> folders, bool all)
        {
            var items = new List<object>();
            if (grouped) Add(items, views, 0, "", folders, all);
            else
                foreach (F3dView view in views) { view.Depth = 0; items.Add(view); }
            return items;
        }

        private static void Add(List<object> items, IList<F3dView> views, int depth, string path, IDictionary<string, F3dFolder> folders, bool all)
        {
            foreach (IGrouping<string, F3dView> group in views.Where(v => v.Folders.Count > depth)
                                                              .GroupBy(v => v.Folders[depth]).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                string key = path + "\n" + group.Key;
                F3dFolder folder;
                if (!folders.TryGetValue(key, out folder)) folders.Add(key, folder = new F3dFolder { Name = group.Key, Depth = depth });
                folder.Views = group.ToList();
                folder.ShownOpen = all || folder.Open;
                items.Add(folder);
                if (folder.ShownOpen) Add(items, folder.Views, depth + 1, key, folders, all);
            }
            foreach (F3dView view in views.Where(v => v.Folders.Count <= depth)) { view.Depth = depth; items.Add(view); }
        }
    }

    public enum F3dPlan { None, Create, Update }

    public sealed class F3dLevel
    {
        public long Id;
        public string Name = "";
        /// <summary>Height from the internal origin, which is what a section box is measured in.</summary>
        public double Mm;
        /// <summary>The elevation Revit shows for the level (its type may measure from the survey point).</summary>
        public double ShownMm;
        /// <summary>Deleted from the project since the window opened.</summary>
        public bool Gone;

        public override string ToString() { return Name; }
    }

    public sealed class F3dTemplate
    {
        public long Id = -1;
        public string Name = "";

        public override string ToString() { return Name; }
    }

    /// <summary>What the project holds, read once as the window opens.</summary>
    public sealed class F3dProject
    {
        public string Title = "";
        /// <summary>Lowest first.</summary>
        public List<F3dLevel> Levels = new List<F3dLevel>();
        public List<F3dView> Views = new List<F3dView>();
        /// <summary>"No view template" first, then the project's 3D view templates.</summary>
        public List<F3dTemplate> Templates = new List<F3dTemplate>();
        public List<string> Names3D = new List<string>();
        /// <summary>The Project Browser's way of grouping views, by name; empty when it could not be read.</summary>
        public string BrowserName = "";
    }

    public abstract class F3dNotify : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Raise(params string[] names)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler == null) return;
            foreach (string name in names) handler(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>A line of the list on the left, set in by how deep it sits.</summary>
    public abstract class F3dItem : F3dNotify
    {
        private int depth;

        public int Depth
        {
            get { return depth; }
            set { if (depth != value) { depth = value; Raise("Indent"); } }
        }

        /// <summary>The line's margin, as XAML writes one.</summary>
        public string Indent { get { return (Depth * 14).ToString(CultureInfo.InvariantCulture) + ",3,4,3"; } }
    }

    /// <summary>A Project Browser folder in the list, with the listed views in it and in the folders under it.</summary>
    public sealed class F3dFolder : F3dItem
    {
        private bool shownOpen = true;

        /// <summary>What the user chose; <see cref="ShownOpen"/> is what the list shows (a search opens every folder).</summary>
        public bool Open = true;
        public List<F3dView> Views = new List<F3dView>();
        /// <summary>Ticks or unticks these views as one change.</summary>
        public Action<List<F3dView>, bool> Set;

        public string Name { get; set; }
        public string Count { get { int on = Views.Count(v => v.On); return on == 0 ? Views.Count.ToString(CultureInfo.InvariantCulture) : on + " of " + Views.Count; } }
        public string Chevron { get { return shownOpen ? "" : "shut"; } }

        public bool ShownOpen
        {
            get { return shownOpen; }
            set { if (shownOpen != value) { shownOpen = value; Raise("Chevron"); } }
        }

        /// <summary>Ticked when every view in it is. A click ticks them all, or unticks them when all are.</summary>
        public bool On
        {
            get { return Views.Count > 0 && Views.All(v => v.On); }
            set { if (Set != null) Set(Views, !On); }
        }

        public void Recount() { Raise("On", "Count"); }
    }

    /// <summary>A plan view in the list on the left.</summary>
    public sealed class F3dView : F3dItem
    {
        /// <summary>The Project Browser folders it sits in, outermost first.</summary>
        public List<string> Folders = new List<string>();
        public long Id;
        public F3dLevel Level;
        public bool Cropped, Dependent;
        public Action Toggled;
        private bool on;

        public string Name { get; set; }
        public string Kind { get; set; }
        public string Detail { get { return Level.Name + "  |  " + Kind + (Cropped ? "" : "  |  not cropped"); } }

        public bool On
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                Raise("On");
                if (Toggled != null) Toggled();
            }
        }
    }

    /// <summary>One 3D view to make. A value the user changes is kept; the rest follow the settings above the table.</summary>
    public sealed class F3dRow : F3dNotify
    {
        private string name = "", bottomText = "", topText = "", state = "", status = "";
        private F3dLevel bottomLevel, topLevel;
        private F3dTemplate template;

        public F3dRow(F3dView view, F3dProject project)
        {
            View = view;
            Levels = project.Levels;
            Templates = project.Templates;
        }

        public Action Changed;
        public F3dView View { get; private set; }
        public List<F3dLevel> Levels { get; private set; }
        public List<F3dTemplate> Templates { get; private set; }

        public bool NameEdited, BottomEdited, TopEdited, TemplateEdited;
        public string FinalName = "";
        public F3dPlan Plan;
        public double BottomAtMm, TopAtMm;
        /// <summary>The 3D view made from this row; 0 until then.</summary>
        public long MadeId;
        public bool Done { get { return MadeId != 0; } }
        public bool Open { get { return !Done; } }

        public string ViewText { get { return View.Name; } }
        public string Status { get { return status; } }

        public string Name
        {
            get { return name; }
            set { if (value != null && value != name) { name = value; NameEdited = true; Edited("Name"); } }
        }

        public F3dLevel BottomLevel
        {
            get { return bottomLevel; }
            set { if (value != null && value != bottomLevel) { bottomLevel = value; BottomEdited = true; Edited("BottomLevel"); } }
        }

        public string BottomText
        {
            get { return bottomText; }
            set { if (value != null && value != bottomText) { bottomText = value; BottomEdited = true; Edited("BottomText"); } }
        }

        public F3dLevel TopLevel
        {
            get { return topLevel; }
            set { if (value != null && value != topLevel) { topLevel = value; TopEdited = true; Edited("TopLevel"); } }
        }

        public string TopText
        {
            get { return topText; }
            set { if (value != null && value != topText) { topText = value; TopEdited = true; Edited("TopText"); } }
        }

        public F3dTemplate Template
        {
            get { return template; }
            set { if (value != null && value != template) { template = value; TemplateEdited = true; Edited("Template"); } }
        }

        /// <summary>The table's row style reads [state] and [tip].</summary>
        public string this[string key]
        {
            get { return key == "state" ? state : key == "tip" ? status : ""; }
        }

        public void SetName(string value) { name = value; Raise("Name"); }
        public void SetBottom(F3dLevel level, double mm) { bottomLevel = level; bottomText = F3dCore.Mm(mm); Raise("BottomLevel", "BottomText"); }
        public void SetTop(F3dLevel level, double mm) { topLevel = level; topText = F3dCore.Mm(mm); Raise("TopLevel", "TopText"); }
        public void SetTemplate(F3dTemplate value) { template = value; Raise("Template"); }

        public void Say(string newState, string text)
        {
            state = newState;
            status = text;
            Raise("Status", "Item[]", "Open");
        }

        public void Reset() { NameEdited = BottomEdited = TopEdited = TemplateEdited = false; }

        private void Edited(string property)
        {
            Raise(property);
            if (Changed != null) Changed();
        }
    }

    /// <summary>The settings above the table, as numbers.</summary>
    public sealed class F3dOptions
    {
        public const string Own = "own", Below = "below", Above = "above";
        public const string ByLevel = "level", ByLevelAndElevation = "level_elevation", ByLevelAndView = "level_view", ByView = "view";
        public const string Number = "number", Update = "update", Skip = "skip";
        public const string Crop = "crop", Model = "model";

        public string Prefix = "", Separator = " - ", NameBy = ByLevel, IfExists = Number, Extent = Crop;
        public string BottomFrom = Own, TopFrom = Above;
        public double BottomMm, TopMm, LevelGapMm, NoLevelAboveMm, MarginMm;
        public F3dTemplate Template;
    }

    /// <summary>The user's choices, kept in %APPDATA%\RevoBIM\floors_to_3d.txt.</summary>
    public static class F3dSettings
    {
        private const string FileName = "floors_to_3d.txt";

        private static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "theme", "follow" },
            { "prefix", "3D" },
            { "separator", " - " },
            { "name_by", F3dOptions.ByLevel },
            { "if_exists", F3dOptions.Number },
            { "extent", F3dOptions.Crop },
            { "margin_mm", "0" },
            { "bottom_from", F3dOptions.Own },
            { "bottom_mm", "-300" },
            { "top_from", F3dOptions.Above },
            { "top_mm", "-300" },
            { "level_gap_mm", "1500" },
            { "no_level_above_mm", "4000" },
            { "template", "" },
            { "group_by", "browser" },
        };

        private static Dictionary<string, string> values = new Dictionary<string, string>(Defaults);

        private static string FilePath { get { return Path.Combine(RevoBuild.DataDir(), FileName); } }

        public static void Load()
        {
            values = new Dictionary<string, string>(Defaults);
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0 && Defaults.ContainsKey(line.Substring(0, eq))) values[line.Substring(0, eq)] = line.Substring(eq + 1);
                }
            }
            catch (Exception)
            {
            }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllLines(FilePath, Defaults.Keys.Select(k => k + "=" + Get(k).Replace("\r", " ").Replace("\n", " ")), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static string Get(string key) { return values[key]; }
        public static string Default(string key) { return Defaults[key]; }
        public static void Set(string key, string value) { values[key] = value ?? ""; }
        public static string Describe() { return string.Join(", ", values.Select(p => p.Key + "=" + p.Value)); }
    }

    /// <summary>The run's log: for Copy debug, and written to %APPDATA%\RevoBIM\floors_to_3d_debug.txt as the window closes.</summary>
    public static class F3dLog
    {
        private static readonly List<string> Lines = new List<string>();

        public static void Start()
        {
            Lines.Clear();
            Lines.Add(F3dCore.ToolName + " v" + F3dCore.Version);
            Lines.Add(RevoBuild.Info());
        }

        public static void Add(string text) { Lines.Add(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text); }
        public static string Text() { return string.Join("\n", Lines); }

        public static void Write()
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(Path.Combine(RevoBuild.DataDir(), "floors_to_3d_debug.txt"), Text() + "\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
