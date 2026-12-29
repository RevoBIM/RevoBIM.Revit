using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.Pdf;
using RevoBIM.Redline.UI;

namespace RevoBIM.Redline.Tests
{
    /// <summary>Drawing tools: shapes, saving into a PDF and reading back, undo, and the tools in the real window.</summary>
    static partial class Checks
    {
        static readonly MarkKind[] Kinds = Enum.GetValues<MarkKind>();
        const string Letters = "/Font<</F<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>>>";

        /// <summary>One of each kind, laid out on an 840 x 600 page as seen.</summary>
        static List<Markup> OneOfEach(PageTransform t, int rotate)
        {
            Point P(double x, double y) { var q = t.ToPage(x, y); return new Point(q.X, q.Y); } var list = new List<Markup>();
            foreach (var k in Kinds)
            {
                var i = (int)k; double x = 40 + i % 4 * 200, y = 50 + i / 4 * 180; Point a = P(x, y), b = P(x + 130, y + 90);
                Point[] points = k switch { MarkKind.Callout => [P(x, y + 130), a, b], MarkKind.Cloud or MarkKind.Polygon => [a, P(x + 130, y), b, P(x + 20, y + 100)], MarkKind.Polyline or MarkKind.Pen => [a, P(x + 60, y + 70), P(x + 90, y + 10), b], _ => [a, b] };
                var m = new Markup { Kind = k, Points = points, Width = k is MarkKind.Text or MarkKind.Highlight ? 0 : 3, Size = k == MarkKind.Cloud ? 8 : 16, Colour = new Rgb(0.8, 0.1, 0.1), Author = "Bench", Comment = "note (" + i + ")", Words = k is MarkKind.Text or MarkKind.Callout ? "Move riser\nto grid B" : "", Opacity = k == MarkKind.Highlight ? 0.4 : 1, Fill = k == MarkKind.Rectangle ? new Rgb(0.6, 0.7, 1) : k == MarkKind.Callout ? new Rgb(1, 1, 1) : null };
                list.Add(Shape.Fitted(m, rotate));
            }
            return list;
        }

        static bool Same(Markup a, Markup b) => MarkJson.Write(a) == MarkJson.Write(b);

        static void Shapes()
        {
            var box = new Markup { Kind = MarkKind.Rectangle, Points = [new(100, 100), new(200, 180)] }; var shape = Shape.Of(box, 0); Is("an empty box is picked by its edge only", shape.Hit(new Point(101, 140), 2) && !shape.Hit(new Point(150, 140), 2)); Is("a filled box is picked anywhere inside", Shape.Of(box with { Fill = new Rgb(1, 1, 1) }, 0).Hit(new Point(150, 140), 2));
            var pulled = MarkEdit.Drag(box, 2, new Point(250, 260)); Is("a corner stretches against the opposite one", new Rect(pulled.Points[0], pulled.Points[1]) == new Rect(100, 100, 150, 160), string.Join(" ", pulled.Points)); Is("moving keeps the shape", MarkEdit.Move(box, new Vector(5, -5)).Points.SequenceEqual([new Point(105, 95), new Point(205, 175)]));
            Is("Shift gives 45 degree steps", (MarkEdit.Straight(new Point(0, 0), new Point(100, 8), false) - new Point(100, 0)).Length < 1 && MarkEdit.Straight(new Point(0, 0), new Point(100, 70), false) is var slope && Math.Abs(slope.X - slope.Y) < 0.01 && MarkEdit.Straight(new Point(0, 0), new Point(50, -30), true) == new Point(50, -50)); var line = Enumerable.Range(0, 200).Select(i => new Point(i, i < 100 ? 0 : i - 100)).ToList(); Is("a pen line keeps only the points that matter", MarkEdit.Thin(line, 0.1) is { Length: 3 } thin && thin[1].X is 99 or 100);
            var worst = ""; foreach (var s in new[] { "Move riser to grid B, 300 x 200 duct @ 2700 AFFL", "WWW iii lll MMM" }) { var real = new FormattedText(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Arial"), 100, Brushes.Black, 1).WidthIncludingTrailingWhitespace; if (Math.Abs(Lettering.Width(s, 100) / real - 1) > 0.01) worst += $" {Lettering.Width(s, 100):0} for {real:0}"; } for (var ch = ' '; ch <= '~'; ch++) { var real = new FormattedText("|" + ch + "|", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Arial"), 100, Brushes.Black, 1).WidthIncludingTrailingWhitespace; if (Math.Abs(Lettering.Width("|" + ch + "|", 100) - real) > 1) worst += $" {ch}"; } Is("the letter widths are right", worst == "", worst);
            var lines = Lettering.Wrap("one two three Supercalifragilistic\n\nend", 10, 60); Is("words wrap inside the box", lines.All(l => Lettering.Width(l, 10) <= 60) && string.Concat(lines).Replace(" ", "") == "onetwothreeSupercalifragilisticend" && lines[^2] == "", string.Join("|", lines)); Is("letters a PDF can't hold are told", Lettering.Missing("5 \u20ac \u2264 3\u00b0") == "\u2264");

