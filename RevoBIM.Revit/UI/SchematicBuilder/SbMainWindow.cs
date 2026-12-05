using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using RevoBIM.Helpers;
using RevoBIM.Tools.SchematicBuilder;

namespace RevoBIM.UI.SchematicBuilder
{
    /// <summary>One equipment row as the main window lists it (read only; edited in the Equipment window).</summary>
    public sealed class SbEquipRow
    {
        public string Name { get; set; }
        public string Families { get; set; }
        public string FamiliesTip { get; set; }
        public bool FamiliesMissing { get; set; }
        public string Detail { get; set; }
        public string DetailTip { get; set; }
        public bool DetailMissing { get; set; }
        public string Stretch { get; set; }
        public string Parameters { get; set; }
        public int Qty { get; set; }
    }

    /// <summary>One married detail item in the Married Element List.</summary>
    public sealed class SbMarriedVm : SbRowBase
    {
        internal SbMarriedRow Row;
        internal Action<SbMarriedVm, string> TemplateChosen;
        internal Action TickChanged;
        private bool ticked;
        private string template = SbUi.None;
        private List<string> choices = new List<string>();
        private bool templateMissing;

        public bool Ticked
        {
            get { return ticked; }
            set
            {
                if (ticked == value) return;
                ticked = value;
                Notify("Ticked");
                if (TickChanged != null) TickChanged();
            }
        }

        public string View { get { return Row.View; } }
        public string Detail { get { return Row.Detail; } }
        public string LinkText { get { return Row.LinkText; } }
        public string Model { get { return Row.Model; } }
        public string Status { get { return Row.Status; } }
        public bool Bad { get { return Row.Status != "ok"; } }
        public List<string> Choices { get { return choices; } }

        public string Template
        {
            get { return template; }
            set
            {
                if (value == null || value == template) return;      // WPF passes null while the list is swapped
                template = value;
                Notify("Template");
                if (TemplateChosen != null) TemplateChosen(this, value);
            }
        }

        public string TemplateTip
        {
            get { return templateMissing ? "This template no longer exists: choose another, or (none)." : "The template run on this detail item. Changing it on a selected row changes every selected row."; }
        }

        /// <summary>The assigned template's name, "" for none.</summary>
        internal string Assigned
        {
            get { return template == SbUi.None ? "" : template.EndsWith(SbEquipEdit.MissingMark, StringComparison.Ordinal) ? template.Substring(0, template.Length - SbEquipEdit.MissingMark.Length) : template; }
        }

        /// <summary>Shows a template without telling anyone (loading, or following the row the user changed).</summary>
        internal void Show(string name, List<string> templateNames)
        {
            var list = new List<string> { SbUi.None };
            list.AddRange(templateNames);
            string pick = SbUi.None;
            templateMissing = false;
            if (!string.IsNullOrEmpty(name))
            {
                if (templateNames.Contains(name)) pick = name;
                else
                {
                    pick = name + SbEquipEdit.MissingMark;
                    list.Add(pick);
                    templateMissing = true;
                }
            }
            choices = list;
            Notify("Choices");
            template = pick;
            Notify("Template", "TemplateTip");
        }

        internal string SearchText { get { return Row.View + " " + Row.Detail + " " + Row.LinkText + " " + Row.Model + " " + Row.Status + " " + template; } }
    }

    /// <summary>
    /// Schematic Builder's main window: a tab per schematic type (browser grouping, what the model's own connections
    /// add, the equipment paired for it) and the Married Element List. Modeless; every read of and write to the model
    /// goes through an ExternalEvent. The secondary windows work from the snapshot read at open and on Refresh.
    /// </summary>
    internal sealed class SbMainWindow : ThemedWindow
    {
        public static SbMainWindow Current;
        private const string Married = "married";

        private sealed class MarriedOut
        {
            public string Title = "";
            public List<SbMarriedRow> Rows = new List<SbMarriedRow>();
            public List<string> From = new List<string>(), To = new List<string>();
        }

