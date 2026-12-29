using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.Pdf;
using RevoBIM.Redline.UI;

namespace RevoBIM.Redline.Tests
{
    /// <summary>Two-letter shortcuts, the side panel, clouds by radius, snips and what Windows is told.</summary>
    static partial class Checks
    {
        static Settings Fresh_(string name) { var p = Path.Combine(AppInfo.Home, name); File.Delete(p); return new Settings(p); }

        static void TwoLetters()
        {
            var used = Commands.All.Where(c => c.Keys != "").Select(c => c.Keys).ToList(); Is("no two commands share letters", used.Distinct().Count() == used.Count && used.All(k => k.Length == 2) && Commands.All.Select(c => c.Id).Distinct().Count() == Commands.All.Length);
            var s = Fresh_("keys.txt"); var k = new Shortcuts(s); var t = new DateTime(2026, 1, 1); Is("the letters asked for", k["canvas"] == "CA" && k["move"] == "MV" && k["copy"] == "CC");
            string? Type(string letters, double gap = 0.3) { string? got = null; foreach (var c in letters) { t = t.AddSeconds(gap); got = k.Press(c, t).Id; } k.Forget(); return got; }
            Is("two letters start a command", Type("MV") == "move" && Type("CC") == "copy"); Is("a wrong second letter starts again", Type("CMV") == "move"); Is("the first letter is forgotten after a while", Type("MV", 3) == null); Is("a letter that means nothing is left alone", !k.Press('Q', t).Used);
            Is("letters in use are refused by name", k.Set("arrow", "mv") == "MV is already Move." && k["arrow"] == "AR"); Is("one letter is refused", k.Set("arrow", "Q") != null && k.Set("arrow", "1A") != null); Is("letters can be changed", k.Set("arrow", "qq") == null && Type("QQ") == "arrow" && Type("AR") == null); Is("a command can have none", k.Set("pen", "") == null && Type("PN") == null);
            var again = new Shortcuts(new Settings(Path.Combine(AppInfo.Home, "keys.txt"))); Is("changed letters are kept", again["arrow"] == "QQ" && again["pen"] == "" && again["move"] == "MV"); s["keys"] = "arrow:MV,rubbish,pen:12"; Is("a damaged list gives letters to one command only", new Shortcuts(s) is var odd && odd["arrow"] == "MV" && odd["move"] == "" && odd["pen"] == "PN"); k.Usual(); Is("the usual ones come back", k["arrow"] == "AR" && s["keys"] == "");
            Is("a hot key is read", HotKey.Read("ctrl + shift+f") is { Code: 'F', Modifiers: 6 } h && h.ToString() == "Ctrl+Shift+F" && HotKey.Read("PrtSc") is { Code: 0x2C } && HotKey.Read("F9") is { Code: 0x78 }); Is("a hot key can't stop typing", HotKey.Read("F") == null && HotKey.Read("Shift+F") == null && HotKey.Read("") == null && HotKey.Read("Ctrl+") == null && HotKey.Read("Hyper+F") == null);

            Comment C(string who, int page, string kind, int day, string status) => new(null, null, page, kind, who, "", new DateTime(2026, 5, day), status, []); var all = new[] { C("Ana", 2, "Cloud", 1, "Accepted"), C("Bo", 0, "Text", 3, ""), C("Ana", 1, "Cloud", 2, "") }; string Groups(string by, string order) => string.Join(" ", Comments.Group(all, by, new DateTime(2026, 6, 1), order).Select(g => g.Name.Split(' ')[0] + ":" + string.Join("", g.Items.Select(c => c.Page))));
            Is("oldest first", Groups("person", "old") == "Ana:21 Bo:0" && Groups("date", "old") == "1:2 2:1 3:0", Groups("person", "old") + ", " + Groups("date", "old")); Is("in page order", Groups("person", "page") == "Ana:12 Bo:0" && Groups("date", "page") == "3:0 2:1 1:2", Groups("date", "page")); Is("grouped by type and status", Groups("kind", "new") == "Cloud:12 Text:0" && Groups("status", "new") == "No:01 Accepted:2", Groups("status", "new"));
        }

