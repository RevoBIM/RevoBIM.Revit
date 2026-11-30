using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.ServiceSpacing;

using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Image = System.Windows.Controls.Image;
using Button = System.Windows.Controls.Button;

namespace RevoBIM.UI.ServiceSpacing
{
    /// <summary>
    /// Service Spacing windows: the settings window (port of Settings.pushbutton\script.py) and the results window (port of
    /// results_window.py). The pyRevit XAML is loaded verbatim; it names no handlers, so everything is wired here by name.
    /// </summary>
    public static class SsWindows
    {
        private const string LayoutPrefix = "RevoBIM.UI.ServiceSpacing.Layouts.";

        private static readonly string[] Axis = { "auto", "horizontal", "vertical" };
        private static readonly string[] Anchor = { "first_along_axis", "first_selected", "largest" };
        private static readonly string[] Order = { "spatial", "selection" };
        private static readonly string[] Mixed = { "larger", "services", "containment" };
        private static readonly string[] Show = { "auto", "always", "never" };

        private static Window Load(string file)
        {
            return XamlLoader.Load<Window>(LayoutPrefix + file, new Dictionary<string, Action<object, EventArgs>>());
        }

        private static void Dress(Window window, UIApplication uiapp)
        {
            var icon = window.FindName("HeaderIcon") as Image;
            if (icon != null)
            {
                try
                {
                    using (Stream stream = typeof(SsWindows).Assembly.GetManifestResourceStream("RevoBIM.Resources.ServiceSpacing.icon.png"))
                    {
                        if (stream != null)
                        {
                            var bitmap = new BitmapImage();
                            bitmap.BeginInit();
                            bitmap.StreamSource = stream;
                            bitmap.CacheOption = BitmapCacheOption.OnLoad;
                            bitmap.EndInit();
                            bitmap.Freeze();
                            icon.Source = bitmap;
                        }
                    }
                }
                catch (Exception)
                {
                }
                try { EggHook.Attach(window, () => "dark", icon); } catch (Exception) { }
            }
            var version = window.FindName("VersionText") as TextBlock;
            if (version != null) version.Text = "v" + SsSettings.Version;
            var header = window.FindName("HeaderBar") as FrameworkElement;
            if (header != null) header.MouseLeftButtonDown += (s, a) => { try { window.DragMove(); } catch (Exception) { } };
            var close = window.FindName("CloseBtn") as Button;
            if (close != null) close.Click += (s, a) => { try { window.Close(); } catch (Exception) { } };
            if (uiapp != null) RevoChrome.OwnToRevit(window, uiapp);
        }

        private static int Index(string[] options, string value)
        {
            int i = Array.IndexOf(options, value);
            return i < 0 ? 0 : i;
        }

        // ------------------------------------------------------------------ settings

        private static void ToWindow(Window window, SsSettings settings)
        {
            Action<string, string> text = (name, key) => ((TextBox)window.FindName(name)).Text = settings.Text(key);
            text("GapServices", "gap_services");
            text("GapContainment", "gap_containment");
            text("GapTrunking", "gap_trunking");
            text("TrunkingToken", "trunking_token");
            text("RoundTo", "round_to");
            text("RowClear", "row_clear_mm");
            text("AngleTolerance", "angle_tolerance_deg");
            text("MaxRun", "max_run_elements");

            Action<string, string[], string> combo = (name, options, key) => ((ComboBox)window.FindName(name)).SelectedIndex = Index(options, settings.Text(key));
            combo("MixedGap", Mixed, "mixed_gap");
            combo("SpacingAxis", Axis, "spacing_axis");
            combo("Anchor", Anchor, "anchor");
            combo("Order", Order, "order");
            combo("ShowResults", Show, "show_results");

            Action<string, string> tick = (name, key) => ((CheckBox)window.FindName(name)).IsChecked = settings.Flag(key);
            tick("IncludeInsulation", "include_insulation");
            tick("TrunkingGapWins", "trunking_gap_wins");
            tick("RowSplit", "row_split");
            tick("SpaceRows", "space_rows");
            tick("MoveRun", "move_run");
            tick("Unpin", "unpin");
        }

