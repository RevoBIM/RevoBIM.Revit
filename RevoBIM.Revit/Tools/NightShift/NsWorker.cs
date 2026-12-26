using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using RevoBIM.Tools.IfcExport;
using RevoBIM.Tools.ProSheets;

namespace RevoBIM.Tools.NightShift
{
    /// <summary>
    /// The side of the RevoBIM Night Shift app that runs in Revit. The Revit it starts carries the job folder in an environment variable;
    /// App.OnStartup sees it, builds no ribbon and hands over to this, which opens one model, runs the routines, leaves the model as asked
    /// and ends. Nobody is there to answer anything, so whatever is in doubt is left alone and written in the report.
    /// </summary>
    public static class NsWorker
    {
        private static string folder;
        private static NsJob job;
        private static readonly NsStatus Status = new NsStatus();
        private static readonly Stopwatch SinceWrite = Stopwatch.StartNew(), SinceStart = Stopwatch.StartNew();
        private static bool ran;
        private static DispatcherTimer nudge;

        /// <summary>True in a Revit started by the app. Reads the variable once and clears it, so nothing this Revit starts inherits it.</summary>
        public static bool IsWorker()
        {
            if (folder != null) return folder.Length > 0;
            folder = "";
            try
            {
                folder = Environment.GetEnvironmentVariable(Ns.EnvironmentName) ?? "";
                Environment.SetEnvironmentVariable(Ns.EnvironmentName, null);
            }
            catch (Exception) { }
            return folder.Length > 0;
        }

        public static void Start(UIControlledApplication app)
        {
            job = new NsJob { Folder = folder };
            job.Log("Revit " + app.ControlledApplication.VersionNumber + " build " + app.ControlledApplication.VersionBuild + " started, process " +
                    Process.GetCurrentProcess().Id + ", " + Helpers.RevoBuild.Info());
            Say(NsStatus.Starting, "Revit is loading");
            // From the very start: other add-ins ask their questions while Revit loads.
            app.DialogBoxShowing += Answer;
            app.ControlledApplication.FailuresProcessing += Settle;
            app.Idling += OnIdling;
            // Idling is only raised when a message arrives, and nobody is moving a mouse over this Revit.
            nudge = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            nudge.Tick += (sender, args) => { if (ran) nudge.Stop(); };
            nudge.Start();
        }

        private static void Answer(object sender, DialogBoxShowingEventArgs args)
        {
            try
            {
                string id = args.DialogId ?? "", text = args is TaskDialogShowingEventArgs task ? task.Message : args is MessageBoxShowingEventArgs box ? box.Message : "";
                // Links that cannot be found: carry on without them. A new add-in: Always Load, by the setting. Anything else: OK, or failing that Cancel or Close.
                int[] answers = Ns.Answers(id);
                int given = answers.FirstOrDefault(answer => args.OverrideResult(answer));
                job.Log("Revit asked " + (id.Length > 0 ? id : "something") + ", " + (given == 0 ? "and could NOT be answered" : "answered " + given) + (string.IsNullOrEmpty(text) ? "" : ": " + text.Replace("\r", " ").Replace("\n", " ")));
            }
            catch (Exception error) { job.Log("a question from Revit could not be answered: " + error.Message); }
        }

        /// <summary>Warnings are cleared. An error would put a question on the screen, whose answers include deleting elements: that change is undone instead.</summary>
        private static void Settle(object sender, FailuresProcessingEventArgs args)
        {
            try
            {
                FailuresAccessor failures = args.GetFailuresAccessor();
                if (TemplateBuilder.TbJob.IsIn(folder))
                    foreach (FailureMessageAccessor warning in failures.GetFailureMessages(FailureSeverity.Warning)) TemplateBuilder.TbWorker.Heard(warning.GetDescriptionText());
                failures.DeleteAllWarnings();
                List<FailureMessageAccessor> errors = failures.GetFailureMessages().Where(one => one.GetSeverity() != FailureSeverity.Warning).ToList();
                if (errors.Count == 0) return;
                job.Log("UNDONE \"" + failures.GetTransactionName() + "\", because of: " + string.Join(" / ", errors.Select(one => one.GetDescriptionText()).Distinct().Take(5)));
                args.SetProcessingResult(FailureProcessingResult.ProceedWithRollBack);
            }
            catch (Exception) { }
        }

