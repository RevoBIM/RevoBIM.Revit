using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.UI.Events;
using RevoBIM.Tools.FamilyCatalogue;
using RevoBIM.Tools.FamilyViewer;
using RevoBIM.UI.FamilyCatalogue;

using Border = System.Windows.Controls.Border;

namespace RevoBIM.UI.FamilyViewer
{
    /// <summary>
    /// The Family Viewer laid out the way the docked Family Catalogue is: the disciplines as a row of symbols, the
    /// families under their discipline and category headings (the catalogue's own symbols, colours and order), a bar that
    /// says in words which scope the list is, a details window behind each picture, Ctrl + wheel sizing, and the debug
    /// switch with its timings.
    /// </summary>
    public sealed partial class FvWindow
    {
        private static readonly StringComparer NoCase = StringComparer.OrdinalIgnoreCase;

        /// <summary>The discipline shown; null for all of them.</summary>
        private string disciplineFilter;
        /// <summary>Discipline headings the user shut (they start open).</summary>
        private readonly HashSet<string> headShut = new HashSet<string>(NoCase);
        /// <summary>Categories whose open state the user flipped from what the list gives them (shut; open while searching or after Expand all).</summary>
        private readonly HashSet<string> catFlipped = new HashSet<string>(NoCase);
        private bool catsOpen;
        private bool? lastOpenByDefault;
        private readonly Dictionary<string, Geometry> shapes = new Dictionary<string, Geometry>();
        private int categoriesShown;

        // ---- timings, for the debug line and the report
        private long readMs, rebuildMs, previewMs;
        private int previewBatches;
        private DateTime previewStarted;
        /// <summary>The size the cached previews were made at: a larger one asked for later has them made again.</summary>
        private int previewsAt;
        private DispatcherTimer saveTimer;
        /// <summary>The view on screen when it is no longer the one the list was read from (scope: active view).</summary>
        private string viewNow = "";

        // ---------------- disciplines

        private static string DisciplineOf(FvRow row)
        {
            return string.IsNullOrEmpty(row.Discipline) ? FcCore.NoDiscipline : row.Discipline;
        }

        private List<KeyValuePair<string, int>> Disciplines()
        {
            return families.GroupBy(DisciplineOf, NoCase).OrderBy(g => FcTree.DisciplineRank(g.Key)).ThenBy(g => g.Key, NoCase)
                           .Select(g => new KeyValuePair<string, int>(g.Key, g.Count())).ToList();
        }

        private Geometry ShapeOf(string data)
        {
            Geometry made;
            if (shapes.TryGetValue(data, out made)) return made;
            try
            {
                made = FcIcons.Shape(data);
            }
            catch (Exception)
            {
                made = null;
            }
            shapes[data] = made;
            return made;
        }

        public Geometry HeadIcon(FvRow row)
        {
            if (row == null) return null;
            if (row.Kind == FvModel.DisciplineRow) return ShapeOf(FcIcons.Discipline(row.Head).Key);
            if (row.Kind == FvModel.CategoryRow) return ShapeOf(FcIcons.Category(row.Category));
            return null;
        }

        public Brush HeadBrush(FvRow row)
        {
            if (row == null) return null;
            if (row.Kind == FvModel.DisciplineRow) return BrushOf(FcIcons.Discipline(row.Head).Value) ?? BrushOf("AccentBlue");
            // a category in its discipline's colour, as the Family Catalogue draws it
            if (!string.IsNullOrEmpty(row.Discipline)) return BrushOf(FcIcons.Discipline(row.Discipline).Value) ?? BrushOf("bBlue") ?? BrushOf("AccentBlue");
            return BrushOf("bBlue") ?? BrushOf("AccentBlue");
        }

        /// <summary>The disciplines of what was read, as symbols on one row: All first. Hidden when there is only one.</summary>
        private void BuildDisciplineBar()
        {
            var bar = E<UniformGrid>("DisciplineBar");
            if (bar == null) return;
            List<KeyValuePair<string, int>> found = Disciplines();
            if (disciplineFilter != null && !found.Any(d => NoCase.Equals(d.Key, disciplineFilter))) disciplineFilter = null;
            bar.Children.Clear();
            bar.Visibility = found.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            PaintDisciplineWhere(found);
            if (found.Count <= 1) return;
            int total = found.Sum(d => d.Value);
            AddDiscipline(bar, null, FcIcons.All, "bBlue", "All disciplines: " + total + (total == 1 ? " family" : " families"));
            foreach (KeyValuePair<string, int> d in found)
            {
                KeyValuePair<string, string> icon = FcIcons.Discipline(d.Key);
                AddDiscipline(bar, d.Key, icon.Key, icon.Value, d.Key + ": " + d.Value + (d.Value == 1 ? " family" : " families"));
            }
            SizeDisciplineBar();
        }

