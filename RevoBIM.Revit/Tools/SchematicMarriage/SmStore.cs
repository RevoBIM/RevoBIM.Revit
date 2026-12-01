using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RevoBIM.Tools.SchematicMarriage
{
    /// <summary>
    /// Schematic Marriage - pure logic (port of sm_store.py). No Revit and no WPF in here: record serialisation,
    /// templates, duplicate / merge, which templates suit a marriage, and how a source value becomes a target value.
    /// The record text format is the pyRevit one, so a model marked by either version reads in the other.
    /// </summary>
    public static class SmStore
    {
        public const string Version = "1.8.1";

        public const string KindMarriage = "marriage";
        public const string KindTemplate = "template";

        // ------------------------------------------------------------------ text helpers

        /// <summary>One record value on one line: backslash, tab, CR and LF escaped.</summary>
        public static string Escape(string text)
        {
            var sb = new StringBuilder();
            foreach (char ch in text ?? "")
            {
                if (ch == '\\') sb.Append("\\\\");
                else if (ch == '\t') sb.Append("\\t");
                else if (ch == '\n') sb.Append("\\n");
                else if (ch == '\r') sb.Append("\\r");
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        public static string Unescape(string text)
        {
            text = text ?? "";
            var sb = new StringBuilder();
            int i = 0, n = text.Length;
            while (i < n)
            {
                char ch = text[i];
                if (ch == '\\' && i + 1 < n)
                {
                    char nxt = text[i + 1];
                    if (nxt == 't') sb.Append('\t');
                    else if (nxt == 'n') sb.Append('\n');
                    else if (nxt == 'r') sb.Append('\r');
                    else sb.Append(nxt);
                    i += 2;
                    continue;
                }
                sb.Append(ch);
                i++;
            }
            return sb.ToString();
        }

        /// <summary>[(key, value)] to 'key=value' lines. Keys may repeat (mappings).</summary>
        public static string Serialize(IEnumerable<KeyValuePair<string, string>> pairs)
        {
            return string.Join("\n", pairs.Select(p => (p.Key ?? "") + "=" + Escape(p.Value)));
        }

        /// <summary>'key=value' lines to [(key, value)], split on the FIRST '=' only. Blank and damaged lines are skipped.</summary>
        public static List<KeyValuePair<string, string>> Parse(string text)
        {
            var pairs = new List<KeyValuePair<string, string>>();
            foreach (string raw in SplitLines(text))
            {
                string line = raw.Trim('\r');
                if (line.Trim().Length == 0 || line.IndexOf('=') < 0) continue;
                int at = line.IndexOf('=');
                string key = line.Substring(0, at).Trim();
                if (key.Length == 0) continue;
                pairs.Add(new KeyValuePair<string, string>(key, Unescape(line.Substring(at + 1))));
            }
            return pairs;
        }

        /// <summary>Python's splitlines: \r\n, \r and \n all end a line; no empty last line.</summary>
        public static List<string> SplitLines(string text)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(text)) return lines;
            var sb = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\r' || ch == '\n')
                {
                    lines.Add(sb.ToString());
                    sb.Clear();
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    continue;
                }
                sb.Append(ch);
            }
            if (sb.Length > 0) lines.Add(sb.ToString());
            return lines;
        }

        public static string First(List<KeyValuePair<string, string>> pairs, string key, string fallback = "")
        {
            foreach (var p in pairs)
                if (p.Key == key) return p.Value;
            return fallback;
        }

        private static int counter;
        private static readonly Random Rng = new Random();

        /// <summary>
        /// Unique id for a record (not a Revit id): time, a per-session counter and 32 random bits, so two people adding
        /// at the same moment on a workshared model cannot collide, nor can a burst created in one run.
        /// </summary>
        public static string NewId()
        {
            counter = (counter + 1) & 0xFFFF;
            long stamp = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds & 0xFFFFFFFFFFFL;
            uint rnd;
            lock (Rng)
            {
                var bytes = new byte[4];
                Rng.NextBytes(bytes);
                rnd = BitConverter.ToUInt32(bytes, 0);
            }
            return stamp.ToString("x11", CultureInfo.InvariantCulture) + counter.ToString("x4", CultureInfo.InvariantCulture) +
                   rnd.ToString("x8", CultureInfo.InvariantCulture);
        }

        public static string NowText()
        {
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        private static readonly Regex Digits = new Regex(@"(\d+)");

        /// <summary>Natural order: "Pipe 2" before "Pipe 10", case-insensitive.</summary>
        public static int NaturalCompare(string a, string b)
        {
            string[] pa = Digits.Split((a ?? "").ToLowerInvariant());
            string[] pb = Digits.Split((b ?? "").ToLowerInvariant());
            int n = Math.Min(pa.Length, pb.Length);
            for (int i = 0; i < n; i++)
            {
                bool da = IsDigits(pa[i]), db = IsDigits(pb[i]);
                int c;
                if (da && db)
                {
                    c = CompareNumbers(pa[i], pb[i]);
                }
                else if (da != db)
                {
                    c = da ? -1 : 1;      // a number sorts before text, as in sm_store's (0, n) / (1, text) keys
                }
                else
                {
                    c = string.CompareOrdinal(pa[i], pb[i]);
                }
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

        private static int CompareNumbers(string a, string b)
        {
            string ta = a.TrimStart('0'), tb = b.TrimStart('0');
            if (ta.Length != tb.Length) return ta.Length.CompareTo(tb.Length);
            return string.CompareOrdinal(ta, tb);
        }

        public static readonly IComparer<string> Natural = Comparer<string>.Create(NaturalCompare);

        public static string Plural(int n, string word)
        {
            return n.ToString(CultureInfo.InvariantCulture) + " " + word + (n == 1 ? "" : "s");
        }

        /// <summary>Every word in keywords appears in text, case-insensitive.</summary>
        public static bool MatchesKeywords(string text, string keywords)
        {
            string hay = (text ?? "").ToLowerInvariant();
            foreach (string word in (keywords ?? "").ToLowerInvariant().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                if (hay.IndexOf(word, StringComparison.Ordinal) < 0) return false;
            return true;
        }

        // ------------------------------------------------------------------ rules over the collections

        public static Dictionary<string, int> UsageCounts(IEnumerable<Marriage> marriages)
        {
            var counts = new Dictionary<string, int>();
            foreach (Marriage m in marriages)
            {
                if (string.IsNullOrEmpty(m.TemplateId)) continue;
                int n;
                counts.TryGetValue(m.TemplateId, out n);
                counts[m.TemplateId] = n + 1;
            }
            return counts;
        }

        public static void ApplyUsage(IEnumerable<Template> templates, IEnumerable<Marriage> marriages)
        {
            Dictionary<string, int> counts = UsageCounts(marriages);
            foreach (Template t in templates)
            {
                int n;
                counts.TryGetValue(t.Id, out n);
                t.Used = n;
            }
        }

        public static bool IsCompatible(Template template, string srcCatId, string tgtCatId)
        {
            return (template.SrcCatId ?? "") == (srcCatId ?? "") && (template.TgtCatId ?? "") == (tgtCatId ?? "");
        }

        /// <summary>Templates that suit EVERY marriage given (all must share categories).</summary>
        public static List<Template> CompatibleTemplates(IEnumerable<Template> templates, IList<Marriage> marriages)
        {
            if (marriages == null || marriages.Count == 0) return new List<Template>();
            var pairs = new HashSet<string>(marriages.Select(m => (m.SrcCatId ?? "") + "\u0001" + (m.TgtCatId ?? "")));
            if (pairs.Count != 1) return new List<Template>();
            Marriage first = marriages[0];
            List<Template> outList = templates.Where(t => IsCompatible(t, first.SrcCatId, first.TgtCatId)).ToList();
            outList.Sort((a, b) => NaturalCompare(a.Name, b.Name));
            return outList;
        }

        public static Marriage PairExists(IEnumerable<Marriage> marriages, string srcUid, string tgtUid)
        {
            foreach (Marriage m in marriages)
                if (m.SrcUid == srcUid && m.TgtUid == tgtUid) return m;
            return null;
        }

        public static string UniqueName(string baseName, IEnumerable<string> existing)
        {
            var names = new HashSet<string>(existing.Select(n => (n ?? "").ToLowerInvariant()));
            baseName = (baseName ?? "").Trim();
            if (baseName.Length == 0) baseName = "Template";
            if (!names.Contains(baseName.ToLowerInvariant())) return baseName;
            int n = 2;
            while (true)
            {
                string cand = baseName + " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
                if (!names.Contains(cand.ToLowerInvariant())) return cand;
                n++;
            }
        }

        public static Template DuplicateTemplate(Template template, IEnumerable<string> existingNames)
        {
            Template t = template.Copy(false);
            t.Name = UniqueName(template.Name + " - Copy", existingNames);
            t.Modified = NowText();
            return t;
        }

        /// <summary>One source per target parameter. Returns ok and a reason / note.</summary>
        public static bool AddMapping(Template template, Mapping mapping, out string note)
        {
            note = "";
            if (string.IsNullOrEmpty(mapping.SrcName) || string.IsNullOrEmpty(mapping.TgtName))
            {
                note = "Pick a source and a target parameter first.";
                return false;
            }
            foreach (Mapping m in template.Mappings)
            {
                if (m.Key() == mapping.Key())
                {
                    note = "\"" + m.TgtName + "\" is already being written by \"" + m.SrcName + "\".";
                    return false;
                }
            }
            if (!StorageCompatible(mapping.SrcStorage, mapping.TgtStorage, out note)) return false;
            template.Mappings.Add(mapping);
            return true;
        }

        public sealed class MergeConflict
        {
            public string Target, Kept, Dropped;
        }

        /// <summary>
        /// Union of pushes into a copy of master. Master wins where both write the same target parameter.
        /// Throws ArgumentException on mismatched categories.
        /// </summary>
        public static Template MergeTemplates(Template master, IEnumerable<Template> others, out List<MergeConflict> conflicts)
        {
            Template merged = master.Copy(true);
            conflicts = new List<MergeConflict>();
            foreach (Template o in others)
            {
                if (!IsCompatible(o, master.SrcCatId, master.TgtCatId))
                    throw new ArgumentException("\"" + o.Name + "\" is " + o.CategoriesLabel() + ", not " + master.CategoriesLabel() +
                                                ". Only templates for the same categories can be merged.");
                foreach (Mapping m in o.Mappings)
                {
                    Mapping clash = merged.Mappings.FirstOrDefault(k => k.Key() == m.Key());
                    if (clash == null) merged.Mappings.Add(m.Copy());
                    else if (clash.SrcName != m.SrcName)
                        conflicts.Add(new MergeConflict { Target = m.TgtName, Kept = clash.SrcName, Dropped = m.SrcName });
                }
            }
            merged.Modified = NowText();
            return merged;
        }

        // ------------------------------------------------------------------ undo / redo helpers

        public static Dictionary<string, string> TemplateSnapshot(IEnumerable<Marriage> marriages)
        {
            var snap = new Dictionary<string, string>();
            foreach (Marriage m in marriages) snap[m.Id] = m.TemplateId;
            return snap;
        }

        /// <summary>Put template ids back from a snapshot; marriages since removed are skipped.</summary>
        public static int RestoreTemplates(IEnumerable<Marriage> marriages, Dictionary<string, string> snapshot)
        {
            int n = 0;
            foreach (Marriage m in marriages)
            {
                string tid;
                if (snapshot.TryGetValue(m.Id, out tid) && m.TemplateId != tid)
                {
                    m.TemplateId = tid;
                    n++;
                }
            }
            return n;
        }

        public static bool SnapshotEquals(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            foreach (var entry in a)
            {
                string other;
                if (!b.TryGetValue(entry.Key, out other) || other != entry.Value) return false;
            }
            return true;
        }

        public static List<Marriage> PendingMarriages(IEnumerable<Marriage> marriages)
        {
            return marriages.Where(m => m.Pending()).ToList();
        }

        /// <summary>
        /// After re-reading the model, carry staged (unapplied) template changes over onto the fresh records, so a reload
        /// never throws them away.
        /// </summary>
        public static int KeepStaged(IList<Marriage> fresh, IEnumerable<Marriage> old)
        {
            var staged = new Dictionary<string, string>();
            foreach (Marriage m in old)
                if (m.Pending()) staged[m.Id] = m.TemplateId;
            foreach (Marriage m in fresh)
            {
                m.AppliedTid = m.TemplateId;
                string tid;
                if (staged.TryGetValue(m.Id, out tid)) m.TemplateId = tid;
            }
            return fresh.Count(m => staged.ContainsKey(m.Id));
        }

        // ------------------------------------------------------------------ values: how a source parameter becomes a target parameter

        public const string SString = "String";
        public const string SDouble = "Double";
        public const string SInt = "Integer";
        public const string SId = "ElementId";

        private static readonly string[] Yes = { "yes", "y", "true", "1", "on", "x" };
        private static readonly string[] No = { "no", "n", "false", "0", "off", "" };

        public static string StorageLabel(string storage)
        {
            switch (storage ?? "")
            {
                case SString: return "Text";
                case SDouble: return "Number";
                case SInt: return "Integer";
                case SId: return "Element";
                default: return string.IsNullOrEmpty(storage) ? "?" : storage;
            }
        }

        /// <summary>Whether a push from src storage to tgt storage can work, with a note.</summary>
        public static bool StorageCompatible(string src, string tgt, out string note)
        {
            src = src ?? "";
            tgt = tgt ?? "";
            note = "";
            if (src.Length == 0 || tgt.Length == 0) return true;
            if (tgt == SId && src != SId)
            {
                note = "Only an element reference can be pushed into an element reference.";
                return false;
            }
            if (src == tgt) return true;
            if (tgt == SString) return true;
            if (src == SId)
            {
                note = "An element reference can only go into text or another element reference.";
                return false;
            }
            if (src == SString)
            {
                note = "Text is converted when pushed. A value that is not a number is reported, not written.";
                return true;
            }
            note = "Converted through the displayed value, in project units.";
            return true;
        }

        private static readonly Regex NumberRx = new Regex(@"[-+]?\d+(?:[.,]\d+)?");

        public static double? NumberIn(string text)
        {
            Match m = NumberRx.Match(text ?? "");
            if (!m.Success) return null;
            double v;
            if (double.TryParse(m.Groups[0].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
            return null;
        }

        /// <summary>Python's str() of a number, so a plain number pushed into text reads as it did in pyRevit.</summary>
        public static string NumberText(object raw)
        {
            if (raw == null) return "None";
            if (raw is double)
            {
                double d = (double)raw;
                if (!double.IsInfinity(d) && !double.IsNaN(d) && Math.Floor(d) == d && Math.Abs(d) < 1e16)
                    return d.ToString("0", CultureInfo.InvariantCulture) + ".0";
                return d.ToString("R", CultureInfo.InvariantCulture);
            }
            return Convert.ToString(raw, CultureInfo.InvariantCulture);
        }

        private static long RoundAway(double v)
        {
            return (long)Math.Round(v, MidpointRounding.AwayFromZero);
        }

        public const string AString = "string";
        public const string ADouble = "double";
        public const string AInt = "int";
        public const string AVString = "vstring";
        public const string AId = "id";
        public const string ASkip = "skip";

        /// <summary>
        /// Decide the write. Action is one of string, double, int, vstring, id, skip; payload is the value
        /// (string, double or long) and note says why a value is skipped or cleared.
        /// </summary>
        public static string PlanValue(ParamInfo src, string tgtStorage, bool clearEmpty, out object payload, out string note)
        {
            string s = src.Storage ?? "";
            string t = tgtStorage ?? "";
            payload = null;
            note = "";
            if (!src.HasValue)
            {
                if (clearEmpty && t == SString)
                {
                    payload = "";
                    note = "cleared (source empty)";
                    return AString;
                }
                note = "source has no value";
                return ASkip;
            }
            if (!StorageCompatible(s, t, out note)) return ASkip;
            note = "";

            string text = src.Text;
            string vstring = src.VString;
            object raw = src.Raw;

            if (t == SString)
            {
                if (s == SString)
                {
                    payload = text ?? "";
                    return AString;
                }
                if (s == SId)
                {
                    payload = !string.IsNullOrEmpty(src.Name) ? src.Name : (vstring ?? "");
                    return AString;
                }
                if (!string.IsNullOrEmpty(vstring))
                {
                    payload = vstring;
                    return AString;
                }
                payload = NumberText(raw);
                return AString;
            }

            if (t == SId) return AId;

            if (t == SDouble)
            {
                if (s == SDouble)
                {
                    payload = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                    return ADouble;
                }
                if (s == SInt)
                {
                    payload = Convert.ToInt64(raw, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                    return AVString;
                }
                // text: Revit parses it in project units
                if (NumberIn(text) == null)
                {
                    note = "\"" + (text ?? "") + "\" is not a number";
                    return ASkip;
                }
                payload = (text ?? "").Trim();
                return AVString;
            }

            if (t == SInt)
            {
                if (s == SInt)
                {
                    payload = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                    return AInt;
                }
                if (s == SDouble)
                {
                    double? num = !string.IsNullOrEmpty(vstring) ? NumberIn(vstring) : null;
                    if (num == null) num = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                    payload = RoundAway(num.Value);
                    return AInt;
                }
                string word = (text ?? "").Trim().ToLowerInvariant();
                if (word.Length > 0 && Yes.Contains(word))
                {
                    payload = 1L;
                    return AInt;
                }
                if (No.Contains(word))
                {
                    payload = 0L;
                    return AInt;
                }
                double? n = NumberIn(text);
                if (n == null)
                {
                    note = "\"" + (text ?? "") + "\" is not a whole number or yes / no";
                    return ASkip;
                }
                payload = RoundAway(n.Value);
                return AInt;
            }

            note = "unsupported parameter type";
            return ASkip;
        }

        /// <summary>current is read from the TARGET. True when the write would change nothing - those targets are never borrowed.</summary>
        public static bool AlreadyEqual(string action, object payload, ParamInfo current)
        {
            if (current == null) return false;
            try
            {
                if (action == AString) return (current.Text ?? "") == Convert.ToString(payload, CultureInfo.InvariantCulture);
                if (action == ADouble)
                    return current.Raw != null && Math.Abs(Convert.ToDouble(current.Raw, CultureInfo.InvariantCulture) - Convert.ToDouble(payload, CultureInfo.InvariantCulture)) < 1e-9;
                if (action == AInt)
                    return current.Raw != null && Convert.ToInt64(current.Raw, CultureInfo.InvariantCulture) == Convert.ToInt64(payload, CultureInfo.InvariantCulture);
                if (action == AVString)
                    return (current.VString ?? "").Trim() == (Convert.ToString(payload, CultureInfo.InvariantCulture) ?? "").Trim();
            }
            catch (Exception)
            {
            }
            return false;
        }

        public sealed class PlannedWrite
        {
            public long Owner;
            public string Name;
            public string Value;
            public int No;
        }

        /// <summary>
        /// {index: earlier marriage no} for writes that would put a DIFFERENT value where an earlier write already put one
        /// (a type parameter shared by two targets, or one target fed by two sources).
        /// </summary>
        public static Dictionary<int, int> FindConflicts(IList<PlannedWrite> writes)
        {
            var seen = new Dictionary<string, PlannedWrite>();
            var clashes = new Dictionary<int, int>();
            for (int i = 0; i < writes.Count; i++)
            {
                PlannedWrite w = writes[i];
                string key = w.Owner.ToString(CultureInfo.InvariantCulture) + "\u0001" + w.Name;
                PlannedWrite first;
                if (seen.TryGetValue(key, out first))
                {
                    if (first.Value != w.Value) clashes[i] = first.No;
                    continue;
                }
                seen[key] = w;
            }
            return clashes;
        }

        // ------------------------------------------------------------------ template library file (share across projects / ACC)

        public const string LibraryHeader = "# RevoBIM Schematic Marriage - Parameter Push Templates";

        public static string ExportTemplates(IEnumerable<Template> templates)
        {
            var blocks = new List<string> { LibraryHeader };
            foreach (Template t in templates)
            {
                blocks.Add("[template]");
                blocks.Add(t.ToText());
            }
            return string.Join("\n", blocks) + "\n";
        }

        public static List<Template> ImportTemplates(string text)
        {
            var outBlocks = new List<List<string>>();
            List<string> current = null;
            foreach (string raw in SplitLines(text))
            {
                string line = raw.Trim('\r');
                if (line.Trim() == "[template]")
                {
                    if (current != null) outBlocks.Add(current);
                    current = new List<string>();
                    continue;
                }
                if (current == null || line.StartsWith("#", StringComparison.Ordinal)) continue;
                current.Add(line);
            }
            if (current != null) outBlocks.Add(current);
            var templates = new List<Template>();
            foreach (List<string> lines in outBlocks)
            {
                Template t = Template.FromText(string.Join("\n", lines));
                if (!string.IsNullOrEmpty(t.Name)) templates.Add(t);
            }
            return templates;
        }

        public const string ImportNew = "new";
        public const string ImportUpdate = "update";
        public const string ImportRename = "rename";

        /// <summary>Same id updates in place; a different id with a clashing name is renamed.</summary>
        public static List<KeyValuePair<Template, string>> PlanImport(IEnumerable<Template> incoming, IEnumerable<Template> existing)
        {
            var byId = new Dictionary<string, Template>();
            foreach (Template t in existing) byId[t.Id] = t;
            var names = existing.Select(t => t.Name).ToList();
            var plan = new List<KeyValuePair<Template, string>>();
            foreach (Template t in incoming)
            {
                if (byId.ContainsKey(t.Id))
                {
                    plan.Add(new KeyValuePair<Template, string>(t, ImportUpdate));
                    continue;
                }
                var lower = new HashSet<string>(names.Select(n => (n ?? "").ToLowerInvariant()));
                if (lower.Contains((t.Name ?? "").ToLowerInvariant()))
                {
                    t.Name = UniqueName(t.Name + " (imported)", names);
                    plan.Add(new KeyValuePair<Template, string>(t, ImportRename));
                }
                else
                {
                    plan.Add(new KeyValuePair<Template, string>(t, ImportNew));
                }
                names.Add(t.Name);
            }
            return plan;
        }

        // ------------------------------------------------------------------ theme chip

        public static string NextTheme(string setting)
        {
            string[] order = { "follow", "dark", "light" };
            int i = Array.IndexOf(order, setting);
            return i < 0 ? "follow" : order[(i + 1) % 3];
        }

        public static string ThemeLabel(string setting, string resolved)
        {
            if (setting == "follow") return "Auto · " + (resolved == "dark" ? "Dark" : "Light");
            return setting == "dark" ? "Dark" : "Light";
        }
    }

    /// <summary>A marriage or a template: one DataStorage element each in the model.</summary>
    public interface ISmRecord
    {
        string Kind { get; }
        Autodesk.Revit.DB.ElementId StorageId { get; set; }
        string ToText();
    }

    /// <summary>A parameter value as read from Revit (sm_revit.read_param's dict).</summary>
    public sealed class ParamInfo
    {
        public string Storage = "";
        public bool HasValue;
        public string Text;
        public string VString;
        /// <summary>double, long or null.</summary>
        public object Raw;
        public string Name = "";
    }

    /// <summary>
    /// One source element married to one target element. Keyed by UniqueId, not ElementId: a UniqueId is stable for the
    /// life of the element in this model, which is all a marriage needs. The ElementId is shown but never stored as the key.
    /// </summary>
    public sealed class Marriage : ISmRecord
    {
        public string Kind
        {
            get { return SmStore.KindMarriage; }
        }

        public string Id = SmStore.NewId();
        public string SrcUid = "";
        public string TgtUid = "";
        public string SrcCatId = "";
        public string SrcCatName = "";
        public string TgtCatId = "";
        public string TgtCatName = "";
        public string TemplateId = "";
        public string Created = SmStore.NowText();

        // runtime only - never stored
        /// <summary>Template id as it is in the model; differs from TemplateId = staged.</summary>
        public string AppliedTid = "";
        public Autodesk.Revit.DB.ElementId StorageId { get; set; }
        public string SrcLabel = "", TgtLabel = "";
        public string SrcEid = "", TgtEid = "";
        public string SrcView = "", TgtView = "";
        public bool SrcMissing, TgtMissing;
        public string Status = "";
        /// <summary>"", ok, warn or bad.</summary>
        public string StatusKind = "";
        public int No;

        public List<KeyValuePair<string, string>> ToPairs()
        {
            return new List<KeyValuePair<string, string>>
            {
                P("id", Id), P("src", SrcUid), P("tgt", TgtUid),
                P("src_cat", SrcCatId), P("src_cat_name", SrcCatName),
                P("tgt_cat", TgtCatId), P("tgt_cat_name", TgtCatName),
                P("template", TemplateId), P("created", Created),
            };
        }

        internal static KeyValuePair<string, string> P(string k, string v)
        {
            return new KeyValuePair<string, string>(k, v ?? "");
        }

        public string ToText()
        {
            return SmStore.Serialize(ToPairs());
        }

        public static Marriage FromText(string text)
        {
            var p = SmStore.Parse(text);
            var m = new Marriage();
            string id = SmStore.First(p, "id");
            m.Id = string.IsNullOrEmpty(id) ? SmStore.NewId() : id;
            m.SrcUid = SmStore.First(p, "src");
            m.TgtUid = SmStore.First(p, "tgt");
            m.SrcCatId = SmStore.First(p, "src_cat");
            m.SrcCatName = SmStore.First(p, "src_cat_name");
            m.TgtCatId = SmStore.First(p, "tgt_cat");
            m.TgtCatName = SmStore.First(p, "tgt_cat_name");
            m.TemplateId = SmStore.First(p, "template");
            m.AppliedTid = m.TemplateId;
            m.Created = SmStore.First(p, "created");
            return m;
        }

        /// <summary>A template change staged in the window but not yet written to the model.</summary>
        public bool Pending()
        {
            return (TemplateId ?? "") != (AppliedTid ?? "");
        }

        /// <summary>Cell text for the marriage table.</summary>
        public string Value(string key)
        {
            switch (key)
            {
                case "src_cat": return SrcCatName;
                case "src": return SrcLabel;
                case "src_id": return SrcEid;
                case "tgt_cat": return TgtCatName;
                case "tgt": return TgtLabel;
                case "tgt_id": return TgtEid;
                case "status": return Status;
                default: return "";
            }
        }
    }

    /// <summary>Push one source parameter into one target parameter.</summary>
    public sealed class Mapping
    {
        public string SrcName, TgtName, TgtScope, SrcStorage, TgtStorage;

        public Mapping(string srcName = "", string tgtName = "", string tgtScope = "instance", string srcStorage = "", string tgtStorage = "")
        {
            SrcName = srcName ?? "";
            TgtName = tgtName ?? "";
            TgtScope = string.IsNullOrEmpty(tgtScope) ? "instance" : tgtScope;
            SrcStorage = srcStorage ?? "";
            TgtStorage = tgtStorage ?? "";
        }

        public string Key()
        {
            return TgtName + "\u0001" + TgtScope;
        }

        public string ToField()
        {
            return string.Join("\t", SmStore.Escape(SrcName), SmStore.Escape(TgtName), TgtScope, SrcStorage, TgtStorage);
        }

        public static Mapping FromField(string text)
        {
            var parts = new List<string>((text ?? "").Split('\t'));
            while (parts.Count < 5) parts.Add("");
            return new Mapping(SmStore.Unescape(parts[0]), SmStore.Unescape(parts[1]), string.IsNullOrEmpty(parts[2]) ? "instance" : parts[2],
                               parts[3], parts[4]);
        }

        public Mapping Copy()
        {
            return new Mapping(SrcName, TgtName, TgtScope, SrcStorage, TgtStorage);
        }

        public string Value(string key)
        {
            switch (key)
            {
                case "src": return SrcName;
                case "arrow": return "→";
                case "tgt": return TgtName;
                case "kind":
                    string note = SmStore.StorageLabel(SrcStorage) + " > " + SmStore.StorageLabel(TgtStorage);
                    return TgtScope == "type" ? "type param  " + note : note;
                default: return "";
            }
        }
    }

    /// <summary>A named set of parameter pushes for one source category to target category.</summary>
    public sealed class Template : ISmRecord
    {
        public string Kind
        {
            get { return SmStore.KindTemplate; }
        }

        public string Id = SmStore.NewId();
        public string Name = "";
        public string SrcCatId = "", SrcCatName = "";
        public string TgtCatId = "", TgtCatName = "";
        public List<Mapping> Mappings = new List<Mapping>();
        public bool ClearEmpty;
        public string Modified = SmStore.NowText();
        public Autodesk.Revit.DB.ElementId StorageId { get; set; }   // runtime only
        public int Used;                                             // runtime only

        public List<KeyValuePair<string, string>> ToPairs()
        {
            var pairs = new List<KeyValuePair<string, string>>
            {
                Marriage.P("id", Id), Marriage.P("name", Name),
                Marriage.P("src_cat", SrcCatId), Marriage.P("src_cat_name", SrcCatName),
                Marriage.P("tgt_cat", TgtCatId), Marriage.P("tgt_cat_name", TgtCatName),
                Marriage.P("clear_empty", ClearEmpty ? "1" : "0"),
                Marriage.P("modified", Modified),
            };
            foreach (Mapping m in Mappings) pairs.Add(Marriage.P("map", m.ToField()));
            return pairs;
        }

        public string ToText()
        {
            return SmStore.Serialize(ToPairs());
        }

        public static Template FromPairs(List<KeyValuePair<string, string>> p)
        {
            var t = new Template();
            string id = SmStore.First(p, "id");
            t.Id = string.IsNullOrEmpty(id) ? SmStore.NewId() : id;
            t.Name = SmStore.First(p, "name");
            t.SrcCatId = SmStore.First(p, "src_cat");
            t.SrcCatName = SmStore.First(p, "src_cat_name");
            t.TgtCatId = SmStore.First(p, "tgt_cat");
            t.TgtCatName = SmStore.First(p, "tgt_cat_name");
            t.ClearEmpty = SmStore.First(p, "clear_empty") == "1";
            t.Modified = SmStore.First(p, "modified");
            t.Mappings = p.Where(kv => kv.Key == "map").Select(kv => Mapping.FromField(kv.Value)).ToList();
            return t;
        }

        public static Template FromText(string text)
        {
            return FromPairs(SmStore.Parse(text));
        }

        public Template Copy(bool keepId)
        {
            Template t = FromText(ToText());
            if (!keepId) t.Id = SmStore.NewId();
            t.StorageId = keepId ? StorageId : null;
            t.Used = keepId ? Used : 0;
            return t;
        }

        public string CategoriesLabel()
        {
            return SrcCatName + "  >  " + TgtCatName;
        }

        public string Value(string key)
        {
            switch (key)
            {
                case "name": return Name;
                case "src_cat": return SrcCatName;
                case "tgt_cat": return TgtCatName;
                case "params": return Mappings.Count.ToString(CultureInfo.InvariantCulture);
                case "used": return Used.ToString(CultureInfo.InvariantCulture);
                default: return "";
            }
        }
    }

    /// <summary>
    /// Snapshots, not commands: each step is (label, before, after) and the caller restores whichever side it is handed.
    /// A step that changes nothing is not recorded. merge folds a run of steps with the same label (typing a name) into
    /// one, and drops it if the run ends where it started.
    /// </summary>
    public sealed class UndoStack<T>
    {
        private sealed class Step
        {
            public string Label;
            public T Before, After;
        }

        private readonly int limit;
        private readonly Func<T, T, bool> same;
        private List<Step> done = new List<Step>();
        private readonly List<Step> undone = new List<Step>();

        public UndoStack(Func<T, T, bool> same, int limit = 200)
        {
            this.same = same;
            this.limit = limit;
        }

        public bool Push(string label, T before, T after, bool merge = false)
        {
            if (same(before, after)) return false;
            if (merge && done.Count > 0 && done[done.Count - 1].Label == label)
            {
                Step last = done[done.Count - 1];
                if (same(last.Before, after)) done.RemoveAt(done.Count - 1);
                else done[done.Count - 1] = new Step { Label = label, Before = last.Before, After = after };
            }
            else
            {
                done.Add(new Step { Label = label, Before = before, After = after });
                if (done.Count > limit) done = done.Skip(done.Count - limit).ToList();
            }
            undone.Clear();
            return true;
        }

        /// <summary>The label and the state to restore, or false.</summary>
        public bool Undo(out string label, out T state)
        {
            label = "";
            state = default(T);
            if (done.Count == 0) return false;
            Step step = done[done.Count - 1];
            done.RemoveAt(done.Count - 1);
            undone.Add(step);
            label = step.Label;
            state = step.Before;
            return true;
        }

        public bool Redo(out string label, out T state)
        {
            label = "";
            state = default(T);
            if (undone.Count == 0) return false;
            Step step = undone[undone.Count - 1];
            undone.RemoveAt(undone.Count - 1);
            done.Add(step);
            label = step.Label;
            state = step.After;
            return true;
        }

        public bool CanUndo
        {
            get { return done.Count > 0; }
        }

        public bool CanRedo
        {
            get { return undone.Count > 0; }
        }

        public string NextUndoLabel
        {
            get { return done.Count > 0 ? done[done.Count - 1].Label : ""; }
        }

        public string NextRedoLabel
        {
            get { return undone.Count > 0 ? undone[undone.Count - 1].Label : ""; }
        }

        public void Clear()
        {
            done.Clear();
            undone.Clear();
        }
    }
}
