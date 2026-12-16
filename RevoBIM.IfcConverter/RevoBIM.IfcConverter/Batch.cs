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
        internal string Source = "", Target = "", Text = "", Report = "";
        internal RowState State = RowState.Waiting;
        internal TimeSpan Took;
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

        internal readonly List<BatchRow> Rows;
        /// <summary>What is going on, for the line under the list.</summary>
        internal string Headline = "";
        internal bool Running { get; private set; }
        /// <summary>Raised on the batch's thread whenever anything has changed.</summary>
        internal Action Changed = () => { };

        private readonly string exe, arguments;
        private readonly bool show;
        private readonly object gate = new object();
        private Process process;
        private volatile bool stopping;

        internal Batch(List<BatchRow> rows, string exe, string arguments, bool show)
        {
            Rows = rows;
            this.exe = exe;
            this.arguments = arguments;
            this.show = show;
        }

        internal static string LogPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "ifc_converter_debug.txt");
        }

        internal void Start()
        {
            Running = true;
            new Thread(Run) { IsBackground = true, Name = "IFC batch" }.Start();
        }

        internal void Stop()
        {
            stopping = true;
            Kill();
        }

        internal void Run()
        {
            Running = true;
            Log("RevoBIM IFC Converter " + typeof(Batch).Assembly.GetName().Version.ToString(3) + ", " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
                ", " + exe + ", " + Rows.Count + " file(s)", true);
            try
            {
                List<BatchRow> waiting;
                while (!stopping && (waiting = Rows.Where(row => row.State == RowState.Waiting).ToList()).Count > 0)
                {
                    string problem = OneRevit(waiting);
                    // It got nowhere at all, so another would do the same.
                    if (!stopping && waiting.All(row => row.State == RowState.Waiting || row.State == RowState.Running))
                        Fail(waiting, problem.Length > 0 ? problem : "Revit finished without converting anything.");
                }
            }
            catch (Exception error)
            {
                Log("failed: " + error);
                Fail(Rows.Where(row => row.State == RowState.Waiting || row.State == RowState.Running), error.Message);
            }
            if (stopping)
                foreach (BatchRow row in Rows.Where(row => row.State == RowState.Waiting || row.State == RowState.Running))
                {
                    row.State = RowState.Stopped;
                    row.Text = "Stopped";
                }
            int done = Rows.Count(row => row.State == RowState.Done);
            Headline = stopping ? "Stopped. " + done + " of " + Rows.Count + " converted." : done + " of " + Rows.Count + " converted.";
            Log(Headline);
            Running = false;
            Changed();
        }

        private void Fail(IEnumerable<BatchRow> rows, string why)
        {
            foreach (BatchRow row in rows.ToList())
            {
                row.State = RowState.Failed;
                row.Text = why;
                Log("FAILED " + row.Source + ": " + why);
            }
            Changed();
        }

        /// <summary>One Revit, given every waiting row. Returns what went wrong with Revit itself, or "".</summary>
        private string OneRevit(List<BatchRow> rows)
        {
            ClearOld();
            var job = new I2rJob
            {
                Folder = Path.Combine(I2rJob.Root(), DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6)),
                Show = show,
                Items = rows.Select(row => new I2rItem { Source = row.Source, Target = row.Target }).ToList(),
            };
            job.Write();
            Process revit;
            var start = new ProcessStartInfo(exe, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
            start.EnvironmentVariables[I2rJob.EnvironmentName] = job.Folder;
            lock (gate)
            {
                if (stopping) return "";
                revit = process = Process.Start(start);
            }
            Log("started Revit, process " + revit.Id + ", for " + rows.Count + " file(s), job " + job.Folder);
            var clock = Stopwatch.StartNew();
            var onItem = new Stopwatch();
            int current = -1;
            string problem = "";
            try
            {
                while (true)
                {
                    // Asked before the file is read: a run that finishes in between is seen as finished next time, never as a crash.
                    bool gone = revit.HasExited;
                    I2rStatus status = I2rStatus.Read(job) ?? new I2rStatus();
                    foreach (var pair in status.Outcomes)
                    {
                        BatchRow row = rows[pair.Key];
                        if (row.State == RowState.Done || row.State == RowState.Failed) continue;
                        row.State = pair.Value.Ok ? RowState.Done : RowState.Failed;
                        row.Text = pair.Value.Message;
                        row.Report = pair.Value.Report;
                        if (pair.Key == current) row.Took = onItem.Elapsed;
                        Log((pair.Value.Ok ? "converted " : "FAILED ") + row.Source + ": " + row.Text);
                    }
                    if (status.State == I2rStatus.Converting && status.Item < rows.Count)
                    {
                        if (current != status.Item)
                        {
                            current = status.Item;
                            onItem.Restart();
                        }
                        BatchRow row = rows[current];
                        if (row.State == RowState.Waiting || row.State == RowState.Running)
                        {
                            row.State = RowState.Running;
                            row.Took = onItem.Elapsed;
                            row.Text = status.Stage + (status.Detail.Length > 0 ? " - " + status.Detail : "");
                        }
                        Headline = "Converting " + Path.GetFileName(row.Source);
                    }
                    else if (status.State == I2rStatus.Starting)
                    {
                        Headline = "Starting Revit, " + clock.Elapsed.ToString(@"m\:ss", CultureInfo.InvariantCulture) +
                                   (clock.Elapsed.TotalMinutes > 3 ? ". Look at its window: it may be asking something, such as a sign-in" : "");
                    }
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
                        if (current >= 0 && rows[current].State == RowState.Running && !stopping)
                            Fail(new[] { rows[current] }, "Revit closed while converting this file. It was: " + status.Stage + (status.Detail.Length > 0 ? " - " + status.Detail : ""));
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
                if (problem.Length > 0) Log(problem);
                try { Log("---- Revit's side\r\n" + File.ReadAllText(job.LogPath) + "----"); }
                catch (Exception) { Log("Revit's side wrote no log: the add-in did not load, or did not see the job"); }
                try { Directory.Delete(job.Folder, true); }
                catch (Exception) { }
                lock (gate) process = null;
                revit.Dispose();
            }
            return problem;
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
