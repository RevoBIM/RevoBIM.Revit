using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace RevoBIM.Tools.NightShift
{
    /// <summary>
    /// A wake-up of the RevoBIM Night Shift app: an ordinary Revit, ribbon and all, started with the job folder in an environment variable.
    /// Once Revit has loaded (and signed in, for a model on Autodesk Docs) it opens the models with the worksets already chosen, so Revit has
    /// nothing to ask, says yes to whatever else it asks while they open, runs any routines, and leaves them open for whoever is there.
    /// Unlike NsWorker it never ends Revit and never synchronises: the models are the user's to work in.
    /// </summary>
    public static class NsWake
    {
        private static string folder;
        private static NsJob job = new NsJob();
        private static readonly NsStatus Status = new NsStatus();
        private static readonly Stopwatch SinceStart = Stopwatch.StartNew();
        private static UIControlledApplication controlled;
        private static ExternalEvent opener;
        private static DispatcherTimer nudge;
        /// <summary>Revit's questions are answered while the models open, and for a short while after, never once the user is at work.</summary>
        private static bool answering, begun;

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int how);

        /// <summary>True in a Revit a wake-up started. Reads the variable once and clears it, so nothing this Revit starts inherits it.</summary>
        public static bool IsWake()
        {
            if (folder != null) return folder.Length > 0;
            folder = "";
            try
            {
                folder = Environment.GetEnvironmentVariable(Ns.WakeName) ?? "";
                Environment.SetEnvironmentVariable(Ns.WakeName, null);
            }
            catch (Exception) { }
            return folder.Length > 0;
        }

        public static void Start(UIControlledApplication app)
        {
            controlled = app;
            job = new NsJob { Folder = folder };
            try
            {
                job = NsJob.Read(folder);
                job.Log("wake-up: Revit " + app.ControlledApplication.VersionNumber + " build " + app.ControlledApplication.VersionBuild + " started, process " + Process.GetCurrentProcess().Id + ", " + Helpers.RevoBuild.Info());
                foreach (NsModel model in job.Shift.Models) job.Log("to open: " + model.Name + " | " + (model.IsCloud ? model.Region + " " + model.Project + " " + model.Model : model.Path));
                job.Log(job.Shift.WorksetsText() + ", " + Ns.Plural(job.Shift.Routines.Count, "routine"));
            }
            catch (Exception error)
            {
                job.Log("the wake-up could not be read: " + error.Message);
                Status.Error = "The wake-up could not be read: " + error.Message;
                Say(NsStatus.Done, "");
                return;
            }
            Say(NsStatus.Starting, "Revit is loading");
            answering = true;
            // From the very start: other add-ins ask their questions while Revit loads.
            app.DialogBoxShowing += Answer;
            app.Idling += OnIdling;
            // A model can only be opened and made active outside an event handler: an external event is the way in.
            try { opener = ExternalEvent.Create(new Opener()); }
            catch (Exception error) { job.Log("no external event (" + error.Message + "), the models are opened from Idling instead"); }
            // Idling is only raised when a message arrives, and nobody may be moving a mouse over this Revit yet.
            nudge = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            nudge.Tick += (sender, args) => { if (!answering) nudge.Stop(); };
            nudge.Start();
        }

        private static void Answer(object sender, DialogBoxShowingEventArgs args)
        {
            if (!answering) return;
            try
            {
                string id = args.DialogId ?? "", text = args is TaskDialogShowingEventArgs task ? task.Message : args is MessageBoxShowingEventArgs box ? box.Message : "";
                // Links that cannot be found: carry on without them. Anything else is told OK, or failing that Cancel or Close.
                int[] answers = id == "TaskDialog_Unresolved_References" ? new[] { 1002, 1 } : new[] { 1, 2, 8 };
                int given = answers.FirstOrDefault(answer => args.OverrideResult(answer));
                job.Log("Revit asked " + (id.Length > 0 ? id : "something") + ", " + (given == 0 ? "and could NOT be answered" : "answered " + given) + (string.IsNullOrEmpty(text) ? "" : ": " + text.Replace("\r", " ").Replace("\n", " ")));
            }
            catch (Exception error) { job.Log("a question from Revit could not be answered: " + error.Message); }
        }

        /// <summary>While routines run: warnings are cleared, and a change that would put an error on the screen is undone instead.</summary>
        private static void Settle(object sender, FailuresProcessingEventArgs args)
        {
            try
            {
                FailuresAccessor failures = args.GetFailuresAccessor();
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
            if (begun || !(sender is UIApplication uiapp)) return;
            // A model on Autodesk Docs needs the sign-in, which Revit does in its own time after it has loaded.
            if (job.Shift.Models.Any(model => model.IsCloud) && !Autodesk.Revit.ApplicationServices.Application.IsLoggedIn && SinceStart.Elapsed < TimeSpan.FromMinutes(5))
            {
                if (Status.Stage != "Waiting for the Autodesk sign-in") Say(NsStatus.Starting, "Waiting for the Autodesk sign-in");
                return;
            }
            begun = true;
            if (opener != null && opener.Raise() == ExternalEventRequest.Accepted)
            {
                job.Log("Revit has loaded, opening the models");
                return;
            }
            job.Log("the external event was not taken, opening from Idling");
            Open(uiapp);
        }

        private sealed class Opener : IExternalEventHandler
        {
            public void Execute(UIApplication app) { Open(app); }
            public string GetName() { return "RevoBIM Night Shift wake-up"; }
        }

        private static void Open(UIApplication uiapp)
        {
            try { controlled.Idling -= OnIdling; }
            catch (Exception) { }
            NsShift shift = job.Shift;
            var opened = new List<Document>();
            var failed = new List<string>();
            try
            {
                for (int index = 0; index < shift.Models.Count; index++)
                {
                    NsModel model = shift.Models[index];
                    Status.At = index;
                    Status.Total = shift.Models.Count;
                    Say(NsStatus.Opening, "Opening " + model.Name + (shift.Models.Count > 1 ? " (" + (index + 1) + " of " + shift.Models.Count + ")" : ""), false);
                    Stopwatch clock = Stopwatch.StartNew();
                    try
                    {
                        Document doc = OpenOne(uiapp, model).Document;
                        opened.Add(doc);
                        NsModels.RememberWorksets(doc, model, shift, job.Log);
                        job.Log("opened in " + clock.Elapsed.TotalSeconds.ToString("0.0", Ns.Inv) + " s: " + doc.Title + ", workshared " + doc.IsWorkshared + ", read only " + doc.IsReadOnly + ", path " + doc.PathName);
                    }
                    catch (Exception error)
                    {
                        job.Log("could NOT open " + model.Name + ": " + error);
                        failed.Add(model.Name + ": " + error.Message);
                    }
                }
                if (shift.Routines.Count > 0 && opened.Count > 0) RunRoutines(uiapp, opened);
            }
            catch (Exception error)
            {
                job.Log("failed: " + error);
                failed.Add(error.Message);
            }

            string names = string.Join(", ", opened.Select(doc => doc.Title));
            if (opened.Count == 0) Status.Error = failed.Count > 0 ? string.Join(" / ", failed) : "Nothing was opened.";
            Status.Finish = new NsOutcome
            {
                Ok = failed.Count == 0 && opened.Count > 0,
                Message = opened.Count == 0 ? "Nothing is open" : "Open in Revit for you: " + names + (failed.Count > 0 ? ". Not opened: " + string.Join(" / ", failed) : ""),
            };
            Status.At = opened.Count;
            Status.Total = shift.Models.Count;
            Say(NsStatus.Done, "", false);
            job.Log("ready: " + Status.Finish.Message);
            Forward(uiapp);

            // Some questions come a moment after a model opens (links, updates of families): those are answered too, then nothing more.
            var quiet = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            quiet.Tick += (sender, args) =>
            {
                quiet.Stop();
                answering = false;
                try { controlled.DialogBoxShowing -= Answer; }
                catch (Exception) { }
                job.Log("no longer answering Revit's questions: the models are yours");
            };
            quiet.Start();
        }

        private static UIDocument OpenOne(UIApplication uiapp, NsModel model)
        {
            NsShift shift = job.Shift;
            var options = new OpenOptions();
            if (model.IsCloud)
            {
                if (!Autodesk.Revit.ApplicationServices.Application.IsLoggedIn) throw new InvalidOperationException("Revit is not signed in to Autodesk. Sign in and press the wake-up again.");
                ModelPath cloud = ModelPathUtils.ConvertCloudGUIDsToCloudPath(model.Region, new Guid(model.Project), new Guid(model.Model));
                options.SetOpenWorksetsConfiguration(NsModels.Worksets(uiapp.Application, cloud, shift, model, new KeepMine(), job.Log, stage => Say(NsStatus.Opening, stage, false)));
                return uiapp.OpenAndActivateDocument(cloud, options, false, new KeepMine());
            }

            string path = model.Path;
            bool server = path.StartsWith("RSN:", StringComparison.OrdinalIgnoreCase);
            if (!server && !File.Exists(path)) throw new FileNotFoundException("The model is not there: " + path);
            BasicFileInfo info = server ? null : BasicFileInfo.Extract(path);
            if (info != null) job.Log("saved in Revit " + info.Format + ", central " + info.IsCentral + ", local " + info.IsLocal + ", workshared " + info.IsWorkshared + ", " + (new FileInfo(path).Length >> 20) + " MB");
            if (info != null && info.Format.Length > 0 && info.Format != uiapp.Application.VersionNumber) job.Log("NOTE: saved in Revit " + info.Format + ", opened in " + uiapp.Application.VersionNumber + ". Nothing is saved, so it is only upgraded if you save it.");
            ModelPath source = ModelPathUtils.ConvertUserVisiblePathToModelPath(path);
            if (!server && !info.IsWorkshared) return uiapp.OpenAndActivateDocument(source, options, false);

            options.DetachFromCentralOption = DetachFromCentralOption.DoNotDetach;
            ModelPath local = source;
            if (server || !info.IsLocal)
            {
                // A central model: the user's own local file, as Revit names it, in Documents. One already there is opened, with their work in it.
                string name = path.Substring(path.LastIndexOfAny(new[] { '\\', '/' }) + 1);
                name = name.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
                string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), mine = Path.Combine(documents, name + "_" + Safe(uiapp.Application.Username) + ".rvt");
                if (File.Exists(mine) && !SameCentral(mine, path))
                {
                    job.Log(mine + " is the local file of another central, so a new one is made beside it");
                    mine = Path.Combine(documents, name + "_" + Safe(uiapp.Application.Username) + "_" + DateTime.Now.ToString("yyyyMMdd-HHmm", Ns.Inv) + ".rvt");
                }
                if (File.Exists(mine)) job.Log("your local file is already there, so it is opened: " + mine);
                else
                {
                    Say(NsStatus.Opening, "Making your local file", false);
                    WorksharingUtils.CreateNewLocal(source, ModelPathUtils.ConvertUserVisiblePathToModelPath(mine));
                    job.Log("new local file: " + mine);
                }
                local = ModelPathUtils.ConvertUserVisiblePathToModelPath(mine);
            }
            else job.Log("this is a local file, so it is opened as it is");
            options.SetOpenWorksetsConfiguration(NsModels.Worksets(uiapp.Application, source, shift, model, new KeepMine(), job.Log, stage => Say(NsStatus.Opening, stage, false)));
            UIDocument opened = uiapp.OpenAndActivateDocument(local, options, false);
            try
            {
                Say(NsStatus.Opening, "Bringing in the latest from central", false);
                opened.Document.ReloadLatest(new ReloadLatestOptions());
                job.Log("reloaded the latest from central");
            }
            catch (Exception error) { job.Log("could not reload the latest: " + error.Message); }
            return opened;
        }

        private static bool SameCentral(string local, string central)
        {
            try
            {
                string its = BasicFileInfo.Extract(local).CentralPath ?? "";
                if (string.Equals(its, central, StringComparison.OrdinalIgnoreCase)) return true;
                return !central.StartsWith("RSN:", StringComparison.OrdinalIgnoreCase) && its.Length > 0 && string.Equals(Path.GetFullPath(its), Path.GetFullPath(central), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        private static string Safe(string name) { return string.Concat((name ?? "user").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)); }

        /// <summary>A cloud model with changes of the user's own on this computer: they are kept, as nothing of theirs is thrown away unasked.</summary>
        private sealed class KeepMine : IOpenFromCloudCallback
        {
            public OpenConflictResult OnOpenConflict(OpenConflictScenario scenario)
            {
                job.Log("Revit found a conflict on opening (" + scenario + "): your local changes are kept");
                return OpenConflictResult.KeepLocalChanges;
            }
        }

        private static void RunRoutines(UIApplication uiapp, List<Document> docs)
        {
            NsShift shift = job.Shift;
            controlled.ControlledApplication.FailuresProcessing += Settle;
            try
            {
                for (int index = 0; index < shift.Routines.Count; index++)
                {
                    NsRoutine routine = shift.Routines[index];
                    Status.Step = index;
                    var merged = new NsOutcome { Ok = true };
                    var messages = new List<string>();
                    foreach (Document doc in docs)
                    {
                        Say(NsStatus.Working, routine.KindName + (docs.Count > 1 ? ", " + doc.Title : ""));
                        NsOutcome outcome;
                        try { outcome = NsRoutines.Run(uiapp, doc, routine, Progress, () => false); }
                        catch (Exception error)
                        {
                            job.Log(routine.KindName + " threw: " + error);
                            outcome = new NsOutcome { Message = error.Message };
                        }
                        job.Log(routine + " in " + doc.Title + ": " + (outcome.Ok ? "done" : "FAILED") + ". " + outcome.Message);
                        merged.Ok &= outcome.Ok;
                        messages.Add((docs.Count > 1 ? doc.Title + ": " : "") + outcome.Message);
                        merged.Files.AddRange(outcome.Files);
                        merged.Notes.AddRange(outcome.Notes);
                        merged.Facts.AddRange(outcome.Facts);
                    }
                    merged.Message = string.Join(" / ", messages);
                    Status.Outcomes[index] = merged;
                }
            }
            finally { controlled.ControlledApplication.FailuresProcessing -= Settle; }
        }

        private static void Progress(int at, int total, string label, string format)
        {
            Status.At = at;
            Status.Total = total;
            Status.Stage = job.Shift.Routines[Status.Step].KindName + ", " + format + " " + at + " of " + total;
            Status.Detail = label;
            Status.Write(job);
        }

        private static void Forward(UIApplication uiapp)
        {
            try
            {
                IntPtr window = uiapp.MainWindowHandle;
                ShowWindow(window, 9); // restore, if minimised
                SetForegroundWindow(window);
            }
            catch (Exception) { }
        }

        private static void Say(string state, string stage, bool clear = true)
        {
            Status.State = state;
            Status.Stage = stage;
            Status.Detail = "";
            if (clear) Status.At = Status.Total = 0;
            Status.Write(job);
            job.Log(state + (stage.Length > 0 ? ": " + stage : ""));
        }
    }
}
