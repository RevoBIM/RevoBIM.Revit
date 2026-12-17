using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using RevoBIM.Helpers;
using RevoBIM.Tools.ParaManager;

using Binding = System.Windows.Data.Binding;
using ComboBox = System.Windows.Controls.ComboBox;
using Path = System.Windows.Shapes.Path;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;
using ContextMenu = System.Windows.Controls.ContextMenu;

namespace RevoBIM.UI.ParaManager
{
    /// <summary>The Type of Parameter list follows the row's discipline.</summary>
    public sealed class PmSpecsFor : IValueConverter
    {
        private readonly Dictionary<string, List<string>> lists;

        public PmSpecsFor(Dictionary<string, List<string>> lists)
        {
            this.lists = lists;
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            List<string> found;
            if (lists.TryGetValue(PmCore.ToText(value), out found)) return found;
            return lists.TryGetValue("Common", out found) ? found : null;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>The ParaManager window (port of pm_main.MainWindow). Modeless; Apply runs through an ExternalEvent.</summary>
    public sealed class PmWindow : PmThemed
    {
        public static PmWindow Current;

        private static readonly string[] PEdit = { "name", "disc", "ptype", "group", "scope" };
        private static readonly string[] SEdit = { "name", "ptype", "group", "desc", "user", "shown", "hide" };
        private static readonly string[] YesNo = { "Yes", "No" };

        private readonly UIApplication uiapp;
        private readonly Document doc;
        private PmProjectData data;
        private List<Rec> recs = new List<Rec>();
        private readonly Dictionary<int, Rec> byId = new Dictionary<int, Rec>();
        private readonly Dictionary<int, DataRow> rows = new Dictionary<int, DataRow>();
        private DataTable table;
        private SpFile sp;
        private readonly Dictionary<int, SpRow> spRows = new Dictionary<int, SpRow>();
        private readonly Dictionary<int, DataRow> spCells = new Dictionary<int, DataRow>();
        private DataTable spTable;
        private int nextRid = 100000;
        private int nextSp;
        private bool busy;
        private bool loading;
        private string sortCol;
        private bool sortDesc;
        private readonly Dictionary<string, List<string>> specLists = new Dictionary<string, List<string>>();
        private readonly string groupsFile;
        private readonly Dictionary<string, List<string>> categoryGroups;
        private readonly PmRunner runner;
        private readonly DispatcherTimer searchTimer;
        private List<int> spMenuRids = new List<int>();
        public bool Closed;

        public PmWindow(UIApplication uiapp, Dictionary<string, string> settings)
            : base("ParaManager.xaml", "ParaManager", settings)
        {
            this.uiapp = uiapp;
            doc = uiapp.ActiveUIDocument.Document;
            groupsFile = PmCore.GroupsPath();
            categoryGroups = PmCore.LoadCategoryGroups(groupsFile);
            runner = new PmRunner(Win.Dispatcher, OnStuck);
            runner.Event = ExternalEvent.Create(runner);
            Win.Resources["ScopeItems"] = PmLists.StringList(new[] { PmCore.Instance, PmCore.Type });
            Win.Resources["YesNoItems"] = PmLists.StringList(YesNo);
            Win.Resources["DiscList"] = new List<string>();
            Win.Resources["GroupItems"] = new List<string>();
            Win.Resources["SpTypeItems"] = new List<string>();
            Win.Resources["SpGroupItems"] = new List<string>();
            Win.Width = ParseNumber(PmCore.Get(settings, "width", "1290"), 1290);
            Win.Height = ParseNumber(PmCore.Get(settings, "height", "640"), 640);
            searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            searchTimer.Tick += (s, a) =>
            {
                searchTimer.Stop();
                Refilter();
                RefilterSp();
            };
            Wire();
            E<CheckBox>("DebugTick").IsChecked = PmCore.Get(settings, "debug") == "1";
            Log("open: " + PmCore.BuildInfo());
            Log("open: Revit " + uiapp.Application.VersionNumber + " " + uiapp.Application.VersionBuild + " | model " + doc.Title +
                (doc.IsWorkshared ? " (workshared)" : "") + " | theme " + PmCore.Get(settings, "theme") + " -> " + ThemeName);
            Reload();
            AddTypeColumn();
            foreach (string name in new[] { "ParamGrid", "CatsGrid", "SpGrid" })
            {
                // a grid column is not in the element tree, so it cannot take a DynamicResource
                var column = E<DataGrid>(name).Columns[1] as DataGridTemplateColumn;
                if (column != null) column.CellTemplate = (DataTemplate)Win.FindResource("StateCell");
            }
            EggHook.Attach(Win, () => ThemeName, E<UIElement>("Logo"));
        }

        private static double ParseNumber(string text, double fallback)
        {
            double value;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private void Log(string message)
        {
            PmCore.Log(message, Settings);
        }

        protected override bool EscapeCloses()
        {
            return false;
        }

        // ---- wiring

        private void Wire()
        {
            var clicks = new Dictionary<string, Action<object>>
            {
                { "NextBtn", s => E<RadioButton>("TabCats").IsChecked = true },
                { "PrevBtn", s => E<RadioButton>("TabParams").IsChecked = true },
                { "ApplyBtn", s => OnApply() },
                { "SaveBtn", s => OnSave() },
                { "AddParamBtn", OnAddParam },
                { "ImportExportBtn", OnImportExport },
                { "ImportExportBtn2", OnImportExport },
                { "BatchBtn", OnBatch },
                { "AssignBtn", s => OnAssign() },
                { "LoadSpBtn", s => OnLoadSp() },
                { "AddSpBtn", s => OnAddSp() },
                { "GroupsBtn", s => OnGroups() },
                { "RenameBtn", s => OnRename() },
                { "BatchSpBtn", OnBatchSp },
                { "RefreshBtn", s => OnRefresh() },
                { "TickAllP", OnTickAll },
                { "TickAllC", OnTickAll },
                { "TickAllS", OnTickAllSp },
                { "ShowExistingP", OnShowExisting },
                { "ShowExistingC", OnShowExisting },
                { "DebugTick", s => OnDebug() },
            };
            foreach (var pair in clicks)
            {
                var button = E<ButtonBase>(pair.Key);
                Action<object> handler = pair.Value;
                button.Click += (s, a) => handler(s);
            }
            foreach (string name in new[] { "TabParams", "TabCats", "TabTransfer", "TabFamilies", "TabShared" })
                E<RadioButton>(name).Checked += (s, a) => OnTab();
            foreach (string name in new[] { "SearchP", "SearchC", "SearchS" })
                E<TextBox>(name).TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => OnSearch(s));
            foreach (string name in new[] { "KindP", "KindC" })
            {
                var combo = E<ComboBox>(name);
                combo.ItemsSource = PmLists.StringList(new[] { PmCore.KindAll, PmCore.KindShared, PmCore.KindProject });
                combo.SelectedIndex = 0;
                combo.SelectionChanged += (s, a) => OnKind((ComboBox)s);
            }
            E<DataGrid>("CatsGrid").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnRowCategories));
            foreach (string name in new[] { "ParamGrid", "CatsGrid" })
                E<DataGrid>(name).Sorting += OnSortParams;
            E<DataGrid>("SpGrid").Sorting += OnSortShared;
            E<DataGrid>("SpGrid").PreviewMouseRightButtonUp += OnSpRightClick;
            Win.Closing += OnClosing;
            Win.Closed += (s, a) =>
            {
                Closed = true;
                if (Current == this) Current = null;
            };
        }

