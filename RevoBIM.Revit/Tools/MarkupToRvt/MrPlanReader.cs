using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevoBIM.Tools.MarkupToRvt
{
    /// <summary>
    /// The lines of a plan as Revit draws it: visibility, filters, links and hidden lines are Revit's own business. Every element's visible
    /// lines come between its OnElementBegin2D and OnElementEnd2D as straight pieces in the model's coordinates, links included (for a view
    /// forced to hidden line). OnCurve and the face calls also give what is hidden, so what they bring is only counted. A call that fails is
    /// remembered and the rest goes on: Revit would drop it without a word.
    /// </summary>
    internal sealed class MrPlanLines : IExportContext2D
    {
        private const double Mm = 304.8;
        private const int MostChecked = 500;
        private static readonly HashSet<BuiltInCategory> Provable = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_Walls, BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_CableTray, BuiltInCategory.OST_StructuralColumns,
        };

        private sealed class Pen { internal MrLayer Layer; internal readonly List<float> Xy = new List<float>(); }

        private readonly Document host;
        private readonly Func<bool> stopped;
        private readonly Dictionary<string, Pen> pens = new Dictionary<string, Pen>();
        private readonly Dictionary<long, RevitLinkInstance> links = new Dictionary<long, RevitLinkInstance>();
        private double[] origin;

        private string category = "Other", from = "";
        private Pen pen;
        private int penColour = -2;
        private double[] allowed; // where the element being drawn is, by its own box: x and y, low and high
        private bool drew;
        private double miss; // how far its lines go outside that box
        private string element = "";

        private sealed class Tally { internal int Checked; internal readonly List<KeyValuePair<double, string>> Out = new List<KeyValuePair<double, string>>(); }
        private readonly Dictionary<string, Tally> tallies = new Dictionary<string, Tally>();

        internal int Checked, Agreed;
        private int elements, segments, polylines, curves, edges, faces, instances, linked, failures;
        private string firstFailure;
        /// <summary>What Revit handed over, for the log.</summary>
        internal string Came
        {
            get
            {
                return elements + " elements, " + segments + " segments, " + polylines + " polylines, " + curves + " curves, " + edges + " edges, " + faces + " faces, " + instances + " instances, " + linked + " links" +
                       (failures > 0 ? ", " + failures + " calls failed, first: " + firstFailure : "");
            }
        }

        private void Safely(Action what)
        {
            try { what(); }
            catch (Exception error) { if (failures++ == 0) firstFailure = error.ToString().Replace("\r", "").Replace("\n", " "); }
        }

        /// <summary>
        /// The models that are out of place. Judged one by one, by most of their elements: a link put in the wrong place has nearly all of its
        /// elements out, while a few out are walls that Revit draws past their own box, at a join or a sweep.
        /// </summary>
        internal string Astray { get { string names = string.Join(", ", tallies.Where(one => one.Value.Checked >= 3 && one.Value.Out.Count * 2 > one.Value.Checked).Select(one => one.Key)); return names.Length == 0 ? null : names; } }

        /// <summary>For the log: how many were out in each model, by how much, and the worst of them.</summary>
        internal string Misses
        {
            get
            {
                return string.Join("; ", tallies.Where(one => one.Value.Out.Count > 0).Select(one =>
                {
                    var worst = one.Value.Out.OrderByDescending(miss => miss.Key).ToList();
                    return one.Key + ": " + worst.Count + " of " + one.Value.Checked + " out, half by under " + worst[worst.Count / 2].Key.ToString("0") + " mm, worst " + string.Join(", ", worst.Take(6).Select(miss => miss.Value + " " + miss.Key.ToString("0") + " mm"));
                }));
            }
        }

        internal MrPlanLines(Document host, double level, Func<bool> stopped) { this.host = host; this.level = level; this.stopped = stopped; }

        private readonly double level;
        private Element mine; // the element being drawn, when it is one to list
        private readonly HashSet<long> listed = new HashSet<long>();
        internal readonly List<MrElement> Elements = new List<MrElement>();

        /// <summary>What the app needs to say which element a comment is about.</summary>
        private void List(Element element)
        {
            BoundingBoxXYZ box = element.get_BoundingBox(null);
            if (box == null || !listed.Add(element.Id.Value)) return;
            string Text(Element of, params BuiltInParameter[] from)
            {
                foreach (BuiltInParameter one in from)
                {
                    Parameter found = of?.get_Parameter(one);
                    string text = found == null || !found.HasValue ? null : found.StorageType == StorageType.String ? found.AsString() : found.AsValueString();
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
                return null;
            }
            double Round(double feet) { return Math.Round(feet * Mm, 1); }
            var type = host.GetElement(element.GetTypeId()) as ElementType;
            var one1 = new MrElement
            {
                Id = element.Id.Value, Category = element.Category?.Name ?? "", Name = type == null ? element.Name : type.FamilyName + ": " + type.Name,
                Size = Text(element, BuiltInParameter.RBS_CALCULATED_SIZE), System = Text(element, BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM, BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM, BuiltInParameter.RBS_SYSTEM_NAME_PARAM),
                Mark = Text(type, BuiltInParameter.ALL_MODEL_TYPE_MARK) ?? Text(element, BuiltInParameter.ALL_MODEL_MARK),
                Low = Round(box.Min.Z - level), High = Round(box.Max.Z - level), Box = new[] { Round(box.Min.X), Round(box.Min.Y), Round(box.Max.X), Round(box.Max.Y) },
            };
            if (element is MEPCurve && (element.Location as LocationCurve)?.Curve is Line run) one1.Line = new[] { Round(run.GetEndPoint(0).X), Round(run.GetEndPoint(0).Y), Round(run.GetEndPoint(1).X), Round(run.GetEndPoint(1).Y) };
            Elements.Add(one1);
        }

        internal MrLines Result()
        {
            var lines = new MrLines { OriginX = origin?[0] ?? 0, OriginY = origin?[1] ?? 0 };
            foreach (Pen one in pens.Values.Where(p => p.Xy.Count > 0)) { one.Layer.Xy = one.Xy.ToArray(); lines.Layers.Add(one.Layer); }
            return lines;
        }

        public RenderNodeAction OnElementBegin2D(ElementNode node)
        {
            elements++;
            pen = null; penColour = -2; allowed = null; drew = false; miss = 0; mine = null;
            category = "Other"; from = "";
            Safely(() => Begin(node));
            return RenderNodeAction.Proceed;
        }

        private void Begin(ElementNode node)
        {
            Element element = node.Document?.GetElement(node.ElementId);
            RevitLinkInstance link = Link(node.LinkInstanceId);
            Category own = element?.Category;
            if (link == null && own != null && own.CategoryType == CategoryType.Model && (element is MEPCurve || element is FamilyInstance)) mine = element;
            category = own == null ? "Other" : element is ImportInstance ? "CAD: " + own.Name : own.Name;
            from = link == null ? "" : node.Document.Title;
            if (own != null && Checked < MostChecked && Provable.Contains(own.BuiltInCategory)) { allowed = Box(element, link, node.Document); this.element = category + " " + element.Id.Value; }
        }

        public void OnElementEnd2D(ElementNode node)
        {
            if (mine != null && drew) Safely(() => List(mine));
            if (allowed == null || !drew) return;
            Checked++;
            string source = from.Length == 0 ? "this model" : from;
            if (!tallies.TryGetValue(source, out Tally tally)) tallies[source] = tally = new Tally();
            tally.Checked++;
            if (miss > 0) tally.Out.Add(new KeyValuePair<double, string>(miss, element)); else Agreed++;
        }

        private RevitLinkInstance Link(ElementId id)
        {
            if (id == null || id == ElementId.InvalidElementId) return null;
            if (!links.TryGetValue(id.Value, out RevitLinkInstance link)) links[id.Value] = link = host.GetElement(id) as RevitLinkInstance;
            return link;
        }

        /// <summary>The element's own box, put where its link is: where its lines must be if the coordinates are right.</summary>
        private static double[] Box(Element element, RevitLinkInstance link, Document doc)
        {
            BoundingBoxXYZ box = element.get_BoundingBox(null);
            if (box == null) return null;
            Transform place = Transform.Identity;
            if (link != null)
            {
                // A link inside a link: the way to it is not known here, so it is not judged.
                if (link.GetLinkDocument()?.Equals(doc) != true) return null;
                place = link.GetTotalTransform();
            }
            double[] area = null;
            foreach (double x in new[] { box.Min.X, box.Max.X }) foreach (double y in new[] { box.Min.Y, box.Max.Y }) foreach (double z in new[] { box.Min.Z, box.Max.Z })
            {
                XYZ at = place.OfPoint(box.Transform.OfPoint(new XYZ(x, y, z)));
                if (area == null) area = new[] { at.X, at.Y, at.X, at.Y };
                area[0] = Math.Min(area[0], at.X); area[1] = Math.Min(area[1], at.Y); area[2] = Math.Max(area[2], at.X); area[3] = Math.Max(area[3], at.Y);
            }
            const double slack = 25;
            return new[] { area[0] * Mm - slack, area[1] * Mm - slack, area[2] * Mm + slack, area[3] * Mm + slack };
        }

        private void Add(XYZ a, XYZ b, LineProperties look)
        {
            double x1 = a.X * Mm, y1 = a.Y * Mm, x2 = b.X * Mm, y2 = b.Y * Mm;
            if (Math.Abs(x1 - x2) + Math.Abs(y1 - y2) < 0.05) return; // seen from above it is a point
            if (origin == null) origin = new[] { Math.Round(x1), Math.Round(y1) };
            int colour = -1;
            if (look != null && look.Color != null && look.Color.IsValid) colour = look.Color.Red << 16 | look.Color.Green << 8 | look.Color.Blue;
            if (pen == null || colour != penColour)
            {
                string key = from + "\n" + category + "\n" + colour;
                if (!pens.TryGetValue(key, out pen)) pens[key] = pen = new Pen { Layer = new MrLayer { Name = category, From = from, Colour = colour } };
                penColour = colour;
            }
            pen.Xy.Add((float)(x1 - origin[0])); pen.Xy.Add((float)(y1 - origin[1])); pen.Xy.Add((float)(x2 - origin[0])); pen.Xy.Add((float)(y2 - origin[1]));
            drew = true;
            if (allowed != null) miss = Math.Max(miss, Math.Max(Outside(x1, y1), Outside(x2, y2)));
        }

        private double Outside(double x, double y) { return Math.Max(0, Math.Max(Math.Max(allowed[0] - x, x - allowed[2]), Math.Max(allowed[1] - y, y - allowed[3]))); }

        public void OnLineSegment(LineSegment segment) { segments++; Safely(() => Add(segment.StartPoint, segment.EndPoint, segment.LineProperties)); }

        public void OnPolylineSegments(PolylineSegments segments)
        {
            polylines++;
            Safely(() =>
            {
                IList<XYZ> points = segments.GetVertices();
                for (int n = 1; n < points.Count; n++) Add(points[n - 1], points[n], segments.LineProperties);
            });
        }

        public bool Start() { return true; }
        public void Finish() { }
        public bool IsCanceled() { return stopped(); }
        public RenderNodeAction OnViewBegin(ViewNode node) { return RenderNodeAction.Proceed; }
        public void OnViewEnd(ElementId id) { }
        public RenderNodeAction OnElementBegin(ElementId id) { return RenderNodeAction.Proceed; }
        public void OnElementEnd(ElementId id) { }
        public RenderNodeAction OnInstanceBegin(InstanceNode node) { instances++; return RenderNodeAction.Proceed; }
        public void OnInstanceEnd(InstanceNode node) { }
        public RenderNodeAction OnLinkBegin(LinkNode node) { linked++; return RenderNodeAction.Proceed; }
        public void OnLinkEnd(LinkNode node) { }
        public RenderNodeAction OnFaceBegin(FaceNode node) { faces++; return RenderNodeAction.Proceed; }
        public void OnFaceEnd(FaceNode node) { }
        public RenderNodeAction OnCurve(CurveNode node) { curves++; return RenderNodeAction.Proceed; }
        public RenderNodeAction OnPolyline(PolylineNode node) { curves++; return RenderNodeAction.Proceed; }
        public RenderNodeAction OnFaceEdge2D(FaceEdgeNode node) { edges++; return RenderNodeAction.Proceed; }
        public RenderNodeAction OnFaceSilhouette2D(FaceSilhouetteNode node) { edges++; return RenderNodeAction.Proceed; }
        public void OnText(TextNode node) { }
        public void OnRPC(RPCNode node) { }
        public void OnLight(LightNode node) { }
        public void OnMaterial(MaterialNode node) { }
        public void OnPolymesh(PolymeshTopology node) { }
    }

    /// <summary>Reads a plan for the app: its linework, grids, rooms, crop and which way it is turned. Changes nothing.</summary>
    internal static class MrPlanReader
    {
        private const double Mm = 304.8;

        /// <summary>The plans that can be sent, by level and then name.</summary>
        internal static List<ViewPlan> Plans(Document doc)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .Where(view => !view.IsTemplate && view.GenLevel != null && (view.ViewType == ViewType.FloorPlan || view.ViewType == ViewType.CeilingPlan || view.ViewType == ViewType.EngineeringPlan))
                .OrderBy(view => view.GenLevel.ProjectElevation).ThenBy(view => view.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        internal static string Kind(ViewPlan view) { return view.ViewType == ViewType.CeilingPlan ? "Ceiling plan" : view.ViewType == ViewType.EngineeringPlan ? "Structural plan" : "Floor plan"; }

        /// <summary>Reads the plan and writes it into the job. Null when it was stopped.</summary>
        internal static MrPlan Send(Document doc, ViewPlan view, string folder, Func<bool> stopped)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var plan = new MrPlan
            {
                Id = view.UniqueId, Name = view.Name, Kind = Kind(view), Level = view.GenLevel.Name, LevelMm = Math.Round(view.GenLevel.ProjectElevation * Mm, 3), Scale = view.Scale,
                Right = new[] { view.RightDirection.X, view.RightDirection.Y }, Up = new[] { view.UpDirection.X, view.UpDirection.Y }, Sent = MrJob.Now(),
            };

            // The first real plan (Revit 2023, 23 December) gave nothing without the geometric objects, whatever the API's notes say.
            MrPlanLines context = Export(doc, view, true, DisplayStyle.HLR, stopped);
            if (stopped()) return null;
            MrLines lines = context.Result();
            if (lines.Count == 0)
            {
                MrPlanLines other = Export(doc, view, false, DisplayStyle.HLR, stopped);
                if (stopped()) return null;
                if (other.Result().Count > 0) { context = other; lines = other.Result(); }
                // Only to know why: wireframe also gives what is hidden, and not all of it in the model's coordinates.
                else Export(doc, view, true, DisplayStyle.Wireframe, stopped);
                if (stopped()) return null;
            }
            plan.Checked = context.Checked;
            plan.Agreed = context.Agreed;
            plan.Astray = context.Astray;
            if (lines.Count == 0) plan.Notes.Add("Revit gave no lines for this plan. The log says what it did give: send it to RevoBIM.");
            if (!plan.Proven) plan.Notes.Add("Most of the walls and services checked in " + plan.Astray + " are not where Revit says they are. Do not align a drawing to this plan; send the log to RevoBIM.");

            Try(plan, "The crop region", () => plan.Crop = Crop(view));
            Try(plan, "The grids", () => Grids(doc, view, plan));
            Try(plan, "The rooms", () => Rooms(doc, view, plan));

            string key = MrJob.KeyFor(view.UniqueId), place = MrJob.ViewOf(folder, key);
            plan.Lines = "lines_" + DateTime.Now.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture) + ".mrl";
            lines.Write(Path.Combine(place, plan.Lines));
            plan.Elements = "elements_" + plan.Lines.Substring(6, plan.Lines.Length - 10) + ".json";
            MrFile.Write(Path.Combine(place, plan.Elements), new MrElements { Elements = context.Elements });
            MrFile.Write(MrJob.PlanOf(folder, key), plan);
            foreach (string old in Directory.GetFiles(place, "elements_*.json").Where(file => Path.GetFileName(file) != plan.Elements)) MrFile.Delete(old);
            foreach (string old in Directory.GetFiles(place, "lines_*.mrl").Where(file => Path.GetFileName(file) != plan.Lines)) MrFile.Delete(old);
            MrLog.Write("plan sent: " + plan.Name + " (" + plan.Kind + ", level " + plan.Level + " at " + plan.LevelMm + ", 1:" + plan.Scale + ") | " + lines.Count + " lines in " + lines.Layers.Count + " layers, " + context.Elements.Count + " elements, " + plan.Grids.Count +
                        " grids, " + plan.Rooms.Count + " rooms | position check " + plan.Agreed + " of " + plan.Checked + (context.Misses.Length > 0 ? " (" + context.Misses + ")" : "") + " | " + clock.ElapsedMilliseconds + " ms" +
                        string.Concat(plan.Notes.Select(note => " | " + note)));
            return plan;
        }

        private static MrPlanLines Export(Document doc, ViewPlan view, bool geometric, DisplayStyle style, Func<bool> stopped)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var context = new MrPlanLines(doc, view.GenLevel.ProjectElevation, stopped);
            string trouble = "";
            try
            {
                using (var exporter = new CustomExporter(doc, context) { IncludeGeometricObjects = geometric, Export2DIncludingAnnotationObjects = false, Export2DGeometricObjectsIncludingPatternLines = false,
                                                                        Export2DForceDisplayStyle = style, ShouldStopOnError = false })
                    exporter.Export(view);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException error) { trouble = " | refused: " + error.Message; }
            MrLog.Write("export of " + view.Name + " (view style " + view.DisplayStyle + ", " + style + (geometric ? "" : ", no geometric objects") + "): " + context.Came + " | " + clock.ElapsedMilliseconds + " ms" + trouble);
            return context;
        }

        private static void Try(MrPlan plan, string what, Action read)
        {
            try { read(); }
            catch (Exception error) { plan.Notes.Add(what + " could not be read: " + error.Message); MrLog.Write(what + " of " + plan.Name + ": " + error); }
        }

        private static double[][] Crop(ViewPlan view)
        {
            if (!view.CropBoxActive) return null;
            CurveLoop loop = view.GetCropRegionShapeManager().GetCropShape().FirstOrDefault();
            return loop?.SelectMany(curve => curve.Tessellate().Skip(1)).Select(Flat).ToArray();
        }

        private static double[] Flat(XYZ at) { return new[] { Math.Round(at.X * Mm, 3), Math.Round(at.Y * Mm, 3) }; }

        private static IEnumerable<RevitLinkInstance> Links(Document doc, View view) { return new FilteredElementCollector(doc, view.Id).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().Where(link => link.GetLinkDocument() != null); }

        /// <summary>The model's own as the plan shows them, and the links': these are what drawings are lined up to.</summary>
        private static void Grids(Document doc, ViewPlan view, MrPlan plan)
        {
            foreach (Grid grid in new FilteredElementCollector(doc, view.Id).OfClass(typeof(Grid)).Cast<Grid>())
            {
                IList<Curve> shown = null;
                try { shown = grid.GetCurvesInView(DatumExtentType.ViewSpecific, view); } catch (Autodesk.Revit.Exceptions.ApplicationException) { }
                Add(plan, grid, shown != null && shown.Count > 0 ? shown[0] : grid.Curve, null, null);
            }
            foreach (RevitLinkInstance link in Links(doc, view))
            {
                Document there = link.GetLinkDocument();
                Transform place = link.GetTotalTransform();
                foreach (Grid grid in new FilteredElementCollector(there).OfClass(typeof(Grid)).Cast<Grid>()) Add(plan, grid, grid.Curve, place, there.Title);
            }
        }

        private static void Add(MrPlan plan, Grid grid, Curve curve, Transform place, string from)
        {
            if (curve == null || !curve.IsBound) return;
            IList<XYZ> points = curve is Line ? new[] { curve.GetEndPoint(0), curve.GetEndPoint(1) } : curve.Tessellate();
            plan.Grids.Add(new MrGrid { Name = grid.Name, From = from, Points = points.Select(p => Flat(place == null ? p : place.OfPoint(p))).ToArray() });
        }

        /// <summary>Rooms at the plan's level, the links' included: their levels are compared by height, as their names need not match.</summary>
        private static void Rooms(Document doc, ViewPlan view, MrPlan plan)
        {
            double level = view.GenLevel.ProjectElevation;
            Rooms(doc, null, null, level, plan);
            foreach (RevitLinkInstance link in Links(doc, view)) Rooms(link.GetLinkDocument(), link.GetTotalTransform(), link.GetLinkDocument().Title, level, plan);
        }

        private static void Rooms(Document doc, Transform place, string from, double level, MrPlan plan)
        {
            foreach (Room room in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>())
            {
                if (room.Area <= 0 || room.Level == null || !(room.Location is LocationPoint spot)) continue;
                XYZ floor = new XYZ(spot.Point.X, spot.Point.Y, room.Level.ProjectElevation);
                if (place != null) floor = place.OfPoint(floor);
                if (Math.Abs(floor.Z - level) * Mm > 500) continue;
                string name = room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString();
                plan.Rooms.Add(new MrSpot { Name = string.IsNullOrEmpty(name) ? room.Name : name, Number = room.Number, From = from, At = Flat(floor) });
            }
        }
    }
}
