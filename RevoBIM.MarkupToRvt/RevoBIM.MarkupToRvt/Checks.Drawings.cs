using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using RevoBIM.MarkupToRvt.Core;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt
{
    /// <summary>The checks of linking and lining up, on a drawing made here of the made-up project's plan.</summary>
    internal static partial class Program
    {
        private static readonly double[][] PlanGrids = { new[] { 0.0, 1 }, new[] { 7950.0, 1 }, new[] { 15900.0, 1 }, new[] { 23850.0, 1 }, new[] { 0.0, 0 }, new[] { 15000.0, 0 } };
        private static readonly string[] PlanNames = { "A", "B", "C", "D", "1", "2" };

        /// <summary>Where a point of the made-up plan (from its corner, in mm) is on the sheet, in mm: 1:50, 100 along and 80 up.</summary>
        private static double[] OnPaper(double x, double y) { return new[] { 100 + x / 50, 80 + y / 50 }; }

        private static void DrawingChecks(string temp)
        {
            // ------------------------------------------------ the arithmetic
            Fit fit = Fit.Of(50, 0.3, new double[] { 10, 20 }, new double[] { 5000, 6000 });
            double[] there = fit.To(123, 45), back = fit.Back(there[0], there[1]);
            Check("a fit there and back", Math.Abs(back[0] - 123) + Math.Abs(back[1] - 45) < 1e-9);
            Fit again = Fit.Two(new double[] { 1, 2 }, fit.To(1, 2), new double[] { 300, 200 }, fit.To(300, 200));
            Check("two points give place, turn and size", Math.Abs(again.Scale - 50) < 1e-9 && Math.Abs(again.Turn - 0.3) < 1e-9 && Near(again.To(77, 88), fit.To(77, 88), 1e-6));
            Check("two points that are one give nothing", Fit.Two(new double[] { 1, 2 }, new double[] { 1, 2 }, new double[] { 1, 2 }, new double[] { 5, 5 }) == null);
            Check("turning about a point leaves it", Near(fit.About(new double[] { 900, 800 }, 20, 1).To(fit.Back(900, 800)[0], fit.Back(900, 800)[1]), new double[] { 900, 800 }, 1e-6));

            var grids = PlanGrids.Select((grid, n) => new MrGrid { Name = PlanNames[n], Points = grid[1] == 1 ? new[] { new[] { 500000 + grid[0], 198000 }, new[] { 500000 + grid[0], 217000 } } : new[] { new[] { 498000, 200000 + grid[0] }, new[] { 526000, 200000 + grid[0] } } }).ToList();
            foreach (double turn in new[] { 0, 0.5, Math.PI / 2 })
            {
                Fit real = Fit.Of(50, turn, new double[] { 100, 80 }, new double[] { 500000, 200000 });
                var bubbles = new List<GridFit.Bubble>();
                void Bubble(string name, double x, double y) { double[] p = real.Back(500000 + x, 200000 + y); bubbles.Add(new GridFit.Bubble { Name = name, X = p[0], Y = p[1] }); }
                for (int n = 0; n < 4; n++) { Bubble(PlanNames[n], PlanGrids[n][0], -3000); Bubble(PlanNames[n], PlanGrids[n][0], 18000); }
                for (int n = 4; n < 6; n++) { Bubble(PlanNames[n], -3000, PlanGrids[n][0]); Bubble(PlanNames[n], 27000, PlanGrids[n][0]); }
                // Section marks and details have letters in circles too, and one grid was moved in Revit since.
                Bubble("A", 11000, 4000); Bubble("1", 3000, 9000); Bubble("B", 20000, 12000); Bubble("X", 1, 1);
                bubbles[4].X += 2; bubbles[5].X += 2;
                List<MrGrid> moved = grids.Select(one => one.Name != "C" ? one : new MrGrid { Name = "C", Points = one.Points.Select(p => new[] { p[0] + 400, p[1] }).ToArray() }).ToList();
                bubbles[4].X -= 2; bubbles[5].X -= 2;
                GridFit found = GridFit.Find(bubbles, moved);
                Check("grids are matched, turned " + Math.Round(turn, 2), found.Fit != null && Near(found.Fit.To(150, 150), real.To(150, 150), 0.5), found.Trouble);
                Check("the grid that was moved is left out and named", found.Fit != null && found.Left.SequenceEqual(new[] { "C" }) && found.Misses.Count == 5 && found.Misses.All(miss => miss.Mm < 1), string.Join(",", found.Left) + " " + string.Join(",", found.Misses.Select(miss => miss.Name + miss.Mm)));
            }
            Check("grids all one way are refused", GridFit.Find(Enumerable.Range(0, 4).SelectMany(n => new[] { 0.0, 100 }.Select(y => new GridFit.Bubble { Name = PlanNames[n], X = n * 159, Y = y })).ToList(), grids).Fit == null);
            Check("a drawing with no bubbles says so", GridFit.Find(new List<GridFit.Bubble>(), grids).Trouble.Length > 0);

            var lines = new MrLines { OriginX = 1000, OriginY = 1000, Layers = { new MrLayer { Xy = new float[] { 0, 0, 100, 0, 50, -50, 50, 50 } } } };
            Check("a click catches the end of a line", Near(Snap.Find(lines, lines.Layers, 1098, 1003, 10, out Snap.Kind kind), new double[] { 1100, 1000 }, 1e-6) && kind == Snap.Kind.End);
            Check("a click catches a crossing", Near(Snap.Find(lines, lines.Layers, 1052, 1003, 10, out kind), new double[] { 1050, 1000 }, 1e-6) && kind == Snap.Kind.Cross);
            Check("a click catches a line", Near(Snap.Find(lines, lines.Layers, 1020, 1003, 10, out kind), new double[] { 1020, 1000 }, 1e-6) && kind == Snap.Kind.On);
            Check("a click on nothing catches nothing", Snap.Find(lines, lines.Layers, 1020, 1030, 10, out kind) == null);

            // ------------------------------------------------ a PDF
            string pdf = System.IO.Path.Combine(temp, "Sheet é 1.pdf");
            foreach (int turned in new[] { 0, 90, 180, 270 })
            {
                File.WriteAllBytes(pdf, MadePdf(turned));
                MrLines read = Pdf.Read(pdf, 0, out Sheet sheet);
                double w = 420, h = 297;
                double[] Turned(double[] p) { return turned == 0 ? p : turned == 90 ? new[] { p[1], w - p[0] } : turned == 180 ? new[] { w - p[0], h - p[1] } : new[] { h - p[1], p[0] }; }
                double[] a = Turned(OnPaper(0, 0)), b = Turned(OnPaper(24000, 0));
                MrLayer green = read.Layers.FirstOrDefault(one => one.Colour == 0x66CC00 && one.From.Length == 0);
                Check("a PDF's lines are where they are drawn, page turned " + turned, green != null && green.Count == 1 && Near(new[] { read.OriginX + green.Xy[0], read.OriginY + green.Xy[1] }, a, 0.02) && Near(new[] { read.OriginX + green.Xy[2], read.OriginY + green.Xy[3] }, b, 0.02),
                      green == null ? "none" : (read.OriginX + green.Xy[0]) + "," + (read.OriginY + green.Xy[1]));
                Check("its grid bubbles are found", GridFit.Bubbles(sheet).Count == 12, sheet.Circles.Count + " circles, " + sheet.Texts.Count + " texts");
                if (turned != 0) continue;
                Check("its comments are kept apart", read.Layers.Any(one => one.From == Sheet.Comments && one.Colour == 0x0000FF) && !read.Layers.Any(one => one.From.Length == 0 && one.Colour == 0x0000FF));
                Check("what a viewport cuts off is left out", read.Layers.Single(one => one.Colour == 0xFF0000).Xy.Where((v, n) => n % 2 == 0).Max() + read.OriginX < 200.5, read.Layers.Single(one => one.Colour == 0xFF0000).Xy[2] + read.OriginX);
                Check("a size reads as text", sheet.Texts.Any(one => one.Text == "800x400") && sheet.Pages == 2);
            }
            File.WriteAllText(pdf + ".bad.pdf", "%PDF-1.4 no");
            Check("a broken PDF says so", Throws(() => Pdf.Read(pdf + ".bad.pdf", 0, out _)));

            // ------------------------------------------------ a DXF, through the reader
            string dxf = System.IO.Path.Combine(temp, "Plan.dxf");
            File.WriteAllText(dxf, MadeDxf());
            string folder = MrJob.FolderFor("Drawings", "drawings");
            Sample(folder);
            Linked cad = Drawings.Copy(folder, "plan1", dxf);
            try { Drawings.Read(folder, "plan1", cad); } catch (InvalidDataException error) { Check("a DXF is read", false, error.Message); return; }
            MrLayer duct = cad.All.Layers.FirstOrDefault(one => one.Name == "M-Duct");
            Check("a DXF's layers, colours and units are kept", duct != null && duct.Colour == 0xFF0000 && Math.Abs(duct.Xy[2] - duct.Xy[0] - 24000) < 0.1, duct == null ? "none" : duct.Colour.ToString("X6") + " " + duct.Xy[2]);
            Check("a DXF's grids are matched", GridFit.Find(GridFit.Bubbles(cad.Sheet), grids).Fit != null, GridFit.Bubbles(cad.Sheet).Count);
            File.WriteAllText(dxf, "nothing");
            Linked bad = Drawings.Copy(folder, "plan1", dxf);
            Check("a broken DXF says so", Throws(() => Drawings.Read(folder, "plan1", bad)));

            // ------------------------------------------------ the window
            File.WriteAllBytes(pdf, MadePdf(0));
            Run(async () =>
            {
                var window = new MainWindow(folder) { Left = -6000, Top = 0, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
                window.Show();
                Pump(window);
                Check("the link button is there and on", window.LinkButton.IsEnabled && window.LinkButton.IsVisible);
                await window.Link(pdf);
                Pump(window);
                Check("a PDF is linked and laid on the plan", window.Sheets.Count == 1 && window.Canvas.Sheets.Count == 1 && Math.Abs(window.Sheet.Fit.Scale - 50) < 1e-9, window.Sheets.Count);
                Check("its layers can be switched off", window.Layers.Children.OfType<System.Windows.Controls.CheckBox>().Any(one => (one.Tag as string)?.StartsWith(window.Sheet.Id) == true));

                double[] Paper(double x, double y) { double[] p = OnPaper(x, y); return window.Sheet.Fit.To(p[0], p[1]); }
                double[] Real(double x, double y) { return new[] { 500000 + x, 200000 + y }; }
                Task two = window.TwoPoints();
                foreach (var click in new Func<double[]>[] { () => Paper(0, 0), () => Real(0, 0), () => Paper(24000, 0), () => Real(24000, 0) })
                {
                    Check("a click is waited for", window.Canvas.Asking);
                    double[] at = click();
                    window.Canvas.Answer(window.Canvas.Near(at[0], at[1], out _));
                    await Settle();
                }
                await two;
                Check("two points line it up", Near(Paper(24000, 15000), Real(24000, 15000), 2) && !window.Sheet.Accepted, Paper(24000, 15000)[0]);
                Task check = window.CheckPoint();
                window.Canvas.Answer(Paper(0, 15000)); await Settle();
                window.Canvas.Answer(new[] { 500030.0, 215000 }); await Settle();
                await check;
                Check("a point checked gives its error", window.Sheet.Check > 27 && window.Sheet.Check < 33, window.Sheet.Check);
                Task stopped = window.TwoPoints();
                window.Canvas.Cancel(); await Settle();
                await stopped;
                Check("calling it off changes nothing", !window.Canvas.Asking && window.Sheet.Check != null && window.Sheet.How == "Two points");

                window.AutoGrids();
                for (int n = 0; n < 100 && window.Sheet.Grids.Count == 0; n++) await Task.Delay(20);
                Check("the grids line it up", window.Sheet.Grids.Count == 6 && window.Sheet.Worst < 1 && Near(Paper(24000, 15000), Real(24000, 15000), 0.5), window.Sheet.Grids.Count + " " + window.Sheet.Worst);
                double[] box = OnPaper(-500, -500), far = OnPaper(12000, 16000);
                int all = window.Sheet.Lines.Count;
                window.SetBox(new[] { box[0], box[1], far[0], far[1] });
                Check("a box leaves out what is outside it", window.Sheet.Lines.Count < all && window.Sheet.Fit != null, window.Sheet.Lines.Count);
                window.Sheet.Accepted = true;
                window.SetBox(window.Sheet.Box);
                window.Show("plan2", false); await Task.Delay(50); Pump(window);
                Check("another plan has its own drawings", window.Sheets.Count == 0 && window.Canvas.Sheets.Count == 0);
                window.Show("plan1", false);
                for (int n = 0; n < 100 && window.Canvas.Sheets.Count == 0; n++) await Task.Delay(20);
                Check("the alignment is kept with the job", window.Sheets.Count == 1 && window.Sheet.Accepted && window.Sheet.Box != null && Near(Paper(24000, 15000), Real(24000, 15000), 0.5));
                window.Close();
            });
        }

        private static bool Near(double[] a, double[] b, double mm) { return a != null && b != null && Math.Abs(a[0] - b[0]) < mm && Math.Abs(a[1] - b[1]) < mm; }
        private static bool Throws(Action what) { try { what(); return false; } catch (InvalidDataException) { return true; } }
        private static Task Settle() { return Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task; }

        /// <summary>Runs something that waits for clicks and files, with the window's messages going round meanwhile.</summary>
        private static void Run(Func<Task> what)
        {
            var frame = new DispatcherFrame();
            Exception trouble = null;
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Dispatcher.CurrentDispatcher.InvokeAsync(async () => { try { await what(); } catch (Exception error) { trouble = error; } finally { frame.Continue = false; } });
            Dispatcher.PushFrame(frame);
            if (trouble != null) Check("the window's checks ran to the end", false, trouble);
        }

        // ============================================================ made-up drawings

        private static string N(double value) { return value.ToString("0.####", CultureInfo.InvariantCulture); }

        /// <summary>The made-up plan at 1:50 on A3: walls, a green duct, a size, six grids with a bubble at both ends, a line past its viewport, and a comment in blue.</summary>
        private static byte[] MadePdf(int turned)
        {
            const double pt = 72 / 25.4;
            string P(double x, double y) { double[] p = OnPaper(x, y); return N(p[0] * pt) + " " + N(p[1] * pt); }
            var draw = new StringBuilder("0.5 w 0 0 0 RG\n");
            draw.Append(P(0, 0) + " m " + P(0, 15000) + " l " + P(24000, 15000) + " l " + P(24000, 0) + " l S\n");
            draw.Append("0.4 0.8 0 RG " + P(0, 0) + " m " + P(24000, 0) + " l S\n");
            draw.Append("q " + P(0, 0) + " " + N(100 * pt) + " " + N(100 * pt) + " re W n 1 0 0 RG " + P(0, 1000) + " m " + P(9000, 1000) + " l S Q\n");
            draw.Append("0 0 0 RG BT /F 8 Tf " + P(3000, 7000) + " Td (800x400) Tj ET\n");
            void Bubble(string name, double x, double y)
            {
                double[] p = OnPaper(x, y);
                double cx = p[0] * pt, cy = p[1] * pt, r = 5 * pt, k = r * 0.5523;
                draw.Append(N(cx + r) + " " + N(cy) + " m " + N(cx + r) + " " + N(cy + k) + " " + N(cx + k) + " " + N(cy + r) + " " + N(cx) + " " + N(cy + r) + " c " + N(cx - k) + " " + N(cy + r) + " " + N(cx - r) + " " + N(cy + k) + " " + N(cx - r) + " " + N(cy) + " c " +
                            N(cx - r) + " " + N(cy - k) + " " + N(cx - k) + " " + N(cy - r) + " " + N(cx) + " " + N(cy - r) + " c " + N(cx + k) + " " + N(cy - r) + " " + N(cx + r) + " " + N(cy - k) + " " + N(cx + r) + " " + N(cy) + " c h S\n");
                draw.Append("BT /F 10 Tf " + N(cx - 3.2) + " " + N(cy - 3.5) + " Td (" + name + ") Tj ET\n");
            }
            for (int n = 0; n < 6; n++) foreach (double end in PlanGrids[n][1] == 1 ? new[] { -1500.0, 16500 } : new[] { -1500.0, 25500 }) if (PlanGrids[n][1] == 1) Bubble(PlanNames[n], PlanGrids[n][0], end); else Bubble(PlanNames[n], end, PlanGrids[n][0]);

            string look = "0 0 1 RG 1 w 1 1 m 99 49 l S", page = "/Type /Page /Parent 2 0 R /MediaBox [0 0 " + N(420 * pt) + " " + N(297 * pt) + "] /Rotate " + turned + " /Resources << /Font << /F 5 0 R >> >>";
            string[] objects =
            {
                "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R 8 0 R] /Count 2 >>", "<< " + page + " /Contents 4 0 R /Annots [6 0 R 9 0 R 11 0 R 13 0 R] >>",
                "<< /Length " + draw.Length + " >>\nstream\n" + draw + "\nendstream", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                "<< /Type /Annot /Subtype /Square /Rect [500 400 600 450] /C [0 0 1] /F 4 /Contents (omit) /AP << /N 7 0 R >> >>",
                "<< /Type /XObject /Subtype /Form /BBox [0 0 100 50] /Length " + look.Length + " >>\nstream\n" + look + "\nendstream", "<< " + page + " /Contents 4 0 R >>",
                // A callout with its arrow at 302,252; a list of two points; a wide see-through stroke along the second.
                "<< /Type /Annot /Subtype /FreeText /IT /FreeTextCallout /Rect [300 250 500 350] /F 4 /Contents (Move this) /DA (/F 8 Tf 0 0 1 rg) /AP << /N 10 0 R >> >>", Form("0 0 200 100", "0 0 1 RG 1 w 120 80 m 2 2 l S 120 60 78 38 re S BT /F 8 Tf 0 0 1 rg 125 75 Td (Move this) Tj ET"),
                "<< /Type /Annot /Subtype /FreeText /Rect [700 600 900 700] /F 4 /Contents (GENERAL:\\r1. Check heights\\r2. Remove hatching) /DA (/F 8 Tf 0 0 1 rg) /AP << /N 12 0 R >> >>", Form("0 0 200 100", "0 0 1 rg BT /F 8 Tf 5 60 Td (1. Check heights) Tj ET BT /F 8 Tf 5 30 Td (2. Remove hatching) Tj ET"),
                "<< /Type /Annot /Subtype /Ink /Rect [700 625 900 640] /F 4 /InkList [[702 632 898 632]] /AP << /N 14 0 R >> >>", Form("0 0 200 15", "/G gs 1 0.3 0.3 RG 14 w 2 7 m 198 7 l S"),
            };
            string Form(string box, string content) { return "<< /Type /XObject /Subtype /Form /BBox [" + box + "] /Resources << /Font << /F 5 0 R >> /ExtGState << /G << /CA 0.4 /ca 0.4 >> >> >> /Length " + content.Length + " >>\nstream\n" + content + "\nendstream"; }
            var file = new StringBuilder("%PDF-1.4\n");
            var places = new List<int>();
            for (int n = 0; n < objects.Length; n++) { places.Add(file.Length); file.Append(n + 1).Append(" 0 obj\n").Append(objects[n]).Append("\nendobj\n"); }
            int table = file.Length;
            file.Append("xref\n0 " + (objects.Length + 1) + "\n0000000000 65535 f \n");
            foreach (int place in places) file.Append(place.ToString("0000000000") + " 00000 n \n");
            file.Append("trailer << /Size " + (objects.Length + 1) + " /Root 1 0 R >>\nstartxref\n" + table + "\n%%EOF\n");
            return Encoding.ASCII.GetBytes(file.ToString());
        }

        /// <summary>The same plan in metres, with the bubbles in it.</summary>
        private static string MadeDxf()
        {
            var text = new StringBuilder("0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\nAC1015\n9\n$INSUNITS\n70\n6\n0\nENDSEC\n0\nSECTION\n2\nTABLES\n0\nTABLE\n2\nLAYER\n70\n2\n0\nLAYER\n2\n0\n70\n0\n62\n7\n6\nCONTINUOUS\n0\nLAYER\n2\nM-Duct\n70\n0\n62\n1\n6\nCONTINUOUS\n0\nENDTAB\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n");
            text.Append("0\nLINE\n8\nM-Duct\n10\n0\n20\n0\n30\n0\n11\n24\n21\n0\n31\n0\n");
            for (int n = 0; n < 6; n++) foreach (double end in PlanGrids[n][1] == 1 ? new[] { -1.5, 16.5 } : new[] { -1.5, 25.5 })
            {
                double x = PlanGrids[n][1] == 1 ? PlanGrids[n][0] / 1000 : end, y = PlanGrids[n][1] == 1 ? end : PlanGrids[n][0] / 1000;
                text.Append("0\nCIRCLE\n8\n0\n10\n" + N(x) + "\n20\n" + N(y) + "\n30\n0\n40\n0.3\n0\nTEXT\n8\n0\n10\n" + N(x - 0.1) + "\n20\n" + N(y - 0.1) + "\n30\n0\n40\n0.2\n1\n" + PlanNames[n] + "\n");
            }
            return text.Append("0\nENDSEC\n0\nEOF\n").ToString();
        }
    }
}
