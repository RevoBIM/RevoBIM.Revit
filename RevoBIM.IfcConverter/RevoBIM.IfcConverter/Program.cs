using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.IfcConverter
{
    /// <summary>
    /// No arguments: the window. --selftest [report]: the app's own checks, with this exe standing in for Revit; exit code 0 = passed.
    /// --snapshot png: a picture of the window with sample rows. --fakerevit is the stand-in, started by the selftest only.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--fakerevit") return FakeRevit();
            if (args.Length > 0 && args[0] == "--selftest") return SelfTest(args.Length > 1 ? args[1] : "");
            if (args.Length > 1 && args[0] == "--snapshot") return Snapshot(args[1]);
            var window = new MainWindow();
            window.AddFiles(args.Where(File.Exists));
            new Application().Run(window);
            return 0;
        }

        // What the add-in's worker does, as far as the app can see. The file's name says what is to happen to it.
        private static int FakeRevit()
        {
            string folder = Environment.GetEnvironmentVariable(I2rJob.EnvironmentName) ?? "";
            if (folder.Length == 0) return 1;
            I2rJob job = I2rJob.Read(folder);
            if (job.Items.Any(item => item.Source.Contains("neverstarts"))) return 3;
            if (job.Items.Any(item => item.Source.Contains("hangs"))) Thread.Sleep(60000);
            var status = new I2rStatus { State = I2rStatus.Converting };
            for (int index = 0; index < job.Items.Count; index++)
            {
                string name = job.Items[index].Source;
                status.Item = index;
                status.Stage = "Importing";
                status.Detail = "Processing 1 of 2";
                status.Write(job);
                job.Log("process " + Process.GetCurrentProcess().Id + " on " + name);
                Thread.Sleep(name.Contains("slow") ? 60000 : 250);
                if (name.Contains("crash")) return 5;
                bool ok = !name.Contains("bad");
                status.Outcomes[index] = new I2rOutcome { Ok = ok, Message = ok ? "fine" : "two\nlines \\ and = a sign", Report = "r" + index };
                status.Write(job);
                if (!ok) break;
            }
            status.State = I2rStatus.Done;
            status.Write(job);
            return 0;
        }

        private static int SelfTest(string report)
        {
            var text = new StringBuilder();
            int failed = 0;
            void Check(string what, bool ok)
            {
                text.AppendLine((ok ? "PASS " : "FAIL ") + what);
                if (!ok) failed++;
            }
            Batch Make(params string[] names)
            {
                return new Batch(names.Select(name => new BatchRow { Source = @"C:\a=b\" + name + ".ifc", Target = @"C:\out\new\" + name + ".rvt" }).ToList(),
                                 typeof(Program).Assembly.Location, "--fakerevit", false) { PollMilliseconds = 50 };
            }
            string States(Batch batch) { return string.Join(",", batch.Rows.Select(row => row.State)); }

            Batch one = Make("good1", "bad", "crash", "good2");
            one.Run();
            Check("a bad file and a crash cost only themselves: " + States(one), States(one) == "Done,Failed,Failed,Done");
            Check("a message survives its line break, backslash and equals sign", one.Rows[1].Text == "two\nlines \\ and = a sign");
            Check("a crash says what Revit was doing: " + one.Rows[2].Text, one.Rows[2].Text.Contains("Processing 1 of 2"));
            Check("the report's path comes back", one.Rows[0].Report == "r0");
            Check("finished: " + one.Headline, !one.Running && one.Headline == "2 of 4 converted.");

            Batch two = Make("neverstarts", "good");
            two.Run();
            Check("a Revit that never gets going fails the files once, with no endless restarting: " + States(two), States(two) == "Failed,Failed");

            Batch three = Make("hangs");
            three.StartLimit = TimeSpan.FromSeconds(2);
            three.Run();
            Check("a Revit stuck at its start is given up on: " + three.Rows[0].Text, three.Rows[0].State == RowState.Failed && three.Rows[0].Text.Contains("get going"));

            Batch four = Make("slow", "good");
            four.Start();
            for (int wait = 0; wait < 200 && four.Rows[0].State != RowState.Running; wait++) Thread.Sleep(50);
            four.Stop();
            for (int wait = 0; wait < 200 && four.Running; wait++) Thread.Sleep(50);
            Check("Stop stops everything left: " + States(four), !four.Running && States(four) == "Stopped,Stopped");
            Check("no stand-in left running", Process.GetProcessesByName("RevoBIM.IfcConverter").Length == 1);

            List<RevitInstall> revits = RevitInstall.Find();
            text.AppendLine("Revit found: " + (revits.Count == 0 ? "none" : string.Join("; ", revits.Select(r => r + " " + r.Exe))));
            text.AppendLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
            if (report.Length > 0) File.WriteAllText(report, text.ToString());
            return failed == 0 ? 0 : 1;
        }

        private static int Snapshot(string path)
        {
            var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowInTaskbar = false, ShowActivated = false };
            window.Sample();
            window.Show();
            window.UpdateLayout();
            var content = (FrameworkElement)window.Content;
            var visual = new DrawingVisual();
            int width = (int)(content.ActualWidth + 36), height = (int)(content.ActualHeight + 36);
            using (DrawingContext context = visual.RenderOpen())
            {
                context.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
                context.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None }, null, new Rect(18, 18, content.ActualWidth, content.ActualHeight));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(path)) encoder.Save(stream);
            window.Close();
            return 0;
        }
    }

    public partial class MainWindow
    {
        internal void Sample()
        {
            rows.Add(new RowView(new BatchRow { Source = @"C:\IFC\Architecture.ifc", State = RowState.Done, Took = TimeSpan.FromSeconds(342), Text = "8421 elements, 512 moved to another category, Generic Models 700 -> 188" }));
            rows.Add(new RowView(new BatchRow { Source = @"C:\IFC\Mechanical services, level 2.ifc", State = RowState.Running, Took = TimeSpan.FromSeconds(95), Text = "Importing as Link IFC does (way 1 of 3) - Processing 1200 of 8000" }));
            rows.Add(new RowView(new BatchRow { Source = @"C:\IFC\Structure.ifc", State = RowState.Failed, Took = TimeSpan.FromSeconds(60), Text = "Revit closed while converting this file." }));
            rows.Add(new RowView(new BatchRow { Source = @"C:\IFC\Electrical.ifc" }));
            Update();
        }
    }
}
