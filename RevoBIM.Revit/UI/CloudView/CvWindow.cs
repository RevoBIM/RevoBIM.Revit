using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.CloudView;

namespace RevoBIM.UI.CloudView
{
    /// <summary>
    /// Base for the four Cloud View windows (Scan Navigator, Cloud Deviation, Cloud View Settings, Cloud Cleaner). Borderless
    /// window from one layout (<see cref="CvXaml.Window"/>), owned by Revit, modeless, with the theme chip (Auto -&gt; Dark -&gt;
    /// Light), version, shrink to taskbar drawer, full screen, eight resize grips and close. Every Revit read and write goes
    /// through one ExternalEvent (<see cref="ApiRunner"/>). Port of pcv_ui.py's ToolWindow.
    /// </summary>
    public abstract class CvWindow
    {
        /// <summary>One window per tool: a second press brings the open one back.</summary>
        private static readonly Dictionary<string, CvWindow> Live = new Dictionary<string, CvWindow>();

        /// <summary>Shared by every Cloud View window, so two parked bars never land on each other.</summary>
        private static readonly ChromeConfig DrawerConfig = new ChromeConfig { Palette = s => new Dictionary<string, string>() };

        private static readonly string[] Grips = { "GripL", "GripR", "GripT", "GripB", "GripTL", "GripTR", "GripBL", "GripBR" };

        private static readonly KeyValuePair<object, string>[] SystemKeys =
        {
            new KeyValuePair<object, string>(SystemColors.ControlBrushKey, "Body"),
            new KeyValuePair<object, string>(SystemColors.WindowBrushKey, "Field"),
            new KeyValuePair<object, string>(SystemColors.HighlightBrushKey, "Select"),
            new KeyValuePair<object, string>(SystemColors.HighlightTextBrushKey, "Text"),
            new KeyValuePair<object, string>(SystemColors.InactiveSelectionHighlightBrushKey, "Select"),
            new KeyValuePair<object, string>(SystemColors.InactiveSelectionHighlightTextBrushKey, "Text"),
            new KeyValuePair<object, string>(SystemColors.ControlTextBrushKey, "Text"),
            new KeyValuePair<object, string>(SystemColors.GrayTextBrushKey, "SubText"),
        };

        public readonly string Tool;
        public readonly UIApplication UiApp;
        public readonly Window Win;
        public readonly ApiRunner Runner;
        public Dictionary<string, string> Settings;
        public bool Closed;

        private readonly WindowDrawer drawer;
        private readonly string[] actions;
        private double[] full;
        private string themeMode;
        private string resolved = "dark";

        protected CvWindow(UIApplication uiapp, string tool, string body, string footer, string[] actions)
        {
            Tool = tool;
            UiApp = uiapp;
            this.actions = actions;
            Settings = CvCore.LoadSettings(tool);
            double width = CvCore.Number(Settings, "width", 900), height = CvCore.Number(Settings, "height", 600);
            Win = (Window)XamlReader.Parse(CvXaml.Compose(tool, body, footer, width, height));
            Win.WindowStyle = WindowStyle.None;

            var header = N<Border>("Header");
            var parts = new List<UIElement> { N<UIElement>("Footer"), N<UIElement>("Body") };
            drawer = new WindowDrawer(DrawerConfig, Win, header, N<FrameworkElement>("Body"), N<Button>("ShrinkBtn"), null, null, N<UIElement>("Grips"), parts);

            Runner = new ApiRunner("RevoBIM Cloud View").CreateEvent();
            Runner.Dispatcher = Win.Dispatcher;
            Runner.DropOnWatchdog = true;
            Runner.Log = s => CvCore.Log(Tool, s);
            Runner.OnBusy = Busy;
            Runner.OnWatchdog = n => Status("Revit did not answer; try again", "Red");

            themeMode = CvCore.Get(Settings, "theme", "follow");
            ApplyTheme();
            ThemedWindow.LoadIcon(N<Image>("HeaderIcon"), "RevoBIM.Resources." + IconFolder(tool) + ".icon.png");
            N<CheckBox>("DebugTick").IsChecked = CvCore.Get(Settings, "debug", "on") == "on";
            WireChrome();
            // Three slow clicks on the logo open the RevoBIM Arcade.
            EggHook.Attach(Win, () => resolved, N<UIElement>("HeaderIcon"));
        }

        /// <summary>The Resources folder holding the tool's icon.</summary>
        public static string IconFolder(string tool)
        {
            switch (tool)
            {
                case "review": return "CloudReviewView";
                case "colour": return "CloudColourCycle";
                case "scans": return "CloudScanNavigator";
                case "slice": return "CloudSlice";
                case "clip": return "CloudClip";
                case "deviation": return "CloudDeviation";
                case "settings": return "CloudViewSettings";
                case "cleaner": return "CloudCleaner";
                case "select3d": return "CloudSelect3D";
                default: return "CloudView";
            }
        }

