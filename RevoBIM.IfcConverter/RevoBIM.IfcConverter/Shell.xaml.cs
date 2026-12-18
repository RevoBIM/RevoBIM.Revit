using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using RevoBIM.Helpers;
using RevoBIM.UI.ModelCleanup;

namespace RevoBIM.IfcConverter
{
    /// <summary>The frame, header, theme and buttons of every RevoBIM tool window, put round a window's own content.</summary>
    public partial class Shell : UserControl
    {
        private static readonly List<Shell> Open = new List<Shell>();
        private static IDisposable watch;
        private Window window;

        private static string Own { get { return typeof(Shell).Assembly.GetName().Name; } }

        private Shell() { InitializeComponent(); }

        /// <param name="main">The tool's main window: it has the theme chip, the version and the logo easter egg.</param>
        /// <param name="grows">A window worth having full screen.</param>
        /// <param name="settings">Opens the tool's settings: given, the header has a Settings button (a cog) that calls it.</param>
        internal static void Dress(Window window, string title, bool main, bool grows = false, Action settings = null, string settingsTip = null)
        {
            var shell = new Shell { window = window };
            var content = (UIElement)window.Content;
            window.Content = null;
            shell.Body.Content = content;
            window.Content = shell;
            window.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/" + Own + ";component/shared/theme.xaml", UriKind.Relative) });
            window.UseLayoutRounding = true;
            WindowChrome.SetWindowChrome(window, new WindowChrome { CaptionHeight = 58, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });

            shell.ToolTitleText.Text = title;
            shell.VersionText.Text = "v" + typeof(Shell).Assembly.GetName().Version.ToString(3);
            shell.HeaderIcon.Source = new BitmapImage(new Uri("pack://application:,,,/" + Own + ";component/shared/icon.png"));
            if (!main) shell.ThemeChip.Visibility = shell.ShrinkButton.Visibility = shell.FullScreenButton.Visibility = Visibility.Collapsed;
            if (grows) shell.FullScreenButton.Visibility = Visibility.Visible;
            if (window.ResizeMode == ResizeMode.NoResize) shell.FullScreenButton.Visibility = Visibility.Collapsed;

            if (settings != null)
            {
                shell.SettingsButton.Visibility = Visibility.Visible;
                if (settingsTip != null) shell.SettingsButton.ToolTip = settingsTip;
                shell.SettingsButton.Click += (s, e) => settings();
            }
            shell.CloseButton.Click += (s, e) => window.Close();
            shell.ShrinkButton.Click += (s, e) => window.WindowState = WindowState.Minimized;
            shell.FullScreenButton.Click += (s, e) => shell.Grow();
            shell.ThemeChip.Click += (s, e) =>
            {
                string mode = Settings.Get("theme", "auto");
                Settings.Set("theme", mode == "auto" ? "dark" : mode == "dark" ? "light" : "auto");
                PaintAll();
            };
            window.PreviewKeyDown += (s, e) => { if ((main || grows) && e.Key == Key.F11) { shell.Grow(); e.Handled = true; } };
            // Windows sizes a maximised window past the edges of the screen by its border.
            window.StateChanged += (s, e) => shell.RootBorder.Margin = new Thickness(window.WindowState == WindowState.Maximized ? 7 : 0);
            if (main)
            {
                var clicks = new SlowClickCounter();
                shell.LogoText.PreviewMouseLeftButtonDown += (s, e) => { if (clicks.Click(e.Timestamp)) { e.Handled = true; shell.Arcade(); } };
                if (watch == null) watch = SystemTheme.Watch(PaintAll);
            }
            Open.Add(shell);
            window.Closed += (s, e) => Open.Remove(shell);
            shell.Paint();
        }

        /// <summary>The theme just now, and a call each time it changes.</summary>
        internal static bool IsLight { get { return Resolved() == "light"; } }
        internal static event Action Painted;

        private static string Resolved()
        {
            string mode = Settings.Get("theme", "auto");
            return mode == "auto" ? SystemTheme.Name() ?? "dark" : mode;
        }

        private static void PaintAll() { foreach (Shell shell in Open.ToList()) shell.Paint(); Painted?.Invoke(); }

        private void Paint()
        {
            string resolved = Resolved(), name = resolved == "light" ? "Light" : "Dark";
            foreach (var pair in resolved == "light" ? McuTheme.Light : McuTheme.Dark)
            {
                var brush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(pair.Value));
                brush.Freeze();
                window.Resources[pair.Key] = brush;
            }
            ThemeChipText.Text = Settings.Get("theme", "auto") == "auto" ? "Auto " + name : name;
        }

        private void Grow() { window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }

        // Three slow clicks on the logo, as on every RevoBIM tool. The arcade is a program of its own that the installer puts here.
        private void Arcade()
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "ArcadeApp", "RevoBIM.Arcade.exe");
            try
            {
                if (!File.Exists(exe)) return;
                var corner = window.PointToScreen(new Point(0, 0));
                var far = window.PointToScreen(new Point(window.ActualWidth, window.ActualHeight));
                Process.Start(new ProcessStartInfo(exe, string.Format("--theme {0} --owner-x {1:0} --owner-y {2:0} --owner-w {3:0} --owner-h {4:0}", Resolved(),
                    corner.X, corner.Y, far.X - corner.X, far.Y - corner.Y)) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
            }
            catch (Exception) { }
        }
    }

    /// <summary>A question or a message in the app's own theme.</summary>
    internal static class Prompt
    {
        /// <summary>True for yes. With no second button, a plain message.</summary>
        internal static bool Ask(Window owner, string heading, string text, string yes, string no = null)
        {
            bool answer = false;
            Window window = Make(heading, text, yes, no, () => answer = true);
            window.Owner = owner;
            window.ShowDialog();
            return answer;
        }

        internal static Window Make(string heading, string text, string yes, string no, Action accepted, string other = null, Action otherwise = null)
        {
            var window = new Window { Title = "RevoBIM " + Settings.Title, Width = 520, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                                      WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), FontSize = 12.5 };
            var title = new TextBlock { Text = heading, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            if (no != null)
            {
                var refuse = new Button { Content = no, IsCancel = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
                refuse.SetResourceReference(FrameworkElement.StyleProperty, "BaseButton");
                buttons.Children.Add(refuse);
            }
            if (other != null)
            {
                var second = new Button { Content = other, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
                second.SetResourceReference(FrameworkElement.StyleProperty, "BaseButton");
                second.Click += (s, e) => { otherwise(); window.Close(); };
                buttons.Children.Add(second);
            }
            var accept = new Button { Content = yes, IsDefault = true, IsCancel = no == null, MinWidth = 90 };
            accept.SetResourceReference(FrameworkElement.StyleProperty, "GreenButton");
            accept.Click += (s, e) => { accepted(); window.Close(); };
            buttons.Children.Add(accept);
            var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
            panel.Children.Add(title);
            panel.Children.Add(body);
            panel.Children.Add(buttons);
            window.Content = panel;
            Shell.Dress(window, Settings.Title, false);
            return window;
        }
    }
}
