using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.TagAll
{
    /// <summary>The host model or one loaded link instance.</summary>
    public sealed class TaSource
    {
        public string Key, Name;
        public Document Doc;
        public RevitLinkInstance Instance;
        public Transform Transform;

        public bool IsLink { get { return Instance != null; } }
        public long LinkValue { get { return Instance != null ? Instance.Id.Value : 0; } }
    }

    /// <summary>One family type of one source, with the elements of it in scope.</summary>
    public sealed class TaTypeNode
    {
        public TaSource Source;
        public string Category, Family, TypeName;
        public ElementId TypeId;
        public readonly List<ElementId> ElementIds = new List<ElementId>();

        public string Key { get { return Source.Key + "|" + TypeId.Value; } }
        public int Count { get { return ElementIds.Count; } }
        public string Display { get { return TaCore.TypeDisplay(Family, TypeName); } }
    }

    public sealed class TaRoomRecord
    {
        public TaSource Source;
        public ElementId RoomId;
        public string Label, LevelName;
        public XYZ Point;
        public double MinZ, MaxZ;

        public TaCore.ElemKey Key { get { return new TaCore.ElemKey(Source.LinkValue, RoomId.Value); } }
    }

    /// <summary>A view placed on a sheet, as expanding the sheet shows it.</summary>
    public sealed class TaPlaced
    {
        public long Key;
        public string Name, FamilyType;
        public bool Taggable;
    }

    /// <summary>One sheet: the views placed on it, and which of those the list it sits in can tag.</summary>
    public sealed class TaSheetRecord
    {
        public ViewSheet Sheet;
        public ElementId SheetId;
        public string Number, Name;
        public List<long> ViewIds;
        public List<TaPlaced> Placed;
        private readonly Dictionary<string, string> groups = new Dictionary<string, string>();

        public long Key { get { return SheetId.Value; } }
        public Element Element { get { return Sheet; } }

        public string GroupValue(string parameterName)
        {
            if (string.IsNullOrEmpty(parameterName)) return "";
            string value;
            if (!groups.TryGetValue(parameterName, out value)) groups[parameterName] = value = TaModel.ParameterText(Sheet, parameterName);
            return value;
        }

        public Dictionary<string, string> Cells(string g1, string g2)
        {
            return new Dictionary<string, string>
            {
                { "number", Number }, { "name", Name }, { "g1", GroupValue(g1) }, { "g2", GroupValue(g2) }, { "views", ViewIds.Count.ToString() },
            };
        }
    }

    public sealed class TaViewRecord
    {
        public View View;
        public ElementId ViewId;
        public string Name, Kind, FamilyType;
        public bool IsPlan;
        private readonly Dictionary<string, string> groups = new Dictionary<string, string>();

        public TaViewRecord(View view)
        {
            View = view;
            ViewId = view.Id;
            Name = TaModel.SafeName(view);
            Kind = view.ViewType.ToString();
            IsPlan = view is ViewPlan;
            FamilyType = TaModel.ViewFamilyType(view);
            if (string.IsNullOrEmpty(FamilyType)) FamilyType = Kind;
        }

        public long Key { get { return ViewId.Value; } }
        public Element Element { get { return View; } }

        public string GroupValue(string parameterName)
        {
            if (string.IsNullOrEmpty(parameterName)) return "";
            string value;
            if (!groups.TryGetValue(parameterName, out value)) groups[parameterName] = value = TaModel.ParameterText(View, parameterName);
            return value;
        }

        public Dictionary<string, string> Cells(string g1, string g2)
        {
            return new Dictionary<string, string> { { "name", Name }, { "type", FamilyType }, { "g1", GroupValue(g1) }, { "g2", GroupValue(g2) } };
        }
    }

    /// <summary>What the tool opened on: the active view, whether it is a sheet and what is on it, and the views picked first.</summary>
    public sealed class TaOpening
    {
        public long ActiveKey;
        public bool ActiveIsSheet;
        public List<long> SheetViews = new List<long>();
        public HashSet<long> SelectedViews = new HashSet<long>();
        public HashSet<long> SelectedSheets = new HashSet<long>();
    }

    /// <summary>A tag family type that suits a category: display, type id, and whether it is a multi-category tag.</summary>
    public sealed class TaTagChoice
    {
        public string Display;
        public ElementId TypeId;
        public bool IsMulti;
    }

    /// <summary>Every read of the model (port of tagall_model.py). Nothing in here writes.</summary>
    public static class TaModel
    {
        // ====================== helpers ======================

        public static string SafeName(Element element)
        {
            if (element == null) return "";
            try
            {
                string text = element.Name;
                if (!string.IsNullOrEmpty(text)) return text;
            }
            catch (Exception)
            {
            }
            try
            {
                Parameter p = element.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_NAME);
                if (p != null) return p.AsString() ?? "";
            }
            catch (Exception)
            {
            }
            return "";
        }

        public static XYZ TransformPoint(Transform transform, XYZ point)
        {
            if (transform == null || point == null) return point;
            try
            {
                return transform.OfPoint(point);
            }
            catch (Exception)
            {
                return point;
            }
        }

        /// <summary>The eight corners of a BoundingBoxXYZ in world coordinates, through the box's own transform.</summary>
        public static List<XYZ> BboxCorners(BoundingBoxXYZ bbox)
        {
            var output = new List<XYZ>();
            if (bbox == null) return output;
            try
            {
                XYZ lo = bbox.Min, hi = bbox.Max;
                Transform t = bbox.Transform;
                foreach (double x in new[] { lo.X, hi.X })
                    foreach (double y in new[] { lo.Y, hi.Y })
                        foreach (double z in new[] { lo.Z, hi.Z })
                        {
                            var point = new XYZ(x, y, z);
                            try
                            {
                                if (t != null) point = t.OfPoint(point);
                            }
                            catch (Exception)
                            {
                            }
                            output.Add(point);
                        }
            }
            catch (Exception)
            {
                return new List<XYZ>();
            }
            return output;
        }

        /// <summary>World box of an element, carried into the host where the element lives in a link.</summary>
        public static bool ElementBounds(Element element, Transform transform, out XYZ lo, out XYZ hi)
        {
            lo = hi = null;
            BoundingBoxXYZ bbox = null;
            try
            {
                bbox = element.get_BoundingBox(null);
            }
            catch (Exception)
            {
            }
            if (bbox == null) return false;
            List<XYZ> corners = BboxCorners(bbox);
            if (transform != null) corners = corners.Select(c => TransformPoint(transform, c)).ToList();
            return TaCore.CornersBounds(corners, out lo, out hi);
        }

        /// <summary>The point a tag is measured from: the location point, the middle of the location curve, else the box centre.</summary>
        public static XYZ ElementPoint(Element element, Transform transform)
        {
            XYZ point = null;
            try
            {
                Location location = element.Location;
                var lp = location as LocationPoint;
                var lc = location as LocationCurve;
                if (lp != null) point = lp.Point;
                else if (lc != null) point = lc.Curve.Evaluate(0.5, true);
            }
            catch (Exception)
            {
                point = null;
            }
            if (point == null)
            {
                XYZ lo, hi;
                if (!ElementBounds(element, null, out lo, out hi)) return null;
                point = (lo + hi) / 2.0;
            }
            return TransformPoint(transform, point);
        }

        /// <summary>ProjectElevation, not Elevation - Elevation is survey based on some projects.</summary>
        public static double? LevelProjectElevation(Level level)
        {
            if (level == null) return null;
            try
            {
                return level.ProjectElevation;
            }
            catch (Exception)
            {
                try
                {
                    return level.Elevation;
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        // ====================== sources ======================

        /// <summary>Host first, then every loaded link instance by its type name; the same link twice is numbered.</summary>
        public static List<TaSource> ListSources(Document doc)
        {
            var sources = new List<TaSource> { new TaSource { Key = TaCore.HostKey, Name = "<Current model>", Doc = doc } };
            var instances = new List<Tuple<string, RevitLinkInstance, Document, Transform>>();
            try
            {
                foreach (RevitLinkInstance instance in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    Document linkDoc = null;
                    try
                    {
                        linkDoc = instance.GetLinkDocument();
                    }
                    catch (Exception)
                    {
                    }
                    if (linkDoc == null) continue;
                    string name = "";
                    try
                    {
                        name = SafeName(doc.GetElement(instance.GetTypeId()));
                    }
                    catch (Exception)
                    {
                    }
                    if (string.IsNullOrEmpty(name)) name = SafeName(instance);
                    if (string.IsNullOrEmpty(name)) name = "Link";
                    name = name.Replace(".rvt", "");
                    Transform transform = null;
                    try
                    {
                        transform = instance.GetTotalTransform();
                    }
                    catch (Exception)
                    {
                    }
                    instances.Add(Tuple.Create(name, instance, linkDoc, transform));
                }
            }
            catch (Exception)
            {
            }
            instances = instances.OrderBy(i => i.Item1, TaCore.Natural).ToList();
            List<string> names = TaCore.UniqueNames(instances.Select(i => i.Item1));
            for (int i = 0; i < instances.Count; i++)
                sources.Add(new TaSource
                {
                    Key = "link:" + instances[i].Item2.Id.Value, Name = names[i], Doc = instances[i].Item3, Instance = instances[i].Item2, Transform = instances[i].Item4,
                });
            return sources;
        }

        // ====================== view bounds ======================

        private static double? PlaneZ(View view, PlanViewRange range, PlanViewPlane plane)
        {
            try
            {
                ElementId levelId = range.GetLevelId(plane);
                if (levelId == null || levelId.Value <= 0) return null;
                double? b = LevelProjectElevation(view.Document.GetElement(levelId) as Level);
                if (b == null) return null;
                return b.Value + range.GetOffset(plane);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// World box of what a view can show, and its cut plane height. Plans: Z from the view range, XY from the crop when active.
        /// Others: the crop box when active, else a 3D view's section box. A null side is unbounded.
        /// </summary>
        public static void ViewBounds(View view, out XYZ lo, out XYZ hi, out double? cutZ)
        {
            lo = hi = null;
            cutZ = null;
            var plan = view as ViewPlan;
            try
            {
                if (view.CropBoxActive) TaCore.CornersBounds(BboxCorners(view.CropBox), out lo, out hi);
            }
            catch (Exception)
            {
                lo = hi = null;
            }
            if (plan != null)
            {
                var zs = new List<double>();
                try
                {
                    PlanViewRange range = plan.GetViewRange();
                    foreach (PlanViewPlane plane in new[] { PlanViewPlane.TopClipPlane, PlanViewPlane.CutPlane, PlanViewPlane.BottomClipPlane, PlanViewPlane.ViewDepthPlane })
                    {
                        double? z = PlaneZ(view, range, plane);
                        if (z == null) continue;
                        zs.Add(z.Value);
                        if (plane == PlanViewPlane.CutPlane) cutZ = z;
                    }
                }
                catch (Exception)
                {
                    zs.Clear();
                }
                if (zs.Count > 0)
                {
                    double minZ = zs.Min(), maxZ = zs.Max();
                    if (lo == null)
                    {
                        lo = new XYZ(-1e9, -1e9, minZ);
                        hi = new XYZ(1e9, 1e9, maxZ);
                    }
                    else
                    {
                        lo = new XYZ(lo.X, lo.Y, minZ);
                        hi = new XYZ(hi.X, hi.Y, maxZ);
                    }
                }
                if (cutZ == null)
                {
                    try
                    {
                        double? b = LevelProjectElevation(plan.GenLevel);
                        if (b != null) cutZ = b.Value + TaCore.MmToFt(1200);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            else if (lo == null)
            {
                try
                {
                    var v3 = view as View3D;
                    if (v3 != null && v3.IsSectionBoxActive) TaCore.CornersBounds(BboxCorners(v3.GetSectionBox()), out lo, out hi);
                }
                catch (Exception)
                {
                }
            }
        }

        public static int ViewScale(View view)
        {
            try
            {
                return Math.Max(1, view.Scale);
            }
            catch (Exception)
            {
                return 1;
            }
        }

        /// <summary>The reference a tag is attached to - the one its leader elbow is set against.</summary>
        public static Reference TaggedReference(IndependentTag tag)
        {
            try
            {
                foreach (Reference r in tag.GetTaggedReferences()) return r;
            }
            catch (Exception)
            {
            }
            return null;
        }

        public static void ViewDirections(View view, out XYZ right, out XYZ up)
        {
            try
            {
                right = view.RightDirection;
                up = view.UpDirection;
            }
            catch (Exception)
            {
                right = XYZ.BasisX;
                up = XYZ.BasisY;
            }
        }

        // ====================== the tree ======================

        private static readonly HashSet<string> ExcludedCategories = new HashSet<string>
        {
            "Rooms", "Spaces", "Areas", "Lines", "Grids", "Levels", "Reference Planes", "Views", "Cameras", "Elevations", "Sections", "Callouts",
            "Sheets", "Scope Boxes", "Project Base Point", "Survey Point", "Internal Origin", "RVT Links", "Model Groups", "Detail Groups",
            "Curtain Wall Grids", "HVAC Zones", "Duct Systems", "Piping Systems", "Electrical Circuits", "Raster Images", "Point Clouds",
            "Coordination Model", "Legend Components", "Matchline", "Analytical Nodes", "Boundary Conditions", "Structural Load Cases",
            "Center Line", "Wire Insulation", "Duct Insulations", "Pipe Insulations", "Duct Linings", "Sketch", "Masking Region", "Filled region",
            "Imports in Families",
        };

        /// <summary>The category name of a model element a tag can go on, or null.</summary>
        public static string TaggableElement(Element element)
        {
            try
            {
                if (element.ViewSpecific) return null;
            }
            catch (Exception)
            {
            }
            Category category;
            try
            {
                category = element.Category;
            }
            catch (Exception)
            {
                return null;
            }
            if (category == null) return null;
            try
            {
                if (category.CategoryType != CategoryType.Model) return null;
            }
            catch (Exception)
            {
                return null;
            }
            string name = category.Name ?? "";
            if (ExcludedCategories.Contains(name)) return null;
            return name;
        }

        private static ElementId TypeIdOf(Element element)
        {
            try
            {
                ElementId id = element.GetTypeId();
                if (id == null || id.Value <= 0) return null;
                return id;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Tuple<string, string> TypeInfo(Document doc, ElementId typeId, string category, Dictionary<long, Tuple<string, string>> cache)
        {
            Tuple<string, string> info;
            if (cache.TryGetValue(typeId.Value, out info)) return info;
            Element elementType = doc.GetElement(typeId);
            string family = "";
            try
            {
                var et = elementType as ElementType;
                if (et != null) family = et.FamilyName ?? "";
            }
            catch (Exception)
            {
            }
            if (family.Length == 0) family = category;
            string typeName = elementType != null ? SafeName(elementType) : "";
            info = Tuple.Create(family, typeName.Length > 0 ? typeName : "(type)");
            cache[typeId.Value] = info;
            return info;
        }

        /// <summary>category / family / type nodes of one source in one view (or the whole source with no view).</summary>
        public static List<TaTypeNode> CollectTypeNodes(TaSource source, View view)
        {
            var nodes = new Dictionary<long, TaTypeNode>();
            var cache = new Dictionary<long, Tuple<string, string>>();
            XYZ lo = null, hi = null;
            double? cut;
            if (view != null) ViewBounds(view, out lo, out hi, out cut);
            IEnumerable<Element> elements;
            bool testBounds = false;
            try
            {
                if (view != null && !source.IsLink) elements = new FilteredElementCollector(source.Doc, view.Id).WhereElementIsNotElementType().ToElements();
                else
                {
                    elements = new FilteredElementCollector(source.Doc).WhereElementIsNotElementType().ToElements();
                    testBounds = view != null && source.IsLink;
                }
            }
            catch (Exception)
            {
                return new List<TaTypeNode>();
            }
            foreach (Element element in elements)
            {
                string category = TaggableElement(element);
                if (string.IsNullOrEmpty(category)) continue;
                ElementId typeId = TypeIdOf(element);
                if (typeId == null) continue;
                if (testBounds && lo != null)
                {
                    XYZ elo, ehi;
                    if (!ElementBounds(element, source.Transform, out elo, out ehi) || !TaCore.BoundsOverlap(elo, ehi, lo, hi)) continue;
                }
                Add(nodes, source, category, typeId, TypeInfo(source.Doc, typeId, category, cache), element.Id);
            }
            return nodes.Values.ToList();
        }

        private static void Add(Dictionary<long, TaTypeNode> nodes, TaSource source, string category, ElementId typeId, Tuple<string, string> info, ElementId elementId)
        {
            TaTypeNode node;
            if (!nodes.TryGetValue(typeId.Value, out node))
            {
                node = new TaTypeNode { Source = source, Category = category, Family = info.Item1, TypeName = info.Item2, TypeId = typeId };
                nodes[typeId.Value] = node;
            }
            node.ElementIds.Add(elementId);
        }

        /// <summary>
        /// Type nodes for one source across several views. The host is read per view; a link's elements are boxed once and tested
        /// against what each view can show.
        /// </summary>
        public static List<TaTypeNode> CollectTypeNodesMany(TaSource source, IList<View> views)
        {
            if (views == null || views.Count == 0) return new List<TaTypeNode>();
            if (!source.IsLink) return MergeNodes(views.Select(v => CollectTypeNodes(source, v)));
            var boxes = new List<XYZ[]>();
            foreach (View v in views)
            {
                XYZ lo, hi;
                double? cut;
                ViewBounds(v, out lo, out hi, out cut);
                boxes.Add(new[] { lo, hi });
            }
            var nodes = new Dictionary<long, TaTypeNode>();
            var cache = new Dictionary<long, Tuple<string, string>>();
            foreach (Element element in new FilteredElementCollector(source.Doc).WhereElementIsNotElementType())
            {
                string category = TaggableElement(element);
                if (string.IsNullOrEmpty(category)) continue;
                ElementId typeId = TypeIdOf(element);
                if (typeId == null) continue;
                XYZ elo, ehi;
                if (!ElementBounds(element, source.Transform, out elo, out ehi)) continue;
                bool shown = false;
                foreach (XYZ[] box in boxes)
                {
                    if (box[0] == null || TaCore.BoundsOverlap(elo, ehi, box[0], box[1]))
                    {
                        shown = true;
                        break;
                    }
                }
                if (!shown) continue;
                Add(nodes, source, category, typeId, TypeInfo(source.Doc, typeId, category, cache), element.Id);
            }
            return nodes.Values.ToList();
        }

        /// <summary>Type nodes for a set of host element ids - the Revit selection.</summary>
        public static List<TaTypeNode> NodesForElements(TaSource source, IEnumerable<ElementId> ids)
        {
            var nodes = new Dictionary<long, TaTypeNode>();
            var cache = new Dictionary<long, Tuple<string, string>>();
            foreach (ElementId id in ids)
            {
                Element element = null;
                try
                {
                    element = source.Doc.GetElement(id);
                }
                catch (Exception)
                {
                }
                if (element == null) continue;
                string category = TaggableElement(element);
                if (string.IsNullOrEmpty(category)) continue;
                ElementId typeId = TypeIdOf(element);
                if (typeId == null) continue;
                Add(nodes, source, category, typeId, TypeInfo(source.Doc, typeId, category, cache), element.Id);
            }
            return nodes.Values.ToList();
        }

        /// <summary>type id value to the host elements a view shows, one collector per view rather than one per row.</summary>
        public static Dictionary<long, List<Element>> HostElementsByType(Document doc, View view, HashSet<long> wanted)
        {
            var found = new Dictionary<long, List<Element>>();
            if (wanted.Count == 0) return found;
            IEnumerable<Element> collector;
            try
            {
                collector = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElements();
            }
            catch (Exception)
            {
                return found;
            }
            foreach (Element element in collector)
            {
                long typeValue;
                try
                {
                    typeValue = element.GetTypeId().Value;
                }
                catch (Exception)
                {
                    continue;
                }
                if (!wanted.Contains(typeValue)) continue;
                List<Element> list;
                if (!found.TryGetValue(typeValue, out list)) found[typeValue] = list = new List<Element>();
                list.Add(element);
            }
            return found;
        }

        /// <summary>The elements of one type node a view can show: host from the per-view lookup, links tested by their box.</summary>
        public static List<Element> ElementsOfNodeInView(TaTypeNode node, XYZ lo, XYZ hi, Dictionary<long, List<Element>> hostLookup)
        {
            TaSource source = node.Source;
            if (!source.IsLink)
            {
                List<Element> list;
                return hostLookup.TryGetValue(node.TypeId.Value, out list) ? new List<Element>(list) : new List<Element>();
            }
            var found = new List<Element>();
            foreach (ElementId id in node.ElementIds)
            {
                Element element = source.Doc.GetElement(id);
                if (element == null) continue;
                if (lo != null)
                {
                    XYZ elo, ehi;
                    if (!ElementBounds(element, source.Transform, out elo, out ehi) || !TaCore.BoundsOverlap(elo, ehi, lo, hi)) continue;
                }
                found.Add(element);
            }
            return found;
        }

        // ====================== tag families ======================

        /// <summary>Every tag family type in the project, by tag category name.</summary>
        public static Dictionary<string, List<KeyValuePair<string, ElementId>>> ListTagSymbols(Document doc)
        {
            var byCategory = new Dictionary<string, List<KeyValuePair<string, ElementId>>>();
            try
            {
                foreach (FamilySymbol symbol in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
                {
                    try
                    {
                        Category category = symbol.Category;
                        if (category == null || category.CategoryType != CategoryType.Annotation) continue;
                        string catName = category.Name ?? "";
                        if (!(catName.EndsWith(" Tags", StringComparison.Ordinal) || catName.EndsWith(" Tag", StringComparison.Ordinal))) continue;
                        string display = TaCore.TypeDisplay(symbol.FamilyName, SafeName(symbol));
                        List<KeyValuePair<string, ElementId>> list;
                        if (!byCategory.TryGetValue(catName, out list)) byCategory[catName] = list = new List<KeyValuePair<string, ElementId>>();
                        list.Add(new KeyValuePair<string, ElementId>(display, symbol.Id));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            foreach (string key in byCategory.Keys.ToList()) byCategory[key] = byCategory[key].OrderBy(i => i.Key, TaCore.Natural).ToList();
            return byCategory;
        }

        /// <summary>The tags that suit a model category: its own tags first, multi-category tags after.</summary>
        public static List<TaTagChoice> TagsForCategory(Dictionary<string, List<KeyValuePair<string, ElementId>>> symbols, string categoryName)
        {
            var specific = new List<TaTagChoice>();
            var multi = new List<TaTagChoice>();
            foreach (KeyValuePair<string, List<KeyValuePair<string, ElementId>>> entry in symbols)
            {
                if (!TaCore.TagCategoryMatches(categoryName, entry.Key)) continue;
                bool isMulti = TaCore.UniversalTagCategories.Contains(entry.Key);
                foreach (KeyValuePair<string, ElementId> item in entry.Value)
                    (isMulti ? multi : specific).Add(new TaTagChoice { Display = item.Key, TypeId = item.Value, IsMulti = isMulti });
            }
            return specific.OrderBy(c => c.Display, TaCore.Natural).Concat(multi.OrderBy(c => c.Display, TaCore.Natural)).ToList();
        }

        public static List<KeyValuePair<string, ElementId>> ListRoomTagTypes(Document doc)
        {
            var output = new List<KeyValuePair<string, ElementId>>();
            try
            {
                foreach (Element symbol in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_RoomTags).WhereElementIsElementType())
                {
                    string family = "";
                    try
                    {
                        var et = symbol as ElementType;
                        if (et != null) family = et.FamilyName ?? "";
                    }
                    catch (Exception)
                    {
                    }
                    output.Add(new KeyValuePair<string, ElementId>(TaCore.TypeDisplay(family, SafeName(symbol)), symbol.Id));
                }
            }
            catch (Exception)
            {
            }
            return output.OrderBy(i => i.Key, TaCore.Natural).ToList();
        }

        // ====================== views ======================

        public static readonly ViewType[] FamilyViewTypes =
        {
            ViewType.FloorPlan, ViewType.CeilingPlan, ViewType.Elevation, ViewType.Section, ViewType.Detail, ViewType.ThreeD,
            ViewType.EngineeringPlan, ViewType.AreaPlan, ViewType.Walkthrough,
        };

        public static readonly ViewType[] RoomViewTypes = { ViewType.FloorPlan, ViewType.CeilingPlan, ViewType.AreaPlan, ViewType.EngineeringPlan };

        /// <summary>Every sheet in number order with the views on it; with includeEmpty off, a sheet carrying none of records is left out.</summary>
        public static List<TaSheetRecord> ListSheets(Document doc, IList<TaViewRecord> records, bool includeEmpty, out int skipped)
        {
            var wanted = new Dictionary<long, TaViewRecord>();
            foreach (TaViewRecord r in records) wanted[r.Key] = r;
            var output = new List<TaSheetRecord>();
            skipped = 0;
            IEnumerable<ViewSheet> sheets;
            try
            {
                sheets = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().ToList();
            }
            catch (Exception)
            {
                return output;
            }
            foreach (ViewSheet sheet in sheets)
            {
                try
                {
                    if (sheet.IsTemplate) continue;
                }
                catch (Exception)
                {
                }
                var taggable = new List<long>();
                var placed = new List<TaPlaced>();
                foreach (long value in PlacedViewKeys(sheet))
                {
                    TaViewRecord record;
                    if (wanted.TryGetValue(value, out record))
                    {
                        taggable.Add(value);
                        placed.Add(new TaPlaced { Key = value, Name = record.Name, FamilyType = record.FamilyType, Taggable = true });
                        continue;
                    }
                    View view = null;
                    try
                    {
                        view = doc.GetElement(RevitCompat.Id(value)) as View;
                    }
                    catch (Exception)
                    {
                    }
                    if (view != null)
                    {
                        string ft = ViewFamilyType(view);
                        placed.Add(new TaPlaced { Key = value, Name = SafeName(view), FamilyType = string.IsNullOrEmpty(ft) ? view.ViewType.ToString() : ft, Taggable = false });
                    }
                }
                if (taggable.Count == 0 && !includeEmpty)
                {
                    skipped++;
                    continue;
                }
                string number = "";
                try
                {
                    number = sheet.SheetNumber ?? "";
                }
                catch (Exception)
                {
                }
                output.Add(new TaSheetRecord
                {
                    Sheet = sheet, SheetId = sheet.Id, Number = number.Length > 0 ? number : "?", Name = SafeName(sheet), ViewIds = taggable, Placed = placed,
                });
            }
            return output.OrderBy(r => r.Number, TaCore.Natural).ToList();
        }

        /// <summary>'Floor Plan : MEP Floor Plan' - the view's family and type, as the Properties palette reads it.</summary>
        public static string ViewFamilyType(View view)
        {
            Element viewType = null;
            try
            {
                viewType = view.Document.GetElement(view.GetTypeId());
            }
            catch (Exception)
            {
            }
            if (viewType == null) return "";
            string family = "";
            try
            {
                var et = viewType as ElementType;
                if (et != null) family = et.FamilyName ?? "";
            }
            catch (Exception)
            {
            }
            return TaCore.TypeDisplay(family, SafeName(viewType));
        }

        /// <summary>A parameter's value as the Properties palette shows it, or blank.</summary>
        public static string ParameterText(Element element, string name)
        {
            Parameter parameter = null;
            try
            {
                parameter = element.LookupParameter(name);
            }
            catch (Exception)
            {
            }
            if (parameter == null) return "";
            try
            {
                if (!parameter.HasValue) return "";
            }
            catch (Exception)
            {
            }
            try
            {
                string s = parameter.AsString();
                if (!string.IsNullOrEmpty(s)) return s;
            }
            catch (Exception)
            {
            }
            try
            {
                string s = parameter.AsValueString();
                if (!string.IsNullOrEmpty(s)) return s;
            }
            catch (Exception)
            {
            }
            try
            {
                if (parameter.StorageType == StorageType.ElementId)
                {
                    ElementId value = parameter.AsElementId();
                    if (value != null && value.Value > 0) return SafeName(element.Document.GetElement(value));
                }
            }
            catch (Exception)
            {
            }
            return "";
        }

        public static readonly string[] GroupDefaults =
        {
            "BGL_View Discipline", "BGL_View Type", "BGL_View Series", "View Group", "Sub-Discipline", "Discipline", "Associated Level",
        };

        public static readonly string[] SheetGroupDefaults =
        {
            "BGL_Sheet Discipline", "BGL_Sheet Series", "BGL_Sheet Stage", "BGL Sheet Stage", "BGL_WIP_Tag", "Sheet Issue Date", "Designed By",
        };

        /// <summary>The parameter names the elements carry, read off a sample, for the two group dropdowns.</summary>
        public static List<string> ParameterNames(IEnumerable<Element> elements, int sample = 80)
        {
            var names = new HashSet<string>();
            foreach (Element element in elements.Take(sample))
            {
                try
                {
                    foreach (Parameter p in element.Parameters)
                    {
                        try
                        {
                            string name = p.Definition.Name;
                            if (!string.IsNullOrEmpty(name)) names.Add(name);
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
            return names.OrderBy(n => n, TaCore.Natural).ToList();
        }

        public static void DefaultGroups(IList<string> names, string[] defaults, out string first, out string second)
        {
            var found = defaults.Where(names.Contains).ToList();
            first = found.Count > 0 ? found[0] : "";
            second = found.Count > 1 ? found[1] : "";
        }

        public static View ActiveView(UIDocument uidoc)
        {
            try
            {
                return uidoc.ActiveGraphicalView ?? uidoc.ActiveView;
            }
            catch (Exception)
            {
                try
                {
                    return uidoc.ActiveView;
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// What the tool opened on: the active view (a sheet and what is on it), and the views picked first - a view or sheet in the
        /// Project Browser, or a viewport on the open sheet. A sheet picked counts as the views on it.
        /// </summary>
        public static TaOpening OpeningContext(UIDocument uidoc)
        {
            var output = new TaOpening();
            Document doc = uidoc.Document;
            View active = ActiveView(uidoc);
            if (active != null)
            {
                output.ActiveKey = active.Id.Value;
                var sheet = active as ViewSheet;
                if (sheet != null)
                {
                    output.ActiveIsSheet = true;
                    output.SheetViews = PlacedViewKeys(sheet);
                }
            }
            ICollection<ElementId> picked;
            try
            {
                picked = uidoc.Selection.GetElementIds();
            }
            catch (Exception)
            {
                picked = new List<ElementId>();
            }
            foreach (ElementId id in picked)
            {
                Element element = null;
                try
                {
                    element = doc.GetElement(id);
                }
                catch (Exception)
                {
                }
                if (element == null) continue;
                var viewport = element as Viewport;
                var sheet = element as ViewSheet;
                if (viewport != null)
                {
                    try
                    {
                        output.SelectedViews.Add(viewport.ViewId.Value);
                    }
                    catch (Exception)
                    {
                    }
                }
                else if (sheet != null)
                {
                    output.SelectedSheets.Add(sheet.Id.Value);
                    foreach (long v in PlacedViewKeys(sheet)) output.SelectedViews.Add(v);
                }
                else if (element is View) output.SelectedViews.Add(element.Id.Value);
            }
            return output;
        }

        public static List<long> PlacedViewKeys(ViewSheet sheet)
        {
            var output = new List<long>();
            try
            {
                foreach (ElementId id in sheet.GetAllPlacedViews())
                {
                    long value = id.Value;
                    if (!output.Contains(value)) output.Add(value);
                }
            }
            catch (Exception)
            {
            }
            return output;
        }

        /// <summary>Type nodes read from several views, merged one per type with each element counted once.</summary>
        public static List<TaTypeNode> MergeNodes(IEnumerable<List<TaTypeNode>> lists)
        {
            var merged = new Dictionary<string, TaTypeNode>();
            var order = new List<string>();
            var seen = new Dictionary<string, HashSet<long>>();
            foreach (List<TaTypeNode> nodes in lists)
                foreach (TaTypeNode node in nodes)
                {
                    TaTypeNode existing;
                    if (!merged.TryGetValue(node.Key, out existing))
                    {
                        existing = new TaTypeNode { Source = node.Source, Category = node.Category, Family = node.Family, TypeName = node.TypeName, TypeId = node.TypeId };
                        merged[node.Key] = existing;
                        order.Add(node.Key);
                        seen[node.Key] = new HashSet<long>();
                    }
                    foreach (ElementId id in node.ElementIds)
                        if (seen[node.Key].Add(id.Value)) existing.ElementIds.Add(id);
                }
            return order.Select(k => merged[k]).ToList();
        }

        public static List<TaViewRecord> ListViews(Document doc, ViewType[] allowed)
        {
            var output = new List<TaViewRecord>();
            try
            {
                foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                {
                    try
                    {
                        if (view.IsTemplate) continue;
                        if (!allowed.Contains(view.ViewType)) continue;
                        output.Add(new TaViewRecord(view));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return output.OrderBy(r => r.Name, TaCore.Natural).ToList();
        }

        // ====================== existing tags ======================

        public static TaCore.ElemKey? LinkElementKey(LinkElementId id)
        {
            if (id == null) return null;
            try
            {
                long link = id.LinkInstanceId == null ? 0 : id.LinkInstanceId.Value;
                if (link > 0) return new TaCore.ElemKey(link, id.LinkedElementId.Value);
                return new TaCore.ElemKey(0, id.HostElementId.Value);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The keys of everything an IndependentTag tags.</summary>
        public static List<TaCore.ElemKey> TagTargets(IndependentTag tag)
        {
            var keys = new List<TaCore.ElemKey>();
            try
            {
                foreach (LinkElementId id in tag.GetTaggedElementIds())
                {
                    TaCore.ElemKey? key = LinkElementKey(id);
                    if (key != null) keys.Add(key.Value);
                }
            }
            catch (Exception)
            {
            }
            return keys;
        }

        /// <summary>element key to the tag ids of every IndependentTag in the view.</summary>
        public static Dictionary<TaCore.ElemKey, List<ElementId>> ExistingTags(Document doc, View view)
        {
            var tagged = new Dictionary<TaCore.ElemKey, List<ElementId>>();
            try
            {
                foreach (IndependentTag tag in new FilteredElementCollector(doc, view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>())
                    foreach (TaCore.ElemKey key in TagTargets(tag))
                    {
                        List<ElementId> list;
                        if (!tagged.TryGetValue(key, out list)) tagged[key] = list = new List<ElementId>();
                        list.Add(tag.Id);
                    }
            }
            catch (Exception)
            {
            }
            return tagged;
        }

        public static Reference ElementReference(Element element, TaSource source)
        {
            var reference = new Reference(element);
            if (source.IsLink) reference = reference.CreateLinkReference(source.Instance);
            return reference;
        }

        public static TaCore.ElemKey ElementKeyOf(Element element, TaSource source)
        {
            return new TaCore.ElemKey(source.LinkValue, element.Id.Value);
        }

        /// <summary>The corners of a placed tag's box in the view (meaningful only with its leader off).</summary>
        public static List<XYZ> AnnotationCorners(IndependentTag tag, View view)
        {
            BoundingBoxXYZ bbox = null;
            try
            {
                bbox = tag.get_BoundingBox(view);
            }
            catch (Exception)
            {
            }
            if (bbox == null) return null;
            List<XYZ> corners = BboxCorners(bbox);
            return corners.Count > 0 ? corners : null;
        }

        public static bool SetLeader(IndependentTag tag, bool on)
        {
            try
            {
                tag.HasLeader = on;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static XYZ HeadPosition(IndependentTag tag)
        {
            try
            {
                return tag.TagHeadPosition;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static XYZ LeaderElbow(IndependentTag tag, Reference reference)
        {
            try
            {
                return tag.GetLeaderElbow(reference);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ====================== rooms ======================

        /// <summary>Every placed room in a source, with its point and Z range in host coordinates.</summary>
        public static List<TaRoomRecord> CollectRooms(TaSource source)
        {
            var output = new List<TaRoomRecord>();
            IEnumerable<Element> rooms;
            try
            {
                rooms = new FilteredElementCollector(source.Doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().ToElements();
            }
            catch (Exception)
            {
                return output;
            }
            foreach (Element element in rooms)
            {
                var room = element as Room;
                if (room == null) continue;
                XYZ point;
                try
                {
                    if (room.Area <= 0) continue;
                    var location = room.Location as LocationPoint;
                    if (location == null) continue;
                    point = TransformPoint(source.Transform, location.Point);
                }
                catch (Exception)
                {
                    continue;
                }
                XYZ lo, hi;
                double minZ, maxZ;
                if (ElementBounds(room, source.Transform, out lo, out hi))
                {
                    minZ = lo.Z;
                    maxZ = hi.Z;
                }
                else minZ = maxZ = point.Z;
                string levelName = "";
                try
                {
                    levelName = SafeName(room.Level);
                }
                catch (Exception)
                {
                }
                string number = "", name = "";
                try
                {
                    number = room.get_Parameter(BuiltInParameter.ROOM_NUMBER).AsString() ?? "";
                }
                catch (Exception)
                {
                }
                try
                {
                    name = room.get_Parameter(BuiltInParameter.ROOM_NAME).AsString() ?? "";
                }
                catch (Exception)
                {
                }
                string label = (number + " " + name).Trim();
                if (label.Length == 0) label = "Room " + room.Id.Value;
                output.Add(new TaRoomRecord { Source = source, RoomId = room.Id, Label = label, Point = point, MinZ = minZ, MaxZ = maxZ, LevelName = levelName });
            }
            return output;
        }

        /// <summary>(room key to tag ids, orphaned tag ids) for a view. A tag is unassigned - shows ? - when orphaned or roomless.</summary>
        public static Dictionary<TaCore.ElemKey, List<ElementId>> ExistingRoomTags(Document doc, View view, out List<ElementId> orphaned)
        {
            var keyed = new Dictionary<TaCore.ElemKey, List<ElementId>>();
            orphaned = new List<ElementId>();
            IEnumerable<Element> tags;
            try
            {
                tags = new FilteredElementCollector(doc, view.Id).OfCategory(BuiltInCategory.OST_RoomTags).WhereElementIsNotElementType().ToElements();
            }
            catch (Exception)
            {
                return keyed;
            }
            foreach (Element element in tags)
            {
                var tag = element as RoomTag;
                if (tag == null) continue;
                bool isOrphan = false;
                try
                {
                    isOrphan = tag.IsOrphaned;
                }
                catch (Exception)
                {
                }
                if (!isOrphan)
                {
                    try
                    {
                        isOrphan = tag.Room == null;
                    }
                    catch (Exception)
                    {
                    }
                }
                if (isOrphan)
                {
                    orphaned.Add(tag.Id);
                    continue;
                }
                TaCore.ElemKey? key = null;
                try
                {
                    key = LinkElementKey(tag.TaggedRoomId);
                }
                catch (Exception)
                {
                }
                if (key == null)
                {
                    try
                    {
                        key = new TaCore.ElemKey(0, tag.Room.Id.Value);
                    }
                    catch (Exception)
                    {
                    }
                }
                if (key == null) continue;
                List<ElementId> list;
                if (!keyed.TryGetValue(key.Value, out list)) keyed[key.Value] = list = new List<ElementId>();
                list.Add(tag.Id);
            }
            return keyed;
        }

        public static string ViewLevelName(View view)
        {
            try
            {
                return SafeName(view.GenLevel);
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static List<ElementId> SelectedIds(UIDocument uidoc)
        {
            try
            {
                return uidoc.Selection.GetElementIds().ToList();
            }
            catch (Exception)
            {
                return new List<ElementId>();
            }
        }
    }
}
