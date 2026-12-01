using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using RevoBIM.Helpers;
using RevoBIM.Tools.MepSystemManager;

using ComboBox = System.Windows.Controls.ComboBox;

namespace RevoBIM.UI.MepSystemManager
{
    /// <summary>
    /// XAML loading, theming, window chrome and the themed message window (port of msm_ui.py and msm_theme.py). Shrink to the
    /// taskbar is the shared <see cref="WindowDrawer"/>.
    /// </summary>
    public static class MsmUi
    {
        public const string Prefix = "RevoBIM.UI.MepSystemManager.Layouts.";
        public static readonly ChromeConfig Chrome = new ChromeConfig();
        private static readonly Dictionary<Window, WindowDrawer> Drawers = new Dictionary<Window, WindowDrawer>();
        private static bool sessionLogged;

        // ============================================================ theme

        public static readonly string[] Modes = { "auto", "dark", "light" };

        public static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            // the house dark theme (the blue-grey slate the other RevoBIM tools use), not the pyRevit tool's charcoal
            { "Bg", "#3C4454" }, { "Card", "#323C48" }, { "Field", "#2D3441" }, { "Bar", "#222933" }, { "Edge", "#48525F" }, { "WinEdge", "#515C6B" },
            { "Text", "#EEF0F4" }, { "Muted", "#A4AAB1" }, { "Blue", "#5AAEEB" }, { "Orange", "#E8912D" }, { "OrangeHover", "#F2A24A" },
            { "Green", "#3FA75A" }, { "GreenHover", "#4EC06D" }, { "BlueHover", "#7DC0F0" }, { "Red", "#D9534F" }, { "RedWash", "#4A2B30" },
            { "OrangeWash", "#5C4B30" }, { "Type0", "#5AAEEB" }, { "Type1", "#E8912D" }, { "Type2", "#3FA75A" }, { "Type3", "#C678DD" },
            { "Type4", "#E5C07B" }, { "Type5", "#56B6C2" }, { "Type6", "#FF79C6" }, { "Type7", "#98C379" }, { "Type8", "#B08968" },
            { "Type9", "#C8CDD3" }, { "Select", "#3A7392" }, { "Hover", "#444E5E" }, { "RowAlt", "#333B49" }, { "OnAccent", "#FFFFFF" },
            { "GroupHead", "#29303B" },
        };