        /// <summary>A 60 x 40 picture: red, with a blue block at 10, 20 that is 20 x 10. At 144 dots to the inch it is 30 x 20 points.</summary>
        static byte[] Shot(double dpi = 144)
        {
            var p = new byte[60 * 40 * 4]; for (var y = 0; y < 40; y++) for (var x = 0; x < 60; x++) { var i = (y * 60 + x) * 4; var blue = x is >= 10 and < 30 && y is >= 20 and < 30; p[i] = (byte)(blue ? 255 : 0); p[i + 2] = (byte)(blue ? 0 : 255); p[i + 3] = 255; }
            var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(BitmapSource.Create(60, 40, dpi, dpi, PixelFormats.Bgra32, null, p, 240))); using var to = new MemoryStream(); e.Save(to); return to.ToArray();
        }

        static void SnipFiles()
        {
            Directory.CreateDirectory(Core.Snips.Folder); var shot = Path.Combine(Core.Snips.Folder, "Snip a.png"); File.WriteAllBytes(shot, Shot()); var path = SnipPdf.From(shot); Is("a snip becomes a PDF in its place", path.EndsWith("Snip a.pdf") && !File.Exists(shot)); File.WriteAllBytes(shot, Shot()); Is("a second one doesn't write over the first", SnipPdf.From(shot).EndsWith("Snip a (2).pdf")); var mine = Path.Combine(AppInfo.Home, "photo.png"); File.WriteAllBytes(mine, Shot()); SnipPdf.From(mine); Is("a picture from elsewhere is left where it is", File.Exists(mine)); Is("a damaged picture gives an error", Throws<InvalidDataException>(() => SnipPdf.Make([1, 2, 3])));
            using var doc = new PdfReview(path); Is("a snip has the size it had on screen", doc.Picture is { } r && Math.Abs(r.Width - 30) < 0.01 && Math.Abs(r.Height - 20) < 0.01 && Math.Abs(doc.Dots - 2) < 0.01, doc.Picture + ""); var shown = doc.Draw(0, 0, doc.Dots, 0, 0, 60, 40); var wrong = 0; for (var y = 0; y < 40; y++) for (var x = 0; x < 60; x++) if (At(shown, x, y) != (x is >= 10 and < 30 && y is >= 20 and < 30 ? ((byte)0, (byte)0, (byte)255) : ((byte)255, (byte)0, (byte)0))) wrong++; Is("every pixel of a snip is kept", wrong == 0, wrong + " wrong");
            var pic = doc.Picture!.Value; Is("the canvas can't cut into the picture", Core.Snips.Pull(pic, pic, (1, 1), new Point(5, 5)) == pic && Core.Snips.Pull(pic, pic, (-1, 0), new Point(-10, 99)) == new Rect(-10, 0, 40, 20)); Is("more canvas goes all round", Core.Snips.More(pic, pic) is { X: -7.5, Y: -7.5, Width: 45, Height: 35 });
            doc.Resize(new Rect(-10, -5, 60, 45)); var big = doc.Draw(0, 0, 2, 0, 0, 120, 90); Is("more canvas is clear and the picture stays", doc.PageSize(0) == new Size(60, 45) && At(big, 5, 5) == (255, 255, 255) && At(big, 20 + 15, 40 + 25) == (0, 0, 255), $"{doc.PageSize(0)} {At(big, 35, 65)}");
            var zero = doc.Transform(0, 0).ToView(0, 0); Is("markups go with the picture when the canvas grows", Math.Abs(zero.X - 10) < 0.01 && Math.Abs(zero.Y - (doc.PageSize(0).Height - 5)) < 0.01, $"{zero.X} {zero.Y}");
            var m = new Markup { Kind = MarkKind.Line, Page = 0, Points = [new(-8, 0), new(-2, 10)] }; doc.SaveMarkups([m], path); using var back = new PdfReview(path); Is("a snip keeps its canvas and markups when saved", back.Space == new Rect(-10, -5, 60, 45) && back.Picture == pic && back.ReadMarkups().Ours.Count == 1, back.Space.ToString()); back.Resize(pic); back.SaveMarkups([], path); using var small = new PdfReview(path); Is("the canvas can go back to the picture", small.Space == pic);
            var plain = Path.Combine(AppInfo.Home, "plain.pdf"); File.WriteAllBytes(plain, Sheet(0)); using var p = new PdfReview(plain); Is("a drawing is no snip", p.Picture == null && Throws<InvalidOperationException>(() => p.Resize(pic)));
        }

        static void SnipOverlay()
        {
            using var over = new Overlay(Fresh_("over.txt"), new System.Drawing.Bitmap(new MemoryStream(Shot()))) { Box = Overlay.Between(new(30, 30), new(10, 20)) }; using var cut = over.Cut(); Is("the box is cut out of the screen", cut.Width == 20 && cut.Height == 10 && Enumerable.Range(0, 20).All(x => cut.GetPixel(x, 0).B == 255 && cut.GetPixel(x, 9).B == 255), $"{cut.Width} x {cut.Height}");
        }

