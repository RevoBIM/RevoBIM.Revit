using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Tools.FamilyThumbnail;

namespace RevoBIM.Tools.FamilyHarvester
{
    /// <summary>
    /// A 2D plan image for every type of a family being published, made in the family that Family Harvester already has
    /// open (no scratch project, so hosted families, tags and detail items all take the same road).
    ///
    /// For each type the family is switched to that type and its plan view is drawn in one of two ways:
    ///   symbol - the family has generic annotations or detail items nested in its plan view (the plan symbol of a socket,
    ///            a detector, a light). Only those are shown, and only the ones this type switches on: an element whose
    ///            Visible parameter is tied to a Yes/No parameter that is off for the type is left out.
    ///   plan   - no nested symbol is on for the type: the whole plan is shown with the working clutter hidden (reference
    ///            planes and lines, dimensions, connectors, controls, voids, the host, the light source), again without
    ///            what the type switches off, and without solids set not to show in plan.
    /// Nothing is hidden for good: the view is put under Revit's temporary hide / isolate for the picture and let go
    /// afterwards, and the family's current type is put back.
    ///
    /// The PNGs land in a staging folder as &lt;type&gt;.png (PathRules.TypeImagePathFor names them the same way for the
    /// catalogue), and each is then set as the type's Type Image parameter, so the family carries its own pictures into
    /// any project. A type that already has a Type Image keeps it; that picture is what the catalogue is given.
    /// </summary>
    internal static class FhvTypeImages
    {
        /// <summary>A family with more types than this gets images for the first ones only (each is a view export).</summary>
        public const int MaxTypes = 80;
        /// <summary>The view is exported this wide and cropped to what is on it: the symbol is often a small part of the view.</summary>
        // Exported with Revit's Thin Lines on (every line one pixel, whatever its line weight), at twice the final size, then
        // brought down by FtImage.KeepLines so the lines stay solid, about two pixels wide in the 256 px image.
        private const int ExportPixels = 1024;

        public sealed class Result
        {
            public int Made, Attached, Kept, Blank, Failed, Skipped;
            public string View = "";
            public readonly List<string> Modes = new List<string>();

            public string Summary()
            {
                return "type images: " + Made + " made, " + Attached + " set as Type Image, " + Kept + " kept (already had one), " + Blank + " blank, "
                       + Failed + " failed" + (Skipped > 0 ? ", " + Skipped + " over the limit of " + MaxTypes : "") + " | view '" + View + "' | "
                       + string.Join(", ", Modes.GroupBy(m => m).Select(g => g.Key + " x" + g.Count()).ToArray());
            }
        }

        public static Result Run(Document fd, string folder, string familyName, FtSettings s, List<string> notes)
        {
            var result = new Result();
            FamilyManager fm = fd.FamilyManager;
            Category own = fd.OwnerFamily == null ? null : fd.OwnerFamily.FamilyCategory;
            bool flat = own != null && (own.CategoryType == CategoryType.Annotation || Is(own, BuiltInCategory.OST_DetailComponents));

            List<View> views = PlanViews(fd, flat);
            if (views.Count == 0)
            {
                notes.Add("no 2D type images: the family has no plan view");
                return result;
            }

            var types = new List<FamilyType>();
            foreach (FamilyType t in fm.Types) if (t != null) types.Add(t);
            types = types.OrderBy(t => t.Name ?? "", StringComparer.OrdinalIgnoreCase).ToList();
            if (types.Count == 0 && fm.CurrentType != null) types.Add(fm.CurrentType);
            if (types.Count == 0)
            {
                notes.Add("no 2D type images: the family has no type to draw");
                return result;
            }

            FamilyParameter imageParameter = null;
            try { imageParameter = fm.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_IMAGE); }
            catch (Exception err) { FtCore.Swallowed("type_images.parameter", err); }

