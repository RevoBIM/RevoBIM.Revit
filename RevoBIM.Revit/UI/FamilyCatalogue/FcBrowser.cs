using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevoBIM.Tools.FamilyCatalogue;
using RevoBIM.Tools.FamilyHarvester;

// Shared with the RevoBIM Family Catalogue app (RevoBIM.Catalogue\ compiles this file too): no Revit references.
namespace RevoBIM.UI.FamilyCatalogue
{
    /// <summary>What the window is running in, and what it may do there.</summary>
    public sealed class FcHost
    {
        /// <summary>True in the app: groups, tags, descriptions and hidden families can be edited. False in Revit: families are loaded.</summary>
        public bool Manage;
        /// <summary>The running Revit (2025); 0 in the app. A family built in a later version cannot be loaded.</summary>
        public int RevitYear;
        public string User;
        /// <summary>Revit only: load these families, and start placing the first when the flag is set.</summary>
        public Action<IList<FamilyRecord>, bool> Load;
        /// <summary>Revit only: open the app.</summary>
        public Action OpenApp;
        /// <summary>Revit's main window, so the catalogue stays above it.</summary>
        public IntPtr Owner;
        /// <summary>Revit only, the large window: switch to the docked catalogue.</summary>
        public Action OpenDock;
        /// <summary>Revit only, the docked catalogue: switch to the large window.</summary>
        public Action OpenWindow;
        /// <summary>The docked catalogue on its auto theme: "dark" or "light", as Revit is now.</summary>
        public Func<string> AutoTheme;
    }

    /// <summary>One family as a card or a row.</summary>
    public sealed class FcItem : INotifyPropertyChanged
    {
        private ImageSource image;
        private string placeholder = "Loading...";

        public FamilyRecord Record { get; set; }
        public string Key { get; set; }
        public string FullPath { get; set; }
        public string Name { get; set; }
        public string Category { get; set; }
        public string GroupLabel { get; set; }
        public string YearLabel { get; set; }
        public string VersionLabel { get; set; }
        public string Tip { get; set; }
        public double Opacity { get; set; } = 1;
        public string Badge { get; set; }
        public Brush BadgeBrush { get; set; }
        public Visibility BadgeVisibility { get; set; } = Visibility.Collapsed;
        public bool Loadable { get; set; } = true;
        /// <summary>The type name a search found the family by ("Type: Exhaust"); nothing when it was found another way.</summary>
        public string Match { get; set; }
        public Visibility MatchVisibility { get { return string.IsNullOrEmpty(Match) ? Visibility.Collapsed : Visibility.Visible; } }

        public ImageSource Image
        {
            get { return image; }
            set { image = value; Raise("Image"); }
        }

        private List<FcTypeRow> symbols;
        /// <summary>Up to four of the family's 2D type images, stacked beside its picture on a card: its symbology at a glance.</summary>
        public List<FcTypeRow> Symbols
        {
            get { return symbols; }
            set { symbols = value; Raise("Symbols"); Raise("SymbolsVisibility"); }
        }
        public Visibility SymbolsVisibility { get { return symbols != null && symbols.Count > 0 ? Visibility.Visible : Visibility.Collapsed; } }

        public string Placeholder
        {
            get { return placeholder; }
            set { placeholder = value; Raise("Placeholder"); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Raise(string name) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }
    }

    /// <summary>One line of the browse tree.</summary>
    public sealed class FcNode : INotifyPropertyChanged
    {
        private bool expanded;
        private bool selected;

