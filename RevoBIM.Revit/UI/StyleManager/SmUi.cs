using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;
using RevoBIM.Helpers;
using RevoBIM.Tools.StyleManager;

using static RevoBIM.Tools.StyleManager.SmCore;

namespace RevoBIM.UI.StyleManager
{
    /// <summary>Theme, layouts, brushes and the log helpers (THEME / XAML / DEBUG LOG sections of script.py).</summary>
    public static class SmUi
    {
        // ---------------------------------------------------------------- theme
        /// <summary>Dark is Revit's own dark theme; light is neutral with the accents darkened.</summary>
        public static readonly Dictionary<string, Dictionary<string, string>> Palettes = new Dictionary<string, Dictionary<string, string>>
        {
            {
                "dark", new Dictionary<string, string>
                {
                    { "Accent", "#5AAEEB" }, { "Bar", "#2E3440" }, { "Btn", "#465063" }, { "BtnDisabled", "#363D4A" },
                    { "DangerBg", "#5C2A24" }, { "DangerHead", "#4A2622" }, { "DangerText", "#F4BDB6" }, { "Disabled", "#858C99" },
                    { "ErrorText", "#F2837B" }, { "Faint", "#959CA8" }, { "Frame", "#515C6B" }, { "Green", "#3FA75A" },
                    { "GridBg", "#3C4454" }, { "GridLine", "#4A5466" }, { "HeadBar", "#222933" }, { "Header", "#323C48" },
                    { "Hover", "#535E73" }, { "Input", "#2D3441" }, { "Line", "#4E586A" }, { "Menu", "#2E3440" },
                    { "Muted", "#A4AAB1" }, { "Orange", "#F07C10" }, { "Panel", "#343C4A" }, { "Red", "#C0392B" },
                    { "Select", "#3A7392" }, { "Soft", "#C3C9D2" }, { "Sunken", "#2D3441" }, { "Text", "#EEF0F4" },
                    { "TextStrong", "#FFFFFF" }, { "Thumb", "#5A6476" }, { "ThumbHover", "#68768A" }, { "Track", "#2D3441" },
                    { "WindowBg", "#3C4454" },
                }
            },
            {
                "light", new Dictionary<string, string>
                {
                    { "Accent", "#1B72BE" }, { "Bar", "#DCE1E8" }, { "Btn", "#E1E6ED" }, { "BtnDisabled", "#ECEFF3" },
                    { "DangerBg", "#F6D3CF" }, { "DangerHead", "#F3D5D1" }, { "DangerText", "#8E2B20" }, { "Disabled", "#7D8694" },
                    { "ErrorText", "#A02B24" }, { "Faint", "#626C7B" }, { "Frame", "#A8B2BF" }, { "Green", "#2E8546" },
                    { "GridBg", "#FFFFFF" }, { "GridLine", "#E1E6ED" }, { "HeadBar", "#E0E5EB" }, { "Header", "#E6EAF0" },
                    { "Hover", "#D3DAE3" }, { "Input", "#FFFFFF" }, { "Line", "#C3CBD6" }, { "Menu", "#FFFFFF" },
                    { "Muted", "#55606F" }, { "Orange", "#A85F0F" }, { "Panel", "#F4F6F9" }, { "Red", "#B5342A" },
                    { "Select", "#CFE2F6" }, { "Soft", "#3A4452" }, { "Sunken", "#FFFFFF" }, { "Text", "#1C2330" },
                    { "TextStrong", "#10161F" }, { "Thumb", "#B4BDC9" }, { "ThumbHover", "#9AA5B3" }, { "Track", "#DDE2E9" },
                    { "WindowBg", "#E8ECF1" },
                }
            },
        };

        public const string Changed = "#3FB950";
        public static readonly string[] ThemeModes = { "follow", "dark", "light" };
        public static readonly Dictionary<string, string> ThemeLabels = new Dictionary<string, string>
        {
            { "follow", "Auto" }, { "dark", "Dark" }, { "light", "Light" },
        };

        public static string ThemeMode = "follow";
        public static string ThemeName = "dark";
        public static string ThemeSource = "default";
        public static Dictionary<string, object> ThemeSettings;
        private static readonly List<Tuple<Window, Action>> Themed = new List<Tuple<Window, Action>>();

        public static string ThemeHex(string key)
        {
            return Palettes[ThemeName][key];
        }

        public static SolidColorBrush ThemeBrush(string key)
        {
            return Brush(ThemeHex(key));
        }

        public static string ThemeFromColour(int red, int green, int blue)
        {
            return (0.299 * red + 0.587 * green + 0.114 * blue) < 128 ? "dark" : "light";
        }

