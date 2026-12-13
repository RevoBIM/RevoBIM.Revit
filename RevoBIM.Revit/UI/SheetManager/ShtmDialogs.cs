using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using RevoBIM.Tools.SheetManager;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using Panel = System.Windows.Controls.Panel;
using Control = System.Windows.Controls.Control;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.SheetManager
{
    /// <summary>
    /// Find and replace, prefix and suffix, fill down - over the selected rows or every row shown, in the ticked columns, with a preview
    /// before it goes into the pending edits (shtm_edits.EditDialog).
    /// </summary>
    public sealed class ShtmEditDialog
    {
        private readonly List<string> columns;
        private readonly List<ShtmSheet> selected, shown;
        private readonly ShtmEditStore store;
        private readonly Window owner;
        public readonly Window Window;
        private List<ShtmEdit> result = new List<ShtmEdit>();
        private string tab = "replace";
        private readonly Dictionary<string, CheckBox> boxes = new Dictionary<string, CheckBox>(StringComparer.Ordinal);

        public ShtmEditDialog(IList<string> columns, IList<ShtmSheet> selected, IList<ShtmSheet> shown, ShtmEditStore store, string mode, Window owner)
        {
            this.columns = columns.ToList();
            this.selected = selected.ToList();
            this.shown = shown.ToList();
            this.store = store;
            this.owner = owner;
            Window = ShtmUi.LoadWindow("ShtmEdit.xaml", mode);
            new ShtmUi.Chrome(Window);
            ShtmUi.Dress(Window, () => mode);
            FillColumns();
            Wire();
        }

        private T F<T>(string name) where T : class
        {
            return Window.FindName(name) as T;
        }

        private void FillColumns(string needle = "")
        {
            var listing = F<ListBox>("ColumnList");
            listing.Items.Clear();
            needle = (needle ?? "").ToLowerInvariant();
            foreach (string name in columns)
            {
                if (needle.Length > 0 && !name.ToLowerInvariant().Contains(needle)) continue;
                var item = new ListBoxItem();
                ShtmUi.Styled(item, "Lst.Item");
                CheckBox box;
                if (!boxes.TryGetValue(name, out box))
                {
                    box = ShtmUi.CheckBoxOf(name, name == ShtmEdits.NameColumn);
                    box.Checked += (s, e) => ShtmUi.Safe(Refresh);
                    box.Unchecked += (s, e) => ShtmUi.Safe(Refresh);
                    boxes[name] = box;
                }
                var parent = box.Parent as ContentControl;
                if (parent != null) parent.Content = null;
                item.Content = box;
                listing.Items.Add(item);
            }
        }

        private void Wire()
        {
            F<Button>("CancelBtn").Click += ShtmUi.Click(() => Window.Close());
            F<Button>("AddBtn").Click += ShtmUi.Click(() =>
            {
                result = Edits();
                Window.Close();
            });
            F<Button>("TabReplace").Click += ShtmUi.Click(() => Tab("replace"));
            F<Button>("TabAffix").Click += ShtmUi.Click(() => Tab("affix"));
            F<Button>("TabFill").Click += ShtmUi.Click(() => Tab("fill"));
            var scopeSelected = F<RadioButton>("ScopeSelected");
            var scopeShown = F<RadioButton>("ScopeShown");
            scopeSelected.Content = "The selected rows (" + selected.Count + ")";
            scopeShown.Content = "Every row shown (" + shown.Count + ")";
            if (selected.Count > 0) scopeSelected.IsChecked = true;
            else
            {
                scopeShown.IsChecked = true;
                scopeSelected.IsEnabled = false;
            }
            scopeSelected.Checked += (s, e) => ShtmUi.Safe(Refresh);
            scopeShown.Checked += (s, e) => ShtmUi.Safe(Refresh);
            var search = F<TextBox>("ColumnSearch");
            search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, e) => ShtmUi.Safe(() => FillColumns(search.Text)));
            foreach (string name in new[] { "FindBox", "ReplaceBox", "PrefixBox", "SuffixBox", "FillBox" })
                F<TextBox>(name).TextChanged += (s, e) => ShtmUi.Safe(Refresh);
            F<CheckBox>("MatchCase").Checked += (s, e) => ShtmUi.Safe(Refresh);
            F<CheckBox>("MatchCase").Unchecked += (s, e) => ShtmUi.Safe(Refresh);
            Tab("replace");
        }

        private void Tab(string which)
        {
            tab = which;
            var panes = new Dictionary<string, string> { { "replace", "ReplacePane" }, { "affix", "AffixPane" }, { "fill", "FillPane" } };
            var buttons = new Dictionary<string, string> { { "replace", "TabReplace" }, { "affix", "TabAffix" }, { "fill", "TabFill" } };
            foreach (var pair in panes) F<UIElement>(pair.Value).Visibility = pair.Key == which ? Visibility.Visible : Visibility.Collapsed;
            foreach (var pair in buttons)
                F<Control>(pair.Value).SetResourceReference(Control.ForegroundProperty, pair.Key == which ? "OrangeBrush" : "MutedBrush");
            Refresh();
        }

        private List<ShtmSheet> Sheets()
        {
            return F<RadioButton>("ScopeSelected").IsChecked == true && selected.Count > 0 ? selected : shown;
        }

        private List<string> TickedColumns()
        {
            return columns.Where(n => boxes.ContainsKey(n) && boxes[n].IsChecked == true).ToList();
        }

        private List<ShtmEdit> Edits()
        {
            List<ShtmSheet> sheets = Sheets();
            List<string> ticked = TickedColumns();
            if (tab == "replace")
                return ShtmEdits.FindReplace(sheets, ticked, F<TextBox>("FindBox").Text ?? "", F<TextBox>("ReplaceBox").Text ?? "",
                                             F<CheckBox>("MatchCase").IsChecked == true, store);
            if (tab == "affix") return ShtmEdits.Affix(sheets, ticked, F<TextBox>("PrefixBox").Text ?? "", F<TextBox>("SuffixBox").Text ?? "", store);
            var edits = new List<ShtmEdit>();
            foreach (string column in ticked) edits.AddRange(ShtmEdits.FillDown(sheets, column, F<TextBox>("FillBox").Text ?? "", store));
            return edits;
        }

        private void Refresh()
        {
            List<ShtmEdit> edits = Edits();
            List<string> ticked = TickedColumns();
            var lines = new List<string>();
            if (ticked.Count == 0) lines.Add("tick at least one column");
            else if (edits.Count == 0) lines.Add("nothing would change");
            else
            {
                lines.Add(edits.Count + " cell(s) would change:");
                lines.Add("");
                foreach (ShtmEdit edit in edits.Take(40))
                {
                    lines.Add(edit.Column);
                    lines.Add("   " + edit.Original);
                    lines.Add("   \u2192 " + edit.Value);
                }
                if (edits.Count > 40) lines.Add("... and " + (edits.Count - 40) + " more");
            }
            F<TextBlock>("PreviewText").Text = string.Join("\n", lines);
            var button = F<Button>("AddBtn");
            button.IsEnabled = edits.Count > 0;
            button.Content = edits.Count > 0 ? "Add " + edits.Count + " edit(s)" : "Add to pending edits";
            F<TextBlock>("StatusText").Text = Sheets().Count + " sheet(s) in scope, " + ticked.Count + " column(s) ticked";
        }

        public List<ShtmEdit> Show()
        {
            ShtmUi.OwnTo(Window, owner);
            Window.ShowDialog();
            return result;
        }
    }

    /// <summary>The settings window: global settings and the view template presets (shtm_settings.SettingsWindow).</summary>
    public sealed class ShtmSettingsWindow
    {
        private static readonly string[] ThemeLabels = { "Auto - follow Windows", "Dark", "Light" };
        private static readonly string[] ThemeKeys = { "auto", "dark", "light" };
        private static readonly string[] GroupingLabels = { "1st Grouping", "2nd Grouping", "3rd Grouping", "4th Grouping" };
        private static readonly string[] NameLabels = { "Sheet name part 1", "Sheet name part 2", "Sheet name part 3" };
        public const string NoParameter = "(none)";

        private readonly Document doc;
        private readonly Dictionary<string, string> settings;
        private readonly Window owner;
        private readonly string mode;
        public readonly Window Window;
        private Dictionary<string, string> saved;
        private bool applying;
        private Dictionary<string, ShtmPreset> presets = new Dictionary<string, ShtmPreset>(StringComparer.Ordinal);
        private bool presetsChanged;
        private List<string> presetParams = new List<string>();
        private readonly Dictionary<string, string> templateKinds = new Dictionary<string, string>(StringComparer.Ordinal);
        private ShtmValuePicker presetPicker;
        private readonly Dictionary<string, TextBox> presetBoxes = new Dictionary<string, TextBox>(StringComparer.Ordinal);
        private List<ShtmValuePicker> groupingPickers = new List<ShtmValuePicker>();
        private List<ShtmValuePicker> namePickers = new List<ShtmValuePicker>();

        public ShtmSettingsWindow(Document doc, Dictionary<string, string> settings, string mode, Window owner)
        {
            this.doc = doc;
            this.settings = new Dictionary<string, string>(settings, StringComparer.Ordinal);
            this.owner = owner;
            this.mode = mode;
            Window = ShtmUi.LoadWindow("ShtmSettings.xaml", mode);
            new ShtmUi.Chrome(Window);
            ShtmUi.Dress(Window, () => mode);
            Fill();
            Wire();
        }

        private T F<T>(string name) where T : class
        {
            return Window.FindName(name) as T;
        }

        private void Fill()
        {
            var themeBox = F<ComboBox>("ThemeCombo");
            foreach (string label in ThemeLabels) themeBox.Items.Add(ShtmUi.ComboItem(label));
            themeBox.SelectedIndex = Math.Max(0, Array.IndexOf(ThemeKeys, ShtmCore.Get(settings, "theme", "auto")));
            var results = F<ComboBox>("ResultsCombo");
            foreach (string key in ShtmCore.ResultChoices) results.Items.Add(ShtmUi.ComboItem(ShtmCore.ResultLabels[key]));
            results.SelectedIndex = Math.Max(0, Array.IndexOf(ShtmCore.ResultChoices, ShtmCore.Get(settings, "show_results", "needed")));
            F<CheckBox>("IncludePlaceholders").IsChecked = ShtmCore.AsBool(ShtmCore.Get(settings, "include_placeholders"));
            F<CheckBox>("OnlyInSheetList").IsChecked = ShtmCore.AsBool(ShtmCore.Get(settings, "only_in_sheet_list"));
            F<CheckBox>("ConfirmBox").IsChecked = ShtmCore.AsBool(ShtmCore.Get(settings, "confirm_before_write"));
            F<TextBox>("ColumnsBox").Text = ShtmCore.Get(settings, "columns");
            BuildGrouping(ShtmCore.SplitList(ShtmCore.Get(settings, "grouping_parameters")));
            namePickers = Pickers(F<Panel>("NameParamsHost"), NameLabels, ShtmCore.SplitSlots(ShtmCore.Get(settings, "name_parameters")));
            F<TextBox>("NameDelimiter").Text = ShtmCore.DelimiterOf(ShtmCore.Get(settings, "name_delimiter"));
            F<TextBlock>("PathNote").Text = "Saved at " + ShtmCore.SettingsPath();
            BrowserNote();
            BuildPresets();
        }

        // ============ view template presets ============

        private void BuildPresets()
        {
            presets = ShtmBatchRules.PresetsFromText(ShtmCore.Get(settings, "template_presets"));
            presetsChanged = false;
            presetParams = ShtmModel.GroupingParameters(doc, settings);
            templateKinds.Clear();
            try
            {
                foreach (var pair in ShtmModel.ViewTemplates(doc))
                    foreach (var template in pair.Value) templateKinds[template.Value] = pair.Key;
            }
            catch (Exception)
            {
            }
            var names = templateKinds.Keys.OrderBy(n => n, ShtmCore.Natural).ToList();
            var host = F<Panel>("PresetTemplateHost");
            host.Children.Clear();
            presetPicker = new ShtmValuePicker(names, "", null, "pick a view template", true, name => ShtmUi.Safe(() => LoadPreset(name)));
            host.Children.Add(presetPicker.Root);

            var fields = F<Panel>("PresetFieldsHost");
            fields.Children.Clear();
            presetBoxes.Clear();
            foreach (var pair in new[] { new[] { "number", "Sheet number becomes" }, new[] { "name", "Sheet name becomes" }, new[] { "view", "View name becomes" } })
            {
                TextBox box = ShtmUi.TextBoxOf("blank - type it in Duplicate", null, "Txt.Field");
                fields.Children.Add(FieldRow(pair[1], box));
                presetBoxes[pair[0]] = box;
            }
            foreach (string parameter in presetParams)
            {
                List<string> values;
                try
                {
                    values = ShtmModel.ProjectValues(doc, parameter);
                }
                catch (Exception)
                {
                    values = new List<string>();
                }
                var picker = new ShtmValuePicker(values, "", null, "blank - keep each sheet's");
                fields.Children.Add(FieldRow(parameter, picker.Root));
                presetBoxes[parameter] = picker.Box;
            }
            FillPresetList();
        }

        private static FrameworkElement FieldRow(string label, FrameworkElement control)
        {
            var line = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            line.ColumnDefinitions.Add(ShtmUi.Column(170.0));
            line.ColumnDefinitions.Add(ShtmUi.Column(null));
            TextBlock caption = ShtmUi.TextBlockOf(label, "Lbl.Body");
            caption.VerticalAlignment = VerticalAlignment.Center;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            caption.ToolTip = label;
            Grid.SetColumn(caption, 0);
            line.Children.Add(caption);
            Grid.SetColumn(control, 1);
            line.Children.Add(control);
            return line;
        }

        private void FillPresetList()
        {
            var listing = F<ListBox>("PresetList");
            listing.Items.Clear();
            var names = presets.Keys.OrderBy(n => n, ShtmCore.Natural).ToList();
            foreach (string name in names)
            {
                string summary = ShtmBatchRules.PresetSummary(presets[name], presetParams);
                bool missing = !templateKinds.ContainsKey(name);
                var block = new TextBlock
                {
                    Text = name + (missing ? "  (not in this project)" : "") + "   \u2014   " + summary, TextTrimming = TextTrimming.CharacterEllipsis,
                };
                var item = new ListBoxItem { Content = block, ToolTip = name + "\n" + summary, Tag = name };
                ShtmUi.Styled(item, "Lst.Item");
                listing.Items.Add(item);
            }
            F<TextBlock>("PresetListTitle").Text = names.Count > 0
                ? "Presets (" + names.Count + ")"
                : "No presets yet - pick a template above, fill in what it brings, and press Keep preset";
            PaintPresetButtons();
        }

        private void LoadPreset(string name)
        {
            ShtmPreset preset;
            presets.TryGetValue(name ?? "", out preset);
            foreach (var pair in presetBoxes)
            {
                string value = "";
                if (preset != null)
                {
                    if (ShtmBatchRules.IsFixed(pair.Key)) value = preset.Fixed(pair.Key);
                    else preset.Params.TryGetValue(pair.Key, out value);
                }
                pair.Value.Text = value ?? "";
            }
            PaintPresetButtons();
            if (presets.ContainsKey(name ?? "")) F<TextBlock>("StatusText").Text = "editing the preset for " + name;
            else if (!string.IsNullOrEmpty(name))
                F<TextBlock>("StatusText").Text = name + " has no preset yet - fill in what it brings and press Keep preset";
        }

        private ShtmPreset PresetFromFields()
        {
            var preset = new ShtmPreset();
            foreach (var pair in presetBoxes)
            {
                string value = (pair.Value.Text ?? "").Trim();
                if (value.Length == 0) continue;
                if (ShtmBatchRules.IsFixed(pair.Key)) preset.SetFixed(pair.Key, value);
                else preset.Params[pair.Key] = value;
            }
            return preset;
        }

        private void PaintPresetButtons()
        {
            string name = presetPicker == null ? "" : presetPicker.Text.Trim();
            F<Button>("PresetKeepBtn").IsEnabled = name.Length > 0;
            F<Button>("PresetDeleteBtn").IsEnabled = presets.ContainsKey(name);
        }

        private void PresetKeep()
        {
            string name = presetPicker.Text.Trim();
            if (name.Length == 0)
            {
                F<TextBlock>("StatusText").Text = "pick a view template first";
                return;
            }
            ShtmPreset preset = PresetFromFields();
            if (ShtmBatchRules.PresetIsEmpty(preset))
            {
                F<TextBlock>("StatusText").Text = "fill in at least one value - an empty preset fills in nothing";
                return;
            }
            bool replacing = presets.ContainsKey(name);
            ShtmPreset old;
            presets.TryGetValue(name, out old);
            presets[name] = ShtmBatchRules.MergePreset(old, preset, presetParams);
            presetsChanged = true;
            FillPresetList();
            SayUnsaved((replacing ? "Updated" : "Kept") + " the preset for " + name);
        }

        private void PresetDelete()
        {
            string name = presetPicker.Text.Trim();
            if (!presets.ContainsKey(name)) return;
            presets.Remove(name);
            presetsChanged = true;
            // empty the fields too - Apply keeps what is in them, and would put the deleted preset straight back
            LoadPreset(name);
            FillPresetList();
            SayUnsaved("Deleted the preset for " + name);
        }

        private void PresetClear()
        {
            presetPicker.Text = "";
            LoadPreset("");
            F<ListBox>("PresetList").SelectedIndex = -1;
            F<TextBlock>("StatusText").Text = "";
        }

        private void PresetListed()
        {
            var item = F<ListBox>("PresetList").SelectedItem as ListBoxItem;
            if (item == null) return;
            string name = item.Tag as string ?? "";
            presetPicker.Text = name;
            LoadPreset(name);
        }

        /// <summary>(name, merged preset) for what is in the fields when it differs from what is kept, else null.</summary>
        private KeyValuePair<string, ShtmPreset>? PendingPreset()
        {
            if (presetPicker == null) return null;
            string name = presetPicker.Text.Trim();
            if (name.Length == 0) return null;
            ShtmPreset preset = PresetFromFields();
            if (ShtmBatchRules.PresetIsEmpty(preset)) return null;
            ShtmPreset old;
            presets.TryGetValue(name, out old);
            ShtmPreset merged = ShtmBatchRules.MergePreset(old, preset, presetParams);
            if (old != null && old.SameAs(merged)) return null;
            return new KeyValuePair<string, ShtmPreset>(name, merged);
        }

        private void SayUnsaved(string said)
        {
            var status = F<TextBlock>("StatusText");
            status.Text = said + " - press Apply to save it";
            status.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
        }

        private void BuildGrouping(List<string> chosen)
        {
            groupingPickers = Pickers(F<Panel>("GroupingHost"), GroupingLabels, chosen);
        }

        private List<ShtmValuePicker> Pickers(Panel host, string[] labels, List<string> chosen)
        {
            host.Children.Clear();
            var made = new List<ShtmValuePicker>();
            var names = new List<string> { NoParameter };
            names.AddRange(ShtmModel.SheetParameterNames(doc));
            for (int index = 0; index < labels.Length; index++)
            {
                var line = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                line.ColumnDefinitions.Add(ShtmUi.Column(140.0));
                line.ColumnDefinitions.Add(ShtmUi.Column(null));
                TextBlock caption = ShtmUi.TextBlockOf(labels[index], "Lbl.Body");
                caption.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(caption, 0);
                line.Children.Add(caption);
                string current = index < chosen.Count ? chosen[index] : NoParameter;
                if (string.IsNullOrEmpty(current)) current = NoParameter;
                var offered = new List<string>(names);
                if (!offered.Contains(current)) offered.Add(current);
                var picker = new ShtmValuePicker(offered, current, null, "pick a sheet parameter", true);
                Grid.SetColumn(picker.Root, 1);
                line.Children.Add(picker.Root);
                made.Add(picker);
                host.Children.Add(line);
            }
            return made;
        }

        private static List<string> Picked(List<ShtmValuePicker> pickers, bool keepGaps)
        {
            var chosen = new List<string>();
            foreach (ShtmValuePicker picker in pickers)
            {
                string text = picker.Text.Trim();
                if (text == NoParameter) text = "";
                if (text.Length > 0 && chosen.Contains(text)) text = "";
                if (text.Length > 0 || keepGaps) chosen.Add(text);
            }
            return chosen;
        }

        private void BrowserNote()
        {
            List<string> names = ShtmModel.BrowserOrganisation(doc);
            string organisation = ShtmModel.BrowserOrganisationName(doc);
            F<TextBlock>("BrowserNote").Text = names.Count > 0
                ? "\"" + (organisation.Length > 0 ? organisation : "the current browser organisation") + "\" groups sheets by " + string.Join(", ", names)
                : "the project browser is not grouping sheets by a parameter";
        }

        private void Wire()
        {
            F<Button>("CancelBtn").Click += ShtmUi.Click(() => Window.Close());
            Window.Closing += Closing;
            F<Button>("PresetKeepBtn").Click += ShtmUi.Click(PresetKeep);
            F<Button>("PresetDeleteBtn").Click += ShtmUi.Click(PresetDelete);
            F<Button>("PresetClearBtn").Click += ShtmUi.Click(PresetClear);
            F<ListBox>("PresetList").SelectionChanged += (s, e) => ShtmUi.Safe(PresetListed);
            F<Button>("ApplyBtn").Click += ShtmUi.Click(Apply);
            F<Button>("ReadBrowserBtn").Click += ShtmUi.Click(() =>
            {
                List<string> names = ShtmModel.BrowserOrganisation(doc);
                if (names.Count == 0)
                {
                    F<TextBlock>("StatusText").Text = "the project browser is not grouping sheets by a parameter";
                    return;
                }
                BuildGrouping(names);
                F<TextBlock>("StatusText").Text = "read " + names.Count + " grouping parameter(s)";
            });
            F<Button>("ResetDupBtn").Click += ShtmUi.Click(() =>
            {
                ShtmCore.ResetDuplicateOptions(settings);
                F<TextBlock>("StatusText").Text = "the duplicate options are back to their defaults";
            });
        }

        /// <summary>Presets are saved with Apply; closing any other way with unsaved preset changes asks first.</summary>
        private void Closing(object sender, CancelEventArgs e)
        {
            ShtmUi.Safe(() =>
            {
                if (applying) return;
                if (!presetsChanged && PendingPreset() == null) return;
                if (!ShtmUi.Confirm(mode, Window, "Preset changes", "The preset changes have not been saved. Close without saving them?",
                                    "Close without saving", "Go back"))
                    e.Cancel = true;
            });
        }

        private void Apply()
        {
            int index = F<ComboBox>("ThemeCombo").SelectedIndex;
            settings["theme"] = index >= 0 && index < ThemeKeys.Length ? ThemeKeys[index] : "auto";
            index = F<ComboBox>("ResultsCombo").SelectedIndex;
            settings["show_results"] = index >= 0 && index < ShtmCore.ResultChoices.Length ? ShtmCore.ResultChoices[index] : "needed";
            settings["include_placeholders"] = ShtmCore.BoolText(F<CheckBox>("IncludePlaceholders").IsChecked == true);
            settings["only_in_sheet_list"] = ShtmCore.BoolText(F<CheckBox>("OnlyInSheetList").IsChecked == true);
            settings["confirm_before_write"] = ShtmCore.BoolText(F<CheckBox>("ConfirmBox").IsChecked == true);
            settings["columns"] = ShtmCore.JoinList(ShtmCore.SplitList(F<TextBox>("ColumnsBox").Text));
            settings["grouping_parameters"] = ShtmCore.JoinList(Picked(groupingPickers, false));
            settings["name_parameters"] = ShtmCore.JoinSlots(Picked(namePickers, true));
            settings["name_delimiter"] = ShtmCore.DelimiterStored(F<TextBox>("NameDelimiter").Text);
            // what is in the preset fields counts, Keep pressed or not
            var pending = PendingPreset();
            if (pending != null) presets[pending.Value.Key] = pending.Value.Value;
            settings["template_presets"] = ShtmBatchRules.PresetsToText(presets);
            try
            {
                ShtmCore.SaveSettings(settings);
            }
            catch (Exception error)
            {
                F<TextBlock>("StatusText").Text = "could not save: " + error.Message;
                return;
            }
            saved = settings;
            applying = true;
            Window.Close();
        }

        public Dictionary<string, string> Show()
        {
            ShtmUi.OwnTo(Window, owner);
            Window.ShowDialog();
            return saved;
        }
    }
}
