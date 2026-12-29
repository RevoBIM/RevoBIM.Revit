using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.LegendScaler
{
    /// <summary>What a view holds.</summary>
    internal sealed class LsReading
    {
        public readonly List<LsItem> Items = new List<LsItem>();
        /// <summary>
        /// The element behind each item. By id, not by Element: one drawn again gets a new id, and an Element object is no good
        /// after the step that deleted it has been undone.
        /// </summary>
        public readonly Dictionary<long, ElementId> Ids = new Dictionary<long, ElementId>();
        public int Groups;
        /// <summary>Drawn, but with nothing to measure.</summary>
        public readonly List<long> Lost = new List<long>();
    }

    /// <summary>What the window shows about a view.</summary>
    internal sealed class LsSnapshot
    {
        public bool Ok;
        public string Message = "";
        /// <summary>The model it was read from. Checked before every use: element ids mean nothing in another one.</summary>
        public Document Doc;
        public long ViewKey = -1;
        public string Name = "", Word = "", ScaleName = "", Template = "";
        public int Scale;
        public List<string> Sheets = new List<string>();
        public List<LsItem> Items = new List<LsItem>();

        public int Dims { get { return Items.Count(i => i.Kind == LsKind.Dim); } }
        public int Imports { get { return Items.Count(i => i.Kind == LsKind.Import); } }
    }

    /// <summary>What an element looks like in a view, as curves and polylines, each with its graphics style.</summary>
    internal sealed class LsDrawing
    {
        public readonly List<KeyValuePair<Curve, ElementId>> Curves = new List<KeyValuePair<Curve, ElementId>>();
        public readonly List<KeyValuePair<List<LsPoint>, ElementId>> Chains = new List<KeyValuePair<List<LsPoint>, ElementId>>();
        public int Fills;
        /// <summary>Real 3D, which has no single flat outline.</summary>
        public bool Solid;
    }

    /// <summary>Reads a legend or drafting view. Nothing here changes the model.</summary>
    internal static class LsReader
    {
        public static LsPoint Flat(XYZ p) { return new LsPoint(p.X, p.Y); }

        // ---------------------------------------------------------- which view

        public static bool IsScalable(View view)
        {
            return view != null && !view.IsTemplate && (view.ViewType == ViewType.Legend || view.ViewType == ViewType.DraftingView);
        }

        /// <summary>
        /// The open legend or drafting view; or, with a sheet open, the one whose viewport is selected; or one picked in the
        /// Project Browser.
        /// </summary>
        public static View FindView(UIDocument uidoc)
        {
            if (IsScalable(uidoc.ActiveView)) return uidoc.ActiveView;
            foreach (ElementId id in uidoc.Selection.GetElementIds())
            {
                Element element = uidoc.Document.GetElement(id);
                var port = element as Viewport;
                var view = (port == null ? element : uidoc.Document.GetElement(port.ViewId)) as View;
                if (IsScalable(view)) return view;
            }
            return null;
        }

        /// <summary>The view template that holds this view's scale, or null.</summary>
        public static View ScaleTemplate(Document doc, View view)
        {
            var template = doc.GetElement(view.ViewTemplateId) as View;
            if (template == null) return null;
            var free = new HashSet<long>(template.GetNonControlledTemplateParameterIds().Select(i => i.Value));
            var scales = new HashSet<long>
            {
                (long)BuiltInParameter.VIEW_SCALE, (long)BuiltInParameter.VIEW_SCALE_PULLDOWN_METRIC, (long)BuiltInParameter.VIEW_SCALE_PULLDOWN_IMPERIAL,
            };
            return template.GetTemplateParameterIds().Any(i => scales.Contains(i.Value) && !free.Contains(i.Value)) ? template : null;
        }

        /// <summary>The name shown in place of the scale, such as N.T.S., or nothing.</summary>
        public static string ScaleName(View view)
        {
            Parameter has = view.get_Parameter(BuiltInParameter.VIEW_SCALE_HAVENAME), name = view.get_Parameter(BuiltInParameter.VIEW_SCALE_CUSTOMNAME);
            return has == null || name == null || has.AsInteger() != 1 ? "" : LsText.Clean(name.AsString());
        }

        public static List<Viewport> Viewports(Document doc, View view)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>()
                .Where(p => p.ViewId.Value == view.Id.Value && doc.GetElement(p.SheetId) != null).ToList();
        }

        public static string SheetNumber(Document doc, Viewport port)
        {
            var sheet = doc.GetElement(port.SheetId) as ViewSheet;
            return sheet == null ? "a sheet" : sheet.SheetNumber;
        }

        // ---------------------------------------------------------- measuring

        /// <summary>The element's box in the view. A hidden element has none there, so its own box stands in.</summary>
        public static LsBox BoxIn(Element element, View view)
        {
            foreach (View where in new[] { view, null })
            {
                BoundingBoxXYZ b = null;
                try { b = element.get_BoundingBox(where); } catch (Exception) { }
                if (b != null) return new LsBox(b.Min.X, b.Min.Y, b.Max.X, b.Max.Y);
            }
            return null;
        }

        public static List<LsPoint> CurvePoints(Curve curve, int most = 24)
        {
            List<LsPoint> points;
            try { points = curve.Tessellate().Select(Flat).ToList(); }
            catch (Exception) { points = new List<LsPoint> { Flat(curve.GetEndPoint(0)), Flat(curve.GetEndPoint(1)) }; }
            if (points.Count <= most) return points;
            double step = (points.Count - 1) / (double)(most - 1);
            return Enumerable.Range(0, most).Select(i => points[(int)Math.Round(i * step)]).ToList();
        }

        /// <summary>Each loop of a region's outline as one polyline.</summary>
        public static List<List<LsPoint>> Outline(FilledRegion region)
        {
            return region.GetBoundaries().Select(loop => loop.SelectMany(c => CurvePoints(c, 12)).ToList()).Where(s => s.Count > 0).ToList();
        }

        public static LsPoint? LocationPoint(Element element)
        {
            var where = element.Location as LocationPoint;
            try { return where == null ? (LsPoint?)null : Flat(where.Point); }
            catch (Exception) { return null; }
        }

        /// <summary>
        /// The text on its own. Revit's box takes in the leaders as well, which would have a note overlapping everything it
        /// points at.
        /// </summary>
        private static LsBox TextBox(TextNote note, View view)
        {
            if (note.LeaderCount == 0) return BoxIn(note, view);
            LsPoint at = Flat(note.Coord);
            double w = note.Width * view.Scale, h = note.Height * view.Scale;
            double left = at.X, top = at.Y;
            if (note.HorizontalAlignment == HorizontalTextAlignment.Center) left -= w / 2.0;
            else if (note.HorizontalAlignment == HorizontalTextAlignment.Right) left -= w;
            if (note.VerticalAlignment == VerticalTextAlignment.Middle) top += h / 2.0;
            else if (note.VerticalAlignment == VerticalTextAlignment.Bottom) top += h;
            return new LsBox(left, top - h, left + w, top);
        }

        public static IList<Leader> LeadersOf(Element element)
        {
            var note = element as TextNote;
            if (note != null) return note.GetLeaders();
            var symbol = element as AnnotationSymbol;
            return symbol != null ? symbol.GetLeaders() : new List<Leader>();
        }

        private static List<LsLeader> LeaderPoints(Element element)
        {
            var points = new List<LsLeader>();
            IList<Leader> leaders;
            try { leaders = LeadersOf(element); } catch (Exception) { return points; }
            foreach (Leader leader in leaders)
            {
                try { points.Add(new LsLeader(false, Flat(leader.End))); } catch (Exception) { }
                try { points.Add(new LsLeader(true, Flat(leader.Elbow))); } catch (Exception) { }   // a straight one has none
            }
            return points;
        }

        /// <summary>A tag's elbows, and its leader ends where they are free. An attached end follows the element by itself.</summary>
        private static List<LsLeader> TagPoints(IndependentTag tag)
        {
            var points = new List<LsLeader>();
            try
            {
                if (!tag.HasLeader) return points;
                foreach (Reference reference in tag.GetTaggedReferences())
                {
                    try
                    {
                        if (tag.LeaderEndCondition == LeaderEndCondition.Free) points.Add(new LsLeader(false, Flat(tag.GetLeaderEnd(reference))));
                    }
                    catch (Exception)
                    {
                    }
                    try
                    {
                        if (tag.HasLeaderElbow(reference)) points.Add(new LsLeader(true, Flat(tag.GetLeaderElbow(reference))));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return points;
        }

        /// <summary>
        /// A wall, floor or pipe sample's Host Length, when that is what sets its size. Doors carry the parameter too, for the
        /// wall they are shown in, and theirs is left alone unless it is what is seen.
        /// </summary>
        private static double? HostLength(Element element, LsBox box)
        {
            Parameter p = element.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_LENGTH);
            if (p == null || p.IsReadOnly || !p.HasValue) return null;
            double value = p.AsDouble(), near = 0.02 * value;
            bool shows = Math.Abs(box.Width - value) < near || Math.Abs(box.Height - value) < near;
            return value > 0 && shows ? value : (double?)null;
        }

        // ---------------------------------------------------------- geometry

        public static LsDrawing DrawingOf(Document doc, Element element, View view)
        {
            var drawing = new LsDrawing();
            Walk(doc, element.get_Geometry(new Options { View = view }), view, drawing);
            return drawing;
        }

        private static void Walk(Document doc, GeometryElement things, View view, LsDrawing drawing)
        {
            if (things == null) return;
            foreach (GeometryObject thing in things)
            {
                if (drawing.Solid) return;   // nobody has a use for the rest
                ElementId style = thing.GraphicsStyleId;
                var instance = thing as GeometryInstance;
                if (instance != null)
                {
                    Walk(doc, instance.GetInstanceGeometry(), view, drawing);
                    continue;
                }
                if (LayerOff(doc, style, view)) continue;
                var chain = thing as PolyLine;
                var curve = thing as Curve;
                var solid = thing as Solid;
                if (chain != null) drawing.Chains.Add(new KeyValuePair<List<LsPoint>, ElementId>(chain.GetCoordinates().Select(Flat).ToList(), style));
                else if (curve != null) drawing.Curves.Add(new KeyValuePair<Curve, ElementId>(curve, style));
                else if (solid != null && Math.Abs(solid.Volume) > 1e-9) drawing.Solid = true;
                else if (solid != null && solid.Edges.Size > 0)
                {
                    drawing.Fills++;
                    foreach (Edge edge in solid.Edges) drawing.Curves.Add(new KeyValuePair<Curve, ElementId>(edge.AsCurve(), style));
                }
            }
        }

        public static Category LayerOf(Document doc, ElementId style)
        {
            var found = doc.GetElement(style) as GraphicsStyle;
            return found == null ? null : found.GraphicsStyleCategory;
        }

        private static bool LayerOff(Document doc, ElementId style, View view)
        {
            try
            {
                Category layer = LayerOf(doc, style);
                return layer != null && view.GetCategoryHidden(layer.Id);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ---------------------------------------------------------- the elements

        private static readonly HashSet<long> Skip = new HashSet<long>
        {
            (long)BuiltInCategory.OST_SketchLines, (long)BuiltInCategory.OST_Constraints, (long)BuiltInCategory.OST_WeakDims,
            (long)BuiltInCategory.OST_Views, (long)BuiltInCategory.OST_Viewports, (long)BuiltInCategory.OST_Sheets,
        };

        private static bool IsLegendComponent(Element element)
        {
            return element.Category != null && element.Category.Id.Value == (long)BuiltInCategory.OST_LegendComponents;
        }

        /// <summary>The view's own workings: sketches, its work plane grid.</summary>
        private static bool IsWorking(Element element)
        {
            return element is Group || element is Sketch || element is SketchPlane || (element.Category != null && Skip.Contains(element.Category.Id.Value));
        }

        /// <summary>
        /// Everything the view owns, hidden things included: a collector on the view alone returns only what is showing, and the
        /// rest would be left behind at the old spacing.
        /// </summary>
        public static List<Element> Collect(Document doc, View view)
        {
            var seen = new HashSet<long> { view.Id.Value };
            var found = new List<Element>();
            foreach (FilteredElementCollector collector in new[] { new FilteredElementCollector(doc).OwnedByView(view.Id), new FilteredElementCollector(doc, view.Id) })
                foreach (Element element in collector.WhereElementIsNotElementType())
                    if ((element.OwnerViewId.Value == view.Id.Value || IsLegendComponent(element)) && seen.Add(element.Id.Value)) found.Add(element);
            return found;
        }

        /// <summary>One element as an item, or null for something with nothing to place.</summary>
        private static LsItem ReadItem(Element element, View view)
        {
            if (IsWorking(element)) return null;
            long key = element.Id.Value;

            var note = element as TextNote;
            if (note != null)
            {
                LsBox text;
                try { text = TextBox(note, view); } catch (Exception) { text = BoxIn(note, view); }
                return new LsItem(key, LsKind.Text, text, Flat(note.Coord)) { Leaders = LeaderPoints(note) };
            }

            var tag = element as IndependentTag;
            if (tag != null) return new LsItem(key, LsKind.Tag, BoxIn(tag, view), Flat(tag.TagHeadPosition)) { Leaders = TagPoints(tag) };

            var line = element as CurveElement;
            if (line != null)
            {
                List<LsPoint> points = CurvePoints(line.GeometryCurve);
                return new LsItem(key, LsKind.Line, LsBox.Of(points)) { Strokes = { points } };
            }

            var region = element as FilledRegion;
            if (region != null)
            {
                List<List<LsPoint>> strokes = Outline(region);
                return strokes.Count == 0 ? null : new LsItem(key, LsKind.Region, LsBox.Union(strokes.Select(LsBox.Of))) { Strokes = strokes };
            }

            LsBox box = BoxIn(element, view);
            LsPoint? at = LocationPoint(element);

            var dimension = element as Dimension;
            if (dimension != null)
            {
                var along = dimension.Curve as Line;
                LsPoint? origin = along == null ? (LsPoint?)null : Flat(along.Origin);
                if (box == null && origin == null) return null;
                var item = new LsItem(key, LsKind.Dim, box ?? new LsBox(origin.Value.X, origin.Value.Y, origin.Value.X, origin.Value.Y), origin) { Straight = origin != null };
                try
                {
                    foreach (Reference reference in dimension.References) item.Refs.Add(reference.ElementId.Value);
                }
                catch (Exception)
                {
                }
                return item;
            }

            if (box == null)
            {
                if (at == null || element is AnnotationSymbol) return null;
                box = new LsBox(at.Value.X, at.Value.Y, at.Value.X, at.Value.Y);
            }
            if (element is AnnotationSymbol) return new LsItem(key, LsKind.Symbol, box, at) { Leaders = LeaderPoints(element) };
            if (element is ImageInstance) return new LsItem(key, LsKind.Image, box);
            if (element is ImportInstance) return new LsItem(key, LsKind.Import, box);
            if (IsLegendComponent(element)) return new LsItem(key, LsKind.Component, box) { Loose = true, Host = HostLength(element, box) };
            if (element.Location is LocationCurve) return new LsItem(key, LsKind.Span, box);
            return new LsItem(key, element is FamilyInstance ? LsKind.Component : LsKind.Other, box);
        }

        /// <summary>False for what has no place on the drawing to keep.</summary>
        private static bool IsDrawn(Element element)
        {
            if (IsWorking(element)) return false;
            return element.Category.CategoryType == CategoryType.Model || element.Category.CategoryType == CategoryType.Annotation;
        }

        /// <summary><paramref name="flat"/>: also find which families are only lines. It goes through all their geometry, so only when that is wanted.</summary>
        public static LsReading ReadItems(Document doc, View view, LsLog log, bool flat = true)
        {
            var reading = new LsReading();
            foreach (Element element in Collect(doc, view))
            {
                long key = element.Id.Value;
                if (element is Group)
                {
                    reading.Groups++;
                    continue;
                }
                try
                {
                    if (element.Category == null) continue;
                    LsItem item = ReadItem(element, view);
                    if (item != null && item.Box != null)
                    {
                        reading.Items.Add(item);
                        reading.Ids[key] = element.Id;
                    }
                    else if (IsDrawn(element))
                    {
                        log.Add("no box: " + element.GetType().Name + " " + key);
                        reading.Lost.Add(key);
                    }
                }
                catch (Exception problem)
                {
                    log.Error("reading " + key, problem);
                    reading.Lost.Add(key);
                }
            }
            if (flat) FindFlat(doc, view, reading, log);
            return reading;
        }

        /// <summary>Which families are nothing but lines. One with a tag is left out: the tag would go with it.</summary>
        private static void FindFlat(Document doc, View view, LsReading reading, LsLog log)
        {
            var tagged = new HashSet<long>();
            foreach (LsItem item in reading.Items.Where(i => i.Kind == LsKind.Tag))
            {
                try
                {
                    tagged.UnionWith(((IndependentTag)doc.GetElement(reading.Ids[item.Key])).GetTaggedLocalElementIds().Select(i => i.Value));
                }
                catch (Exception problem)
                {
                    log.Error("reading a tag", problem);
                }
            }
            foreach (LsItem item in reading.Items.Where(i => i.Kind == LsKind.Component && i.Host == null && !tagged.Contains(i.Key)))
            {
                try
                {
                    LsDrawing seen = DrawingOf(doc, doc.GetElement(reading.Ids[item.Key]), view);
                    item.Flat = !seen.Solid && seen.Curves.Count + seen.Chains.Count > 0;
                }
                catch (Exception problem)
                {
                    log.Error("geometry of " + item.Key, problem);
                }
            }
        }

        // ---------------------------------------------------------- for the window

        public static LsSnapshot Snapshot(UIDocument uidoc, LsLog log)
        {
            if (uidoc == null) return new LsSnapshot { Message = "Open a project first." };
            Document doc = uidoc.Document;
            View view = FindView(uidoc);
            if (view == null) return new LsSnapshot { Message = "Open a legend or a drafting view, or select one on a sheet." };
            LsReading reading = ReadItems(doc, view, log);
            View template = ScaleTemplate(doc, view);
            var shot = new LsSnapshot
            {
                Ok = true, Doc = doc, ViewKey = view.Id.Value, Name = view.Name, Word = view.ViewType == ViewType.Legend ? "Legend" : "Drafting view",
                Scale = view.Scale, ScaleName = ScaleName(view), Template = template == null ? "" : template.Name,
                Sheets = Viewports(doc, view).Select(p => SheetNumber(doc, p)).OrderBy(n => n, StringComparer.Ordinal).ToList(), Items = reading.Items,
            };
            log.Add("read " + shot.Word + " \"" + shot.Name + "\" at " + LsText.Scale(shot.Scale) + ": " + LsText.Contents(shot.Items) + "; " +
                    reading.Groups + " group(s), " + reading.Lost.Count + " unreadable");
            return shot;
        }

        /// <summary>
        /// Enough to tell whether the view needs reading again, without reading it: which view, its scale, its template and how
        /// much it owns.
        /// </summary>
        public static string Glance(UIDocument uidoc)
        {
            View view = uidoc == null ? null : FindView(uidoc);
            if (view == null) return "none";
            int owned = new FilteredElementCollector(uidoc.Document).OwnedByView(view.Id).GetElementCount();
            return string.Join("|", uidoc.Document.Title, view.Id.Value, view.Scale, ScaleName(view), view.ViewTemplateId.Value, owned);
        }

        /// <summary>The view a snapshot was taken of, if it is still the one shown in the same model; else null.</summary>
        public static View Same(UIDocument uidoc, LsSnapshot shot)
        {
            if (uidoc == null || !ModelGuard.IsSame(shot.Doc, uidoc.Document)) return null;
            View view = FindView(uidoc);
            return view != null && view.Id.Value == shot.ViewKey ? view : null;
        }

        public static int Select(UIDocument uidoc, LsSnapshot shot, ICollection<long> keys)
        {
            View view = Same(uidoc, shot);
            if (view == null) return 0;
            List<ElementId> ids = Collect(uidoc.Document, view).Where(e => keys.Contains(e.Id.Value)).Select(e => e.Id).ToList();
            uidoc.Selection.SetElementIds(ids);
            return ids.Count;
        }
    }
}