        public T N<T>(string name) where T : class
        {
            try
            {
                return Win.FindName(name) as T;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ open / bring back

        /// <summary>Brings the tool's open window back, if there is one. True when it did.</summary>
        public static bool BringBackOpen(string tool)
        {
            CvWindow live;
            if (!Live.TryGetValue(tool, out live) || live == null || live.Closed) return false;
            try
            {
                if (!live.Win.IsVisible) return false;
                if (live.Win.WindowState == WindowState.Minimized) live.Win.WindowState = WindowState.Normal;
                if (live.drawer.Parked) live.drawer.Expand();
                live.Win.Activate();
                CvCore.Log(tool, "window brought back");
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void Show()
        {
            bool owned = Own();
            CvCore.Log(Tool, "window owned by Revit: " + owned);
            Live[Tool] = this;
            Win.Show();
        }

        /// <summary>Own the window to Revit so it stays above it; Topmost if that fails.</summary>
        private bool Own()
        {
            bool owned;
            try
            {
                var helper = new WindowInteropHelper(Win) { Owner = UiApp.MainWindowHandle };
                owned = helper.Owner == UiApp.MainWindowHandle && helper.Owner != IntPtr.Zero;
            }
            catch (Exception)
            {
                owned = false;
            }
            if (!owned) Win.Topmost = true;
            return owned;
        }

        /// <summary>After Revit opens a view: bring the window back above Revit without taking focus from the view.</summary>
        public void KeepInFront()
        {
            bool owned = Own();
            try
            {
                if (!Win.IsVisible) Win.Show();
                Win.Topmost = true;
                if (owned) Win.Topmost = false;
            }
            catch (Exception)
            {
            }
        }

        // ------------------------------------------------------------------ chrome

        private void WireChrome()
        {
            N<Button>("CloseBtn").Click += (s, a) => Win.Close();
            N<Button>("FullBtn").Click += (s, a) => ToggleFull();
            N<Button>("ThemeChip").Click += (s, a) => CycleTheme();
            N<CheckBox>("DebugTick").Click += (s, a) => DebugChanged();
            N<Border>("Header").MouseLeftButtonDown += HeaderDown;
            foreach (string grip in Grips)
            {
                string g = grip;
                var thumb = N<Thumb>(g);
                if (thumb != null) thumb.DragDelta += (s, a) => GripDrag(g, a);
            }
            Win.PreviewKeyDown += Keys;
            Win.Activated += (s, a) => ApplyTheme();
            Win.Closing += (s, a) => OnClosingBase();
            Win.Closed += (s, a) =>
            {
                Closed = true;
                Runner.Alive = false;
                CvWindow live;
                if (Live.TryGetValue(Tool, out live) && ReferenceEquals(live, this)) Live.Remove(Tool);
            };
        }

        private void HeaderDown(object sender, MouseButtonEventArgs args)
        {
            try
            {
                if (args.ClickCount == 2)
                {
                    if (drawer.Parked) drawer.Expand();
                    else ToggleFull();
                    return;
                }
                if (drawer.Parked && Runner.Busy) return;   // the parked bar does not drag mid-job
                if (!drawer.CanDrag()) return;
                full = null;
                Win.DragMove();
            }
            catch (Exception)
            {
            }
        }

        private void GripDrag(string grip, DragDeltaEventArgs args)
        {
            try
            {
                if (drawer.Parked || drawer.Sliding) return;
                full = null;   // dragging an edge leaves full screen
                double[] b = CvCore.ResizeBounds(grip, Win.Left, Win.Top, Win.ActualWidth, Win.ActualHeight,
                    args.HorizontalChange, args.VerticalChange, Win.MinWidth, Win.MinHeight);
                Win.Left = b[0];
                Win.Top = b[1];
                Win.Width = b[2];
                Win.Height = b[3];
            }
            catch (Exception)
            {
            }
        }

        private void Keys(object sender, KeyEventArgs args)
        {
            try
            {
                Key key = args.Key == Key.System ? args.SystemKey : args.Key;
                if (RevoChrome.CtrlDown() && RevoChrome.ShiftDown() && key == Key.H)
                {
                    drawer.Toggle();
                    args.Handled = true;
                    return;
                }
                if (drawer.Parked)
                {
                    if (key == Key.Escape || key == Key.Enter || key == Key.Return || key == Key.F11) drawer.Expand();
                    args.Handled = true;   // parked: every other key swallowed
                    return;
                }
                if (key == Key.F11)
                {
                    ToggleFull();
                    args.Handled = true;
                }
                else if (key == Key.Escape && full != null)
                {
                    ToggleFull();
                    args.Handled = true;
                }
            }
            catch (Exception)
            {
            }
        }

        public void ToggleFull()
        {
            if (drawer.Parked)
            {
                drawer.Expand();
                return;
            }
            if (full == null)
            {
                full = new[] { Win.Left, Win.Top, Win.Width, Win.Height };
                double l, t, r, b;
                RevoChrome.WorkArea(Win, out l, out t, out r, out b);
                Win.Left = l;
                Win.Top = t;
                Win.Width = r - l;
                Win.Height = b - t;
            }
            else
            {
                Win.Left = full[0];
                Win.Top = full[1];
                Win.Width = full[2];
                Win.Height = full[3];
                full = null;
            }
        }

        private void CycleTheme()
        {
            themeMode = CvCore.NextTheme(themeMode);
            Settings["theme"] = themeMode;
            SaveSettings();
            CvCore.Log(Tool, "theme -> " + themeMode);
            ApplyTheme();
        }

        private void ApplyTheme()
        {
            resolved = CvCore.ResolveTheme(themeMode, ChromeConfig.CanvasIsDark());
            Dictionary<string, string> palette = CvCore.Palettes[resolved];
            foreach (var kv in palette) Win.Resources[kv.Key] = Brush(kv.Value);
            foreach (var kv in SystemKeys) Win.Resources[kv.Key] = Brush(palette[kv.Value]);
            var text = N<TextBlock>("ThemeText");
            if (text != null) text.Text = CvCore.ThemeLabel(themeMode);
        }

        public static SolidColorBrush Brush(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        private void DebugChanged()
        {
            Settings["debug"] = N<CheckBox>("DebugTick").IsChecked == true ? "on" : "off";
            SaveSettings();
        }

        private void Busy(bool busy)
        {
            foreach (string name in actions)
            {
                var el = N<UIElement>(name);
                if (el != null) el.IsEnabled = !busy;   // ShrinkBtn is never disabled
            }
        }

        public void Status(string text, string colour = "SubText")
        {
            try
            {
                var label = N<TextBlock>("StatusText");
                label.Text = text;
                label.SetResourceReference(TextBlock.ForegroundProperty, colour);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Queue a Revit job. Ignored while another is running (pyRevit's rule) unless force (closing clean-up).</summary>
        public bool Submit(string label, Func<UIApplication, object> job, Action<object, string> done, bool force = false)
        {
            if (Runner.Busy && !force)
            {
                CvCore.Log(Tool, "busy: ignored '" + label + "'");
                return false;
            }
            bool queued = Runner.Submit(label, job, (r, e) =>
            {
                if (done != null) done(r, e);
            }, force);
            if (!queued)
            {
                CvCore.Log(Tool, "Revit refused '" + label + "'");
                Status("Revit refused the request", "Red");
            }
            return queued;
        }

        private void OnClosingBase()
        {
            try
            {
                double width = Win.ActualWidth, height = Win.ActualHeight;
                double[] saved = drawer.SavedBounds();
                if (saved != null)
                {
                    width = saved[2];
                    height = saved[3];
                }
                if (full != null)
                {
                    width = full[2];
                    height = full[3];
                }
                Settings["width"] = ((int)width).ToString(CultureInfo.InvariantCulture);
                Settings["height"] = ((int)height).ToString(CultureInfo.InvariantCulture);
                SaveSettings();
            }
            catch (Exception)
            {
            }
            try
            {
                OnClosing();
            }
            catch (Exception ex)
            {
                CvCore.Log(Tool, "closing failed: " + ex);
            }
            CvCore.Log(Tool, "window closed");
        }

        /// <summary>Keys another window or a Revit job writes straight to the file (the window's copy may be stale).</summary>
        protected virtual string[] FileOwnedKeys => Array.Empty<string>();

        /// <summary>The window's settings with the file's current values for <see cref="FileOwnedKeys"/>.</summary>
        private Dictionary<string, string> MergeFresh(Dictionary<string, string> mine)
        {
            string[] owned = FileOwnedKeys;
            if (owned.Length == 0) return mine;
            Dictionary<string, string> fresh = CvCore.LoadSettings(Tool);
            var output = new Dictionary<string, string>(mine);
            foreach (string key in owned)
            {
                string v;
                if (fresh.TryGetValue(key, out v)) output[key] = v;
            }
            return output;
        }

        /// <summary>Writes the window's settings (file-owned keys kept as the file has them).</summary>
        public bool SaveSettings()
        {
            Settings = MergeFresh(Settings);
            return CvCore.SaveSettings(Tool, Settings);
        }

        protected virtual void OnClosing()
        {
        }
    }
}
