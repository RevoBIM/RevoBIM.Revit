using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.StyleManager;

using static RevoBIM.Tools.StyleManager.SmCore;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;
using Binding = System.Windows.Data.Binding;
using Control = System.Windows.Controls.Control;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.StyleManager
{
    /// <summary>A duplicate rule a tab offers: the key it compares, its label, ticked by default.</summary>
    public sealed class SmDupRule
    {
        public string Key, Label;
        public bool Ticked;

        public SmDupRule(string key, string label, bool ticked)
        {
            Key = key;
            Label = label;
            Ticked = ticked;
        }
    }

    /// <summary>
    /// One tab (BasePanel): the table, staging, in-place editing (one row or every highlighted row), duplicate
    /// groups and rules, bulk rename, merge, delete, Excel round trip and the Revit dialog hand-off. Each tab
    /// subclass says what it reads and writes.
    /// </summary>
    public abstract partial class SmPanel
    {
        // ---------------------------------------------------------------- what a tab is
        public abstract string Key { get; }
        public abstract string TabTitle { get; }
        public virtual string NavLabel { get { return null; } }
        public virtual bool AllowDuplicates { get { return true; } }
        public virtual IList<SmDupRule> DupRules { get { return Array.Empty<SmDupRule>(); } }
        public virtual IList<SmField> Fields { get { return null; } }
        public virtual string GroupColumn { get { return null; } }
        public virtual bool HeaderRows { get { return false; } }
        public virtual string IconFile { get { return ""; } }
        public virtual string Thing { get { return "style"; } }
        public virtual string SheetName { get { return "Styles"; } }
        public abstract IList<SmCol> Columns { get; }
        public virtual IList<Tuple<string, string>> ExcelNotes { get { return Array.Empty<Tuple<string, string>>(); } }
        /// <summary>(PostableCommand names, dialog captions), or null where Revit has no dialog to open.</summary>
        public virtual Tuple<string[], string[]> RevitDialogs { get { return null; } }
        public virtual string DeleteWarning { get { return "These styles will be deleted."; } }
        public virtual bool NeedsAnalysis { get { return false; } }

        // ---------------------------------------------------------------- state
        protected readonly SmWindow App;
        public List<SmRow> Rows = new List<SmRow>();
        public List<DupGroupView> Groups = new List<DupGroupView>();
        public Dictionary<long, SmChange> Pending = new Dictionary<long, SmChange>();
        public List<SmNewFilter> PendingNew = new List<SmNewFilter>();
        public HashSet<long> ChangedIds = new HashSet<long>();
        protected DataTable Table;
        protected readonly GroupRegistry Registry = new GroupRegistry();
        protected readonly GroupRegistry FamilyRegistry = new GroupRegistry();
        bool _sortByGroup;
        public bool Loaded;
        readonly HashSet<string> _collapsed = new HashSet<string>(StringComparer.Ordinal);
        HashSet<long> _clickSelection = new HashSet<long>();
        Tuple<long, string, List<long>> _editSession;
        int _leadingColumns;
        /// <summary>The model the rows were read from: their ids are only written back to that one.</summary>
        internal Document ReadDoc;
        Dictionary<long, SmRow> _rowIndex = new Dictionary<long, SmRow>();
        HashSet<string> _pickedGroups = new HashSet<string>(StringComparer.Ordinal);
        bool _batch;
        string _lastBlock = "";
        public List<string> ArrowheadNames;
        public List<string> PatternNames;
        List<MenuItem> _ruleItems = new List<MenuItem>();
        MenuItem _mnuRename, _mnuGroup, _mnuMerge, _mnuDelete;

        public readonly FrameworkElement Root;
        protected readonly DataGrid Grid;

        /// <summary>A duplicate (or category) group as the legend shows it.</summary>
        public sealed class DupGroupView
        {
            public string Label, Colour, Signature, Key = "";
            public int Count;
            public List<long> Members = new List<long>();
            public List<string> Names = new List<string>();
        }

        protected SmPanel(SmWindow app)
        {
            App = app;
            string stage = "parsing the panel layout";
            try
            {
                Root = SmUi.Load<FrameworkElement>("Panel.xaml");
                stage = "finding the table in the layout";
                Grid = Find<DataGrid>("Grid");
                if (Grid == null) throw new Exception("the layout has no control named Grid");
                stage = "building the columns";
                BuildColumns();
                stage = "wiring the controls";
                Wire();
            }
            catch (Exception ex)
            {
                throw new Exception(GetType().Name + " failed while " + stage + ": " + ex.Message, ex);
            }
        }

        // ---------------------------------------------------------------- plumbing
        public T Find<T>(string name) where T : class
        {
            return Root.FindName(name) as T;
        }

        public object Find(string name)
        {
            return Root.FindName(name);
        }

        protected void Log(string message) { App.Log(message); }
        protected void Debug(string message) { App.Debug(message); }
        protected void Post(string message) { App.Post(message); }
        protected void PostMany(IEnumerable<string> lines) { App.PostMany(lines); }
        protected void LogMany(IEnumerable<string> lines) { App.LogMany(lines); }
        protected void Progress(int done, int total, string text = "") { App.PostProgress(done, total, text); }
        protected bool ConfirmLongRun(string what) { return App.ConfirmLongRun(what); }

        /// <summary>ui_safe: a handler's failure is logged, never thrown into Revit's UI thread.</summary>
        protected void Safe(string name, Action body)
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                try
                {
                    Log("ERROR in " + name + ": " + ex.Message);
                    Log(ex.ToString());
                }
                catch (Exception)
                {
                }
            }
        }

        public SmCol ColumnByName(string name)
        {
            return Columns.FirstOrDefault(c => c.Name == name);
        }

        public SmRow RowById(long rid)
        {
            SmRow r;
            return _rowIndex.TryGetValue(rid, out r) ? r : null;
        }

        public virtual bool CanEdit(SmRow row, SmCol col)
        {
            if (!col.Edit) return false;
            if (col.Name == "Name") return !row.Builtin;
            if (row.Complex || row.Builtin) return false;
            if (row.Editable != null) return row.Editable.Contains(col.Name);
            return true;
        }

        static DataRowView ItemOf(object o)
        {
            return o as DataRowView;
        }

        static string Cell(object item, string column)
        {
            var v = ItemOf(item);
            if (v == null) return "";
            try { return S(v[column] is DBNull ? "" : v[column]); } catch (Exception) { return ""; }
        }

        static bool IsHeader(object item)
        {
            return Cell(item, "RowKind") == "header";
        }

        static bool TryId(object item, out long id)
        {
            return long.TryParse(Cell(item, "ElemId"), System.Globalization.NumberStyles.Integer, Inv, out id);
        }

        void BuildColumns()
        {
            _leadingColumns = 0;
            if (AllowDuplicates || GroupColumn != null)
            {
                try
                {
                    var chip = new DataGridTemplateColumn
                    {
                        Header = AllowDuplicates ? "Dup" : "Grp",
                        Width = new DataGridLength(58),
                        SortMemberPath = "Group",
                        IsReadOnly = true,
                        CellTemplate = SmUi.Load<DataTemplate>("Chip.xaml"),
                    };
                    Grid.Columns.Add(chip);
                    _leadingColumns++;
                }
                catch (Exception ex)
                {
                    App.StartupNote(GetType().Name + ": colour column skipped - " + ex.Message);
                }
            }
            try
            {
                Grid.Columns.Add(new DataGridTextColumn
                {
                    Header = "Chg",
                    Width = new DataGridLength(62),
                    IsReadOnly = true,
                    Binding = new Binding("Changed"),
                });
                _leadingColumns++;
            }
            catch (Exception ex)
            {
                App.StartupNote(GetType().Name + ": staging column skipped - " + ex.Message);
            }

            Style editStyle = null;
            try { editStyle = App.Window.FindResource("CellEdit") as Style; } catch (Exception) { editStyle = null; }

            foreach (SmCol col in Columns)
            {
                try
                {
                    DataGridColumn column;
                    if (col.Choices && col.Edit)
                    {
                        column = new DataGridComboBoxColumn
                        {
                            SelectedItemBinding = new Binding(col.Name),
                            ItemsSource = new List<string>(),
                        };
                    }
                    else
                    {
                        var text = new DataGridTextColumn { Binding = new Binding(col.Name) };
                        if (col.Edit && editStyle != null) text.EditingElementStyle = editStyle;
                        column = text;
                    }
                    column.Header = col.Header;
                    column.Width = new DataGridLength(col.Width);
                    column.IsReadOnly = !col.Edit;
                    Grid.Columns.Add(column);
                }
                catch (Exception ex)
                {
                    App.StartupNote(GetType().Name + ": column \"" + col.Header + "\" skipped - " + ex.Message);
                }
            }
        }

        bool Hook(string name, Action<object, EventArgs> handler, string ev)
        {
            object control = Find(name);
            if (control == null) return false;
            try
            {
                switch (ev)
                {
                    case "Click": ((ButtonBase)control).Click += (s, e) => handler(s, e); return true;
                    case "Checked": ((ToggleButton)control).Checked += (s, e) => handler(s, e); return true;
                    case "Unchecked": ((ToggleButton)control).Unchecked += (s, e) => handler(s, e); return true;
                    case "TextChanged": ((TextBox)control).TextChanged += (s, e) => handler(s, e); return true;
                    case "KeyDown": ((UIElement)control).KeyDown += (s, e) => handler(s, e); return true;
                    case "SelectionChanged": ((Selector)control).SelectionChanged += (s, e) => handler(s, e); return true;
                }
            }
            catch (Exception)
            {
            }
            return false;
        }

        void Wire()
        {
            var missing = new List<string>();
            var hooks = new List<Tuple<string, string, Action<object, EventArgs>>>
            {
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnRefresh", "Click", (s, e) => Safe("on_refresh", () => OnRefresh())),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnAnalyze", "Click", (s, e) => Safe("on_analyze", () => OnAnalyze())),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnDupes", "Click", (s, e) => Safe("on_dupes", OnDupes)),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnDupRules", "Click", (s, e) => Safe("on_dup_rules", () => OnDupRules(s))),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnAllGroups", "Click", (s, e) => Safe("on_pick_all_groups", OnPickAllGroups)),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnNoGroups", "Click", (s, e) => Safe("on_clear_groups", OnClearGroups)),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnMergeGroups", "Click", (s, e) => Safe("on_merge_groups", OnMergeGroups)),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnMerge", "Click", (s, e) => Safe("on_merge", () => OnMerge())),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnDelete", "Click", (s, e) => Safe("on_delete", () => OnDelete())),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnExcel", "Click", (s, e) => Safe("on_excel", () => OnExcel(s))),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnUnused", "Click", (s, e) => Safe("on_unused", () => OnUnused())),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnRevit", "Click", (s, e) => Safe("on_edit_in_revit", OnEditInRevit)),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnRenameApply", "Click", (s, e) => Safe("on_mass_rename", OnMassRename)),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnCollapse", "Click", (s, e) => Safe("on_collapse_all", OnCollapseAll)),
                Tuple.Create<string, string, Action<object, EventArgs>>("BtnExpand", "Click", (s, e) => Safe("on_expand_all", OnExpandAll)),
                Tuple.Create<string, string, Action<object, EventArgs>>("FindBox", "KeyDown", (s, e) => OnRenameKey((KeyEventArgs)e)),
                Tuple.Create<string, string, Action<object, EventArgs>>("ReplaceBox", "KeyDown", (s, e) => OnRenameKey((KeyEventArgs)e)),
                Tuple.Create<string, string, Action<object, EventArgs>>("SearchBox", "TextChanged", (s, e) => Safe("on_filter_changed", () => OnFilterChanged(s))),
                Tuple.Create<string, string, Action<object, EventArgs>>("GroupFilter", "SelectionChanged", (s, e) => Safe("on_filter_changed", () => OnFilterChanged(s))),
                Tuple.Create<string, string, Action<object, EventArgs>>("ChkDupOnly", "Checked", (s, e) => Safe("on_filter_changed", () => OnFilterChanged(s))),
                Tuple.Create<string, string, Action<object, EventArgs>>("ChkDupOnly", "Unchecked", (s, e) => Safe("on_filter_changed", () => OnFilterChanged(s))),
                Tuple.Create<string, string, Action<object, EventArgs>>("ChkUnusedOnly", "Checked", (s, e) => Safe("on_filter_changed", () => OnFilterChanged(s))),
                Tuple.Create<string, string, Action<object, EventArgs>>("ChkUnusedOnly", "Unchecked", (s, e) => Safe("on_filter_changed", () => OnFilterChanged(s))),
                Tuple.Create<string, string, Action<object, EventArgs>>("ChkChangedOnly", "Checked", (s, e) => Safe("on_filter_changed", () => OnFilterChanged(s))),
                Tuple.Create<string, string, Action<object, EventArgs>>("ChkChangedOnly", "Unchecked", (s, e) => Safe("on_filter_changed", () => OnFilterChanged(s))),
            };
            foreach (var h in hooks)
                if (!Hook(h.Item1, h.Item3, h.Item2)) missing.Add(h.Item1 + "." + h.Item2);

            Grid.BeginningEdit += (s, e) => Safe("on_beginning_edit", () => OnBeginningEdit(e));
            Grid.PreparingCellForEdit += (s, e) => Safe("on_preparing_edit", () => OnPreparingEdit(e));
            Grid.CellEditEnding += (s, e) => Safe("on_cell_edit_ending", () => OnCellEditEnding(e));
            Grid.PreviewMouseRightButtonDown += (s, e) => Safe("on_right_click", () => OnRightClick(e));
            Grid.PreviewMouseLeftButtonDown += (s, e) => Safe("on_grid_left_click", () => OnGridLeftClick(e));
            Grid.Sorting += (s, e) => Safe("on_grid_sorting", () =>
            {
                _sortByGroup = S(e.Column.SortMemberPath) == "Group" || S(e.Column.Header) == "Dup";
            });
            try { Grid.ContextMenu = BuildMenu(); } catch (Exception) { missing.Add("Grid.ContextMenu"); }
            try { Find<Button>("BtnExcel").ContextMenu = BuildExcelMenu(); } catch (Exception) { missing.Add("BtnExcel.ContextMenu"); }

            if (RevitDialogs == null)
            {
                try { Find<UIElement>("BtnRevit").Visibility = Visibility.Collapsed; } catch (Exception) { }
            }
            try { ConfigurePanel(); } catch (Exception ex) { App.StartupNote(GetType().Name + ": " + ex.Message); }
            if (missing.Count > 0) App.StartupNote(GetType().Name + ": could not wire " + string.Join(", ", missing));
        }

        ContextMenu BuildExcelMenu()
        {
            var menu = new ContextMenu();
            var export = new MenuItem { Header = "Export to Excel..." };
            export.Click += (s, e) => Safe("on_export", OnExport);
            menu.Items.Add(export);
            var import = new MenuItem { Header = "Import from Excel..." };
            import.Click += (s, e) => Safe("on_import", OnImport);
            menu.Items.Add(import);
            return menu;
        }

        void OnExcel(object sender)
        {
            var button = (Button)sender;
            ContextMenu menu = button.ContextMenu;
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        void Show(string name, bool visible)
        {
            var el = Find<UIElement>(name);
            if (el != null) el.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Show only the controls this panel actually uses.</summary>
        void ConfigurePanel()
        {
            if (!AllowDuplicates || DupRules.Count == 0)
            {
                Show("BtnDupRules", false);
                Show("GroupMergeBar", false);
            }
            if (!AllowDuplicates)
            {
                Show("BtnDupes", false);
                Show("ChkDupOnly", false);
                if (GroupColumn == null) Show("LegendBar", false);
                var title = Find<TextBlock>("LegendTitle");
                if (title != null) title.Text = "Groups (click a swatch to select it)";
            }
            if (GroupColumn != null)
            {
                Show("GroupFilter", true);
                Show("GroupFilterLabel", true);
            }
            if (HeaderRows)
            {
                Show("BtnCollapse", true);
                Show("BtnExpand", true);
            }
        }

        static T Ancestor<T>(object node) where T : DependencyObject
        {
            var d = node as DependencyObject;
            for (int i = 0; i < 14; i++)
            {
                if (d == null) return null;
                if (d is T) return (T)d;
                try
                {
                    d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
                }
                catch (Exception)
                {
                    return null;
                }
            }
            return null;
        }

        ContextMenu BuildMenu()
        {
            var menu = new ContextMenu();
            _mnuRename = new MenuItem { Header = "Rename          F2" };
            _mnuRename.Click += (s, e) => Safe("on_menu_rename", () => BeginCellEdit(ColumnByName("Name").Header));
            menu.Items.Add(_mnuRename);
            _mnuGroup = new MenuItem { Header = "Select duplicate group" };
            _mnuGroup.Click += (s, e) => Safe("on_menu_group", () =>
            {
                if (Grid.SelectedItem != null) SelectGroup(Cell(Grid.SelectedItem, "Group"));
            });
            menu.Items.Add(_mnuGroup);
            menu.Items.Add(new Separator());
            _mnuMerge = new MenuItem { Header = "Merge selected..." };
            _mnuMerge.Click += (s, e) => Safe("on_merge", () => OnMerge());
            menu.Items.Add(_mnuMerge);
            _mnuDelete = new MenuItem { Header = "Delete selected..." };
            _mnuDelete.Click += (s, e) => Safe("on_delete", () => OnDelete());
            menu.Items.Add(_mnuDelete);
            return menu;
        }

        // ---------------------------------------------------------------- table
        public string DisplayValue(SmRow row, SmCol col)
        {
            SmChange change;
            if (Pending.TryGetValue(row.Id, out change) && change.ContainsKey(col.Name)) return S(change[col.Name]);
            return row.Value(col.Name);
        }

        void FillChoices()
        {
            for (int i = 0; i < Columns.Count; i++)
            {
                SmCol col = Columns[i];
                if (!(col.Choices && col.Edit)) continue;
                var column = Grid.Columns.OfType<DataGridComboBoxColumn>().FirstOrDefault(c => S(c.Header) == col.Header);
                if (column == null) continue;
                List<string> options;
                try { options = ChoicesFor(col.Name).ToList(); } catch (Exception) { options = new List<string>(); }
                try { column.ItemsSource = options.Select(S).ToList(); } catch (Exception) { }
            }
        }

        /// <summary>Options for a dropdown column, from the field behind it.</summary>
        public virtual IList<string> ChoicesFor(string name)
        {
            foreach (SmField f in Fields ?? Array.Empty<SmField>())
            {
                if (f.Column != name) continue;
                if (f.Kind == "bool") return SmStyles.YesNoChoices.ToList();
                if (f.Kind == "arrow") return new[] { NoValue }.Concat(ArrowheadNames ?? new List<string>()).ToList();
                if (f.Kind == "pattern") return (PatternNames ?? new List<string>()).ToList();
                if (f.Kind == "enum")
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    Dictionary<string, Tuple<string, int>> learned;
                    if (SmStyles.EnumValues.TryGetValue(name, out learned))
                        foreach (var v in learned.Values) seen.Add(v.Item1);
                    foreach (SmRow row in Rows)
                    {
                        string value = row.Value(name).Trim();
                        if (value.Length > 0) seen.Add(value);
                    }
                    return seen.OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal).ToList();
                }
            }
            return new List<string>();
        }

        public List<string> ActiveRuleKeys()
        {
            if (DupRules.Count == 0) return new List<string>();
            try { return ActiveDupKeys(); } catch (Exception) { return DefaultDupKeys(); }
        }

        /// <summary>Debug lines after a read: counts, field coverage, enum labels learned.</summary>
        public List<string> DebugReport()
        {
            var outList = new List<string>();
            int editable = Rows.Count(r => r.Editable != null && r.Editable.Count > 0);
            int builtin = Rows.Count(r => r.Builtin);
            int complex = Rows.Count(r => r.Complex);
            int eligible = Rows.Count(r => r.DupEligible);
            outList.Add(TabTitle + ": " + Rows.Count + " rows, " + builtin + " built in, " + complex + " complex, " + eligible +
                        " duplicate-eligible" + (Fields != null ? ", " + editable + " with writable fields" : ""));
            if (Fields != null)
            {
                foreach (string line in SmUi.FieldCoverage(Rows, Fields)) outList.Add(TabTitle + ": " + line);
                foreach (SmField f in Fields)
                {
                    Dictionary<string, Tuple<string, int>> learned;
                    if (f.Kind == "enum" && SmStyles.EnumValues.TryGetValue(f.Column, out learned) && learned.Count > 0)
                        outList.Add(TabTitle + ": " + f.Column + " values " +
                                    string.Join(", ", learned.Values.OrderBy(v => v.Item1, StringComparer.Ordinal).ThenBy(v => v.Item2)
                                                     .Select(v => v.Item1 + "=" + v.Item2)));
                }
                if (ArrowheadNames != null)
                    outList.Add(TabTitle + ": " + ArrowheadNames.Count + " arrowheads, " + (PatternNames ?? new List<string>()).Count +
                                " line patterns offered in dropdowns");
            }
            return outList;
        }

        /// <summary>Names the dropdowns offer, read alongside the rows.</summary>
        protected void LoadLookups(Document doc)
        {
            try
            {
                ArrowheadNames = SmMore.ArrowheadLookup(doc).Values.Select(id => ElementName(doc.GetElement(id)))
                                       .OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal).ToList();
            }
            catch (Exception)
            {
                ArrowheadNames = new List<string>();
            }
            try
            {
                PatternNames = new HashSet<string>(SmStyles.LinePatternMap(doc).Item2.Values.Select(S))
                                   .OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal).ToList();
            }
            catch (Exception)
            {
                PatternNames = new List<string>();
            }
        }

        HashSet<string> CurrentSelectionIds()
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (object item in Grid.SelectedItems)
                {
                    if (IsHeader(item)) continue;
                    ids.Add(Cell(item, "ElemId"));
                }
            }
            catch (Exception)
            {
            }
            return ids;
        }

        /// <summary>Put a selection back after the table has been rebuilt.</summary>
        void Reselect(HashSet<string> ids)
        {
            if (ids == null || ids.Count == 0) return;
            try
            {
                Grid.SelectedItems.Clear();
                foreach (object item in Grid.Items)
                    if (ids.Contains(Cell(item, "ElemId"))) Grid.SelectedItems.Add(item);
            }
            catch (Exception)
            {
            }
        }

        public void RefreshTable()
        {
            var keep = CurrentSelectionIds();
            var table = new DataTable(Key);
            foreach (string name in new[] { "RowBrush", "ChipBrush" }) table.Columns.Add(name, typeof(object));
            foreach (string name in new[] { "Group", "Changed", "RowKind", "GroupKey", "SortKey", "Hidden" }) table.Columns.Add(name, typeof(string));
            foreach (SmCol col in Columns)
            {
                if (ReservedColumns.Contains(col.Name))
                {
                    App.StartupNote(GetType().Name + ": column \"" + col.Header + "\" uses the reserved name " + col.Name + " and was skipped");
                    continue;
                }
                table.Columns.Add(col.Name, col.IsInt ? typeof(int) : typeof(string));
            }

            string rowBg = SmUi.ThemeHex("GridBg");
            Brush baseBrush = SmUi.Brush(rowBg);
            Brush changedBrush = SmUi.Brush(BlendHex(SmUi.Changed, rowBg, 0.30));
            Brush pendingBrush = SmUi.Brush(BlendHex(SmUi.ThemeHex("Orange"), rowBg, 0.28));

            foreach (SmRow row in Rows)
            {
                string chip = row.Chip ?? "";
                bool isPending = Pending.ContainsKey(row.Id);
                bool isChanged = ChangedIds.Contains(row.Id);
                Brush rowBrush, chipBrush;
                if (chip.Length > 0)
                {
                    rowBrush = SmUi.Brush(BlendHex(chip, rowBg, 0.22));
                    chipBrush = SmUi.Brush(chip);
                }
                else
                {
                    rowBrush = baseBrush;
                    chipBrush = baseBrush;
                }
                if (isChanged) rowBrush = changedBrush;
                if (isPending) rowBrush = pendingBrush;
                if (!string.IsNullOrEmpty(row.RowColour))
                {
                    rowBrush = SmUi.Brush(BlendHex(row.RowColour, rowBg, 0.20));
                    if (isChanged) rowBrush = changedBrush;
                    if (isPending) rowBrush = pendingBrush;
                }
                string groupKey = S(row.GroupKey);
                DataRow dr = table.NewRow();
                dr["RowBrush"] = rowBrush;
                dr["ChipBrush"] = chipBrush;
                dr["Group"] = row.Group ?? "";
                dr["Changed"] = isPending ? "Pending" : (isChanged ? "Yes" : "");
                dr["RowKind"] = "data";
                dr["GroupKey"] = groupKey;
                dr["SortKey"] = groupKey.ToLowerInvariant() + "\x01" + row.Name.ToLowerInvariant();
                dr["Hidden"] = _collapsed.Contains(groupKey) ? "Y" : "N";
                foreach (SmCol col in Columns)
                {
                    if (!table.Columns.Contains(col.Name)) continue;
                    string value = DisplayValue(row, col);
                    if (col.IsInt)
                    {
                        double d;
                        dr[col.Name] = TryNum(value.Length == 0 ? "0" : value, out d) ? (int)d : 0;
                    }
                    else
                    {
                        dr[col.Name] = value;
                    }
                }
                table.Rows.Add(dr);
            }

            for (int i = 0; i < PendingNew.Count; i++)
            {
                SmNewFilter rec = PendingNew[i];
                DataRow dr = table.NewRow();
                dr["RowBrush"] = pendingBrush;
                dr["ChipBrush"] = SmUi.ThemeBrush("Orange");
                dr["Group"] = "";
                dr["Changed"] = "Pending";
                foreach (SmCol col in Columns)
                {
                    if (!table.Columns.Contains(col.Name)) continue;
                    if (col.IsInt) dr[col.Name] = 0;
                    else dr[col.Name] = col.Name == "Categories" ? S(rec.Cats) : col.Name == "Logic" ? S(rec.Logic) :
                                        col.Name == "Rules" ? S(rec.Rules) : "";
                }
                dr["Name"] = rec.Name ?? "";
                dr["ElemId"] = "NEW" + i;
                dr["Status"] = "New - not created yet";
                table.Rows.Add(dr);
            }

            if (HeaderRows && GroupColumn != null)
            {
                string first = Columns[0].Name;
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (SmRow row in Rows)
                {
                    string k = S(row.GroupKey);
                    counts[k] = (counts.ContainsKey(k) ? counts[k] : 0) + 1;
                }
                foreach (string k in counts.Keys.OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal))
                {
                    DataRow dr = table.NewRow();
                    string colour = Groups.Where(g => g.Key == k).Select(g => g.Colour).FirstOrDefault() ?? "";
                    string tint = colour.Length > 0 ? colour : SmUi.ThemeHex("Accent");
                    dr["RowBrush"] = SmUi.Brush(BlendHex(tint, SmUi.ThemeHex("GridBg"), 0.34));
                    dr["ChipBrush"] = SmUi.Brush(tint);
                    dr["Group"] = "";
                    dr["Changed"] = "";
                    dr["RowKind"] = "header";
                    dr["GroupKey"] = k;
                    dr["SortKey"] = k.ToLowerInvariant() + "\x00";
                    dr["Hidden"] = "N";
                    foreach (SmCol col in Columns)
                    {
                        if (!table.Columns.Contains(col.Name)) continue;
                        if (col.IsInt) dr[col.Name] = 0;
                        else dr[col.Name] = "";
                    }
                    string marker = _collapsed.Contains(k) ? "+" : "-";
                    dr[first] = "  " + marker + "   " + (k.Length > 0 ? k : "(none)") + "   (" + counts[k] + ")";
                    dr["ElemId"] = "HDR:" + k;
                    table.Rows.Add(dr);
                }
            }

            Table = table;
            Grid.ItemsSource = table.DefaultView;
            FillChoices();
            FillGroupFilter();
            ApplyViewFilter();
            BuildLegend();
            Reselect(keep);
            App.UpdatePendingUi();
        }

        SmCol UsageColumn()
        {
            return ColumnByName("Uses") ?? ColumnByName("TotalUses");
        }

        /// <summary>The filter for "unused only", written to suit the column's own type.</summary>
        string UnusedClause()
        {
            SmCol col = UsageColumn();
            if (col == null) return "";
            return col.IsInt ? "[" + col.Name + "] = 0" : "[" + col.Name + "] = '0'";
        }

        static bool Ticked(object box)
        {
            var t = box as ToggleButton;
            return t != null && t.IsChecked == true;
        }

        void ApplyViewFilter()
        {
            if (Table == null) return;
            var clauses = new List<string>();
            string text = S(Find<TextBox>("SearchBox").Text).Trim();
            if (text.Length > 0)
            {
                string escaped = text.Replace("'", "''").Replace("[", "[[]").Replace("%", "[%]").Replace("*", "[*]");
                var parts = Columns.Where(c => !c.IsInt).Select(c => "[" + c.Name + "] LIKE '%" + escaped + "%'").ToList();
                if (parts.Count > 0)
                {
                    if (HeaderRows) parts.Add("[RowKind] = 'header'");
                    clauses.Add("(" + string.Join(" OR ", parts) + ")");
                }
            }
            if (Ticked(Find("ChkDupOnly"))) clauses.Add("[Group] <> ''");
            if (Ticked(Find("ChkUnusedOnly")))
            {
                string clause = UnusedClause();
                if (clause.Length > 0) clauses.Add(clause);
            }
            if (Ticked(Find("ChkChangedOnly"))) clauses.Add("[Changed] <> ''");
            if (HeaderRows) clauses.Add("[Hidden] = 'N'");
            if (GroupColumn != null)
            {
                string chosen = S(Find<ComboBox>("GroupFilter").SelectedItem);
                if (chosen.Length > 0 && chosen != AllCategories) clauses.Add("[GroupKey] = '" + chosen.Replace("'", "''") + "'");
            }
            try { Table.DefaultView.RowFilter = string.Join(" AND ", clauses); }
            catch (Exception ex) { Log("Search error: " + ex.Message); }
            ApplySort();
            try { Find<TextBlock>("CountText").Text = Table.DefaultView.Count + " of " + Table.Rows.Count + " shown"; } catch (Exception) { }
        }

        /// <summary>Open a cell for editing without losing the rows already highlighted.</summary>
        void OnGridLeftClick(MouseButtonEventArgs e)
        {
            var row = Ancestor<DataGridRow>(e.OriginalSource);
            if (row == null) return;
            if (HeaderRows && IsHeader(row.Item))
            {
                string key = Cell(row.Item, "GroupKey");
                if (!_collapsed.Remove(key)) _collapsed.Add(key);
                e.Handled = true;
                RefreshTable();
                return;
            }
            var selected = Grid.SelectedItems.Cast<object>().ToList();
            if (selected.Count < 2 || !row.IsSelected)
            {
                _clickSelection = new HashSet<long>();
                return;
            }
            var cell = Ancestor<DataGridCell>(e.OriginalSource);
            if (cell == null || cell.Column == null || cell.Column.IsReadOnly) return;
            _clickSelection = new HashSet<long>();
            foreach (object item in selected)
            {
                long id;
                if (!IsHeader(item) && TryId(item, out id)) _clickSelection.Add(id);
            }
            try
            {
                Grid.CurrentCell = new DataGridCellInfo(row.Item, cell.Column);
                Grid.BeginEdit();
            }
            catch (Exception)
            {
                return;
            }
            try
            {
                if (Grid.SelectedItems.Count != selected.Count)
                {
                    Grid.SelectedItems.Clear();
                    foreach (object item in selected) Grid.SelectedItems.Add(item);
                }
            }
            catch (Exception)
            {
            }
            e.Handled = true;
        }

        void OnCollapseAll()
        {
            _collapsed.Clear();
            foreach (SmRow r in Rows) _collapsed.Add(S(r.GroupKey));
            RefreshTable();
            Log("All " + _collapsed.Count + " group(s) collapsed. Click a header to open one.");
        }

        void OnExpandAll()
        {
            _collapsed.Clear();
            RefreshTable();
            Log("All groups expanded.");
        }

        void FillGroupFilter()
        {
            if (GroupColumn == null) return;
            var combo = Find<ComboBox>("GroupFilter");
            string previous = S(combo.SelectedItem);
            var keys = new HashSet<string>(Rows.Select(r => S(r.GroupKey))).OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal).ToList();
            combo.Items.Clear();
            combo.Items.Add(AllCategories);
            foreach (string k in keys) combo.Items.Add(k.Length > 0 ? k : "(none)");
            combo.SelectedIndex = 0;
            if (previous.Length > 0)
            {
                for (int i = 0; i < combo.Items.Count; i++)
                {
                    if (S(combo.Items[i]) == previous)
                    {
                        combo.SelectedIndex = i;
                        break;
                    }
                }
            }
        }

        /// <summary>Group the duplicates together whenever the list is showing only them.</summary>
        void ApplySort()
        {
            if (Table == null) return;
            string nameCol = Columns[0].Name;
            if (HeaderRows)
            {
                try { Table.DefaultView.Sort = "[SortKey] ASC"; } catch (Exception) { }
                return;
            }
            try
            {
                if (_sortByGroup) Table.DefaultView.Sort = "[Group] ASC, [" + nameCol + "] ASC";
                else if (S(Table.DefaultView.Sort).StartsWith("[Group]", StringComparison.Ordinal)) Table.DefaultView.Sort = "[" + nameCol + "] ASC";
            }
            catch (Exception)
            {
            }
        }

        protected virtual void BuildLegend()
        {
            var panel = Find<WrapPanel>("LegendPanel");
            panel.Children.Clear();
            var live = new HashSet<string>(Groups.Select(g => g.Label));
            _pickedGroups.IntersectWith(live);
            foreach (DupGroupView group in Groups)
            {
                bool picked = _pickedGroups.Contains(group.Label);
                var btn = new Button
                {
                    Content = (picked ? "✓ " : "") + group.Label + "  x" + group.Count,
                    Background = SmUi.Brush(group.Colour),
                    Foreground = SmUi.Brush("#1A1A1A"),
                    BorderBrush = SmUi.ThemeBrush("TextStrong"),
                    BorderThickness = picked ? new Thickness(2) : new Thickness(0),
                    Opacity = picked || _pickedGroups.Count == 0 ? 1.0 : 0.55,
                    Padding = new Thickness(10, 3, 10, 3),
                    Margin = new Thickness(0, 0, 6, 6),
                    FontWeight = FontWeights.Bold,
                    Cursor = Cursors.Hand,
                    Tag = group.Label,
                };
                var members = group.Members.Select(RowById).Where(r => r != null).ToList();
                string keeper = members.Count > 0 ? ChooseKeeper(members).Name : "?";
                btn.ToolTip = "Merges into: " + keeper + "\n\n" + string.Join("\n", group.Names);
                btn.Click += (s, e) => Safe("on_legend_click", () =>
                {
                    string label = S(((Button)s).Tag);
                    if (!_pickedGroups.Remove(label)) _pickedGroups.Add(label);
                    SelectPickedGroups();
                    BuildLegend();
                });
                panel.Children.Add(btn);
            }
            UpdateMergeGroupsButton();
        }

        void SelectPickedGroups()
        {
            try
            {
                Grid.SelectedItems.Clear();
                foreach (object item in Grid.Items)
                    if (_pickedGroups.Contains(Cell(item, "Group"))) Grid.SelectedItems.Add(item);
            }
            catch (Exception)
            {
            }
        }

        void OnPickAllGroups()
        {
            _pickedGroups = new HashSet<string>(Groups.Select(g => g.Label), StringComparer.Ordinal);
            SelectPickedGroups();
            BuildLegend();
        }

        void OnClearGroups()
        {
            _pickedGroups.Clear();
            try { Grid.UnselectAll(); } catch (Exception) { }
            BuildLegend();
        }

        /// <summary>Light the button up when there is something to merge.</summary>
        public void UpdateMergeGroupsButton()
        {
            var button = Find<Button>("BtnMergeGroups");
            if (button == null) return;
            int count = _pickedGroups.Count;
            button.IsEnabled = count > 0 && !App.Busy;
            if (count > 0)
            {
                button.Content = "Merge " + count + " Group" + (count == 1 ? "" : "s");
                button.Background = SmUi.Brush("#F07C10");
                button.BorderBrush = SmUi.Brush("#FFB15C");
                button.Foreground = SmUi.Brush("#FFFFFF");
            }
            else
            {
                button.Content = "Merge Groups";
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.BorderBrushProperty);
                button.ClearValue(Control.ForegroundProperty);
            }
        }

        /// <summary>[(label, keeper row, rows merged into it)] for every picked group.</summary>
        List<Tuple<string, SmRow, List<SmRow>>> GroupMergePlan()
        {
            var plan = new List<Tuple<string, SmRow, List<SmRow>>>();
            foreach (DupGroupView group in Groups)
            {
                if (!_pickedGroups.Contains(group.Label)) continue;
                var members = group.Members.Select(RowById).Where(m => m != null && !m.Builtin).ToList();
                if (members.Count < 2) continue;
                SmRow keeper = ChooseKeeper(members);
                plan.Add(Tuple.Create(group.Label, keeper, members.Where(m => m.Id != keeper.Id).ToList()));
            }
            return plan;
        }

        static string Uses(int? usage)
        {
            int n = usage ?? 0;
            return n + " use" + (usage == 1 ? "" : "s");
        }

        void OnMergeGroups()
        {
            if (App.PendingCount() > 0)
            {
                Log("Apply or discard staged changes before merging - a merge deletes styles and would strand those edits.");
                return;
            }
            var plan = GroupMergePlan();
            if (plan.Count == 0)
            {
                Log("Pick one or more duplicate groups along the bottom first.");
                return;
            }
            var unknown = plan.SelectMany(p => new[] { p.Item2 }.Concat(p.Item3)).Where(m => m.Usage == null).Select(m => m.Name).ToList();
            if (unknown.Count > 0)
            {
                Log("Analyze these first, so the most-used style in each group is known: " + string.Join(", ", unknown.Take(8)) +
                    (unknown.Count > 8 ? " and others" : ""));
                return;
            }
            int drops = plan.Sum(p => p.Item3.Count);
            var impact = new List<string>();
            foreach (var p in plan)
            {
                impact.Add("Group " + p.Item1 + "  ->  keep \"" + p.Item2.Name + "\" (" + Uses(p.Item2.Usage) + ")");
                foreach (SmRow row in p.Item3) impact.Add("      merge \"" + row.Name + "\" (" + Uses(row.Usage) + ")");
            }
            if ((NeedsAnalysis || drops >= 50) &&
                !ConfirmLongRun("Merging " + plan.Count + " group(s) moves everything off " + drops + " " + Thing + "(s) and deletes them."))
            {
                Log("Group merge cancelled.");
                return;
            }
            var confirm = new SmConfirmDeleteDialog(App.Window, "Confirm group merge",
                "Merge " + plan.Count + " duplicate group(s): " + drops + " " + Thing + "(s) will be merged away.",
                "Each group is merged into the style used by the most elements, then the others in the group are deleted. Each group " +
                "runs on its own, so one that Revit refuses does not stop the rest.",
                impact, "MERGE " + plan.Count + " GROUP" + (plan.Count == 1 ? "" : "S"));
            if (!confirm.Show())
            {
                Log("Group merge cancelled.");
                return;
            }
            var jobs = plan.Select(p => Tuple.Create(p.Item1, p.Item2.Name, new SmMergeChoice
            {
                Keep = p.Item2.Id,
                Drop = p.Item3.Select(m => m.Id).ToList(),
                Overrides = true,
                Delete = true,
            })).ToList();
            App.SetBusy(true);
            Log("Merging " + jobs.Count + " group(s)...");
            var rowsCopy = Rows.ToList();
            App.Queue(uiapp => RunGroupMerge(uiapp, rowsCopy, jobs), "_run_group_merge");
        }

        void RunGroupMerge(UIApplication uiapp, List<SmRow> rows, List<Tuple<string, string, SmMergeChoice>> jobs)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            ModelGuard.RequireSame(ReadDoc, doc);
            var lines = new List<string>();
            int done = 0;
            for (int i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                Progress(i, jobs.Count, "Merging group " + job.Item1 + " into " + job.Item2 + " (" + (i + 1) + " of " + jobs.Count + ")");
                lines.Add("--- Group " + job.Item1 + ": keeping \"" + job.Item2 + "\" ---");
                try
                {
                    lines.AddRange(MergeImpl(doc, rows, job.Item3));
                    done++;
                }
                catch (Exception ex)
                {
                    lines.Add("Group " + job.Item1 + " failed and was left as it was: " + ex.Message);
                }
            }
            Progress(0, 0);
            lines.Insert(0, "Merged " + done + " of " + jobs.Count + " group(s).");
            WriteRunLog(lines, "merge_groups_" + Key);
            PostMany(lines);
            _pickedGroups.Clear();
            App.Window.Dispatcher.Invoke(new Action(AfterMerge));
        }

        protected void WriteRunLog(List<string> lines, string tag)
        {
            if (!SettingBool(App.Settings, "write_log_files", true)) return;
            string path = WriteLog(lines, tag);
            if (path != null) lines.Add("Log written to " + path);
        }

        void SelectGroup(string label)
        {
            if (string.IsNullOrEmpty(label)) return;
            Grid.SelectedItems.Clear();
            foreach (object item in Grid.Items)
                if (Cell(item, "Group") == label) Grid.SelectedItems.Add(item);
            Log("Selected " + Grid.SelectedItems.Count + " " + Thing + "(s) in group " + label + ".");
        }

        public List<SmRow> SelectedRows()
        {
            var ids = new List<long>();
            foreach (object item in Grid.SelectedItems)
            {
                long id;
                if (!IsHeader(item) && TryId(item, out id)) ids.Add(id);
            }
            return ids.Select(RowById).Where(r => r != null).ToList();
        }

        // ---------------------------------------------------------------- staging
        public void Stage(long rid, string field, string value)
        {
            SmRow row = RowById(rid);
            if (row == null) return;
            string original = row.Value(field);
            if (S(value).Trim() == original.Trim())
            {
                ClearStage(rid, field);
                return;
            }
            SmChange change;
            if (!Pending.TryGetValue(rid, out change))
            {
                change = new SmChange();
                Pending[rid] = change;
            }
            change[field] = value;
            if (!_batch) Log("Staged: \"" + row.Name + "\" " + field + " -> " + value);
        }

        void ClearStage(long rid, string field)
        {
            SmChange change;
            if (!Pending.TryGetValue(rid, out change) || change.Count == 0) return;
            change.Remove(field);
            if (change.Count == 0) Pending.Remove(rid);
        }

        public void Discard()
        {
            Pending = new Dictionary<long, SmChange>();
            PendingNew = new List<SmNewFilter>();
        }

        public int PendingCount()
        {
            return Pending.Count + PendingNew.Count;
        }

        // ---------------------------------------------------------------- editing
        SmCol ColumnForHeader(object header)
        {
            string h = S(header);
            return Columns.FirstOrDefault(c => c.Header == h);
        }

        void OnBeginningEdit(DataGridBeginningEditEventArgs e)
        {
            SmCol col = ColumnForHeader(e.Column.Header);
            if (col == null)
            {
                e.Cancel = true;
                return;
            }
            long rid;
            if (!TryId(e.Row.Item, out rid))
            {
                e.Cancel = true;
                return;
            }
            SmRow row = RowById(rid);
            if (row == null || !CanEdit(row, col))
            {
                e.Cancel = true;
                if (row == null) return;
                string reason = row.Builtin ? "built in" : "the family does not expose " + col.Header + " as a writable type parameter";
                string message = "\"" + row.Name + "\": " + reason + ".";
                if (message != _lastBlock)
                {
                    _lastBlock = message;
                    Log(message);
                }
                _clickSelection = new HashSet<long>();
                return;
            }
            // decide now, while the rows are still highlighted, which rows this edit applies to
            var targets = new List<long> { rid };
            var selected = new List<long>();
            if (col.Name != "Name")
            {
                foreach (object item in Grid.SelectedItems)
                {
                    long id;
                    if (!IsHeader(item) && TryId(item, out id)) selected.Add(id);
                }
                targets = EditTargets(rid, selected, _clickSelection);
            }
            else if (_clickSelection.Count > 1)
            {
                Log("Names change one row at a time - use Rename selected to rename several at once.");
            }
            Debug("edit begin " + col.Name + " on id " + rid + ": " + (col.Name != "Name" ? selected.Count : 1) + " highlighted, " +
                  _clickSelection.Count + " saved by the click -> " + targets.Count + " target(s)");
            _clickSelection = new HashSet<long>();
            _editSession = Tuple.Create(rid, col.Name, targets);
        }

        void OnPreparingEdit(DataGridPreparingCellForEditEventArgs e)
        {
            var combo = e.EditingElement as ComboBox;
            if (combo != null)
            {
                try
                {
                    App.Window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                    {
                        try { combo.IsDropDownOpen = true; } catch (Exception) { }
                    }));
                }
                catch (Exception)
                {
                }
                combo.DropDownClosed -= OnComboClosed;
                combo.DropDownClosed += OnComboClosed;
                return;
            }
            var box = e.EditingElement as TextBox;
            if (box != null)
            {
                try
                {
                    box.SelectAll();
                    box.Focus();
                }
                catch (Exception)
                {
                }
            }
        }

        void OnComboClosed(object sender, EventArgs e)
        {
            if (_editSession == null) return;
            try { Grid.CommitEdit(DataGridEditingUnit.Row, true); } catch (Exception) { }
        }

        void OnCellEditEnding(DataGridCellEditEndingEventArgs e)
        {
            var session = _editSession;
            _editSession = null;
            if (e.EditAction != DataGridEditAction.Commit)
            {
                Debug("edit cancelled (" + e.EditAction + ")");
                return;
            }
            SmCol col = ColumnForHeader(e.Column.Header);
            if (col == null || !col.Edit) return;
            string text;
            long rid;
            try
            {
                var combo = e.EditingElement as ComboBox;
                if (combo != null) text = S(combo.SelectedItem ?? combo.Text);
                else text = S(((TextBox)e.EditingElement).Text);
                if (!TryId(e.Row.Item, out rid)) return;
            }
            catch (Exception)
            {
                return;
            }
            var targets = new List<long> { rid };
            if (session != null && session.Item1 == rid && session.Item2 == col.Name) targets = session.Item3;
            App.Window.Dispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => Safe("commit_cell", () => CommitCell(rid, col, text, targets))));
        }

        /// <summary>Stage one cell's new value on every row the edit applies to (decided when the edit began).</summary>
        void CommitCell(long rid, SmCol col, string text, List<long> targets)
        {
            if (col.Name == "Name" && S(text).Trim().Length == 0)
            {
                Log("A name cannot be blank.");
                RefreshTable();
                return;
            }
            if (col.Name == "Name" || targets == null || targets.Count == 0) targets = new List<long> { rid };
            targets = targets.Where(i => RowById(i) != null).ToList();
            int applied = 0, blocked = 0;
            _batch = targets.Count > 1;
            foreach (long target in targets)
            {
                SmRow row = RowById(target);
                if (row == null) continue;
                if (!CanEdit(row, col))
                {
                    blocked++;
                    continue;
                }
                Stage(target, col.Name, S(text));
                applied++;
            }
            _batch = false;
            Debug("edit commit " + col.Name + " = \"" + S(text) + "\" on " + targets.Count + " row(s): " + applied + " staged, " + blocked + " blocked");
            if (targets.Count > 1)
                Log(col.Header + " set to \"" + S(text) + "\" on the " + applied + " selected " + Thing + "(s)" +
                    (blocked > 0 ? ", " + blocked + " skipped" : "") + ". Nothing is written until APPLY CHANGES.");
            RefreshTable();
            if (targets.Count > 1) Reselect(new HashSet<string>(targets.Select(t => t.ToString(Inv))));
        }

        void BeginCellEdit(string header)
        {
            object item = Grid.SelectedItem;
            if (item == null)
            {
                Log("Select a row first.");
                return;
            }
            DataGridColumn column = Grid.Columns.FirstOrDefault(c => S(c.Header) == header);
            if (column == null) return;
            try
            {
                Grid.ScrollIntoView(item, column);
                Grid.CurrentCell = new DataGridCellInfo(item, column);
                Grid.Focus();
                Grid.BeginEdit();
            }
            catch (Exception ex)
            {
                Log("Could not start editing: " + ex.Message);
            }
        }

        void OnRightClick(MouseButtonEventArgs e)
        {
            var row = Ancestor<DataGridRow>(e.OriginalSource);
            if (row == null) return;
            if (!row.IsSelected)
            {
                Grid.SelectedItems.Clear();
                row.IsSelected = true;
            }
            try
            {
                _mnuGroup.IsEnabled = Cell(row.Item, "Group").Length > 0;
                _mnuMerge.IsEnabled = Grid.SelectedItems.Count > 1;
            }
            catch (Exception)
            {
            }
        }

        void OnFilterChanged(object sender)
        {
            try
            {
                if (sender == Find("ChkUnusedOnly") && Ticked(sender) && NeedsAnalysis && !Rows.Any(r => r.Usage != null))
                    Log("Nothing has been analysed yet, so nothing is known to be unused. Select some " + Thing + "s and press Analyze first.");
            }
            catch (Exception)
            {
            }
            if (sender == Find("ChkDupOnly")) _sortByGroup = Ticked(sender);
            ApplyViewFilter();
        }

        // ---------------------------------------------------------------- commands
        protected virtual void OnRefresh()
        {
            ChangedIds = new HashSet<long>();
            try { Find<CheckBox>("ChkChangedOnly").IsChecked = false; } catch (Exception) { }
            App.RequestReload(this);
        }

        protected virtual void OnAnalyze()
        {
            if (!NeedsAnalysis)
            {
                Log("Usage on this tab is counted on every refresh - nothing to analyse.");
                return;
            }
            var rows = SelectedRows();
            if (rows.Count == 0)
            {
                Log("Select the " + Thing + "s you want to analyse first. Analysing everything at once on a large model takes a long time.");
                return;
            }
            StartAnalyze(rows);
        }

        protected void StartAnalyze(List<SmRow> rows)
        {
            App.SetBusy(true);
            Log("Analysing " + rows.Count + " " + Thing + "(s)...");
            App.Queue(uiapp => RunAnalyze(uiapp, rows.ToList()), "_run_analyze");
        }

        void RunAnalyze(UIApplication uiapp, List<SmRow> rows)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            ModelGuard.RequireSame(ReadDoc, doc);
            Dictionary<long, SmObjects.Analysis> results;
            var lines = Analyze(doc, rows, out results);
            PostMany(lines);
            App.Window.Dispatcher.Invoke(new Action(() => Safe("apply_analysis", () => ApplyAnalysis(results))));
        }

        protected virtual List<string> Analyze(Document doc, List<SmRow> rows, out Dictionary<long, SmObjects.Analysis> results)
        {
            results = new Dictionary<long, SmObjects.Analysis>();
            return new List<string>();
        }

        protected virtual void ApplyAnalysis(Dictionary<long, SmObjects.Analysis> results)
        {
            foreach (var kv in results)
            {
                SmRow row = RowById(kv.Key);
                if (row == null) continue;
                row.Usage = kv.Value.Count;
                row.UsageNames = kv.Value.Where;
                row.Analysed = true;
                row.Values["Uses"] = kv.Value.Count.ToString(Inv);
                row.Values["Status"] = kv.Value.Count == 0 ? "Unused" : "OK";
                row.Status = (string)row.Values["Status"];
            }
            RefreshTable();
            App.SetBusy(false);
        }

        /// <summary>Everything that could be the target of a merge, beyond the selection.</summary>
        protected virtual List<SmRow> MergeTargets()
        {
            return new List<SmRow>();
        }

        void OnDupes()
        {
            if (Groups.Count == 0)
            {
                Log("No duplicates found - every " + Thing + " in this project is unique.");
                return;
            }
            _sortByGroup = true;
            Find<CheckBox>("ChkDupOnly").IsChecked = true;
            var lines = new List<string> { "Duplicate groups, matching on " + string.Join(", ", RuleLabels(ActiveDupKeys())) + ":" };
            foreach (DupGroupView g in Groups) lines.Add("  Group " + g.Label + " (" + g.Count + "): " + string.Join(", ", g.Names));
            LogMany(lines);
        }

        protected virtual void OnUnused()
        {
            if (ColumnByName("Uses") == null && ColumnByName("TotalUses") == null)
            {
                Log("Usage is not counted on this tab.");
                return;
            }
            Grid.SelectedItems.Clear();
            foreach (object item in Grid.Items)
            {
                long id;
                if (!TryId(item, out id)) continue;
                SmRow row = RowById(id);
                if (row == null || row.Usage == null) continue;
                if (row.Usage == 0) Grid.SelectedItems.Add(item);
            }
            Log("Selected " + Grid.SelectedItems.Count + " unused " + Thing + "(s).");
        }

        protected void SelectWhere(Func<SmRow, bool> test)
        {
            Grid.SelectedItems.Clear();
            foreach (object item in Grid.Items)
            {
                long id;
                if (!TryId(item, out id)) continue;
                SmRow row = RowById(id);
                if (row != null && test(row)) Grid.SelectedItems.Add(item);
            }
        }

        protected int SelectedCount { get { return Grid.SelectedItems.Count; } }

        void OnRenameKey(KeyEventArgs e)
        {
            try
            {
                if (e.Key == System.Windows.Input.Key.Return) Safe("on_mass_rename", OnMassRename);
            }
            catch (Exception)
            {
            }
        }

        void OnMassRename()
        {
            string findText = S(Find<TextBox>("FindBox").Text);
            string replaceText = S(Find<TextBox>("ReplaceBox").Text);
            if (findText.Length == 0)
            {
                Log("Type the text to find before applying a bulk rename.");
                return;
            }
            SmCol nameCol = ColumnByName("Name");
            if (nameCol == null || !nameCol.Edit)
            {
                Log(char.ToUpperInvariant(Thing[0]) + Thing.Substring(1) + "s cannot be renamed on this tab.");
                return;
            }
            var rows = SelectedRows();
            if (rows.Count == 0)
            {
                Log("Select the " + Thing + "s you want to rename in the table first.");
                return;
            }
            var taken = new HashSet<string>(StringComparer.Ordinal);
            foreach (SmRow row in Rows)
            {
                SmChange change;
                Pending.TryGetValue(row.Id, out change);
                string n = change != null && change.Has("Name") ? change.Get("Name") : row.Name;
                taken.Add(S(n).ToLowerInvariant());
            }
            int staged = 0, collisions = 0;
            foreach (SmRow row in rows)
            {
                if (row.Builtin)
                {
                    Log("Skipped \"" + row.Name + "\" - built-in styles cannot be renamed.");
                    continue;
                }
                SmChange change;
                Pending.TryGetValue(row.Id, out change);
                string current = S(change != null && change.Has("Name") ? change.Get("Name") : row.Name);
                if (!current.Contains(findText)) continue;
                string wanted = current.Replace(findText, replaceText).Trim();
                if (wanted.Length == 0 || wanted == current) continue;
                taken.Remove(current.ToLowerInvariant());
                string final = UniqueNameIn(wanted, taken);
                taken.Add(final.ToLowerInvariant());
                if (final != wanted)
                {
                    collisions++;
                    Log("\"" + current + "\" -> \"" + final + "\" (name \"" + wanted + "\" would already be in use)");
                }
                Stage(row.Id, "Name", final);
                staged++;
            }
            if (staged == 0)
            {
                Log("None of the " + rows.Count + " selected " + Thing + "(s) contain \"" + findText + "\".");
                return;
            }
            RefreshTable();
            Log("Staged " + staged + " rename(s)" + (collisions > 0 ? " (" + collisions + " auto-numbered to stay unique)" : "") +
                ". Press APPLY CHANGES to write them.");
        }
    }
}
