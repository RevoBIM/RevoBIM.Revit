using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevoBIM.IfcConverter;
using RevoBIM.MarkupToRvt.Core;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt
{
    /// <summary>The checks that need no Revit, with a made-up project in a folder of their own, and pictures of the window.</summary>
    internal static partial class Program
    {
        private static readonly StringBuilder Report = new StringBuilder();
        private static int failed;

        private static void Check(string what, bool good, object got = null)
        {
            if (!good) failed++;
            Report.AppendLine((good ? "ok      " : "FAILED  ") + what + (good || got == null ? "" : "  (" + got + ")"));
        }

        private static int SelfTest(string report)
        {
            Settings.Keep = false;
            string temp = Path.Combine(Path.GetTempPath(), "RevoBIM_MarkupToRvt_" + Guid.NewGuid().ToString("N"));
            MrJob.Root = Path.Combine(temp, "Jobs");
            try { Files(); See(); Window(); DrawingChecks(temp); CommentChecks(temp); }
            catch (Exception error) { Check("the checks ran to the end", false, error); }
            try { Directory.Delete(temp, true); } catch (Exception) { }
            Report.AppendLine(failed == 0 ? "All checks passed" : failed + " failed");
            if (report.Length > 0) File.WriteAllText(report, Report.ToString());
            return failed == 0 ? 0 : 1;
        }

        private static void Files()
        {
            string folder = MrJob.FolderFor("A: job / with \"odd\" name...", @"C:\Models\one.rvt");
            Check("a job folder's name can be a folder", Path.GetFileName(folder).IndexOfAny(Path.GetInvalidFileNameChars()) < 0, folder);
            Check("two models of one name stay apart", MrJob.FolderFor("Same", @"C:\a.rvt") != MrJob.FolderFor("Same", @"C:\b.rvt"));
            Check("a model's folder is always the same", MrJob.FolderFor("Same", @"C:\A.rvt") == MrJob.FolderFor("Same", @"C:\a.rvt"));

            Sample(folder);
            string path = Path.Combine(MrJob.ViewOf(folder, "plan1"), "lines_1.mrl");
            MrLines lines = MrLines.Read(path);
            Check("linework reads back as it was written", lines != null && lines.OriginX == 500000 && lines.Layers.Count == 9 && lines.Layers[0].Name == "Walls" && lines.Layers[0].From == "Architecture" && lines.Layers[0].Xy[2] == 24000, lines?.Layers.Count);
            byte[] bytes = File.ReadAllBytes(path);
            File.WriteAllBytes(path + ".cut", bytes.Take(bytes.Length - 40).ToArray());
            File.WriteAllText(path + ".odd", "not linework at all");
            Check("linework cut short is refused", MrLines.Read(path + ".cut") == null);
            Check("a file that is not linework is refused", MrLines.Read(path + ".odd") == null && MrLines.Read(path + ".none") == null);
            File.WriteAllText(Path.Combine(folder, "bad.json"), "{ \"plans\": [");
            Check("a broken job file is not a job", MrFile.Read<MrJob>(Path.Combine(folder, "bad.json")) == null);

            string id = new MrAsk { Verb = MrAsk.Pictures, Ids = new List<long> { 1, 2 } }.Send(folder);
            File.WriteAllText(Path.Combine(MrJob.AsksOf(folder), "0other.json"), "{\"id\":\"..\\\\..\\\\evil\",\"verb\":\"plan\"}");
            List<MrAsk> asks = MrAsk.Take(folder);
            Check("an ask arrives once, and one with a made-up id does not", asks.Count == 1 && asks[0].Id == id && asks[0].Ids.Count == 2 && MrAsk.Take(folder).Count == 0, asks.Count);
            new MrAnswer { Id = id, Ok = true, Text = "done" }.Send(folder);
            Check("its answer arrives once", MrAnswer.Take(folder, id)?.Text == "done" && MrAnswer.Take(folder, id) == null);

            Check("no link when no Revit has been there", !MrLink.Listening(folder));
            MrFile.Write(MrJob.LinkOf(folder), MrLink.Mine("Revit"));
            Check("linked while that process runs", MrLink.Listening(folder));
            MrLink old = MrLink.Mine("Revit");
            old.Started = "20200101000000";
            MrFile.Write(MrJob.LinkOf(folder), old);
            Check("a link left by a Revit that went down does not count, even if its number is used again", !MrLink.Listening(folder));
        }

        private static void See()
        {
            var sight = new Sight { Width = 800, Height = 600, X = 1000, Y = 2000, Scale = 0.1 };
            foreach (double turn in new[] { 0, 0.6 })
            {
                sight.Turn(new MrPlan { Right = new[] { Math.Cos(turn), Math.Sin(turn) }, Up = new[] { -Math.Sin(turn), Math.Cos(turn) } });
                sight.ToScreen(3456, -789, out double px, out double py);
                sight.ToModel(px, py, out double x, out double y);
                Check("to the screen and back, turned " + turn, Math.Abs(x - 3456) + Math.Abs(y + 789) < 1e-6, x + ", " + y);
                sight.ToModel(200, 150, out x, out y);
                sight.Zoom(200, 150, 3);
                sight.ToScreen(x, y, out px, out py);
                Check("zooming keeps the point under the mouse, turned " + turn, Math.Abs(px - 200) + Math.Abs(py - 150) < 1e-6, px + ", " + py);
                sight.ToScreen(x, y, out px, out py);
                sight.Pan(30, -20);
                sight.ToScreen(x, y, out double qx, out double qy);
                Check("moving follows the mouse, turned " + turn, Math.Abs(qx - px - 30) + Math.Abs(qy - py + 20) < 1e-6, (qx - px) + ", " + (qy - py));
            }

            sight = new Sight { Width = 100, Height = 100, X = 500000, Y = 200000, Scale = 0.01 };
            var raster = new Raster();
            raster.Begin(100, 100, 0);
            var lines = new MrLines { OriginX = 500000, OriginY = 200000 };
            var layer = new MrLayer { Xy = new float[] { -9000000, 2000, 9000000, 2000, 1000, -3000, 1000, -1000 } };
            raster.Lines(lines, layer, sight, 0xFFFFFF);
            Check("a line far longer than the screen is drawn across it, at its height", (raster.Pixels[30 * 100 + 0] & 255) > 200 && (raster.Pixels[30 * 100 + 99] & 255) > 200 && (raster.Pixels[33 * 100 + 50] & 255) == 0);
            Check("a short upright line is where it belongs", (raster.Pixels[70 * 100 + 60] & 255) > 200 && (raster.Pixels[85 * 100 + 60] & 255) == 0 && (raster.Pixels[70 * 100 + 64] & 255) == 0);
            foreach (var one in new[] { new[] { -50.0, -50, 150, 150 }, new[] { 99.0, 0, 99, 99 }, new[] { 0.0, 99, 99, 99 }, new[] { 50.0, 50, 50, 50 }, new[] { -10.0, 105, 105, -10 } }) raster.Line(one[0], one[1], one[2], one[3], 0xFFFFFF);
            Check("lines on and over the edges are safe", true);

            var random = new Random(1);
            var many = new float[300000 * 4];
            for (int n = 0; n < many.Length; n += 4) { many[n] = random.Next(60000); many[n + 1] = random.Next(40000); many[n + 2] = many[n] + random.Next(-400, 400); many[n + 3] = many[n + 1] + random.Next(-400, 400); }
            var busy = new MrLines();
            sight = new Sight { Width = 1900, Height = 1100, X = 30000, Y = 20000, Scale = 0.027 };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int n = 0; n < 5; n++) { raster.Begin(1900, 1100, 0); raster.Lines(busy, new MrLayer { Xy = many }, sight, 0xFFFFFF); }
            Report.AppendLine("        300,000 lines drawn in " + clock.ElapsedMilliseconds / 5 + " ms");
            Check("a busy plan can be moved about", clock.ElapsedMilliseconds / 5 < 250, clock.ElapsedMilliseconds / 5);

            Check("Revit's black is seen on dark and on light", Ink.Of(0, 0x262D38, 0xF2F4F7) == 0xF2F4F7 && Ink.Of(0, 0xFFFFFF, 0x202020) == 0x202020);
            Check("dark blue is made lighter on dark", Ink.Light(Ink.Of(0x000080, 0x262D38, 0xF2F4F7)) > Ink.Light(0x262D38) + 60);
            Check("a clear colour is left as it is", Ink.Of(0x66CC00, 0x262D38, 0xF2F4F7) == 0x66CC00);
        }

        private static void Window()
        {
            string folder = MrJob.FolderFor("Sample", "sample");
            Sample(folder);
            var window = new MainWindow("") { Left = -6000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
            window.Show();
            Pump(window);
            Check("the last job opens by itself", window.Work != null && window.Plans.Items.Count >= 2, window.Plans.Items.Count);
            window.Open(folder);
            Pump(window);
            Check("both plans are listed, lowest level first", window.Plans.Items.Count == 2 && (string)((ListBoxItem)window.Plans.Items[0]).Tag == "plan1");
            Check("a layer for each category of each model", window.Layers.Children.OfType<CheckBox>().Count(one => one.Tag != null) == 7, window.Layers.Children.OfType<CheckBox>().Count(one => one.Tag != null));
            window.Families.UpdateLayout();
            window.Tabs.SelectedIndex = 5;
            Pump(window);
            Check("every family type is listed", window.Families.Items.Count == window.Work.Stock.Families.Count, window.Families.Items.Count);
            window.FamilySearch.Text = "grille supply";
            Pump(window);
            Check("words are found in any order", window.Families.Items.Count == 2, window.Families.Items.Count);
            window.Work.Liked.Set(window.Work.Stock.Families[0], true);
            Check("a favourite is kept", Favourites.Load(folder).Has(window.Work.Stock.Families[0]));
            window.FamilySearch.Text = "";
            window.Category.SelectedItem = window.Category.Items.OfType<CategoryRow>().First(one => one.Key == "Air Terminals");
            Pump(window);
            Check("one category at a time", window.Families.Items.Count == 6 && window.Category.Items.Count == 8, window.Families.Items.Count + ", " + window.Category.Items.Count);
            window.Category.SelectedIndex = 0;
            window.Width = window.MinWidth; window.Height = window.MinHeight;
            Pump(window);
            Check("the plan keeps its room in the smallest window", window.Canvas.ActualHeight > 300, window.Canvas.ActualHeight);

            Check("with no Revit, nothing is asked", !window.Refresh.IsEnabled && !Directory.Exists(MrJob.AsksOf(folder)));
            MrFile.Write(MrJob.LinkOf(folder), MrLink.Mine("Revit"));
            Pump(window);
            window.Beat();
            Check("Revit listening turns the buttons on", window.Refresh.IsEnabled && window.Again.IsEnabled);
            window.Beat();
            List<MrAsk> asks = MrAsk.Take(folder);
            Check("the pictures on the screen are asked for, and only those", asks.Count == 1 && asks[0].Verb == MrAsk.Pictures && asks[0].Ids.Count > 0 && asks[0].Ids.Count <= 40, asks.Count);
            window.Beat();
            Check("not asked for again while Revit is at it", MrAsk.Take(folder).Count == 0);
            foreach (long picture in asks[0].Ids.Take(3)) Picture(MrJob.PictureOf(folder, picture));
            new MrAnswer { Id = asks[0].Id, Verb = asks[0].Verb, Ok = true }.Send(folder);
            window.Beat();
            Check("they are shown when they come", window.Families.Items.OfType<FamilyRow>().Count(row => asks[0].Ids.Take(3).Contains(row.Of.Id) && row.Picture != null) == 3);

            window.Refresh.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check("Refresh asks for the catalogue", MrAsk.Take(folder).Any(one => one.Verb == MrAsk.Catalogue) && !window.Refresh.IsEnabled);
            window.Work.Stock.Families.Add(new MrFamily { Id = 999, Family = "Loaded since", Name = "New", Category = "Air Terminals", Places = "On a level" });
            int before = window.Families.Items.Count;
            MrFile.Write(MrJob.CatalogueOf(folder), window.Work.Stock);
            window.Beat();
            Check("a family loaded since appears", window.Families.Items.Count == before + 1, window.Families.Items.Count);

            // The plan sent again while it is looked at: new lines, the same place.
            window.Canvas.Sight.Zoom(100, 100, 2);
            double scale = window.Canvas.Sight.Scale;
            MrPlan plan = window.Work.Plans["plan1"];
            var one = new MrLines { Layers = { new MrLayer { Name = "Ducts", Xy = new float[] { 0, 0, 1000, 0 } } } };
            one.Write(Path.Combine(MrJob.ViewOf(folder, "plan1"), "lines_2.mrl"));
            plan.Lines = "lines_2.mrl";
            plan.Checked = 20; plan.Agreed = 3; plan.Astray = "Arch"; plan.Notes.Add("17 of 20 are not where they belong");
            MrFile.Write(MrJob.PlanOf(folder, "plan1"), plan);
            window.Beat();
            Pump(window);
            Check("a plan sent again is shown where it was", window.Canvas.Groups.Count == 1 && window.Canvas.Sight.Scale == scale, window.Canvas.Groups.Count);
            Check("a plan whose lines are out of place is not proven", !plan.Proven && new MrPlan { Checked = 10, Agreed = 6 }.Proven && new MrPlan().Proven);

            string second = MrJob.FolderFor("Second", "second");
            Sample(second);
            File.WriteAllText(OpenPath, second);
            window.Beat();
            Check("a second start shows its job here", window.Work.Folder == second && !File.Exists(OpenPath), window.Work.Folder);
            File.WriteAllText(OpenPath, Path.Combine(MrJob.Root, "gone"));
            window.Beat();
            Check("a job that is not there leaves this one open", window.Work?.Folder == second);
            window.Close();
        }

        private static void Pump(Window window) { window.UpdateLayout(); window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); }

        private static void Picture(string path)
        {
            var bitmap = new WriteableBitmap(8, 8, 96, 96, PixelFormats.Bgr32, null);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (FileStream stream = File.Create(path)) encoder.Save(stream);
        }

        // ============================================================ a made-up project

        private static void Sample(string folder)
        {
            float[] Box(params float[] b) { return Enumerable.Range(0, b.Length / 4).SelectMany(n => { float x = b[n * 4], y = b[n * 4 + 1], w = b[n * 4 + 2], h = b[n * 4 + 3]; return new[] { x, y, x + w, y, x + w, y, x + w, y + h, x + w, y + h, x, y + h, x, y + h, x, y }; }).ToArray(); }
            float[] Arcs(params float[] c) { return Enumerable.Range(0, c.Length / 3).SelectMany(n => Enumerable.Range(0, 12).SelectMany(k => { float P(double a, int i) { return c[n * 3 + i] + c[n * 3 + 2] * (float)(i == 0 ? Math.Cos(a) : Math.Sin(a)); } double a1 = k * Math.PI / 24, a2 = (k + 1) * Math.PI / 24; return new[] { P(a1, 0), P(a1, 1), P(a2, 0), P(a2, 1) }; })).ToArray(); }
            var lines = new MrLines { OriginX = 500000, OriginY = 200000 };
            void Add(string name, string from, int colour, float[] xy) { lines.Layers.Add(new MrLayer { Name = name, From = from, Colour = colour, Xy = xy }); }
            Add("Walls", "Architecture", 0, Box(0, 0, 24000, 15000, 300, 300, 7700, 6200, 8200, 300, 7700, 6200, 16100, 300, 7600, 6200, 300, 8500, 7700, 6200, 8200, 8500, 7700, 6200, 16100, 8500, 7600, 6200));
            Add("Doors", "Architecture", 0x808080, Arcs(2000, 6500, 900, 10000, 6500, 900, 18000, 6500, 900, 2000, 7600, 900, 10000, 7600, 900));
            Add("Columns", "Structure", 0x404040, Box(-200, -200, 400, 400, 7850, -200, 400, 400, 15850, -200, 400, 400, 23800, -200, 400, 400, -200, 14800, 400, 400, 23800, 14800, 400, 400));
            Add("Floors", "Structure", 0xC0C0C0, Box(-400, -400, 24800, 15800));
            Add("Ducts", "", 0x66CC00, Box(500, 7250, 14000, 600, 14900, 7300, 8000, 500, 4000, 4000, 300, 3250));
            Add("Ducts", "", 0x0099CC, Box(500, 6650, 22000, 400, 12000, 7900, 300, 3000));
            Add("Duct Fittings", "", 0x66CC00, Box(14500, 7250, 400, 600, 3950, 7200, 400, 100));
            Add("Air Terminals", "", 0x000000, Box(3850, 3400, 600, 600, 11850, 10900, 600, 600));
            Add("Air Terminals", "", 0x66CC00, Box(3950, 3500, 400, 400));
            foreach (string key in new[] { "plan1", "plan2" })
            {
                Directory.CreateDirectory(MrJob.ViewOf(folder, key));
                lines.Write(Path.Combine(MrJob.ViewOf(folder, key), "lines_1.mrl"));
                bool upper = key == "plan2";
                var plan = new MrPlan
                {
                    Id = key, Name = upper ? "Level 01 - Ventilation" : "Level 00 - Ventilation", Kind = "Floor plan", Level = upper ? "Level 01" : "Level 00", LevelMm = upper ? 3600 : 0, Scale = 50, Lines = "lines_1.mrl", Sent = "2026-12-23 09:00:00",
                    Checked = 24, Agreed = 24,
                    Rooms = new[] { "Lounge", "Dining", "Kitchen", "Bedroom 1", "Bedroom 2", "Store" }.Select((name, n) => new MrSpot { Name = name, Number = "0" + (n + 1), At = new double[] { 504000 + n % 3 * 8000, 202500 + n / 3 * 9500 } }).ToList(),
                };
                for (int n = 0; n < 4; n++) plan.Grids.Add(new MrGrid { Name = ((char)('A' + n)).ToString(), From = "Structure", Points = new[] { new double[] { 500000 + n * 7950, 198000 }, new double[] { 500000 + n * 7950, 217000 } } });
                for (int n = 0; n < 2; n++) plan.Grids.Add(new MrGrid { Name = (n + 1).ToString(), From = "Structure", Points = new[] { new double[] { 498000, 200000 + n * 15000 }, new double[] { 526000, 200000 + n * 15000 } } });
                MrFile.Write(MrJob.PlanOf(folder, key), plan);
            }
            var stock = new MrStock { Read = "2026-12-23 09:00:00", Left = { "210 tags, annotation and detail items", "14 profiles, masses and parts of curtain walls and railings" } };
            void Sys(string name, string kind, string what, string ab, int colour, int used) { stock.Systems.Add(new MrSystem { Id = stock.Systems.Count + 1, Name = name, For = kind, Classification = what, Abbreviation = ab, Colour = colour, Used = used }); }
            Sys("Supply Air", "Duct", "Supply Air", "S", 0x66CC00, 6); Sys("Extract Air", "Duct", "Exhaust Air", "E", 0x0099CC, 4); Sys("Dirty Extract", "Duct", "Exhaust Air", "EX", 0xBD2E00, 0); Sys("Fresh Air Intake", "Duct", "Return Air", "FAI", 0x0000FF, 0);
            Sys("Domestic Cold Water", "Pipe", "Domestic Cold Water", "DCW", 0x3399FF, 2); Sys("Sanitary", "Pipe", "Sanitary", "SVP", -1, 1);
            stock.Types.Add(new MrType { Id = 1, Kind = "Duct", Family = "Rectangular Duct", Name = "Galvanised, taps", Shape = "Rectangular", Junction = "Tap", Routes = new List<MrRoute> { new MrRoute { Group = "Elbows", Parts = { "Rectangular Elbow : 1.5 W" } }, new MrRoute { Group = "Junctions", Parts = { "Rectangular Takeoff : Standard" } }, new MrRoute { Group = "Transitions", Parts = { "Rectangular Transition : 45 degree" } } } });
            stock.Types.Add(new MrType { Id = 2, Kind = "Duct", Family = "Round Duct", Name = "Spiral", Shape = "Round", Junction = "Tap" });
            stock.Types.Add(new MrType { Id = 3, Kind = "Flex duct", Family = "Flex Duct Round", Name = "Flex - Round", Shape = "Round" });
            stock.Sizes.Add(new MrSizes { Of = "Duct, round", Mm = { 100, 125, 150, 160, 200, 250, 315 } });
            string[] names = { "Supply Grille", "Extract Grille", "Louvre", "Volume Control Damper", "Fire Smoke Damper", "Attenuator", "Heat Recovery Unit", "Ceiling Extract Fan", "Light Fitting", "Basin", "Desk", "Door Single" };
            string[] kinds = { "Air Terminals", "Air Terminals", "Air Terminals", "Duct Accessories", "Duct Accessories", "Duct Accessories", "Mechanical Equipment", "Mechanical Equipment", "Lighting Fixtures", "Plumbing Fixtures", "Furniture", "Doors" };
            for (int n = 0; n < names.Length; n++) for (int k = 0; k < 2; k++)
                stock.Families.Add(new MrFamily { Id = 100 + n * 2 + k, Family = names[n], Name = k == 0 ? "Small" : "Large", Category = kinds[n], Discipline = "Mechanical", Places = n == 11 ? "Needs a host" : "On a level", Used = k == 0 ? n : 0 });
            MrFile.Write(MrJob.CatalogueOf(folder), stock);
            MrFile.Write(MrJob.FileOf(folder), new MrJob { Project = Path.GetFileName(folder).Split('_')[0], Model = @"C:\Models\Sample.rvt", Revit = "Autodesk Revit 2024", Sent = MrJob.Now(), Plans = { "plan1", "plan2" } });
        }

        private static int Snapshot(string path, string[] how)
        {
            Settings.Keep = false;
            Settings.Set("theme", how.Contains("light") ? "light" : "dark");
            string temp = Path.Combine(Path.GetTempPath(), "RevoBIM_MarkupToRvt_" + Guid.NewGuid().ToString("N"));
            MrJob.Root = Path.Combine(temp, "Jobs");
            string folder = MrJob.FolderFor("Sample care home", "sample"), job = how.FirstOrDefault(one => one.StartsWith("job="))?.Substring(4), pdf = how.FirstOrDefault(one => one.StartsWith("link="))?.Substring(5);
            // A real job is copied first: the picture is of the copy, so the job itself is never written to.
            if (job != null) foreach (string file in Directory.GetFiles(job, "*", SearchOption.AllDirectories).Where(one => !one.Contains("\\source\\"))) { string to = Path.Combine(folder, file.Substring(job.Length).TrimStart('\\')); Directory.CreateDirectory(Path.GetDirectoryName(to)); File.Copy(file, to); }
            if (!how.Contains("empty") && job == null) Sample(folder);
            if (how.Contains("turned"))
            {
                MrPlan plan = MrFile.Read<MrPlan>(MrJob.PlanOf(folder, "plan1"));
                plan.Right = new[] { Math.Cos(0.5), Math.Sin(0.5) }; plan.Up = new[] { -Math.Sin(0.5), Math.Cos(0.5) };
                plan.Notes.Add("17 of 24 walls and services checked are not where Revit says they are (Architecture). Do not align a drawing to this plan; send the log to RevoBIM.");
                MrFile.Write(MrJob.PlanOf(folder, "plan1"), plan);
            }
            if (!how.Contains("unlinked") && !how.Contains("empty")) MrFile.Write(MrJob.LinkOf(folder), MrLink.Mine("Revit"));
            var window = new MainWindow("") { WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
            window.Tabs.SelectedIndex = how.Contains("comments") ? 1 : how.Contains("layers") ? 2 : how.Contains("systems") ? 3 : how.Contains("types") ? 4 : how.Contains("families") ? 5 : 0;
            if (how.Contains("narrow")) { window.Width = window.MinWidth; window.Height = window.MinHeight; }
            window.Show();
            Pump(window);
            if (pdf != null) Run(async () =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                await window.Link(pdf);
                long read = clock.ElapsedMilliseconds;
                if (how.Contains("grids")) { window.AutoGrids(); for (int n = 0; n < 200 && window.Sheet?.Grids.Count == 0; n++) await System.Threading.Tasks.Task.Delay(20); }
                double[] zoom = how.FirstOrDefault(one => one.StartsWith("zoom="))?.Substring(5).Split(',').Select(one => double.Parse(one, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                Pump(window);
                if (zoom != null) { window.Canvas.Sight.Zoom(zoom[0] * window.Canvas.Sight.Width, zoom[1] * window.Canvas.Sight.Height, zoom[2]); window.Canvas.Stale(); }
                if (how.Contains("comments")) window.Tabs.SelectedIndex = MainWindow.CommentsTab;
                double[] place = how.FirstOrDefault(one => one.StartsWith("place="))?.Substring(6).Split(',').Select(one => double.Parse(one, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                if (place != null) { window.Sheet.Refit(Core.Fit.Of(place[0], 0, new double[] { 0, 0 }, new[] { place[1], place[2] }), "Two points"); window.Canvas.Fit(); }
                if (how.Contains("read"))
                {
                    Core.ClaudeCode.StandIn = typeof(Program).Assembly.Location; Core.ClaudeCode.Before = new[] { StandInFlag, "ok" };
                    await window.ReadComments(window.Unread.Take(30).ToList());
                }
                string chosen = how.FirstOrDefault(one => one.StartsWith("choose="))?.Substring(7);
                window.FillRemarks();
                Pump(window);
                if (chosen != null) window.Choose(window.Remarks.First(one => one.Number.ToString() == chosen), true);
                Pump(window);
                if (chosen != null) { window.Choose(window.Chosen, false); Pump(window); }
                if (how.Contains("ask")) { var wait = window.TwoPoints(); }
                Pump(window);
                Core.Linked one1 = window.Sheet;
                File.WriteAllText(path + ".txt", one1 == null ? "not linked" : one1.Lines.Count + " lines, " + one1.Lines.Layers.Count + " layers, " + one1.Sheet.Texts.Count + " texts, " + one1.Sheet.Circles.Count + " circles, " + Core.GridFit.Bubbles(one1.Sheet).Count + " bubbles, " + one1.Sheet.Width.ToString("0") + "x" + one1.Sheet.Height.ToString("0") +
                    " mm, read in " + read + " ms, drawn in " + window.Canvas.DrawMs.ToString("0") + " ms\r\n" + string.Join("\r\n", one1.Groups.OrderByDescending(g => g.Count).Take(24).Select(g => g.From + " " + g.Name + ": " + g.Count)));
            });
            var content = (FrameworkElement)window.Content;
            DpiScale dpi = VisualTreeHelper.GetDpi(window); // at the display's own scale: the plan is drawn pixel for pixel, and shrinking it would drop lines
            var bitmap = new RenderTargetBitmap((int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(path)) encoder.Save(stream);
            window.Close();
            try { Directory.Delete(temp, true); } catch (Exception) { }
            return 0;
        }
    }
}