            Directory.CreateDirectory(folder);
            FamilyType original = fm.CurrentType;
            View view = null;                                  // settled by the first type that draws something
            var made = new List<KeyValuePair<FamilyType, string>>();   // type, its PNG
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Thin Lines (the View tab's switch, a setting of the Revit session): on for the exports, put back after
            bool? thinBefore = null;
            try
            {
                thinBefore = Autodesk.Revit.UI.ThinLinesOptions.AreThinLinesEnabled;
                Autodesk.Revit.UI.ThinLinesOptions.AreThinLinesEnabled = true;
            }
            catch (Exception err) { FtCore.Swallowed("type_images.thin_lines", err); }
            FtCore.Log("type images: thin lines " + (thinBefore == null ? "could not be set" : "on (was " + (thinBefore.Value ? "on" : "off") + ")"));

            // ExportImage draws line weights whatever Thin Lines says (it is a screen setting), and a symbol a few millimetres
            // across with half-millimetre lines comes out as blobs. So every line weight in the family goes down to 1 for the
            // pictures, and back afterwards.
            Dictionary<ElementId, int?[]> weights = ThinWeights(fd);

            try
            {
            foreach (FamilyType type in types)
            {
                string name = string.IsNullOrWhiteSpace(type.Name) ? familyName : type.Name;
                string file = PathRules.SafeName(name) + ".png";
                if (!used.Add(file)) continue;                 // two type names that make the same file name
                if (used.Count > MaxTypes) { result.Skipped++; continue; }
                string path = Path.Combine(folder, file);

                try
                {
                    // a picture someone attached by hand stays; the catalogue shows the same one
                    if (SaveExisting(fd, type, imageParameter, path))
                    {
                        result.Kept++;
                        continue;
                    }

                    bool drawn = false;
                    foreach (View candidate in view != null ? new List<View> { view } : views)
                    {
                        string mode = Prepare(fd, fm, type, candidate, flat, s);
                        if (FtRevit.ExportViewPng(fd, candidate.Id, s, ExportPixels, path, "square", ExportPixels))
                        {
                            drawn = true;
                            view = candidate;
                            result.View = candidate.Name;
                            result.Modes.Add(mode);
                            break;
                        }
                    }
                    if (drawn)
                    {
                        FtImage.KeepLines(path, PathRules.TypeImagePixels);
                        made.Add(new KeyValuePair<FamilyType, string>(type, path));
                        result.Made++;
                    }
                    else
                    {
                        result.Blank++;
                        try { File.Delete(path); } catch (Exception) { /* staging */ }
                        FtCore.Log("type image '" + name + "': nothing to see in plan");
                    }
                }
                catch (Exception err)
                {
                    result.Failed++;
                    try { File.Delete(path); } catch (Exception) { /* staging */ }
                    FtCore.Log("type image '" + name + "' failed: " + err.Message);
                }
            }

            }
            finally
            {
                RestoreWeights(fd, weights);
                if (thinBefore != null)
                    try { Autodesk.Revit.UI.ThinLinesOptions.AreThinLinesEnabled = thinBefore.Value; }
                    catch (Exception err) { FtCore.Swallowed("type_images.thin_lines_back", err); }
            }

            Finish(fd, fm, views, original, imageParameter, made, result);

            if (result.Skipped > 0) notes.Add("2D type images for the first " + MaxTypes + " types only (" + result.Skipped + " more)");
            if (result.Failed > 0) notes.Add(result.Failed + " type image(s) failed");
            if (result.Made > 0 && result.Attached < result.Made)
                notes.Add((result.Made - result.Attached) + " type image(s) made but not set as Type Image" + (imageParameter == null ? " (the family has no Type Image parameter)" : ""));
            FtCore.Log(result.Summary());
            return result;
        }

        // ---- line weights ------------------------------------------------------------------------------

        private static readonly GraphicsStyleType[] WeightKinds = { GraphicsStyleType.Projection, GraphicsStyleType.Cut };