        private readonly ApiRunner runner;
        private readonly Dictionary<string, RadioButton> tabButtons = new Dictionary<string, RadioButton>();
        private readonly FrameworkElement pageSchematic, pageMarried, lvPanel, netPanel;
        private readonly ComboBox[] browserParams, browserValues;
        private readonly ComboBox mainCb, activeCb;
        private readonly CheckBox panelsOnlyCb, downstreamCb, connectCb;
        private readonly TextBox systemsTb, searchTb;
        private readonly DataGrid equipGrid, marriedGrid;
        private readonly TextBlock equipInfo, nameInfo, levelsInfo, marriedInfo, statusTxt, createText, netTitle;
        private readonly Button createBtn, refreshBtn, settingsBtn, equipBtn, panelsBtn, readBtn, templatesBtn;
        private readonly ObservableCollection<SbMarriedVm> married = new ObservableCollection<SbMarriedVm>();
        private readonly ICollectionView marriedView;

        private SbSnapshot model;
        private string active = "";
        private bool loading, busy, marriedRead;
        private List<string> marriedFrom = new List<string>(), marriedTo = new List<string>();
        public bool Closed;

        private static SbSettings Settings { get { return SbUi.Settings; } }

        public static void Launch(Autodesk.Revit.UI.UIApplication uiapp)
        {
            Autodesk.Revit.DB.Document doc = uiapp.ActiveUIDocument.Document;
            if (Current != null && !Current.Closed)
            {
                Current.BringBack();
                if (!Current.busy) Current.Load(SbModel.ReadProject(doc), "Read '" + (doc.Title ?? "") + "' again.");
                return;
            }
            SbUi.Reload();
            SbSnapshot first = SbModel.ReadProject(doc);
            Current = new SbMainWindow(uiapp, first);
            Current.Win.Show();
        }

