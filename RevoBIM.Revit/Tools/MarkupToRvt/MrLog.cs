using System;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace RevoBIM.Tools.MarkupToRvt
{
    /// <summary>Where Markup to RVT keeps its files, and its log (%AppData%\RevoBIM\logs\markup_to_rvt.txt).</summary>
    internal static class MrLog
    {
        internal const string Title = "Markup to RVT";
        internal const string Version = "0.3.1";

        private static string Root { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM"); } }
        internal static string Folder { get { return Path.Combine(Root, "MarkupToRvt"); } }
        /// <summary>The stage 0 test's build.json and result.json.</summary>
        internal static string TestFolder { get { return Path.Combine(Folder, "Stage0"); } }
        internal static string LogFile { get { return Path.Combine(Root, "logs", "markup_to_rvt.txt"); } }

        internal static void Write(string line)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
                var info = new FileInfo(LogFile);
                if (info.Exists && info.Length > 2 << 20) info.Delete();
                File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + line + Environment.NewLine);
            }
            catch (Exception) { /* a log that cannot be written never stops the tool */ }
        }

        /// <summary>The tool, the add-in and the DLL that is loaded, for the top of each run.</summary>
        internal static string BuildInfo()
        {
            Assembly assembly = typeof(MrLog).Assembly;
            string text = Title + " " + Version + " | add-in " + assembly.GetName().Version;
            try { return text + " | " + assembly.Location + " | written " + File.GetLastWriteTime(assembly.Location).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); }
            catch (Exception) { return text; }
        }
    }
}
