using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Tools.FabCutIn
{
    /// <summary>
    /// FAB Cut-In (new, not in pyRevit): put a fitting from a service button (a damper, an access door, a test point...)
    /// into fabrication straights: at clicked points, every so many mm, or a set distance from each fitting the straight
    /// joins. The part is made at the straight's size; a tap is placed as a tap, anything else is cut in.
    /// </summary>
    public static class FciCore
    {
        public const string Version = "1.0.0";
        public const string Tool = "FAB Cut-In";
        public const string SettingsFile = "fab_cut_in.txt";
        public const string DebugFile = "fab_cut_in_debug.txt";
        public const string ErrorFile = "fab_cut_in_last_error.txt";

        /// <summary>Buttons that can be cut in: not straights, not hangers.</summary>
        public static List<FabricationServiceButton> Usable(FabricationService s)
        {
            return Fab.Buttons(s).Where(b =>
            {
                try { return !b.IsStraight && !b.IsAHanger; } catch (Exception) { return false; }
            }).ToList();
        }

        public static string Label(FabricationService s, FabricationServiceButton b)
        {
            int palette = 0;
            try { palette = b.PaletteIndex; } catch (Exception) { }
            return Fab.PaletteName(s, palette) + " / " + b.Name;
        }

        /// <summary>Points every stepMm along a straight from its joined end; or offsetMm in from each end joined to a fitting.</summary>
        public static List<XYZ> Points(FabricationPart straight, bool nextToFittings, double mm)
        {
            var pts = new List<XYZ>();
            List<Connector> ends = Fab.Ends(straight);
            if (ends.Count < 2) return pts;
            XYZ a = ends[0].Origin, b = ends[1].Origin;
            double len = a.DistanceTo(b);
            double d = Fab.Ft(mm);
            if (nextToFittings)
            {
                foreach (Connector c in ends)
                {
                    bool fitting = false;
                    foreach (Connector r in c.AllRefs)
                    {
                        var o = r.Owner as FabricationPart;
                        if (o != null && o.Id != straight.Id && !Fab.IsStraight(o) && !Fab.IsHanger(o)) fitting = true;
                    }
                    if (!fitting || d >= len) continue;
                    XYZ other = c.Id == ends[0].Id ? b : a;
                    pts.Add(c.Origin + (other - c.Origin).Normalize().Multiply(d));
                }
            }
            else
            {
                if (!ends[0].IsConnected && ends[1].IsConnected) { XYZ t = a; a = b; b = t; }
                if (d < Fab.Ft(100)) return pts;
                XYZ dir = (b - a).Normalize();
                for (double s = d; s < len - 1e-6; s += d) pts.Add(a + dir.Multiply(s));
            }
            return pts;
        }

        /// <summary>Makes one part from the button at the straight's size and puts it in at the point. Null if Revit refused.</summary>
        public static FabricationPart Place(Document doc, FabricationServiceButton button, FabricationPart straight, XYZ point, List<string> notes)
        {
            XYZ a, b;
            if (!Fab.Axis(straight, out a, out b)) { notes.Add(straight.Id + ": not a straight with two ends"); return null; }
            XYZ on = Fab.Project(a, b, point);
            Connector host = Fab.Ends(straight)[0];
            double w, h;
            Fab.EndSize(host, out w, out h);
            using (var st = new SubTransaction(doc))
            {
                st.Start();
                try
                {
                    ElementId level = Fab.LevelOf(doc, straight);
                    if (level == ElementId.InvalidElementId) level = Fab.Levels(doc).Select(l => l.Id).FirstOrDefault() ?? level;
                    FabricationPart part = FabricationPart.Create(doc, button, w, h, level);
                    doc.Regenerate();
                    Connector pc = Fab.Ends(part).FirstOrDefault();
                    if (pc == null) throw new InvalidOperationException("the new part has no end connector");
                    if (Fab.IsTap(part))
                        FabricationPart.PlaceAsTap(doc, pc, host, host.Origin.DistanceTo(on), 0, 0);
                    else
                        FabricationPart.PlaceFittingAsCutIn(doc, straight.Id, part.Id, on, pc, 0);
                    doc.Regenerate();
                    if (Fab.ConnectedEnds(part) == 0) throw new InvalidOperationException("Revit placed it but did not connect it");
                    st.Commit();
                    return part;
                }
                catch (Exception err)
                {
                    st.RollBack();
                    notes.Add(straight.Id + " at " + Fab.Pt(on) + ": " + err.Message.Trim());
                    return null;
                }
            }
        }
    }
}
