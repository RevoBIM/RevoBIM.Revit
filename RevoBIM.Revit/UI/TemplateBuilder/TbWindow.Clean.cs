using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.ModelCleanup;
using RevoBIM.Tools.TemplateBuilder;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.TemplateBuilder
{
    /// <summary>
    /// The Clean up settings page, laid out and worded as Model Cleanup's Export Settings, and the three steps with the routine they
    /// run. Every tick here only sets the mode or the ticks of a category (TbClean), so this page and Item by item always agree.
    /// </summary>
    internal sealed partial class TbWindow
    {
        private sealed class PurgeRow : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler PropertyChanged;
            public TbCategory Category;
            public Action<TbCategory, bool> Set;
            public string Name { get { return Category.Name; } }
            public string Unused { get; set; }
            public string Used { get; set; }
            public bool? On { get { return TbClean.PurgeState(Category); } set { Set(Category, value == true); } }
            public void Changed() { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("On")); }
        }

        /// <summary>A view, a sheet, or a browser folder that stands for everything shown under it.</summary>
        private sealed class RetainRow : INotifyPropertyChanged
        {
            public event PropertyChangedEventHandler PropertyChanged;
            public List<KeyValuePair<TbCategory, TbItem>> Items;
            public Action<RetainRow, bool> Set;
            public string Path;
            public string Label { get; set; }
            public string Kind { get; set; }
            public string Note { get; set; }
            public string Arrow { get; set; }
            public Visibility ArrowShown { get; set; }
            public Thickness Indent { get; set; }
            public bool? On
            {
                get
                {
                    int kept = Items.Count(i => TbClean.Retained(i.Key, i.Value));
                    return kept == Items.Count ? true : kept == 0 ? false : (bool?)null;
                }
                set { Set(this, value == true); }
            }
            public void Changed() { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("On")); }
        }

        /// <summary>How each of the two retain lists was left.</summary>
        private sealed class RetainState
        {
            public HashSet<string> Folded = new HashSet<string>();
            public bool Only;
            public string Search = "";
        }

        private readonly RetainState viewState = new RetainState(), sheetState = new RetainState();
        private readonly Dictionary<TbCleanLine, CheckBox> cleanBoxes = new Dictionary<TbCleanLine, CheckBox>();
        private readonly HashSet<string> purgeLeftOut = new HashSet<string>();
        private List<PurgeRow> purgeRows = new List<PurgeRow>();
        private List<RetainRow> retainRows = new List<RetainRow>();
        private DispatcherTimer retainTimer;

        private bool OnSheets { get { return Find<RadioButton>("SheetTab").IsChecked == true; } }
        private RetainState State { get { return OnSheets ? sheetState : viewState; } }

        // ---------------------------------------------------------- filling and refreshing

        /// <summary>A set of settings or a fresh reading has just been put on the screen.</summary>
        private void FillClean()
        {
            Find<CheckBox>("AuditCheck").IsChecked = settings.Audit;
            Find<CheckBox>("CompactCheck").IsChecked = settings.Compact;
            Find<TextBox>("KeepWordsBox").Text = settings.KeepWords;
            Find<TextBox>("PassesBox").Text = settings.Passes.ToString();
            SetText("AlwaysText", string.Join("\n", project.AlwaysKept));
            FillPurge();
            FillRetain();
            ShowFields();
            RefreshClean();
        }

        /// <summary>After any change to a mode or a tick, wherever it was made. The rows stay, so nothing moves under the mouse.</summary>
        private void RefreshClean()
        {
            foreach (KeyValuePair<TbCleanLine, CheckBox> one in cleanBoxes)
            {
                List<TbCategory> held = TbClean.Of(project, one.Key);
                one.Value.IsChecked = TbClean.State(project, one.Key);
                one.Value.IsEnabled = held.Count > 0;
                one.Value.ToolTip = (one.Key.Tip.Length > 0 ? one.Key.Tip + ".\n" : "") + (held.Count == 0 ? "There are none in this project"
                    : held.Sum(c => c.Going).ToString("N0") + " of " + held.Sum(c => c.Items.Count).ToString("N0") + " go" + (one.Value.IsChecked == null ? ". Set in another way on the Item by item tab" : ""));
            }
            bool any = project.Categories.Any(c => TbClean.CanPurge(c) && c.Mode == TbMode.RemoveUnused);
            Find<CheckBox>("PurgeCheck").IsChecked = settings.Purge ? true : any ? (bool?)null : false;
            Find("PassesBox").IsEnabled = settings.Purge || any || project.Categories.Any(c => c.Mode == TbMode.RemoveUnused);

            foreach (PurgeRow row in purgeRows) row.Changed();
            foreach (RetainRow row in retainRows) row.Changed();
            ShowPurgeText();
            ShowRetainText();
            int going = project.Items.Count(i => i.Remove);
            SetText("ResultText", going.ToString("N0") + " go\n" + (project.Items.Count() - going).ToString("N0") + " stay");
        }

        private void ShowRight()
        {
            bool purge = Find<RadioButton>("PurgeTab").IsChecked == true, items = Find<RadioButton>("ItemTab").IsChecked == true, fields = Find<RadioButton>("FieldTab").IsChecked == true;
            Show("PurgePanel", purge);
            Show("ItemPanel", items);
            Show("FieldPanel", fields);
            Show("RetainPanel", !purge && !items && !fields);
            if (items) ShowCategories(null);
            if (!purge && !items && !fields) FillRetain();
        }

        // ---------------------------------------------------------- categories to purge

        private void FillPurge()
        {
            var list = Find<ListBox>("PurgeList");
            string key = (list.SelectedItem as PurgeRow)?.Category.Key, term = Find<TextBox>("PurgeSearch").Text;
            bool used = Find<CheckBox>("ShowUsedCheck").IsChecked == true;
            Show("UsedHead", used);
            purgeRows = project.Categories.Where(c => TbClean.CanPurge(c) && (used || c.Items.Any(i => !i.Used) || c.Mode != TbMode.KeepAll) && RevoChrome.MatchesText(c.Name, term))
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(c => new PurgeRow { Category = c, Set = SetPurge, Unused = c.Items.Count(i => !i.Used).ToString("N0"), Used = c.Items.Count(i => i.Used).ToString("N0") }).ToList();
            list.ItemsSource = purgeRows;
            list.SelectedItem = purgeRows.FirstOrDefault(r => r.Category.Key == key);
            FillElements();
            ShowPurgeText();
        }

        private void FillElements()
        {
            var row = Find<ListBox>("PurgeList").SelectedItem as PurgeRow;
            var table = Find<DataGrid>("ElementTable");
            if (row == null) { table.ItemsSource = null; return; }
            string term = Find<TextBox>("ElementSearch").Text;
            bool used = Find<CheckBox>("ShowUsedCheck").IsChecked == true;
            table.ItemsSource = row.Category.Items.Where(i => (used || !i.Used) && RevoChrome.MatchesText(i.Name + " " + i.Folder, term)).ToList();
            table.Columns[0].Visibility = row.Category.Mode == TbMode.RemoveUnused ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowPurgeText()
        {
            List<TbCategory> all = project.Categories.Where(TbClean.CanPurge).ToList(), purged = all.Where(c => c.Mode == TbMode.RemoveUnused).ToList();
            SetText("PurgeText", purged.Count == 0 ? "Nothing is purged. Tick categories here, or Purge unused elements for all of them."
                : purged.Sum(c => c.Going).ToString("N0") + " unused elements would be purged today; " + Count(all.Count - purged.Count, "categor", "y", "ies") + " left out. More become unused as other things go: the copy is scanned again before each pass.");
        }

        private static string Count(int count, string what, string one, string more) { return count.ToString("N0") + " " + what + (count == 1 ? one : more); }

        /// <summary>Everything that changes modes or ticks in one go: one new plan at the end of it, not one for each item.</summary>
        private void Together(Action change)
        {
            ticking = true;
            try { change(); }
            finally { ticking = false; }
            Decided();
        }

        private void SetPurge(TbCategory category, bool on)
        {
            Together(() => TbPlan.SetMode(category, on ? TbMode.RemoveUnused : TbMode.KeepAll));
            FillElements();
        }

        private void PurgeAll(bool on)
        {
            settings.Purge = on;
            Together(() =>
            {
                List<TbCategory> all = project.Categories.Where(TbClean.CanPurge).ToList();
                if (on)
                {
                    foreach (TbCategory category in all.Where(c => c.Mode == TbMode.KeepAll && !purgeLeftOut.Contains(c.Key))) TbPlan.SetMode(category, TbMode.RemoveUnused);
                    return;
                }
                // Remembered, so ticking it again brings back the same choice.
                purgeLeftOut.Clear();
                List<TbCategory> purged = all.Where(c => c.Mode == TbMode.RemoveUnused).ToList();
                purgeLeftOut.UnionWith(all.Except(purged).Select(c => c.Key));
                foreach (TbCategory category in purged) TbPlan.SetMode(category, TbMode.KeepAll);
            });
            FillElements();
        }

        // ---------------------------------------------------------- views and sheets to retain

        private void FillRetain()
        {
            bool sheets = OnSheets;
            RetainState state = State;
            var found = new Dictionary<string, KeyValuePair<TbCategory, TbItem>>();
            var items = new List<McuRetainItem>();
            foreach (TbCategory category in project.Categories.Where(c => sheets ? c.Key == "sheets" : TbClean.IsView(c.Key)))
                foreach (TbItem item in category.Items)
                {
                    found[item.Uid] = new KeyValuePair<TbCategory, TbItem>(category, item);
                    items.Add(new McuRetainItem { Key = item.Uid, Label = item.Name, Folders = item.Folder.Split(new[] { " / " }, StringSplitOptions.RemoveEmptyEntries).ToList() });
                }
            var retained = new HashSet<string>(found.Where(f => TbClean.Retained(f.Value.Key, f.Value.Value)).Select(f => f.Key));
            retainRows = McuCore.RetainRows(items, state.Search, retained, state.Folded, state.Only).Select(row => new RetainRow
            {
                Items = row.IsHeader ? row.Children.Select(c => found[c]).ToList() : new List<KeyValuePair<TbCategory, TbItem>> { found[row.Key] },
                Set = Retain, Path = row.Path, Label = row.IsHeader ? row.Label + "  (" + row.Count.ToString("N0") + ")" : row.Label,
                Kind = !row.IsHeader ? "" : row.Level == 0 ? "top" : "folder", Note = !row.IsHeader && found[row.Key].Value.IsNew ? "New" : "",
                Arrow = row.Collapsed ? "shut" : "", ArrowShown = row.IsHeader ? Visibility.Visible : Visibility.Collapsed, Indent = new Thickness(18 * row.Level + (row.IsHeader ? 0 : 22), 0, 0, 0),
            }).ToList();
            Find<ListBox>("RetainList").ItemsSource = retainRows;

            var search = Find<TextBox>("RetainSearch");
            if (search.Text != state.Search) search.Text = state.Search;
            SetText("RetainSearchHint", sheets ? "Search sheets and folders" : "Search views and folders");
            Find<Button>("RetainFoldButton").Content = state.Folded.Count > 0 ? "Expand all" : "Collapse all";
            var only = Find<Button>("RetainOnlyButton");
            only.Content = state.Only ? "Show all" : "Retained only";
            only.SetResourceReference(FrameworkElement.StyleProperty, state.Only ? "BtnOrange" : "BtnGhost");
            ShowRetainText();
        }

        private void ShowRetainText()
        {
            bool sheets = OnSheets;
            List<TbCategory> held = project.Categories.Where(c => sheets ? c.Key == "sheets" : TbClean.IsView(c.Key)).ToList();
            string off = string.Join(", ", held.Where(c => c.Mode == TbMode.KeepAll).Select(c => c.Name.ToLowerInvariant()));
            SetText("RetainHint", (sheets ? "Ticked sheets are kept when Delete sheets not retained is on." : "Ticked views are kept. Views placed on a sheet that stays are always kept.") + " Grouped as the project browser shows them now." +
                                  (off.Length > 0 ? " All kept for now, whatever is ticked: " + off + "." : ""));
            int all = held.Sum(c => c.Items.Count), going = held.Sum(c => c.Going);
            SetText("RetainText", held.Sum(c => c.Items.Count(i => TbClean.Retained(c, i))).ToString("N0") + " of " + all.ToString("N0") + (sheets ? " sheets" : " views") + " retained. " + going.ToString("N0") + " go, " + (all - going).ToString("N0") + " stay." +
                                  (State.Only ? " Showing retained only: anything you untick stays listed until you show all." : ""));
        }

        private void Retain(RetainRow row, bool on) { Together(() => TbClean.Retain(row.Items, on)); }

        /// <summary>Everything the search is showing, inside folded folders too.</summary>
        private void RetainShown(bool on)
        {
            RetainState state = State;
            var folded = new HashSet<string>(state.Folded);
            state.Folded.Clear();
            FillRetain();
            List<KeyValuePair<TbCategory, TbItem>> shown = retainRows.Where(r => r.Kind.Length == 0).SelectMany(r => r.Items).ToList();
            state.Folded = folded;
            Together(() => TbClean.Retain(shown, on));
            FillRetain();
        }

        // ---------------------------------------------------------- project information

        private void ShowFields()
        {
            Find<DataGrid>("FieldTable").ItemsSource = project.Parameters.Where(p => !p.ReadOnly && p.Name != settings.VersionParameter).Select(p =>
            {
                TbField field = settings.Fields.FirstOrDefault(f => f.Name == p.Name);
                if (field == null) settings.Fields.Add(field = new TbField { Name = p.Name });
                return new FieldRow { Field = field, Now = p.Value, Changed = Changed };
            }).ToList();
        }

        // ---------------------------------------------------------- the three steps

        /// <summary>The version the last test build passed for, until something it was built from changes.</summary>
        private string tested = "";

        private void Paint(string step, string number, string colour, string badge)
        {
            var button = Find<Button>(step + "Button");
            button.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, colour + "WashBrush");
            button.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, colour + "Brush");
            Find<Border>(step + "Number").SetResourceReference(Border.BackgroundProperty, colour + "Brush");
            SetText(step + "NumberText", number);
            var text = Find<TextBlock>(step + "Badge");
            text.Text = badge;
            text.SetResourceReference(TextBlock.ForegroundProperty, colour + "Brush");
        }

        private void PaintSteps()
        {
            bool unsaved = project.Path.Length == 0 && !project.Cloud, stale = project.Modified || unsaved;
            SetText("SyncTitle", project.Workshared ? "Sync Main File" : "Save Main File");
            Paint("Sync", stale ? "1" : "\u2713", stale ? "Orange" : "Green", unsaved ? "Never saved: save it in Revit first" : stale ? "Has changes that are not saved" : "Up to date when it was last read");
            string wrong = Wrong(), next = NextVersion(), years = string.Join(", ", Ticked().Select(y => y.Year));
            bool passed = wrong.Length == 0 && tested.Length > 0 && tested == next;
            Paint("Test", passed ? "\u2713" : "2", passed ? "Green" : wrong.Length > 0 ? "Orange" : "Blue", passed ? "Passed for " + next : wrong.Length > 0 ? wrong : "Ready: " + next + " for " + years);
            Paint("Build", "3", wrong.Length > 0 ? "Orange" : "Blue", wrong.Length > 0 ? wrong : passed ? "Ready: the test build passed" : "Ready. Try a test build first");
        }

        /// <summary>Asks Revit for the project again and keeps what is on the screen.</summary>
        private void Reread(string name, string text, Func<UIApplication, object> work, string done)
        {
            settings = Captured(settings.Name, false);
            Ask(name, text, work, result =>
            {
                Take((TbMain.Reading)result);
                TbPlan.Apply(project, settings);
                Fill2();
                SetStatus(done, "Green");
            });
        }

        // ---------------------------------------------------------- the routine, before and during a run

        private sealed class Step
        {
            public string Title = "", Detail = "", State = TbYearRun.Waiting;
        }

        private List<Step> Steps(TbRun job)
        {
            string next = job == null ? NextVersion() : job.Job.NewVersion;
            List<TbYearRun> all = job != null ? job.Years : Ticked().Select(y => new TbYearRun { Year = y.Year, Name = NameOf(y.Year) }).ToList();
            var steps = new List<Step>();
            bool running = job != null && job.Running;
            steps.Add(new Step { Title = "Copy the main file", Detail = job != null && !job.Copied && !running && job.Error.Length > 0 ? job.Error : "The saved file is copied to a working folder. The open file is not touched.", State = job == null ? TbYearRun.Waiting : job.Copied ? TbYearRun.Passed : running ? TbYearRun.Working : TbYearRun.Failed });
            for (int i = 0; i < all.Count; i++)
            {
                TbYearRun year = all[i];
                string plan = i == 0 ? "Opens the copy, detaches it, cleans it up, writes version " + next + ", saves " + year.Name + ", checks it and closes."
                                     : "Opens the " + all[0].Year + " template, which upgrades it, saves " + year.Name + ", checks it and closes.";
                string prefix = "Revit " + year.Year + ": ";
                steps.Add(new Step
                {
                    Title = "Revit " + year.Year + (i == 0 ? ": clean up and save the template" : ": upgrade and save the template"), State = year.State,
                    Detail = year.State == TbYearRun.Working && job != null && job.Stage.StartsWith(prefix, StringComparison.Ordinal) ? job.Stage.Substring(prefix.Length)
                        : year.State == TbYearRun.Passed ? year.Name + ", in " + TbRun.Spell(year.Took) : year.State == TbYearRun.Failed ? year.Error : plan,
                });
            }
            if (job != null && job.Publish == null)
            {
                steps.Add(new Step { Title = "Publish nothing", Detail = "This is a test build." });
                return steps;
            }
            bool published = job != null && job.Published != null;
            steps.Add(new Step
            {
                Title = "Replace the masters" + (job == null ? " (step 3 only)" : ""), Detail = "Only once every year has passed. The old set is put back if anything goes wrong.",
                State = published ? TbYearRun.Passed : job != null && job.Publishing ? TbYearRun.Working : job != null && !running && job.Built ? TbYearRun.Failed : TbYearRun.Waiting,
            });
            steps.Add(new Step { Title = "Write the version to the main file" + (job == null ? " (step 3 only)" : ""), State = versionWritten && job != null ? TbYearRun.Passed : published ? TbYearRun.Working : TbYearRun.Waiting });
            return steps;
        }

        private readonly Dictionary<string, string> drawn = new Dictionary<string, string>();

        private void DrawSteps(string panel, List<Step> steps)
        {
            string key = string.Join("|", steps.Select(s => s.Title + s.Detail + s.State)), before;
            if (drawn.TryGetValue(panel, out before) && before == key) return;
            drawn[panel] = key;
            var list = Find<StackPanel>(panel);
            list.Children.Clear();
            for (int i = 0; i < steps.Count; i++)
            {
                Step step = steps[i];
                string colour = step.State == TbYearRun.Passed ? "Green" : step.State == TbYearRun.Failed ? "Red" : step.State == TbYearRun.Working ? "Blue" : "Edge";
                var number = new TextBlock { Text = step.State == TbYearRun.Passed ? "\u2713" : step.State == TbYearRun.Failed ? "\u2715" : (i + 1).ToString(), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                number.SetResourceReference(TextBlock.ForegroundProperty, colour == "Edge" ? "TextBrush" : "OnAccentBrush");
                var disc = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0), Child = number };
                disc.SetResourceReference(Border.BackgroundProperty, colour + "Brush");
                var words = new StackPanel();
                Line(words, step.Title).FontWeight = FontWeights.SemiBold;
                if (step.Detail.Length > 0) Line(words, step.Detail, step.State == TbYearRun.Failed ? "Red" : step.State == TbYearRun.Working ? "Blue" : "Muted").Margin = new Thickness(0);
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 5) };
                DockPanel.SetDock(disc, Dock.Left);
                row.Children.Add(disc);
                row.Children.Add(words);
                list.Children.Add(row);
            }
        }

        // ---------------------------------------------------------- wiring

        private void WireClean()
        {
            foreach (string box in new[] { "PurgeSearch", "ElementSearch", "RetainSearch", "ItemSearch" })
            {
                string name = box;
                Find<TextBox>(name).TextChanged += (s, a) => Show(name + "Hint", Find<TextBox>(name).Text.Length == 0);
            }
            foreach (TbCleanLine one in TbClean.Lines)
            {
                TbCleanLine line = one;
                var box = new CheckBox { Content = line.Text, Margin = new Thickness(0, 4, 0, 4) };
                box.SetResourceReference(FrameworkElement.StyleProperty, "TriCheck");
                ToolTipService.SetShowOnDisabled(box, true);
                box.Click += (s, a) => Guard("clean up tick", () => Together(() => TbClean.Set(project, line, box.IsChecked == true)));
                cleanBoxes.Add(line, box);
                Find<StackPanel>("CleanList").Children.Add(box);
            }
            foreach (string tab in new[] { "PurgeTab", "ViewTab", "SheetTab", "ItemTab", "FieldTab" }) Find<RadioButton>(tab).Checked += (s, a) => Guard("tab", ShowRight);

            Find<CheckBox>("AuditCheck").Click += (s, a) => { settings.Audit = Find<CheckBox>("AuditCheck").IsChecked == true; Changed(); };
            Find<CheckBox>("CompactCheck").Click += (s, a) => { settings.Compact = Find<CheckBox>("CompactCheck").IsChecked == true; Changed(); };
            Text("KeepWordsBox", text =>
            {
                settings.KeepWords = text;
                project.KeepWords = McuCore.SplitWords(text);
                Decided();
            });
            Text("PassesBox", text =>
            {
                int passes;
                if (int.TryParse(text, out passes) && passes >= 1 && passes <= 10) settings.Passes = passes;
                else SetStatus("Purge passes takes a number from 1 to 10", "Orange");
            });
            Find<CheckBox>("PurgeCheck").Click += (s, a) => Guard("purge", () => PurgeAll(Find<CheckBox>("PurgeCheck").IsChecked == true));
            On("SeeButton", () => Find<RadioButton>("PreviewTab").IsChecked = true);

            On("RescanButton", () => Reread("rescan", "Reading the main file again", app => main.Read(false), "The main file was read again"));
            On("PurgeAllButton", () => { Together(() => { foreach (PurgeRow row in purgeRows) TbPlan.SetMode(row.Category, TbMode.RemoveUnused); }); FillElements(); });
            On("PurgeNoneButton", () => { Together(() => { foreach (PurgeRow row in purgeRows) TbPlan.SetMode(row.Category, TbMode.KeepAll); }); FillElements(); });
            Find<TextBox>("PurgeSearch").TextChanged += (s, a) => Guard("search", FillPurge);
            Find<TextBox>("ElementSearch").TextChanged += (s, a) => Guard("search", FillElements);
            Find<CheckBox>("ShowUsedCheck").Click += (s, a) => Guard("show used", FillPurge);
            Find<ListBox>("PurgeList").SelectionChanged += (s, a) => Guard("category", FillElements);

            retainTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            retainTimer.Tick += (s, a) => Guard("search", () => { retainTimer.Stop(); FillRetain(); });
            Find<TextBox>("RetainSearch").TextChanged += (s, a) =>
            {
                string text = Find<TextBox>("RetainSearch").Text;
                if (State.Search == text) return;
                State.Search = text;
                retainTimer.Stop();
                retainTimer.Start();
            };
            On("RetainAllButton", () => RetainShown(true));
            On("RetainNoneButton", () => RetainShown(false));
            On("RetainOnlyButton", () => { State.Only = !State.Only; FillRetain(); });
            On("RetainFoldButton", () =>
            {
                RetainState state = State;
                if (state.Folded.Count > 0) state.Folded.Clear();
                else state.Folded.UnionWith(retainRows.Where(r => r.Kind == "top").Select(r => r.Path));
                FillRetain();
            });
            // Only the folder arrows are buttons that carry a row; a tick box is not a Button.
            Find<ListBox>("RetainList").AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, a) => Guard("folder", () =>
            {
                var row = (a.OriginalSource as Button)?.DataContext as RetainRow;
                if (row == null) return;
                if (!State.Folded.Add(row.Path)) State.Folded.Remove(row.Path);
                FillRetain();
            })));
            On("SyncButton", () => Reread("sync", project.Workshared ? "Synchronising the main file" : "Saving the main file", app => { main.Sync(app); return main.Read(false); }, project.Workshared ? "Synchronised" : "Saved"));
        }
    }
}