        public static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "Bg", "#F3F3F5" }, { "Card", "#FFFFFF" }, { "Field", "#FFFFFF" }, { "Bar", "#E6E6EA" }, { "Edge", "#C9C9CF" }, { "WinEdge", "#B5B5BC" },
            { "Text", "#1E1E22" }, { "Muted", "#65656C" }, { "Blue", "#1B72BE" }, { "Orange", "#B96A12" }, { "OrangeHover", "#CC7A1E" },
            { "Green", "#2E8546" }, { "GreenHover", "#379A53" }, { "BlueHover", "#2A85D1" }, { "Red", "#C0392B" }, { "RedWash", "#FBE4E2" },
            { "OrangeWash", "#FCEBD5" }, { "Type0", "#1B72BE" }, { "Type1", "#B96A12" }, { "Type2", "#2E8546" }, { "Type3", "#8E44AD" },
            { "Type4", "#9A7B12" }, { "Type5", "#1F8A96" }, { "Type6", "#B0306E" }, { "Type7", "#5E8C1F" }, { "Type8", "#7A5230" },
            { "Type9", "#5A6270" }, { "Select", "#CFE3F5" }, { "Hover", "#ECECF0" }, { "RowAlt", "#F7F7F9" }, { "OnAccent", "#FFFFFF" },
            { "GroupHead", "#EDEDF1" },
        };

        /// <summary>"dark" or "light" from Revit's canvas, or null where it cannot be read.</summary>
        public static string CanvasTheme()
        {
            bool? dark = ChromeConfig.CanvasIsDark();
            if (dark == null) return null;
            return dark.Value ? "dark" : "light";
        }

        public static string Resolve(string mode)
        {
            mode = (mode ?? "auto").ToLowerInvariant();
            if (mode == "dark" || mode == "light") return mode;
            return CanvasTheme() ?? "dark";
        }

        public static Dictionary<string, string> Palette(string resolved)
        {
            return resolved == "light" ? Light : Dark;
        }

        public static string NextMode(string mode)
        {
            mode = (mode ?? "auto").ToLowerInvariant();
            int i = Array.IndexOf(Modes, mode);
            if (i < 0) return "auto";
            return Modes[(i + 1) % Modes.Length];
        }

        public static string Label(string mode)
        {
            mode = (mode ?? "auto").ToLowerInvariant();
            if (mode == "auto")
            {
                string r = Resolve(mode);
                return "Auto · " + char.ToUpperInvariant(r[0]) + r.Substring(1);
            }
            return mode.Length == 0 ? "" : char.ToUpperInvariant(mode[0]) + mode.Substring(1);
        }

        public static string Apply(FrameworkElement window, string mode)
        {
            string resolved = Resolve(mode);
            foreach (var pair in Palette(resolved))
            {
                try
                {
                    var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair.Value));
                    brush.Freeze();
                    window.Resources[pair.Key] = brush;
                }
                catch (Exception)
                {
                }
            }
            return resolved;
        }

        // ============================================================ logging

        public static string LogPath()
        {
            return Path.Combine(MsmCore.SettingsDir(), MsmCore.DebugName);
        }

        public static void Log(string text, bool enabled = true)
        {
            if (!enabled) return;
            try
            {
                Directory.CreateDirectory(MsmCore.SettingsDir());
                var lines = new StringBuilder();
                if (!sessionLogged)
                {
                    sessionLogged = true;
                    lines.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + MsmCore.ToolName + " " + MsmCore.Version + " | " + RevoBuild.Info() + "\n");
                }
                lines.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + "\n");
                File.AppendAllText(LogPath(), lines.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        // ============================================================ XAML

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
                using (Stream stream = typeof(MsmUi).Assembly.GetManifestResourceStream("RevoBIM.Resources.MepSystemManager.icon.png"))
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

        public static T Find<T>(Window window, string name) where T : class
        {
            return window.FindName(name) as T;
        }

        // ============================================================ chrome

        /// <summary>The window's drawer, or null.</summary>
        public static WindowDrawer DrawerFor(Window window)
        {
            WindowDrawer drawer;
            return window != null && Drawers.TryGetValue(window, out drawer) ? drawer : null;
        }

        /// <summary>
        /// Drag, resize grips, full screen by bounds, close and shrink to the taskbar - the same gestures on every window the tool
        /// opens (Chrome in msm_ui).
        /// </summary>
        public sealed class WindowChrome
        {
            private static readonly string[] Grips = { "GripN", "GripS", "GripW", "GripE", "GripNW", "GripNE", "GripSW", "GripSE" };
            private readonly Window window;
            private readonly UIElement fullGlyphBack;
            public bool Full;
            private double[] saved;
            public readonly WindowDrawer Drawer;

            public WindowChrome(Window window, FrameworkElement header, ButtonBase fullButton = null, UIElement fullGlyphBack = null,
                                ButtonBase closeButton = null, bool resizable = true)
            {
                this.window = window;
                this.fullGlyphBack = fullGlyphBack;
                var shrink = window.FindName("BtnShrink") as Button;
                if (header != null && shrink != null)
                {
                    var siblings = new List<UIElement>();
                    DependencyObject child = header;
                    while (child != null && !ReferenceEquals(child, window))
                    {
                        DependencyObject parent = LogicalTreeHelper.GetParent(child);
                        var panel = parent as Panel;
                        if (panel != null)
                            foreach (UIElement sibling in panel.Children)
                                if (!ReferenceEquals(sibling, child)) siblings.Add(sibling);
                        child = parent;
                    }
                    UIElement grips = window.FindName("GripLayer") as UIElement;
                    siblings.Remove(grips);
                    Drawer = new WindowDrawer(Chrome, window, header, window.Content as FrameworkElement, shrink, window.FindName("ShrinkGlyph") as UIElement,
                                              window.FindName("ExpandGlyph") as UIElement, grips, siblings);
                    WindowDrawer owner = DrawerFor(window.Owner);
                    if (owner != null)
                    {
                        Drawer.SetOwner(owner);
                        if (owner.Parked) owner.Expand(true);
                    }
                    Drawers[window] = Drawer;
                    window.Closed += (s, a) => Drawers.Remove(window);
                }
                if (header != null) header.MouseLeftButtonDown += OnHeaderDown;
                if (fullButton != null) fullButton.Click += (s, a) => ToggleFull();
                if (closeButton != null) closeButton.Click += (s, a) => window.Close();
                if (resizable)
                {
                    foreach (string name in Grips)
                    {
                        var grip = window.FindName(name) as Thumb;
                        string n = name;
                        if (grip != null) grip.DragDelta += (s, a) => OnDrag(n, a);
                    }
                }
                else
                {
                    var layer = window.FindName("GripLayer") as UIElement;
                    if (layer != null) layer.Visibility = Visibility.Collapsed;
                }
                window.PreviewKeyDown += OnKey;
            }

            private void OnHeaderDown(object sender, MouseButtonEventArgs args)
            {
                try
                {
                    if (Drawer != null && Drawer.Parked)
                    {
                        if (args.ClickCount == 2) Drawer.Expand();
                        else if (args.ButtonState == MouseButtonState.Pressed && Drawer.CanDrag()) window.DragMove();
                        return;
                    }
                    if (args.ClickCount == 2 && fullGlyphBack != null)
                    {
                        ToggleFull();
                        return;
                    }
                    if (Full) LeaveFull(true);
                    if (args.ButtonState == MouseButtonState.Pressed && (Drawer == null || Drawer.CanDrag())) window.DragMove();
                }
                catch (Exception)
                {
                }
            }

            private void OnKey(object sender, KeyEventArgs args)
            {
                try
                {
                    if (Drawer != null && Drawer.OnKey(args.Key, RevoChrome.CtrlDown(), RevoChrome.ShiftDown()))
                    {
                        args.Handled = true;
                        return;
                    }
                    if (args.Key == Key.F11 && fullGlyphBack != null)
                    {
                        ToggleFull();
                        args.Handled = true;
                    }
                    else if (args.Key == Key.Escape && Full)
                    {
                        LeaveFull(false);
                        args.Handled = true;
                    }
                }
                catch (Exception)
                {
                }
            }

            private void OnDrag(string name, DragDeltaEventArgs args)
            {
                try
                {
                    if (Full)
                    {
                        Full = false;
                        Glyph();
                    }
                    Window w = window;
                    double minW = w.MinWidth > 0 ? w.MinWidth : 300, minH = w.MinHeight > 0 ? w.MinHeight : 200;
                    string edge = name.Substring(4);
                    if (edge.Contains("E")) w.Width = Math.Max(minW, w.ActualWidth + args.HorizontalChange);
                    if (edge.Contains("S")) w.Height = Math.Max(minH, w.ActualHeight + args.VerticalChange);
                    if (edge.Contains("W"))
                    {
                        double width = Math.Max(minW, w.ActualWidth - args.HorizontalChange);
                        w.Left = w.Left + (w.ActualWidth - width);
                        w.Width = width;
                    }
                    if (edge.Contains("N"))
                    {
                        double height = Math.Max(minH, w.ActualHeight - args.VerticalChange);
                        w.Top = w.Top + (w.ActualHeight - height);
                        w.Height = height;
                    }
                }
                catch (Exception)
                {
                }
            }

            private void Glyph()
            {
                try
                {
                    if (fullGlyphBack != null) fullGlyphBack.Visibility = Full ? Visibility.Visible : Visibility.Collapsed;
                }
                catch (Exception)
                {
                }
            }

            public void ToggleFull()
            {
                if (Drawer != null && Drawer.Parked)
                {
                    Drawer.Expand();
                    return;
                }
                if (Full) LeaveFull(false);
                else EnterFull();
            }

            private void EnterFull()
            {
                Window w = window;
                saved = new[] { w.Left, w.Top, w.Width, w.Height };
                double left, top, right, bottom;
                RevoChrome.WorkArea(w, out left, out top, out right, out bottom);
                w.WindowState = WindowState.Normal;
                w.Left = left;
                w.Top = top;
                w.Width = right - left;
                w.Height = bottom - top;
                Full = true;
                Glyph();
            }

            public void LeaveFull(bool keepPosition)
            {
                Window w = window;
                if (saved != null)
                {
                    w.Width = saved[2];
                    w.Height = saved[3];
                    if (!keepPosition)
                    {
                        w.Left = saved[0];
                        w.Top = saved[1];
                    }
                }
                Full = false;
                Glyph();
            }
        }

        // ============================================================ themed message window

        private static bool TaskDialogAsk(string title, string body, bool yesNo)
        {
            try
            {
                var dialog = new TaskDialog(title) { MainContent = body };
                if (yesNo)
                {
                    dialog.CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No;
                    return dialog.Show() == TaskDialogResult.Yes;
                }
                dialog.Show();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// True for yes / OK. A dialog standing between the user and a write must never swallow its own failure and answer no - if the
        /// themed window cannot open, Revit's own dialog asks instead.
        /// </summary>
        public static bool Message(Window owner, string title, string body, string yesText = null, string noText = null, string mode = "auto")
        {
            bool yesNo = noText != null;
            try
            {
                Window window = LoadWindow("MsmMessage.xaml", mode);
                Find<TextBlock>(window, "TitleText").Text = title;
                Find<TextBlock>(window, "BodyText").Text = body;
                Find<TextBlock>(window, "VersionText").Text = "v" + MsmCore.Version;
                LoadIcon(Find<Image>(window, "Logo"));
                var yes = Find<Button>(window, "BtnYes");
                var no = Find<Button>(window, "BtnNo");
                yes.Content = yesText ?? "OK";
                if (yesNo) no.Content = noText;
                else no.Visibility = Visibility.Collapsed;
                bool answer = false;
                yes.Click += (s, a) =>
                {
                    answer = true;
                    window.Close();
                };
                no.Click += (s, a) => window.Close();
                if (owner != null)
                {
                    try
                    {
                        window.Owner = owner;
                    }
                    catch (Exception)
                    {
                    }
                }
                new WindowChrome(window, Find<FrameworkElement>(window, "HeaderBar"), null, null, Find<Button>(window, "BtnClose"), false);
                window.ShowDialog();
                return answer;
            }
            catch (Exception error)
            {
                Log("themed message failed, using TaskDialog:\n" + error);
                return TaskDialogAsk(title, body, yesNo);
            }
        }

        /// <summary>Run something on the window's dispatcher once the current work is done.</summary>
        public static void Later(Window window, Action action)
        {
            try
            {
                window.Dispatcher.BeginInvoke(action);
            }
            catch (Exception)
            {
                try
                {
                    action();
                }
                catch (Exception)
                {
                }
            }
        }

        // ============================================================ Excel export

        public static string AskSavePath(Window owner, string filename, string folder)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Export pipe systems to Excel", Filter = "Excel workbook (*.xlsx)|*.xlsx", DefaultExt = ".xlsx", AddExtension = true,
                OverwritePrompt = true, FileName = filename,
            };
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) dialog.InitialDirectory = folder;
            bool? answer;
            try
            {
                answer = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
            }
            catch (Exception)
            {
                answer = dialog.ShowDialog();
            }
            return answer == true ? dialog.FileName : null;
        }

        public static void ShowInFolder(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
            }
            catch (Exception)
            {
            }
        }

        // ============================================================ combos

        public static void Fill(ComboBox combo, string[][] pairs, string current)
        {
            combo.Items.Clear();
            int chosen = 0;
            for (int i = 0; i < pairs.Length; i++)
            {
                combo.Items.Add(pairs[i][1]);
                if (pairs[i][0] == current) chosen = i;
            }
            combo.SelectedIndex = chosen;
        }

        public static string Picked(ComboBox combo, string[][] pairs)
        {
            int index = combo.SelectedIndex;
            if (index >= 0 && index < pairs.Length) return pairs[index][0];
            return pairs[0][0];
        }
    }
}