        private static void OnIdling(object sender, IdlingEventArgs args)
        {
            if (ran || !(sender is UIApplication uiapp)) return;
            // Started by the Project Template Builder in Revit instead of by the app: its own job, on a copy of a template.
            if (TemplateBuilder.TbJob.IsIn(folder))
            {
                ran = true;
                try
                {
                    IfxNative.Minimise(uiapp.MainWindowHandle);
                    TemplateBuilder.TbWorker.Run(uiapp, folder, job.Log);
                }
                catch (Exception error) { job.Log("failed: " + error); }
                finally { Exit(); }
                return;
            }
            try
            {
                if (job.Shift.Models.Count == 0)
                {
                    job = NsJob.Read(folder);
                    if (!job.Shift.ShowRevit) IfxNative.Minimise(uiapp.MainWindowHandle);
                }
                // A model on Autodesk Docs needs the sign-in, which Revit does in its own time after it has loaded.
                if (job.Model.IsCloud && !Autodesk.Revit.ApplicationServices.Application.IsLoggedIn && SinceStart.Elapsed < TimeSpan.FromMinutes(5))
                {
                    if (Status.Stage != "Waiting for the Autodesk sign-in") Say(NsStatus.Starting, "Waiting for the Autodesk sign-in");
                    return;
                }
            }
            catch (Exception error)
            {
                job.Log("failed: " + error);
                Status.Error = error.Message;
                ran = true;
                Exit();
            }
            ran = true;
            try { Run(uiapp); }
            catch (Exception error)
            {
                job.Log("failed: " + error);
                Status.Error = error.Message;
            }
            finally { Exit(); }
        }

        // Only ever itself, with the model closed. Revit's own Exit would save a window layout with no RevoBIM ribbon.
        private static void Exit()
        {
            Say(NsStatus.Done, "");
            job.Log("ending this Revit");
            Process.GetCurrentProcess().Kill();
        }

        private static void Run(UIApplication uiapp)
        {
            NsShift shift = job.Shift;
            PsExport.SuppressOn = true; // warnings posted against an export's transaction are cleared
            PsExport.DebugTo = line => job.Log("  " + line);
            using (new IfxStatusBar(uiapp.MainWindowHandle, OnStatusBar, job.Log))
            {
                Say(NsStatus.Opening, "Opening " + job.Model.Name);
                Stopwatch clock = Stopwatch.StartNew();
                Document doc = NsModels.Open(uiapp, job, stage => Say(NsStatus.Opening, stage));
                NsModels.Borrowed before = null;
                try
                {
                    job.Log("opened in " + clock.Elapsed.TotalSeconds.ToString("0.0", Ns.Inv) + " s: " + doc.Title + ", workshared " + doc.IsWorkshared + ", read only " + doc.IsReadOnly + ", path " + doc.PathName);
                    if (doc.IsFamilyDocument) throw new InvalidOperationException("This is a family, not a model.");
                    NsModels.RememberWorksets(doc, job.Model, shift, job.Log);
                    if (doc.IsWorkshared)
                    {
                        Say(NsStatus.Opening, "Checking what is already borrowed");
                        before = NsModels.ReadBorrowed(doc);
                        job.Log(before.ToString());
                    }
                    for (int index = 0; index < shift.Routines.Count && !Stopped(); index++)
                    {
                        NsRoutine routine = shift.Routines[index];
                        Status.Step = index;
                        Say(NsStatus.Working, routine.KindName);
                        clock.Restart();
                        PsExport.DebugReset();
                        NsOutcome outcome;
                        try { outcome = NsRoutines.Run(uiapp, doc, routine, Progress, Stopped); }
                        catch (Exception error)
                        {
                            job.Log(routine.KindName + " threw: " + error);
                            outcome = new NsOutcome { Message = error.Message };
                        }
                        Status.Outcomes[index] = outcome;
                        job.Log(routine + ": " + (outcome.Ok ? "done" : "FAILED") + " in " + clock.Elapsed.TotalSeconds.ToString("0.0", Ns.Inv) + " s. " + outcome.Message + string.Concat(outcome.Notes.Select(note => "\r\n          note: " + note)));
                    }
                    Say(NsStatus.Finishing, shift.Finish == NsShift.Sync && !Stopped() ? (doc.IsWorkshared ? "Synchronising with central" : "Saving") : "Closing the model");
                    try { Status.Finish = NsModels.Leave(doc, shift, before, Stopped(), job.Log); }
                    catch (Exception error)
                    {
                        job.Log("leaving the model threw: " + error);
                        Status.Finish = new NsOutcome { Message = (doc.IsWorkshared ? "Not synchronised: " : "Not saved: ") + error.Message };
                    }
                    job.Log("finish: " + Status.Finish.Message);
                }
                finally
                {
                    Say(NsStatus.Finishing, "Closing the model");
                    try { if (doc.IsValidObject) doc.Close(false); }
                    catch (Exception error) { job.Log("the model would not close: " + error.Message); }
                }
            }
        }

        private static bool Stopped() { return File.Exists(job.StopPath); }

        private static void Progress(int at, int total, string label, string format)
        {
            Status.At = at;
            Status.Total = total;
            Status.Stage = job.Shift.Routines[Status.Step].KindName + ", " + format + " " + at + " of " + total;
            Status.Detail = label;
            Status.Write(job);
        }

        // The exporters write to the status bar thousands of times a minute.
        private static void OnStatusBar(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || SinceWrite.ElapsedMilliseconds < 1000) return;
            SinceWrite.Restart();
            Status.Detail = text.Trim();
            Status.Write(job);
        }

        private static void Say(string state, string stage)
        {
            Status.State = state;
            Status.Stage = stage;
            Status.Detail = "";
            Status.At = Status.Total = 0;
            Status.Write(job);
            job.Log(state + (stage.Length > 0 ? ": " + stage : ""));
        }
    }
}