        public FcBranch Branch { get; set; }
        public FcNode Parent { get; set; }
        public string Label { get { return Branch.Label; } }
        public int Count { get { return Branch.Count; } }
        public FontWeight Weight { get; set; } = FontWeights.Normal;
        public double FontSize { get; set; } = 13;
        /// <summary>A line that opens a start page: Home at the top, and each library's heading.</summary>
        public bool IsHome { get; set; }
        /// <summary>The Home line at the top of the tree: the start page of the default library.</summary>
        public bool IsTop { get; set; }
        /// <summary>The library a Home line or a heading opens; null on the lines inside the open library.</summary>
        public FcLibrary Library { get; set; }
        /// <summary>What the line is told apart by when the tree is rebuilt (which lines were open).</summary>
        public string Key { get; set; }
        public bool HideCount { get; set; }
        public string CountLabel { get { return HideCount ? "" : Branch.Count.ToString(); } }
        /// <summary>A library's logo, drawn in place of the symbol.</summary>
        public ImageSource Logo { get; set; }
        public Visibility LogoVisibility { get { return Logo == null ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility IconVisibility { get { return Logo == null ? Visibility.Visible : Visibility.Collapsed; } }
        public Geometry Icon { get; set; }
        public Brush IconBrush { get; set; }
        public double IconSize { get; set; } = 13;
        public ObservableCollection<FcNode> Children { get; } = new ObservableCollection<FcNode>();

        public bool IsExpanded
        {
            get { return expanded; }
            set { expanded = value; Raise("IsExpanded"); }
        }

        public bool IsSelected
        {
            get { return selected; }
            set { selected = value; Raise("IsSelected"); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Raise(string name) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }
    }

    /// <summary>
    /// The Family Catalogue window, the same in the app and in Revit: the user's libraries (each a repository under a
    /// name, FcLibraries.cs), the open one's manifest.json browsed by group, discipline and category, with keyword search,
    /// sorting and a card for each family (its image, its name, the Revit version it is built in). In the app the library
    /// is organised here and every change is written straight into the manifest; in Revit the families are loaded from it.
    /// </summary>
    public sealed partial class FcBrowser
    {
        private const string DragFormat = "revobim-family-catalogue-keys";

        private readonly FcHost host;
        private readonly FcSettings settings;
        private readonly Dictionary<string, ImageSource> images = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<FcTypeRow>> symbolSets = new Dictionary<string, List<FcTypeRow>>(StringComparer.OrdinalIgnoreCase);
        private const int CardSymbols = 4;
        private readonly Dictionary<FamilyRecord, string> haystacks = new Dictionary<FamilyRecord, string>();
        private readonly SemaphoreSlim gate = new SemaphoreSlim(3);
        private readonly DispatcherTimer searchTimer;
        private readonly DispatcherTimer watchTimer;

        private Manifest manifest = new Manifest();
        /// <summary>The library that is open; null when the user has none yet.</summary>
        private FcLibrary library;
        private string root = "";
        /// <summary>The repository as a Desktop Connector link; null when it is an ordinary folder.</summary>
        private string link;
        private string problem;                  // why there is nothing to show, when there is nothing
        private FcScope scope = new FcScope();
        private List<FcNode> nodes = new List<FcNode>();
        private HashSet<string> inProject = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private FileSystemWatcher watcher;
        private DateTime loadedStamp;
        private bool rebuilding;
        private bool filling;
        private bool treeBuilt;
        private int pending;
        private Point dragStart;
        private FcItem dragItem;
        private FcItem clickPending;

        private readonly TextBox tbSearch;
        private readonly TreeView tree;
        private readonly ListBox list;

        public Window Win { get; }
        /// <summary>Thumbnails still being read; the app's snapshot test waits for none.</summary>
        public int PendingThumbnails { get { return pending; } }
        public string Theme { get { return settings.Theme; } }
        /// <summary>The repository folder of the library the window is on.</summary>
        public string Root { get { return root; } }
        public UIElement Logo { get { return Get<UIElement>("logo"); } }

        public FcBrowser(FcHost host, FcSettings settings)
        {
            this.host = host;
            this.settings = settings;

            Win = FcTheme.Load<Window>("Catalogue.xaml");
            FcTheme.Apply(Win.Resources, settings.Theme);
            // The window never opens larger than the primary screen's work area (the screen less the taskbar), whatever
            // size was saved on another screen, and a small screen may go under the layout's own minimum.
            Rect area = SystemParameters.WorkArea;
            Win.MinWidth = Math.Min(Win.MinWidth, area.Width);
            Win.MinHeight = Math.Min(Win.MinHeight, area.Height);
            if (settings.Width >= Win.MinWidth && settings.Height >= Win.MinHeight)
            {
                Win.Width = settings.Width;
                Win.Height = settings.Height;
            }
            Win.Width = Math.Min(Win.Width, area.Width);
            Win.Height = Math.Min(Win.Height, area.Height);
            if (host.Manage && !settings.Transient)
            {
                // The app: placed on the primary screen, and filling it unless the user last left it as a smaller window.
                Win.WindowStartupLocation = WindowStartupLocation.Manual;
                Win.Left = area.Left + (area.Width - Win.Width) / 2;
                Win.Top = area.Top + (area.Height - Win.Height) / 2;
                if (!settings.AppWindowed) Win.WindowState = WindowState.Maximized;
            }
            if (host.Owner != IntPtr.Zero)
            {
                new WindowInteropHelper(Win).Owner = host.Owner;
                Win.ShowInTaskbar = false;
            }

            tbSearch = Get<TextBox>("tbSearch");
            tree = Get<TreeView>("tree");
            list = Get<ListBox>("list");

            Get<TextBlock>("tbVersion").Text = "v" + FcCore.Version + (host.Manage ? "" : "  |  Revit " + host.RevitYear);
            Get<FrameworkElement>("pnlManage").Visibility = host.Manage ? Visibility.Visible : Visibility.Collapsed;
            Get<FrameworkElement>("pnlPull").Visibility = host.Manage ? Visibility.Collapsed : Visibility.Visible;
            Get<FrameworkElement>("btnNewGroup").Visibility = host.Manage ? Visibility.Visible : Visibility.Collapsed;
            Get<FrameworkElement>("tbTreeHint").Visibility = host.Manage ? Visibility.Visible : Visibility.Collapsed;
            Get<FrameworkElement>("btnApp").Visibility = !host.Manage && host.OpenApp != null ? Visibility.Visible : Visibility.Collapsed;
            if (!host.Manage) Win.Title = "RevoBIM Family Catalogue - Revit " + host.RevitYear;
            var request = Get<Button>("btnRequest");
            request.ToolTip = FcRequestUi.Tip;
            request.Click += (a, b) =>
            {
                string trouble;
                if (FcRequestUi.Open(out trouble)) Status("A new email is open in your mail program: fill in the checklist and send it.");
                else Status(trouble, true);
            };
            var dock = Get<Button>("btnDock");
            dock.Visibility = host.OpenDock != null ? Visibility.Visible : Visibility.Collapsed;
            dock.Click += (a, b) => host.OpenDock?.Invoke();
            // tags and description sit behind one button, shut to start with
            Get<Button>("btnMore").Click += (a, e) =>
            {
                var more = Get<StackPanel>("pnlMore");
                bool show = more.Visibility != Visibility.Visible;
                more.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                Get<TextBlock>("icoMore").Text = show ? "\uE70D" : "\uE76C";
            };
            // a type is a button: a click shows that type's parameters and their values, read from the family file
            Get<ItemsControl>("lstTypes").AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((a, e) =>
            {
                var pressed = e.OriginalSource as Button;
                string type = (pressed?.DataContext as FcTypeRow)?.Name;
                FcItem item = Selected().FirstOrDefault();
                if (type == null || item == null) return;
                e.Handled = true;
                try { FcTypeDialog.Show(new FcOwner(Win), item.Name, item.FullPath, type, item.Record); }
                catch (Exception err)
                {
                    FcCore.Log("type parameters: " + err);
                    Status("The type could not be read: " + err.Message, true);
                }
            }));

            // ---- window ----
            Get<Button>("btnClose").Click += (a, b) => Win.Close();
            Get<Button>("btnMin").Click += (a, b) => Win.WindowState = WindowState.Minimized;
            Get<Button>("btnMax").Click += (a, b) => Win.WindowState = Win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            Get<Button>("btnTheme").Click += (a, b) =>
            {
                settings.Theme = settings.Theme == "light" ? "dark" : "light";
                FcTheme.Apply(Win.Resources, settings.Theme);
                settings.Save();
                RebuildTree(); // the symbols and the badges carry their own brushes
                ApplyFilter();
            };
            EventHandler stateChanged = (a, b) =>
            {
                // a maximised window with its own chrome hangs over the screen edge by the resize border
                Get<FrameworkElement>("root").Margin = new Thickness(Win.WindowState == WindowState.Maximized ? 7 : 0);
                Get<Button>("btnMax").Content = Win.WindowState == WindowState.Maximized ? "" : "";
            };
            Win.StateChanged += stateChanged;
            stateChanged(null, null); // the app opens maximised: that was set before this was listening
            Win.Closing += (a, b) => OnClosing();
            Win.Activated += (a, b) => CheckForChange();
            Win.PreviewKeyDown += OnKey;

            // ---- search, sort, size, view ----
            searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            searchTimer.Tick += (a, b) => { searchTimer.Stop(); ApplyFilter(); };
            tbSearch.TextChanged += (a, b) =>
            {
                bool any = tbSearch.Text.Length > 0;
                Get<FrameworkElement>("tbSearchHint").Visibility = any ? Visibility.Collapsed : Visibility.Visible;
                Get<FrameworkElement>("btnClearSearch").Visibility = any ? Visibility.Visible : Visibility.Collapsed;
                SearchChanged(any);
                searchTimer.Stop();
                searchTimer.Start();
            };
            Get<Button>("btnClearSearch").Click += (a, b) => { tbSearch.Text = ""; tbSearch.Focus(); };

            Get<Button>("btnSort").Click += (a, b) => OpenSortMenu();
            Get<Button>("btnView").Click += (a, b) => { settings.ListView = !settings.ListView; ApplyView(); };
            WirePages();
            ApplyView();

            // ---- libraries ----
            Get<Button>("btnSettings").Click += (a, b) => OpenSettings();
            Get<Button>("btnRefresh").Click += (a, b) => { Reload(); Status(problem ?? "Library read again."); };
            if (host.OpenApp != null) Get<Button>("btnApp").Click += (a, b) => host.OpenApp();
            watchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            watchTimer.Tick += (a, b) => { watchTimer.Stop(); CheckForChange(); };

            // ---- tree ----
            tree.SelectedItemChanged += (a, b) =>
            {
                var node = tree.SelectedItem as FcNode;
                if (rebuilding || syncing || node == null) return;
                if (node.Library != null && !ReferenceEquals(node.Library, library))
                {
                    // another library: opening it rebuilds the tree, which cannot be done from inside its own event
                    FcLibrary other = node.Library;
                    Win.Dispatcher.BeginInvoke(new Action(() => Travel(() => OpenLibrary(other))));
                    return;
                }
                if (IsHere(node)) return;
                Travel(() =>
                {
                    home = node.IsHome;
                    wholeDiscipline = false;
                    scope = node.Branch.Scope;
                    ApplyFilter();
                });
            };
            // a click on the line already selected: back to that line's own page (from All Families of a discipline, say)
            tree.PreviewMouseLeftButtonUp += (a, e) =>
            {
                FcNode node = NodeAt(e.OriginalSource);
                if (node == null || !node.IsSelected || (node.Library != null && !ReferenceEquals(node.Library, library))) return;
                if (wholeDiscipline || home != node.IsHome || scope.Id() != node.Branch.Scope.Id()) Go(node.Branch.Scope, node.IsHome, false);
            };
            Get<Button>("btnNewGroup").Click += (a, b) => NewGroup(null);
            if (host.Manage)
            {
                tree.PreviewMouseRightButtonDown += (a, e) =>
                {
                    FcNode node = NodeAt(e.OriginalSource);
                    if (node != null) node.IsSelected = true;
                };
                tree.ContextMenu = NewMenu();
                tree.ContextMenuOpening += (a, e) => FillTreeMenu(tree.ContextMenu);
                tree.AllowDrop = true;
                tree.DragOver += OnTreeDragOver;
                tree.Drop += OnTreeDrop;
            }

            // ---- list ----
            list.SelectionChanged += (a, b) => ShowDetail();
            // a click on the empty space between or below the families lets go of the selection, and the drawer shuts
            list.PreviewMouseLeftButtonDown += (a, e) =>
            {
                if (list.SelectedItems.Count == 0 || ItemAt(e.OriginalSource) != null) return;
                for (var d = e.OriginalSource as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                    if (d is System.Windows.Controls.Primitives.ScrollBar) return;
                list.UnselectAll();
            };
            list.MouseDoubleClick += (a, e) =>
            {
                if (ItemAt(e.OriginalSource) == null) return;
                if (!host.Manage) LoadSelected(true);
            };
            list.ContextMenu = NewMenu();
            list.ContextMenuOpening += (a, e) =>
            {
                if (list.SelectedItems.Count == 0) { e.Handled = true; return; }
                FillListMenu(list.ContextMenu);
            };
            if (host.Manage)
            {
                list.PreviewMouseLeftButtonDown += OnListMouseDown;
                list.PreviewMouseMove += OnListMouseMove;
                list.PreviewMouseLeftButtonUp += OnListMouseUp;
            }

            // ---- the selected family ----
            Get<Button>("btnOpenFolder").Click += (a, b) =>
            {
                FcItem item = Selected().FirstOrDefault();
                if (item != null) ShowInFolder(item.FullPath);
            };
            Get<Button>("btnLoad").Click += (a, b) => LoadSelected(false);
            Get<Button>("btnPlace").Click += (a, b) => LoadSelected(true);
            if (host.Manage)
            {
                Get<Button>("btnGroup").Click += (a, b) => OpenGroupMenu(Get<Button>("btnGroup"));
                var tags = Get<TextBox>("tbTags");
                tags.LostKeyboardFocus += (a, b) => SaveTags();
                tags.KeyDown += (a, e) =>
                {
                    if (e.Key == Key.Enter) { SaveTags(); e.Handled = true; }
                };
                Get<TextBox>("tbDescription").LostKeyboardFocus += (a, b) => SaveDescription();
                var hidden = Get<CheckBox>("cbHidden");
                hidden.Click += (a, b) =>
                {
                    if (filling) return;
                    bool hide = hidden.IsChecked == true;
                    List<string> keys = SelectedKeys();
                    if (keys.Count == 0) return;
                    Commit(() => CatalogueStore.SetHidden(root, host.User, keys, hide),
                           keys.Count + (hide ? " family(ies) hidden from the Revit window." : " family(ies) shown in the Revit window again."));
                };
            }

            settings.Migrate();
            OpenLibrary(settings.StartLibrary ?? settings.Default());
            UpdateNav();
        }

        private T Get<T>(string name) where T : class
        {
            var found = Win.FindName(name) as T;
            if (found == null) throw new InvalidOperationException("Catalogue.xaml has no " + typeof(T).Name + " named " + name);
            return found;
        }

        // ---- repository and manifest -------------------------------------------------------------------

        /// <summary>Opens a library on its start page: its repository is found, watched and read.</summary>
        private void OpenLibrary(FcLibrary lib)
        {
            // A folder Desktop Connector syncs is kept as its link ("Autodesk Forma://Account/Project/..."), the same for
            // every user; the local folder behind it is worked out on each PC. A local path into a Desktop Connector
            // workspace, picked or typed or saved by an earlier version, becomes the link here.
            library = lib;
            root = AccLink.Resolve(lib?.Path);
            link = AccLink.ToLink(root);
            string keep = link ?? root;
            if (lib != null && link != null && !string.Equals(lib.Path, keep, StringComparison.Ordinal))
            {
                lib.Path = keep;
                settings.Save();
            }
            scope = new FcScope();
            home = true;
            wholeDiscipline = false;
            treeBuilt = false;
            list.UnselectAll();
            Watch();
            Reload();
            FcCore.Log("library '" + (lib?.Name ?? "") + "' | repository '" + root + "' | families " + manifest.Families.Count + " | groups " + manifest.Groups.Count
                       + (problem == null ? "" : " | " + problem) + " | host " + (host.Manage ? "app" : "Revit " + host.RevitYear));
            Status(problem ?? Summary());
        }
        private string Summary()
        {
            List<FamilyRecord> shown = Visible().ToList();
            int groups = host.Manage ? manifest.Groups.Count
                : shown.Select(FcCore.GroupOf).Where(g => g != FcCore.Ungrouped).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            int hidden = host.Manage ? manifest.Families.Count(f => f.Hidden) : 0;
            return shown.Count + (shown.Count == 1 ? " family" : " families")
                   + (groups == 0 ? (host.Manage ? ", no groups yet" : "") : " in " + groups + (groups == 1 ? " group" : " groups"))
                   + (hidden > 0 ? ", " + hidden + " hidden from Revit" : "") + ".";
        }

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
                FileSystemEventHandler changed = (a, b) => Win.Dispatcher.BeginInvoke(new Action(() => { watchTimer.Stop(); watchTimer.Start(); }));
                watcher.Changed += changed;
                watcher.Created += changed;
                watcher.Renamed += (a, b) => changed(a, b);
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception err)
            {
                FcCore.Log("watcher not started: " + err.Message); // a refresh on activation still catches changes
            }
        }

        /// <summary>A harvest (or an edit from another PC) rewrote the manifest: read it again.</summary>
        private void CheckForChange()
        {
            if (root.Length == 0) return;
            DateTime stamp = CatalogueStore.ManifestStamp(root);
            if (stamp == loadedStamp) return;
            Reload();
            Status(problem ?? "The repository changed: list refreshed. " + Summary());
        }

        public void Reload()
        {
            problem = null;
            try
            {
                if (root.Length == 0)
                {
                    manifest = new Manifest();
                    problem = library == null ? "No library yet. Open Settings (top left) and add your family repository."
                                              : "The library " + library.Name + " has no repository folder. Open Settings (top left) and choose one.";
                }
                else if (!Directory.Exists(root))
                {
                    manifest = new Manifest();
                    problem = link != null
                        ? "The repository of " + library.Name + " is not on this PC yet. In Desktop Connector, select the project so it syncs, then press Refresh. Looked in: " + root
                        : "The repository folder was not found: " + root;
                }
                else if (!CatalogueStore.HasManifest(root))
                {
                    manifest = new Manifest();
                    problem = "This folder has no manifest.json yet. Run Family Harvester in the container model to publish families into it.";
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
                FcCore.Log("load failed: " + err);
            }
            loadedStamp = root.Length == 0 ? DateTime.MinValue : CatalogueStore.ManifestStamp(root);
            AfterLoad();
        }

        private void AfterLoad()
        {
            haystacks.Clear();
            foreach (FamilyRecord r in manifest.Families) haystacks[r] = FcQuery.Haystack(r);
            RebuildTree();
            ApplyFilter();

            string when = "";
            DateTime harvested;
            if (DateTime.TryParse(manifest.HarvestedOn, null, System.Globalization.DateTimeStyles.RoundtripKind, out harvested))
                when = "Harvested " + harvested.ToLocalTime().ToString("d MMM yyyy HH:mm") + " from " + manifest.SourceModel;
            Get<TextBlock>("tbManifest").Text = when;
        }

        /// <summary>One edit of the manifest, then the window redrawn from what was saved.</summary>
        private void Commit(Func<Manifest> edit, string done)
        {
            try
            {
                manifest = edit();
                loadedStamp = CatalogueStore.ManifestStamp(root);
                AfterLoad();
                Status(done);
                FcCore.Log("edit: " + done);
            }
            catch (Exception err)
            {
                FcCore.Log("edit failed: " + err);
                Status("Not saved: " + err.Message, true);
                Reload();
            }
        }

        private IEnumerable<FamilyRecord> Visible()
        {
            return host.Manage ? manifest.Families : manifest.Families.Where(f => !f.Hidden);
        }

        // ---- tree --------------------------------------------------------------------------------------

        private void RebuildTree()
        {
            var open = new HashSet<string>();
            Walk(nodes, n => { if (n.IsExpanded) open.Add(n.Key); });

            // Home, then every library under its own heading. The open library's heading holds its groups and
            // disciplines; another library's heading opens that library.
            List<FamilyRecord> families = Visible().ToList();
            var built = new List<FcNode>
            {
                new FcNode
                {
                    Branch = new FcBranch { Label = "Home", Scope = new FcScope() }, IsHome = true, IsTop = true, Library = settings.Default(), Key = "home",
                    HideCount = true, Weight = FontWeights.Bold, FontSize = 14,
                    Icon = FcIcons.Shape(FcIcons.Home), IconBrush = FcTheme.Brush(Win, "bOrange"), IconSize = 15,
                },
            };
            foreach (FcLibrary lib in settings.Libraries)
            {
                bool active = ReferenceEquals(lib, library);
                var head = new FcNode
                {
                    Branch = new FcBranch { Label = lib.Name, Count = active ? families.Count : 0, Scope = new FcScope() },
                    IsHome = true, Library = lib, Key = "library|" + lib.Name, HideCount = !active, Weight = FontWeights.Bold, FontSize = 14,
                    Icon = FcIcons.Shape(FcIcons.Library), IconBrush = FcTheme.Brush(Win, active ? "bBlue" : "bMuted"), IconSize = 15, Logo = LogoOf(lib),
                };
                if (active)
                    foreach (FcBranch branch in FcTree.Build(families, manifest.Groups, host.Manage)) head.Children.Add(MakeNode(branch, head, 0));
                built.Add(head);
            }

            // somewhere that no longer holds anything (its group was deleted, its last family moved): back to the start page
            if (!home && (scope.Group != null || scope.Discipline != null) && !families.Any(scope.Holds))
            {
                scope = new FcScope();
                home = true;
                wholeDiscipline = false;
            }
            FcNode pick = null;
            Walk(built, n =>
            {
                // the open library shows what is in it; inside it, each group is open on its disciplines the first time
                if (n.Library != null) n.IsExpanded = !n.IsTop && ReferenceEquals(n.Library, library);
                else n.IsExpanded = treeBuilt ? open.Contains(n.Key) : n.Branch.IsGroup;
                if (pick == null && IsHere(n)) pick = n;
            });
            for (FcNode up = pick?.Parent; up != null; up = up.Parent) up.IsExpanded = true;
            if (pick != null) pick.IsSelected = true;

            rebuilding = true;
            nodes = built;
            tree.ItemsSource = nodes;
            rebuilding = false;
            treeBuilt = true;
        }

        private FcNode MakeNode(FcBranch branch, FcNode parent, int depth)
        {
            var node = new FcNode { Branch = branch, Parent = parent, Key = branch.Scope.Id(), Weight = depth == 0 ? FontWeights.SemiBold : FontWeights.Normal };
            FcScope s = branch.Scope;
            if (s.Category != null)
            {
                node.Icon = FcIcons.Shape(FcIcons.Category(s.Category));
                node.IconBrush = FcTheme.Brush(Win, "bMuted");
            }
            else if (s.System == true)
            {
                node.Icon = FcIcons.Shape(FcIcons.Folder);
                node.IconBrush = FcTheme.Brush(Win, "bMuted");
            }
            else if (s.Discipline != null)
            {
                // a discipline reads as it does in Transfer Single: its symbol, in bold
                KeyValuePair<string, string> icon = FcIcons.Discipline(s.Discipline);
                node.Icon = FcIcons.Shape(icon.Key);
                node.IconBrush = FcTheme.Brush(Win, icon.Value);
                node.IconSize = 15;
                node.Weight = FontWeights.Bold;
                node.FontSize = 14;
            }
            else
            {
                node.Icon = FcIcons.Shape(s.Group != null ? FcIcons.Group : FcIcons.All);
                node.IconBrush = FcTheme.Brush(Win, s.Group != null ? "bMuted" : "bBlue");
            }
            foreach (FcBranch child in branch.Children) node.Children.Add(MakeNode(child, node, depth + 1));
            return node;
        }
        private static void Walk(IEnumerable<FcNode> from, Action<FcNode> visit)
        {
            foreach (FcNode n in from)
            {
                visit(n);
                Walk(n.Children, visit);
            }
        }

        private static FcNode NodeAt(object source)
        {
            for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                var item = d as TreeViewItem;
                if (item != null) return item.DataContext as FcNode;
            }
            return null;
        }

        private static FcItem ItemAt(object source)
        {
            for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                var item = d as ListBoxItem;
                if (item != null) return item.DataContext as FcItem;
            }
            return null;
        }

