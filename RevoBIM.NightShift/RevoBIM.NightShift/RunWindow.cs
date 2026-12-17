using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RevoBIM.IfcConverter;

namespace RevoBIM.NightShift
{
    /// <summary>A shift at work. It stays on the screen at the end with how it went, for the morning.</summary>
    internal sealed class RunWindow : Window
    {
        private readonly Runner runner;
        private readonly TextBlock headline = Ui.Text("", 15, true), detail = Ui.Muted("");
        private readonly ProgressBar bar = new ProgressBar { Height = 8, Margin = new Thickness(0, 10, 0, 12), Maximum = 1, BorderThickness = new Thickness(0) };
        private readonly List<TextBlock> states = new List<TextBlock>();
        private readonly Button stop, report;
        private bool over;

        internal RunWindow(Runner runner)
        {
            this.runner = runner;
            Title = "RevoBIM Night Shift: " + runner.Shift.Name;
            Width = 720;
            Height = 440;
            MinWidth = 520;
            MinHeight = 300;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            detail.TextWrapping = TextWrapping.NoWrap;
            detail.Height = 18;
            bar.SetResourceReference(ForegroundProperty, "BlueBrush");
            bar.SetResourceReference(BackgroundProperty, "FieldBrush");
            var list = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            foreach (ModelRun one in runner.Record.Models)
            {
                TextBlock state = Ui.Text("Waiting", 12.5, false, "MutedBrush");
                states.Add(state);
                list.Children.Add(Ui.Card(Ui.Text(one.Model.Name, 13, true), state));
            }
            stop = Ui.Button("Stop", Stop, "RedGhostButton");
            report = Ui.Shown(Ui.Button("Open the report", () => Computer.Open(runner.Record.Report), "GreenButton"), false);
            StackPanel buttons = Ui.Spaced(Ui.Row(report, stop), 0, 10, -8, 0);
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            var body = new DockPanel();
            StackPanel top = Ui.Column(headline, detail, bar);
            DockPanel.SetDock(top, Dock.Top);
            body.Children.Add(top);
            body.Children.Add(Ui.Scroll(list));
            Content = Ui.Page(body, buttons);
            Shell.Dress(this, runner.Shift.Name, true);

            // Asked for, rather than told: the runner says something changed every second, and more.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (s, e) => Show();
            timer.Start();
            Closed += (s, e) => timer.Stop();
            Show();
        }

        internal void Show(string text) { headline.Text = text; }

        private new void Show()
        {
            headline.Text = runner.Headline.Length > 0 ? runner.Headline : "Starting";
            detail.Text = runner.Detail;
            bar.IsIndeterminate = !runner.Over && runner.Progress < 0;
            bar.Value = runner.Over ? 1 : Math.Max(0, runner.Progress);
            for (int index = 0; index < states.Count; index++)
            {
                ModelRun one = runner.Record.Models[index];
                states[index].Text = (one.Went == Went.Running ? one.Text : RunRecord.Word(one.Went) + (one.Text.Length > 0 && one.Went != Went.Waiting ? ". " + one.Text.Replace("See below", "The report says what") : "")) + (one.Took > TimeSpan.Zero ? "  (" + RunRecord.Spell(one.Took) + ")" : "");
                states[index].SetResourceReference(TextBlock.ForegroundProperty, one.Went == Went.Running ? "BlueBrush" : MainWindow.Colour(one.Went));
            }
            if (!runner.Over || over) return;
            over = true;
            stop.Content = "Close";
            stop.IsEnabled = true;
            stop.SetResourceReference(StyleProperty, "BaseButton");
            Ui.Shown(report, true);
        }

        private void Stop()
        {
            if (runner.Over) { Close(); return; }
            if (!runner.Stopping)
            {
                if (!Prompt.Ask(this, "Stop the shift?", "Revit stops at the next sheet or view and closes the model without synchronising. What is already exported stays.", "Stop", "Keep going")) return;
                runner.Stop();
                stop.Content = "End Revit now";
            }
            else if (Prompt.Ask(this, "End Revit now?", "It is stopping at the next sheet or view. Ending it at once can leave a half written file.", "End it", "Wait")) runner.Stop();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (runner.Over) return;
            // Nobody would be watching Revit any more.
            e.Cancel = true;
            WindowState = WindowState.Minimized;
        }
    }
}
