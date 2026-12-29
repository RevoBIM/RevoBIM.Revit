using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using PdfSharp.Pdf.IO;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.Pdf;

namespace RevoBIM.Redline.Tests
{
    /// <summary>Checks that need no real drawing. Each is broken on purpose by Selftest, which fails if the check does not notice.</summary>
    static partial class Checks
    {
        static int _bad; static readonly HashSet<string> Names = [];
        static void Is(string name, bool good, string found = "") { Names.Add(name); if (good) return; _bad++; Console.WriteLine("FAIL " + name + (found == "" ? "" : ": " + found)); }
        static void Group(string name, Action body) { try { body(); } catch (Exception ex) { Names.Add(name); _bad++; Console.WriteLine("FAIL " + name + ": " + ex.Message); } }
        static bool Throws<T>(Action a) where T : Exception { try { a(); return false; } catch (T) { return true; } }

        const string FormBody = "0 g 10 10 20 20 re f 1 0 0 rg";
        static readonly string Form = $"<</Type/XObject/Subtype/Form/BBox[0 0 50 50]/Resources<<>>/Length {FormBody.Length}>>\nstream\n{FormBody}\nendstream";
        static (byte R, byte G, byte B) At(Raster r, int x, int y) { var i = (y * r.Width + x) * 4; return (r.Pixels[i + 2], r.Pixels[i + 1], r.Pixels[i]); }
        static string Show((byte, byte, byte) c) => c.ToString();
        static bool Close((byte R, byte G, byte B) a, int r, int g, int b) => Math.Abs(a.R - r) <= 2 && Math.Abs(a.G - g) <= 2 && Math.Abs(a.B - b) <= 2;
        static bool Red((byte R, byte G, byte B) c) => c.R > 200 && c.G < 200;

        static Raster DarkOf(string content, string resources, out DarkPage page, params string[] objects)
        {
            var made = DarkCopy.Make(TinyPdf.Page("0 0 200 200", content, "", resources, objects), "x.pdf", DarkMode.KeepColours, ColourRule.DefaultPaper, out var pages);
            page = pages[0]; using var f = new PdfFile(made); return f.RenderWhole(0, 1);
        }

        public static int Run()
        {
            Group("colour rule", Colours);
            Group("page transform", Transforms);
            Group("instructions", Instructions);
            Group("dark copy", Dark);
            Group("markups", Markups);
            Group("snip", Snips);
            Group("view", Views); Group("settings", SettingsFile); Group("screen colours", Maps); Group("palettes", Palettes); Group("review", Reviews); Group("tiles", Tiles); Group("window", RealWindow); Group("reading", Reading); Group("print plan", Plans); Group("on paper", OnPaper); Group("over", Over);
            Group("shapes", Shapes); Group("saving", Saving); Group("safe", Safe); Group("painters", Painters); Group("ways", Ways); Group("tools", ToolsInWindow); Group("drafting", Drafts); Group("comments", Talk); Group("drafting in the window", DraftsInWindow); Group("letters", TwoLetters); Group("snip files", SnipFiles); Group("overlay", SnipOverlay); Group("Windows", Windows_); Group("new in the window", NewInWindow);
            Group("bad files", () =>
            {
                var half = TinyPdf.Page("0 0 200 200", "0 g").Take(60).ToArray();
                foreach (var (name, bytes) in new[] { ("an empty file", new byte[1]), ("a picture named as a PDF", new byte[] { 0x89, 0x50, 0x4e, 0x47, 13, 10, 26, 10 }), ("half a file", half) })
                    Is(name + " gives an error", Throws<InvalidDataException>(() => new PdfFile(bytes).Dispose()));
            });
            Console.WriteLine(_bad == 0 ? $"All {Names.Count} checks passed" : $"{_bad} of {Names.Count} checks failed");
            return _bad == 0 ? 0 : 1;
        }

