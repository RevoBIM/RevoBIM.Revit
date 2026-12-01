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
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Tools.SpaceCreator;

using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using RadioButton = System.Windows.Controls.RadioButton;
using Button = System.Windows.Controls.Button;
using Control = System.Windows.Controls.Control;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;
using View = Autodesk.Revit.DB.View;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.SpaceCreator
{
    /// <summary>One ExternalEvent and its job: a modeless window cannot write to the model itself.</summary>
    public sealed class ScEvent : IExternalEventHandler
    {
        private readonly string name;
        private readonly Action<UIApplication> job;
        public readonly ExternalEvent Event;

        public ScEvent(string name, Action<UIApplication> job)
        {
            this.name = name;
            this.job = job;
            Event = ExternalEvent.Create(this);
        }

        public void Execute(UIApplication app)
        {
            try
            {
                job(app);
            }
            catch (Exception ex)
            {
                ScLog.Write(name + " threw: " + ex);
                var window = ScMainWindow.Current;
                if (window != null) window.FailRun(ex);
            }
        }

        public string GetName()
        {
            return "RevoBIM Space Creator - " + name;
        }
    }

    /// <summary>
    /// Space Creator's main window (port of sc_main.py): three tabs (Automatic, Manual, Manage), the shared options and
    /// the footer action that runs whichever tab is open. Modeless, so the model can be picked in while it is open;
    /// every model read that picks and every write goes out through an ExternalEvent.
    /// </summary>
    public sealed class ScMainWindow : IScProgress
    {
        public static ScMainWindow Current;

        public readonly ScChrome Chrome;
        public readonly Document Doc;
        private readonly Window win;
        private readonly TextBlock status;
        private readonly ListBox roomList;
        private readonly TabControl tabs;
        private readonly Button action;
        private readonly List<PickedRoom> picked = new List<PickedRoom>();
        private readonly List<string> debugLines = new List<string>();
        private bool manageLoaded;
        private bool closed;

        private readonly ScEvent runEvent;
        private readonly ScEvent pickEvent;
        private readonly ScEvent addEvent;
        private readonly ScEvent pushEvent;
        private string runMode = "auto";
        private ScOptions runOptions;
        private string pickMode = "pick";
        private string pickSourceKey = "all";
        private Band pickBand;
        private string pickBandLabel = "";
        private List<RoomEntry> addEntries = new List<RoomEntry>();

        private List<KeyValuePair<string, WorksetId>> worksets;
        private ComboBox worksetCombo;
        private bool filteringWorksets;
        private ComboBox sourceCombo;
        private readonly List<string> sourceKeys = new List<string>();
        private ComboBox levelCombo;
        private readonly List<KeyValuePair<string, object>> levelEntries = new List<KeyValuePair<string, object>>();
        private TextBox debugText;
        private FrameworkElement debugPanel;
        private Button debugToggle;

        private readonly ManageGrid grid;

        public ScMainWindow(UIApplication uiapp, Document doc)
        {
            Doc = doc;
            ScChrome.LoadSetting();
            Chrome = new ScChrome("SpaceCreator.xaml", "Space Creator", null, uiapp.MainWindowHandle);
            ScDialogs.Main = Chrome;
            win = Chrome.Win;
            status = (TextBlock)Chrome.Find("StatusText");
            roomList = (ListBox)Chrome.Find("RoomList");
            tabs = (TabControl)Chrome.Find("MainTabs");
            action = (Button)Chrome.Find("ActionButton");

            grid = new ManageGrid(this);
            runEvent = new ScEvent("run", Run);
            pickEvent = new ScEvent("select rooms", PickRooms);
            addEvent = new ScEvent("add rooms from list", app => AddFromList());
            pushEvent = new ScEvent("push spaces up", PushUp);

            WireWorkset();
            WireSources();
            WireManual();
            WireManage();
            WireDebug();
            RestoreSettings();

            tabs.SelectionChanged += OnTabChanged;
            action.Click += OnAction;
            UpdateCount();
            OnTabChanged(null, null);
            win.Closed += (s, a) =>
            {
                closed = true;
                ScLog.ClearSinks();
                if (ReferenceEquals(Current, this)) Current = null;
            };
            ScLog.Write("window opened, version " + ScSettings.Version + " on " + ScCore.DocTitle(doc, "?") + " (Revit " +
                        uiapp.Application.VersionNumber + ")");
        }

        public bool Closed
        {
            get { return closed; }
        }

        public bool SameDocument(Document doc)
        {
            try
            {
                return Doc.IsValidObject && Doc.Equals(doc);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void Show()
        {
            Chrome.Show();
        }

        public void BringBack()
        {
            try
            {
                if (Chrome.Drawer.Parked) Chrome.Drawer.Expand();
                win.Show();
                win.Activate();
            }
            catch (Exception)
            {
            }
        }

        public void SetStatus(string text)
        {
            try
            {
                status.Text = text ?? "";
            }
            catch (Exception)
            {
            }
        }

        public void FailRun(Exception ex)
        {
            Finish();
            SetStatus("Failed: " + ex.Message);
        }

        /// <summary>The document is still open and is the one in front: picks and writes go to the model the window was opened on.</summary>
        private bool DocReady(UIApplication app)
        {
            try
            {
                if (!Doc.IsValidObject)
                {
                    SetStatus("The project this window was opened on has been closed. Close the window and run the tool again.");
                    return false;
                }
                UIDocument active = app.ActiveUIDocument;
                if (active == null || !active.Document.Equals(Doc))
                {
                    SetStatus("Switch back to " + ScCore.DocTitle(Doc, "the project") + " - the window works on the project it was opened on.");
                    return false;
                }
            }
            catch (Exception)
            {
                return false;
            }
            return true;
        }

        /// <summary>Raise() answers Accepted, Pending, Denied or TimedOut; anything but Accepted is said in the status line.</summary>
        private bool Raise(ScEvent ev, string busyMessage)
        {
            ExternalEventRequest answer;
            try
            {
                answer = ev.Event.Raise();
            }
            catch (Exception ex)
            {
                SetStatus("Could not reach Revit: " + ex.Message);
                return false;
            }
            if (answer == ExternalEventRequest.Accepted)
            {
                SetStatus(busyMessage);
                return true;
            }
            if (answer == ExternalEventRequest.Pending)
            {
                SetStatus("Still waiting for Revit to finish the last request.");
                return false;
            }
            SetStatus("Revit is busy - finish or cancel the current command in Revit and try again.");
            return false;
        }

        // ------------------------------------------------------------------ progress (IScProgress)

        private int progressTotal, progressDone, lastPercent;
        private string progressLabel = "";

        public void Start(int total, string label)
        {
            progressTotal = Math.Max(0, total);
            progressDone = 0;
            lastPercent = -1;
            progressLabel = label;
            try
            {
                Chrome.SetBusy(true);
                Chrome.Find("ProgressPanel").Visibility = Visibility.Visible;
                ((ProgressBar)Chrome.Find("RunProgressBar")).Value = 0;
                ((TextBlock)Chrome.Find("ProgressText")).Text = label;
            }
            catch (Exception)
            {
            }
            Pump();
        }

        public void Advance(int count)
        {
            progressDone += count;
            if (progressTotal <= 0) return;
            int percent = progressDone * 100 / progressTotal;
            if (percent == lastPercent) return;
            lastPercent = percent;
            try
            {
                ((ProgressBar)Chrome.Find("RunProgressBar")).Value = percent;
                ((TextBlock)Chrome.Find("ProgressText")).Text = progressLabel + "   " + progressDone + " / " + progressTotal + "   (" + percent + "%)";
            }
            catch (Exception)
            {
            }
            Pump();
        }

        public void Finish()
        {
            try
            {
                Chrome.Find("ProgressPanel").Visibility = Visibility.Collapsed;
                Chrome.SetBusy(false);
            }
            catch (Exception)
            {
            }
            Pump();
        }

        /// <summary>Lets WPF repaint. Never called with a transaction open.</summary>
        private void Pump()
        {
            try
            {
                win.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);
            }
            catch (Exception)
            {
            }
        }

        // ------------------------------------------------------------------ the run (both create tabs, line cleanup, Apply)

        private void Run(UIApplication app)
        {
            if (!DocReady(app)) return;
            View activeView = Doc.ActiveView;
            if (runMode == "delete_lines")
            {
                ScRuns.RunDeleteLines(Doc, picked, SetStatus, this);
                return;
            }
            if (runMode == "manage_apply")
            {
                grid.ApplyPending();
                return;
            }
            if (runOptions == null) return;
            if (runMode == "auto")
            {
                int already;
                List<string[]> created = ScRuns.RunAutomatic(Doc, runOptions, activeView, SetStatus, this, out already);
                if (created != null && created.Count > 0)
                {
                    try
                    {
                        ScDialogs.ShowResults(created, already);
                    }
                    catch (Exception ex)
                    {
                        ScLog.Write("results window failed: " + ex.Message);
                    }
                }
                return;
            }
            if (ScRuns.RunManual(Doc, runOptions, activeView, picked, SetStatus, this))
            {
                roomList.Items.Clear();
                picked.Clear();
                UpdateCount();
            }
        }

        // ------------------------------------------------------------------ shared

        private string Mode()
        {
            int index = tabs.SelectedIndex;
            return index == 1 ? "manual" : index == 2 ? "manage" : "auto";
        }

        private void OnTabChanged(object sender, SelectionChangedEventArgs args)
        {
            // SelectionChanged bubbles up from every ComboBox and ListBox inside the tabs too
            if (args != null && !ReferenceEquals(args.OriginalSource, tabs)) return;
            string mode = Mode();
            FrameworkElement shared = Chrome.Find("SharedPanel");
            if (mode == "manual")
            {
                action.Content = "Create Spaces";
                shared.Visibility = Visibility.Visible;
                SetStatus("Select Rooms: click rooms (they highlight, Tab cycles stacked ones), then Finish.");
            }
            else if (mode == "manage")
            {
                action.Content = "Apply";
                shared.Visibility = Visibility.Collapsed;
                SetStatus("Edit Base / Limit offsets in the table, or Push Spaces Up To Floor. Nothing is written until Apply.");
                if (!manageLoaded)
                {
                    manageLoaded = true;
                    try
                    {
                        grid.Load();
                    }
                    catch (Exception ex)
                    {
                        ScLog.Write("manage: load failed: " + ex);
                    }
                }
            }
            else
            {
                action.Content = "Place Spaces";
                shared.Visibility = Visibility.Visible;
                SetStatus("");
            }
        }

        private void OnAction(object sender, RoutedEventArgs args)
        {
            string mode = Mode();
            if (mode == "manage")
            {
                if (grid.PendingRows().Count == 0)
                {
                    SetStatus("Nothing pending to apply.");
                    return;
                }
                runMode = "manage_apply";
                Raise(runEvent, "Applying...");
                return;
            }
            if (mode == "manual" && picked.Count == 0)
            {
                SetStatus("Add at least one room to the list first.");
                return;
            }
            ScOptions options = ReadOptions();
            options.Save();
            runMode = mode;
            runOptions = options;
            Raise(runEvent, "Working...");
        }

        private bool IsChecked(string name)
        {
            var toggle = Chrome.Find(name) as ToggleButton;
            return toggle != null && toggle.IsChecked == true;
        }

        private void SetChecked(string name, bool value)
        {
            var toggle = Chrome.Find(name) as ToggleButton;
            if (toggle != null) toggle.IsChecked = value;
        }

        /// <summary>A snapshot of the window, taken on the UI thread before the event is raised.</summary>
        private ScOptions ReadOptions()
        {
            var o = new ScOptions
            {
                Scope = IsChecked("ScopeCurrentView") ? "current_view" : "all_project",
                RoomSource = IsChecked("SourceHost") ? "host" : IsChecked("SourceLinks") ? "links" : "both",
                MakeLines = IsChecked("ChkSeparationLines"),
                ClearExisting = IsChecked("ChkClearExisting"),
                BoundaryMode = IsChecked("BoundaryNative") ? "native" : "lines",
                InheritName = IsChecked("ChkInheritName"),
                PushCeiling = IsChecked("ChkPushCeiling"),
                WorksetId = ResolveWorkset(),
            };
            string chosen = WorksetText();
            o.WorksetName = !string.IsNullOrEmpty(chosen) && chosen != ScSettings.NoneWorkset ? chosen : "";
            return o;
        }

        private void RestoreSettings()
        {
            Dictionary<string, string> saved = ScSettings.Load();
            if (saved["scope"] == "all_project") SetChecked("ScopeAllProject", true);
            if (saved["room_source"] == "host") SetChecked("SourceHost", true);
            else if (saved["room_source"] == "links") SetChecked("SourceLinks", true);
            SetChecked("ChkSeparationLines", saved["create_separation_lines"] == "1");
            SetChecked("ChkClearExisting", saved["clear_existing"] == "1");
            SetChecked("ChkInheritName", saved["inherit_room_name"] == "1");
            SetChecked("ChkPushCeiling", saved["push_to_ceiling"] == "1");
            if (saved["boundary_mode"] == "native") SetChecked("BoundaryNative", true);
        }

        // ------------------------------------------------------------------ workset (an editable combo that filters as you type)

        private void WireWorkset()
        {
            worksets = ScCore.UserWorksets(Doc);
            worksetCombo = (ComboBox)Chrome.Find("WorksetCombo");
            worksetCombo.KeyUp += OnWorksetKeyUp;
            RebuildWorksets("");
            worksetCombo.Text = ScSettings.NoneWorkset;
            string remembered = ScSettings.Get("workset_name");
            if (!string.IsNullOrEmpty(remembered))
            {
                for (int i = 0; i < worksetCombo.Items.Count; i++)
                {
                    if ((worksetCombo.Items[i] as string) != remembered) continue;
                    worksetCombo.SelectedIndex = i;
                    worksetCombo.Text = remembered;
                    break;
                }
            }
        }

        private void RebuildWorksets(string filter)
        {
            worksetCombo.Items.Clear();
            worksetCombo.Items.Add(ScSettings.NoneWorkset);
            string needle = (filter ?? "").Trim().ToLowerInvariant();
            foreach (var ws in worksets)
                if (needle.Length == 0 || ws.Key.ToLowerInvariant().Contains(needle)) worksetCombo.Items.Add(ws.Key);
        }

        private void OnWorksetKeyUp(object sender, KeyEventArgs args)
        {
            if (filteringWorksets) return;
            filteringWorksets = true;
            try
            {
                string typed = worksetCombo.Text;
                RebuildWorksets(typed);
                worksetCombo.Text = typed;
                try
                {
                    var editable = worksetCombo.Template.FindName("PART_EditableTextBox", worksetCombo) as TextBox;
                    if (editable != null) editable.CaretIndex = (typed ?? "").Length;
                }
                catch (Exception)
                {
                }
                worksetCombo.IsDropDownOpen = true;
            }
            finally
            {
                filteringWorksets = false;
            }
        }

        private string WorksetText()
        {
            var chosen = worksetCombo.SelectedItem as string;
            if (!string.IsNullOrEmpty(chosen)) return chosen;
            return worksetCombo.Text ?? "";
        }

        private WorksetId ResolveWorkset()
        {
            string chosen = WorksetText();
            if (string.IsNullOrEmpty(chosen) || chosen == ScSettings.NoneWorkset) return null;
            foreach (var ws in worksets)
                if (ws.Key == chosen) return ws.Value;
            return null;
        }

        // ------------------------------------------------------------------ manual: sources and levels

        private void WireSources()
        {
            sourceCombo = (ComboBox)Chrome.Find("RoomSourceCombo");
            sourceKeys.Add("all");
            sourceCombo.Items.Add("All sources");
            foreach (RoomSource source in ScCore.RoomSources(Doc))
            {
                sourceCombo.Items.Add(source.Label);
                sourceKeys.Add(source.Key);
            }
            sourceCombo.SelectedIndex = 0;
            levelCombo = (ComboBox)Chrome.Find("LevelCombo");
            RebuildLevels();
            sourceCombo.SelectionChanged += (s, a) => RebuildLevels();
        }

        private string SourceKey()
        {
            int index = sourceCombo.SelectedIndex;
            return index >= 0 && index < sourceKeys.Count ? sourceKeys[index] : "all";
        }

        private void RebuildLevels()
        {
            levelCombo.Items.Clear();
            levelEntries.Clear();
            levelEntries.Add(new KeyValuePair<string, object>("This view (what it shows)", "view"));
            levelEntries.Add(new KeyValuePair<string, object>("All levels", null));
            try
            {
                List<RoomSource> sources = ScCore.FilterSources(ScCore.RoomSources(Doc), SourceKey());
                foreach (var level in ScCore.SourceLevels(sources))
                    levelEntries.Add(new KeyValuePair<string, object>(level.Key + "   (" + ScCore.Mm(level.Value) + " mm)", ScCore.BandForElevation(level.Value)));
            }
            catch (Exception ex)
            {
                ScLog.Write("levels: " + ex.Message);
            }
            foreach (var entry in levelEntries) levelCombo.Items.Add(entry.Key);
            levelCombo.SelectedIndex = 0;
        }

        /// <summary>"This view" is resolved against the active view when picking starts, not when the window opened.</summary>
        private Band SelectedBand(out string label)
        {
            int index = levelCombo.SelectedIndex;
            if (index < 0 || index >= levelEntries.Count)
            {
                label = "every level";
                return null;
            }
            label = levelEntries[index].Key;
            object value = levelEntries[index].Value;
            if (value as string == "view") return ScCore.BandForView(Doc.ActiveView);
            return value as Band;
        }

        private void StartPick(string mode)
        {
            pickMode = mode;
            pickSourceKey = SourceKey();
            pickBand = SelectedBand(out pickBandLabel);
            Raise(pickEvent, mode == "pick" ? "Click rooms, then Finish on the options bar." : "Drag a box round the rooms. Escape when done.");
        }

        private void WireManual()
        {
            ((Button)Chrome.Find("PickButton")).Click += (s, a) => StartPick("pick");
            ((Button)Chrome.Find("BoxSelectButton")).Click += (s, a) => StartPick("box");
            ((Button)Chrome.Find("FromListButton")).Click += OnFromList;
            ((Button)Chrome.Find("DiagnoseButton")).Click += OnDiagnose;
            ((Button)Chrome.Find("RemoveButton")).Click += OnRemove;
            ((Button)Chrome.Find("ClearButton")).Click += (s, a) =>
            {
                roomList.Items.Clear();
                picked.Clear();
                UpdateCount();
                SetStatus("List cleared.");
            };
            ((Button)Chrome.Find("DeleteLinesButton")).Click += (s, a) =>
            {
                if (picked.Count == 0)
                {
                    SetStatus("The list is empty - nothing to clear.");
                    return;
                }
                runMode = "delete_lines";
                Raise(runEvent, "Deleting separation lines...");
            };
        }

        private void OnFromList(object sender, RoutedEventArgs args)
        {
            List<RoomEntry> entries = ScCore.ListAllRooms(Doc);
            string key = SourceKey();
            if (key != "all")
            {
                var wanted = new HashSet<string>(ScCore.FilterSources(ScCore.RoomSources(Doc), key).Select(s => s.Label));
                entries = entries.Where(e => wanted.Contains(e.LinkTitle)).ToList();
            }
            if (entries.Count == 0)
            {
                SetStatus("No rooms found in the selected source.");
                return;
            }
            List<RoomEntry> chosen = ScDialogs.ShowRoomList(entries);
            if (chosen.Count == 0) return;
            addEntries = chosen;
            Raise(addEvent, "Adding rooms...");
        }

        private void OnDiagnose(object sender, RoutedEventArgs args)
        {
            List<string> lines;
            try
            {
                lines = ScCore.DiagnoseRooms(Doc, Doc.ActiveView, SourceKey());
            }
            catch (Exception ex)
            {
                lines = new List<string> { "Diagnosis failed:", ex.ToString() };
            }
            ScDialogs.ShowReport(lines);
        }

        private void OnRemove(object sender, RoutedEventArgs args)
        {
            var indices = new List<int>();
            foreach (object item in roomList.SelectedItems)
            {
                int index = roomList.Items.IndexOf(item);
                if (index >= 0) indices.Add(index);
            }
            foreach (int index in indices.OrderByDescending(i => i))
            {
                roomList.Items.RemoveAt(index);
                if (index < picked.Count) picked.RemoveAt(index);
            }
            UpdateCount();
            SetStatus(picked.Count + " room(s) listed.");
        }

        private void UpdateCount()
        {
            ((TextBlock)Chrome.Find("PickedCount")).Text = picked.Count + " room" + (picked.Count == 1 ? "" : "s");
        }

        // ------------------------------------------------------------------ manual: picking (read-only - nothing is written to the model)

        private sealed class LinkedRoomFilter : ISelectionFilter
        {
            private readonly Document doc;

            public LinkedRoomFilter(Document doc)
            {
                this.doc = doc;
            }

            public bool AllowElement(Element element)
            {
                return true;      // the candidate here is the link instance; AllowReference narrows it to rooms
            }

            public bool AllowReference(Reference reference, XYZ position)
            {
                try
                {
                    var link = doc.GetElement(reference.ElementId) as RevitLinkInstance;
                    Document linkDoc = link == null ? null : link.GetLinkDocument();
                    if (linkDoc == null) return false;
                    return linkDoc.GetElement(reference.LinkedElementId) is Room;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        private sealed class HostRoomFilter : ISelectionFilter
        {
            public bool AllowElement(Element element)
            {
                return element is Room;
            }

            public bool AllowReference(Reference reference, XYZ position)
            {
                return true;
            }
        }

        /// <summary>
        /// Select Rooms (PickObjects, so Revit gives Finish / Cancel and Tab cycles stacked rooms) or Box Select (PickBox
        /// until Escape; a drag takes every room whose point is inside, a click the room under it). Rooms and links are
        /// made visible for the pick and the view is put back exactly as it was afterwards.
        /// </summary>
        private void PickRooms(UIApplication app)
        {
            if (!DocReady(app)) return;
            UIDocument uidoc = app.ActiveUIDocument;
            View activeView = Doc.ActiveView;

            var restoreCats = new List<ElementId>();
            var restoreLinks = new List<KeyValuePair<ElementId, object>>();
            string visError = null;
            try
            {
                using (var t = new Transaction(Doc, "RevoBIM - show rooms for picking"))
                {
                    t.Start();
                    string catError, linkError;
                    restoreCats = ScCore.ShowRoomCategories(Doc, activeView, out catError);
                    restoreLinks = ScCore.ForceLinksByHostView(Doc, activeView, out linkError);
                    visError = catError ?? linkError;
                    t.Commit();
                }
            }
            catch (Exception ex)
            {
                visError = ex.Message;
                restoreCats.Clear();
                restoreLinks.Clear();
            }

            List<RoomSource> sources = ScCore.FilterSources(ScCore.RoomSources(Doc), pickSourceKey);
            var roomCache = new Dictionary<string, List<Room>>();
            var loopCache = new Dictionary<Room, List<List<double[]>>>();
            Band band = pickBand;
            ScLog.Write("selecting within " + ScCore.DescribeBand(band) + "  (" + pickBandLabel + ")");

            int added = 0, already = 0, misses = 0, available = 0;
            try
            {
                available = ScCore.CountRooms(sources, roomCache);
            }
            catch (Exception ex)
            {
                ScLog.Write("count rooms failed: " + ex.Message);
            }
            ScLog.Write("session start: source_key=" + pickSourceKey + " sources=" + sources.Count + " rooms_available=" + available +
                        " view=" + (activeView == null ? "?" : activeView.Name));

            try
            {
                if (pickMode == "pick")
                {
                    bool hostOnly = pickSourceKey == "host";
                    ScLog.Write("pick mode: " + (hostOnly ? "host rooms" : "linked rooms"));
                    IList<Reference> references = new List<Reference>();
                    try
                    {
                        references = hostOnly
                            ? uidoc.Selection.PickObjects(ObjectType.Element, new HostRoomFilter(), "Click rooms - Tab cycles stacked rooms - Finish when done")
                            : uidoc.Selection.PickObjects(ObjectType.LinkedElement, new LinkedRoomFilter(Doc), "Click rooms - Tab cycles stacked rooms - Finish when done");
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                    {
                        ScLog.Write("selection cancelled");
                    }
                    catch (Exception ex)
                    {
                        ScLog.Write("PickObjects raised: " + ex.Message);
                        SetStatus("Selection failed: " + ex.Message + "  Press Diagnose for detail.");
                    }

                    var hits = new List<KeyValuePair<RevitLinkInstance, Room>>();
                    foreach (Reference reference in references)
                    {
                        RevitLinkInstance link = null;
                        Room room = null;
                        try
                        {
                            if (hostOnly) room = Doc.GetElement(reference.ElementId) as Room;
                            else
                            {
                                link = Doc.GetElement(reference.ElementId) as RevitLinkInstance;
                                room = link.GetLinkDocument().GetElement(reference.LinkedElementId) as Room;
                            }
                        }
                        catch (Exception ex)
                        {
                            ScLog.Write("could not resolve a picked room: " + ex.Message);
                        }
                        if (room == null)
                        {
                            misses++;
                            continue;
                        }
                        string nm = ScCore.ElementName(room);
                        ScLog.Write("picked: " + (string.IsNullOrEmpty(nm) ? "(unnamed)" : nm));
                        hits.Add(new KeyValuePair<RevitLinkInstance, Room>(link, room));
                    }
                    if (hits.Count > 0)
                    {
                        int a, b;
                        AddHits(hits, out a, out b);
                        added += a;
                        already += b;
                    }
                    string msg = added + " room(s) added. " + picked.Count + " total.";
                    if (already > 0) msg += " " + already + " already listed.";
                    if (misses > 0) msg += " " + misses + " pick(s) did not resolve.";
                    if (added == 0) msg += " Nothing was added - try Box Select or From List.";
                    if (visError != null) msg += " (visibility: " + visError + ")";
                    SetStatus(msg);
                }
                else if (available == 0)
                {
                    SetStatus("No placed rooms found in the selected source, so a box has nothing to work out. Try Select Rooms, or press Diagnose.");
                    ScLog.Write("aborted before PickBox: no rooms in source");
                }
                else
                {
                    while (true)
                    {
                        PickedBox box;
                        try
                        {
                            box = uidoc.Selection.PickBox(PickBoxStyle.Crossing, "Drag a box around the rooms to add, or click one - Escape when finished");
                        }
                        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                        {
                            break;
                        }
                        catch (Exception ex)
                        {
                            ScLog.Write("PickBox raised: " + ex.Message);
                            SetStatus("Selection failed: " + ex.Message + "  Press Diagnose for detail.");
                            break;
                        }
                        XYZ min = box.Min, max = box.Max;
                        ScLog.Write(string.Format(CultureInfo.InvariantCulture, "box: min=({0:F2},{1:F2},{2:F2}) max=({3:F2},{4:F2},{5:F2})",
                                                  min.X, min.Y, min.Z, max.X, max.Y, max.Z));
                        var hits = new List<KeyValuePair<RevitLinkInstance, Room>>();
                        if (ScCore.IsClickNotBox(min, max))
                        {
                            RevitLinkInstance link;
                            Room room = ScCore.FindRoomInSources(sources, min, roomCache, loopCache, band, out link);
                            if (room != null) hits.Add(new KeyValuePair<RevitLinkInstance, Room>(link, room));
                        }
                        else hits = ScCore.RoomsInBox(sources, min, max, roomCache, loopCache, band);
                        ScLog.Write("hits: " + hits.Count);
                        if (hits.Count == 0)
                        {
                            misses++;
                            SetStatus("Nothing in that selection. " + available + " room(s) available in the chosen source. " + picked.Count + " listed so far.");
                            continue;
                        }
                        int a, b;
                        AddHits(hits, out a, out b);
                        added += a;
                        already += b;
                        SetStatus(added + " added this session, " + picked.Count + " listed. Escape when finished.");
                    }
                    string msg = added + " room(s) added. " + picked.Count + " total.";
                    if (already > 0) msg += " " + already + " already listed.";
                    if (misses > 0) msg += " " + misses + " empty selection(s).";
                    if (added == 0) msg += " Nothing was added - From List always works.";
                    if (visError != null) msg += " (visibility: " + visError + ")";
                    SetStatus(msg);
                }
            }
            finally
            {
                if (restoreCats.Count > 0 || restoreLinks.Count > 0)
                {
                    try
                    {
                        using (var t = new Transaction(Doc, "RevoBIM - restore view visibility"))
                        {
                            t.Start();
                            ScCore.RestoreCategoryVisibility(activeView, restoreCats);
                            ScCore.RestoreLinkOverrides(activeView, restoreLinks);
                            t.Commit();
                        }
                    }
                    catch (Exception ex)
                    {
                        ScLog.Write("restore visibility failed: " + ex.Message);
                    }
                }
                ScLog.Write("session end: picked_rooms=" + picked.Count + " list_items=" + roomList.Items.Count);
                try
                {
                    win.Show();
                    win.Activate();
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>Adds picked rooms to the list (read-only; nothing is created until Create Spaces).</summary>
        private void AddHits(List<KeyValuePair<RevitLinkInstance, Room>> hits, out int added, out int already)
        {
            added = 0;
            already = 0;
            var keys = new HashSet<string>(picked.Select(p => p.Key()));
            foreach (var hit in hits)
            {
                Room room = hit.Value;
                string label = ScCore.ElementName(room);
                if (string.IsNullOrEmpty(label)) label = "(unnamed)";
                PickedRoom entry;
                try
                {
                    Level level = ScCore.RoomLevel(room);
                    entry = new PickedRoom
                    {
                        LinkInstanceId = hit.Key == null ? null : hit.Key.Id,
                        LinkDocTitle = hit.Key == null ? "This model" : ScCore.DocTitle(hit.Key.GetLinkDocument()),
                        RoomId = room.Id,
                        RoomName = ScCore.ElementName(room),
                        RoomNumber = ScCore.RoomNumber(room),
                        LevelName = level == null ? "" : ScCore.ElementName(level),
                    };
                }
                catch (Exception ex)
                {
                    ScLog.Write("  SKIP " + label + " - could not build entry: " + ex.Message);
                    continue;
                }
                if (!keys.Add(entry.Key()))
                {
                    already++;
                    ScLog.Write("  already listed: " + label);
                    continue;
                }
                picked.Add(entry);
                roomList.Items.Add(entry.Display());
                UpdateCount();
                ScLog.Write("  ADDED " + entry.Display() + "  (list now holds " + roomList.Items.Count + ")");
                added++;
            }
        }

        private void AddFromList()
        {
            List<RoomEntry> chosen = addEntries;
            addEntries = new List<RoomEntry>();
            if (chosen.Count == 0) return;
            int added = 0, already = 0;
            var keys = new HashSet<string>(picked.Select(p => p.Key()));
            foreach (RoomEntry record in chosen)
            {
                var entry = new PickedRoom
                {
                    LinkInstanceId = record.Link == null ? null : record.Link.Id,
                    LinkDocTitle = record.LinkTitle,
                    RoomId = record.RoomId,
                    RoomName = record.Name,
                    RoomNumber = record.Number,
                    LevelName = record.Level ?? "",
                };
                if (!keys.Add(entry.Key()))
                {
                    already++;
                    continue;
                }
                picked.Add(entry);
                roomList.Items.Add(entry.Display());
                added++;
            }
            UpdateCount();
            string msg = added + " room(s) added. " + picked.Count + " total.";
            if (already > 0) msg += " " + already + " already listed.";
            SetStatus(msg);
            ScLog.Write("from list: added=" + added + " already=" + already + " total=" + picked.Count);
        }

        // ------------------------------------------------------------------ manage

        private void WireManage()
        {
            ((Button)Chrome.Find("PushUpButton")).Click += (s, a) => Raise(pushEvent, "Select spaces in the model, then Finish.");
            ((Button)Chrome.Find("ManageRefreshButton")).Click += (s, a) =>
            {
                if (grid.PendingRows().Count > 0)
                {
                    SetStatus("Refresh discards pending edits - press Discard Pending first if that is intended.");
                    return;
                }
                grid.Load();
                SetStatus("Space list refreshed.");
            };
            ((Button)Chrome.Find("ManageDiscardButton")).Click += (s, a) =>
            {
                grid.Discard();
                SetStatus("Pending edits discarded.");
            };
        }

        private sealed class SpaceFilter : ISelectionFilter
        {
            public bool AllowElement(Element element)
            {
                try
                {
                    return element.Category != null && element.Category.Id.Value == (long)BuiltInCategory.OST_MEPSpaces;
                }
                catch (Exception)
                {
                    return false;
                }
            }

            public bool AllowReference(Reference reference, XYZ position)
            {
                return true;
            }
        }

        /// <summary>Select spaces and work out how far up each can go. Writes nothing: each result is a pending value or a flag.</summary>
        private void PushUp(UIApplication app)
        {
            if (!DocReady(app)) return;
            IList<Reference> references;
            try
            {
                references = app.ActiveUIDocument.Selection.PickObjects(ObjectType.Element, new SpaceFilter(), "Select the spaces to push up - Finish when done");
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                SetStatus("Selection cancelled.");
                return;
            }
            catch (Exception ex)
            {
                SetStatus("Selection failed: " + ex.Message);
                ScLog.Write("push up: PickObjects raised: " + ex.Message);
                return;
            }
            if (references == null || references.Count == 0)
            {
                SetStatus("No spaces selected.");
                return;
            }
            if (grid.Rows.Count == 0) grid.Load();
            List<BoundingBoxXYZ> floors = ScManage.FloorBoxes(Doc);
            ScLog.Write("PUSH UP: " + references.Count + " selected, " + floors.Count + " floor(s) in the model");
            int pushed = 0, flagged = 0, missing = 0;
            foreach (Reference reference in references)
            {
                SpaceRow row = grid.RowById(ScCore.IdValue(reference.ElementId));
                if (row == null)
                {
                    missing++;
                    continue;
                }
                double target;
                string reason;
                int? newLimit = ScManage.ComputePushTarget(row, floors, grid.Rows, out target, out reason);
                string label = (row.Number + " " + row.Name).Trim();
                if (newLimit == null)
                {
                    row.Flag = reason;
                    row.Status = "";
                    flagged++;
                    ScLog.Write("  " + label + ": FLAGGED - " + reason);
                    continue;
                }
                row.Flag = "";
                row.PendingLimit = newLimit;
                // anchor the top to the space's own level so the offset alone carries the height
                try
                {
                    Level own = ScCore.RoomLevel((SpatialElement)Doc.GetElement(row.Id));
                    row.PendingUpperId = own.Id;
                    row.PendingUpper = ScCore.ElementName(own);
                }
                catch (Exception)
                {
                }
                row.Status = "push to " + ScCore.Mm(target) + "mm (" + row.LimitOffset + " -> " + newLimit.Value + ")";
                pushed++;
                ScLog.Write("  " + label + ": limit " + row.LimitOffset + " -> " + newLimit.Value + "mm");
            }
            grid.Refresh();
            string msg = pushed + " space(s) set to push, " + flagged + " flagged. Review the list, then Apply.";
            if (missing > 0) msg += " " + missing + " not in the list - press Refresh.";
            SetStatus(msg);
        }

        // ------------------------------------------------------------------ debug log

        private void WireDebug()
        {
            debugPanel = Chrome.Find("DebugPanel");
            debugText = (TextBox)Chrome.Find("DebugText");
            debugToggle = (Button)Chrome.Find("DebugToggleButton");
            ScLog.ClearSinks();
            ScLog.AddSink(DebugSink);
            debugToggle.Click += (s, a) =>
            {
                if (debugPanel.Visibility == Visibility.Visible)
                {
                    debugPanel.Visibility = Visibility.Collapsed;
                    debugToggle.Content = "+  Debug log";
                }
                else
                {
                    debugPanel.Visibility = Visibility.Visible;
                    debugToggle.Content = "-  Debug log";
                    debugText.ScrollToEnd();
                }
            };
            ((Button)Chrome.Find("DebugSelectButton")).Click += (s, a) =>
            {
                debugText.Focus();
                debugText.SelectAll();
            };
            ((Button)Chrome.Find("DebugClearButton")).Click += (s, a) =>
            {
                debugLines.Clear();
                debugText.Text = "";
            };
            debugLines.Add(ScSettings.BuildInfo());
            debugText.Text = string.Join("\n", debugLines);
        }

        private void DebugSink(string line)
        {
            if (!win.Dispatcher.CheckAccess()) return;
            debugLines.Add(line);
            if (debugLines.Count > 400) debugLines.RemoveRange(0, debugLines.Count - 400);
            try
            {
                debugText.Text = string.Join("\n", debugLines);
                debugText.ScrollToEnd();
            }
            catch (Exception)
            {
            }
        }

        // ------------------------------------------------------------------ the Manage table

        /// <summary>
        /// The space table (sc_manage.ManageGrid): a plain list of rows rebuilt in code on every sort, group, search or
        /// edit. Row state is a wash on the whole row - orange pending, red flagged, green applied.
        /// </summary>
        private sealed class ManageGrid
        {
            private static readonly ScColumn[] Columns =
            {
                new ScColumn("level", "Level", 1.2, 110), new ScColumn("number", "Number", 0.8, 80), new ScColumn("name", "Name", 2.0, 160),
                new ScColumn("base", "Base mm", 0.75, 86), new ScColumn("limit", "Limit mm", 0.75, 86), new ScColumn("upper", "Upper Limit", 1.2, 110),
                new ScColumn("height", "Height", 0.65, 70), new ScColumn("status", "Status", 2.0, 160),
            };

            private static readonly string[] Groups = { "None", "Level", "Upper Limit", "Status" };

            private readonly ScMainWindow owner;
            private readonly ListBox list;
            private readonly TextBox search;
            private readonly ComboBox groupCombo;
            private readonly CheckBox flaggedOnly;
            private readonly TextBlock summary;
            private readonly ScSortHeader header;
            private readonly Dictionary<long, SpaceRow> byId = new Dictionary<long, SpaceRow>();
            public List<SpaceRow> Rows = new List<SpaceRow>();
            private bool rebuilding;

            public ManageGrid(ScMainWindow owner)
            {
                this.owner = owner;
                ScChrome c = owner.Chrome;
                list = (ListBox)c.Find("ManageList");
                search = (TextBox)c.Find("ManageSearch");
                groupCombo = (ComboBox)c.Find("ManageGroupCombo");
                flaggedOnly = (CheckBox)c.Find("ManageFlaggedOnly");
                summary = (TextBlock)c.Find("ManageSummary");
                header = new ScSortHeader((Grid)c.Find("ManageHeader"), Columns, Refresh, "level");
                foreach (string g in Groups) groupCombo.Items.Add(g);
                groupCombo.SelectedIndex = 0;
                groupCombo.SelectionChanged += (s, a) => Refresh();
                search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => Refresh());
                flaggedOnly.Click += (s, a) => Refresh();
            }

            public void Load()
            {
                Rows = ScManage.AllRows(owner.Doc);
                byId.Clear();
                foreach (SpaceRow r in Rows) byId[r.IdValue] = r;
                ScLog.Write("manage: loaded " + Rows.Count + " space(s)");
                Refresh();
            }

            public SpaceRow RowById(long id)
            {
                SpaceRow r;
                return byId.TryGetValue(id, out r) ? r : null;
            }

            public List<SpaceRow> PendingRows()
            {
                return Rows.Where(r => r.IsPending).ToList();
            }

            public void Discard()
            {
                foreach (SpaceRow r in Rows)
                {
                    r.PendingBase = null;
                    r.PendingLimit = null;
                    r.PendingUpperId = null;
                    r.PendingUpper = "";
                    r.Status = "";
                    r.Flag = "";
                }
                Refresh();
            }

            private int Compare(SpaceRow a, SpaceRow b)
            {
                int c;
                switch (header.Key)
                {
                    case "number":
                        return ScCore.NaturalCompare(a.Number, b.Number);
                    case "name":
                        return string.CompareOrdinal(ScCore.Lower(a.Name), ScCore.Lower(b.Name));
                    case "base":
                        return a.ShownBase.CompareTo(b.ShownBase);
                    case "limit":
                        return a.ShownLimit.CompareTo(b.ShownLimit);
                    case "upper":
                        c = (a.UpperLevelElev ?? 0.0).CompareTo(b.UpperLevelElev ?? 0.0);
                        return c != 0 ? c : string.CompareOrdinal(a.UpperLevel ?? "", b.UpperLevel ?? "");
                    case "height":
                        return a.Height.CompareTo(b.Height);
                    case "status":
                        return string.CompareOrdinal(Status(a), Status(b));
                    default:
                        c = a.LevelElev.CompareTo(b.LevelElev);
                        return c != 0 ? c : ScCore.NaturalCompare(a.Number, b.Number);
                }
            }

            private static string Status(SpaceRow r)
            {
                return !string.IsNullOrEmpty(r.Flag) ? r.Flag : r.Status ?? "";
            }

            private List<SpaceRow> VisibleRows()
            {
                string needle = (search.Text ?? "").Trim().ToLowerInvariant();
                bool onlyFlagged = flaggedOnly.IsChecked == true;
                var rows = new List<SpaceRow>();
                foreach (SpaceRow r in Rows)
                {
                    if (onlyFlagged && string.IsNullOrEmpty(r.Flag)) continue;
                    if (needle.Length > 0)
                    {
                        string hay = string.Join(" ", new[] { r.Level, r.Number, r.Name, r.UpperLevel, r.Status, r.Flag }).ToLowerInvariant();
                        if (!hay.Contains(needle)) continue;
                    }
                    rows.Add(r);
                }
                return ScDialogs.StableSort(rows, Compare, header.Descending);
            }

            /// <summary>(order, label) of a row's group.</summary>
            private static KeyValuePair<double, string> GroupOf(SpaceRow r, string mode)
            {
                if (mode == "Level") return new KeyValuePair<double, string>(r.LevelElev, string.IsNullOrEmpty(r.Level) ? "(no level)" : r.Level);
                if (mode == "Upper Limit") return new KeyValuePair<double, string>(r.UpperLevelElev ?? 0.0, string.IsNullOrEmpty(r.UpperLevel) ? "(none)" : r.UpperLevel);
                string label = !string.IsNullOrEmpty(r.Flag) ? "Flagged" : r.IsPending ? "Pending" : "Unchanged";
                return new KeyValuePair<double, string>(label == "Flagged" ? 0 : label == "Pending" ? 1 : 2, label);
            }

            public void Refresh()
            {
                rebuilding = true;
                try
                {
                    list.Items.Clear();
                    List<SpaceRow> rows = VisibleRows();
                    int gi = groupCombo.SelectedIndex;
                    string mode = gi >= 0 && gi < Groups.Length ? Groups[gi] : "None";
                    if (mode == "None")
                    {
                        foreach (SpaceRow r in rows) list.Items.Add(RowItem(r));
                    }
                    else
                    {
                        // groups keep the sort order of their first member
                        var order = new List<KeyValuePair<double, string>>();
                        var buckets = new Dictionary<KeyValuePair<double, string>, List<SpaceRow>>();
                        foreach (SpaceRow r in rows)
                        {
                            KeyValuePair<double, string> g = GroupOf(r, mode);
                            List<SpaceRow> bucket;
                            if (!buckets.TryGetValue(g, out bucket))
                            {
                                buckets[g] = bucket = new List<SpaceRow>();
                                order.Add(g);
                            }
                            bucket.Add(r);
                        }
                        foreach (var g in order)
                        {
                            list.Items.Add(ScTable.GroupItem(g.Value, buckets[g].Count));
                            foreach (SpaceRow r in buckets[g]) list.Items.Add(RowItem(r));
                        }
                    }
                    int pending = Rows.Count(r => r.IsPending);
                    int flagged = Rows.Count(r => !string.IsNullOrEmpty(r.Flag));
                    string text = rows.Count + " of " + Rows.Count + " spaces";
                    if (pending > 0) text += "   |   " + pending + " pending";
                    if (flagged > 0) text += "   |   " + flagged + " flagged";
                    summary.Text = text;
                }
                finally
                {
                    rebuilding = false;
                }
            }

            private ListBoxItem RowItem(SpaceRow r)
            {
                string wash, statusKey;
                if (!string.IsNullOrEmpty(r.Flag))
                {
                    wash = "WashRed";
                    statusKey = "Red";
                }
                else if (r.IsPending)
                {
                    wash = "WashOrange";
                    statusKey = "Orange";
                }
                else if (r.Status == "applied")
                {
                    wash = "WashGreen";
                    statusKey = "Green";
                }
                else
                {
                    wash = null;
                    statusKey = "Muted";
                }
                Grid g = ScTable.RowGrid(Columns);
                ScTable.TextCell(g, 0, r.Level);
                ScTable.TextCell(g, 1, r.Number);
                ScTable.TextCell(g, 2, r.Name, "Text", true);
                EditCell(g, 3, r, true);
                EditCell(g, 4, r, false);
                ScTable.TextCell(g, 5, string.IsNullOrEmpty(r.PendingUpper) ? r.UpperLevel : r.PendingUpper, r.PendingUpperId != null ? "Orange" : "Text");
                ScTable.TextCell(g, 6, r.Height.ToString(CultureInfo.InvariantCulture), "Muted");
                ScTable.TextCell(g, 7, Status(r), statusKey);
                return ScTable.RowItem(g, wash, r.IdValue);
            }

            private void EditCell(Grid g, int index, SpaceRow r, bool isBase)
            {
                int? pending = isBase ? r.PendingBase : r.PendingLimit;
                var box = new TextBox
                {
                    Text = (isBase ? r.ShownBase : r.ShownLimit).ToString(CultureInfo.InvariantCulture),
                    MinHeight = 26,
                    Margin = new Thickness(3, 0, 3, 0),
                    Padding = new Thickness(4, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Tag = null,
                    ToolTip = "Millimetres. Edit, then Tab or click away. Applied with Apply.",
                };
                if (pending != null) ScTable.Paint(box, Control.ForegroundProperty, "Orange");
                long id = r.IdValue;
                box.LostFocus += (s, a) =>
                {
                    if (!rebuilding) CommitEdit(box, id, isBase);
                };
                Grid.SetColumn(box, index);
                g.Children.Add(box);
            }

            private void CommitEdit(TextBox box, long id, bool isBase)
            {
                SpaceRow r = RowById(id);
                if (r == null) return;
                string text = (box.Text ?? "").Trim();
                int original = isBase ? r.BaseOffset : r.LimitOffset;
                int? value;
                if (text.Length == 0) value = null;
                else
                {
                    double parsed;
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) &&
                        !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out parsed))
                    {
                        box.Text = (isBase ? r.ShownBase : r.ShownLimit).ToString(CultureInfo.InvariantCulture);
                        owner.SetStatus("'" + text + "' is not a number of millimetres.");
                        return;
                    }
                    int rounded = (int)Math.Round(parsed, MidpointRounding.ToEven);
                    value = rounded == original ? (int?)null : rounded;
                }
                if (isBase) r.PendingBase = value;
                else r.PendingLimit = value;
                if (r.IsPending)
                {
                    if (string.IsNullOrEmpty(r.Flag)) r.Status = "pending";
                }
                else if (r.Status == "pending") r.Status = "";
                // rebuilt after the focus change has finished, so the click that moved focus still lands
                RevoBIM.Helpers.RevoChrome.Later(owner.win, Refresh);
            }

            /// <summary>Writes every pending row, verifies each, re-reads Revit's heights and reports every change.</summary>
            public void ApplyPending()
            {
                List<SpaceRow> pending = PendingRows();
                if (pending.Count == 0)
                {
                    owner.SetStatus("Nothing pending to apply.");
                    return;
                }
                int applied, failed;
                string thrown;
                List<string[]> report = ScManage.Apply(owner.Doc, pending, owner, out applied, out failed, out thrown);
                if (report == null)
                {
                    owner.SetStatus("Failed: " + thrown);
                    return;
                }
                // heights are computed by Revit: re-read, carrying each row's outcome across the re-read
                var outcomes = new Dictionary<long, string[]>();
                foreach (SpaceRow r in Rows)
                    if (r.Status == "applied" || !string.IsNullOrEmpty(r.Flag)) outcomes[r.IdValue] = new[] { r.Status, r.Flag };
                Load();
                foreach (var o in outcomes)
                {
                    SpaceRow r = RowById(o.Key);
                    if (r == null) continue;
                    r.Status = o.Value[0];
                    r.Flag = o.Value[1];
                }
                Refresh();
                string text = applied + " space(s) changed";
                if (failed > 0) text += ", " + failed + " failed or did not verify (flagged)";
                owner.SetStatus(text);
                try
                {
                    ScDialogs.ShowChangeReport(report);
                }
                catch (Exception ex)
                {
                    ScLog.Write("change report failed: " + ex.Message);
                }
            }
        }
    }
}
