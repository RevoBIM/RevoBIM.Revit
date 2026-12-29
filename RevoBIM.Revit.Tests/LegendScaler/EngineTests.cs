using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.LegendScaler;

namespace RevoBIM.Tests
{
    /// <summary>
    /// Legend Scaler's reader and scaler, the very files that ship, run on the small Revit in FakeRevit.cs. The cases are the
    /// engine ones of the pyRevit version's bench_logic.py.
    /// </summary>
    internal static class EngineTests
    {
        public static void Run()
        {
            LayoutHolds();
            ImageSizedOnPaper();
            CadBlocks();
            CadLeftWhole();
            RedrawFamilies();
            ScaleName();
            ThereAndBack();
            Report();
            NestedSymbols();
            CalculationPoints();
            FireAlarmLegend();
            SwapKeepsTheMiddle();
            NoInsertionPoint();
            ReadDirectly();
            OverlapsAreMeasured();
            RegionCarriesEverything();
            PinsAndGroups();
            RegionInAGroup();
            NoteWithLeader();
            Oddities();
            Refusals();
            Worksharing();
            Template();
            Dimensions();
            Tags();
            OtherViews();
            Screen();
        }

        private static double F(double mm) { return mm / 304.8; }
        private static XYZ At(double x, double y) { return new XYZ(F(x), F(y), 0); }
        private static Line Between(double x0, double y0, double x1, double y1) { return new Line(At(x0, y0), At(x1, y1)); }

        /// <summary>A legend at 1:100 with one of everything in it.</summary>
        private sealed class Scene
        {
            public readonly Document Doc = new Document();
            public readonly View View;
            public readonly UIDocument Ui;
            public readonly LsLog Log = new LsLog(false);
            public readonly List<TextNote> Texts = new List<TextNote>();
            public readonly List<LegendComponent> Comps = new List<LegendComponent>();
            public readonly List<CurveElement> Lines = new List<CurveElement>();
            public readonly LegendComponent Mark, Wall, HiddenOne;
            public readonly CurveElement Round, Over;
            public readonly FilledRegion First;
            public readonly AnnotationSymbol Symbol;
            public readonly FamilyInstance Item;
            public readonly DetailLineItem Span;
            public readonly ImageInstance Image;
            public readonly TextNote Pointer, InnerText;
            public readonly CurveElement InnerLine;
            public readonly Group Group;
            public readonly ViewSheet[] Sheets;
            public readonly Viewport[] Ports;

            public Scene(int scale = 100, bool group = true)
            {
                View = new View(Doc, ViewType.Legend, scale, "WIP_Pipework Legend");
                for (int n = 0; n < 5; n++)
                {
                    double y = -900.0 * n;
                    Comps.Add(new LegendComponent(Doc, View, At(0, y - 200), F(500), F(400)));
                    Texts.Add(new TextNote(Doc, View, At(1000, y + 125), F(40), F(2.5)));
                }
                Mark = new LegendComponent(Doc, View, At(0, -4700), F(300), F(300)) { Mark = F(4) };
                Wall = new LegendComponent(Doc, View, At(0, -5600), F(600), F(100));
                Wall.Put(BuiltInParameter.LEGEND_COMPONENT_LENGTH, F(600));
                Lines.Add(Draw(Between(-200, 400, 6000, 400)));
                Lines.Add(Draw(Between(-200, -6000, 6000, -6000)));
                Lines.Add(Draw(Between(-200, 400, -200, -6000)));
                Lines.Add(Draw(Between(6000, 400, 6000, -6000)));
                Round = Draw(new Circle(At(5000, -3000), F(150)));
                var loop = new CurveLoop();
                foreach (Line edge in new[] { Between(3000, -200, 3500, -200), Between(3500, -200, 3500, 200), Between(3500, 200, 3000, 200), Between(3000, 200, 3000, -200) }) loop.Append(edge);
                First = new FilledRegion(Doc, View, new[] { loop }, ElementId.InvalidElementId);
                First.Edges[0][1].LineStyle = Doc.Styles[1];
                First.get_Parameter(BuiltInParameter.Comments).Set("LTHW");
                View.Overrides[First.Id.Value] = new OverrideGraphicSettings { Tag = "half" };
                Over = Draw(Between(3000, 0, 3500, 0));
                Symbol = new AnnotationSymbol(Doc, View, At(4000, -900), F(6), F(4));
                Item = new FamilyInstance(Doc, View, At(4000, -1800), F(250), F(250));
                Span = new DetailLineItem(Doc, View, At(4000, -2700), At(4700, -2700));
                Image = new ImageInstance(Doc, View, At(5000, -4500), F(800), F(400));
                Pointer = new TextNote(Doc, View, At(2500, -4300), F(30), F(2.5));
                Pointer.Leaders.Add(new Leader { End = At(500, -3600), Elbow = At(2300, -4300) });
                HiddenOne = new LegendComponent(Doc, View, At(4000, -5400), F(200), F(200)) { Hidden = true };
                Texts[2].Pinned = true;
                if (group)
                {
                    InnerText = new TextNote(Doc, View, At(2500, -5200), F(20), F(2.5));
                    InnerLine = Draw(Between(2500, -5500, 3300, -5500));
                    Group = new Group(Doc, View, new Element[] { InnerText, InnerLine });
                    Group.GroupType.Name = "Key note";
                }
                Sheets = new[] { new ViewSheet(Doc, "M-5701"), new ViewSheet(Doc, "M-5702") };
                Ports = new[]
                {
                    new Viewport(Doc, Sheets[0], View, new XYZ(1.0, 0.5, 0), ViewportRotation.None), new Viewport(Doc, Sheets[1], View, new XYZ(0.4, 0.9, 0), ViewportRotation.Clockwise),
                };
                Ports[1].Pinned = true;
                Ui = new UIDocument(Doc, View);
            }