        /// <summary>The line under the symbols: which discipline is shown and how many families it has, as the Family Catalogue says it.</summary>
        private void PaintDisciplineWhere(List<KeyValuePair<string, int>> found)
        {
            var where = E<TextBlock>("DisciplineWhere");
            if (where == null) return;
            where.Visibility = found.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            int count = disciplineFilter == null ? found.Sum(d => d.Value) : found.Where(d => NoCase.Equals(d.Key, disciplineFilter)).Sum(d => d.Value);
            where.Inlines.Clear();
            where.Inlines.Add(new System.Windows.Documents.Run(disciplineFilter ?? "All disciplines") { FontWeight = FontWeights.SemiBold });
            where.Inlines.Add(new System.Windows.Documents.Run("  \u00b7  " + count + (count == 1 ? " family" : " families") +
                (disciplineFilter == null ? "  -  click a discipline to open it" : "")));
        }

        private void AddDiscipline(UniformGrid bar, string name, string icon, string colour, string tip)
        {
            bool on = NoCase.Equals(name ?? "", disciplineFilter ?? "");
            Brush brush = BrushOf(colour) ?? BrushOf("AccentBlue");
            var button = new Button { Margin = new Thickness(3, 0, 3, 0), Tag = name, ToolTip = tip + "\nThe mouse wheel over this row steps through the disciplines" };
            button.SetResourceReference(FrameworkElement.StyleProperty, "DisciplineBtn");
            button.Content = FcIcons.Flat(icon, brush, 18);
            if (on)
            {
                button.BorderBrush = brush;
                button.SetResourceReference(Control.BackgroundProperty, "SelBg");
            }
            button.Click += (s, a) => Guard(() => PickDiscipline(name), "discipline");
            bar.Children.Add(button);
        }

        /// <summary>The symbols share the row: each takes its share of the width and its symbol grows with it.</summary>
        private void SizeDisciplineBar()
        {
            var bar = E<UniformGrid>("DisciplineBar");
            if (bar == null) return;
            int n = bar.Children.Count;
            if (n == 0 || bar.ActualWidth <= 0) return;
            double side = Math.Max(26, Math.Min(46, bar.ActualWidth / n - 6));
            foreach (Button button in bar.Children.OfType<Button>())
            {
                button.Height = side;
                var icon = button.Content as FrameworkElement;
                if (icon != null) icon.Width = icon.Height = Math.Round(side * 0.56);
            }
        }

        private void PickDiscipline(string name)
        {
            if (NoCase.Equals(name ?? "", disciplineFilter ?? "")) return;
            disciplineFilter = name;
            BuildDisciplineBar();
            Rebuild();
        }

        private void CycleDiscipline(int by)
        {
            var names = new List<string> { null };
            names.AddRange(Disciplines().Select(d => d.Key));
            if (names.Count < 3) return;
            int at = names.FindIndex(n => NoCase.Equals(n ?? "", disciplineFilter ?? ""));
            PickDiscipline(names[((at < 0 ? 0 : at) + by + names.Count) % names.Count]);
        }

        // ---------------- the list, under its headings

        /// <summary>A search, a column filter or an import's isolation is on: what it leaves is shown opened out.</summary>
        private bool Narrowed()
        {
            if (isolated) return true;
            if (!string.IsNullOrEmpty(GlobalSearchBox.Text)) return true;
            return columns.Any(c => !string.IsNullOrEmpty(c.Search) || c.Allowed != null);
        }

        private bool CategoryOpen(string key, bool openByDefault)
        {
            return openByDefault != catFlipped.Contains(key);
        }

        /// <summary>
        /// The rows as drawn: each discipline (when more than one is shown) with its categories under it, each category
        /// with its families, each family with its types. The families keep the order the sort gave them.
        /// </summary>
        private List<FvRow> Outline(List<FvRow> list)
        {
            var flat = new List<FvRow>();
            List<IGrouping<string, FvRow>> byDiscipline = list.GroupBy(DisciplineOf, NoCase).OrderBy(g => FcTree.DisciplineRank(g.Key)).ThenBy(g => g.Key, NoCase).ToList();
            bool heads = disciplineFilter == null && byDiscipline.Count > 1;
            categoriesShown = list.Select(f => DisciplineOf(f) + "\u0001" + f.Category).Distinct(NoCase).Count();
            bool openByDefault = catsOpen || categoriesShown <= 1 || Narrowed();
            // a category flipped by hand is flipped from what the list gave it: when that changes (a search begun or cleared), the flips go
            if (lastOpenByDefault != openByDefault) catFlipped.Clear();
            lastOpenByDefault = openByDefault;
            foreach (IGrouping<string, FvRow> d in byDiscipline)
            {
                int depth = 0;
                if (heads)
                {
                    var head = new FvRow(FvModel.DisciplineRow)
                    {
                        Head = d.Key, Discipline = d.Key, HeadKey = d.Key, Count = d.Sum(f => f.Count), Open = (catsOpen || Narrowed()) && !headShut.Contains(d.Key), Depth = 0, Children = d.ToList(),
                    };
                    flat.Add(head);
                    if (!head.Open) continue;
                    depth = 1;
                }
                foreach (IGrouping<string, FvRow> c in d.GroupBy(f => f.Category ?? "", NoCase).OrderBy(g => g.Key, FvCore.Natural))
                {
                    string key = d.Key + "\u0001" + c.Key;
                    List<FvRow> under = c.ToList();
                    var category = new FvRow(FvModel.CategoryRow)
                    {
                        Head = c.Key.Length > 0 ? c.Key : "(no category)", Category = c.Key, Discipline = d.Key, HeadKey = key, Count = under.Sum(f => f.Count),
                        Open = CategoryOpen(key, openByDefault), Depth = depth, Children = under,
                    };
                    flat.Add(category);
                    if (category.Open) flat.AddRange(FvModel.Flatten(under, depth + 1));
                }
            }
            return flat;
        }

