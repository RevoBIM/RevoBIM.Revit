using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.TableGen;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using DataGrid = System.Windows.Controls.DataGrid;
using MenuItem = System.Windows.Controls.MenuItem;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBox = System.Windows.Controls.TextBox;
using View = Autodesk.Revit.DB.View;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.TableGen
{
    /// <summary>One linked table as a row of the window's table (public, with properties, for WPF binding).</summary>
    public sealed class TgRow : INotifyPropertyChanged
    {
        internal readonly TgStatus Status;
        internal Action TickChanged;
        internal Action<TgRow> AutoSyncChanged;
        private bool ticked, autoSync;

        public event PropertyChangedEventHandler PropertyChanged;

        internal TgRow(TgStatus status)
        {
            Status = status;
            autoSync = status.Link.AutoSync;
        }

        internal TgLink Link
        {
            get { return Status.Link; }
        }

        private void Notify(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }

        public bool Ticked
        {
            get { return ticked; }
            set
            {
                if (ticked == value) return;
                ticked = value;
                Notify("Ticked");
                if (TickChanged != null) TickChanged();
            }
        }

        public bool AutoSync
        {
            get { return autoSync; }
            set
            {
                if (autoSync == value) return;
                autoSync = value;
                Notify("AutoSync");
                if (AutoSyncChanged != null) AutoSyncChanged(this);
            }
        }

        /// <summary>Puts the tick back without asking for a save (the save failed).</summary>
        internal void ShowAutoSync(bool value)
        {
            autoSync = value;
            Notify("AutoSync");
        }

        public string State
        {
            get { return Status.Check.State; }
        }

        public string StateText
        {
            get { return TgCheck.Label(State); }
        }

        public string StateNote
        {
            get { return Status.Check.Note.Length > 0 ? Status.Check.Note : "The view matches the workbook."; }
        }

        /// <summary>What needs attention sorts first.</summary>
        public int StateRank
        {
            get
            {
                switch (State)
                {
                    case TgCheck.Changed: return 0;
                    case TgCheck.Never: return 1;
                    case TgCheck.NoView: return 2;
                    case TgCheck.NoFile: return 3;
                    case TgCheck.NoRange: return 4;
                    case TgCheck.Error: return 5;
                    default: return 6;
                }
            }
        }

        /// <summary>Update can do something for this row: the range changed, the view is gone, or it was never drawn.</summary>
        internal bool NeedsUpdate
        {
            get { return State == TgCheck.Changed || State == TgCheck.Never || State == TgCheck.NoView; }
        }

        public string ViewName
        {
            get { return Status.ViewName; }
        }

        public string Worksheet
        {
            get { return Link.Sheet; }
        }

        public string Range
        {
            get { return Link.RangeLabel; }
        }

        public string ViewType
        {
            get { return Link.ViewTypeLabel; }
        }

        public string FilePath
        {
            get { return TgCore.ShownPath(Link); }
        }

        public string FileTip
        {
            get
            {
                var sb = new StringBuilder();
                sb.Append(Link.UseRelative && Link.RelPath.Length > 0 ? "Relative to the model's folder: " : "Full path: ").Append(TgCore.ShownPath(Link));
                string found = Status.Check.ResolvedPath;
                if (found.Length == 0) sb.Append("\nNot found on this PC.");
                else if (!string.Equals(found, Link.Path, StringComparison.OrdinalIgnoreCase) || Link.UseRelative) sb.Append("\nOn this PC: ").Append(found);
                return sb.ToString();
            }
        }

        public DateTime ModifiedSort
        {
            get { return Status.Check.FileUtc ?? DateTime.MinValue; }
        }

        public string Modified
        {
            get { return Status.Check.FileUtc == null ? "-" : Status.Check.FileUtc.Value.ToLocalTime().ToString("dd MMM yyyy HH:mm", CultureInfo.CurrentCulture); }
        }

        public string Synced
        {
            get { return Link.SyncedAt.Length > 0 ? Link.SyncedAt : "-"; }
        }

        public string SyncedTip
        {
            get
            {
                if (Link.SyncedAt.Length == 0) return "Not drawn from the workbook yet";
                return "Last drawn " + Link.SyncedAt + (Link.SyncedBy.Length > 0 ? " by " + Link.SyncedBy : "");
            }
        }

        internal string SearchText
        {
            get { return ViewName + " " + Worksheet + " " + Range + " " + ViewType + " " + Link.Path + " " + Link.RelPath + " " + StateText; }
        }
    }

    /// <summary>
    /// The modeless Table Gen window on the house chrome: the Excel ranges linked to this project, each with its view and
    /// whether the workbook has moved on since the view was drawn. The first read runs in the command; every later read
    /// and every change to the model goes through one ExternalEvent. Jobs run on Revit's main thread, which is this
    /// window's thread, so progress is shown by pumping the dispatcher between tables.
    /// </summary>
    internal sealed class TgWindow : ThemedWindow
    {
        public static TgWindow Current;

        /// <summary>What a job hands back to the window.</summary>
        private sealed class JobOut
        {
            public string Error = "";
            public string Note = "";
            public List<TgResult> Results = new List<TgResult>();
            public TgSnapshot Snap;
        }

        private readonly ApiRunner runner;
        private readonly DataGrid grid;
        private readonly ObservableCollection<TgRow> rows = new ObservableCollection<TgRow>();
        private readonly ICollectionView view;
        private readonly TextBox searchTb;
        private readonly TextBlock countsTxt, statusTxt, progLabel, progPct, updateText;
        private readonly Button addBtn, batchBtn, refreshBtn, updateBtn, cancelBtn;
        private readonly CheckBox autoSyncCb, allBox;
        private readonly FrameworkElement toolBar, progPanel, emptyPanel;
        private readonly ProgressBar progBar;
        private readonly TypingDelay searchLater;

        private string docKey = "", docTitle = "", modelDir = "";
        private bool hasLegend, busy, cancelAsked, suppress;
        private readonly Stopwatch pumpClock = Stopwatch.StartNew();
        private long lastPump = -1000;
        public bool Closed;

        public TgWindow(UIApplication uiapp, TgSnapshot first)
            : base(TgUi.Config, "TableGen.xaml")
        {
            RevoChrome.OwnToRevit(Win, uiapp);
            RevoChrome.ReturnToRevitOnClose(Win, uiapp);

            grid = Find<DataGrid>("links_grid");
            searchTb = Find<TextBox>("search_tb");
            countsTxt = Find<TextBlock>("counts_txt");
            statusTxt = Find<TextBlock>("status_txt");
            progLabel = Find<TextBlock>("prog_label");
            progPct = Find<TextBlock>("prog_pct");
            updateText = Find<TextBlock>("update_text");
            addBtn = Find<Button>("add_btn");
            batchBtn = Find<Button>("batch_btn");
            refreshBtn = Find<Button>("refresh_btn");
            updateBtn = Find<Button>("update_btn");
            cancelBtn = Find<Button>("cancel_btn");
            autoSyncCb = Find<CheckBox>("autosync_cb");
            toolBar = Find("tool_bar");
            progPanel = Find("prog_panel");
            emptyPanel = Find("empty_panel");
            progBar = Find<ProgressBar>("prog_bar");

            runner = new ApiRunner("RevoBIM Table Gen") { Dispatcher = Win.Dispatcher, Log = TgLog.Write, DropOnWatchdog = true };
            runner.CreateEvent();
            runner.OnWatchdog = dropped =>
            {
                SetBusy(false);
                Status("Revit did not start that: it is busy with a command or a dialog. Finish it and try again.", true);
            };

            view = CollectionViewSource.GetDefaultView(rows);
            view.Filter = o =>
            {
                var row = o as TgRow;
                return row != null && RevoChrome.MatchesText(row.SearchText, searchTb.Text);
            };
            grid.ItemsSource = view;

            // the tick column's heading ticks every row the search is showing
            allBox = new CheckBox
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-2, 0, 0, 0),
                ToolTip = "Tick or clear every table shown",
            };
            allBox.Click += (s, a) => TickAll(allBox.IsChecked == true);
            grid.Columns[0].Header = allBox;

            searchLater = new TypingDelay(() =>
            {
                view.Refresh();
                UpdateFooter();
            });
            searchTb.TextChanged += (s, a) => searchLater.Poke();

            addBtn.Click += (s, a) => AddTable();
            refreshBtn.Click += (s, a) => Refresh();
            updateBtn.Click += (s, a) => UpdatePressed();
            batchBtn.Click += (s, a) => ShowMenu(batchBtn, PlacementMode.Bottom);
            cancelBtn.Click += (s, a) =>
            {
                cancelAsked = true;
                progLabel.Text = "Stopping after this table...";
                TgLog.Write("cancel: asked");
            };
            autoSyncCb.IsChecked = TgSettings.GetBool("autosync");
            autoSyncCb.Click += (s, a) =>
            {
                TgSettings.SetBool("autosync", autoSyncCb.IsChecked == true);
                TgLog.Write("setting: autosync on open = " + (autoSyncCb.IsChecked == true));
            };

            grid.PreviewMouseRightButtonUp += OnRightClick;
            grid.MouseDoubleClick += OnDoubleClick;

            Win.Closed += (s, a) =>
            {
                Closed = true;
                runner.Alive = false;
                if (ReferenceEquals(Current, this)) Current = null;
                TgLog.Write("close");
            };

            TgLog.Write("open: '" + first.DocTitle + "', " + first.Items.Count + " links, theme " + Config.ThemeSetting() + " -> " + Resolved);
            Load(first);
        }

        public void Show()
        {
            Win.Show();
        }

        /// <summary>The ribbon button pressed again (API context): the active model's links are read again.</summary>
        public void Reload(UIApplication app)
        {
            if (busy) return;
            try
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null || uidoc.Document.IsFamilyDocument) return;
                Load(TgSync.Snapshot(uidoc.Document));
            }
            catch (Exception err)
            {
                TgLog.Write("reload: failed: " + err.Message);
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

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key == Key.F5 && !busy)
            {
                Refresh();
                args.Handled = true;
            }
        }

        // ------------------------------------------------------------------
        //  The table
        // ------------------------------------------------------------------

        private void Load(TgSnapshot snap)
        {
            if (snap == null || Closed) return;
            var ticked = new HashSet<string>(rows.Where(r => r.Ticked).Select(r => r.Link.Id), StringComparer.Ordinal);
            var selected = new HashSet<string>(grid.SelectedItems.Cast<object>().OfType<TgRow>().Select(r => r.Link.Id), StringComparer.Ordinal);
            bool sameDoc = snap.DocKey == docKey;
            docKey = snap.DocKey;
            docTitle = snap.DocTitle;
            modelDir = snap.ModelDir;
            hasLegend = snap.HasLegend;

            suppress = true;
            rows.Clear();
            foreach (TgStatus status in snap.Items)
            {
                var row = new TgRow(status);
                if (sameDoc && ticked.Contains(status.Link.Id)) row.Ticked = true;
                row.TickChanged = () =>
                {
                    if (!suppress) UpdateFooter();
                };
                row.AutoSyncChanged = AutoSyncTicked;
                rows.Add(row);
            }
            suppress = false;
            if (sameDoc && selected.Count > 0)
                foreach (TgRow row in rows)
                    if (selected.Contains(row.Link.Id)) grid.SelectedItems.Add(row);
            UpdateFooter();
        }

        private List<TgRow> Shown()
        {
            return view.Cast<object>().OfType<TgRow>().ToList();
        }

        private void TickAll(bool on)
        {
            suppress = true;
            foreach (TgRow row in Shown()) row.Ticked = on;
            suppress = false;
            UpdateFooter();
        }

        /// <summary>The rows an action works on: the ticked ones, or the selected rows when none is ticked.</summary>
        private List<TgRow> Targets()
        {
            List<TgRow> ticked = rows.Where(r => r.Ticked).ToList();
            if (ticked.Count > 0) return ticked;
            return grid.SelectedItems.Cast<object>().OfType<TgRow>().ToList();
        }

        private void UpdateFooter()
        {
            int total = rows.Count;
            int legends = rows.Count(r => r.Link.ViewType == TgLink.Legend);
            int schedules = rows.Count(r => r.Link.ViewType == TgLink.Schedule);
            int need = rows.Count(r => r.NeedsUpdate);
            int broken = rows.Count(r => r.State == TgCheck.NoFile || r.State == TgCheck.NoRange || r.State == TgCheck.Error);
            int ticked = rows.Count(r => r.Ticked);
            countsTxt.Text = "Total: " + total + "   |   Legends: " + legends + "   |   Schedules: " + schedules + "   |   Drafting: " +
                             (total - legends - schedules) + "   |   Need updating: " + need + (broken > 0 ? "   |   Cannot be read: " + broken : "");
            if (!busy) Status("Model: " + docTitle + (total > 0 ? "   -   the links are stored in this project" : ""), false);

            List<TgRow> shown = Shown();
            int shownTicked = shown.Count(r => r.Ticked);
            allBox.IsChecked = shown.Count > 0 && shownTicked == shown.Count ? true : shownTicked == 0 ? false : (bool?)null;
            emptyPanel.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (ticked > 0) updateText.Text = "Update " + ticked + " ticked";
            else if (need > 0) updateText.Text = "Update " + need + TgCore.Plural(need, " table", " tables");
            else updateText.Text = "Up to date";
            updateBtn.IsEnabled = !busy && (ticked > 0 || need > 0);
        }

        private void Status(string text, bool problem)
        {
            statusTxt.Text = text ?? "";
            statusTxt.SetResourceReference(TextBlock.ForegroundProperty, problem ? "Orange" : "Muted");
        }

        private static T Ancestor<T>(object source) where T : DependencyObject
        {
            var d = source as DependencyObject;
            while (d != null)
            {
                var hit = d as T;
                if (hit != null) return hit;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }

        private void OnDoubleClick(object sender, MouseButtonEventArgs args)
        {
            if (busy || Ancestor<CheckBox>(args.OriginalSource) != null) return;
            DataGridRow hit = Ancestor<DataGridRow>(args.OriginalSource);
            var row = hit == null ? null : hit.Item as TgRow;
            if (row == null) return;
            args.Handled = true;
            Edit(row);
        }

        private void OnRightClick(object sender, MouseButtonEventArgs args)
        {
            if (busy) return;
            DataGridRow hit = Ancestor<DataGridRow>(args.OriginalSource);
            var row = hit == null ? null : hit.Item as TgRow;
            if (row == null) return;
            if (!grid.SelectedItems.Contains(row))
            {
                grid.SelectedItems.Clear();
                grid.SelectedItems.Add(row);
            }
            args.Handled = true;
            ShowMenu(grid, PlacementMode.MousePoint);
        }

        // ------------------------------------------------------------------
        //  Menus
        // ------------------------------------------------------------------

        private void ShowMenu(UIElement target, PlacementMode placement)
        {
            if (busy) return;
            List<TgRow> targets = Targets();
            var menu = new ContextMenu { PlacementTarget = target, Placement = placement };
            Dress(menu);
            int n = targets.Count;
            if (n == 0)
            {
                menu.Items.Add(new MenuItem { Header = "Tick or select tables first", IsEnabled = false });
                menu.Items.Add(new Separator());
            }
            else if (rows.Any(r => r.Ticked))
            {
                menu.Items.Add(new MenuItem { Header = n + TgCore.Plural(n, " ticked table", " ticked tables"), IsEnabled = false });
                menu.Items.Add(new Separator());
            }
            bool found = targets.Any(r => r.Status.Check.ResolvedPath.Length > 0);
            menu.Items.Add(Item("Open Excel", n > 1 ? "Open the workbooks in Excel" : "Open the workbook in Excel", n > 0 && found,
                                () => OpenFiles(targets, false), IconExcel, "Green"));
            menu.Items.Add(Item("Open Folder", n > 1 ? "Show the workbooks in File Explorer" : "Show the workbook in File Explorer", n > 0 && found,
                                () => OpenFiles(targets, true), IconFolder, "Orange"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Update Views", "Draw the views again from Excel, changed or not", n > 0, () => UpdateRows(targets), IconUpdate, "Blue"));
            menu.Items.Add(Item("Open View", "Show the view in Revit", n == 1, () => OpenView(targets[0]), IconView, "Blue"));
            menu.Items.Add(Item("Edit Link...", "Change the workbook, worksheet, range, view name, size or Auto Sync (also: double click the row)", n == 1,
                                () => Edit(targets[0]), IconEdit, "Orange"));
            menu.Items.Add(Item("Reload From...", "Point the links at another workbook with the same worksheets, and draw the views from it", n > 0,
                                () => ReloadFrom(targets), IconReload, "Purple"));
            menu.Items.Add(Item("Duplicate Views", "A second view and link for each table", n > 0, () => Duplicate(targets), IconDuplicate, "Teal"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Use Relative Path", "Find the workbook from the model's folder: the link survives the project folder being moved or copied",
                                n > 0, () => PathMode(targets, true), IconRelative, "Teal"));
            menu.Items.Add(Item("Use Absolute Path", "Find the workbook by its full path", n > 0, () => PathMode(targets, false), IconAbsolute, "Muted"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Unlink Views", "Remove the links and keep the views as they are drawn now", n > 0, () => Remove(targets, false), IconUnlink, "Orange"));
            menu.Items.Add(Item("Delete Views", "Remove the links and delete their views from the model", n > 0, () => Remove(targets, true), IconDelete, "Red"));
            TgLog.Write("menu: " + n + " target(s), workbook found = " + found);
            menu.IsOpen = true;
        }

        // 14 x 14 line icons for the menu, drawn in the palette colour named with them
        private const string IconExcel = "M 1.5,1.5 L 12.5,1.5 L 12.5,12.5 L 1.5,12.5 Z M 1.5,5 L 12.5,5 M 1.5,8.75 L 12.5,8.75 M 5.5,5 L 5.5,12.5";
        private const string IconFolder = "M 1,3 L 5,3 L 6.5,4.5 L 13,4.5 L 13,12 L 1,12 Z M 1,6.5 L 13,6.5";
        private const string IconUpdate = "M 12,7 A 5,5 0 1 1 10.5,3.5 M 10.8,0.8 L 10.8,3.8 L 7.8,3.8";
        private const string IconView = "M 1,7 C 3,3 11,3 13,7 C 11,11 3,11 1,7 Z M 7,5.2 A 1.8,1.8 0 1 0 7,8.8 A 1.8,1.8 0 1 0 7,5.2 Z";
        private const string IconEdit = "M 2,12 L 2.5,9.5 L 9.5,2.5 L 11.5,4.5 L 4.5,11.5 Z M 8,4 L 10,6";
        private const string IconReload = "M 1.5,4.5 L 11,4.5 M 8.5,2 L 11,4.5 L 8.5,7 M 12.5,9.5 L 3,9.5 M 5.5,7 L 3,9.5 L 5.5,12";
        private const string IconDuplicate = "M 4.5,4.5 L 4.5,1.5 L 12.5,1.5 L 12.5,9.5 L 9.5,9.5 M 1.5,4.5 L 9.5,4.5 L 9.5,12.5 L 1.5,12.5 Z";
        private const string IconRelative = "M 2,1.5 L 2,7 A 3.5,3.5 0 0 0 5.5,10.5 L 12.5,10.5 M 9.5,7.5 L 12.5,10.5 L 9.5,13.5";
        private const string IconAbsolute = "M 1.5,4 L 12.5,4 L 12.5,10 L 1.5,10 Z M 4,7 L 5,7 M 8,7 L 10.5,7";
        private const string IconUnlink = "M 5.5,3.5 L 4,3.5 A 3.5,3.5 0 0 0 4,10.5 L 5.5,10.5 M 8.5,3.5 L 10,3.5 A 3.5,3.5 0 0 1 10,10.5 L 8.5,10.5 M 7,0.8 L 7,2.6 M 7,11.4 L 7,13.2";
        private const string IconDelete = "M 1.5,3.5 L 12.5,3.5 M 5,3.5 L 5,1.5 L 9,1.5 L 9,3.5 M 3,3.5 L 4,12.5 L 10,12.5 L 11,3.5 M 6,6 L 6,10 M 8,6 L 8,10";

        private static MenuItem Item(string header, string tip, bool enabled, Action action, string icon = null, string colour = "Muted")
        {
            var item = new MenuItem { Header = header, ToolTip = tip, IsEnabled = enabled };
            if (icon != null) item.Icon = MenuIcon(icon, colour);
            item.Click += (s, a) => action();
            return item;
        }

        private static System.Windows.Shapes.Path MenuIcon(string data, string colour)
        {
            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(data), Width = 14, Height = 14, Stretch = Stretch.None, StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                SnapsToDevicePixels = false,
            };
            path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, colour);
            return path;
        }

        // ------------------------------------------------------------------
        //  Jobs
        // ------------------------------------------------------------------

        private void SetBusy(bool on, string label = null, bool canCancel = false)
        {
            busy = on;
            cancelAsked = false;
            toolBar.IsEnabled = !on;
            grid.IsEnabled = !on;
            Drawer.SetVisibility(progPanel, on ? Visibility.Visible : Visibility.Collapsed);
            Drawer.SetVisibility(cancelBtn, on && canCancel ? Visibility.Visible : Visibility.Collapsed);
            if (on)
            {
                progLabel.Text = label ?? "Working...";
                progPct.Text = "";
                progBar.Value = 0;
                updateBtn.IsEnabled = false;
            }
            else UpdateFooter();
        }

        /// <summary>Called from inside a job, on this thread: shows how far it is and lets the window repaint.</summary>
        private void Progress(int done, int total, string label)
        {
            try
            {
                if (Closed) return;
                double pct = total <= 0 ? 0 : done * 100.0 / total;
                if (!cancelAsked) progLabel.Text = label + (total > 1 ? "   (" + Math.Min(done + 1, total) + " of " + total + ")" : "");
                progPct.Text = ((int)pct) + "%";
                progBar.Value = pct;
                long now = pumpClock.ElapsedMilliseconds;
                if (now - lastPump < 60 && done < total) return;
                lastPump = now;
                Win.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);
            }
            catch (Exception)
            {
            }
        }

        private Document FindDoc(UIApplication app)
        {
            foreach (Document d in app.Application.Documents)
            {
                try
                {
                    if (d.IsLinked || d.IsFamilyDocument) continue;
                    if (TgSync.DocKey(d) == docKey) return d;
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        /// <summary>
        /// Sends one job to Revit. The job works on the model the list was read from, wherever the user is now; the list is
        /// read again after it unless the job says its own snapshot is enough.
        /// </summary>
        private void Run(string name, string label, bool canCancel, bool reread, Func<UIApplication, Document, JobOut> work, Action<JobOut> done)
        {
            if (busy || Closed) return;
            SetBusy(true, label, canCancel);
            bool sent = runner.Submit(name, app =>
            {
                Document doc = FindDoc(app);
                if (doc == null)
                    return new JobOut { Error = "The model this list was read from is no longer open, or it was saved under a new name.\n\nPress Refresh to read the active model." };
                if (doc.IsReadOnly) return new JobOut { Error = "The model is read-only: nothing can be changed in it." };
                JobOut o = work(app, doc);
                if (reread && o.Snap == null) o.Snap = TgSync.Snapshot(doc, Progress);
                return o;
            }, (result, error) =>
            {
                if (Closed) return;
                var o = result as JobOut;
                if (o != null && o.Snap != null) Load(o.Snap);
                SetBusy(false);
                if (error != null)
                {
                    string first = error.Split('\n')[0].Trim();
                    RevoChrome.Later(Win, () => TgDialogs.Alert(this, "Table Gen", "Something went wrong:\n\n" + first + "\n\nThe full error is in " + TgSettings.LogPath(), "Red"));
                    return;
                }
                if (o == null) return;
                if (o.Error.Length > 0)
                {
                    string text = o.Error;
                    RevoChrome.Later(Win, () => TgDialogs.Alert(this, "Table Gen", text, "Orange"));
                    return;
                }
                if (done != null) done(o);
            });
            if (sent) return;
            SetBusy(false);
            Status("Revit could not start that now. Finish the command or dialog in Revit and try again.", true);
        }

        /// <summary>Says what a run did: a line in the footer, and a box when something failed or left a note.</summary>
        private void Report(JobOut o, string verb)
        {
            List<TgResult> ok = o.Results.Where(r => r.Ok && !r.Skipped).ToList();
            List<TgResult> failed = o.Results.Where(r => !r.Ok && !r.Skipped).ToList();
            int cancelled = o.Results.Count(r => r.Skipped && !r.Ok);
            string line = ok.Count + TgCore.Plural(ok.Count, " table ", " tables ") + verb +
                          (failed.Count > 0 ? ", " + failed.Count + " not" : "") + (cancelled > 0 ? ", " + cancelled + " cancelled" : "");
            Status(line, failed.Count > 0);
            TgLog.Write("report: " + line);

            var sb = new StringBuilder();
            foreach (TgResult r in failed) sb.Append(r.ViewName).Append("\n    ").Append((r.Note ?? "").Trim().Replace("\n", "\n    ")).Append("\n\n");
            foreach (TgResult r in ok.Where(r => (r.Note ?? "").Trim().Length > 0)) sb.Append(r.ViewName).Append("\n    ").Append(r.Note.Trim()).Append("\n\n");
            if (o.Note.Length > 0) sb.Append(o.Note);
            if (sb.Length == 0) return;
            string title = failed.Count > 0
                ? failed.Count + TgCore.Plural(failed.Count, " table was not ", " tables were not ") + verb
                : ok.Count + TgCore.Plural(ok.Count, " table ", " tables ") + verb;
            string body = sb.ToString().TrimEnd();
            RevoChrome.Later(Win, () => TgDialogs.Alert(this, title, body, failed.Count > 0 ? "Orange" : null));
        }

        private static void ShowView(UIApplication app, Document doc, long viewId)
        {
            if (viewId < 0) return;
            try
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || !uidoc.Document.Equals(doc)) return;
                var v = doc.GetElement(RevitCompat.Id(viewId)) as View;
                if (v == null) return;
                try
                {
                    uidoc.ActiveView = v;
                }
                catch (Exception)
                {
                    uidoc.RequestViewChange(v);
                }
            }
            catch (Exception err)
            {
                TgLog.Write("view: could not be opened: " + err.Message);
            }
        }

        // ------------------------------------------------------------------
        //  Actions
        // ------------------------------------------------------------------

        private void Refresh()
        {
            if (busy || Closed) return;
            SetBusy(true, "Checking the workbooks...");
            bool sent = runner.Submit("refresh", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null || uidoc.Document.IsFamilyDocument) return null;
                return TgSync.Snapshot(uidoc.Document, Progress);
            }, (result, error) =>
            {
                if (Closed) return;
                var snap = result as TgSnapshot;
                if (snap != null) Load(snap);
                SetBusy(false);
                if (error != null) Status("The workbooks could not be checked: " + error.Split('\n')[0].Trim(), true);
                else if (snap == null) Status("Open a project to see its linked tables.", true);
            });
            if (sent) return;
            SetBusy(false);
            Status("Revit could not start that now. Finish the command or dialog in Revit and try again.", true);
        }

        private void AddTable()
        {
            if (busy) return;
            TgLink link = new TgAddWindow(this, null, "", hasLegend).Ask();
            if (link == null) return;
            Run("create", "Drawing " + link.ViewName + "...", false, true, (app, doc) =>
            {
                var o = new JobOut();
                TgResult r = TgSync.Create(doc, link);
                o.Results.Add(r);
                if (r.Ok) ShowView(app, doc, r.ViewId);
                return o;
            }, o => Report(o, "created"));
        }

        private void UpdatePressed()
        {
            List<TgRow> targets = rows.Where(r => r.Ticked).ToList();
            if (targets.Count == 0) targets = rows.Where(r => r.NeedsUpdate).ToList();
            UpdateRows(targets);
        }

        private void UpdateRows(List<TgRow> targets)
        {
            if (busy || targets.Count == 0) return;
            List<TgLink> links = targets.Select(r => r.Link).ToList();
            Run("update", "Updating " + links.Count + TgCore.Plural(links.Count, " table...", " tables..."), links.Count > 1, true, (app, doc) =>
            {
                var o = new JobOut();
                o.Results = TgSync.Update(doc, links, false, Progress, () => cancelAsked);
                return o;
            }, o => Report(o, "updated"));
        }

        private void Edit(TgRow row)
        {
            if (busy || row == null) return;
            string path = row.Status.Check.ResolvedPath.Length > 0 ? row.Status.Check.ResolvedPath : row.Link.Path;
            string oldName = row.Link.ViewName;
            TgLink edited = new TgAddWindow(this, row.Link, path, hasLegend).Ask();
            if (edited == null) return;
            Run("edit", "Updating " + edited.ViewName + "...", false, true, (app, doc) =>
            {
                var o = new JobOut();
                edited.RelPath = TgCore.MakeRelative(TgSync.ModelDir(doc), edited.Path);
                if (edited.RelPath.Length == 0) edited.UseRelative = false;
                if (!string.Equals(edited.ViewName, oldName, StringComparison.Ordinal))
                {
                    string renameError = TgSync.RenameView(doc, edited, edited.ViewName);
                    if (renameError.Length > 0) o.Note = "The view could not be renamed: " + renameError;
                }
                o.Results = TgSync.Update(doc, new List<TgLink> { edited }, false, Progress);
                return o;
            }, o => Report(o, "updated"));
        }

        private void ReloadFrom(List<TgRow> targets)
        {
            if (busy || targets.Count == 0) return;
            string path;
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Reload " + targets.Count + TgCore.Plural(targets.Count, " table", " tables") + " from this workbook",
                    Filter = "Excel workbooks (*.xlsx;*.xlsm)|*.xlsx;*.xlsm|All files (*.*)|*.*",
                    CheckFileExists = true,
                };
                string start = targets[0].Status.Check.ResolvedPath;
                if (start.Length > 0) dlg.InitialDirectory = Path.GetDirectoryName(start) ?? "";
                if (dlg.ShowDialog(Win) != true) return;
                path = dlg.FileName;
            }
            catch (Exception err)
            {
                Status("The file dialog could not be opened: " + err.Message, true);
                return;
            }
            List<TgLink> works = targets.Select(r => r.Link.Copy()).ToList();
            Run("reload-from", "Reloading from " + Path.GetFileName(path) + "...", works.Count > 1, true, (app, doc) =>
            {
                var o = new JobOut();
                string dir = TgSync.ModelDir(doc);
                foreach (TgLink w in works)
                {
                    w.Path = path;
                    w.RelPath = TgCore.MakeRelative(dir, path);
                    if (w.RelPath.Length == 0) w.UseRelative = false;
                }
                o.Results = TgSync.Update(doc, works, false, Progress, () => cancelAsked);
                return o;
            }, o => Report(o, "reloaded"));
        }

        private void Duplicate(List<TgRow> targets)
        {
            if (busy || targets.Count == 0) return;
            var copies = new List<TgLink>();
            foreach (TgRow row in targets)
            {
                TgLink c = row.Link.Copy();
                c.Id = Guid.NewGuid().ToString("N");
                c.StorageId = -1;
                c.ViewUid = "";
                c.ViewName = row.ViewName + " Copy";
                c.SyncedAt = c.SyncedBy = c.SyncedFileUtc = c.SyncedHash = "";
                copies.Add(c);
            }
            Run("duplicate", "Duplicating " + copies.Count + TgCore.Plural(copies.Count, " table...", " tables..."), false, true, (app, doc) =>
            {
                var o = new JobOut();
                for (int i = 0; i < copies.Count; i++)
                {
                    Progress(i, copies.Count, "Drawing " + copies[i].ViewName);
                    o.Results.Add(TgSync.Create(doc, copies[i]));
                }
                return o;
            }, o => Report(o, "duplicated"));
        }

        private void PathMode(List<TgRow> targets, bool relative)
        {
            if (busy || targets.Count == 0) return;
            List<TgLink> works = targets.Select(r => r.Link.Copy()).ToList();
            Run("path-mode", "Saving...", false, true, (app, doc) =>
            {
                var o = new JobOut();
                string dir = TgSync.ModelDir(doc);
                int cannot = 0;
                var changed = new List<TgLink>();
                foreach (TgLink w in works)
                {
                    string rel = TgCore.MakeRelative(dir, w.Path);
                    if (rel.Length > 0) w.RelPath = rel;
                    if (relative && w.RelPath.Length == 0)
                    {
                        cannot++;
                        continue;
                    }
                    w.UseRelative = relative;
                    changed.Add(w);
                }
                if (changed.Count > 0) o.Error = TgSync.Save(doc, changed, relative ? "Relative paths" : "Absolute paths");
                if (o.Error.Length == 0 && cannot > 0)
                    o.Error = cannot + TgCore.Plural(cannot, " link has", " links have") + " no relative path: " +
                              (dir.Length == 0
                                  ? "the model has not been saved to a folder yet (or it is a cloud model)."
                                  : "the workbook is on a different drive or server from the model.");
                return o;
            }, o => Status("Paths are now " + (relative ? "relative to the model's folder" : "absolute"), false));
        }

        private void OpenFiles(List<TgRow> targets, bool folders)
        {
            List<string> paths = targets.Select(r => r.Status.Check.ResolvedPath).Where(p => p.Length > 0)
                                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int missing = targets.Count(r => r.Status.Check.ResolvedPath.Length == 0);
            if (paths.Count > 6 && !TgDialogs.Confirm(this, "Open " + paths.Count + " workbooks?", "That opens " + paths.Count +
                                                      (folders ? " File Explorer windows." : " workbooks in Excel."), "Open", "Cancel")) return;
            int opened = 0;
            foreach (string p in paths)
            {
                try
                {
                    ProcessStartInfo info = folders
                        ? new ProcessStartInfo("explorer.exe", "/select,\"" + p + "\"") { UseShellExecute = true }
                        : new ProcessStartInfo(p) { UseShellExecute = true };
                    Process.Start(info);
                    opened++;
                }
                catch (Exception err)
                {
                    TgLog.Write("open: '" + p + "' failed: " + err.Message);
                }
            }
            Status(opened + TgCore.Plural(opened, folders ? " folder" : " workbook", folders ? " folders" : " workbooks") + " opened" +
                   (missing > 0 ? ", " + missing + " not found on this PC" : ""), missing > 0 || opened < paths.Count);
        }

        private void OpenView(TgRow row)
        {
            if (busy || row == null) return;
            TgLink link = row.Link;
            Run("open-view", "Opening the view...", false, false, (app, doc) =>
            {
                var o = new JobOut();
                View v = TgSync.FindView(doc, link);
                if (v == null) o.Error = "The view \"" + link.ViewName + "\" is no longer in the model. Update draws the table again in a new view.";
                else if (app.ActiveUIDocument == null || !app.ActiveUIDocument.Document.Equals(doc))
                    o.Error = "The view is in \"" + doc.Title + "\", which is not the model in front. Switch to it in Revit and try again.";
                else ShowView(app, doc, v.Id.Value);
                return o;
            }, null);
        }

        private void Remove(List<TgRow> targets, bool deleteViews)
        {
            if (busy || targets.Count == 0) return;
            int n = targets.Count;
            string names = string.Join("\n", targets.Take(12).Select(r => "    " + r.ViewName)) + (n > 12 ? "\n    ... and " + (n - 12) + " more" : "");
            bool go = deleteViews
                ? TgDialogs.Confirm(this, "Delete " + n + TgCore.Plural(n, " view?", " views?"),
                                    "The links are removed and their views are deleted from the model:\n\n" + names + "\n\nThe workbooks are not touched.", "Delete", "Cancel")
                : TgDialogs.Confirm(this, "Unlink " + n + TgCore.Plural(n, " view?", " views?"),
                                    "The links are removed. The views stay in the model as they are drawn now and no longer follow Excel:\n\n" + names, "Unlink", "Cancel");
            if (!go) return;
            List<TgLink> links = targets.Select(r => r.Link).ToList();
            Run(deleteViews ? "delete" : "unlink", deleteViews ? "Deleting..." : "Unlinking...", false, true, (app, doc) =>
            {
                var o = new JobOut();
                o.Error = TgSync.Remove(doc, links, deleteViews);
                if (o.Error.Length > 0)
                    o.Error = (deleteViews ? "The views could not be deleted" : "The links could not be removed") + ":\n\n" + o.Error +
                              (deleteViews ? "\n\nRevit will not delete the view that is open in front: switch to another view and try again." : "");
                return o;
            }, o => Status(n + TgCore.Plural(n, " table ", " tables ") + (deleteViews ? "deleted" : "unlinked"), false));
        }

        /// <summary>A row's Auto Sync tick is kept in the model, so it is saved straight away.</summary>
        private void AutoSyncTicked(TgRow row)
        {
            if (suppress) return;
            bool value = row.AutoSync;
            if (busy || Closed)
            {
                row.ShowAutoSync(!value);
                return;
            }
            TgLink work = row.Link.Copy();
            work.AutoSync = value;
            SetBusy(true, "Saving...");
            bool sent = runner.Submit("auto-sync", app =>
            {
                Document doc = FindDoc(app);
                if (doc == null) return "The model this list was read from is no longer open. Press Refresh.";
                return TgSync.Save(doc, new List<TgLink> { work }, "Auto Sync " + (value ? "on" : "off"));
            }, (result, error) =>
            {
                if (Closed) return;
                string problem = error != null ? error.Split('\n')[0].Trim() : result as string ?? "";
                if (problem.Length > 0) row.ShowAutoSync(!value);
                else row.Link.AutoSync = value;
                SetBusy(false);
                if (problem.Length > 0) Status("Auto Sync was not saved: " + problem, true);
                else Status("Auto Sync " + (value ? "on" : "off") + " for " + row.ViewName, false);
            });
            if (sent) return;
            row.ShowAutoSync(!value);
            SetBusy(false);
            Status("Revit could not start that now. Finish the command or dialog in Revit and try again.", true);
        }
    }
}
