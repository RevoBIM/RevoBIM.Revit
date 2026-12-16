using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FabSpec;
using RevoBIM.Tools.FabTools;
using RevoBIM.UI.FabTools;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Grid = System.Windows.Controls.Grid;

namespace RevoBIM.UI.FabSpec
{
    /// <summary>FAB Spec Setter: the size rules as rows, where to look, then Check (list what differs) or Apply.</summary>
    public sealed class FspcWindow : FabWindow
    {
        private const string Keep = "(keep)";
        private readonly FabSettings _s;
        private readonly FspcCatalog _cat;
        private readonly StackPanel _rules = new StackPanel();
        private readonly List<Func<FspcRule>> _readers = new List<Func<FspcRule>>();
        private readonly RadioButton _sel, _view, _project, _floor;
        private readonly ComboBox _level;
        private readonly List<ElementId> _levelIds;
        private readonly CheckBox _duct, _pipe, _cont;
        private bool _apply;

        private FspcWindow(UIApplication uiapp, FspcCatalog cat, int selected)
            : base(FspcCore.Tool, "Size rules for specification, material and insulation" + (cat.HasSeams ? ", seams and stiffeners." : " (seams and stiffeners need Revit 2027)."),
                   "FabSpec", FspcCore.Version, cat.HasSeams ? 1180 : 900, uiapp)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            _cat = cat;
            _s = new FabSettings(FspcCore.SettingsFile, "scope", "view", "duct", "1", "pipe", "0", "containment", "0");

            Heading("Rules (the first that fits a part is used)");
            Body.Children.Add(Header());
            Body.Children.Add(_rules);
            List<string> saved = _s.Series("rule");
            if (saved.Count == 0) AddRule(new FspcRule());
            foreach (string r in saved) AddRule(FspcRule.Load(r));
            var add = new Button { Content = "+ Add rule", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 4, 0, 0) };
            add.Click += (o, e) => AddRule(new FspcRule());
            Body.Children.Add(add);
            Note("Size is the largest side, or the diameter, of the part's first end, in mm: from (included) up to (not included). (keep) leaves that value alone.");

            Heading("Which parts");
            var sc = new WrapPanel();
            _sel = Radio("scope", "Selected (" + selected + ")", selected > 0 && _s.Get("scope") == "selection", sc);
            _sel.IsEnabled = selected > 0;
            _view = Radio("scope", "Active view", _s.Get("scope") == "view" || (_s.Get("scope") == "selection" && selected == 0), sc);
            _project = Radio("scope", "Entire project", _s.Get("scope") == "project", sc);
            _floor = Radio("scope", "Floor:", _s.Get("scope") == "floor", sc);
            foreach (RadioButton r in new[] { _sel, _view, _project, _floor }) r.Margin = new Thickness(0, 3, 14, 3);
            List<Level> levels = Fab.Levels(doc);
            _levelIds = levels.Select(l => l.Id).ToList();
            _level = Combo(levels.Select(l => l.Name), doc.ActiveView.GenLevel != null ? doc.ActiveView.GenLevel.Name : null);
            _level.SelectionChanged += (o, e) => _floor.IsChecked = true;
            sc.Children.Add(_level);
            Body.Children.Add(sc);
            var cats = new WrapPanel();
            _duct = Check("Ductwork", _s.On("duct"), cats);
            _pipe = Check("Pipework", _s.On("pipe"), cats);
            _cont = Check("Containment", _s.On("containment"), cats);
            foreach (CheckBox c in new[] { _duct, _pipe, _cont }) c.Margin = new Thickness(0, 3, 16, 3);
            Body.Children.Add(cats);