        /// <summary>A click on a heading opens or shuts it.</summary>
        private bool ToggleHeading(FvRow row)
        {
            foldUndo = null;
            if (row.Kind == FvModel.DisciplineRow)
            {
                // as in the Family Catalogue: all disciplines show one line each, and a click goes into one (its symbol lit above)
                if (!catsOpen && !Narrowed())
                {
                    PickDiscipline(row.Head);
                    return false;
                }
                if (!headShut.Remove(row.HeadKey)) headShut.Add(row.HeadKey);
                return true;
            }
            if (row.Kind == FvModel.CategoryRow)
            {
                if (!catFlipped.Remove(row.HeadKey)) catFlipped.Add(row.HeadKey);
                return true;
            }
            return false;
        }

        /// <summary>Every category open, or every one shut: what the fold button does.</summary>
        private void SetAllCategories(bool open)
        {
            catsOpen = open;
            catFlipped.Clear();
            headShut.Clear();
        }

        // ---------------- the scope, said in words

        private static string ScopeColour(string which)
        {
            return which == FvModel.ScopeView ? "AccentOrange" : which == FvModel.ScopeProject ? "AccentGreen" : "AccentBlue";
        }

        /// <summary>The three scope buttons, the one in use lit in its colour, and the sentence that says what the list is.</summary>
        private void PaintScope()
        {
            foreach (var pair in new[] { Tuple.Create("ScopeViewBtn", FvModel.ScopeView), Tuple.Create("ScopeProjectBtn", FvModel.ScopeProject), Tuple.Create("ScopeAllBtn", FvModel.ScopeAll) })
            {
                var button = E<ToggleButton>(pair.Item1);
                if (button != null) button.IsChecked = pair.Item2 == scope;
            }
            var title = E<TextBlock>("ScopeTitle");
            if (title == null) return;
            string project = docTitle.Length > 0 ? docTitle : "this project";
            string text;
            if (scope == FvModel.ScopeView)
            {
                text = "ACTIVE VIEW  -  only families placed in " + (viewName.Length > 0 ? "\"" + viewName + "\"" : "the view on screen");
                if (viewNow.Length > 0 && viewNow != viewName) text += "     (you are now in \"" + viewNow + "\": press Refresh to list that view)";
            }
            else if (scope == FvModel.ScopeProject) text = "ENTIRE PROJECT  -  every family placed anywhere in " + project;
            else text = "ALL LOADED FAMILIES  -  every family in " + project + ", placed or not";
            if (phaseId != 0) text += "     |  phase: " + PhaseName();
            title.Text = text;
            title.SetResourceReference(TextBlock.ForegroundProperty, ScopeColour(scope));
            var bar = E<Border>("ScopeBar");
            if (bar != null) bar.SetResourceReference(Border.BorderBrushProperty, ScopeColour(scope));
        }

        private void OnScopeClick(string picked)
        {
            if (loading && result == null)
            {
                PaintScope();
                return;
            }
            if (picked == scope)
            {
                PaintScope();   // a toggle button un-ticks itself when pressed again: the scope in use stays lit
                return;
            }
            scope = picked;
            viewNow = "";
            Settings["default_scope"] = picked;
            FvCore.SaveSettings(Settings);
            PaintScope();
            RequestRead();
        }

        /// <summary>Revit moved to another view: with the scope on the active view, the list is now of the view before.</summary>
        private bool watchingLater, watchedLater;

        /// <summary>The first idle moment after the pane opened inside Revit's ViewActivated: the views are watched from now on.</summary>
        private void WatchViewsLater(object sender, Autodesk.Revit.UI.Events.IdlingEventArgs args)
        {
            watchingLater = true;
            if (watchedLater || Closed) return;
            watchedLater = true;
            try { uiapp.ViewActivated += OnViewActivated; FvCore.Log("ViewActivated watched"); }
            catch (Exception error) { FvCore.Log("could not watch ViewActivated:\n" + error); }
        }

        private void OnViewActivated(object sender, ViewActivatedEventArgs args)
        {
            try
            {
                if (Closed || scope != FvModel.ScopeView) return;
                string name = args.CurrentActiveView != null ? args.CurrentActiveView.Name ?? "" : "";
                if (name == viewNow || (viewNow.Length == 0 && name == viewName)) return;
                viewNow = name == viewName ? "" : name;
                PaintScope();
                if (viewNow.Length == 0) return;
                dirty = true;
                if (FvCore.AsBool(Settings, "watch_model"))
                {
                    settle.Stop();
                    settle.Start();
                }
                else MarkRefresh(true);
            }
            catch (Exception error)
            {
                FvCore.Log("view activated:\n" + error);
            }
        }

