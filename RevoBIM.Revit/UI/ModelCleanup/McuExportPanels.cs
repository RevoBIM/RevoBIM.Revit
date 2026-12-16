using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using RevoBIM.Tools.IfcExport;
using RevoBIM.Tools.ModelCleanup;
using RevoBIM.Tools.ProSheets;
using static RevoBIM.Tools.ModelCleanup.McuCore;

namespace RevoBIM.UI.ModelCleanup
{
    /// <summary>The 3D views of an export tab: a search, a tick per view and one primary. Controls are named prefix + AllButton and so on.</summary>
    internal sealed class McuExportViews
    {
        private readonly McuSettingsWindow owner;
        private readonly McuFinder find;
        private readonly string prefix;
        private readonly Func<List<string>, string, string, string> summary;
        private List<string> names = new List<string>();
        private List<string> views = new List<string>();
        private string primary = "";
        private bool onlySelected;
        private bool read;
        private Dictionary<string, (CheckBox Check, RadioButton Radio)> rows = new Dictionary<string, (CheckBox, RadioButton)>();
        private string stem = "Model";
        private readonly DispatcherTimer timer;

        /// <param name="summary">(ticked views, primary, model name) to the line under the list.</param>
        public McuExportViews(McuSettingsWindow owner, string prefix, Func<List<string>, string, string, string> summary)
        {
            this.owner = owner;
            this.prefix = prefix;
            this.summary = summary;
            find = owner.Find;
            Window window = owner.Window;
            find.Button(prefix + "AllButton").Click += McuUi.Safe(window, (s, a) =>
            {
                (views, primary) = McuNwc.Normalise(views.Concat(Shown()), primary);
                SyncRows();
            }, owner.Theme, prefix + " all");
            find.Button(prefix + "NoneButton").Click += McuUi.Safe(window, (s, a) =>
            {
                foreach (string name in Shown()) (views, primary) = McuNwc.Untick(views, primary, name);
                SyncRows();
            }, owner.Theme, prefix + " none");
            find.Button(prefix + "IsolateButton").Click += McuUi.Safe(window, (s, a) =>
            {
                onlySelected = !onlySelected;
                Button button = find.Button(prefix + "IsolateButton");
                button.Content = onlySelected ? "Show all" : "Ticked only";
                button.SetResourceReference(FrameworkElement.StyleProperty, onlySelected ? "OrangeButton" : "BaseButton");
                Render();
            }, owner.Theme, prefix + " ticked only");
            find.Box(prefix + "SearchBox").TextChanged += (s, a) => { timer.Stop(); timer.Start(); };
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            timer.Tick += McuUi.SafeTick(window, () => { timer.Stop(); Render(); }, owner.Theme, prefix + " search");
        }

        public string Views { get { return JoinRetain(views); } }
        public string Primary { get { return primary; } }

        public void Push((List<string> Views, string Primary) selection)
        {
            (views, primary) = selection;
            if (read) Render();
        }

        public void Load(Autodesk.Revit.DB.Document doc)
        {
            names = McuModel.ThreeDViews(doc).Keys.ToList();
            names.Sort(NaturalCompare);
            stem = ModelStem(McuModel.ModelTitle(doc));
            if (stem.Length == 0) stem = "Model";
            read = true;
            Render();
        }

        private List<string> Shown() { return McuNwc.Rows(names, find.Box(prefix + "SearchBox").Text, views, onlySelected); }

        private void Render()
        {
            ListBox listbox = find.Get<ListBox>(prefix + "ViewList");
            listbox.Items.Clear();
            rows = new Dictionary<string, (CheckBox, RadioButton)>();
            foreach (string name in Shown())
            {
                var item = new ListBoxItem();
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var check = new CheckBox { Content = name, IsChecked = views.Contains(name) };
                string captured = name;
                check.Click += McuUi.Safe(owner.Window, (s, a) =>
                {
                    if (((CheckBox)s).IsChecked == true) (views, primary) = McuNwc.Normalise(views.Concat(new[] { captured }), primary);
                    else (views, primary) = McuNwc.Untick(views, primary, captured);
                    SyncRows();
                }, owner.Theme, prefix + " tick");
                var radio = new RadioButton
                {
                    GroupName = prefix + "Primary", Content = "Primary", IsChecked = name == primary, Margin = new Thickness(12, 0, 4, 0),
                };
                radio.Checked += (s, a) =>
                {
                    try
                    {
                        if (captured == primary) return;
                        (views, primary) = McuNwc.Normalise(views, captured);
                        SyncRows();
                    }
                    catch (Exception error) { Log(prefix + " primary: " + FormatException(error)); }
                };
                Grid.SetColumn(radio, 1);
                grid.Children.Add(check);
                grid.Children.Add(radio);
                item.Content = grid;
                listbox.Items.Add(item);
                rows[name] = (check, radio);
            }
            UpdateSummary();
        }

