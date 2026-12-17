using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.TagAll;

using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;
using Control = System.Windows.Controls.Control;
using Visibility = System.Windows.Visibility;
using View = Autodesk.Revit.DB.View;

namespace RevoBIM.UI.TagAll
{
    /// <summary>
    /// The Tag All window (port of tagall_window.TagAllWindow): Family Tags with its three stacked groups (Views / Sheets,
    /// Categories, Families to tag) and the options, Room Tags, and the run. Modeless: every Revit read after the first and every
    /// write goes through one ExternalEvent (<see cref="TaRunner"/>).
    /// </summary>
    internal sealed class TaWindow : ITaOwner
    {
        private const string TidyNote = "Once a view is tagged, its new tags are stacked into tidy columns with 45 degree leaders, clear of other annotation. Same undo step.";

        private static TaWindow current;

        private readonly Window window;
        private readonly TaRunner runner;
        private readonly TaChrome chrome;
        private string mode;
        private bool busy, closed, reading;
        public Dictionary<string, string> Settings;
        public Dictionary<string, List<KeyValuePair<string, ElementId>>> TagSymbols = new Dictionary<string, List<KeyValuePair<string, ElementId>>>();
        private List<TaSource> sources = new List<TaSource>();
        private readonly List<KeyValuePair<string, CheckBox>> linkBoxes = new List<KeyValuePair<string, CheckBox>>();
        private List<KeyValuePair<string, ElementId>> roomTagTypes = new List<KeyValuePair<string, ElementId>>();
        private List<TaViewRecord> roomViewRecords = new List<TaViewRecord>(), familyRecords = new List<TaViewRecord>();
        private TaOpening context = new TaOpening();
        private string treeViewsLoaded;
        private bool linksOpen = true;
        private HashSet<string> linksLoaded = new HashSet<string>();
        private readonly DispatcherTimer linksTimer;
        private readonly TaTree tree;
        private TaTagTable table;
        private readonly TaViewTable familyViews, roomViews;
        private readonly TaSheetTable familySheets, roomSheets;
        private int familyListIndex, mainTabIndex;
        private List<TaSheetRecord> runSheets = new List<TaSheetRecord>();
        private string resolved;

        // the Family Tags groups
        private Dictionary<string, bool> groupsOpen;
        private bool categoriesOpenedBefore, groupsFitted;
        private double? fullHeight;
        private double baseMinHeight;
        private GroupSlide groupSlide;

        private sealed class GroupSlide
        {
            public double Started;
            public Dictionary<string, double> Starts, Ends;
            public DispatcherTimer Timer;
            public double[] Window;
        }

        private static readonly Dictionary<string, string[]> GroupParts = new Dictionary<string, string[]>
        {
            { "views", new[] { "ViewsGroupToggle", "ViewsGroupBody", "ViewsGroupRow", "ViewsGroupSlide", "ViewsGroupHeader" } },
            { "categories", new[] { "CategoriesGroupToggle", "CategoriesGroupBody", "CategoriesGroupRow", "CategoriesGroupSlide", "CategoriesGroupHeader" } },
            { "families", new[] { "FamiliesGroupToggle", "FamiliesGroupBody", "FamiliesGroupRow", "FamiliesGroupSlide", "FamiliesGroupHeader" } },
        };

        private static readonly string[][] SourceButtons =
        {
            new[] { "SourceCurrent", TaCore.SourceCurrent }, new[] { "SourceTicked", TaCore.SourceTicked }, new[] { "SourceSheets", TaCore.SourceSheets },
        };

        public Window Window { get { return window; } }
        public string Mode { get { return mode; } }

        public static string ErrorPath() { return TaCore.BreadcrumbPath(); }

