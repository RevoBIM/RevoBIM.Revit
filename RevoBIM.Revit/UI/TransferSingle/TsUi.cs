using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RevoBIM.Helpers;
using RevoBIM.Tools.TransferSingle;

using Button = System.Windows.Controls.Button;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.TransferSingle
{
    /// <summary>The tool's chrome configuration and the house palettes (the same as Space Name To Element and Circuit Manager).</summary>
    internal static class TsUi
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "TitleBg", "#222933" }, { "BodyBg", "#3C4454" }, { "FieldBg", "#2D3441" },
            { "ToolbarBg", "#1B1F24" }, { "HeadingBg", "#323C48" }, { "CardBg", "#343C4A" },
            { "HoverBg", "#444E5E" }, { "PressBg", "#323C48" }, { "SelBg", "#3A7392" },
            { "Edge", "#515C6B" }, { "FrameEdge", "#5A6372" },
            { "Text", "#EEF0F4" }, { "Muted", "#A4AAB1" }, { "Hint", "#7B8290" },
            { "Blue", "#5AAEEB" }, { "Orange", "#E8912D" }, { "Green", "#3FA75A" },
            { "GreenHover", "#4EC06D" }, { "Red", "#D9534F" }, { "OnAccent", "#FFFFFF" }, { "Purple", "#B48EF0" }, { "Teal", "#3FC1C9" },
            { "ButtonBg", "#46505F" }, { "ButtonHover", "#55606F" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "TitleBg", "#E4E7EB" }, { "BodyBg", "#F3F4F6" }, { "FieldBg", "#FFFFFF" },
            { "ToolbarBg", "#EAECEF" }, { "HeadingBg", "#E1E5EA" }, { "CardBg", "#FFFFFF" },
            { "HoverBg", "#E3E8EE" }, { "PressBg", "#D2D9E1" }, { "SelBg", "#BFDCF4" },
            { "Edge", "#C5CAD1" }, { "FrameEdge", "#AEB4BC" },
            { "Text", "#1E2329" }, { "Muted", "#5F6670" }, { "Hint", "#8A9099" },
            { "Blue", "#1B72BE" }, { "Orange", "#B96A12" }, { "Green", "#2E8546" },
            { "GreenHover", "#379A52" }, { "Red", "#C0392B" }, { "OnAccent", "#FFFFFF" }, { "Purple", "#7A4FC4" }, { "Teal", "#17858C" },
            { "ButtonBg", "#E1E5EA" }, { "ButtonHover", "#D2D9E1" },
        };

        public const string IconResource = "RevoBIM.Resources.TransferSingle.icon.png";

        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.TransferSingle.Layouts.",
            IconResource = IconResource,
            Version = TsCore.Version,
            ThemeSetting = () =>
            {
                string s = TsSettings.Get("theme");
                return s == "dark" || s == "light" ? s : "follow";
            },
            SetThemeSetting = s => TsSettings.Set("theme", s),
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = TsLog.Write,
        };
    }

    /// <summary>A message or confirm box in the house chrome (Message.xaml). Secondary dialog: no logo easter egg.</summary>
    internal sealed class TsMessageWindow : ThemedWindow
    {
        private bool result;

        public TsMessageWindow(ThemedWindow owner, string title, string body, bool confirm, string yesText, string noText, string titleBrush)
            : base(TsUi.Config, "Message.xaml", owner)
        {
            LoadIcon(Find<Image>("msg_icon"), TsUi.IconResource);
            SetText("title_text", title);
            var titleBlock = Find<TextBlock>("title_text");
            if (titleBlock != null && titleBrush != null) titleBlock.SetResourceReference(TextBlock.ForegroundProperty, titleBrush);
            var bodyBox = Find<TextBox>("body_text");
            if (bodyBox != null) bodyBox.Text = body;
            var panel = Find<Panel>("buttons_panel");
            if (confirm) panel.Children.Add(MakeButton(noText, null, false));
            panel.Children.Add(MakeButton(yesText, "GreenBtn", true));
        }

        private int choice = -1;
        private readonly System.Windows.Controls.CheckBox allBox;

        /// <summary>
        /// A question with several answers, left to right; the last is the default (green). With allText, a tick box
        /// under the text ("Do the same for the other 3") whose state is read from <see cref="ForAll"/>.
        /// </summary>
        public TsMessageWindow(ThemedWindow owner, string title, string body, string[] answers, string allText, string titleBrush)
            : base(TsUi.Config, "Message.xaml", owner)
        {
            LoadIcon(Find<Image>("msg_icon"), TsUi.IconResource);
            SetText("title_text", title);
            var titleBlock = Find<TextBlock>("title_text");
            if (titleBlock != null && titleBrush != null) titleBlock.SetResourceReference(TextBlock.ForegroundProperty, titleBrush);
            var bodyBox = Find<TextBox>("body_text");
            if (bodyBox != null) bodyBox.Text = body;
            allBox = Find<System.Windows.Controls.CheckBox>("all_cb");
            if (allBox != null && !string.IsNullOrEmpty(allText))
            {
                allBox.Content = allText;
                allBox.Visibility = Visibility.Visible;
            }
            var panel = Find<Panel>("buttons_panel");
            for (int i = 0; i < answers.Length; i++)
            {
                int index = i;
                bool last = i == answers.Length - 1;
                var btn = new Button { Content = new TextBlock { Text = answers[i] }, Margin = new Thickness(8, 0, 0, 0), MinWidth = 90, Padding = new Thickness(12, 4, 12, 4) };
                if (last)
                {
                    btn.SetResourceReference(FrameworkElement.StyleProperty, "GreenBtn");
                    btn.IsDefault = true;
                }
                btn.Click += (s, a) =>
                {
                    choice = index;
                    result = true;
                    Win.Close();
                };
                panel.Children.Add(btn);
            }
        }

        public bool ForAll
        {
            get { return allBox != null && allBox.IsChecked == true; }
        }

        /// <summary>The answer's index, or -1 when the box was closed (Escape or the X).</summary>
        public int Ask()
        {
            Win.ShowDialog();
            return choice;
        }

        private Button MakeButton(string label, string style, bool yes)
        {
            var btn = new Button { Content = new TextBlock { Text = label }, Margin = new Thickness(8, 0, 0, 0), MinWidth = 90 };
            if (style != null) btn.SetResourceReference(FrameworkElement.StyleProperty, style);
            if (yes) btn.IsDefault = true;
            btn.Click += (s, a) =>
            {
                result = yes;
                Win.Close();
            };
            return btn;
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key != Key.Escape) return;
            result = false;
            choice = -1;
            Win.Close();
            args.Handled = true;
        }

        public bool ShowModal()
        {
            Win.ShowDialog();
            return result;
        }
    }

    /// <summary>
    /// The Collecting window shown while a source model is read: which kind of setting (n of m), how far through its
    /// elements, and a log of what each kind found. Shown modeless over the tool inside the Revit API call; it repaints
    /// by pumping the dispatcher between elements, which also lets its Cancel button be pressed. Secondary: no egg.
    /// </summary>
    internal sealed class TsProgressWindow : ThemedWindow
    {
        private readonly ProgressBar stepBar, elemBar;
        private readonly TextBlock stepText, elemText, timeText;
        private readonly TextBox logBox;
        private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        private long lastPump = -1000;
        private bool cancelled;

        public TsProgressWindow(ThemedWindow owner, string title)
            : base(TsUi.Config, "Progress.xaml", owner)
        {
            LoadIcon(Find<Image>("msg_icon"), TsUi.IconResource);
            SetText("title_text", title);
            stepBar = Find<ProgressBar>("step_bar");
            elemBar = Find<ProgressBar>("elem_bar");
            stepText = Find<TextBlock>("step_text");
            elemText = Find<TextBlock>("elem_text");
            timeText = Find<TextBlock>("time_text");
            logBox = Find<TextBox>("log_box");
            var cancel = Find<Button>("cancel_btn");
            if (cancel != null)
                cancel.Click += (s, a) =>
                {
                    cancelled = true;
                    stepText.Text = "Stopping...";
                    TsLog.Write("read: cancel asked");
                };
        }

        public bool Cancelled
        {
            get { return cancelled; }
        }

        /// <summary>A read progress wired to this window.</summary>
        public TsReadProgress Progress()
        {
            return new TsReadProgress
            {
                OnStep = Step,
                OnElements = Elements,
                OnLog = Log,
                IsCancelled = () => cancelled,
            };
        }

        public void Open()
        {
            Win.Show();
            Pump(true);
        }

        private void Step(int index, int count, string name)
        {
            stepBar.Value = count <= 0 ? 0 : (index - 1) * 100.0 / count;
            if (!cancelled) stepText.Text = "Processing Standard: " + name + " (" + index + "/" + count + ")";
            Pump(true);
        }

        private void Elements(int done, int total, int valid)
        {
            elemBar.Value = total <= 0 ? 0 : done * 100.0 / total;
            elemText.Text = total <= 0 ? " " : "Processing Elements: " + done + " of " + total + " (" + valid + " valid)";
            Pump(false);
        }

        public void Log(string line)
        {
            logBox.AppendText((logBox.Text.Length > 0 ? "\n" : "") + clock.Elapsed.TotalSeconds.ToString("0.0").PadLeft(5) + " s  " + line);
            logBox.ScrollToEnd();
            Pump(true);
        }

        /// <summary>Repaints (and takes clicks) at most every 80 ms unless forced.</summary>
        private void Pump(bool force)
        {
            long now = clock.ElapsedMilliseconds;
            if (!force && now - lastPump < 80) return;
            lastPump = now;
            try
            {
                timeText.Text = clock.Elapsed.TotalSeconds.ToString("0.0") + " s";
                Win.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (Exception)
            {
            }
        }

        public void Finish()
        {
            stepBar.Value = 100;
            try
            {
                Win.Close();
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>Pick one of several names from a list (Message.xaml with a list under the text). Secondary dialog: no egg.</summary>
    internal sealed class TsChooseWindow : ThemedWindow
    {
        private readonly ListBox list;
        private string picked;

        public TsChooseWindow(ThemedWindow owner, string title, string body, IList<string> names, string okText)
            : base(TsUi.Config, "Message.xaml", owner)
        {
            LoadIcon(Find<Image>("msg_icon"), TsUi.IconResource);
            SetText("title_text", title);
            var bodyBox = Find<TextBox>("body_text");
            if (bodyBox != null) bodyBox.Text = body;
            list = new ListBox { MaxHeight = 260, Margin = new Thickness(0, 10, 0, 0), BorderThickness = new Thickness(1) };
            list.SetResourceReference(Control.BackgroundProperty, "FieldBg");
            list.SetResourceReference(Control.ForegroundProperty, "Text");
            list.SetResourceReference(Control.BorderBrushProperty, "Edge");
            foreach (string n in names) list.Items.Add(new ListBoxItem { Content = n, Padding = new Thickness(6, 3, 6, 3) });
            list.SelectedIndex = 0;
            var host = bodyBox == null ? null : bodyBox.Parent as Panel;
            if (host != null) host.Children.Insert(host.Children.IndexOf(bodyBox) + 1, list);

            var panel = Find<Panel>("buttons_panel");
            var cancel = new Button { Content = new TextBlock { Text = "Cancel" }, Margin = new Thickness(8, 0, 0, 0), MinWidth = 90 };
            cancel.Click += (s, a) => Win.Close();
            var ok = new Button { Content = new TextBlock { Text = okText }, Margin = new Thickness(8, 0, 0, 0), MinWidth = 90, IsDefault = true };
            ok.SetResourceReference(FrameworkElement.StyleProperty, "GreenBtn");
            ok.Click += (s, a) => Take();
            list.MouseDoubleClick += (s, a) => Take();
            panel.Children.Add(cancel);
            panel.Children.Add(ok);
        }

        private void Take()
        {
            var item = list.SelectedItem as ListBoxItem;
            if (item == null) return;
            picked = item.Content as string;
            Win.Close();
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key != Key.Escape) return;
            picked = null;
            Win.Close();
            args.Handled = true;
        }

        /// <summary>The chosen name, or null when the box was closed or cancelled.</summary>
        public string Ask()
        {
            Win.ShowDialog();
            return picked;
        }
    }

    internal static class TsDialogs
    {
        public static void Alert(ThemedWindow owner, string title, string body, string titleBrush = null)
        {
            new TsMessageWindow(owner, title, body, false, "OK", null, titleBrush).ShowModal();
        }

        public static bool Confirm(ThemedWindow owner, string title, string body, string yesText, string noText)
        {
            return new TsMessageWindow(owner, title, body, true, yesText, noText, null).ShowModal();
        }

        /// <summary>Revit's own dialog, for when the themed one cannot be shown.</summary>
        public static bool RevitConfirm(string body)
        {
            try
            {
                var dialog = new Autodesk.Revit.UI.TaskDialog("RevoBIM - Transfer Single")
                {
                    MainInstruction = "Run the transfer?",
                    MainContent = body,
                    CommonButtons = Autodesk.Revit.UI.TaskDialogCommonButtons.Yes | Autodesk.Revit.UI.TaskDialogCommonButtons.No,
                };
                return dialog.Show() == Autodesk.Revit.UI.TaskDialogResult.Yes;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
