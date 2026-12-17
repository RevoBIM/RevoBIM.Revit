using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using RevoBIM.Tools.CalloutTo3D;

using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.CalloutTo3D
{
    /// <summary>
    /// The two palettes, written onto a window's own resources. Port of theme.py, but the dark palette is the
    /// RevoBIM house slate (the one Tag All, Workset Management, Auto RevCloud and the rest use), not the
    /// pyRevit original's neutral grey.
    /// </summary>
    internal static class C3dTheme
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "WindowBrush", "#3C4454" }, { "CardBrush", "#353D4B" }, { "FieldBrush", "#2D3441" }, { "BarBrush", "#222933" },
            { "EdgeBrush", "#4A5464" }, { "FrameBrush", "#515C6B" }, { "TextBrush", "#EEF0F4" }, { "MutedBrush", "#ACB2B9" },
            { "BlueBrush", "#5AAEEB" }, { "OrangeBrush", "#E8912D" }, { "GreenBrush", "#3FA75A" }, { "GreenHoverBrush", "#4EC06D" },
            { "RedBrush", "#D9534F" }, { "SelectionBrush", "#3A7392" }, { "HoverBrush", "#444E5E" }, { "RowBrush", "#353D4B" },
            { "RowAltBrush", "#39414F" }, { "GridLineBrush", "#4A5464" }, { "TransparentHitBrush", "#01000000" },
            { "PreviewInkBrush", "#ACB2B9" }, { "PreviewFillBrush", "#2D3441" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "WindowBrush", "#F2F2F3" }, { "CardBrush", "#FFFFFF" }, { "FieldBrush", "#FFFFFF" }, { "BarBrush", "#E4E4E6" },
            { "EdgeBrush", "#C6C6CA" }, { "FrameBrush", "#B4B4BA" }, { "TextBrush", "#1F1F22" }, { "MutedBrush", "#63636A" },
            { "BlueBrush", "#1B72BE" }, { "OrangeBrush", "#B96A12" }, { "GreenBrush", "#2E8546" }, { "GreenHoverBrush", "#3AA057" },
            { "RedBrush", "#B23B38" }, { "SelectionBrush", "#BBD8F0" }, { "HoverBrush", "#E8EEF4" }, { "RowBrush", "#FFFFFF" },
            { "RowAltBrush", "#F5F5F7" }, { "GridLineBrush", "#D8D8DC" }, { "TransparentHitBrush", "#01000000" },
            { "PreviewInkBrush", "#63636A" }, { "PreviewFillBrush", "#FFFFFF" },
        };

        public static Brush BrushOf(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        public static void Apply(FrameworkElement window, string name)
        {
            foreach (var entry in (name ?? "dark").Trim().ToLowerInvariant() == "light" ? Light : Dark)
            {
                try
                {
                    window.Resources[entry.Key] = BrushOf(entry.Value);
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>Revit's canvas light/dark setting; null when it will not say.</summary>
        public static string RevitCanvasTheme()
        {
            string system = RevoBIM.Helpers.SystemTheme.Name();
            if (system != null) return system;
            try
            {
                return RevoBIM.Helpers.RevitCompat.CanvasTheme() == UITheme.Dark ? "dark" : "light";
            }
            catch (Exception)
            {
            }
            try
            {
                return UIThemeManager.CurrentTheme == UITheme.Dark ? "dark" : "light";
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>auto follows Revit; anything else is what the user picked.</summary>
        public static string Resolve(Dictionary<string, string> settings)
        {
            string wanted = C3dCore.Get(settings, "theme", "auto").Trim().ToLowerInvariant();
            if (wanted == "dark" || wanted == "light") return wanted;
            string found = RevitCanvasTheme();
            if (found != null) return found;
            C3dCore.Log("the Windows theme could not be read; falling back to dark");
            return "dark";
        }
    }

    /// <summary>Loads the pyRevit XAML layouts, unchanged, from the embedded copies in UI\CalloutTo3D\Layouts.</summary>
    internal static class C3dXaml
    {
        private const string LayoutPrefix = "RevoBIM.UI.CalloutTo3D.Layouts.";
        private const string IconName = "RevoBIM.Resources.CalloutTo3D.icon.png";

        public static string ReadLayout(string file)
        {
            using (Stream stream = typeof(C3dXaml).Assembly.GetManifestResourceStream(LayoutPrefix + file))
            {
                if (stream == null) throw new FileNotFoundException("embedded layout " + LayoutPrefix + file + " was not found");
                using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8)) return reader.ReadToEnd();
            }
        }

        /// <summary>Parse a layout, then merge Theme.xaml into it (so layouts use DynamicResource only), then the palette.</summary>
        public static Window LoadWindow(string file, string palette)
        {
            var window = XamlReader.Parse(ReadLayout(file)) as Window;
            if (window == null) throw new InvalidCastException(file + " is not a Window");
            try
            {
                var dictionary = XamlReader.Parse(ReadLayout("Theme.xaml")) as ResourceDictionary;
                if (dictionary != null) window.Resources.MergedDictionaries.Add(dictionary);
            }
            catch (Exception err)
            {
                C3dCore.Log("theme merge failed: " + err.Message);
            }
            C3dTheme.Apply(window, palette);
            return window;
        }

        public static ImageSource Icon()
        {
            try
            {
                using (Stream stream = typeof(C3dXaml).Assembly.GetManifestResourceStream(IconName))
                {
                    if (stream == null) return null;
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Decorative, so a failure can never take the tool down.</summary>
        public static void SetIcon(object control)
        {
            try
            {
                var image = control as Image;
                ImageSource source = Icon();
                if (image != null && source != null) image.Source = source;
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>One group of the main window: a header that slides its body open and shut, and a chevron that turns with it.</summary>
    internal sealed class C3dFold
    {
        public readonly string Key;
        private readonly ButtonBase _header;
        private readonly FrameworkElement _body;
        private readonly UIElement _chevron;
        public bool Opened;
        public bool Sliding;
        private readonly Action<string, bool> _onChange;
        private DispatcherTimer _timer;

        public C3dFold(string key, ButtonBase header, FrameworkElement body, UIElement chevron, bool opened = true, Action<string, bool> onChange = null)
        {
            Key = key;
            _header = header;
            _body = body;
            _chevron = chevron;
            Opened = opened;
            _onChange = onChange;
            try
            {
                body.ClipToBounds = true;
            }
            catch (Exception)
            {
            }
            if (!Opened) body.Visibility = Visibility.Collapsed;
            Turn(Opened ? 1.0 : 0.0);
            if (header != null) header.Click += (s, e) => Toggle();
        }

        public void Toggle()
        {
            if (Sliding) return;
            if (Opened) Shut();
            else Open();
        }

        public void Open(bool instant = false)
        {
            if (Opened || Sliding) return;
            _body.Visibility = Visibility.Visible;
            _body.Height = double.NaN;
            if (instant)
            {
                Opened = true;
                Turn(1.0);
                Said();
                return;
            }
            double target;
            try
            {
                double width = _header != null && _header.ActualWidth > 0 ? _header.ActualWidth : _body.ActualWidth;
                _body.Measure(new Size(Math.Max(1.0, width), double.PositiveInfinity));
                target = _body.DesiredSize.Height;
            }
            catch (Exception)
            {
                target = 0.0;
            }
            Opened = true;
            Said();
            if (target <= 1.0)
            {
                Turn(1.0);
                return;
            }
            _body.Height = 0.0;
            Slide(0.0, target, 0.0, 1.0, () =>
            {
                _body.Height = double.NaN;
                Turn(1.0);
            });
        }

        public void Shut()
        {
            if (!Opened || Sliding) return;
            double start = _body.ActualHeight;
            Opened = false;
            Said();
            Action landed = () =>
            {
                _body.Visibility = Visibility.Collapsed;
                _body.Height = double.NaN;
                Turn(0.0);
            };
            if (start <= 1.0)
            {
                landed();
                return;
            }
            _body.Height = start;
            Slide(start, 0.0, 1.0, 0.0, landed);
        }

        private void Said()
        {
            if (_onChange == null) return;
            try
            {
                _onChange(Key, Opened);
            }
            catch (Exception err)
            {
                C3dCore.Log("group " + Key + " change threw: " + err.Message);
            }
        }

        /// <summary>The chevron points down when open and right when shut.</summary>
        private void Turn(double amount)
        {
            if (_chevron == null) return;
            try
            {
                _chevron.RenderTransform = new RotateTransform(-90.0 + 90.0 * amount);
            }
            catch (Exception)
            {
            }
        }

        private void Slide(double heightFrom, double heightTo, double turnFrom, double turnTo, Action landed)
        {
            Sliding = true;
            DateTime start = DateTime.Now;
            Action land = () =>
            {
                if (_timer != null)
                {
                    try
                    {
                        _timer.Stop();
                    }
                    catch (Exception)
                    {
                    }
                }
                Sliding = false;
                try
                {
                    landed();
                }
                catch (Exception err)
                {
                    C3dCore.Log("group could not land: " + err.Message);
                }
            };
            try
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(C3dCore.DrawerStepMs) };
                _timer.Tick += (s, e) =>
                {
                    try
                    {
                        double p = (DateTime.Now - start).TotalMilliseconds / C3dCore.FoldLengthMs;
                        _body.Height = Math.Max(0.0, C3dCore.FoldHeight(heightFrom, heightTo, p));
                        Turn(C3dCore.FoldHeight(turnFrom, turnTo, p));
                        if (p >= 1.0) land();
                    }
                    catch (Exception)
                    {
                        land();
                    }
                };
                _timer.Start();
            }
            catch (Exception)
            {
                land();
            }
        }
    }

    /// <summary>A strip under a panel that drags the panel taller or shorter; onDone(height) when let go.</summary>
    internal sealed class C3dHeightGrip
    {
        private readonly FrameworkElement _handle;
        private readonly FrameworkElement _target;
        private readonly double _low, _high;
        private readonly Action<double> _onDone;
        private double[] _start;

        public C3dHeightGrip(FrameworkElement handle, FrameworkElement target, double low, double high, Action<double> onDone = null)
        {
            _handle = handle;
            _target = target;
            _low = low;
            _high = high;
            _onDone = onDone;
            try
            {
                handle.Cursor = Cursors.SizeNS;
            }
            catch (Exception)
            {
            }
            handle.MouseLeftButtonDown += Down;
            handle.MouseMove += Move;
            handle.MouseLeftButtonUp += Up;
        }

        private void Down(object sender, MouseButtonEventArgs args)
        {
            try
            {
                Point screen = _handle.PointToScreen(args.GetPosition(_handle));
                _start = new[] { screen.Y, _target.ActualHeight };
                _handle.CaptureMouse();
                args.Handled = true;
            }
            catch (Exception)
            {
                _start = null;
            }
        }

        private void Move(object sender, MouseEventArgs args)
        {
            if (_start == null) return;
            try
            {
                Point screen = _handle.PointToScreen(args.GetPosition(_handle));
                _target.Height = C3dCore.ClampHeight(_start[1] + (screen.Y - _start[0]), _low, _high);
            }
            catch (Exception)
            {
            }
        }

        private void Up(object sender, MouseButtonEventArgs args)
        {
            if (_start == null) return;
            _start = null;
            try
            {
                _handle.ReleaseMouseCapture();
            }
            catch (Exception)
            {
            }
            if (_onDone != null)
            {
                try
                {
                    _onDone(_target.Height);
                }
                catch (Exception err)
                {
                    C3dCore.Log("height grip could not be kept: " + err.Message);
                }
            }
        }
    }

    /// <summary>
    /// Slides a window down to the bottom of the screen leaving its header floating, and back again. Eased by hand on a
    /// timer rather than animated, so nothing is left holding Top or Height afterwards.
    /// </summary>
    internal sealed class C3dDrawer
    {
        private static readonly List<C3dDrawer> Drawers = new List<C3dDrawer>();

        public static C3dDrawer Of(Window window)
        {
            if (window == null) return null;
            return Drawers.FirstOrDefault(d => d.Window == window);
        }

        public readonly Window Window;
        private readonly Border _header;
        private readonly Button _button;
        private readonly UIElement _grips;
        private readonly Func<double[]> _area;
        public Func<bool> Busy = () => false;
        public bool Shrunk;
        public bool Sliding;
        private double _savedLeft, _savedTop, _savedWidth, _savedHeight, _savedMinHeight;
        private SizeToContent _savedSizeToContent;
        private bool _hasSaved;
        private double _parked;
        private readonly List<KeyValuePair<UIElement, Visibility>> _hidden = new List<KeyValuePair<UIElement, Visibility>>();
        private DispatcherTimer _timer;
        private C3dDrawer _tookOwner;
        public readonly List<string> Errors = new List<string>();

        public C3dDrawer(Window window, Border header, Button button, UIElement grips, Func<double[]> area)
        {
            Window = window;
            _header = header;
            _button = button;
            _grips = grips;
            _area = area ?? (() => null);
            if (button != null)
            {
                button.Click += (s, e) => Toggle();
                button.Content = "";
            }
            Drawers.Add(this);
            try
            {
                window.Closed += (s, e) =>
                {
                    ReleaseOwner(false);
                    Drawers.Remove(this);
                };
            }
            catch (Exception)
            {
            }
        }

        public void Toggle()
        {
            if (Sliding) return;
            if (Shrunk) Expand();
            else Shrink();
        }

        public void Shrink()
        {
            if (Shrunk || Sliding) return;
            double[] area = _area() ?? new[] { 0.0, 0.0, 1920.0, 1040.0 };
            _savedLeft = Window.Left;
            _savedTop = Window.Top;
            _savedWidth = Window.Width;
            _savedHeight = Window.Height;
            _savedMinHeight = Window.MinHeight;
            _savedSizeToContent = Window.SizeToContent;
            _hasSaved = true;
            Window.MinHeight = 0;
            try
            {
                Window.SizeToContent = SizeToContent.Manual;
            }
            catch (Exception)
            {
            }
            double bar = C3dCore.BarHeight(_header.ActualHeight, 1.0);
            int below = Drawers.Count(d => d != this && d.Shrunk);
            _parked = C3dCore.ParkedTop(area, bar, below);
            Pin(null);
            ShowGrips(false);

            C3dDrawer owner = Of(Window.Owner);
            if (owner != null && !owner.Shrunk)
            {
                owner.Shrink();
                _tookOwner = owner;
            }
            Slide(Window.Top, _parked, Window.Height, bar, () =>
            {
                ShowParts(false);
                Unpin();
                Shrunk = true;
                Mark(true);
            });
        }

        public void Expand(bool activate = true)
        {
            if (!Shrunk || Sliding) return;
            ShowParts(true);
            double height = _hasSaved ? _savedHeight : Window.Height;
            double[] area = _area() ?? new[] { 0.0, 0.0, 1920.0, 1040.0 };
            double top = C3dCore.ReopenTop(_hasSaved ? _savedTop : Window.Top, height, _parked, Window.Top, Window.Height, area);
            Pin(height - 2.0);
            Shrunk = false;
            Mark(false);
            Slide(Window.Top, top, Window.Height, height, () =>
            {
                Unpin();
                RestoreLimits();
                ShowGrips(true);
                ReleaseOwner(activate);
                if (activate)
                {
                    try
                    {
                        Window.Activate();
                    }
                    catch (Exception)
                    {
                    }
                }
            });
        }

        /// <summary>Put the window back at once - for closing while parked, so a remembered size is the real one.</summary>
        public void Settle()
        {
            if (_timer != null)
            {
                try
                {
                    _timer.Stop();
                }
                catch (Exception)
                {
                }
            }
            Sliding = false;
            if (Shrunk && _hasSaved)
            {
                ShowParts(true);
                try
                {
                    Window.Top = _savedTop;
                    Window.Height = _savedHeight;
                }
                catch (Exception)
                {
                }
                RestoreLimits();
                Shrunk = false;
                Mark(false);
            }
            Unpin();
            ShowGrips(true);
            ReleaseOwner(false);
        }

        private void Slide(double topFrom, double topTo, double heightFrom, double heightTo, Action landed)
        {
            Sliding = true;
            DateTime start = DateTime.Now;
            Action land = () =>
            {
                if (_timer != null)
                {
                    try
                    {
                        _timer.Stop();
                    }
                    catch (Exception)
                    {
                    }
                }
                try
                {
                    Window.Top = topTo;
                    Window.Height = heightTo;
                }
                catch (Exception err)
                {
                    C3dCore.Log("drawer could not land: " + err.Message);
                }
                Sliding = false;
                try
                {
                    landed();
                }
                catch (Exception err)
                {
                    C3dCore.Log("drawer landing step threw: " + err.Message);
                }
            };
            try
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(C3dCore.DrawerStepMs) };
                _timer.Tick += (s, e) =>
                {
                    try
                    {
                        double p = (DateTime.Now - start).TotalMilliseconds / C3dCore.DrawerLengthMs;
                        double eased = C3dCore.EaseOut(p);
                        Window.Top = topFrom + (topTo - topFrom) * eased;
                        Window.Height = Math.Max(1.0, heightFrom + (heightTo - heightFrom) * eased);
                        if (p >= 1.0) land();
                    }
                    catch (Exception err)
                    {
                        Errors.Add(err.Message);
                        land();
                    }
                };
                _timer.Start();
            }
            catch (Exception)
            {
                land();
            }
        }

        private Panel Body() { return _header != null ? _header.Parent as Panel : null; }

        private void Pin(double? height)
        {
            Panel body = Body();
            if (body == null) return;
            try
            {
                body.Height = height ?? body.ActualHeight;
                body.VerticalAlignment = VerticalAlignment.Top;
            }
            catch (Exception)
            {
            }
        }

        private void Unpin()
        {
            Panel body = Body();
            if (body == null) return;
            try
            {
                body.Height = double.NaN;
                body.VerticalAlignment = VerticalAlignment.Stretch;
            }
            catch (Exception)
            {
            }
        }

        private void ShowParts(bool show)
        {
            Panel body = Body();
            if (body == null) return;
            if (!show)
            {
                _hidden.Clear();
                foreach (UIElement child in body.Children.Cast<UIElement>().ToList())
                {
                    if (child == _header) continue;
                    _hidden.Add(new KeyValuePair<UIElement, Visibility>(child, child.Visibility));
                    child.Visibility = Visibility.Collapsed;
                }
                try
                {
                    _header.CornerRadius = new CornerRadius(6);
                }
                catch (Exception)
                {
                }
                return;
            }
            foreach (var entry in _hidden)
            {
                try
                {
                    entry.Key.Visibility = entry.Value;
                }
                catch (Exception)
                {
                }
            }
            _hidden.Clear();
            try
            {
                _header.CornerRadius = new CornerRadius(6, 6, 0, 0);
            }
            catch (Exception)
            {
            }
        }

        private void ShowGrips(bool show)
        {
            if (_grips == null) return;
            try
            {
                _grips.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception)
            {
            }
        }

        private void RestoreLimits()
        {
            if (!_hasSaved) return;
            try
            {
                Window.MinHeight = _savedMinHeight;
                Window.SizeToContent = _savedSizeToContent;
            }
            catch (Exception)
            {
            }
        }

        private void Mark(bool shrunk)
        {
            if (_button == null) return;
            try
            {
                _button.Tag = shrunk ? "shrunk" : null;
                _button.ToolTip = shrunk ? "Bring the window back (Ctrl+Shift+H)" : "Shrink to the taskbar (Ctrl+Shift+H)";
            }
            catch (Exception)
            {
            }
        }

        private void ReleaseOwner(bool activate)
        {
            C3dDrawer owner = _tookOwner;
            _tookOwner = null;
            if (owner != null && owner.Shrunk) owner.Expand(false);
        }
    }

    /// <summary>Drag, full screen and the eight resize grips a borderless AllowsTransparency window carries for itself.</summary>
    internal sealed class C3dChrome
    {
        private readonly Window _window;
        private double[] _saved;
        public bool Full;
        private double[] _tall;
        public readonly C3dDrawer Drawer;

        public C3dChrome(Window window, Border header, Grid gripGrid = null, Button shrinkButton = null)
        {
            _window = window;
            if (header != null) header.MouseLeftButtonDown += OnHeaderDown;
            window.PreviewKeyDown += OnKey;
            if (gripGrid != null) AddGrips(gripGrid);
            Drawer = new C3dDrawer(window, header, shrinkButton, gripGrid, WorkingArea);
            try
            {
                window.Closing += (s, e) =>
                {
                    if (Drawer.Shrunk || Drawer.Sliding) Drawer.Settle();
                };
            }
            catch (Exception)
            {
            }
        }

        private void OnHeaderDown(object sender, MouseButtonEventArgs args)
        {
            try
            {
                if (args.ClickCount == 2)
                {
                    if (Drawer.Shrunk) Drawer.Expand();
                    else ToggleFullScreen();
                    return;
                }
            }
            catch (Exception)
            {
            }
            if (Drawer.Sliding) return;
            if (Drawer.Shrunk && Drawer.Busy()) return;
            try
            {
                if (Full) ToggleFullScreen();
                _window.DragMove();
            }
            catch (Exception)
            {
            }
        }

        private void OnKey(object sender, KeyEventArgs args)
        {
            try
            {
                bool shiftCtrl = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift);
                if (args.Key == Key.H && shiftCtrl)
                {
                    Drawer.Toggle();
                    args.Handled = true;
                    return;
                }
                if (Drawer.Shrunk && (args.Key == Key.Escape || args.Key == Key.Enter || args.Key == Key.Return || args.Key == Key.F11))
                {
                    Drawer.Expand();
                    args.Handled = true;
                    return;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                if (args.Key == Key.F11)
                {
                    ToggleFullScreen();
                    args.Handled = true;
                }
                else if (args.Key == Key.Escape && Full)
                {
                    ToggleFullScreen();
                    args.Handled = true;
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The working area of whichever screen the window is on, in device independent units: left, top, width, height.</summary>
        public double[] WorkingArea()
        {
            double left, top, width, height;
            try
            {
                var point = new System.Drawing.Point((int)_window.Left + 10, (int)_window.Top + 10);
                System.Drawing.Rectangle area = System.Windows.Forms.Screen.FromPoint(point).WorkingArea;
                left = area.Left;
                top = area.Top;
                width = area.Width;
                height = area.Height;
            }
            catch (Exception)
            {
                try
                {
                    Rect work = SystemParameters.WorkArea;
                    return new[] { work.Left, work.Top, work.Width, work.Height };
                }
                catch (Exception)
                {
                    return null;
                }
            }
            double scaleX = 1.0, scaleY = 1.0;
            try
            {
                PresentationSource source = PresentationSource.FromVisual(_window);
                Matrix matrix = source.CompositionTarget.TransformToDevice;
                if (matrix.M11 != 0) scaleX = matrix.M11;
                if (matrix.M22 != 0) scaleY = matrix.M22;
            }
            catch (Exception)
            {
            }
            return new[] { left / scaleX, top / scaleY, width / scaleX, height / scaleY };
        }

        public bool ToggleFullScreen()
        {
            if (Drawer.Shrunk || Drawer.Sliding) return false;
            if (Full)
            {
                if (_saved != null)
                {
                    _window.Left = _saved[0];
                    _window.Top = _saved[1];
                    _window.Width = _saved[2];
                    _window.Height = _saved[3];
                }
                Full = false;
                return false;
            }
            double[] area = WorkingArea();
            if (area == null) return false;
            _saved = new[] { _window.Left, _window.Top, _window.Width, _window.Height };
            _window.Left = area[0];
            _window.Top = area[1];
            _window.Width = area[2];
            _window.Height = area[3];
            Full = true;
            return true;
        }

        private void AddGrips(Grid grid)
        {
            var specs = new[]
            {
                Tuple.Create("left", HorizontalAlignment.Left, VerticalAlignment.Stretch, 5.0, 0.0, Cursors.SizeWE),
                Tuple.Create("right", HorizontalAlignment.Right, VerticalAlignment.Stretch, 5.0, 0.0, Cursors.SizeWE),
                Tuple.Create("top", HorizontalAlignment.Stretch, VerticalAlignment.Top, 0.0, 5.0, Cursors.SizeNS),
                Tuple.Create("bottom", HorizontalAlignment.Stretch, VerticalAlignment.Bottom, 0.0, 5.0, Cursors.SizeNS),
                Tuple.Create("topleft", HorizontalAlignment.Left, VerticalAlignment.Top, 8.0, 8.0, Cursors.SizeNWSE),
                Tuple.Create("topright", HorizontalAlignment.Right, VerticalAlignment.Top, 8.0, 8.0, Cursors.SizeNESW),
                Tuple.Create("bottomleft", HorizontalAlignment.Left, VerticalAlignment.Bottom, 8.0, 8.0, Cursors.SizeNESW),
                Tuple.Create("bottomright", HorizontalAlignment.Right, VerticalAlignment.Bottom, 8.0, 8.0, Cursors.SizeNWSE),
            };
            foreach (var spec in specs)
            {
                var thumb = new Thumb
                {
                    Tag = spec.Item1,
                    HorizontalAlignment = spec.Item2,
                    VerticalAlignment = spec.Item3,
                    Cursor = spec.Item6,
                    Opacity = 0.0,
                    Background = Brushes.Transparent,
                    Margin = new Thickness(0),
                };
                if (spec.Item4 > 0) thumb.Width = spec.Item4;
                if (spec.Item5 > 0) thumb.Height = spec.Item5;
                thumb.DragDelta += OnDrag;
                if (spec.Item1 == "top" || spec.Item1 == "bottom") thumb.MouseDoubleClick += OnEdgeDouble;
                try
                {
                    grid.Children.Add(thumb);
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>Double click the top or bottom edge: the full height of the screen, and again to put it back.</summary>
        private void OnEdgeDouble(object sender, MouseButtonEventArgs args)
        {
            if (Drawer.Shrunk || Drawer.Sliding || Full) return;
            double[] area = WorkingArea();
            if (area == null) return;
            try
            {
                double[] newTall;
                double[] result = C3dCore.TallToggle(area, _window.Top, _window.Height, _tall, out newTall);
                _tall = newTall;
                _window.Top = result[0];
                _window.Height = Math.Max(_window.MinHeight, result[1]);
                args.Handled = true;
            }
            catch (Exception err)
            {
                C3dCore.Log("edge double click failed: " + err.Message);
            }
        }

        private void OnDrag(object sender, DragDeltaEventArgs args)
        {
            _tall = null;
            try
            {
                string name = Convert.ToString(((FrameworkElement)sender).Tag);
                double dx = args.HorizontalChange, dy = args.VerticalChange;
                if (name.Contains("left"))
                {
                    double width = _window.Width - dx;
                    if (width >= _window.MinWidth)
                    {
                        _window.Left += dx;
                        _window.Width = width;
                    }
                }
                if (name.Contains("right"))
                {
                    double width = _window.Width + dx;
                    if (width >= _window.MinWidth) _window.Width = width;
                }
                if (name.Contains("top"))
                {
                    double height = _window.Height - dy;
                    if (height >= _window.MinHeight)
                    {
                        _window.Top += dy;
                        _window.Height = height;
                    }
                }
                if (name.Contains("bottom"))
                {
                    double height = _window.Height + dy;
                    if (height >= _window.MinHeight) _window.Height = height;
                }
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>Prompts, ownership and the combo helpers both windows use.</summary>
    internal static class C3dUi
    {
        /// <summary>Themed message and confirm window; anything thrown falls back to Revit's own dialog. No egg on a prompt.</summary>
        public static bool Prompt(string title, IList<string> lines, string palette, bool confirm = false, Window owner = null, double height = 460,
                                  string yes = null, string no = null, bool copyable = false)
        {
            try
            {
                Window window = C3dXaml.LoadWindow("CalloutTo3DPrompt.xaml", palette);
                Func<string, object> find = window.FindName;
                ((TextBlock)find("PromptTitle")).Text = title;
                string body = string.Join("\n", lines);
                ((TextBlock)find("PromptBody")).Text = body;
                if (copyable) MakeCopyable(window, body);
                ((TextBlock)find("VersionText")).Text = "v" + C3dCore.Version;
                C3dXaml.SetIcon(find("LogoImage"));
                new C3dChrome(window, find("HeaderBar") as Border, find("GripGrid") as Grid, find("ShrinkButton") as Button);
                window.Height = height;

                bool ok = false;
                var okButton = (Button)find("OkButton");
                var cancelButton = (Button)find("CancelButton");
                okButton.Click += (s, e) =>
                {
                    ok = true;
                    window.DialogResult = true;
                    window.Close();
                };
                RoutedEventHandler cancel = (s, e) =>
                {
                    window.DialogResult = false;
                    window.Close();
                };
                cancelButton.Click += cancel;
                ((Button)find("CloseButton")).Click += cancel;
                cancelButton.Visibility = confirm ? Visibility.Visible : Visibility.Collapsed;
                okButton.Content = yes ?? (confirm ? "Go ahead" : "Close");
                if (no != null) cancelButton.Content = no;
                SetOwner(window, owner);
                window.ShowDialog();
                return confirm ? ok : true;
            }
            catch (Exception err)
            {
                C3dCore.Log("themed prompt failed, falling back to Revit: " + err.Message);
                return RevitPrompt(title, lines, confirm);
            }
        }

        private static bool RevitPrompt(string title, IList<string> lines, bool confirm)
        {
            try
            {
                var dialog = new TaskDialog(title) { MainInstruction = title, MainContent = string.Join("\n", lines.Take(40)) };
                if (confirm)
                {
                    dialog.CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No;
                    return dialog.Show() == TaskDialogResult.Yes;
                }
                dialog.CommonButtons = TaskDialogCommonButtons.Close;
                dialog.Show();
                return true;
            }
            catch (Exception)
            {
                return !confirm;
            }
        }

        /// <summary>Swap the prompt's text block for a selectable box and put a Copy button in the footer.</summary>
        private static void MakeCopyable(Window window, string text)
        {
            try
            {
                var block = (FrameworkElement)window.FindName("PromptBody");
                var box = new TextBox
                {
                    Text = text,
                    IsReadOnly = true,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.NoWrap,
                    BorderThickness = new Thickness(0),
                    Background = null,
                    FontSize = 11.5,
                };
                try
                {
                    box.FontFamily = new FontFamily("Consolas");
                }
                catch (Exception)
                {
                }
                var style = window.TryFindResource("ThemedTextBox") as Style;
                if (style != null) box.Style = style;
                var panel = block.Parent as Panel;
                var content = block.Parent as ContentControl;
                if (panel != null)
                {
                    int index = panel.Children.IndexOf(block);
                    panel.Children.RemoveAt(index);
                    panel.Children.Insert(index, box);
                }
                else if (content != null)
                {
                    content.Content = box;
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("the report could not be made selectable: " + err.Message);
            }

            try
            {
                var footer = (Panel)((FrameworkElement)window.FindName("OkButton")).Parent;
                var button = new Button { Content = "Copy it all", Margin = new Thickness(0, 0, 10, 0) };
                var style = window.TryFindResource("GhostButton") as Style;
                if (style != null) button.Style = style;
                button.Click += (s, e) =>
                {
                    try
                    {
                        Clipboard.SetDataObject(text, true);
                        button.Content = "copied";
                    }
                    catch (Exception err)
                    {
                        button.Content = "the clipboard refused it";
                        C3dCore.Log("clipboard refused the report: " + err.Message);
                    }
                };
                footer.Children.Insert(0, button);
            }
            catch (Exception err)
            {
                C3dCore.Log("the copy button could not be added: " + err.Message);
            }
        }

        /// <summary>Give a dialog its owner; centred on the screen when that owner is parked as a bar.</summary>
        public static void SetOwner(Window window, Window owner)
        {
            if (owner == null) return;
            try
            {
                window.Owner = owner;
            }
            catch (Exception)
            {
                return;
            }
            C3dDrawer parked = C3dDrawer.Of(owner);
            try
            {
                window.WindowStartupLocation = parked != null && (parked.Shrunk || parked.Sliding)
                    ? WindowStartupLocation.CenterScreen
                    : WindowStartupLocation.CenterOwner;
            }
            catch (Exception)
            {
            }
        }

        public static bool OwnToRevit(Window window, UIApplication uiapp)
        {
            try
            {
                new WindowInteropHelper(window).Owner = uiapp != null ? uiapp.MainWindowHandle : System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                return true;
            }
            catch (Exception err)
            {
                C3dCore.Log("window ownership failed: " + err.Message);
                return false;
            }
        }

        // ------------------------------------------------------------------ combos

        private static readonly Dictionary<ComboBox, string> Watched = new Dictionary<ComboBox, string>();

        public static bool IsDefault(object value, string blankLabel)
        {
            string text = Convert.ToString(value ?? "").Trim();
            return text.Length == 0 || text == (blankLabel ?? "").Trim();
        }

        /// <summary>Red outline while a combo is on its default entry; green outline and bold green text once something is picked.</summary>
        public static void MarkDefault(ComboBox combo, string blankLabel)
        {
            bool isDefault = IsDefault(combo.SelectedItem, blankLabel);
            try
            {
                combo.BorderBrush = combo.TryFindResource(isDefault ? "RedBrush" : "GreenBrush") as Brush;
                combo.BorderThickness = new Thickness(1.6);
                if (isDefault)
                {
                    combo.ClearValue(Control.ForegroundProperty);
                    combo.FontWeight = FontWeights.Normal;
                }
                else
                {
                    combo.Foreground = combo.TryFindResource("GreenBrush") as Brush;
                    combo.FontWeight = FontWeights.Bold;
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("default marking failed: " + err.Message);
            }
        }

        public static void WatchDefault(ComboBox combo, string blankLabel)
        {
            bool first = !Watched.ContainsKey(combo);
            Watched[combo] = blankLabel;
            if (first)
            {
                combo.SelectionChanged += (s, e) =>
                {
                    string label;
                    MarkDefault(combo, Watched.TryGetValue(combo, out label) ? label : blankLabel);
                };
                // forgotten with its window, so a closed window is not held by this table
                Window owner = Window.GetWindow(combo);
                if (owner != null) owner.Closed += (s, e) => Watched.Remove(combo);
            }
            MarkDefault(combo, blankLabel);
        }

        /// <summary>Rebuild a combo's items; a combo with a blank 'default' entry is marked red or green.</summary>
        public static void FillCombo(ComboBox combo, IEnumerable<string> values, string selected = null, string blankLabel = null)
        {
            try
            {
                Fill(combo, values, selected, blankLabel);
            }
            finally
            {
                if (blankLabel != null)
                {
                    try
                    {
                        WatchDefault(combo, blankLabel);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        private static void Fill(ComboBox combo, IEnumerable<string> values, string selected, string blankLabel)
        {
            try
            {
                combo.Items.Clear();
                var items = new List<string>(values ?? Array.Empty<string>());
                if (blankLabel != null) items.Insert(0, blankLabel);
                foreach (string value in items) combo.Items.Add(value);
                if (selected != null)
                {
                    for (int index = 0; index < items.Count; index++)
                    {
                        if (items[index].Trim().ToLowerInvariant() == selected.Trim().ToLowerInvariant())
                        {
                            combo.SelectedIndex = index;
                            return;
                        }
                    }
                }
                if (combo.Items.Count > 0) combo.SelectedIndex = 0;
            }
            catch (Exception)
            {
            }
        }

        public static string ComboValue(ComboBox combo, string blankLabel = null)
        {
            try
            {
                object value = combo.SelectedItem;
                if (value == null) return "";
                string text = Convert.ToString(value);
                if (blankLabel != null && text == blankLabel) return "";
                return text;
            }
            catch (Exception)
            {
                return "";
            }
        }
    }
}
