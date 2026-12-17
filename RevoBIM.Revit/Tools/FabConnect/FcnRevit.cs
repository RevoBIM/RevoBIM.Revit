using System;
using System.Collections.Generic;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Fabrication;

namespace RevoBIM.Tools.FabConnect
{
    /// <summary>What happened to one pair of parts.</summary>
    public sealed class FcnResult
    {
        public bool Ok;
        public string Method = "";
        public string Reason = "";
    }

    /// <summary>
    /// FAB Connect's Revit side: find the two open ends that face each other, then try, in order and each in its own
    /// sub-transaction that is rolled back unless the two parts end up in one connected run:
    /// 1 join them where they are (ends already touching and in line); 2 lengthen or shorten a straight onto the other
    /// end (in line, gap or overlap); 3 move a part that is connected to nothing onto the other end; 4 Revit's Stretch
    /// and Fit from a fitting with one open end, which adds straights to bridge the gap. ConnectAndCouple makes the
    /// joint, adding a coupling where the two connection types need one. One undo step per pair.
    /// </summary>
    public static class FcnRevit
    {
        private const double MmPerFt = 304.8;

        public static bool IsJoinable(Element e)
        {
            var fp = e as FabricationPart;
            if (fp == null) return false;
            try { return !fp.IsAHanger(); } catch (Exception) { return false; }
        }

        private static List<Connector> Ends(FabricationPart p, bool openOnly)
        {
            var list = new List<Connector>();
            try
            {
                foreach (Connector c in p.ConnectorManager.Connectors)
                {
                    if (c.ConnectorType != ConnectorType.End) continue;
                    if (openOnly && c.IsConnected) continue;
                    list.Add(c);
                }
            }
            catch (Exception) { }
            return list;
        }

        private static int ConnectedEnds(FabricationPart p)
        {
            int n = 0;
            foreach (Connector c in Ends(p, false)) if (c.IsConnected) n++;
            return n;
        }

        private static Connector Lookup(Document doc, ElementId partId, int connectorId)
        {
            var p = doc.GetElement(partId) as FabricationPart;
            if (p == null) return null;
            try { return p.ConnectorManager.Lookup(connectorId); } catch (Exception) { return null; }
        }

        private static string Size(Connector c)
        {
            try
            {
                if (c.Shape == ConnectorProfileType.Round) return "round d" + FcnCore.F(c.Radius * 2 * MmPerFt);
                return c.Shape.ToString().ToLowerInvariant() + " " + FcnCore.F(c.Width * MmPerFt) + "x" + FcnCore.F(c.Height * MmPerFt);
            }
            catch (Exception) { return "?"; }
        }

        private static string Pt(XYZ p)
        {
            return "(" + FcnCore.F(p.X * MmPerFt) + ", " + FcnCore.F(p.Y * MmPerFt) + ", " + FcnCore.F(p.Z * MmPerFt) + ")";
        }

        private static string Describe(FabricationPart p)
        {
            string kind = "part";
            try { kind = p.IsAStraight() ? "straight" : p.IsATap() ? "tap" : "fitting"; } catch (Exception) { }
            string name = "";
            try { name = p.Name; } catch (Exception) { }
            return p.Id + " " + kind + " '" + name + "' cid " + p.ItemCustomId + ", ends connected " + ConnectedEnds(p) + "/" + Ends(p, false).Count;
        }

