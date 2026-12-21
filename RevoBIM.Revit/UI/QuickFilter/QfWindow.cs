using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using RevoBIM.Helpers;
using RevoBIM.Tools.HangerAutomation;
using RevoBIM.Tools.QuickFilter;

using UIApplication = Autodesk.Revit.UI.UIApplication;
using UIDocument = Autodesk.Revit.UI.UIDocument;

namespace RevoBIM.UI.QuickFilter
{
    /// <summary>The tool's chrome configuration and palettes (the house dark slate and light).</summary>
    internal static class QfUi
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "BgBrush", "#3B4453" }, { "CardBrush", "#333B49" }, { "FieldBrush", "#2C3440" },
            { "BarBrush", "#222933" }, { "EdgeBrush", "#515C6B" }, { "WindowEdgeBrush", "#5C6878" },
            { "TextBrush", "#F5F5F5" }, { "MutedBrush", "#9DA5B0" }, { "BlueBrush", "#4FA3E3" },
            { "OrangeBrush", "#E8912D" }, { "GreenBrush", "#3FA75A" },
            { "GreenHoverBrush", "#4EC06D" }, { "RedBrush", "#D9534F" }, { "SelectBrush", "#2D5B80" },
            { "HoverBrush", "#414B5A" }, { "OnAccentBrush", "#FFFFFF" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "BgBrush", "#F3F3F5" }, { "CardBrush", "#FFFFFF" }, { "FieldBrush", "#FAFAFB" },
            { "BarBrush", "#E6E6EA" }, { "EdgeBrush", "#C9C9CF" }, { "WindowEdgeBrush", "#B5B5BC" },
            { "TextBrush", "#1E1E22" }, { "MutedBrush", "#6A6A72" }, { "BlueBrush", "#1B72BE" },
            { "OrangeBrush", "#B96A12" }, { "GreenBrush", "#2E8546" },
            { "GreenHoverBrush", "#379B53" }, { "RedBrush", "#C0392B" }, { "SelectBrush", "#CFE3F5" },
            { "HoverBrush", "#ECECF0" }, { "OnAccentBrush", "#FFFFFF" },
        };

        /// <summary>The settings file keeps the pyRevit tool's word for following the system, "auto"; the chrome calls it "follow".</summary>
        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.QuickFilter.Layouts.",
            IconResource = "RevoBIM.Resources.QuickFilter.icon.png",
            Version = QfCore.Version,
            ThemeSetting = () => QfSettings.Get("theme_mode") == "auto" ? "follow" : QfSettings.Get("theme_mode"),
            SetThemeSetting = s =>
            {
                QfSettings.Set("theme_mode", s == "follow" ? "auto" : s);
                QfSettings.Save();
            },
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = QfLog.Add,
        };
    }

    /// <summary>
    /// The Quick Filter window (port of qf_ui.py). Modeless: Revit stays usable while it is open, every write goes out as
    /// a request through one ExternalEvent (Helpers\ApiRunner) and the answer comes back on the window's dispatcher.
    /// The table is in QfWindow.Table.cs, the override editor in QfWindow.Editor.cs.
    /// </summary>
    internal sealed partial class QfWindow : ThemedWindow
    {
        public static QfWindow Current;

        private readonly UIApplication uiapp;
        private readonly QfSession session;
        private readonly ApiRunner runner;
        private readonly QfPatterns patterns;
        private readonly Dictionary<long, string> patternNames = new Dictionary<long, string>();
        private readonly DispatcherTimer landing;

        private readonly TextBlock barStatus, sourceText, nameHint, nameLabel, nameNote, catsText, countText, previewText, targetText,
                                   statusText, testLabel, emptyHint;
        private readonly Border sourcePill, nameFrame, prefixTag;
        private readonly TextBox nameBox;
        private readonly ToggleButton segFamily, segType, segOne, segEach;
        private readonly Grid headGrid, allGrid;
        private readonly StackPanel rowsPanel, editorPanel;
        private readonly Popup editorPopup;
        private readonly Button pickHostButton, pickLinkedButton, clearButton, testButton, endTestButton, applyViewButton, applyTemplateButton;
        private readonly Path applyViewTick, applyTemplateTick;

        private QfSelection data = new QfSelection();
        private QfViewInfo view = new QfViewInfo();
        private HashSet<string> names = new HashSet<string>();
        private HashSet<string> own = new HashSet<string>();
        private string ruleMode, groupMode;
        private QfGraphics allGraphics;
        /// <summary>The filters Apply would make, and the ones Test would; null while something stops them.</summary>
        private List<QfSpec> applySpecs, testSpecs;
        /// <summary>The default name put in the box, so a change of rule renews it only while the user has not typed their own.</summary>
        private string autoName = "";
        /// <summary>The signature (<see cref="QfCore.SpecSignature"/>) of the last successful test; Apply needs it to match the table.</summary>
        private string testedSignature;
        private bool alive = true;
        private bool busy;
        /// <summary>A background re-read of the active view is queued. It never locks the window.</summary>
        private bool quietPending;
        private bool loading;
        /// <summary>The request waiting for the window to finish sliding down to its bar.</summary>
        private Action pending;
        /// <summary>Bring the window back up when that request is done (a pick always; a test only if it fails).</summary>
        private bool reopenAfter;
        private string barText = "";
        /// <summary>The floating Finish button, up while Revit waits on a pick.</summary>
        private Window finishFloat;
        private string statusMessage = "", statusColour = "Muted";
        private string lastReasons;

        private bool Each
        {
            get { return groupMode == QfCore.GroupEach; }
        }

        // ---------------------------------------------------------- opening

        /// <summary>
        /// The command's whole job, in its API context: read the selection, then show the window, or hand the selection
        /// to the one already open on this model.
        /// </summary>
        public static void Open(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            var doc = uidoc.Document;
            QfWindow open = Current;
            bool reuse = open != null && open.alive && ModelGuard.IsSame(open.session.Doc, doc);
            if (!reuse)
            {
                QfSettings.Load();
                QfLog.Enabled = QfSettings.Get("debug") != "0";
                QfLog.Begin("RevoBIM " + QfCore.ToolName + " v" + QfCore.Version, RevoBuild.Info(),
                            uiapp.Application.VersionName + " " + uiapp.Application.VersionBuild + " | " + doc.Title);
            }
            QfSelection selection = QfRevit.ReadSelection(uidoc);
            QfViewInfo activeView = QfRevit.ViewInfo(doc, doc.ActiveView);
            HashSet<string> filterNames = QfRevit.FilterNamesLower(doc);
            if (reuse)
            {
                // pressed again with the window open: what is selected now is added to the table (Clear starts over),
                // an empty selection just brings the window back
                if (selection.Items.Count > 0) open.LoadData(selection, activeView, filterNames, open.session.OwnNamesLower(), true);
                open.BringBack();
                return;
            }
            if (open != null && open.alive) open.Win.Close();   // it belongs to another model

            QfPatterns patterns = QfRevit.ReadPatterns(doc);
            var session = new QfSession(doc);
            foreach (QfPattern pattern in patterns.Lines.Concat(patterns.Fills)) session.Patterns.Add(pattern.Id);
            var window = new QfWindow(uiapp, session, patterns);
            Current = window;
            window.LoadData(selection, activeView, filterNames, new HashSet<string>());
            RevoChrome.OwnToRevit(window.Win, uiapp);
            RevoChrome.ReturnToRevitOnClose(window.Win, uiapp);
            window.Win.Show();
            QfLog.Add("window shown: " + selection.Items.Count + " element(s), " + (selection.IsLinked ? "linked" : selection.HasLinked ? "host + linked" : "host") + ", " +
                      patterns.Lines.Count + " line / " + patterns.Fills.Count + " fill patterns, theme " + QfSettings.Get("theme_mode") +
                      " -> " + window.Resolved);
        }

        private QfWindow(UIApplication uiapp, QfSession session, QfPatterns patterns) : base(QfUi.Config, "QuickFilter.xaml")
        {
            this.uiapp = uiapp;
            this.session = session;
            this.patterns = patterns;
            foreach (QfPattern pattern in patterns.Lines.Concat(patterns.Fills)) patternNames[pattern.Id] = pattern.Name;

            ruleMode = QfSettings.Get("rule_mode");
            groupMode = QfSettings.Get("group_mode");
            allGraphics = QfSettings.AllGraphics();

            barStatus = Find<TextBlock>("BarStatus");
            sourceText = Find<TextBlock>("SourceText");
            sourcePill = Find<Border>("SourcePill");
            nameHint = Find<TextBlock>("NameHint");
            nameLabel = Find<TextBlock>("NameLabel");
            nameFrame = Find<Border>("NameFrame");
            prefixTag = Find<Border>("PrefixTag");
            nameBox = Find<TextBox>("NameBox");
            nameNote = Find<TextBlock>("NameNote");
            segFamily = Find<ToggleButton>("SegFamily");
            segType = Find<ToggleButton>("SegType");
            segOne = Find<ToggleButton>("SegOne");
            segEach = Find<ToggleButton>("SegEach");
            catsText = Find<TextBlock>("CatsText");
            countText = Find<TextBlock>("CountText");
            headGrid = Find<Grid>("HeadGrid");
            allGrid = Find<Grid>("AllGrid");
            rowsPanel = Find<StackPanel>("RowsPanel");
            emptyHint = Find<TextBlock>("EmptyHint");
            previewText = Find<TextBlock>("PreviewText");
            targetText = Find<TextBlock>("TargetText");
            editorPopup = Find<Popup>("EditorPopup");
            editorPanel = Find<StackPanel>("EditorPanel");
            statusText = Find<TextBlock>("StatusText");
            pickHostButton = Find<Button>("PickHostButton");
            pickLinkedButton = Find<Button>("PickLinkedButton");
            clearButton = Find<Button>("ClearButton");
            testButton = Find<Button>("TestButton");
            testLabel = Find<TextBlock>("TestLabel");
            endTestButton = Find<Button>("EndTestButton");
            applyViewButton = Find<Button>("ApplyViewButton");
            applyViewTick = Find<Path>("ApplyViewTick");
            applyTemplateButton = Find<Button>("ApplyTemplateButton");
            applyTemplateTick = Find<Path>("ApplyTemplateTick");

            runner = new ApiRunner("RevoBIM Quick Filter")
            {
                Dispatcher = Win.Dispatcher,
                Log = QfLog.Add,
                DropOnWatchdog = true,
                OnWatchdog = dropped => Guard("watchdog", OnWatchdog),
            };
            runner.CreateEvent();

            landing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            landing.Tick += (s, a) => Guard("landing", OnLanded);

            Wire();
            PaintSegments();
            BuildHead();
            BuildAllRow();
        }

        private void Wire()
        {
            nameBox.TextChanged += (s, a) => Guard("name", Refresh);
            segFamily.Click += (s, a) => Guard("rule", () => SetRule(QfCore.RuleFamily));
            segType.Click += (s, a) => Guard("rule", () => SetRule(QfCore.RuleType));
            segOne.Click += (s, a) => Guard("group", () => SetGroup(QfCore.GroupOne));
            segEach.Click += (s, a) => Guard("group", () => SetGroup(QfCore.GroupEach));
            pickHostButton.Click += (s, a) => Guard("pick host", () => Pick(false));
            pickLinkedButton.Click += (s, a) => Guard("pick linked", () => Pick(true));
            clearButton.Click += (s, a) => Guard("clear", () => LoadData(new QfSelection(), null, null, null));
            testButton.Click += (s, a) => Guard("test", Test);
            endTestButton.Click += (s, a) => Guard("end test", EndTest);
            applyViewButton.Click += (s, a) => Guard("apply view", () => Apply(false));
            applyTemplateButton.Click += (s, a) => Guard("apply template", () => Apply(true));
            Win.Activated += (s, a) => Guard("activated", OnActivated);
            // the bar's text shows only while the window is parked, whoever parked or opened it
            Win.SizeChanged += (s, a) => RevoChrome.Later(Win, () => Guard("bar", PaintBar));
        }

        /// <summary>A handler that throws is logged and says so in the status line; it never reaches Revit.</summary>
        private void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                QfLog.Add(what + " failed: " + ex);
                try
                {
                    SetStatus("Something went wrong (" + what + ") - see %APPDATA%\\RevoBIM\\" + QfLog.DebugFile, "Red");
                }
                catch (Exception)
                {
                }
            }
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

        // ---------------------------------------------------------- data in

        /// <summary>
        /// A new selection (on opening, or the ribbon button pressed again), or with <paramref name="add"/> elements picked
        /// to go with what is here: the rows already in the table keep their ticks, values, names and graphics. Null
        /// leaves what the window has.
        /// </summary>
        private void LoadData(QfSelection newData, QfViewInfo newView, HashSet<string> newNames, HashSet<string> newOwn, bool add = false)
        {
            add = add && data != null && newData != null;
            bool nameIsAuto = nameBox.Text == autoName;
            int added = 0;
            if (add) added = data.Add(newData);
            else data = newData ?? data;
            view = newView ?? view;
            names = newNames ?? names;
            own = newOwn ?? own;
            bool linked = data.IsLinked;
            loading = true;
            try
            {
                if (linked) sourceText.Text = "Linked: " + string.Join(", ", data.Links);
                else if (data.HasLinked) sourceText.Text = "Host + linked: " + string.Join(", ", data.Links);
                else sourceText.Text = "Host model";
                sourcePill.SetResourceReference(Border.BackgroundProperty, linked ? "OrangeBrush" : "BlueBrush");
                sourcePill.ToolTip = linked ? "Every element is inside a link: the filter is named L_ + your name"
                                   : data.HasLinked ? "Host and linked elements together: one filter catches both, named as a host filter" : null;
                prefixTag.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
                autoName = linked ? "" : HostDefaultName();
                if (!add)
                {
                    selected.Clear();
                    rows.Clear();
                }
                // a name the user typed stays when elements are added
                if (!add || nameIsAuto) nameBox.Text = autoName;
                BuildRows();
            }
            finally
            {
                loading = false;
            }
            Dictionary<string, int> skipped = add ? newData.Skipped : data.Skipped;
            string left = skipped.Count == 0 ? "" : "Skipped: " + string.Join("; ", skipped.Select(p => p.Value + " " + p.Key));
            if (add) SetStatus((added == 0 ? "Nothing new added" : "Added " + added + " element(s) - Test in View to see them") + (left.Length > 0 ? " | " + left : ""), added == 0 ? "Orange" : "Blue");
            else if (data.Items.Count == 0)
                SetStatus("Nothing to filter yet - use Add host / Add linked, or select elements in Revit and press Quick Filter again", "Orange");
            else SetStatus(left);
            if (linked && !add) nameBox.Focus();
            Refresh();
        }

        /// <summary>A host filter's starting name. One filter per row needs none: each row is named by its value.</summary>
        private string HostDefaultName()
        {
            if (Each) return "";
            return QfCore.DefaultName(data.Items.Select(i => ruleMode == QfCore.RuleType ? i.Type : i.Family), data.Items.Select(i => i.Category));
        }

        private void RenewAutoName()
        {
            if (data.IsLinked || nameBox.Text != autoName) return;
            autoName = HostDefaultName();
            nameBox.Text = autoName;
        }

        // ---------------------------------------------------------- everything shown, from what is in the window now

        private QfBuild Build(List<QfRowInput> inputs, bool forTest)
        {
            return QfCore.BuildSpecs(groupMode, data.IsLinked, nameBox.Text, inputs, allGraphics, ruleMode, data.ParamsByCat, names, own, forTest);
        }

        private void Refresh()
        {
            if (!alive || loading) return;
            bool linked = data.IsLinked, each = Each;
            List<QfRowInput> inputs = SpecRows();
            QfBuild final = Build(inputs, false), trial = Build(inputs, true);
            applySpecs = final.Errors.Count == 0 ? final.Specs : null;
            testSpecs = trial.Errors.Count == 0 ? trial.Specs : null;

            QfTargetState state = QfCore.TargetState(view);
            bool testing = session.Test != null;
            string signature = testSpecs == null ? null : QfCore.SpecSignature(testSpecs);
            bool tested = testedSignature != null && testedSignature == signature;
            bool canTest = testSpecs != null && !busy && state.CanTest;
            bool canView = applySpecs != null && !busy && tested && state.CanView;
            bool canTemplate = applySpecs != null && !busy && tested && state.CanTemplate;
            List<string> errors = final.Errors.Concat(trial.Errors).ToList();
            List<string> viewReasons = QfCore.ApplyReasons(false, errors, state, busy, testedSignature, signature);
            List<string> templateReasons = QfCore.ApplyReasons(true, errors, state, busy, testedSignature, signature);

            // the name box
            nameLabel.Text = each ? "Base name" : "Filter name";
            nameBox.Tag = linked ? (each ? "type a base name - rows become L_<base>_<value>" : "type the rest of the name")
                                 : (each ? "optional base name - rows become <base>_<value>" : "Filter name");
            nameHint.Text = each ? "Edit any row's name in the Filter name column" : "";
            bool nameNeeded = final.Errors.Contains(QfCore.NameNeeded) || final.RowErrors.ContainsValue(QfCore.NameNeeded);
            string note = "", noteColour = "Red";
            if (nameNeeded)
                note = "Type a name after L_ to apply" + (testSpecs != null ? " - Test in View works now under a temporary name" : "");
            else if (final.Errors.Count > 0) note = final.Errors[0];
            else if (final.Notes.Count > 0)
            {
                note = string.Join("  |  ", final.Notes.Take(3));
                noteColour = "Orange";
            }
            nameNote.Text = note;
            nameNote.SetResourceReference(TextBlock.ForegroundProperty, noteColour + "Brush");
            nameFrame.SetResourceReference(Border.BorderBrushProperty, nameNeeded ? "RedBrush" : "EdgeBrush");
            nameFrame.BorderThickness = new Thickness(nameNeeded ? 2 : 1);
            PaintRowNames(each ? trial.Specs : new List<QfSpec>(), each ? final.RowErrors : new Dictionary<string, string>());

            // categories, counts, what will be made and where
            List<QfRowInput> live = inputs.Where(r => r.Ticked && r.Value.Trim().Length > 0).ToList();
            List<string> categories = live.Select(r => r.Category).Distinct().ToList();
            int elements = rows.Where(r => r.Tick.IsChecked == true && r.ValueBox.Text.Trim().Length > 0).Sum(r => r.Count);
            catsText.Text = categories.Count == 0 ? "No categories ticked" : string.Join(", ", categories);
            countText.Text = live.Count + " row(s)  |  " + elements + " element(s)" +
                             (selected.Count > 1 ? "  |  " + selected.Count + " selected - cell edits apply to all of them" : "");
            if (each)
            {
                List<string> made = trial.Specs.Select(s => s.Name).ToList();
                previewText.Text = made.Count + " filters: " + string.Join(", ", made.Take(6)) + (made.Count > 6 ? " ..." : "");
            }
            else previewText.Text = QfCore.RulePreview(ruleMode, live.Select(r => r.Value));
            targetText.Text = TargetLine(testing);

            // the buttons, and the window that says why one is greyed out
            testButton.IsEnabled = canTest;
            testLabel.Text = testing ? "Update Test" : "Test in View";
            Drawer.SetVisibility(endTestButton, testing ? Visibility.Visible : Visibility.Collapsed);
            endTestButton.IsEnabled = testing && !busy;
            applyViewButton.IsEnabled = canView;
            applyTemplateButton.IsEnabled = canTemplate;
            pickHostButton.IsEnabled = !busy;
            pickLinkedButton.IsEnabled = !busy;
            clearButton.IsEnabled = !busy && rows.Count > 0;
            int count = (applySpecs ?? trial.Specs).Count;
            string what = count > 1 ? count + " filters" : "the filter";
            applyViewButton.ToolTip = Hover(canView, viewReasons, "Add " + what + " to view \"" + view.Name + "\"");
            applyTemplateButton.ToolTip = Hover(canTemplate, templateReasons, "Add " + what + " to view template \"" + view.TemplateName + "\"");
            List<string> testReasons = canTest ? new List<string>()
                                     : trial.Errors.Count > 0 ? trial.Errors
                                     : !state.CanTest ? new List<string> { state.ViewReason }
                                     : busy ? new List<string> { "Revit is still working on the last request" }
                                     : new List<string>();
            testButton.ToolTip = Hover(canTest, testReasons,
                                       "Temporary View Properties on the active view with the filter(s) added. Nothing permanent until you apply.",
                                       "Test in View", "Cannot test yet");
            LogReasons(canView, canTemplate, viewReasons, templateReasons);
            PaintPrimary(state.TemplatePrimary);
            ShowStatus();
        }

        private string TargetLine(bool testing)
        {
            string name = string.IsNullOrEmpty(view.Name) ? "?" : view.Name;
            if (!view.OverridesAllowed) return "Active view \"" + name + "\" cannot take filters";
            string lead = (testing ? "Testing in \"" : "Active view \"") + name + "\"";
            if (!view.TemplateValid) return lead + "  |  no view template";
            return lead + "  |  view template \"" + view.TemplateName + "\"" + (view.TemplateControlsFilters ? " (controls filters)" : "");
        }

        /// <summary>
        /// The small window a footer button shows on hover: ready and what it will do, or why it is greyed out. It shows on
        /// a disabled button too (ToolTipService.ShowOnDisabled in the layout), which is where it matters.
        /// </summary>
        private static ToolTip Hover(bool ok, List<string> reasons, string okText, string okTitle = "Ready to apply", string badTitle = null)
        {
            string title = ok ? okTitle
                         : badTitle != null ? badTitle
                         : reasons.Any(r => r.Contains("Test in View") || r.Contains("Update Test")) ? "Test before applying"
                         : reasons.Contains(QfCore.NameNeeded) ? "Name the filter first"
                         : "Cannot apply yet";
            string colour = ok ? "GreenBrush" : "OrangeBrush";
            var head = new TextBlock { Text = (ok ? "\u2713  " : "!  ") + title, FontWeight = FontWeights.SemiBold, FontSize = 13 };
            head.SetResourceReference(TextBlock.ForegroundProperty, colour);
            var panel = new StackPanel { MaxWidth = 360 };
            panel.Children.Add(head);
            foreach (string reason in ok ? new List<string> { okText } : reasons)
            {
                string line = reason == QfCore.NameNeeded ? "Type the rest of the name in the box after L_ (outlined red)" : reason;
                var text = new TextBlock { Text = ok ? line : "\u2022 " + line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
                text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
                panel.Children.Add(text);
            }
            return new ToolTip { Content = panel };
        }

        /// <summary>Writes why Apply is locked to the debug log whenever it changes, so "it will not apply" comes with its cause.</summary>
        private void LogReasons(bool canView, bool canTemplate, List<string> viewReasons, List<string> templateReasons)
        {
            string viewLine = "apply view " + (canView ? "ON" : "off: " + string.Join(" | ", viewReasons));
            string templateLine = "apply template " + (canTemplate ? "ON" : "off: " + string.Join(" | ", templateReasons));
            if (viewLine + "\n" + templateLine == lastReasons) return;
            lastReasons = viewLine + "\n" + templateLine;
            QfLog.Add(viewLine);
            QfLog.Add(templateLine);
        }

        /// <summary>The usual target is green: the view template when the view has one, else the view.</summary>
        private void PaintPrimary(bool templatePrimary)
        {
            applyTemplateButton.SetResourceReference(FrameworkElement.StyleProperty, templatePrimary ? "BtnGreen" : "BtnGhost");
            applyViewButton.SetResourceReference(FrameworkElement.StyleProperty, templatePrimary ? "BtnGhost" : "BtnGreen");
            applyTemplateTick.SetResourceReference(Shape.StrokeProperty, templatePrimary ? "OnAccentBrush" : "BlueBrush");
            applyViewTick.SetResourceReference(Shape.StrokeProperty, templatePrimary ? "BlueBrush" : "OnAccentBrush");
        }

        private void PaintSegments()
        {
            segFamily.IsChecked = ruleMode != QfCore.RuleType;
            segType.IsChecked = ruleMode == QfCore.RuleType;
            segOne.IsChecked = !Each;
            segEach.IsChecked = Each;
        }

        // ---------------------------------------------------------- status line

        /// <param name="colour">A palette brush without "Brush": Muted, Blue, Green, Orange, Red.</param>
        private void SetStatus(string text, string colour = "Muted")
        {
            statusMessage = text ?? "";
            statusColour = colour;
            ShowStatus();
        }

        private void ShowStatus()
        {
            string text = busy ? "Working in Revit..." : statusMessage;
            statusText.Text = text;
            Drawer.SetVisibility(statusText, text.Length == 0 ? Visibility.Collapsed : Visibility.Visible);
            statusText.SetResourceReference(TextBlock.ForegroundProperty, (busy ? "Blue" : statusColour) + "Brush");
        }

        // ---------------------------------------------------------- rule and grouping

        private void SetRule(string mode)
        {
            bool changed = mode != ruleMode;
            ruleMode = mode;
            QfSettings.Set("rule_mode", mode);
            QfSettings.Save();
            PaintSegments();
            if (changed)
            {
                BuildRows();
                RenewAutoName();
            }
            Refresh();
        }

        private void SetGroup(string mode)
        {
            bool changed = mode != groupMode;
            groupMode = mode;
            QfSettings.Set("group_mode", mode);
            QfSettings.Save();
            PaintSegments();
            if (changed)
            {
                CloseEditor();
                RenewAutoName();
                // going to a filter per row, every row starts from the one filter's graphics
                if (Each) foreach (Row row in rows) row.Graphics = allGraphics.Clone();
                BuildHead();
                BuildAllRow();
                BuildRows();
            }
            Refresh();
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key != Key.Escape) return;
            args.Handled = true;
            if (editorPopup.IsOpen) CloseEditor();
            else Win.Close();
        }

        /// <summary>Back in the window after working in Revit: read the active view and the filter names again.</summary>
        private void OnActivated()
        {
            if (busy || Drawer.Sliding || !alive || pending != null) return;
            Submit("view", app => QfRevit.JobView(app, session), AfterView, quiet: true);
        }

        // ---------------------------------------------------------- requests to Revit

        /// <summary>
        /// Runs the work in Revit and hands its answer to <paramref name="done"/>. A quiet request (the re-read of the
        /// active view when the window is activated) never locks the window: locking it for those left Apply greyed out,
        /// or dropped a click, until Revit got round to them.
        /// </summary>
        private bool Submit(string name, Func<UIApplication, QfResult> work, Action<QfResult> done, bool quiet = false)
        {
            if (quiet)
            {
                if (quietPending) return false;
            }
            else if (busy)
            {
                SetStatus("Still working on the last request", "Orange");
                return false;
            }
            if (quiet) quietPending = true;
            else SetBusy(true);
            bool taken = runner.Submit(name, app => work(app), (result, error) => Guard(name, () =>
            {
                var answer = result as QfResult ?? QfResult.Fail(name + " failed: " + FirstLine(error));
                if (!answer.Ok && answer.Message.Length > 0) QfLog.Add(name + ": " + answer.Message);
                Finish(answer, done, quiet);
            }));
            if (taken) return true;
            if (quiet) quietPending = false;
            else
            {
                SetBusy(false);
                SetStatus("Revit did not take the request - close any dialog in Revit and try again", "Red");
            }
            return false;
        }

        private static string FirstLine(string text)
        {
            return (text ?? "").Split('\n')[0].Trim();
        }

        private void SetBusy(bool value)
        {
            busy = value;
            Refresh();
        }

        private void Finish(QfResult result, Action<QfResult> done, bool quiet)
        {
            if (quiet) quietPending = false;
            else busy = false;
            if (!alive) return;
            names = result.Names ?? names;
            own = result.Own ?? own;
            try
            {
                done(result);
            }
            finally
            {
                Refresh();
            }
        }

        /// <summary>Revit never started the request (it is in a command or a dialog): the window is freed, and comes back up if it was parked for it.</summary>
        private void OnWatchdog()
        {
            if (!alive) return;
            busy = false;
            quietPending = false;
            SetStatus("Revit has not answered - finish what it is doing and try again", "Orange");
            JobDone(false, "");
            Refresh();
        }

        private void Report(QfResult result)
        {
            SetStatus(result.Message, result.Ok ? "Green" : "Red");
        }

        /// <summary>Shows what a request did, then reads the view again: a test or an apply changes what the buttons may do.</summary>
        private void ThenView(QfResult result)
        {
            Report(result);
            Submit("view", app => QfRevit.JobView(app, session), AfterView, quiet: true);
        }

        private void AfterView(QfResult result)
        {
            if (result.Ok && result.View != null) view = result.View;
        }

        // ---------------------------------------------------------- the parked bar

        /// <summary>
        /// Slides the window down to its bar, then runs the request once it has landed, so the slide never competes with
        /// Revit's own pick loop or redraw.
        /// </summary>
        private void ShrinkThen(Action request, bool reopen, string text)
        {
            CloseEditor();
            barText = text;
            reopenAfter = reopen;
            if (Drawer.Parked)
            {
                PaintBar();
                request();
                return;
            }
            pending = request;
            Drawer.Shrink();
            landing.Start();
        }

        private void OnLanded()
        {
            if (Drawer.Sliding) return;
            landing.Stop();
            PaintBar();
            Action request = pending;
            pending = null;
            if (request != null && alive) request();
        }

        private void PaintBar()
        {
            barStatus.Text = barText;
            barStatus.Visibility = Drawer.Parked && barText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>After a request the window was parked for: back up when asked to, or on any failure; otherwise the bar stays with the result on it.</summary>
        private void JobDone(bool ok, string text)
        {
            barText = text;
            if (Drawer.Parked && (reopenAfter || !ok))
            {
                Drawer.Expand();
                Win.Activate();
            }
            reopenAfter = false;
            PaintBar();
        }

        // ---------------------------------------------------------- pick, test, apply

        private void Pick(bool linked)
        {
            if (busy || Drawer.Sliding)
            {
                SetStatus("Still working on the last request", "Orange");
                return;
            }
            SetStatus("Pick in Revit, then Finish (Escape cancels)", "Blue");
            QfLog.Add("pick " + (linked ? "linked" : "host"));
            string what = "Adding " + (linked ? "linked" : "host") + " elements";
            ShrinkThen(() =>
            {
                bool taken = Submit("pick", app => QfRevit.JobPick(app, session, linked,
                                        rect => Guard("finish button", () => ShowFinish(what, rect)), () => Guard("finish button", HideFinish)), AfterPick);
                if (!taken) JobDone(false, "");
            }, true, what + " - pick, then Finish");
        }

        // The floating Finish button: up for the length of a pick, over the top of the view being picked in. It does what
        // Finish on Revit's Options Bar does. JobPick shows and hides it from Revit's thread, which is the window's own.

        private void ShowFinish(string what, int[] viewRect)
        {
            HideFinish();
            var button = new Button { Content = "Finish selection", Focusable = false, MinWidth = 130, Margin = new Thickness(12, 0, 12, 0) };
            button.SetResourceReference(FrameworkElement.StyleProperty, "BtnGreen");
            button.ToolTip = "Finish picking and add the elements to the table (the same as Finish on the Options Bar)";
            var label = new TextBlock { Text = what, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            var hint = new TextBlock { Text = "Esc cancels", FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(label);
            line.Children.Add(button);
            line.Children.Add(hint);
            var card = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(14, 9, 14, 9), Child = line, Cursor = Cursors.SizeAll };
            card.SetResourceReference(Border.BackgroundProperty, "CardBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "WindowEdgeBrush");
            card.ToolTip = "Drag to move";

            var floating = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight, Content = card,
                WindowStartupLocation = WindowStartupLocation.Manual, Title = "Quick Filter - Finish selection",
                FontFamily = Win.FontFamily, FontSize = Win.FontSize,
            };
            Dress(floating);
            try
            {
                new WindowInteropHelper(floating).Owner = uiapp.MainWindowHandle;   // above Revit, not above everything
            }
            catch (Exception)
            {
                floating.Topmost = true;
            }
            card.MouseLeftButtonDown += (s, a) =>
            {
                try
                {
                    floating.DragMove();
                }
                catch (Exception)
                {
                }
            };
            button.Click += (s, a) => Guard("finish selection", () =>
            {
                button.IsEnabled = false;
                // pressed once per pick; if it could not even be started the button comes back
                if (!FhaFinish.Press() && FhaFinish.Armed && !FhaFinish.Pressed) button.IsEnabled = true;
            });

            // top centre of the view being picked in; above the parked bar when the view's place is not known
            Rect area = FinishArea(viewRect);
            floating.Left = area.Left + (area.Width - 380) / 2;
            floating.Top = area.Top + 14;
            floating.Loaded += (s, a) => floating.Left = area.Left + (area.Width - floating.ActualWidth) / 2;
            finishFloat = floating;
            floating.Show();
        }

        /// <summary>The view's rectangle in WPF units (pixels scaled by the screen's DPI), or a strip above this window.</summary>
        private Rect FinishArea(int[] viewRect)
        {
            if (viewRect != null && viewRect.Length == 4 && viewRect[2] > viewRect[0])
            {
                Matrix fromDevice = Matrix.Identity;
                PresentationSource source = PresentationSource.FromVisual(Win);
                if (source != null && source.CompositionTarget != null) fromDevice = source.CompositionTarget.TransformFromDevice;
                Point topLeft = fromDevice.Transform(new Point(viewRect[0], viewRect[1]));
                Point bottomRight = fromDevice.Transform(new Point(viewRect[2], viewRect[3]));
                return new Rect(topLeft, bottomRight);
            }
            return new Rect(Win.Left, Math.Max(0, Win.Top - 80), Math.Max(380, Win.ActualWidth), 60);
        }

        private void HideFinish()
        {
            Window floating = finishFloat;
            finishFloat = null;
            if (floating == null) return;
            try
            {
                floating.Close();
            }
            catch (Exception)
            {
            }
        }

        private void AfterPick(QfResult result)
        {
            if (result.Ok && result.Data != null) LoadData(result.Data, null, null, null, true);
            else SetStatus(result.Message);
            JobDone(true, "");
        }

        /// <summary>Test in View / Update Test: the window parks first so the view can be seen; a failed test brings it back.</summary>
        private void Test()
        {
            List<QfSpec> specs = testSpecs;
            if (specs == null || busy || Drawer.Sliding) return;
            string signature = QfCore.SpecSignature(specs);
            ShrinkThen(() =>
            {
                bool taken = Submit("test", app => QfRevit.JobTest(app, specs, session), result =>
                {
                    // Apply unlocks only for exactly what this test ran
                    testedSignature = result.Ok ? signature : null;
                    ThenView(result);
                    string what = specs.Count == 1 ? "\"" + specs[0].Name + "\"" : specs.Count + " filters";
                    JobDone(result.Ok, result.Ok ? "Testing " + what + " - expand to apply" : "");
                });
                if (!taken) JobDone(false, "");
            }, false, "Testing in the active view...");
        }

        private void EndTest()
        {
            barText = "";
            PaintBar();
            Submit("end test", app => QfRevit.JobEndTest(app, session), ThenView);
        }

        /// <summary>Apply to View / View Template. Once the filters are on, the job is done and the tool closes; a failure keeps it open and says why.</summary>
        private void Apply(bool toTemplate)
        {
            List<QfSpec> specs = applySpecs;
            if (specs == null) return;
            CloseEditor();
            Submit(toTemplate ? "apply template" : "apply view", app => QfRevit.JobApply(app, specs, session, toTemplate), result =>
            {
                if (!result.Ok)
                {
                    ThenView(result);
                    return;
                }
                QfLog.Add("applied - closing: " + result.Message);
                Win.Close();
            });
        }

        // ---------------------------------------------------------- closing

        protected override void OnClosed()
        {
            alive = false;
            try
            {
                landing.Stop();
                HideFinish();
                // housekeeping that runs after the window has gone: end a live test, delete filters only ever tested
                runner.DropOnWatchdog = false;
                if (session.NeedsCleanup) runner.Submit("close", app => QfRevit.JobClose(session), null, always: true);
            }
            catch (Exception ex)
            {
                QfLog.Add("close: " + ex.Message);
            }
            runner.Alive = false;
            runner.OnWatchdog = null;
            QfSettings.SetAllGraphics(allGraphics);
            QfSettings.Save();
            if (ReferenceEquals(Current, this)) Current = null;
            QfLog.Add("window closed");
        }
    }
}
