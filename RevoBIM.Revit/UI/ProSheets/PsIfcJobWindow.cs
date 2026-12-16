using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using RevoBIM.Tools.IfcExport;
using RevoBIM.Tools.ProSheets;

namespace RevoBIM.UI.ProSheets
{
    /// <summary>
    /// The small window that follows a background IFC export. Modeless and owned by Revit, not by Pro Sheets, so Pro Sheets can
    /// be closed while it runs. It only reads the status file once a second; all the work is in the other Revit.
    /// </summary>
    public sealed class PsIfcJobWindow
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // Kept while open: nothing else holds on to a modeless window's timer and callbacks.
        private static readonly List<PsIfcJobWindow> Open = new List<PsIfcJobWindow>();

        public readonly Window Window;
        private readonly PsUi.Chrome chrome;
        private readonly IfxRun run;
        private readonly string themeName;
        private readonly Action<PsExport.Outcome> landed;
        private readonly DispatcherTimer timer;
        private readonly DateTime started = DateTime.Now;
        private readonly HashSet<int> reported = new HashSet<int>();

        /// <summary>Come back to the front when the export ends, even if it was shrunk out of the way.</summary>
        public bool ShowWhenDone;

        private bool finished;
        private volatile string launchError = "";
        private volatile bool copying = true;
        private string folder = "";
        private string lastDetail = "";
        private DateTime detailSince = DateTime.Now;
        private TimeSpan workedThen;

        public PsIfcJobWindow(IfxRun run, UIApplication uiapp, string themeName, Action<PsExport.Outcome> landed)
        {
            this.run = run;
            this.themeName = themeName;
            this.landed = landed;
            Window = PsUi.LoadWindow("ProSheetsIfcJob.xaml", themeName);
            chrome = new PsUi.Chrome(Window, CloseWanted);
            if (uiapp != null) PsUi.OwnToRevit(Window, uiapp);
            PsUi.SetText(PsUi.Find(Window, "HeadlineText"), "Exporting " + run.Job.ModelTitle + " to IFC");
            PsUi.SetText(PsUi.Find(Window, "MessageText"),
                "A second Revit is exporting a copy of the model, so you can carry on working in this one." +
                (run.Unsaved ? " Your unsaved changes are not in the copy." : ""));
            PsUi.SetVisible(PsUi.Find(Window, "CopyButton"), false);
            Button("PrimaryButton", "Cancel", (sender, args) => { if (finished) Window.Close(); else Stop(); });
            Button("SecondaryButton", "Open folder", (sender, args) => PsExport.OpenFolder(folder));
            PsUi.SetVisible(PsUi.Find(Window, "SecondaryButton"), false);
            Window.Closed += (sender, args) => { timer.Stop(); Open.Remove(this); };
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (sender, args) => Tick();
        }

        private void Button(string name, string caption, RoutedEventHandler click)
        {
            var button = PsUi.Find<ButtonBase>(Window, name);
            if (button == null) return;
            button.Content = caption;
            button.Visibility = Visibility.Visible;
            button.Click += click;
        }

        public void Start()
        {
            Open.Add(this);
            Window.Show();
            Show("Copying the model", -1);
            timer.Start();
            Task.Run(() =>
            {
                try { run.Launch(); }
                catch (Exception error)
                {
                    run.Job.Log("launch failed: " + error);
                    launchError = error.Message;
                }
                copying = false;
            });
        }

        private void Tick()
        {
            if (finished) return;
            try
            {
                if (launchError.Length > 0)
                {
                    Finish(new IfxStatus { State = IfxStatus.Failed, Error = "The background export could not start. " + launchError });
                    return;
                }
                if (copying)
                {
                    Show("Copying the model", -1);
                    return;
                }
                IfxStatus status = run.Look();
                Report(status);
                if (status.State == IfxStatus.Done || status.State == IfxStatus.Failed) Finish(status);
                else Follow(status);
            }
            catch (Exception error)
            {
                run.Job.Log("progress could not be read: " + error.Message);
            }
        }

        private void Follow(IfxStatus status)
        {
            if (status.State == IfxStatus.Starting)
            {
                Show("Starting the second Revit. Its window opens, then drops to the taskbar - leave it there.", -1);
                return;
            }
            if (status.Detail != lastDetail)
            {
                lastDetail = status.Detail;
                detailSince = DateTime.Now;
                workedThen = run.Worked();
            }
            string text = status.Detail;
            if (status.State == IfxStatus.Exporting)
            {
                IfxItem item = run.Job.Items[Math.Max(0, Math.Min(status.Item, run.Job.Items.Count - 1))];
                text = string.Format(Inv, "View {0} of {1}: {2}\n{3}", status.Item + 1, run.Job.Items.Count, item.Label, status.Detail);
            }
            double minutes = (DateTime.Now - detailSince).TotalMinutes;
            if (minutes >= 5)
            {
                bool busy = (run.Worked() - workedThen).TotalMinutes > minutes * 0.2;
                text += string.Format(Inv, "\n\nNo new progress for {0:0} minutes. {1}", minutes, busy
                    ? "Revit is still working, so this may be one heavy element, or the file being written."
                    : "Revit is not using the processor either, so it may be stuck. Cancelling is safe: it only has a copy.");
            }
            Show(text, status.State == IfxStatus.Exporting ? IfxStatus.Fraction(status.Detail) : -1);
        }

