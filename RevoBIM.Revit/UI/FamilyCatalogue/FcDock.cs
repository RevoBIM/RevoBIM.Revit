using System;
using System.Collections.Generic;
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
using System.Windows.Media.Animation;
using System.Windows.Threading;
using RevoBIM.Tools.FamilyCatalogue;
using RevoBIM.Tools.FamilyHarvester;

// Shared with the RevoBIM Family Catalogue app (RevoBIM.Catalogue\ compiles this file too, to draw the docked catalogue
// without Revit): no Revit references.
namespace RevoBIM.UI.FamilyCatalogue
{
    /// <summary>One line of the docked catalogue's list: a category heading, or a family under it.</summary>
    public sealed class FcDockRow : INotifyPropertyChanged
    {
        private ImageSource image;

        public bool IsHeader { get; set; }
        /// <summary>A discipline heading over its categories (the All view). Also a header: never selected, never a family.</summary>
        public bool IsGroup { get; set; }
        public Brush IconBrush { get; set; }
        public string Name { get; set; }
        public string Tip { get; set; }

        // ---- a category heading ----
        public string CountLabel { get; set; }
        public string Chevron { get; set; }
        public Geometry Icon { get; set; }

        // ---- a family ----
        public FamilyRecord Record { get; set; }
        public string Key { get; set; }
        public string FullPath { get; set; }
        public bool InProject { get; set; }
        public bool Loadable { get; set; } = true;
        public string Blocked { get; set; }
        public double Opacity { get; set; } = 1;
        public string Badge { get; set; }
        public Brush BadgeBrush { get; set; }
        public Visibility BadgeVisibility { get; set; } = Visibility.Collapsed;
        public string Match { get; set; }
        public Visibility MatchVisibility { get { return string.IsNullOrEmpty(Match) ? Visibility.Collapsed : Visibility.Visible; } }
        /// <summary>It can be brought into the project: a family, built for this Revit or an earlier one, and not in the project yet.</summary>
        public bool CanLoad { get { return !IsHeader && Loadable && !InProject; } }
        /// <summary>It is in the project and could be reloaded from the library.</summary>
        public bool CanUpdate { get { return !IsHeader && Loadable && InProject; } }

