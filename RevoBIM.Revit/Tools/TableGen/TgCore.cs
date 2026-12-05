using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.TableGen
{
    /// <summary>
    /// One Excel range linked to one Revit view. Kept in the model (see <see cref="TgStore"/>), so anyone who opens the
    /// project with the tool sees the same links and can update them. No Revit types in here.
    /// </summary>
    public sealed class TgLink
    {
        public const string Drafting = "drafting", Legend = "legend", Schedule = "schedule";

        public string Id = Guid.NewGuid().ToString("N");
        /// <summary>UniqueId of the view the table is drawn in.</summary>
        public string ViewUid = "";
        public string ViewName = "";
        public string ViewType = Drafting;
        /// <summary>The workbook's full path as it was linked.</summary>
        public string Path = "";
        /// <summary>The same workbook relative to the model's folder; "" when they share no root.</summary>
        public string RelPath = "";
        public bool UseRelative;
        public string Sheet = "";
        /// <summary>used, print, name, table or custom (see <see cref="TgRange"/>).</summary>
        public string RangeKind = TgRange.Used;
        /// <summary>The defined name or Excel table, for those kinds.</summary>
        public string RangeName = "";
        /// <summary>The cells: typed for a custom range, as last read for the others.</summary>
        public string RangeRef = "";
        public bool AutoSync = true;
        /// <summary>Size of the drawn table against Excel's own print size, in percent.</summary>
        public int SizePct = 100;
        /// <summary>The workbook's modified time (UTC, round-trip text) when the view was last drawn from it.</summary>
        public string SyncedFileUtc = "";
        public string SyncedHash = "";
        public string SyncedAt = "";
        public string SyncedBy = "";

        /// <summary>Where the record sits in the model (an element id); runtime only.</summary>
        public long StorageId = -1;

        public string ViewTypeLabel
        {
            get { return ViewType == Legend ? "Legend" : ViewType == Schedule ? "Schedule" : "Drafting"; }
        }

        public string RangeLabel
        {
            get
            {
                switch (RangeKind)
                {
                    case TgRange.Used: return "Used range" + (RangeRef.Length > 0 ? " (" + RangeRef + ")" : "");
                    case TgRange.Print: return "Print area" + (RangeRef.Length > 0 ? " (" + RangeRef + ")" : "");
                    case TgRange.Table:
                    case TgRange.Name: return RangeName + (RangeRef.Length > 0 ? " (" + RangeRef + ")" : "");
                    default: return RangeRef;
                }
            }
        }

        public string ToText()
        {
            var pairs = new List<KeyValuePair<string, string>>
            {
                P("id", Id), P("view", ViewUid), P("view_name", ViewName), P("view_type", ViewType),
                P("path", Path), P("rel", RelPath), P("use_rel", UseRelative ? "1" : "0"),
                P("sheet", Sheet), P("range_kind", RangeKind), P("range_name", RangeName), P("range_ref", RangeRef),
                P("auto", AutoSync ? "1" : "0"), P("size", SizePct.ToString(CultureInfo.InvariantCulture)),
                P("synced_file", SyncedFileUtc), P("synced_hash", SyncedHash), P("synced_at", SyncedAt), P("synced_by", SyncedBy),
            };
            return string.Join("\n", pairs.Select(p => p.Key + "=" + Escape(p.Value)));
        }

        public static TgLink FromText(string text)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                d[line.Substring(0, eq).Trim()] = Unescape(line.Substring(eq + 1));
            }
            Func<string, string> get = k =>
            {
                string v;
                return d.TryGetValue(k, out v) ? v : "";
            };
            var link = new TgLink
            {
                ViewUid = get("view"), ViewName = get("view_name"), Path = get("path"), RelPath = get("rel"),
                UseRelative = get("use_rel") == "1", Sheet = get("sheet"), RangeName = get("range_name"), RangeRef = get("range_ref"),
                AutoSync = get("auto") != "0", SyncedFileUtc = get("synced_file"), SyncedHash = get("synced_hash"),
                SyncedAt = get("synced_at"), SyncedBy = get("synced_by"),
            };
            if (get("id").Length > 0) link.Id = get("id");
            string type = get("view_type");
            link.ViewType = type == Legend || type == Schedule ? type : Drafting;
            string kind = get("range_kind");
            link.RangeKind = kind == TgRange.Print || kind == TgRange.Name || kind == TgRange.Table || kind == TgRange.Custom ? kind : TgRange.Used;
            int size;
            link.SizePct = int.TryParse(get("size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out size) ? TgCore.ClampSize(size) : 100;
            return link;
        }

        public TgLink Copy()
        {
            TgLink c = FromText(ToText());
            c.StorageId = StorageId;
            return c;
        }

        /// <summary>Every stored value from another copy of this link (a copy that was worked on and then saved).</summary>
        public void TakeFrom(TgLink o)
        {
            Id = o.Id;
            ViewUid = o.ViewUid;
            ViewName = o.ViewName;
            ViewType = o.ViewType;
            Path = o.Path;
            RelPath = o.RelPath;
            UseRelative = o.UseRelative;
            Sheet = o.Sheet;
            RangeKind = o.RangeKind;
            RangeName = o.RangeName;
            RangeRef = o.RangeRef;
            AutoSync = o.AutoSync;
            SizePct = o.SizePct;
            SyncedFileUtc = o.SyncedFileUtc;
            SyncedHash = o.SyncedHash;
            SyncedAt = o.SyncedAt;
            SyncedBy = o.SyncedBy;
            StorageId = o.StorageId;
        }

        private static KeyValuePair<string, string> P(string k, string v)
        {
            return new KeyValuePair<string, string>(k, v ?? "");
        }

        private static string Escape(string text)
        {
            return (text ?? "").Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r");
        }

        private static string Unescape(string text)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    char n = text[++i];
                    sb.Append(n == 'n' ? '\n' : n == 'r' ? '\r' : n);
                }
                else sb.Append(text[i]);
            }
            return sb.ToString();
        }
    }

    /// <summary>What a look at the workbook found for one link.</summary>
    public sealed class TgCheck
    {
        public const string Ok = "ok", Changed = "changed", NoFile = "nofile", NoRange = "norange", NoView = "noview", Never = "never", Error = "error";

        public string State = Ok;
        public string Note = "";
        /// <summary>The file actually found (the stored path, or the relative / other-user fallback).</summary>
        public string ResolvedPath = "";
        public DateTime? FileUtc;
        /// <summary>The range as read; null when the modified time alone said nothing has changed.</summary>
        public TgTable Table;

        public static string Label(string state)
        {
            switch (state)
            {
                case Ok: return "Up to date";
                case Changed: return "Needs update";
                case NoFile: return "Excel file missing";
                case NoRange: return "Range missing";
                case NoView: return "View deleted";
                case Never: return "Not drawn yet";
                default: return "Error";
            }
        }
    }

    /// <summary>Table Gen's rules that need neither Revit nor WPF: paths, change detection, sizes.</summary>
    public static class TgCore
    {
        public const string Version = "1.2.0";
        public const string ToolName = "Table Gen";

        public static int ClampSize(int pct)
        {
            return Math.Max(25, Math.Min(400, pct));
        }

        public static string Stamp(DateTime utc)
        {
            return utc.ToString("o", CultureInfo.InvariantCulture);
        }

        public static string NowText()
        {
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        /// <summary>path relative to folder ("..\Schedules\Loads.xlsx"), or "" when they are on different drives or servers.</summary>
        public static string MakeRelative(string folder, string path)
        {
            try
            {
                if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(path)) return "";
                if (!string.Equals(Path.GetPathRoot(folder), Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase)) return "";
                string f = folder.TrimEnd('\\', '/') + "\\";
                var from = new Uri(f);
                var to = new Uri(path);
                string rel = Uri.UnescapeDataString(from.MakeRelativeUri(to).ToString()).Replace('/', '\\');
                return rel.Length == 0 || Path.IsPathRooted(rel) ? "" : rel;
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>
        /// The same file under this user's profile when the stored path is under somebody else's (C:\Users\anna\OneDrive -
        /// Firm\... linked by Anna, opened by Ben): the usual case for a OneDrive or SharePoint library synced to each PC.
        /// </summary>
        public static string ForThisUser(string path)
        {
            try
            {
                string mine = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string users = Path.GetDirectoryName(mine);
                if (string.IsNullOrEmpty(users) || string.IsNullOrEmpty(path)) return "";
                string prefix = users.TrimEnd('\\') + "\\";
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return "";
                int slash = path.IndexOf('\\', prefix.Length);
                if (slash < 0) return "";
                string swapped = mine.TrimEnd('\\') + path.Substring(slash);
                return string.Equals(swapped, path, StringComparison.OrdinalIgnoreCase) ? "" : swapped;
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>
        /// The workbook of a link on this PC: the form the link is set to first (relative to the model, or the full path),
        /// then the other, then the same path under this user's profile. "" when none exists.
        /// </summary>
        public static string ResolvePath(TgLink link, string modelDir)
        {
            var tries = new List<string>();
            string rel = "";
            try
            {
                if (link.RelPath.Length > 0 && !string.IsNullOrEmpty(modelDir)) rel = Path.GetFullPath(Path.Combine(modelDir, link.RelPath));
            }
            catch (Exception)
            {
            }
            if (link.UseRelative)
            {
                tries.Add(rel);
                tries.Add(link.Path);
            }
            else
            {
                tries.Add(link.Path);
                tries.Add(rel);
            }
            tries.Add(ForThisUser(link.Path));
            foreach (string t in tries)
            {
                try
                {
                    if (!string.IsNullOrEmpty(t) && File.Exists(t)) return t;
                }
                catch (Exception)
                {
                }
            }
            return "";
        }

        /// <summary>The path shown in the table: relative when the link is set to that and a relative path exists.</summary>
        public static string ShownPath(TgLink link)
        {
            return link.UseRelative && link.RelPath.Length > 0 ? link.RelPath : link.Path;
        }

        /// <summary>
        /// Has the workbook moved on since the view was drawn? The modified time is compared first; only when it differs
        /// is the range read and its fingerprint compared, so a workbook that was saved with this range untouched (or
        /// whose time a cloud sync changed) is still "Up to date".
        /// </summary>
        public static TgCheck Check(TgLink link, string modelDir, bool alwaysRead = false)
        {
            var check = new TgCheck();
            try
            {
                check.ResolvedPath = ResolvePath(link, modelDir);
                if (check.ResolvedPath.Length == 0)
                {
                    check.State = TgCheck.NoFile;
                    check.Note = "Not found: " + ShownPath(link);
                    return check;
                }
                check.FileUtc = File.GetLastWriteTimeUtc(check.ResolvedPath);
                bool sameTime = link.SyncedFileUtc.Length > 0 && link.SyncedFileUtc == Stamp(check.FileUtc.Value);
                if (sameTime && link.SyncedHash.Length > 0 && !alwaysRead) return check;

                try
                {
                    check.Table = TgBook.Load(check.ResolvedPath, link.Sheet, link.RangeKind, link.RangeName, link.RangeRef);
                }
                catch (TgException err)
                {
                    check.State = TgCheck.NoRange;
                    check.Note = err.Message;
                    return check;
                }
                if (link.SyncedHash.Length == 0)
                {
                    check.State = TgCheck.Never;
                    check.Note = "The view has not been drawn from the workbook yet.";
                }
                else if (check.Table.Hash != link.SyncedHash)
                {
                    check.State = TgCheck.Changed;
                    check.Note = "The workbook was saved " + check.FileUtc.Value.ToLocalTime().ToString("dd MMM yyyy HH:mm", CultureInfo.CurrentCulture) +
                                 " and this range has changed since the view was drawn.";
                }
                else if (!sameTime)
                {
                    check.Note = "The workbook was saved again, but this range is unchanged.";
                }
            }
            catch (Exception err)
            {
                check.State = TgCheck.Error;
                check.Note = err.Message;
            }
            return check;
        }

        public static string Plural(int n, string one, string many)
        {
            return n == 1 ? one : many;
        }
    }

    /// <summary>User settings, key=value text in %APPDATA%\RevoBIM\table_gen.txt.</summary>
    public static class TgSettings
    {
        private static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", "1" },
            { "theme", "follow" },
            // sync on open for this PC; each table also has its own Auto Sync tick, kept in the model
            { "autosync", "1" },
            { "last_folder", "" },
            { "view_type", TgLink.Drafting },
            { "size", "100" },
        };

        private static Dictionary<string, string> data;

        public static string Dir() { return RevoBuild.DataDir(); }
        public static string FilePath() { return Path.Combine(Dir(), "table_gen.txt"); }
        public static string ErrorPath() { return Path.Combine(Dir(), "table_gen_last_error.txt"); }
        public static string LogPath() { return Path.Combine(Dir(), "table_gen.log"); }

        public static void Load()
        {
            data = new Dictionary<string, string>(Defaults);
            try
            {
                if (!File.Exists(FilePath())) return;
                foreach (string raw in File.ReadAllLines(FilePath()))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    if (Defaults.ContainsKey(key)) data[key] = line.Substring(eq + 1).Trim();
                }
            }
            catch (Exception)
            {
            }
        }

        public static string Get(string key)
        {
            if (data == null) Load();
            string value;
            return data.TryGetValue(key, out value) ? value : "";
        }

        public static bool GetBool(string key)
        {
            string v = Get(key).Trim().ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }

        public static void Set(string key, string value)
        {
            if (data == null) Load();
            value = value ?? "";
            if (data.ContainsKey(key) && data[key] == value) return;
            data[key] = value;
            Save();
        }

        public static void SetBool(string key, bool value)
        {
            Set(key, value ? "1" : "0");
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir());
                var sb = new StringBuilder("# RevoBIM - Table Gen\n");
                foreach (string key in Defaults.Keys.OrderBy(k => k, StringComparer.Ordinal))
                    sb.Append(key).Append('=').Append(data.ContainsKey(key) ? data[key] : Defaults[key]).Append('\n');
                File.WriteAllText(FilePath(), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static string BuildInfo()
        {
            return "Table Gen " + TgCore.Version + " | " + RevoBuild.Info();
        }
    }

    /// <summary>The debug log (table_gen.log): each Revit session opens with the build line, then compact prefix: lines.</summary>
    public static class TgLog
    {
        private static bool started;

        public static void Write(string message)
        {
            try
            {
                Directory.CreateDirectory(TgSettings.Dir());
                var sb = new StringBuilder();
                if (!started)
                {
                    started = true;
                    File.WriteAllText(TgSettings.LogPath(), "", new UTF8Encoding(false));
                    sb.Append("==== ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(" ====\n")
                      .Append(TgSettings.BuildInfo()).Append('\n')
                      .Append("runtime: ").Append(System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription).Append('\n');
                }
                sb.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append("  ").Append(message).Append('\n');
                File.AppendAllText(TgSettings.LogPath(), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
