using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Helpers;
using RevoBIM.Tools.FamilyCatalogue;

namespace RevoBIM.Tools.OpenCadLink
{
    /// <summary>One CAD link type found in the selection, with where its file was looked for and what was found.</summary>
    public sealed class OclSource
    {
        /// <summary>The CAD link type's name (usually the file name).</summary>
        public string TypeName = "";
        /// <summary>How many selected instances use this link type.</summary>
        public int Instances;
        /// <summary>True when the instance is imported, not linked: Revit keeps no file for it.</summary>
        public bool Imported;
        /// <summary>The path Revit stores, as Revit shows it (may be relative, or a cloud link).</summary>
        public string Stored = "";
        /// <summary>The path Revit works the stored one out to, as Revit shows it.</summary>
        public string Absolute = "";
        /// <summary>Absolute, Relative, Server... as Revit says it.</summary>
        public string PathType = "";
        /// <summary>Loaded, NotFound, Unloaded... as Revit says it.</summary>
        public string Status = "";
        /// <summary>True when Revit says the path is in the cloud (Autodesk Docs / Forma).</summary>
        public bool Cloud;
        /// <summary>The host model's file, for relative paths.</summary>
        public string HostFile = "";
        /// <summary>The central model's file for a workshared model, for relative paths.</summary>
        public string CentralFile = "";
        /// <summary>Paths from Revit's external resource references, when the link has any (cloud CAD links).</summary>
        public List<string> ResourcePaths = new List<string>();

        /// <summary>The file on this PC, once resolved; null when none was found.</summary>
        public string File;
        /// <summary>Every place looked, in order.</summary>
        public List<string> Tried = new List<string>();
        /// <summary>Why no file could be opened, in a sentence; null when one was found.</summary>
        public string Problem;
    }

    /// <summary>
    /// Open CAD Link, the part with no Revit in it: works out where a CAD link's file is on this PC (absolute, relative to the
    /// model or the central model, a Desktop Connector link or a local Desktop Connector path, and the same file name beside the
    /// model as a last try), opens it in the app Windows has for it, and logs what it did.
    /// </summary>
    public static class OclCore
    {
        public const string Version = "1.0.0";
        public const string Title = "RevoBIM Open CAD Link";

        /// <summary>Above this many distinct files the user is asked before they are all opened.</summary>
        public const int AskAbove = 5;

        // ======================================================================
        // resolving
        // ======================================================================

        /// <summary>Fill in File, Tried and Problem for one source. Never throws.</summary>
        public static void Resolve(OclSource source)
        {
            try
            {
                if (source.Imported)
                {
                    source.Problem = "imported into the model, not linked: Revit keeps no file for it. Re-link it with Insert > Link CAD to be able to open it.";
                    return;
                }

                var candidates = new List<string>();
                Action<string> add = path =>
                {
                    if (string.IsNullOrWhiteSpace(path)) return;
                    path = path.Trim().Trim('"').Trim();
                    if (!candidates.Contains(path, StringComparer.OrdinalIgnoreCase)) candidates.Add(path);
                };

                // What Revit worked out, then what it stored, then any resource path.
                add(Local(source.Absolute));
                add(Local(source.Stored));
                foreach (string resource in source.ResourcePaths) add(Local(resource));

                // A relative path: against the model's folder, and the central model's.
                string stored = (source.Stored ?? "").Trim();
                if (stored.Length > 0 && !AccLink.IsLink(stored) && !IsRooted(stored))
                {
                    foreach (string host in new[] { source.HostFile, source.CentralFile })
                    {
                        string folder = FolderOf(host);
                        if (folder != null) add(Combine(folder, stored));
                    }
                }

                // A local Desktop Connector path recorded on another user's PC (C:\Users\someone\DC\ACCDocs\...): this user's copy.
                foreach (string path in candidates.ToList())
                {
                    string link = AccLink.ToLink(path);
                    if (link != null) add(AccLink.ToLocalFile(link));
                }

                // Last try: the same file name beside the model (a project folder copied or moved with its links).
                string name = FileNameOf(source.Absolute) ?? FileNameOf(source.Stored) ?? FileNameOf(source.TypeName);
                if (name != null)
                {
                    foreach (string host in new[] { source.HostFile, source.CentralFile })
                    {
                        string folder = FolderOf(host);
                        if (folder != null) add(Combine(folder, name));
                    }
                }

                foreach (string path in candidates)
                {
                    source.Tried.Add(path);
                    if (Exists(path))
                    {
                        source.File = Path.GetFullPath(path);
                        return;
                    }
                }

                source.Problem = WhyMissing(source);
            }
            catch (Exception err)
            {
                source.Problem = "the path could not be worked out: " + err.Message;
            }
        }