        static void Windows_()
        {
            var name = @"Software\RevoBIM bench " + Guid.NewGuid().ToString("N"); using var root = Registry.CurrentUser.CreateSubKey(name);
            try
            {
                string? Of(string key, string value = "") { using var k = root.OpenSubKey(key); return k?.GetValue(value) as string; } using (var k = root.CreateSubKey(@"Software\Classes\.pdf\OpenWithProgids")) k.SetValue("Other.pdf", ""); using (var k = root.CreateSubKey(@"Software\Classes\.pdf")) k.SetValue("", "Other.pdf");
                WindowsLinks.Register(root, @"C:\a b\Redline.exe"); Is("Windows is told how to open a PDF", Of(@"Software\Classes\RevoBIM.Redline.pdf\shell\open\command") == "\"C:\\a b\\Redline.exe\" \"%1\"" && Of(@"Software\Classes\.pdf\OpenWithProgids", "RevoBIM.Redline.pdf") == "" && Of(Of(@"Software\RegisteredApplications", AppInfo.Name) + @"\FileAssociations", ".pdf") == "RevoBIM.Redline.pdf");
                WindowsLinks.AtSignIn(root, @"C:\a b\Redline.exe", true); const string run = @"Software\Microsoft\Windows\CurrentVersion\Run"; Is("snipping starts at sign in", Of(run, "RevoBIM Redline snipping") == "\"C:\\a b\\Redline.exe\" --snip"); WindowsLinks.AtSignIn(root, "", false); Is("and can be stopped", Of(run, "RevoBIM Redline snipping") == null);
                WindowsLinks.Unregister(root); Is("nothing of ours is left", Of(@"Software\Classes\RevoBIM.Redline.pdf\shell\open\command") == null && Of(@"Software\Classes\.pdf\OpenWithProgids", "RevoBIM.Redline.pdf") == null && Of(@"Software\RegisteredApplications", AppInfo.Name) == null); Is("other programs' links are left alone", Of(@"Software\Classes\.pdf") == "Other.pdf" && Of(@"Software\Classes\.pdf\OpenWithProgids", "Other.pdf") == "");
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(name, false); }
        }