        public ImageSource Image
        {
            get { return image; }
            set { image = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Image")); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    internal sealed class FcDockSelector : DataTemplateSelector
    {
        public DataTemplate Header;
        public DataTemplate Group;
        public DataTemplate Family;

        public override DataTemplate SelectTemplate(object item, DependencyObject container)
        {
            var row = item as FcDockRow;
            return row != null && row.IsGroup ? Group : row != null && row.IsHeader ? Header : Family;
        }
    }

    /// <summary>
    /// The docked Family Catalogue: the library in a tall, narrow panel for a Revit dockable pane. The library's button,
    /// a search box, the disciplines as a row of symbols, then the categories of the chosen discipline. A category opens
    /// as a page of its own: its heading rises to the top, its families (picture, name) fill the list, and Back (or the
    /// mouse's back button) returns to the categories. A click on a family opens its details; several can be selected and
    /// loaded together with the button that comes up from the bottom. Ctrl and the mouse wheel make the whole pane larger
    /// or smaller.
    /// Families already in the project are greyed, listed last, and only reloaded on purpose (right click, Update).
    /// </summary>
    public sealed class FcDock
    {
        private const string Down = "", Up = "", Right = "";
        private static readonly string[] Filters = { "Show: all", "In project only", "Not in project" };

        private readonly FcHost host;
        private readonly FcSettings settings;
        private readonly UserControl view;
        private readonly ListBox list;
        private readonly TextBox tbSearch;
        private readonly UniformGrid disciplines;
        private readonly Dictionary<string, ImageSource> images = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<FamilyRecord, string> haystacks = new Dictionary<FamilyRecord, string>();
        private readonly SemaphoreSlim gate = new SemaphoreSlim(3);
        private readonly DispatcherTimer searchTimer;
        private readonly DispatcherTimer watchTimer;
        private readonly DispatcherTimer pollTimer;
        private readonly ScaleTransform zoom = new ScaleTransform(1, 1);
        /// <summary>The category whose page is open; null on the list of categories.</summary>
        private string category;
        /// <summary>Where the list of categories was scrolled to when a category was opened: Back returns there.</summary>
        private double backOffset;
        private bool loadShown;

        private Manifest manifest = new Manifest();
        private FcLibrary library;
        private string root = "";
        private string link;
        private string problem;
        /// <summary>The discipline shown; null for all of them.</summary>
        private string discipline;
        /// <summary>The discipline headings of the All view that are folded shut. Tags start shut: many categories, seldom browsed.</summary>
        private readonly HashSet<string> foldedGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Tags" };
        private int filter;
        private HashSet<string> inProject = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private FileSystemWatcher watcher;
        private DateTime loadedStamp;
        private int pending;
        private FcDockRow downRow;

        /// <summary>What goes into the dockable pane.</summary>
        public FrameworkElement View { get { return view; } }
        public string Root { get { return root; } }
        public int PendingThumbnails { get { return pending; } }
        public UIElement Logo { get { return Get<UIElement>("logo"); } }

        /// <summary>dark or light, as drawn now: the user's choice, or Revit's when the choice is auto.</summary>
        public string Theme
        {
            get
            {
                if (settings.DockTheme == "dark" || settings.DockTheme == "light") return settings.DockTheme;
                try { return host.AutoTheme?.Invoke() == "light" ? "light" : "dark"; }
                catch (Exception) { return "dark"; }
            }
        }

        public FcDock(FcHost host, FcSettings settings)
        {
            this.host = host;
            this.settings = settings;

            view = FcTheme.Load<UserControl>("Dock.xaml");
            view.Resources.MergedDictionaries.Add(FcTheme.SharedStyles());
            FcTheme.Apply(view.Resources, Theme);

            list = Get<ListBox>("list");
            tbSearch = Get<TextBox>("tbSearch");
            disciplines = Get<UniformGrid>("pnlDisciplines");
            Get<FrameworkElement>("dockRoot").LayoutTransform = zoom;
            SetScale(settings.DockScale, false);
            // Ctrl and the wheel: the whole pane larger or smaller
            view.PreviewMouseWheel += (a, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Control) return;
                SetScale(settings.DockScale + (e.Delta > 0 ? 0.05 : -0.05), true);
                e.Handled = true;
            };
            // the mouse's back button: out of a category, back to the categories
            view.PreviewMouseDown += (a, e) =>
            {
                if (e.ChangedButton != MouseButton.XButton1) return;
                GoBack();
                e.Handled = true;
            };
            Get<Button>("btnBack").Click += (a, b) => GoBack();
            list.ItemTemplateSelector = new FcDockSelector
            {
                Header = (DataTemplate)view.FindResource("DockHeader"),
                Group = (DataTemplate)view.FindResource("DockGroup"),
                Family = (DataTemplate)view.FindResource("DockFamily"),
            };
            // the large buttons lift under the mouse: each needs a transform of its own to move
            Get<Button>("btnLibrary").RenderTransform = new TranslateTransform();
            Get<Button>("btnAddLibrary").RenderTransform = new TranslateTransform();

            // ---- the top bar ----
            Get<Button>("btnBar").Click += (a, b) => { SetBar(Get<FrameworkElement>("pnlBar").Visibility != Visibility.Visible); SavePrefs(); };
            Get<Button>("btnSettings").Click += (a, b) => Guard(OpenSettings);
            Get<Button>("btnTheme").Click += (a, b) =>
            {
                settings.DockTheme = settings.DockTheme == "auto" ? "dark" : settings.DockTheme == "dark" ? "light" : "auto";
                RefreshTheme();
                SavePrefs();
            };
            var large = Get<Button>("btnLarge");
            large.IsEnabled = host.OpenWindow != null;
            large.Click += (a, b) => Guard(() => host.OpenWindow?.Invoke());
            Get<Button>("btnRefresh").Click += (a, b) => { Reload(); Status(problem ?? "Library read again. " + Summary()); };
            var request = Get<Button>("btnRequest");
            request.ToolTip = FcRequestUi.Tip;
            request.Click += (a, b) =>
            {
                string trouble;
                if (FcRequestUi.Open(out trouble)) Status("A new email is open in your mail program: fill in the checklist and send it.");
                else Status(trouble, true);
            };
            SetBar(settings.DockBarOpen);

            // ---- the library ----
            Get<Button>("btnLibrary").Click += (a, b) => Guard(OpenLibraryMenu);
            Get<Button>("btnAddLibrary").Click += (a, b) => Guard(AddLibrary);

            // ---- search, sort, filter ----
            searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            searchTimer.Tick += (a, b) => { searchTimer.Stop(); category = null; Rebuild(false); };
            tbSearch.TextChanged += (a, b) =>
            {
                bool any = tbSearch.Text.Length > 0;
                Get<FrameworkElement>("tbSearchHint").Visibility = any ? Visibility.Collapsed : Visibility.Visible;
                Get<FrameworkElement>("btnClearSearch").Visibility = any ? Visibility.Visible : Visibility.Collapsed;
                searchTimer.Stop();
                searchTimer.Start();
            };
            Get<Button>("btnClearSearch").Click += (a, b) => { tbSearch.Text = ""; tbSearch.Focus(); };
            Get<Button>("btnSort").Click += (a, b) => OpenSortMenu();
            Get<Button>("btnFilter").Click += (a, b) =>
            {
                filter = (filter + 1) % Filters.Length;
                Rebuild(false);
            };

            // ---- the disciplines ----
            disciplines.SizeChanged += (a, b) => SizeDisciplines();
            disciplines.PreviewMouseWheel += (a, e) =>
            {
                Cycle(e.Delta < 0 ? 1 : -1);
                e.Handled = true;
            };

            // ---- the list ----
            list.SelectionChanged += (a, b) => UpdateLoadButton();
            list.PreviewMouseLeftButtonDown += OnListDown;
            list.PreviewMouseLeftButtonUp += OnListUp;
            list.PreviewMouseRightButtonDown += (a, e) =>
            {
                FcDockRow row = RowAt(e.OriginalSource);
                if (row != null && !row.IsHeader && !list.SelectedItems.Contains(row)) list.SelectedItem = row;
            };
            list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((a, e) =>
            {
                var button = e.OriginalSource as Button;
                if (button == null || !Equals(button.Tag, "load")) return;
                var row = button.DataContext as FcDockRow;
                if (row != null) LoadRows(new[] { row }, false);
                e.Handled = true;
            }));
            list.ContextMenu = NewMenu();
            list.ContextMenuOpening += (a, e) =>
            {
                if (Selected().Count == 0) { e.Handled = true; return; }
                FillMenu(list.ContextMenu);
            };
            Get<Button>("btnLoad").Click += (a, b) => LoadRows(Selected(), false);
            view.PreviewKeyDown += OnKey;

            // ---- the repository, watched ----
            watchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            watchTimer.Tick += (a, b) => { watchTimer.Stop(); CheckForChange(); };
            // a slow look as well: a folder Desktop Connector has only just brought down has no watcher on it yet
            pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            pollTimer.Tick += (a, b) => { if (view.IsVisible) CheckForChange(); };
            pollTimer.Start();

            settings.Migrate();
            OpenLibrary(StartLibrary());
        }

        private T Get<T>(string name) where T : class
        {
            var found = view.FindName(name) as T;
            if (found == null) throw new InvalidOperationException("Dock.xaml has no " + typeof(T).Name + " named " + name);
            return found;
        }

        private FcOwner Owner() { return new FcOwner { Resources = view.Resources, Handle = host.Owner }; }

        /// <summary>A click must never take Revit down with it.</summary>
        private void Guard(Action run)
        {
            try { run(); }
            catch (Exception err)
            {
                FcCore.Log("dock: " + err);
                Status(err.Message, true);
            }
        }

        // ---- the bar, the theme, the preferences ------------------------------------------------------

        private void SetBar(bool shown)
        {
            settings.DockBarOpen = shown;
            Get<FrameworkElement>("pnlBar").Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("btnBar").Content = shown ? Up : Down;
        }

        /// <summary>Draws the pane in its theme again: the user changed it, or (on auto) Revit changed its own.</summary>
        public void RefreshTheme()
        {
            FcTheme.Apply(view.Resources, Theme);
            Get<TextBlock>("tbTheme").Text = settings.DockTheme == "dark" ? "Dark" : settings.DockTheme == "light" ? "Light" : "Auto";
            BuildDisciplines();   // the symbols and the badges carry their own brushes
            Rebuild(true);
        }

        /// <summary>Only the docked catalogue's own choices are written, over whatever the other windows saved meanwhile.</summary>
        private void SavePrefs()
        {
            if (settings.Transient) return;
            try
            {
                double scale = settings.DockScale;
                settings.DockLibrary = library?.Name;
                FcSettings fresh = FcSettings.Load();
                fresh.DockTheme = settings.DockTheme;
                fresh.DockSort = settings.DockSort;
                fresh.DockMixInProject = settings.DockMixInProject;
                fresh.DockBarOpen = settings.DockBarOpen;
                fresh.DockLibrary = settings.DockLibrary;
                fresh.DockScale = scale;
                fresh.Save();
            }
            catch (Exception err)
            {
                FcCore.Log("dock settings: " + err.Message);
            }
        }

        // ---- libraries --------------------------------------------------------------------------------

        private FcLibrary StartLibrary()
        {
            return settings.StartLibrary
                   ?? settings.Libraries.FirstOrDefault(l => string.Equals(l.Name, settings.DockLibrary, StringComparison.OrdinalIgnoreCase))
                   ?? settings.Default();
        }

        private void OpenLibrary(FcLibrary lib)
        {
            library = lib;
            root = AccLink.Resolve(lib?.Path);
            link = AccLink.ToLink(root);
            discipline = null;
            category = null;
            images.Clear();
            Watch();
            Reload();
            ShowLibrary();
            FcCore.Log("dock library '" + (lib?.Name ?? "") + "' | repository '" + root + "' | families " + manifest.Families.Count + (problem == null ? "" : " | " + problem));
            Status(problem ?? Summary(), problem != null && lib != null);
        }

        private void ShowLibrary()
        {
            Get<FrameworkElement>("pnlNoLibrary").Visibility = library == null ? Visibility.Visible : Visibility.Collapsed;
            ImageSource logo = FcLogos.Of(library);
            var image = Get<Image>("imgLibrary");
            var text = Get<TextBlock>("tbLibrary");
            image.Source = logo;
            image.Visibility = logo == null ? Visibility.Collapsed : Visibility.Visible;
            text.Visibility = logo == null ? Visibility.Visible : Visibility.Collapsed;
            text.Text = library?.Name ?? "";
            Get<TextBlock>("tbBarLibrary").Text = library == null ? "" : "|  " + library.Name;
            Get<Button>("btnLibrary").ToolTip = library == null ? null
                : library.Name + (string.IsNullOrWhiteSpace(library.Description) ? "" : "\n" + library.Description.Trim()) + "\n\nClick to change library";
        }

        private void AddLibrary()
        {
            FcLibrary added = FcGuide.AddLibrary(Owner(), settings);
            if (added != null) OpenLibrary(added);
        }

        private void OpenLibraryMenu()
        {
            if (settings.Libraries.Count == 0) { AddLibrary(); return; }
            ContextMenu menu = NewMenu();
            foreach (FcLibrary lib in settings.Libraries)
            {
                FcLibrary mine = lib;
                menu.Items.Add(Entry(mine.Name, () =>
                {
                    if (!ReferenceEquals(mine, library)) OpenLibrary(mine);
                    SavePrefs();
                }, true, ReferenceEquals(mine, library)));
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(Entry("Add library...", AddLibrary));
            menu.Items.Add(Entry("Library settings...", OpenSettings));
            OpenUnder(menu, Get<Button>("btnLibrary"));
        }

        private void OpenSettings()
        {
            FcSettingsUi.Build(view.Resources, settings, library, LibrariesChanged, FcLogos.Of, null, host.Owner).ShowDialog();
        }

        /// <summary>The libraries were added to, renamed, reordered or removed: the pane follows.</summary>
        private void LibrariesChanged()
        {
            if (library == null || !settings.Libraries.Contains(library)) OpenLibrary(StartLibrary());
            else if (!string.Equals(AccLink.Resolve(library.Path), root, StringComparison.OrdinalIgnoreCase)) OpenLibrary(library);
            else ShowLibrary();
        }

        /// <summary>
        /// The pane came into view: the libraries may have been changed elsewhere (the app, the large window) and the
        /// repository may have been published to.
        /// </summary>
        public void Shown()
        {
            FcLibrary match = settings.Libraries.FirstOrDefault(l => string.Equals(l.Name, library?.Name, StringComparison.OrdinalIgnoreCase)) ?? StartLibrary();
            if (!ReferenceEquals(match, library) || !string.Equals(AccLink.Resolve(match?.Path), root, StringComparison.OrdinalIgnoreCase)) OpenLibrary(match);
            else
            {
                ShowLibrary();
                CheckForChange();
            }
        }

        // ---- repository and manifest ------------------------------------------------------------------

        private void Watch()
        {
            try
            {
                if (watcher != null) { watcher.Dispose(); watcher = null; }
                if (root.Length == 0 || !Directory.Exists(root)) return;
                watcher = new FileSystemWatcher(root, ManifestStore.FileName)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                };
                FileSystemEventHandler changed = (a, b) => view.Dispatcher.BeginInvoke(new Action(() => { watchTimer.Stop(); watchTimer.Start(); }));
                watcher.Changed += changed;
                watcher.Created += changed;
                watcher.Renamed += (a, b) => changed(a, b);
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception err)
            {
                FcCore.Log("dock watcher not started: " + err.Message); // the slow look still catches changes
            }
        }

        /// <summary>The repository was published to (or has only now arrived on this PC): read it again.</summary>
        private void CheckForChange()
        {
            if (root.Length == 0) return;
            if (CatalogueStore.ManifestStamp(root) == loadedStamp) return;
            if (watcher == null) Watch();
            Reload();
            Status(problem ?? "The library changed: list refreshed. " + Summary(), problem != null);
        }

        public void Reload()
        {
            problem = null;
            try
            {
                if (root.Length == 0)
                {
                    manifest = new Manifest();
                    problem = library == null ? "No library yet." : "The library " + library.Name + " has no repository folder. Open Settings and choose one.";
                }
                else if (!Directory.Exists(root))
                {
                    manifest = new Manifest();
                    problem = link != null
                        ? "The repository of " + library.Name + " is not on this PC yet. In Desktop Connector, select the project so it syncs. Looked in: " + root
                        : "The repository folder was not found: " + root;
                }
                else if (!CatalogueStore.HasManifest(root))
                {
                    manifest = new Manifest();
                    problem = "This folder has no manifest.json yet. Family Harvester publishes families into it.";
                }
                else
                {
                    manifest = CatalogueStore.Load(root);
                }
            }
            catch (Exception err)
            {
                manifest = new Manifest();
                problem = err.Message;
                FcCore.Log("dock load failed: " + err);
            }
            loadedStamp = root.Length == 0 ? DateTime.MinValue : CatalogueStore.ManifestStamp(root);
            haystacks.Clear();
            foreach (FamilyRecord r in manifest.Families) haystacks[r] = FcQuery.Haystack(r);
            BuildDisciplines();
            Rebuild(true);
        }

        private IEnumerable<FamilyRecord> Visible() { return manifest.Families.Where(f => !f.Hidden); }

        private string Summary()
        {
            int n = Visible().Count();
            return n + (n == 1 ? " family." : " families.");
        }

        private bool In(FamilyRecord r) { return inProject.Contains(r.Name ?? ""); }

        // ---- the disciplines --------------------------------------------------------------------------

        private List<KeyValuePair<string, int>> Disciplines()
        {
            StringComparer cmp = StringComparer.OrdinalIgnoreCase;
            return Visible().GroupBy(f => FcCore.DisciplineOf(f), cmp)
                .OrderBy(g => FcTree.DisciplineRank(g.Key)).ThenBy(g => g.Key, cmp)
                .Select(g => new KeyValuePair<string, int>(g.Key, g.Count())).ToList();
        }

        private void BuildDisciplines()
        {
            List<KeyValuePair<string, int>> found = Disciplines();
            if (discipline != null && !found.Any(d => string.Equals(d.Key, discipline, StringComparison.OrdinalIgnoreCase))) discipline = null;
            disciplines.Children.Clear();
            if (found.Count == 0) return;

            int total = found.Sum(d => d.Value);
            AddDiscipline(null, FcIcons.All, "bBlue", "All disciplines: " + total + (total == 1 ? " family" : " families"));
            foreach (KeyValuePair<string, int> d in found)
            {
                KeyValuePair<string, string> icon = FcIcons.Discipline(d.Key);
                AddDiscipline(d.Key, icon.Key, icon.Value, d.Key + ": " + d.Value + (d.Value == 1 ? " family" : " families"));
            }
            SizeDisciplines();
        }

        private void AddDiscipline(string name, string icon, string colour, string tip)
        {
            bool on = string.Equals(name, discipline, StringComparison.OrdinalIgnoreCase);
            Brush brush = FcTheme.Brush(view, colour);
            var button = new Button
            {
                Style = (Style)view.FindResource("RailBtn"), Width = double.NaN, Margin = new Thickness(3, 0, 3, 0), Tag = name, ToolTip = tip,
                Content = FcIcons.Flat(icon, brush, 20), BorderBrush = on ? brush : FcTheme.Brush(view, "bEdge"),
            };
            if (on) button.Background = FcTheme.Brush(view, "bSelect");
            button.Click += (a, b) => PickDiscipline(name);
            disciplines.Children.Add(button);
        }

        /// <summary>The symbols share the row: each button takes its share of the width, and its symbol grows with it.</summary>
        private void SizeDisciplines()
        {
            int n = disciplines.Children.Count;
            if (n == 0 || disciplines.ActualWidth <= 0) return;
            double side = Math.Max(26, Math.Min(64, disciplines.ActualWidth / n - 6));
            foreach (Button b in disciplines.Children.OfType<Button>())
            {
                b.Height = side;
                var icon = b.Content as FrameworkElement;
                if (icon != null) icon.Width = icon.Height = Math.Round(side * 0.56);
            }
        }

        private void PickDiscipline(string name)
        {
            if (string.Equals(name, discipline, StringComparison.OrdinalIgnoreCase)) return;
            discipline = name;
            category = null;
            // a search looks through the whole library: picking a discipline goes back to browsing
            if (tbSearch.Text.Length > 0)
            {
                tbSearch.Text = "";
                searchTimer.Stop();
            }
            BuildDisciplines();
            Rebuild(false);
        }

        private void Cycle(int by)
        {
            var names = new List<string> { null };
            names.AddRange(Disciplines().Select(d => d.Key));
            if (names.Count < 2) return;
            int at = names.FindIndex(n => string.Equals(n, discipline, StringComparison.OrdinalIgnoreCase));
            PickDiscipline(names[((at < 0 ? 0 : at) + by + names.Count) % names.Count]);
        }

        // ---- the list ---------------------------------------------------------------------------------

        private static T Child<T>(DependencyObject from) where T : DependencyObject
        {
            if (from == null) return null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(from, i);
                var hit = c as T ?? Child<T>(c);
                if (hit != null) return hit;
            }
            return null;
        }