        /// <summary>A sentence on why the file was not found, for the user.</summary>
        private static string WhyMissing(OclSource source)
        {
            string shown = First(source.Absolute, source.Stored, string.Join(" | ", source.ResourcePaths));
            bool desktopConnector = AccLink.IsLink(source.Stored) || AccLink.IsLink(source.Absolute) ||
                                    source.ResourcePaths.Any(AccLink.IsLink) ||
                                    (shown ?? "").IndexOf("\\ACCDocs\\", StringComparison.OrdinalIgnoreCase) >= 0;
            if (desktopConnector)
                return "a Desktop Connector file that is not on this PC (" + shown + "). In Desktop Connector, select the project " +
                       "(or the file's folder) so it syncs, or open the file from Autodesk Docs.";
            if (source.Cloud)
                return "linked from the cloud (" + (shown ?? "no path given") + ") and there is no local copy. Open it from Autodesk Docs, " +
                       "or sync the project with Desktop Connector.";
            if (string.IsNullOrWhiteSpace(shown))
                return "Revit holds no path for this link. Use Manage Links > CAD Formats > Reload From to point it at the file.";
            string folder = FolderOf(shown);
            bool folderThere = folder != null && DirectoryExists(folder);
            if (shown.StartsWith("\\\\") && !folderThere)
                return "on a network share this PC cannot reach (" + shown + "). Check the network or VPN connection.";
            return "not found at " + shown + (folderThere ? " (the folder is there, the file is not: renamed, moved or deleted)" : "") +
                   ". Use Manage Links > CAD Formats > Reload From to point it at the file.";
        }

        /// <summary>A Desktop Connector link (Autodesk Docs:// / Forma:// / BIM 360://) as this user's local file; anything else as given.</summary>
        private static string Local(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (AccLink.IsLink(path)) return AccLink.ToLocalFile(path);
            // Other cloud paths (e.g. "Autodesk Docs://" spelt by Revit differently, "cloud://...") have no local file.
            if (path.IndexOf("://", StringComparison.Ordinal) > 0) return null;
            return path;
        }

        private static bool IsRooted(string path)
        {
            try { return Path.IsPathRooted(path) && !path.StartsWith("\\") || path.StartsWith("\\\\"); }
            catch (Exception) { return true; }
        }

