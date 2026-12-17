using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.FamilyThumbnail
{
    /// <summary>What one thumbnail update did.</summary>
    public sealed class FtResult
    {
        public bool Ok;
        public string Path;
        public string Rfa;
        public List<string> Notes = new List<string>();
        public string Family = "";
        public string Category = "";
        public string Override;
        public string ViewName = "";
        public string Message = "";
        public Dictionary<string, string> Applied = new Dictionary<string, string>();
        /// <summary>The view to save the family's own preview image from (SaveWithPreview); null when there is none.</summary>
        public ElementId PreviewViewId;
    }

    /// <summary>Deletes warnings raised while a family is being changed in the background, so no Revit dialog stops a batch.</summary>
    internal sealed class FtQuietWarnings : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
                if (failure.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(failure);
            return FailureProcessingResult.Continue;
        }
    }

    /// <summary>
    /// The Revit side of Family Thumbnail: the thumbnail view, the temporary appearance and the export. The view itself (name,
    /// orientation, lock) is created or updated in one committed transaction. The appearance (display style, detail level,
    /// scale, hidden categories, gradient background) is applied in a second transaction that is ROLLED BACK once the image
    /// has been exported, so the family is left exactly as it was apart from the thumbnail view. Port of ft_revit.py.
    ///
    /// Since 1.6.0 the same appearance is then kept on the tool's own 3D thumbnail view (BakePreview) and that view is made
    /// the family's preview view, so the image Revit stores inside the .rfa (Windows Explorer, Load Family, Family Harvester)
    /// is the clean one, connectors hidden. A 2D family's plan view is the user's working view: it becomes the preview view
    /// but its appearance is still only temporary.
    /// </summary>
    public static class FtRevit
    {
        private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff" };

        /// <summary>Runs one cosmetic step; a failure is recorded and reported in the notes, never raised.</summary>
        public static bool TryStep(string label, Action action, List<string> notes)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception err)
            {
                FtCore.Swallowed(label, err);
                notes.Add(label);
                return false;
            }
        }

        private static ElementId BuiltInCategoryId(string[] names)
        {
            BuiltInCategory? member = FtCore.EnumMember<BuiltInCategory>(names);
            return member.HasValue ? new ElementId(member.Value) : null;
        }

        // ---- family information ------------------------------------------------------------------------

        public sealed class FamilyInfo
        {
            public string Name = "";
            public string Category = "";
            public bool Is2D;
        }

        /// <summary>Name, category name and whether the family is 2D (annotation, detail, profile or title block).</summary>
        public static FamilyInfo InfoOf(Document doc)
        {
            var info = new FamilyInfo { Name = FtCore.SafeFileName(doc.Title) };
            try
            {
                Category category = doc.OwnerFamily.FamilyCategory;
                if (category != null)
                {
                    info.Category = category.Name;
                    try
                    {
                        if (category.CategoryType == CategoryType.Annotation) info.Is2D = true;
                    }
                    catch (Exception err)
                    {
                        FtCore.Swallowed("family_info.CategoryType", err);
                    }
                    long cid = FtCore.Eid(category.Id);
                    foreach (string memberName in FtCore.Categories2D)
                    {
                        BuiltInCategory member;
                        if (Enum.TryParse(memberName, false, out member) && cid == (long)(int)member) info.Is2D = true;
                    }
                }
            }
            catch (Exception err)
            {
                FtCore.Swallowed("family_info", err);
            }
            return info;
        }

        /// <summary>Top-level model and annotation category names of a document, for the override picker.</summary>
        public static List<string> CategoryNames(Document doc)
        {
            var names = new List<string>();
            try
            {
                foreach (Category category in doc.Settings.Categories)
                {
                    try
                    {
                        if (category.Parent == null
                            && (category.CategoryType == CategoryType.Model || category.CategoryType == CategoryType.Annotation))
                            names.Add(category.Name);
                    }
                    catch (Exception err)
                    {
                        FtCore.Swallowed("category_names.item", err);
                    }
                }
            }
            catch (Exception err)
            {
                FtCore.Swallowed("category_names", err);
            }
            return names;
        }

        // ---- the thumbnail view ------------------------------------------------------------------------

        private static View3D FindView3D(Document doc, string name)
        {
            foreach (View3D view in new FilteredElementCollector(doc).OfClass(typeof(View3D)))
            {
                try
                {
                    if (!view.IsTemplate && view.Name == name) return view;
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("find_view3d.item", err);
                }
            }
            return null;
        }

        private static ElementId View3DTypeId(Document doc)
        {
            foreach (ViewFamilyType vft in new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)))
            {
                try
                {
                    if (vft.ViewFamily == ViewFamily.ThreeDimensional) return vft.Id;
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("view3d_type_id.item", err);
                }
            }
            return null;
        }

        /// <summary>Creates or updates the named 3D view: orientation from the View Type, optional lock.</summary>
        public static View3D EnsureThumbnailView(Document doc, FtSettings s, string viewType, List<string> notes)
        {
            string name = s.ViewName.Trim();
            double[] forward, up;
            FtLogic.ViewVectors(viewType, out forward, out up);
            double[] eye = FtLogic.EyePosition(forward, 100.0);
            using (var t = new Transaction(doc, "Family Thumbnail - 3D view"))
            {
                t.Start();
                try
                {
                    View3D view = FindView3D(doc, name);
                    bool created = false;
                    if (view == null)
                    {
                        ElementId typeId = View3DTypeId(doc);
                        if (typeId == null) throw new Exception("This family has no 3D view type to create the thumbnail view from.");
                        view = View3D.CreateIsometric(doc, typeId);
                        try
                        {
                            view.Name = name;
                        }
                        catch (Exception err)
                        {
                            FtCore.Swallowed("ensure_thumbnail_view.rename", err);
                            view.Name = name + " (3D)";
                            notes.Add("view name already used by another kind of view");
                        }
                        created = true;
                    }
                    try
                    {
                        if (view.IsLocked) view.Unlock();
                    }
                    catch (Exception err)
                    {
                        FtCore.Swallowed("ensure_thumbnail_view.unlock", err);
                    }
                    view.SetOrientation(new ViewOrientation3D(new XYZ(eye[0], eye[1], eye[2]), new XYZ(up[0], up[1], up[2]),
                        new XYZ(forward[0], forward[1], forward[2])));
                    if (s.LockOrientation)
                    {
                        View3D locked = view;
                        TryStep("orientation could not be locked", () => locked.SaveOrientationAndLock(), notes);
                    }
                    t.Commit();
                    FtCore.Log("thumbnail view '" + view.Name + "' " + (created ? "created" : "updated"));
                    return view;
                }
                catch
                {
                    if (t.GetStatus() == TransactionStatus.Started)
                    {
                        try
                        {
                            t.RollBack();
                        }
                        catch (Exception err)
                        {
                            FtCore.Swallowed("ensure_thumbnail_view.rollback", err);
                        }
                    }
                    throw;
                }
            }
        }

        /// <summary>2D families (detail, annotation, profile): the family's own plan view.</summary>
        public static ViewPlan PickPlanView(Document doc, UIDocument uidoc)
        {
            try
            {
                var active = uidoc == null ? null : uidoc.ActiveView as ViewPlan;
                if (active != null && !active.IsTemplate) return active;
            }
            catch (Exception err)
            {
                FtCore.Swallowed("pick_plan_view.active", err);
            }
            ViewPlan first = null;
            foreach (ViewPlan view in new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)))
            {
                try
                {
                    if (view.IsTemplate) continue;
                    if (first == null) first = view;
                    if (view.Name == "Ref. Level") return view;
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("pick_plan_view.item", err);
                }
            }
            return first;
        }

        /// <summary>
        /// Makes the view current and zooms to fit, so Revit's own thumbnail (taken from the active view) matches. A batch run
        /// works on family documents that are not open on screen: nothing to activate.
        /// </summary>
        public static void Activate(UIDocument uidoc, View view, List<string> notes)
        {
            if (uidoc == null) return;
            try
            {
                if (FtCore.Eid(uidoc.ActiveView.Id) != FtCore.Eid(view.Id))
                {
                    try
                    {
                        uidoc.ActiveView = view;
                    }
                    catch (Exception err)
                    {
                        FtCore.Swallowed("activate.ActiveView", err);
                        uidoc.RequestViewChange(view);
                    }
                }
            }
            catch (Exception err)
            {
                FtCore.Swallowed("activate", err);
                notes.Add("could not switch to the thumbnail view");
                return;
            }
            try
            {
                foreach (UIView uiView in uidoc.GetOpenUIViews())
                    if (FtCore.Eid(uiView.ViewId) == FtCore.Eid(view.Id)) uiView.ZoomToFit();
            }
            catch (Exception err)
            {
                FtCore.Swallowed("activate.ZoomToFit", err);
            }
        }

        // ---- temporary appearance ----------------------------------------------------------------------

        /// <summary>
        /// View.HideElements does nothing in a family document (Revit API reference: "elements cannot be hidden in Revit
        /// family documents", and it raises no error), which is why thumbnails kept their connectors. So in a family the
        /// elements are only gathered here, into pending, and HideInFamilyView hides them all in one go.
        /// </summary>
        private static void HideElements(Document doc, View view, IEnumerable<ElementId> ids, string label, List<string> notes,
            List<ElementId> pending)
        {
            var hideable = new List<ElementId>();
            int refused = 0;
            foreach (ElementId id in ids)
            {
                try
                {
                    Element element = doc.GetElement(id);
                    if (element == null) continue;
                    if (element.CanBeHidden(view)) hideable.Add(id);
                    else refused++;
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("hide_elements.item", err);
                }
            }
            string tail = refused > 0 ? " (" + refused + " cannot be hidden)" : "";
            if (doc.IsFamilyDocument && pending != null)
            {
                foreach (ElementId id in hideable)
                    if (!pending.Exists(p => FtCore.Eid(p) == FtCore.Eid(id))) pending.Add(id);
                FtCore.Log("to hide: " + hideable.Count + " " + label + tail);
                return;
            }
            if (hideable.Count > 0) TryStep("could not hide " + label, () => view.HideElements(hideable), notes);
            FtCore.Log("hid " + hideable.Count + " " + label + tail);
        }

        private static int CountHidden(Document doc, View view, List<ElementId> ids)
        {
            int hidden = 0;
            foreach (ElementId id in ids)
            {
                try
                {
                    Element element = doc.GetElement(id);
                    if (element != null && element.IsHidden(view)) hidden++;
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("count_hidden.item", err);
                }
            }
            return hidden;
        }

        /// <summary>
        /// The family editor's own "Hide in View", done through the only door the API leaves open in a family: hide the
        /// elements temporarily, then apply the temporary hide to the view (Apply Hide/Isolate to View), which makes it
        /// permanent and so saved with the family and used for its preview image. If Revit will not make it permanent the
        /// temporary hide is left on, which the image export and the preview drawn at the save can still use. Every step is
        /// logged with what Revit reports afterwards.
        /// </summary>
        private static void HideInFamilyView(Document doc, View view, List<ElementId> ids, List<string> notes)
        {
            if (ids.Count == 0)
            {
                FtCore.Log("hide in view: nothing to hide");
                return;
            }
            try
            {
                view.HideElementsTemporary(ids);
                doc.Regenerate();
                bool temporary = view.IsTemporaryHideIsolateActive();
                bool applied = false;
                try
                {
                    view.ConvertTemporaryHideIsolateToPermanent();
                    doc.Regenerate();
                    applied = true;
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("hide_in_family_view.apply", err);
                }
                int hidden = CountHidden(doc, view, ids);
                FtCore.Log("hide in view: " + ids.Count + " element(s) hidden temporarily (mode on: " + temporary + "), applied to the view: "
                           + applied + ", Revit now reports " + hidden + " of " + ids.Count + " hidden");
                if (hidden >= ids.Count) return;

                // not (all) permanent: keep them out of the picture with the temporary hide
                var left = new List<ElementId>();
                foreach (ElementId id in ids)
                {
                    Element element = doc.GetElement(id);
                    if (element != null && !element.IsHidden(view)) left.Add(id);
                }
                if (left.Count == 0) return;
                view.HideElementsTemporary(left);
                doc.Regenerate();
                FtCore.Log("hide in view: " + left.Count + " element(s) left temporarily hidden (mode on: " + view.IsTemporaryHideIsolateActive() + ")");
            }
            catch (Exception err)
            {
                FtCore.Swallowed("hide_in_family_view", err);
                notes.Add("could not hide connectors and other clutter in the thumbnail view");
            }
        }

        internal static List<ElementId> VoidIds(Document doc)
        {
            var ids = new List<ElementId>();
            var forms = new List<Type> { typeof(Extrusion), typeof(Blend), typeof(Revolution), typeof(Sweep), typeof(SweptBlend) };
            foreach (Type formClass in forms)
            {
                foreach (Element element in new FilteredElementCollector(doc).OfClass(formClass))
                {
                    try
                    {
                        var form = element as GenericForm;
                        if (form != null && !form.IsSolid) ids.Add(form.Id);
                    }
                    catch (Exception err)
                    {
                        FtCore.Swallowed("void_ids.item", err);
                    }
                }
            }
            return ids;
        }

        internal static List<ElementId> HostIds(Document doc)
        {
            var categories = new List<BuiltInCategory>();
            foreach (string name in FtCore.HostCategoryNames)
            {
                BuiltInCategory member;
                if (Enum.TryParse(name, false, out member)) categories.Add(member);
            }
            var ids = new List<ElementId>();
            if (categories.Count == 0) return ids;
            foreach (Element element in new FilteredElementCollector(doc)
                         .WherePasses(new ElementMulticategoryFilter(categories)).WhereElementIsNotElementType())
                ids.Add(element.Id);
            return ids;
        }

        private static List<ElementId> ImportIds(Document doc)
        {
            var ids = new List<ElementId>();
            foreach (Element element in new FilteredElementCollector(doc).OfClass(typeof(ImportInstance))) ids.Add(element.Id);
            return ids;
        }

        /// <summary>The light source of a lighting family: the element in the Light Source subcategory.</summary>
        internal static List<ElementId> LightSourceIds(Document doc)
        {
            var ids = new List<ElementId>();
            try
            {
                BuiltInCategory? category = FtCore.EnumMember<BuiltInCategory>(FtCore.LightSourceCategoryNames);
                if (!category.HasValue) return ids;
                foreach (Element element in new FilteredElementCollector(doc).OfCategory(category.Value).WhereElementIsNotElementType())
                    ids.Add(element.Id);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("light_source_ids", err);
            }
            return ids;
        }

        internal static List<ElementId> ConnectorIds(Document doc)
        {
            var ids = new List<ElementId>();
            try
            {
                foreach (Element element in new FilteredElementCollector(doc).OfClass(typeof(ConnectorElement))) ids.Add(element.Id);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("connector_ids", err);
            }
            return ids;
        }

        /// <summary>
        /// What else can spoil a 3D thumbnail: a section box or crop cutting the family, a temporary hide / isolate left on,
        /// and (when every annotation switch in Settings is on) any annotation category the switches do not name, such as levels.
        /// Cosmetic: a refusal is logged, never reported.
        /// </summary>
        private static void TidyView3D(View3D view, FtSettings s)
        {
            try
            {
                if (view.IsSectionBoxActive) view.IsSectionBoxActive = false;
            }
            catch (Exception err)
            {
                FtCore.Swallowed("tidy_view.section_box", err);
            }
            try
            {
                if (view.CropBoxActive) view.CropBoxActive = false;
            }
            catch (Exception err)
            {
                FtCore.Swallowed("tidy_view.crop", err);
            }
            try
            {
                if (view.IsTemporaryHideIsolateActive()) view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("tidy_view.temporary_hide", err);
            }
            if (!s.HidesAllAnnotation()) return;
            try
            {
                if (!view.AreAnnotationCategoriesHidden) view.AreAnnotationCategoriesHidden = true;
            }
            catch (Exception err)
            {
                FtCore.Swallowed("tidy_view.annotation_categories", err);
            }
        }

        /// <summary>Hides one category (the first member name this release has) and records what happened for the debug log.</summary>
        private static void HideCategory(View view, string[] names, List<string> notes, List<string> log)
        {
            ElementId categoryId = BuiltInCategoryId(names);
            if (categoryId == null)
            {
                log.Add(names[0] + " not in this release");
                return;
            }
            string name = FtCore.EnumMember<BuiltInCategory>(names).ToString();
            try
            {
                if (!view.CanCategoryBeHidden(categoryId)) log.Add(name + " cannot be hidden here");
                else if (view.GetCategoryHidden(categoryId)) log.Add(name + " already hidden");
                else
                {
                    view.SetCategoryHidden(categoryId, true);
                    log.Add(name + " hidden");
                }
            }
            catch (Exception err)
            {
                FtCore.Swallowed("hide category " + name, err);
                log.Add(name + " failed");
                notes.Add("could not hide " + name);
            }
        }

        private static string ShortName(string className)
        {
            return className.Substring(className.LastIndexOf('.') + 1) + " elements";
        }

        /// <summary>Every element of a Revit API class given by name; none when this release has no such class.</summary>
        private static List<ElementId> IdsOfClass(Document doc, string className)
        {
            var ids = new List<ElementId>();
            try
            {
                Type type = typeof(Element).Assembly.GetType(className, false);
                if (type == null || !typeof(Element).IsAssignableFrom(type)) return ids;
                foreach (Element element in new FilteredElementCollector(doc).OfClass(type)) ids.Add(element.Id);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("ids_of_class " + className, err);
            }
            return ids;
        }

        private static List<ElementId> ReferenceLineIds(Document doc)
        {
            var ids = new List<ElementId>();
            try
            {
                foreach (Element element in new FilteredElementCollector(doc).OfClass(typeof(CurveElement)))
                {
                    var curve = element as ModelCurve;
                    if (curve != null && curve.IsReferenceLine) ids.Add(element.Id);
                }
            }
            catch (Exception err)
            {
                FtCore.Swallowed("reference_line_ids", err);
            }
            return ids;
        }

        /// <summary>What the view is showing, counted by class and category, for the debug log.</summary>
        private static string Census(Document doc, View view)
        {
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (Element element in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType())
            {
                string category = "";
                try { category = element.Category == null ? "no category" : element.Category.Name; }
                catch (Exception) { category = "?"; }
                string key = element.GetType().Name + " [" + category + "]";
                int n;
                counts.TryGetValue(key, out n);
                counts[key] = n + 1;
            }
            var parts = new List<string>();
            foreach (KeyValuePair<string, int> pair in counts) parts.Add(pair.Key + " x" + pair.Value);
            return parts.Count == 0 ? "nothing" : string.Join(", ", parts.ToArray());
        }

        /// <summary>True for what never belongs in a thumbnail whatever its category says.</summary>
        private static bool IsClutter(Element element)
        {
            if (element is ConnectorElement || element is ReferencePlane || element is ReferencePoint || element is Dimension
                || element is TextNote || element is Level || element is Grid) return true;
            string name = element.GetType().Name;
            if (name == "Control" || name == "SpatialElementCalculationLocation" || name == "SpatialElementCalculationPoint"
                || name == "SpatialElementFromToCalculationPoints") return true;
            var curve = element as ModelCurve;
            if (curve != null && curve.IsReferenceLine) return true;
            Category category = element.Category;
            if (category == null) return false; // unknown: listed in the log, left alone
            return category.CategoryType != CategoryType.Model;
        }

        /// <summary>
        /// The last pass, when every annotation switch in Settings is on: whatever the view still shows that is not model
        /// geometry (anything in an annotation or internal category, connectors, controls, calculation points, reference
        /// elements) is hidden one by one. The debug log gets what the view showed before and what it shows after, so a
        /// thumbnail that is still cluttered can be traced to the element that is drawing.
        /// </summary>
        private static void SweepClutter(Document doc, View view, FtSettings s, List<string> notes, List<ElementId> pending)
        {
            try
            {
                doc.Regenerate();
                FtCore.Log("view shows: " + Census(doc, view));
                if (!s.HidesAllAnnotation()) return;
                var ids = new List<ElementId>();
                foreach (Element element in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType())
                {
                    try
                    {
                        if (IsClutter(element)) ids.Add(element.Id);
                    }
                    catch (Exception err)
                    {
                        FtCore.Swallowed("sweep_clutter.item", err);
                    }
                }
                if (ids.Count > 0) HideElements(doc, view, ids, "non-model elements the view shows", notes, pending);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("sweep_clutter", err);
            }
        }

        /// <summary>Everything here happens inside the caller's transaction: rolled back after the export, kept by BakePreview.</summary>
        public static void ApplyAppearance(Document doc, View view, FtSettings s, FtAppearance appearance, bool is3d, List<string> notes)
        {
            try
            {
                if (FtCore.Eid(view.ViewTemplateId) != FtCore.Eid(ElementId.InvalidElementId)) view.ViewTemplateId = ElementId.InvalidElementId;
            }
            catch (Exception err)
            {
                FtCore.Swallowed("apply_appearance.template", err);
            }

            string[] styleNames;
            if (!FtCore.StyleEnum.TryGetValue(appearance.Style ?? "", out styleNames)) styleNames = Array.Empty<string>();
            DisplayStyle? style = FtCore.EnumMember<DisplayStyle>(styleNames);
            if (style.HasValue) TryStep("display style not applied", () => view.DisplayStyle = style.Value, notes);
            ViewDetailLevel? detail = FtCore.EnumMember<ViewDetailLevel>(appearance.Detail ?? "");
            if (detail.HasValue) TryStep("detail level not applied", () => view.DetailLevel = detail.Value, notes);
            TryStep("view scale not applied", () => view.Scale = appearance.Scale, notes);
            TryStep("crop region not hidden", () => view.CropBoxVisible = false, notes);

            // first, so a temporary hide left on by someone is cleared before this run sets its own
            var view3d = view as View3D;
            if (is3d && view3d != null) TidyView3D(view3d, s);

            var pending = new List<ElementId>();
            var categoryLog = new List<string>();
            foreach (KeyValuePair<string, string[]> rule in FtCore.HideRules)
                if (s.HideFlag(rule.Key)) HideCategory(view, rule.Value, notes, categoryLog);
            foreach (KeyValuePair<string, string[]> rule in FtCore.ExtraHideCategories)
            {
                if (!s.HideFlag(rule.Key)) continue;
                foreach (string name in rule.Value) HideCategory(view, new[] { name }, notes, categoryLog);
            }
            FtCore.Log("categories: " + string.Join(", ", categoryLog.ToArray()));

            // The same things again one by one: a category that cannot be switched off in a family view (flip controls, the
            // room calculation point) still has elements that can be hidden.
            foreach (KeyValuePair<string, string> rule in FtCore.HideClasses)
                if (s.HideFlag(rule.Key)) HideElements(doc, view, IdsOfClass(doc, rule.Value), ShortName(rule.Value), notes, pending);
            if (s.HideRefLines) HideElements(doc, view, ReferenceLineIds(doc), "reference lines", notes, pending);

            if (s.HideVoids) HideElements(doc, view, VoidIds(doc), "void elements", notes, pending);
            if (s.HideHost) HideElements(doc, view, HostIds(doc), "host elements", notes, pending);
            if (s.HideImported) HideElements(doc, view, ImportIds(doc), "imported elements", notes, pending);
            // Connectors have no category switch in a family view: element by element is the only way.
            if (s.HideConnectors) HideElements(doc, view, ConnectorIds(doc), "connectors", notes, pending);
            // The light source is model geometry to Revit, so the sweep below leaves it: its subcategory is switched off
            // above and the element itself is hidden here.
            if (s.HideLightSource) HideElements(doc, view, LightSourceIds(doc), "light source", notes, pending);

            if (is3d && view3d != null) SweepClutter(doc, view, s, notes, pending);
            if (doc.IsFamilyDocument)
            {
                HideInFamilyView(doc, view, pending, notes);
                if (is3d && view3d != null)
                {
                    try { FtCore.Log("view shows after the hide: " + Census(doc, view)); }
                    catch (Exception err) { FtCore.Swallowed("apply_appearance.census", err); }
                }
            }
            if (s.Gradient && is3d && view3d != null)
            {
                int sr, sg, sb, hr, hg, hb, gr, gg, gb;
                if (!FtLogic.ParseHex(s.GradSky, out sr, out sg, out sb)) { sr = sg = sb = 255; }
                if (!FtLogic.ParseHex(s.GradHorizon, out hr, out hg, out hb)) { hr = hg = hb = 255; }
                if (!FtLogic.ParseHex(s.GradGround, out gr, out gg, out gb)) { gr = gg = gb = 255; }
                TryStep("gradient background not applied", () =>
                {
                    ViewDisplayBackground background = ViewDisplayBackground.CreateGradient(
                        new Color((byte)sr, (byte)sg, (byte)sb), new Color((byte)hr, (byte)hg, (byte)hb), new Color((byte)gr, (byte)gg, (byte)gb));
                    view3d.SetBackground(background);
                }, notes);
            }
            else if (s.WhiteBackground && is3d && view3d != null)
            {
                // The view's own background, so the image does not depend on the colour of Revit's canvas (dark theme).
                TryStep("white background not applied", () =>
                {
                    var white = new Color(255, 255, 255);
                    view3d.SetBackground(ViewDisplayBackground.CreateGradient(white, white, white));
                }, notes);
            }
            doc.Regenerate();
        }

        // ---- export ------------------------------------------------------------------------------------

        public static void ExportView(Document doc, View view, string folder, int pixelSize)
        {
            var options = new ImageExportOptions
            {
                ExportRange = ExportRange.SetOfViews,
                FilePath = System.IO.Path.Combine(folder, "thumb"),
                ZoomType = ZoomFitType.FitToPage,
                PixelSize = pixelSize,
                FitDirection = FitDirectionType.Horizontal,
                ImageResolution = ImageResolution.DPI_150,
                HLRandWFViewsFileType = ImageFileType.PNG,
                ShadowViewsFileType = ImageFileType.PNG,
            };
            options.SetViewsAndSheets(new List<ElementId> { view.Id });
            // A view of a document opened in the background has never been drawn: until its outline is asked for, ExportImage
            // ignores what is hidden in it (temporary hides included). Autodesk's REVIT-232472.
            try { BoundingBoxUV drawn = view.Outline; }
            catch (Exception err) { FtCore.Swallowed("export_view.outline", err); }
            doc.ExportImage(options);
        }

        /// <summary>
        /// A PNG of a view as it stands, cropped and sized like a thumbnail (Family Harvester's catalogue image: the preview
        /// Revit stores inside a family is fixed at 128 px and the API has no size for it, so a sharper one is a file of its
        /// own). The view is the thumbnail view after BakePreview, which already carries the clean appearance. Throws when
        /// Revit writes no image. False when the image has nothing on it (a blank view); mode is FtImage's ("square", "resize"),
        /// the settings' own when not given.
        /// </summary>
        public static bool ExportViewPng(Document doc, ElementId viewId, FtSettings s, int size, string destination, string mode = null, int exportPixels = 0)
        {
            var view = doc.GetElement(viewId) as View;
            if (view == null) throw new Exception("The thumbnail view was not found.");
            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "revobim_ft_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                ExportView(doc, view, tempDir, exportPixels > 0 ? exportPixels : Math.Min(4096, size * 2)); // exported large, scaled down for a crisp result
                string raw = ExportedFile(tempDir);
                if (raw == null) throw new Exception("Revit did not write an image file.");
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination));
                if (File.Exists(destination)) File.Delete(destination);
                try
                {
                    return FtImage.Process(raw, destination, size, mode ?? s.FitMode, "PNG");
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("export_view_png.process", err);
                    File.Copy(raw, destination, true); // not cropped, still an image
                    return true;
                }
            }
            finally
            {
                DeleteFolder(tempDir);
            }
        }

        /// <summary>A void API call is not evidence: find the file that actually landed.</summary>
        private static string ExportedFile(string folder)
        {
            string best = null;
            long bestSize = -1;
            foreach (string path in Directory.GetFiles(folder))
            {
                if (Array.IndexOf(ImageExtensions, System.IO.Path.GetExtension(path).ToLowerInvariant()) < 0) continue;
                long size = new FileInfo(path).Length;
                if (size > bestSize)
                {
                    best = path;
                    bestSize = size;
                }
            }
            return bestSize > 0 ? best : null;
        }

        private static void DeleteFolder(string folder)
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Applies the appearance, exports, rolls the appearance back. Returns the raw exported file and its temp folder.</summary>
        public static string ExportWithTemporaryAppearance(Document doc, View view, FtSettings s, FtAppearance appearance, bool is3d,
            List<string> notes, out string tempDir)
        {
            tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "revobim_ft_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            int pixelSize = Math.Min(4096, s.ImageSize * 2); // exported large, scaled down for a crisp result
            using (var t = new Transaction(doc, "Family Thumbnail - temporary appearance"))
            {
                t.Start();
                try
                {
                    ApplyAppearance(doc, view, s, appearance, is3d, notes);
                    ExportView(doc, view, tempDir, pixelSize);
                }
                finally
                {
                    if (t.GetStatus() == TransactionStatus.Started)
                    {
                        try
                        {
                            t.RollBack();
                        }
                        catch (Exception err)
                        {
                            FtCore.Swallowed("export_with_temporary_appearance.rollback", err);
                        }
                    }
                }
            }
            string raw = ExportedFile(tempDir);
            if (raw == null)
            {
                DeleteFolder(tempDir);
                throw new Exception("Revit did not write an image file.");
            }
            return raw;
        }

        /// <summary>Crops and resizes the raw export and saves it as family name + extension in the export folder.</summary>
        public static string FinishImage(string rawPath, FtSettings s, string familyName, List<string> notes, string categoryName)
        {
            string folder = FtCore.OutputFolder(s, categoryName);
            Directory.CreateDirectory(folder);
            string extension = string.Equals(s.ImageFormat, "JPG", StringComparison.OrdinalIgnoreCase) ? ".jpg" : ".png";
            string destination = System.IO.Path.Combine(folder, familyName + extension);
            if (File.Exists(destination)) File.Delete(destination);
            try
            {
                FtImage.Process(rawPath, destination, s.ImageSize, s.FitMode, s.ImageFormat);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("finish_image.process", err);
                notes.Add("image could not be cropped, saved as exported");
                destination = System.IO.Path.Combine(folder, familyName + ".png");
                File.Copy(rawPath, destination, true);
            }
            if (!File.Exists(destination) || new FileInfo(destination).Length == 0)
                throw new Exception("The thumbnail was not written to " + folder);
            return destination;
        }

        // ---- the whole run -----------------------------------------------------------------------------

        /// <summary>Update Current: the family open on screen.</summary>
        public static FtResult RunUpdate(UIApplication uiapp, FtSettings s)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            return UpdateDocument(uidoc.Document, uidoc, s);
        }

        /// <summary>
        /// Keeps the appearance on the tool's own 3D thumbnail view and makes the view the family's preview view, so the image
        /// stored in the .rfa on the next save is the clean thumbnail. A 2D family's plan view only becomes the preview view.
        /// Returns the view id for SaveWithPreview. Never throws: a failure is a note.
        /// </summary>
        public static ElementId BakePreview(Document doc, View view, FtSettings s, FtAppearance appearance, bool is3d, List<string> notes)
        {
            if (view == null) return null;
            using (var t = new Transaction(doc, "Family Thumbnail - preview view"))
            {
                try
                {
                    t.Start();
                    FailureHandlingOptions failures = t.GetFailureHandlingOptions();
                    failures.SetFailuresPreprocessor(new FtQuietWarnings());
                    t.SetFailureHandlingOptions(failures);
                    if (is3d && view is View3D) ApplyAppearance(doc, view, s, appearance, true, notes);
                    try
                    {
                        DocumentPreviewSettings preview = doc.GetDocumentPreviewSettings();
                        if (preview.IsViewIdValidForPreview(view.Id) && FtCore.Eid(preview.PreviewViewId) != FtCore.Eid(view.Id))
                            preview.PreviewViewId = view.Id;
                    }
                    catch (Exception err)
                    {
                        FtCore.Swallowed("bake_preview.preview_view", err);
                    }
                    if (t.Commit() != TransactionStatus.Committed) notes.Add("thumbnail view appearance was not kept");
                    else FtCore.Log("preview view '" + view.Name + "' " + (is3d ? "styled and set" : "set"));
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("bake_preview", err);
                    notes.Add("thumbnail view appearance was not kept");
                    try
                    {
                        if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                    }
                    catch (Exception err2)
                    {
                        FtCore.Swallowed("bake_preview.rollback", err2);
                    }
                }
            }
            return view.Id;
        }

        /// <summary>
        /// Saves a family with the given view as its stored preview image. The view of a family opened in the background has
        /// never been drawn, so Revit is told to draw it for this save; without that the preview can be saved blank or stale.
        /// </summary>
        public static void SaveWithPreview(Document doc, string path, ElementId previewViewId, bool compact)
        {
            var options = new SaveAsOptions { OverwriteExistingFile = true, MaximumBackups = 1, Compact = compact };
            if (previewViewId != null && FtCore.Eid(previewViewId) != FtCore.Eid(ElementId.InvalidElementId))
            {
                try
                {
                    DocumentPreviewSettings preview = doc.GetDocumentPreviewSettings();
                    if (preview.IsViewIdValidForPreview(previewViewId))
                    {
                        options.PreviewViewId = previewViewId;
                        preview.ForceViewUpdate(true); // applies to this one save
                    }
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("save_with_preview.settings", err);
                }
            }
            doc.SaveAs(path, options);
        }

        /// <summary>
        /// Fills the parameters (if enabled), creates or updates the view, applies the appearance temporarily and exports, then
        /// keeps the appearance on the thumbnail view as the family's preview. uidoc is null for a family opened in the
        /// background by the batch run or by Family Harvester. fixedRevision, when given, is written as the revision instead of
        /// the next step up (Family Harvester keeps the version numbers in its manifest).
        /// </summary>
        public static FtResult UpdateDocument(Document doc, UIDocument uidoc, FtSettings s, string fixedRevision = null)
        {
            FamilyInfo info = InfoOf(doc);
            bool is3d = !info.Is2D;
            FtAppearance appearance = s.ResolveAppearance(info.Category, is3d);
            var result = new FtResult { Family = info.Name, Category = info.Category, Override = appearance.Override };
            List<string> notes = result.Notes;
            View previousView = uidoc == null ? null : uidoc.ActiveView;
            if (s.FillParams)
            {
                try
                {
                    result.Applied = FillParameters(doc, s, notes, fixedRevision);
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("update_document.fill_parameters", err);
                    notes.Add("family parameters were not filled in");
                }
            }
            FtCore.Log("family '" + info.Name + "' category '" + info.Category + "' 3D=" + is3d + " appearance=" + appearance.ViewType + " / "
                       + appearance.Style + " / " + appearance.Detail + " / 1:" + appearance.Scale
                       + (appearance.Override == null ? "" : " (override " + appearance.Override + ")"));

            View view;
            if (is3d) view = EnsureThumbnailView(doc, s, appearance.ViewType, notes);
            else
            {
                view = PickPlanView(doc, uidoc);
                if (view == null)
                {
                    result.Message = "This 2D family has no plan view to take a thumbnail from.";
                    return result;
                }
            }
            result.ViewName = view.Name;
            Activate(uidoc, view, notes);

            if (!s.ExportImages)
            {
                result.PreviewViewId = BakePreview(doc, view, s, appearance, is3d, notes);
                result.Ok = true;
                result.Message = "Thumbnail view updated.";
                return result;
            }

            string tempDir;
            string raw = ExportWithTemporaryAppearance(doc, view, s, appearance, is3d, notes, out tempDir);
            try
            {
                result.Path = FinishImage(raw, s, info.Name, notes, info.Category);
                result.Ok = true;
            }
            finally
            {
                DeleteFolder(tempDir);
            }
            result.PreviewViewId = BakePreview(doc, view, s, appearance, is3d, notes);

            if (uidoc != null && !s.LeaveOpen && previousView != null)
            {
                try
                {
                    uidoc.ActiveView = previousView;
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("run_update.restore_view", err);
                }
            }
            return result;
        }

        // ---- family parameters: creator, revision, date (text shared parameters chosen in Settings) ----

        /// <summary>Plain text parameter. Multiline text is a different type and is not offered.</summary>
        private static bool IsTextDefinition(Definition defn)
        {
            try
            {
                return defn.GetDataType() == SpecTypeId.String.Text;
            }
            catch (Exception err)
            {
                FtCore.Swallowed("is_text_definition", err);
                return false;
            }
        }

        /// <summary>
        /// Points Revit at the shared parameter file and reads its text definitions. restore() puts Revit's own shared
        /// parameter file back and must be called once the definitions have been used (a family needs them while it is being
        /// given a parameter).
        /// </summary>
        private static Dictionary<string, ExternalDefinition> OpenShared(Application app, string path, out string note, out Action restore)
        {
            string original = "";
            try
            {
                original = app.SharedParametersFilename ?? "";
            }
            catch (Exception err)
            {
                FtCore.Swallowed("open_shared.original", err);
            }
            string originalCopy = original;
            restore = () =>
            {
                try
                {
                    app.SharedParametersFilename = originalCopy;
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("open_shared.restore", err);
                }
            };
            var found = new Dictionary<string, ExternalDefinition>();
            note = "";
            try
            {
                app.SharedParametersFilename = path;
                DefinitionFile file = app.OpenSharedParameterFile();
                if (file == null) note = "The shared parameter file could not be opened: " + path;
                else
                {
                    foreach (DefinitionGroup group in file.Groups)
                        foreach (Definition defn in group.Definitions)
                        {
                            var external = defn as ExternalDefinition;
                            if (external != null && IsTextDefinition(defn)) found[defn.Name] = external;
                        }
                    if (found.Count == 0) note = "The shared parameter file has no text parameters: " + path;
                }
            }
            catch (Exception err)
            {
                FtCore.Swallowed("open_shared.read", err);
                note = "The shared parameter file could not be read: " + path;
            }
            return found;
        }

        /// <summary>The text parameter names of a shared parameter file, and a one-line note, for the Settings window. Revit's own file setting is left as it was.</summary>
        public static List<string> SharedDefinitions(Application app, string path, out string note)
        {
            string openNote;
            Action restore;
            Dictionary<string, ExternalDefinition> found = OpenShared(app, path, out openNote, out restore);
            restore();
            bool isDefault = string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(FtCore.BundledSharedFile()),
                StringComparison.OrdinalIgnoreCase);
            string where = isDefault ? "built-in file" : path;
            note = openNote.Length > 0 ? openNote : found.Count + " text parameters from the " + where;
            return new List<string>(found.Keys);
        }

        private static FamilyParameter FindFamilyParameter(FamilyManager fm, string name)
        {
            foreach (FamilyParameter parameter in fm.Parameters)
            {
                try
                {
                    if (parameter.Definition.Name == name) return parameter;
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("find_family_parameter.item", err);
                }
            }
            return null;
        }

        private static string CurrentText(FamilyManager fm, FamilyParameter parameter)
        {
            try
            {
                FamilyType current = fm.CurrentType;
                if (current != null) return current.AsString(parameter);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("current_text", err);
            }
            return null;
        }

        /// <summary>Sets the value on every family type (a family with no types has just the one current set).</summary>
        private static void SetTextEverywhere(FamilyManager fm, FamilyParameter parameter, string value)
        {
            var types = new List<FamilyType>();
            foreach (FamilyType type in fm.Types) types.Add(type);
            if (types.Count == 0)
            {
                fm.Set(parameter, value);
                return;
            }
            FamilyType original = fm.CurrentType;
            foreach (FamilyType type in types)
            {
                fm.CurrentType = type;
                fm.Set(parameter, value);
            }
            if (original != null) fm.CurrentType = original;
        }

        /// <summary>
        /// Creator, revision (next MAJOR.MINOR.PATCH) and date (YYYY-MM-DD) into the three parameters chosen in Settings. A
        /// parameter the family lacks is added (Identity Data) from the chosen shared parameter file, the built-in
        /// BIM_Family_Parameters.txt unless Settings names another. Returns the values written, by parameter name, so the batch
        /// run can repeat them on the project's loaded types.
        /// </summary>
        public static Dictionary<string, string> FillParameters(Document doc, FtSettings s, List<string> notes, string fixedRevision = null)
        {
            var applied = new Dictionary<string, string>();
            if (!doc.IsFamilyDocument) return applied;
            FamilyManager fm = doc.FamilyManager;
            DateTime today = DateTime.Today;
            string creator = s.CreatorValue.Trim().Length > 0 ? s.CreatorValue.Trim() : doc.Application.Username;
            bool isDefault;
            string fileNote;
            string filePath = FtCore.ResolveSharedFile(s, out isDefault, out fileNote);
            if (fileNote.Length > 0) notes.Add(fileNote);
            Dictionary<string, ExternalDefinition> opened = null; // read lazily, only if a parameter is missing from the family
            Action restore = null;
            using (var t = new Transaction(doc, "Family Thumbnail - parameters"))
            {
                t.Start();
                try
                {
                    var plan = new[]
                    {
                        new KeyValuePair<string, string>(s.ParamCreator, ""),
                        new KeyValuePair<string, string>(s.ParamRevision, "revision"),
                        new KeyValuePair<string, string>(s.ParamDate, "date"),
                    };
                    foreach (KeyValuePair<string, string> item in plan)
                    {
                        string name = (item.Key ?? "").Trim();
                        if (name.Length == 0) continue;
                        FamilyParameter parameter = FindFamilyParameter(fm, name);
                        string existing = null;
                        if (parameter == null)
                        {
                            if (opened == null)
                            {
                                string openNote;
                                opened = OpenShared(doc.Application, filePath, out openNote, out restore);
                                if (openNote.Length > 0) notes.Add(openNote);
                            }
                            ExternalDefinition defn;
                            if (!opened.TryGetValue(name, out defn))
                            {
                                notes.Add(name + " is not in the family or the shared parameter file");
                                continue;
                            }
                            parameter = fm.AddParameter(defn, GroupTypeId.IdentityData, false);
                        }
                        else existing = CurrentText(fm, parameter);
                        try
                        {
                            if (parameter.StorageType != StorageType.String || parameter.IsReadOnly)
                            {
                                notes.Add(name + " is not an editable text parameter");
                                continue;
                            }
                            if (!string.IsNullOrEmpty(parameter.Formula))
                            {
                                notes.Add(name + " is driven by a formula");
                                continue;
                            }
                        }
                        catch (Exception err)
                        {
                            FtCore.Swallowed("fill_parameters.check", err);
                        }
                        string value;
                        if (item.Value == "revision")
                            value = string.IsNullOrEmpty(fixedRevision) ? FtLogic.NextRevision(existing, s.RevisionStep) : fixedRevision;
                        else if (item.Value == "date") value = FtLogic.DateText(today.Year, today.Month, today.Day);
                        else value = creator;
                        SetTextEverywhere(fm, parameter, value);
                        applied[name] = value;
                    }
                    t.Commit();
                }
                catch
                {
                    if (t.GetStatus() == TransactionStatus.Started)
                    {
                        try
                        {
                            t.RollBack();
                        }
                        catch (Exception err)
                        {
                            FtCore.Swallowed("fill_parameters.rollback", err);
                        }
                    }
                    throw;
                }
                finally
                {
                    if (restore != null) restore();
                }
            }
            var written = new List<string>();
            foreach (KeyValuePair<string, string> pair in applied) written.Add(pair.Key + "=" + pair.Value);
            FtCore.Log("parameters written: " + string.Join(", ", written.ToArray()));
            return applied;
        }

        /// <summary>Repeats the written values on the project's family types, whatever the load options did to them.</summary>
        public static void ApplyToLoadedFamily(Document doc, Family family, Dictionary<string, string> applied, List<string> notes)
        {
            if (applied == null || applied.Count == 0 || family == null) return;
            using (var t = new Transaction(doc, "Family Thumbnail - parameters on types"))
            {
                t.Start();
                try
                {
                    foreach (ElementId symbolId in family.GetFamilySymbolIds())
                    {
                        Element symbol = doc.GetElement(symbolId);
                        if (symbol == null) continue;
                        foreach (KeyValuePair<string, string> pair in applied)
                        {
                            Parameter parameter = symbol.LookupParameter(pair.Key);
                            if (parameter == null || parameter.IsReadOnly || parameter.StorageType != StorageType.String) continue;
                            if (parameter.AsString() != pair.Value) parameter.Set(pair.Value);
                        }
                    }
                    t.Commit();
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("apply_to_loaded_family", err);
                    notes.Add("parameter values could not be set on the project types");
                    try
                    {
                        if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                    }
                    catch (Exception err2)
                    {
                        FtCore.Swallowed("apply_to_loaded_family.rollback", err2);
                    }
                }
            }
        }
    }
}