        private void SyncRows()
        {
            foreach (var pair in rows)
            {
                pair.Value.Check.IsChecked = views.Contains(pair.Key);
                if (pair.Key == primary && pair.Value.Radio.IsChecked != true) pair.Value.Radio.IsChecked = true;
                else if (pair.Key != primary && pair.Value.Radio.IsChecked == true) pair.Value.Radio.IsChecked = false;
            }
            UpdateSummary();
        }

        public void UpdateSummary()
        {
            var missing = views.Where(v => read && !names.Contains(v)).ToList();
            string text = summary(views, primary, stem);
            if (missing.Count > 0) text += ". Not in this model: " + string.Join(", ", missing);
            find.Text(prefix + "SummaryText").Text = text;
        }
    }

    /// <summary>The NWC tab: export settings, and the 3D views with one primary.</summary>
    internal sealed class McuNwcPanel
    {
        private readonly McuFinder find;
        private readonly McuExportViews list;

        public McuNwcPanel(McuSettingsWindow owner)
        {
            find = owner.Find;
            foreach (var option in McuNwc.Coordinates) find.Combo("NwcCoordinatesCombo").Items.Add(option.Label);
            foreach (var option in McuNwc.Parameters) find.Combo("NwcParametersCombo").Items.Add(option.Label);
            foreach (string name in new[] { "ExportNwcCheck", "NwcDefaultsRadio", "NwcCustomRadio" })
                ((ToggleButton)find[name]).Click += McuUi.Safe(owner.Window, (s, a) => UpdateEnabled(), owner.Theme, "NWC enable");
            list = new McuExportViews(owner, "Nwc", (views, primary, stem) => McuNwc.Summary(views, primary, stem, "NWC", ".nwc"));
        }

        public void Push(Dictionary<string, string> values)
        {
            find.Check("ExportNwcCheck").IsChecked = AsBool(values.Get("export_nwc"));
            bool custom = values.Get("nwc_source") != McuNwc.SourceDefaults;
            Radio("NwcCustomRadio").IsChecked = custom;
            Radio("NwcDefaultsRadio").IsChecked = !custom;
            find.Combo("NwcCoordinatesCombo").SelectedIndex = McuNwc.Coordinates.FindIndex(
                o => o.Key == McuNwc.Choice(values.Get("nwc_coordinates"), McuNwc.Coordinates, "shared"));
            find.Combo("NwcParametersCombo").SelectedIndex = McuNwc.Parameters.FindIndex(
                o => o.Key == McuNwc.Choice(values.Get("nwc_parameters"), McuNwc.Parameters, "all"));
            foreach (var option in NwcBoolOptions)
                find.Check("NwcOpt_" + option.Key).IsChecked = AsBool(values.Get(option.Key, option.Default), option.Default == "1");
            find.Box("NwcFacetingBox").Text = values.Get("nwc_faceting");
            UpdateEnabled();
            list.Push(McuNwc.Selection(values));
        }

        private RadioButton Radio(string name) { return find.Get<RadioButton>(name); }

        public Dictionary<string, string> Pull(Dictionary<string, string> values)
        {
            values["export_nwc"] = BoolText(find.Check("ExportNwcCheck").IsChecked == true);
            values["nwc_source"] = Radio("NwcDefaultsRadio").IsChecked == true ? McuNwc.SourceDefaults : McuNwc.SourceCustom;
            int coords = find.Combo("NwcCoordinatesCombo").SelectedIndex;
            int parameters = find.Combo("NwcParametersCombo").SelectedIndex;
            values["nwc_coordinates"] = coords >= 0 ? McuNwc.Coordinates[coords].Key : "shared";
            values["nwc_parameters"] = parameters >= 0 ? McuNwc.Parameters[parameters].Key : "all";
            foreach (var option in NwcBoolOptions)
                values[option.Key] = BoolText(find.Check("NwcOpt_" + option.Key).IsChecked == true);
            values["nwc_faceting"] = McuNwc.Faceting(find.Box("NwcFacetingBox").Text).ToString("0.###", Inv);
            values["nwc_views"] = list.Views;
            values["nwc_primary"] = list.Primary;
            return values;
        }