        // ---------------- sizing with the wheel

        /// <summary>Ctrl + wheel: the whole tool larger or smaller. Ctrl + Shift + wheel: only the family pictures.</summary>
        private void OnWheel(object sender, MouseWheelEventArgs args)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            args.Handled = true;
            int step = args.Delta > 0 ? 1 : -1;
            // over a family picture the wheel sizes the pictures; anywhere else, the whole tool (Shift also means the pictures)
            bool overPicture = FvUi.Ancestor(args.OriginalSource as DependencyObject, null, "image", null, 3) != null;
            if (overPicture || (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                int size = FvCore.AsInt(Settings, "preview_size", 16, 256);
                int next = Math.Max(16, Math.Min(256, size + step * 8));
                if (next == size) return;
                Settings["preview_size"] = next.ToString(CultureInfo.InvariantCulture);
                if (!FvCore.AsBool(Settings, "show_previews"))
                {
                    Settings["show_previews"] = "1";
                    PaintImagesToggle();
                }
                // pictures made smaller than this are made again; the rest are only drawn at the new size
                if (next > previewsAt) previews.Clear(); previewMisses.Clear(); previewRetry.Clear();
                RefreshCells();
                QueuePreviews();
                SetStatus("Picture size " + next + " px  (Ctrl + mouse wheel over a picture)");
            }
            else
            {
                int scale = FvCore.AsInt(Settings, "ui_scale", 50, 160);
                int next = Math.Max(50, Math.Min(160, scale + step * 5));
                if (next == scale) return;
                Settings["ui_scale"] = next.ToString(CultureInfo.InvariantCulture);
                ApplyScale();
                SetStatus("Size " + next + "%  (Ctrl + mouse wheel; over a picture it sizes the pictures only)");
            }
            SaveSoon();
        }

        /// <summary>Written once the wheel has come to rest, not on every notch.</summary>
        private void SaveSoon()
        {
            if (saveTimer == null)
            {
                saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                saveTimer.Tick += (s, a) =>
                {
                    saveTimer.Stop();
                    FvCore.SaveSettings(Settings);
                };
            }
            saveTimer.Stop();
            saveTimer.Start();
        }

        // ---------------- a family's details

        private Window detailsWindow;

        private FcOwner CatalogueOwner()
        {
            var look = new ResourceDictionary();
            look.MergedDictionaries.Add(FcTheme.SharedStyles());
            FcTheme.Apply(look, palette == "light" ? "light" : "dark");
            return new FcOwner { Resources = look, Window = Window, Handle = Window == null ? uiapp.MainWindowHandle : IntPtr.Zero };
        }

        /// <summary>The window behind a family's picture: the picture large, what the family is, and its types with their counts.</summary>
        private void OpenDetails(FvRow row)
        {
            FvRow family = row.Kind == FvModel.FamilyRow ? row : row.Parent;
            if (family == null || family.Kind != FvModel.FamilyRow) return;
            try
            {
                if (detailsWindow != null) detailsWindow.Close();
            }
            catch (Exception)
            {
            }
            string where = scope == FvModel.ScopeView ? "in the active view" + (viewName.Length > 0 ? " (" + viewName + ")" : "") : "in the project";
            List<FvRow> types = family.Children.Where(c => c.Kind == FvModel.TypeRow).ToList();
            var facts = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Discipline", DisciplineOf(family)),
                new KeyValuePair<string, string>("Category", family.Category),
                new KeyValuePair<string, string>("Kind", family.IsSystem ? "System family" : "Loadable family"),
                new KeyValuePair<string, string>("Types listed", types.Count.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("Placed", family.Count + (family.Count == 1 ? " element " : " elements ") + where),
            };
            if (family.FamilyId != 0) facts.Add(new KeyValuePair<string, string>("Family id", family.FamilyId.ToString(CultureInfo.InvariantCulture)));

            long pictureId = row.Kind == FvModel.TypeRow ? row.TypeId : family.PreviewId;
            ImageSource small;
            previews.TryGetValue(pictureId, out small);
            List<long> typeIds = types.Select(t => t.TypeId).Where(id => id != 0).ToList();
            var view = new FvDetails
            {
                Title = family.FamilyName, Subtitle = DisciplineOf(family) + "  /  " + family.Category, Facts = facts, Image = small,
                Types = types.Select(t => new FvDetails.TypeLine { Name = t.TypeName, Count = t.Count, Id = t.TypeId, CanPlace = CanPlace(t) }).ToList(),
                OnType = line => Guard(() => OpenTypeParameters(family.FamilyName, line), "type parameters"),
                OnPlace = line =>
                {
                    FvRow type = types.FirstOrDefault(t => t.TypeId == line.Id);
                    if (type != null) Guard(() => PlaceRow(type), "place");
                },
                OnSelect = whereTo => Guard(() => SelectTypes(typeIds, whereTo), "select"),
            };
            FcOwner owner = CatalogueOwner();
            detailsWindow = view.Build(owner);
            PlaceBeside(detailsWindow);
            detailsWindow.Closed += (s, a) => detailsWindow = null;
            detailsWindow.Show();

            // the list's picture is small: a large one is asked for, and put in when Revit hands it over
            if (pictureId == 0) return;
            Window target = detailsWindow;
            Raise(new FvJob
            {
                Kind = "preview", Ids = new List<long> { pictureId }, Size = 320,
                Done = o =>
                {
                    var made = (Dictionary<long, System.Windows.Media.Imaging.BitmapImage>)o;
                    System.Windows.Media.Imaging.BitmapImage large;
                    if (ReferenceEquals(detailsWindow, target) && made.TryGetValue(pictureId, out large) && large != null) view.SetImage(large);
                },
                Failed = text => FvCore.Log("details picture failed:\n" + text),
            });
        }

