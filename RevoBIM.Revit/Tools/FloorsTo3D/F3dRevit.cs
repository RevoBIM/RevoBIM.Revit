using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.CalloutTo3D;
using RevoBIM.Tools.ModelCleanup;

namespace RevoBIM.Tools.FloorsTo3D
{
    /// <summary>Floors to 3D's reading of the project and making of the views.</summary>
    internal static class F3dRevit
    {
        private const double Mm = F3dCore.MmPerFoot;

        public static F3dProject Read(Document doc, ICollection<ElementId> selected)
        {
            var project = new F3dProject { Title = doc.Title };
            project.Levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                // ProjectElevation: from the internal origin, the frame a section box is in, whatever the level type measures from
                .Select(l => new F3dLevel { Id = l.Id.Value, Name = l.Name, Mm = l.ProjectElevation * Mm, ShownMm = l.Elevation * Mm })
                .OrderBy(l => l.Mm).ToList();
            Dictionary<long, F3dLevel> levels = project.Levels.ToDictionary(l => l.Id);

            BrowserOrganization browser = McuModel.BrowserOrg(doc, false);
            if (browser != null) project.BrowserName = McuModel.OrganisationName(browser);
            foreach (ViewPlan plan in new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>())
            {
                if (plan.IsTemplate) continue;
                string kind = Kind(plan.ViewType);
                Level level = plan.GenLevel;
                if (kind == null || level == null || !levels.ContainsKey(level.Id.Value)) continue;
                List<string> folders = McuModel.BrowserFolders(browser, plan.Id).Select(f => f.Length == 0 ? "???" : f).ToList();
                if (folders.Count == 0) folders.Add(kind + "s");
                project.Views.Add(new F3dView
                {
                    Folders = folders,
                    Id = plan.Id.Value, Name = plan.Name, Kind = kind, Level = levels[level.Id.Value], Cropped = plan.CropBoxActive,
                    Dependent = plan.GetPrimaryViewId() != ElementId.InvalidElementId, On = selected.Contains(plan.Id),
                });
            }
            project.Views = project.Views.OrderBy(v => v.Level.Mm).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

            List<View3D> views3D = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>().ToList();
            project.Names3D = Names(views3D);
            project.Templates.Add(new F3dTemplate { Name = "No view template" });
            project.Templates.AddRange(views3D.Where(v => v.IsTemplate).Select(v => new F3dTemplate { Id = v.Id.Value, Name = v.Name })
                                              .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase));

            F3dLog.Add(doc.Title + ": " + project.Levels.Count + " levels, " + project.Views.Count + " plan views, " + project.Names3D.Count + " 3D views, "
                       + (project.Templates.Count - 1) + " 3D view templates");
            F3dLog.Add("browser organisation: " + project.BrowserName);
            foreach (IGrouping<string, F3dView> g in project.Views.GroupBy(v => string.Join(" > ", v.Folders))) F3dLog.Add("folder: " + g.Key + " (" + g.Count() + ")");
            foreach (F3dLevel l in project.Levels) F3dLog.Add("level: " + l.Name + " at " + F3dCore.Mm(l.Mm) + " mm (shown " + F3dCore.Mm(l.ShownMm) + ")");
            return project;
        }

        private static List<string> Names(IEnumerable<View3D> views) { return views.Where(v => !v.IsTemplate).Select(v => v.Name).ToList(); }

        /// <summary>
        /// The window stays open while Revit is used, so what a box and a name depend on is read again before anything is made:
        /// the levels' names and heights, and the 3D view names in use.
        /// </summary>
        public static void Reread(Document doc, F3dProject project)
        {
            foreach (F3dLevel known in project.Levels)
            {
                var level = doc.GetElement(RevitCompat.Id(known.Id)) as Level;
                known.Gone = level == null;
                if (level == null) continue;
                known.Name = level.Name;
                known.Mm = level.ProjectElevation * Mm;
                known.ShownMm = level.Elevation * Mm;
            }
            project.Levels.Sort((a, b) => a.Mm.CompareTo(b.Mm));
            project.Names3D = Names(new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>());
        }

        /// <summary>Opens the views, the first one last so it is the one left in front. Returns how many opened.</summary>
        public static int Open(UIDocument uidoc, IList<long> ids)
        {
            int opened = 0;
            foreach (long id in ids.Reverse())
            {
                var view = uidoc.Document.GetElement(RevitCompat.Id(id)) as View;
                if (view == null) continue;   // deleted or undone since
                try
                {
                    uidoc.ActiveView = view;
                    opened++;
                }
                catch (Exception err)
                {
                    F3dLog.Add("could not open " + view.Name + ": " + err.Message);
                }
            }
            F3dLog.Add("opened " + opened + " of " + ids.Count + " views");
            return opened;
        }

        private static string Kind(ViewType type)
        {
            switch (type)
            {
                case ViewType.FloorPlan: return "Floor plan";
                case ViewType.CeilingPlan: return "Ceiling plan";
                case ViewType.EngineeringPlan: return "Structural plan";
                case ViewType.AreaPlan: return "Area plan";
                default: return null;
            }
        }

