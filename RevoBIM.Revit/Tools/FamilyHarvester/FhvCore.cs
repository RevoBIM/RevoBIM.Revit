using System;
using System.IO;
using System.Runtime.Serialization;
using System.Text;
using RevoBIM.Tools.FamilyThumbnail;

namespace RevoBIM.Tools.FamilyHarvester
{
    /// <summary>
    /// Family Harvester: a one-way mirror from a family container model to a repository folder (inside Desktop Connector),
    /// one file per family at Category\Family.rfa, each stamped with its version, creator and date and saved with a clean
    /// thumbnail. The thumbnail, the stamp parameters and the theme are Family Thumbnail's (Tools\FamilyThumbnail\), so the
    /// two tools give the same result and share one Settings window.
    /// </summary>
    public static class FhvCore
    {
        public const string Version = "1.9.0";
        public const string ToolName = "Family Harvester";

        public static string SettingsPath() { return Path.Combine(FtCore.DataDir(), "family_harvester.json"); }
        public static string LogPath() { return Path.Combine(FtCore.DataDir(), "family_harvester_debug.txt"); }
        public static string ErrorPath() { return Path.Combine(FtCore.DataDir(), "family_harvester_last_error.txt"); }

        /// <summary>The debug log starts again each run. The Family Thumbnail engine writes into the same log.</summary>
        public static void BeginLog(string revitVersion, string document)
        {
            FtCore.ResetLog();
            FtCore.Log("===== Family Harvester " + Version + " (Family Thumbnail engine " + FtCore.Version + ") | "
                       + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " =====");
            FtCore.Log("build: " + FtCore.BuildInfo());
            FtCore.Log("revit: " + revitVersion + " | document: " + document);
        }

        public static void Log(string message) { FtCore.Log(message); }

        /// <summary>Writes the log to family_harvester_debug.txt. Returns the path, or null when it could not be written.</summary>
        public static string FlushLog()
        {
            try
            {
                Directory.CreateDirectory(FtCore.DataDir());
                File.WriteAllText(LogPath(), string.Join("\r\n", FtCore.LogSnapshot()) + "\r\n", new UTF8Encoding(false));
                return LogPath();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>%APPDATA%\RevoBIM\family_harvester.json. Parameter names, the thumbnail look and the theme live in Family Thumbnail's settings.</summary>
    [DataContract]
    public sealed class FhvSettings
    {
        [DataMember] public string RepositoryPath { get; set; }
        [DataMember] public double LargeDeleteFraction { get; set; }   // warn above this share of files deleted
        /// <summary>Families whose name starts with this are listed but never harvested (work in progress, "X_"). Blank: none.</summary>
        [DataMember] public string ExcludePrefix { get; set; }
        /// <summary>True: Revit's own prompts during a run are left to appear. Default (false): they are answered and logged.</summary>
        [DataMember] public bool ShowRevitPrompts { get; set; }
        /// <summary>True: the model's families are left as they are. Default (false): each published family is loaded back into the model.</summary>
        [DataMember] public bool NoWriteBack { get; set; }
        /// <summary>True: no 2D image per type. Default (false): each published type gets a plan image, set as its Type Image.</summary>
        [DataMember] public bool NoTypeImages { get; set; }   // 1.7.0's one switch for every family; no longer read
        /// <summary>The families whose 2D box is ticked on the first page (by name): only these get 2D type images.</summary>
        [DataMember] public System.Collections.Generic.List<string> TypeImageFamilies { get; set; }

        public bool IsExcluded(string familyName)
        {
            return !string.IsNullOrEmpty(ExcludePrefix) && (familyName ?? "").StartsWith(ExcludePrefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The company family prefix is Family Thumbnail's setting (the gear, General Settings), shared with this tool.</summary>
        public static bool IsOffPrefix(string companyPrefix, string familyName)
        {
            return !string.IsNullOrEmpty(companyPrefix) && !(familyName ?? "").StartsWith(companyPrefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Not saved on purpose: a remembered "republish all" would bump every version every run.</summary>
        public bool ForceRepublishAll { get; set; }

        public static FhvSettings Load()
        {
            FhvSettings s = null;
            try
            {
                if (File.Exists(FhvCore.SettingsPath())) s = JsonFile.Read<FhvSettings>(FhvCore.SettingsPath());
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.load_settings", err); // corrupt settings: defaults
            }
            s = s ?? new FhvSettings();
            if (s.LargeDeleteFraction <= 0 || s.LargeDeleteFraction > 1) s.LargeDeleteFraction = 0.25;
            if (s.ExcludePrefix == null) s.ExcludePrefix = "X_"; // never set: the default; saved blank means none
            s.ExcludePrefix = s.ExcludePrefix.Trim();

            return s;
        }

        public void Save()
        {
            try { JsonFile.Write(FhvCore.SettingsPath(), this); }
            catch (Exception err) { FtCore.Swallowed("harvester.save_settings", err); }
        }
    }
}
