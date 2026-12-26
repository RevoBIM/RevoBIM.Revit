using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.Tools.TemplateBuilder
{
    /// <summary>A year that can be ticked, and why not when it cannot.</summary>
    public sealed class TbYear
    {
        public int Year;
        public string Exe = "", Problem = "";

        /// <summary>Every year the tool makes, for a main file open in mainYear.</summary>
        public static List<TbYear> Find(int mainYear, string mainExe)
        {
            var found = new List<TbYear>();
            for (int year = TbCore.FirstYear; year <= TbCore.LastYear; year++)
            {
                var one = new TbYear { Year = year };
                found.Add(one);
                if (year < mainYear) one.Problem = "Needs the main file in Revit " + year;
                else if (year == mainYear) one.Exe = mainExe;
                else
                {
                    one.Exe = Where(year);
                    if (one.Exe.Length == 0) one.Problem = "Revit " + year + " is not installed";
                    else one.Problem = Addin(year);
                }
            }
            return found;
        }

        private static string Where(int year)
        {
            var folders = new List<string>();
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Autodesk\Revit\" + year))
                    if (key != null)
                        foreach (string name in key.GetSubKeyNames())
                            using (RegistryKey product = key.OpenSubKey(name))
                                if (product != null && product.GetValue("InstallationLocation") is string folder) folders.Add(folder);
            }
            catch (Exception) { }
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", "Revit " + year));
            return folders.Select(f => Path.Combine(f, "Revit.exe")).FirstOrDefault(File.Exists) ?? "";
        }

        private static string Addin(int year)
        {
            string data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), dll = Path.Combine(data, "RevoBIM", year.ToString(), "RevoBIM.Revit.dll");
            if (!File.Exists(dll) || !File.Exists(Path.Combine(data, "Autodesk", "Revit", "Addins", year.ToString(), "RevoBIM.addin"))) return "RevoBIM Tools is not installed for Revit " + year;
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(dll);
                var version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
                return version < TbCore.FirstAddin ? "RevoBIM Tools " + version + " for Revit " + year + " is too old" : "";
            }
            catch (Exception) { return "RevoBIM Tools for Revit " + year + " could not be read"; }
        }
    }

    /// <summary>How one year is getting on.</summary>
    public sealed class TbYearRun
    {
        public const string Waiting = "waiting", Working = "working", Passed = "passed", Failed = "failed";
        public int Year;
        public string Exe = "", Name = "", State = Waiting, Error = "";
        public DateTime Began;
        public TimeSpan Took;
        public List<TbCheck> Checks = new List<TbCheck>();
    }

    /// <summary>
    /// One run: copies the main file, starts a Revit of the main file's year to clean the copy and save the first template, then one
    /// Revit at a time for each newer year, then swaps the set in. Off Revit's thread; the window looks in on it. The Revits are the
    /// Night Shift worker (Tools\NightShift\NsWorker) with a template job in the folder instead of a shift. Only those Revits are ended.
    /// </summary>
    public sealed class TbRun
    {
        private static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(10), WholeLimit = TimeSpan.FromHours(3);

        public readonly string Staging;
        /// <summary>The main file, or Revit's local copy of it when it is on Autodesk Docs.</summary>
        public string Source = "";
        /// <summary>The first year is the main file's own.</summary>
        public List<TbYearRun> Years = new List<TbYearRun>();
        public TbJob Job = new TbJob();
        public TbFacts Facts;
        /// <summary>Null for a trial run: everything is built and checked and nothing is published.</summary>
        public TbPublishJob Publish;
        public string Stamp = "";

        public string Stage { get; private set; } = "";
        public double Part { get; private set; }
        public bool Running { get; private set; }
        public bool Cancelled { get; private set; }
        public string Error { get; private set; } = "";
        public TbManifest Published { get; private set; }
        public bool Built { get { return Years.All(y => y.State == TbYearRun.Passed); } }

        private readonly object gate = new object();
        private Process process;
        private bool publishing;
        private readonly List<string> lines = new List<string>();

        /// <summary>The main file has been copied into staging.</summary>
        public bool Copied { get; private set; }
        public bool Publishing { get { return publishing; } }
        /// <summary>What it did and when, for the window.</summary>
        public string LogText { get { lock (lines) return string.Join("\r\n", lines); } }

        public static string StagingRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "TemplateBuilder", "Staging"); } }

        public TbRun() { Staging = Path.Combine(StagingRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6)); }

        public string FileOf(TbYearRun year) { return Path.Combine(Staging, year.Year.ToString(), "out", year.Name); }

        /// <summary>Why there is not room to work, or "".</summary>
        public static string SpaceProblem(string source, int years)
        {
            try
            {
                Directory.CreateDirectory(StagingRoot);
                long need = new FileInfo(source).Length * (3 + 2 * years) + (1L << 30);
                var drive = new DriveInfo(Path.GetPathRoot(StagingRoot));
                return drive.AvailableFreeSpace < need ? "Not enough free space on " + drive.Name + ": about " + (need / (1L << 30) + 1) + " GB is needed" : "";
            }
            catch (Exception error) { return "The working folder could not be made: " + error.Message; }
        }

        /// <summary>Staging folders left by earlier runs. One still in use is locked and stays.</summary>
        public static void ClearOld()
        {
            try
            {
                foreach (string folder in Directory.GetDirectories(StagingRoot))
                    try { if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-3)) Directory.Delete(folder, true); }
                    catch (Exception) { }
            }
            catch (Exception) { }
        }

        public void Start()
        {
            Running = true;
            Cancelled = false;
            Error = "";
            new Thread(Work) { IsBackground = true, Name = "RevoBIM template build" }.Start();
        }

        /// <summary>False once the swap has begun: that is seconds long and has to finish or be put back.</summary>
        public bool Cancel()
        {
            lock (gate)
            {
                if (publishing) return false;
                Cancelled = true;
                Kill();
                return true;
            }
        }

        private void Kill()
        {
            try { if (process != null && !process.HasExited) process.Kill(); }
            catch (Exception error) { TbLog.Add("the Revit started for this would not stop: " + error.Message); }
        }

        private void Work()
        {
            try
            {
                TbYearRun first = Years[0];
                if (first.State != TbYearRun.Passed)
                {
                    foreach (TbYearRun year in Years) { year.State = TbYearRun.Waiting; year.Checks.Clear(); year.Error = ""; }
                    Copied = false;
                    Say("Copying the main file", 0);
                    Directory.CreateDirectory(Staging);
                    Copy(Source, Path.Combine(Staging, "main.rvt"));
                    TbJson.Save(Path.Combine(Staging, "main.json"), Facts);
                    Copied = true;
                }
                for (int i = 0; i < Years.Count && !Cancelled; i++)
                {
                    if (Years[i].State == TbYearRun.Passed) continue;
                    One(Years[i], i, first);
                    // The later years are made from the first file, so there is nothing to make them from without it.
                    if (i == 0 && first.State != TbYearRun.Passed) break;
                }
                if (Cancelled) { Error = "Cancelled. The masters folder was not changed"; return; }
                List<TbYearRun> bad = Years.Where(y => y.State != TbYearRun.Passed).ToList();
                if (bad.Count > 0)
                {
                    TbYearRun shown = bad.FirstOrDefault(y => y.State == TbYearRun.Failed) ?? bad[0];
                    Error = "Revit " + shown.Year + ": " + shown.Error + ". Nothing was published";
                    return;
                }
                if (Publish == null) { Say("Built and checked", 1); return; }
                lock (gate)
                {
                    if (Cancelled) { Error = "Cancelled. The masters folder was not changed"; return; }
                    publishing = true;
                }
                Say("Replacing the masters", 0.97);
                Publish.Fresh = Years.Select(y => new KeyValuePair<string, TbMaster>(FileOf(y), new TbMaster { Name = y.Name, Year = y.Year, Version = Job.NewVersion })).ToList();
                Publish.Log = TbLog.Add;
                Published = TbPublish.Run(Publish);
                Say("Published", 1);
            }
            catch (Exception error)
            {
                TbLog.Add("run failed: " + error);
                Error = error.Message;
            }
            finally
            {
                publishing = false;
                if (Error.Length > 0) { TbLog.Add("ended: " + Error); Note(Error); }
                Running = false;
            }
        }

        private void Say(string stage, double part)
        {
            Stage = stage;
            Part = part;
            TbLog.Add(stage);
            Note(stage);
        }

        private void Note(string text) { lock (lines) lines.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + text); }

        /// <summary>Read while Revit has it open. If it was saved meanwhile the copy may be half of each, so it is taken again.</summary>
        private void Copy(string from, string to)
        {
            for (int attempt = 1; ; attempt++)
            {
                DateTime before = File.GetLastWriteTimeUtc(from);
                using (var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var target = new FileStream(to, FileMode.Create, FileAccess.Write))
                {
                    var buffer = new byte[4 << 20];
                    int read;
                    while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (Cancelled) return;
                        target.Write(buffer, 0, read);
                    }
                }
                if (File.GetLastWriteTimeUtc(from) == before) return;
                if (attempt == 3) throw new IOException("The main file was being saved each time it was copied. Try again in a moment");
                Thread.Sleep(3000);
            }
        }

        public static string Spell(TimeSpan time) { return time.TotalMinutes < 1 ? (int)time.TotalSeconds + " s" : (int)time.TotalMinutes + " min " + time.Seconds + " s"; }

        private void One(TbYearRun year, int index, TbYearRun first)
        {
            double from = 0.03 + 0.92 * index / Years.Count, share = 0.92 / Years.Count;
            string folder = Path.Combine(Staging, year.Year.ToString());
            year.State = TbYearRun.Working;
            year.Began = DateTime.Now;
            year.Error = "";
            year.Checks = new List<TbCheck>();
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                Directory.CreateDirectory(Path.Combine(folder, "out"));
                new TbJob
                {
                    Kind = index == 0 ? TbJob.Build : TbJob.Upgrade, Year = year.Year, Staging = Staging, Source = index == 0 ? Path.Combine(Staging, "main.rvt") : FileOf(first), Out = FileOf(year),
                    Workshared = Job.Workshared, Settings = Job.Settings, Remove = index == 0 ? Job.Remove : new List<string>(), OldVersion = Job.OldVersion, NewVersion = Job.NewVersion, User = Job.User,
                }.Write(folder);
                Say("Revit " + year.Year + ": starting", from);
                lock (gate)
                {
                    if (Cancelled) return;
                    var start = new ProcessStartInfo(year.Exe) { Arguments = "/nosplash", UseShellExecute = false };
                    start.EnvironmentVariables[Ns.EnvironmentName] = folder;
                    process = Process.Start(start);
                    try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } // the Revit being worked in comes first
                    catch (Exception) { }
                }
                TbLog.Add("Revit " + year.Year + " is process " + process.Id + ", " + year.Exe);
                TbStatus status = Wait(year, folder, from, share);
                year.Checks = status.Checks ?? new List<TbCheck>();
                TbCheck red = year.Checks.FirstOrDefault(c => c.Level == TbCheck.Red);
                year.Error = status.Error.Length > 0 ? status.Error : red != null ? red.Text : status.Done ? "" : "Revit closed before it finished";
                if (year.Error.Length == 0 && !File.Exists(FileOf(year))) year.Error = "The finished file is not there";
            }
            catch (Exception error) { year.Error = error.Message; }
            finally
            {
                lock (gate) Kill();
                year.Took = DateTime.Now - year.Began;
                year.State = year.Error.Length == 0 && !Cancelled ? TbYearRun.Passed : TbYearRun.Failed;
                Note("Revit " + year.Year + ": " + (year.State == TbYearRun.Passed ? "saved and checked, " : "failed after ") + Spell(year.Took));
                foreach (TbCheck check in year.Checks)
                {
                    TbLog.Add("  " + check.Level + ": " + check.Text);
                    foreach (string line in check.Details) TbLog.Add("      " + line);
                }
                try { TbLog.Add("--- log of Revit " + year.Year + " ---\r\n" + File.ReadAllText(Path.Combine(folder, "log.txt")) + "--- end ---"); }
                catch (Exception) { TbLog.Add("Revit " + year.Year + " left no log: the add-in did not start in it"); }
            }
        }

        private TbStatus Wait(TbYearRun year, string folder, double from, double share)
        {
            Stopwatch clock = Stopwatch.StartNew();
            string last = "";
            while (true)
            {
                // Asked before the file is read, so a run that ends in between is seen as finished and not as a crash.
                bool gone = process.HasExited;
                TbStatus status = TbJson.Load<TbStatus>(Path.Combine(folder, TbStatus.FileName));
                if (status != null && status.Stage != last) Say("Revit " + year.Year + ": " + (last = status.Stage), from);
                if (status != null) Part = from + share * Math.Max(0, Math.Min(1, status.Part));
                if (status != null && status.Done)
                {
                    process.WaitForExit(20000);
                    return status;
                }
                if (gone || Cancelled) return status ?? new TbStatus { Error = Cancelled ? "Cancelled" : "Revit closed before the add-in started" };
                if (status == null && clock.Elapsed > StartLimit)
                    return new TbStatus { Error = "Revit did not get going within " + StartLimit.TotalMinutes + " minutes. Open Revit " + year.Year + " once yourself and answer whatever it asks (a sign-in, or a new add-in), then retry" };
                if (clock.Elapsed > WholeLimit) return new TbStatus { Error = "Stopped after " + WholeLimit.TotalHours + " hours. The last thing it was doing: " + last };
                Thread.Sleep(500);
            }
        }

        /// <summary>The big working files go once they are published. A failed or trial run keeps them.</summary>
        public void Clear()
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (Directory.Exists(Staging)) Directory.Delete(Staging, true);
                    return;
                }
                catch (Exception) { Thread.Sleep(500); }
            }
        }
    }
}
