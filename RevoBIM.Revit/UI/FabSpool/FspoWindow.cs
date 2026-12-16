using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FabSpool;
using RevoBIM.Tools.FabTools;
using RevoBIM.UI.FabTools;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.FabSpool
{
    /// <summary>FAB Spool / Section: where, how to group, how to name, then write. Clear colours takes the spool colours off the view.</summary>
    public sealed class FspoWindow : FabWindow
    {
        private readonly FabSettings _s;
        private readonly RadioButton _sel, _view, _project, _floor;
        private readonly ComboBox _level;
        private readonly List<ElementId> _levelIds;
        private readonly CheckBox _perFloor, _colour, _duct, _pipe, _cont;
        private readonly TextBox _max, _pattern, _start, _digits, _param;
        private bool _clear;

        private FspoWindow(UIApplication uiapp, int selected)
            : base(FspoCore.Tool, "Group fabrication parts into numbered spools by run and floor.", "FabSpool", FspoCore.Version, 560, uiapp)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            _s = new FabSettings(FspoCore.SettingsFile, "scope", "view", "per_floor", "1", "max", "0", "pattern", "{level}-{service}-{n}",
                                 "start", "1", "digits", "2", "param", "", "colour", "1", "duct", "1", "pipe", "1", "containment", "1");
            Heading("Which parts");
            _sel = Radio("scope", "Selected parts" + (selected > 0 ? " (" + selected + ")" : ""), selected > 0 && _s.Get("scope") == "selection");
            _sel.IsEnabled = selected > 0;
            _view = Radio("scope", "Active view", _s.Get("scope") == "view" || (_s.Get("scope") == "selection" && selected == 0));
            _project = Radio("scope", "Entire project", _s.Get("scope") == "project");
            var fl = new WrapPanel();
            _floor = Radio("scope", "Floor:", _s.Get("scope") == "floor", fl);
            _floor.Margin = new System.Windows.Thickness(0, 3, 12, 3);
            List<Level> levels = Fab.Levels(doc);
            _levelIds = levels.Select(l => l.Id).ToList();
            _level = Combo(levels.Select(l => l.Name), doc.ActiveView.GenLevel != null ? doc.ActiveView.GenLevel.Name : null);
            _level.SelectionChanged += (o, e) => _floor.IsChecked = true;
            fl.Children.Add(_level);
            Body.Children.Add(fl);
            var cats = new WrapPanel();
            _duct = Check("Ductwork", _s.On("duct"), cats);
            _pipe = Check("Pipework", _s.On("pipe"), cats);
            _cont = Check("Containment", _s.On("containment"), cats);
            foreach (CheckBox c in new[] { _duct, _pipe, _cont }) c.Margin = new System.Windows.Thickness(0, 3, 16, 3);
            Body.Children.Add(cats);

            Heading("Spools");
            Note("A spool is a connected run of the parts chosen.");
            _perFloor = Check("Start a new spool at each floor", _s.On("per_floor"));
            _max = Box(_s.Get("max"));
            Row("Most parts in a spool (0 = no limit)", _max);

            Heading("Names");
            _pattern = Box(_s.Get("pattern"), 220);
            Row("Pattern", _pattern);
            Note("{level} the floor, {service} the service abbreviation, {n} the number. Numbers count up for each name before {n}.");
            _start = Box(_s.Get("start"), 60);
            Row("First number", _start);
            _digits = Box(_s.Get("digits"), 60);
            Row("Digits", _digits);
            _param = Box(_s.Get("param"), 220);
            Row("Also write to parameter", _param);
            Note("The name always goes to the parts' Spool. Leave the parameter empty for Spool only.");
            _colour = Check("Colour each spool in the active view", _s.On("colour"));

            AddButton("Number spools", true, (o, e) => Ok());
            AddButton("Clear colours", false, (o, e) => { _clear = true; Ok(); });
            AddButton("Cancel", false, (o, e) => Close());
        }

        public static void Run(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            List<FabricationPart> sel = Fab.Selected(uidoc, p => !Fab.IsHanger(p));
            var w = new FspoWindow(uiapp, sel.Count);
            if (w.ShowDialog() != true) return;
            if (w._clear)
            {
                int n = FspoCore.Clear(doc, doc.ActiveView);
                TaskDialog.Show("RevoBIM " + FspoCore.Tool, "Colours taken off " + n + " fabrication part(s) in this view.");
                return;
            }

            var o = new FspoOptions
            {
                PerFloor = w._perFloor.IsChecked == true, MaxParts = (int)Math.Max(0, Num(w._max, 0)),
                Pattern = string.IsNullOrWhiteSpace(w._pattern.Text) ? "{level}-{service}-{n}" : w._pattern.Text.Trim(),
                Start = (int)Num(w._start, 1), Digits = (int)Math.Max(1, Num(w._digits, 2)), Parameter = (w._param.Text ?? "").Trim(),
                Colour = w._colour.IsChecked == true,
            };
            if (!o.Pattern.Contains("{n}")) o.Pattern += "-{n}";
            var cats = new Fab.Cats { Duct = w._duct.IsChecked == true, Pipe = w._pipe.IsChecked == true, Containment = w._cont.IsChecked == true };
            string scope = w._sel.IsChecked == true ? "selection" : w._project.IsChecked == true ? "project" : w._floor.IsChecked == true ? "floor" : "view";
            w._s.Set("scope", scope); w._s.Set("per_floor", o.PerFloor); w._s.Set("max", o.MaxParts); w._s.Set("pattern", o.Pattern);
            w._s.Set("start", o.Start); w._s.Set("digits", o.Digits); w._s.Set("param", o.Parameter); w._s.Set("colour", o.Colour);
            w._s.Set("duct", cats.Duct); w._s.Set("pipe", cats.Pipe); w._s.Set("containment", cats.Containment);
            w._s.Save();

            Fab.Scope sc = scope == "selection" ? Fab.Scope.Selection : scope == "project" ? Fab.Scope.Project : scope == "floor" ? Fab.Scope.Level : Fab.Scope.ActiveView;
            ElementId level = w._level.SelectedIndex >= 0 ? w._levelIds[w._level.SelectedIndex] : ElementId.InvalidElementId;
            List<FabricationPart> parts = Fab.Collect(doc, doc.ActiveView, sc, level, cats, sel.Select(p => p.Id).ToList());

            var log = new FabLog(FspoCore.DebugFile, FspoCore.Tool, FspoCore.Version);
            log.Write("options: scope " + scope + ", " + parts.Count + " part(s), per floor " + o.PerFloor + ", max " + o.MaxParts +
                      ", pattern '" + o.Pattern + "', start " + o.Start + ", digits " + o.Digits + ", parameter '" + o.Parameter + "', colour " + o.Colour);
            if (parts.Count == 0) { TaskDialog.Show("RevoBIM " + FspoCore.Tool, "No fabrication parts found there."); return; }
            List<FspoGroup> groups = FspoCore.Group(doc, parts, o);
            var notes = new List<string>();
            int written = FspoCore.Write(doc, doc.ActiveView, groups, o, notes, log);
            foreach (string n in notes) log.Write("note: " + n);
            TaskDialog.Show("RevoBIM " + FspoCore.Tool, groups.Count + " spool(s), " + written + " part(s) named, from " +
                            groups.First().Name + " to " + groups.Last().Name + "." +
                            (notes.Count > 0 ? "\n\n" + notes.Count + " problem(s), e.g.:\n" + string.Join("\n", notes.Take(5)) : "") + "\n\nDetails: " + log.Path_);
        }
    }
}