        private void UpdateEnabled()
        {
            bool on = find.Check("ExportNwcCheck").IsChecked == true;
            find["NwcSettingsPanel"].IsEnabled = on;
            find["NwcCustomPanel"].IsEnabled = on && Radio("NwcCustomRadio").IsChecked == true;
            // the views stay pickable while export is off, so they can be set up first
            find["NwcViewList"].IsEnabled = true;
        }

        public void Load(Autodesk.Revit.DB.Document doc)
        {
            bool available = McuModel.NwcAvailable();
            TextBlock text = find.Text("NwcAvailableText");
            text.Text = available ? "Navisworks exporter found" : "Navisworks exporter not installed";
            text.SetResourceReference(TextBlock.ForegroundProperty, available ? "GreenBrush" : "RedBrush");
            list.Load(doc);
        }
    }

    /// <summary>
    /// The IFC tab: the setups Pro Sheets offers (recommended, stored in the project, saved on this computer), the settings most often
    /// changed, and the 3D views with one primary. What a setup holds beyond the controls here is kept and exported with.
    /// </summary>
    internal sealed class McuIfcPanel
    {
        private const string Edited = "These settings";

        private readonly McuSettingsWindow owner;
        private readonly McuFinder find;
        private readonly McuExportViews list;
        private readonly Dictionary<string, CheckBox> checks = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
        private Dictionary<string, string> settings = IfcSetups.Defaults();
        private Autodesk.Revit.DB.Document doc;
        private string setup = IfcSetups.Recommended;
        private bool filling;

        public McuIfcPanel(McuSettingsWindow owner)
        {
            this.owner = owner;
            find = owner.Find;
            Window window = owner.Window;
            foreach (var row in PsExport.IfcVersions) find.Combo("IfcVersionCombo").Items.Add(row.Label);
            foreach (var row in PsExport.IfcOrigins) find.Combo("IfcOriginCombo").Items.Add(row.Label);
            foreach (var row in PsExport.IfcDetailLevels) find.Combo("IfcDetailCombo").Items.Add(row.Label);
            foreach (var option in McuIfc.Options)
            {
                var check = new CheckBox { Content = option.Label };
                if (option.Tip.Length > 0) check.ToolTip = option.Tip;
                string key = option.Key;
                check.Click += McuUi.Safe(window, (s, a) => Edit(key, BoolText(((CheckBox)s).IsChecked == true)), owner.Theme, "IFC option");
                find.Get<StackPanel>("IfcOptionsPanel").Children.Add(check);
                checks[key] = check;
            }
            Picks("IfcVersionCombo", "ifc.version", PsExport.IfcVersions.Select(v => v.Key).ToList());
            Picks("IfcOriginCombo", "ifc.origin", PsExport.IfcOrigins.Select(v => v.Key).ToList());
            Picks("IfcDetailCombo", "ifc.detail", PsExport.IfcDetailLevels.Select(v => v.Key).ToList());
            find.Combo("IfcSetupCombo").SelectionChanged += McuUi.SafeSelection(window, (s, a) => OnSetup(), owner.Theme, "IFC setup");
            find.Button("IfcSaveProjectButton").Click += McuUi.Safe(window, (s, a) => OnSaveToProject(), owner.Theme, "IFC save to project");
            find.Button("IfcRulesButton").Click += McuUi.Safe(window, (s, a) => OnRules(), owner.Theme, "IFC family rules");
            find.Check("ExportIfcCheck").Click += McuUi.Safe(window, (s, a) => UpdateEnabled(), owner.Theme, "IFC enable");
            list = new McuExportViews(owner, "Ifc",
                (views, primary, stem) => McuNwc.Summary(views, primary, stem, "IFC", PsExport.IfcExtension(settings)));
        }

        private void Picks(string control, string key, List<string> keys)
        {
            ComboBox combo = find.Combo(control);
            combo.SelectionChanged += McuUi.SafeSelection(owner.Window, (s, a) =>
            {
                if (combo.SelectedIndex >= 0) Edit(key, keys[combo.SelectedIndex]);
            }, owner.Theme, control);
        }

        /// <summary>A value changed by hand: it is no longer the setup that was picked.</summary>
        private void Edit(string key, string value)
        {
            if (filling) return;
            settings[key] = value;
            setup = Edited;
            FillSetups();
        }

        public void Push(Dictionary<string, string> values)
        {
            find.Check("ExportIfcCheck").IsChecked = AsBool(values.Get(McuIfc.OnKey));
            settings = McuIfc.Settings(values);
            setup = values.Get(McuIfc.SetupKey);
            if (setup.Length == 0) setup = IfcSetups.Recommended;
            FillSetups();
            ShowSettings();
            UpdateEnabled();
            list.Push(McuIfc.Selection(values));
        }