        /// <summary>A second press brings the open window back.</summary>
        public static bool BringBack()
        {
            if (current == null || current.closed) return false;
            try
            {
                TaDrawer drawer = current.chrome.Drawer;
                if (drawer != null && drawer.Shrunk) drawer.Expand();
                current.window.Activate();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Build the window, reading the model inside the command, where the API context is valid.</summary>
        public static TaWindow Create(UIApplication uiapp)
        {
            Dictionary<string, string> settings = TaCore.LoadSettings();
            TaCore.Log("opening Tag All v" + TaCore.Version + " | " + RevoBuild.Info());
            var w = new TaWindow(uiapp, settings);
            current = w;
            return w;
        }

        private T Find<T>(string name) where T : class
        {
            return window.FindName(name) as T;
        }

        private TaWindow(UIApplication uiapp, Dictionary<string, string> settings)
        {
            Settings = settings;
            mode = TaCore.Get(settings, "theme_mode", TaCore.ThemeAuto);
            if (!TaCore.ThemeOrder.Contains(mode)) mode = TaCore.ThemeAuto;
            runner = new TaRunner();
            linksTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TaCore.LinkSettleMs) };
            linksTimer.Tick += (s, a) => TaUi.Safe(this, "read linked models", LinksSettled);
            window = TaUi.LoadWindow("TagAll.xaml", mode);
            resolved = TaUi.Resolve(mode);
            TaUi.OwnToRevit(window, uiapp.MainWindowHandle);
            Find<TextBlock>("VersionText").Text = "v" + TaCore.Version;
            Find<TextBlock>("ToolTitle").Text = TaCore.ToolName;
            TaUi.LoadIcon(Find<Image>("LogoImage"));
            // three columns want the room; a size saved by 1.0 is too narrow
            window.Width = Math.Max(1240.0, TaCore.ParseFloat(TaCore.Get(settings, "window_w"), 1560));
            window.Height = Math.Max(680.0, TaCore.ParseFloat(TaCore.Get(settings, "window_h"), 880));
            TaUi.IconizeNamed(window);

            // ---- chrome
            chrome = new TaChrome(window, Find<Border>("HeaderBar"), new[] { "GripN", "GripS", "GripE", "GripW", "GripNE", "GripNW", "GripSE", "GripSW" },
                                  Find<Button>("FullScreenButton"), Find<Button>("ShrinkButton"));
            Find<Button>("CloseButton").Click += (s, a) => TaUi.Safe(this, "close", CloseClick);
            Find<Button>("ThemeChip").Click += (s, a) => TaUi.Safe(this, "theme", ThemeClick);
            LabelTheme();
            window.Closed += (s, a) => OnClosed();
            window.Activated += (s, a) => FollowRevitTheme();
            EggHook.Attach(window, () => resolved, Find<UIElement>("LogoHost"));

            // ---- family tab: three stacked groups, each shutting to its header
            SetupGroups();
            tree = new TaTree(this, Find<StackPanel>("TreeHost"), Find<TextBox>("FamilySearch"), Find<TextBlock>("TreeCount"), Find<Border>("TreeHeader"));
            Find<Button>("ExpandAll").Click += (s, a) => TaUi.Safe(this, "expand", () => tree.ExpandAll(true));
            Find<Button>("CollapseAll").Click += (s, a) => TaUi.Safe(this, "collapse", () => tree.ExpandAll(false));
            Find<Button>("ClearTicks").Click += (s, a) => TaUi.Safe(this, "untick", tree.ClearTicks);
            Find<Button>("AddSelected").Click += (s, a) => TaUi.Safe(this, "add ticked", AddTicked);
            Find<Button>("AddFromRevit").Click += (s, a) => TaUi.Safe(this, "add from selection", AddFromRevit);
            Find<Button>("ClearTable").Click += (s, a) => TaUi.Safe(this, "clear table", () =>
            {
                if (table != null) table.Clear();
                UpdateButton();
            });
            Find<Button>("RemoveHighlighted").Click += (s, a) => TaUi.Safe(this, "remove rows", () =>
            {
                if (table != null) table.RemoveHighlighted();
            });
            foreach (string name in new[] { "OffsetX", "OffsetY", "ElbowMm" }) TaUi.SelectAllOnFocus(Find<TextBox>(name));
            Find<Button>("LinksToggle").Click += (s, a) => TaUi.Safe(this, "links", () => ShowLinks(!linksOpen));
            Find<Button>("LinksAll").Click += (s, a) => TaUi.Safe(this, "tick every link", () =>
            {
                foreach (var b in linkBoxes) b.Value.IsChecked = true;
            });
            Find<Button>("LinksNone").Click += (s, a) => TaUi.Safe(this, "untick every link", () =>
            {
                foreach (var b in linkBoxes) b.Value.IsChecked = false;
            });
            foreach (string name in new[] { "UntangleCheck", "TidyCheck" })
            {
                Find<CheckBox>(name).Checked += (s, a) => TaUi.Safe(this, "untangle or tidy", PaintAfterPlacing);
                Find<CheckBox>(name).Unchecked += (s, a) => TaUi.Safe(this, "untangle or tidy", PaintAfterPlacing);
            }
            var grip = Find<Thumb>("LinksGrip");
            grip.DragDelta += (s, a) => TaUi.Safe(this, "resize the linked models list", () => LinksDrag(a.VerticalChange));
            grip.DragCompleted += (s, a) => TaUi.Safe(this, "resize the linked models list", Save);
            grip.MouseDoubleClick += (s, a) => TaUi.Safe(this, "put the linked models list back", LinksReset);
            Find<Button>("LinksRefresh").Click += (s, a) => TaUi.Safe(this, "refresh", RefreshTree);
            familyViews = new TaViewTable(this, Find<Border>("FamilyViewHost"), "Views", "family", FamilyViewsChanged, true);
            familySheets = new TaSheetTable(this, Find<Border>("FamilySheetHost"), "Sheets", FamilyViewsChanged);
            Find<TabControl>("FamilyListTabs").SelectionChanged += (s, a) => TaUi.Safe(this, "views or sheets", () =>
            {
                // SelectionChanged bubbles up from every dropdown inside the tabs; only a real change of tab counts
                int index = Find<TabControl>("FamilyListTabs").SelectedIndex;
                if (index == familyListIndex) return;
                familyListIndex = index;
                FamilyViewsChanged();
            });
            foreach (string[] pair in SourceButtons)
            {
                string source = pair[1];
                Find<Button>(pair[0]).Click += (s, a) => TaUi.Safe(this, "what to tag: " + source, () => SourceClick(source));
            }
            // ---- room tab
            roomViews = new TaViewTable(this, Find<Border>("RoomViewHost"), "Plan views to tag rooms in", "room", UpdateButton);
            roomSheets = new TaSheetTable(this, Find<Border>("RoomSheetHost"), "Sheets to tag the rooms on", UpdateButton);
            Find<ComboBox>("RoomSource").SelectionChanged += (s, a) => TaUi.Safe(this, "room source", RoomSourceChanged);
            Find<RadioButton>("RoomByViews").Checked += (s, a) => TaUi.Safe(this, "list by views", RoomListChanged);
            Find<RadioButton>("RoomBySheets").Checked += (s, a) => TaUi.Safe(this, "list by sheets", RoomListChanged);
            Find<TabControl>("Tabs").SelectionChanged += (s, a) => TaUi.Safe(this, "tab", TabChanged);
            Find<Button>("TagAllButton").Click += (s, a) => TaUi.Safe(this, "tag all", RunClick);
            window.PreviewKeyDown += (s, a) =>
            {
                if (a.Key == Key.F5)
                {
                    TaUi.Safe(this, "refresh", RefreshTree);
                    a.Handled = true;
                }
            };

            ApplySettings();
            reading = true;
            try
            {
                ReadAll(uiapp);
            }
            catch (Exception err)
            {
                TaCore.Log("initial read failed:\n" + err);
                SetStatus("The first read failed - see the log", true);
            }
            finally
            {
                reading = false;
            }
            UpdateButton();
        }

        public void Show()
        {
            window.Show();
        }

        // ---------- settings in and out ----------

        private void ApplySettings()
        {
            Dictionary<string, string> s = Settings;
            Find<CheckBox>("LeaderCheck").IsChecked = TaCore.ParseBool(TaCore.Get(s, "leader"), true);
            Find<TextBox>("OffsetX").Text = TaCore.Get(s, "offset_x", "600");
            Find<TextBox>("OffsetY").Text = TaCore.Get(s, "offset_y", "600");
            Find<CheckBox>("ElbowCheck").IsChecked = TaCore.ParseBool(TaCore.Get(s, "elbow"), true);
            Find<TextBox>("ElbowMm").Text = TaCore.Get(s, "elbow_mm", "300");
            ApplyLinksHeight();
            Find<CheckBox>("RemovePrevious").IsChecked = TaCore.ParseBool(TaCore.Get(s, "remove_previous"), false);
            Find<CheckBox>("OnlyUntagged").IsChecked = TaCore.ParseBool(TaCore.Get(s, "only_untagged"), true);
            bool untangle, tidyOn;
            TaCore.AfterPlacing(TaCore.ParseBool(TaCore.Get(s, "untangle"), false), TaCore.ParseBool(TaCore.Get(s, "tidy"), true), out untangle, out tidyOn);
            Find<CheckBox>("UntangleCheck").IsChecked = untangle;
            Find<CheckBox>("TidyCheck").IsChecked = tidyOn;
            PaintAfterPlacing();
            Find<TextBlock>("TidyNote").Text = TidyNote + " " + TaCore.TidyMissing;
            Find<CheckBox>("RoomRemoveUnassigned").IsChecked = TaCore.ParseBool(TaCore.Get(s, "room_remove_unassigned"), true);
            Find<CheckBox>("RoomOnlyUntagged").IsChecked = TaCore.ParseBool(TaCore.Get(s, "room_only_untagged"), true);
            if (TaCore.Get(s, "room_list") == "sheets") Find<RadioButton>("RoomBySheets").IsChecked = true;
            else Find<RadioButton>("RoomByViews").IsChecked = true;
            if (TaCore.Get(s, "tab") == "room") Find<TabControl>("Tabs").SelectedIndex = 1;
        }

