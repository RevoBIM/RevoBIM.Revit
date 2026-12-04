using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.AutoRevCloud
{
    public sealed class ArcLinkInfo
    {
        public long Id;
        public string Name = "";
        public bool Loaded;
        public string DocTitle = "";
    }

    public sealed class ArcViewInfo
    {
        public long Id;
        public string Sheet = "";
        public string Name = "";
        public string Kind = "";
        public int Scale = 1;

        public string Label()
        {
            return Sheet.Length > 0 ? Sheet + " - " + Name : Name;
        }
    }

    public sealed class ArcSheetInfo
    {
        public long Id;
        public string Number = "";
        public string Name = "";
        public List<ArcViewInfo> Views = new List<ArcViewInfo>();
    }

    public sealed class ArcRevisionInfo
    {
        public long Id;
        public int Seq;
        public string Number = "";
        public string Date = "";
        public string Description = "";
        public bool Issued;

        public string Label()
        {
            var parts = new List<string>();
            parts.Add(Number.Length > 0 ? Number : "Seq " + Seq);
            if (Date.Length > 0) parts.Add(Date);
            if (Description.Length > 0) parts.Add(Description);
            return string.Join("  -  ", parts) + (Issued ? "   (issued - cannot take clouds)" : "");
        }
    }

    /// <summary>What the window needs to know about the project, read in one go in Revit's API context.</summary>
    public sealed class ArcProject
    {
        public string Title = "";
        public List<ArcLinkInfo> Links = new List<ArcLinkInfo>();
        public List<ArcSheetInfo> Sheets = new List<ArcSheetInfo>();
        public List<ArcViewInfo> Views = new List<ArcViewInfo>();
        public List<ArcRevisionInfo> Revisions = new List<ArcRevisionInfo>();
        public List<string> Categories = new List<string>();
        /// <summary>The active view, or the views on the active sheet.</summary>
        public List<ArcViewInfo> Active = new List<ArcViewInfo>();
    }

    public sealed class ArcCat
    {
        public string Name;
        public BuiltInCategory Bic;
        public ElementId Id;
    }

    /// <summary>The part of the model a view looks at, as a box in model coordinates.</summary>
    public sealed class ArcVolume
    {
        /// <summary>Null: nothing bounds the view, every element is in scope.</summary>
        public Outline Outline;
        /// <summary>False for a drafting view: only the elements drawn in the view itself exist.</summary>
        public bool ModelElements = true;
        public string Note;
    }

    /// <summary>Everything that reads the model. No writes live here.</summary>
    public static class ArcModel
    {
        private const double Huge = 1.0e6;

        // ------------------------------------------------------------------
        //  the project, for the window
        // ------------------------------------------------------------------

        public static ArcProject Read(Document doc, View active)
        {
            var project = new ArcProject { Title = doc.Title ?? "" };
            project.Links = Links(doc);
            project.Revisions = Revisions(doc);
            project.Categories = ModelCategoryNames(doc);
            ReadViews(doc, project);
            project.Active = ActiveViews(project, active);
            return project;
        }

        /// <summary>Views that hold elements to compare and take a revision cloud.</summary>
        public static bool Comparable(ViewType type)
        {
            switch (type)
            {
                case ViewType.FloorPlan:
                case ViewType.CeilingPlan:
                case ViewType.EngineeringPlan:
                case ViewType.AreaPlan:
                case ViewType.Section:
                case ViewType.Elevation:
                case ViewType.Detail:
                case ViewType.DraftingView:
                    return true;
                default:
                    return false;
            }
        }

        public static bool Comparable(View view)
        {
            try
            {
                return view != null && !view.IsTemplate && Comparable(view.ViewType);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string KindLabel(ViewType type)
        {
            switch (type)
            {
                case ViewType.FloorPlan: return "Floor plan";
                case ViewType.CeilingPlan: return "Ceiling plan";
                case ViewType.EngineeringPlan: return "Structural plan";
                case ViewType.AreaPlan: return "Area plan";
                case ViewType.Section: return "Section";
                case ViewType.Elevation: return "Elevation";
                case ViewType.Detail: return "Detail";
                case ViewType.DraftingView: return "Drafting";
                default: return type.ToString();
            }
        }

        private static void ReadViews(Document doc, ArcProject project)
        {
            var sheets = new Dictionary<long, ArcSheetInfo>();
            foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
            {
                try
                {
                    if (sheet.IsPlaceholder) continue;
                    sheets[sheet.Id.Value] = new ArcSheetInfo { Id = sheet.Id.Value, Number = sheet.SheetNumber ?? "", Name = sheet.Name ?? "" };
                }
                catch (Exception)
                {
                }
            }

            // a viewport knows both ends: which view, on which sheet
            var sheetOfView = new Dictionary<long, ArcSheetInfo>();
            foreach (Viewport port in new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>())
            {
                try
                {
                    ArcSheetInfo sheet;
                    if (sheets.TryGetValue(port.SheetId.Value, out sheet)) sheetOfView[port.ViewId.Value] = sheet;
                }
                catch (Exception)
                {
                }
            }

            foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
            {
                try
                {
                    if (!Comparable(view)) continue;
                    var info = new ArcViewInfo { Id = view.Id.Value, Name = view.Name ?? "", Kind = KindLabel(view.ViewType) };
                    try
                    {
                        info.Scale = Math.Max(1, view.Scale);
                    }
                    catch (Exception)
                    {
                    }
                    info.Kind += "  1:" + info.Scale;
                    ArcSheetInfo sheet;
                    if (sheetOfView.TryGetValue(info.Id, out sheet))
                    {
                        info.Sheet = sheet.Number;
                        sheet.Views.Add(info);
                    }
                    project.Views.Add(info);
                }
                catch (Exception)
                {
                }
            }
            project.Views.Sort((a, b) => ArcCore.NaturalCompare(a.Name, b.Name));
            project.Sheets = sheets.Values.Where(s => s.Views.Count > 0).ToList();
            project.Sheets.Sort((a, b) => ArcCore.NaturalCompare(a.Number, b.Number));
            foreach (ArcSheetInfo sheet in project.Sheets) sheet.Views.Sort((a, b) => ArcCore.NaturalCompare(a.Name, b.Name));
        }

        /// <summary>The active view as rows for the list: the view itself, or every view on the active sheet.</summary>
        public static List<ArcViewInfo> ActiveViews(ArcProject project, View active)
        {
            var result = new List<ArcViewInfo>();
            if (active == null) return result;
            long id = active.Id.Value;
            if (active is ViewSheet)
            {
                ArcSheetInfo sheet = project.Sheets.FirstOrDefault(s => s.Id == id);
                if (sheet != null) result.AddRange(sheet.Views);
                return result;
            }
            ArcViewInfo info = project.Views.FirstOrDefault(v => v.Id == id);
            if (info != null) result.Add(info);
            return result;
        }

        public static List<ArcLinkInfo> Links(Document doc)
        {
            var rows = new List<ArcLinkInfo>();
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (RevitLinkInstance instance in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                try
                {
                    Document linkDoc = null;
                    try
                    {
                        linkDoc = instance.GetLinkDocument();
                    }
                    catch (Exception)
                    {
                    }
                    string name = instance.Name ?? "";
                    Element type = doc.GetElement(instance.GetTypeId());
                    if (type != null && !string.IsNullOrEmpty(type.Name)) name = type.Name;
                    int n;
                    counts.TryGetValue(name, out n);
                    counts[name] = n + 1;
                    rows.Add(new ArcLinkInfo
                    {
                        Id = instance.Id.Value,
                        Name = n == 0 ? name : name + " (" + (n + 1) + ")",
                        Loaded = linkDoc != null,
                        DocTitle = linkDoc == null ? "" : linkDoc.Title ?? "",
                    });
                }
                catch (Exception)
                {
                }
            }
            rows.Sort((a, b) => ArcCore.NaturalCompare(a.Name, b.Name));
            return rows;
        }

        /// <summary>Why a link cannot be read, or null when it can.</summary>
        public static string LinkState(Document doc, RevitLinkInstance link)
        {
            try
            {
                if (link.GetLinkDocument() == null)
                    return "That link is not loaded, so there is nothing to compare against. Load it in Manage Links and try again.";
            }
            catch (Exception)
            {
                return "That link could not be opened.";
            }
            try
            {
                if (doc.IsWorkshared)
                {
                    Workset workset = doc.GetWorksetTable().GetWorkset(link.WorksetId);
                    if (workset != null && !workset.IsOpen)
                        return "The link sits on workset '" + workset.Name + "', which is closed in this session. Open it and try again.";
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        public static List<ArcRevisionInfo> Revisions(Document doc)
        {
            var rows = new List<ArcRevisionInfo>();
            foreach (ElementId id in Revision.GetAllRevisionIds(doc))
            {
                Revision rev = doc.GetElement(id) as Revision;
                if (rev == null) continue;
                var row = new ArcRevisionInfo { Id = rev.Id.Value };
                try
                {
                    row.Seq = rev.SequenceNumber;
                    row.Date = rev.RevisionDate ?? "";
                    row.Description = rev.Description ?? "";
                    row.Issued = rev.Issued;
                }
                catch (Exception)
                {
                }
                try
                {
                    row.Number = rev.RevisionNumber ?? "";
                }
                catch (Exception)
                {
                }
                rows.Add(row);
            }
            rows.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            return rows;
        }

        // ------------------------------------------------------------------
        //  categories
        // ------------------------------------------------------------------

        /// <summary>
        /// The category's BuiltInCategory, or null. Category.BuiltInCategory is the only route: casting the id to the
        /// enum can make a value that is not a member, and one of those going into a native filter is a crash, not an
        /// exception.
        /// </summary>
        private static BuiltInCategory? BicOf(Category category)
        {
            try
            {
                BuiltInCategory bic = category.BuiltInCategory;
                if (bic == BuiltInCategory.INVALID) return null;
                return bic;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Every model category the project has, off the category table (no elements are counted).</summary>
        public static List<string> ModelCategoryNames(Document doc)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Category category in doc.Settings.Categories)
            {
                try
                {
                    if (category.CategoryType != CategoryType.Model || BicOf(category) == null) continue;
                    try
                    {
                        if (!category.IsVisibleInUI) continue;
                    }
                    catch (Exception)
                    {
                    }
                    string name = (category.Name ?? "").Trim();
                    if (name.Length > 0 && seen.Add(name)) names.Add(name);
                }
                catch (Exception)
                {
                }
            }
            names.Sort(ArcCore.NaturalCompare);
            return names;
        }

        /// <summary>The named categories this document has, in the order asked for, and the names it does not have.</summary>
        public static List<ArcCat> ResolveCategories(Document doc, IEnumerable<string> names, out List<string> missing)
        {
            var byName = new Dictionary<string, ArcCat>(StringComparer.OrdinalIgnoreCase);
            foreach (Category category in doc.Settings.Categories)
            {
                try
                {
                    string name = (category.Name ?? "").Trim();
                    BuiltInCategory? bic = BicOf(category);
                    if (name.Length == 0 || bic == null || byName.ContainsKey(name)) continue;
                    byName[name] = new ArcCat { Name = name, Bic = bic.Value, Id = category.Id };
                }
                catch (Exception)
                {
                }
            }
            var result = new List<ArcCat>();
            missing = new List<string>();
            foreach (string name in names)
            {
                ArcCat cat;
                if (byName.TryGetValue(name.Trim(), out cat))
                {
                    if (!result.Contains(cat)) result.Add(cat);
                }
                else missing.Add(name);
            }
            return result;
        }

        // ------------------------------------------------------------------
        //  the part of the model a view looks at
        // ------------------------------------------------------------------

        /// <summary>
        /// The view's volume in model coordinates. A plan takes its sides from the crop and its top and bottom from the
        /// view range (a plan's crop box says nothing useful about height, and without the view range a Level 02 plan
        /// would be compared against every level under it). A section, elevation or detail takes the crop box with
        /// its far clip. A drafting view has no model in it at all.
        /// </summary>
        public static ArcVolume ViewVolume(Document doc, View view)
        {
            var volume = new ArcVolume();
            if (view.ViewType == ViewType.DraftingView)
            {
                volume.ModelElements = false;
                return volume;
            }

            bool cropped = false;
            try
            {
                cropped = view.CropBoxActive;
            }
            catch (Exception)
            {
            }
            ViewPlan plan = view as ViewPlan;
            try
            {
                if (plan != null)
                {
                    double zLo, zHi;
                    string rangeNote = PlanHeights(doc, plan, out zLo, out zHi);
                    double xLo = -Huge, yLo = -Huge, xHi = Huge, yHi = Huge;
                    if (cropped)
                    {
                        List<XYZ> corners = CropCorners(view.CropBox, false);
                        xLo = corners.Min(c => c.X);
                        xHi = corners.Max(c => c.X);
                        yLo = corners.Min(c => c.Y);
                        yHi = corners.Max(c => c.Y);
                    }
                    else volume.Note = "the view has no crop region, so the whole floor is in scope";
                    if (rangeNote != null) volume.Note = volume.Note == null ? rangeNote : volume.Note + "; " + rangeNote;
                    volume.Outline = new Outline(new XYZ(xLo, yLo, zLo - 0.01), new XYZ(xHi, yHi, zHi + 0.01));
                    return volume;
                }

                if (!cropped)
                {
                    volume.Note = "the view has no crop region, so the whole model is in scope";
                    return volume;
                }
                List<XYZ> box = CropCorners(view.CropBox, !FarClipped(view));
                volume.Outline = new Outline(
                    new XYZ(box.Min(c => c.X) - 0.01, box.Min(c => c.Y) - 0.01, box.Min(c => c.Z) - 0.01),
                    new XYZ(box.Max(c => c.X) + 0.01, box.Max(c => c.Y) + 0.01, box.Max(c => c.Z) + 0.01));
            }
            catch (Exception err)
            {
                volume.Outline = null;
                volume.Note = "the view's extent could not be read (" + err.GetType().Name + "), so the whole model is in scope";
            }
            return volume;
        }

        private static bool FarClipped(View view)
        {
            try
            {
                Parameter p = view.get_Parameter(BuiltInParameter.VIEWER_BOUND_FAR_CLIPPING);
                return p == null || p.AsInteger() != 0;
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>The eight corners of a crop box in model coordinates. noFarClip: the view looks back without limit.</summary>
        private static List<XYZ> CropCorners(BoundingBoxXYZ box, bool noFarClip)
        {
            Transform t = box.Transform;
            double zMin = noFarClip ? -Huge / 10.0 : box.Min.Z;
            var corners = new List<XYZ>();
            foreach (double x in new[] { box.Min.X, box.Max.X })
                foreach (double y in new[] { box.Min.Y, box.Max.Y })
                    foreach (double z in new[] { zMin, box.Max.Z })
                        corners.Add(t.OfPoint(new XYZ(x, y, z)));
            return corners;
        }

        /// <summary>Bottom and top of what a plan shows, from its view range. Returns a note when the range could not be read.</summary>
        private static string PlanHeights(Document doc, ViewPlan plan, out double lo, out double hi)
        {
            lo = -Huge;
            hi = Huge;
            try
            {
                PlanViewRange range = plan.GetViewRange();
                bool ceiling = plan.ViewType == ViewType.CeilingPlan;
                var heights = new List<double>();
                bool openUp = false, openDown = false;
                foreach (PlanViewPlane plane in new[] { PlanViewPlane.TopClipPlane, PlanViewPlane.CutPlane, PlanViewPlane.BottomClipPlane, PlanViewPlane.ViewDepthPlane })
                {
                    double? z = PlaneHeight(doc, plan, range, plane);
                    if (z != null)
                    {
                        heights.Add(z.Value);
                        continue;
                    }
                    // an unlimited plane: a ceiling plan looks up, every other plan looks down
                    if (plane == PlanViewPlane.TopClipPlane) openUp = true;
                    else if (plane == PlanViewPlane.BottomClipPlane) openDown = true;
                    else if (plane == PlanViewPlane.ViewDepthPlane)
                    {
                        if (ceiling) openUp = true;
                        else openDown = true;
                    }
                }
                if (heights.Count == 0) return "the view range could not be read, so every level is in scope";
                if (!openDown) lo = heights.Min();
                if (!openUp) hi = heights.Max();
                return null;
            }
            catch (Exception)
            {
                lo = -Huge;
                hi = Huge;
                return "the view range could not be read, so every level is in scope";
            }
        }

        private static double? PlaneHeight(Document doc, ViewPlan plan, PlanViewRange range, PlanViewPlane plane)
        {
            ElementId id = range.GetLevelId(plane);
            if (id == null || id == PlanViewRange.Unlimited) return null;
            Level level = null;
            if (id == PlanViewRange.Current) level = plan.GenLevel;
            else if (id == PlanViewRange.LevelAbove || id == PlanViewRange.LevelBelow)
            {
                Level own = plan.GenLevel;
                if (own == null) return null;
                bool above = id == PlanViewRange.LevelAbove;
                foreach (Level other in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>())
                {
                    double gap = other.ProjectElevation - own.ProjectElevation;
                    if (above ? gap <= 1e-6 : gap >= -1e-6) continue;
                    if (level == null || Math.Abs(gap) < Math.Abs(level.ProjectElevation - own.ProjectElevation)) level = other;
                }
            }
            else level = doc.GetElement(id) as Level;
            if (level == null) return null;
            return level.ProjectElevation + range.GetOffset(plane);
        }

        /// <summary>A host-space outline expressed in the link's own coordinates.</summary>
        public static Outline OutlineInto(Outline outline, Transform linkTransform)
        {
            if (outline == null) return null;
            if (linkTransform == null || linkTransform.IsIdentity) return outline;
            Transform inverse = linkTransform.Inverse;
            XYZ lo = outline.MinimumPoint, hi = outline.MaximumPoint;
            var corners = new List<XYZ>();
            foreach (double x in new[] { lo.X, hi.X })
                foreach (double y in new[] { lo.Y, hi.Y })
                    foreach (double z in new[] { lo.Z, hi.Z })
                        corners.Add(inverse.OfPoint(new XYZ(x, y, z)));
            return new Outline(new XYZ(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Min(c => c.Z)),
                               new XYZ(corners.Max(c => c.X), corners.Max(c => c.Y), corners.Max(c => c.Z)));
        }

        /// <summary>The crop region in the view's own 2D frame (u0, v0, u1, v1), or null when the view is not cropped.</summary>
        public static double[] CropRect(View view, double[] origin, double[] right, double[] up)
        {
            try
            {
                if (view.ViewType == ViewType.DraftingView || !view.CropBoxActive) return null;
                BoundingBoxXYZ box = view.CropBox;
                Transform t = box.Transform;
                double u0 = double.MaxValue, v0 = double.MaxValue, u1 = double.MinValue, v1 = double.MinValue;
                foreach (double x in new[] { box.Min.X, box.Max.X })
                    foreach (double y in new[] { box.Min.Y, box.Max.Y })
                    {
                        XYZ p = t.OfPoint(new XYZ(x, y, 0.0));
                        double[] uv = ArcCompare.Project(new[] { p.X, p.Y, p.Z }, origin, right, up);
                        u0 = Math.Min(u0, uv[0]);
                        u1 = Math.Max(u1, uv[0]);
                        v0 = Math.Min(v0, uv[1]);
                        v1 = Math.Max(v1, uv[1]);
                    }
                return u1 > u0 && v1 > v0 ? new[] { u0, v0, u1, v1 } : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>(origin, right, up) of the view as plain numbers.</summary>
        public static void ViewFrame(View view, out double[] origin, out double[] right, out double[] up)
        {
            try
            {
                XYZ o = view.Origin, r = view.RightDirection, u = view.UpDirection;
                origin = new[] { o.X, o.Y, o.Z };
                right = new[] { r.X, r.Y, r.Z };
                up = new[] { u.X, u.Y, u.Z };
            }
            catch (Exception)
            {
                origin = new[] { 0.0, 0.0, 0.0 };
                right = new[] { 1.0, 0.0, 0.0 };
                up = new[] { 0.0, 1.0, 0.0 };
            }
        }

        /// <summary>The same view in the link: by UniqueId (the link is a copy of this model), else by type and name.</summary>
        public static View FindLinkView(Document linkDoc, View view)
        {
            try
            {
                View same = linkDoc.GetElement(view.UniqueId) as View;
                if (same != null && same.ViewType == view.ViewType) return same;
            }
            catch (Exception)
            {
            }
            try
            {
                string name = view.Name;
                foreach (View other in new FilteredElementCollector(linkDoc).OfClass(view.GetType()).Cast<View>())
                    if (!other.IsTemplate && other.ViewType == view.ViewType && other.Name == name) return other;
            }
            catch (Exception)
            {
            }
            return null;
        }

        // ------------------------------------------------------------------
        //  reading elements
        // ------------------------------------------------------------------

        /// <summary>
        /// The elements of one category in scope, or null when Revit refuses the category.
        ///
        /// Never a view-scoped collector: FilteredElementCollector(doc, view.Id) makes Revit build the view's graphics
        /// for everything in it, and that took Revit down on a real drainage plan. Model elements are scoped with a
        /// bounding box quick filter, which reads the element record and nothing else; elements drawn in the view
        /// itself (detail lines, detail items) are found by the view that owns them.
        /// </summary>
        public static List<Element> Collect(Document doc, BuiltInCategory bic, ArcVolume volume, ElementId ownerViewId)
        {
            try
            {
                var found = new List<Element>();
                if (volume.ModelElements)
                {
                    FilteredElementCollector collector = new FilteredElementCollector(doc).OfCategory(bic).WhereElementIsNotElementType();
                    if (volume.Outline != null) collector = collector.WherePasses(new BoundingBoxIntersectsFilter(volume.Outline));
                    foreach (Element e in collector)
                        if (!e.ViewSpecific) found.Add(e);
                }
                if (ownerViewId != null && ownerViewId != ElementId.InvalidElementId)
                {
                    foreach (Element e in new FilteredElementCollector(doc).OfCategory(bic).WhereElementIsNotElementType()
                                 .WherePasses(new ElementOwnerViewFilter(ownerViewId)))
                        found.Add(e);
                }
                return found;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string VersionOf(Element e)
        {
            try
            {
                return e.VersionGuid.ToString();
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>"Family: Type" of an element, cached per type id.</summary>
        public static string TypeLabel(Document doc, Element e, Dictionary<long, string> cache)
        {
            try
            {
                ElementId typeId = e.GetTypeId();
                if (typeId == null || typeId == ElementId.InvalidElementId) return "";
                string label;
                if (cache.TryGetValue(typeId.Value, out label)) return label;
                label = "";
                ElementType type = doc.GetElement(typeId) as ElementType;
                if (type != null)
                {
                    string family = "";
                    try
                    {
                        family = type.FamilyName ?? "";
                    }
                    catch (Exception)
                    {
                    }
                    label = family.Length > 0 ? family + ": " + type.Name : type.Name ?? "";
                }
                cache[typeId.Value] = label;
                return label;
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static double[] Triple(XYZ p)
        {
            return new[] { p.X, p.Y, p.Z };
        }

        /// <summary>
        /// One element reduced to what the comparison needs, or null when it has no extent. The model bounding box on
        /// both sides (a view's box is clipped to the crop, and an element crossing the crop edge would then read as
        /// resized); an element drawn in a view takes its box from that view. transform: the link's placement, null
        /// for the host.
        /// </summary>
        public static ArcItem Item(Document doc, Element e, Transform transform, IList<string> paramNames, Dictionary<long, string> typeCache)
        {
            try
            {
                BoundingBoxXYZ box = e.get_BoundingBox(null);
                if (box == null && e.ViewSpecific)
                {
                    View owner = doc.GetElement(e.OwnerViewId) as View;
                    if (owner != null) box = e.get_BoundingBox(owner);
                }
                if (box == null) return null;
                XYZ lo = box.Min, hi = box.Max;
                XYZ centre = (lo + hi) / 2.0;
                if (transform != null) centre = transform.OfPoint(centre);

                var item = new ArcItem
                {
                    Key = e.UniqueId ?? "",
                    Eid = e.Id.Value,
                    Category = e.Category == null ? "" : e.Category.Name ?? "",
                    Type = TypeLabel(doc, e, typeCache),
                    Centre = Triple(centre),
                    // the size stays in the link's own axes: a box cannot be turned without growing
                    Size = new[] { Math.Abs(hi.X - lo.X), Math.Abs(hi.Y - lo.Y), Math.Abs(hi.Z - lo.Z) },
                };
                ReadLocation(e, transform, item);
                ReadBasis(e, transform, item);
                item.Params = ReadParams(e, paramNames);
                return item;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The ends and the rotation: both read off the element record, no geometry is built.</summary>
        private static void ReadLocation(Element e, Transform transform, ArcItem item)
        {
            try
            {
                Location location = e.Location;
                LocationCurve curve = location as LocationCurve;
                if (curve != null && curve.Curve != null && curve.Curve.IsBound)
                {
                    XYZ a = curve.Curve.GetEndPoint(0), b = curve.Curve.GetEndPoint(1);
                    if (transform != null)
                    {
                        a = transform.OfPoint(a);
                        b = transform.OfPoint(b);
                    }
                    item.Ends = new[] { Triple(a), Triple(b) };
                    return;
                }
                LocationPoint point = location as LocationPoint;
                if (point == null) return;
                XYZ p = point.Point;
                if (transform != null) p = transform.OfPoint(p);
                item.Ends = new[] { Triple(p), Triple(p) };
                try
                {
                    item.Rot = point.Rotation;
                }
                catch (Exception)
                {
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>A family instance's own axes and flips: a fitting rolled about its run, or mirrored in place, keeps its box.</summary>
        private static void ReadBasis(Element e, Transform transform, ArcItem item)
        {
            FamilyInstance instance = e as FamilyInstance;
            if (instance == null) return;
            try
            {
                Transform placement = instance.GetTransform();
                XYZ x = placement.BasisX, z = placement.BasisZ;
                if (transform != null)
                {
                    x = transform.OfVector(x);
                    z = transform.OfVector(z);
                }
                item.Basis = new[] { Triple(x), Triple(z) };
            }
            catch (Exception)
            {
            }
            try
            {
                item.Flips = (instance.HandFlipped ? 1 : 0) + (instance.FacingFlipped ? 2 : 0);
            }
            catch (Exception)
            {
            }
        }

        private static Dictionary<string, string> ReadParams(Element e, IList<string> names)
        {
            var values = new Dictionary<string, string>();
            if (names == null) return values;
            foreach (string name in names)
            {
                try
                {
                    Parameter p = e.LookupParameter(name);
                    if (p == null) continue;
                    string value;
                    switch (p.StorageType)
                    {
                        case StorageType.String:
                            value = p.AsString();
                            break;
                        case StorageType.Double:
                            value = p.AsDouble().ToString("0.0000", CultureInfo.InvariantCulture);
                            break;
                        case StorageType.Integer:
                            value = p.AsInteger().ToString(CultureInfo.InvariantCulture);
                            break;
                        default:
                            // by name where there is one: the same level or system has the same name in both models
                            value = p.AsValueString();
                            if (string.IsNullOrEmpty(value) && p.StorageType == StorageType.ElementId)
                                value = p.AsElementId().Value.ToString(CultureInfo.InvariantCulture);
                            break;
                    }
                    values[name] = value ?? "";
                }
                catch (Exception)
                {
                }
            }
            return values;
        }

        // ------------------------------------------------------------------
        //  the shape of an element (only read for the few whose version stamp changed and nothing else did)
        // ------------------------------------------------------------------

        /// <summary>True when the two elements' geometry differs in volume, surface, curve length or make-up.</summary>
        public static bool ShapeDiffers(Document hostDoc, Element now, Document linkDoc, Element old)
        {
            double[] a = Signature(hostDoc, now), b = Signature(linkDoc, old);
            if (a == null || b == null) return false;
            if (Math.Abs(a[3] - b[3]) > 0.5) return true;
            for (int i = 0; i < 3; i++)
                if (Math.Abs(a[i] - b[i]) > 1e-6 + 1e-4 * Math.Max(Math.Abs(a[i]), Math.Abs(b[i]))) return true;
            return false;
        }

        private static double[] Signature(Document doc, Element e)
        {
            try
            {
                Options options;
                if (e.ViewSpecific)
                {
                    View owner = doc.GetElement(e.OwnerViewId) as View;
                    if (owner == null) return null;
                    options = new Options { View = owner };
                }
                else options = new Options { DetailLevel = ViewDetailLevel.Fine };
                GeometryElement geometry = e.get_Geometry(options);
                if (geometry == null) return null;
                var sum = new double[4];
                Walk(geometry, sum, 0);
                return sum;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void Walk(GeometryElement geometry, double[] sum, int depth)
        {
            foreach (GeometryObject obj in geometry)
            {
                Solid solid = obj as Solid;
                if (solid != null)
                {
                    if (solid.Faces.Size == 0) continue;
                    try
                    {
                        sum[0] += solid.Volume;
                        sum[1] += solid.SurfaceArea;
                    }
                    catch (Exception)
                    {
                    }
                    sum[3] += solid.Faces.Size + solid.Edges.Size;
                    continue;
                }
                Curve curve = obj as Curve;
                if (curve != null)
                {
                    try
                    {
                        sum[2] += curve.ApproximateLength;
                    }
                    catch (Exception)
                    {
                    }
                    sum[3] += 1;
                    continue;
                }
                GeometryInstance instance = obj as GeometryInstance;
                if (instance != null)
                {
                    if (depth >= 4) continue;
                    GeometryElement inner = instance.GetSymbolGeometry();
                    if (inner != null) Walk(inner, sum, depth + 1);
                    continue;
                }
                Mesh mesh = obj as Mesh;
                if (mesh != null)
                {
                    sum[3] += mesh.NumTriangles;
                    continue;
                }
                PolyLine poly = obj as PolyLine;
                if (poly != null) sum[3] += poly.NumberOfCoordinates;
            }
        }
    }

    /// <summary>
    /// Is this element drawn in the view? Cheap tests only, each read off the element record: the category switch, the
    /// element's own hidden flag, the view's filters that hide, workset visibility and design options. A phase filter
    /// is not tested; an element it hides is compared anyway, and the worst that costs is a cloud round something the
    /// drawing does not show.
    /// </summary>
    public sealed class ArcVisibility
    {
        private sealed class HidingFilter
        {
            public HashSet<long> Categories;
            public ElementFilter Rule;
            public HashSet<long> Members;
        }

        private readonly Document doc;
        private readonly View view;
        private readonly Dictionary<long, bool> categoryHidden = new Dictionary<long, bool>();
        private readonly Dictionary<int, bool> worksetHidden = new Dictionary<int, bool>();
        private readonly List<HidingFilter> filters = new List<HidingFilter>();
        private readonly bool workshared;

        public int FilterCount { get { return filters.Count; } }

        public ArcVisibility(Document doc, View view)
        {
            this.doc = doc;
            this.view = view;
            try
            {
                workshared = doc.IsWorkshared;
            }
            catch (Exception)
            {
            }
            try
            {
                foreach (ElementId id in view.GetFilters())
                {
                    try
                    {
                        if (view.GetFilterVisibility(id) || !view.GetIsFilterEnabled(id)) continue;
                        Element filter = doc.GetElement(id);
                        ParameterFilterElement byRule = filter as ParameterFilterElement;
                        if (byRule != null)
                        {
                            filters.Add(new HidingFilter
                            {
                                Categories = new HashSet<long>(byRule.GetCategories().Select(c => c.Value)),
                                Rule = byRule.GetElementFilter(),
                            });
                            continue;
                        }
                        SelectionFilterElement bySelection = filter as SelectionFilterElement;
                        if (bySelection != null)
                            filters.Add(new HidingFilter { Members = new HashSet<long>(bySelection.GetElementIds().Select(i => i.Value)) });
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

        public bool CategoryHidden(ElementId categoryId)
        {
            bool hidden;
            if (categoryHidden.TryGetValue(categoryId.Value, out hidden)) return hidden;
            try
            {
                hidden = view.GetCategoryHidden(categoryId);
            }
            catch (Exception)
            {
                hidden = false;
            }
            categoryHidden[categoryId.Value] = hidden;
            return hidden;
        }

        public bool Visible(Element e)
        {
            try
            {
                Category category = e.Category;
                if (category != null && CategoryHidden(category.Id)) return false;
                if (e.IsHidden(view)) return false;
                DesignOption option = e.DesignOption;
                if (option != null && !option.IsPrimary) return false;
                if (workshared && WorksetHidden(e.WorksetId)) return false;
                foreach (HidingFilter filter in filters)
                {
                    if (filter.Members != null)
                    {
                        if (filter.Members.Contains(e.Id.Value)) return false;
                        continue;
                    }
                    if (category == null || !filter.Categories.Contains(category.Id.Value)) continue;
                    if (filter.Rule == null || filter.Rule.PassesFilter(e)) return false;
                }
                return true;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private bool WorksetHidden(WorksetId id)
        {
            if (id == null || id == WorksetId.InvalidWorksetId) return false;
            bool hidden;
            if (worksetHidden.TryGetValue(id.IntegerValue, out hidden)) return hidden;
            hidden = false;
            try
            {
                WorksetVisibility setting = view.GetWorksetVisibility(id);
                if (setting == WorksetVisibility.Hidden) hidden = true;
                else if (setting == WorksetVisibility.UseGlobalSetting)
                    hidden = !WorksetDefaultVisibilitySettings.GetWorksetDefaultVisibilitySettings(doc).IsWorksetVisible(id);
            }
            catch (Exception)
            {
            }
            worksetHidden[id.IntegerValue] = hidden;
            return hidden;
        }
    }
}