        private void OpenTypeParameters(string family, FvDetails.TypeLine line)
        {
            if (line == null || line.Id == 0) return;
            FcOwner owner = CatalogueOwner();
            if (detailsWindow != null) owner = owner.Over(detailsWindow);
            Raise(new FvJob
            {
                Kind = "type_params", TypeId = line.Id,
                Done = o => FvDetails.ShowParameters(owner, family, line.Name, (List<string[]>)o),
            });
        }

        /// <summary>Selects every placed element of the given types, in the project or in the active view.</summary>
        private void SelectTypes(List<long> typeIds, string where)
        {
            if (typeIds == null || typeIds.Count == 0) return;
            SetStatus("Selecting...");
            Raise(new FvJob
            {
                Kind = "select", ElementIds = new List<long>(), TypeIds = typeIds, Scope = where, IgnoreNested = FvCore.AsBool(Settings, "ignore_nested"),
                PhaseId = phaseId, PhaseMode = FvCore.Get(Settings, "phase_mode"), Zoom = FvCore.AsBool(Settings, "zoom_after_select"),
                Done = o => OnSelectDone((Dictionary<string, object>)o),
            });
        }

        // ---------------- the debug switch

        private void OnDebugToggle()
        {
            bool on = !FvCore.AsBool(Settings, "debug");
            Settings["debug"] = on ? "1" : "0";
            FvCore.SaveSettings(Settings);
            FvCore.DebugOn = on;
            FvCore.Log("debug switched " + (on ? "on" : "off"));
            PaintDebug();
            SetStatus(on
                ? "Debug is on: timings show at the bottom, and every read, rebuild and picture batch is written to " + FvCore.LogPath()
                : "Debug is off.");
        }

        /// <summary>The switch's label, and (while it is on) the line of timings under the status.</summary>
        private void PaintDebug()
        {
            bool on = FvCore.AsBool(Settings, "debug");
            FvCore.DebugOn = on;
            var toggle = E<ContentControl>("DebugToggle");
            if (toggle != null)
            {
                toggle.Content = on ? "Debug: on" : "Debug: off";
                toggle.SetResourceReference(Control.ForegroundProperty, on ? "AccentOrange" : "FgMuted");
            }
            var line = E<TextBlock>("DebugLine");
            if (line == null) return;
            line.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) line.Text = DebugSummary();
        }

        private string DebugSummary()
        {
            int types = families.Sum(f => f.Children.Count);
            return "debug:  read " + readMs + " ms  |  list built in " + rebuildMs + " ms  |  " + families.Count + " families, " + types + " types read  |  " +
                   rows.Count + " rows drawn in " + categoriesShown + " categories  |  pictures " + previews.Count + " made, " + previewQueue.Count + " waiting, " +
                   previewBatches + " batches, last " + previewMs + " ms  |  scale " + FvCore.AsInt(Settings, "ui_scale", 50, 160) + "%";
        }

        private void AddDebugTimings(List<string> output)
        {
            output.Add("  debug switch: " + (FvCore.AsBool(Settings, "debug") ? "on" : "off"));
            output.Add("  last read in Revit: " + readMs + " ms");
            output.Add("  last list build: " + rebuildMs + " ms");
            output.Add("  picture batches: " + previewBatches + ", last " + previewMs + " ms, " + previews.Count + " made, " + (previewQueue.Count + previewRetry.Count) + " waiting, made at " + previewsAt + " px, " +
                       previews.Count(p => p.Value == null) + " Revit gave no picture for, " + previewMisses.Count + " asked for more than once");
            output.Add("  discipline shown: " + (disciplineFilter ?? "all"));
            output.Add("  disciplines read: " + string.Join(", ", Disciplines().Select(d => d.Key + " " + d.Value)));
            output.Add("  categories on screen: " + categoriesShown + (catsOpen ? " (expanded)" : "") + ", " + catFlipped.Count + " flipped by hand, " + headShut.Count + " disciplines shut");
            output.Add("  ui scale: " + FvCore.AsInt(Settings, "ui_scale", 50, 160) + "%, picture size " + FvCore.AsInt(Settings, "preview_size", 16, 256) + " px");
        }

        // ---------------- expand all and collapse all, each undone by a second press

        private sealed class FoldState
        {
            public string Button;
            public bool CatsOpen;
            public bool? LastDefault;
            public HashSet<string> Flipped, Shut, OpenFamilies;
        }

