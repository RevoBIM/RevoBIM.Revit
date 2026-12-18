using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RevoBIM.Tools.DataLink
{
    /// <summary>
    /// Data Link (new RevoBIM tool, no pyRevit original; after Ideate BIMLink and DiRoots SheetLink, built on Excel for
    /// Revit; called Schedule Exporter before 2.0.0): push schedules (per element, per type or both), any categories'
    /// elements with the parameters picked, or project data (sheets, views, levels, materials, revisions...) to one Excel
    /// workbook, and pull the edited workbook back. Version, settings and the debug log. No Revit in this file.
    /// </summary>
    public static class DlCore
    {
        public const string Version = "2.4.0";
        public const string ToolName = "Data Link";
        public const string MapSheet = "_RevoBIM map";
        public const string InfoSheet = "RevoBIM";
        public const string KeyHeader = "Revit ID";
        public const string RowHeader = "#";

        public static string Dir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM");
        }

        public static string SettingsPath() { return Path.Combine(Dir(), "data_link_settings.txt"); }
        public static string LogPath() { return Path.Combine(Dir(), "logs", "data_link.txt"); }

        private static Dictionary<string, string> settings;

        public static Dictionary<string, string> Defaults()
        {
            return new Dictionary<string, string>
            {
                { "theme", "follow" },
                { "tab", "schedules" },
                { "scope", "model" },
                { "out_instance", "1" },
                { "out_type", "0" },
                { "preview", "instance" },
                { "ro_cols", "0" },
                { "kinds", "" },
                { "open_after", "1" },
                { "export_dir", "" },
                { "export_file", "" },
                { "debug", "1" },
                { "schedules", "" },
                { "categories", "" },
                { "params", "" },
                { "folder", "" },
            };
        }

        public static string Get(string key)
        {
            Load();
            string v;
            return settings.TryGetValue(key, out v) ? v ?? "" : "";
        }

        public static void Set(string key, string value, bool save = true)
        {
            Load();
            settings[key] = (value ?? "").Replace("\r", " ").Replace("\n", " ");
            if (save) Save();
        }

        private static void Load()
        {
            if (settings != null) return;
            settings = Defaults();
            try
            {
                // settings kept by Schedule Exporter (the tool's name before 2.0.0) are carried over once
                string path = SettingsPath();
                if (!File.Exists(path)) path = Path.Combine(Dir(), "schedule_exporter_settings.txt");
                if (!File.Exists(path)) return;
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int eq = raw.IndexOf('=');
                    if (eq <= 0 || raw.TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
                    settings[raw.Substring(0, eq).Trim()] = raw.Substring(eq + 1).Trim();
                }
                string old;
                if (settings.TryGetValue("by_type", out old))
                {
                    // "One row per type" became the Instance sheet / Type sheet pair
                    if (old == "1") { settings["out_instance"] = "0"; settings["out_type"] = "1"; }
                    settings.Remove("by_type");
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
                Directory.CreateDirectory(Dir());
                File.WriteAllLines(SettingsPath(), settings.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value),
                                   new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>A list kept in one setting, separated by a character that cannot appear in a Revit name.</summary>
        public static List<string> GetList(string key)
        {
            return Get(key).Split('\u001F').Where(s => s.Length > 0).ToList();
        }

        public static void SetList(string key, IEnumerable<string> values)
        {
            Set(key, string.Join("\u001F", values));
        }

        private static readonly List<string> logLines = new List<string>();

        /// <summary>The add-in build, for the first line of the log, so a pasted log says which build ran.</summary>
        public static string BuildInfo()
        {
            try
            {
                var asm = typeof(DlCore).Assembly;
                string path = asm.Location;
                return "Data Link v" + Version + ", add-in " + asm.GetName().Version + ", DLL " + path + " (" +
                       File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + ")";
            }
            catch (Exception)
            {
                return "Data Link v" + Version;
            }
        }

        /// <summary>Starts a fresh log for this run.</summary>
        public static void StartLog(string header)
        {
            logLines.Clear();
            logLines.Add(BuildInfo());
            logLines.Add(header);
            Flush();
        }

        public static void Log(string text)
        {
            logLines.Add(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + text);
            if (Get("debug") == "1") Flush();
        }

        private static void Flush()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath()));
                File.WriteAllLines(LogPath(), logLines, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>One column of an exported table. Key says where the value lives: "I:&lt;param id&gt;" on the element,
    /// "T:&lt;param id&gt;" on its type, "X:&lt;name&gt;" for information columns that are never imported.</summary>
    public sealed class DlColumn
    {
        public string Heading = "";
        public string Key = "";
        public bool IsType;
        public bool Editable;
        public bool Calculated;
        /// <summary>A type column that some families hold on the element instead (a shared parameter each family sets its
        /// own way): each cell is coloured by where its own value sits.</summary>
        public bool Mixed;
        /// <summary>For a schedule's column: which of its visible fields it is (0 based); -1 for anything else.</summary>
        public int Field = -1;

        /// <summary>True for an information column ("X:" key): shown, never imported.</summary>
        public bool Info { get { return Key.StartsWith("X:", StringComparison.Ordinal); } }

        /// <summary>What the column is, as the row above the headings and the preview say it.</summary>
        public string Tag
        {
            get
            {
                if (Calculated) return "Calculated";
                if (Info) return "Info";
                return (Mixed ? "Type / Instance" : IsType ? "Type" : "Instance") + (Editable ? "" : " (read only)");
            }
        }
    }

    /// <summary>One row: an element (or a type, in one-row-per-type tables).</summary>
    public sealed class DlRow
    {
        public long Id;
        public readonly List<string> Values = new List<string>();
        public readonly List<bool> Editable = new List<bool>();
        /// <summary>False where the element has no such parameter (grey in Excel).</summary>
        public readonly List<bool> Present = new List<bool>();
        /// <summary>For a schedule's row: whether each cell's parameter sits on the element's type. A column is type or
        /// instance as a whole, but a family can carry the same shared parameter the other way. Empty: as the column.</summary>
        public readonly List<bool> OnType = new List<bool>();

        /// <summary>Whether cell i belongs to the type: the cell's own answer when it has one, else the column's.</summary>
        public bool CellOnType(int i, bool column)
        {
            return i < OnType.Count && (i >= Present.Count || Present[i]) ? OnType[i] : column;
        }
    }

    /// <summary>One sheet of the workbook: a schedule, or a category's elements.</summary>
    public sealed class DlTable
    {
        public string Name = "";
        /// <summary>" (instance)" or " (type)": ends the Excel sheet's name, so the two sheets of one schedule or category
        /// can be told apart. Empty for project data.</summary>
        public string Suffix = "";
        /// <summary>"schedule", "category" or "project".</summary>
        public string Source = "";
        /// <summary>"sheets", "rooms" or "spaces" when a row marked NEW in this table can create one; else empty.</summary>
        public string Kind = "";
        /// <summary>True for a one-row-per-type table (type parameters only).</summary>
        public bool ByType;
        /// <summary>Rows the source holds, when the table was cut short for the preview (0 = all are here).</summary>
        public int TotalRows;
        public string Note = "";
        public readonly List<DlColumn> Columns = new List<DlColumn>();
        public readonly List<DlRow> Rows = new List<DlRow>();
    }

    /// <summary>One change an import would make.</summary>
    public sealed class DlChange
    {
        // properties, not fields: the preview grid binds to them
        public string Sheet { get; set; } = "";
        public long Id { get; set; }
        public string Element { get; set; } = "";
        public string Column { get; set; } = "";
        public string Key { get; set; } = "";
        public string Old { get; set; } = "";
        public string New { get; set; } = "";
        /// <summary>After Apply: "written", or why Revit refused it.</summary>
        public string Error { get; set; }
        /// <summary>The row marked NEW this change belongs to (its element is made on Apply), or null for an element in the model.</summary>
        public DlNewRow Create;
    }

    /// <summary>A workbook row whose Revit ID is NEW: the element Apply creates before it writes the row's values.</summary>
    public sealed class DlNewRow
    {
        /// <summary>"sheets", "rooms" or "spaces".</summary>
        public string Kind = "";
        public string Sheet = "";
        /// <summary>Sheets: the title block asked for ("Family: Type"), empty for the project's usual one.</summary>
        public string TitleBlock = "";
        /// <summary>Rooms and spaces: the phase asked for, empty for the last phase.</summary>
        public string Phase = "";
        public bool Tried;
        public string Error;
        /// <summary>The element made (a Revit Element; an object here, as this file knows no Revit).</summary>
        public object Made;
    }

    /// <summary>What reading a workbook found, before anything is written.</summary>
    public sealed class DlImport
    {
        public readonly List<DlChange> Changes = new List<DlChange>();
        public readonly List<string> Notes = new List<string>();
        public readonly List<string> Errors = new List<string>();
        public int Sheets, Rows, Unchanged, ReadOnlyIgnored, UnmatchedRows, NewRows;
    }
}
