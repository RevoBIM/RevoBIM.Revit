using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace RevoBIM.Tools.ModelCleanup
{
    /// <summary>The RevoBIM Revit Viewer, a program of its own: finding it, and opening models in it. Not in the pyRevit original.</summary>
    public static class McuViewer
    {
        private const string ExeName = "RevoBIM.RevitViewer.exe";

        /// <summary>The installer puts it in %AppData%\RevoBIM\RevitViewerApp\, beside the per-version folders. Empty when it is not installed.</summary>
        public static string FindExe()
        {
            var places = new List<string>();
            try
            {
                string dll = typeof(McuViewer).Assembly.Location;
                if (!string.IsNullOrEmpty(dll)) places.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(dll), "..", "RevitViewerApp", ExeName)));
            }
            catch (Exception) { }
            places.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "RevitViewerApp", ExeName));
            return places.FirstOrDefault(File.Exists) ?? "";
        }

        /// <summary>The viewer opens RVT, IFC and NWC, not zipped IFC or IFC XML.</summary>
        public static bool CanShow(string path)
        {
            string kind = Path.GetExtension(path ?? "").ToLowerInvariant();
            return kind == ".rvt" || kind == ".ifc" || kind == ".nwc";
        }

        /// <summary>
        /// Which models start ticked. NWC and IFC files of the same views would lie on top of each other, so one format only:
        /// IFC, which needs no other program, then NWC, and the RVT (a background Revit has to read it) when there is nothing else.
        /// </summary>
        public static HashSet<string> Suggested(IEnumerable<string> paths)
        {
            var all = paths.ToList();
            foreach (string kind in new[] { ".ifc", ".nwc", ".rvt" })
            {
                var found = all.Where(p => p.EndsWith(kind, StringComparison.OrdinalIgnoreCase)).ToList();
                if (found.Count > 0) return new HashSet<string>(found, StringComparer.OrdinalIgnoreCase);
            }
            return new HashSet<string>();
        }

        public static string Arguments(IEnumerable<string> paths) { return string.Join(" ", paths.Select(p => "\"" + p + "\"")); }

        public static void Open(string exe, IEnumerable<string> paths)
        {
            using (Process.Start(new ProcessStartInfo(exe, Arguments(paths)) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) })) { }
        }
    }
}