        private Dictionary<string, string> CollectSettings()
        {
            Dictionary<string, string> s = Settings;
            s["theme_mode"] = mode;
            s["leader"] = TaCore.BoolText(Find<CheckBox>("LeaderCheck").IsChecked == true);
            s["offset_x"] = TaCore.FloatText(TaCore.ParseFloat(Find<TextBox>("OffsetX").Text, 600));
            s["offset_y"] = TaCore.FloatText(TaCore.ParseFloat(Find<TextBox>("OffsetY").Text, 600));
            s["elbow"] = TaCore.BoolText(Find<CheckBox>("ElbowCheck").IsChecked == true);
            s["elbow_mm"] = TaCore.FloatText(TaCore.ParseFloat(Find<TextBox>("ElbowMm").Text, 300));
            s["remove_previous"] = TaCore.BoolText(Find<CheckBox>("RemovePrevious").IsChecked == true);
            s["only_untagged"] = TaCore.BoolText(Find<CheckBox>("OnlyUntagged").IsChecked == true);
            s["untangle"] = TaCore.BoolText(Find<CheckBox>("UntangleCheck").IsChecked == true);
            s["tidy"] = TaCore.BoolText(Find<CheckBox>("TidyCheck").IsChecked == true);
            foreach (var pair in new[] { Tuple.Create(familySheets, "family"), Tuple.Create(roomSheets, "room") })
            {
                s[pair.Item2 + "_sheet_group_1"] = pair.Item1.Group1;
                s[pair.Item2 + "_sheet_group_2"] = pair.Item1.Group2;
                s[pair.Item2 + "_sheet_widths"] = TaCore.WidthsText(pair.Item1.Weights);
            }
            foreach (var pair in new[] { Tuple.Create(familyViews, "family"), Tuple.Create(roomViews, "room") })
            {
                s[pair.Item2 + "_view_group_1"] = pair.Item1.Group1;
                s[pair.Item2 + "_view_group_2"] = pair.Item1.Group2;
            }
            s["room_remove_unassigned"] = TaCore.BoolText(Find<CheckBox>("RoomRemoveUnassigned").IsChecked == true);
            s["room_only_untagged"] = TaCore.BoolText(Find<CheckBox>("RoomOnlyUntagged").IsChecked == true);
            s["room_list"] = RoomListMode();
            s["tab"] = Find<TabControl>("Tabs").SelectedIndex == 1 ? "room" : "family";
            if (roomTagTypes.Count > 0) s["room_tag_type"] = Find<ComboBox>("RoomTagType").SelectedItem as string ?? "";
            TaSource source = RoomSource();
            if (source != null) s["room_source"] = source.IsLink ? source.Name : source.Key;
            double linksH = Find<ScrollViewer>("LinksScroll").Height;
            s["links_height"] = double.IsNaN(linksH) ? "" : ((int)Math.Round(linksH)).ToString(CultureInfo.InvariantCulture);
            s["links"] = TaCore.JoinPipe(linkBoxes.Where(b => b.Value.IsChecked == true).Select(b => b.Key));
            try
            {
                if (!chrome.IsFull)
                {
                    // the real size, not the parked bar's, if it is closed while shrunk
                    double width, height;
                    chrome.TrueSize(out width, out height);
                    s["window_w"] = ((int)width).ToString(CultureInfo.InvariantCulture);
                    s["window_h"] = ((int)height).ToString(CultureInfo.InvariantCulture);
                }
            }
            catch (Exception)
            {
            }
            return s;
        }

        public void Save()
        {
            try
            {
                TaCore.SaveSettings(CollectSettings());
            }
            catch (Exception err)
            {
                TaCore.Log("settings save failed:\n" + err);
            }
        }

        // ---------- theme ----------

        private void LabelTheme()
        {
            TaUi.SetLabel(Find<Button>("ThemeChip"), TaCore.ThemeLabel(mode));
        }

        private void ThemeClick()
        {
            mode = TaCore.NextThemeMode(mode);
            resolved = TaUi.Resolve(mode);
            TaUi.Apply(window, resolved);
            LabelTheme();
            Settings["theme_mode"] = mode;
            Save();
        }

        /// <summary>In Auto the window follows Revit's canvas theme, checked whenever the window comes forward.</summary>
        private void FollowRevitTheme()
        {
            try
            {
                if (closed || mode != TaCore.ThemeAuto) return;
                string now = TaUi.Resolve(mode);
                if (now == resolved) return;
                resolved = now;
                TaUi.Apply(window, resolved);
            }
            catch (Exception)
            {
            }
        }

        // ---------- reading the model ----------

        /// <summary>Hand a read or write to Revit through the ExternalEvent; a refusal is shown in the status line.</summary>
        private bool Submit(string label, Func<UIApplication, object> work, Action<object, Exception> done)
        {
            try
            {
                runner.Submit(label, work, done);
                return true;
            }
            catch (Exception err)
            {
                SetStatus(err.Message, true);
                return false;
            }
        }

        private void ReadAll(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            sources = TaModel.ListSources(doc);
            TagSymbols = TaModel.ListTagSymbols(doc);
            table = new TaTagTable(this, Find<StackPanel>("TableHost"), Find<Border>("TableHeader"), Find<TextBlock>("TableCount"), TagSymbols, Find<ComboBox>("HighlightTag"));
            BuildLinks();
            // what the tool opened on: a sheet, viewports picked on it, views picked in the Project Browser, or a plain view
            context = TaModel.OpeningContext(uidoc);
            List<TaViewRecord> familyList = TaModel.ListViews(doc, TaModel.FamilyViewTypes);
            roomViewRecords = TaModel.ListViews(doc, TaModel.RoomViewTypes);
            HashSet<long> narrowed;
            string reason;
            LoadViewTable(familyViews, familyList, "family", out narrowed, out reason);
            HashSet<long> roomNarrowed;
            string roomReason;
            LoadViewTable(roomViews, roomViewRecords, "room", out roomNarrowed, out roomReason);
            // every sheet for Family Tags; for Room Tags only sheets carrying a plan
            familyRecords = familyList;
            int none, skipped;
            List<TaSheetRecord> familySheetRecords = TaModel.ListSheets(doc, familyList, true, out none);
            List<TaSheetRecord> roomSheetRecords = TaModel.ListSheets(doc, roomViewRecords, false, out skipped);
            // sheets picked in the Project Browser, or the sheet the tool opened on, come in ticked
            var sheetTicks = new HashSet<long>(context.SelectedSheets);
            if (context.ActiveIsSheet) sheetTicks.Add(context.ActiveKey);
            LoadSheetTable(familySheets, familySheetRecords, "family", sheetTicks);
            LoadSheetTable(roomSheets, roomSheetRecords, "room", sheetTicks);
            ShowRoomList();
            PaintSources();
            ReadTree(uiapp);
            BuildRoomSources();
            CountRooms(RoomSource());
            BuildRoomTags(doc);
            TaCore.Log("read: " + sources.Count + " models, " + TagSymbols.Count + " tag categories, " + familyList.Count + " family views, " + roomViewRecords.Count +
                       " room views, " + familySheetRecords.Count + " sheets, opened on " + reason + " (" + narrowed.Count + " narrowed)");
            SetStatus(OpeningText(narrowed.Count, reason));
        }

        private void LoadViewTable(TaViewTable target, List<TaViewRecord> records, string prefix, out HashSet<long> narrowed, out string reason)
        {
            List<string> names = TaModel.ParameterNames(records.Select(r => r.Element));
            string d1, d2;
            TaModel.DefaultGroups(names, TaModel.GroupDefaults, out d1, out d2);
            string g1 = TaCore.Get(Settings, prefix + "_view_group_1");
            string g2 = TaCore.Get(Settings, prefix + "_view_group_2");
            bool currentOnly = TaCore.OpeningScope(records.Select(r => r.Key), context.ActiveKey, context.ActiveIsSheet, context.SheetViews,
                                                   context.SelectedViews, out narrowed, out reason);
            target.Load(records, names, g1.Length > 0 ? g1 : d1, g2.Length > 0 ? g2 : d2, currentOnly, narrowed, reason);
        }

