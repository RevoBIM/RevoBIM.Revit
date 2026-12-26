using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace RevoBIM.Tools.TemplateBuilder
{
    public static class TbMode
    {
        public const string KeepAll = "keep_all", KeepTicked = "keep_ticked", RemoveTicked = "remove_ticked", RemoveUnused = "remove_unused", RemoveAll = "remove_all";
        public static readonly string[] All = { KeepAll, KeepTicked, RemoveTicked, RemoveUnused, RemoveAll };

        public static string Text(string mode)
        {
            switch (mode)
            {
                case KeepTicked: return "Keep ticked";
                case RemoveTicked: return "Remove ticked";
                case RemoveUnused: return "Remove unused";
                case RemoveAll: return "Remove all";
                default: return "Keep all";
            }
        }
    }

    /// <summary>One item remembered: by its id first, so a rename does not lose it, then by its name.</summary>
    [DataContract]
    public sealed class TbPick
    {
        [DataMember(Order = 1)] public string Uid = "";
        [DataMember(Order = 2)] public string Key = "";
    }

    [DataContract]
    public sealed class TbCategorySetting
    {
        [DataMember(Order = 1)] public string Key = "";
        [DataMember(Order = 2)] public string Mode = TbMode.KeepAll;
        [DataMember(Order = 3)] public List<TbPick> Ticked = new List<TbPick>();
        /// <summary>A short hash of each item that was there when these were saved. Anything else is new.</summary>
        [DataMember(Order = 4)] public List<string> Known = new List<string>();

        [OnDeserialized]
        private void Fill(StreamingContext context)
        {
            Key = Key ?? "";
            if (!TbMode.All.Contains(Mode)) Mode = TbMode.KeepAll;
            Ticked = (Ticked ?? new List<TbPick>()).Where(p => p != null).ToList();
            Known = Known ?? new List<string>();
        }
    }

    /// <summary>What becomes of one Project Information field: kept, cleared, or set to a value.</summary>
    [DataContract]
    public sealed class TbField
    {
        public const string Keep = "keep", Clear = "clear", Set = "set";
        [DataMember(Order = 1)] public string Name = "";
        [DataMember(Order = 2)] public string Action = Keep;
        [DataMember(Order = 3)] public string Value = "";
    }

    /// <summary>One named set of settings.</summary>
    [DataContract]
    public sealed class TbSettings
    {
        [DataMember(Order = 1)] public string Name = "Full template";
        [DataMember(Order = 2)] public List<TbCategorySetting> Categories = new List<TbCategorySetting>();
        [DataMember(Order = 3)] public List<TbField> Fields = new List<TbField>();
        [DataMember(Order = 4)] public string VersionParameter = "";
        [DataMember(Order = 5)] public string DateParameter = "";
        [DataMember(Order = 6)] public string PublisherParameter = "";
        /// <summary>With %USERPROFILE% in place of the user's own folder, which differs for each person.</summary>
        [DataMember(Order = 7)] public string Folder = "";
        [DataMember(Order = 8)] public string Pattern = TbNames.Start;
        [DataMember(Order = 9)] public List<int> Years = new List<int>();
        [DataMember(Order = 10)] public int KeepPrevious = 1;
        /// <summary>Views with one of these words in the name stay, whatever is ticked.</summary>
        [DataMember(Order = 11)] public string KeepWords = StartWords;
        /// <summary>A category that turns up later is purged too, as in Model Cleanup.</summary>
        [DataMember(Order = 12)] public bool Purge;
        [DataMember(Order = 13)] public int Passes = StartPasses;
        [DataMember(Order = 14)] public bool Audit;
        [DataMember(Order = 15)] public bool Compact = true;

        public const string StartWords = "KEEP;Starting";
        public const int StartPasses = 4;

        [OnDeserialized]
        private void Fill(StreamingContext context)
        {
            // A field an older file does not have comes back as null or 0: a constructor is not run.
            Name = string.IsNullOrWhiteSpace(Name) ? "Settings" : Name;
            Categories = (Categories ?? new List<TbCategorySetting>()).Where(c => c != null).ToList();
            Fields = (Fields ?? new List<TbField>()).Where(f => f != null).ToList();
            VersionParameter = VersionParameter ?? "";
            DateParameter = DateParameter ?? "";
            PublisherParameter = PublisherParameter ?? "";
            Folder = Folder ?? "";
            Pattern = string.IsNullOrWhiteSpace(Pattern) ? TbNames.Start : Pattern;
            Years = Years ?? new List<int>();
            KeepPrevious = Math.Max(0, Math.Min(20, KeepPrevious));
            KeepWords = KeepWords ?? "";
            Passes = Math.Max(1, Math.Min(10, Passes));
        }

        [OnDeserializing]
        private void Before(StreamingContext context) { KeepPrevious = 1; KeepWords = StartWords; Passes = StartPasses; Compact = true; }

        public TbCategorySetting For(string key) { return Categories.FirstOrDefault(c => c.Key == key); }

        public TbSettings Copy() { return TbJson.Read<TbSettings>(TbJson.Write(this)); }

        public static string Portable(string folder)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path = (folder ?? "").Trim();
            return home.Length > 0 && (path.Equals(home, StringComparison.OrdinalIgnoreCase) || path.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase))
                ? "%USERPROFILE%" + path.Substring(home.Length) : path;
        }

        public string FolderHere() { return Environment.ExpandEnvironmentVariables(Folder ?? "").Trim(); }
    }

    /// <summary>What is kept in the main file: every named set, which one is the default, and what was last published.</summary>
    [DataContract]
    public sealed class TbStoreData
    {
        /// <summary>Raised when the shape changes. Written by a later one: read what is understood, and never saved over.</summary>
        public const int CurrentSchema = 1;

        [DataMember(Order = 1)] public int Schema = CurrentSchema;
        [DataMember(Order = 2)] public string Default = "";
        [DataMember(Order = 3)] public List<TbSettings> Sets = new List<TbSettings>();
        [DataMember(Order = 4)] public string LastVersion = "";
        [DataMember(Order = 5)] public string LastDate = "";
        [DataMember(Order = 6)] public string LastUser = "";

        [OnDeserialized]
        private void Fill(StreamingContext context)
        {
            Default = Default ?? "";
            Sets = (Sets ?? new List<TbSettings>()).Where(s => s != null).ToList();
            LastVersion = LastVersion ?? "";
            LastDate = LastDate ?? "";
            LastUser = LastUser ?? "";
        }

        public TbSettings Named(string name) { return Sets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)); }

        public TbSettings Opening() { return Named(Default) ?? Sets.FirstOrDefault(); }

        public void Put(TbSettings settings)
        {
            int at = Sets.FindIndex(s => string.Equals(s.Name, settings.Name, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) Sets[at] = settings.Copy();
            else Sets.Add(settings.Copy());
            if (Default.Length == 0) Default = settings.Name;
        }

        /// <summary>Null and the reason when the text is damaged or from a later version. Empty text is a new store.</summary>
        public static TbStoreData Read(string text, out string problem)
        {
            problem = "";
            if (string.IsNullOrWhiteSpace(text)) return new TbStoreData();
            try
            {
                var data = TbJson.Read<TbStoreData>(text);
                if (data == null) throw new InvalidDataException("nothing in it");
                if (data.Schema > CurrentSchema)
                {
                    problem = "The settings in this file were saved by a newer Project Template Builder. Update RevoBIM Tools to use them";
                    return null;
                }
                data.Schema = CurrentSchema;
                return data;
            }
            catch (Exception error)
            {
                problem = "The settings kept in this file are damaged (" + error.Message + ")";
                return null;
            }
        }
    }

    /// <summary>Plain JSON both ways, on every .NET the add-in runs on.</summary>
    public static class TbJson
    {
        private static DataContractJsonSerializer For(Type type)
        {
            return new DataContractJsonSerializer(type, new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
        }

        public static string Write<T>(T value)
        {
            using (var stream = new MemoryStream())
            {
                For(typeof(T)).WriteObject(stream, value);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        public static T Read<T>(string text) where T : class
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes((text ?? "").TrimStart('\uFEFF')))) return (T)For(typeof(T)).ReadObject(stream);
        }

        /// <summary>Written beside the real file and swapped in, so nobody reads half of one.</summary>
        public static void Save<T>(string path, T value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string fresh = path + ".new", text = Write(value);
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.WriteAllText(fresh, text, new UTF8Encoding(false));
                    if (File.Exists(path)) File.Replace(fresh, path, null);
                    else File.Move(fresh, path);
                    return;
                }
                catch (IOException) when (attempt < 10) { System.Threading.Thread.Sleep(25); } // the other side is reading it
                catch (UnauthorizedAccessException) when (attempt < 10) { System.Threading.Thread.Sleep(25); }
            }
        }

        /// <summary>Null when there is nothing readable there yet.</summary>
        public static T Load<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8)) return Read<T>(reader.ReadToEnd());
            }
            catch (Exception) { return null; }
        }

        /// <summary>Twelve characters that stand for an id, to remember thousands of them in little room.</summary>
        public static string Hash(string text)
        {
            ulong hash = 14695981039346656037;
            foreach (char c in text ?? "") hash = unchecked((hash ^ c) * 1099511628211);
            return hash.ToString("x16").Substring(4);
        }
    }
}