        /// <summary>
        /// Joins part b (the second click) to part a. Writes nothing if no way works. Runs in its own transaction, or in a
        /// sub-transaction when the document is already being written (another tool calling it).
        /// </summary>
        public static FcnResult Join(Document doc, FabricationPart a, FabricationPart b, Dictionary<string, string> settings, FcnLog log)
        {
            var result = new FcnResult();
            double maxGap = FcnCore.Mm(settings, "max_gap_mm", 500) / MmPerFt;
            double aligned = Math.Max(0.05, FcnCore.Mm(settings, "aligned_mm", 1)) / MmPerFt;

            log.Write("pair: A " + Describe(a));
            log.Write("pair: B " + Describe(b));
            if (Joined(doc, a.Id, b.Id))
            {
                result.Reason = "These two parts are already connected in one run.";
                log.Write("result: already joined");
                return result;
            }

            List<Connector> endsA = Ends(a, true), endsB = Ends(b, true);
            if (endsA.Count == 0 || endsB.Count == 0)
            {
                result.Reason = (endsA.Count == 0 ? "The first part" : "The second part") + " has no open end: every end is already connected.";
                log.Write("result: no open end (A " + endsA.Count + ", B " + endsB.Count + ")");
                return result;
            }

            // The pair of open ends closest together, ends facing each other counted closer.
            Connector ca = null, cb = null;
            double best = double.MaxValue;
            foreach (Connector x in endsA)
                foreach (Connector y in endsB)
                {
                    double d = x.Origin.DistanceTo(y.Origin);
                    double facing = x.CoordinateSystem.BasisZ.DotProduct(y.CoordinateSystem.BasisZ);
                    double score = d + (facing > -0.9 ? 0.5 * Math.Max(d, 0.1) : 0);
                    if (score < best) { best = score; ca = x; cb = y; }
                }

            XYZ za = ca.CoordinateSystem.BasisZ, zb = cb.CoordinateSystem.BasisZ;
            XYZ gap = cb.Origin - ca.Origin;
            double dist = gap.GetLength();
            double axial = gap.DotProduct(za);
            double lateral = (gap - za.Multiply(axial)).GetLength();
            double angle = Math.Acos(Math.Max(-1, Math.Min(1, -za.DotProduct(zb)))) * 180 / Math.PI;
            bool inLine = angle < 0.5 && lateral <= aligned;
            bool validDirect = false;
            try { validDirect = FabricationUtils.ValidateConnectivity(doc, ca, cb); } catch (Exception) { }
            log.Write("ends: A c" + ca.Id + " " + Size(ca) + " at " + Pt(ca.Origin) + " | B c" + cb.Id + " " + Size(cb) + " at " + Pt(cb.Origin));
            log.Write("ends: distance " + FcnCore.F(dist * MmPerFt) + " mm, along " + FcnCore.F(axial * MmPerFt) + " mm, out of line " +
                      FcnCore.F(lateral * MmPerFt) + " mm, angle off facing " + angle.ToString("0.##") + " deg, direct joint valid " + validDirect);

            if (dist > maxGap)
            {
                result.Reason = "The nearest open ends are " + FcnCore.F(dist * MmPerFt) + " mm apart, more than the " +
                                FcnCore.F(maxGap * MmPerFt) + " mm limit (max_gap_mm in " + FcnCore.SettingsPath() + ").";
                log.Write("result: too far");
                return result;
            }

            string sizeNote = Size(ca) == Size(cb) ? "" : " The two ends are different sizes (" + Size(ca) + " and " + Size(cb) + ").";

            ElementId aId = a.Id, bId = b.Id;
            int caId = ca.Id, cbId = cb.Id;
            var attempts = new List<KeyValuePair<string, Func<StringBuilder, bool>>>();

            // 1 Already touching and in line: just join them.
            if (dist <= aligned && angle < 0.5)
                attempts.Add(Attempt("join in place", n => Couple(doc, bId, cbId, aId, caId, aligned, n)));

            // 2 In line, with a gap or an overlap: stretch or shorten a straight (the second click first).
            if (inLine)
            {
                if (b.IsAStraight()) attempts.Add(Attempt("lengthen B", n => Extend(doc, bId, cbId, aId, caId, aligned, n)));
                if (a.IsAStraight()) attempts.Add(Attempt("lengthen A", n => Extend(doc, aId, caId, bId, cbId, aligned, n)));
            }

            // 3 A part connected to nothing is moved (and turned) onto the other end.
            if (FcnCore.On(settings, "allow_move_loose"))
            {
                if (ConnectedEnds(b) == 0) attempts.Add(Attempt("move B onto A", n => MoveLoose(doc, bId, cbId, aId, caId, aligned, n)));
                if (ConnectedEnds(a) == 0) attempts.Add(Attempt("move A onto B", n => MoveLoose(doc, aId, caId, bId, cbId, aligned, n)));
            }

            // 4 Revit's Stretch and Fit from a fitting with one open end, which adds what it needs to bridge the gap.
            if (FcnCore.On(settings, "allow_fill"))
            {
                if (CanFill(b)) attempts.Add(Attempt("stretch and fit B", n => Fill(doc, bId, cbId, aId, caId, n)));
                if (CanFill(a)) attempts.Add(Attempt("stretch and fit A", n => Fill(doc, aId, caId, bId, cbId, n)));
            }

            // Last resort for ends that look apart but are within Revit's own tolerance.
            if (!(dist <= aligned && angle < 0.5))
                attempts.Add(Attempt("join as they are", n => Couple(doc, bId, cbId, aId, caId, double.MaxValue, n)));

            log.Write("plan: " + string.Join(", ", attempts.ConvertAll(x => x.Key).ToArray()));

            var notes = new List<string>();
            // Its own transaction when run on its own; a sub-transaction when another tool (Offset, Resize) is already writing.
            bool own = !doc.IsModifiable;
            Transaction t = own ? new Transaction(doc, "RevoBIM FAB Connect") : null;
            SubTransaction inner = own ? null : new SubTransaction(doc);
            try
            {
                if (own)
                {
                    FailureHandlingOptions fho = t.GetFailureHandlingOptions();
                    fho.SetFailuresPreprocessor(new WarningSwallower());
                    fho.SetClearAfterRollback(true);
                    t.SetFailureHandlingOptions(fho);
                    t.Start();
                }
                else inner.Start();
                foreach (var attempt in attempts)
                {
                    var note = new StringBuilder();
                    bool ok = false;
                    using (var st = new SubTransaction(doc))
                    {
                        st.Start();
                        try
                        {
                            ok = attempt.Value(note);
                            if (ok)
                            {
                                doc.Regenerate();
                                ok = Joined(doc, aId, bId);
                                if (!ok) note.Append(" | not one run afterwards");
                            }
                        }
                        catch (Exception err)
                        {
                            ok = false;
                            note.Append(" | " + err.GetType().Name + ": " + err.Message.Trim());
                        }
                        if (ok) st.Commit(); else st.RollBack();
                    }
                    log.Write("try: " + attempt.Key + " -> " + (ok ? "OK" : "no") + note);
                    if (ok) { result.Ok = true; result.Method = attempt.Key; break; }
                    notes.Add(attempt.Key + ": " + note.ToString().Trim(' ', '|'));
                }

                if (result.Ok)
                {
                    TransactionStatus status = own ? t.Commit() : inner.Commit();
                    log.Write("commit: " + status);
                    if (status != TransactionStatus.Committed)
                    {
                        result.Ok = false;
                        result.Reason = "Revit would not keep the joint (" + status + ")." + sizeNote;
                    }
                }
                else
                {
                    if (own) t.RollBack(); else inner.RollBack();
                }
            }
            finally
            {
                if (t != null) t.Dispose();
                if (inner != null) inner.Dispose();
            }

            if (!result.Ok && result.Reason.Length == 0)
            {
                var sb = new StringBuilder();
                sb.Append("The ends are ").Append(FcnCore.F(dist * MmPerFt)).Append(" mm apart, ")
                  .Append(FcnCore.F(lateral * MmPerFt)).Append(" mm out of line and ").Append(angle.ToString("0.#")).Append(" deg off facing.");
                sb.Append(sizeNote);
                if (attempts.Count == 0 || (attempts.Count == 1 && attempts[0].Key == "join as they are"))
                    sb.Append(" Neither part can be moved or stretched: both are connected to the rest of their run, the gap is not in line for a straight to be lengthened, and neither end is on a fitting Stretch and Fit can use.");
                sb.Append("\n\nTried:\n- ").Append(string.Join("\n- ", notes.ToArray()));
                result.Reason = sb.ToString();
            }
            log.Write("result: " + (result.Ok ? "joined by " + result.Method : "not joined"));
            return result;
        }

