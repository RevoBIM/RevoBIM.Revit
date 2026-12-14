using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using RevoBIM.Helpers;
using RevoBIM.Tools.FamilyViewer;

using Border = System.Windows.Controls.Border;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;
using Path = System.Windows.Shapes.Path;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;

namespace RevoBIM.UI.FamilyViewer
{
    /// <summary>
    /// The Family Viewer (FamilyViewerWindow in fv_window.py): one body, hosted either in the floating window or in Revit's own
    /// dockable pane. Modeless; every touch of the API goes out through the ExternalEvent in <see cref="FvHandler"/>.
    /// </summary>
    public sealed partial class FvWindow : IFvGridOwner
    {
        public static FvWindow Current;

        private readonly UIApplication uiapp;
        private readonly FvHandler handler;
        public readonly Dictionary<string, string> Settings;
        private string palette;
        private readonly Grid dockHost;
        public readonly bool Docked;
        public readonly Window Window;
        private readonly FrameworkElement body;
        private readonly FrameworkElement themeHost;
        private readonly FvCellConverter converter;
        /// <summary>Set by the command when the dockable pane exists: moves the tool into it.</summary>
        public Action OnMoveToPane;

        private FvReadResult result;
        private List<FvRow> families = new List<FvRow>();
        private List<FvRow> shown = new List<FvRow>();
        private List<FvRow> rows = new List<FvRow>();
        private List<FvColumn> columns;
        private string columnSignature;
        private readonly Dictionary<string, Brush> shadeCache = new Dictionary<string, Brush>();
        private readonly Dictionary<string, Brush> tints = new Dictionary<string, Brush>();
        private readonly List<string> tintOrder = new List<string>();
        private string sortKey = FvModel.KeyName;
        private int sortDir = 1;
        private List<FvCategory> categories = new List<FvCategory>();
        private HashSet<long> catSelected;
        private List<FvPhase> phases = new List<FvPhase>();
        private List<FvModel.FvWorkset> worksets = new List<FvModel.FvWorkset>();
        private long phaseId;
        private string scope;
        private string docTitle = "";
        private string viewName = "";
        private readonly Dictionary<long, ImageSource> previews = new Dictionary<long, ImageSource>();
        private List<long> previewQueue = new List<long>();
        private bool previewBusy;
        /// <summary>How many times Revit gave no picture for a type: asked again twice before the row is left without one.</summary>
        private readonly Dictionary<long, int> previewMisses = new Dictionary<long, int>();
        private const int PreviewTries = 3;
        /// <summary>Types waiting to be asked for again, and when: Revit is given a moment to draw a picture it did not have.</summary>
        private readonly List<long> previewRetry = new List<long>();
        private DateTime previewRetryAt;
        /// <summary>Staged edits: (kind, element id, column key) to the typed value. Nothing is written until Apply.</summary>
        private Dictionary<string, string> pending = new Dictionary<string, string>();
        private Dictionary<string, string> stagedFrom = new Dictionary<string, string>();
        private HashSet<string> importIds;
        private string lastImport = "";
        private bool isolated;
        private FilterState beforeIsolate;
        private bool viewIsolated;
        private readonly Dictionary<long, List<FvRow>> instanceRows = new Dictionary<long, List<FvRow>>();
        private bool showingInstances;
        private bool grouping;
        private FilterState restoreAfterRead;
        private Editor editing;
        private bool busy;
        private bool truncated;
        private HashSet<long> catSnapshot;
        private bool catSnapshotAll = true;
        public bool Closed;
        private bool dirty;
        private DispatcherTimer settle;
        private bool loading = true;
        private DispatcherTimer debounce;
        private bool pendingFilter;
        private DispatcherTimer previewTimer;
        private FvChrome chrome;
        private WindowDrawer drawer;

        public FvWindow(UIApplication uiapp, FvHandler handler, Dictionary<string, string> settings, Grid dockHost = null)
        {
            this.uiapp = uiapp;
            this.handler = handler;
            Settings = settings;
            palette = FvUi.Resolve(FvCore.Get(settings, "theme"), FvUi.RevitCanvas());
            this.dockHost = dockHost;
            Docked = dockHost != null;
            if (Docked)
            {
                body = FvUi.LoadElement("FamilyViewerBody.xaml", palette);
                themeHost = body;
                try
                {
                    dockHost.Children.Clear();
                }
                catch (Exception)
                {
                }
                dockHost.Children.Add(body);
            }
            else
            {
                Window = FvUi.LoadWindow("FamilyViewer.xaml", palette);
                themeHost = Window;
                body = FvUi.LoadElement("FamilyViewerBody.xaml", null);
                E<ContentControl>("BodyHost").Content = body;
            }
            converter = new FvCellConverter(this);
            columns = FvGrid.BaseColumns();
            scope = FvCore.Get(settings, "default_scope");
            Wire();
            ApplyScale();
            RestoreFromSettings();
        }

        // ---------------- elements

        /// <summary>The body and the window are separate namescopes, so a lookup tries both.</summary>
        private T E<T>(string name) where T : class
        {
            object found = null;
            try
            {
                if (body != null) found = body.FindName(name);
            }
            catch (Exception)
            {
            }
            if (found == null && Window != null)
            {
                try
                {
                    found = Window.FindName(name);
                }
                catch (Exception)
                {
                }
            }
            return found as T;
        }

        private DataGrid TheGrid
        {
            get { return E<DataGrid>("FamilyGrid"); }
        }

        private TextBox GlobalSearchBox
        {
            get { return E<TextBox>("GlobalSearch"); }
        }

        // ---------------- wiring

        private void Click(string name, Action action)
        {
            var button = E<ButtonBase>(name);
            if (button != null) button.Click += (s, a) => Guard(action, name);
        }

