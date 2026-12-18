using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    /// <summary>The shifts, when each runs next and how the last runs went.</summary>
    internal sealed class MainWindow : Window
    {
        private const int RunsShown = 40;
        private readonly StackPanel shifts = new StackPanel(), runs = new StackPanel();
        private readonly WrapPanel tiles = new WrapPanel();
        private readonly TextBlock warning = Ui.Text("", 12.5, false, "OrangeBrush");
        private readonly TextBlock sent = Ui.Text("", 12.5, false, "BlueBrush");
        /// <summary>The model the Night Shift button in Revit was just pressed in: what New shift and New wake-up start with.</summary>
        private NsCard fromRevit;
        private FileSystemWatcher watcher;

        internal MainWindow()
        {
            Title = "RevoBIM Night Shift";
            Width = 1080;
            Height = 720;
            MinWidth = 860;
            MinHeight = 480;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            // Settings is the cog in the header. A wake-up is orange and a shift green, so the two are not taken for each other.
            StackPanel adds = Ui.Row(
                Ui.Button(Ui.SunIcon, "New wake-up", () => Edit(Fresh(NsShift.NewWakeUp()), true), "OrangeButton", "A button that opens Revit with your models, ready to work in. It can also do it by itself each morning."),
                Ui.Button(Ui.MoonIcon, "New shift", () => Edit(Fresh(new NsShift()), true), "GreenButton", "Opens Revit at a set time, runs its routines on each model, then synchronises and closes."));
            DockPanel.SetDock(adds, Dock.Right);
            adds.Margin = new Thickness(12, 0, -8, 0);
            top.Children.Add(adds);
            top.Children.Add(Ui.Text("A wake-up opens Revit with your models and leaves them open for you, at the press of its button or at a set time. A shift opens Revit at a set time, runs its routines on each model, then synchronises and closes. The computer has to be on or asleep, not shut down, and you signed in to Windows; a locked screen is fine.", 12.5, false, "MutedBrush"));

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            body.Children.Add(Side("Shifts", shifts));
            DockPanel right = Side("Past runs", runs);
            Grid.SetColumn(right, 2);
            body.Children.Add(right);

            var page = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(warning, Dock.Top);
            warning.Margin = new Thickness(0, 0, 0, 10);
            DockPanel.SetDock(sent, Dock.Top);
            sent.Margin = new Thickness(0, 0, 0, 10);
            Ui.Shown(sent, false);
            page.Children.Add(top);
            page.Children.Add(warning);
            page.Children.Add(sent);
            // Room for the shadow of the bottom row, and for two rows before it scrolls.
            tiles.Margin = new Thickness(2, 4, 0, 0);
            var wakeUps = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            TextBlock heading = Ui.Spaced(Ui.Text("Wake-ups", 13, true), 0, 0, 0, 4);
            DockPanel.SetDock(heading, Dock.Top);
            wakeUps.Children.Add(heading);
            wakeUps.Children.Add(new ScrollViewer { Content = tiles, MaxHeight = 2 * (Tiles.Height + 14) + 10, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
            DockPanel.SetDock(wakeUps, Dock.Top);
            page.Children.Add(wakeUps);
            page.Children.Add(body);
            Content = page;
            Shell.Dress(this, Settings.Title, true, true, () => new SettingsWindow { Owner = this }.ShowDialog(), "Night Shift's settings, such as loading new add-ins without asking");
            Refresh();
            Closed += (s, e) => watcher?.Dispose();
        }

        /// <summary>Puts right any task that has gone from Windows, and keeps the list of runs up to date while a shift runs.</summary>
        internal void Begin()
        {
            List<NsShift> all = NsShift.All();
            Task.Run(() => all.Where(shift => !Scheduler.Waiting(shift)).Select(shift => Scheduler.Put(shift)).ToList().FirstOrDefault(problem => problem.Length > 0)).ContinueWith(task =>
            {
                if (!string.IsNullOrEmpty(task.Result)) Dispatcher.BeginInvoke(new Action(() => Warn("Windows Task Scheduler did not take a shift: " + task.Result)));
            });
            try
            {
                Directory.CreateDirectory(Ns.Home);
                var soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                soon.Tick += (s, e) => { soon.Stop(); Refresh(); };
                watcher = new FileSystemWatcher(Ns.Home, "*.txt") { IncludeSubdirectories = true, EnableRaisingEvents = true };
                FileSystemEventHandler changed = (s, e) => Dispatcher.BeginInvoke(new Action(() => { soon.Stop(); soon.Start(); }));
                watcher.Created += changed;
                watcher.Changed += changed;
                watcher.Renamed += (s, e) => changed(s, e);
            }
            catch (Exception) { }
        }

        private static DockPanel Side(string title, StackPanel list)
        {
            var side = new DockPanel();
            TextBlock heading = Ui.Spaced(Ui.Text(title, 13, true), 0, 0, 0, 6);
            DockPanel.SetDock(heading, Dock.Top);
            side.Children.Add(heading);
            side.Children.Add(Ui.Scroll(list));
            return side;
        }

        private void Warn(string text)
        {
            warning.Text = text;
            Ui.Shown(warning, text.Length > 0);
        }

        internal void Refresh()
        {
            List<NsShift> all = NsShift.All();
            List<RunRecord> past = RunRecord.All();
            Warn(all.Any(shift => shift.On && shift.Wake) && !Computer.MayWake() ? "Windows is set not to let a task wake this computer, so a shift is missed while it sleeps. Change it in Control Panel, Power Options, Change advanced power settings, Sleep, Allow wake timers: Enable." : "");
            tiles.Children.Clear();
            foreach (NsShift wake in all.Where(shift => shift.Tile)) tiles.Children.Add(Tile(wake));
            if (!all.Any(shift => shift.Tile)) tiles.Children.Add(Ui.Spaced(Ui.Card(Ui.Text("No wake-ups yet", 14, true), Ui.Spaced(Ui.Text("Press New wake-up for a button that opens Revit with your models, worksets and all, ready to work in. Give it a name and a picture; it can wake up by itself each morning too.", 12.5, false, "MutedBrush"), 0, 4, 0, 0)), 0, 0, 14, 0));
            all = all.Where(shift => !shift.Tile).ToList();
            shifts.Children.Clear();
            if (all.Count == 0) shifts.Children.Add(Ui.Card(Ui.Text("No shifts yet", 14, true), Ui.Spaced(Ui.Text("Press New shift. For sheet series, worksets and templates to choose from, open the model in Revit first and press Night Shift there (RevoBIM tab, Management, BIM Tools). A model on Autodesk Docs can only be added that way.", 12.5, false, "MutedBrush"), 0, 4, 0, 0)));
            foreach (NsShift shift in all.OrderBy(shift => shift.Next(DateTime.Now) ?? DateTime.MaxValue)) shifts.Children.Add(Card(shift, past.FirstOrDefault(run => run.ShiftId == shift.Id)));
            runs.Children.Clear();
            if (past.Count == 0) runs.Children.Add(Ui.Muted("Nothing has run yet."));
            foreach (RunRecord run in past.Take(RunsShown)) runs.Children.Add(Past(run));
        }

        private Border Card(NsShift shift, RunRecord last)
        {
            CheckBox on = Ui.Spaced(Ui.Tick("", shift.On, "On: runs at its time. Off: only when you press Run now."), 0, 0, 6, 0);
            on.Click += (s, e) =>
            {
                shift.On = on.IsChecked == true;
                Keep(shift);
            };
            DateTime? next = shift.Next(DateTime.Now);
            string problem = shift.Problem();
            var lines = new List<UIElement>
            {
                Ui.Row(on, Ui.Text(shift.Name.Length > 0 ? shift.Name : "(no name)", 15, true)),
                Ui.Spaced(Ui.Text(shift.When() + (problem.Length > 0 ? "" : next == null ? (shift.On ? ". Its time has passed" : ". Switched off") : ". Next: " + Near(next.Value)), 12.5, false, next == null ? "MutedBrush" : "BlueBrush"), 0, 4, 0, 0),
                Ui.Spaced(Ui.Text("Revit " + shift.Year + ", " + (shift.Models.Count == 1 ? shift.Models[0].Name : Ns.Plural(shift.Models.Count, "model"))), 0, 2, 0, 0),
                Ui.Muted(string.Join("; ", shift.Routines.Select(routine => routine.ToString())) + "; " + (shift.Finish == NsShift.Sync ? "synchronise and relinquish" : "close without saving") +
                         (shift.After == NsShift.Offer ? "; shut down" : shift.After == NsShift.Ask ? "; ask to shut down" : shift.After == NsShift.Sleep ? "; sleep" : "")),
            };
            if (problem.Length > 0) lines.Add(Ui.Text(problem, 12.5, false, "OrangeBrush"));
            if (last != null) lines.Add(Ui.Spaced(Ui.Text("Last run " + Near(last.Started) + ": " + RunRecord.Word(last.Went) + ". " + last.Summary, 12.5, false, Colour(last.Went)), 0, 4, 0, 0));
            Button run = Ui.Button("Run now", () => RunNow(shift));
            run.IsEnabled = problem.Length == 0;
            lines.Add(Ui.Spaced(Ui.Row(run, Ui.Button("Edit", () => Edit(shift, false)), Ui.Button("Duplicate", () => Duplicate(shift)), Ui.Button("Delete", () => Delete(shift), "RedGhostButton")), 0, 8, 0, 0));
            return Ui.Card(lines.ToArray());
        }

        private Button Tile(NsShift wake)
        {
            DateTime? next = wake.Next(DateTime.Now);
            string problem = wake.Problem();
            var menu = new ContextMenu();
            void Item(string text, Action act) { var item = new MenuItem { Header = text }; item.Click += (s, e) => act(); menu.Items.Add(item); }
            Item("Wake up now", () => Wake(wake));
            Item("Edit", () => Edit(wake, false));
            Item("Duplicate", () => Duplicate(wake));
            RunRecord last = RunRecord.All().FirstOrDefault(run => run.ShiftId == wake.Id);
            if (last != null) Item("Last report", () => Computer.Open(last.Report));
            Item("Delete", () => Delete(wake));
            string when = next != null ? "Next: " + Near(next.Value) : "Press \u25B6 to wake up";
            // Only its play button wakes it up: the rest of it is for changing it, so a press meant for that never starts Revit.
            return Tiles.Tile(wake, when, problem, () => { if (problem.Length > 0) Edit(wake, false); else Wake(wake); }, () => Edit(wake, false), menu);
        }

        /// <summary>One press: its own process opens Revit and watches it, so this window carries on.</summary>
        private void Wake(NsShift wake)
        {
            if (wake.Problem().Length > 0) { Edit(wake, false); return; }
            if (!wake.KeepsOpen) { RunNow(wake); return; }
            Process.Start(new ProcessStartInfo(typeof(MainWindow).Assembly.Location, "--run " + wake.Id + " --now") { UseShellExecute = false });
        }

        private static Border Past(RunRecord run)
        {
            return Ui.Card(
                Ui.Text(run.ShiftName, 12.5, true),
                Ui.Muted(Near(run.Started) + (run.Ended > run.Started ? ", " + RunRecord.Spell(run.Ended - run.Started) : "")),
                Ui.Text(RunRecord.Word(run.Went) + ". " + run.Summary, 12.5, false, Colour(run.Went)),
                Ui.Spaced(Ui.Row(Ui.Button("Report", () => Computer.Open(run.Report)), Ui.Button("Logs", () => Computer.Open(run.Folder))), 0, 6, 0, 0));
        }

        internal static string Colour(Went went) { return went == Went.Good ? "GreenHoverBrush" : went == Went.Partly ? "OrangeBrush" : went == Went.Failed || went == Went.Stopped ? "RedBrush" : "MutedBrush"; }

        private static string Near(DateTime at)
        {
            int days = (at.Date - DateTime.Today).Days;
            return (days == 0 ? "today" : days == 1 ? "tomorrow" : days == -1 ? "yesterday" : at.ToString(Math.Abs(days) < 300 ? "ddd d MMM" : "ddd d MMM yyyy")) + " at " + at.ToString("HH:mm");
        }

        private void Edit(NsShift shift, bool fresh)
        {
            var window = new ShiftWindow(shift.Copy(), fresh) { Owner = this };
            if (window.ShowDialog() == true) Keep(window.Shift);
        }

        private void Keep(NsShift shift)
        {
            string problem = shift.Store() ? Scheduler.Put(shift) : "it could not be saved to " + Ns.Shifts;
            Refresh();
            if (problem.Length > 0) Warn("\"" + shift.Name + "\" will not run by itself: " + problem);
        }

        private void Duplicate(NsShift shift)
        {
            NsShift copy = shift.Copy();
            copy.Id = new NsShift().Id;
            copy.Name += " (copy)";
            copy.On = false; // until it has been looked at
            Keep(copy);
        }

        private void Delete(NsShift shift)
        {
            if (!Prompt.Ask(this, "Delete \"" + shift.Name + "\"?", "It will not run again. The reports of its past runs are kept.", "Delete", "Cancel")) return;
            string problem = Scheduler.Remove(shift.Id);
            if (problem.Length == 0)
            {
                File.Delete(shift.FilePath);
                // Its picture, if it was the only one to use it.
                try { if (shift.Picture.StartsWith(Ns.Home, StringComparison.OrdinalIgnoreCase) && NsShift.All().All(other => other.Picture != shift.Picture)) File.Delete(shift.Picture); }
                catch (Exception) { }
            }
            Refresh();
            if (problem.Length > 0) Warn("The task could not be taken out of Windows Task Scheduler, so the shift was kept: " + problem);
        }

        private void RunNow(NsShift shift)
        {
            string finish = shift.Finish == NsShift.Sync ? "synchronised with central, or saved," : "closed without saving";
            string after = shift.After == NsShift.Offer ? " Afterwards the computer shuts down unless you stop it." : shift.After == NsShift.Sleep ? " Afterwards the computer goes to sleep." : "";
            if (!Prompt.Ask(this, "Run \"" + shift.Name + "\" now?", "Revit " + shift.Year + " opens " + Ns.Plural(shift.Models.Count, "model") + " and works in the background. Each is " + finish + " at the end." + after, "Run now", "Cancel")) return;
            Process.Start(new ProcessStartInfo(typeof(MainWindow).Assembly.Location, "--run " + shift.Id + " --now") { UseShellExecute = false });
        }

        /// <summary>
        /// From the Night Shift button in Revit: this page only, with nothing opened over it. The model is kept for the
        /// next New shift or New wake-up, which starts with it, and a line says so.
        /// </summary>
        internal void FromRevit(string cardPath)
        {
            NsCard card = NsCard.Read(cardPath);
            if (card == null) return;
            fromRevit = card;
            int has = NsShift.All().Count(shift => shift.Models.Any(model => string.Equals(model.Key, card.Model.Key, StringComparison.OrdinalIgnoreCase)));
            sent.Text = card.Model.Name + " (Revit " + card.Year + ") came from Revit" +
                        (has > 0 ? " and is already in " + (has == 1 ? "one of these" : has + " of these") + "; its worksets, sheet parameters, views and templates have been brought up to date" : "") +
                        ". New shift or New wake-up starts with it.";
            Ui.Shown(sent, true);
        }

        /// <summary>A new shift or wake-up, with the model that came from Revit when there is one.</summary>
        private NsShift Fresh(NsShift shift)
        {
            if (fromRevit == null) return shift;
            shift.Name = fromRevit.Model.Name;
            shift.Year = fromRevit.Year;
            shift.Models.Add(fromRevit.Model);
            return shift;
        }
    }
}