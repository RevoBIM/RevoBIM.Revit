using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.MepSystemManager;

using Border = System.Windows.Controls.Border;
using Grid = System.Windows.Controls.Grid;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Panel = System.Windows.Controls.Panel;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;
using TextElement = System.Windows.Documents.TextElement;

namespace RevoBIM.UI.MepSystemManager
{
    /// <summary>
    /// The main window (MainWindow in msm_window.py): a tab each for pipes, ducts and containment, plus the Workset Assigner. In
    /// each, every system in the project, one expandable section per service type; isolate in 3D and change type from the footer.
    /// Each tab keeps its own read of the model, its own sections and its own settings.
    /// </summary>
    public sealed partial class MsmWindow : IMsmHost
    {
        public static MsmWindow Current;

        private sealed class Outer
        {
            public string Title;
            public Expander Expander;
            public List<MsmSection> Made;
        }

        private sealed class TabState
        {
            public MsmSnapshot Snapshot;
            public List<MsmSection> Sections = new List<MsmSection>();
            public string ReadFrom = "";
            public object TypePick;
            public double? Scroll;
            public Dictionary<string, int> Pending = new Dictionary<string, int>();
            public List<Outer> Outers = new List<Outer>();
            public bool Sampled;
            public Dictionary<string, int> SystemColours, TypeColours;
        }

        private sealed class ViewState
        {
            public string Doc, Layout;
            public HashSet<string> Keys = new HashSet<string>();
            public HashSet<long> Ids = new HashSet<long>();
            public Dictionary<string, MsmSection.State> Sections = new Dictionary<string, MsmSection.State>();
            public double? Scroll;
        }

        private readonly UIApplication uiapp;
        private readonly bool modal;
        private Dictionary<string, string> baseSettings;
        private string domain;
        private readonly Dictionary<string, TabState> tabs = new Dictionary<string, TabState>();
        private bool syncing;
        private bool debug;
        private readonly List<Dictionary<string, string>> debugRows = new List<Dictionary<string, string>>();
        private DateTime? busySince;
        private string busyWhat = "";
        private DispatcherTimer watchdog;
        private bool busy;
        private bool suspendIssues;
        private readonly MsmRunner runner;
        public readonly Window Win;
        private readonly ScrollViewer bodyScroll;
        private MsmSection stickySection;
        private string stickySignature;
        private DispatcherTimer searchTimer;
        private List<KeyValuePair<string, long>> viewChoices = new List<KeyValuePair<string, long>>();
        private List<KeyValuePair<string, long>> typeChoices = new List<KeyValuePair<string, long>>();
        private List<KeyValuePair<string, int>> wsChoices = new List<KeyValuePair<string, int>>();
        private string keptNote = "";
        public bool Closed;

        private const double StickyHeight = 36.0;