        /// <summary>A handler that writes its own failure to the log instead of swallowing it.</summary>
        private void Guard(Action action, string where)
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                FvCore.Log("handler " + where + " failed:\n" + error);
                SetStatus(where + " failed - see " + FvCore.LogPath());
            }
        }

        private void Wire()
        {
            string version = "v" + FvCore.Version;
            ImageSource image = FvUi.Icon();
            foreach (string name in new[] { "VersionText", "DockVersion" })
            {
                var label = E<TextBlock>(name);
                if (label != null) label.Text = version;
            }
            foreach (string name in new[] { "AppIcon", "DockIcon" })
            {
                var holder = E<Image>(name);
                if (holder != null && image != null) holder.Source = image;
            }
            if (Window != null)
            {
                chrome = new FvChrome(Window, uiapp.MainWindowHandle, Settings);
                chrome.OnState = DockStateChanged;
                chrome.WireHeader(E<FrameworkElement>("HeaderBar"));
                chrome.AddGrips(E<Grid>("ResizeLayer"));
                drawer = FvUi.Drawer(Window, E<FrameworkElement>("HeaderBar"), E<FrameworkElement>("RootBorder"), E<Button>("ShrinkBtn"), E<UIElement>("ResizeLayer"));
                Click("CloseBtn", () => Window.Close());
                Click("FullBtn", () => chrome.ToggleFull());
                Click("DockLeftChip", () => OnDock("left"));
                Click("DockFloatChip", () => OnDock("float"));
                Click("DockRightChip", () => OnDock("right"));
                Click("DockPaneBtn", OnDockPane);
                var footer = E<Border>("FooterBar");
                if (footer != null) footer.CornerRadius = new CornerRadius(0, 0, 6, 6);
                EggHook.Attach(Window, () => palette, E<UIElement>("AppIcon"));
            }
            else
            {
                var dockHeader = E<UIElement>("DockHeader");
                if (dockHeader != null) dockHeader.Visibility = Visibility.Visible;
            }
            Click("ThemeChip", OnThemeClick);
            Click("DockThemeChip", OnThemeClick);
            Click("SettingsChip", OnSettingsClick);
            Click("DockSettingsChip", OnSettingsClick);
            Click("CatToggle", OnCatToggle);
            E<TextBox>("CatSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => FillCategoryList());
            Click("CatAll", OnCatAll);
            Click("CatNone", OnCatNone);
            Click("CatFromView", OnCatFromView);
            Click("RestoreBtn", OnRestoreDefault);
            Click("DebugBtn", OnDebug);
            Click("DebugToggle", OnDebugToggle);
            Click("ScopeViewBtn", () => OnScopeClick(FvModel.ScopeView));
            Click("ScopeProjectBtn", () => OnScopeClick(FvModel.ScopeProject));
            Click("ScopeAllBtn", () => OnScopeClick(FvModel.ScopeAll));
            var disciplineBar = E<FrameworkElement>("DisciplineBar");
            if (disciplineBar != null)
            {
                disciplineBar.SizeChanged += (s, a) => SizeDisciplineBar();
                disciplineBar.MouseWheel += (s, a) =>
                {
                    if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) return;
                    a.Handled = true;
                    Guard(() => CycleDiscipline(a.Delta > 0 ? -1 : 1), "discipline");
                };
            }
            body.PreviewMouseWheel += OnWheel;
            body.ToolTip = null;
            E<Popup>("CatPopup").Closed += (s, a) => Guard(OnCatClosed, "categories");
            foreach (string name in new[] { "CatPopup", "PhasePopup", "ExcelPopup", "RenamePopup" })
            {
                string popupName = name;
                var popup = E<Popup>(popupName);
                if (popup != null) popup.Closed += (s, a) => popupClosed[popupName] = DateTime.UtcNow;
            }
            Click("PhaseToggle", () =>
            {
                if (!Reopened("PhaseToggle", "PhasePopup")) E<Popup>("PhasePopup").IsOpen = E<ToggleButton>("PhaseToggle").IsChecked == true;
            });
            E<Popup>("PhasePopup").Closed += (s, a) => E<ToggleButton>("PhaseToggle").IsChecked = false;
            E<ListBox>("PhaseList").SelectionChanged += (s, a) => Guard(OnPhaseChanged, "phase");
            Click("SearchToggle", OnSearchToggle);
            GlobalSearchBox.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => OnFilterChanged());
            Click("FoldBtn", OnFold);
            Click("CollapseBtn", OnCollapse);
            Click("ScopeFold", OnScopeFold);
            Click("ImagesToggle", OnImagesToggle);
            Click("InstancesBtn", OnInstances);
            Click("GroupBtn", OnGroup);
            Click("ExcelToggle", () =>
            {
                if (!Reopened("ExcelToggle", "ExcelPopup")) E<Popup>("ExcelPopup").IsOpen = E<ToggleButton>("ExcelToggle").IsChecked == true;
            });
            E<Popup>("ExcelPopup").Closed += (s, a) => E<ToggleButton>("ExcelToggle").IsChecked = false;
            Click("RenameToggle", OnRenameToggle);
            E<Popup>("RenamePopup").Closed += (s, a) => E<ToggleButton>("RenameToggle").IsChecked = false;
            foreach (string name in new[] { "QuickFind", "QuickReplace", "QuickPrefix", "QuickSuffix" })
                E<TextBox>(name).TextChanged += (s, a) => Guard(OnQuickChanged, "batch rename");
            Click("QuickCase", OnQuickChanged);
            Click("QuickApply", OnQuickApply);
            Click("QuickMore", OnQuickMore);
            Click("ExportBtn", OnExport);
            Click("ImportBtn", OnImport);
            Click("RefreshBtn", OnRefresh);

            DataGrid grid = TheGrid;
            grid.CanUserReorderColumns = true;
            grid.LoadingRow += OnLoadingRow;
            grid.SelectionChanged += (s, a) => Guard(OnSelectionChanged, "selection");
            grid.PreviewMouseLeftButtonDown += OnGridClick;
            grid.MouseDoubleClick += OnGridDoubleClick;
            grid.Sorting += (s, a) => a.Handled = true;
            grid.FrozenColumnCount = 1;
            grid.SizeChanged += (s, a) => KeepNameWide();
            grid.Loaded += (s, a) => WatchViewport();
            Click("SelectProjectBtn", () => OnSelect("project"));
            Click("SelectViewBtn", () => OnSelect("view"));
            Click("IsolateViewBtn", OnIsolateView);
            Click("ApplyBtn", OnApply);
            Click("DiscardBtn", OnDiscard);
            Click("IsolateBtn", OnShowEverything);
            grid.MouseRightButtonUp += OnGridRightClick;
            grid.ColumnReordered += OnColumnReordered;
            body.SizeChanged += (s, a) => OnBodyResized();
            if (Window != null)
            {
                Window.KeyDown += OnKey;
                Window.Closed += (s, a) => OnClosed();
            }
            else body.KeyDown += OnKey;

            debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            debounce.Tick += (s, a) =>
            {
                debounce.Stop();
                if (!pendingFilter) return;
                pendingFilter = false;
                Rebuild();
            };
            previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            previewTimer.Tick += (s, a) => PreviewTick();   // started only while pictures are waiting
            try
            {
                uiapp.Application.DocumentChanged += OnDocumentChanged;
            }
            catch (Exception error)
            {
                FvCore.Log("could not watch DocumentChanged:\n" + error);
            }
            try
            {
                uiapp.ViewActivated += OnViewActivated;
            }
            catch (Exception error)
            {
                FvCore.Log("could not watch ViewActivated:\n" + error);
            }
#if !REVIT2023
            try
            {
                uiapp.ThemeChanged += OnRevitThemeChanged;
            }
            catch (Exception)
            {
            }
