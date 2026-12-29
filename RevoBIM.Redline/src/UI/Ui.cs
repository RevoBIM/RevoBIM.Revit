using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using RevoBIM.Helpers;
using RevoBIM.Redline.Core;
using IoPath = System.IO.Path;

namespace RevoBIM.Redline.UI
{
    /// <summary>Loads the embedded XAML files and makes the small parts built in code.</summary>
    static class Ui
    {
        public static T Load<T>(string file) where T : class
        {
            using var s = typeof(Ui).Assembly.GetManifestResourceStream(file) ?? throw new FileNotFoundException("Missing layout: " + file);
            return (T)XamlReader.Load(s);
        }

        public static T Get<T>(this FrameworkElement root, string name) where T : class => root.FindName(name) as T ?? throw new InvalidOperationException($"Layout has no {typeof(T).Name} called {name}");

        public static ImageSource Logo()
        {
            using var s = typeof(Ui).Assembly.GetManifestResourceStream("icon.png") ?? throw new FileNotFoundException("Missing icon");
            return BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }

        public static System.Windows.Shapes.Path Glyph(string data, string? brush = null)
        {
            var p = new System.Windows.Shapes.Path { Data = Geometry.Parse(data) }; p.SetResourceReference(FrameworkElement.StyleProperty, "GlyphStyle");
            if (brush != null) p.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, brush);
            return p;
        }

        public static TextBlock Text(string text, string brush = "TextFill", double size = 13)
        {
            var t = new TextBlock { Text = text, FontSize = size, VerticalAlignment = VerticalAlignment.Center }; t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }

        /// <summary>An icon with a word beside it. Put changes the word.</summary>
        public static StackPanel Face(string icon, string text)
        {
            var g = Glyph(icon); g.HorizontalAlignment = HorizontalAlignment.Center; g.VerticalAlignment = VerticalAlignment.Center; var p = new StackPanel { Orientation = Orientation.Horizontal, Children = { new Grid { Width = 16, Height = 16, Children = { g } } } };
            if (text != "") p.Children.Add(new TextBlock { Text = text, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }); return p;
        }
        public static TextBlock Word(this ContentControl b) => (TextBlock)((StackPanel)b.Content).Children[1];

        /// <summary>The note over a button: its name, its keys on the right, and what it does.</summary>
        public static StackPanel TipFor(string name, string keys, string words)
        {
            var top = new DockPanel(); if (keys != "") { var k = Text(keys, "BlueFill", 12.5); k.FontWeight = FontWeights.SemiBold; k.Margin = new Thickness(20, 0, 0, 0); DockPanel.SetDock(k, Dock.Right); top.Children.Add(k); }
            var n = Text(name); n.FontWeight = FontWeights.SemiBold; top.Children.Add(n); var w = Text(words, "TextFill", 12); w.TextWrapping = TextWrapping.Wrap; w.MaxWidth = 300; w.HorizontalAlignment = HorizontalAlignment.Left; w.Margin = new Thickness(0, 4, 0, 1); return new StackPanel { Children = { top, w } };
        }