            AddButton("Apply", true, (o, e) => { _apply = true; Ok(); }).IsDefault = false;
            AddButton("Check only", false, (o, e) => { _apply = false; Ok(); });
            AddButton("Cancel", false, (o, e) => Close());
        }

        private double[] Widths()
        {
            return _cat.HasSeams ? new double[] { 70, 70, 100, 200, 200, 170, 140, 140, 30 } : new double[] { 70, 70, 100, 220, 220, 180, 30 };
        }

        private Grid Header()
        {
            var g = Cols();
            string[] heads = _cat.HasSeams
                ? new[] { "From mm", "To mm", "Shape", "Specification", "Material", "Insulation", "Seams", "Stiffeners", "" }
                : new[] { "From mm", "To mm", "Shape", "Specification", "Material", "Insulation", "" };
            for (int i = 0; i < heads.Length; i++)
            {
                var t = new TextBlock { Text = heads[i], Foreground = P.Sub, Margin = new Thickness(2, 0, 2, 2) };
                Grid.SetColumn(t, i);
                g.Children.Add(t);
            }
            return g;
        }

        private Grid Cols()
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            foreach (double w in Widths()) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
            return g;
        }

        private ComboBox Pick(Dictionary<string, int> names, string value)
        {
            var items = new List<string> { Keep };
            items.AddRange(names.Keys.OrderBy(k => k));
            return Combo(items, string.IsNullOrEmpty(value) ? Keep : value);
        }

        private void AddRule(FspcRule r)
        {
            Grid g = Cols();
            TextBox from = Box(N(r.From), 64), to = Box(N(r.To), 64);
            ComboBox shape = Combo(FspcCore.Shapes, r.Shape), spec = Pick(_cat.Specs, r.Spec), mat = Pick(_cat.Materials, r.Material),
                     ins = Pick(_cat.Insulations, r.Insulation);
            ComboBox seam = _cat.HasSeams ? Pick(_cat.Seams, r.Seam) : null, stiff = _cat.HasSeams ? Pick(_cat.Stiffeners, r.Stiffener) : null;
            var cells = new List<FrameworkElement> { from, to, shape, spec, mat, ins };
            if (_cat.HasSeams) { cells.Add(seam); cells.Add(stiff); }
            var remove = new Button { Content = "x", Width = 24, ToolTip = "Remove this rule" };
            cells.Add(remove);
            for (int i = 0; i < cells.Count; i++)
            {
                cells[i].Margin = new Thickness(2, 0, 2, 0);
                Grid.SetColumn(cells[i], i);
                g.Children.Add(cells[i]);
            }
            Func<ComboBox, string> val = c => c == null || (c.SelectedItem as string) == Keep ? "" : c.SelectedItem as string ?? "";
            Func<FspcRule> read = () => new FspcRule
            {
                From = Num(from, 0), To = Num(to, 100000), Shape = shape.SelectedItem as string ?? "Any",
                Spec = val(spec), Material = val(mat), Insulation = val(ins), Seam = val(seam), Stiffener = val(stiff),
            };
            _readers.Add(read);
            remove.Click += (o, e) => { _rules.Children.Remove(g); _readers.Remove(read); };
            _rules.Children.Add(g);
        }

        public static void Run(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            FspcCatalog cat = FspcCatalog.Read(doc);
            if (cat.Specs.Count == 0 && cat.Materials.Count == 0)
            {
                TaskDialog.Show("RevoBIM " + FspcCore.Tool, "This project has no fabrication configuration loaded.");
                return;
            }
            List<FabricationPart> sel = Fab.Selected(uidoc, p => !Fab.IsHanger(p));
            var w = new FspcWindow(uiapp, cat, sel.Count);
            if (w.ShowDialog() != true) return;

            List<FspcRule> rules = w._readers.Select(r => r()).ToList();
            w._s.ClearSeries("rule");
            for (int i = 0; i < rules.Count; i++) w._s.Set("rule" + (i + 1), rules[i].Save());
            var cats = new Fab.Cats { Duct = w._duct.IsChecked == true, Pipe = w._pipe.IsChecked == true, Containment = w._cont.IsChecked == true };
            string scope = w._sel.IsChecked == true ? "selection" : w._project.IsChecked == true ? "project" : w._floor.IsChecked == true ? "floor" : "view";
            w._s.Set("scope", scope); w._s.Set("duct", cats.Duct); w._s.Set("pipe", cats.Pipe); w._s.Set("containment", cats.Containment);
            w._s.Save();

            Fab.Scope sc = scope == "selection" ? Fab.Scope.Selection : scope == "project" ? Fab.Scope.Project : scope == "floor" ? Fab.Scope.Level : Fab.Scope.ActiveView;
            ElementId level = w._level.SelectedIndex >= 0 ? w._levelIds[w._level.SelectedIndex] : ElementId.InvalidElementId;
            List<FabricationPart> parts = Fab.Collect(doc, doc.ActiveView, sc, level, cats, sel.Select(p => p.Id).ToList());

            var log = new FabLog(FspcCore.DebugFile, FspcCore.Tool, FspcCore.Version);
            log.Write("options: " + (w._apply ? "apply" : "check") + ", scope " + scope + ", " + parts.Count + " part(s)");
            foreach (FspcRule r in rules) log.Write("rule: " + r.Save());
            var notes = new List<string>();
            List<FspcFinding> found = FspcCore.Run(doc, parts, rules, cat, w._apply, notes, log);
            foreach (string n in notes) log.Write("refused: " + n);
            List<ElementId> ids = found.Select(f => f.Part.Id).ToList();
            if (ids.Count > 0) uidoc.Selection.SetElementIds(ids);
            TaskDialog.Show("RevoBIM " + FspcCore.Tool,
                (w._apply ? found.Count + " of " + parts.Count + " part(s) changed." : found.Count + " of " + parts.Count + " part(s) do not follow the rules" + (found.Count > 0 ? " (selected)." : ".")) +
                (found.Count > 0 ? "\n\ne.g.\n" + string.Join("\n", found.Take(5).Select(f => f.Part.Id + ": " + string.Join("; ", f.Changes))) : "") +
                (notes.Count > 0 ? "\n\n" + notes.Count + " value(s) Revit refused, e.g.:\n" + string.Join("\n", notes.Take(4)) : "") + "\n\nDetails: " + log.Path_);
        }
    }
}