        /// <summary>The list as it stood before the last Expand all or Collapse all; gone once anything is opened or shut by hand.</summary>
        private FoldState foldUndo;

        private static string FamilyKey(FvRow family)
        {
            return family.FamilyId + "|" + family.CategoryId + "|" + family.FamilyName;
        }

        /// <summary>True when this press undid the same button's last press.</summary>
        private bool FoldUndone(string button)
        {
            FoldState before = foldUndo;
            if (before == null || before.Button != button)
            {
                foldUndo = new FoldState
                {
                    Button = button, CatsOpen = catsOpen, LastDefault = lastOpenByDefault, Flipped = new HashSet<string>(catFlipped, NoCase),
                    Shut = new HashSet<string>(headShut, NoCase), OpenFamilies = new HashSet<string>(families.Where(f => f.Open).Select(FamilyKey)),
                };
                return false;
            }
            foldUndo = null;
            catsOpen = before.CatsOpen;
            lastOpenByDefault = before.LastDefault;
            catFlipped.Clear();
            foreach (string key in before.Flipped) catFlipped.Add(key);
            headShut.Clear();
            foreach (string key in before.Shut) headShut.Add(key);
            foreach (FvRow family in families) family.Open = before.OpenFamilies.Contains(FamilyKey(family));
            Rebuild();
            SetStatus("The list is back as it was.");
            return true;
        }

        /// <summary>Expand all: every category, every family and its types. A second press puts the list back.</summary>
        private void OnFold()
        {
            if (FoldUndone("expand")) return;
            FoldState keep = foldUndo;
            SetAllCategories(true);
            foreach (FvRow parent in families) parent.Open = true;
            Rebuild();
            foldUndo = keep;
            SetStatus("Everything is open. Press Expand all again to put the list back as it was.");
        }

        /// <summary>Collapse all: the types folded away and the categories closed. A second press puts the list back.</summary>
        private void OnCollapse()
        {
            if (FoldUndone("collapse")) return;
            FoldState keep = foldUndo;
            SetAllCategories(false);
            foreach (FvRow parent in families) parent.Open = false;
            Rebuild();
            foldUndo = keep;
            SetStatus("Everything is folded away. Press Collapse all again to put the list back as it was.");
        }

        // ---------------- the scope box folds down to its sentence

        private void OnScopeFold()
        {
            Settings["scope_open"] = FvCore.AsBool(Settings, "scope_open") ? "0" : "1";
            FvCore.SaveSettings(Settings);
            PaintScopeFold();
        }

        private void PaintScopeFold()
        {
            bool open = FvCore.AsBool(Settings, "scope_open");
            var buttons = E<UIElement>("ScopeButtons");
            if (buttons != null) buttons.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            var title = E<TextBlock>("ScopeTitle");
            if (title != null) title.Margin = new Thickness(1, open ? 7 : 1, 0, open ? 0 : 1);
            var glyph = E<System.Windows.Shapes.Path>("ScopeFoldGlyph");
            if (glyph != null) glyph.Data = Geometry.Parse(open ? "M 1 8 L 7 2 L 13 8 L 11 10 L 7 6 L 3 10 Z" : "M 1 4 L 3 2 L 7 6 L 11 2 L 13 4 L 7 10 Z");
            var fold = E<FrameworkElement>("ScopeFold");
            if (fold != null) fold.ToolTip = open ? "Fold this box down to one line" : "Open this box: the scope and phase buttons";
        }

        // ---------------- columns: the name fills, the count is last, a heading's right click adds one

        private ScrollViewer gridScroller;
        private bool fittingName;

        /// <summary>The grid's own scroller: its viewport is the width the columns have to fill.</summary>
        private void WatchViewport()
        {
            try
            {
                if (gridScroller != null) return;
                DataGrid grid = TheGrid;
                gridScroller = grid.Template != null ? grid.Template.FindName("DG_ScrollViewer", grid) as ScrollViewer : null;
                if (gridScroller == null) return;
                gridScroller.ScrollChanged += (s, a) =>
                {
                    if (Math.Abs(a.ViewportWidthChange) > 0.1) KeepNameWide();
                };
                KeepNameWide();
            }
            catch (Exception error)
            {
                FvCore.Log("the list's scroller was not found:\n" + error);
            }
        }

        /// <summary>
        /// The Family and type column is given, in pixels, exactly the width the other columns leave, so the count always
        /// sits against the right edge however the tool is stretched. (A star width was meant to do this and did not grow
        /// back when the pane was widened: a gap opened to the right of the count.)
        /// </summary>
        private void KeepNameWide()
        {
            if (fittingName) return;
            try
            {
                fittingName = true;
                if (gridScroller == null) WatchViewport();
                FvColumn name = columns.FirstOrDefault(c => c.Key == FvModel.KeyName);
                if (name == null || name.Column == null || gridScroller == null) return;
                double room = gridScroller.ViewportWidth;
                if (room <= 0 || double.IsNaN(room) || double.IsInfinity(room)) return;
                double others = 0;
                foreach (FvColumn column in columns)
                {
                    if (ReferenceEquals(column, name) || column.Column == null) continue;
                    DataGridLength width = column.Column.Width;
                    others += width.IsAbsolute ? width.Value : (column.Column.ActualWidth > 0 ? column.Column.ActualWidth : column.Pixels);
                }
                double wanted = Math.Max(name.Minimum, Math.Floor(room - others));
                DataGridLength now = name.Column.Width;
                if (!now.IsAbsolute || Math.Abs(now.Value - wanted) > 0.5) name.Column.Width = new DataGridLength(wanted, DataGridLengthUnitType.Pixel);
            }
            catch (Exception)
            {
            }
            finally
            {
                fittingName = false;
            }
        }