        // ---- the list ----------------------------------------------------------------------------------

        private void ApplyView()
        {
            bool rows = settings.ListView;
            list.ItemTemplate = (DataTemplate)Win.FindResource(rows ? "RowTemplate" : "CardTemplate");
            list.ItemsPanel = (ItemsPanelTemplate)Win.FindResource(rows ? "RowPanel" : "CardPanel");
            list.ItemContainerStyle = (Style)Win.FindResource(rows ? "RowItem" : "CardItem");
            var tiles = Get<ListBox>("lstTiles");
            tiles.ItemTemplate = (DataTemplate)Win.FindResource(rows ? "TileRowTemplate" : "TileTemplate");
            tiles.ItemsPanel = (ItemsPanelTemplate)Win.FindResource(rows ? "RowPanel" : "CardPanel");
            tiles.ItemContainerStyle = (Style)Win.FindResource(rows ? "TileRowItem" : "TileItem");
            Get<Button>("btnView").Content = rows ? "Grid" : "List";
            Get<Button>("btnSort").Content = settings.Sort + "  ▾";
            ApplySize();
        }

        private void ApplyFilter()
        {
            List<string> keep = SelectedKeys();
            Func<string, bool> test = FcQuery.Parse(tbSearch.Text);

            // a search always lists families: from the start page it looks through everything, elsewhere through what is open
            FcPage page = test != null ? FcPage.Families : PageNow();
            FcScope look = home ? new FcScope() : scope;
            List<FamilyRecord> inScope = Visible().Where(look.Holds).ToList();
            IEnumerable<FamilyRecord> found = test == null ? inScope : inScope.Where(f => test(haystacks[f]));
            List<FcItem> items = page == FcPage.Families ? FcQuery.Sort(found, settings.Sort).Select(MakeItem).ToList() : new List<FcItem>();
            if (test != null)
            {
                List<string> words = FcQuery.Words(tbSearch.Text);
                foreach (FcItem item in items) item.Match = FcQuery.TypeHit(item.Record, words);
            }

            list.ItemsSource = items;
            foreach (FcItem item in items)
                if (keep.Contains(item.Key)) list.SelectedItems.Add(item);

            ShowPage(page, look, inScope);
            if (page == FcPage.Families)
                Get<TextBlock>("tbCount").Text = test == null
                    ? items.Count + (items.Count == 1 ? " family" : " families")
                    : items.Count + " of " + inScope.Count + " match";

            var empty = Get<TextBlock>("tbEmpty");
            empty.Visibility = page == FcPage.Families && items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (items.Count == 0)
                empty.Text = problem ?? (test != null ? "Nothing here matches \"" + tbSearch.Text.Trim() + "\"."
                    : host.Manage ? "No families here yet. Drag families onto this group, or select them and use Move to group."
                    : "No families here.");

            ShowDetail();
            QueueThumbnails(items);
        }