        public static Button Button(object? content, string style, Action click, string? tip = null)
        {
            var b = new Button { Content = content, ToolTip = tip }; b.SetResourceReference(FrameworkElement.StyleProperty, style); b.Click += (s, e) => click();
            return b;
        }
    }

    /// <summary>The Revit-dark and light palettes of SPEC.md section 6, written onto the application so open windows follow.</summary>
    static class Theme
    {
        internal static readonly (string Key, string Dark, string Light)[] Palette =
        [
            ("BarFill", "#222933", "#DCE1E8"), ("WindowFill", "#3C4454", "#E8ECF1"), ("CardFill", "#343C4A", "#F4F6F9"), ("FieldFill", "#2D3441", "#FFFFFF"),
            ("StripFill", "#1B1F24", "#CDD4DD"), ("ButtonFill", "#323C48", "#E0E5EB"), ("SelectFill", "#3A7392", "#CFE2F6"), ("EdgeFill", "#515C6B", "#C3CBD6"), ("FrameFill", "#515C6B", "#A9B3C0"),
            ("TextFill", "#EEF0F4", "#1C2330"), ("MutedFill", "#AEB4BB", "#4F5968"), ("BlueFill", "#5AAEEB", "#1B72BE"), ("OrangeFill", "#E8912D", "#B96A12"),
            ("GreenFill", "#3FA75A", "#2E8546"), ("RedFill", "#D9534F", "#B5342A"), ("OnAccentFill", "#0E2233", "#FFFFFF"),
            ("HoverFill", "#20FFFFFF", "#14000000"), ("ScrollFill", "#66717F", "#A9B3C0"),
            ("DeskFill", "#2D3441", "#B7C0CC"), // round the page
            ("FoundFill", "#66E8912D", "#66E8912D"), ("FoundNowFill", "#99E8912D", "#99E8912D"), // over the page, whose colour is not the theme's
        ];

        public static bool Dark { get; private set; }
        public static event Action? Changed;
        static string _mode = "follow";

        public static void Start(string mode)
        {
            Application.Current.Resources.MergedDictionaries.Add(Ui.Load<ResourceDictionary>("Theme.xaml"));
            Apply(mode); SystemTheme.Watch(() => { if (_mode == "follow") Apply(_mode); });
        }

        public static void Apply(string mode)
        {
            _mode = mode; Dark = mode == "dark" || mode != "light" && SystemTheme.IsDark() != false;
            foreach (var (key, dark, light) in Palette) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Dark ? dark : light)); b.Freeze(); Application.Current.Resources[key] = b; }
            Changed?.Invoke();
        }

        public static string Next(string mode) => mode == "follow" ? "dark" : mode == "dark" ? "light" : "follow";
        public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
    }

    /// <summary>The frame every window has: logo, theme chip, version, shrink, full screen, close.</summary>
    sealed class Chrome
    {
        const string Down = "M1,1 L6,6 L11,1 M1,11 H11", Up = "M1,10 L6,5 L11,10 M1,0 H11", Square = "M0,0 H10 V10 H0 Z", Cross = "M0,0 L10,10 M10,0 L0,10";
        readonly Window _window; readonly Border _header; readonly StackPanel _right; readonly Button _shrink; readonly Chrome? _owner;
        readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        Rect _open, _before; double _from, _to, _minHeight; long _start; bool _full, _sliding; ResizeMode _resize; SizeToContent _size;
        public bool Parked { get; private set; }
        /// <summary>Where the window is when it is neither shrunk nor full screen.</summary>
        public Rect Normal => _full ? _before : Parked || _sliding ? _open : Now;
        Rect Now => new(_window.Left, _window.Top, _window.ActualWidth, _window.ActualHeight);

        /// <param name="owner">For a window over another. It keeps its size, and takes the one below down with it.</param>
        public Chrome(Window window, Settings settings, Chrome? owner = null)
        {
            _owner = owner; if (owner != null) window.ResizeMode = ResizeMode.NoResize; _window = window; _header = window.Get<Border>("Header"); _right = window.Get<StackPanel>("HeaderRight");
            window.WindowStyle = WindowStyle.None; window.FontFamily = new FontFamily("Segoe UI"); window.UseLayoutRounding = true; window.Icon = Ui.Logo(); window.Get<Image>("Logo").Source = window.Icon;
            TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
            System.Windows.Shell.WindowChrome.SetWindowChrome(window, new System.Windows.Shell.WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(owner == null ? 6 : 0), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
            window.SourceInitialized += (s, e) => { var round = 2; _ = DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 33, ref round, 4); }; // Windows 11 rounds the corners; Windows 10 says no and keeps them square

            Button theme = null!; void Name() => theme.Content = settings["theme"] switch { "dark" => "Dark", "light" => "Light", _ => "Auto" };
            theme = Ui.Button(null, "QuietStyle", () => { settings["theme"] = Theme.Next(settings["theme"]); settings.Save(); Theme.Apply(settings["theme"]); }, "Auto follows Windows. Click for Dark, then Light."); theme.MinWidth = 52; Name(); Theme.Changed += Name;
            var version = Ui.Text("v" + AppInfo.Version, "MutedFill", 11); version.Margin = new Thickness(8, 0, 8, 0);
            _shrink = Ui.Button(Ui.Glyph(Down), "ChromeStyle", Toggle, "Shrink to the taskbar (Ctrl+Shift+H)");
            var close = Ui.Button(Ui.Glyph(Cross), "ChromeStyle", window.Close, "Close");
            close.MouseEnter += (s, e) => close.SetResourceReference(Control.BackgroundProperty, "RedFill"); close.MouseLeave += (s, e) => close.Background = Brushes.Transparent;
            foreach (var x in new UIElement[] { theme, version, _shrink }) _right.Children.Add(x); if (owner == null) _right.Children.Add(Ui.Button(Ui.Glyph(Square), "ChromeStyle", FullScreen, "Full screen (F11)")); _right.Children.Add(close);
            window.Closed += (s, e) => { Theme.Changed -= Name; _timer.Stop(); };

            _header.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { if (Parked) Toggle(); else FullScreen(); return; }
                if (!_sliding) try { window.DragMove(); } catch (InvalidOperationException) { } // the button was already up
            };
            window.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.H && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { Toggle(); e.Handled = true; }
                else if (Parked) { if (e.Key is Key.Escape or Key.Enter or Key.F11) Toggle(); e.Handled = true; }
                else if (e.Key == Key.F11) { FullScreen(); e.Handled = true; }
            };
            _timer.Tick += (s, e) => Tick();

            if (owner != null) return; // the logo of a window over another does nothing
            // The house easter egg: three slow clicks on RevoBIM.
            var clicks = new SlowClickCounter(); window.Get<FrameworkElement>("LogoText").PreviewMouseLeftButtonDown += (s, e) => { if (clicks.Click(e.Timestamp)) { e.Handled = true; Arcade(); } };
        }

        void Arcade()
        {
            try
            {
                var exe = IoPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "ArcadeApp", "RevoBIM.Arcade.exe"); if (!File.Exists(exe)) return;
                Point a = _window.PointToScreen(new Point(0, 0)), b = _window.PointToScreen(new Point(_window.ActualWidth, _window.ActualHeight));
                Process.Start(new ProcessStartInfo(exe, $"--theme {(Theme.Dark ? "dark" : "light")} --owner-x {a.X:0} --owner-y {a.Y:0} --owner-w {b.X - a.X:0} --owner-h {b.Y - a.Y:0}") { UseShellExecute = false, WorkingDirectory = IoPath.GetDirectoryName(exe) });
            }
            catch (Exception ex) { Log.Error("arcade", ex); }
        }

        public void FullScreen()
        {
            if (Parked || _sliding || _owner != null) return;
            var to = _before; if (!_full) { _before = Now; to = WorkArea(_window); }
            _full = !_full; _window.Left = to.Left; _window.Top = to.Top; _window.Width = to.Width; _window.Height = to.Height;
        }

        /// <summary>The window keeps its height while it slides and is cut to the bar once down, so nothing is laid out again on the way.</summary>
        public void Toggle()
        {
            if (_sliding) return; if (_owner is { _sliding: false } o && o.Parked == Parked) o.Toggle();
            var area = WorkArea(_window); _from = _window.Top;
            if (!Parked) { _open = Now; _minHeight = _window.MinHeight; _resize = _window.ResizeMode; _size = _window.SizeToContent; _window.SizeToContent = SizeToContent.Manual; _window.ResizeMode = ResizeMode.NoResize; _to = Drawer.Shut(area, _header.ActualHeight); }
            else { var at = Drawer.Open(area, _open, _window.Left); _open.Location = at; _window.Left = at.X; _window.Height = _open.Height; _to = at.Y; }
            _sliding = true; _start = Stopwatch.GetTimestamp(); _timer.Start();
        }

        void Tick()
        {
            var t = Math.Min(1, Stopwatch.GetElapsedTime(_start).TotalSeconds / 0.28); _window.Top = _from + (_to - _from) * (1 - Math.Pow(1 - t, 3)); if (t < 1) return;
            _timer.Stop(); _sliding = false; Parked = !Parked; _window.Top = _to;
            if (Parked) { _window.MinHeight = 0; _window.Height = _header.ActualHeight; } else { _window.MinHeight = _minHeight; _window.ResizeMode = _resize; _window.SizeToContent = _size; }
            _window.Topmost = Parked; _shrink.Content = Parked ? Ui.Glyph(Up, "GreenFill") : Ui.Glyph(Down); _shrink.ToolTip = Parked ? "Open again" : "Shrink to the taskbar (Ctrl+Shift+H)";
            foreach (UIElement c in _right.Children) if (c != _shrink) c.Visibility = Parked ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---- the working area of the window's own screen, in WPF units ----
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public int Flags; }
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, int flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO info);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int what, ref int value, int size);

        static Rect WorkArea(Window w)
        {
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            if (PresentationSource.FromVisual(w) is not { CompositionTarget: { } target } || !GetMonitorInfo(MonitorFromWindow(new WindowInteropHelper(w).Handle, 2), ref info)) return SystemParameters.WorkArea;
            var m = target.TransformFromDevice; return new Rect(m.Transform(new Point(info.Work.L, info.Work.T)), m.Transform(new Point(info.Work.R, info.Work.B)));
        }
    }
}