        /// <summary>Built in code: its list depends on the row, which needs a converter object.</summary>
        private void AddTypeColumn()
        {
            var factory = new FrameworkElementFactory(typeof(ComboBox));
            factory.SetValue(FrameworkElement.MarginProperty, new Thickness(1.0));
            var items = new Binding("disc") { Converter = new PmSpecsFor(specLists) };
            factory.SetBinding(ItemsControl.ItemsSourceProperty, items);
            var chosen = new Binding("ptype") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
            factory.SetBinding(Selector.SelectedItemProperty, chosen);
            factory.SetBinding(UIElement.IsEnabledProperty, new Binding("free"));
            var template = new DataTemplate { VisualTree = factory };
            var column = new DataGridTemplateColumn
            {
                Header = "Type of Parameter",
                SortMemberPath = "ptype",
                MinWidth = 120,
                Width = new DataGridLength(1.3, DataGridLengthUnitType.Star),
                CellTemplate = template,
            };
            E<DataGrid>("ParamGrid").Columns.Insert(5, column);
        }

        // ---- reading the project

        private void Reload()
        {
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                data = PmRevit.ReadProject(doc, Log);
                recs = data.Recs;
                specLists.Clear();
                foreach (var pair in data.Specs)
                    specLists[pair.Key] = pair.Value.Keys.OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal).ToList();
                Win.Resources["DiscList"] = data.Specs.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
                Win.Resources["GroupItems"] = data.Groups.Keys.OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal).ToList();
                Log("read: " + recs.Count + " parameter(s), " + data.Cats.Count + " categories, " + data.Groups.Count + " groups, " +
                    data.Specs.Count + " disciplines");
                BuildTable();
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void BuildTable()
        {
            loading = true;
            var t = PmLists.MakeTable(PmLists.Col("rid", typeof(int)), PmLists.Col("tick", typeof(bool)), PmLists.Col("state", typeof(string)),
                                      PmLists.Col("name", typeof(string)), PmLists.Col("kind", typeof(string)), PmLists.Col("disc", typeof(string)),
                                      PmLists.Col("ptype", typeof(string)), PmLists.Col("group", typeof(string)), PmLists.Col("scope", typeof(string)),
                                      PmLists.Col("cats", typeof(string)), PmLists.Col("free", typeof(bool)), PmLists.Col("vis", typeof(string)),
                                      PmLists.Col("gkey", typeof(int)));
            byId.Clear();
            rows.Clear();
            for (int rank = 0; rank < recs.Count; rank++) AddRow(t, recs[rank], rank);
            t.ColumnChanged += OnParamCell;
            table = t;
            DataView view = t.DefaultView;
            view.RowFilter = "vis = '1'";
            view.Sort = "gkey ASC";
            E<DataGrid>("ParamGrid").ItemsSource = view;
            E<DataGrid>("CatsGrid").ItemsSource = view;
            loading = false;
            Refilter();
            UpdateStatus();
        }

        private DataRow AddRow(DataTable t, Rec rec, int rank)
        {
            DataRow row = t.NewRow();
            row["rid"] = rec.Rid;
            row["tick"] = rec.Tick;
            row["state"] = rec.State();
            row["name"] = rec.Name;
            row["kind"] = rec.Kind;
            row["disc"] = rec.Disc;
            row["ptype"] = rec.Ptype;
            row["group"] = rec.Group;
            row["scope"] = rec.Scope;
            row["cats"] = PmCore.JoinCategories(rec.Cats);
            row["free"] = rec.Free;
            row["vis"] = "1";
            row["gkey"] = rank;
            t.Rows.Add(row);
            byId[rec.Rid] = rec;
            rows[rec.Rid] = row;
            return row;
        }

        private static void SetCell(DataRow row, string name, object value)
        {
            if (PmCore.ToText(row[name]) != PmCore.ToText(value)) row[name] = value;
        }

        // ---- the parameter table

        private void OnParamCell(object sender, DataColumnChangeEventArgs args)
        {
            if (loading) return;
            string name = args.Column.ColumnName;
            Rec rec;
            if (!byId.TryGetValue((int)args.Row["rid"], out rec)) return;
            if (name == "tick")
            {
                rec.Tick = (bool)args.Row["tick"];
                return;
            }
            if (!PEdit.Contains(name)) return;
            string value = PmCore.ToText(args.Row[name]);
            bool allowed = rec.Free || name == "group" || name == "scope";
            if (!allowed || (value.Length == 0 && name != "name"))
            {
                // a recycled combo can write a blank into the row it lands on
                Quiet(args.Row, name, rec.Field(name));
                return;
            }
            rec.SetField(name, value);
            if (name == "disc")
            {
                List<string> first;
                rec.Ptype = specLists.TryGetValue(value, out first) && first.Count > 0 ? first[0] : "";
                Quiet(args.Row, "ptype", rec.Ptype);
            }
            Mark(rec);
        }