        public Dictionary<string, string> Pull(Dictionary<string, string> values)
        {
            values[McuIfc.OnKey] = BoolText(find.Check("ExportIfcCheck").IsChecked == true);
            values[McuIfc.SetupKey] = setup;
            values[McuIfc.SettingsKey] = McuIfc.Store(settings);
            values[McuIfc.ViewsKey] = list.Views;
            values[McuIfc.PrimaryKey] = list.Primary;
            return values;
        }

        public void Load(Autodesk.Revit.DB.Document newDoc)
        {
            doc = newDoc;
            FillSetups();
            list.Load(doc);
        }

        private void UpdateEnabled() { find["IfcSettingsPanel"].IsEnabled = find.Check("ExportIfcCheck").IsChecked == true; }

        private void FillSetups()
        {
            filling = true;
            try
            {
                ComboBox combo = find.Combo("IfcSetupCombo");
                combo.Items.Clear();
                var labels = IfcSetups.Labels(doc);
                // A template can carry the settings of a setup this model does not have: they are still its settings.
                if (!labels.Contains(setup)) labels.Insert(0, Edited);
                foreach (string label in labels) combo.Items.Add(label);
                combo.SelectedItem = labels.Contains(setup) ? setup : Edited;
            }
            finally { filling = false; }
        }

        private void ShowSettings()
        {
            filling = true;
            try
            {
                find.Combo("IfcVersionCombo").SelectedIndex = PsExport.IfcVersions.FindIndex(v => v.Key == settings.Get("ifc.version"));
                find.Combo("IfcOriginCombo").SelectedIndex = PsExport.IfcOrigins.FindIndex(v => v.Key == settings.Get("ifc.origin"));
                find.Combo("IfcDetailCombo").SelectedIndex = PsExport.IfcDetailLevels.FindIndex(v => v.Key == settings.Get("ifc.detail"));
                foreach (var pair in checks) pair.Value.IsChecked = AsBool(settings.Get(pair.Key));
            }
            finally { filling = false; }
        }

        private void OnSetup()
        {
            if (filling) return;
            string label = find.Combo("IfcSetupCombo").SelectedItem as string;
            if (string.IsNullOrEmpty(label) || label == Edited) return;
            Dictionary<string, string> values = IfcSetups.Values(doc, label);
            if (values == null)
            {
                FillSetups();
                McuUi.Tell(owner.Window, "IFC setup", "\"" + label + "\" holds no IFC settings.", owner.Theme);
                return;
            }
            settings = values;
            setup = label;
            FillSetups();
            ShowSettings();
            list.UpdateSummary();
        }

        private void OnRules()
        {
            List<string> names = null;
            // The window is modal inside a job, so the model can be read here.
            try { names = IfcFamilyRules.NamesInUse(doc); }
            catch (Exception error) { Log("IFC family rules: the names could not be read - " + FormatException(error)); }
            string before = settings.Get(IfcFamilyRules.Key);
            string edited = IfcExport.IfcRulesWindow.Edit(owner.Window, before, names, owner.Theme.Resolved, "Model Cleanup",
                                                          "RevoBIM.Resources.ModelCleanup.icon.png", McuCore.Version, Log);
            if (edited == null || edited == before) return;
            Edit(IfcFamilyRules.Key, edited);
            Edit("ifc.mep_classes", "1");
            ShowSettings();
        }

        private void OnSaveToProject()
        {
            if (doc == null) return;
            var (answer, text) = McuUi.PromptInput(owner.Window, "Save IFC setup to the project",
                "Name the setup. It is stored in the live model, where Revit's own IFC export and Pro Sheets list it too. " +
                "A setup with the same name is replaced.",
                new List<McuButton> { new McuButton("Cancel", false, "BaseButton"), new McuButton("Save", true, "GreenButton") },
                owner.Theme, IfcSetups.IsProject(setup) ? IfcSetups.ProjectName(setup) : "RevoBIM MEP", "Setup name");
            if (answer as bool? != true) return;
            string name = IfcSetups.CleanName(text);
            // The window is modal inside a job, so this already runs where Revit allows a change to the model.
            var (ok, message) = IfcSetups.SaveToProject(doc, name, settings);
            Log("IFC setup to project: " + message);
            if (ok)
            {
                setup = IfcSetups.ProjectPrefix + name;
                FillSetups();
            }
            McuUi.Tell(owner.Window, "IFC setup", message + (ok && doc.IsWorkshared ? "\n\nSync with central to share it." : ""), owner.Theme);
        }
    }
}
