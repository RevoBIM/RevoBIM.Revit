using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.SystemOffset;

using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Border = System.Windows.Controls.Border;
using Orientation = System.Windows.Controls.Orientation;
using View = Autodesk.Revit.DB.View;

namespace RevoBIM.UI.SystemOffset
{
    /// <summary>
    /// The System Offset windows: the offset prompt (offset_prompt.py), the Click System prompt (angle_prompt.py), the settings
    /// (settings_window.py), the results (results_window.py) and the Clash Offset preview (clash_window.py). All modal, raised from
    /// inside the command. The pyRevit XAML is loaded verbatim; it names no handlers, so everything is wired here by name.
    /// </summary>
    public static class SoWindows
    {
        private static T Find<T>(Window window, string name) where T : class { return window.FindName(name) as T; }

        private static void Status(Window window, string text)
        {
            var block = Find<TextBlock>(window, "StatusText");
            if (block != null) block.Text = text ?? "";
        }

        private static bool TryNumber(string text, out double value)
        {
            return double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static TextBlock Line(Window window, string text, string key, bool bold = false, double indent = 0, double size = 12.5)
        {
            var block = new TextBlock
            {
                Text = text ?? "", TextWrapping = TextWrapping.Wrap, FontFamily = window.FontFamily, FontSize = size, Margin = new Thickness(indent, 2, 0, 2),
            };
            block.SetResourceReference(TextBlock.ForegroundProperty, key);
            if (bold) block.FontWeight = FontWeights.Bold;
            return block;
        }

        private static Border Rule()
        {
            var rule = new Border { Height = 1, Margin = new Thickness(0, 9, 0, 9) };
            rule.SetResourceReference(Border.BackgroundProperty, "EdgeBrush");
            return rule;
        }

        // ------------------------------------------------------------------ the offset prompt

        private static readonly string[][] DirectionButtons =
        {
            new[] { "up", "UpButton" }, new[] { "down", "DownButton" }, new[] { "left", "LeftButton" }, new[] { "right", "RightButton" },
        };

        /// <summary>Distance and direction, or null if cancelled. The chip is the only place the theme is set, so it writes straight through.</summary>
        public static Tuple<double, string> AskOffset(SoAnalysis analysis, Dictionary<string, string> settings, string toolName)
        {
            string themeSetting = SoCore.Get(settings, "theme");
            string applied;
            Window window = SoUi.LoadWindow("OffsetPrompt.xaml", themeSetting, out applied);
            Func<string> palette = SoUi.WireThemeChip(window, themeSetting, setting =>
            {
                Dictionary<string, string> values = SoCore.LoadSettings();
                values["theme"] = setting;
                SoCore.SaveSettings(values);
            });
            SoUi.Dress(window, palette);
            Tuple<double, string> answer = null;

            var name = Find<TextBlock>(window, "ToolNameText");
            if (name != null) name.Text = toolName;
            var which = Find<TextBlock>(window, "WhichWayText");
            if (which != null)
            {
                which.Text = analysis.Mode == SoModel.ModeBreak ? "Which way to step it" : "Which way";
                if (analysis.Bank.Count > 1) which.Text += "  (" + analysis.Bank.Count + " runs)";
            }
            var box = Find<TextBox>(window, "DistanceBox");
            if (box != null)
            {
                box.Text = SoCore.F0(analysis.DefaultDistanceMm);
                try
                {
                    box.SelectAll();
                    box.Focus();
                }
                catch (Exception)
                {
                }
            }
            double factor = SoCore.AsFloat(SoCore.Get(settings, "width_factor"), 1.0);
            string kind = string.IsNullOrEmpty(analysis.Kind) ? "service" : analysis.Kind;
            var note = Find<TextBlock>(window, "DefaultNote");
            if (note != null)
                note.Text = analysis.WidthMm > 0
                    ? SoCore.G(factor) + " x the " + SoCore.F0(analysis.WidthMm) + "mm " + kind + ", rounded up to " + SoCore.F0(SoCore.RoundMm) + "mm."
                    : "That " + kind + " carries no size to work from, so the minimum was used.";
            var room = Find<TextBlock>(window, "RoomNote");
            if (room != null)
            {
                room.Text = analysis.MaxDistanceMm == null
                    ? SoCore.F0(analysis.SpanMm) + "mm between the clicks, square bends - any distance fits."
                    : SoCore.F0(analysis.SpanMm) + "mm between the clicks at " + SoCore.F0(analysis.AngleDeg) + " degrees, so up to " +
                      SoCore.F0(analysis.MaxDistanceMm.Value) + "mm fits.";
                if (analysis.Mode == SoModel.ModeBreak) room.Text += " The run is cut at the second click and what lies beyond it stays put.";
            }
            foreach (string[] pair in DirectionButtons)
            {
                var button = Find<Button>(window, pair[1]);
                if (button == null) continue;
                bool allowed = analysis.DirectionKeys.Contains(pair[0]);
                button.IsEnabled = allowed;
                if (!allowed) button.ToolTip = "A vertical run has no " + pair[0] + ". Use left or right.";
                string chosen = pair[0];
                button.Click += (s, a) => SoUi.Safe("offset direction", () =>
                {
                    string text = box != null ? (box.Text ?? "").Trim() : "";
                    double value;
                    if (!TryNumber(text, out value))
                    {
                        Status(window, "\"" + text + "\" is not a number.");
                        return;
                    }
                    if (value <= 0)
                    {
                        Status(window, "The offset has to be more than nothing.");
                        return;
                    }
                    if (analysis.MaxDistanceMm != null && value > analysis.MaxDistanceMm.Value + 1.0e-6)
                    {
                        Status(window, SoCore.F0(value) + "mm will not fit between the clicks - " + SoCore.F0(analysis.MaxDistanceMm.Value) + "mm is the most, or use 90 degree bends.");
                        return;
                    }
                    answer = Tuple.Create(value, chosen);
                    window.Close();
                });
            }
            foreach (string close in new[] { "CancelButton", "CloseButton" })
            {
                var button = Find<Button>(window, close);
                if (button != null) button.Click += (s, a) => SoUi.Safe("cancel", () => { answer = null; window.Close(); });
            }
            SoUi.WireDrag(window);
            window.KeyDown += (s, a) => SoUi.Safe("keys", () =>
            {
                if (a.Key == Key.Escape)
                {
                    answer = null;
                    window.Close();
                }
            });
            Status(window, "Pick a direction, or Escape to cancel this one.");
            SoUi.OwnToRevit(window);
            try { window.ShowDialog(); }
            catch (Exception error)
            {
                SoUi.ReportError("The offset prompt would not open", error);
                return null;
            }
            return answer;
        }

        // ------------------------------------------------------------------ the Click System prompt

        private static readonly Tuple<string, double>[] StandardAngles =
        {
            Tuple.Create("Angle90", 90.0), Tuple.Create("Angle45", 45.0), Tuple.Create("Angle30", 30.0), Tuple.Create("Angle225", 22.5),
        };

        private const double MinAngle = 5.0, MaxAngle = 90.0, MinLengthMm = 10.0;

        /// <summary>
        /// What to do next: horizontal bends, a rise, or null to finish. A tile SELECTS an angle; the green button goes back to Revit,
        /// so an angle and a length can be set in the same visit.
        /// </summary>
        public static SoAngleAnswer AskAngle(SoAngleState state, Dictionary<string, string> settings)
        {
            string themeSetting = SoCore.Get(settings, "theme");
            string applied;
            Window window = SoUi.LoadWindow("AnglePrompt.xaml", themeSetting, out applied);
            Func<string> palette = SoUi.WireThemeChip(window, themeSetting, null);
            SoUi.Dress(window, palette);
            SoAngleAnswer answer = null;

            Action<string, string> setBox = (n, t) => { var b = Find<TextBox>(window, n); if (b != null) b.Text = t; };
            setBox("ManualBox", SoCore.G(state.Angle));
            setBox("LengthBox", state.LegMm == null || state.LegMm.Value == 0 ? "" : SoCore.G(state.LegMm.Value));
            setBox("HeightBox", SoCore.G(state.HeightMm == 0 ? 500.0 : state.HeightMm));
            setBox("RiseAngleBox", SoCore.G(state.RiseAngle == 0 ? 45.0 : state.RiseAngle));
            setBox("LeadBox", SoCore.G(state.LeadMm));

            Action<double> mark = angle =>
            {
                foreach (Tuple<string, double> tile in StandardAngles)
                {
                    var button = Find<Button>(window, tile.Item1);
                    if (button == null) continue;
                    try { button.Style = (Style)window.FindResource(Math.Abs(tile.Item2 - angle) < 1.0e-6 ? "DirTileOn" : "DirTile"); } catch (Exception) { }
                }
            };
            mark(state.Angle);
            var keep = Find<CheckBox>(window, "KeepCheck");
            if (keep != null) keep.IsChecked = state.Keep;
            var note = Find<TextBlock>(window, "BankNote");
            if (note != null)
                note.Text = state.Bank > 1
                    ? state.Bank + " runs are being routed together. They stay parallel and keep their spacing round every corner."
                    : "Applies to the corner your next click places.";
            Status(window, "Place bends, or take the run up or down. Finish to stop.");

            Func<bool> keepIt = () => { try { return keep == null || keep.IsChecked == true; } catch (Exception) { return true; } };
            Func<string, string> text = n => { var b = Find<TextBox>(window, n); return b != null ? (b.Text ?? "").Trim() : ""; };
            Func<string, string, double?> readAngle = (boxName, label) =>
            {
                string t = text(boxName);
                double value;
                if (!TryNumber(t, out value))
                {
                    Status(window, "\"" + t + "\" is not an angle.");
                    return null;
                }
                if (value < MinAngle || value > MaxAngle)
                {
                    Status(window, label + " has to be between " + SoCore.G(MinAngle) + " and " + SoCore.G(MaxAngle) + " degrees.");
                    return null;
                }
                return value;
            };

            Action horizontal = () =>
            {
                double? angle = readAngle("ManualBox", "The angle");
                if (angle == null) return;
                string lengthText = text("LengthBox");
                double? length = null;
                if (lengthText.Length > 0)
                {
                    double value;
                    if (!TryNumber(lengthText, out value))
                    {
                        Status(window, "\"" + lengthText + "\" is not a length. Leave it blank to run to the click.");
                        return;
                    }
                    if (value < MinLengthMm)
                    {
                        Status(window, "A length under " + SoCore.G(MinLengthMm) + "mm has nothing to bend from.");
                        return;
                    }
                    length = value;
                }
                answer = new SoAngleAnswer { Vertical = false, Angle = angle.Value, LegMm = length, Keep = keepIt() };
                window.Close();
            };
            Action<string> vertical = way =>
            {
                string heightText = text("HeightBox");
                double height;
                if (!TryNumber(heightText, out height))
                {
                    Status(window, "\"" + heightText + "\" is not a height.");
                    return;
                }
                if (Math.Abs(height) < MinLengthMm)
                {
                    Status(window, "A height under " + SoCore.G(MinLengthMm) + "mm has nothing to bend into.");
                    return;
                }
                double? rise = readAngle("RiseAngleBox", "The rise angle");
                if (rise == null) return;
                string leadText = text("LeadBox");
                double lead = 0.0;
                if (leadText.Length > 0)
                {
                    if (!TryNumber(leadText, out lead))
                    {
                        Status(window, "\"" + leadText + "\" is not a distance.");
                        return;
                    }
                    if (lead < 0)
                    {
                        Status(window, "The run on cannot be negative.");
                        return;
                    }
                }
                answer = new SoAngleAnswer { Vertical = true, Way = way, HeightMm = Math.Abs(height), RiseAngle = rise.Value, LeadMm = lead, Keep = keepIt() };
                window.Close();
            };
            Action finish = () =>
            {
                answer = null;
                window.Close();
            };

            foreach (Tuple<string, double> tile in StandardAngles)
            {
                var button = Find<Button>(window, tile.Item1);
                if (button == null) continue;
                double value = tile.Item2;
                button.Click += (s, a) => SoUi.Safe("angle tile", () =>
                {
                    setBox("ManualBox", SoCore.G(value));
                    mark(value);
                    Status(window, SoCore.G(value) + " degrees. Place Horizontal Bends to carry on.");
                });
            }
            var place = Find<Button>(window, "PlaceHorizontalButton");
            if (place != null) place.Click += (s, a) => SoUi.Safe("place horizontal", horizontal);
            foreach (string[] pair in new[] { new[] { "SetUpButton", "up" }, new[] { "SetDownButton", "down" } })
            {
                var button = Find<Button>(window, pair[0]);
                string way = pair[1];
                if (button != null) button.Click += (s, a) => SoUi.Safe("set " + way, () => vertical(way));
            }
            foreach (string close in new[] { "CancelButton", "CloseButton" })
            {
                var button = Find<Button>(window, close);
                if (button != null) button.Click += (s, a) => SoUi.Safe("finish", finish);
            }
            SoUi.WireDrag(window);
            window.KeyDown += (s, a) => SoUi.Safe("keys", () =>
            {
                if (a.Key == Key.Escape) finish();
                else if (a.Key == Key.Enter) horizontal();
            });
            SoUi.OwnToRevit(window);
            try { window.ShowDialog(); }
            catch (Exception error)
            {
                SoUi.ReportError("The angle prompt would not open", error);
                return null;
            }
            return answer;
        }

        // ------------------------------------------------------------------ settings

        private static readonly string[][] AngleChoices =
        {
            new[] { "22.5", "22.5 degrees" }, new[] { "30", "30 degrees" }, new[] { "45", "45 degrees" }, new[] { "60", "60 degrees" },
            new[] { "90", "90 degrees, a square offset" },
        };

        /// <summary>Two settings - how far and at what angle - and the theme. True when Apply saved them.</summary>
        public static bool ShowSettings(UIApplication uiapp)
        {
            Dictionary<string, string> settings = SoCore.LoadSettings();
            string themeSetting = SoCore.Get(settings, "theme");
            string applied;
            Window window = SoUi.LoadWindow("SystemOffsetSettings.xaml", themeSetting, out applied);
            bool saved = false;
            Func<string> palette = SoUi.WireThemeChip(window, themeSetting, setting =>
            {
                themeSetting = setting;
                Status(window, "Theme set. Press Apply to keep it.");
            });
            SoUi.Dress(window, palette);
            new SoChrome(window);

            var factorBox = Find<TextBox>(window, "WidthFactorBox");
            if (factorBox != null) factorBox.Text = SoCore.Get(settings, "width_factor");
            var combo = Find<ComboBox>(window, "AngleCombo");
            if (combo != null)
            {
                combo.Items.Clear();
                int wanted = 0;
                string current = SoCore.Get(settings, "angle").Trim().ToLowerInvariant();
                for (int i = 0; i < AngleChoices.Length; i++)
                {
                    combo.Items.Add(AngleChoices[i][1]);
                    if (AngleChoices[i][0] == current) wanted = i;
                }
                combo.SelectedIndex = wanted;
            }
            var distanceNote = Find<TextBlock>(window, "DistanceNote");
            if (distanceNote != null)
                distanceNote.Text = "The prompt opens with this, rounded up to " + SoCore.F0(SoCore.RoundMm) + "mm and never under " + SoCore.F0(SoCore.MinOffsetMm) +
                                    "mm, and lets it be changed for that one offset.";
            var angleNote = Find<TextBlock>(window, "AngleNote");
            if (angleNote != null)
                angleNote.Text = "Each bend eats offset / tan(angle) of the run, so a 45 degree offset needs the two clicks at least twice the offset apart. " +
                                 "90 degrees needs almost nothing.";
            Status(window, SoCore.SettingsPath());

            var applyButton = Find<Button>(window, "ApplyButton");
            if (applyButton != null)
                applyButton.Click += (s, a) => SoUi.Safe("apply", () =>
                {
                    var values = new Dictionary<string, string>(settings);
                    int index = combo != null ? combo.SelectedIndex : -1;
                    values["angle"] = index >= 0 && index < AngleChoices.Length ? AngleChoices[index][0] : "45";
                    values["theme"] = themeSetting;
                    if (factorBox != null)
                    {
                        string text = (factorBox.Text ?? "").Trim();
                        double number;
                        if (!TryNumber(text, out number))
                        {
                            Status(window, "\"" + text + "\" is not a number.");
                            return;
                        }
                        if (number < 0.1 || number > 20.0)
                        {
                            Status(window, "The multiplier has to be between 0.1 and 20.");
                            return;
                        }
                        values["width_factor"] = text;
                    }
                    if (SoCore.SaveSettings(values))
                    {
                        saved = true;
                        window.Close();
                    }
                    else Status(window, "Could not write " + SoCore.SettingsPath());
                });
            var cancel = Find<Button>(window, "CancelButton");
            if (cancel != null) cancel.Click += (s, a) => SoUi.Safe("cancel", () => window.Close());
            var shortcut = Find<Button>(window, "ShortcutButton");
            if (shortcut != null)
                shortcut.Click += (s, a) => SoUi.Safe("shortcuts", () =>
                {
                    // PostCommand launches Revit's Keyboard Shortcuts dialog once this window closes
                    try
                    {
                        RevitCommandId id = RevitCommandId.LookupPostableCommandId(PostableCommand.KeyboardShortcuts);
                        if (uiapp != null && id != null)
                        {
                            uiapp.PostCommand(id);
                            Status(window, "Search for \"System Offset\". Close this window for the dialog to appear.");
                            return;
                        }
                    }
                    catch (Exception)
                    {
                    }
                    Status(window, "Open View > User Interface > Keyboard Shortcuts and search for \"System Offset\".");
                });
            SoUi.OwnToRevit(window);
            window.ShowDialog();
            return saved;
        }

        // ------------------------------------------------------------------ results

        /// <summary>Put the run in front of the user. Never raises.</summary>
        public static void ShowResults(List<SoRecord> records, Dictionary<string, string> settings, string toolName)
        {
            Window window;
            string applied;
            string themeSetting = SoCore.Get(settings, "theme");
            try { window = SoUi.LoadWindow("SystemOffsetResults.xaml", themeSetting, out applied); }
            catch (Exception error)
            {
                SoUi.ReportError("The results window would not load", error);
                return;
            }
            var name = Find<TextBlock>(window, "ToolNameText");
            if (name != null) name.Text = toolName;
            Func<string> palette = SoUi.WireThemeChip(window, themeSetting, null);
            SoUi.Dress(window, palette);
            new SoChrome(window);

            int done = records.Count(r => r.Ok), failed = records.Count - done, flagged = records.Count(r => r.Ok && r.Problems.Count > 0);
            var summary = Find<TextBlock>(window, "SummaryText");
            if (summary != null)
            {
                if (failed > 0 && done > 0) summary.Text = done + " done, " + failed + " not";
                else if (failed > 0) summary.Text = failed > 1 ? "Nothing was offset" : "That one could not be offset";
                else if (flagged > 0) summary.Text = "Done, but " + (flagged == 1 ? "one" : flagged.ToString(CultureInfo.InvariantCulture)) + " needs a look";
                else summary.Text = "Done";
            }
            List<SoRecord> shown = SoCore.WorthShowing(records);
            var panel = Find<StackPanel>(window, "RowsPanel");
            if (panel != null)
            {
                if (shown.Count == 0) panel.Children.Add(Line(window, "Nothing was picked.", "MutedText"));
                for (int i = 0; i < shown.Count; i++)
                {
                    SoRecord record = shown[i];
                    var block = new StackPanel();
                    string kind = string.IsNullOrEmpty(record.Kind) ? "element" : record.Kind;
                    block.Children.Add(Line(window, char.ToUpperInvariant(kind[0]) + kind.Substring(1) + "  -  element " + record.ElementId, record.Ok ? "Green" : "Red", true));
                    if (record.Ok)
                    {
                        // a routed run has no single offset distance or direction to report
                        if (record.Mode != "click") block.Children.Add(Line(window, SoCore.DescribeRun(record.DistanceMm, record.AngleDeg, record.Direction), "BodyText", false, 12));
                    }
                    else block.Children.Add(Line(window, record.Reason, "BodyText", false, 12));
                    foreach (string trouble in record.Problems) block.Children.Add(Line(window, "- " + trouble, "Orange", false, 12));
                    foreach (string text in record.Notes) block.Children.Add(Line(window, "- " + text, "MutedText", false, 12));
                    if (i < shown.Count - 1) block.Children.Add(Rule());
                    panel.Children.Add(block);
                }
            }
            Status(window, "Settings: " + SoCore.SettingsPath());
            var ok = Find<Button>(window, "OkButton");
            if (ok != null) ok.Click += (s, a) => SoUi.Safe("ok", () => window.Close());
            SoUi.OwnToRevit(window);
            try { window.ShowDialog(); }
            catch (Exception error) { SoUi.ReportError("The results window would not open", error); }
        }

        // ------------------------------------------------------------------ the Clash Offset preview

        private static readonly string[] Ways = { "up", "down", "left", "right" };

        /// <summary>
        /// Shows what it worked out before anything is written: which way round each clash, how far and why. The clearances recalculate
        /// everything; the direction can be overruled per clash. Returns the clashes to act on, or null.
        /// </summary>
        public static List<SoClashFound> AskClash(Document doc, View view, List<Element> services, List<SoObstruction> obstructions,
                                                  Dictionary<string, string> settings)
        {
            string themeSetting = SoCore.Get(settings, "theme");
            string applied;
            Window window = SoUi.LoadWindow("ClashOffset.xaml", themeSetting, out applied);
            Func<string> palette = SoUi.WireThemeChip(window, themeSetting, null);
            SoUi.Dress(window, palette);
            new SoChrome(window);

            var clearanceBox = Find<TextBox>(window, "ClearanceBox");
            var leadBox = Find<TextBox>(window, "LeadBox");
            if (clearanceBox != null) clearanceBox.Text = SoCore.Get(settings, "clash_clearance");
            if (leadBox != null) leadBox.Text = SoCore.Get(settings, "clash_lead");

            var overrides = new Dictionary<int, string>();
            var found = new List<SoClashFound>();
            List<SoClashFound> answer = null;
            Func<TextBox, double, double> number = (box, fallback) =>
            {
                double v;
                return box != null && TryNumber(box.Text, out v) ? v : fallback;
            };

            Action recalculate = null;
            Action paint = () =>
            {
                var panel = Find<StackPanel>(window, "RowsPanel");
                if (panel == null) return;
                panel.Children.Clear();
                int workable = 0;
                foreach (SoClashFound clash in found)
                {
                    var block = new StackPanel();
                    block.Children.Add(Line(window, clash.Label, clash.Ok ? "Green" : "Red", true, 0, 13));
                    if (clash.Ok)
                    {
                        workable++;
                        block.Children.Add(Line(window, SoClash.Explain(clash), "BodyText", false, 12));
                        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 6, 0, 2) };
                        row.Children.Add(Line(window, "Go", "MutedText"));
                        var picker = new ComboBox { Width = 110, Margin = new Thickness(8, 0, 8, 0) };
                        List<string> available = Ways.Where(w => clash.Required.ContainsKey(w) && clash.Required[w] != null).ToList();
                        foreach (string way in available) picker.Items.Add(way);
                        int at = available.IndexOf(clash.Direction);
                        picker.SelectedIndex = at < 0 ? 0 : at;
                        int spot = clash.Index;
                        picker.SelectionChanged += (s, a) => SoUi.Safe("direction", () =>
                        {
                            if (picker.SelectedIndex < 0 || picker.SelectedIndex >= available.Count) return;
                            string picked = available[picker.SelectedIndex];
                            string current;
                            if (overrides.TryGetValue(spot, out current) && current == picked) return;
                            overrides[spot] = picked;
                            recalculate();
                        });
                        row.Children.Add(picker);
                        row.Children.Add(Line(window, string.Join("  ", available.Select(w => w + " " + SoCore.F0(clash.Required[w].Value))), "MutedText"));
                        block.Children.Add(row);
                    }
                    else block.Children.Add(Line(window, clash.Reason, "BodyText", false, 12));
                    block.Children.Add(Rule());
                    panel.Children.Add(block);
                }
                var apply = Find<Button>(window, "ApplyButton");
                if (apply != null) apply.IsEnabled = workable > 0;
                string bank = services.Count > 1 ? " " + services.Count + " services move together." : "";
                Status(window, workable + " of " + found.Count + " can be offset." + bank + " Nothing is written until you press the button.");
            };
            recalculate = () =>
            {
                double clearance = number(clearanceBox, 50.0), lead = number(leadBox, 100.0);
                found.Clear();
                for (int i = 0; i < obstructions.Count; i++)
                {
                    string direction;
                    overrides.TryGetValue(i, out direction);
                    SoClashFound clash = SoClash.FindClash(doc, services, obstructions[i], settings, view, clearance, lead, direction);
                    clash.Label = obstructions[i].Label;
                    clash.Index = i;
                    found.Add(clash);
                }
                paint();
            };

            foreach (TextBox box in new[] { clearanceBox, leadBox })
                if (box != null) box.LostKeyboardFocus += (s, a) => SoUi.Safe("recalculate", recalculate);
            var applyButton = Find<Button>(window, "ApplyButton");
            if (applyButton != null)
                applyButton.Click += (s, a) => SoUi.Safe("apply", () =>
                {
                    Dictionary<string, string> values = new Dictionary<string, string>(settings);
                    values["clash_clearance"] = SoCore.G(number(clearanceBox, 50.0));
                    values["clash_lead"] = SoCore.G(number(leadBox, 100.0));
                    SoCore.SaveSettings(values);
                    answer = found.Where(f => f.Ok).ToList();
                    window.Close();
                });
            var cancel = Find<Button>(window, "CancelButton");
            if (cancel != null) cancel.Click += (s, a) => SoUi.Safe("cancel", () => window.Close());

            recalculate();
            if (services.Count > 1) Status(window, services.Count + " services move together, parallel and evenly spaced.");
            SoUi.OwnToRevit(window);
            window.ShowDialog();
            return answer;
        }
    }
}
