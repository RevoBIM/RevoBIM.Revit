using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.Pdf;
using RevoBIM.Redline.UI;

namespace RevoBIM.Redline.Tests
{
    /// <summary>The drafting commands, ortho and polar, and the comments list.</summary>
    static partial class Checks
    {
        static Markup Of(MarkKind k, params double[] v) => new() { Kind = k, Points = v.Chunk(2).Select(p => new Point(p[0], p[1])).ToArray() };
        static bool At_(Markup? m, params double[] v) => m != null && m.Points.Length * 2 == v.Length && m.Points.Zip(v.Chunk(2)).All(x => Math.Abs(x.First.X - x.Second[0]) < 0.01 && Math.Abs(x.First.Y - x.Second[1]) < 0.01);
        static string Where_(Markup? m) => m == null ? "nothing" : m.Kind + " " + string.Join(" ", m.Points.Select(p => $"{p.X:0.0},{p.Y:0.0}"));

        static void Drafts()
        {
            Point O = new(0, 0); var box = Of(MarkKind.Rectangle, 10, 0, 30, 10); var line = Of(MarkKind.Line, 0, 0, 100, 0);
            var turned = MarkModify.Rotate(box, O, Math.PI / 2); Is("a box turned square stays a box", turned.Kind == MarkKind.Rectangle && At_(turned, -10, 10, 0, 30), Where_(turned)); var slant = MarkModify.Rotate(box, O, Math.PI / 6); Is("a box turned further becomes a polygon", slant is { Kind: MarkKind.Polygon, Points.Length: 4 } && slant.Id == box.Id && Math.Abs((slant.Points[1] - slant.Points[0]).Length - 20) < 0.01, Where_(slant));
            var words = Of(MarkKind.Text, 0, 0, 40, 20) with { Size = 10, Words = "a" }; Is("words are not turned", At_(MarkModify.Rotate(words, O, Math.PI), -40, -20, 0, 0)); Is("scaling scales the letters too", MarkModify.Scale(words, O, 2) is { Size: 20 } big && At_(big, 0, 0, 80, 40)); Is("mirroring goes across the line", At_(MarkModify.Mirror(line, new Point(0, 10), new Point(5, 10)), 0, 20, 100, 20));

            Markup a = Of(MarkKind.Line, 30, -10, 30, 10), b = Of(MarkKind.Line, 60, -10, 60, 10); var cut = MarkModify.Trim(line, [a, b], new Point(45, 1)); Is("trim takes out the part between", cut?.Count == 2 && At_(cut[0], 0, 0, 30, 0) && At_(cut[1], 60, 0, 100, 0) && cut[0].Id == line.Id && cut[1].Id != line.Id, string.Join(" + ", cut?.Select(Where_) ?? []));
            cut = MarkModify.Trim(line, [a, b], new Point(90, 0)); Is("trim takes off an end", cut?.Count == 1 && At_(cut[0], 0, 0, 60, 0)); Is("trim needs something that crosses", MarkModify.Trim(line, [Of(MarkKind.Line, 30, 5, 30, 10)], new Point(45, 0)) == null);
            cut = MarkModify.Trim(Of(MarkKind.Rectangle, 0, 0, 100, 50), [Of(MarkKind.Line, 40, -10, 40, 10), Of(MarkKind.Line, 60, -10, 60, 10)], new Point(50, 0)); Is("a trimmed box opens there", cut?.Count == 1 && cut[0].Kind == MarkKind.Polyline && At_(cut[0], 60, 0, 100, 0, 100, 50, 0, 50, 0, 0, 40, 0), Where_(cut?[0]));
            Is("extend reaches the first in its way", At_(MarkModify.Extend(Of(MarkKind.Line, 0, 0, 10, 0), [b, a], new Point(9, 0)), 0, 0, 30, 0)); Is("extend needs something in its way", MarkModify.Extend(line, [a], new Point(99, 0)) == null);

            var bent = Of(MarkKind.Polyline, 0, 0, 100, 0, 100, 100); Is("offset keeps its corners", At_(MarkModify.Offset(bent, new Point(50, 5), 10), 0, 10, 90, 10, 90, 100), Where_(MarkModify.Offset(bent, new Point(50, 5), 10))); Is("offset goes to the side picked", At_(MarkModify.Offset(bent, new Point(50, -5), 10), 0, -10, 110, -10, 110, 100)); Is("offset goes through the point when no distance is typed", At_(MarkModify.Offset(line, new Point(50, 7), null), 0, 7, 100, 7));
            Is("a box offsets in and out", At_(MarkModify.Offset(box, new Point(20, 1), 2), 12, 2, 28, 8) && At_(MarkModify.Offset(box, new Point(20, -1), 2), 8, -2, 32, 12)); var square = Of(MarkKind.Polygon, 0, 0, 40, 0, 40, 40, 0, 40); Is("an offset that would turn inside out is refused", At_(MarkModify.Offset(square, new Point(20, 1), 5), 5, 5, 35, 5, 35, 35, 5, 35) && MarkModify.Offset(square, new Point(20, 1), 25) == null && MarkModify.Offset(box, new Point(20, 1), 6) == null);
            var joined = MarkModify.Join([line, Of(MarkKind.Line, 100, 100, 100, 1)], 4); Is("lines that meet are joined", joined?.Kind == MarkKind.Polyline && At_(joined, 0, 0, 100, 0, 100, 100), Where_(joined)); Is("lines that close make a polygon", MarkModify.Join([line, Of(MarkKind.Polyline, 100, 0, 50, 80, 0, 0)], 4) is { Kind: MarkKind.Polygon, Points.Length: 3 }); Is("lines apart are not joined", MarkModify.Join([line, a], 4) == null);

            var held = MarkModify.Steer(O, new Point(50, 8), 90, 360, out _); Is("ortho goes straight across or up", (held - new Point(50, 0)).Length < 0.01 && (MarkModify.Steer(O, new Point(-8, 50), 90, 360, out _) - new Point(0, 50)).Length < 0.01); var near = MarkModify.Steer(O, new Point(50, 49), 45, 4, out var on); var far = MarkModify.Steer(O, new Point(50, 20), 45, 4, out var off); Is("polar catches only when near", on && Math.Abs(near.X - near.Y) < 0.01 && !off && far == new Point(50, 20));
            Is("typed distances are read", MarkModify.Typed("50") is { A: 50, B: null } && MarkModify.Typed("50.5<30") is { A: 50.5, B: 30, How: '<' } && MarkModify.Typed("-3,4") is { A: -3, B: 4, How: ',' } && new[] { "", "5<", "a", "1,2,3", "1e9", "." }.All(s => MarkModify.Typed(s) == null));
        }

