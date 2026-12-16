using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.IfcConverter
{
    /// <summary>What an app remembers between runs: the theme, the choices on the window and how fast this computer converts. Shared with the Revit Viewer.</summary>
    internal static class Settings
    {
        /// <summary>What the app's files in %APPDATA%\RevoBIM begin with, and its name on its windows.</summary>
        internal static string App = "ifc_converter", Title = "IFC Converter";
        private static Dictionary<string, string> values;
        private static readonly object Gate = new object();
        /// <summary>Off for the selftest and the snapshot, which must not touch the user's own.</summary>
        internal static bool Keep = true;

        private static string FilePath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", App + "_settings.txt");
        }

        private static Dictionary<string, string> Values()
        {
            return values ?? (values = (Keep ? I2rJob.ReadStore(FilePath()) : null) ?? new Dictionary<string, string>());
        }

        internal static string Get(string key, string otherwise = "")
        {
            lock (Gate) return Values().TryGetValue(key, out string value) ? value : otherwise;
        }

        internal static double Number(string key, double otherwise)
        {
            return double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : otherwise;
        }

        internal static void Set(string key, string value)
        {
            lock (Gate)
            {
                Values()[key] = value;
                if (!Keep) return;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath()));
                    I2rJob.WriteStore(FilePath(), Values());
                }
                catch (Exception) { /* not remembered this time */ }
            }
        }

        internal static void Set(string key, double value) { Set(key, value.ToString("R", CultureInfo.InvariantCulture)); }
    }
}