        private static KeyValuePair<string, Func<StringBuilder, bool>> Attempt(string name, Func<StringBuilder, bool> run)
        {
            return new KeyValuePair<string, Func<StringBuilder, bool>>(name, run);
        }

        private static bool CanFill(FabricationPart p)
        {
            try { return !p.IsAStraight() && !p.IsATap() && !p.IsAHanger() && ConnectedEnds(p) == 1; }
            catch (Exception) { return false; }
        }

        /// <summary>ConnectAndCouple once the two ends are within reach; adds a coupling where the connection types need one.</summary>
        private static bool Couple(Document doc, ElementId mId, int cmId, ElementId tId, int ctId, double reach, StringBuilder note)
        {
            doc.Regenerate();
            Connector cm = Lookup(doc, mId, cmId), ct = Lookup(doc, tId, ctId);
            if (cm == null || ct == null) { note.Append(" | connector gone"); return false; }
            double d = cm.Origin.DistanceTo(ct.Origin);
            note.Append(" | ends " + FcnCore.F(d * MmPerFt) + " mm apart");
            if (d > reach) { note.Append(" (not close enough)"); return false; }
            bool ok = FabricationPart.ConnectAndCouple(doc, cm, ct);
            note.Append(" | ConnectAndCouple " + ok);
            return ok;
        }

