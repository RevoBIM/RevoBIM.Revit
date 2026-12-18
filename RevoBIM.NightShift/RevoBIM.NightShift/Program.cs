using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    /// <summary>
    /// With nothing: the window. --model card: from the Night Shift button in Revit. --run id [--now]: what Windows Task Scheduler starts.
    /// --unschedule: takes every task out of Windows, for the uninstaller. --selftest [report.txt]: the checks, with a stand-in for Revit.
    /// --snapshot png [light] [shift|routine|run|start|shutdown|empty|report]: a picture of a window with sample shifts.
    /// </summary>
    internal static partial class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Settings.App = "night_shift";
            Settings.Title = "Night Shift";
            // Whatever goes wrong is written down, to send.
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Crashed(e.ExceptionObject as Exception);
            string first = args.Length > 0 ? args[0] : "";
            switch (first)
            {
                case "--fakerevit": return FakeRevit();
                case "--selftest": return SelfTest(args.Length > 1 ? args[1] : "");
                case "--snapshot": return Snapshot(args[1], args.Skip(2).ToArray());
                case "--unschedule": Scheduler.Clear(); return 0;
                case "--run": return args.Length > 1 ? Run(args[1], args.Contains("--now")) : 2;
            }
            var window = new MainWindow();
            window.Loaded += (s, e) =>
            {
                window.Begin();
                if (first == "--model" && args.Length > 1) window.Dispatcher.BeginInvoke(new Action(() => window.FromRevit(args[1])), DispatcherPriority.ApplicationIdle);
            };
            new Application().Run(window);
            return 0;
        }

        internal static string CrashPath { get { return Path.Combine(Ns.Home, "crash.txt"); } }

        private static void Crashed(Exception error)
        {
            try
            {
                Directory.CreateDirectory(Ns.Home);
                File.AppendAllText(CrashPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  RevoBIM Night Shift " + typeof(Program).Assembly.GetName().Version.ToString(3) + ", " + string.Join(" ", Environment.GetCommandLineArgs().Skip(1)) + "\r\n" + error + "\r\n\r\n");
                MessageBox.Show("Night Shift has to close: " + (error?.Message ?? "an error") + "\n\nThe details are in " + CrashPath + ". Send that file to RevoBIM.", "RevoBIM Night Shift", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception) { }
        }

        private static int Run(string id, bool now)
        {
            NsShift shift = NsShift.Load(id);
            if (shift == null) { Scheduler.Remove(id); return 1; }
            if (!now && !shift.On) return 0;
            if (shift.KeepsOpen) return WakeUp(shift, now);
            new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            if (now) shift.OnlyChanged = false;
            else
            {
                // One that runs once has had its turn, whatever comes of it.
                if (shift.Repeat == NsShift.Once) { shift.On = false; shift.Store(); Scheduler.Put(shift); }
                while (Computer.Idle() < TimeSpan.FromMinutes(5))
                {
                    int answer = Ui.Countdown("\"" + shift.Name + "\" is about to start",
                        left => "Revit " + shift.Year + " will open " + Ns.Plural(shift.Models.Count, "model") + " and work in the background. It starts in " + left + "." + (shift.Finish == NsShift.Sync ? "\n\nIf you have one of them open, synchronise and close it first." : ""),
                        60, "Start now", "In 30 minutes", "Not this time");
                    if (answer == 0) break;
                    if (answer == 2) { Refused(shift, "You said not this time."); return 0; }
                    Power.Awake(true); // it would fall asleep in between
                    Thread.Sleep(TimeSpan.FromMinutes(30));
                }
            }

            RevitInstall revit = RevitInstall.Find().FirstOrDefault(one => one.Year == shift.Year);
            string wrong = shift.Problem();
            if (wrong.Length == 0 && revit == null) wrong = "Revit " + shift.Year + " is not on this computer.";
            if (wrong.Length == 0 && revit.ProblemFor(shift).Length > 0) wrong = "Revit " + shift.Year + " cannot be used: " + revit.ProblemFor(shift) + ".";
            if (wrong.Length > 0)
            {
                Refused(shift, wrong, Went.Failed);
                Prompt.Make("\"" + shift.Name + "\" did not run.", wrong, "OK", null, () => { }).ShowDialog();
                return 1;
            }

            // Shifts take turns. The next one waits here, with nothing on the screen.
            using (var turn = new Mutex(false, @"Local\RevoBIM.NightShift.Run"))
            {
                Power.Awake(true);
                try { turn.WaitOne(); }
                catch (AbandonedMutexException) { } // the one before went down
                Power.Awake(false);
                RunRecord.ClearOld();
                var runner = new Runner(shift, revit.Exe, "/nosplash");
                var window = new RunWindow(runner) { ShowActivated = now };
                runner.Start();
                window.Show();
                var watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                var frame = new DispatcherFrame();
                watch.Tick += (s, e) => { if (runner.Over) { watch.Stop(); frame.Continue = false; } };
                watch.Start();
                Dispatcher.PushFrame(frame);
                turn.ReleaseMutex(); // the one waiting says for itself that it is busy
                Thread.Sleep(1500);
                bool busy = !turn.WaitOne(0);
                if (!busy) turn.ReleaseMutex();
                After(shift, runner, busy);
                if (window.IsVisible)
                {
                    var read = new DispatcherFrame();
                    window.Closed += (s, e) => read.Continue = false;
                    Dispatcher.PushFrame(read);
                }
            }
            return 0;
        }

        /// <summary>
        /// A wake-up, pressed or at its time: no question first and no waiting for shifts, as it is for whoever is at the computer, and Revit
        /// is left open at the end. Only one at a time for each wake-up, however often it is pressed.
        /// </summary>
        private static int WakeUp(NsShift shift, bool now)
        {
            new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            if (!now && shift.Repeat == NsShift.Once) { shift.On = false; shift.Store(); Scheduler.Put(shift); }
            RevitInstall revit = RevitInstall.Find().FirstOrDefault(one => one.Year == shift.Year);
            string wrong = shift.Problem();
            if (wrong.Length == 0 && revit == null) wrong = "Revit " + shift.Year + " is not on this computer.";
            if (wrong.Length == 0 && revit.ProblemFor(shift).Length > 0) wrong = "Revit " + shift.Year + " cannot be used: " + revit.ProblemFor(shift) + ".";
            if (wrong.Length > 0)
            {
                Refused(shift, wrong, Went.Failed);
                Prompt.Make("\"" + shift.Name + "\" did not wake up.", wrong, "OK", null, () => { }).ShowDialog();
                return 1;
            }
            using (new Mutex(true, @"Local\RevoBIM.NightShift.Wake." + shift.Id, out bool first))
            {
                if (!first) return 0; // already waking up
                RunRecord.ClearOld();
                var waker = new Waker(shift, revit.Exe, "");
                var window = new WakeWindow(waker);
                waker.Start();
                window.Show();
                var shown = new DispatcherFrame();
                window.Closed += (s, e) => shown.Continue = false;
                Dispatcher.PushFrame(shown);
                return waker.Good ? 0 : 1;
            }
        }

        private static void Refused(NsShift shift, string why, Went went = Went.Skipped)
        {
            RunRecord record = RunRecord.Begin(shift);
            record.Went = went;
            record.Summary = why;
            try { record.End(); }
            catch (Exception) { }
        }

        private static void After(NsShift shift, Runner runner, bool busy)
        {
            if (shift.After == NsShift.Nothing || runner.Stopping) return;
            string kept = StaysOn(busy, Computer.AnyRevit(), NsShift.All(), DateTime.Now);
            if (kept.Length > 0)
            {
                runner.Detail = "The computer was left on: " + kept;
                runner.Record.Notes.Add(runner.Detail);
                try { runner.Record.End(); }
                catch (Exception) { }
                return;
            }
            bool sleep = shift.After == NsShift.Sleep, ask = shift.After == NsShift.Ask;
            string heading = runner.Headline;
            int seconds = shift.Countdown * 60;
            // The first button is the answer when there is none.
            int answer = ask ? Ui.Countdown(heading, left => "Shut the computer down? It stays on if nobody answers within " + left + ".", seconds, "Keep it on", "Shut down") == 1 ? 0 : 1
                : Ui.Countdown(heading, left => (sleep ? "The computer goes to sleep in " : "The computer shuts down in ") + left + ".", seconds, sleep ? "Sleep now" : "Shut down now", "Keep it on");
            if (answer != 0) return;
            if (sleep) Computer.Sleep();
            else Computer.ShutDown();
        }

        /// <summary>Why the computer must not be shut down or put to sleep, or "".</summary>
        internal static string StaysOn(bool busy, bool revit, List<NsShift> all, DateTime now)
        {
            if (busy) return "another shift is waiting for its turn.";
            if (revit) return "another Revit is open.";
            NsShift soon = all.FirstOrDefault(shift => shift.Next(now) is DateTime next && next < now.AddHours(2));
            return soon == null ? "" : "\"" + soon.Name + "\" is due at " + soon.TimeText + ".";
        }
    }
}
