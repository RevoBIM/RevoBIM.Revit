using System;
using System.IO;
using System.Reflection;

namespace RevoBIM.Helpers
{
    /// <summary>The add-in build line every tool's debug file opens with: version, build date, Revit build and the DLL loaded.</summary>
    public static class RevoBuild
    {
        public static string Info()
        {
            try
            {
                Assembly assembly = typeof(RevoBuild).Assembly;
                string path = assembly.Location;
                string written = "";
                try { written = File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss"); } catch (Exception) { }
                string date = "", revit = "";
                foreach (AssemblyMetadataAttribute meta in assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false))
                {
                    if (meta.Key == "BuildDate") date = meta.Value;
                    if (meta.Key == "RevitVersion") revit = meta.Value;
                }
                string info = assembly.GetName().Version == null ? "?" : assembly.GetName().Version.ToString(3);
                return "add-in " + info + " | built " + date + " | Revit " + revit + " build | " + path + " (written " + written + ")";
            }
            catch (Exception err)
            {
                return "build info unavailable: " + err.Message;
            }
        }

        /// <summary>%APPDATA%\RevoBIM, where every tool keeps its settings and logs.</summary>
        public static string DataDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM");
        }
    }
}
