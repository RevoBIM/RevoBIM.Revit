using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevoBIM.Tools.TransferSingle
{
    /// <summary>
    /// Model views (3D views, plans, sections) cannot be copied from one model to another: Revit refuses. They are
    /// made again in the target instead, from the source view's settings: its view type, level, orientation, section
    /// box, crop, view range, scale, detail level, visual style, phase, category visibility and overrides, filters,
    /// view template and its own text/number parameters. Elements hidden one by one are not carried over (element ids
    /// differ between models). Elevations and callouts hang off a marker or a parent view and are not made again.
    /// </summary>
    internal static class TsViews
    {
        /// <summary>The views <see cref="Recreate"/> can make in another model.</summary>
        public static bool CanRecreate(View v)
        {
            if (v == null || v.IsTemplate) return false;
            switch (v.ViewType)
            {
                case ViewType.ThreeD:
                case ViewType.FloorPlan:
                case ViewType.CeilingPlan:
                case ViewType.EngineeringPlan:
                case ViewType.AreaPlan:
                case ViewType.Section:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// A new view in the target made from a source model view, named as the source's where the name is free. Throws
        /// with a plain reason when it cannot be made (no view type of that family, no matching level). Inside a transaction.
        /// </summary>
        public static View Recreate(Document src, Document tgt, View s, Func<TsKind, ElementId, ElementId> map, List<string> notes, string name = null)
        {
            ViewFamilyType vft = TargetViewType(src, tgt, s, notes);
            View made;
            switch (s.ViewType)
            {
                case ViewType.ThreeD:
                {
                    var s3 = (View3D)s;
                    if (vft == null) throw new InvalidOperationException("the target has no 3D view type");
                    View3D t3 = s3.IsPerspective ? View3D.CreatePerspective(tgt, vft.Id) : View3D.CreateIsometric(tgt, vft.Id);
                    Try(() => t3.SetOrientation(s3.GetOrientation()), notes, "orientation");
                    if (s3.IsSectionBoxActive)
                    {
                        Try(() =>
                        {
                            t3.IsSectionBoxActive = true;
                            t3.SetSectionBox(s3.GetSectionBox());
                        }, notes, "section box");
                    }
                    else
                    {
                        Try(() => t3.IsSectionBoxActive = false, null, null);
                    }
                    made = t3;
                    break;
                }
                case ViewType.FloorPlan:
                case ViewType.CeilingPlan:
                case ViewType.EngineeringPlan:
                {
                    if (vft == null) throw new InvalidOperationException("the target has no " + TsCore.ViewTypeLabel(s.ViewType).ToLowerInvariant() + " view type");
                    Level level = TargetLevel(tgt, s.GenLevel);
                    made = ViewPlan.Create(tgt, vft.Id, level.Id);
                    CopyViewRange((ViewPlan)s, (ViewPlan)made, tgt, notes);
                    break;
                }
                case ViewType.AreaPlan:
                {
                    Level level = TargetLevel(tgt, s.GenLevel);
                    var sp = (ViewPlan)s;
                    string scheme = sp.AreaScheme == null ? "" : sp.AreaScheme.Name;
                    AreaScheme ts = TsCore.Of<AreaScheme>(tgt).FirstOrDefault(a => string.Equals(a.Name, scheme, StringComparison.OrdinalIgnoreCase));
                    if (ts == null) throw new InvalidOperationException("the target has no area scheme '" + scheme + "'");
                    made = ViewPlan.CreateAreaPlan(tgt, ts.Id, level.Id);
                    CopyViewRange(sp, (ViewPlan)made, tgt, notes);
                    break;
                }
                case ViewType.Section:
                {
                    if (vft == null) throw new InvalidOperationException("the target has no section view type");
                    BoundingBoxXYZ box = s.CropBox;
                    made = ViewSection.CreateSection(tgt, vft.Id, box);
                    CopyParam(s, made, BuiltInParameter.VIEWER_BOUND_OFFSET_FAR);
                    CopyParam(s, made, BuiltInParameter.VIEWER_BOUND_FAR_CLIPPING);
                    break;
                }
                default:
                    throw new InvalidOperationException("Revit cannot copy a " + TsCore.ViewTypeLabel(s.ViewType).ToLowerInvariant() + " between models, and it cannot be made again here");
            }

            Rename(tgt, made, name ?? s.Name, notes);
            CopySettings(src, tgt, s, made, map, notes, true);
            return made;
        }

        /// <summary>
        /// A drafting view or legend copied into the target with what is drawn in it, under the given name. Revit copies
        /// the view itself empty; its lines, text, regions, detail and legend components are copied view to view after.
        /// When Revit will not copy a legend, an empty one is made from a legend the target has and filled the same way.
        /// Throws with a plain reason when no view can be had. Inside a transaction.
        /// </summary>
        public static View CopyWithContents(Document src, Document tgt, View s, CopyPasteOptions options, string name, List<string> notes)
        {
            View fresh = null;
            string copyError = null;
            try
            {
                ICollection<ElementId> made = ElementTransformUtils.CopyElements(src, new List<ElementId> { s.Id }, tgt, Transform.Identity, options);
                List<View> views = made.Select(id => tgt.GetElement(id) as View).Where(v => v != null).ToList();
                fresh = views.FirstOrDefault(v => v.ViewType == s.ViewType) ?? views.FirstOrDefault();
            }
            catch (Exception err)
            {
                copyError = err.Message;
            }
            if (fresh == null && s.ViewType == ViewType.Legend)
            {
                // Revit has no way to make a legend from nothing: one of the target's is duplicated without its contents
                View seed = TsCore.Of<View>(tgt).FirstOrDefault(v => v.ViewType == ViewType.Legend && !v.IsTemplate);
                if (seed == null)
                    throw new InvalidOperationException("Revit would not copy the legend" + (copyError == null ? "" : " (" + copyError + ")") +
                                                        ", and the target has no legend to make one from: make one legend there and run again");
                bool plain = seed.CanViewBeDuplicated(ViewDuplicateOption.Duplicate);
                fresh = tgt.GetElement(seed.Duplicate(plain ? ViewDuplicateOption.Duplicate : ViewDuplicateOption.WithDetailing)) as View;
                if (fresh != null)
                {
                    if (!plain)
                    {
                        // it came with the seed's contents: emptied before the source's go in
                        View emptied = fresh;
                        Try(() =>
                        {
                            tgt.Regenerate();
                            ICollection<ElementId> old = new FilteredElementCollector(tgt, emptied.Id)
                                .WherePasses(new ElementCategoryFilter(ElementId.InvalidElementId, true)).ToElementIds();
                            if (old.Count > 0) tgt.Delete(old);
                        }, null, null);
                    }
                    Try(() => { if (fresh.Scale != s.Scale) fresh.Scale = s.Scale; }, null, null);
                    TsLog.Write("view: legend '" + s.Name + "' made from the target's '" + seed.Name + "' (copy: " + (copyError ?? "nothing copied") + ")");
                }
            }
            if (fresh == null) throw new InvalidOperationException(copyError ?? "Revit copied nothing");

            Rename(tgt, fresh, name ?? s.Name, notes);

            // what is drawn in the view; elements with no category (the view's own extents) come with the view
            try
            {
                Try(() => tgt.Regenerate(), null, null);
                var drawn = new ElementCategoryFilter(ElementId.InvalidElementId, true);
                ICollection<ElementId> ids = new FilteredElementCollector(src, s.Id).WherePasses(drawn).ToElementIds();
                int already = new FilteredElementCollector(tgt, fresh.Id).WherePasses(drawn).GetElementCount();
                int copied = 0;
                if (ids.Count > 0 && already == 0)
                    copied = ElementTransformUtils.CopyElements(s, ids, fresh, Transform.Identity, options).Count;
                TsLog.Write("view: '" + fresh.Name + "' (" + s.ViewType + "): " + ids.Count + " drawn in the source, " + already +
                            " came with the view, " + copied + " copied in");
                if (ids.Count > 0 && already == 0 && copied == 0) notes.Add("the view came over empty (Revit copied none of its " + ids.Count + " elements)");
            }
            catch (Exception err)
            {
                TsLog.Write("view: '" + fresh.Name + "' contents failed: " + err.Message);
                notes.Add("the view came over empty (" + err.Message + ")");
            }
            return fresh;
        }

        /// <summary>
        /// The source view's settings onto a target view (made just now, or one the target already had and is being
        /// replaced). The template goes last: what it controls it then overrides.
        /// </summary>
        public static void CopySettings(Document src, Document tgt, View s, View t, Func<TsKind, ElementId, ElementId> map, List<string> notes, bool fresh)
        {
            // the template is taken off first, so the view's own settings can be written; it goes back on at the end
            Try(() => t.ViewTemplateId = ElementId.InvalidElementId, null, null);

            Try(() => { if (t.Scale != s.Scale) t.Scale = s.Scale; }, null, null);
            Try(() => t.DetailLevel = s.DetailLevel, null, null);
            Try(() => t.DisplayStyle = s.DisplayStyle, null, null);
            Try(() => t.PartsVisibility = s.PartsVisibility, null, null);
            foreach (BuiltInParameter p in new[]
            {
                BuiltInParameter.VIEW_DISCIPLINE, BuiltInParameter.VIEW_DESCRIPTION, BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE,
            })
                CopyParam(s, t, p);

            if (!(s is View3D) || !((View3D)s).IsPerspective)
            {
                Try(() =>
                {
                    if (s.CropBoxActive && !(s is ViewSection)) t.CropBox = s.CropBox;
                }, null, null);
            }
            Try(() => t.CropBoxActive = s.CropBoxActive, null, null);
            Try(() => t.CropBoxVisible = s.CropBoxVisible, null, null);

            // phase and phase filter, by name
            Try(() =>
            {
                ElementId id = ParamId(s, BuiltInParameter.VIEW_PHASE);
                Element sp = id == null ? null : src.GetElement(id);
                if (sp == null) return;
                Phase tp = TsCore.Of<Phase>(tgt).FirstOrDefault(x => string.Equals(x.Name, sp.Name, StringComparison.OrdinalIgnoreCase));
                if (tp != null) t.get_Parameter(BuiltInParameter.VIEW_PHASE).Set(tp.Id);
                else notes.Add("phase '" + sp.Name + "' not in the target");
            }, null, null);
            Try(() =>
            {
                ElementId id = ParamId(s, BuiltInParameter.VIEW_PHASE_FILTER);
                Element sf = id == null ? null : src.GetElement(id);
                if (sf == null) return;
                PhaseFilter tf = TsCore.Of<PhaseFilter>(tgt).FirstOrDefault(x => string.Equals(x.Name, sf.Name, StringComparison.OrdinalIgnoreCase));
                if (tf != null) t.get_Parameter(BuiltInParameter.VIEW_PHASE_FILTER).Set(tf.Id);
            }, null, null);

            CopyOwnParameters(s, t);
            CopyCategories(src, tgt, s, t, map);
            CopyFilters(s, t, map, notes);

            ElementId template = s.ViewTemplateId;
            if (template != null && !template.Equals(ElementId.InvalidElementId))
            {
                ElementId mapped = map(TsKind.ViewTemplate, template);
                if (mapped.Equals(ElementId.InvalidElementId)) notes.Add("view template not found in the target");
                else Try(() => t.ViewTemplateId = mapped, notes, "view template");
            }
        }

        // ------------------------------------------------------------------
        //  View type, level, view range, name
        // ------------------------------------------------------------------

        /// <summary>The target's view type of the same family and name; else the first of that family (said in the notes).</summary>
        private static ViewFamilyType TargetViewType(Document src, Document tgt, View s, List<string> notes)
        {
            var sv = src.GetElement(s.GetTypeId()) as ViewFamilyType;
            ViewFamily family;
            if (sv != null) family = sv.ViewFamily;
            else
            {
                switch (s.ViewType)
                {
                    case ViewType.ThreeD: family = ViewFamily.ThreeDimensional; break;
                    case ViewType.FloorPlan: family = ViewFamily.FloorPlan; break;
                    case ViewType.CeilingPlan: family = ViewFamily.CeilingPlan; break;
                    case ViewType.EngineeringPlan: family = ViewFamily.StructuralPlan; break;
                    case ViewType.AreaPlan: family = ViewFamily.AreaPlan; break;
                    default: family = ViewFamily.Section; break;
                }
            }
            List<ViewFamilyType> all = TsCore.Of<ViewFamilyType>(tgt).Where(v => v.ViewFamily == family).ToList();
            if (all.Count == 0) return null;
            if (sv != null)
            {
                ViewFamilyType same = all.FirstOrDefault(v => string.Equals(v.Name, sv.Name, StringComparison.OrdinalIgnoreCase));
                if (same != null) return same;
                notes.Add("view type '" + sv.Name + "' not in the target, used '" + all[0].Name + "'");
            }
            return all[0];
        }

        /// <summary>The target's level of the same name; else one at the same height. Throws when there is neither.</summary>
        private static Level TargetLevel(Document tgt, Level sl)
        {
            if (sl == null) throw new InvalidOperationException("the source view has no level");
            List<Level> levels = TsCore.Of<Level>(tgt).ToList();
            Level same = levels.FirstOrDefault(l => string.Equals(l.Name, sl.Name, StringComparison.OrdinalIgnoreCase))
                         ?? levels.FirstOrDefault(l => Math.Abs(l.Elevation - sl.Elevation) < 0.001);
            if (same == null) throw new InvalidOperationException("the target has no level '" + sl.Name + "'");
            return same;
        }

        private static void CopyViewRange(ViewPlan s, ViewPlan t, Document tgt, List<string> notes)
        {
            try
            {
                PlanViewRange sr = s.GetViewRange();
                PlanViewRange tr = t.GetViewRange();
                foreach (PlanViewPlane plane in new[] { PlanViewPlane.TopClipPlane, PlanViewPlane.CutPlane, PlanViewPlane.BottomClipPlane, PlanViewPlane.ViewDepthPlane })
                {
                    ElementId lid = sr.GetLevelId(plane);
                    ElementId mapped = lid;
                    if (lid != null && !lid.Equals(ElementId.InvalidElementId) && !lid.Equals(PlanViewRange.Current) &&
                        !lid.Equals(PlanViewRange.LevelBelow) && !lid.Equals(PlanViewRange.Unlimited))
                    {
                        var sl = s.Document.GetElement(lid) as Level;
                        mapped = sl == null ? PlanViewRange.Current : TargetLevel(tgt, sl).Id;
                    }
                    tr.SetLevelId(plane, mapped);
                    tr.SetOffset(plane, sr.GetOffset(plane));
                }
                t.SetViewRange(tr);
            }
            catch (Exception)
            {
                notes.Add("view range left at the view type's");
            }
        }

        private static void Rename(Document tgt, View v, string name, List<string> notes)
        {
            if (string.IsNullOrEmpty(name) || v.Name == name) return;
            try
            {
                v.Name = name;
            }
            catch (Exception)
            {
                string free = TsCore.FreeName(name, TsCore.Of<View>(tgt).Select(x => x.Name).ToList());
                try
                {
                    v.Name = free;
                    notes.Add("named '" + free + "' (the name was taken)");
                }
                catch (Exception)
                {
                    notes.Add("named '" + v.Name + "' (the name was taken)");
                }
            }
        }

        // ------------------------------------------------------------------
        //  Visibility/graphics: categories and filters
        // ------------------------------------------------------------------

        /// <summary>Every category and subcategory: hidden or shown, and its overrides (patterns found or copied in the target).</summary>
        private static void CopyCategories(Document src, Document tgt, View s, View t, Func<TsKind, ElementId, ElementId> map)
        {
            foreach (Category c in src.Settings.Categories)
            {
                if (c == null) continue;
                Category tc = null;
                try
                {
                    tc = Category.GetCategory(tgt, c.Id);
                }
                catch (Exception)
                {
                }
                if (tc == null) continue;
                CopyCategory(s, t, c.Id, tc.Id, map);
                foreach (Category sub in c.SubCategories)
                {
                    Category tsub = null;
                    foreach (Category x in tc.SubCategories)
                        if (string.Equals(x.Name, sub.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            tsub = x;
                            break;
                        }
                    if (tsub != null) CopyCategory(s, t, sub.Id, tsub.Id, map);
                }
            }
        }

        private static void CopyCategory(View s, View t, ElementId sid, ElementId tid, Func<TsKind, ElementId, ElementId> map)
        {
            try
            {
                if (t.CanCategoryBeHidden(tid))
                {
                    bool hidden = s.GetCategoryHidden(sid);
                    if (t.GetCategoryHidden(tid) != hidden) t.SetCategoryHidden(tid, hidden);
                }
            }
            catch (Exception)
            {
            }
            try
            {
                OverrideGraphicSettings o = s.GetCategoryOverrides(sid);
                if (o != null && !IsPlain(o)) t.SetCategoryOverrides(tid, Remap(o, map));
            }
            catch (Exception)
            {
            }
        }

        private static void CopyFilters(View s, View t, Func<TsKind, ElementId, ElementId> map, List<string> notes)
        {
            IList<ElementId> ordered;
            try
            {
                if (!s.AreGraphicsOverridesAllowed()) return;
                ordered = s.GetOrderedFilters();
            }
            catch (Exception)
            {
                return;
            }
            int lost = 0;
            foreach (ElementId id in ordered)
            {
                try
                {
                    ElementId tid = map(TsKind.Filter, id);
                    if (tid.Equals(ElementId.InvalidElementId))
                    {
                        lost++;
                        continue;
                    }
                    if (!t.IsFilterApplied(tid)) t.AddFilter(tid);
                    t.SetFilterOverrides(tid, Remap(s.GetFilterOverrides(id), map));
                    t.SetFilterVisibility(tid, s.GetFilterVisibility(id));
                    t.SetIsFilterEnabled(tid, s.GetIsFilterEnabled(id));
                }
                catch (Exception)
                {
                    lost++;
                }
            }
            if (lost > 0) notes.Add(lost + " " + TsCore.Plural(lost, "filter", "filters") + " not applied");
        }

        /// <summary>An override with nothing set: writing it would only cost time.</summary>
        private static bool IsPlain(OverrideGraphicSettings o)
        {
            var none = new OverrideGraphicSettings();
            return o.Halftone == none.Halftone && o.Transparency == none.Transparency && o.DetailLevel == none.DetailLevel &&
                   o.ProjectionLineWeight == none.ProjectionLineWeight && o.CutLineWeight == none.CutLineWeight &&
                   !o.ProjectionLineColor.IsValid && !o.CutLineColor.IsValid &&
                   !o.SurfaceForegroundPatternColor.IsValid && !o.SurfaceBackgroundPatternColor.IsValid &&
                   !o.CutForegroundPatternColor.IsValid && !o.CutBackgroundPatternColor.IsValid &&
                   Invalid(o.ProjectionLinePatternId) && Invalid(o.CutLinePatternId) &&
                   Invalid(o.SurfaceForegroundPatternId) && Invalid(o.SurfaceBackgroundPatternId) &&
                   Invalid(o.CutForegroundPatternId) && Invalid(o.CutBackgroundPatternId) &&
                   o.IsSurfaceForegroundPatternVisible && o.IsSurfaceBackgroundPatternVisible &&
                   o.IsCutForegroundPatternVisible && o.IsCutBackgroundPatternVisible;
        }

        private static bool Invalid(ElementId id)
        {
            return id == null || id.Equals(ElementId.InvalidElementId);
        }

        /// <summary>The same overrides with the line and fill pattern ids of the target (found by name, or copied in).</summary>
        private static OverrideGraphicSettings Remap(OverrideGraphicSettings o, Func<TsKind, ElementId, ElementId> map)
        {
            var r = new OverrideGraphicSettings(o);
            Func<ElementId, ElementId> line = id =>
            {
                if (Invalid(id) || id.Equals(LinePatternElement.GetSolidPatternId())) return id;
                return map(TsKind.LinePattern, id);
            };
            Func<ElementId, ElementId> fill = id => Invalid(id) ? id : map(TsKind.FillPattern, id);
            Try(() => r.SetProjectionLinePatternId(line(o.ProjectionLinePatternId)), null, null);
            Try(() => r.SetCutLinePatternId(line(o.CutLinePatternId)), null, null);
            Try(() => r.SetSurfaceForegroundPatternId(fill(o.SurfaceForegroundPatternId)), null, null);
            Try(() => r.SetSurfaceBackgroundPatternId(fill(o.SurfaceBackgroundPatternId)), null, null);
            Try(() => r.SetCutForegroundPatternId(fill(o.CutForegroundPatternId)), null, null);
            Try(() => r.SetCutBackgroundPatternId(fill(o.CutBackgroundPatternId)), null, null);
            return r;
        }

        // ------------------------------------------------------------------
        //  Parameters
        // ------------------------------------------------------------------

        /// <summary>The view's project and shared parameters (text, whole numbers, numbers), e.g. the browser's sub-discipline.</summary>
        private static void CopyOwnParameters(View s, View t)
        {
            foreach (Parameter p in s.Parameters)
            {
                try
                {
                    if (p == null || !p.HasValue || p.IsReadOnly || p.Definition == null) continue;
                    var internalDef = p.Definition as InternalDefinition;
                    if (internalDef != null && internalDef.BuiltInParameter != BuiltInParameter.INVALID) continue;
                    Parameter q = t.LookupParameter(p.Definition.Name);
                    if (q == null || q.IsReadOnly || q.StorageType != p.StorageType) continue;
                    switch (p.StorageType)
                    {
                        case StorageType.String: q.Set(p.AsString() ?? ""); break;
                        case StorageType.Integer: q.Set(p.AsInteger()); break;
                        case StorageType.Double: q.Set(p.AsDouble()); break;
                    }
                }
                catch (Exception)
                {
                }
            }
        }

        private static void CopyParam(View s, View t, BuiltInParameter bip)
        {
            try
            {
                Parameter p = s.get_Parameter(bip);
                Parameter q = t.get_Parameter(bip);
                if (p == null || q == null || q.IsReadOnly || !p.HasValue) return;
                switch (p.StorageType)
                {
                    case StorageType.String: q.Set(p.AsString() ?? ""); break;
                    case StorageType.Integer: q.Set(p.AsInteger()); break;
                    case StorageType.Double: q.Set(p.AsDouble()); break;
                }
            }
            catch (Exception)
            {
            }
        }

        private static ElementId ParamId(View v, BuiltInParameter bip)
        {
            Parameter p = v.get_Parameter(bip);
            return p == null || p.StorageType != StorageType.ElementId ? null : p.AsElementId();
        }

        private static void Try(Action a, List<string> notes, string what)
        {
            try
            {
                a();
            }
            catch (Exception)
            {
                if (notes != null && what != null) notes.Add(what + " not set");
            }
        }
    }
}
