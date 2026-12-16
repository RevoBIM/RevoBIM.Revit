using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FabSplit;
using RevoBIM.Tools.FabTools;
using RevoBIM.UI.FabTools;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.FabSplit
{
    /// <summary>
    /// FAB Split: the options window, then the split. "Selected straights" uses the Revit selection (or asks for straights);
    /// active view and project take every fabrication straight there. Clicked points asks for clicks after the window closes.
    /// </summary>
    public sealed class FspWindow : FabWindow
    {
        private readonly FabSettings _s;
        private readonly RadioButton _every, _levels, _grids, _click, _sel, _view, _project;
        private readonly TextBox _everyMm, _offsetMm, _minMm;
        private readonly CheckBox _duct, _pipe, _cont;

        private FspWindow(UIApplication uiapp, int selected)
            : base(FspCore.Tool, "Split fabrication straights at set lengths, levels, grids or clicked points.", "FabSplit", FspCore.Version, 520, uiapp)
        {
            _s = new FabSettings(FspCore.SettingsFile, "mode", "every", "every_mm", "1200", "offset_mm", "0", "min_mm", "100", "scope", "selection",
                                 "duct", "1", "pipe", "1", "containment", "1");
            Heading("Split");
            _every = Radio("mode", "Every", _s.Get("mode") == "every");
            _everyMm = Box(_s.Get("every_mm"));
            Row("   length (mm)", _everyMm);
            _levels = Radio("mode", "Where it crosses a level", _s.Get("mode") == "levels");
            _offsetMm = Box(_s.Get("offset_mm"));
            Row("   above the level (mm)", _offsetMm);
            _grids = Radio("mode", "Where it crosses a grid line (in plan)", _s.Get("mode") == "grids");
            _click = Radio("mode", "At points I click", _s.Get("mode") == "click");
            _minMm = Box(_s.Get("min_mm"));
            Row("Shortest piece left (mm)", _minMm);

            Heading("Which straights");
            _sel = Radio("scope", "Selected straights" + (selected > 0 ? " (" + selected + ")" : " (asks for them)"), _s.Get("scope") == "selection");
            _view = Radio("scope", "Every straight in the active view", _s.Get("scope") == "view");
            _project = Radio("scope", "Every straight in the project", _s.Get("scope") == "project");
            var cats = new WrapPanel();
            _duct = Check("Ductwork", _s.On("duct"), cats);
            _pipe = Check("Pipework", _s.On("pipe"), cats);
            _cont = Check("Containment", _s.On("containment"), cats);
            foreach (CheckBox c in new[] { _duct, _pipe, _cont }) c.Margin = new System.Windows.Thickness(0, 3, 16, 3);
            Body.Children.Add(cats);
            Note("Clicked points always ask for the straight you click.");

            AddButton("Split", true, (o, e) => Ok());
            AddButton("Cancel", false, (o, e) => Close());
        }

        public static void Run(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            List<FabricationPart> sel = Fab.Selected(uidoc, Fab.IsStraight);
            var w = new FspWindow(uiapp, sel.Count);
            if (w.ShowDialog() != true) return;

            FspMode mode = w._every.IsChecked == true ? FspMode.Every : w._levels.IsChecked == true ? FspMode.Levels
                         : w._grids.IsChecked == true ? FspMode.Grids : FspMode.Click;
            double every = Num(w._everyMm, 1200), offset = Num(w._offsetMm, 0), min = Math.Max(0, Num(w._minMm, 100));
            var cats = new Fab.Cats { Duct = w._duct.IsChecked == true, Pipe = w._pipe.IsChecked == true, Containment = w._cont.IsChecked == true };
            string scope = w._project.IsChecked == true ? "project" : w._view.IsChecked == true ? "view" : "selection";
            w._s.Set("mode", mode.ToString().ToLowerInvariant());
            w._s.Set("every_mm", every); w._s.Set("offset_mm", offset); w._s.Set("min_mm", min); w._s.Set("scope", scope);
            w._s.Set("duct", cats.Duct); w._s.Set("pipe", cats.Pipe); w._s.Set("containment", cats.Containment);
            w._s.Save();

            var log = new FabLog(FspCore.DebugFile, FspCore.Tool, FspCore.Version);
            log.Write("options: mode " + mode + ", every " + every + " mm, level offset " + offset + " mm, min piece " + min + " mm, scope " + scope);
            var notes = new List<string>();
            int made = 0, touched = 0;

            if (mode == FspMode.Click)
            {
                while (true)
                {
                    XYZ pt;
                    FabricationPart p = Fab.Pick(uidoc, Fab.IsStraight, "FAB Split: click on a straight where it should be split (Esc to finish)", out pt, true);
                    if (p == null) break;
                    using (var t = new Transaction(doc, "RevoBIM FAB Split"))
                    {
                        Fab.Quiet(t);
                        t.Start();
                        int n = FspCore.SplitAt(doc, p, new List<XYZ> { pt }, min, notes);
                        if (n > 0) { t.Commit(); made += n; touched++; } else t.RollBack();
                    }
                    log.Write("click: " + p.Id + " at " + Fab.Pt(pt) + " -> " + made + " split(s) so far");
                }
            }
            else
            {
                List<FabricationPart> straights;
                if (scope == "selection")
                {
                    straights = sel.Count > 0 ? sel : Fab.PickMany(uidoc, Fab.IsStraight, "FAB Split: select the straights to split, then Finish");
                }
                else
                {
                    straights = Fab.Collect(doc, doc.ActiveView, scope == "project" ? Fab.Scope.Project : Fab.Scope.ActiveView, null, cats)
                                   .Where(Fab.IsStraight).ToList();
                }
                log.Write("straights: " + straights.Count);
                using (var t = new Transaction(doc, "RevoBIM FAB Split"))
                {
                    Fab.Quiet(t);
                    t.Start();
                    foreach (FabricationPart p in straights)
                    {
                        List<XYZ> pts = FspCore.Points(doc, p, mode, every, offset);
                        if (pts.Count == 0) continue;
                        int n = FspCore.SplitAt(doc, p, pts, min, notes);
                        log.Write("split: " + p.Id + " " + pts.Count + " point(s) -> " + n);
                        made += n;
                        if (n > 0) touched++;
                    }
                    if (made > 0) t.Commit(); else t.RollBack();
                }
            }

            foreach (string n in notes) log.Write("note: " + n);
            log.Write("result: " + made + " split(s) on " + touched + " straight(s)");
            if (mode != FspMode.Click || notes.Count > 0)
                TaskDialog.Show("RevoBIM " + FspCore.Tool, made + " split(s) made on " + touched + " straight(s)." +
                                (notes.Count > 0 ? "\n\n" + notes.Count + " point(s) skipped, e.g.:\n" + string.Join("\n", notes.Take(6)) +
                                                   "\n\nAll of them in " + log.Path_ : ""));
        }
    }
}
