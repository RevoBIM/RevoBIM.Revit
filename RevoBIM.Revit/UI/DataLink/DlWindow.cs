using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.DataLink;
using RevoBIM.Tools.ExcelForRevit;
using RevoBIM.UI.ExcelForRevit;

using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using WBinding = System.Windows.Data.Binding;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.DataLink
{
    /// <summary>The tool's chrome configuration and palettes (Circuit Manager's house palettes).</summary>
    internal static class DlUi
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "TitleBg", "#222933" }, { "BodyBg", "#3C4454" }, { "FieldBg", "#2D3441" },
            { "ToolbarBg", "#1B1F24" }, { "HeadingBg", "#323C48" }, { "CardBg", "#343C4A" },
            { "HoverBg", "#444E5E" }, { "PressBg", "#323C48" }, { "SelBg", "#3A7392" },
            { "RowHlBg", "#36485A" }, { "Edge", "#515C6B" }, { "FrameEdge", "#5A6372" },
            { "Text", "#EEF0F4" }, { "Muted", "#A4AAB1" }, { "Hint", "#7B8290" },
            { "Blue", "#5AAEEB" }, { "Orange", "#E8912D" }, { "Green", "#3FA75A" },
            { "GreenHover", "#4EC06D" }, { "Red", "#D9534F" }, { "OnAccent", "#FFFFFF" },
            { "ButtonBg", "#46505F" }, { "ButtonHover", "#55606F" },
            { "StagedBg", "#2F5E3B" }, { "StagedText", "#D8F5DF" },
            { "BadBg", "#8E2A27" }, { "BadText", "#FFE3E1" },
            { "CopyBg", "#6B5420" }, { "ReadOnlyBg", "#4A3E45" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "TitleBg", "#E4E7EB" }, { "BodyBg", "#F3F4F6" }, { "FieldBg", "#FFFFFF" },
            { "ToolbarBg", "#EAECEF" }, { "HeadingBg", "#E1E5EA" }, { "CardBg", "#FFFFFF" },
            { "HoverBg", "#E3E8EE" }, { "PressBg", "#D2D9E1" }, { "SelBg", "#BFDCF4" },
            { "RowHlBg", "#E3EFFA" }, { "Edge", "#C5CAD1" }, { "FrameEdge", "#AEB4BC" },
            { "Text", "#1E2329" }, { "Muted", "#5F6670" }, { "Hint", "#8A9099" },
            { "Blue", "#1B72BE" }, { "Orange", "#B96A12" }, { "Green", "#2E8546" },
            { "GreenHover", "#379A52" }, { "Red", "#C0392B" }, { "OnAccent", "#FFFFFF" },
            { "ButtonBg", "#E1E5EA" }, { "ButtonHover", "#D2D9E1" },
            { "StagedBg", "#CDEFD6" }, { "StagedText", "#14401F" },
            { "BadBg", "#F5B7B1" }, { "BadText", "#5C0F09" },
            { "CopyBg", "#FBE3A6" }, { "ReadOnlyBg", "#F6E1E1" },
        };

        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.DataLink.Layouts.",
            IconResource = "RevoBIM.Resources.DataLink.icon.png",
            Version = DlCore.Version,
            ThemeSetting = () => DlCore.Get("theme"),
            SetThemeSetting = s => DlCore.Set("theme", s),
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = DlCore.Log,
        };

        public static string Ask(ThemedWindow owner, string title, string body, params string[][] buttons)
        {
            var list = buttons.Select(b => new KeyValuePair<string, string>(b[0], b.Length > 1 ? b[1] : null)).ToList();
            return new DlMessageWindow(owner, title, body, list).ShowChoice();
        }

        public static void Tell(ThemedWindow owner, string title, string body)
        {
            Ask(owner, title, body, new[] { "OK", "GreenBtn" });
        }
    }

    /// <summary>A message or choice box in the house chrome.</summary>
    internal sealed class DlMessageWindow : ThemedWindow
    {
        private string choice;

        public DlMessageWindow(ThemedWindow owner, string title, string body, List<KeyValuePair<string, string>> buttons)
            : base(DlUi.Config, "Message.xaml", owner)
        {
            SetText("title_text", title);
            var bodyBox = Find<TextBox>("body_text");
            if (bodyBox != null) bodyBox.Text = body;
            var panel = Find<Panel>("buttons_panel");
            for (int i = 0; i < buttons.Count; i++)
            {
                string label = buttons[i].Key;
                var btn = new Button { Content = new TextBlock { Text = label }, Margin = new Thickness(8, 0, 0, 0) };
                if (!string.IsNullOrEmpty(buttons[i].Value)) btn.SetResourceReference(FrameworkElement.StyleProperty, buttons[i].Value);
                btn.Click += (s, a) =>
                {
                    choice = label;
                    Win.Close();
                };
                panel.Children.Add(btn);
                if (i == buttons.Count - 1) btn.IsDefault = true;
            }
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key == Key.Escape)
            {
                choice = null;
                Win.Close();
                args.Handled = true;
            }
        }

        public string ShowChoice()
        {
            Win.ShowDialog();
            return choice;
        }
    }

    /// <summary>A row of the Schedules or Categories list, or a parameter.</summary>
    public sealed class DlItem : INotifyPropertyChanged
    {
        private bool isChecked;
        public string Name { get; set; }
        public string Sub { get; set; }
        public string Side { get; set; }
        public Brush Swatch { get; set; }
        public object Tag;
        public Visibility SubVisibility { get { return string.IsNullOrEmpty(Sub) ? Visibility.Collapsed : Visibility.Visible; } }

        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked == value) return;
                isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Checked"));
                Changed?.Invoke();
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public Action Changed;
    }

    /// <summary>One cell of the preview grid, in the colours the Excel cell will have.</summary>
    public sealed class DlPreviewCell
    {
        public string Text { get; set; }
        public Brush Bg { get; set; }
        public Brush Fg { get; set; }
    }

    /// <summary>One row of the preview grid: the key cell, then one cell per column.</summary>
    public sealed class DlPreviewRow
    {
        public DlPreviewCell[] Cells { get; set; }
    }

    /// <summary>
    /// Data Link's window (modal, so Revit is read and written directly in the command's context). Three sources, after
    /// Ideate BIMLink and DiRoots SheetLink: Schedules (tick any number; each is read by Excel for Revit's schedule reader,
    /// calculated columns with their values), Categories (tick categories, pick parameters from Available into Exported
    /// columns, scope whole model / active view / selection) and Project data (project information, sheets, views, levels,
    /// materials, revisions, MEP systems...: every editable parameter of each). Schedules and categories export as an
    /// instance sheet (one row per element, type parameters kept and marked), a type sheet (one row per type, type
    /// parameters only) or both. Clicking a schedule or a project data row previews its table on the right, coloured as
    /// the workbook will be. Export writes one workbook; Import reads it back, previews every change and writes them in
    /// one transaction.
    /// </summary>
    internal sealed class DlWindow : ThemedWindow
    {
        private const int MaxPreview = 300;

        private readonly UIDocument uidoc;
        private readonly Document doc;
        private readonly View activeView;
        private readonly ICollection<ElementId> selection;
        private readonly List<DlItem> schItems = new List<DlItem>();
        private readonly List<DlItem> catItems = new List<DlItem>();
        private readonly List<DlItem> kindItems = new List<DlItem>();
        private readonly List<DlItem> availItems = new List<DlItem>();
        private readonly List<DlItem> pickedItems = new List<DlItem>();
        private readonly Dictionary<string, DlParamInfo> paramsByKey = new Dictionary<string, DlParamInfo>();
        // read once per window: a schedule's two tables (or why it could not be read), a project data preview
        private readonly Dictionary<long, DlSchedulePair> pairCache = new Dictionary<long, DlSchedulePair>();
        private readonly Dictionary<long, string> pairErrors = new Dictionary<long, string>();
        private readonly Dictionary<string, DlTable> kindCache = new Dictionary<string, DlTable>();
        // staged schedule edits (fields, filters, sorting), by schedule id: nothing of them is in Revit until applied
        private readonly Dictionary<long, DlScheduleEdit> edits = new Dictionary<long, DlScheduleEdit>();
        private readonly Dictionary<DataGridColumn, PvCol> pvCols = new Dictionary<DataGridColumn, PvCol>();
        private DlScheduleInfo curInfo;
        private DlSchedulePair curPair;
        private List<Element> scopeElements = new List<Element>();

        /// <summary>What a preview column shows: a column of the table (TableCol), and for a schedule the staged column it
        /// stands for (Edit; a parameter to add has no table column yet).</summary>
        private sealed class PvCol
        {
            public int TableCol = -1;
            public DlEditCol Edit;
        }
        private string tab;
        private string scope;
        private string previewMode;
        private bool loading;

        private readonly ListBox schList, catList, kindList, availList, pickedList;
        private readonly TextBox schSearch, catSearch, kindSearch, availSearch;
        private readonly CheckBox schTicked, catTicked, outInst, outType, roCols;
        private readonly DataGrid previewGrid;

        public DlWindow(UIDocument uidoc) : base(DlUi.Config, "DataLink.xaml")
        {
            this.uidoc = uidoc;
            doc = uidoc.Document;
            activeView = uidoc.ActiveView;
            selection = uidoc.Selection.GetElementIds();

            schList = Find<ListBox>("sch_list");
            catList = Find<ListBox>("cat_list");
            kindList = Find<ListBox>("kind_list");
            availList = Find<ListBox>("avail_list");
            pickedList = Find<ListBox>("picked_list");
            schSearch = Find<TextBox>("sch_search");
            catSearch = Find<TextBox>("cat_search");
            kindSearch = Find<TextBox>("kind_search");
            availSearch = Find<TextBox>("avail_search");
            schTicked = Find<CheckBox>("sch_ticked_chk");
            catTicked = Find<CheckBox>("cat_ticked_chk");
            outInst = Find<CheckBox>("out_instance_chk");
            outType = Find<CheckBox>("out_type_chk");
            roCols = Find<CheckBox>("ro_cols_chk");
            previewGrid = Find<DataGrid>("preview_grid");

            Find<Button>("tab_schedules").Click += (s, a) => ShowTab("schedules");
            Find<Button>("tab_categories").Click += (s, a) => ShowTab("categories");
            Find<Button>("tab_project").Click += (s, a) => ShowTab("project");
            Find<Button>("sch_all_btn").Click += (s, a) => TickAll(schList, schItems, true);
            Find<Button>("sch_none_btn").Click += (s, a) => TickAll(schList, schItems, false);
            Find<Button>("kind_all_btn").Click += (s, a) => TickAll(kindList, kindItems, true);
            Find<Button>("kind_none_btn").Click += (s, a) => TickAll(kindList, kindItems, false);
            Find<Button>("add_btn").Click += (s, a) => AddPicked();
            Find<Button>("remove_btn").Click += (s, a) => RemovePicked();
            Find<Button>("up_btn").Click += (s, a) => MovePicked(-1);
            Find<Button>("down_btn").Click += (s, a) => MovePicked(1);
            Find<Button>("clear_cols_btn").Click += (s, a) => { pickedItems.Clear(); RefreshPicked(); RefreshAvail(); };
            Find<Button>("export_btn").Click += (s, a) => Guard("exporting", Export);
            Find<Button>("import_btn").Click += (s, a) => Guard("importing", Import);
            Find<Button>("pv_inst_btn").Click += (s, a) => SetPreviewMode("instance");
            Find<Button>("pv_type_btn").Click += (s, a) => SetPreviewMode("type");
            Find<Button>("fs_btn").Click += (s, a) => Guard("reading the filters and sorting", OpenFilterSort);
            Find<Button>("apply_edit_btn").Click += (s, a) => Guard("updating the schedule", ApplyEdit);
            Find<Button>("discard_btn").Click += (s, a) => DiscardEdit();
            previewGrid.PreviewMouseRightButtonUp += HeaderMenu;
            // a heading dragged to another place: staged like the rest (the grid is rebuilt once the drag has ended)
            previewGrid.ColumnReordered += (s, a) => Win.Dispatcher.BeginInvoke(new Action(() => Guard("reordering the columns", ColumnsDragged)));
            availList.MouseDoubleClick += (s, a) => AddPicked();
            pickedList.MouseDoubleClick += (s, a) => RemovePicked();
            foreach (TextBox box in new[] { schSearch, catSearch, kindSearch, availSearch }) box.TextChanged += (s, a) => Refilter();
            schTicked.Checked += (s, a) => Refilter();
            schTicked.Unchecked += (s, a) => Refilter();
            catTicked.Checked += (s, a) => Refilter();
            catTicked.Unchecked += (s, a) => Refilter();
            schList.SelectionChanged += (s, a) => UpdatePreview();
            kindList.SelectionChanged += (s, a) => UpdatePreview();

            Tick(outInst, "out_instance", () => { RefreshAvail(); Counts(); });
            Tick(outType, "out_type", () => { RefreshAvail(); Counts(); });
            Tick(roCols, "ro_cols", UpdatePreview);
            Tick(Find<CheckBox>("open_chk"), "open_after", null);
            Tick(Find<CheckBox>("debug_chk"), "debug", null);
            previewMode = DlCore.Get("preview") == "type" ? "type" : "instance";

            scope = DlCore.Get("scope");
            if (scope == "selection" && selection.Count == 0) scope = "model";
            // schedules picked in the Project Browser (or placed on a sheet), else the schedule that is the active view
            List<long> wanted = SelectedSchedules();
            // as SheetLink: a selection when the tool opens is what is meant (schedules picked are for the Schedules tab)
            if (selection.Count > 0 && wanted.Count == 0) scope = "selection";
            var radios = new Dictionary<string, RadioButton>
            {
                { "model", Find<RadioButton>("scope_model") }, { "view", Find<RadioButton>("scope_view") }, { "selection", Find<RadioButton>("scope_sel") },
            };
            radios["selection"].IsEnabled = selection.Count > 0;
            radios["selection"].Content = "Current selection (" + selection.Count + ")";
            radios["view"].Content = "Active view" + (activeView != null ? " (" + activeView.Name + ")" : "");
            if (!radios.ContainsKey(scope)) scope = "model";
            radios[scope].IsChecked = true;
            foreach (var pair in radios)
            {
                string key = pair.Key;
                pair.Value.Checked += (s, a) =>
                {
                    if (loading) return;
                    scope = key;
                    DlCore.Set("scope", key);
                    Guard("reading the elements", LoadCategories);
                };
            }

            loading = true;
            LoadSchedules();
            LoadCategories();
            LoadKinds();
            loading = false;
            string last = DlCore.Get("tab");
            DlItem first = wanted.Count > 0 ? TickWanted(wanted) : null;
            ShowTab(first != null ? "schedules" : last == "categories" || last == "project" ? last : "schedules");
            if (first != null)
            {
                schList.SelectedItem = first;
                Win.Loaded += (s, a) => schList.ScrollIntoView(first);
            }
            Win.Closing += (s, a) =>
            {
                int staged = edits.Values.Count(e => e.Dirty);
                if (staged > 0 && DlUi.Ask(this, DlCore.ToolName, staged + " schedule" + (staged == 1 ? " has" : "s have") +
                        " staged changes (parameters, filters or sorting) that were not applied.\n\nClose and lose them?",
                        new[] { "Keep editing", null }, new[] { "Close", "OrangeBtn" }) != "Close")
                {
                    a.Cancel = true;
                    return;
                }
                Remember();
            };
        }

        /// <summary>The schedules Revit had selected when the tool was started: picked in the Project Browser, or their
        /// instances picked on a sheet. With none, the active view when it is a schedule.</summary>
        private List<long> SelectedSchedules()
        {
            var ids = new List<long>();
            foreach (ElementId id in selection)
            {
                try
                {
                    Element e = doc.GetElement(id);
                    var placed = e as ScheduleSheetInstance;
                    long found = e is ViewSchedule ? Efr.EidValue(e.Id) : placed != null ? Efr.EidValue(placed.ScheduleId) : -1;
                    if (found >= 0 && !ids.Contains(found)) ids.Add(found);
                }
                catch (Exception)
                {
                }
            }
            if (ids.Count == 0 && activeView is ViewSchedule) ids.Add(Efr.EidValue(activeView.Id));
            return ids;
        }

        /// <summary>Ticks those schedules and no others, and returns the first of them in the list (null when none can be
        /// exported): the one whose preview the window opens on.</summary>
        private DlItem TickWanted(List<long> wanted)
        {
            List<DlItem> found = schItems.Where(i => ((DlScheduleInfo)i.Tag).Supported && wanted.Contains(((DlScheduleInfo)i.Tag).Id)).ToList();
            DlCore.Log("selected in Revit: " + wanted.Count + " schedule" + (wanted.Count == 1 ? "" : "s") + ", " + found.Count + " in the list: " + string.Join(", ", found.Select(i => i.Name)));
            if (found.Count == 0) return null;
            bool was = loading;
            loading = true;
            try
            {
                foreach (DlItem item in schItems) item.Checked = found.Contains(item);
            }
            finally
            {
                loading = was;
            }
            Counts();
            return found[0];
        }

        /// <summary>A tick box kept in a setting ("1" / "0").</summary>
        private void Tick(CheckBox box, string setting, Action changed)
        {
            box.IsChecked = DlCore.Get(setting) == "1";
            RoutedEventHandler handler = (s, a) =>
            {
                DlCore.Set(setting, box.IsChecked == true ? "1" : "0");
                if (!loading && changed != null) changed();
            };
            box.Checked += handler;
            box.Unchecked += handler;
        }

        // ================================================================== lists

        private void LoadSchedules()
        {
            HashSet<string> ticked = new HashSet<string>(DlCore.GetList("schedules"), StringComparer.Ordinal);
            schItems.Clear();
            foreach (DlScheduleInfo s in DlRevit.Schedules(doc))
            {
                var item = new DlItem
                {
                    Name = s.Name,
                    Sub = s.Category + "  ·  " + s.Kind + (s.Supported ? "" : " (not supported)"),
                    Side = s.Fields + " field" + (s.Fields == 1 ? "" : "s"),
                    Tag = s,
                    Checked = s.Supported && ticked.Contains(s.Name),
                };
                // ticking a schedule also shows it, as clicking its row does
                item.Changed = () => { Counts(); if (!loading) schList.SelectedItem = item; };
                schItems.Add(item);
            }
            schList.ItemsSource = schItems;
            Refilter();
            DlCore.Log("schedules: " + schItems.Count + ", ticked from last time " + schItems.Count(i => i.Checked));
        }

        private void LoadKinds()
        {
            HashSet<string> ticked = new HashSet<string>(DlCore.GetList("kinds"), StringComparer.Ordinal);
            kindItems.Clear();
            foreach (DlKindInfo k in DlRevit.Kinds(doc))
            {
                var item = new DlItem { Name = k.Name, Sub = k.Group, Side = k.Elements.Count.ToString(CultureInfo.InvariantCulture), Tag = k, Checked = ticked.Contains(k.Key) };
                item.Changed = () => { Counts(); if (!loading) kindList.SelectedItem = item; };
                kindItems.Add(item);
            }
            kindList.ItemsSource = kindItems;
            DlCore.Log("project data: " + string.Join(", ", kindItems.Select(i => ((DlKindInfo)i.Tag).Key + " " + i.Side)));
        }

        private void LoadCategories()
        {
            var before = new HashSet<string>(catItems.Count > 0 ? catItems.Where(i => i.Checked).Select(i => i.Name) : DlCore.GetList("categories"),
                                             StringComparer.Ordinal);
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                scopeElements = DlRevit.ElementsInScope(doc, activeView, selection, scope);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            catItems.Clear();
            foreach (DlCategoryInfo c in DlRevit.Categories(scopeElements))
            {
                var item = new DlItem { Name = c.Name, Side = c.Count.ToString(CultureInfo.InvariantCulture), Sub = c.Group == "Annotation" ? "Annotation" : null, Tag = c, Checked = before.Contains(c.Name) };
                item.Changed = () => { if (!loading) Guard("reading the parameters", LoadParameters); };
                catItems.Add(item);
            }
            catList.ItemsSource = null;
            catList.ItemsSource = catItems;
            DlCore.Log("scope " + scope + ": " + scopeElements.Count + " elements in " + catItems.Count + " categories");
            bool was = loading;
            loading = true;
            LoadParameters();
            loading = was;
            Refilter();
        }

        private void LoadParameters()
        {
            var cats = new HashSet<long>(catItems.Where(i => i.Checked).Select(i => ((DlCategoryInfo)i.Tag).Id));
            List<string> keep = pickedItems.Count > 0 ? pickedItems.Select(i => ((DlParamInfo)i.Tag).Key).ToList() : DlCore.GetList("params");
            paramsByKey.Clear();
            if (cats.Count > 0)
            {
                Mouse.OverrideCursor = Cursors.Wait;
                try
                {
                    foreach (DlParamInfo p in DlRevit.Parameters(doc, scopeElements, cats)) paramsByKey[p.Key] = p;
                }
                finally
                {
                    Mouse.OverrideCursor = null;
                }
            }
            pickedItems.Clear();
            foreach (string key in keep)
            {
                DlParamInfo p;
                if (paramsByKey.TryGetValue(key, out p)) pickedItems.Add(ParamItem(p));
            }
            RefreshAvail();
            RefreshPicked();
            Counts();
        }

        private DlItem ParamItem(DlParamInfo p)
        {
            string brush = !p.Writable ? "Red" : p.IsType ? "Orange" : "Blue";
            return new DlItem
            {
                Name = p.Name,
                Side = (p.IsType ? "type" : "instance") + (p.Writable ? "" : ", read only"),
                Swatch = Win.TryFindResource(brush) as Brush ?? Brushes.Gray,
                Tag = p,
            };
        }

        /// <summary>True when only a type sheet is asked for: instance parameters would go nowhere.</summary>
        private bool TypesOnly { get { return outType.IsChecked == true && outInst.IsChecked != true; } }

        private void RefreshAvail()
        {
            var taken = new HashSet<string>(pickedItems.Select(i => ((DlParamInfo)i.Tag).Key));
            bool types = TypesOnly;
            availItems.Clear();
            foreach (DlParamInfo p in paramsByKey.Values)
                if (!taken.Contains(p.Key) && (!types || p.IsType)) availItems.Add(ParamItem(p));
            availList.ItemsSource = null;
            availList.ItemsSource = availItems;
            Refilter();
        }

        private void RefreshPicked()
        {
            pickedList.ItemsSource = null;
            pickedList.ItemsSource = pickedItems;
            Counts();
        }

        private void AddPicked()
        {
            List<DlItem> chosen = availList.SelectedItems.Cast<DlItem>().ToList();
            if (chosen.Count == 0) return;
            pickedItems.AddRange(chosen.Select(i => ParamItem((DlParamInfo)i.Tag)));
            RefreshPicked();
            RefreshAvail();
        }

        private void RemovePicked()
        {
            List<DlItem> chosen = pickedList.SelectedItems.Cast<DlItem>().ToList();
            if (chosen.Count == 0) return;
            foreach (DlItem i in chosen) pickedItems.Remove(i);
            RefreshPicked();
            RefreshAvail();
        }

        private void MovePicked(int step)
        {
            List<DlItem> chosen = pickedList.SelectedItems.Cast<DlItem>().ToList();
            if (chosen.Count == 0) return;
            List<int> order = chosen.Select(i => pickedItems.IndexOf(i)).OrderBy(i => i).ToList();
            if (step > 0) order.Reverse();
            foreach (int at in order)
            {
                int to = at + step;
                if (to < 0 || to >= pickedItems.Count || chosen.Contains(pickedItems[to])) continue;
                DlItem item = pickedItems[at];
                pickedItems.RemoveAt(at);
                pickedItems.Insert(to, item);
            }
            RefreshPicked();
            foreach (DlItem i in chosen) pickedList.SelectedItems.Add(i);
        }

        /// <summary>Ticks every row shown, or unticks every row; nothing is previewed on the way.</summary>
        private void TickAll(ListBox list, List<DlItem> items, bool value)
        {
            bool was = loading;
            loading = true;
            try
            {
                IEnumerable<DlItem> rows = value ? CollectionViewSource.GetDefaultView(list.ItemsSource).Cast<DlItem>().ToList() : items;
                foreach (DlItem i in rows)
                {
                    DlScheduleInfo s = i.Tag as DlScheduleInfo;
                    if (!value || s == null || s.Supported) i.Checked = value;
                }
            }
            finally
            {
                loading = was;
            }
            Refilter();
        }

        private static bool Matches(string text, string term)
        {
            return RevoChrome.MatchesText(text ?? "", term ?? "");
        }

        private void Refilter()
        {
            SetFilter(schList, i => Matches(i.Name + " " + i.Sub, schSearch.Text) && (schTicked.IsChecked != true || i.Checked));
            SetFilter(catList, i => Matches(i.Name, catSearch.Text) && (catTicked.IsChecked != true || i.Checked));
            SetFilter(kindList, i => Matches(i.Name + " " + i.Sub, kindSearch.Text));
            SetFilter(availList, i => Matches(i.Name, availSearch.Text));
            Counts();
        }

        private static void SetFilter(ListBox list, Func<DlItem, bool> keep)
        {
            if (list.ItemsSource == null) return;
            ICollectionView v = CollectionViewSource.GetDefaultView(list.ItemsSource);
            v.Filter = o => keep((DlItem)o);
            v.Refresh();
        }

        private void Counts()
        {
            int sch = schItems.Count(i => i.Checked), cat = catItems.Count(i => i.Checked), kinds = kindItems.Count(i => i.Checked);
            SetText("sch_count", sch + " of " + schItems.Count + " schedules ticked");
            SetText("cat_count", cat + " of " + catItems.Count + " categories ticked");
            SetText("kind_count", kinds + " of " + kindItems.Count + " ticked");
            SetText("picked_count", pickedItems.Count + " column" + (pickedItems.Count == 1 ? "" : "s"));
            bool both = outInst.IsChecked == true && outType.IsChecked == true;
            string how = tab == "project" ? "" : both ? ", instance and type" : TypesOnly ? ", by type" : "";
            SetText("export_text", tab == "categories"
                ? "Export " + cat + " categor" + (cat == 1 ? "y" : "ies") + how + " to Excel..."
                : tab == "project"
                    ? "Export " + kinds + " data set" + (kinds == 1 ? "" : "s") + " to Excel..."
                    : "Export " + sch + " schedule" + (sch == 1 ? "" : "s") + how + " to Excel...");
        }

        private void ShowTab(string which)
        {
            tab = which;
            DlCore.Set("tab", which);
            bool cats = which == "categories", project = which == "project";
            Show("list_panel", !cats);
            Show("schedules_panel", !cats && !project);
            Show("project_panel", project);
            Show("categories_panel", cats);
            Show("scope_panel", cats);
            Show("rows_panel", !project);
            Show("ro_cols_chk", project);
            Show("pv_mode_panel", !cats && !project);
            foreach (string name in new[] { "schedules", "categories", "project" })
                Find<Button>("tab_" + name).SetResourceReference(FrameworkElement.StyleProperty, name == which ? "OrangeBtn" : "Btn");
            SetText("hint_text", cats
                ? "Tick categories, then add parameters to Exported columns. One sheet per category."
                : project
                    ? "Tick the data to export; click a row to preview it. In Excel, a row with NEW as its Revit ID creates a sheet, room or space."
                    : "Tick schedules to export; click one to preview it. Calculated fields carry their values.");
            Counts();
            UpdatePreview();
        }

        private void Show(string name, bool visible)
        {
            FrameworkElement e = Find(name);
            if (e != null) e.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Remember()
        {
            DlCore.SetList("schedules", schItems.Where(i => i.Checked).Select(i => i.Name));
            DlCore.SetList("kinds", kindItems.Where(i => i.Checked).Select(i => ((DlKindInfo)i.Tag).Key));
            if (catItems.Count > 0) DlCore.SetList("categories", catItems.Where(i => i.Checked).Select(i => i.Name));
            if (pickedItems.Count > 0 || paramsByKey.Count > 0) DlCore.SetList("params", pickedItems.Select(i => ((DlParamInfo)i.Tag).Key));
        }

        private void SetStatus(string text)
        {
            SetText("status_text", text);
            DlCore.Log("status: " + text);
        }

        private void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                DlCore.Log("FAILED while " + what + ": " + ex);
                DlUi.Tell(this, DlCore.ToolName, "Something went wrong while " + what + ":\n\n" + ex.Message + "\n\nDetails: " + DlCore.LogPath());
            }
        }

        // ================================================================== preview

        // the workbook's own colours (Excel for Revit's palette), so the preview looks as the sheet will
        private static readonly Brush InstBg = Hex("inst_bg"), InstFg = Hex("inst_fg"), TypeBg = Hex("type_bg"), TypeFg = Hex("type_fg"),
                                      RoBg = Hex("ro_bg"), RoFg = Hex("ro_fg"), KeyBg = Hex("key_bg"), KeyFg = Hex("key_fg"),
                                      NaBg = Hex("#E4E4E7"), NaFg = Hex("#8A8A92"),
                                      CellEdge = Hex("edge"), InstHead = Hex("inst_head"), TypeHead = Hex("type_head"), RoHead = Hex("ro_head"), KeyHead = Hex("head_bg");

        private static Brush Hex(string nameOrHex)
        {
            string hex = nameOrHex.StartsWith("#", StringComparison.Ordinal) ? nameOrHex : "#" + ExcelBridge.XL[nameOrHex];
            var brush = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        private void SetPreviewMode(string mode)
        {
            previewMode = mode;
            DlCore.Set("preview", mode);
            UpdatePreview();
        }

        /// <summary>A schedule's two tables, read once; null with the reason when it cannot be read.</summary>
        private DlSchedulePair Pair(DlScheduleInfo info, out string error)
        {
            DlSchedulePair pair;
            if (pairCache.TryGetValue(info.Id, out pair))
            {
                error = null;
                return pair;
            }
            if (pairErrors.TryGetValue(info.Id, out error)) return null;
            var vs = doc.GetElement(RevitCompat.Id(info.Id)) as ViewSchedule;
            if (vs == null)
            {
                error = "The schedule is no longer in the model.";
                return null;
            }
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                pair = DlRevit.SchedulePair(doc, vs, out error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            if (pair == null)
            {
                pairErrors[info.Id] = error ?? "The schedule could not be read.";
                DlCore.Log("schedule " + info.Name + " could not be read: " + error);
                return null;
            }
            pairCache[info.Id] = pair;
            DlCore.Log("schedule " + info.Name + ": " + pair.Instance.Rows.Count + " rows, " + pair.Instance.Columns.Count + " columns (" +
                       pair.TypeFields + " type, " + pair.Instance.Columns.Count(c => c.Calculated) + " calculated), " + pair.Type.Rows.Count +
                       " types | " + pair.Instance.Note);
            return pair;
        }

        /// <summary>Shows the clicked schedule (instance or type sheet) or project data row as the workbook will hold it.</summary>
        private void UpdatePreview()
        {
            if (loading || tab == null || tab == "categories") return;
            curInfo = null;
            curPair = null;
            Guard("building the preview", ShowPreview);
            UpdateEditBar();
        }

        private void ShowPreview()
        {
            {
                foreach (string mode in new[] { "inst", "type" })
                    Find<Button>("pv_" + mode + "_btn").SetResourceReference(FrameworkElement.StyleProperty,
                        (mode == "type") == (previewMode == "type") ? "OrangeBtn" : "Btn");
                if (tab == "project")
                {
                    var row = kindList.SelectedItem as DlItem;
                    if (row == null)
                    {
                        NoPreview("Preview", "Click a row on the left to preview its columns and data.");
                        return;
                    }
                    var kind = (DlKindInfo)row.Tag;
                    bool ro = roCols.IsChecked == true;
                    string cacheKey = kind.Key + (ro ? "|ro" : "");
                    DlTable table;
                    if (!kindCache.TryGetValue(cacheKey, out table))
                    {
                        Mouse.OverrideCursor = Cursors.Wait;
                        try
                        {
                            table = DlRevit.KindTable(doc, kind, ro, MaxPreview);
                        }
                        finally
                        {
                            Mouse.OverrideCursor = null;
                        }
                        kindCache[cacheKey] = table;
                    }
                    FillPreview(kind.Name, table);
                    return;
                }
                var item = schList.SelectedItem as DlItem;
                if (item == null)
                {
                    NoPreview("Preview", "Click a schedule to preview its columns and data.");
                    return;
                }
                var info = (DlScheduleInfo)item.Tag;
                if (!info.Supported)
                {
                    NoPreview(info.Name, "Material takeoffs cannot be exported: their rows are materials within elements, not elements.");
                    return;
                }
                string error;
                DlSchedulePair pair = Pair(info, out error);
                if (pair == null)
                {
                    NoPreview(info.Name, (error ?? "").Split('\n')[0]);
                    return;
                }
                curInfo = info;
                curPair = pair;
                bool type = previewMode == "type";
                if (type && pair.TypeFields == 0)
                {
                    NoPreview(info.Name + "  -  type sheet", "This schedule has no type parameters, so it has no type sheet. Its instance sheet is exported as usual.");
                    return;
                }
                FillPreview(info.Name + (type ? "  -  type sheet (one row per type)" : "  -  instance sheet (one row per element)"),
                            type ? pair.Type : pair.Instance, EditFor(info, pair));
            }
        }

        private void NoPreview(string title, string message)
        {
            previewGrid.ItemsSource = null;
            previewGrid.Columns.Clear();
            pvCols.Clear();
            SetText("pv_title", title);
            SetText("pv_info", "");
            SetText("pv_empty", message);
            Show("pv_empty", true);
        }

        private static readonly Brush NewHead = Hex("#2E8546"), NewBg = Hex("#DDF3E1"), GoneHead = Hex("#6B6B73");

        /// <summary>
        /// Fills the preview from a table. For a schedule, edit holds what is staged: a column to be removed is greyed and
        /// struck through, a parameter to be added stands where it will go, green and empty (its values come with Apply).
        /// </summary>
        private void FillPreview(string title, DlTable table, DlScheduleEdit edit = null)
        {
            previewGrid.ItemsSource = null;
            previewGrid.Columns.Clear();
            pvCols.Clear();
            var shown = new List<PvCol>();
            if (edit == null)
            {
                for (int i = 0; i < table.Columns.Count; i++) shown.Add(new PvCol { TableCol = i });
            }
            else
            {
                // the information columns (Family, Type, Count of a type sheet), then the fields in their staged order
                for (int i = 0; i < table.Columns.Count; i++)
                    if (table.Columns[i].Field < 0) shown.Add(new PvCol { TableCol = i });
                foreach (DlEditCol e in edit.Cols)
                {
                    if (e.New != null)
                    {
                        shown.Add(new PvCol { Edit = e });
                        continue;
                    }
                    int at = table.Columns.FindIndex(c => c.Field == e.Field);
                    if (at >= 0) shown.Add(new PvCol { TableCol = at, Edit = e });
                }
            }

            DataGridColumn keyCol = PreviewColumn(DlCore.KeyHeader, table.ByType ? "Type ID" : "Element ID", KeyHead, 0, false);
            previewGrid.Columns.Add(keyCol);
            pvCols[keyCol] = new PvCol();
            for (int s = 0; s < shown.Count; s++)
            {
                PvCol pc = shown[s];
                DataGridColumn col;
                if (pc.TableCol < 0)
                    col = PreviewColumn(pc.Edit.Name, "New  Â·  " + pc.Edit.Kind, NewHead, s + 1, false);
                else
                {
                    DlColumn c = table.Columns[pc.TableCol];
                    bool gone = pc.Edit != null && pc.Edit.Removed;
                    col = PreviewColumn(c.Heading, gone ? "To be removed" : c.Tag, gone ? GoneHead : !c.Editable ? RoHead : c.IsType ? TypeHead : InstHead, s + 1, gone);
                }
                previewGrid.Columns.Add(col);
                pvCols[col] = pc;
            }

            var rows = new List<DlPreviewRow>();
            foreach (DlRow r in table.Rows.Take(MaxPreview))
            {
                var cells = new DlPreviewCell[shown.Count + 1];
                cells[0] = new DlPreviewCell { Text = r.Id.ToString(CultureInfo.InvariantCulture), Bg = KeyBg, Fg = KeyFg };
                for (int s = 0; s < shown.Count; s++)
                {
                    PvCol pc = shown[s];
                    if (pc.TableCol < 0)
                    {
                        cells[s + 1] = new DlPreviewCell { Text = "", Bg = NewBg, Fg = NewHead };
                        continue;
                    }
                    int i = pc.TableCol;
                    bool gone = pc.Edit != null && pc.Edit.Removed;
                    bool present = i >= r.Present.Count || r.Present[i];
                    bool editable = i < r.Editable.Count && r.Editable[i];
                    bool type = r.CellOnType(i, table.Columns[i].IsType);
                    cells[s + 1] = new DlPreviewCell
                    {
                        Text = i < r.Values.Count ? r.Values[i] : "",
                        Bg = gone || !present ? NaBg : !editable ? RoBg : type ? TypeBg : InstBg,
                        Fg = gone || !present ? NaFg : !editable ? RoFg : type ? TypeFg : InstFg,
                    };
                }
                rows.Add(new DlPreviewRow { Cells = cells });
            }
            previewGrid.ItemsSource = rows;
            Show("pv_empty", false);

            int total = table.TotalRows > 0 ? table.TotalRows : table.Rows.Count;
            int inst = table.Columns.Count(c => !c.Info && !c.Calculated && !c.IsType);
            int both = table.Columns.Count(c => !c.Info && !c.Calculated && c.Mixed);
            int types = table.Columns.Count(c => !c.Info && !c.Calculated && c.IsType);
            int ro = table.Columns.Count(c => !c.Editable && !c.Info);
            SetText("pv_title", title);
            SetText("pv_info", total + " row" + (total == 1 ? "" : "s") + ", " + table.Columns.Count + " column" + (table.Columns.Count == 1 ? "" : "s") +
                               (table.Source == "project" ? "" : ":  " + inst + " instance, " + types + " type" + (both > 0 ? " (" + both + " of them instance in some families)" : "")) +
                               (ro > 0 ? ",  " + ro + " read only" : "") +
                               (total > rows.Count ? "   Â·   the first " + rows.Count + " rows are shown; all " + total + " are exported" : ""));
        }

        // ================================================================== schedule editing (staged, then applied)

        /// <summary>What is staged for a schedule (made on first use, with its columns as they are); null when its fields
        /// cannot be edited here.</summary>
        private DlScheduleEdit EditFor(DlScheduleInfo info, DlSchedulePair pair)
        {
            if (pair.FieldIds == null) return null;
            DlScheduleEdit edit;
            if (!edits.TryGetValue(info.Id, out edit))
            {
                edit = new DlScheduleEdit();
                for (int i = 0; i < pair.Instance.Columns.Count; i++)
                    edit.Cols.Add(new DlEditCol { Field = i, Name = pair.Instance.Columns[i].Heading });
                edits[info.Id] = edit;
            }
            return edit;
        }

        private ViewSchedule CurrentSchedule()
        {
            return curInfo == null ? null : doc.GetElement(RevitCompat.Id(curInfo.Id)) as ViewSchedule;
        }

        /// <summary>A menu item's text: an underscore in a parameter's name is not an access key.</summary>
        private static string MenuText(string text)
        {
            return (text ?? "").Replace("_", "__");
        }

        /// <summary>Right click on a preview heading: the menu to add parameters after it, or to remove (or restore) it.
        /// The menu is put on the heading here and WPF opens it.</summary>
        private void HeaderMenu(object sender, MouseButtonEventArgs e)
        {
            DependencyObject d = e.OriginalSource as DependencyObject;
            while (d != null && !(d is System.Windows.Controls.Primitives.DataGridColumnHeader))
                d = d is System.Windows.Media.Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            var header = d as System.Windows.Controls.Primitives.DataGridColumnHeader;
            PvCol col;
            if (header == null || header.Column == null || !pvCols.TryGetValue(header.Column, out col)) return;
            header.ContextMenu = null;
            if (tab != "schedules" || curInfo == null || curPair == null) return;

            var menu = new ContextMenu();
            DlScheduleEdit edit = EditFor(curInfo, curPair);
            if (edit == null)
            {
                menu.Items.Add(new MenuItem { Header = "This schedule's fields cannot be changed here", IsEnabled = false });
            }
            else
            {
                DlEditCol at = col.Edit;
                var add = new MenuItem { Header = MenuText(at != null ? "Add parameter after \"" + at.Name + "\"..." : "Add parameter at the start...") };
                add.Click += (s, a) => Guard("reading the available parameters", () => AddFields(edit, at));
                menu.Items.Add(add);
                if (at != null)
                {
                    var remove = new MenuItem { Header = MenuText(at.New != null ? "Remove \"" + at.Name + "\" (not added yet)" : at.Removed ? "Restore \"" + at.Name + "\"" : "Remove \"" + at.Name + "\"") };
                    remove.Click += (s, a) =>
                    {
                        if (at.New != null) edit.Cols.Remove(at);
                        else at.Removed = !at.Removed;
                        UpdatePreview();
                    };
                    menu.Items.Add(remove);
                }
            }
            header.ContextMenu = menu;
        }

        /// <summary>
        /// Takes the order the preview's columns were dragged into as the schedule's staged order. The columns shown may
        /// be only some of the schedule's (the type sheet shows its type fields): those keep the places they held between
        /// them, in their new order, and the rest stay where they were.
        /// </summary>
        private void ColumnsDragged()
        {
            DlScheduleEdit edit = null;
            if (tab == "schedules" && curInfo != null && curPair != null) edit = EditFor(curInfo, curPair);
            if (edit != null)
            {
                List<DlEditCol> shown = previewGrid.Columns.OrderBy(c => c.DisplayIndex)
                    .Select(c => { PvCol pc; return pvCols.TryGetValue(c, out pc) ? pc.Edit : null; })
                    .Where(e => e != null).ToList();
                List<int> places = shown.Select(e => edit.Cols.IndexOf(e)).Where(i => i >= 0).OrderBy(i => i).ToList();
                if (places.Count == shown.Count)
                {
                    bool moved = false;
                    for (int i = 0; i < shown.Count; i++)
                    {
                        if (!ReferenceEquals(edit.Cols[places[i]], shown[i])) moved = true;
                    }
                    if (moved)
                    {
                        DlEditCol[] was = edit.Cols.ToArray();
                        for (int i = 0; i < shown.Count; i++) edit.Cols[places[i]] = shown[i];
                        DlCore.Log("staged for " + curInfo.Name + ": order " + string.Join(", ", edit.Cols.Select(c => c.Name.Replace("\n", " "))));
                    }
                }
            }
            // rebuilt either way: the Revit ID and information columns go back to the front
            UpdatePreview();
        }

        /// <summary>Asks which parameters to add and stages them, in the order ticked in the list, after the column given
        /// (at the start when none).</summary>
        private void AddFields(DlScheduleEdit edit, DlEditCol after)
        {
            ViewSchedule vs = CurrentSchedule();
            if (vs == null) return;
            var staged = new HashSet<string>(edit.Cols.Where(c => c.New != null).Select(c => c.Name + "|" + c.Kind));
            List<DlFieldChoice> choices = DlSchedule.Choices(doc, vs).Where(c => !staged.Contains(c.Name + "|" + c.Kind)).ToList();
            if (choices.Count == 0)
            {
                DlUi.Tell(this, "Add parameters", "This schedule already has every parameter Revit offers for it.");
                return;
            }
            var window = new DlAddFieldsWindow(this, curInfo.Name, after != null ? "added after \"" + after.Name + "\"" : "added at the start", choices);
            window.Win.ShowDialog();
            if (window.Picked == null) return;
            int at = after != null ? edit.Cols.IndexOf(after) + 1 : 0;
            foreach (DlFieldChoice c in window.Picked)
                edit.Cols.Insert(at++, new DlEditCol { New = c.Field, Name = c.Name, Kind = c.Kind });
            DlCore.Log("staged for " + curInfo.Name + ": add " + string.Join(", ", window.Picked.Select(c => c.Name + " (" + c.Kind + ")")));
            UpdatePreview();
        }

        /// <summary>Shows the schedule's filters and sorting (the staged ones, when there are any) and stages what OK keeps.</summary>
        private void OpenFilterSort()
        {
            ViewSchedule vs = CurrentSchedule();
            if (vs == null || curPair == null) return;
            DlScheduleEdit edit = EditFor(curInfo, curPair);
            if (edit == null) return;
            DlFilterSort inRevit = DlSchedule.ReadFilterSort(doc, vs);
            var window = new DlFilterSortWindow(this, curInfo.Name, DlSchedule.AllFields(vs), edit.FilterSort ?? inRevit);
            window.Win.ShowDialog();
            if (window.Result == null) return;
            // set back to what Revit has: nothing to stage
            edit.FilterSort = DlSchedule.Signature(window.Result) == DlSchedule.Signature(inRevit) ? null : window.Result;
            UpdateEditBar();
        }

        private void DiscardEdit()
        {
            if (curInfo == null) return;
            edits.Remove(curInfo.Id);
            UpdatePreview();
        }

        /// <summary>Writes what is staged for the schedule shown to Revit, then reads the schedule again.</summary>
        private void ApplyEdit()
        {
            ViewSchedule vs = CurrentSchedule();
            DlScheduleEdit edit;
            if (vs == null || curPair == null || !edits.TryGetValue(curInfo.Id, out edit) || !edit.Dirty) return;
            string error;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                error = DlSchedule.Apply(doc, vs, curPair.FieldIds, edit);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            if (error != null)
            {
                DlUi.Tell(this, "Apply to schedule", "The schedule was not changed.\n\n" + error + "\n\nWhat you staged is still here.");
                return;
            }
            DlScheduleInfo info = curInfo;
            DlCore.Log("schedule " + info.Name + " updated: " + edit.Added + " added, " + edit.Removed + " removed" + (edit.Reordered ? ", reordered" : "") + (edit.FilterSort != null ? ", filters and sorting set" : ""));
            edits.Remove(info.Id);
            pairCache.Remove(info.Id);
            pairErrors.Remove(info.Id);
            // the list row's field count
            var item = schList.SelectedItem as DlItem;
            try
            {
                info.Fields = DlSchedule.VisibleFieldIds(vs).Count;
                if (item != null)
                {
                    item.Side = info.Fields + " field" + (info.Fields == 1 ? "" : "s");
                    bool was = loading;
                    loading = true;
                    try { CollectionViewSource.GetDefaultView(schList.ItemsSource).Refresh(); } finally { loading = was; }
                    if (schList.SelectedItem == null) schList.SelectedItem = item;
                }
            }
            catch (Exception)
            {
            }
            SetStatus("Schedule \"" + info.Name + "\" updated in Revit.");
            UpdatePreview();
        }

        /// <summary>The bar under the preview that says what is staged for the schedule shown, with Apply and Discard.</summary>
        private void UpdateEditBar()
        {
            bool sched = tab == "schedules" && curInfo != null && curPair != null;
            DlScheduleEdit edit = null;
            if (sched) edits.TryGetValue(curInfo.Id, out edit);
            Find<Button>("fs_btn").IsEnabled = sched && curPair.FieldIds != null;
            bool dirty = edit != null && edit.Dirty;
            Show("edit_bar", dirty);
            if (dirty)
            {
                var parts = new List<string>();
                if (edit.Added > 0) parts.Add(edit.Added + " parameter" + (edit.Added == 1 ? "" : "s") + " to add");
                if (edit.Removed > 0) parts.Add(edit.Removed + " to remove");
                if (edit.Reordered) parts.Add("a new column order");
                if (edit.FilterSort != null) parts.Add("new filters and sorting");
                SetText("edit_text", "Staged for this schedule: " + string.Join(", ", parts) + ". Nothing is in Revit yet, and an export still gives the schedule as it is.");
            }
            SetText("pv_hint", tab == "schedules" ? "Right-click a heading to add or remove parameters; drag one to move it." : "The cells are coloured as they will be in Excel.");
        }
        /// <summary>A preview column: the heading with what the column is under it, and cells in the workbook's colours.</summary>
        private static DataGridColumn PreviewColumn(string heading, string tag, Brush chip, int cell, bool struck)
        {
            var head = new StackPanel { Margin = new Thickness(1, 0, 8, 0) };
            head.Children.Add(new TextBlock
            {
                Text = heading, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                TextDecorations = struck ? TextDecorations.Strikethrough : null, Opacity = struck ? 0.6 : 1.0,
            });
            head.Children.Add(new Border
            {
                Background = chip, CornerRadius = new CornerRadius(2), Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(0, 2, 0, 0),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                Child = new TextBlock { Text = tag.ToUpperInvariant(), Foreground = Brushes.White, FontSize = 9.5, FontWeight = FontWeights.SemiBold },
            });
            string path = "Cells[" + cell.ToString(CultureInfo.InvariantCulture) + "].";
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty, new WBinding(path + "Bg"));
            border.SetValue(Border.PaddingProperty, new Thickness(5, 0, 5, 0));
            border.SetValue(Border.BorderBrushProperty, CellEdge);
            border.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 1));
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new WBinding(path + "Text"));
            text.SetBinding(TextBlock.ForegroundProperty, new WBinding(path + "Fg"));
            text.SetValue(FrameworkElement.VerticalAlignmentProperty, System.Windows.VerticalAlignment.Center);
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            border.AppendChild(text);
            return new DataGridTemplateColumn
            {
                Header = head, CellTemplate = new DataTemplate { VisualTree = border },
                MinWidth = 64, MaxWidth = 320, Width = DataGridLength.Auto, IsReadOnly = true,
            };
        }

        // ================================================================== export

        private void Export()
        {
            Remember();
            var tables = new List<DlTable>();
            var problems = new List<string>();
            var skipped = new List<string>();
            string suggested;
            if (tab != "project")
            {
                // nothing ticked: say so before asking how
                bool any = tab == "categories" ? catItems.Any(i => i.Checked) && pickedItems.Count > 0 : schItems.Any(i => i.Checked);
                if (any)
                {
                    string pick = DlUi.Ask(this, "Export to Excel", "Export one row per element, one row per type, or both?\n\n" +
                        "Instance: every element, with its type parameters shown in orange.\n" +
                        "Type: every type once, with its type parameters only.\n" +
                        "Both: the two sheets in one workbook.",
                        new[] { "Cancel", null }, new[] { "Instance", null }, new[] { "Type", "OrangeBtn" }, new[] { "Both", "GreenBtn" });
                    if (pick != "Instance" && pick != "Type" && pick != "Both") return;
                    // kept in the Export as ticks, which is where it is remembered
                    outInst.IsChecked = pick != "Type";
                    outType.IsChecked = pick != "Instance";
                }
            }
            bool inst = outInst.IsChecked == true, type = outType.IsChecked == true;
            if (tab != "project" && !inst && !type)
            {
                SetStatus("Tick Instance sheet, Type sheet or both (Export as, in the toolbar).");
                return;
            }
            // the workbook's name says what it holds, as its sheets do: "... - instance", "... - type" or both
            string how = inst && type ? " - instance and type" : type ? " - type" : " - instance";
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                if (tab == "categories")
                {
                    List<DlItem> cats = catItems.Where(i => i.Checked).ToList();
                    if (cats.Count == 0 || pickedItems.Count == 0)
                    {
                        Mouse.OverrideCursor = null;
                        SetStatus(cats.Count == 0 ? "Tick at least one category." : "Add at least one parameter to Exported columns.");
                        return;
                    }
                    List<DlParamInfo> picked = pickedItems.Select(i => (DlParamInfo)i.Tag).ToList();
                    bool anyType = picked.Any(p => p.IsType);
                    if (type && !anyType)
                    {
                        if (!inst)
                        {
                            Mouse.OverrideCursor = null;
                            SetStatus("A type sheet holds type parameters only: add at least one to Exported columns.");
                            return;
                        }
                        skipped.Add("no type parameter in Exported columns, so no type sheets");
                    }
                    foreach (DlItem c in cats)
                        foreach (bool byType in new[] { false, true })
                        {
                            if (byType ? !(type && anyType) : !inst) continue;
                            DlTable t = DlRevit.CategoryTable(doc, (DlCategoryInfo)c.Tag, scopeElements, picked, byType);
                            tables.Add(t);
                            DlCore.Log("table " + t.Name + ": " + t.Rows.Count + " rows, " + t.Columns.Count + " columns");
                        }
                    suggested = (cats.Count == 1 ? cats[0].Name : cats.Count + " categories") + how + " (editable)";
                }
                else if (tab == "project")
                {
                    List<DlItem> kinds = kindItems.Where(i => i.Checked).ToList();
                    if (kinds.Count == 0)
                    {
                        Mouse.OverrideCursor = null;
                        SetStatus("Tick at least one row of project data.");
                        return;
                    }
                    foreach (DlItem k in kinds)
                    {
                        DlTable t = DlRevit.KindTable(doc, (DlKindInfo)k.Tag, roCols.IsChecked == true);
                        tables.Add(t);
                        DlCore.Log("table " + t.Name + ": " + t.Rows.Count + " rows, " + t.Columns.Count + " columns (" + t.Columns.Count(c => c.Editable) + " editable)");
                    }
                    suggested = (kinds.Count == 1 ? SafeTitle() + " " + kinds[0].Name.ToLowerInvariant() : SafeTitle() + " project data") + " (editable)";
                }
                else
                {
                    List<DlItem> sch = schItems.Where(i => i.Checked).ToList();
                    if (sch.Count == 0)
                    {
                        Mouse.OverrideCursor = null;
                        SetStatus("Tick at least one schedule.");
                        return;
                    }
                    foreach (DlItem s in sch)
                    {
                        string error;
                        DlSchedulePair pair = Pair((DlScheduleInfo)s.Tag, out error);
                        Mouse.OverrideCursor = Cursors.Wait;
                        if (pair == null)
                        {
                            problems.Add(s.Name + ": " + (error ?? "").Split('\n')[0]);
                            continue;
                        }
                        if (inst) tables.Add(pair.Instance);
                        if (type && pair.TypeFields > 0) tables.Add(pair.Type);
                        else if (type && inst) skipped.Add(s.Name + " has no type parameters (instance sheet only)");
                        else if (type) problems.Add(s.Name + ": no type parameters, so no type sheet");
                    }
                    suggested = (sch.Count == 1 ? sch[0].Name : SafeTitle() + " schedules") + how + " (editable)";
                    int staged = sch.Count(i => { DlScheduleEdit e; return edits.TryGetValue(((DlScheduleInfo)i.Tag).Id, out e) && e.Dirty; });
                    if (staged > 0) skipped.Add(staged + " schedule" + (staged == 1 ? " has" : "s have") + " staged changes not applied: exported as in Revit");
                }
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            foreach (string s in skipped) DlCore.Log("skipped: " + s);
            if (tables.Count == 0)
            {
                DlUi.Tell(this, "Export to Excel", "Nothing could be exported.\n\n" + string.Join("\n", problems));
                return;
            }

            string path = AskSave(suggested);
            if (string.IsNullOrEmpty(path)) return;
            if (!path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) path += ".xlsx";
            List<string> sheets;
            try
            {
                sheets = DlExcel.Write(path, tables, SafeTitle());
            }
            catch (Exception ex)
            {
                DlCore.Log("write failed: " + ex);
                DlUi.Tell(this, "Export to Excel", "The workbook could not be written (is it open in Excel?):\n\n" + ex.Message);
                return;
            }
            // where the next export starts, and where Import from Excel looks first
            DlCore.Set("export_dir", System.IO.Path.GetDirectoryName(path) ?? "");
            DlCore.Set("export_file", System.IO.Path.GetFileName(path) ?? "");
            int rowsOut = tables.Sum(t => t.Rows.Count);
            SetStatus("Exported " + tables.Count + " sheet" + (tables.Count == 1 ? "" : "s") + ", " + rowsOut + " rows, to " + System.IO.Path.GetFileName(path) + "." +
                      (skipped.Count > 0 ? " Note: " + string.Join("; ", skipped) + "." : ""));
            DlCore.Log("wrote " + path + ": sheets " + string.Join(", ", sheets));

            if (Find<CheckBox>("open_chk").IsChecked == true && problems.Count == 0)
            {
                // the folder, with the workbook selected: not the workbook itself
                if (!EfrUi.RevealInExplorer(path)) SetStatus("Exported to " + path + " (the folder could not be opened).");
                return;
            }
            string body = tables.Count + " sheet" + (tables.Count == 1 ? "" : "s") + ", " + rowsOut + " rows, written to\n" + path +
                          "\n\nBlue cells are instance values and orange cells type values: both can be edited. Red cells are read only " +
                          "and grey cells are parameters the element does not have; both are ignored on the way back. The row above the " +
                          "headings says whether a column is Instance or Type. Save the workbook, then press Import from Excel." +
                          (skipped.Count > 0 ? "\n\nLeft out:\n" + string.Join("\n", skipped) : "") +
                          (problems.Count > 0 ? "\n\nNot exported:\n" + string.Join("\n", problems) : "");
            string after = DlUi.Ask(this, "Export to Excel", body, new[] { "Close", null }, new[] { "Open in Excel", null }, new[] { "Show in folder", "GreenBtn" });
            if (after == "Open in Excel") OpenFile(path);
            else if (after == "Show in folder") EfrUi.RevealInExplorer(path);
        }

        private string SafeTitle()
        {
            try { return doc.Title; } catch (Exception) { return ""; }
        }

        private void OpenFile(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                SetStatus("Could not open the workbook: " + ex.Message);
            }
        }

        // ================================================================== import

        /// <summary>The folder of the last export, when it is still there.</summary>
        private static string ExportFolder()
        {
            string folder = DlCore.Get("export_dir");
            try
            {
                return !string.IsNullOrEmpty(folder) && System.IO.Directory.Exists(folder) ? folder : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Save As, opening in the folder of the last export (Excel for Revit's folder until there is one).</summary>
        private static string AskSave(string suggested)
        {
            string folder = ExportFolder();
            if (folder == null) return EfrUi.AskSavePath(suggested);
            try
            {
                var dialog = new System.Windows.Forms.SaveFileDialog
                {
                    Title = "Export to Excel", Filter = "Excel workbook (*.xlsx)|*.xlsx", DefaultExt = "xlsx", AddExtension = true, OverwritePrompt = true,
                    FileName = EfrUi.SafeFilename(suggested), InitialDirectory = folder,
                };
                return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.FileName : null;
            }
            catch (Exception)
            {
                return EfrUi.AskSavePath(suggested);
            }
        }

        /// <summary>Open, starting in the folder of the last export with that workbook offered, when they are still there.</summary>
        private static string AskOpen()
        {
            string folder = ExportFolder();
            if (folder == null) return EfrUi.AskOpenPath();
            try
            {
                var dialog = new System.Windows.Forms.OpenFileDialog
                {
                    Title = "Import from Excel", Filter = "Excel workbook (*.xlsx)|*.xlsx", Multiselect = false, InitialDirectory = folder,
                };
                string file = DlCore.Get("export_file");
                if (!string.IsNullOrEmpty(file) && System.IO.File.Exists(System.IO.Path.Combine(folder, file))) dialog.FileName = file;
                return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.FileName : null;
            }
            catch (Exception)
            {
                return EfrUi.AskOpenPath();
            }
        }

        private void Import()
        {
            string path = AskOpen();
            if (string.IsNullOrEmpty(path)) return;
            DlImport res;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                res = DlImporter.Compare(doc, path);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            DlCore.Log("import " + path + ": sheets " + res.Sheets + ", rows " + res.Rows + ", unmatched rows " + res.UnmatchedRows +
                       ", changes " + res.Changes.Count + ", unchanged " + res.Unchanged + ", read-only edits " + res.ReadOnlyIgnored +
                       (res.Errors.Count > 0 ? ", errors: " + string.Join(" | ", res.Errors) : "") +
                       (res.Notes.Count > 0 ? ", notes: " + string.Join(" | ", res.Notes) : ""));
            if (!res.Errors.Any() && res.Changes.Count == 0)
            {
                DlUi.Tell(this, "Import from Excel", "No changes: every editable value in the workbook already matches the model.\n\n" +
                          res.Rows + " rows read in " + res.Sheets + " sheet" + (res.Sheets == 1 ? "" : "s") + ", " + res.Unchanged + " values the same." +
                          (res.ReadOnlyIgnored > 0 ? "\n" + res.ReadOnlyIgnored + " edits to read-only cells ignored." : "") +
                          (res.Notes.Count > 0 ? "\n\n" + string.Join("\n\n", res.Notes) : ""));
                return;
            }
            if (res.Errors.Any())
            {
                DlUi.Tell(this, "Import from Excel", string.Join("\n\n", res.Errors));
                return;
            }
            var preview = new DlPreviewWindow(this, path, res, doc);
            preview.Win.ShowDialog();
            if (preview.Written < 0) return;
            SetStatus("Imported " + preview.Written + " value" + (preview.Written == 1 ? "" : "s") + " from " + System.IO.Path.GetFileName(path) + ".");
            // the model has changed: what was read for the previews is stale
            pairCache.Clear();
            pairErrors.Clear();
            kindCache.Clear();
            if (res.NewRows > 0)
            {
                // sheets, rooms or spaces were created: count the project data again
                Remember();
                loading = true;
                try
                {
                    LoadKinds();
                }
                finally
                {
                    loading = false;
                }
                Refilter();
            }
            UpdatePreview();
        }
    }

    /// <summary>Every change an import would make; Apply writes them and shows what Revit refused.</summary>
    internal sealed class DlPreviewWindow : ThemedWindow
    {
        private readonly DlImport res;
        private readonly Document doc;
        private bool applied;
        /// <summary>Values written, or -1 when nothing was applied.</summary>
        public int Written = -1;

        public DlPreviewWindow(ThemedWindow owner, string path, DlImport res, Document doc) : base(DlUi.Config, "Preview.xaml", owner)
        {
            this.res = res;
            this.doc = doc;
            SetText("file_text", path);
            int n = res.Changes.Count(c => c.Create == null || c.Key.Length > 0), made = res.NewRows;
            SetText("summary_text", (made > 0 ? made + " new element" + (made == 1 ? "" : "s") + " and " : "") + n + " change" + (n == 1 ? "" : "s") + " found in " + res.Rows + " rows of " + res.Sheets + " sheet" + (res.Sheets == 1 ? "" : "s") +
                                    " (" + res.Unchanged + " values unchanged" + (res.UnmatchedRows > 0 ? ", " + res.UnmatchedRows + " rows matched no element" : "") +
                                    (res.ReadOnlyIgnored > 0 ? ", " + res.ReadOnlyIgnored + " read-only edits ignored" : "") + ")");
            var notes = Find<TextBox>("notes_text");
            notes.Text = string.Join("\n", res.Notes);
            notes.Visibility = res.Notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Find<DataGrid>("changes_grid").ItemsSource = res.Changes;
            SetText("apply_text", made > 0 ? "Create " + made + " and apply " + n + " change" + (n == 1 ? "" : "s") : "Apply " + n + " change" + (n == 1 ? "" : "s"));
            Find<Button>("cancel_btn").Click += (s, a) => Win.Close();
            Find<Button>("apply_btn").Click += (s, a) => Apply();
        }

        private void Apply()
        {
            if (applied)
            {
                Win.Close();
                return;
            }
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                Written = DlRevit.Apply(doc, res.Changes);
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                DlCore.Log("apply failed: " + ex);
                DlUi.Tell(this, "Import from Excel", "The import could not be written:\n\n" + ex.Message);
                return;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            applied = true;
            foreach (DlChange ch in res.Changes) if (ch.Error == null) ch.Error = "written";
            int refused = res.Changes.Count(c => c.Error != "written");
            DlCore.Log("applied: " + Written + " written, " + refused + " refused");
            foreach (DlChange ch in res.Changes.Where(c => c.Error != "written").Take(100))
                DlCore.Log("refused: " + ch.Element + " / " + ch.Column + " = \"" + ch.New + "\": " + ch.Error);
            var grid = Find<DataGrid>("changes_grid");
            grid.ItemsSource = null;
            grid.ItemsSource = res.Changes.OrderBy(c => c.Error == "written" ? 1 : 0).ToList();
            SetText("summary_text", Written + " value" + (Written == 1 ? "" : "s") + " written to the model" +
                                    (refused > 0 ? ", " + refused + " refused by Revit (listed first, with the reason)" : "") + ".");
            SetText("apply_text", "Close");
            Find<Button>("cancel_btn").Visibility = Visibility.Collapsed;
            SetText("hint_text", "One Undo in Revit takes the whole import back.");
        }
    }
}