            public CurveElement Draw(Curve curve) { return new DetailCurve(Doc, View, curve, Doc.Styles[0]); }
            public FilledRegion Region { get { return Doc.Elements.Values.OfType<FilledRegion>().Single(); } }
            public string Notes(LsReport report) { return string.Join(" / ", report.Notes) + " " + report.Message; }

            public LsReport Go(int scale, bool resize = true, bool free = false, bool redraw = false, bool explode = true, string name = null)
            {
                return new LsScaler(Ui, View, new LsOptions { NewScale = scale, Resize = resize, FreeTemplate = free, Redraw = redraw, Explode = explode, Name = name }, Log).Run();
            }

            /// <summary>Every point that has to hold still, in feet on paper from the first note.</summary>
            public Dictionary<string, double[]> Paper()
            {
                var paper = new Dictionary<string, double[]>();
                XYZ from = Texts[0].Coord;
                double s = View.Live;
                Action<string, double, double> put = (name, x, y) => paper[name] = new[] { (x - from.X) / s, (y - from.Y) / s };
                Action<string, Element> middle = (name, e) => { double[] b = e.Box(); put(name, (b[0] + b[2]) / 2, (b[1] + b[3]) / 2); };
                Action<string, Element> corners = (name, e) =>
                {
                    double[] b = e.Box();
                    put(name + " low", b[0], b[1]);
                    put(name + " high", b[2], b[3]);
                };
                List<TextNote> notes = Texts.Concat(new[] { Pointer }).ToList();
                for (int n = 0; n < notes.Count; n++)
                {
                    put("text " + n, notes[n].Coord.X, notes[n].Coord.Y);
                    paper["width " + n] = new[] { notes[n].Width, 0 };
                }
                put("elbow", Pointer.Leaders[0].Elbow.X, Pointer.Leaders[0].Elbow.Y);
                for (int n = 0; n < Comps.Count; n++) middle("family " + n, Comps[n]);
                middle("wall", Wall);
                middle("hidden", HiddenOne);
                if (Doc.GetElement(Item.Id) != null) middle("item", Item);
                put("marked", Mark.X + Mark.Wide, Mark.Y + Mark.High / 2);
                put("symbol", Symbol.At.X, Symbol.At.Y);
                for (int n = 0; n < Lines.Count; n++) corners("line " + n, Lines[n]);
                corners("circle", Round);
                corners("over", Over);
                corners("image", Image);
                corners("region", Region);
                put("span a", Span.Along.A.X, Span.Along.A.Y);
                put("span b", Span.Along.B.X, Span.Along.B.Y);
                paper["wall length"] = new[] { (Wall.Box()[2] - Wall.Box()[0]) / s, 0 };
                if (Group == null) return paper;
                put("in group", InnerText.Coord.X, InnerText.Coord.Y);
                corners("grouped line", InnerLine);
                return paper;
            }

            /// <summary>Where each row of text shows on each sheet.</summary>
            public List<LsPoint> OnSheets()
            {
                BoundingBoxUV o = View.Outline;
                var middle = new LsPoint((o.Min.U + o.Max.U) / 2, (o.Min.V + o.Max.V) / 2);
                return Ports.SelectMany(p => Texts.Select(t => LsSheet.OnSheet(new LsPoint(p.At.X, p.At.Y), middle, View.Live, new LsPoint(t.Coord.X, t.Coord.Y),
                                                                             p.Rotation == ViewportRotation.Clockwise ? LsTurn.Clockwise : LsTurn.None))).ToList();
            }
        }

        private static bool Near(double a, double b, double by = 1e-6) { return Math.Abs(a - b) <= by; }

        /// <summary>What is not where it was on paper.</summary>
        private static string Moved(Dictionary<string, double[]> before, Dictionary<string, double[]> after)
        {
            return string.Join(", ", before.Where(b => !after.ContainsKey(b.Key) || !Near(b.Value[0], after[b.Key][0]) || !Near(b.Value[1], after[b.Key][1])).Select(b => b.Key));
        }

        private static void Holds(string what, Scene scene, Dictionary<string, double[]> before) { Check.Same(what, "", Moved(before, scene.Paper())); }

        // ---------------------------------------------------------- the layout

        private static void LayoutHolds()
        {
            foreach (int scale in new[] { 50, 200, 75, 20 })
            {
                var scene = new Scene();
                Dictionary<string, double[]> before = scene.Paper();
                List<LsPoint> sheets = scene.OnSheets(), after;
                LsReport report = scene.Go(scale);
                Check.That("1:" + scale + " runs: " + report.Message, report.Ok && scene.View.Scale == scale);
                Holds("1:" + scale + " holds the paper layout", scene, before);
                after = scene.OnSheets();
                Check.That("1:" + scale + " rows hold still on both sheets", sheets.Zip(after, (a, b) => Near(a.X, b.X) && Near(a.Y, b.Y)).All(ok => ok));
                Check.Near("families keep their real size", F(500), scene.Comps[0].Box()[2] - scene.Comps[0].Box()[0]);
                Check.Near("the arrow is still on the edge of its family", scene.Comps[4].Box()[2], scene.Pointer.Leaders[0].End.X);
            }
        }

        private static void ImageSizedOnPaper()
        {
            var scene = new Scene();
            scene.Image.OnPaper = true;
            scene.Image.Held = F(80);
            scene.Image.Height = F(40);
            scene.First.Edges[0][1].LineStyle = scene.Doc.Styles[0];
            Dictionary<string, double[]> before = scene.Paper();
            scene.Go(50);
            Holds("an image Revit sizes by itself is not sized twice", scene, before);
        }

