using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.ShowHideClouds
{
    /// <summary>
    /// Pure logic for Show/Hide Clouds (port of the pyRevit shc_core.py): which views can show a cloud, what a click should do,
    /// the result text, and the debug / error files in %APPDATA%\RevoBIM. No Revit API here.
    /// </summary>
    public static class ShcCore
    {
        /// <summary>1.1.0 in pyRevit; 1.1.1 is the C# port.</summary>
        public const string Version = "1.1.1";
        public const string Tool = "show_hide_clouds";
        public const string Title = "Show/Hide Clouds";

        /// <summary>View types that cannot display a point cloud at all (ViewType enum names, as pyRevit's str(view.ViewType)).</summary>
        public static readonly string[] NoCloudViewTypes =
        {
            "Schedule", "DrawingSheet", "Legend", "DraftingView", "Report",
            "ProjectBrowser", "SystemBrowser", "Internal", "PanelSchedule",
            "ColumnSchedule", "CostReport", "LoadsReport", "PresureLossReport",
            "Undefined",
        };

        public const int MaxLogBytes = 200000;

        /// <summary>True when the active view is one a point cloud can appear in.</summary>
        public static bool CanShowClouds(string viewTypeName, bool isTemplate)
        {
            if (isTemplate) return false;
            return !NoCloudViewTypes.Contains(viewTypeName);
        }

        /// <summary>
        /// What a click should do. flagHidden: Visibility/Graphics "Show point clouds in this view" is off. states: one
        /// (canBeHidden, isHidden) pair per point cloud in the model. Returns "none", "flag", "hide" or "show".
        /// </summary>
        public static string Decide(bool flagHidden, IList<(bool Can, bool Hidden)> states)
        {
            if (states == null || states.Count == 0) return "none";
            if (flagHidden) return "flag";
            if (states.Any(s => s.Can && !s.Hidden)) return "hide";
            if (states.Any(s => s.Hidden)) return "show";
            return "none";
        }

        public static string ResultText(string action, int done, int total)
        {
            string word;
            switch (action)
            {
                case "hide": word = "hid"; break;
                case "show": word = "showed"; break;
                case "flag": word = "switched point clouds back on in this view"; break;
                default: word = action; break;
            }
            return action != "flag" ? string.Format("{0}: {1} of {2} point clouds", word, done, total) : word;
        }

        // ---------------------------------------------------------------- debug log

        public static string DataDir()
        {
            return RevoBuild.DataDir();
        }

        public static string LogPath()
        {
            return Path.Combine(DataDir(), Tool + "_debug.txt");
        }

        public static string ErrorPath()
        {
            return Path.Combine(DataDir(), Tool + "_last_error.txt");
        }

        /// <summary>Append one line to the debug log (on by default, capped at 200 KB). Never throws.</summary>
        public static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(DataDir());
                string path = LogPath();
                var utf8 = new UTF8Encoding(false);
                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    string text = File.ReadAllText(path, utf8);
                    string tail = text.Length > MaxLogBytes / 2 ? text.Substring(text.Length - MaxLogBytes / 2) : text;
                    File.WriteAllText(path, tail, utf8);
                }
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + "\n", utf8);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The line written at the top of every press: tool, versions and the add-in build.</summary>
        public static void LogHeader()
        {
            Log("==== " + Title + " " + Version + " (pyRevit 1.1.0) | " + RevoBuild.Info());
        }

        /// <summary>Record a run failure with the stage it failed at. Never throws.</summary>
        public static void WriteError(string stage, string trace)
        {
            try
            {
                Directory.CreateDirectory(DataDir());
                File.WriteAllText(ErrorPath(),
                    Title + " v" + Version + " failed at stage: " + stage + "\n" + RevoBuild.Info() + "\n\n" + trace + "\n",
                    new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