        private void Show(string detail, double fraction)
        {
            PsUi.SetText(PsUi.Find(Window, "DetailText"), detail);
            var bar = PsUi.Find<ProgressBar>(Window, "Progress");
            if (bar != null) bar.Value = fraction < 0 ? 0 : fraction;
            string clock = PsWindow.ProSheetsWindow.Clock((DateTime.Now - started).TotalSeconds);
            PsUi.SetText(PsUi.Find(Window, "ProgressText"), fraction < 0 ? clock : (fraction * 100).ToString("0", Inv) + "%  " + clock);
        }

        /// <summary>Each file as it lands, so its row on the Create list is coloured then and not at the end.</summary>
        private void Report(IfxStatus status)
        {
            foreach (var pair in status.Results)
            {
                if (pair.Key >= run.Job.Items.Count || !reported.Add(pair.Key)) continue;
                IfxItem item = run.Job.Items[pair.Key];
                try { landed?.Invoke(new PsExport.Outcome(item.Key, item.Label, "IFC", pair.Value.Path, pair.Value.Ok, pair.Value.Message)); }
                catch (Exception) { /* Pro Sheets has been closed since */ }
            }
        }

        private void Stop()
        {
            run.Cancel();
            Finish(new IfxStatus { State = IfxStatus.Failed, Error = "Cancelled. Files already written are kept.", Results = LastResults() });
        }

        private Dictionary<int, IfxResult> LastResults()
        {
            try { return IfxStatus.Read(run.Job, run.Job.Items.Count)?.Results ?? new Dictionary<int, IfxResult>(); }
            catch (Exception) { return new Dictionary<int, IfxResult>(); }
        }

        private void Finish(IfxStatus status)
        {
            finished = true;
            timer.Stop();
            var written = status.Results.Where(pair => pair.Value.Ok).ToList();
            int total = run.Job.Items.Count;
            run.Job.Log(string.Format(Inv, "finished: {0} of {1} written, state {2} {3}", written.Count, total, status.State, status.Error));
            string log = run.Finish();

            string headline = run.Cancelled ? "IFC export cancelled"
                : written.Count == total ? string.Format(Inv, "{0} IFC file{1} written", total, total == 1 ? "" : "s")
                : string.Format(Inv, "IFC export: {0} of {1} written", written.Count, total);
            PsUi.SetText(PsUi.Find(Window, "HeadlineText"), headline);
            PsUi.SetText(PsUi.Find(Window, "MessageText"), status.Error.Length > 0 ? status.Error
                : run.Unsaved ? "Changes you had not saved when it started are not in the IFC." : "Each file was checked for on disk.");

            var lines = new List<string>();
            for (int index = 0; index < total; index++)
            {
                IfxItem item = run.Job.Items[index];
                if (!status.Results.TryGetValue(index, out IfxResult result))
                {
                    lines.Add(item.Label + ": not written");
                    if (!run.Cancelled) Tell(item, "the background export did not get to it");
                    continue;
                }
                lines.Add(result.Ok ? Size(result.Path) : item.Label + ": not written");
                if (result.Message.Length > 0) lines.Add("   " + result.Message);
            }
            if (log.Length > 0) lines.Add("\nLog: " + log);
            Show(string.Join("\n", lines), written.Count == total ? 1 : 0);

            if (written.Count > 0)
            {
                folder = Path.GetDirectoryName(written[written.Count - 1].Value.Path);
                PsUi.SetVisible(PsUi.Find(Window, "SecondaryButton"), true);
            }
            PsUi.SetContent(PsUi.Find(Window, "PrimaryButton"), "Close");
            if (!ShowWhenDone || run.Cancelled) return;
            if (chrome.Shrunk) chrome.Expand();
            ModelCleanup.McuUi.BringToFront(Window);
        }

        private void Tell(IfxItem item, string message)
        {
            try { landed?.Invoke(new PsExport.Outcome(item.Key, item.Label, "IFC", "", false, message)); }
            catch (Exception) { }
        }

        private static string Size(string path)
        {
            try { return string.Format(Inv, "{0}  ({1:0.0} MB)", path, new FileInfo(path).Length / 1048576.0); }
            catch (Exception) { return path; }
        }

        private void CloseWanted()
        {
            if (finished)
            {
                Window.Close();
                return;
            }
            string answer = new PsUi.Prompt(
                title: "Background IFC Export", headline: "The IFC export is still running.",
                message: "Stopping it is safe: it only has a copy of the model. To get this window out of the way and let it " +
                         "run, use the shrink button beside the cross.",
                primary: "Keep it running", secondary: "Stop the export", themeName: themeName, owner: Window).Show();
            if (answer == "secondary" && !finished) Stop();
        }
    }
}