        private static void ThereAndBack()
        {
            var scene = new Scene();
            Dictionary<string, double[]> before = scene.Paper();
            scene.Go(50);
            scene.Go(100);
            Holds("there and back changes nothing", scene, before);
        }

        private static void Report()
        {
            var scene = new Scene();
            LsReport report = scene.Go(50);
            Check.Same("every element counted once", 27, report.Placed);
            Check.Same("sheets counted", 2, report.Sheets);
            Check.Same("nothing to say when nothing went wrong", 0, report.Notes.Count);
            Check.Same("one undo step", 1, scene.Doc.Undo);
            Check.That("no errors swallowed: " + scene.Log.Text(), !scene.Log.Text().Contains("  ! "));
            report = new Scene().Go(1);
            Check.That("families that swamp the page are told: " + string.Join(" / ", report.Notes),
                       report.Notes.Any(n => n.Contains("families print up to 100 times larger")) && report.Grown.Count > 0);
        }

        // ---------------------------------------------------------- CAD and redrawing

        private static List<ImportInstance> Cads(Scene scene)
        {
            var shared = new Element(scene.Doc);
            shared.Put(BuiltInParameter.IMPORT_SCALE, 1.0);
            return Enumerable.Range(0, 5).Select(n => new ImportInstance(scene.Doc, scene.View, At(4600, -300 - 900 * n), F(400), n < 2 ? shared : null, n == 4)).ToList();
        }

        private static void CadBlocks()
        {
            var named = new Scene();
            for (int n = 0; n < 2; n++) new ImportInstance(named.Doc, named.View, At(4600, -300 - 900 * n), F(400)).Put(BuiltInParameter.IMPORT_SYMBOL_NAME, "Gate Valve");
            named.Go(50);
            Check.Same("blocks are named", "Key note, SCH_IMPORT_Gate Valve, SCH_IMPORT_Gate Valve (2)",
                       string.Join(", ", named.Doc.Elements.Values.OfType<GroupType>().Select(t => t.Name).OrderBy(t => t, StringComparer.Ordinal)));

            foreach (int scale in new[] { 1, 50, 200 })
                foreach (bool explode in new[] { true, false })
                {
                    var scene = new Scene();
                    List<ImportInstance> cads = Cads(scene);
                    XYZ from = scene.Texts[0].Coord;
                    List<double[]> was = cads.Select(c => c.Box()).Select(b => new[] { (b[0] - from.X) / 100, (b[1] - from.Y) / 100, (b[2] - from.X) / 100, (b[3] - from.Y) / 100 }).ToList();
                    Dictionary<string, double[]> before = scene.Paper();
                    LsReport report = scene.Go(scale, explode: explode);
                    string what = "CAD at 1:" + scale + (explode ? ", exploded" : ", left whole");
                    Check.That(what + " runs: " + report.Message, report.Ok);
                    Holds(what + ": the rest still holds", scene, before);
                    from = scene.Texts[0].Coord;
                    List<double[]> now = cads.Where(c => scene.Doc.GetElement(c.Id) != null).Select(c => c.Box()).ToList();
                    int left = now.Count;
                    now.AddRange(scene.Doc.Elements.Values.OfType<Group>().Where(g => g.Members.Count > 4).Select(g => Element.Around(g.Members.Select(m => scene.Doc.GetElement(m).Box()))));
                    int right = now.Count(b => was.Any(w => Near(w[0], (b[0] - from.X) / scale) && Near(w[1], (b[1] - from.Y) / scale) && Near(w[2], (b[2] - from.X) / scale) && Near(w[3], (b[3] - from.Y) / scale)));
                    string words = string.Join(" / ", report.Notes);
                    if (!explode)
                    {
                        Check.That(what + ": three can be scaled, " + right + " were; " + words, left == 5 && right == 3 && words.Contains("2 CAD imports would not"));
                        continue;
                    }
                    Check.That(what + ": every block is a group", left == 0 && now.Count == 5);
                    Check.Same(what + ": each prints where and as big as it did", 5, right);
                    Check.That(what + ": and that is said: " + words, words.Contains("5 CAD blocks exploded"));
                    OverrideGraphicSettings look = scene.View.Overrides.Values.FirstOrDefault(o => o.Colour != null);
                    Check.That(what + ": in their layer's look", look != null && look.Weight == 3 && look.Colour.Red == 200);
                }
        }

        private static void CadLeftWhole()
        {
            var scene = new Scene();
            var cad = new ImportInstance(scene.Doc, scene.View, At(4600, -300), F(400), null, true);
            cad.get_Parameter(BuiltInParameter.IMPORT_INSTANCE_SCALE).Deaf = true;
            LsReport report = scene.Go(50, explode: false);
            Check.That("a scale that takes and does nothing is not believed: " + scene.Notes(report), report.Notes.Any(n => n.Contains("1 CAD import would not")));

            scene = new Scene();
            var type = new Element(scene.Doc);
            type.Put(BuiltInParameter.IMPORT_SCALE, 1.0);
            var other = new View(scene.Doc, ViewType.Legend, 100, "Other");
            var there = new ImportInstance(scene.Doc, other, new XYZ(0, 0, 0), 1.0, type);
            new ImportInstance(scene.Doc, scene.View, At(4600, -300), F(400), type);
            scene.Go(50, explode: false);
            Check.Near("a copy in another view keeps its size", 1.0, there.Box()[2] - there.Box()[0]);
        }

