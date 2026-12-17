using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.ClashAnalysis;

using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using Ellipse = System.Windows.Shapes.Ellipse;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace RevoBIM.UI.ClashAnalysis
{
    /// <summary>
    /// The Clash Analysis window (port of ca_ui.ClashWindow 1.4.0). Modeless: the first reads are made in the command; every later
    /// read and write is a job on one ExternalEvent (CaRunner), delivered back on the window's dispatcher. One live window per Revit
    /// session; a second press brings it back.
    /// </summary>
    public sealed class CaWindow
    {
        private const int WatchdogSeconds = 20;
        private const double ZoomHalfMm = 1500.0;

        private static readonly CaTable.Col[] PairCols =
        {
            new CaTable.Col("a", "Set A", "s", 1.0, 110), new CaTable.Col("b", "Set B", "s", 1.0, 110), new CaTable.Col("n", "Clashes", "i", 0.35, 64),
        };
        private static readonly CaTable.Col[] ClashCols =
        {
            new CaTable.Col("no", "#", "i", 0.18, 40), new CaTable.Col("a", "Set A", "s", 1.0, 120), new CaTable.Col("b", "Set B", "s", 1.0, 120),
            new CaTable.Col("am", "A model", "s", 0.55, 80), new CaTable.Col("bm", "B model", "s", 0.55, 80), new CaTable.Col("size", "Overlap (mm)", "s", 0.5, 90),
            new CaTable.Col("how", "Found by", "s", 0.35, 70),
        };
        private static readonly CaTable.Col[] GroupCols =
        {
            new CaTable.Col("name", "Group", "s", 1.4, 160), new CaTable.Col("lvl", "Level", "s", 0.3, 50), new CaTable.Col("test", "Clash test", "s", 0.8, 90),
            new CaTable.Col("date", "Created", "s", 0.6, 100), new CaTable.Col("last", "Last run started", "s", 0.6, 100),
            new CaTable.Col("n", "Clash families", "i", 0.45, 70), new CaTable.Col("ws", "Workset", "s", 0.6, 80),
        };
        private static readonly CaTable.Col[] SummaryCols = { new CaTable.Col("c", "Comments", "s", 1.0, 200), new CaTable.Col("n", "Quantity", "i", 0.22, 70) };
        private static readonly CaTable.Col[] DetailCols =
        {
            new CaTable.Col("st", "Review", "blob", 0.2, 56), new CaTable.Col("no", "#", "i", 0.15, 36), new CaTable.Col("id", "Element ID", "i", 0.3, 80),
            new CaTable.Col("ft", "Family : Type", "s", 0.8, 120), new CaTable.Col("c", "Comments", "s", 1.2, 160), new CaTable.Col("lv", "Level", "s", 0.4, 70),
            new CaTable.Col("ws", "Workset", "s", 0.45, 70),
        };
        private static readonly string[][] Scopes =
        {
            new[] { "all", "All clashes in this result" }, new[] { "shown", "Clashes shown in the list" }, new[] { "selected", "Selected clashes only" },
        };

        private static CaWindow live;

        // ---- state
        private readonly UIApplication uiapp;
        private readonly Document doc;
        private readonly CaRunner runner;
        private readonly CaSettings settings;
        private bool busy;
        private string busyLabel = "";
        private double[] fullSaved;
        private bool painting;
        private readonly List<CaModel> models;
        private readonly Dictionary<string, CaCore.CatalogTree> trees = new Dictionary<string, CaCore.CatalogTree> { { "a", new CaCore.CatalogTree() }, { "b", new CaCore.CatalogTree() } };
        private readonly Dictionary<string, List<CheckBox>> treeChecks = new Dictionary<string, List<CheckBox>> { { "a", new List<CheckBox>() }, { "b", new List<CheckBox>() } };
        private readonly Dictionary<string, List<CheckBox>> modelChecks = new Dictionary<string, List<CheckBox>> { { "a", new List<CheckBox>() }, { "b", new List<CheckBox>() } };
        private Dictionary<string, CaTest> tests;
        private ContextMenu testMenu, detailMenu;
        private readonly Dictionary<string, MenuItem> menuItems = new Dictionary<string, MenuItem>();
        private string currentName;
        private readonly Dictionary<string, CaRunResult> results = new Dictionary<string, CaRunResult>();
        private List<string> resultOrder = new List<string>();
        private string shownResult;
        private Tuple<string, string> pairFilter;
        private List<Tuple<string, string, int>> pairRows = new List<Tuple<string, string, int>>();
        private List<Tuple<string, FamilySymbol>> markers;
        private List<Tuple<string, WorksetId>> worksets;
        private readonly List<string> pendingWs = new List<string>();
        private readonly Dictionary<string, CaSectionDrawer> sections = new Dictionary<string, CaSectionDrawer>();
        private ElementId isolatedView;
        private Dictionary<string, string> reviews;
        private List<Tuple<string, ElementId>> views3d = new List<Tuple<string, ElementId>>();
        private readonly Dictionary<string, string> wsPrev = new Dictionary<string, string>();
        private List<CaGroup> groups;
        private List<CaReportRow> reportRows = new List<CaReportRow>();
        private CaGroup reportRecord;
        private readonly DataTable pairTable = CaTable.Make(PairCols), clashTable = CaTable.Make(ClashCols), groupTable = CaTable.Make(GroupCols),
                                   summaryTable = CaTable.Make(SummaryCols), detailTable = CaTable.Make(DetailCols);
        private readonly string testsDir, reviewsPath;
        private string resolvedTheme;
        private readonly DispatcherTimer watchdog;

        // ---- the window
        private readonly Window window;
        private readonly CaWindowDrawer drawer;
        private readonly Func<string, object> find;

        private T F<T>(string name) where T : class { return find(name) as T; }

        public static string DataDir() { return RevoBuild.DataDir(); }
        public static string SettingsPath() { return System.IO.Path.Combine(DataDir(), "clash_analysis.txt"); }
        public static string DebugPath() { return System.IO.Path.Combine(DataDir(), "clash_analysis_debug.txt"); }
        public static string ErrorPath() { return System.IO.Path.Combine(DataDir(), "clash_analysis_last_error.txt"); }
        private static string TestsRoot() { return System.IO.Path.Combine(DataDir(), "clash_analysis_tests"); }

        private static string ReadText(string path)
        {
            try { return File.ReadAllText(path, Encoding.UTF8); } catch (Exception) { return ""; }
        }

        private static void WriteText(string path, string text)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        private void SaveSettings()
        {
            try { WriteText(SettingsPath(), CaCore.DumpSettings(settings)); } catch (Exception) { }
        }

        /// <summary>The debug log: appended, one time-stamped line per event, while Debug is ticked.</summary>
        private void Log(string message)
        {
            if (!settings.Debug) return;
            try
            {
                Directory.CreateDirectory(DataDir());
                File.AppendAllText(DebugPath(), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + "\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>A window from this session already open is brought forward (and reopened if shrunk) instead of opening a second.</summary>
        public static bool BringBack()
        {
            if (live == null) return false;
            try
            {
                if (!live.window.IsVisible) return false;
                if (live.drawer.Parked) live.drawer.Reopen();
                live.window.Activate();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Build the window inside the command, where reading the model is allowed.</summary>
        public static CaWindow Create(UIApplication uiapp)
        {
            var runner = new CaRunner();
            runner.Event = ExternalEvent.Create(runner);
            var win = new CaWindow(uiapp, runner);
            live = win;
            return win;
        }

        private CaWindow(UIApplication uiapp, CaRunner runner)
        {
            this.uiapp = uiapp;
            doc = uiapp.ActiveUIDocument.Document;
            this.runner = runner;
            settings = CaCore.ParseSettings(ReadText(SettingsPath()));
            runner.Log = Log;
            string project = CaCore.ProjectKey(doc.Title, CaRevit.CentralPath(doc));
            testsDir = System.IO.Path.Combine(TestsRoot(), project);
            reviewsPath = System.IO.Path.Combine(testsDir, CaCore.ReviewFile);
            resolvedTheme = CaCore.ResolveTheme(settings.Theme, CaXaml.CanvasDark());
            watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(WatchdogSeconds) };

            window = CaXaml.Load("ClashAnalysis.xaml");
            find = name => window.FindName(name);
            CaXaml.ApplyPalette(window, resolvedTheme);
            drawer = new CaWindowDrawer(window, F<FrameworkElement>("HeaderBar"), F<FrameworkElement>("RootGrid"), F<Button>("ShrinkBtn"), F<FrameworkElement>("GripLayer"));
            try { new WindowInteropHelper(window).Owner = uiapp.MainWindowHandle; } catch (Exception) { }
            try
            {
                window.Width = Math.Max(1000.0, settings.WinWidth);
                window.Height = Math.Max(620.0, settings.WinHeight);
            }
            catch (Exception)
            {
            }
            F<TextBlock>("VersionText").Text = "v" + CaCore.Version;
            F<TextBlock>("ToolText").Text = CaCore.ToolName;
            var logo = F<Image>("LogoIcon");
            LoadIcon(logo);
            try { EggHook.Attach(window, () => resolvedTheme, logo); } catch (Exception) { }
            F<CheckBox>("DebugChk").IsChecked = settings.Debug;
            Log("--- " + CaCore.ToolName + " v" + CaCore.Version + " | " + RevoBuild.Info());
            Log("model: " + doc.Title + " | project key " + project + " | tests in " + testsDir);

            // model reads that are safe here (the command is in API context)
            models = CaRevit.ListModels(doc);
            CaRevit.ScanCatalog(models[0], Log);
            markers = CaRevit.MarkerSymbols(doc);
            worksets = CaRevit.UserWorksets(doc);
            groups = CaRevit.ClashGroups(doc);
            tests = LoadTests();

            Wire();
            BuildTestMenu();
            BuildDetailMenu();
            reviews = LoadReviews();
            FillStatic();
            PaintThemeChip();
            FillTestList();
            string first = tests.ContainsKey(settings.LastTest) ? settings.LastTest : null;
            if (first == null && tests.Count > 0) first = tests.Keys.OrderBy(s => s.ToLowerInvariant(), StringComparer.Ordinal).First();
            if (first != null) SelectTest(first);
            else LoadForm(CaCore.NewTest());
            FillGroups();
            Log("opened v" + CaCore.Version + ", " + models.Count + " model(s) [" + string.Join(", ", models.Select(m => m.Label)) + "], " + tests.Count +
                " saved test(s), " + markers.Count + " marker famil(ies), " + worksets.Count + " workset(s), " + groups.Count + " CLASH- group(s)");
        }

        private static void LoadIcon(Image image)
        {
            if (image == null) return;
            try
            {
                using (Stream stream = typeof(CaWindow).Assembly.GetManifestResourceStream("RevoBIM.Resources.ClashAnalysis.icon.png"))
                {
                    if (stream == null) return;
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    image.Source = bitmap;
                }
            }
            catch (Exception)
            {
            }
        }

        public void Show()
        {
            window.Show();
            window.Activate();
        }

        // ------------------------------------------------------------------ wiring

        private void Wire()
        {
            window.PreviewKeyDown += OnKey;
            window.Closing += OnClosing;
            watchdog.Tick += OnWatchdog;
            F<FrameworkElement>("HeaderBar").MouseLeftButtonDown += OnHeaderDown;
            F<Button>("ThemeBtn").Click += (s, a) => OnTheme();
            F<Button>("MaxBtn").Click += (s, a) => ToggleFull();
            F<Button>("CloseBtn").Click += (s, a) => window.Close();
            F<CheckBox>("DebugChk").Click += (s, a) =>
            {
                settings.Debug = F<CheckBox>("DebugChk").IsChecked == true;
                SaveSettings();
            };
            foreach (string name in new[] { "GripL", "GripR", "GripT", "GripB", "GripTL", "GripTR", "GripBL", "GripBR" })
            {
                var grip = F<Thumb>(name);
                if (grip == null) continue;
                string edge = name.Substring(4);
                grip.DragDelta += (s, a) => OnGrip(edge, a.HorizontalChange, a.VerticalChange);
            }
            // tests tab
            F<FrameworkElement>("TestsHeader").MouseLeftButtonUp += (s, a) => ToggleSection("tests");
            F<FrameworkElement>("SetsHeader").MouseLeftButtonUp += (s, a) => ToggleSection("sets");
            F<Thumb>("SplitA").DragCompleted += (s, a) => OnModelsSplit("a");
            F<Thumb>("SplitB").DragCompleted += (s, a) => OnModelsSplit("b");
            F<TextBox>("TestSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => FillTestList());
            F<ListBox>("TestList").SelectionChanged += (s, a) => OnTestPicked();
            F<Button>("NewTestBtn").Click += (s, a) => OnNewTest();
            F<Button>("DuplicateTestBtn").Click += (s, a) => OnDuplicateTest();
            F<Button>("RenameTestBtn").Click += (s, a) => OnRenameTest();
            F<ListBox>("TestList").PreviewMouseRightButtonDown += OnTestRightDown;
            F<ListBox>("TestList").KeyDown += OnTestKey;
            F<Button>("DeleteTestBtn").Click += (s, a) => OnDeleteTest();
            F<Button>("RunAllBtn").Click += (s, a) => OnRunAll();
            F<Button>("SaveTestBtn").Click += (s, a) =>
            {
                if (SaveForm() != null) Status("Saved clash test \"" + currentName + "\"");
            };
            F<Button>("RunTestBtn").Click += (s, a) => OnRunTest();
            F<TextBox>("SearchA").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => DrawTree("a"));
            F<TextBox>("SearchB").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => DrawTree("b"));
            F<Button>("ClearA").Click += (s, a) => ClearTree("a");
            F<Button>("ClearB").Click += (s, a) => ClearTree("b");
            F<Button>("ExpandA").Click += (s, a) => ExpandTree("a");
            F<Button>("ExpandB").Click += (s, a) => ExpandTree("b");
            // results tab
            F<ComboBox>("ResultCombo").SelectionChanged += (s, a) => OnResultPicked();
            F<DataGrid>("PairGrid").SelectionChanged += (s, a) => OnPairPicked();
            F<Button>("AllPairsBtn").Click += (s, a) =>
            {
                pairFilter = null;
                F<DataGrid>("PairGrid").UnselectAll();
                FillClashes();
            };
            F<TextBox>("ClashSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) =>
            {
                clashTable.DefaultView.RowFilter = CaCore.RowFilter(F<TextBox>("ClashSearch").Text);
                PaintPlaceLabel();
            });
            F<DataGrid>("ClashGrid").MouseDoubleClick += (s, a) => OnShow();
            F<DataGrid>("ClashGrid").SelectionChanged += (s, a) => PaintPlaceLabel();
            F<ComboBox>("ScopeCombo").SelectionChanged += (s, a) => PaintPlaceLabel();
            F<ComboBox>("CommentCombo").SelectionChanged += (s, a) => PaintPlaceLabel();
            F<Button>("ShowBtn").Click += (s, a) => OnShow();
            F<Button>("PlaceBtn").Click += (s, a) => OnPlace();
            F<ComboBox>("WorksetCombo").SelectionChanged += (s, a) => OnWorksetPicked(F<ComboBox>("WorksetCombo"));
            F<ComboBox>("GroupWorksetCombo").SelectionChanged += (s, a) => OnWorksetPicked(F<ComboBox>("GroupWorksetCombo"));
            F<Button>("ScheduleBtn").Click += (s, a) => OnSchedule();
            F<ComboBox>("MarkerCombo").SelectionChanged += (s, a) => PaintScheduleBtn();
            // groups tab
            F<Button>("RefreshGroupsBtn").Click += (s, a) => RefreshGroups(null);
            F<TextBox>("GroupSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => groupTable.DefaultView.RowFilter = CaCore.RowFilter(F<TextBox>("GroupSearch").Text));
            F<DataGrid>("GroupGrid").SelectionChanged += (s, a) => OnGroupPicked();
            F<Button>("CopyReportBtn").Click += (s, a) => OnCopyReport();
            F<Button>("SelectGroupBtn").Click += (s, a) => OnSelectGroup();
            F<Button>("ZoomGroupBtn").Click += (s, a) => OnZoomMember();
            F<DataGrid>("DetailGrid").MouseDoubleClick += (s, a) => OnZoomMember();
            F<Button>("AssignWorksetBtn").Click += (s, a) => OnAssignWorkset();
            F<Button>("DeleteGroupBtn").Click += (s, a) => OnDeleteGroup();
            F<Button>("IsolateBtn").Click += (s, a) => OnIsolate();
            F<Button>("View3DBtn").Click += (s, a) => OnView3D();
            F<Button>("StatusNotBtn").Click += (s, a) => SetReview("not");
            F<Button>("StatusReviewedBtn").Click += (s, a) => SetReview("reviewed");
            F<Button>("StatusOkBtn").Click += (s, a) => SetReview("ok");
            F<Button>("ResetViewBtn").Click += (s, a) => OnResetView();
        }

        private void FillStatic()
        {
            CaTable.Setup(F<DataGrid>("PairGrid"), PairCols, pairTable);
            CaTable.Setup(F<DataGrid>("ClashGrid"), ClashCols, clashTable);
            CaTable.Setup(F<DataGrid>("GroupGrid"), GroupCols, groupTable);
            CaTable.Setup(F<DataGrid>("SummaryGrid"), SummaryCols, summaryTable);
            CaTable.Setup(F<DataGrid>("DetailGrid"), DetailCols, detailTable);
            foreach (string[] m in CaCore.DetectModes) F<ComboBox>("ModeCombo").Items.Add(ComboItem(m[1], m[0]));
            foreach (string[] s in CaCore.RunScopes) F<ComboBox>("RunScopeCombo").Items.Add(ComboItem(s[1], s[0]));
            F<ComboBox>("RunScopeCombo").SelectedIndex = 0;
            foreach (string[] f in CaCore.CommentFormats) F<ComboBox>("CommentCombo").Items.Add(ComboItem(f[1], f[0]));
            SelectTag(F<ComboBox>("CommentCombo"), settings.CommentFormat);
            foreach (string[] s in Scopes) F<ComboBox>("ScopeCombo").Items.Add(ComboItem(s[1], s[0]));
            F<ComboBox>("ScopeCombo").SelectedIndex = 0;
            foreach (Tuple<string, FamilySymbol> m in markers) F<ComboBox>("MarkerCombo").Items.Add(ComboItem(m.Item1, m.Item1));
            if (!SelectTag(F<ComboBox>("MarkerCombo"), settings.MarkerFamily) && markers.Count > 0) F<ComboBox>("MarkerCombo").SelectedIndex = 0;
            FillWorksets(null);
            F<Button>("AssignWorksetBtn").IsEnabled = worksets.Count > 0;
            PaintScheduleBtn();
            BuildSections();
            foreach (string side in new[] { "a", "b" })
            {
                var box = F<ListBox>(side == "a" ? "ModelsA" : "ModelsB");
                box.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                box.Items.Clear();
                modelChecks[side].Clear();
                foreach (CaModel model in models)
                {
                    var cb = new CheckBox { Content = model.Label, Tag = model.Key, HorizontalAlignment = HorizontalAlignment.Stretch };
                    cb.Click += (s, a) => OnModelTick((CheckBox)s);
                    box.Items.Add(cb);
                    modelChecks[side].Add(cb);
                }
            }
        }

        // ------------------------------------------------------------------ small helpers

        private static ComboBoxItem ComboItem(string label, string tag) { return new ComboBoxItem { Content = label, Tag = tag }; }

        private static bool SelectTag(ComboBox combo, string tag)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                var item = combo.Items[i] as ComboBoxItem;
                if (item != null && (item.Tag as string) == tag)
                {
                    combo.SelectedIndex = i;
                    return true;
                }
            }
            return false;
        }

        private static string TagOf(ComboBox combo) { return (combo.SelectedItem as ComboBoxItem)?.Tag as string; }

        private void Status(string text) { F<TextBlock>("StatusText").Text = text ?? ""; }

        private static string Plural(int n, string one, string many) { return n == 1 ? one : many; }

        // ------------------------------------------------------------------ worksets: the model's, plus Z_BIM_Clash_Sphere / custom to create

        private static ComboBoxItem WsItem(string kind, string name, string tag)
        {
            var item = new ComboBoxItem { Tag = tag };
            if (kind == "create")
            {
                var panel = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (string text in new[] { name, "  Create Workset?" })
                {
                    var tb = new TextBlock { Text = text, FontWeight = FontWeights.Bold };
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "Green");
                    panel.Children.Add(tb);
                }
                item.Content = panel;
                item.ToolTip = "Not in this model yet. Created when the command runs, then the clash families go on it.";
            }
            else if (kind == "custom")
            {
                item.Content = new TextBlock { Text = name, FontStyle = FontStyles.Italic };
                item.ToolTip = "Name a new workset - it is created when the command runs";
            }
            else item.Content = name;
            return item;
        }

        private ComboBox[] WsCombos() { return new[] { F<ComboBox>("WorksetCombo"), F<ComboBox>("GroupWorksetCombo") }; }

        /// <summary>Rebuild both workset lists. select: a name to pick in both.</summary>
        private void FillWorksets(string select)
        {
            List<string> names = worksets.Select(w => w.Item1).ToList();
            List<string[]> entries = CaCore.WorksetEntries(names, pendingWs);
            painting = true;
            try
            {
                foreach (ComboBox combo in WsCombos())
                {
                    string keep = TagOf(combo);
                    combo.Items.Clear();
                    if (worksets.Count == 0)
                    {
                        combo.Items.Add(ComboItem("Model is not workshared", ""));
                        combo.SelectedIndex = 0;
                        combo.IsEnabled = false;
                        continue;
                    }
                    foreach (string[] e in entries) combo.Items.Add(WsItem(e[0], e[1], e[2]));
                    string want = null;
                    if (!string.IsNullOrEmpty(select)) want = CaCore.DefaultWsTag(select, entries);
                    else if (!string.IsNullOrEmpty(keep) && CaCore.ParseWsTag(keep)[0] != "custom") want = CaCore.DefaultWsTag(CaCore.ParseWsTag(keep)[1], entries);
                    if (want == null || !SelectTag(combo, want)) SelectTag(combo, CaCore.DefaultWsTag(settings.Workset, entries));
                    wsPrev[combo.Name] = TagOf(combo);
                }
            }
            finally
            {
                painting = false;
            }
        }

        private void OnWorksetPicked(ComboBox combo)
        {
            if (painting) return;
            string[] parsed = CaCore.ParseWsTag(TagOf(combo));
            if (parsed[0] != "custom")
            {
                wsPrev[combo.Name] = TagOf(combo);
                return;
            }
            List<string> existing = worksets.Select(w => w.Item1).ToList();
            string typed = "", clean, found;
            while (true)
            {
                string key = AskText("Custom workset", "Name of the workset to create. It is made when the command runs, then the clash families are put on it.", typed, "Use", out typed);
                if (key != "yes")
                {
                    painting = true;
                    try
                    {
                        if (!SelectTag(combo, wsPrev.TryGetValue(combo.Name, out string prev) ? prev : null)) combo.SelectedIndex = 0;
                    }
                    finally
                    {
                        painting = false;
                    }
                    return;
                }
                string problem = CaCore.CheckWorksetName(typed, existing, out clean, out found);
                if (problem != null)
                {
                    Tell("Workset name", problem);
                    continue;
                }
                break;
            }
            if (found == null && !pendingWs.Any(p => p.ToLowerInvariant() == clean.ToLowerInvariant())) pendingWs.Add(clean);
            var kept = WsCombos().Where(c => c != combo).Select(c => Tuple.Create(c, TagOf(c))).ToList();
            FillWorksets(found ?? clean);
            foreach (var k in kept)
            {
                painting = true;
                try
                {
                    SelectTag(k.Item1, k.Item2);
                    wsPrev[k.Item1.Name] = TagOf(k.Item1);
                }
                finally
                {
                    painting = false;
                }
            }
            Status("Workset \"" + (found ?? clean) + "\" " + (found != null ? "already in the model - using it" : "will be created when the command runs"));
        }

        /// <summary>(kind, name, WorksetId or null). kind: 'existing', 'create' or null.</summary>
        private Tuple<string, string, WorksetId> ChosenWorkset(ComboBox combo)
        {
            string[] parsed = CaCore.ParseWsTag(TagOf(combo));
            if (parsed[0] == "existing")
            {
                foreach (Tuple<string, WorksetId> w in worksets) if (w.Item1 == parsed[1]) return Tuple.Create("existing", parsed[1], w.Item2);
                return Tuple.Create((string)null, "", (WorksetId)null);
            }
            if (parsed[0] == "create" && worksets.Count > 0) return Tuple.Create("create", parsed[1], (WorksetId)null);
            return Tuple.Create((string)null, "", (WorksetId)null);
        }

        /// <summary>Read the worksets again after a command that may have made one.</summary>
        private void AfterWorksetJob(string made)
        {
            if (string.IsNullOrEmpty(made)) return;
            worksets = CaRevit.UserWorksets(doc);
            pendingWs.RemoveAll(p => p.ToLowerInvariant() == made.ToLowerInvariant());
            var kept = WsCombos().Select(c => Tuple.Create(c, CaCore.ParseWsTag(TagOf(c))[1])).ToList();
            FillWorksets(null);
            foreach (var k in kept)
            {
                painting = true;
                try
                {
                    SelectTag(k.Item1, CaCore.DefaultWsTag(k.Item2, CaCore.WorksetEntries(worksets.Select(w => w.Item1).ToList(), pendingWs)));
                    wsPrev[k.Item1.Name] = TagOf(k.Item1);
                }
                finally
                {
                    painting = false;
                }
            }
        }

        // ------------------------------------------------------------------ prompts

        private string Ask(string title, string message, IList<string[]> buttons)
        {
            try { return new CaPrompt(window, drawer, resolvedTheme, title, message, buttons).Show(); }
            catch (Exception ex)
            {
                Log("prompt failed: " + ex);
                return null;
            }
        }

        private string AskText(string title, string message, string text, string okLabel, out string typed)
        {
            typed = "";
            try
            {
                var prompt = new CaPrompt(window, drawer, resolvedTheme, title, message, new[] { new[] { "Cancel", "no", "Btn" }, new[] { okLabel, "yes", "GreenBtn" } }, text);
                string key = prompt.Show();
                typed = prompt.Value;
                return key;
            }
            catch (Exception ex)
            {
                Log("prompt failed: " + ex);
                return null;
            }
        }

        private void Tell(string title, string message) { Ask(title, message, new[] { new[] { "OK", "ok", "Btn" } }); }

        private bool Confirm(string title, string message, string yesLabel, bool danger = false)
        {
            return Ask(title, message, new[] { new[] { "Cancel", "no", "Btn" }, new[] { yesLabel, "yes", danger ? "RedBtn" : "GreenBtn" } }) == "yes";
        }

        // ------------------------------------------------------------------ running work in Revit's API context

        private void SetBusy(bool flag, string label = "")
        {
            busy = flag;
            busyLabel = label;
            // the body and other controls go deaf; the shrink button stays live
            F<UIElement>("MainTabs").IsHitTestVisible = !flag;
            F<UIElement>("ThemeBtn").IsHitTestVisible = !flag;
            F<UIElement>("MaxBtn").IsHitTestVisible = !flag;
            window.Cursor = flag ? Cursors.Wait : null;
            if (flag)
            {
                Status(label + " - Revit is working, please wait...");
                watchdog.Start();
            }
            else watchdog.Stop();
        }

        private void OnWatchdog(object sender, EventArgs args)
        {
            watchdog.Stop();
            if (!busy) return;
            Log("watchdog freed the window: \"" + busyLabel + "\" never ran");
            string label = busyLabel;
            SetBusy(false);
            Status("Revit did not pick up \"" + label + "\" - finish what Revit is doing (Escape any command) and try again");
        }

        /// <summary>Queue one job on the ExternalEvent; done runs on the window's dispatcher with the job's result.</summary>
        private void Run<T>(string label, Func<UIApplication, T> work, Action<T> done)
        {
            if (busy)
            {
                Log("click ignored while busy: " + label);
                Status("Still working on \"" + busyLabel + "\"");
                return;
            }
            SetBusy(true, label);
            DateTime t0 = DateTime.Now;
            Action<object, string> deliver = (result, error) =>
            {
                SetBusy(false);
                Log("job: " + label + " " + (error == null ? "done" : "failed") + " in " + (int)(DateTime.Now - t0).TotalMilliseconds + " ms");
                if (error != null)
                {
                    Log(label + " failed:\n" + error);
                    Status(label + " failed - details in the debug log");
                    string[] lines = error.Trim().Split('\n');
                    string first = lines[0].Trim();
                    int colon = first.IndexOf(": ", StringComparison.Ordinal);
                    Tell(label + " failed", colon >= 0 ? first.Substring(colon + 2) : first);
                    return;
                }
                try { done((T)result); }
                catch (Exception ex)
                {
                    Log(label + " result: " + ex);
                    Status(label + " finished, but showing it failed");
                }
            };
            bool queued = runner.Submit(app =>
            {
                if (app.ActiveUIDocument == null || !ModelGuard.IsSame(doc, app.ActiveUIDocument.Document))
                    throw new InvalidOperationException("Clash Analysis was opened on another model. Go back to that one, or close this and open it again here.");
                return (object)work(app);
            }, (result, error) =>
            {
                // hand back to the window's dispatcher, so Revit's Execute returns before any prompt opens or the next job is raised
                try { window.Dispatcher.BeginInvoke(new Action(() => deliver(result, error))); }
                catch (Exception) { deliver(result, error); }
            });
            if (!queued)
            {
                SetBusy(false);
                Status("Revit refused the request - try again");
            }
        }

        // ------------------------------------------------------------------ chrome

        private void OnKey(object sender, KeyEventArgs args)
        {
            if (drawer.HandleKey(args)) return;
            if (args.Key == Key.F11)
            {
                ToggleFull();
                args.Handled = true;
            }
        }

        private void OnHeaderDown(object sender, MouseButtonEventArgs args)
        {
            if (args.ClickCount == 2)
            {
                if (drawer.Parked) drawer.Reopen();
                else ToggleFull();
                return;
            }
            if (busy && drawer.Parked) return;
            if (fullSaved != null && !drawer.Parked)
            {
                // dragging counts as leaving full screen
                window.Width = fullSaved[2];
                window.Height = fullSaved[3];
                fullSaved = null;
            }
            try { window.DragMove(); } catch (Exception) { }
        }

        private void ToggleFull()
        {
            if (drawer.Parked)
            {
                drawer.Reopen();
                return;
            }
            if (fullSaved != null)
            {
                window.Left = fullSaved[0];
                window.Top = fullSaved[1];
                window.Width = fullSaved[2];
                window.Height = fullSaved[3];
                fullSaved = null;
                return;
            }
            fullSaved = new[] { window.Left, window.Top, window.ActualWidth, window.ActualHeight };
            double l, t, w, h;
            CaXaml.WorkArea(window, out l, out t, out w, out h);
            window.Left = l;
            window.Top = t;
            window.Width = w;
            window.Height = h;
        }

        private void OnGrip(string edge, double dx, double dy)
        {
            fullSaved = null;
            if (edge.Contains("R")) window.Width = Math.Max(window.MinWidth, window.ActualWidth + dx);
            if (edge.Contains("B")) window.Height = Math.Max(window.MinHeight, window.ActualHeight + dy);
            if (edge.Contains("L"))
            {
                double w = window.ActualWidth - dx;
                if (w >= window.MinWidth)
                {
                    window.Left += dx;
                    window.Width = w;
                }
            }
            if (edge.Contains("T"))
            {
                double h = window.ActualHeight - dy;
                if (h >= window.MinHeight)
                {
                    window.Top += dy;
                    window.Height = h;
                }
            }
        }

        private void PaintThemeChip() { F<TextBlock>("ThemeText").Text = CaCore.ThemeChipLabel(settings.Theme, resolvedTheme); }

        private void OnTheme()
        {
            settings.Theme = CaCore.NextTheme(settings.Theme);
            resolvedTheme = CaCore.ResolveTheme(settings.Theme, CaXaml.CanvasDark());
            CaXaml.ApplyPalette(window, resolvedTheme);
            if (testMenu != null) CaXaml.ApplyPalette(testMenu, resolvedTheme);
            if (detailMenu != null) CaXaml.ApplyPalette(detailMenu, resolvedTheme);
            PaintThemeChip();
            SaveSettings();
        }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs args)
        {
            if (busy)
            {
                args.Cancel = true;
                Status("Wait for \"" + busyLabel + "\" to finish before closing");
                return;
            }
            try
            {
                if (!drawer.Parked && fullSaved == null)
                {
                    settings.WinWidth = window.ActualWidth;
                    settings.WinHeight = window.ActualHeight;
                }
                settings.MarkerFamily = TagOf(F<ComboBox>("MarkerCombo")) ?? "";
                if (worksets.Count > 0)
                {
                    string[] parsed = CaCore.ParseWsTag(TagOf(F<ComboBox>("WorksetCombo")));
                    if (parsed[0] == "create" || parsed[0] == "existing") settings.Workset = parsed[1];
                }
                settings.CommentFormat = TagOf(F<ComboBox>("CommentCombo")) ?? "family_type";
                settings.LastTest = currentName ?? "";
            }
            catch (Exception)
            {
            }
            SaveSettings();
            if (live == this) live = null;
            Log("closed");
        }

        // ------------------------------------------------------------------ saved tests

        private Dictionary<string, CaTest> LoadTests()
        {
            var output = new Dictionary<string, CaTest>();
            string[] files;
            try { files = Directory.GetFiles(testsDir); } catch (Exception) { files = Array.Empty<string>(); }
            foreach (string fn in files)
            {
                if (!fn.ToLowerInvariant().EndsWith(".txt")) continue;
                CaTest test = CaCore.ParseTest(ReadText(fn));
                output[test.Name] = test;
            }
            return output;
        }

        private string TestPath(string name) { return System.IO.Path.Combine(testsDir, CaCore.SafeFilename(name) + ".txt"); }

        private void StoreTest(CaTest test)
        {
            WriteText(TestPath(test.Name), CaCore.DumpTest(test));
            tests[test.Name] = test;
        }

        private void FillTestList()
        {
            string term = (F<TextBox>("TestSearch").Text ?? "").Trim().ToLowerInvariant();
            var list = F<ListBox>("TestList");
            painting = true;
            try
            {
                list.Items.Clear();
                foreach (string name in tests.Keys.OrderBy(s => s.ToLowerInvariant(), StringComparer.Ordinal))
                {
                    if (term.Length > 0 && !name.ToLowerInvariant().Contains(term)) continue;
                    CaTest test = tests[name];
                    var panel = new StackPanel();
                    panel.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold });
                    var sub = new TextBlock { FontSize = 11 };
                    sub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                    sub.Text = test.LastCount >= 0
                        ? "Last run " + test.LastRun + " - " + test.LastCount + " clash" + (test.LastCount == 1 ? "" : "es")
                        : "Not run yet";
                    if (test.Scope == "view") sub.Text += " - current view";
                    panel.Children.Add(sub);
                    var item = new ListBoxItem { Tag = name, Content = panel };
                    list.Items.Add(item);
                    if (name == currentName) list.SelectedItem = item;
                }
            }
            finally
            {
                painting = false;
            }
            PaintSectionSummaries();
        }

        private void SelectTest(string name)
        {
            currentName = name;
            FillTestList();
            LoadForm(tests[name]);
        }

        private void OnTestPicked()
        {
            if (painting) return;
            var item = F<ListBox>("TestList").SelectedItem as ListBoxItem;
            if (item == null) return;
            currentName = (string)item.Tag;
            LoadForm(tests[currentName]);
        }

        private void LoadForm(CaTest test)
        {
            F<TextBox>("TestName").Text = test.Name;
            SelectTag(F<ComboBox>("ModeCombo"), test.Mode);
            SelectTag(F<ComboBox>("RunScopeCombo"), test.Scope);
            F<TextBox>("TouchBox").Text = CaCore.G(test.TouchMm);
            F<CheckBox>("SkipConnected").IsChecked = test.SkipConnected;
            foreach (string side in new[] { "a", "b" })
            {
                var chosen = new HashSet<string>(test.Models(side));
                foreach (CheckBox cb in modelChecks[side]) cb.IsChecked = chosen.Contains((string)cb.Tag);
                trees[side] = new CaCore.CatalogTree(new Dictionary<string, Dictionary<string, int>>(), test.Keys(side));
            }
            EnsureCatalogs(new HashSet<string>(test.AModels.Concat(test.BModels)), RefreshTrees);
        }

        private CaTest ReadForm()
        {
            CaTest test = CaCore.NewTest((F<TextBox>("TestName").Text ?? "").Trim());
            test.Name = (F<TextBox>("TestName").Text ?? "").Trim();
            test.Mode = TagOf(F<ComboBox>("ModeCombo")) ?? "solid";
            test.Scope = TagOf(F<ComboBox>("RunScopeCombo")) ?? "view";
            test.TouchMm = double.TryParse(F<TextBox>("TouchBox").Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double touch) ? Math.Max(0.0, touch) : new CaTest().TouchMm;
            test.SkipConnected = F<CheckBox>("SkipConnected").IsChecked == true;
            test.AModels = TickedModels("a");
            test.AKeys = trees["a"].ChosenKeys();
            test.BModels = TickedModels("b");
            test.BKeys = trees["b"].ChosenKeys();
            if (currentName != null && tests.TryGetValue(currentName, out CaTest old) && old.Name == test.Name)
            {
                test.LastCount = old.LastCount;
                test.LastRun = old.LastRun;
            }
            return test;
        }

        private static string CheckTest(CaTest test)
        {
            if (test.Name.Length == 0) return "Give the clash test a name.";
            foreach (string[] side in new[] { new[] { "a", "Set A" }, new[] { "b", "Set B" } })
            {
                if (test.Models(side[0]).Count == 0) return side[1] + " has no model ticked.";
                if (test.Keys(side[0]).Count == 0) return side[1] + " has no category or family ticked.";
            }
            return null;
        }

        private CaTest SaveForm()
        {
            CaTest test = ReadForm();
            string problem = CheckTest(test);
            if (problem != null)
            {
                Tell("Clash test not saved", problem);
                return null;
            }
            string old = currentName;
            string clean, taken = CaCore.CheckTestName(test.Name, old, tests.Keys, out clean);   // never over another saved test
            if (taken != null)
            {
                Tell("Clash test not saved", taken);
                return null;
            }
            if (!string.IsNullOrEmpty(old) && old != test.Name && tests.ContainsKey(old))
            {
                try { File.Delete(TestPath(old)); } catch (Exception) { }
                tests.Remove(old);
            }
            StoreTest(test);
            currentName = test.Name;
            FillTestList();
            return test;
        }

        private void OnNewTest()
        {
            currentName = null;
            string name = CaCore.UniqueName("New clash test", tests.Keys);
            F<ListBox>("TestList").SelectedItem = null;
            LoadForm(CaCore.NewTest(name));
        }

        private void OnDuplicateTest()
        {
            if (string.IsNullOrEmpty(currentName))
            {
                Status("Pick a saved test to duplicate");
                return;
            }
            CaTest test = ReadForm();
            test.Name = CaCore.UniqueName(test.Name + " copy", tests.Keys);
            test.LastCount = -1;
            test.LastRun = "";
            StoreTest(test);
            SelectTest(test.Name);
        }

        // ---- right-click menu and rename
        private void BuildTestMenu()
        {
            var menu = new ContextMenu();
            CaXaml.Dress(menu);
            CaXaml.ApplyPalette(menu, resolvedTheme);
            foreach (object[] entry in new[]
            {
                new object[] { "rename", "Rename...", "F2", (Action)OnRenameTest }, new object[] { "duplicate", "Duplicate", "", (Action)OnDuplicateTest },
                new object[] { "run", "Run this test", "", (Action)OnRunTest }, new object[] { "-", null, null, null },
                new object[] { "delete", "Delete", "Del", (Action)OnDeleteTest },
            })
            {
                if ((string)entry[0] == "-")
                {
                    var sep = new Separator();
                    sep.SetResourceReference(FrameworkElement.StyleProperty, "MenuSep");
                    menu.Items.Add(sep);
                    continue;
                }
                var handler = (Action)entry[3];
                var item = new MenuItem { Header = entry[1], InputGestureText = (string)entry[2] };
                item.Click += (s, a) => handler();
                menu.Items.Add(item);
                menuItems[(string)entry[0]] = item;
            }
            menu.Opened += (s, a) =>
            {
                bool picked = !string.IsNullOrEmpty(currentName) && tests.ContainsKey(currentName);
                foreach (MenuItem item in menuItems.Values) item.IsEnabled = picked && !busy;
            };
            F<ListBox>("TestList").ContextMenu = menu;
            testMenu = menu;
        }

        /// <summary>Right-click selects the test under the pointer first, so the menu acts on the test that was clicked.</summary>
        private void OnTestRightDown(object sender, MouseButtonEventArgs args)
        {
            var node = args.OriginalSource as DependencyObject;
            while (node != null && !(node is ListBoxItem))
            {
                try { node = VisualTreeHelper.GetParent(node); } catch (Exception) { node = null; }
            }
            if (node != null) ((ListBoxItem)node).IsSelected = true;
        }

        private void OnTestKey(object sender, KeyEventArgs args)
        {
            if (args.Key == Key.F2)
            {
                args.Handled = true;
                OnRenameTest();
            }
            else if (args.Key == Key.Delete)
            {
                args.Handled = true;
                OnDeleteTest();
            }
        }

        private void OnRenameTest()
        {
            string old = currentName;
            if (string.IsNullOrEmpty(old) || !tests.ContainsKey(old))
            {
                Status("Pick a saved test to rename");
                return;
            }
            string key = AskText("Rename clash test", "New name for \"" + old + "\".\n\nCLASH- groups already placed keep the name they were given.", old, "Rename", out string typed);
            if (key != "yes") return;
            string problem = CaCore.CheckTestName(typed, old, tests.Keys, out string newName);
            if (problem != null)
            {
                Tell("Clash test not renamed", problem);
                return;
            }
            if (newName == old) return;
            RenameTest(old, newName);
        }

        private void RenameTest(string old, string newName)
        {
            CaTest test = tests[old].Copy();
            test.Name = newName;
            string oldPath = TestPath(old);
            try
            {
                // write the new file first, so a failure cannot lose the test
                WriteText(TestPath(newName), CaCore.DumpTest(test));
            }
            catch (Exception ex)
            {
                Log("rename failed: " + ex);
                Tell("Clash test not renamed", "The new file could not be written - the test is unchanged.");
                return;
            }
            if (!string.Equals(System.IO.Path.GetFullPath(oldPath), System.IO.Path.GetFullPath(TestPath(newName)), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(oldPath); } catch (Exception) { Log("old test file left behind: " + oldPath); }
            }
            tests.Remove(old);
            tests[newName] = test;
            if (results.ContainsKey(old))
            {
                results[newName] = results[old];
                results.Remove(old);
                resultOrder = resultOrder.Where(n => n != newName || n == old).Select(n => n == old ? newName : n).ToList();
                if (shownResult == old) shownResult = newName;
                painting = true;
                try
                {
                    var combo = F<ComboBox>("ResultCombo");
                    combo.Items.Clear();
                    foreach (string n in resultOrder) combo.Items.Add(ComboItem(n, n));
                    if (!string.IsNullOrEmpty(shownResult)) SelectTag(combo, shownResult);
                }
                finally
                {
                    painting = false;
                }
            }
            currentName = newName;
            F<TextBox>("TestName").Text = newName;
            settings.LastTest = newName;
            SaveSettings();
            FillTestList();
            Log("renamed test \"" + old + "\" -> \"" + newName + "\"");
            Status("Renamed \"" + old + "\" to \"" + newName + "\"");
        }

        private void OnDeleteTest()
        {
            string name = currentName;
            if (string.IsNullOrEmpty(name))
            {
                Status("Pick a saved test to delete");
                return;
            }
            if (!Confirm("Delete clash test", "Delete the saved clash test \"" + name + "\"?\n\nGroups it already placed in the model are kept.", "Delete", true)) return;
            try { File.Delete(TestPath(name)); } catch (Exception) { }
            tests.Remove(name);
            currentName = null;
            FillTestList();
            LoadForm(CaCore.NewTest(CaCore.UniqueName("New clash test", tests.Keys)));
            Status("Deleted clash test \"" + name + "\"");
        }

        // ------------------------------------------------------------------ collapsible sections and the Models list height

        private void BuildSections()
        {
            try
            {
                sections["tests"] = new CaSectionDrawer(F<FrameworkElement>("TestsBody"), F<UIElement>("TestsChevron"), null, settings.TestsOpen,
                                                        isOpen => settings.TestsOpen = isOpen);
                sections["sets"] = new CaSectionDrawer(F<FrameworkElement>("SetsBody"), F<UIElement>("SetsChevron"), F<RowDefinition>("SetsRow"), settings.SetsOpen,
                                                       isOpen => settings.SetsOpen = isOpen);
            }
            catch (Exception ex)
            {
                Log("sections: " + ex);
            }
            double h = settings.ModelsHeight > 0 ? settings.ModelsHeight : CaCore.ModelsListHeight();
            F<RowDefinition>("ModelsRowA").Height = new GridLength(h);
            F<RowDefinition>("ModelsRowB").Height = new GridLength(h);
        }

        private void ToggleSection(string key)
        {
            if (sections.TryGetValue(key, out CaSectionDrawer section)) section.Toggle();
        }

        /// <summary>Dragging one Models list sizes both, and is remembered.</summary>
        private void OnModelsSplit(string side)
        {
            RowDefinition mine = F<RowDefinition>(side == "a" ? "ModelsRowA" : "ModelsRowB"), other = F<RowDefinition>(side == "a" ? "ModelsRowB" : "ModelsRowA");
            double h = mine.ActualHeight;
            if (h > 0)
            {
                other.Height = new GridLength(h);
                settings.ModelsHeight = h;
            }
        }

        private void PaintSectionSummaries()
        {
            string text = tests.Count + " saved";
            if (!string.IsNullOrEmpty(currentName)) text += " - \"" + currentName + "\"";
            F<TextBlock>("TestsSummary").Text = text;
            F<TextBlock>("SetsSummary").Text = "A: " + F<TextBlock>("CountA").Text + "   B: " + F<TextBlock>("CountB").Text;
        }

        // ------------------------------------------------------------------ models and the category / family trees

        private List<string> TickedModels(string side) { return modelChecks[side].Where(cb => cb.IsChecked == true).Select(cb => (string)cb.Tag).ToList(); }

        private void EnsureCatalogs(ISet<string> keys, Action then)
        {
            List<CaModel> missing = models.Where(m => keys.Contains(m.Key) && m.Catalog == null).ToList();
            if (missing.Count == 0)
            {
                then();
                return;
            }
            Run("Reading linked models", app =>
            {
                foreach (CaModel model in missing) CaRevit.ScanCatalog(model, Log);
                return missing.Count;
            }, n => then());
        }

        private void OnModelTick(CheckBox sender)
        {
            if (busy)
            {
                // the categories could not be read now - undo the tick, not leave a ticked model with nothing listed
                sender.IsChecked = !(sender.IsChecked == true);
                Status("Still working on \"" + busyLabel + "\" - tick the model again in a moment");
                return;
            }
            EnsureCatalogs(new HashSet<string>(TickedModels("a").Concat(TickedModels("b"))), RefreshTrees);
        }

        private void RefreshTrees()
        {
            foreach (string side in new[] { "a", "b" })
            {
                var keys = new HashSet<string>(TickedModels(side));
                var cats = models.Where(m => keys.Contains(m.Key) && m.Catalog != null).Select(m => m.Catalog).ToList();
                CaCore.CatalogTree tree = trees[side];
                tree.SetCatalog(CaCore.MergeCatalogs(cats), tree.Ticked);
                DrawTree(side);
            }
        }

        private void DrawTree(string side)
        {
            CaCore.CatalogTree tree = trees[side];
            var box = F<ListBox>(side == "a" ? "TreeA" : "TreeB");
            var search = F<TextBox>(side == "a" ? "SearchA" : "SearchB");
            List<CaTreeRow> rows = tree.Rows(search.Text);
            painting = true;
            try
            {
                box.Items.Clear();
                var checks = new List<CheckBox>();
                foreach (CaTreeRow row in rows)
                {
                    var panel = new DockPanel();
                    var count = new TextBlock { Text = row.Count.ToString("N0", CultureInfo.InvariantCulture), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
                    count.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                    DockPanel.SetDock(count, Dock.Right);
                    panel.Children.Add(count);
                    if (row.Kind == "cat")
                    {
                        var arrow = new Button { Content = row.Open ? "▾" : "▸", Width = 20, Height = 20, Tag = row.Cat };
                        arrow.SetResourceReference(FrameworkElement.StyleProperty, "ChromeBtn");
                        string cat = row.Cat;
                        arrow.Click += (s, a) =>
                        {
                            trees[side].ToggleCollapse(cat);
                            DrawTree(side);
                        };
                        DockPanel.SetDock(arrow, Dock.Left);
                        panel.Children.Add(arrow);
                    }
                    else panel.Margin = new Thickness(26, 0, 0, 0);
                    var label = new TextBlock { Text = row.Label, TextTrimming = TextTrimming.CharacterEllipsis };
                    if (row.Kind == "cat") label.FontWeight = FontWeights.SemiBold;
                    var cb = new CheckBox { IsThreeState = row.Kind == "cat", IsChecked = row.State, Content = label, Tag = new[] { row.Kind, row.Cat, row.Fam } };
                    cb.Click += (s, a) => TreeTick(side, (CheckBox)s);
                    panel.Children.Add(cb);
                    box.Items.Add(new ListBoxItem { Content = panel });
                    checks.Add(cb);
                }
                treeChecks[side] = checks;
            }
            finally
            {
                painting = false;
            }
            PaintCounts(side);
        }

        private void PaintTreeStates(string side)
        {
            CaCore.CatalogTree tree = trees[side];
            painting = true;
            try
            {
                foreach (CheckBox cb in treeChecks[side])
                {
                    var tag = (string[])cb.Tag;
                    cb.IsChecked = tag[0] == "cat" ? tree.CatState(tag[1]) : tree.Ticked.Contains(CaCore.CfKey(tag[1], tag[2]));
                }
            }
            finally
            {
                painting = false;
            }
            PaintCounts(side);
        }

        private void PaintCounts(string side)
        {
            int[] summary = trees[side].Summary();
            F<TextBlock>(side == "a" ? "CountA" : "CountB").Text = summary[0] + " famil" + Plural(summary[0], "y", "ies") + " in " + summary[1] + " categor" + Plural(summary[1], "y", "ies");
            PaintSectionSummaries();
        }

        private void TreeTick(string side, CheckBox cb)
        {
            if (painting) return;
            var tag = (string[])cb.Tag;
            if (tag[0] == "cat") trees[side].ToggleCategory(tag[1]);
            else trees[side].ToggleFamily(tag[1], tag[2]);
            PaintTreeStates(side);
        }

        private void ClearTree(string side)
        {
            trees[side].Clear();
            PaintTreeStates(side);
        }

        private void ExpandTree(string side)
        {
            CaCore.CatalogTree tree = trees[side];
            tree.SetAllCollapsed(tree.Collapsed.Count < tree.Catalog.Count);
            DrawTree(side);
        }

        // ------------------------------------------------------------------ running tests

        private static string StampNow() { return DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture); }

        private void OnRunTest()
        {
            CaTest test = SaveForm();
            if (test == null) return;
            Log("run: \"" + test.Name + "\" mode " + test.Mode + ", scope " + test.Scope + ", touch " + CaCore.G(test.TouchMm) + "mm, skip connected " + test.SkipConnected +
                " | A " + string.Join(",", test.AModels) + " " + string.Join(";", test.AKeys) + " | B " + string.Join(",", test.BModels) + " " + string.Join(";", test.BKeys));
            Run("Running \"" + test.Name + "\"", app =>
            {
                string started = StampNow();
                CaRunResult result = CaRevit.RunTest(models, test, Log, CaRevit.RunScope(app, test));
                result.Started = started;
                return result;
            }, result =>
            {
                RecordResult(test, result);
                ShowResult(test.Name);
                F<TabControl>("MainTabs").SelectedItem = F<TabItem>("TabResults");
            });
        }

        private void OnRunAll()
        {
            List<string> names = tests.Keys.OrderBy(s => s.ToLowerInvariant(), StringComparer.Ordinal).ToList();
            if (names.Count == 0)
            {
                Status("No saved clash tests to run");
                return;
            }
            List<CaTest> list = names.Select(n => tests[n]).ToList();
            Run("Running " + list.Count + " clash tests", app =>
            {
                var output = new List<Tuple<CaTest, CaRunResult, string>>();
                foreach (CaTest test in list)
                {
                    try
                    {
                        string started = StampNow();
                        CaRunResult result = CaRevit.RunTest(models, test, Log, CaRevit.RunScope(app, test));
                        result.Started = started;
                        output.Add(Tuple.Create(test, result, (string)null));
                    }
                    catch (Exception ex)
                    {
                        output.Add(Tuple.Create(test, (CaRunResult)null, ex.Message));
                    }
                }
                return output;
            }, output =>
            {
                var lines = new List<string>();
                foreach (var entry in output)
                {
                    if (entry.Item3 != null)
                    {
                        lines.Add(entry.Item1.Name + ": failed - " + entry.Item3);
                        continue;
                    }
                    RecordResult(entry.Item1, entry.Item2);
                    lines.Add(entry.Item1.Name + ": " + entry.Item2.Clashes.Count + " clashes");
                }
                if (resultOrder.Count > 0) ShowResult(resultOrder[resultOrder.Count - 1]);
                Tell("All clash tests run", string.Join("\n", lines));
            });
        }

        private void RecordResult(CaTest test, CaRunResult result)
        {
            // the time the run started, not when it came back
            result.RunAt = string.IsNullOrEmpty(result.Started) ? StampNow() : result.Started;
            string name = test.Name;
            results[name] = result;
            resultOrder.Remove(name);
            resultOrder.Add(name);
            CaTest stored = tests.TryGetValue(name, out CaTest found) ? found : test;
            stored.LastCount = result.Clashes.Count;
            stored.LastRun = result.RunAt;
            try { StoreTest(stored); } catch (Exception ex) { Log("could not save last run: " + ex); }
            FillTestList();
            painting = true;
            try
            {
                var combo = F<ComboBox>("ResultCombo");
                combo.Items.Clear();
                foreach (string n in resultOrder) combo.Items.Add(ComboItem(n, n));
            }
            finally
            {
                painting = false;
            }
            Status("\"" + name + "\": " + result.Clashes.Count + " clashes");
        }

        // ------------------------------------------------------------------ results

        private void OnResultPicked()
        {
            if (painting) return;
            string name = TagOf(F<ComboBox>("ResultCombo"));
            if (!string.IsNullOrEmpty(name)) ShowResult(name);
        }

        private void ShowResult(string name)
        {
            if (!results.TryGetValue(name, out CaRunResult result)) return;
            shownResult = name;
            pairFilter = null;
            painting = true;
            try { SelectTag(F<ComboBox>("ResultCombo"), name); } finally { painting = false; }
            int n = result.Clashes.Count;
            F<TextBlock>("TotalText").Text = n + " clash" + (n == 1 ? "" : "es");
            string info = "Set A " + result.ACount.ToString("N0", CultureInfo.InvariantCulture) + " elements - Set B " + result.BCount.ToString("N0", CultureInfo.InvariantCulture) +
                          " - " + result.Candidates.ToString("N0", CultureInfo.InvariantCulture) + " pairs checked - started " + result.RunAt;
            if (!string.IsNullOrEmpty(result.Scope))
            {
                info += " - view \"" + result.Scope + "\"";
                if (result.ViewLevel != null) info += " (clash families go on level \"" + CaRevit.LevelName(doc, result.ViewLevel) + "\")";
            }
            if (result.Approx > 0) info += " - " + result.Approx + " found by bounding box (Revit could not intersect the solids)";
            F<TextBlock>("ResultInfo").Text = info;
            pairRows = CaCore.Summarise(result.Clashes);
            CaTable.Fill(pairTable, pairRows.Select((r, i) => new object[] { r.Item1, r.Item2, r.Item3, i, CaTable.SearchText(new object[] { r.Item1, r.Item2 }) }));
            FillClashes();
        }

        private void FillClashes()
        {
            List<CaClash> clashes = shownResult != null && results.TryGetValue(shownResult, out CaRunResult result) ? result.Clashes : new List<CaClash>();
            var rows = new List<object[]>();
            for (int i = 0; i < clashes.Count; i++)
            {
                CaClash c = clashes[i];
                string la = CaCore.SideLabel(c.A), lb = CaCore.SideLabel(c.B);
                if (pairFilter != null && (la != pairFilter.Item1 || lb != pairFilter.Item2)) continue;
                string size = string.Join(" x ", c.Size.Select(v => CaCore.FtToMm(v).ToString("0", CultureInfo.InvariantCulture)));
                var values = new object[] { i + 1, la, lb, c.A.Model, c.B.Model, size, c.Approx ? "Box" : "Solid" };
                rows.Add(values.Concat(new object[] { i, CaTable.SearchText(values) }).ToArray());
            }
            CaTable.Fill(clashTable, rows);
            clashTable.DefaultView.RowFilter = CaCore.RowFilter(F<TextBox>("ClashSearch").Text);
            PaintPlaceLabel();
        }

        private void OnPairPicked()
        {
            if (painting) return;
            List<int> idx = CaTable.SelectedIndexes(F<DataGrid>("PairGrid"));
            if (idx.Count == 0 || idx[0] >= pairRows.Count) return;
            pairFilter = Tuple.Create(pairRows[idx[0]].Item1, pairRows[idx[0]].Item2);
            FillClashes();
        }

        private List<CaClash> ScopedClashes()
        {
            if (shownResult == null || !results.TryGetValue(shownResult, out CaRunResult result)) return new List<CaClash>();
            List<CaClash> clashes = result.Clashes;
            string scope = TagOf(F<ComboBox>("ScopeCombo")) ?? "all";
            if (scope == "selected") return CaTable.SelectedIndexes(F<DataGrid>("ClashGrid")).Select(i => clashes[i]).ToList();
            if (scope == "shown") return clashTable.DefaultView.Cast<DataRowView>().Select(r => clashes[(int)r["idx"]]).ToList();
            return new List<CaClash>(clashes);
        }

        private void PaintPlaceLabel()
        {
            if (painting) return;
            List<CaClash> clashes = ScopedClashes();
            int n = clashes.Count;
            F<TextBlock>("PlaceLabel").Text = "Place " + n + " clash famil" + Plural(n, "y", "ies");
            F<Button>("PlaceBtn").IsEnabled = n > 0 && markers.Count > 0;
            string fmt = TagOf(F<ComboBox>("CommentCombo")) ?? "family_type";
            F<TextBlock>("CommentPreview").Text = clashes.Count > 0 ? "Comment e.g. " + CaCore.CommentText(clashes[0].A, clashes[0].B, fmt) : "";
        }

        private void OnShow()
        {
            List<int> idx = CaTable.SelectedIndexes(F<DataGrid>("ClashGrid"));
            if (shownResult == null || !results.TryGetValue(shownResult, out CaRunResult result) || idx.Count == 0)
            {
                Status("Pick a clash in the list first");
                return;
            }
            CaClash clash = result.Clashes[idx[0]];
            List<ElementId> ids = new[] { clash.A, clash.B }.Where(s => s.Eid != null).Select(s => s.Eid).ToList();
            bool boxed = F<CheckBox>("SectionBoxChk").IsChecked == true;
            double half = CaCore.MmToFt(ZoomHalfMm);
            Run("Zoom to clash", app => CaJobs.ShowClash(app.ActiveUIDocument, clash.Point, half, ids, boxed),
                r => Status("Clash " + (idx[0] + 1) + ": " + CaCore.CommentText(clash.A, clash.B)));
        }

        private FamilySymbol ChosenSymbol()
        {
            string label = TagOf(F<ComboBox>("MarkerCombo"));
            return markers.Where(m => m.Item1 == label).Select(m => m.Item2).FirstOrDefault();
        }

        private void OnPlace()
        {
            List<CaClash> clashes = ScopedClashes();
            if (clashes.Count == 0)
            {
                Status("No clashes to place");
                return;
            }
            string label = TagOf(F<ComboBox>("MarkerCombo"));
            FamilySymbol symbol = ChosenSymbol();
            if (symbol == null)
            {
                Tell("No clash family", "Pick the family to place at each clash. Any loaded level based or work plane based model family can be used.");
                return;
            }
            Tuple<string, string, WorksetId> ws = ChosenWorkset(F<ComboBox>("WorksetCombo"));
            string createWs = ws.Item1 == "create" ? ws.Item2 : null;
            string fmt = TagOf(F<ComboBox>("CommentCombo")) ?? "family_type";
            string testName = shownResult;
            DateTime now = DateTime.Now;
            int[] stamp = { now.Year, now.Month, now.Day, now.Hour, now.Minute };
            string example = CaCore.ClashGroupName(stamp, testName, "L02");
            string message = "Place " + clashes.Count + " x " + label + "\nat the centre of each clash, write \"" + CaCore.CommentText(clashes[0].A, clashes[0].B, fmt) +
                             "\" style comments, and group them one group per floor, named with the level code, e.g.\n\n" + example +
                             "\n\nClashes that already have this family within " + CaCore.G(CaCore.DuplicateMm) + " mm are skipped.";
            if (createWs != null) message += "\n\nWorkset \"" + ws.Item2 + "\" is created first, then they go on it.";
            else if (ws.Item3 != null) message += "\n\non workset \"" + ws.Item2 + "\".";
            ElementId levelId = results.TryGetValue(testName, out CaRunResult now2) ? now2.ViewLevel : null;
            message += levelId != null
                ? "\n\nLevel: \"" + CaRevit.LevelName(doc, levelId) + "\" (the floor plan this test ran in)."
                : "\n\nLevel: the closest level at or below each clash.";
            if (!Confirm("Place clash families", message, "Place")) return;
            Log("place: " + clashes.Count + " x " + label + ", workset " + (ws.Item2.Length > 0 ? ws.Item2 : "-") + (createWs != null ? " (create)" : "") + ", comments " + fmt +
                ", level " + (levelId != null ? CaRevit.LevelName(doc, levelId) : "below each clash"));
            Run("Placing clash families", app =>
            {
                Document d = app.ActiveUIDocument.Document;
                WorksetId wid = ws.Item3;
                bool made = false;
                if (createWs != null) wid = CaJobs.EnsureWorkset(d, createWs, Log, out made);
                CaPlaceResult result = CaJobs.PlaceMarkers(d, clashes, symbol, wid, testName, fmt, stamp, Log, levelId);
                result.WorksetCreated = made ? createWs : "";
                return result;
            }, result =>
            {
                AfterWorksetJob(result.WorksetCreated);
                int failed = result.Failed.Count, nGroups = result.Groups.Count;
                string text = "Placed " + result.Placed + " clash families in " + nGroups + " floor group" + (nGroups == 1 ? "" : "s");
                if (result.Skipped > 0) text += " - " + result.Skipped + " skipped (already placed)";
                if (failed > 0) text += " - " + failed + " could not be placed";
                Status(text);
                var notes = new List<string>();
                if (result.Skipped > 0 && result.Placed == 0 && failed == 0)
                    notes.Add("Every clash already has a " + CaRevit.FamilyOf(symbol) + " family in place - nothing new was placed.");
                if (failed > 0) notes.Add(failed + " could not be placed. First reason: " + result.Failed[0].Item2);
                if (result.CommentsOk < result.Placed) notes.Add((result.Placed - result.CommentsOk) + " did not take the comment.");
                if (result.WorksetRefused > 0) notes.Add(result.WorksetRefused + " stayed off the workset.");
                if (result.LevelRefused > 0) notes.Add(result.LevelRefused + " would not take their level.");
                if (result.Placed > 0 && !result.GroupOk) notes.Add("A group could not be given its full name.");
                if (notes.Count > 0) Tell("Clash families placed - check these", string.Join("\n", notes));
                RefreshGroups(result.GroupName);
                F<TabControl>("MainTabs").SelectedItem = F<TabItem>("TabGroups");
            });
        }

        private void PaintScheduleBtn()
        {
            FamilySymbol sym = ChosenSymbol();
            var btn = F<Button>("ScheduleBtn");
            btn.IsEnabled = sym != null;
            if (sym != null)
                btn.ToolTip = "Create or update " + CaCore.ScheduleName + ": Generic Models where Family is \"" + CaRevit.FamilyOf(sym) + "\", Level and Comments, sorted by Level";
        }

        private void OnSchedule()
        {
            FamilySymbol symbol = ChosenSymbol();
            if (symbol == null)
            {
                Tell("No clash family", "Pick the clash family first - the schedule lists that family only.");
                return;
            }
            string family = CaRevit.FamilyOf(symbol);
            bool exists = CaRevit.FindSchedule(doc, CaCore.ScheduleName) != null;
            string message = (exists ? "Update" : "Create") + " " + CaCore.ScheduleName + "\n\nGeneric Models where Family is \"" + family +
                             "\"\nColumns: Level, Comments\nSorted by Level, with a header per level\nComments column sized to the longest comment.";
            if (exists) message += "\n\nThe schedule already exists: its fields, filters and sorting are replaced. Sheets it is placed on keep it.";
            if (!Confirm("Clash schedule", message, exists ? "Update" : "Create")) return;
            Run("Creating the clash schedule", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                CaScheduleResult result = CaJobs.MakeClashSchedule(uidoc.Document, symbol, Log);
                result.Opened = CaJobs.OpenView(uidoc, result.Id);
                return result;
            }, result =>
            {
                Status((result.Created ? "Created" : "Updated") + " " + CaCore.ScheduleName + " - " + result.Rows + " clash famil" + Plural(result.Rows, "y", "ies"));
                if (result.Notes.Count > 0) Tell("Clash schedule - check these", string.Join("\n", result.Notes));
            });
        }

        // ------------------------------------------------------------------ CLASH- groups in the model

        private void FillGroups(string selectName = null)
        {
            var rows = new List<object[]>();
            for (int i = 0; i < groups.Count; i++)
            {
                CaGroup rec = groups[i];
                var values = new object[] { rec.Name, rec.Parsed.Level, rec.Parsed.Clash, rec.Parsed.DisplayDate, LastRunOf(rec.Parsed.Clash), rec.MemberCount, rec.Workset };
                rows.Add(values.Concat(new object[] { i, CaTable.SearchText(values) }).ToArray());
            }
            painting = true;
            try
            {
                CaTable.Fill(groupTable, rows);
                groupTable.DefaultView.RowFilter = CaCore.RowFilter(F<TextBox>("GroupSearch").Text);
            }
            finally
            {
                painting = false;
            }
            DataRowView target = null;
            if (!string.IsNullOrEmpty(selectName))
                foreach (DataRowView row in groupTable.DefaultView)
                    if ((string)row["name"] == selectName) target = row;
            if (target != null)
            {
                F<DataGrid>("GroupGrid").SelectedItem = target;
                F<DataGrid>("GroupGrid").ScrollIntoView(target);
            }
            else ShowReport(null, new List<CaReportRow>());
        }

        /// <summary>When the saved clash test a group came from last started running (group names carry the test name tidied).</summary>
        private string LastRunOf(string clashName)
        {
            string key = (clashName ?? "").ToLowerInvariant();
            foreach (KeyValuePair<string, CaTest> pair in tests)
            {
                string tidy = CaCore.SanitizeName(pair.Key);
                if ((tidy.Length > 0 ? tidy : "Clash").ToLowerInvariant() == key) return pair.Value.LastRun ?? "";
            }
            return "";
        }

        private void RefreshGroups(string selectName)
        {
            Run("Reading clash groups", app =>
            {
                Document d = app.ActiveUIDocument.Document;
                return Tuple.Create(CaRevit.ClashGroups(d), CaRevit.Views3D(d), CaRevit.UserName(d));
            }, found =>
            {
                FillViews3D(found.Item2, found.Item3);
                groups = found.Item1;
                FillGroups(selectName);
                Status(groups.Count + " CLASH- group" + (groups.Count == 1 ? "" : "s") + " in the model");
            });
        }

        private CaGroup PickedGroup()
        {
            List<int> idx = CaTable.SelectedIndexes(F<DataGrid>("GroupGrid"));
            return idx.Count == 0 || idx[0] >= groups.Count ? null : groups[idx[0]];
        }

        private void OnGroupPicked()
        {
            if (painting) return;
            CaGroup rec = PickedGroup();
            if (rec == null) return;
            Run("Reading the group report", app => CaRevit.GroupReport(app.ActiveUIDocument.Document, rec), rows => ShowReport(rec, rows));
        }

        private void ShowReport(CaGroup rec, List<CaReportRow> rows)
        {
            reportRecord = rec;
            reportRows = rows;
            if (rec == null)
            {
                F<TextBlock>("ReportTitle").Text = "Pick a group to see its report";
                CaTable.Fill(summaryTable, new List<object[]>());
                CaTable.Fill(detailTable, new List<object[]>());
                F<TextBlock>("ReviewSummary").Text = "";
                return;
            }
            F<TextBlock>("ReportTitle").Text = rec.Name + "  -  " + rows.Count + " clash famil" + Plural(rows.Count, "y", "ies");
            List<Tuple<string, int>> summary = CaCore.CommentReport(rows.Select(r => r.Comments));
            CaTable.Fill(summaryTable, summary.Select((s, i) => new object[] { s.Item1, s.Item2, i, CaTable.SearchText(new object[] { s.Item1 }) }));
            FillDetail(null);
        }

        /// <summary>Detail rows with their review blob. keep: row indexes to highlight again afterwards.</summary>
        private void FillDetail(ISet<int> keep)
        {
            var detail = new List<object[]>();
            var states = new List<string>();
            for (int i = 0; i < reportRows.Count; i++)
            {
                CaReportRow r = reportRows[i];
                string state = CaCore.ReviewState(reviews, r.Uid);
                states.Add(state);
                var values = new object[] { CaCore.ReviewNumber(state), i + 1, (int)r.Id, r.FamilyType, r.Comments, r.Level, r.Workset };
                detail.Add(values.Concat(new object[] { i, CaTable.SearchText(values.Skip(1).Concat(new object[] { CaCore.ReviewLabel(state) })) }).ToArray());
            }
            painting = true;
            try
            {
                CaTable.Fill(detailTable, detail);
                if (keep != null)
                    foreach (DataRowView row in detailTable.DefaultView)
                        if (keep.Contains((int)row["idx"])) F<DataGrid>("DetailGrid").SelectedItems.Add(row);
            }
            finally
            {
                painting = false;
            }
            F<TextBlock>("ReviewSummary").Text = reportRows.Count > 0 ? CaCore.ReviewSummary(states) : "";
        }

        private void OnCopyReport()
        {
            CaGroup rec = reportRecord;
            if (rec == null)
            {
                Status("Pick a group first");
                return;
            }
            var lines = new List<string> { rec.Name, "", "Comments\tQuantity" };
            foreach (Tuple<string, int> s in CaCore.CommentReport(reportRows.Select(r => r.Comments))) lines.Add(s.Item1 + "\t" + s.Item2);
            lines.Add("");
            lines.Add("Review\tElement ID\tFamily : Type\tComments\tLevel\tWorkset");
            foreach (CaReportRow r in reportRows)
                lines.Add(string.Join("\t", CaCore.ReviewLabel(CaCore.ReviewState(reviews, r.Uid)), r.Id, r.FamilyType, r.Comments, r.Level, r.Workset));
            try
            {
                Clipboard.SetText(string.Join("\r\n", lines));
                Status("Report copied - paste it into Excel");
            }
            catch (Exception)
            {
                Status("The clipboard is busy - try again");
            }
        }

        private void OnSelectGroup()
        {
            CaGroup rec = reportRecord;
            if (rec == null)
            {
                Status("Pick a group first");
                return;
            }
            List<ElementId> picked = CaTable.SelectedIndexes(F<DataGrid>("DetailGrid")).Where(i => i < reportRows.Count).Select(i => reportRows[i].Eid).ToList();
            List<ElementId> ids = picked.Count > 0 ? picked : new List<ElementId>(rec.Instances);
            Run("Selecting in Revit", app =>
            {
                CaJobs.Select(app.ActiveUIDocument, ids);
                return ids.Count;
            }, n => Status(n + " selected in Revit"));
        }

        private void OnZoomMember()
        {
            List<int> idx = CaTable.SelectedIndexes(F<DataGrid>("DetailGrid"));
            if (idx.Count == 0 || idx[0] >= reportRows.Count)
            {
                Status("Pick a clash family in the lower table first");
                return;
            }
            CaReportRow row = reportRows[idx[0]];
            double half = CaCore.MmToFt(ZoomHalfMm);
            bool boxed = F<CheckBox>("SectionBoxChk").IsChecked == true;
            Run("Zoom to clash family", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                BoundingBoxXYZ bb = uidoc.Document.GetElement(row.Eid)?.get_BoundingBox(null);
                if (bb == null) return false;
                double[] centre = CaCore.BoxCentre(new[] { bb.Min.X, bb.Min.Y, bb.Min.Z, bb.Max.X, bb.Max.Y, bb.Max.Z });
                CaJobs.ShowClash(uidoc, centre, half, new List<ElementId> { row.Eid }, boxed);
                return true;
            }, ok =>
            {
                if (!ok)
                {
                    Status("That clash family has no extent to zoom to");
                    return;
                }
                Status(row.Comments);
                string state = CaCore.ReviewState(reviews, row.Uid);
                if (CaCore.AfterZoom(state) != state)
                {
                    CaCore.SetReviews(reviews, new[] { row.Uid }, CaCore.AfterZoom(state));
                    SaveReviews();
                    FillDetail(new HashSet<int>(idx));
                }
                // out of the way so the clash can be seen
                try { if (!drawer.Parked) drawer.Park(); } catch (Exception ex) { Log("auto shrink: " + ex); }
            });
        }

        private void OnAssignWorkset()
        {
            CaGroup rec = PickedGroup();
            if (rec == null)
            {
                Status("Pick a group first");
                return;
            }
            Tuple<string, string, WorksetId> ws = ChosenWorkset(F<ComboBox>("GroupWorksetCombo"));
            if (ws.Item1 == null)
            {
                Status("Pick a workset first");
                return;
            }
            string createWs = ws.Item1 == "create" ? ws.Item2 : null;
            string message = "Put " + rec.Name + " and its " + rec.MemberCount + " clash families on workset \"" + ws.Item2 + "\"?";
            if (createWs != null) message += "\n\n\"" + ws.Item2 + "\" is not in the model yet - it is created first.";
            if (!Confirm("Assign workset", message, "Assign")) return;
            Run("Assigning workset", app =>
            {
                Document d = app.ActiveUIDocument.Document;
                WorksetId wid = ws.Item3;
                bool made = false;
                if (createWs != null) wid = CaJobs.EnsureWorkset(d, createWs, Log, out made);
                Tuple<bool, int, string> r = CaJobs.AssignWorkset(d, rec, wid, Log);
                return Tuple.Create(r, made ? createWs : "");
            }, result =>
            {
                AfterWorksetJob(result.Item2);
                if (result.Item1.Item1) Status(result.Item1.Item2 + " clash families now on \"" + ws.Item2 + "\"");
                else Tell("Workset not fully assigned", result.Item1.Item3);
                RefreshGroups(rec.Name);
            });
        }

        // ------------------------------------------------------------------ review status

        private Dictionary<string, string> LoadReviews()
        {
            try { if (File.Exists(reviewsPath)) return CaCore.ParseReviews(ReadText(reviewsPath)); } catch (Exception ex) { Log("reviews: " + ex); }
            return new Dictionary<string, string>();
        }

        private void SaveReviews()
        {
            try { WriteText(reviewsPath, CaCore.DumpReviews(reviews)); }
            catch (Exception ex)
            {
                Log("could not save review status: " + ex);
                Status("Review status could not be saved - see the debug log");
            }
        }

        private void SetReview(string state)
        {
            List<int> idx = CaTable.SelectedIndexes(F<DataGrid>("DetailGrid"));
            if (idx.Count == 0)
            {
                Status("Highlight one or more clash families first (Ctrl / Shift click for several)");
                return;
            }
            List<string> uids = idx.Where(i => i < reportRows.Count).Select(i => reportRows[i].Uid).ToList();
            if (CaCore.SetReviews(reviews, uids, state) > 0) SaveReviews();
            FillDetail(new HashSet<int>(idx));
            Status(uids.Count + " clash famil" + Plural(uids.Count, "y", "ies") + " set to " + CaCore.ReviewLabel(state));
        }

        private void BuildDetailMenu()
        {
            var menu = new ContextMenu();
            CaXaml.Dress(menu);
            CaXaml.ApplyPalette(menu, resolvedTheme);
            foreach (Tuple<string, string, string, int> state in CaCore.ReviewStates)
            {
                var blob = new Ellipse { Width = 11, Height = 11 };
                blob.SetResourceReference(Shape.FillProperty, state.Item3);
                var item = new MenuItem { Header = state.Item2, Icon = blob, Tag = state.Item1 };
                item.Click += (s, a) => SetReview((string)((MenuItem)s).Tag);
                menu.Items.Add(item);
            }
            var sep = new Separator();
            sep.SetResourceReference(FrameworkElement.StyleProperty, "MenuSep");
            menu.Items.Add(sep);
            var zoom = new MenuItem { Header = "Zoom to family" };
            zoom.Click += (s, a) => OnZoomMember();
            menu.Items.Add(zoom);
            F<DataGrid>("DetailGrid").ContextMenu = menu;
            detailMenu = menu;
        }

        // ------------------------------------------------------------------ View in 3D

        private void FillViews3D(List<Tuple<string, ElementId>> views, string user)
        {
            var combo = F<ComboBox>("View3DCombo");
            string keep = TagOf(combo);
            views3d = views;
            painting = true;
            try
            {
                combo.Items.Clear();
                foreach (Tuple<string, ElementId> v in views) combo.Items.Add(ComboItem(v.Item1, v.Item1));
                if (views.Count == 0) combo.Items.Add(ComboItem("New: " + CaCore.New3DName, ""));
                string want = !string.IsNullOrEmpty(keep) ? keep : CaCore.Default3D(views.Select(v => v.Item1).ToList(), user);
                if (!(want != null && SelectTag(combo, want))) combo.SelectedIndex = 0;
            }
            finally
            {
                painting = false;
            }
        }

        private void OnView3D()
        {
            CaGroup rec = reportRecord;
            if (rec == null)
            {
                Status("Pick a clash group first");
                return;
            }
            List<ElementId> picked = CaTable.SelectedIndexes(F<DataGrid>("DetailGrid")).Where(i => i < reportRows.Count).Select(i => reportRows[i].Eid).ToList();
            string name = TagOf(F<ComboBox>("View3DCombo")) ?? "";
            ElementId viewId = views3d.Where(v => v.Item1 == name).Select(v => v.Item2).FirstOrDefault();
            Run("Opening the 3D view", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                List<ElementId> members = picked.Count > 0 ? picked : CaRevit.GroupMembers(uidoc.Document, rec);
                return CaJobs.ViewIn3D(uidoc, viewId, members, Log);
            }, result =>
            {
                Status("\"" + result.View + "\": section box round " + result.Count + " clash sphere" + (result.Count == 1 ? "" : "s"));
                if (viewId == null) RefreshViews3D();
                else if (!result.Zoomed) Run("Zooming to the clash spheres", app => CaJobs.ZoomFit(app.ActiveUIDocument, result.ViewId), ok => { });
            });
        }

        private void RefreshViews3D()
        {
            Run("Reading 3D views", app =>
            {
                Document d = app.ActiveUIDocument.Document;
                return Tuple.Create(CaRevit.Views3D(d), CaRevit.UserName(d));
            }, r => FillViews3D(r.Item1, r.Item2));
        }

        // ------------------------------------------------------------------ Isolate Clash Sphere / Reset view

        private void OnIsolate()
        {
            CaGroup rec = reportRecord;
            if (rec == null)
            {
                Status("Pick a clash group first");
                return;
            }
            List<ElementId> picked = CaTable.SelectedIndexes(F<DataGrid>("DetailGrid")).Where(i => i < reportRows.Count).Select(i => reportRows[i].Eid).ToList();
            Run("Finding the clash spheres' level", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                List<ElementId> members = picked.Count > 0 ? picked : CaRevit.GroupMembers(uidoc.Document, rec);
                return CaRevit.IsolateInfo(uidoc.Document, uidoc.ActiveView, members);
            }, info =>
            {
                Log("isolate: " + info.Members.Count + " sphere(s) on level \"" + info.LevelName + "\", active view \"" + info.ActiveName + "\" " + (info.ActiveOk ? "is" : "is not") +
                    " a plan on it, " + info.Views.Count + " floor plan(s)");
                if (info.Members.Count == 0)
                {
                    Tell("Isolate Clash Sphere", "The group has no clash spheres left in the model.");
                    return;
                }
                if (info.ActiveOk)
                {
                    IsolateIn(null, info);
                    return;
                }
                if (info.Views.Count == 0)
                {
                    Tell("Isolate Clash Sphere", "The model has no floor plans to open. Isolating in the active view instead.");
                    IsolateIn(null, info);
                    return;
                }
                Tuple<string, ElementId> choice;
                try { choice = new CaViewPicker(window, drawer, resolvedTheme, info).Show(); }
                catch (Exception ex)
                {
                    Log("view picker failed: " + ex);
                    Status("The floor plan picker could not open - see the debug log");
                    return;
                }
                if (choice == null)
                {
                    Status("Isolate cancelled");
                    return;
                }
                IsolateIn(choice.Item1 == "open" ? choice.Item2 : null, info);
            });
        }

        /// <summary>viewId null: the active view. Otherwise open that plan first.</summary>
        private void IsolateIn(ElementId viewId, CaIsolateInfo info)
        {
            Run("Isolating the clash spheres", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                View view = viewId == null ? uidoc.ActiveView : uidoc.Document.GetElement(viewId) as View;
                if (view == null) throw new InvalidOperationException("that floor plan is no longer in the model");
                bool active = CaJobs.ActivateView(uidoc, view);
                CaJobs.IsolateResult result = CaJobs.IsolateInView(uidoc, view, info.Members, info.CatIds, Log);
                result.Active = active;
                return result;
            }, result =>
            {
                isolatedView = result.ViewId;
                string text = result.Isolated + " clash sphere" + (result.Isolated == 1 ? "" : "s") + " isolated in \"" + result.View + "\"";
                if (!result.Tvp) text += " (Temporary View Properties refused - categories left as they are)";
                Status(text);
                // the plan opens at Revit's next idle: zoom once it has
                if (!result.Zoomed) Run("Zooming to the clash spheres", app => CaJobs.ZoomFit(app.ActiveUIDocument, result.ViewId), ok => { });
            });
        }

        private void OnResetView()
        {
            ElementId last = isolatedView;
            Run("Resetting the view", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                Document d = uidoc.Document;
                var views = new List<View> { uidoc.ActiveView };
                if (last != null && last.Value != uidoc.ActiveView.Id.Value)
                {
                    var v = d.GetElement(last) as View;
                    if (v != null) views.Add(v);
                }
                return views.Where(v => CaJobs.ResetView(d, v, Log)).Select(v => v.Name).ToList();
            }, names =>
            {
                isolatedView = null;
                Status(names.Count > 0 ? "Reset: " + string.Join(", ", names.Select(n => "\"" + n + "\"")) : "Nothing to reset - no temporary isolate or view properties on");
            });
        }

        private void OnDeleteGroup()
        {
            CaGroup rec = PickedGroup();
            if (rec == null)
            {
                Status("Pick a group first");
                return;
            }
            if (!Confirm("Delete clash group", "Delete " + rec.Name + "?\n\nThis deletes " + rec.Instances.Count + " instance(s) of the group, its " + rec.MemberCount +
                                               " clash families and the group type. Undo in Revit brings it back.", "Delete group", true)) return;
            Run("Deleting clash group", app => CaJobs.DeleteGroup(app.ActiveUIDocument.Document, rec, Log), result =>
            {
                if (result.Item1) Status("Deleted " + rec.Name);
                else Tell("Group not deleted", result.Item2);
                RefreshGroups(null);
            });
        }
    }
}
