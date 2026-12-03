using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.ViewTemplateManager;

using Binding = System.Windows.Data.Binding;
using Border = System.Windows.Controls.Border;
using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;
using Panel = System.Windows.Controls.Panel;
using Visibility = System.Windows.Visibility;
using View = Autodesk.Revit.DB.View;
using Document = Autodesk.Revit.DB.Document;

namespace RevoBIM.UI.ViewTemplateManager
{
    /// <summary>
    /// The View Template Manager window (port of vtm_window.py). Every view template as a row; the grid is built from
    /// the model at run time, each column a template column bound to the row with a converter and the column key.
    /// Editing is an overlay over a read-only grid; typing, dropdown picks and paste all stage through
    /// VtmCore.StageText. Modeless: every model read and write after the first goes out as a VtmRunner job.
    /// </summary>
    public sealed partial class VtmWindow
    {
        private const int KeywordDebounceMs = 220;
        private const double NameFloor = 160.0;
        private const double NameCeiling = 640.0;
        private const double NameCellPad = 20.0;
        private const double NameHeadPad = 32.0;

        /// <summary>The one live window, so a second launch brings it back rather than opening another.</summary>
        public static VtmWindow Current;
        private static bool hooked;

        private readonly UIApplication uiapp;
        private readonly Document doc;
        public readonly Window Win;
        public WindowDrawer Drawer;
        private readonly VtmChrome chrome;
        private readonly VtmRunner runner;

        public string Mode = VtmCore.ModeValues;
        public VtmModel Model;
        private List<TemplateRow> rowsShown = new List<TemplateRow>();
        private Dictionary<DataGridColumn, string> columnKeys = new Dictionary<DataGridColumn, string>();
        private readonly Dictionary<string, List<string>> visible = new Dictionary<string, List<string>>
        {
            { VtmCore.ModeValues, new List<string>() }, { VtmCore.ModeControlled, new List<string>() },
        };
        private List<string> order = new List<string>();
        private Dictionary<string, double> widths = new Dictionary<string, double>();
        private EditState editing;
        private FrameworkElement editor;
        private bool suspend;
        private string sortKey;
        private bool sortDescending;
        /// <summary>Excel-style tick filters, per mode: the two modes show different values in the same column.</summary>
        private Dictionary<string, Dictionary<string, HashSet<string>>> filters = NewModeStore<HashSet<string>>();
        private string filterKey;
        private List<string> filterValues = new List<string>();
        private Dictionary<string, bool> filterState = new Dictionary<string, bool>();
        /// <summary>The keyword box in each heading, per mode.</summary>
        public Dictionary<string, Dictionary<string, string>> Keywords = NewModeStore<string>();
        public bool ShowInclude = true;
        public HashSet<string> CopyMarks = new HashSet<string>();
        private HashSet<long> highlight = new HashSet<long>();
        private DataGridCell menuCell;
        private bool firstRead = true;
        public bool Closed;
        private TextBlock probe;
        private bool stale;          // the model has moved on since it was read
        private bool gone;           // the project this window is for has closed
        private string docNote = ""; // Revit is showing another project
        private double[] normalSize;

        private readonly Dictionary<string, string> settings;
        private string themeMode;

        private readonly VtmTextConverter textConv;
        private readonly VtmForegroundConverter fgConv;
        private readonly VtmBackgroundConverter bgConv;
        private readonly VtmToolTipConverter tipConv;
        private readonly VtmKeywordConverter keywordConv;
        private readonly VtmEditButtonConverter editButtonConv = new VtmEditButtonConverter();
        private readonly Style editButtonStyle;
        private readonly Style headerSearchStyle;
        private readonly Dictionary<string, Style> headerStyles;

        private readonly DataGrid grid;
        private readonly Canvas editorLayer;
        private readonly TextBox search;
        private readonly ComboBox typeCombo;
        private readonly ToggleButton unusedToggle;
        private readonly Button resetFiltersButton;
        private readonly ToggleButton valuesToggle;
        private readonly ToggleButton controlledToggle;
        private readonly Button columnsButton;
        private readonly Popup columnsPopup;
        private readonly StackPanel columnList;
        private readonly TextBox columnSearch;
        private readonly Button refreshButton;
        private readonly TextBlock status;
        private readonly Button applyButton;
        private readonly Button revertButton;
        private readonly Button deleteSelected;
        private readonly Button deleteUnused;
        private readonly Button includeButton;
        private readonly Button excludeButton;
        private readonly TextBlock includeHint;
        private readonly ToggleButton includeToggle;
        private readonly Button menuInclude;
        private readonly Button menuExclude;
        private readonly Button menuViewRange;
        private readonly Button themeButton;
        private readonly TextBlock themeLabel;
        private readonly Popup cellMenu;
        private readonly Popup filterPopup;
        private readonly TextBlock filterColumnName;
        private readonly TextBox filterSearch;
        private readonly StackPanel filterList;
        private readonly TextBlock filterCount;
        private readonly Border headerBar;
        private readonly DispatcherTimer keywordTimer;

        private sealed class EditState
        {
            public TemplateRow Row;
            public string Key;
            public DataGridCell Cell;
        }

        private static Dictionary<string, Dictionary<string, T>> NewModeStore<T>()
        {
            return new Dictionary<string, Dictionary<string, T>>
            {
                { VtmCore.ModeValues, new Dictionary<string, T>() }, { VtmCore.ModeControlled, new Dictionary<string, T>() },
            };
        }

        public static string MarkKey(long id, string key)
        {
            return id + "|" + key;
        }