        /// <summary>Notes from two people: a square with a reply and a status, and a circle.</summary>
        static byte[] Talked() => Sheet(0, "/Annots[5 0 R 6 0 R 7 0 R 8 0 R]",
            "<</Type/Annot/Subtype/Square/Rect[60 60 90 90]/T(Ana)/Contents(Move duct)/C[0 1 0]/BS<</W 4>>/M(D:20261216143000+13'00')>>", "<</Type/Annot/Subtype/Text/Rect[60 60 70 70]/T(Ben)/Contents(Agreed)/F 2/IRT 5 0 R/M(D:20261217090000Z)>>",
            "<</Type/Annot/Subtype/Text/Rect[60 60 70 70]/T(Ben)/StateModel(Review)/State(Accepted)/F 2/IRT 6 0 R/M(D:20261218090000Z)>>", "<</Type/Annot/Subtype/Circle/Rect[160 60 190 90]/T(Ben)/RC(<body><p>Too &amp; low</p></body>)/C[1 0 0]/BS<</W 4>>>>");

        static void Talk()
        {
            Is("PDF dates are read", Comments.Date("D:20261216143000+13'00'") == new DateTime(2026, 12, 16, 1, 30, 0, DateTimeKind.Utc).ToLocalTime() && Comments.Date("D:20261216143000Z") == new DateTime(2026, 12, 16, 14, 30, 0, DateTimeKind.Utc).ToLocalTime() && Comments.Date("D:20261216") == new DateTime(2026, 12, 16) && Comments.Date("D:2026") == new DateTime(2026, 1, 1) && new[] { "", "D:", "yesterday", "D:20261399" }.All(s => Comments.Date(s) == null));
            var path = Path.Combine(AppInfo.Home, "talked.pdf"); File.WriteAllBytes(path, Talked()); using var doc = new PdfReview(path); var found = doc.ReadMarkups(); var one = found.Others.FirstOrDefault();
            Is("a reply and a status go with their comment", found.Others.Count == 2 && one is { Author: "Ana", Status: "Accepted", Replies.Count: 1 } && one.Replies[0] is { Author: "Ben", Words: "Agreed" } && one.When != null, found.Others.Count + " " + one?.Status); Is("formatted words are read", found.Others[^1].Comment == "Too & low", found.Others[^1].Comment);

            var today = new DateTime(2026, 12, 26, 12, 0, 0); Comment C(string who, int page, DateTime? when, string words = "") => new(null, null, page, "Cloud", who, words, when, "", []); Comment[] all = [C("ben", 2, today.AddHours(-1)), C("Ana", 0, today.AddDays(-1)), C("Ben ", 0, today.AddHours(-2)), C("", 1, null)]; string Names(string by) => string.Join("|", Comments.Group(all, by, today).Select(g => g.Name + g.Items.Count));
            Is("comments group by person", Names("person") == "Ana1|ben2|No name1" && Comments.Group(all, "person", today)[1].Items[0].Page == 2, Names("person")); Is("comments group by date, newest first", Names("date") == "Today2|Yesterday1|No date1", Names("date")); Is("comments group by page", Names("page") == "Page 12|Page 21|Page 31", Names("page")); Is("a formula in a comment stays words", Comments.Csv([C("Ana", 0, today, "=1+1\"x")]).Contains(",\"'=1+1\"\"x\","));

            var plain = doc.Draw(0, 0, 1, 0, 0, 840, 600); doc.HideOthers([(one!.Page, one.Index)]); var bare = doc.Draw(0, 0, 1, 0, 0, 840, 600); var other = found.Others[1]; var t = doc.Transform(0, 0); (byte R, byte G, byte B) Edge(Raster r, OtherMark m) { var p = t.ToView(m.Box.Left + 2, m.Box.Top + m.Box.Height / 2); return At(r, (int)p.X, (int)p.Y); }
            Is("a hidden comment is not drawn", Edge(plain, one).R < 100 && Edge(bare, one).R > 250 && Edge(bare, other).G < 100, $"{Show(Edge(plain, one))} {Show(Edge(bare, one))} {Show(Edge(bare, other))}"); var ours = OneOfEach(t, 0).Take(1).ToList(); using (var print = doc.With(ours)) Is("a hidden comment is not printed", Edge(print.Draw(0, 0, 1, 0, 0, 840, 600), one).R > 250);
            doc.SaveMarkups(ours, path); Is("a hidden comment stays in the file", PdfMarks.Read(File.ReadAllBytes(path)).Found.Others is { Count: 2 } kept && kept[0].Replies.Count == 1); doc.HideOthers([]); Is("a comment can be shown again", doc.Draw(0, 0, 1, 0, 0, 840, 600).Pixels.SequenceEqual(plain.Pixels));

            // Somebody answers one of ours in another program.
            byte[] answered; using (var pdf = PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(File.ReadAllBytes(path)), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify))
            {
                var list = (PdfSharp.Pdf.PdfArray)pdf.Pages[0].Elements["/Annots"].Real()!; var mine = list.Elements.Select(e => (PdfSharp.Pdf.PdfDictionary)e.Real()!).First(d => d.Elements.GetString("/NM") == ours[0].Id); var d = new PdfSharp.Pdf.PdfDictionary(pdf); d.Elements.SetName("/Type", "/Annot"); d.Elements.SetName("/Subtype", "/Text"); d.Elements.SetString("/T", "Cy"); d.Elements.SetString("/Contents", "Done"); d.Elements["/F"] = new PdfSharp.Pdf.PdfInteger(2); d.Elements["/Rect"] = mine.Elements["/Rect"].Real()!.Clone() is PdfSharp.Pdf.PdfItem r ? r : null!; d.Elements["/IRT"] = mine.Reference!; pdf.Internals.AddObject(d); list.Elements.Add(d.Reference!); using var to = new MemoryStream(); pdf.Save(to, false); answered = to.ToArray();
            }
            File.WriteAllBytes(path, answered); using var again = new PdfReview(path); var read = again.ReadMarkups(); again.SaveMarkups(read.Ours.Select(m => MarkEdit.Move(m, new Vector(9, 0))).ToList(), path); var after = PdfMarks.Read(File.ReadAllBytes(path)).Found; Is("a reply to one of ours is kept when it is moved", read.Replies.GetValueOrDefault(ours[0].Id)?.Count == 1 && after.Replies.GetValueOrDefault(ours[0].Id) is [{ Author: "Cy", Words: "Done" }], after.Replies.Count + " after");
            again.SaveMarkups([], path); Is("a reply to one that was deleted is still listed", PdfMarks.Read(File.ReadAllBytes(path)).Found.Others.Any(o => o.Comment == "Done"));
        }

