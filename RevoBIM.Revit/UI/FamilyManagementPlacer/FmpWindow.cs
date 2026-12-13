using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.FamilyManagementPlacer;

using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using FcIcons = RevoBIM.UI.FamilyCatalogue.FcIcons;
using Path = System.Windows.Shapes.Path;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.FamilyManagementPlacer
{
    /// <summary>
    /// The Family Management Placer window (port of fmp_window.py): the family tree with filter, the status line,
    /// Run, and the modal Settings window. Modeless: a run hides it, raises an ExternalEvent, and the handler puts it
    /// back (or closes it) when the run is over. A second click on the ribbon button replaces the open window.
    /// </summary>
    internal sealed class PlacerWindow
    {
        // expander chevrons are geometry, never a symbol font
        private const string ChevronClosed = "M1.5,0.5 L6.5,5 L1.5,9.5 Z";
        private const string ChevronOpen = "M0.5,2 L9.5,2 L5,7 Z";

        private static PlacerWindow current;

        public readonly Window Win;
        public readonly Document Doc;
        public readonly UIDocument UiDoc;
        public FmpCore.Settings Cfg;
        public double Scale = 100.0;
        public List<KeyValuePair<string, ElementId>> TagTypes = new List<KeyValuePair<string, ElementId>>();
        public readonly FmpDrawer Drawer;

        private readonly PlacerHandler handler;
        private readonly ExternalEvent evt;
        private List<FmpCore.CatNode> cats = new List<FmpCore.CatNode>();      // in tree order, which is the placing order
        private List<FmpCore.GroupNode> groups = new List<FmpCore.GroupNode>(); // the Family Catalogue's disciplines
        private string kind;
        private readonly StackPanel rowsPanel;
        private readonly TextBlock status, scope, cfgLabel;
        private readonly TextBox filter;

        // ---- start ---------------------------------------------------------------------------------

        /// <summary>Opens the window. Called from the command, so the ExternalEvent is created in Revit's API context.</summary>
        public static void Launch(UIApplication uiapp)
        {
            FmpUi.UiApp = uiapp;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;

            // one window at a time: close any left over from an earlier run
            if (current != null)
            {
                try
                {
                    current.Win.Close();
                }
                catch (Exception)
                {
                }
                current = null;
            }

            FmpCore.Settings cfg = FmpCore.LoadSettings();
            FmpUi.UseMode(cfg.Theme);
            FmpLog.Begin(uiapp.Application.VersionName + " " + uiapp.Application.VersionBuild, doc.Title);
            FmpLog.Write("window: opening in \"" + uidoc.ActiveView.Name + "\" (" + uidoc.ActiveView.ViewType + "), theme " + cfg.Theme);

            if (FmpRevit.ViewKind(uidoc.ActiveView) == null)
            {
                FmpUi.Message(FmpCore.ToolName, new List<MsgLine>
                {
                    new MsgLine("Open a floor plan or a drafting view", "head"),
                    new MsgLine("The tool lays families out on the active view, so it needs a floor, ceiling or engineering plan, or a drafting view, to be active.", "body"),
                    new MsgLine("Active view: \"" + uidoc.ActiveView.Name + "\" (" + uidoc.ActiveView.ViewType + ")", "muted"),
                }, "RevoBIM  v" + FmpCore.Version, null);
                return;
            }

            var handler = new PlacerHandler();
            ExternalEvent evt = ExternalEvent.Create(handler);
            var window = new PlacerWindow(doc, uidoc, cfg, handler, evt);
            current = window;
            FmpUi.OwnToRevit(window.Win);
            window.Win.Show();
        }

        private PlacerWindow(Document doc, UIDocument uidoc, FmpCore.Settings cfg, PlacerHandler handler, ExternalEvent evt)
        {
            Doc = doc;
            UiDoc = uidoc;
            Cfg = cfg;
            this.handler = handler;
            this.evt = evt;

            Win = FmpUi.LoadWindow("MainWindow.xaml");
            FmpUi.Register(Win, OnThemeMode);

            rowsPanel = (StackPanel)Win.FindName("rowsPanel");
            status = (TextBlock)Win.FindName("statusLabel");
            scope = (TextBlock)Win.FindName("scopeLabel");
            cfgLabel = (TextBlock)Win.FindName("cfgLabel");
            filter = (TextBox)Win.FindName("txtFilter");

            Drawer = FmpUi.Chrome(Win, (s, a) => Win.Close());
            // three slow clicks on the logo open the RevoBIM Arcade
            EggHook.Attach(Win, () => FmpUi.Name, Win.FindName("logoMark") as UIElement);

            Wire();
            Reload();
        }

        private void Wire()
        {
            Click("btnCancel", (s, a) => Win.Close());
            Click("btnRun", OnRun);
            Click("btnSettings", OpenSettings);
            Click("btnReload", (s, a) => Reload());
            Click("btnAll", (s, a) => SetAll(true));
            Click("btnNone", (s, a) => SetAll(false));
            Click("btnExpand", (s, a) => ExpandAll(true));
            Click("btnCollapse", (s, a) => ExpandAll(false));
            filter.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => BuildTree());
            Win.Closing += OnClosing;
        }

        private void Click(string name, RoutedEventHandler fn)
        {
            ((Button)Win.FindName(name)).Click += fn;
        }

        // ---- theme and scale ------------------------------------------------------------------------

        public void OnThemeMode(string mode)
        {
            Cfg.Theme = mode;
            FmpCore.SaveSettings(Cfg);
            FmpLog.Write("theme: " + mode + " -> " + FmpUi.Name);
        }

        public double ViewScaleOfActive() { return FmpRevit.ViewScale(UiDoc.ActiveView); }

        private string FollowViewScale()
        {
            double found = ViewScaleOfActive();
            if (found <= 0) return "Active view reports no scale - left at 1:" + FmpCore.FmtNum(Scale) + ".";
            if (Math.Abs(found - Scale) > 1e-9)
            {
                Cfg.Rescale(Scale, found);
                Scale = found;
            }
            return "Scale 1:" + FmpCore.FmtNum(found) + ", from the active view.";
        }

        private void RefreshCfgLabel()
        {
            FmpCore.Settings c = Cfg;
            string tags;
            if (c.DoTagging)
            {
                var bits = new List<string>();
                if (c.FamilyTag.Length > 0) bits.Add("family");
                if (c.TypeTag.Length > 0) bits.Add("type");
                tags = bits.Count > 0 ? "tagging " + string.Join(" + ", bits) : "tagging on, no tag type picked";
            }
            else tags = "tags off";
            var after = new List<string>();
            if (c.ShowResults) after.Add("results");
            if (c.KeepOpen) after.Add("stay open");
            cfgLabel.Text = "1:" + FmpCore.FmtNum(Scale) + "   |   rows " + FmpCore.FmtNum(c.FamilySpacing) + " mm, columns "
                            + FmpCore.FmtNum(c.ColumnSpacing) + " mm, group gap " + FmpCore.FmtNum(c.GroupGap) + "%   |   " + tags + "   |   "
                            + (c.ShowHeadings ? "headings on" : "headings off") + (c.ZeroElevation ? "   |   elevation 0 mm" : "") + "   |   workset: "
                            + (c.WorksetName.Length > 0 ? c.WorksetName : "active") + "   |   after: "
                            + (after.Count > 0 ? string.Join(" + ", after) : "close silently");
        }

        private void OpenSettings(object sender, RoutedEventArgs args)
        {
            if (Drawer.Intercept()) return;
            var dlg = new SettingsWindow(this);
            if (dlg.Show())
            {
                FmpCore.SaveSettings(Cfg);
                RefreshCfgLabel();
                SetStatus("Settings saved.");
                FmpLog.Write("settings: saved, scale 1:" + FmpCore.FmtNum(Scale) + ", spacing " + FmpCore.FmtNum(Cfg.FamilySpacing) + "/"
                             + FmpCore.FmtNum(Cfg.ColumnSpacing) + " mm, gap " + FmpCore.FmtNum(Cfg.GroupGap) + "%, tags "
                             + (Cfg.DoTagging ? "on" : "off") + " (" + Cfg.FamilyTag + " | " + Cfg.TypeTag + "), headings "
                             + (Cfg.ShowHeadings ? "on" : "off") + " (" + Cfg.HeadingStyle + "), elevation 0 mm " + (Cfg.ZeroElevation ? "on" : "off") + ", workset \"" + Cfg.WorksetName + "\"");
            }
        }

        // ---- data ------------------------------------------------------------------------------------

        private void Reload()
        {
            View view = UiDoc.ActiveView;
            kind = FmpRevit.ViewKind(view);
            if (kind == null)
            {
                scope.Text = "The active view is not a floor plan or a drafting view - switch view and press Reload.";
                cats = new List<FmpCore.CatNode>();
                groups = new List<FmpCore.GroupNode>();
                BuildTree();
                RefreshCfgLabel();
                SetStatus("No compatible view active.");
                FmpLog.Write("reload: the active view \"" + view.Name + "\" is not a plan or drafting view");
                return;
            }

            groups = FmpCore.Organise(FmpRevit.Harvest(Doc, kind));
            cats = FmpCore.Flatten(groups);
            TagTypes = FmpRevit.MultiCategoryTagTypes(Doc);
            string scaleNote = FollowViewScale();

            int nFam = cats.Sum(c => c.Families.Count);
            int nTyp = cats.Sum(c => c.AllTypes().Count);
            string label = kind == "plan" ? "Floor plan" : "Drafting view";
            string note = kind == "plan" ? "" : " - view-based families only";
            scope.Text = label + ": \"" + view.Name + "\"" + note + "   |   " + groups.Count + (groups.Count == 1 ? " discipline, " : " disciplines, ") + cats.Count + " categories, " + nFam + " families, " + nTyp + " types";

            BuildTree();
            RefreshCfgLabel();
            RefreshStatus(scaleNote);
            FmpLog.Write("reload: " + kind + " view \"" + view.Name + "\" 1:" + FmpCore.FmtNum(Scale) + ", " + cats.Count + " categories, " + nFam
                         + " families, " + nTyp + " types, " + TagTypes.Count + " multi-category tag types, workshared " + Doc.IsWorkshared);
            FmpLog.Write("disciplines: " + (groups.Count == 0 ? "none" : string.Join("; ", groups.Select(g =>
                g.Name + " " + g.Cats.Count + (g.Folder != null ? " + " + g.Folder.Cats.Count + " system" : "") + " ["
                + string.Join(", ", g.AllCats().Select(c => c.Name)) + "]"))));
        }

        // ---- tree ------------------------------------------------------------------------------------

        private static void SetChevron(object glyph, bool open)
        {
            var path = glyph as Path;
            if (path == null) return;
            try
            {
                path.Data = Geometry.Parse(open ? ChevronOpen : ChevronClosed);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Drops every row; with reset, also what is open: everything shut down to the disciplines, or, while a filter is
        /// typed, the disciplines and folders open so the matches show.
        /// </summary>
        private void ForgetRows(bool reset, bool searching)
        {
            foreach (FmpCore.GroupNode g in groups)
            {
                g.Row = g.Cb = g.Glyph = null;
                if (reset) g.Expanded = searching;
                if (g.Folder != null)
                {
                    g.Folder.Row = g.Folder.Cb = g.Folder.Glyph = null;
                    if (reset) g.Folder.Expanded = searching;
                }
            }
            foreach (FmpCore.CatNode cat in cats)
            {
                cat.Row = cat.Cb = cat.Glyph = null;
                if (reset) cat.Expanded = false;
                foreach (FmpCore.FamilyNode fam in cat.Families)
                {
                    fam.Row = fam.Cb = fam.Glyph = null;
                    if (reset) fam.Expanded = false;
                    foreach (FmpCore.TypeNode typ in fam.Types) typ.Row = typ.Cb = null;
                }
            }
        }

        private void BuildTree() { BuildTree(true); }

        /// <summary>
        /// Discipline, then (System Families, then) category, family and type: the Family Catalogue's tree. A filter shows
        /// the matching families under their categories, opened; a discipline whose name matches shows all of its own.
        /// Without reset the rows come back as they were left open or shut.
        /// </summary>
        private void BuildTree(bool reset)
        {
            rowsPanel.Children.Clear();
            string needle = filter.Text.Trim();
            bool searching = needle.Length > 0;
            ForgetRows(reset, searching);
            foreach (FmpCore.GroupNode g in groups)
            {
                bool whole = searching && g.Name.ToLowerInvariant().Contains(needle.ToLowerInvariant());
                Func<FmpCore.CatNode, List<FmpCore.FamilyNode>> shown = c =>
                    !searching || whole ? c.Families : c.Families.Where(f => FmpCore.Matches(needle, c, f)).ToList();
                if (searching && g.AllCats().All(c => shown(c).Count == 0)) continue;

                AddGroupRow(g, 0);
                if (!g.Expanded) continue;
                foreach (FmpCore.CatNode cat in g.Cats) AddCatRows(cat, 20, shown(cat), searching && reset);
                if (g.Folder == null || (searching && g.Folder.Cats.All(c => shown(c).Count == 0))) continue;
                AddGroupRow(g.Folder, 20);
                if (!g.Folder.Expanded) continue;
                foreach (FmpCore.CatNode cat in g.Folder.Cats) AddCatRows(cat, 40, shown(cat), searching && reset);
            }
            SyncChecks();
        }

        private void AddGroupRow(FmpCore.GroupNode g, double indent)
        {
            Border row = MakeRow(g, "grp", indent);
            g.Row = row;
            rowsPanel.Children.Add(row);
            SetChevron(g.Glyph, g.Expanded);
        }

        /// <summary>A category row and, when it is open, the rows of these families (and of the open families' types).</summary>
        private void AddCatRows(FmpCore.CatNode cat, double indent, List<FmpCore.FamilyNode> families, bool open)
        {
            if (families.Count == 0) return;
            if (open) cat.Expanded = true;
            Border catRow = MakeRow(cat, "cat", indent);
            cat.Row = catRow;
            rowsPanel.Children.Add(catRow);
            if (!cat.Expanded) return;
            SetChevron(cat.Glyph, true);
            foreach (FmpCore.FamilyNode fam in families)
            {
                Border famRow = MakeRow(fam, "fam", indent + 20);
                fam.Row = famRow;
                rowsPanel.Children.Add(famRow);
                if (!fam.Expanded) continue;
                SetChevron(fam.Glyph, true);
                foreach (FmpCore.TypeNode typ in fam.Types)
                {
                    Border typRow = MakeRow(typ, "typ", indent + 40);
                    typ.Row = typRow;
                    rowsPanel.Children.Add(typRow);
                }
            }
        }

        /// <summary>A symbol from the Family Catalogue (FcIcons), in a brush of its palette, so it follows the theme.</summary>
        private static Path Symbol(string data, string brushKey, double size)
        {
            var path = new Path
            {
                Data = FcIcons.Shape(data), Width = size, Height = size, Stretch = Stretch.Uniform,
                Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            Paint(path, Shape.FillProperty, brushKey);
            return path;
        }

        private static void Paint(FrameworkElement element, DependencyProperty prop, string key)
        {
            try
            {
                element.SetResourceReference(prop, key);
            }
            catch (Exception)
            {
            }
        }

        private Border MakeRow(object node, string rowKind, double indent)
        {
            var border = new Border { Padding = new Thickness(indent + 4, 2, 4, 2), Background = Brushes.Transparent };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };

            // a 16px hit area around the chevron, so it is easy to click
            var hit = new Border { Width = 16, Height = 16, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
            if (rowKind == "grp" || rowKind == "cat" || rowKind == "fam")
            {
                var glyph = new Path { Width = 10, Height = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                Paint(glyph, Shape.FillProperty, "Muted");
                SetChevron(glyph, false);
                hit.Child = glyph;
                hit.Cursor = Cursors.Hand;
                hit.MouseLeftButtonUp += (s, a) =>
                {
                    if (IsExpanded(node)) Collapse(node, rowKind);
                    else Expand(node, rowKind);
                };
                if (rowKind == "grp") ((FmpCore.GroupNode)node).Glyph = glyph;
                else if (rowKind == "cat") ((FmpCore.CatNode)node).Glyph = glyph;
                else ((FmpCore.FamilyNode)node).Glyph = glyph;
            }
            sp.Children.Add(hit);

            var cb = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Tag = new KeyValuePair<object, string>(node, rowKind) };
            cb.Click += OnCheck;
            sp.Children.Add(cb);

            string name;
            if (rowKind == "grp")
            {
                // a discipline as the Family Catalogue draws it: its symbol in its colour, in bold; its System Families folder
                var g = (FmpCore.GroupNode)node;
                g.Cb = cb;
                name = g.Name;
                if (g.IsFolder) sp.Children.Add(Symbol(FcIcons.Folder, "bMuted", 14));
                else
                {
                    KeyValuePair<string, string> icon = FcIcons.Discipline(g.Name);
                    sp.Children.Add(Symbol(icon.Key, icon.Value, 15));
                }
            }
            else if (rowKind == "cat")
            {
                var c = (FmpCore.CatNode)node;
                c.Cb = cb;
                name = c.Name;
                sp.Children.Add(Symbol(FcIcons.Category(c.Name), "bMuted", 14));
            }
            else if (rowKind == "fam")
            {
                var f = (FmpCore.FamilyNode)node;
                f.Cb = cb;
                name = f.Name;
            }
            else
            {
                var t = (FmpCore.TypeNode)node;
                t.Cb = cb;
                name = t.Name;
            }

            var label = new TextBlock
            {
                Text = name, Margin = new Thickness(7, 0, 0, 0), MaxWidth = 460,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            };
            if (rowKind == "grp")
            {
                bool folder = ((FmpCore.GroupNode)node).IsFolder;
                label.FontWeight = folder ? FontWeights.SemiBold : FontWeights.Bold;
                if (!folder) label.FontSize = 14;
                Paint(label, TextBlock.ForegroundProperty, "Text");
            }
            else if (rowKind == "cat")
            {
                label.FontWeight = FontWeights.SemiBold;
                Paint(label, TextBlock.ForegroundProperty, "Blue");
            }
            else Paint(label, TextBlock.ForegroundProperty, rowKind == "fam" ? "Text" : "Muted");
            sp.Children.Add(label);

            if (rowKind == "grp" || rowKind == "cat" || rowKind == "fam")
            {
                var meta = new TextBlock { Margin = new Thickness(8, 0, 0, 0), FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
                Paint(meta, TextBlock.ForegroundProperty, "Muted");
                if (rowKind == "grp")
                {
                    var g = (FmpCore.GroupNode)node;
                    List<FmpCore.CatNode> inside = g.AllCats();
                    meta.Text = inside.Count + (inside.Count == 1 ? " category / " : " categories / ") + inside.Sum(c => c.Families.Count)
                                + " families / " + g.AllTypes().Count + " types";
                }
                else if (rowKind == "cat")
                {
                    var c = (FmpCore.CatNode)node;
                    meta.Text = c.Families.Count + " families / " + c.AllTypes().Count + " types";
                }
                else meta.Text = ((FmpCore.FamilyNode)node).Types.Count + " types";
                sp.Children.Add(meta);
            }
            border.Child = sp;
            return border;
        }

        private static bool IsExpanded(object node)
        {
            var g = node as FmpCore.GroupNode;
            if (g != null) return g.Expanded;
            var c = node as FmpCore.CatNode;
            return c != null ? c.Expanded : ((FmpCore.FamilyNode)node).Expanded;
        }

        private void Expand(object node, string nodeKind)
        {
            if (nodeKind == "grp")
            {
                // a discipline or folder opens back to how its categories were left
                ((FmpCore.GroupNode)node).Expanded = true;
                BuildTree(false);
                return;
            }
            Border row;
            IEnumerable<object> children;
            if (nodeKind == "cat")
            {
                var c = (FmpCore.CatNode)node;
                c.Expanded = true;
                SetChevron(c.Glyph, true);
                row = (Border)c.Row;
                children = c.Families.Cast<object>().ToList();
            }
            else
            {
                var f = (FmpCore.FamilyNode)node;
                f.Expanded = true;
                SetChevron(f.Glyph, true);
                row = (Border)f.Row;
                children = f.Types.Cast<object>().ToList();
            }
            int index = rowsPanel.Children.IndexOf(row) + 1;
            string childKind = nodeKind == "cat" ? "fam" : "typ";
            double indent = row.Padding.Left - 4 + 20;   // one step in from the row opened (MakeRow pads by indent + 4)
            foreach (object child in children)
            {
                Border childRow = MakeRow(child, childKind, indent);
                if (child is FmpCore.FamilyNode) ((FmpCore.FamilyNode)child).Row = childRow;
                else ((FmpCore.TypeNode)child).Row = childRow;
                rowsPanel.Children.Insert(index++, childRow);
            }
            SyncChecks();
        }

        private void Collapse(object node, string nodeKind)
        {
            if (nodeKind == "grp")
            {
                ((FmpCore.GroupNode)node).Expanded = false;
                BuildTree(false);
                return;
            }
            if (nodeKind == "cat")
            {
                var c = (FmpCore.CatNode)node;
                c.Expanded = false;
                SetChevron(c.Glyph, false);
                foreach (FmpCore.FamilyNode f in c.Families)
                {
                    if (f.Expanded) Collapse(f, "fam");
                    if (f.Row != null)
                    {
                        rowsPanel.Children.Remove((UIElement)f.Row);
                        f.Row = f.Cb = f.Glyph = null;
                    }
                }
            }
            else
            {
                var f = (FmpCore.FamilyNode)node;
                f.Expanded = false;
                SetChevron(f.Glyph, false);
                foreach (FmpCore.TypeNode t in f.Types)
                {
                    if (t.Row != null)
                    {
                        rowsPanel.Children.Remove((UIElement)t.Row);
                        t.Row = t.Cb = null;
                    }
                }
            }
        }

        /// <summary>Expand opens every discipline, folder and category; Collapse shuts them all down to the disciplines.</summary>
        private void ExpandAll(bool value)
        {
            foreach (FmpCore.GroupNode g in groups)
            {
                g.Expanded = value;
                if (g.Folder != null) g.Folder.Expanded = value;
            }
            foreach (FmpCore.CatNode cat in cats)
            {
                cat.Expanded = value;
                foreach (FmpCore.FamilyNode fam in cat.Families) fam.Expanded = false;
            }
            BuildTree(false);
        }

        // ---- selection -------------------------------------------------------------------------------

        private void OnCheck(object sender, RoutedEventArgs args)
        {
            var cb = (CheckBox)sender;
            var tag = (KeyValuePair<object, string>)cb.Tag;
            bool value = cb.IsChecked == true;
            if (tag.Value == "typ") ((FmpCore.TypeNode)tag.Key).Checked = value;
            else if (tag.Value == "fam") ((FmpCore.FamilyNode)tag.Key).SetAll(value);
            else if (tag.Value == "grp") ((FmpCore.GroupNode)tag.Key).SetAll(value);
            else ((FmpCore.CatNode)tag.Key).SetAll(value);
            SyncChecks();
            RefreshStatus();
        }

        private void SetAll(bool value)
        {
            foreach (FmpCore.CatNode cat in cats) cat.SetAll(value);
            SyncChecks();
            RefreshStatus();
        }

        private void SyncChecks()
        {
            foreach (FmpCore.GroupNode g in groups)
            {
                var gcb = g.Cb as CheckBox;
                if (gcb != null) gcb.IsChecked = g.State();
                var fcb = g.Folder != null ? g.Folder.Cb as CheckBox : null;
                if (fcb != null) fcb.IsChecked = g.Folder.State();
            }
            foreach (FmpCore.CatNode cat in cats)
            {
                var ccb = cat.Cb as CheckBox;
                if (ccb != null) ccb.IsChecked = cat.State();
                foreach (FmpCore.FamilyNode fam in cat.Families)
                {
                    var fcb = fam.Cb as CheckBox;
                    if (fcb != null) fcb.IsChecked = fam.State();
                    foreach (FmpCore.TypeNode typ in fam.Types)
                    {
                        var tcb = typ.Cb as CheckBox;
                        if (tcb != null) tcb.IsChecked = typ.Checked;
                    }
                }
            }
        }

        private void RefreshStatus(string extra = "")
        {
            int c, f, t;
            FmpCore.SelectionCounts(FmpCore.Selection(cats), out c, out f, out t);
            string text = c + " categories / " + f + " families / " + t + " types selected.";
            SetStatus(string.IsNullOrEmpty(extra) ? text : text + "   " + extra);
        }

        private void SetStatus(string text) { status.Text = text; }

        // ---- run -------------------------------------------------------------------------------------

        private FmpCore.PlacementRequest BuildRequest()
        {
            FmpCore.Settings c = Cfg;
            var req = new FmpCore.PlacementRequest
            {
                Groups = FmpCore.Selection(cats), Kind = kind, Scale = Scale, GroupGap = c.GroupGap, WorksetName = c.WorksetName,
                DoTagging = c.DoTagging, ShowHeadings = c.ShowHeadings, HeadingStyle = c.HeadingStyle,
                ShowResults = c.ShowResults, KeepOpen = c.KeepOpen, ZeroElevation = c.ZeroElevation,
                FamilyTagOffset = c.FamilyTagOffset, TypeTagOffset = c.TypeTagOffset, FamilySpacing = c.FamilySpacing,
                ColumnSpacing = c.ColumnSpacing, HeadingOffset = c.HeadingOffset,
            };
            if (req.DoTagging)
            {
                string wantFam = c.FamilyTag.Trim().ToLowerInvariant(), wantType = c.TypeTag.Trim().ToLowerInvariant();
                foreach (var pair in TagTypes)
                {
                    string low = pair.Key.Trim().ToLowerInvariant();
                    if (wantFam.Length > 0 && low == wantFam) req.FamilyTagId = pair.Value;
                    if (wantType.Length > 0 && low == wantType) req.TypeTagId = pair.Value;
                }
            }
            return req;
        }

        private void OnRun(object sender, RoutedEventArgs args)
        {
            if (Drawer.Intercept()) return;
            FmpCore.PlacementRequest req = BuildRequest();
            if (req.Groups.Count == 0)
            {
                SetStatus("Nothing selected - tick at least one family or type.");
                return;
            }
            int c, f, t;
            FmpCore.SelectionCounts(req.Groups, out c, out f, out t);
            FmpLog.Write("run: requested " + c + " categories / " + f + " families / " + t + " types, tag ids family "
                         + (req.FamilyTagId != null) + " type " + (req.TypeTagId != null));
            handler.Request = req;
            handler.Message = FmpUi.Message;
            handler.Hint = () => FmpUi.ShowHint("Click for family placement.");
            handler.Finish = keepOpen =>
            {
                if (keepOpen) Restore();
                else Shutdown();
            };
            SetStatus("Pick the start point in the active view...");
            Win.Hide();
            evt.Raise();
        }

        private void Restore()
        {
            try
            {
                Win.Show();
                Win.Activate();
                RefreshStatus();
            }
            catch (Exception)
            {
            }
        }

        private void Shutdown()
        {
            try
            {
                Win.Close();
            }
            catch (Exception)
            {
            }
        }

        // ---- lifecycle -------------------------------------------------------------------------------

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs args)
        {
            try
            {
                Drawer.Intercept();
            }
            catch (Exception)
            {
            }
            FmpCore.SaveSettings(Cfg);
            if (ReferenceEquals(current, this)) current = null;
            FmpLog.Write("window: closed");
        }
    }

    /// <summary>The Settings window (modal; edits a copy, so Cancel really discards).</summary>
    internal sealed class SettingsWindow
    {
        private static readonly string[][] ScaleFields =
        {
            new[] { "txtFamOff", "family_tag_offset" }, new[] { "txtTypeOff", "type_tag_offset" }, new[] { "txtVert", "family_spacing" },
            new[] { "txtCol", "column_spacing" }, new[] { "txtHeadOff", "heading_offset" },
        };

        // field, its note label, the scale its value is quoted at
        private static readonly object[][] Notes =
        {
            new object[] { "txtFamOff", "famOffLabel", 1.0 }, new object[] { "txtTypeOff", "typeOffLabel", 1.0 }, new object[] { "txtHeadOff", "headOffLabel", 50.0 },
        };

        private readonly PlacerWindow owner;
        private readonly Document doc;
        private readonly Window win;
        private FmpCore.Settings cfg;
        private double scale;
        private bool saved, scaleReady;
        private readonly FmpDrawer drawer;
        private readonly ComboBox cboScale, cboFam, cboType, cboHeadStyle, cboWs;
        private readonly TextBox txtGap;
        private readonly CheckBox chkTag, chkHead, chkResults, chkKeep, chkZeroElev;

        public SettingsWindow(PlacerWindow owner)
        {
            this.owner = owner;
            doc = owner.Doc;
            cfg = owner.Cfg.Clone();
            scale = owner.Scale;

            win = FmpUi.LoadWindow("SettingsWindow.xaml");
            FmpUi.Register(win, owner.OnThemeMode);
            try
            {
                win.Owner = owner.Win;
            }
            catch (Exception)
            {
            }

            cboScale = (ComboBox)win.FindName("cboScale");
            txtGap = (TextBox)win.FindName("txtGap");
            chkTag = (CheckBox)win.FindName("chkTag");
            cboFam = (ComboBox)win.FindName("cboFamTag");
            cboType = (ComboBox)win.FindName("cboTypeTag");
            chkHead = (CheckBox)win.FindName("chkHead");
            cboHeadStyle = (ComboBox)win.FindName("cboHeadStyle");
            chkResults = (CheckBox)win.FindName("chkResults");
            chkKeep = (CheckBox)win.FindName("chkKeepOpen");
            chkZeroElev = (CheckBox)win.FindName("chkZeroElev");
            cboWs = (ComboBox)win.FindName("cboWorkset");

            FillScale();
            FillTags();
            FillHeadingStyles();
            FillWorksets();
            ToFields();

            drawer = FmpUi.Chrome(win, (s, a) => win.Close());
            ((Button)win.FindName("btnCancel")).Click += (s, a) => win.Close();
            ((Button)win.FindName("btnSave")).Click += OnSave;
            ((Button)win.FindName("btnReset")).Click += OnReset;
            foreach (string[] field in ScaleFields) ((TextBox)win.FindName(field[0])).TextChanged += (s, a) => RefreshNotes();
        }

        // ---- population ------------------------------------------------------------------------------

        private void FillScale()
        {
            scaleReady = false;
            cboScale.Items.Clear();
            ComboBoxItem chosen = null;
            foreach (double value in FmpCore.ScaleChoices(scale))
            {
                var item = new ComboBoxItem { Content = "1:" + FmpCore.FmtNum(value), Tag = value };
                cboScale.Items.Add(item);
                if (Math.Abs(value - scale) < 1e-6) chosen = item;
            }
            cboScale.SelectedItem = chosen ?? cboScale.Items[0];
            cboScale.SelectionChanged += OnScale;
            scaleReady = true;
            double found = owner.ViewScaleOfActive();
            ((TextBlock)win.FindName("scaleLabel")).Text = found > 0
                ? "The active view is 1:" + FmpCore.FmtNum(found) + "." : "The active view reports no scale.";
        }

        /// <summary>Fills a combo from (label, tag) pairs. Returns the chosen item and whether the wanted label matched.</summary>
        private static ComboBoxItem Combo(ComboBox combo, IEnumerable<KeyValuePair<string, object>> entries, string wanted, string noneLabel, out bool matched)
        {
            combo.Items.Clear();
            ComboBoxItem chosen = null;
            if (noneLabel != null)
            {
                chosen = new ComboBoxItem { Content = noneLabel, Tag = null };
                combo.Items.Add(chosen);
            }
            string w = (wanted ?? "").Trim().ToLowerInvariant();
            matched = false;
            foreach (var entry in entries)
            {
                var item = new ComboBoxItem { Content = entry.Key, Tag = entry.Value };
                combo.Items.Add(item);
                if (w.Length > 0 && entry.Key.Trim().ToLowerInvariant() == w)
                {
                    chosen = item;
                    matched = true;
                }
            }
            if (chosen == null && combo.Items.Count > 0) chosen = (ComboBoxItem)combo.Items[0];
            combo.SelectedItem = chosen;
            return chosen;
        }

        private void FillTags()
        {
            bool m;
            List<KeyValuePair<string, object>> tags = owner.TagTypes.Select(p => new KeyValuePair<string, object>(p.Key, p.Value)).ToList();
            Combo(cboFam, tags, cfg.FamilyTag, "< none >", out m);
            Combo(cboType, tags, cfg.TypeTag, "< none >", out m);
            if (tags.Count == 0)
            {
                chkTag.IsChecked = false;
                chkTag.IsEnabled = false;
                chkTag.Content = "No Multi-Category tags are loaded";
            }
        }

        private void FillHeadingStyles()
        {
            List<KeyValuePair<string, object>> types = FmpRevit.TextNoteTypes(doc).Select(p => new KeyValuePair<string, object>(p.Key, p.Value.Id)).ToList();
            var label = (TextBlock)win.FindName("headStyleLabel");
            if (types.Count == 0)
            {
                cboHeadStyle.Items.Clear();
                cboHeadStyle.IsEnabled = false;
                label.Text = "No text styles in this project - headings cannot be placed.";
                return;
            }
            cboHeadStyle.IsEnabled = true;
            bool matched;
            ComboBoxItem chosen = Combo(cboHeadStyle, types, cfg.HeadingStyle, null, out matched);
            if (cfg.HeadingStyle.Length > 0 && !matched) label.Text = "\"" + cfg.HeadingStyle + "\" is not in this model - using \"" + chosen.Content + "\".";
            else label.Text = types.Count + " styles available.";
        }

        private void FillWorksets()
        {
            var label = (TextBlock)win.FindName("wsLabel");
            bool matched;
            if (!doc.IsWorkshared)
            {
                Combo(cboWs, new List<KeyValuePair<string, object>>(), "", "< active workset >", out matched);
                cboWs.IsEnabled = false;
                label.Text = "The model is not workshared - worksets do not apply.";
                return;
            }
            cboWs.IsEnabled = true;
            List<KeyValuePair<string, object>> names = FmpRevit.UserWorksets(doc).Select(p => new KeyValuePair<string, object>(p.Key, p.Key)).ToList();
            ComboBoxItem chosen = Combo(cboWs, names, cfg.WorksetName, "< active workset >", out matched);
            if (matched) label.Text = "Elements will be created on \"" + chosen.Tag + "\".";
            else if (cfg.WorksetName.Length > 0) label.Text = "Remembered workset \"" + cfg.WorksetName + "\" is not in this model - the active workset will be used.";
            else label.Text = "Elements will be created on the active workset.";
        }

        // ---- fields and the working copy -------------------------------------------------------------

        private void ToFields()
        {
            foreach (string[] field in ScaleFields) ((TextBox)win.FindName(field[0])).Text = FmpCore.FmtNum(cfg.GetScaled(field[1]));
            txtGap.Text = FmpCore.FmtNum(cfg.GroupGap);
            chkTag.IsChecked = cfg.DoTagging && chkTag.IsEnabled;
            chkHead.IsChecked = cfg.ShowHeadings;
            chkResults.IsChecked = cfg.ShowResults;
            chkKeep.IsChecked = cfg.KeepOpen;
            chkZeroElev.IsChecked = cfg.ZeroElevation;
            RefreshNotes();
        }

        private void FromFields()
        {
            FmpCore.Settings defaults = FmpCore.Settings.ScaledDefaults(scale);
            foreach (string[] field in ScaleFields)
            {
                double minimum = field[1] == "family_spacing" || field[1] == "column_spacing" ? 0.001 : 0.0;
                cfg.SetScaled(field[1], FmpCore.ToFloat(((TextBox)win.FindName(field[0])).Text, defaults.GetScaled(field[1]), minimum));
            }
            cfg.GroupGap = FmpCore.ToFloat(txtGap.Text, 100.0, 0.0);
            cfg.DoTagging = chkTag.IsChecked == true;
            cfg.ShowHeadings = chkHead.IsChecked == true;
            cfg.ShowResults = chkResults.IsChecked == true;
            cfg.KeepOpen = chkKeep.IsChecked == true;
            cfg.ZeroElevation = chkZeroElev.IsChecked == true;
            cfg.FamilyTag = Picked(cboFam);
            cfg.TypeTag = Picked(cboType);
            cfg.HeadingStyle = Picked(cboHeadStyle);
            var ws = cboWs.SelectedItem as ComboBoxItem;
            cfg.WorksetName = ws != null && ws.Tag != null ? ws.Tag.ToString() : "";
        }

        private static string Picked(ComboBox combo)
        {
            var item = combo.SelectedItem as ComboBoxItem;
            if (item == null || item.Tag == null) return "";
            return item.Content == null ? "" : item.Content.ToString();
        }

        private void RefreshNotes()
        {
            FmpCore.Settings defaults = FmpCore.Settings.ScaledDefaults(scale);
            foreach (object[] note in Notes)
            {
                string field = (string)note[0];
                string key = ScaleFields.First(f => f[0] == field)[1];
                double shown = FmpCore.ToFloat(((TextBox)win.FindName(field)).Text, defaults.GetScaled(key), 0.0);
                double quoted = (double)note[2];
                double at = shown * (quoted / Math.Max(scale, 1e-9));
                var label = win.FindName((string)note[1]) as TextBlock;
                if (label != null) label.Text = FmpCore.FmtNum(at) + " mm at 1:" + FmpCore.FmtNum(quoted);
            }
        }

        // ---- actions ---------------------------------------------------------------------------------

        private void OnScale(object sender, SelectionChangedEventArgs args)
        {
            var item = cboScale.SelectedItem as ComboBoxItem;
            if (!scaleReady || item == null) return;
            double newScale = (double)item.Tag;
            if (Math.Abs(newScale - scale) < 1e-9) return;
            FromFields();
            cfg.Rescale(scale, newScale);
            scale = newScale;
            ToFields();
        }

        private void OnReset(object sender, RoutedEventArgs args)
        {
            if (drawer.Intercept()) return;
            string keepTheme = cfg.Theme;
            cfg = FmpCore.Settings.ScaledDefaults(scale);
            cfg.Theme = keepTheme;
            FillTags();
            FillHeadingStyles();
            FillWorksets();
            ToFields();
        }

        private void OnSave(object sender, RoutedEventArgs args)
        {
            if (drawer.Intercept()) return;
            FromFields();
            // the theme is changed live by the chip, never by Save or Cancel
            cfg.Theme = FmpUi.Mode;
            owner.Cfg = cfg;
            owner.Scale = scale;
            saved = true;
            win.Close();
        }

        public bool Show()
        {
            win.ShowDialog();
            return saved;
        }
    }
}