        private void Quiet(DataRow row, string name, object value)
        {
            loading = true;
            try
            {
                if (PmCore.ToText(row[name]) != PmCore.ToText(value)) row[name] = value;
            }
            finally
            {
                loading = false;
            }
        }

        private void Mark(Rec rec)
        {
            Quiet(rows[rec.Rid], "state", rec.State());
            UpdateStatus();
        }

        public void UpdateStatus()
        {
            E<TextBlock>("StatusText").Text = PmCore.StatusLine(recs);
            int total = PmCore.BuildPlan(recs).Total;
            var apply = E<Button>("ApplyBtn");
            apply.IsEnabled = total > 0 && !busy;
            apply.Content = total > 0 ? "Apply (" + total + ")" : "Apply";
        }

        private void Refilter()
        {
            string kind = PmCore.ToText(E<ComboBox>("KindP").SelectedItem);
            string search = E<TextBox>("SearchP").Text;
            bool existing = E<CheckBox>("ShowExistingP").IsChecked == true;
            loading = true;
            try
            {
                foreach (Rec rec in recs)
                    SetCell(rows[rec.Rid], "vis", PmCore.RecVisible(rec, kind, search, existing) ? "1" : "0");
            }
            finally
            {
                loading = false;
            }
        }

        private List<Rec> VisibleRecs()
        {
            return recs.Where(r => PmCore.ToText(rows[r.Rid]["vis"]) == "1").ToList();
        }

        private void OnTickAll(object sender)
        {
            bool value = ((CheckBox)sender).IsChecked == true;
            foreach (Rec rec in VisibleRecs()) rows[rec.Rid]["tick"] = value;
        }

        private List<Rec> Ticked()
        {
            return VisibleRecs().Where(r => r.Tick).ToList();
        }

        private void OnKind(ComboBox sender)
        {
            ComboBox other = sender == E<ComboBox>("KindP") ? E<ComboBox>("KindC") : E<ComboBox>("KindP");
            if (other.SelectedIndex != sender.SelectedIndex) other.SelectedIndex = sender.SelectedIndex;
            Refilter();
        }

        private void OnShowExisting(object sender)
        {
            bool value = ((CheckBox)sender).IsChecked == true;
            E<CheckBox>("ShowExistingP").IsChecked = value;
            E<CheckBox>("ShowExistingC").IsChecked = value;
            Refilter();
        }

        private void OnSearch(object sender)
        {
            var p = E<TextBox>("SearchP");
            var c = E<TextBox>("SearchC");
            if (sender == p || sender == c)
            {
                TextBox other = sender == p ? c : p;
                var box = (TextBox)sender;
                if (other.Text != box.Text) other.Text = box.Text;
            }
            searchTimer.Stop();
            searchTimer.Start();
        }

        private bool NextSort(DataGridColumn column)
        {
            bool descending = sortCol == column.SortMemberPath && !sortDesc;
            sortCol = column.SortMemberPath;
            sortDesc = descending;
            try
            {
                column.SortDirection = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            }
            catch (Exception)
            {
            }
            return descending;
        }

        private void OnSortParams(object sender, DataGridSortingEventArgs args)
        {
            args.Handled = true;
            string field = args.Column.SortMemberPath;
            bool descending = NextSort(args.Column);
            Dictionary<int, int> ranks = PmCore.SortRanks(recs, r => r.Field(field), descending, r => r.IsNew);
            loading = true;
            try
            {
                for (int index = 0; index < recs.Count; index++) SetCell(rows[recs[index].Rid], "gkey", ranks[index]);
            }
            finally
            {
                loading = false;
            }
        }

        // ---- add, import, batch

        private Path Icon(string geometry, string brushKey)
        {
            return new Path { Data = Geometry.Parse(geometry), StrokeThickness = 1.6, Stroke = Palette[brushKey] };
        }

        private void OnAddParam(object sender)
        {
            ContextMenu menu = NewMenu();
            AddMenuItem(menu, "New parameter", OnAddTyped);
            AddMenuItem(menu, "From a shared parameter file", OnAddFromFile);
            OpenMenu(menu, (UIElement)sender);
        }

        private int NewRid()
        {
            nextRid++;
            return nextRid;
        }

        private void AppendRec(Rec rec)
        {
            rec.Tick = true;
            recs.Add(rec);
            AddRowLive(rec);
        }

        private void AddRowLive(Rec rec)
        {
            loading = true;
            try
            {
                AddRow(table, rec, recs.Count + 100000);
            }
            finally
            {
                loading = false;
            }
            Mark(rec);
            DataGrid grid = E<DataGrid>(E<RadioButton>("TabParams").IsChecked == true ? "ParamGrid" : "CatsGrid");
            ScrollBottom(grid);
        }

