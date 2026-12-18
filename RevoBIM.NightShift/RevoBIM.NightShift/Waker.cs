using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    /// <summary>
    /// A wake-up: starts an ordinary Revit with the job, which opens the models and leaves them open (RevoBIM.Revit\Tools\NightShift\NsWake).
    /// Watches it until they are open and writes the run down. It never ends that Revit: whoever is at the computer works in it.
    /// </summary>
    internal sealed class Waker
    {
        internal TimeSpan StartLimit = TimeSpan.FromMinutes(20), WholeLimit = TimeSpan.FromHours(3);
        internal int PollMilliseconds = 1000;

        internal readonly NsShift Shift;
        internal readonly RunRecord Record;
        internal volatile string Headline = "", Detail = "";
        internal double Progress = -1;
        internal volatile bool Over;
        internal bool Good;

        private readonly string exe, arguments;
        private volatile bool stopping;

        internal Waker(NsShift shift, string exe, string arguments)
        {
            Shift = shift;
            this.exe = exe;
            this.arguments = arguments;
            Record = RunRecord.Begin(shift);
            Record.Models = shift.Models.Select(model => new ModelRun { Model = model }).ToList();
        }

        /// <summary>Stops watching. Revit carries on.</summary>
        internal void Stop() { stopping = true; }

        internal void Start() { new Thread(Run) { IsBackground = true, Name = "Wake-up" }.Start(); }

        internal void Run()
        {
            var job = new NsJob { Folder = Path.Combine(Ns.Jobs, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-wake-" + Guid.NewGuid().ToString("N").Substring(0, 6)), Shift = Shift };
            Stopwatch whole = Stopwatch.StartNew();
            string problem = "";
            NsStatus status = null;
            foreach (ModelRun one in Record.Models) { one.Went = Went.Running; one.Text = "Starting Revit"; }
            try
            {
                job.Write();
                job.Log("RevoBIM Night Shift " + typeof(Waker).Assembly.GetName().Version.ToString(3) + ", wake-up \"" + Shift.Name + "\", " + Ns.Plural(Shift.Models.Count, "model") + ", " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
                job.Log(exe + " " + arguments + ", " + Shift.WorksetsText());
                bool alwaysLoad = Computer.AlwaysLoad;
                if (alwaysLoad) { var marked = Computer.TrustAddins(Shift.Year); job.Log(marked.Count == 0 ? "new add-ins: none, Revit knows every one" : "new add-ins, loaded without asking (Always Load): " + string.Join(", ", marked)); }
                var start = new ProcessStartInfo(exe, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
                start.EnvironmentVariables.Remove(Ns.EnvironmentName);
                start.EnvironmentVariables[Ns.WakeName] = job.Folder;
                start.EnvironmentVariables[Ns.AlwaysLoadName] = alwaysLoad ? "1" : "0";
                using (Process revit = Process.Start(start))
                {
                    job.Log("started Revit, process " + revit.Id);
                    Stopwatch clock = Stopwatch.StartNew();
                    while (true)
                    {
                        bool gone = revit.HasExited;
                        status = NsStatus.Read(job) ?? status ?? new NsStatus();
                        foreach (string line in Computer.AnswerQuestions(revit.Id, status.State == NsStatus.Starting || status.State == NsStatus.Opening, alwaysLoad)) job.Log(line);
                        Show(status, clock.Elapsed);
                        if (status.State == NsStatus.Done) { problem = status.Error; break; }
                        if (gone) { problem = status.State == NsStatus.Starting ? "Revit closed before it got going." : "Revit closed while it was: " + status.Stage; break; }
                        if (stopping) { problem = "You stopped watching. Revit carries on by itself."; break; }
                        if (status.State == NsStatus.Starting && clock.Elapsed > StartLimit) { problem = "Revit did not get going within " + StartLimit.TotalMinutes.ToString("0", CultureInfo.InvariantCulture) + " minutes. On its screen: " + Screen(revit) + ". It was left open."; break; }
                        if (clock.Elapsed > WholeLimit) { problem = "Still not open after " + RunRecord.Spell(WholeLimit) + ". It was left as it is."; break; }
                        Thread.Sleep(PollMilliseconds);
                    }
                }
            }
            catch (Exception error) { problem = error.Message; }

            NsOutcome finish = status?.Finish;
            int opened = status != null && status.State == NsStatus.Done ? status.At : 0;
            Good = problem.Length == 0 && finish != null && finish.Ok;
            foreach (ModelRun one in Record.Models)
            {
                one.Took = whole.Elapsed;
                one.Attempts = 1;
                one.Finish = finish;
                one.Went = Good ? Went.Good : stopping ? Went.Stopped : opened > 0 ? Went.Partly : Went.Failed;
                one.Text = problem.Length > 0 ? problem : Good ? "" : "See below";
            }
            if (status != null && Record.Models.Count > 0)
                for (int routine = 0; routine < Shift.Routines.Count; routine++)
                    if (status.Outcomes.TryGetValue(routine, out NsOutcome outcome)) Record.Models[0].Outcomes.Add(new System.Collections.Generic.KeyValuePair<string, NsOutcome>(Shift.Routines[routine].ToString(), outcome));
            job.Log(problem.Length > 0 ? "ended: " + problem : "ready");
            try
            {
                Directory.CreateDirectory(Record.Folder);
                string log = Path.Combine(Record.Folder, "wake-up.txt");
                File.WriteAllText(log, File.Exists(job.LogPath) ? File.ReadAllText(job.LogPath) : "no log was written");
                foreach (ModelRun one in Record.Models) one.LogFile = log;
            }
            catch (Exception) { }
            try { Record.End(); }
            catch (Exception error) { Record.Notes.Add("The report could not be written: " + error.Message); }
            if (Good || opened > 0) Record.Summary = finish?.Message ?? Record.Summary;
            else if (problem.Length > 0) Record.Summary = problem;
            try { Record.End(); }
            catch (Exception) { }
            Headline = Good ? "Ready. Revit " + Shift.Year + " is open for you" : opened > 0 ? "Partly ready" : "The wake-up did not work";
            Detail = Good ? (finish?.Message ?? "") : problem.Length > 0 ? problem : finish?.Message ?? "";
            Progress = -1;
            Over = true;
        }

        private void Show(NsStatus status, TimeSpan clock)
        {
            switch (status.State)
            {
                case NsStatus.Starting:
                    Headline = "Starting Revit " + Shift.Year + ", " + clock.ToString(@"m\:ss", CultureInfo.InvariantCulture);
                    Detail = (status.Stage == "Waiting for the Autodesk sign-in" ? "Waiting for the Autodesk sign-in. If Revit asks you to sign in, do so." : status.Stage) + (clock.TotalMinutes > 4 ? ". Look at Revit's window: it may be asking something" : "");
                    break;
                default:
                    Headline = status.Stage.Length > 0 ? status.Stage : "Working";
                    Detail = status.Detail;
                    break;
            }
            Progress = status.State == NsStatus.Working && status.Total > 0 ? Math.Min(1, (double)status.At / status.Total) : -1;
            foreach (ModelRun one in Record.Models) one.Text = status.State == NsStatus.Starting ? "Starting Revit" : status.Stage;
        }

        private static string Screen(Process revit)
        {
            var titles = Computer.Windows(revit.Id);
            return titles.Count == 0 ? "nothing" : string.Join(" | ", titles.Take(6));
        }
    }

    /// <summary>The wake-up at work: small, and gone by itself once the models are open.</summary>
    internal sealed class WakeWindow : Window
    {
        private readonly Waker waker;
        private readonly TextBlock headline = Ui.Text("", 15, true), detail = Ui.Muted("");
        private readonly ProgressBar bar = new ProgressBar { Height = 6, Margin = new Thickness(0, 12, 0, 4), Maximum = 1, BorderThickness = new Thickness(0) };
        private readonly Button close, report;
        private DateTime closeAt = DateTime.MaxValue;

        internal WakeWindow(Waker waker)
        {
            this.waker = waker;
            Title = "Wake-up: " + waker.Shift.Name;
            Width = 560;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            detail.TextWrapping = TextWrapping.Wrap;
            bar.SetResourceReference(ForegroundProperty, "BlueBrush");
            bar.SetResourceReference(BackgroundProperty, "FieldBrush");
            FrameworkElement badge = Tiles.Badge(waker.Shift, 54);
            badge.Margin = new Thickness(0, 0, 14, 0);
            badge.VerticalAlignment = VerticalAlignment.Top;
            var top = new DockPanel();
            DockPanel.SetDock(badge, Dock.Left);
            top.Children.Add(badge);
            top.Children.Add(Ui.Column(Ui.Text(waker.Shift.Name, 12.5, false, "MutedBrush"), headline, Ui.Spaced(detail, 0, 4, 0, 0), bar));
            close = Ui.Button("Hide", Close, "BaseButton", "Revit carries on; this comes back from the taskbar");
            report = Ui.Shown(Ui.Button("Report", () => Computer.Open(waker.Record.Report)), false);
            StackPanel buttons = Ui.Spaced(Ui.Row(report, close), 0, 14, -8, 0);
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            Content = Ui.Spaced(Ui.Column(top, buttons), 18, 16, 18, 16);
            Shell.Dress(this, Title, false);

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            timer.Tick += (s, e) => Show();
            timer.Start();
            Closed += (s, e) => timer.Stop();
            Show();
        }

        private new void Show()
        {
            headline.Text = waker.Headline.Length > 0 ? waker.Headline : "Starting Revit " + waker.Shift.Year;
            detail.Text = waker.Detail;
            bar.IsIndeterminate = !waker.Over && waker.Progress < 0;
            bar.Value = waker.Over ? 1 : Math.Max(0, waker.Progress);
            if (waker.Over && closeAt == DateTime.MaxValue)
            {
                close.Content = "Close";
                Ui.Shown(report, true);
                headline.SetResourceReference(TextBlock.ForegroundProperty, waker.Good ? "GreenHoverBrush" : "OrangeBrush");
                // Nothing to read when it went well: Revit is in front with the models.
                closeAt = waker.Good ? DateTime.Now.AddSeconds(8) : DateTime.MaxValue.AddDays(-1);
            }
            if (DateTime.Now > closeAt) Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (waker.Over) return;
            // Still watching: out of the way rather than gone.
            e.Cancel = true;
            WindowState = WindowState.Minimized;
        }
    }
}
