using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.MepSystemManager
{
    /// <summary>One discipline tab's description (DOMAIN_INFO in msm_core).</summary>
    public sealed class MsmDomainInfo
    {
        public string Tab, Single, Plural, SystemWord, TypeWord, Export, SwapSource;
        public string[][] GroupOptions;
        public Dictionary<string, string> CheckLabels;
        public string[] Checks;
        public string[] Isolate;
    }

    /// <summary>A pipe, duct, cable tray or conduit as read from the model (a record in msm_model.read).</summary>
    public sealed class MsmRecord
    {
        public long Id;
        public string Kind = "";
        public string System = "";
        public long SystemId;
        public bool? HasSystem;
        public string SystemType = "";
        public string Classification = "";
        public string GroupParam = "";
        public string Ptype = "";
        public string SizeText = "";
        public double? SizeNum;
        public double? SizeMm;
        public double LengthFt;
        public int OpenEnds;
        public int Mismatch;
        public List<long> Fittings = new List<long>();
        public bool? SizeOk;
    }

    /// <summary>A table row: one combination of system / type / size on a discipline tab, or one system on the Workset Assigner.</summary>
    public sealed class MsmRow
    {
        public string Key = "";
        public string Group = "";
        public List<long> Ids = new List<long>();
        public Dictionary<string, int> Issues = new Dictionary<string, int>();
        public double LengthFt;
        public string System = "";
        public string Ptype = "";
        public string Size = "";
        public double SizeNum;
        public int Count;
        public string Length = "";
        public int SystemCount;
        public List<string> Systems = new List<string>();
        public List<long> FittingIds = new List<long>();
        public int Fittings;
        public int IssueCount;
        public string Check = "";
        public bool Flag;
        // the Workset Assigner
        public string Discipline = "";
        public string SystemType = "";
        public bool Mixed;
        public string Workset = "";
        public int Elements;
        public string NewWorkset = "";
        public bool Pend;
    }

    /// <summary>A system of the Workset Assigner: {key, discipline, type, name, ids, worksets: {id: n}}.</summary>
    public sealed class MsmWsSystem
    {
        public string Key, Discipline, Type, Name;
        public List<long> Ids = new List<long>();
        public Dictionary<int, int> Worksets = new Dictionary<int, int>();
    }

    /// <summary>
    /// A natural sort key (msm_core.natural_key): number runs (with a decimal part) sort as numbers, text case-blind,
    /// numbers before text at the same place, a shorter key first.
    /// </summary>
    public sealed class NatKey : IComparable<NatKey>
    {
        private static readonly Regex NumRun = new Regex(@"(\d+(?:\.\d+)?)");
        private readonly List<KeyValuePair<double, string>> parts = new List<KeyValuePair<double, string>>();
        private readonly List<bool> isNumber = new List<bool>();

        public NatKey(object value)
        {
            string text = value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture);
            string[] pieces = NumRun.Split(text);
            for (int i = 0; i < pieces.Length; i++)
            {
                if (i % 2 == 1)
                {
                    double n;
                    double.TryParse(pieces[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n);
                    parts.Add(new KeyValuePair<double, string>(n, ""));
                    isNumber.Add(true);
                }
                else if (pieces[i].Length > 0)
                {
                    parts.Add(new KeyValuePair<double, string>(0.0, pieces[i].ToLowerInvariant()));
                    isNumber.Add(false);
                }
            }
        }

        public int CompareTo(NatKey other)
        {
            int n = Math.Min(parts.Count, other.parts.Count);
            for (int i = 0; i < n; i++)
            {
                if (isNumber[i] != other.isNumber[i]) return isNumber[i] ? -1 : 1;
                int c = parts[i].Key.CompareTo(other.parts[i].Key);
                if (c != 0) return c;
                c = string.CompareOrdinal(parts[i].Value, other.parts[i].Value);
                if (c != 0) return c;
            }
            return parts.Count.CompareTo(other.parts.Count);
        }

        public static int Compare(object a, object b)
        {
            return new NatKey(a).CompareTo(new NatKey(b));
        }

        public static readonly IComparer<string> Comparer = Comparer<string>.Create((a, b) => Compare(a, b));
    }

    /// <summary>A sort_value tuple: (rank, number, natural key).</summary>
    public sealed class SortValue : IComparable<SortValue>
    {
        public int Rank;
        public double Number;
        public NatKey Text;

        public int CompareTo(SortValue other)
        {
            int c = Rank.CompareTo(other.Rank);
            if (c != 0) return c;
            c = Number.CompareTo(other.Number);
            if (c != 0) return c;
            if (Text == null && other.Text == null) return 0;
            if (Text == null) return -1;
            if (other.Text == null) return 1;
            return Text.CompareTo(other.Text);
        }
    }

    /// <summary>
    /// MEP System Manager: version, settings and every rule that decides a value (port of msm_core.py). Nothing in here
    /// touches Revit or WPF.
    /// </summary>
    public static partial class MsmCore
    {
        /// <summary>The tool's own version: the pyRevit 3.9.0 port.</summary>
        public const string Version = "3.9.3";
        public const string ToolName = "MEP System Manager";
        public const string SettingsName = "mep_system_manager.txt";
        public const string DebugName = "mep_system_manager_debug.txt";
        public const string ErrorName = "mep_system_manager_last_error.txt";
        public const string LegacySettingsName = "pipe_system_manager.txt";

        public const double MmPerFoot = 304.8;
        public const string Unassigned = "Unassigned";
        public const int SettingsVersion = 4;

        public static readonly string[] Domains = { "pipe", "duct", "cont", "ws" };
        public static readonly string[] Disciplines = { "pipe", "duct", "cont" };

        public static readonly Dictionary<string, MsmDomainInfo> DomainInfo = new Dictionary<string, MsmDomainInfo>
        {
            {
                "pipe", new MsmDomainInfo
                {
                    Tab = "Pipe System Manager", Single = "pipe", Plural = "pipes", SystemWord = "System No", TypeWord = "Pipe Type",
                    Export = "Pipe systems",
                    GroupOptions = new[] { new[] { "system_type", "System Type" }, new[] { "classification", "System Classification" }, new[] { "param", "A parameter..." } },
                    CheckLabels = new Dictionary<string, string>(),
                    Checks = new[] { "standards", "sizes", "open_ends", "mismatch", "no_system" },
                    SwapSource = "the new type's routing preferences",
                    Isolate = new[] { "OST_PipeCurves", "OST_PipeFitting", "OST_PipeAccessory", "OST_FlexPipeCurves", "OST_PipeInsulations" },
                }
            },
            {
                "duct", new MsmDomainInfo
                {
                    Tab = "Duct System Manager", Single = "duct", Plural = "ducts", SystemWord = "System No", TypeWord = "Duct Type",
                    Export = "Duct systems",
                    GroupOptions = new[] { new[] { "system_type", "System Type" }, new[] { "classification", "System Classification" }, new[] { "param", "A parameter..." } },
                    CheckLabels = new Dictionary<string, string>(),
                    Checks = new[] { "standards", "sizes", "open_ends", "mismatch", "no_system" },
                    SwapSource = "the new type's routing preferences",
                    Isolate = new[] { "OST_DuctCurves", "OST_DuctFitting", "OST_DuctAccessory", "OST_FlexDuctCurves", "OST_DuctInsulations", "OST_DuctLinings" },
                }
            },
            {
                "cont", new MsmDomainInfo
                {
                    Tab = "Containment System Manager", Single = "tray or conduit", Plural = "trays and conduits", SystemWord = "Run", TypeWord = "Type",
                    Export = "Containment",
                    GroupOptions = new[] { new[] { "system_type", "Service Type parameter" }, new[] { "param", "Custom parameter..." } },
                    CheckLabels = new Dictionary<string, string> { { "mismatch", "Fitting on another service" }, { "no_system", "No service type" } },
                    Checks = new[] { "standards", "open_ends", "mismatch", "no_system" },
                    SwapSource = "the matching fitting slot on the new type",
                    Isolate = new[] { "OST_CableTray", "OST_Conduit", "OST_CableTrayFitting", "OST_ConduitFitting" },
                }
            },
            {
                "ws", new MsmDomainInfo
                {
                    Tab = "Workset Assigner", Single = "element", Plural = "elements", SystemWord = "System", TypeWord = "System Type",
                    Export = "Worksets", GroupOptions = Array.Empty<string[]>(), CheckLabels = new Dictionary<string, string>(), Checks = Array.Empty<string>(),
                    SwapSource = "", Isolate = Array.Empty<string>(),
                }
            },
        };

        public static MsmDomainInfo Info(string domain)
        {
            MsmDomainInfo info;
            return domain != null && DomainInfo.TryGetValue(domain, out info) ? info : DomainInfo["pipe"];
        }

        public static string Noun(string domain, int count)
        {
            MsmDomainInfo info = Info(domain);
            return count == 1 ? info.Single : info.Plural;
        }

        // ============================================================ settings

        public static readonly Dictionary<string, string> SharedDefaults = new Dictionary<string, string>
        {
            { "settings_version", "4" },
            { "theme", "auto" },
            { "active_tab", "pipe" },
            { "isolate_what", "fittings" },
            { "isolate_zoom", "1" },
            { "isolate_section_box", "0" },
            { "section_margin_mm", "300" },
            { "isolate_select", "0" },
            { "last_view", "" },
            { "show_results", "issues" },
            { "debug", "0" },
            { "highlighted", "" },
            { "isolated_view", "" },
            { "lookup_linked", "0" },
            { "fitting_mode", "size_second" },
            { "accessory_params", "BGL_Diameter" },
            { "allow_disconnect", "0" },
            { "resize_whole_run", "1" },
            { "resize_mode", "partial" },
            { "resize_fittings", "1" },
            { "ws_grouping", "type" },
            { "ws_mixed_only", "0" },
            { "window_mode", "modeless" },
            { "export_dir", "" },
        };

        public static readonly Dictionary<string, string> DomainDefaults = new Dictionary<string, string>
        {
            { "group_by", "system_type" },
            { "group_param", "" },
            { "system_from", "" },
            { "split_system", "1" },
            { "split_type", "1" },
            { "split_size", "1" },
            { "scope", "project" },
            { "swap_fittings", "1" },
            { "keep_size", "1" },
            { "retain", "Comments|Mark" },
            { "expanded", "" },
            { "checks_on", "1" },
            { "standards", "" },
            { "check_standards", "1" },
            { "check_sizes", "1" },
            { "check_open_ends", "1" },
            { "check_mismatch", "1" },
            { "check_no_system", "1" },
            { "issues_only", "0" },
            { "multi_type_only", "0" },
            { "nest_systems", "0" },
        };

        private static readonly Dictionary<string, Dictionary<string, string>> DomainOverrides = new Dictionary<string, Dictionary<string, string>>
        {
            { "duct", new Dictionary<string, string> { { "nest_systems", "1" } } },
            { "pipe", new Dictionary<string, string> { { "nest_systems", "1" } } },
        };

        public static string FullKey(string domain, string key)
        {
            return domain + "." + key;
        }

        public static readonly Dictionary<string, string> Defaults = BuildDefaults();

        private static Dictionary<string, string> BuildDefaults()
        {
            var output = new Dictionary<string, string>(SharedDefaults);
            foreach (string domain in Domains)
                foreach (var pair in DomainDefaults)
                {
                    Dictionary<string, string> over;
                    string value = pair.Value;
                    if (DomainOverrides.TryGetValue(domain, out over) && over.ContainsKey(pair.Key)) value = over[pair.Key];
                    output[FullKey(domain, pair.Key)] = value;
                }
            return output;
        }

        private static readonly Dictionary<int, string[]> Migrations = new Dictionary<int, string[]>
        {
            { 3, new[] { "debug" } },
            { 4, new[] { "fitting_mode" } },
        };

        public static string SettingsDir()
        {
            return RevoBuild.DataDir();
        }

        public static string SettingsPath()
        {
            return Path.Combine(SettingsDir(), SettingsName);
        }

        public static Dictionary<string, string> ParseSettings(string text, bool legacy = false)
        {
            var values = new Dictionary<string, string>(Defaults);
            var found = new Dictionary<string, string>();
            foreach (string raw in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || line.IndexOf('=') < 0) continue;
                int eq = line.IndexOf('=');
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1);
                if (legacy && DomainDefaults.ContainsKey(key)) key = FullKey("pipe", key);
                if (Defaults.ContainsKey(key)) found[key] = value.Trim();
            }
            int version;
            string v;
            if (!found.TryGetValue("settings_version", out v) || !int.TryParse(v, out version)) version = 0;
            foreach (var pair in found) values[pair.Key] = pair.Value;
            foreach (int mig in Migrations.Keys.OrderBy(k => k))
                if (version < mig)
                    foreach (string key in Migrations[mig]) values[key] = Defaults[key];
            values["settings_version"] = SettingsVersion.ToString(CultureInfo.InvariantCulture);
            return values;
        }

        public static string FormatSettings(Dictionary<string, string> values)
        {
            var lines = new List<string> { "# RevoBIM " + ToolName + " settings" };
            foreach (string key in Defaults.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                string value;
                if (!values.TryGetValue(key, out value)) value = Defaults[key];
                lines.Add(key + "=" + (value ?? "").Replace("\r", " ").Replace("\n", " "));
            }
            return string.Join("\n", lines) + "\n";
        }

        public static Dictionary<string, string> LoadSettings()
        {
            string path = SettingsPath();
            string legacy = Path.Combine(SettingsDir(), LegacySettingsName);
            try
            {
                if (File.Exists(path)) return ParseSettings(File.ReadAllText(path, Encoding.UTF8));
                if (File.Exists(legacy)) return ParseSettings(File.ReadAllText(legacy, Encoding.UTF8), true);
            }
            catch (Exception)
            {
            }
            return new Dictionary<string, string>(Defaults);
        }

        public static bool SaveSettings(Dictionary<string, string> values)
        {
            try
            {
                string path = SettingsPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, FormatSettings(values), new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool ToBool(object value)
        {
            string text = (Convert.ToString(value, CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
            return text == "1" || text == "true" || text == "yes" || text == "on";
        }

        public static string FromBool(bool flag)
        {
            return flag ? "1" : "0";
        }

        public static List<string> SplitList(string value)
        {
            return (value ?? "").Split('|').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        }

        public static string JoinList(IEnumerable<string> items)
        {
            return string.Join("|", items.Select(i => (i ?? "").Replace("|", "/")));
        }

        public static double ToFloat(object value, double fallback)
        {
            double result;
            return double.TryParse((Convert.ToString(value, CultureInfo.InvariantCulture) ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture,
                                   out result) ? result : fallback;
        }

        // ============================================================ text helpers

        public static string Py(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>Nominal size text, in mm: 15, 22, 54, 12.5 - never 15.0.</summary>
        public static string FormatSize(double? mm)
        {
            if (mm == null) return "";
            double value = Math.Round(mm.Value, 1, MidpointRounding.ToEven);
            if (Math.Abs(value - Math.Round(value)) < 0.05)
                return ((long)Math.Round(value, MidpointRounding.ToEven)).ToString(CultureInfo.InvariantCulture);
            return value.ToString("0.0", CultureInfo.InvariantCulture);
        }

        public static double FeetToMm(double value)
        {
            return value * MmPerFoot;
        }

        public static double MmToFeet(double value)
        {
            return value / MmPerFoot;
        }

        // ============================================================ checks and standards

        public static readonly string[][] Checks =
        {
            new[] { "standards", "Type not allowed" }, new[] { "sizes", "Size not in routing" }, new[] { "open_ends", "Open end" },
            new[] { "mismatch", "Fitting on another system" }, new[] { "no_system", "No system" },
        };

        public static Dictionary<string, string> CheckLabels(string domain = null)
        {
            Dictionary<string, string> labels = Checks.ToDictionary(c => c[0], c => c[1]);
            if (!string.IsNullOrEmpty(domain))
                foreach (var pair in Info(domain).CheckLabels) labels[pair.Key] = pair.Value;
            return labels;
        }

        public static string[] ChecksFor(string domain)
        {
            return Info(domain).Checks;
        }

        public static readonly Dictionary<string, string> FieldTitlesBase = new Dictionary<string, string>
        {
            { "system", "System No" }, { "ptype", "Pipe Type" }, { "size", "Size (mm)" }, { "count", "Count" }, { "length", "Length (m)" },
            { "fittings", "Fittings" }, { "check", "Checks" },
        };

        public static Dictionary<string, string> FieldTitles(string domain = null)
        {
            var titles = new Dictionary<string, string>(FieldTitlesBase);
            if (!string.IsNullOrEmpty(domain))
            {
                MsmDomainInfo info = Info(domain);
                titles["system"] = info.SystemWord;
                titles["ptype"] = info.TypeWord;
            }
            return titles;
        }

        private const string StdEntry = ";;";
        private const string StdService = ">>";
        private const string StdType = "|";

        private static string StdClean(string text)
        {
            text = text ?? "";
            foreach (string sep in new[] { StdEntry, StdService, StdType }) text = text.Replace(sep, " ");
            return text.Trim();
        }

        public static string EncodeStandards(Dictionary<string, List<string>> standards)
        {
            var entries = new List<string>();
            foreach (string service in (standards ?? new Dictionary<string, List<string>>()).Keys.OrderBy(k => new NatKey(k)))
            {
                List<string> types = standards[service].Select(StdClean).Where(t => t.Length > 0).Distinct().OrderBy(t => new NatKey(t)).ToList();
                string name = StdClean(service);
                if (name.Length > 0 && types.Count > 0) entries.Add(name + StdService + string.Join(StdType, types));
            }
            return string.Join(StdEntry, entries);
        }

        public static Dictionary<string, List<string>> DecodeStandards(string text)
        {
            var output = new Dictionary<string, List<string>>();
            foreach (string entry in (text ?? "").Split(new[] { StdEntry }, StringSplitOptions.None))
            {
                int at = entry.IndexOf(StdService, StringComparison.Ordinal);
                if (at < 0) continue;
                string service = entry.Substring(0, at).Trim();
                List<string> allowed = entry.Substring(at + StdService.Length).Split('|').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
                if (service.Length > 0 && allowed.Count > 0) output[service] = allowed;
            }
            return output;
        }

        public static bool ChecksOn(MsmSettings settings)
        {
            return ToBool(settings.Get("checks_on", "1"));
        }

        public static HashSet<string> EnabledChecks(MsmSettings settings, string domain = null)
        {
            if (!ChecksOn(settings)) return new HashSet<string>();
            IEnumerable<string> names = !string.IsNullOrEmpty(domain) ? ChecksFor(domain) : Checks.Select(c => c[0]);
            return new HashSet<string>(names.Where(n => ToBool(settings.Get("check_" + n, "1"))));
        }

        public static List<string> AllowedTypes(Dictionary<string, List<string>> standards, string group)
        {
            List<string> list;
            return standards != null && group != null && standards.TryGetValue(group, out list) ? new List<string>(list) : new List<string>();
        }

        public static Dictionary<string, int> RecordIssues(MsmRecord record, string group, Dictionary<string, List<string>> standards, HashSet<string> checks)
        {
            checks = checks ?? new HashSet<string>();
            var output = new Dictionary<string, int>();
            if (checks.Contains("standards"))
            {
                List<string> allowed = AllowedTypes(standards, group);
                if (allowed.Count > 0 && !allowed.Contains(record.Ptype ?? "")) output["standards"] = 1;
            }
            if (checks.Contains("sizes") && record.SizeOk == false) output["sizes"] = 1;
            if (checks.Contains("open_ends") && record.OpenEnds > 0) output["open_ends"] = record.OpenEnds;
            if (checks.Contains("mismatch") && record.Mismatch > 0) output["mismatch"] = record.Mismatch;
            bool hasSystem = record.HasSystem ?? record.SystemId != 0;
            if (checks.Contains("no_system") && !hasSystem) output["no_system"] = 1;
            return output;
        }

        public static string CheckText(Dictionary<string, int> issues, Dictionary<string, string> labels = null)
        {
            var parts = new List<string>();
            labels = labels ?? CheckLabels();
            foreach (string[] check in Checks)
            {
                string label;
                if (!labels.TryGetValue(check[0], out label)) label = check[1];
                int count;
                if (issues == null || !issues.TryGetValue(check[0], out count)) count = 0;
                if (count == 1) parts.Add(label);
                else if (count > 1) parts.Add(label + " ×" + count);
            }
            return string.Join(" · ", parts);
        }

        public static string SuggestType(IList<MsmRow> rows, Dictionary<string, List<string>> standards, IEnumerable<string> available)
        {
            var groups = new HashSet<string>((rows ?? new List<MsmRow>()).Select(r => r.Group));
            if (groups.Count != 1) return null;
            var list = new List<string>(available ?? Array.Empty<string>());
            foreach (string name in AllowedTypes(standards, groups.First()))
                if (list.Contains(name)) return name;
            return null;
        }

        // ============================================================ export

        public sealed class ExportSummary
        {
            public string Service;
            public int Rows, Pipes, Systems, Fittings, Flagged;
            public double LengthM;
        }

        public static List<ExportSummary> ExportSummaryOf(IEnumerable<KeyValuePair<string, List<MsmRow>>> groups)
        {
            var output = new List<ExportSummary>();
            foreach (var pair in groups)
            {
                var systems = new HashSet<string>();
                var fittings = new HashSet<long>();
                foreach (MsmRow row in pair.Value)
                {
                    systems.UnionWith(row.Systems);
                    fittings.UnionWith(row.FittingIds);
                }
                double lengthFt = pair.Value.Sum(r => r.LengthFt);
                output.Add(new ExportSummary
                {
                    Service = pair.Key,
                    Rows = pair.Value.Count,
                    Pipes = pair.Value.Sum(r => r.Count),
                    LengthM = Math.Round(lengthFt * MmPerFoot / 1000.0, 1, MidpointRounding.ToEven),
                    Systems = systems.Count,
                    Fittings = fittings.Count,
                    Flagged = pair.Value.Count(r => r.Flag),
                });
            }
            return output;
        }

        public static string ExportFilename(string project, string label = "Pipe systems")
        {
            string name = (project ?? "").Trim();
            if (name.ToLowerInvariant().EndsWith(".rvt", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 4);
            name = Regex.Replace(name, "[\\\\/:*?\"<>|]+", " ").Trim();
            name = Regex.Replace(name, "\\s+", " ");
            if (name.Length == 0) name = "Project";
            return name + " - " + label + ".xlsx";
        }

        // ============================================================ grouping

        public static readonly string[] Fields = { "system", "ptype", "size", "count", "length", "fittings", "check" };
        public static readonly string[] NumericFields = { "size", "count", "length", "fittings", "elements" };
        public static readonly string[] WsFields = { "system", "workset", "elements", "new_workset" };
        public static readonly string[] WsFieldsFlat = { "system_type", "system", "workset", "elements", "new_workset" };

        public static readonly Dictionary<string, string> WsTitles = new Dictionary<string, string>
        {
            { "system", "System" }, { "workset", "Workset now" }, { "elements", "Elements" }, { "new_workset", "New workset" }, { "system_type", "System Type" },
        };

        public static readonly string[][] WsGroupings = { new[] { "type", "Discipline > system type > system" }, new[] { "discipline", "Discipline > system" } };
        public static readonly string[] SearchFields = Fields.Concat(new[] { "workset", "new_workset", "system_type" }).ToArray();

        public static string GroupLabel(MsmRecord record, string groupBy)
        {
            string value;
            if (groupBy == "classification") value = record.Classification;
            else if (groupBy == "param") value = record.GroupParam;
            else value = record.SystemType;
            value = (value ?? "").Trim();
            return value.Length > 0 ? value : Unassigned;
        }

        public static string SizeTextOf(MsmRecord record)
        {
            if (!string.IsNullOrEmpty(record.SizeText)) return record.SizeText;
            return FormatSize(record.SizeMm);
        }

        public static double? SizeNumOf(MsmRecord record)
        {
            return record.SizeNum ?? record.SizeMm;
        }

        public static string RectSizeText(double widthMm, double heightMm)
        {
            return FormatSize(widthMm) + "x" + FormatSize(heightMm);
        }

        public static string RoundSizeText(double diameterMm)
        {
            return "Ø" + FormatSize(diameterMm);
        }

        public static string RowKey(MsmRecord record, bool splitSystem, bool splitType, bool splitSize)
        {
            return string.Join("␟", new[]
            {
                splitSystem ? record.System ?? "" : "*",
                splitType ? record.Ptype ?? "" : "*",
                splitSize ? SizeTextOf(record) : "*",
            });
        }

        private static string Summarise(IEnumerable<string> values, string noun)
        {
            List<string> distinct = values.Where(v => !string.IsNullOrEmpty(v)).Distinct().OrderBy(v => new NatKey(v)).ToList();
            if (distinct.Count == 0) return "-";
            if (distinct.Count == 1) return distinct[0];
            return distinct.Count + " " + noun;
        }

        private sealed class Building
        {
            public MsmRow Row;
            public readonly List<string> SystemsSeen = new List<string>();
            public readonly List<string> Types = new List<string>();
            public readonly List<KeyValuePair<double?, string>> Sizes = new List<KeyValuePair<double?, string>>();
            public readonly HashSet<long> FittingSet = new HashSet<long>();
        }

        /// <summary>
        /// records -> {service type: [row, ...]}. A row is one combination of whichever of system / type / size the rows are
        /// split by, with the count of elements in it. Unticking a split merges rows and recounts.
        /// </summary>
        public static Dictionary<string, List<MsmRow>> BuildGroups(IEnumerable<MsmRecord> records, string groupBy = "system_type", bool splitSystem = true,
                                                                  bool splitType = true, bool splitSize = true,
                                                                  Dictionary<string, List<string>> standards = null, HashSet<string> checks = null,
                                                                  string domain = null)
        {
            var groups = new Dictionary<string, Dictionary<string, Building>>();
            var order = new Dictionary<string, List<string>>();
            foreach (MsmRecord record in records)
            {
                string group = GroupLabel(record, groupBy);
                string key = RowKey(record, splitSystem, splitType, splitSize);
                Dictionary<string, Building> rows;
                if (!groups.TryGetValue(group, out rows))
                {
                    groups[group] = rows = new Dictionary<string, Building>();
                    order[group] = new List<string>();
                }
                Building b;
                if (!rows.TryGetValue(key, out b))
                {
                    b = new Building { Row = new MsmRow { Key = group + "␞" + key, Group = group } };
                    rows[key] = b;
                    order[group].Add(key);
                }
                b.Row.Ids.Add(record.Id);
                b.SystemsSeen.Add(record.System ?? "");
                b.Types.Add(record.Ptype ?? "");
                b.Sizes.Add(new KeyValuePair<double?, string>(SizeNumOf(record), SizeTextOf(record)));
                b.FittingSet.UnionWith(record.Fittings ?? new List<long>());
                foreach (var issue in RecordIssues(record, group, standards, checks))
                {
                    int n;
                    b.Row.Issues.TryGetValue(issue.Key, out n);
                    b.Row.Issues[issue.Key] = n + issue.Value;
                }
                b.Row.LengthFt += record.LengthFt;
            }

            var output = new Dictionary<string, List<MsmRow>>();
            Dictionary<string, string> labels = CheckLabels(domain);
            foreach (var pair in groups)
            {
                var finished = new List<MsmRow>();
                foreach (string key in order[pair.Key])
                {
                    Building b = pair.Value[key];
                    MsmRow row = b.Row;
                    // a row can hold thousands of elements of a handful of sizes: the distinct (number, text) pairs are sorted, not every
                    // element's - identical pairs sort together, so the result is the same
                    var known = b.Sizes.Where(s => s.Key != null && !string.IsNullOrEmpty(s.Value)).Distinct().ToList();
                    var sizeTexts = new List<string>();
                    var seenTexts = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var s in known.OrderBy(s => s.Key.Value).ThenBy(s => new NatKey(s.Value)))
                        if (seenTexts.Add(s.Value)) sizeTexts.Add(s.Value);
                    row.System = Summarise(b.SystemsSeen, "systems");
                    row.Ptype = Summarise(b.Types, "types");
                    if (sizeTexts.Count == 1) row.Size = sizeTexts[0];
                    else if (sizeTexts.Count > 1) row.Size = sizeTexts[0] + "-" + sizeTexts[sizeTexts.Count - 1];
                    else row.Size = "-";
                    row.SizeNum = known.Count > 0 ? known.Min(s => s.Key.Value) : 0.0;
                    row.Count = row.Ids.Count;
                    row.Length = (row.LengthFt * MmPerFoot / 1000.0).ToString("0.0", CultureInfo.InvariantCulture);
                    var named = b.SystemsSeen.Where(s => s.Length > 0).Distinct().ToList();
                    row.SystemCount = named.Count;
                    row.Systems = named.OrderBy(s => new NatKey(s)).ToList();
                    row.FittingIds = b.FittingSet.OrderBy(f => f).ToList();
                    row.Fittings = row.FittingIds.Count;
                    row.IssueCount = row.Issues.Values.Sum();
                    row.Check = CheckText(row.Issues, labels);
                    row.Flag = row.IssueCount > 0;
                    finished.Add(row);
                }
                output[pair.Key] = SortRows(finished, new List<KeyValuePair<string, bool>>
                {
                    new KeyValuePair<string, bool>("system", false), new KeyValuePair<string, bool>("ptype", false),
                    new KeyValuePair<string, bool>("size", false),
                });
            }
            return output;
        }

        /// <summary>Natural order, with Unassigned always last.</summary>
        public static List<string> GroupOrder(IEnumerable<string> names)
        {
            var list = names.ToList();
            var named = list.Where(n => n != Unassigned).OrderBy(n => new NatKey(n)).ToList();
            if (list.Contains(Unassigned)) named.Add(Unassigned);
            return named;
        }

        // ============================================================ sorting and filtering

        public static string CellText(MsmRow row, string field)
        {
            switch (field)
            {
                case "system": return row.System ?? "";
                case "ptype": return row.Ptype ?? "";
                case "size": return row.Size ?? "";
                case "count": return row.Count.ToString(CultureInfo.InvariantCulture);
                case "length": return row.Length ?? "";
                case "fittings": return row.Fittings.ToString(CultureInfo.InvariantCulture);
                case "check": return row.Check ?? "";
                case "workset": return row.Workset ?? "";
                case "new_workset": return row.NewWorkset ?? "";
                case "system_type": return row.SystemType ?? "";
                case "elements": return row.Elements.ToString(CultureInfo.InvariantCulture);
                case "group": return row.Group ?? "";
                default: return "";
            }
        }

        public static SortValue SortValueOf(MsmRow row, string field)
        {
            switch (field)
            {
                case "size": return new SortValue { Rank = 0, Number = row.SizeNum, Text = new NatKey(row.Size) };
                case "count": return new SortValue { Rank = 0, Number = row.Count };
                case "length": return new SortValue { Rank = 0, Number = row.LengthFt };
                case "fittings": return new SortValue { Rank = 0, Number = row.Fittings };
                case "check": return new SortValue { Rank = 0, Number = row.IssueCount, Text = new NatKey(row.Check) };
                case "elements": return new SortValue { Rank = 0, Number = row.Count };
                default: return new SortValue { Rank = 1, Number = 0.0, Text = new NatKey(CellText(row, field)) };
            }
        }

        /// <summary>Multi-level sort, least significant level first, relying on a stable sort.</summary>
        public static List<MsmRow> SortRows(IEnumerable<MsmRow> rows, IList<KeyValuePair<string, bool>> sortStack)
        {
            List<MsmRow> ordered = rows.ToList();
            for (int level = sortStack.Count - 1; level >= 0; level--)
            {
                string field = sortStack[level].Key;
                ordered = sortStack[level].Value
                    ? ordered.OrderByDescending(r => SortValueOf(r, field)).ToList()
                    : ordered.OrderBy(r => SortValueOf(r, field)).ToList();
            }
            return ordered;
        }

        /// <summary>Click: one level on this field, flipping if it was already the only one. Shift-click: add a level, or flip that one.</summary>
        public static List<KeyValuePair<string, bool>> ToggleSort(IList<KeyValuePair<string, bool>> stack, string field, bool addLevel, int maxLevels = 6)
        {
            var list = stack.ToList();
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Key != field) continue;
                if (addLevel || list.Count == 1)
                {
                    list[i] = new KeyValuePair<string, bool>(field, !list[i].Value);
                    return list;
                }
                return new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(field, false) };
            }
            if (addLevel)
            {
                if (list.Count < maxLevels) list.Add(new KeyValuePair<string, bool>(field, false));
                return list;
            }
            return new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(field, false) };
        }

        public static bool KeywordMatch(string text, string keywords)
        {
            string[] words = (keywords ?? "").ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return true;
            string hay = (text ?? "").ToLowerInvariant();
            foreach (string w in words)
                if (!hay.Contains(w)) return false;
            return true;
        }

        public static bool RowPasses(MsmRow row, Dictionary<string, string> colKeywords, Dictionary<string, HashSet<string>> colTicks, string globalText = "",
                                     string exclude = null)
        {
            if (colKeywords != null)
                foreach (var pair in colKeywords)
                {
                    if (pair.Key == exclude) continue;
                    if (!KeywordMatch(CellText(row, pair.Key), pair.Value)) return false;
                }
            if (colTicks != null)
                foreach (var pair in colTicks)
                {
                    if (pair.Key == exclude || pair.Value == null) continue;
                    if (!pair.Value.Contains(CellText(row, pair.Key))) return false;
                }
            if (!string.IsNullOrEmpty(globalText))
            {
                string joined = string.Join(" ", SearchFields.Select(f => CellText(row, f)).Concat(new[] { row.Group ?? "" }));
                if (!KeywordMatch(joined, globalText)) return false;
            }
            return true;
        }

        public static List<MsmRow> FilterRows(IEnumerable<MsmRow> rows, Dictionary<string, string> colKeywords = null,
                                              Dictionary<string, HashSet<string>> colTicks = null, string globalText = "", string exclude = null)
        {
            return rows.Where(r => RowPasses(r, colKeywords, colTicks, globalText, exclude)).ToList();
        }

        /// <summary>What a column's tick list offers: the values the OTHER filters let through.</summary>
        public static List<string> TickValues(IEnumerable<MsmRow> rows, string field, Dictionary<string, string> colKeywords = null,
                                              Dictionary<string, HashSet<string>> colTicks = null, string globalText = "")
        {
            List<MsmRow> passing = FilterRows(rows, colKeywords, colTicks, globalText, field);
            return passing.Select(r => CellText(r, field)).Distinct().OrderBy(t => new NatKey(t)).ToList();
        }

        /// <summary>Everything ticked means no filter; nothing ticked shows nothing.</summary>
        public static HashSet<string> TicksToFilter(IEnumerable<string> allValues, IEnumerable<string> ticked)
        {
            var set = new HashSet<string>(ticked);
            if (allValues.All(set.Contains)) return null;
            return set;
        }

        public static List<long> SelectedIds(IEnumerable<MsmRow> rows)
        {
            var seen = new HashSet<long>();
            var output = new List<long>();
            foreach (MsmRow row in rows)
                foreach (long id in row.Ids)
                    if (seen.Add(id)) output.Add(id);
            return output;
        }

        // ============================================================ keeping the selection through a refresh

        public static string LayoutSignature(MsmSettings settings)
        {
            return string.Join("|", new[] { "group_by", "group_param", "system_from", "split_system", "split_type", "split_size", "ws_grouping" }
                                         .Select(k => settings.Get(k, "")));
        }

        public static List<MsmRow> RowsToReselect(IEnumerable<MsmRow> rows, IEnumerable<string> keys, IEnumerable<long> ids)
        {
            var keySet = new HashSet<string>(keys ?? Array.Empty<string>());
            var idSet = new HashSet<long>(ids ?? Array.Empty<long>());
            return rows.Where(r => keySet.Contains(r.Key) || r.Ids.Any(idSet.Contains)).ToList();
        }

        public static void LoosenFor(IList<MsmRow> rows, Dictionary<string, string> colKeywords, Dictionary<string, HashSet<string>> colTicks,
                                     string globalText, out Dictionary<string, string> keywords, out Dictionary<string, HashSet<string>> ticks,
                                     out List<string> loosened, out bool hides)
        {
            keywords = new Dictionary<string, string>(colKeywords ?? new Dictionary<string, string>());
            ticks = new Dictionary<string, HashSet<string>>();
            foreach (var pair in colTicks ?? new Dictionary<string, HashSet<string>>())
                ticks[pair.Key] = pair.Value == null ? null : new HashSet<string>(pair.Value);
            var loose = new HashSet<string>();
            foreach (MsmRow row in rows)
            {
                foreach (string field in keywords.Keys.ToList())
                {
                    string text = keywords[field];
                    if (!string.IsNullOrEmpty(text) && !KeywordMatch(CellText(row, field), text))
                    {
                        keywords[field] = "";
                        loose.Add(field);
                    }
                }
                foreach (var pair in ticks)
                {
                    if (pair.Value != null && !pair.Value.Contains(CellText(row, pair.Key)))
                    {
                        pair.Value.Add(CellText(row, pair.Key));
                        loose.Add(pair.Key);
                    }
                }
            }
            hides = false;
            if (!string.IsNullOrEmpty(globalText))
                foreach (MsmRow row in rows)
                    if (!RowPasses(row, null, null, globalText))
                    {
                        hides = true;
                        break;
                    }
            loosened = loose.OrderBy(f => f, StringComparer.Ordinal).ToList();
        }

        // ============================================================ 3D view choice

        public const string DefaultViewLabel = "<Default 3D view>";

        public static string Default3dName(string user, bool workshared)
        {
            if (workshared && !string.IsNullOrEmpty(user)) return "{3D - " + user + "}";
            return "{3D}";
        }

        public static string PickDefault3d(ICollection<string> viewNames, string user, bool workshared)
        {
            string preferred = Default3dName(user, workshared);
            if (viewNames.Contains(preferred)) return preferred;
            if (viewNames.Contains("{3D}")) return "{3D}";
            return null;
        }

        public static bool FitSectionBox(bool defaultView, MsmSettings settings)
        {
            if (defaultView) return true;
            return ToBool(settings.Get("isolate_section_box", "0"));
        }

        public static bool KeepForIsolate(bool isSelected, bool categoryOk, IEnumerable<object> elementSystems, ICollection<object> selectedSystems,
                                          bool touchesSelected)
        {
            if (isSelected) return true;
            if (!categoryOk) return false;
            var systems = new HashSet<object>((elementSystems ?? Array.Empty<object>()).Where(s => s != null && !(s is string && (string)s == "")));
            if (systems.Count > 0) return systems.Overlaps(selectedSystems ?? Array.Empty<object>());
            return touchesSelected;
        }

        public static long? NearestWithin(double[] point, IEnumerable<KeyValuePair<long, double[]>> candidates, double tolerance)
        {
            if (point == null) return null;
            long? best = null;
            double? bestD = null;
            foreach (var c in candidates)
            {
                if (c.Value == null) continue;
                double d = Math.Sqrt(Math.Pow(point[0] - c.Value[0], 2) + Math.Pow(point[1] - c.Value[1], 2) + Math.Pow(point[2] - c.Value[2], 2));
                if (d <= tolerance && (bestD == null || d < bestD))
                {
                    best = c.Key;
                    bestD = d;
                }
            }
            return best;
        }

        // ============================================================ changing type

        public static readonly Dictionary<string, string> PartToGroup = new Dictionary<string, string>
        {
            { "Elbow", "Elbows" }, { "Tee", "Junctions" }, { "TapPerpendicular", "Junctions" }, { "TapAdjustable", "Junctions" },
            { "SpudPerpendicular", "Junctions" }, { "SpudAdjustable", "Junctions" }, { "Wye", "Junctions" }, { "LateralTee", "Junctions" },
            { "Cross", "Crosses" }, { "LateralCross", "Crosses" }, { "Transition", "Transitions" }, { "Union", "Unions" }, { "Cap", "Caps" },
        };

        public static string RoutingGroupFor(string partType)
        {
            string group;
            return PartToGroup.TryGetValue((partType ?? "").Trim(), out group) ? group : null;
        }

        public static bool ValuesEqual(object a, object b, string storage = "String")
        {
            if (storage == "Double")
            {
                try
                {
                    return Math.Abs(Convert.ToDouble(a, CultureInfo.InvariantCulture) - Convert.ToDouble(b, CultureInfo.InvariantCulture)) < 1e-6;
                }
                catch (Exception)
                {
                    return Equals(a, b);
                }
            }
            if (storage == "String") return ((a as string) ?? "") == ((b as string) ?? "");
            return Equals(a, b);
        }

        /// <summary>snapshot / readback: {name: (storage, value)}. The names whose value moved when the type changed.</summary>
        public static List<string> PlanRestore(Dictionary<string, KeyValuePair<string, object>> snapshot, Dictionary<string, KeyValuePair<string, object>> readback)
        {
            var output = new List<string>();
            foreach (string name in snapshot.Keys.OrderBy(n => n, StringComparer.Ordinal))
            {
                KeyValuePair<string, object> before = snapshot[name];
                KeyValuePair<string, object> after;
                if (!readback.TryGetValue(name, out after))
                {
                    output.Add(name);
                    continue;
                }
                if (!ValuesEqual(before.Value, after.Value, before.Key)) output.Add(name);
            }
            return output;
        }

        public static bool FittingSwapAllowed(IEnumerable<long?> neighbourIds, ICollection<long> changingIds)
        {
            var neighbours = neighbourIds.Where(n => n != null).Select(n => n.Value).ToList();
            if (neighbours.Count == 0) return false;
            return neighbours.All(changingIds.Contains);
        }

        public static List<List<T>> Chunks<T>(IEnumerable<T> items, int size)
        {
            var list = items.ToList();
            var output = new List<List<T>>();
            for (int i = 0; i < list.Count; i += size) output.Add(list.Skip(i).Take(size).ToList());
            return output;
        }

        public static string ChangeSummary(int pipeCount, IList<string> systemNames, IList<string> fromTypes, string toType, IList<string> retain,
                                           bool keepSize, bool swapFittings, int fittingCount, string domain = "pipe")
        {
            var lines = new List<string>();
            MsmDomainInfo info = Info(domain);
            lines.Add("Change " + pipeCount + " " + Noun(domain, pipeCount) + " to:  " + toType);
            if (systemNames != null && systemNames.Count > 0)
            {
                var shown = systemNames.Take(12).ToList();
                int more = systemNames.Count - shown.Count;
                lines.Add((domain == "cont" ? "Runs" : "Systems") + ": " + string.Join(", ", shown) + (more > 0 ? " and " + more + " more" : ""));
            }
            if (fromTypes != null && fromTypes.Count > 0) lines.Add("Currently: " + string.Join(", ", fromTypes));
            lines.Add("");
            lines.Add("Keep each " + info.Single + "'s size: " + (keepSize ? "yes" : "no"));
            lines.Add(retain != null && retain.Count > 0 ? "Parameters retained: " + string.Join(", ", retain) : "Parameters retained: none ticked in Settings");
            lines.Add(swapFittings ? "Fittings swapped to " + info.SwapSource + ": up to " + fittingCount : "Fittings: left as they are");
            return string.Join("\n", lines);
        }

        public static bool SizesEqual(Dictionary<string, double> before, Dictionary<string, double> after, double tolerance = 1e-6)
        {
            before = before ?? new Dictionary<string, double>();
            after = after ?? new Dictionary<string, double>();
            if (!new HashSet<string>(before.Keys).SetEquals(after.Keys)) return false;
            foreach (var pair in before)
                if (Math.Abs(pair.Value - after[pair.Key]) > tolerance) return false;
            return true;
        }

        // ============================================================ containment: resizing runs

        public const string TrayWidth = "RBS_CABLETRAY_WIDTH_PARAM";
        public const string TrayHeight = "RBS_CABLETRAY_HEIGHT_PARAM";
        public const string ConduitDiameter = "RBS_CONDUIT_DIAMETER_PARAM";

        /// <summary>A size box: (mm or null, error text). Blank means leave it alone.</summary>
        public static double? ParseMm(string text, out string error)
        {
            error = "";
            text = (text ?? "").Trim().ToLowerInvariant().Replace("mm", "").Trim();
            if (text.Length == 0) return null;
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                error = "'" + text + "' is not a number";
                return null;
            }
            if (value <= 0)
            {
                error = "a size has to be more than 0";
                return null;
            }
            if (value > 5000)
            {
                error = FormatSize(value) + "mm is more than 5m - check the units";
                return null;
            }
            return value;
        }

        public sealed class ResizeElement
        {
            public long Id;
            public string Kind;
            public Dictionary<string, double> Size = new Dictionary<string, double>();
        }

        public static Dictionary<long, Dictionary<string, double>> ResizePlan(IEnumerable<ResizeElement> elements, double? width, double? height,
                                                                            double? diameter, out int unchanged, out int noInput)
        {
            var plan = new Dictionary<long, Dictionary<string, double>>();
            unchanged = 0;
            noInput = 0;
            foreach (ResizeElement element in elements)
            {
                var wanted = new Dictionary<string, double>();
                if (element.Kind == "tray")
                {
                    if (width != null) wanted[TrayWidth] = width.Value;
                    if (height != null) wanted[TrayHeight] = height.Value;
                }
                else if (element.Kind == "conduit" && diameter != null)
                {
                    wanted[ConduitDiameter] = diameter.Value;
                }
                if (wanted.Count == 0)
                {
                    noInput++;
                    continue;
                }
                var changes = new Dictionary<string, double>();
                foreach (var pair in wanted)
                {
                    double now;
                    if (!element.Size.TryGetValue(pair.Key, out now) || Math.Abs(now - pair.Value) > 0.01) changes[pair.Key] = pair.Value;
                }
                if (changes.Count > 0) plan[element.Id] = changes;
                else unchanged++;
            }
            return plan;
        }

        public static List<long> RunMembers(IList<MsmRecord> records, IEnumerable<long> ids, string groupBy = "system_type", string systemFrom = "")
        {
            if (!string.IsNullOrEmpty(systemFrom)) return null;
            var set = new HashSet<long>(ids);
            var wanted = new HashSet<string>();
            foreach (MsmRecord r in records)
                if (set.Contains(r.Id)) wanted.Add(r.Kind + "\u0001" + GroupLabel(r, groupBy) + "\u0001" + r.System);
            return records.Where(r => wanted.Contains(r.Kind + "\u0001" + GroupLabel(r, groupBy) + "\u0001" + r.System)).Select(r => r.Id).OrderBy(i => i).ToList();
        }

        public static string ResizeSummary(int runs, int trays, int conduits, double? width, double? height, double? diameter, bool wholeRun)
        {
            var lines = new List<string> { "Resize " + runs + " run" + (runs == 1 ? "" : "s") + (wholeRun ? " (whole runs)" : "") + ":" };
            if (trays > 0)
            {
                string size = (width != null && width != 0 ? FormatSize(width) : "(width as is)") + " x " + (height != null && height != 0 ? FormatSize(height) : "(height as is)");
                lines.Add((width != null && width != 0) || (height != null && height != 0)
                    ? "   " + trays + " cable tray" + (trays == 1 ? "" : "s") + " to " + size
                    : "   " + trays + " cable tray" + (trays == 1 ? "" : "s") + " - no tray size given, left as they are");
            }
            if (conduits > 0)
            {
                lines.Add(diameter != null && diameter != 0
                    ? "   " + conduits + " conduit" + (conduits == 1 ? "" : "s") + " to Ø" + FormatSize(diameter)
                    : "   " + conduits + " conduit" + (conduits == 1 ? "" : "s") + " - no diameter given, left as they are");
            }
            lines.Add("");
            lines.Add("Each run is resized on its own. If Revit reports an error, what it objects to is put back as it was and listed, and you can isolate " +
                      "it with the elements Revit named shown in red.");
            return string.Join("\n", lines);
        }

        // ============================================================ the red highlight

        public static string EncodeHighlight(long viewId, IEnumerable<long> ids)
        {
            var list = ids.Where(i => i != 0).ToList();
            if (viewId == 0 || list.Count == 0) return "";
            return viewId + ":" + string.Join("|", list);
        }

        public static void DecodeHighlight(string text, out long viewId, out List<long> ids)
        {
            viewId = 0;
            ids = new List<long>();
            text = text ?? "";
            int at = text.IndexOf(':');
            if (at < 0) return;
            long head;
            if (!long.TryParse(text.Substring(0, at), out head)) return;
            viewId = head;
            foreach (string part in text.Substring(at + 1).Split('|'))
            {
                long n;
                if (long.TryParse(part, out n)) ids.Add(n);
            }
        }

        // ============================================================ the debug table

        public const int DebugRowLimit = 2000;
        public const int DebugCellLimit = 400;
        public static readonly string[] DebugColumns = { "time", "tab", "action", "step", "element", "detail" };

        public static string MdCell(object value)
        {
            string text = value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture);
            text = text.Replace("\\", "\\\\").Replace("|", "\\|");
            text = text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "<br>");
            if (text.Length > DebugCellLimit) text = text.Substring(0, DebugCellLimit) + "... (cut)";
            return text;
        }

        public static void AddDebugRow(List<Dictionary<string, string>> rows, Dictionary<string, string> row, int limit = DebugRowLimit)
        {
            rows.Add(row);
            if (rows.Count > limit) rows.RemoveRange(0, rows.Count - limit);
        }

        public static string DebugTable(IEnumerable<KeyValuePair<string, string>> environment, IList<Dictionary<string, string>> rows)
        {
            var output = new List<string> { "### " + ToolName + " debug table - v" + Version, "" };
            output.Add("| Key | Value |");
            output.Add("| --- | --- |");
            foreach (var pair in environment) output.Add("| " + MdCell(pair.Key) + " | " + MdCell(pair.Value) + " |");
            output.Add("");
            output.Add("| # | " + string.Join(" | ", DebugColumns.Select(c => char.ToUpperInvariant(c[0]) + c.Substring(1))) + " |");
            output.Add(string.Concat(Enumerable.Repeat("| --- ", DebugColumns.Length + 1)) + "|");
            for (int i = 0; i < rows.Count; i++)
            {
                var cells = DebugColumns.Select(c =>
                {
                    string v;
                    return MdCell(rows[i].TryGetValue(c, out v) ? v : "");
                });
                output.Add("| " + (i + 1) + " | " + string.Join(" | ", cells) + " |");
            }
            if (rows.Count == 0) output.Add("| - | " + string.Join(" | ", Enumerable.Repeat("", DebugColumns.Length)) + " |");
            return string.Join("\n", output) + "\n";
        }

        // ============================================================ the Workset Assigner

        public static readonly Dictionary<string, string> DisciplineLabel = new Dictionary<string, string>
        {
            { "pipe", "Pipework" }, { "duct", "Ductwork" }, { "cont", "Containment" },
        };

        public static readonly string[] WsDisciplineOrder = { "cont", "pipe", "duct" };

        public static string WorksetSummary(Dictionary<string, int> counts)
        {
            var live = (counts ?? new Dictionary<string, int>()).Where(p => p.Value != 0).ToList();
            if (live.Count == 0) return "-";
            if (live.Count == 1) return live[0].Key;
            var ordered = live.OrderBy(p => -p.Value).ThenBy(p => new NatKey(p.Key));
            return "Mixed: " + string.Join(", ", ordered.Select(p => p.Key + " (" + p.Value + ")"));
        }

        public static string WsGroupLabel(string discipline, string systemType)
        {
            string label;
            if (!DisciplineLabel.TryGetValue(discipline ?? "", out label)) label = discipline;
            return label + " · " + (string.IsNullOrEmpty(systemType) ? Unassigned : systemType);
        }

        public static List<string> WsGroupOrder(IEnumerable<string> names)
        {
            var rank = new Dictionary<string, int>();
            for (int i = 0; i < WsDisciplineOrder.Length; i++) rank[DisciplineLabel[WsDisciplineOrder[i]]] = i;
            return names.OrderBy(n =>
            {
                string head = n.Split(new[] { " · " }, 2, StringSplitOptions.None)[0];
                int r;
                return rank.TryGetValue(head, out r) ? r : 9;
            }).ThenBy(n => new NatKey(n)).ToList();
        }

        public static Dictionary<string, List<MsmRow>> WorksetRows(IEnumerable<MsmWsSystem> systems, Dictionary<string, int> pending,
                                                                  Dictionary<int, string> names, out Dictionary<string, string> notes)
        {
            var groups = new Dictionary<string, List<MsmRow>>();
            var totals = new Dictionary<string, Dictionary<string, int>>();
            pending = pending ?? new Dictionary<string, int>();
            foreach (MsmWsSystem system in systems)
            {
                string label = WsGroupLabel(system.Discipline, system.Type);
                var counts = new Dictionary<string, int>();
                foreach (var w in system.Worksets)
                {
                    string name;
                    if (!names.TryGetValue(w.Key, out name)) name = "workset " + w.Key;
                    int n;
                    counts.TryGetValue(name, out n);
                    counts[name] = n + w.Value;
                    Dictionary<string, int> t;
                    if (!totals.TryGetValue(label, out t)) totals[label] = t = new Dictionary<string, int>();
                    t.TryGetValue(name, out n);
                    t[name] = n + w.Value;
                }
                int target;
                bool staged = pending.TryGetValue(system.Key, out target);
                int on = system.Worksets.Count(w => w.Value != 0);
                string targetName = "";
                if (staged && !names.TryGetValue(target, out targetName)) targetName = "";
                var row = new MsmRow
                {
                    Key = system.Key,
                    Group = label,
                    Discipline = system.Discipline,
                    SystemType = string.IsNullOrEmpty(system.Type) ? Unassigned : system.Type,
                    Mixed = on > 1,
                    System = string.IsNullOrEmpty(system.Name) ? "(unnamed)" : system.Name,
                    Workset = WorksetSummary(counts),
                    Elements = system.Ids.Count,
                    Count = system.Ids.Count,
                    Ids = new List<long>(system.Ids),
                    NewWorkset = staged ? targetName : "",
                    Pend = staged,
                    Flag = false,
                };
                List<MsmRow> list;
                if (!groups.TryGetValue(label, out list)) groups[label] = list = new List<MsmRow>();
                list.Add(row);
            }
            foreach (string label in groups.Keys.ToList()) groups[label] = groups[label].OrderBy(r => new NatKey(r.System)).ToList();
            notes = new Dictionary<string, string>();
            foreach (string label in groups.Keys)
            {
                Dictionary<string, int> t;
                notes[label] = WorksetSummary(totals.TryGetValue(label, out t) ? t : null);
            }
            return groups;
        }

        public sealed class WsSection
        {
            public string Name;
            public List<MsmRow> Rows;
            public string Note;
        }

        public static List<KeyValuePair<string, List<WsSection>>> WorksetTree(IEnumerable<MsmWsSystem> systems, Dictionary<string, int> pending,
                                                                            Dictionary<int, string> names, string grouping = "type", bool mixedOnly = false)
        {
            Dictionary<string, string> notes;
            Dictionary<string, List<MsmRow>> groups = WorksetRows(systems, pending, names, out notes);
            var byDiscipline = new Dictionary<string, List<WsSection>>();
            foreach (var pair in groups)
            {
                List<MsmRow> rows = mixedOnly ? pair.Value.Where(r => r.Mixed).ToList() : pair.Value;
                if (rows.Count == 0) continue;
                string discipline = rows[0].Discipline;
                List<WsSection> list;
                if (!byDiscipline.TryGetValue(discipline, out list)) byDiscipline[discipline] = list = new List<WsSection>();
                string note;
                list.Add(new WsSection { Name = pair.Key, Rows = rows, Note = notes.TryGetValue(pair.Key, out note) ? note : "-" });
            }
            var tree = new List<KeyValuePair<string, List<WsSection>>>();
            foreach (string discipline in WsDisciplineOrder)
            {
                List<WsSection> sections;
                if (!byDiscipline.TryGetValue(discipline, out sections) || sections.Count == 0) continue;
                string title = DisciplineLabel[discipline];
                if (grouping == "discipline")
                {
                    var rows = sections.SelectMany(s => s.Rows).OrderBy(r => new NatKey(r.SystemType)).ThenBy(r => new NatKey(r.System)).ToList();
                    tree.Add(new KeyValuePair<string, List<WsSection>>(title, new List<WsSection> { new WsSection { Name = title, Rows = rows, Note = "" } }));
                }
                else
                {
                    var lookup = sections.ToDictionary(s => s.Name);
                    tree.Add(new KeyValuePair<string, List<WsSection>>(title, WsGroupOrder(sections.Select(s => s.Name)).Select(n => lookup[n]).ToList()));
                }
            }
            return tree;
        }

        public static int MixedCount(IEnumerable<MsmWsSystem> systems)
        {
            return (systems ?? Array.Empty<MsmWsSystem>()).Count(s => s.Worksets.Count(w => w.Value != 0) > 1);
        }

        public static List<KeyValuePair<string, T>> FilterChoices<T>(IEnumerable<KeyValuePair<string, T>> choices, string text, out bool matched)
        {
            var list = choices.ToList();
            matched = true;
            if (string.IsNullOrWhiteSpace(text)) return list;
            var shown = list.Where(c => KeywordMatch(c.Key, text)).ToList();
            if (shown.Count == 0)
            {
                matched = false;
                return list;
            }
            return shown;
        }

        public static Dictionary<string, int> StageWorksets(Dictionary<string, int> pending, IEnumerable<string> keys, int worksetId)
        {
            var output = new Dictionary<string, int>(pending ?? new Dictionary<string, int>());
            foreach (string key in keys) output[key] = worksetId;
            return output;
        }

        public static List<MsmRow> StagedRows(IEnumerable<MsmWsSystem> systems, Dictionary<string, int> pending, Dictionary<int, string> names)
        {
            Dictionary<string, string> notes;
            Dictionary<string, List<MsmRow>> groups = WorksetRows(systems, pending, names, out notes);
            return groups.Values.SelectMany(r => r).Where(r => pending != null && pending.ContainsKey(r.Key)).ToList();
        }

        public static string WorksetPlanText(IEnumerable<MsmRow> rows, Dictionary<string, int> pending, Dictionary<int, string> names, out int total)
        {
            var byTarget = new Dictionary<int, List<MsmRow>>();
            foreach (MsmRow row in rows)
            {
                int target;
                if (pending == null || !pending.TryGetValue(row.Key, out target)) continue;
                List<MsmRow> list;
                if (!byTarget.TryGetValue(target, out list)) byTarget[target] = list = new List<MsmRow>();
                list.Add(row);
            }
            var lines = new List<string>();
            total = 0;
            Func<int, string> nameOf = t =>
            {
                string n;
                return names.TryGetValue(t, out n) ? n : "";
            };
            foreach (int target in byTarget.Keys.OrderBy(t => new NatKey(nameOf(t))))
            {
                List<MsmRow> items = byTarget[target];
                int count = items.Sum(r => r.Ids.Count);
                total += count;
                string tname;
                if (!names.TryGetValue(target, out tname)) tname = target.ToString(CultureInfo.InvariantCulture);
                lines.Add("To " + tname + ": " + items.Count + " system" + (items.Count == 1 ? "" : "s") + ", " + count + " element" + (count == 1 ? "" : "s"));
                foreach (MsmRow row in items.Take(8)) lines.Add("   " + row.Group + " - " + row.System + " (now " + row.Workset + ")");
                if (items.Count > 8) lines.Add("   ...and " + (items.Count - 8) + " more");
            }
            return string.Join("\n", lines);
        }

        // ============================================================ containment: changing the service type

        public static readonly string[][] ServiceScopes =
        {
            new[] { "rows", "The selected rows" }, new[] { "runs", "The whole runs of the selected rows" },
            new[] { "services", "Every run in the selected rows' service types" },
        };

        public static List<long> ServiceScopeIds(IList<MsmRecord> records, IEnumerable<long> ids, string scope, string groupBy = "system_type", string systemFrom = "")
        {
            var set = new HashSet<long>(ids);
            if (scope == "services")
            {
                var labels = new HashSet<string>(records.Where(r => set.Contains(r.Id)).Select(r => GroupLabel(r, groupBy)));
                return records.Where(r => labels.Contains(GroupLabel(r, groupBy))).Select(r => r.Id).OrderBy(i => i).ToList();
            }
            if (scope == "runs")
            {
                List<long> members = RunMembers(records, set, groupBy, systemFrom);
                if (members != null) return members;
            }
            return records.Where(r => set.Contains(r.Id)).Select(r => r.Id).OrderBy(i => i).ToList();
        }

        // ============================================================ resize: when Revit objects

        public static readonly string[][] ResizeModes =
        {
            new[] { "partial", "Resize everything Revit allows - leave and show the rest" },
            new[] { "run", "Put the whole run back if Revit objects to any of it" },
        };

        private const string TooBig = "Revit could not fit the fittings at the new size - usually a straight too short between two fittings, or a bend or tee " +
                                      "that would overlap the next one when bigger. Lengthen that straight or move the fitting, then resize again.";

        public static readonly string[][] FailureHints =
        {
            new[] { "insufficient space", TooBig },
            new[] { "opposite direction", TooBig },
            new[] { "disconnect the family", "Revit is asking whether to disconnect a family that cannot stay connected at the new size. Settings > \"Let Revit " +
                                             "disconnect a family it cannot keep\" answers yes and lists what it disconnected, so you can reconnect it." },
            new[] { "line is too short", "The pipe is shorter than the fittings the new size needs. Lengthen it, move the fittings either side, or leave this one as it was." },
            new[] { "disconnect", "The new size would leave elements disconnected - check the fittings at the red elements take that size." },
            new[] { "cannot be created", "A fitting could not be made at the new size - the type's fitting family may not go that big." },
            new[] { "out of range", "A size is outside what the fitting family allows." },
        };

        public static string ExplainFailure(string text)
        {
            string low = (text ?? "").ToLowerInvariant();
            foreach (string[] hint in FailureHints)
                if (low.Contains(hint[0])) return hint[1];
            return "";
        }

        // ============================================================ the frozen system type heading

        /// <summary>sections: (top, bottom, open) in draw order. -> (index to pin or -1, push).</summary>
        public static int StickyPick(IList<Tuple<double, double, bool>> sections, double headerHeight, out double push)
        {
            push = 0.0;
            int chosen = -1;
            for (int i = 0; i < sections.Count; i++)
            {
                if (sections[i].Item1 >= 0) break;
                if (sections[i].Item3 && sections[i].Item2 > 0) chosen = i;
            }
            if (chosen < 0) return -1;
            if (sections[chosen].Item2 <= 0) return -1;
            for (int i = chosen + 1; i < sections.Count; i++)
            {
                double top = sections[i].Item1;
                if (top >= 0)
                {
                    if (top < headerHeight) push = top - headerHeight;
                    break;
                }
            }
            double end = sections[chosen].Item2;
            if (end < headerHeight) push = Math.Min(push, end - headerHeight);
            return chosen;
        }

        // ============================================================ containment: the types each service type uses

        public static Dictionary<string, Dictionary<string, int>> TypesByGroup(IEnumerable<MsmRecord> records, string groupBy = "system_type")
        {
            var output = new Dictionary<string, Dictionary<string, int>>();
            foreach (MsmRecord r in records ?? Array.Empty<MsmRecord>())
            {
                string group = GroupLabel(r, groupBy);
                string ptype = string.IsNullOrEmpty(r.Ptype) ? "(no type)" : r.Ptype;
                Dictionary<string, int> counts;
                if (!output.TryGetValue(group, out counts)) output[group] = counts = new Dictionary<string, int>();
                int n;
                counts.TryGetValue(ptype, out n);
                counts[ptype] = n + 1;
            }
            return output;
        }

        public static string ShortType(string name)
        {
            string text = name ?? "";
            return text.StartsWith("Cable Tray: ", StringComparison.Ordinal) ? text.Substring("Cable Tray: ".Length) : text;
        }

        public static HashSet<string> MultiTypeGroups(Dictionary<string, Dictionary<string, int>> byGroup)
        {
            return new HashSet<string>((byGroup ?? new Dictionary<string, Dictionary<string, int>>()).Where(p => p.Value.Count > 1).Select(p => p.Key));
        }

        // ============================================================ resize: the fittings between the trays

        public static readonly Dictionary<string, string[]> SizeWords = new Dictionary<string, string[]>
        {
            { "width", new[] { "width" } }, { "height", new[] { "height", "depth" } }, { "diameter", new[] { "diameter" } },
        };

        public static readonly string[] SizeExclude =
        {
            "offset", "elevation", "level", "radius", "length", "angle", "thickness", "flange", "extension", "clearance", "bend", "slope", "rise",
            "insulation", "lining", "spacing", "cover",
        };

        public sealed class FitParam
        {
            public string Name;
            public double? Value;
            public bool Writable;
            public bool Instance;
        }

        public static List<string> SizeParamNames(IEnumerable<FitParam> parameters, string dim)
        {
            var output = new List<string>();
            string[] words;
            if (!SizeWords.TryGetValue(dim, out words)) words = Array.Empty<string>();
            foreach (FitParam p in parameters ?? Array.Empty<FitParam>())
            {
                if (!p.Writable || p.Value == null) continue;
                string low = (p.Name ?? "").ToLowerInvariant();
                if (!words.Any(low.Contains)) continue;
                if (SizeExclude.Any(low.Contains)) continue;
                output.Add(p.Name);
            }
            return output;
        }

        public static Dictionary<string, double> FittingSizeTargets(IEnumerable<Dictionary<string, double>> trays, double tolerance = 0.5)
        {
            var output = new Dictionary<string, double>();
            var list = (trays ?? Array.Empty<Dictionary<string, double>>()).ToList();
            foreach (string dim in new[] { "width", "height", "diameter" })
            {
                var values = list.Where(t => t.ContainsKey(dim)).Select(t => t[dim]).ToList();
                if (values.Count == 0) continue;
                if (values.Max() - values.Min() <= tolerance) output[dim] = values[0];
            }
            return output;
        }

        public static List<KeyValuePair<string, double>> FittingParamPlan(IList<FitParam> parameters, Dictionary<string, double> targets,
                                                                        out List<string> missing, double tolerance = 0.5)
        {
            var values = new Dictionary<string, double?>();
            foreach (FitParam p in parameters ?? new List<FitParam>()) values[p.Name] = p.Value;
            var todo = new List<KeyValuePair<string, double>>();
            missing = new List<string>();
            foreach (var pair in (targets ?? new Dictionary<string, double>()).OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                List<string> names = SizeParamNames(parameters, pair.Key);
                if (names.Count == 0)
                {
                    missing.Add(pair.Key);
                    continue;
                }
                foreach (string name in names)
                    if (Math.Abs(values[name].Value - pair.Value) > tolerance) todo.Add(new KeyValuePair<string, double>(name, pair.Value));
            }
            return todo;
        }

        // ============================================================ isolating one system after another

        public static List<long> ViewsToReset(long targetId, long previousId)
        {
            var output = new List<long>();
            foreach (long n in new[] { targetId, previousId })
                if (n != 0 && !output.Contains(n)) output.Add(n);
            return output;
        }

        public static List<long> Leftovers(IEnumerable<long> visible, IEnumerable<long> wanted)
        {
            var set = new HashSet<long>(wanted ?? Array.Empty<long>());
            return (visible ?? Array.Empty<long>()).Where(n => !set.Contains(n)).OrderBy(n => n).ToList();
        }

        // ============================================================ default sort per tab

        public static List<KeyValuePair<string, bool>> DefaultSort(string domain)
        {
            if (domain == "cont")
                return new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>("ptype", false), new KeyValuePair<string, bool>("system", false) };
            return new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>("system", false) };
        }

        public static int SortPlace(IList<KeyValuePair<string, bool>> stack, string field, out bool descending)
        {
            descending = false;
            if (stack == null) return -1;
            for (int i = 0; i < stack.Count; i++)
            {
                if (stack[i].Key != field) continue;
                descending = stack[i].Value;
                return i;
            }
            return -1;
        }

        // ============================================================ a colour per type

        public const int TypeColourCount = 10;

        public static Dictionary<string, int> TypeColours(IEnumerable<string> names, int count = TypeColourCount)
        {
            var ordered = (names ?? Array.Empty<string>()).Where(n => !string.IsNullOrEmpty(n)).Distinct().OrderBy(n => new NatKey(n)).ToList();
            var output = new Dictionary<string, int>();
            for (int i = 0; i < ordered.Count; i++) output[ordered[i]] = i % count;
            return output;
        }

        /// <summary>The service heading's type list, each type in its own colour: (text, colour index or -1).</summary>
        public static List<KeyValuePair<string, int>> SummaryParts(Dictionary<string, int> counts, Dictionary<string, int> colours)
        {
            var items = (counts ?? new Dictionary<string, int>()).OrderBy(p => -p.Value).ThenBy(p => new NatKey(p.Key)).ToList();
            var parts = new List<KeyValuePair<string, int>>();
            if (items.Count == 0) return parts;
            parts.Add(new KeyValuePair<string, int>(items.Count > 1 ? items.Count + " types: " : "Type: ", -1));
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) parts.Add(new KeyValuePair<string, int>(" · ", -1));
                int colour;
                if (colours == null || !colours.TryGetValue(items[i].Key, out colour)) colour = -1;
                parts.Add(new KeyValuePair<string, int>(ShortType(items[i].Key), colour));
                parts.Add(new KeyValuePair<string, int>(" ×" + items[i].Value, -1));
            }
            return parts;
        }

        // ============================================================ waiting on Revit

        public const double BusyTimeoutS = 20.0;

        // ============================================================ Pick System

        public static readonly Dictionary<string, string> KindDomain = new Dictionary<string, string>
        {
            { "pipe", "pipe" }, { "duct", "duct" }, { "tray", "cont" }, { "conduit", "cont" },
        };

        public static List<long> PickedSystemIds(IList<MsmRecord> records, IEnumerable<long> picked, string groupBy = "system_type")
        {
            var set = new HashSet<long>(picked ?? Array.Empty<long>());
            var wanted = new HashSet<string>();
            foreach (MsmRecord r in records ?? new List<MsmRecord>())
                if (set.Contains(r.Id)) wanted.Add(GroupLabel(r, groupBy) + "\u0001" + r.System);
            if (wanted.Count == 0) return new List<long>();
            return records.Where(r => wanted.Contains(GroupLabel(r, groupBy) + "\u0001" + r.System)).Select(r => r.Id).OrderBy(i => i).ToList();
        }

        // ============================================================ System No folds

        public static List<KeyValuePair<string, List<MsmRow>>> NestBySystem(IEnumerable<MsmRow> rows)
        {
            var by = new Dictionary<string, List<MsmRow>>();
            foreach (MsmRow row in rows ?? Array.Empty<MsmRow>())
            {
                string key = row.System ?? "";
                List<MsmRow> list;
                if (!by.TryGetValue(key, out list)) by[key] = list = new List<MsmRow>();
                list.Add(row);
            }
            return by.Keys.OrderBy(k => new NatKey(k)).Select(k => new KeyValuePair<string, List<MsmRow>>(k, by[k])).ToList();
        }

        public static string NestedName(string service, string system)
        {
            return service + " · " + (string.IsNullOrEmpty(system) ? Unassigned : system);
        }

        // ============================================================ Re-apply Type

        public static Dictionary<long, long> ReapplyPlan(Dictionary<long, List<KeyValuePair<long, long>>> fittings, IEnumerable<long> selected,
                                                        out int notSelected, out int mixedTypes)
        {
            var set = new HashSet<long>(selected ?? Array.Empty<long>());
            var plan = new Dictionary<long, long>();
            notSelected = 0;
            mixedTypes = 0;
            foreach (var pair in fittings ?? new Dictionary<long, List<KeyValuePair<long, long>>>())
            {
                if (pair.Value == null || pair.Value.Count == 0) continue;
                if (pair.Value.Any(p => !set.Contains(p.Key)))
                {
                    notSelected++;
                    continue;
                }
                var types = new HashSet<long>(pair.Value.Select(p => p.Value));
                if (types.Count != 1)
                {
                    mixedTypes++;
                    continue;
                }
                plan[pair.Key] = types.First();
            }
            return plan;
        }

        // ============================================================ linked models

        public static bool PickAllowed(bool isLink, bool inLink, bool onSystem, bool lookupLinked)
        {
            if (isLink) return lookupLinked;
            if (inLink) return lookupLinked && onSystem;
            return onSystem;
        }

        // ============================================================ Change Pipe Type: the size mapping

        public static readonly string[][] SizeSorts = { new[] { "size", "Size" }, new[] { "type", "Current type" }, new[] { "count", "Count" } };

        public sealed class SizeRow
        {
            public string Type;
            public double Size;
            public int Count;
            public List<long> Ids = new List<long>();
            public string Key { get { return Type + "\u0001" + Size.ToString("R", CultureInfo.InvariantCulture); } }
        }

        public static List<SizeRow> SizeRows(IEnumerable<MsmRecord> records)
        {
            var by = new Dictionary<string, SizeRow>();
            var order = new List<string>();
            foreach (MsmRecord r in records ?? Array.Empty<MsmRecord>())
            {
                if (r.SizeMm == null) continue;
                double size = Math.Round(r.SizeMm.Value, 1, MidpointRounding.ToEven);
                var probe = new SizeRow { Type = r.Ptype ?? "", Size = size };
                SizeRow row;
                if (!by.TryGetValue(probe.Key, out row))
                {
                    by[probe.Key] = row = probe;
                    order.Add(probe.Key);
                }
                row.Count++;
                row.Ids.Add(r.Id);
            }
            return SortSizeRows(order.Select(k => by[k]).ToList(), "size");
        }

        public static List<SizeRow> SortSizeRows(IEnumerable<SizeRow> rows, string key = "size")
        {
            if (key == "type") return rows.OrderBy(r => new NatKey(r.Type)).ThenBy(r => r.Size).ToList();
            if (key == "count") return rows.OrderBy(r => -r.Count).ThenBy(r => r.Size).ThenBy(r => new NatKey(r.Type)).ToList();
            return rows.OrderBy(r => r.Size).ThenBy(r => new NatKey(r.Type)).ToList();
        }

        public static Dictionary<double, int> SizeColours(IEnumerable<SizeRow> rows, int count = TypeColourCount)
        {
            var sizes = (rows ?? Array.Empty<SizeRow>()).Select(r => r.Size).Distinct().OrderBy(s => s).ToList();
            var output = new Dictionary<double, int>();
            for (int i = 0; i < sizes.Count; i++) output[sizes[i]] = i % count;
            return output;
        }

        public static double? DefaultTarget(double size, IEnumerable<double> available)
        {
            var list = (available ?? Array.Empty<double>()).Select(a => Math.Round(a, 1, MidpointRounding.ToEven)).Distinct().OrderBy(a => a).ToList();
            if (list.Count == 0) return null;
            foreach (double v in list)
                if (Math.Abs(v - size) <= 0.5) return v;
            foreach (double v in list)
                if (v > size) return v;
            return list[list.Count - 1];
        }

        public static Dictionary<long, double> SizeMapFrom(IEnumerable<SizeRow> rows, Dictionary<string, double?> choices)
        {
            var output = new Dictionary<long, double>();
            foreach (SizeRow row in rows ?? Array.Empty<SizeRow>())
            {
                double? target = null;
                if (choices != null) choices.TryGetValue(row.Key, out target);
                foreach (long n in row.Ids) output[n] = target ?? row.Size;
            }
            return output;
        }

        public static List<string> MappingSummary(IEnumerable<SizeRow> rows, Dictionary<string, double?> choices, string targetType)
        {
            var lines = new List<string>();
            foreach (SizeRow row in rows ?? Array.Empty<SizeRow>())
            {
                double? target = null;
                if (choices != null) choices.TryGetValue(row.Key, out target);
                lines.Add(row.Type + " " + FormatSize(row.Size) + " ×" + row.Count + "  →  " + targetType + " " + FormatSize(target ?? row.Size));
            }
            return lines;
        }

        // ============================================================ groups

        public static bool GroupDecision(bool nested, string heldBy, out string reason)
        {
            reason = "";
            if (nested)
            {
                reason = "it is in a group nested inside another group";
                return false;
            }
            if (!string.IsNullOrEmpty(heldBy))
            {
                reason = "a copy of its group is held by " + heldBy + " - every copy has to be updated together";
                return false;
            }
            return true;
        }

        public static double[] RotZ(double[] p, double angle)
        {
            double c = Math.Cos(angle), s = Math.Sin(angle);
            return new[] { p[0] * c - p[1] * s, p[0] * s + p[1] * c, p[2] };
        }

        public static double[] Sub3(double[] a, double[] b)
        {
            return new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        }

        public static double[] Add3(double[] a, double[] b)
        {
            return new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
        }

        public static double Dist3(double[] a, double[] b)
        {
            double[] d = Sub3(a, b);
            return Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        }

        public static double[] ToLocal(double[] point, double[] origin, double rotation)
        {
            return RotZ(Sub3(point, origin), -rotation);
        }

        public static double[] Centroid(IEnumerable<double[]> points)
        {
            var list = (points ?? Array.Empty<double[]>()).Where(p => p != null).ToList();
            if (list.Count == 0) return null;
            double n = list.Count;
            return new[] { list.Sum(p => p[0]) / n, list.Sum(p => p[1]) / n, list.Sum(p => p[2]) / n };
        }

        public static double[] LocalFrame(IList<double[]> points, out double angle)
        {
            angle = 0.0;
            double[] middle = Centroid(points);
            if (middle == null) return null;
            double[] furthest = null;
            double best = -1.0;
            foreach (double[] p in points)
            {
                if (p == null) continue;
                double[] offset = Sub3(p, middle);
                double d = offset[0] * offset[0] + offset[1] * offset[1];
                if (d > best)
                {
                    furthest = offset;
                    best = d;
                }
            }
            if (furthest == null || best < 1e-12) return middle;
            angle = Math.Atan2(furthest[1], furthest[0]);
            return middle;
        }

        /// <summary>(turn, about, move) that puts a swapped group copy's members back where they were, or null.</summary>
        public static Tuple<double, double[], double[]> AlignTransform(IList<double[]> oldPoints, IList<double[]> newPoints)
        {
            double oldAngle, newAngle;
            double[] oldCentre = LocalFrame(oldPoints, out oldAngle);
            double[] newCentre = LocalFrame(newPoints, out newAngle);
            if (oldCentre == null || newCentre == null) return null;
            return Tuple.Create(oldAngle - newAngle, newCentre, Sub3(oldCentre, newCentre));
        }

        public static double[] ApplyAlignment(double[] point, double turn, double[] about, double[] move)
        {
            return Add3(Add3(RotZ(Sub3(point, about), turn), about), move);
        }

        public static long? Counterpart(double[] local, Dictionary<long, double[]> candidates, double tolerance)
        {
            long? best = null;
            double? bestD = null;
            foreach (var pair in candidates ?? new Dictionary<long, double[]>())
            {
                double d = Dist3(local, pair.Value);
                if (d <= tolerance && (bestD == null || d < bestD))
                {
                    best = pair.Key;
                    bestD = d;
                }
            }
            return best;
        }

        public static bool BboxMoved(double[][] before, double[][] after, double tolerance)
        {
            if (before == null || after == null) return false;
            return Dist3(before[0], after[0]) > tolerance || Dist3(before[1], after[1]) > tolerance;
        }

        // ============================================================ selecting across groups

        public static List<int> GroupsToClear(IList<int> selected, int active, bool ctrl)
        {
            var output = new List<int>();
            if (ctrl) return output;
            for (int i = 0; i < (selected ?? new List<int>()).Count; i++)
                if (i != active && selected[i] != 0) output.Add(i);
            return output;
        }

        // ============================================================ reporting an exception

        /// <summary>An exception as rows for the debug table: the message first, then the last few frames.</summary>
        public static List<KeyValuePair<string, string>> ErrorRows(Exception error, int keep = 4)
        {
            var rows = new List<KeyValuePair<string, string>>();
            if (error == null) return rows;
            rows.Add(new KeyValuePair<string, string>("message", error.GetType().Name + ": " + error.Message));
            string trace = error.StackTrace ?? "";
            var frames = trace.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)
                              .Select(l => new KeyValuePair<string, string>("at", l.StartsWith("at ", StringComparison.Ordinal) ? l.Substring(3) : l)).ToList();
            rows.AddRange(frames.Take(keep));
            return rows;
        }

        // ============================================================ pipe accessories on a resized system

        public static readonly string[] AccessorySizeWords = { "diameter", "size", "dn", "nominal", "bore" };

        public static List<KeyValuePair<string, double>> AccessorySizePlan(IEnumerable<FitParam> parameters, double oldMm, double newMm, out List<string> left,
                                                                         double tolerance = 0.5)
        {
            var todo = new List<KeyValuePair<string, double>>();
            left = new List<string>();
            foreach (FitParam p in parameters ?? Array.Empty<FitParam>())
            {
                if (p.Value == null) continue;
                string low = (p.Name ?? "").ToLowerInvariant();
                if (!AccessorySizeWords.Any(low.Contains)) continue;
                if (SizeExclude.Any(low.Contains)) continue;
                if (Math.Abs(p.Value.Value - oldMm) > tolerance) continue;
                if (!p.Instance)
                {
                    left.Add(p.Name + " is driven by the type");
                    continue;
                }
                if (!p.Writable)
                {
                    left.Add(p.Name + " cannot be written");
                    continue;
                }
                todo.Add(new KeyValuePair<string, double>(p.Name, newMm));
            }
            return todo;
        }

        public static List<long> GroupMembersNow(IEnumerable<long> members, IEnumerable<long> alive, IEnumerable<long> replacements)
        {
            var live = new HashSet<long>(alive ?? Array.Empty<long>());
            var output = (members ?? Array.Empty<long>()).Where(live.Contains).ToList();
            foreach (long n in replacements ?? Array.Empty<long>())
                if (!output.Contains(n)) output.Add(n);
            return output;
        }

        // ============================================================ how the fittings are changed

        public static readonly string[][] FittingModes =
        {
            new[] { "size_second", "Type and fittings first, sizes after" }, new[] { "together", "Type, size and fittings in one step" },
            new[] { "reapply", "Revit's Reapply Type, after the pipes" }, new[] { "after", "After the pipes, one fitting at a time" },
        };

        public static List<KeyValuePair<string, double>> AccessoryNamedPlan(IEnumerable<FitParam> parameters, IEnumerable<string> names, double newMm,
                                                                          out List<string> left)
        {
            var wanted = new HashSet<string>((names ?? Array.Empty<string>()).Select(n => n.ToLowerInvariant()));
            var todo = new List<KeyValuePair<string, double>>();
            left = new List<string>();
            foreach (FitParam p in parameters ?? Array.Empty<FitParam>())
            {
                if (!wanted.Contains((p.Name ?? "").ToLowerInvariant())) continue;
                if (!p.Instance)
                {
                    left.Add(p.Name + " is driven by the type");
                    continue;
                }
                if (!p.Writable)
                {
                    left.Add(p.Name + " cannot be written");
                    continue;
                }
                todo.Add(new KeyValuePair<string, double>(p.Name, newMm));
            }
            return todo;
        }

        public static List<long> PipesToResize(Dictionary<long, KeyValuePair<string, double?>> before, Dictionary<long, double> sizeMap, double tolerance = 0.5)
        {
            var output = new List<long>();
            foreach (var pair in (sizeMap ?? new Dictionary<long, double>()).OrderBy(p => p.Key))
            {
                KeyValuePair<string, double?> was;
                double? size = before != null && before.TryGetValue(pair.Key, out was) ? was.Value : null;
                if (size == null || Math.Abs(size.Value - pair.Value) > tolerance) output.Add(pair.Key);
            }
            return output;
        }

        public static string FailureText(IList<KeyValuePair<string, List<long>>> errors, IList<KeyValuePair<string, List<long>>> warnings, string status)
        {
            var said = (errors ?? new List<KeyValuePair<string, List<long>>>()).Select(e => e.Key).ToList();
            if (said.Count == 0) said = (warnings ?? new List<KeyValuePair<string, List<long>>>()).Select(w => w.Key).ToList();
            var unique = new List<string>();
            foreach (string t in said)
                if (!string.IsNullOrEmpty(t) && !unique.Contains(t)) unique.Add(t);
            if (unique.Count == 0) return "Revit rolled it back (" + status + ") without saying why";
            string hint = ExplainFailure(unique[0]);
            string joined = string.Join("; ", unique);
            string output = "Revit refused: " + (joined.Length > 300 ? joined.Substring(0, 300) : joined);
            return output + (hint.Length > 0 ? " - " + hint : "");
        }

        public static List<long> StillWrongSize(Dictionary<long, double> sizes, Dictionary<long, double> sizeMap, double tolerance = 0.5)
        {
            var output = new List<long>();
            foreach (var pair in (sizeMap ?? new Dictionary<long, double>()).OrderBy(p => p.Key))
            {
                double now;
                if (sizes != null && sizes.TryGetValue(pair.Key, out now) && Math.Abs(now - pair.Value) > tolerance) output.Add(pair.Key);
            }
            return output;
        }

        public static List<string> UniqueReasons(IEnumerable<string> lines)
        {
            var output = new List<string>();
            foreach (string line in lines ?? Array.Empty<string>())
            {
                string text = (line ?? "").Trim();
                if (text.Length > 0 && !output.Contains(text)) output.Add(text);
            }
            return output;
        }

        public static string LengthNote(double? feet)
        {
            if (feet == null) return "";
            return " (this pipe is " + FormatSize(FeetToMm(feet.Value)) + " long)";
        }

        public static readonly string[] Hopeless = { "line is too short" };

        public static List<long> RetryCandidates(IEnumerable<long> numbers, IEnumerable<string> failedLines)
        {
            var said = new Dictionary<long, List<string>>();
            foreach (string line in failedLines ?? Array.Empty<string>())
            {
                string[] head = (line ?? "").Split(new[] { " - " }, 2, StringSplitOptions.None);
                long n;
                if (head.Length == 2 && long.TryParse(head[0].Trim(), out n) && head[0].Trim().All(char.IsDigit))
                {
                    List<string> list;
                    if (!said.TryGetValue(n, out list)) said[n] = list = new List<string>();
                    list.Add(head[1].ToLowerInvariant());
                }
            }
            var output = new List<long>();
            foreach (long n in numbers ?? Array.Empty<long>())
            {
                List<string> texts;
                string joined = said.TryGetValue(n, out texts) ? string.Join(" ", texts) : "";
                if (Hopeless.Any(joined.Contains)) continue;
                output.Add(n);
            }
            return output;
        }

        public static bool ResultsNeedALook(MsmJob result)
        {
            return result.Truthy("failed") || result.Truthy("locked") || result.Truthy("wrong_kind") || result.Truthy("not_restored") ||
                   result.Truthy("size_changed") || result.Truthy("fitting_failed") || !string.IsNullOrEmpty(result.Error);
        }
    }

    /// <summary>
    /// One tab's view of the settings (DomainView in msm_core): a per-discipline key reads and writes &lt;domain&gt;.key in the one
    /// settings dictionary; a shared key reads the dictionary itself.
    /// </summary>
    public sealed class MsmSettings
    {
        public readonly Dictionary<string, string> Base;
        public readonly string Domain;

        public MsmSettings(Dictionary<string, string> values, string domain)
        {
            Base = values;
            Domain = domain;
        }

        private string Key(string key)
        {
            return MsmCore.DomainDefaults.ContainsKey(key) ? MsmCore.FullKey(Domain, key) : key;
        }

        public string Get(string key, string fallback = null)
        {
            string value;
            return Base.TryGetValue(Key(key), out value) ? value : fallback;
        }

        public string this[string key]
        {
            get { return Get(key, ""); }
            set { Base[Key(key)] = value; }
        }

        public bool Flag(string key)
        {
            return MsmCore.ToBool(Get(key, "0"));
        }

        /// <summary>A plain copy of what this tab sees, for the jobs that run in Revit.</summary>
        public MsmSettings Resolved()
        {
            var output = new Dictionary<string, string>();
            foreach (var pair in MsmCore.SharedDefaults)
            {
                string value;
                output[pair.Key] = Base.TryGetValue(pair.Key, out value) ? value : pair.Value;
            }
            foreach (var pair in MsmCore.DomainDefaults)
            {
                string full = MsmCore.FullKey(Domain, pair.Key), value;
                if (!Base.TryGetValue(full, out value) && !MsmCore.Defaults.TryGetValue(full, out value)) value = pair.Value;
                output[MsmCore.FullKey(Domain, pair.Key)] = value;
            }
            return new MsmSettings(output, Domain);
        }
    }

    /// <summary>
    /// What a job did (Result in msm_ops): a keyed bag the job fills as it goes, and an error text. Counters are ints, lists are
    /// List&lt;string&gt; or List&lt;long&gt;; the window reads what it needs by key.
    /// </summary>
    public sealed class MsmJob
    {
        public readonly Dictionary<string, object> Data = new Dictionary<string, object>();
        public string Error = "";

        public object this[string key]
        {
            get
            {
                object value;
                return Data.TryGetValue(key, out value) ? value : null;
            }
            set { Data[key] = value; }
        }

        public bool Has(string key)
        {
            return Data.ContainsKey(key);
        }

        public List<string> L(string key)
        {
            object value;
            var list = Data.TryGetValue(key, out value) ? value as List<string> : null;
            if (list == null) Data[key] = list = new List<string>();
            return list;
        }

        public List<long> Ids(string key)
        {
            object value;
            var list = Data.TryGetValue(key, out value) ? value as List<long> : null;
            if (list == null) Data[key] = list = new List<long>();
            return list;
        }

        public int N(string key)
        {
            object value;
            if (!Data.TryGetValue(key, out value) || value == null) return 0;
            if (value is int) return (int)value;
            if (value is long) return (int)(long)value;
            if (value is bool) return (bool)value ? 1 : 0;
            return 0;
        }

        public void Add(string key, int n = 1)
        {
            Data[key] = N(key) + n;
        }

        public string S(string key)
        {
            object value;
            return Data.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        public bool B(string key)
        {
            object value;
            return Data.TryGetValue(key, out value) && value is bool && (bool)value;
        }

        /// <summary>Python truthiness of a value in the bag.</summary>
        public bool Truthy(string key)
        {
            object value;
            if (!Data.TryGetValue(key, out value) || value == null) return false;
            if (value is bool) return (bool)value;
            if (value is int) return (int)value != 0;
            if (value is long) return (long)value != 0;
            if (value is string) return ((string)value).Length > 0;
            var collection = value as System.Collections.ICollection;
            if (collection != null) return collection.Count > 0;
            return true;
        }
    }
}