using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.FamilyManagementPlacer;

using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Panel = System.Windows.Controls.Panel;

namespace RevoBIM.UI.FamilyManagementPlacer
{
    /// <summary>
    /// Loads the pyRevit XAML layouts, unchanged but for the wordmark, from the embedded copies in
    /// UI\FamilyManagementPlacer\Layouts. A layout is parsed, Theme.xaml is merged in after it, and the palette is
    /// written onto window.Resources, which sits in front of a merged dictionary in WPF's lookup order, so the
    /// palette can be swapped on an open window with no reload. That is why the layouts use DynamicResource only.
    /// </summary>
    internal static class FmpUi
    {
        private const string LayoutPrefix = "RevoBIM.UI.FamilyManagementPlacer.Layouts.";

        /// <summary>The live theme: Mode is what the user chose (follow, dark, light), Name what it resolved to.</summary>
        public static string Mode = "follow";
        public static string Name = "dark";
        public static UIApplication UiApp;

        private static readonly List<KeyValuePair<Window, Button>> Open = new List<KeyValuePair<Window, Button>>();

        public static string ReadLayout(string file)
        {
            using (Stream stream = typeof(FmpUi).Assembly.GetManifestResourceStream(LayoutPrefix + file))
            {
                if (stream == null) throw new FileNotFoundException("embedded layout " + LayoutPrefix + file + " was not found");
                using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8)) return reader.ReadToEnd();
            }
        }

        // ---- theme ---------------------------------------------------------------------------------

        public static Brush BrushOf(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        public static void ApplyPalette(FrameworkElement element, string name)
        {
            foreach (KeyValuePair<string, string> pair in FmpCore.Palette(name))
            {
                try
                {
                    element.Resources[pair.Key] = BrushOf(pair.Value);
                }
                catch (Exception)
                {
                }
            }
            // the Family Catalogue's palette (its "b..." keys) beside ours: the discipline and category symbols are drawn in it,
            // so they keep the catalogue's colours, dark or light, whatever that tool changes them to
            try
            {
                RevoBIM.UI.FamilyCatalogue.FcTheme.Apply(element.Resources, name);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>"dark" or "light" from Revit's canvas theme, then the canvas background colour; dark when neither reads.</summary>
        public static string RevitTheme(out string source)
        {
            string system = RevoBIM.Helpers.SystemTheme.Name();
            if (system != null)
            {
                source = "Windows theme (" + system + ")";
                return system;
            }
            try
            {
                UITheme theme = RevitCompat.CanvasTheme();
                source = "Revit canvas theme (" + theme + ")";
                return theme == UITheme.Dark ? "dark" : "light";
            }
            catch (Exception)
            {
            }
            try
            {
                Autodesk.Revit.DB.Color c = UiApp.Application.BackgroundColor;
                source = "canvas background colour";
                return (0.2126 * c.Red + 0.7152 * c.Green + 0.0722 * c.Blue) < 128 ? "dark" : "light";
            }
            catch (Exception)
            {
            }
            source = "nothing readable, dark by default";
            return "dark";
        }

        public static string Resolve(string mode, out string source)
        {
            if (mode == "dark")
            {
                source = "set to Dark";
                return "dark";
            }
            if (mode == "light")
            {
                source = "set to Light";
                return "light";
            }
            return RevitTheme(out source);
        }

        private static string source = "";

        public static void SetMode(string mode)
        {
            if (Array.IndexOf(FmpCore.ThemeModes, mode) < 0) mode = "follow";
            Mode = mode;
            Name = Resolve(mode, out source);
            RepaintAll();
        }

        public static void UseMode(string mode)
        {
            Mode = Array.IndexOf(FmpCore.ThemeModes, mode) < 0 ? "follow" : mode;
            Name = Resolve(Mode, out source);
        }

        private static void RepaintAll()
        {
            foreach (var entry in new List<KeyValuePair<Window, Button>>(Open))
            {
                try
                {
                    ApplyPalette(entry.Key, Name);
                    UpdateChip(entry.Value);
                }
                catch (Exception)
                {
                }
            }
        }

        private static void UpdateChip(Button chip)
        {
            if (chip == null) return;
            try
            {
                chip.Content = FmpCore.ThemeLabel(Mode);
                chip.ToolTip = Mode == "follow"
                    ? "Theme: Auto, following Windows - " + Name + " from the " + source + ". Click for Dark."
                    : "Theme: " + FmpCore.ThemeLabel(Mode) + ". Click for " + FmpCore.ThemeLabel(FmpCore.NextTheme(Mode)) + ".";
            }
            catch (Exception)
            {
            }
        }

        // ---- loading ---------------------------------------------------------------------------------

        public static Window LoadWindow(string layout)
        {
            var window = XamlReader.Parse(ReadLayout(layout)) as Window;
            if (window == null) throw new InvalidCastException(layout + " is not a Window");
            var theme = XamlReader.Parse(ReadLayout("Theme.xaml")) as ResourceDictionary;
            if (theme == null) throw new InvalidCastException("Theme.xaml did not parse as a ResourceDictionary");
            window.Resources.MergedDictionaries.Add(theme);
            ApplyPalette(window, Name);
            var ver = window.FindName("verLabel") as TextBlock;
            if (ver != null) ver.Text = "v" + FmpCore.Version;
            return window;
        }

        /// <summary>Wires the theme chip, follows Revit on activation, unregisters on close.</summary>
        public static void Register(Window window, Action<string> onModeChange = null)
        {
            var chip = window.FindName("btnTheme") as Button;
            var entry = new KeyValuePair<Window, Button>(window, chip);
            Open.Add(entry);
            UpdateChip(chip);
            if (chip != null)
            {
                chip.Click += (s, a) =>
                {
                    SetMode(FmpCore.NextTheme(Mode));
                    if (onModeChange != null)
                    {
                        try
                        {
                            onModeChange(Mode);
                        }
                        catch (Exception)
                        {
                        }
                    }
                };
            }
            window.Activated += (s, a) =>
            {
                if (Mode != "follow") return;
                try
                {
                    string src;
                    string now = RevitTheme(out src);
                    if (now != Name)
                    {
                        Name = now;
                        source = src;
                        RepaintAll();
                    }
                }
                catch (Exception)
                {
                }
            };
            window.Closed += (s, a) => Open.Remove(entry);
        }

        /// <summary>An unowned window slips behind Revit and reads as a crash.</summary>
        public static void OwnToRevit(Window window)
        {
            if (UiApp == null) return;
            try
            {
                new WindowInteropHelper(window).Owner = UiApp.MainWindowHandle;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Shrink drawer, header drag and close button for a loaded window.</summary>
        public static FmpDrawer Chrome(Window window, Action<object, RoutedEventArgs> onClose = null)
        {
            var header = (Border)window.FindName("headerBar");
            var drawer = new FmpDrawer(window, header, (Panel)header.Parent, (Button)window.FindName("btnShrink"));
            header.MouseLeftButtonDown += (s, a) =>
            {
                if (drawer.OnHeaderDown(a)) return;
                try
                {
                    window.DragMove();
                }
                catch (Exception)
                {
                }
            };
            var close = window.FindName("btnClose") as Button;
            if (close != null) close.Click += (s, a) => { if (onClose != null) onClose(s, a); else window.Close(); };
            return drawer;
        }

        /// <summary>
        /// A small floating prompt that stays up while Revit waits for the click. It never takes focus, so the
        /// pick keeps working. Dispose it to close it. Cosmetic: any failure returns a no-op.
        /// </summary>
        public static IDisposable ShowHint(string text)
        {
            try
            {
                var label = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                Paint(label, TextBlock.ForegroundProperty, "Text");
                var box = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), Padding = new Thickness(22, 12, 22, 12), Child = label };
                Paint(box, Border.BorderBrushProperty, "Blue");
                Paint(box, Border.BackgroundProperty, "HeadBar");
                var win = new Window
                {
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true,
                    ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight, Content = box,
                    WindowStartupLocation = WindowStartupLocation.Manual, Focusable = false,
                };
                ApplyPalette(win, Name);
                var theme = XamlReader.Parse(ReadLayout("Theme.xaml")) as ResourceDictionary;
                if (theme != null) win.Resources.MergedDictionaries.Add(theme);
                ApplyPalette(win, Name);
                win.Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - 340) / 2;
                win.Top = SystemParameters.WorkArea.Top + 90;
                OwnToRevit(win);
                win.Show();
                return new HintCloser(win);
            }
            catch (Exception err)
            {
                FmpLog.Write("hint: could not show (" + err.Message + ")");
                return new HintCloser(null);
            }
        }

        private sealed class HintCloser : IDisposable
        {
            private readonly Window win;
            public HintCloser(Window w) { win = w; }

            public void Dispose()
            {
                try
                {
                    if (win != null) win.Close();
                }
                catch (Exception)
                {
                }
            }
        }

        // ---- message window (results, refusals, errors) -----------------------------------------------

        private static void Paint(FrameworkElement element, DependencyProperty prop, string key)
        {
            try
            {
                element.SetResourceReference(prop, key);
            }
            catch (Exception)
            {
            }
        }

        public static void Message(string title, List<MsgLine> lines, string footer, List<ResultRow> rows)
        {
            try
            {
                Window win = LoadWindow("MessageWindow.xaml");
                Register(win);
                ((TextBlock)win.FindName("dlgTitle")).Text = "   " + title;
                ((TextBlock)win.FindName("dlgFoot")).Text = footer ?? "";
                var body = (StackPanel)win.FindName("dlgBody");
                foreach (MsgLine line in lines ?? new List<MsgLine>())
                {
                    var tb = new TextBlock { Text = line.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
                    if (line.Kind == "head")
                    {
                        tb.FontSize = 15;
                        tb.FontWeight = FontWeights.SemiBold;
                        Paint(tb, TextBlock.ForegroundProperty, "Text");
                    }
                    else if (line.Kind == "muted")
                    {
                        tb.FontSize = 11;
                        Paint(tb, TextBlock.ForegroundProperty, "Muted");
                    }
                    else if (line.Kind == "warn") Paint(tb, TextBlock.ForegroundProperty, "Orange");
                    else Paint(tb, TextBlock.ForegroundProperty, "Text");
                    body.Children.Add(tb);
                }
                if (rows != null && rows.Count > 0)
                {
                    body.Children.Add(TableRow("CATEGORY", "PLACED", "SKIPPED", true));
                    foreach (ResultRow r in rows) body.Children.Add(TableRow(r.Label, r.Placed.ToString(), r.Skipped.ToString(), false));
                }
                FmpDrawer drawer = Chrome(win);
                ((Button)win.FindName("btnOk")).Click += (s, a) =>
                {
                    if (drawer.Intercept()) return;
                    win.Close();
                };
                OwnToRevit(win);
                win.ShowDialog();
            }
            catch (Exception err)
            {
                FmpLog.Write("message: themed window failed (" + err.Message + "), used a TaskDialog");
                var parts = new List<string>();
                foreach (MsgLine line in lines ?? new List<MsgLine>()) parts.Add(line.Text);
                new TaskDialog("RevoBIM " + title) { MainInstruction = title, MainContent = string.Join("\n\n", parts) }.Show();
            }
        }

        private static Border TableRow(string label, string a, string b, bool header)
        {
            var border = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 5, 0, 5) };
            Paint(border, Border.BorderBrushProperty, "Line");
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            AddCell(sp, label, 300, null, header ? "Muted" : "Text", header);
            AddCell(sp, a, 70, TextAlignment.Right, header ? "Muted" : "Blue", header);
            AddCell(sp, b, 70, TextAlignment.Right, header ? "Muted" : "Orange", header);
            border.Child = sp;
            return border;
        }

        private static void AddCell(StackPanel sp, string text, double width, TextAlignment? align, string key, bool header)
        {
            var t = new TextBlock { Text = text, Width = width, FontSize = header ? 11 : 12 };
            if (align.HasValue) t.TextAlignment = align.Value;
            Paint(t, TextBlock.ForegroundProperty, key);
            sp.Children.Add(t);
        }
    }
}