        private SbMainWindow(Autodesk.Revit.UI.UIApplication uiapp, SbSnapshot first)
            : base(SbUi.Config, "SchematicBuilder.xaml")
        {
            RevoChrome.OwnToRevit(Win, uiapp);

            pageSchematic = Find("page_schematic");
            pageMarried = Find("page_married");
            lvPanel = Find("lv_panel");
            netPanel = Find("net_panel");
            browserParams = new[] { Find<ComboBox>("bp1"), Find<ComboBox>("bp2"), Find<ComboBox>("bp3") };
            browserValues = new[] { Find<ComboBox>("bv1"), Find<ComboBox>("bv2"), Find<ComboBox>("bv3") };
            mainCb = Find<ComboBox>("main_cb");
            activeCb = Find<ComboBox>("active_cb");
            panelsOnlyCb = Find<CheckBox>("panels_only_cb");
            downstreamCb = Find<CheckBox>("downstream_cb");
            connectCb = Find<CheckBox>("connect_cb");
            systemsTb = Find<TextBox>("systems_tb");
            searchTb = Find<TextBox>("m_search");
            equipGrid = Find<DataGrid>("equip_grid");
            marriedGrid = Find<DataGrid>("married_grid");
            equipInfo = Find<TextBlock>("equip_info");
            nameInfo = Find<TextBlock>("name_info");
            levelsInfo = Find<TextBlock>("levels_info");
            marriedInfo = Find<TextBlock>("married_info");
            statusTxt = Find<TextBlock>("status_txt");
            createText = Find<TextBlock>("create_text");
            netTitle = Find<TextBlock>("net_title");
            createBtn = Find<Button>("create_btn");
            refreshBtn = Find<Button>("refresh_btn");
            settingsBtn = Find<Button>("settings_btn");
            equipBtn = Find<Button>("equip_btn");
            panelsBtn = Find<Button>("panels_btn");
            readBtn = Find<Button>("read_btn");
            templatesBtn = Find<Button>("templates_btn");

            runner = new ApiRunner("RevoBIM Schematic Builder") { Dispatcher = Win.Dispatcher, Log = SbLogic.Log, DropOnWatchdog = true };
            runner.CreateEvent();
            runner.OnWatchdog = dropped =>
            {
                SetBusy(false);
                Status("Revit did not start that: it is busy with a command or a dialog. Finish it and try again.", true);
            };

            // ---- tabs
            var tabs = Find<Panel>("tabs_panel");
            foreach (SbTab tab in SbLogic.Tabs) tabs.Children.Add(MakeTab(tab.Key, tab.Label, null));
            tabs.Children.Add(MakeTab(Married, "Married Element List", "Green"));

            // ---- married list
            marriedView = CollectionViewSource.GetDefaultView(married);
            marriedView.Filter = o =>
            {
                var row = o as SbMarriedVm;
                return row != null && SbLogic.KeywordMatch(row.SearchText, searchTb.Text);
            };
            marriedGrid.ItemsSource = marriedView;
            var later = new TypingDelay(() =>
            {
                marriedView.Refresh();
                ShowMarriedInfo();
            });
            searchTb.TextChanged += (s, a) => later.Poke();
            Find<Button>("tick_all_btn").Click += (s, a) => TickShown(true);
            Find<Button>("tick_none_btn").Click += (s, a) => TickShown(false);
            readBtn.Click += (s, a) => ReadMarried();
            templatesBtn.Click += (s, a) => EditTemplates();
            activeCb.SelectionChanged += (s, a) =>
            {
                if (loading) return;
                string pick = activeCb.SelectedItem as string;
                Settings.Set("active_template", pick == null || pick == SbUi.None ? "" : pick);
                SbUi.Save();
            };

            // ---- a schematic type's own controls
            for (int i = 0; i < browserParams.Length; i++)
            {
                int index = i;
                browserParams[i].SelectionChanged += (s, a) =>
                {
                    if (!loading) SeedBrowserValues(index, "");
                };
            }
            mainCb.SelectionChanged += (s, a) =>
            {
                if (loading) return;
                var info = mainCb.SelectedItem as PanelChoice;
                Settings.Set("lv_main_panel", info == null ? "" : info.Label);
            };
            panelsOnlyCb.Click += (s, a) =>
            {
                Settings.Set("lv_panels_only", panelsOnlyCb.IsChecked == true ? "1" : "0");
                FillPanels();
            };
            downstreamCb.Click += (s, a) => Settings.Set("lv_scope", downstreamCb.IsChecked == true ? "downstream" : "all");
            panelsBtn.Click += (s, a) => ReadPanels();
            equipBtn.Click += (s, a) => EditEquipment();
            equipGrid.MouseDoubleClick += (s, a) => EditEquipment();
            settingsBtn.Click += (s, a) => EditSettings();
            refreshBtn.Click += (s, a) => Refresh();
            createBtn.Click += (s, a) => CreatePressed();

            Win.Closed += (s, a) =>
            {
                Closed = true;
                runner.Alive = false;
                try
                {
                    SaveTab();
                    SbUi.Save();
                }
                catch (Exception err)
                {
                    SbLogic.Log("close: settings not saved: " + err.Message);
                }
                if (ReferenceEquals(Current, this)) Current = null;
                SbLogic.Log("close");
            };

            SbLogic.Log("open: v" + SbLogic.Version + ", '" + first.Title + "', " + first.Families.Count + " family rows, " + first.Details.Count +
                        " detail items, " + first.Levels.Count + " levels, theme " + Config.ThemeSetting() + " -> " + Resolved);
            model = first;
            string start = Settings.Get("active_tab");
            if (!tabButtons.ContainsKey(start)) start = SbLogic.Tabs[0].Key;
            tabButtons[start].IsChecked = true;        // shows the tab
            Status("Read '" + first.Title + "'.", false);
        }

        private RadioButton MakeTab(string key, string label, string brush)
        {
            var text = new TextBlock { Text = label };
            if (brush != null) text.SetResourceReference(TextBlock.ForegroundProperty, brush);
            var tab = new RadioButton { Content = text, GroupName = "sb_tabs", Tag = key };
            tab.SetResourceReference(FrameworkElement.StyleProperty, "TabBtn");
            tab.Checked += (s, a) => SwitchTab(key);
            tabButtons[key] = tab;
            return tab;
        }

        public void BringBack()
        {
            try
            {
                if (Drawer.Parked) Drawer.Expand();
                if (Win.WindowState == WindowState.Minimized) Win.WindowState = WindowState.Normal;
                Win.Activate();
            }
            catch (Exception)
            {
            }
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key != Key.F5) return;
            Refresh();
            args.Handled = true;
        }

        // ------------------------------------------------------------------ status and busy