        public VtmWindow(UIApplication uiapp, Document doc)
        {
            this.uiapp = uiapp;
            this.doc = doc;

            // remembered settings, and the palette before anything is drawn
            settings = VtmSettings.Load();
            string stored;
            themeMode = VtmTheme.NormaliseMode(settings.TryGetValue("theme", out stored) ? stored : null);
            string palette = VtmTheme.Resolve(themeMode);

            Win = VtmUi.LoadWindow("ViewTemplateManager.xaml", palette);
            RevoChrome.OwnToRevit(Win, uiapp);
            RestoreSize();

            textConv = new VtmTextConverter(this);
            fgConv = new VtmForegroundConverter(this);
            bgConv = new VtmBackgroundConverter(this);
            tipConv = new VtmToolTipConverter(this);
            keywordConv = new VtmKeywordConverter(this);
            editButtonStyle = TryResource("BtnCell");
            headerSearchStyle = TryResource("HeaderSearch");
            headerStyles = MakeHeaderStyles();

            grid = F<DataGrid>("TemplateGrid");
            editorLayer = F<Canvas>("EditorLayer");
            search = F<TextBox>("SearchBox");
            typeCombo = F<ComboBox>("TypeCombo");
            unusedToggle = F<ToggleButton>("UnusedToggle");
            resetFiltersButton = F<Button>("ResetFiltersButton");
            valuesToggle = F<ToggleButton>("ValuesToggle");
            controlledToggle = F<ToggleButton>("ControlledToggle");
            columnsButton = F<Button>("ColumnsButton");
            columnsPopup = F<Popup>("ColumnsPopup");
            columnList = F<StackPanel>("ColumnList");
            columnSearch = F<TextBox>("ColumnSearch");
            refreshButton = F<Button>("RefreshButton");
            status = F<TextBlock>("StatusText");
            applyButton = F<Button>("ApplyButton");
            revertButton = F<Button>("RevertButton");
            deleteSelected = F<Button>("DeleteSelectedButton");
            deleteUnused = F<Button>("DeleteUnusedButton");
            includeButton = F<Button>("IncludeButton");
            excludeButton = F<Button>("ExcludeButton");
            includeHint = F<TextBlock>("IncludeHint");
            includeToggle = F<ToggleButton>("IncludeColoursToggle");
            menuInclude = F<Button>("MenuInclude");
            menuExclude = F<Button>("MenuExclude");
            menuViewRange = F<Button>("MenuViewRange");
            themeButton = F<Button>("ThemeButton");
            themeLabel = F<TextBlock>("ThemeLabel");
            cellMenu = F<Popup>("CellMenu");
            filterPopup = F<Popup>("FilterPopup");
            filterColumnName = F<TextBlock>("FilterColumnName");
            filterSearch = F<TextBox>("FilterSearch");
            filterList = F<StackPanel>("FilterList");
            filterCount = F<TextBlock>("FilterCount");
            headerBar = F<Border>("HeaderBar");

            var gripLayer = F<Grid>("GripLayer");
            chrome = new VtmChrome(Win, gripLayer, F<Border>("WindowShell"));
            var shrink = F<Button>("ShrinkButton");
            Drawer = VtmUi.MakeDrawer(Win, headerBar, shrink, gripLayer);
            // nothing left open over a window about to slide away (runs before the drawer's own Click)
            shrink.PreviewMouseLeftButtonDown += (s, a) => Safe(() =>
            {
                if (!Drawer.Parked && !Drawer.Sliding) BeforeShrink();
            });

            runner = new VtmRunner { OnBusy = SetBusy, OnError = JobError };
            keywordTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(KeywordDebounceMs) };
            keywordTimer.Tick += (s, a) => Safe(OnKeywordTick);
            F<TextBlock>("ProjectText").Text = DocTitle(doc);
            F<TextBlock>("VersionText").Text = "v" + VtmCore.Version;

            var icon = F<Image>("IconImage");
            ThemedWindow.LoadIcon(icon, VtmUi.IconResource);
            try
            {
                if (icon != null && icon.Source != null) Win.Icon = icon.Source;
            }
            catch (Exception)
            {
            }
            // three slow clicks on the logo open the RevoBIM Arcade
            EggHook.Attach(Win, () => VtmTheme.Current, icon);
            ShowThemeState(palette);

            // header
            F<Button>("CloseButton").Click += (s, a) => Safe(OnClose);
            F<Button>("FullScreenButton").Click += (s, a) => Safe(() =>
            {
                if (Drawer.Parked)
                {
                    Drawer.Expand();
                    return;
                }
                chrome.Toggle();
            });
            themeButton.Click += (s, a) => Safe(OnTheme);
            headerBar.MouseLeftButtonDown += (s, a) => Safe(() => OnHeaderDown(a));
            Win.Activated += (s, a) => Safe(OnActivated);
            Win.Closed += (s, a) => Safe(OnClosed);
            Win.SizeChanged += (s, a) => RememberNormalSize();