        // ---- the size of the pane ---------------------------------------------------------------------

        private DispatcherTimer scaleTimer;

        private void SetScale(double scale, bool byUser)
        {
            if (double.IsNaN(scale) || scale <= 0) scale = FcSettings.DockScaleStart;
            scale = Math.Round(Math.Max(FcSettings.DockScaleMin, Math.Min(FcSettings.DockScaleMax, scale)), 2);
            settings.DockScale = scale;
            zoom.ScaleX = zoom.ScaleY = scale;
            if (!byUser) return;
            Status("Size " + Math.Round(scale * 100) + "%  (Ctrl and the mouse wheel)");
            // written once the wheel has come to rest
            if (scaleTimer == null)
            {
                scaleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                scaleTimer.Tick += (a, b) => { scaleTimer.Stop(); SavePrefs(); };
            }
            scaleTimer.Stop();
            scaleTimer.Start();
        }

        // ---- a category's page -------------------------------------------------------------------------

        private static IEasingFunction Ease() { return new CubicEase { EasingMode = EasingMode.EaseOut }; }

        /// <summary>
        /// Opens a category as a page of its own. Its heading is drawn where the category was clicked and rises to the
        /// top of the list, while its families come in under it.
        /// </summary>
        private void OpenCategoryPage(string name, FrameworkElement clicked)
        {
            var rootElement = Get<FrameworkElement>("dockRoot");
            var scroller = Child<ScrollViewer>(list);
            // only the list of categories is somewhere to go back to: a page opened from search results returns to them at the top
            backOffset = scroller == null || tbSearch.Text.Length > 0 ? 0 : scroller.VerticalOffset;
            double from = double.NaN;
            try { if (clicked != null) from = clicked.TranslatePoint(new Point(0, 0), rootElement).Y; }
            catch (Exception) { }

            category = name;
            Rebuild(false);

            var page = Get<FrameworkElement>("pnlCategory");
            var move = (TranslateTransform)page.RenderTransform;
            try
            {
                view.UpdateLayout();
                double to = page.TranslatePoint(new Point(0, 0), rootElement).Y - move.Y;
                if (!double.IsNaN(from) && Math.Abs(from - to) > 1)
                    move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from - to, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = Ease() });
            }
            catch (Exception) { }
            list.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = Ease() });
        }

        /// <summary>Out of a category's page, back to the categories where they were left.</summary>
        private void GoBack()
        {
            if (category == null) return;
            category = null;
            Rebuild(false);
            double offset = backOffset;
            var scroller = Child<ScrollViewer>(list);
            if (scroller != null) view.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => scroller.ScrollToVerticalOffset(offset)));
            list.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = Ease() });
        }

        /// <summary>The categories of what is shown; a search lists what it found under them; an open category lists its families alone.</summary>
        private void Rebuild(bool keepScroll)
        {
            var scroller = Child<ScrollViewer>(list);
            double offset = keepScroll && scroller != null ? scroller.VerticalOffset : 0;
            var keep = new HashSet<string>(Selected().Select(r => r.Key), StringComparer.OrdinalIgnoreCase);
            StringComparer cmp = StringComparer.OrdinalIgnoreCase;

            Func<string, bool> test = FcQuery.Parse(tbSearch.Text);
            List<string> words = test == null ? null : FcQuery.Words(tbSearch.Text);
            List<FamilyRecord> pool = Visible().ToList();
            int whole = pool.Count;
            if (test != null) pool = pool.Where(f => test(haystacks[f])).ToList();
            else if (discipline != null) pool = pool.Where(f => string.Equals(FcCore.DisciplineOf(f), discipline, StringComparison.OrdinalIgnoreCase)).ToList();
            // the open category may have gone: a refresh, another library
            if (category != null && !pool.Any(f => string.Equals(FcCore.CategoryOf(f), category, StringComparison.OrdinalIgnoreCase))) category = null;
            if (category != null) pool = pool.Where(f => string.Equals(FcCore.CategoryOf(f), category, StringComparison.OrdinalIgnoreCase)).ToList();
            int inScope = pool.Count;
            if (filter == 1) pool = pool.Where(In).ToList();
            else if (filter == 2) pool = pool.Where(f => !In(f)).ToList();

            // All disciplines, browsing: the categories sit under a heading for their discipline, each with its symbol, open
            // to start with (a click on a heading folds it). A discipline, a search or a category's page is one flat list.
            bool grouped = discipline == null && test == null && category == null;
            Func<FamilyRecord, string> groupOf = f => grouped ? FcCore.DisciplineOf(f) : "";
            List<IGrouping<string, FamilyRecord>> groups = pool.GroupBy(f => groupOf(f) + "\n" + FcCore.CategoryOf(f), cmp)
                .OrderBy(g => grouped ? FcTree.DisciplineRank(groupOf(g.First())) : 0).ThenBy(g => groupOf(g.First()), cmp)
                .ThenBy(g => FcCore.CategoryOf(g.First()), cmp).ToList();
            var rows = new List<FcDockRow>();
            string heading = null;
            foreach (IGrouping<string, FamilyRecord> keyed in groups)
            {
                string groupName = groupOf(keyed.First());
                if (grouped && !string.Equals(groupName, heading, StringComparison.OrdinalIgnoreCase))
                {
                    heading = groupName;
                    int inGroup = pool.Count(f => string.Equals(FcCore.DisciplineOf(f), groupName, StringComparison.OrdinalIgnoreCase));
                    KeyValuePair<string, string> symbol = FcIcons.Discipline(groupName);
                    bool folded = foldedGroups.Contains(groupName);
                    rows.Add(new FcDockRow
                    {
                        IsHeader = true, IsGroup = true, Name = groupName, Key = "discipline|" + groupName, CountLabel = inGroup.ToString(),
                        Chevron = folded ? Right : Down, Icon = FcIcons.Shape(symbol.Key), IconBrush = FcTheme.Brush(view, symbol.Value),
                        Tip = groupName + ": " + inGroup + (inGroup == 1 ? " family" : " families") + "\nClick to " + (folded ? "show" : "hide") + " its categories",
                    });
                }
                if (grouped && foldedGroups.Contains(groupName)) continue;
                var g = new { Key = FcCore.CategoryOf(keyed.First()) };
                int n = keyed.Count();
                if (category == null)
                    rows.Add(new FcDockRow
                    {
                        IsHeader = true, Name = g.Key, Key = "category|" + g.Key, CountLabel = n.ToString(), Chevron = Right,
                        Icon = FcIcons.Shape(FcIcons.Category(g.Key)), Tip = g.Key + ": " + n + (n == 1 ? " family" : " families") + "\nClick to open",
                    });
                // families show on a category's own page, and under each category a search found them in
                if (category == null && test == null) continue;
                IEnumerable<FamilyRecord> ordered = FcQuery.Sort(keyed, settings.DockSort);
                // a stable second sort: what is already in the project goes to the bottom, in the same order
                if (!settings.DockMixInProject) ordered = ordered.ToList().OrderBy(f => In(f) ? 1 : 0);
                foreach (FamilyRecord f in ordered) rows.Add(MakeRow(f, words));
            }

            list.ItemsSource = rows;
            foreach (FcDockRow row in rows)
                if (!row.IsHeader && keep.Contains(row.Key)) list.SelectedItems.Add(row);
            if (scroller != null)
                view.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => scroller.ScrollToVerticalOffset(offset)));

            // a category's page: its heading in place of the disciplines
            bool paged = category != null;
            Get<FrameworkElement>("pnlCategory").Visibility = paged ? Visibility.Visible : Visibility.Collapsed;
            disciplines.Visibility = paged ? Visibility.Collapsed : Visibility.Visible;
            Get<FrameworkElement>("tbScope").Visibility = paged ? Visibility.Collapsed : Visibility.Visible;
            if (paged)
            {
                Get<System.Windows.Shapes.Path>("icoCategory").Data = FcIcons.Shape(FcIcons.Category(category));
                Get<TextBlock>("tbCategory").Text = category;
                Get<TextBlock>("tbCategoryCount").Text = pool.Count + (filter == 0 ? "" : " of " + inScope);
            }

            Get<TextBlock>("tbSort").Text = "Sort: " + settings.DockSort;
            Get<TextBlock>("tbFilter").Text = Filters[filter];
            Get<TextBlock>("tbScope").Text = test != null
                ? "Search: " + pool.Count + " of " + whole + " match"
                : (discipline ?? "All disciplines") + "  ·  " + pool.Count + (filter == 0 ? "" : " of " + inScope) + (pool.Count == 1 && filter == 0 ? " family" : " families");

            var empty = Get<TextBlock>("tbEmpty");
            empty.Visibility = rows.Count == 0 && library != null ? Visibility.Visible : Visibility.Collapsed;
            if (rows.Count == 0)
                empty.Text = problem ?? (test != null ? "Nothing matches \"" + tbSearch.Text.Trim() + "\"."
                    : filter == 1 ? "None of these families is in the project."
                    : filter == 2 ? "Every family here is already in the project."
                    : "No families here.");
            UpdateLoadButton();
            QueueThumbnails(rows);
        }

        private FcDockRow MakeRow(FamilyRecord r, List<string> words)
        {
            int year = FcCore.YearOf(r);
            var row = new FcDockRow
            {
                Record = r,
                Key = FcCore.Key(r),
                FullPath = Path.Combine(root, r.RelativePath ?? ""),
                Name = r.Name,
                InProject = In(r),
                Match = words == null ? null : FcQuery.TypeHit(r, words),
            };
            int types = r.Types == null ? 0 : r.Types.Count;
            row.Tip = r.Name + "\n" + FcCore.DisciplineOf(r) + "  /  " + FcCore.CategoryOf(r) + "\n" + (year > 0 ? "Revit " + year : "Revit ?")
                      + (string.IsNullOrEmpty(r.Version) ? "" : "  ·  v" + r.Version) + "  ·  " + types + (types == 1 ? " type" : " types")
                      + (string.IsNullOrWhiteSpace(r.Description) ? "" : "\n\n" + r.Description.Trim());

            if (host.RevitYear > 0 && year > host.RevitYear)
            {
                Mark(row, "Needs Revit " + year, "bRed");
                row.Loadable = false;
                row.Opacity = 0.5;
                row.Blocked = "Built in Revit " + year + ": it cannot be loaded into Revit " + host.RevitYear + ".";
                row.Tip += "\n\n" + row.Blocked;
            }
            else if (row.InProject)
            {
                Mark(row, "Already in project", "bGreen");
                row.Opacity = 0.5;
                row.Tip += "\n\nAlready in the project. Right click to update it from the library.";
            }

            ImageSource known;
            if (images.TryGetValue(ImageKey(row), out known)) row.Image = known;
            return row;
        }

        private void Mark(FcDockRow row, string text, string brush)
        {
            row.Badge = text;
            row.BadgeBrush = FcTheme.Brush(view, brush);
            row.BadgeVisibility = Visibility.Visible;
        }

        private static string ImageKey(FcDockRow row) { return row.FullPath + "|" + row.Record.Version + "|" + row.Record.PublishedOn; }

        private void QueueThumbnails(List<FcDockRow> rows)
        {
            string from = root;
            foreach (FcDockRow each in rows)
            {
                if (each.IsHeader || images.ContainsKey(ImageKey(each))) continue;
                FcDockRow row = each;
                string key = ImageKey(row);
                Interlocked.Increment(ref pending);
                Task.Run(async () =>
                {
                    ImageSource image = null;
                    string note = null;
                    await gate.WaitAsync().ConfigureAwait(false);
                    try { image = FcThumbs.Read(from, row.Record, row.FullPath, out note); }
                    finally { gate.Release(); }
                    try
                    {
                        await view.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            // a missing file is asked again on the next refresh; everything else is settled
                            if (note != "File missing") images[key] = image;
                            row.Image = image;
                        }));
                    }
                    catch (Exception)
                    {
                        // Revit is closing
                    }
                    finally
                    {
                        Interlocked.Decrement(ref pending);
                    }
                });
            }
        }

        private List<FcDockRow> Selected() { return list.SelectedItems.OfType<FcDockRow>().Where(r => !r.IsHeader).ToList(); }

        private static FcDockRow RowAt(object source)
        {
            for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                var item = d as ListBoxItem;
                if (item != null) return item.DataContext as FcDockRow;
            }
            return null;
        }

        private static bool Inside<T>(object source) where T : DependencyObject
        {
            for (var d = source as DependencyObject; d != null && !(d is ListBox); d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is T) return true;
            return false;
        }

        private void OnListDown(object sender, MouseButtonEventArgs e)
        {
            downRow = null;
            if (Inside<ScrollBar>(e.OriginalSource) || Inside<Button>(e.OriginalSource)) return;
            FcDockRow row = RowAt(e.OriginalSource);
            if (row == null)
            {
                list.UnselectAll();     // a click on empty space lets go of the selection
                return;
            }
            if (row.IsGroup)
            {
                // a discipline heading folds and unfolds its categories
                e.Handled = true;
                if (!foldedGroups.Add(row.Name)) foldedGroups.Remove(row.Name);
                Guard(() => Rebuild(true));
                return;
            }
            if (row.IsHeader)
            {
                // a category opens as its own page; it is never selected
                FrameworkElement item = null;
                for (var d = e.OriginalSource as DependencyObject; d != null && item == null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                    item = d as ListBoxItem;
                e.Handled = true;
                Guard(() => OpenCategoryPage(row.Name, item));
                return;
            }
            downRow = row;
        }

        private void OnListUp(object sender, MouseButtonEventArgs e)
        {
            FcDockRow row = RowAt(e.OriginalSource);
            FcDockRow pressed = downRow;
            downRow = null;
            // a plain click on a family opens its details; with Ctrl or Shift it only joins or leaves the selection
            if (row == null || !ReferenceEquals(row, pressed) || Keyboard.Modifiers != ModifierKeys.None || Inside<Button>(e.OriginalSource)) return;
            view.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Guard(() => OpenDetail(row))));
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            bool typing = Keyboard.FocusedElement is TextBox;
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                tbSearch.Focus();
                tbSearch.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && !typing)
            {
                list.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && typing && tbSearch.Text.Length > 0)
            {
                tbSearch.Text = "";
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && list.SelectedItems.Count > 0)
            {
                list.UnselectAll();
                e.Handled = true;
            }
            else if (category != null && !typing && (e.Key == Key.Escape || e.Key == Key.Back || e.Key == Key.BrowserBack))
            {
                GoBack();
                e.Handled = true;
            }
        }

        // ---- loading ----------------------------------------------------------------------------------

        private void UpdateLoadButton()
        {
            int n = Selected().Count(r => r.CanLoad);
            var load = Get<Button>("btnLoad");
            bool show = n > 0 && host.Load != null;
            if (show) load.Content = n > 1 ? "Load " + n + " families into project" : "Load into project";
            if (show == loadShown) return;
            loadShown = show;

            // it comes up from the bottom when a family is selected, and goes back down when none is
            var move = (TranslateTransform)load.RenderTransform;
            TimeSpan time = TimeSpan.FromMilliseconds(show ? 240 : 170);
            if (show) load.Visibility = Visibility.Visible;
            var slide = new DoubleAnimation(show ? 0 : 70, time) { EasingFunction = Ease() };
            if (!show) slide.Completed += (a, b) => { if (!loadShown) load.Visibility = Visibility.Collapsed; };
            move.BeginAnimation(TranslateTransform.YProperty, slide);
            load.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(show ? 1 : 0, time));
        }

        private void LoadRows(IEnumerable<FcDockRow> rows, bool place)
        {
            if (host.Load == null) return;
            List<FamilyRecord> records = rows.Where(r => r.CanLoad).Select(r => r.Record).ToList();
            if (records.Count == 0) return;
            Status("Loading " + records.Count + (records.Count == 1 ? " family..." : " families..."));
            host.Load(records, place);
        }

        /// <summary>Reloads families the project already holds from the library, after the user has been warned.</summary>
        private void UpdateRows(IEnumerable<FcDockRow> rows)
        {
            if (host.Load == null) return;
            List<FamilyRecord> records = rows.Where(r => r.CanUpdate).Select(r => r.Record).ToList();
            if (records.Count == 0) return;
            string which = records.Count == 1 ? records[0].Name : records.Count + " families already in the project";
            if (!FcAsk.Confirm(Owner(), "Update already loaded family",
                               "Only update if you know the family. This version could be at a different state to the host family.\n\nTo update: " + which,
                               "Proceed anyway", true)) return;
            Status("Updating " + records.Count + (records.Count == 1 ? " family..." : " families..."));
            FcCore.Log("dock: update of " + records.Count + " loaded family(ies) confirmed: " + string.Join(", ", records.Select(r => r.Name)));
            host.Load(records, false);
        }

        private void OpenDetail(FcDockRow row)
        {
            FcFamilyDialog.Show(Owner(), new FcFamilyView
            {
                Record = row.Record, FullPath = row.FullPath, Image = row.Image, InProject = row.InProject, Loadable = row.Loadable, Blocked = row.Blocked,
                Load = place => LoadRows(new[] { row }, place),
                Update = () => UpdateRows(new[] { row }),
            });
        }

        // ---- menus ------------------------------------------------------------------------------------

        private ContextMenu NewMenu()
        {
            var menu = new ContextMenu();
            menu.Resources.MergedDictionaries.Add(view.Resources);
            return menu;
        }

        private static MenuItem Entry(string text, Action run, bool enabled = true, bool ticked = false)
        {
            var entry = new MenuItem { Header = text, IsEnabled = enabled, IsChecked = ticked };
            if (run != null) entry.Click += (a, b) => run();
            return entry;
        }

        private static void OpenUnder(ContextMenu menu, FrameworkElement button)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.MinWidth = button.ActualWidth;
            menu.IsOpen = true;
        }

        private void OpenSortMenu()
        {
            ContextMenu menu = NewMenu();
            foreach (string sort in FcQuery.Sorts)
            {
                string s = sort;
                menu.Items.Add(Entry(s, () =>
                {
                    settings.DockSort = s;
                    Rebuild(true);
                    SavePrefs();
                }, true, s == settings.DockSort));
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(Entry("Already in project at the bottom", () =>
            {
                settings.DockMixInProject = !settings.DockMixInProject;
                Rebuild(true);
                SavePrefs();
            }, true, !settings.DockMixInProject));
            OpenUnder(menu, Get<Button>("btnSort"));
        }

        private void FillMenu(ContextMenu menu)
        {
            menu.Items.Clear();
            List<FcDockRow> sel = Selected();
            List<FcDockRow> fresh = sel.Where(r => r.CanLoad).ToList();
            List<FcDockRow> loaded = sel.Where(r => r.CanUpdate).ToList();

            if (loaded.Count > 0)
            {
                // the one way to reload a family the project already holds: an orange button, then a warning
                var face = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(12, 6, 12, 7), Margin = new Thickness(0, 1, 0, 1) };
                face.SetResourceReference(Border.BackgroundProperty, "bOrange");
                face.Child = new TextBlock
                {
                    Text = loaded.Count == 1 ? "Update already loaded family" : "Update " + loaded.Count + " already loaded families",
                    Foreground = Brushes.White, FontWeight = FontWeights.SemiBold,
                };
                var update = new MenuItem { Header = face };
                update.Click += (a, b) => Guard(() => UpdateRows(loaded));
                menu.Items.Add(update);
            }
            if (fresh.Count > 0)
            {
                menu.Items.Add(Entry(fresh.Count == 1 ? "Load into project" : "Load " + fresh.Count + " into project", () => LoadRows(fresh, false)));
                if (sel.Count == 1) menu.Items.Add(Entry("Load and place", () => LoadRows(fresh, true)));
            }
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            if (sel.Count == 1) menu.Items.Add(Entry("Details...", () => Guard(() => OpenDetail(sel[0]))));
            menu.Items.Add(Entry("Copy name", () =>
            {
                try { Clipboard.SetText(string.Join(Environment.NewLine, sel.Select(r => r.Name))); }
                catch (Exception) { /* the clipboard is busy */ }
            }));
        }

        // ---- what the host tells the pane -------------------------------------------------------------

        public void Status(string text, bool bad = false)
        {
            var status = Get<TextBlock>("tbStatus");
            status.Text = text ?? "";
            status.ToolTip = string.IsNullOrEmpty(text) ? null : text;
            status.SetResourceReference(TextBlock.ForegroundProperty, bad ? "bOrange" : "bMuted");
        }

        /// <summary>The families the open project already holds: greyed, tagged, and (unless the user says otherwise) listed last.</summary>
        public void SetInProject(IEnumerable<string> names)
        {
            var next = new HashSet<string>(names ?? new string[0], StringComparer.OrdinalIgnoreCase);
            if (next.SetEquals(inProject)) return;
            inProject = next;
            Rebuild(true);
        }

        // ---- for the app's snapshot check -------------------------------------------------------------

        public void ShowDiscipline(string name) { PickDiscipline(Disciplines().Select(d => d.Key).FirstOrDefault(d => string.Equals(d, name, StringComparison.OrdinalIgnoreCase))); }
        public void OpenCategory(string name) { OpenCategoryPage(name, list.ItemContainerGenerator.ContainerFromItem(list.Items.OfType<FcDockRow>().FirstOrDefault(r => r.IsHeader && !r.IsGroup && r.Name == name)) as FrameworkElement); }
        public void Back() { GoBack(); }
        public void Scale(double scale) { SetScale(scale, false); }
        public void OpenFirstCategory()
        {
            var first = list.Items.OfType<FcDockRow>().FirstOrDefault(r => r.IsHeader && !r.IsGroup);
            if (first != null) OpenCategory(first.Name);
        }
        public void OpenBar(bool shown) { SetBar(shown); }
        public void Search(string text) { tbSearch.Text = text ?? ""; }
        public void SelectFamilies(int count)
        {
            foreach (FcDockRow row in list.Items.OfType<FcDockRow>().Where(r => !r.IsHeader).Take(count)) list.SelectedItems.Add(row);
        }
        public FcFamilyView FirstFamily()
        {
            FcDockRow row = list.Items.OfType<FcDockRow>().FirstOrDefault(r => !r.IsHeader);
            return row == null ? null : new FcFamilyView { Record = row.Record, FullPath = row.FullPath, Image = row.Image, InProject = row.InProject, Loadable = row.Loadable, Blocked = row.Blocked };
        }
        public FcOwner DialogOwner() { return Owner(); }
    }
}