            var marks = new MarkList(); marks.Begin([box]); var second = box with { Id = "b" }; marks.Add(second); marks.Swap("Move", [MarkEdit.Move(box, new Vector(1, 1))]); marks.Remove(["b"]); Is("each step can be undone", marks.Now.Count == 1 && marks.Undo() == "Delete" && marks.Now.Count == 2 && marks.Undo() == "Move" && ReferenceEquals(marks.Now[0], box) && marks.Undo() != null && marks.Undo() == null);
            Is("undoing to what was saved counts as saved", !marks.Dirty && marks.Redo() != null && marks.Dirty); marks.Undo(); marks.Add(second); Is("a new step ends redo", marks.CanRedo == null);
            var good = MarkJson.Write(box); Is("a damaged markup is refused", MarkJson.Read(good) != null && new[] { "", "{}", "null", good.Replace("\"P\":[100,", "\"P\":["), good.Replace("Rectangle", "Teapot"), good.Replace("\"W\":2", "\"W\":-2"), good.Replace("\"O\":1", "\"O\":7"), good.Replace("[100,", "[1e300,") }.All(s => MarkJson.Read(s) == null));
        }

        static byte[] Sheet(int turn, string more = "", params string[] objects) => TinyPdf.Page(turn % 180 == 0 ? "0 0 900 700" : "0 0 700 900", "0 0 1 rg 300 300 20 20 re f BT /F 20 Tf 200 200 Td (Riser) Tj ET", $"/CropBox[{(turn % 180 == 0 ? "30 50 870 650" : "50 30 650 870")}]/Rotate {turn}" + more, Letters, objects);

        static void Saving()
        {
            foreach (var turn in new[] { 0, 90, 180, 270 })
            {
                var path = Path.Combine(AppInfo.Home, "marks-" + turn + ".pdf"); File.WriteAllBytes(path, Sheet(turn, "/Annots[5 0 R]", "<</Type/Annot/Subtype/Square/Rect[60 60 90 90]/T(Someone)/Contents(Theirs)/C[0 1 0]>>")); var before = File.ReadAllBytes(path); List<Markup> marks;
                using (var doc = new PdfReview(path))
                {
                    marks = OneOfEach(doc.Transform(0, 0), turn); var found = doc.ReadMarkups(); Is("another program's markup is listed at " + turn, found.Ours.Count == 0 && found.Others.Count == 1 && found.Others[0] is { Author: "Someone", Comment: "Theirs" }); doc.SaveMarkups(marks, path);
                    using var print = doc.With(marks.Take(1).ToList()); var a = doc.Draw(0, 0, 1, 0, 0, 840, 600); var b = print.Draw(0, 0, 1, 0, 0, 840, 600); if (turn == 0) Is("a print has the markups the window draws itself", !a.Pixels.SequenceEqual(b.Pixels) && File.ReadAllBytes(path).Length > before.Length);
                }
                using var again = new PdfReview(path); var plain = again.Draw(0, 0, 1, 0, 0, 840, 600); var back = again.ReadMarkups(); var bare = again.Draw(0, 0, 1, 0, 0, 840, 600);
                Is("markups come back as they were at " + turn, back.Ours.Count == marks.Count && back.Ours.Zip(marks).All(x => Same(x.First, x.Second)) && back.Others.Count == 1, back.Ours.Count + " back"); Is("they are taken out of the picture at " + turn, !plain.Pixels.SequenceEqual(bare.Pixels) && again.Look == 1);
                again.SaveMarkups([], path); using var f = new PdfFile(path); using var old = new PdfFile(before); Is("saving with none leaves the drawing as it was at " + turn, f.Annotations(0).Count == 1 && f.RenderWhole(0, 1).Pixels.SequenceEqual(old.RenderWhole(0, 1).Pixels) && f.Text(0) == old.Text(0));
            }
        }