        private static string FolderOf(string file)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(file) || file.IndexOf("://", StringComparison.Ordinal) > 0) return null;
                string folder = Path.GetDirectoryName(file);
                return string.IsNullOrWhiteSpace(folder) ? null : folder;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string FileNameOf(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return null;
                string name = Path.GetFileName(path.Replace('/', '\\').Trim());
                return string.IsNullOrWhiteSpace(name) || Path.GetExtension(name).Length < 2 ? null : name;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string Combine(string folder, string relative)
        {
            try { return Path.GetFullPath(Path.Combine(folder, relative.TrimStart('\\', '/'))); }
            catch (Exception) { return null; }
        }

        private static bool Exists(string path)
        {
            try { return !string.IsNullOrWhiteSpace(path) && System.IO.File.Exists(path); }
            catch (Exception) { return false; }
        }

        private static bool DirectoryExists(string path)
        {
            try { return Directory.Exists(path); }
            catch (Exception) { return false; }
        }

        private static string First(params string[] values)
        {
            return values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        }

        // ======================================================================
        // opening
        // ======================================================================

        /// <summary>Open a file in the app Windows has for it. Null when it opened, else why not.</summary>
        public static string OpenFile(string file)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })) { }
                return null;
            }
            catch (Win32Exception err) when (err.NativeErrorCode == 1155)
            {
                // No app is set for the extension: show Windows' "Open with" list instead.
                try
                {
                    using (Process.Start(new ProcessStartInfo("rundll32.exe", "shell32.dll,OpenAs_RunDLL " + file) { UseShellExecute = false })) { }
                    return null;
                }
                catch (Exception inner)
                {
                    return "no app on this PC opens " + Path.GetExtension(file) + " files (" + inner.Message + ")";
                }
            }
            catch (Exception err)
            {
                return err.Message;
            }
        }

        /// <summary>Open File Explorer on a file's folder with the file selected (or on the folder alone). Null when it opened.</summary>
        public static string ShowInFolder(string fileOrFolder)
        {
            try
            {
                if (System.IO.File.Exists(fileOrFolder))
                {
                    using (Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + fileOrFolder + "\"") { UseShellExecute = true })) { }
                    return null;
                }
                if (Directory.Exists(fileOrFolder))
                {
                    using (Process.Start(new ProcessStartInfo(fileOrFolder) { UseShellExecute = true })) { }
                    return null;
                }
                return "the folder is not there: " + fileOrFolder;
            }
            catch (Exception err)
            {
                return err.Message;
            }
        }

        /// <summary>The nearest folder that exists above a missing file, or null.</summary>
        public static string NearestFolder(OclSource source)
        {
            foreach (string path in source.Tried)
            {
                string folder = FolderOf(path);
                for (int i = 0; folder != null && i < 3; i++)
                {
                    if (DirectoryExists(folder)) return folder;
                    folder = FolderOf(folder);
                }
            }
            return null;
        }

        /// <summary>The distinct files to open: one per file however many link types or instances point at it.</summary>
        public static List<string> DistinctFiles(IEnumerable<OclSource> sources)
        {
            var files = new List<string>();
            foreach (OclSource source in sources)
                if (source.File != null && !files.Contains(source.File, StringComparer.OrdinalIgnoreCase))
                    files.Add(source.File);
            return files;
        }

        // ======================================================================
        // the log
        // ======================================================================

        public static string LogPath()
        {
            return Path.Combine(RevoBuild.DataDir(), "logs", "open_cad_link.txt");
        }

        /// <summary>Rewrite the log for this run: the build line, then the given lines. Never throws.</summary>
        public static void WriteLog(IEnumerable<string> lines)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath()));
                var text = new StringBuilder();
                text.AppendLine(RevoBuild.Info());
                text.AppendLine("Open CAD Link v" + Version + " | " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                foreach (string line in lines) text.AppendLine(line);
                System.IO.File.WriteAllText(LogPath(), text.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Everything known about one source, for the log.</summary>
        public static IEnumerable<string> Describe(OclSource source)
        {
            yield return "link type \"" + source.TypeName + "\" (" + source.Instances + " selected" + (source.Imported ? ", IMPORTED" : "") + ")";
            yield return "    stored=" + source.Stored + " | absolute=" + source.Absolute + " | pathType=" + source.PathType +
                         " | status=" + source.Status + " | cloud=" + source.Cloud;
            if (source.ResourcePaths.Count > 0) yield return "    resources=" + string.Join(" | ", source.ResourcePaths);
            yield return "    host=" + source.HostFile + (source.CentralFile.Length > 0 ? " | central=" + source.CentralFile : "");
            foreach (string tried in source.Tried) yield return "    tried " + tried;
            yield return source.File != null ? "    -> " + source.File : "    -> NOT FOUND: " + source.Problem;
        }
    }
}
