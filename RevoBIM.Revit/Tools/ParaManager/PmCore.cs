using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.ParaManager
{
    /// <summary>
    /// Pure rules for ParaManager (port of pm_core.py): settings, saved category groups, the parameter record, the plan,
    /// validation, sorting, the Excel round trip and the theme helpers. No WPF and no Revit in here.
    /// </summary>
    public static class PmCore
    {
        /// <summary>The tool's own version: the pyRevit 1.0.0 port.</summary>
        public const string Version = "1.0.1";

        public const string KindShared = "Shared Parameter";
        public const string KindProject = "Project Parameter";
        public const string KindAll = "All";
        public const string Instance = "Instance";
        public const string Type = "Type";

        public const string IllegalName = "\\:{}[]|;<>?`~";

        public const int SettingsVersion = 1;

        public static readonly string[] DefaultKeys = { "settings_version", "theme", "debug", "open_note", "width", "height", "last_sp_folder" };

        public static Dictionary<string, string> Defaults()
        {
            return new Dictionary<string, string>
            {
                { "settings_version", SettingsVersion.ToString() },
                { "theme", "follow" },
                { "debug", "1" },
                { "open_note", "" },
                { "width", "1290" },
                { "height", "640" },
                { "last_sp_folder", "" },
            };
        }

        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        public static string ToText(object value)
        {
            if (value == null || value is DBNull) return "";
            return value as string ?? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
        }

        public static string DataRoot()
        {
            return RevoBuild.DataDir();
        }

        public static string SettingsPath()
        {
            return Path.Combine(DataRoot(), "para_manager.txt");
        }

        public static string GroupsPath()
        {
            return Path.Combine(DataRoot(), "para_manager_category_groups.txt");
        }

        public static string DebugPath()
        {
            return Path.Combine(DataRoot(), "para_manager_debug.txt");
        }

        public static string ErrorPath()
        {
            return Path.Combine(DataRoot(), "para_manager_last_error.txt");
        }

        private static string Read(string path)
        {
            return File.ReadAllText(path, Encoding.UTF8);
        }

        public static void Write(string path, string text)
        {
            string folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(path, text, Utf8);
        }

        public static Dictionary<string, string> LoadSettings(string path)
        {
            Dictionary<string, string> output = Defaults();
            string[] lines;
            try
            {
                lines = Read(path).Replace("\r\n", "\n").Split('\n');
            }
            catch (Exception)
            {
                return output;
            }
            var stored = new Dictionary<string, string>();
            foreach (string line in lines)
            {
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                stored[line.Substring(0, eq).Trim()] = line.Substring(eq + 1);
            }
            foreach (string key in output.Keys.ToList())
                if (stored.ContainsKey(key)) output[key] = stored[key];
            // no migrations yet (MIGRATIONS is empty in pm_core)
            output["settings_version"] = SettingsVersion.ToString();
            return output;
        }

        public static void SaveSettings(string path, Dictionary<string, string> settings)
        {
            try
            {
                var keys = settings.Keys.ToList();
                keys.Sort(StringComparer.Ordinal);
                Write(path, string.Join("\n", keys.Select(k => k + "=" + settings[k])) + "\n");
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Appends to para_manager_debug.txt when Debug is ticked (settings null: always).</summary>
        public static void Log(string message, Dictionary<string, string> settings = null)
        {
            if (settings != null && Get(settings, "debug") != "1") return;
            try
            {
                string path = DebugPath();
                string folder = Path.GetDirectoryName(path);
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
                File.AppendAllText(path, ToText(message) + "\n", Utf8);
            }
            catch (Exception)
            {
            }
        }

        public static string Get(Dictionary<string, string> settings, string key, string fallback = "")
        {
            string value;
            return settings != null && settings.TryGetValue(key, out value) ? value : fallback;
        }

        public static string BuildInfo()
        {
            return "ParaManager " + Version + " | " + RevoBuild.Info();
        }

        // ---- saved category groups: one group a line, name then categories, tab separated

        public static Dictionary<string, List<string>> LoadCategoryGroups(string path)
        {
            var groups = new Dictionary<string, List<string>>();
            string[] lines;
            try
            {
                lines = Read(path).Replace("\r\n", "\n").Split('\n');
            }
            catch (Exception)
            {
                return groups;
            }
            foreach (string line in lines)
            {
                string[] parts = line.Split('\t');
                if (parts[0].Trim().Length > 0)
                    groups[parts[0].Trim()] = parts.Skip(1).Where(p => p.Length > 0).ToList();
            }
            return groups;
        }

        public static void SaveCategoryGroups(string path, Dictionary<string, List<string>> groups)
        {
            var lines = new List<string>();
            foreach (string name in groups.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                var row = new List<string> { name };
                row.AddRange(groups[name].OrderBy(c => c, StringComparer.Ordinal));
                lines.Add(string.Join("\t", row));
            }
            Write(path, string.Join("\n", lines) + "\n");
        }

        // ---- categories

        private static readonly KeyValuePair<string, string[]>[] DisciplineRules =
        {
            new KeyValuePair<string, string[]>("Infrastructure", new[] { "abutment", "approach slab", "bearing", "bridge", "pier", "expansion joint", "vibration" }),
            new KeyValuePair<string, string[]>("Mechanical", new[] { "air ", "duct", "hvac", "mechanical", "mep ancillary", "mep fabrication hanger", "zone" }),
            new KeyValuePair<string, string[]>("Piping", new[] { "pipe", "piping", "plumbing", "sprinkler" }),
            new KeyValuePair<string, string[]>("Electrical", new[] { "cable tray", "conduit", "communication", "data device", "electrical", "fire alarm", "lighting",
                                                                     "nurse call", "security", "switch system", "telephone", "wire", "panel schedule" }),
            new KeyValuePair<string, string[]>("Structure", new[] { "analytical link", "analytical node", "analytical opening", "analytical panel", "analytical surface",
                                                                    "analytical pipe", "structural", "rebar", "foundation", "fabric", "reinforcement" }),
            new KeyValuePair<string, string[]>("General", new[] { "alignment", "analytical member", "detail item", "generic", "grid", "level", "line", "mass",
                                                                  "project info", "rvt link", "scope box", "sheet", "view", "title block", "tag", "site",
                                                                  "revision", "schedule" }),
        };

        /// <summary>Revit does not expose the discipline column of its own dialogs, so it comes from the name.</summary>
        public static string CategoryDiscipline(string label)
        {
            string text = ToText(label).ToLowerInvariant() + " ";
            foreach (var rule in DisciplineRules)
                foreach (string word in rule.Value)
                    if (text.Contains(word)) return rule.Key;
            return "Architecture";
        }

        public static string JoinCategories(IEnumerable<string> cats)
        {
            return string.Join(", ", cats.OrderBy(c => c.ToLowerInvariant(), StringComparer.Ordinal));
        }

        /// <summary>ticked are added, cleared are removed, anything else stays as it was on that parameter.</summary>
        public static HashSet<string> ApplyCategoryChoice(IEnumerable<string> current, IEnumerable<string> ticked, IEnumerable<string> cleared)
        {
            var result = new HashSet<string>(current);
            result.ExceptWith(cleared);
            result.UnionWith(ticked);
            return result;
        }

        /// <summary>For the parameters being edited: (in every one, in only some).</summary>
        public static void SharedState(IList<HashSet<string>> sets, out HashSet<string> every, out HashSet<string> some)
        {
            every = new HashSet<string>();
            some = new HashSet<string>();
            if (sets.Count == 0) return;
            every.UnionWith(sets[0]);
            var any = new HashSet<string>(sets[0]);
            for (int i = 1; i < sets.Count; i++)
            {
                every.IntersectWith(sets[i]);
                any.UnionWith(sets[i]);
            }
            any.ExceptWith(every);
            some = any;
        }

        // ---- plan

        public sealed class Plan
        {
            public readonly List<Rec> Delete = new List<Rec>();
            public readonly List<Rec> Create = new List<Rec>();
            public readonly List<Rec> Modify = new List<Rec>();
            public int Total { get { return Delete.Count + Create.Count + Modify.Count; } }
        }

        public static Plan BuildPlan(IEnumerable<Rec> recs)
        {
            var plan = new Plan();
            foreach (Rec rec in recs)
            {
                string state = rec.State();
                if (state == "del") plan.Delete.Add(rec);
                else if (state == "new") plan.Create.Add(rec);
                else if (state == "mod") plan.Modify.Add(rec);
            }
            return plan;
        }

        public static List<string> ValidatePlan(IList<Rec> recs)
        {
            var errors = new List<string>();
            var names = new Dictionary<string, int>();
            foreach (Rec rec in recs)
            {
                if (rec.Deleted) continue;
                string key = ToText(rec.Name).Trim().ToLowerInvariant();
                int n;
                names.TryGetValue(key, out n);
                names[key] = n + 1;
            }
            foreach (Rec rec in recs)
            {
                string state = rec.State();
                if (state == "ok" || state == "del") continue;
                string label = string.IsNullOrEmpty(rec.Name) ? "(no name)" : rec.Name;
                if (state == "new")
                {
                    string bad = NameProblem(rec.Name);
                    int count;
                    if (bad.Length > 0) errors.Add(label + ": " + bad);
                    else if (names.TryGetValue(rec.Name.Trim().ToLowerInvariant(), out count) && count > 1)
                        errors.Add(label + ": that name is already in the list");
                    if (string.IsNullOrEmpty(rec.Ptype)) errors.Add(label + ": pick a type of parameter");
                }
                if (rec.Cats.Count == 0) errors.Add(label + ": needs at least one category");
            }
            return errors;
        }

        public static string NameProblem(string name)
        {
            string text = ToText(name);
            if (text.Trim().Length == 0) return "the name is empty";
            foreach (char ch in IllegalName)
                if (text.IndexOf(ch) >= 0) return "the name cannot contain " + ch;
            return "";
        }

        public static List<string> PlanLines(Plan plan)
        {
            var lines = new List<string>();
            if (plan.Create.Count > 0) lines.Add("Create " + plan.Create.Count + " parameter(s)");
            if (plan.Modify.Count > 0) lines.Add("Change " + plan.Modify.Count + " parameter(s)");
            int moved = plan.Modify.Count(r => r.Scope != r.OrigScope);
            if (moved > 0) lines.Add(moved + " switch between Instance and Type: values on elements can be lost");
            if (plan.Delete.Count > 0) lines.Add("DELETE " + plan.Delete.Count + " parameter(s): their values go from every element");
            return lines;
        }

        public static string StatusLine(IList<Rec> recs)
        {
            int create = 0, modify = 0, existing = 0;
            foreach (Rec rec in recs)
            {
                string state = rec.State();
                if (state == "new") create++;
                else if (state == "mod" || state == "del") modify++;
                if (!rec.IsNew) existing++;
            }
            return "Total number of parameters " + recs.Count + " | create " + create + " | modify " + modify + " | existing " + existing;
        }

        public static string NextFreeName(IEnumerable<string> taken, string stem = "Parameter")
        {
            var used = new HashSet<string>(taken.Select(t => ToText(t).ToLowerInvariant()));
            int number = 1;
            while (true)
            {
                string name = stem + " " + number.ToString("000");
                if (!used.Contains(name.ToLowerInvariant())) return name;
                number++;
            }
        }

        public static bool RecVisible(Rec rec, string kind, string search, bool showExisting)
        {
            if (!showExisting && !rec.IsNew) return false;
            if (kind != KindAll && rec.Kind != kind) return false;
            return WordsMatch(search, new[] { rec.Name, rec.Kind, rec.Ptype, rec.Group, rec.Scope, JoinCategories(rec.Cats) });
        }

        public static bool WordsMatch(string search, IEnumerable<object> fields)
        {
            string text = string.Join(" ", fields.Select(ToText)).ToLowerInvariant();
            foreach (string word in ToText(search).ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                if (!text.Contains(word)) return false;
            return true;
        }

        // ---- natural sort

        private static readonly Regex Digits = new Regex(@"(\d+)");

        /// <summary>Compares two values the way natural_key orders them: digit runs by number, text pieces ordinally.</summary>
        public static int NaturalCompare(string a, string b)
        {
            string[] x = Digits.Split(ToText(a).ToLowerInvariant());
            string[] y = Digits.Split(ToText(b).ToLowerInvariant());
            int n = Math.Min(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                int c = ComparePiece(x[i], y[i]);
                if (c != 0) return c;
            }
            return x.Length.CompareTo(y.Length);
        }

        private static bool IsDigits(string s)
        {
            if (s.Length == 0) return false;
            foreach (char ch in s)
                if (ch < '0' || ch > '9') return false;
            return true;
        }

        private static int ComparePiece(string a, string b)
        {
            bool da = IsDigits(a), db = IsDigits(b);
            if (da != db) return da ? -1 : 1;   // (0, n, '') sorts before (1, 0, text)
            if (da)
            {
                string ta = a.TrimStart('0'), tb = b.TrimStart('0');
                if (ta.Length != tb.Length) return ta.Length.CompareTo(tb.Length);
                return string.CompareOrdinal(ta, tb);
            }
            return string.CompareOrdinal(a, b);
        }

        public sealed class NaturalComparer : IComparer<string>
        {
            public static readonly NaturalComparer Instance = new NaturalComparer();

            public int Compare(string x, string y)
            {
                return NaturalCompare(x, y);
            }
        }

        /// <summary>{item index: rank}. New rows stay at the bottom whichever way the rest are sorted.</summary>
        public static Dictionary<int, int> SortRanks<T>(IList<T> items, Func<T, string> valueOf, bool descending, Func<T, bool> isNew)
        {
            IEnumerable<int> order = Enumerable.Range(0, items.Count);
            order = descending
                ? order.OrderByDescending(i => valueOf(items[i]), NaturalComparer.Instance)
                : order.OrderBy(i => valueOf(items[i]), NaturalComparer.Instance);
            List<int> sorted = order.ToList().OrderBy(i => isNew(items[i]) ? 1 : 0).ToList();
            var ranks = new Dictionary<int, int>();
            for (int rank = 0; rank < sorted.Count; rank++) ranks[sorted[rank]] = rank;
            return ranks;
        }

        public static string RenamePreview(string name, string find, string replace, string prefix, string suffix)
        {
            string output = ToText(name);
            if (!string.IsNullOrEmpty(find)) output = output.Replace(find, replace ?? "");
            return ToText(prefix) + output + ToText(suffix);
        }

        // ---- Excel round trip

        public static readonly string[] ExportHeadings =
            { "Parameter Name", "Parameter Kind", "Discipline", "Type of Parameter", "Group Under", "Instance/Type", "Categories" };

        public const string CatSeparator = "; ";

        public static List<List<string>> ExportRows(IEnumerable<Rec> recs)
        {
            var rows = new List<List<string>> { ExportHeadings.ToList() };
            foreach (Rec rec in recs)
            {
                if (rec.Deleted) continue;
                rows.Add(new List<string> { rec.Name, rec.Kind, rec.Disc, rec.Ptype, rec.Group, rec.Scope,
                                            string.Join(CatSeparator, rec.Cats.OrderBy(c => c, StringComparer.Ordinal)) });
            }
            return rows;
        }

        public sealed class ImportChange
        {
            public Rec Rec;
            public string Group, Scope;
            public HashSet<string> Cats;
        }

        /// <summary>Stage group, instance/type and categories by name.</summary>
        public static List<ImportChange> PlanImport(IList<List<string>> rows, IList<Rec> recs, ICollection<string> groups, ICollection<string> categories,
                                                    out List<string> notes)
        {
            notes = new List<string>();
            var changes = new List<ImportChange>();
            if (rows.Count == 0 || !rows[0].Take(7).Select(c => ToText(c).Trim()).SequenceEqual(ExportHeadings))
            {
                notes.Add("The first row does not match the ParaManager export headings.");
                return changes;
            }
            var byName = new Dictionary<string, Rec>();
            foreach (Rec r in recs)
                if (!r.Deleted) byName[r.Name] = r;
            var knownGroups = new HashSet<string>(groups);
            var knownCats = new HashSet<string>(categories);
            foreach (List<string> row in rows.Skip(1))
            {
                var cells = row.Concat(Enumerable.Repeat("", 7)).Take(7).Select(c => ToText(c).Trim()).ToList();
                if (cells[0].Length == 0) continue;
                Rec rec;
                if (!byName.TryGetValue(cells[0], out rec))
                {
                    notes.Add(cells[0] + ": not in this project, skipped");
                    continue;
                }
                string group = cells[4];
                if (!knownGroups.Contains(group))
                {
                    notes.Add(cells[0] + ": group \"" + group + "\" not recognised, left as it was");
                    group = rec.Group;
                }
                string scope = cells[5];
                if (scope != Instance && scope != Type)
                {
                    notes.Add(cells[0] + ": \"" + scope + "\" is not Instance or Type, left as it was");
                    scope = rec.Scope;
                }
                var cats = new HashSet<string>(cells[6].Split(';').Select(c => c.Trim()).Where(c => c.Length > 0));
                var unknown = cats.Where(c => !knownCats.Contains(c)).OrderBy(c => c, StringComparer.Ordinal).ToList();
                if (unknown.Count > 0)
                {
                    notes.Add(cells[0] + ": categories not recognised, ignored: " + string.Join(", ", unknown));
                    cats.ExceptWith(unknown);
                }
                if (cats.Count == 0)
                {
                    notes.Add(cells[0] + ": no usable categories, left as they were");
                    cats = new HashSet<string>(rec.Cats);
                }
                if (group != rec.Group || scope != rec.Scope || !cats.SetEquals(rec.Cats))
                    changes.Add(new ImportChange { Rec = rec, Group = group, Scope = scope, Cats = cats });
            }
            return changes;
        }

        // ---- theme

        public static string ResolveTheme(string setting, bool canvasDark)
        {
            if (setting == "dark") return "dark";
            if (setting == "light") return "light";
            return canvasDark ? "dark" : "light";
        }

        public static string NextTheme(string setting)
        {
            if (setting == "follow") return "dark";
            if (setting == "dark") return "light";
            return "follow";
        }

        public static string ThemeLabel(string setting)
        {
            if (setting == "dark") return "Dark";
            if (setting == "light") return "Light";
            return "Auto";
        }

        public static string ComposeLayout(string layout, string header, string title)
        {
            return layout.Replace("@@HEADER@@", header).Replace("@@TITLE@@", title);
        }

        public static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "WindowBg", "#3C4454" }, { "TitleBg", "#222933" }, { "FieldBg", "#2D3441" }, { "StripBg", "#1B1F24" },
            { "HeadBg", "#323C48" }, { "HoverBg", "#444E5E" }, { "SelBg", "#3A7392" }, { "Edge", "#515C6B" },
            { "Text", "#EEF0F4" }, { "Muted", "#A4AAB1" }, { "Blue", "#5AAEEB" }, { "Orange", "#E8912D" },
            { "Green", "#3FA75A" }, { "GreenHover", "#4EC06D" }, { "Red", "#D9534F" }, { "DisabledBg", "#59616F" },
            { "DisabledText", "#A4AAB1" }, { "NewRow", "#6E3B42" }, { "ModRow", "#5C4B30" }, { "DelRow", "#4A2B30" },
            { "OnAccent", "#FFFFFF" },
        };

        public static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "WindowBg", "#F1F1F2" }, { "TitleBg", "#E3E3E5" }, { "FieldBg", "#FFFFFF" }, { "StripBg", "#D9D9DC" },
            { "HeadBg", "#E9E9EB" }, { "HoverBg", "#DADDE2" }, { "SelBg", "#BBD8EE" }, { "Edge", "#B4B4B9" },
            { "Text", "#232326" }, { "Muted", "#66666B" }, { "Blue", "#1B72BE" }, { "Orange", "#B96A12" },
            { "Green", "#2E8546" }, { "GreenHover", "#37A055" }, { "Red", "#C23B37" }, { "DisabledBg", "#B3B3B7" },
            { "DisabledText", "#55555A" }, { "NewRow", "#FFD2D2" }, { "ModRow", "#FBE6C8" }, { "DelRow", "#E9C4C4" },
            { "OnAccent", "#FFFFFF" },
        };
    }

    /// <summary>One parameter row. source: "" in the model, "typed" new by hand, "file" from a shared file.</summary>
    public sealed class Rec
    {
        public int Rid;
        public string Name, Kind, Disc, Ptype, Group, Scope;
        public HashSet<string> Cats;
        public string Guid, Source, SpPath;
        /// <summary>The InternalDefinition for a parameter already in the model.</summary>
        public object Handle;
        public bool Tick;
        public bool Deleted;
        public readonly string OrigGroup, OrigScope;
        public readonly HashSet<string> OrigCats;

        public Rec(int rid, string name, string kind, string disc, string ptype, string group, string scope, IEnumerable<string> cats,
                   string guid = "", string source = "", string spPath = "", object handle = null)
        {
            Rid = rid;
            Name = name;
            Kind = kind;
            Disc = disc;
            Ptype = ptype;
            Group = group;
            Scope = scope;
            Cats = new HashSet<string>(cats);
            Guid = guid ?? "";
            Source = source ?? "";
            SpPath = spPath ?? "";
            Handle = handle;
            OrigGroup = group;
            OrigScope = scope;
            OrigCats = new HashSet<string>(Cats);
        }

        public bool IsNew { get { return Source != ""; } }
        public bool Free { get { return Source == "typed"; } }

        public string State()
        {
            if (Deleted) return "del";
            if (IsNew) return "new";
            return Changed() ? "mod" : "ok";
        }

        public bool Changed()
        {
            return Group != OrigGroup || Scope != OrigScope || !Cats.SetEquals(OrigCats);
        }

        public bool NeedsRebind()
        {
            return Scope != OrigScope || !Cats.SetEquals(OrigCats);
        }

        /// <summary>The value of a column by its table name.</summary>
        public string Field(string name)
        {
            switch (name)
            {
                case "name": return Name;
                case "kind": return Kind;
                case "disc": return Disc;
                case "ptype": return Ptype;
                case "group": return Group;
                case "scope": return Scope;
                case "cats": return PmCore.JoinCategories(Cats);
                default: return "";
            }
        }

        public void SetField(string name, string value)
        {
            switch (name)
            {
                case "name": Name = value; break;
                case "disc": Disc = value; break;
                case "ptype": Ptype = value; break;
                case "group": Group = value; break;
                case "scope": Scope = value; break;
            }
        }
    }
}