        static void Safe()
        {
            var path = Path.Combine(AppInfo.Home, "safe drawing.pdf"); File.WriteAllBytes(path, Sheet(0)); var first = File.ReadAllBytes(path); using var doc = new PdfReview(path); Is("nothing is saved before the file has been read", Throws<InvalidOperationException>(() => doc.SaveMarkups([], path)));
            doc.ReadMarkups(); var marks = OneOfEach(doc.Transform(0, 0), 0); doc.SaveMarkups(marks, path); var folder = Path.Combine(AppInfo.Home, "Redline", "Backups"); var kept = Directory.GetFiles(folder, "safe drawing *.pdf"); Is("the file as it was is kept", kept.Length == 1 && File.ReadAllBytes(kept[0]).SequenceEqual(first)); Is("no part file is left", Directory.GetFiles(AppInfo.Home, "*.redline-part").Length == 0);
            var ours = File.ReadAllBytes(path); File.WriteAllBytes(path, [.. ours, 10]); Is("a file changed by someone else is not overwritten", Throws<IOException>(() => doc.SaveMarkups([], path)) && File.ReadAllBytes(path).Length == ours.Length + 1);
            Is("a save that lost a markup is stopped", Throws<InvalidDataException>(() => PdfMarks.Check(first, PdfMarks.With(first, marks.Skip(1).ToList()), marks))); Is("a save that changed the drawing is stopped", Throws<InvalidDataException>(() => PdfMarks.Check(first, PdfMarks.With(TinyPdf.Page("0 0 900 700", "300 300 20 20 re f BT /F 20 Tf 200 200 Td (Riser) Tj ET", "/CropBox[30 50 870 650]/Rotate 0", Letters), marks), marks)));

            using (var pdf = PdfReader.Open(new MemoryStream(ours), PdfDocumentOpenMode.Modify))
            {
                var d = (PdfDictionary)((PdfArray)pdf.Pages[0].Elements["/Annots"]!).Elements[0].Real()!; var r = PdfItems.Numbers(d.Elements["/Rect"]); d.Elements["/Rect"] = new PdfArray(pdf, r.Select(v => (PdfItem)new PdfReal(v + 20)).ToArray()); using var to = new MemoryStream(); pdf.Save(to, false);
                var (found, without) = PdfMarks.Read(to.ToArray()); Is("one that another program moved is left as it drew it", found.Ours.Count == marks.Count - 1 && found.Others.Count == 1 && without != null && PdfMarks.Read(without).Found.Others.Count == 1);
            }

            byte[] signed; using (var pdf = PdfReader.Open(new MemoryStream(first), PdfDocumentOpenMode.Modify))
            {
                var value = new PdfDictionary(pdf); value.Elements.SetName("/Type", "/Sig"); value.Elements.SetName("/Filter", "/Adobe.PPKLite"); pdf.Internals.AddObject(value); var field = new PdfDictionary(pdf); field.Elements.SetName("/FT", "/Sig"); field.Elements.SetString("/T", "Signed"); field.Elements["/V"] = value.Reference!; pdf.Internals.AddObject(field);
                var form = new PdfDictionary(pdf); form.Elements["/Fields"] = new PdfArray(pdf, field.Reference!); pdf.Internals.Catalog.Elements["/AcroForm"] = form; using var to = new MemoryStream(); pdf.Save(to, false); signed = to.ToArray();
            }
            var own = Path.Combine(AppInfo.Home, "signed.pdf"); File.WriteAllBytes(own, signed); using var s = new PdfReview(own); s.ReadMarkups(); Is("a signed drawing is only saved as a copy", Throws<InvalidOperationException>(() => s.SaveMarkups(marks, own)) && File.ReadAllBytes(own).SequenceEqual(signed) && !Throws<Exception>(() => s.SaveMarkups(marks, own.Replace("signed", "signed copy"))));
        }

