using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.Tools.NightShift
{
    /// <summary>
    /// RevoBIM Night Shift: what the app (RevoBIM.NightShift) and the Revit it starts have to agree on. Compiled into both, so it must
    /// never reference the Revit API. Everything is kept as plain key=value text, as the other tools do.
    /// </summary>
    public static class Ns
    {
        /// <summary>Set only on the Revit the app starts: the job folder it was started for.</summary>
        public const string EnvironmentName = "REVOBIM_NIGHTSHIFT_JOB";
        /// <summary>Set only on the Revit a wake-up starts: the job folder. That Revit is an ordinary one, ribbon and all, and stays open.</summary>
        public const string WakeName = "REVOBIM_NIGHTSHIFT_WAKE";
        /// <summary>Set to 1 by the app when an add-in Revit has not loaded before is to be answered Always Load (its setting).</summary>
        public const string AlwaysLoadName = "REVOBIM_NIGHTSHIFT_ALWAYSLOAD";
        /// <summary>The first add-in that knows what to do with a job. An older one would just open as an ordinary Revit.</summary>
        public static readonly Version FirstAddin = new Version(0, 143, 0);
        /// <summary>The first add-in that knows a wake-up.</summary>
        public static readonly Version FirstWake = new Version(0, 161, 0);
        /// <summary>The first add-in that knows the filter of workset names.</summary>
        public static readonly Version FirstFilter = new Version(0, 163, 0);

        internal static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>Where everything is kept. The selftest points it somewhere else.</summary>
        public static string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "NightShift");
        public static string Work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "NightShift");

        public static string Shifts { get { return Path.Combine(Home, "shifts"); } }
        /// <summary>One file for each model the Night Shift button in Revit was pressed in: what the app can offer for it.</summary>
        public static string Cards { get { return Path.Combine(Home, "models"); } }
        public static string Runs { get { return Path.Combine(Home, "runs"); } }
        public static string Jobs { get { return Path.Combine(Work, "jobs"); } }

        /// <summary>Written beside the real file and swapped in, so nobody reads half of one.</summary>
        internal static bool Save(string path, Dictionary<string, string> values)
        {
            string fresh = path + ".new";
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    I2rJob.WriteStore(fresh, values);
                    if (File.Exists(path)) File.Replace(fresh, path, null);
                    else File.Move(fresh, path);
                    return true;
                }
                catch (Exception) { Thread.Sleep(20); } // the other side is reading it
            }
            return false;
        }

        /// <summary>
        /// The answers to try, in turn, to a question Revit asks in a Revit that Night Shift started. Links that cannot be found: carry on
        /// without them. An add-in Revit has not loaded before: Always Load when that setting is on, and otherwise left for the user, never
        /// Do Not Load. Anything else is told OK, or failing that Cancel or Close.
        /// </summary>
        public static int[] Answers(string dialogId)
        {
            if (dialogId == "TaskDialog_Unresolved_References") return new[] { 1002, 1 };
            if (dialogId.StartsWith("TaskDialog_Security_", StringComparison.Ordinal)) return Environment.GetEnvironmentVariable(AlwaysLoadName) == "1" ? new[] { 1001 } : new int[0];
            return new[] { 1, 2, 8 };
        }
        /// <summary>The same file name each time for the same model, whatever is in its path.</summary>
        public static string FileKey(string key)
        {
            ulong hash = 14695981039346656037;
            foreach (char c in (key ?? "").ToLowerInvariant()) hash = unchecked((hash ^ c) * 1099511628211);
            return hash.ToString("x16", Inv);
        }

        /// <summary>Each model's worksets as last seen, by id and name, so they can be chosen before it opens without asking Autodesk Docs first.</summary>
        public static string WorksetsFile(NsModel model) { return Path.Combine(Home, "worksets", FileKey(model.Key) + ".txt"); }

        /// <summary>The worksets kept for a model, id and name, or null when none are.</summary>
        public static List<KeyValuePair<int, string>> KeptWorksets(NsModel model)
        {
            Dictionary<string, string> values = I2rJob.ReadStore(WorksetsFile(model));
            if (values == null || !values.ContainsKey("count")) return null;
            var found = new List<KeyValuePair<int, string>>();
            for (int index = 0; index < Number(values, "count"); index++) found.Add(new KeyValuePair<int, string>(Number(values, "id." + Put(index)), Text(values, "name." + Put(index))));
            return found;
        }

        public static void KeepWorksets(NsModel model, List<KeyValuePair<int, string>> worksets)
        {
            var values = new Dictionary<string, string> { ["model"] = model.Name, ["seen"] = DateTime.Now.ToString("s", Inv), ["count"] = Put(worksets.Count) };
            for (int index = 0; index < worksets.Count; index++)
            {
                values["id." + Put(index)] = Put(worksets[index].Key);
                values["name." + Put(index)] = worksets[index].Value;
            }
            Save(WorksetsFile(model), values);
        }

        internal static string Text(Dictionary<string, string> values, string key, string otherwise = "") { return values.TryGetValue(key, out string value) ? value : otherwise; }
        internal static bool Flag(Dictionary<string, string> values, string key, bool otherwise = false) { return values.TryGetValue(key, out string value) ? value == "1" : otherwise; }
        internal static int Number(Dictionary<string, string> values, string key, int otherwise = 0) { return values.TryGetValue(key, out string value) && int.TryParse(value, NumberStyles.Integer, Inv, out int number) ? number : otherwise; }
        internal static string Put(bool value) { return value ? "1" : "0"; }
        internal static string Put(int value) { return value.ToString(Inv); }
        internal static string Join(IEnumerable<string> parts) { return string.Join("\t", parts); }
        internal static List<string> Split(string text) { return (text ?? "").Split(new[] { '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList(); }
        internal static string Plural(int count, string what) { return count.ToString("N0", Inv) + " " + what + (count == 1 ? "" : "s"); }
    }

    /// <summary>One line of "which sheets": a parameter, how to compare it and the values, which are separated by semicolons.</summary>
    public sealed class NsRule
    {
        public const string Is = "is", Not = "not", Has = "has", Starts = "starts";
        /// <summary>Not a parameter: the sheet sets a sheet is in.</summary>
        public const string SheetSet = "Sheet Set";
        public static readonly List<KeyValuePair<string, string>> Ways = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>(Is, "is"), new KeyValuePair<string, string>(Not, "is not"),
            new KeyValuePair<string, string>(Has, "contains"), new KeyValuePair<string, string>(Starts, "starts with"),
        };

        public string Field = "", Way = Is, Values = "";

        public List<string> Wanted() { return (Values ?? "").Split(';').Select(value => value.Trim()).Where(value => value.Length > 0).ToList(); }

        /// <summary>Whether something with these values is in. A rule with no value to look for lets everything through.</summary>
        public bool Allows(IEnumerable<string> found)
        {
            List<string> wanted = Wanted(), have = found.Select(value => (value ?? "").Trim()).ToList();
            if (wanted.Count == 0) return true;
            bool Any(Func<string, string, bool> same) { return have.Any(one => wanted.Any(other => same(one, other))); }
            switch (Way)
            {
                case Not: return !Any((one, other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase));
                case Has: return Any((one, other) => one.IndexOf(other, StringComparison.OrdinalIgnoreCase) >= 0);
                case Starts: return Any((one, other) => one.StartsWith(other, StringComparison.OrdinalIgnoreCase));
                default: return Any((one, other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase));
            }
        }

        public override string ToString() { return Field + " " + Ways.First(way => way.Key == Way).Value + " " + string.Join(" or ", Wanted()); }
    }

    /// <summary>One thing to do in the open model.</summary>
    public sealed class NsRoutine
    {
        public const string ProSheets = "prosheets", Ifc = "ifc", Nwc = "nwc", Health = "health";
        public static readonly List<KeyValuePair<string, string>> Kinds = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>(ProSheets, "Pro Sheets"), new KeyValuePair<string, string>(Ifc, "IFC Export"),
            new KeyValuePair<string, string>(Nwc, "NWC Export"), new KeyValuePair<string, string>(Health, "Model health check"),
        };

        public string Kind = ProSheets;
        /// <summary>The Pro Sheets template: its name, and its file on this computer. With no file, the one of that name kept in the model.</summary>
        public string Template = "", TemplateFile = "";
        /// <summary>The IFC setup, by the name Pro Sheets and IFC Export show.</summary>
        public string Setup = "";
        /// <summary>Where to. For Pro Sheets, instead of the template's root folder; "" keeps the template's.</summary>
        public string Folder = "";
        public string FileName = "{Project File Name} - {View Name}";
        public List<NsRule> Rules = new List<NsRule>();
        /// <summary>One of the rules is enough. Otherwise all of them have to allow a sheet or view.</summary>
        public bool AnyRule;
        /// <summary>Sheets in one of these saved sheet sets only; none means every sheet. The rules then choose among them.</summary>
        public List<string> Sets = new List<string>();
        /// <summary>The same for the sets that are ticked in the model's Publish Settings on the night.</summary>
        public bool Published;

        public string KindName { get { return Kinds.First(kind => kind.Key == Kind).Value; } }

        /// <summary>What is missing before it can run, or "".</summary>
        public string Problem()
        {
            if (Kind == ProSheets && Template.Length == 0) return "Choose a Pro Sheets template.";
            if (Rules.Any(rule => rule.Field.Trim().Length == 0 && rule.Wanted().Count > 0)) return "One of the rules has no parameter.";
            if (Rules.Any(rule => rule.Field.Trim().Length > 0 && rule.Wanted().Count == 0)) return "The rule on " + Rules.First(rule => rule.Field.Trim().Length > 0 && rule.Wanted().Count == 0).Field + " has no value.";
            if (Kind == Ifc || Kind == Nwc)
            {
                if (Rules.Count == 0) return "Say which 3D views, with at least one rule.";
                if (Folder.Trim().Length == 0) return "Choose a folder to save to.";
                if (FileName.Trim().Length == 0) return "Give a file name.";
            }
            return "";
        }

        public override string ToString()
        {
            string text = KindName;
            if (Kind == ProSheets) text += ": " + (Template.Length == 0 ? "no template yet" : Template);
            else if (Kind == Ifc && Setup.Length > 0) text += ": " + Setup;
            else if (Kind == Nwc && Template.Length > 0) text += ": " + Template;
            return text;
        }

        /// <summary>The second line in a list: which, and where to.</summary>
        public string Detail()
        {
            if (Kind == Health) return "Warnings, views, links and other counts, compared with the last run";
            string which = Rules.Count == 0 ? (Kind == ProSheets ? "every sheet" : "no views chosen") : string.Join(AnyRule ? ", or " : ", and ", Rules.Select(rule => rule.ToString()));
            List<string> sets = (Published ? new[] { "the published sets" } : Array.Empty<string>()).Concat(Sets).ToList();
            if (sets.Count > 0) which = "sheet sets: " + string.Join(", ", sets) + (Rules.Count > 0 ? "; of those, " + which : "");
            string where = Folder.Trim().Length > 0 ? Folder.Trim() : Kind == ProSheets ? "the template's folder" : "no folder chosen";
            return which + "  >  " + where;
        }

        internal void Write(Dictionary<string, string> values, string at)
        {
            values[at + "kind"] = Kind;
            values[at + "template"] = Template;
            values[at + "template_file"] = TemplateFile;
            values[at + "setup"] = Setup;
            values[at + "folder"] = Folder;
            values[at + "file"] = FileName;
            values[at + "sets"] = Ns.Join(Sets);
            values[at + "published"] = Ns.Put(Published);
            values[at + "any_rule"] = Ns.Put(AnyRule);
            values[at + "rules"] = Ns.Put(Rules.Count);
            for (int index = 0; index < Rules.Count; index++)
            {
                values[at + "rule." + Ns.Put(index) + ".field"] = Rules[index].Field;
                values[at + "rule." + Ns.Put(index) + ".way"] = Rules[index].Way;
                values[at + "rule." + Ns.Put(index) + ".values"] = Rules[index].Values;
            }
        }

        internal static NsRoutine Read(Dictionary<string, string> values, string at)
        {
            var routine = new NsRoutine
            {
                Kind = Ns.Text(values, at + "kind"), Template = Ns.Text(values, at + "template"), TemplateFile = Ns.Text(values, at + "template_file"),
                Setup = Ns.Text(values, at + "setup"), Folder = Ns.Text(values, at + "folder"), FileName = Ns.Text(values, at + "file"),
                Sets = Ns.Split(Ns.Text(values, at + "sets")), Published = Ns.Flag(values, at + "published"), AnyRule = Ns.Flag(values, at + "any_rule"),
            };
            if (Kinds.All(kind => kind.Key != routine.Kind)) return null; // from a later version
            for (int index = 0; index < Ns.Number(values, at + "rules"); index++)
            {
                string rule = at + "rule." + Ns.Put(index) + ".", way = Ns.Text(values, rule + "way");
                routine.Rules.Add(new NsRule { Field = Ns.Text(values, rule + "field"), Way = NsRule.Ways.Any(one => one.Key == way) ? way : NsRule.Is, Values = Ns.Text(values, rule + "values") });
            }
            return routine;
        }
    }

    /// <summary>A model to open: a file, or a model on Autodesk Docs by its two ids.</summary>
    public sealed class NsModel
    {
        public string Name = "", Path = "", Region = "", Project = "", Model = "";
        public bool IsCloud { get { return Model.Length > 0; } }
        public string Key { get { return IsCloud ? Project + "/" + Model : Path; } }
        public string Where { get { return IsCloud ? "Autodesk Docs" : Path; } }

        internal void Write(Dictionary<string, string> values, string at)
        {
            values[at + "name"] = Name;
            values[at + "path"] = Path;
            values[at + "region"] = Region;
            values[at + "project"] = Project;
            values[at + "model"] = Model;
        }

        internal static NsModel Read(Dictionary<string, string> values, string at)
        {
            return new NsModel { Name = Ns.Text(values, at + "name"), Path = Ns.Text(values, at + "path"), Region = Ns.Text(values, at + "region"), Project = Ns.Text(values, at + "project"), Model = Ns.Text(values, at + "model") };
        }
    }

    /// <summary>When, which Revit, which models, what to do in each and how to leave them.</summary>
    public sealed class NsShift
    {
        public const string Once = "once", Daily = "daily", Weekly = "weekly", Monthly = "monthly";
        public const string AllOpen = "all", AllClosed = "none", LastViewed = "last", Only = "only", Filter = "filter";
        /// <summary>How the filter of workset names works: those whose name contains one of the words are opened, or those whose name contains none of them.</summary>
        public const string Contains = "has", Lacks = "lacks";
        /// <summary>Open: a wake-up. The models are left open in Revit for whoever is at the computer.</summary>
        public const string Sync = "sync", Discard = "discard", Open = "open";
        /// <summary>The colours a wake-up's button can be, by the name of the brush in the theme.</summary>
        public static readonly List<KeyValuePair<string, string>> Accents = new List<KeyValuePair<string, string>>
        {
            new KeyValuePair<string, string>("blue", "Blue"), new KeyValuePair<string, string>("green", "Green"), new KeyValuePair<string, string>("orange", "Orange"),
            new KeyValuePair<string, string>("purple", "Purple"), new KeyValuePair<string, string>("red", "Red"), new KeyValuePair<string, string>("teal", "Teal"),
        };
        public const string Offer = "offer", Ask = "ask", Sleep = "sleep", Nothing = "nothing";

        public string Id = Guid.NewGuid().ToString("N").Substring(0, 10);
        public string Name = "";
        public bool On = true;
        public string Year = "";

        public string Repeat = Weekly;
        /// <summary>Minutes past midnight.</summary>
        public int Time = 22 * 60;
        public DateTime Date = DateTime.Today;
        /// <summary>Bit 0 is Sunday, as DayOfWeek counts.</summary>
        public int Days = 0x3E;
        /// <summary>1 to 28, or 31 for the last day, whatever its number.</summary>
        public int DayOfMonth = 1;
        public bool Wake = true;
        /// <summary>Run as soon as it can if the computer was off at the time.</summary>
        public bool CatchUp;

        public List<NsModel> Models = new List<NsModel>();
        public string Worksets = AllOpen;
        public string WorksetNames = "";
        /// <summary>Words separated by semicolons, such as LINK; Shared. Case does not matter.</summary>
        public string WorksetFilter = "";
        public string WorksetWay = Lacks;
        public List<NsRoutine> Routines = new List<NsRoutine>();

        public string Finish = Sync;
        public string Comment = "RevoBIM Night Shift";
        public bool Compact;
        /// <summary>Leave a model out when its file has not changed since the last run that went well.</summary>
        public bool OnlyChanged;
        public int LimitMinutes = 240;
        public int Retries = 1;
        public bool ShowRevit;

        public string After = Offer;
        public int Countdown = 5;

        /// <summary>Shown as a button of its own at the top of the app: a wake-up.</summary>
        public bool Tile;
        /// <summary>The button's picture, a copy the app keeps in its own folder; "" for the name's first letters.</summary>
        public string Picture = "";
        public string Accent = "blue";

        public string FilePath { get { return System.IO.Path.Combine(Ns.Shifts, Id + ".txt"); } }
        /// <summary>A wake-up that leaves Revit open with the models, rather than closing it at the end.</summary>
        public bool KeepsOpen { get { return Finish == Open; } }

        /// <summary>A new wake-up: weekday mornings, switched off until it is given a time, every workset open.</summary>
        public static NsShift NewWakeUp()
        {
            return new NsShift { Tile = true, On = false, Finish = Open, After = Nothing, Time = 7 * 60 + 30, Repeat = Weekly, Days = 0x3E, Worksets = AllOpen, Comment = "RevoBIM Night Shift", Retries = 0 };
        }

        /// <summary>Up to two letters for a button with no picture: "Hospital Phase 2" is HP.</summary>
        public string Initials()
        {
            List<string> words = (Name ?? "").Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries).Where(word => char.IsLetterOrDigit(word[0])).ToList();
            if (words.Count == 0) return "?";
            return (words.Count == 1 ? words[0].Substring(0, Math.Min(2, words[0].Length)) : words[0].Substring(0, 1) + words[1].Substring(0, 1)).ToUpperInvariant();
        }

        public Dictionary<string, string> Write()
        {
            var values = new Dictionary<string, string>
            {
                ["id"] = Id, ["name"] = Name, ["on"] = Ns.Put(On), ["year"] = Year, ["repeat"] = Repeat, ["time"] = Ns.Put(Time),
                ["date"] = Date.ToString("yyyy-MM-dd", Ns.Inv), ["days"] = Ns.Put(Days), ["day_of_month"] = Ns.Put(DayOfMonth), ["wake"] = Ns.Put(Wake), ["catch_up"] = Ns.Put(CatchUp),
                ["worksets"] = Worksets, ["workset_names"] = WorksetNames, ["workset_filter"] = WorksetFilter, ["workset_way"] = WorksetWay, ["finish"] = Finish, ["comment"] = Comment, ["compact"] = Ns.Put(Compact), ["only_changed"] = Ns.Put(OnlyChanged),
                ["limit"] = Ns.Put(LimitMinutes), ["retries"] = Ns.Put(Retries), ["show"] = Ns.Put(ShowRevit), ["after"] = After, ["countdown"] = Ns.Put(Countdown),
                ["models"] = Ns.Put(Models.Count), ["routines"] = Ns.Put(Routines.Count), ["tile"] = Ns.Put(Tile), ["picture"] = Picture, ["accent"] = Accent,
            };
            for (int index = 0; index < Models.Count; index++) Models[index].Write(values, "model." + Ns.Put(index) + ".");
            for (int index = 0; index < Routines.Count; index++) Routines[index].Write(values, "routine." + Ns.Put(index) + ".");
            return values;
        }

        public static NsShift Read(Dictionary<string, string> values)
        {
            var plain = new NsShift();
            var shift = new NsShift
            {
                Id = Ns.Text(values, "id", plain.Id), Name = Ns.Text(values, "name"), On = Ns.Flag(values, "on"), Year = Ns.Text(values, "year"),
                Repeat = Ns.Text(values, "repeat", plain.Repeat), Time = Math.Max(0, Math.Min(1439, Ns.Number(values, "time", plain.Time))),
                Days = Ns.Number(values, "days", plain.Days) & 0x7F, DayOfMonth = Ns.Number(values, "day_of_month", 1) > 28 ? 31 : Math.Max(1, Ns.Number(values, "day_of_month", 1)),
                Wake = Ns.Flag(values, "wake", true), CatchUp = Ns.Flag(values, "catch_up"), Worksets = Ns.Text(values, "worksets", AllOpen), WorksetNames = Ns.Text(values, "workset_names"), WorksetFilter = Ns.Text(values, "workset_filter"), WorksetWay = Ns.Text(values, "workset_way", Lacks) == Contains ? Contains : Lacks,
                Finish = Ns.Text(values, "finish", Discard), Comment = Ns.Text(values, "comment"), Compact = Ns.Flag(values, "compact"), OnlyChanged = Ns.Flag(values, "only_changed"),
                LimitMinutes = Math.Max(5, Ns.Number(values, "limit", plain.LimitMinutes)), Retries = Math.Max(0, Math.Min(3, Ns.Number(values, "retries", 1))), ShowRevit = Ns.Flag(values, "show"),
                After = Ns.Text(values, "after", Nothing), Countdown = Math.Max(1, Math.Min(60, Ns.Number(values, "countdown", 5))),
                Tile = Ns.Flag(values, "tile"), Picture = Ns.Text(values, "picture"), Accent = Ns.Text(values, "accent", "blue"),
            };
            if (Accents.All(accent => accent.Key != shift.Accent)) shift.Accent = "blue";
            if (DateTime.TryParseExact(Ns.Text(values, "date"), "yyyy-MM-dd", Ns.Inv, DateTimeStyles.None, out DateTime date)) shift.Date = date;
            for (int index = 0; index < Ns.Number(values, "models"); index++) shift.Models.Add(NsModel.Read(values, "model." + Ns.Put(index) + "."));
            for (int index = 0; index < Ns.Number(values, "routines"); index++)
            {
                NsRoutine routine = NsRoutine.Read(values, "routine." + Ns.Put(index) + ".");
                if (routine != null) shift.Routines.Add(routine);
            }
            return shift;
        }

        public NsShift Copy() { return Read(Write()); }

        public bool Store() { return Ns.Save(FilePath, Write()); }

        public static NsShift Load(string id)
        {
            Dictionary<string, string> values = I2rJob.ReadStore(System.IO.Path.Combine(Ns.Shifts, id + ".txt"));
            return values == null ? null : Read(values);
        }

        public static List<NsShift> All()
        {
            if (!Directory.Exists(Ns.Shifts)) return new List<NsShift>();
            return Directory.GetFiles(Ns.Shifts, "*.txt").Select(I2rJob.ReadStore).Where(values => values != null && values.ContainsKey("id")).Select(Read)
                            .OrderBy(shift => shift.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>What has to be put right before it can run, or "".</summary>
        public string Problem()
        {
            if (Name.Trim().Length == 0) return Tile ? "Give the wake-up a name." : "Give the shift a name.";
            if (Year.Length == 0) return "Choose the Revit to use.";
            if (Repeat == Weekly && Days == 0) return "Tick at least one day of the week.";
            if (Models.Count == 0) return "Add at least one model.";
            if (Worksets == Only && WorksetNames.Split(';').All(name => name.Trim().Length == 0)) return "Name the worksets to open.";
            if (Worksets == Filter && FilterWords().Count == 0) return "Say what the names of the worksets contain.";
            if (Routines.Count == 0 && !KeepsOpen) return "Add at least one routine.";
            NsRoutine bad = Routines.FirstOrDefault(routine => routine.Problem().Length > 0);
            return bad == null ? "" : bad.KindName + ": " + bad.Problem();
        }

        public List<string> FilterWords() { return (WorksetFilter ?? "").Split(';').Select(word => word.Trim()).Where(word => word.Length > 0).ToList(); }

        /// <summary>Whether the filter opens a workset of this name.</summary>
        public bool Opens(string workset)
        {
            bool has = FilterWords().Any(word => (workset ?? "").IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
            return WorksetWay == Contains ? has : !has;
        }

        /// <summary>The worksets in words, for the log and the lists.</summary>
        public string WorksetsText()
        {
            switch (Worksets)
            {
                case AllClosed: return "all worksets closed";
                case LastViewed: return "worksets as last viewed";
                case Only: return "only " + WorksetNames;
                case Filter: return "worksets whose name " + (WorksetWay == Contains ? "contains " : "does not contain ") + string.Join(" or ", FilterWords());
                default: return "all worksets open";
            }
        }

        /// <summary>The first add-in that can do all this shift asks: an older one would open every workset for a filter it does not know.</summary>
        public Version NeedsAddin { get { return Worksets == Filter ? Ns.FirstFilter : KeepsOpen ? Ns.FirstWake : Ns.FirstAddin; } }

        /// <summary>The next time it runs after a moment, or null when it never does again.</summary>
        public DateTime? Next(DateTime after)
        {
            if (!On) return null;
            if (Repeat == Once)
            {
                DateTime only = Date.Date.AddMinutes(Time);
                return only > after ? only : (DateTime?)null;
            }
            for (int ahead = 0; ahead <= 366; ahead++)
            {
                DateTime at = after.Date.AddDays(ahead).AddMinutes(Time);
                if (at <= after) continue;
                if (Repeat == Daily || Repeat == Weekly && (Days & 1 << (int)at.DayOfWeek) != 0 || Repeat == Monthly && at.Day == Math.Min(DayOfMonth, DateTime.DaysInMonth(at.Year, at.Month))) return at;
            }
            return null;
        }

        public string TimeText { get { return (Time / 60).ToString("00", Ns.Inv) + ":" + (Time % 60).ToString("00", Ns.Inv); } }

        public string When()
        {
            switch (Repeat)
            {
                case Once: return Date.ToString("ddd d MMM yyyy") + " at " + TimeText;
                case Daily: return "Every day at " + TimeText;
                case Monthly: return (DayOfMonth > 28 ? "Last day" : "Day " + Ns.Put(DayOfMonth)) + " of each month at " + TimeText;
                default:
                    if (Days == 0x7F) return "Every day at " + TimeText;
                    if (Days == 0x3E) return "Monday to Friday at " + TimeText;
                    return string.Join(", ", new[] { 1, 2, 3, 4, 5, 6, 0 }.Where(day => (Days & 1 << day) != 0).Select(day => ((DayOfWeek)day).ToString().Substring(0, 3))) + " at " + TimeText;
            }
        }
    }

    /// <summary>What the add-in writes down about a model for the app to offer: its path or ids, sheets' parameters, 3D views, templates and setups.</summary>
    public sealed class NsCard
    {
        public NsModel Model = new NsModel();
        public string Year = "";
        public DateTime Seen;
        public List<string> Worksets = new List<string>(), Views = new List<string>(), Templates = new List<string>(), Setups = new List<string>();
        /// <summary>The saved sheet sets, and those of them ticked in Publish Settings.</summary>
        public List<string> Sets = new List<string>(), Published = new List<string>();
        /// <summary>The sheets' parameters and the values in use, for the rules.</summary>
        public Dictionary<string, List<string>> Fields = new Dictionary<string, List<string>>();

        public string Store()
        {
            var values = new Dictionary<string, string>
            {
                ["year"] = Year, ["seen"] = DateTime.Now.ToString("s", Ns.Inv), ["worksets"] = Ns.Join(Worksets), ["views"] = Ns.Join(Views), ["templates"] = Ns.Join(Templates), ["setups"] = Ns.Join(Setups),
                ["sets"] = Ns.Join(Sets), ["published"] = Ns.Join(Published), ["fields"] = Ns.Put(Fields.Count),
            };
            Model.Write(values, "model.");
            int index = 0;
            foreach (var field in Fields)
            {
                values["field." + Ns.Put(index) + ".name"] = field.Key;
                values["field." + Ns.Put(index++) + ".values"] = Ns.Join(field.Value);
            }
            string path = Path.Combine(Ns.Cards, Ns.FileKey(Model.Key) + ".txt");
            return Ns.Save(path, values) ? path : "";
        }


        public static NsCard Read(string path)
        {
            Dictionary<string, string> values = I2rJob.ReadStore(path);
            if (values == null) return null;
            var card = new NsCard
            {
                Year = Ns.Text(values, "year"), Worksets = Ns.Split(Ns.Text(values, "worksets")), Views = Ns.Split(Ns.Text(values, "views")), Templates = Ns.Split(Ns.Text(values, "templates")),
                Setups = Ns.Split(Ns.Text(values, "setups")), Sets = Ns.Split(Ns.Text(values, "sets")), Published = Ns.Split(Ns.Text(values, "published")), Model = NsModel.Read(values, "model."),
            };
            DateTime.TryParse(Ns.Text(values, "seen"), Ns.Inv, DateTimeStyles.None, out card.Seen);
            for (int index = 0; index < Ns.Number(values, "fields"); index++) card.Fields[Ns.Text(values, "field." + Ns.Put(index) + ".name")] = Ns.Split(Ns.Text(values, "field." + Ns.Put(index) + ".values"));
            return card;
        }

        public static List<NsCard> All()
        {
            if (!Directory.Exists(Ns.Cards)) return new List<NsCard>();
            return Directory.GetFiles(Ns.Cards, "*.txt").Select(Read).Where(card => card != null && card.Model.Key.Length > 0).OrderByDescending(card => card.Seen).ToList();
        }
    }

    /// <summary>One model for one Revit: job.txt is the shift and which of its models, status.txt how it is going, log.txt the running log.</summary>
    public sealed class NsJob
    {
        public string Folder = "";
        public NsShift Shift = new NsShift();
        public int Index;
        public NsModel Model { get { return Shift.Models[Index]; } }

        public string LogPath { get { return Path.Combine(Folder, "log.txt"); } }
        public string StatusPath { get { return Path.Combine(Folder, "status.txt"); } }
        /// <summary>Put there by the app to ask Revit to stop at the next sheet or view.</summary>
        public string StopPath { get { return Path.Combine(Folder, "stop"); } }
        /// <summary>Where the new local file of a central model goes. The app deletes it once Revit has ended.</summary>
        public string LocalFolder { get { return Path.Combine(Folder, "local"); } }

        public void Write()
        {
            Dictionary<string, string> values = Shift.Write();
            values["job.index"] = Ns.Put(Index);
            if (!Ns.Save(Path.Combine(Folder, "job.txt"), values)) throw new IOException("The job could not be written to " + Folder);
        }

        public static NsJob Read(string folder)
        {
            Dictionary<string, string> values = I2rJob.ReadStore(Path.Combine(folder, "job.txt"));
            if (values == null) throw new InvalidDataException("The job could not be read: " + folder);
            return new NsJob { Folder = folder, Shift = NsShift.Read(values), Index = Ns.Number(values, "job.index") };
        }

        public void Log(string text)
        {
            try { File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss", Ns.Inv) + "  " + text + "\r\n", new UTF8Encoding(false)); }
            catch (Exception) { /* a log that cannot be written never stops a run */ }
        }
    }

    /// <summary>What became of a routine, or of the sync at the end.</summary>
    public sealed class NsOutcome
    {
        public bool Ok;
        public string Message = "";
        public List<string> Files = new List<string>(), Notes = new List<string>();
        /// <summary>Counts of the health check, in the order they are shown.</summary>
        public List<KeyValuePair<string, double>> Facts = new List<KeyValuePair<string, double>>();

        internal void Write(Dictionary<string, string> values, string at)
        {
            values[at + "ok"] = Ns.Put(Ok);
            values[at + "message"] = Message;
            values[at + "files"] = Ns.Join(Files);
            values[at + "notes"] = Ns.Join(Notes.Select(note => note.Replace('\t', ' ')));
            values[at + "facts"] = Ns.Join(Facts.Select(fact => fact.Key + "|" + fact.Value.ToString("R", Ns.Inv)));
        }

        /// <summary>Null when there is none yet.</summary>
        internal static NsOutcome Read(Dictionary<string, string> values, string at)
        {
            if (!values.ContainsKey(at + "ok")) return null;
            var outcome = new NsOutcome { Ok = Ns.Flag(values, at + "ok"), Message = Ns.Text(values, at + "message"), Files = Ns.Split(Ns.Text(values, at + "files")), Notes = Ns.Split(Ns.Text(values, at + "notes")) };
            foreach (string fact in Ns.Split(Ns.Text(values, at + "facts")))
            {
                int bar = fact.LastIndexOf('|');
                if (bar > 0 && double.TryParse(fact.Substring(bar + 1), NumberStyles.Float, Ns.Inv, out double number)) outcome.Facts.Add(new KeyValuePair<string, double>(fact.Substring(0, bar), number));
            }
            return outcome;
        }
    }

    /// <summary>How the Revit doing the job is getting on.</summary>
    public sealed class NsStatus
    {
        public const string Starting = "starting", Opening = "opening", Working = "working", Finishing = "finishing", Done = "done";

        public string State = Starting;
        /// <summary>The routine it is on.</summary>
        public int Step;
        public string Stage = "", Detail = "";
        public int At, Total;
        /// <summary>Why the model could not be opened or worked on at all.</summary>
        public string Error = "";
        public Dictionary<int, NsOutcome> Outcomes = new Dictionary<int, NsOutcome>();
        public NsOutcome Finish;

        public void Write(NsJob job)
        {
            var values = new Dictionary<string, string> { ["state"] = State, ["step"] = Ns.Put(Step), ["stage"] = Stage, ["detail"] = Detail, ["at"] = Ns.Put(At), ["total"] = Ns.Put(Total), ["error"] = Error };
            foreach (var pair in Outcomes) pair.Value.Write(values, "outcome." + Ns.Put(pair.Key) + ".");
            Finish?.Write(values, "finish.");
            Ns.Save(job.StatusPath, values);
        }

        /// <summary>Null when there is nothing readable yet.</summary>
        public static NsStatus Read(NsJob job)
        {
            Dictionary<string, string> values = I2rJob.ReadStore(job.StatusPath);
            if (values == null || !values.ContainsKey("state")) return null;
            var status = new NsStatus
            {
                State = Ns.Text(values, "state"), Step = Ns.Number(values, "step"), Stage = Ns.Text(values, "stage"), Detail = Ns.Text(values, "detail"),
                At = Ns.Number(values, "at"), Total = Ns.Number(values, "total"), Error = Ns.Text(values, "error"), Finish = NsOutcome.Read(values, "finish."),
            };
            for (int index = 0; index < job.Shift.Routines.Count; index++)
            {
                NsOutcome outcome = NsOutcome.Read(values, "outcome." + Ns.Put(index) + ".");
                if (outcome != null) status.Outcomes[index] = outcome;
            }
            return status;
        }
    }
}
