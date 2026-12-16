using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.RevitViewer
{
    /// <summary>
    /// Any RVTs: the window with them. --open: the window, asking which. --selftest [report]: the app's own checks, with this exe standing in for
    /// Revit; exit code 0 = passed. --view rvt|sample|unread|empty png [light] [big] [narrow] [script.js...]: a picture of the page after each script, and what the scripts came to
    /// in png.txt; sample is two made-up models, unread one that the stand-in for Revit has to read while the window is open. A script that takes its time leaves its answer in window.checked. --fakerevit is the stand-in.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Settings.App = "revit_viewer";
            Settings.Title = "Revit Viewer";
            if (args.Length > 0 && args[0] == "--fakerevit") return FakeRevit();
            if (args.Length > 0 && args[0] == "--selftest") return SelfTest(args.Length > 1 ? args[1] : "");
            if (args.Length > 2 && args[0] == "--view") return View(args[1], args[2], args.Skip(3).ToArray());
            var window = new ViewerMain();
            window.Loaded += (s, e) => window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (args.Contains("--open")) window.Ask(false);
                else window.Open(args.Where(File.Exists), false);
            }));
            new Application().Run(window);
            return 0;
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
        private static void MakeScene(string path, string model, int count, string[] categories, double south, double[] shared)
        {
            using (var writer = new I2rSceneWriter(path))
            {
                if (shared != null) writer.Place(shared);
                for (int index = 0; index < count; index++)
                {
                    int kind = index % categories.Length, along = index / categories.Length;
                    string category = categories[kind];
                    writer.Begin(new I2rPart { Id = (1000 + index).ToString(), Category = category, Family = "Family", Type = "T" + along % 3, Name = "One\t" + index, Class = "IfcWall", Level = kind < 3 ? "Level 1" : "" });
                    double x = 5000000 + along % 40 * 10, y = 300 - south + kind * 12 + along / 40 * 80, high = 4 + kind * 2;
                    int coat = category == "Windows" ? I2rSceneWriter.Coat(0x80, 0xC0, 0xE8, 70) : Coats[kind];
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
                        writer.Shape(round.ToArray(), sides.ToArray(), coat);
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
                        writer.Shape(box, new[] { 0, 3, 1, 0, 2, 3, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 7, 3, 2, 6, 7, 0, 6, 2, 0, 4, 6, 1, 3, 7, 1, 7, 5 }, coat);
                    }
                    writer.End();
                }
                writer.Finish(model, "2024");
            }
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
                var batch = new Batch(new[] { rvt, bad, last }.Select(file => new BatchRow { Source = file, Scene = Scenes.For(file) }).ToList(), typeof(Program).Assembly.Location, "--fakerevit", false, false) { PollMilliseconds = 50 };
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

        private static int View(string rvt, string png, string[] how)
        {
            string unread = Path.Combine(Path.GetTempPath(), "revobim sample Unread.rvt");
            Settings.Keep = rvt != "sample" && rvt != "empty" && rvt != "unread";
            var files = new List<string>();
            if (rvt == "sample")
            {
                foreach (string name in new[] { "Structure", "Services" })
                {
                    string file = Path.Combine(Path.GetTempPath(), "revobim sample " + name + ".rvt");
                    File.WriteAllText(file, "a model");
                    files.Add(file);
                }
                MakeScene(Scenes.For(files[0]), files[0], how.Contains("big") ? 60000 : 1500, First, 0, null);
                MakeScene(Scenes.For(files[1]), files[1], 90, Second, 60, null);
            }
            else if (Settings.Keep) files.Add(rvt);
            if (!Settings.Keep) Settings.Set("theme", how.Contains("light") ? "light" : "dark");
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var window = new ViewerMain { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, ShowActivated = false };
            if (how.Contains("narrow")) { window.Width = window.MinWidth; window.Height = window.MinHeight; }
            window.Open(files, false);
            var log = new StringBuilder();
            int code = 0;
            window.Loaded += async (s, e) =>
            {
                try
                {
                    Stopwatch clock = Stopwatch.StartNew();
                    if (rvt == "unread")
                    {
                        File.WriteAllText(unread, "a model " + Guid.NewGuid().ToString("N").Substring(0, new Random().Next(1, 30)));
                        File.Delete(Scenes.For(unread));
                        await window.Run(new List<BatchRow> { new BatchRow { Source = unread, Scene = Scenes.For(unread) } }, typeof(Program).Assembly.Location, "--fakerevit");
                    }
                    string trouble = rvt == "empty" ? "" : await window.Await(TimeSpan.FromMinutes(5));
                    if (rvt == "empty") await Task.Delay(4000);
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
                Environment.Exit(code);
            };
            window.Show();
            app.Run();
            return 0;
        }
    }
}