        private FcItem MakeItem(FamilyRecord r)
        {
            int year = FcCore.YearOf(r);
            var item = new FcItem
            {
                Record = r,
                Key = FcCore.Key(r),
                FullPath = Path.Combine(root, r.RelativePath ?? ""),
                Name = r.Name,
                Category = FcCore.CategoryOf(r),
                GroupLabel = FcCore.GroupOf(r),
                YearLabel = year > 0 ? "Revit " + year : "Revit ?",
                VersionLabel = string.IsNullOrEmpty(r.Version) ? "" : "v" + r.Version,
            };

            int types = r.Types == null ? 0 : r.Types.Count;
            item.Tip = r.Name + "\n" + FcCore.DisciplineOf(r) + "  /  " + item.Category + "\n" + types + (types == 1 ? " type" : " types")
                       + (string.IsNullOrWhiteSpace(r.Description) ? "" : "\n\n" + r.Description.Trim());

            if (host.Manage)
            {
                if (r.Hidden) Mark(item, "Hidden", "#7A8390");
            }
            else if (year > host.RevitYear)
            {
                Mark(item, "Needs " + year, "#D9534F");
                item.Loadable = false;
                item.Opacity = 0.5;
                item.Tip += "\n\nBuilt in Revit " + year + ": it cannot be loaded into Revit " + host.RevitYear + ".";
            }
            else if (inProject.Contains(r.Name ?? ""))
            {
                Mark(item, "In project", "#3FA75A");
            }

            ImageSource known;
            if (images.TryGetValue(ImageKey(item), out known))
            {
                List<FcTypeRow> knownSymbols;
                if (symbolSets.TryGetValue(ImageKey(item), out knownSymbols)) item.Symbols = knownSymbols;
                item.Image = known;
                item.Placeholder = known == null ? "No preview" : "";
            }
            return item;
        }