        /// <summary>Lengthen (or shorten) straight s at its open end so it lands on the other end, then join.</summary>
        private static bool Extend(Document doc, ElementId sId, int csId, ElementId tId, int ctId, double aligned, StringBuilder note)
        {
            var s = doc.GetElement(sId) as FabricationPart;
            Connector cs = Lookup(doc, sId, csId), ct = Lookup(doc, tId, ctId);
            if (s == null || cs == null || ct == null) { note.Append(" | connector gone"); return false; }
            if (!s.CanAdjustEndLength(cs)) { note.Append(" | Revit says this end's length cannot be changed"); return false; }
            double g = (ct.Origin - cs.Origin).DotProduct(cs.CoordinateSystem.BasisZ);
            note.Append(" | change " + FcnCore.F(g * MmPerFt) + " mm");

            // AdjustEndLength's "length" is tried as a change first, then the second flag; each is measured, not trusted.
            foreach (bool totalOnly in new[] { false, true })
            {
                using (var st = new SubTransaction(doc))
                {
                    st.Start();
                    try
                    {
                        double r = s.AdjustEndLength(cs, g, totalOnly);
                        doc.Regenerate();
                        Connector after = Lookup(doc, sId, csId);
                        double left = after == null ? double.MaxValue : after.Origin.DistanceTo(Lookup(doc, tId, ctId).Origin);
                        note.Append(" | adjust(" + totalOnly + ") gave " + FcnCore.F(r * MmPerFt) + ", ends now " + FcnCore.F(left * MmPerFt) + " mm apart");
                        if (left <= aligned && Couple(doc, sId, csId, tId, ctId, aligned, note)) { st.Commit(); return true; }
                    }
                    catch (Exception err) { note.Append(" | adjust(" + totalOnly + "): " + err.Message.Trim()); }
                    st.RollBack();
                }
            }

            // Fallback: the straight's length parameter, checked the same way.
            Parameter len = s.get_Parameter(BuiltInParameter.FABRICATION_PART_LENGTH);
            if (len != null && !len.IsReadOnly && len.StorageType == StorageType.Double)
            {
                using (var st = new SubTransaction(doc))
                {
                    st.Start();
                    try
                    {
                        len.Set(len.AsDouble() + g);
                        doc.Regenerate();
                        Connector after = Lookup(doc, sId, csId);
                        double left = after == null ? double.MaxValue : after.Origin.DistanceTo(Lookup(doc, tId, ctId).Origin);
                        note.Append(" | length parameter: ends now " + FcnCore.F(left * MmPerFt) + " mm apart");
                        if (left <= aligned && Couple(doc, sId, csId, tId, ctId, aligned, note)) { st.Commit(); return true; }
                    }
                    catch (Exception err) { note.Append(" | length parameter: " + err.Message.Trim()); }
                    st.RollBack();
                }
            }
            return false;
        }

