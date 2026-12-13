using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using RevoBIM.Tools.FamilyViewer;

using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.FamilyViewer
{
    /// <summary>The settings dialog (fv_settings_window.py): modal, two columns, written to the plain key=value settings file.</summary>
    public static class FvSettingsWindow
    {
        private static readonly string[][] Themes = { new[] { "follow", "Follow Windows" }, new[] { "dark", "Dark" }, new[] { "light", "Light" } };
        private static readonly string[][] PreviewOn = { new[] { "family", "Family rows" }, new[] { "type", "Type rows" }, new[] { "both", "Both" } };
        private static readonly string[][] Scopes =
        {
            new[] { "project", "The entire project" }, new[] { "view", "The active view" }, new[] { "all", "All families (not placed)" },
        };
        private static readonly string[][] PhaseModes = { new[] { "created", "What was created in the phase" }, new[] { "existing", "What stands in the phase" } };
        private static readonly string[][] OpenIn = { new[] { "pane", "Revit's own dockable pane" }, new[] { "window", "A floating window" } };
        private static readonly string[][] Results =
        {
            new[] { "auto", "Only when something needs a look" }, new[] { "always", "Always" }, new[] { "never", "Never" },
        };

        private static readonly string[][] Checks =
        {
            new[] { "SetShowPreviews", "show_previews" }, new[] { "SetIncludeSystem", "include_system" }, new[] { "SetIncludeAnnotation", "include_annotation" },
            new[] { "SetIgnoreNested", "ignore_nested" }, new[] { "SetFamiliesOpen", "families_open" }, new[] { "SetWatch", "watch_model" },
            new[] { "SetZoom", "zoom_after_select" }, new[] { "SetFollow", "follow_revit" }, new[] { "SetSnap", "snap_on_drag" },
        };

        private static readonly string[][] Boxes =
        {
            new[] { "SetFamilySize", "family_row_size" }, new[] { "SetMaxRows", "max_rows" }, new[] { "SetMaxInstances", "max_instances" },
            new[] { "SetSettle", "settle_ms" }, new[] { "SetDockWidth", "dock_width" }, new[] { "SetDockInset", "dock_top_inset" },
        };

        private static bool IsHex(string text)
        {
            return Regex.IsMatch(text ?? "", "^#([0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$");
        }

        private static void Fill(ComboBox combo, IEnumerable<string[]> pairs, string current)
        {
            combo.Items.Clear();
            int chosen = 0, index = 0;
            foreach (string[] pair in pairs)
            {
                combo.Items.Add(new ComboBoxItem { Content = pair[1], Tag = pair[0] });
                if (pair[0] == current) chosen = index;
                index++;
            }
            combo.SelectedIndex = chosen;
        }

        private static string Picked(ComboBox combo, string fallback)
        {
            var item = combo.SelectedItem as ComboBoxItem;
            return item == null || item.Tag == null ? fallback : item.Tag.ToString();
        }

        private static IEnumerable<string[]> Numbers(IEnumerable<int> values)
        {
            return values.Select(v => new[] { v.ToString(CultureInfo.InvariantCulture), v.ToString(CultureInfo.InvariantCulture) });
        }

        /// <summary>True where Apply (or Reset) was pressed and the settings were written.</summary>
        public static bool Open(Window owner, Dictionary<string, string> settings, List<FvPhase> phases, string palette)
        {
            Window window = FvUi.LoadWindow("FamilyViewerSettings.xaml", palette);
            Func<string, object> find = window.FindName;
            ((TextBlock)find("SettingsVersion")).Text = "v" + FvCore.Version;
            ((TextBlock)find("SetPath")).Text = FvCore.SettingsPath();
            Fill((ComboBox)find("SetTheme"), Themes, FvCore.Get(settings, "theme"));
            // Ctrl + wheel in the tool sets sizes between the listed ones: the size in use is always offered, so Apply does not change it
            int scaleNow = FvCore.AsInt(settings, "ui_scale", 50, 160), pictureNow = FvCore.AsInt(settings, "preview_size", 16, 256);
            Fill((ComboBox)find("SetUiScale"), Numbers(FvCore.UiScales.Concat(new[] { scaleNow }).Distinct().OrderBy(v => v)), scaleNow.ToString(CultureInfo.InvariantCulture));
            Fill((ComboBox)find("SetPreviewSize"), Numbers(FvCore.PreviewSizes.Concat(new[] { pictureNow }).Distinct().OrderBy(v => v)),
                 pictureNow.ToString(CultureInfo.InvariantCulture));
            Fill((ComboBox)find("SetPreviewOn"), PreviewOn, FvCore.Get(settings, "preview_on"));
            Fill((ComboBox)find("SetScope"), Scopes, FvCore.Get(settings, "default_scope"));
            Fill((ComboBox)find("SetPhaseMode"), PhaseModes, FvCore.Get(settings, "phase_mode"));
            Fill((ComboBox)find("SetShowResults"), Results, FvCore.Get(settings, "show_results"));
            Fill((ComboBox)find("SetOpenIn"), OpenIn, FvCore.Get(settings, "open_in"));
            var phasePairs = new List<string[]> { new[] { "", "(every phase)" } };
            foreach (FvPhase entry in phases ?? new List<FvPhase>()) phasePairs.Add(new[] { entry.Name, entry.Name });
            Fill((ComboBox)find("SetPhase"), phasePairs, FvCore.Get(settings, "default_phase"));
            foreach (string[] check in Checks) ((CheckBox)find(check[0])).IsChecked = FvCore.AsBool(settings, check[1]);
            foreach (string[] box in Boxes) ((TextBox)find(box[0])).Text = FvCore.Get(settings, box[1]);
            ((TextBox)find("SetFamilyShade")).Text = FvCore.Get(settings, "family_row_shade");

            bool applied = false;
            Action readBack = () =>
            {
                settings["theme"] = Picked((ComboBox)find("SetTheme"), FvUi.Follow);
                settings["ui_scale"] = Picked((ComboBox)find("SetUiScale"), "100");
                settings["preview_size"] = Picked((ComboBox)find("SetPreviewSize"), "48");
                settings["preview_on"] = Picked((ComboBox)find("SetPreviewOn"), "family");
                settings["default_scope"] = Picked((ComboBox)find("SetScope"), "project");
                settings["phase_mode"] = Picked((ComboBox)find("SetPhaseMode"), "created");
                settings["show_results"] = Picked((ComboBox)find("SetShowResults"), "auto");
                settings["open_in"] = Picked((ComboBox)find("SetOpenIn"), "pane");
                settings["default_phase"] = Picked((ComboBox)find("SetPhase"), "");
                // a colour that will not parse is refused rather than saved and then quietly ignored
                var shadeBox = (TextBox)find("SetFamilyShade");
                string shade = (shadeBox.Text ?? "").Trim();
                if (shade.Length > 0 && !IsHex(shade))
                {
                    shade = "";
                    shadeBox.Text = "";
                }
                settings["family_row_shade"] = shade;
                foreach (string[] check in Checks) settings[check[1]] = ((CheckBox)find(check[0])).IsChecked == true ? "1" : "0";
                // anything that will not parse goes back to the default, so a typo shows up straight away
                foreach (string[] box in Boxes)
                {
                    var field = (TextBox)find(box[0]);
                    int value;
                    if (int.TryParse((field.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                        settings[box[1]] = value.ToString(CultureInfo.InvariantCulture);
                    else
                    {
                        string fallback;
                        settings[box[1]] = FvCore.Defaults.TryGetValue(box[1], out fallback) ? fallback : "0";
                        field.Text = settings[box[1]];
                    }
                }
            };
            ((ButtonBase)find("SetApply")).Click += (s, a) =>
            {
                readBack();
                FvCore.SaveSettings(settings);
                applied = true;
                window.DialogResult = true;
            };
            RoutedEventHandler cancel = (s, a) => window.DialogResult = false;
            ((ButtonBase)find("SetCancel")).Click += cancel;
            ((ButtonBase)find("SetClose")).Click += cancel;
            ((ButtonBase)find("SetReset")).Click += (s, a) =>
            {
                if (!FvUi.Prompt(window, palette, "Reset every setting?",
                                 "Every Family Viewer setting goes back to its default. The parameter columns you have added are kept.", "Reset", "Cancel",
                                 "orange"))
                    return;
                string keep = FvCore.Get(settings, "columns");
                foreach (var pair in FvCore.Defaults) settings[pair.Key] = pair.Value;
                settings["columns"] = keep;
                FvCore.SaveSettings(settings);
                applied = true;
                window.DialogResult = true;
            };
            ((ComboBox)find("SetTheme")).SelectionChanged += (s, a) =>
            {
                try
                {
                    FvUi.SetTheme(window, FvUi.Resolve(Picked((ComboBox)find("SetTheme"), FvUi.Follow), FvUi.RevitCanvas()));
                }
                catch (Exception)
                {
                }
            };
            FvUi.OwnDialog(window, owner);
            FvUi.Drawer(window, (FrameworkElement)find("SetHeader"), (FrameworkElement)find("SetRoot"), find("SetShrink") as Button, null, true);
            try
            {
                window.ShowDialog();
            }
            catch (Exception error)
            {
                FvCore.Log("settings window failed:\n" + error);
                return false;
            }
            return applied;
        }
    }
}