        private static void RedrawFamilies()
        {
            var scene = new Scene();
            scene.Item.Shape = new GeometryElement(new[] { Between(4000, -1800, 4250, -1800), Between(4250, -1800, 4250, -1550) });
            Dictionary<string, double[]> before = scene.Paper();
            LsSnapshot shot = LsReader.Snapshot(scene.Ui, scene.Log);
            Check.Same("only a flat family is offered", scene.Item.Id.Value.ToString(), string.Join(",", shot.Items.Where(i => i.Flat).Select(i => i.Key)));
            LsReport report = scene.Go(25, redraw: true);
            Check.That("the family is lines now: " + report.Message, report.Ok && scene.Doc.GetElement(scene.Item.Id) == null);
            before.Remove("item");
            Holds("and nothing else moved", scene, before);

            scene = new Scene();
            scene.Item.Shape = new GeometryElement(new GeometryObject[] { Between(4000, -1800, 4250, -1800), new Solid { Volume = 1.0 } });
            Check.That("a solid is not flat", !LsReader.Snapshot(scene.Ui, scene.Log).Items.Any(i => i.Flat));
        }

        // ---------------------------------------------------------- the scale's name

        private static void ScaleName()
        {
            var scene = new Scene();
            LsReport report = scene.Go(1, name: "N.T.S.");
            Check.That("named: " + report.Message, report.Ok && LsReader.ScaleName(scene.View) == "N.T.S." && scene.View.Scale == 1);
            long group = scene.Doc.Elements.Values.OfType<Group>().First().Id.Value;
            report = scene.Go(1, name: "Varies");
            Check.That("a new name alone leaves the view be", report.Ok && scene.Doc.Elements.ContainsKey(group) && LsReader.ScaleName(scene.View) == "Varies");
            scene.Go(50, name: "");
            Check.Same("and can be taken off", "", LsReader.ScaleName(scene.View));
            scene.View.get_Parameter(BuiltInParameter.VIEW_SCALE_CUSTOMNAME).Deaf = true;
            Check.That("a name Revit drops is reported", scene.Go(20, name: "N.T.S.").Notes.Any(n => n.Contains("did not keep the scale name")));
        }

        // ---------------------------------------------------------- symbols inside families

        /// <summary>Each symbol from its row's text, on paper.</summary>
        private static List<double[]> Spots(Scene scene, List<XYZ> symbols, List<TextNote> rows)
        {
            return symbols.Zip(rows, (d, r) => new[] { (d.X - r.Coord.X) / scene.View.Live, (d.Y - r.Coord.Y) / scene.View.Live }).ToList();
        }

        private static bool InLine(List<double[]> before, List<double[]> after)
        {
            return before.Zip(after, (b, a) => Near(b[0], a[0], 1e-5) && Near(b[1], a[1], 1e-5)).All(ok => ok);
        }

        private static void NestedSymbols()
        {
            foreach (int[] run in new[] { new[] { 100, 1 }, new[] { 100, 50 }, new[] { 1, 100 }, new[] { 50, 200 } })
            {
                var scene = new Scene(run[0], false);
                var made = new[] { new double[] { 100, 50, 50 }, new double[] { 300, 0, 700 }, new double[] { 600, 300, -900 }, new double[] { 450, -500, 200 } };
                List<LegendComponent> devices = made.Select((m, n) => new LegendComponent(scene.Doc, scene.View, At(-3000 - 40 * n, -900 * n), F(m[0]), F(m[0])) { Off = new[] { F(m[1]), F(m[2]) }, Paper = F(4) }).ToList();
                List<TextNote> row = devices.Select(d => scene.Texts[0]).ToList();
                List<double[]> before = Spots(scene, devices.Select(d => d.Symbol).ToList(), row);
                LsReport report = scene.Go(run[1]);
                Check.That("1:" + run[0] + " to 1:" + run[1] + ": each symbol stays by its text " + report.Message,
                           report.Ok && InLine(before, Spots(scene, devices.Select(d => d.Symbol).ToList(), row)));
            }
        }

        private static Device Row(Scene scene, FamilySymbol type, double y, List<TextNote> rows, bool swaps)
        {
            var text = new TextNote(scene.Doc, scene.View, At(1000, y), F(40), F(2.5));
            rows.Add(text);
            double[] b = text.Box();
            return new Device(scene.Doc, scene.View, new XYZ(F(-3000), (b[1] + b[3]) / 2, 0), type, swaps);
        }

        /// <summary>However the insertion point is come by, the symbols stay in line.</summary>
        private static void CalculationPoints()
        {
            foreach (string way in new[] { "type swap", "geometry", "text rows" })
                foreach (int[] run in new[] { new[] { 100, 1 }, new[] { 100, 50 }, new[] { 1, 100 } })
                    foreach (bool told in new[] { false, true })
                    {
                        var scene = new Scene(run[0], false);
                        // the dots: smaller than their symbol, bigger, and much the same
                        var types = new List<FamilySymbol>
                        {
                            new FamilySymbol(scene.Doc, F(100), F(5), null, 0, told), new FamilySymbol(scene.Doc, F(200), F(4), new[] { 0, F(-1000) }, F(9), told),
                            new FamilySymbol(scene.Doc, F(90), F(6), null, 0, told), new FamilySymbol(scene.Doc, F(80), F(6), new[] { F(700), F(1300) }, F(3), told),
                            new FamilySymbol(scene.Doc, F(120), F(5), new[] { F(-600), 0 }, F(5), told),
                        };
                        if (way != "type swap") types = new List<FamilySymbol> { types[0], types[2], new FamilySymbol(scene.Doc, F(120), F(5), new[] { 0, F(-900) }, F(5), told) };
                        var rows = new List<TextNote>();
                        List<Device> devices = types.Concat(types).Select((t, n) => Row(scene, t, -8000.0 - 450 * n, rows, way == "type swap")).ToList();
                        foreach (Device d in devices) d.Placement = way == "geometry" ? new[] { 0.0, 0.0 } : new[] { 77.0, 5.0 };   // true, or nothing to do with the view
                        devices[1].Pinned = true;
                        Func<List<double[]>> spots = () => Spots(scene, devices.Select(d => new XYZ(d.X, d.Y, 0)).ToList(), rows);
                        List<double[]> before = spots();
                        LsReport report = scene.Go(run[1]);
                        string what = way + ", 1:" + run[0] + " to 1:" + run[1] + ", told " + told;
                        Check.That(what + ": symbols stay in line " + report.Message, report.Ok && InLine(before, spots()));
                        Check.That(what + ": that way was used", way == "text rows" || scene.Log.Text().Contains("(" + way + ")"));
                        Check.That(what + ": each has its own family again and its pin", devices[1].Pinned && (way != "type swap" ||
                                   devices.All(d => d.get_Parameter(BuiltInParameter.LEGEND_COMPONENT).AsElementId().Equals(d.Own.Id))));
                    }
        }