        static void Colours()
        {
            foreach (var (c, want) in new[] { (Rgb.From(0, 0, 0), "#FFFFFF"), (Rgb.From(255, 255, 255), "#121212"), (Rgb.From(255, 0, 0), "#FF1212"), (Rgb.From(0, 0, 255), "#6969FF"), (Rgb.From(0, 128, 0), "#88FF88"), (Rgb.From(255, 128, 0), "#FF8812"), (Rgb.From(128, 128, 128), "#888888") })
                Is("colour table " + want, Near(ColourRule.Map(c).Hex, want), ColourRule.Map(c).Hex);
            var paper = new Rgb(ColourRule.DefaultPaper, ColourRule.DefaultPaper, ColourRule.DefaultPaper); var white = new Rgb(1, 1, 1); double line = 99, fill = 99;
            for (var r = 0; r <= 255; r += 15) for (var g = 0; g <= 255; g += 15) for (var b = 0; b <= 255; b += 15)
            {
                var c = Rgb.From(r, g, b); double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B)), l = (max + min) / 2;
                var s = max == min ? 0 : l <= 0.5 ? (max - min) / (max + min) : (max - min) / (2 - max - min);
                if (s > 0.16) line = Math.Min(line, ColourRule.Contrast(ColourRule.Map(c), paper));
                if (l > 0.61) fill = Math.Min(fill, ColourRule.Contrast(white, ColourRule.Map(c, use: ColourUse.Fill)));
            }
            Is("coloured lines read on dark paper", line >= 4.49, line.ToString("0.00"));
            Is("white reads on pale fills", fill >= 2.99, fill.ToString("0.00"));
        }

        static void Transforms()
        {
            foreach (var turn in new[] { 0, 90, 180, 270 })
            {
                var t = new PageTransform(30, 50, 330, 250, turn); using var f = new PdfFile(TinyPdf.Page("0 0 400 300", "0 g", $"/CropBox[30 50 330 250]/Rotate {turn}")); var size = f.Size(0); var worst = 0.0;
                foreach (var (x, y) in new[] { (30.0, 50.0), (330, 50), (100, 220), (301, 77) })
                {
                    var v = t.ToView(x, y); var p = t.ToPage(v.X, v.Y);
                    var (dx, dy) = f.OnPage(0, h => { Native.FPDF_PageToDevice(h, 0, 0, (int)size.Width * 10, (int)size.Height * 10, 0, x, y, out var a, out var b); return (a / 10.0, b / 10.0); });
                    worst = new[] { worst, Math.Abs(p.X - x), Math.Abs(p.Y - y), Math.Abs(dx - v.X), Math.Abs(dy - v.Y) }.Max();
                }
                Is($"transform agrees with PDFium at {turn}", worst < 0.11 && Math.Abs(t.Width - size.Width) < 0.01 && Math.Abs(t.Height - size.Height) < 0.01, worst.ToString("0.00"));
            }
        }

        static void Instructions()
        {
            var names = string.Join(" ", ContentReader.Read(Encoding.Latin1.GetBytes("BT (a\\) (b) c) Tj ET % note\n[1 (x]) <41>] TJ BI /W 4 /H 1 /BPC 8 /CS/G ID a EI\u00ff b\nEI 1 0 0 rg /P <</A [1 2]>> BDC")).Select(o => o.Name));
            Is("instructions are split", names == "BT Tj ET TJ BI rg BDC", names);
            foreach (var broken in new[] { "(abc", "[1 2", "1 2", "BI /W 1 ID abc", ") f" }) Is("damaged instructions are refused " + broken, Throws<InvalidDataException>(() => ContentReader.Read(Encoding.Latin1.GetBytes(broken))));
        }

        static void Dark()
        {
            var r = DarkOf("4 w 20 100 m 180 100 l S 1 0 0 RG 20 60 m 180 60 l S", "", out var p);
            Is("a line with no colour set becomes white", Close(At(r, 100, 100), 255, 255, 255), Show(At(r, 100, 100)));
            Is("red stays red", Close(At(r, 100, 140), 255, 18, 18), Show(At(r, 100, 140)));
            Is("the paper is dark", Close(At(r, 100, 20), 18, 18, 18), Show(At(r, 100, 20)));
            Is("the normal route is recolour", p.Route == DarkRoute.Recolour, p.Note);
            r = DarkOf("/F Do q 1 0 0 1 100 0 cm /F Do Q", "/XObject<</F 5 0 R>>", out _, Form);
            Is("a form used twice is changed once", Close(At(r, 20, 180), 255, 255, 255) && Close(At(r, 120, 180), 255, 255, 255), Show(At(r, 20, 180)));
            r = DarkOf("q 1 0 0 rg Q 20 20 50 50 re f", "", out _); Is("a restored colour is restored", Close(At(r, 40, 160), 255, 255, 255), Show(At(r, 40, 160)));
            r = DarkOf("1 1 0.4 rg 20 20 50 50 re f", "", out _); Is("a pale fill is kept low", At(r, 40, 160).R is > 60 and < 165, Show(At(r, 40, 160)));
            r = DarkOf("1 0 0 rg q 40 0 0 40 20 20 cm BI /W 1 /H 1 /IM true /BPC 1 ID \0\nEI Q", "", out _); Is("a mask picture takes the colour", Close(At(r, 40, 160), 255, 18, 18), Show(At(r, 40, 160)));
            r = DarkOf("/S cs 1 scn 20 20 50 50 re f", "/ColorSpace<</S[/Separation/Red/DeviceRGB<</FunctionType 2/Domain[0 1]/C0[1 1 1]/C1[1 0 0]/N 1>>]>>", out p);
            Is("a spot colour is followed", Close(At(r, 40, 160), 255, 18, 18), Show(At(r, 40, 160)) + p.Note);
            r = DarkOf("0 0 0 1 k 20 20 50 50 re f", "", out _); Is("CMYK black becomes near white", At(r, 40, 160).R > 200, Show(At(r, 40, 160)));
            r = DarkOf("/M gs 1 1 0 rg 20 20 50 50 re f", "/ExtGState<</M<</BM/Multiply>>>>", out p);
            Is("a multiply blend takes the overlay", p.Route == DarkRoute.Overlay && p.Note.Contains("Multiply") && Close(At(r, 100, 20), 18, 18, 18), p.Route + p.Note);
            r = DarkOf("Q Q 20 20 50 50 re f q", "", out _); Is("unbalanced pages stay on the paper", Close(At(r, 40, 160), 255, 255, 255) && Close(At(r, 150, 50), 18, 18, 18), Show(At(r, 40, 160)));

            // Two tiles of one view. The right one has no white edge of its own.
            static string Tile(char c) => "<</Type/XObject/Subtype/Image/BitsPerComponent 8/ColorSpace/DeviceRGB/Width 4/Height 4/Length 48>>\nstream\n" + new string(c, 48) + "\nendstream";
            const string touching = "q 80 0 0 80 20 20 cm /A Do Q q 80 0 0 80 100 20 cm /B Do Q", apart = "q 80 0 0 80 20 20 cm /A Do Q q 60 0 0 80 120 20 cm /B Do Q", list = "/XObject<</A 5 0 R/B 6 0 R>>";
            r = DarkOf(touching, list, out _, Tile('\u00ff'), Tile('\u00d0'));
            Is("a picture on white goes dark", Close(At(r, 60, 140), 18, 18, 18), Show(At(r, 60, 140))); Is("a touching tile follows it", At(r, 140, 140).R < 100, Show(At(r, 140, 140)));
            r = DarkOf(apart, list, out p, Tile('\u00ff'), Tile('\u00d0')); Is("a photograph is left alone", Close(At(r, 150, 140), 208, 208, 208) && p.Pictures == 1, Show(At(r, 150, 140)));

            var plain = TinyPdf.Page("0 0 200 200", "20 20 50 50 re f"); Is("white paper is noticed", DarkCopy.WhiteLeft(plain, plain, ColourRule.DefaultPaper)[0] > 0.9);
            var once = DarkCopy.Make(plain, "x.pdf", DarkMode.FullInvert, ColourRule.DefaultPaper, out _);
            Is("a dark copy is not inverted again", Throws<InvalidDataException>(() => DarkCopy.Make(once, "x.pdf", DarkMode.FullInvert, ColourRule.DefaultPaper, out _)));
            var same = Path.Combine(Path.GetTempPath(), "redline-" + Guid.NewGuid() + ".pdf"); File.WriteAllBytes(same, plain);
            try
            {
                Is("the original can't be the target", Throws<InvalidOperationException>(() => DarkCopy.Save(same, same.ToUpperInvariant(), DarkMode.KeepColours)));
                Is("the original is untouched", File.ReadAllBytes(same).SequenceEqual(plain));
            }
            finally { File.Delete(same); }
        }

        static void Markups()
        {
            foreach (var turn in new[] { 0, 90, 180, 270 })
            {
                using var doc = PdfReader.Open(new MemoryStream(TinyPdf.Page("0 0 400 300", "0 g", $"/CropBox[30 50 330 250]/Rotate {turn}")), PdfDocumentOpenMode.Modify); var page = doc.Pages[0];
                var t = new PageTransform(30, 50, 330, 250, page.Rotate); Point P(double x, double y) { var q = t.ToPage(x, y); return new Point(q.X, q.Y); }
                var bar = new VectorItem([new VectorPath([new Seg('m', new Point(-20, 5)), new Seg('l', new Point(20, 5)), new Seg('l', new Point(20, 10)), new Seg('l', new Point(-20, 10)), new Seg('h')], new Rgb(0, 0, 1), false, null, 0, 0, 0, [], [])], 40, 20, []);
                var w = new AnnotationWriter(doc, page, "Bench"); w.Cloud([P(20, 20), P(80, 20), P(80, 80), P(20, 80)], new Rgb(1, 0, 0), 2, 5, "x"); w.Symbol(bar, P(140, 100), 1, "Bar");
                using var to = new MemoryStream(); doc.Save(to, false); using var f = new PdfFile(to.ToArray()); var r = f.RenderWhole(0, 1);
                int outside = Enumerable.Range(20, 60).Count(x => Red(At(r, x, 16))), inside = Enumerable.Range(26, 48).Count(x => Red(At(r, x, 25)));
                Is($"cloud bumps face out at {turn}", outside > 20 && inside == 0, outside + " out, " + inside + " in");
                Is($"a symbol is upright at {turn}", Close(At(r, 140, 92), 0, 0, 255) && Close(At(r, 125, 92), 0, 0, 255) && Close(At(r, 140, 108), 255, 255, 255), Show(At(r, 140, 92)));
            }
        }

        static void Snips()
        {
            using var f = new PdfFile(TinyPdf.Page("0 0 200 200", "50 50 m 90 90 l S 10 70 m 190 70 l S q 60 60 m 80 60 l 70 80 l h W n 55 55 40 40 re f Q 2 w 100 100 5 5 re S")); var item = VectorSnip.Lift(f, 0, new Rect(45, 45, 50, 50));
            Is("a line crossing the edge is left out", item.Paths.Count == 2 && item.Notes.Any(n => n.Contains("crossed")), item.Paths.Count + " pieces");
            Is("nothing from outside is kept", item.Paths.SelectMany(p => p.Points.Concat(p.Clips.SelectMany(c => c.SelectMany(s => s.Points)))).All(p => Math.Abs(p.X) <= 25 && Math.Abs(p.Y) <= 25) && item.Width <= 50, item.Width.ToString("0"));
            Is("a clipped box takes the clip's shape", item.Paths.Count(p => p.Fill != null && p.Points.Distinct().Count() == 3 && p.Clips.Count == 0) == 1, string.Join(",", item.Paths.Select(p => p.Points.Count())));
            using var words = new PdfFile(TinyPdf.Page("0 0 200 200", "BT /F 20 Tf 50 50 Td (H) Tj ET", "", "/Font<</F<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>>>"));
            item = VectorSnip.Lift(words, 0, new Rect(40, 40, 60, 60)); Is("a letter keeps its height", item.Height is > 13 and < 16, item.Height.ToString("0.00"));
        }

        static bool Near(string a, string b) => Enumerable.Range(0, 3).All(i => Math.Abs(Convert.ToInt32(a.Substring(1 + i * 2, 2), 16) - Convert.ToInt32(b.Substring(1 + i * 2, 2), 16)) <= 1);

        const string Rule = "Core\\ColourRule.cs", Turn = "Core\\PageTransform.cs", Reader = "Pdf\\ContentReader.cs", Paint = "Pdf\\Recolour.cs", Copy = "Pdf\\DarkCopy.cs", Marks = "Pdf\\AnnotationWriter.cs", Form_ = "Core\\MarkShape.cs", List_ = "Core\\Markup.cs", Kept = "Pdf\\PdfMarks.cs", Many = "Pdf\\PdfPainters.cs", Hand = "UI\\CanvasMarks.cs", Bar = "UI\\MainMarks.cs", Snip = "Pdf\\VectorSnip.cs", Port = "Core\\Viewport.cs", Store = "UI\\TileStore.cs", Plan = "Core\\PrintPlan.cs", Press = "UI\\Printing.cs", More = "Pdf\\PdfDetails.cs", Review = "Pdf\\PdfReview.cs", Side = "UI\\MainPanels.cs", Draft = "Core\\MarkModify.cs", Edit_ = "UI\\CanvasModify.cs";
        static readonly (string File, string Find, string Put, string Check)[] Breaks =
        [
            (Draft, "_ => m with { Kind = MarkKind.Polygon, Points = q }", "_ => m with { Points = moved }", "a box turned further becomes a polygon"),
            (Draft, "Size = Math.Clamp(m.Size * size, 1, 1000), ", "", "scaling scales the letters too"),
            (Draft, "a + u * (2 * (v * u)) - v", "a - v", "mirroring goes across the line"),
            (Draft, "if (high >= 0) parts.Add((Piece(p, high, end), true));", "", "trim takes out the part between"),
            (Draft, "[.. Piece(p, high, end), .. Piece(p, 0, low).Skip(1)]", "Piece(p, high, end)", "a trimmed box opens there"),
            (Draft, ".Where(t => t > 1e-6).Min()", ".Where(t => t > 1e-6).Max()", "extend reaches the first in its way"),
            (Draft, "to - ring[seg]) >= 0 ? by : -by", "to - ring[seg]) >= 0 ? by : by", "offset goes to the side picked"),
            (Draft, "* lines[i].D <= 0) return null;", "* lines[i].D <= -1e9) return null;", "an offset that would turn inside out is refused"),
            (Draft, "left[i].Reverse().ToArray() }", "left[i] }", "lines that meet are joined"),
            (Draft, "if (Math.Abs(angle - near) > within) return to;", "", "polar catches only when near"),
            (Draft, "rest[0] == '+' ? d - off : d + off", "d", "PDF dates are read"),
            (Draft, "\"=+-@\\t\\r\".Contains(s[0])", "false", "a formula in a comment stays words"),
            (Draft, "GroupBy(Who, StringComparer.CurrentCultureIgnoreCase)", "GroupBy(Who)", "comments group by person"),
            (Kept, "Status = state is \"None\" or \"Unmarked\" ? \"\" : state", "Status = \"\"", "a reply and a status go with their comment"),
            (Kept, "gone.Contains(d) ||", "false ||", "a hidden comment is not drawn"),
            (Review, "PdfMarks.With(Base(), marks); return", "PdfMarks.With(_plain ?? _bytes, marks); return", "a hidden comment is not printed"),
            (Review, "var made = PdfMarks.With(plain, marks);", "plain = Base(); var made = PdfMarks.With(plain, marks);", "a hidden comment stays in the file"),
            (Kept, "d.Elements[\"/IRT\"] = now.Reference!;", "_ = now;", "a reply to one of ours is kept when it is moved"),
            (Kept, "else others.Add(alone);", "", "a reply to one that was deleted is still listed"),
            (Edit_, "_modify is Modify.Rotate or Modify.Scale && _spots", "_modify is Modify.Trim && _spots", "a typed angle turns anticlockwise"),
            (Edit_, "var to = a + v * MarkModify.Mm;", "var to = a + v;", "a typed length is mm on paper"),
            (Edit_, "if (touch ? box", "if (!touch ? box", "a box to the right takes what is wholly inside"),
            (Edit_, "if (k != Modify.Copy) { Stop();", "{ Stop();", "Copy goes on until Escape"),
            (Hand, ": box ? at : Guide(_points[^1], at)", ": at", "F8 draws a line straight across"),
            (Hand, "&& !t.HiddenOurs.Contains(m.Id)).Select(m => _changing", ").Select(m => _changing", "a person can be switched off"),
            ("UI\\MainComments.cs", "{ _hide.Stop(); _hide.Start(); }", "{ }", "another program's can be switched off"),
            (Form_, "if (inside && f.Inside != null) return true;", "if (inside) return true;", "an empty box is picked by its edge only"),
            (Form_, "Handles(m)[(handle + 2) % 4], to] };\n            if (m.Kind == MarkKind.Cloud", "Handles(m)[(handle + 1) % 4], to] };\n            if (m.Kind == MarkKind.Cloud", "a corner stretches against the opposite one"),
            (Form_, "Math.PI / 4)) * Math.PI / 4", "Math.PI / 9)) * Math.PI / 9", "Shift gives 45 degree steps"),
            (Form_, "if (far > worst)", "if (far < worst)", "a pen line keeps only the points that matter"),
            (Form_, "722, 278, 500, 667", "722, 978, 500, 667", "the letter widths are right"),
            (Form_, "while (line.Length > 1 && Width(line, size) > width)", "while (false)", "words wrap inside the box"),
            (List_, "!ReferenceEquals(Now, _saved)", "_past.Count >= 0", "undoing to what was saved counts as saved"),
            (List_, "_future.Clear(); Now = list;", "Now = list;", "a new step ends redo"),
            (List_, "if (!(k.W is >= 0 and <= 200)", "if (!(k.W is >= -99 and <= 200)", "a damaged markup is refused"),
            (Kept, "list.Elements.RemoveAt(n--); continue;", "continue;", "they are taken out of the picture at 0"),
            (Kept, "&& d.Elements.GetString(Seal) == Now(d)", "", "one that another program moved is left as it drew it"),
            (Kept, "File.Copy(path, Path.Combine(folder", "_ = (path, Path.Combine(folder", "the file as it was is kept"),
            (Kept, "Wrong(\"the look of page \" + (i + 1));", "{ }", "a save that changed the drawing is stopped"),
            (Kept, "or \"Widget\" or \"Popup\") continue;", "or \"Widget\" or \"Popup\" or \"Square\") continue;", "another program's markup is listed at 0"),
            (Review, "!File.ReadAllBytes(path).AsSpan().SequenceEqual(_bytes)", "false", "a file changed by someone else is not overwritten"),
            (Review, "if (over && _file.Signed)", "if (over && _file.Signed && false)", "a signed drawing is only saved as a copy"),
            (Review, "var made = PdfMarks.With(Base(), marks); return", "var made = PdfMarks.With(Base(), []); return", "a print has the markups the window draws itself"),
            (Many, "ObjectDisposedException.ThrowIf(pages.Closed, pages);", "if (pages.Closed) throw new InvalidOperationException();", "closing while tiles are drawn is safe"),
            (Port, "(z - Zoom) / (to.Zoom - Zoom); X +=", "part; X +=", "a glide keeps the point under the cursor still"),
            (Marks, "'C' => P(t.A) + P(t.B) + P(t.C) + \"c \"", "'C' => P(t.C) + \"l \"", "a saved markup looks the same as on screen"),
            (Hand, "MarkEdit.Move(m, to - _movedFrom)", "m", "dragging a markup moves it"),
            (Hand, "if (_first && still && tool != MarkKind.Text) { _down = false; return; }", "", "two clicks make an arrow"),
            (Hand, "if (words == \"\" || had", "if (had", "no words make no markup"),
            (Bar, "if (a == Answer.Cancel) return false;", "if (a == Answer.Cancel) return true;", "Cancel keeps the drawing open"),
            (Bar, "Recovery.Write(t.Doc.Path, t.Marks.Now);", "", "unsaved markups go to the recovery file"),
            (Bar, "if (Recovery.Read(t.Doc.Path) is { } kept &&", "if (Recovery.Read(\"none\") is { } kept &&", "markups lost in a crash are put back"),
            (Bar, "if (!Open_.Any(t => t.Marks.Dirty)) return;", "if (Open_.Count > 0) return;", "closing the window asks too"),
            (More, "if (State(group) is { Length: > 0 } own) return own != \"/OFF\";", "", "layers are listed as drawn"),
            (More, "config.Elements[\"/OFF\"] = off;", "", "layers switch both ways"),
            (More, "g.Elements.Remove(\"/Usage\");", "", "layers switch both ways"),
            (More, "fonts.RemoveWhere(Known);", "", "a font Windows has is no warning"),
            (More, "SelectMany(o => Inside(o, 0))", "OfType<PdfDictionary>()", "a missing font is a warning"),
            (Review, "_pages = new PdfPages(bytes); also?.Invoke(); _look++;", "_pages = new PdfPages(bytes);", "each switch is a new look"),
            ("Pdf\\Pdfium.cs", "Below(b, depth + 1, ref left)", "[]", "bookmarks keep their tree"),
            (Plan, "Math.Max(margin.Left, margin.Right)", "0", "fit stays inside the margins"),
            (Plan, "5000 / percent).ToString(", "50 * percent).ToString(", "the new scale is told"),
            (Plan, "a > count || b > count", "a > count", "page lists are read"),
            (Plan, "w > paper.Width + 1 ||", "w > paper.Width + 9999 ||", "full size is cut on a small sheet"),
            (Press, "/ 25.4 * dx - ox", "/ 25.4 * dx", "a print is true to size at 300 dots, 47 in"),
            (Press, "r = (int)Math.Round(left + (x + tw) * kx)", "r = (int)Math.Round(left + (x + tw) * kx) - 1", "no gaps where pieces of a print meet at 400 dots"),
            (Side, "_switch.Stop(); _switch.Start(); }", "_ = SwitchLayers(tab); }", "several ticks are one change"),
            (Side, "Canvas.Go(b.Page, Tab.Turn)", "Canvas.Go(0, Tab.Turn)", "a bookmark goes to its page"),
            ("UI\\Dialogs.cs", "Show(); owner.Repaper(); };", "Show(); };", "the paper level is used at once"),
            (Store, "Recolour(picture, key.Paper, key.Level)", "Recolour(picture, key.Paper, 18)", "the page takes the new level"),
            (Rule, "l = paper + (1 - paper) * (1 - l);", "l = 1 - l;", "colour table #121212"),
            (Rule, "< 4.5) l =", "< 1.5) l =", "coloured lines read on dark paper"),
            (Rule, "ToRgb(h, l, s)) < 3)", "ToRgb(h, l, s)) < 1)", "white reads on pale fills"),
            (Turn, "90 => (y - bottom, x - left)", "90 => (top - y, x - left)", "transform agrees with PDFium at 90"),
            (Turn, "270 => (top - y, right - x)", "270 => (top - y, x - left)", "transform agrees with PDFium at 270"),
            (Turn, "180 => (right - x, y - bottom)", "180 => (right - x, y)", "transform agrees with PDFium at 180"),
            (Turn, "_ => (x - left, top - y)", "_ => (x, top - y)", "transform agrees with PDFium at 0"),
            (Reader, "if (s[i] == '\\\\') { i++; continue; }", "", "instructions"),
            (Reader, "if (args.Count > 0) throw", "if (args.Count > 99) throw", "damaged instructions are refused 1 2"),
            (Paint, "null), [0]);\n            return Rewrite(", "null), [1]);\n            return Rewrite(", "a line with no colour set becomes white"),
            (Paint, "if (stack.Count > 0) { state = stack.Pop(); Line(\"Q\"); }", "if (stack.Count > 0) { stack.Pop(); Line(\"Q\"); }", "a restored colour is restored"),
            (Paint, "case \"f\" or \"F\" or \"f*\": Fill(ColourUse.Fill); break;", "case \"f\" or \"F\" or \"f*\": Fill(ColourUse.Line); break;", "a pale fill is kept low"),
            (Paint, "copy.Elements[\"/Resources\"] = Resources(had);\n        });\n\n        PdfDictionary Pattern", "copy.Elements[\"/Resources\"] = Resources(had); PdfItems.Refill(copy, PdfItems.Bytes(f));\n        });\n\n        PdfDictionary Pattern", "a form used twice is changed once"),
            (Paint, "true\")) Fill(ColourUse.Line);", "true\")) { }", "a mask picture takes the colour"),
            (Paint, "throw new NotConvertible(\"blend mode \" + n)", "break", "a multiply blend takes the overlay"),
            (Paint, "if (stack.Count > 0) { state = stack.Pop(); Line(\"Q\"); }", "if (stack.Count > 0) state = stack.Pop(); Line(\"Q\");", "unbalanced pages stay on the paper"),
            (Paint, "            Follow(content, resources);", "", "a touching tile follows it"),
            (Paint, "v => under.To(tint(v))", "v => new Rgb(0, 0, 0)", "a spot colour is followed"),
            ("Pdf\\Pictures.cs", "return plain * 4 >=", "return plain * 4 >= 0 *", "a photograph is left alone"),
            (Copy, "if (doc.Internals.Catalog.Elements.ContainsKey(Tag))", "if (doc.PageCount == 0)", "a dark copy is not inverted again"),
            (Copy, "StringComparison.OrdinalIgnoreCase", "StringComparison.Ordinal", "the original can't be the target"),
            (Copy, "1 - (double)ok / white", "0", "white paper is noticed"),
            (Form_, "area > 0 ? corners.ToList()", "area < 0 ? corners.ToList()", "cloud bumps face out at 0"),
            (Form_, "90 => new Vector(-y, x)", "90 => new Vector(x, y)", "a symbol is upright at 90"),
            (Snip, "if (box.Contains(bounds)) keep", "if (box.IntersectsWith(bounds)) keep", "nothing from outside is kept"),
            (Snip, "if (clips.Count > 0 && stroke == 0", "if (clips.Count > 99 && stroke == 0", "a clipped box takes the clip's shape"),
            (Snip, "tm.D * size", "tm.D", "a letter keeps its height"),
            (Port, "X = x - (x - X) * to / Zoom;", "", "zoom keeps the point under the cursor"),
            (Port, "X = Width / 2 - cx * Zoom; Y = Height / 2 - cy * Zoom; Hold();", "Hold();", "a new window size keeps the middle"),
            (Port, "(int)Math.Floor((Width - X) / size) + ring", "(int)Math.Floor((Width - X) / size) - 1", "tiles cover the view"),
            (Port, "Math.Clamp(at, keep - page, view - keep)", "at", "the page can't be lost"),
            (Port, "Least, Most); if", "Least, 1e12); if", "zoom has a limit"),
            (Port, "Math.Min(Width / box.Width", "Math.Max(Width / box.Width", "zoom window fills the view"),
            (Port, "bar - Gap", "bar", "the shrunk bar floats above the taskbar"),
            (Port, "Math.Clamp(barLeft, work.Left, work.Right - before.Width)", "barLeft", "it opens wholly on its own screen"),
            ("Core\\Settings.cs", "if (k.Good(value)) _values[key] = value; }", "_values[key] = value; }", "a damaged setting falls back alone"),
            ("Core\\Settings.cs", "else _others.Add(line);", "", "a newer version's settings are kept"),
            ("Core\\PaperMap.cs", "_paper, ColourUse.Fill)", "_paper, ColourUse.Line)", "screen colours follow the rule"),
            ("Core\\PaperMap.cs", "Math.Max(_level, 255 - r)", "(255 - r)", "full invert stops at the paper"),
            ("Pdf\\PdfReview.cs", "b.Rotate + turn * 90", "b.Rotate", "a turned view and its transform agree"),
            ("Pdf\\PdfReview.cs", "new Point(l, b), new Point(r, t)", "new Point(l, 0), new Point(r, t)", "a word is found where it is"),
            (Many, "page, -x, -y, w, h, turn", "page, -x - (x > 0 ? 1 : 0), -y, w, h, turn", "tiles meet at view turn 0"),
            (Store, "Put(plain, picture); }", "}", "changing paper doesn't draw the page again"),
            (Store, "while (Bytes > _limit", "while (Bytes > _limit * 99", "the tile limit is kept"),
            (Store, "foreach (var n in _have.Values.Where(n => n.Value.Key.Doc == doc).ToList()) Drop(n);", "", "closing a drawing frees its tiles"),
            (Store, "if (wrong != null) _failed.Add(key);", "", "a tile that fails doesn't stop the others"),
            ("UI\\Ui.cs", "(\"MutedFill\", \"#AE", "(\"MutedFill\", \"#44", "text reads in dark"),
            ("UI\\Main.xaml", "<ListBox x:Name=\"Pages\" Background=\"{DynamicResource CardFill}\"", "<ListBox x:Name=\"Pages\" Background=\"White\"", "nothing is white on dark paper"),
            ("UI\\MainWindow.cs", "problems.Add(Path.GetFileName(file) + \": \" + ex.Message);", "", "a broken file is reported"),
            ("UI\\MainWindow.cs", "{ _typed.Stop(); _ = Look(); };\n", "{ _typed.Stop(); };\n", "search fills the count"),
            ("UI\\DrawingCanvas.cs", "change(_goal); _settle.Stop(); _settle.Start();", "change(_goal);", "sharp tiles follow the wheel"),
            ("UI\\Ui.cs", "_window.Height = _header.ActualHeight; }", "}", "shrinking leaves the bar"),
            ("Core\\Shortcuts.cs", "\"MV\"", "\"MO\"", "the letters asked for"),
            ("Core\\Shortcuts.cs", "now - _when < Wait", "true", "the first letter is forgotten after a while"),
            ("Core\\Shortcuts.cs", "c.Id != id && _keys[c.Id] == keys", "false", "letters in use are refused by name"),
            ("Core\\Shortcuts.cs", "k == \"\" || used.Add(k) ? k : \"\"", "k", "a damaged list gives letters to one command only"),
            ("Core\\Shortcuts.cs", "return k.Ctrl || k.Alt || k.Win", "return true || k.Alt || k.Win", "a hot key can't stop typing"),
            ("Core\\MarkModify.cs", "order == \"old\" ? all.OrderBy(c => c.When ?? DateTime.MaxValue)", "order == \"older\" ? all.OrderBy(c => c.When ?? DateTime.MaxValue)", "oldest first"),
            ("Core\\MarkShape.cs", "m.Kind == MarkKind.Cloud && IsBox(m.Points)", "m.Kind == MarkKind.Line && IsBox(m.Points)", "a box cloud stays a box"),
            ("Core\\Snip.cs", "Math.Clamp(to.X, picture.Right,", "Math.Clamp(to.X, picture.Left,", "the canvas can't cut into the picture"),
            ("Core\\Markup.cs", "|| Space != _savedSpace", "", "pulling makes room on that side"),
            ("Pdf\\SnipPdf.cs", "for (var i = 2; File.Exists(to); i++)", "for (var i = 2; i < 2; i++)", "a second one doesn't write over the first"),
            ("Pdf\\SnipPdf.cs", "for (var c = 2; c >= 0; c--)", "for (var c = 0; c < 3; c++)", "every pixel of a snip is kept"),
            ("Pdf\\SnipPdf.cs", "File.Delete(picture); return to;", "{ } File.Delete(picture); return to;", "a picture from elsewhere is left where it is"),
            ("Pdf\\PdfReview.cs", "_boxes[0] = (space, 0);", "_boxes[0] = (new Rect(space.Size), 0);", "markups go with the picture when the canvas grows"),
            ("UI\\Snipper.cs", "Box, GraphicsUnit.Pixel); var dpi", "new Rectangle(Point.Empty, Box.Size), GraphicsUnit.Pixel); var dpi", "the box is cut out of the screen"),
            ("UI\\WindowsLinks.cs", "k?.DeleteValue(Kind, false);", "k?.GetValue(Kind);", "nothing of ours is left"),
            ("UI\\WindowsLinks.cs", "\\\" --snip\"", "\\\"\"", "snipping starts at sign in"),
            ("UI\\MainCommands.cs", "case \"canvas\": SwapPaper(); break;", "", "CA makes the canvas dark"),
            ("UI\\MainCommands.cs", "Words(Visibility.Collapsed);", "{ }", "the top bar fits a small window"),
            ("UI\\MainMarks.cs", "k == MarkKind.Cloud ? Number(\"cloud_radius\") * MarkModify.Mm", "k == MarkKind.Cloud ? Number(\"mark_size\")", "a rev cloud has the arc radius that was set"),
            ("UI\\CanvasMarks.cs", "Paint(d, m, Shape.Of(m, turn.Rotate)); d.Pop();", "d.Pop();", "a comment has a small picture with its markup in"),
            ("UI\\MainComments.cs", "if (!open) continue;", "", "a group folds"),
            ("UI\\MainPanels.cs", "() => { Side(name); Fold(false); }", "() => { Fold(false); }", "a name on the strip opens its section"),
            ("UI\\MainPanels.cs", "shut ? Rail : Wide; _slideStart", "Wide; _slideStart", "the side panel folds to a strip"),
            ("UI\\CanvasSpace.cs", "t.View.Pan(was.X - now.X, was.Y - now.Y);", "", "the picture stays still when pulled to the left"),
            ("UI\\MainWindow.cs", "own ? own.Paper ?? \"original\" : _settings[\"paper\"]", "own ? _settings[\"paper\"] : _settings[\"paper\"]", "a snip has its own paper"),
            ("Pdf\\Pdfium.cs", "throw new InvalidDataException(Native.FPDF_GetLastError()", "throw new Exception(Native.FPDF_GetLastError()", "bad files"),
        ];

        /// <summary>Breaks the code one way at a time in a copy and makes sure the right check fails. Several copies are worked on at once.</summary>
        public static int Selftest(string root, string only = "")
        {
            var Breaks = Checks.Breaks.Where(b => only == "" || only.Split('|').Any(o => b.Check.Contains(o))).ToArray();
            var place = Path.Combine(Path.GetTempPath(), "redline-selftest-" + Guid.NewGuid().ToString("N")[..8]); var bad = new ConcurrentBag<string>(); var repo = Path.GetDirectoryName(root.TrimEnd('\\'))! + "/";
            static (int, string) Go(string exe, string args)
            {
                var i = new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }; i.Environment["MSBUILDDISABLENODEREUSE"] = "1";
                // Broken code can hang. What it said before that still counts.
                using var p = Process.Start(i)!; var text = new StringBuilder(); p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (text) text.Append(e.Data).Append('\n'); }; p.BeginOutputReadLine();
                if (!p.WaitForExit(120000)) { p.Kill(true); p.WaitForExit(5000); lock (text) return (exe == "dotnet" ? 1 : -1, text + "stopped after 2 minutes"); } p.WaitForExit(); lock (text) return (p.ExitCode, text.ToString());
            }
            var lanes = Math.Clamp(Environment.ProcessorCount / 3, 2, 8);
            try
            {
                Parallel.ForEach(Enumerable.Range(0, lanes), new ParallelOptions { MaxDegreeOfParallelism = lanes }, lane =>
                {
                    var home = Path.Combine(place, "lane" + lane);
                    foreach (var part in new[] { "src", "tests" }) foreach (var file in Directory.GetFiles(Path.Combine(root, part), "*.*", SearchOption.AllDirectories).Where(f => !f.Contains("\\bin\\") && !f.Contains("\\obj\\")))
                    { var to = Path.Combine(home, Path.GetRelativePath(root, file)); Directory.CreateDirectory(Path.GetDirectoryName(to)!); if (file.EndsWith(".cs")) File.WriteAllText(to, File.ReadAllText(file).Replace("\r\n", "\n")); else File.Copy(file, to); }
                    for (var n = lane; n < Breaks.Length; n += lanes)
                    {
                        var b = Breaks[n]; var path = Path.Combine(home, "src", b.File); var before = File.ReadAllText(path); if (!before.Contains(b.Find)) { bad.Add("nothing to break in " + b.File + ": " + b.Find); continue; }
                        File.WriteAllText(path, before.Replace(b.Find, b.Put)); var (code, text) = Go("dotnet", $"build \"{Path.Combine(home, "tests", "Bench.csproj")}\" -v q --nologo -m:1 -p:Repo=\"{repo}\"");
                        if (code != 0) bad.Add("does not build when broken: " + b.Check + " " + text.Split('\n').FirstOrDefault(l => l.Contains("error")));
                        else
                        {
                            (code, text) = Go(Path.Combine(home, "tests", "bin", "Debug", "net10.0-windows10.0.19041.0", "RedlineBench.exe"), "");
                            if (code == 0 || !text.Split('\n').Any(l => l.StartsWith("FAIL " + b.Check))) bad.Add("not noticed: " + b.Check + " | " + text.Trim().Replace("\n", " / "));
                        }
                        File.WriteAllText(path, before);
                    }
                });
            }
            finally { try { Directory.Delete(place, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine("Left behind: " + place); } }
            foreach (var b in bad) Console.WriteLine("SELFTEST " + b);
            Console.WriteLine(bad.IsEmpty ? $"Selftest passed: all {Breaks.Length} breaks were noticed" : $"Selftest failed: {bad.Count} of {Breaks.Length}");
            return bad.IsEmpty ? 0 : 1;
        }
    }
}
