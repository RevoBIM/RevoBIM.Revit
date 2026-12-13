using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.SystemOffset;

using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;

namespace RevoBIM.UI.SystemOffset
{
    /// <summary>The dark and light palettes (port of theme.py), written onto window.Resources in front of the merged Theme.xaml.</summary>
    internal static class SoTheme
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "WindowBg", "#232326" }, { "CardBg", "#2B2B2E" }, { "FieldBg", "#1C1C1F" }, { "BarBg", "#1C1C1F" }, { "EdgeBrush", "#3E3E42" },
            { "BodyText", "#E4E4E4" }, { "MutedText", "#9A9A9E" }, { "Blue", "#4FA3E3" }, { "Orange", "#E8912D" }, { "Green", "#3FA75A" },
            { "GreenHover", "#4EC06D" }, { "Red", "#D9534F" }, { "Selection", "#2B5473" }, { "HoverBg", "#34343A" }, { "DisabledText", "#66666B" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "WindowBg", "#F2F2F4" }, { "CardBg", "#FFFFFF" }, { "FieldBg", "#FFFFFF" }, { "BarBg", "#E4E4E8" }, { "EdgeBrush", "#C4C4CA" },
            { "BodyText", "#1E1E20" }, { "MutedText", "#5E5E66" }, { "Blue", "#1B72BE" }, { "Orange", "#B96A12" }, { "Green", "#2E8546" },
            { "GreenHover", "#3AA059" }, { "Red", "#B5322E" }, { "Selection", "#BBD8F0" }, { "HoverBg", "#E8E8EC" }, { "DisabledText", "#A0A0A8" },
        };

        public static string RevitTheme()
        {
            string system = RevoBIM.Helpers.SystemTheme.Name();
            if (system != null) return system;
            try { return RevitCompat.CanvasTheme() == UITheme.Light ? "light" : "dark"; } catch (Exception) { }
            try { return UIThemeManager.CurrentTheme == UITheme.Light ? "light" : "dark"; } catch (Exception) { return "dark"; }
        }

        /// <summary>'revit' (the default) follows Revit's canvas.</summary>
        public static string Resolve(string setting)
        {
            string text = (setting ?? "revit").Trim().ToLowerInvariant();
            return text == "dark" || text == "light" ? text : RevitTheme();
        }

        public static void Apply(Window window, string name)
        {
            foreach (KeyValuePair<string, string> entry in name == "light" ? Light : Dark)
            {
                try
                {
                    var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(entry.Value));
                    brush.Freeze();
                    window.Resources[entry.Key] = brush;
                }
                catch (Exception)
                {
                }
            }
        }

        public static string NextTheme(string current)
        {
            string[] order = { "revit", "dark", "light" };
            int i = Array.IndexOf(order, current);
            return i < 0 ? "dark" : order[(i + 1) % order.Length];
        }

        public static string ChipLabel(string setting)
        {
            return setting == "dark" ? "Dark" : setting == "light" ? "Light" : "Auto";
        }
    }

    /// <summary>XAML loading, the logo, the easter egg, chrome (drag, grips, full screen) and the theme chip (port of so_ui.py).</summary>
    internal static class SoUi
    {
        private const string LayoutPrefix = "RevoBIM.UI.SystemOffset.Layouts.";
        private const string IconName = "RevoBIM.Resources.SystemOffset.icon.png";

        /// <summary>Every handler goes through here: a WPF handler that throws is swallowed silently, so it reports instead.</summary>
        public static void Safe(string where, Action fn)
        {
            try
            {
                fn();
            }
            catch (Exception error)
            {
                ReportError(where, error);
            }
        }

        public static void ReportError(string where, Exception error)
        {
            string text = where + "\n\n" + error;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(SoCore.ErrorPath("system_offset"), text + "\n\n" + RevoBuild.Info(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try { TaskDialog.Show("RevoBIM System Offset", text.Length > 2000 ? text.Substring(0, 2000) : text); } catch (Exception) { }
        }

        /// <summary>Parse a layout, merge Theme.xaml after it, and paint the chosen palette. Returns the palette applied.</summary>
        public static Window LoadWindow(string file, string themeSetting, out string applied)
        {
            Window window = XamlLoader.Load<Window>(LayoutPrefix + file, new Dictionary<string, Action<object, EventArgs>>());
            var theme = XamlReader.Parse(XamlLoader.ReadResource(LayoutPrefix + "Theme.xaml")) as ResourceDictionary;
            if (theme != null) window.Resources.MergedDictionaries.Add(theme);
            applied = SoTheme.Resolve(themeSetting);
            SoTheme.Apply(window, applied);
            return window;
        }

        public static void SetVersion(Window window)
        {
            var block = window.FindName("VersionText") as TextBlock;
            if (block != null) block.Text = "v" + SoCore.Version;
        }

        public static Image LoadIcon(Window window)
        {
            try
            {
                var image = window.FindName("LogoImage") as Image;
                if (image == null) return null;
                using (Stream stream = typeof(SoUi).Assembly.GetManifestResourceStream(IconName))
                {
                    if (stream == null) return image;
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    image.Source = bitmap;
                }
                return image;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Version, logo and the logo easter egg.</summary>
        public static void Dress(Window window, Func<string> palette)
        {
            SetVersion(window);
            Image logo = LoadIcon(window);
            if (logo != null)
            {
                try { EggHook.Attach(window, palette, logo); } catch (Exception) { }
            }
        }

        public static void OwnToRevit(Window window)
        {
            try { new WindowInteropHelper(window).Owner = Autodesk.Windows.ComponentManager.ApplicationWindow; } catch (Exception) { }
        }

        /// <summary>The header chip cycles Auto, Dark, Light; onChange gets the new setting.</summary>
        public static Func<string> WireThemeChip(Window window, string setting, Action<string> onChange)
        {
            var state = new[] { setting, SoTheme.Resolve(setting) };
            var chip = window.FindName("ThemeChip") as Button;
            if (chip != null)
            {
                chip.Content = SoTheme.ChipLabel(state[0]);
                chip.Click += (s, a) => Safe("theme chip", () =>
                {
                    state[0] = SoTheme.NextTheme(state[0]);
                    state[1] = SoTheme.Resolve(state[0]);
                    SoTheme.Apply(window, state[1]);
                    chip.Content = SoTheme.ChipLabel(state[0]);
                    if (onChange != null) onChange(state[0]);
                });
            }
            return () => state[1];
        }

        public static void WireDrag(Window window)
        {
            var bar = window.FindName("HeaderBar") as FrameworkElement;
            if (bar != null) bar.MouseLeftButtonDown += (s, a) => { try { window.DragMove(); } catch (Exception) { } };
        }
    }

    /// <summary>Drag, resize grips and full screen for one borderless window (so_ui.Chrome).</summary>
    internal sealed class SoChrome
    {
        private readonly Window window;
        private double[] saved;

        public SoChrome(Window window)
        {
            this.window = window;
            var bar = window.FindName("HeaderBar") as FrameworkElement;
            if (bar != null)
                bar.MouseLeftButtonDown += (s, a) => SoUi.Safe("header", () =>
                {
                    if (a.ClickCount == 2)
                    {
                        ToggleFullScreen();
                        return;
                    }
                    if (saved != null) ToggleFullScreen();
                    try { window.DragMove(); } catch (Exception) { }
                });
            var close = window.FindName("CloseButton") as Button;
            if (close != null) close.Click += (s, a) => SoUi.Safe("close", () => window.Close());
            var full = window.FindName("FullScreenButton") as Button;
            if (full != null) full.Click += (s, a) => SoUi.Safe("full screen", ToggleFullScreen);

            var cursors = new Dictionary<string, Cursor>
            {
                { "GripN", Cursors.SizeNS }, { "GripS", Cursors.SizeNS }, { "GripW", Cursors.SizeWE }, { "GripE", Cursors.SizeWE },
                { "GripNW", Cursors.SizeNWSE }, { "GripSE", Cursors.SizeNWSE }, { "GripNE", Cursors.SizeNESW }, { "GripSW", Cursors.SizeNESW },
            };
            foreach (KeyValuePair<string, Cursor> pair in cursors)
            {
                var grip = window.FindName(pair.Key) as Thumb;
                if (grip == null) continue;
                grip.Cursor = pair.Value;
                string key = pair.Key;
                grip.DragDelta += (s, a) => SoUi.Safe("resize", () => Resize(key, a.HorizontalChange, a.VerticalChange));
            }
            window.KeyDown += (s, a) => SoUi.Safe("keys", () =>
            {
                if (a.Key == Key.F11) ToggleFullScreen();
                else if (a.Key == Key.Escape)
                {
                    if (saved != null) ToggleFullScreen();
                    else window.Close();
                }
            });
        }

        private void Resize(string key, double dx, double dy)
        {
            if (key == "GripW" || key == "GripNW" || key == "GripSW")
            {
                double width = window.Width - dx;
                if (width >= window.MinWidth)
                {
                    window.Left += dx;
                    window.Width = width;
                }
            }
            if (key == "GripE" || key == "GripNE" || key == "GripSE")
            {
                double width = window.Width + dx;
                if (width >= window.MinWidth) window.Width = width;
            }
            if (key == "GripN" || key == "GripNW" || key == "GripNE")
            {
                double height = window.Height - dy;
                if (height >= window.MinHeight)
                {
                    window.Top += dy;
                    window.Height = height;
                }
            }
            if (key == "GripS" || key == "GripSW" || key == "GripSE")
            {
                double height = window.Height + dy;
                if (height >= window.MinHeight) window.Height = height;
            }
        }

        private void ToggleFullScreen()
        {
            if (saved != null)
            {
                window.Left = saved[0];
                window.Top = saved[1];
                window.Width = saved[2];
                window.Height = saved[3];
                saved = null;
                return;
            }
            saved = new[] { window.Left, window.Top, window.ActualWidth, window.ActualHeight };
            try { window.SizeToContent = SizeToContent.Manual; } catch (Exception) { }
            double left, top, right, bottom;
            RevoChrome.WorkArea(window, out left, out top, out right, out bottom);
            window.Left = left;
            window.Top = top;
            window.Width = right - left;
            window.Height = bottom - top;
        }
    }
}