        private void LoadSheetTable(TaSheetTable target, List<TaSheetRecord> records, string prefix, HashSet<long> ticked)
        {
            List<string> names = TaModel.ParameterNames(records.Select(r => r.Element));
            string d1, d2;
            TaModel.DefaultGroups(names, TaModel.SheetGroupDefaults, out d1, out d2);
            string g1 = TaCore.Get(Settings, prefix + "_sheet_group_1");
            string g2 = TaCore.Get(Settings, prefix + "_sheet_group_2");
            target.Load(records, names, g1.Length > 0 ? g1 : d1, g2.Length > 0 ? g2 : d2, records.Where(r => ticked.Contains(r.Key)).Select(r => r.Key),
                        TaCore.Get(Settings, prefix + "_sheet_widths"));
        }

        private static string OpeningText(int count, string reason)
        {
            string plural = TaCore.Plural(count);
            if (reason == TaCore.OpenSheet) return "Opened on a sheet - the views list starts on its " + count + " view" + plural + ", ticked. Show All Views lists the rest.";
            if (reason == TaCore.OpenSheetSelection) return count + " view" + plural + " picked on the sheet - the views list starts on them, ticked. Show All Views lists the rest.";
            if (reason == TaCore.OpenSelection) return count + " view" + plural + " picked in Revit - the views list starts on them, ticked. Show All Views lists the rest.";
            if (reason == TaCore.OpenSheetEmpty) return "Opened on a sheet with no view on it this tool can tag - tick views to tag in.";
            if (reason == TaCore.OpenUnlisted) return "The open view cannot be tagged - tick views to tag in.";
            return "Tagging the current view. Press Ticked views or Sheets above to tag others.";
        }

        private void BuildLinks()
        {
            var host = Find<StackPanel>("LinksList");
            host.Children.Clear();
            linkBoxes.Clear();
            var remembered = new HashSet<string>(TaCore.SplitPipe(TaCore.Get(Settings, "links")));
            List<TaSource> links = sources.Where(s => s.IsLink).ToList();
            foreach (TaSource source in links)
            {
                var box = new CheckBox { Content = source.Name, Margin = new Thickness(0, 3, 0, 3), IsChecked = remembered.Contains(source.Name) };
                box.SetResourceReference(Control.ForegroundProperty, "LinkBrush");
                box.Checked += (s, a) => TaUi.Safe(this, "link tick", () => LinksLabel(true));
                box.Unchecked += (s, a) => TaUi.Safe(this, "link tick", () => LinksLabel(true));
                linkBoxes.Add(new KeyValuePair<string, CheckBox>(source.Name, box));
                host.Children.Add(box);
            }
            if (links.Count == 0) host.Children.Add(TaBuild.Text("No loaded links in this model.", "MutedBrush"));
            Find<Button>("LinksAll").IsEnabled = links.Count > 0;
            Find<Button>("LinksNone").IsEnabled = links.Count > 0;
            ShowLinks(false);        // the list starts shut; the badge says what is ticked
        }

        private HashSet<string> TickedLinkNames()
        {
            return new HashSet<string>(linkBoxes.Where(b => b.Value.IsChecked == true).Select(b => b.Key));
        }

        /// <summary>The heading, the count badge, and the orange dot that says the ticks have moved on from what the tree was read with.</summary>
        private void LinksLabel(bool fromTick)
        {
            HashSet<string> ticked = TickedLinkNames();
            int total = linkBoxes.Count;
            TaUi.SetLabel(Find<Button>("LinksToggle"), "Linked models  " + (linksOpen ? "▾" : "▸"));
            var badge = Find<Border>("LinksBadge");
            if (ticked.Count > 0)
            {
                Find<TextBlock>("LinksCount").Text = ticked.Count + " of " + total + " ticked";
                badge.Visibility = Visibility.Visible;
            }
            else if (total > 0)
            {
                Find<TextBlock>("LinksCount").Text = total + " available";
                badge.Visibility = Visibility.Visible;
            }
            else badge.Visibility = Visibility.Collapsed;
            bool dirty = !ticked.SetEquals(linksLoaded);
            Find<Border>("LinksDirty").Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
            if (fromTick && dirty) ScheduleTreeRead("Reading the ticked models...");
        }

        /// <summary>Re-read the tree once the ticking stops; a run owns the document, so a read waits for it.</summary>
        private void ScheduleTreeRead(string text)
        {
            if (busy)
            {
                SetStatus("The categories will be read once this run has finished");
                return;
            }
            linksTimer.Stop();
            linksTimer.Start();
            SetStatus(text);
        }

        private void LinksSettled()
        {
            linksTimer.Stop();
            if (busy) return;
            RefreshTree();
        }

        private void ShowLinks(bool on)
        {
            linksOpen = on;
            Find<Border>("LinksPanel").Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            LinksLabel(false);
        }

        private List<TaSource> TickedSources()
        {
            HashSet<string> ticked = TickedLinkNames();
            return sources.Where(s => !s.IsLink).Concat(sources.Where(s => s.IsLink && ticked.Contains(s.Name))).ToList();
        }

        /// <summary>Views or sheets: whichever tab is showing is the one Categories reads and Tag All runs from.</summary>
        private string FamilySource()
        {
            return Find<TabControl>("FamilyListTabs").SelectedIndex == 1 ? "sheets" : "views";
        }

        private void SourceClick(string source)
        {
            EndGroupSlide();
            var before = new Dictionary<string, bool>(groupsOpen);
            int index;
            bool? currentOnly;
            groupsOpen = TaCore.PickViewSource(groupsOpen, source, out index, out currentOnly);
            var tabs = Find<TabControl>("FamilyListTabs");
            if (tabs.SelectedIndex != index) tabs.SelectedIndex = index;
            if (currentOnly != null) familyViews.SetMode(currentOnly.Value);
            PaintSources();
            SlideGroups(before);
        }

        /// <summary>Light the header button for what the run will work through.</summary>
        private void PaintSources()
        {
            string lit;
            try
            {
                lit = TaCore.ViewSource(Find<TabControl>("FamilyListTabs").SelectedIndex, familyViews.UseActive());
            }
            catch (Exception)
            {
                return;
            }
            foreach (string[] pair in SourceButtons)
            {
                var button = Find<Button>(pair[0]);
                bool on = pair[1] == lit;
                button.SetResourceReference(Control.BackgroundProperty, on ? "SelectBrush" : "CardBrush");
                button.SetResourceReference(Control.BorderBrushProperty, on ? "BlueBrush" : "EdgeBrush");
            }
        }

        /// <summary>The views Categories reads: the current view, the ticked views, or the taggable views on the ticked sheets.</summary>
        private List<View> TreeViews(UIDocument uidoc)
        {
            if (FamilySource() == "sheets")
            {
                Dictionary<long, TaViewRecord> byKey = familyRecords.ToDictionary(r => r.Key);
                return familySheets.ViewKeys().Where(byKey.ContainsKey).Select(k => byKey[k].View).ToList();
            }
            if (familyViews.UseActive())
            {
                View view = TaModel.ActiveView(uidoc);
                return view != null ? new List<View> { view } : new List<View>();
            }
            return familyViews.TickedRecords().Select(r => r.View).ToList();
        }