        /// <summary>(theme, where it came from), following the canvas actually in use.</summary>
        public static Tuple<string, string> RevitTheme(string fallback = "dark")
        {
            string system = RevoBIM.Helpers.SystemTheme.Name();
            if (system != null) return Tuple.Create(system, "Windows theme");
            Autodesk.Revit.DB.Color colour = null;
            try
            {
                // ColorOptions arrived in 2024; asked by name so R23 builds too
                Type t = typeof(Autodesk.Revit.DB.Element).Assembly.GetType("Autodesk.Revit.DB.ColorOptions");
                object opts = t != null ? t.GetMethod("GetColorOptions").Invoke(null, null) : null;
                colour = opts != null ? t.GetProperty("BackgroundColor").GetValue(opts, null) as Autodesk.Revit.DB.Color : null;
            }
            catch (Exception)
            {
                colour = null;
            }
            if (colour == null)
            {
                try
                {
                    var app = SmRunner.App;
                    if (app != null)
                    {
                        var prop = app.Application.GetType().GetProperty("BackgroundColor");
                        if (prop != null) colour = prop.GetValue(app.Application, null) as Autodesk.Revit.DB.Color;
                    }
                }
                catch (Exception)
                {
                    colour = null;
                }
            }
            if (colour != null)
            {
                try
                {
                    return Tuple.Create(ThemeFromColour(colour.Red, colour.Green, colour.Blue),
                                        "canvas colour " + colour.Red + "," + colour.Green + "," + colour.Blue);
                }
                catch (Exception)
                {
                }
            }
            try
            {
                string text = RevitCompat.CanvasTheme().ToString().ToLowerInvariant();
                if (text.Contains("dark")) return Tuple.Create("dark", "CurrentCanvasTheme");
                if (text.Contains("light")) return Tuple.Create("light", "CurrentCanvasTheme");
            }
            catch (Exception)
            {
            }
            return Tuple.Create(fallback, "default");
        }

        public static string ResolveTheme()
        {
            if (ThemeMode == "dark" || ThemeMode == "light")
            {
                ThemeName = ThemeMode;
                ThemeSource = "chosen";
            }
            else
            {
                var t = RevitTheme();
                ThemeName = t.Item1;
                ThemeSource = t.Item2;
            }
            return ThemeName;
        }

        public static string NextThemeMode(string mode)
        {
            int i = Array.IndexOf(ThemeModes, mode);
            if (i < 0) i = 0;
            return ThemeModes[(i + 1) % ThemeModes.Length];
        }

        /// <summary>Write the current palette into a window's resources; its XAML names these through DynamicResource.</summary>
        public static void ApplyPalette(Window window)
        {
            foreach (var kv in Palettes[ThemeName])
            {
                try { window.Resources[kv.Key] = Brush(kv.Value); } catch (Exception) { }
            }
            var chipText = window.FindName("ThemeChipText") as System.Windows.Controls.TextBlock;
            var chip = window.FindName("ThemeChip") as System.Windows.Controls.Button;
            if (chipText != null) chipText.Text = ThemeLabels[ThemeMode];
            if (chip != null)
            {
                chip.ToolTip = "Theme: " + ThemeLabels[ThemeMode] + " (" +
                               (ThemeMode == "follow" ? "following Windows - " + ThemeSource + ", " + ThemeName : ThemeName) +
                               "). Click for " + ThemeLabels[NextThemeMode(ThemeMode)] + ".";
            }
        }

        public static void RepaintAll()
        {
            foreach (var entry in Themed.ToList())
            {
                ApplyPalette(entry.Item1);
                if (entry.Item2 != null)
                {
                    try { entry.Item2(); } catch (Exception) { }
                }
            }
        }

        /// <summary>Theme one window: paint it now, wire its chip, follow Revit while it is open, forget it when it closes.</summary>
        public static void RegisterThemeWindow(Window window, Action rebuild = null)
        {
            var entry = Tuple.Create(window, rebuild);
            Themed.Add(entry);
            ApplyPalette(window);
            var chip = window.FindName("ThemeChip") as System.Windows.Controls.Button;
            if (chip != null)
            {
                chip.Click += (s, e) =>
                {
                    ThemeMode = NextThemeMode(ThemeMode);
                    if (ThemeSettings != null)
                    {
                        ThemeSettings["theme_mode"] = ThemeMode;
                        SaveSettings(ThemeSettings);
                    }
                    ResolveTheme();
                    RepaintAll();
                };
            }
            window.Activated += (s, e) =>
            {
                if (ThemeMode != "follow") return;
                string before = ThemeName;
                if (ResolveTheme() != before) RepaintAll();
            };
            window.Closed += (s, e) => Themed.Remove(entry);
        }

