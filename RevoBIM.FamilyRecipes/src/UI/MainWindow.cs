using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.FamilyRecipes.Core;

namespace RevoBIM.FamilyRecipes.UI
{
    /// <summary>One line in the master list.</summary>
    public sealed class JobRow : INotifyPropertyChanged
    {
        public FamilyJob Job { get; private set; }
        readonly JobStore _store; bool _ticked;
        public event PropertyChangedEventHandler PropertyChanged;
        public event Action TickChanged;

        public JobRow(JobStore store, FamilyJob job) { _store = store; Job = job; _ticked = job.Status == JobStatus.Ready || job.Status == JobStatus.Failed; LoadImages().Fire("row images"); }

        public string Name { get { return Job.Name.Length == 0 ? "Unnamed" : Job.Name; } }
        public string Description { get { return Job.Description.Trim().Length == 0 ? "No description" : Job.Description.Trim().Replace("\r", "").Replace("\n", " "); } }
        public string Discipline { get { return Job.Discipline.Length == 0 ? "No category yet" : Job.Discipline; } }
        public string Category { get { return Job.Category; } }
        public Geometry Icon { get { var d = Disciplines.Find(Job.Discipline); return d == null ? null : Geometry.Parse(d.Icon); } }
        public Geometry CategoryIcon { get { return CategoryIcons.Shape(Job.Category); } }
        public Brush TradeBrush { get { var d = Disciplines.Find(Job.Discipline); return (Brush)Application.Current.Resources[EditorView.TradeKey(d == null ? "" : d.Trade)]; } }
        public ImageSource BasisImage { get; private set; }
        public ImageSource SymbolImage { get; private set; }
        public string BasisNone { get { return Job.Basis.Count == 0 ? "None" : ""; } }
        public string SymbolNone { get { return Job.Symbols.Count == 0 ? "None" : ""; } }
        public string BasisText { get { return Files(Job.Basis); } }
        public string SymbolText { get { return Files(Job.Symbols); } }
        static string Files(List<Attachment> list) { return list.Count == 0 ? "Nothing attached" : string.Join("\n", list.Select(a => a.Original)); }
        public string Message { get { return Job.Message; } }
        public bool Idle { get { return Job.Status != JobStatus.Reading; } }
        public bool CanTick { get { return Idle; } }
        public Visibility RecipeVisible { get { return Idle && File.Exists(_store.RecipePath(Job)) ? Visibility.Visible : Visibility.Collapsed; } }
        public string StatusText
        {
            get
            {
                switch (Job.Status)
                {
                    case JobStatus.Reading: return "Claude is reading";
                    case JobStatus.Review: return "Recipe to check";
                    case JobStatus.Approved: return "Approved";
                    case JobStatus.Failed: return "Did not work";
                    case JobStatus.Built: return "Built";
                    default: return "Ready";
                }
            }
        }
        public Brush StatusBrush
        {
            get
            {
                var key = Job.Status == JobStatus.Failed ? "RedFill" : Job.Status == JobStatus.Review ? "OrangeFill" : Job.Status == JobStatus.Reading ? "BlueFill" : Job.Status == JobStatus.Ready ? "TextFill" : "GreenFill";
                return (Brush)Application.Current.Resources[key];
            }
        }
        public bool Ticked { get { return _ticked; } set { if (_ticked == value) return; _ticked = value; Raise("Ticked"); if (TickChanged != null) TickChanged(); } }

        void Raise(string name) { if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(name)); }
        public void Refresh() { Raise(""); }

