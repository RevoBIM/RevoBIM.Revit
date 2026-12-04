using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RevoBIM.Helpers;
using RevoBIM.Tools.TableGen;

using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.TableGen
{
    /// <summary>The tool's chrome configuration and the house palettes (the same as Transfer Single and Circuit Manager).</summary>
    internal static class TgUi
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
            { "ToolbarBg", "#EAECEF" }, { "HeadingBg", "#E1E5EA" }, { "CardBg", "#F7F8FA" },
            { "HoverBg", "#E3E8EE" }, { "PressBg", "#D2D9E1" }, { "SelBg", "#BFDCF4" },
            { "Edge", "#C5CAD1" }, { "FrameEdge", "#AEB4BC" },
            { "Text", "#1E2329" }, { "Muted", "#5F6670" }, { "Hint", "#8A9099" },
            { "Blue", "#1B72BE" }, { "Orange", "#B96A12" }, { "Green", "#2E8546" },
            { "GreenHover", "#379A52" }, { "Red", "#C0392B" }, { "OnAccent", "#FFFFFF" }, { "Purple", "#7A4FC4" }, { "Teal", "#17858C" },
            { "ButtonBg", "#E1E5EA" }, { "ButtonHover", "#D2D9E1" },
        };

        public const string IconResource = "RevoBIM.Resources.TableGen.icon.png";

        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.TableGen.Layouts.",
            IconResource = IconResource,
            Version = TgCore.Version,
            ThemeSetting = () =>
            {
                string s = TgSettings.Get("theme");
                return s == "dark" || s == "light" ? s : "follow";
            },
            SetThemeSetting = s => TgSettings.Set("theme", s),
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = TgLog.Write,
        };

        /// <summary>A palette colour as a frozen brush, for the few things built in code outside a themed window.</summary>
        public static SolidColorBrush Brush(string key, string resolved)
        {
            Dictionary<string, string> pal = resolved == "light" ? Light : Dark;
            string hex;
            if (!pal.TryGetValue(key, out hex)) hex = "#808080";
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>A message or confirm box in the house chrome (Message.xaml). Secondary dialog: no logo easter egg.</summary>
    internal sealed class TgMessageWindow : ThemedWindow
    {
        private bool result;

        public TgMessageWindow(ThemedWindow owner, string title, string body, bool confirm, string yesText, string noText, string titleBrush)
            : base(TgUi.Config, "Message.xaml", owner)
        {
            LoadIcon(Find<Image>("msg_icon"), TgUi.IconResource);
            SetText("title_text", title);
            var titleBlock = Find<TextBlock>("title_text");
            if (titleBlock != null && titleBrush != null) titleBlock.SetResourceReference(TextBlock.ForegroundProperty, titleBrush);
            var bodyBox = Find<TextBox>("body_text");
            if (bodyBox != null) bodyBox.Text = body;
            var panel = Find<Panel>("buttons_panel");
            if (confirm) panel.Children.Add(MakeButton(noText, null, false));
            panel.Children.Add(MakeButton(yesText, "GreenBtn", true));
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
            Win.Close();
            args.Handled = true;
        }

        public bool ShowModal()
        {
            Win.ShowDialog();
            return result;
        }
    }

    internal static class TgDialogs
    {
        public static void Alert(ThemedWindow owner, string title, string body, string titleBrush = null)
        {
            new TgMessageWindow(owner, title, body, false, "OK", null, titleBrush).ShowModal();
        }

        public static bool Confirm(ThemedWindow owner, string title, string body, string yesText, string noText)
        {
            return new TgMessageWindow(owner, title, body, true, yesText, noText, null).ShowModal();
        }
    }

    /// <summary>
    /// The notice shown after a sync on open: a small card at the bottom right of Revit's screen that takes no focus,
    /// closes itself after a few seconds and closes at once when clicked. Built in code; it is not a tool window and has
    /// no logo. Called on Revit's main thread.
    /// </summary>
    internal static class TgToast
    {
        private static Window live;

        public static void Show(string title, List<string> lines, bool problem)
        {
            try
            {
                if (live != null)
                {
                    try
                    {
                        live.Close();
                    }
                    catch (Exception)
                    {
                    }
                    live = null;
                }
                string theme = TgUi.Config.Resolved();
                var stack = new StackPanel { Margin = new Thickness(14, 11, 16, 12) };

                var head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(new TextBlock { Text = "RevoBIM", FontWeight = FontWeights.Bold, FontSize = 13, Foreground = TgUi.Brush("Blue", theme) });
                head.Children.Add(new TextBlock
                {
                    Text = "Table Gen", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(7, 1, 0, 0),
                    Foreground = TgUi.Brush("Orange", theme),
                });
                stack.Children.Add(head);
                stack.Children.Add(new TextBlock
                {
                    Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 2), TextWrapping = TextWrapping.Wrap,
                    Foreground = TgUi.Brush(problem ? "Orange" : "Text", theme),
                });
                foreach (string line in lines ?? new List<string>())
                    stack.Children.Add(new TextBlock
                    {
                        Text = line, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = TgUi.Brush(line.StartsWith("Not updated", StringComparison.Ordinal) ? "Orange" : "Muted", theme),
                    });
                stack.Children.Add(new TextBlock
                {
                    Text = "Click to dismiss", FontSize = 10.5, Margin = new Thickness(0, 7, 0, 0), Foreground = TgUi.Brush("Hint", theme),
                });

                var card = new Border
                {
                    CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2), Child = stack, Cursor = Cursors.Hand,
                    Background = TgUi.Brush("TitleBg", theme), BorderBrush = TgUi.Brush(problem ? "Orange" : "Green", theme),
                };
                var win = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false, ShowActivated = false, Focusable = false, Topmost = false, SizeToContent = SizeToContent.Height,
                    Width = 380, Content = card, FontFamily = new FontFamily("Segoe UI"), UseLayoutRounding = true,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, Title = "RevoBIM - Table Gen",
                };
                try
                {
                    new WindowInteropHelper(win).Owner = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                }
                catch (Exception)
                {
                }

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(problem ? 14 : 8) };
                Action close = () =>
                {
                    timer.Stop();
                    try
                    {
                        win.Close();
                    }
                    catch (Exception)
                    {
                    }
                };
                timer.Tick += (s, a) => close();
                card.MouseLeftButtonUp += (s, a) => close();
                win.Closed += (s, a) =>
                {
                    timer.Stop();
                    if (ReferenceEquals(live, win)) live = null;
                };
                win.Loaded += (s, a) =>
                {
                    // bottom right of the screen Revit is on, clear of the status bar
                    try
                    {
                        IntPtr revit = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                        System.Drawing.Rectangle area = System.Windows.Forms.Screen.FromHandle(revit).WorkingArea;
                        double sx = 1.0, sy = 1.0;
                        PresentationSource src = PresentationSource.FromVisual(win);
                        if (src != null && src.CompositionTarget != null)
                        {
                            Matrix m = src.CompositionTarget.TransformToDevice;
                            if (m.M11 != 0) sx = m.M11;
                            if (m.M22 != 0) sy = m.M22;
                        }
                        win.Left = area.Right / sx - win.ActualWidth - 18;
                        win.Top = area.Bottom / sy - win.ActualHeight - 46;
                    }
                    catch (Exception)
                    {
                        Rect wa = SystemParameters.WorkArea;
                        win.Left = wa.Right - win.ActualWidth - 18;
                        win.Top = wa.Bottom - win.ActualHeight - 46;
                    }
                };
                live = win;
                win.Show();
                timer.Start();
            }
            catch (Exception err)
            {
                TgLog.Write("toast: failed: " + err.Message);
            }
        }
    }
}