        private void HeaderMenu(FvColumn column)
        {
            var menu = FvGrid.Styled(new ContextMenu(), "ThemedContextMenu");
            Action<string, bool, Action> item = (text, enabled, handler) =>
            {
                var entry = FvGrid.Styled(new MenuItem(), "ThemedMenuItem");
                entry.Header = text;
                entry.IsEnabled = enabled;
                if (enabled) entry.Click += (s, a) => Guard(handler, text);
                menu.Items.Add(entry);
            };
            item("Add Parameter", result != null, AddParameterColumn);
            if (!columns.Any(c => c.Key == FvModel.KeyCategory))
                item("Add the Category column", true, () =>
                {
                    columns.Add(new FvColumn(FvModel.KeyCategory, "Category", "fixed", 1.0, 90.0, 140.0));
                    columnSignature = null;
                    Rebuild();
                });
            if (column != null && CanRemove(column))
                item("Remove the " + (string.IsNullOrEmpty(column.Title) ? "parameter" : column.Title) + " column", true, () => RemoveColumn(column));
            menu.PlacementTarget = TheGrid;
            menu.IsOpen = true;
        }

        /// <summary>A new parameter column, on the first parameter not yet shown; its heading picks another.</summary>
        private void AddParameterColumn()
        {
            if (result == null) return;
            List<string> used = ParamColumnNames();
            List<string> offer = result.ParamNames.Where(n => !used.Contains(n)).ToList();
            if (offer.Count == 0)
            {
                SetStatus("Every parameter these categories carry is already a column.");
                return;
            }
            columns.Add(NewParamColumn(offer[0]));
            SaveColumns();
            RequestRead();
            SetStatus("Added " + offer[0] + ". Click its heading to pick a different parameter.");
        }

        // ---------------- a window opened beside the tool

        /// <summary>
        /// Puts a window next to the tool, on the side with Revit's drawing area: left of it when the tool sits in the
        /// right half of Revit's window, right of it otherwise. Left where it is if that cannot be worked out.
        /// </summary>
        private void PlaceBeside(Window win)
        {
            try
            {
                FrameworkElement edge = Window != null ? (FrameworkElement)Window : body;
                PresentationSource source = PresentationSource.FromVisual(edge);
                if (source == null || source.CompositionTarget == null || double.IsNaN(win.Width)) return;
                Matrix toUnits = source.CompositionTarget.TransformFromDevice;
                Point topLeft = toUnits.Transform(edge.PointToScreen(new Point(0, 0)));
                Point bottomRight = toUnits.Transform(edge.PointToScreen(new Point(edge.ActualWidth, edge.ActualHeight)));
                bool onRight = true;
                NativeRect revit;
                if (GetWindowRect(uiapp.MainWindowHandle, out revit) && revit.Right > revit.Left)
                {
                    Point a = toUnits.Transform(new Point(revit.Left, revit.Top)), b = toUnits.Transform(new Point(revit.Right, revit.Bottom));
                    onRight = (topLeft.X + bottomRight.X) / 2.0 >= (a.X + b.X) / 2.0;
                }
                double screenLeft = SystemParameters.VirtualScreenLeft, screenRight = screenLeft + SystemParameters.VirtualScreenWidth;
                double left = onRight ? topLeft.X - win.Width - 8 : bottomRight.X + 8;
                if (left < screenLeft || left + win.Width > screenRight) left = onRight ? bottomRight.X + 8 : topLeft.X - win.Width - 8;
                if (left < screenLeft || left + win.Width > screenRight) return;
                win.WindowStartupLocation = WindowStartupLocation.Manual;
                win.Left = left;
                win.Top = Math.Max(SystemParameters.VirtualScreenTop, topLeft.Y + 24);
                win.Loaded += (s, e) =>
                {
                    // once its height is known: not off the bottom of the screen
                    double bottom = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 48;
                    if (win.Top + win.ActualHeight > bottom) win.Top = Math.Max(SystemParameters.VirtualScreenTop, bottom - win.ActualHeight);
                };
            }
            catch (Exception error)
            {
                FvCore.Log("details window could not be placed beside the tool:\n" + error);
            }
        }

        // ---------------- popups that shut when their button is pressed again

        private readonly Dictionary<string, DateTime> popupClosed = new Dictionary<string, DateTime>();