        /// <summary>
        /// The legend that was sent in: every family has a calculation point, drawn bigger than its symbol. On the detectors it
        /// sits on the insertion point; on the rest it is 8 to 170 mm away.
        /// </summary>
        private static void FireAlarmLegend()
        {
            foreach (int scale in new[] { 5, 1, 50, 200 })
            {
                var scene = new Scene(100, false);
                List<FamilySymbol> types = Enumerable.Range(0, 6).Select(n => new FamilySymbol(scene.Doc, F(127), F(5), new[] { 0.0, 0.0 }, F(7.5), true)).ToList();
                types.AddRange(new[] { new[] { 125, 8 }, new[] { 250, 18 }, new[] { 188, 37 }, new[] { 400, 168 }, new[] { 415, 110 } }
                    .Select(t => new FamilySymbol(scene.Doc, F(t[0]), F(4), new[] { 0, F(t[1]) }, F(7), true)));
                var rows = new List<TextNote>();
                List<Device> devices = types.Select((t, n) => Row(scene, t, -8000.0 - 450 * n, rows, true)).ToList();
                Func<List<double[]>> spots = () => Spots(scene, devices.Select(d => new XYZ(d.X, d.Y, 0)).ToList(), rows);
                List<double[]> before = spots();
                LsReport report = scene.Go(scale);
                Check.That("fire alarm at 1:" + scale + ": every symbol in its row " + report.Message, report.Ok && InLine(before, spots()));
                Check.That("fire alarm at 1:" + scale + ": the votes are in the log", scene.Log.Text().Contains("stand-in"));
            }
        }

        /// <summary>
        /// The fire alarm legend as Revit 2024 really measured it: swapping a type keeps the middle of the box, so every family
        /// seems to have its insertion point on its calculation dot. The geometry's placement is what tells them apart.
        /// </summary>
        private static void SwapKeepsTheMiddle()
        {
            foreach (int[] run in new[] { new[] { 100, 5 }, new[] { 100, 2 }, new[] { 5, 100 }, new[] { 50, 200 } })
                foreach (string unplaced in new[] { "none", "one", "one, and a swap that disagrees", "all" })
                {
                    var scene = new Scene(run[0], false);
                    List<FamilySymbol> types = Enumerable.Range(0, 13).Select(n => new FamilySymbol(scene.Doc, F(127), F(5), new[] { 0.0, 0.0 }, F(7.5), true)).ToList();
                    types.AddRange(new[] { new[] { 125, 8 }, new[] { 253, 18 }, new[] { 188, 37 }, new[] { 188, 37 }, new[] { 637, 168 }, new[] { 637, 168 }, new[] { 415, 110 } }
                        .Select(t => new FamilySymbol(scene.Doc, F(t[0]), F(4), new[] { 0, F(t[1]) }, F(7), true)));
                    var rows = new List<TextNote>();
                    List<Device> devices = types.Select((t, n) => Row(scene, t, -8000.0 - 450 * n, rows, true)).ToList();
                    foreach (Device d in devices)
                    {
                        d.Lean = F(1.9);
                        d.KeepMiddle();
                        d.Placement = new[] { 0.0, 0.0 };
                    }
                    if (unplaced.StartsWith("one")) devices[7].Placement = null;   // a detector whose placement cannot be read
                    if (unplaced.EndsWith("disagrees")) devices.Last().KeepMiddle(false);
                    if (unplaced == "all") foreach (Device d in devices) d.Placement = null;
                    Func<List<double[]>> spots = () => Spots(scene, devices.Select(d => d.Symbol).ToList(), rows).Where((s, n) => unplaced == "none" || n != 7).ToList();
                    List<double[]> before = spots();
                    LsReport report = scene.Go(run[1]);
                    string what = "a swap that keeps the middle, 1:" + run[0] + " to 1:" + run[1] + ", unplaced " + unplaced;
                    Check.That(what + ": every symbol in its row " + report.Message, report.Ok && (unplaced == "all" || InLine(before, spots())));   // with nothing to go by, it can only say so
                    Check.Same(what + ": and what could not be found is told", unplaced != "none", report.Notes.Any(n => n.Contains("insertion point")));
                }
        }

        /// <summary>A placement that has nothing to do with the view is not believed, and the user is told to look.</summary>
        private static void NoInsertionPoint()
        {
            var scene = new Scene(100, false);
            var rows = new List<TextNote>();
            Device lone = Row(scene, new FamilySymbol(scene.Doc, F(400), F(4), new[] { 0, F(168) }, F(7), true), -8000, rows, true);
            lone.KeepMiddle();
            lone.Placement = new[] { 77.0, 5.0 };
            LsReport report = scene.Go(5);
            Check.That("a far placement is not used: " + scene.Notes(report), report.Ok && scene.Log.Text().Contains("not used") && report.Notes.Any(n => n.StartsWith("The insertion point of 1 family")));
        }

