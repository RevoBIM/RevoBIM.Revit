using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;
using RevoBIM.Tools.ExcelForRevit;

namespace RevoBIM.Tools.StyleManager
{
    /// <summary>
    /// One table row, in the shape every Style Manager panel expects (the pyRevit row dict).
    /// The fields every reader fills are typed; anything a single tab carries (gs_id, parent,
    /// cat_names, font_name ...) sits in X.
    /// </summary>
    public sealed class SmRow
    {
        public long Id;
        public string Name = "";
        public string Kind = "";
        /// <summary>Column name to shown value (string, int or long).</summary>
        public Dictionary<string, object> Values = new Dictionary<string, object>(StringComparer.Ordinal);
        /// <summary>Exact values the duplicate rules compare, or null.</summary>
        public Dictionary<string, string> Dup;
        /// <summary>Elements using the style; null where not counted (object styles before Analyze, parameters).</summary>
        public int? Usage = 0;
        public List<string> UsageNames = new List<string>();
        public bool Deletable = true;
        public bool Complex;
        public bool Builtin;
        public string Signature;
        public string Status = "";
        /// <summary>The columns this row carries as writable parameters; null when the tab does not say.</summary>
        public HashSet<string> Editable;
        public string Group = "";
        public string Chip = "";
        /// <summary>Set by the panel: the reader gave this row a signature, so the duplicate rules may compare it.</summary>
        public bool DupEligible;
        /// <summary>Usage counted by Analyze (object styles, parameters).</summary>
        public bool Analysed;
        /// <summary>Grouping by a column (Tag Styles): the group value and the row tint.</summary>
        public string GroupKey = "";
        public string RowColour = "";
        public readonly Dictionary<string, object> X = new Dictionary<string, object>(StringComparer.Ordinal);

        public T Get<T>(string key, T fallback = default(T))
        {
            object v;
            if (X.TryGetValue(key, out v) && v is T) return (T)v;
            return fallback;
        }

        public string Value(string column)
        {
            object v;
            return Values.TryGetValue(column, out v) ? SmCore.S(v) : "";
        }
    }

    /// <summary>A step's report lines and the ids it changed or deleted.</summary>
    public sealed class SmResult
    {
        public List<string> Lines = new List<string>();
        public List<long> Ids = new List<long>();

        public SmResult()
        {
        }

        public SmResult(List<string> lines, List<long> ids = null)
        {
            Lines = lines ?? new List<string>();
            Ids = ids ?? new List<long>();
        }

        public static SmResult Abort(string line)
        {
            return new SmResult(new List<string> { line });
        }
    }

    /// <summary>A pending change: column name to the text staged for it.</summary>
    public sealed class SmChange : Dictionary<string, string>
    {
        public SmChange() : base(StringComparer.Ordinal)
        {
        }

        public string Get(string key)
        {
            string v;
            return TryGetValue(key, out v) ? v : null;
        }

        public bool Has(string key)
        {
            return !string.IsNullOrEmpty(Get(key));
        }
    }

    /// <summary>Progress: (done, total, text). (0, 0) clears the bar.</summary>
    public delegate void SmReport(int done, int total, string text = "");

    /// <summary>Paths, settings, logging and the small pure helpers (top of script.py).</summary>
    public static class SmCore
    {
        public const string ToolVersion = "4.10.2";
        public const string BuildDate = "2026-11-29";
        public const string ToolName = "Style Manager";
        public const string Brand = "RevoBIM";

        public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // -------------------------------------------------------------- paths / settings
        /// <summary>Same settings file as the pyRevit tool.</summary>
        public static readonly string AppDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM PY");
        public static readonly string SettingsFile = Path.Combine(AppDataDir, "style_manager_settings.json");
        public static readonly string LogDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RevoBIM", "Logs");