        // ---------------------------------------------------------------- brushes
        private static readonly Dictionary<string, SolidColorBrush> BrushCache = new Dictionary<string, SolidColorBrush>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A frozen brush for a hex colour, made once and shared.</summary>
        public static SolidColorBrush Brush(string hex)
        {
            SolidColorBrush b;
            if (BrushCache.TryGetValue(hex, out b)) return b;
            string h = hex.TrimStart('#');
            b = new SolidColorBrush(Color.FromRgb(byte.Parse(h.Substring(0, 2), NumberStyles.HexNumber),
                                                  byte.Parse(h.Substring(2, 2), NumberStyles.HexNumber),
                                                  byte.Parse(h.Substring(4, 2), NumberStyles.HexNumber)));
            b.Freeze();
            BrushCache[hex] = b;
            return b;
        }

        // ---------------------------------------------------------------- layouts
        const string Prefix = "RevoBIM.UI.StyleManager.Layouts.";
        static string _shared;

        /// <summary>The shared styles with the dark palette baked in, so a window opens in the right colours before any code runs.</summary>
        public static string SharedStyles()
        {
            if (_shared != null) return _shared;
            var brushes = new StringBuilder();
            foreach (var kv in Palettes["dark"].OrderBy(k => k.Key, StringComparer.Ordinal))
                brushes.Append("    <SolidColorBrush x:Key=\"" + kv.Key + "\" Color=\"" + kv.Value + "\"/>\n");
            _shared = XamlLoader.ReadResource(Prefix + "Shared.xaml").Replace("<!--BRUSHES-->", brushes.ToString());
            return _shared;
        }

        /// <summary>Parse a layout and name it in the error if it will not load.</summary>
        public static T Load<T>(string file) where T : class
        {
            string text = XamlLoader.ReadResource(Prefix + file).Replace("__STYLES__", SharedStyles());
            try
            {
                return (T)XamlReader.Parse(text);
            }
            catch (Exception ex)
            {
                throw new Exception("XAML block \"" + file + "\" failed to load: " + ex.Message, ex);
            }
        }

        /// <summary>Remove the light non-client strip WPF leaves on a WindowStyle=None window, keeping resize.</summary>
        public static void ApplyWindowChrome(Window window)
        {
            try
            {
                var chrome = new WindowChrome
                {
                    CaptionHeight = 0,
                    CornerRadius = new CornerRadius(0),
                    GlassFrameThickness = new Thickness(0),
                    ResizeBorderThickness = new Thickness(6),
                    UseAeroCaptionButtons = false,
                };
                WindowChrome.SetWindowChrome(window, chrome);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Open Explorer with the file selected (or the folder if missing).</summary>
        public static bool OpenInExplorer(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
                    return true;
                }
                string folder = Directory.Exists(path ?? "") ? path : Path.GetDirectoryName(path ?? "");
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
                    return true;
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        // ---------------------------------------------------------------- debug log
        public const int LogCap = 6000;
        public const int LogTrim = 1000;
        static readonly string[] ErrorWords = { "ERROR", "Traceback", "Could not", "failed", "aborted" };

        public static int TrimLog(List<string> lines, int cap = LogCap, int trim = LogTrim)
        {
            if (lines.Count <= cap) return 0;
            int drop = lines.Count - cap + trim;
            lines.RemoveRange(0, drop);
            return drop;
        }

        public static bool IsErrorLine(string text)
        {
            text = S(text);
            return ErrorWords.Any(w => text.Contains(w));
        }

        /// <summary>Debug lines for one tab: which fields came back blank on how many types, and which built-in names this build lacks.</summary>
        public static List<string> FieldCoverage(IList<SmRow> rows, IEnumerable<SmField> fields)
        {
            int total = rows.Count;
            var outList = new List<string>();
            if (total == 0) return outList;
            foreach (SmField f in fields ?? Array.Empty<SmField>())
            {
                int blank = rows.Count(r => r.Value(f.Column).Trim().Length == 0);
                if (blank == 0) continue;
                var missing = f.Names.Where(n => Bip(n) == null).ToList();
                outList.Add("field " + f.Column + " blank on " + blank + "/" + total + " - built-in " + string.Join("/", f.Names) +
                            (missing.Count > 0 ? " (not on this build: " + string.Join("/", missing) + ")" : "") + ", labels " +
                            (f.Labels.Length > 0 ? string.Join("/", f.Labels.Select(l => "\"" + l + "\"")) : "none"));
            }
            return outList;
        }

        public static string Pad(string key, int width)
        {
            return key.Length >= width ? key : key + new string(' ', width - key.Length);
        }
    }
}