        public MsmWindow(UIApplication uiapp, bool modal)
        {
            this.uiapp = uiapp;
            this.modal = modal;
            baseSettings = MsmCore.LoadSettings();
            string active;
            baseSettings.TryGetValue("active_tab", out active);
            domain = MsmCore.Domains.Contains(active) ? active : "pipe";
            foreach (string d in MsmCore.Domains) tabs[d] = new TabState();
            debug = MsmCore.ToBool(Settings.Get("debug"));
            runner = new MsmRunner();
            if (!modal) runner.Event = ExternalEvent.Create(runner);
            runner.Started = RevitStarted;

            Win = MsmUi.LoadWindow("MepSystemManager.xaml", Settings.Get("theme"));
            bodyScroll = F<ScrollViewer>("BodyScroll");
            if (!modal) RevoChrome.OwnToRevit(Win, uiapp);
            F<TextBlock>("VersionText").Text = "v" + MsmCore.Version;
            MsmUi.LoadIcon(F<Image>("Logo"));
            new MsmUi.WindowChrome(Win, F<FrameworkElement>("HeaderBar"), F<ButtonBase>("BtnFull"), F<UIElement>("FullGlyphBack"), F<ButtonBase>("BtnClose"));
            EggHook.Attach(Win, () => MsmUi.Resolve(Settings.Get("theme")), F<UIElement>("LogoHost"));
            PaintThemeLabel();
            SyncToolbar();
            F<CheckBox>("ChkDebug").IsChecked = debug;
            F<UIElement>("BtnCopyDebug").Visibility = debug ? Visibility.Visible : Visibility.Collapsed;

            Hook("ChkDebug", ToggleDebug, "Debug", true);
            Click("BtnCopyDebug", CopyDebug, "Copy debug table");
            Click("BtnResize", ResizeRuns, "Resize runs");
            Click("BtnTabPipe", () => SwitchTab("pipe"), "Pipe tab");
            Click("BtnTabDuct", () => SwitchTab("duct"), "Duct tab");
            Click("BtnTabCont", () => SwitchTab("cont"), "Containment tab");
            Click("BtnTabWs", () => SwitchTab("ws"), "Workset tab");
            Click("BtnService", ChangeService, "Change Service");
            Click("BtnStage", StageWorkset, "Assign to selected");
            Click("BtnPick", PickSystem, "Pick System");
            Click("BtnReapply", ReapplyType, "Re-apply Type");
            Click("BtnUnstage", UnstageWorkset, "Clear selected");
            Click("BtnClearAll", ClearStaged, "Clear all");
            Click("BtnApplyWs", ApplyWorksets, "Apply worksets");
            F<ComboBox>("CmbWorkset").SelectionChanged += (s, a) => Safe(OnSelectionChanged, "Workset");
            F<TextBox>("TxtWorksetSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => Safe(OnWorksetSearch, "Workset search"));
            F<TextBox>("TxtTypeSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => Safe(OnTypeSearch, "Type search"));
            F<ComboBox>("CmbWsGrouping").SelectionChanged += (s, a) => Safe(OnWsGrouping, "Group by");
            Hook("ChkMixedOnly", OnMixedOnly, "Mixed only", true);
            Hook("ChkMultiType", OnMultiType, "Multi-type only", true);
            Hook("ChkNest", OnNest, "Group by System No", true);
            Click("BtnSettings", OpenSettings, "Settings");
            Click("BtnChecks", OpenChecks, "Checks");
            Click("BtnExport", Export, "Export");
            Click("BtnChecksOn", ToggleChecks, "Checks on or off");
            Hook("ChkIssuesOnly", OnIssuesOnly, "Issues only", true);
            Click("BtnTheme", CycleTheme, "Theme");
            Click("BtnRefresh", Reload, "Refresh");
            Click("BtnExpandAll", () => ExpandAll(true), "Expand all");
            Click("BtnCollapseAll", () => ExpandAll(false), "Collapse all");
            F<TextBox>("TxtSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => Safe(OnSearch, "Search"));
            foreach (string name in new[] { "ChkSplitSystem", "ChkSplitType", "ChkSplitSize" }) Hook(name, OnSplit, "Rows split by", true);
            F<ComboBox>("CmbScope").SelectionChanged += (s, a) => Safe(OnScope, "Scope");
            Click("BtnIsolate", Isolate, "Isolate Selected");
            Click("BtnReset", ResetIsolate, "Reset");
            Click("BtnChangeType", ChangeType, "Change Type");
            F<ComboBox>("CmbPipeType").SelectionChanged += (s, a) => Safe(OnSelectionChanged, "Type");
            F<ComboBox>("CmbView").SelectionChanged += (s, a) => Safe(OnViewPicked, "3D view");
            Win.PreviewKeyDown += OnKey;
            bodyScroll.ScrollChanged += (s, a) =>
            {
                try
                {
                    UpdateSticky(false);
                }
                catch (Exception)
                {
                }
            };
            F<UIElement>("StickyHeader").MouseLeftButtonUp += OnStickyClick;
            Win.Closing += OnClosing;
            Win.Closed += (s, a) =>
            {
                Closed = true;
                if (Current == this) Current = null;
            };
            Log(MsmCore.ToolName + " " + MsmCore.Version + " opened | " + RevoBuild.Info() + " | Revit " + uiapp.Application.VersionNumber + " " +
                uiapp.Application.VersionBuild + " | " + (modal ? "modal" : "modeless"));
            Reload();
        }

        // ---------------- small plumbing

        private T F<T>(string name) where T : class
        {
            return Win.FindName(name) as T;
        }

        private void Safe(Action action, string where)
        {
            if (syncing) return;
            if (busy)
            {
                double waited = (DateTime.Now - (busySince ?? DateTime.Now)).TotalSeconds;
                Dbg("click", "ignored - busy", "", where + " pressed " + waited.ToString("0") + "s into: " + busyWhat);
                SetStatus("Still waiting for Revit (" + waited.ToString("0") + "s) - " + (busyWhat.Length > 0 ? busyWhat : "working"), true);
                return;
            }
            try
            {
                action();
            }
            catch (Exception error)
            {
                ReportError(where, error);
            }
        }

        private void Click(string name, Action action, string where)
        {
            var button = F<ButtonBase>(name);
            if (button != null) button.Click += (s, a) => Safe(action, where);
        }

        private void Hook(string name, Action action, string where, bool both)
        {
            var box = F<ToggleButton>(name);
            if (box == null) return;
            box.Checked += (s, a) => Safe(action, where);
            if (both) box.Unchecked += (s, a) => Safe(action, where);
        }

        public void ReportError(string where)
        {
            ReportError(where, null);
        }

        private void ReportError(string where, Exception error)
        {
            string text = error == null ? "(no detail)" : error.ToString();
            MsmUi.Log(where + " failed:\n" + text);
            if (error != null)
                foreach (var row in MsmCore.ErrorRows(error)) Dbg("error", where + " " + row.Key, "", row.Value);
            SetStatus(where + " failed - details in " + MsmUi.LogPath(), true);
        }

        private void Log(string text)
        {
            MsmUi.Log(text, debug);
        }

        private void SetStatus(string text, bool warn = false)
        {
            try
            {
                var status = F<TextBlock>("StatusText");
                status.Text = text;
                MsmSection.Res(status, TextBlock.ForegroundProperty, warn ? "Orange" : "Muted");
            }
            catch (Exception)
            {
            }
        }

        // ---------------- the active tab

        private MsmSettings Settings
        {
            get { return new MsmSettings(baseSettings, domain); }
        }

        private void Save()
        {
            MsmCore.SaveSettings(baseSettings);
        }

        private TabState Tab
        {
            get { return tabs[domain]; }
        }

        private MsmSnapshot Snapshot
        {
            get { return Tab.Snapshot; }
            set { Tab.Snapshot = value; }
        }

        private List<MsmSection> Sections
        {
            get { return Tab.Sections; }
            set { Tab.Sections = value; }
        }

        private MsmDomainInfo Info
        {
            get { return MsmCore.Info(domain); }
        }

        public string NounFor(int count)
        {
            return MsmCore.Noun(domain, count);
        }

        private Dictionary<string, int> SystemColours()
        {
            if (Snapshot == null || domain == "ws") return new Dictionary<string, int>();
            if (Tab.SystemColours == null) Tab.SystemColours = MsmCore.TypeColours(Snapshot.Records.Select(r => r.System));
            return Tab.SystemColours;
        }

        public Dictionary<string, int> TypeColoursNow()
        {
            if (Snapshot == null || domain == "ws") return new Dictionary<string, int>();
            if (Tab.TypeColours == null) Tab.TypeColours = MsmCore.TypeColours(Snapshot.Types.Select(t => t.Key).Concat(Snapshot.Records.Select(r => r.Ptype)));
            return Tab.TypeColours;
        }

        public Dictionary<string, string> FieldTitlesNow()
        {
            if (domain == "ws") return new Dictionary<string, string>(MsmCore.WsTitles);
            return MsmCore.FieldTitles(domain);
        }

        public Window Window
        {
            get { return Win; }
        }

        public bool Busy
        {
            get { return busy; }
        }

        public ScrollViewer BodyScroll
        {
            get { return bodyScroll; }
        }

        public Panel PopupLayer()
        {
            return Win.Content as Panel ?? ((Win.Content as Border) != null ? (Win.Content as Border).Child as Panel : null);
        }

        public string GlobalSearch()
        {
            try
            {
                return F<TextBox>("TxtSearch").Text ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        private void SyncToolbar()
        {
            MsmDomainInfo info = Info;
            syncing = true;
            try
            {
                foreach (var pair in new[] { Tuple.Create("pipe", "BtnTabPipe"), Tuple.Create("duct", "BtnTabDuct"), Tuple.Create("cont", "BtnTabCont"), Tuple.Create("ws", "BtnTabWs") })
                {
                    var style = Win.TryFindResource(pair.Item1 == domain ? "BtnTabActive" : "BtnTab") as Style;
                    if (style != null) F<FrameworkElement>(pair.Item2).Style = style;
                }
                F<CheckBox>("ChkSplitSystem").Content = info.SystemWord;
                F<CheckBox>("ChkSplitType").Content = info.TypeWord;
                F<CheckBox>("ChkSplitSystem").IsChecked = MsmCore.ToBool(Settings.Get("split_system"));
                F<CheckBox>("ChkSplitType").IsChecked = MsmCore.ToBool(Settings.Get("split_type"));
                F<CheckBox>("ChkSplitSize").IsChecked = MsmCore.ToBool(Settings.Get("split_size"));
                MsmUi.Fill(F<ComboBox>("CmbScope"), MsmSettingsDialog.Scopes, Settings.Get("scope"));
                F<CheckBox>("ChkIssuesOnly").IsChecked = MsmCore.ToBool(Settings.Get("issues_only"));
                F<TextBlock>("ChangeTypeLabel").Text = "Change " + info.TypeWord;
                bool cont = domain == "cont", ws = domain == "ws";
                F<UIElement>("BtnResize").Visibility = cont ? Visibility.Visible : Visibility.Collapsed;
                F<UIElement>("BtnReapply").Visibility = domain == "pipe" || domain == "duct" ? Visibility.Visible : Visibility.Collapsed;
                F<UIElement>("BtnService").Visibility = cont ? Visibility.Visible : Visibility.Collapsed;
                F<CheckBox>("ChkNest").IsChecked = MsmCore.ToBool(Settings.Get("nest_systems"));
                F<UIElement>("ChkMultiType").Visibility = cont ? Visibility.Visible : Visibility.Collapsed;
                F<CheckBox>("ChkMultiType").IsChecked = cont && MsmCore.ToBool(Settings.Get("multi_type_only"));
                Visibility shown = Visibility.Visible, hidden = Visibility.Collapsed;
                F<UIElement>("DisciplineTools").Visibility = ws ? hidden : shown;
                F<UIElement>("DisciplineTools2").Visibility = ws ? hidden : shown;
                F<UIElement>("WsTools").Visibility = ws ? shown : hidden;
                F<UIElement>("WsTools2").Visibility = ws ? shown : hidden;
                MsmUi.Fill(F<ComboBox>("CmbWsGrouping"), MsmCore.WsGroupings, Settings.Get("ws_grouping", "type"));
                F<CheckBox>("ChkMixedOnly").IsChecked = MsmCore.ToBool(Settings.Get("ws_mixed_only"));
                F<UIElement>("FooterMain").Visibility = ws ? hidden : shown;
                F<UIElement>("FooterWs").Visibility = ws ? shown : hidden;
                F<UIElement>("FooterIsolate").Visibility = ws ? hidden : shown;
                F<UIElement>("FooterWs2").Visibility = ws ? shown : hidden;
                F<UIElement>("BtnApplyWs").Visibility = ws ? shown : hidden;
                foreach (string chip in new[] { "BtnChecks", "BtnExport", "BtnSettings" }) F<UIElement>(chip).Visibility = ws ? hidden : shown;
                F<TextBox>("TxtSearch").Tag = ws ? "Search every system..." : "Search every service...";
                F<FrameworkElement>("CmbPipeType").ToolTip = "The " + info.TypeWord.ToLowerInvariant() + " to change the selected rows to";
                PaintChecksSwitch();
            }
            finally
            {
                syncing = false;
            }
        }

        private void SwitchTab(string target)
        {
            if (target == domain || !MsmCore.Domains.Contains(target)) return;
            try
            {
                Tab.Scroll = bodyScroll.VerticalOffset;
            }
            catch (Exception)
            {
            }
            Tab.TypePick = F<ComboBox>("CmbPipeType").SelectedItem;
            domain = target;
            baseSettings["active_tab"] = target;
            Save();
            SyncToolbar();
            ShowTab();
        }

        private void ShowTab()
        {
            if (Snapshot == null || Tab.ReadFrom != DocKey())
            {
                Reload();
                return;
            }
            var host = F<Panel>("GroupsHost");
            host.Children.Clear();
            stickySection = null;
            F<UIElement>("StickyHeader").Visibility = Visibility.Collapsed;
            if (Tab.Outers.Count > 0)
            {
                foreach (Outer outer in Tab.Outers) host.Children.Add(outer.Expander);
                foreach (MsmSection section in Sections) section.Refresh();
            }
            else
            {
                foreach (MsmSection section in Sections)
                {
                    host.Children.Add(section.Expander);
                    section.Refresh();
                }
            }
            F<UIElement>("EmptyText").Visibility = Sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            syncing = true;
            try
            {
                if (domain == "ws") FillWorksets();
                FillPipeTypes();
                object pick = Tab.TypePick;
                if (pick != null && Snapshot.Types.Any(t => t.Key == (pick as string))) F<ComboBox>("CmbPipeType").SelectedItem = pick;
            }
            finally
            {
                syncing = false;
            }
            OnSelectionChanged();
            double? offset = Tab.Scroll;
            if (offset != null) MsmUi.Later(Win, () => bodyScroll.ScrollToVerticalOffset(offset.Value));
            SetStatus(ReadSummary());
        }

        private string ReadSummary()
        {
            if (domain == "ws")
            {
                MsmSnapshot snap = Snapshot;
                if (snap == null || !snap.Workshared) return "This model is not workshared - there are no worksets to assign.";
                int systems = snap.Systems.Count;
                return systems + " system" + (systems == 1 ? "" : "s") + " under " + Sections.Count + " system type" + (Sections.Count == 1 ? "" : "s") + ", " +
                       snap.Worksets.Count + " worksets. Select systems or whole system types, pick a workset, Assign, then Apply.";
            }
            int count = Snapshot != null ? Snapshot.Records.Count : 0;
            int groups = Sections.Count;
            string scope = Settings.Get("scope") == "view" ? "in the active view" : "in the project";
            return count + " " + NounFor(count) + " " + scope + ", " + groups + " service type" + (groups == 1 ? "" : "s") +
                   ". Select rows, then isolate or change their type.";
        }

        // ---------------- busy and the watchdog

        private void SetBusy(bool flag, string text = null, bool watch = true)
        {
            busy = flag;
            busySince = flag ? DateTime.Now : (DateTime?)null;
            busyWhat = flag ? text ?? "" : "";
            if (flag && watch) StartWatchdog();
            try
            {
                Win.IsHitTestVisible = !flag;
                F<FrameworkElement>("ProgressFill").Width = flag ? Win.ActualWidth : 0;
            }
            catch (Exception)
            {
            }
            if (!string.IsNullOrEmpty(text)) SetStatus(text);
        }

        private void RevitStarted()
        {
            busySince = null;
            try
            {
                if (watchdog != null) watchdog.Stop();
            }
            catch (Exception)
            {
            }
        }

        private void StartWatchdog()
        {
            if (watchdog == null)
            {
                watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                watchdog.Tick += OnWatchdog;
            }
            watchdog.Start();
        }

        private void OnWatchdog(object sender, EventArgs args)
        {
            try
            {
                if (!busy || busySince == null)
                {
                    watchdog.Stop();
                    return;
                }
                double waited = (DateTime.Now - busySince.Value).TotalSeconds;
                if (waited < MsmCore.BusyTimeoutS) return;
                watchdog.Stop();
                Dbg("watchdog", "freed", "", (busyWhat.Length > 0 ? busyWhat : "a request") + " not started by Revit after " + waited.ToString("0") + "s - window freed");
                SetBusy(false);
                SetStatus("Revit had not started the last request after " + waited.ToString("0") + "s - it starts when Revit is idle (finish any command or " +
                          "dialog in Revit). The window is free again.", true);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Queue a job; modal runs it straight away (the window blocks the command, so API calls are allowed).</summary>
        private string Run(Action<UIApplication, MsmJob> job, Action<MsmJob> done)
        {
            Action<MsmJob> back = result => MsmUi.Later(Win, () => done(result));
            if (modal)
            {
                RevitStarted();
                MsmOps.RunJob(uiapp, job, back);
                return "Direct";
            }
            return runner.Run(job, back);
        }

        // ---------------- theme

        private void PaintThemeLabel()
        {
            F<TextBlock>("ThemeLabel").Text = MsmUi.Label(Settings.Get("theme"));
        }

        private void CycleTheme()
        {
            Settings["theme"] = MsmUi.NextMode(Settings.Get("theme"));
            MsmUi.Apply(Win, Settings["theme"]);
            PaintThemeLabel();
            Save();
        }

        // ---------------- reading

        private View ActiveView()
        {
            try
            {
                return uiapp.ActiveUIDocument.ActiveView;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private string DocKey()
        {
            try
            {
                Document doc = uiapp.ActiveUIDocument.Document;
                return doc.Title + "|" + doc.PathName;
            }
            catch (Exception)
            {
                return "";
            }
        }

        private bool SameDocument()
        {
            if (DocKey() == Tab.ReadFrom) return true;
            SetStatus("A different model is active now - press Refresh (F5) to read it.", true);
            return false;
        }

        private void Reload()
        {
            var clock = Stopwatch.StartNew();
            Document doc = uiapp.ActiveUIDocument.Document;
            ViewState kept = CaptureViewState();
            Tab.ReadFrom = DocKey();
            View view = Settings.Get("scope") == "view" ? ActiveView() : null;
            SetStatus("Reading " + NounFor(2) + "...");
            Tab.SystemColours = null;
            Tab.TypeColours = null;
            if (domain == "ws")
            {
                Snapshot = MsmModel.ReadWorksets(doc, new MsmSettings(baseSettings, "cont"));
                FillWorksets();
            }
            else
            {
                Snapshot = MsmModel.Read(doc, Settings, view, domain);
            }
            FillViews();
            syncing = true;
            try
            {
                FillPipeTypes();
            }
            finally
            {
                syncing = false;
            }
            BuildSections(kept, false);
            SetStatus(ReadSummary());
            Log(domain + ": read " + Snapshot.Records.Count + " " + NounFor(2) + ", " + Sections.Count + " groups");
            if (debug && domain == "ws")
            {
                Dbg("read", "worksets", "", Snapshot.Systems.Count + " systems, " + Snapshot.Worksets.Count + " worksets, workshared " + Snapshot.Workshared + ", " +
                                             clock.Elapsed.TotalSeconds.ToString("0.00") + "s");
            }
            else if (debug)
            {
                List<MsmRecord> records = Snapshot.Records;
                int flagged = Sections.Sum(s => s.Rows.Count(r => r.Flag));
                Dbg("read", "done", "", records.Count + " " + NounFor(records.Count) + ", " + Snapshot.Types.Count + " types, " + Sections.Count + " groups, " +
                                        flagged + " flagged rows, scope " + Settings.Get("scope") + ", " + clock.Elapsed.TotalSeconds.ToString("0.00") + "s");
                bool first = !Tab.Sampled;
                Tab.Sampled = true;
                if (first)
                    foreach (MsmRecord r in records.Take(40))
                        Dbg("read", "sample", r.Id.ToString(), "kind=" + r.Kind + "; system=" + r.System + "; system_type=" + r.SystemType + "; ptype=" + r.Ptype +
                                                               "; size_text=" + r.SizeText + "; open_ends=" + r.OpenEnds + "; mismatch=" + r.Mismatch +
                                                               "; size_ok=" + (r.SizeOk.HasValue ? r.SizeOk.Value.ToString() : "None") +
                                                               (r.HasSystem.HasValue ? "; has_system=" + r.HasSystem.Value : "") + "; system_id=" + r.SystemId);
            }
            AnnounceKept();
        }

        private void FillViews()
        {
            var combo = F<ComboBox>("CmbView");
            viewChoices = new List<KeyValuePair<string, long>> { new KeyValuePair<string, long>(MsmCore.DefaultViewLabel, 0) };
            viewChoices.AddRange(Snapshot.Views3d);
            string last = Settings.Get("last_view", "");
            combo.Items.Clear();
            int chosen = 0;
            for (int i = 0; i < viewChoices.Count; i++)
            {
                combo.Items.Add(viewChoices[i].Key);
                if (viewChoices[i].Key == last) chosen = i;
            }
            combo.SelectedIndex = chosen;
        }

        private bool FillPipeTypes()
        {
            var combo = F<ComboBox>("CmbPipeType");
            object previous = combo.SelectedItem;
            string text = F<TextBox>("TxtTypeSearch").Text ?? "";
            bool matched;
            typeChoices = MsmCore.FilterChoices(Snapshot.Types, text, out matched);
            combo.Items.Clear();
            foreach (var choice in typeChoices) combo.Items.Add(choice.Key);
            var names = typeChoices.Select(t => t.Key).ToList();
            if (previous != null && names.Contains(previous as string)) combo.SelectedItem = previous;
            else if (typeChoices.Count == 1 && text.Trim().Length > 0) combo.SelectedIndex = 0;
            else combo.SelectedIndex = -1;
            return matched;
        }

        private void OnTypeSearch()
        {
            if (Snapshot == null || domain == "ws") return;
            string text = (F<TextBox>("TxtTypeSearch").Text ?? "").Trim();
            bool matched = FillPipeTypes();
            if (!matched) SetStatus("No type holds '" + text + "' - showing them all.", true);
            else if (text.Length > 0) SetStatus(typeChoices.Count + " type" + (typeChoices.Count == 1 ? "" : "s") + " match '" + text + "'.");
            OnSelectionChanged();
        }

        private void BuildSections(ViewState kept = null, bool announce = true)
        {
            if (kept == null) kept = CaptureViewState();
            var expanded = new HashSet<string>(MsmCore.SplitList(Settings.Get("expanded")));
            var host = F<Panel>("GroupsHost");
            host.Children.Clear();
            Sections = new List<MsmSection>();
            Tab.Outers = new List<Outer>();
            stickySection = null;
            F<UIElement>("StickyHeader").Visibility = Visibility.Collapsed;
            if (domain == "ws")
            {
                BuildWorksetSections(kept, expanded, host, announce);
                return;
            }
            Dictionary<string, List<MsmRow>> groups = MsmCore.BuildGroups(
                Snapshot.Records, Settings.Get("group_by"), MsmCore.ToBool(Settings.Get("split_system")), MsmCore.ToBool(Settings.Get("split_type")),
                MsmCore.ToBool(Settings.Get("split_size")), MsmCore.DecodeStandards(Settings.Get("standards")), MsmCore.EnabledChecks(Settings, domain), domain);
            var notes = new Dictionary<string, string>();
            var parts = new Dictionary<string, List<KeyValuePair<string, int>>>();
            var multi = new HashSet<string>();
            bool multiOnly = false;
            if (domain == "cont")
            {
                Dictionary<string, Dictionary<string, int>> byGroup = MsmCore.TypesByGroup(Snapshot.Records, Settings.Get("group_by"));
                multi = MsmCore.MultiTypeGroups(byGroup);
                multiOnly = MsmCore.ToBool(Settings.Get("multi_type_only"));
                Dictionary<string, int> colours = TypeColoursNow();
                foreach (var pair in byGroup)
                {
                    notes[pair.Key] = TypeSummary(pair.Value);
                    parts[pair.Key] = MsmCore.SummaryParts(pair.Value, colours);
                }
                F<CheckBox>("ChkMultiType").Content = "Only service types using more than one type (" + multi.Count + ")";
            }
            bool nest = MsmCore.ToBool(Settings.Get("nest_systems")) && MsmCore.ToBool(Settings.Get("split_system"));
            foreach (string name in MsmCore.GroupOrder(groups.Keys))
            {
                if (multiOnly && !multi.Contains(name)) continue;
                string note;
                if (!notes.TryGetValue(name, out note)) note = "";
                List<KeyValuePair<string, int>> part;
                parts.TryGetValue(name, out part);
                if (nest)
                {
                    BuildNestedService(host, name, groups[name], expanded, note, domain == "cont" ? part : null, multi.Contains(name));
                    continue;
                }
                var section = new MsmSection(this, name, groups[name], expanded.Contains(name), null, note, MsmCore.DefaultSort(domain),
                                             multi.Contains(name) ? "Orange" : "Blue", domain == "cont" ? part : null);
                host.Children.Add(section.Expander);
                Sections.Add(section);
            }
            var empty = F<TextBlock>("EmptyText");
            empty.Visibility = Sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text = multiOnly && groups.Count > 0 ? "Every service type uses a single type." : "No " + NounFor(2) + " found.";
            RestoreViewState(kept);
            OnSelectionChanged();
            if (announce) AnnounceKept();
        }

        private static string TypeSummary(Dictionary<string, int> counts)
        {
            var items = counts.OrderBy(p => -p.Value).ThenBy(p => new NatKey(p.Key)).ToList();
            if (items.Count == 0) return "";
            var parts = items.Select(p => MsmCore.ShortType(p.Key) + " ×" + p.Value).ToList();
            if (items.Count == 1) return "Type: " + parts[0];
            return items.Count + " types: " + string.Join(" · ", parts);
        }

        // ---------------- System No folds

        private void BuildNestedService(Panel host, string service, List<MsmRow> rows, HashSet<string> expanded, string note,
                                        List<KeyValuePair<string, int>> noteParts, bool multi)
        {
            var outer = new Expander { IsExpanded = expanded.Contains(service), Margin = new Thickness(0, 0, 0, 6) };
            var holder = new StackPanel { Margin = new Thickness(18, 2, 0, 4) };
            outer.Content = holder;
            var made = new List<MsmSection>();
            Dictionary<string, int> colours = SystemColours();
            foreach (var pair in MsmCore.NestBySystem(rows))
            {
                string key = MsmCore.NestedName(service, pair.Key);
                int colour;
                string accent = colours.TryGetValue(pair.Key, out colour) ? "Type" + colour : null;
                var section = new MsmSection(this, key, pair.Value, expanded.Contains(key), null, "", MsmCore.DefaultSort(domain), "Blue", null,
                                             string.IsNullOrEmpty(pair.Key) ? MsmCore.Unassigned : pair.Key, accent) { Outer = outer };
                holder.Children.Add(section.Expander);
                Sections.Add(section);
                made.Add(section);
            }
            outer.Header = ServiceHeader(service, made, note, noteParts, multi);
            outer.Expanded += (s, a) => OnExpandChanged();
            outer.Collapsed += (s, a) => OnExpandChanged();
            host.Children.Add(outer);
            Tab.Outers.Add(new Outer { Title = service, Expander = outer, Made = made });
        }

        private Button HeaderButton(string text, string tip, List<MsmSection> sections, bool state)
        {
            var button = new Button { Content = text, Padding = new Thickness(10, 1, 10, 1), MinHeight = 24, FontSize = 11.5, Margin = new Thickness(6, 0, 0, 0), ToolTip = tip };
            button.Click += (s, a) => Safe(() => OpenSections(sections, state), "Open or close");
            DockPanel.SetDock(button, Dock.Right);
            return button;
        }

        private FrameworkElement ServiceHeader(string service, List<MsmSection> sections, string note, List<KeyValuePair<string, int>> noteParts, bool multi)
        {
            var rows = sections.SelectMany(s => s.Rows).ToList();
            int elements = rows.Sum(r => r.Count);
            int flagged = rows.Count(r => r.Flag);
            var panel = new DockPanel { LastChildFill = false };
            panel.Children.Add(HeaderButton("Close all", "Close every system number under " + service, sections, false));
            panel.Children.Add(HeaderButton("Open all", "Open every system number under " + service, sections, true));
            if ((noteParts != null && noteParts.Count > 0) || !string.IsNullOrEmpty(note))
            {
                var summary = new TextBlock
                {
                    FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
                    MaxWidth = 520, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = note,
                };
                if (noteParts != null && noteParts.Count > 0)
                {
                    foreach (var part in noteParts)
                    {
                        var run = new Run(part.Key);
                        MsmSection.Res(run, TextElement.ForegroundProperty, part.Value >= 0 ? "Type" + part.Value : "Muted");
                        summary.Inlines.Add(run);
                    }
                }
                else
                {
                    summary.Text = note;
                    MsmSection.Res(summary, TextBlock.ForegroundProperty, multi ? "Orange" : "Blue");
                }
                DockPanel.SetDock(summary, Dock.Right);
                panel.Children.Add(summary);
            }
            var name = new TextBlock { Text = service, FontSize = 14.5, FontWeight = FontWeights.Bold };
            MsmSection.Res(name, TextBlock.ForegroundProperty, "Text");
            panel.Children.Add(name);
            var count = new TextBlock
            {
                Text = "   " + sections.Count + " system" + (sections.Count == 1 ? "" : "s") + " · " + elements + " " + NounFor(elements),
                VerticalAlignment = VerticalAlignment.Center,
            };
            MsmSection.Res(count, TextBlock.ForegroundProperty, "Muted");
            panel.Children.Add(count);
            if (flagged > 0)
            {
                var flag = new TextBlock
                {
                    Text = "   " + flagged + " row" + (flagged == 1 ? "" : "s") + " need" + (flagged == 1 ? "s" : "") + " a look", FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                MsmSection.Res(flag, TextBlock.ForegroundProperty, "Red");
                panel.Children.Add(flag);
            }
            return panel;
        }

        private void OnNest()
        {
            Settings["nest_systems"] = MsmCore.FromBool(F<CheckBox>("ChkNest").IsChecked == true);
            Save();
            BuildSections();
        }

        // ---------------- the Workset Assigner

        private Dictionary<int, string> WorksetNames()
        {
            var output = new Dictionary<int, string>();
            foreach (var pair in Snapshot.Worksets ?? new List<KeyValuePair<string, int>>()) output[pair.Value] = pair.Key;
            return output;
        }

        private bool FillWorksets()
        {
            var combo = F<ComboBox>("CmbWorkset");
            object previous = combo.SelectedItem;
            string text = F<TextBox>("TxtWorksetSearch").Text ?? "";
            bool matched;
            wsChoices = MsmCore.FilterChoices(Snapshot.Worksets, text, out matched);
            combo.Items.Clear();
            foreach (var choice in wsChoices) combo.Items.Add(choice.Key);
            var names = wsChoices.Select(t => t.Key).ToList();
            if (previous != null && names.Contains(previous as string)) combo.SelectedItem = previous;
            else if (wsChoices.Count == 1 && text.Trim().Length > 0) combo.SelectedIndex = 0;
            return matched;
        }

        private void OnWorksetSearch()
        {
            if (Snapshot == null || domain != "ws") return;
            string text = F<TextBox>("TxtWorksetSearch").Text ?? "";
            bool matched = FillWorksets();
            if (!matched) SetStatus("No workset holds '" + text.Trim() + "' - showing them all.", true);
            else if (text.Trim().Length > 0) SetStatus(wsChoices.Count + " workset" + (wsChoices.Count == 1 ? "" : "s") + " match '" + text.Trim() + "'.");
            OnSelectionChanged();
        }

        private void BuildWorksetSections(ViewState kept, HashSet<string> expanded, Panel host, bool announce)
        {
            MsmSnapshot snap = Snapshot;
            Dictionary<string, int> pending = tabs["ws"].Pending;
            string grouping = Settings.Get("ws_grouping", "type");
            bool mixedOnly = MsmCore.ToBool(Settings.Get("ws_mixed_only"));
            var tree = MsmCore.WorksetTree(snap.Systems, pending, WorksetNames(), grouping, mixedOnly);
            Tab.Outers = new List<Outer>();
            foreach (var discipline in tree)
            {
                var outer = new Expander { IsExpanded = expanded.Contains(discipline.Key), Margin = new Thickness(0, 0, 0, 6) };
                var holder = new StackPanel { Margin = new Thickness(18, 2, 0, 4) };
                outer.Content = holder;
                var made = new List<MsmSection>();
                foreach (MsmCore.WsSection ws in discipline.Value)
                {
                    MsmSection section = grouping == "discipline"
                        ? new MsmSection(this, ws.Name, ws.Rows, true, MsmCore.WsFieldsFlat, "",
                                         new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>("system_type", false), new KeyValuePair<string, bool>("system", false) })
                        : new MsmSection(this, ws.Name, ws.Rows, expanded.Contains(ws.Name), MsmCore.WsFields, "Type on: " + ws.Note);
                    section.Outer = outer;
                    holder.Children.Add(section.Expander);
                    Sections.Add(section);
                    made.Add(section);
                }
                outer.Header = DisciplineHeader(discipline.Key, made, grouping);
                outer.Expanded += (s, a) => OnExpandChanged();
                outer.Collapsed += (s, a) => OnExpandChanged();
                host.Children.Add(outer);
                Tab.Outers.Add(new Outer { Title = discipline.Key, Expander = outer, Made = made });
            }
            F<CheckBox>("ChkMixedOnly").Content = "Only systems on more than one workset (" + MsmCore.MixedCount(snap.Systems) + ")";
            var empty = F<TextBlock>("EmptyText");
            empty.Visibility = Sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!snap.Workshared) empty.Text = "This model is not workshared - there are no worksets to assign.";
            else if (mixedOnly) empty.Text = "No system is on more than one workset.";
            else empty.Text = "No systems found.";
            RestoreViewState(kept);
            OnSelectionChanged();
            if (announce) AnnounceKept();
        }

        private FrameworkElement DisciplineHeader(string title, List<MsmSection> sections, string grouping)
        {
            var rows = sections.SelectMany(s => s.Rows).ToList();
            int mixed = rows.Count(r => r.Mixed);
            var panel = new DockPanel { LastChildFill = false };
            panel.Children.Add(HeaderButton("Close all", "Close every system type under " + title, sections, false));
            panel.Children.Add(HeaderButton("Open all", "Open every system type under " + title, sections, true));
            var name = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.Bold };
            MsmSection.Res(name, TextBlock.ForegroundProperty, "Blue");
            panel.Children.Add(name);
            var count = new TextBlock
            {
                Text = "   " + rows.Count + " system" + (rows.Count == 1 ? "" : "s") +
                       (grouping == "discipline" ? "" : " · " + sections.Count + " system type" + (sections.Count == 1 ? "" : "s")),
                VerticalAlignment = VerticalAlignment.Center,
            };
            MsmSection.Res(count, TextBlock.ForegroundProperty, "Muted");
            panel.Children.Add(count);
            if (mixed > 0)
            {
                var flag = new TextBlock { Text = "   " + mixed + " on more than one workset", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                MsmSection.Res(flag, TextBlock.ForegroundProperty, "Red");
                panel.Children.Add(flag);
            }
            return panel;
        }

        private void OpenSections(List<MsmSection> sections, bool state)
        {
            foreach (MsmSection section in sections)
            {
                section.Expander.IsExpanded = state;
                if (state && section.Outer != null) section.Outer.IsExpanded = true;
            }
            OnExpandChanged();
        }

        private void OnMultiType()
        {
            bool state = F<CheckBox>("ChkMultiType").IsChecked == true;
            Settings["multi_type_only"] = MsmCore.FromBool(state);
            Save();
            BuildSections();
            if (state)
            {
                int count = Sections.Count;
                SetStatus(count > 0
                    ? count + " service type" + (count == 1 ? "" : "s") + " use more than one type - each heading lists them."
                    : "Every service type uses a single type.");
            }
        }

        private void OnWsGrouping()
        {
            string grouping = MsmUi.Picked(F<ComboBox>("CmbWsGrouping"), MsmCore.WsGroupings);
            if (grouping == Settings.Get("ws_grouping")) return;
            Settings["ws_grouping"] = grouping;
            Save();
            BuildSections();
        }

        private void OnMixedOnly()
        {
            bool state = F<CheckBox>("ChkMixedOnly").IsChecked == true;
            Settings["ws_mixed_only"] = MsmCore.FromBool(state);
            Save();
            BuildSections();
            if (!state) return;
            foreach (Outer outer in Tab.Outers)
            {
                outer.Expander.IsExpanded = true;
                foreach (MsmSection section in outer.Made) section.Expander.IsExpanded = true;
            }
            int count = Sections.Sum(s => s.Rows.Count);
            SetStatus(count > 0
                ? count + " system" + (count == 1 ? "" : "s") + " on more than one workset - select them, pick the right workset, Assign, then Apply."
                : "No system is on more than one workset.");
        }

        private void PaintPending()
        {
            Dictionary<string, int> pending = tabs["ws"].Pending;
            int count = pending.Count;
            F<TextBlock>("PendingText").Text = count == 0 ? "Nothing staged" : count + " system" + (count == 1 ? "" : "s") + " staged - not written until Apply";
            F<UIElement>("BtnClearAll").IsEnabled = count > 0;
            F<UIElement>("BtnApplyWs").IsEnabled = count > 0;
            F<ContentControl>("BtnApplyWs").Content = count > 0 ? "Apply (" + count + ")" : "Apply";
        }

        // ---------------- the frozen system type heading

        private List<Tuple<double, double, bool>> SectionExtents()
        {
            var output = new List<Tuple<double, double, bool>>();
            foreach (MsmSection section in Sections)
            {
                try
                {
                    Expander expander = section.Expander;
                    if (!expander.IsVisible || (section.Outer != null && !section.Outer.IsExpanded))
                    {
                        output.Add(Tuple.Create(double.PositiveInfinity, double.PositiveInfinity, false));
                        continue;
                    }
                    double top = expander.TranslatePoint(new Point(0, 0), bodyScroll).Y;
                    output.Add(Tuple.Create(top, top + expander.ActualHeight, expander.IsExpanded));
                }
                catch (Exception)
                {
                    output.Add(Tuple.Create(double.PositiveInfinity, double.PositiveInfinity, false));
                }
            }
            return output;
        }

        private void StickyColumns(MsmSection section)
        {
            var host = F<Panel>("StickyColumns");
            double gridX = 0.0;
            try
            {
                gridX = section.Grid.TranslatePoint(new Point(0, 0), bodyScroll).X;
            }
            catch (Exception)
            {
            }
            var columns = new List<KeyValuePair<string, double>>();
            for (int i = 0; i < section.Fields.Length && i < section.Grid.Columns.Count; i++)
            {
                DataGridColumn column = section.Grid.Columns[i];
                if (column.Visibility != Visibility.Visible) continue;
                columns.Add(new KeyValuePair<string, double>(section.Fields[i], column.ActualWidth));
            }
            string signature = section.GetHashCode() + "|" + Math.Round(gridX) + "|" + string.Join(",", columns.Select(c => c.Key + ":" + Math.Round(c.Value))) + "|" +
                               string.Join(",", section.SortStack.Select(s => s.Key + (s.Value ? "-" : "+")));
            if (signature == stickySignature) return;
            stickySignature = signature;
            host.Children.Clear();
            host.Margin = new Thickness(Math.Max(0.0, gridX - 15.0), 6, 0, 0);
            foreach (var pair in columns)
            {
                string colour;
                string text = section.HeaderText(pair.Key, out colour);
                var cell = new Border { Width = Math.Max(0.0, pair.Value), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 2, 4, 2) };
                if (colour != null) MsmSection.Res(cell, Border.BorderBrushProperty, colour);
                var label = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
                MsmSection.Res(label, TextBlock.ForegroundProperty, colour ?? "Muted");
                cell.Child = label;
                cell.Cursor = Cursors.Hand;
                string title;
                cell.ToolTip = "Sort by " + (FieldTitlesNow().TryGetValue(pair.Key, out title) ? title : pair.Key) + " - Shift adds a level";
                string field = pair.Key;
                cell.MouseLeftButtonUp += (s, a) =>
                {
                    try
                    {
                        a.Handled = true;
                        section.SortBy(field, RevoChrome.ShiftDown());
                        UpdateSticky(true);
                    }
                    catch (Exception error)
                    {
                        ReportError("Sorting", error);
                    }
                };
                host.Children.Add(cell);
            }
        }

        public void UpdateSticky(bool force)
        {
            if (force)
            {
                stickySignature = null;
                stickySection = null;
            }
            var header = F<FrameworkElement>("StickyHeader");
            List<Tuple<double, double, bool>> extents = SectionExtents();
            var shown = extents.Select((e, i) => Tuple.Create(i, e)).Where(p => !double.IsPositiveInfinity(p.Item2.Item1)).ToList();
            double height = header.ActualHeight > 0 ? header.ActualHeight : StickyHeight;
            double push;
            int index = MsmCore.StickyPick(shown.Select(p => p.Item2).ToList(), height, out push);
            if (index < 0)
            {
                header.Visibility = Visibility.Collapsed;
                stickySection = null;
                return;
            }
            MsmSection section = Sections[shown[index].Item1];
            if (stickySection != section)
            {
                stickySection = section;
                string title = section.Name;
                int at = title.IndexOf(" · ", StringComparison.Ordinal);
                if (at >= 0) title = title.Substring(0, at) + "  ›  " + title.Substring(at + 3);
                F<TextBlock>("StickyTitle").Text = title;
                F<TextBlock>("StickyNote").Text = section.Note ?? "";
                F<TextBlock>("StickyCount").Text = section.CountTextNow;
                F<TextBlock>("StickyFlag").Text = section.FlagTextNow;
            }
            StickyColumns(section);
            header.Margin = new Thickness(1, push, 14, 0);
            header.Visibility = Visibility.Visible;
        }

        private void OnStickyClick(object sender, MouseButtonEventArgs args)
        {
            try
            {
                MsmSection section = stickySection;
                if (section == null) return;
                double top = section.Expander.TranslatePoint(new Point(0, 0), bodyScroll).Y;
                bodyScroll.ScrollToVerticalOffset(Math.Max(0.0, bodyScroll.VerticalOffset + top));
            }
            catch (Exception)
            {
            }
        }

        // ---------------- keeping the selection through a refresh

        private ViewState CaptureViewState()
        {
            if (Sections == null || Sections.Count == 0) return null;
            var state = new ViewState { Doc = Tab.ReadFrom, Layout = MsmCore.LayoutSignature(Settings) };
            foreach (MsmSection section in Sections)
            {
                List<MsmRow> rows = section.SelectedRows();
                foreach (MsmRow row in rows) state.Keys.Add(row.Key);
                state.Ids.UnionWith(MsmCore.SelectedIds(rows));
                state.Sections[section.Name] = section.GetState();
            }
            try
            {
                state.Scroll = bodyScroll.VerticalOffset;
            }
            catch (Exception)
            {
            }
            return state;
        }

        private void RestoreViewState(ViewState state)
        {
            keptNote = "";
            if (state == null || state.Doc != Tab.ReadFrom) return;
            bool sameLayout = state.Layout == MsmCore.LayoutSignature(Settings);
            var chosen = new Dictionary<MsmSection, List<string>>();
            var loosened = new HashSet<string>();
            bool searchHides = false;
            foreach (MsmSection section in Sections)
            {
                List<MsmRow> rows = MsmCore.RowsToReselect(section.Rows, state.Keys, state.Ids);
                MsmSection.State saved = null;
                if (sameLayout) state.Sections.TryGetValue(section.Name, out saved);
                Dictionary<string, string> keywords = saved != null ? saved.Keywords : new Dictionary<string, string>();
                Dictionary<string, HashSet<string>> ticks = saved != null ? saved.Ticks : new Dictionary<string, HashSet<string>>();
                if (rows.Count > 0)
                {
                    List<string> fields;
                    bool hides;
                    MsmCore.LoosenFor(rows, keywords, ticks, GlobalSearch(), out keywords, out ticks, out fields, out hides);
                    foreach (string f in fields)
                    {
                        string title;
                        loosened.Add((FieldTitlesNow().TryGetValue(f, out title) ? title : f) + " (" + section.Name + ")");
                    }
                    searchHides = searchHides || hides;
                }
                if (saved != null || rows.Count > 0) section.ApplyState(saved != null ? saved.Sort : null, keywords, ticks);
                if (rows.Count > 0) chosen[section] = rows.Select(r => r.Key).ToList();
            }
            bool issuesHide = false;
            if (IssuesOnly())
                foreach (MsmSection section in Sections)
                    if (MsmCore.RowsToReselect(section.Rows, state.Keys, state.Ids).Any(r => !r.Flag))
                    {
                        issuesHide = true;
                        break;
                    }
            if (issuesHide) SetIssuesOnly(false, false);
            if (searchHides)
            {
                try
                {
                    F<TextBox>("TxtSearch").Text = "";
                }
                catch (Exception)
                {
                }
            }
            if (searchHides || issuesHide)
                foreach (MsmSection section in Sections) section.Refresh();
            int rowsKept = 0;
            foreach (var pair in chosen)
            {
                try
                {
                    pair.Key.Expander.IsExpanded = true;
                    if (pair.Key.Outer != null) pair.Key.Outer.IsExpanded = true;
                }
                catch (Exception)
                {
                }
                rowsKept += pair.Key.SelectKeys(pair.Value);
            }
            double? offset = state.Scroll;
            if (offset != null) MsmUi.Later(Win, () => bodyScroll.ScrollToVerticalOffset(offset.Value));
            if (state.Ids.Count == 0 && state.Keys.Count == 0) return;
            string note = "Selection kept: " + rowsKept + " row" + (rowsKept == 1 ? "" : "s") + ".";
            var found = new HashSet<long>();
            foreach (MsmSection section in Sections) found.UnionWith(MsmCore.SelectedIds(section.SelectedRows()));
            int gone = state.Ids.Count(i => !found.Contains(i));
            if (gone > 0) note += " " + gone + " selected " + NounFor(gone) + " no longer here.";
            if (loosened.Count > 0) note += " Filters widened to show it: " + string.Join(", ", loosened.OrderBy(l => l, StringComparer.Ordinal)) + ".";
            if (searchHides) note += " Search cleared - it hid the selection.";
            if (issuesHide) note += " Issues only switched off - it hid the selection.";
            keptNote = note;
        }

        private void AnnounceKept()
        {
            if (string.IsNullOrEmpty(keptNote)) return;
            try
            {
                var status = F<TextBlock>("StatusText");
                status.Text = (status.Text + "  " + keptNote).Trim();
            }
            catch (Exception)
            {
            }
            Log(keptNote);
        }

        // ---------------- toolbar

        private void OnSearch()
        {
            if (searchTimer == null)
            {
                searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
                searchTimer.Tick += (s, a) => Safe(() =>
                {
                    searchTimer.Stop();
                    foreach (MsmSection section in Sections) section.Refresh();
                    OnSelectionChanged();
                }, "Search");
            }
            searchTimer.Stop();
            searchTimer.Start();
        }

        private void OnSplit()
        {
            Settings["split_system"] = MsmCore.FromBool(F<CheckBox>("ChkSplitSystem").IsChecked == true);
            Settings["split_type"] = MsmCore.FromBool(F<CheckBox>("ChkSplitType").IsChecked == true);
            Settings["split_size"] = MsmCore.FromBool(F<CheckBox>("ChkSplitSize").IsChecked == true);
            Save();
            if (Snapshot != null) BuildSections();
        }

        private void OnScope()
        {
            string scope = MsmUi.Picked(F<ComboBox>("CmbScope"), MsmSettingsDialog.Scopes);
            if (scope == Settings.Get("scope")) return;
            Settings["scope"] = scope;
            Save();
            Reload();
        }

        private void ExpandAll(bool state)
        {
            foreach (MsmSection section in Sections) section.Expander.IsExpanded = state;
            foreach (Outer outer in Tab.Outers) outer.Expander.IsExpanded = state;
            OnExpandChanged();
        }

        public void OnExpandChanged()
        {
            var names = Sections.Where(s => s.Expander.IsExpanded).Select(s => s.Name).ToList();
            names.AddRange(Tab.Outers.Where(o => o.Expander.IsExpanded).Select(o => o.Title));
            Settings["expanded"] = MsmCore.JoinList(names);
            Save();
        }

        private void OnViewPicked()
        {
            object item = F<ComboBox>("CmbView").SelectedItem;
            if (item == null) return;
            Settings["last_view"] = item.ToString();
            Save();
        }

        private void OnKey(object sender, KeyEventArgs args)
        {
            try
            {
                if (args.Key == Key.F5 && !busy)
                {
                    Reload();
                    args.Handled = true;
                }
            }
            catch (Exception error)
            {
                ReportError("Refresh", error);
            }
        }

        // ---------------- checks, standards, issues only

        public bool ChecksOnNow()
        {
            return MsmCore.ChecksOn(Settings);
        }

        public bool IssuesOnly()
        {
            if (domain == "ws") return false;
            return MsmCore.ToBool(Settings.Get("issues_only")) && ChecksOnNow();
        }

        private void PaintChecksSwitch()
        {
            bool on = ChecksOnNow();
            F<TextBlock>("ChecksOnLabel").Text = on ? "Checks on" : "Checks off";
            MsmSection.Res(F<FrameworkElement>("ChecksOnDot"), Border.BackgroundProperty, on ? "Red" : "Muted");
            F<UIElement>("ChkIssuesOnly").IsEnabled = on;
        }

        private int FlaggedRows()
        {
            return Sections.Sum(s => s.Rows.Count(r => r.Flag));
        }

        private static string NeedsALook(int flagged)
        {
            return flagged + " row" + (flagged == 1 ? "" : "s") + " need" + (flagged == 1 ? "s" : "") + " a look";
        }

        private void ToggleChecks()
        {
            Settings["checks_on"] = MsmCore.FromBool(!ChecksOnNow());
            Save();
            PaintChecksSwitch();
            BuildSections();
            if (ChecksOnNow()) SetStatus("Checks on - " + NeedsALook(FlaggedRows()) + ".");
            else SetStatus("Checks off - no rows flagged. Which checks are ticked is kept for when they go back on.");
        }

        private void SetIssuesOnly(bool state, bool refresh = true)
        {
            Settings["issues_only"] = MsmCore.FromBool(state);
            Save();
            var box = F<CheckBox>("ChkIssuesOnly");
            if ((box.IsChecked == true) != state)
            {
                suspendIssues = true;
                try
                {
                    box.IsChecked = state;
                }
                finally
                {
                    suspendIssues = false;
                }
            }
            if (!refresh) return;
            foreach (MsmSection section in Sections) section.Refresh();
            OnSelectionChanged();
        }

        private void OnIssuesOnly()
        {
            if (suspendIssues) return;
            bool state = F<CheckBox>("ChkIssuesOnly").IsChecked == true;
            SetIssuesOnly(state);
            if (!state) return;
            int flagged = FlaggedRows();
            SetStatus(flagged > 0
                ? flagged + " row" + (flagged == 1 ? "" : "s") + " flagged by the checks."
                : "Nothing flagged - every row passes the checks that are switched on.");
        }

        // ---------------- selection

        public void KeepOnly(MsmSection section)
        {
            var counts = Sections.Select(s =>
            {
                try
                {
                    return s.Grid.SelectedItems.Count;
                }
                catch (Exception)
                {
                    return 0;
                }
            }).ToList();
            int active = Sections.IndexOf(section);
            foreach (int index in MsmCore.GroupsToClear(counts, active, false)) Sections[index].ClearSelection();
        }

        private List<MsmRow> SelectedRows()
        {
            return Sections.SelectMany(s => s.SelectedRows()).ToList();
        }

        public void OnSelectionChanged()
        {
            List<MsmRow> rows = SelectedRows();
            List<long> ids = MsmCore.SelectedIds(rows);
            if (domain == "ws")
            {
                int types = rows.Select(r => r.Group).Distinct().Count();
                F<TextBlock>("SelectionText").Text = rows.Count == 0
                    ? "Nothing selected"
                    : rows.Count + " system" + (rows.Count == 1 ? "" : "s") + " · " + ids.Count + " element" + (ids.Count == 1 ? "" : "s") + " · " + types +
                      " system type" + (types == 1 ? "" : "s");
                F<UIElement>("BtnStage").IsEnabled = rows.Count > 0 && F<ComboBox>("CmbWorkset").SelectedIndex >= 0;
                F<UIElement>("BtnUnstage").IsEnabled = rows.Any(r => tabs["ws"].Pending.ContainsKey(r.Key));
                PaintPending();
                return;
            }
            if (rows.Count == 0) F<TextBlock>("SelectionText").Text = "Nothing selected";
            else
            {
                int services = rows.Select(r => r.Group).Distinct().Count();
                F<TextBlock>("SelectionText").Text = rows.Count + " row" + (rows.Count == 1 ? "" : "s") + " · " + ids.Count + " " + NounFor(ids.Count) + " · " +
                                                     services + " service" + (services == 1 ? "" : "s");
            }
            var combo = F<ComboBox>("CmbPipeType");
            if (rows.Count > 0 && combo.SelectedIndex < 0 && Snapshot != null)
            {
                string suggestion = MsmCore.SuggestType(rows, MsmCore.DecodeStandards(Settings.Get("standards")), Snapshot.Types.Select(t => t.Key));
                if (suggestion != null) combo.SelectedItem = suggestion;
            }
            F<UIElement>("BtnIsolate").IsEnabled = ids.Count > 0;
            F<UIElement>("BtnChangeType").IsEnabled = ids.Count > 0 && combo.SelectedIndex >= 0;
            var style = Win.TryFindResource(combo.SelectedIndex >= 0 ? "BtnGreen" : "BtnOrange") as Style;
            var change = F<FrameworkElement>("BtnChangeType");
            if (style != null && change.Style != style) change.Style = style;
            F<UIElement>("BtnResize").IsEnabled = ids.Count > 0 && domain == "cont";
            F<UIElement>("BtnReapply").IsEnabled = ids.Count > 0 && (domain == "pipe" || domain == "duct");
            F<UIElement>("BtnService").IsEnabled = ids.Count > 0 && domain == "cont";
        }

        private long ChosenViewId()
        {
            int index = F<ComboBox>("CmbView").SelectedIndex;
            if (index >= 0 && index < viewChoices.Count) return viewChoices[index].Value;
            return 0;
        }

        public void Show()
        {
            if (modal) Win.ShowDialog();
            else Win.Show();
        }

        public void BringBack()
        {
            try
            {
                WindowDrawer drawer = MsmUi.DrawerFor(Win);
                if (drawer != null && drawer.Parked) drawer.Expand();
                if (Win.WindowState == WindowState.Minimized) Win.WindowState = WindowState.Normal;
                Win.Activate();
            }
            catch (Exception)
            {
            }
        }
    }
}
