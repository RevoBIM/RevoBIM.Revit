using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;

namespace RevoBIM.Tools.TemplateBuilder
{
    public static class TbCore
    {
        public const string ToolName = "Project Template Builder";
        public const string Version = "1.1.0";
        /// <summary>The first add-in that knows every part of a template job. An older one would leave out what it does not know.</summary>
        public static readonly Version FirstAddin = new Version(0, 193, 0);
        public const int FirstYear = 2024, LastYear = 2027;
    }

    /// <summary>The debug log: the lines of this session, and %APPDATA%\RevoBIM\template_builder_debug.txt when Debug is ticked.</summary>
    public static class TbLog
    {
        private static readonly object Gate = new object();
        private static readonly StringBuilder Lines = new StringBuilder();
        public static bool ToFile = true;

        public static string DataDir { get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM"); } }
        public static string FilePath { get { return System.IO.Path.Combine(DataDir, "template_builder_debug.txt"); } }

        public static void Start(params string[] head)
        {
            lock (Gate) Lines.Clear();
            try { if (ToFile && File.Exists(FilePath)) File.Delete(FilePath); }
            catch (Exception) { }
            foreach (string line in head) Add(line);
        }

        public static void Add(string text)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + text + "\r\n";
            lock (Gate)
            {
                Lines.Append(line);
                if (!ToFile) return;
                try
                {
                    Directory.CreateDirectory(DataDir);
                    File.AppendAllText(FilePath, line, new UTF8Encoding(false));
                }
                catch (Exception) { /* a log that cannot be written never stops a run */ }
            }
        }

        public static string Text() { lock (Gate) return Lines.ToString(); }
    }

    /// <summary>The window's own few settings: everything else lives in the main file.</summary>
    public static class TbUserSettings
    {
        private static Dictionary<string, string> values;
        private static string FilePath { get { return Path.Combine(TbLog.DataDir, "template_builder.txt"); } }

        public static string Get(string key, string otherwise)
        {
            if (values == null)
            {
                values = new Dictionary<string, string>();
                try
                {
                    if (File.Exists(FilePath))
                        foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                        {
                            int at = line.IndexOf('=');
                            if (at > 0) values[line.Substring(0, at)] = line.Substring(at + 1);
                        }
                }
                catch (Exception) { }
            }
            string value;
            return values.TryGetValue(key, out value) ? value : otherwise;
        }

        public static void Set(string key, string value)
        {
            Get(key, "");
            values[key] = value;
            try
            {
                Directory.CreateDirectory(TbLog.DataDir);
                File.WriteAllLines(FilePath, values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => v.Key + "=" + v.Value), new UTF8Encoding(false));
            }
            catch (Exception) { }
        }
    }

    [DataContract]
    public sealed class TbFactCategory
    {
        [DataMember(Order = 1)] public string Key = "";
        [DataMember(Order = 2)] public string Name = "";
        [DataMember(Order = 3)] public List<TbPick> Items = new List<TbPick>();
    }

    /// <summary>What a file holds, by name, to compare one file with another in any Revit.</summary>
    [DataContract]
    public sealed class TbFacts
    {
        [DataMember(Order = 1)] public string Version = "";
        [DataMember(Order = 2)] public List<TbFactCategory> Categories = new List<TbFactCategory>();

        public static TbFacts Of(TbProject project, string version)
        {
            return new TbFacts
            {
                Version = version ?? "",
                Categories = project.Categories.Select(c => new TbFactCategory { Key = c.Key, Name = c.Name, Items = c.Items.Select(i => new TbPick { Uid = i.Uid, Key = i.Key }).ToList() }).ToList(),
            };
        }

        /// <summary>What a second file lacks and what it has besides. An item is the same by its id, or failing that by its name.</summary>
        public static void Compare(TbFacts before, TbFacts after, out List<string> missing, out List<string> extra)
        {
            missing = new List<string>();
            extra = new List<string>();
            foreach (string key in before.Categories.Select(c => c.Key).Union(after.Categories.Select(c => c.Key)))
            {
                TbFactCategory a = before.Categories.FirstOrDefault(c => c.Key == key), b = after.Categories.FirstOrDefault(c => c.Key == key);
                List<TbPick> had = a == null ? new List<TbPick>() : a.Items, has = b == null ? new List<TbPick>() : b.Items;
                string name = (a ?? b).Name;
                var hasUids = new HashSet<string>(has.Select(i => i.Uid));
                var hadUids = new HashSet<string>(had.Select(i => i.Uid));
                Dictionary<string, int> spare = has.Where(i => !hadUids.Contains(i.Uid)).GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase)
                                                   .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                foreach (TbPick item in had.Where(i => !hasUids.Contains(i.Uid)))
                {
                    int left;
                    if (spare.TryGetValue(item.Key, out left) && left > 0) spare[item.Key] = left - 1;
                    else missing.Add(name + ": " + item.Key);
                }
                foreach (KeyValuePair<string, int> one in spare)
                    for (int i = 0; i < one.Value; i++) extra.Add(name + ": " + one.Key);
            }
        }
    }

    [DataContract]
    public sealed class TbCheck
    {
        public const string Green = "green", Amber = "amber", Red = "red";
        [DataMember(Order = 1)] public string Level = Green;
        [DataMember(Order = 2)] public string Text = "";
        [DataMember(Order = 3)] public List<string> Details = new List<string>();
    }

    /// <summary>What one started Revit is to do: make the clean copy and the first template, or upgrade that template to its own year.</summary>
    [DataContract]
    public sealed class TbJob
    {
        public const string FileName = "template_builder.json", Build = "build", Upgrade = "upgrade";

        [DataMember(Order = 1)] public string Kind = Build;
        [DataMember(Order = 2)] public int Year;
        /// <summary>Everything is written inside this folder, and only a document inside it is ever stripped.</summary>
        [DataMember(Order = 3)] public string Staging = "";
        /// <summary>The copy of the main file, or the first template.</summary>
        [DataMember(Order = 4)] public string Source = "";
        [DataMember(Order = 5)] public string Out = "";
        [DataMember(Order = 6)] public bool Workshared;
        [DataMember(Order = 7)] public TbSettings Settings = new TbSettings();
        /// <summary>The Uids the user was shown as going. Nothing else goes, but for what Remove unused finds once these have.</summary>
        [DataMember(Order = 8)] public List<string> Remove = new List<string>();
        [DataMember(Order = 9)] public string OldVersion = "";
        [DataMember(Order = 10)] public string NewVersion = "";
        [DataMember(Order = 11)] public string User = "";

        public string MainFacts { get { return Path.Combine(Staging, "main.json"); } }
        public string CleanFacts { get { return Path.Combine(Staging, "clean.json"); } }

        public static bool IsIn(string folder) { return File.Exists(Path.Combine(folder, FileName)); }
        public static TbJob Read(string folder) { return TbJson.Load<TbJob>(Path.Combine(folder, FileName)); }
        public void Write(string folder) { TbJson.Save(Path.Combine(folder, FileName), this); }
    }

    [DataContract]
    public sealed class TbStatus
    {
        public const string FileName = "template_builder_status.json";
        [DataMember(Order = 1)] public bool Done;
        [DataMember(Order = 2)] public string Stage = "";
        /// <summary>0 to 1 of this Revit's work.</summary>
        [DataMember(Order = 3)] public double Part;
        [DataMember(Order = 4)] public string Error = "";
        [DataMember(Order = 5)] public List<TbCheck> Checks = new List<TbCheck>();
        public bool Ok { get { return Done && Error.Length == 0 && Checks.All(c => c.Level != TbCheck.Red); } }
    }
}
