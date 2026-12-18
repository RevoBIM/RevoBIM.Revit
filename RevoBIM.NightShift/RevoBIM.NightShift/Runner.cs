using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.IfcToRevit;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    /// <summary>
    /// Runs a shift: a Revit of its own for each model, so one that goes down takes nothing else with it. Watches how it gets on, stops it
    /// when it is stuck, tries again when that could help, and writes the report. Works on its own thread and only ever stops a Revit it started.
    /// </summary>
    internal sealed class Runner
    {
        internal TimeSpan StartLimit = TimeSpan.FromMinutes(15), StopLimit = TimeSpan.FromMinutes(10), FinishLimit = TimeSpan.FromMinutes(45), BeforeRetry = TimeSpan.FromSeconds(60);
        /// <summary>For the selftest; a shift says it in minutes.</summary>
        internal TimeSpan? WorkLimit;
        internal int PollMilliseconds = 1000;

        internal readonly NsShift Shift;
        internal readonly RunRecord Record;
        internal volatile string Headline = "", Detail = "";
        /// <summary>Of the routine under way, 0 to 1, or less than 0 when there is nothing to count.</summary>
        internal double Progress = -1;
        internal volatile bool Over;
        /// <summary>Raised on the runner's thread.</summary>
        internal Action Changed = () => { };

        private readonly string exe, arguments;
        private volatile bool stopping, atOnce;

        internal Runner(NsShift shift, string exe, string arguments)
        {
            Shift = shift;
            this.exe = exe;
            this.arguments = arguments;
            Record = RunRecord.Begin(shift);
            Record.Models = shift.Models.Select(model => new ModelRun { Model = model }).ToList();
        }

        internal bool Stopping { get { return stopping; } }

        /// <summary>The first time Revit is asked to stop at the next sheet and close the model; the second time it is ended.</summary>
        internal void Stop()
        {
            if (stopping) atOnce = true;
            stopping = true;
        }

        internal void Start() { new Thread(Run) { IsBackground = true, Name = "Night shift" }.Start(); }

        // The same name as the IFC Converter and the Revit Viewer hold, so they do not start a Revit beside this one.
        private static string Flag { get { return @"Local\RevoBIM.RevitBatch" + (Settings.Keep ? "" : ".selftest"); } }

        internal void Run()
        {
            Power.Awake(true);
            try
            {
                WaitForOthers();
                using (new EventWaitHandle(false, EventResetMode.ManualReset, Flag))
                    for (int index = 0; index < Record.Models.Count; index++)
                    {
                        ModelRun one = Record.Models[index];
                        if (stopping)
                        {
                            one.Went = Went.Stopped;
                            one.Text = "Not begun";
                        }
                        else if (Shift.OnlyChanged && Unchanged(one.Model))
                        {
                            one.Went = Went.Skipped;
                            one.Text = "Not changed since the last run that went well";
                        }
                        else Model(index, one);
                        Changed();
                    }
                if (Shift.OnlyChanged && Shift.Models.Any(model => model.IsCloud)) Record.Notes.Add("Whether a model on Autodesk Docs has changed cannot be told from here, so those always run.");
            }
            catch (Exception error)
            {
                Record.Notes.Add("The run broke off: " + error.Message);
                foreach (ModelRun one in Record.Models.Where(one => one.Went == Went.Waiting || one.Went == Went.Running)) { one.Went = Went.Failed; one.Text = error.Message; }
            }
            finally
            {
                try { Record.End(); }
                catch (Exception error) { Record.Notes.Add("The report could not be written: " + error.Message); }
                Power.Awake(false);
                Headline = RunRecord.Word(Record.Went) + ". " + Record.Summary;
                Detail = "";
                Progress = -1;
                Over = true;
                Changed();
            }
        }

        private void WaitForOthers()
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (!stopping && clock.Elapsed < TimeSpan.FromHours(3) && EventWaitHandle.TryOpenExisting(Flag, out EventWaitHandle flag))
            {
                flag.Dispose();
                Headline = "Waiting for the IFC Converter or Revit Viewer to finish with Revit";
                Changed();
                Thread.Sleep(PollMilliseconds);
            }
        }

        private bool tooLong;   // ran into the time limit: another try would only take as long again

        private void Model(int index, ModelRun one)
        {
            one.Went = Went.Running;
            one.Before = Health.Last(one.Model);
            Stopwatch clock = Stopwatch.StartNew();
            string problem = "", before = Stamp(one.Model);
            for (one.Attempts = 1; ; one.Attempts++)
            {
                problem = Attempt(index, one, clock);
                if (problem.Length == 0 || stopping || tooLong || one.Attempts > Shift.Retries) break;
                one.Text = "Trying again: " + problem;
                Headline = one.Model.Name + ": trying again in a moment";
                Changed();
                for (Stopwatch wait = Stopwatch.StartNew(); wait.Elapsed < BeforeRetry && !stopping;) Thread.Sleep(Math.Min(250, PollMilliseconds));
                if (stopping) break;
            }
            one.Took = clock.Elapsed;
            bool right = one.Outcomes.Count == Shift.Routines.Count && one.Outcomes.All(pair => pair.Value.Ok) && one.Finish != null && one.Finish.Ok;
            one.Went = stopping ? Went.Stopped : problem.Length > 0 ? (one.Outcomes.Any(pair => pair.Value.Ok) ? Went.Partly : Went.Failed) : right ? Went.Good : one.Outcomes.Any(pair => pair.Value.Ok) ? Went.Partly : Went.Failed;
            one.Text = problem.Length > 0 ? problem : right ? "" : "See below";
            foreach (var pair in one.Outcomes.Where(pair => pair.Value.Facts.Count > 0))
            {
                string unkept = Health.Add(one.Model, Record.Started, pair.Value.Facts);
                if (unkept.Length > 0) pair.Value.Notes.Add(unkept);
            }
            if (one.Went == Went.Good) Remember(one.Model, before);
        }

        /// <summary>One Revit for one model. Returns why it has to be done again, or "" when Revit got to the end of it.</summary>
        private string Attempt(int index, ModelRun one, Stopwatch whole)
        {
            tooLong = false;
            ClearOld();
            one.Outcomes.Clear();
            one.Finish = null;
            var job = new NsJob { Folder = Path.Combine(Ns.Jobs, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6)), Shift = Shift, Index = index };
            job.Write();
            job.Log("RevoBIM Night Shift " + typeof(Runner).Assembly.GetName().Version.ToString(3) + ", shift \"" + Shift.Name + "\", model " + (index + 1) + " of " + Shift.Models.Count + ", attempt " + one.Attempts + ", " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            job.Log(exe + " " + arguments + ", " + one.Model.Where + ", " + Shift.WorksetsText() + ", finish " + Shift.Finish + ", limit " + Shift.LimitMinutes + " min");
            foreach (NsRoutine routine in Shift.Routines) job.Log("to do: " + routine + " | " + routine.Detail());

            string problem = "";
            NsStatus status = null;
            bool alwaysLoad = Computer.AlwaysLoad;
            if (alwaysLoad) { var marked = Computer.TrustAddins(Shift.Year); job.Log(marked.Count == 0 ? "new add-ins: none, Revit knows every one" : "new add-ins, loaded without asking (Always Load): " + string.Join(", ", marked)); }
            var start = new ProcessStartInfo(exe, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
            start.EnvironmentVariables[Ns.EnvironmentName] = job.Folder;
            start.EnvironmentVariables[Ns.AlwaysLoadName] = alwaysLoad ? "1" : "0";
            using (Process revit = Process.Start(start))
            {
                job.Log("started Revit, process " + revit.Id);
                Stopwatch clock = Stopwatch.StartNew(), working = new Stopwatch(), finishing = new Stopwatch(), asked = new Stopwatch();
                TimeSpan limit = WorkLimit ?? TimeSpan.FromMinutes(Shift.LimitMinutes);
                bool late = false;
                while (true)
                {
                    // Asked before the file is read: a run that finishes in between is seen as finished next time, never as a crash.
                    bool gone = revit.HasExited;
                    status = NsStatus.Read(job) ?? status ?? new NsStatus();
                    foreach (string line in Computer.AnswerQuestions(revit.Id, status.State == NsStatus.Starting || status.State == NsStatus.Opening, alwaysLoad)) job.Log(line);
                    Show(one, status, clock.Elapsed, whole.Elapsed);
                    if (status.State == NsStatus.Done)
                    {
                        problem = status.Error;
                        if (!gone && !revit.WaitForExit(30000)) End(revit, job);
                        break;
                    }
                    if (gone)
                    {
                        problem = status.State == NsStatus.Starting ? "Revit closed before it got going." : "Revit closed unexpectedly. It was: " + status.Stage + (status.Detail.Length > 0 ? ", " + status.Detail : "");
                        break;
                    }
                    if (status.State == NsStatus.Starting)
                    {
                        if (clock.Elapsed > StartLimit || stopping)
                        {
                            problem = stopping ? "Stopped." : "Revit did not get going within " + StartLimit.TotalMinutes.ToString("0", CultureInfo.InvariantCulture) + " minutes. On its screen: " + Screen(revit);
                            End(revit, job);
                            break;
                        }
                    }
                    else if (!working.IsRunning) working.Start();
                    if (status.State == NsStatus.Finishing && !finishing.IsRunning) finishing.Start();

                    if (!asked.IsRunning && (stopping || working.Elapsed > limit && !finishing.IsRunning))
                    {
                        late = !stopping;
                        job.Log(late ? "the time limit has passed, asking Revit to stop" : "asked to stop");
                        File.WriteAllText(job.StopPath, "");
                        asked.Start();
                    }
                    // A sync under way is given its time even then: cutting it off could leave the central locked.
                    bool dead = finishing.IsRunning ? finishing.Elapsed > FinishLimit : asked.Elapsed > StopLimit;
                    if (dead || atOnce)
                    {
                        problem = atOnce ? "Ended while it was: " + status.Stage : "Stuck, so it was ended. It was: " + status.Stage + ". On its screen: " + Screen(revit);
                        End(revit, job);
                        break;
                    }
                    Thread.Sleep(PollMilliseconds);
                }
                tooLong = late;
                if (late && problem.Length == 0) problem = "Not finished within " + Span(limit) + ", so it was stopped and the model was closed without saving.";
                job.Log(problem.Length > 0 ? "ended: " + problem : "ended");
                try { revit.WaitForExit(5000); }
                catch (Exception) { }
                for (int routine = 0; routine < Shift.Routines.Count; routine++)
                    if (status.Outcomes.TryGetValue(routine, out NsOutcome outcome)) one.Outcomes.Add(new KeyValuePair<string, NsOutcome>(Shift.Routines[routine].ToString(), outcome));
                one.Finish = status.Finish;
            }
            Keep(job, one, index);
            return problem;
        }

        private static string Span(TimeSpan time) { return time.TotalMinutes >= 1 ? RunRecord.Spell(time) : "its time"; }

        private void Show(ModelRun one, NsStatus status, TimeSpan clock, TimeSpan took)
        {
            one.Took = took;
            one.Text = status.State == NsStatus.Starting ? "Starting Revit" : status.Stage;
            Headline = one.Model.Name + ": " + (status.State == NsStatus.Starting ? "starting Revit " + Shift.Year + ", " + clock.ToString(@"m\:ss", CultureInfo.InvariantCulture) : status.Stage) + (stopping ? "  (stopping)" : "");
            Detail = status.State == NsStatus.Starting ? (status.Stage.Length > 0 ? status.Stage : "") + (clock.TotalMinutes > 4 ? ". Look at its window: it may be asking something" : "") : status.Detail;
            Progress = status.Total > 0 ? Math.Min(1, (double)status.At / status.Total) : -1;
            Changed();
        }

        private static string Screen(Process revit)
        {
            List<string> titles = Computer.Windows(revit.Id);
            return titles.Count == 0 ? "nothing" : string.Join(" | ", titles.Take(6));
        }

        private static void End(Process revit, NsJob job)
        {
            try
            {
                if (revit.HasExited) return;
                job.Log("ending process " + revit.Id + ", on its screen: " + Screen(revit));
                revit.Kill();
            }
            catch (Exception error) { job.Log("Revit would not end: " + error.Message); }
        }

        /// <summary>The log goes to the run's folder; the rest, with the local copy of the model, is deleted.</summary>
        private void Keep(NsJob job, ModelRun one, int index)
        {
            try
            {
                Directory.CreateDirectory(Record.Folder);
                one.LogFile = Path.Combine(Record.Folder, "model " + (index + 1) + ".txt");
                File.AppendAllText(one.LogFile, (File.Exists(job.LogPath) ? File.ReadAllText(job.LogPath) : "no log was written") + "\r\n");
            }
            catch (Exception) { }
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try { Directory.Delete(job.Folder, true); return; }
                catch (Exception) { Thread.Sleep(300); } // Windows can hold the files of a process that has just ended
            }
        }

        private static void ClearOld()
        {
            try
            {
                foreach (string folder in Directory.GetDirectories(Ns.Jobs))
                    if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-2)) Directory.Delete(folder, true);
            }
            catch (Exception) { }
        }

        // ============================================================
        // only when the model has changed
        // ============================================================

        private static string SeenPath { get { return Path.Combine(Ns.Home, "last_good.txt"); } }

        // The model's file and what is asked of it: a changed routine or template runs again too.
        private string Stamp(NsModel model)
        {
            string Time(string file) { return File.Exists(file) ? File.GetLastWriteTimeUtc(file).Ticks.ToString(CultureInfo.InvariantCulture) : "-"; }
            try { return model.IsCloud || !File.Exists(model.Path) ? "" : Time(model.Path) + string.Concat(Shift.Routines.Select(routine => "|" + routine + "|" + routine.Detail() + "|" + routine.FileName + "|" + Time(routine.TemplateFile))); }
            catch (Exception) { return ""; }
        }

        private string Key(NsModel model) { return Shift.Id + "/" + model.Key.ToLowerInvariant().Replace('=', '_'); }

        private bool Unchanged(NsModel model)
        {
            string now = Stamp(model);
            Dictionary<string, string> seen = I2rJob.ReadStore(SeenPath);
            return now.Length > 0 && seen != null && seen.TryGetValue(Key(model), out string then) && then == now;
        }

        // Its own sync changes the file too, so then it is the time after the run. Otherwise the time before: a change made by
        // someone else while it ran is still to be done.
        private void Remember(NsModel model, string before)
        {
            string now = Shift.Finish == NsShift.Sync ? Stamp(model) : before;
            if (now.Length == 0) return;
            Dictionary<string, string> seen = I2rJob.ReadStore(SeenPath) ?? new Dictionary<string, string>();
            seen[Key(model)] = now;
            Ns.Save(SeenPath, seen);
        }
    }
}
