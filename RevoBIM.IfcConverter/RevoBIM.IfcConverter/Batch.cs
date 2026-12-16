using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.IfcConverter
{
    /// <summary>A Revit on this computer, and whether its RevoBIM add-in can do a job.</summary>
    internal sealed class RevitInstall
    {
        internal string Year = "";
        internal string Exe = "";
        /// <summary>Why it cannot be used, or "".</summary>
        internal string Problem = "";

        public override string ToString() { return "Revit " + Year + (Problem.Length > 0 ? "  (" + Problem + ")" : ""); }

        internal static List<RevitInstall> Find()
        {
            var found = new List<RevitInstall>();
            for (int year = 2023; year <= 2027; year++)
            {
                string exe = Exe_(year.ToString(CultureInfo.InvariantCulture));
                if (exe.Length == 0) continue;
                found.Add(new RevitInstall { Year = year.ToString(CultureInfo.InvariantCulture), Exe = exe, Problem = AddinProblem(year.ToString(CultureInfo.InvariantCulture)) });
            }
            return found;
        }

        private static string Exe_(string year)
        {
            var folders = new List<string>();
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Autodesk\Revit\" + year))
                {
                    if (key != null)
                        foreach (string name in key.GetSubKeyNames())
                            using (RegistryKey product = key.OpenSubKey(name))
                                if (product != null && product.GetValue("InstallationLocation") is string folder) folders.Add(folder);
                }
            }
            catch (Exception) { }
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", "Revit " + year));
            return folders.Select(folder => Path.Combine(folder, "Revit.exe")).FirstOrDefault(File.Exists) ?? "";
        }

        private static string AddinProblem(string year)
        {
            string data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dll = Path.Combine(data, "RevoBIM", year, "RevoBIM.Revit.dll");
            if (!File.Exists(dll) || !File.Exists(Path.Combine(data, "Autodesk", "Revit", "Addins", year, "RevoBIM.addin"))) return "RevoBIM add-in not installed";
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(dll);
                var version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
                return version < I2rJob.FirstAddin ? "RevoBIM add-in " + version + " is too old" : "";
            }
            catch (Exception) { return "RevoBIM add-in could not be read"; }
        }
    }

    internal enum RowState { Waiting, Running, Done, Failed, Stopped }

    internal sealed class BatchRow
    {
        /// <summary>With no target, the source is an RVT that Revit only reads, for the 3D review.</summary>
        internal string Source = "", Target = "", Text = "", Report = "";
        /// <summary>Where Revit puts what the 3D review shows of the model.</summary>
        internal string Scene = "";
        /// <summary>Make PDFs of its sheets too, for the Revit Viewer.</summary>
        internal bool Sheets;
        internal bool OnlyRead { get { return Target.Length == 0; } }
        internal RowState State = RowState.Waiting;
        internal TimeSpan Took;
        internal double Megabytes;
        /// <summary>Elements in the file, 0 until they have been counted or when they cannot be.</summary>
        internal int Elements;
        /// <summary>Elements converted so far.</summary>
        internal int Made;
        /// <summary>0 to 1.</summary>
        internal double Progress;
        /// <summary>Seconds still to go, or less than 0 when that is not known.</summary>
        internal double Left = -1;

        internal void Reset()
        {
            State = RowState.Waiting;
            Text = Report = "";
            Took = TimeSpan.Zero;
            Made = 0;
            Progress = 0;
            Left = -1;
        }
    }

    /// <summary>
    /// Converts the waiting rows one after another. One Revit does as many as it can; when a file fails, or takes Revit down with it,
    /// the rest go to a fresh one. Runs on its own thread and only ever stops the Revit it started.
    /// </summary>
    internal sealed class Batch
    {
        /// <summary>A Revit that has not got going by now is waiting on a question nobody has answered.</summary>
        internal TimeSpan StartLimit = TimeSpan.FromMinutes(10);
        internal int PollMilliseconds = 500;

        /// <summary>Replaced whole when it changes, never altered, as two threads read it.</summary>
        internal List<BatchRow> Rows { get { return rows; } }
        /// <summary>What is going on, for the line under the list.</summary>
        internal string Headline = "";
        internal bool Running { get; private set; }
        /// <summary>The whole batch, 0 to 1, and the seconds it has left.</summary>
        internal double Progress { get; private set; }
        internal double Left { get; private set; } = -1;
        /// <summary>Raised on the batch's thread whenever anything has changed.</summary>
        internal Action Changed = () => { };

        private readonly string exe, arguments;
        private readonly bool show, full;
        internal I2rOptions Options = new I2rOptions();
        private readonly Stopwatch whole = new Stopwatch();
        private readonly object gate = new object();
        private volatile List<BatchRow> rows;
        // The job that the running Revit has, and the rows its items are. Changed only while holding gate.
        private I2rJob live;
        private volatile List<BatchRow> given = new List<BatchRow>();
        private bool over;
        private Process process;
        private volatile bool stopping;
        private Thread thread;

        internal Batch(List<BatchRow> rows, string exe, string arguments, bool show, bool full)
        {
            this.rows = rows;
            this.exe = exe;
            this.arguments = arguments;
            this.show = show;
            this.full = full;
        }

        internal static string LogPath()
        {
            return Settings.Keep ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", Settings.App + "_debug.txt")
                : Path.Combine(Path.GetTempPath(), "revobim_" + Settings.App + "_selftest.txt");
        }

        // Held while any batch runs, so the viewer does not start a second Revit beside a conversion.
        private static string Flag { get { return @"Local\RevoBIM.RevitBatch" + (Settings.Keep ? "" : ".selftest"); } }

        /// <summary>Whether this or the other app has a Revit at work.</summary>
        internal static bool AnyRunning()
        {
            if (!EventWaitHandle.TryOpenExisting(Flag, out EventWaitHandle flag)) return false;
            flag.Dispose();
            return true;
        }

        /// <summary>For the snapshot: as if it were under way.</summary>
        internal void Pretend(string headline, double progress, double left)
        {
            Headline = headline;
            Progress = progress;
            Left = left;
            Running = true;
        }

        internal void Start()
        {
            Running = true;
            thread = new Thread(Run) { IsBackground = true, Name = "IFC batch" };
            thread.Start();
        }

        /// <summary>For an app that is closing: what the stopped Revit left is cleared away first.</summary>
        internal void StopAndWait()
        {
            Stop();
            thread?.Join(15000);
        }

        internal void Stop()
        {
            stopping = true;
            Kill();
        }

        /// <summary>
        /// The rows still to be converted, in their order, while the batch runs: new ones are taken in, those left out are dropped.
        /// Returns a row that Revit had just begun, which cannot be dropped any more, or null. False from taken: the batch had ended.
        /// </summary>
        internal BatchRow Rearrange(List<BatchRow> waiting, out bool taken)
        {
            lock (gate)
            {
                taken = !over && !stopping;
                if (!taken) return null;
                BatchRow begun = null;
                if (live != null)
                {
                    using (live.Lock())
                    {
                        I2rStatus status = I2rStatus.Read(live);
                        if (status != null && status.State == I2rStatus.Converting && status.Item < given.Count) begun = given[status.Item];
                        var all = given.ToList();
                        foreach (BatchRow row in waiting.Where(row => !all.Contains(row)))
                        {
                            all.Add(row);
                            live.Items.Add(new I2rItem { Source = row.Source, Target = row.Target, Scene = row.Scene, Sheets = row.Sheets });
                        }
                        live.Queue = waiting.Where(row => row != begun).Select(row => all.IndexOf(row)).ToList();
                        live.Write();
                        given = all;
                    }
                }
                List<BatchRow> kept = rows.Where(row => row == begun || row.State != RowState.Waiting).ToList();
                rows = kept.Concat(waiting.Where(row => !kept.Contains(row))).ToList();
                Log("queue now: " + string.Join(", ", waiting.Where(row => row != begun).Select(row => Path.GetFileName(row.Source))));
                return begun;
            }
        }

        private bool AnyWaiting()
        {
            lock (gate)
            {
                bool any = !stopping && rows.Any(row => row.State == RowState.Waiting);
                over = !any;
                return any;
            }
        }

        internal void Run() { using (new EventWaitHandle(false, EventResetMode.ManualReset, Flag)) Work(); }

        private void Work()
        {
            Running = true;
            whole.Start();
            if (full) Power.Awake(true);
            Log("RevoBIM " + Settings.Title + " " + typeof(Batch).Assembly.GetName().Version.ToString(3) + ", " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
                ", " + exe + ", " + Rows.Count + (Rows.All(row => row.OnlyRead) ? " model(s) to read for the 3D review" : " file(s)"), !Rows.All(row => row.OnlyRead));
            try
            {
                while (AnyWaiting())
                {
                    string problem = OneRevit();
                    // It got nowhere at all, so another would do the same.
                    if (!stopping && given.All(row => row.State == RowState.Waiting || row.State == RowState.Running))
                        Fail(given.Where(row => Rows.Contains(row)), problem.Length > 0 ? problem : "Revit finished without doing anything.");
                }
            }
            catch (Exception error)
            {
                Log("failed: " + error);
                Fail(Rows.Where(row => row.State == RowState.Waiting || row.State == RowState.Running), error.Message);
            }
            lock (gate) over = true;
            if (stopping)
                foreach (BatchRow row in Rows.Where(row => row.State == RowState.Waiting || row.State == RowState.Running))
                {
                    row.State = RowState.Stopped;
                    row.Text = "Stopped";
                }
            int done = Rows.Count(row => row.State == RowState.Done);
            Headline = stopping ? "Stopped. " + done + " of " + Rows.Count + " converted." : done + " of " + Rows.Count + " converted.";
            Log(Headline);
            if (full) Power.Awake(false);
            if (!stopping) Progress = 1;
            Left = -1;
            Running = false;
            Changed();
        }

        private void Fail(IEnumerable<BatchRow> rows, string why)
        {
            foreach (BatchRow row in rows.ToList())
            {
                row.Left = -1;
                row.State = RowState.Failed;
                row.Text = why;
                Log("FAILED " + row.Source + ": " + why);
            }
            Changed();
        }

        /// <summary>How far the batch has got: the time spent against the time still to come.</summary>
        private void Reckon(double starting)
        {
            double left = starting;
            foreach (BatchRow row in Rows)
            {
                if (row.State == RowState.Waiting) left += new Estimate(row.Megabytes).Whole(row.Elements);
                else if (row.State == RowState.Running && row.Left > 0) left += row.Left;
            }
            Left = left;
            double spent = whole.Elapsed.TotalSeconds;
            Progress = Math.Max(Progress, Math.Min(0.99, spent / (spent + Math.Max(0.5, left))));
        }

        private static string Doing(I2rStatus status)
        {
            switch (status.Phase)
            {
                case I2rStatus.Geometry: return "Working out the shapes";
                case I2rStatus.Reading: return "Reading the elements" + (status.Total > 0 ? ", " + status.Seen.ToString("N0") + " of " + status.Total.ToString("N0") : "");
                case I2rStatus.Creating: return "Converting the elements";
                case I2rStatus.Finishing: return "All converted. Revit is finishing the import";
                case I2rStatus.Sorting: return "Putting the categories right";
                case I2rStatus.Saving: return "Saving the Revit model";
                case I2rStatus.Reviewing: return status.Stage == "Reading the elements" && status.Total > 0 ? "Reading the shapes, " + status.Seen.ToString("N0") + " of " + status.Total.ToString("N0") : "Saved. Preparing the 3D review";
                case I2rStatus.Sheets: return "Reading the sheets, " + Math.Min(status.Seen + 1, status.Total).ToString("N0") + " of " + status.Total.ToString("N0");
                default: return status.Stage;
            }
        }

        /// <summary>One Revit, given every waiting row. Returns what went wrong with Revit itself, or "".</summary>
        private string OneRevit()
        {
            ClearOld();
            I2rJob.ClearLeft();
            I2rJob job;
            lock (gate)
            {
                given = rows.Where(row => row.State == RowState.Waiting).ToList();
                job = new I2rJob
                {
                    Folder = Path.Combine(I2rJob.Root(), DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6)),
                    Show = show, Options = Options,
                    Items = given.Select(row => new I2rItem { Source = row.Source, Target = row.Target, Scene = row.Scene, Sheets = row.Sheets }).ToList(),
                    Queue = Enumerable.Range(0, given.Count).ToList(),
                };
                job.Write();
                live = job;
            }
            Process revit;
            var start = new ProcessStartInfo(exe, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
            start.EnvironmentVariables[I2rJob.EnvironmentName] = job.Folder;
            lock (gate)
            {
                if (stopping)
                {
                    live = null;
                    return "";
                }
                revit = process = Process.Start(start);
            }
            string power = full ? ", " + Power.Full(revit) : "";
            Log("started Revit, process " + revit.Id + power + ", for " + given.Count + " file(s), job " + job.Folder);
            var clock = Stopwatch.StartNew();
            var onItem = new Stopwatch();
            int current = -1;
            string problem = "";
            Estimate estimate = null;
            double last = 0, ready = Estimate.StartSeconds;
            try
            {
                while (true)
                {
                    // Asked before the file is read: a run that finishes in between is seen as finished next time, never as a crash.
                    bool gone = revit.HasExited;
                    I2rStatus status;
                    lock (gate) status = I2rStatus.Read(job) ?? new I2rStatus();
                    foreach (var pair in status.Outcomes)
                    {
                        BatchRow row = given[pair.Key];
                        if (row.State == RowState.Done || row.State == RowState.Failed) continue;
                        row.State = pair.Value.Ok ? RowState.Done : RowState.Failed;
                        row.Text = pair.Value.Message;
                        row.Report = pair.Value.Report;
                        row.Left = -1;
                        if (pair.Key == current) row.Took = onItem.Elapsed;
                        if (pair.Value.Ok)
                        {
                            row.Progress = 1;
                            row.Made = Math.Max(row.Made, row.Elements);
                            if (pair.Key == current && estimate != null && !row.OnlyRead)
                            {
                                estimate.Learn(row.Elements);
                                Log("times: " + estimate.Times());
                            }
                        }
                        Log((pair.Value.Ok ? (row.OnlyRead ? "read " : "converted ") : "FAILED ") + row.Source + ": " + row.Text);
                    }
                    if (status.State == I2rStatus.Converting && status.Item < given.Count)
                    {
                        if (current != status.Item)
                        {
                            // The first file: how long this Revit took to be ready.
                            if (current < 0 && clock.Elapsed.TotalSeconds > 5) Estimate.StartSeconds = clock.Elapsed.TotalSeconds;
                            current = status.Item;
                            onItem.Restart();
                            estimate = new Estimate(given[current].Megabytes);
                            last = 0;
                        }
                        BatchRow row = given[current];
                        if (row.State == RowState.Waiting || row.State == RowState.Running)
                        {
                            row.State = RowState.Running;
                            row.Took = onItem.Elapsed;
                            row.Text = Doing(status);
                            if (status.Total > 0) row.Elements = status.Total;
                            row.Made = status.Made;
                            double time = onItem.Elapsed.TotalSeconds;
                            if (row.OnlyRead)
                            {
                                // Opening says nothing of how far it is, so the bar creeps up to its half; the elements are counted.
                                double opening = (row.Sheets ? 0.3 : 0.5) * time / (time + 40), part = status.Total > 0 ? (double)status.Seen / status.Total : 0;
                                row.Progress = Math.Max(row.Progress, status.Phase == I2rStatus.Sheets ? 0.5 + 0.49 * part : status.Phase == I2rStatus.Reviewing && status.Total > 0 ? (row.Sheets ? 0.3 + 0.2 * part : 0.5 + 0.49 * part) : opening);
                            }
                            else
                            {
                                row.Left = estimate.Left(status.Phase, status.Seen, status.Made, row.Elements, time - last);
                                last = time;
                                // Never backwards: a guess put right shows in the time left, not in the bar.
                                row.Progress = Math.Max(row.Progress, Math.Min(0.99, time / (time + Math.Max(0.5, row.Left))));
                            }
                        }
                        Headline = (row.OnlyRead ? "Reading " : "Converting ") + Path.GetFileName(row.Source);
                    }
                    else if (status.State == I2rStatus.Starting)
                    {
                        Headline = "Starting Revit, " + clock.Elapsed.ToString(@"m\:ss", CultureInfo.InvariantCulture) +
                                   (clock.Elapsed.TotalMinutes > 3 ? ". Look at its window: it may be asking something, such as a sign-in" : "");
                    }
                    Reckon(status.State == I2rStatus.Starting ? Math.Max(3, ready - clock.Elapsed.TotalSeconds) : 0);
                    Changed();

                    if (status.State == I2rStatus.Done)
                    {
                        problem = status.Error;
                        if (!gone && !revit.WaitForExit(30000)) Kill();
                        break;
                    }
                    if (gone)
                    {
                        problem = "Revit closed before it finished.";
                        if (current >= 0 && given[current].State == RowState.Running && !stopping)
                            Fail(new[] { given[current] }, "Revit closed while converting this file. It was: " + status.Stage + (status.Detail.Length > 0 ? " - " + status.Detail : ""));
                        break;
                    }
                    if (status.State == I2rStatus.Starting && clock.Elapsed > StartLimit)
                    {
                        Kill();
                        problem = "Revit did not get going within " + StartLimit.TotalMinutes.ToString("0", CultureInfo.InvariantCulture) +
                                  " minutes. It may have been waiting on a question, such as a sign-in or another add-in's message.";
                        break;
                    }
                    Thread.Sleep(PollMilliseconds);
                }
            }
            finally
            {
                lock (gate) live = null;
                if (problem.Length > 0) Log(problem);
                try { Log("---- Revit's side\r\n" + File.ReadAllText(job.LogPath) + "----"); }
                catch (Exception) { Log("Revit's side wrote no log: the add-in did not load, or did not see the job"); }
                try { Directory.Delete(job.Folder, true); }
                catch (Exception) { }
                Clear(revit);
                lock (gate) process = null;
                revit.Dispose();
            }
            return problem;
        }

        /// <summary>A Revit that was stopped or went down could not clear its copies away, nor a half written scene.</summary>
        private void Clear(Process revit)
        {
            try
            {
                if (!revit.WaitForExit(5000)) return; // what it has is cleared before the next one starts
                if (!I2rJob.ClearWork(revit.Id)) Log("some temporary copies are still in use; they go next time");
                foreach (BatchRow row in given.Where(row => row.Scene.Length > 0)) File.Delete(row.Scene + ".new");
            }
            catch (Exception error) { Log("the temporary copies could not be cleared: " + error.Message); }
        }

        private void Kill()
        {
            lock (gate)
            {
                try { if (process != null && !process.HasExited) process.Kill(); }
                catch (Exception error) { Log("Revit would not stop: " + error.Message); }
            }
        }

        private static void ClearOld()
        {
            try
            {
                foreach (string folder in Directory.GetDirectories(I2rJob.Root()))
                    if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-2)) Directory.Delete(folder, true);
            }
            catch (Exception) { }
        }

        private static void Log(string text, bool fresh = false)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath()));
                string line = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text + "\r\n";
                if (fresh) File.WriteAllText(LogPath(), line, new UTF8Encoding(true));
                else File.AppendAllText(LogPath(), line, new UTF8Encoding(false));
            }
            catch (Exception) { }
        }
    }
}