        static void Painters()
        {
            Is("every engine loads", PdfPainter.Count == Math.Clamp(Environment.ProcessorCount / 3, 1, 6), PdfPainter.Count.ToString()); var path = Path.Combine(AppInfo.Home, "painters.pdf"); File.WriteAllBytes(path, Sheet(90)); var doc = new PdfReview(path); using var one = new PdfFile(path); var whole = one.RenderWhole(0, 2); var bad = 0;
            Parallel.For(0, 200, i => { int x = i % 8 * 200, y = i / 8 % 6 * 200; var t = doc.Draw(0, 0, 2, x, y, 200, 200); for (var n = 0; n < 200 * 200; n += 7) { int px = x + n % 200, py = y + n / 200; if (px < whole.Width && py < whole.Height && At(t, n % 200, n / 200) != At(whole, px, py)) { System.Threading.Interlocked.Increment(ref bad); break; } } }); Is("tiles drawn side by side are the same", bad == 0, bad + " differ");
            var odd = 0; var going = Task.Run(() => Parallel.For(0, 400, i => { try { doc.Draw(0, 0, 2, 0, 0, 200, 200); } catch (ObjectDisposedException) { } catch (Exception) { System.Threading.Interlocked.Increment(ref odd); } })); System.Threading.Thread.Sleep(15); doc.Dispose(); var after = false; try { doc.Draw(0, 0, 2, 0, 0, 200, 200); } catch (ObjectDisposedException) { after = true; } catch (Exception) { } Is("closing while tiles are drawn is safe", going.Wait(20000) && odd == 0 && after, odd + " odd errors");
        }

        static void Ways()
        {
            var a = new Viewport(); a.SetPage(new Size(1000, 500)); a.SetView(800, 600); var b = a.Copy(); b.ZoomAt(300, 200, 4); double px = (300 - a.X) / a.Zoom, worst = 0; var steps = 0; while (a.Zoom != b.Zoom && steps++ < 500) { a.Toward(b, 0.3); worst = Math.Max(worst, Math.Abs(px * a.Zoom + a.X - 300)); }
            Is("a glide keeps the point under the cursor still", worst < 0.5 && steps is > 5 and < 100, $"{worst:0.00} after {steps}"); Is("a glide ends exactly where it was going", a.Zoom == b.Zoom && a.X == b.X && a.Y == b.Y);
        }

        /// <summary>The share of ink in a that has none near it in b.</summary>
        static double Lost(Func<int, int, bool> a, Func<int, int, bool> b, int w, int h) { int ink = 0, lost = 0; for (var y = 8; y < h - 8; y++) for (var x = 8; x < w - 8; x++) if (a(x, y)) { ink++; var near = false; for (var dy = -2; dy <= 2 && !near; dy++) for (var dx = -2; dx <= 2 && !near; dx++) near = b(x + dx, y + dy); if (!near) lost++; } return ink == 0 ? 1 : (double)lost / ink; }

