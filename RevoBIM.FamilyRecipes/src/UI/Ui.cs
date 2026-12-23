using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using RevoBIM.FamilyRecipes.Core;

namespace RevoBIM.FamilyRecipes.UI
{
    /// <summary>Loads the embedded XAML files. Named elements are fetched with FindName by the class that owns them.</summary>
    static class Ui
    {
        public static T Load<T>(string file) where T : class
        {
            using (var s = typeof(Ui).Assembly.GetManifestResourceStream(file))
            {
                if (s == null) throw new FileNotFoundException("Missing layout: " + file);
                return (T)XamlReader.Load(s);
            }
        }

        public static T Get<T>(this FrameworkElement root, string name) where T : class
        {
            var found = root.FindName(name) as T;
            if (found == null) throw new InvalidOperationException("Layout has no " + typeof(T).Name + " called " + name);
            return found;
        }

        public static ImageSource Logo()
        {
            using (var s = typeof(Ui).Assembly.GetManifestResourceStream("icon.png"))
                return BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }

        public static System.Windows.Shapes.Path Glyph(string data, string brush = null)
        {
            var p = new System.Windows.Shapes.Path { Data = Geometry.Parse(data) };
            p.SetResourceReference(FrameworkElement.StyleProperty, "GlyphStyle");
            if (brush != null) p.SetResourceReference(Shape.StrokeProperty, brush);
            return p;
        }

        public static TextBlock Text(string text, string brush = "TextFill", double size = 13)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }

        public static Button Button(object content, string style, RoutedEventHandler click, string tip = null)
        {
            var b = new Button { Content = content, ToolTip = tip };
            b.SetResourceReference(FrameworkElement.StyleProperty, style);
            if (click != null) b.Click += click;
            return b;
        }

        public static void Fire(this System.Threading.Tasks.Task task, string what)
        {
            task.ContinueWith(t => Log.Error(what, t.Exception), System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    /// <summary>House dark and light palettes, written straight onto the application so open windows follow.</summary>
    static class Theme
    {
        //                                  key              dark       light
        static readonly string[,] Palette = {
            { "WindowFill",   "#232326", "#F3F4F6" }, { "CardFill",     "#2B2B2E", "#FFFFFF" }, { "FieldFill",  "#1C1C1F", "#F7F8FA" },
            { "BarFill",      "#1C1C1F", "#E4E7EC" }, { "EdgeFill",     "#3E3E42", "#CDD2DA" }, { "FrameFill",  "#4A4A50", "#A9B0BB" },
            { "TextFill",     "#E4E4E4", "#1F2328" }, { "MutedFill",    "#A2A2A7", "#5B636E" }, { "BlueFill",   "#4FA3E3", "#1B72BE" },
            { "OrangeFill",   "#E8912D", "#B96A12" }, { "GreenFill",    "#4EB56A", "#2E8546" }, { "RedFill",    "#EE6F6B", "#BE3530" },
            { "OnAccentFill", "#10151B", "#FFFFFF" }, { "ButtonFill",   "#37373B", "#FFFFFF" }, { "HoverFill",  "#20FFFFFF", "#14000000" },
            { "SelectFill",   "#2B5473", "#CFE4F7" }, { "ScrollFill",   "#5A5A60", "#B4BAC4" }, { "PaperFill",  "#F4F4F4", "#E9ECF0" },
            { "MechanicalFill", "#6DB4EE", "#1B72BE" }, { "PlumbingFill", "#CDA274", "#8A5A2E" }, { "ElectricalFill", "#71C98A", "#2E8546" }, { "OtherFill", "#BC9BE2", "#7A4BA8" },
            // The Family Catalogue's discipline colours (FcTheme.cs: bBlue is CatalogueBlueFill, and so on).
            { "CatalogueTextFill", "#EEF0F4", "#1E2530" }, { "CatalogueMutedFill", "#A4AAB1", "#66707D" }, { "CatalogueBlueFill", "#5AAEEB", "#1F7FC9" }, { "CatalogueOrangeFill", "#E8912D", "#C9740F" },
            { "CatalogueYellowFill", "#E3B341", "#B8860B" }, { "CataloguePurpleFill", "#A78BFA", "#7C5CD6" }, { "CatalogueRedFill", "#D9534F", "#C9403C" }, { "CatalogueGreenFill", "#3FA75A", "#2F8F4A" }, { "CatalogueTealFill", "#2CC5B5", "#0F9C8E" },
            { "SheetFill",    "#1C1C1F", "#FFFFFF" }, { "InkFill",      "#F2F2F2", "#000000" }, { "GridFill",    "#2C2C31", "#E9ECF1" }, { "GridStrongFill", "#3A3A41", "#CFD5DE" }
        };

        public static bool Dark { get; private set; }
        public static event Action Changed;

        public static void Start(Settings settings)
        {
            Application.Current.Resources.MergedDictionaries.Add(Ui.Load<ResourceDictionary>("Theme.xaml"));
            Apply(settings["theme"]);
        }

        public static void Apply(string mode)
        {
            Dark = mode == "dark" || (mode != "light" && WindowsIsDark());
            for (var i = 0; i < Palette.GetLength(0); i++)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Palette[i, Dark ? 1 : 2]));
                b.Freeze();
                Application.Current.Resources[Palette[i, 0]] = b;
            }
            if (Changed != null) Changed();
        }

