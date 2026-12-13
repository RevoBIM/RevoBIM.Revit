using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.TagAll;

using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Path = System.Windows.Shapes.Path;
using Shape = System.Windows.Shapes.Shape;

namespace RevoBIM.UI.TagAll
{
    /// <summary>WPF plumbing shared by every Tag All window (port of tagall_ui.py and theme.py).</summary>
    internal static class TaUi
    {
        private const string Prefix = "RevoBIM.UI.TagAll.Layouts.";

        /// <summary>Parse the layout, merge Theme.xaml after it, then write the palette.</summary>
        public static Window LoadWindow(string file, string mode)
        {
            Window window = XamlLoader.Load<Window>(Prefix + file, new Dictionary<string, Action<object, EventArgs>>());
            var theme = XamlReader.Parse(XamlLoader.ReadResource(Prefix + "Theme.xaml")) as ResourceDictionary;
            if (theme != null) window.Resources.MergedDictionaries.Add(theme);
            Apply(window, Resolve(mode));
            return window;
        }

        public static bool? CanvasDark()
        {
            bool? system = RevoBIM.Helpers.SystemTheme.IsDark();
            if (system != null) return system;
            try
            {
                return RevitCompat.CanvasTheme() == UITheme.Dark;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string Resolve(string mode)
        {
            return TaCore.ResolveTheme(mode, CanvasDark());
        }

        /// <summary>Write the named palette onto the window's own resources, in front of the merged Theme.xaml.</summary>
        public static void Apply(FrameworkElement target, string name)
        {
            foreach (KeyValuePair<string, string> entry in TaCore.Palette(name))
            {
                try
                {
                    var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(entry.Value));
                    brush.Freeze();
                    target.Resources[entry.Key] = brush;
                }
                catch (Exception)
                {
                }
            }
        }

        public static void LoadIcon(Image image)
        {
            if (image == null) return;
            try
            {
                using (Stream stream = typeof(TaUi).Assembly.GetManifestResourceStream("RevoBIM.Resources.TagAll.icon.png"))
                {
                    if (stream == null) return;
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.StreamSource = stream;
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.EndInit();
                    bmp.Freeze();
                    image.Source = bmp;
                }
            }
            catch (Exception)
            {
            }
        }

        public static void OwnToRevit(Window window, IntPtr handle)
        {
            try
            {
                if (handle != IntPtr.Zero) new WindowInteropHelper(window).Owner = handle;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Brushes by resource reference, so a palette swap reaches elements built in code.</summary>
        public static void SetBrush(DependencyObject element, DependencyProperty property, string key)
        {
            try
            {
                var fe = element as FrameworkElement;
                if (fe != null) fe.SetResourceReference(property, key);
                else
                {
                    var fce = element as FrameworkContentElement;
                    if (fce != null) fce.SetResourceReference(property, key);
                }
            }
            catch (Exception)
            {
            }
        }

        // ====================== button icons ======================

        public static readonly Dictionary<string, string> Icons = new Dictionary<string, string>
        {
            { "tag", "M1.5,8 L6,3.5 L14.5,3.5 L14.5,12.5 L6,12.5 Z M9,7 L9,9" },
            { "tag_all", "M1.5,8 L6,3.5 L14.5,3.5 L14.5,12.5 L6,12.5 Z M7.5,8 L9.5,10 L12.5,6" },
            { "refresh", "M13,8 A5,5 0 1 1 11.5,4.4 M11.8,1.5 L11.8,4.6 L8.7,4.6" },
            { "add", "M8,2.5 L8,13.5 M2.5,8 L13.5,8" },
            { "remove", "M3,8 L13,8" },
            { "clear", "M2.5,4.5 L13.5,4.5 M6,4.5 L6,2.5 L10,2.5 L10,4.5 M4,4.5 L4.8,13.5 L11.2,13.5 L12,4.5" },
            { "tick", "M2.5,8.5 L6.5,12.5 L13.5,4" },
            { "cross", "M3.5,3.5 L12.5,12.5 M12.5,3.5 L3.5,12.5" },
            { "box", "M3,3 L13,3 L13,13 L3,13 Z" },
            { "expand", "M3,4 L8,8 L13,4 M3,9 L8,13 L13,9" },
            { "collapse", "M3,8 L8,4 L13,8 M3,13 L8,9 L13,13" },
            { "pointer", "M4,2 L4,13 L7,10.3 L9.4,14.5 L11.1,13.6 L8.8,9.5 L12.7,9.3 Z" },
            { "link", "M6.5,9.5 L9.5,6.5 M8.2,4.3 L9.4,3.1 A2.4,2.4 0 0 1 12.9,6.6 L11.7,7.8 M7.8,11.7 L6.6,12.9 A2.4,2.4 0 0 1 3.1,9.4 L4.3,8.2" },
            { "eye", "M1.5,8 Q8,1.5 14.5,8 Q8,14.5 1.5,8 Z M8,6 A2,2 0 1 1 7.99,6" },
            { "theme", "M8,2.5 A5.5,5.5 0 1 0 8,13.5 A5.5,5.5 0 1 0 8,2.5 M8,2.5 L8,13.5 M8,5 L11.5,5 M8,8 L13.5,8 M8,11 L11.5,11" },
            { "copy", "M5.5,5.5 L13,5.5 L13,13 L5.5,13 Z M3,10.5 L3,3 L10.5,3" },
            { "sheet", "M3.5,1.5 L10,1.5 L12.5,4 L12.5,14.5 L3.5,14.5 Z M10,1.5 L10,4 L12.5,4" },
            { "views", "M1.5,3.5 L14.5,3.5 L14.5,12.5 L1.5,12.5 Z M1.5,6.5 L14.5,6.5 M5.5,6.5 L5.5,12.5" },
            { "shrink", "M8,2 L8,10 M4.5,6.5 L8,10 L11.5,6.5 M2.5,13.5 L13.5,13.5" },
            { "unshrink", "M2.5,2.5 L13.5,2.5 M8,14 L8,6 M4.5,9.5 L8,6 L11.5,9.5" },
            { "views_sheets", "M2.5,2 L13.5,2 L13.5,14 L2.5,14 Z M4.5,4 L11.5,4 L11.5,9.5 L4.5,9.5 Z M4.5,12 L8.5,12" },
            { "categories", "M2.5,2.5 L7,2.5 L7,6 L2.5,6 Z M4.75,6 L4.75,12 L8.5,12 M4.75,8.5 L8.5,8.5 M8.5,7.25 L13.5,7.25 L13.5,9.75 L8.5,9.75 Z M8.5,10.75 L13.5,10.75 L13.5,13.25 L8.5,13.25 Z" },
            { "chevron_closed", "M6,3.5 L10.5,8 L6,12.5" },
            { "chevron_open", "M3.5,6 L8,10.5 L12.5,6" },
        };

        public static readonly Dictionary<string, string[]> GroupFor = new Dictionary<string, string[]>
        {
            { "ViewsGroupToggle", new[] { "views_sheets", "Views / Sheets" } },
            { "CategoriesGroupToggle", new[] { "categories", "Categories" } },
            { "FamiliesGroupToggle", new[] { "tag", "Families to tag" } },
        };

        public static readonly Dictionary<string, string> IconFor = new Dictionary<string, string>
        {
            { "ThemeChip", "theme" }, { "LinksToggle", "link" }, { "LinksAll", "tick" }, { "LinksNone", "cross" }, { "LinksRefresh", "refresh" },
            { "ExpandAll", "expand" }, { "CollapseAll", "collapse" }, { "AddSelected", "add" }, { "AddFromRevit", "pointer" }, { "ClearTicks", "box" },
            { "ClearTable", "clear" }, { "RemoveHighlighted", "remove" }, { "TagAllButton", "tag_all" }, { "ShrinkButton", "shrink" },
            { "SourceCurrent", "eye" }, { "SourceTicked", "tick" }, { "SourceSheets", "sheet" }, { "YesButton", "tick" }, { "NoButton", "cross" },
            { "CopyButton", "copy" }, { "OkButton", "tick" },
        };

        /// <summary>The icon drawn on a fixed 16x16 canvas in a Viewbox, its stroke bound to the button's Foreground.</summary>
        public static Viewbox IconPath(string icon, Control button, double size = 14)
        {
            var path = new Path
            {
                Data = Geometry.Parse(Icons[icon]), StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
            };
            path.SetBinding(Shape.StrokeProperty, new Binding("Foreground") { Source = button });
            var canvas = new Canvas { Width = 16, Height = 16 };
            canvas.Children.Add(path);
            return new Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        }

        /// <summary>Give a button its icon and a label; the label TextBlock goes on Tag, and changes through SetLabel.</summary>
        public static Button Iconize(Button button, string icon, string label = null, double size = 14)
        {
            if (label == null) label = button.Content as string ?? "";
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(IconPath(icon, button, size));
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            if (label.Length > 0) text.Margin = new Thickness(6, 0, 0, 0);
            panel.Children.Add(text);
            button.Content = panel;
            button.Tag = text;
            return button;
        }

        public static void SetLabel(Button button, string text)
        {
            var label = button == null ? null : button.Tag as TextBlock;
            if (label == null) return;
            label.Text = text ?? "";
            label.Margin = label.Text.Length > 0 ? new Thickness(6, 0, 0, 0) : new Thickness(0);
        }

        public static void IconizeNamed(Window window, params string[] names)
        {
            foreach (KeyValuePair<string, string> entry in IconFor)
            {
                if (names.Length > 0 && !names.Contains(entry.Key)) continue;
                var button = window.FindName(entry.Key) as Button;
                if (button == null) continue;
                try
                {
                    Iconize(button, entry.Value);
                }
                catch (Exception err)
                {
                    TaCore.Log("icon for " + entry.Key + " failed:\n" + err);
                }
            }
        }

        /// <summary>A themed button built in code, with its icon.</summary>
        public static Button IconButton(string icon, string label, string style = null, string tooltip = null, double size = 14)
        {
            var button = new Button();
            if (style != null) button.SetResourceReference(FrameworkElement.StyleProperty, style);
            if (tooltip != null) button.ToolTip = tooltip;
            Iconize(button, icon, label, size);
            return button;
        }

        /// <summary>A group's header button: chevron, the group's icon, its title in the heading style.</summary>
        public static void GroupToggle(Button button, string icon, string title)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(IconPath("chevron_closed", button, 12));
            Viewbox glyph = IconPath(icon, button, 16);
            glyph.Margin = new Thickness(6, 0, 0, 0);
            panel.Children.Add(glyph);
            var text = new TextBlock { Text = title, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(FrameworkElement.StyleProperty, "Heading");
            text.SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground") { Source = button });
            panel.Children.Add(text);
            button.Content = panel;
            button.Tag = text;
        }

        public static void SetGroupOpen(Button button, bool isOpen)
        {
            var panel = button.Content as StackPanel;
            if (panel == null || panel.Children.Count == 0) return;
            panel.Children.RemoveAt(0);
            panel.Children.Insert(0, IconPath(isOpen ? "chevron_open" : "chevron_closed", button, 12));
        }

        /// <summary>Click into a number box and its contents are selected, ready to type over.</summary>
        public static void SelectAllOnFocus(TextBox box)
        {
            if (box == null) return;
            box.GotKeyboardFocus += (s, a) => box.SelectAll();
            box.PreviewMouseLeftButtonDown += (s, a) =>
            {
                if (!box.IsKeyboardFocusWithin)
                {
                    box.Focus();
                    a.Handled = true;
                }
            };
        }

        public static bool ControlHeld() { return (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control; }
        public static bool ShiftHeld() { return (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift; }

        /// <summary>Let WPF repaint. Only ever between transactions.</summary>
        public static void Pump(Window window)
        {
            try
            {
                window.Dispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Run once, after the current event has finished.</summary>
        public static void Later(Window window, Action fn)
        {
            try
            {
                window.Dispatcher.BeginInvoke(DispatcherPriority.Background, fn);
            }
            catch (Exception)
            {
            }
        }

        public static DispatcherTimer Timer(int ms, Action<DispatcherTimer> tick)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, a) => tick(timer);
            timer.Start();
            return timer;
        }

        public static double Now() { return Environment.TickCount; }

        /// <summary>Top and bottom of the working area of the window's own screen, in WPF units.</summary>
        public static void WorkArea(Window window, out double top, out double bottom)
        {
            double l, r;
            RevoChrome.WorkArea(window, out l, out top, out r, out bottom);
        }

        // ====================== guarded handlers ======================

        /// <summary>A failure inside a handler is logged, shown in the status line and in a message, never swallowed.</summary>
        public static void Safe(ITaOwner owner, string label, Action action)
        {
            try
            {
                action();
            }
            catch (Exception err)
            {
                string text = err.ToString();
                TaCore.Log("handler " + label + " failed:\n" + text);
                try
                {
                    if (owner != null) owner.SetStatus(label + " failed - see the log", true);
                }
                catch (Exception)
                {
                }
                try
                {
                    ShowMessage(owner == null ? null : owner.Window, label + " failed",
                                "Something went wrong inside the tool. The traceback is in\n" + TaCore.LogPath() + "\n\n" +
                                (text.Length > 1500 ? text.Substring(text.Length - 1500) : text), owner == null ? TaCore.ThemeAuto : owner.Mode);
                }
                catch (Exception)
                {
                }
            }
        }

        public static void ShowMessage(Window owner, string title, string message, string mode)
        {
            var prompt = new TaPrompt(owner, title, message, mode, "OK", "Close");
            prompt.HideNo();
            prompt.Ask();
        }

        public static bool Ask(Window owner, string title, string message, string mode, string yes = "Continue", string no = "Cancel")
        {
            return new TaPrompt(owner, title, message, mode, yes, no).Ask();
        }

        /// <summary>A dialog opened while its owner is parked opens centred on the screen, not on the bar.</summary>
        public static void CentreIfOwnerParked(Window window, Window owner)
        {
            TaDrawer drawer = TaDrawer.Of(owner);
            if (drawer != null && drawer.Busy) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    /// <summary>What a guarded handler needs from the window it runs in.</summary>
    internal interface ITaOwner
    {
        Window Window { get; }
        string Mode { get; }
        void SetStatus(string text, bool problem = false);
    }

    /// <summary>
    /// Shrink to the taskbar (port of tagall_drawer.py): the window slides down to the bottom of its own screen leaving its header
    /// as a bar; the button turns into a green up arrow. Top and Height are eased on a 15 ms timer. A dialog parks its owner first;
    /// a window parks its open dialogs with it; bars stack.
    /// </summary>
    internal sealed class TaDrawer
    {
        private static readonly List<TaDrawer> Drawers = new List<TaDrawer>();

        public readonly Window Win;
        private readonly Border header;
        private readonly Button button;
        public bool Shrunk, Sliding;
        private double savedLeft, savedTop, savedWidth, savedHeight, savedMinHeight;
        private SizeToContent savedStc;
        private bool hasSaved;
        private int slot = -1;
        private double bar, landedTop;
        private readonly List<KeyValuePair<UIElement, Visibility>> hidden = new List<KeyValuePair<UIElement, Visibility>>();
        private CornerRadius? corner;
        private readonly List<TaDrawer> lifted = new List<TaDrawer>();
        private readonly List<TaDrawer> followers = new List<TaDrawer>();
        private DispatcherTimer timer;

        public TaDrawer(Window window, Border header, Button button)
        {
            Win = window;
            this.header = header;
            this.button = button;
            Drawers.Add(this);
            if (button != null) button.Click += (s, a) => TaUi.Safe(null, "shrink to the taskbar", Toggle);
            window.Closed += (s, a) => Closed();
            Look(false);
        }

        public static TaDrawer Of(Window window)
        {
            if (window == null) return null;
            return Drawers.FirstOrDefault(d => ReferenceEquals(d.Win, window));
        }

        public bool Busy { get { return Shrunk || Sliding; } }

        /// <summary>The window's real size: what it was before it was parked.</summary>
        public void TrueSize(out double width, out double height)
        {
            if (hasSaved && Busy)
            {
                width = savedWidth;
                height = savedHeight;
                return;
            }
            width = Win.Width;
            height = Height(Win);
        }

        private static double Height(Window w)
        {
            double h = w.Height;
            if (!double.IsNaN(h) && h > 0) return h;
            return w.ActualHeight;
        }

        private void Look(bool shrunk)
        {
            if (button == null) return;
            try
            {
                TaUi.Iconize(button, shrunk ? "unshrink" : "shrink", "");
                if (shrunk)
                {
                    button.SetResourceReference(Control.ForegroundProperty, "GreenBrush");
                    button.ToolTip = "Bring the window back (Ctrl+Shift+H)";
                }
                else
                {
                    button.ClearValue(Control.ForegroundProperty);
                    button.ToolTip = "Shrink to the taskbar, to see the model (Ctrl+Shift+H)";
                }
            }
            catch (Exception err)
            {
                TaCore.Log("shrink button look failed:\n" + err);
            }
        }

        public void Toggle()
        {
            if (Shrunk) Expand();
            else Shrink();
        }

        /// <summary>A press on the header: true when the drawer took it (a double-click reopens a bar; nothing acts mid-slide).</summary>
        public bool HeaderDown(int clickCount)
        {
            if (Sliding) return true;
            if (Shrunk && clickCount >= 2)
            {
                Expand();
                return true;
            }
            return false;
        }

        /// <summary>Ctrl+Shift+H toggles; while parked Escape, Enter and F11 reopen the window. True when taken.</summary>
        public bool Key(KeyEventArgs args)
        {
            Key key = args.Key == System.Windows.Input.Key.System ? args.SystemKey : args.Key;
            if (TaUi.ControlHeld() && TaUi.ShiftHeld() && key == System.Windows.Input.Key.H)
            {
                Toggle();
                args.Handled = true;
                return true;
            }
            if (Busy && (key == System.Windows.Input.Key.Escape || key == System.Windows.Input.Key.Enter || key == System.Windows.Input.Key.F11))
            {
                if (Shrunk) Expand();
                args.Handled = true;
                return true;
            }
            return false;
        }

        private double BarHeight()
        {
            double offset = 1.0;
            try
            {
                offset = header.TranslatePoint(new Point(0, 0), Win).Y;
            }
            catch (Exception)
            {
            }
            offset = Math.Max(0.0, Math.Min(12.0, offset));
            return header.ActualHeight + 2.0 * offset;
        }

        private List<UIElement> PartsBeside()
        {
            var output = new List<UIElement>();
            DependencyObject node = header;
            while (node != null)
            {
                var fe = node as FrameworkElement;
                DependencyObject parent = fe == null ? null : fe.Parent;
                if (parent == null || ReferenceEquals(parent, Win)) break;
                var panel = parent as Panel;
                if (panel != null)
                    foreach (UIElement child in panel.Children)
                        if (!ReferenceEquals(child, node)) output.Add(child);
                node = parent;
            }
            return output;
        }

        private void Pin(double height)
        {
            var root = Win.Content as FrameworkElement;
            if (root == null) return;
            root.Height = height;
            root.VerticalAlignment = VerticalAlignment.Top;
        }

        private void Unpin()
        {
            var root = Win.Content as FrameworkElement;
            if (root == null) return;
            root.Height = double.NaN;
            root.VerticalAlignment = VerticalAlignment.Stretch;
        }

        public bool Shrink(bool animate = true)
        {
            if (Busy) return false;
            Window w = Win;
            // busy before anything else, or the dialogs parked below would park this window again, round and round
            Sliding = true;
            savedLeft = w.Left;
            savedTop = w.Top;
            savedWidth = w.Width;
            savedHeight = Height(w);
            savedMinHeight = w.MinHeight;
            savedStc = w.SizeToContent;
            hasSaved = true;
            TaDrawer owner = Of(w.Owner);
            if (owner != null && !owner.Busy)
            {
                owner.Shrink(false);
                lifted.Add(owner);
            }
            foreach (Window ownedWindow in w.OwnedWindows)
            {
                TaDrawer follower = Of(ownedWindow);
                if (follower != null && !follower.Busy)
                {
                    follower.Shrink(false);
                    followers.Add(follower);
                }
            }
            w.SizeToContent = SizeToContent.Manual;
            w.MinHeight = 0;
            bar = BarHeight();
            double top, bottom;
            TaUi.WorkArea(w, out top, out bottom);
            slot = TaCore.FreeSlot(Drawers.Where(d => d != this && d.Busy && d.slot >= 0).Select(d => d.slot));
            landedTop = TaCore.ShrunkTop(top, bottom, bar, slot);
            Pin(savedHeight);
            Slide(w.Top, landedTop, savedHeight, bar, Landed, animate);
            return true;
        }

        private void Landed()
        {
            hidden.Clear();
            foreach (UIElement part in PartsBeside())
            {
                hidden.Add(new KeyValuePair<UIElement, Visibility>(part, part.Visibility));
                part.Visibility = Visibility.Collapsed;
            }
            Unpin();
            corner = header.CornerRadius;
            header.CornerRadius = new CornerRadius(6);
            Win.Height = bar;
            Win.Top = landedTop;
            Sliding = false;
            Shrunk = true;
            Look(true);
        }

        public bool Expand(bool animate = true)
        {
            if (Sliding || !Shrunk) return false;
            Window w = Win;
            double areaTop, areaBottom;
            TaUi.WorkArea(w, out areaTop, out areaBottom);
            double left, top, height;
            TaCore.ExpandGeometry(savedLeft, savedTop, savedHeight, w.Left, w.Top, landedTop, bar, areaTop, areaBottom, out left, out top, out height);
            foreach (KeyValuePair<UIElement, Visibility> part in hidden) part.Key.Visibility = part.Value;
            hidden.Clear();
            if (corner != null) header.CornerRadius = corner.Value;
            corner = null;
            Pin(height);
            Look(false);
            Shrunk = false;
            Sliding = true;
            w.Left = left;
            Slide(w.Top, top, Height(w), height, Opened, animate);
            return true;
        }

        private void Opened()
        {
            Unpin();
            Win.MinHeight = savedMinHeight;
            Win.SizeToContent = savedStc;
            Sliding = false;
            slot = -1;
            try
            {
                Win.Activate();
            }
            catch (Exception)
            {
            }
            var back = lifted.Concat(followers).ToList();
            lifted.Clear();
            followers.Clear();
            foreach (TaDrawer d in back)
                if (d.Shrunk) d.Expand(false);
        }

        /// <summary>Ease Top and Height together, then land exactly on the end values, once.</summary>
        private void Slide(double topFrom, double topTo, double heightFrom, double heightTo, Action done, bool animate)
        {
            bool finished = false;
            Action<DispatcherTimer> finish = t =>
            {
                if (finished) return;
                finished = true;
                try
                {
                    if (t != null) t.Stop();
                }
                catch (Exception)
                {
                }
                StopTimer();
                try
                {
                    Win.Top = topTo;
                    Win.Height = heightTo;
                }
                catch (Exception)
                {
                }
                done();
            };
            if (!animate)
            {
                finish(null);
                return;
            }
            double start = TaUi.Now();
            DispatcherTimer created = TaUi.Timer(TaCore.DrawerTickMs, t =>
            {
                if (finished)
                {
                    t.Stop();
                    return;
                }
                try
                {
                    double progress = (TaUi.Now() - start) / TaCore.DrawerMs;
                    if (progress >= 1.0)
                    {
                        finish(t);
                        return;
                    }
                    Win.Top = TaCore.Tween(topFrom, topTo, progress);
                    Win.Height = TaCore.Tween(heightFrom, heightTo, progress);
                }
                catch (Exception)
                {
                    finish(t);
                }
            });
            if (!finished) timer = created;
        }

        private void StopTimer()
        {
            try
            {
                if (timer != null) timer.Stop();
            }
            catch (Exception)
            {
            }
            timer = null;
        }

        /// <summary>A window closed while parked gives its slot up and brings back the window it parked on its way down.</summary>
        private void Closed()
        {
            StopTimer();
            var back = lifted.ToList();
            lifted.Clear();
            foreach (TaDrawer d in back)
                if (d.Shrunk) d.Expand(false);
            Shrunk = false;
            Sliding = false;
            slot = -1;
            Drawers.Remove(this);
        }
    }

    /// <summary>
    /// Borderless window chrome: drag by the header, resize grips, full screen by bounds, the drawer. While parked or sliding, full
    /// screen and the grips are refused and F11 reopens it.
    /// </summary>
    internal sealed class TaChrome
    {
        private readonly Window window;
        private double[] saved;
        public readonly TaDrawer Drawer;

        public TaChrome(Window window, Border header, IEnumerable<string> gripNames, Button fullButton, Button shrinkButton)
        {
            this.window = window;
            if (shrinkButton != null) Drawer = new TaDrawer(window, header, shrinkButton);
            header.MouseLeftButtonDown += HeaderDown;
            foreach (string name in gripNames)
            {
                var thumb = window.FindName(name) as Thumb;
                if (thumb == null) continue;
                string grip = name;
                thumb.DragDelta += (s, a) =>
                {
                    try
                    {
                        if (Drawer != null && Drawer.Busy) return;
                        if (IsFull) LeaveFull();
                        Resize(grip, a.HorizontalChange, a.VerticalChange);
                    }
                    catch (Exception)
                    {
                    }
                };
                if (TaCore.EdgeFillsScreen(name))
                    thumb.MouseDoubleClick += (s, a) =>
                    {
                        if (Drawer != null && Drawer.Busy) return;
                        ToggleFull();
                        a.Handled = true;
                    };
            }
            if (fullButton != null) fullButton.Click += (s, a) => ToggleFull();
            window.PreviewKeyDown += Key;
        }

        private void HeaderDown(object sender, MouseButtonEventArgs args)
        {
            try
            {
                if (Drawer != null)
                {
                    if (Drawer.HeaderDown(args.ClickCount)) return;
                    if (Drawer.Shrunk)
                    {
                        window.DragMove();
                        return;
                    }
                }
                if (args.ClickCount == 2)
                {
                    ToggleFull();
                    return;
                }
                if (IsFull) LeaveFull();
                window.DragMove();
            }
            catch (Exception)
            {
            }
        }

        private void Key(object sender, KeyEventArgs args)
        {
            try
            {
                if (Drawer != null && Drawer.Key(args)) return;
                if (args.Key == System.Windows.Input.Key.F11)
                {
                    ToggleFull();
                    args.Handled = true;
                }
                else if (args.Key == System.Windows.Input.Key.Escape && IsFull)
                {
                    LeaveFull();
                    args.Handled = true;
                }
            }
            catch (Exception)
            {
            }
        }

        private void Resize(string name, double dx, double dy)
        {
            Window w = window;
            double minW = Math.Max(w.MinWidth, 200.0), minH = Math.Max(w.MinHeight, 150.0);
            string n = name.Substring(4);
            if (n.Contains("E")) w.Width = Math.Max(minW, w.Width + dx);
            if (n.Contains("S")) w.Height = Math.Max(minH, w.Height + dy);
            if (n.Contains("W"))
            {
                double nw = Math.Max(minW, w.Width - dx);
                w.Left += w.Width - nw;
                w.Width = nw;
            }
            if (n.Contains("N"))
            {
                double nh = Math.Max(minH, w.Height - dy);
                w.Top += w.Height - nh;
                w.Height = nh;
            }
        }

        public bool IsFull { get { return saved != null; } }

        public void TrueSize(out double width, out double height)
        {
            if (Drawer != null)
            {
                Drawer.TrueSize(out width, out height);
                return;
            }
            width = window.Width;
            height = window.Height;
        }

        public void ToggleFull()
        {
            if (Drawer != null && Drawer.Busy)
            {
                if (Drawer.Shrunk) Drawer.Expand();
                return;
            }
            if (IsFull) LeaveFull();
            else EnterFull();
        }

        private void EnterFull()
        {
            Window w = window;
            double l, t, r, b;
            RevoChrome.WorkArea(w, out l, out t, out r, out b);
            saved = new[] { w.Left, w.Top, w.Width, w.Height };
            w.Left = l;
            w.Top = t;
            w.Width = r - l;
            w.Height = b - t;
        }

        private void LeaveFull()
        {
            if (saved == null) return;
            double[] s = saved;
            saved = null;
            window.Left = s[0];
            window.Top = s[1];
            window.Width = s[2];
            window.Height = s[3];
        }
    }

    /// <summary>Themed yes/no, modal to its owner, with a drawer (tagall_ui.Prompt). Falls back to a TaskDialog if it cannot show.</summary>
    internal sealed class TaPrompt
    {
        private readonly Window window;
        private readonly TaDrawer drawer;
        private bool answer;
        private readonly string title, message;

        public TaPrompt(Window owner, string title, string message, string mode, string yes = "Continue", string no = "Cancel")
        {
            this.title = title;
            this.message = message;
            window = TaUi.LoadWindow("TagAllPrompt.xaml", mode);
            Window w = window;
            ((TextBlock)w.FindName("ToolTitle")).Text = title;
            ((TextBlock)w.FindName("MessageText")).Text = message;
            TaUi.IconizeNamed(w, "YesButton", "NoButton");
            TaUi.SetLabel((Button)w.FindName("YesButton"), yes);
            TaUi.SetLabel((Button)w.FindName("NoButton"), no);
            ((TextBlock)w.FindName("VersionText")).Text = "v" + TaCore.Version;
            TaUi.LoadIcon(w.FindName("LogoImage") as Image);
            ((Button)w.FindName("YesButton")).Click += (s, a) => Close(true);
            ((Button)w.FindName("NoButton")).Click += (s, a) => Close(false);
            var header = (Border)w.FindName("HeaderBar");
            drawer = new TaDrawer(w, header, (Button)w.FindName("ShrinkButton"));
            header.MouseLeftButtonDown += (s, a) =>
            {
                try
                {
                    if (drawer.HeaderDown(a.ClickCount)) return;
                    w.DragMove();
                }
                catch (Exception)
                {
                }
            };
            w.PreviewKeyDown += (s, a) =>
            {
                if (drawer.Key(a)) return;
                if (a.Key == Key.Escape) Close(false);
                else if (a.Key == Key.Enter) Close(true);
            };
            try
            {
                if (owner != null)
                {
                    w.Owner = owner;
                    TaUi.CentreIfOwnerParked(w, owner);
                }
                else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            catch (Exception)
            {
            }
            EggHook.Attach(w, () => TaUi.Resolve(mode), w.FindName("LogoHost") as UIElement);
        }

        public void HideNo()
        {
            var no = window.FindName("NoButton") as Button;
            if (no != null) no.Visibility = Visibility.Collapsed;
        }

        private void Close(bool yes)
        {
            answer = yes;
            window.Close();
        }

        public bool Ask()
        {
            try
            {
                window.ShowDialog();
                return answer;
            }
            catch (Exception)
            {
                try
                {
                    var dialog = new TaskDialog("RevoBIM " + TaCore.ToolName)
                    {
                        MainInstruction = title, MainContent = message, CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    };
                    return dialog.Show() == TaskDialogResult.Yes;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }
    }

    /// <summary>The post-run report: problems in red, notes in the body colour (tagall_ui.Results).</summary>
    internal sealed class TaResults
    {
        private readonly Window window;
        private readonly TaChrome chrome;
        private readonly string text;

        public TaResults(Window owner, string summary, IList<string> problems, IList<string> notes, string mode)
        {
            window = TaUi.LoadWindow("TagAllResults.xaml", mode);
            Window w = window;
            ((TextBlock)w.FindName("SummaryText")).Text = summary;
            ((TextBlock)w.FindName("VersionText")).Text = "v" + TaCore.Version;
            TaUi.LoadIcon(w.FindName("LogoImage") as Image);
            text = string.Join("\n", new[] { summary, "" }.Concat(problems.Select(p => "! " + p)).Concat(notes.Select(n => "- " + n)));
            var lines = (StackPanel)w.FindName("Lines");
            foreach (KeyValuePair<string, string> line in problems.Select(p => new KeyValuePair<string, string>(p, "RedBrush"))
                                                                  .Concat(notes.Select(n => new KeyValuePair<string, string>(n, "TextBrush"))))
            {
                var block = new TextBlock { Text = line.Key, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
                block.SetResourceReference(TextBlock.ForegroundProperty, line.Value);
                lines.Children.Add(block);
            }
            ((TextBlock)w.FindName("StatusText")).Text = problems.Count + " problem" + TaCore.Plural(problems.Count) + ", " + notes.Count + " note" + TaCore.Plural(notes.Count);
            TaUi.IconizeNamed(w, "CopyButton", "OkButton");
            ((Button)w.FindName("OkButton")).Click += (s, a) => w.Close();
            ((Button)w.FindName("CloseButton")).Click += (s, a) => w.Close();
            ((Button)w.FindName("CopyButton")).Click += (s, a) =>
            {
                try
                {
                    Clipboard.SetText(text);
                    ((TextBlock)w.FindName("StatusText")).Text = "Copied";
                }
                catch (Exception)
                {
                }
            };
            chrome = new TaChrome(w, (Border)w.FindName("HeaderBar"), new[] { "GripSE", "GripE", "GripS" }, null, (Button)w.FindName("ShrinkButton"));
            w.PreviewKeyDown += (s, a) =>
            {
                if (chrome.Drawer != null && chrome.Drawer.Busy) return;
                if (a.Key == Key.Escape) w.Close();
            };
            try
            {
                if (owner != null)
                {
                    w.Owner = owner;
                    TaUi.CentreIfOwnerParked(w, owner);
                }
                else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            catch (Exception)
            {
            }
            EggHook.Attach(w, () => TaUi.Resolve(mode), w.FindName("LogoHost") as UIElement);
        }

        public void Show()
        {
            try
            {
                window.Show();
            }
            catch (Exception err)
            {
                TaCore.Log("results window failed:\n" + err);
            }
        }
    }

    /// <summary>
    /// The ExternalEvent that carries every Revit read and write from the modeless window. Jobs are (label, work, done); Raise()'s
    /// answer is checked, since an event never accepted looks exactly like a run that did nothing.
    /// </summary>
    internal sealed class TaRunner : IExternalEventHandler
    {
        private readonly List<Tuple<string, Func<UIApplication, object>, Action<object, Exception>>> queue =
            new List<Tuple<string, Func<UIApplication, object>, Action<object, Exception>>>();
        private readonly ExternalEvent ev;
        public bool Busy;

        public TaRunner()
        {
            ev = ExternalEvent.Create(this);
        }

        public void Execute(UIApplication uiapp)
        {
            Busy = true;
            try
            {
                while (queue.Count > 0)
                {
                    var job = queue[0];
                    queue.RemoveAt(0);
                    object result = null;
                    Exception error = null;
                    try
                    {
                        result = job.Item2(uiapp);
                    }
                    catch (Exception err)
                    {
                        error = err;
                        TaCore.Log("job " + job.Item1 + " failed:\n" + err);
                    }
                    if (job.Item3 == null) continue;
                    try
                    {
                        job.Item3(result, error);
                    }
                    catch (Exception err)
                    {
                        TaCore.Log("job " + job.Item1 + " callback failed:\n" + err);
                    }
                }
            }
            finally
            {
                Busy = false;
            }
        }

        public string GetName() { return "RevoBIM Tag All"; }

        /// <summary>Queue a job; throws with the reason when Revit does not accept the request.</summary>
        public void Submit(string label, Func<UIApplication, object> work, Action<object, Exception> done)
        {
            var job = Tuple.Create(label, work, done);
            queue.Add(job);
            ExternalEventRequest status;
            try
            {
                status = ev.Raise();
            }
            catch (Exception)
            {
                queue.Remove(job);
                throw;
            }
            if (status != ExternalEventRequest.Accepted && status != ExternalEventRequest.Pending)
            {
                queue.Remove(job);
                throw new InvalidOperationException("Revit did not accept the request (" + status + "). Is a Revit command or dialog open?");
            }
        }
    }
}
