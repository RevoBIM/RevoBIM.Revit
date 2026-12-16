using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FabOffset;
using RevoBIM.Tools.FabTools;
using RevoBIM.UI.FabTools;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.FabOffset
{
    /// <summary>FAB Offset: which way and how far, then move and rejoin.</summary>
    public sealed class FofWindow : FabWindow
    {
        private readonly FabSettings _s;
        private readonly RadioButton _up, _down, _left, _right, _fwd, _back;
        private readonly TextBox _mm;
        private readonly CheckBox _rejoin;

        private FofWindow(UIApplication uiapp, int count)
            : base(FofCore.Tool, count + " part(s) selected. Move them and join them back to the run.", "FabOffset", FofCore.Version, 460, uiapp)
        {
            _s = new FabSettings(FofCore.SettingsFile, "dir", "up", "mm", "300", "rejoin", "1");
            Heading("Which way");
            var g = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            _up = Radio("dir", "Up", _s.Get("dir") == "up", g);
            _down = Radio("dir", "Down", _s.Get("dir") == "down", g);
            _left = Radio("dir", "Left (on screen)", _s.Get("dir") == "left", g);
            _right = Radio("dir", "Right (on screen)", _s.Get("dir") == "right", g);
            _fwd = Radio("dir", "Up the screen", _s.Get("dir") == "fwd", g);
            _back = Radio("dir", "Down the screen", _s.Get("dir") == "back", g);
            Body.Children.Add(g);
            _mm = Box(_s.Get("mm"));
            Row("Distance (mm)", _mm);
            _rejoin = Check("Join them back to the run (Stretch and Fit adds the offset fittings)", _s.On("rejoin"));
            Note("Left, right, up and down the screen follow the active view. In a section, up the screen is height.");
            AddButton("Move", true, (o, e) => Ok());
            AddButton("Cancel", false, (o, e) => Close());
        }

        public static void Run(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            List<FabricationPart> sel = Fab.Selected(uidoc, p => !Fab.IsHanger(p));
            if (sel.Count == 0) sel = Fab.PickMany(uidoc, p => !Fab.IsHanger(p), "FAB Offset: select the parts to move, then Finish");
            if (sel.Count == 0) return;
            var w = new FofWindow(uiapp, sel.Count);
            if (w.ShowDialog() != true) return;

            double mm = Num(w._mm, 300);
            View v = doc.ActiveView;
            XYZ right = v.RightDirection, upScreen = v.UpDirection;
            string dir = w._up.IsChecked == true ? "up" : w._down.IsChecked == true ? "down" : w._left.IsChecked == true ? "left"
                       : w._right.IsChecked == true ? "right" : w._fwd.IsChecked == true ? "fwd" : "back";
            XYZ unit = dir == "up" ? XYZ.BasisZ : dir == "down" ? -XYZ.BasisZ : dir == "left" ? -right : dir == "right" ? right
                     : dir == "fwd" ? upScreen : -upScreen;
            w._s.Set("dir", dir); w._s.Set("mm", mm); w._s.Set("rejoin", w._rejoin.IsChecked == true);
            w._s.Save();

            var log = new FabLog(FofCore.DebugFile, FofCore.Tool, FofCore.Version);
            log.Write("options: " + dir + " " + mm + " mm, view '" + v.Name + "', rejoin " + (w._rejoin.IsChecked == true));
            FofResult r = FofCore.Move(doc, sel, unit.Normalize().Multiply(Fab.Ft(mm)), w._rejoin.IsChecked == true, log);
            List<ElementId> open = r.Open.Distinct().Where(id => doc.GetElement(id) != null).ToList();
            if (open.Count > 0) uidoc.Selection.SetElementIds(open);
            if (r.Boundaries > 0 && r.Rejoined < r.Boundaries || r.Notes.Count > 0)
                TaskDialog.Show("RevoBIM " + FofCore.Tool, "Moved " + r.Moved + " part(s). " + r.Rejoined + " of " + r.Boundaries + " joint(s) remade." +
                                (open.Count > 0 ? "\n\nNot joined (the parts are selected):\n" + string.Join("\n", r.Notes.Take(6)) +
                                                  "\n\nRevit's Route and Fill or FAB Connect can finish these." : "") + "\n\nDetails: " + log.Path_);
        }
    }
}