#endif
            try
            {
                systemThemeWatch = RevoBIM.Helpers.SystemTheme.Watch(FollowTheme);
            }
            catch (Exception)
            {
            }
            settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FvCore.AsInt(Settings, "settle_ms", 200, 10000)) };
            settle.Tick += (s, a) => SettleTick();
        }

        private void ApplyScale()
        {
            double factor = FvCore.AsInt(Settings, "ui_scale", 50, 160) / 100.0;
            var target = E<FrameworkElement>("RootBorder") ?? body;
            try
            {
                target.LayoutTransform = Math.Abs(factor - 1.0) < 0.001 ? null : new ScaleTransform(factor, factor);
            }
            catch (Exception)
            {
            }
        }

        private void RestoreFromSettings()
        {
            scope = FvCore.Get(Settings, "default_scope");
            if (scope != "project" && scope != "view" && scope != "all") scope = "project";
            string label = FvUi.Other(palette);
            label = char.ToUpperInvariant(label[0]) + label.Substring(1);
            foreach (string name in new[] { "ThemeChip", "DockThemeChip" })
            {
                var chip = E<ContentControl>(name);
                if (chip != null) chip.Content = label;
            }
            foreach (string name in FvCore.AsList(Settings, "columns")) columns.Add(NewParamColumn(name));
            PaintImagesToggle();
            PaintScopeFold();
            PaintScope();
            PaintDebug();
            if (Window != null) SetDockChips(FvCore.Get(Settings, "dock_side"));
        }

        // ---------------- narrow layouts

        private void OnBodyResized()
        {
            double width = body.ActualWidth;
            if (width <= 0) return;
            var selectLabel = E<UIElement>("SelectLabel");
            if (selectLabel != null) selectLabel.Visibility = width >= 620 ? Visibility.Visible : Visibility.Collapsed;
            var project = E<ContentControl>("SelectProjectBtn");
            if (project != null) project.Content = width >= 460 ? "Entire Project" : "Project";
            var view = E<ContentControl>("SelectViewBtn");
            if (view != null) view.Content = width >= 460 ? "Active View" : "View";
            var isolate = E<ContentControl>("IsolateViewBtn");
            if (isolate != null && !viewIsolated) isolate.Content = width >= 560 ? "Isolate in View" : "Isolate";
            var chips = E<UIElement>("DockChips");
            if (chips != null) chips.Visibility = width >= 900 ? Visibility.Visible : Visibility.Collapsed;
            var version = E<UIElement>("VersionText");
            if (version != null) version.Visibility = width >= 700 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------------- opening

        public void Show()
        {
            if (Window != null)
            {
                Window.Show();
                chrome.OwnToRevit();
                string side = FvCore.Get(Settings, "dock_side");
                if (side == "left" || side == "right") chrome.Dock(side);
            }
            SetStatus("Reading the project...");
            RequestLists();
        }

        public void BringToFront()
        {
            if (chrome != null) chrome.BringToFront();
            else if (Window != null) Window.Activate();
        }

        private void RequestLists()
        {
            Raise(new FvJob
            {
                Kind = "lists", IncludeSystem = FvCore.AsBool(Settings, "include_system"), IncludeAnnotation = FvCore.AsBool(Settings, "include_annotation"),
                Done = o => OnListsDone((FvHandler.ListsResult)o),
            });
        }

        private void Raise(FvJob job)
        {
            if (job.Failed == null) job.Failed = OnJobFailed;
            if (!handler.Submit(job)) OnJobFailed("Revit did not accept the request. Close any open Revit dialog or command and try again.");
        }

        private void OnJobFailed(string text)
        {
            busy = false;
            SetBusy(false);
            ShowApplyProgress(false);
            UpdateEditBar();
            FvCore.Log(text);
            string first = (text ?? "").Trim().Replace("\r\n", "\n").Split('\n')[0];
            SetStatus("Something went wrong: " + (first.Length > 0 ? first : "unknown"));
            FvUi.Prompt(Window, palette, "Family Viewer could not finish", text, "Close", null, "orange");
        }

        private void OnListsDone(FvHandler.ListsResult data)
        {
            categories = data.Categories;
            phases = data.Phases;
            worksets = data.Worksets;
            docTitle = data.DocTitle;
            viewName = data.ViewName;
            viewNow = "";
            List<string> wanted = FvCore.AsList(Settings, "categories");
            if (wanted.Count > 0)
            {
                var byName = new Dictionary<string, long>();
                foreach (FvCategory c in categories) byName[c.Name] = c.Id;
                var picked = new HashSet<long>();
                foreach (string name in wanted)
                {
                    long id;
                    if (byName.TryGetValue(name, out id)) picked.Add(id);
                }
                catSelected = picked.Count > 0 ? picked : null;
            }
            else catSelected = null;
            FvCore.Log("lists: " + categories.Count + " categories, " + phases.Count + " phases, " + worksets.Count + " worksets on " + docTitle +
                       (catSelected != null ? " | " + catSelected.Count + " categories picked" : ""));
            PaintScope();
            FillPhaseList();
            FillCategoryList();
            UpdateCatToggle();
            RequestRead();
        }

        // ---------------- reading

        private void RequestRead()
        {
            if (busy) return;
            ResetFilters();
            busy = true;
            SetBusy(true);
            SetStatus("Reading families and counting elements...");
            Raise(new FvJob
            {
                Kind = "read", Scope = scope, Categories = catSelected != null ? catSelected.ToList() : null, Columns = ParamColumnNames(),
                IncludeSystem = FvCore.AsBool(Settings, "include_system"), IncludeAnnotation = FvCore.AsBool(Settings, "include_annotation"),
                IgnoreNested = FvCore.AsBool(Settings, "ignore_nested"), PhaseId = phaseId, PhaseMode = FvCore.Get(Settings, "phase_mode"),
                Done = o => OnReadDone((FvHandler.ReadOutcome)o),
            });
        }

        private void OnReadDone(FvHandler.ReadOutcome outcome)
        {
            busy = false;
            int dropped = pending.Count;
            pending = new Dictionary<string, string>();
            stagedFrom = new Dictionary<string, string>();
            SetBusy(false);
            result = outcome.Result;
            typeParams = null;
            families = result.Families;
            if (!string.IsNullOrEmpty(outcome.ViewName)) viewName = outcome.ViewName;
            viewNow = "";
            foldUndo = null;
            readMs = outcome.Ms;
            previewsAt = 0;
            previewBatches = 0;
            PaintScope();
            dirty = false;
            MarkRefresh(false);
            bool opened = FvCore.AsBool(Settings, "families_open");
            foreach (FvRow parent in families) parent.Open = opened;
            previews.Clear(); previewMisses.Clear(); previewRetry.Clear();
            instanceRows.Clear();
            loading = false;
            FvCore.Log("read: scope " + scope + ", " + result.TypesFound + " types, " + result.InstancesSeen + " elements offered, " + result.InScopeSeen +
                       " in the ticked categories, " + result.InstanceTotal + " counted, " + result.NestedOut + " nested out, " + result.PhasedOut + " phased out, " +
                       families.Count + " families" + (result.Notes.Count > 0 ? " | " + string.Join(" ", result.Notes) : "") + " | " + readMs + " ms");
            BuildDisciplineBar();
            Rebuild();
            PaintFold();
            if (restoreAfterRead != null)
            {
                FilterState state = restoreAfterRead;
                restoreAfterRead = null;
                ApplyFilterState(state);
                Rebuild();
                SetStatus("Applied, and the filters you had before the import are back.");
            }
            if (dropped > 0)
                SetStatus(dropped + " staged change" + (dropped == 1 ? "" : "s") + " were dropped: the model was re-read and the rows they were staged against are gone.");
        }

        // ---------------- columns

        private static FvColumn NewParamColumn(string name)
        {
            return new FvColumn(name, name, "param", 1.1, 130.0);
        }

        private List<string> ParamColumnNames()
        {
            return columns.Where(c => c.Kind == "param").Select(c => c.Key).ToList();
        }

        private string Signature()
        {
            return string.Join("::", columns.Select(c => c.Key + "|" + c.Kind + "|" + c.Sort));
        }

        private void RebuildColumns()
        {
            string signature = Signature();
            if (signature == columnSignature) return;
            columnSignature = signature;
            DataGrid grid = TheGrid;
            grid.Columns.Clear();
            // the count is always the last column, at the right of the table
            foreach (FvColumn column in columns.OrderBy(c => c.Key == FvModel.KeyCount ? 1 : 0).ToList())
            {
                var item = new DataGridTemplateColumn();
                if (column.Key == FvModel.KeyName) item.CellTemplate = FvGrid.NameTemplate(converter);
                else if (column.Key == FvModel.KeyCount)
                    item.CellTemplate = FvGrid.Template(FvGrid.TextFactory(converter, FvModel.KeyCount, "count.fg", "count.weight", HorizontalAlignment.Center));
                else if (column.Key == FvModel.KeyCategory)
                    item.CellTemplate = FvGrid.Template(FvGrid.TextFactory(converter, FvModel.KeyCategory, "name.fg"));
                else
                    item.CellTemplate = FvGrid.Template(FvGrid.TintedFactory(converter, "p:" + column.Key, "pfg:" + column.Key, "pweight:" + column.Key, null,
                                                                             "tint:" + column.Key));
                item.Header = FvGrid.BuildHeader(column, this);
                item.Width = column.Key == FvModel.KeyName
                    ? new DataGridLength(column.Width, DataGridLengthUnitType.Star)
                    : new DataGridLength(column.Pixels, DataGridLengthUnitType.Pixel);
                item.MinWidth = column.Minimum;
                item.CanUserSort = false;
                item.CanUserReorder = column.Key != FvModel.KeyName && column.Key != FvModel.KeyCount;
                column.Column = item;
                grid.Columns.Add(item);
                // a column dragged wider or narrower: the name column takes up the difference, so the count stays at the right edge
                System.ComponentModel.DependencyPropertyDescriptor.FromProperty(DataGridColumn.WidthProperty, typeof(DataGridColumn))
                      .AddValueChanged(item, (s, a) => grid.Dispatcher.BeginInvoke(new Action(KeepNameWide), DispatcherPriority.Background));
            }
            // no column of its own for adding one: right click a header and Add Parameter. The count stays the last column.
            PaintSortArrows();
            grid.Dispatcher.BeginInvoke(new Action(KeepNameWide), DispatcherPriority.Loaded);
        }

        public bool CanRemove(FvColumn column)
        {
            return column.Key != FvModel.KeyName && column.Key != FvModel.KeyCount;
        }

        public void RemoveColumn(FvColumn column)
        {
            if (!CanRemove(column) || !columns.Contains(column)) return;
            columns.Remove(column);
            SaveColumns();
            columnSignature = null;
            if (column.Kind == "param") RequestRead();
            else Rebuild();
            SetStatus("Removed the " + (string.IsNullOrEmpty(column.Title) ? "blank" : column.Title) + " column. Right click a column heading to add one.");
        }

        private void OnColumnReordered(object sender, DataGridColumnEventArgs args)
        {
            try
            {
                foreach (var pair in new[] { Tuple.Create(0, FvModel.KeyName), Tuple.Create(columns.Count(c => c.Column != null) - 1, FvModel.KeyCount) })
                {
                    FvColumn column = columns.FirstOrDefault(c => c.Key == pair.Item2 && c.Column != null);
                    if (column != null && column.Column.DisplayIndex != pair.Item1) column.Column.DisplayIndex = pair.Item1;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                columns = columns.Select(c => Tuple.Create(c.Column != null ? c.Column.DisplayIndex : 99, c)).OrderBy(p => p.Item1).Select(p => p.Item2).ToList();
            }
            catch (Exception)
            {
            }
            columnSignature = Signature();
            SaveColumns();
        }

        private void OnAddColumn()
        {
            var have = new HashSet<string>(columns.Select(c => c.Key));
            if (!have.Contains(FvModel.KeyCategory))
            {
                columns.Add(new FvColumn(FvModel.KeyCategory, "Category", "fixed", 1.0, 90.0, 140.0));
                columnSignature = null;
                Rebuild();
                return;
            }
            if (!have.Contains(FvModel.KeyCount))
            {
                columns.Add(new FvColumn(FvModel.KeyCount, "Count", "fixed", 0.55, 60.0, 74.0));
                columnSignature = null;
                Rebuild();
                return;
            }
            if (result == null) return;
            List<string> used = ParamColumnNames();
            List<string> offer = result.ParamNames.Where(n => !used.Contains(n)).ToList();
            if (offer.Count == 0)
            {
                SetStatus("Every parameter these categories carry is already a column.");
                return;
            }
            columns.Add(NewParamColumn(offer[0]));
            SaveColumns();
            RequestRead();
        }

        public List<string> ParamOffer(FvColumn column)
        {
            var names = result != null ? result.ParamNames.ToList() : new List<string>();
            var used = new HashSet<string>(ParamColumnNames());
            used.Remove(column.Key);
            List<string> offer = names.Where(n => !used.Contains(n)).ToList();
            if (!string.IsNullOrEmpty(column.Key) && !offer.Contains(column.Key)) offer.Insert(0, column.Key);
            return offer;
        }

        public void PickParam(FvColumn column, string chosen)
        {
            if (chosen == column.Key) return;
            if (chosen == FvGrid.ParamRemove)
            {
                columns.Remove(column);
                SaveColumns();
                columnSignature = null;
                RequestRead();
                return;
            }
            if (chosen == FvGrid.ParamNone)
            {
                column.Key = "";
                column.Title = "";
                column.Search = "";
                column.Allowed = null;
                if (column.PickerChip != null) column.PickerChip.Content = FvGrid.ParamNone;
                SaveColumns();
                columnSignature = null;
                Rebuild();
                return;
            }
            column.Key = chosen;
            column.Title = chosen;
            column.Search = "";
            column.Allowed = null;
            if (column.PickerChip != null) column.PickerChip.Content = chosen;
            SaveColumns();
            columnSignature = null;
            RequestRead();
        }

        private void SaveColumns()
        {
            FvCore.SetList(Settings, "columns", ParamColumnNames());
            FvCore.SaveSettings(Settings);
        }

        // ---------------- filters

        public void OnFilterChanged()
        {
            pendingFilter = true;
            try
            {
                debounce.Stop();
                debounce.Start();
            }
            catch (Exception)
            {
                Rebuild();
            }
        }

        public void FillTickList(FvColumn column)
        {
            if (column.ListBox == null) return;
            string needle = column.TickSearch != null ? column.TickSearch.Text ?? "" : "";
            column.ListBox.Items.Clear();
            List<KeyValuePair<string, int>> values = FvGrid.DistinctValues(families, column.Key, AllInstanceRows());
            RoutedEventHandler toggled = (s, a) =>
            {
                var chosen = new HashSet<string>();
                var everything = new HashSet<string>();
                foreach (object item in column.ListBox.Items)
                {
                    var box = item as CheckBox;
                    if (box == null) continue;
                    string text = Convert.ToString(box.Tag) ?? "";
                    everything.Add(text);
                    if (box.IsChecked == true) chosen.Add(text);
                }
                HashSet<string> existing = column.Allowed != null ? new HashSet<string>(column.Allowed) : new HashSet<string>(values.Select(v => v.Key));
                existing.ExceptWith(everything);
                existing.UnionWith(chosen);
                column.Allowed = existing.Count == values.Count ? null : existing;
                OnFilterChanged();
            };
            foreach (var value in values)
            {
                if (needle.Length > 0 && !FvCore.MatchesSearch(value.Key.Length > 0 ? value.Key : "(blank)", needle)) continue;
                bool ticked = column.Allowed == null || column.Allowed.Contains(value.Key);
                column.ListBox.Items.Add(FvGrid.TickItem(value.Key, value.Value, ticked, toggled));
            }
        }

        public void SetAllTicks(FvColumn column, bool state)
        {
            column.Allowed = state ? null : new HashSet<string>();
            FillTickList(column);
            OnFilterChanged();
        }

        public void OnSort(FvColumn column)
        {
            if (sortKey == column.Key) sortDir = -sortDir;
            else
            {
                sortKey = column.Key;
                sortDir = 1;
            }
            PaintSortArrows();
            SortedChanged();
            Rebuild();
        }

        private void SortedChanged()
        {
            if (grouping && !CanGroup()) grouping = false;
            PaintInstanceButtons();
        }

        private void PaintSortArrows()
        {
            foreach (FvColumn column in columns)
            {
                bool sortedBy = column.Key == sortKey && sortDir != 0;
                if (column.Arrow != null)
                {
                    column.Arrow.Data = Geometry.Parse(sortedBy && sortDir > 0 ? FvGrid.ArrowUp : FvGrid.ArrowDown);
                    column.Arrow.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, sortedBy ? "AccentOrange" : "FgMuted");
                    column.Arrow.Opacity = sortedBy ? 1.0 : 0.45;
                }
                if (column.Outline == null) continue;
                if (sortedBy) column.Outline.SetResourceReference(Border.BorderBrushProperty, "AccentOrange");
                else column.Outline.BorderBrush = null;
            }
        }

        // ---------------- rows

        private void Rebuild()
        {
            CloseEditor();
            if (loading) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            RebuildColumns();
            List<FvRow> list;
            if (isolated) list = IsolatedFamilies();
            else
            {
                // a search or a column filter shows what it found: the types that match are opened out under their families
                bool finding = !string.IsNullOrEmpty(GlobalSearchBox.Text) || columns.Any(c => !string.IsNullOrEmpty(c.Search) || c.Allowed != null);
                list = FvGrid.ApplyFilters(families, columns.Where(c => !string.IsNullOrEmpty(c.Key)).ToList(), GlobalSearchBox.Text ?? "", finding ? true : (bool?)null);
            }
            if (disciplineFilter != null && !isolated) list = list.Where(f => NoCase.Equals(DisciplineOf(f), disciplineFilter)).ToList();
            list = FvGrid.SortFamilies(list, sortKey, sortDir);
            shown = list;
            AttachInstances(list);
            List<FvRow> flat = Outline(list);
            int cap = FvCore.AsInt(Settings, "max_rows", 200, 100000);
            truncated = flat.Count > cap;
            if (truncated) flat = flat.Take(cap).ToList();
            rows = flat;
            HashSet<long> selected = SelectedTypeIds();
            TheGrid.ItemsSource = new List<object>(rows);
            RestoreSelection(selected);
            var empty = E<TextBlock>("EmptyNote");
            if (rows.Count > 0) empty.Visibility = Visibility.Collapsed;
            else
            {
                empty.Visibility = Visibility.Visible;
                empty.Text = EmptyReason();
            }
            QueuePreviews();
            UpdateFooter();
            watch.Stop();
            rebuildMs = watch.ElapsedMilliseconds;
            FvCore.Trace("list built in " + rebuildMs + " ms: " + shown.Count + " families, " + rows.Count + " rows, " + previewQueue.Count + " pictures to make");
            PaintDebug();
        }

        private string EmptyReason()
        {
            if (isolated) return "Nothing was changed by that workbook.";
            if (families.Count == 0)
            {
                var notes = result != null ? result.Notes.ToList() : new List<string>();
                string head = "Nothing was found at this scope.";
                if (scope == FvModel.ScopeView) head = "Nothing is placed in the active view" + (viewName.Length > 0 ? " (" + viewName + ")" : "") + ".";
                else if (scope == FvModel.ScopeProject) head = "Nothing is placed anywhere in this project.";
                string tail = "Entire project and Active view only list families that are placed. Press All loaded at the top to see every family loaded.";
                if (scope == FvModel.ScopeView && result != null && result.InScopeSeen == 0)
                    tail = "The categories you have ticked do exist in the project - there is just nothing of them in this view. Press Entire project at the top to " +
                           "see them, or open a view that has some.";
                if (scope == FvModel.ScopeAll) tail = "Check the category picker - unticking every category shows nothing.";
                if (phaseId != 0)
                    tail = "A phase is set, and the phase icon is orange to say so. Set it back to every phase if that is not what you meant.\n" + tail;
                notes.Add(tail);
                return head + "\n" + string.Join("\n", notes);
            }
            int hidden = families.Sum(p => p.Children.Count);
            if (disciplineFilter != null && string.IsNullOrEmpty(GlobalSearchBox.Text) && !columns.Any(c => !string.IsNullOrEmpty(c.Search) || c.Allowed != null))
                return "Nothing of " + disciplineFilter + " is in the list. Press All on the discipline row.";
            var narrowed = columns.Where(c => !string.IsNullOrEmpty(c.Search) || c.Allowed != null).Select(c => string.IsNullOrEmpty(c.Title) ? c.Key : c.Title).ToList();
            if (narrowed.Count > 0)
                return "All " + hidden + " types were hidden by the filters on " + string.Join(", ", narrowed) + ".\nClear those search boxes, or tick some values back on.";
            if (!string.IsNullOrEmpty(GlobalSearchBox.Text)) return "None of the " + hidden + " types match \"" + GlobalSearchBox.Text + "\".";
            return "The list is empty, and neither the read nor the filters explain it. Refresh, and please report it if it happens again.";
        }

        private void RestoreSelection(HashSet<long> typeIds)
        {
            if (typeIds == null || typeIds.Count == 0) return;
            try
            {
                DataGrid grid = TheGrid;
                grid.SelectedItems.Clear();
                foreach (FvRow row in rows)
                    if (row.Kind != FvModel.FamilyRow && typeIds.Contains(row.TypeId)) grid.SelectedItems.Add(row);
            }
            catch (Exception)
            {
            }
        }

        private void UpdateFooter()
        {
            int familyCount = shown.Count, types = shown.Sum(p => p.Children.Count), instances = shown.Sum(p => p.Count);
            string text = string.Join(" - ", new[]
            {
                familyCount != 1 ? familyCount + " families" : "1 family", types != 1 ? types + " types" : "1 type",
                instances != 1 ? instances + " elements" : "1 element",
            });
            if (truncated) text += " - the list is showing the first " + FvCore.AsInt(Settings, "max_rows", 200, 100000) + " rows; Export list writes them all";
            SetStatus(text);
            if (disciplineFilter != null) SetStatus(disciplineFilter + " only  -  " + text);
            string phase = "every phase";
            if (phaseId != 0)
            {
                FvPhase entry = phases.FirstOrDefault(p => p.Id == phaseId);
                if (entry != null)
                    phase = "phase " + entry.Name + (FvCore.Get(Settings, "phase_mode") != "existing" ? ", counting what was created in it" : ", counting what stands in it");
            }
            // the scope has its own bar: this line only says what else narrows the count
            string note = phaseId != 0 ? "Counting " + phase + "." : "";
            if (result != null && result.NoPhase > 0) note += " " + result.NoPhase + " elements carry no phase at all and were left out.";
            if (result != null && result.Notes.Count > 0) note += " " + string.Join(" ", result.Notes);
            var scopeNote = E<TextBlock>("ScopeNote");
            scopeNote.Text = note.Trim();
            scopeNote.Visibility = scopeNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SetStatus(string text)
        {
            try
            {
                E<TextBlock>("StatusText").Text = text;
            }
            catch (Exception)
            {
            }
        }

        // ---------------- previews

        private void OnImagesToggle()
        {
            bool showing = E<ToggleButton>("ImagesToggle").IsChecked == true;
            Settings["show_previews"] = showing ? "1" : "0";
            FvCore.SaveSettings(Settings);
            PaintImagesToggle();
            RefreshCells();
            if (showing) QueuePreviews();
        }

        private void PaintImagesToggle()
        {
            bool showing = FvCore.AsBool(Settings, "show_previews");
            var toggle = E<ToggleButton>("ImagesToggle");
            if (toggle == null) return;
            toggle.IsChecked = showing;
            toggle.ToolTip = showing ? "Hide the family images" : "Show the family images";
        }

        public double PreviewEdge(FvRow row)
        {
            if (!FvCore.AsBool(Settings, "show_previews")) return 0;
            string where = FvCore.Get(Settings, "preview_on");
            bool family = row.Kind == FvModel.FamilyRow;
            if (where == "family" && !family) return 0;
            if (where == "type" && family) return 0;
            if (row.Kind == FvModel.InstanceRow || row.Kind == FvModel.GroupRow || row.IsHeading) return 0;
            return FvCore.AsInt(Settings, "preview_size", 16, 256);
        }

        private static long PreviewId(FvRow row)
        {
            return row.Kind == FvModel.FamilyRow ? row.PreviewId : row.TypeId;
        }

        public ImageSource PreviewFor(FvRow row)
        {
            if (PreviewEdge(row) <= 0) return null;
            long key = PreviewId(row);
            ImageSource image;
            return key != 0 && previews.TryGetValue(key, out image) ? image : null;
        }

        private void QueuePreviews()
        {
            if (!FvCore.AsBool(Settings, "show_previews"))
            {
                previewQueue = new List<long>();
                return;
            }
            var wanted = new List<long>();
            var seen = new HashSet<long>();
            foreach (FvRow row in rows)
            {
                if (PreviewEdge(row) <= 0) continue;
                long key = PreviewId(row);
                if (key != 0 && !previews.ContainsKey(key) && seen.Add(key)) wanted.Add(key);
            }
            previewQueue = wanted;
            // the timer only runs while there is something to fetch
            if (wanted.Count > 0) previewTimer.Start();
            else if (!previewBusy && previewRetry.Count == 0) previewTimer.Stop();
        }

        private void PreviewTick()
        {
            if (!Closed && previewQueue.Count == 0 && previewRetry.Count > 0)
            {
                if (DateTime.Now < previewRetryAt) return;   // the timer keeps running until they are due
                previewQueue.AddRange(previewRetry.Where(id => !previews.ContainsKey(id)));
                previewRetry.Clear();
            }
            if (Closed || previewQueue.Count == 0)
            {
                if (!previewBusy) previewTimer.Stop();
                return;
            }
            // a batch Revit never answered (it was closed over, or a command swallowed it) must not stop every later picture
            if (previewBusy && (DateTime.Now - previewStarted).TotalSeconds > 30)
            {
                previewBusy = false;
                FvCore.Log("a picture batch was not answered in 30 s: carrying on with the next");
            }
            if (previewBusy || busy) return;
            List<long> batch = previewQueue.Take(FvHandler.PreviewBatch).ToList();
            previewQueue.RemoveRange(0, batch.Count);
            previewBusy = true;
            previewStarted = DateTime.Now;
            int size = FvCore.AsInt(Settings, "preview_size", 16, 256);
            if (previews.Count == 0 || size < previewsAt || previewsAt == 0) previewsAt = size;
            bool taken = handler.Submit(new FvJob
            {
                Kind = "preview", Ids = batch, Size = size,
                // on the last ask, another type of the same family may stand in for a type Revit has no picture of
                LastTry = batch.Any(id => previewMisses.ContainsKey(id) && previewMisses[id] >= PreviewTries - 1),
                Done = o => OnPreviewsDone((Dictionary<long, System.Windows.Media.Imaging.BitmapImage>)o),
                Failed = t =>
                {
                    previewBusy = false;
                    FvCore.Log("previews failed, asked for again:\n" + t);
                    AskAgain(batch);
                },
            });
            if (!taken)
            {
                // Revit is in the middle of something: the batch goes back to the front and the next tick tries again
                previewBusy = false;
                previewQueue.InsertRange(0, batch);
            }
        }

        /// <summary>Pictures Revit did not give are asked for again, up to PreviewTries times each; after that the row stays without one.</summary>
        private void AskAgain(IEnumerable<long> ids)
        {
            bool any = false;
            foreach (long id in ids)
            {
                int misses;
                previewMisses.TryGetValue(id, out misses);
                previewMisses[id] = ++misses;
                if (misses >= PreviewTries)
                {
                    previews[id] = null;
                    continue;
                }
                if (!previewRetry.Contains(id)) previewRetry.Add(id);
                any = true;
            }
            if (!any) return;
            previewRetryAt = DateTime.Now.AddMilliseconds(1500);
            previewTimer.Start();
        }

        private void OnPreviewsDone(Dictionary<long, System.Windows.Media.Imaging.BitmapImage> made)
        {
            previewBusy = false;
            if (Closed) return;
            var missed = new List<long>();
            foreach (var pair in made)
            {
                if (pair.Value != null) previews[pair.Key] = pair.Value;
                else missed.Add(pair.Key);
            }
            if (missed.Count > 0) AskAgain(missed);
            previewMs = (long)(DateTime.Now - previewStarted).TotalMilliseconds;
            previewBatches++;
            FvCore.Trace("pictures: " + made.Count + " made in " + previewMs + " ms, " + previewQueue.Count + " waiting");
            // only the rows whose picture arrived are drawn again: redrawing the whole grid for every batch of ten made scrolling stutter
            try
            {
                // every picture on screen is read again from the cache, not only the rows of this batch: it is a few dozen
                // images, and a row that missed an earlier redraw is put right by the next one
                FvGrid.RefreshPictures(TheGrid);
            }
            catch (Exception error)
            {
                FvCore.Log("picture rows could not be redrawn, the whole list was:\n" + error);
                RefreshCells();
            }
            if (FvCore.DebugOn) PaintDebug();
        }

        // ---------------- cell helpers the converter calls back into

        public Brush GroupTint(FvRow row, string columnKey)
        {
            if (!grouping || columnKey != sortKey) return null;
            string value;
            if (row.Kind == FvModel.GroupRow) value = row.GroupKey;
            else if (row.Kind == FvModel.InstanceRow && row.Parent != null && row.Parent.Kind == FvModel.GroupRow) value = row.Parent.GroupKey;
            else return null;
            Brush made;
            if (tints.TryGetValue(value, out made)) return made;
            string[] colours = palette == "dark" ? FvGrid.GroupTints : FvGrid.GroupTintsLight;
            if (!tintOrder.Contains(value)) tintOrder.Add(value);
            made = BrushFromHex(colours[tintOrder.IndexOf(value) % colours.Length]);
            tints[value] = made;
            return made;
        }

        public double FamilyFontSize()
        {
            return FvCore.AsInt(Settings, "family_row_size", 11, 22);
        }

        private Brush FamilyRowBrush()
        {
            string chosen = FvCore.Get(Settings, "family_row_shade").Trim();
            if (chosen.Length > 0)
            {
                Brush made = BrushFromHex(chosen);
                if (made != null) return made;
            }
            return BrushOf("FamilyRowBg");
        }

        private Brush BrushFromHex(string text)
        {
            Brush made;
            if (shadeCache.TryGetValue(text, out made)) return made;
            try
            {
                made = (Brush)new BrushConverter().ConvertFromString(text);
                if (made != null) made.Freeze();
            }
            catch (Exception)
            {
                made = null;
            }
            shadeCache[text] = made;
            return made;
        }

        private void OnLoadingRow(object sender, DataGridRowEventArgs args)
        {
            try
            {
                var row = args.Row.Item as FvRow;
                // a container handed the row it last showed keeps its old (blank) picture: read it again, now and once its cells are built
                DataGridRow container = args.Row;
                FvGrid.RefreshPictures(container);
                container.Dispatcher.BeginInvoke(new Action(() => FvGrid.RefreshPictures(container)), DispatcherPriority.Loaded);
                if (row != null && row.Kind == FvModel.FamilyRow) args.Row.Background = FamilyHasImport(row) ? BrushOf("ImportRowBg") : FamilyRowBrush();
                else if (row != null && row.Kind == FvModel.DisciplineRow) args.Row.Background = BrushOf("BarBg");
                else if (row != null && row.Kind == FvModel.CategoryRow) args.Row.Background = BrushOf("CardBg");
                else args.Row.ClearValue(Control.BackgroundProperty);
                args.Row.Cursor = row != null && row.IsHeading ? Cursors.Hand : null;
            }
            catch (Exception)
            {
            }
        }

        public Brush BrushOf(string key)
        {
            try
            {
                var found = themeHost.Resources[key] as Brush;
                if (found != null) return found;
            }
            catch (Exception)
            {
            }
            try
            {
                return body.TryFindResource(key) as Brush;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public string TooltipFor(FvRow row)
        {
            if (row == null) return "";
            if (row.IsHeading)
                return row.Head + "\n" + row.Children.Count + (row.Children.Count == 1 ? " family" : " families") + "  -  " + row.Count + " elements\nClick to " +
                       (row.Open ? "close" : "open") + (row.Kind == FvModel.CategoryRow ? "\nShift + click, or right click, to open every family and type in it" : "");
            if (row.Kind == FvModel.FamilyRow)
                return row.FamilyName + "\n" + row.Category + "  -  " + row.Children.Count + " types  -  " + row.Count + " elements";
            return row.FamilyName + " : " + row.TypeName + "\nType id " + row.TypeId + "  -  " + row.Count + " elements";
        }

        // ---------------- categories

        private void FillCategoryList()
        {
            string needle = E<TextBox>("CatSearch").Text ?? "";
            var list = E<ListBox>("CatList");
            list.Items.Clear();
            RoutedEventHandler toggled = (s, a) =>
            {
                var picked = new HashSet<long>(categories.Where(c => catSelected == null || catSelected.Contains(c.Id)).Select(c => c.Id));
                foreach (object item in list.Items)
                {
                    var box = item as CheckBox;
                    if (box == null) continue;
                    long value = Convert.ToInt64(box.Tag);
                    if (box.IsChecked == true) picked.Add(value);
                    else picked.Remove(value);
                }
                catSelected = picked.Count == categories.Count ? null : picked;
                UpdateCatToggle();
            };
            // under their disciplines, in the Family Catalogue's order and with its symbols
            string lastDiscipline = null;
            int shownCount = 0;
            foreach (FvCategory entry in categories.OrderBy(c => RevoBIM.Tools.FamilyCatalogue.FcTree.DisciplineRank(CatDiscipline(c))).ThenBy(c => CatDiscipline(c), NoCase).ThenBy(c => c.Name, FvCore.Natural))
            {
                if (needle.Length > 0 && !FvCore.MatchesSearch(entry.Name, needle)) continue;
                if (!NoCase.Equals(lastDiscipline ?? "", CatDiscipline(entry)))
                {
                    lastDiscipline = CatDiscipline(entry);
                    list.Items.Add(CategoryListHeading(lastDiscipline, list.Items.Count == 0));
                }
                shownCount++;
                var box = FvGrid.Styled(new CheckBox(), "ThemedCheck");
                box.Content = CategoryListLine(entry);
                box.Tag = entry.Id;
                box.IsChecked = catSelected == null || catSelected.Contains(entry.Id);
                box.Margin = new Thickness(10, 2, 2, 2);
                box.Checked += toggled;
                box.Unchecked += toggled;
                list.Items.Add(box);
            }
            int total = categories.Count, count = shownCount;
            E<TextBlock>("CatCount").Text = count == total ? total + " categories in this project" : count + " of " + total + " shown";
        }

        private void UpdateCatToggle()
        {
            PaintFilterIcons();
            string text;
            if (catSelected == null) text = "all " + categories.Count;
            else if (catSelected.Count == 0) text = "none picked";
            else if (catSelected.Count == 1)
            {
                long only = catSelected.First();
                FvCategory entry = categories.FirstOrDefault(c => c.Id == only);
                text = entry != null ? entry.Name : only.ToString(CultureInfo.InvariantCulture);
            }
            else text = catSelected.Count + " picked";
            var toggle = E<FrameworkElement>("CatToggle");
            if (toggle != null) toggle.ToolTip = "Categories - " + text;
        }

        private void OnCatToggle()
        {
            var popup = E<Popup>("CatPopup");
            if (Reopened("CatToggle", "CatPopup")) return;
            popup.IsOpen = E<ToggleButton>("CatToggle").IsChecked == true;
            if (!popup.IsOpen) return;
            catSnapshotAll = catSelected == null;
            catSnapshot = catSelected == null ? null : new HashSet<long>(catSelected);
            FillCategoryList();
        }

        private void OnCatClosed()
        {
            E<ToggleButton>("CatToggle").IsChecked = false;
            bool same = catSnapshotAll ? catSelected == null : catSelected != null && catSnapshot != null && catSnapshot.SetEquals(catSelected);
            if (same) return;
            var names = catSelected == null ? new List<string>() : categories.Where(c => catSelected.Contains(c.Id)).Select(c => c.Name).ToList();
            FvCore.SetList(Settings, "categories", names);
            FvCore.SaveSettings(Settings);
            RequestRead();
        }

        private void OnCatAll()
        {
            catSelected = null;
            FillCategoryList();
            UpdateCatToggle();
        }

        private void OnCatNone()
        {
            catSelected = new HashSet<long>();
            FillCategoryList();
            UpdateCatToggle();
        }

        private void OnCatFromView()
        {
            SetStatus("Looking at the active view...");
            Raise(new FvJob { Kind = "view_categories", Done = o => OnCatFromViewDone((Dictionary<string, object>)o) });
        }

        private void OnCatFromViewDone(Dictionary<string, object> data)
        {
            var found = new HashSet<long>((List<long>)data["ids"]);
            var known = new HashSet<long>(categories.Select(c => c.Id));
            var picked = new HashSet<long>(found.Where(known.Contains));
            int missing = found.Count(f => !known.Contains(f));
            if (picked.Count == 0)
            {
                SetStatus("Nothing in the active view belongs to a category this list covers, so the ticks were left alone.");
                return;
            }
            catSelected = picked;
            FillCategoryList();
            UpdateCatToggle();
            FvCore.SetList(Settings, "categories", categories.Where(c => picked.Contains(c.Id)).Select(c => c.Name));
            FvCore.SaveSettings(Settings);
            string view = Convert.ToString(data["view_name"]);
            string note = picked.Count + " categories ticked from " + (string.IsNullOrEmpty(view) ? "the active view" : view) + ".";
            if (missing > 0) note += " " + missing + " more are in the view but not in this list - system or annotation categories, which are off in Settings.";
            SetStatus(note);
            RequestRead();
        }

        // ---------------- the debug report

        private void OnDebug()
        {
            SetStatus("Gathering the report...");
            Raise(new FvJob { Kind = "debug", Done = o => OnDebugDone((Dictionary<string, object>)o) });
        }

        private void OnDebugDone(Dictionary<string, object> data)
        {
            List<string> lines = DebugLines(data);
            string path;
            try
            {
                path = FvCore.WriteDebug(lines);
            }
            catch (Exception error)
            {
                FvUi.Prompt(Window, palette, "The report could not be written", error.ToString(), "Close", null, "orange");
                return;
            }
            string copied = "";
            try
            {
                Clipboard.SetText(string.Join("\n", lines));
                copied = " It is on the clipboard too.";
            }
            catch (Exception)
            {
            }
            bool answer = FvUi.Prompt(Window, palette, "Debug report written",
                                      "Written to\n" + path + "\n\nIt says what the tool read, what the filters were set to, and what is actually in the active " +
                                      "view by category." + copied + "\n\nOpen the folder?", "Open folder", "Not now", "green");
            SetStatus("Debug report written to " + path);
            if (answer) FvUi.OpenFolder(path);
        }

        private List<string> DebugLines(Dictionary<string, object> data)
        {
            var output = new List<string>();
            Action<string> head = text =>
            {
                output.Add("");
                output.Add("== " + text + " " + new string('=', Math.Max(0, 58 - text.Length)));
            };
            output.Add("RevoBIM Family Viewer - debug report");
            output.Add("version " + FvCore.Version);
            output.Add("build " + RevoBuild.Info());
            output.Add("host " + (Docked ? "Revit's dockable pane" : "floating window"));
            head("Revit and the document");
            foreach (string key in new[] { "revit", "document", "path", "workshared", "active view", "view type" })
            {
                object v;
                output.Add("  " + key + ": " + (data.TryGetValue(key, out v) ? Convert.ToString(v) : ""));
            }
            head("What the tool was set to");
            output.Add("  scope: " + scope);
            output.Add("  phase: " + (PhaseName().Length > 0 ? PhaseName() : "every phase"));
            output.Add("  phase mode: " + FvCore.Get(Settings, "phase_mode"));
            if (catSelected == null) output.Add("  categories: all");
            else
            {
                var names = categories.Where(c => catSelected.Contains(c.Id)).Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                output.Add("  categories ticked (" + names.Count + "): " + string.Join(", ", names));
            }
            output.Add("  columns: " + string.Join(", ", ParamColumnNames()));
            var narrowed = columns.Where(c => !string.IsNullOrEmpty(c.Search) || c.Allowed != null).Select(c => string.IsNullOrEmpty(c.Title) ? c.Key : c.Title).ToList();
            output.Add("  column filters: " + (narrowed.Count > 0 ? string.Join(", ", narrowed) : "none"));
            output.Add("  search: " + (string.IsNullOrEmpty(GlobalSearchBox.Text) ? "(none)" : GlobalSearchBox.Text));
            head("Timings and the list");
            AddDebugTimings(output);
            head("What the read found");
            if (result == null) output.Add("  nothing has been read yet");
            else
            {
                output.Add("  types read: " + result.TypesFound);
                output.Add("  elements Revit offered: " + result.InstancesSeen);
                output.Add("  of those, in the ticked categories: " + result.InScopeSeen);
                output.Add("  of those, whose type was not read: " + result.InScopeNoMatch);
                output.Add("  elements whose type was not read (any category): " + result.NoTypeMatch);
                output.Add("  left out as nested: " + result.NestedOut);
                output.Add("  left out by the phase: " + result.PhasedOut);
                output.Add("  counted: " + result.InstanceTotal);
                output.Add("  families shown: " + shown.Count);
                output.Add("  rows drawn: " + rows.Count);
                if (result.ByCategory.Count > 0)
                {
                    output.Add("  counted by category:");
                    foreach (var pair in result.ByCategory.OrderBy(p => p.Key, StringComparer.Ordinal)) output.Add("    " + pair.Key + ": " + pair.Value);
                }
                foreach (string note in result.Notes) output.Add("  note: " + note);
            }
            head("What is actually in the active view, by category");
            object tallyObject;
            var tally = data.TryGetValue("view_categories", out tallyObject) ? tallyObject as Dictionary<string, int> : null;
            if (tally == null || tally.Count == 0) output.Add("  (nothing, or the view could not be read)");
            else
                foreach (var pair in tally.OrderBy(p => -p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)) output.Add("  " + pair.Key + ": " + pair.Value);
            head("Last import");
            if (lastImport.Length > 0)
                foreach (string line in lastImport.Split('\n')) output.Add("  " + line);
            else output.Add("  (no workbook imported this session)");
            var staged = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (string key in pending.Keys)
            {
                string source;
                if (!stagedFrom.TryGetValue(key, out source)) source = "hand";
                int n;
                staged.TryGetValue(source, out n);
                staged[source] = n + 1;
            }
            output.Add("  staged now: " + (staged.Count > 0 ? string.Join(", ", staged.Select(p => p.Value + " " + p.Key)) : "nothing"));
            head("Settings");
            foreach (string key in Settings.Keys.OrderBy(k => k, StringComparer.Ordinal)) output.Add("  " + key + " = " + Settings[key]);
            head("Log, most recent last");
            foreach (string line in FvCore.LogTail(150)) output.Add("  " + line);
            return output;
        }

        private string PhaseName()
        {
            FvPhase entry = phases.FirstOrDefault(p => p.Id == phaseId);
            return entry != null ? entry.Name : "";
        }

        private void OnRestoreDefault()
        {
            if (!FvUi.Prompt(Window, palette, "Restore defaults?",
                             "This clears every column search and tick filter, sets the phase to every phase, and sets the scope to all families in project including " +
                             "not placed.\n\nThe categories you have picked are kept, and nothing is written to the model.", "Restore", "Cancel", "orange"))
                return;
            ResetFilters();
            phaseId = 0;
            Settings["default_phase"] = "";
            scope = FvModel.ScopeAll;
            Settings["default_scope"] = FvModel.ScopeAll;
            FvCore.SaveSettings(Settings);
            loading = true;
            FillPhaseList();
            loading = false;
            disciplineFilter = null;
            PaintScope();
            PaintFilterIcons();
            SetStatus("Filters cleared, every phase, all families in project.");
            RequestRead();
        }

        // ---------------- scope and phase

        private void FillPhaseList()
        {
            var list = E<ListBox>("PhaseList");
            list.Items.Clear();
            list.Items.Add(FvGrid.Styled(new ListBoxItem { Content = "(every phase)", Tag = 0L }, "ThemedListItem"));
            foreach (FvPhase entry in phases) list.Items.Add(FvGrid.Styled(new ListBoxItem { Content = entry.Name, Tag = entry.Id }, "ThemedListItem"));
            bool was = loading;
            loading = true;
            list.SelectedIndex = 0;
            loading = was;
            phaseId = 0;
            LabelPhase();
            PaintFilterIcons();
        }

        private void PaintFilterIcons()
        {
            foreach (var pair in new[] { Tuple.Create("CatGlyph", catSelected != null) })
            {
                var glyph = E<Path>(pair.Item1);
                if (glyph != null) glyph.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, pair.Item2 ? "AccentOrange" : "FgMuted");
            }
        }

        private void LabelPhase()
        {
            var toggle = E<FrameworkElement>("PhaseToggle");
            string name = PhaseName();
            if (toggle == null) return;
            toggle.ToolTip = "Phase - " + (name.Length > 0 ? name : "every phase") + "\nClick to count one phase only";
            var chip = toggle as ContentControl;
            if (chip == null) return;
            chip.Content = "Phase: " + (name.Length > 0 ? name : "every phase");
            // orange while a phase narrows the count
            if (phaseId != 0) chip.SetResourceReference(Control.ForegroundProperty, "AccentOrange");
            else chip.ClearValue(Control.ForegroundProperty);
        }

        private void OnPhaseChanged()
        {
            var item = E<ListBox>("PhaseList").SelectedItem as ListBoxItem;
            if (item == null || loading) return;
            long value = Convert.ToInt64(item.Tag);
            if (value == phaseId) return;
            phaseId = value;
            Settings["default_phase"] = value == 0 ? "" : Convert.ToString(item.Content);
            LabelPhase();
            PaintFilterIcons();
            PaintScope();
            E<Popup>("PhasePopup").IsOpen = false;
            RequestRead();
        }

        private void OnSearchToggle()
        {
            bool open = E<ToggleButton>("SearchToggle").IsChecked == true;
            TextBox search = GlobalSearchBox;
            search.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (open) search.Focus();
            else if (!string.IsNullOrEmpty(search.Text)) search.Text = "";
        }

        // ---------------- the grid

        private void OnGridClick(object sender, MouseButtonEventArgs args)
        {
            try
            {
                var source = args.OriginalSource as DependencyObject;
                if (FvUi.Ancestor(source, null, "place") != null)
                {
                    FvRow row = RowUnder(source);
                    if (row != null && CanPlace(row))
                    {
                        args.Handled = true;
                        PlaceRow(row);
                    }
                    return;
                }
                FvRow under = RowUnder(source);
                // a heading opens and shuts wherever it is clicked; with Shift, a category opens with every family and type in it
                if (under != null && under.IsHeading)
                {
                    args.Handled = true;
                    if (under.Kind == FvModel.CategoryRow && (Keyboard.Modifiers & ModifierKeys.Shift) != 0) OpenWholeCategory(under, true);
                    else ToggleHeading(under);
                    Rebuild();
                    return;
                }
                // the picture opens the family's details
                if (under != null && FvUi.Ancestor(source, null, "image", null, 3) != null && (under.Kind == FvModel.FamilyRow || under.Kind == FvModel.TypeRow))
                {
                    args.Handled = true;
                    OpenDetails(under);
                    return;
                }
                if (FvUi.Ancestor(source, null, "chevron") == null) return;
                FvRow target = under;
                if (target == null || !ToggleOpen(target)) return;
                args.Handled = true;
                Rebuild();
            }
            catch (Exception error)
            {
                FvCore.Log("grid click failed:\n" + error);
            }
        }

        private bool ToggleOpen(FvRow row)
        {
            foldUndo = null;   // opened or shut by hand: Expand all and Collapse all start afresh
            if (row.IsHeading) return ToggleHeading(row);
            if (row.Kind == FvModel.FamilyRow)
            {
                row.Open = !row.Open;
                foreach (FvRow parent in families)
                    if (parent.FamilyId == row.FamilyId && parent.FamilyName == row.FamilyName && parent.CategoryId == row.CategoryId) parent.Open = row.Open;
                return true;
            }
            if (row.Kind == FvModel.GroupRow)
            {
                row.Open = !row.Open;
                return true;
            }
            if (row.Kind == FvModel.TypeRow && row.Loaded && row.Instances.Count > 0)
            {
                row.Open = !row.Open;
                return true;
            }
            return false;
        }

        private void OnGridDoubleClick(object sender, MouseButtonEventArgs args)
        {
            try
            {
                var source = args.OriginalSource as DependencyObject;
                FvRow row = RowUnder(source);
                if (row == null) return;
                FvColumn column = ColumnUnder(source);
                if (column != null && CanEdit(row, column))
                {
                    if (column.Key == FvModel.WorksetKey) BeginWorksetEdit(row, column, source);
                    else BeginEdit(row, column, source);
                    args.Handled = true;
                    return;
                }
                if (ToggleOpen(row)) Rebuild();
            }
            catch (Exception error)
            {
                FvCore.Log("double click failed:\n" + error);
            }
        }

        private FvColumn ColumnUnder(DependencyObject source)
        {
            var cell = FvUi.Ancestor(source, typeof(DataGridCell), null) as DataGridCell;
            if (cell == null || cell.Column == null) return null;
            int index = cell.Column.DisplayIndex;
            return columns.FirstOrDefault(c => c.Column != null && c.Column.DisplayIndex == index);
        }
    }
}
