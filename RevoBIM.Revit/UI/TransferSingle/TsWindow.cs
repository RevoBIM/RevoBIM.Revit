using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.TransferSingle;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBox = System.Windows.Controls.TextBox;
using TreeView = System.Windows.Controls.TreeView;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.TransferSingle
{
    /// <summary>One row of a From list, bound by SourceTemplate in Theme.xaml (public, with properties, for WPF binding).</summary>
    public sealed class TsSourceRow
    {
        public string Title { get; set; }
        public string Note { get; set; }
        public string State { get; set; }
    }

    /// <summary>
    /// The modeless Transfer Single window on the house chrome. Two tabs, Transfer Settings and Transfer Families, each with
    /// its own source model, search and tick tree; one shared list of models to write to. The first read runs in the
    /// command; every later read and the transfer go through one ExternalEvent.
    /// </summary>
    internal sealed class TsWindow : ThemedWindow
    {
        public static TsWindow Current;

        private sealed class Tab
        {
            public string Key;
            public string Noun;
            public FrameworkElement Panel;
            public ComboBox Source;
            public TextBox Search;
            public TsTree Tree;
            public TsDoc Doc;
            public TypingDelay SearchLater;
        }

        private UIApplication uiapp;
        private readonly TsEventHandler handler;
        private readonly Tab settingsTab, familiesTab;
        private Tab current;

        private readonly TextBlock statusTxt, progLabel, progPct, targetsHint;
        private readonly StackPanel targetsPanel;
        private readonly CheckBox optReplace;
        private readonly Button runBtn, cancelBtn;
        private readonly RadioButton tabSettingsBtn, tabFamiliesBtn;
        private readonly FrameworkElement progPanel, body, tabBar;
        private readonly ProgressBar progBar;

        private List<TsDoc> docs = new List<TsDoc>();
        /// <summary>What the From lists offer: every model in the session, the active one first (to copy it into other open models).</summary>
        private List<TsDoc> sources = new List<TsDoc>();
        private readonly HashSet<string> tickedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool targetsSeeded;
        private bool busy, cancelAsked, suppress;
        private int lastPct = -1;
        private readonly Stopwatch pumpClock = Stopwatch.StartNew();
        private long lastPump;
        public bool Closed;

        public TsWindow(UIApplication uiapp)
            : base(TsUi.Config, "TransferSingle.xaml")
        {
            this.uiapp = uiapp;
            RevoChrome.OwnToRevit(Win, uiapp);

            statusTxt = Find<TextBlock>("status_txt");
            progLabel = Find<TextBlock>("prog_label");
            progPct = Find<TextBlock>("prog_pct");
            targetsHint = Find<TextBlock>("targets_hint");
            targetsPanel = Find<StackPanel>("targets_panel");
            optReplace = Find<CheckBox>("opt_replace");
            runBtn = Find<Button>("run_btn");
            cancelBtn = Find<Button>("cancel_btn");
            tabSettingsBtn = Find<RadioButton>("tab_settings");
            tabFamiliesBtn = Find<RadioButton>("tab_families");
            progPanel = Find("prog_panel");
            progBar = Find<ProgressBar>("prog_bar");
            body = Find("body");
            tabBar = Find("tab_bar");

            handler = new TsEventHandler();
            handler.OnError = text =>
            {
                SetBusy(false);
                RevoChrome.Later(Win, () => TsDialogs.Alert(this, "Transfer Single", "Something went wrong:\n\n" + text, "Red"));
            };

            settingsTab = MakeTab("settings", "setting", "settings");
            familiesTab = MakeTab("families", "family", "families");

            tabSettingsBtn.Checked += (s, a) => ShowTab(settingsTab);
            tabFamiliesBtn.Checked += (s, a) => ShowTab(familiesTab);
            optReplace.IsChecked = TsSettings.GetBool("replace");
            optReplace.Checked += (s, a) => TsSettings.SetBool("replace", true);
            optReplace.Unchecked += (s, a) => TsSettings.SetBool("replace", false);
            runBtn.Click += (s, a) => Run();
            cancelBtn.Click += (s, a) =>
            {
                cancelAsked = true;
                progLabel.Text = "Stopping after this group...";
                TsLog.Write("cancel: asked");
            };

            Win.Closing += OnClosing;
            Win.Closed += (s, a) =>
            {
                Closed = true;
                if (ReferenceEquals(Current, this)) Current = null;
                TsLog.Write("close");
            };

            Document active = uiapp.ActiveUIDocument == null ? null : uiapp.ActiveUIDocument.Document;
            TsLog.Write("open: active '" + (active == null ? "-" : active.Title) + "', theme " + Config.ThemeSetting() + " -> " + Resolved);

            // the From boxes start empty: nothing is read until a model is chosen
            ListDocuments();
            Prompt(settingsTab);
            Prompt(familiesTab);
            if (TsSettings.Get("tab") == "families") tabFamiliesBtn.IsChecked = true;
            else ShowTab(settingsTab);
        }

        private Tab MakeTab(string key, string one, string many)
        {
            var tab = new Tab
            {
                Key = key,
                Noun = one,
                Panel = Find(key + "_panel"),
                Source = Find<ComboBox>(key + "_src_cb"),
                Search = Find<TextBox>(key + "_search_tb"),
            };
            tab.Tree = new TsTree(Find<TreeView>(key + "_tree"), Find<TextBlock>(key + "_empty"), SelectionChanged);
            tab.SearchLater = new TypingDelay(() => tab.Tree.Rebuild(tab.Search.Text));
            tab.Search.TextChanged += (s, a) =>
            {
                if (!busy) tab.SearchLater.Poke();
            };
            Find<Button>(key + "_all_btn").Click += (s, a) => tab.Tree.SetVisible(true);
            Find<Button>(key + "_none_btn").Click += (s, a) => tab.Tree.SetVisible(false);
            Find<Button>(key + "_expand_btn").Click += (s, a) => tab.Tree.ExpandAll(true);
            Find<Button>(key + "_collapse_btn").Click += (s, a) => tab.Tree.ExpandAll(false);
            Find<Button>(key + "_refresh_btn").Click += (s, a) => Refresh();
            tab.Source.SelectionChanged += (s, a) =>
            {
                if (suppress || busy) return;
                SourceChanged(tab);
            };
            return tab;
        }

        public void Show()
        {
            Win.Show();
        }

        /// <summary>
        /// The ribbon button pressed again (API context): the open models are listed again, so switching the active host
        /// and pressing the button brings the window back with "This model" and the targets up to date.
        /// </summary>
        public void Relist(UIApplication app)
        {
            if (busy) return;
            uiapp = app;
            try
            {
                ListDocuments();
                foreach (Tab tab in new[] { settingsTab, familiesTab })
                    if (tab.Doc == null) Prompt(tab);
                FillTargets();
                SelectionChanged();
            }
            catch (Exception err)
            {
                TsLog.Write("relist: failed: " + err.Message);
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

        // ------------------------------------------------------------------
        //  Tabs, sources and targets
        // ------------------------------------------------------------------

        private void ShowTab(Tab tab)
        {
            current = tab;
            settingsTab.Panel.Visibility = tab == settingsTab ? Visibility.Visible : Visibility.Collapsed;
            familiesTab.Panel.Visibility = tab == familiesTab ? Visibility.Visible : Visibility.Collapsed;
            TsSettings.Set("tab", tab.Key);
            FillTargets();
            SelectionChanged();
        }

        /// <summary>
        /// Lists the models into both From boxes (everything in the session but the active model), keeping a tab's choice
        /// while that model is still there. Nothing is chosen for a tab that had no choice.
        /// </summary>
        private void ListDocuments()
        {
            docs = TsCore.OpenDocuments(uiapp);
            sources = docs.ToList();
            if (!targetsSeeded)
            {
                targetsSeeded = true;
                foreach (TsDoc d in docs)
                    if (d.Active && d.Editable) tickedTargets.Add(d.Title);
            }
            TsLog.Write("docs: " + string.Join(", ", docs.Select(d => d.Title + " [" + d.State + (d.Editable ? "" : ", read only") + "]")));
            var rows = sources.Select(d => new TsSourceRow { Title = d.Title, Note = d.Note, State = d.State }).ToList();
            foreach (Tab tab in new[] { settingsTab, familiesTab })
            {
                TsDoc keep = tab.Doc == null ? null : sources.FirstOrDefault(d => string.Equals(d.Title, tab.Doc.Title, StringComparison.OrdinalIgnoreCase));
                suppress = true;
                try
                {
                    tab.Source.ItemsSource = rows;
                    tab.Source.SelectedIndex = keep == null ? -1 : sources.IndexOf(keep);
                }
                finally
                {
                    suppress = false;
                }
                tab.Doc = keep;
            }
        }

        private TsDoc Selected(Tab tab)
        {
            int i = tab.Source.SelectedIndex;
            return i >= 0 && i < sources.Count ? sources[i] : null;
        }

        /// <summary>The tree of a tab with no source: green "choose one", or red when there is nothing to choose.</summary>
        private void Prompt(Tab tab)
        {
            if (!sources.Any(d => !d.Active))
                tab.Tree.Prompt("No linked models are open.\n\nLoad a link into this model, or open another model in this Revit session, then press Refresh.", "Red");
            else
                tab.Tree.Prompt("Choose a linked or open model in From above to list its " + (tab == settingsTab ? "settings" : "families") + ".", "Green");
        }

        /// <summary>Reads a tab's source model into its tree. API context only (the command or the event).</summary>
        private void ReadTab(Tab tab, bool keepTicks)
        {
            HashSet<string> keep = keepTicks ? tab.Tree.TickedKeys() : null;
            tab.Doc = Selected(tab);
            if (tab.Doc == null || !tab.Doc.Doc.IsValidObject)
            {
                tab.Doc = null;
                Prompt(tab);
                return;
            }
            var clock = Stopwatch.StartNew();
            List<TsGroup> groups;
            try
            {
                groups = tab == settingsTab ? TsCore.ReadSettings(tab.Doc.Doc) : TsCore.ReadFamilies(tab.Doc.Doc);
            }
            catch (Exception err)
            {
                TsLog.Write("read: " + tab.Key + " from '" + tab.Doc.Title + "' failed: " + err);
                groups = new List<TsGroup>();
                string msg = err.Message;
                RevoChrome.Later(Win, () => TsDialogs.Alert(this, "Transfer Single", "Could not read '" + tab.Doc.Title + "':\n\n" + msg, "Red"));
            }
            tab.Tree.SetGroups(groups, tab.Search.Text);
            if (keep != null) tab.Tree.Restore(keep);
            TsLog.Write("read: " + tab.Key + " from '" + tab.Doc.Title + "': " + groups.Count + " groups, " + groups.Sum(g => g.Items.Count) + " items, " +
                        clock.Elapsed.TotalSeconds.ToString("0.00") + " s");
        }

        private void SourceChanged(Tab tab)
        {
            TsDoc pick = Selected(tab);
            if (pick == null) return;
            SetBusy(true, "Reading " + pick.Title);
            Raise("read " + tab.Key, app =>
            {
                uiapp = app;
                try
                {
                    ReadTab(tab, false);
                }
                finally
                {
                    SetBusy(false);
                }
                FillTargets();
            });
        }

        private void Refresh()
        {
            if (busy) return;
            SetBusy(true, "Reading the open models");
            Raise("refresh", app =>
            {
                uiapp = app;
                try
                {
                    ListDocuments();
                    ReadTab(settingsTab, true);
                    ReadTab(familiesTab, true);
                }
                finally
                {
                    SetBusy(false);
                }
                FillTargets();
            });
        }

        /// <summary>The models that can be written to, ticked as the user left them; the shown tab's source cannot be its own target.</summary>
        private void FillTargets()
        {
            targetsPanel.Children.Clear();
            List<TsDoc> editable = docs.Where(d => d.Editable).ToList();
            if (editable.Count == 0)
            {
                var none = new TextBlock { Text = "No model is open for editing.", FontSize = 11.5, Margin = new Thickness(0, 2, 0, 2) };
                none.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                targetsPanel.Children.Add(none);
            }
            foreach (TsDoc d in editable)
            {
                bool isSource = current != null && current.Doc != null && current.Doc.Doc.Equals(d.Doc);
                string label = d.Title + (d.Active ? "   (Active)" : "") + (isSource ? "   - the source on this tab" : "");
                var check = new CheckBox
                {
                    Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis },
                    IsChecked = tickedTargets.Contains(d.Title) && !isSource,
                    Margin = new Thickness(0, 3, 0, 3),
                    Tag = d.Title,
                    IsEnabled = !isSource,
                    Opacity = isSource ? 0.55 : 1.0,
                };
                check.Checked += (s, a) =>
                {
                    tickedTargets.Add((string)((CheckBox)s).Tag);
                    SelectionChanged();
                };
                check.Unchecked += (s, a) =>
                {
                    tickedTargets.Remove((string)((CheckBox)s).Tag);
                    SelectionChanged();
                };
                targetsPanel.Children.Add(check);
            }
            int links = docs.Count(d => d.Linked);
            if (current != null && current.Doc != null) TsLog.Write("targets: " + editable.Count + " editable, source '" + current.Doc.Title + "' (" + current.Doc.State + ")");
            targetsHint.Text = editable.Count + " open for editing" + (links > 0 ? ", " + links + " linked (read only)" : "");
        }

        /// <summary>
        /// The ticked models open for editing, active or not: Revit writes to a model in the background without it being
        /// the active view. The shown tab's source is never its own target.
        /// </summary>
        private List<TsDoc> Targets()
        {
            return docs.Where(d => d.Editable && tickedTargets.Contains(d.Title) && d.Doc.IsValidObject &&
                                   !(current != null && current.Doc != null && current.Doc.Doc.Equals(d.Doc))).ToList();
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
                TsLog.Write("raise: " + what + " failed: " + err.Message);
                handler.Job = null;
                SetBusy(false);
                TsDialogs.Alert(this, "Transfer Single", "Could not reach Revit: " + err.Message, "Red");
                return;
            }
            TsLog.Write("raise: " + what + " -> " + answer);
            if (answer != ExternalEventRequest.Accepted)
            {
                handler.Job = null;
                SetBusy(false);
                TsDialogs.Alert(this, "Transfer Single", "Revit did not take the request (" + answer + "). Finish what Revit is doing and try again.", "Orange");
            }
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
            body.IsHitTestVisible = !value;
            body.Opacity = value ? 0.7 : 1.0;
            tabBar.IsHitTestVisible = !value;
            if (value)
            {
                progLabel.Text = label;
                progPct.Text = "0%";
                progBar.Value = 0;
            }
            else
            {
                SelectionChanged();
            }
            Pump(true);
        }

        /// <summary>Called between transactions only: repaint when the percent moves, and every 120 ms at least.</summary>
        private void Report(int done, int total, string label)
        {
            int pct = total <= 0 ? 0 : Math.Min(100, (int)(done * 100.0 / total));
            if (label != null && progLabel.Text != label && !cancelAsked) progLabel.Text = label;
            bool moved = pct != lastPct;
            if (moved)
            {
                lastPct = pct;
                progBar.Value = pct;
                progPct.Text = pct + "%";
            }
            Pump(moved);
        }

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
            if (statusTxt == null) return;
            int s = TsCore.CheckedCount(settingsTab == null ? null : settingsTab.Tree.Groups);
            int f = TsCore.CheckedCount(familiesTab == null ? null : familiesTab.Tree.Groups);
            int t = Targets().Count;
            var parts = new List<string>();
            if (s > 0) parts.Add(s + " " + TsCore.Plural(s, "setting", "settings"));
            if (f > 0) parts.Add(f + " " + TsCore.Plural(f, "family", "families"));
            statusTxt.Text = parts.Count == 0
                ? "Nothing ticked"
                : string.Join(" and ", parts) + " ticked, into " + t + " " + TsCore.Plural(t, "model", "models");
            runBtn.IsEnabled = !busy && parts.Count > 0 && t > 0;
        }

        private void OnClosing(object sender, CancelEventArgs args)
        {
            if (busy)
            {
                args.Cancel = true;
                cancelAsked = true;
                return;
            }
            TsSettings.SetBool("replace", optReplace.IsChecked == true);
        }

        // ------------------------------------------------------------------
        //  The transfer
        // ------------------------------------------------------------------

        private TsBatch Batch(Tab tab)
        {
            List<TsItem> items = TsCore.CheckedItems(tab.Tree.Groups);
            if (items.Count == 0 || tab.Doc == null) return null;
            return new TsBatch { Source = tab.Doc.Doc, SourceTitle = tab.Doc.Title, Items = items };
        }

        private void Run()
        {
            if (busy) return;
            var batches = new List<TsBatch>();
            TsBatch sb = Batch(settingsTab), fb = Batch(familiesTab);
            if (sb != null) batches.Add(sb);
            if (fb != null) batches.Add(fb);
            List<TsDoc> targets = Targets();
            if (batches.Count == 0 || targets.Count == 0) return;
            bool replace = optReplace.IsChecked == true;

            var text = new StringBuilder();
            if (sb != null) text.Append(sb.Items.Count).Append(' ').Append(TsCore.Plural(sb.Items.Count, "setting", "settings")).Append(" from ").Append(sb.SourceTitle).Append('\n');
            if (fb != null) text.Append(fb.Items.Count).Append(' ').Append(TsCore.Plural(fb.Items.Count, "family", "families")).Append(" from ").Append(fb.SourceTitle).Append('\n');
            text.Append("\ninto:\n");
            foreach (TsDoc d in targets) text.Append("   ").Append(d.Title).Append('\n');
            text.Append('\n').Append(replace
                ? "Items the target already has will be REPLACED by the source's."
                : "Items the target already has are left alone (tick \"Replace\" to overwrite them).");
            if (targets.Any(d => d.Doc.IsWorkshared)) text.Append("\n\nWorkshared targets: anything owned by somebody else cannot be changed and is listed as failed.");

            bool go;
            try
            {
                go = TsDialogs.Confirm(this, "Transfer Single", text.ToString(), "Transfer", "Cancel");
            }
            catch (Exception err)
            {
                TsLog.Write("confirm: themed dialog failed, using Revit's: " + err.Message);
                go = TsDialogs.RevitConfirm(text.ToString());
            }
            if (!go) return;

            TsLog.Write("run: " + string.Join("; ", batches.Select(b => b.Items.Count + " from '" + b.SourceTitle + "'")) +
                        " -> " + string.Join(", ", targets.Select(d => d.Title)) + ", replace " + replace);
            var options = new TsOptions { Replace = replace };
            List<Document> targetDocs = targets.Select(d => d.Doc).ToList();

            SetBusy(true, "Starting");
            Raise("run", app =>
            {
                TsResult result;
                try
                {
                    foreach (TsBatch b in batches)
                        if (!b.Source.IsValidObject) throw new InvalidOperationException("'" + b.SourceTitle + "' has been closed.");
                    result = TsOps.Run(batches, targetDocs, options, Report, () => cancelAsked);
                }
                catch (Exception err)
                {
                    TsLog.Write("error: run: " + err);
                    SetBusy(false);
                    string detail = err.Message;
                    RevoChrome.Later(Win, () => TsDialogs.Alert(this, "Transfer failed", "The transfer stopped:\n\n" + detail +
                                                                "\n\nNothing after that point was changed. Details are in transfer_single.log.", "Red"));
                    return;
                }
                SetBusy(false);
                // not from inside the event: a modal dialog there leaves the window deaf to clicks afterwards.
                // After OK the tool stays open with every tick cleared, ready for the next transfer.
                RevoChrome.Later(Win, () =>
                {
                    ShowResult(result);
                    settingsTab.Tree.ClearAll();
                    familiesTab.Tree.ClearAll();
                    SelectionChanged();
                    TsLog.Write("run: result shown, ticks cleared");
                });
            });
        }

        private void ShowResult(TsResult r)
        {
            int added = r.Count(TsStatus.Added), updated = r.Count(TsStatus.Updated), skipped = r.Count(TsStatus.Skipped), failed = r.Count(TsStatus.Failed);
            string title;
            string brush;
            if (failed == 0 && !r.Cancelled)
            {
                title = "Transfer completed";
                brush = "Green";
            }
            else if (added + updated == 0)
            {
                title = r.Cancelled ? "Transfer cancelled" : "Transfer failed";
                brush = "Red";
            }
            else
            {
                title = r.Cancelled ? "Transfer cancelled part way" : "Transfer completed with failures";
                brush = "Orange";
            }

            var lines = new List<string>();
            foreach (TsTargetResult t in r.Targets)
            {
                lines.Add(t.Title);
                lines.Add("   Added " + t.Count(TsStatus.Added) + "    Updated " + t.Count(TsStatus.Updated) + "    Skipped " + t.Count(TsStatus.Skipped) +
                          "    Failed " + t.Count(TsStatus.Failed));
                AddSection(lines, "Failed", t.Lines.Where(l => l.Status == TsStatus.Failed).ToList(), 40);
                AddSection(lines, "Skipped", t.Lines.Where(l => l.Status == TsStatus.Skipped).ToList(), 15);
                AddSection(lines, "Done, with a note", t.Lines.Where(l => (l.Status == TsStatus.Added || l.Status == TsStatus.Updated) && l.Note.Length > 0).ToList(), 15);
                lines.Add("");
            }
            lines.Add("Took " + r.Seconds.ToString("0.0") + " s. Undo \"RevoBIM Transfer Single\" in a model takes its transfer back " +
                      "(a family reloaded over an existing one is its own undo step). Press OK to go back to the tool; the ticks are cleared.");
            TsDialogs.Alert(this, title, string.Join("\n", lines), brush);
        }

        private static void AddSection(List<string> lines, string heading, List<TsLine> items, int max)
        {
            if (items.Count == 0) return;
            lines.Add("   " + heading + ":");
            foreach (TsLine l in items.Take(max)) lines.Add("      " + l.Text());
            if (items.Count > max) lines.Add("      ... and " + (items.Count - max) + " more (see transfer_single.log)");
        }
    }
}
