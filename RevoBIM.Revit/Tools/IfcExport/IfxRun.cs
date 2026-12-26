using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Autodesk.Revit.DB;
using RevoBIM.Tools.ProSheets;

namespace RevoBIM.Tools.IfcExport
{
    /// <summary>
    /// The live Revit's side of a background IFC export: plan it while Revit is free (<see cref="Plan"/>), then copy the model
    /// file and start the second Revit off Revit's thread (<see cref="Launch"/>), then look in on it (<see cref="Look"/>).
    /// </summary>
    public sealed class IfxRun
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>A Revit that has not reached its first idle moment by now is waiting on a question.</summary>
        public static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(10);

        public readonly IfxJob Job;
        /// <summary>The live model had changes that were not saved: they are not in the copy.</summary>
        public bool Unsaved;
        public bool Cancelled { get; private set; }
        /// <summary>Debug mode: the report to write instead of the usual log, and what goes above the log in it.</summary>
        public string ReportPath = "";
        public string ReportHead = "";

        private readonly string source;
        private readonly string year;
        private readonly object gate = new object();
        private Process process;
        private DateTime startedAt;

        private IfxRun(IfxJob job, string source, string year)
        {
            Job = job;
            this.source = source;
            this.year = year;
        }

        // ============================================================
        // planning - on Revit's thread
        // ============================================================

        /// <summary>Why these settings cannot be exported from a copy, or "".</summary>
        public static string WhyNot(Dictionary<string, string> profile)
        {
            if (PsConfig.GetText(profile, "ifc.linked_files", "none") != "none")
                return "Linked Files is set to export, and the background copy opens without its links";
            if (PsConfig.GetBool(profile, "ifc.store_guid", false))
                return "storing the IFC GUID writes to the model, and the background copy is thrown away";
            if (PsConfig.GetBool(profile, "ifc.active_view_geometry", false))
                return "it is set to use the active view's geometry, and the background copy has no active view";
            return "";
        }

