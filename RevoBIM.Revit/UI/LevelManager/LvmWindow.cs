using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.LevelManager;

using Binding = System.Windows.Data.Binding;
using Border = System.Windows.Controls.Border;
using Control = System.Windows.Controls.Control;
using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.LevelManager
{
    /// <summary>The active model is not the one the window was read from.</summary>
    public sealed class LvmModelChanged : Exception
    {
        public LvmModelChanged(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// The Level Manager window (port of lvm_window.LevelManagerWindow): the table of levels, categories and elements on the
    /// Level Management tab, and the Level Autoset tab. Every Revit read and write goes out through the ExternalEvent runner;
    /// the rules it applies live in LvmCore.
    /// </summary>
    public sealed class LvmWindow
    {
        private static readonly string[] BaseTableCols =
        {
            "key", "kind", "indent", "arrow", "tick", "state", "name", "count", "id", "family", "type", "workset", "elev", "above", "note",
        };

        /// <summary>The open window, so a second press of the ribbon button brings it back.</summary>
        public static LvmWindow Current;
        /// <summary>A SelectionChanged hook that could not be removed when its window closed; removed on the next launch.</summary>
        public static LvmSelectionWatch StaleWatch;

        private readonly UIApplication uiapp;
        public readonly ApiRunner Runner;
        private readonly Dictionary<string, string> settings;
        private bool debug;
        private List<string> debugLines = new List<string>();
        private string themeMode;
        private bool? canvasDark;
        public bool Busy;
        public bool Closed;
        public Dictionary<long, ElementId> Ids;
        private string docKey;
        private string docTitle;
        private readonly Dictionary<string, HeaderPart> headerParts = new Dictionary<string, HeaderPart>();
        private Dictionary<string, string> colOf = new Dictionary<string, string>();
        private DataTable tableData;
        private bool quiet;
        private LvmValuePopup popup;
        // Level Autoset tab
        private string tab;
        private List<LvmElement> autoInfos = new List<LvmElement>();
        private Dictionary<long, ElementId> autoIds = new Dictionary<long, ElementId>();
        private long? autoTarget;
        private string autoDoc;
        private readonly List<AutoItem> autoItems = new List<AutoItem>();
        private bool selPending;
        private bool shrunkForPick;
        public LvmSelectionWatch Watch;
        public readonly LvmCore.Model Model;

        public readonly Window Win;
        public readonly LvmChrome Chrome;
        private readonly DataGrid grid;
        private readonly TextBlock status;
        private readonly Button assignBtn;
        private readonly TextBox searchBox;
        private readonly ProgressBar progress;
        private readonly TextBlock progressTxt;
        private readonly FrameworkElement progressRow;
        private readonly WrapPanel chips;
        private readonly FrameworkElement chipsRow;
        private readonly CheckBox debugChk;
        private readonly Button themeBtn;
        private readonly DispatcherTimer timer;
        private readonly DispatcherTimer selTimer;

        private sealed class HeaderPart
        {
            public TextBlock Title;
            public TextBox Box;
            public Button Caret;
            public string Text;
        }

        private sealed class AutoItem
        {
            public ListBoxItem Item;
            public LvmLevel Level;
            public TextBlock Here;
        }

        public LvmWindow(UIApplication uiapp, ApiRunner runner, LvmProjectData data, Dictionary<string, string> settings, List<long> startIds)
        {
            this.uiapp = uiapp;
            Runner = runner;
            this.settings = settings;
            debug = LvmCore.Setting(settings, "debug") == "1";
            themeMode = LvmCore.Setting(settings, "theme");
            canvasDark = LvmRevit.CanvasIsDark(uiapp);
            Ids = data.Ids;
            docKey = data.DocKey;
            docTitle = data.Title;
            string savedTab = LvmCore.Setting(settings, "tab");
            tab = savedTab == "autoset" ? "autoset" : "manage";
            Model = new LvmCore.Model(data.Levels, data.Elements, LvmCore.SplitParams(LvmCore.Setting(settings, "params")));
            Model.ShowWorkset = data.Workshared;

            Win = (Window)LvmUi.LoadXaml("LevelManager.xaml");
            LvmUi.Themed(Win, Palette());
            grid = (DataGrid)Find("Table");
            status = (TextBlock)Find("StatusTxt");
            assignBtn = (Button)Find("AssignBtn");
            searchBox = (TextBox)Find("SearchBox");
            progress = (ProgressBar)Find("Progress");
            progressTxt = (TextBlock)Find("ProgressTxt");
            progressRow = (FrameworkElement)Find("ProgressRow");
            chips = (WrapPanel)Find("Chips");
            chipsRow = (FrameworkElement)Find("ChipsRow");
            debugChk = (CheckBox)Find("DebugChk");
            themeBtn = (Button)Find("ThemeBtn");

            ((TextBlock)Find("VersionTxt")).Text = "v" + LvmCore.Version;
            var logo = (Image)Find("Logo");
            LvmUi.SetLogo(logo);
            Chrome = new LvmChrome(Win, (Button)Find("FullBtn"), (Grid)Find("Grips"), (FrameworkElement)Find("FullGlyph"), null);
            // never DragMove the parked bar while a job (a pick) runs in Revit
            Chrome.BlockDrag = () => Runner.Running;
            // Three slow clicks on the logo open the RevoBIM Arcade.
            EggHook.Attach(Win, ThemeName, logo);

            Icons();
            RestoreBounds();
            debugChk.IsChecked = debug;

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            timer.Tick += Guard("timer", () =>
            {
                timer.Stop();
                PaintHeaders();
                Render();
            });
            // Revit fires SelectionChanged on every click; read it once it settles
            selTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            selTimer.Tick += Guard("selection timer", () =>
            {
                selTimer.Stop();
                RefreshSelection();
            });

            runner.Dispatcher = Win.Dispatcher;
            runner.OnBusy = SetBusy;
            runner.Log = Dlog;

            Wire();
            BuildColumns();
            BuildChips();
            BuildAutoLevels();
            Watch = new LvmSelectionWatch(uiapp, OnRevitSelection);
            Watch.Hook();

            string firstNote = "";
            if (startIds != null && startIds.Count > 0)
            {
                int n = Model.TickIds(startIds);
                if (n > 0)
                {
                    Model.OpenLevelsOf(startIds);
                    firstNote = "Opened on " + n + " element" + LvmCore.Plural(n) + " selected in Revit - ticked.";
                }
            }
            Render();
            if (firstNote.Length > 0) status.Text = firstNote + LvmCore.Dot + status.Text;
            Dlog("open: Revit " + SafeVersion() + ", " + docTitle + " (" + Model.Levels.Count + " levels, " + Model.Total() + " elements" +
                 (data.Workshared ? ", workshared" : "") + ", " + data.Skipped + " unreadable), theme " + themeMode + " -> " + ThemeName() +
                 ", tab " + tab + ", parameter columns: " + (Model.ParamCols.Count > 0 ? string.Join(" | ", Model.ParamCols) : "none"));
            ShowTab(tab);
        }

        private string SafeVersion()
        {
            try
            {
                return uiapp.Application.VersionName + " (" + uiapp.Application.VersionBuild + ")";
            }
            catch (Exception)
            {
                return "?";
            }
        }

        private object Find(string name)
        {
            return Win.FindName(name);
        }

        private Button Btn(string name)
        {
            return (Button)Win.FindName(name);
        }

        public void Show()
        {
            RevoChrome.OwnToRevit(Win, uiapp);
            Win.Show();
        }

        /// <summary>A second press of the ribbon button: open it if parked, bring it forward.</summary>
        public void BringBack()
        {
            try
            {
                if (Chrome.Drawer != null && Chrome.Drawer.Parked) Chrome.Drawer.Expand();
                Win.Activate();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Report a handler's failure instead of swallowing it: a silent handler is a dead button nobody can diagnose.</summary>
        private EventHandler Guard(string where, Action fn)
        {
            return (s, a) => Try(where, fn);
        }

        private RoutedEventHandler Click(string where, Action fn)
        {
            return (s, a) => Try(where, fn);
        }

        private void Try(string where, Action fn)
        {
            try
            {
                fn();
            }
            catch (Exception ex)
            {
                ReportError(where, ex.ToString());
            }
        }

        // ---- wiring ------------------------------------------------------------
        private void Icons()
        {
            LvmUi.LineIcon(Btn("ExpandLevelsBtn"), "levels", "Show categories");
            LvmUi.LineIcon(Btn("ExpandBtn"), "expand", "Expand all");
            LvmUi.LineIcon(Btn("CollapseBtn"), "collapse", "Collapse all");
            LvmUi.LineIcon(Btn("ClearFiltersBtn"), "clear", "Clear filters");
            LvmUi.LineIcon(Btn("UntickBtn"), "untick", "Untick all");
            LvmUi.LineIcon(Btn("FromRevitBtn"), "fromrevit", "From Revit selection");
            LvmUi.LineIcon(Btn("AddParamBtn"), "plus", "Add parameter");
            LvmUi.LineIcon(Btn("RefreshBtn"), "refresh", "Refresh");
            LvmUi.LineIcon(Btn("CopyDebugBtn"), "copy", "Copy debug");
            LvmUi.LineIcon(Btn("SelectBtn"), "select", "Select in Revit");
            LvmUi.LineIcon(Btn("IsolateBtn"), "cube", "Isolate in 3D in Revit");
            LvmUi.LineIcon(Btn("DeleteLevelBtn"), "delete", "Delete Level");
            LvmUi.LineIcon(assignBtn, "assign", "Assign Level");
            LvmUi.LineIcon(themeBtn, "theme", LvmCore.ThemeLabel(themeMode));
            LvmUi.LineIcon(Btn("ManageTab"), "manage", "Level Management");
            LvmUi.LineIcon(Btn("AutosetTab"), "autoset", "Level Autoset");
            LvmUi.LineIcon(Btn("PickBtn"), "pick", "Select Elements");
            LvmUi.LineIcon(Btn("ReadSelBtn"), "refresh", "Read selection");
            LvmUi.LineIcon(Btn("ClearSelBtn"), "clear", "Clear");
            LvmUi.LineIcon(Btn("SetLevelBtn"), "setlevel", "Set Level");
        }

        private void Wire()
        {
            Btn("ExpandLevelsBtn").Click += Click("show categories", () =>
            {
                Model.ExpandAll(false);
                Render();
            });
            Btn("ExpandBtn").Click += Click("expand all", () =>
            {
                Model.ExpandAll(true);
                Render();
            });
            Btn("CollapseBtn").Click += Click("collapse all", () =>
            {
                Model.CollapseAll();
                Render();
            });
            Btn("ClearFiltersBtn").Click += Click("clear filters", OnClearFilters);
            Btn("UntickBtn").Click += Click("untick", () =>
            {
                Model.UntickAll();
                RefreshTicks();
            });
            Btn("FromRevitBtn").Click += Click("from revit", OnFromRevit);
            Btn("AddParamBtn").Click += Click("add parameter", OnAddParam);
            Btn("RefreshBtn").Click += Click("refresh", OnRefresh);
            Btn("CopyDebugBtn").Click += Click("copy debug", OnCopyDebug);
            Btn("SelectBtn").Click += Click("select", () => SelectIds(ChosenIds(), false));
            Btn("IsolateBtn").Click += Click("isolate", OnIsolate);
            Btn("DeleteLevelBtn").Click += Click("delete level", OnDeleteLevel);
            assignBtn.Click += Click("assign", OnAssign);
            Btn("ManageTab").Click += Click("tab", () => ShowTab("manage"));
            Btn("AutosetTab").Click += Click("tab", () => ShowTab("autoset"));
            Btn("PickBtn").Click += Click("pick", OnPick);
            Btn("ReadSelBtn").Click += Click("read selection", RefreshSelection);
            Btn("ClearSelBtn").Click += Click("clear selection", OnClearSelection);
            Btn("SetLevelBtn").Click += Click("set level", OnSetLevel);
            ((TextBox)Find("AutoLevelSearch")).TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => Try("level search", () => OnAutoLevelSearch(((TextBox)s).Text)));
            ((ListBox)Find("AutoLevelList")).SelectionChanged += (s, a) => Try("level pick", OnAutoLevelPick);
            themeBtn.Click += Click("theme", OnTheme);
            debugChk.Click += Click("debug", OnDebug);
            searchBox.TextChanged += (s, a) => Try("search", () =>
            {
                Model.Search = searchBox.Text ?? "";
                Model.FilterCollapsed = new HashSet<string>();
                Kick();
            });
            grid.PreviewMouseLeftButtonDown += (s, a) => Try("table click", () => OnGridDown(a));
            grid.MouseDoubleClick += (s, a) => Try("table double click", () => OnGridDouble(a));
            grid.SelectionChanged += (s, a) => Try("table selection", () =>
            {
                if (!quiet) UpdateStatus();
            });
            grid.PreviewKeyDown += (s, a) => Try("table key", () => OnGridKey(a));
            Win.Activated += Guard("activated", OnActivated);
            Win.Closing += (s, a) => Try("closing", () => OnClosing(a));
            Win.Closed += Guard("closed", OnClosed);
        }

        // ---- theme ---------------------------------------------------------------
        public Dictionary<string, string> Palette()
        {
            return LvmCore.PaletteFor(themeMode, canvasDark);
        }

        public string ThemeName()
        {
            return LvmCore.ResolveTheme(themeMode, canvasDark);
        }

        /// <summary>Rows the tool shows and hides go through the drawer, so nothing pops up inside the parked bar.</summary>
        private void SetVis(UIElement element, Visibility value)
        {
            if (Chrome != null) Chrome.SetVisibility(element, value);
            else element.Visibility = value;
        }

        private void OnTheme()
        {
            themeMode = LvmCore.NextThemeMode(themeMode);
            if (themeMode == "auto") canvasDark = LvmRevit.CanvasIsDark(uiapp);
            LvmUi.ApplyPalette(Win, Palette());
            LvmUi.SetLabel(themeBtn, LvmCore.ThemeLabel(themeMode));
            settings["theme"] = themeMode;
            LvmCore.SaveSettings(settings);
            Dlog("theme: " + themeMode + " -> " + ThemeName());
        }

        private void OnActivated()
        {
            if (themeMode != "auto") return;
            bool? now = LvmRevit.CanvasIsDark(uiapp);
            if (now != null && now != canvasDark)
            {
                canvasDark = now;
                LvmUi.ApplyPalette(Win, Palette());
            }
        }

        // ---- columns -------------------------------------------------------------
        private void BuildColumns()
        {
            grid.Columns.Clear();
            headerParts.Clear();
            colOf = new Dictionary<string, string>();
            var spec = LvmCore.Columns.ToDictionary(c => c.Key);
            int paramIndex = 0;
            foreach (string key in Model.VisibleKeys())
            {
                string colName, title;
                double minW, weight;
                bool filterable, numeric;
                if (LvmCore.IsParamKey(key))
                {
                    colName = "p" + paramIndex++;
                    title = LvmCore.ParamName(key);
                    minW = 120;
                    weight = 1.0;
                    filterable = true;
                    numeric = false;
                }
                else
                {
                    LvmCore.Column c = spec[key];
                    colName = key;
                    title = c.Heading;
                    minW = c.MinWidth;
                    weight = c.Weight;
                    filterable = c.Filterable;
                    numeric = c.Numeric;
                }
                colOf[key] = colName;
                DataGridColumn col;
                if (key == "name")
                {
                    col = new DataGridTemplateColumn { CellTemplate = (DataTemplate)LvmUi.LoadXaml("TreeCell.xaml") };
                }
                else
                {
                    var text = new DataGridTextColumn { Binding = new Binding(colName) };
                    var style = Win.TryFindResource(numeric ? "CellNumber" : "CellText") as Style;
                    if (style != null) text.ElementStyle = style;
                    col = text;
                }
                col.Header = MakeHeader(key, title, filterable && key != "count");
                col.MinWidth = minW;
                col.Width = new DataGridLength(weight, DataGridLengthUnitType.Star);
                grid.Columns.Add(col);
            }
            grid.SetResourceReference(DataGrid.RowStyleProperty, "LvmRow");
            PaintHeaders();
        }

        private FrameworkElement MakeHeader(string key, string title, bool filterable)
        {
            var panel = new StackPanel();
            var titleTb = new TextBlock
            {
                Text = title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 4), ToolTip = "Click to sort, Shift+click to add a level",
            };
            if (key != "count")
            {
                titleTb.Cursor = Cursors.Hand;
                // the header is a ButtonBase that captures the mouse on the way down, so the sort is taken on the preview
                titleTb.PreviewMouseLeftButtonDown += (s, a) => Try("sort", () =>
                {
                    Model.ClickSort(key, RevoChrome.ShiftDown());
                    PaintHeaders();
                    Render();
                    a.Handled = true;
                });
            }
            panel.Children.Add(titleTb);
            TextBox box = null;
            Button caret = null;
            if (filterable)
            {
                var dock = new DockPanel();
                caret = new Button { Width = 24, Height = 24, Margin = new Thickness(3, 0, 0, 0), Padding = new Thickness(0), ToolTip = "Pick values to show" };
                LvmUi.LineIcon(caret, "caret", "");
                DockPanel.SetDock(caret, Dock.Right);
                Button anchor = caret;
                caret.Click += (s, a) => Try("value list", () => OpenValuePopup(key, anchor));
                dock.Children.Add(caret);
                string current;
                box = new TextBox
                {
                    Height = 24, Tag = "filter", Padding = new Thickness(3, 1, 3, 1),
                    Text = Model.ColFilters.TryGetValue(key, out current) ? current ?? "" : "",
                };
                TextBox filterBox = box;
                box.TextChanged += (s, a) => Try("filter", () =>
                {
                    Model.ColFilters[key] = filterBox.Text ?? "";
                    Model.FilterCollapsed = new HashSet<string>();
                    Kick();
                });
                dock.Children.Add(box);
                panel.Children.Add(dock);
            }
            headerParts[key] = new HeaderPart { Title = titleTb, Box = box, Caret = caret, Text = title };
            return panel;
        }

        private void PaintHeaders()
        {
            foreach (KeyValuePair<string, HeaderPart> kv in headerParts)
            {
                HeaderPart part = kv.Value;
                string badge = Model.SortBadge(kv.Key);
                part.Title.Text = badge.Length > 0 ? part.Text + "  " + badge : part.Text;
                part.Title.SetResourceReference(TextBlock.ForegroundProperty, badge.Length > 0 ? "Orange" : "Text");
                if (part.Caret != null)
                {
                    HashSet<string> allowed;
                    bool on = Model.ValFilters.TryGetValue(kv.Key, out allowed) && allowed != null;
                    part.Caret.SetResourceReference(Control.ForegroundProperty, on ? "Orange" : "Muted");
                    part.Caret.SetResourceReference(Control.BorderBrushProperty, on ? "Orange" : "Edge");
                }
            }
        }

        private void BuildChips()
        {
            chips.Children.Clear();
            foreach (string name in Model.ParamCols)
            {
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), Padding = new Thickness(8, 1, 2, 1),
                    Margin = new Thickness(0, 0, 6, 4),
                };
                chip.SetResourceReference(Border.BorderBrushProperty, "Blue");
                chip.SetResourceReference(Border.BackgroundProperty, "Card");
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(LvmUi.TextBlock(name));
                var x = new Button
                {
                    Width = 20, Height = 20, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), BorderThickness = new Thickness(0),
                    ToolTip = "Remove this column",
                };
                LvmUi.LineIcon(x, "close", "");
                string param = name;
                x.Click += Click("remove column", () => RemoveParam(param));
                row.Children.Add(x);
                chip.Child = row;
                chips.Children.Add(chip);
            }
            SetVis(chipsRow, Model.ParamCols.Count > 0 ? Visibility.Visible : Visibility.Collapsed);
        }

        private void RemoveParam(string name)
        {
            string key = LvmCore.ParamKey(name);
            Model.ParamCols = Model.ParamCols.Where(p => p != name).ToList();
            Model.ColFilters.Remove(key);
            Model.ValFilters.Remove(key);
            Model.SortStack = Model.SortStack.Where(s => s.Key != key).ToList();
            Model.ResetCache();
            SaveParams();
            BuildColumns();
            BuildChips();
            Render();
            Dlog("columns: removed " + name);
        }

        private void SaveParams()
        {
            settings["params"] = LvmCore.JoinParams(Model.ParamCols);
            LvmCore.SaveSettings(settings);
        }

        // ---- rendering -------------------------------------------------------------
        private void Kick()
        {
            timer.Stop();
            timer.Start();
        }

        private List<string> TableColumns()
        {
            var cols = new List<string>(BaseTableCols);
            foreach (KeyValuePair<string, string> kv in colOf)
                if (LvmCore.IsParamKey(kv.Key)) cols.Add(kv.Value);
            return cols;
        }

        private void Render()
        {
            var keep = new HashSet<string>(HighlightedKeys());
            List<LvmRow> rows = Model.Rows();
            var table = new DataTable("rows");
            List<string> cols = TableColumns();
            foreach (string c in cols) table.Columns.Add(c, typeof(string));
            var reverse = colOf.ToDictionary(kv => kv.Value, kv => kv.Key);
            table.BeginLoadData();
            foreach (LvmRow r in rows)
            {
                DataRow dr = table.NewRow();
                foreach (string c in cols)
                {
                    string key;
                    if (!reverse.TryGetValue(c, out key)) key = c;
                    dr[c] = r.Get(key);
                }
                table.Rows.Add(dr);
            }
            table.EndLoadData();
            tableData = table;
            ScrollViewer scroller = LvmDialogs.FindDescendant<ScrollViewer>(grid);
            double offset = scroller != null ? scroller.VerticalOffset : 0.0;
            grid.ItemsSource = table.DefaultView;
            if (scroller != null && offset > 0)
            {
                try
                {
                    grid.UpdateLayout();
                    scroller.ScrollToVerticalOffset(offset);
                }
                catch (Exception)
                {
                }
            }
            if (keep.Count > 0)
            {
                quiet = true;
                try
                {
                    foreach (object item in grid.Items)
                    {
                        var view = item as DataRowView;
                        if (view != null && keep.Contains(Convert.ToString(view["key"]))) grid.SelectedItems.Add(item);
                    }
                }
                catch (Exception)
                {
                }
                finally
                {
                    quiet = false;
                }
            }
            UpdateStatus();
        }

        /// <summary>Ticks change in place - no rebuild, so nothing moves under the cursor.</summary>
        private void RefreshTicks()
        {
            if (tableData == null) return;
            foreach (DataRow dr in tableData.Rows)
            {
                string key = Convert.ToString(dr["key"]);
                string kind, cat;
                long lid, eid;
                LvmCore.ParseKey(key, out kind, out lid, out cat, out eid);
                string value = kind == "E" ? (Model.Ticked.Contains(eid) ? "1" : "0") : Model.TickState(Model.IdsForKey(key));
                if (Convert.ToString(dr["tick"]) != value) dr["tick"] = value;
            }
            UpdateStatus();
        }

        private List<string> HighlightedKeys()
        {
            var output = new List<string>();
            try
            {
                foreach (object item in grid.SelectedItems)
                {
                    var view = item as DataRowView;
                    if (view != null) output.Add(Convert.ToString(view["key"]));
                }
            }
            catch (Exception)
            {
            }
            return output;
        }

        private List<long> ChosenIds()
        {
            return Model.Selection(HighlightedKeys());
        }

        private void UpdateStatus()
        {
            List<long> chosen = ChosenIds();
            int n = chosen.Count;
            var parts = new List<string> { Model.Levels.Count + " levels", LvmCore.Thousands(Model.Total()) + " elements" };
            if (Model.FilterActive()) parts.Add(LvmCore.Thousands(Model.LastMatch) + " match the filters");
            if (n > 0) parts.Add(LvmCore.Thousands(n) + " chosen (" + LvmCore.Thousands(Model.Ticked.Count) + " ticked)");
            status.Text = string.Join(LvmCore.Dot, parts);
            status.ToolTip = status.Text;
            bool ready = n > 0 && !Busy;
            assignBtn.IsEnabled = ready;
            Btn("SelectBtn").IsEnabled = ready;
            Btn("IsolateBtn").IsEnabled = ready;
            long? level = LvmCore.SingleLevel(HighlightedKeys());
            Button deleteBtn = Btn("DeleteLevelBtn");
            deleteBtn.IsEnabled = level != null && Model.Levels.Count > 1 && !Busy;
            LvmUi.SetLabel(deleteBtn, level != null ? "Delete " + Model.LevelName(level.Value) : "Delete Level");
            LvmUi.SetLabel(assignBtn, n > 0 ? "Assign Level (" + LvmCore.Thousands(n) + ")" : "Assign Level");
        }

        // ---- table events ----------------------------------------------------------
        /// <summary>Walk up from what was clicked: the "arrow" / "tick" tag and the row it is on.</summary>
        private static string RowTag(object source, out DataRowView view)
        {
            view = null;
            string tag = null;
            var node = source as DependencyObject;
            for (int i = 0; i < 40 && node != null; i++)
            {
                var fe = node as FrameworkElement;
                if (fe != null)
                {
                    string t = fe.Tag as string;
                    if (tag == null && (t == "arrow" || t == "tick")) tag = t;
                    var ctx = fe.DataContext as DataRowView;
                    if (ctx != null && tag != null)
                    {
                        view = ctx;
                        return tag;
                    }
                }
                node = Parent(node);
            }
            return null;
        }

        private static DataRowView RowViewAt(object source)
        {
            var node = source as DependencyObject;
            for (int i = 0; i < 40 && node != null; i++)
            {
                var fe = node as FrameworkElement;
                if (fe != null && fe.DataContext is DataRowView) return (DataRowView)fe.DataContext;
                node = Parent(node);
            }
            return null;
        }

        private static DependencyObject Parent(DependencyObject node)
        {
            try
            {
                if (node is Visual || node is System.Windows.Media.Media3D.Visual3D) return VisualTreeHelper.GetParent(node);
                return LogicalTreeHelper.GetParent(node);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void OnGridDown(MouseButtonEventArgs args)
        {
            DataRowView view;
            string tag = RowTag(args.OriginalSource, out view);
            if (tag == null || view == null) return;
            string key = Convert.ToString(view["key"]);
            if (tag == "arrow")
            {
                string kind = LvmCore.KindOf(key);
                if (kind == "L" || kind == "C")
                {
                    Model.ToggleOpen(key);
                    Render();
                }
                args.Handled = true;
            }
            else if (tag == "tick")
            {
                Model.ToggleTick(key, new HashSet<string>(HighlightedKeys()));
                RefreshTicks();
                args.Handled = true;
            }
        }

        private void OnGridDouble(MouseButtonEventArgs args)
        {
            DataRowView ignored;
            if (RowTag(args.OriginalSource, out ignored) != null)
            {
                args.Handled = true;   // the arrow or tick already took both clicks
                return;
            }
            DataRowView view = RowViewAt(args.OriginalSource);
            if (view == null) return;
            string key = Convert.ToString(view["key"]);
            string kind, cat;
            long lid, eid;
            LvmCore.ParseKey(key, out kind, out lid, out cat, out eid);
            if (kind == "L" || kind == "C")
            {
                Model.ToggleOpen(key);
                Render();
            }
            else if (kind == "E")
            {
                SelectIds(new List<long> { eid }, true);
            }
            args.Handled = true;
        }

        private void OnGridKey(KeyEventArgs args)
        {
            if (args.OriginalSource is TextBox) return;   // typing in a heading's filter box
            List<string> keys = HighlightedKeys();
            if (args.Key == Key.Space && keys.Count > 0)
            {
                Model.ToggleTick(keys[0], new HashSet<string>(keys));
                RefreshTicks();
                args.Handled = true;
            }
            else if ((args.Key == Key.Right || args.Key == Key.Left) && keys.Count == 1)
            {
                string kind = LvmCore.KindOf(keys[0]);
                if (kind == "L" || kind == "C")
                {
                    bool open = Model.IsOpen(keys[0]);
                    if ((args.Key == Key.Right) != open)
                    {
                        Model.ToggleOpen(keys[0]);
                        Render();
                    }
                    args.Handled = true;
                }
            }
        }

        // ---- toolbar -------------------------------------------------------------
        private void OnClearFilters()
        {
            Model.ClearFilters();
            searchBox.Text = "";
            foreach (HeaderPart part in headerParts.Values)
                if (part.Box != null) part.Box.Text = "";
            Model.ClearFilters();
            timer.Stop();
            PaintHeaders();
            Render();
        }

        private void OnDebug()
        {
            debug = debugChk.IsChecked == true;
            settings["debug"] = debug ? "1" : "0";
            LvmCore.SaveSettings(settings);
            if (debug)
            {
                Dlog("debug on - Level Manager v" + LvmCore.Version + ", Revit " + SafeVersion() + ", " + docTitle + ", " + Model.Levels.Count +
                     " levels, " + Model.Total() + " elements");
                FlushDebug();
            }
        }

        private void OnCopyDebug()
        {
            FlushDebug();
            string text = LvmCore.ReadText(LvmCore.DebugName);
            if (string.IsNullOrEmpty(text))
            {
                status.Text = "No debug log yet - tick Debug, run the tool, then copy.";
                return;
            }
            Clipboard.SetText(text);
            status.Text = "Debug log copied - paste it to Claude.";
        }

        // ---- value filter popup ----------------------------------------------------
        private void OpenValuePopup(string key, FrameworkElement anchor)
        {
            HeaderPart part;
            string title = headerParts.TryGetValue(key, out part) ? part.Text : key;
            List<string> values = Model.ValuesFor(key);
            HashSet<string> allowed;
            Model.ValFilters.TryGetValue(key, out allowed);
            popup = new LvmValuePopup(this, anchor, title, values, allowed, newAllowed =>
            {
                if (newAllowed == null) Model.ValFilters.Remove(key);
                else Model.ValFilters[key] = newAllowed;
                Model.FilterCollapsed = new HashSet<string>();
                PaintHeaders();
                Render();
            });
        }

        // ---- busy and progress -------------------------------------------------------
        private void SetBusy(bool value)
        {
            Busy = value;
            try
            {
                foreach (string name in new[] { "RefreshBtn", "AddParamBtn", "FromRevitBtn", "PickBtn", "ReadSelBtn", "ClearSelBtn" })
                    Btn(name).IsEnabled = !value;
                if (!value) SetVis(progressRow, Visibility.Collapsed);
                UpdateStatus();
                UpdateAuto();
                if (!value && selPending && tab == "autoset")
                {
                    selPending = false;
                    KickSelection();
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Called between transactions only - repainting inside one is how a transaction gets interrupted.</summary>
        private void ShowProgress(int done, int total)
        {
            try
            {
                int pct = total > 0 ? (int)(100.0 * done / total) : 100;
                SetVis(progressRow, Visibility.Visible);
                progress.Value = pct;
                progressTxt.Text = pct + "%";
                status.Text = "Assigning... " + done + " of " + total;
                // Render only: repaint the bar, leave clicks queued until the run ends
                Win.Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
            }
            catch (Exception)
            {
            }
        }

        // ---- jobs ------------------------------------------------------------------
        private Document ActiveDoc(UIApplication app, bool allowSwitch = false)
        {
            UIDocument uidoc = app.ActiveUIDocument;
            if (uidoc == null) throw new LvmModelChanged("No model is open.");
            Document doc = uidoc.Document;
            if (!allowSwitch && LvmRevit.DocKey(doc) != docKey)
                throw new LvmModelChanged("The active model is '" + doc.Title + "', but this window was read from '" + docTitle +
                                          "'. Press Refresh to read the active model.");
            return doc;
        }

        private bool Submit(string name, Func<UIApplication, object> work, Action<object> done)
        {
            if (Busy)
            {
                Dlog("job: click ignored while busy: " + name);
                status.Text = "Still working on the last request...";
                return false;
            }
            bool ok = Runner.Submit(name, work, (result, error) =>
            {
                if (Failed(error)) return;
                done(result);
            });
            if (!ok) status.Text = "Revit did not accept the request - try again.";
            return ok;
        }

        /// <summary>True when a job came back failed; the status line says why.</summary>
        private bool Failed(string error)
        {
            if (error == null) return false;
            string first = error.Split('\n')[0];
            if (first.Contains(typeof(LvmModelChanged).Name))
            {
                int colon = first.IndexOf(": ", StringComparison.Ordinal);
                status.Text = colon >= 0 ? first.Substring(colon + 2).Trim() : first.Trim();
            }
            else
            {
                status.Text = "That did not work - tick Debug and send the log.";
                Dlog(error);
                LvmCore.WriteText(LvmCore.ErrorName, LvmCore.BuildInfo() + "\n\n" + error);
            }
            FlushDebug();
            return true;
        }

        private void OnRefresh()
        {
            List<string> parameters = new List<string>(Model.ParamCols);
            status.Text = "Reading the model...";
            Submit("refresh", app => LvmRevit.ReadProject(ActiveDoc(app, true), parameters, Dlog), result =>
            {
                var data = (LvmProjectData)result;
                bool switched = data.DocKey != docKey;
                if (switched) Model.UntickAll();
                Reload(data);
                if (switched) status.Text = "Read '" + docTitle + "'." + LvmCore.Dot + status.Text;
                FlushDebug();
            });
        }

        private void Reload(LvmProjectData data)
        {
            if (data.DocKey != docKey)
            {
                // another model: the Autoset selection belongs to the old one
                autoInfos = new List<LvmElement>();
                autoIds = new Dictionary<long, ElementId>();
                autoTarget = null;
                autoDoc = null;
            }
            Ids = data.Ids;
            docKey = data.DocKey;
            docTitle = data.Title;
            bool hadWs = Model.ShowWorkset;
            Model.Load(data.Levels, data.Elements);
            Model.ResetCache();
            Model.ShowWorkset = data.Workshared;
            if (hadWs != Model.ShowWorkset) BuildColumns();
            Render();
            BuildAutoLevels();
        }

        private void OnFromRevit()
        {
            Submit("from revit", app =>
            {
                ActiveDoc(app);
                return LvmRevit.CurrentSelection(app.ActiveUIDocument);
            }, result =>
            {
                var ids = (List<long>)result;
                if (ids.Count == 0)
                {
                    status.Text = "Nothing is selected in Revit.";
                    return;
                }
                int n = Model.TickIds(ids);
                Model.OpenLevelsOf(ids);
                Render();
                int missing = ids.Count - n;
                string text = "Ticked " + n + " element" + LvmCore.Plural(n) + " selected in Revit.";
                if (missing > 0) text += " " + missing + " are not model elements on a level, or the list is out of date (Refresh).";
                status.Text = text + LvmCore.Dot + status.Text;
            });
        }

        public void SelectIds(List<long> ids, bool show)
        {
            var eids = new List<ElementId>();
            foreach (long i in ids)
            {
                ElementId eid;
                if (Ids.TryGetValue(i, out eid)) eids.Add(eid);
            }
            if (eids.Count == 0) return;
            Submit("select", app =>
            {
                ActiveDoc(app);
                return LvmRevit.SelectInRevit(app.ActiveUIDocument, eids, show);
            }, result =>
            {
                int n = (int)result;
                status.Text = "Selected " + n + " element" + LvmCore.Plural(n) + " in Revit.";
            });
        }

        private void OnAddParam()
        {
            List<LvmElement> infos = Model.Elements.Values.ToList();
            Dictionary<long, ElementId> ids = Ids;
            status.Text = "Reading the project's parameters...";
            Submit("parameter names", app => LvmRevit.ParameterNames(ActiveDoc(app), infos, ids), result =>
            {
                var names = (List<KeyValuePair<string, string>>)result;
                List<string> chosen = new LvmParamDialog(this, names, Model.ParamCols).Show();
                if (chosen == null || chosen.SequenceEqual(Model.ParamCols)) return;
                ApplyParams(chosen);
            });
        }

        private void ApplyParams(List<string> chosen)
        {
            List<string> added = chosen.Where(p => !Model.ParamCols.Contains(p)).ToList();
            List<long> allIds = Model.Elements.Keys.ToList();
            Dictionary<long, ElementId> idmap = Ids;
            Action<Dictionary<string, Dictionary<long, string>>> finish = values =>
            {
                foreach (var kv in values) Model.SetParamValues(kv.Key, kv.Value);
                foreach (string name in Model.ParamCols.Where(p => !chosen.Contains(p)))
                {
                    string key = LvmCore.ParamKey(name);
                    Model.ColFilters.Remove(key);
                    Model.ValFilters.Remove(key);
                }
                Model.SortStack = Model.SortStack.Where(s => !LvmCore.IsParamKey(s.Key) || chosen.Contains(LvmCore.ParamName(s.Key))).ToList();
                Model.ParamCols = new List<string>(chosen);
                Model.ResetCache();
                SaveParams();
                BuildColumns();
                BuildChips();
                Render();
                Dlog("columns: " + (chosen.Count > 0 ? string.Join(" | ", chosen) : "none"));
            };
            if (added.Count == 0)
            {
                finish(new Dictionary<string, Dictionary<long, string>>());
                return;
            }
            status.Text = "Reading " + added.Count + " parameter" + LvmCore.Plural(added.Count) + "...";
            Submit("parameter values", app =>
            {
                Document doc = ActiveDoc(app);
                var output = new Dictionary<string, Dictionary<long, string>>();
                foreach (string name in added) output[name] = LvmRevit.ParamValues(doc, allIds, idmap, name);
                return output;
            }, result => finish((Dictionary<string, Dictionary<long, string>>)result));
        }

        // ---- tabs ----------------------------------------------------------------------
        private void ShowTab(string name)
        {
            tab = name;
            bool manage = name == "manage";
            ((UIElement)Find("ManagePanel")).Visibility = manage ? Visibility.Visible : Visibility.Collapsed;
            ((UIElement)Find("ManageActions")).Visibility = manage ? Visibility.Visible : Visibility.Collapsed;
            ((UIElement)Find("AutosetPanel")).Visibility = manage ? Visibility.Collapsed : Visibility.Visible;
            ((UIElement)Find("AutosetActions")).Visibility = manage ? Visibility.Collapsed : Visibility.Visible;
            Btn("ManageTab").Tag = manage ? "on" : "";
            Btn("AutosetTab").Tag = manage ? "" : "on";   // the TabButton style reads Tag; the tab labels never change
            if (!manage) RefreshSelection();
        }

        // ---- Level Autoset: reading Revit's selection --------------------------------
        /// <summary>Revit's SelectionChanged: only listened to on the Autoset tab, and debounced.</summary>
        private void OnRevitSelection()
        {
            if (Closed || tab != "autoset") return;
            try
            {
                Win.Dispatcher.BeginInvoke(new Action(KickSelection));
            }
            catch (Exception)
            {
                KickSelection();
            }
        }

        private void KickSelection()
        {
            selTimer.Stop();
            selTimer.Start();
        }

        private void RefreshSelection()
        {
            if (Busy)
            {
                selPending = true;   // read it once the job ends
                return;
            }
            Submit("read selection", app => LvmRevit.DescribeSelection(ActiveDoc(app), LvmRevit.SelectionIds(app.ActiveUIDocument), Dlog),
                   result => ShowSelection((LvmSelectionData)result));
        }

        private void ShowSelection(LvmSelectionData data)
        {
            autoInfos = new List<LvmElement>(data.Infos);
            autoIds = new Dictionary<long, ElementId>(data.Ids);
            autoDoc = data.DocKey;
            int n = autoInfos.Count;
            List<LvmCore.Breakdown> rows = LvmCore.SelectionBreakdown(autoInfos);
            int ok = rows.Sum(r => r.Can);
            ((TextBlock)Find("SelCountTxt")).Text = n > 0 ? LvmCore.Thousands(n) + " element" + LvmCore.Plural(n) + " selected" : "Nothing selected";
            var sub = (TextBlock)Find("SelSubTxt");
            if (n == 0) sub.Text = "Select elements in Revit, or press Select Elements to pick them.";
            else if (ok == n) sub.Text = "All of them can take a new level.";
            else sub.Text = LvmCore.Thousands(ok) + " can take a new level, " + LvmCore.Thousands(n - ok) + " cannot - see the list.";
            var selList = (ListBox)Find("SelList");
            selList.Items.Clear();
            foreach (LvmCore.Breakdown r in rows)
            {
                var item = new ListBoxItem();
                var g = new Grid();
                foreach (double weight in new[] { 3.0, 0.8, 1.4 })
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
                TextBlock name = LvmUi.TextBlock(r.Category, false, true);
                TextBlock count = LvmUi.TextBlock(LvmCore.Thousands(r.Total));
                count.HorizontalAlignment = HorizontalAlignment.Right;
                TextBlock note = LvmUi.TextBlock(r.Cannot > 0 ? r.Cannot + " cannot change" : "");
                note.HorizontalAlignment = HorizontalAlignment.Right;
                note.SetResourceReference(TextBlock.ForegroundProperty, "Red");
                Grid.SetColumn(count, 1);
                Grid.SetColumn(note, 2);
                g.Children.Add(name);
                g.Children.Add(count);
                g.Children.Add(note);
                item.Content = g;
                item.ToolTip = CannotReasons(r.Category);
                selList.Items.Add(item);
            }
            Dictionary<long, int> counts = LvmCore.LevelCounts(autoInfos);
            foreach (AutoItem ai in autoItems)
            {
                int c;
                counts.TryGetValue(ai.Level.Id, out c);
                ai.Here.Text = c > 0 ? c + " selected here" : "";
            }
            UpdateAuto();
        }

        private string CannotReasons(string cat)
        {
            var why = new Dictionary<string, int>();
            foreach (LvmElement info in autoInfos)
            {
                string c = string.IsNullOrEmpty(info.Category) ? "(no category)" : info.Category;
                if (c != cat) continue;
                if (info.Level != 0 && info.Assignable && !string.IsNullOrEmpty(info.Route)) continue;
                string note = string.IsNullOrEmpty(info.Note) ? "Level cannot be changed" : info.Note;
                int n;
                why.TryGetValue(note, out n);
                why[note] = n + 1;
            }
            if (why.Count == 0) return "All of these can take a new level.";
            return string.Join("\n", why.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value + " x " + kv.Key));
        }

        // ---- Level Autoset: the level list -------------------------------------------
        private void BuildAutoLevels()
        {
            var box = (ListBox)Find("AutoLevelList");
            long? keep = autoTarget;
            quiet = true;
            try
            {
                box.Items.Clear();
                autoItems.Clear();
                Dictionary<long, int> counts = LvmCore.LevelCounts(autoInfos);
                foreach (LvmLevel lv in Model.Levels)
                {
                    var item = new ListBoxItem();
                    var g = new Grid();
                    foreach (double weight in new[] { 3.0, 1.2, 1.4 })
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
                    TextBlock name = LvmUi.TextBlock(lv.Name, false, true);
                    TextBlock elev = LvmUi.TextBlock(LvmCore.FmtMm(lv.Disp) + " mm", true);
                    elev.HorizontalAlignment = HorizontalAlignment.Right;
                    int c;
                    counts.TryGetValue(lv.Id, out c);
                    TextBlock here = LvmUi.TextBlock(c > 0 ? c + " selected here" : "", true);
                    here.HorizontalAlignment = HorizontalAlignment.Right;
                    Grid.SetColumn(elev, 1);
                    Grid.SetColumn(here, 2);
                    g.Children.Add(name);
                    g.Children.Add(elev);
                    g.Children.Add(here);
                    item.Content = g;
                    item.Tag = lv.Id;
                    autoItems.Add(new AutoItem { Item = item, Level = lv, Here = here });
                    box.Items.Add(item);
                    if (keep != null && lv.Id == keep.Value) box.SelectedItem = item;
                }
                if (keep != null && !Model.LevelById.ContainsKey(keep.Value)) autoTarget = null;
            }
            finally
            {
                quiet = false;
            }
            UpdateAuto();
        }

        private void OnAutoLevelSearch(string text)
        {
            foreach (AutoItem ai in autoItems)
                ai.Item.Visibility = LvmCore.AllWords(ai.Level.Name, text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnAutoLevelPick()
        {
            if (quiet) return;
            var item = ((ListBox)Find("AutoLevelList")).SelectedItem as ListBoxItem;
            autoTarget = item != null ? (long?)(long)item.Tag : null;
            UpdateAuto();
        }

        private void UpdateAuto()
        {
            LvmCore.Plan plan = LvmCore.PlanInfos(autoInfos, autoTarget);
            var preview = (TextBlock)Find("AutoPreviewTxt");
            preview.Text = autoInfos.Count == 0
                ? "Select the elements first - in Revit, or with Select Elements."
                : LvmCore.AutosetSummary(Model.LevelById, plan, autoTarget);
            int n = autoTarget != null ? plan.Do.Count : 0;
            Button btn = Btn("SetLevelBtn");
            btn.IsEnabled = n > 0 && !Busy;
            string target = autoTarget != null && Model.LevelById.ContainsKey(autoTarget.Value) ? Model.LevelById[autoTarget.Value].Name : null;
            LvmUi.SetLabel(btn, n > 0 ? "Set Level  (" + LvmCore.Thousands(n) + ")" : "Set Level");
            var parts = new List<string> { LvmCore.Thousands(autoInfos.Count) + " selected", target != null ? "level: " + target : "no level picked" };
            ((TextBlock)Find("AutoFooterTxt")).Text = string.Join(LvmCore.Dot, parts);
        }

        // ---- Level Autoset: picking and clearing -------------------------------------
        /// <summary>PickObjects in Revit with what is already selected pre-picked; the window goes down to its bar for the pick.</summary>
        private void OnPick()
        {
            if (Busy)
            {
                status.Text = "Still working on the last request...";
                return;
            }
            WindowDrawer drawer = Chrome.Drawer;
            shrunkForPick = drawer != null && !drawer.Parked && !drawer.Sliding;
            if (shrunkForPick) drawer.Shrink();

            Action reopen = () =>
            {
                if (shrunkForPick && drawer != null)
                {
                    shrunkForPick = false;
                    drawer.Expand();
                }
            };
            Action start = () =>
            {
                if (Closed) return;
                bool ok = Runner.Submit("pick", app =>
                {
                    if (Closed) return new LvmSelectionData { Cancelled = true };
                    Document doc = ActiveDoc(app);
                    UIDocument uidoc = app.ActiveUIDocument;
                    List<ElementId> picked = LvmRevit.PickElements(uidoc, LvmRevit.SelectionIds(uidoc));
                    if (picked == null) return new LvmSelectionData { Cancelled = true };
                    return LvmRevit.DescribeSelection(doc, picked, Dlog);
                }, (result, error) =>
                {
                    if (Closed) return;
                    reopen();
                    if (Failed(error)) return;
                    var data = (LvmSelectionData)result;
                    if (data.Cancelled)
                    {
                        status.Text = "Pick cancelled - the selection is as it was.";
                        return;
                    }
                    ShowSelection(data);
                    status.Text = "Picked " + LvmCore.Thousands(data.Infos.Count) + " element" + LvmCore.Plural(data.Infos.Count) + ".";
                });
                if (!ok)
                {
                    status.Text = "Revit did not accept the request - try again.";
                    reopen();
                }
            };
            status.Text = "Pick the elements in Revit, then click Finish on the options bar (Esc cancels).";
            if (shrunkForPick) WhenParked(drawer, start);   // start the pick once Revit is in view
            else start();
        }

        /// <summary>Run fn once the window has landed as its bar - a pick should start with Revit in view, not mid-slide.</summary>
        private void WhenParked(WindowDrawer drawer, Action fn)
        {
            if (!drawer.Sliding)
            {
                fn();
                return;
            }
            var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            DateTime t0 = DateTime.Now;
            wait.Tick += (s, a) =>
            {
                if (drawer.Sliding && (DateTime.Now - t0).TotalSeconds < 2) return;
                wait.Stop();
                Try("pick", fn);
            };
            wait.Start();
        }

        private void OnClearSelection()
        {
            Submit("clear selection", app =>
            {
                Document doc = ActiveDoc(app);
                LvmRevit.SelectInRevit(app.ActiveUIDocument, new List<ElementId>(), false);
                return LvmRevit.DescribeSelection(doc, new List<ElementId>(), Dlog);
            }, result => ShowSelection((LvmSelectionData)result));
        }

        // ---- Level Autoset: Set Level -------------------------------------------------
        private void OnSetLevel()
        {
            if (autoTarget == null) return;
            long target = autoTarget.Value;
            if (autoDoc != docKey)
            {
                status.Text = "The selection was read from another model - press Read selection.";
                return;
            }
            LvmCore.Plan plan = LvmCore.PlanInfos(autoInfos, target);
            if (plan.Do.Count == 0) return;
            string levelName = Model.LevelName(target);
            if (plan.Do.Count > LvmCore.BigRun &&
                !LvmUi.Ask(Chrome, Palette(), "This sets the level on " + LvmCore.Thousands(plan.Do.Count) + " elements. On a large workshared model it is worth " +
                                              "syncing first. Carry on?", "Set Level"))
                return;
            Dictionary<long, LvmElement> lookup = autoInfos.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
            List<LvmCore.Item> items = plan.Do.Select(i => new LvmCore.Item { Id = i, Route = lookup[i].Route }).ToList();
            var notSet = new List<KeyValuePair<long, string>>(plan.Locked);
            notSet.AddRange(plan.None);
            List<string> parameters = new List<string>(Model.ParamCols);
            var idmap = new Dictionary<long, ElementId>(Ids);
            foreach (var kv in autoIds) idmap[kv.Key] = kv.Value;
            Dlog("autoset: " + items.Count + " element(s) to " + levelName + " (" + target + "); " + plan.Already.Count + " already there, " +
                 notSet.Count + " cannot change");

            status.Text = "Setting " + LvmCore.Thousands(items.Count) + " element" + LvmCore.Plural(items.Count) + " to " + levelName + "...";
            Submit("set level", app =>
            {
                Document doc = ActiveDoc(app);
                UIDocument uidoc = app.ActiveUIDocument;
                var api = new LvmRevit.Adapter(doc, idmap, Dlog);
                LvmCore.AssignResult res = LvmCore.AssignLevels(api, items, target, ShowProgress, Dlog);
                LvmProjectData data = LvmRevit.ReadProject(doc, parameters, Dlog);
                LvmSelectionData sel = LvmRevit.DescribeSelection(doc, LvmRevit.SelectionIds(uidoc), Dlog);
                return new object[] { res, data, sel };
            }, result =>
            {
                var output = (object[])result;
                var res = (LvmCore.AssignResult)output[0];
                List<string[]> rows = ResultRows(res.Refused, notSet, res.Skipped, res.Moved, lookup);
                string summary = LvmCore.ResultSummary(res);
                if (notSet.Count > 0) summary += " " + notSet.Count + " could not take a new level.";
                DebugReport(res);
                Reload((LvmProjectData)output[1]);
                ShowSelection((LvmSelectionData)output[2]);
                status.Text = summary + LvmCore.Dot + status.Text;
                FlushDebug();
                if (LvmCore.NeedsALook(res) || notSet.Count > 0) new LvmResultsDialog(this, "Set Level", summary, rows).Show();
            });
        }

        // ---- isolate in 3D -----------------------------------------------------------
        private void OnIsolate()
        {
            var eids = new List<ElementId>();
            foreach (long i in ChosenIds())
            {
                ElementId eid;
                if (Ids.TryGetValue(i, out eid)) eids.Add(eid);
            }
            if (eids.Count == 0) return;
            var levelEids = new List<ElementId>();
            foreach (LvmLevel lv in Model.Levels)
            {
                ElementId eid;
                if (Ids.TryGetValue(lv.Id, out eid)) levelEids.Add(eid);
            }
            status.Text = "Opening the default 3D view...";
            Submit("isolate", app =>
            {
                ActiveDoc(app);
                return LvmRevit.IsolateIn3d(app.ActiveUIDocument, eids, levelEids, Dlog);
            }, result =>
            {
                var rep = (LvmIsolateReport)result;
                string text;
                if (rep.Ok)
                {
                    text = "Isolated " + rep.Isolated + " element" + LvmCore.Plural(rep.Isolated) + " in " + rep.View + (rep.Created ? " (new view)" : "") +
                           " with the levels and section box.";
                    if (rep.LevelsShown) text += " Levels were hidden in that view and are now shown.";
                }
                else text = "Isolate in 3D did not finish.";
                if (rep.Notes.Count > 0) text += " " + string.Join(" ", rep.Notes);
                status.Text = text;
                Dlog("isolate: " + text);
                FlushDebug();
            });
        }

        // ---- delete a level -------------------------------------------------------
        private void OnDeleteLevel()
        {
            long? sourceOpt = LvmCore.SingleLevel(HighlightedKeys());
            if (sourceOpt == null || Model.Levels.Count < 2) return;
            long source = sourceOpt.Value;
            Dictionary<long, ElementId> idmap = Ids;
            status.Text = "Asking Revit what goes with the level...";
            Submit("delete preview", app =>
            {
                Document doc = ActiveDoc(app);
                ElementId active = null;
                try
                {
                    active = app.ActiveUIDocument.ActiveView.Id;
                }
                catch (Exception)
                {
                }
                return LvmRevit.PreviewDelete(doc, source, idmap, active);
            }, result =>
            {
                LvmCore.Impact impact = LvmCore.DeleteImpact(Model, source, (LvmCore.Preview)result);
                if (impact.Error.Length > 0)
                {
                    status.Text = "Revit will not delete this level: " + impact.Error;
                    return;
                }
                Dlog("delete: preview for " + source + ": " + impact.Moving.Count + " moving, " + impact.Lost.Count + " lost, " + impact.Views.Count +
                     " views, " + impact.Sheets.Count + " sheets, " + impact.Other + " other" + (impact.Blocked ? ", blocked by the active view" : ""));
                UpdateStatus();
                bool cancelled;
                long? target = new LvmDeleteLevelDialog(this, source, impact).Show(out cancelled);
                if (cancelled) return;
                ConfirmDelete(source, target, impact);
            });
        }

        private void ConfirmDelete(long source, long? target, LvmCore.Impact impact)
        {
            string name = Model.LevelName(source);
            List<string> lines = LvmCore.ImpactLines(Model, source, target, impact, 5);
            string body = "Are you sure you want to delete " + name + "?\n\n- " + string.Join("\n- ", lines) + "\n\nUndo in Revit reverses it as one step.";
            if (!LvmUi.Ask(Chrome, Palette(), body, "Delete " + name, "Cancel", "Delete Level"))
            {
                status.Text = name + " was not deleted.";
                return;
            }
            List<LvmCore.Item> items = impact.Moving.Select(i => new LvmCore.Item { Id = i, Route = Model.Elements[i].Route }).ToList();
            List<string> parameters = new List<string>(Model.ParamCols);
            Dictionary<long, ElementId> idmap = Ids;
            status.Text = "Deleting " + name + "...";
            Submit("delete level", app =>
            {
                Document doc = ActiveDoc(app);
                var api = new LvmRevit.Adapter(doc, idmap, Dlog);
                LvmCore.DeleteResult res = LvmCore.DeleteLevel(api, items, source, target, ShowProgress, Dlog);
                LvmProjectData data = LvmRevit.ReadProject(doc, parameters, Dlog);
                return new object[] { res, data };
            }, result =>
            {
                var output = (object[])result;
                var res = (LvmCore.DeleteResult)output[0];
                var rows = new List<string[]>();
                if (res.Assign != null)
                    rows = ResultRows(res.Assign.Refused, new List<KeyValuePair<long, string>>(), res.Assign.Skipped, res.Assign.Moved);
                foreach (long i in res.Blocked)
                    rows.Add(new[] { i.ToString(LvmCore.Inv), "", "", name, "Would be deleted", "Revit still takes it with the level" });
                DebugReport(res.Assign ?? new LvmCore.AssignResult());
                string summary;
                if (res.Ok)
                {
                    string targetName = target != null ? Model.LevelName(target.Value, "-") : "-";
                    summary = "Deleted " + name + ": " + LvmCore.Thousands(items.Count) + " element" + LvmCore.Plural(items.Count) + " moved to " + targetName + ", " +
                              LvmCore.Thousands(res.Deleted.Count) + " item" + LvmCore.Plural(res.Deleted.Count) + " went with the level.";
                    foreach (long i in impact.Moving) Model.Ticked.Remove(i);
                }
                else summary = res.Reason;
                Dlog("delete: " + summary);
                Reload((LvmProjectData)output[1]);
                if (target != null && Model.LevelById.ContainsKey(target.Value))
                {
                    Model.Expanded.Add(LvmCore.LevelKey(target.Value));
                    Render();
                }
                status.Text = summary + LvmCore.Dot + status.Text;
                FlushDebug();
                if (!res.Ok) new LvmResultsDialog(this, "Delete Level", summary, rows).Show();
            });
        }

        // ---- assign ----------------------------------------------------------------
        private void OnAssign()
        {
            List<long> ids = ChosenIds();
            if (ids.Count == 0) return;
            long? targetOpt = new LvmAssignDialog(this, ids).Show();
            if (targetOpt == null) return;
            long target = targetOpt.Value;
            LvmCore.Plan plan = LvmCore.PlanAssign(Model, ids, target);
            string levelName = Model.LevelName(target);
            if (plan.Do.Count == 0)
            {
                string text = "Nothing to change - ";
                if (plan.Locked.Count > 0 && plan.Already.Count == 0) text += "none of them can take a new level.";
                else if (plan.Locked.Count > 0) text += "they are already on " + levelName + ", or cannot take a new level.";
                else text += "they are already on " + levelName + ".";
                status.Text = text;
                if (plan.Locked.Count > 0)
                    new LvmResultsDialog(this, "Assign Level", text, ResultRows(new List<KeyValuePair<long, string>>(), plan.Locked,
                                                                                 new List<KeyValuePair<long, string>>(), new List<KeyValuePair<long, double>>())).Show();
                return;
            }
            if (plan.Do.Count > LvmCore.BigRun &&
                !LvmUi.Ask(Chrome, Palette(), "This changes " + LvmCore.Thousands(plan.Do.Count) + " elements. On a large workshared model it is worth " +
                                              "syncing first. Carry on?", "Assign"))
                return;
            List<LvmCore.Item> items = plan.Do.Select(i => new LvmCore.Item { Id = i, Route = Model.Elements[i].Route }).ToList();
            List<string> parameters = new List<string>(Model.ParamCols);
            var locked = new List<KeyValuePair<long, string>>(plan.Locked);
            Dictionary<long, ElementId> idmap = Ids;
            Dlog("assign: " + items.Count + " element(s) to " + levelName + " (" + target + "); " + plan.Already.Count + " already there, " + locked.Count + " locked");

            status.Text = "Assigning " + LvmCore.Thousands(items.Count) + " element" + LvmCore.Plural(items.Count) + " to " + levelName + "...";
            Submit("assign", app =>
            {
                Document doc = ActiveDoc(app);
                var api = new LvmRevit.Adapter(doc, idmap, Dlog);
                LvmCore.AssignResult res = LvmCore.AssignLevels(api, items, target, ShowProgress, Dlog);
                LvmProjectData data = LvmRevit.ReadProject(doc, parameters, Dlog);
                return new object[] { res, data };
            }, result =>
            {
                var output = (object[])result;
                AfterAssign((LvmCore.AssignResult)output[0], (LvmProjectData)output[1], target, locked);
            });
        }

        private List<string[]> ResultRows(List<KeyValuePair<long, string>> refused, List<KeyValuePair<long, string>> locked,
                                          List<KeyValuePair<long, string>> skipped, List<KeyValuePair<long, double>> moved,
                                          Dictionary<long, LvmElement> lookup = null)
        {
            var rows = new List<string[]>();
            Action<long, string, string> add = (i, outcome, why) =>
            {
                LvmElement info = null;
                if (lookup != null) lookup.TryGetValue(i, out info);
                if (info == null) Model.Elements.TryGetValue(i, out info);
                string level = info != null ? Model.LevelName(info.Level, "") : "";
                rows.Add(new[] { i.ToString(LvmCore.Inv), info != null ? info.Category : "", info != null ? info.Name : "", level, outcome, why ?? "" });
            };
            foreach (var kv in moved) add(kv.Key, "Would move", LvmCore.FmtMm(kv.Value) + "mm out of place - nothing was kept");
            foreach (var kv in refused) add(kv.Key, "Refused", kv.Value);
            foreach (var kv in skipped) add(kv.Key, "Not borrowed", kv.Value);
            foreach (var kv in locked) add(kv.Key, "Cannot change", kv.Value);
            return rows;
        }

        private void AfterAssign(LvmCore.AssignResult res, LvmProjectData data, long target, List<KeyValuePair<long, string>> locked)
        {
            List<string[]> rows = ResultRows(res.Refused, locked, res.Skipped, res.Moved);
            string summary = LvmCore.ResultSummary(res);
            if (locked.Count > 0) summary += " " + locked.Count + " could not take a new level.";
            DebugReport(res);
            foreach (long i in res.Done) Model.Ticked.Remove(i);
            Reload(data);
            Model.Expanded.Add(LvmCore.LevelKey(target));
            foreach (long i in res.Done)
            {
                LvmElement info;
                if (Model.Elements.TryGetValue(i, out info))
                    Model.Expanded.Add(LvmCore.CatKey(info.Level, string.IsNullOrEmpty(info.Category) ? "(no category)" : info.Category));
            }
            Render();
            status.Text = summary + LvmCore.Dot + status.Text;
            Dlog("assign: " + summary);
            FlushDebug();
            if (LvmCore.NeedsALook(res) || locked.Count > 0) new LvmResultsDialog(this, "Assign Level", summary, rows).Show();
        }

        private void DebugReport(LvmCore.AssignResult res)
        {
            if (!debug) return;
            var rows = new List<string[]>();
            foreach (long i in res.Done)
            {
                List<string> comp;
                string detail = res.Compensated.TryGetValue(i, out comp) && comp.Count > 0 ? string.Join(", ", comp) : "held by Revit";
                rows.Add(new[] { i.ToString(LvmCore.Inv), "done", detail });
            }
            foreach (var kv in res.Refused) rows.Add(new[] { kv.Key.ToString(LvmCore.Inv), "refused", kv.Value });
            foreach (var kv in res.Skipped) rows.Add(new[] { kv.Key.ToString(LvmCore.Inv), "not borrowed", kv.Value });
            foreach (var kv in res.Moved) rows.Add(new[] { kv.Key.ToString(LvmCore.Inv), "moved", LvmCore.FmtMm(kv.Value) + "mm" });
            Dlog("result: done " + res.Done.Count + ", refused " + res.Refused.Count + ", not borrowed " + res.Skipped.Count + ", moved " + res.Moved.Count +
                 ", rolled back " + (res.RolledBack ? "yes" : "no") + "\n" + LvmCore.DebugTable(rows, new[] { "Element", "Outcome", "Detail" }));
            if (res.Errors.Count > 0) Dlog("errors: " + string.Join("; ", res.Errors));
        }

        // ---- debug and errors -------------------------------------------------------
        public void Dlog(string msg)
        {
            if (!debug) return;
            debugLines.Add(DateTime.Now.ToString("HH:mm:ss", LvmCore.Inv) + " " + (msg ?? ""));
            if (debugLines.Count > 4000) debugLines = debugLines.Skip(debugLines.Count - 3000).ToList();
        }

        private void FlushDebug()
        {
            if (!debug) return;
            var head = new StringBuilder();
            head.Append("RevoBIM ").Append(LvmCore.BuildInfo()).Append('\n');
            head.Append("Revit ").Append(SafeVersion()).Append('\n');
            head.Append("Model: ").Append(docTitle).Append('\n');
            head.Append("Written ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", LvmCore.Inv)).Append("\n\n");
            LvmCore.WriteText(LvmCore.DebugName, head + string.Join("\n", debugLines));
        }

        private void ReportError(string where, string text)
        {
            LvmCore.WriteText(LvmCore.ErrorName, LvmCore.BuildInfo() + "\n" + where + "\n\n" + text);
            Dlog("error in " + where + ":\n" + text);
            FlushDebug();
            try
            {
                status.Text = "Something went wrong (" + where + ") - tick Debug and send the log.";
            }
            catch (Exception)
            {
            }
        }

        // ---- lifetime ------------------------------------------------------------
        private void RestoreBounds()
        {
            try
            {
                double w, h;
                if (double.TryParse(LvmCore.Setting(settings, "width"), System.Globalization.NumberStyles.Float, LvmCore.Inv, out w) && w >= Win.MinWidth)
                    Win.Width = w;
                if (double.TryParse(LvmCore.Setting(settings, "height"), System.Globalization.NumberStyles.Float, LvmCore.Inv, out h) && h >= Win.MinHeight)
                    Win.Height = h;
                double lf, tp;
                if (double.TryParse(LvmCore.Setting(settings, "left"), System.Globalization.NumberStyles.Float, LvmCore.Inv, out lf) &&
                    double.TryParse(LvmCore.Setting(settings, "top"), System.Globalization.NumberStyles.Float, LvmCore.Inv, out tp) &&
                    lf > -50 && lf < 6000 && tp > -50 && tp < 4000)
                {
                    Win.WindowStartupLocation = WindowStartupLocation.Manual;
                    Win.Left = lf;
                    Win.Top = tp;
                }
            }
            catch (Exception)
            {
            }
        }

        private void OnClosing(System.ComponentModel.CancelEventArgs args)
        {
            if (Busy && Runner.Running)
            {
                args.Cancel = true;
                status.Text = "Still working - close when it finishes.";
                return;
            }
            // never save the parked bar or the full-screen size as the window size
            double[] b = Chrome.TrueBounds();
            settings["left"] = ((int)b[0]).ToString(LvmCore.Inv);
            settings["top"] = ((int)b[1]).ToString(LvmCore.Inv);
            settings["width"] = ((int)b[2]).ToString(LvmCore.Inv);
            settings["height"] = ((int)b[3]).ToString(LvmCore.Inv);
            settings["theme"] = themeMode;
            settings["debug"] = debug ? "1" : "0";
            settings["tab"] = tab;
            SaveParams();
        }

        private void OnClosed()
        {
            Closed = true;
            try
            {
                selTimer.Stop();
                timer.Stop();
            }
            catch (Exception)
            {
            }
            if (Watch != null)
            {
                LvmSelectionWatch watch = Watch;
                watch.Callback = null;   // silent from now on
                if (!watch.Unhook())
                {
                    // outside API context Revit refuses; remove it from a job, and failing that on the next launch
                    StaleWatch = watch;
                    Runner.Submit("unhook selection", app =>
                    {
                        if (watch.Unhook() && ReferenceEquals(StaleWatch, watch)) StaleWatch = null;
                        return null;
                    }, null, true);
                }
            }
            Runner.Alive = false;
            Dlog("close");
            FlushDebug();
            Runner.OnBusy = null;
            if (ReferenceEquals(Current, this)) Current = null;
        }
    }
}