        public static string ErrorPath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "logs");
            try { Directory.CreateDirectory(dir); } catch (Exception) { }
            return Path.Combine(dir, "style_manager_last_error.txt");
        }

        public static Dictionary<string, object> DefaultSettings()
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "version", ToolVersion },
                { "last_export_dir", "" },
                { "last_export_file", "" },
                { "include_selection_filters", true },
                { "write_log_files", true },
                { "show_debug", false },
                { "theme_mode", "follow" },
                { "dup_rules", new Dictionary<string, object>(StringComparer.Ordinal) },
            };
        }

        public static Dictionary<string, object> LoadSettings()
        {
            var data = DefaultSettings();
            try
            {
                if (File.Exists(SettingsFile))
                {
                    var loaded = new EfrSettingsJson(File.ReadAllText(SettingsFile, Encoding.UTF8)).ParseDocument()
                        as Dictionary<string, object>;
                    if (loaded != null)
                        foreach (var kv in loaded) data[kv.Key] = kv.Value;
                }
            }
            catch (Exception)
            {
            }
            data["version"] = ToolVersion;
            return data;
        }

        public static void SaveSettings(Dictionary<string, object> data)
        {
            try
            {
                Directory.CreateDirectory(AppDataDir);
                File.WriteAllText(SettingsFile, EfrSettingsJson.Dump(data), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static bool SettingBool(Dictionary<string, object> s, string key, bool fallback)
        {
            object v;
            if (s == null || !s.TryGetValue(key, out v) || v == null) return fallback;
            if (v is bool) return (bool)v;
            if (v is long) return (long)v != 0;
            if (v is double) return (double)v != 0;
            if (v is string) return ((string)v).Length > 0;
            return fallback;
        }

        public static string SettingText(Dictionary<string, object> s, string key, string fallback = "")
        {
            object v;
            if (s == null || !s.TryGetValue(key, out v) || v == null) return fallback;
            return v as string ?? S(v);
        }

        /// <summary>Write a timestamped log file. Returns the path or null.</summary>
        public static string WriteLog(IEnumerable<string> lines, string tag = "session")
        {
            try
            {
                Directory.CreateDirectory(LogDir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", Inv);
                string path = Path.Combine(LogDir, "StyleManager_" + tag + "_" + stamp + ".log");
                var sb = new StringBuilder();
                sb.Append(Brand + " - " + ToolName + " v" + ToolVersion + "\n");
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + "\n");
                sb.Append(new string('-', 70) + "\n");
                foreach (string ln in lines) sb.Append(ln + "\n");
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Add-in version, build date, DLL path and write time: the first line of every debug copy.</summary>
        public static string BuildInfo()
        {
            try
            {
                System.Reflection.Assembly a = typeof(SmCore).Assembly;
                string date = "?";
                foreach (object o in a.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false))
                {
                    var m = (System.Reflection.AssemblyMetadataAttribute)o;
                    if (m.Key == "BuildDate") date = m.Value;
                }
                string loc = a.Location;
                string written = "?";
                try { written = File.GetLastWriteTime(loc).ToString("yyyy-MM-dd HH:mm:ss", Inv); } catch (Exception) { }
                return "RevoBIM Tools " + a.GetName().Version + ", built " + date + ", dll written " + written + ", .NET "
                       + Environment.Version + ", " + loc;
            }
            catch (Exception ex)
            {
                return "unknown (" + ex.Message + ")";
            }
        }

        // -------------------------------------------------------------- small helpers
        public static long Eid(ElementId id)
        {
            if (id == null) return -1;
            try { return id.Value; } catch (Exception) { return -1; }
        }

        public static ElementId Id(long value)
        {
            return RevitCompat.Id(value);
        }

        /// <summary>safe_str: never null.</summary>
        public static string S(object value)
        {
            if (value == null) return "";
            try
            {
                if (value is double) return ((double)value).ToString(Inv);
                if (value is float) return ((float)value).ToString(Inv);
                if (value is bool) return (bool)value ? "True" : "False";
                return Convert.ToString(value, Inv) ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>The rows one cell edit applies to (edit_targets).</summary>
        public static List<long> EditTargets(long rid, ICollection<long> selected, ICollection<long> clicked)
        {
            foreach (var pool0 in new[] { clicked, selected })
            {
                var pool = new HashSet<long>(pool0 ?? Array.Empty<long>());
                if (pool.Contains(rid) && pool.Count > 1)
                {
                    var list = pool.ToList();
                    list.Sort();
                    return list;
                }
            }
            return new List<long> { rid };
        }

        public static bool TryNum(string text, out double value)
        {
            return double.TryParse((text ?? "").Trim(), NumberStyles.Float, Inv, out value);
        }

        /// <summary>float(text) that raises like Python's.</summary>
        public static double Float(string text)
        {
            double v;
            if (!TryNum(text, out v)) throw new FormatException("could not convert string to float: '" + text + "'");
            return v;
        }

        public static int RoundInt(double v)
        {
            return (int)Math.Round(v, MidpointRounding.ToEven);
        }

        /// <summary>Python round(x, n) (banker's rounding on the decimal digits, as near as doubles allow).</summary>
        public static double Round(double v, int digits)
        {
            return Math.Round(v, digits, MidpointRounding.ToEven);
        }

        /// <summary>fmt_num: whole numbers without a point, others with up to six decimals.</summary>
        public static string FmtNum(object value)
        {
            double v;
            if (value is double) v = (double)value;
            else if (value is int) v = (int)value;
            else if (value is long) v = (long)value;
            else if (!TryNum(S(value), out v)) return S(value);
            if (double.IsNaN(v) || double.IsInfinity(v)) return S(value);
            if (Math.Abs(v - Math.Round(v)) < 1e-9) return ((long)Math.Round(v)).ToString(Inv);
            string txt = v.ToString("F6", Inv);
            txt = txt.TrimEnd('0').TrimEnd('.');
            return txt;
        }

        public static string BlendHex(string fg, string bg, double factor)
        {
            fg = fg.TrimStart('#');
            bg = bg.TrimStart('#');
            var sb = new StringBuilder("#");
            for (int i = 0; i < 6; i += 2)
            {
                int f = int.Parse(fg.Substring(i, 2), NumberStyles.HexNumber);
                int b = int.Parse(bg.Substring(i, 2), NumberStyles.HexNumber);
                int v = (int)Math.Round(b + (f - b) * factor, MidpointRounding.AwayFromZero);
                v = Math.Max(0, Math.Min(255, v));
                sb.Append(v.ToString("X2", Inv));
            }
            return sb.ToString();
        }

        public static string YesNo(bool value)
        {
            return value ? "Yes" : "No";
        }

        public static BuiltInParameter? Bip(string name)
        {
            BuiltInParameter b;
            if (!string.IsNullOrEmpty(name) && Enum.TryParse(name, false, out b) && Enum.IsDefined(typeof(BuiltInParameter), b))
                return b;
            return null;
        }

        public static Parameter Param(Element element, BuiltInParameter? which)
        {
            if (element == null || which == null) return null;
            try { return element.get_Parameter(which.Value); } catch (Exception) { return null; }
        }

        public static string ElementName(Element element)
        {
            if (element == null) return "";
            try { return S(element.Name); } catch (Exception) { return ""; }
        }

        public static string ColourText(Color colour)
        {
            try
            {
                if (colour == null || !colour.IsValid) return "By Category";
                return colour.Red + "," + colour.Green + "," + colour.Blue;
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static Color ParseColour(string text)
        {
            var parts = Regex.Split(S(text).Trim(), "[,;/ ]+").Where(p => p != "").ToList();
            if (parts.Count != 3) throw new Exception("colour must be \"R,G,B\"");
            var values = new List<byte>();
            foreach (string part in parts)
            {
                int v = RoundInt(Float(part));
                if (v < 0 || v > 255) throw new Exception("colour channels must be 0-255");
                values.Add((byte)v);
            }
            return new Color(values[0], values[1], values[2]);
        }

        public static string ColourFromInt(int value)
        {
            try
            {
                long v = value;
                return Mod(v, 256) + "," + Mod(v / 256, 256) + "," + Mod(v / 65536, 256);
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static long Mod(long a, long b)
        {
            long r = a % b;
            return r < 0 ? r + b : r;
        }

        public static int ColourInt(Color c)
        {
            return c.Red + c.Green * 256 + c.Blue * 65536;
        }

        /// <summary>base, or base (2), base (3)... against a set of lowercase names.</summary>
        public static string UniqueNameIn(string baseName, ICollection<string> taken, string fallback = "Filter")
        {
            baseName = S(baseName).Trim();
            if (baseName.Length == 0) baseName = fallback;
            string name = baseName;
            int counter = 2;
            while (taken.Contains(name.ToLowerInvariant()))
            {
                name = baseName + " (" + counter + ")";
                counter++;
                if (counter > 999) break;
            }
            return name;
        }

        /// <summary>split_list: a list cell split on ; newlines or ", ".</summary>
        public static List<string> SplitList(string text)
        {
            var outList = new List<string>();
            if (string.IsNullOrEmpty(text)) return outList;
            foreach (string p in Regex.Split(text, @"[;\n\r]+|,\s"))
            {
                string t = (p ?? "").Trim().Trim(',').Trim();
                if (t.Length > 0) outList.Add(t);
            }
            return outList;
        }

        public static string Lower(string s)
        {
            return (s ?? "").ToLowerInvariant();
        }

        // -------------------------------------------------------------- duplicate groups
        public static readonly string[] GroupColours =
        {
            "#E06C75", "#61AFEF", "#98C379", "#E5C07B", "#C678DD", "#56B6C2",
            "#D19A66", "#7FB3D5", "#BB8FCE", "#48C9B0", "#F1948A", "#F7DC6F",
            "#A3E4D7", "#F5B041", "#85C1E9", "#D7BDE2", "#A9DFBF", "#F0B27A",
        };
        public const string GroupLabels = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        public const string AllCategories = "(all)";
        public const string NoValue = "(none)";

        /// <summary>The table's own bookkeeping columns; a panel column may not reuse one.</summary>
        public static readonly string[] ReservedColumns =
            { "RowBrush", "ChipBrush", "Group", "Changed", "RowKind", "GroupKey", "SortKey", "Hidden" };

        public static string GroupLabel(int index)
        {
            if (index < GroupLabels.Length) return GroupLabels[index].ToString();
            int first = index / GroupLabels.Length - 1;
            return GroupLabels[first].ToString() + GroupLabels[index % GroupLabels.Length];
        }

        /// <summary>The value a duplicate rule compares for one row.</summary>
        public static string DupValue(SmRow row, string key)
        {
            string exact;
            if (row.Dup != null && row.Dup.TryGetValue(key, out exact)) return S(exact);
            return row.Value(key).Trim().ToLowerInvariant();
        }

        public static string BuildSignature(SmRow row, IEnumerable<string> keys, string scope = "")
        {
            var parts = new List<string> { scope };
            foreach (string key in keys) parts.Add(key + "=" + DupValue(row, key));
            return string.Join("||", parts);
        }

        /// <summary>The style a duplicate group is merged into: most uses, then the name that sorts first.</summary>
        public static SmRow ChooseKeeper(IEnumerable<SmRow> members)
        {
            return members.OrderBy(r => -(r.Usage ?? 0)).ThenBy(r => S(r.Name).ToLowerInvariant(), StringComparer.Ordinal).First();
        }

        public sealed class DupGroup
        {
            public string Label, Colour, Signature, Key;
            public int Count;
            public List<long> Members = new List<long>();
            public List<string> Names = new List<string>();
        }

        public static List<DupGroup> ComputeDuplicates(IList<SmRow> rows, GroupRegistry registry = null)
        {
            var buckets = new Dictionary<string, List<SmRow>>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (SmRow row in rows)
            {
                row.Group = "";
                row.Chip = "";
                string sig = row.Signature;
                if (string.IsNullOrEmpty(sig)) continue;
                List<SmRow> list;
                if (!buckets.TryGetValue(sig, out list))
                {
                    list = new List<SmRow>();
                    buckets[sig] = list;
                    order.Add(sig);
                }
                list.Add(row);
            }
            var dups = order.Where(s => buckets[s].Count > 1)
                            .OrderBy(s => buckets[s][0].Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
            if (registry == null) registry = new GroupRegistry();
            registry.Resolve(dups);

            var groups = new List<DupGroup>();
            foreach (string sig in dups)
            {
                var lc = registry.Get(sig);
                foreach (SmRow m in buckets[sig])
                {
                    m.Group = lc.Item1;
                    m.Chip = lc.Item2;
                }
                groups.Add(new DupGroup
                {
                    Label = lc.Item1,
                    Colour = lc.Item2,
                    Signature = sig,
                    Count = buckets[sig].Count,
                    Members = buckets[sig].Select(m => m.Id).ToList(),
                    Names = buckets[sig].Select(m => m.Name).ToList(),
                });
            }
            return groups.OrderBy(g => g.Label.Length).ThenBy(g => g.Label, StringComparer.Ordinal).ToList();
        }

        // -------------------------------------------------------------- writing helpers
        /// <summary>Can this element actually be edited right now?</summary>
        public static bool IsWritable(Document doc, Element element, out string why)
        {
            why = "";
            try
            {
                if (element == null)
                {
                    why = "element no longer exists";
                    return false;
                }
                if (doc.IsWorkshared)
                {
                    var status = WorksharingUtils.GetCheckoutStatus(doc, element.Id);
                    if (status == CheckoutStatus.OwnedByOtherUser)
                    {
                        string owner = "";
                        try { owner = WorksharingUtils.GetWorksharingTooltipInfo(doc, element.Id).Owner; }
                        catch (Exception) { owner = "another user"; }
                        why = "checked out by " + (string.IsNullOrEmpty(owner) ? "another user" : owner);
                        return false;
                    }
                }
            }
            catch (Exception)
            {
            }
            return true;
        }

        /// <summary>
        /// Delete elements one at a time so one failure does not stop the rest. Line styles are subcategories
        /// (not Elements), so the delete is attempted regardless. Runs inside the caller's transaction.
        /// </summary>
        public static SmResult DeleteElements(Document doc, IEnumerable<long> ids, string label, IDictionary<long, string> names = null)
        {
            var result = new SmResult();
            foreach (long eid in ids)
            {
                Element element = doc.GetElement(Id(eid));
                string name = "";
                if (names != null) names.TryGetValue(eid, out name);
                name = S(name);
                if (name.Length == 0)
                {
                    try { name = element != null ? S(element.Name) : eid.ToString(Inv); }
                    catch (Exception) { name = eid.ToString(Inv); }
                }
                if (element != null)
                {
                    string why;
                    if (!IsWritable(doc, element, out why))
                    {
                        result.Lines.Add("Kept \"" + name + "\" - " + why);
                        continue;
                    }
                }
                try
                {
                    ICollection<ElementId> removed = doc.Delete(Id(eid));
                    int count = removed != null ? removed.Count : 1;
                    result.Ids.Add(eid);
                    result.Lines.Add("Deleted \"" + name + "\"" + (count > 1 ? " (" + count + " element(s) removed in total)" : ""));
                }
                catch (Exception ex)
                {
                    result.Lines.Add("Could not delete \"" + name + "\" - " + ex.Message);
                }
            }
            return result;
        }

        public static void Quiet(Transaction trans)
        {
            try
            {
                FailureHandlingOptions opts = trans.GetFailureHandlingOptions();
                opts.SetFailuresPreprocessor(new WarningSwallower());
                trans.SetFailureHandlingOptions(opts);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Open a transaction, run fn, and report rather than raise on failure.</summary>
        public static List<string> RunInTransaction(Document doc, string name, Func<SmResult> fn)
        {
            using (var trans = new Transaction(doc, name))
            {
                trans.Start();
                Quiet(trans);
                try
                {
                    SmResult r = fn();
                    trans.CommitOrThrow();
                    return r.Lines;
                }
                catch (Exception ex)
                {
                    try { trans.RollBack(); } catch (Exception) { }
                    return new List<string> { "Aborted, nothing was changed: " + ex.Message };
                }
            }
        }

        /// <summary>Rename a row's element, numbering on a clash. Shared by every writer.</summary>
        public static void Rename(SmRow row, SmChange change, string key, HashSet<string> names, Action<string> set,
                                  List<string> done, List<string> lines)
        {
            if (!change.Has(key)) return;
            string wanted = S(change.Get(key)).Trim();
            string old = S(row.Name);
            names.Remove(old.ToLowerInvariant());
            string final = UniqueNameIn(wanted, names);
            try
            {
                set(final);
                names.Add(final.ToLowerInvariant());
                string note = "renamed \"" + old + "\" -> \"" + final + "\"";
                if (final != wanted) note += " (\"" + wanted + "\" was already in use)";
                done.Add(note);
            }
            catch (Exception ex)
            {
                names.Add(old.ToLowerInvariant());
                lines.Add("Could not rename \"" + old + "\" - " + ex.Message);
            }
        }

        public static HashSet<string> NameSet(IEnumerable<SmRow> rows)
        {
            return new HashSet<string>(rows.Select(r => S(r.Name).ToLowerInvariant()), StringComparer.Ordinal);
        }

        public static Dictionary<long, SmRow> ById(IEnumerable<SmRow> rows)
        {
            var d = new Dictionary<long, SmRow>();
            foreach (SmRow r in rows) d[r.Id] = r;
            return d;
        }

        /// <summary>Elements of a collector, never throwing.</summary>
        public static List<Element> Collect(Func<FilteredElementCollector> make)
        {
            try { return make().ToElements().ToList(); }
            catch (Exception) { return new List<Element>(); }
        }

        public static IEnumerable<object> Enumerate(IEnumerable source)
        {
            if (source == null) yield break;
            foreach (object o in source) yield return o;
        }
    }

    /// <summary>Keeps a duplicate group's letter and colour attached to its rule signature.</summary>
    public sealed class GroupRegistry
    {
        public readonly Dictionary<string, Tuple<string, string>> Assigned =
            new Dictionary<string, Tuple<string, string>>(StringComparer.Ordinal);

        public Tuple<string, string> NextFree()
        {
            var usedLabels = new HashSet<string>(Assigned.Values.Select(v => v.Item1));
            var usedColours = new HashSet<string>(Assigned.Values.Select(v => v.Item2));
            string label = null;
            for (int i = 0; i < SmCore.GroupLabels.Length * 27; i++)
            {
                string c = SmCore.GroupLabel(i);
                if (!usedLabels.Contains(c))
                {
                    label = c;
                    break;
                }
            }
            if (label == null) label = SmCore.GroupLabel(Assigned.Count);
            string colour = SmCore.GroupColours.FirstOrDefault(c => !usedColours.Contains(c))
                            ?? SmCore.GroupColours[Assigned.Count % SmCore.GroupColours.Length];
            return Tuple.Create(label, colour);
        }

        public void Resolve(IList<string> signatures)
        {
            var wanted = new HashSet<string>(signatures, StringComparer.Ordinal);
            foreach (string sig in Assigned.Keys.ToList())
                if (!wanted.Contains(sig)) Assigned.Remove(sig);
            foreach (string sig in signatures)
                if (!Assigned.ContainsKey(sig)) Assigned[sig] = NextFree();
        }

        public Tuple<string, string> Get(string signature)
        {
            Tuple<string, string> v;
            return Assigned.TryGetValue(signature, out v) ? v : Tuple.Create("", "");
        }
    }

    /// <summary>Keep Revit quiet while a batch of edits is committed.</summary>
    public sealed class WarningSwallower : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            try { accessor.DeleteAllWarnings(); } catch (Exception) { }
            return FailureProcessingResult.Continue;
        }
    }

    /// <summary>Reload an edited family over the one already in the project.</summary>
    public sealed class FamilyOverwriteOptions : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
        {
            overwriteParameterValues = true;
            return true;
        }

        public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues)
        {
            source = FamilySource.Family;
            overwriteParameterValues = true;
            return true;
        }
    }
}