        static void ToolsInWindow()
        {
            var path = Path.Combine(AppInfo.Home, "tools.pdf"); File.WriteAllBytes(path, Sheet(90)); var m = Offscreen("dark", out var settings); settings["paper"] = "original"; m.Repaper(); var c = m.Canvas;
            void Key_(Key k) => m.W.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(m.W), 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            void Two(string keys) { foreach (var k in keys) Key_(Key.A + (k - 'A')); }
            Point S(double x, double y) { var q = c.Tab!.Doc.Transform(0, c.Tab.Turn).ToPage(x, y); return c.ToScreen(new Point(q.X, q.Y)); }
            void Line(params (double X, double Y)[] p) { c.Press(S(p[0].X, p[0].Y), 1); foreach (var q in p.Skip(1)) c.Drag(S(q.X, q.Y)); c.Release(S(p[^1].X, p[^1].Y)); }
            void Click(double x, double y, int clicks = 1) { c.Drag(S(x, y)); c.Press(S(x, y), clicks); c.Release(S(x, y)); }
            try
            {
                var open = m.Open([path]); Pump(() => open.IsCompleted && c.Tab is { CanMark: true } && c.Complete); var t = c.Tab!; Markup Last() => t.Marks.Now[^1];
                Two("RC"); Line((100, 100), (150, 140), (250, 200)); c.Now(); Is("RC draws a cloud by dragging a box", t.Marks.Now.Count == 1 && Last() is { Kind: MarkKind.Cloud, Points.Length: 4 } && c.Tool == null && t.Picked.Contains(Last().Id)); Is("the drawing is marked as not saved", m.W.Get<StackPanel>("Tabs").Children.Count == 1 && t.Marks.Dirty);
                Two("PC"); Click(400, 100); Click(500, 100); Click(500, 180); Click(420, 200); Click(420, 200, 2); Is("a cloud can be clicked corner by corner", Last() is { Kind: MarkKind.Cloud, Points.Length: 4 } && t.Marks.Now.Count == 2, Last().Points.Length + " corners");
                Two("AR"); Click(300, 300); Click(380, 350); Is("two clicks make an arrow", Last().Kind == MarkKind.Arrow && t.Marks.Now.Count == 3); Two("PN"); Line((600, 100), (620, 130), (650, 90), (700, 140)); Is("the pen draws", Last() is { Kind: MarkKind.Pen, Points.Length: 4 }, Last().Points.Length + " points");
                Two("PG"); Click(10, 10); Key_(Key.Escape); Is("Escape forgets what is half drawn", t.Marks.Now.Count == 4 && !c.Busy && c.Tool != null); Key_(Key.Escape); Is("Escape again goes back to Select", c.Tool == null);

                c.Pick(); c.Now(); var cloud = t.Marks.Now[0]; Line((100, 150), (120, 170), (130, 180)); var moved = t.Marks.Now[0]; var by = c.Tab!.Doc.Transform(0, 0); var at = by.ToView(moved.Points[0].X, moved.Points[0].Y); var was = by.ToView(cloud.Points[0].X, cloud.Points[0].Y); Is("dragging a markup moves it", Math.Abs(at.X - was.X - 30) < 0.5 && Math.Abs(at.Y - was.Y - 30) < 0.5 && moved.Id == cloud.Id, $"{at.X - was.X:0.0} {at.Y - was.Y:0.0}");
                Is("empty paper is left for panning", !c.Press(S(700, 400), 1) && t.Picked.Count == 0); m.Back(true); Is("undo puts it back", t.Marks.Now[0].Points.SequenceEqual(cloud.Points)); c.Pick(cloud.Id); Key_(Key.Delete); Is("Delete takes it off", t.Marks.Now.Count == 3); m.Back(true); m.Paste([cloud]); Is("a paste is a new one beside the first", t.Marks.Now.Count == 5 && Last().Id != cloud.Id && !Last().Points.SequenceEqual(cloud.Points));

                Two("TX"); Click(300, 420); Pump(() => false, 60); var box = Find(m.W.Get<Border>("CanvasHost")); Is("Text asks for words", box != null); if (box != null) box.Text = "Check level\nat grid C"; m.FinishWords(true); Is("the words are kept", Last() is { Kind: MarkKind.Text, Words: "Check level\nat grid C" }); c.Focus(); Two("TX"); Click(300, 500); Pump(() => false, 60); Is("Text asks again", Find(m.W.Get<Border>("CanvasHost")) != null); m.FinishWords(true); Is("no words make no markup", t.Marks.Now.Count == 6);

                var list = m.W.Get<ListBox>("MarkupRows"); Is("the list has them all", list.Items.Cast<CommentRow>().Count(r => !r.IsGroup) == 6 && list.Items.Cast<CommentRow>().Any(r => r.Title == "Check level\nat grid C")); t.Marks.Begin(OneOfEach(c.Tab.Doc.Transform(0, 0), 90)); c.Pick(); c.Again(); c.Change(v => v.SetFit(FitMode.Page)); Pump(() => c.Complete, 5000); c.Now(); c.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(c).DpiScaleX; var place = VisualTreeHelper.GetOffset(c); var seen = new RenderTargetBitmap((int)((c.ActualWidth + place.X) * dpi), (int)((c.ActualHeight + place.Y) * dpi), 96 * dpi, 96 * dpi, PixelFormats.Pbgra32); seen.Render(c); var pixels = new byte[seen.PixelWidth * seen.PixelHeight * 4]; seen.CopyPixels(pixels, seen.PixelWidth * 4, 0);
                using (var saved = new PdfFile(PdfMarks.With(File.ReadAllBytes(path), t.Marks.Now)))
                {
                    var r = saved.RenderWhole(0, t.View.Zoom * dpi); int ox = (int)Math.Round((t.View.X + place.X) * dpi), oy = (int)Math.Round((t.View.Y + place.Y) * dpi); bool Dark((byte R, byte G, byte B) p) => p.R < 235 || p.G < 200 || p.B < 200; bool Screen(int x, int y) { var i = ((y + oy) * seen.PixelWidth + x + ox) * 4; return i >= 0 && i + 2 < pixels.Length && Dark((pixels[i + 2], pixels[i + 1], pixels[i])); } bool File_(int x, int y) => Dark(At(r, x, y));
                    double gone = Lost(Screen, File_, r.Width, r.Height), extra = Lost(File_, Screen, r.Width, r.Height), shifted = Lost((x, y) => Screen(x - 5, y), File_, r.Width, r.Height); Is("a saved markup looks the same as on screen", gone < 0.005 && extra < 0.005 && shifted > 0.02, $"{gone:0.0000} {extra:0.0000}, moved 5 dots {shifted:0.000}");
                }
                m.NextPaper(); Pump(() => c.Complete, 5000); c.Now(); Is("dark paper leaves the saved colour alone", t.Marks.Now.All(x => x.Colour == new Rgb(0.8, 0.1, 0.1))); m.NextPaper(); m.NextPaper();

                Two("RT"); Line((600, 400), (700, 480)); m.Keep(); Is("unsaved markups go to the recovery file", Recovery.Read(path)?.Count == t.Marks.Now.Count); var asked = 0; m.AskSave = n => { asked++; return Answer.Cancel; }; m.Close(t); Is("Cancel keeps the drawing open", asked == 1 && m.Open_.Contains(t)); m.W.Close(); Pump(() => asked == 2, 3000); Is("closing the window asks too", asked == 2 && m.W.IsVisible);
                var saving = m.Save(t); Pump(() => saving.IsCompleted, 20000); Is("Save writes them into the PDF", saving.Result && !t.Marks.Dirty && PdfMarks.Read(File.ReadAllBytes(path)).Found.Ours.Count == t.Marks.Now.Count, m.W.Get<TextBlock>("Status").Text); Is("saving clears the recovery file", Recovery.Read(path) == null);
                Two("LI"); Line((50, 500), (200, 520)); var many = t.Marks.Now.Count; m.Keep(); Is("nothing was asked again", asked == 2); m.AskSave = n => Answer.Save; m.Close(t); Pump(() => m.Open_.Count == 0, 20000); Is("Save on closing saves", m.Open_.Count == 0 && PdfMarks.Read(File.ReadAllBytes(path)).Found.Ours.Count == many);

                Recovery.Write(path, OneOfEach(new PageTransform(50, 30, 650, 870, 90), 90).Take(2).ToList()); open = m.Open([path]); Pump(() => open.IsCompleted && c.Tab is { CanMark: true }); Is("markups lost in a crash are put back", c.Tab!.Marks.Now.Count == 2 && c.Tab.Marks.Dirty && c.Tab.Marks.CanUndo != null, c.Tab.Marks.Now.Count.ToString()); var size = new FileInfo(path).Length; m.AskSave = n => Answer.Leave; m.Close(c.Tab); Pump(() => m.Open_.Count == 0, 5000); Is("Don't save leaves the file and forgets them", new FileInfo(path).Length == size && Recovery.Read(path) == null);
            }
            finally { m.AskSave = n => Answer.Leave; m.W.Close(); Pump(() => !m.W.IsVisible, 3000); }

            static TextBox? Find(DependencyObject from) { for (var i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++) { var x = VisualTreeHelper.GetChild(from, i); if (x is TextBox { AcceptsReturn: true } t) return t; if (Find(x) is { } y) return y; } return null; }
        }