        private void Status(string text, bool problem)
        {
            statusTxt.Text = text ?? "";
            statusTxt.SetResourceReference(TextBlock.ForegroundProperty, problem ? "Orange" : "Muted");
        }

        private void SetBusy(bool value)
        {
            busy = value;
            foreach (Button button in new[] { createBtn, refreshBtn, settingsBtn, equipBtn, panelsBtn, readBtn, templatesBtn }) button.IsEnabled = !value;
            foreach (RadioButton tab in tabButtons.Values) tab.IsEnabled = !value;
        }

        /// <summary>Runs work in Revit's API context; done gets its result on the window's thread.</summary>
        private void Send(string name, string working, Func<Autodesk.Revit.DB.Document, object> work, Action<object> done)
        {
            if (busy) return;
            SetBusy(true);
            Status(working, false);
            bool sent = runner.Submit(name, app =>
            {
                Autodesk.Revit.UI.UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null || uidoc.Document.IsFamilyDocument) return "Open a project first.";
                return work(uidoc.Document);
            }, (result, error) =>
            {
                SetBusy(false);
                if (error != null)
                {
                    string body = SbLogic.WriteError(name, error);
                    Status("That failed: " + error.Trim().Split('\n')[0].Trim(), true);
                    SbDialogs.Alert(this, "Stopped at: " + name, body, "Red");
                    return;
                }
                var refusal = result as string;
                if (refusal != null)
                {
                    Status(refusal, true);
                    return;
                }
                done(result);
            });
            if (!sent)
            {
                SetBusy(false);
                Status("Revit is busy: finish the command or dialog that is open, then try again.", true);
            }
        }

        // ------------------------------------------------------------------ the model snapshot

        private void Load(SbSnapshot snapshot, string note)
        {
            if (model != null && model.Title != snapshot.Title)
            {
                // another project: its married list is not this one's
                married.Clear();
                marriedRead = false;
            }
            SaveTab();
            model = snapshot;
            ShowTab();
            Status(note, false);
        }

        private void Refresh()
        {
            Send("refresh", "Reading the model...", doc => SbModel.ReadProject(doc), result =>
            {
                var snapshot = (SbSnapshot)result;
                Load(snapshot, "Read '" + snapshot.Title + "': " + snapshot.Families.Count(f => f.Type == "*") + " families placed, " +
                               snapshot.Details.Count + " detail item types, " + snapshot.Levels.Count + " levels, " + snapshot.Panels.Count + " panels.");
            });
        }

        private void ReadPanels()
        {
            Send("panels", "Reading the electrical equipment...", doc => SbModel.ReadPanels(doc), result =>
            {
                model.Panels = (List<SbPanelInfo>)result;
                FillPanels();
                Status(model.Panels.Count + " panel(s), " + model.Panels.Count(p => p.Scheduled) + " with a panel schedule.", false);
            });
        }

        // ------------------------------------------------------------------ tabs

        private void SwitchTab(string key)
        {
            if (key == active) return;
            SaveTab();
            active = key;
            Settings.Set("active_tab", key);
            SbUi.Save();
            ShowTab();
        }

        /// <summary>The leaving tab's controls into the settings (in memory; the file is written on tab change, Create and close).</summary>
        private void SaveTab()
        {
            SbTab tab = SbLogic.Tab(active);
            if (tab == null || loading) return;
            var rows = new List<string[]>();
            for (int i = 0; i < browserParams.Length; i++)
            {
                string param = browserParams[i].SelectedItem as string;
                if (param == null || param == SbUi.None) continue;
                rows.Add(new[] { param, (browserValues[i].Text ?? "").Trim() });
            }
            Settings.Set("browser_" + tab.Key, SbLogic.EncodeRows(rows));
            if (tab.Kind != "lv")
            {
                Settings.Set("connect_" + tab.Key, connectCb.IsChecked == true ? "1" : "0");
                Settings.Set("systems_" + tab.Key, (systemsTb.Text ?? "").Trim());
            }
        }

        private void ShowTab()
        {
            loading = true;
            try
            {
                bool marriedTab = active == Married;
                pageSchematic.Visibility = marriedTab ? Visibility.Collapsed : Visibility.Visible;
                pageMarried.Visibility = marriedTab ? Visibility.Visible : Visibility.Collapsed;
                createText.Text = marriedTab ? "Run template on ticked" : "Create";
                createBtn.ToolTip = marriedTab
                    ? "Write each ticked detail item's parameters from the model element it is married to, through its template"
                    : "Build the schematic in a new drafting view";
                if (marriedTab)
                {
                    FillActiveTemplate();
                    ShowTemplatesOnRows();
                    ShowMarriedInfo();
                    return;
                }
                SbTab tab = SbLogic.Tab(active);
                if (tab == null) return;

                // ---- browser grouping
                List<string[]> saved = SbLogic.DecodeRows(Settings.Get("browser_" + tab.Key), 2);
                for (int i = 0; i < browserParams.Length; i++)
                {
                    string param = i < saved.Count ? saved[i][0] : "", value = i < saved.Count ? saved[i][1] : "";
                    var names = new List<string> { SbUi.None };
                    names.AddRange(model.ViewParams);
                    if (param.Length > 0 && !names.Contains(param)) names.Add(param);
                    browserParams[i].ItemsSource = names;
                    browserParams[i].SelectedItem = param.Length > 0 ? param : SbUi.None;
                    SeedBrowserValues(i, value);
                }

                // ---- what the model's connections add
                bool lv = tab.Kind == "lv";
                lvPanel.Visibility = lv ? Visibility.Visible : Visibility.Collapsed;
                netPanel.Visibility = lv ? Visibility.Collapsed : Visibility.Visible;
                if (lv)
                {
                    panelsOnlyCb.IsChecked = Settings.On("lv_panels_only");
                    downstreamCb.IsChecked = Settings.Get("lv_scope") == "downstream";
                    FillPanels();
                }
                else
                {
                    netTitle.Text = tab.Kind == "duct" ? "Duct connections" : "Pipe connections";
                    connectCb.IsChecked = Settings.On("connect_" + tab.Key);
                    systemsTb.Text = Settings.Get("systems_" + tab.Key);
                }
                equipGrid.Columns[3].Visibility = lv ? Visibility.Visible : Visibility.Collapsed;
                ShowEquipment(tab);
                ShowInfo(tab);
            }
            finally
            {
                loading = false;
            }
        }

        private void SeedBrowserValues(int index, string value)
        {
            string param = browserParams[index].SelectedItem as string;
            List<string> values;
            bool none = param == null || param == SbUi.None;
            browserValues[index].ItemsSource = !none && model.ViewValues.TryGetValue(param, out values) ? values : new List<string>();
            browserValues[index].Text = none ? "" : value;
            browserValues[index].IsEnabled = !none;
        }

        // ------------------------------------------------------------------ LV panels

        private sealed class PanelChoice
        {
            public string Label = "", Shown = "";
            public override string ToString() { return Shown; }
        }

        private void FillPanels()
        {
            bool was = loading;
            loading = true;
            try
            {
                bool only = Settings.On("lv_panels_only");
                string wanted = Settings.Get("lv_main_panel").Trim();
                var choices = new List<PanelChoice> { new PanelChoice { Label = "", Shown = SbUi.None + "  -  found from the circuits" } };
                foreach (SbPanelInfo panel in model.Panels)
                {
                    if (only && !panel.Scheduled && panel.Label != wanted) continue;
                    choices.Add(new PanelChoice { Label = panel.Label, Shown = panel.Label + (panel.Scheduled ? "" : "  (no panel schedule)") });
                }
                PanelChoice pick = choices.FirstOrDefault(c => c.Label == wanted);
                if (pick == null)
                {
                    pick = new PanelChoice { Label = wanted, Shown = wanted + "  (not in this model)" };
                    choices.Add(pick);
                }
                mainCb.ItemsSource = choices;
                mainCb.SelectedItem = pick;
            }
            finally
            {
                loading = was;
            }
        }

        // ------------------------------------------------------------------ the equipment list and the info lines

        private List<SbLogic.Template> Templates()
        {
            return SbLogic.DecodeTemplates(Settings.Get("templates"));
        }

        private List<string[]> EquipmentRows(SbTab tab)
        {
            return SbLogic.DecodeRows(Settings.Get("equipment_" + tab.Key), SbLogic.RowWidth);
        }

        private void ShowEquipment(SbTab tab)
        {
            List<SbLogic.Template> templates = Templates();
            int shared = SbLogic.ParseTransfer(Settings.Get("transfer")).Count;
            var list = new List<SbEquipRow>();
            int selections = 0, total = 0;
            foreach (string[] row in EquipmentRows(tab))
            {
                List<KeyValuePair<string, string>> pairs = SbLogic.RowFamilies(row);
                int qty = SbEquip.Placed(model, pairs);
                bool noDetail = row[3].Length == 0, notLoaded = !noDetail && !SbEquip.DetailLoaded(model, row[3], row[4]);
                selections += pairs.Count;
                total += qty;
                list.Add(new SbEquipRow
                {
                    Name = row[0],
                    Families = pairs.Count == 0 ? "(no families picked)" : SbLogic.PairsText(pairs),
                    FamiliesTip = pairs.Count == 0 ? "Press Equipment... to pick the model families"
                        : string.Join("\n", pairs.Select(p => SbLogic.PairText(p.Key, p.Value))) + (qty == 0 ? "\n\nNone of these is placed in the model." : ""),
                    FamiliesMissing = pairs.Count == 0 || qty == 0,
                    Detail = noDetail ? "(no detail item picked)" : SbLogic.PairText(row[3], row[4]),
                    DetailTip = noDetail ? "Press Equipment... to pick the detail item" : notLoaded ? "This detail item is not loaded in the model." : SbLogic.PairText(row[3], row[4]),
                    DetailMissing = noDetail || notLoaded,
                    Stretch = SbLogic.RowStretchParam(row),
                    Parameters = SbLogic.TransferSummary(row, shared, templates),
                    Qty = qty,
                });
            }
            equipGrid.ItemsSource = list;
            equipInfo.Text = list.Count == 0
                ? "No equipment paired yet - press Equipment... to pair families with detail items."
                : list.Count + " equipment type(s), " + selections + " family selection(s)   |   " + total + " model element(s) will be drawn" +
                  (tab.Kind == "lv" && Settings.On("lv_panels_only") ? " (fewer if some have no panel schedule)" : "");
        }

        private void ShowInfo(SbTab tab)
        {
            nameInfo.Text = SbLogic.NextViewName(Settings.Get("name_" + tab.Key), model.ViewNames);
            List<SbLogic.LevelRow> rows = SbLogic.LevelRows(Settings, model.Levels.Select(l => l.Name));
            List<string> shown = rows.Where(r => r.Include).Select(r => r.Name + " (" + r.Abbr + ")").ToList();
            int off = rows.Count(r => !r.Include);
            string rooms = Settings.Get("room_source") == "element"
                ? "the element parameter '" + Settings.Get("room_element_param") + "'"
                : "the room each element is in ('" + Settings.Get("room_name_param") + "')";
            levelsInfo.Text = "Level lines: " + (shown.Count == 0 ? "none" : string.Join(", ", shown)) + (off > 0 ? "   (" + off + " unticked)" : "") +
                              "   |   sheet " + Settings.Get("sheet_size") + ", scale 1:" + Settings.Get("scale") + "   |   rooms from " + rooms;
            levelsInfo.ToolTip = levelsInfo.Text;
        }

        private void EditEquipment()
        {
            SbTab tab = SbLogic.Tab(active);
            if (tab == null || busy) return;
            SaveTab();
            var window = new SbEquipmentWindow(this, tab, model, EquipmentRows(tab), Templates());
            bool ok = window.ShowModal();
            // templates edited from inside the table are kept even when the table itself is cancelled
            Settings.Set("templates", SbLogic.EncodeTemplates(window.Templates));
            if (ok) Settings.Set("equipment_" + tab.Key, SbLogic.EncodeRows(window.Rows));
            SbUi.Save();
            ShowTab();
            if (ok) Status(window.Rows.Count + " equipment type(s) saved for " + tab.Label + ".", false);
        }

        private void EditSettings()
        {
            if (busy) return;
            SaveTab();
            var window = new SbSettingsWindow(this, Settings, model);
            if (!window.ShowModal()) return;
            foreach (KeyValuePair<string, string> pair in window.Edited.Data) Settings.Set(pair.Key, pair.Value);
            SbUi.Save();
            ShowTab();
            Status("Settings saved.", false);
        }

        // ------------------------------------------------------------------ the married element list

        private Dictionary<long, string> Assignments()
        {
            return SbLogic.DecodeAssignments(Settings.Get("assignments"), model.Title);
        }

        private void FillActiveTemplate()
        {
            var names = new List<string> { SbUi.None };
            names.AddRange(Templates().Select(t => t.Name));
            string wanted = Settings.Get("active_template");
            activeCb.ItemsSource = names;
            activeCb.SelectedItem = names.Contains(wanted) ? wanted : SbUi.None;
        }

        private void ShowTemplatesOnRows()
        {
            List<string> names = Templates().Select(t => t.Name).ToList();
            Dictionary<long, string> assigned = Assignments();
            foreach (SbMarriedVm row in married)
            {
                string name;
                assigned.TryGetValue(row.Row.DetailId, out name);
                row.Show(name ?? "", names);
            }
        }

        private void ReadMarried()
        {
            string linkParam = Settings.Get("link_param").Trim();
            if (linkParam.Length == 0)
            {
                Status("No link parameter is set: Settings, Parameters page.", true);
                return;
            }
            Send("married", "Reading the married detail items...", doc =>
            {
                var read = new MarriedOut { Title = doc.Title ?? "", Rows = SbModel.ReadMarried(doc, linkParam) };
                SbModel.MarriedParamNames(doc, read.Rows, out read.From, out read.To);
                return read;
            }, result =>
            {
                var read = (MarriedOut)result;
                if (read.Title != model.Title)
                {
                    Status("The active model is '" + read.Title + "', not '" + model.Title + "': press Refresh first.", true);
                    return;
                }
                var ticked = new HashSet<long>(married.Where(r => r.Ticked).Select(r => r.Row.DetailId));
                married.Clear();
                foreach (SbMarriedRow row in read.Rows)
                {
                    var vm = new SbMarriedVm { Row = row, Ticked = ticked.Contains(row.DetailId) };
                    vm.TemplateChosen = OnTemplateChosen;
                    vm.TickChanged = ShowMarriedInfo;
                    married.Add(vm);
                }
                marriedFrom = read.From;
                marriedTo = read.To;
                marriedRead = true;
                ShowTemplatesOnRows();
                ShowMarriedInfo();
                Status(read.Rows.Count + " married detail item(s) read through '" + linkParam + "'.", false);
            });
        }

        /// <summary>A row's template was changed: every selected row follows when the row is one of them; the choice is saved for this project.</summary>
        private void OnTemplateChosen(SbMarriedVm changed, string choice)
        {
            List<string> names = Templates().Select(t => t.Name).ToList();
            string name = changed.Assigned;
            var targets = new List<SbMarriedVm> { changed };
            if (marriedGrid.SelectedItems.Contains(changed))
                foreach (object o in marriedGrid.SelectedItems)
                {
                    var row = o as SbMarriedVm;
                    if (row != null && !ReferenceEquals(row, changed)) targets.Add(row);
                }
            Dictionary<long, string> assigned = Assignments();
            foreach (SbMarriedVm row in targets)
            {
                if (!ReferenceEquals(row, changed)) row.Show(name, names);
                if (name.Length > 0) assigned[row.Row.DetailId] = name;
                else assigned.Remove(row.Row.DetailId);
            }
            Settings.Set("assignments", SbLogic.EncodeAssignments(Settings.Get("assignments"), model.Title, assigned));
            SbUi.Save();
            Status((name.Length > 0 ? "'" + name + "' set on " : "Template cleared on ") + targets.Count + " row(s).", false);
        }

        private void TickShown(bool value)
        {
            foreach (object o in marriedView)
            {
                var row = o as SbMarriedVm;
                if (row != null) row.Ticked = value;
            }
            ShowMarriedInfo();
        }

        private void ShowMarriedInfo()
        {
            if (!marriedRead)
            {
                marriedInfo.Text = "Press Read the model to list the detail items married to model elements through '" + Settings.Get("link_param") + "'.";
                return;
            }
            int shown = marriedView.Cast<object>().Count(), bad = married.Count(r => r.Bad);
            marriedInfo.Text = married.Count + " married detail item(s), " + shown + " shown, " + married.Count(r => r.Ticked) + " ticked" +
                               (bad > 0 ? "   |   " + bad + " whose model element cannot be found" : "") +
                               "   |   select rows and set TEMPLATE on one of them to set it on all";
        }

        private void EditTemplates()
        {
            if (busy) return;
            var window = new SbTemplatesWindow(this, Templates(), model.CategoryParams, marriedFrom, marriedTo.Concat(model.DetailParams));
            window.ShowModal();
            Settings.Set("templates", SbLogic.EncodeTemplates(window.Templates));
            SbUi.Save();
            loading = true;
            try
            {
                FillActiveTemplate();
                ShowTemplatesOnRows();
            }
            finally
            {
                loading = false;
            }
        }

        // ------------------------------------------------------------------ Create

        private void CreatePressed()
        {
            if (busy) return;
            SaveTab();
            SbUi.Save();
            var job = new SbJob { Tab = active, DocTitle = model.Title, Settings = Settings.Clone(), Model = model };
            string working;
            if (active == Married)
            {
                List<long> ids = married.Where(r => r.Ticked && !r.Bad).Select(r => r.Row.DetailId).ToList();
                if (ids.Count == 0)
                {
                    Status(marriedRead ? "Tick the rows to run a template on." : "Press Read the model first, then tick the rows to run a template on.", true);
                    return;
                }
                List<long> orphans;
                job.Batches = SbLogic.BatchByTemplate(ids, Assignments(), Templates(), Settings.Get("active_template"), out orphans);
                job.Orphans = orphans;
                if (job.Batches.Count == 0)
                {
                    Status("None of the ticked rows has a template: set TEMPLATE on them, or choose the template for rows with none.", true);
                    return;
                }
                working = "Writing parameters onto " + (ids.Count - orphans.Count) + " detail item(s)...";
            }
            else
            {
                SbTab tab = SbLogic.Tab(active);
                if (tab == null) return;
                bool paired = EquipmentRows(tab).Any(r => SbLogic.RowFamilies(r).Count > 0 && r[3].Length > 0);
                if (!paired && !SbDialogs.Confirm(this, "No equipment paired",
                        "No equipment type on the " + tab.Label + " tab has both model families and a detail item, so the view would hold " +
                        "the level lines only.\n\nCreate it anyway?", "Create", "Cancel"))
                    return;
                working = "Building the " + tab.Label + " schematic...";
            }

            SetBusy(true);
            Status(working, false);
            bool sent = runner.Submit("create " + active, app => SbBuild.RunJob(app, job), (result, error) =>
            {
                SetBusy(false);
                if (error != null)
                {
                    string body = SbLogic.WriteError("create " + job.Tab, error);
                    Status("The build failed - nothing was changed.", true);
                    SbDialogs.Result(this, "The build failed", body, "Red");
                    return;
                }
                OnBuilt(job, (SbResult)result);
            });
            if (!sent)
            {
                SetBusy(false);
                Status("Revit is busy: finish the command or dialog that is open, then press Create again.", true);
            }
        }

        private void OnBuilt(SbJob job, SbResult result)
        {
            Status(result.Summary, !result.Ok || result.Issues > 0);
            SbLogic.Log("create " + job.Tab + ": ok=" + result.Ok + ", issues=" + result.Issues + ", " + result.Summary);
            string show = Settings.Get("show_results");
            bool wanted = !result.Ok || show == "always" || (show != "never" && result.Issues > 0);
            if (wanted)
            {
                string body = string.Join("\n", result.Lines);
                if (result.Detail.Length > 0) body += (body.Length > 0 ? "\n\n" : "") + result.Detail;
                SbDialogs.Result(this, result.Summary, body, !result.Ok ? "Red" : result.Issues > 0 ? "Orange" : "Green");
            }
            if (!result.Ok || job.Tab == Married) return;
            // the new view's name is taken: read the names again so the next one shows
            Send("view names", result.Summary, doc => SbModel.ReadViewNames(doc), names =>
            {
                model.ViewNames = (List<string>)names;
                SbTab tab = SbLogic.Tab(active);
                if (tab != null) ShowInfo(tab);
                Status(result.Summary, result.Issues > 0);
            });
        }
    }
}