        static void NewInWindow()
        {
            var path = Path.Combine(AppInfo.Home, "new.pdf"); File.WriteAllBytes(path, Sheet(0)); var m = Offscreen("dark", out var settings); settings["paper"] = "original"; m.Repaper(); var c = m.Canvas; m.AskSave = n => Answer.Leave;
            void Key_(Key k) => m.W.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(m.W), 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent }); void Two(string keys) { foreach (var k in keys) Key_(Key.A + (k - 'A')); }
            Point S(double x, double y) { var q = c.Tab!.Doc.Transform(0, c.Tab.Turn).ToPage(x, y); return c.ToScreen(new Point(q.X, q.Y)); } void Line(Point a, Point b) { c.Press(a, 1); c.Drag(b); c.Release(b); }
            try
            {
                var open = m.Open([path]); Pump(() => open.IsCompleted && c.Tab is { CanMark: true } && c.Complete); var t = c.Tab!; Markup Last() => t.Marks.Now[^1]; var status = m.W.Get<TextBlock>("Status"); var was = status.Text;
                Key_(Key.M); Is("the first letter lists what it may start", status.Text.StartsWith("M...") && status.Text.Contains("MV Move") && status.Text.Contains("MM Mirror"), status.Text); Key_(Key.Escape); Is("Escape forgets the letter", status.Text == was, status.Text); Two("CA"); Is("CA makes the canvas dark", c.Paper == Paper.Dark); Two("CA"); Is("CA makes it light again", c.Paper == Paper.Original);
                settings["cloud_radius"] = "5"; Two("RC"); Line(S(100, 100), S(300, 200)); Is("a rev cloud has the arc radius that was set", Last().Kind == MarkKind.Cloud && Math.Abs(Last().Size - 5 * 72 / 25.4) < 0.01, Last().Size.ToString()); var box = MarkEdit.Drag(Last(), 2, Last().Points[2] + new Vector(30, 20)); var round = new Rect(box.Points[0], box.Points[2]); Is("a box cloud stays a box", box.Points.All(p => Math.Abs(p.X - round.Left) < 0.01 || Math.Abs(p.X - round.Right) < 0.01) && box.Points.All(p => Math.Abs(p.Y - round.Top) < 0.01 || Math.Abs(p.Y - round.Bottom) < 0.01) && round.Width > 220);

                m.Side("Markups"); var rows = m.W.Get<ListBox>("MarkupRows"); m.W.UpdateLayout(); CommentRow First() => rows.Items.Cast<CommentRow>().First(r => !r.IsGroup); Pump(() => First().Picture != null, 5000); Is("a comment has a small picture with its markup in", First().Picture is BitmapSource b && Enumerable.Range(0, b.PixelWidth * b.PixelHeight).Any(i => At(new FormatConvertedBitmap(b, PixelFormats.Bgr32, null, 0), i % b.PixelWidth, i / b.PixelWidth) is { R: > 180, G: < 80 }));
                rows.Items.Cast<CommentRow>().First(r => r.IsGroup).IsOpen = false; Pump(() => rows.Items.Count == 1, 2000); Is("a group folds", rows.Items.Count == 1 && ((CommentRow)rows.Items[0]).Items.Count == 1); m.W.Get<TextBox>("MarkupFilter").Text = t.Marks.Now[0].Author; m.MarkupList(); Is("a search opens what is folded", rows.Items.Count == 2); m.W.Get<TextBox>("MarkupFilter").Text = ""; m.MarkupList(); rows.Items.Cast<CommentRow>().First().IsOpen = true; Pump(() => rows.Items.Count == 2, 2000); Is("and unfolds", rows.Items.Count == 2);

                var column = m.W.Get<ListBox>("Pages"); double Wide() { m.W.UpdateLayout(); return c.TranslatePoint(new Point(), m.W).X; } var before = Wide(); Two("SB"); Pump(() => m.IsFolded, 2000); var after = Wide(); Is("the side panel folds to a strip", before - after > 200 && m.W.Get<Border>("Rail").IsVisible && !m.W.Get<DockPanel>("SidePanel").IsVisible && settings["panel_open"] == "0", $"{before:0} {after:0}");
                var up = m.W.Get<StackPanel>("RailButtons").Children.OfType<Button>().Select(x => (B: x, T: x.Content as TextBlock)).Where(x => x.T != null).ToList(); Is("the strip names every section", string.Join(" ", up.Select(x => x.T!.Text)) == "Pages Bookmarks Layers Comments (1)", string.Join(" ", up.Select(x => x.T!.Text))); up[2].B.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(() => m.W.Get<DockPanel>("SidePanel").IsVisible && Math.Abs(Wide() - before) < 1, 2000); Is("a name on the strip opens its section", Math.Abs(Wide() - before) < 1 && m.W.Get<DockPanel>("LayersPanel").IsVisible, Wide().ToString("0"));

                var right = m.W.Get<StackPanel>("ToolsRight"); bool Fits() { m.W.UpdateLayout(); var l = m.W.Get<StackPanel>("ToolsLeft"); return l.TranslatePoint(new Point(l.ActualWidth, 0), m.W).X <= right.TranslatePoint(new Point(), m.W).X + 1 && right.TranslatePoint(new Point(right.Children.OfType<FrameworkElement>().Sum(x => x.ActualWidth), 0), m.W).X <= m.W.ActualWidth; } m.W.Width = 1120; Pump(() => false, 100); Is("the top bar fits a small window", Fits()); m.W.Width = 1700; Pump(() => false, 100); Is("the words come back when there is room", Fits() && ((Button)m.W.Get<StackPanel>("ToolsLeft").Children[0]).Word().IsVisible);

                var shot = Path.Combine(AppInfo.Home, "Shot.png"); File.WriteAllBytes(shot, Shot(96)); open = m.Open([shot]); Pump(() => open.IsCompleted && c.Tab is { CanMark: true, Snip: not null } && c.Complete); t = c.Tab!; Is("a picture opens as a drawing at its own size", t.Snip != null && Math.Abs(t.View.Zoom - 96 / 72.0) < 0.01, t.View.Zoom.ToString("0.00")); var pic = t.Snip!.Picture!.Value;
                var corner = c.ToScreen(pic.TopLeft); var edge = c.ToScreen(new Point(pic.Right, pic.Top + pic.Height / 2)); Is("the edge of a snip can be pulled", c.PressGrip(edge)); c.DragGrip(edge + new Vector(80, 0)); c.ReleaseGrip(); Pump(() => t.Snip.Space.Width > pic.Width + 1 && t.Grows.IsCompleted, 5000); Is("pulling makes room on that side", Math.Abs(t.Snip.Space.Right - pic.Right - 60) < 0.1 && t.Snip.Space.Left == pic.Left && t.Marks.Dirty, t.Snip.Space.ToString()); Is("the picture stays still on the screen", (c.ToScreen(pic.TopLeft) - corner).Length < 0.6, (c.ToScreen(pic.TopLeft) - corner).ToString());
                corner = c.ToScreen(pic.TopLeft); edge = c.ToScreen(new Point(pic.Left, pic.Top + pic.Height / 2)); c.PressGrip(edge); c.DragGrip(edge - new Vector(80, 0)); c.ReleaseGrip(); Pump(() => t.Snip.Space.Left < pic.Left - 1 && t.Grows.IsCompleted, 5000); Is("the picture stays still when pulled to the left", t.Snip.Space.Left < pic.Left - 50 && (c.ToScreen(pic.TopLeft) - corner).Length < 0.6, (c.ToScreen(pic.TopLeft) - corner).ToString()); m.Back(true); Pump(() => t.Snip.Space.Left == pic.Left && t.Grows.IsCompleted, 5000);
                Two("LI"); Line(c.ToScreen(new Point(pic.Right + 10, pic.Top + 5)), c.ToScreen(new Point(pic.Right + 50, pic.Top + 25))); var flat = m.Flat(t); Pump(() => flat.IsCompleted, 5000); Is("the picture that is copied has the canvas and markups", flat.Result.PixelWidth == 140 && flat.Result.PixelHeight == 40 && Enumerable.Range(62, 70).Any(x => At(flat.Result, x, 20) is { R: > 180, G: < 120 }), $"{flat.Result.PixelWidth} x {flat.Result.PixelHeight}");
                var saving = m.Save(t); Pump(() => saving.IsCompleted, 20000); using (var saved = new PdfReview(t.Doc.Path)) Is("a snip is saved with both", saving.Result && saved.Space == t.Snip.Space && saved.ReadMarkups().Ours.Count == 1 && !t.Marks.Dirty); m.Back(true); m.Back(true); Pump(() => t.Snip.Space == pic && t.Grows.IsCompleted, 5000); Is("undo takes the room away again", t.Snip.Space == pic && t.Marks.Dirty);
                Two("CA"); Is("a snip has its own paper", c.Paper == Paper.Dark && settings["paper"] == "original"); m.Select(m.Open_[0]); Is("the drawing beside it keeps its own", c.Paper == Paper.Original);
            }
            finally { m.AskSave = n => Answer.Leave; m.W.Close(); Pump(() => !m.W.IsVisible, 3000); }
        }

        /// <summary>Pictures of what is new: the folded panel, a snip with room round it, a note over a button, and the overlay.</summary>
        internal static void SnipPictures(string samples, string to)
        {
            Directory.CreateDirectory(to); foreach (var theme in new[] { "dark", "light" })
            {
                var m = Offscreen(theme, out var s); m.AskSave = n => Answer.Leave; m.W.Width = 1120; var shot = Path.Combine(AppInfo.Home, $"Snip {theme}.png"); using (var doc = new PdfReview(Path.Combine(samples, "a1-set.pdf"))) { var r = doc.Draw(1, 0, 0.6, 100, 100, 700, 420); Survey.Png(r, shot); }
                using (var over = new Overlay(s, new System.Drawing.Bitmap(new MemoryStream(File.ReadAllBytes(shot)))) { Box = new(180, 90, 300, 160) }) { using var seen = new System.Drawing.Bitmap(700, 420); over.DrawToBitmap(seen, new(0, 0, 700, 420)); seen.Save(Path.Combine(to, $"overlay_{theme}.png")); }
                var open = m.Open([shot]); Pump(() => open.IsCompleted && m.Canvas.Tab is { CanMark: true } && m.Canvas.Complete, 20000); var t = m.Canvas.Tab!; var grown = m.More(t, t.Snip!); Pump(() => grown.IsCompleted, 5000); Pump(() => false, 400); m.Run("cloud"); m.Canvas.Press(new Point(250, 200), 1); m.Canvas.Drag(new Point(420, 300)); m.Canvas.Release(new Point(420, 300)); Pump(() => t.Grows.IsCompleted && m.Canvas.Complete, 5000); m.Fold(true); Pump(() => m.IsFolded, 2000); Pump(() => false, 400); Survey.Png(Picture(m.W), Path.Combine(to, $"snip_{theme}.png"));
                m.W.Close(); Pump(() => !m.W.IsVisible, 3000);
            }
        }
    }
}