        private void ScrollBottom(DataGrid grid)
        {
            Win.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (grid.Items.Count > 0) grid.ScrollIntoView(grid.Items[grid.Items.Count - 1]);
            }));
        }

        private string DefaultGroup()
        {
            return data.Groups.ContainsKey("Other") ? "Other" : data.Groups.Keys.OrderBy(k => k, StringComparer.Ordinal).First();
        }

        private void OnAddTyped()
        {
            string name = PmCore.NextFreeName(recs.Select(r => r.Name));
            Dictionary<string, Dictionary<string, ForgeTypeId>> lists = data.Specs;
            string disc = lists.ContainsKey("Common") ? "Common" : lists.Keys.OrderBy(k => k, StringComparer.Ordinal).First();
            string ptype = lists[disc].ContainsKey("Text") ? "Text" : lists[disc].Keys.OrderBy(k => k, StringComparer.Ordinal).First();
            var rec = new Rec(NewRid(), name, PmCore.KindShared, disc, ptype, DefaultGroup(), PmCore.Instance, Array.Empty<string>(), source: "typed");
            AppendRec(rec);
            Log("add: typed " + name + " (" + disc + " / " + ptype + ")");
        }

        private void OnAddFromFile()
        {
            if (!doc.IsValidObject)
            {
                PmDialog.Tell(this, "Add from Shared Parameter File", "That model is no longer open.");
                return;
            }
            string path = PmCore.ToText(doc.Application.SharedParametersFilename);
            var guids = new HashSet<string>(recs.Where(r => r.Guid.Length > 0).Select(r => r.Guid.ToLowerInvariant()));
            var names = new HashSet<string>(recs.Select(r => r.Name.ToLowerInvariant()));
            PmPickParamsWindow window;
            try
            {
                window = new PmPickParamsWindow(this, path, guids, names);
            }
            catch (Exception error)
            {
                PmDialog.Tell(this, "Add from Shared Parameter File", "Could not read the file.\n\n" + error.Message);
                return;
            }
            if (window.Show() == null || window.Chosen == null || window.Chosen.Count == 0) return;
            string source = window.PathChosen;
            string group = DefaultGroup();
            List<string> common;
            specLists.TryGetValue("Common", out common);
            foreach (SpRow row in window.Chosen)
            {
                string label = PmSpFile.TypeLabel(row.Dtype);
                if (common != null && !common.Contains(label)) common.Add(label);
                AppendRec(new Rec(NewRid(), row.Name, PmCore.KindShared, "Common", label, group, PmCore.Instance, Array.Empty<string>(),
                                  guid: row.Guid, source: "file", spPath: source));
            }
            Log("add: " + window.Chosen.Count + " from " + source);
        }

        private void OnImportExport(object sender)
        {
            ContextMenu menu = NewMenu();
            AddMenuItem(menu, "Export to Excel", OnExport);
            AddMenuItem(menu, "Import from Excel", OnImport);
            OpenMenu(menu, (UIElement)sender);
        }

        private void OnExport()
        {
            var dialog = new SaveFileDialog { Filter = "Excel workbook (*.xlsx)|*.xlsx", FileName = "ParaManager parameters.xlsx" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                PmXlsx.WriteFile(dialog.FileName, PmCore.ExportRows(recs));
                Say("Exported to " + dialog.FileName);
                Log("export: " + dialog.FileName);
            }
            catch (Exception error)
            {
                PmDialog.Tell(this, "Export", "Could not write the file.\n\n" + error.Message);
            }
        }

        private void OnImport()
        {
            var dialog = new OpenFileDialog { Filter = "Excel workbook (*.xlsx)|*.xlsx" };
            if (dialog.ShowDialog() != true) return;
            List<List<string>> sheet;
            try
            {
                sheet = PmXlsx.ReadFile(dialog.FileName);
            }
            catch (Exception error)
            {
                PmDialog.Tell(this, "Import", "Could not read the file.\n\n" + error.Message);
                return;
            }
            List<string> notes;
            List<PmCore.ImportChange> changes = PmCore.PlanImport(sheet, recs, data.Groups.Keys, data.Cats.Keys, out notes);
            Log("import: " + dialog.FileName + " | " + changes.Count + " change(s), " + notes.Count + " note(s)");
            var text = new List<string> { changes.Count + " parameter(s) will be staged. Nothing is written until Apply." };
            text.AddRange(notes.Take(60));
            if (!PmDialog.Ask(this, "Import", string.Join("\n", text), "Stage")) return;
            foreach (PmCore.ImportChange change in changes)
            {
                DataRow row = rows[change.Rec.Rid];
                SetCell(row, "group", change.Group);
                SetCell(row, "scope", change.Scope);
                SetCats(change.Rec, change.Cats);
            }
        }

        private void OnBatch(object sender)
        {
            ContextMenu menu = NewMenu();
            AddMenuItem(menu, "Set Group Under", OnBatchGroup);
            AddMenuItem(menu, "Set to Instance", () => SetScope(PmCore.Instance));
            AddMenuItem(menu, "Set to Type", () => SetScope(PmCore.Type));
            AddMenuItem(menu, "Delete", OnBatchDelete);
            AddMenuItem(menu, "Restore", OnBatchRestore);
            OpenMenu(menu, (UIElement)sender);
        }

        private List<Rec> NeedTicked()
        {
            List<Rec> ticked = Ticked();
            if (ticked.Count == 0) Say("Tick some parameters first");
            return ticked;
        }

        private void OnBatchGroup()
        {
            List<Rec> ticked = NeedTicked();
            if (ticked.Count == 0) return;
            List<string> names = data.Groups.Keys.OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal).ToList();
            string group = PmDialog.AskChoice(this, "Group Under", "Group " + ticked.Count + " parameter(s) under:", names);
            if (string.IsNullOrEmpty(group)) return;
            foreach (Rec rec in ticked) rows[rec.Rid]["group"] = group;
        }

        private void SetScope(string scope)
        {
            foreach (Rec rec in NeedTicked()) rows[rec.Rid]["scope"] = scope;
        }

        private void OnBatchDelete()
        {
            foreach (Rec rec in NeedTicked())
            {
                if (rec.IsNew) RemoveRec(rec);
                else
                {
                    rec.Deleted = true;
                    Mark(rec);
                }
            }
        }

        private void RemoveRec(Rec rec)
        {
            recs.Remove(rec);
            DataRow row = rows[rec.Rid];
            rows.Remove(rec.Rid);
            byId.Remove(rec.Rid);
            loading = true;
            try
            {
                table.Rows.Remove(row);
            }
            finally
            {
                loading = false;
            }
            UpdateStatus();
        }

        private void OnBatchRestore()
        {
            foreach (Rec rec in NeedTicked())
            {
                rec.Deleted = false;
                Mark(rec);
            }
        }

        // ---- categories

        private void OnAssign()
        {
            List<Rec> chosen = Ticked();
            if (chosen.Count == 0) chosen = SelectedRecs();
            if (chosen.Count == 0)
            {
                Say("Tick some parameters first");
                return;
            }
            EditCategories(chosen);
        }

        private List<Rec> SelectedRecs()
        {
            var output = new List<Rec>();
            foreach (object item in E<DataGrid>("CatsGrid").SelectedItems)
            {
                var view = item as DataRowView;
                Rec rec;
                if (view != null && byId.TryGetValue((int)view["rid"], out rec)) output.Add(rec);
            }
            return output;
        }

        private void OnRowCategories(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            if (button == null || PmCore.ToText(button.Tag) != "cats") return;
            var view = button.DataContext as DataRowView;
            Rec rec;
            if (view == null || !byId.TryGetValue((int)view["rid"], out rec)) return;
            List<Rec> selected = SelectedRecs();
            EditCategories(selected.Contains(rec) && selected.Count > 1 ? selected : new List<Rec> { rec });
        }

        private void EditCategories(List<Rec> chosen)
        {
            var window = new PmCategoriesWindow(this, data.Cats.Keys.ToList(), chosen.Select(r => r.Cats).ToList(), categoryGroups, groupsFile);
            if (window.Show() == null) return;
            foreach (Rec rec in chosen) SetCats(rec, PmCore.ApplyCategoryChoice(rec.Cats, window.Ticked, window.Cleared));
            Log("categories: " + chosen.Count + " parameter(s), " + window.Ticked.Count + " ticked, " + window.Cleared.Count + " cleared");
        }

        private void SetCats(Rec rec, IEnumerable<string> cats)
        {
            rec.Cats = new HashSet<string>(cats);
            Quiet(rows[rec.Rid], "cats", PmCore.JoinCategories(rec.Cats));
            Mark(rec);
        }

        // ---- apply

        private void SetProgress(int done, int total)
        {
            int percent = (int)(100.0 * done / Math.Max(1, total));
            E<ProgressBar>("ProgBar").Value = percent;
            E<TextBlock>("ProgText").Text = "Completed " + percent + "%";
        }

        private void SetBusy(bool flag)
        {
            busy = flag;
            E<FrameworkElement>("Content").IsEnabled = !flag;
            E<Button>("ApplyBtn").IsEnabled = !flag;
            E<Button>("NextBtn").IsEnabled = !flag;
            E<Button>("PrevBtn").IsEnabled = !flag;
        }

        private void Say(string text)
        {
            E<TextBlock>("StatusText").Text = text;
        }

        private void OnStuck()
        {
            SetBusy(false);
            Say("Revit is busy: finish what is open in Revit and the change will run");
            Log("apply: watchdog - Revit has not run the request after 20 s");
        }

        private void OnApply()
        {
            if (busy) return;
            List<string> errors = PmCore.ValidatePlan(recs);
            if (errors.Count > 0)
            {
                PmDialog.Tell(this, "Before Apply", string.Join("\n", errors.Take(60)));
                return;
            }
            PmCore.Plan plan = PmCore.BuildPlan(recs);
            List<string> lines = PmCore.PlanLines(plan);
            if (!PmDialog.Ask(this, "Apply", string.Join("\n", lines), "Apply")) return;
            Log("apply: " + string.Join(" | ", lines) + " | create: " + string.Join(", ", plan.Create.Select(r => r.Name + " [" + r.Source + ", " + r.Scope +
                ", " + r.Group + ", " + r.Cats.Count + " cats]")) + " | modify: " + string.Join(", ", plan.Modify.Select(r => r.Name +
                (r.NeedsRebind() ? " (rebind)" : " (group)"))) + " | delete: " + string.Join(", ", plan.Delete.Select(r => r.Name)));
            SetBusy(true);
            SetProgress(0, 1);
            Document d = doc;
            PmProjectData current = data;
            if (!runner.Submit(app => PmRevit.ApplyPlan(d, plan, current, SetProgress, Log), AfterApply))
            {
                SetBusy(false);
                Say("Revit refused the request, try again");
                Log("apply: Raise() refused");
            }
        }

        private void AfterApply(PmApplyResult result)
        {
            SetBusy(false);
            Log("Apply: " + result);
            if (!doc.IsValidObject)
            {
                PmDialog.Tell(this, "Apply", "That model is no longer open, so there was nothing to write to.");
                return;
            }
            Reload();
            if (result.Failed.Count > 0)
                PmDialog.Tell(this, "Apply", result.Landed + " change(s) landed.\n\n" +
                                            string.Join("\n", result.Failed.Take(60).Select(f => f.Key + ": " + f.Value)));
            SetProgress(1, 1);
            Say(result.Landed + " change(s) applied. " + PmCore.StatusLine(recs));
        }

        // ---- tabs

        private void OnTab()
        {
            var panels = new[]
            {
                new[] { "TabParams", "PanelParams" }, new[] { "TabCats", "PanelCats" }, new[] { "TabTransfer", "PanelTransfer" },
                new[] { "TabFamilies", "PanelFamilies" }, new[] { "TabShared", "PanelShared" },
            };
            foreach (string[] pair in panels)
            {
                var element = E<UIElement>(pair[1]);
                if (element != null) element.Visibility = E<RadioButton>(pair[0]).IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            }
            bool project = E<RadioButton>("TabParams").IsChecked == true || E<RadioButton>("TabCats").IsChecked == true;
            bool shared = E<RadioButton>("TabShared").IsChecked == true;
            Show(E<UIElement>("ApplyBtn"), project);
            Show(E<UIElement>("NextBtn"), E<RadioButton>("TabParams").IsChecked == true);
            Show(E<UIElement>("PrevBtn"), E<RadioButton>("TabCats").IsChecked == true);
            Show(E<UIElement>("SaveBtn"), shared);
            if (shared) UpdateSpStatus();
            else if (project) UpdateStatus();
            else Say("");
        }

        private static void Show(UIElement element, bool flag)
        {
            element.Visibility = flag ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- shared editor

        private void OnLoadSp()
        {
            if (!DiscardOk()) return;
            var dialog = new OpenFileDialog { Filter = "Shared parameter files (*.txt)|*.txt|All files (*.*)|*.*" };
            string folder = PmCore.Get(Settings, "last_sp_folder");
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) dialog.InitialDirectory = folder;
            if (dialog.ShowDialog() != true) return;
            Settings["last_sp_folder"] = System.IO.Path.GetDirectoryName(dialog.FileName);
            LoadSp(dialog.FileName);
        }

        private bool DiscardOk()
        {
            if (sp == null || !sp.IsDirty()) return true;
            return PmDialog.Ask(this, "Shared Editor", "Discard the edits that have not been saved?", "Discard");
        }

        private void LoadSp(string path)
        {
            SpFile loaded;
            try
            {
                loaded = PmSpFile.ParseBytes(File.ReadAllBytes(path));
            }
            catch (Exception error)
            {
                PmDialog.Tell(this, "Load SP File", "Could not read the file.\n\n" + error.Message);
                return;
            }
            if (loaded.Cols.Count == 0)
            {
                PmDialog.Tell(this, "Load SP File", "That is not a shared parameter file: no *PARAM line.");
                return;
            }
            loaded.Path = path;
            Log("shared: loaded " + path + " | " + loaded.Rows.Count + " parameter(s), " + loaded.Groups.Count + " group(s), " +
                loaded.Encoding.WebName + (loaded.Bom.Length > 0 ? " with BOM" : "") + ", " + (loaded.Newline == "\r\n" ? "CRLF" : "LF") +
                " | columns " + string.Join(",", loaded.Cols));
            SetSp(loaded);
        }

        private void SetSp(SpFile file)
        {
            sp = file;
            FillSpLists();
            loading = true;
            spTable = PmLists.MakeTable(PmLists.Col("rid", typeof(int)), PmLists.Col("tick", typeof(bool)), PmLists.Col("state", typeof(string)),
                                        PmLists.Col("name", typeof(string)), PmLists.Col("ptype", typeof(string)), PmLists.Col("group", typeof(string)),
                                        PmLists.Col("desc", typeof(string)), PmLists.Col("user", typeof(string)), PmLists.Col("shown", typeof(string)),
                                        PmLists.Col("guid", typeof(string)), PmLists.Col("hide", typeof(string)), PmLists.Col("vis", typeof(string)),
                                        PmLists.Col("gkey", typeof(int)));
            spRows.Clear();
            spCells.Clear();
            nextSp = 0;
            foreach (SpRow row in sp.Rows) AddSpCell(row);
            spTable.ColumnChanged += OnSpCell;
            DataView view = spTable.DefaultView;
            view.RowFilter = "vis = '1'";
            view.Sort = "gkey ASC";
            E<DataGrid>("SpGrid").ItemsSource = view;
            loading = false;
            E<CheckBox>("TickAllS").IsChecked = true;
            foreach (string name in new[] { "GroupsBtn", "RenameBtn", "BatchSpBtn" }) E<Button>(name).IsEnabled = true;
            E<Button>("RefreshBtn").IsEnabled = !string.IsNullOrEmpty(sp.Path);
            RefilterSp();
            UpdateSpStatus();
        }

        private void FillSpLists()
        {
            var tokens = PmSpFile.SpTypes.Select(t => t[0]).ToList();
            var labels = tokens.Select(PmSpFile.TypeLabel).ToList();
            foreach (SpRow row in sp.Rows)
            {
                if (tokens.Contains(row.Dtype)) continue;
                tokens.Add(row.Dtype);
                labels.Add(PmSpFile.TypeLabel(row.Dtype));
            }
            Win.Resources["SpTypeItems"] = labels;
            Win.Resources["SpGroupItems"] = sp.Groups.Select(g => g.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        private DataRow AddSpCell(SpRow row)
        {
            int rid = nextSp++;
            DataRow cell = spTable.NewRow();
            cell["rid"] = rid;
            cell["gkey"] = rid;
            cell["vis"] = "1";
            FillSpCell(cell, row);
            spTable.Rows.Add(cell);
            spRows[rid] = row;
            spCells[rid] = cell;
            return cell;
        }

        private static string YesNoOf(string flag)
        {
            return flag == PmSpFile.Yes ? "Yes" : "No";
        }

        private static string FlagOf(string text)
        {
            return text == "Yes" ? PmSpFile.Yes : PmSpFile.No;
        }

        private void FillSpCell(DataRow cell, SpRow row)
        {
            cell["tick"] = row.Tick;
            cell["state"] = row.State();
            cell["name"] = row.Name;
            cell["ptype"] = PmSpFile.TypeLabel(row.Dtype);
            cell["group"] = sp.GroupName(row.GroupId);
            cell["desc"] = row.Desc;
            cell["user"] = YesNoOf(row.User);
            cell["shown"] = YesNoOf(row.Visible);
            cell["guid"] = row.Guid;
            cell["hide"] = YesNoOf(row.Hide);
        }

        private void OnSpCell(object sender, DataColumnChangeEventArgs args)
        {
            if (loading) return;
            string name = args.Column.ColumnName;
            SpRow row;
            if (!spRows.TryGetValue((int)args.Row["rid"], out row)) return;
            if (name == "tick")
            {
                row.Tick = (bool)args.Row["tick"];
                return;
            }
            if (!SEdit.Contains(name)) return;
            string value = PmCore.ToText(args.Row[name]);
            if (value.Length == 0 && name != "name" && name != "desc")
            {
                loading = true;
                FillSpCell(args.Row, row);
                loading = false;
                return;
            }
            switch (name)
            {
                case "name": row.Name = value; break;
                case "desc": row.Desc = value; break;
                case "ptype": row.Dtype = PmSpFile.TypeToken(value); break;
                case "group": row.GroupId = sp.GroupId(value); break;
                case "user": row.User = FlagOf(value); break;
                case "shown": row.Visible = FlagOf(value); break;
                case "hide": row.Hide = FlagOf(value); break;
            }
            SpMark(args.Row, row);
        }

        private void SpMark(DataRow cell, SpRow row)
        {
            Quiet(cell, "state", row.State());
            UpdateSpStatus();
        }

        private void UpdateSpStatus()
        {
            if (sp == null)
            {
                Say("Load a shared parameter file, or press Add Parameter to start a new one");
                E<Button>("SaveBtn").IsEnabled = false;
                return;
            }
            string text = "File contains " + sp.LiveRows().Count + " Shared Parameters";
            bool dirty = sp.IsDirty();
            Say(text + (dirty ? " | edits not saved" : ""));
            E<Button>("SaveBtn").IsEnabled = dirty;
        }

        private void RefilterSp()
        {
            if (sp == null) return;
            string search = E<TextBox>("SearchS").Text;
            loading = true;
            try
            {
                foreach (var pair in spRows)
                {
                    SpRow row = pair.Value;
                    bool match = PmCore.WordsMatch(search, new object[] { row.Name, PmSpFile.TypeLabel(row.Dtype), sp.GroupName(row.GroupId), row.Desc, row.Guid });
                    SetCell(spCells[pair.Key], "vis", match ? "1" : "0");
                }
            }
            finally
            {
                loading = false;
            }
        }

        private void OnTickAllSp(object sender)
        {
            bool value = ((CheckBox)sender).IsChecked == true;
            foreach (int rid in spRows.Keys.ToList())
                if (PmCore.ToText(spCells[rid]["vis"]) == "1") spCells[rid]["tick"] = value;
        }

        private List<int> SpTicked()
        {
            return spRows.Keys.OrderBy(r => r).Where(r => spRows[r].Tick && PmCore.ToText(spCells[r]["vis"]) == "1").ToList();
        }

        private void OnSortShared(object sender, DataGridSortingEventArgs args)
        {
            args.Handled = true;
            if (sp == null) return;
            string field = args.Column.SortMemberPath;
            bool descending = NextSort(args.Column);
            List<DataRow> cells = spRows.Keys.OrderBy(r => r).Select(r => spCells[r]).ToList();
            Dictionary<int, int> ranks = PmCore.SortRanks(cells, c => PmCore.ToText(c[field]), descending, c => PmCore.ToText(c["state"]) == "new");
            loading = true;
            try
            {
                for (int index = 0; index < cells.Count; index++) SetCell(cells[index], "gkey", ranks[index]);
            }
            finally
            {
                loading = false;
            }
        }

        private void AppendSp(SpRow row)
        {
            loading = true;
            try
            {
                DataRow cell = AddSpCell(row);
                cell["gkey"] = spRows.Count + 100000;
            }
            finally
            {
                loading = false;
            }
            UpdateSpStatus();
            ScrollBottom(E<DataGrid>("SpGrid"));
        }

        private void OnAddSp()
        {
            if (sp == null) SetSp(PmSpFile.Blank());
            if (sp.Groups.Count == 0)
            {
                sp.AddGroup("General");
                FillSpLists();
            }
            string name = PmCore.NextFreeName(sp.LiveRows().Select(r => r.Name));
            AppendSp(PmSpFile.AddRow(sp, name, sp.Groups[0].Gid));
        }

        private void OnGroups()
        {
            new PmGroupsWindow(this, sp).Show();
            FillSpLists();
            loading = true;
            try
            {
                foreach (var pair in spRows)
                {
                    SetCell(spCells[pair.Key], "group", sp.GroupName(pair.Value.GroupId));
                    SetCell(spCells[pair.Key], "state", pair.Value.State());
                }
            }
            finally
            {
                loading = false;
            }
            UpdateSpStatus();
        }

        private void OnRename()
        {
            List<int> rids = SpTicked();
            if (rids.Count == 0)
            {
                Say("Tick some parameters first");
                return;
            }
            var window = new PmRenameWindow(this, rids.Select(r => spRows[r].Name).ToList());
            if (window.Show() == null) return;
            foreach (int rid in rids)
                SetCell(spCells[rid], "name", PmCore.RenamePreview(spRows[rid].Name, window.Find, window.Replace, window.PrefixText, window.SuffixText));
        }

        private void OnRefresh()
        {
            if (DiscardOk() && sp != null && !string.IsNullOrEmpty(sp.Path)) LoadSp(sp.Path);
        }

        private void OnBatchSp(object sender)
        {
            ContextMenu menu = NewMenu();
            AddMenuItem(menu, "Set Group", () => SpSet("group", "Group", sp.Groups.Select(g => g.Name).OrderBy(n => n, StringComparer.Ordinal).ToList()));
            AddMenuItem(menu, "Set User Modifiable", () => SpSet("user", "User Modifiable", YesNo));
            AddMenuItem(menu, "Set Visibility", () => SpSet("shown", "Visibility", YesNo));
            AddMenuItem(menu, "Set Hide When No Value", () => SpSet("hide", "Hide When No Value", YesNo));
            AddMenuItem(menu, "Duplicate", () => SpDuplicate(SpTicked()));
            AddMenuItem(menu, "New Guid", () => SpNewGuid(SpTicked()));
            AddMenuItem(menu, "Delete", () => SpDelete(SpTicked()));
            OpenMenu(menu, (UIElement)sender);
        }

        private void SpSet(string column, string title, IList<string> choices)
        {
            List<int> rids = SpTicked();
            if (rids.Count == 0)
            {
                Say("Tick some parameters first");
                return;
            }
            string value = PmDialog.AskChoice(this, title, "Set " + rids.Count + " parameter(s) to:", choices);
            if (string.IsNullOrEmpty(value)) return;
            foreach (int rid in rids) SetCell(spCells[rid], column, value);
        }

        private void SpDuplicate(List<int> rids)
        {
            foreach (int rid in rids) AppendSp(PmSpFile.Duplicate(sp, spRows[rid]));
        }

        private void SpNewGuid(List<int> rids)
        {
            foreach (int rid in rids)
            {
                SpRow row = spRows[rid];
                row.Guid = PmSpFile.NewGuid();
                Quiet(spCells[rid], "guid", row.Guid);
                SpMark(spCells[rid], row);
            }
        }

        private void SpDelete(List<int> rids)
        {
            foreach (int rid in rids)
            {
                SpRow row = spRows[rid];
                if (row.Item == null)
                {
                    sp.Rows.Remove(row);
                    loading = true;
                    try
                    {
                        spTable.Rows.Remove(spCells[rid]);
                        spCells.Remove(rid);
                    }
                    finally
                    {
                        loading = false;
                    }
                    spRows.Remove(rid);
                }
                else
                {
                    row.Deleted = true;
                    SpMark(spCells[rid], row);
                }
            }
            UpdateSpStatus();
        }

        private void SpRestore(List<int> rids)
        {
            foreach (int rid in rids)
            {
                spRows[rid].Deleted = false;
                SpMark(spCells[rid], spRows[rid]);
            }
        }

        /// <summary>Handled on the button coming up, which is when Windows opens a context menu.</summary>
        private void OnSpRightClick(object sender, MouseButtonEventArgs args)
        {
            DependencyObject node = args.OriginalSource as DependencyObject;
            DataGridRow row = null;
            while (node != null)
            {
                row = node as DataGridRow;
                if (row != null) break;
                try
                {
                    node = VisualTreeHelper.GetParent(node);
                }
                catch (Exception)
                {
                    node = null;
                }
            }
            if (row == null || sp == null) return;
            var item = row.Item as DataRowView;
            if (item == null) return;
            args.Handled = true;
            int rid = (int)item["rid"];
            DataGrid grid = E<DataGrid>("SpGrid");
            var rids = new List<int> { rid };
            if (row.IsSelected && grid.SelectedItems.Count > 1)
                rids = grid.SelectedItems.OfType<DataRowView>().Select(v => (int)v["rid"]).ToList();
            spMenuRids = rids;
            ContextMenu menu = NewMenu();
            AddMenuItem(menu, "Duplicate Parameter", () => SpDuplicate(spMenuRids), Icon("M0,4 H9 V13 H0 Z M4,4 V0 H13 V9 H9", "Text"));
            if (spRows[rid].Deleted)
                AddMenuItem(menu, "Restore Parameter", () => SpRestore(spMenuRids), Icon("M2,7 L6,11 L13,2", "Green"));
            else
                AddMenuItem(menu, "Delete Parameter", () => SpDelete(spMenuRids), Icon("M1,1 L12,12 M12,1 L1,12", "Red"));
            AddMenuItem(menu, "New Guid", () => SpNewGuid(spMenuRids),
                        Icon("M6.5,0 A6.5,6.5 0 1 0 6.5,13 A6.5,6.5 0 1 0 6.5,0 M4,4 V9 M7,4 V9 H8 A2.5,2.5 0 0 0 8,4 Z", "Text"));
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        /// <summary>Nothing reaches a file until here. The file is rebuilt as it came in, plus the edits.</summary>
        private void OnSave()
        {
            E<Button>("SaveBtn").Focus();
            List<string> errors, warnings;
            PmSpFile.Validate(sp, PmCore.NameProblem, out errors, out warnings);
            if (errors.Count > 0)
            {
                PmDialog.Tell(this, "Before Saving", string.Join("\n", errors.Take(60)));
                return;
            }
            if (warnings.Count > 0 && !PmDialog.Ask(this, "Save", string.Join("\n", warnings.Take(60)), "Continue")) return;
            var dialog = new SaveFileDialog { Filter = "Shared parameter files (*.txt)|*.txt|All files (*.*)|*.*", OverwritePrompt = true };
            if (!string.IsNullOrEmpty(sp.Path))
            {
                dialog.InitialDirectory = System.IO.Path.GetDirectoryName(sp.Path);
                dialog.FileName = System.IO.Path.GetFileName(sp.Path);
            }
            else
            {
                dialog.FileName = "Shared Parameters.txt";
            }
            if (dialog.ShowDialog() != true) return;
            string path = dialog.FileName;
            try
            {
                byte[] bytes = PmSpFile.ToBytes(sp);
                SpFile check = PmSpFile.ParseBytes(bytes);
                if (check.Rows.Count != sp.LiveRows().Count)
                    throw new InvalidOperationException("the rebuilt file does not read back with the same parameters");
                if (File.Exists(path)) File.WriteAllBytes(path + ".bak", File.ReadAllBytes(path));
                File.WriteAllBytes(path, bytes);
                Log("shared: saved " + path + " | " + check.Rows.Count + " parameter(s), " + bytes.Length + " bytes");
            }
            catch (Exception error)
            {
                PmDialog.Tell(this, "Save", "Could not write the file. Your edits are still here.\n\n" + error.Message);
                Log("shared: save failed: " + error);
                return;
            }
            LoadSp(path);
            Say("Saved " + path + ". File contains " + sp.LiveRows().Count + " Shared Parameters");
        }

        // ---- closing

        private void OnClosing(object sender, CancelEventArgs args)
        {
            int count = PmCore.BuildPlan(recs).Total;
            bool unsaved = sp != null && sp.IsDirty();
            if (count > 0 || unsaved)
            {
                if (Drawer.Parked) Drawer.Expand(true);
                if (!PmDialog.Ask(this, "ParaManager", "Close without applying or saving your edits?", "Close"))
                {
                    args.Cancel = true;
                    return;
                }
            }
            if (!Drawer.Parked && FullSaved == null)
            {
                Settings["width"] = ((int)Win.ActualWidth).ToString(CultureInfo.InvariantCulture);
                Settings["height"] = ((int)Win.ActualHeight).ToString(CultureInfo.InvariantCulture);
            }
            PmCore.SaveSettings(PmCore.SettingsPath(), Settings);
            Log("close");
        }

        private void OnDebug()
        {
            Settings["debug"] = E<CheckBox>("DebugTick").IsChecked == true ? "1" : "0";
            PmCore.SaveSettings(PmCore.SettingsPath(), Settings);
            if (Settings["debug"] == "1") Log("debug: on | " + PmCore.BuildInfo());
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

        public void Show()
        {
            RevoChrome.OwnToRevit(Win, uiapp);
            UpdateStatus();
            Win.Show();
        }
    }
}