        private static IEnumerable<Category> EveryCategory(Document fd)
        {
            foreach (Category c in fd.Settings.Categories)
            {
                if (c == null) continue;
                yield return c;
                CategoryNameMap subs = null;
                try { subs = c.SubCategories; } catch (Exception) { /* a category without any */ }
                if (subs == null) continue;
                foreach (Category sub in subs) if (sub != null) yield return sub;
            }
        }

        /// <summary>Sets every category and subcategory line weight above 1 to 1 (Object Styles). Returns what they were.</summary>
        private static Dictionary<ElementId, int?[]> ThinWeights(Document fd)
        {
            var before = new Dictionary<ElementId, int?[]>();
            try
            {
                using (var t = new Transaction(fd, "Family Harvester - thin lines for the type images"))
                {
                    t.Start();
                    Quiet(t);
                    foreach (Category c in EveryCategory(fd))
                    {
                        var was = new int?[WeightKinds.Length];
                        bool changed = false;
                        for (int i = 0; i < WeightKinds.Length; i++)
                        {
                            try
                            {
                                int? w = c.GetLineWeight(WeightKinds[i]);
                                if (!w.HasValue || w.Value <= 1) continue;
                                c.SetLineWeight(1, WeightKinds[i]);
                                was[i] = w;
                                changed = true;
                            }
                            catch (Exception) { /* a category with no such weight */ }
                        }
                        if (changed) before[c.Id] = was;
                    }
                    fd.Regenerate();
                    t.Commit();
                }
                FtCore.Log("type images: line weight 1 on " + before.Count + " categories");
            }
            catch (Exception err)
            {
                FtCore.Swallowed("type_images.thin_weights", err);
            }
            return before;
        }

        private static void RestoreWeights(Document fd, Dictionary<ElementId, int?[]> before)
        {
            if (before == null || before.Count == 0) return;
            int back = 0;
            try
            {
                using (var t = new Transaction(fd, "Family Harvester - line weights back"))
                {
                    t.Start();
                    Quiet(t);
                    foreach (Category c in EveryCategory(fd))
                    {
                        int?[] was;
                        if (!before.TryGetValue(c.Id, out was)) continue;
                        for (int i = 0; i < WeightKinds.Length; i++)
                            if (was[i].HasValue)
                                try { c.SetLineWeight(was[i].Value, WeightKinds[i]); back++; }
                                catch (Exception err) { FtCore.Swallowed("type_images.weight_back", err); }
                    }
                    t.Commit();
                }
            }
            catch (Exception err)
            {
                FtCore.Swallowed("type_images.restore_weights", err);
            }
            FtCore.Log("type images: " + back + " line weights put back");
        }

        // ---- the view for one type ----------------------------------------------------------------------

        /// <summary>Switches the family to the type and leaves the view showing its 2D only. Returns "symbol" or "plan".</summary>
        private static string Prepare(Document fd, FamilyManager fm, FamilyType type, View view, bool flat, FtSettings s)
        {
            string mode = "plan";
            using (var t = new Transaction(fd, "Family Harvester - type image"))
            {
                t.Start();
                Quiet(t);
                if (fm.CurrentType == null || fm.CurrentType.Name != type.Name) fm.CurrentType = type;
                fd.Regenerate();
                if (view.IsTemporaryHideIsolateActive()) view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);

                var inView = new List<Element>();
                foreach (Element e in new FilteredElementCollector(fd, view.Id).WhereElementIsNotElementType()) inView.Add(e);

                // the plan symbol: generic annotations and detail items nested in a model family, the ones this type shows
                var symbols = new List<ElementId>();
                if (!flat)
                    foreach (Element e in inView)
                        if (e is FamilyInstance && IsSymbol(e) && ShownFor(fm, type, e) && e.CanBeHidden(view)) symbols.Add(e.Id);

                if (symbols.Count > 0)
                {
                    view.IsolateElementsTemporary(symbols);
                    mode = "symbol";
                }
                else
                {
                    var hide = new HashSet<long>();
                    var ids = new List<ElementId>();
                    Action<ElementId> add = id =>
                    {
                        if (id == null || !hide.Add(FtCore.Eid(id))) return;
                        Element e = fd.GetElement(id);
                        if (e != null && e.CanBeHidden(view)) ids.Add(id);
                    };
                    foreach (Element e in inView)
                        if (IsClutter(e, flat) || !ShownFor(fm, type, e) || !ShownInPlan(e)) add(e.Id);
                    if (!flat)
                    {
                        foreach (ElementId id in FtRevit.VoidIds(fd)) add(id);
                        foreach (ElementId id in FtRevit.HostIds(fd)) add(id);
                        foreach (ElementId id in FtRevit.ConnectorIds(fd)) add(id);
                        if (s.HideLightSource) foreach (ElementId id in FtRevit.LightSourceIds(fd)) add(id);
                    }
                    if (ids.Count > 0) view.HideElementsTemporary(ids);
                }
                fd.Regenerate();
                if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit did not keep the view for the picture.");
            }
            return mode;
        }

