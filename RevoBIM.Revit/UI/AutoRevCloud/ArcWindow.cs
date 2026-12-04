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
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.AutoRevCloud;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBox = System.Windows.Controls.TextBox;
using View = Autodesk.Revit.DB.View;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.AutoRevCloud
{
    /// <summary>
    /// The modeless Auto RevCloud window on the house chrome: header, theme chip, shrink to taskbar, full screen and
    /// grips come from <see cref="ThemedWindow"/>. Pick the link holding the previous version, list the views, pick the
    /// revision, press Compare and Cloud. Every read after the first and every write goes through one ExternalEvent
    /// (<see cref="ApiRunner"/>); a job's result comes back on the dispatcher, where a dialog is safe to show.
    /// </summary>
    internal sealed class ArcWindow : ThemedWindow
    {
        /// <summary>The open window, so a second ribbon press brings it back instead of opening another.</summary>
        public static ArcWindow Current;
        public bool Closed;

        private readonly Document doc;
        private readonly ApiRunner runner;

        private readonly ComboBox linkCb, revCb;
        private readonly TextBlock linkHint, viewCount, listEmpty, catsTxt, statusTxt, progLabel, progPct;
        private readonly ListBox viewList;
        private readonly TextBox tolTb, mergeTb, offsetTb, detailsTb;
        private readonly CheckBox optRemoved, optParams, optVisible, optComments;
        private readonly Button runBtn, cancelBtn, undoBtn;
        private readonly FrameworkElement progPanel, body, detailsPanel;
        private readonly ProgressBar progBar;

        private readonly ObservableCollection<ArcViewRow> rows = new ObservableCollection<ArcViewRow>();
        private ArcProject project = new ArcProject();
        private List<long> lastClouds = new List<long>();
        private bool busy, cancelAsked, filling;
        private int lastPct = -1;
        private readonly Stopwatch pumpClock = Stopwatch.StartNew();
        private long lastPump;
        private double detailsGrew;

        /// <summary>Built in the command, so the ExternalEvent is created in a valid API context.</summary>
        public ArcWindow(UIApplication uiapp, Document doc, ArcProject read)
            : base(ArcUi.Config, "AutoRevCloud.xaml")
        {
            this.doc = doc;
            RevoChrome.OwnToRevit(Win, uiapp);

            linkCb = Find<ComboBox>("link_cb");
            revCb = Find<ComboBox>("rev_cb");
            linkHint = Find<TextBlock>("link_hint");
            viewCount = Find<TextBlock>("view_count");
            listEmpty = Find<TextBlock>("list_empty");
            catsTxt = Find<TextBlock>("cats_txt");
            statusTxt = Find<TextBlock>("status_txt");
            progLabel = Find<TextBlock>("prog_label");
            progPct = Find<TextBlock>("prog_pct");
            viewList = Find<ListBox>("view_list");
            tolTb = Find<TextBox>("tol_tb");
            mergeTb = Find<TextBox>("merge_tb");
            offsetTb = Find<TextBox>("offset_tb");
            detailsTb = Find<TextBox>("details_tb");
            optRemoved = Find<CheckBox>("opt_removed");
            optParams = Find<CheckBox>("opt_params");
            optVisible = Find<CheckBox>("opt_visible");
            optComments = Find<CheckBox>("opt_comments");
            runBtn = Find<Button>("run_btn");
            cancelBtn = Find<Button>("cancel_btn");
            undoBtn = Find<Button>("undo_btn");
            progPanel = Find("prog_panel");
            progBar = Find<ProgressBar>("prog_bar");
            body = Find("body");
            detailsPanel = Find("details_panel");

            runner = new ApiRunner("RevoBIM Auto RevCloud")
            {
                Dispatcher = Win.Dispatcher,
                Log = ArcLog.Write,
                DropOnWatchdog = true,
                OnWatchdog = dropped =>
                {
                    SetBusy(false);
                    Say("Revit did not start the request - it is busy in a command or a dialog. Finish that and try again.", "Orange");
                },
            };
            runner.CreateEvent();

            viewList.ItemsSource = rows;
            rows.CollectionChanged += (s, a) => UpdateCounts();
            viewList.MouseDoubleClick += OnRowDoubleClick;

            Find<Button>("refresh_btn").Click += (s, a) => Refresh(false);
            Find<Button>("active_btn").Click += (s, a) => Refresh(true);
            Find<Button>("sheets_btn").Click += (s, a) => PickSheets();
            Find<Button>("views_btn").Click += (s, a) => PickViews();
            Find<Button>("remove_btn").Click += (s, a) => RemoveSelected();
            Find<Button>("clear_btn").Click += (s, a) =>
            {
                rows.Clear();
                Say("List emptied.", "Muted");
            };
            Find<Button>("newrev_btn").Click += (s, a) => NewRevision();
            Find<Button>("cats_btn").Click += (s, a) => PickCategories();
            Find<Button>("details_btn").Click += (s, a) => ShowDetails(detailsPanel.Visibility != Visibility.Visible);
            Find<Button>("copy_btn").Click += (s, a) => CopyDetails();
            Find<Button>("logfolder_btn").Click += (s, a) => OpenLogFolder();
            undoBtn.Click += (s, a) => RemoveLastClouds();
            runBtn.Click += (s, a) => Run();
            cancelBtn.Click += (s, a) =>
            {
                cancelAsked = true;
                progLabel.Text = "Stopping...";
                ArcLog.Write("cancel: asked");
            };
            linkCb.SelectionChanged += (s, a) =>
            {
                if (filling) return;
                ShowLinkHint();
                ArcLinkInfo link = SelectedLink();
                if (link != null) ArcSettings.Set("last_link", link.Name);
            };

            tolTb.Text = Number("move_tol_mm");
            mergeTb.Text = Number("merge_mm");
            offsetTb.Text = Number("offset_mm");
            optRemoved.IsChecked = ArcSettings.GetBool("cloud_removed");
            optParams.IsChecked = ArcSettings.GetBool("check_params");
            optVisible.IsChecked = ArcSettings.GetBool("only_visible");
            optComments.IsChecked = ArcSettings.GetBool("write_comments");
            detailsTb.Text = "Nothing has been run yet.\n\nThe log is " + ArcSettings.LogPath();

            Win.Closing += OnClosing;
            Win.Closed += (s, a) =>
            {
                Closed = true;
                runner.Alive = false;
                if (ReferenceEquals(Current, this)) Current = null;
                ArcLog.Write("close");
            };

            ArcLog.Write("open: model '" + doc.Title + "', workshared " + doc.IsWorkshared + ", theme " + Config.ThemeSetting() + " -> " + Resolved);
            ApplyProject(read);
            int added = AddRows(read.Active);
            ShowCategories();
            if (project.Links.Count == 0) Say("Link the previous version of this model first, then press Refresh.", "Orange");
            else if (added > 0) Say("Ready: the active view is listed. Add more, or press Compare and Cloud.", "Muted");
            else Say("Ready. Add the views to check.", "Muted");
        }

        public bool SameDocument(Document other)
        {
            try
            {
                return doc.IsValidObject && other != null && doc.Equals(other);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void Show()
        {
            Win.Show();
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

        // ------------------------------------------------------------------
        //  Talking to Revit
        // ------------------------------------------------------------------

        /// <summary>
        /// Queues a job for Revit and shows the progress band until its answer is back. The work runs in Revit's API
        /// context; done runs afterwards on the dispatcher, outside it, so it may show a dialog.
        /// </summary>
        private void Send(string name, string label, bool cancellable, Func<UIApplication, object> work, Action<object> done)
        {
            if (busy) return;
            SetBusy(true, label, cancellable);
            bool taken = runner.Submit(name, app =>
            {
                try
                {
                    if (!doc.IsValidObject) throw new ArcStop("The project this window was opened on is closed. Close this window and start the tool again.");
                    return work(app);
                }
                catch (ArcStop stop)
                {
                    return stop;
                }
            }, (result, error) =>
            {
                SetBusy(false);
                if (error != null)
                {
                    Fail(name, error);
                    return;
                }
                var stopped = result as ArcStop;
                if (stopped != null)
                {
                    Say(stopped.Message, "Orange");
                    ArcDialogs.Alert(this, ArcUi.Title, stopped.Message);
                    return;
                }
                done(result);
            });
            if (taken) return;
            SetBusy(false);
            Say("Revit did not take the request. Finish what Revit is doing and try again.", "Orange");
        }

        private void Fail(string what, string error)
        {
            ArcLog.Write("error: " + what + ": " + error);
            try
            {
                Directory.CreateDirectory(ArcSettings.Dir());
                File.WriteAllText(ArcSettings.ErrorPath(), ArcSettings.BuildInfo() + "\nStage: " + what + "\n\n" + error, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            detailsTb.Text = ArcSettings.BuildInfo() + "\nFailed while: " + what + "\n\n" + error;
            ShowDetails(true);
            Say("Failed: " + what + ". The detail is below, ready to copy.", "Red");
            string first = string.Join("\n", error.Split('\n').Take(6)).Trim();
            ArcDialogs.Alert(this, ArcUi.Title, "Something went wrong (" + what + ").\n\n" + first + "\n\nThe full text is in the Details panel.");
        }

        private View ActiveViewOf(UIApplication app)
        {
            try
            {
                UIDocument ui = app.ActiveUIDocument;
                return ui != null && ui.Document != null && ui.Document.Equals(doc) ? ui.ActiveView : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Re-reads links, revisions, sheets and views. addActive: also lists the view that is open in Revit now.</summary>
        private void Refresh(bool addActive)
        {
            Send(addActive ? "add active view" : "refresh", "Reading the project", false,
                app => ArcModel.Read(doc, ActiveViewOf(app)),
                result =>
                {
                    var read = (ArcProject)result;
                    ApplyProject(read);
                    ShowCategories();
                    if (!addActive)
                    {
                        Say("Project re-read: " + read.Links.Count + " link(s), " + read.Views.Count + " view(s), " + read.Revisions.Count + " revision(s).", "Muted");
                        return;
                    }
                    if (read.Active.Count == 0)
                    {
                        Say("The active view cannot be compared: open a plan, section, elevation, detail or drafting view, or a sheet holding some.", "Orange");
                        return;
                    }
                    int added = AddRows(read.Active);
                    Say(added > 0 ? added + " view" + ArcCore.Plural(added, "", "s") + " added." : "Already in the list.", "Muted");
                });
        }

        // ------------------------------------------------------------------
        //  The project in the window
        // ------------------------------------------------------------------

        private void ApplyProject(ArcProject read)
        {
            long linkId = SelectedLink() == null ? 0 : SelectedLink().Id;
            long revId = SelectedRevision() == null ? 0 : SelectedRevision().Id;
            project = read;
            filling = true;
            try
            {
                linkCb.ItemsSource = project.Links.Select(l => l.Name + (l.Loaded ? "" : "   (not loaded)")).ToList();
                int at = project.Links.FindIndex(l => l.Id == linkId);
                if (at < 0)
                {
                    string remembered = ArcSettings.Get("last_link");
                    at = project.Links.FindIndex(l => l.Loaded && string.Equals(l.Name, remembered, StringComparison.OrdinalIgnoreCase));
                }
                if (at < 0) at = project.Links.FindIndex(l => l.Loaded);
                if (at < 0 && project.Links.Count > 0) at = 0;
                linkCb.SelectedIndex = at;

                revCb.ItemsSource = project.Revisions.Select(r => r.Label()).ToList();
                SelectRevision(revId);
            }
            finally
            {
                filling = false;
            }
            ShowLinkHint();

            // rows of views that are gone are dropped; the rest pick up a new name or sheet, and keep their result
            var byId = project.Views.ToDictionary(v => v.Id);
            List<ArcViewRow> kept = rows.ToList();
            rows.Clear();
            foreach (ArcViewRow row in kept)
            {
                ArcViewInfo info;
                if (byId.TryGetValue(row.Id, out info)) rows.Add(new ArcViewRow(info) { Status = row.Status, Tone = row.Tone });
            }
            UpdateCounts();
        }

        /// <summary>The asked-for revision, or the newest one that can still take clouds.</summary>
        private void SelectRevision(long id)
        {
            int at = project.Revisions.FindIndex(r => r.Id == id);
            if (at < 0) at = project.Revisions.FindLastIndex(r => !r.Issued);
            if (at < 0) at = project.Revisions.Count - 1;
            revCb.SelectedIndex = at;
        }

        private ArcLinkInfo SelectedLink()
        {
            int at = linkCb.SelectedIndex;
            return at >= 0 && at < project.Links.Count ? project.Links[at] : null;
        }

        private ArcRevisionInfo SelectedRevision()
        {
            int at = revCb.SelectedIndex;
            return at >= 0 && at < project.Revisions.Count ? project.Revisions[at] : null;
        }

        private void ShowLinkHint()
        {
            ArcLinkInfo link = SelectedLink();
            string text, tone = "Muted";
            if (project.Links.Count == 0)
            {
                text = "This project has no Revit links. Link the previous issue of the model (Insert > Link Revit, origin to origin), then press Refresh.";
                tone = "Orange";
            }
            else if (link == null) text = "Pick the link holding the previous version of this model.";
            else if (!link.Loaded)
            {
                text = "This link is not loaded. Load it in Manage Links, then press Refresh.";
                tone = "Orange";
            }
            else text = "Compares against: " + link.DocTitle + ". Save this model first: saved, unchanged elements are skipped unread and the run is much faster.";
            linkHint.Text = text;
            linkHint.SetResourceReference(TextBlock.ForegroundProperty, tone);
        }

        private void UpdateCounts()
        {
            viewCount.Text = rows.Count == 0 ? "" : rows.Count + " view" + ArcCore.Plural(rows.Count, "", "s");
            listEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private int AddRows(IEnumerable<ArcViewInfo> views)
        {
            var have = new HashSet<long>(rows.Select(r => r.Id));
            int added = 0;
            foreach (ArcViewInfo info in views)
            {
                if (!have.Add(info.Id)) continue;
                rows.Add(new ArcViewRow(info));
                added++;
            }
            return added;
        }

        private void RemoveSelected()
        {
            List<ArcViewRow> picked = viewList.SelectedItems.Cast<ArcViewRow>().ToList();
            if (picked.Count == 0)
            {
                Say("Select the rows to take off the list first.", "Muted");
                return;
            }
            foreach (ArcViewRow row in picked) rows.Remove(row);
            Say(picked.Count + " view" + ArcCore.Plural(picked.Count, "", "s") + " taken off the list.", "Muted");
        }

        private void PickSheets()
        {
            if (busy) return;
            if (project.Sheets.Count == 0)
            {
                Say("No sheet in this project holds a view that can be compared.", "Orange");
                return;
            }
            List<ArcPickRow> picks = project.Sheets
                .Select(s => new ArcPickRow(s.Number + " - " + s.Name, s.Views.Count + " view" + ArcCore.Plural(s.Views.Count, "", "s"), s)).ToList();
            var dialog = new ArcPickWindow(this, "Add sheets", "Every plan, section, elevation, detail and drafting view placed on the ticked sheets is added.",
                                           picks, "Add");
            if (!dialog.ShowModal()) return;
            int added = AddRows(picks.Where(p => p.Checked).SelectMany(p => ((ArcSheetInfo)p.Tag).Views));
            Say(added > 0 ? added + " view" + ArcCore.Plural(added, "", "s") + " added." : "Nothing new to add.", "Muted");
        }

        private void PickViews()
        {
            if (busy) return;
            if (project.Views.Count == 0)
            {
                Say("This project has no view that can be compared.", "Orange");
                return;
            }
            List<ArcPickRow> picks = project.Views
                .Select(v => new ArcPickRow(v.Name, (v.Sheet.Length > 0 ? "sheet " + v.Sheet + "   " : "") + v.Kind, v)).ToList();
            var dialog = new ArcPickWindow(this, "Add views", "Plans, sections, elevations, details and drafting views, placed on a sheet or not.", picks, "Add");
            if (!dialog.ShowModal()) return;
            int added = AddRows(picks.Where(p => p.Checked).Select(p => (ArcViewInfo)p.Tag));
            Say(added > 0 ? added + " view" + ArcCore.Plural(added, "", "s") + " added." : "Nothing new to add.", "Muted");
        }

        // ------------------------------------------------------------------
        //  Categories and options
        // ------------------------------------------------------------------

        private void ShowCategories()
        {
            List<string> cats = ArcSettings.Categories();
            catsTxt.ToolTip = cats.Count == 0 ? null : string.Join("\n", cats);
            if (cats.Count == 0)
            {
                catsTxt.Text = "None chosen.";
                catsTxt.SetResourceReference(TextBlock.ForegroundProperty, "Orange");
                return;
            }
            var defaults = new HashSet<string>(ArcCore.DefaultCategories, StringComparer.OrdinalIgnoreCase);
            bool isDefault = cats.Count == defaults.Count && cats.All(defaults.Contains);
            catsTxt.Text = cats.Count + (isDefault ? " categories (the MEP defaults): " : " categories: ") + string.Join(", ", cats);
            catsTxt.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        }

        private void PickCategories()
        {
            if (busy) return;
            var chosen = new HashSet<string>(ArcSettings.Categories(), StringComparer.OrdinalIgnoreCase);
            var inModel = new HashSet<string>(project.Categories, StringComparer.OrdinalIgnoreCase);
            List<string> names = project.Categories.Concat(chosen.Where(c => !inModel.Contains(c))).ToList();
            names.Sort(ArcCore.NaturalCompare);
            List<ArcPickRow> picks = names.Select(n => new ArcPickRow(n, inModel.Contains(n) ? "" : "not in this model", n, chosen.Contains(n))).ToList();
            var defaults = new HashSet<string>(ArcCore.DefaultCategories, StringComparer.OrdinalIgnoreCase);
            var dialog = new ArcPickWindow(this, "Categories to compare",
                                           "A change is only clouded when it touches one of these. Tags, text and dimensions are never compared.",
                                           picks, "OK", "MEP defaults",
                                           all =>
                                           {
                                               foreach (ArcPickRow row in all) row.Checked = defaults.Contains(row.Label);
                                           });
            if (!dialog.ShowModal()) return;
            ArcSettings.Set("compare_categories", string.Join("|", picks.Where(p => p.Checked).Select(p => p.Label)));
            ArcSettings.Save();
            ShowCategories();
        }

        private static string Number(string key)
        {
            return ArcSettings.GetDouble(key).ToString("0.###", CultureInfo.InvariantCulture);
        }

        private bool TakeNumber(TextBox box, string key, double low, double high, string what, bool strict)
        {
            double value;
            if (ArcSettings.TryNumber(box.Text, out value) && value >= low && value <= high)
            {
                ArcSettings.Set(key, value.ToString("0.###", CultureInfo.InvariantCulture));
                return true;
            }
            if (!strict) return true;
            Say(what + " must be a number from " + low.ToString("0.#", CultureInfo.InvariantCulture) + " to " +
                high.ToString("0.#", CultureInfo.InvariantCulture) + ".", "Red");
            box.Focus();
            box.SelectAll();
            return false;
        }

        /// <summary>The options as the window shows them, into the settings. strict: stop at a number that does not read.</summary>
        private bool TakeOptions(bool strict)
        {
            if (!TakeNumber(tolTb, "move_tol_mm", 0.0, 1000.0, "The tolerance", strict)) return false;
            if (!TakeNumber(mergeTb, "merge_mm", 0.0, 500.0, "The merge distance", strict)) return false;
            if (!TakeNumber(offsetTb, "offset_mm", 1.0, 200.0, "The clearance", strict)) return false;
            ArcSettings.SetBool("cloud_removed", optRemoved.IsChecked == true);
            ArcSettings.SetBool("check_params", optParams.IsChecked == true);
            ArcSettings.SetBool("only_visible", optVisible.IsChecked == true);
            ArcSettings.SetBool("write_comments", optComments.IsChecked == true);
            ArcSettings.Save();
            return true;
        }

        // ------------------------------------------------------------------
        //  Progress, inside the window
        // ------------------------------------------------------------------

        private void SetBusy(bool value, string label = "", bool cancellable = false)
        {
            busy = value;
            if (value) cancelAsked = false;
            lastPct = -1;
            Drawer.Busy = value;
            progPanel.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            cancelBtn.Visibility = value && cancellable ? Visibility.Visible : Visibility.Collapsed;
            runBtn.IsEnabled = !value;
            undoBtn.IsEnabled = !value;
            foreach (string name in new[] { "theme_btn", "max_btn", "close_btn" })
            {
                FrameworkElement el = Find(name);
                if (el != null) el.IsHitTestVisible = !value;
            }
            // the body is deaf during a job (pumped input must not reach a handler mid-run); Cancel stays live
            body.IsHitTestVisible = !value;
            body.Opacity = value ? 0.7 : 1.0;
            if (value)
            {
                progLabel.Text = label;
                progPct.Text = "0%";
                progBar.Value = 0;
            }
            else
            {
                // a row the run never reached, or was stopped in, does not keep saying it is waiting
                foreach (ArcViewRow row in rows)
                    if (row.Status == "waiting" || row.Status == "working...") row.Status = "";
            }
            Pump(true);
        }

        /// <summary>Repaint when the whole percent moves or the label changes, and in any case every 120 ms.</summary>
        private void Report(double fraction, string label)
        {
            int pct = Math.Max(0, Math.Min(100, (int)(fraction * 100.0)));
            bool moved = pct != lastPct;
            if (label != null && progLabel.Text != label && !cancelAsked)
            {
                progLabel.Text = label;
                moved = true;
            }
            if (pct != lastPct)
            {
                lastPct = pct;
                progBar.Value = pct;
                progPct.Text = pct + "%";
            }
            Pump(moved);
        }

        /// <summary>Let WPF repaint and take a click on Cancel. Never called between a transaction's Start and Commit.</summary>
        private void Pump(bool force)
        {
            long now = pumpClock.ElapsedMilliseconds;
            if (!force && now - lastPump < 120) return;
            lastPump = now;
            try
            {
                Win.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Opens or closes the details panel. The window grows by the panel's height to make room for it (and gives the
        /// height back), so the list of views is not squeezed to a row or two.
        /// </summary>
        private void ShowDetails(bool show)
        {
            if (show == (detailsPanel.Visibility == Visibility.Visible)) return;
            detailsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (FullScreen || Drawer.Parked || Drawer.Sliding) return;
            try
            {
                if (!show)
                {
                    Win.Height = Math.Max(Win.MinHeight, Win.Height - detailsGrew);
                    detailsGrew = 0.0;
                    return;
                }
                double left, top, right, bottom;
                RevoChrome.WorkArea(Win, out left, out top, out right, out bottom);
                double want = detailsPanel.Height + detailsPanel.Margin.Bottom;
                double grow = Math.Max(0.0, Math.Min(want, (bottom - top) - Win.Height));
                double over = Win.Top + Win.Height + grow - bottom;
                if (over > 0.0) Win.Top = Math.Max(top, Win.Top - over);
                Win.Height += grow;
                detailsGrew = grow;
            }
            catch (Exception)
            {
            }
        }

        private void Say(string text, string tone)
        {
            statusTxt.Text = text;
            statusTxt.SetResourceReference(TextBlock.ForegroundProperty, tone);
        }

        // ------------------------------------------------------------------
        //  Events
        // ------------------------------------------------------------------

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (busy) return;
            if (key == Key.F5)
            {
                Refresh(false);
                args.Handled = true;
            }
            else if (key == Key.Delete && viewList.IsKeyboardFocusWithin)
            {
                RemoveSelected();
                args.Handled = true;
            }
            else if (key == Key.Escape && FullScreen)
            {
                ToggleFullScreen();
                args.Handled = true;
            }
        }

        private void OnRowDoubleClick(object sender, MouseButtonEventArgs args)
        {
            if (busy) return;
            var source = args.OriginalSource as DependencyObject;
            var item = source == null ? null : ItemsControl.ContainerFromElement(viewList, source) as ListBoxItem;
            var row = item == null ? null : item.DataContext as ArcViewRow;
            if (row == null) return;
            long id = row.Id;
            Send("open view", "Opening " + row.Name, false, app =>
            {
                UIDocument ui = app.ActiveUIDocument;
                if (ui == null || !ui.Document.Equals(doc)) throw new ArcStop("Switch Revit to the project this window was opened on, then try again.");
                ArcRunner.OpenView(ui, id);
                return null;
            }, result => { });
        }

        private void OnClosing(object sender, CancelEventArgs args)
        {
            if (busy)
            {
                args.Cancel = true;
                cancelAsked = true;
                return;
            }
            TakeOptions(false);
        }

        private void CopyDetails()
        {
            try
            {
                Clipboard.SetText(detailsTb.Text ?? "");
                Say("Details copied.", "Muted");
            }
            catch (Exception err)
            {
                Say("Could not reach the clipboard: " + err.Message, "Orange");
            }
        }

        private void OpenLogFolder()
        {
            try
            {
                Directory.CreateDirectory(ArcSettings.Dir());
                Process.Start(new ProcessStartInfo { FileName = ArcSettings.Dir(), UseShellExecute = true });
            }
            catch (Exception err)
            {
                Say("Could not open " + ArcSettings.Dir() + ": " + err.Message, "Orange");
            }
        }

        // ------------------------------------------------------------------
        //  Revisions
        // ------------------------------------------------------------------

        private void NewRevision()
        {
            if (busy) return;
            var dialog = new ArcRevisionWindow(this, DateTime.Now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
            if (!dialog.ShowModal()) return;
            string description = dialog.Description, date = dialog.Date, by = dialog.IssuedBy, to = dialog.IssuedTo;
            var notes = new List<string>();
            long made = 0;
            Send("new revision", "Making the revision", false, app =>
            {
                made = ArcRunner.CreateRevision(doc, description, date, by, to, notes);
                return ArcModel.Revisions(doc);
            }, result =>
            {
                project.Revisions = (List<ArcRevisionInfo>)result;
                filling = true;
                try
                {
                    revCb.ItemsSource = project.Revisions.Select(r => r.Label()).ToList();
                    SelectRevision(made);
                }
                finally
                {
                    filling = false;
                }
                Say(notes.Count == 0 ? "Revision made and picked." : "Revision made, but: " + string.Join("; ", notes), notes.Count == 0 ? "Green" : "Orange");
            });
        }

        // ------------------------------------------------------------------
        //  The run
        // ------------------------------------------------------------------

        private void Run()
        {
            if (busy) return;
            ArcLinkInfo link = SelectedLink();
            if (link == null)
            {
                Say(project.Links.Count == 0 ? "Link the previous version of this model first, then press Refresh." : "Pick the link holding the previous version.", "Red");
                return;
            }
            if (!link.Loaded)
            {
                Say("That link is not loaded. Load it in Manage Links, then press Refresh.", "Red");
                return;
            }
            if (rows.Count == 0)
            {
                Say("Add at least one view to check.", "Red");
                return;
            }
            ArcRevisionInfo revision = SelectedRevision();
            if (revision == null)
            {
                Say("Pick the revision the clouds go on, or make a new one.", "Red");
                return;
            }
            if (revision.Issued)
            {
                Say("That revision is issued and cannot take new clouds. Pick another, or make a new one.", "Red");
                return;
            }
            List<string> cats = ArcSettings.Categories();
            if (cats.Count == 0)
            {
                Say("Choose at least one category to compare.", "Red");
                return;
            }
            if (!TakeOptions(true)) return;

            var plan = new ArcPlan
            {
                LinkId = link.Id,
                RevisionId = revision.Id,
                Views = rows.Select(r => r.Info).ToList(),
                Categories = cats,
                Options = ArcOptions.FromSettings(),
            };
            Dictionary<long, ArcViewRow> byId = rows.ToDictionary(r => r.Id);
            foreach (ArcViewRow row in rows)
            {
                row.Status = "waiting";
                row.Tone = "muted";
            }
            var callbacks = new ArcCallbacks
            {
                Progress = (index, total, label, stage, step) =>
                    Report((index + Math.Max(0.0, Math.Min(1.0, step))) / Math.Max(1, total),
                           "View " + (index + 1) + " of " + total + " - " + label + ": " + stage),
                Row = (id, text, tone) =>
                {
                    ArcViewRow row;
                    if (!byId.TryGetValue(id, out row)) return;
                    row.Status = text;
                    row.Tone = tone;
                    try
                    {
                        viewList.ScrollIntoView(row);
                    }
                    catch (Exception)
                    {
                    }
                    Pump(true);
                },
                Tick = () => Pump(false),
                Cancelled = () => cancelAsked,
            };

            Say("Comparing " + plan.Views.Count + " view" + ArcCore.Plural(plan.Views.Count, "", "s") + " with " + link.Name + "...", "Muted");
            Send("compare", "Starting", true, app => ArcRunner.Run(doc, plan, callbacks), result => ShowResult((ArcRunResult)result));
        }

        private void ShowResult(ArcRunResult run)
        {
            lastClouds = new List<long>(run.CloudIds);
            undoBtn.Visibility = lastClouds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            detailsTb.Text = Details(run);
            if (run.NeedsLook) ShowDetails(true);

            int clouds = run.TotalClouds, views = run.Views.Count, withClouds = run.Views.Count(v => v.Clouds > 0);
            string took = run.Seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
            string look = run.Views.Any(v => v.Error != null || v.Notes.Count > 0) ? " Some views need a look - see Details." : "";
            if (run.Error != null)
            {
                Say("Stopped: " + run.Error, "Red");
                ArcDialogs.Alert(this, ArcUi.Title, run.Error);
            }
            else if (run.Cancelled)
                Say("Cancelled after " + views + " view" + ArcCore.Plural(views, "", "s") + ": " + clouds + " cloud" + ArcCore.Plural(clouds, "", "s") + " drawn." + look, "Orange");
            else if (clouds > 0)
                Say(clouds + " cloud" + ArcCore.Plural(clouds, "", "s") + " drawn on " + withClouds + " of " + views + " view" + ArcCore.Plural(views, "", "s") +
                    " in " + took + "." + look, look.Length > 0 ? "Orange" : "Green");
            else
                Say("No changes to cloud in " + views + " view" + ArcCore.Plural(views, "", "s") + " (" + took + ")." + look, look.Length > 0 ? "Orange" : "Muted");
        }

        /// <summary>The run as text: what was compared against what, and view by view what was found. Made to be pasted.</summary>
        private static string Details(ArcRunResult run)
        {
            var text = new StringBuilder();
            text.Append(ArcSettings.BuildInfo()).Append('\n');
            text.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append("   ")
                .Append(run.Views.Count).Append(" view(s), ").Append(run.TotalClouds).Append(" cloud(s), ")
                .Append(run.Seconds.ToString("0.0", CultureInfo.InvariantCulture)).Append(" s").Append(run.Cancelled ? "   CANCELLED" : "").Append('\n');
            text.Append("settings: ").Append(ArcSettings.Dump()).Append('\n');
            if (run.Error != null) text.Append("STOPPED: ").Append(run.Error).Append('\n');
            foreach (string line in run.Header) text.Append(line).Append('\n');
            foreach (ArcViewResult view in run.Views)
            {
                text.Append('\n').Append(view.Label).Append("   (");
                if (view.Error != null) text.Append("FAILED");
                else text.Append(view.Clouds).Append(" cloud(s) from ").Append(view.Changes).Append(" change(s)");
                text.Append(", ").Append(view.Seconds.ToString("0.0", CultureInfo.InvariantCulture)).Append(" s)\n");
                if (view.Error != null) text.Append("  ! ").Append(view.Error).Append('\n');
                foreach (string note in view.Notes) text.Append("  ! ").Append(note).Append('\n');
                foreach (string info in view.Info) text.Append("  - ").Append(info).Append('\n');
            }
            text.Append("\nlog: ").Append(ArcSettings.LogPath());
            return text.ToString();
        }

        private void RemoveLastClouds()
        {
            if (busy || lastClouds.Count == 0) return;
            int count = lastClouds.Count;
            if (!ArcDialogs.Confirm(this, "Remove last run's clouds",
                                    "Delete the " + count + " revision cloud" + ArcCore.Plural(count, "", "s") + " the last run drew?\n\n" +
                                    "Clouds drawn by hand or by an earlier run are left alone.", "Remove", "Keep"))
                return;
            List<long> ids = lastClouds;
            Send("remove clouds", "Removing the clouds", false, app => ArcRunner.DeleteClouds(doc, ids), result =>
            {
                int gone = (int)result;
                lastClouds = new List<long>();
                undoBtn.Visibility = Visibility.Collapsed;
                foreach (ArcViewRow row in rows)
                {
                    row.Status = "";
                    row.Tone = "muted";
                }
                Say(gone + " cloud" + ArcCore.Plural(gone, "", "s") + " removed." + (gone < count ? " The rest had already gone." : ""), "Muted");
            });
        }
    }
}
