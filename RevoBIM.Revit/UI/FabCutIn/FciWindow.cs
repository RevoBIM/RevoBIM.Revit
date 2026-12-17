using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FabCutIn;
using RevoBIM.Tools.FabTools;
using RevoBIM.UI.FabTools;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.FabCutIn
{
    /// <summary>FAB Cut-In: pick the service and button, how to place, then place.</summary>
    public sealed class FciWindow : FabWindow
    {
        private readonly FabSettings _s;
        private readonly List<FabricationService> _services;
        private List<FabricationServiceButton> _buttons = new List<FabricationServiceButton>();
        private readonly ComboBox _service, _button;
        private readonly RadioButton _click, _every, _next;
        private readonly TextBox _everyMm, _nextMm;

        private FciWindow(UIApplication uiapp, List<FabricationService> services, string startService, int selected)
            : base(FciCore.Tool, "Cut a damper, access door or any fitting into fabrication straights.", "FabCutIn", FciCore.Version, 560, uiapp)
        {
            _s = new FabSettings(FciCore.SettingsFile, "mode", "click", "every_mm", "3000", "next_mm", "300");
            _services = services;
            Heading("What to put in");
            _service = Combo(services.Select(s => s.Name), startService ?? _s.Get("service"));
            Row("Service", _service);
            _button = Combo(Array.Empty<string>());
            Row("Button", _button);
            _service.SelectionChanged += (o, e) => FillButtons(null);
            FillButtons(_s.Get("button"));
            Note("The part is made at the size of the straight it goes into. A tap (e.g. an access door) is placed as a tap.");

            Heading("Where");
            _click = Radio("mode", "At points I click on straights", _s.Get("mode") == "click");
            _every = Radio("mode", "Along the " + (selected > 0 ? selected + " selected straight(s)" : "straights I select") + ", every", _s.Get("mode") == "every");
            _everyMm = Box(_s.Get("every_mm"));
            Row("   spacing (mm)", _everyMm);
            _next = Radio("mode", "Next to each fitting on the " + (selected > 0 ? "selected" : "chosen") + " straights", _s.Get("mode") == "next");
            _nextMm = Box(_s.Get("next_mm"));
            Row("   distance from the fitting (mm)", _nextMm);

            AddButton("Place", true, (o, e) => { if (Button() != null) Ok(); else Status.Text = "Pick a button first."; });
            AddButton("Cancel", false, (o, e) => Close());
        }

        private void FillButtons(string want)
        {
            _button.Items.Clear();
            FabricationService s = _service.SelectedIndex >= 0 ? _services[_service.SelectedIndex] : null;
            _buttons = FciCore.Usable(s);
            foreach (FabricationServiceButton b in _buttons) _button.Items.Add(FciCore.Label(s, b));
            if (want != null && _button.Items.Contains(want)) _button.SelectedItem = want;
            else if (_button.Items.Count > 0) _button.SelectedIndex = 0;
        }

        private FabricationServiceButton Button()
        {
            return _button.SelectedIndex >= 0 && _button.SelectedIndex < _buttons.Count ? _buttons[_button.SelectedIndex] : null;
        }

        public static void Run(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            List<FabricationService> services = Fab.Services(doc);
            if (services.Count == 0)
            {
                TaskDialog.Show("RevoBIM " + FciCore.Tool, "This project has no fabrication services loaded.");
                return;
            }
            List<FabricationPart> sel = Fab.Selected(uidoc, Fab.IsStraight);
            string start = null;
            try { if (sel.Count > 0) start = sel[0].ServiceName; } catch (Exception) { }
            var w = new FciWindow(uiapp, services, start, sel.Count);
            if (w.ShowDialog() != true) return;

            FabricationService service = services[w._service.SelectedIndex];
            FabricationServiceButton button = w.Button();
            string mode = w._click.IsChecked == true ? "click" : w._every.IsChecked == true ? "every" : "next";
            double every = Num(w._everyMm, 3000), next = Num(w._nextMm, 300);
            w._s.Set("service", service.Name);
            w._s.Set("button", w._button.SelectedItem as string ?? "");
            w._s.Set("mode", mode); w._s.Set("every_mm", every); w._s.Set("next_mm", next);
            w._s.Save();

            var log = new FabLog(FciCore.DebugFile, FciCore.Tool, FciCore.Version);
            log.Write("options: service '" + service.Name + "', button '" + FciCore.Label(service, button) + "', mode " + mode +
                      ", every " + every + " mm, next to fittings " + next + " mm");
            var notes = new List<string>();
            int placed = 0;

            if (mode == "click")
            {
                while (true)
                {
                    XYZ pt;
                    FabricationPart s = Fab.Pick(uidoc, Fab.IsStraight, "FAB Cut-In: click on a straight where '" + button.Name + "' goes (Esc to finish)", out pt, true);
                    if (s == null) break;
                    using (var t = new Transaction(doc, "RevoBIM FAB Cut-In"))
                    {
                        Fab.Quiet(t);
                        t.Start();
                        FabricationPart p = FciCore.Place(doc, button, s, pt, notes);
                        if (p != null) { t.Commit(); placed++; log.Write("placed: " + p.Id + " in " + s.Id + " at " + Fab.Pt(pt)); }
                        else
                        {
                            t.RollBack();
                            log.Write("refused: " + notes.Last());
                            TaskDialog.Show("RevoBIM " + FciCore.Tool, "Revit would not put it in there.\n\n" + notes.Last());
                        }
                    }
                }
                return;
            }

            List<FabricationPart> straights = sel.Count > 0 ? sel : Fab.PickMany(uidoc, Fab.IsStraight, "FAB Cut-In: select the straights, then Finish");
            using (var t = new Transaction(doc, "RevoBIM FAB Cut-In"))
            {
                Fab.Quiet(t);
                t.Start();
                foreach (FabricationPart s in straights)
                {
                    List<XYZ> pts = FciCore.Points(s, mode == "next", mode == "next" ? next : every);
                    // Placing cuts the straight, so each point goes into whichever piece now holds it.
                    foreach (XYZ p in pts)
                    {
                        FabricationPart host = PieceAt(doc, s, p);
                        if (host == null) { notes.Add(s.Id + ": no straight left at " + Fab.Pt(p)); continue; }
                        if (FciCore.Place(doc, button, host, p, notes) != null) placed++;
                    }
                    log.Write("straight: " + s.Id + " " + pts.Count + " point(s)");
                }
                if (placed > 0) t.Commit(); else t.RollBack();
            }
            foreach (string n in notes) log.Write("note: " + n);
            log.Write("result: " + placed + " placed");
            TaskDialog.Show("RevoBIM " + FciCore.Tool, placed + " '" + button.Name + "' placed." +
                            (notes.Count > 0 ? "\n\n" + notes.Count + " not placed, e.g.:\n" + string.Join("\n", notes.Take(5)) + "\n\nAll of them in " + log.Path_ : ""));
        }

        /// <summary>The straight (the original or a piece cut from it) whose axis passes through p.</summary>
        private static FabricationPart PieceAt(Document doc, FabricationPart original, XYZ p)
        {
            var candidates = new List<FabricationPart>();
            if (original.IsValidObject) candidates.Add(original);
            candidates.AddRange(new FilteredElementCollector(doc).OfClass(typeof(FabricationPart)).Cast<FabricationPart>()
                .Where(x => Fab.IsStraight(x) && x.get_BoundingBox(null) is BoundingBoxXYZ bb &&
                            p.X > bb.Min.X - 0.1 && p.X < bb.Max.X + 0.1 && p.Y > bb.Min.Y - 0.1 && p.Y < bb.Max.Y + 0.1 && p.Z > bb.Min.Z - 0.1 && p.Z < bb.Max.Z + 0.1));
            foreach (FabricationPart c in candidates)
            {
                XYZ a, b;
                if (!Fab.Axis(c, out a, out b)) continue;
                XYZ on = Fab.Project(a, b, p);
                if (on.DistanceTo(p) < Fab.Ft(2) && on.DistanceTo(a) > Fab.Ft(1) && on.DistanceTo(b) > Fab.Ft(1)) return c;
            }
            return null;
        }
    }
}
