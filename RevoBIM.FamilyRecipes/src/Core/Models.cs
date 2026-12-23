using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RevoBIM.FamilyRecipes.Core
{
    public static class AppInfo
    {
        public const string Name = "Revit Family Recipes";
        /// <summary>Set by &lt;Version&gt; in the project file. The only place to bump.</summary>
        public static string Version
        {
            get
            {
                var v = typeof(AppInfo).Assembly.GetName().Version;
                return v == null ? "0.0.0" : v.ToString(3);
            }
        }

        /// <summary>%APPDATA%\RevoBIM, or RFR_HOME when a test sets it.</summary>
        public static string Home
        {
            get
            {
                var home = Environment.GetEnvironmentVariable("RFR_HOME");
                if (!string.IsNullOrEmpty(home)) return home;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM");
            }
        }

        public static string Resource(string name)
        {
            using (var s = typeof(AppInfo).Assembly.GetManifestResourceStream(name))
            {
                if (s == null) throw new FileNotFoundException("Missing built-in file: " + name);
                using (var r = new StreamReader(s)) return r.ReadToEnd();
            }
        }
    }

    public static class Log
    {
        static readonly object Gate = new object();
        public static string FilePath { get { return Path.Combine(AppInfo.Home, "revit_family_recipes_debug.txt"); } }

        public static void Write(string text)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(AppInfo.Home);
                    if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 2000000) File.Delete(FilePath);
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss  ") + text + Environment.NewLine);
                }
            }
            catch { /* a log must never take the tool down */ }
        }

        public static void Error(string where, Exception ex) { Write("ERROR " + where + ": " + ex); }
    }

    /// <summary>Where a family has got to. Built is reserved for the Revit stage.</summary>
    public enum JobStatus { Ready, Reading, Review, Approved, Failed, Built }

    public sealed class Attachment
    {
        /// <summary>File name inside the job's basis or symbols folder.</summary>
        public string File { get; set; }
        /// <summary>Name the file had when it was attached.</summary>
        public string Original { get; set; }
        [JsonIgnore] public bool IsPdf { get { return File != null && File.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase); } }
    }

    /// <summary>One family to build. Saved as family.json in its own folder.</summary>
    public sealed class FamilyJob
    {
        public int Schema { get; set; } = 1;
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public double Order { get; set; }
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Discipline { get; set; } = "";
        public string Category { get; set; } = "";
        public string BuiltInCategory { get; set; } = "";
        public string SymbolNotes { get; set; } = "";
        public List<Attachment> Basis { get; set; } = new List<Attachment>();
        public List<Attachment> Symbols { get; set; } = new List<Attachment>();
        public JobStatus Status { get; set; } = JobStatus.Ready;
        public string Message { get; set; } = "";
        public double? CostUsd { get; set; }
        /// <summary>Filled when the family arrived as a request from someone else.</summary>
        public string RequestedBy { get; set; } = "";
        public string RequestEmail { get; set; } = "";
        /// <summary>The product's web page, for the person building the family. Claude is not allowed to open it.</summary>
        public string WebLink { get; set; } = "";
        public DateTime Created { get; set; } = DateTime.UtcNow;
        public DateTime Modified { get; set; } = DateTime.UtcNow;

        public FamilyJob Copy() { return Json.Read<FamilyJob>(Json.Write(this)); }

        /// <summary>Everything Claude's reading depends on. If this changes, an old recipe is out of date.</summary>
        public string InputKey()
        {
            return Json.Write(new object[] { Name, Description, Discipline, BuiltInCategory, SymbolNotes,
                Basis.Select(a => a.File).ToArray(), Symbols.Select(a => a.File).ToArray() });
        }
    }

    public static class Json
    {
        static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter() }
        };
        public static string Write(object value) { return JsonSerializer.Serialize(value, value.GetType(), Options); }
        public static T Read<T>(string text) { return JsonSerializer.Deserialize<T>(text, Options); }
    }

    public sealed class Discipline
    {
        public string Name;
        /// <summary>Colour and stroked icon of a discipline the Family Catalogue does not have; empty for the Catalogue's own.</summary>
        public string Trade = "";
        public string Icon = "";
        public List<KeyValuePair<string, string>> Categories = new List<KeyValuePair<string, string>>();
    }

    /// <summary>The discipline list. A disciplines.json beside the exe wins over the built-in copy.</summary>
    public static class Disciplines
    {
        static List<Discipline> _all;
        public static List<Discipline> All { get { return _all ?? (_all = Load()); } }

        public static Discipline Find(string name) { return All.FirstOrDefault(d => d.Name == name); }

        /// <summary>
        /// Puts a family under the discipline that now holds its category, for one saved or requested when the list was
        /// different. False, and nothing changed, when no discipline has the category.
        /// </summary>
        public static bool Settle(FamilyJob job)
        {
            if (string.IsNullOrEmpty(job.BuiltInCategory)) return false;
            var home = All.OrderBy(d => d.Name == job.Discipline ? 0 : 1).FirstOrDefault(d => d.Categories.Any(c => c.Value == job.BuiltInCategory));
            if (home == null) return false;
            job.Discipline = home.Name;
            job.Category = home.Categories.First(c => c.Value == job.BuiltInCategory).Key;
            return true;
        }

        static List<Discipline> Load()
        {
            var beside = Path.Combine(AppContext.BaseDirectory, "disciplines.json");
            if (File.Exists(beside))
            {
                try { return Parse(File.ReadAllText(beside)); }
                catch (Exception ex) { Log.Error("disciplines.json could not be read, using the built-in list", ex); }
            }
            return Parse(AppInfo.Resource("disciplines.json"));
        }

        public static List<Discipline> Parse(string json)
        {
            var list = new List<Discipline>();
            using (var doc = JsonDocument.Parse(json))
                foreach (var d in doc.RootElement.GetProperty("disciplines").EnumerateArray())
                {
                    JsonElement v;
                    var item = new Discipline { Name = d.GetProperty("name").GetString() };
                    if (d.TryGetProperty("trade", out v)) item.Trade = v.GetString() ?? "";
                    if (d.TryGetProperty("icon", out v)) item.Icon = v.GetString() ?? "";
                    foreach (var c in d.GetProperty("categories").EnumerateArray())
                        item.Categories.Add(new KeyValuePair<string, string>(c[0].GetString(), c[1].GetString()));
                    list.Add(item);
                }
            if (list.Count == 0) throw new InvalidDataException("No disciplines listed.");
            return list;
        }
    }

    /// <summary>Plain key=value settings, the RevoBIM house format.</summary>
    public sealed class Settings
    {
        readonly Dictionary<string, string> _values = new Dictionary<string, string>
        {
            { "theme", "auto" }, { "revit_version", "2023" }, { "claude_path", "" }, { "claude_model", "" },
            { "parallel_reads", "2" }, { "read_timeout_minutes", "15" }
        };
        static string FilePath { get { return Path.Combine(AppInfo.Home, "revit_family_recipes.txt"); } }

        public string this[string key]
        {
            get { string v; return _values.TryGetValue(key, out v) ? v : ""; }
            set { _values[key] = (value ?? "").Replace("\r", " ").Replace("\n", " "); }
        }

        public int Int(string key, int fallback, int min, int max)
        {
            int v; return int.TryParse(this[key], out v) ? Math.Max(min, Math.Min(max, v)) : fallback;
        }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (File.Exists(FilePath))
                    foreach (var line in File.ReadAllLines(FilePath))
                    {
                        var at = line.IndexOf('=');
                        if (at > 0 && !line.StartsWith("#")) s._values[line.Substring(0, at).Trim()] = line.Substring(at + 1).Trim();
                    }
            }
            catch (Exception ex) { Log.Error("settings", ex); }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(AppInfo.Home);
                File.WriteAllLines(FilePath, _values.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value));
            }
            catch (Exception ex) { Log.Error("settings", ex); }
        }
    }
}