        /// <summary>
        /// A legend of nothing but families whose insertion point can be read is not measured at the probe scales. One doubtful
        /// family and all of them are. Either way every symbol stays in its row, exactly where the long way puts it.
        /// </summary>
        private static void ReadDirectly()
        {
            foreach (int[] run in new[] { new[] { 100, 5 }, new[] { 5, 100 }, new[] { 50, 200 } })
            {
                List<double[]> direct = null;
                foreach (string doubt in new[] { "", "far", "none", "undotted", "all real size", "off at one scale" })
                {
                    var scene = new Scene(run[0], false);
                    foreach (Element e in scene.Doc.Elements.Values.Where(e => e is LegendComponent || e == scene.Item).ToList()) scene.Doc.Delete(e.Id);
                    var rows = new List<TextNote>();
                    List<Device> devices = new[] { 0, 8, 37, 110, 168 }.Select((dot, n) => Row(scene, new FamilySymbol(scene.Doc, F(127 + 100 * n), F(5), new[] { 0, F(dot) }, F(7), true), -8000.0 - 450 * n, rows, true)).ToList();
                    if (doubt != "") devices.Add(Row(scene, new FamilySymbol(scene.Doc, F(120), doubt == "all real size" ? 0 : F(5), doubt == "undotted" ? null : new[] { 0.0, 0.0 }, doubt == "all real size" ? 0 : F(7), true), -11000, rows, true));
                    foreach (Device d in devices)
                    {
                        d.Lean = d.Own.Paper > 0 ? F(1.9) : 0;
                        d.KeepMiddle();
                        d.Placement = new[] { 0.0, 0.0 };
                    }
                    if (doubt == "far") devices.Last().Placement = new[] { 77.0, 5.0 };
                    if (doubt == "none") devices.Last().Placement = null;
                    if (doubt == "off at one scale") devices.Last().Placement = new[] { F(300), 0 };   // outside the box at 1:5 and 1:50, inside at 1:100 and 1:200
                    Func<List<double[]>> spots = () => Spots(scene, devices.Take(5).Select(d => d.Symbol).ToList(), rows);
                    List<double[]> before = spots();
                    LsReport report = scene.Go(run[1]);
                    string what = "1:" + run[0] + " to 1:" + run[1] + ", " + (doubt == "" ? "no doubt" : "one doubtful: " + doubt), told = scene.Log.Text();
                    Check.That(what + ": every symbol in its row " + report.Message, report.Ok && scene.View.Scale == run[1] && InLine(before, spots()));
                    Check.Same(what + ": probed only when in doubt", doubt != "", told.Contains("1:12000"));
                    Check.Same(what + ": read directly only when not", doubt == "", told.Contains("read directly"));
                    Check.That(what + ": right the first time", !told.Contains("second pass"));
                    Check.That(what + ": the time each part took is told", told.Contains("ms: prepare "));
                    if (doubt == "") direct = spots();
                    else Check.That(what + ": the same place either way", InLine(direct, spots()));
                }
            }
        }

        /// <summary>Whether a family touches its neighbour is judged by the size it really has now: this one's symbol has shrunk away from the text.</summary>
        private static void OverlapsAreMeasured()
        {
            var scene = new Scene(100, false);
            foreach (Element e in scene.Doc.Elements.Values.Where(e => e is LegendComponent || e == scene.Item).ToList()) scene.Doc.Delete(e.Id);
            var small = new LegendComponent(scene.Doc, scene.View, At(-3000, -8000), F(100), F(100)) { Off = new[] { F(50), F(50) }, Paper = F(4) };
            new TextNote(scene.Doc, scene.View, At(-1450, -7825), F(40), F(2.5));
            LsReport report = scene.Go(5);
            Check.That("a family that has shrunk clear of its text is not said to touch it", report.Ok && !report.Overlaps.Contains(small.Id.Value));
        }

        // ---------------------------------------------------------- what a region, a pin and a group keep

        private static void RegionCarriesEverything()
        {
            foreach (bool blind in new[] { false, true })
            {
                var scene = new Scene();
                long was = scene.First.Id.Value;
                DetailElementOrderUtils.Blind = blind;
                LsReport report = scene.Go(50);
                DetailElementOrderUtils.Blind = false;
                FilledRegion now = scene.Region;
                List<long> order = scene.Doc.Order;
                Check.That("it is behind the line across it: " + report.Message, order.IndexOf(now.Id.Value) < order.IndexOf(scene.Over.Id.Value));
                if (blind) continue;
                Check.That("drawn again, once", now.Id.Value != was && !scene.Doc.Elements.ContainsKey(was));
                Check.Same("comments kept", "LTHW", now.get_Parameter(BuiltInParameter.Comments).AsString());
                Check.Same("overrides kept", "half", scene.View.GetElementOverrides(now.Id).Tag);
                Check.That("each edge keeps its line style", now.Edges[0].Select(e => e.LineStyle == scene.Doc.Styles[1]).SequenceEqual(new[] { false, true, false, false }));
                Check.That("and in front of the frame", order.IndexOf(now.Id.Value) > order.IndexOf(scene.Lines[0].Id.Value));
            }
            var mask = new Scene();
            mask.First.IsMasking = true;
            mask.First.Hidden = true;
            mask.Go(50);
            Check.That("a hidden masking region is still both", mask.Region.IsMasking && mask.Region.Hidden);
        }

