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
using RevoBIM.Tools.ScheduleExporter;
using RevoBIM.UI.ExcelForRevit;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.ScheduleExporter
{
    /// <summary>The tool's chrome configuration and palettes (Circuit Manager's house palettes).</summary>
    internal static class SxUi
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
            LayoutPrefix = "RevoBIM.UI.ScheduleExporter.Layouts.",
            IconResource = "RevoBIM.Resources.ScheduleExporter.icon.png",
            Version = SxCore.Version,
            ThemeSetting = () => SxCore.Get("theme"),
            SetThemeSetting = s => SxCore.Set("theme", s),
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = SxCore.Log,
        };

        public static string Ask(ThemedWindow owner, string title, string body, params string[][] buttons)
        {
            var list = buttons.Select(b => new KeyValuePair<string, string>(b[0], b.Length > 1 ? b[1] : null)).ToList();
            return new SxMessageWindow(owner, title, body, list).ShowChoice();
        }

        public static void Tell(ThemedWindow owner, string title, string body)
        {
            Ask(owner, title, body, new[] { "OK", "GreenBtn" });
        }
    }

    /// <summary>A message or choice box in the house chrome.</summary>
    internal sealed class SxMessageWindow : ThemedWindow
    {
        private string choice;

        public SxMessageWindow(ThemedWindow owner, string title, string body, List<KeyValuePair<string, string>> buttons)
            : base(SxUi.Config, "Message.xaml", owner)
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
    public sealed class SxItem : INotifyPropertyChanged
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

    /// <summary>
    /// Schedule Exporter's window (modal, so Revit is read and written directly in the command's context). Two sources,
    /// as DiRoots SheetLink offers: Schedules (tick any number; each is read by Excel for Revit's schedule reader, calculated
    /// columns with their values) and Categories (tick categories, pick parameters from Available into Exported columns,
    /// scope whole model / active view / selection, optionally one row per type). Export writes one workbook, one sheet per
    /// schedule or category; Import reads it back, previews every change and writes them in one transaction.
    /// </summary>
    internal sealed class SxWindow : ThemedWindow
    {
        private readonly UIDocument uidoc;
        private readonly Document doc;
        private readonly View activeView;
        private readonly ICollection<ElementId> selection;
        private readonly List<SxItem> schItems = new List<SxItem>();
        private readonly List<SxItem> catItems = new List<SxItem>();
        private readonly List<SxItem> availItems = new List<SxItem>();
        private readonly List<SxItem> pickedItems = new List<SxItem>();
        private readonly Dictionary<string, SxParamInfo> paramsByKey = new Dictionary<string, SxParamInfo>();
        private List<Element> scopeElements = new List<Element>();
        private string tab;
        private string scope;
        private bool loading;

        private readonly ListBox schList, catList, availList, pickedList;
        private readonly TextBox schSearch, catSearch, availSearch;
        private readonly CheckBox schTicked, catTicked, byType;

        public SxWindow(UIDocument uidoc) : base(SxUi.Config, "ScheduleExporter.xaml")
        {
            this.uidoc = uidoc;
            doc = uidoc.Document;
            activeView = uidoc.ActiveView;
            selection = uidoc.Selection.GetElementIds();

            schList = Find<ListBox>("sch_list");
            catList = Find<ListBox>("cat_list");
            availList = Find<ListBox>("avail_list");
            pickedList = Find<ListBox>("picked_list");
            schSearch = Find<TextBox>("sch_search");
            catSearch = Find<TextBox>("cat_search");
            availSearch = Find<TextBox>("avail_search");
            schTicked = Find<CheckBox>("sch_ticked_chk");
            catTicked = Find<CheckBox>("cat_ticked_chk");
            byType = Find<CheckBox>("by_type_chk");

            Find<Button>("tab_schedules").Click += (s, a) => ShowTab("schedules");
            Find<Button>("tab_categories").Click += (s, a) => ShowTab("categories");
            Find<Button>("sch_all_btn").Click += (s, a) => TickShown(schList, true);
            Find<Button>("sch_none_btn").Click += (s, a) => { foreach (SxItem i in schItems) i.Checked = false; Refilter(); };
            Find<Button>("add_btn").Click += (s, a) => AddPicked();
            Find<Button>("remove_btn").Click += (s, a) => RemovePicked();
            Find<Button>("up_btn").Click += (s, a) => MovePicked(-1);
            Find<Button>("down_btn").Click += (s, a) => MovePicked(1);
            Find<Button>("clear_cols_btn").Click += (s, a) => { pickedItems.Clear(); RefreshPicked(); };
            Find<Button>("export_btn").Click += (s, a) => Guard("exporting", Export);
            Find<Button>("import_btn").Click += (s, a) => Guard("importing", Import);
            availList.MouseDoubleClick += (s, a) => AddPicked();
            pickedList.MouseDoubleClick += (s, a) => RemovePicked();
            foreach (TextBox box in new[] { schSearch, catSearch, availSearch }) box.TextChanged += (s, a) => Refilter();
            schTicked.Checked += (s, a) => Refilter();
            schTicked.Unchecked += (s, a) => Refilter();
            catTicked.Checked += (s, a) => Refilter();
            catTicked.Unchecked += (s, a) => Refilter();
            byType.IsChecked = SxCore.Get("by_type") == "1";
            byType.Checked += (s, a) => { SxCore.Set("by_type", "1"); RefreshAvail(); };
            byType.Unchecked += (s, a) => { SxCore.Set("by_type", "0"); RefreshAvail(); };

            var open = Find<CheckBox>("open_chk");
            open.IsChecked = SxCore.Get("open_after") == "1";
            open.Checked += (s, a) => SxCore.Set("open_after", "1");
            open.Unchecked += (s, a) => SxCore.Set("open_after", "0");
            var dbg = Find<CheckBox>("debug_chk");
            dbg.IsChecked = SxCore.Get("debug") == "1";
            dbg.Checked += (s, a) => SxCore.Set("debug", "1");
            dbg.Unchecked += (s, a) => SxCore.Set("debug", "0");

            scope = SxCore.Get("scope");
            if (scope == "selection" && selection.Count == 0) scope = "model";
            if (selection.Count > 0) scope = "selection";       // as SheetLink: a selection when the tool opens is what is meant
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
                    SxCore.Set("scope", key);
                    Guard("reading the elements", LoadCategories);
                };
            }

            loading = true;
            LoadSchedules();
            LoadCategories();
            loading = false;
            ShowTab(SxCore.Get("tab") == "categories" ? "categories" : "schedules");
            Win.Closing += (s, a) => Remember();
        }

        // ================================================================== lists

        private void LoadSchedules()
        {
            HashSet<string> ticked = new HashSet<string>(SxCore.GetList("schedules"), StringComparer.Ordinal);
            schItems.Clear();
            foreach (SxScheduleInfo s in SxRevit.Schedules(doc))
            {
                var item = new SxItem
                {
                    Name = s.Name,
                    Sub = s.Category + "  ·  " + s.Kind + (s.Supported ? "" : " (not supported)"),
                    Side = s.Fields + " field" + (s.Fields == 1 ? "" : "s"),
                    Tag = s,
                    Checked = s.Supported && ticked.Contains(s.Name),
                };
                item.Changed = Counts;
                schItems.Add(item);
            }
            schList.ItemsSource = schItems;
            Refilter();
            SxCore.Log("schedules: " + schItems.Count + ", ticked from last time " + schItems.Count(i => i.Checked));
        }

        private void LoadCategories()
        {
            var before = new HashSet<string>(catItems.Count > 0 ? catItems.Where(i => i.Checked).Select(i => i.Name) : SxCore.GetList("categories"),
                                             StringComparer.Ordinal);
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                scopeElements = SxRevit.ElementsInScope(doc, activeView, selection, scope);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            catItems.Clear();
            foreach (SxCategoryInfo c in SxRevit.Categories(scopeElements))
            {
                var item = new SxItem { Name = c.Name, Side = c.Count.ToString(CultureInfo.InvariantCulture), Sub = c.Group == "Annotation" ? "Annotation" : null, Tag = c, Checked = before.Contains(c.Name) };
                item.Changed = () => { if (!loading) Guard("reading the parameters", LoadParameters); };
                catItems.Add(item);
            }
            catList.ItemsSource = null;
            catList.ItemsSource = catItems;
            SxCore.Log("scope " + scope + ": " + scopeElements.Count + " elements in " + catItems.Count + " categories");
            bool was = loading;
            loading = true;
            LoadParameters();
            loading = was;
            Refilter();
        }

        private void LoadParameters()
        {
            var cats = new HashSet<long>(catItems.Where(i => i.Checked).Select(i => ((SxCategoryInfo)i.Tag).Id));
            List<string> keep = pickedItems.Count > 0 ? pickedItems.Select(i => ((SxParamInfo)i.Tag).Key).ToList() : SxCore.GetList("params");
            paramsByKey.Clear();
            if (cats.Count > 0)
            {
                Mouse.OverrideCursor = Cursors.Wait;
                try
                {
                    foreach (SxParamInfo p in SxRevit.Parameters(doc, scopeElements, cats)) paramsByKey[p.Key] = p;
                }
                finally
                {
                    Mouse.OverrideCursor = null;
                }
            }
            pickedItems.Clear();
            foreach (string key in keep)
            {
                SxParamInfo p;
                if (paramsByKey.TryGetValue(key, out p)) pickedItems.Add(ParamItem(p));
            }
            RefreshAvail();
            RefreshPicked();
            Counts();
        }

        private SxItem ParamItem(SxParamInfo p)
        {
            string brush = !p.Writable ? "Red" : p.IsType ? "Orange" : "Blue";
            return new SxItem
            {
                Name = p.Name,
                Side = (p.IsType ? "type" : "instance") + (p.Writable ? "" : ", read only"),
                Swatch = Win.TryFindResource(brush) as Brush ?? Brushes.Gray,
                Tag = p,
            };
        }

        private void RefreshAvail()
        {
            var taken = new HashSet<string>(pickedItems.Select(i => ((SxParamInfo)i.Tag).Key));
            bool types = byType.IsChecked == true;
            availItems.Clear();
            foreach (SxParamInfo p in paramsByKey.Values)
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
            List<SxItem> chosen = availList.SelectedItems.Cast<SxItem>().ToList();
            if (chosen.Count == 0) return;
            pickedItems.AddRange(chosen.Select(i => ParamItem((SxParamInfo)i.Tag)));
            RefreshPicked();
            RefreshAvail();
        }

        private void RemovePicked()
        {
            List<SxItem> chosen = pickedList.SelectedItems.Cast<SxItem>().ToList();
            if (chosen.Count == 0) return;
            foreach (SxItem i in chosen) pickedItems.Remove(i);
            RefreshPicked();
            RefreshAvail();
        }

        private void MovePicked(int step)
        {
            List<SxItem> chosen = pickedList.SelectedItems.Cast<SxItem>().ToList();
            if (chosen.Count == 0) return;
            List<int> order = chosen.Select(i => pickedItems.IndexOf(i)).OrderBy(i => i).ToList();
            if (step > 0) order.Reverse();
            foreach (int at in order)
            {
                int to = at + step;
                if (to < 0 || to >= pickedItems.Count || chosen.Contains(pickedItems[to])) continue;
                SxItem item = pickedItems[at];
                pickedItems.RemoveAt(at);
                pickedItems.Insert(to, item);
            }
            RefreshPicked();
            foreach (SxItem i in chosen) pickedList.SelectedItems.Add(i);
        }

        private void TickShown(ListBox list, bool value)
        {
            ICollectionView v = CollectionViewSource.GetDefaultView(list.ItemsSource);
            foreach (SxItem i in v.Cast<SxItem>())
            {
                SxScheduleInfo s = i.Tag as SxScheduleInfo;
                if (s == null || s.Supported) i.Checked = value;
            }
            Counts();
        }

        private static bool Matches(string text, string term)
        {
            return RevoChrome.MatchesText(text ?? "", term ?? "");
        }

        private void Refilter()
        {
            SetFilter(schList, i => Matches(i.Name + " " + i.Sub, schSearch.Text) && (schTicked.IsChecked != true || i.Checked));
            SetFilter(catList, i => Matches(i.Name, catSearch.Text) && (catTicked.IsChecked != true || i.Checked));
            SetFilter(availList, i => Matches(i.Name, availSearch.Text));
            Counts();
        }

        private static void SetFilter(ListBox list, Func<SxItem, bool> keep)
        {
            if (list.ItemsSource == null) return;
            ICollectionView v = CollectionViewSource.GetDefaultView(list.ItemsSource);
            v.Filter = o => keep((SxItem)o);
            v.Refresh();
        }

        private void Counts()
        {
            int sch = schItems.Count(i => i.Checked), cat = catItems.Count(i => i.Checked);
            SetText("sch_count", sch + " of " + schItems.Count + " schedules ticked");
            SetText("cat_count", cat + " of " + catItems.Count + " categories ticked");
            SetText("picked_count", pickedItems.Count + " column" + (pickedItems.Count == 1 ? "" : "s"));
            SetText("export_text", tab == "categories"
                ? "Export " + cat + " categor" + (cat == 1 ? "y" : "ies") + " to Excel..."
                : "Export " + sch + " schedule" + (sch == 1 ? "" : "s") + " to Excel...");
        }

        private void ShowTab(string which)
        {
            tab = which;
            SxCore.Set("tab", which);
            bool cats = which == "categories";
            Find("schedules_panel").Visibility = cats ? Visibility.Collapsed : Visibility.Visible;
            Find("categories_panel").Visibility = cats ? Visibility.Visible : Visibility.Collapsed;
            Find("scope_panel").Visibility = cats ? Visibility.Visible : Visibility.Collapsed;
            var on = Find<Button>(cats ? "tab_categories" : "tab_schedules");
            var off = Find<Button>(cats ? "tab_schedules" : "tab_categories");
            on.SetResourceReference(FrameworkElement.StyleProperty, "OrangeBtn");
            off.SetResourceReference(FrameworkElement.StyleProperty, "Btn");
            SetText("hint_text", cats
                ? "Tick categories, then add parameters to Exported columns. One sheet per category."
                : "Tick schedules. One sheet per schedule, its fields as columns; calculated fields carry their values.");
            Counts();
        }

        private void Remember()
        {
            SxCore.SetList("schedules", schItems.Where(i => i.Checked).Select(i => i.Name));
            if (catItems.Count > 0) SxCore.SetList("categories", catItems.Where(i => i.Checked).Select(i => i.Name));
            if (pickedItems.Count > 0 || paramsByKey.Count > 0) SxCore.SetList("params", pickedItems.Select(i => ((SxParamInfo)i.Tag).Key));
        }

        private void SetStatus(string text)
        {
            SetText("status_text", text);
            SxCore.Log("status: " + text);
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
                SxCore.Log("FAILED while " + what + ": " + ex);
                SxUi.Tell(this, SxCore.ToolName, "Something went wrong while " + what + ":\n\n" + ex.Message + "\n\nDetails: " + SxCore.LogPath());
            }
        }

        // ================================================================== export

        private void Export()
        {
            Remember();
            var tables = new List<SxTable>();
            var problems = new List<string>();
            string suggested;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                if (tab == "categories")
                {
                    List<SxItem> cats = catItems.Where(i => i.Checked).ToList();
                    if (cats.Count == 0 || pickedItems.Count == 0)
                    {
                        Mouse.OverrideCursor = null;
                        SetStatus(cats.Count == 0 ? "Tick at least one category." : "Add at least one parameter to Exported columns.");
                        return;
                    }
                    bool types = byType.IsChecked == true;
                    List<SxParamInfo> picked = pickedItems.Select(i => (SxParamInfo)i.Tag).ToList();
                    if (types && !picked.Any(p => p.IsType))
                    {
                        Mouse.OverrideCursor = null;
                        SetStatus("One row per type exports type parameters only: add at least one.");
                        return;
                    }
                    foreach (SxItem c in cats)
                    {
                        SxTable t = SxRevit.CategoryTable(doc, (SxCategoryInfo)c.Tag, scopeElements, picked, types);
                        tables.Add(t);
                        SxCore.Log("table " + t.Name + ": " + t.Rows.Count + " rows, " + t.Columns.Count + " columns");
                    }
                    suggested = (cats.Count == 1 ? cats[0].Name : cats.Count + " categories") + " (editable)";
                }
                else
                {
                    List<SxItem> sch = schItems.Where(i => i.Checked).ToList();
                    if (sch.Count == 0)
                    {
                        Mouse.OverrideCursor = null;
                        SetStatus("Tick at least one schedule.");
                        return;
                    }
                    foreach (SxItem s in sch)
                    {
                        var vs = doc.GetElement(RevitCompat.Id(((SxScheduleInfo)s.Tag).Id)) as ViewSchedule;
                        if (vs == null) continue;
                        string error;
                        SxTable t = SxRevit.ScheduleTable(doc, vs, out error);
                        if (t == null)
                        {
                            problems.Add(s.Name + ": " + error.Split('\n')[0]);
                            SxCore.Log("schedule " + s.Name + " skipped: " + error);
                            continue;
                        }
                        tables.Add(t);
                        SxCore.Log("table " + t.Name + ": " + t.Rows.Count + " rows, " + t.Columns.Count + " columns (" +
                                   t.Columns.Count(c => c.Calculated) + " calculated) | " + t.Note.Trim());
                    }
                    suggested = (sch.Count == 1 ? sch[0].Name : SafeTitle() + " schedules") + " (editable)";
                }
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            if (tables.Count == 0)
            {
                SxUi.Tell(this, "Export to Excel", "Nothing could be exported.\n\n" + string.Join("\n", problems));
                return;
            }

            string path = EfrUi.AskSavePath(suggested);
            if (string.IsNullOrEmpty(path)) return;
            if (!path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) path += ".xlsx";
            List<string> sheets;
            try
            {
                sheets = SxExcel.Write(path, tables, SafeTitle());
            }
            catch (Exception ex)
            {
                SxCore.Log("write failed: " + ex);
                SxUi.Tell(this, "Export to Excel", "The workbook could not be written (is it open in Excel?):\n\n" + ex.Message);
                return;
            }
            EfrUi.RememberFolder(path);
            int rowsOut = tables.Sum(t => t.Rows.Count);
            SetStatus("Exported " + tables.Count + " sheet" + (tables.Count == 1 ? "" : "s") + ", " + rowsOut + " rows, to " + System.IO.Path.GetFileName(path) + ".");
            SxCore.Log("wrote " + path + ": sheets " + string.Join(", ", sheets));

            if (Find<CheckBox>("open_chk").IsChecked == true && problems.Count == 0)
            {
                OpenFile(path);
                return;
            }
            string body = tables.Count + " sheet" + (tables.Count == 1 ? "" : "s") + ", " + rowsOut + " rows, written to\n" + path +
                          "\n\nBlue cells are instance values and orange cells type values: both can be edited. Red cells are read only " +
                          "and grey cells are parameters the element does not have; both are ignored on the way back. Save the workbook, " +
                          "then press Import from Excel." + (problems.Count > 0 ? "\n\nNot exported:\n" + string.Join("\n", problems) : "");
            string pick = SxUi.Ask(this, "Export to Excel", body, new[] { "Close", null }, new[] { "Show in folder", null }, new[] { "Open in Excel", "GreenBtn" });
            if (pick == "Open in Excel") OpenFile(path);
            else if (pick == "Show in folder") EfrUi.RevealInExplorer(path);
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

        private void Import()
        {
            string path = EfrUi.AskOpenPath();
            if (string.IsNullOrEmpty(path)) return;
            EfrUi.RememberFolder(path);
            SxImport res;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                res = SxImporter.Compare(doc, path);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            SxCore.Log("import " + path + ": sheets " + res.Sheets + ", rows " + res.Rows + ", unmatched rows " + res.UnmatchedRows +
                       ", changes " + res.Changes.Count + ", unchanged " + res.Unchanged + ", read-only edits " + res.ReadOnlyIgnored +
                       (res.Errors.Count > 0 ? ", errors: " + string.Join(" | ", res.Errors) : "") +
                       (res.Notes.Count > 0 ? ", notes: " + string.Join(" | ", res.Notes) : ""));
            if (!res.Errors.Any() && res.Changes.Count == 0)
            {
                SxUi.Tell(this, "Import from Excel", "No changes: every editable value in the workbook already matches the model.\n\n" +
                          res.Rows + " rows read in " + res.Sheets + " sheet" + (res.Sheets == 1 ? "" : "s") + ", " + res.Unchanged + " values the same." +
                          (res.ReadOnlyIgnored > 0 ? "\n" + res.ReadOnlyIgnored + " edits to read-only cells ignored." : "") +
                          (res.Notes.Count > 0 ? "\n\n" + string.Join("\n\n", res.Notes) : ""));
                return;
            }
            if (res.Errors.Any())
            {
                SxUi.Tell(this, "Import from Excel", string.Join("\n\n", res.Errors));
                return;
            }
            var preview = new SxPreviewWindow(this, path, res, doc);
            preview.Win.ShowDialog();
            if (preview.Written >= 0)
                SetStatus("Imported " + preview.Written + " value" + (preview.Written == 1 ? "" : "s") + " from " + System.IO.Path.GetFileName(path) + ".");
        }
    }

    /// <summary>Every change an import would make; Apply writes them and shows what Revit refused.</summary>
    internal sealed class SxPreviewWindow : ThemedWindow
    {
        private readonly SxImport res;
        private readonly Document doc;
        private bool applied;
        /// <summary>Values written, or -1 when nothing was applied.</summary>
        public int Written = -1;

        public SxPreviewWindow(ThemedWindow owner, string path, SxImport res, Document doc) : base(SxUi.Config, "Preview.xaml", owner)
        {
            this.res = res;
            this.doc = doc;
            SetText("file_text", path);
            int n = res.Changes.Count;
            SetText("summary_text", n + " change" + (n == 1 ? "" : "s") + " found in " + res.Rows + " rows of " + res.Sheets + " sheet" + (res.Sheets == 1 ? "" : "s") +
                                    " (" + res.Unchanged + " values unchanged" + (res.UnmatchedRows > 0 ? ", " + res.UnmatchedRows + " rows matched no element" : "") +
                                    (res.ReadOnlyIgnored > 0 ? ", " + res.ReadOnlyIgnored + " read-only edits ignored" : "") + ")");
            var notes = Find<TextBox>("notes_text");
            notes.Text = string.Join("\n", res.Notes);
            notes.Visibility = res.Notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Find<DataGrid>("changes_grid").ItemsSource = res.Changes;
            SetText("apply_text", "Apply " + n + " change" + (n == 1 ? "" : "s"));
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
                Written = SxRevit.Apply(doc, res.Changes);
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                SxCore.Log("apply failed: " + ex);
                SxUi.Tell(this, "Import from Excel", "The import could not be written:\n\n" + ex.Message);
                return;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            applied = true;
            foreach (SxChange ch in res.Changes) if (ch.Error == null) ch.Error = "written";
            int refused = res.Changes.Count(c => c.Error != "written");
            SxCore.Log("applied: " + Written + " written, " + refused + " refused");
            foreach (SxChange ch in res.Changes.Where(c => c.Error != "written").Take(100))
                SxCore.Log("refused: " + ch.Element + " / " + ch.Column + " = \"" + ch.New + "\": " + ch.Error);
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
