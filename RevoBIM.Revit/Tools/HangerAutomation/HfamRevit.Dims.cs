using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.HangerAutomation
{
    public static partial class HfamRevit
    {
        // ============================================================= dimension
        /// <summary>The (reference, which) pair dim_ref_across returns. Ref is null (and Which null) when nothing was found.</summary>
        public class DimRef
        {
            public Reference Ref;
            public string Which;
        }

        /// <summary>The family's centre reference square to the run, chosen from the instance's own axes (so a
        /// hanger turned either way works), falling back to the other centre, then to a face square to the run.</summary>
        public static DimRef DimRefAcross(Element inst, V3 along)
        {
            string first;
            try
            {
                FamilyInstance fi = (FamilyInstance)inst;
                XYZ h = fi.HandOrientation, f = fi.FacingOrientation;
                first = HfamCore.ReferenceTypeAcross(new V3(h.X, h.Y, 0.0), new V3(f.X, f.Y, 0.0), along);
            }
            catch (Exception) { first = "CenterFrontBack"; }
            string other = first == "CenterFrontBack" ? "CenterLeftRight" : "CenterFrontBack";
            foreach (string n in new[] { first, other })
            {
                try
                {
                    FamilyInstanceReferenceType t = (FamilyInstanceReferenceType)Enum.Parse(typeof(FamilyInstanceReferenceType), n);
                    IList<Reference> refs = ((FamilyInstance)inst).GetReferences(t);
                    if (refs != null && refs.Count > 0) return new DimRef { Ref = refs[0], Which = n };
                }
                catch (Exception) { }
            }
            try
            {
                List<PlanarFace> fs = FhaRevit.FacesAcross(inst, along, null);
                if (fs.Count > 0)
                {
                    V3? p = InstancePoint(inst);
                    PlanarFace best = null; double bestKey = 0;
                    foreach (PlanarFace fa in fs)
                    {
                        double k = Math.Abs(FhaRevit.T(fa, p.Value, along));
                        if (best == null || k < bestKey) { best = fa; bestKey = k; }
                    }
                    return new DimRef { Ref = best.Reference, Which = "face" };
                }
            }
            catch (Exception) { }
            return new DimRef();
        }

        public static Reference DimRefsFor(Element inst, string axis, V3? along = null)
        {
            V3 a = along ?? (axis == "X" ? new V3(0.0, 1.0, 0.0) : new V3(1.0, 0.0, 0.0));
            return DimRefAcross(inst, a).Ref;
        }

        /// <summary>One chained dimension along a run in `view`: the run's ends and every
        /// hanger's centre plane square to the run. Revit refuses a dimension whose
        /// references it cannot see in that view (a duct end outside the crop, say),
        /// so if the full chain is refused it is tried again on the hangers alone.
        /// Every reason it gives up is logged. Returns hangers dimensioned.</summary>
        public static int ChainDimension(Document doc, View view, V3 pStart, V3 pEnd, IEnumerable<Element> insts, Element firstEl, Element lastEl,
                                         string axis, FhaSettings settings, FhaDebugLog log, DimensionType dimType = null)
        {
            try { doc.Regenerate(); }   // hangers placed this run need geometry before another view can reference them
            catch (Exception) { }
            V3 d = FhaCore.VNorm(FhaCore.VSub(pEnd, pStart));
            var hang = new List<KeyValuePair<double, Reference>>();
            foreach (Element inst in insts)
            {
                DimRef dr = DimRefAcross(inst, d);
                V3? p = InstancePoint(inst);
                if (dr.Ref != null && p != null)
                    hang.Add(new KeyValuePair<double, Reference>(FhaCore.VDot(FhaCore.VSub(p.Value, pStart), d), dr.Ref));
                else
                    log.Add("   dimension: hanger " + Inv(Eid(inst.Id)) + " has no reference square to the run");
            }
            var ends = new List<KeyValuePair<double, Reference>>();
            foreach (bool atEnd in new[] { false, true })
            {
                Element el = atEnd ? lastEl : firstEl;
                List<PlanarFace> fs = FhaRevit.FacesAcross(el, d, view);
                if (fs.Count > 0)
                {
                    PlanarFace f = null; double fk = 0;
                    foreach (PlanarFace c in fs)
                    {
                        double k = FhaRevit.T(c, pStart, d);
                        if (f == null || (atEnd ? k > fk : k < fk)) { f = c; fk = k; }
                    }
                    ends.Add(new KeyValuePair<double, Reference>(FhaRevit.T(f, pStart, d), f.Reference));
                }
            }
            V3 p0, p1;
            FhaRevit.ViewDimLine(view, pStart, pEnd, FhaCore.AsFloat(settings, "fam_dim_offset", 800.0), out p0, out p1);
            Line line = Line.CreateBound(ToXyz(p0), ToXyz(p1));
            var tries = new List<KeyValuePair<string, List<KeyValuePair<double, Reference>>>>
            {
                new KeyValuePair<string, List<KeyValuePair<double, Reference>>>("run ends and hangers", hang.Concat(ends).ToList()),
                new KeyValuePair<string, List<KeyValuePair<double, Reference>>>("hangers only", hang),
            };
            string last = null;
            foreach (var tr in tries)
            {
                string label = tr.Key;
                List<KeyValuePair<double, Reference>> items = FhaCore.CollapseRefs(tr.Value, 0.01);
                if (hang.Count == 0 || items.Count < 2)
                {
                    last = Inv(items.Count) + " usable references (" + Inv(hang.Count) + " hangers)";
                    continue;
                }
                ReferenceArray refs = new ReferenceArray();
                foreach (var kv in items) refs.Append(kv.Value);
                try
                {
                    if (dimType != null)
                        doc.Create.NewDimension(view, line, refs, dimType);
                    else
                        doc.Create.NewDimension(view, line, refs);
                    log.Add("   dimension in " + ElName(view) + ": " + label + ", " + Inv(items.Count) + " references"
                            + (label == tries[0].Key ? "" : " (the full chain was refused)"));
                    return hang.Count;
                }
                catch (Exception ex)
                {
                    last = label + ": " + ex.Message;
                    log.Add("   dimension in " + ElName(view) + " refused (" + last + ")");
                }
            }
            log.Add("   no dimension in " + ElName(view) + " - " + (last ?? "None"));
            return 0;
        }

        // ======================================================= dimension placer
        public static bool IsFloorPlan(View view)
        {
            try { return !view.IsTemplate && view.ViewType == ViewType.FloorPlan; }
            catch (Exception) { return false; }
        }

        /// <summary>Hanger family instances visible in the view: the configured / chosen
        /// families, plus anything in MEP Ancillary Framing.</summary>
        public static List<FamilyInstance> ViewHangers(Document doc, View view, ICollection<string> familyNames)
        {
            var o = new List<FamilyInstance>();
            FilteredElementCollector col;
            try { col = new FilteredElementCollector(doc, view.Id).OfClass(typeof(FamilyInstance)); }
            catch (Exception) { return o; }
            foreach (Element e in col)
            {
                try
                {
                    if (HangerCatKey(e) == null) continue;
                    FamilyInstance fi = (FamilyInstance)e;
                    if (familyNames.Contains(ElName(fi.Symbol.Family)) || CatIs(e, "OST_MEPAncillaryFraming"))
                        o.Add(fi);
                }
                catch (Exception) { }
            }
            return o;
        }

        public static List<ElementId> ViewDimensionIds(Document doc, View view)
        {
            var ids = new List<ElementId>();
            try
            {
                foreach (Element d in new FilteredElementCollector(doc, view.Id).OfCategory(FhaRevit.Bic("OST_Dimensions")).WhereElementIsNotElementType())
                    ids.Add(d.Id);
            }
            catch (Exception) { }
            return ids;
        }

        public static void ResetIsolate(Document doc, View view, FhaDebugLog log)
        {
            Transaction t = FhaRevit.StartTxn(doc, "Hanger dimensions - show all");
            try
            {
                view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                FhaRevit.Committed(t);
            }
            catch (Exception ex)
            {
                FhaRevit.Rollback(t);
                log.Add("reset isolate: " + ex.Message);
            }
        }

        public static bool Isolate(Document doc, View view, IEnumerable<ElementId> ids, FhaDebugLog log)
        {
            Transaction t = FhaRevit.StartTxn(doc, "Hanger dimensions - isolate hangers");
            try
            {
                List<ElementId> lst = new List<ElementId>();
                foreach (ElementId i in ids) lst.Add(i);
                view.IsolateElementsTemporary(lst);
                return FhaRevit.Committed(t);
            }
            catch (Exception ex)
            {
                FhaRevit.Rollback(t);
                log.Add("isolate: " + ex.Message);
                return false;
            }
        }

        // ------------------------------------------------ walls and structure a dimension runs to (this model or a link)
        /// <summary>What the dimension placer can run a dimension to besides hangers.</summary>
        public static readonly string[] DimStructureCats =
            { "OST_Walls", "OST_Columns", "OST_StructuralColumns", "OST_StructuralFraming", "OST_StructuralFoundation" };

        public static bool IsDimStructure(Element e)
        {
            try { return e != null && !(e is ElementType) && DimStructureCats.Any(c => CatIs(e, c)); }
            catch (Exception) { return false; }
        }

        /// <summary>A wall, column or structure element picked as an end of a dimension; Link is its link instance, or null.</summary>
        public class DimTarget
        {
            public Element El;
            public RevitLinkInstance Link;
            public bool Used;
            public string Refused;

            public string Label()
            {
                string cat;
                try { cat = El.Category != null ? El.Category.Name : "element"; }
                catch (Exception) { cat = "element"; }
                return cat + " " + Inv(Eid(El.Id)) + (Link != null ? " in link " + ElName(Link) : "");
            }
        }

        public static List<ElementId> ViewStructureIds(Document doc, View view)
        {
            try
            {
                var cats = DimStructureCats.Select(c => FhaRevit.Bic(c)).ToList();
                return new FilteredElementCollector(doc, view.Id).WherePasses(new ElementMulticategoryFilter(cats))
                    .WhereElementIsNotElementType().ToElementIds().ToList();
            }
            catch (Exception) { return new List<ElementId>(); }
        }

        public static List<ElementId> ViewLinkIds(Document doc, View view)
        {
            try { return new FilteredElementCollector(doc, view.Id).OfClass(typeof(RevitLinkInstance)).ToElementIds().ToList(); }
            catch (Exception) { return new List<ElementId>(); }
        }

        /// <summary>The second pick of the dimension placer: walls, columns and structure inside linked models. Finish with nothing
        /// picked (or Esc) means none.</summary>
        private static List<DimTarget> PickLinkedDimTargets(UIDocument uidoc, FhaDebugLog log)
        {
            Document doc = uidoc.Document;
            var o = new List<DimTarget>();
            var req = new FinishRequest
            {
                Title = "Select linked walls or structure",
                Detail = FhaFinish.Detail("Click the walls, columns or structure in linked models the dimension runs to (none: Finish straight away)"),
            };
            try { req.MainWindow = uidoc.Application.MainWindowHandle; }
            catch (Exception) { }
            FhaFinish.Arm(req);
            string outcome = "error";
            try
            {
                IList<Reference> refs = uidoc.Selection.PickObjects(Autodesk.Revit.UI.Selection.ObjectType.LinkedElement, new LinkedFilter(doc, IsDimStructure),
                    "Click linked walls, columns or structure to dimension to, then Finish (Finish with nothing picked for none)");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (Reference r in refs)
                {
                    try
                    {
                        RevitLinkInstance link = doc.GetElement(r.ElementId) as RevitLinkInstance;
                        Document ld = link != null ? link.GetLinkDocument() : null;
                        Element el = ld != null ? ld.GetElement(r.LinkedElementId) : null;
                        if (el != null && seen.Add(Inv(Eid(link.Id)) + "/" + Inv(Eid(el.Id)))) o.Add(new DimTarget { El = el, Link = link });
                    }
                    catch (Exception) { }
                }
                outcome = "picked " + Inv(o.Count);
            }
            catch (Exception)
            {
                outcome = "cancelled";   // Esc: no linked element, the hangers are still dimensioned
            }
            finally
            {
                FhaFinish.Disarm(outcome);
            }
            log.Add("linked pick: " + outcome);
            return o;
        }

        private static string StableOf(Document doc, Reference r)
        {
            try { return r.ConvertToStableRepresentation(doc); }
            catch (Exception) { return null; }
        }

        /// <summary>The face of a picked wall / structure element a run's dimension reaches first: flat, square to the run (its
        /// normal along <paramref name="d"/>), with the run's line passing through it (300 mm either side allowed), and the nearest
        /// such face to the hangers (which span tMin..tMax along d). <paramref name="tFace"/> is its place along d;
        /// <paramref name="variants"/> the references to try, best first. False, with why, when the element has no such face.</summary>
        private static bool StructureFace(Document doc, View view, DimTarget tg, V3 d, V3 onRun, double tMin, double tMax, FhaDebugLog log,
                                          out double tFace, out List<Reference> variants, out string why)
        {
            tFace = 0.0;
            variants = new List<Reference>();
            why = null;
            Transform tf = null;
            V3 dl = d;
            try
            {
                if (tg.Link != null)
                {
                    tf = tg.Link.GetTotalTransform();
                    XYZ v = tf.Inverse.OfVector(ToXyz(d));
                    dl = new V3(v.X, v.Y, v.Z);
                }
            }
            catch (Exception ex)
            {
                why = "the link's position could not be read (" + ex.Message + ")";
                return false;
            }
            List<PlanarFace> faces = FhaRevit.FacesAcross(tg.El, dl, tf == null ? view : null);
            if (faces.Count == 0)
            {
                why = "it has no flat face square to the run";
                return false;
            }
            V3 lat = new V3(-d.Y, d.X, 0.0);
            double l0 = FhaCore.VDot(onRun, lat);
            double tol = 300.0 / MM;
            // The element was picked on purpose, so a face square to the run is used even when the run's line passes it by (a wall
            // that stops short of the run, say: a dimension reference is the face's whole plane). A face the line passes through
            // is still preferred; among equals, the one the dimension reaches first (nearest to the hangers along the run).
            PlanarFace best = null;
            double bestGap = 0.0, bestMiss = 0.0;
            foreach (PlanarFace f in faces)
            {
                try
                {
                    XYZ o = f.Origin;
                    if (tf != null) o = tf.OfPoint(o);
                    double t = FhaCore.VDot(Pt(o), d);
                    double miss = 0.0;
                    string span = "?";
                    try
                    {
                        double lmin = double.MaxValue, lmax = double.MinValue;
                        foreach (EdgeArray loop in f.EdgeLoops)
                            foreach (Edge e in loop)
                                foreach (XYZ q in e.Tessellate())
                                {
                                    double l = FhaCore.VDot(Pt(tf != null ? tf.OfPoint(q) : q), lat);
                                    lmin = Math.Min(lmin, l);
                                    lmax = Math.Max(lmax, l);
                                }
                        if (lmin <= lmax)
                        {
                            miss = l0 < lmin - tol ? lmin - l0 : (l0 > lmax + tol ? l0 - lmax : 0.0);
                            span = Fmm(lmin - l0) + " to " + Fmm(lmax - l0);
                        }
                    }
                    catch (Exception) { }
                    double gap = t > tMax ? t - tMax : (t < tMin ? tMin - t : 0.0);
                    log.Add("   " + tg.Label() + ": face " + Fmm(t - tMin) + " mm along the run from the first hanger, " + span + " mm across it"
                            + (miss > 0.0 ? " (the run passes it by " + Fmm(miss) + " mm)" : ""));
                    bool better = best == null
                                  || (miss <= 0.0 && bestMiss > 0.0)
                                  || ((miss > 0.0) == (bestMiss > 0.0) && gap < bestGap - 1e-9);
                    if (better)
                    {
                        best = f;
                        bestGap = gap;
                        bestMiss = miss;
                        tFace = t;
                    }
                }
                catch (Exception ex)
                {
                    log.Add("   " + tg.Label() + ": a face could not be read (" + ex.Message + ")");
                }
            }
            if (best == null)
            {
                why = "none of its " + Inv(faces.Count) + " face(s) square to the run could be read";
                return false;
            }
            if (tf == null)
            {
                variants.Add(best.Reference);
                return true;
            }
            // a face inside a link: the reference CreateLinkReference gives is often refused by NewDimension as it stands; the same
            // reference rebuilt from its stable text with ":0:RVTLINK:" after the link's id is the form Revit takes. Both are tried.
            try
            {
                Reference lr = best.Reference.CreateLinkReference(tg.Link);
                string stable = null;
                try { stable = lr.ConvertToStableRepresentation(doc); }
                catch (Exception ex) { log.Add("   " + tg.Label() + ": the link reference has no stable text (" + ex.Message + ")"); }
                log.Add("   " + tg.Label() + ": link reference as Revit gives it: " + (stable ?? "?"));
                var texts = new List<string>();
                if (stable != null)
                {
                    if (stable.IndexOf(":0:RVTLINK", StringComparison.Ordinal) < 0 && stable.IndexOf(":RVTLINK", StringComparison.Ordinal) >= 0)
                        texts.Add(stable.Replace(":RVTLINK", ":0:RVTLINK"));
                    string[] p = stable.Split(':');
                    if (p.Length >= 5) texts.Add(p[0] + ":0:RVTLINK:" + p[2] + ":" + p[3] + ":" + p[4]);
                }
                foreach (string s in texts.Distinct())
                {
                    try
                    {
                        Reference fixedRef = Reference.ParseFromStableRepresentation(doc, s);
                        if (fixedRef != null) variants.Add(fixedRef);
                    }
                    catch (Exception ex)
                    {
                        log.Add("   " + tg.Label() + ": " + s + " is not a reference Revit reads (" + ex.Message + ")");
                    }
                }
                variants.Add(lr);
            }
            catch (Exception ex)
            {
                why = "no reference to its face through the link (" + ex.Message + ")";
                return false;
            }
            return true;
        }

        /// <summary>Would Revit make a dimension between these two references in this view? Made, checked and rolled back.</summary>
        private static bool DimProbe(Document doc, View view, Line line, Reference a, Reference b, out string err)
        {
            err = null;
            SubTransaction st = new SubTransaction(doc);
            try
            {
                st.Start();
                ReferenceArray arr = new ReferenceArray();
                arr.Append(a);
                arr.Append(b);
                Dimension dm = doc.Create.NewDimension(view, line, arr);
                doc.Regenerate();
                bool ok = dm != null && dm.IsValidObject && dm.References != null && dm.References.Size == 2;
                if (!ok) err = "the dimension did not keep both references";
                return ok;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                return false;
            }
            finally
            {
                try { if (st.HasStarted() && !st.HasEnded()) st.RollBack(); }
                catch (Exception) { }
            }
        }

        /// <summary>The direction of the duct run at a hanger: square to its width axis (null when unreadable).</summary>
        public static V3? RunDirection(Element inst, FamConfig cfg)
        {
            try
            {
                FamilyInstance fi = (FamilyInstance)inst;
                XYZ v = cfg.Get("axis", "X") == "X" ? fi.FacingOrientation : fi.HandOrientation;
                return new V3(v.X, v.Y, 0.0);
            }
            catch (Exception) { return null; }
        }

        /// <summary>Dimension placer: floor plans only. Isolates the hangers (keeping
        /// dimensions visible), lets the user box-select or click hangers, then puts a
        /// centre-to-centre chained dimension along each straight line of hangers,
        /// offset by the chosen distance, and restores the view.</summary>
        public static JobResult JobDims(UIDocument uidoc, FhaSettings settings, FhaDebugLog log)
        {
            Document doc = uidoc.Document;
            View view = uidoc.ActiveView;
            JobResult res = FhaRevit.NewResult("Dimension placer");
            LogContext(uidoc, settings, log, "Dimension placer");
            if (!IsFloorPlan(view))
            {
                res.Lines.Add("Open a floor plan first - the dimension placer only works in floor plans.");
                return res;
            }
            Dictionary<string, FamConfig> fams = FamsOf(settings);
            HfamChoice chosen = ChoiceOf(settings);
            var names = new HashSet<string>(fams.Keys, StringComparer.Ordinal);
            if (chosen != null && !string.IsNullOrEmpty(chosen.Family)) names.Add(chosen.Family);
            List<FamilyInstance> hangers = ViewHangers(doc, view, names);
            var sortedNames = names.ToList();
            sortedNames.Sort(StringComparer.Ordinal);
            log.Add("hangers in view: " + Inv(hangers.Count) + " (families " + ReprList(sortedNames) + ")");
            if (hangers.Count == 0)
            {
                res.Lines.Add("No hanger families are visible in this view.");
                return res;
            }
            var allowed = new HashSet<long>(hangers.Select(h => Eid(h.Id)));
            ResetIsolate(doc, view, log);
            var isoIds = hangers.Select(h => h.Id).ToList();
            isoIds.AddRange(ViewDimensionIds(doc, view));
            // walls, columns and structure stay on screen, to be clicked as the ends of a dimension: this model's own, and every
            // linked model in the view (a link can only be kept as a whole: Revit isolates a link instance, not what is in it)
            List<ElementId> structIds = ViewStructureIds(doc, view);
            List<ElementId> linkIds = ViewLinkIds(doc, view);
            var structAllowed = new HashSet<long>(structIds.Select(i => Eid(i)));
            isoIds.AddRange(structIds);
            isoIds.AddRange(linkIds);
            log.Add("kept in the isolated view: " + Inv(structIds.Count) + " wall / column / structure element(s) of this model, " + Inv(linkIds.Count) + " linked model(s)");
            bool isolated = Isolate(doc, view, isoIds, log);
            try { uidoc.RefreshActiveView(); }
            catch (Exception) { }
            var picked = new List<Element>();
            var targets = new List<DimTarget>();
            try
            {
                try
                {
                    IList<Reference> refs = FhaFinish.PickObjects(uidoc, new HfamFilter(e => allowed.Contains(Eid(e.Id)) || structAllowed.Contains(Eid(e.Id))),
                                                                  "Select hangers to dimension (box or click) and any wall, column or structure of this model to dimension to, then Finish",
                                                                  "Select the hangers", FhaFinish.Detail("Pick at least two hangers to dimension (box or click), and any wall, column or structure of this model the dimension runs to"));
                    foreach (Reference r in refs)
                    {
                        Element e = doc.GetElement(r.ElementId);
                        if (e == null) continue;
                        if (allowed.Contains(Eid(e.Id))) picked.Add(e);
                        else targets.Add(new DimTarget { El = e, Link = null });
                    }
                }
                catch (Exception)
                {
                    picked = new List<Element>();
                }
                if (picked.Count >= 2 && linkIds.Count > 0)
                    targets.AddRange(PickLinkedDimTargets(uidoc, log));
                log.Add("picked " + Inv(picked.Count) + " hangers" + (isolated ? "" : " (view could not be isolated)")
                        + (targets.Count > 0 ? " and " + Inv(targets.Count) + " wall / structure element(s): " + string.Join(", ", targets.Select(tg => tg.Label())) : ""));
                if (picked.Count < 2)
                {
                    res.Lines.Add("Pick at least two hangers.");
                    return res;
                }
                var items = new List<RunHanger>();
                FamConfig cfgDefault = (chosen != null ? chosen.Cfg : null) ?? new FamConfig();
                var byKey = new List<KeyValuePair<long, Element>>();
                for (int i = 0; i < picked.Count; i++)
                {
                    Element h = picked[i];
                    FamConfig cfg;
                    if (!fams.TryGetValue(ElName(((FamilyInstance)h).Symbol.Family), out cfg)) cfg = cfgDefault;
                    V3? p = InstancePoint(h);
                    V3? d = RunDirection(h, cfg);
                    if (p == null || d == null)
                    {
                        log.Add("hanger " + Inv(Eid(h.Id)) + ": no location / orientation");
                        continue;
                    }
                    items.Add(new RunHanger(i, p.Value, d.Value));
                    byKey.Add(new KeyValuePair<long, Element>(i, h));
                }
                Func<long, Element> byKeyGet = k => byKey.First(x => x.Key == k).Value;
                List<RunGroup> groups = HfamCore.GroupRuns(items, 300.0 / MM);
                var grouped = new HashSet<long>();
                foreach (RunGroup g in groups) foreach (long k in g.Keys) grouped.Add(k);
                List<long> lonely = byKey.Where(x => !grouped.Contains(x.Key)).Select(x => Eid(x.Value.Id)).ToList();
                double offset = FhaCore.AsFloat(settings, "fam_dim_offset", 800.0);
                DimensionType dimType = FhaRevit.FindDimType(doc, SGet(settings, "fam_dim_type", ""));
                Transaction t = FhaRevit.StartTxn(doc, "Hanger dimensions");
                int made = 0;
                try
                {
                    foreach (RunGroup g in groups)
                    {
                        V3 d = g.Dir;
                        List<Element> insts = g.Keys.Select(k => byKeyGet(k)).ToList();
                        List<V3> pts = insts.Select(h => InstancePoint(h).Value).ToList();
                        var refs = new List<KeyValuePair<double, Reference>>();
                        var kinds = new List<string>();
                        for (int n = 0; n < insts.Count; n++)
                        {
                            DimRef dr = DimRefAcross(insts[n], d);
                            kinds.Add(dr.Which);
                            if (dr.Ref != null)
                                refs.Add(new KeyValuePair<double, Reference>(FhaCore.VDot(pts[n], d), dr.Ref));
                        }
                        int nStruct = 0;
                        if (targets.Count > 0 && refs.Count > 0)
                        {
                            // the picked walls / structure: the first face of each the dimension reaches, when the run points at it
                            double zr = pts[0].Z;
                            V3 q0, q1, qn;
                            FhaCore.DimLine(new V3(pts[0].X, pts[0].Y, zr), new V3(pts[pts.Count - 1].X, pts[pts.Count - 1].Y, zr), offset, out q0, out q1, out qn, 0.0);
                            Line probeLine = Line.CreateBound(ToXyz(q0), ToXyz(q1));
                            double tMin = pts.Min(p => FhaCore.VDot(p, d)), tMax = pts.Max(p => FhaCore.VDot(p, d));
                            foreach (DimTarget tg in targets)
                            {
                                double tFace;
                                List<Reference> variants;
                                string why;
                                if (!StructureFace(doc, view, tg, d, pts[0], tMin, tMax, log, out tFace, out variants, out why))
                                {
                                    log.Add("   " + tg.Label() + ": not used on this run - " + why);
                                    continue;
                                }
                                Reference kept = null;
                                string lastErr = null;
                                for (int v = 0; v < variants.Count && kept == null; v++)
                                {
                                    string err;
                                    if (DimProbe(doc, view, probeLine, refs[0].Value, variants[v], out err)) kept = variants[v];
                                    else lastErr = err;
                                    log.Add("   " + tg.Label() + ": face " + Fmm(tFace - tMin) + " mm from the first hanger, reference " + Inv(v + 1) + "/" + Inv(variants.Count)
                                            + " " + (StableOf(doc, variants[v]) ?? "?") + ": " + (kept != null ? "accepted" : "refused - " + err));
                                }
                                if (kept == null)
                                {
                                    tg.Refused = lastErr ?? "refused";
                                    continue;
                                }
                                refs.Add(new KeyValuePair<double, Reference>(tFace, kept));
                                tg.Used = true;
                                nStruct++;
                            }
                        }
                        refs = FhaCore.CollapseRefs(refs, 0.01);
                        log.Add("run along (" + Fm(d.X, 3) + ", " + Fm(d.Y, 3) + "): " + (nStruct > 0 ? Inv(nStruct) + " wall / structure face(s), " : "") + "hangers " + ReprIds(insts.Select(h => Eid(h.Id)))
                                + " | references " + "[" + string.Join(", ", kinds.Select(w => w == null ? "None" : (w == "face" ? ReprStr(w) : "'" + w + "'"))) + "]");   // the centre names are byte str in the Python (no u prefix), 'face' is unicode
                        if (refs.Count < 2)
                        {
                            log.Add("   skipped - fewer than two usable references");
                            continue;
                        }
                        ReferenceArray arr = new ReferenceArray();
                        foreach (var kv in refs) arr.Append(kv.Value);
                        double z = pts[0].Z;
                        V3 p0, p1, nrm;
                        FhaCore.DimLine(new V3(pts[0].X, pts[0].Y, z), new V3(pts[pts.Count - 1].X, pts[pts.Count - 1].Y, z), offset, out p0, out p1, out nrm, 0.0);
                        Line line = Line.CreateBound(ToXyz(p0), ToXyz(p1));
                        try
                        {
                            if (dimType != null)
                                doc.Create.NewDimension(view, line, arr, dimType);
                            else
                                doc.Create.NewDimension(view, line, arr);
                            made++;
                            res.Done += refs.Count;
                            log.Add("   dimension " + Fpt(p0) + " -> " + Fpt(p1) + ", " + Inv(refs.Count) + " references");
                        }
                        catch (Exception ex)
                        {
                            res.Failed++;
                            log.Add("   NewDimension refused: " + ex.Message);
                        }
                    }
                    if (made > 0)
                        FhaRevit.Committed(t);
                    else
                        FhaRevit.Rollback(t);
                }
                catch (Exception ex)
                {
                    log.Add("dimensions: " + ex.Message);
                    FhaRevit.Rollback(t);
                }
                res.Title = "Dimension placer";
                res.Lines.Add(Inv(made) + " chained dimension" + (made == 1 ? "" : "s") + " on " + Inv(groups.Count) + " run" + (groups.Count == 1 ? "" : "s") + ".");
                if (targets.Count > 0)
                {
                    int used = targets.Count(tg => tg.Used);
                    res.Lines.Add(Inv(used) + " of " + Inv(targets.Count) + " picked wall / structure element(s) taken into the dimensions (first face the dimension reaches).");
                    foreach (DimTarget tg in targets.Where(x => !x.Used))
                        res.Lines.Add("Not dimensioned to " + tg.Label() + ": " + (tg.Refused != null
                            ? "Revit refused its face as a dimension reference (" + tg.Refused + ")"
                            : "no flat face square to a picked run and in line with it"));
                }
                if (lonely.Count > 0)
                {
                    res.Skipped += lonely.Count;
                    res.Lines.Add(Inv(lonely.Count) + " hanger(s) not in line with another picked hanger: " + ReprIds(lonely));
                }
                return res;
            }
            finally
            {
                ResetIsolate(doc, view, log);
                try { uidoc.RefreshActiveView(); }
                catch (Exception) { }
            }
        }
    }
}