        private object ReadTree(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            List<View> views = TreeViews(uidoc);
            List<TaSource> ticked = TickedSources();
            List<TaTypeNode> nodes = TaModel.MergeNodes(ticked.Select(s => TaModel.CollectTypeNodesMany(s, views)));
            tree.Load(nodes);
            linksLoaded = TickedLinkNames();
            treeViewsLoaded = TreeViewSignature();
            LinksLabel(false);
            string scope;
            if (FamilySource() == "sheets")
            {
                int sheets = familySheets.TickedCount();
                scope = sheets > 0 ? "From " + views.Count + " view" + TaCore.Plural(views.Count) + " on " + sheets + " ticked sheet" + TaCore.Plural(sheets)
                                   : "Tick sheets to list what is in their views";
            }
            else if (familyViews.UseActive()) scope = views.Count > 0 ? "From the current view, " + TaModel.SafeName(views[0]) : "From the current view";
            else if (views.Count > 0) scope = "From " + views.Count + " ticked view" + TaCore.Plural(views.Count);
            else scope = "Tick views on the left to list what is in them";
            Find<TextBlock>("TreeScope").Text = scope;
            int links = ticked.Count(s => s.IsLink);
            string detail = ticked.Count + " model" + TaCore.Plural(ticked.Count) + (links > 0 ? " (" + links + " linked)" : "");
            SetStatus("Read " + nodes.Count + " types from " + detail + " in " + views.Count + " view" + TaCore.Plural(views.Count));
            return null;
        }

        private string TreeViewSignature()
        {
            if (FamilySource() == "sheets") return "sheets|" + string.Join(",", familySheets.Ticked.OrderBy(k => k));
            if (familyViews.UseActive()) return "active";
            return string.Join(",", familyViews.Ticked.OrderBy(k => k));
        }

        /// <summary>Ticking views re-reads the Categories by itself, on the same settle as ticking a linked model.</summary>
        private void FamilyViewsChanged()
        {
            UpdateButton();
            PaintSources();
            if (table == null) return;   // still loading
            if (TreeViewSignature() != treeViewsLoaded) ScheduleTreeRead("Reading the ticked views...");
        }

        private void RefreshTree()
        {
            linksTimer.Stop();
            SetStatus("Reading...");
            Submit("read tree", ReadTree, (r, e) =>
            {
                if (e != null) SetStatus("The read failed - see the log", true);
            });
        }

        // ---------- family tab actions ----------

        private void AddTicked()
        {
            List<TaTypeNode> nodes = tree.TickedNodes();
            if (nodes.Count == 0)
            {
                SetStatus("Tick a category, family or type first");
                return;
            }
            int added = table.Add(nodes);
            tree.ClearTicks();
            SetStatus(added + " row" + TaCore.Plural(added) + " added to the table");
            UpdateButton();
            // the rows are in Families to tag now: show them there
            EndGroupSlide();
            var before = new Dictionary<string, bool>(groupsOpen);
            groupsOpen = TaCore.ShowFamiliesGroup(groupsOpen);
            SlideGroups(before);
        }

        private void LinksDrag(double change)
        {
            var scroll = Find<ScrollViewer>("LinksScroll");
            double h = scroll.Height;
            if (double.IsNaN(h)) h = scroll.ActualHeight;
            scroll.Height = TaCore.LinksHeight(h + change);
            scroll.MaxHeight = double.PositiveInfinity;
        }

        private void LinksReset()
        {
            var scroll = Find<ScrollViewer>("LinksScroll");
            scroll.Height = double.NaN;
            scroll.MaxHeight = 110;
            Save();
        }

        private void ApplyLinksHeight()
        {
            double? height = TaCore.SavedLinksHeight(TaCore.Get(Settings, "links_height"));
            if (height == null) return;
            var scroll = Find<ScrollViewer>("LinksScroll");
            scroll.Height = height.Value;
            scroll.MaxHeight = double.PositiveInfinity;
        }

        /// <summary>Untangle and Tag Tidy each lay the new tags out: while one is ticked the other is greyed.</summary>
        private void PaintAfterPlacing()
        {
            var untangleBox = Find<CheckBox>("UntangleCheck");
            var tidyBox = Find<CheckBox>("TidyCheck");
            bool canUntangle = tidyBox.IsChecked != true, canTidy = untangleBox.IsChecked != true;
            untangleBox.IsEnabled = canUntangle;
            tidyBox.IsEnabled = canTidy;
            untangleBox.ToolTip = canUntangle ? null : "Untick Tag Tidy to untangle instead";
            tidyBox.ToolTip = canTidy ? null : "Untick Untangle to use Tag Tidy instead";
        }

        private void AddFromRevit()
        {
            Submit("add from selection", uiapp =>
            {
                List<ElementId> ids = TaModel.SelectedIds(uiapp.ActiveUIDocument);
                if (ids.Count == 0)
                {
                    SetStatus("Nothing is selected in Revit");
                    return null;
                }
                TaSource host = sources.First(s => !s.IsLink);
                List<TaTypeNode> nodes = TaModel.NodesForElements(host, ids);
                if (nodes.Count == 0)
                {
                    SetStatus("The selection holds nothing that can be tagged");
                    return null;
                }
                int added = table.Add(nodes);
                SetStatus(added + " type" + TaCore.Plural(added) + " added from the selection");
                UpdateButton();
                return null;
            }, (r, e) =>
            {
                if (e != null) SetStatus("Adding from the selection failed - see the log", true);
            });
        }

        // ---------- room tab ----------

        private void BuildRoomSources()
        {
            var combo = Find<ComboBox>("RoomSource");
            combo.Items.Clear();
            string wanted = TaCore.Get(Settings, "room_source", TaCore.HostKey);
            int index = 0;
            for (int i = 0; i < sources.Count; i++)
            {
                combo.Items.Add(sources[i].Name);
                if (sources[i].Key == wanted || sources[i].Name == wanted) index = i;
            }
            combo.SelectedIndex = index;
        }

        private string RoomListMode()
        {
            return Find<RadioButton>("RoomBySheets").IsChecked == true ? "sheets" : "views";
        }

