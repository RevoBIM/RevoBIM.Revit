using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.SpaceNameToElement;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBox = System.Windows.Controls.TextBox;
using TreeView = System.Windows.Controls.TreeView;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.SpaceNameToElement
{
    /// <summary>
    /// The modeless window (port of snte_window.py) on the house chrome: header, theme chip, shrink to taskbar, full
    /// screen and grips come from <see cref="ThemedWindow"/>. Every read after the first and every write goes through
    /// one ExternalEvent.
    /// </summary>
    internal sealed class SnteWindow : ThemedWindow
    {
        /// <summary>The open window, so a second ribbon press brings it back instead of opening another.</summary>
        public static SnteWindow Current;

        private readonly UIApplication uiapp;
        private readonly Document doc;
        private readonly SnteEventHandler handler;
        private readonly SnteTree builder;

        private readonly TextBlock infoTxt, treeEmpty, paramInfo, statusTxt, progLabel, progPct;
        private readonly TextBox searchTb;
        private readonly TreeView catTree;
        private readonly ComboBox paramCb;
        private readonly CheckBox optOverwrite, optClear, optBind;
        private readonly Button runBtn, cancelBtn, refreshBtn, allBtn, noneBtn;
        private readonly FrameworkElement progPanel, body;
        private readonly ProgressBar progBar;

        private List<CategoryNode> catNodes = new List<CategoryNode>();
        private List<ParamOption> parameters = new List<ParamOption>();
        private Dictionary<string, ParamOption> paramsByName = new Dictionary<string, ParamOption>();
        private int spacesCount;
        private bool busy, cancelAsked, suppress;
        private int lastPct = -1;
        private readonly Stopwatch pumpClock = Stopwatch.StartNew();
        private long lastPump;
        public bool Closed;

        public SnteWindow(UIApplication uiapp, Document doc)
            : base(SnteUi.Config, "SpaceNameToElement.xaml")
        {
            this.uiapp = uiapp;
            this.doc = doc;
            RevoChrome.OwnToRevit(Win, uiapp);

            infoTxt = Find<TextBlock>("info_txt");
            treeEmpty = Find<TextBlock>("tree_empty");
            paramInfo = Find<TextBlock>("param_info");
            statusTxt = Find<TextBlock>("status_txt");
            progLabel = Find<TextBlock>("prog_label");
            progPct = Find<TextBlock>("prog_pct");
            searchTb = Find<TextBox>("search_tb");
            catTree = Find<TreeView>("cat_tree");
            paramCb = Find<ComboBox>("param_cb");
            optOverwrite = Find<CheckBox>("opt_overwrite");
            optClear = Find<CheckBox>("opt_clear");
            optBind = Find<CheckBox>("opt_bind");
            runBtn = Find<Button>("run_btn");
            cancelBtn = Find<Button>("cancel_btn");
            refreshBtn = Find<Button>("refresh_btn");
            allBtn = Find<Button>("all_btn");
            noneBtn = Find<Button>("none_btn");
            progPanel = Find("prog_panel");
            progBar = Find<ProgressBar>("prog_bar");
            body = Find("body");

            handler = new SnteEventHandler();
            handler.OnError = text =>
            {
                SetBusy(false);
                RevoChrome.Later(Win, () => SnteDialogs.Alert(this, "Space Name To Element", "The run failed:\n\n" + text));
            };

            builder = new SnteTree(catTree, treeEmpty, SelectionChanged);

            var searchLater = new RevoBIM.Helpers.TypingDelay(() => builder.Rebuild(searchTb.Text));
            searchTb.TextChanged += (s, a) =>
            {
                if (!busy) searchLater.Poke();
            };
            allBtn.Click += (s, a) => builder.SetVisible(true, searchTb.Text);
            noneBtn.Click += (s, a) => builder.SetVisible(false, searchTb.Text);
            refreshBtn.Click += (s, a) => Refresh();
            runBtn.Click += (s, a) => Run();
            cancelBtn.Click += (s, a) =>
            {
                cancelAsked = true;
                progLabel.Text = "Stopping after this chunk...";
                SnteLog.Write("cancel: asked");
            };
            paramCb.KeyUp += ParamKeyUp;
            paramCb.PreviewMouseLeftButtonDown += ParamClicked;
            paramCb.SelectionChanged += (s, a) =>
            {
                if (suppress || busy) return;
                UpdateParamInfo();
                RememberParam();
            };

            optOverwrite.IsChecked = SnteSettings.GetBool("overwrite");
            optClear.IsChecked = SnteSettings.GetBool("clear_empty");
            optBind.IsChecked = SnteSettings.GetBool("auto_bind");
            optBind.Checked += (s, a) => UpdateParamInfo();
            optBind.Unchecked += (s, a) => UpdateParamInfo();

            Win.Closing += OnClosing;
            Win.Closed += (s, a) =>
            {
                Closed = true;
                if (ReferenceEquals(Current, this)) Current = null;
                SnteLog.Write("close");
            };

            SnteLog.Write("open: model '" + doc.Title + "', workshared " + doc.IsWorkshared + ", theme " + Config.ThemeSetting() + " -> " + Resolved);
            ReadModel();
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
        //  Reading the model
        // ------------------------------------------------------------------

        /// <summary>Reads categories, parameters and spaces. Must run in Revit's API context (the command or the event).</summary>
        private void ReadModel()
        {
            SetBusy(true, "Reading the model");
            var clock = Stopwatch.StartNew();
            try
            {
                catNodes = SnteCore.ReadModelTree(doc, (d, t) => Report(d, t, "Reading the model"));
                parameters = SnteCore.GetInstanceTextParams(doc);
                paramsByName = new Dictionary<string, ParamOption>();
                foreach (ParamOption p in parameters) paramsByName[p.Name.ToLowerInvariant()] = p;
                spacesCount = SnteCore.GetPlacedSpaces(doc).Count;

                builder.SetNodes(catNodes);
                FillParams("");
                string remembered = SnteSettings.Get("parameter");
                if (paramsByName.ContainsKey(remembered.ToLowerInvariant())) SetParamText(remembered);
                infoTxt.Text = spacesCount + " placed space(s), " + catNodes.Count + " categor" + SnteCore.Plural(catNodes.Count, "y", "ies") +
                               " with placed elements. Expand a category to pick individual families and types.";
                SnteLog.Write("read: " + spacesCount + " spaces, " + catNodes.Count + " categories, " + catNodes.Sum(c => c.Count) + " elements, " +
                              parameters.Count + " text parameters, " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s");
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void Refresh()
        {
            if (busy) return;
            List<string> kept = SnteCore.SelectedCategories(catNodes).Select(c => c.Name).ToList();
            Raise("refresh", app =>
            {
                if (!doc.IsValidObject)
                {
                    RevoChrome.Later(Win, () => SnteDialogs.Alert(this, "Space Name To Element", "The project this window was opened on is closed."));
                    return;
                }
                ReadModel();
                builder.Rebuild(searchTb.Text);
                builder.RestoreSelection(kept);
                SelectionChanged();
            });
        }

        private void Raise(string what, Action<UIApplication> job)
        {
            handler.Job = job;
            ExternalEventRequest answer;
            try
            {
                answer = handler.Event.Raise();
            }
            catch (Exception err)
            {
                SnteLog.Write("raise: " + what + " failed: " + err.Message);
                handler.Job = null;
                SnteDialogs.Alert(this, "Space Name To Element", "Could not reach Revit: " + err.Message);
                return;
            }
            SnteLog.Write("raise: " + what + " -> " + answer);
            if (answer != ExternalEventRequest.Accepted)
            {
                handler.Job = null;
                SetBusy(false);
                SnteDialogs.Alert(this, "Space Name To Element", "Revit did not take the request (" + answer + "). Finish what Revit is doing and try again.");
            }
        }

        // ------------------------------------------------------------------
        //  The parameter picker
        // ------------------------------------------------------------------

        private int FillParams(string keyword)
        {
            string low = (keyword ?? "").Trim().ToLowerInvariant();
            List<string> items = parameters.Where(p => low.Length == 0 || p.Name.ToLowerInvariant().Contains(low)).Select(p => p.Name).ToList();
            suppress = true;
            try
            {
                paramCb.ItemsSource = items;
            }
            finally
            {
                suppress = false;
            }
            return items.Count;
        }

        private void SetParamText(string text)
        {
            suppress = true;
            try
            {
                paramCb.Text = text;
            }
            finally
            {
                suppress = false;
            }
        }

        private ParamOption CurrentParam()
        {
            ParamOption p;
            return paramsByName.TryGetValue((paramCb.Text ?? "").Trim().ToLowerInvariant(), out p) ? p : null;
        }

        private void CaretToEnd()
        {
            try
            {
                paramCb.ApplyTemplate();
                var editor = paramCb.Template.FindName("PART_EditableTextBox", paramCb) as TextBox;
                if (editor != null) editor.CaretIndex = (editor.Text ?? "").Length;
            }
            catch (Exception)
            {
            }
        }

        private void UpdateParamInfo()
        {
            ParamOption prm = CurrentParam();
            if (prm == null)
            {
                string typed = (paramCb.Text ?? "").Trim();
                if (typed.Length > 0) SayParam("No instance text parameter called '" + typed + "'.", "Red");
                else SayParam("Type a keyword to narrow the list.", "Muted");
                return;
            }
            if (prm.Builtin)
            {
                SayParam("Built-in instance parameter - available on most categories, no binding needed.", "Muted");
                return;
            }
            List<string> missing = SnteCore.SelectedCategories(catNodes).Where(c => !prm.BoundTo(c.CatIdValue)).Select(c => c.Name).OrderBy(n => n).ToList();
            string kind = char.ToUpperInvariant(prm.Kind[0]) + prm.Kind.Substring(1);
            string baseText = kind + ", bound to " + prm.CatIds.Count + " categor" + SnteCore.Plural(prm.CatIds.Count, "y", "ies") + ".";
            string list = string.Join(", ", missing.Take(4)) + (missing.Count > 4 ? "..." : "");
            if (missing.Count > 0 && optBind.IsChecked == true) SayParam(baseText + " Will be added to: " + list, "Orange");
            else if (missing.Count > 0) SayParam(baseText + " Not bound to: " + list + " - tick the option below to add them.", "Red");
            else SayParam(baseText + " All ticked categories are bound.", "Muted");
        }

        private void SayParam(string text, string brushKey)
        {
            paramInfo.Text = text;
            paramInfo.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        }

        private void ParamClicked(object sender, MouseButtonEventArgs args)
        {
            if (busy || paramCb.IsDropDownOpen) return;
            string keep = paramCb.Text ?? "";
            FillParams("");
            SetParamText(keep);
        }

        private void ParamKeyUp(object sender, KeyEventArgs args)
        {
            Key key = args.Key;
            if (key == Key.Up || key == Key.Down || key == Key.Left || key == Key.Right || key == Key.Tab ||
                key == Key.LeftShift || key == Key.RightShift || key == Key.LeftCtrl || key == Key.RightCtrl)
                return;
            if (key == Key.Escape)
            {
                paramCb.IsDropDownOpen = false;
                return;
            }
            if (key == Key.Enter)
            {
                paramCb.IsDropDownOpen = false;
                UpdateParamInfo();
                RememberParam();
                return;
            }
            string keyword = paramCb.Text ?? "";
            int count = FillParams(keyword);
            SetParamText(keyword);
            CaretToEnd();
            paramCb.IsDropDownOpen = count > 0;
            UpdateParamInfo();
        }

        private void RememberParam()
        {
            ParamOption prm = CurrentParam();
            if (prm != null) SnteSettings.Set("parameter", prm.Name);
        }

        // ------------------------------------------------------------------
        //  Progress, inside the window
        // ------------------------------------------------------------------

        private void SetBusy(bool value, string label = "")
        {
            busy = value;
            if (value) cancelAsked = false;
            lastPct = -1;
            Drawer.Busy = value;
            progPanel.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            cancelBtn.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            runBtn.IsEnabled = !value;
            foreach (string name in new[] { "theme_btn", "max_btn", "close_btn" })
            {
                var el = Find(name);
                if (el != null) el.IsHitTestVisible = !value;
            }
            // the body is deaf during a run (pumped input cannot reach a handler mid-run); Cancel stays live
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
                try
                {
                    builder.RefreshStates();
                }
                catch (Exception)
                {
                }
                SelectionChanged();
            }
            Pump(true);
        }

        /// <summary>
        /// Repaint when the whole percent moves, and in any case every 120 ms: a few hundred spaces can spend whole
        /// seconds inside one percent, and a window that has not painted for a second goes white.
        /// </summary>
        private void Report(int done, int total, string label)
        {
            int pct = total <= 0 ? 0 : Math.Min(100, (int)(done * 100.0 / total));
            if (label != null && progLabel.Text != label && !cancelAsked)
            {
                progLabel.Text = label;
                lastPct = -1;
            }
            bool moved = pct != lastPct;
            if (moved)
            {
                lastPct = pct;
                progBar.Value = pct;
                progPct.Text = pct + "%";
            }
            Pump(moved);
        }

        /// <summary>Let WPF repaint. Never called between a transaction's Start and Commit.</summary>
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

        private bool IsCancelled()
        {
            return cancelAsked;
        }

        // ------------------------------------------------------------------
        //  Events
        // ------------------------------------------------------------------

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (busy) return;
            if (key == Key.F5)
            {
                Refresh();
                args.Handled = true;
            }
            else if (key == Key.Escape && FullScreen)
            {
                ToggleFullScreen();
                args.Handled = true;
            }
        }

        private void SelectionChanged()
        {
            int cats, types, elements;
            SnteCore.SelectionCounts(catNodes, out cats, out types, out elements);
            statusTxt.Text = elements > 0
                ? elements + " element(s) in " + types + " type(s), " + cats + " categor" + SnteCore.Plural(cats, "y", "ies")
                : "Nothing selected";
            runBtn.IsEnabled = elements > 0 && !busy;
            UpdateParamInfo();
        }

        private void OnClosing(object sender, CancelEventArgs args)
        {
            if (busy)
            {
                args.Cancel = true;
                cancelAsked = true;
                return;
            }
            SaveAll();
        }

        private void SaveAll()
        {
            SnteSettings.SetBool("overwrite", optOverwrite.IsChecked == true);
            SnteSettings.SetBool("clear_empty", optClear.IsChecked == true);
            SnteSettings.SetBool("auto_bind", optBind.IsChecked == true);
            ParamOption prm = CurrentParam();
            if (prm != null) SnteSettings.Set("parameter", prm.Name);
        }

        // ------------------------------------------------------------------
        //  The run
        // ------------------------------------------------------------------

        private void Run()
        {
            if (busy) return;
            ParamOption prm = CurrentParam();
            if (prm == null)
            {
                UpdateParamInfo();
                paramCb.Focus();
                return;
            }
            int cats, types, elements;
            SnteCore.SelectionCounts(catNodes, out cats, out types, out elements);
            if (elements == 0) return;
            SaveAll();

            var text = new StringBuilder();
            text.Append("About to write '").Append(prm.Name).Append("' onto ").Append(elements).Append(" element(s), across ")
                .Append(types).Append(" type(s) in ").Append(cats).Append(" categor").Append(SnteCore.Plural(cats, "y", "ies")).Append(".\n\n")
                .Append(spacesCount).Append(" placed space(s) will be scanned.");
            List<string> missing = SnteCore.SelectedCategories(catNodes).Where(c => !prm.BoundTo(c.CatIdValue)).Select(c => c.Name).OrderBy(n => n).ToList();
            if (missing.Count > 0 && optBind.IsChecked == true && !prm.Builtin)
                text.Append("\n\nThe parameter will first be added to: ").Append(string.Join(", ", missing)).Append('.');
            if (optClear.IsChecked == true)
                text.Append("\n\nElements found in no space will have '").Append(prm.Name).Append("' cleared.");

            bool go;
            try
            {
                go = SnteDialogs.Confirm(this, "Space Name To Element", text.ToString(), "Run", "Cancel");
            }
            catch (Exception err)
            {
                SnteLog.Write("confirm: themed dialog failed, using Revit's: " + err.Message);
                go = SnteDialogs.RevitConfirm(text.ToString());
            }
            if (!go) return;

            var options = new RunOptions
            {
                Overwrite = optOverwrite.IsChecked == true,
                ClearEmpty = optClear.IsChecked == true,
                AutoBind = optBind.IsChecked == true,
                ChunkSize = SnteSettings.GetInt("chunk_size", 200),
            };
            List<CategoryNode> nodes = new List<CategoryNode>(catNodes);

            // the progress band goes up and the window repaints before Revit takes the thread, so the patch the
            // confirm dialog covered does not stay white until the first progress update
            SetBusy(true, "Starting");
            Raise("run", app =>
            {
                RunResult result;
                try
                {
                    if (!doc.IsValidObject) throw new InvalidOperationException("The project this window was opened on is closed.");
                    result = SnteOps.RunTransfer(doc, SnteCore.SelectedCategories(nodes), prm, options, Report, IsCancelled);
                }
                catch (Exception err)
                {
                    SnteLog.Write("error: run: " + err);
                    SetBusy(false);
                    string detail = err.ToString();
                    RevoChrome.Later(Win, () => SnteDialogs.Alert(this, "Space Name To Element", "The run failed:\n\n" + detail));
                    return;
                }
                SetBusy(false);
                // not from in here: a modal dialog inside the event's Execute runs a nested loop inside Revit's API
                // context and the window comes back unable to take a click. It goes on the dispatcher instead.
                RevoChrome.Later(Win, () => ShowResult(result, prm.Name));
            });
        }

        private void ShowResult(RunResult r, string paramName)
        {
            var lines = new List<string>();
            if (r.Cancelled)
            {
                lines.Add("Stopped before the end - what had already been written is kept.");
                lines.Add("");
            }
            if (r.BoundAdded.Count > 0) lines.Add("Parameter added to: " + string.Join(", ", r.BoundAdded.OrderBy(n => n)));
            if (r.BoundFailed.Count > 0) lines.Add("Could not be bound: " + string.Join(", ", r.BoundFailed.Distinct().OrderBy(n => n)));
            if (r.BoundAdded.Count > 0 || r.BoundFailed.Count > 0) lines.Add("");

            lines.Add("Written: " + r.Written);
            if (r.Cleared > 0) lines.Add("Cleared: " + r.Cleared);
            lines.Add("Already correct: " + r.Unchanged);
            if (r.SkippedFilled > 0) lines.Add("Left alone, already had a value: " + r.SkippedFilled);
            lines.Add("Not in any space: " + r.NoSpace);
            if (r.NoParam > 0)
            {
                lines.Add("");
                lines.Add("No writeable '" + paramName + "': " + r.NoParam);
                foreach (var kv in r.MissingByCat) lines.Add("   " + kv.Key + ": " + kv.Value);
            }
            if (r.Locked > 0)
            {
                lines.Add("");
                lines.Add("Locked by somebody else: " + r.Locked + " (" + string.Join(", ", r.LockedNames) + ")");
            }
            if (r.SpacesNoGeometry > 0)
            {
                lines.Add("");
                lines.Add(r.SpacesNoGeometry + " space(s) gave no geometry and were skipped - check Area and Volume Computations.");
            }
            if (r.Error != null)
            {
                lines.Add("");
                lines.Add(r.Error);
            }
            SnteDialogs.Alert(this, "Space Name To Element", string.Join("\n", lines));
        }
    }
}
