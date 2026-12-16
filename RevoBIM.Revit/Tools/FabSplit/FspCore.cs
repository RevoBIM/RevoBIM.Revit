using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Tools.FabSplit
{
    public enum FspMode { Every, Levels, Grids, Click }

    /// <summary>
    /// FAB Split (new, not in pyRevit): split fabrication straights every so many mm, where they cross a level (plus an
    /// offset, e.g. at the slab), where they cross a grid line in plan, or at clicked points. Points closer than the
    /// minimum piece to an end are skipped. One transaction per run.
    /// </summary>
    public static class FspCore
    {
        public const string Version = "1.0.0";
        public const string Tool = "FAB Split";
        public const string SettingsFile = "fab_split.txt";
        public const string DebugFile = "fab_split_debug.txt";
        public const string ErrorFile = "fab_split_last_error.txt";

        /// <summary>Where along each straight to split, for the modes that need no clicks.</summary>
        public static List<XYZ> Points(Document doc, FabricationPart straight, FspMode mode, double everyMm, double levelOffsetMm)
        {
            var pts = new List<XYZ>();
            XYZ a, b;
            if (!Fab.Axis(straight, out a, out b)) return pts;
            double len = a.DistanceTo(b);
            if (mode == FspMode.Every)
            {
                // Measured from the end joined to the run, so the full lengths follow on from what is already there.
                List<Connector> ends = Fab.Ends(straight);
                if (ends.Count >= 2 && !ends[0].IsConnected && ends[1].IsConnected) { XYZ t = a; a = b; b = t; }
                double step = Fab.Ft(everyMm);
                if (step < Fab.Ft(50)) return pts;
                XYZ dir = (b - a).Normalize();
                for (double s = step; s < len - 1e-6; s += step) pts.Add(a + dir.Multiply(s));
            }
            else if (mode == FspMode.Levels)
            {
                foreach (Level l in Fab.Levels(doc))
                {
                    double e = l.Elevation + Fab.Ft(levelOffsetMm);
                    if ((a.Z - e) * (b.Z - e) >= 0) continue;
                    double t = (e - a.Z) / (b.Z - a.Z);
                    pts.Add(a + (b - a).Multiply(t));
                }
            }
            else if (mode == FspMode.Grids)
            {
                double px = b.X - a.X, py = b.Y - a.Y;
                if (Math.Sqrt(px * px + py * py) < Fab.Ft(10)) return pts; // vertical: no crossing in plan
                foreach (Grid g in new FilteredElementCollector(doc).OfClass(typeof(Grid)).Cast<Grid>())
                {
                    var line = g.Curve as Line;
                    if (line == null) continue;
                    XYZ g0 = line.GetEndPoint(0), g1 = line.GetEndPoint(1);
                    double qx = g1.X - g0.X, qy = g1.Y - g0.Y;
                    double den = px * qy - py * qx;
                    if (Math.Abs(den) < 1e-9) continue;
                    double rx = g0.X - a.X, ry = g0.Y - a.Y;
                    double t = (rx * qy - ry * qx) / den;
                    double u = (rx * py - ry * px) / den;
                    if (t <= 0 || t >= 1 || u < 0 || u > 1) continue;
                    pts.Add(a + (b - a).Multiply(t));
                }
            }
            return pts;
        }

        /// <summary>
        /// Splits the straight (and the pieces it becomes) at each point. Returns how many splits were made; notes say why
        /// a point was skipped.
        /// </summary>
        public static int SplitAt(Document doc, FabricationPart straight, List<XYZ> points, double minPieceMm, List<string> notes)
        {
            int made = 0;
            var pieces = new List<ElementId> { straight.Id };
            double min = Fab.Ft(minPieceMm);
            foreach (XYZ p in points)
            {
                bool done = false;
                foreach (ElementId id in pieces.ToList())
                {
                    var piece = doc.GetElement(id) as FabricationPart;
                    XYZ a, b;
                    if (piece == null || !Fab.Axis(piece, out a, out b)) continue;
                    XYZ on = Fab.Project(a, b, p);
                    if (on.DistanceTo(p) > Fab.Ft(5)) continue;
                    if (on.DistanceTo(a) < min || on.DistanceTo(b) < min) { notes.Add(straight.Id + ": skipped " + Fab.Pt(p) + ", closer than " + Fab.F(minPieceMm) + " mm to an end"); done = true; break; }
                    bool can = false;
                    try { can = piece.CanSplitStraight(on); } catch (Exception) { }
                    if (!can) { notes.Add(straight.Id + ": Revit will not split at " + Fab.Pt(on)); done = true; break; }
                    ElementId added = piece.SplitStraight(on);
                    if (added != null && added != ElementId.InvalidElementId) pieces.Add(added);
                    doc.Regenerate();
                    made++;
                    done = true;
                    break;
                }
                if (!done) notes.Add(straight.Id + ": " + Fab.Pt(p) + " is not on the straight");
            }
            return made;
        }
    }
}