        async Task LoadImages()
        {
            BasisImage = await First(Slot.Basis); SymbolImage = await First(Slot.Symbols);
            Refresh();
        }
        async Task<ImageSource> First(Slot slot)
        {
            var a = JobStore.ListOf(Job, slot).FirstOrDefault(); if (a == null) return null;
            var path = _store.PathOf(Job, slot, a);
            try { return await Task.Run(() => Previews.Render(path, 0, 200)); } catch (Exception ex) { Log.Error("row image", ex); return null; }
        }
    }

    public sealed class MainWindow
    {
        public Window Window { get; private set; }
        public ObservableCollection<JobRow> Rows { get; private set; }
        public EditorView Editor { get; private set; }
        public RecipeView RecipePage { get; private set; }

        readonly Settings _settings; readonly JobStore _store; readonly IRecipeProvider _provider; readonly Chrome _chrome;
        readonly Grid _listPage, _workPage; readonly TextBlock _status, _title; readonly StackPanel _footer; readonly FrameworkElement _empty, _heads; readonly ListBox _list; readonly CheckBox _all;
        readonly Button _build; readonly ComboBox _version; bool _settingAll;
        FamilyJob _editing; JobRow _recipeRow; CancellationTokenSource _run;

        public MainWindow(Settings settings, JobStore store, IRecipeProvider provider)
        {
            _settings = settings; _store = store; _provider = provider;
            Window = Ui.Load<Window>("MainWindow.xaml");
            _chrome = new Chrome(Window, Window.Get<Border>("Header"), Window.Get<StackPanel>("HeaderRight"), settings, true);
            Window.Get<Image>("Logo").Source = Window.Get<Image>("EmptyLogo").Source = Ui.Logo();
            _listPage = Window.Get<Grid>("ListPage"); _workPage = Window.Get<Grid>("WorkPage"); _status = Window.Get<TextBlock>("StatusText"); _title = Window.Get<TextBlock>("ListTitle");
            _footer = Window.Get<StackPanel>("FooterRight"); _empty = Window.Get<FrameworkElement>("EmptyState"); _heads = Window.Get<FrameworkElement>("ColumnHeads"); _list = Window.Get<ListBox>("JobList"); _all = Window.Get<CheckBox>("AllBox");
            _build = Ui.Button("Build families", "PrimaryStyle", (s, e) => { if (_run == null) BuildAsync().Fire("build"); else StopBuild(); }); _build.Height = 38; _build.Padding = new Thickness(24, 0, 24, 0); _build.FontSize = 14;
            _version = new ComboBox { Width = 88, ToolTip = "Families open in this Revit version and newer, never older" };
            foreach (var v in new[] { "2023", "2024", "2025", "2026", "2027" }) _version.Items.Add(v);
            _version.SelectedItem = settings["revit_version"]; if (_version.SelectedItem == null) _version.SelectedIndex = 0;
            _version.SelectionChanged += (s, e) => { settings["revit_version"] = (string)_version.SelectedItem; settings.Save(); };

            Rows = new ObservableCollection<JobRow>();
            foreach (var job in store.Load()) AddRow(job);
            _list.ItemsSource = Rows; _view = System.Windows.Data.CollectionViewSource.GetDefaultView(Rows);
            _nameFilter = Window.Get<TextBox>("NameFilter"); _categoryFilter = Window.Get<ComboBox>("CategoryFilter"); _clear = Window.Get<Button>("ClearFilter"); _categoryFilter.ItemTemplate = CategoryIcons.Items(Every);
            _view.Filter = o => Shown((JobRow)o);
            _nameFilter.TextChanged += (s, e) => Update(); _categoryFilter.SelectionChanged += (s, e) => { if (!_filling) Update(); };
            _nameFilter.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape && _nameFilter.Text.Length > 0) { _nameFilter.Text = ""; e.Handled = true; } };
            _clear.Click += (s, e) => { _nameFilter.Text = ""; _categoryFilter.SelectedIndex = 0; };
            _list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(RowButton));
            _list.MouseDoubleClick += (s, e) =>
            {
                var el = e.OriginalSource as FrameworkElement; var row = el == null ? null : el.DataContext as JobRow;
                if (row != null && row.Idle && !(e.OriginalSource is ButtonBase)) OpenEditor(row.Job);
            };
            _all.Click += (s, e) => { _settingAll = true; foreach (var r in Rows) if (r.CanTick && Shown(r)) r.Ticked = _all.IsChecked == true; _settingAll = false; Update(); };
            Window.Get<Button>("AddButton").Click += (s, e) => OpenEditor(null);
            Window.Get<Button>("EmptyAdd").Click += (s, e) => OpenEditor(null);
            Window.Get<Button>("ImportButton").Click += (s, e) =>
            {
                var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Import family requests", Filter = "Family requests|*" + JobStore.RequestExtension };
                if (d.ShowDialog(Window) == true) Import(d.FileNames);
            };
            _listPage.DragOver += (s, e) => { e.Effects = Requests(e.Data).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            _listPage.Drop += (s, e) => Import(Requests(e.Data));
            Theme.Changed += RefreshRows;
            Window.Closing += Closing;
            Window.Closed += (s, e) => Theme.Changed -= RefreshRows;
            Window.PreviewKeyDown += (s, e) =>
            {
                if (_chrome.Parked) return;
                if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control && _workPage.Visibility != Visibility.Visible) { OpenEditor(null); e.Handled = true; }
                else if (e.Key == Key.Escape && _workPage.Visibility == Visibility.Visible) { if (Editor != null) CancelEditor(); else CloseRecipe(); e.Handled = true; }
            };
            ShowList(null);
        }

        void RefreshRows() { foreach (var r in Rows) r.Refresh(); }
        static string[] Requests(IDataObject d)
        {
            var files = d.GetDataPresent(DataFormats.FileDrop) ? d.GetData(DataFormats.FileDrop) as string[] : null;
            return (files ?? new string[0]).Where(f => f.EndsWith(JobStore.RequestExtension, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        JobRow AddRow(FamilyJob job)
        {
            var row = new JobRow(_store, job);
            row.TickChanged += () => { if (!_settingAll) Update(); };
            Rows.Add(row);
            return row;
        }

        // ---- the list page ----

        void ShowList(string status)
        {
            Editor = null; RecipePage = null; _editing = null; _recipeRow = null;
            _workPage.Children.Clear(); _workPage.Visibility = Visibility.Collapsed; _listPage.Visibility = Visibility.Visible;
            _footer.Children.Clear();
            _status.SetResourceReference(TextBlock.ForegroundProperty, "MutedFill");
            var label = Ui.Text("Build in Revit", "MutedFill", 12.5); label.Margin = new Thickness(0, 0, 8, 0);
            _version.Margin = new Thickness(0, 0, 16, 0);
            _footer.Children.Add(label); _footer.Children.Add(_version); _footer.Children.Add(_build);
            Update();
            if (status != null) _status.Text = status;
        }

        // ---- filter ----

        readonly ICollectionView _view; readonly TextBox _nameFilter; readonly ComboBox _categoryFilter; readonly Button _clear; bool _filling;
        const string Every = "All categories", Unset = "No category yet";

        /// <summary>Every word typed must be in the name, in any order.</summary>
        bool Shown(JobRow r)
        {
            var pick = _categoryFilter.SelectedItem as string;
            if (pick != null && pick != Every && pick != (r.Category.Length == 0 ? Unset : r.Category)) return false;
            return _nameFilter.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(w => r.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        void FillFilter()
        {
            var want = new List<string> { Every }; want.AddRange(Rows.Select(r => r.Category.Length == 0 ? Unset : r.Category).Distinct().OrderBy(c => c));
            if (want.SequenceEqual(_categoryFilter.Items.Cast<string>())) return;
            var was = _categoryFilter.SelectedItem as string; _filling = true; _categoryFilter.Items.Clear(); foreach (var w in want) _categoryFilter.Items.Add(w);
            _categoryFilter.SelectedItem = want.Contains(was) ? was : Every; _filling = false;
        }

        List<JobRow> Chosen() { return Rows.Where(r => r.Ticked && r.Idle).ToList(); }

        void Update()
        {
            FillFilter(); _view.Refresh();
            var shown = Rows.Where(Shown).ToList(); var filtered = shown.Count < Rows.Count;
            Window.Get<FrameworkElement>("FilterBar").Visibility = Rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            Window.Get<FrameworkElement>("NoMatch").Visibility = Rows.Count > 0 && shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _clear.IsEnabled = _nameFilter.Text.Length > 0 || _categoryFilter.SelectedIndex > 0;
            _empty.Visibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _heads.Visibility = _list.Visibility = Rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            _title.Text = Rows.Count == 0 ? "Families to build" : filtered ? "Families to build (" + shown.Count + " of " + Rows.Count + ")" : "Families to build (" + Rows.Count + ")";
            var n = Chosen().Count; var can = shown.Count(r => r.CanTick); var on = shown.Count(r => r.CanTick && r.Ticked);
            _all.IsChecked = can > 0 && on == can ? true : on == 0 ? false : (bool?)null;
            if (_run != null) return;
            _build.Content = n == 0 ? "Build families" : n == 1 ? "Build 1 family" : "Build " + n + " families";
            _build.IsEnabled = n > 0;
            var review = Rows.Count(r => r.Job.Status == JobStatus.Review); var done = Rows.Count(r => r.Job.Status == JobStatus.Approved);
            var parts = new List<string>(); var hidden = Rows.Count(r => r.Ticked && r.Idle && !Shown(r));
            // Build takes every ticked family, so say when the filter is hiding some of them.
            if (hidden > 0) parts.Add(hidden + (hidden == 1 ? " ticked family is" : " ticked families are") + " hidden by the filter and will still be built");
            if (review > 0) parts.Add(review + (review == 1 ? " recipe" : " recipes") + " to check");
            if (done > 0) parts.Add(done + " approved, waiting for the Revit builder");
            _status.Text = string.Join("   ", parts);
        }

        void RowButton(object sender, RoutedEventArgs e)
        {
            var b = e.OriginalSource as Button; var row = b == null ? null : b.DataContext as JobRow; if (row == null) return;
            e.Handled = true;
            switch ((string)b.Tag)
            {
                case "edit": OpenEditor(row.Job); break;
                case "recipe": OpenRecipe(row); break;
                case "copy":
                    var copy = _store.Duplicate(row.Job); copy.Name = FreeName(row.Job.Name); copy.Order = NextOrder(); _store.Save(copy);
                    AddRow(copy); Update(); break;
                case "remove":
                    if (Prompt.Show(Window, _settings, "Remove family", "Remove " + row.Name + " and its attached files from the list? Your original files are not touched.", "Keep it", "Remove") != 1) return;
                    _store.Delete(row.Job); Rows.Remove(row); Update(); break;
            }
        }

        double NextOrder() { return Rows.Count == 0 ? 1 : Rows.Max(r => r.Job.Order) + 1; }
        string FreeName(string name)
        {
            for (var i = 2; ; i++) { var n = name + " " + i; if (!Rows.Any(r => string.Equals(r.Job.Name, n, StringComparison.OrdinalIgnoreCase))) return n; }
        }

        public void Import(string[] files)
        {
            string trouble = null; var count = 0;
            foreach (var f in files)
                try
                {
                    var job = _store.Import(f);
                    if (Rows.Any(r => string.Equals(r.Job.Name, job.Name, StringComparison.OrdinalIgnoreCase))) job.Name = FreeName(job.Name);
                    job.Order = NextOrder(); job.Message = job.RequestedBy.Length > 0 ? "Requested by " + job.RequestedBy : "Imported request";
                    var need = Rules.RequestMissing(job); if (need.Count > 0) job.Message += ". Missing: " + string.Join(", ", need);
                    _store.Save(job);
                    var row = AddRow(job); row.Ticked = Rules.Problem(job, new FamilyJob[0]) == null; count++;
                }
                catch (Exception ex) { Log.Error("import " + f, ex); trouble = Path.GetFileName(f) + ": " + ex.Message; }
            Update();
            if (count > 0) _status.Text = count == 1 ? "Request added." : count + " requests added.";
            if (trouble != null) Prompt.Show(Window, _settings, "Request not imported", trouble, "OK");
        }

        // ---- adding and editing ----

        void ShowWork(UIElement page) { _workPage.Children.Clear(); _workPage.Children.Add(page); _workPage.Visibility = Visibility.Visible; _listPage.Visibility = Visibility.Collapsed; _footer.Children.Clear(); _status.Text = ""; }

        /// <summary>Null starts a new family. An existing one is edited as a copy, so Cancel changes nothing.</summary>
        public void OpenEditor(FamilyJob job)
        {
            _editing = job;
            Editor = new EditorView(_store, job == null ? new FamilyJob() : job.Copy(), _settings);
            Editor.Edited += () => { _status.Text = ""; _status.SetResourceReference(TextBlock.ForegroundProperty, "MutedFill"); };
            Editor.Said += t => _status.Text = t;
            ShowWork(Editor.Root);
            var cancel = Ui.Button("Cancel", "ButtonStyle", (s, e) => CancelEditor()); cancel.Height = 38; cancel.Margin = new Thickness(0, 0, 8, 0);
            _footer.Children.Add(cancel);
            if (job == null)
            {
                var another = Ui.Button("Add and start another", "ButtonStyle", (s, e) => { if (CommitEditor()) OpenEditor(null); }); another.Height = 38; another.Margin = new Thickness(0, 0, 8, 0);
                _footer.Children.Add(another);
            }
            var ok = Ui.Button(job == null ? "Add family" : "Save changes", "PrimaryStyle", (s, e) => CommitEditor()); ok.Height = 38; ok.Padding = new Thickness(24, 0, 24, 0);
            _footer.Children.Add(ok);
        }

        void CancelEditor()
        {
            if (Editor.Dirty && Prompt.Show(Window, _settings, "Discard changes", _editing == null ? "Discard this family?" : "Discard the changes to " + _editing.Name + "?", "Keep editing", "Discard") != 1) return;
            DropDraft(); ShowList(null);
        }

        void DropDraft() { if (_editing == null) _store.Delete(Editor.Job); else _store.Tidy(_editing); }

        public bool CommitEditor()
        {
            var job = Editor.Job;
            var problem = Rules.Problem(job, Rows.Select(r => r.Job));
            if (problem != null) { _status.Text = problem; _status.SetResourceReference(TextBlock.ForegroundProperty, "OrangeFill"); if (problem.Contains("name")) Editor.FocusName(); return false; }
            _status.SetResourceReference(TextBlock.ForegroundProperty, "MutedFill");
            try
            {
                if (_editing == null) { job.Order = NextOrder(); _store.Save(job); _store.Tidy(job); AddRow(job); }
                else
                {
                    if (Editor.Dirty)
                    {
                        // The old recipe described the old files. Keep it for reference but do not build from it.
                        var recipe = _store.RecipePath(job);
                        if (File.Exists(recipe)) File.Move(recipe, Path.Combine(_store.Folder(job), "recipe.previous.json"), true);
                        job.Status = JobStatus.Ready; job.Message = File.Exists(Path.Combine(_store.Folder(job), "recipe.previous.json")) ? "Changed since the last recipe" : "";
                    }
                    _store.Save(job); _store.Tidy(job);
                    var at = Rows.IndexOf(Rows.First(r => r.Job.Id == job.Id));
                    AddRow(job); Rows.Move(Rows.Count - 1, at); Rows.RemoveAt(at + 1);
                }
            }
            catch (Exception ex) { Log.Error("save family", ex); Prompt.Show(Window, _settings, "Family not saved", ex.Message, "OK"); return false; }
            ShowList(_editing == null ? job.Name + " added." : job.Name + " saved.");
            return true;
        }

        // ---- the recipe page ----

        public void OpenRecipe(JobRow row)
        {
            RecipeView page;
            try { page = new RecipeView(_store, row.Job); }
            catch (Exception ex) { Log.Error("recipe", ex); Prompt.Show(Window, _settings, "Recipe cannot be opened", ex.Message, "OK"); return; }
            RecipePage = page; _recipeRow = row;
            ShowWork(page.Root);
            var back = Ui.Button("Back", "ButtonStyle", (s, e) => CloseRecipe()); back.Height = 38; back.Margin = new Thickness(0, 0, 8, 0);
            var approve = Ui.Button("Approve recipe", "PrimaryStyle", (s, e) => ApproveRecipe()); approve.Height = 38; approve.Padding = new Thickness(24, 0, 24, 0);
            _footer.Children.Add(back); _footer.Children.Add(approve);
            Action check = () => { approve.IsEnabled = page.Problems.Count == 0; _status.Text = page.Problems.Count == 0 ? "Everything has a value. Check it against the sheet, then approve." : page.Problems.Count + (page.Problems.Count == 1 ? " thing" : " things") + " to sort out before approving."; };
            page.Changed += check; check();
        }

        void SaveRecipe(JobStatus status)
        {
            // Take focus off the box being typed in, so its value is kept.
            Keyboard.ClearFocus();
            RecipePage.Recipe.Save(_store.RecipePath(_recipeRow.Job));
            if (status == JobStatus.Approved && RecipePage.Problems.Count > 0) status = JobStatus.Review;
            _recipeRow.Job.Status = status;
            _recipeRow.Job.Message = status == JobStatus.Approved ? "Waiting for the Revit builder" : RecipeMessage(RecipePage.Recipe);
            _store.Save(_recipeRow.Job); _recipeRow.Refresh();
        }
        static string RecipeMessage(Recipe r) { var n = r.Problems().Count; return n == 0 ? "No open questions" : n + (n == 1 ? " thing" : " things") + " to sort out"; }
        public void CloseRecipe() { Keyboard.ClearFocus(); SaveRecipe(_recipeRow.Job.Status == JobStatus.Approved && RecipePage.Problems.Count == 0 ? JobStatus.Approved : JobStatus.Review); ShowList(null); }
        public void ApproveRecipe() { SaveRecipe(JobStatus.Approved); ShowList(null); }

        // ---- the build ----

        void StopBuild() { _build.IsEnabled = false; _build.Content = "Stopping"; _run.Cancel(); }

        public async Task BuildAsync()
        {
            var rows = Chosen(); if (rows.Count == 0) return;
            var incomplete = rows.Select(r => new { r, p = Rules.Problem(r.Job, Rows.Select(x => x.Job)) }).FirstOrDefault(x => x.p != null);
            if (incomplete != null) { Prompt.Show(Window, _settings, "Finish this family first", incomplete.r.Name + ": " + incomplete.p, "OK"); return; }
            if (_provider is ClaudeReader && ClaudeReader.Find(_settings) == null)
            {
                Prompt.Show(Window, _settings, "Claude Code is not installed", "This tool uses the Claude Code signed in on this PC to read the files. Install it, run claude once in a terminal to sign in, then try again.\n\nIf it is installed somewhere unusual, set claude_path in " + Path.Combine(AppInfo.Home, "revit_family_recipes.txt") + ".", "OK");
                return;
            }
            var again = rows.Count(r => r.Job.Status == JobStatus.Approved || r.Job.Status == JobStatus.Review);
            if (Prompt.Show(Window, _settings, rows.Count == 1 ? "Build 1 family" : "Build " + rows.Count + " families",
                "Claude reads each family's files and writes a recipe for you to check. The files are sent to Claude under your own account.\n\nThis version stops at the recipe. Building the .rfa in Revit is the next stage." +
                (again > 0 ? "\n\n" + again + " of these already " + (again == 1 ? "has a recipe, which" : "have recipes, which") + " will be replaced, along with any changes you made to " + (again == 1 ? "it." : "them.") : ""), "Cancel", "Start") != 1) return;

            _run = new CancellationTokenSource(); _build.Content = "Stop"; var finished = 0; var failed = 0;
            Action say = () => _status.Text = "Reading families: " + finished + " of " + rows.Count + " done" + (failed > 0 ? ", " + failed + " did not work" : "");
            say();
            var gate = new SemaphoreSlim(_settings.Int("parallel_reads", 2, 1, 6));
            var before = rows.ToDictionary(r => r, r => Tuple.Create(r.Job.Status, r.Job.Message));
            try
            {
                await Task.WhenAll(rows.Select(async row =>
                {
                    try { await gate.WaitAsync(_run.Token); } catch (OperationCanceledException) { return; }
                    try
                    {
                        Set(row, JobStatus.Reading, "");
                        var result = await _provider.ReadAsync(row.Job, _run.Token);
                        row.Job.CostUsd = result.CostUsd; row.Ticked = false;
                        Set(row, JobStatus.Review, RecipeMessage(result.Recipe));
                        Log.Write("read " + row.Name + (result.CostUsd.HasValue ? ", cost estimate $" + result.CostUsd.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : ""));
                    }
                    catch (OperationCanceledException) { Set(row, before[row].Item1, before[row].Item2); }
                    catch (Exception ex) { failed++; Log.Error("read " + row.Name, ex); Set(row, JobStatus.Failed, ex.Message); }
                    finally { finished++; gate.Release(); if (!_run.IsCancellationRequested) say(); }
                }));
            }
            finally
            {
                var stopped = _run.IsCancellationRequested; _run.Dispose(); _run = null;
                Update();
                if (stopped) _status.Text = "Stopped.";
                else if (failed > 0) _status.Text = failed + (failed == 1 ? " family" : " families") + " did not work. The reason is in the Status column.";
            }
        }

        void Set(JobRow row, JobStatus status, string message) { row.Job.Status = status; row.Job.Message = message; try { _store.Save(row.Job); } catch (Exception ex) { Log.Error("save status", ex); } row.Refresh(); }

        void Closing(object sender, CancelEventArgs e)
        {
            if (Editor != null && Editor.Dirty && Prompt.Show(Window, _settings, "Close", "The family you are editing has not been added. Close and lose it?", "Keep editing", "Close") != 1) { e.Cancel = true; return; }
            if (_run != null && Prompt.Show(Window, _settings, "Close", "Claude is still reading. Stop and close?", "Keep going", "Stop and close") != 1) { e.Cancel = true; return; }
            if (_run != null) _run.Cancel();
            try { if (Editor != null) DropDraft(); if (RecipePage != null) SaveRecipe(_recipeRow.Job.Status); } catch (Exception ex) { Log.Error("closing", ex); }
        }
    }
}