        private static void PinsAndGroups()
        {
            var scene = new Scene();
            scene.Go(50);
            Check.That("a pinned note is pinned again", scene.Texts[2].Pinned);
            Check.That("a pinned viewport is pinned again", scene.Ports[1].Pinned);
            List<Group> groups = scene.Doc.Elements.Values.OfType<Group>().ToList();
            Check.That("the group is a group again under its own name", groups.Count == 1 && groups[0].Members.Count == 2 && groups[0].GroupType.Name == "Key note");

            scene = new Scene();
            var other = new View(scene.Doc, ViewType.Legend, 100, "Other");
            new Group(scene.Doc, other, new[] { new TextNote(scene.Doc, other, new XYZ(0, 0, 0), .1, .01) }, scene.Group.GroupType);
            LsReport report = scene.Go(50);
            Check.Same("a group used elsewhere is left alone", "Key note, Key note 1-50",
                       string.Join(", ", scene.Doc.Elements.Values.OfType<Group>().Select(g => g.GroupType.Name).OrderBy(n => n, StringComparer.Ordinal)));
            Check.Same("and that is said", 1, report.Notes.Count);

            scene = new Scene();   // a group in a group
            var outer = new Group(scene.Doc, scene.View, new Element[] { scene.Group, scene.Comps[0] });
            outer.GroupType.Name = "Outer";
            Dictionary<string, double[]> before = scene.Paper();
            report = scene.Go(50);
            Holds("a nested group holds " + report.Message, scene, before);
            Group inner = scene.Doc.Elements.Values.OfType<Group>().FirstOrDefault(g => g.GroupType.Name == "Key note");
            Check.That("and is nested again", inner != null && scene.Doc.GetElement(inner.GroupId) is Group && ((Group)scene.Doc.GetElement(inner.GroupId)).GroupType.Name == "Outer");
        }

        private static void RegionInAGroup()
        {
            var scene = new Scene();
            var group = new Group(scene.Doc, scene.View, new Element[] { scene.First, scene.Over }) { Pinned = true };
            group.GroupType.Name = "Swatch";
            LsReport report = scene.Go(50);
            Group now = scene.Doc.Elements.Values.OfType<Group>().FirstOrDefault(g => g.GroupType.Name == "Swatch");
            Check.That("a region drawn again is back in its group: " + scene.Notes(report), now != null && now.Members.Contains(scene.Region.Id) && now.Members.Count == 2);
            Check.That("which is pinned again", now != null && now.Pinned);
        }

        /// <summary>Revit's box round a note takes in its leaders; what is read must be the text alone.</summary>
        private static void NoteWithLeader()
        {
            var scene = new Scene();
            LsItem note = LsReader.Snapshot(scene.Ui, scene.Log).Items.Single(i => i.Key == scene.Pointer.Id.Value);
            Check.Near("a note is as wide as its text", F(3000), note.Box.Width);
            Check.Near("and as high", F(250), note.Box.Height);
        }

        private static void Oddities()
        {
            var scene = new Scene();
            scene.First.Pinned = true;
            var door = new LegendComponent(scene.Doc, scene.View, At(4000, -3600), F(900), F(200)) { Fixed = d => new[] { d.X, d.Y, d.X + F(900), d.Y + F(200) } };
            door.Put(BuiltInParameter.LEGEND_COMPONENT_LENGTH, F(3000));
            new LegendComponent(scene.Doc, scene.View, At(0, 0), F(1), F(1)) { Fixed = d => null };
            new Sketch(scene.Doc, scene.View);
            LsReport report = scene.Go(50);
            Check.That("a pinned region is pinned again", scene.Region.Pinned);
            Check.Near("a door's host length is left alone", F(3000), door.get_Parameter(BuiltInParameter.LEGEND_COMPONENT_LENGTH).AsDouble());
            Check.That("only what is really left behind is reported: " + scene.Notes(report), report.Notes.Count == 1 && report.Notes[0].StartsWith("1 element is hidden"));
        }

        // ---------------------------------------------------------- when Revit says no

        private static void Refusals()
        {
            var scene = new Scene();
            scene.Lines[1].Stuck = true;
            Dictionary<string, double[]> before = scene.Paper();
            LsReport report = scene.Go(50);
            Check.That("one stuck line costs only itself: " + scene.Notes(report), report.Ok && report.Notes.Count == 1 && report.Notes[0].Contains("1 line "));
            foreach (string own in new[] { "line 1 low", "line 1 high" }) before.Remove(own);
            Holds("the rest holds", scene, before);

            scene = new Scene();
            List<long> ids = scene.Doc.Elements.Keys.OrderBy(k => k).ToList();
            before = scene.Paper();
            scene.Doc.Fail = "Constraints are not satisfied";
            scene.Doc.FailAt = 2;   // the groups are open by then
            report = scene.Go(50);
            Check.That("a refused commit changes nothing", !report.Ok && scene.View.Scale == 100 && scene.Doc.Elements.Keys.OrderBy(k => k).SequenceEqual(ids) && scene.Doc.Undo == 0);
            Holds("not even a place", scene, before);
            Check.That("Revit's own words are passed on: " + report.Message, report.Message.Contains("Constraints are not satisfied"));

            scene = new Scene();
            scene.Draw(new Line(new XYZ(1, 1, 0), new XYZ(1.004, 1, 0)));
            report = scene.Go(50);
            Check.That("a line too short to shrink is moved and reported", report.Ok && report.Notes.Count == 1);
        }

        private static void Worksharing()
        {
            var scene = new Scene();
            scene.Doc.IsWorkshared = true;
            scene.Doc.Held[scene.Texts[1].Id.Value] = "Sam";
            LsReport report = scene.Go(50);
            Check.That("someone else's view is left alone: " + report.Message, !report.Ok && report.Message.Contains("Sam") && scene.View.Scale == 100);
            scene = new Scene();
            scene.Doc.IsWorkshared = true;
            scene.Doc.Held[scene.Ports[0].Id.Value] = "Sam";
            report = scene.Go(50);
            Check.That("someone else's sheet does not stop it: " + scene.Notes(report), report.Ok && report.Sheets == 1 && report.Notes[0].Contains("M-5701"));
            scene = new Scene();
            scene.Doc.IsWorkshared = true;
            scene.Doc.Held[scene.Lines[0].Id.Value] = "";
            Check.That("an id Revit lends with its view is not a refusal", scene.Go(50).Ok);
        }