        private static bool Is(Category category, BuiltInCategory which)
        {
            return category != null && FtCore.Eid(category.Id) == (long)(int)which;
        }

        /// <summary>A nested generic annotation or detail item: the family's 2D symbol.</summary>
        private static bool IsSymbol(Element e)
        {
            Category c = e.Category;
            if (c == null) return false;
            return c.CategoryType == CategoryType.Annotation || Is(c, BuiltInCategory.OST_DetailComponents);
        }

        /// <summary>
        /// False when the element's Visible parameter is off for this type: tied to a Yes/No family parameter whose value
        /// for the type is No, or simply unticked. The family editor draws such an element anyway; a project does not.
        /// </summary>
        private static bool ShownFor(FamilyManager fm, FamilyType type, Element e)
        {
            try
            {
                Parameter visible = e.get_Parameter(BuiltInParameter.IS_VISIBLE_PARAM);
                if (visible == null) return true;
                FamilyParameter driver = fm.GetAssociatedFamilyParameter(visible);
                if (driver != null)
                {
                    int? value = type.AsInteger(driver);
                    return !value.HasValue || value.Value != 0;
                }
                return visible.AsInteger() != 0;
            }
            catch (Exception)
            {
                return true; // not a parameter we can read: leave the element in
            }
        }

        /// <summary>False for a solid whose Visibility Settings leave it out of plan views.</summary>
        private static bool ShownInPlan(Element e)
        {
            try
            {
                var form = e as GenericForm;
                if (form == null) return true;
                FamilyElementVisibility visibility = form.GetVisibility();
                return visibility == null || visibility.IsShownInTopBottom;
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>What is drawn in the family editor but never in a project.</summary>
        private static bool IsClutter(Element e, bool flat)
        {
            if (e is ReferencePlane || e is Dimension || e is ReferencePoint || e is Level || e is Grid || e is ConnectorElement) return true;
            var curve = e as ModelCurve;
            if (curve != null && curve.IsReferenceLine) return true;
            string name = e.GetType().Name;
            if (name == "Control" || name.StartsWith("SpatialElement", StringComparison.Ordinal)) return true;
            if (flat) return false;                       // an annotation or detail item: its text and labels are the symbol
            if (e is FamilyInstance) return false;        // a nested family
            Category category = e.Category;
            return category != null && category.CategoryType != CategoryType.Model;
        }

        /// <summary>The views to draw in, best first: the floor plan (Ref. Level), other plans, then for an annotation its own view.</summary>
        private static List<View> PlanViews(Document fd, bool flat)
        {
            var all = new List<View>();
            foreach (View v in new FilteredElementCollector(fd).OfClass(typeof(View)).Cast<View>())
            {
                try
                {
                    if (v.IsTemplate || !v.CanBePrinted || v.ViewType == ViewType.ThreeD) continue;
                    all.Add(v);
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("type_images.view", err);
                }
            }
            Func<View, int> rank = v =>
                v.ViewType == ViewType.FloorPlan ? ((v.Name ?? "").IndexOf("Ref", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1)
                : v.ViewType == ViewType.CeilingPlan ? 2
                : v is ViewPlan ? 3 : 9;
            List<View> plans = all.Where(v => rank(v) < 9).OrderBy(rank).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (plans.Count > 0) return plans.Take(3).ToList();
            // an annotation or a detail item has one drawing view of its own
            return flat ? all.Take(1).ToList() : new List<View>();
        }

        // ---- the Type Image parameter ---------------------------------------------------------------------

        /// <summary>The picture a type already carries, written out for the catalogue. False when it has none.</summary>
        private static bool SaveExisting(Document fd, FamilyType type, FamilyParameter parameter, string path)
        {
            if (parameter == null) return false;
            ElementId id;
            try { id = type.AsElementId(parameter); }
            catch (Exception) { return false; }
            if (id == null || FtCore.Eid(id) <= 0) return false;
            var image = fd.GetElement(id) as ImageType;
            if (image == null) return false;
            try
            {
                using (System.Drawing.Bitmap bitmap = image.GetImage())
                {
                    if (bitmap == null) return true;
                    string raw = path + ".raw.png";
                    bitmap.Save(raw, System.Drawing.Imaging.ImageFormat.Png);
                    try { FtImage.Process(raw, path, PathRules.TypeImagePixels, "square", "PNG"); }
                    finally { try { File.Delete(raw); } catch (Exception) { /* staging */ } }
                }
            }
            catch (Exception err)
            {
                FtCore.Log("type image '" + type.Name + "': its own Type Image could not be copied out (" + err.Message + ")");
            }
            return true;
        }

        /// <summary>Lets go of the temporary view state, sets each new picture as its type's Type Image and puts the current type back.</summary>
        private static void Finish(Document fd, FamilyManager fm, List<View> views, FamilyType original, FamilyParameter parameter,
            List<KeyValuePair<FamilyType, string>> made, Result result)
        {
            using (var t = new Transaction(fd, "Family Harvester - type images"))
            {
                try
                {
                    t.Start();
                    Quiet(t);
                    foreach (View v in views)
                    {
                        try { if (v.IsTemporaryHideIsolateActive()) v.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate); }
                        catch (Exception err) { FtCore.Swallowed("type_images.release_view", err); }
                    }
                    if (parameter != null)
                    {
                        foreach (KeyValuePair<FamilyType, string> pair in made)
                        {
                            try
                            {
                                ImageType image = ImageType.Create(fd, new ImageTypeOptions(pair.Value, false, ImageTypeSource.Import));
                                fm.CurrentType = pair.Key;
                                fm.Set(parameter, image.Id);
                                result.Attached++;
                            }
                            catch (Exception err)
                            {
                                FtCore.Log("type image '" + pair.Key.Name + "' not set as Type Image: " + err.Message);
                            }
                        }
                    }
                    try { if (original != null) fm.CurrentType = original; }
                    catch (Exception err) { FtCore.Swallowed("type_images.restore_type", err); }
                    if (t.Commit() != TransactionStatus.Committed)
                    {
                        result.Attached = 0;
                        FtCore.Log("type images: Revit did not keep the Type Image values");
                    }
                }
                catch (Exception err)
                {
                    result.Attached = 0;
                    FtCore.Swallowed("type_images.finish", err);
                    try { if (t.GetStatus() == TransactionStatus.Started) t.RollBack(); }
                    catch (Exception err2) { FtCore.Swallowed("type_images.rollback", err2); }
                }
            }
        }

        private static void Quiet(Transaction t)
        {
            FailureHandlingOptions failures = t.GetFailureHandlingOptions();
            failures.SetFailuresPreprocessor(new FtQuietWarnings());
            t.SetFailureHandlingOptions(failures);
        }
    }
}
