using System;
using System.Collections.Generic;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Fabrication;
using RevoBIM.Helpers;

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
    /// One of the two can be a Revit family with connectors (duct accessory, air terminal, mechanical equipment...). The
    /// fabrication part then does the work; an accessory or fitting connected to nothing can be moved onto the part, but
    /// equipment and air terminals stay where they are unless move_equipment is on.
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

        /// <summary>A placed family with a duct, pipe or containment connector: accessory, air terminal, equipment...</summary>
        public static bool IsFamily(Element e)
        {
            return e is FamilyInstance && Ends(e, false).Count > 0;
        }

        private static bool IsStraight(Element e)
        {
            var fp = e as FabricationPart;
            try { return fp != null && fp.IsAStraight(); } catch (Exception) { return false; }
        }

        /// <summary>Families that sit in the run and may follow the duct; everything else was put where it is on purpose.</summary>
        private static bool IsInline(Element e)
        {
            if (e.Category == null) return false;
            BuiltInCategory c = e.Category.BuiltInCategory;
            return c == BuiltInCategory.OST_DuctAccessory || c == BuiltInCategory.OST_DuctFitting ||
                   c == BuiltInCategory.OST_PipeAccessory || c == BuiltInCategory.OST_PipeFitting;
        }

        private static ConnectorManager Manager(Element e)
        {
            try
            {
                if (e is MEPCurve) return ((MEPCurve)e).ConnectorManager;
                if (e is FabricationPart) return ((FabricationPart)e).ConnectorManager;
                if (e is FamilyInstance) return ((FamilyInstance)e).MEPModel?.ConnectorManager;
            }
            catch (Exception) { }
            return null;
        }

        private static List<Connector> Ends(Element p, bool openOnly)
        {
            var list = new List<Connector>();
            ConnectorManager cmgr = Manager(p);
            if (cmgr == null) return list;
            try
            {
                foreach (Connector c in cmgr.Connectors)
                {
                    if (c.ConnectorType != ConnectorType.End) continue;
                    // Equipment also has electrical connectors, which no fabrication part can join.
                    if (p is FamilyInstance && c.Domain != Domain.DomainHvac && c.Domain != Domain.DomainPiping &&
                        c.Domain != Domain.DomainCableTrayConduit) continue;
                    if (openOnly && c.IsConnected) continue;
                    list.Add(c);
                }
            }
            catch (Exception) { }
            return list;
        }

        private static int ConnectedEnds(Element p)
        {
            int n = 0;
            foreach (Connector c in Ends(p, false)) if (c.IsConnected) n++;
            return n;
        }

        private static Connector Lookup(Document doc, ElementId partId, int connectorId)
        {
            ConnectorManager cmgr = Manager(doc.GetElement(partId));
            if (cmgr == null) return null;
            try { return cmgr.Lookup(connectorId); } catch (Exception) { return null; }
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

        private static string Describe(Element e)
        {
            var p = e as FabricationPart;
            if (p == null)
            {
                string family = "";
                try { family = ((FamilyInstance)e).Symbol.FamilyName; } catch (Exception) { }
                return e.Id + " family, " + (e.Category == null ? "no category" : e.Category.Name) + " '" + family + ": " + e.Name + "', ends connected " +
                       ConnectedEnds(e) + "/" + Ends(e, false).Count + (e.Pinned ? ", pinned" : "");
            }
            string kind = "part";
            try { kind = p.IsAStraight() ? "straight" : p.IsATap() ? "tap" : "fitting"; } catch (Exception) { }
            string name = "";
            try { name = p.Name; } catch (Exception) { }
            return p.Id + " " + kind + " '" + name + "' cid " + p.ItemCustomId + ", ends connected " + ConnectedEnds(p) + "/" + Ends(p, false).Count;
        }

        /// <summary>
        /// Joins part b (the second click) to part a. Writes nothing if no way works. Runs in its own transaction, or in a
        /// sub-transaction when the document is already being written (another tool calling it). only: try just the ways whose
        /// name starts with this (FAB Convert's list, where the way can be picked).
        /// </summary>
        public static FcnResult Join(Document doc, Element a, Element b, Dictionary<string, string> settings, FcnLog log, string only = null)
        {
            var result = new FcnResult();
            Element family = IsFamily(a) ? a : IsFamily(b) ? b : null;
            if (!(a is FabricationPart) && !(b is FabricationPart))
            {
                result.Reason = "One of the two has to be a fabrication part.";
                log.Write("result: no fabrication part in the pair");
                return result;
            }
            double maxGap = FcnCore.Mm(settings, "max_gap_mm", 500) / MmPerFt;
            double aligned = Math.Max(0.05, FcnCore.Mm(settings, "aligned_mm", 1)) / MmPerFt;

            log.Write("pair: A " + Describe(a));
            log.Write("pair: B " + Describe(b));
            // Equipment can be reached through its other connectors (supply and return), so there only a direct joint counts.
            if (family == null ? Joined(doc, a.Id, b.Id) : Adjacent(a, b))
            {
                result.Reason = family == null ? "These two parts are already connected in one run." : "These two are already connected to each other.";
                log.Write("result: already joined");
                return result;
            }

            List<Connector> endsA = Ends(a, true), endsB = Ends(b, true);
            if (endsA.Count == 0 || endsB.Count == 0)
            {
                result.Reason = (endsA.Count == 0 ? "The first one" : "The second one") + " has no open end: every end is already connected.";
                if (family != null && IsStraight(family == a ? b : a) && (family == a ? endsB : endsA).Count == 0)
                    result.Reason += " To connect into the side of a straight, put a tap on it first, then connect to the tap.";
                log.Write("result: no open end (A " + endsA.Count + ", B " + endsB.Count + ")");
                return result;
            }

            // The pair of open ends closest together, ends facing each other counted closer.
            Connector ca = null, cb = null;
            double best = double.MaxValue;
            foreach (Connector x in endsA)
                foreach (Connector y in endsB)
                {
                    if (family != null && x.Domain != y.Domain) continue;
                    double d = x.Origin.DistanceTo(y.Origin);
                    double facing = x.CoordinateSystem.BasisZ.DotProduct(y.CoordinateSystem.BasisZ);
                    double score = d + (facing > -0.9 ? 0.5 * Math.Max(d, 0.1) : 0);
                    if (score < best) { best = score; ca = x; cb = y; }
                }

            if (ca == null)
            {
                result.Reason = "They have no open ends of the same kind (a duct end only joins a duct connector, a pipe end a pipe connector).";
                log.Write("result: no ends of the same domain");
                return result;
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
                if (IsStraight(b)) attempts.Add(Attempt("lengthen B", n => Extend(doc, bId, cbId, aId, caId, aligned, n)));
                if (IsStraight(a)) attempts.Add(Attempt("lengthen A", n => Extend(doc, aId, caId, bId, cbId, aligned, n)));
            }

            // 3 A part connected to nothing is moved (and turned) onto the other end.
            if (FcnCore.On(settings, "allow_move_loose"))
            {
                bool equipment = FcnCore.On(settings, "move_equipment");
                if (CanMove(b, equipment)) attempts.Add(Attempt("move B onto A", n => Move(doc, bId, cbId, aId, caId, aligned, n)));
                if (CanMove(a, equipment)) attempts.Add(Attempt("move A onto B", n => Move(doc, aId, caId, bId, cbId, aligned, n)));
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

            if (!string.IsNullOrEmpty(only))
            {
                attempts.RemoveAll(x => !x.Key.StartsWith(only, StringComparison.Ordinal));
                if (attempts.Count == 0) { result.Reason = "That way does not suit these two."; log.Write("result: no way named " + only); return result; }
            }

            log.Write("plan: " + string.Join(", ", attempts.ConvertAll(x => x.Key).ToArray()));

            var notes = new List<string>();
            // Its own transaction when run on its own; a sub-transaction when another tool (Offset, Resize) is already writing.
            bool own = !doc.IsModifiable;
            Transaction t = own ? RevoTransaction.Start(doc, "RevoBIM FAB Connect") : null;
            SubTransaction inner = own ? null : new SubTransaction(doc);
            try
            {
                if (!own) inner.Start();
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
                                if (ok && family != null)
                                {
                                    Connector fc = family.Id == aId ? Lookup(doc, aId, caId) : Lookup(doc, bId, cbId);
                                    ok = fc != null && fc.IsConnected;
                                }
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
                if (family != null && !IsInline(family) && ConnectedEnds(family) == 0 && !FcnCore.On(settings, "move_equipment"))
                    sb.Append(" The ").Append(family.Category == null ? "family" : family.Category.Name).Append(" family was left where it is; set move_equipment=1 in ")
                      .Append(FcnCore.SettingsPath()).Append(" to let it be moved onto the duct.");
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

        /// <summary>Connected to nothing and not pinned; of the families, only those that sit in the run unless equipment may move.</summary>
        private static bool CanMove(Element e, bool equipment)
        {
            if (ConnectedEnds(e) != 0) return false;
            return e is FabricationPart || (!e.Pinned && (equipment || IsInline(e)));
        }

        private static bool CanFill(Element e)
        {
            var p = e as FabricationPart;
            try { return p != null && !p.IsAStraight() && !p.IsATap() && !p.IsAHanger() && ConnectedEnds(p) == 1; }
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
            // Revit wants the fabrication part first and the family second.
            bool withFamily = !(cm.Owner is FabricationPart) || !(ct.Owner is FabricationPart);
            Connector first = cm.Owner is FabricationPart ? cm : ct, second = cm.Owner is FabricationPart ? ct : cm;
            if (!withFamily)
            {
                bool ok = FabricationPart.ConnectAndCouple(doc, first, second);
                note.Append(" | ConnectAndCouple " + ok);
                return ok;
            }
            using (var st = new SubTransaction(doc))
            {
                st.Start();
                try
                {
                    bool ok = FabricationPart.ConnectAndCouple(doc, first, second);
                    note.Append(" | ConnectAndCouple " + ok);
                    if (ok) { st.Commit(); return true; }
                }
                catch (Exception err) { note.Append(" | ConnectAndCouple: " + err.Message.Trim()); }
                st.RollBack();
            }
            // A plain connection, only for ends that really meet and match: Revit would otherwise join across a gap.
            first = Lookup(doc, first == cm ? mId : tId, first == cm ? cmId : ctId);
            second = Lookup(doc, second == ct ? tId : mId, second == ct ? ctId : cmId);
            if (first == null || second == null || d > 1 / MmPerFt || !Facing(first, second) || Size(first) != Size(second))
            {
                note.Append(" | plain connection not tried (ends do not meet and match)");
                return false;
            }
            first.ConnectTo(second);
            note.Append(" | ConnectTo " + first.IsConnectedTo(second));
            return first.IsConnectedTo(second);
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

        private static bool Move(Document doc, ElementId mId, int cmId, ElementId tId, int ctId, double aligned, StringBuilder note)
        {
            return doc.GetElement(mId) is FabricationPart
                ? MoveLoose(doc, mId, cmId, tId, ctId, aligned, note)
                : MoveFamily(doc, mId, cmId, tId, ctId, aligned, note);
        }

        private static bool Facing(Connector x, Connector y)
        {
            return x.CoordinateSystem.BasisZ.DotProduct(y.CoordinateSystem.BasisZ) < -0.9999;
        }

        /// <summary>
        /// Turn and move a family connected to nothing so its connector sits on the part's open end, then join. Some families
        /// cannot be tilted out of their level or host; where it ended up is measured, and the move undone if it is not on the end.
        /// </summary>
        private static bool MoveFamily(Document doc, ElementId mId, int cmId, ElementId tId, int ctId, double aligned, StringBuilder note)
        {
            for (int quarter = 0; quarter < 4; quarter++)
            {
                using (var st = new SubTransaction(doc))
                {
                    st.Start();
                    try
                    {
                        Connector cm = Lookup(doc, mId, cmId), ct = Lookup(doc, tId, ctId);
                        if (cm == null || ct == null) { note.Append(" | connector gone"); st.RollBack(); return false; }
                        bool round = cm.Shape == ConnectorProfileType.Round;
                        if (round && quarter > 0) { st.RollBack(); break; }

                        // Face the end: about the upright axis when it has to turn right round.
                        XYZ z = cm.CoordinateSystem.BasisZ, want = ct.CoordinateSystem.BasisZ.Negate();
                        double turn = z.AngleTo(want);
                        if (turn > 1e-6)
                        {
                            XYZ axis = z.CrossProduct(want);
                            if (axis.GetLength() < 1e-6) axis = Math.Abs(z.Z) < 0.9 ? z.CrossProduct(XYZ.BasisZ).CrossProduct(z) : cm.CoordinateSystem.BasisX;
                            Turn(doc, mId, cm.Origin, axis, turn);
                            cm = Lookup(doc, mId, cmId);
                        }
                        // Then width along width, a quarter at a time, starting from the way round it already is.
                        if (!round)
                        {
                            XYZ along = ct.CoordinateSystem.BasisZ;
                            double twist = cm.CoordinateSystem.BasisX.AngleOnPlaneTo(ct.CoordinateSystem.BasisX, along);
                            twist = twist - Math.Round(twist / (Math.PI / 2)) * (Math.PI / 2) + quarter * Math.PI / 2;
                            if (Math.Abs(twist) > 1e-6)
                            {
                                Turn(doc, mId, cm.Origin, along, twist);
                                cm = Lookup(doc, mId, cmId);
                            }
                        }
                        XYZ by = ct.Origin - cm.Origin;
                        if (by.GetLength() > 1e-9) ElementTransformUtils.MoveElement(doc, mId, by);
                        doc.Regenerate();
                        cm = Lookup(doc, mId, cmId);
                        ct = Lookup(doc, tId, ctId);
                        bool on = cm.Origin.DistanceTo(ct.Origin) <= aligned && Facing(cm, ct);
                        note.Append(" | family moved, quarter " + quarter + ", on the end " + on);
                        if (on && (round || SameWayRound(cm, ct)) && Couple(doc, mId, cmId, tId, ctId, aligned, note)) { st.Commit(); return true; }
                    }
                    catch (Exception err) { note.Append(" | move family: " + err.Message.Trim()); }
                    st.RollBack();
                }
            }
            return false;
        }

        private static void Turn(Document doc, ElementId id, XYZ at, XYZ axis, double angle)
        {
            ElementTransformUtils.RotateElement(doc, id, Line.CreateBound(at, at + axis.Normalize()), angle);
            doc.Regenerate();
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

        /// <summary>True when the two are joined to each other, directly or with one part (a coupling) between them.</summary>
        private static bool Adjacent(Element a, Element b)
        {
            List<Element> near = Neighbours(a);
            if (near.Exists(n => n.Id == b.Id)) return true;
            foreach (Element n in Neighbours(b))
            {
                var fp = n as FabricationPart;
                bool coupling = false;
                try { coupling = fp != null && !fp.IsAStraight() && Ends(fp, false).Count == 2 && fp.CenterlineLength < 100 / MmPerFt; } catch (Exception) { }
                if (coupling && near.Exists(x => x.Id == n.Id)) return true;
            }
            return false;
        }

        private static List<Element> Neighbours(Element e)
        {
            var list = new List<Element>();
            foreach (Connector c in Ends(e, false))
            {
                if (!c.IsConnected) continue;
                foreach (Connector r in c.AllRefs)
                    if (r.Owner != null && r.Owner.Id != e.Id && !(r.Owner is MEPSystem)) list.Add(r.Owner);
            }
            return list;
        }

        /// <summary>True when b can be reached from a through connected connectors.</summary>
        public static bool Joined(Document doc, ElementId a, ElementId b)
        {
            var seen = new HashSet<ElementId> { a };
            var todo = new Queue<ElementId>();   // nearest first, so the limit cannot be used up on another branch
            todo.Enqueue(a);
            while (todo.Count > 0 && seen.Count < 5000)
            {
                ConnectorManager cmgr = Manager(doc.GetElement(todo.Dequeue()));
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
    }
}