        /// <summary>Views or sheets on the right; each keeps its own ticks.</summary>
        private void ShowRoomList()
        {
            bool sheets = RoomListMode() == "sheets";
            Find<Border>("RoomViewHost").Visibility = sheets ? Visibility.Collapsed : Visibility.Visible;
            Find<Border>("RoomSheetsPanel").Visibility = sheets ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RoomListChanged()
        {
            ShowRoomList();
            UpdateButton();
        }

        private TaSource RoomSource()
        {
            int index = Find<ComboBox>("RoomSource").SelectedIndex;
            return index >= 0 && index < sources.Count ? sources[index] : null;
        }

        private void CountRooms(TaSource source)
        {
            if (source == null) return;
            try
            {
                int rooms = TaModel.CollectRooms(source).Count;
                Find<TextBlock>("RoomInfo").Text = rooms + " placed room" + TaCore.Plural(rooms);
            }
            catch (Exception err)
            {
                Find<TextBlock>("RoomInfo").Text = "could not count the rooms - see the log";
                TaCore.Log(err.ToString());
            }
        }

        private void RoomSourceChanged()
        {
            TaSource source = RoomSource();
            if (source == null || reading) return;   // the first count is made by the read inside the command
            Find<TextBlock>("RoomInfo").Text = "counting the rooms...";
            Submit("count rooms", uiapp =>
            {
                CountRooms(source);
                return null;
            }, null);
        }

        private void BuildRoomTags(Document doc)
        {
            var combo = Find<ComboBox>("RoomTagType");
            combo.Items.Clear();
            roomTagTypes = TaModel.ListRoomTagTypes(doc);
            string wanted = TaCore.Get(Settings, "room_tag_type");
            int index = 0;
            for (int i = 0; i < roomTagTypes.Count; i++)
            {
                combo.Items.Add(roomTagTypes[i].Key);
                if (roomTagTypes[i].Key == wanted) index = i;
            }
            if (roomTagTypes.Count > 0) combo.SelectedIndex = index;
            else
            {
                combo.Items.Add("(no room tag family loaded)");
                combo.SelectedIndex = 0;
                combo.IsEnabled = false;
            }
        }

        private KeyValuePair<string, ElementId> RoomTag()
        {
            int index = Find<ComboBox>("RoomTagType").SelectedIndex;
            return index >= 0 && index < roomTagTypes.Count ? roomTagTypes[index] : new KeyValuePair<string, ElementId>("", null);
        }

        // ---------- the run ----------

        private void TabChanged()
        {
            UpdateButton();
            // SelectionChanged bubbles up from every dropdown on the tabs; only a real change of tab refits the window
            int index = Find<TabControl>("Tabs").SelectedIndex;
            if (index == mainTabIndex) return;
            mainTabIndex = index;
            EndGroupSlide();
            RefitWindow();
        }

        private string CurrentTab()
        {
            return Find<TabControl>("Tabs").SelectedIndex == 1 ? "room" : "family";
        }

        /// <summary>Tag All is enabled when there is something to tag and somewhere to tag it; its label says where.</summary>
        public void UpdateButton()
        {
            var button = Find<Button>("TagAllButton");
            if (busy)
            {
                button.IsEnabled = false;
                return;
            }
            bool ready, useActive, sheets;
            int count;
            string label;
            if (CurrentTab() == "room")
            {
                sheets = RoomListMode() == "sheets";
                ready = RoomSource() != null;
                label = "Tag All Rooms";
                useActive = !sheets && roomViews.UseActive();
                count = sheets ? roomSheets.TickedCount() : roomViews.TickedCount();
            }
            else
            {
                sheets = FamilySource() == "sheets";
                ready = table != null && table.Specs().Count > 0;
                label = "Tag All";
                useActive = !sheets && familyViews.UseActive();
                count = sheets ? familySheets.TickedCount() : familyViews.TickedCount();
            }
            if (!useActive && count == 0) ready = false;
            if (!useActive && count > 0) label += " - " + count + (sheets ? " sheet" : " view") + TaCore.Plural(count);
            TaUi.SetLabel(button, label);
            if (table != null) table.Count();
            button.IsEnabled = ready;
        }

        /// <summary>The views a run will work in, or why not. Reads the active view, so it runs inside the event.</summary>
        private List<TaViewRecord> ViewsFor(UIApplication uiapp, bool rooms, out string why)
        {
            why = null;
            TaSource host = sources.FirstOrDefault(s => !s.IsLink);
            if (host == null || !ModelGuard.IsSame(host.Doc, uiapp.ActiveUIDocument.Document))
            {
                why = "Tag All was opened on another model - go back to it, or close this and open it again here";
                return null;
            }
            bool sheets = rooms ? RoomListMode() == "sheets" : FamilySource() == "sheets";
            TaViewTable views = rooms ? roomViews : familyViews;
            TaSheetTable sheetTable = rooms ? roomSheets : familySheets;
            if (!sheets && views.UseActive())
            {
                View view = TaModel.ActiveView(uiapp.ActiveUIDocument);
                if (view == null)
                {
                    why = "There is no active graphical view";
                    return null;
                }
                if (view.IsTemplate)
                {
                    why = "The active view is a view template";
                    return null;
                }
                if (view is ViewSheet)
                {
                    why = "The current view is a sheet - tick the views on it to tag in them instead";
                    return null;
                }
                var record = new TaViewRecord(view);
                if (rooms && !record.IsPlan)
                {
                    why = "Rooms are tagged in plan views - the active view is a " + record.Kind;
                    return null;
                }
                return new List<TaViewRecord> { record };
            }
            if (sheets)
            {
                if (sheetTable.TickedCount() == 0)
                {
                    why = "Tick at least one sheet";
                    return null;
                }
                Dictionary<long, TaViewRecord> byKey = (rooms ? roomViewRecords : familyRecords).ToDictionary(r => r.Key);
                List<TaViewRecord> found = sheetTable.ViewKeys().Where(byKey.ContainsKey).Select(k => byKey[k]).ToList();
                if (found.Count == 0)
                {
                    why = "The ticked sheets carry no view this tab can tag";
                    return null;
                }
                List<TaSheetRecord> empty = sheetTable.EmptyTicked();
                if (empty.Count > 0)
                    SetStatus(string.Join(", ", empty.Select(r => r.Number).Take(6)) + " passed over - no view on " + (empty.Count == 1 ? "it" : "them") + " this tab can tag");
                return found;
            }
            List<TaViewRecord> ticked = views.TickedRecords();
            if (ticked.Count == 0)
            {
                why = "Tick at least one view, or use the current view";
                return null;
            }
            return ticked;
        }

        private void RunClick()
        {
            if (busy) return;
            CollectSettings();
            if (CurrentTab() == "room") RunRooms();
            else RunFamilies();
        }

        private void RunFamilies()
        {
            List<TaSpecRow> rows = table.Specs();
            int unset = table.UnsetCount();
            if (rows.Count == 0)
            {
                if (unset > 0) SetStatus("Choose a tag family for the rows first - every row is still <None>", true);
                else SetStatus("Add families to the table first");
                return;
            }
            if (unset > 0 && !Confirm(unset + " row" + TaCore.Plural(unset) + " still " + (unset == 1 ? "has" : "have") +
                                      " no tag family and will be left untagged. Tag the other " + rows.Count + "?"))
            {
                SetStatus("Cancelled - nothing was changed");
                return;
            }
            bool sheets = FamilySource() == "sheets";
            List<TaSheetRecord> fromSheets = sheets ? familySheets.TickedRecords() : new List<TaSheetRecord>();
            Dictionary<string, string> s = Settings;
            var options = new TaFamilyOptions
            {
                Leader = TaCore.ParseBool(s["leader"]), OffsetX = TaCore.ParseFloat(s["offset_x"], 600), OffsetY = TaCore.ParseFloat(s["offset_y"], 600),
                Elbow = TaCore.ParseBool(s["elbow"]), ElbowMm = TaCore.ParseFloat(s["elbow_mm"], 300), RemovePrevious = TaCore.ParseBool(s["remove_previous"]),
                OnlyUntagged = TaCore.ParseBool(s["only_untagged"]), Untangle = TaCore.ParseBool(s["untangle"]), Tidy = TaCore.ParseBool(s["tidy"]),
            };
            Start("family run", uiapp =>
            {
                string why;
                List<TaViewRecord> records = ViewsFor(uiapp, false, out why);
                if (why != null)
                {
                    SetStatus(why, true);
                    return null;
                }
                runSheets = fromSheets;
                var spec = new TaFamilySpec { Rows = rows, Views = records, Options = options };
                return TaOps.RunFamily(uiapp, spec, Progress, Confirm);
            });
        }

        private void RunRooms()
        {
            TaSource source = RoomSource();
            if (source == null)
            {
                SetStatus("Choose the model holding the rooms");
                return;
            }
            bool sheets = RoomListMode() == "sheets";
            List<TaSheetRecord> fromSheets = sheets ? roomSheets.TickedRecords() : new List<TaSheetRecord>();
            KeyValuePair<string, ElementId> tag = RoomTag();
            bool removeUnassigned = TaCore.ParseBool(Settings["room_remove_unassigned"]);
            bool onlyUntagged = TaCore.ParseBool(Settings["room_only_untagged"]);
            Start("room run", uiapp =>
            {
                string why;
                List<TaViewRecord> records = ViewsFor(uiapp, true, out why);
                if (why != null)
                {
                    SetStatus(why, true);
                    return null;
                }
                runSheets = fromSheets;
                if (sheets) SetStatus(fromSheets.Count + " sheet" + TaCore.Plural(fromSheets.Count) + " -> " + records.Count + " plan view" + TaCore.Plural(records.Count));
                var spec = new TaRoomSpec
                {
                    Source = source, TagTypeId = tag.Value, TagDisplay = tag.Key, Views = records, RemoveUnassigned = removeUnassigned, OnlyUntagged = onlyUntagged,
                };
                return TaOps.RunRoom(uiapp, spec, Progress, Confirm);
            });
        }

        private void Start(string label, Func<UIApplication, object> work)
        {
            busy = true;
            Save();
            Find<ProgressBar>("Progress").Value = 0;
            Find<TextBlock>("ProgressPercent").Text = "0%";
            Find<StackPanel>("ProgressPanel").Visibility = Visibility.Visible;
            UpdateButton();
            SetStatus("Waiting for Revit...");
            if (!Submit(label, work, Finished))
            {
                busy = false;
                Find<StackPanel>("ProgressPanel").Visibility = Visibility.Collapsed;
                UpdateButton();
            }
        }

        /// <summary>Called between transactions only. The bar and its percentage sit in the footer beside Tag All.</summary>
        private void Progress(int done, int total, string text)
        {
            try
            {
                int value = TaCore.Percent(done, total);
                Find<ProgressBar>("Progress").Value = value;
                Find<TextBlock>("ProgressPercent").Text = value + "%";
                SetStatus(text);
                window.IsHitTestVisible = false;
                TaUi.Pump(window);
            }
            catch (Exception)
            {
            }
        }

        private bool Confirm(string message)
        {
            return TaUi.Ask(window, "Tag All", message, mode);
        }

        /// <summary>The bar stays up at 100% while the Done prompt is open, and comes down however this returns.</summary>
        private void Finished(object resultObject, Exception error)
        {
            busy = false;
            window.IsHitTestVisible = true;
            UpdateButton();
            List<TaSheetRecord> sheets = runSheets;
            runSheets = new List<TaSheetRecord>();
            try
            {
                ReportRun(resultObject as TaRunResult, error, sheets);
            }
            finally
            {
                Find<StackPanel>("ProgressPanel").Visibility = Visibility.Collapsed;
            }
        }

        private void ReportRun(TaRunResult result, Exception error, List<TaSheetRecord> sheets)
        {
            if (error != null)
            {
                SetStatus("The run failed - see the log", true);
                string text = error.ToString();
                TaUi.ShowMessage(window, "Tag All failed", "The run threw before it finished. The traceback is in\n" + TaCore.LogPath() + "\n\n" +
                                                           (text.Length > 1200 ? text.Substring(text.Length - 1200) : text), mode);
                return;
            }
            if (result == null) return;   // stopped before the run, with the reason in the status line
            if (result.Cancelled)
            {
                SetStatus("Cancelled - nothing was changed");
                return;
            }
            TaCore.Log("run: " + result.Summary + "; " + result.Problems.Count + " problems; " + result.Notes.Count + " notes");
            foreach (string p in result.Problems) TaCore.Log("  problem: " + p);
            foreach (string n in result.Notes) TaCore.Log("  note: " + n);
            SetStatus(result.Summary, result.Problems.Count > 0);
            if (sheets.Count > 0)
            {
                Find<ProgressBar>("Progress").Value = 100;
                Find<TextBlock>("ProgressPercent").Text = "100%";
                if (TaUi.Ask(window, "Done", TaCore.OpenSheetsPrompt(result.Summary, sheets.Count), mode, sheets.Count == 1 ? "Open sheet" : "Open sheets", "Not now"))
                    OpenSheets(sheets);
            }
            if (TaCore.ShouldShowResults(TaCore.Get(Settings, "show_results"), result.Problems.Count))
                new TaResults(window, result.Summary, result.Problems, result.Notes, mode).Show();
            else if (result.Notes.Count > 0 && result.Created == 0 && result.Deleted == 0) SetStatus(result.Notes[0]);
            // a link ticked mid-run was deferred rather than dropped
            if (!TickedLinkNames().SetEquals(linksLoaded)) ScheduleTreeRead("Reading the ticked models...");
        }

        /// <summary>Open the sheets the run came from, through the ExternalEvent like a write.</summary>
        private void OpenSheets(List<TaSheetRecord> sheets)
        {
            List<ElementId> ids = sheets.Select(r => r.SheetId).ToList();
            Submit("open sheets", uiapp =>
            {
                UIDocument uidoc = uiapp.ActiveUIDocument;
                int opened = 0;
                foreach (ElementId id in ids)
                {
                    var view = uidoc.Document.GetElement(id) as View;
                    if (view == null) continue;
                    try
                    {
                        uidoc.ActiveView = view;
                    }
                    catch (Exception)
                    {
                        uidoc.RequestViewChange(view);
                    }
                    opened++;
                }
                return opened;
            }, (r, e) =>
            {
                int opened = r is int ? (int)r : 0;
                if (e != null) SetStatus("Could not open the sheets - see the log", true);
                else if (opened > 0) SetStatus("Opened " + opened + " sheet" + TaCore.Plural(opened));
                else SetStatus("The sheets no longer exist", true);
            });
        }

        public void SetStatus(string text, bool problem = false)
        {
            var block = Find<TextBlock>("StatusText");
            block.Text = text ?? "";
            block.SetResourceReference(TextBlock.ForegroundProperty, problem ? "RedBrush" : "MutedBrush");
        }

        // ---------- the Family Tags groups ----------

        private T Part<T>(string group, int index) where T : class
        {
            return Find<T>(GroupParts[group][index]);
        }

        private void SetupGroups()
        {
            groupsOpen = TaCore.GroupStart();
            baseMinHeight = window.MinHeight;
            foreach (string group in TaCore.GroupOrder)
            {
                string g = group;
                string toggle = GroupParts[group][0];
                var button = Find<Button>(toggle);
                TaUi.GroupToggle(button, TaUi.GroupFor[toggle][0], TaUi.GroupFor[toggle][1]);
                button.Click += (s, a) => TaUi.Safe(this, "open or shut " + g, () => GroupClicked(g));
                // a click anywhere else on the bar does the same; a button on it marks its own click handled
                Part<Grid>(group, 4).MouseLeftButtonUp += (s, a) =>
                {
                    if (a.Handled) return;
                    a.Handled = true;
                    TaUi.Safe(this, "group header", () => GroupClicked(g));
                };
            }
            PaintGroups();
        }

        /// <summary>Full screen or parked on the taskbar: the window's height is not the groups' to change.</summary>
        private bool WindowBlocked()
        {
            try
            {
                return chrome.IsFull || (chrome.Drawer != null && chrome.Drawer.Busy);
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>Fit or unfit the window at once - after a change of tab, where Room Tags always has the full height.</summary>
        private void RefitWindow()
        {
            bool fit = TaCore.FitWindow(groupsOpen, CurrentTab() == "family", WindowBlocked());
            if (fit == groupsFitted) return;
            if (fit)
            {
                fullHeight = window.ActualHeight;
                window.UpdateLayout();
                double slack = Find<RowDefinition>("GroupsFillerRow").ActualHeight;
                double height = Math.Max(240.0, fullHeight.Value - slack);
                window.MinHeight = Math.Min(baseMinHeight, height);
                window.Height = height;
            }
            else
            {
                window.Height = fullHeight ?? window.ActualHeight;
                window.MinHeight = baseMinHeight;
            }
            groupsFitted = fit;
        }

        private void GroupClicked(string group)
        {
            EndGroupSlide();     // a slide still running lands first
            var before = new Dictionary<string, bool>(groupsOpen);
            groupsOpen = TaCore.ToggleFamilyGroup(groupsOpen, group, ref categoriesOpenedBefore);
            SlideGroups(before);
        }

        /// <summary>
        /// Open and shut groups like a drawer: the final layout is laid out once to learn each opening group's height, then every
        /// changing group's clipping border is eased from its start to its end height, its body pinned at full height.
        /// </summary>
        private void SlideGroups(Dictionary<string, bool> before)
        {
            List<string> opening, closing, steady;
            TaCore.GroupChanges(before, groupsOpen, out opening, out closing, out steady);
            if (opening.Count == 0 && closing.Count == 0)
            {
                PaintGroups();
                return;
            }
            try
            {
                var starts = new Dictionary<string, double>();
                var pins = new Dictionary<string, double>();
                foreach (string g in closing)
                {
                    starts[g] = Part<Border>(g, 3).ActualHeight;
                    pins[g] = Part<FrameworkElement>(g, 1).ActualHeight;
                }
                bool fitAfter = TaCore.FitWindow(groupsOpen, CurrentTab() == "family", WindowBlocked());
                double windowStart = window.ActualHeight;
                bool refit = fitAfter != groupsFitted;
                if (refit && fitAfter) fullHeight = windowStart;
                else if (refit) window.Height = fullHeight ?? windowStart;   // laid out at the height it goes back to, to measure there
                PaintGroups();
                window.UpdateLayout();
                double? windowEnd = null;
                if (refit && fitAfter)
                {
                    double slack = Find<RowDefinition>("GroupsFillerRow").ActualHeight;
                    windowEnd = Math.Max(240.0, windowStart - slack);
                    window.MinHeight = Math.Min(baseMinHeight, windowEnd.Value);
                }
                else if (refit)
                {
                    windowEnd = window.Height;
                    window.Height = windowStart;
                }
                groupsFitted = fitAfter;
                var ends = new Dictionary<string, double>();
                foreach (string g in opening)
                {
                    ends[g] = Part<Border>(g, 3).ActualHeight;
                    pins[g] = Part<FrameworkElement>(g, 1).ActualHeight;
                    starts[g] = 0.0;
                }
                foreach (string g in closing) ends[g] = 0.0;
                foreach (string g in opening.Concat(closing))
                {
                    Part<RowDefinition>(g, 2).Height = GridLength.Auto;
                    var body = Part<FrameworkElement>(g, 1);
                    body.Visibility = Visibility.Visible;
                    body.Height = pins[g];
                    body.VerticalAlignment = VerticalAlignment.Top;
                    Part<Border>(g, 3).Height = starts[g];
                }
                // nothing open throughout to take up the slack: the filler does
                Find<RowDefinition>("GroupsFillerRow").Height = steady.Count > 0 ? new GridLength(0) : TaBuild.Star(1);
                var slide = new GroupSlide
                {
                    Started = TaUi.Now(), Starts = starts, Ends = ends, Window = windowEnd != null ? new[] { windowStart, windowEnd.Value } : null,
                };
                groupSlide = slide;
                slide.Timer = TaUi.Timer(TaCore.DrawerTickMs, GroupTick);
            }
            catch (Exception err)
            {
                TaCore.Log("group slide failed, laying out at once:\n" + err);
                EndGroupSlide();
            }
        }

        private void GroupTick(DispatcherTimer timer)
        {
            GroupSlide slide = groupSlide;
            if (slide == null)
            {
                timer.Stop();
                return;
            }
            try
            {
                double progress = (TaUi.Now() - slide.Started) / TaCore.GroupSlideMs;
                foreach (var entry in slide.Starts) Part<Border>(entry.Key, 3).Height = TaCore.SlideHeight(entry.Value, slide.Ends[entry.Key], progress);
                if (slide.Window != null) window.Height = TaCore.SlideHeight(slide.Window[0], slide.Window[1], progress);
                if (progress >= 1.0) EndGroupSlide();
            }
            catch (Exception err)
            {
                TaCore.Log("group slide tick failed:\n" + err);
                EndGroupSlide();
            }
        }

        /// <summary>Land any slide: stop its timer, unpin every body and border, put the real layout back. Safe with nothing sliding.</summary>
        private void EndGroupSlide()
        {
            GroupSlide slide = groupSlide;
            groupSlide = null;
            if (slide == null) return;
            try
            {
                if (slide.Timer != null) slide.Timer.Stop();
            }
            catch (Exception)
            {
            }
            foreach (string g in TaCore.GroupOrder)
            {
                try
                {
                    var body = Part<FrameworkElement>(g, 1);
                    body.Height = double.NaN;
                    body.VerticalAlignment = VerticalAlignment.Stretch;
                    Part<Border>(g, 3).Height = double.NaN;
                }
                catch (Exception)
                {
                }
            }
            if (slide.Window != null)
            {
                try
                {
                    window.Height = slide.Window[1];
                    if (!groupsFitted) window.MinHeight = baseMinHeight;
                }
                catch (Exception)
                {
                }
            }
            PaintGroups();
        }

        private void PaintGroups()
        {
            bool fillerStar;
            bool[] heights = TaCore.GroupHeights(groupsOpen, out fillerStar);
            for (int i = 0; i < TaCore.GroupOrder.Length; i++)
            {
                string g = TaCore.GroupOrder[i];
                bool open = TaCore.IsOpen(groupsOpen, g);
                Part<RowDefinition>(g, 2).Height = heights[i] ? TaBuild.Star(1) : GridLength.Auto;
                Part<FrameworkElement>(g, 1).Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                var button = Part<Button>(g, 0);
                TaUi.SetGroupOpen(button, open);
                button.ToolTip = open ? "Collapse" : "Expand";
            }
            Find<RowDefinition>("GroupsFillerRow").Height = fillerStar ? TaBuild.Star(1) : new GridLength(0);
        }

        // ---------- closing ----------

        private void CloseClick()
        {
            if (busy)
            {
                SetStatus("A run is in progress - wait for it to finish");
                return;
            }
            window.Close();
        }

        private void OnClosed()
        {
            closed = true;
            linksTimer.Stop();
            Save();
            if (ReferenceEquals(current, this)) current = null;
        }
    }
}
