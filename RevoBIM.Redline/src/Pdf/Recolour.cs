using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>The page holds something the recolour can't be sure of. It is left as it was and the page takes another route.</summary>
    public sealed class NotConvertible(string why) : Exception(why);

    static class PdfItems
    {
        public static PdfItem? Real(this PdfItem? item) { while (item is PdfReference r) item = r.Value; return item; }
        public static string N(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
        public static string Rgb(Rgb c, bool stroke) => $"{N(c.R)} {N(c.G)} {N(c.B)} {(stroke ? "RG" : "rg")}";
        public static double Value(PdfItem? item) => item.Real() switch
        {
            PdfInteger i => i.Value, PdfReal r => r.Value, PdfLongInteger l => l.Value, PdfIntegerObject i => i.Value, PdfRealObject r => r.Value,
            _ => throw new NotConvertible("a number was expected"),
        };
        public static double[] Numbers(PdfItem? item) => item.Real() is PdfArray a ? a.Elements.Select(Value).ToArray() : throw new NotConvertible("a list of numbers was expected");

        public static PdfDictionary NewStream(PdfDocument doc, byte[] bytes)
        {
            var d = new PdfDictionary(doc); d.CreateStream(bytes); d.Stream.Zip(); doc.Internals.AddObject(d); return d;
        }

        /// <summary>PdfDictionary.Clone leaves the stream without an owner, so copies are made here. References stay references.</summary>
        public static PdfDictionary Copy(PdfDocument doc, PdfDictionary from)
        {
            var to = new PdfDictionary(doc); foreach (var key in from.Elements.Keys.ToList()) { var v = from.Elements[key]!; to.Elements[key] = v is PdfReference ? v : v.Clone(); }
            if (from.Stream != null) { var filter = to.Elements["/Filter"]; to.CreateStream(from.Stream.Value); if (filter != null) to.Elements["/Filter"] = filter; }
            return to;
        }

        public static void Refill(PdfDictionary d, byte[] bytes) { d.Elements.Remove("/Filter"); d.Elements.Remove("/DecodeParms"); d.Stream.Value = bytes; d.Stream.Zip(); }

        public static byte[] Bytes(PdfDictionary d)
        {
            if (d.Stream == null) return [];
            if (!d.Elements.ContainsKey("/Filter")) return d.Stream.Value;
            var filters = d.Elements["/Filter"].Real() is PdfArray a ? a.Elements.Select(e => e.Real()?.ToString()).ToArray() : [d.Elements.GetName("/Filter")];
            if (filters.Any(f => f is not ("/FlateDecode" or "/Fl" or "/LZWDecode" or "/LZW" or "/ASCII85Decode" or "/A85" or "/ASCIIHexDecode" or "/AHx"))) throw new NotConvertible("compression " + string.Join(" ", filters));
            return d.Stream.UnfilteredValue;
        }
    }

    /// <summary>A colour space as a way from its numbers to RGB.</summary>
    sealed record Space(int Count, double[] Start, Func<double[], Rgb> To, Space? Under = null, bool Pattern = false)
    {
        static readonly Space Grey = new(1, [0], v => new Rgb(v[0], v[0], v[0])), Colour = new(3, [0, 0, 0], v => new Rgb(v[0], v[1], v[2])), Cmyk = new(4, [0, 0, 0, 1], v => CmykColours.ToRgb(v[0], v[1], v[2], v[3]));

        public static Space Read(PdfItem? item, PdfDictionary? resources, int depth = 0)
        {
            item = item.Real(); if (depth > 8) throw new NotConvertible("colour spaces nested too deeply");
            if (item is PdfName or PdfNameObject)
            {
                var name = item.ToString()!;
                switch (name)
                {
                    case "/DeviceGray" or "/G" or "/CalGray": return Grey;
                    case "/DeviceRGB" or "/RGB" or "/CalRGB": return Colour;
                    case "/DeviceCMYK" or "/CMYK": return Cmyk;
                    case "/Pattern": return new Space(0, [], _ => default, null, true);
                }
                var found = (resources?.Elements["/ColorSpace"].Real() as PdfDictionary)?.Elements[name];
                return found != null ? Read(found, resources, depth + 1) : throw new NotConvertible("colour space " + name);
            }
            if (item is not PdfArray a || a.Elements.Count == 0) throw new NotConvertible("an unreadable colour space");
            var kind = a.Elements[0].Real()!.ToString();
            switch (kind)
            {
                case "/CalGray": return Grey;
                case "/CalRGB": return Colour;
                case "/ICCBased":
                    return (a.Elements[1].Real() as PdfDictionary)?.Elements.GetInteger("/N") switch { 1 => Grey, 3 => Colour, 4 => Cmyk, _ => throw new NotConvertible("an unusual ICC profile") };
                case "/Indexed" or "/I":
                {
                    var under = Read(a.Elements[1], resources, depth + 1); var top = (int)PdfItems.Value(a.Elements[2]);
                    var table = a.Elements[3].Real() switch { PdfDictionary d => PdfItems.Bytes(d), PdfString s => s.Value.Select(ch => ch < 256 ? (byte)ch : throw new NotConvertible("an unreadable colour table")).ToArray(), PdfStringObject s => s.Value.Select(ch => ch < 256 ? (byte)ch : throw new NotConvertible("an unreadable colour table")).ToArray(), _ => throw new NotConvertible("an unreadable colour table") };
                    if (table.Length < (top + 1) * under.Count) throw new NotConvertible("a colour table that is too short");
                    return new Space(1, [0], v => { var i = (int)Math.Clamp(v[0], 0, top); return under.To(Enumerable.Range(0, under.Count).Select(k => table[i * under.Count + k] / 255.0).ToArray()); });
                }
                case "/Separation" or "/DeviceN":
                {
                    var count = kind == "/Separation" ? 1 : ((PdfArray)a.Elements[1].Real()!).Elements.Count; var under = Read(a.Elements[2], resources, depth + 1); var tint = Function.Read(a.Elements[3]);
                    return new Space(count, Enumerable.Repeat(1.0, count).ToArray(), v => under.To(tint(v)));
                }
                case "/Pattern": return new Space(0, [], _ => default, a.Elements.Count > 1 ? Read(a.Elements[1], resources, depth + 1) : null, true);
            }
            throw new NotConvertible("colour space " + kind);
        }
    }

    /// <summary>PDF functions 0 (one input), 2 and 3. Others are refused, not guessed.</summary>
    static class Function
    {
        public static Func<double[], double[]> Read(PdfItem? item, int depth = 0)
        {
            item = item.Real(); if (depth > 8) throw new NotConvertible("functions nested too deeply");
            if (item is PdfArray list) { var all = list.Elements.Select(e => Read(e, depth + 1)).ToArray(); return v => all.Select(f => f(v)[0]).ToArray(); }
            if (item is not PdfDictionary d) throw new NotConvertible("an unreadable function");
            var domain = PdfItems.Numbers(d.Elements["/Domain"]);
            switch (d.Elements.GetInteger("/FunctionType"))
            {
                case 2:
                {
                    var a = d.Elements.ContainsKey("/C0") ? PdfItems.Numbers(d.Elements["/C0"]) : [0]; var b = d.Elements.ContainsKey("/C1") ? PdfItems.Numbers(d.Elements["/C1"]) : [1]; var n = PdfItems.Value(d.Elements["/N"]);
                    return v => { var t = Math.Pow(Math.Clamp(v[0], domain[0], domain[1]), n); return a.Zip(b, (p, q) => p + t * (q - p)).ToArray(); };
                }
                case 3:
                {
                    var parts = ((PdfArray)d.Elements["/Functions"].Real()!).Elements.Select(e => Read(e, depth + 1)).ToArray(); var bounds = PdfItems.Numbers(d.Elements["/Bounds"]); var encode = PdfItems.Numbers(d.Elements["/Encode"]);
                    return v =>
                    {
                        var t = Math.Clamp(v[0], domain[0], domain[1]); var k = 0; while (k < bounds.Length && t >= bounds[k]) k++;
                        double lo = k == 0 ? domain[0] : bounds[k - 1], hi = k == bounds.Length ? domain[1] : bounds[k];
                        return parts[k]([hi > lo ? encode[2 * k] + (t - lo) / (hi - lo) * (encode[2 * k + 1] - encode[2 * k]) : encode[2 * k]]);
                    };
                }
                case 0 when domain.Length == 2 && d.Elements.GetInteger("/BitsPerSample") == 8:
                {
                    var size = (int)PdfItems.Numbers(d.Elements["/Size"])[0]; var range = PdfItems.Numbers(d.Elements["/Range"]); var data = PdfItems.Bytes(d); var outs = range.Length / 2;
                    var decode = d.Elements.ContainsKey("/Decode") ? PdfItems.Numbers(d.Elements["/Decode"]) : range; var encode = d.Elements.ContainsKey("/Encode") ? PdfItems.Numbers(d.Elements["/Encode"]) : [0, size - 1];
                    if (size < 1 || data.Length < size * outs) throw new NotConvertible("a function with missing samples");
                    return v =>
                    {
                        var t = (Math.Clamp(v[0], domain[0], domain[1]) - domain[0]) / (domain[1] - domain[0]); var at = Math.Clamp(encode[0] + t * (encode[1] - encode[0]), 0, size - 1); int i = (int)at, j = Math.Min(size - 1, i + 1);
                        return Enumerable.Range(0, outs).Select(k => decode[2 * k] + (data[i * outs + k] * (1 - at + i) + data[j * outs + k] * (at - i)) / 255 * (decode[2 * k + 1] - decode[2 * k])).ToArray();
                    };
                }
            }
            throw new NotConvertible("function type " + d.Elements.GetInteger("/FunctionType"));
        }
    }

    /// <summary>CMYK has no one right answer in RGB, so PDFium is asked: the copy then has the colours the screen showed.</summary>
    static class CmykColours
    {
        static readonly Dictionary<string, Rgb> Known = [];
        public static Rgb ToRgb(double c, double m, double y, double k)
        {
            var ink = string.Join(' ', new[] { c, m, y, k }.Select(v => PdfItems.N(Math.Clamp(v, 0, 1)))) + " k";
            lock (Known) if (Known.TryGetValue(ink, out var had)) return had;
            using var pdf = new PdfFile(TinyPdf.Page("0 0 8 8", ink + " 0 0 8 8 re f")); var p = pdf.RenderWhole(0, 1).Pixels; var at = (4 * 8 + 4) * 4;
            var rgb = Rgb.From(p[at + 2], p[at + 1], p[at]);
            lock (Known) Known[ink] = rgb;
            return rgb;
        }
    }

    /// <summary>A one-page PDF written by hand.</summary>
    public static class TinyPdf
    {
        public static byte[] Page(string mediaBox, string content, string page = "", string resources = "", params string[] objects)
        {
            var body = new StringBuilder("%PDF-1.7\n"); var at = new List<int>(); var n = 0;
            void Add(string o) { at.Add(body.Length); body.Append(++n).Append(" 0 obj\n").Append(o).Append("\nendobj\n"); }
            Add("<</Type/Catalog/Pages 2 0 R>>"); Add("<</Type/Pages/Kids[3 0 R]/Count 1>>");
            Add($"<</Type/Page/Parent 2 0 R/MediaBox[{mediaBox}]/Contents 4 0 R/Resources<<{resources}>>{page}>>");
            Add($"<</Length {content.Length}>>\nstream\n{content}\nendstream");
            foreach (var o in objects) Add(o); // the first of these is object 5
            var xref = body.Length; body.Append($"xref\n0 {n + 1}\n0000000000 65535 f \n");
            foreach (var a in at) body.Append(a.ToString("0000000000")).Append(" 00000 n \n");
            body.Append($"trailer\n<</Size {n + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
            return Encoding.Latin1.GetBytes(body.ToString());
        }
    }

    /// <summary>
    /// Rewrites the colours in drawing instructions for dark paper. Nothing in the document is altered: converted forms, patterns and shadings are new
    /// objects reached from a new resource list, so a page that turns out to be unconvertible is still exactly as it was.
    /// Colours are held back until something is painted, because only then is it known whether they fill an area or draw a line or text.
    /// </summary>
    sealed class Recolour(PdfDocument doc, double paper)
    {
        readonly Dictionary<PdfDictionary, PdfDictionary> _forms = [], _patterns = [], _shadings = [], _images = [];
        readonly Pictures _pictures = new(paper); readonly HashSet<PdfDictionary> _photos = [];
        int _depth; bool _sheetPictures;
        /// <summary>Pictures left as they were on the page last converted.</summary>
        public int Pictures { get; private set; }

        sealed record Ink(Space? Space, double[] Values, string? Pattern = null);
        /// <summary>FillOut and StrokeOut are what has really been written, or null when it came from whoever called this form.</summary>
        record struct State(Ink? Fill, Ink? Stroke, string? FillOut, string? StrokeOut, int TextMode, bool OwnColours);

        static readonly HashSet<string> Same = ["w", "J", "j", "M", "d", "ri", "i", "cm", "BT", "ET", "Tc", "Tw", "Tz", "TL", "Ts", "Td", "TD", "Tm", "T*", "MP", "DP", "BMC", "BDC", "EMC", "BX", "EX", "d0", "d1"];
        static readonly HashSet<string> Path = ["m", "l", "c", "v", "y", "h", "re", "W", "W*"];

        public byte[] Page(byte[] content, PdfDictionary resources)
        {
            Pictures = 0; _depth = 0;
            // A view cut into slivers says nothing about its own background, so slivers follow the whole pictures on the same page.
            _sheetPictures = resources.Elements["/XObject"].Real() is PdfDictionary all && all.Elements.Values.ToList().FindAll(v => v.Real() is PdfDictionary x && x.Elements.GetName("/Subtype") == "/Image" && !OneBit(x) && Paint(x)).Count > 0;
            Follow(content, resources);
            var black = new Ink(Space.Read(new PdfName("/DeviceGray"), null), [0]);
            return Rewrite(content, resources, new State(black, black, null, null, 0, false), true);
        }

        byte[] Rewrite(byte[] content, PdfDictionary resources, State state, bool black)
        {
            if (++_depth > 24) throw new NotConvertible("forms nested too deeply");
            var text = new StringBuilder(content.Length + content.Length / 8); var path = new List<string>(); var stack = new Stack<State>();
            void Line(string s) => text.Append(s).Append('\n');
            if (black) { state.FillOut = PdfItems.Rgb(ColourRule.Map(new Rgb(0, 0, 0), paper), false); state.StrokeOut = PdfItems.Rgb(ColourRule.Map(new Rgb(0, 0, 0), paper), true); Line(state.FillOut); Line(state.StrokeOut); }

            void Fill(ColourUse use) { if (Write(state.Fill, use, false, resources) is { } s && s != state.FillOut) { Line(s); state.FillOut = s; } }
            void Stroke() { if (Write(state.Stroke, ColourUse.Line, true, resources) is { } s && s != state.StrokeOut) { Line(s); state.StrokeOut = s; } }

            List<PdfOp> ops;
            try { ops = ContentReader.Read(content); } catch (InvalidDataException ex) { throw new NotConvertible(ex.Message); }
            foreach (var op in ops)
            {
                if (Path.Contains(op.Name)) { path.Add(op.Raw); continue; }
                switch (op.Name)
                {
                    case "g": state.Fill = Plain("/DeviceGray", op, 1); continue;
                    case "rg": state.Fill = Plain("/DeviceRGB", op, 3); continue;
                    case "k": state.Fill = Plain("/DeviceCMYK", op, 4); continue;
                    case "G": state.Stroke = Plain("/DeviceGray", op, 1); continue;
                    case "RG": state.Stroke = Plain("/DeviceRGB", op, 3); continue;
                    case "K": state.Stroke = Plain("/DeviceCMYK", op, 4); continue;
                    case "cs": { var s = Space.Read(new PdfName(op.Args[0]), resources); state.Fill = new Ink(s, s.Start); continue; }
                    case "CS": { var s = Space.Read(new PdfName(op.Args[0]), resources); state.Stroke = new Ink(s, s.Start); continue; }
                    case "sc" or "scn": state.Fill = Set(state.Fill, op); continue;
                    case "SC" or "SCN": state.Stroke = Set(state.Stroke, op); continue;
                    case "f" or "F" or "f*": Fill(ColourUse.Fill); break;
                    case "S" or "s": Stroke(); break;
                    case "B" or "B*" or "b" or "b*": Fill(ColourUse.Fill); Stroke(); break;
                    case "n": break;
                    default:
                        if (path.Count > 0) { if (Same.Contains(op.Name)) { path.Add(op.Raw); continue; } throw new NotConvertible("'" + op.Name + "' in the middle of a shape"); }
                        break;
                }
                if (path.Count > 0 || op.Name is "f" or "F" or "f*" or "S" or "s" or "B" or "B*" or "b" or "b*" or "n") { foreach (var p in path) Line(p); path.Clear(); Line(op.Raw); continue; }
                switch (op.Name)
                {
                    case "q": stack.Push(state); Line("q"); break;
                    case "Q": if (stack.Count > 0) { state = stack.Pop(); Line("Q"); } break; // one too many is ignored by viewers, and would undo our own q
                    case "Tr": state.TextMode = (int)op.Number(0); Line(op.Raw); break;
                    case "Tf": state.OwnColours = OwnColours(resources, op.Args[0]); Line(op.Raw); break;
                    case "Tj" or "TJ" or "'" or "\"":
                        if (state.OwnColours) throw new NotConvertible("a font with its own colours");
                        if (state.TextMode is 0 or 2 or 4 or 6) Fill(ColourUse.Line);
                        if (state.TextMode is 1 or 2 or 5 or 6) Stroke();
                        Line(op.Raw); break;
                    case "gs": Blend(resources, op.Args[0]); Line(op.Raw); break;
                    case "sh": Line(op.Raw); if (Find(resources, "/Shading", op.Args[0]) == null) throw new NotConvertible("a missing shading"); break;
                    case "BI":
                    {
                        var head = op.Raw[..op.Raw.IndexOf("ID", StringComparison.Ordinal)];
                        if (System.Text.RegularExpressions.Regex.IsMatch(head, @"/(IM|ImageMask)\s+true")) Fill(ColourUse.Line);
                        else if (_sheetPictures) { Line(_pictures.Inline(op.Raw)); break; }
                        else Pictures++;
                        Line(op.Raw); break;
                    }
                    case "Do":
                    {
                        var x = Find(resources, "/XObject", op.Args[0]) ?? throw new NotConvertible("a missing picture or form");
                        if (x.Elements.GetName("/Subtype") == "/Form") { Fill(ColourUse.Line); Stroke(); }
                        else if (x.Elements.GetBoolean("/ImageMask")) Fill(ColourUse.Line);
                        else if (!OneBit(x) && !Paint(x)) Pictures++;
                        Line(op.Raw); break;
                    }
                    default: if (!Same.Contains(op.Name)) throw new NotConvertible("instruction '" + op.Name + "'"); Line(op.Raw); break;
                }
            }
            for (; stack.Count > 0; stack.Pop()) Line("Q");
            _depth--;
            return Encoding.Latin1.GetBytes(text.ToString());
        }

        static Ink Plain(string space, PdfOp op, int count)
        {
            if (op.Args.Count != count) throw new NotConvertible("a colour with the wrong number of parts");
            return new Ink(Space.Read(new PdfName(space), null), Enumerable.Range(0, count).Select(op.Number).ToArray());
        }

        static Ink Set(Ink? now, PdfOp op)
        {
            if (now?.Space == null) throw new NotConvertible("a colour with no colour space");
            var named = op.Args.Count > 0 && op.Args[^1].StartsWith('/'); var values = Enumerable.Range(0, op.Args.Count - (named ? 1 : 0)).Select(op.Number).ToArray();
            if (now.Space.Pattern != named || (!named && values.Length != now.Space.Count)) throw new NotConvertible("a colour that does not match its colour space");
            return new Ink(now.Space, values, named ? op.Args[^1] : null);
        }

        /// <summary>The instruction for a colour, or null when it is the caller's and must be left alone.</summary>
        string? Write(Ink? ink, ColourUse use, bool stroke, PdfDictionary resources)
        {
            if (ink == null) return null;
            if (ink.Pattern == null) return ink.Space!.Pattern ? null : PdfItems.Rgb(ColourRule.Map(ink.Space.To(ink.Values), paper, use), stroke);
            var pattern = Find(resources, "/Pattern", ink.Pattern) ?? throw new NotConvertible("a missing pattern");
            if (pattern.Elements.GetInteger("/PatternType") != 1 || pattern.Elements.GetInteger("/PaintType") != 2) return stroke ? $"/Pattern CS {ink.Pattern} SCN" : $"/Pattern cs {ink.Pattern} scn";
            if (ink.Space!.Under == null) throw new NotConvertible("a pattern with no colour");
            var c = ColourRule.Map(ink.Space.Under.To(ink.Values), paper); var name = stroke ? "CS" : "cs";
            return $"/RbPattern {name} {PdfItems.N(c.R)} {PdfItems.N(c.G)} {PdfItems.N(c.B)} {ink.Pattern} {(stroke ? "SCN" : "scn")}";
        }

        static PdfDictionary? Find(PdfDictionary resources, string kind, string name) => (resources.Elements[kind].Real() as PdfDictionary)?.Elements[name].Real() as PdfDictionary;

        static bool OwnColours(PdfDictionary resources, string name)
        {
            var font = Find(resources, "/Font", name); if (font?.Elements.GetName("/Subtype") != "/Type3") return false;
            return font.Elements["/CharProcs"].Real() is PdfDictionary procs && procs.Elements.Values.Any(g => g.Real() is PdfDictionary d && ContentReader.Read(PdfItems.Bytes(d)).Any(o => o.Name == "d0"));
        }

        static void Blend(PdfDictionary resources, string name)
        {
            var gs = Find(resources, "/ExtGState", name) ?? throw new NotConvertible("a missing graphics state"); var mode = gs.Elements["/BM"].Real();
            var names = mode is PdfArray a ? a.Elements.Select(e => e.Real()?.ToString()) : [mode?.ToString()];
            foreach (var n in names) if (n is not (null or "/Normal" or "/Compatible")) throw new NotConvertible("blend mode " + n);
        }

        static bool OneBit(PdfDictionary image) => image.Elements.GetInteger("/BitsPerComponent") == 1 && image.Elements["/ColorSpace"].Real()?.ToString() is "/DeviceGray" or "/CalGray";

        /// <summary>A copy of a resource list that reaches converted forms, patterns, shadings and one-bit pictures.</summary>
        public PdfDictionary Resources(PdfDictionary from)
        {
            var to = from.Clone();
            Each(to, "/XObject", x => x.Elements.GetName("/Subtype") == "/Form" ? Form(x) : x.Elements.GetBoolean("/ImageMask") ? x : OneBit(x) ? Swap(_images, x, PaintOneBit) : Paint(x) ? _images[x] : x);
            Each(to, "/Pattern", Pattern);
            Each(to, "/Shading", s => Swap(_shadings, s, Shade));
            var spaces = to.Elements["/ColorSpace"].Real() is PdfDictionary had ? had.Clone() : new PdfDictionary(doc);
            spaces.Elements["/RbPattern"] = new PdfArray(doc, new PdfName("/Pattern"), new PdfName("/DeviceRGB")); to.Elements["/ColorSpace"] = spaces;
            return to;
        }

        void Each(PdfDictionary resources, string kind, Func<PdfDictionary, PdfDictionary> change)
        {
            if (resources.Elements[kind].Real() is not PdfDictionary old) return;
            var list = new PdfDictionary(doc);
            foreach (var key in old.Elements.Keys.ToList())
            {
                if (old.Elements[key].Real() is not PdfDictionary d) { list.Elements[key] = old.Elements[key]!; continue; }
                var made = change(d); list.Elements[key] = made.Reference != null ? made.Reference : ReferenceEquals(made, d) ? d.Clone() : made;
            }
            resources.Elements[kind] = list;
        }

        PdfDictionary Swap(Dictionary<PdfDictionary, PdfDictionary> done, PdfDictionary d, Action<PdfDictionary> change)
        {
            if (done.TryGetValue(d, out var had)) return had;
            var copy = PdfItems.Copy(doc, d); change(copy); doc.Internals.AddObject(copy); return done[d] = copy;
        }

        PdfDictionary Form(PdfDictionary f) => Swap(_forms, f, copy =>
        {
            var had = f.Elements["/Resources"].Real() as PdfDictionary ?? throw new NotConvertible("a form that borrows its resources");
            PdfItems.Refill(copy, Rewrite(PdfItems.Bytes(f), had, new State(null, null, null, null, 0, false), false)); copy.Elements["/Resources"] = Resources(had);
        });

        PdfDictionary Pattern(PdfDictionary p) => Swap(_patterns, p, copy =>
        {
            if (p.Elements.GetInteger("/PatternType") == 2)
            {
                var s = p.Elements["/Shading"].Real() as PdfDictionary ?? throw new NotConvertible("a missing shading"); copy.Elements["/Shading"] = Swap(_shadings, s, Shade).Reference!; return;
            }
            if (p.Elements.GetInteger("/PaintType") == 2) return; // drawn in the colour it is given
            var black = new Ink(Space.Read(new PdfName("/DeviceGray"), null), [0]); var had = p.Elements["/Resources"].Real() as PdfDictionary ?? new PdfDictionary(doc);
            PdfItems.Refill(copy, Rewrite(PdfItems.Bytes(p), had, new State(black, black, null, null, 0, false), true)); copy.Elements["/Resources"] = Resources(had);
        });

        void Shade(PdfDictionary s)
        {
            if (s.Elements.GetInteger("/ShadingType") is not (2 or 3)) throw new NotConvertible("shading type " + s.Elements.GetInteger("/ShadingType"));
            var space = Space.Read(s.Elements["/ColorSpace"], null); var f = Function.Read(s.Elements["/Function"]); var domain = s.Elements.ContainsKey("/Domain") ? PdfItems.Numbers(s.Elements["/Domain"]) : [0, 1];
            Rgb At(double t) => ColourRule.Map(space.To(f([t])), paper, ColourUse.Fill);
            var samples = new byte[256 * 3];
            for (var i = 0; i < 256; i++) { var c = At(domain[0] + (domain[1] - domain[0]) * i / 255); samples[i * 3] = (byte)Math.Round(c.R * 255); samples[i * 3 + 1] = (byte)Math.Round(c.G * 255); samples[i * 3 + 2] = (byte)Math.Round(c.B * 255); }
            var table = PdfItems.NewStream(doc, samples);
            table.Elements.SetInteger("/FunctionType", 0); table.Elements.SetInteger("/BitsPerSample", 8); table.Elements["/Size"] = new PdfArray(doc, new PdfInteger(256));
            table.Elements["/Domain"] = new PdfArray(doc, new PdfReal(domain[0]), new PdfReal(domain[1])); table.Elements["/Range"] = new PdfArray(doc, new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1));
            if (s.Elements.ContainsKey("/Background")) { var b = ColourRule.Map(space.To(PdfItems.Numbers(s.Elements["/Background"])), paper, ColourUse.Fill); s.Elements["/Background"] = new PdfArray(doc, new PdfReal(b.R), new PdfReal(b.G), new PdfReal(b.B)); }
            s.Elements["/Function"] = table.Reference!; s.Elements["/ColorSpace"] = new PdfName("/DeviceRGB");
        }

        /// <summary>Print drivers cut one large view into tiles. A tile that touches a picture on white is part of the same view, whatever is on its own edge.</summary>
        void Follow(byte[] content, PdfDictionary resources)
        {
            var at = System.Windows.Media.Matrix.Identity; var stack = new Stack<System.Windows.Media.Matrix>(); var placed = new List<(PdfDictionary Image, System.Windows.Rect Box)>();
            List<PdfOp> ops; try { ops = ContentReader.Read(content); } catch (InvalidDataException ex) { throw new NotConvertible(ex.Message); }
            foreach (var op in ops)
                if (op.Name == "q") stack.Push(at);
                else if (op.Name == "Q") { if (stack.Count > 0) at = stack.Pop(); }
                else if (op.Name == "cm" && op.Args.Count == 6) at = System.Windows.Media.Matrix.Multiply(new(op.Number(0), op.Number(1), op.Number(2), op.Number(3), op.Number(4), op.Number(5)), at);
                else if (op.Name == "Do" && Find(resources, "/XObject", op.Args[0]) is { } x && x.Elements.GetName("/Subtype") == "/Image") { var box = System.Windows.Rect.Transform(new(0, 0, 1, 1), at); box.Inflate(0.5, 0.5); placed.Add((x, box)); }
            for (var more = true; more;)
            {
                more = false;
                foreach (var (image, box) in placed) if (_photos.Contains(image) && placed.Any(p => _images.ContainsKey(p.Image) && p.Box.IntersectsWith(box)) && Paint(image, true)) more = true;
            }
        }

        /// <summary>Makes the dark version of a picture that stands on white. False for a photograph, or a kind that is not read.</summary>
        bool Paint(PdfDictionary image, bool certain = false)
        {
            if (_images.ContainsKey(image)) return true;
            if (_photos.Contains(image) && !certain) return false;
            if (image.Elements.GetBoolean("/ImageMask") || Redline.Pdf.Pictures.Read(image, out var w, out var h) is not { } rgb || (!certain && !Redline.Pdf.Pictures.OnWhite(rgb, w, h))) { _photos.Add(image); return false; }
            _photos.Remove(image);
            _pictures.Map(rgb);
            Swap(_images, image, copy => { PdfItems.Refill(copy, rgb); copy.Elements.SetName("/ColorSpace", "/DeviceRGB"); copy.Elements["/BitsPerComponent"] = new PdfInteger(8); copy.Elements.Remove("/Decode"); });
            return true;
        }

        /// <summary>Black and white linework saved as a picture: its two colours become a table of two.</summary>
        void PaintOneBit(PdfDictionary image)
        {
            byte dark = (byte)Math.Round(paper * 255);
            image.Elements["/ColorSpace"] = new PdfArray(doc, new PdfName("/Indexed"), new PdfName("/DeviceRGB"), new PdfInteger(1), new PdfString("\u00FF\u00FF\u00FF" + new string((char)dark, 3), PdfStringEncoding.RawEncoding));
        }
    }
}