        private static void Template()
        {
            var scene = new Scene();
            scene.View.Template = new View(scene.Doc, ViewType.Legend, 100, "Legends") { IsTemplate = true }.Id;
            Check.Same("the template that sets the scale is named", "Legends", LsReader.Snapshot(scene.Ui, scene.Log).Template);
            Check.That("it is not overruled", !scene.Go(50).Ok && scene.View.Scale == 100);
            Check.That("unless asked to be", scene.Go(50, free: true).Ok && scene.View.Scale == 50);
        }

        // ---------------------------------------------------------- dimensions and tags

        private static void Dimensions()
        {
            var scene = new Scene(100, false);
            CurveElement[] walls = { scene.Draw(Between(2000, -1000, 2000, -2000)), scene.Draw(Between(2600, -1000, 2600, -2000)) };
            var dim = new Dimension(scene.Doc, scene.View, walls[0], walls[1], F(-2300)) { IsLocked = true };
            double before = (dim.At - scene.Texts[0].Coord.Y) / 100;
            Check.Same("dimensions are counted", 1, LsReader.Snapshot(scene.Ui, scene.Log).Dims);
            scene.Go(50);
            Check.Near("the dimension line keeps its place", before, (dim.At - scene.Texts[0].Coord.Y) / 50);
            Check.That("it is locked again", dim.IsLocked);

            scene = new Scene(100, false);
            walls = new[] { scene.Draw(Between(2000, -1000, 2000, -2000)), scene.Draw(Between(2600, -1000, 2600, -2000)) };
            scene.Draw(Between(2000, -1000, 2600, -1000));
            dim = new Dimension(scene.Doc, scene.View, walls[0], walls[1], F(-2300));
            double gap = dim.At - walls[0].Box()[1];
            LsReport report = scene.Go(50, resize: false);
            Check.That("with sizes kept it still reads 600", report.Ok && Near(dim.Curve.ApproximateLength, F(600)));
            Check.Near("and sits as far from the drawing", gap, dim.At - walls[0].Box()[1]);
            Check.That("the region is not touched", scene.Doc.GetElement(scene.First.Id) != null);
        }

        private static void Tags()
        {
            var scene = new Scene();
            var tag = new IndependentTag(scene.Doc, scene.View, scene.Item, At(4600, -1400), At(4250, -1700), At(4450, -1400));
            XYZ from = scene.Texts[0].Coord;
            double[] was = { (tag.Head.X - from.X) / 100, (tag.Head.Y - from.Y) / 100, (tag.Elbow.X - tag.Head.X) / 100, (tag.Elbow.Y - tag.Head.Y) / 100 };
            LsReport report = scene.Go(50);
            from = scene.Texts[0].Coord;
            double[] now = { (tag.Head.X - from.X) / 50, (tag.Head.Y - from.Y) / 50, (tag.Elbow.X - tag.Head.X) / 50, (tag.Elbow.Y - tag.Head.Y) / 50 };
            Check.That("a tag's head and elbow hold: " + scene.Notes(report), report.Ok && was.Zip(now, (a, b) => Near(a, b)).All(ok => ok));
            Check.Near("its arrow is on the edge of its family", scene.Item.Box()[2], tag.End.X);
        }

        // ---------------------------------------------------------- finding the view

        private static void OtherViews()
        {
            var scene = new Scene();
            string glance = LsReader.Glance(scene.Ui);
            LsSnapshot shot = LsReader.Snapshot(scene.Ui, scene.Log);
            Check.That("the view read is the one shown", LsReader.Same(scene.Ui, shot) == scene.View);
            Check.That("the same view in another model is not", LsReader.Same(new Scene().Ui, shot) == null);
            Check.Same("what is asked for is selected", 2, LsReader.Select(scene.Ui, shot, new[] { scene.Comps[0].Id.Value, scene.HiddenOne.Id.Value }));

            scene.Ui.ActiveView = new View(scene.Doc, ViewType.FloorPlan, 100, "L00");
            scene.Ui.Selection.Ids.Clear();
            shot = LsReader.Snapshot(scene.Ui, scene.Log);
            Check.That("a floor plan is turned away", !shot.Ok && shot.Message != "" && LsReader.Glance(scene.Ui) != glance);
            scene.Ui.Selection.Ids.Add(scene.Ports[0].Id);
            scene.Ui.ActiveView = scene.Sheets[0];
            shot = LsReader.Snapshot(scene.Ui, scene.Log);
            Check.That("a viewport picked on a sheet will do", shot.Ok && shot.Sheets.SequenceEqual(new[] { "M-5701", "M-5702" }));
            Check.That("no project, no crash", !LsReader.Snapshot(null, scene.Log).Ok && LsReader.Glance(null) == "none");
            scene.Ui.ActiveView = new View(scene.Doc, ViewType.DraftingView, 10, "New");
            shot = LsReader.Snapshot(scene.Ui, scene.Log);
            Check.That("an empty view reads", shot.Ok && shot.Items.Count == 0);
            Check.That("and is told apart from the last", LsReader.Glance(scene.Ui) != glance);
        }

        private static void Screen()
        {
            var scene = new Scene();
            scene.Go(50);
            Check.Near("the screen zooms with it", 20.0, scene.Ui.Open[0].Corners[1].X - scene.Ui.Open[0].Corners[0].X);
        }
    }
}