        private static void Mark(FcItem item, string text, string colour)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour));
            brush.Freeze();
            item.Badge = text;
            item.BadgeBrush = brush;
            item.BadgeVisibility = Visibility.Visible;
        }

        private static string ImageKey(FcItem item) { return item.FullPath + "|" + item.Record.Version + "|" + item.Record.PublishedOn; }

        /// <summary>
        /// The images come out of the family files themselves (the preview Revit stores, which the Harvester made clean),
        /// three at a time off the UI thread, and are cached per user so a synced repository is only read once.
        /// </summary>
        private void QueueThumbnails(List<FcItem> items)
        {
            foreach (FcItem item in items)
            {
                if (images.ContainsKey(ImageKey(item))) continue;
                FcItem it = item;
                string key = ImageKey(it);
                Interlocked.Increment(ref pending);
                Task.Run(async () =>
                {
                    ImageSource image = null;
                    string note = "No preview";
                    var symbols = new List<FcTypeRow>();
                    await gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        // the first few 2D type images, for the strip beside the picture (most families have none: one folder check)
                        string typeFolder = PathRules.TypeImageFolder(it.Record.Id);
                        if (typeFolder != null && Directory.Exists(Path.Combine(root, typeFolder)))
                            foreach (string type in it.Record.Types ?? new List<string>())
                            {
                                if (symbols.Count >= CardSymbols) break;
                                ImageSource picture = FcThumbs.TypeImage(root, it.Record.Id, type);
                                if (picture != null) symbols.Add(new FcTypeRow { Name = type, Image = picture });
                            }
                        if (!File.Exists(it.FullPath)) note = "File missing";
                        else
                        {
                            // the Harvester's 256 px image when the family has one, else the 128 px preview inside the family
                            string sharp = PathRules.ThumbPathFor(it.Record.Id);
                            if (sharp != null) sharp = Path.Combine(root, sharp);
                            if (sharp != null && File.Exists(sharp))
                            {
                                try { image = Decode(File.ReadAllBytes(sharp)); }
                                catch (Exception err) { FcCore.Log("catalogue image '" + sharp + "': " + err.Message); }
                            }
                            if (image == null)
                            {
                                byte[] png = RfaFile.CachedPreview(it.FullPath);
                                if (png != null) image = Decode(png);
                            }
                        }
                    }
                    catch (Exception err)
                    {
                        FcCore.Log("thumbnail '" + it.FullPath + "': " + err.Message);
                    }
                    finally
                    {
                        gate.Release();
                    }

                    try
                    {
                        await Win.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            // a missing file is asked again on the next refresh; everything else is settled
                            if (note != "File missing") images[key] = image;
                            symbolSets[key] = symbols;
                            it.Symbols = symbols;
                            it.Image = image;
                            it.Placeholder = image == null ? note : "";
                            if (list.SelectedItems.Count == 1 && ReferenceEquals(list.SelectedItem, it)) Get<Image>("imgDetail").Source = image;
                        }));
                    }
                    catch (Exception)
                    {
                        // the window closed while this was reading
                    }
                    finally
                    {
                        Interlocked.Decrement(ref pending);
                    }
                });
            }
        }

        private static ImageSource Decode(byte[] png)
        {
            var image = new BitmapImage();
            using (var ms = new MemoryStream(png))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = ms;
                image.EndInit();
            }
            image.Freeze();
            return image;
        }

        private List<FcItem> Selected() { return list.SelectedItems.Cast<FcItem>().ToList(); }
        private List<string> SelectedKeys() { return list.SelectedItems.Cast<FcItem>().Select(i => i.Key).ToList(); }

        // ---- the selected family -----------------------------------------------------------------------

        private void ShowDetail()
        {
            filling = true;
            try
            {
                List<FcItem> sel = Selected();
                FcItem one = sel.Count == 1 ? sel[0] : null;

                Get<Image>("imgDetail").Source = one?.Image;
                Get<FrameworkElement>("pnlFacts").Visibility = one != null ? Visibility.Visible : Visibility.Collapsed;
                Get<FrameworkElement>("pnlManage").IsEnabled = sel.Count > 0;

                var name = Get<TextBlock>("tbDName");
                var sub = Get<TextBlock>("tbDSub");
                if (sel.Count == 0)
                {
                    name.Text = "No family selected";
                    sub.Text = host.Manage ? "Select a family to see it and file it. Ctrl or Shift selects several."
                                           : "Select a family to load it. Ctrl or Shift selects several.";
                }
                else if (one != null)
                {
                    FamilyRecord r = one.Record;
                    name.Text = r.Name;
                    sub.Text = FcCore.DisciplineOf(r) + "  /  " + one.Category;
                    Get<TextBlock>("tbDYear").Text = one.YearLabel;
                    Get<TextBlock>("tbDVersion").Text = r.Version ?? "";
                    Get<TextBlock>("tbDGroup").Text = one.GroupLabel;
                    Get<TextBlock>("tbDDiscipline").Text = FcCore.DisciplineOf(r) + (r.SystemFamily ? "  (" + PathRules.SystemFolder + ")" : "");
                    Get<TextBlock>("tbDCategory").Text = one.Category;
                    DateTime when = FcCore.PublishedOf(r);
                    Get<TextBlock>("tbDPublished").Text = (when == DateTime.MinValue ? "" : when.ToLocalTime().ToString("d MMM yyyy HH:mm"))
                                                          + (string.IsNullOrEmpty(r.PublishedBy) ? "" : "\nby " + r.PublishedBy);
                    Get<TextBlock>("tbDSource").Text = r.SourceModel ?? "";
                    Get<TextBlock>("tbDSize").Text = (r.SizeBytes / 1048576.0).ToString("0.0") + " MB";
                    Get<TextBlock>("tbDTags").Text = r.Tags == null || r.Tags.Count == 0 ? "none" : string.Join(", ", r.Tags);
                    var description = Get<TextBlock>("tbDDescription");
                    description.Text = r.Description ?? "";
                    description.Visibility = host.Manage || string.IsNullOrWhiteSpace(r.Description) ? Visibility.Collapsed : Visibility.Visible;
                    List<string> types = r.Types ?? new List<string>();
                    Get<TextBlock>("tbTypesCaption").Text = "TYPES (" + types.Count + ")";
                    List<FcTypeRow> typeRows = FcTypeRow.Of(r, one.FullPath);
                    Get<ItemsControl>("lstTypes").ItemsSource = typeRows;   // each with its 2D image, when the Harvester made one
                    // beside the picture: up to four of those images, the family's symbology at a glance
                    List<FcTypeRow> symbols = typeRows.Where(x => x.Image != null).Take(4).ToList();
                    var strip = Get<ItemsControl>("lstSymbols");
                    strip.ItemsSource = symbols;
                    strip.Visibility = symbols.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                else
                {
                    name.Text = sel.Count + " families selected";
                    sub.Text = string.Join(", ", sel.Select(i => i.Category).Distinct(StringComparer.OrdinalIgnoreCase).Take(4));
                }

                if (host.Manage)
                {
                    List<string> groups = sel.Select(i => i.GroupLabel).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    Get<Button>("btnGroup").Content = (groups.Count == 0 ? FcCore.Ungrouped : groups.Count == 1 ? groups[0] : "Several groups") + "  ▾";
                    Get<TextBlock>("tbTagsCaption").Text = sel.Count > 1 ? "ADD TAGS TO ALL " + sel.Count : "TAGS";
                    Get<TextBox>("tbTags").Text = one == null || one.Record.Tags == null ? "" : string.Join(", ", one.Record.Tags);
                    var description = Get<TextBox>("tbDescription");
                    description.Text = one?.Record.Description ?? "";
                    description.IsEnabled = one != null;
                    var hidden = Get<CheckBox>("cbHidden");
                    int hiddenCount = sel.Count(i => i.Record.Hidden);
                    hidden.IsChecked = sel.Count == 0 || hiddenCount == 0 ? false : hiddenCount == sel.Count ? (bool?)true : null;
                }
                else
                {
                    List<FcItem> ok = sel.Where(i => i.Loadable).ToList();
                    Get<Button>("btnLoad").IsEnabled = ok.Count > 0;
                    Get<Button>("btnLoad").Content = ok.Count > 1 ? "Load " + ok.Count + " families into project" : "Load into project";
                    Get<Button>("btnPlace").IsEnabled = ok.Count > 0;
                    var note = Get<TextBlock>("tbPullNote");
                    int blocked = sel.Count - ok.Count;
                    note.Visibility = blocked > 0 ? Visibility.Visible : Visibility.Collapsed;
                    note.Text = blocked == 0 ? "" : blocked + (blocked == 1 ? " selected family is" : " selected families are")
                                                    + " built in a later Revit than " + host.RevitYear + " and cannot be loaded here.";
                }
            }
            finally
            {
                filling = false;
            }
            // the drawer is shut while nothing is selected and slides out with the first family picked
            SetDrawer(list.SelectedItems.Count > 0);
        }

        private void SaveTags()
        {
            if (filling || !host.Manage) return;
            List<FcItem> sel = Selected();
            if (sel.Count == 0) return;
            List<string> tags = CatalogueStore.ParseTags(Get<TextBox>("tbTags").Text);
            List<string> keys = sel.Select(i => i.Key).ToList();

            if (sel.Count == 1)
            {
                List<string> now = sel[0].Record.Tags ?? new List<string>();
                if (now.SequenceEqual(tags, StringComparer.Ordinal)) return;
                Commit(() => CatalogueStore.SetTags(root, host.User, keys, tags, true), "Tags saved for " + sel[0].Name + ".");
            }
            else if (tags.Count > 0)
            {
                Commit(() => CatalogueStore.SetTags(root, host.User, keys, tags, false), "Tag(s) " + string.Join(", ", tags) + " added to " + keys.Count + " families.");
            }
        }

        private void SaveDescription()
        {
            if (filling || !host.Manage) return;
            List<FcItem> sel = Selected();
            if (sel.Count != 1) return;
            string text = Get<TextBox>("tbDescription").Text.Trim();
            if (text == (sel[0].Record.Description ?? "").Trim()) return;
            List<string> keys = sel.Select(i => i.Key).ToList();
            Commit(() => CatalogueStore.SetDescription(root, host.User, keys, text), "Description saved for " + sel[0].Name + ".");
        }

        private void LoadSelected(bool place)
        {
            if (host.Load == null) return;
            List<FamilyRecord> records = Selected().Where(i => i.Loadable).Select(i => i.Record).ToList();
            if (records.Count == 0) return;
            Status("Loading " + records.Count + (records.Count == 1 ? " family..." : " families..."));
            host.Load(records, place);
        }

        // ---- menus -------------------------------------------------------------------------------------

        /// <summary>A menu that carries the window's styles and palette (a menu is not in the window's own tree).</summary>
        private ContextMenu NewMenu()
        {
            var menu = new ContextMenu();
            menu.Resources.MergedDictionaries.Add(Win.Resources);
            return menu;
        }

        private static MenuItem Entry(string text, Action run, bool enabled = true, bool ticked = false)
        {
            var entry = new MenuItem { Header = text, IsEnabled = enabled, IsChecked = ticked };
            if (run != null) entry.Click += (a, b) => run();
            return entry;
        }

        private void OpenUnder(ContextMenu menu, FrameworkElement button)
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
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
                    settings.Sort = s;
                    ApplyView();
                    ApplyFilter();
                }, true, s == settings.Sort));
            }
            OpenUnder(menu, Get<Button>("btnSort"));
        }

        private void AddGroupEntries(ItemCollection into)
        {
            List<string> current = Selected().Select(i => i.GroupLabel).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (string g in manifest.Groups.Concat(new[] { FcCore.Ungrouped }))
            {
                string group = g;
                into.Add(Entry(group, () => MoveSelectedTo(group), true, current.Count == 1 && string.Equals(current[0], group, StringComparison.OrdinalIgnoreCase)));
            }
            into.Add(new Separator());
            into.Add(Entry("New group...", () => NewGroup(SelectedKeys())));
        }

        private void OpenGroupMenu(FrameworkElement button)
        {
            if (list.SelectedItems.Count == 0) return;
            ContextMenu menu = NewMenu();
            AddGroupEntries(menu.Items);
            OpenUnder(menu, button);
        }

        private void MoveSelectedTo(string group)
        {
            List<string> keys = SelectedKeys();
            if (keys.Count == 0) return;
            Commit(() => CatalogueStore.SetGroup(root, host.User, keys, group), keys.Count + (keys.Count == 1 ? " family" : " families") + " moved to " + group + ".");
        }

        private void FillListMenu(ContextMenu menu)
        {
            menu.Items.Clear();
            List<FcItem> sel = Selected();
            if (host.Manage)
            {
                var move = new MenuItem { Header = "Move to group" };
                AddGroupEntries(move.Items);
                menu.Items.Add(move);
                bool allHidden = sel.All(i => i.Record.Hidden);
                List<string> keys = sel.Select(i => i.Key).ToList();
                menu.Items.Add(Entry(allHidden ? "Show in the Revit window" : "Hide from the Revit window", () =>
                    Commit(() => CatalogueStore.SetHidden(root, host.User, keys, !allHidden),
                           keys.Count + (allHidden ? " family(ies) shown in the Revit window again." : " family(ies) hidden from the Revit window."))));
            }
            else
            {
                bool any = sel.Any(i => i.Loadable);
                menu.Items.Add(Entry("Load and place", () => LoadSelected(true), any));
                menu.Items.Add(Entry("Load into project", () => LoadSelected(false), any));
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(Entry("Show the file in its folder", () => ShowInFolder(sel[0].FullPath)));
            menu.Items.Add(Entry("Copy name", () =>
            {
                try { Clipboard.SetText(string.Join(Environment.NewLine, sel.Select(i => i.Name))); }
                catch (Exception) { /* the clipboard is busy */ }
            }));
        }

        private void FillTreeMenu(ContextMenu menu)
        {
            menu.Items.Clear();
            var node = tree.SelectedItem as FcNode;
            string group = node != null && node.Branch.IsGroup ? node.Branch.Label : null;
            if (node != null && node.Library != null && !node.IsTop)
            {
                menu.Items.Add(Entry("Library settings...", OpenSettings));
                menu.Items.Add(new Separator());
            }
            if (group != null)
            {
                int at = manifest.Groups.FindIndex(g => string.Equals(g, group, StringComparison.OrdinalIgnoreCase));
                menu.Items.Add(Entry("Rename group...", () => RenameGroup(group)));
                menu.Items.Add(Entry("Move up", () => Commit(() => CatalogueStore.MoveGroup(root, host.User, group, -1), group + " moved up."), at > 0));
                menu.Items.Add(Entry("Move down", () => Commit(() => CatalogueStore.MoveGroup(root, host.User, group, 1), group + " moved down."),
                                     at >= 0 && at < manifest.Groups.Count - 1));
                menu.Items.Add(Entry("Delete group...", () => DeleteGroup(group, node.Branch.Count)));
                menu.Items.Add(new Separator());
            }
            string target = node?.Branch.Scope.Group;
            int selected = list.SelectedItems.Count;
            if (target != null && selected > 0)
            {
                menu.Items.Add(Entry("Move the " + selected + " selected here", () => MoveSelectedTo(target)));
                menu.Items.Add(new Separator());
            }
            menu.Items.Add(Entry("New group...", () => NewGroup(null)));
        }

        // ---- groups ------------------------------------------------------------------------------------

        private bool Editable()
        {
            if (problem == null) return true;
            Status(problem, true);
            return false;
        }

        private string AskGroupName(string title, string initial)
        {
            string name = FcDialogs.Prompt(Win, title, "Group name", initial);
            if (name == null) return null;
            if (string.Equals(name, FcCore.Ungrouped, StringComparison.OrdinalIgnoreCase) || name == "All families")
            {
                Status("\"" + name + "\" is a name the catalogue uses itself. Choose another.", true);
                return null;
            }
            if (manifest.Groups.Contains(name, StringComparer.OrdinalIgnoreCase) && !string.Equals(name, initial, StringComparison.OrdinalIgnoreCase))
            {
                Status("There is already a group called " + name + ".", true);
                return null;
            }
            return name;
        }

        /// <summary>Makes a group; with keys, files those families in it straight away.</summary>
        private void NewGroup(List<string> keys)
        {
            if (!Editable()) return;
            string name = AskGroupName("New group", "");
            if (name == null) return;
            if (keys != null && keys.Count > 0)
                Commit(() => CatalogueStore.SetGroup(root, host.User, keys, name), "Group " + name + " made with " + keys.Count + " family(ies).");
            else
                Commit(() => CatalogueStore.AddGroup(root, host.User, name), "Group " + name + " made. Drag families onto it, or select them and use Move to group.");
        }

        private void RenameGroup(string group)
        {
            string name = AskGroupName("Rename group", group);
            if (name == null || name == group) return;
            if (string.Equals(scope.Group, group, StringComparison.OrdinalIgnoreCase)) scope.Group = name;
            Commit(() => CatalogueStore.RenameGroup(root, host.User, group, name), "Group " + group + " renamed to " + name + ".");
        }

        private void DeleteGroup(string group, int count)
        {
            string text = count == 0 ? "Delete the empty group " + group + "?"
                : "Delete the group " + group + "? Its " + count + " family(ies) go back to " + FcCore.Ungrouped + ". No family file is touched.";
            if (!FcDialogs.Confirm(Win, "Delete group", text, "Delete")) return;
            Commit(() => CatalogueStore.DeleteGroup(root, host.User, group), "Group " + group + " deleted.");
        }

        // ---- drag families onto a group ----------------------------------------------------------------

        private void OnListMouseDown(object sender, MouseButtonEventArgs e)
        {
            dragStart = e.GetPosition(list);
            dragItem = ItemAt(e.OriginalSource);
            clickPending = null;
            // a plain click on one of several selected families would drop the others before a drag could start:
            // hold the selection, and reduce it on mouse up if no drag happened
            if (dragItem != null && Keyboard.Modifiers == ModifierKeys.None && list.SelectedItems.Count > 1 && list.SelectedItems.Contains(dragItem))
            {
                clickPending = dragItem;
                e.Handled = true;
            }
        }

        private void OnListMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || dragItem == null) return;
            Point now = e.GetPosition(list);
            if (Math.Abs(now.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(now.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            if (!list.SelectedItems.Contains(dragItem)) list.SelectedItem = dragItem;
            string[] keys = SelectedKeys().ToArray();
            dragItem = null;
            clickPending = null;
            if (keys.Length == 0) return;
            try { DragDrop.DoDragDrop(list, new DataObject(DragFormat, keys), DragDropEffects.Move); }
            catch (Exception err) { FcCore.Log("drag: " + err.Message); }
        }

        private void OnListMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (clickPending != null) list.SelectedItem = clickPending;
            clickPending = null;
            dragItem = null;
        }

        private void OnTreeDragOver(object sender, DragEventArgs e)
        {
            FcNode node = NodeAt(e.OriginalSource);
            bool ok = e.Data.GetDataPresent(DragFormat) && node != null && node.Branch.Scope.Group != null;
            e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnTreeDrop(object sender, DragEventArgs e)
        {
            FcNode node = NodeAt(e.OriginalSource);
            var keys = e.Data.GetData(DragFormat) as string[];
            e.Handled = true;
            if (node == null || keys == null || keys.Length == 0 || node.Branch.Scope.Group == null) return;
            string group = node.Branch.Scope.Group;
            Commit(() => CatalogueStore.SetGroup(root, host.User, keys, group), keys.Length + (keys.Length == 1 ? " family" : " families") + " moved to " + group + ".");
        }

        // ---- the rest ----------------------------------------------------------------------------------

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                tbSearch.Focus();
                tbSearch.SelectAll();
                e.Handled = true;
            }
            else if (((e.Key == Key.System ? e.SystemKey : e.Key) == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt)
                     || (e.Key == Key.Back && !(Keyboard.FocusedElement is TextBox)))
            {
                Back();
                e.Handled = true;
            }
            else if ((e.Key == Key.System ? e.SystemKey : e.Key) == Key.Right && Keyboard.Modifiers == ModifierKeys.Alt)
            {
                Forward();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && list.SelectedItems.Count > 0 && !(Keyboard.FocusedElement is TextBox))
            {
                list.UnselectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.F5)
            {
                Reload();
                Status(problem ?? "Library read again.");
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && tbSearch.IsKeyboardFocused && tbSearch.Text.Length > 0)
            {
                tbSearch.Text = "";
                e.Handled = true;
            }
            else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && !(Keyboard.FocusedElement is TextBox))
            {
                list.SelectAll();
                e.Handled = true;
            }
        }

        private void OnClosing()
        {
            try
            {
                if (watcher != null) watcher.Dispose();
                if (Win.WindowState == WindowState.Normal)
                {
                    settings.Width = Win.ActualWidth;
                    settings.Height = Win.ActualHeight;
                }
                // minimised at the time: the state it will come back to is not known here, so the last answer stands
                if (host.Manage && Win.WindowState != WindowState.Minimized) settings.AppWindowed = Win.WindowState == WindowState.Normal;
                if (settings.Transient) return;
                // what the other host saved meanwhile stays: only this window's own choices are written over it
                // (the libraries are saved as they are changed, in Settings, so they are not written here)
                FcSettings fresh = FcSettings.Load();
                fresh.Theme = settings.Theme;
                fresh.CardSize = settings.CardSize;
                fresh.Sort = settings.Sort;
                fresh.ListView = settings.ListView;
                fresh.RowSize = settings.RowSize;
                fresh.LeftCollapsed = settings.LeftCollapsed;
                fresh.Width = settings.Width;
                fresh.Height = settings.Height;
                fresh.AppWindowed = settings.AppWindowed;

                fresh.Save();
            }
            catch (Exception err)
            {
                FcCore.Log("closing: " + err.Message);
            }
        }

        public void Status(string text, bool bad = false)
        {
            var status = Get<TextBlock>("tbStatus");
            status.Text = text ?? "";
            status.SetResourceReference(TextBlock.ForegroundProperty, bad ? "bOrange" : "bText");
        }

        /// <summary>Revit only: the families the open project already holds, shown as "In project" on their cards.</summary>
        public void SetInProject(IEnumerable<string> names)
        {
            var next = new HashSet<string>(names ?? new string[0], StringComparer.OrdinalIgnoreCase);
            if (next.SetEquals(inProject)) return; // nothing changed: leave the list (and where it is scrolled to) alone
            inProject = next;
            ApplyFilter();
        }

        private static void OpenFolder(string folder)
        {
            try
            {
                if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
                    Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            }
            catch (Exception err)
            {
                FcCore.Log("open folder: " + err.Message);
            }
        }

        private void ShowInFolder(string file)
        {
            try
            {
                if (File.Exists(file)) Process.Start("explorer.exe", "/select,\"" + file + "\"");
                else Status("The file is not in the repository: " + file, true);
            }
            catch (Exception err)
            {
                FcCore.Log("show in folder: " + err.Message);
            }
        }
    }
}