        /// <summary>Move part m, connected to nothing, onto the target end (turned a quarter at a time for rectangular ends), then join.</summary>
        private static bool MoveLoose(Document doc, ElementId mId, int cmId, ElementId tId, int ctId, double aligned, StringBuilder note)
        {
            Connector cm0 = Lookup(doc, mId, cmId);
            if (cm0 == null) { note.Append(" | connector gone"); return false; }
            bool round = cm0.Shape == ConnectorProfileType.Round;
            double[] turns = round ? new[] { 0.0 } : new[] { 0.0, Math.PI / 2, Math.PI, 3 * Math.PI / 2 };
            foreach (double turn in turns)
            {
                using (var st = new SubTransaction(doc))
                {
                    st.Start();
                    try
                    {
                        Connector cm = Lookup(doc, mId, cmId), ct = Lookup(doc, tId, ctId);
                        bool moved = FabricationPart.AlignPartByConnectors(doc, cm, ct, turn);
                        doc.Regenerate();
                        cm = Lookup(doc, mId, cmId);
                        ct = Lookup(doc, tId, ctId);
                        string deg = (turn * 180 / Math.PI).ToString("0");
                        note.Append(" | align " + deg + " deg " + moved);
                        if (moved && (round || SameWayRound(cm, ct)) && Couple(doc, mId, cmId, tId, ctId, aligned, note)) { st.Commit(); return true; }
                        if (moved && !round) note.Append(" (width and height do not match this way round)");
                    }
                    catch (Exception err) { note.Append(" | align: " + err.Message.Trim()); }
                    st.RollBack();
                }
            }
            return false;
        }

        /// <summary>For rectangular and oval ends: width lies along width once aligned (or, for ends the same size, either way works).</summary>
        private static bool SameWayRound(Connector cm, Connector ct)
        {
            try
            {
                double tol = 0.5 / MmPerFt;
                double dot = Math.Abs(cm.CoordinateSystem.BasisX.DotProduct(ct.CoordinateSystem.BasisX));
                bool same = Math.Abs(cm.Width - ct.Width) < tol && Math.Abs(cm.Height - ct.Height) < tol;
                bool swapped = Math.Abs(cm.Width - ct.Height) < tol && Math.Abs(cm.Height - ct.Width) < tol;
                if (!same && !swapped) return dot > 0.99; // different sizes: keep the width directions together
                return (same && dot > 0.99) || (swapped && dot < 0.01);
            }
            catch (Exception) { return true; }
        }

        /// <summary>Revit's Stretch and Fit from fitting m's open end to the target end.</summary>
        private static bool Fill(Document doc, ElementId mId, int cmId, ElementId tId, int ctId, StringBuilder note)
        {
            Connector cm = Lookup(doc, mId, cmId), ct = Lookup(doc, tId, ctId);
            if (cm == null || ct == null) { note.Append(" | connector gone"); return false; }
            FabricationPartRouteEnd end = FabricationPartRouteEnd.CreateFromConnector(ct);
            ISet<ElementId> added;
            FabricationPartFitResult fit = FabricationPart.StretchAndFit(doc, cm, end, out added);
            note.Append(" | " + fit + ", " + (added == null ? 0 : added.Count) + " new part(s)");
            return fit == FabricationPartFitResult.Success;
        }

        /// <summary>True when b can be reached from a through connected connectors.</summary>
        public static bool Joined(Document doc, ElementId a, ElementId b)
        {
            var seen = new HashSet<ElementId> { a };
            var todo = new Queue<ElementId>();   // nearest first, so the limit cannot be used up on another branch
            todo.Enqueue(a);
            while (todo.Count > 0 && seen.Count < 5000)
            {
                Element e = doc.GetElement(todo.Dequeue());
                ConnectorManager cmgr = null;
                try
                {
                    if (e is MEPCurve) cmgr = ((MEPCurve)e).ConnectorManager;
                    else if (e is FabricationPart) cmgr = ((FabricationPart)e).ConnectorManager;
                    else if (e is FamilyInstance) cmgr = ((FamilyInstance)e).MEPModel?.ConnectorManager;
                }
                catch (Exception) { }
                if (cmgr == null) continue;
                foreach (Connector c in cmgr.Connectors)
                {
                    if (!c.IsConnected) continue;
                    foreach (Connector r in c.AllRefs)
                    {
                        Element o = r.Owner;
                        if (o == null || !seen.Add(o.Id)) continue;
                        if (o.Id == b) return true;
                        todo.Enqueue(o.Id);
                    }
                }
            }
            return false;
        }

        /// <summary>Warnings from the joint are deleted so they do not stop the run; errors still roll it back.</summary>
        private sealed class WarningSwallower : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
            {
                foreach (FailureMessageAccessor f in fa.GetFailureMessages())
                    if (f.GetSeverity() == FailureSeverity.Warning) fa.DeleteWarning(f);
                return FailureProcessingResult.Continue;
            }
        }
    }
}
