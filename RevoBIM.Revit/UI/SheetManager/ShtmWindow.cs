using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using RevoBIM.Helpers;
using RevoBIM.Tools.SheetManager;

using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Control = System.Windows.Controls.Control;
using Grid = System.Windows.Controls.Grid;
using MenuItem = System.Windows.Controls.MenuItem;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.SheetManager
{
    /// <summary>
    /// The Sheet Manager window (shtm_window.SheetManagerWindow): every sheet in one table, modeless and owned by Revit's main window.
    /// Every write goes out through an ExternalEvent created while the command runs.
    /// </summary>
    public sealed class ShtmWindow
    {
        private const string NoGroup = "(none)";

        /// <summary>The open window, so a second press of the ribbon button reaches it.</summary>
        public static ShtmWindow Current;

        private readonly UIApplication uiapp;
        private readonly Document doc;
        private Dictionary<string, string> settings;
        private List<ShtmSheet> sheets = new List<ShtmSheet>();
        private List<ShtmRow> rows = new List<ShtmRow>();
        private readonly ShtmGridState state = new ShtmGridState();
        private string mode;
        private bool busy;
        public readonly Window Window;
        private readonly ShtmUi.Chrome chrome;

        private readonly ShtmDuplicateHandler handler = new ShtmDuplicateHandler();
        private readonly ExternalEvent dupEvent;
        private readonly ShtmOpenSheetHandler opener = new ShtmOpenSheetHandler();
        private readonly ExternalEvent openEvent;
        private readonly ShtmTemplateHandler templateHandler = new ShtmTemplateHandler();
        private readonly ExternalEvent templateEvent;
        private readonly ShtmEditStore store = new ShtmEditStore();
        private readonly ShtmEditHandler editor = new ShtmEditHandler();
        private readonly ExternalEvent editEvent;
        private Popup cellEditor;
        private readonly Dictionary<string, Dictionary<string, int>> highlights = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        private bool dropping;
        private Dictionary<string, double> widths = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly ShtmDialogGuard guard;
        private ShtmDupReport lastReport;
        private readonly List<string> wiringProblems = new List<string>();
        private ShtmBuilderWindow builder;
        private List<long> revitPicked = new List<long>();
        private DispatcherTimer watchdog;

        public ShtmWindow(UIApplication uiapp, Document doc, Dictionary<string, string> settings, IList<long> picked)
        {
            this.uiapp = uiapp;
            this.doc = doc;
            this.settings = settings;
            mode = ShtmCore.Get(settings, "theme", "auto");
            Window = ShtmUi.LoadWindow("SheetManager.xaml", mode);
            chrome = new ShtmUi.Chrome(Window, null, Closing, true, () => busy);
            // WPF closes owned windows with their owner and ignores their own cancellation, so the owner refuses mid-run
            Window.Closing += ClosingGuard;
            ShtmUi.Dress(Window, () => mode, true);
            F<Button>("ThemeChip").Content = ShtmUi.Label(mode);

            handler.Done = Results;
            handler.Progress = Progress;
            dupEvent = ExternalEvent.Create(handler);
            openEvent = ExternalEvent.Create(opener);
            templateEvent = ExternalEvent.Create(templateHandler);
            editor.Done = EditResults;
            editEvent = ExternalEvent.Create(editor);
            guard = new ShtmDialogGuard(uiapp);

            ColumnsFromSettings();
            Wire();
            Reload();
            UseRevitSelection(picked, false);
            ShtmCore.Log("open: " + ShtmCore.ToolName + " " + ShtmCore.Version + " on " + doc.Title + ", " + sheets.Count + " sheet(s), " +
                         (picked == null ? 0 : picked.Count) + " element(s) selected in Revit");
        }

        private T F<T>(string name) where T : class
        {
            return Window.FindName(name) as T;
        }

        private DataGrid Grid
        {
            get { return F<DataGrid>("SheetGrid"); }
        }

        // ============ columns ============

        private void ColumnsFromSettings()
        {
            List<string> wanted = ShtmCore.SplitList(ShtmCore.Get(settings, "columns"));
            if (wanted.Count == 0) wanted = ShtmModel.BrowserOrganisation(doc);
            var columns = new List<string>(ShtmGridState.FixedColumns);
            foreach (string name in wanted)
                if (!columns.Contains(name)) columns.Add(name);
            if (columns.Count == ShtmGridState.FixedColumns.Length) columns.Add("Views on sheet");
            state.Columns = columns;
            state.GroupBy = ShtmCore.SplitList(ShtmCore.Get(settings, "group_by")).Where(columns.Contains).ToList();
            state.GroupBySort = ShtmCore.AsBool(ShtmCore.Get(settings, "group_by_sort"));
            var remembered = ShtmCore.SortsFromText(ShtmCore.Get(settings, "table_sorts"), columns);
            if (remembered.Count > 0) state.Sorts = remembered;
            state.DropMissingSorts();
        }

        private List<string> AvailableParameters()
        {
            var names = new HashSet<string>(ShtmModel.SheetParameterNames(doc), StringComparer.Ordinal) { "Views on sheet" };
            foreach (string column in state.Columns) names.Add(column);
            return names.OrderBy(n => n.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        // ============ wiring ============

        /// <summary>Wired in steps, each on its own, essentials first: anything that fails is named rather than taking the rest down.</summary>
        private void Wire()
        {
            DataGrid grid = Grid;
            Step("Diagnostics", () => F<Button>("DiagBtn").Click += ShtmUi.Click(Diagnostics));
            Step("the sheet list", () =>
            {
                grid.SelectionChanged += (s, e) => ShtmUi.Safe(Selection);
                // down, not up: the press is what selects a row, so a heading is taken before the grid gets it
                grid.PreviewMouseLeftButtonDown += (s, e) => ShtmUi.Safe(() => GridClick(e));
                grid.LoadingRow += (s, e) => ShtmUi.Safe(() => ShtmGrid.PaintRow(e.Row, e.Row.Item as ShtmRow));
                grid.MouseDoubleClick += (s, e) => ShtmUi.Safe(() => CellDoubleClick(e));
            });
            Step("the keyboard", () => Window.KeyDown += (s, e) => ShtmUi.Safe(() => Key(e)));
            Step("the toolbar", () => Hook(new Dictionary<string, Action>
            {
                { "RefreshBtn", Reload }, { "ExpandBtn", ExpandAll }, { "CollapseBtn", CollapseAll }, { "ClearFiltersBtn", ClearFilters },
                { "AddColumnBtn", ColumnsPopup }, { "SettingsBtn", OpenSettings }, { "ThemeChip", () => SetTheme(ShtmUi.NextMode(mode)) },
                { "GroupBySortChip", ToggleGroupBySort }, { "EditBtn", EditDialog }, { "ImportBtn", ImportXlsx }, { "ClearEditsBtn", DiscardEdits },
                { "FitBtn", FitColumns },
            }));
            Step("the footer", () =>
            {
                Hook(new Dictionary<string, Action> { { "SelectShownBtn", () => Grid.SelectAll() }, { "ExportBtn", Export }, { "ApplyBtn", ApplyEdits }, { "DuplicateBtn", Duplicate } });
                var debug = F<CheckBox>("DebugBox");
                debug.IsChecked = ShtmCore.AsBool(ShtmCore.Get(settings, "debug"));
                debug.Checked += (s, e) => ShtmUi.Safe(DebugChanged);
                debug.Unchecked += (s, e) => ShtmUi.Safe(DebugChanged);
                ExcelIcon();
            });
            Step("grouping", () =>
            {
                foreach (string name in new[] { "Group1", "Group2", "Group3" }) F<ComboBox>(name).SelectionChanged += (s, e) => ShtmUi.Safe(GroupingChanged);
            });
            Step("the search box", () =>
            {
                var search = F<TextBox>("SearchAll");
                var timer = ShtmUi.Debounce(250, () => Redraw(false));
                search.TextChanged += (s, e) => ShtmUi.Safe(() =>
                {
                    state.SearchAll = search.Text ?? "";
                    ShtmUi.Restart(timer);
                });
            });
            Step("the Revit selection", () =>
            {
                var box = F<CheckBox>("OnlyPickedBox");
                box.Checked += (s, e) => ShtmUi.Safe(PickedToggled);
                box.Unchecked += (s, e) => ShtmUi.Safe(PickedToggled);
            });
            Step("sorting", () => ShtmGrid.WireSorting(grid, () => state, Redraw));
            Step("the cell menu", () => grid.ContextMenuOpening += (s, e) => ShtmUi.Safe(() =>
            {
                if (grid.ContextMenu == null) grid.ContextMenu = CellMenu();
            }));
            Step("the legend", BuildLegend);
            if (wiringProblems.Count > 0) ReportWiring();
        }

        private void Step(string label, Action action)
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                wiringProblems.Add(label + ": " + error);
            }
        }

        private void Hook(Dictionary<string, Action> pairs)
        {
            foreach (var pair in pairs)
            {
                try
                {
                    F<Button>(pair.Key).Click += ShtmUi.Click(pair.Value);
                }
                catch (Exception error)
                {
                    wiringProblems.Add(pair.Key + ": " + error);
                }
            }
        }

        /// <summary>A green rounded square with an X, drawn rather than set in a symbol font.</summary>
        private void ExcelIcon()
        {
            var button = F<Button>("ExportBtn");
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var badge = new Border
            {
                Width = 15, Height = 15, CornerRadius = new CornerRadius(3), Background = ShtmUi.BrushOf("#1D7044"), Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            badge.Child = new TextBlock
            {
                Text = "X", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = ShtmUi.BrushOf("#FFFFFF"), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            line.Children.Add(badge);
            TextBlock label = ShtmUi.TextBlockOf("Export", "Lbl.Body");
            label.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(label);
            button.Content = line;
            button.ToolTip = "The table as shown, pending edits included, to an .xlsx or .csv";
        }

        private void ReportWiring()
        {
            ShtmCore.WriteText("sheet_manager_wiring.txt", RevoBuild.Info() + "\n\n" + string.Join("\n\n", wiringProblems));
            SetStatus(wiringProblems.Count + " part(s) of the window did not wire up - press Diagnostics");
        }

        // ============ the sheets picked in Revit ============

        /// <summary>
        /// Show only the sheets selected in Revit when the tool was opened (or opened again). Anything else selected is not a filter.
        /// </summary>
        public void UseRevitSelection(IList<long> selected, bool reopened)
        {
            List<long> ids = ShtmCore.PickedSheetIds(selected, sheets.Select(s => s.Id));
            if (reopened && (ids.Count == 0 || new HashSet<long>(ids).SetEquals(revitPicked))) return;
            revitPicked = ids;
            var strip = F<UIElement>("PickedStrip");
            var box = F<CheckBox>("OnlyPickedBox");
            if (ids.Count == 0)
            {
                strip.Visibility = Visibility.Collapsed;
                state.OnlyIds = null;
                Redraw(false);
                return;
            }
            strip.Visibility = Visibility.Visible;
            box.Content = "Only the " + ShtmCore.Plural(ids.Count, "sheet") + " selected in Revit";
            state.OnlyIds = new HashSet<string>(ids.Select(ShtmModel.Text), StringComparer.Ordinal);
            if (box.IsChecked == true) Redraw(false);
            else box.IsChecked = true;
            PaintPicked();
            try
            {
                Grid.SelectAll();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The ribbon button pressed while shrunk to the taskbar opens the window again.</summary>
        public void BringForward()
        {
            try
            {
                if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
                Window.Activate();
            }
            catch (Exception)
            {
            }
            if (chrome.Parked()) chrome.Drawer.Open();
        }

        private void PaintPicked()
        {
            F<TextBlock>("PickedNote").Text = state.OnlyIds != null
                ? "untick to show every sheet"
                : "showing every sheet - tick to go back to the " + ShtmCore.Plural(revitPicked.Count, "selected sheet");
        }

        private void PickedToggled()
        {
            bool on = F<CheckBox>("OnlyPickedBox").IsChecked == true;
            state.OnlyIds = on && revitPicked.Count > 0 ? new HashSet<string>(revitPicked.Select(ShtmModel.Text), StringComparer.Ordinal) : null;
            Redraw(false);
            PaintPicked();
        }

        // ============ diagnostics ============

        /// <summary>Everything the tool knows about itself, written to a file and shown - it does not depend on a run having happened.</summary>
        private void Diagnostics()
        {
            var lines = new List<string> { "RevoBIM Sheet Manager v" + ShtmCore.Version, RevoBuild.Info() };
            try
            {
                lines.Add("Revit " + doc.Application.VersionNumber + " build " + doc.Application.VersionBuild);
            }
            catch (Exception)
            {
                lines.Add("Revit version unknown");
            }
            lines.Add("runtime: .NET " + Environment.Version);
            lines.Add("model: " + doc.Title + (ShtmModel.IsWorkshared(doc) ? " (workshared)" : ""));
            lines.Add("");
            if (wiringProblems.Count > 0)
            {
                lines.Add("THE WINDOW DID NOT FULLY WIRE UP:");
                lines.AddRange(wiringProblems);
            }
            else
            {
                lines.Add("every part of the window wired up");
            }
            lines.Add("");
            lines.Add(sheets.Count + " sheet(s) read, " + rows.Count + " row(s) drawn");
            lines.Add("columns: " + string.Join(" | ", state.Columns));
            lines.Add("sorts: " + string.Join(" > ", state.Sorts.Select(p => p.Key + " " + (p.Value ? "asc" : "desc"))));
            List<string> grouping = state.Grouping();
            lines.Add("grouped by: " + (grouping.Count > 0 ? string.Join(" > ", grouping) : "(nothing)"));
            lines.Add("collapsed groups: " + state.Collapsed.Count);
            lines.Add("filters: " + (state.Filters.Count > 0 ? string.Join(", ", state.Filters.Keys.OrderBy(k => k, StringComparer.Ordinal)) : "(none)"));
            lines.Add("selected: " + SelectedSheets().Count + " sheet(s), current column " + CurrentColumn());
            lines.Add("pending edits: " + store.Count());
            lines.Add("theme: " + mode + " (" + ShtmUi.Resolve(mode) + ")");
            lines.Add("settings: " + ShtmCore.SettingsPath());
            if (guard.Suppressed.Count > 0) lines.Add("Revit dialogs answered: " + string.Join(", ", guard.Suppressed.Distinct().OrderBy(s => s, StringComparer.Ordinal)));
            if (lastReport != null)
            {
                lines.Add("");
                lines.Add("--- the last run ---");
                lines.AddRange(lastReport.Debug.Take(400));
                lines.AddRange(lastReport.Problems.Select(p => "problem: " + p));
            }
            string text = string.Join("\n", lines);
            string path = ShtmCore.WriteText("sheet_manager_diagnostics.txt", text);
            string head = path.Length > 0 ? "Written to " + path + "\n\n" : "It could not be written to a file.\n\n";
            if (ShtmUi.Message(mode, Window, "Diagnostics", head + text, new[] { "Copy to clipboard", "Close" }, 900, 680) == 0) CopyText(text, "the diagnostics are on the clipboard");
        }

        private void CopyText(string text, string said)
        {
            try
            {
                Clipboard.SetText(text);
                SetStatus(said);
            }
            catch (Exception)
            {
                SetStatus("the clipboard would not take it");
            }
        }

        // ============ the keyboard ============

        /// <summary>The Windows conventions - and they belong to whatever has focus: inside a text box they are the text box's.</summary>
        private void Key(KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.F5)
            {
                RefreshView();
                return;
            }
            if (Typing()) return;
            bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            System.Windows.Input.Key key = e.Key;
            if (control && shift && key == System.Windows.Input.Key.Z) e.Handled = Redo();
            else if (control && key == System.Windows.Input.Key.Z) e.Handled = Undo();
            else if (control && key == System.Windows.Input.Key.Y) e.Handled = Redo();
            else if (control && key == System.Windows.Input.Key.C) e.Handled = Copy(false);
            else if (control && key == System.Windows.Input.Key.X) e.Handled = Copy(true);
            else if (control && key == System.Windows.Input.Key.V) e.Handled = Paste();
            else if (control && key == System.Windows.Input.Key.D) e.Handled = FillDown(false);
            else if (control && key == System.Windows.Input.Key.E) e.Handled = FillDown(true);
            else if (control && key == System.Windows.Input.Key.H)
            {
                EditDialog();
                e.Handled = true;
            }
            else if (control && key == System.Windows.Input.Key.S)
            {
                ApplyEdits();
                e.Handled = true;
            }
            else if (key == System.Windows.Input.Key.Delete) e.Handled = ClearCells();
            else if (key == System.Windows.Input.Key.F2) e.Handled = EditCurrent();
        }

        private bool Typing()
        {
            if (cellEditor != null) return true;
            return Keyboard.FocusedElement is TextBox;
        }

        // ============ reading ============

        /// <summary>F5: the filter, sort and grouping re-taken against the pending values, the edits kept.</summary>
        private void RefreshView()
        {
            ShtmRows.TakeSnapshot(state, store);
            Redraw(true);
            SetStatus("view caught up - " + store.Count() + " edit(s) still waiting for Apply");
        }

        public void Reload()
        {
            SetStatus("reading the sheets...");
            sheets = ShtmModel.ReadSheets(doc, settings);
            FillGroupBoxes();
            Redraw(true);
        }

        public void Redraw(bool rebuildColumns)
        {
            DataGrid grid = Grid;
            if (rebuildColumns) ShtmGrid.BuildColumns(grid, state, Redraw, Distinct, store, highlights, ColumnMenu, widths);
            int shown;
            rows = ShtmRows.ComputeRows(sheets, state, out shown);
            grid.ItemsSource = null;
            grid.ItemsSource = rows;
            RememberSorts();
            int pending = store.Count();
            var parts = new List<string> { shown + " of " + sheets.Count + " sheet(s) shown" + (state.OnlyIds != null ? " (only those selected in Revit)" : "") };
            if (pending > 0) parts.Add(pending + " edit(s) waiting for Apply");
            int stale = ShtmRows.StaleCount(sheets, state, store);
            if (stale > 0) parts.Add(stale + " row(s) out of order or outside the filter - F5 to catch up");
            SetStatus(string.Join(" - ", parts));
            PaintGroupChip();
            PaintEditButtons();
            Selection();
        }

        /// <summary>The sort levels written down whenever they change, so the table opens sorted the way it was left.</summary>
        private void RememberSorts()
        {
            string text = ShtmCore.SortsToText(state.Sorts);
            if (text == ShtmCore.Get(settings, "table_sorts")) return;
            settings["table_sorts"] = text;
            ShtmCore.TrySave(settings);
        }

        private void FitColumns()
        {
            widths = ShtmGrid.Autofit(Grid);
            SetStatus("columns measured and frozen");
        }

        private void BuildLegend()
        {
            var bar = F<Panel>("LegendBar");
            bar.Children.Clear();
            foreach (string[] pair in new[]
                     {
                         new[] { "RefusedBg", "Revit refused" }, new[] { "StagedBg", "edited, not yet written" }, new[] { "ImportBg", "from an import" },
                         new[] { "CopiedBg", "copied from" }, new[] { "ReadOnlyBg", "not editable" },
                     })
            {
                var swatch = new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 4, 0), BorderThickness = new Thickness(1) };
                swatch.SetResourceReference(Border.BackgroundProperty, pair[0]);
                swatch.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
                bar.Children.Add(swatch);
                TextBlock text = ShtmUi.TextBlockOf(pair[1], "Lbl.Muted");
                text.FontSize = 10;
                text.Margin = new Thickness(0, 0, 12, 0);
                bar.Children.Add(text);
            }
        }

        private void PaintEditButtons()
        {
            int pending = store.Count();
            var apply = F<Button>("ApplyBtn");
            apply.IsEnabled = pending > 0 && !busy;
            apply.Content = pending > 0 ? "Apply " + pending + " edit(s)" : "Apply edits";
            F<Button>("ClearEditsBtn").IsEnabled = pending > 0;
        }

        private void PaintGroupChip()
        {
            var chip = F<Button>("GroupBySortChip");
            if (state.GroupBySort)
            {
                chip.Content = "Grouped: " + string.Join(" > ", state.SortKeys());
                chip.SetResourceReference(Control.ForegroundProperty, "OrangeBrush");
            }
            else
            {
                chip.Content = "Grouped: off";
                chip.SetResourceReference(Control.ForegroundProperty, "MutedBrush");
            }
            foreach (string name in new[] { "Group1", "Group2", "Group3" }) F<ComboBox>(name).IsEnabled = !state.GroupBySort;
        }

        private void ToggleGroupBySort()
        {
            state.GroupBySort = !state.GroupBySort;
            state.Collapsed = new HashSet<string>(StringComparer.Ordinal);
            settings["group_by_sort"] = ShtmCore.BoolText(state.GroupBySort);
            ShtmCore.TrySave(settings);
            Redraw(false);
        }

        private void DebugChanged()
        {
            settings["debug"] = ShtmCore.BoolText(F<CheckBox>("DebugBox").IsChecked == true);
            ShtmCore.TrySave(settings);
        }

        /// <summary>A column's tick list: the values on the sheets the other filters let through, with counts.</summary>
        private Dictionary<string, int> Distinct(string key)
        {
            return ShtmRows.ValuesAllowed(sheets, state, key);
        }

        private List<string> DistinctValues(string key)
        {
            return Distinct(key).Keys.OrderBy(v => v, ShtmCore.Natural).ToList();
        }

        public void SetStatus(string text)
        {
            try
            {
                F<TextBlock>("StatusText").Text = text;
            }
            catch (Exception)
            {
            }
        }

        // ============ grouping ============

        private void FillGroupBoxes()
        {
            var options = new List<string> { NoGroup };
            options.AddRange(state.Columns);
            string[] names = { "Group1", "Group2", "Group3" };
            for (int index = 0; index < names.Length; index++)
            {
                var box = F<ComboBox>(names[index]);
                box.Items.Clear();
                foreach (string option in options) box.Items.Add(ShtmUi.ComboItem(option));
                string current = index < state.GroupBy.Count ? state.GroupBy[index] : NoGroup;
                box.SelectedIndex = Math.Max(0, options.IndexOf(current));
            }
        }

        private void GroupingChanged()
        {
            var chosen = new List<string>();
            foreach (string name in new[] { "Group1", "Group2", "Group3" })
            {
                string text = ShtmUi.ComboText(F<ComboBox>(name));
                if (text.Length > 0 && text != NoGroup && !chosen.Contains(text)) chosen.Add(text);
            }
            state.GroupBy = chosen;
            state.Collapsed = new HashSet<string>(StringComparer.Ordinal);
            settings["group_by"] = ShtmCore.JoinList(chosen);
            ShtmCore.TrySave(settings);
            Redraw(false);
        }

        private void ExpandAll()
        {
            state.Collapsed = new HashSet<string>(StringComparer.Ordinal);
            Redraw(false);
        }

        /// <summary>Every group key, not just the ones drawn: a collapsed parent hides its children.</summary>
        private void CollapseAll()
        {
            HashSet<string> keys = ShtmRows.AllGroupKeys(sheets, state);
            if (keys.Count > 0) state.Collapsed = keys;
            Redraw(false);
        }

        private void GridClick(MouseButtonEventArgs e)
        {
            DataGridRow row = ShtmUi.HitRow(e.OriginalSource);
            if (row == null) return;
            var item = row.Item as ShtmRow;
            if (item == null || item.Kind != "group") return;
            if (!state.Collapsed.Remove(item.Key)) state.Collapsed.Add(item.Key);
            e.Handled = true;
            Redraw(false);
        }

        private void ClearFilters()
        {
            state.ClearFilters();
            F<TextBox>("SearchAll").Text = "";
            Redraw(true);
        }

        // ============ columns ============

        private void ColumnsPopup()
        {
            var sender = F<Button>("AddColumnBtn");
            var popup = new Popup { Placement = PlacementMode.Bottom, PlacementTarget = sender, StaysOpen = false, AllowsTransparency = true };
            var shell = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(8), MinWidth = 300 };
            shell.SetResourceReference(Border.BackgroundProperty, "CardBg");
            shell.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
            var body = new StackPanel();
            TextBox search = ShtmUi.TextBoxOf("search parameters", null, "Txt.Small");
            body.Children.Add(search);
            var listing = new ListBox { MaxHeight = 420, Margin = new Thickness(0, 6, 0, 0) };
            ShtmUi.Styled(listing, "Lst.Flat");
            body.Children.Add(listing);
            shell.Child = body;
            popup.Child = shell;
            var boxes = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
            List<string> names = AvailableParameters();
            Action<string> fill = needle =>
            {
                listing.Items.Clear();
                boxes.Clear();
                foreach (string name in names)
                {
                    if (!string.IsNullOrEmpty(needle) && !name.ToLowerInvariant().Contains(needle.ToLowerInvariant())) continue;
                    var item = new ListBoxItem();
                    ShtmUi.Styled(item, "Lst.Item");
                    CheckBox box = ShtmUi.CheckBoxOf(name, state.Columns.Contains(name));
                    if (ShtmGridState.FixedColumns.Contains(name)) box.IsEnabled = false;
                    boxes[name] = box;
                    item.Content = box;
                    listing.Items.Add(item);
                }
            };
            search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, e) => ShtmUi.Safe(() => fill(search.Text ?? "")));
            popup.Closed += (s, e) => ShtmUi.Safe(() =>
            {
                var columns = new List<string>(ShtmGridState.FixedColumns);
                foreach (string name in names)
                {
                    if (ShtmGridState.FixedColumns.Contains(name)) continue;
                    CheckBox box;
                    if (boxes.TryGetValue(name, out box))
                    {
                        if (box.IsChecked == true) columns.Add(name);
                    }
                    else if (state.Columns.Contains(name))
                    {
                        columns.Add(name);
                    }
                }
                state.Columns = columns;
                state.DropMissingSorts();
                settings["columns"] = ShtmCore.JoinList(columns.Where(c => !ShtmGridState.FixedColumns.Contains(c)));
                ShtmCore.TrySave(settings);
                FillGroupBoxes();
                Redraw(true);
                var parent = sender.Parent as Panel;
                if (parent != null) parent.Children.Remove(popup);
            });
            fill("");
            var host = sender.Parent as Panel;
            if (host != null) host.Children.Add(popup);
            popup.IsOpen = true;
        }

        // ============ selection ============

        /// <summary>Every sheet picked, by row or by cell, de-duplicated, in table order. Headings are never in it.</summary>
        public List<ShtmSheet> SelectedSheets()
        {
            DataGrid grid = Grid;
            var picked = new List<ShtmSheet>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            Action<object> keep = item =>
            {
                var row = item as ShtmRow;
                if (row == null || row.Kind != "sheet" || row.Sheet == null || !seen.Add(row.Sheet.Key)) return;
                picked.Add(row.Sheet);
            };
            try
            {
                foreach (object item in grid.SelectedItems) keep(item);
            }
            catch (Exception)
            {
            }
            try
            {
                foreach (DataGridCellInfo cell in grid.SelectedCells) keep(cell.Item);
            }
            catch (Exception)
            {
            }
            if (picked.Count == 0)
            {
                try
                {
                    keep(grid.CurrentItem);
                }
                catch (Exception)
                {
                }
            }
            if (picked.Count == 0) return picked;
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].Kind == "sheet" && rows[i].Sheet != null) order[rows[i].Sheet.Key] = i;
            return picked.OrderBy(s =>
            {
                int at;
                return order.TryGetValue(s.Key, out at) ? at : 0;
            }).ToList();
        }

        private void Selection()
        {
            DropHeadings();
            List<ShtmSheet> picked = SelectedSheets();
            var button = F<Button>("DuplicateBtn");
            button.IsEnabled = sheets.Count > 0 && !busy;
            button.Content = picked.Count > 0 ? "Duplicate " + picked.Count + " selected..." : "Duplicate...";
        }

        /// <summary>A heading holds no element: never part of the selection. The flag stops the handler re-entering.</summary>
        private void DropHeadings()
        {
            if (dropping) return;
            DataGrid grid = Grid;
            List<object> unwanted;
            try
            {
                unwanted = grid.SelectedItems.Cast<object>().Where(i => !(i is ShtmRow) || ((ShtmRow)i).Kind != "sheet").ToList();
            }
            catch (Exception)
            {
                return;
            }
            if (unwanted.Count == 0) return;
            dropping = true;
            try
            {
                foreach (object item in unwanted)
                {
                    try
                    {
                        grid.SelectedItems.Remove(item);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            finally
            {
                dropping = false;
            }
        }

        // ============ export ============

        /// <summary>The table as shown, pending edits included, to an .xlsx the user names - and it reads straight back through Import.</summary>
        private void Export()
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv", FileName = "sheets.xlsx", Title = "Export the sheet list",
            };
            if (dialog.ShowDialog(Window) != true) return;
            string path = dialog.FileName;
            var shown = rows.Where(r => r.Kind == "sheet").Select(r => r.Sheet).ToList();
            List<List<string>> table = ShtmEdits.ExportRows(shown, state.Columns, store);
            try
            {
                if (path.ToLowerInvariant().EndsWith(".csv", StringComparison.Ordinal))
                    File.WriteAllText(path, ShtmEdits.ToCsv(table.Cast<IList<string>>()), new UTF8Encoding(true));
                else ShtmXlsx.Write(path, table);
                SetStatus((table.Count - 1) + " row(s) written to " + path);
                ShtmCore.Log("export: " + (table.Count - 1) + " row(s), " + state.Columns.Count + " column(s) to " + path);
            }
            catch (Exception error)
            {
                SetStatus("could not export: " + error.Message);
            }
        }

        // ============ selected cells ============

        /// <summary>The column the cursor is in, which is what the cell commands work on.</summary>
        public string CurrentColumn()
        {
            try
            {
                string key = Grid.CurrentCell.Column == null ? "" : Grid.CurrentCell.Column.SortMemberPath ?? "";
                if (state.Columns.Contains(key)) return key;
            }
            catch (Exception)
            {
            }
            return state.Columns.Count > 0 ? state.Columns[0] : null;
        }

        /// <summary>The selected rows crossed with the current column (or every column), in table order.</summary>
        private List<KeyValuePair<ShtmSheet, string>> SelectedCells(bool wholeRow = false)
        {
            List<ShtmSheet> picked = SelectedSheets();
            var output = new List<KeyValuePair<ShtmSheet, string>>();
            if (picked.Count == 0) return output;
            List<string> columns = wholeRow ? new List<string>(state.Columns) : new List<string>();
            if (!wholeRow)
            {
                string column = CurrentColumn();
                if (column != null) columns.Add(column);
            }
            foreach (ShtmSheet sheet in picked)
                foreach (string column in columns) output.Add(new KeyValuePair<ShtmSheet, string>(sheet, column));
            return output;
        }

        private List<KeyValuePair<ShtmSheet, string>> Writable(List<KeyValuePair<ShtmSheet, string>> cells)
        {
            var kept = cells.Where(c => !c.Key.ReadOnly.Contains(c.Value)).ToList();
            int blocked = cells.Count - kept.Count;
            if (blocked > 0) SetStatus(blocked + " cell(s) are read only and were left alone");
            return kept;
        }

        private bool Copy(bool cut)
        {
            var cells = SelectedCells();
            if (cells.Count == 0) return false;
            var block = new List<KeyValuePair<ShtmSheet, List<string>>>();
            var marks = new List<CellRef>();
            foreach (var cell in cells)
            {
                if (block.Count == 0 || !ReferenceEquals(block[block.Count - 1].Key, cell.Key))
                    block.Add(new KeyValuePair<ShtmSheet, List<string>>(cell.Key, new List<string>()));
                block[block.Count - 1].Value.Add(store.ValueOf(cell.Key, cell.Value));
                marks.Add(new CellRef(cell.Key.Key, cell.Value));
            }
            string text = ShtmFill.ToBlock(block.Select(b => (IList<string>)b.Value));
            try
            {
                Clipboard.SetText(text);
            }
            catch (Exception)
            {
                SetStatus("the clipboard would not take it");
                return true;
            }
            store.MarkCopied(marks);
            if (cut) store.Take(Writable(cells).Select(c => new ShtmEdit(c.Key.Key, c.Value, c.Key.Value(c.Value), "")));
            Redraw(true);
            SetStatus(cells.Count + " cell(s) copied");
            return true;
        }

        private bool Paste()
        {
            var cells = Writable(SelectedCells());
            if (cells.Count == 0) return false;
            string text;
            try
            {
                text = Clipboard.GetText();
            }
            catch (Exception)
            {
                text = "";
            }
            List<string[]> block = ShtmFill.ParseBlock(text);
            if (block.Count == 0) return false;
            var data = rows.Where(r => r.Kind == "sheet").Select(r => r.Sheet).ToList();
            var plan = ShtmFill.PastePlan(block, cells, state.Columns, data);
            var edits = plan.Where(p => !p.Item1.ReadOnly.Contains(p.Item2)).Select(p => new ShtmEdit(p.Item1.Key, p.Item2, p.Item1.Value(p.Item2), p.Item3));
            int changed = store.Take(edits);
            store.ClearCopied();
            Redraw(true);
            SetStatus(changed + " cell(s) pasted");
            return true;
        }

        /// <summary>Ctrl+D fills the selection from its first row; Ctrl+E does the same but numbers a value that has none.</summary>
        private bool FillDown(bool series)
        {
            var cells = Writable(SelectedCells());
            if (cells.Count < 2) return false;
            var edits = new List<ShtmEdit>();
            foreach (var group in cells.GroupBy(c => c.Value))
            {
                var columnSheets = group.Select(c => c.Key).ToList();
                string seed = store.ValueOf(columnSheets[0], group.Key);
                List<string> plan = series ? ShtmFill.FillSeries(new[] { seed }, columnSheets.Count - 1, true)
                                           : ShtmFill.FillPlan(new[] { seed }, columnSheets.Count - 1, true);
                for (int index = 1; index < columnSheets.Count; index++)
                    edits.Add(new ShtmEdit(columnSheets[index].Key, group.Key, columnSheets[index].Value(group.Key), plan[index - 1]));
            }
            int changed = store.Take(edits);
            Redraw(true);
            SetStatus(changed + " cell(s) filled");
            return true;
        }

        private bool ClearCells()
        {
            var cells = Writable(SelectedCells());
            if (cells.Count == 0) return false;
            int changed = store.Take(cells.Select(c => new ShtmEdit(c.Key.Key, c.Value, c.Key.Value(c.Value), "")));
            Redraw(true);
            SetStatus(changed + " cell(s) cleared");
            return true;
        }

        private bool EditCurrent()
        {
            DataGrid grid = Grid;
            List<DataGridCellInfo> cells;
            try
            {
                cells = grid.SelectedCells.ToList();
            }
            catch (Exception)
            {
                return false;
            }
            if (cells.Count == 0) return false;
            var row = cells[0].Item as ShtmRow;
            if (row == null || row.Kind != "sheet") return false;
            string key = cells[0].Column == null ? "" : cells[0].Column.SortMemberPath ?? "";
            DataGridCell container = CellContainer(grid, row, cells[0].Column);
            if (key.Length == 0 || container == null) return false;
            OpenCellEditor(container, row.Sheet, key);
            return true;
        }

        private bool Undo()
        {
            if (!store.Undo()) return false;
            Redraw(true);
            SetStatus("undone - " + store.Count() + " edit(s) waiting");
            return true;
        }

        private bool Redo()
        {
            if (!store.Redo()) return false;
            Redraw(true);
            SetStatus("redone - " + store.Count() + " edit(s) waiting");
            return true;
        }

        private ContextMenu CellMenu()
        {
            var menu = new ContextMenu();
            ShtmUi.Styled(menu, "Menu.Flat");
            Action<string, Action, bool> entry = (text, action, gap) =>
            {
                if (gap) menu.Items.Add(new Separator());
                var item = new MenuItem { Header = text };
                ShtmUi.Styled(item, "MenuItem.Flat");
                item.Click += ShtmUi.Click(action);
                menu.Items.Add(item);
            };
            entry("Copy\tCtrl+C", () => Copy(false), false);
            entry("Cut\tCtrl+X", () => Copy(true), false);
            entry("Paste\tCtrl+V", () => Paste(), false);
            entry("Fill down\tCtrl+D", () => FillDown(false), true);
            entry("Fill series\tCtrl+E", () => FillDown(true), false);
            entry("Clear\tDelete", () => ClearCells(), false);
            entry("Create unique sequence", () => UniqueSequence(CurrentColumn() ?? state.Columns[0]), true);
            entry("Undo\tCtrl+Z", () => Undo(), true);
            entry("Redo\tCtrl+Y", () => Redo(), false);
            return menu;
        }

        // ============ duplicates ============

        private ContextMenu ColumnMenu(string key)
        {
            var menu = new ContextMenu();
            ShtmUi.Styled(menu, "Menu.Flat");
            Action<string, Action> entry = (text, action) =>
            {
                var item = new MenuItem { Header = text };
                ShtmUi.Styled(item, "MenuItem.Flat");
                item.Click += ShtmUi.Click(action);
                menu.Items.Add(item);
            };
            entry("Highlight duplicates", () => HighlightDups(key));
            entry("Isolate duplicates", () => IsolateDups(key));
            entry("Create unique sequence", () => UniqueSequence(key));
            entry("Clear this column's highlighting", () =>
            {
                highlights.Remove(key);
                Redraw(true);
            });
            entry("Clear this column's filter", () =>
            {
                state.Filters.Remove(key);
                state.Searches.Remove(key);
                Redraw(true);
            });
            return menu;
        }

        private List<string> DupGroups(string key)
        {
            var shown = rows.Where(r => r.Kind == "sheet").Select(r => r.Sheet).ToList();
            return ShtmFill.DuplicateGroups(shown.Select(s => store.ValueOf(s, key)).ToList());
        }

        private void HighlightDups(string key)
        {
            List<string> groups = DupGroups(key);
            if (groups.Count == 0)
            {
                highlights.Remove(key);
                SetStatus("no duplicate values in " + key);
            }
            else
            {
                var map = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < groups.Count; i++) map[groups[i]] = i;
                highlights[key] = map;
                SetStatus(groups.Count + " set(s) of duplicates in " + key);
            }
            Redraw(true);
        }

        private void IsolateDups(string key)
        {
            List<string> groups = DupGroups(key);
            if (groups.Count == 0)
            {
                SetStatus("no duplicate values in " + key);
                return;
            }
            HighlightDups(key);
            var wanted = new HashSet<string>(groups, StringComparer.Ordinal);
            state.Filters[key] = new HashSet<string>(DistinctValues(key).Where(v => wanted.Contains(v.Trim().ToLowerInvariant())), StringComparer.Ordinal);
            Redraw(true);
        }

        private void UniqueSequence(string key)
        {
            var cells = Writable(SelectedSheets().Select(s => new KeyValuePair<ShtmSheet, string>(s, key)).ToList());
            if (cells.Count == 0)
            {
                SetStatus("pick the rows to renumber first");
                return;
            }
            var chosen = new HashSet<ShtmSheet>(cells.Select(c => c.Key));
            var taken = sheets.Where(s => !chosen.Contains(s)).Select(s => store.ValueOf(s, key)).ToList();
            var plan = ShtmFill.UniqueSequence(cells.Select(c => store.ValueOf(c.Key, key)).ToList(), taken);
            var edits = cells.Select((c, i) => new ShtmEdit(c.Key.Key, c.Value, c.Key.Value(c.Value), plan[i].Value));
            int changed = store.Take(edits);
            Redraw(true);
            SetStatus(changed + " value(s) renumbered to be unique");
        }

        // ============ editing ============

        private List<ShtmSheet> ShownSheets()
        {
            return rows.Where(r => r.Kind == "sheet").Select(r => r.Sheet).ToList();
        }

        private void EditDialog()
        {
            var dialog = new ShtmEditDialog(state.Columns, SelectedSheets(), ShownSheets(), store, mode, Window);
            List<ShtmEdit> edits = dialog.Show();
            if (edits.Count == 0) return;
            int changed = store.Take(edits);
            Redraw(false);
            SetStatus(changed + " edit(s) added - " + store.Count() + " waiting for Apply");
        }

        private void DiscardEdits()
        {
            int count = store.Count();
            if (count == 0) return;
            if (!ShtmUi.Confirm(mode, Window, "Discard edits", "Throw away " + count + " pending edit(s)? Nothing has been written to the model.", "Discard",
                                "Keep them")) return;
            store.Clear();
            Redraw(false);
        }

        /// <summary>Edit one cell in place: a popup with a text box over it. Enter keeps it, Escape drops it, clicking away keeps it.</summary>
        private void CellDoubleClick(MouseButtonEventArgs e)
        {
            DataGridCell cell = CellUnder(e.OriginalSource as DependencyObject);
            if (cell == null) return;
            string key = cell.Column == null ? "" : cell.Column.SortMemberPath ?? "";
            var row = cell.DataContext as ShtmRow;
            if (key.Length == 0 || row == null || row.Kind != "sheet" || row.Sheet == null) return;
            if (row.Sheet.ReadOnly.Contains(key))
            {
                SetStatus(key + " is not editable on this sheet");
                return;
            }
            OpenCellEditor(cell, row.Sheet, key);
        }

        private void OpenCellEditor(FrameworkElement cell, ShtmSheet sheet, string key)
        {
            CloseCellEditor();
            var popup = new Popup { Placement = PlacementMode.Relative, PlacementTarget = cell, StaysOpen = false, AllowsTransparency = true };
            TextBox box = ShtmUi.TextBoxOf("", null, "Txt.Field");
            box.Text = store.ValueOf(sheet, key);
            box.MinWidth = Math.Max(160, cell.ActualWidth);
            box.Tag = key;
            popup.Child = box;
            bool keep = true;
            box.KeyDown += (s, e) => ShtmUi.Safe(() =>
            {
                if (e.Key == System.Windows.Input.Key.Enter || e.Key == System.Windows.Input.Key.Return) popup.IsOpen = false;
                else if (e.Key == System.Windows.Input.Key.Escape)
                {
                    keep = false;
                    popup.IsOpen = false;
                }
            });
            popup.Closed += (s, e) => ShtmUi.Safe(() =>
            {
                if (keep)
                {
                    bool changed = store.Set(sheet.Key, key, sheet.Value(key), box.Text ?? "");
                    Redraw(false);
                    if (changed) SetStatus(store.Count() + " edit(s) waiting for Apply");
                }
                cellEditor = null;
            });
            cellEditor = popup;
            popup.IsOpen = true;
            box.Focus();
            box.SelectAll();
        }

        private void CloseCellEditor()
        {
            Popup popup = cellEditor;
            if (popup == null) return;
            try
            {
                popup.IsOpen = false;
            }
            catch (Exception)
            {
            }
            cellEditor = null;
        }

        private void ApplyEdits()
        {
            if (busy || store.Count() == 0) return;
            List<string> blocked = ShtmEdits.Blockers(store, sheets);
            if (blocked.Count > 0)
            {
                ShtmUi.Message(mode, Window, "Cannot apply", string.Join("\n", blocked));
                return;
            }
            string summary = ShtmEdits.ApplySummary(store);
            if (ShtmCore.AsBool(ShtmCore.Get(settings, "confirm_before_write", "1")) &&
                !ShtmUi.Confirm(mode, Window, "About to write", summary, "Apply", "Not yet")) return;
            var job = new ShtmEditJob { Edits = store.Jobs(), Doc = doc, Debug = F<CheckBox>("DebugBox").IsChecked == true };
            busy = true;
            PaintEditButtons();
            SetStatus("applying " + job.Edits.Count + " edit(s)...");
            guard.Active = true;
            guard.Suppressed.Clear();
            editor.Job = job;
            ExternalEventRequest request = editEvent.Raise();
            ShtmCore.Log("apply: " + job.Edits.Count + " edit(s) on " + store.SheetsTouched() + " sheet(s), request " + request);
            if (request == ExternalEventRequest.Accepted) return;
            busy = false;
            guard.Active = false;
            editor.Job = null;
            PaintEditButtons();
            SetStatus("Revit would not accept the request (" + request + ")");
        }

        private void EditResults(ShtmWrite.EditReport report)
        {
            guard.Active = false;
            busy = false;
            // every edit that provably landed is no longer pending; the rest stay so they can be tried again
            if (report.Problems.Count == 0) store.Clear();
            else
            {
                DropWritten();
                foreach (string[] refusal in report.Refused) store.MarkRefused(refusal[0], refusal[1], refusal[2]);
            }
            Reload();
            var lines = new List<string> { report.Written + " cell(s) written and read back" };
            if (guard.Suppressed.Count > 0) lines.Add("Revit dialogs answered during the run: " + string.Join(", ", guard.Suppressed.Distinct().OrderBy(s => s, StringComparer.Ordinal)));
            if (report.Problems.Count > 0)
            {
                lines.Add("");
                lines.Add("Needs a look:");
                lines.AddRange(report.Problems.Select(p => "  - " + p));
            }
            ShtmCore.Log("apply: " + report.Written + " written, " + report.Problems.Count + " problem(s)");
            string show = ShtmCore.Get(settings, "show_results", "needed");
            if (show != "never" && (show == "always" || report.Problems.Count > 0)) ShtmUi.Message(mode, Window, "Edits applied", string.Join("\n", lines));
            else SetStatus(lines[0]);
            if (ShtmCore.AsBool(ShtmCore.Get(settings, "debug")) && report.Debug.Count > 0) DebugReport(report.Debug);
        }

        /// <summary>After a partial write, keep pending only what the model does not already show.</summary>
        private void DropWritten()
        {
            Dictionary<string, ShtmSheet> fresh;
            try
            {
                fresh = ShtmModel.ReadSheets(doc, settings).ToDictionary(s => s.Key, StringComparer.Ordinal);
            }
            catch (Exception)
            {
                return;
            }
            foreach (var pair in store.Pending.ToList())
            {
                ShtmSheet sheet;
                if (!fresh.TryGetValue(pair.Key.Key, out sheet)) continue;
                if (sheet.Value(pair.Key.Column) == pair.Value) store.Drop(pair.Key.Key, pair.Key.Column);
            }
        }

        private void ImportXlsx()
        {
            var dialog = new OpenFileDialog { Filter = "Excel workbook (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv", Title = "Import a sheet list" };
            if (dialog.ShowDialog(Window) != true) return;
            string path = dialog.FileName;
            List<List<string>> table;
            try
            {
                table = path.ToLowerInvariant().EndsWith(".csv", StringComparison.Ordinal)
                    ? ShtmEdits.FromCsv(new UTF8Encoding(false).GetString(File.ReadAllBytes(path)).TrimStart('\uFEFF'))
                    : ShtmXlsx.Read(path);
            }
            catch (Exception error)
            {
                SetStatus("could not read " + path + ": " + error.Message);
                return;
            }
            var unknown = new List<string>();
            var ignored = new List<string>();
            List<ShtmEdit> edits = ShtmEdits.ImportDiff(sheets, state.Columns, table, unknown, ignored);
            ShtmCore.Log("import: " + path + ", " + table.Count + " row(s), " + edits.Count + " difference(s), " + unknown.Count + " unknown, " + ignored.Count + " ignored");
            var lines = new List<string> { edits.Count + " cell(s) differ from the model" };
            if (ignored.Count > 0) lines.Add("Columns not in the table, ignored: " + string.Join(", ", ignored));
            if (unknown.Count > 0) lines.Add("Sheet numbers matching nothing: " + string.Join(", ", unknown.Take(20)) + (unknown.Count > 20 ? "..." : ""));
            if (edits.Count == 0)
            {
                ShtmUi.Message(mode, Window, "Import", string.Join("\n", lines));
                return;
            }
            lines.Add("");
            lines.Add("Add them as pending edits? Nothing is written until Apply.");
            if (!ShtmUi.Confirm(mode, Window, "Import", string.Join("\n", lines), "Add them", "Cancel")) return;
            int changed = store.Take(edits);
            Redraw(false);
            SetStatus(changed + " edit(s) added from " + path);
        }

        // ============ settings and theme ============

        private void OpenSettings()
        {
            var dialog = new ShtmSettingsWindow(doc, settings, mode, Window);
            Dictionary<string, string> saved = dialog.Show();
            if (saved == null) return;
            settings = saved;
            mode = ShtmCore.Get(saved, "theme", "auto");
            ShtmUi.Apply(Window, mode);
            F<Button>("ThemeChip").Content = ShtmUi.Label(mode);
            ColumnsFromSettings();
            Reload();
            if (builder == null) return;
            try
            {
                builder.ApplyTheme(mode);
                builder.PresetsChanged();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>One theme for the tool: the chip in either window sets both.</summary>
        private void SetTheme(string next)
        {
            mode = next;
            ShtmUi.Apply(Window, mode);
            F<Button>("ThemeChip").Content = ShtmUi.Label(mode);
            settings["theme"] = mode;
            ShtmCore.TrySave(settings);
            Redraw(true);
            if (builder == null) return;
            try
            {
                builder.ApplyTheme(next);
            }
            catch (Exception)
            {
            }
        }

        // ============ the duplicate ============

        /// <summary>Open the builder, modeless; the rows picked here are ticked as its sources.</summary>
        private void Duplicate()
        {
            var picked = SelectedSheets().Select(s => s.Id).ToList();
            if (builder != null)
            {
                try
                {
                    if (builder.Window.IsVisible)
                    {
                        builder.UsePicked(picked);
                        builder.Window.Activate();
                        return;
                    }
                }
                catch (Exception)
                {
                }
                builder = null;
            }
            var made = new ShtmBuilderWindow(doc, settings, sheets, picked, mode, Window, LaunchDuplicate, SetTheme, () => settings, RunTemplateJob);
            made.Window.Closed += (s, e) =>
            {
                if (ReferenceEquals(builder, made)) builder = null;
            };
            builder = made;
            made.Show();
        }

        /// <summary>Send a view template job to Revit; true when Revit took the request (Pending counts: it is in the queue).</summary>
        private bool RunTemplateJob(ShtmTplJob job)
        {
            if (busy)
            {
                SetStatus("busy - wait for the last run to finish");
                return false;
            }
            job.Doc = doc;
            templateHandler.Jobs.Add(job);
            ExternalEventRequest request = templateEvent.Raise();
            ShtmCore.Log("template: " + job.Action + " " + job.Id + ", request " + request);
            if (request == ExternalEventRequest.Accepted || request == ExternalEventRequest.Pending) return true;
            templateHandler.Jobs.Remove(job);
            SetStatus("Revit would not accept the view template request (" + request + ")");
            return false;
        }

        private bool LaunchDuplicate(ShtmDupJob job)
        {
            if (busy)
            {
                SetStatus("busy - wait for the last run to finish");
                return false;
            }
            job.Debug = F<CheckBox>("DebugBox").IsChecked == true;
            job.Doc = doc;
            lastReport = null;
            busy = true;
            F<Button>("DuplicateBtn").IsEnabled = false;
            SetStatus("creating sheets...");
            guard.Active = true;
            guard.Suppressed.Clear();
            handler.Job = job;
            ExternalEventRequest request = dupEvent.Raise();
            ShtmCore.Log("duplicate: " + job.Batches.Count + " set(s), " + job.Batches.Sum(b => b.SheetRows.Count) + " sheet(s), request " + request);
            if (request != ExternalEventRequest.Accepted)
            {
                handler.Job = null;
                guard.Active = false;
                busy = false;
                SetStatus("Revit would not accept the request (" + request + ") - nothing was written");
                Selection();
                return false;
            }
            Watch(job);
            return true;
        }

        /// <summary>Accepted is not started: if Revit has not picked the job up in 20 s it is withdrawn and both windows freed.</summary>
        private void Watch(ShtmDupJob job)
        {
            watchdog = ShtmUi.Debounce(20000, () =>
            {
                if (!ReferenceEquals(handler.Job, job)) return;
                handler.Job = null;
                guard.Active = false;
                ShtmDupReport report = ShtmDupReport.Failed("Revit did not start the job within 20 seconds - is a dialog or command open in Revit? Nothing was written.");
                ShtmCore.Log("duplicate: withdrawn after 20 s, Revit never ran it");
                foreach (Action<ShtmDupReport> callback in new[] { job.Done, (Action<ShtmDupReport>)Results })
                {
                    if (callback == null) continue;
                    try
                    {
                        callback(report);
                    }
                    catch (Exception error)
                    {
                        ShtmCore.Log("a withdrawn job's callback failed: " + error.Message);
                    }
                }
            });
            watchdog.Start();
        }

        /// <summary>From inside the external event, between transactions - pumping at Render priority makes the band move.</summary>
        private void Progress(int percent, int done, int count, string label)
        {
            try
            {
                var band = F<FrameworkElement>("ProgressBand");
                F<FrameworkElement>("ProgressFill").Width = Math.Max(0.0, band.ActualWidth) * Math.Max(0, Math.Min(100, percent)) / 100.0;
                F<TextBlock>("ProgressText").Text = (label + "  " + done + " of " + count).Trim();
                ShtmUi.Pump(Window.Dispatcher);
            }
            catch (Exception)
            {
            }
        }

        private void Results(ShtmDupReport report)
        {
            guard.Active = false;
            busy = false;
            lastReport = report;
            bool debug = ShtmCore.AsBool(ShtmCore.Get(settings, "debug"));
            if (debug && guard.Suppressed.Count > 0)
                report.Debug.Add("Revit dialogs answered: " + string.Join(", ", guard.Suppressed.Distinct().OrderBy(s => s, StringComparer.Ordinal)));
            F<UIElement>("ProgressBand").Visibility = Visibility.Collapsed;
            F<TextBlock>("ProgressText").Text = "";
            // the sheets just made join the Revit-selection filter, so a filtered table does not hide what the run made
            var made = report.Sheets.Select(s => s.Id).ToList();
            if (made.Count > 0 && revitPicked.Count > 0)
            {
                int before = revitPicked.Count;
                revitPicked = revitPicked.Concat(made.Where(i => !revitPicked.Contains(i))).ToList();
                if (state.OnlyIds != null) state.OnlyIds = new HashSet<string>(revitPicked.Select(ShtmModel.Text), StringComparer.Ordinal);
                F<CheckBox>("OnlyPickedBox").Content = "Only the " + ShtmCore.Plural(before, "sheet") + " selected in Revit, and the " + made.Count + " just made";
            }
            ShtmCore.Log("result: " + report.Confirmed + " sheet(s) confirmed, " + report.Views + " view(s) created, " + report.Reused + " reused, " + report.Placed +
                         " placed, " + report.Problems.Count + " problem(s)");
            SetStatus(report.Confirmed + " sheet(s) made, " + report.Views + " view(s) created, " + report.Placed + " view(s) placed" +
                      (report.Problems.Count > 0 ? ", " + report.Problems.Count + " to look at" : ""));
            Reload();
            string show = ShtmCore.Get(settings, "show_results", "needed");
            bool quiet = show == "never" || (show == "needed" && report.Problems.Count == 0 && report.Notes.Count == 0);
            if (!quiet)
            {
                var lines = new List<string>
                {
                    report.Confirmed + " sheet(s) are in the model on their new numbers",
                    report.Views + " view(s) created, " + report.Reused + " reused, " + report.Placed + " placed on the new sheets",
                };
                if (guard.Suppressed.Count > 0) lines.Add("Revit dialogs answered during the run: " + string.Join(", ", guard.Suppressed.Distinct().OrderBy(s => s, StringComparer.Ordinal)));
                if (report.Problems.Count > 0)
                {
                    lines.Add("");
                    lines.Add("Needs a look:");
                    lines.AddRange(report.Problems.Select(p => "  - " + p));
                }
                ShtmUi.Message(mode, Window, "Duplicate finished", string.Join("\n", lines));
            }
            OfferToOpen(report);
            if (debug) DebugReport(report.Debug.Concat(report.Problems.Select(p => "problem: " + p)).ToList());
        }

        private void OfferToOpen(ShtmDupReport report)
        {
            if (report.Sheets.Count == 0) return;
            var labels = report.Sheets.Select(s => s.Number + "  -  " + s.Name).ToList();
            string picked = ShtmUi.Choose(mode, Window, "Open a new sheet", report.Sheets.Count + " new sheet(s). Open one of them?", labels);
            if (picked == null) return;
            int index = Math.Max(0, labels.IndexOf(picked));
            opener.SheetId = report.Sheets[index].Id;
            ExternalEventRequest request = openEvent.Raise();
            if (request != ExternalEventRequest.Accepted) SetStatus("Revit would not accept the request to open the sheet (" + request + ")");
        }

        /// <summary>Everything the run saw, under a build line, written to a file and shown - so a failure can be sent back.</summary>
        private void DebugReport(List<string> lines)
        {
            var all = new List<string> { "RevoBIM Sheet Manager v" + ShtmCore.Version + " | " + RevoBuild.Info(), "model: " + doc.Title, "" };
            all.AddRange(lines.Count > 0 ? lines : new List<string> { "the run recorded nothing" });
            string text = string.Join("\n", all);
            string path = ShtmCore.WriteText("sheet_manager_debug.txt", text);
            string head = path.Length > 0 ? "Written to " + path + "\n\n" : "It could not be written to a file.\n\n";
            if (ShtmUi.Message(mode, Window, "Debug report", head + text, new[] { "Copy to clipboard", "Close" }, 900, 680) == 0)
                CopyText(text, "the debug report is on the clipboard");
        }

        // ============ lifetime ============

        private void Closing()
        {
            ShtmCore.TrySave(settings);
        }

        private void ClosingGuard(object sender, CancelEventArgs e)
        {
            if (!busy) return;
            e.Cancel = true;
            SetStatus("Revit is part way through a job - this window closes when it finishes");
        }

        public void Show()
        {
            try
            {
                new WindowInteropHelper(Window).Owner = uiapp.MainWindowHandle;
            }
            catch (Exception)
            {
            }
            // measured after the first render: the row containers do not exist until the grid has been laid out
            Window.ContentRendered += (s, e) => ShtmUi.Safe(() =>
            {
                if (widths.Count == 0) widths = ShtmGrid.Autofit(Grid);
            });
            Window.Closed += (s, e) =>
            {
                ShtmCore.TrySave(settings);
                guard.Unhook();
                if (ReferenceEquals(Current, this)) Current = null;
            };
            Current = this;
            Window.Show();
        }

        // ============ cells in the grid ============

        private static DataGridCell CellContainer(DataGrid grid, object row, DataGridColumn column)
        {
            try
            {
                var container = grid.ItemContainerGenerator.ContainerFromItem(row) as DataGridRow;
                if (container == null) return null;
                var presenter = Descendant<DataGridCellsPresenter>(container);
                if (presenter == null) return null;
                return presenter.ItemContainerGenerator.ContainerFromIndex(grid.Columns.IndexOf(column)) as DataGridCell;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static T Descendant<T>(DependencyObject element) where T : DependencyObject
        {
            int count = VisualTreeHelper.GetChildrenCount(element);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(element, i);
                var found = child as T ?? Descendant<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        private static DataGridCell CellUnder(DependencyObject element)
        {
            DependencyObject current = element;
            for (int i = 0; i < 40 && current != null; i++)
            {
                var cell = current as DataGridCell;
                if (cell != null) return cell;
                DependencyObject parent = null;
                try
                {
                    if (current is Visual) parent = VisualTreeHelper.GetParent(current);
                }
                catch (Exception)
                {
                }
                current = parent ?? LogicalTreeHelper.GetParent(current);
            }
            return null;
        }
    }
}
