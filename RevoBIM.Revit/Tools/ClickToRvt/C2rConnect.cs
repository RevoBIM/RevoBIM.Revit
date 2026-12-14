using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;

namespace RevoBIM.Tools.ClickToRvt
{
    /// <summary>
    /// Click to RVT Element - joining a placed run to the runs already there. Each open end of a run looks for a run of the
    /// same kind close by and is joined to it: a straight join where the two line up (a union or a transition when the sizes
    /// differ), an elbow where the two axes meet at an end, a tee where the end meets the body of the other (pipes and ducts).
    /// The run that is being connected is the one that moves: it is slid onto the other's axis and, within the squaring
    /// angle, turned to a true 90 or 45 degrees, since Revit refuses fittings between axes that miss each other.
    /// One transaction per end, so an end Revit refuses leaves the run and its other end as they were.
    /// </summary>
    public static class C2rConnect
    {
        private const double MM = C2rCore.MmPerFt;

        public sealed class Outcome
        {
            /// <summary>The fittings made.</summary>
            public readonly List<ElementId> Added = new List<ElementId>();
            /// <summary>Short words for the status line: what was made and what was refused.</summary>
            public readonly List<string> Notes = new List<string>();
            public int Made;
        }

        private sealed class Plan
        {
            public string Kind;          // join | elbow | tee
            public MEPCurve Other;
            public XYZ Pm, Pn;           // closest points on my axis and on the other's (join: both the other's open end)
            public XYZ OtherFar;         // elbow: the other's end that stays
            public bool OtherFarFree;
            public double Cost, Sep, Angle;
        }

        public static bool IsRun(Element e) => e is Pipe || e is Duct || e is Conduit || e is CableTray;

        public static bool IsRunKind(string kind) => kind == "pipe" || kind == "duct" || kind == "conduit" || kind == "tray";

        private static Line LineOf(MEPCurve e)
        {
            var lc = e.Location as LocationCurve;
            return lc == null ? null : lc.Curve as Line;
        }

        private static void SetLine(MEPCurve e, XYZ p0, XYZ p1)
        {
            ((LocationCurve)e.Location).Curve = Line.CreateBound(p0, p1);
        }

        /// <summary>Diameter, or the larger side of a rectangular run, in feet.</summary>
        private static double Size(MEPCurve e)
        {
            try
            {
                return e.Diameter;
            }
            catch (Exception)
            {
            }
            try
            {
                return Math.Max(e.Width, e.Height);
            }
            catch (Exception)
            {
                return 100.0 / MM;
            }
        }