            // tool bar
            search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => Safe(OnFilterChanged));
            typeCombo.SelectionChanged += (s, a) => Safe(OnFilterChanged);
            unusedToggle.Checked += (s, a) => Safe(OnFilterChanged);
            unusedToggle.Unchecked += (s, a) => Safe(OnFilterChanged);
            resetFiltersButton.Click += (s, a) => Safe(OnResetFilters);
            valuesToggle.Checked += (s, a) => Safe(() => OnModeToggle(valuesToggle, controlledToggle, VtmCore.ModeValues));
            controlledToggle.Checked += (s, a) => Safe(() => OnModeToggle(controlledToggle, valuesToggle, VtmCore.ModeControlled));
            valuesToggle.Unchecked += (s, a) => Safe(() => OnModeGuard(valuesToggle));
            controlledToggle.Unchecked += (s, a) => Safe(() => OnModeGuard(controlledToggle));
            columnsButton.Click += (s, a) => Safe(OnColumns);
            columnsPopup.Closed += (s, a) => Safe(OnColumnsClosed);
            columnSearch.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => Safe(BuildColumnList));
            F<Button>("ColumnsAll").Click += (s, a) => Safe(OnColumnsAll);
            F<Button>("ColumnsNone").Click += (s, a) => Safe(() => SetColumns(new List<string>()));
            F<Button>("ColumnsCore").Click += (s, a) => Safe(() => SetColumns(DefaultColumns(Mode)));
            F<Button>("ColumnsUsed").Click += (s, a) => Safe(OnColumnsUsed);
            F<Button>("ColumnsResetOrder").Click += (s, a) => Safe(OnColumnsResetOrder);
            refreshButton.Click += (s, a) => Safe(OnRefresh);

            // footer
            applyButton.Click += (s, a) => Safe(OnApply);
            revertButton.Click += (s, a) => Safe(OnRevert);
            deleteSelected.Click += (s, a) => Safe(() =>
            {
                CloseEditor(true);
                ConfirmDelete(SelectedRows(), "selected");
            });
            deleteUnused.Click += (s, a) => Safe(() =>
            {
                CloseEditor(true);
                ConfirmDelete(Model.Rows.Where(r => r.Unused).ToList(), "unused");
            });

            // one column's sort and filter
            F<Button>("SortAscButton").Click += (s, a) => Safe(() => SetSort(filterKey, false));
            F<Button>("SortDescButton").Click += (s, a) => Safe(() => SetSort(filterKey, true));
            F<Button>("SortClearButton").Click += (s, a) => Safe(() => SetSort(null, false));
            F<Button>("FilterAll").Click += (s, a) => Safe(() => SetAllTicks(true));
            F<Button>("FilterNone").Click += (s, a) => Safe(() => SetAllTicks(false));
            F<Button>("FilterClear").Click += (s, a) => Safe(OnFilterClear);
            F<Button>("FilterApply").Click += (s, a) => Safe(OnFilterApply);
            var filterSearchLater = new RevoBIM.Helpers.TypingDelay(() => Safe(BuildFilterList));
            filterSearch.TextChanged += (s, a) => Safe(() =>
            {
                if (!suspend) filterSearchLater.Poke();
            });

            // right-click menu on a cell
            F<Button>("MenuCopy").Click += (s, a) => Safe(() =>
            {
                cellMenu.IsOpen = false;
                CopySelection();
            });
            F<Button>("MenuPaste").Click += (s, a) => Safe(() =>
            {
                cellMenu.IsOpen = false;
                PasteSelection();
            });
            F<Button>("MenuEdit").Click += (s, a) => Safe(() =>
            {
                cellMenu.IsOpen = false;
                if (menuCell != null) BeginEdit(menuCell);
            });
            F<Button>("MenuRevert").Click += (s, a) => Safe(() =>
            {
                cellMenu.IsOpen = false;
                RevertSelection();
            });
            F<Button>("MenuClearMarks").Click += (s, a) => Safe(() =>
            {
                cellMenu.IsOpen = false;
                ClearCopyMarks();
            });
            menuInclude.Click += (s, a) => Safe(() => OnInclude(true));
            menuExclude.Click += (s, a) => Safe(() => OnInclude(false));
            menuViewRange.Click += (s, a) => Safe(OnMenuViewRange);

            // include / exclude, and the colours that show it
            includeButton.Click += (s, a) => Safe(() => OnInclude(true));
            excludeButton.Click += (s, a) => Safe(() => OnInclude(false));
            ShowInclude = VtmSettings.Flag(settings, "include_colours");
            includeToggle.IsChecked = ShowInclude;
            includeToggle.Checked += (s, a) => Safe(OnIncludeColours);
            includeToggle.Unchecked += (s, a) => Safe(OnIncludeColours);

            // buttons inside the grid (the heading chevron, the View Range Edit button) are caught as routed clicks
            grid.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, a) => Safe(() => OnGridClick(a))));
            grid.MouseDoubleClick += (s, a) => Safe(() => OnDoubleClick(a));
            grid.PreviewMouseLeftButtonDown += (s, a) => Safe(() => OnGridPress(a));
            grid.MouseRightButtonUp += (s, a) => Safe(() => OnRightClick(a));
            grid.SelectedCellsChanged += (s, a) => Safe(OnSelectionChanged);
            grid.LoadingRow += (s, a) => Safe(() => TagRow(a.Row, a.Row.Item));
            grid.ColumnHeaderDragStarted += (s, a) => Safe(OnHeaderDragStarted);
            grid.ColumnHeaderDragCompleted += (s, a) => Safe(() => RevoChrome.Later(Win, Refreeze));
            grid.ColumnReordered += (s, a) => Safe(OnColumnReordered);
            grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, a) => Safe(() =>
            {
                if (editing != null) CloseEditor(true);
            })));
            // the keyword boxes live inside the heading templates; their typing is caught as it bubbles through the grid
            grid.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, a) => Safe(() => OnHeaderText(a))));
            // only a local null stops a TextBox opening the white system menu from the keyboard
            grid.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((s, a) =>
            {
                var box = a.NewFocus as TextBox;
                if (box != null && VtmUi.FindAncestor<DataGridColumnHeader>(box) != null) box.ContextMenu = null;
            }));
            editorLayer.MouseLeftButtonDown += (s, a) => Safe(() =>
            {
                if (!IsInEditor(a.OriginalSource as DependencyObject)) CloseEditor(true);
            });
            Win.PreviewKeyDown += (s, a) => Safe(() => OnKey(a));

            // The first read is made while the command is still running, so it may touch the model directly.
            DateTime t0 = DateTime.Now;
            VtmModel first = VtmRevit.ReadModel(doc);
            LogRead(first, t0);
            TakeModel(first);
        }

        private T F<T>(string name) where T : class
        {
            return Win.FindName(name) as T;
        }

        private Style TryResource(string key)
        {
            try
            {
                return Win.FindResource(key) as Style;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void LogRead(VtmModel model, DateTime t0)
        {
            int plans = model.Rows.Count(r => r.ViewRange != null);
            VtmSettings.Log("read: " + model.Rows.Count + " templates (" + model.Rows.Count(r => r.Unused) + " unused, " + plans +
                            " with a view range), " + model.Columns.Count + " columns, " + model.ViewTypes.Count + " view types, " +
                            (int)(DateTime.Now - t0).TotalMilliseconds + " ms" +
                            (model.Warnings.Count > 0 ? "; " + string.Join(" ", model.Warnings) : ""));
        }

        /// <summary>Handlers fail loudly with a readable report rather than silently.</summary>
        private void Safe(Action action)
        {
            try
            {
                action();
            }
            catch (Exception err)
            {
                VtmSettings.Log("error: " + err);
                try
                {
                    Report("Something went wrong", "The tool hit an error.", err.ToString());
                }
                catch (Exception)
                {
                }
            }
        }

        // ---------------------------------------------------------------- show

        public void Show()
        {
            Win.Show();
        }

        /// <summary>A second launch while open: show this window rather than another.</summary>
        public void BringBack()
        {
            if (Drawer.Parked) Drawer.Expand();
            try
            {
                Win.Activate();
            }
            catch (Exception)
            {
            }
            CheckDocument();
        }

        /// <summary>
        /// Another tool (View Manager) handed over templates: every filter off, those rows selected and scrolled to,
        /// so the next click acts on them. Runs once the window has laid out.
        /// </summary>
        public void FocusTemplates(ICollection<long> ids, string from)
        {
            if (ids == null || ids.Count == 0) return;
            Win.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (Model == null) return;
                    OnResetFilters();
                    grid.SelectedCells.Clear();
                    TemplateRow first = null;
                    int found = 0;
                    foreach (TemplateRow row in rowsShown)
                    {
                        if (!ids.Contains(row.IdValue)) continue;
                        foreach (DataGridColumn column in grid.Columns) grid.SelectedCells.Add(new DataGridCellInfo(row, column));
                        if (first == null) first = row;
                        found++;
                    }
                    if (first != null) grid.ScrollIntoView(first);
                    OnSelectionChanged();
                    VtmSettings.Log("focus: from " + from + ", " + ids.Count + " template id(s) asked for, " + found + " found");
                }
                catch (Exception err)
                {
                    VtmSettings.Log("focus: failed: " + err.Message);
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        public static string DocTitle(Document d)
        {
            try
            {
                return d.Title;
            }
            catch (Exception)
            {
                return "";
            }
        }

        public bool SameDocument(Document other)
        {
            try
            {
                return doc.Equals(other);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>A report or confirm dialog. A dialog centred on a parked bar would open half off the screen.</summary>
        public bool Report(string title, string message, string detail, string okText = "OK", string cancelText = null)
        {
            if (Drawer.Parked) Drawer.Expand(true);
            return new VtmReportWindow(Win, Drawer, title, message, detail, okText, cancelText).Show();
        }

        private void RestoreSize()
        {
            int width = VtmSettings.AsInt(settings, "width", 1420);
            int height = VtmSettings.AsInt(settings, "height", 820);
            try
            {
                Rect area = SystemParameters.WorkArea;
                width = Math.Min(width, (int)area.Width);
                height = Math.Min(height, (int)area.Height);
            }
            catch (Exception)
            {
            }
            Win.Width = Math.Max(width, (int)Win.MinWidth);
            Win.Height = Math.Max(height, (int)Win.MinHeight);
            normalSize = new[] { Win.Width, Win.Height };
        }

        /// <summary>The window's real size, kept while it is neither parked, sliding nor full screen.</summary>
        private void RememberNormalSize()
        {
            try
            {
                if (Drawer == null || Drawer.Parked || Drawer.Sliding || chrome == null || chrome.Full) return;
                if (Win.ActualWidth > 0 && Win.ActualHeight > 0) normalSize = new[] { Win.ActualWidth, Win.ActualHeight };
            }
            catch (Exception)
            {
            }
        }

        // ---------------------------------------------------------------- theme

        private void ShowThemeState(string palette)
        {
            themeLabel.Text = VtmTheme.ModeLabel(themeMode);
            string tip;
            if (themeMode == VtmTheme.Follow)
                tip = "Theme: Auto - following Revit's canvas (" + (palette == VtmTheme.Light ? "Light" : "Dark") + "). Click for Dark.";
            else if (themeMode == VtmTheme.Dark) tip = "Theme: Dark. Click for Light.";
            else tip = "Theme: Light. Click for Auto, which follows Revit's canvas.";
            themeButton.ToolTip = tip;
        }

        /// <summary>Swap the palette live. DynamicResources re-resolve; the converters' cells are refreshed.</summary>
        private void UsePalette(string palette)
        {
            string before = VtmTheme.Current;
            VtmTheme.Apply(Win, palette);
            ShowThemeState(palette);
            if (before != VtmTheme.Current) RefreshRealised();
        }

        private void OnTheme()
        {
            themeMode = VtmTheme.NextMode(themeMode);
            VtmSettings.Log("theme -> " + themeMode);
            UsePalette(VtmTheme.Resolve(themeMode));
            SaveSettings();
        }

        private void OnActivated()
        {
            // Auto follows Revit: catch up when the window comes back to the front
            if (themeMode == VtmTheme.Follow)
            {
                string palette = VtmTheme.Resolve(themeMode);
                if (palette != VtmTheme.Current) UsePalette(palette);
            }
            CheckDocument();
        }

        /// <summary>Revit may close this window's project, or show another one, while the window is open. Say so.</summary>
        private void CheckDocument()
        {
            bool valid;
            try
            {
                valid = doc.IsValidObject;
            }
            catch (Exception)
            {
                return;   // a failed read proves nothing - change nothing
            }
            if (!valid)
            {
                if (!gone)
                {
                    gone = true;
                    VtmSettings.Log("document: the window's project has closed");
                    UpdateStatus();
                }
                return;
            }
            string note = "";
            try
            {
                Document active = uiapp.ActiveUIDocument.Document;
                if (!SameDocument(active)) note = "This window is for " + DocTitle(doc) + "; Revit is showing " + DocTitle(active) + ".";
            }
            catch (Exception)
            {
                note = "";
            }
            if (note != docNote)
            {
                docNote = note;
                UpdateStatus();
            }
        }

        /// <summary>From DocumentChanged: never read the model here - just raise the flag the Refresh button shows.</summary>
        private void NoteModelChanged(DocumentChangedEventArgs args)
        {
            if (Closed || runner.Busy || stale) return;
            try
            {
                if (!args.GetDocument().Equals(doc)) return;
            }
            catch (Exception)
            {
                return;
            }
            if (!VtmRevit.ModelChangeMatters(args, Model)) return;
            stale = true;
            VtmSettings.Log("document: the model changed - Refresh offered");
            UpdateStatus();
        }

        public static void HookDocumentChanged(UIApplication app)
        {
            if (hooked) return;
            try
            {
                app.Application.DocumentChanged += (s, a) =>
                {
                    VtmWindow live = Current;
                    if (live == null || live.Closed) return;
                    try
                    {
                        live.NoteModelChanged(a);
                    }
                    catch (Exception)
                    {
                    }
                };
                hooked = true;
            }
            catch (Exception)
            {
            }
        }

        // ---------------------------------------------------------------- chrome

        private void BeforeShrink()
        {
            CloseEditor(true);
            foreach (Popup popup in PopupsOpen()) popup.IsOpen = false;
            chrome.Leave();
        }

        private void OnHeaderDown(MouseButtonEventArgs args)
        {
            if (Drawer.Sliding) return;
            if (args.ClickCount == 2)
            {
                if (!Drawer.OnHeaderDoubleClick()) chrome.Toggle();
                args.Handled = true;
                return;
            }
            try
            {
                if (!Drawer.Parked) chrome.Forget();
                if (Drawer.CanDrag()) Win.DragMove();
            }
            catch (Exception)
            {
            }
        }

        // ---------------------------------------------------------------- read

        /// <summary>Read the model again - as a Revit job, since this window lives outside any command.</summary>
        private void RequestRead(string message)
        {
            Submit(new VtmRunner.Job("read", app =>
            {
                if (!doc.IsValidObject) return null;
                DateTime t0 = DateTime.Now;
                VtmModel model = VtmRevit.ReadModel(doc);
                LogRead(model, t0);
                return model;
            }, (result, error) =>
            {
                if (error != null)
                {
                    JobFailed("Refresh", error);
                    return;
                }
                var model = result as VtmModel;
                if (model == null)
                {
                    ProjectClosed();
                    return;
                }
                TakeModel(model);
                if (message != null) status.Text = message;
            }));
        }

        private bool Submit(VtmRunner.Job job)
        {
            CloseEditor(true);
            CheckDocument();
            if (gone)
            {
                UpdateStatus();
                return false;
            }
            if (runner.Submit(job)) return true;
            status.Text = runner.Busy ? "Still waiting for Revit to finish the last request." : "Revit would not take the request - try again in a moment.";
            return false;
        }

        /// <summary>Something failed after Revit had done its part - showing the result. Say so.</summary>
        private void JobError(string name, string detail)
        {
            UpdateStatus();
            RevoChrome.Later(Win, () => Report("Could not show the result",
                "Revit finished '" + name + "', but the table could not be updated. Refresh to read the model again.", detail));
        }

        private void ProjectClosed()
        {
            gone = true;
            UpdateStatus();
        }

        private void JobFailed(string what, string error)
        {
            if (error == VtmRunner.NotRun)
            {
                UpdateStatus();
                status.Text = error;
                return;
            }
            RevoChrome.Later(Win, () => Report(what + " did not finish", "Revit raised an error. Nothing was left half done.", error));
        }

        /// <summary>While Revit works on a request the body is greyed - the header stays live.</summary>
        private void SetBusy(bool busy)
        {
            var parent = headerBar.Parent as Panel;
            if (parent != null)
            {
                foreach (UIElement child in parent.Children)
                {
                    if (ReferenceEquals(child, headerBar)) continue;
                    try
                    {
                        child.IsEnabled = !busy;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            if (busy) status.Text = "Working in Revit...";
        }

        /// <summary>Show a model that has just been read.</summary>
        private void TakeModel(VtmModel model)
        {
            CloseEditor(false);
            CopyMarks = new HashSet<string>();
            Model = model;
            stale = false;
            Dictionary<string, string> labels = ColumnLabels();

            if (firstRead)
            {
                // the remembered layout, mapped onto this model's columns
                Dictionary<string, string> mapping = VtmSettings.TokenMap(labels);
                List<string> saved = VtmSettings.TokensToKeys(VtmSettings.DecodeList(Setting("column_order")), mapping);
                order = VtmSettings.MergeOrder(saved, Model.Order);
                visible[VtmCore.ModeValues] = VtmSettings.TokensToKeys(VtmSettings.DecodeList(Setting("visible_values")), mapping);
                visible[VtmCore.ModeControlled] = VtmSettings.TokensToKeys(VtmSettings.DecodeList(Setting("visible_controlled")), mapping);
                widths = VtmSettings.DecodeWidths(Setting("column_widths"), mapping);
                firstRead = false;
            }
            else order = VtmSettings.MergeOrder(order, Model.Order);

            foreach (string mode in new[] { VtmCore.ModeValues, VtmCore.ModeControlled })
            {
                foreach (string key in filters[mode].Keys.ToList())
                    if (!Model.Columns.ContainsKey(key)) filters[mode].Remove(key);
                foreach (string key in Keywords[mode].Keys.ToList())
                    if (!Model.Columns.ContainsKey(key)) Keywords[mode].Remove(key);
                List<string> keep = visible[mode].Where(Model.Columns.ContainsKey).ToList();
                if (!keep.Any(k => !VtmCore.IsFixed(k))) keep = DefaultColumns(mode);
                foreach (string key in VtmCore.FixedKeys)
                    if (!keep.Contains(key)) keep.Add(key);
                visible[mode] = keep;
            }

            FillTypeCombo();
            BuildColumns();
            ApplyFilter();
            BuildColumnList();
        }

        private string Setting(string key)
        {
            string value;
            return settings.TryGetValue(key, out value) ? value : "";
        }

        private Dictionary<string, string> ColumnLabels()
        {
            return Model.Columns.ToDictionary(e => e.Key, e => e.Value.Label ?? "");
        }

        private List<string> DefaultColumns(string mode)
        {
            var keys = new List<string>();
            foreach (string key in Model.Order)
            {
                ColumnDef column = Model.Columns[key];
                if (VtmCore.IsFixed(key))
                {
                    keys.Add(key);
                    continue;
                }
                if (mode == VtmCore.ModeValues)
                {
                    if (column.Core && column.Kind != VtmCore.KindFlagOnly) keys.Add(key);
                }
                else if (column.Controllable > 0) keys.Add(key);
            }
            return keys;
        }

        private void FillTypeCombo()
        {
            suspend = true;
            try
            {
                string keep = null;
                if (typeCombo.SelectedIndex > 0) keep = typeCombo.SelectedItem as string;
                typeCombo.Items.Clear();
                typeCombo.Items.Add("All view types");
                foreach (string name in Model.ViewTypes) typeCombo.Items.Add(name);
                int index = 0;
                if (keep != null && Model.ViewTypes.Contains(keep)) index = Model.ViewTypes.IndexOf(keep) + 1;
                typeCombo.SelectedIndex = index;
            }
            finally
            {
                suspend = false;
            }
        }

        // ---------------------------------------------------------------- grid

        /// <summary>One header style per state, each a GridHeader with a Tag the template's triggers act on.</summary>
        private Dictionary<string, Style> MakeHeaderStyles()
        {
            var styles = new Dictionary<string, Style>();
            Style baseStyle = TryResource("GridHeader");
            if (baseStyle == null) return styles;
            foreach (string tag in new[] { "f", "s", "fs" })
            {
                try
                {
                    var style = new Style(typeof(DataGridColumnHeader), baseStyle);
                    style.Setters.Add(new Setter(FrameworkElement.TagProperty, tag));
                    styles[tag] = style;
                }
                catch (Exception)
                {
                }
            }
            return styles;
        }

        /// <summary>A heading is its name over a keyword box; the box's text comes one-way from Keywords, so a rebuilt heading refills itself.</summary>
        private DataTemplate MakeHeaderTemplate(string key)
        {
            var panel = new FrameworkElementFactory(typeof(StackPanel));
            var label = new FrameworkElementFactory(typeof(TextBlock));
            label.SetBinding(TextBlock.TextProperty, new Binding("."));
            label.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            panel.AppendChild(label);

            var box = new FrameworkElementFactory(typeof(TextBox));
            if (headerSearchStyle != null) box.SetValue(FrameworkElement.StyleProperty, headerSearchStyle);
            box.SetValue(FrameworkElement.TagProperty, "Search");
            box.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 0));
            box.SetValue(FrameworkElement.ToolTipProperty, "Keywords - every word must appear, in any order");
            box.SetValue(FrameworkElement.ContextMenuProperty, null);
            var words = new Binding(".") { Mode = BindingMode.OneWay, Converter = keywordConv, ConverterParameter = key };
            box.SetBinding(TextBox.TextProperty, words);
            panel.AppendChild(box);

            var template = new DataTemplate { VisualTree = panel };
            template.Seal();
            return template;
        }

        /// <summary>The keyword boxes of the headings that exist right now.</summary>
        private List<TextBox> HeaderBoxes()
        {
            var outList = new List<TextBox>();
            Walk(grid, outList);
            return outList;
        }

        private static void Walk(DependencyObject node, List<TextBox> outList)
        {
            int count;
            try
            {
                count = VisualTreeHelper.GetChildrenCount(node);
            }
            catch (Exception)
            {
                return;
            }
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(node, i);
                var box = child as TextBox;
                if (box != null)
                {
                    if (VtmUi.FindAncestor<DataGridColumnHeader>(box) != null) outList.Add(box);
                    continue;
                }
                Walk(child, outList);
            }
        }

        private void OnHeaderText(TextChangedEventArgs args)
        {
            if (suspend || Model == null) return;
            var box = args.OriginalSource as TextBox;
            if (box == null) return;
            var header = VtmUi.FindAncestor<DataGridColumnHeader>(box);
            if (header == null || header.Column == null) return;
            string key;
            if (!columnKeys.TryGetValue(header.Column, out key)) return;
            string text = box.Text ?? "";
            Dictionary<string, string> words = Keywords[Mode];
            string held;
            if (!words.TryGetValue(key, out held)) held = "";
            // a heading being rebuilt fills its box from the store - not a change
            if (text == held) return;
            if (text.Trim().Length > 0) words[key] = text;
            else words.Remove(key);
            keywordTimer.Stop();
            keywordTimer.Start();
        }

        private void OnKeywordTick()
        {
            keywordTimer.Stop();
            CloseEditor(true);
            ApplyFilter();
        }

        // ---------------------------------------------------------------- widths

        /// <summary>Width of a piece of text in the table's font, in pixels.</summary>
        private double Measure(string text, double size = 12.0, bool bold = false)
        {
            if (probe == null)
            {
                probe = new TextBlock();
                // the window draws in Display mode; a probe outside it would measure a few pixels narrower
                TextOptions.SetTextFormattingMode(probe, TextFormattingMode.Display);
            }
            try
            {
                probe.FontFamily = grid.FontFamily;
            }
            catch (Exception)
            {
            }
            probe.FontSize = size;
            probe.FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal;
            probe.Text = text ?? "";
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return probe.DesiredSize.Width;
        }

        /// <summary>Template Name sized to its longest name - staged renames included - or its heading.</summary>
        private double NameWidth()
        {
            List<double> sizes = Model.Rows.Select(r => Measure(r.Display(VtmCore.KeyName, Mode))).ToList();
            ColumnDef column;
            string heading = Model.Columns.TryGetValue(VtmCore.KeyName, out column) ? column.Label : "Template Name";
            return VtmSettings.FitWidth(sizes, Measure(heading, 11.0, true), NameCellPad, NameHeadPad, NameFloor, NameCeiling);
        }

        private void FitNameColumn()
        {
            foreach (DataGridColumn column in grid.Columns)
            {
                string key;
                if (columnKeys.TryGetValue(column, out key) && key == VtmCore.KeyName)
                {
                    double width = NameWidth();
                    if (Math.Abs(column.ActualWidth - width) > 0.5) column.Width = new DataGridLength(width);
                    return;
                }
            }
        }

        private void RememberWidths()
        {
            foreach (DataGridColumn column in grid.Columns)
            {
                string key;
                if (!columnKeys.TryGetValue(column, out key)) continue;
                double width;
                try
                {
                    width = column.ActualWidth;
                }
                catch (Exception)
                {
                    continue;
                }
                if (width >= 30) widths[key] = Math.Round(width, MidpointRounding.AwayFromZero);
            }
        }

        private void BuildColumns()
        {
            CloseEditor(false);
            if (grid.Columns.Count > 0) RememberWidths();
            grid.Columns.Clear();
            columnKeys = new Dictionary<DataGridColumn, string>();
            var shownSet = new HashSet<string>(visible[Mode]);
            foreach (string key in order)
            {
                if (!shownSet.Contains(key)) continue;
                if (key == VtmCore.KeyViewRange && Mode != VtmCore.ModeValues) continue;   // Include ticks shows its View Range tick instead
                ColumnDef definition;
                if (!Model.Columns.TryGetValue(key, out definition)) continue;
                var column = new DataGridTemplateColumn
                {
                    Header = definition.Label,
                    HeaderTemplate = MakeHeaderTemplate(key),
                    CellTemplate = MakeTemplate(key),
                    CanUserSort = false,
                    CanUserReorder = true,
                    IsReadOnly = true,
                };
                double width;
                if (key == VtmCore.KeyName) width = NameWidth();
                else if (!widths.TryGetValue(key, out width))
                {
                    width = definition.Width;
                    if (!VtmCore.IsFixed(key)) width = Mode == VtmCore.ModeControlled ? 120 : 150;
                }
                column.Width = new DataGridLength(width);
                column.MinWidth = 70;
                grid.Columns.Add(column);
                columnKeys[column] = key;
            }
            Refreeze();
        }

        /// <summary>The shown columns' keys, left to right as they are on screen.</summary>
        private List<string> ShownKeys()
        {
            return grid.Columns.OrderBy(c => c.DisplayIndex).Where(columnKeys.ContainsKey).Select(c => columnKeys[c]).ToList();
        }

        private void Refreeze()
        {
            try
            {
                grid.FrozenColumnCount = VtmSettings.LeadingFrozen(ShownKeys());
            }
            catch (Exception)
            {
            }
        }

        private DataTemplate MakeTemplate(string key)
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(FrameworkElement.TagProperty, "cellroot");
            border.SetBinding(Border.BackgroundProperty, new Binding(".") { Converter = bgConv, ConverterParameter = key });

            // The selection fill sits between the cell's own colour and its text, bound to the cell's IsSelected.
            var layers = new FrameworkElementFactory(typeof(Grid));
            var pick = new FrameworkElementFactory(typeof(Border));
            pick.SetValue(FrameworkElement.TagProperty, "cellpick");
            pick.SetResourceReference(Border.BackgroundProperty, "BrushPick");
            pick.SetBinding(UIElement.VisibilityProperty, new Binding("IsSelected")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridCell), 1),
                Converter = new BooleanToVisibilityConverter(),
            });
            layers.AppendChild(pick);
            border.AppendChild(layers);

            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetValue(FrameworkElement.TagProperty, "celltext");
            text.SetBinding(TextBlock.TextProperty, new Binding(".") { Converter = textConv, ConverterParameter = key });
            text.SetBinding(TextBlock.ForegroundProperty, new Binding(".") { Converter = fgConv, ConverterParameter = key });
            text.SetBinding(FrameworkElement.ToolTipProperty, new Binding(".") { Converter = tipConv, ConverterParameter = key });
            text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            if (key == VtmCore.KeyUsed || key == VtmCore.KeyDefault || (Mode == VtmCore.ModeControlled && !VtmCore.IsFixed(key)))
                text.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);

            if (key == VtmCore.KeyViewRange && Mode == VtmCore.ModeValues)
            {
                // the summary, with an Edit button that opens the View Range window
                var dock = new FrameworkElementFactory(typeof(DockPanel));
                var button = new FrameworkElementFactory(typeof(Button));
                if (editButtonStyle != null) button.SetValue(FrameworkElement.StyleProperty, editButtonStyle);
                button.SetValue(ContentControl.ContentProperty, "Edit...");
                button.SetValue(FrameworkElement.TagProperty, "viewrange");
                button.SetValue(DockPanel.DockProperty, Dock.Right);
                button.SetValue(FrameworkElement.ToolTipProperty, "Edit the view range - of every selected plan template");
                button.SetBinding(UIElement.VisibilityProperty, new Binding(".") { Converter = editButtonConv });
                dock.AppendChild(button);
                dock.AppendChild(text);
                dock.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 6, 0));
                layers.AppendChild(dock);
            }
            else
            {
                text.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 6, 0));
                layers.AppendChild(text);
            }

            var template = new DataTemplate { VisualTree = border };
            template.Seal();
            return template;
        }

        public string TooltipFor(TemplateRow row, string key)
        {
            if (key == VtmCore.KeyUsed)
            {
                if (row.UsedViews == 0 && row.UsedDefaults == 0) return "Not applied to any view and not the default on any view type.";
                var lines = new List<string>();
                if (row.UsedViews > 0)
                {
                    lines.Add("Applied to " + row.UsedViews + " view(s):");
                    lines.AddRange(row.UsedNames.Take(25).Select(n => "  " + n));
                    if (row.UsedViews > row.UsedNames.Count) lines.Add("  ...");
                }
                if (row.UsedDefaults > 0) lines.Add("Default template on " + row.UsedDefaults + " view type(s).");
                return string.Join("\n", lines);
            }
            if (VtmCore.IsFixed(key)) return null;
            ColumnDef definition;
            if (Model == null || !Model.Columns.TryGetValue(key, out definition)) return null;
            var tip = new List<string> { definition.Label };
            if (!string.IsNullOrEmpty(definition.Group)) tip.Add("Group: " + definition.Group);
            string flag = VtmCore.IncludeKey(Model, key);
            bool? state = VtmCore.IncludeState(row, flag);
            if (state == true) tip.Add("Included - views using this template take this value.");
            else if (state == false) tip.Add("Not included - views using this template keep their own.");
            if (flag != null && row.FlagEdits.ContainsKey(flag)) tip.Add("(staged - written on Apply)");
            if (Mode == VtmCore.ModeControlled)
            {
                tip.Add(state == null ? "This template does not offer this setting." : "Double click, or Include / Exclude, to change it.");
                return string.Join("\n", tip);
            }
            Cell cell;
            if (!row.Cells.TryGetValue(key, out cell))
            {
                tip.Add("Not a parameter of this template.");
                return string.Join("\n", tip);
            }
            if (key == VtmCore.KeyViewRange) tip.Add(ViewRangeLines(VtmViewRangeWindow.CurrentRange(row)));
            if (row.EditText.ContainsKey(key)) tip.Add("Was: " + (cell.Text ?? ""));
            if (!cell.Editable) tip.Add("Read only.");
            return string.Join("\n", tip);
        }

        private string ViewRangeLines(ViewRangeData vr)
        {
            var lines = new List<string>();
            if (vr == null) return "";
            foreach (PlaneDef plane in VtmCore.Planes)
            {
                PlaneValue pv;
                if (!vr.TryGetValue(plane.Key, out pv)) continue;
                string member;
                if (Model.LevelSpecial.TryGetValue(pv.Level, out member) && member == "Unlimited") lines.Add(plane.Label + ": Unlimited");
                else lines.Add(plane.Label + ": " + VtmCore.LevelLabel(Model.LevelLabels, pv.Level) + ", " + VtmCore.MmText(pv.Offset) + " mm");
            }
            return string.Join("\n", lines);
        }

        /// <summary>The realised DataGridCells of one realised row.</summary>
        private List<DataGridCell> CellsOf(DependencyObject container)
        {
            var outList = new List<DataGridCell>();
            var presenter = VtmUi.FindDescendant<DataGridCellsPresenter>(container);
            if (presenter == null) return outList;
            for (int i = 0; i < grid.Columns.Count; i++)
            {
                DataGridCell cell = null;
                try
                {
                    cell = presenter.ItemContainerGenerator.ContainerFromIndex(i) as DataGridCell;
                }
                catch (Exception)
                {
                }
                if (cell != null) outList.Add(cell);
            }
            return outList;
        }

        /// <summary>Re-run the converters on every cell on screen. Off-screen rows run them when realised.</summary>
        private void RefreshRealised()
        {
            ItemContainerGenerator generator = grid.ItemContainerGenerator;
            foreach (TemplateRow item in rowsShown)
            {
                DependencyObject container = null;
                try
                {
                    container = generator.ContainerFromItem(item);
                }
                catch (Exception)
                {
                }
                if (container == null) continue;
                foreach (DataGridCell cell in CellsOf(container)) RefreshCell(cell);
            }
        }

        /// <summary>Re-run one cell's bindings; its text and root are found by Tag.</summary>
        private static void RefreshCell(DataGridCell cell)
        {
            if (cell == null) return;
            var textBlock = VtmUi.FindTagged<TextBlock>(cell, "celltext");
            if (textBlock != null)
            {
                foreach (DependencyProperty prop in new[] { TextBlock.TextProperty, TextBlock.ForegroundProperty, FrameworkElement.ToolTipProperty })
                {
                    try
                    {
                        BindingExpression expression = textBlock.GetBindingExpression(prop);
                        if (expression != null) expression.UpdateTarget();
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            var root = VtmUi.FindTagged<Border>(cell, "cellroot");
            if (root != null)
            {
                try
                {
                    BindingExpression expression = root.GetBindingExpression(Border.BackgroundProperty);
                    if (expression != null) expression.UpdateTarget();
                }
                catch (Exception)
                {
                }
            }
        }

        // ---------------------------------------------------------------- filter

        /// <summary>The search box, the view type box and the unused toggle.</summary>
        private bool PassesToolbar(TemplateRow row)
        {
            if (unusedToggle.IsChecked == true && !row.Unused) return false;
            if (typeCombo.SelectedIndex > 0 && row.ViewType != (typeCombo.SelectedItem as string)) return false;
            string needle = (search.Text ?? "").Trim().ToLowerInvariant();
            if (needle.Length > 0)
            {
                string name = (row.Display(VtmCore.KeyName, Mode) ?? "").ToLowerInvariant();
                if (name.IndexOf(needle, StringComparison.Ordinal) < 0 && row.ViewType.ToLowerInvariant().IndexOf(needle, StringComparison.Ordinal) < 0)
                    return false;
            }
            return true;
        }

        /// <summary>Each heading's keyword box and tick list. skipKey leaves one column out, for its own tick list.</summary>
        private bool PassesColumns(TemplateRow row, string skipKey = null)
        {
            foreach (KeyValuePair<string, string> entry in Keywords[Mode])
            {
                if (entry.Key == skipKey) continue;
                if (!VtmCore.KeywordMatch(row.Display(entry.Key, Mode), entry.Value)) return false;
            }
            foreach (KeyValuePair<string, HashSet<string>> entry in filters[Mode])
            {
                if (entry.Key == skipKey) continue;
                if (!entry.Value.Contains(row.Display(entry.Key, Mode) ?? "")) return false;
            }
            return true;
        }

        /// <summary>The columns filtering in this mode, by keyword or by tick.</summary>
        private HashSet<string> FilteredKeys()
        {
            var keys = new HashSet<string>(filters[Mode].Keys);
            foreach (KeyValuePair<string, string> entry in Keywords[Mode])
                if (VtmCore.KeywordWords(entry.Value).Count > 0) keys.Add(entry.Key);
            return keys;
        }

        private bool Passes(TemplateRow row, string skipKey = null)
        {
            return PassesToolbar(row) && PassesColumns(row, skipKey);
        }

        private bool AnyFilter()
        {
            if ((search.Text ?? "").Trim().Length > 0) return true;
            if (typeCombo.SelectedIndex > 0) return true;
            if (unusedToggle.IsChecked == true) return true;
            foreach (string mode in new[] { VtmCore.ModeValues, VtmCore.ModeControlled })
            {
                if (filters[mode].Count > 0) return true;
                if (Keywords[mode].Values.Any(q => VtmCore.KeywordWords(q).Count > 0)) return true;
            }
            return false;
        }

        private void ApplyFilter()
        {
            List<TemplateRow> shown = Model.Rows.Where(r => Passes(r)).ToList();
            if (sortKey != null)
            {
                string key = sortKey;
                if (key == VtmCore.KeyUsed || key == VtmCore.KeyDefault)
                {
                    Func<TemplateRow, int> number = r => key == VtmCore.KeyUsed ? r.UsedViews : r.UsedDefaults;
                    shown = sortDescending ? shown.OrderByDescending(number).ToList() : shown.OrderBy(number).ToList();
                }
                else
                {
                    Func<TemplateRow, string> text = r => (r.Display(key, Mode) ?? "").ToLowerInvariant();
                    shown = sortDescending ? shown.OrderByDescending(text, StringComparer.Ordinal).ToList() : shown.OrderBy(text, StringComparer.Ordinal).ToList();
                }
            }
            rowsShown = shown;
            highlight = new HashSet<long>();
            grid.ItemsSource = null;
            grid.ItemsSource = shown;
            UpdateHeaders();
            UpdateStatus();
        }

        /// <summary>Sort and filter state on the heading: an arrow in the text, and the header style's Tag.</summary>
        private void UpdateHeaders()
        {
            HashSet<string> filtered = FilteredKeys();
            foreach (DataGridColumn column in grid.Columns)
            {
                string key;
                if (!columnKeys.TryGetValue(column, out key)) continue;
                ColumnDef definition;
                string label = Model.Columns.TryGetValue(key, out definition) ? definition.Label : key;
                string tag = "";
                if (filtered.Contains(key)) tag += "f";
                if (sortKey == key)
                {
                    tag += "s";
                    label += sortDescending ? "  ↓" : "  ↑";
                }
                column.Header = label;
                Style style;
                if (tag.Length > 0 && headerStyles.TryGetValue(tag, out style)) column.HeaderStyle = style;
                // a local null would outrank the grid's ColumnHeaderStyle and drop to the stock header: clear it
                else column.ClearValue(DataGridColumn.HeaderStyleProperty);
            }
        }

        public int PendingCount()
        {
            if (Model == null) return 0;
            return Model.Rows.Sum(r => r.Edits.Count + r.FlagEdits.Count);
        }

        private void UpdateStatus()
        {
            if (Model == null) return;
            int total = Model.Rows.Count;
            int unused = Model.Rows.Count(r => r.Unused);
            int pending = PendingCount();
            var parts = new List<string> { total + " templates", unused + " unused", rowsShown.Count + " shown" };
            int filtered = FilteredKeys().Count;
            if (filtered > 0) parts.Add(filtered + " column filter(s)");
            if (pending > 0) parts.Add(pending + " edit(s) waiting for Apply");
            if (gone) parts = new List<string> { "The project this window was opened on has been closed. Close this window." };
            else if (docNote.Length > 0) parts.Add(docNote);
            else if (stale) parts.Add("The model has changed - Refresh to catch up");
            status.Text = string.Join("   ·   ", parts);
            status.ToolTip = null;
            bool writable = !gone;
            applyButton.IsEnabled = writable && pending > 0;
            revertButton.IsEnabled = pending > 0;
            deleteUnused.IsEnabled = writable && unused > 0;
            refreshButton.IsEnabled = writable;
            ShowStale();
            resetFiltersButton.IsEnabled = AnyFilter();
            UpdateIncludeButtons();
        }

        /// <summary>The Refresh button turns orange while the model has moved on.</summary>
        private void ShowStale()
        {
            string wanted = stale ? "BtnOrange" : "BtnBase";
            if (Equals(refreshButton.Tag, wanted)) return;
            try
            {
                refreshButton.Style = (Style)Win.FindResource(wanted);
                refreshButton.Tag = wanted;
                refreshButton.ToolTip = stale ? "The model has changed since this was read - click to read it again." : "Read the model again (F5)";
            }
            catch (Exception)
            {
            }
        }

        private List<TemplateRow> SelectedRows()
        {
            var rows = new List<TemplateRow>();
            try
            {
                foreach (DataGridCellInfo cell in grid.SelectedCells)
                {
                    var row = cell.Item as TemplateRow;
                    if (row != null && !rows.Contains(row)) rows.Add(row);
                }
            }
            catch (Exception)
            {
            }
            return rows;
        }

        /// <summary>The selection as (row position, column display position) pairs.</summary>
        private HashSet<Pos> SelectedPositions()
        {
            var index = new Dictionary<TemplateRow, int>();
            for (int i = 0; i < rowsShown.Count; i++) index[rowsShown[i]] = i;
            var outSet = new HashSet<Pos>();
            try
            {
                foreach (DataGridCellInfo info in grid.SelectedCells)
                {
                    var row = info.Item as TemplateRow;
                    int r;
                    if (row == null || info.Column == null || !index.TryGetValue(row, out r)) continue;
                    outSet.Add(new Pos(r, info.Column.DisplayIndex));
                }
            }
            catch (Exception)
            {
            }
            return outSet;
        }
    }
}
