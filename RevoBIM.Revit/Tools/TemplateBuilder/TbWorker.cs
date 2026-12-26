using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.ModelCleanup;

namespace RevoBIM.Tools.TemplateBuilder
{
    /// <summary>
    /// The side that runs in a Revit started by TbRun, inside Night Shift's worker (NsWorker answers Revit's questions, clears its
    /// warnings and ends it). In the main file's year it makes the clean copy and the first template; in a newer year it upgrades
    /// that template. Either way it then opens the finished file again and checks it. It never sees the main file, only a copy.
    /// </summary>
    public static class TbWorker
    {
        private static string folder;
        private static TbStatus status;
        private static Action<string> log;
        private static readonly List<string> Warnings = new List<string>();
        private static bool compact = true;
        private static readonly Stopwatch SinceWrite = Stopwatch.StartNew();

        /// <summary>Called by NsWorker for each warning before it clears them, so an upgrade's are all in the report.</summary>
        public static void Heard(string warning)
        {
            if (!string.IsNullOrWhiteSpace(warning)) Warnings.Add(warning.Replace("\r", " ").Replace("\n", " "));
        }

        public static void Run(UIApplication uiapp, string jobFolder, Action<string> logTo)
        {
            folder = jobFolder;
            log = logTo;
            status = new TbStatus();
            try
            {
                TbJob job = TbJob.Read(folder);
                if (job == null) throw new InvalidDataException("The job could not be read");
                log(TbCore.ToolName + " " + TbCore.Version + ", " + job.Kind + ", " + job.Source + " -> " + job.Out);
                compact = job.Settings.Compact;
                TbStrip.RequireStaging(job.Source, job.Staging);
                TbStrip.RequireStaging(job.Out, job.Staging);
                if (uiapp.Application.VersionNumber != job.Year.ToString()) throw new InvalidOperationException("This is Revit " + uiapp.Application.VersionNumber + ", not " + job.Year);
                if (job.Kind == TbJob.Build) Build(uiapp, job);
                else Upgrade(uiapp, job);
                Verify(uiapp, job);
                if (Warnings.Count > 0) Check(TbCheck.Amber, "Revit gave " + Count(Warnings.Count, "warning"), Warnings.GroupBy(w => w).Select(g => g.Count() + " x " + g.Key));
            }
            catch (Exception error)
            {
                log("failed: " + error);
                status.Error = error.Message;
            }
            status.Done = true;
            Write();
        }

        // ---------------------------------------------------------- the main file's year

        private static void Build(UIApplication uiapp, TbJob job)
        {
            Say("Opening the copy", 0.02);
            var options = new OpenOptions { Audit = job.Settings.Audit };
            if (job.Workshared) options.DetachFromCentralOption = DetachFromCentralOption.DetachAndDiscardWorksets;
            Document doc = uiapp.Application.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(job.Source), options);
            try
            {
                log("opened " + doc.Title + ", workshared " + doc.IsWorkshared + ", path \"" + doc.PathName + "\"");
                if (doc.IsWorkshared) throw new InvalidOperationException("Revit opened the copy with its worksets still in it");
                if (job.Workshared)
                {
                    // A detached model has no file of its own. Given one inside staging, it can be proved to be the copy, and it is an
                    // ordinary saved project before it becomes a template.
                    Say("Saving the detached copy", 0.12);
                    doc.SaveAs(Path.Combine(job.Staging, "copy.rvt"), Saving());
                }

                Say("Comparing the copy with the main file", 0.15);
                TbProject project = TbScan.Read(doc, log);
                Current(job, project, doc);

                var strip = new TbStrip(doc, job, (text, part) => Say(text, 0.2 + 0.4 * part), log);
                strip.Run(project);
                Say("Writing the version", 0.62);
                strip.Finish();
                if (strip.Held.Count > 0) Check(TbCheck.Amber, Count(strip.Held.Count, "item") + " marked to go could not be removed", strip.Held);
                if (strip.LaterFound > 0) Check(TbCheck.Green, Count(strip.LaterFound, "more item") + " became unused and went too");

                TbProject clean = TbScan.Read(doc, log);
                Kept(project, clean, strip);
                TbJson.Save(job.CleanFacts, TbFacts.Of(clean, job.NewVersion));

                Say("Saving the template", 0.66);
                SaveTemplate(uiapp, doc, job);
            }
            finally { Close(doc); }
        }

