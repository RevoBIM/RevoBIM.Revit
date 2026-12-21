using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevoBIM.Tools.HangerAutomation
{
    public static partial class FhaRevit
    {
        // ================================================================== rods
        /// <summary>(settings key, BuiltInCategory name) of the structure categories rods can run up to.</summary>
        public static readonly string[][] StructureKeys =
        {
            new[] { "ext_floors", "OST_Floors" },
            new[] { "ext_framing", "OST_StructuralFraming" },
            new[] { "ext_roofs", "OST_Roofs" },
        };

        /// <summary>A model category offered in the "Rod target categories" window: its name and BuiltInCategory name.</summary>
        public class CategoryChoice
        {
            public string Name;
            public string Bic;
        }

        /// <summary>The extra categories a rod can run up to: the BuiltInCategory names in the ext_extra setting
        /// (comma-separated); a name this Revit version does not know is skipped.</summary>
        public static List<BuiltInCategory> ExtraCategories(IDictionary<string, string> settings)
        {
            var o = new List<BuiltInCategory>();
            foreach (string raw in FhaCore.Get(settings, "ext_extra", "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                BuiltInCategory c;
                if (Enum.TryParse(raw.Trim(), out c) && Enum.IsDefined(typeof(BuiltInCategory), c) && !o.Contains(c)) o.Add(c);
            }
            return o;
        }

        /// <summary>Every model category the project has (by name), for the "Rod target categories" window. Run it as a quiet job.</summary>
        public static List<CategoryChoice> ModelCategories(Document doc)
        {
            var o = new List<CategoryChoice>();
            try
            {
                foreach (Category c in doc.Settings.Categories)
                {
                    try
                    {
                        if (c.CategoryType != CategoryType.Model || c.Parent != null) continue;
                        BuiltInCategory b = (BuiltInCategory)EidValue(c.Id);
                        if (!Enum.IsDefined(typeof(BuiltInCategory), b)) continue;
                        o.Add(new CategoryChoice { Name = c.Name, Bic = b.ToString() });
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            o.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return o;
        }

        /// <summary>Ray casts up to structure through a temporary, clean 3D view.
        ///
        /// A view the user owns may hide floors or have a section box, and a
        /// ReferenceIntersector only sees what its view shows, so a fresh isometric
        /// view is made inside the run's transaction group and deleted at the end.</summary>
        public class Soffit
        {
            public Document Doc;
            public FhaDebugLog Log;
            public View3D View;
            public ReferenceIntersector Ri;
            public bool Temp;
            public string Reason = "";

            public Soffit(Document doc, FhaSettings settings, FhaDebugLog log)
            {
                Doc = doc;
                Log = log;
                View = null;
                Ri = null;
                Temp = false;
                Reason = "";
                var cats = new List<BuiltInCategory>();
                foreach (string[] kn in StructureKeys)
                {
                    if (FhaCore.AsBool(settings, kn[0])) cats.Add(Bic(kn[1]));
                }
                foreach (BuiltInCategory extra in ExtraCategories(settings))
                {
                    if (!cats.Contains(extra)) cats.Add(extra);
                }
                if (cats.Count == 0)
                {
                    Reason = "no structure category ticked";
                    return;
                }
                Cats = cats;
                direct = FhaCore.Get(settings, "ray_direct", "1") != "0";
                // one clean 3D view kept in the model and reused job after job: making a fresh view each time made Revit
                // prepare it again for the first ray (seconds in a big model)
                View = KeptRayView(doc);
                if (View != null)
                {
                    try
                    {
                        if (View.ViewTemplateId != ElementId.InvalidElementId || View.IsSectionBoxActive)
                        {
                            Transaction tc = StartTxn(doc, "Clean the rod ray view");
                            try
                            {
                                View.ViewTemplateId = ElementId.InvalidElementId;
                                View.IsSectionBoxActive = false;
                                Committed(tc);
                            }
                            catch (Exception) { Rollback(tc); }
                        }
                    }
                    catch (Exception) { }
                    log.Add("rod rays: reusing the 3D view \"" + RayViewName + "\"");
                }
                Transaction t = View != null ? null : StartTxn(doc, "Rod ray 3D view");
                if (t != null)
                try
                {
                    ViewFamilyType vft = null;
                    foreach (ViewFamilyType v in new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)))
                    {
                        if (v.ViewFamily.ToString() == "ThreeDimensional")
                        {
                            vft = v;
                            break;
                        }
                    }
                    View = View3D.CreateIsometric(doc, vft.Id);
                    try { View.ViewTemplateId = ElementId.InvalidElementId; }
                    catch (Exception) { }
                    try { View.IsSectionBoxActive = false; }
                    catch (Exception) { }
                    try { View.Name = RayViewName; }
                    catch (Exception) { }
                    if (Committed(t))
                        log.Add("rod rays: made the 3D view \"" + RayViewName + "\" (kept for the next jobs)");
                    else
                        View = null;
                }
                catch (Exception ex)
                {
                    Rollback(t);
                    View = null;
                    log.Add("temporary 3D view: " + ex.Message);
                }
                if (View == null)
                {
                    foreach (View3D v in new FilteredElementCollector(doc).OfClass(typeof(View3D)))
                    {
                        if (!v.IsTemplate)
                        {
                            View = v;
                            log.Add("using existing 3D view " + ElName(v));
                            break;
                        }
                    }
                }
                if (View == null)
                {
                    Reason = "no 3D view to cast from";
                    return;
                }
                Ri = new ReferenceIntersector(new ElementMulticategoryFilter(cats), FindReferenceTarget.Face, View);
                try { Ri.FindReferencesInRevitLinks = true; }
                catch (Exception) { }
            }

            public bool Ok() { return Ri != null; }

            public const string RayViewName = "Hanger Automation - rod rays";

            private static View3D KeptRayView(Document doc)
            {
                try
                {
                    foreach (View3D v in new FilteredElementCollector(doc).OfClass(typeof(View3D)))
                        if (!v.IsTemplate && v.Name == RayViewName) return v;
                }
                catch (Exception) { }
                return null;
            }

            private bool firstRay = true;

            /// <summary>Elements a ray never stops at, whatever the caller passes (e.g. everything a job placed / is swapping out).</summary>
            public HashSet<long> IgnoreIds = new HashSet<long>();

            /// <summary>Further elements a ray never stops at (hangers: MEP Ancillary Framing and Fabrication Hangers can be rod
            /// target categories). Default: fabrication hangers.</summary>
            public Func<Element, bool> IgnoreElement = e => e is FabricationPart && IsHanger(e);

            /// <summary>True when a ray hit is on an element to ignore. Hits in a link are never ignored (an id there is not ours).</summary>
            private bool IsIgnored(Reference r, ICollection<long> exclude)
            {
                try
                {
                    if (EidValue(r.LinkedElementId) > 0) return false;
                    long id = EidValue(r.ElementId);
                    if (exclude != null && exclude.Contains(id)) return true;
                    if (IgnoreIds.Contains(id)) return true;
                    if (IgnoreElement != null)
                    {
                        Element e = Doc.GetElement(r.ElementId);
                        if (e != null && IgnoreElement(e)) return true;
                    }
                }
                catch (Exception) { }
                return false;
            }

            /// <summary>Z of the first structure face above (x, y, z), or null. Nothing excluded: the nearest hit (FindNearest).
            /// Otherwise, when the nearest hit is on an ignored element (the hanger itself, hangers of the same run ...), every hit is
            /// taken nearest first and the first one not ignored is used.</summary>
            public double? Above(double x, double y, double z, ICollection<long> exclude = null)
            {
                if (direct)
                {
                    var swd = System.Diagnostics.Stopwatch.StartNew();
                    bool sure = false;
                    int cand = 0;
                    double? top = null;
                    try
                    {
                        top = AboveDirect(new XYZ(x, y, z), exclude, out sure, out cand);
                    }
                    catch (Exception ex)
                    {
                        sure = false;
                        Log.Add("   rod rays: reading the geometry above failed (" + ex.Message + ")");
                    }
                    if (!directSaid)
                    {
                        directSaid = true;
                        Log.Add("   rod rays: first look straight at the geometry above: " + Inv(cand) + " element(s) over the point, "
                                + Inv(Links().Count) + " loaded link(s), " + Inv(swd.ElapsedMilliseconds) + " ms"
                                + (sure ? "" : " - not conclusive"));
                    }
                    if (sure) return top;
                    Log.Add("   rod rays: an element above gave no geometry to read - casting the view ray instead");
                }
                try
                {
                    XYZ origin = new XYZ(x, y, z);
                    ReferenceWithContext hit;
                    if (firstRay)   // the first ray of a job pays for Revit preparing the view: timed on its own
                    {
                        firstRay = false;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        hit = Ri.FindNearest(origin, XYZ.BasisZ);
                        Log.Add("   rod rays: first ray " + Inv(sw.ElapsedMilliseconds) + " ms");
                    }
                    else hit = Ri.FindNearest(origin, XYZ.BasisZ);
                    if (hit == null) return null;
                    if (!IsIgnored(hit.GetReference(), exclude)) return hit.GetReference().GlobalPoint.Z;
                    int skipped = 0;
                    var ids = new List<string>();
                    foreach (ReferenceWithContext h in Ri.Find(origin, XYZ.BasisZ).OrderBy(w => w.Proximity))
                    {
                        Reference r = h.GetReference();
                        if (IsIgnored(r, exclude))
                        {
                            skipped++;
                            string sid = Inv(EidValue(r.ElementId));
                            if (!ids.Contains(sid) && ids.Count < 6) ids.Add(sid);
                            continue;
                        }
                        Log.Add("   ray: ignored " + Inv(skipped) + " face(s) of the hanger / other hangers (elements " + string.Join(", ", ids)
                                + "), stopped at element " + Inv(EidValue(r.ElementId)) + (EidValue(r.LinkedElementId) > 0 ? " in a link" : ""));
                        return r.GlobalPoint.Z;
                    }
                    Log.Add("   ray: only the hanger / other hangers above (" + Inv(skipped) + " faces) - no structure hit");
                }
                catch (Exception ex)
                {
                    Log.Add("ray: " + ex.Message);
                }
                return null;
            }

            // ------------------------------------------------------------ the direct look (no view)
            // A ReferenceIntersector makes Revit prepare its whole 3D view again after every change to the model, and a job changes
            // the model before every ray (the hanger just placed): seconds per hanger in a big model. The same answer is read
            // straight from the geometry instead: the elements of the target categories whose bounding box is over the point (a
            // quick filter, in this model and in every loaded link), and where a vertical line first crosses one of their faces.
            // The view ray stays as the fallback for an element that gives no geometry to read. Setting ray_direct=0 turns this off.

            /// <summary>The structure categories a rod can run up to.</summary>
            public List<BuiltInCategory> Cats;
            private bool direct;
            private bool directSaid;

            /// <summary>How far up a rod looks, feet.</summary>
            private const double Reach = 500.0;

            private sealed class LinkSrc
            {
                public Document Doc;
                public Transform T, Inv;
            }

            private List<LinkSrc> links;

            /// <summary>Every loaded link, links inside links included, with the transform into this model. Read once per job.</summary>
            private List<LinkSrc> Links()
            {
                if (links != null) return links;
                links = new List<LinkSrc>();
                try { AddLinks(Doc, Transform.Identity, 0); }
                catch (Exception ex) { Log.Add("   rod rays: links not read (" + ex.Message + ")"); }
                return links;
            }

            private void AddLinks(Document d, Transform parent, int depth)
            {
                if (depth > 3) return;
                foreach (Element e in new FilteredElementCollector(d).OfClass(typeof(RevitLinkInstance)))
                {
                    try
                    {
                        var li = (RevitLinkInstance)e;
                        Document ld = li.GetLinkDocument();
                        if (ld == null) continue;   // not loaded
                        Transform t = parent.Multiply(li.GetTotalTransform());
                        links.Add(new LinkSrc { Doc = ld, T = t, Inv = t.Inverse });
                        AddLinks(ld, t, depth + 1);
                    }
                    catch (Exception) { }
                }
            }

            private bool IsIgnoredElement(Element e, ICollection<long> exclude)
            {
                try
                {
                    long id = EidValue(e.Id);
                    if (exclude != null && exclude.Contains(id)) return true;
                    if (IgnoreIds.Contains(id)) return true;
                    if (IgnoreElement != null && IgnoreElement(e)) return true;
                }
                catch (Exception) { }
                return false;
            }

            /// <summary>Z of the first face of a target element straight above the point, read from the geometry; null when nothing is
            /// above. <paramref name="sure"/> is false when an element over the point gave no faces at all: the answer may then be
            /// missing that element, and the caller casts the view ray.</summary>
            private double? AboveDirect(XYZ origin, ICollection<long> exclude, out bool sure, out int cand)
            {
                sure = true;
                cand = 0;
                var zs = new List<double>();
                var filter = new ElementMulticategoryFilter(Cats);
                ScanDoc(Doc, null, origin, exclude, filter, zs, ref cand, ref sure);
                foreach (LinkSrc l in Links())
                    ScanDoc(l.Doc, l, origin, exclude, filter, zs, ref cand, ref sure);
                return NearestZ(zs, origin.Z, true);
            }

            private void ScanDoc(Document d, LinkSrc link, XYZ origin, ICollection<long> exclude, ElementFilter filter,
                                 List<double> zs, ref int cand, ref bool sure)
            {
                XYZ a = origin, b = new XYZ(origin.X, origin.Y, origin.Z + Reach);
                if (link != null)
                {
                    a = link.Inv.OfPoint(a);
                    b = link.Inv.OfPoint(b);
                }
                const double pad = 0.02;
                var outline = new Outline(new XYZ(Math.Min(a.X, b.X) - pad, Math.Min(a.Y, b.Y) - pad, Math.Min(a.Z, b.Z) - pad),
                                          new XYZ(Math.Max(a.X, b.X) + pad, Math.Max(a.Y, b.Y) + pad, Math.Max(a.Z, b.Z) + pad));
                Line ray = Line.CreateBound(a, b);
                var opt = new Options { DetailLevel = ViewDetailLevel.Fine, ComputeReferences = false, IncludeNonVisibleObjects = false };
                FilteredElementCollector col = new FilteredElementCollector(d).WherePasses(filter)
                    .WherePasses(new BoundingBoxIntersectsFilter(outline)).WhereElementIsNotElementType();
                foreach (Element e in col)
                {
                    if (link == null && IsIgnoredElement(e, exclude)) continue;   // a hit in a link is never ignored (an id there is not ours)
                    try
                    {
                        DesignOption dop = e.DesignOption;
                        if (dop != null && !dop.IsPrimary) continue;   // not shown, so the view ray never saw it either
                    }
                    catch (Exception) { }
                    cand++;
                    int shapes = 0;
                    try
                    {
                        GeometryElement geo = e.get_Geometry(opt);
                        if (geo != null) WalkHits(geo, ray, a, b, link == null ? null : link.T, zs, ref shapes, 0);
                    }
                    catch (Exception) { shapes = 0; }
                    if (shapes == 0) sure = false;
                }
            }

            private static void WalkHits(GeometryElement geo, Line ray, XYZ a, XYZ b, Transform toHost, List<double> zs, ref int shapes, int depth)
            {
                if (depth > 6) return;
                foreach (GeometryObject g in geo)
                {
                    Solid s = g as Solid;
                    if (s != null)
                    {
                        if (s.Faces.Size == 0) continue;
                        shapes++;
                        foreach (Face f in s.Faces)
                        {
                            try
                            {
                                IntersectionResultArray ira;
                                if (f.Intersect(ray, out ira) != SetComparisonResult.Overlap || ira == null) continue;
                                foreach (IntersectionResult ir in ira) TakeHit(ir.XYZPoint, toHost, zs);
                            }
                            catch (Exception) { }
                        }
                        continue;
                    }
                    Mesh m = g as Mesh;
                    if (m != null)
                    {
                        if (m.NumTriangles == 0) continue;
                        shapes++;
                        MeshHits(m, a, b, toHost, zs);
                        continue;
                    }
                    GeometryInstance gi = g as GeometryInstance;
                    if (gi != null)
                    {
                        GeometryElement inner = gi.GetInstanceGeometry();
                        if (inner != null) WalkHits(inner, ray, a, b, toHost, zs, ref shapes, depth + 1);
                    }
                }
            }

            /// <summary>The crossing nearest to z0: the lowest at or above it (up), or the highest at or below it.</summary>
            private static double? NearestZ(List<double> zs, double z0, bool up)
            {
                double? best = null;
                foreach (double z in zs)
                {
                    if (up ? z < z0 - 1e-6 : z > z0 + 1e-6) continue;
                    if (best == null || (up ? z < best.Value : z > best.Value)) best = z;
                }
                return best;
            }

            /// <summary>Z where a vertical line from <paramref name="origin"/> (a point of this model), going up or down, first crosses
            /// a face of one element, read from its geometry: no view, no ReferenceIntersector. <paramref name="toHost"/> is the link's
            /// transform when the element is in a linked model, else null. Null when the line misses it; <paramref name="sure"/> is
            /// false when the element gave no geometry to read (the caller then casts its view ray).</summary>
            public static double? VerticalHit(Element el, Transform toHost, XYZ origin, bool up, out bool sure)
            {
                sure = false;
                try
                {
                    XYZ a = origin, b = new XYZ(origin.X, origin.Y, origin.Z + (up ? Reach : -Reach));
                    if (toHost != null)
                    {
                        Transform inv = toHost.Inverse;
                        a = inv.OfPoint(a);
                        b = inv.OfPoint(b);
                    }
                    var opt = new Options { DetailLevel = ViewDetailLevel.Fine, ComputeReferences = false, IncludeNonVisibleObjects = false };
                    GeometryElement geo = el.get_Geometry(opt);
                    if (geo == null) return null;
                    var zs = new List<double>();
                    int shapes = 0;
                    WalkHits(geo, Line.CreateBound(a, b), a, b, toHost, zs, ref shapes, 0);
                    sure = shapes > 0;
                    return NearestZ(zs, origin.Z, up);
                }
                catch (Exception)
                {
                    sure = false;
                    return null;
                }
            }

            private static void TakeHit(XYZ p, Transform toHost, List<double> zs)
            {
                if (p == null) return;
                zs.Add(toHost != null ? toHost.OfPoint(p).Z : p.Z);
            }

            /// <summary>Where the segment a-b crosses the triangles of a mesh (Moller-Trumbore).</summary>
            private static void MeshHits(Mesh m, XYZ a, XYZ b, Transform toHost, List<double> zs)
            {
                XYZ dir = b - a;
                for (int i = 0; i < m.NumTriangles; i++)
                {
                    try
                    {
                        MeshTriangle t = m.get_Triangle(i);
                        XYZ v0 = t.get_Vertex(0), e1 = t.get_Vertex(1) - v0, e2 = t.get_Vertex(2) - v0;
                        XYZ h = dir.CrossProduct(e2);
                        double det = e1.DotProduct(h);
                        if (Math.Abs(det) < 1e-12) continue;   // the line runs along the triangle
                        double f = 1.0 / det;
                        XYZ sv = a - v0;
                        double u = f * sv.DotProduct(h);
                        if (u < -1e-9 || u > 1.0 + 1e-9) continue;
                        XYZ qv = sv.CrossProduct(e1);
                        double v = f * dir.DotProduct(qv);
                        if (v < -1e-9 || u + v > 1.0 + 1e-9) continue;
                        double tt = f * e2.DotProduct(qv);   // 0 at a, 1 at b
                        if (tt < 0.0 || tt > 1.0) continue;
                        TakeHit(a + dir.Multiply(tt), toHost, zs);
                    }
                    catch (Exception) { }
                }
            }

            public void Close()
            {
                if (View == null || !Temp) return;   // never delete a view this run did not make
                Transaction t = StartTxn(Doc, "Remove temporary 3D view");
                try
                {
                    Doc.Delete(View.Id);
                    Committed(t);
                }
                catch (Exception)
                {
                    Rollback(t);
                }
            }
        }

        /// <summary>Run every rod of one hanger up to the soffit above it.
        ///
        /// Returns "extended", "already", "attached" or "failed". Caller holds a
        /// transaction. Each rod is read back after a regenerate.</summary>
        public static string ExtendRods(Document doc, FabricationPart hanger, Soffit soffit, FhaDebugLog log, bool allowAttach = true)
        {
            FabricationRodInfo info;
            int n;
            try
            {
                info = hanger.GetRodInfo();
                n = info.RodCount;
            }
            catch (Exception ex)
            {
                log.Add("hanger " + Inv(EidValue(hanger.Id)) + ": no rod info (" + ex.Message + ")");
                return "failed";
            }
            if (n == 0) return "failed";
            double? baseZ = HangerBottomZ(hanger);
            try
            {
                if (info.CanRodsBeHosted) info.CanRodsBeHosted = false;   // SetRodLength refuses an auto-hosted hanger
            }
            catch (Exception) { }
            var targets = new Dictionary<int, KeyValuePair<double, double>>();
            int already = 0;
            for (int i = 0; i < n; i++)
            {
                try
                {
                    XYZ end = info.GetRodEndPosition(i);
                    // cast from under the hanger: a rod already pushed into the slab
                    // would otherwise see the slab's top face as the next soffit
                    double startZ = baseZ != null ? Math.Min(end.Z, baseZ.Value) - 0.05 : end.Z - 1.0;
                    double? hit = soffit.Ok() ? soffit.Above(end.X, end.Y, startZ, new[] { EidValue(hanger.Id) }) : null;
                    if (hit == null) continue;
                    double ext = 0.0;
                    try { ext = info.GetRodStructureExtension(i); }
                    catch (Exception) { }
                    if (FhaCore.RodOk(end.Z, hit.Value, ext, RodTol))
                    {
                        already++;
                        continue;
                    }
                    double target = FhaCore.RodTargetLength(info.GetRodLength(i), end.Z, hit.Value, ext);
                    if (target <= 0)
                    {
                        log.Add("hanger " + Inv(EidValue(hanger.Id)) + " rod " + i.ToString(CultureInfo.InvariantCulture) + ": soffit below rod start");
                        continue;
                    }
                    if (info.SetRodLength(i, target) == false)
                    {
                        log.Add("hanger " + Inv(EidValue(hanger.Id)) + " rod " + i.ToString(CultureInfo.InvariantCulture)
                                + ": SetRodLength refused " + Fmt(target * MM, 0) + " mm");
                        continue;
                    }
                    targets[i] = new KeyValuePair<double, double>(hit.Value, ext);
                }
                catch (Exception ex)
                {
                    log.Add("hanger " + Inv(EidValue(hanger.Id)) + " rod " + i.ToString(CultureInfo.InvariantCulture) + ": " + ex.Message);
                }
            }
            if (targets.Count > 0)
            {
                try { doc.Regenerate(); }
                catch (Exception) { }
                int good = 0;
                foreach (KeyValuePair<int, KeyValuePair<double, double>> kv in targets)
                {
                    try
                    {
                        if (FhaCore.RodOk(info.GetRodEndPosition(kv.Key).Z, kv.Value.Key, kv.Value.Value, RodTol * 5))
                            good++;
                    }
                    catch (Exception) { }
                }
                if (good > 0) return "extended";
            }
            if (already == n) return "already";
            if (allowAttach)
            {
                try
                {
                    info.AttachToStructure();
                    doc.Regenerate();
                    if (info.IsAttachedToStructure) return "attached";
                }
                catch (Exception ex)
                {
                    log.Add("hanger " + Inv(EidValue(hanger.Id)) + ": AttachToStructure " + ex.Message);
                }
            }
            return "failed";
        }
    }
}
