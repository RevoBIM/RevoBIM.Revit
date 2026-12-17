using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.Tools.CoordScape
{
    /// <summary>An element seen in the view by the first pass: where it comes from and its category.</summary>
    internal sealed class CsSeen
    {
        internal string Source = "", Category = "";
        internal long Id;
    }

    /// <summary>
    /// Goes through the 3D view the way Revit renders it (CustomExporter), so only what the view shows comes out: hidden categories and
    /// elements, filters, the section box, phases and links are Revit's own business. Two ways:
    /// Scan notes every element shown and has Revit draw none of them, which takes little time; Draw has Revit draw only the elements
    /// asked for and writes them into the scene of their part. The elements of all other parts are skipped, so Revit never works out their shapes.
    /// </summary>
    internal sealed class CsExporter : IPhotoRenderContext
    {
        // Volumes and places, which would hide what is in them. As the 3D review (I2rReview.cs) leaves them out.
        private static readonly HashSet<long> Left = new HashSet<long>
        {
            (long)BuiltInCategory.OST_Rooms, (long)BuiltInCategory.OST_MEPSpaces, (long)BuiltInCategory.OST_Areas, (long)BuiltInCategory.OST_HVAC_Zones,
            (long)BuiltInCategory.OST_Cameras, (long)BuiltInCategory.OST_RvtLinks,
        };

        private readonly Document host;
        private readonly Stack<Document> docs = new Stack<Document>();
        private readonly Stack<Transform> places = new Stack<Transform>();
        private readonly Stack<string> sources = new Stack<string>();

        /// <summary>Scan: everything shown, by key.</summary>
        internal readonly Dictionary<string, CsSeen> Seen = new Dictionary<string, CsSeen>();

        /// <summary>The links' instances, found by the scan: always gone into, never drawn themselves.</summary>
        internal HashSet<string> LinkInstances = new HashSet<string>();

        /// <summary>Draw: the element keys to draw, and the writer of the part each goes in.</summary>
        internal Dictionary<string, I2rSceneWriter> Wanted;
        /// <summary>Given the first corner drawn, the point all parts are measured from.</summary>
        internal Func<double[], double[]> Origin;
        /// <summary>Draw: the view's own colours for elements (filters, overrides), or null.</summary>
        internal CsTints Tints;

        private I2rSceneWriter writer;
        private string drawing;
        private int coat = I2rSceneWriter.Coat(0xB0, 0xB0, 0xB0, 0);
        private I2rFinish finish;
        private readonly Dictionary<Document, I2rFinishes> looks = new Dictionary<Document, I2rFinishes>();
        private readonly Dictionary<long, I2rFinish> finishes = new Dictionary<long, I2rFinish>();
        private readonly Dictionary<I2rSceneWriter, Dictionary<I2rFinish, int>> numbers = new Dictionary<I2rSceneWriter, Dictionary<I2rFinish, int>>();
        private readonly Dictionary<long, string[]> types = new Dictionary<long, string[]>();
        private readonly Dictionary<long, string> levels = new Dictionary<long, string>();
        private readonly Action<string> note;
        private CsLights lights;
        private Element drawingElement;

        internal int Elements, Drawn, Meshes, Links, Failed;
        internal string FirstTrouble = "";

        internal CsExporter(Document host, Action<string> note)
        {
            this.host = host;
            this.note = note;
        }

        private bool Drawing { get { return Wanted != null; } }
        private Document Doc { get { return docs.Peek(); } }

        /// <summary>The key of an element: of the model, or of the link it is in. The same from one update to the next.</summary>
        private string Key(ElementId id) { return sources.Peek() + ":" + id.Value.ToString(CultureInfo.InvariantCulture); }

        public bool Start()
        {
            docs.Clear(); places.Clear(); sources.Clear();
            docs.Push(host);
            places.Push(Transform.Identity);
            sources.Push("h");
            return true;
        }

        public void Finish() { }
        public bool IsCanceled() { return false; }

        public RenderNodeAction OnViewBegin(ViewNode node)
        {
            node.LevelOfDetail = 8; // round pipes and ducts look round
            return RenderNodeAction.Proceed;
        }

        public void OnViewEnd(ElementId elementId) { }

        public RenderNodeAction OnElementBegin(ElementId elementId)
        {
            string key = Key(elementId);
            // A link's elements are inside its instance: skipping that would skip the whole link.
            if (LinkInstances.Contains(key)) return RenderNodeAction.Proceed;
            if (!Drawing)
            {
                Element element = Doc.GetElement(elementId);
                if (element is RevitLinkInstance) { LinkInstances.Add(key); return RenderNodeAction.Proceed; }
                Category category = element?.Category;
                if (category == null || Left.Contains(category.Id.Value)) return RenderNodeAction.Skip;
                Elements++;
                Seen[key] = new CsSeen { Source = sources.Peek(), Category = category.Name ?? "", Id = elementId.Value };
                return RenderNodeAction.Skip;
            }
            if (!Wanted.TryGetValue(key, out I2rSceneWriter into)) return RenderNodeAction.Skip;
            Element one = Doc.GetElement(elementId);
            if (one == null) return RenderNodeAction.Skip;
            writer = into;
            drawing = key;
            drawingElement = one;
            I2rPart part = I2rReview.Describe(Doc, one, new Dictionary<ElementId, string[]>(), new Dictionary<ElementId, string>());
            if (sources.Peek() != "h") part.Name = part.Name + " (linked)";
            // The colour the view gives it over its material (filters, overrides): Shaded and Realistic show it.
            if (Tints != null) part.Tint = Tints.Of(Doc, one);
            writer.Begin(part);
            Elements++;
            return RenderNodeAction.Proceed;
        }

        public void OnElementEnd(ElementId elementId)
        {
            if (writer == null || drawing != Key(elementId)) return;
            // A light fitting's light source goes with it: where the family draws it, or else just under the fitting.
            if (drawingElement != null && CsLights.IsFitting(drawingElement))
            {
                try
                {
                    if (lights == null) lights = new CsLights(host, note);
                    I2rLight light = lights.Of(Doc, (FamilyInstance)drawingElement, places.Peek());
                    if (light != null) { if (light.At != null) writer.Light(light); else writer.LightUnder(light); }
                }
                catch (Exception error) { if (Failed++ == 0) FirstTrouble = drawing + " (its light): " + error.Message; }
            }
            drawingElement = null;
            if (writer.End()) Drawn++;
            writer = null;
            drawing = null;
        }

        public RenderNodeAction OnInstanceBegin(InstanceNode node)
        {
            places.Push(places.Peek().Multiply(node.GetTransform()));
            return RenderNodeAction.Proceed;
        }

        public void OnInstanceEnd(InstanceNode node) { places.Pop(); }

        public RenderNodeAction OnLinkBegin(LinkNode node)
        {
            Document linked = LinkDocument(node);
            if (linked == null) return RenderNodeAction.Skip;
            Transform place = places.Peek().Multiply(node.GetTransform());
            docs.Push(linked);
            places.Push(place);
            // A link is known by its file and where it lies: one moved is another, and is drawn again.
            XYZ at = place.Origin, x = place.BasisX;
            sources.Push("l" + Hash(linked.PathName + "|" + Round(at.X) + "," + Round(at.Y) + "," + Round(at.Z) + "|" + Round(x.X * 1000) + "," + Round(x.Y * 1000)));
            Links++;
            return RenderNodeAction.Proceed;
        }

        public void OnLinkEnd(LinkNode node)
        {
            if (docs.Count <= 1) return;
            docs.Pop();
            places.Pop();
            sources.Pop();
        }

        private static Document LinkDocument(LinkNode node)
        {
            try { return node.GetDocument(); }
            catch (Exception) { return null; }
        }

        private static string Round(double value) { return Math.Round(value, 2).ToString(CultureInfo.InvariantCulture); }

        private static string Hash(string text)
        {
            unchecked
            {
                ulong hash = 14695981039346656037UL;
                foreach (char c in text.ToUpperInvariant()) { hash ^= c; hash *= 1099511628211UL; }
                return hash.ToString("x16").Substring(0, 10);
            }
        }

        public RenderNodeAction OnFaceBegin(FaceNode node) { return RenderNodeAction.Proceed; }
        public void OnFaceEnd(FaceNode node) { }
        public void OnRPC(RPCNode node) { }
        public void OnLight(LightNode node) { }

        public void OnMaterial(MaterialNode node)
        {
            if (!Drawing) return;
            Color colour = node.Color;
            int transparency = (int)Math.Round(Math.Max(0, Math.Min(1, node.Transparency)) * 100);
            coat = colour != null && colour.IsValid ? I2rSceneWriter.Coat(colour.Red, colour.Green, colour.Blue, transparency) : I2rSceneWriter.Coat(0xB0, 0xB0, 0xB0, transparency);
            finish = null;
            ElementId id = node.MaterialId;
            if (id == null || id == ElementId.InvalidElementId) return;
            // Materials of a link are numbered by the link: kept apart by the document they are in.
            long key = id.Value ^ ((long)Doc.GetHashCode() << 40);
            if (!finishes.TryGetValue(key, out finish))
            {
                try
                {
                    if (!looks.TryGetValue(Doc, out I2rFinishes reader)) looks[Doc] = reader = new I2rFinishes(Doc, note);
                    finish = reader.Of(Doc.GetElement(id) as Material);
                }
                catch (Exception error) { note("material " + id.Value + " not read: " + error.Message); finish = null; }
                finishes[key] = finish;
            }
        }

        public void OnPolymesh(PolymeshTopology node)
        {
            if (writer == null) return;
            try
            {
                Transform place = places.Peek();
                IList<XYZ> points = node.GetPoints();
                IList<PolymeshFacet> facets = node.GetFacets();
                if (points.Count == 0 || facets.Count == 0) return;
                var corners = new double[points.Count * 3];
                for (int index = 0; index < points.Count; index++)
                {
                    XYZ at = place.OfPoint(points[index]);
                    corners[index * 3] = at.X;
                    corners[index * 3 + 1] = at.Y;
                    corners[index * 3 + 2] = at.Z;
                }
                // A mirrored family turns its faces inside out: put them right way round again.
                bool mirrored = place.Determinant < 0;
                var triangles = new int[facets.Count * 3];
                for (int index = 0; index < facets.Count; index++)
                {
                    PolymeshFacet facet = facets[index];
                    triangles[index * 3] = facet.V1;
                    triangles[index * 3 + 1] = mirrored ? facet.V3 : facet.V2;
                    triangles[index * 3 + 2] = mirrored ? facet.V2 : facet.V3;
                }
                if (writer.Origin == null) writer.Origin = Origin(new[] { corners[0], corners[1], corners[2] });
                writer.Shape(corners, triangles, coat, Number());
                Meshes++;
            }
            catch (Exception error)
            {
                if (Failed++ == 0) FirstTrouble = drawing + ": " + error.Message;
            }
        }

        private int Number()
        {
            if (finish == null) return 0;
            if (!numbers.TryGetValue(writer, out Dictionary<I2rFinish, int> known)) numbers[writer] = known = new Dictionary<I2rFinish, int>();
            if (!known.TryGetValue(finish, out int number)) known[finish] = number = writer.Finish(finish);
            return number;
        }

        /// <summary>Puts a material's picture beside a part's scene, made small enough, as the 3D review does.</summary>
        internal string Copy(string from, string to)
        {
            if (!looks.TryGetValue(host, out I2rFinishes reader)) looks[host] = reader = new I2rFinishes(host, note);
            return reader.Copy(from, to);
        }

        internal void Report() { foreach (I2rFinishes one in looks.Values) one.Report(); if (lights != null) lights.Report(); if (Tints != null) Tints.Report(); }
    }
}