        /// <summary>The copy has to be the main file as it is open now: the same version, and everything in it.</summary>
        private static void Current(TbJob job, TbProject copy, Document doc)
        {
            string version = TbScan.InfoValue(doc, job.Settings.VersionParameter);
            if (version != job.OldVersion) throw new InvalidOperationException("The copy is not the main file as it is now: its version is \"" + version + "\" and not \"" + job.OldVersion + "\". Sync or save the main file and try again");
            var main = TbJson.Load<TbFacts>(job.MainFacts);
            if (main == null) throw new InvalidDataException("The list of what is in the main file could not be read");
            List<string> missing, extra;
            TbFacts.Compare(main, TbFacts.Of(copy, version), out missing, out extra);
            foreach (string one in extra) log("only in the copy: " + one);
            if (missing.Count > 0) throw new InvalidOperationException("The copy is not the main file as it is now: " + Count(missing.Count, "item") + " missing (" + string.Join("; ", missing.Take(3)) + "). Sync or save the main file and try again");
            Check(TbCheck.Green, "The copy matches the open main file: " + copy.Items.Count().ToString("N0") + " items");
        }

        private static void Kept(TbProject before, TbProject after, TbStrip strip)
        {
            var there = new HashSet<string>(after.Items.Select(i => i.Uid));
            var gone = new List<string>();
            foreach (TbCategory category in before.Categories)
            {
                // What is drawn in a view, and its clouds, go with the view. That is the view's setting at work, not a loss.
                if (category.Key == "drawn" || category.Key == "clouds") continue;
                gone.AddRange(category.Items.Where(i => !i.Remove && !strip.Removed.Contains(i.Uid) && !there.Contains(i.Uid)).Select(i => category.Name + ": " + i.Name));
            }
            if (gone.Count > 0) Check(TbCheck.Red, Count(gone.Count, "item") + " marked to keep went from the copy", gone);
            else Check(TbCheck.Green, "Everything marked to keep is there");
        }

        /// <summary>
        /// Straight to .rte first. If Revit will not start a project from that file, the second way: the clean project, saved and
        /// closed, is opened again and saved as a template. Closes the document: Revit may keep a file it has open to itself, and
        /// that would look like a file it refused.
        /// </summary>
        private static void SaveTemplate(UIApplication uiapp, Document doc, TbJob job)
        {
            string between = Path.Combine(job.Staging, "clean.rvt"), refused;
            doc.SaveAs(between, Saving());
            try
            {
                doc.SaveAs(job.Out, Saving());
                Close(doc);
                refused = Refused(uiapp, job.Out);
            }
            catch (Exception error) { refused = error.Message; }
            if (refused.Length == 0)
            {
                Check(TbCheck.Green, "Saved straight to .rte, and Revit starts a new project from it");
                return;
            }
            log("saving straight to .rte did not give a template: " + refused + ". Trying again from the saved project");
            Say("Saving the template another way", 0.72);
            Close(doc);
            if (File.Exists(job.Out)) File.Delete(job.Out);
            Document again = uiapp.Application.OpenDocumentFile(between);
            try { again.SaveAs(job.Out, Saving()); }
            finally { Close(again); }
            refused = Refused(uiapp, job.Out);
            if (refused.Length > 0) throw new InvalidOperationException("Revit would not save a template it can start a project from: " + refused);
            Check(TbCheck.Green, "Saved to .rte from the saved project, and Revit starts a new project from it");
        }

        private static SaveAsOptions Saving() { return new SaveAsOptions { OverwriteExistingFile = true, Compact = compact, MaximumBackups = 1 }; }

        /// <summary>The only sure test of a template: Revit starts a new project from it. "" when it does.</summary>
        private static string Refused(UIApplication uiapp, string path)
        {
            Document fresh = null;
            try
            {
                fresh = uiapp.Application.NewProjectDocument(path);
                return fresh == null ? "Revit gave no project" : "";
            }
            catch (Exception error) { return error.Message; }
            finally { Close(fresh); }
        }

        // ---------------------------------------------------------- a newer year