        static void DraftsInWindow()
        {
            var path = Path.Combine(AppInfo.Home, "drafts.pdf"); File.WriteAllBytes(path, Talked()); var m = Offscreen("light", out var settings); settings["paper"] = "original"; m.Repaper(); var c = m.Canvas; m.AskSave = n => Answer.Leave;
            void Key_(Key k) { m.W.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(m.W), 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent }); }
            void Two(string keys) { foreach (var k in keys) Key_(Key.A + (k - 'A')); }
            Point S(double x, double y) { var q = c.Tab!.Doc.Transform(0, c.Tab.Turn).ToPage(x, y); return c.ToScreen(new Point(q.X, q.Y)); } Point V(Point p) { var q = c.Tab!.Doc.Transform(0, 0).ToView(p.X, p.Y); return new Point(q.X, q.Y); }
            void Click(double x, double y) { c.Drag(S(x, y)); c.Press(S(x, y), 1); c.Release(S(x, y)); } string Ends(Markup k) => string.Join(" ", k.Points.Select(p => { var v = V(p); return $"{v.X:0},{v.Y:0}"; }));
            try
            {
                var open = m.Open([path]); Pump(() => open.IsCompleted && c.Tab is { CanMark: true } && c.Complete); var t = c.Tab!; Markup Last() => t.Marks.Now[^1]; c.Change(v => v.SetFit(FitMode.Page)); Pump(() => c.Complete, 5000);
                Key_(Key.F8); Two("LI"); Click(300, 100); Click(500, 120); Is("F8 draws a line straight across", c.Ortho && settings["ortho"] == "1" && Ends(Last()) == "300,100 500,100", Ends(Last()));
                Two("LI"); Click(300, 200); c.Drag(S(330, 201)); Key_(Key.D5); Key_(Key.D0); Is("the prompt says what is typed", c.Prompt.Contains("> 50") && m.W.Get<Border>("CanvasHost").IsVisible, c.Prompt); Key_(Key.Enter); Is("a typed length is mm on paper", Math.Abs((Last().Points[1] - Last().Points[0]).Length - 50 / 25.4 * 72) < 0.01 && t.Marks.Now.Count == 2, Ends(Last()));
                Key_(Key.F10); Is("Polar takes over from Ortho", c.Polar && !c.Ortho && settings["ortho"] == "0"); Two("LI"); Click(300, 300); Click(400, 397); var bent = V(Last().Points[1]) - V(Last().Points[0]); Is("Polar catches 45 degrees", Math.Abs(bent.X - bent.Y) < 0.01 && bent.X > 90, Ends(Last())); Key_(Key.F10);

                var first = t.Marks.Now[0]; c.Pick(first.Id); Two("MV"); Is("MV starts Move", c.Doing == Modify.Move && c.Prompt.Contains("base point"), c.Prompt); Click(100, 500); Click(130, 520); Is("Move goes from the base point to the second", c.Doing == null && Ends(t.Marks.Now[0]) == "330,120 530,120" && t.Picked.Contains(first.Id), Ends(t.Marks.Now[0])); m.Back(true);
                c.Start(Modify.Copy); Click(100, 500); Click(100, 540); Click(100, 580); Is("Copy goes on until Escape", t.Marks.Now.Count == 5 && c.Doing == Modify.Copy && Ends(Last()) == "300,180 500,180", Ends(Last())); Key_(Key.Escape); Is("Escape ends a command", c.Doing == null && c.Prompt == ""); m.Back(true); m.Back(true);
                c.Pick(first.Id); c.Start(Modify.Rotate); Click(300, 100); Key_(Key.D9); Key_(Key.D0); Key_(Key.Enter); Is("a typed angle turns anticlockwise", Ends(t.Marks.Now[0]) == "300,100 300,-100", Ends(t.Marks.Now[0])); m.Back(true); c.Pick(first.Id); c.Start(Modify.Scale); Click(300, 100); Key_(Key.OemPeriod); Key_(Key.D5); Key_(Key.Enter); Is("a typed scale is used", Ends(t.Marks.Now[0]) == "300,100 400,100", Ends(t.Marks.Now[0])); m.Back(true);
                c.Pick(); c.Now(); Two("LI"); Click(400, 50); Click(400, 150); c.Now(); var before = t.Marks.Now.Count; c.Start(Modify.Trim); Click(450, 100); Is("Trim cuts what is clicked", t.Marks.Now.Count == before && Ends(t.Marks.Now[0]) == "300,100 400,100" && c.Doing == Modify.Trim, Ends(t.Marks.Now[0])); Key_(Key.Escape); m.Back(true);
                c.Pick(); c.Now(); c.Start(Modify.Move); c.Press(S(280, 40), 1); c.Drag(S(450, 160)); c.Release(S(450, 160)); Is("a box to the right takes what is wholly inside", t.Picked.Count == 1, t.Picked.Count.ToString()); Key_(Key.Escape); c.Pick(); c.Start(Modify.Move); c.Press(S(450, 160), 1); c.Drag(S(390, 90)); c.Release(S(390, 90)); Is("a box to the left takes what it touches", t.Picked.Count == 2, t.Picked.Count.ToString()); Key_(Key.Escape);

                m.Side("Markups"); var list = m.W.Get<ListBox>("MarkupRows"); var rows = list.Items.Cast<CommentRow>().ToList(); Is("the comments are grouped by person", rows.Where(r => r.IsGroup).Select(r => r.Title).Contains("Ana") && rows.Count(r => !r.IsGroup) == t.Marks.Now.Count + 2 && rows.Any(r => r.Replies.Contains("Agreed") && r.Below.Contains("Accepted")), string.Join("|", rows.Select(r => r.Title)));
                var mine = rows.First(r => r.IsGroup && r.Items[0].Id != null); mine.On = false; c.Now(); Is("a person can be switched off", t.HiddenOurs.Count == t.Marks.Now.Count && mine.On == false && !c.Press(S(350, 100), 1)); rows.First(r => r.Id == first.Id).On = true; Is("one can be switched on again", mine.On == null && t.HiddenOurs.Count == t.Marks.Now.Count - 1);
                var look = t.Doc.Look; rows.First(r => r.IsGroup && r.Title == "Ana").On = false; Pump(() => t.HiddenNow.Count == 1, 5000); Is("another program's can be switched off", t.HiddenNow.Count == 1 && t.Doc.Look > look); Is("hiding changes nothing to save", !t.Marks.Now.Any(k => k.Page != 0) && File.ReadAllBytes(path).SequenceEqual(Talked()));
                rows.First(r => r.Items[0].Other?.Author == "Ana" && !r.IsGroup); m.Turn(rows.SelectMany(r => r.Items).ToList(), true); Pump(() => t.HiddenNow.Count == 0, 5000); Is("all can be shown again", t.HiddenOurs.Count == 0 && t.HiddenNow.Count == 0);
            }
            finally { m.AskSave = n => Answer.Leave; m.W.Close(); Pump(() => !m.W.IsVisible, 3000); }
        }
    }
}
