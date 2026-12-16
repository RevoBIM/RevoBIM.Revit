using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using RevoBIM.Helpers;
using RevoBIM.Tools.ProSheets;

namespace RevoBIM.Tools.IfcExport
{
    /// <summary>
    /// The background Revit's side. A Revit started by <see cref="IfxRun"/> carries the job folder in an environment variable;
    /// App.OnStartup sees it, builds no ribbon and hands over to this. It opens the copy of the model, exports each view with
    /// Revit's own IFC exporter, closes the copy without saving and ends. Nothing here ever touches the live model.
    /// </summary>
    public static class IfxWorker
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private static string folder;
        private static IfxJob job;
        private static readonly IfxStatus Status = new IfxStatus();
        private static bool ran;
        private static DispatcherTimer nudge;

        /// <summary>True in a Revit started to run a background export. Reads the variable once and clears it.</summary>
        public static bool IsWorker()
        {
            if (folder != null) return folder.Length > 0;
            folder = "";
            try
            {
                folder = Environment.GetEnvironmentVariable(IfxJob.EnvironmentName) ?? "";
                // Not passed on to anything this Revit starts.
                Environment.SetEnvironmentVariable(IfxJob.EnvironmentName, null);
            }
            catch (Exception) { }
            return folder.Length > 0;
        }

        public static void Start(UIControlledApplication app)
        {
            job = new IfxJob { Folder = folder };
            Say(IfxStatus.Starting, "Revit is starting");
            job.Log("background Revit started, process " + Process.GetCurrentProcess().Id + ", Revit " +
                    app.ControlledApplication.VersionNumber + " build " + app.ControlledApplication.VersionBuild +
                    ", add-in " + typeof(IfxWorker).Assembly.GetName().Version);
            app.ControlledApplication.FailuresProcessing += ClearWarnings;
            app.Idling += OnIdling;
            // Idling is only raised when a message arrives, and nobody is moving a mouse over this Revit.
            nudge = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            nudge.Tick += (sender, args) => { if (ran) nudge.Stop(); };
            nudge.Start();
        }

        private static void ClearWarnings(object sender, FailuresProcessingEventArgs args)
        {
            try { args.GetFailuresAccessor().DeleteAllWarnings(); }
            catch (Exception) { }
        }

        private static void OnIdling(object sender, IdlingEventArgs args)
        {
            if (ran) return;
            var uiapp = sender as UIApplication;
            if (uiapp == null) return;
            ran = true;
            try
            {
                using (new DialogGuard(uiapp, text => job.Log(text)))
                    Run(uiapp);
            }
            catch (Exception error)
            {
                job.Log("failed: " + error);
                Status.Error = error.Message;
                Say(IfxStatus.Failed, Status.Detail);
            }
            finally
            {
                Exit();
            }
        }

        private static void Run(UIApplication uiapp)
        {
            IfxNative.Minimise(uiapp.MainWindowHandle);
            job = IfxJob.Read(folder);
            Say(IfxStatus.Opening, "Opening the copy of " + job.ModelTitle);
            var watch = Stopwatch.StartNew();
            Document doc = Open(uiapp);
            job.Log(string.Format(Inv, "opened in {0:0.0}s: \"{1}\", workshared {2}", watch.Elapsed.TotalSeconds, doc.Title, doc.IsWorkshared));
            try
            {
                using (new IfxStatusBar(uiapp.MainWindowHandle, OnStatusBar, job.Log))
                {
                    for (int index = 0; index < job.Items.Count; index++)
                    {
                        Status.Item = index;
                        Say(IfxStatus.Exporting, "Preparing " + job.Items[index].Label);
                        watch.Restart();
                        IfxResult result;
                        try { result = Export(doc, index); }
                        catch (Exception error)
                        {
                            job.Log("item " + index + " threw: " + error);
                            result = new IfxResult { Message = error.Message };
                        }
                        Status.Results[index] = result;
                        job.Log(string.Format(Inv, "\"{0}\" {1} in {2:0.0}s {3} {4}", job.Items[index].Label,
                            result.Ok ? "written" : "NOT written", watch.Elapsed.TotalSeconds, result.Path, result.Message));
                        if (!result.Ok) job.Log("last status line: " + Status.Detail);
                    }
                }
            }
            finally
            {
                try { doc.Close(false); }
                catch (Exception error) { job.Log("the copy would not close: " + error.Message); }
                try { File.Delete(job.ModelPath); }
                catch (Exception) { /* cleared with the folder later */ }
            }
            Say(IfxStatus.Done, "");
        }