        private static void Upgrade(UIApplication uiapp, TbJob job)
        {
            Say("Opening and upgrading the template", 0.05);
            Document doc = uiapp.Application.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(job.Source), new OpenOptions());
            try
            {
                Say("Saving it for " + job.Year, 0.45);
                doc.SaveAs(job.Out, Saving());
            }
            finally { Close(doc); }
        }

        // ---------------------------------------------------------- the checks on the finished file

        private static void Verify(UIApplication uiapp, TbJob job)
        {
            Say("Checking the finished file", 0.78);
            var clean = TbJson.Load<TbFacts>(job.CleanFacts);
            if (clean == null) throw new InvalidDataException("The list of what should be in the file could not be read");

            BasicFileInfo info = null;
            try { info = BasicFileInfo.Extract(job.Out); }
            catch (Exception error) { log("the file's own details could not be read: " + error.Message); }
            if (info == null) Check(TbCheck.Amber, "The file's year could not be read from outside");
            else if (info.Format != job.Year.ToString()) Check(TbCheck.Red, "The file is in Revit " + info.Format + ", not " + job.Year);
            else Check(TbCheck.Green, "It is a Revit " + job.Year + " file");

            Document doc = uiapp.Application.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(job.Out), new OpenOptions());
            try
            {
                if (doc.IsWorkshared) Check(TbCheck.Red, "The file is workshared");
                string version = TbScan.InfoValue(doc, job.Settings.VersionParameter);
                if (version == job.NewVersion) Check(TbCheck.Green, "The version is " + version);
                else Check(TbCheck.Red, "The version is \"" + version + "\", not \"" + job.NewVersion + "\"");
                if (TbStore.ReadText(doc).Length > 0) Check(TbCheck.Red, "The tool's own settings are still in the file");
                TbProject found = TbScan.Read(doc, log);
                Same(clean, TbFacts.Of(found, version), "the first template", TbCheck.Red);
                foreach (TbCategory category in found.Categories.Where(c => c.Key.StartsWith("links_", StringComparison.Ordinal)))
                {
                    TbCategorySetting set = job.Settings.For(category.Key);
                    if (set != null && set.Mode == TbMode.RemoveAll) Check(TbCheck.Amber, category.Name + " are still in the file", category.Items.Select(i => i.Name));
                }
            }
            finally { Close(doc); }

            Say("Starting a project from it", 0.92);
            Document fresh = null;
            try
            {
                fresh = uiapp.Application.NewProjectDocument(job.Out);
                if (fresh == null) Check(TbCheck.Red, "Revit would not start a project from it");
                else Same(clean, TbFacts.Of(TbScan.Read(fresh, log), ""), "a new project started from it", TbCheck.Amber);
            }
            catch (Exception error) { Check(TbCheck.Red, "Revit would not start a project from it: " + error.Message); }
            finally { Close(fresh); }
        }

        private static void Same(TbFacts clean, TbFacts found, string what, string level)
        {
            List<string> missing, extra;
            TbFacts.Compare(clean, found, out missing, out extra);
            bool project = level == TbCheck.Amber;
            if (missing.Count > 0) Check(level, project ? Count(missing.Count, "item") + " did not come through to " + what : Count(missing.Count, "kept item") + " missing", missing);
            else Check(TbCheck.Green, project ? "Everything comes through to " + what : "Everything in " + what + " is there: " + clean.Categories.Sum(c => c.Items.Count).ToString("N0") + " items");
            if (extra.Count > 0) Check(TbCheck.Amber, Count(extra.Count, "item") + (project ? " more in " + what : " added by Revit"), extra);
        }

        // ---------------------------------------------------------- helpers

        private static string Count(int count, string what) { return count.ToString("N0") + " " + what + (count == 1 ? "" : "s"); }

        private static void Close(Document doc)
        {
            try { if (doc != null && doc.IsValidObject) doc.Close(false); }
            catch (Exception error) { log("a file would not close: " + error.Message); }
        }

        private static void Check(string level, string text, IEnumerable<string> details = null)
        {
            status.Checks.Add(new TbCheck { Level = level, Text = text, Details = details == null ? new List<string>() : details.ToList() });
            log(level + ": " + text);
        }

        private static void Say(string stage, double part)
        {
            bool same = stage == status.Stage;
            status.Stage = stage;
            status.Part = part;
            if (same && SinceWrite.ElapsedMilliseconds < 400) return;
            SinceWrite.Restart();
            if (!same) log(stage);
            Write();
        }

        private static void Write()
        {
            try { TbJson.Save(Path.Combine(folder, TbStatus.FileName), status); }
            catch (Exception error) { log("the status could not be written: " + error.Message); }
        }
    }
}
