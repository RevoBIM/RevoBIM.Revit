using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>
    /// Writes what the IFC Converter app's 3D review shows of a Revit model: every model element's shape, with its Revit category, type and level.
    /// Either of a model that has just been converted, or of any RVT, from a copy that is thrown away again. A model is only ever read.
    /// </summary>
    public static class I2rReview
    {
        // Volumes and places, which would hide what is in them, and links, which are models of their own.
        private static readonly HashSet<BuiltInCategory> Left = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_Rooms, BuiltInCategory.OST_MEPSpaces, BuiltInCategory.OST_Areas, BuiltInCategory.OST_HVAC_Zones, BuiltInCategory.OST_RvtLinks, BuiltInCategory.OST_Cameras,
        };

        /// <summary>For an RVT from anywhere. Never throws: a failure is in the outcome.</summary>
        public static I2rOutcome Run(UIApplication uiapp, string source, string scene, I2rHooks hooks, bool sheets = false)
        {
            var app = uiapp.Application;
            string work = I2rJob.NewWork();
            Document doc = null;
            EventHandler<FailuresProcessingEventArgs> quiet = (sender, args) => { try { args.GetFailuresAccessor().DeleteAllWarnings(); } catch (Exception) { } };
            app.FailuresProcessing += quiet;
            try
            {
                // A copy: the model itself may be open in another Revit, or be a central file.
                hooks.Stage("Copying the model");
                Directory.CreateDirectory(work);
                string copy = Path.Combine(work, Path.GetFileName(source));
                File.Copy(source, copy, true);
                File.SetAttributes(copy, FileAttributes.Normal);
                BasicFileInfo info = BasicFileInfo.Extract(copy);
                hooks.Log("saved in Revit " + info.Format + ", workshared " + info.IsWorkshared + ", " + (new FileInfo(copy).Length >> 20) + " MB");
                hooks.Stage(info.Format.Length > 0 && info.Format != app.VersionNumber ? "Opening the model, saved in Revit " + info.Format : "Opening the model");
                using (new DialogGuard(uiapp, hooks.Log))
                {
                    var open = new OpenOptions();
                    if (info.IsWorkshared)
                    {
                        open.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
                        open.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.OpenAllWorksets));
                    }
                    doc = app.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(copy), open);
                    if (doc.IsFamilyDocument) throw new InvalidOperationException("This is a family, not a model.");
                    hooks.Stage("Reading the elements");
                    string text = Make(doc, source, scene, (done, all) => hooks.Progress(I2rStatus.Reviewing, done, 0, all), hooks.Log);
                    if (sheets)
                    {
                        hooks.Stage("Reading the sheets");
                        // The shapes are written, so trouble here only costs the sheets.
                        try { text += ", " + I2rSheetReader.Make(doc, source, scene, (done, all) => hooks.Progress(I2rStatus.Sheets, done, 0, all), hooks.Log); }
                        catch (Exception error) { hooks.Log("THE SHEETS COULD NOT BE READ: " + error); text += ", no sheets: " + error.Message; }
                    }
                    return new I2rOutcome { Ok = true, Message = text };
                }
            }
            catch (Exception error)
            {
                hooks.Log("the model could not be read: " + error);
                return new I2rOutcome { Message = error.Message };
            }
            finally
            {
                app.FailuresProcessing -= quiet;
                try { if (doc != null && doc.IsValidObject) doc.Close(false); }
                catch (Exception error) { hooks.Log("the copy would not close: " + error.Message); }
                try { Directory.Delete(work, true); }
                catch (Exception) { }
            }
        }

        /// <summary>Writes the scene of an open model. What it came to, in a line.</summary>
        public static string Make(Document doc, string model, string scene, Action<int, int> progress, Action<string> note)
        {
            Stopwatch clock = Stopwatch.StartNew(), told = Stopwatch.StartNew();
            var options = new Options { DetailLevel = ViewDetailLevel.Fine };
            var left = new HashSet<long>(Left.Select(one => new ElementId(one).Value));
            var types = new Dictionary<ElementId, string[]>();
            var levels = new Dictionary<ElementId, string>();
            var materials = new Dictionary<ElementId, Skin>();
            var plains = new Dictionary<ElementId, Skin>();
            var finishes = new I2rFinishes(doc, note);
            var trouble = new Dictionary<string, int>();
            List<ElementId> ids;
            using (var all = new FilteredElementCollector(doc).WhereElementIsNotElementType())
                ids = all.Where(e => e.Category != null && e.Category.CategoryType == CategoryType.Model && !e.ViewSpecific && !left.Contains(e.Category.Id.Value)).Select(e => e.Id).ToList();
            using (var writer = new I2rSceneWriter(scene) { Copy = finishes.Copy })
            {
                Skin Look(Material material)
                {
                    I2rFinish finish = finishes.Of(material);
                    return new Skin { Coat = Coat(material), Finish = finish == null ? 0 : writer.Finish(finish) };
                }
                try
                {
                    // Two points asked for in shared coordinates, so there is no angle to take the wrong way round.
                    ProjectPosition zero = doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero), along = doc.ActiveProjectLocation.GetProjectPosition(new XYZ(100, 0, 0));
                    double east = along.EastWest - zero.EastWest, north = along.NorthSouth - zero.NorthSouth, size = Math.Sqrt(east * east + north * north);
                    if (size > 1) writer.Place(new[] { zero.EastWest, zero.NorthSouth, zero.Elevation, east / size, north / size });
                }
                catch (Exception error) { note("3D review, no shared coordinates: " + error.Message); }
                for (int index = 0; index < ids.Count; index++)
                {
                    if (index == 0 || told.ElapsedMilliseconds > 300) { told.Restart(); progress(index, ids.Count); }
                    Element element = doc.GetElement(ids[index]);
                    if (element == null) continue;
                    try
                    {
                        writer.Begin(Describe(doc, element, types, levels));
                        using (GeometryElement geometry = element.get_Geometry(options)) Draw(doc, geometry, writer, materials, Plain(element.Category, plains, Look), Look);
                    }
                    catch (Exception error)
                    {
                        // Drawn as far as it got.
                        trouble.TryGetValue(error.Message, out int count);
                        trouble[error.Message] = count + 1;
                    }
                    writer.End();
                }
                progress(ids.Count, ids.Count);
                writer.Finish(model, doc.Application.VersionNumber);
                finishes.Report();
                foreach (var pair in trouble.OrderByDescending(p => p.Value).Take(8)) note("3D review, " + pair.Value + " elements not whole: " + pair.Key);
                string text = writer.Count + " elements in 3D, " + (ids.Count - writer.Count) + " with nothing to draw, " + writer.Faces + " triangles, " +
                              (new FileInfo(scene).Length >> 20) + " MB, " + clock.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s";
                note("3D review: " + text);
                return text;
            }
        }

        internal static I2rPart Describe(Document doc, Element element, Dictionary<ElementId, string[]> types, Dictionary<ElementId, string> levels)
        {
            var part = new I2rPart { Id = element.Id.Value.ToString(CultureInfo.InvariantCulture), Category = element.Category.Name };
            ElementId typeId = element.GetTypeId();
            if (typeId != null && typeId != ElementId.InvalidElementId)
            {
                if (!types.TryGetValue(typeId, out string[] type))
                    types[typeId] = type = doc.GetElement(typeId) is ElementType found ? new[] { found.FamilyName ?? "", found.Name ?? "" } : new[] { "", "" };
                part.Family = type[0];
                part.Type = type[1];
            }
            string name = Text(element.LookupParameter("IfcName"));
            part.Name = name.Length > 0 ? name : element.Name ?? "";
            part.Class = Text(element.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_AS));
            part.Guid = Text(element.get_Parameter(BuiltInParameter.IFC_GUID));
            ElementId level = element.LevelId;
            if (level != null && level != ElementId.InvalidElementId)
            {
                if (!levels.TryGetValue(level, out string found)) levels[level] = found = doc.GetElement(level)?.Name ?? "";
                part.Level = found;
            }
            try { Facts(doc, element, part); } catch (Exception) { /* only the facts above, then */ }
            return part;
        }

        /// <summary>The facts Revit's filters are most often made on: the system (type, name, classification; a cable tray's service type), the
        /// workset, Mark and Comments.</summary>
        private static void Facts(Document doc, Element element, I2rPart part)
        {
            string Shown(BuiltInParameter which)
            {
                Parameter p = element.get_Parameter(which);
                if (p == null || !p.HasValue) return "";
                string text = p.StorageType == StorageType.String ? p.AsString() : p.AsValueString();
                return (text ?? "").Trim();
            }
            part.SystemType = Shown(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM);
            if (part.SystemType.Length == 0) part.SystemType = Shown(BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM);
            if (part.SystemType.Length == 0) part.SystemType = Shown(BuiltInParameter.RBS_CTC_SERVICE_TYPE);
            part.SystemName = Shown(BuiltInParameter.RBS_SYSTEM_NAME_PARAM);
            part.SystemClass = Shown(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM);
            part.Mark = Shown(BuiltInParameter.ALL_MODEL_MARK);
            part.Comments = Shown(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
            if (doc.IsWorkshared && element.WorksetId != WorksetId.InvalidWorksetId)
                part.Workset = doc.GetWorksetTable().GetWorkset(element.WorksetId)?.Name ?? "";
        }

        private static string Text(Parameter parameter)
        {
            return parameter == null || parameter.StorageType != StorageType.String ? "" : (parameter.AsString() ?? "").Trim();
        }

        /// <summary>A material as the viewer takes it.</summary>
        private struct Skin { internal int Coat, Finish; }

        private static void Draw(Document doc, GeometryElement geometry, I2rSceneWriter writer, Dictionary<ElementId, Skin> materials, Skin plain, Func<Material, Skin> look)
        {
            if (geometry == null) return;
            foreach (GeometryObject one in geometry)
            {
                if (one is GeometryInstance instance) Draw(doc, instance.GetInstanceGeometry(), writer, materials, plain, look);
                else if (one is Solid solid)
                {
                    foreach (Face face in solid.Faces)
                        using (Mesh mesh = face.Triangulate(0.4)) Draw(mesh, writer, Shade(doc, face.MaterialElementId, materials, plain, look));
                }
                else if (one is Mesh mesh) Draw(mesh, writer, Shade(doc, mesh.MaterialElementId, materials, plain, look));
            }
        }

        private static void Draw(Mesh mesh, I2rSceneWriter writer, Skin skin)
        {
            if (mesh == null || mesh.NumTriangles == 0) return;
            IList<XYZ> vertices = mesh.Vertices;
            var corners = new double[vertices.Count * 3];
            for (int index = 0; index < vertices.Count; index++)
            {
                XYZ at = vertices[index];
                corners[index * 3] = at.X;
                corners[index * 3 + 1] = at.Y;
                corners[index * 3 + 2] = at.Z;
            }
            var triangles = new int[mesh.NumTriangles * 3];
            for (int index = 0; index < mesh.NumTriangles; index++)
            {
                MeshTriangle triangle = mesh.get_Triangle(index);
                for (int corner = 0; corner < 3; corner++) triangles[index * 3 + corner] = (int)triangle.get_Index(corner);
            }
            writer.Shape(corners, triangles, skin.Coat, skin.Finish);
        }

        private static Skin Shade(Document doc, ElementId id, Dictionary<ElementId, Skin> materials, Skin plain, Func<Material, Skin> look)
        {
            if (id == null || id == ElementId.InvalidElementId) return plain;
            if (!materials.TryGetValue(id, out Skin skin)) materials[id] = skin = look(doc.GetElement(id) as Material);
            return skin;
        }

        /// <summary>The category's own colour, for what has no material.</summary>
        private static Skin Plain(Category category, Dictionary<ElementId, Skin> plains, Func<Material, Skin> look)
        {
            if (plains.TryGetValue(category.Id, out Skin skin)) return skin;
            try { skin = look(category.Material); }
            catch (Exception) { skin = look(null); }
            return plains[category.Id] = skin;
        }

        private static int Coat(Material material)
        {
            Color colour = material?.Color;
            return colour == null || !colour.IsValid ? I2rSceneWriter.Coat(0xB0, 0xB0, 0xB0, material == null ? 0 : material.Transparency) : I2rSceneWriter.Coat(colour.Red, colour.Green, colour.Blue, material.Transparency);
        }
    }
}
