using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace RevoBIM.FamilyRecipes.Core
{
    public enum ItemKind { Line, Arc, Circle, Filled, Text, Label, Plane }
    public enum HAlign { Left, Center, Right }
    public enum VAlign { Top, Middle, Bottom }

    /// <summary>Points are saved as [x, y] in millimetres, y up, from the symbol's insertion point. Paper millimetres for a generic annotation, real ones for the rest.</summary>
    sealed class PointJson : JsonConverter<Point>
    {
        public override Point Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
        {
            if (r.TokenType != JsonTokenType.StartArray) throw new JsonException("A point must be [x, y].");
            r.Read(); var x = r.GetDouble(); r.Read(); var y = r.GetDouble(); r.Read();
            if (r.TokenType != JsonTokenType.EndArray) throw new JsonException("A point must be [x, y].");
            return new Point(x, y);
        }
        public override void Write(Utf8JsonWriter w, Point p, JsonSerializerOptions o)
        { w.WriteStartArray(); w.WriteNumberValue(Math.Round(p.X, 4)); w.WriteNumberValue(Math.Round(p.Y, 4)); w.WriteEndArray(); }
    }

    /// <summary>One thing in a symbol. Which fields matter depends on Kind.</summary>
    public sealed class SketchItem
    {
        public string Id { get; set; } = NewId();
        public ItemKind Kind { get; set; }
        /// <summary>Line: start, end. Arc: start, a point on it, end. Circle: centre. Filled: the loop. Text and label: insertion point. Plane: any point on it.</summary>
        public List<Point> Points { get; set; } = new List<Point>();
        public double Radius { get; set; }
        /// <summary>Line style, which becomes a subcategory in Revit.</summary>
        public string Style { get; set; }
        /// <summary>Filled region that hides what is behind it instead of filling solid.</summary>
        public bool Masking { get; set; }
        /// <summary>Colour of a solid fill.</summary>
        public string Fill { get; set; }

        // reference plane: drives linework that sits on it. Parameter, Instance and Description are shared with labels.
        public bool Upright { get; set; }
        /// <summary>The parameter is the whole width across the centre, with a matching plane on the other side.</summary>
        public bool BothSides { get; set; }

        /// <summary>
        /// Anything but a plane: moves as one piece with this plane instead of corner by corner. A plane's id, then "+" for the
        /// plane itself or "-" for its twin on the other side. X for upright planes, Y for level ones.
        /// </summary>
        public string FollowX { get; set; }
        public string FollowY { get; set; }
        static string Other(string f) { return string.IsNullOrEmpty(f) ? f : f.Substring(0, f.Length - 1) + (f.EndsWith("+") ? "-" : "+"); }

        // text and label
        public string Text { get; set; }
        public string TextType { get; set; }
        public HAlign H { get; set; } = HAlign.Center;
        public VAlign V { get; set; } = VAlign.Middle;
        public double Rotation { get; set; }
        public double WrapWidth { get; set; }
        public bool KeepReadable { get; set; } = true;
        /// <summary>Set on text read from a drawing, which is placed by its baseline until SketchImport.GiveTypes moves it.</summary>
        [JsonIgnore] public bool OnBaseline { get; set; }

        // label only: the same columns as Revit's Edit Label, plus a note for Claude
        public string Parameter { get; set; }
        public int Spaces { get; set; } = 1;
        public string Prefix { get; set; }
        public string Suffix { get; set; }
        public bool Break { get; set; }
        public bool WrapBetweenParametersOnly { get; set; }
        public bool Instance { get; set; }
        public string Description { get; set; }

        public static string NewId() { return Guid.NewGuid().ToString("N").Substring(0, 8); }
        /// <summary>Has a line style.</summary>
        [JsonIgnore] public bool Drawn { get { return !IsText && Kind != ItemKind.Plane; } }
        [JsonIgnore] public bool IsText { get { return Kind == ItemKind.Text || Kind == ItemKind.Label; } }
        /// <summary>What shows on screen: a label shows its sample value, as in the family editor.</summary>
        [JsonIgnore]
        public string Shown
        {
            get
            {
                if (Kind != ItemKind.Label) return Text ?? "";
                var s = string.IsNullOrEmpty(Text) ? (string.IsNullOrEmpty(Parameter) ? "Label" : Parameter) : Text;
                return (Prefix ?? "") + s + (Suffix ?? "");
            }
        }

        public static SketchItem Line(Point a, Point b, string style) { return new SketchItem { Kind = ItemKind.Line, Points = { a, b }, Style = style }; }
        public static SketchItem Circle(Point c, double r, string style) { return new SketchItem { Kind = ItemKind.Circle, Points = { c }, Radius = r, Style = style }; }
        public static SketchItem Arc(Point a, Point mid, Point b, string style) { return new SketchItem { Kind = ItemKind.Arc, Points = { a, mid, b }, Style = style }; }

        public SketchItem Copy()
        {
            var c = (SketchItem)MemberwiseClone();
            c.Points = Points.ToList(); c.Id = NewId();
            return c;
        }

        /// <summary>Move, turn, mirror or scale. The matrix must not stretch or skew.</summary>
        public void Transform(Matrix m)
        {
            Points = Points.Select(m.Transform).ToList();
            var scale = Math.Sqrt(Math.Abs(m.Determinant));
            Radius *= scale; WrapWidth *= scale;
            if (Math.Abs(m.M12) > scale * 0.01) FollowX = FollowY = null; else { if (m.M11 < 0) FollowX = Other(FollowX); if (m.M22 < 0) FollowY = Other(FollowY); }
            if (Kind == ItemKind.Plane) { var n = m.Transform(Upright ? new Vector(1, 0) : new Vector(0, 1)); Upright = Math.Abs(n.X) >= Math.Abs(n.Y); return; }
            if (!IsText) return;
            var mirrored = m.Determinant < 0;
            // Text is never drawn backwards. Mirroring swaps the side it is justified to instead.
            var along = m.Transform(new Vector(Math.Cos(Rotation * Math.PI / 180), Math.Sin(Rotation * Math.PI / 180)));
            var angle = Math.Atan2(along.Y, along.X) * 180 / Math.PI;
            if (mirrored && (angle > 90.001 || angle <= -90.001)) { angle += 180; H = H == HAlign.Left ? HAlign.Right : H == HAlign.Right ? HAlign.Left : H; }
            else if (mirrored) V = V == VAlign.Top ? VAlign.Bottom : V == VAlign.Bottom ? VAlign.Top : V;
            Rotation = Math.Round(Normal(angle), 4);
        }
        static double Normal(double a) { a %= 360; if (a > 180) a -= 360; if (a <= -180) a += 360; return a; }
    }

    /// <summary>The settings of a Revit text or label type.</summary>
    public sealed class TextStyle
    {
        public string Name { get; set; } = "2.5mm Arial";
        public string Font { get; set; } = "Arial";
        public double SizeMm { get; set; } = 2.5;
        public double WidthFactor { get; set; } = 1;
        public double TabSizeMm { get; set; } = 12.7;
        public bool Bold { get; set; }
        public bool Italic { get; set; }
        public bool Underline { get; set; }
        /// <summary>Background: opaque hides what is behind the text.</summary>
        public bool Opaque { get; set; }
        public bool ShowBorder { get; set; }
        public double BorderOffsetMm { get; set; } = 2;
        public string Colour { get; set; } = "#000000";
        public TextStyle Copy() { return (TextStyle)MemberwiseClone(); }
    }

    public sealed class LineStyle
    {
        public string Name { get; set; }
        /// <summary>Revit annotation line weight, 1 to 16.</summary>
        public int Weight { get; set; } = 1;
        public string Pattern { get; set; } = "Solid";
        public string Colour { get; set; } = "#000000";
        /// <summary>Custom pattern only: dash, gap, dash, gap in millimetres. A dash of 0 is a dot.</summary>
        public List<double> Segments { get; set; }

        public const string Custom = "Custom";
        public static readonly string[] Patterns = { "Solid", "Dash", "Long dash", "Dot", "Centre", "Dash dot", "Dash dot dot", Custom };
        [JsonIgnore]
        public double[] Dashes
        {
            get
            {
                switch (Pattern)
                {
                    case "Dash": return new[] { 1.5, 0.8 }; case "Long dash": return new[] { 6, 1.5 }; case "Dot": return new[] { 0, 0.8 }; case "Centre": return new[] { 4, 0.8, 0.8, 0.8 };
                    case "Dash dot": return new[] { 3, 0.8, 0, 0.8 }; case "Dash dot dot": return new[] { 3, 0.8, 0, 0.8, 0, 0.8 };
                    case Custom: return Segments == null ? new double[0] : Segments.ToArray(); default: return new double[0];
                }
            }
        }
        /// <summary>A custom pattern is named by its sizes, so two different ones never share a name in Revit.</summary>
        [JsonIgnore] public string PatternName { get { return Pattern == Custom ? "Dash " + string.Join("-", Dashes.Select(d => d.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))) : Pattern; } }

        /// <summary>Reads "4, 0.8, 0, 0.8". Null when it cannot be a Revit pattern.</summary>
        public static List<double> ReadDashes(string text)
        {
            var list = new List<double>();
            foreach (var t in (text ?? "").Split(new[] { ' ', ',', ';', '-' }, StringSplitOptions.RemoveEmptyEntries)) { double d; if (!double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d) || !Good(d, list.Count)) return null; list.Add(d); }
            return list.Count >= 2 && list.Count % 2 == 0 && list.Count <= 20 ? list : null;
        }
        /// <summary>Revit will not take a dash or gap shorter than about half a millimetre.</summary>
        static bool Good(double d, int at) { return d == 0 && at % 2 == 0 || d >= 0.53 && d <= 200; }

        /// <summary>What is wrong with a name for a Revit subcategory, or null.</summary>
        public static string NameProblem(string name, SymbolSketch s, LineStyle self)
        {
            name = (name ?? "").Trim(); if (name.Length == 0) return "Give the line style a name.";
            if (name.IndexOfAny("\\:{}[]|;<>?`~".ToCharArray()) >= 0) return "Revit names cannot contain \\ : { } [ ] | ; < > ? ` ~";
            if (s.LineStyles.Any(l => l != self && string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase))) return "There is already a line style called " + name + ".";
            return null;
        }
        public static Color Rgb(string hex) { try { var c = (Color)ColorConverter.ConvertFromString(hex); return Color.FromRgb(c.R, c.G, c.B); } catch { return Colors.Black; } }
        public static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
        public LineStyle Copy() { var c = (LineStyle)MemberwiseClone(); c.Segments = Segments == null ? null : Segments.ToList(); return c; }

        /// <summary>Puts right anything a hand-edited or received file could get wrong.</summary>
        public static List<LineStyle> Clean(List<LineStyle> list)
        {
            var good = new List<LineStyle>();
            foreach (var l in list ?? new List<LineStyle>())
            {
                if (l == null || string.IsNullOrWhiteSpace(l.Name) || good.Any(g => string.Equals(g.Name, l.Name, StringComparison.OrdinalIgnoreCase))) continue;
                l.Weight = Math.Max(1, Math.Min(16, l.Weight)); l.Colour = Hex(Rgb(l.Colour)); if (!Patterns.Contains(l.Pattern)) l.Pattern = "Solid";
                if (l.Pattern == Custom && ReadDashes(string.Join(" ", l.Dashes.Select(d => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture)))) == null) { l.Pattern = "Solid"; l.Segments = null; }
                good.Add(l);
            }
            foreach (var d in Defaults().Where(d => d.Name == InvisibleName || d.Name == Default)) if (good.All(g => g.Name != d.Name)) { if (d.Name == Default) good.Insert(0, d); else good.Add(d); }
            var first = good.First(g => g.Name == Default); good.Remove(first); good.Insert(0, first); return good;
        }
        /// <summary>Revit's usual annotation pen widths in millimetres. Used for the screen only.</summary>
        static readonly double[] Pens = { 0.1, 0.18, 0.25, 0.35, 0.5, 0.7, 1, 1.4, 2, 2.8, 4, 5, 5, 6, 7, 8 };
        [JsonIgnore] public double WidthMm { get { return Pens[Math.Max(0, Math.Min(15, Weight - 1))]; } }
        [JsonIgnore] public bool Invisible { get { return Name == InvisibleName; } }
        public const string InvisibleName = "<Invisible lines>", Default = "Generic Annotations";
        public static List<LineStyle> Defaults()
        {
            return new List<LineStyle> {
                new LineStyle { Name = Default, Weight = 1 }, new LineStyle { Name = "Thin Lines", Weight = 1 }, new LineStyle { Name = "Medium Lines", Weight = 3 }, new LineStyle { Name = "Wide Lines", Weight = 5 },
                new LineStyle { Name = "Hidden", Weight = 1, Pattern = "Dash" }, new LineStyle { Name = "Centreline", Weight = 1, Pattern = "Centre" }, new LineStyle { Name = InvisibleName, Weight = 1 } };
        }
    }

    /// <summary>A file shown behind the sketch. Units are millimetres for PDF and DWG and pixels for pictures.</summary>
    public sealed class Underlay
    {
        public string File { get; set; }
        public int Page { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        /// <summary>Paper millimetres for each unit of the file.</summary>
        public double Scale { get; set; } = 1;
        public double Rotation { get; set; }
        public double Opacity { get; set; } = 0.45;
        public bool Visible { get; set; } = true;
        /// <summary>From the file (centre origin, y up) to the sketch.</summary>
        public Matrix ToSketch() { var m = Matrix.Identity; m.Scale(Scale, Scale); m.Rotate(Rotation); m.Translate(X, Y); return m; }
    }

    /// <summary>A symbol drawn in the tool. Saved as Name.symbol (JSON) with Name.symbol.png beside it.</summary>
    public sealed class SymbolSketch
    {
        public const string Extension = ".symbol";
        public int Schema { get; set; } = 1;
        public string Name { get; set; } = "Symbol";
        /// <summary>One of SymbolUse.Keys.</summary>
        public string View { get; set; } = "annotation";
        public string Notes { get; set; } = "";
        /// <summary>The view scale a real size symbol is drawn for. Only affects how big text and line widths look here.</summary>
        public double ViewScale { get; set; } = 50;
        /// <summary>Nest the symbol inside the family being built, in this view, at these detail levels.</summary>
        public bool Attach { get; set; } = true;
        public string HostView { get; set; } = "plan";
        public bool Coarse { get; set; } = true;
        public bool Medium { get; set; } = true;
        public bool Fine { get; set; }
        [JsonIgnore] public bool RealSize { get { return View != SymbolUse.Annotation; } }
        /// <summary>Drawing millimetres for each paper millimetre.</summary>
        [JsonIgnore] public double Factor { get { return RealSize ? ViewScale : 1; } }
        public double GridMm { get; set; } = 2.5;
        public bool ShowGrid { get; set; } = true;
        public bool SnapToGrid { get; set; } = true;
        public bool ShowReferences { get; set; } = true;
        public List<SketchItem> Items { get; set; } = new List<SketchItem>();
        public List<TextStyle> TextTypes { get; set; } = new List<TextStyle> { new TextStyle(), new TextStyle { Name = "1.8mm Arial", SizeMm = 1.8 }, new TextStyle { Name = "3.5mm Arial", SizeMm = 3.5 } };
        public List<LineStyle> LineStyles { get; set; } = LineStyle.Defaults();
        public Underlay Underlay { get; set; }

        static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true, PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter(), new PointJson() }
        };
        public string ToJson() { return JsonSerializer.Serialize(this, Options); }

        public static SymbolSketch Parse(string json)
        {
            SymbolSketch s;
            try { s = JsonSerializer.Deserialize<SymbolSketch>(json, Options); }
            catch (JsonException ex) { throw new InvalidDataException("The symbol sketch could not be read: " + ex.Message); }
            if (s == null || s.Schema != 1) throw new InvalidDataException("This symbol was drawn in a newer version of the tool.");
            s.Items = (s.Items ?? new List<SketchItem>()).Where(Valid).ToList();
            if (s.TextTypes == null || s.TextTypes.Count == 0) s.TextTypes = new List<TextStyle> { new TextStyle() };
            s.LineStyles = s.LineStyles == null || s.LineStyles.Count == 0 ? LineStyle.Defaults() : LineStyle.Clean(s.LineStyles);
            if (!SymbolUse.Keys.Contains(s.View)) s.View = SymbolUse.Annotation;
            if (!(s.ViewScale >= 1 && s.ViewScale <= 10000)) s.ViewScale = 50;
            if (s.HostView != "front" && s.HostView != "side") s.HostView = "plan";
            if (!(s.GridMm > 0.05)) s.GridMm = 2.5;
            return s;
        }
        public static SymbolSketch Load(string path) { return Parse(System.IO.File.ReadAllText(path)); }

        static bool Valid(SketchItem i)
        {
            if (i == null || i.Points == null || i.Points.Any(p => double.IsNaN(p.X + p.Y) || double.IsInfinity(p.X + p.Y))) return false;
            var need = i.Kind == ItemKind.Line ? 2 : i.Kind == ItemKind.Arc || i.Kind == ItemKind.Filled ? 3 : 1;
            return i.Points.Count >= need && (i.Kind != ItemKind.Circle || i.Radius > 0);
        }

        public LineStyle StyleNamed(string name) { return LineStyles.FirstOrDefault(t => t.Name == name); }
        public TextStyle TypeOf(SketchItem i) { return TextTypes.FirstOrDefault(t => t.Name == i.TextType) ?? TextTypes[0]; }
        public LineStyle StyleOf(SketchItem i) { return LineStyles.FirstOrDefault(t => t.Name == i.Style) ?? LineStyles[0]; }

        /// <summary>Takes everything an undo step should bring back.</summary>
        public void Restore(SymbolSketch s)
        {
            Name = s.Name; View = s.View; Notes = s.Notes; ViewScale = s.ViewScale; Attach = s.Attach; HostView = s.HostView; Coarse = s.Coarse; Medium = s.Medium; Fine = s.Fine;
            Items = s.Items; TextTypes = s.TextTypes; LineStyles = s.LineStyles; Underlay = s.Underlay; GridMm = s.GridMm;
        }

        /// <summary>The first style is the category itself, so its name depends on what the symbol becomes.</summary>
        public string Shown(LineStyle l) { return l.Name != LineStyle.Default ? l.Name : View == SymbolUse.Annotation ? "Generic Annotations" : View == SymbolUse.Detail ? "Detail Items" : "Family category"; }

        /// <summary>What stops the symbol being used, or null.</summary>
        public string Problem()
        {
            if (Items.All(i => i.Kind == ItemKind.Plane)) return "Draw something first.";
            foreach (var l in Items.Where(i => i.Kind == ItemKind.Label))
                if (string.IsNullOrWhiteSpace(l.Parameter) && string.IsNullOrWhiteSpace(l.Description)) return "Give the label \"" + l.Shown + "\" a parameter name or a description, so Claude knows what it is for.";
            if (!RealSize) return null;
            foreach (var p in Items.Where(i => i.Kind == ItemKind.Plane))
            {
                if (Flex.Size(p) < 0.01) return "A reference plane sits on the middle line. Move it or delete it.";
                if (string.IsNullOrWhiteSpace(p.Parameter) && string.IsNullOrWhiteSpace(p.Description)) return "Give the reference plane a parameter name or a description, so Claude knows what drives it.";
            }
            foreach (var g in Items.Where(i => i.Kind == ItemKind.Plane && !string.IsNullOrWhiteSpace(i.Parameter)).GroupBy(i => i.Parameter.Trim(), StringComparer.OrdinalIgnoreCase))
                if (g.Max(p => Flex.Size(p)) - g.Min(p => Flex.Size(p)) > 0.01) return g.Key + " drives two reference planes of different sizes.";
            return null;
        }
    }

    /// <summary>Plane geometry shared by the editor, the importers and the tracer.</summary>
    public static class Geo
    {
        public static double Dist(Point a, Point b) { return (a - b).Length; }
        public static Point Mid(Point a, Point b) { return new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2); }

        /// <summary>Circle through three points. False when they are in a line.</summary>
        public static bool Circle(Point a, Point b, Point c, out Point centre, out double radius)
        {
            centre = new Point(); radius = 0;
            var d = 2 * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
            var size = Math.Max(Dist(a, b), Math.Max(Dist(b, c), Dist(a, c)));
            if (size < 1e-9 || Math.Abs(d) < size * size * 1e-6) return false;
            double a2 = a.X * a.X + a.Y * a.Y, b2 = b.X * b.X + b.Y * b.Y, c2 = c.X * c.X + c.Y * c.Y;
            centre = new Point((a2 * (b.Y - c.Y) + b2 * (c.Y - a.Y) + c2 * (a.Y - b.Y)) / d, (a2 * (c.X - b.X) + b2 * (a.X - c.X) + c2 * (b.X - a.X)) / d);
            radius = Dist(centre, a);
            return true;
        }

        /// <summary>Points along an arc given as start, a point on it, end.</summary>
        public static List<Point> ArcPoints(IList<Point> p, int steps)
        {
            Point c; double r;
            if (!Circle(p[0], p[1], p[2], out c, out r)) return new List<Point> { p[0], p[2] };
            double a0 = Angle(c, p[0]), a1 = Angle(c, p[1]), a2 = Angle(c, p[2]), full = 2 * Math.PI;
            double toMid = Wrap(a1 - a0), toEnd = Wrap(a2 - a0);
            var sweep = toMid <= toEnd ? toEnd : toEnd - full;
            return Enumerable.Range(0, steps + 1).Select(i => On(c, r, a0 + sweep * i / steps)).ToList();
        }
        public static double Angle(Point c, Point p) { return Math.Atan2(p.Y - c.Y, p.X - c.X); }
        static double Wrap(double a) { a %= 2 * Math.PI; return a < 0 ? a + 2 * Math.PI : a; }
        public static Point On(Point c, double r, double a) { return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); }

        public static double ToSegment(Point p, Point a, Point b)
        {
            var ab = b - a; var len = ab.LengthSquared;
            var t = len < 1e-12 ? 0 : Math.Max(0, Math.Min(1, Vector.Multiply(p - a, ab) / len));
            return Dist(p, a + ab * t);
        }

        /// <summary>The outline as straight pieces, for picking, bounds and boxes.</summary>
        public static List<Point> Outline(SketchItem i)
        {
            switch (i.Kind)
            {
                case ItemKind.Arc: return ArcPoints(i.Points, 32);
                case ItemKind.Circle: return Enumerable.Range(0, 49).Select(k => On(i.Points[0], i.Radius, k * Math.PI / 24)).ToList();
                case ItemKind.Filled: return i.Points.Concat(new[] { i.Points[0] }).ToList();
                default: return i.Points.ToList();
            }
        }

        public static Rect Bounds(IEnumerable<Point> points)
        {
            var r = Rect.Empty; foreach (var p in points) r.Union(p); return r;
        }

        /// <summary>Fits a circle to a run of points (Kasa). Returns the worst distance from it.</summary>
        public static double FitCircle(IList<Point> pts, out Point centre, out double radius)
        {
            double mx = pts.Average(p => p.X), my = pts.Average(p => p.Y), suu = 0, svv = 0, suv = 0, suuu = 0, svvv = 0, suvv = 0, svuu = 0;
            foreach (var p in pts) { double u = p.X - mx, v = p.Y - my; suu += u * u; svv += v * v; suv += u * v; suuu += u * u * u; svvv += v * v * v; suvv += u * v * v; svuu += v * u * u; }
            var det = suu * svv - suv * suv; centre = new Point(mx, my); radius = 0;
            if (Math.Abs(det) < 1e-9) return double.MaxValue;
            double uc = (svv * (suuu + suvv) - suv * (svvv + svuu)) / (2 * det), vc = (suu * (svvv + svuu) - suv * (suuu + suvv)) / (2 * det);
            var c = new Point(uc + mx, vc + my); var r = Math.Sqrt(uc * uc + vc * vc + (suu + svv) / pts.Count);
            centre = c; radius = r;
            return pts.Max(p => Math.Abs(Dist(p, c) - r));
        }

        /// <summary>Ramer-Douglas-Peucker: the fewest points that stay within the tolerance.</summary>
        public static List<Point> Simplify(IList<Point> pts, double tolerance)
        {
            if (pts.Count < 3) return pts.ToList();
            var keep = new bool[pts.Count]; keep[0] = keep[pts.Count - 1] = true;
            var work = new Stack<Tuple<int, int>>(); work.Push(Tuple.Create(0, pts.Count - 1));
            while (work.Count > 0)
            {
                var s = work.Pop(); double worst = 0; var at = -1;
                for (var i = s.Item1 + 1; i < s.Item2; i++) { var d = ToSegment(pts[i], pts[s.Item1], pts[s.Item2]); if (d > worst) { worst = d; at = i; } }
                if (worst > tolerance) { keep[at] = true; work.Push(Tuple.Create(s.Item1, at)); work.Push(Tuple.Create(at, s.Item2)); }
            }
            return pts.Where((p, i) => keep[i]).ToList();
        }
    }
}