        private static bool SameSection(MEPCurve a, MEPCurve b)
        {
            double tol = 0.5 / MM;
            try
            {
                return Math.Abs(a.Diameter - b.Diameter) < tol;
            }
            catch (Exception)
            {
            }
            try
            {
                return (Math.Abs(a.Width - b.Width) < tol && Math.Abs(a.Height - b.Height) < tol) ||
                       (Math.Abs(a.Width - b.Height) < tol && Math.Abs(a.Height - b.Width) < tol);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static Connector EndAt(MEPCurve e, XYZ p)
        {
            Connector best = null;
            double bd = double.MaxValue;
            foreach (Connector c in e.ConnectorManager.Connectors)
            {
                if (c.ConnectorType != ConnectorType.End) continue;
                double d = c.Origin.DistanceTo(p);
                if (d < bd)
                {
                    bd = d;
                    best = c;
                }
            }
            return best;
        }

        private static bool Free(Connector c)
        {
            try
            {
                return c != null && !c.IsConnected;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string F(double mm) => mm.ToString("0", CultureInfo.InvariantCulture);

        private static string Label(Element e)
        {
            string cat = e is Pipe ? "pipe" : e is Duct ? "duct" : e is Conduit ? "conduit" : "tray";
            return cat + " " + e.Id;
        }

        // =====================================================================
        // planning - reads only
        // =====================================================================

        /// <summary>The best thing end idx of e could be joined to, or null. why says what was nearly joined and was not.</summary>
        private static Plan Find(Document doc, MEPCurve e, int idx, double reach, Action<string> log)
        {
            Line mine = LineOf(e);
            if (mine == null) return null;
            XYZ p = mine.GetEndPoint(idx), far = mine.GetEndPoint(1 - idx);
            if (!Free(EndAt(e, p))) return null;
            XYZ dm = (far - p).Normalize();   // from the end into the run
            double lenE = far.DistanceTo(p);
            double sizeE = Size(e);
            double r = 2.0 * reach + 6.0 * sizeE + 1.0;
            var box = new Outline(new XYZ(p.X - r, p.Y - r, p.Z - r), new XYZ(p.X + r, p.Y + r, p.Z + r));
            List<MEPCurve> near = new FilteredElementCollector(doc).OfClass(e.GetType())
                .WherePasses(new BoundingBoxIntersectsFilter(box)).Cast<MEPCurve>().Where(n => n.Id != e.Id).ToList();
            Plan best = null;
            foreach (MEPCurve n in near)
            {
                Line ln = LineOf(n);
                if (ln == null) continue;
                XYZ a = ln.GetEndPoint(0), b = ln.GetEndPoint(1);
                XYZ dn = (b - a).Normalize();
                double lenN = a.DistanceTo(b);
                double big = Math.Max(sizeE, Size(n));
                double lat = Math.Min(Math.Max(reach, 1.0 / MM), big / 2.0 + 25.0 / MM);   // how far the two axes may miss
                double allow = reach + 2.0 * big;                                          // how far an end is from the corner
                double minLen = Math.Max(big, 50.0 / MM);
                double cos = Math.Min(1.0, Math.Abs(dm.DotProduct(dn)));
                double ang = Math.Acos(cos) * 180.0 / Math.PI;
                Plan cand = null;
                if (ang < 5.0)
                {
                    // in line: my end to its open end, across the gap
                    foreach (XYZ q in new[] { a, b })
                    {
                        if (!Free(EndAt(n, q))) continue;
                        XYZ other = q.IsAlmostEqualTo(a) ? b : a;
                        XYZ v = q - p;
                        double along = -v.DotProduct(dm);                 // beyond my end is positive
                        double perp = (v + dm * along).GetLength();
                        double otherAlong = -(other - p).DotProduct(dm);
                        if (perp > lat || along < -big || along > reach || otherAlong <= along) continue;
                        double cost = Math.Abs(along) + perp;
                        if (cand == null || cost < cand.Cost)
                            cand = new Plan { Kind = "join", Other = n, Pm = q, Pn = q, OtherFar = other, Cost = cost, Sep = perp, Angle = ang };
                    }
                }
                else
                {
                    XYZ w0 = p - a;
                    double bb = dm.DotProduct(dn), d = dm.DotProduct(w0), ee = dn.DotProduct(w0);
                    double den = 1.0 - bb * bb;
                    if (den < 1.0e-9) continue;
                    double s = (bb * ee - d) / den;      // along my run from the end: negative extends it
                    double t = (ee - bb * d) / den;      // along the other from its first end
                    XYZ pm = p + dm * s, pn = a + dn * t;
                    double sep = pm.DistanceTo(pn);
                    if (sep > lat) continue;
                    if (s < -allow || s > big || lenE - s < minLen) continue;
                    string kind = null;
                    XYZ stay = null;
                    if (t > minLen && t < lenN - minLen)
                    {
                        if (e is Pipe || e is Duct) kind = "tee";
                        else log("connect: " + Label(e) + " meets the body of " + Label(n) + " - no tee is made for this category");
                    }
                    else if (t <= minLen && t >= -allow && Free(EndAt(n, a)) && lenN - t >= minLen)
                    {
                        kind = "elbow";
                        stay = b;
                    }
                    else if (t >= lenN - minLen && t <= lenN + allow && Free(EndAt(n, b)) && t >= minLen)
                    {
                        kind = "elbow";
                        stay = a;
                    }
                    if (kind == null) continue;
                    cand = new Plan
                    {
                        Kind = kind, Other = n, Pm = pm, Pn = pn, OtherFar = stay, Cost = Math.Abs(s) + sep, Sep = sep, Angle = ang,
                        OtherFarFree = stay != null && Free(EndAt(n, stay)),
                    };
                }
                if (cand != null && (best == null || cand.Cost < best.Cost)) best = cand;
            }
            return best;
        }

        /// <summary>The direction turned to a true 90 or 45 degrees off the other's axis when it is within sq degrees of it.</summary>
        private static XYZ Squared(XYZ dir, XYZ dn, double sq, out double? to)
        {
            to = null;
            if (sq <= 0.0) return dir;
            double dot = dir.DotProduct(dn);
            XYZ u = dot < 0 ? dn.Negate() : dn;
            XYZ w = dir - u * dir.DotProduct(u);
            if (w.GetLength() < 1.0e-9) return dir;
            w = w.Normalize();
            double ang = Math.Acos(Math.Min(1.0, Math.Abs(dot))) * 180.0 / Math.PI;
            foreach (double target in new[] { 90.0, 45.0 })
            {
                if (Math.Abs(ang - target) > sq) continue;
                if (Math.Abs(ang - target) < 1.0e-6) return dir;
                to = target;
                double rad = target * Math.PI / 180.0;
                return (u * Math.Cos(rad) + w * Math.Sin(rad)).Normalize();
            }
            return dir;
        }

        // =====================================================================
        // doing - one transaction per end
        // =====================================================================

        private static FamilyInstance Fit(Document doc, Func<FamilyInstance> make)
        {
            using (var sub = new SubTransaction(doc))
            {
                sub.Start();
                try
                {
                    FamilyInstance fi = make();
                    doc.Regenerate();
                    sub.Commit();
                    return fi;
                }
                catch (Exception)
                {
                    try
                    {
                        sub.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    throw;
                }
            }
        }

        /// <summary>Carry the plan out inside the open transaction. Returns the fitting (null for a plain connection).</summary>
        private static FamilyInstance Carry(Document doc, MEPCurve e, int idx, Plan plan, double sq, Action<string> log, out string what)
        {
            Line mine = LineOf(e);
            XYZ far = mine.GetEndPoint(1 - idx);
            bool farFree = Free(EndAt(e, far));
            MEPCurve n = plan.Other;
            Line ln = LineOf(n);
            XYZ na = ln.GetEndPoint(0), nb = ln.GetEndPoint(1);
            XYZ dn = (nb - na).Normalize();
            double big = Math.Max(Size(e), Size(n));
            double minLen = Math.Max(big, 50.0 / MM);
            XYZ x, far1 = far;
            double? squaredTo = null;

            if (plan.Kind == "join")
            {
                x = plan.Pn;
                if (farFree)
                {
                    XYZ onAxis = na + dn * (far - na).DotProduct(dn);
                    if (onAxis.DistanceTo(far) <= 2.0 * (big / 2.0 + 25.0 / MM)) far1 = onAxis;
                }
            }
            else if (farFree)
            {
                x = plan.Pn;
                far1 = far + (plan.Pn - plan.Pm);
                double len = far1.DistanceTo(x);
                XYZ dir = Squared((far1 - x).Normalize(), dn, sq, out squaredTo);
                far1 = x + dir * len;
            }
            else if (plan.Sep <= 1.0 / MM)
            {
                x = plan.Pn;
            }
            else if (plan.Kind == "elbow" && plan.OtherFarFree)
            {
                x = plan.Pm;   // my run is held at its other end: the other's open end comes to my axis instead
            }
            else
            {
                throw new InvalidOperationException("the two axes miss each other by " + F(plan.Sep * MM) + " mm and neither run is free to move");
            }
            if (far1.DistanceTo(x) < minLen) throw new InvalidOperationException("the run would be left too short");

            if (idx == 0) SetLine(e, x, far1);
            else SetLine(e, far1, x);
            if (plan.Kind == "elbow")
            {
                if (plan.OtherFar.DistanceTo(x) < minLen) throw new InvalidOperationException("the other run would be left too short");
                if (plan.OtherFar.IsAlmostEqualTo(na)) SetLine(n, na, x);
                else SetLine(n, x, nb);
            }
            doc.Regenerate();
            log(string.Format(CultureInfo.InvariantCulture, "connect: {0} end {1} -> {2} of {3}: angle {4:0.0}, axes {5:0.0} mm apart, end moved {6:0} mm, far end {7}{8}",
                Label(e), idx, plan.Kind, Label(n), plan.Angle, plan.Sep * MM, mine.GetEndPoint(idx).DistanceTo(x) * MM,
                farFree ? "moved " + F(far.DistanceTo(far1) * MM) + " mm" : "held",
                squaredTo.HasValue ? ", squared to " + F(squaredTo.Value) : ""));

            Connector cm = EndAt(e, x);
            if (cm == null) throw new InvalidOperationException("the run's end connector was not found");
            if (plan.Kind == "tee")
            {
                ElementId halfId = n is Duct ? MechanicalUtils.BreakCurve(doc, n.Id, x) : PlumbingUtils.BreakCurve(doc, n.Id, x);
                doc.Regenerate();
                var half = doc.GetElement(halfId) as MEPCurve;
                if (half == null) throw new InvalidOperationException("breaking the other run did not give a second piece");
                Connector ca = EndAt(n, x), cb = EndAt(half, x);
                if (ca == null || cb == null || ca.Origin.DistanceTo(x) > 1.0 / MM || cb.Origin.DistanceTo(x) > 1.0 / MM)
                    throw new InvalidOperationException("the connectors at the break were not found");
                try
                {
                    if (ca.IsConnectedTo(cb)) ca.DisconnectFrom(cb);
                }
                catch (Exception)
                {
                }
                what = "tee";
                return Fit(doc, () => doc.Create.NewTeeFitting(ca, cb, cm));
            }
            Connector cn = EndAt(n, x);
            if (cn == null || !Free(cn)) throw new InvalidOperationException("the other run's end is not open");
            if (plan.Kind == "elbow")
            {
                what = "elbow";
                return Fit(doc, () => doc.Create.NewElbowFitting(cn, cm));
            }
            if (!SameSection(e, n))
            {
                what = "transition";
                return Fit(doc, () => doc.Create.NewTransitionFitting(cn, cm));
            }
            try
            {
                what = "union";
                return Fit(doc, () => doc.Create.NewUnionFitting(cn, cm));
            }
            catch (Exception ex)
            {
                // no union in the routing preferences: the two runs are simply connected end to end
                log("connect: no union (" + ex.Message + "), joined directly");
                cm = EndAt(e, x);
                cn = EndAt(n, x);
                cm.ConnectTo(cn);
                what = "joined";
                return null;
            }
        }

        private static void ConnectEnd(Document doc, MEPCurve e, int idx, C2rSettings st, Action<string> log, Outcome output)
        {
            double reach = st.Num("connect_reach_mm") / MM;
            double sq = st.Num("connect_square_deg");
            Plan plan;
            try
            {
                plan = Find(doc, e, idx, reach, log);
            }
            catch (Exception ex)
            {
                log("connect: looking round " + Label(e) + " end " + idx + " failed: " + ex.Message);
                return;
            }
            if (plan == null) return;
            var sw = new C2rJobs.Swallow();
            string what = plan.Kind;
            using (var t = new Transaction(doc, "RevoBIM Click to RVT Element - connect"))
            {
                FailureHandlingOptions opt = t.GetFailureHandlingOptions();
                opt.SetFailuresPreprocessor(sw);
                t.SetFailureHandlingOptions(opt);
                t.Start();
                try
                {
                    FamilyInstance fi = Carry(doc, e, idx, plan, sq, log, out what);
                    ElementId fid = fi == null ? null : fi.Id;
                    if (t.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException(sw.Errors.Count > 0 ? string.Join("; ", sw.Errors) : "Revit rolled it back");
                    if (fid != null && doc.GetElement(fid) != null) output.Added.Add(fid);
                    output.Made++;
                    output.Notes.Add(what);
                    log("connect: " + what + " made");
                }
                catch (Exception ex)
                {
                    try
                    {
                        if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    output.Notes.Add("no " + plan.Kind + " (" + ex.Message + ")");
                    log("connect: " + plan.Kind + " to " + Label(plan.Other) + " refused: " + ex.Message);
                }
            }
        }

        /// <summary>Join the open ends of the runs among ids to the runs near them. Opens its own transactions.</summary>
        public static Outcome Run(Document doc, IEnumerable<ElementId> ids, C2rSettings st, Action<string> log)
        {
            var output = new Outcome();
            log = log ?? (m => { });
            foreach (ElementId id in ids.ToList())
            {
                for (int idx = 0; idx < 2; idx++)
                {
                    var e = doc.GetElement(id) as MEPCurve;
                    if (e == null || !IsRun(e)) break;
                    ConnectEnd(doc, e, idx, st, log, output);
                }
            }
            return output;
        }
    }
}