        /// <summary>
        /// A popup shuts itself the moment the mouse goes down outside it - its own button included - and the click that
        /// follows would open it straight back. True (and the button is left unticked) when that is what just happened.
        /// </summary>
        private bool Reopened(string toggleName, string popupName)
        {
            var toggle = E<ToggleButton>(toggleName);
            DateTime when;
            if (toggle == null || toggle.IsChecked != true || !popupClosed.TryGetValue(popupName, out when)) return false;
            if ((DateTime.UtcNow - when).TotalMilliseconds > 700) return false;
            toggle.IsChecked = false;
            return true;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left, Top, Right, Bottom;
        }

        /// <summary>
        /// Opens a popup beside the tool instead of over it, level with its button: to the left when the tool sits in the
        /// right half of Revit's window, to the right when it sits in the left half. The list stays readable behind it.
        /// </summary>
        private void PlaceAway(Popup popup, FrameworkElement button)
        {
            try
            {
                FrameworkElement edge = Window != null ? (FrameworkElement)Window : body;
                bool onRight = true;
                NativeRect revit;
                if (GetWindowRect(uiapp.MainWindowHandle, out revit) && revit.Right > revit.Left)
                {
                    Point topLeft = edge.PointToScreen(new Point(0, 0));
                    Point bottomRight = edge.PointToScreen(new Point(edge.ActualWidth, edge.ActualHeight));
                    onRight = (topLeft.X + bottomRight.X) / 2.0 >= (revit.Left + revit.Right) / 2.0;
                }
                popup.PlacementTarget = edge;
                popup.Placement = onRight ? PlacementMode.Left : PlacementMode.Right;
                popup.HorizontalOffset = onRight ? -4 : 4;
                popup.VerticalOffset = button != null ? Math.Max(0, button.TranslatePoint(new Point(0, 0), edge).Y) : 0;
            }
            catch (Exception error)
            {
                FvCore.Log("popup could not be placed beside the tool:\n" + error);
            }
        }

        // ---------------- the categories list, under its disciplines

        private static string CatDiscipline(FvCategory category)
        {
            return string.IsNullOrEmpty(category.Discipline) ? FcCore.NoDiscipline : category.Discipline;
        }

        private FrameworkElement CategoryListHeading(string discipline, bool first)
        {
            KeyValuePair<string, string> icon = FcIcons.Discipline(discipline);
            Brush brush = BrushOf(icon.Value) ?? BrushOf("AccentBlue");
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, first ? 2 : 9, 2, 3), IsHitTestVisible = false };
            FrameworkElement symbol = FcIcons.Flat(icon.Key, brush, 15);
            symbol.Margin = new Thickness(0, 0, 8, 0);
            symbol.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(symbol);
            line.Children.Add(new TextBlock { Text = discipline, FontWeight = FontWeights.Bold, FontSize = 12.5, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
            return line;
        }

        private FrameworkElement CategoryListLine(FvCategory entry)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            FrameworkElement symbol = FcIcons.Flat(FcIcons.Category(entry.Name), BrushOf("bBlue") ?? BrushOf("AccentBlue"), 14);
            symbol.Margin = new Thickness(2, 0, 8, 0);
            symbol.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(symbol);
            line.Children.Add(new TextBlock { Text = entry.Name, VerticalAlignment = VerticalAlignment.Center });
            var count = new TextBlock { Text = "   " + entry.Types, VerticalAlignment = VerticalAlignment.Center };
            count.SetResourceReference(TextBlock.ForegroundProperty, "FgMuted");
            line.Children.Add(count);
            return line;
        }

        // ---------------- a whole category at once

        /// <summary>Opens a category with every family under it showing its types, or folds those types away again.</summary>
        private void OpenWholeCategory(FvRow category, bool open)
        {
            if (category == null || category.Kind != FvModel.CategoryRow) return;
            foldUndo = null;
            foreach (FvRow family in category.Children)
            {
                family.Open = open;
                // the list on screen may be a filtered copy: the family as it was read keeps the same state
                foreach (FvRow parent in families)
                    if (parent.FamilyId == family.FamilyId && parent.FamilyName == family.FamilyName && parent.CategoryId == family.CategoryId) parent.Open = open;
            }
            if (open && !category.Open) ToggleHeading(category);
        }

        private void HeadingMenu(FvRow heading)
        {
            var menu = FvGrid.Styled(new ContextMenu(), "ThemedContextMenu");
            Action<string, Action> item = (text, handler) =>
            {
                var entry = FvGrid.Styled(new MenuItem(), "ThemedMenuItem");
                entry.Header = text;
                entry.Click += (s, a) => Guard(() =>
                {
                    handler();
                    Rebuild();
                }, text);
                menu.Items.Add(entry);
            };
            item(heading.Open ? "Close " + heading.Head : "Open " + heading.Head, () => ToggleHeading(heading));
            if (heading.Kind == FvModel.CategoryRow)
            {
                item("Expand all of " + heading.Head + " (families and types)", () => OpenWholeCategory(heading, true));
                item("Fold the types in " + heading.Head, () => OpenWholeCategory(heading, false));
            }
            menu.PlacementTarget = TheGrid;
            menu.IsOpen = true;
        }

    }
}
