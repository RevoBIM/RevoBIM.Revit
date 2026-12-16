using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Tools.FabRotate
{
    public enum FroAction { Rotate90, Rotate45, Flip }

    /// <summary>
    /// FAB Rotate 90 / Rotate 45 / Flip (new, not in pyRevit): windowless, for keyboard shortcuts. Selected parts are done
    /// at once; with nothing selected every part clicked is done until Escape. A connected part turns about the connected
    /// end nearest the click; a loose part about its own end; a tap turns on its branch. Flip reverses a directional part
    /// (tee, damper, valve...) or turns a tap 180 degrees. Rectangular and oval ends only turn in quarters.
    /// </summary>
    public static class FroCore
    {
        public const string Version = "1.0.0";
        public const string Tool = "FAB Rotate / Flip";
        public const string DebugFile = "fab_rotate_debug.txt";
        public const string ErrorFile = "fab_rotate_last_error.txt";

        public static string Name(FroAction a)
        {
            return a == FroAction.Rotate90 ? "Rotate 90" : a == FroAction.Rotate45 ? "Rotate 45" : "Flip";
        }

        public static void Run(UIApplication uiapp, FroAction action)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            var log = new FabLog(DebugFile, "FAB " + Name(action), Version);
            Func<FabricationPart, bool> ok = p => !Fab.IsHanger(p) && (action != FroAction.Flip || CanFlip(p)) && (action == FroAction.Flip || !Fab.IsStraight(p));
            List<FabricationPart> sel = Fab.Selected(uidoc, ok);
            log.Write("selection: " + sel.Count);
            if (sel.Count > 0)
            {
                var notes = new List<string>();
                using (var t = new Transaction(doc, "RevoBIM FAB " + Name(action)))
                {
                    Fab.Quiet(t);
                    t.Start();
                    int done = sel.Count(p => Do(doc, p, null, action, notes, log));
                    if (done > 0) t.Commit(); else t.RollBack();
                    if (notes.Count > 0)
                        TaskDialog.Show("RevoBIM FAB " + Name(action), done + " of " + sel.Count + " done.\n\n" + string.Join("\n", notes.Take(8)));
                }
                return;
            }
            string what = action == FroAction.Flip ? "a tee, damper, valve or tap to flip" : "a fitting or tap to turn " + (action == FroAction.Rotate90 ? "90" : "45") + " degrees";
            while (true)
            {
                XYZ pt;
                FabricationPart p = Fab.Pick(uidoc, ok, "FAB " + Name(action) + ": click " + what + ", near the end it turns on (Esc to finish)", out pt);
                if (p == null) break;
                var notes = new List<string>();
                using (var t = new Transaction(doc, "RevoBIM FAB " + Name(action)))
                {
                    Fab.Quiet(t);
                    t.Start();
                    if (Do(doc, p, pt, action, notes, log)) t.Commit();
                    else
                    {
                        t.RollBack();
                        TaskDialog.Show("RevoBIM FAB " + Name(action), string.Join("\n", notes));
                    }
                }
            }
        }

        private static bool CanFlip(FabricationPart p)
        {
            try { return p.CanFlipPart() || p.IsATap(); } catch (Exception) { return false; }
        }

        private static bool Do(Document doc, FabricationPart p, XYZ click, FroAction action, List<string> notes, FabLog log)
        {
            string what = p.Id + " " + Fab.Kind(p) + " '" + Fab.Name(p) + "'";
            try
            {
                if (action == FroAction.Flip)
                {
                    if (p.CanFlipPart()) p.Flip();
                    else if (Fab.IsTap(p)) FabricationPart.RotateConnectedTap(doc, p, Math.PI, 0);
                    else { notes.Add(what + ": Revit cannot flip this part"); return false; }
                    log.Write("flip: " + what);
                    return true;
                }

                double angle = action == FroAction.Rotate90 ? Math.PI / 2 : Math.PI / 4;
                List<Connector> ends = Fab.Ends(p);
                if (action == FroAction.Rotate45 && ends.Any(c => c.Shape != ConnectorProfileType.Round))
                {
                    notes.Add(what + ": rectangular and oval parts only turn in quarters - use Rotate 90");
                    return false;
                }
                if (Fab.IsTap(p) && ends.Any(c => c.IsConnected))
                {
                    FabricationPart.RotateConnectedTap(doc, p, angle, 0);
                    log.Write("rotate tap: " + what + " by " + (angle * 180 / Math.PI) + " deg");
                    return true;
                }
                List<Connector> joined = ends.Where(c => c.IsConnected).ToList();
                if (joined.Count > 0)
                {
                    Connector hinge = click == null ? joined[0] : joined.OrderBy(c => c.Origin.DistanceTo(click)).First();
                    FabricationPart.RotateConnectedPartByConnector(doc, hinge, angle);
                    log.Write("rotate: " + what + " on c" + hinge.Id + " at " + Fab.Pt(hinge.Origin) + " by " + (angle * 180 / Math.PI) + " deg");
                    return true;
                }
                Connector own = click == null ? ends.FirstOrDefault() : ends.OrderBy(c => c.Origin.DistanceTo(click)).FirstOrDefault();
                if (own == null) { notes.Add(what + ": no end to turn on"); return false; }
                Line axis = Line.CreateUnbound(own.Origin, own.CoordinateSystem.BasisZ);
                ElementTransformUtils.RotateElement(doc, p.Id, axis, angle);
                log.Write("rotate loose: " + what + " on its own end at " + Fab.Pt(own.Origin));
                return true;
            }
            catch (Exception err)
            {
                notes.Add(what + ": " + err.Message.Trim());
                log.Write("refused: " + what + ": " + err.Message.Trim());
                return false;
            }
        }
    }
}
