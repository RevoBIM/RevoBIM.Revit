using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using RevoBIM.Helpers;
using RevoBIM.Tools.SheetManager;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.SheetManager
{
    /// <summary>
    /// XAML loading, theming, window chrome, the shrink-to-taskbar drawer, prompts and the small controls the tool builds in code
    /// (port of shtm_ui.py and theme.py). Layouts use DynamicResource only: Theme.xaml is merged in after the layout is parsed.
    /// </summary>
    public static class ShtmUi
    {
        public const string Prefix = "RevoBIM.UI.SheetManager.Layouts.";

        // ====================== the palettes ======================

        public static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "WindowBg", "#3C4454" }, { "CardBg", "#343C4A" }, { "FieldBg", "#2D3441" }, { "BarBg", "#222933" }, { "EdgeBrush", "#4E5665" },
            { "TextBrush", "#EEF0F4" }, { "MutedBrush", "#A4AAB1" }, { "BlueBrush", "#5AAEEB" }, { "OrangeBrush", "#E8912D" },
            { "GreenBrush", "#3FA75A" }, { "GreenHover", "#4EC06D" }, { "RedBrush", "#D9534F" }, { "SelectionBrush", "#3A7392" },
            { "HoverBg", "#444E5E" }, { "HeaderBg", "#323C48" }, { "RowAltBg", "#333A47" }, { "GroupRowBg", "#42495C" },
            { "GroupL1Bg", "#5B5B3A" }, { "GroupL2Bg", "#5B483A" }, { "GroupL3Bg", "#2D5274" }, { "GroupL4Bg", "#3B624C" },
            { "GroupL5Bg", "#4B426C" }, { "GroupL6Bg", "#2F566C" }, { "BandL1Bg", "#3A3E39" }, { "BandL2Bg", "#3C3A3B" },
            { "BandL3Bg", "#2A3D55" }, { "BandL4Bg", "#2D433D" }, { "BandL5Bg", "#36374E" }, { "BandL6Bg", "#2A404E" },
            { "CreatedBg", "#2A6E48" }, { "VioletBrush", "#B08EE6" }, { "TealBrush", "#4CC2C0" }, { "AmberBrush", "#DDBF55" },
            { "StagedBg", "#30624E" }, { "ImportBg", "#2D5E68" }, { "RefusedBg", "#8B3B42" }, { "ReadOnlyBg", "#4E3E48" },
            { "CopiedBg", "#5B5736" }, { "DupBg1", "#4B426C" }, { "DupBg2", "#2F566C" }, { "DupBg3", "#5B5240" }, { "DupBg4", "#3B624C" },
            { "DupBg5", "#5B424C" }, { "DupBg6", "#3B426C" }, { "DisabledBrush", "#7B8290" }, { "GridLineBrush", "#3A4250" },
            { "FoundGreen", "#6CD38A" }, { "TintBlueBg", "#364C63" }, { "TintOrangeBg", "#52473D" }, { "TintGreenBg", "#314B46" },
        };

        public static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "WindowBg", "#F4F4F6" }, { "CardBg", "#FFFFFF" }, { "FieldBg", "#FFFFFF" }, { "BarBg", "#E7E7EB" }, { "EdgeBrush", "#C6C6CC" },
            { "TextBrush", "#1F1F22" }, { "MutedBrush", "#63636A" }, { "BlueBrush", "#1B72BE" }, { "OrangeBrush", "#B96A12" },
            { "GreenBrush", "#2E8546" }, { "GreenHover", "#37A055" }, { "RedBrush", "#B33430" }, { "SelectionBrush", "#BBD8F0" },
            { "HoverBg", "#E2E2E8" }, { "HeaderBg", "#EAEAEF" }, { "RowAltBg", "#F0F0F3" }, { "GroupRowBg", "#DFE4EA" },
            { "GroupL1Bg", "#F0E6BF" }, { "GroupL2Bg", "#F3DEC6" }, { "GroupL3Bg", "#CFE2F2" }, { "GroupL4Bg", "#D8F0D8" },
            { "GroupL5Bg", "#E8D8F4" }, { "GroupL6Bg", "#D2EAF3" }, { "BandL1Bg", "#FAF5E2" }, { "BandL2Bg", "#FAEFE3" },
            { "BandL3Bg", "#E8F1F9" }, { "BandL4Bg", "#ECF7EC" }, { "BandL5Bg", "#F3ECFA" }, { "BandL6Bg", "#E8F4F8" },
            { "CreatedBg", "#9EDCB0" }, { "VioletBrush", "#6E3FB8" }, { "TealBrush", "#1C7F7D" }, { "AmberBrush", "#9C7C10" },
            { "StagedBg", "#CFEFD8" }, { "ImportBg", "#CBEDED" }, { "RefusedBg", "#F2B4B1" }, { "ReadOnlyBg", "#F6DCDC" },
            { "CopiedBg", "#F8ECB8" }, { "DupBg1", "#E6D8F6" }, { "DupBg2", "#D2EAF3" }, { "DupBg3", "#F6E9CF" }, { "DupBg4", "#D8F2D8" },
            { "DupBg5", "#F6D8D8" }, { "DupBg6", "#D8D8F6" }, { "DisabledBrush", "#A3A3A9" }, { "GridLineBrush", "#DADADF" },
            { "FoundGreen", "#277A3E" }, { "TintBlueBg", "#E4EEF7" }, { "TintOrangeBg", "#F7EDE3" }, { "TintGreenBg", "#E6F0E9" },
        };

        public static readonly string[] Modes = { "auto", "dark", "light" };

        /// <summary>The palette last applied, for converters that pick a brush at conversion time.</summary>
        public static Dictionary<string, string> Current = Dark;

        /// <summary>'dark' or 'light' from Revit's canvas, then Windows.</summary>
        public static string RevitTheme()
        {
            string system = RevoBIM.Helpers.SystemTheme.Name();
            if (system != null) return system;
            try
            {
                string text = RevitCompat.CanvasTheme().ToString().ToLowerInvariant();
                if (text.Contains("dark")) return "dark";
                if (text.Contains("light")) return "light";
            }
            catch (Exception)
            {
            }
            try
            {
                object value = Registry.GetValue("HKEY_CURRENT_USER\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize", "AppsUseLightTheme", null);
                if (value != null && Convert.ToInt32(value) == 1) return "light";
            }
            catch (Exception)
            {
            }
            return "dark";
        }

        public static string Resolve(string mode)
        {
            if (mode == "light") return "light";
            if (mode == "dark") return "dark";
            return RevitTheme();
        }

        public static string NextMode(string mode)
        {
            int index = Array.IndexOf(Modes, mode);
            return index < 0 ? "dark" : Modes[(index + 1) % Modes.Length];
        }

        public static string Label(string mode)
        {
            if (mode == "auto") return "Theme: Auto (" + Resolve(mode) + ")";
            if (mode == "light") return "Theme: Light";
            return "Theme: Dark";
        }

        public static Brush BrushOf(string hex)
        {
            try
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                brush.Freeze();
                return brush;
            }
            catch (Exception)
            {
                return Brushes.Gray;
            }
        }

        /// <summary>A brush from the active palette by key, at conversion time.</summary>
        public static Brush PaletteBrush(string key)
        {
            string hex;
            return key != null && Current.TryGetValue(key, out hex) ? BrushOf(hex) : Brushes.Transparent;
        }

        /// <summary>The palette written straight onto window.Resources, in front of the merged theme - swappable on an open window.</summary>
        public static string Apply(FrameworkElement window, string mode)
        {
            string resolved = Resolve(mode);
            Dictionary<string, string> palette = resolved == "light" ? Light : Dark;
            Current = palette;
            foreach (var pair in palette)
            {
                try
                {
                    window.Resources[pair.Key] = BrushOf(pair.Value);
                }
                catch (Exception)
                {
                }
            }
            return resolved;
        }

        // ====================== loading ======================

        public static Window LoadWindow(string fileName, string mode)
        {
            var window = (Window)XamlReader.Parse(XamlLoader.ReadResource(Prefix + fileName));
            var dictionary = (ResourceDictionary)XamlReader.Parse(XamlLoader.ReadResource(Prefix + "Theme.xaml"));
            window.Resources.MergedDictionaries.Add(dictionary);
            Apply(window, mode);
            return window;
        }

        public static bool LoadIcon(Image image)
        {
            if (image == null) return false;
            try
            {
                using (Stream stream = typeof(ShtmUi).Assembly.GetManifestResourceStream("RevoBIM.Resources.SheetManager.icon.png"))
                {
                    if (stream == null) return false;
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    image.Source = bitmap;
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The logo and version every window opens with; the easter egg only on the tool's own windows (main and Duplicate).</summary>
        public static void Dress(Window window, Func<string> mode, bool egg = false)
        {
            LoadIcon(window.FindName("LogoImage") as Image);
            var version = window.FindName("VersionText") as TextBlock;
            if (version != null) version.Text = "v" + ShtmCore.Version;
            if (!egg) return;
            try
            {
                var logo = window.FindName("LogoHost") as UIElement;
                if (logo != null) EggHook.Attach(window, () => Resolve(mode == null ? "auto" : mode()), logo);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Every WPF handler goes through this: an exception is logged, never silent, never fatal.</summary>
        public static void Safe(Action action)
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                ShtmCore.Log(error.ToString());
            }
        }

        public static RoutedEventHandler Click(Action action)
        {
            return (s, e) => Safe(action);
        }

        // ====================== work area ======================

        /// <summary>The working area of the screen the window is on, in WPF units: left, top, width, height.</summary>
        public static double[] WorkArea(Window window)
        {
            try
            {
                double left, top, right, bottom;
                RevoChrome.WorkArea(window, out left, out top, out right, out bottom);
                return new[] { left, top, right - left, bottom - top };
            }
            catch (Exception)
            {
                Rect area = SystemParameters.WorkArea;
                return new[] { area.Left, area.Top, area.Width, area.Height };
            }
        }

        // ====================== chrome ======================

        /// <summary>Borderless window: drag, resize grips, full screen by bounds, double-click edges for full height, the drawer.</summary>
        public sealed class Chrome
        {
            public readonly Window Window;
            private readonly FrameworkElement header;
            private readonly Action onClose;
            public bool Full;
            public double[] Saved;
            private double[] tallSaved;
            public readonly Drawer Drawer;

            public Chrome(Window window, FrameworkElement header = null, Action onClose = null, bool resizable = true, Func<bool> busy = null)
            {
                Window = window;
                this.header = header ?? window.FindName("HeaderBar") as FrameworkElement;
                this.onClose = onClose;
                if (this.header != null) this.header.MouseLeftButtonDown += (s, e) => Safe(() => OnDrag(e));
                var close = window.FindName("CloseBtn") as Button;
                if (close != null) close.Click += Click(Close);
                var full = window.FindName("FullBtn") as Button;
                if (full != null) full.Click += Click(ToggleFull);
                window.KeyDown += (s, e) => Safe(() =>
                {
                    if (e.Key == Key.F11) ToggleFull();
                    else if (e.Key == Key.Escape && Full) ToggleFull();
                });
                if (resizable) Grips();
                var shrink = window.FindName("ShrinkBtn") as Button;
                if (shrink != null && this.header != null) Drawer = new Drawer(window, this.header, shrink, this, busy);
            }

            public bool Parked()
            {
                return Drawer != null && Drawer.Parked;
            }

            private void Grips()
            {
                var pairs = new[]
                {
                    Tuple.Create("GripL", -1, 0), Tuple.Create("GripR", 1, 0), Tuple.Create("GripT", 0, -1), Tuple.Create("GripB", 0, 1),
                    Tuple.Create("GripTL", -1, -1), Tuple.Create("GripTR", 1, -1), Tuple.Create("GripBL", -1, 1), Tuple.Create("GripBR", 1, 1),
                };
                foreach (var pair in pairs)
                {
                    var grip = Window.FindName(pair.Item1) as Thumb;
                    if (grip == null) continue;
                    int dx = pair.Item2, dy = pair.Item3;
                    grip.DragDelta += (s, e) => Safe(() => OnGrip(dx, dy, e));
                    if (pair.Item1 == "GripT" || pair.Item1 == "GripB")
                        grip.PreviewMouseLeftButtonDown += (s, e) => Safe(() =>
                        {
                            if (e.ClickCount == 2)
                            {
                                ToggleTall();
                                e.Handled = true;
                            }
                        });
                }
            }

            /// <summary>Full height of its screen, keeping width and where it sits across; the next double click puts it back.</summary>
            public void ToggleTall()
            {
                if (Parked())
                {
                    Drawer.Open();
                    return;
                }
                if (Full) ToggleFull();
                double[] area = WorkArea(Window);
                double[] placed = ShtmCore.FullHeight(area[1], area[3], Window.Top, Window.ActualHeight, ref tallSaved);
                Window.SizeToContent = SizeToContent.Manual;
                Window.Top = placed[0];
                Window.Height = Math.Max(placed[1], Window.MinHeight);
            }

            private void OnGrip(int dx, int dy, DragDeltaEventArgs e)
            {
                if (Full || Parked()) return;
                if (Math.Abs(e.HorizontalChange) > 2 || Math.Abs(e.VerticalChange) > 2) tallSaved = null;
                Window w = Window;
                if (double.IsNaN(w.Width)) w.Width = w.ActualWidth;
                if (double.IsNaN(w.Height)) w.Height = w.ActualHeight;
                if (dx < 0)
                {
                    double width = w.Width - e.HorizontalChange;
                    if (width >= w.MinWidth)
                    {
                        w.Left += e.HorizontalChange;
                        w.Width = width;
                    }
                }
                else if (dx > 0)
                {
                    double width = w.Width + e.HorizontalChange;
                    if (width >= w.MinWidth) w.Width = width;
                }
                if (dy < 0)
                {
                    double height = w.Height - e.VerticalChange;
                    if (height >= w.MinHeight)
                    {
                        w.Top += e.VerticalChange;
                        w.Height = height;
                    }
                }
                else if (dy > 0)
                {
                    double height = w.Height + e.VerticalChange;
                    if (height >= w.MinHeight) w.Height = height;
                }
            }

            private void OnDrag(MouseButtonEventArgs e)
            {
                if (Parked())
                {
                    // a parked bar drags, and a double click brings the window back; it does not drag mid-job
                    if (e.ClickCount == 2) Drawer.Open();
                    else if (!Drawer.IsBusy()) TryDrag();
                    return;
                }
                if (e.ClickCount == 2)
                {
                    ToggleFull();
                    return;
                }
                if (Full) ToggleFull();
                TryDrag();
            }

            private void TryDrag()
            {
                try
                {
                    if (Mouse.LeftButton == MouseButtonState.Pressed) Window.DragMove();
                }
                catch (Exception)
                {
                }
            }

            public void ToggleFull()
            {
                Window w = Window;
                if (Parked())
                {
                    Drawer.Open();
                    return;
                }
                if (Full)
                {
                    if (Saved != null)
                    {
                        w.Left = Saved[0];
                        w.Top = Saved[1];
                        w.Width = Saved[2];
                        w.Height = Saved[3];
                    }
                    Full = false;
                    return;
                }
                Saved = new[] { w.Left, w.Top, double.IsNaN(w.Width) ? w.ActualWidth : w.Width, double.IsNaN(w.Height) ? w.ActualHeight : w.Height };
                double[] area = WorkArea(w);
                w.SizeToContent = SizeToContent.Manual;
                w.Left = area[0];
                w.Top = area[1];
                w.Width = area[2];
                w.Height = area[3];
                Full = true;
            }

            public void Close()
            {
                if (onClose != null)
                {
                    try
                    {
                        onClose();
                    }
                    catch (Exception)
                    {
                    }
                }
                try
                {
                    Window.Close();
                }
                catch (Exception)
                {
                }
            }
        }

        // ====================== shrink to taskbar ======================
        //
        // Every window the tool opens carries a shrink button: pressed, the window slides down like a drawer until only its header
        // floats just clear of the taskbar; the button turns into a green up arrow that slides it back (Ctrl+Shift+H does both).
        // Eased by hand on a DispatcherTimer, never a Storyboard; only Top moves, the body pinned at its full height. The main window and
        // whatever it has open park as one group, stacked in slots, and come back as one.

        private static readonly List<Drawer> Drawers = new List<Drawer>();

        private static Drawer DrawerOf(Window window)
        {
            return window == null ? null : Drawers.FirstOrDefault(d => ReferenceEquals(d.Window, window));
        }

        private static Window RootWindow(Window window)
        {
            Window root = window;
            for (int i = 0; i < 10; i++)
            {
                Window owner = null;
                try
                {
                    owner = root.Owner;
                }
                catch (Exception)
                {
                }
                if (owner == null || DrawerOf(owner) == null) return root;
                root = owner;
            }
            return root;
        }

        private static List<Drawer> Group(Drawer drawer)
        {
            Window root = RootWindow(drawer.Window);
            var members = new List<Drawer>();
            foreach (Drawer other in Drawers.ToList())
            {
                try
                {
                    if (!other.Window.IsVisible && !ReferenceEquals(other, drawer)) continue;
                    if (ReferenceEquals(RootWindow(other.Window), root)) members.Add(other);
                }
                catch (Exception)
                {
                }
            }
            return members.OrderBy(d => ReferenceEquals(d.Window, root) ? 0 : 1).ToList();
        }

        /// <summary>Before a window is given an owner: a parked owner's group opens at once, so a prompt does not land off screen.</summary>
        public static void BringBack(Window owner)
        {
            Drawer drawer = DrawerOf(owner);
            if (drawer != null && drawer.Parked)
                foreach (Drawer member in Group(drawer)) member.OpenNow();
        }

        public sealed class Drawer
        {
            public readonly Window Window;
            private readonly FrameworkElement header;
            private readonly Button button;
            private readonly Chrome chrome;
            private readonly Func<bool> busy;
            public bool Parked, Sliding;
            public int? Slot;
            public double Bar;
            private double parkedAt;
            private double savedTop, savedHeight, savedMinHeight, savedRootHeight = double.NaN;
            private SizeToContent savedSizeToContent;
            private VerticalAlignment savedRootAlign = VerticalAlignment.Stretch;
            private bool hasSaved;
            private DispatcherTimer timer;

            public Drawer(Window window, FrameworkElement header, Button button, Chrome chrome, Func<bool> busy)
            {
                Window = window;
                this.header = header;
                this.button = button;
                this.chrome = chrome;
                this.busy = busy;
                Drawers.Add(this);
                button.Click += Click(Toggle);
                window.PreviewKeyDown += (s, e) => Safe(() => Keys(e));
                window.Closed += (s, e) => Safe(OnClosed);
                Paint();
            }

            private void Paint()
            {
                try
                {
                    button.Tag = Parked ? "shrunk" : "";
                    button.ToolTip = Parked ? "Bring the window back (Ctrl+Shift+H)" : "Shrink to the taskbar so Revit can be seen (Ctrl+Shift+H)";
                }
                catch (Exception)
                {
                }
            }

            public bool IsBusy()
            {
                try
                {
                    return busy != null && busy();
                }
                catch (Exception)
                {
                    return false;
                }
            }

            public void Toggle()
            {
                if (Sliding) return;
                if (Parked) Open();
                else Shrink();
            }

            private void Keys(KeyEventArgs e)
            {
                ModifierKeys wanted = ModifierKeys.Control | ModifierKeys.Shift;
                if ((Keyboard.Modifiers & wanted) == wanted && e.Key == Key.H)
                {
                    Toggle();
                    e.Handled = true;
                    return;
                }
                if (!Parked) return;
                // parked: Esc, Enter and F11 bring it back; nothing else gets through to a text box out of sight; Alt is Windows'
                if (e.Key == Key.Escape || e.Key == Key.Enter || e.Key == Key.Return || e.Key == Key.F11) Open();
                else if (e.Key == Key.System) return;
                e.Handled = true;
            }

            public void Shrink()
            {
                foreach (Drawer member in Group(this))
                    if (!member.Parked && !member.Sliding) member.Park();
            }

            public void Open()
            {
                foreach (Drawer member in Group(this))
                    if (member.Parked && !member.Sliding) member.Unpark(false);
            }

            public void OpenNow()
            {
                if (Parked || Sliding) Unpark(true);
            }

            private double BarHeight()
            {
                double offset = 1.0;
                try
                {
                    offset = Math.Max(0.0, header.TranslatePoint(new Point(0, 0), Window).Y);
                }
                catch (Exception)
                {
                }
                return header.ActualHeight + 2 * offset;
            }

            private void Park()
            {
                Window w = Window;
                double height = w.ActualHeight;
                if (chrome != null && chrome.Full)
                {
                    try
                    {
                        double[] kept = chrome.Saved;
                        chrome.ToggleFull();
                        if (kept != null) height = kept[3];
                    }
                    catch (Exception)
                    {
                    }
                }
                var root = w.Content as FrameworkElement;
                savedTop = w.Top;
                savedHeight = height;
                savedMinHeight = w.MinHeight;
                savedSizeToContent = w.SizeToContent;
                savedRootHeight = root != null ? root.Height : double.NaN;
                savedRootAlign = root != null ? root.VerticalAlignment : VerticalAlignment.Stretch;
                hasSaved = true;
                Bar = BarHeight();
                Slot = ShtmCore.FreeSlot(Drawers.Where(d => !ReferenceEquals(d, this) && d.Slot != null).Select(d => d.Slot.Value));
                double[] area = WorkArea(w);
                var below = new List<double>();
                for (int lower = 0; lower < Slot.Value; lower++)
                    foreach (Drawer other in Drawers)
                        if (!ReferenceEquals(other, this) && other.Slot == lower) below.Add(other.Bar);
                parkedAt = ShtmCore.ParkedTop(area[1], area[3], Bar, below);
                Release();
                try
                {
                    w.SizeToContent = SizeToContent.Manual;
                    w.MinHeight = 0;
                    w.Height = savedHeight;
                    if (root != null)
                    {
                        root.Height = root.ActualHeight;
                        root.VerticalAlignment = VerticalAlignment.Top;
                    }
                }
                catch (Exception error)
                {
                    ShtmCore.Log("drawer: could not pin the body\n" + error);
                }
                SetGrips(false);
                Parked = true;
                Paint();
                Slide(w.Top, parkedAt, () =>
                {
                    try
                    {
                        Window.Height = Bar;
                    }
                    catch (Exception)
                    {
                    }
                });
            }

            private void Stop()
            {
                if (timer != null)
                {
                    try
                    {
                        timer.Stop();
                    }
                    catch (Exception)
                    {
                    }
                }
                Sliding = false;
            }

            private void Unpark(bool instant)
            {
                Stop();
                Window w = Window;
                double[] area = WorkArea(w);
                double full = hasSaved ? savedHeight : w.ActualHeight;
                double target = ShtmCore.OpenedTop(hasSaved ? savedTop : w.Top, full, parkedAt, w.Top, area[1], area[3]);
                Release();
                try
                {
                    w.Height = full;
                }
                catch (Exception)
                {
                }
                Parked = false;
                Slot = null;
                Paint();
                if (instant)
                {
                    w.Top = target;
                    LandedUp();
                    return;
                }
                Slide(w.Top, target, LandedUp);
            }

            private void LandedUp()
            {
                Window w = Window;
                var root = w.Content as FrameworkElement;
                try
                {
                    if (root != null)
                    {
                        root.Height = savedRootHeight;
                        root.VerticalAlignment = savedRootAlign;
                    }
                }
                catch (Exception)
                {
                }
                try
                {
                    w.MinHeight = savedMinHeight;
                }
                catch (Exception)
                {
                }
                try
                {
                    if (hasSaved) w.SizeToContent = savedSizeToContent;
                }
                catch (Exception)
                {
                }
                SetGrips(true);
            }

            private void SetGrips(bool live)
            {
                foreach (string name in new[] { "GripL", "GripR", "GripT", "GripB", "GripTL", "GripTR", "GripBL", "GripBR", "GripLayer" })
                {
                    try
                    {
                        var grip = Window.FindName(name) as UIElement;
                        if (grip != null) grip.IsHitTestVisible = live;
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            /// <summary>Nothing may hold Top or Height: a held animation outranks every later assignment.</summary>
            private void Release()
            {
                try
                {
                    Window.BeginAnimation(Window.TopProperty, null);
                }
                catch (Exception)
                {
                }
                try
                {
                    Window.BeginAnimation(FrameworkElement.HeightProperty, null);
                }
                catch (Exception)
                {
                }
            }

            private void Slide(double start, double end, Action landed)
            {
                Stop();
                Sliding = true;
                DateTime began = DateTime.Now;
                var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ShtmCore.DrawerTickMs) };
                timer = tick;
                Action finish = () =>
                {
                    tick.Stop();
                    Sliding = false;
                    try
                    {
                        Window.Top = end;
                    }
                    catch (Exception)
                    {
                    }
                    try
                    {
                        landed();
                    }
                    catch (Exception error)
                    {
                        ShtmCore.Log("drawer: landing failed\n" + error);
                    }
                };
                tick.Tick += (s, e) =>
                {
                    try
                    {
                        double progress = (DateTime.Now - began).TotalMilliseconds / ShtmCore.DrawerMs;
                        if (progress >= 1.0)
                        {
                            finish();
                            return;
                        }
                        Window.Top = ShtmCore.Between(start, end, progress);
                    }
                    catch (Exception)
                    {
                        finish();
                    }
                };
                try
                {
                    tick.Start();
                }
                catch (Exception)
                {
                    finish();
                }
            }

            /// <summary>A parked window closing frees its slot and brings back the rest of its group.</summary>
            private void OnClosed()
            {
                bool wasParked = Parked;
                Parked = false;
                Slot = null;
                try
                {
                    if (timer != null) timer.Stop();
                }
                catch (Exception)
                {
                }
                Drawers.Remove(this);
                if (!wasParked) return;
                Window owner = null;
                try
                {
                    owner = Window.Owner;
                }
                catch (Exception)
                {
                }
                BringBack(owner);
            }
        }

        // ====================== prompts ======================

        /// <summary>Owns a window to another (bringing a parked owner back first).</summary>
        public static void OwnTo(Window window, Window owner)
        {
            if (owner == null) return;
            try
            {
                BringBack(owner);
                window.Owner = owner;
            }
            catch (Exception)
            {
            }
        }

        public sealed class Prompt
        {
            public readonly Window Window;
            private readonly Window owner;
            public int Result;

            public Prompt(string mode, Window owner)
            {
                Window = LoadWindow("ShtmPrompt.xaml", mode);
                this.owner = owner;
                new Chrome(Window);
                Dress(Window, () => mode);
            }

            public int Show(string subtitle, string body, IList<string> buttons = null, double? width = null, double? height = null)
            {
                buttons = buttons ?? new[] { "OK" };
                ((TextBlock)Window.FindName("SubTitle")).Text = subtitle;
                ((TextBlock)Window.FindName("BodyText")).Text = body;
                string[] names = { "FirstBtn", "SecondBtn", "ThirdBtn" };
                for (int index = 0; index < names.Length; index++)
                {
                    var button = (Button)Window.FindName(names[index]);
                    if (index < buttons.Count)
                    {
                        button.Content = buttons[index];
                        button.Visibility = Visibility.Visible;
                        int picked = index;
                        button.Click += (s, e) => Safe(() =>
                        {
                            Result = picked;
                            Window.Close();
                        });
                    }
                    else
                    {
                        button.Visibility = Visibility.Collapsed;
                    }
                }
                if (width != null) Window.Width = width.Value;
                if (height != null) Window.Height = height.Value;
                OwnTo(Window, owner);
                Window.ShowDialog();
                return Result;
            }
        }

        public static int Message(string mode, Window owner, string subtitle, string body, IList<string> buttons = null, double? width = null,
                                  double? height = null)
        {
            try
            {
                return new Prompt(mode, owner).Show(subtitle, body, buttons, width, height);
            }
            catch (Exception error)
            {
                ShtmCore.Log("the themed prompt failed:\n" + error);
                try
                {
                    TaskDialog.Show("RevoBIM Sheet Manager", subtitle + "\n\n" + body);
                }
                catch (Exception)
                {
                }
                return 0;
            }
        }

        /// <summary>A prompt that will not open falls back to Revit's own, so a broken window never answers no.</summary>
        public static bool Confirm(string mode, Window owner, string subtitle, string body, string yes = "Go ahead", string no = "Cancel")
        {
            try
            {
                return new Prompt(mode, owner).Show(subtitle, body, new[] { yes, no }) == 0;
            }
            catch (Exception error)
            {
                ShtmCore.Log("the themed confirm failed:\n" + error);
                try
                {
                    var dialog = new TaskDialog("RevoBIM Sheet Manager")
                    {
                        MainInstruction = subtitle, MainContent = body, CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    };
                    return dialog.Show() == TaskDialogResult.Yes;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        /// <summary>A typed answer: the text, trimmed, or null when cancelled or blank. Enter answers, Esc cancels.</summary>
        public static string AskText(string mode, Window owner, string subtitle, string body, string initial = "", string ok = "OK")
        {
            var prompt = new Prompt(mode, owner);
            var box = (TextBox)prompt.Window.FindName("InputBox");
            box.Visibility = Visibility.Visible;
            box.Text = initial ?? "";
            box.PreviewKeyDown += (s, e) => Safe(() =>
            {
                if (e.Key == Key.Enter || e.Key == Key.Return)
                {
                    prompt.Result = 0;
                    prompt.Window.Close();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape)
                {
                    prompt.Result = 1;
                    prompt.Window.Close();
                    e.Handled = true;
                }
            });
            prompt.Window.ContentRendered += (s, e) => Safe(() =>
            {
                box.Focus();
                box.SelectAll();
            });
            prompt.Result = 1;
            int lines = (body ?? "").Split('\n').Length + (body ?? "").Length / 70;
            int answer = prompt.Show(subtitle, body, new[] { ok, "Cancel" }, 520, Math.Min(520, 230 + 20 * lines));
            string text = (box.Text ?? "").Trim();
            if (answer != 0 || text.Length == 0) return null;
            return text;
        }

        /// <summary>The themed prompt with a list in it; the picked option, or null.</summary>
        public static string Choose(string mode, Window owner, string subtitle, string body, IList<string> options, IList<string> buttons = null)
        {
            var prompt = new Prompt(mode, owner);
            var bodyText = (TextBlock)prompt.Window.FindName("BodyText");
            var holder = bodyText.Parent as Panel;
            var listing = new ListBox { MaxHeight = 320, Margin = new Thickness(0, 10, 0, 0) };
            Styled(listing, "Lst.Flat");
            foreach (string option in options)
            {
                var item = new ListBoxItem { Content = option };
                Styled(item, "Lst.Item");
                listing.Items.Add(item);
            }
            if (listing.Items.Count > 0) listing.SelectedIndex = 0;
            if (holder == null) return null;
            holder.Children.Insert(1, listing);
            int index = prompt.Show(subtitle, body, buttons ?? new[] { "Open", "Not now" }, 520, 420);
            if (index != 0) return null;
            var picked = listing.SelectedItem as ListBoxItem;
            return picked == null ? null : picked.Content as string;
        }

        // ====================== small composites ======================

        public static T Styled<T>(T element, string key) where T : FrameworkElement
        {
            try
            {
                element.SetResourceReference(FrameworkElement.StyleProperty, key);
            }
            catch (Exception)
            {
            }
            return element;
        }

        public static TextBlock TextBlockOf(string text, string style = "Lbl.Body", Thickness? margin = null)
        {
            var block = new TextBlock { Text = text ?? "" };
            Styled(block, style);
            if (margin != null) block.Margin = margin.Value;
            return block;
        }

        public static TextBox TextBoxOf(string tag = "", double? width = null, string style = "Txt.Field")
        {
            var box = new TextBox { Tag = tag };
            Styled(box, style);
            if (width != null) box.Width = width.Value;
            return box;
        }

        public static Button ButtonOf(object content, string style = "Btn.Flat", Thickness? margin = null, double? width = null)
        {
            var element = new Button { Content = content };
            Styled(element, style);
            if (margin != null) element.Margin = margin.Value;
            if (width != null) element.Width = width.Value;
            return element;
        }

        public static CheckBox CheckBoxOf(object content, bool isChecked = false)
        {
            var box = new CheckBox { Content = content, IsChecked = isChecked };
            Styled(box, "Chk.Flat");
            return box;
        }

        public static ComboBoxItem ComboItem(string text)
        {
            var item = new ComboBoxItem { Content = text };
            Styled(item, "Cmb.Item");
            return item;
        }

        public static ComboBox Combo(IList<string> items, string selected, double height = double.NaN)
        {
            var box = new ComboBox();
            Styled(box, "Cmb.Flat");
            foreach (string item in items) box.Items.Add(ComboItem(item));
            int index = selected == null ? -1 : items.IndexOf(selected);
            if (index >= 0) box.SelectedIndex = index;
            if (!double.IsNaN(height)) box.Height = height;
            return box;
        }

        public static string ComboText(ComboBox box)
        {
            try
            {
                var item = box.SelectedItem as ComboBoxItem;
                return item == null ? (box.SelectedItem as string ?? "") : item.Content as string ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>A column from "auto", "*" / "2*", a number, or null (one star).</summary>
        public static ColumnDefinition Column(object width)
        {
            var definition = new ColumnDefinition();
            if (width == null)
            {
                definition.Width = new GridLength(1, GridUnitType.Star);
                return definition;
            }
            if (width is double || width is int)
            {
                definition.Width = new GridLength(Convert.ToDouble(width));
                return definition;
            }
            string text = width.ToString();
            if (text == "auto") definition.Width = GridLength.Auto;
            else if (text.EndsWith("*", StringComparison.Ordinal))
                definition.Width = new GridLength(text.Length > 1 ? double.Parse(text.Substring(0, text.Length - 1), System.Globalization.CultureInfo.InvariantCulture) : 1.0,
                                                  GridUnitType.Star);
            else definition.Width = new GridLength(double.Parse(text, System.Globalization.CultureInfo.InvariantCulture));
            return definition;
        }

        public static RowDefinition AutoRow()
        {
            return new RowDefinition { Height = GridLength.Auto };
        }

        /// <summary>One timer, restarted on every keystroke.</summary>
        public static DispatcherTimer Debounce(int milliseconds, Action action)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                Safe(action);
            };
            return timer;
        }

        public static void Restart(DispatcherTimer timer)
        {
            timer.Stop();
            timer.Start();
        }

        /// <summary>Let a window repaint while Revit is busy in an external event - only between transactions.</summary>
        public static void Pump(Dispatcher dispatcher)
        {
            try
            {
                dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Walk up from a click to the DataGridRow, falling back to the logical parent for content elements.</summary>
        public static DataGridRow HitRow(object source)
        {
            var node = source as DependencyObject;
            for (int step = 0; step < 60 && node != null; step++)
            {
                var row = node as DataGridRow;
                if (row != null) return row;
                DependencyObject parent = null;
                try
                {
                    if (node is Visual || node is System.Windows.Media.Media3D.Visual3D) parent = VisualTreeHelper.GetParent(node);
                }
                catch (Exception)
                {
                }
                if (parent == null) parent = LogicalTreeHelper.GetParent(node);
                if (parent == null)
                {
                    var fe = node as FrameworkElement;
                    if (fe != null) parent = fe.TemplatedParent;
                    var fce = node as FrameworkContentElement;
                    if (parent == null && fce != null) parent = fce.Parent ?? fce.TemplatedParent;
                }
                node = parent;
            }
            return null;
        }

        public static T Find<T>(Window window, string name) where T : class
        {
            return window.FindName(name) as T;
        }
    }

    /// <summary>
    /// A text box with a caret that drops a searchable list. Free mode picks or types; strict mode (a parameter, a template) is read
    /// only and the list is the only answer (shtm_ui.ValuePicker).
    /// </summary>
    public sealed class ShtmValuePicker
    {
        public readonly Grid Root = new Grid();
        public readonly TextBox Box;
        public readonly Button Caret;
        private readonly Popup popup = new Popup();
        private readonly TextBox search;
        private readonly ListBox list = new ListBox();
        private List<string> values;
        private readonly bool strict;
        private readonly Action<string> onPick;

        public ShtmValuePicker(IEnumerable<string> values, string text = "", double? width = null, string placeholder = null, bool strict = false,
                               Action<string> onPick = null)
        {
            this.values = values.ToList();
            this.strict = strict;
            this.onPick = onPick;
            Root.ColumnDefinitions.Add(ShtmUi.Column("*"));
            Root.ColumnDefinitions.Add(ShtmUi.Column("auto"));
            if (width != null) Root.Width = width.Value;
            Box = ShtmUi.TextBoxOf(placeholder ?? (strict ? "pick one" : "type a value or pick one"));
            Box.Text = text ?? "";
            if (strict)
            {
                Box.IsReadOnly = true;
                Box.Cursor = Cursors.Hand;
                Box.PreviewMouseLeftButtonDown += (s, e) => ShtmUi.Safe(Open);
            }
            Grid.SetColumn(Box, 0);
            Root.Children.Add(Box);
            Caret = ShtmUi.ButtonOf("\u25BE", "Btn.Flat", new Thickness(4, 0, 0, 0), 30);
            Grid.SetColumn(Caret, 1);
            Root.Children.Add(Caret);

            popup.Placement = PlacementMode.Bottom;
            popup.PlacementTarget = Box;
            popup.StaysOpen = false;
            popup.AllowsTransparency = true;
            var shell = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), MinWidth = 240, Padding = new Thickness(6) };
            shell.SetResourceReference(Border.BackgroundProperty, "CardBg");
            shell.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
            var body = new StackPanel();
            search = ShtmUi.TextBoxOf("search", null, "Txt.Small");
            body.Children.Add(search);
            ShtmUi.Styled(list, "Lst.Flat");
            list.MaxHeight = 260;
            list.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(list);
            shell.Child = body;
            popup.Child = shell;
            Root.Children.Add(popup);

            Caret.Click += ShtmUi.Click(Open);
            list.SelectionChanged += (s, e) => ShtmUi.Safe(Pick);
            search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, e) => ShtmUi.Safe(() => Fill(search.Text)));
            Fill();
        }

        public string Text
        {
            get { return Box.Text ?? ""; }
            set { Box.Text = value ?? ""; }
        }

        public void Fill(string needle = "")
        {
            list.Items.Clear();
            needle = (needle ?? "").Trim().ToLowerInvariant();
            foreach (string value in values)
            {
                string label = value ?? "";
                if (needle.Length > 0 && !label.ToLowerInvariant().Contains(needle)) continue;
                var item = new ListBoxItem { Content = label };
                ShtmUi.Styled(item, "Lst.Item");
                list.Items.Add(item);
            }
            if (list.Items.Count == 0)
            {
                var item = new ListBoxItem { Content = "nothing matches that", IsEnabled = false };
                ShtmUi.Styled(item, "Lst.Item");
                list.Items.Add(item);
            }
        }

        public void SetValues(IEnumerable<string> fresh, bool keep = true)
        {
            string held = Text;
            values = fresh.ToList();
            Fill(search.Text ?? "");
            if (keep && values.Contains(held)) Box.Text = held;
            else if (keep && !strict) Box.Text = held;
            else Box.Text = "";
        }

        private void Open()
        {
            popup.IsOpen = !popup.IsOpen;
            if (!popup.IsOpen) return;
            search.Text = "";
            Fill();
            try
            {
                search.Focus();
            }
            catch (Exception)
            {
            }
        }

        private bool picking;

        private void Pick()
        {
            if (picking) return;
            var item = list.SelectedItem as ListBoxItem;
            if (item != null && item.IsEnabled)
            {
                Box.Text = item.Content as string ?? "";
                if (onPick != null) onPick(Box.Text);
            }
            popup.IsOpen = false;
            picking = true;
            try
            {
                list.SelectedIndex = -1;
            }
            finally
            {
                picking = false;
            }
        }
    }
}