        public static string Next(string mode) { return mode == "auto" ? "dark" : mode == "dark" ? "light" : "auto"; }

        /// <summary>The app runs outside Revit, so Auto follows Windows rather than Revit's canvas.</summary>
        static bool WindowsIsDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return !(v is int) || (int)v == 0;
                }
            }
            catch { return true; }
        }
    }

    /// <summary>Borderless frame, header buttons, full screen by bounds, and the shrink-to-taskbar drawer.</summary>
    sealed class Chrome
    {
        readonly Window _window; readonly Border _header; readonly StackPanel _right; readonly Button _shrink, _full;
        readonly DispatcherTimer _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        Rect _open, _before; double _from, _to, _minHeight; DateTime _start; bool _fullScreen, _sliding; ResizeMode _resize; SizeToContent _size;
        public bool Parked { get; private set; }

        const string Down = "M1,1 L6,6 L11,1 M1,11 H11", Up = "M1,10 L6,5 L11,10 M1,0 H11", Square = "M0,0 H10 V10 H0 Z", Close = "M0,0 L10,10 M10,0 L0,10";

        public Chrome(Window window, Border header, StackPanel right, Settings settings, bool resizable)
        {
            _window = window; _header = header; _right = right;
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize;
            window.FontFamily = new FontFamily("Segoe UI");
            window.UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
            window.SetResourceReference(Control.BackgroundProperty, "WindowFill");
            window.Icon = Ui.Logo();
            System.Windows.Shell.WindowChrome.SetWindowChrome(window, new System.Windows.Shell.WindowChrome
            { CaptionHeight = 0, ResizeBorderThickness = new Thickness(resizable ? 6 : 0), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });

            var theme = Ui.Button(null, "QuietStyle", null, "Auto follows Windows. Click for Dark, then Light.");
            Action name = () => { var m = settings["theme"]; theme.Content = m == "dark" ? "Dark" : m == "light" ? "Light" : "Auto"; };
            name();
            theme.MinWidth = 52;
            theme.Click += (s, e) => { settings["theme"] = Theme.Next(settings["theme"]); settings.Save(); Theme.Apply(settings["theme"]); };
            Theme.Changed += name;
            window.Closed += (s, e) => { Theme.Changed -= name; _timer.Stop(); };
            var version = Ui.Text("v" + AppInfo.Version, "MutedFill", 11);
            version.Margin = new Thickness(8, 0, 8, 0);
            _shrink = Ui.Button(Ui.Glyph(Down), "ChromeStyle", (s, e) => Toggle(), "Shrink to the taskbar (Ctrl+Shift+H)");
            _full = Ui.Button(Ui.Glyph(Square), "ChromeStyle", (s, e) => FullScreen(), "Full screen (F11)");
            var close = Ui.Button(Ui.Glyph(Close), "ChromeStyle", (s, e) => window.Close(), "Close");
            foreach (var x in new UIElement[] { theme, version, _shrink }) right.Children.Add(x);
            if (resizable) right.Children.Add(_full);
            right.Children.Add(close);

            header.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { if (Parked) Toggle(); else if (resizable) FullScreen(); return; }
                if (_sliding) return;
                try { window.DragMove(); } catch (InvalidOperationException) { }
            };
            window.PreviewKeyDown += (s, e) =>
            {
                var mods = System.Windows.Input.Keyboard.Modifiers;
                if (e.Key == System.Windows.Input.Key.H && mods == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift)) { Toggle(); e.Handled = true; }
                else if (Parked) { if (e.Key == System.Windows.Input.Key.Escape || e.Key == System.Windows.Input.Key.Enter || e.Key == System.Windows.Input.Key.F11) Toggle(); e.Handled = true; }
                else if (e.Key == System.Windows.Input.Key.F11 && resizable) { FullScreen(); e.Handled = true; }
            };
            _timer.Tick += (s, e) => Tick();
        }

        void FullScreen()
        {
            if (Parked || _sliding) return;
            if (_fullScreen) Bounds(_before);
            else { _before = new Rect(_window.Left, _window.Top, _window.ActualWidth, _window.ActualHeight); Bounds(WorkArea(_window)); }
            _fullScreen = !_fullScreen;
        }

        void Bounds(Rect r) { _window.Left = r.Left; _window.Top = r.Top; _window.Width = r.Width; _window.Height = r.Height; }

        /// <summary>
        /// The window keeps its height while it slides and is cut to the bar once it has landed,
        /// so nothing is laid out again on the way down.
        /// </summary>
        public void Toggle()
        {
            if (_sliding) return;
            var area = WorkArea(_window); var bar = _header.ActualHeight;
            if (!Parked)
            {
                _open = new Rect(_window.Left, _window.Top, _window.ActualWidth, _window.ActualHeight);
                _minHeight = _window.MinHeight; _resize = _window.ResizeMode; _size = _window.SizeToContent;
                _window.SizeToContent = SizeToContent.Manual; _window.ResizeMode = ResizeMode.NoResize;
                _from = _window.Top; _to = area.Bottom - bar;
            }
            else
            {
                // Open upwards from wherever the bar was dragged to, without leaving the screen.
                _open.X = _window.Left;
                _open.Y = Math.Max(area.Top, Math.Min(_open.Y, area.Bottom - _open.Height));
                _window.Height = _open.Height;
                _from = _window.Top; _to = _open.Y;
            }
            _sliding = true; _start = DateTime.UtcNow;
            _timer.Start();
        }

        void Tick()
        {
            try
            {
                var t = Math.Min(1, (DateTime.UtcNow - _start).TotalSeconds / 0.28);
                _window.Top = _from + (_to - _from) * (1 - Math.Pow(1 - t, 3));
                if (t < 1) return;
            }
            catch (Exception ex) { Log.Error("drawer", ex); }
            Land();
        }

        void Land()
        {
            _timer.Stop(); _sliding = false; Parked = !Parked;
            _window.Top = _to;
            if (Parked) { _window.MinHeight = 0; _window.Height = _header.ActualHeight; }
            else { _window.MinHeight = _minHeight; _window.ResizeMode = _resize; _window.SizeToContent = _size; }
            _window.Topmost = Parked;
            _shrink.Content = Parked ? Ui.Glyph(Up, "GreenFill") : Ui.Glyph(Down);
            _shrink.ToolTip = Parked ? "Open again" : "Shrink to the taskbar (Ctrl+Shift+H)";
            foreach (UIElement c in _right.Children) if (c != _shrink) c.Visibility = Parked ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---- the working area of the screen the window is on, in WPF units ----
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public int Flags; }
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, int flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO info);

        static Rect WorkArea(Window w)
        {
            try
            {
                var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
                var source = PresentationSource.FromVisual(w);
                if (source != null && GetMonitorInfo(MonitorFromWindow(new WindowInteropHelper(w).Handle, 2), ref info))
                {
                    var m = source.CompositionTarget.TransformFromDevice;
                    return new Rect(m.Transform(new Point(info.Work.L, info.Work.T)), m.Transform(new Point(info.Work.R, info.Work.B)));
                }
            }
            catch (Exception ex) { Log.Error("work area", ex); }
            return SystemParameters.WorkArea;
        }
    }

    /// <summary>The one message window. Returns the index of the button pressed, or -1 when it was closed.</summary>
    static class Prompt
    {
        public static Func<string, string, string[], int> Test = null; // lets the bench answer without a person

        public static int Show(Window owner, Settings settings, string title, string message, params string[] buttons)
        {
            if (Test != null) return Test(title, message, buttons);
            var answer = -1;
            var w = new Window { Title = title, Width = 500, SizeToContent = SizeToContent.Height, ShowInTaskbar = false };
            var header = new Border { Height = 44 };
            header.SetResourceReference(Border.BackgroundProperty, "BarFill");
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(right, Dock.Right);
            var name = Ui.Text(title, "OrangeFill", 15); name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis;
            var bar = new DockPanel { Margin = new Thickness(16, 0, 8, 0) };
            bar.Children.Add(right); bar.Children.Add(name); header.Child = bar;
            var body = Ui.Text(message, "TextFill", 13.5); body.Margin = new Thickness(20, 20, 20, 22); body.LineHeight = 20;
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 0, 16, 16) };
            for (var i = 0; i < buttons.Length; i++)
            {
                var index = i; var last = i == buttons.Length - 1;
                var b = Ui.Button(buttons[i], last ? "BlueStyle" : "ButtonStyle", (s, e) => { answer = index; w.Close(); });
                b.Margin = new Thickness(8, 0, 0, 0); b.IsDefault = last; b.IsCancel = buttons.Length > 1 && i == 0;
                row.Children.Add(b);
            }
            var stack = new StackPanel(); stack.Children.Add(header); stack.Children.Add(body); stack.Children.Add(row);
            var frame = new Border { BorderThickness = new Thickness(1), Child = stack };
            frame.SetResourceReference(Border.BorderBrushProperty, "FrameFill");
            w.Content = frame;
            new Chrome(w, header, right, settings, false);
            // Centring on a parked owner would put the message off the bottom of the screen.
            if (owner != null && owner.IsVisible) w.Owner = owner;
            w.WindowStartupLocation = w.Owner != null && owner.ActualHeight > 200 ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            w.ShowDialog();
            return answer;
        }
    }
}