        /// <summary>
        /// Makes or updates the view of every row that can be, in one undo step. A row Revit refuses is undone on its own
        /// and says why; the others stay. Throws if Revit rolls the whole step back.
        /// </summary>
        public static void Make(Document doc, IList<F3dRow> rows, F3dOptions options)
        {
            List<F3dRow> todo = rows.Where(r => !r.Done && r.Plan != F3dPlan.None).ToList();
            var made = new Dictionary<F3dRow, long>();
            var failed = new Dictionary<F3dRow, string>();
            using (Transaction transaction = RevoTransaction.Start(doc, "RevoBIM Floors to 3D", new RevoWarningsDeleted(F3dLog.Add)))
            {
                ViewFamilyType type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                    .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
                if (type == null) throw new InvalidOperationException("the project has no 3D view type");
                CropFrame model = null;
                foreach (F3dRow row in todo)
                {
                    using (var step = new SubTransaction(doc))
                    {
                        step.Start();
                        try
                        {
                            CropFrame frame = null;
                            var plan = doc.GetElement(RevitCompat.Id(row.View.Id)) as ViewPlan;
                            if (plan == null) throw new InvalidOperationException("the plan view is not in the project any more");
                            if (row.BottomLevel.Gone || row.TopLevel.Gone) throw new InvalidOperationException("a level it is measured from is not in the project any more");
                            if (options.Extent == F3dOptions.Crop && plan.CropBoxActive) frame = C3dGeom.GetCropFrame(plan);
                            if (frame == null) frame = model ?? (model = ModelFrame(doc));
                            made[row] = MakeOne(doc, row, type, frame, options);
                            step.Commit();
                        }
                        catch (Exception err)
                        {
                            made.Remove(row);
                            failed[row] = err.Message;
                            F3dLog.Add("FAILED " + row.FinalName + ": " + err);
                            if (step.HasStarted() && !step.HasEnded()) step.RollBack();
                        }
                    }
                }
                transaction.CommitOrThrow();
            }
            // said only now: until the commit nothing was sure
            foreach (F3dRow row in todo)
            {
                string why;
                if (failed.TryGetValue(row, out why)) { row.Say("red", "Not made: " + why); continue; }
                bool updated = row.Plan == F3dPlan.Update;
                row.MadeId = made[row];
                row.SetName(row.FinalName);
                row.Say("green", updated ? "Updated" : "Created");
            }
        }

        private static long MakeOne(Document doc, F3dRow row, ViewFamilyType type, CropFrame frame, F3dOptions options)
        {
            View3D view;
            if (row.Plan == F3dPlan.Update)
            {
                view = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                    .FirstOrDefault(v => !v.IsTemplate && string.Equals(v.Name, row.FinalName, StringComparison.OrdinalIgnoreCase));
                if (view == null) throw new InvalidOperationException("the view to update is not there any more");
            }
            else
            {
                view = View3D.CreateIsometric(doc, type.Id);
                view.Name = row.FinalName;
            }

            // the template first, so nothing it sets lands on top of the section box
            ElementId template = row.Template == null || row.Template.Id < 0 ? ElementId.InvalidElementId : RevitCompat.Id(row.Template.Id);
            if (view.ViewTemplateId != template) view.ViewTemplateId = template;

            BoundingBoxXYZ box = C3dGeom.SectionBox(frame, C3dGeom.ExtentsMm(frame, options.MarginMm), row.BottomAtMm, row.TopAtMm);
            view.IsSectionBoxActive = true;
            view.SetSectionBox(box);

            F3dLog.Add(row.Plan + " " + row.FinalName + " | from " + row.View.Name + " | " + (row.BottomLevel + " " + row.BottomText) + " to " + (row.TopLevel + " " + row.TopText)
                       + " = " + F3dCore.Mm(row.BottomAtMm) + " to " + F3dCore.Mm(row.TopAtMm) + " mm | template " + row.Template
                       + " | plan extent from the " + frame.Source + ", " + F3dCore.Mm(frame.HalfX * 2) + " x " + F3dCore.Mm(frame.HalfY * 2) + " mm");
            return view.Id.Value;
        }

        /// <summary>The plan extent of everything modelled, links included, for views with no crop region.</summary>
        private static CropFrame ModelFrame(Document doc)
        {
            var categories = new List<BuiltInCategory>
            {
                BuiltInCategory.OST_RvtLinks, BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_Ceilings,
                BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralFoundation,
                BuiltInCategory.OST_Stairs, BuiltInCategory.OST_CurtainWallPanels, BuiltInCategory.OST_GenericModel,
                BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_FlexDuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_DuctTerminal,
                BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_FlexPipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_Sprinklers,
                BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting, BuiltInCategory.OST_Conduit, BuiltInCategory.OST_ConduitFitting,
                BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_ElectricalEquipment, BuiltInCategory.OST_ElectricalFixtures, BuiltInCategory.OST_LightingFixtures,
                BuiltInCategory.OST_FabricationDuctwork, BuiltInCategory.OST_FabricationPipework, BuiltInCategory.OST_FabricationContainment,
            };
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (Element element in new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(categories)).WhereElementIsNotElementType())
            {
                BoundingBoxXYZ box = element.get_BoundingBox(null);
                if (box == null) continue;
                Transform t = box.Transform ?? Transform.Identity;
                foreach (double x in new[] { box.Min.X, box.Max.X })
                    foreach (double y in new[] { box.Min.Y, box.Max.Y })
                    {
                        XYZ p = t.OfPoint(new XYZ(x, y, 0));
                        x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X);
                        y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y);
                    }
            }
            if (x1 <= x0 || y1 <= y0) throw new InvalidOperationException("the view has no crop region and nothing modelled was found to size the box by");
            const double air = 500.0;
            return new CropFrame
            {
                Source = "whole model", Centre = new[] { (x0 + x1) / 2 * Mm, (y0 + y1) / 2 * Mm }, AxisX = new[] { 1.0, 0.0 }, AxisY = new[] { 0.0, 1.0 },
                HalfX = (x1 - x0) / 2 * Mm + air, HalfY = (y1 - y0) / 2 * Mm + air,
            };
        }
    }
}
