using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.CoordScape;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.RevitViewer
{
    /// <summary>
    /// Any RVTs, IFCs and NWCs: the window with them. --open: the window, asking which. --navisworks: NavisReader, in a process of its own (--check compares sizes). --selftest [report]: the app's own checks, with this exe standing in for
    /// Revit; exit code 0 = passed. --view "file|file..."|sample|ifc|unread|empty png [light] [big] [narrow] [shared|origin] [script.js...]: a picture of the page after each script, and what the scripts came to
    /// in png.txt; sample is two made-up models, ifc one of them with an IFC appended by shared coordinates, unread one that the stand-in for Revit has to read while the window is open. A script that takes its time leaves its answer in window.checked. --fakerevit is the stand-in.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Settings.App = "revit_viewer";
            Settings.Title = "Revit Viewer";
            if (args.Length > 0 && args[0] == "--fakerevit") return FakeRevit();
            if (args.Length > 3 && args[0] == "--navisworks")
            {
                if (args.Contains("--check")) NavisReader.Check = Compare;
                int code = NavisReader.Main(args[1], args[2], args[3]);
                if (args.Contains("--check")) File.WriteAllText(args[3] + ".check.txt", compared + " shapes, " + wrong + " not as big as Navisworks has them, the worst by " + worst.ToString("0.0000", CultureInfo.InvariantCulture) + " ft; the furthest any reaches outside it is " + outside.ToString("0.0000", CultureInfo.InvariantCulture) + " ft");
                return code;
            }
            if (args.Length > 0 && args[0] == "--selftest") return SelfTest(args.Length > 1 ? args[1] : "");
            if (args.Length > 2 && args[0] == "--view") return View(args[1], args[2], args.Skip(3).ToArray());
            var window = new ViewerMain();
            // CoordScape: Revit's 3D view, live (Tools\CoordScape in the add-in).
            if (args.Length > 1 && args[0] == "--live") window.LiveFile = Path.GetFullPath(args[1]);
            window.Loaded += (s, e) => window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (window.LiveFile.Length > 0) window.Live();
                else if (args.Contains("--open")) window.Ask(false);
                else window.Open(args.Where(File.Exists), false, InsertionPoint.Automatic);
            }));
            return End(new Application().Run(window));
        }

        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint code);

        /// <summary>
        /// Ends this program at once. Windows' PDF reader leaves the graphics driver loaded, and Intel's (32.0.101.8860) goes down while it is being
        /// unloaded, which Windows would report as a crash each time the viewer is closed. By now the window is closed and all is saved.
        /// </summary>
        private static int End(int code)
        {
            TerminateProcess(Process.GetCurrentProcess().Handle, unchecked((uint)code));
            return code;
        }

        private static int compared, wrong;
        private static double worst, outside;

        // --navisworks ... --check: the triangles of each shape against the box Navisworks has for it.
        private static void Compare(List<double> corners, double[] box)
        {
            compared++;
            double off = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                double low = double.MaxValue, high = double.MinValue;
                for (int at = axis; at < corners.Count; at += 3) { low = Math.Min(low, corners[at]); high = Math.Max(high, corners[at]); }
                off = Math.Max(off, Math.Max(Math.Abs(low - box[axis]), Math.Abs(high - box[axis + 3])));
                outside = Math.Max(outside, Math.Max(box[axis] - low, high - box[axis + 3]));
            }
            worst = Math.Max(worst, off);
            if (off > 0.05) wrong++;
        }

        // What the add-in's worker does, as far as the app can see.
        private static int FakeRevit()
        {
            string folder = Environment.GetEnvironmentVariable(I2rJob.EnvironmentName) ?? "";
            if (folder.Length == 0) return 1;
            I2rJob job = I2rJob.Read(folder);
            string work = I2rJob.NewWork();
            Directory.CreateDirectory(work);
            File.WriteAllText(Path.Combine(work, "stand-in.rvt"), "a copy");
            var status = new I2rStatus();
            while (job.Next(status))
            {
                int index = status.Item;
                status.Stage = "Reading the elements";
                status.Phase = I2rStatus.Reviewing;
                status.Total = 4;
                if (job.Items[index].Source.Contains("slow"))
                {
                    status.Write(job);
                    using (File.Create(job.Items[index].Scene + ".new")) Thread.Sleep(60000);
                }
                for (status.Seen = 1; status.Seen <= 4; status.Seen++) { status.Write(job); Thread.Sleep(120); }
                bool ok = !job.Items[index].Source.Contains("bad");
                if (ok) MakeScene(job.Items[index].Scene, job.Items[index].Source, 40, First, 0, null);
                if (ok && job.Items[index].Sheets)
                {
                    status.Phase = I2rStatus.Sheets;
                    status.Seen = 0;
                    status.Write(job);
                    MakeSheets(job.Items[index].Scene, 3, true);
                }
                status.Outcomes[index] = new I2rOutcome { Ok = ok, Message = ok ? "read" : "not a model" };
                status.Write(job);
                if (!ok) break;
            }
            I2rJob.ClearWork(Process.GetCurrentProcess().Id);
            status.State = I2rStatus.Done;
            status.Write(job);
            return 0;
        }

        private static readonly string[] First = { "Walls", "Floors", "Structural Foundations", "Structural Columns", "Pipes", "Generic Models" };
        private static readonly string[] Second = { "Walls", "Ducts", "Windows" };
        private static readonly int[] Coats =
        {
            I2rSceneWriter.Coat(0xC0, 0x90, 0x40, 0), I2rSceneWriter.Coat(0x90, 0x90, 0x88, 0), I2rSceneWriter.Coat(0x70, 0x58, 0x48, 0),
            I2rSceneWriter.Coat(0x30, 0x60, 0xC0, 0), I2rSceneWriter.Coat(0x20, 0x90, 0x50, 0), I2rSceneWriter.Coat(0xA0, 0xA0, 0xA0, 0),
        };

        /// <summary>A made-up model: rows of boxes and round columns, a category to each row. Windows are of glass. Feet, Z up.</summary>
        private static void MakeScene(string path, string model, int count, string[] categories, double south, double[] shared, bool materials = false, bool lights = false)
        {
            using (var writer = new I2rSceneWriter(path) { Copy = (from, to) => { File.Copy(from, to + ".png", true); return Path.GetFileName(to) + ".png"; } })
            {
                int bricks = !materials ? 0 : writer.Finish(new I2rFinish { Gloss = 0.1, Picture = Bricks(), Bump = lights ? Bricks() : "", BumpDepth = 0.004 }), steel = !materials ? 0 : writer.Finish(new I2rFinish { Gloss = 0.8, Metal = true, Paint = new[] { 0.75, 0.76, 0.78 }, Reflect0 = 0.6, Reflect90 = 0.9 });
                // CoordScape's light fittings: a glowing lens, and a downlight with a photometric web over each Generic Model.
                int lens = !lights ? 0 : writer.Finish(new I2rFinish { Gloss = 0.5, Paint = new[] { 1.0, 0.97, 0.9 }, Glow = 3000, GlowColour = new[] { 1.0, 0.92, 0.75 } });
                if (shared != null) writer.Place(shared);
                for (int index = 0; index < count; index++)
                {
                    int kind = index % categories.Length, along = index / categories.Length;
                    string category = categories[kind];
                    writer.Begin(new I2rPart { Id = (1000 + index).ToString(), Category = category, Family = "Family", Type = "T" + along % 3, Name = "One\t" + index, Class = "IfcWall", Level = kind < 3 ? "Level 1" : "", Tint = index % 7 == 0 ? "#ff8000" : "" });
                    double x = 5000000 + along % 40 * 10, y = 300 - south + kind * 12 + along / 40 * 80, high = 4 + kind * 2;
                    int coat = category == "Windows" ? I2rSceneWriter.Coat(0x80, 0xC0, 0xE8, 70) : Coats[kind];
                    if (lights && category == "Floors" && along % 2 == 0) writer.Light(new I2rLight { Kind = 3, Web = Web(), Lumens = 4000, At = new[] { x + 9, y + 7.5, high + 9 }, Colour = new[] { 1.0, 0.85, 0.65 } });
                    if (category == "Structural Columns" || category == "Pipes" || category == "Ducts")
                    {
                        var round = new List<double>();
                        var sides = new List<int>();
                        for (int step = 0; step < 24; step++)
                        {
                            double turn = step * Math.PI / 12;
                            round.AddRange(new[] { x + 2 * Math.Cos(turn), y + 2 * Math.Sin(turn), 0, x + 2 * Math.Cos(turn), y + 2 * Math.Sin(turn), high });
                            int a = step * 2, b = (step + 1) % 24 * 2;
                            sides.AddRange(new[] { a, b, b + 1, a, b + 1, a + 1 });
                        }
                        writer.Shape(round.ToArray(), sides.ToArray(), coat, category == "Ducts" || category == "Structural Columns" ? steel : 0);
                    }
                    else if (index != 7) // one with nothing to draw
                    {
                        var box = new double[24];
                        for (int corner = 0; corner < 8; corner++)
                        {
                            box[corner * 3] = x + ((corner & 1) > 0 ? 8 : 0);
                            box[corner * 3 + 1] = y + ((corner & 2) > 0 ? 3 : 0);
                            box[corner * 3 + 2] = (corner & 4) > 0 ? high : 0;
                        }
                        // Outwards all round, as Revit gives them.
                        writer.Shape(box, new[] { 0, 3, 1, 0, 2, 3, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 7, 3, 2, 6, 7, 0, 6, 2, 0, 4, 6, 1, 3, 7, 1, 7, 5 }, coat, category == "Walls" ? bricks : category == "Generic Models" ? lens : 0);
                    }
                    writer.End();
                }
                writer.Finish(model, "2024");
            }
        }

        /// <summary>A downlight's photometric web (IES, LM-63): most of its light straight down, none above.</summary>
        private static string Web()
        {
            string file = Path.Combine(Path.GetTempPath(), "revobim sample downlight.ies");
            File.WriteAllText(file, "IESNA:LM-63-2002\r\n[TEST] RevoBIM viewer check\r\nTILT=NONE\r\n1 1000 1 5 1 1 2 0.6 0.6 0\r\n1 1 30\r\n0 22.5 45 67.5 90\r\n0\r\n300 280 200 80 0\r\n");
            return file;
        }

        /// <summary>
        /// CoordScape's live file as the add-in writes it. Update 1: three parts. Update 2: the first as it was, the second written again with more
        /// elements, the third gone from the view, and Revit's camera looking at the model from the south west.
        /// </summary>
        private static void Live(string path, int update)
        {
            string folder = Path.GetDirectoryName(path), model = Path.Combine(Path.GetTempPath(), "revobim sample Live.rvt");
            Directory.CreateDirectory(folder);
            File.WriteAllText(model, "a model");
            var live = new CsLive { Model = "Live", View = "{3D}", Revit = "2024", Update = update, Said = "made up" };
            void Part(string key, int index, int count, string[] kinds, double south)
            {
                string file = CsLive.SceneName("check", index, update);
                MakeScene(Path.Combine(folder, file), model, count, kinds, south, null, true, true);
                live.Parts.Add(new CsPart { Key = key, File = file, Count = count });
            }
            if (update == 1)
            {
                // Revit's camera when the live view opens: taken. Later ones are not followed unless asked.
                live.Camera = new[] { 5000000 + 200.0, 300 - 150.0, 60, -0.6, 0.7, -0.4, -0.25, 0.3, 0.92, 1, 0 };
                Part("p1", 1, 30, First, 0);
                Part("p2", 2, 20, Second, 60);
                Part("p3", 3, 10, Second, 120);
            }
            else
            {
                live.Parts.Add(new CsPart { Key = "p1", File = CsLive.SceneName("check", 1, 1), Count = 30 });
                // Update 3: the second part changed again, the camera as it was.
                Part("p2", 2, update == 2 ? 25 : 24, Second, 60);
                double ex = 1, ey = 1, ez = -0.4, size = Math.Sqrt(ex * ex + ey * ey + ez * ez);
                live.Camera = new[] { 5000000 - 60.0, 300 - 120.0, 40, ex / size, ey / size, ez / size, 0.25, 0.25, 0.935, 1, 0 };
                // Auto Sync on, and a section box: origin, X, Y and Z, Min and Max, feet.
                live.Auto = true;
                live.Box = new double[] { 5000000, 300, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, -20, -20, -5, 80, 80, 30 };
            }
            // CoordScape 1.12: a DWG's linework under the model (a grid, red one way and black the other) and a point cloud over it (a
            // level sheet of points, 40 ft up, coloured across), written once and listed with every update.
            string lines = CsExtraWriter.NameOf("check", "d1", 1, false), cloud = CsExtraWriter.NameOf("check", "c2", 1, true);
            if (update == 1)
            {
                using (var writer = new CsExtraWriter(Path.Combine(folder, lines)))
                {
                    for (int n = 0; n <= 12; n++)
                    {
                        writer.Add(5000000 + n * 5, 300, -2, 255, 0, 0); writer.Add(5000000 + n * 5, 360, -2, 255, 0, 0);
                        writer.Add(5000000, 300 + n * 5, -2, 0, 0, 0); writer.Add(5000060, 300 + n * 5, -2, 0, 0, 0);
                    }
                    writer.Finish();
                }
                using (var writer = new CsExtraWriter(Path.Combine(folder, cloud)))
                {
                    for (int x = 0; x < 200; x++) for (int y = 0; y < 200; y++) writer.Add(5000000 + x * 0.3, 300 + y * 0.3, 40 + (x + y) * 0.005, (byte)(x * 255 / 199), (byte)(y * 255 / 199), 120);
                    writer.Finish();
                }
            }
            live.Extras.Add(new CsExtra { Kind = "lines", Key = "d1", File = lines, Name = "Survey.dwg", Count = 52 });
            live.Extras.Add(new CsExtra { Kind = "cloud", Key = "c2", File = cloud, Name = "Scan one.rcp", Count = 40000 });
            live.Write(path);
        }

        /// <summary>Sheets as Revit would have made them; the last one could not be.</summary>
        private static void MakeSheets(string scene, int count, bool published)
        {
            Directory.CreateDirectory(I2rScene.FilesOf(scene));
            var sheets = new I2rSheets { All = count, Published = published, Finished = true, LinksMissing = 1 };
            for (int index = 1; index <= count; index++)
            {
                var one = new I2rSheet { Number = "M-" + (100 + index), Name = new[] { "Ground floor ductwork layout", "Plant room sections and details", "Roof plan" }[index % 3], Revision = index % 2 == 0 ? "P0" + index : "" };
                if (index == count && count > 1) one.Trouble = "Revit made no PDF of it";
                else MakePdf(Path.Combine(I2rScene.FilesOf(scene), one.File = "sheet" + index.ToString("0000") + ".pdf"), one.Number, one.Name);
                sheets.Sheets.Add(one);
            }
            sheets.Write(scene);
        }

        /// <summary>An A1 sheet with a border, a title block, a grid of lines and small text.</summary>
        private static void MakePdf(string path, string number, string name)
        {
            var draw = new StringBuilder("2 w 40 40 2304 1604 re S 1800 40 544 220 re S BT /F 60 Tf 1830 150 Td (" + number + ") Tj ET BT /F 26 Tf 1830 80 Td (" + name + ") Tj ET 0.5 w 0.1 0.3 0.7 RG\n");
            for (int at = 0; at < 30; at++) draw.Append(100 + at * 50).Append(" 400 m ").Append(100 + at * 50).Append(" 1500 l S 100 ").Append(400 + at * 38).Append(" m 1550 ").Append(400 + at * 38).Append(" l S\n");
            draw.Append("0.8 0.2 0.1 RG 6 w 300 600 900 500 re S\nBT /F 5 Tf 320 1080 Td (Ductwork 600 x 400 at high level, BOD +3.250) Tj ET");
            string[] parts = { "<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 2384 1684]/Contents 4 0 R/Resources<</Font<</F 5 0 R>>>>>>",
                               "<</Length " + draw.Length + ">>stream\n" + draw + "\nendstream", "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>" };
            var file = new StringBuilder("%PDF-1.4\n");
            var places = new List<int>();
            for (int index = 0; index < parts.Length; index++) { places.Add(file.Length); file.Append(index + 1).Append(" 0 obj").Append(parts[index]).Append("endobj\n"); }
            int start = file.Length;
            file.Append("xref\n0 6\n0000000000 65535 f \n").Append(string.Concat(places.Select(at => at.ToString("0000000000") + " 00000 n \n"))).Append("trailer<</Size 6/Root 1 0 R>>\nstartxref\n" + start + "\n%%EOF");
            File.WriteAllText(path, file.ToString(), Encoding.ASCII);
        }

        /// <summary>A picture of bricks, a metre wide.</summary>
        private static string Bricks()
        {
            string path = Path.Combine(Path.GetTempPath(), "revobim sample bricks.png");
            var drawing = new System.Windows.Media.DrawingVisual();
            using (var pen = drawing.RenderOpen())
            {
                pen.DrawRectangle(System.Windows.Media.Brushes.Gainsboro, null, new Rect(0, 0, 512, 512));
                for (int row = 0; row < 12; row++)
                    for (int brick = -1; brick < 5; brick++)
                        pen.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)(150 + (row * 7 + (brick + 4) % 4 * 13) % 30), 74, 56)), null, new Rect(brick * 128 + row % 2 * 64 + 3, row * 42.67 + 3, 122, 36.67));
            }
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(512, 512, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(path)) encoder.Save(stream);
            return path;
        }

        private static int SelfTest(string report)
        {
            Settings.Keep = false;
            var text = new StringBuilder();
            int failed = 0;
            void Check(string what, bool ok)
            {
                text.AppendLine((ok ? "PASS " : "FAIL ") + what);
                if (!ok) failed++;
            }
            try
            {
                Reading(Check);
                Placing(Check);
            }
            catch (Exception error) { Check(error.ToString(), false); }
            text.AppendLine("Revit found: " + string.Join("; ", RevitInstall.Find()));
            text.AppendLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
            if (report.Length > 0) File.WriteAllText(report, text.ToString());
            return failed == 0 ? 0 : 1;
        }

        private static void Reading(Action<string, bool> check)
        {
            string folder = Path.Combine(Path.GetTempPath(), "revobim_rvv_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
            try
            {
                string rvt = Path.Combine(folder, "a.rvt"), bad = Path.Combine(folder, "bad.rvt"), last = Path.Combine(folder, "c.rvt"), path = Scenes.For(rvt);
                foreach (string file in new[] { rvt, bad, last }) File.WriteAllText(file, "a model");
                check("a model not read yet has nothing to show", Scenes.Find(rvt, true, out bool touched) == null);
                var batch = new Batch(new[] { rvt, bad, last }.Select(file => new BatchRow { Source = file, Scene = Scenes.For(file), Sheets = file == rvt }).ToList(), typeof(Program).Assembly.Location, "--fakerevit", false, false) { PollMilliseconds = 50 };
                bool told = false;
                batch.Changed = () => told = told || Batch.AnyRunning();
                batch.Run();
                string states = string.Join(",", batch.Rows.Select(row => row.State));
                check("Revit is sent to read RVTs, and one it cannot read costs only itself: " + states, states == "Done,Failed,Done");
                check("while it reads, the converter can see that a Revit is at work, and not after", told && !Batch.AnyRunning());
                string slow = Path.Combine(folder, "slow.rvt"), half = Scenes.For(slow) + ".new", copies = Path.GetDirectoryName(I2rJob.NewWork());
                File.WriteAllText(slow, "a model");
                int Copies() { return Directory.GetFiles(copies, "stand-in.rvt", SearchOption.AllDirectories).Length; }
                var halted = new Batch(new List<BatchRow> { new BatchRow { Source = slow, Scene = Scenes.For(slow) } }, typeof(Program).Assembly.Location, "--fakerevit", false, false) { PollMilliseconds = 50 };
                halted.Start();
                for (int wait = 0; wait < 200 && !File.Exists(half); wait++) Thread.Sleep(50);
                bool had = File.Exists(half) && Copies() == 1;
                halted.StopAndWait();
                check("a read that is stopped, or the app closed, leaves no copy and no half written shapes", had && !halted.Running && halted.Rows[0].State == RowState.Stopped && !File.Exists(half) && Copies() == 0);
                I2rSheets sheets = I2rSheets.Read(path);
                check("the sheets come with it when asked for, and only then", sheets != null && sheets.Finished && sheets.Published && sheets.All == 3 && sheets.LinksMissing == 1 && sheets.Sheets.Count == 3 && sheets.Sheets[1].Number == "M-102" && sheets.Sheets[2].File == "" && I2rSheets.Read(Scenes.For(last)) == null);
                var pictures = new SheetPictures();
                SheetPictures.Picture Ask(string what) { return pictures.Get(new Uri(SheetPictures.Address(path) + what)).GetAwaiter().GetResult(); }
                string Dots(SheetPictures.Picture one) { using (var stream = new MemoryStream(one.Bytes)) { var bits = System.Windows.Media.Imaging.BitmapDecoder.Create(stream, 0, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0]; return bits.PixelWidth + "x" + bits.PixelHeight; } }
                SheetPictures.Picture all = Ask("sheet0001.pdf?wide=2400");
                string part = Dots(Ask("sheet0001.pdf?x=100&y=100&w=200&h=100&wide=1600&high=800&turn=3"));
                check("Windows draws a sheet from its PDF: " + Dots(all) + ", " + all.Size, (Dots(all).StartsWith("2399x169") || Dots(all).StartsWith("2400x169") || Dots(all).StartsWith("2401x169")) && all.Size.StartsWith("3178.6"));
                check("and a part of it as sharp as asked: " + part, part == "1600x800" || part == "1601x801" || part == "1600x801");
                Ask("sheet0001.pdf?small=1");
                check("its small picture is kept", File.Exists(Path.Combine(I2rScene.FilesOf(path), "sheet0001.png")));
                bool refused = false;
                try { Ask("..%2F..%2Fsheet0001.pdf"); } catch (FileNotFoundException) { refused = true; }
                check("nothing but sheets can be had that way", refused);
                I2rScene scene = Scenes.Find(rvt, true, out touched);
                check("what it read comes back, with what has no shape counted apart", scene != null && !touched && scene.Parts.Count == 39 && scene.Shapeless == 1 && scene.Parts[0].Name == "One 0" && scene.Parts[0].Level == "Level 1" && scene.Revit == "2024");
                check("and where it lies: " + string.Join(" ", scene.Origin), scene.Origin[0] == 5000000 && scene.Origin[1] == 300 && scene.Shared[3] == 1);
                using (var file = new BinaryReader(File.OpenRead(path)))
                {
                    file.ReadBytes(12);
                    int corners = file.ReadInt32(), used = file.ReadInt32();
                    // Boxes have sharp edges, so three copies of each corner; a round side is smooth, so one.
                    check("corners are shared only where the shape is smooth: " + corners, corners == 26 * 24 + 13 * 48 && used == 26 * 36 + 13 * 144);
                    float[] box = Enumerable.Range(0, 6).Select(_ => file.ReadSingle()).ToArray();
                    check("far from nought nothing is lost, in metres with Y up: " + string.Join(" ", box.Select(one => one.ToString("0.000", CultureInfo.InvariantCulture))),
                          Math.Abs(box[3] - box[0] - 70 * 0.3048) < 0.01 && Math.Abs(box[4] - 14 * 0.3048) < 0.001 && box[1] == 0 && box[5] <= 0.001);
                    file.BaseStream.Seek(corners * 20, SeekOrigin.Current);
                    check("a corner has its material's colour", file.ReadInt32() == Coats[0]);
                    file.BaseStream.Seek(corners * 4 - 4 + used * 4, SeekOrigin.Current);
                    check("the file ends where it should", file.ReadInt32() == 0 && file.ReadInt32() == 39 && file.ReadInt32() == used / 3 && file.BaseStream.Length - file.BaseStream.Position == 39 * 24);
                }
                string many = Path.Combine(folder, "many.r3d");
                using (var writer = new I2rSceneWriter(many))
                {
                    int[] numbers = Enumerable.Range(0, 300).Select(n => writer.Finish(new I2rFinish { Gloss = n / 300.0 })).ToArray();
                    check("254 different finishes, the same one only once, and no more", numbers[0] == 1 && numbers[253] == 254 && numbers[254] == 0 && writer.Finish(new I2rFinish { Gloss = 10 / 300.0 }) == 11);
                    writer.Begin(new I2rPart());
                    writer.Shape(new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new[] { 0, 1, 2 }, 0, 128);
                    writer.End();
                    writer.Finish(rvt, "2024");
                }
                byte[] written = File.ReadAllBytes(many);
                check("a corner has the number of its finish", (sbyte)written[12 + 8 + 24 + 36 + 3] == -1 && File.ReadAllLines(I2rScene.MaterialsOf(many)).Length == 254);
                check("glass keeps its transparency", I2rSceneWriter.Coat(1, 2, 3, 100) == 0x030201 && (uint)I2rSceneWriter.Coat(1, 2, 3, 0) == 0xFF030201);
                File.SetLastWriteTimeUtc(rvt, DateTime.UtcNow.AddDays(1));
                check("a new date alone is only remarked on", Scenes.Find(rvt, false, out touched) != null && touched);
                File.AppendAllText(rvt, "!");
                check("a model saved again has to be read again", Scenes.Find(rvt, true, out touched) == null);
                File.WriteAllBytes(rvt, new byte[(1 << 22) - 5].Concat(Encoding.Unicode.GetBytes("Format: 2024\r\nBuild")).Concat(new byte[90]).ToArray());
                check("the Revit it was saved in is found: " + Scenes.SavedIn(rvt), Scenes.SavedIn(rvt) == 2024);
                var revits = new List<RevitInstall> { new RevitInstall { Year = "2026" }, new RevitInstall { Year = "2023" }, new RevitInstall { Year = "2024", Problem = "x" } };
                check("the right Revit reads it", Scenes.Reader(revits, 2023).Year == "2023" && Scenes.Reader(revits, 2024).Year == "2026" && Scenes.Reader(revits, 2027) == null);
            }
            finally
            {
                Directory.Delete(folder, true);
                if (Directory.Exists(Scenes.Folder)) Directory.Delete(Scenes.Folder, true);
            }
        }

        private static void Placing(Action<string, bool> check)
        {
            const double foot = 0.3048;
            // Turned 30 degrees and moved, each its own way. One point of the world has to come out the same by both.
            I2rScene Make(double east, double north, double up, double degrees, double x, double y, double z)
            {
                return new I2rScene { Shared = new[] { east, north, up, Math.Cos(degrees * Math.PI / 180), Math.Sin(degrees * Math.PI / 180) }, Origin = new[] { x, y, z } };
            }
            double[] World(I2rScene s, double[] p) // of a point given in the model's own feet
            {
                double[] t = s.Shared;
                return new[] { t[0] + t[3] * p[0] - t[4] * p[1], t[1] + t[4] * p[0] + t[3] * p[1], t[2] + p[2] };
            }
            I2rScene one = Make(1000, 2000, 50, 30, 10, 20, 5), two = Make(1100, 1900, 40, 75, -7, 3, 2);
            double[] at = ViewerMain.Place(one, two, 1), local = { 4, 1.5, -6 }; // metres in the page's way: x, up, towards the viewer
            double cos = Math.Cos(at[3]), sin = Math.Sin(at[3]);
            double[] page = { local[0] * cos + local[2] * sin + at[0], local[1] + at[1], -local[0] * sin + local[2] * cos + at[2] };
            double[] Feet(I2rScene s, double[] p) { return new[] { s.Origin[0] + p[0] / foot, s.Origin[1] - p[2] / foot, s.Origin[2] + p[1] / foot }; }
            double[] a = World(one, Feet(one, page)), b = World(two, Feet(two, local));
            check("shared coordinates: one point of the world is in one place on the page: " + string.Join(" ", a.Select(v => v.ToString("0.000", CultureInfo.InvariantCulture))), Enumerable.Range(0, 3).All(n => Math.Abs(a[n] - b[n]) < 1e-6));
            double[] inner = ViewerMain.Place(one, two, 2);
            check("internal origin to internal origin", Math.Abs(inner[0] + 17 * foot) < 1e-9 && Math.Abs(inner[1] + 3 * foot) < 1e-9 && Math.Abs(inner[2] - 17 * foot) < 1e-9 && inner[3] == 0);
            check("automatic is by shared coordinates", ViewerMain.Place(one, two, 0).SequenceEqual(at));
            I2rScene lost = Make(1700000, 630000, 0, 0, 0, 0, 0);
            check("unless those put it far off", ViewerMain.Place(one, lost, 0).SequenceEqual(ViewerMain.Place(one, lost, 2)));
            check("IFC classes become the Revit categories they are converted to", NavisReader.Category("IfcPipeSegment") == "Pipes" && NavisReader.Category("IfcWall") == "Walls" && NavisReader.Category("IfcBuildingElementProxy") == "IfcBuildingElementProxy");
            check("the first one stays where it is", ViewerMain.Place(one, one, 1).All(v => v == 0));
        }

        // ============================================================ pictures of the page

        /// <summary>The window round the page, which itself is not in it.</summary>
        private static void Frame(Window window, string path)
        {
            var content = (FrameworkElement)window.Content;
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(path)) encoder.Save(stream);
        }

        /// <summary>
        /// A wall and a window of glass, in millimetres, on a map: 10 m east of the first made-up model's corner, 5 m north of it and 2 m up, and turned a quarter,
        /// so the wall's 4 m go north.
        /// </summary>
        private static readonly string[] SampleIfc =
        {
            "ISO-10303-21;", "HEADER;", "FILE_DESCRIPTION(('ViewDefinition [CoordinationView]'),'2;1');", "FILE_NAME('','',(''),(''),'','','');", "FILE_SCHEMA(('IFC4'));", "ENDSEC;", "DATA;",
            "#1=IFCPROJECT('0000000000000000000001',$,'P',$,$,$,$,(#8),#7);", "#2=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);", "#3=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);", "#4=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);",
            "#5=IFCPROJECTEDCRS('EPSG:27700',$,$,$,$,$,#4);", "#6=IFCMAPCONVERSION(#8,#5,1524000.,91.44,0.,0.,1.,$);", "#7=IFCUNITASSIGNMENT((#2,#3));",
            "#8=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#9,$);", "#9=IFCAXIS2PLACEMENT3D(#10,$,$);", "#10=IFCCARTESIANPOINT((0.,0.,0.));",
            "#11=IFCLOCALPLACEMENT($,#9);", "#12=IFCSITE('0000000000000000000002',$,'Site',$,$,#11,$,$,.ELEMENT.,$,$,$,$,$);", "#13=IFCBUILDING('0000000000000000000003',$,'Building',$,$,#11,$,$,.ELEMENT.,$,$,$);",
            "#14=IFCBUILDINGSTOREY('0000000000000000000004',$,'Roof level',$,$,#11,$,$,.ELEMENT.,0.);",
            "#15=IFCRELAGGREGATES('0000000000000000000005',$,$,$,#1,(#12));", "#16=IFCRELAGGREGATES('0000000000000000000006',$,$,$,#12,(#13));", "#17=IFCRELAGGREGATES('0000000000000000000007',$,$,$,#13,(#14));",
            "#20=IFCCARTESIANPOINT((5000.,-10000.,2000.));", "#21=IFCAXIS2PLACEMENT3D(#20,$,$);", "#22=IFCLOCALPLACEMENT(#11,#21);", "#23=IFCCARTESIANPOINT((2000.,100.));", "#24=IFCAXIS2PLACEMENT2D(#23,$);",
            "#25=IFCRECTANGLEPROFILEDEF(.AREA.,$,#24,4000.,200.);", "#26=IFCDIRECTION((0.,0.,1.));", "#27=IFCEXTRUDEDAREASOLID(#25,#9,#26,3000.);", "#28=IFCSHAPEREPRESENTATION(#8,'Body','SweptSolid',(#27));", "#29=IFCPRODUCTDEFINITIONSHAPE($,$,(#28));",
            "#30=IFCWALL('0000000000000000000008',$,'Wall one',$,$,#22,#29,'4711',$);", "#31=IFCWALLTYPE('0000000000000000000009',$,'Brick 200',$,$,$,$,$,$,.STANDARD.);", "#32=IFCRELDEFINESBYTYPE('0000000000000000000010',$,$,$,(#30),#31);",
            "#40=IFCCARTESIANPOINT((5000.,-14000.,2000.));", "#41=IFCAXIS2PLACEMENT3D(#40,$,$);", "#42=IFCLOCALPLACEMENT(#11,#41);", "#43=IFCEXTRUDEDAREASOLID(#25,#9,#26,1500.);", "#44=IFCSHAPEREPRESENTATION(#8,'Body','SweptSolid',(#43));",
            "#45=IFCPRODUCTDEFINITIONSHAPE($,$,(#44));", "#46=IFCWINDOW('0000000000000000000011',$,'Window one',$,$,#42,#45,$,1500.,4000.,$,$,$);", "#47=IFCCOLOURRGB($,0.5,0.75,0.9);",
            "#48=IFCSURFACESTYLERENDERING(#47,0.7,$,$,$,$,$,$,.NOTDEFINED.);", "#49=IFCSURFACESTYLE('Glass',.BOTH.,(#48));", "#50=IFCSTYLEDITEM(#43,(#49),$);",
            "#51=IFCRELCONTAINEDINSPATIALSTRUCTURE('0000000000000000000012',$,$,$,(#30,#46),#14);", "ENDSEC;", "END-ISO-10303-21;",
        };

        private static int View(string rvt, string png, string[] how)
        {
            string unread = Path.Combine(Path.GetTempPath(), "revobim sample Unread.rvt");
            Settings.Keep = rvt != "sample" && rvt != "ifc" && rvt != "empty" && rvt != "unread" && rvt != "live";
            string livePath = Path.Combine(Scenes.Folder, "coordscape_check.live");
            if (rvt == "live") Live(livePath, 1);
            var files = new List<string>();
            if (rvt == "sample")
            {
                foreach (string name in new[] { "Structure", "Services" })
                {
                    string file = Path.Combine(Path.GetTempPath(), "revobim sample " + name + ".rvt");
                    File.WriteAllText(file, "a model");
                    files.Add(file);
                }
                MakeScene(Scenes.For(files[0]), files[0], how.Contains("big") ? 60000 : 1500, First, 0, null, true);
                MakeScene(Scenes.For(files[1]), files[1], 90, Second, 60, null, true);
                MakeSheets(Scenes.For(files[0]), 6, true);
            }
            else if (rvt == "ifc")
            {
                foreach (string name in new[] { "Structure.rvt", "Walls.ifc" }) files.Add(Path.Combine(Path.GetTempPath(), "revobim sample " + name));
                File.WriteAllText(files[0], "a model");
                MakeScene(Scenes.For(files[0]), files[0], 40, First, 0, null);
                File.WriteAllLines(files[1], SampleIfc);
            }
            else if (Settings.Keep) files.AddRange(rvt.Split('|'));
            if (!Settings.Keep) Settings.Set("theme", how.Contains("light") ? "light" : "dark");
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var window = new ViewerMain { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, ShowActivated = false };
            if (rvt == "live") window.LiveFile = livePath;
            if (how.Contains("narrow")) { window.Width = window.MinWidth; window.Height = window.MinHeight; }
            if (how.Contains("dialog"))
            {
                // Only the question, with its frame.
                var asked = InsertionPoint.Make(new[] { "Services.ifc", "Steelwork.nwc" }, "Structure.rvt", InsertionPoint.Automatic, _ => { });
                asked.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                asked.ContentRendered += (s, e) => { Frame(asked, png); Environment.Exit(0); };
                asked.Show();
                app.Run();
            }
            var log = new StringBuilder();
            int code = 0;
            window.Loaded += async (s, e) =>
            {
                try
                {
                    Stopwatch clock = Stopwatch.StartNew();
                    if (rvt == "live") window.Live();
                    else window.Open(files, false, how.Contains("origin") ? InsertionPoint.Origin : how.Contains("shared") || rvt == "ifc" ? InsertionPoint.Shared : InsertionPoint.Automatic);
                    if (rvt == "unread")
                    {
                        File.WriteAllText(unread, "a model " + Guid.NewGuid().ToString("N").Substring(0, new Random().Next(1, 30)));
                        File.Delete(Scenes.For(unread));
                        await window.Run(new List<BatchRow> { new BatchRow { Source = unread, Scene = Scenes.For(unread) } }, typeof(Program).Assembly.Location, "--fakerevit");
                    }
                    string trouble = rvt == "empty" ? "" : await window.Await(TimeSpan.FromMinutes(rvt == "live" ? 1 : 5));
                    if (rvt == "live") log.AppendLine("live opened: " + trouble + " " + await window.Try("JSON.stringify(viewer.state)") + " " + await window.Try("document.getElementById('waitText').textContent"));
                    // Those that had to be copied or read first come one after another.
                    while (files.Count > 1 && clock.Elapsed.TotalMinutes < 5 && await window.Try("viewer.state.models") != files.Count.ToString()) await Task.Delay(200);
                    if (rvt == "empty") await Task.Delay(4000);
                    if (rvt == "live")
                    {
                        // Three parts are on show. The second update writes the second part again, takes the third away and turns the camera.
                        while (clock.Elapsed.TotalMinutes < 2 && await window.Try("viewer.state.models") != "3") await Task.Delay(200);
                        string before = await window.Try("JSON.stringify(viewer.state)"), eye = await window.Try("viewer.eye.position.toArray().map(v => v.toFixed(2)).join(' ')");
                        // Opened for the first time: every element is in the view.
                        string fits = await window.Try("(() => { let out = 0, n = 0; for (let i = 0; i < viewer.state.total; i++) { const s = viewer.size(i); if (!(s[3] > s[0])) continue; n++; for (const p of [[s[0], s[1], s[2]], [s[3], s[4], s[5]]]) { const q = new viewer.T.Vector3(...p).project(viewer.eye); if (Math.abs(q.x) > 1.001 || Math.abs(q.y) > 1.001 || q.z > 1) out++; } } return n + ' elements, ' + out + ' corners out'; })()");
                        bool fitOk = fits.EndsWith(" 0 corners out\"", StringComparison.Ordinal);
                        log.AppendLine((fitOk ? "PASS" : "FAIL") + " opened for the first time, the whole live model fits the view (" + fits + ")");
                        if (!fitOk) code = 1;
                        log.AppendLine("update 1: " + before + " eye " + eye);
                        // CoordScape 1.12: the DWG's lines and the point cloud are up; a click on the cloud selects it and opens its
                        // colouring; By height colours its points again; Clash Analysis is a button of its own colour that takes a click.
                        string ups = "";
                        for (int wait = 0; wait < 100; wait++) { ups = await window.Try("viewer.extras.state.map(s => s.kind + ' ' + s.n + ' ' + s.up).join(', ')"); if (ups == "\"lines 52 true, cloud 40000 true\"") break; await Task.Delay(100); }
                        await window.Try("viewer.paintNow()");
                        string clicked = await window.Try("(() => { const p = viewer.project(viewer.extras.bounds('c2').getCenter(new viewer.T.Vector3())), r = viewer.canvas.getBoundingClientRect(); const at = n => { const e = new PointerEvent('pointerover', { clientX: n, clientY: n }); viewer.canvas.dispatchEvent(e); return [e.offsetX, e.offsetY]; }; const [a0, b0] = at(100), [a1, b1] = at(300), kx = (a1 - a0) / 200, ky = (b1 - b0) / 200; const o = { clientX: (p[0] - (a0 - 100 * kx)) / kx, clientY: (p[1] - (b0 - 100 * ky)) / ky, button: 0, pointerId: 1, bubbles: true }; window.madeUpScale = kx.toFixed(3) + ' ' + ky.toFixed(3) + ', dots ' + devicePixelRatio; viewer.canvas.dispatchEvent(new PointerEvent('pointerdown', o)); viewer.canvas.dispatchEvent(new PointerEvent('pointerup', o)); const c = viewer.extras.picked; return (c ? c.name : 'none') + ' ' + !document.getElementById('cloudPanel').hidden + ' ' + document.getElementById('cloudCount').textContent; })()");
                        log.AppendLine("a made-up click lands at a scale of " + await window.Try("window.madeUpScale"));
                        string toneBefore = await window.Try("(() => { viewer.extras.change('c2', { mode: 'scan' }); return Array.from(viewer.extras.picked.object.geometry.attributes.tone.array.slice(0, 3)).join(' '); })()");
                        string toned = await window.Try("(() => { const m = document.getElementById('cloudMode'); m.value = 'height'; m.dispatchEvent(new Event('change')); const c = viewer.extras.picked; return c.set.mode + ' ' + Array.from(c.object.geometry.attributes.tone.array.slice(0, 3)).join(' ') + ' ' + !document.getElementById('cloudHeight').hidden; })()");
                        bool extrasOk = ups == "\"lines 52 true, cloud 40000 true\"" && clicked == "\"Scan one.rcp true 40,000 points\"" && toneBefore == "\"0 0 120\"" && toned == "\"height 0 0 255 true\"";
                        log.AppendLine((extrasOk ? "PASS" : "FAIL") + " a DWG's lines and a point cloud are shown (" + ups + "), a click on the cloud selects it with its colouring (" + clicked + "), By height colours it again (" + toneBefore + " then " + toned + ")");
                        if (!extrasOk) code = 1;
                        string clashLook = await window.Try("(() => { const b = document.getElementById('clashButton'), r = b.getBoundingClientRect(), top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2), s = getComputedStyle(b); const hit = top === b || b.contains(top); if (hit) top.click(); const open = !document.getElementById('clashPanel').hidden; if (open) b.click(); return hit + ' ' + open + ' ' + document.getElementById('clashPanel').hidden + ' ' + s.cursor + ' ' + (s.backgroundImage.startsWith('linear-gradient') && s.backgroundImage !== getComputedStyle(document.getElementById('fit')).backgroundImage); })()");
                        bool clashOk = clashLook == "\"true true true pointer true\"";
                        log.AppendLine((clashOk ? "PASS" : "FAIL") + " Clash Analysis is on top where it is drawn, a click there opens it and another closes it, and it has a colour of its own (" + clashLook + ")");
                        if (!clashOk) code = 1;
                        Live(livePath, 2);
                        Stopwatch second = Stopwatch.StartNew();
                        string after = "";
                        while (second.Elapsed.TotalSeconds < 60)
                        {
                            await Task.Delay(200);
                            after = await window.Try("JSON.stringify(viewer.state)");
                            if (after.Contains("\\\"models\\\":2") && await window.Try("viewer.models.size") == "2" && await window.Try("document.body.dataset.ready") == "\"yes\"") break;
                        }
                        await Task.Delay(800);
                        after = await window.Try("JSON.stringify(viewer.state)");
                        string moved = await window.Try("viewer.eye.position.toArray().map(v => v.toFixed(2)).join(' ')"), lines = await window.Try("document.querySelectorAll('#models .model').length");
                        log.AppendLine("update 2 after " + second.Elapsed.TotalSeconds.ToString("0.0") + " s: " + after + " eye " + moved + ", model lines " + lines);
                        bool ok = after.Contains("\\\"models\\\":2") && after.Contains("\\\"total\\\":") && lines == "1" && moved == eye;
                        string totals = await window.Try("[...viewer.models.values()].map(m => m.count).join('+')");
                        // The first made-up model's eighth element has nothing to draw; in the second it is a duct, which has.
                        bool right = ok && totals == "\"29+25\"";
                        string kept = await window.Try("viewer.extras.state.map(s => s.kind + ' ' + s.up + ' ' + s.mode).join(', ') + ' ' + (viewer.extras.picked ? viewer.extras.picked.key : 'none')");
                        bool keptOk = kept == "\"lines true , cloud true height c2\"";
                        log.AppendLine((keptOk ? "PASS" : "FAIL") + " after an update the lines and the cloud are still up, the cloud selected and coloured as it was (" + kept + ")");
                        if (!keptOk) code = 1;
                        log.AppendLine((right ? "PASS" : "FAIL") + " the live model: one line, the changed part loaded again, the one gone taken away, the view left where it was though Revit's camera moved (" + totals + ")");
                        if (!right) code = 1;
                        // Auto Sync and the section box came with it; a face pulled out 10 feet goes to Revit when let go.
                        string sync = await window.Try("document.getElementById('sync').hidden + ' ' + document.getElementById('sync').className"), edges = await window.Try("document.querySelectorAll('#lines line.rbox').length");
                        await window.Try("viewer.rboxOn(true)");
                        await Task.Delay(300);
                        string rings = await window.Try("document.querySelectorAll('#lines .grip.ring').length");
                        string boxFile = CsLive.BoxOf(livePath);
                        if (File.Exists(boxFile)) File.Delete(boxFile);
                        await window.Try("viewer.pullBox(3, 3.048), viewer.letGoBox()");
                        for (int wait = 0; wait < 30 && !File.Exists(boxFile); wait++) await Task.Delay(100);
                        string sent = File.Exists(boxFile) ? File.ReadAllText(boxFile) : "";
                        double[] by = sent.Split('\t').Where(one => one.Length > 0).Select(one => double.Parse(one, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                        bool boxed = sync == "\"false on\"" && edges != "0" && edges != "\"0\"" && rings == "6" && by.Length == 6 && Math.Abs(by[3] - 10) < 1e-6 && by.Where((v, i) => i != 3).All(v => v == 0);
                        log.AppendLine((boxed ? "PASS" : "FAIL") + " Auto Sync shown on (" + sync + "), the section box drawn (" + edges + " edges, " + rings + " faces to pull), its max X face pulled 10 ft and sent (" + sent.Replace('\t', ' ') + ")");
                        if (!boxed) code = 1;
                        string autoFile = CsLive.AutoOf(livePath);
                        if (File.Exists(autoFile)) File.Delete(autoFile);
                        await window.Try("document.getElementById('sync').click()");
                        for (int wait = 0; wait < 30 && !File.Exists(autoFile); wait++) await Task.Delay(100);
                        string turned = File.Exists(autoFile) ? File.ReadAllText(autoFile) : "";
                        log.AppendLine((turned == "0" ? "PASS" : "FAIL") + " Auto Sync clicked off asks Revit to stop it (" + turned + ")");
                        if (turned != "0") code = 1;
                        if (File.Exists(boxFile)) File.Delete(boxFile);
                        if (File.Exists(autoFile)) File.Delete(autoFile);

                        // Update 3: a change to the model with Revit's camera as it was leaves the view where it is.
                        string still = await window.Try("viewer.eye.position.toArray().map(v => v.toFixed(3)).join(' ')");
                        Live(livePath, 3);
                        for (int wait = 0; wait < 300 && await window.Try("[...viewer.models.values()].map(m => m.count).join('+')") != "\"29+24\""; wait++) await Task.Delay(200);
                        await Task.Delay(1000);
                        string stayed = await window.Try("viewer.eye.position.toArray().map(v => v.toFixed(3)).join(' ')");
                        log.AppendLine((stayed == still ? "PASS" : "FAIL") + " a model change with the camera as it was leaves the view still (" + still + " then " + stayed + ")");
                        if (stayed != still) code = 1;

                        // Changing the model from the viewer: a selection asks Revit what it allows; the answer sets the edit bar; a move and a
                        // coordination issue go to Revit in feet.
                        string doFile = CsLive.DoOf(livePath), doneFile = CsLive.DoneOf(livePath);
                        // The asks come one at a time, in order: those before the one wanted (a selection's "can") are taken as Revit would.
                        async Task<CsAsk> Asked(string script, string verb = null)
                        {
                            if (File.Exists(doFile)) File.Delete(doFile);
                            await window.Try(script);
                            for (int wait = 0; wait < 60; wait++)
                            {
                                if (!File.Exists(doFile)) { await Task.Delay(100); continue; }
                                CsAsk read = CsAsk.Read(doFile);
                                File.Delete(doFile);
                                if (read != null && (verb == null || read.Verb == verb)) return read;
                            }
                            return null;
                        }
                        CsAsk canAsk = await Asked("viewer.pick([...viewer.models.values()][0].first + 1)");
                        bool canOk = canAsk != null && canAsk.Verb == "can" && canAsk.Ids.Count == 1;
                        if (canAsk != null) new CsAnswer { Verb = "can", Number = canAsk.Number, Ok = true, Can = "move,copy,rotate:z,split",
                            Lines = new List<string> { "Constraints\tLevel\tLevel 1\t0\t\t-1", "Constraints\tOffset\t0 mm\t0\tn\t-2", "Identity Data\tMark\tA-12\t0\ts\t1001", "Identity Data\tComments\t\t0\ts\t-3", "Dimensions\tWidth\t600 mm\t1\t\t-4" } }.Write(doneFile);
                        string bar = "";
                        for (int wait = 0; wait < 40; wait++)
                        {
                            bar = await window.Try("[document.getElementById('edit').hidden, document.getElementById('editMove').disabled, document.getElementById('editRotate').disabled, viewer.can].join(' ')");
                            if (bar == "\"false false false move,copy,rotate:z,split\"") break;
                            await Task.Delay(100);
                        }
                        canOk = canOk && bar == "\"false false false move,copy,rotate:z,split\"";
                        // Revit's properties came with the answer: grouped as Revit's Properties palette, and a star makes one a favourite, shown first.
                        string groups = await window.Try("[...document.querySelectorAll('#infoProps .group > .name')].map(e => e.firstChild.textContent).join('|')");
                        string favBefore = await window.Try("document.querySelectorAll('#infoProps .group.fav .param').length");
                        await window.Try("[...document.querySelectorAll('#infoProps .param')].find(p => p.children[1].textContent.startsWith('Mark')).firstChild.click()");
                        string starred = await window.Try("[...document.querySelectorAll('#infoProps .group > .name')].map(e => e.firstChild.textContent).join('|') + ' ' + [...document.querySelectorAll('#infoProps .group.fav .param b')].map(b => b.textContent).join('+')");
                        await window.Try("viewer.settings({ favourites: [] })");
                        // CoordScape 1.10: Favourites is always at the top (with how to add one while it is empty).
                        bool propsOk = groups == "\"\u2605 Favourites|Constraints|Identity Data|Dimensions\"" && favBefore == "0" && starred == "\"\u2605 Favourites|Constraints|Identity Data|Dimensions Mark\"";
                        log.AppendLine((propsOk ? "PASS" : "FAIL") + " Revit's properties are shown by group (" + groups + "), and a starred one is a favourite at the top (" + starred + ")");
                        if (!propsOk) code = 1;
                        // CoordScape 1.9: an instance parameter changed from the properties: typed where it is shown, Enter sends it to Revit.
                        CsAsk paramAsk = await Asked("(() => { const p = [...document.querySelectorAll('#infoProps .param')].find(p => p.children[1].textContent.startsWith('Mark')); p.children[2].click(); const i = p.querySelector('input'); i.value = 'B-7'; i.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true })); })()", "param");
                        string editable = await window.Try("[...document.querySelectorAll('#infoProps .param span.edit')].length");
                        if (paramAsk != null) new CsAnswer { Verb = "param", Number = paramAsk.Number, Ok = true, Text = "Mark set to \"B-7\" on 1 element.", Lines = new List<string> { "Identity Data\tMark\tB-7\t0\ts\t1001" } }.Write(doneFile);
                        string shownNow = "";
                        for (int wait = 0; wait < 30; wait++) { shownNow = await window.Try("viewer.propLines ? viewer.propLines.map(p => p.name + '=' + p.value).join(',') : ''"); if (shownNow.Contains("B-7")) break; await Task.Delay(100); }
                        bool paramOk = paramAsk != null && paramAsk.Text == "1001\tB-7" && paramAsk.Ids.Count == 1 && shownNow.Contains("Mark=B-7");
                        log.AppendLine((paramOk ? "PASS" : "FAIL") + " an instance parameter is changed from the properties: " + editable + " editable, Revit asked (" + (paramAsk == null ? "no ask" : paramAsk.Verb + " " + paramAsk.Text.Replace("\t", " = ")) + "), its answer shown (" + shownNow + ")");
                        if (!paramOk) code = 1;
                        // CoordScape 1.10: the workset is chosen from a list of the model's worksets.
                        CsAsk worksetAsk = await Asked("(() => { viewer.showProps(['Identity Data\\tWorkset\\tShared Levels\\t0\\tw\\t-1002\\t1=Shared Levels|7=Mechanical']); const p = [...document.querySelectorAll('#infoProps .param')].find(p => p.children[1].textContent === 'Workset'); p.children[2].click(); const s = p.querySelector('select'); s.value = '7'; s.dispatchEvent(new Event('change')); })()", "param");
                        if (worksetAsk != null) new CsAnswer { Verb = "param", Number = worksetAsk.Number, Ok = true, Text = "Workset set to \"Mechanical\".", Lines = new List<string> { "Identity Data\tMark\tB-7\t0\ts\t1001" } }.Write(doneFile);
                        bool worksetOk = worksetAsk != null && worksetAsk.Text == "-1002\t7";
                        log.AppendLine((worksetOk ? "PASS" : "FAIL") + " a workset is chosen from the model's worksets (" + (worksetAsk == null ? "no ask" : worksetAsk.Text.Replace("\t", " = ")) + ")");
                        if (!worksetOk) code = 1;
                        await Task.Delay(300);
                        // Undo (Ctrl + Z) asks Revit to undo.
                        CsAsk undoAsk = await Asked("window.dispatchEvent(new KeyboardEvent('keydown', { key: 'z', code: 'KeyZ', ctrlKey: true, bubbles: true }))", "undo");
                        if (undoAsk != null) new CsAnswer { Verb = "undo", Number = undoAsk.Number, Ok = true, Can = "revit", Text = "Undone in Revit: the last change. It comes back here." }.Write(doneFile);
                        bool undoOk = undoAsk != null && undoAsk.Verb == "undo";
                        log.AppendLine((undoOk ? "PASS" : "FAIL") + " Ctrl + Z asks Revit to undo (" + (undoAsk == null ? "no ask" : undoAsk.Verb) + ")");
                        if (!undoOk) code = 1;
                        await Task.Delay(300);
                        // Clash spheres: each clash's point, in Revit's terms, and the group it goes in (the test and the time).
                        CsAsk sphereAsk = await Asked("(() => { const i = [...viewer.models.values()][0].first; const at = viewer.size(i).slice(0, 3); viewer.placeSpheres(true, [{ n: 1, at, a: i, b: i + 1, d: 0, depth: 0.02, rate: 'r', testName: 'Ducts vs walls' }, { n: 2, at, a: i, b: i + 1, d: 0.01, depth: 0, rate: '', testName: 'Pipes vs walls' }]); })()", "spheres");
                        if (sphereAsk != null) new CsAnswer { Verb = "spheres", Number = sphereAsk.Number, Ok = true, Text = "1 clash sphere placed, grouped as Ducts vs walls-2026 (1)." }.Write(doneFile);
                        // Two clashes, two lines that come through the ask file (which keeps About on one line): CoordScape 1.10.1.
                        string[] sphereLines = (sphereAsk?.About ?? "").Split(new[] { '\u001e', '\n' });
                        bool sphereOk = sphereAsk != null && sphereAsk.Numbers.Length == 7 && sphereAsk.Numbers[0] == 1 && sphereLines.Length == 2 && System.Text.RegularExpressions.Regex.IsMatch(sphereLines[0], @"^Ducts vs walls-\d{4}\.\d{2}\.\d{2}\.\d{2}\.\d{2}\tClash #1 ") && sphereLines[1].StartsWith("Pipes vs walls-");
                        log.AppendLine((sphereOk ? "PASS" : "FAIL") + " a clash sphere is asked of Revit at the clash, grouped by test and time (" + (sphereAsk == null ? "no ask" : string.Join(" ", sphereAsk.Numbers.Select(n => n.ToString("0.###"))) + " | " + sphereAsk.About.Replace("\t", " >> ").Replace("\u001e", " || ")) + ")");
                        if (!sphereOk) code = 1;
                        await Task.Delay(300);
                        log.AppendLine((canOk ? "PASS" : "FAIL") + " a selection asks Revit what it allows (" + (canAsk == null ? "no ask" : canAsk.Verb + " " + string.Join(",", canAsk.Ids)) + "), and the edit bar follows the answer (" + bar + ")");
                        if (!canOk) code = 1;
                        // Dragging an arrow: the point under the cursor stays on the arrow's line, near or far, in perspective.
                        string along = await window.Try("(() => { const T = viewer.T, c = new T.Vector3(...viewer.size([...viewer.models.values()][0].first + 1).slice(0, 3)), a = new T.Vector3(1, 0, 0); return [0.5, 3, -2, 12].map(t => { const p = viewer.project(c.clone().addScaledVector(a, t)); const got = p && viewer.alongAxis(c, a, p[0], p[1]); return got === null || got === undefined ? 'x' : got.toFixed(3); }).join(' '); })()");
                        bool alongOk = along == "\"0.500 3.000 -2.000 12.000\"";
                        log.AppendLine((alongOk ? "PASS" : "FAIL") + " an arrow dragged follows the cursor along its line (0.5 3 -2 12 m: " + along + ")");
                        if (!alongOk) code = 1;
                        CsAsk moveAsk = await Asked("viewer.setTool('move'); viewer.edit.offset[0] = 0.3048; viewer.letGoGizmo()");
                        bool moveOk = moveAsk != null && moveAsk.Verb == "move" && moveAsk.Ids.Count == 1 && moveAsk.Numbers.Length == 3 && Math.Abs(moveAsk.Numbers[0] - 1) < 1e-6 && Math.Abs(moveAsk.Numbers[1]) < 1e-9 && Math.Abs(moveAsk.Numbers[2]) < 1e-9;
                        log.AppendLine((moveOk ? "PASS" : "FAIL") + " the move arrow pulled 0.3048 m along X asks Revit to move 1 ft along X (" + (moveAsk == null ? "no ask" : string.Join(" ", moveAsk.Numbers)) + ")");
                        if (!moveOk) code = 1;
                        CsAsk issueAsk = await Asked("viewer.setTool(null); viewer.issue(false)");
                        bool issueOk = issueAsk != null && issueAsk.Verb == "issue" && issueAsk.Numbers.Length == 4 && issueAsk.Numbers[0] > 4999000 && issueAsk.About.Length > 0;
                        log.AppendLine((issueOk ? "PASS" : "FAIL") + " Coordination issue asks Revit to place the family at the elements, in Revit's feet (" + (issueAsk == null ? "no ask" : string.Join(" ", issueAsk.Numbers.Select(v => v.ToString("0.###"))) + " | " + issueAsk.About) + ")");
                        if (!issueOk) code = 1;
                        string probed = await window.Try("(() => { const i = [...viewer.models.values()][0].first + 1, s = viewer.size(i), to = new viewer.T.Vector3((s[0] + s[3]) / 2, (s[1] + s[4]) / 2, (s[2] + s[5]) / 2); const h = viewer.probe(viewer.eye.position.clone(), to.sub(viewer.eye.position), 5000, /./); return h ? 'hit ' + h.distance.toFixed(2) : 'none'; })()");
                        bool probeOk = probed.StartsWith("\"hit", StringComparison.Ordinal);
                        log.AppendLine((probeOk ? "PASS" : "FAIL") + " walking looks for floors and walls along a line (" + probed + ")");
                        if (!probeOk) code = 1;
                        if (File.Exists(doneFile)) File.Delete(doneFile);

                        // Light fittings and materials: a web read, the fittings lighting the model in Realistic, glowing and bump-mapped materials read.
                        await window.Try("viewer.pick(-1); viewer.setStyle('real'); viewer.settings({ lamps: true, sun: 0, around: 25 })");
                        string lamps = "";
                        for (int wait = 0; wait < 50; wait++) { lamps = await window.Try("JSON.stringify(viewer.lamps)"); if (lamps.Contains("\\\"used\\\":") && !lamps.Contains("\\\"used\\\":0")) break; await Task.Delay(100); }
                        string looksRead = await window.Try("[...viewer.models.values()].map(m => m.finish ? m.finish.bumps + '/' + m.finish.glows + '/' + m.finish.mirrors : '-').join(' ')");
                        bool lit = lamps.Contains("\\\"webs\\\":1") && !lamps.Contains("\\\"used\\\":0") && looksRead.Contains("1/1/1");
                        log.AppendLine((lit ? "PASS" : "FAIL") + " light fittings with a photometric web light the model at night (" + lamps + "), bump maps, glowing and reflective materials read (" + looksRead + ")");
                        if (!lit) code = 1;
                        // Lighting heat map: lux in false colours with its scale; lux values at points, with their summary.
                        await window.Try("viewer.setStyle('lux'); viewer.settings({ luxSpots: true, luxSteps: 8, luxMax: 300 }); viewer.paintNow(); viewer.sampleLux()");
                        await Task.Delay(300);
                        string heat = await window.Try("[document.getElementById('luxPanel').hidden, document.querySelectorAll('#luxScale .band').length, viewer.luxPoints.length, Math.round(Math.max(0, ...viewer.luxPoints.map(p => p.lux))), viewer.luxMarks.children.length > 0].join(' ')");
                        string[] h = heat.Trim('"').Split(' ');
                        bool heatOk = h.Length == 5 && h[0] == "false" && h[1] == "10" && int.Parse(h[2]) > 0 && int.Parse(h[3]) > 0 && h[4] == "true";
                        log.AppendLine((heatOk ? "PASS" : "FAIL") + " the lighting heat map shows its scale (8 bands, over and none) and lux values at points (hidden, bands, points, most lux, dots: " + heat + ")");
                        if (!heatOk) code = 1;
                        // CoordScape 1.6: the discs lie on the surfaces (each point knows which way its surface faces), the scale goes by ratio
                        // as DIALux has it, and the Heat map button goes to the heat map and back.
                        string discs = await window.Try("(() => { const before = viewer.luxPoints.length; viewer.go('home'); viewer.paintNow(); const kept = viewer.luxPoints.length === before; const m = viewer.luxMarks.children; return [viewer.luxPoints.filter(p => p.n).length, m.length === 2 && m[0].geometry.attributes.position.count > 0, m.length === 2 && m[1].geometry.attributes.position.count === viewer.luxPoints.length * 6 && kept && viewer.luxPoints.every(p => p.n.y > 0.7) && (() => { const s = viewer.set.luxGap, ax = viewer.planAxes(), xs = viewer.luxPoints.flatMap(p => [p.at.dot(ax.x) / s - 0.5, p.at.dot(ax.y) / s - 0.5]); return xs.every(v => Math.abs(v - Math.round(v)) < 0.02); })(), [...document.querySelectorAll('#luxScale .band span')].map(s => s.textContent)[1]].join('|'); })()");
                        string[] dd = discs.Trim('"').Split('|');
                        await window.Try("viewer.setStyle('real'); document.getElementById('luxMapButton').click()");
                        string mapOn = await window.Try("viewer.state && document.body.dataset.look");
                        await window.Try("document.getElementById('luxMapButton').click()");
                        string mapOff = await window.Try("document.body.dataset.look");
                        bool discOk = dd.Length == 4 && int.Parse(dd[0]) > 0 && dd[1] == "true" && dd[2] == "true" && mapOn == "\"lux\"" && mapOff == "\"real\"";
                        log.AppendLine((discOk ? "PASS" : "FAIL") + " lux values lie on the surfaces as discs with their number on the surface, the scale goes by ratio (points facing, discs, text, a band: " + discs + "), and Heat map goes there and back (" + mapOn + " " + mapOff + ")");
                        if (!discOk) code = 1;
                        await window.Try("viewer.settings({ luxSpots: false }); viewer.setStyle('real')");
                        // A RevoBIM tool from the ribbon: Revit is asked to press its button with the selection.
                        CsAsk runAsk = await Asked("viewer.pick([...viewer.models.values()][0].first + 1); viewer.runTool('3D Align', 'Coordination%RevoBIM_ModelTools|RevoBIM_Align3D', 1)", "run");
                        bool runOk = runAsk != null && runAsk.Verb == "run" && runAsk.Text == "Coordination%RevoBIM_ModelTools|RevoBIM_Align3D" && runAsk.Ids.Count == 1 && runAsk.Numbers.Length == 1 && runAsk.Numbers[0] == 1;
                        string ribbonShown = await window.Try("!document.getElementById('ribbon').hidden && document.querySelectorAll('#ribbonTools button').length");
                        log.AppendLine((runOk && ribbonShown == "16" ? "PASS" : "FAIL") + " the ribbon is down with 16 RevoBIM tools (" + ribbonShown + "), and 3D Align asks Revit to run it on the selection (" + (runAsk == null ? "no ask" : runAsk.Verb + " " + runAsk.Text + " " + string.Join(",", runAsk.Ids)) + ")");
                        if (!runOk || ribbonShown != "16") code = 1;
                        if (runAsk != null) new CsAnswer { Verb = "run", Number = runAsk.Number, Ok = true, Can = "revit", Text = "3D Align is running in Revit." }.Write(doneFile);
                        await Task.Delay(400);
                        // The family panel (CoordScape 1.5): opened, it asks Revit for the families; the list comes grouped, a search asks for pictures.
                        CsAsk famAsk = await Asked("viewer.pick(-1); document.getElementById('famsCollapse').click(); document.getElementById('famsOpen').click()", "families");
                        bool famShown = await window.Try("document.getElementById('fams').hidden || document.getElementById('fams').classList.contains('folded')") == "false";
                        if (famAsk != null) new CsAnswer { Verb = "families", Number = famAsk.Number, Ok = true, Lines = new List<string> {
                            "501\tSocket\tDouble\tElectrical Fixtures\tlevel\twall\t3\t-0.2,-0.05,0,0.2,0.05,0.3\t0,1,0\t\tElectrical", "502\tDamper\tFire\tDuct Accessories\tlevel\tbreak\t0\t\t\tduct\tMechanical & Plumbing",
                            "#disc\tMechanical & Plumbing\tM 8,0.5 C 8,0.5 2.5,7 2.5,10.2 A 5.5,5.5 0 0 0 13.5,10.2 C 13.5,7 8,0.5 8,0.5 Z\tbBlue\t1", "#disc\tElectrical\tM 9.5,0.5 L 2.5,9 L 7,9 L 5.5,15.5 L 13.5,6.5 L 9,6.5 Z\tbOrange\t2", "#cat\tElectrical Fixtures\tM 1,1 H 15 V 15 H 1 Z" } }.Write(doneFile);
                        string famList = "";
                        for (int wait = 0; wait < 40; wait++) { famList = await window.Try("viewer.fams.length + ' ' + document.querySelectorAll('#famList .fdisc').length + ' ' + document.querySelectorAll('#famDiscs button').length"); if (famList == "\"2 2 3\"") break; await Task.Delay(100); }
                        CsAsk picAsk = await Asked("document.getElementById('famFind').value = 'socket'; document.getElementById('famFind').dispatchEvent(new Event('input'))", "previews");
                        if (picAsk != null) new CsAnswer { Verb = "previews", Number = picAsk.Number, Ok = true, Lines = new List<string> { "501\t" } }.Write(doneFile);
                        bool famOk = famAsk != null && famAsk.Verb == "families" && famShown && famList == "\"2 2 3\"" && picAsk != null && picAsk.Verb == "previews" && string.Join(",", picAsk.Ids) == "501";
                        log.AppendLine((famOk ? "PASS" : "FAIL") + " the families panel opens, asks Revit for the families (" + famAsk?.Verb + "), lists them by category (" + famList + ") and asks for the pictures on show (" + picAsk?.Verb + " " + (picAsk == null ? "" : string.Join(",", picAsk.Ids)) + ")");
                        if (!famOk) { code = 1; log.AppendLine("  the panel: " + await window.Try("(() => { try { return [document.getElementById('fams').hidden, document.getElementById('fams').className, viewer.fams.length, typeof askFamilies].join(' '); } catch (e) { return String(e); } })()")); }
                        await Task.Delay(300);
                        // Placing: where the pointer is, a face's normal and the turn go to Revit in its terms; Space turns it first.
                        string aimed = await window.Try("(() => { viewer.startPlacing(viewer.fams.find(f => f.id === '501')); const i = [...viewer.models.values()].find(m => m.group).first, s = viewer.size(i), T = viewer.T; const p = viewer.project(new T.Vector3((s[0] + s[3]) / 2, (s[1] + s[4]) / 2, (s[2] + s[5]) / 2)); const a = p && viewer.aimAt(p[0], p[1]); return a ? a.how + ' ' + a.on + ' ' + a.n.toArray().map(v => v.toFixed(2)).join(',') : 'none'; })()");
                        await window.Try("dispatchEvent(new KeyboardEvent('keydown', { key: ' ' }))");
                        CsAsk placeAsk = await Asked("(() => { const T = viewer.T, i = [...viewer.models.values()].find(m => m.group).first, s = viewer.size(i); viewer.placing.at = { p: new T.Vector3((s[0] + s[3]) / 2, (s[1] + s[4]) / 2, (s[2] + s[5]) / 2), n: new T.Vector3(1, 0, 0), how: 'free', host: null, on: 'Walls', bad: '' }; viewer.placing.done = viewer.placing.mouse; viewer.placeHere(); })()", "place");
                        double reachFt = placeAsk == null || placeAsk.Numbers.Length < 7 ? 0 : Math.Sqrt(Enumerable.Range(0, 3).Sum(k => Math.Pow(placeAsk.Numbers[k + 3] - placeAsk.Numbers[k], 2)));
                        string prompt = await window.Try("[document.getElementById('placePrompt').hidden, viewer.placing && viewer.placing.elev, viewer.placing && viewer.placing.lock].join(' ')");
                        bool placeOk = placeAsk != null && placeAsk.Verb == "place" && string.Join(",", placeAsk.Ids) == "501" && placeAsk.Text == "free" && Math.Abs(reachFt - 1 / 0.3048) < 1e-3 && Math.Abs(placeAsk.Numbers[6] - Math.PI / 2) < 1e-9 && aimed != "\"none\""
                            && placeAsk.Numbers.Length == 8 && Math.Abs(placeAsk.Numbers[7] - 450 / 304.8) < 1e-6 && prompt == "\"false 450 true\"";
                        log.AppendLine("  the placing prompt (hidden, elevation mm, locked): " + prompt + "; elevation sent " + (placeAsk == null || placeAsk.Numbers.Length < 8 ? "none" : (placeAsk.Numbers[7] * 304.8).ToString("0") + " mm"));
                        log.AppendLine((placeOk ? "PASS" : "FAIL") + " placing aims at what is under the pointer (" + aimed + ") and asks Revit to place the type there, its normal 1 m away and turned 90° by Space (" + (placeAsk == null ? "no ask" : placeAsk.Verb + " " + placeAsk.Text + " " + string.Join(" ", placeAsk.Numbers.Select(v => v.ToString("0.###")))) + ")");
                        if (!placeOk) code = 1;
                        await window.Try("viewer.stopPlacing()");
                        // A family selected moves from its insertion point, and Space turns it 90° about its middle.
                        CsAsk canAgain = await Asked("viewer.pick([...viewer.models.values()][0].first + 1)", "can");
                        if (canAgain != null) new CsAnswer { Verb = "can", Number = canAgain.Number, Ok = true, Can = "move,copy,rotate:z,at:5000010;310;2" }.Write(doneFile);
                        string hub = "";
                        for (int wait = 0; wait < 40; wait++) { hub = await window.Try("viewer.insertAt ? viewer.insertAt.toArray().map(v => v.toFixed(2)).join(',') : 'none'"); if (hub != "\"none\"") break; await Task.Delay(100); }
                        string touches = await window.Try("(() => { viewer.setTool('move'); const c = viewer.contacts(2); viewer.setTool(null); return c ? Object.keys(c).sort().join(',') : 'none'; })()");
                        CsAsk turnAsk = await Asked("dispatchEvent(new KeyboardEvent('keydown', { key: ' ' }))", "rotate");
                        bool turnOk = hub != "\"none\"" && touches == "\"-1,1\"" && turnAsk != null && turnAsk.Verb == "rotate" && turnAsk.Numbers.Length == 3 && turnAsk.Numbers[0] == 2 && Math.Abs(turnAsk.Numbers[1] - Math.PI / 2) < 1e-9 && turnAsk.Numbers[2] == 1;
                        log.AppendLine((turnOk ? "PASS" : "FAIL") + " a family's insertion point from Revit is put on the page (" + hub + "), what it would meet moving up or down is looked for (" + touches + "), and Space turns it 90° about its middle (" + (turnAsk == null ? "no ask" : turnAsk.Verb + " " + string.Join(" ", turnAsk.Numbers.Select(v => v.ToString("0.###")))) + ")");
                        if (!turnOk) code = 1;
                        if (turnAsk != null) new CsAnswer { Verb = "rotate", Number = turnAsk.Number, Ok = false, Text = "test" }.Write(doneFile);
                        await Task.Delay(400);
                        // Revit's shortcuts by points: MV starts Move; CC copies from a clicked point to the next click, Shift keeping it straight along X
                        // at the same height, and copies again on the next click; RO turns about Z by a typed angle.
                        string keyed = await window.Try("(() => { const k = key => dispatchEvent(new KeyboardEvent('keydown', { key })); k('m'); k('v'); const a = viewer.tool; k('Escape'); return a + ' ' + viewer.tool; })()");
                        CsAsk copyAsk = await Asked("(() => { const k = key => dispatchEvent(new KeyboardEvent('keydown', { key })); k('c'); k('c'); const m = viewer.gizmoMiddle(), p = viewer.project(m); viewer.ptsClick(p[0], p[1], false); const b = viewer.pts.base.clone().addScaledVector(viewer.axisV(0), 1).addScaledVector(viewer.axisV(1), 0.2), q = viewer.project(b); viewer.ptsClick(q[0], q[1], true); })()", "copy");
                        string copyMore = await window.Try("viewer.tool + ' ' + (viewer.pts ? viewer.pts.made : -1)");
                        if (copyAsk != null) new CsAnswer { Verb = "copy", Number = copyAsk.Number, Ok = false, Text = "test" }.Write(doneFile);
                        await Task.Delay(400);
                        CsAsk roAsk = await Asked("(() => { const k = key => dispatchEvent(new KeyboardEvent('keydown', { key })); k('Escape'); k('r'); k('o'); for (const c of '45') k(c); k('Enter'); })()", "rotate");
                        bool shortsOk = keyed == "\"move null\"" && copyAsk != null && copyAsk.Verb == "copy" && copyAsk.Numbers.Length == 3 && Math.Abs(copyAsk.Numbers[0] - 1 / 0.3048) < 1e-3 && Math.Abs(copyAsk.Numbers[1]) < 1e-9 && Math.Abs(copyAsk.Numbers[2]) < 1e-9
                            && copyMore == "\"copy 1\"" && roAsk != null && roAsk.Numbers.Length == 2 && roAsk.Numbers[0] == 2 && Math.Abs(roAsk.Numbers[1] - Math.PI / 4) < 1e-9;
                        log.AppendLine((shortsOk ? "PASS" : "FAIL") + " MV starts Move (" + keyed + "), CC copies from a point to a click, Shift straight along X at the same height (" + (copyAsk == null ? "no ask" : string.Join(" ", copyAsk.Numbers.Select(v => v.ToString("0.###")))) + ") and stays on for more (" + copyMore + "), RO 45 Enter turns 45° about Z (" + (roAsk == null ? "no ask" : string.Join(" ", roAsk.Numbers.Select(v => v.ToString("0.###")))) + ")");
                        if (!shortsOk) code = 1;
                        if (roAsk != null) new CsAnswer { Verb = "rotate", Number = roAsk.Number, Ok = false, Text = "test" }.Write(doneFile);
                        await Task.Delay(400);
                        await window.Try("dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }))");
                        // Show in 3D view: Revit is asked to show the selection, and Always in front goes off; a tool done in Revit brings the window back.
                        CsAsk showAsk = await Asked("document.getElementById('editShow').click()", "show");
                        string frontAfter = await window.Try("document.getElementById('front').classList.contains('on')");
                        if (showAsk != null) new CsAnswer { Verb = "show", Number = showAsk.Number, Ok = true, Can = "revit", Text = "Shown in Revit" }.Write(doneFile);
                        await Task.Delay(400);
                        await window.Try("document.getElementById('front').click()");
                        CsAsk toolAsk = await Asked("viewer.runTool('Riser Link', 'Coordination%RevoBIM_ModelTools|RevoBIM_MepRiserLink', 1)", "run");
                        string paused = await window.Try("document.getElementById('front').classList.contains('on') + ' ' + viewer.frontPaused");
                        if (toolAsk != null) new CsAnswer { Verb = "run", Number = toolAsk.Number, Ok = true, Can = "revit", Text = "Riser Link is running in Revit." }.Write(doneFile);
                        await Task.Delay(400);
                        new CsAnswer { Verb = "ran", Number = 0, Ok = true, Text = "The tool is done in Revit." }.Write(doneFile);
                        string back = "";
                        for (int wait = 0; wait < 30; wait++) { back = await window.Try("String(viewer.frontPaused)"); if (back == "\"false\"") break; await Task.Delay(100); }
                        bool showOk = showAsk != null && showAsk.Ids.Count > 0 && frontAfter == "false" && toolAsk != null && paused == "\"true true\"" && back == "\"false\"";
                        log.AppendLine((showOk ? "PASS" : "FAIL") + " Show in 3D view asks Revit to show " + (showAsk == null ? "nothing" : showAsk.Ids.Count + " element(s)") + " with Always in front off (" + frontAfter + "); a tool waits in Revit (" + paused + ") and its end brings the window back (" + back + ")");
                        if (!showOk) code = 1;
                        await window.Try("viewer.pick(-1)");
                        // Space walks; Space again stops.
                        string walks = await window.Try("(() => { const k = () => document.getElementById('canvas') ? document.getElementById('canvas').dispatchEvent(new KeyboardEvent('keydown', { key: ' ', bubbles: true })) : dispatchEvent(new KeyboardEvent('keydown', { key: ' ' })); k(); const a = viewer.mode; k(); return a + ' ' + viewer.mode; })()");
                        log.AppendLine((walks == "\"walk orbit\"" ? "PASS" : "FAIL") + " Space turns Walk on and off (" + walks + ")");
                        if (walks != "\"walk orbit\"") code = 1;
                        string keysNow = await window.Try("viewer.set.keys.up + viewer.set.keys.down");
                        log.AppendLine((keysNow == "\"eq\"" ? "PASS" : "FAIL") + " E goes up and Q down unless Settings says otherwise (" + keysNow + ")");
                        if (keysNow != "\"eq\"") code = 1;
                        await Task.Delay(1500);
                    }
                    log.AppendLine("ready after " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s " + trouble).AppendLine(await window.Try("JSON.stringify(viewer.state)"));
                    await Task.Delay(600);
                    await window.Picture(png);
                    Frame(window, png + ".window.png");
                    int number = 0;
                    foreach (string script in how.Where(File.Exists))
                    {
                        await window.Try("window.checked = undefined");
                        string answer = await window.Try(File.ReadAllText(script));
                        for (int wait = 0; answer == "{}" && wait < 600; wait++)
                        {
                            await Task.Delay(100);
                            string said = await window.Try("window.checked");
                            if (said != "null") answer = said;
                        }
                        answer = answer.Trim('"').Replace("\\n", "\r\n").Replace("\\\"", "\"");
                        if (answer.Contains("FAIL") || answer == "{}" || answer == "null") code = 1;
                        log.AppendLine(Path.GetFileName(script) + ": " + answer);
                        await Task.Delay(900);
                        log.AppendLine("  " + await window.Try("JSON.stringify(viewer.state)"));
                        await window.Picture(Path.ChangeExtension(png, ++number + ".png"));
                    }
                }
                catch (Exception error) { log.AppendLine(error.ToString()); code = 1; }
                File.WriteAllText(png + ".txt", log.ToString());
                window.Close(); // the page's browser has to be let go of first
                app.Shutdown(code);
            };
            window.Show();
            return End(app.Run());
        }
    }
}
