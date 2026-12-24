using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;
using RevoBIM.Tools.FabConnect;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Tools.FabConvert
{
    /// <summary>
    /// Disconnects: finds open ends in design ducts, pipes and fabrication parts, pairs each with the nearest open end it
    /// could join, and says which ways of joining suit the pair. Fabrication pairs are joined by FAB Connect; design pairs
    /// here, each way in its own sub-transaction and kept only if the end really is connected afterwards.
    /// </summary>
    public static class FcvJoin
    {
        private static readonly BuiltInCategory[] Cats =
        {
            BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_FlexDuctCurves,
            BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting,
            BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_FlexPipeCurves, BuiltInCategory.OST_PlumbingFixtures,
            BuiltInCategory.OST_FabricationDuctwork, BuiltInCategory.OST_FabricationPipework,
        };

        private sealed class End
        {
            public Element Owner;
            public Connector C;
            public XYZ P, Z;
        }

        private static List<End> Open(Element e)
        {
            var l = new List<End>();
            var fp = e as FabricationPart;
            if (fp != null && Fab.IsHanger(fp)) return l;
            ConnectorManager cm = Fab.Manager(e);
            if (cm == null) return l;
            try
            {
                foreach (Connector c in cm.Connectors)
                {
                    if (c.ConnectorType != ConnectorType.End || c.IsConnected) continue;
                    if (c.Domain != Domain.DomainHvac && c.Domain != Domain.DomainPiping) continue;
                    l.Add(new End { Owner = e, C = c, P = c.Origin, Z = c.CoordinateSystem.BasisZ });
                }
            }
            catch (Exception) { }
            return l;
        }

        private static string Size(Connector c)
        {
            double w, h;
            Fab.EndSize(c, out w, out h);
            return FcvText.Size(c.Shape == ConnectorProfileType.Round ? FcvShape.Round : FcvShape.Rect, Fab.Mm(w), Fab.Mm(h));
        }

        private static string Tell(Element e, Connector c)
        {
            string cat = e is FabricationPart ? "Fab " + Fab.Kind((FabricationPart)e) : e.Category == null ? "Element" : e.Category.Name.TrimEnd('s');
            return cat + (c == null ? "" : " " + Size(c)) + " [" + e.Id + "]";
        }

        public static List<FcvDisconnect> Find(Document doc, ICollection<ElementId> ids, double nearMm, FabLog log)
        {
            var found = new List<FcvDisconnect>();
            List<End> open = ids.Select(doc.GetElement).Where(e => e != null).SelectMany(Open).ToList();
            if (open.Count == 0) { log.Write("disconnects: no open ends in " + ids.Count + " element(s)"); return found; }

            // Every open end near them, whoever owns it, on a grid of cells one search distance wide.
            double near = Fab.Ft(nearMm);
            XYZ min = open[0].P, max = open[0].P;
            foreach (End e in open)
            {
                min = new XYZ(Math.Min(min.X, e.P.X), Math.Min(min.Y, e.P.Y), Math.Min(min.Z, e.P.Z));
                max = new XYZ(Math.Max(max.X, e.P.X), Math.Max(max.Y, e.P.Y), Math.Max(max.Z, e.P.Z));
            }
            XYZ grow = new XYZ(near + 0.1, near + 0.1, near + 0.1);
            List<Element> around = new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(Cats)).WhereElementIsNotElementType()
                .WherePasses(new BoundingBoxIntersectsFilter(new Outline(min - grow, max + grow))).ToElements().ToList();
            double cell = Math.Max(near, 0.1);
            Func<XYZ, int, int, int, string> key = (p, x, y, z) => ((long)Math.Floor(p.X / cell) + x) + "," + ((long)Math.Floor(p.Y / cell) + y) + "," + ((long)Math.Floor(p.Z / cell) + z);
            var grid = new Dictionary<string, List<End>>();
            foreach (End e in around.SelectMany(Open))
            {
                List<End> l;
                string k = key(e.P, 0, 0, 0);
                if (!grid.TryGetValue(k, out l)) grid[k] = l = new List<End>();
                l.Add(e);
            }
            List<MEPCurve> curves = around.OfType<MEPCurve>().Where(c => !(c is Autodesk.Revit.DB.Mechanical.FlexDuct) && !(c is Autodesk.Revit.DB.Plumbing.FlexPipe)).ToList();

            var pairs = new List<Tuple<double, End, End>>();
            foreach (End a in open)
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                        {
                            List<End> l;
                            if (!grid.TryGetValue(key(a.P, x, y, z), out l)) continue;
                            foreach (End b in l)
                            {
                                if (b.Owner.Id == a.Owner.Id || b.C.Domain != a.C.Domain) continue;
                                double d = a.P.DistanceTo(b.P);
                                if (d > near) continue;
                                double face = a.Z.DotProduct(b.Z);
                                if (d > Fab.Ft(5))
                                {
                                    if (face > 0.5) continue;                                 // side by side, not end to end
                                    XYZ to = (b.P - a.P).Normalize();
                                    if (a.Z.DotProduct(to) < -0.2 && face < -0.9 && d > Fab.Ft(100)) continue;   // back to back
                                }
                                pairs.Add(Tuple.Create(d + (face < -0.99 ? 0 : d * 0.5), a, b));
                            }
                        }

            var used = new HashSet<string>();
            Func<End, string> id = e => e.Owner.Id + ":" + e.C.Id;
            foreach (var p in pairs.OrderBy(p => p.Item1))
            {
                if (used.Contains(id(p.Item2)) || used.Contains(id(p.Item3))) continue;
                used.Add(id(p.Item2));
                used.Add(id(p.Item3));
                found.Add(Pair(doc, p.Item2, p.Item3));
            }
            foreach (End e in open.Where(e => !used.Contains(id(e))))
                found.Add(Alone(doc, e, curves, near));
            log.Write("disconnects: " + open.Count + " open end(s), " + found.Count(f => f.B != 0) + " pair(s), " + found.Count(f => f.B == 0) + " with nothing near");
            return found.OrderBy(f => f.B == 0).ThenBy(f => f.Where).ToList();
        }

        private static FcvDisconnect New(Document doc, End a)
        {
            return new FcvDisconnect
            {
                A = a.Owner.Id.Value, ConnectorA = a.C.Id, X = a.P.X, Y = a.P.Y, Z = a.P.Z, From = Tell(a.Owner, a.C),
                Side = a.Owner is FabricationPart ? "Fabrication" : "Design", Where = Fab.LevelName(doc, Fab.LevelOf(doc, a.Owner)), Status = "",
            };
        }

        private static FcvDisconnect Pair(Document doc, End a, End b)
        {
            if (b.Owner is FabricationPart && !(a.Owner is FabricationPart)) { End s = a; a = b; b = s; }
            FcvDisconnect d = New(doc, a);
            d.B = b.Owner.Id.Value;
            d.ConnectorB = b.C.Id;
            d.To = Tell(b.Owner, b.C);
            XYZ gap = b.P - a.P;
            double along = gap.DotProduct(a.Z), side = (gap - a.Z.Multiply(along)).GetLength();
            double angle = Math.Acos(Math.Max(-1, Math.Min(1, -a.Z.DotProduct(b.Z)))) * 180 / Math.PI;
            bool same = Size(a.C) == Size(b.C), inLine = angle < 0.5 && side < Fab.Ft(1), touching = inLine && Math.Abs(along) < Fab.Ft(1);
            d.Gap = Fab.F(Fab.Mm(gap.GetLength())) + " mm";
            d.Why = touching ? "Touching but not joined" : inLine ? (along < 0 ? "Overlap, in line" : "Gap, in line")
                  : angle < 0.5 ? Fab.F(Fab.Mm(side)) + " mm out of line" : Fab.F(angle) + " deg apart in direction";
            if (!same) d.Why += "; sizes differ";

            if (a.Owner is FabricationPart || b.Owner is FabricationPart)
            {
                if (touching) d.Ways.Add(FcvWays.FabJoin);
                if (inLine && !touching && (Straight(a.Owner) || Straight(b.Owner))) d.Ways.Add(FcvWays.FabLength);
                if (Loose(a.Owner) || Loose(b.Owner)) d.Ways.Add(FcvWays.FabMove);
                if (Fits(a.Owner) || Fits(b.Owner)) d.Ways.Add(FcvWays.FabFill);
            }
            else
            {
                bool ca = Rigid(a.Owner), cb = Rigid(b.Owner);
                if (touching && same) d.Ways.Add(FcvWays.JoinEnds);
                if (inLine && !touching && same && (ca || cb)) d.Ways.Add(FcvWays.Extend);
                if (inLine && !same && along > 0 && (ca || cb)) d.Ways.Add(FcvWays.Transition);
                if (angle > 2 && angle < 95 && ca && cb) d.Ways.Add(FcvWays.Elbow);
            }
            Finish(d);
            return d;
        }

        /// <summary>An end with no other end near it; a design duct or pipe pointing at the side of another can still be tapped in.</summary>
        private static FcvDisconnect Alone(Document doc, End a, List<MEPCurve> curves, double near)
        {
            FcvDisconnect d = New(doc, a);
            d.Gap = "";
            d.To = "";
            d.Why = "Nothing to join to within " + Fab.F(Fab.Mm(near)) + " mm";
            if (!Rigid(a.Owner)) return d;
            foreach (MEPCurve c in curves)
            {
                if (c.Id == a.Owner.Id || Fab.Manager(c) == null) continue;
                var line = (c.Location as LocationCurve)?.Curve as Line;
                if (line == null || Math.Abs(line.Direction.DotProduct(a.Z)) > 0.75) continue;
                if (c.Category.BuiltInCategory != a.Owner.Category.BuiltInCategory) continue;
                IntersectionResult hit = line.Project(a.P);
                if (hit == null) continue;
                XYZ to = hit.XYZPoint - a.P;
                double off = to.GetLength(), half = HalfSize(c);
                if (off > half + near) continue;
                if (off > 1e-6 && a.Z.DotProduct(to.Normalize()) < 0.9 ) continue;
                if (hit.XYZPoint.DistanceTo(line.GetEndPoint(0)) < half || hit.XYZPoint.DistanceTo(line.GetEndPoint(1)) < half) continue;
                d.B = c.Id.Value;
                d.To = "Side of " + Tell(c, null);
                d.Gap = Fab.F(Math.Max(0, Fab.Mm(off - half))) + " mm";
                d.Why = "Points at the side of a run";
                d.Ways.Add(FcvWays.Takeoff);
                Finish(d);
                break;
            }
            return d;
        }

        private static void Finish(FcvDisconnect d)
        {
            if (d.Ways.Count == 0) { d.Status = "Needs doing by hand"; return; }
            d.Ways.Insert(0, FcvWays.Auto);
            d.Way = FcvWays.Auto;
        }

        private static double HalfSize(MEPCurve c)
        {
            try { return c.Diameter / 2; } catch (Exception) { }
            try { return Math.Max(c.Width, c.Height) / 2; } catch (Exception) { return 0; }
        }

        private static bool Rigid(Element e) { return e is MEPCurve && (e.Location as LocationCurve)?.Curve is Line; }
        private static bool Straight(Element e) { var p = e as FabricationPart; return p != null && Fab.IsStraight(p); }
        private static bool Loose(Element e) { var p = e as FabricationPart; return p != null && Fab.ConnectedEnds(p) == 0; }
        private static bool Fits(Element e)
        {
            var p = e as FabricationPart;
            return p != null && !Fab.IsStraight(p) && !Fab.IsTap(p) && Fab.ConnectedEnds(p) == 1;
        }

        // ------------------------------------------------------------------ joining

        /// <summary>
        /// Joins each row the way it asks. test does the same and undoes it, leaving in Status what would happen.
        /// Returns how many worked.
        /// </summary>
        public static int Connect(Document doc, List<FcvDisconnect> rows, bool test, FabLog log)
        {
            int ok = 0;
            Dictionary<string, string> settings = FcnCore.Load();
            var fabLog = new FcnLog();
            using (var tg = new TransactionGroup(doc, "RevoBIM FAB Convert: connect"))
            {
                tg.Start();
                foreach (FcvDisconnect d in rows)
                {
                    string how = "", why = "";
                    bool done = false;
                    try
                    {
                        Element a = doc.GetElement(RevitCompat.Id(d.A)), b = doc.GetElement(RevitCompat.Id(d.B));
                        if (a == null || b == null) why = "one of them is no longer in the model";
                        else if (a is FabricationPart || b is FabricationPart)
                        {
                            FcnResult r = FcnRevit.Join(doc, a, b, settings, fabLog, FcvWays.FabKey(d.Way));
                            done = r.Ok;
                            how = r.Method;
                            why = r.Reason.Split('\n')[0];
                        }
                        else done = Design(doc, d, out how, out why);
                    }
                    catch (Exception err) { why = err.Message.Trim().Split('\n')[0]; }
                    if (done) ok++;
                    d.Status = done ? (test ? "Will work: " : "Joined: ") + how : "No: " + why;
                    log.Write((test ? "test: " : "connect: ") + d.From + " to " + d.To + " by '" + d.Way + "' -> " + d.Status);
                }
                if (test || ok == 0) tg.RollBack(); else tg.Assimilate();
            }
            return ok;
        }

        private static Connector C(Document doc, long id, int connector)
        {
            ConnectorManager cm = Fab.Manager(doc.GetElement(RevitCompat.Id(id)));
            return cm == null ? null : cm.Lookup(connector);
        }

        private static bool Design(Document doc, FcvDisconnect d, out string how, out string why)
        {
            how = "";
            why = "";
            List<string> ways = d.Way == FcvWays.Auto ? d.Ways.Where(w => w != FcvWays.Auto).ToList() : new List<string> { d.Way };
            using (Transaction t = RevoTransaction.Start(doc, "RevoBIM FAB Convert: join"))
            {
                foreach (string way in ways)
                {
                    using (var st = new SubTransaction(doc))
                    {
                        st.Start();
                        bool ok = false;
                        try
                        {
                            ok = Do(doc, d, way);
                            doc.Regenerate();
                            Connector after = C(doc, d.A, d.ConnectorA);
                            ok = ok && after != null && after.IsConnected;
                            if (!ok) why = way.ToLowerInvariant() + " did not hold";
                        }
                        catch (Exception err) { ok = false; why = way.ToLowerInvariant() + ": " + err.Message.Trim().Split('\n')[0]; }
                        if (!ok) { st.RollBack(); continue; }
                        st.Commit();
                        how = way.ToLowerInvariant();
                    }
                    if (t.Commit() == TransactionStatus.Committed) return true;
                    why = "Revit undid it";
                    return false;
                }
                t.RollBack();
            }
            return false;
        }

        private static bool Do(Document doc, FcvDisconnect d, string way)
        {
            Connector a = C(doc, d.A, d.ConnectorA), b = d.ConnectorB < 0 ? null : C(doc, d.B, d.ConnectorB);
            if (a == null || (b == null && way != FcvWays.Takeoff)) return false;
            switch (way)
            {
                case FcvWays.JoinEnds:
                    a.ConnectTo(b);
                    return true;
                case FcvWays.Extend:
                    if (Rigid(a.Owner)) Stretch((MEPCurve)a.Owner, a.Origin, b.Origin);
                    else Stretch((MEPCurve)b.Owner, b.Origin, a.Origin);
                    doc.Regenerate();
                    a = C(doc, d.A, d.ConnectorA);
                    b = C(doc, d.B, d.ConnectorB);
                    if (a.Origin.DistanceTo(b.Origin) > Fab.Ft(1)) return false;
                    if (!a.IsConnectedTo(b)) a.ConnectTo(b);
                    return true;
                case FcvWays.Transition:
                    return (Rigid(a.Owner) ? doc.Create.NewTransitionFitting(a, b) : doc.Create.NewTransitionFitting(b, a)) != null;
                case FcvWays.Elbow:
                    return doc.Create.NewElbowFitting(a, b) != null;
                case FcvWays.Takeoff:
                    return doc.Create.NewTakeoffFitting(a, (MEPCurve)doc.GetElement(RevitCompat.Id(d.B))) != null;
            }
            return false;
        }

        /// <summary>Moves the end of a straight at from to where to lies along its own line, never turning it round.</summary>
        private static void Stretch(MEPCurve curve, XYZ from, XYZ to)
        {
            var loc = (LocationCurve)curve.Location;
            var line = (Line)loc.Curve;
            XYZ p = line.GetEndPoint(0), q = line.GetEndPoint(1), dir = line.Direction;
            if (p.DistanceTo(from) < q.DistanceTo(from)) p = q + dir.Multiply((to - q).DotProduct(dir));
            else q = p + dir.Multiply((to - p).DotProduct(dir));
            if ((q - p).DotProduct(dir) < Fab.Ft(10)) throw new InvalidOperationException("it would be left with no length");
            loc.Curve = Line.CreateBound(p, q);
        }
    }
}
