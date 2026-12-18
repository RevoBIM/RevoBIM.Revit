using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.ClashAnalysis
{
    /// <summary>The host or one loaded link instance.</summary>
    public sealed class CaModel
    {
        public string Key, Label;
        public Document Doc;
        public Transform Transform;
        public ElementId LinkId;
        public Dictionary<string, Dictionary<string, int>> Catalog;

        public double[] ToHost(XYZ point)
        {
            XYZ p = Transform == null ? point : Transform.OfPoint(point);
            return new[] { p.X, p.Y, p.Z };
        }
    }

    /// <summary>One element of one side of a test: the element, its model, its names and its box in host coordinates.</summary>
    public sealed class CaItem
    {
        public Element El;
        public CaModel Model;
        public ElementId Id;
        public string Uid, Category, Family, Type;
        public double[] Box;
    }

    /// <summary>What a current-view run is limited to; null for a whole-project run.</summary>
    public sealed class CaScope
    {
        public Document Doc;
        public ElementId ViewId;
        public string ViewName;
        public double[] Limit;
        public ElementId LevelId;
    }

    public sealed class CaRunResult
    {
        public List<CaClash> Clashes = new List<CaClash>();
        public int ACount, BCount, Candidates, Approx;
        public string Scope = "";
        public ElementId ViewLevel;
        public string Started = "", RunAt = "";
    }

    /// <summary>One CLASH- group type and its instances.</summary>
    public sealed class CaGroup
    {
        public ElementId TypeId;
        public string Name;
        public CaCore.GroupName Parsed;
        public List<ElementId> Instances = new List<ElementId>();
        public int MemberCount;
        public string Workset = "";
    }

    public sealed class CaReportRow
    {
        public ElementId Eid;
        public long Id;
        public string Uid = "", FamilyType = "", Comments = "", Level = "", Workset = "";
    }

    public sealed class CaIsolateInfo
    {
        public List<ElementId> Members = new List<ElementId>();
        public List<ElementId> CatIds = new List<ElementId>();
        public long? LevelKey;
        public string LevelName = "", ActiveName = "";
        public ElementId ActiveId;
        public bool ActiveOk;
        public List<CaCore.PlanView> Views = new List<CaCore.PlanView>();
    }

    /// <summary>
    /// Clash Analysis - reading the model (port of ca_revit.py): models, catalogues, clash detection, marker families, worksets,
    /// levels and the CLASH- groups already placed. Read only; every write is in CaJobs.
    /// </summary>
    public static class CaRevit
    {
        public const string HostKey = "HOST";

        /// <summary>Model categories with no solid of their own, or that only ever clash with everything.</summary>
        private static readonly HashSet<string> ExcludedCategories = new HashSet<string>
        {
            "Levels", "Grids", "Rooms", "Spaces", "Areas", "HVAC Zones", "Cameras", "Lines", "Project Information", "Materials", "Views", "Sheets",
            "Scope Boxes", "Reference Planes", "Section Boxes", "Point Clouds", "RVT Links", "Imports in Families", "Model Groups", "Detail Items",
            "Center line", "Center Line", "Analytical Nodes", "Mass", "Shaft Openings", "Electrical Circuits", "Duct Systems", "Piping Systems",
            "Cable Tray Runs", "Conduit Runs", "Wires", "Route Analysis", "MEP Fabrication Containment Runs",
        };

        // ------------------------------------------------------------------ small helpers

        public static string ElemName(Element element)
        {
            if (element == null) return "";
            try { return element.Name ?? ""; } catch (Exception) { return ""; }
        }

        public static string ParamText(Element element, BuiltInParameter bip)
        {
            try
            {
                Parameter p = element.get_Parameter(bip);
                if (p == null) return "";
                return p.AsString() ?? p.AsValueString() ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static string CategoryName(Element element)
        {
            try { return element.Category == null ? "" : element.Category.Name ?? ""; } catch (Exception) { return ""; }
        }

        /// <summary>(family, type) per type id, looked up once per document.</summary>
        private sealed class TypeNames
        {
            private readonly Document doc;
            private readonly Dictionary<long, string[]> cache = new Dictionary<long, string[]>();
            public TypeNames(Document doc) { this.doc = doc; }

            public string[] Of(Element element)
            {
                ElementId tid = null;
                try { tid = element.GetTypeId(); } catch (Exception) { }
                long key = tid == null ? 0 : tid.Value;
                if (cache.TryGetValue(key, out string[] hit)) return hit;
                string fam = "", typ = "";
                Element etype = null;
                if (key > 0)
                {
                    try { etype = doc.GetElement(tid); } catch (Exception) { }
                }
                if (etype != null)
                {
                    try { fam = (etype as ElementType)?.FamilyName ?? ""; } catch (Exception) { }
                    typ = ParamText(etype, BuiltInParameter.SYMBOL_NAME_PARAM);
                    if (typ.Length == 0) typ = ElemName(etype);
                }
                if (fam.Length == 0) fam = CategoryName(element);
                var result = new[] { fam, typ };
                cache[key] = result;
                return result;
            }
        }

        // ------------------------------------------------------------------ models

        public static string CentralPath(Document doc)
        {
            try
            {
                if (!doc.IsWorkshared) return "";
                return ModelPathUtils.ConvertModelPathToUserVisiblePath(doc.GetWorksharingCentralModelPath()) ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static List<CaModel> ListModels(Document doc)
        {
            var models = new List<CaModel> { new CaModel { Key = HostKey, Label = "Host model - " + doc.Title, Doc = doc } };
            var seen = new Dictionary<string, int>();
            IEnumerable<RevitLinkInstance> links;
            try { links = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().ToList(); }
            catch (Exception) { links = new List<RevitLinkInstance>(); }
            foreach (RevitLinkInstance link in links)
            {
                Document ldoc = null;
                try { ldoc = link.GetLinkDocument(); } catch (Exception) { }
                if (ldoc == null) continue;
                string name = ldoc.Title ?? "";
                seen[name] = seen.TryGetValue(name, out int n) ? n + 1 : 1;
                string key = "LINK:" + name, label = "Link - " + name;
                if (seen[name] > 1)
                {
                    key = key + "#" + seen[name];
                    label = label + " (copy " + seen[name] + ")";
                }
                Transform tf = null;
                try { tf = link.GetTotalTransform(); } catch (Exception) { }
                models.Add(new CaModel { Key = key, Label = label, Doc = ldoc, Transform = tf, LinkId = link.Id });
            }
            return models;
        }

        private static bool Listable(Category cat)
        {
            try
            {
                string name = cat.Name ?? "";
                if (ExcludedCategories.Contains(name) || name.StartsWith("Analytical")) return false;
                return CaCore.IsModelCategory(name, cat.Id.Value < 0, cat.Parent != null, cat.CategoryType == CategoryType.Model);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>{category: {family: count}} of the model elements in a document, cached on the model.</summary>
        public static Dictionary<string, Dictionary<string, int>> ScanCatalog(CaModel model, Action<string> log)
        {
            if (model.Catalog != null) return model.Catalog;
            var names = new TypeNames(model.Doc);
            var output = new Dictionary<string, Dictionary<string, int>>();
            FilteredElementCollector col;
            try { col = new FilteredElementCollector(model.Doc).WhereElementIsNotElementType().WhereElementIsViewIndependent(); }
            catch (Exception ex)
            {
                log?.Invoke("scan " + model.Key + ": " + ex.Message);
                model.Catalog = output;
                return output;
            }
            var verdict = new Dictionary<long, bool>();
            foreach (Element el in col)
            {
                try
                {
                    Category cat = el.Category;
                    if (cat == null) continue;
                    long ckey = cat.Id.Value;
                    if (!verdict.TryGetValue(ckey, out bool ok)) verdict[ckey] = ok = Listable(cat);
                    if (!ok || el is ImportInstance || el is CurveElement) continue;
                    string cname = cat.Name ?? "";
                    string fam = names.Of(el)[0];
                    if (!output.TryGetValue(cname, out Dictionary<string, int> slot)) output[cname] = slot = new Dictionary<string, int>();
                    slot[fam] = (slot.TryGetValue(fam, out int n) ? n : 0) + 1;
                }
                catch (Exception)
                {
                }
            }
            model.Catalog = output;
            log?.Invoke("scan " + model.Key + ": " + output.Count + " categories");
            return output;
        }

        private static List<ElementId> CategoryIds(Document doc, IEnumerable<string> names)
        {
            var ids = new List<ElementId>();
            var wanted = new HashSet<string>(names);
            try
            {
                foreach (Category cat in doc.Settings.Categories)
                {
                    try { if (wanted.Contains(cat.Name)) ids.Add(cat.Id); } catch (Exception) { }
                }
            }
            catch (Exception)
            {
            }
            return ids;
        }

        // ------------------------------------------------------------------ gathering one side of a test

        private static double[] HostBox(CaModel model, BoundingBoxXYZ bb)
        {
            var raw = new[] { bb.Min.X, bb.Min.Y, bb.Min.Z, bb.Max.X, bb.Max.Y, bb.Max.Z };
            if (model.Transform == null) return raw;
            Transform tf = model.Transform;
            return CaCore.TransformBox(raw, pt =>
            {
                XYZ p = tf.OfPoint(new XYZ(pt[0], pt[1], pt[2]));
                return new[] { p.X, p.Y, p.Z };
            });
        }

        private const double Big = 1.0e7;

        /// <summary>Axis aligned host box round a BoundingBoxXYZ (its transform applied); flat opens it up and down.</summary>
        private static double[] BoxOf(BoundingBoxXYZ bbox, bool flat)
        {
            Transform tf = bbox.Transform;
            var pts = new List<double[]>();
            foreach (double x in new[] { bbox.Min.X, bbox.Max.X })
                foreach (double y in new[] { bbox.Min.Y, bbox.Max.Y })
                    foreach (double z in new[] { bbox.Min.Z, bbox.Max.Z })
                    {
                        XYZ p = tf.OfPoint(new XYZ(x, y, z));
                        pts.Add(new[] { p.X, p.Y, p.Z });
                    }
            double[] box = CaCore.BoxFromPoints(pts);
            if (flat) box = new[] { box[0], box[1], -Big, box[3], box[4], Big };
            return box;
        }

        /// <summary>Fallback limit for links when Revit cannot filter one by the view: a 3D section box, or a crop box. Null = no limit.</summary>
        private static double[] ViewLimitBox(View view)
        {
            try
            {
                var v3 = view as View3D;
                if (v3 != null) return v3.IsSectionBoxActive ? BoxOf(v3.GetSectionBox(), false) : null;
                if (view.CropBoxActive && view.CropBox != null) return BoxOf(view.CropBox, view is ViewPlan);
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>Null for a whole-project run; for a current-view run the view, its limit box and its level when it is a floor plan.</summary>
        public static CaScope RunScope(UIApplication uiapp, CaTest test)
        {
            if (test.Scope != "view") return null;
            UIDocument uidoc = uiapp.ActiveUIDocument;
            View view = uidoc.ActiveView;
            ElementId levelId = null;
            try
            {
                var plan = view as ViewPlan;
                if (plan != null && plan.GenLevel != null) levelId = plan.GenLevel.Id;
            }
            catch (Exception)
            {
            }
            return new CaScope { Doc = uidoc.Document, ViewId = view.Id, ViewName = view.Name, Limit = ViewLimitBox(view), LevelId = levelId };
        }

        /// <summary>The collector for one model, and a limit box when the view could not filter a link itself.</summary>
        private static FilteredElementCollector Collector(CaModel model, List<ElementId> ids, CaScope scope, Action<string> log, out double[] limit)
        {
            limit = null;
            var filter = new ElementMulticategoryFilter(ids);
            if (scope == null) return new FilteredElementCollector(model.Doc).WherePasses(filter).WhereElementIsNotElementType();
            if (model.LinkId == null) return new FilteredElementCollector(model.Doc, scope.ViewId).WherePasses(filter).WhereElementIsNotElementType();
#if !REVIT2023
            try
            {
                return new FilteredElementCollector(scope.Doc, scope.ViewId, model.LinkId).WherePasses(filter).WhereElementIsNotElementType();
            }
            catch (Exception ex)
            {
                log?.Invoke(model.Label + ": view filter refused (" + ex.Message + ") - using the view box");
            }
#else
            log?.Invoke(model.Label + ": Revit 2023 cannot filter a link by the view - using the view box");
#endif
            limit = scope.Limit;
            return new FilteredElementCollector(model.Doc).WherePasses(filter).WhereElementIsNotElementType();
        }

        /// <summary>Items for one side. scope limits every model to what the current view shows.</summary>
        public static List<CaItem> Gather(List<CaModel> models, IEnumerable<string> modelKeys, IEnumerable<string> keys, Action<string> log, CaScope scope)
        {
            var byKey = models.ToDictionary(m => m.Key);
            var keySet = new HashSet<string>(keys);
            List<string> cats = keySet.Select(k => CaCore.SplitKey(k)[0]).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
            var items = new List<CaItem>();
            foreach (string mk in modelKeys)
            {
                if (!byKey.TryGetValue(mk, out CaModel model))
                {
                    log?.Invoke("model " + mk + " is not loaded - skipped");
                    continue;
                }
                List<ElementId> ids = CategoryIds(model.Doc, cats);
                if (ids.Count == 0) continue;
                var names = new TypeNames(model.Doc);
                FilteredElementCollector col;
                double[] limit;
                try { col = Collector(model, ids, scope, log, out limit); }
                catch (Exception ex)
                {
                    log?.Invoke("gather " + mk + ": " + ex.Message);
                    continue;
                }
                foreach (Element el in col)
                {
                    try
                    {
                        string cname = CategoryName(el);
                        string[] ft = names.Of(el);
                        if (!CaCore.KeyMatches(keySet, cname, ft[0])) continue;
                        BoundingBoxXYZ bb = el.get_BoundingBox(null);
                        if (bb == null) continue;
                        double[] box = HostBox(model, bb);
                        if (limit != null && !CaCore.BoxesOverlap(box, limit)) continue;
                        items.Add(new CaItem { El = el, Model = model, Id = el.Id, Uid = model.Key + ":" + el.Id.Value, Category = cname, Family = ft[0], Type = ft[1], Box = box });
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return items;
        }

        // ------------------------------------------------------------------ geometry

        private static void Walk(IEnumerable<GeometryObject> geo, List<Solid> output, int depth)
        {
            if (geo == null || depth > 4) return;
            foreach (GeometryObject obj in geo)
            {
                try
                {
                    var solid = obj as Solid;
                    if (solid != null)
                    {
                        if (solid.Volume > 1e-9) output.Add(solid);
                        continue;
                    }
                    var instance = obj as GeometryInstance;
                    if (instance != null) Walk(instance.GetInstanceGeometry(), output, depth + 1);
                }
                catch (Exception)
                {
                }
            }
        }

        private static double[] SolidBox(Solid solid)
        {
            try
            {
                BoundingBoxXYZ bb = solid.GetBoundingBox();
                Transform tf = bb.Transform;
                return CaCore.BoxFromPoints(CaCore.BoxCorners(new[] { bb.Min.X, bb.Min.Y, bb.Min.Z, bb.Max.X, bb.Max.Y, bb.Max.Z }).Select(c =>
                {
                    XYZ p = tf.OfPoint(new XYZ(c[0], c[1], c[2]));
                    return new[] { p.X, p.Y, p.Z };
                }));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Solids per element in host coordinates, cached for the run.</summary>
        private sealed class Geometry
        {
            private const int MaxSolids = 60;
            private readonly Options opts;
            private readonly Dictionary<string, List<Tuple<Solid, double[]>>> cache = new Dictionary<string, List<Tuple<Solid, double[]>>>();

            public Geometry()
            {
                opts = new Options();
                try { opts.DetailLevel = ViewDetailLevel.Fine; } catch (Exception) { }
                try
                {
                    opts.IncludeNonVisibleObjects = false;
                    opts.ComputeReferences = false;
                }
                catch (Exception)
                {
                }
            }

            public List<Tuple<Solid, double[]>> Solids(CaItem item)
            {
                if (cache.TryGetValue(item.Uid, out List<Tuple<Solid, double[]>> hit)) return hit;
                var found = new List<Solid>();
                try { Walk(item.El.get_Geometry(opts), found, 0); } catch (Exception) { found.Clear(); }
                Transform tf = item.Model.Transform;
                var output = new List<Tuple<Solid, double[]>>();
                foreach (Solid raw in found.Take(MaxSolids))
                {
                    try
                    {
                        Solid s = tf != null ? SolidUtils.CreateTransformed(raw, tf) : raw;
                        output.Add(Tuple.Create(s, SolidBox(s)));
                    }
                    catch (Exception)
                    {
                    }
                }
                cache[item.Uid] = output;
                return output;
            }
        }

        /// <summary>(point, volume, box, approx) for a real clash, else null.</summary>
        private static Tuple<double[], double, double[], bool> Intersection(Geometry geom, CaItem a, CaItem b, double touchFt, string mode)
        {
            double[] overlap = CaCore.OverlapBox(a.Box, b.Box);
            if (overlap == null) return null;
            if (mode == "box")
            {
                if (CaCore.IsTouching(overlap, touchFt)) return null;
                return Tuple.Create(CaCore.BoxCentre(overlap), 0.0, overlap, true);
            }
            List<Tuple<Solid, double[]>> sa = geom.Solids(a), sb = geom.Solids(b);
            bool failed = sa.Count == 0 || sb.Count == 0;
            var parts = new List<Tuple<double[], double>>();
            var boxes = new List<double[]>();
            double volume = 0.0;
            foreach (Tuple<Solid, double[]> solidA in sa)
            {
                foreach (Tuple<Solid, double[]> solidB in sb)
                {
                    if (solidA.Item2 != null && solidB.Item2 != null && !CaCore.BoxesOverlap(solidA.Item2, solidB.Item2)) continue;
                    Solid res;
                    try { res = BooleanOperationsUtils.ExecuteBooleanOperation(solidA.Item1, solidB.Item1, BooleanOperationsType.Intersect); }
                    catch (Exception)
                    {
                        failed = true;
                        continue;
                    }
                    try
                    {
                        if (res == null || res.Volume <= 1e-9) continue;
                        XYZ c = res.ComputeCentroid();
                        parts.Add(Tuple.Create(new[] { c.X, c.Y, c.Z }, res.Volume));
                        volume += res.Volume;
                        double[] rb = SolidBox(res);
                        if (rb != null) boxes.Add(rb);
                    }
                    catch (Exception)
                    {
                        failed = true;
                    }
                }
            }
            if (parts.Count > 0)
            {
                double[] box = boxes.Count > 0
                    ? CaCore.BoxFromPoints(boxes.Select(bx => new[] { bx[0], bx[1], bx[2] }).Concat(boxes.Select(bx => new[] { bx[3], bx[4], bx[5] })))
                    : overlap;
                if (CaCore.IsTouching(box, touchFt)) return null;
                return Tuple.Create(CaCore.WeightedCentroid(parts), volume, box, false);
            }
            if (failed)
            {
                // Revit could not intersect these solids - fall back to the boxes
                if (CaCore.IsTouching(overlap, touchFt)) return null;
                return Tuple.Create(CaCore.BoxCentre(overlap), 0.0, overlap, true);
            }
            return null;
        }

        /// <summary>Elements a clash with this one should not count: MEP neighbours it is connected to, and nested families.</summary>
        private static HashSet<string> RelatedUids(CaItem item, Dictionary<string, HashSet<string>> cache)
        {
            if (cache.TryGetValue(item.Uid, out HashSet<string> hit)) return hit;
            var output = new HashSet<string>();
            Element el = item.El;
            string mk = item.Model.Key;
            var managers = new List<ConnectorManager>();
            try
            {
                ConnectorManager cm = (el as MEPCurve)?.ConnectorManager;
                if (cm != null) managers.Add(cm);
            }
            catch (Exception)
            {
            }
            try
            {
                ConnectorManager cm = (el as FamilyInstance)?.MEPModel?.ConnectorManager;
                if (cm != null) managers.Add(cm);
            }
            catch (Exception)
            {
            }
            foreach (ConnectorManager cm in managers)
            {
                try
                {
                    foreach (Connector conn in cm.Connectors)
                    {
                        try
                        {
                            if (!conn.IsConnected) continue;
                            foreach (Connector r in conn.AllRefs)
                                if (r.Owner != null) output.Add(mk + ":" + r.Owner.Id.Value);
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                catch (Exception)
                {
                }
            }
            var fi = el as FamilyInstance;
            if (fi != null)
            {
                try { if (fi.SuperComponent != null) output.Add(mk + ":" + fi.SuperComponent.Id.Value); } catch (Exception) { }
                try { foreach (ElementId sid in fi.GetSubComponentIds()) output.Add(mk + ":" + sid.Value); } catch (Exception) { }
            }
            output.Remove(item.Uid);
            cache[item.Uid] = output;
            return output;
        }

        private static CaSide SideInfo(CaItem item)
        {
            return new CaSide
            {
                Uid = item.Uid, ModelKey = item.Model.Key, Model = item.Model.Label, Id = item.Id.Value, Eid = item.Model.Key == HostKey ? item.Id : null,
                Category = item.Category, Family = item.Family, Type = item.Type,
            };
        }

        /// <summary>Run one clash test. scope comes from RunScope (null = whole project).</summary>
        public static CaRunResult RunTest(List<CaModel> models, CaTest test, Action<string> log, CaScope scope)
        {
            List<CaItem> aItems = Gather(models, test.AModels, test.AKeys, log, scope);
            List<CaItem> bItems = Gather(models, test.BModels, test.BKeys, log, scope);
            log?.Invoke("test \"" + test.Name + "\" (" + (scope != null ? scope.ViewName : "whole project") + "): " + aItems.Count + " elements in A, " + bItems.Count + " in B");
            double touchFt = CaCore.MmToFt(Math.Max(0.0, test.TouchMm));
            List<int[]> pairs = CaCore.CandidatePairs(aItems.Select(i => i.Box).ToList(), bItems.Select(i => i.Box).ToList(), 0.0);
            var geom = new Geometry();
            var relCache = new Dictionary<string, HashSet<string>>();
            var seen = new HashSet<string>();
            var result = new CaRunResult { ACount = aItems.Count, BCount = bItems.Count, Candidates = pairs.Count, Scope = scope != null ? scope.ViewName : "", ViewLevel = scope?.LevelId };
            foreach (int[] pair in pairs)
            {
                CaItem a = aItems[pair[0]], b = bItems[pair[1]];
                if (a.Uid == b.Uid) continue;
                if (!seen.Add(CaCore.PairKey(a.Uid, b.Uid))) continue;
                if (test.SkipConnected && (RelatedUids(a, relCache).Contains(b.Uid) || RelatedUids(b, relCache).Contains(a.Uid))) continue;
                Tuple<double[], double, double[], bool> hit;
                try { hit = Intersection(geom, a, b, touchFt, test.Mode); }
                catch (Exception ex)
                {
                    log?.Invoke("pair " + a.Uid + " / " + b.Uid + ": " + ex.Message);
                    continue;
                }
                if (hit == null) continue;
                if (hit.Item4 && test.Mode != "box") result.Approx++;
                result.Clashes.Add(new CaClash { A = SideInfo(a), B = SideInfo(b), Point = hit.Item1, Volume = hit.Item2, Size = CaCore.BoxExtents(hit.Item3), Approx = hit.Item4 });
            }
            log?.Invoke("test \"" + test.Name + "\": " + pairs.Count + " candidate pairs, " + result.Clashes.Count + " clashes (" + result.Approx + " approx)");
            return result;
        }

        // ------------------------------------------------------------------ marker families, worksets, levels

        /// <summary>[(label, symbol)] for families that can be dropped at a point, Generic Models first.</summary>
        public static List<Tuple<string, FamilySymbol>> MarkerSymbols(Document doc)
        {
            var output = new List<Tuple<string, FamilySymbol>>();
            try
            {
                foreach (FamilySymbol sym in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
                {
                    try
                    {
                        Category cat = sym.Category;
                        if (cat == null || cat.CategoryType != CategoryType.Model) continue;
                        FamilyPlacementType placement = sym.Family.FamilyPlacementType;
                        if (placement != FamilyPlacementType.OneLevelBased && placement != FamilyPlacementType.WorkPlaneBased) continue;
                        output.Add(Tuple.Create(cat.Name + " : " + sym.Family.Name + " : " + ElemName(sym), sym));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return output.OrderBy(r => r.Item1.StartsWith("Generic Models") ? 0 : 1).ThenBy(r => r.Item1.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        /// <summary>[(name, WorksetId)] - empty when the model is not workshared.</summary>
        public static List<Tuple<string, WorksetId>> UserWorksets(Document doc)
        {
            var output = new List<Tuple<string, WorksetId>>();
            try
            {
                if (!doc.IsWorkshared) return output;
                foreach (Workset ws in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset)) output.Add(Tuple.Create(ws.Name, ws.Id));
            }
            catch (Exception)
            {
            }
            return output.OrderBy(r => r.Item1.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static string WorksetName(Document doc, Element element)
        {
            try
            {
                if (!doc.IsWorkshared) return "";
                return doc.GetWorksetTable().GetWorkset(element.WorksetId).Name ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static double LevelElevation(Level level)
        {
            try { return level.ProjectElevation; }
            catch (Exception)
            {
                try { return level.Elevation; } catch (Exception) { return 0.0; }
            }
        }

        public static List<Level> Levels(Document doc)
        {
            try { return new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList(); } catch (Exception) { return new List<Level>(); }
        }

        public static string FamilyOf(FamilySymbol symbol)
        {
            try { return symbol.Family.Name ?? ""; } catch (Exception) { return ""; }
        }

        public static bool IsWorkPlaneBased(FamilySymbol symbol)
        {
            try { return symbol.Family.FamilyPlacementType == FamilyPlacementType.WorkPlaneBased; } catch (Exception) { return false; }
        }

        public static ViewSchedule FindSchedule(Document doc, string name)
        {
            try
            {
                return new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>().FirstOrDefault(vs => !vs.IsTemplate && vs.Name == name);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // from the family to its types, then Revit's own instance filter per type: on a large model this reads only the
        // family's instances instead of every family instance (each one's type and family) in the model
        private static IEnumerable<FamilyInstance> InstancesOf(Document doc, string familyName)
        {
            var all = new List<FamilyInstance>();
            try
            {
                foreach (Family family in new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>())
                {
                    if (family.Name != familyName) continue;
                    foreach (ElementId symbolId in family.GetFamilySymbolIds())
                        all.AddRange(new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance))
                            .WherePasses(new FamilyInstanceFilter(doc, symbolId)).Cast<FamilyInstance>());
                }
            }
            catch (Exception)
            {
                return Enumerable.Empty<FamilyInstance>();
            }
            return all;
        }

        /// <summary>Comments of every placed instance of the family (for the column width).</summary>
        public static List<string> FamilyComments(Document doc, string familyName)
        {
            return InstancesOf(doc, familyName).Select(i => ParamText(i, BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)).ToList();
        }

        /// <summary>Bounding-box centre of every placed instance of the family: where clash families already sit.</summary>
        public static List<double[]> FamilyPoints(Document doc, string familyName)
        {
            var output = new List<double[]>();
            foreach (FamilyInstance inst in InstancesOf(doc, familyName))
            {
                try
                {
                    BoundingBoxXYZ bb = inst.get_BoundingBox(null);
                    if (bb != null) output.Add(CaCore.BoxCentre(new[] { bb.Min.X, bb.Min.Y, bb.Min.Z, bb.Max.X, bb.Max.Y, bb.Max.Z }));
                }
                catch (Exception)
                {
                }
            }
            return output;
        }

        /// <summary>The level a floor plan is cut on, or null for any other view.</summary>
        public static long? PlanLevelKey(View view)
        {
            try
            {
                var plan = view as ViewPlan;
                if (plan != null && !plan.IsTemplate && plan.GenLevel != null) return plan.GenLevel.Id.Value;
            }
            catch (Exception)
            {
            }
            return null;
        }

        public static List<CaCore.PlanView> FloorPlans(Document doc)
        {
            var output = new List<CaCore.PlanView>();
            List<ViewPlan> plans;
            try { plans = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().ToList(); } catch (Exception) { return output; }
            foreach (ViewPlan v in plans)
            {
                try
                {
                    if (v.IsTemplate || (v.ViewType != ViewType.FloorPlan && v.ViewType != ViewType.EngineeringPlan)) continue;
                    Level lvl = v.GenLevel;
                    output.Add(new CaCore.PlanView
                    {
                        Id = v.Id, Name = v.Name, Level = lvl != null ? ElemName(lvl) : "", LevelKey = lvl != null ? (long?)lvl.Id.Value : null,
                        Kind = v.ViewType == ViewType.EngineeringPlan ? "Structural" : "Floor plan",
                    });
                }
                catch (Exception)
                {
                }
            }
            return output;
        }

        private static ElementId LevelIdOf(Element el)
        {
            ElementId lid = null;
            try { lid = el.LevelId; } catch (Exception) { }
            if (lid == null || lid.Value < 0)
            {
                foreach (BuiltInParameter bip in new[] { BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM })
                {
                    try
                    {
                        Parameter p = el.get_Parameter(bip);
                        if (p != null && p.AsElementId().Value >= 0) return p.AsElementId();
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return lid != null && lid.Value >= 0 ? lid : null;
        }

        /// <summary>Where the clash spheres of a group can be isolated.</summary>
        public static CaIsolateInfo IsolateInfo(Document doc, View activeView, List<ElementId> memberIds)
        {
            var levelIds = new Dictionary<long, ElementId>();
            var keys = new List<long>();
            var info = new CaIsolateInfo();
            foreach (ElementId mid in memberIds)
            {
                Element el = doc.GetElement(mid);
                if (el == null) continue;
                info.Members.Add(mid);
                ElementId lid = LevelIdOf(el);
                if (lid != null)
                {
                    levelIds[lid.Value] = lid;
                    keys.Add(lid.Value);
                }
                try
                {
                    if (el.Category != null && !info.CatIds.Any(c => c.Value == el.Category.Id.Value)) info.CatIds.Add(el.Category.Id);
                }
                catch (Exception)
                {
                }
            }
            info.LevelKey = CaCore.MostCommon(keys);
            if (info.LevelKey != null && levelIds.TryGetValue(info.LevelKey.Value, out ElementId levelId)) info.LevelName = LevelName(doc, levelId);
            info.ActiveName = activeView.Name;
            info.ActiveId = activeView.Id;
            info.ActiveOk = CaCore.IsolateHere(PlanLevelKey(activeView), info.LevelKey);
            info.Views = FloorPlans(doc);
            return info;
        }

        /// <summary>[(name, ViewId)] every 3D view that is not a template, by name.</summary>
        public static List<Tuple<string, ElementId>> Views3D(Document doc)
        {
            var output = new List<Tuple<string, ElementId>>();
            try
            {
                foreach (View3D v in new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>())
                {
                    try { if (!v.IsTemplate) output.Add(Tuple.Create(v.Name, v.Id)); } catch (Exception) { }
                }
            }
            catch (Exception)
            {
            }
            return output.OrderBy(r => r.Item1.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static string UserName(Document doc)
        {
            try { return doc.Application.Username ?? ""; } catch (Exception) { return ""; }
        }

        public static List<double[]> BoxesOf(Document doc, IEnumerable<ElementId> ids)
        {
            var output = new List<double[]>();
            foreach (ElementId i in ids)
            {
                try
                {
                    BoundingBoxXYZ bb = doc.GetElement(i)?.get_BoundingBox(null);
                    if (bb != null) output.Add(new[] { bb.Min.X, bb.Min.Y, bb.Min.Z, bb.Max.X, bb.Max.Y, bb.Max.Z });
                }
                catch (Exception)
                {
                }
            }
            return output;
        }

        public static string LevelName(Document doc, ElementId levelId)
        {
            try { return ElemName(doc.GetElement(levelId)); } catch (Exception) { return ""; }
        }

        // ------------------------------------------------------------------ CLASH- groups already in the model

        /// <summary>One record per CLASH- group type, newest first.</summary>
        public static List<CaGroup> ClashGroups(Document doc)
        {
            var byType = new Dictionary<long, CaGroup>();
            List<Group> groups;
            try { groups = new FilteredElementCollector(doc).OfClass(typeof(Group)).Cast<Group>().ToList(); } catch (Exception) { return new List<CaGroup>(); }
            foreach (Group grp in groups)
            {
                try
                {
                    GroupType gtype = grp.GroupType;
                    string name = ElemName(gtype);
                    CaCore.GroupName parsed = CaCore.ParseClashGroupName(name);
                    if (parsed == null) continue;
                    long key = gtype.Id.Value;
                    if (!byType.TryGetValue(key, out CaGroup rec))
                        byType[key] = rec = new CaGroup { TypeId = gtype.Id, Name = name, Parsed = parsed, Workset = WorksetName(doc, grp) };
                    rec.Instances.Add(grp.Id);
                    try { rec.MemberCount += grp.GetMemberIds().Count; } catch (Exception) { }
                }
                catch (Exception)
                {
                }
            }
            return byType.Values.OrderByDescending(r => r.Parsed.Sort, StringComparer.Ordinal).ToList();
        }

        public static List<ElementId> GroupMembers(Document doc, CaGroup record)
        {
            var output = new List<ElementId>();
            foreach (ElementId gid in record.Instances)
            {
                try { output.AddRange(((Group)doc.GetElement(gid)).GetMemberIds()); } catch (Exception) { }
            }
            return output;
        }

        /// <summary>Detail rows for every marker in the group's instances.</summary>
        public static List<CaReportRow> GroupReport(Document doc, CaGroup record)
        {
            var names = new TypeNames(doc);
            var rows = new List<CaReportRow>();
            foreach (ElementId mid in GroupMembers(doc, record))
            {
                Element el = doc.GetElement(mid);
                if (el == null) continue;
                string[] ft = names.Of(el);
                string level = "";
                try { level = ElemName(doc.GetElement(el.LevelId)); } catch (Exception) { }
                rows.Add(new CaReportRow
                {
                    Eid = mid, Id = mid.Value, Uid = el.UniqueId ?? "", FamilyType = ft[1].Length > 0 ? ft[0] + " : " + ft[1] : ft[0],
                    Comments = ParamText(el, BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS), Level = level, Workset = WorksetName(doc, el),
                });
            }
            return rows.OrderBy(r => r.Comments.ToLowerInvariant(), StringComparer.Ordinal).ThenBy(r => r.Id).ToList();
        }
    }
}
