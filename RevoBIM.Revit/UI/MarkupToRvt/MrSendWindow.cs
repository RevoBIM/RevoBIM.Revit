using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.UI.FabTools;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.MarkupToRvt
{
    /// <summary>A plan in the list.</summary>
    public sealed class MrPick
    {
        public string Name = "", Level = "", Kind = "";
        /// <summary>When it was last sent, or null.</summary>
        public string Sent;
        public bool On;
        /// <summary>The caller's own.</summary>
        public object View;
    }

    /// <summary>Which plans go to the Markup to RVT app. The sending is done while the window is open, which says how far it is and can stop it.</summary>
    public sealed class MrSendWindow : FabWindow
    {
        private readonly List<MrPick> _plans;
        private readonly StackPanel _list = new StackPanel();
        private readonly TextBox _search;
        private readonly Button _send, _close;
        private bool _busy, _stop;

        /// <summary>The builder test was asked for instead.</summary>
        public bool Test { get; private set; }

        /// <param name="send">Sends the plans; says how far it is and asks whether to stop. True when it is done and the window can close.</param>
        /// <param name="open">Opens the app on what was sent before; null when nothing was.</param>
        public MrSendWindow(string version, string project, List<MrPick> plans, Func<List<MrPick>, Action<string>, Func<bool>, bool> send, Action open, UIApplication uiapp)
            : base("Markup to RVT", "Send plans of " + project + " to the app.", "MarkupToRvt", version, 640, uiapp)
        {
            _plans = plans;
            _search = Box("", 300);
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var ticks = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            ticks.Children.Add(Small("Tick all shown", () => Tick(true)));
            ticks.Children.Add(Small("Untick all", () => { foreach (MrPick one in _plans) one.On = false; Fill(); }));
            DockPanel.SetDock(ticks, Dock.Right);
            top.Children.Add(ticks);
            var find = new StackPanel { Orientation = Orientation.Horizontal };
            find.Children.Add(new TextBlock { Text = "Search", Foreground = P.Text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            _search.Width = 220;
            find.Children.Add(_search);
            top.Children.Add(find);
            Body.Children.Add(top);
            Body.Children.Add(new Border { BorderBrush = P.Line, BorderThickness = new Thickness(1), Background = P.Field, Child = new ScrollViewer { Content = _list, Height = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8, 4, 8, 4) } });
            Note("Each plan goes as it looks now, links included, with its grids and rooms. The project's systems, types and families go with them. Nothing in the model is changed.");

            _send = AddButton("Send", true, (s, e) => Send(send));
            if (open != null) AddButton("Open the app", false, (s, e) => { try { open(); Close(); } catch (Exception error) { Say(error.Message, true); } });
            Button test = AddButton("Builder test", false, (s, e) => { Test = true; Ok(); });
            test.ToolTip = "The stage 0 test: builds a short duct run in the active plan and reads it back.";
            _close = AddButton("Cancel", false, (s, e) => { if (_busy) { _stop = true; Say("Stopping", false); } else Close(); });
            _search.TextChanged += (s, e) => Fill();
            Closing += (s, e) => { if (_busy) { e.Cancel = true; _stop = true; } };
            Fill();
        }

        private Button Small(string text, Action click)
        {
            var button = new Button { Content = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0), Background = P.Card, Foreground = P.Text, BorderBrush = P.Line };
            button.Click += (s, e) => click();
            return button;
        }

        private IEnumerable<MrPick> Shown() { return _plans.Where(one => RevoChrome.MatchesText(one.Name + " " + one.Level + " " + one.Kind, _search.Text)); }

        private void Tick(bool on) { foreach (MrPick one in Shown()) one.On = on; Fill(); }

        private void Fill()
        {
            _list.Children.Clear();
            string level = null;
            foreach (MrPick one in Shown())
            {
                if (one.Level != level)
                {
                    level = one.Level;
                    _list.Children.Add(new TextBlock { Text = level, FontWeight = FontWeights.SemiBold, Foreground = P.Accent, Margin = new Thickness(0, 6, 0, 2) });
                }
                MrPick mine = one;
                var label = new TextBlock { Foreground = P.Text, TextWrapping = TextWrapping.Wrap };
                label.Inlines.Add(one.Name);
                label.Inlines.Add(new System.Windows.Documents.Run("   " + one.Kind + (!string.IsNullOrEmpty(one.Sent) ? ", sent " + one.Sent.Substring(0, Math.Min(16, one.Sent.Length)) : "")) { Foreground = P.Sub, FontSize = 11.5 });
                var tick = new CheckBox { Content = label, IsChecked = one.On, Foreground = P.Text, Margin = new Thickness(8, 2, 0, 2) };
                tick.Click += (s, e) => { mine.On = tick.IsChecked == true; Count(); };
                _list.Children.Add(tick);
            }
            if (_list.Children.Count == 0) _list.Children.Add(new TextBlock { Text = _plans.Count == 0 ? "This project has no floor, ceiling or structural plans." : "No plan matches.", Foreground = P.Sub, Margin = new Thickness(0, 6, 0, 0) });
            Count();
        }

        private void Count()
        {
            int on = _plans.Count(one => one.On);
            _send.Content = on == 0 ? "Send" : "Send " + on + (on == 1 ? " plan" : " plans");
            Say(on == 0 ? "Tick the plans to send." : "", false);
        }

        private void Say(string text, bool bad)
        {
            Status.Text = text;
            Status.Foreground = bad ? P.Bad : P.Sub;
        }

        private void Send(Func<List<MrPick>, Action<string>, Func<bool>, bool> send)
        {
            List<MrPick> on = _plans.Where(one => one.On).ToList();
            if (_busy) return;
            if (on.Count == 0) { Say("Tick at least one plan.", true); return; }
            _busy = true;
            _stop = false;
            Body.IsEnabled = false;
            foreach (UIElement button in Buttons.Children) button.IsEnabled = button == _close;
            _close.Content = "Stop";
            bool done = false;
            string wrong = null;
            try { done = send(on, text => { Say(text, false); Breathe(); }, () => { Breathe(); return _stop; }); }
            catch (Exception error) { wrong = error.Message; RevoBIM.Tools.MarkupToRvt.MrLog.Write("not sent: " + error); }
            _busy = false;
            if (done) { Ok(); return; }
            Body.IsEnabled = true;
            foreach (UIElement button in Buttons.Children) button.IsEnabled = true;
            _close.Content = "Cancel";
            Say(wrong ?? "Stopped. The plans that had gone are kept.", wrong != null);
        }

        private DateTime _breathed;

        /// <summary>Lets the window draw and hear its Stop button while Revit works, a few times a second.</summary>
        private void Breathe()
        {
            if ((DateTime.Now - _breathed).TotalMilliseconds < 80) return;
            Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            _breathed = DateTime.Now;
        }
    }
}
