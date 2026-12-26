using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

// A small Revit for the checks, after the pyRevit version's bench_stubs.py. It behaves like Revit where that matters to Legend
// Scaler: text is sized on paper, a new scale shows only after a regenerate, pinned and grouped elements refuse to move, a
// view's collector leaves out what is hidden, a region drawn again lands on top, and a rollback really puts everything back.

namespace Autodesk.Revit.DB
{
    // ---------------------------------------------------------- geometry

    public sealed class XYZ
    {
        public double X { get; }
        public double Y { get; }
        public double Z { get; }
        public XYZ(double x, double y, double z) { X = x; Y = y; Z = z; }
        public static XYZ operator +(XYZ a, XYZ b) { return new XYZ(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
    }

    public sealed class UV
    {
        public double U { get; set; }
        public double V { get; set; }
    }

    public sealed class BoundingBoxXYZ { public XYZ Min, Max; }
    public sealed class BoundingBoxUV { public UV Min, Max; }

    public sealed class Transform
    {
        internal double K = 1.0;
        public XYZ Origin { get; set; } = new XYZ(0, 0, 0);
        public static Transform Identity { get { return new Transform(); } }
        public Transform ScaleBasis(double k) { return new Transform { K = K * k, Origin = Origin }; }
        internal XYZ Of(XYZ p) { return new XYZ(K * p.X + Origin.X, K * p.Y + Origin.Y, K * p.Z + Origin.Z); }
    }

    public abstract class GeometryObject { public ElementId GraphicsStyleId { get; set; } = ElementId.InvalidElementId; }

    public abstract class Curve : GeometryObject
    {
        public abstract bool IsBound { get; }
        public abstract double ApproximateLength { get; }
        public abstract XYZ GetEndPoint(int end);
        public abstract IList<XYZ> Tessellate();
        public abstract Curve CreateTransformed(Transform t);
    }

    public sealed class Line : Curve
    {
        internal readonly XYZ A, B;
        internal Line(XYZ a, XYZ b) { A = a; B = b; }
        public static Line CreateBound(XYZ a, XYZ b) { return new Line(a, b); }
        public override bool IsBound { get { return true; } }
        public XYZ Origin { get { return A; } }
        public override double ApproximateLength { get { return Math.Sqrt(Math.Pow(A.X - B.X, 2) + Math.Pow(A.Y - B.Y, 2)); } }
        public XYZ Direction { get { return new XYZ((B.X - A.X) / ApproximateLength, (B.Y - A.Y) / ApproximateLength, 0); } }
        public override XYZ GetEndPoint(int end) { return end == 0 ? A : B; }
        public override IList<XYZ> Tessellate() { return new[] { A, B }; }
        public override Curve CreateTransformed(Transform t) { return new Line(t.Of(A), t.Of(B)) { GraphicsStyleId = GraphicsStyleId }; }
    }

    /// <summary>Closed, so it has no ends to ask for.</summary>
    public sealed class Circle : Curve
    {
        internal readonly XYZ C;
        internal readonly double R;
        internal Circle(XYZ c, double r) { C = c; R = r; }
        public override bool IsBound { get { return false; } }
        public override double ApproximateLength { get { return 2 * Math.PI * R; } }
        public override XYZ GetEndPoint(int end) { throw new InvalidOperationException("The curve is not bound"); }
        public override IList<XYZ> Tessellate()
        {
            return new[] { new XYZ(C.X + R, C.Y, 0), new XYZ(C.X, C.Y + R, 0), new XYZ(C.X - R, C.Y, 0), new XYZ(C.X, C.Y - R, 0), new XYZ(C.X + R, C.Y, 0) };
        }
        public override Curve CreateTransformed(Transform t) { return new Circle(t.Of(C), R * t.K); }
    }

    public sealed class CurveLoop : IEnumerable<Curve>
    {
        private readonly List<Curve> curves = new List<Curve>();
        public void Append(Curve curve)
        {
            if (curve.ApproximateLength < 0.0026) throw new InvalidOperationException("Curve length is too small");
            curves.Add(curve);
        }
        public IEnumerator<Curve> GetEnumerator() { return curves.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() { return curves.GetEnumerator(); }
    }

    public sealed class PolyLine : GeometryObject
    {
        internal List<XYZ> Points;
        public IList<XYZ> GetCoordinates() { return Points; }
    }

    public sealed class Edge { internal Curve Curve { get; set; } public Curve AsCurve() { return Curve; } }

    public sealed class EdgeArray : IEnumerable
    {
        internal readonly List<Edge> All = new List<Edge>();
        public int Size { get { return All.Count; } }
        public IEnumerator GetEnumerator() { return All.GetEnumerator(); }
    }

    public sealed class Solid : GeometryObject
    {
        public double Volume { get; set; }
        public EdgeArray Edges { get; } = new EdgeArray();
    }

    public sealed class GeometryElement : IEnumerable<GeometryObject>
    {
        internal readonly List<GeometryObject> Things = new List<GeometryObject>();
        internal GeometryElement(IEnumerable<GeometryObject> things) { Things.AddRange(things); }
        public IEnumerator<GeometryObject> GetEnumerator() { return Things.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() { return Things.GetEnumerator(); }
    }

    public sealed class GeometryInstance : GeometryObject
    {
        internal GeometryElement Things = new GeometryElement(new GeometryObject[0]);
        public Transform Transform { get; set; } = new Transform();
        public GeometryElement GetInstanceGeometry() { return Things; }
    }

    public sealed class Options { public View View { get; set; } }

    // ---------------------------------------------------------- enums and small things

    public enum ViewType { FloorPlan, DraftingView, Legend, DrawingSheet }
    public enum StorageType { None, Integer, Double, String, ElementId }
    public enum LeaderEndCondition { Attached, Free }
    public enum FailureSeverity { None, Warning, Error }
    public enum FailureProcessingResult { Continue, ProceedWithCommit, ProceedWithRollBack }
    public enum TransactionStatus { Uninitialized, Started, RolledBack, Committed, Pending, Error }
    public enum CheckoutStatus { OwnedByCurrentUser, OwnedByOtherUser, NotOwned }
    public enum ModelUpdatesStatus { CurrentWithCentral, NotYetInCentral, DeletedInCentral, UpdatedInCentral }
    public enum GraphicsStyleType { Projection = 1, Cut = 2 }
    public enum HorizontalTextAlignment { Left, Center, Right }
    public enum VerticalTextAlignment { Top, Middle, Bottom }
    public enum CategoryType { Invalid, Model, Annotation, Internal }
    public enum ViewportRotation { None, Clockwise, Counterclockwise }

    public enum BuiltInCategory
    {
        INVALID, OST_LegendComponents, OST_Lines, OST_SketchLines, OST_TextNotes, OST_DetailComponents, OST_GenericAnnotation, OST_Dimensions,
        OST_Constraints, OST_WeakDims, OST_Views, OST_Viewports, OST_Sheets, OST_RasterImages, OST_IOSDetailGroups,
    }

    public enum BuiltInParameter
    {
        VIEW_SCALE = 1, VIEW_SCALE_PULLDOWN_METRIC, VIEW_SCALE_PULLDOWN_IMPERIAL, LEGEND_COMPONENT_LENGTH, IMPORT_SCALE, LEGEND_COMPONENT,
        LEGEND_COMPONENT_VIEW, ROOM_CALCULATION_POINT, IMPORT_INSTANCE_SCALE, IMPORT_SYMBOL_NAME, VIEW_SCALE_HAVENAME, VIEW_SCALE_CUSTOMNAME,
        Comments,
    }

    public sealed class ElementId : IEquatable<ElementId>
    {
        public static readonly ElementId InvalidElementId = new ElementId(-1L);
        public long Value { get; }
        public ElementId(long value) { Value = value; }
        public bool Equals(ElementId other) { return other != null && other.Value == Value; }
        public override bool Equals(object other) { return Equals(other as ElementId); }
        public override int GetHashCode() { return Value.GetHashCode(); }
    }

    public sealed class Color
    {
        public bool IsValid { get { return true; } }
        public byte Red, Green, Blue;
    }

    public sealed class Category
    {
        public ElementId Id { get; set; }
        public string Name { get; set; } = "";
        public CategoryType CategoryType { get; set; } = CategoryType.Annotation;
        public Color LineColor { get; set; }
        internal int Weight;
        public int? GetLineWeight(GraphicsStyleType type) { return Weight; }
    }

    public sealed class Definition { internal BuiltInParameter Which; }

    /// <summary>Copied when the state is kept, so a rollback puts its value back.</summary>
    public sealed class Parameter
    {
        internal object Held;
        /// <summary>Takes a value and keeps the old one, as some of Revit's do.</summary>
        internal bool Deaf;
        internal Parameter(BuiltInParameter which, object held) { Definition = new Definition { Which = which }; Held = held; }
        internal Parameter Copy() { return (Parameter)MemberwiseClone(); }
        public Definition Definition { get; }
        public bool IsReadOnly { get; internal set; }
        public bool HasValue { get { return Held != null; } }
        public StorageType StorageType { get { return Held is double ? StorageType.Double : Held is int ? StorageType.Integer : Held is ElementId ? StorageType.ElementId : StorageType.String; } }
        public double AsDouble() { return (double)Held; }
        public int AsInteger() { return (int)Held; }
        public string AsString() { return Held as string; }
        public string AsValueString() { return Convert.ToString(Held); }
        public ElementId AsElementId() { return (ElementId)Held; }
        private bool Put(object value)
        {
            if (IsReadOnly) throw new InvalidOperationException("read only");
            if (!Deaf) Held = value;
            return true;
        }
        public bool Set(double value) { return Put(value); }
        public bool Set(int value) { return Put(value); }
        public bool Set(string value) { return Put(value); }
        public bool Set(ElementId value) { return Put(value); }
    }

    public sealed class ParameterSet : IEnumerable
    {
        internal List<Parameter> All;
        public IEnumerator GetEnumerator() { return All.GetEnumerator(); }
    }

    public sealed class Reference { public ElementId ElementId { get; internal set; } }

    public sealed class ReferenceArray : IEnumerable
    {
        internal List<Reference> All;
        public IEnumerator GetEnumerator() { return All.GetEnumerator(); }
    }

    public abstract class Location { }
    public sealed class LocationPoint : Location { public XYZ Point { get; set; } }
    public sealed class LocationCurve : Location { public Curve Curve { get; set; } }

    // ---------------------------------------------------------- elements

    public class Element
    {
        internal readonly Document Doc;
        internal BuiltInCategory Kind;
        internal bool Hidden;
        internal ElementId TypeId = ElementId.InvalidElementId;
        internal Dictionary<BuiltInParameter, Parameter> Values = new Dictionary<BuiltInParameter, Parameter>();

        internal Element(Document doc, View owner = null, BuiltInCategory kind = BuiltInCategory.INVALID)
        {
            Doc = doc;
            Kind = kind;
            Id = new ElementId(++doc.Count);
            Name = GetType().Name;
            OwnerViewId = owner == null ? ElementId.InvalidElementId : owner.Id;
            doc.Elements[Id.Value] = this;
            if (owner != null) doc.Order.Add(Id.Value);
        }

        public ElementId Id { get; }
        public ElementId OwnerViewId { get; }
        public ElementId GroupId { get; internal set; } = ElementId.InvalidElementId;
        public virtual bool Pinned { get; set; }
        public string Name { get; set; }
        public Location Location { get; internal set; }

        public virtual Category Category
        {
            get
            {
                return Kind == BuiltInCategory.INVALID ? null : new Category
                {
                    Id = new ElementId((long)Kind), Name = Kind.ToString(), CategoryType = Kind == BuiltInCategory.OST_SketchLines ? CategoryType.Internal : CategoryType.Annotation,
                };
            }
        }

        public ParameterSet Parameters { get { return new ParameterSet { All = Values.Values.ToList() }; } }
        internal void Put(BuiltInParameter which, object value) { Values[which] = new Parameter(which, value); }
        public Parameter get_Parameter(BuiltInParameter which) { Parameter p; return Values.TryGetValue(which, out p) ? p : null; }
        public Parameter get_Parameter(Definition definition) { return get_Parameter(definition.Which); }
        public ElementId GetTypeId() { return TypeId; }
        public bool IsHidden(View view) { return Hidden; }
        public virtual GeometryElement get_Geometry(Options options) { return null; }
        public virtual IList<ElementId> GetDependentElements(object filter) { return new List<ElementId>(); }

        public BoundingBoxXYZ get_BoundingBox(View view)
        {
            double[] b = view != null && Hidden ? null : Box();
            return b == null ? null : new BoundingBoxXYZ { Min = new XYZ(b[0], b[1], 0), Max = new XYZ(b[2], b[3], 0) };
        }

        internal View Owner { get { return (View)Doc.GetElement(OwnerViewId); } }
        internal double Live { get { return Owner.Live; } }
        /// <summary>x0, y0, x1, y1 as drawn at this moment, or null.</summary>
        internal virtual double[] Box() { return null; }
        internal virtual void Move(double dx, double dy) { throw new InvalidOperationException(Name + " cannot be moved"); }

        internal static double[] Around(IEnumerable<double[]> boxes)
        {
            List<double[]> all = boxes.ToList();
            return new[] { all.Min(b => b[0]), all.Min(b => b[1]), all.Max(b => b[2]), all.Max(b => b[3]) };
        }

        internal static double[] AroundPoints(IEnumerable<XYZ> points) { return Around(points.Select(p => new[] { p.X, p.Y, p.X, p.Y })); }
    }

    public class View : Element
    {
        internal int Asked;
        /// <summary>What is drawn: a new scale shows only after a regenerate.</summary>
        internal new int Live;
        internal ElementId Template = ElementId.InvalidElementId;
        internal Dictionary<long, OverrideGraphicSettings> Overrides = new Dictionary<long, OverrideGraphicSettings>();

        internal View(Document doc, ViewType type, int scale, string name) : base(doc)
        {
            ViewType = type;
            Name = name;
            Asked = Live = scale;
            Put(BuiltInParameter.VIEW_SCALE_HAVENAME, 0);
            Put(BuiltInParameter.VIEW_SCALE_CUSTOMNAME, "");
        }

        public ViewType ViewType { get; }
        public bool IsTemplate { get; internal set; }
        public XYZ Origin { get; internal set; } = new XYZ(0, 0, 0);
        public ElementId ViewTemplateId { get { return Template; } set { Template = value; } }

        public int Scale
        {
            get { return Asked; }
            set
            {
                if (Template.Value > 0) throw new InvalidOperationException("The scale is controlled by the view template");
                Asked = value;
            }
        }

        public BoundingBoxUV Outline
        {
            get
            {
                double[] b = Around(Doc.Elements.Values.Where(e => e.OwnerViewId.Value == Id.Value).Select(e => e.Box()).Where(x => x != null));
                return new BoundingBoxUV { Min = new UV { U = b[0] / Live, V = b[1] / Live }, Max = new UV { U = b[2] / Live, V = b[3] / Live } };
            }
        }

        public bool GetCategoryHidden(ElementId id) { return false; }
        public ICollection<ElementId> GetTemplateParameterIds() { return new[] { new ElementId((long)BuiltInParameter.VIEW_SCALE), new ElementId(99) }; }
        public ICollection<ElementId> GetNonControlledTemplateParameterIds() { return new[] { new ElementId(99) }; }
        public OverrideGraphicSettings GetElementOverrides(ElementId id) { OverrideGraphicSettings o; return Overrides.TryGetValue(id.Value, out o) ? o : new OverrideGraphicSettings(); }
        public void SetElementOverrides(ElementId id, OverrideGraphicSettings look) { Overrides[id.Value] = look; }
        public void HideElements(ICollection<ElementId> ids) { foreach (ElementId id in ids) Doc.GetElement(id).Hidden = true; }
    }

    public sealed class ViewSheet : View
    {
        internal ViewSheet(Document doc, string number) : base(doc, ViewType.DrawingSheet, 1, "Sheet") { SheetNumber = number; }
        public string SheetNumber { get; }
    }

    public sealed class Leader
    {
        public XYZ End { get; set; }
        public XYZ Elbow { get; set; }
        internal Leader Copy() { return (Leader)MemberwiseClone(); }
        internal void Shift(double dx, double dy) { End += new XYZ(dx, dy, 0); Elbow += new XYZ(dx, dy, 0); }
    }

    /// <summary>Its width and height are on paper.</summary>
    public sealed class TextNote : Element
    {
        internal List<Leader> Leaders = new List<Leader>();
        internal TextNote(Document doc, View view, XYZ at, double wide, double high) : base(doc, view, BuiltInCategory.OST_TextNotes) { Coord = at; Width = wide; Height = high; }
        public XYZ Coord { get; set; }
        public double Width { get; set; }
        public double Height { get; }
        public HorizontalTextAlignment HorizontalAlignment { get; set; }
        public VerticalTextAlignment VerticalAlignment { get; set; }
        public int LeaderCount { get { return Leaders.Count; } }
        public IList<Leader> GetLeaders() { return Leaders; }
        public double GetMinimumAllowedWidth() { return 0.001; }
        public double GetMaximumAllowedWidth() { return 10.0; }
        internal override double[] Box()
        {
            return AroundPoints(new[] { Coord, new XYZ(Coord.X + Width * Live, Coord.Y - Height * Live, 0) }.Concat(Leaders.Select(l => l.End)));
        }
        internal override void Move(double dx, double dy)
        {
            Coord += new XYZ(dx, dy, 0);
            foreach (Leader leader in Leaders) leader.Shift(dx, dy);
        }
    }

    public class FamilyInstance : Element
    {
        internal double Wide, High;
        internal GeometryElement Shape;
        internal FamilyInstance(Document doc, View view, XYZ at, double wide, double high) : base(doc, view, BuiltInCategory.OST_DetailComponents)
        {
            Location = new LocationPoint { Point = at };
            Wide = wide;
            High = high;
        }
        internal XYZ At { get { return ((LocationPoint)Location).Point; } }
        internal override double[] Box() { return new[] { At.X, At.Y, At.X + Wide, At.Y + High }; }
        internal override void Move(double dx, double dy) { Location = new LocationPoint { Point = At + new XYZ(dx, dy, 0) }; }
        public override GeometryElement get_Geometry(Options options) { return Shape; }
    }

    /// <summary>A line based detail item, such as a break line.</summary>
    public sealed class DetailLineItem : FamilyInstance
    {
        internal DetailLineItem(Document doc, View view, XYZ a, XYZ b) : base(doc, view, a, 0, 0) { Location = new LocationCurve { Curve = new Line(a, b) }; }
        internal Line Along { get { return (Line)((LocationCurve)Location).Curve; } }
        internal override double[] Box() { double[] b = AroundPoints(Along.Tessellate()); return new[] { b[0], b[1] - 0.05, b[2], b[3] + 0.05 }; }
        internal override void Move(double dx, double dy) { Location = new LocationCurve { Curve = Along.CreateTransformed(new Transform { Origin = new XYZ(dx, dy, 0) }) }; }
    }

    /// <summary>Drawn to one side of its insertion point, sized on paper.</summary>
    public sealed class AnnotationSymbol : FamilyInstance
    {
        internal AnnotationSymbol(Document doc, View view, XYZ at, double wide, double high) : base(doc, view, at, wide, high) { Kind = BuiltInCategory.OST_GenericAnnotation; }
        public IList<Leader> GetLeaders() { return new List<Leader>(); }
        internal override double[] Box() { return new[] { At.X, At.Y, At.X + Wide * Live, At.Y + High * Live }; }
    }

    /// <summary>
    /// No class of its own in the API and no location either. Mark is a symbol nested on its right side, sized on paper. Off and
    /// Paper make a fire alarm device: a real-size body and, off from its corner, a symbol sized on paper.
    /// </summary>
    public class LegendComponent : Element
    {
        internal double X, Y, Wide, High, Mark, Paper;
        internal double[] Off;
        /// <summary>Stands in for the box, for the odd ones out.</summary>
        internal Func<LegendComponent, double[]> Fixed;
        internal LegendComponent(Document doc, View view, XYZ at, double wide, double high) : base(doc, view, BuiltInCategory.OST_LegendComponents)
        {
            X = at.X;
            Y = at.Y;
            Wide = wide;
            High = high;
        }
        internal virtual XYZ Symbol { get { return Off == null ? new XYZ(X, Y, 0) : new XYZ(X + Off[0], Y + Off[1], 0); } }
        internal override double[] Box()
        {
            if (Fixed != null) return Fixed(this);
            Parameter length = get_Parameter(BuiltInParameter.LEGEND_COMPONENT_LENGTH);
            var body = new[] { X, Y, X + (length == null ? Wide : length.AsDouble()) + Mark * Live, Y + High };
            double r = Paper * Live / 2;
            return Off == null ? body : Around(new[] { body, new[] { Symbol.X - r, Symbol.Y - r, Symbol.X + r, Symbol.Y + r } });
        }
        internal override void Move(double dx, double dy) { X += dx; Y += dy; }
    }

    public class Family : Element { internal Family(Document doc) : base(doc) { } }

    /// <summary>Body: real size, drawn from the insertion point. Paper: the symbol's size. Dot: where the room calculation point is.</summary>
    public sealed class FamilySymbol : Element
    {
        internal double Body, Paper, Size;
        internal double[] Dot;
        internal FamilySymbol(Document doc, double body, double paper, double[] dot, double size, bool told) : base(doc)
        {
            Family = new Family(doc);
            if (told) Family.Put(BuiltInParameter.ROOM_CALCULATION_POINT, dot == null ? 0 : 1);
            Body = body;
            Paper = paper;
            Dot = dot;
            Size = size;
        }
        public Family Family { get; }
    }

    /// <summary>A legend component whose box takes in a room calculation point.</summary>
    public sealed class Device : LegendComponent
    {
        internal readonly FamilySymbol Own;
        internal double[] Placement;
        /// <summary>
        /// As Revit 2024 was seen to do on a real legend: the middle of the box stays where it is, whether the scale or the type
        /// changes, and the insertion point slides about under it. Null for one that keeps its insertion point.
        /// </summary>
        private double[] middle;
        /// <summary>How far up from the insertion point the middle of the symbol is drawn, on paper.</summary>
        internal double Lean;
        internal void KeepMiddle(bool on = true) { middle = null; if (on) middle = Centre(Drawn(Own)); }
        private static double[] Centre(double[] b) { return new[] { (b[0] + b[2]) / 2, (b[1] + b[3]) / 2 }; }
        private double[] Slide(FamilySymbol t)
        {
            if (middle == null) return new[] { 0.0, 0.0 };
            double[] now = Centre(Drawn(t));
            return new[] { middle[0] - now[0], middle[1] - now[1] };
        }
        /// <summary>The insertion point, where it is at this moment.</summary>
        internal override XYZ Symbol { get { double[] by = Slide(Own); return new XYZ(X + by[0], Y + by[1], 0); } }
        internal override void Move(double dx, double dy)
        {
            base.Move(dx, dy);
            if (middle != null) middle = new[] { middle[0] + dx, middle[1] + dy };
        }
        internal Device(Document doc, View view, XYZ at, FamilySymbol own, bool swaps) : base(doc, view, at, 0, 0)
        {
            Own = own;
            if (swaps) Put(BuiltInParameter.LEGEND_COMPONENT, own.Id);
        }
        internal override double[] Box()
        {
            Parameter p = get_Parameter(BuiltInParameter.LEGEND_COMPONENT);
            FamilySymbol t = p == null ? Own : (FamilySymbol)Doc.GetElement(p.AsElementId());
            double[] box = Drawn(t), by = Slide(t);
            return new[] { box[0] + by[0], box[1] + by[1], box[2] + by[0], box[3] + by[1] };
        }

        private double[] Drawn(FamilySymbol t)
        {
            double r = t.Paper * Live / 2;
            var parts = new List<double[]> { new[] { X, Y, X + t.Body, Y + t.Body }, new[] { X - r, Y - r + Lean * Live, X + r, Y + r + Lean * Live } };
            if (t.Dot != null)
            {
                r = t.Size * Live / 2;
                parts.Add(new[] { X + t.Dot[0] - r, Y + t.Dot[1] - r, X + t.Dot[0] + r, Y + t.Dot[1] + r });
            }
            return Around(parts);
        }
        public override GeometryElement get_Geometry(Options options)
        {
            return Placement == null ? null : new GeometryElement(new[] { new GeometryInstance { Transform = new Transform { Origin = new XYZ(Symbol.X + Placement[0], Symbol.Y + Placement[1], 0) } } });
        }
    }

    public class CurveElement : Element
    {
        internal bool Stuck;
        internal CurveElement(Document doc, View view, Curve curve, Element style, BuiltInCategory kind = BuiltInCategory.OST_Lines) : base(doc, view, kind) { GeometryCurve = curve; LineStyle = style; }
        public Curve GeometryCurve { get; internal set; }
        public Element LineStyle { get; set; }
        public void SetGeometryCurve(Curve curve, bool overrideJoins)
        {
            if (Stuck) throw new InvalidOperationException("Constraints are not satisfied");
            if (curve.ApproximateLength < 0.0026) throw new InvalidOperationException("Curve length is too small");
            if (!overrideJoins) throw new InvalidOperationException("joined neighbours would be dragged along");
            GeometryCurve = curve;
        }
        internal override double[] Box() { return AroundPoints(GeometryCurve.Tessellate()); }
        internal override void Move(double dx, double dy) { GeometryCurve = GeometryCurve.CreateTransformed(new Transform { Origin = new XYZ(dx, dy, 0) }); }
    }

    public sealed class DetailCurve : CurveElement { internal DetailCurve(Document doc, View view, Curve curve, Element style) : base(doc, view, curve, style) { } }

    public sealed class FilledRegion : Element
    {
        internal List<List<CurveElement>> Edges;
        internal FilledRegion(Document doc, View view, IEnumerable<CurveLoop> loops, ElementId type) : base(doc, view, BuiltInCategory.OST_DetailComponents)
        {
            TypeId = type;
            Edges = loops.Select(loop => loop.Select(c => new CurveElement(doc, view, c, doc.Styles[0], BuiltInCategory.OST_SketchLines)).ToList()).ToList();
            foreach (CurveElement edge in Edges.SelectMany(e => e)) doc.Order.Remove(edge.Id.Value);
            Put(BuiltInParameter.Comments, "");
        }
        public bool IsMasking { get; internal set; }
        public static FilledRegion Create(Document doc, ElementId type, ElementId view, IList<CurveLoop> loops) { return new FilledRegion(doc, (View)doc.GetElement(view), loops, type); }
        public static FilledRegion CreateMaskingRegion(Document doc, ElementId view, IList<CurveLoop> loops) { return new FilledRegion(doc, (View)doc.GetElement(view), loops, ElementId.InvalidElementId) { IsMasking = true }; }
        public IList<CurveLoop> GetBoundaries()
        {
            return Edges.Select(e => { var loop = new CurveLoop(); foreach (CurveElement edge in e) loop.Append(edge.GeometryCurve); return loop; }).ToList();
        }
        public override IList<ElementId> GetDependentElements(object filter) { return Edges.SelectMany(e => e).Select(e => e.Id).ToList(); }
        public void SetLineStyleId(ElementId id) { foreach (CurveElement edge in Edges.SelectMany(e => e)) edge.LineStyle = Doc.GetElement(id); }
        internal override double[] Box() { return Around(Edges.SelectMany(e => e).Select(e => e.Box())); }
        internal override void Move(double dx, double dy) { foreach (CurveElement edge in Edges.SelectMany(e => e)) edge.Move(dx, dy); }
    }

    public sealed class ImageInstance : Element
    {
        internal double X, Y, Held;
        internal bool OnPaper;
        internal ImageInstance(Document doc, View view, XYZ middle, double wide, double high) : base(doc, view, BuiltInCategory.OST_RasterImages) { X = middle.X; Y = middle.Y; Held = wide; Height = high; }
        public bool LockProportions { get; set; } = true;
        public double Height { get; set; }
        public double Width
        {
            get { return Held; }
            set
            {
                if (LockProportions) Height *= value / Held;
                Held = value;
            }
        }
        internal override double[] Box()
        {
            double s = OnPaper ? Live : 1.0;
            return new[] { X - s * Held / 2, Y - s * Height / 2, X + s * Held / 2, Y + s * Height / 2 };
        }
        internal override void Move(double dx, double dy) { X += dx; Y += dy; }
    }

    /// <summary>A CAD valve: a frame of lines, a circle and a bow tie in one polyline. Its scale sits on the copy, on its type, or nowhere it can be reached.</summary>
    public sealed class ImportInstance : Element
    {
        internal double X, Y, Size;
        internal ImportInstance(Document doc, View view, XYZ middle, double size, Element type = null, bool own = false) : base(doc, view, BuiltInCategory.OST_RasterImages)
        {
            X = middle.X;
            Y = middle.Y;
            Size = size;
            TypeId = (type ?? new Element(doc)).Id;
            if (own) Put(BuiltInParameter.IMPORT_INSTANCE_SCALE, 1.0);
        }
        internal override double[] Box()
        {
            Parameter mine = get_Parameter(BuiltInParameter.IMPORT_INSTANCE_SCALE), shared = Doc.GetElement(TypeId).get_Parameter(BuiltInParameter.IMPORT_SCALE);
            double r = Size * (mine == null ? 1.0 : mine.AsDouble()) * (shared == null ? 1.0 : shared.AsDouble()) / 2;
            return new[] { X - r, Y - r, X + r, Y + r };
        }
        internal override void Move(double dx, double dy) { X += dx; Y += dy; }
        public override GeometryElement get_Geometry(Options options)
        {
            double[] b = Box();
            var at = new[] { new XYZ(b[0], b[1], 0), new XYZ(b[2], b[1], 0), new XYZ(b[2], b[3], 0), new XYZ(b[0], b[3], 0) };
            var things = Enumerable.Range(0, 4).Select(n => (GeometryObject)new Line(at[n], at[(n + 1) % 4])).ToList();
            things.Add(new Circle(new XYZ(X, Y, 0), (b[2] - b[0]) / 4));
            things.Add(new PolyLine { Points = new List<XYZ> { at[0], at[2], at[1], at[3], at[0] } });
            foreach (GeometryObject thing in things) thing.GraphicsStyleId = Doc.Layer.Id;
            return new GeometryElement(new[] { new GeometryInstance { Things = new GeometryElement(things) } });
        }
    }

    public sealed class DimensionSegment { public bool IsLocked { get; set; } }

    public sealed class DimensionSegmentArray : IEnumerable
    {
        internal List<DimensionSegment> All = new List<DimensionSegment>();
        public bool IsEmpty { get { return All.Count == 0; } }
        public IEnumerator GetEnumerator() { return All.GetEnumerator(); }
    }

    /// <summary>Between two upright lines, with its own line at height At.</summary>
    public sealed class Dimension : Element
    {
        internal readonly CurveElement[] Ends;
        internal double At;
        internal Dimension(Document doc, View view, CurveElement a, CurveElement b, double at) : base(doc, view, BuiltInCategory.OST_Dimensions) { Ends = new[] { a, b }; At = at; }
        public bool IsLocked { get; set; }
        public DimensionSegmentArray Segments { get; } = new DimensionSegmentArray();
        public ReferenceArray References { get { return new ReferenceArray { All = Ends.Select(e => new Reference { ElementId = e.Id }).ToList() }; } }
        public Curve Curve { get { return new Line(new XYZ(Ends[0].GeometryCurve.GetEndPoint(0).X, At, 0), new XYZ(Ends[1].GeometryCurve.GetEndPoint(0).X, At, 0)); } }
        internal override double[] Box() { double[] b = AroundPoints(Curve.Tessellate()); return new[] { b[0], At, b[2], At + 0.1 }; }
        internal override void Move(double dx, double dy) { At += dy; }
    }

    /// <summary>One tag on one element, with a free leader.</summary>
    public sealed class IndependentTag : Element
    {
        internal Element Of;
        internal XYZ Head, End, Elbow;
        internal IndependentTag(Document doc, View view, Element of, XYZ head, XYZ end, XYZ elbow) : base(doc, view, BuiltInCategory.OST_GenericAnnotation) { Of = of; Head = head; End = end; Elbow = elbow; }
        public XYZ TagHeadPosition { get { return Head; } set { Head = value; } }
        public bool HasLeader { get { return End != null; } }
        public LeaderEndCondition LeaderEndCondition { get { return LeaderEndCondition.Free; } }
        public IList<Reference> GetTaggedReferences() { return new[] { new Reference { ElementId = Of.Id } }; }
        public ISet<ElementId> GetTaggedLocalElementIds() { return new HashSet<ElementId> { Of.Id }; }
        public bool HasLeaderElbow(Reference r) { return Elbow != null; }
        public XYZ GetLeaderEnd(Reference r) { return End; }
        public void SetLeaderEnd(Reference r, XYZ to) { End = to; }
        public XYZ GetLeaderElbow(Reference r) { return Elbow; }
        public void SetLeaderElbow(Reference r, XYZ to) { Elbow = to; }
        internal override double[] Box() { return new[] { Head.X, Head.Y - 0.005 * Live, Head.X + 0.03 * Live, Head.Y + 0.005 * Live }; }
    }

    public sealed class Sketch : Element { internal Sketch(Document doc, View view) : base(doc, view) { } }
    public sealed class SketchPlane : Element { internal SketchPlane(Document doc, View view) : base(doc, view) { } }
    public sealed class GroupSet { public bool IsEmpty { get; internal set; } }

    public sealed class GroupType : Element
    {
        internal GroupType(Document doc) : base(doc) { }
        public GroupSet Groups { get { return new GroupSet { IsEmpty = !Doc.Elements.Values.OfType<Group>().Any(g => g.GroupType == this) }; } }
    }

    public sealed class Group : Element
    {
        internal readonly List<ElementId> Members;
        internal Group(Document doc, View view, IEnumerable<Element> members, GroupType type = null) : base(doc, view, BuiltInCategory.OST_IOSDetailGroups)
        {
            doc.Order.Remove(Id.Value);
            GroupType = type ?? new GroupType(doc);
            Members = members.Select(m => m.Id).ToList();
            foreach (Element member in members) member.GroupId = Id;
        }
        public GroupType GroupType { get; }
        public ICollection<ElementId> UngroupMembers()
        {
            foreach (ElementId id in Members) Doc.GetElement(id).GroupId = GroupId;
            Doc.Elements.Remove(Id.Value);
            return Members;
        }
    }

    public sealed class Viewport : Element
    {
        internal XYZ At;
        internal Viewport(Document doc, View sheet, View view, XYZ at, ViewportRotation rotation) : base(doc, sheet, BuiltInCategory.OST_Viewports) { SheetId = sheet.Id; ViewId = view.Id; At = at; Rotation = rotation; }
        public ElementId SheetId { get; }
        public ElementId ViewId { get; }
        public ViewportRotation Rotation { get; }
        public XYZ GetBoxCenter() { return At; }
        public void SetBoxCenter(XYZ at)
        {
            if (Pinned) throw new InvalidOperationException("pinned");
            At = at;
        }
    }

    public sealed class GraphicsStyle : Element
    {
        internal GraphicsStyle(Document doc) : base(doc) { }
        public Category GraphicsStyleCategory { get { return new Category { Id = new ElementId(7), LineColor = new Color { Red = 200 }, Weight = 3 }; } }
    }

    public sealed class OverrideGraphicSettings
    {
        internal Color Colour;
        internal int Weight;
        internal string Tag;
        public OverrideGraphicSettings SetProjectionLineColor(Color c) { Colour = c; return this; }
        public OverrideGraphicSettings SetProjectionLineWeight(int n) { Weight = n; return this; }
    }

    // ---------------------------------------------------------- the document

    public sealed class Application
    {
        public double ShortCurveTolerance { get { return 0.0026; } }
    }

    public sealed class Creation
    {
        internal Document Doc;
        public DetailCurve NewDetailCurve(View view, Curve curve)
        {
            if (curve.ApproximateLength < 0.0026) throw new InvalidOperationException("Curve length is too small");
            return new DetailCurve(Doc, view, curve, Doc.Styles[0]);
        }
        public Group NewGroup(ICollection<ElementId> ids)
        {
            List<Element> members = ids.Select(Doc.GetElement).ToList();
            if (members.Contains(null)) throw new InvalidOperationException("The referenced object is not valid");
            return new Group(Doc, members[0].Owner, members);
        }
    }

    public sealed class Document
    {
        internal long Count = 100;
        internal Dictionary<long, Element> Elements = new Dictionary<long, Element>();
        /// <summary>Draw order, back to front.</summary>
        internal List<long> Order = new List<long>();
        /// <summary>Who has an element, by its id.</summary>
        internal readonly Dictionary<long, string> Held = new Dictionary<long, string>();
        /// <summary>An error to raise at a commit, and which commit, counting from now.</summary>
        internal string Fail;
        internal int FailAt = 1, Undo;
        internal readonly List<Element> Styles = new List<Element>();
        internal readonly GraphicsStyle Layer;

        public Document()
        {
            Create = new Creation { Doc = this };
            Styles.Add(new Element(this));
            Styles.Add(new Element(this));
            Layer = new GraphicsStyle(this);
        }

        public string Title { get { return "Checks"; } }
        public bool IsValidObject { get { return true; } }
        public bool IsWorkshared { get; internal set; }
        public Application Application { get; } = new Application();
        public Creation Create { get; }

        public Element GetElement(ElementId id) { Element e; return id != null && Elements.TryGetValue(id.Value, out e) ? e : null; }
        public void Regenerate() { foreach (View view in Elements.Values.OfType<View>()) view.Live = view.Asked; }

        public ICollection<ElementId> Delete(ElementId id)
        {
            Element e = Elements[id.Value];
            Elements.Remove(id.Value);
            Order.Remove(id.Value);
            foreach (ElementId part in e.GetDependentElements(null)) Elements.Remove(part.Value);
            return new[] { id };
        }

        // ------------------------------------------------- putting it all back

        internal sealed class State
        {
            public Dictionary<long, KeyValuePair<Element, List<KeyValuePair<FieldInfo, object>>>> Table;
            public List<long> Order;
        }

        private static readonly Dictionary<Type, List<FieldInfo>> Fields = new Dictionary<Type, List<FieldInfo>>();

        private static List<FieldInfo> FieldsOf(Type type)
        {
            List<FieldInfo> fields;
            if (Fields.TryGetValue(type, out fields)) return fields;
            fields = new List<FieldInfo>();
            for (Type t = type; t != typeof(object); t = t.BaseType)
                fields.AddRange(t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(f => !f.IsInitOnly));
            return Fields[type] = fields;
        }

        private static object Copy(object value)
        {
            var parameters = value as Dictionary<BuiltInParameter, Parameter>;
            if (parameters != null) return parameters.ToDictionary(p => p.Key, p => p.Value.Copy());
            var looks = value as Dictionary<long, OverrideGraphicSettings>;
            if (looks != null) return new Dictionary<long, OverrideGraphicSettings>(looks);
            var leaders = value as List<Leader>;
            if (leaders != null) return leaders.Select(l => l.Copy()).ToList();
            var along = value as LocationCurve;
            return along != null ? new LocationCurve { Curve = along.Curve } : value;
        }

        internal State Keep()
        {
            return new State
            {
                Order = Order.ToList(),
                Table = Elements.ToDictionary(e => e.Key, e => new KeyValuePair<Element, List<KeyValuePair<FieldInfo, object>>>(e.Value,
                    FieldsOf(e.Value.GetType()).Select(f => new KeyValuePair<FieldInfo, object>(f, Copy(f.GetValue(e.Value)))).ToList())),
            };
        }

        internal void Restore(State state)
        {
            Order = state.Order;
            Elements = state.Table.ToDictionary(e => e.Key, e => e.Value.Key);
            foreach (KeyValuePair<Element, List<KeyValuePair<FieldInfo, object>>> one in state.Table.Values)
                foreach (KeyValuePair<FieldInfo, object> field in one.Value) field.Key.SetValue(one.Key, field.Value);
        }
    }

    public sealed class FailureMessageAccessor
    {
        internal string Text;
        public FailureSeverity GetSeverity() { return FailureSeverity.Error; }
        public string GetDescriptionText() { return Text; }
    }

    public sealed class FailuresAccessor
    {
        internal string Text;
        public IList<FailureMessageAccessor> GetFailureMessages() { return new[] { new FailureMessageAccessor { Text = Text } }; }
        public void DeleteWarning(FailureMessageAccessor message) { }
    }

    public interface IFailuresPreprocessor { FailureProcessingResult PreprocessFailures(FailuresAccessor accessor); }

    public sealed class FailureHandlingOptions
    {
        internal IFailuresPreprocessor Preprocessor;
        public FailureHandlingOptions SetFailuresPreprocessor(IFailuresPreprocessor it) { Preprocessor = it; return this; }
        public FailureHandlingOptions SetClearAfterRollback(bool on) { return this; }
    }

    public abstract class Undoable : IDisposable
    {
        internal readonly Document Doc;
        private Document.State kept;
        internal bool Ended;
        internal Undoable(Document doc) { Doc = doc; }
        public TransactionStatus Start() { kept = Doc.Keep(); return TransactionStatus.Started; }
        public bool HasStarted() { return kept != null; }
        public bool HasEnded() { return Ended; }
        public bool IsValidObject { get { return true; } }
        public TransactionStatus RollBack()
        {
            if (Ended || kept == null) throw new InvalidOperationException("not open");
            Ended = true;
            Doc.Restore(kept);
            return TransactionStatus.RolledBack;
        }
        public void Dispose() { if (kept != null && !Ended) RollBack(); }
    }

    public sealed class Transaction : Undoable
    {
        private FailureHandlingOptions options = new FailureHandlingOptions();
        public Transaction(Document doc, string name) : base(doc) { }
        public FailureHandlingOptions GetFailureHandlingOptions() { return options; }
        public void SetFailureHandlingOptions(FailureHandlingOptions value) { options = value; }
        public TransactionStatus Commit()
        {
            Doc.FailAt--;
            if (Doc.Fail != null && Doc.FailAt < 1)
            {
                string text = Doc.Fail;
                Doc.Fail = null;
                if (options.Preprocessor.PreprocessFailures(new FailuresAccessor { Text = text }) == FailureProcessingResult.ProceedWithRollBack) return RollBack();
            }
            Ended = true;
            Doc.Regenerate();
            return TransactionStatus.Committed;
        }
    }

    public sealed class SubTransaction : Undoable
    {
        public SubTransaction(Document doc) : base(doc) { }
        public TransactionStatus Commit() { Ended = true; return TransactionStatus.Committed; }
    }

    public sealed class TransactionGroup : Undoable
    {
        public TransactionGroup(Document doc, string name) : base(doc) { }
        public TransactionStatus Assimilate() { Ended = true; Doc.Undo++; return TransactionStatus.Committed; }
    }

    public sealed class FilteredElementCollector : IEnumerable<Element>
    {
        private List<Element> found;
        public FilteredElementCollector(Document doc) { found = doc.Elements.Values.ToList(); }
        public FilteredElementCollector(Document doc, ElementId view) { found = doc.Elements.Values.Where(e => e.OwnerViewId.Value == view.Value && !e.Hidden).ToList(); }
        public FilteredElementCollector OwnedByView(ElementId view) { found = found.Where(e => e.OwnerViewId.Value == view.Value).ToList(); return this; }
        public FilteredElementCollector OfClass(Type type) { found = found.Where(type.IsInstanceOfType).ToList(); return this; }
        public FilteredElementCollector WhereElementIsNotElementType() { found = found.Where(e => !(e is GroupType)).ToList(); return this; }
        public int GetElementCount() { return found.Count; }
        public IEnumerator<Element> GetEnumerator() { return found.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() { return found.GetEnumerator(); }
    }

    public static class ElementTransformUtils
    {
        public static void MoveElement(Document doc, ElementId id, XYZ by)
        {
            Element e = doc.GetElement(id);
            if (e.Pinned) throw new InvalidOperationException("The element is pinned");
            if (e.GroupId.Value > 0) throw new InvalidOperationException("The element is in a group");
            e.Move(by.X, by.Y);
        }
        public static void MoveElements(Document doc, ICollection<ElementId> ids, XYZ by) { foreach (ElementId id in ids) MoveElement(doc, id, by); }
    }

    public static class DetailElementOrderUtils
    {
        /// <summary>As in Revit 2023, which cannot say.</summary>
        internal static bool Blind;
        public static bool IsDetailElement(Document doc, View view, ElementId id)
        {
            Element e = doc.GetElement(id);
            return e is CurveElement || e is FilledRegion || (e is FamilyInstance && !(e is AnnotationSymbol));
        }
        public static IList<ElementId> GetDrawOrderForDetails(View view, ISet<ElementId> ids)
        {
            if (Blind) throw new MissingMethodException("GetDrawOrderForDetails");
            return view.Doc.Order.Select(v => new ElementId(v)).Where(ids.Contains).ToList();
        }
        public static void BringToFront(Document doc, View view, ElementId id) { doc.Order.Remove(id.Value); doc.Order.Add(id.Value); }
        public static void SendToBack(Document doc, View view, ElementId id) { doc.Order.Remove(id.Value); doc.Order.Insert(0, id.Value); }
    }

    public sealed class WorksharingTooltipInfo { public string Owner { get; internal set; } }

    public static class WorksharingUtils
    {
        public static ICollection<ElementId> CheckoutElements(Document doc, ICollection<ElementId> ids) { return ids.Where(i => !doc.Held.ContainsKey(i.Value)).ToList(); }
        public static CheckoutStatus GetCheckoutStatus(Document doc, ElementId id)
        {
            string who;
            return doc.Held.TryGetValue(id.Value, out who) && who != "" ? CheckoutStatus.OwnedByOtherUser : CheckoutStatus.NotOwned;
        }
        public static ModelUpdatesStatus GetModelUpdatesStatus(Document doc, ElementId id) { return ModelUpdatesStatus.CurrentWithCentral; }
        public static WorksharingTooltipInfo GetWorksharingTooltipInfo(Document doc, ElementId id) { return new WorksharingTooltipInfo { Owner = doc.Held[id.Value] }; }
    }
}

namespace Autodesk.Revit.UI
{
    using Autodesk.Revit.DB;

    public sealed class UIView
    {
        internal IList<XYZ> Corners = new[] { new XYZ(-10, -10, 0), new XYZ(30, 20, 0) };
        public ElementId ViewId { get; internal set; }
        public IList<XYZ> GetZoomCorners() { return Corners; }
        public void ZoomAndCenterRectangle(XYZ a, XYZ b) { Corners = new[] { a, b }; }
    }

    public sealed class Selection
    {
        internal List<ElementId> Ids = new List<ElementId>();
        public ICollection<ElementId> GetElementIds() { return Ids; }
        public void SetElementIds(ICollection<ElementId> ids) { Ids = ids.ToList(); }
    }

    public sealed class UIDocument
    {
        internal readonly List<UIView> Open;
        internal UIDocument(Document doc, View view)
        {
            Document = doc;
            ActiveView = view;
            Open = new List<UIView> { new UIView { ViewId = view.Id } };
        }
        public Document Document { get; }
        public View ActiveView { get; internal set; }
        public Selection Selection { get; } = new Selection();
        public IList<UIView> GetOpenUIViews() { return Open; }
    }
}

namespace RevoBIM.Helpers
{
    /// <summary>What LsCore.cs asks of the add-in's own helpers. The checks never write a file.</summary>
    internal static class RevoBuild { public static string DataDir() { throw new InvalidOperationException("the checks write no files"); } }
    internal static class RevoChrome { public static readonly string[] ThemeCycle = { "follow", "dark", "light" }; }
}