        /// <summary>Real drawings: a copy of each is marked, saved with all the checks, and read back.</summary>
        internal static void RealSaves(string samples, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(samples, "*.pdf")) try
            {
                var copy = Path.Combine(to, Path.GetFileNameWithoutExtension(file) + "_saved.pdf"); File.Copy(file, copy, true); using var doc = new PdfReview(copy); long Time(Action a) { var c = System.Diagnostics.Stopwatch.StartNew(); a(); return c.ElapsedMilliseconds; } MarksRead found = null!; var read = Time(() => found = doc.ReadMarkups());
                var turn = doc.Transform(0, 0); var list = OneOfEach(new PageTransform(0, 0, 840, 600, 0), 0).Select(o => Shape.Fitted(o with { Points = o.Points.Select(q => { var v = turn.ToPage(q.X, 600 - q.Y); return new Point(v.X, v.Y); }).ToArray() }, turn.Rotate)).ToList(); var saved = Time(() => doc.SaveMarkups([.. found.Ours, .. list], copy)); var back = PdfMarks.Read(File.ReadAllBytes(copy)).Found;
                Console.WriteLine($"{Path.GetFileName(file)}: {doc.PageCount} pages, {new FileInfo(file).Length / 1024} KB, {found.Others.Count} markups from other programs ({string.Join(", ", found.Others.Select(o => o.Kind).Distinct())}); read {read} ms, saved and checked {saved} ms, {new FileInfo(copy).Length / 1024} KB, back {back.Ours.Count} of {list.Count + found.Ours.Count} and {back.Others.Count} others");
                if (found.Others.Count > 0)
                {
                    Console.WriteLine("  by person: " + string.Join(", ", Comments.Group(Comments.All([], found.Others, found.Replies), "person", DateTime.Now).Select(g => $"{g.Items.Count}")) + "; by date: " + string.Join(", ", Comments.Group(Comments.All([], found.Others, found.Replies), "date", DateTime.Now).Select(g => $"{g.Name} {g.Items.Count}")) + $"; {found.Others.Count(o => o.Comment.Trim() != "")} with words, {found.Others.Count(o => o.Status != "")} with a status, {found.Others.Sum(o => o.Replies.Count)} replies");
                    var on = doc.Draw(0, 0, 0.5, 0, 0, 1200, 900); var hide = Time(() => doc.HideOthers(found.Others.Select(o => (o.Page, o.Index)).ToList())); var off = doc.Draw(0, 0, 0.5, 0, 0, 1200, 900); var show = Time(() => doc.HideOthers([])); var again = doc.Draw(0, 0, 0.5, 0, 0, 1200, 900); Console.WriteLine($"  hidden in {hide} ms, shown in {show} ms, picture changed {!on.Pixels.SequenceEqual(off.Pixels)}, back as it was {on.Pixels.SequenceEqual(again.Pixels)}");
                }
            }
            catch (Exception ex) { Console.WriteLine($"{Path.GetFileName(file)}: FAILED {ex.Message}"); }
        }

        /// <summary>Pictures of the tools on a real sheet.</summary>
        internal static void MarkPictures(string file, string to)
        {
            Directory.CreateDirectory(to); foreach (var theme in new[] { "dark", "light" })
            {
                var m = Offscreen(theme, out var s); s["info"] = "0"; s["panel"] = "230"; m.AskSave = n => Answer.Leave; m.W.Width = theme == "dark" ? 1400 : 1120; var open = m.Open([file]); Pump(() => open.IsCompleted && m.Canvas.Tab is { CanMark: true } && m.Canvas.Complete, 30000); var t = m.Canvas.Tab!; var turn = t.Doc.Transform(0, 0); var size = t.Doc.PageSize(0); var k = size.Width / 900; var one = OneOfEach(new PageTransform(0, 0, 840, 600, 0), 0);
                t.Marks.Do("x", one.Select(o => { var p = o.Points.Select(q => { var v = turn.ToPage(q.X * k + size.Width * 0.03, (600 - q.Y) * k * 0.9); return new Point(v.X, v.Y); }).ToArray(); return Shape.Fitted(o with { Points = p, Width = o.Width * k, Size = o.Size * k }, turn.Rotate); })); m.Side("Markups"); m.Canvas.Pick(t.Marks.Now[7].Id); m.Refreshed(); Pump(() => m.Canvas.Complete, 20000); Pump(() => false, 400); m.Hold("polar"); m.Canvas.Start(Modify.Copy); { var r = Shape.Of(t.Marks.Now[7], turn.Rotate).Bounds; var from = m.Canvas.ToScreen(r.TopLeft); m.Canvas.Press(from, 1); m.Canvas.Release(from); m.Canvas.Drag(from + new Vector(-120, 121)); } Pump(() => false, 300);
                Survey.Png(Picture(m.W), Path.Combine(to, $"tools_{theme}.png")); var ask = new AskWindow(m, s, "drawing.pdf"); ask.W.WindowStartupLocation = WindowStartupLocation.Manual; ask.W.Left = -20000; ask.W.ShowActivated = false; ask.W.Show(); Pump(() => false, 200); Survey.Png(Picture(ask.W), Path.Combine(to, $"ask_{theme}.png")); ask.W.Close(); m.W.Close(); Pump(() => !m.W.IsVisible, 3000);
            }
        }
    }
}