        private static Document Open(UIApplication uiapp)
        {
            bool dropped = DropLinks();
            try { return OpenCopy(uiapp); }
            catch (Exception error)
            {
                if (!dropped) throw;
                job.Log("the copy would not open with its links unloaded (" + error.Message + "), trying with them");
                RestoreLinks();
                return OpenCopy(uiapp);
            }
        }

        private static Document OpenCopy(UIApplication uiapp)
        {
            var options = new OpenOptions();
            if (job.Workshared)
            {
                options.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
                var worksets = new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets);
                worksets.Open(job.OpenWorksets.Select(id => new WorksetId(id)).ToList());
                options.SetOpenWorksetsConfiguration(worksets);
            }
            return uiapp.Application.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(job.ModelPath), options);
        }

        // Linked models are never part of these exports (a job that wants them runs in the live Revit instead), so the copy
        // opens without them: it loads sooner and takes far less memory.
        private static TransmissionData original;

        private static bool DropLinks()
        {
            try
            {
                ModelPath path = ModelPathUtils.ConvertUserVisiblePathToModelPath(job.ModelPath);
                original = TransmissionData.ReadTransmissionData(path);
                TransmissionData data = TransmissionData.ReadTransmissionData(path);
                if (data == null || original == null) return false;
                int count = 0;
                foreach (ElementId id in data.GetAllExternalFileReferenceIds())
                {
                    ExternalFileReference reference = data.GetLastSavedReferenceData(id);
                    if (reference == null || reference.ExternalFileReferenceType != ExternalFileReferenceType.RevitLink) continue;
                    data.SetDesiredReferenceData(id, reference.GetPath(), reference.PathType, false);
                    count++;
                }
                if (count == 0) return false;
                data.IsTransmitted = true;
                TransmissionData.WriteTransmissionData(path, data);
                job.Log(count + " Revit link(s) left unloaded in the copy");
                return true;
            }
            catch (Exception error)
            {
                job.Log("links could not be unloaded beforehand: " + error.Message);
                return false;
            }
        }

        private static void RestoreLinks()
        {
            try
            {
                TransmissionData.WriteTransmissionData(ModelPathUtils.ConvertUserVisiblePathToModelPath(job.ModelPath), original);
            }
            catch (Exception error) { job.Log("links could not be put back: " + error.Message); }
        }

        private static IfxResult Export(Document doc, int index)
        {
            IfxItem item = job.Items[index];
            View view = null;
            try { view = doc.GetElement(item.ViewUniqueId) as View; }
            catch (Exception) { }
            if (view == null)
                return new IfxResult { Message = "this view is not in the saved model - save the model and export again" };

            // Written here first: a network drive that drops out, or a run that is stopped, never leaves half a file in the issue.
            string local = job.OutFolder(index);
            Directory.CreateDirectory(local);
            var profile = new Dictionary<string, string>(job.Profile, StringComparer.Ordinal) { ["out.overwrite"] = "1" };
            bool debug = PsConfig.GetBool(profile, "ifc.debug", false);
            string journal = debug ? doc.Application.RecordingJournalFilename : "";
            long from = debug ? IfcToRevit.I2rDebug.Length(journal) : 0;
            PsExport.DebugReset();
            if (debug) PsExport.DebugTo = line => job.Log("  " + line);
            PsExport.SuppressOn = true; // warnings posted against the export's transaction are cleared
            PsExport.Report report = PsExport.ExportIfc(doc, new[]
            {
                new PsExport.Job(item.Key, item.Label, view.Id, item.BaseName,
                                 new Dictionary<string, string> { ["ifc"] = local }, null, view),
            }, profile);
            PsExport.DebugTo = null;
            if (!debug)
                foreach (string line in PsExport.DebugLines) job.Log("  " + line);
            else
                foreach (string line in IfcToRevit.I2rDebug.Journal(journal, from)) job.Log("  journal: " + line);
            foreach (string note in report.Notes) job.Log("  note: " + note);

            PsExport.Outcome outcome = report.Outcomes.LastOrDefault();
            if (outcome == null) return new IfxResult { Message = "the exporter reported nothing" };
            if (!outcome.Ok) return new IfxResult { Message = outcome.Message };
            string whole = Whole(outcome.Path);
            if (whole.Length > 0) return new IfxResult { Message = whole };
            return Deliver(outcome.Path, item);
        }

        /// <summary>An .ifc that was cut short has no closing line. "" when the file is complete.</summary>
        internal static string Whole(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0) return "the IFC file is empty";
            if (!string.Equals(info.Extension, ".ifc", StringComparison.OrdinalIgnoreCase)) return "";
            using (FileStream stream = info.OpenRead())
            {
                int size = (int)Math.Min(256, info.Length);
                stream.Seek(-size, SeekOrigin.End);
                var tail = new byte[size];
                int read = 0;
                while (read < size)
                {
                    int got = stream.Read(tail, read, size - read);
                    if (got <= 0) break;
                    read += got;
                }
                return Encoding.ASCII.GetString(tail, 0, read).Contains("END-ISO-10303-21") ? "" : "the IFC file is incomplete: it has no end";
            }
        }

        /// <summary>
        /// Put the finished file where it was asked for. An older file being held open by a viewer does not cost the export:
        /// the new one goes beside it under a numbered name, and the result says so.
        /// </summary>
        internal static IfxResult Deliver(string local, IfxItem item)
        {
            string suffix = Path.GetExtension(local);
            Directory.CreateDirectory(item.Folder);
            string target = Path.Combine(item.Folder, item.BaseName + suffix);
            if (!PsConfig.GetBool(job.Profile, "out.overwrite", true))
                target = PsPaths.UniqueOnDisk(item.Folder, item.BaseName, suffix);
            string part = target + ".part";
            File.Copy(local, part, true);
            string message = "";
            try
            {
                if (File.Exists(target)) File.Delete(target);
                File.Move(part, target);
            }
            catch (Exception error)
            {
                string beside = PsPaths.UniqueOnDisk(item.Folder, item.BaseName, suffix);
                job.Log("could not replace " + target + ": " + error.Message);
                File.Move(part, beside);
                message = "the existing file is in use, so this one was saved beside it";
                target = beside;
            }
            try { File.Delete(local); }
            catch (Exception) { }
            return new IfxResult { Ok = true, Path = target, Message = message };
        }

        // The exporter writes the element it is on to Revit's status bar, thousands of times a minute.
        private static readonly Stopwatch SinceWrite = Stopwatch.StartNew();

        private static void OnStatusBar(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            Status.Detail = text.Trim();
            if (SinceWrite.ElapsedMilliseconds < 750) return;
            SinceWrite.Restart();
            Status.Write(job);
        }

        private static void Say(string state, string detail)
        {
            Status.State = state;
            Status.Detail = detail ?? "";
            Status.Write(job);
            job.Log(state + ": " + Status.Detail + (Status.Error.Length > 0 ? " - " + Status.Error : ""));
        }

        /// <summary>
        /// End this process, only ever itself, with the copy closed and the results written. Not Revit's own Exit: that saves the
        /// toolbar, panes and window layout for this user, and this Revit has no RevoBIM ribbon and a minimised window.
        /// </summary>
        private static void Exit()
        {
            job.Log("ending the background Revit");
            Process.GetCurrentProcess().Kill();
        }
    }
}