        /// <summary>A run ready to launch, or null and the reason there cannot be one.</summary>
        public static IfxRun Plan(Document doc, IEnumerable<PsExport.Job> jobs, Dictionary<string, string> profile, out string reason)
        {
            reason = WhyNot(profile);
            if (reason.Length > 0) return null;
            string year = doc.Application.VersionNumber;
            string source = SourceFile(doc, year);
            if (source.Length == 0)
            {
                reason = "the model has no saved file on this computer to copy";
                return null;
            }
            string root = IfxJob.Root();
            long size = new FileInfo(source).Length;
            try
            {
                Directory.CreateDirectory(root);
                // The copy, and room for Revit and the IFC beside it.
                if (new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace < size * 3)
                {
                    reason = "there is not enough free space on " + Path.GetPathRoot(root) + " for a copy of the model";
                    return null;
                }
            }
            catch (Exception error)
            {
                reason = "the working folder could not be made: " + error.Message;
                return null;
            }
            ClearOld(root);

            var job = new IfxJob
            {
                Folder = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd-HHmmss", Inv) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6)),
                ModelTitle = doc.Title,
                Workshared = doc.IsWorkshared,
                Profile = new Dictionary<string, string>(profile, StringComparer.Ordinal),
            };
            if (doc.IsWorkshared)
            {
                job.OpenWorksets.AddRange(new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset)
                    .Where(workset => workset.IsOpen).Select(workset => workset.Id.IntegerValue));
            }
            foreach (PsExport.Job one in jobs)
            {
                Element view = doc.GetElement(one.ElementId);
                if (view == null) continue;
                job.Items.Add(new IfxItem
                {
                    Key = one.Key,
                    Label = one.Label,
                    ViewId = one.Key,
                    ViewUniqueId = view.UniqueId,
                    Folder = one.FolderFor("ifc"),
                    BaseName = one.BaseName,
                });
            }
            if (job.Items.Count == 0)
            {
                reason = "no 3D view was left to export";
                return null;
            }
            Directory.CreateDirectory(job.Folder);
            var run = new IfxRun(job, source, year);
            try { run.Unsaved = doc.IsModified; }
            catch (Exception) { }
            job.Log(string.Format(Inv, "background IFC export {0}: \"{1}\", Revit {2}, {3:0.0} MB, workshared {4}, cloud {5}, unsaved changes {6}, {7} view(s), {8} workset(s) open",
                IfxJob.Version, job.ModelTitle, year, size / 1048576.0, doc.IsWorkshared, doc.IsModelInCloud, run.Unsaved,
                job.Items.Count, job.OpenWorksets.Count));
            job.Log("source: " + source);
            foreach (var pair in profile.Where(p => p.Key.StartsWith("ifc.", StringComparison.Ordinal)).OrderBy(p => p.Key, StringComparer.Ordinal))
                job.Log("  " + pair.Key + " = " + pair.Value);
            return run;
        }

        /// <summary>The file holding the model as last saved here: the model's own file, or Revit's local copy of a cloud model.</summary>
        internal static string SourceFile(Document doc, string year)
        {
            try
            {
                if (!doc.IsModelInCloud) return File.Exists(doc.PathName) ? doc.PathName : "";
                ModelPath path = doc.GetCloudModelPath();
                return CacheFolders(year).Select(cache => CachedModel(cache, path.GetProjectGUID(), path.GetModelGUID())).FirstOrDefault(found => found.Length > 0) ?? "";
            }
            catch (Exception) { return ""; }
        }

        /// <summary>Where Revit keeps its copies of cloud models: the folder set in Options > Cloud Model (Revit.ini) first, then the usual one.</summary>
        internal static IEnumerable<string> CacheFolders(string year)
        {
            string name = "Autodesk Revit " + year, moved = "";
            try
            {
                string ini = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk", "Revit", name, "Revit.ini");
                bool inside = false;
                foreach (string line in File.Exists(ini) ? File.ReadAllLines(ini) : new string[0])
                {
                    if (line.StartsWith("[", StringComparison.Ordinal)) inside = line.Trim().Equals("[CloudModelCache]", StringComparison.OrdinalIgnoreCase);
                    else if (inside && line.StartsWith("Cachelocation=", StringComparison.OrdinalIgnoreCase)) moved = Environment.ExpandEnvironmentVariables(line.Substring(line.IndexOf('=') + 1).Trim());
                }
            }
            catch (Exception) { }
            if (moved.Length > 0)
            {
                yield return Path.Combine(moved, name, "CollaborationCache");
                yield return Path.Combine(moved, "CollaborationCache");
                yield return moved;
            }
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Autodesk", "Revit", name, "CollaborationCache");
        }

        /// <summary>&lt;cache&gt;\&lt;user&gt;\&lt;project&gt;\&lt;model&gt;.rvt, the newest where more than one user has signed in here.</summary>
        internal static string CachedModel(string cache, Guid project, Guid model)
        {
            if (!Directory.Exists(cache)) return "";
            return Directory.GetDirectories(cache)
                .Select(user => Path.Combine(user, project.ToString("D"), model.ToString("D") + ".rvt"))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault() ?? "";
        }

        /// <summary>Job folders left by a run that ended badly. One still in use is locked and stays.</summary>
        private static void ClearOld(string root)
        {
            foreach (string folder in Directory.GetDirectories(root))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-2)) Directory.Delete(folder, true);
                }
                catch (Exception) { }
            }
        }

        // ============================================================
        // running - off Revit's thread
        // ============================================================

        /// <summary>Copy the model and start the second Revit. Slow (the copy): call it from a worker thread. Throws with the reason.</summary>
        public void Launch()
        {
            Copy();
            if (!Job.Write()) throw new IOException("The job file could not be written in " + Job.Folder);
            lock (gate)
            {
                if (Cancelled) return;
                var start = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName)
                {
                    Arguments = ("/nosplash " + Language()).Trim(),
                    UseShellExecute = false,
                };
                start.EnvironmentVariables[IfxJob.EnvironmentName] = Job.Folder;
                process = Process.Start(start);
                startedAt = DateTime.Now;
                // The Revit being worked in always comes first.
                try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
                catch (Exception) { }
            }
            Job.Log("started " + year + " as process " + process.Id);
        }

        /// <summary>The live Revit's own /language switch, so property names come out in the same language.</summary>
        private static string Language()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int index = 1; index + 1 < args.Length; index++)
            {
                if (string.Equals(args[index], "/language", StringComparison.OrdinalIgnoreCase) && args[index + 1].All(char.IsLetter))
                    return "/language " + args[index + 1];
            }
            return "";
        }

        private void Copy()
        {
            var watch = Stopwatch.StartNew();
            for (int attempt = 1; ; attempt++)
            {
                DateTime before = File.GetLastWriteTimeUtc(source);
                using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var to = new FileStream(Job.ModelPath, FileMode.Create, FileAccess.Write))
                {
                    var buffer = new byte[4 * 1024 * 1024];
                    int read;
                    while ((read = from.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (Cancelled) return;
                        to.Write(buffer, 0, read);
                    }
                }
                // Saved while it was being read: what was copied may be half of each.
                if (File.GetLastWriteTimeUtc(source) == before) break;
                if (attempt == 3) throw new IOException("The model was being saved each time it was copied. Try again in a moment.");
                Job.Log("the model was saved during the copy, copying again");
                Thread.Sleep(3000);
            }
            File.SetAttributes(Job.ModelPath, FileAttributes.Normal);
            Job.Log(string.Format(Inv, "model copied in {0:0.0}s", watch.Elapsed.TotalSeconds));
        }

        /// <summary>How it stands now. State is Done or Failed once there is nothing more to wait for.</summary>
        public IfxStatus Look()
        {
            Process running;
            lock (gate) running = process;
            // Asked before the file is read: a run that finishes in between is seen as finished next time, never as a crash.
            bool gone = running != null && running.HasExited;
            IfxStatus status = IfxStatus.Read(Job, Job.Items.Count) ?? new IfxStatus { State = IfxStatus.Starting };
            if (status.State == IfxStatus.Done || status.State == IfxStatus.Failed) return status;
            if (gone)
            {
                int code = 0;
                try { code = running.ExitCode; }
                catch (Exception) { }
                status.Error = "The background Revit closed before it finished (code " + code.ToString(Inv) + ")." + LastLine(status);
                status.State = IfxStatus.Failed;
            }
            else if (running != null && status.State == IfxStatus.Starting && DateTime.Now - startedAt > StartLimit)
            {
                Kill();
                status.Error = "The background Revit did not get going within " + StartLimit.TotalMinutes.ToString("0", Inv) +
                               " minutes. It may have been waiting on a question, such as a sign-in or an add-in's own message.";
                status.State = IfxStatus.Failed;
            }
            return status;
        }

        private static string LastLine(IfxStatus status)
        {
            return status.State == IfxStatus.Exporting && status.Detail.Length > 0 ? " The last thing it was doing: " + status.Detail : "";
        }

        /// <summary>Processor time the background Revit has used, to tell slow from stuck.</summary>
        public TimeSpan Worked()
        {
            try
            {
                Process running;
                lock (gate) running = process;
                if (running == null || running.HasExited) return TimeSpan.Zero;
                running.Refresh();
                return running.TotalProcessorTime;
            }
            catch (Exception) { return TimeSpan.Zero; }
        }

        /// <summary>Stop it. Only ever the Revit this run started, and that one holds nothing but a copy.</summary>
        public void Cancel()
        {
            lock (gate) Cancelled = true;
            Job.Log("cancelled");
            Kill();
        }

        private void Kill()
        {
            try
            {
                lock (gate)
                {
                    if (process != null && !process.HasExited) process.Kill();
                }
            }
            catch (Exception error) { Job.Log("the background Revit would not stop: " + error.Message); }
        }

        /// <summary>Keep the log where the other logs are, and clear the job folder once Revit has let go of it.</summary>
        public string Finish()
        {
            string kept = "";
            try
            {
                kept = Path.Combine(Path.GetDirectoryName(PsConfig.ErrorPath()), "ifc_background_debug.txt");
                if (ReportPath.Length > 0) kept = ReportPath;
                File.WriteAllText(kept, ReportHead + File.ReadAllText(Job.LogPath), new UTF8Encoding(false));
            }
            catch (Exception) { kept = ""; }
            var clear = new Thread(() =>
            {
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    Process running;
                    lock (gate) running = process;
                    try
                    {
                        if (running == null || running.HasExited)
                        {
                            if (Directory.Exists(Job.Folder)) Directory.Delete(Job.Folder, true);
                            return;
                        }
                    }
                    catch (Exception) { }
                    Thread.Sleep(5000);
                }
            }) { IsBackground = true };
            clear.Start();
            return kept;
        }
    }
}