        /// <summary>A value that will not parse falls back and is listed, so a typo shows up straight away.</summary>
        private static List<string> FromWindow(Window window, SsSettings settings)
        {
            var complaints = new List<string>();
            var pairs = new[]
            {
                Tuple.Create("GapServices", "gap_services", 0.0), Tuple.Create("GapContainment", "gap_containment", 0.0),
                Tuple.Create("GapTrunking", "gap_trunking", 0.0), Tuple.Create("RowClear", "row_clear_mm", 0.0),
                Tuple.Create("RoundTo", "round_to", 0.0), Tuple.Create("AngleTolerance", "angle_tolerance_deg", 0.0),
                Tuple.Create("MaxRun", "max_run_elements", 1.0),
            };
            foreach (var pair in pairs)
            {
                double fallback = double.Parse(SsSettings.Defaults[pair.Item2], CultureInfo.InvariantCulture);
                double value;
                bool ok = double.TryParse((((TextBox)window.FindName(pair.Item1)).Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                          && value >= pair.Item3;
                if (!ok)
                {
                    value = fallback;
                    complaints.Add(pair.Item2);
                }
                if (pair.Item2 == "max_run_elements") settings.Set(pair.Item2, ((int)value).ToString(CultureInfo.InvariantCulture));
                else settings.Set(pair.Item2, SsSettings.Fmt(value, 1).TrimEnd('0').TrimEnd('.'));
            }
            Func<string, string[], string> combo = (name, options) => options[Math.Max(0, ((ComboBox)window.FindName(name)).SelectedIndex)];
            settings.Set("mixed_gap", combo("MixedGap", Mixed));
            settings.Set("spacing_axis", combo("SpacingAxis", Axis));
            settings.Set("anchor", combo("Anchor", Anchor));
            settings.Set("order", combo("Order", Order));
            settings.Set("show_results", combo("ShowResults", Show));

            string token = (((TextBox)window.FindName("TrunkingToken")).Text ?? "").Trim();
            if (token.Length == 0)
            {
                token = SsSettings.Defaults["trunking_token"];
                complaints.Add("trunking_token");
            }
            settings.Set("trunking_token", token);

            Action<string, string> tick = (name, key) => settings.Set(key, ((CheckBox)window.FindName(name)).IsChecked == true ? "1" : "0");
            tick("IncludeInsulation", "include_insulation");
            tick("TrunkingGapWins", "trunking_gap_wins");
            tick("RowSplit", "row_split");
            tick("SpaceRows", "space_rows");
            tick("MoveRun", "move_run");
            tick("Unpin", "unpin");
            return complaints;
        }

        /// <summary>Opens the folder holding Revit's KeyboardShortcuts.xml, so the command can be bound by name.</summary>
        private static bool OpenShortcuts()
        {
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk", "Revit");
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void ShowSettings(UIApplication uiapp)
        {
            SsSettings settings = SsSettings.Load();
            Window window = Load("ServiceSpacingSettings.xaml");
            Dress(window, uiapp);
            ToWindow(window, settings);
            var status = (TextBlock)window.FindName("StatusText");
            status.Text = SsSettings.SettingsPath();

            ((Button)window.FindName("DefaultsBtn")).Click += (s, a) =>
            {
                ToWindow(window, new SsSettings());
                status.Text = "Defaults loaded - press Apply to save them.";
            };
            ((Button)window.FindName("ShortcutsBtn")).Click += (s, a) =>
            {
                status.Text = OpenShortcuts()
                    ? "Bind keys in Revit: View > User Interface > Keyboard Shortcuts, search 'Service Spacing'."
                    : "The shortcuts folder could not be opened.";
            };
            ((Button)window.FindName("ApplyBtn")).Click += (s, a) =>
            {
                List<string> complaints = FromWindow(window, settings);
                bool saved = SsSettings.Save(settings);
                if (complaints.Count > 0)
                {
                    status.Text = "Saved, but these would not parse and were reset: " + string.Join(", ", complaints);
                    ToWindow(window, settings);
                }
                else if (saved) status.Text = "Saved to " + SsSettings.SettingsPath();
                else status.Text = "The settings file could not be written.";
            };
            window.ShowDialog();
        }

        // ------------------------------------------------------------------ results

        private static string Row(string a, string b, string c, string d, string e, string f, string g)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0,-5}{1,-32}{2,9}{3,16}{4,11}{5,9}{6,8}", a, b, c, d, e, f, g);
        }

        public static string Table(SsResult result, SsSettings settings)
        {
            string header = Row("Row", "Service", "Half w", "Gap", "Centre-cen", "Moved", "Lift");
            var lines = new List<string> { header, new string('-', header.Length) };
            int? previousRow = null;
            foreach (SsRow row in result.Rows)
            {
                string label = row.Label;
                if (label.Length > 31) label = label.Substring(0, 28) + "...";
                bool newRow = previousRow != null && row.Row != previousRow.Value;
                previousRow = row.Row;
                if (newRow) lines.Add("");
                string spacing, gap;
                if (newRow || row.Spacing <= 0.0)
                {
                    spacing = "-";
                    gap = "-";
                }
                else
                {
                    spacing = SsSettings.Fmt(row.Spacing, 1);
                    gap = SsSettings.Fmt(row.Gap, 0) + " (" + (string.IsNullOrEmpty(row.GapLabel) ? "-" : row.GapLabel) + ")";
                }
                lines.Add(Row((row.Row + 1).ToString(CultureInfo.InvariantCulture), label, SsSettings.Fmt(row.Half, 1), gap, spacing,
                              SsSettings.Fmt(row.Move, 1), SsSettings.Fmt(row.Lift, 1)));
                if (row.Carried > 0) lines.Add("     carries " + row.Carried + " connected element(s) with it");
            }
            lines.Add("");
            lines.Add("All values in millimetres.  Centre to centre is (w1 + w2 + clear gap) rounded up to " + SsSettings.Fmt(settings.Number("round_to")) + "mm.");
            lines.Add("Clear gaps: service " + SsSettings.Fmt(settings.Number("gap_services")) + ", cable tray " + SsSettings.Fmt(settings.Number("gap_containment")) +
                      ", trunking " + SsSettings.Fmt(settings.Number("gap_trunking")) + ".");
            if (result.RowCount > 1) lines.Add("Rows split at more than " + SsSettings.Fmt(settings.Number("row_clear_mm")) + "mm top edge to bottom edge.");
            return string.Join("\n", lines);
        }

        public static void ShowResults(SsResult result, SsSettings settings, UIApplication uiapp)
        {
            Window window = Load("ServiceSpacingResults.xaml");
            Dress(window, uiapp);
            ((TextBlock)window.FindName("SummaryText")).Text = result.Rows.Count + " service(s) in " + result.RowCount + " row(s), spaced along the " +
                                                               result.AxisLabel + " axis.  " + result.Moved + " moved.";
            ((TextBlock)window.FindName("TableText")).Text = Table(result, settings);
            List<string> notes = result.Notes.Concat(result.Skipped).ToList();
            if (notes.Count > 0)
            {
                ((TextBlock)window.FindName("NotesText")).Text = string.Join("\n", notes.Select(n => "•  " + n));
                ((UIElement)window.FindName("NotesHeader")).Visibility = Visibility.Visible;
                ((UIElement)window.FindName("NotesBox")).Visibility = Visibility.Visible;
            }
            ((TextBlock)window.FindName("StatusText")).Text = notes.Count == 0 ? "Nothing needed a look." : notes.Count + " item(s) need a look";
            ((Button)window.FindName("OkBtn")).Click += (s, a) => { try { window.Close(); } catch (Exception) { } };
            window.ShowDialog();
        }
    }
}
