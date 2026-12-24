using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.IfcConverter;
using RevoBIM.MarkupToRvt.Core;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt
{
    /// <summary>The Drawing tab: linking a PDF or DWG to the plan and lining it up.</summary>
    internal sealed partial class MainWindow
    {
        /// <summary>To this much a drawing is taken to be on the plan, and to this much it is worth a look (docs\Brief.md, step 3).</summary>
        internal const double Good = 10, Fair = 25;

        internal List<Linked> Sheets = new List<Linked>();
        internal Linked Sheet;
        internal Button LinkButton;
        internal readonly StackPanel DrawingPanel = new StackPanel();
        private readonly Slider fade = new Slider { Minimum = 0, Maximum = 1, Value = 0.5, IsMoveToPointEnabled = true, Margin = new Thickness(0, 2, 0, 0) };
        private readonly CheckBox plain = new CheckBox { Content = "Drawing in one colour" };
        private string step = "50", turn = "0.1";
        private bool busy;

        private void SetUpDrawings()
        {
            LinkButton = Press("Link PDF or DWG", ChooseFile, "Puts a PDF or DWG over this plan. You can also drop one on the plan.");
            LinkButton.SetResourceReference(StyleProperty, "GreenButton");
            fade.ValueChanged += (s, e) => { Canvas.Fade = fade.Value; Canvas.Stale(); };
            plain.Click += (s, e) => { Canvas.OneColour = plain.IsChecked == true; Canvas.Stale(); };
            AllowDrop = true;
            DragOver += (s, e) => { e.Effects = Dropped(e).Length > 0 && Plan.Length > 0 ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            Drop += async (s, e) => { e.Handled = true; foreach (string path in Dropped(e)) await Link(path); };
        }

        private static string[] Dropped(DragEventArgs e) { return (e.Data.GetData(DataFormats.FileDrop) as string[] ?? new string[0]).Where(path => Drawings.Kinds.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant())).ToArray(); }

        private async void ChooseFile()
        {
            if (Plan.Length == 0) return;
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Link a PDF or DWG to " + Work.Plans[Plan].Name, Filter = "Drawings (*.pdf;*.dwg;*.dxf)|*.pdf;*.dwg;*.dxf", Multiselect = true };
            string last = Settings.Get("drawings");
            if (!string.IsNullOrEmpty(last) && Directory.Exists(last)) dialog.InitialDirectory = last;
            if (dialog.ShowDialog(this) != true) return;
            Settings.Set("drawings", System.IO.Path.GetDirectoryName(dialog.FileName));
            foreach (string path in dialog.FileNames) await Link(path);
        }

        /// <summary>Links a file to the plan that is shown and lays it down in the middle.</summary>
        internal async Task Link(string path)
        {
            if (busy || Plan.Length == 0) return;
            string folder = Work.Folder, key = Plan;
            Linked one;
            try { one = Drawings.Copy(folder, key, path); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { said.Text = System.IO.Path.GetFileName(path) + " could not be copied: " + error.Message; return; }
            if (!await Read(folder, key, one)) { Drawings.Remove(folder, key, one); return; }
            // The plan may have been changed while it was read: it belongs to the one it was linked to.
            List<Linked> list = Work.Folder == folder && Plan == key ? Sheets : Drawings.Load(folder, key);
            MrPlan plan = MrFile.Read<MrPlan>(MrJob.PlanOf(folder, key));
            if (plan != null) one.Fit = Drawings.First(one, plan, Work.Folder == folder && Plan == key ? Canvas.Box() : new double[] { 0, 0, 1, 1 });
            list.Add(one);
            Drawings.Save(folder, key, list);
            if (list != Sheets) return;
            Sheet = one;
            Tabs.SelectedIndex = 0;
            fade.Value = 0.5;
            ShowSheets();
            Canvas.Fit();
            said.Text = one.Name + " is linked. Line it up with the tools on the right.";
        }

        /// <summary>False when it cannot be read; the reason is on the status line.</summary>
        private async Task<bool> Read(string folder, string key, Linked one)
        {
            busy = true;
            LinkButton.IsEnabled = false;
            said.Text = "Reading " + one.Name + "...";
            one.Trouble = "";
            try { await Task.Run(() => Drawings.Read(folder, key, one)); said.Text = ""; return true; }
            catch (Exception error) { one.Trouble = error.Message; said.Text = one.Name + ": " + error.Message; return false; }
            finally { busy = false; LinkButton.IsEnabled = Plan.Length > 0; }
        }

        /// <summary>Another plan is shown: its own drawings with it.</summary>
        private async void LoadSheets()
        {
            string folder = Work.Folder, key = Plan;
            Canvas.Cancel();
            Sheets = key.Length == 0 ? new List<Linked>() : Drawings.Load(folder, key);
            Sheet = Sheets.FirstOrDefault();
            ShowSheets();
            LinkButton.IsEnabled = key.Length > 0;
            foreach (Linked one in Sheets.ToList())
            {
                while (busy) await Task.Delay(50);
                if (Work.Folder != folder || Plan != key) return;
                await Read(folder, key, one);
                if (Work.Folder != folder || Plan != key) return;
                ShowSheets();
            }
        }

        private void Keep() { Drawings.Save(Work.Folder, Plan, Sheets); }

        private void ShowSheets()
        {
            Canvas.Sheets = Sheets.Where(one => one.Shown && one.Lines != null && one.Fit != null).ToList();
            Canvas.Stale();
            FillDrawing();
            FillLayers();
            LoadRemarks();
        }

        /// <summary>Lined up another way.</summary>
        private void Refit(Fit fit, string how, string text)
        {
            if (fit == null) { said.Text = "Those two points are the same. Try again with two that are far apart."; return; }
            Sheet.Refit(fit, how);
            Keep();
            ShowSheets();
            said.Text = text;
        }

        internal static string Size(Linked one) { return one.Cad ? "Size x " + one.Fit.Scale.ToString("0.####", CultureInfo.InvariantCulture) : "1:" + one.Fit.Scale.ToString("0.##", CultureInfo.InvariantCulture); }

        // ============================================================ the tools

        internal async void AutoGrids()
        {
            Linked one = Sheet;
            if (one?.Sheet == null) return;
            MrPlan plan = Work.Plans[Plan];
            List<GridFit.Bubble> bubbles = GridFit.Bubbles(one.Sheet).Where(b => one.Box == null || Inside(one.Box, b.X, b.Y, 0.15)).ToList();
            GridFit found = await Task.Run(() => GridFit.Find(bubbles, plan.Grids));
            if (Sheet != one) return;
            if (found.Fit == null) { said.Text = found.Trouble; return; }
            Refit(found.Fit, "Grids " + string.Join(", ", found.Misses.Select(miss => miss.Name).OrderBy(name => name.Length).ThenBy(name => name)), "Lined up to " + found.Misses.Count + " grids, " + Size(one) + "." + (found.Left.Count > 0 ? " These did not agree and were left out: " + string.Join(", ", found.Left) + "." : ""));
            one.Grids = found.Misses;
            Keep();
            FillDrawing();
            Canvas.Fit();
        }

        /// <param name="slack">Bubbles sit outside the plan, so a little way outside the box counts.</param>
        private static bool Inside(double[] box, double x, double y, double slack)
        {
            double w = (box[2] - box[0]) * slack, h = (box[3] - box[1]) * slack;
            return x > box[0] - w && x < box[2] + w && y > box[1] - h && y < box[3] + h;
        }

        internal async Task TwoPoints()
        {
            Linked one = Sheet;
            if (one?.Lines == null) return;
            double[] a = await Canvas.Ask(one, "1 of 4: click a point on the drawing, such as a wall corner or a grid crossing"); if (a == null) return;
            double[] b = await Canvas.Ask(null, "2 of 4: click the same point on the Revit plan"); if (b == null) return;
            double[] c = await Canvas.Ask(one, "3 of 4: click a second point on the drawing, as far from the first as you can"); if (c == null) return;
            double[] d = await Canvas.Ask(null, "4 of 4: click that same point on the Revit plan"); if (d == null) return;
            if (Sheet != one) return;
            Fit fit = Fit.Two(one.Fit.Back(a[0], a[1]), b, one.Fit.Back(c[0], c[1]), d);
            double was = Math.Max(1, Work.Plans[Plan].Scale);
            string size = fit == null || one.Cad ? "" : Math.Abs(fit.Scale / was - 1) > 0.005 ? " The drawing came out at 1:" + fit.Scale.ToString("0.##", CultureInfo.InvariantCulture) + " and the Revit plan is 1:" + was + ": check that both pairs were the same points." : " The drawing came out at 1:" + fit.Scale.ToString("0.##", CultureInfo.InvariantCulture) + ".";
            Refit(fit, "Two points", "Lined up." + size + " Now check a third point.");
        }

        internal async Task CheckPoint()
        {
            Linked one = Sheet;
            if (one?.Lines == null) return;
            double[] a = await Canvas.Ask(one, "Click a point on the drawing that was not used to line it up"); if (a == null) return;
            double[] b = await Canvas.Ask(null, "Click the same point on the Revit plan"); if (b == null) return;
            if (Sheet != one) return;
            one.Check = Math.Round(Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1])), 1);
            Keep();
            FillDrawing();
            said.Text = "The drawing is " + Mm(one.Check.Value) + " out at that point.";
        }

        /// <summary>One point of the drawing onto one of the plan, its size and turn left as they are.</summary>
        internal async Task OnePoint()
        {
            Linked one = Sheet;
            if (one?.Lines == null) return;
            double[] a = await Canvas.Ask(one, "Click a point on the drawing"); if (a == null) return;
            double[] b = await Canvas.Ask(null, "Click where it belongs on the Revit plan"); if (b == null) return;
            if (Sheet == one) Refit(one.Fit.Moved(b[0] - a[0], b[1] - a[1]), "One point, " + Size(one), "Moved. Now check a point far from that one.");
        }

        private async void Measure(TextBox length)
        {
            Linked one = Sheet;
            if (one?.Lines == null || !Typed(length, out double mm)) return;
            double[] a = await Canvas.Ask(one, "Click one end of the distance on the drawing"); if (a == null) return;
            double[] b = await Canvas.Ask(one, "Click the other end"); if (b == null) return;
            double now = Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]));
            if (Sheet != one) return;
            if (now < 1e-3) { said.Text = "Those two points are the same."; return; }
            Refit(one.Fit.About(a, one.Fit.Scale * mm / now, one.Fit.Turn), "Known distance", "The drawing is now " + Size(one) + ". Put it in place with One point.");
        }

        private async void DrawBox()
        {
            Linked one = Sheet;
            if (one?.Lines == null) return;
            double[] a = await Canvas.Ask(one, "Click one corner of a box round the plan on the drawing", false); if (a == null) return;
            double[] b = await Canvas.Ask(one, "Click the opposite corner", false, a); if (b == null) return;
            if (Sheet != one) return;
            // The box is square to the drawing, which may lie turned.
            double[] p = one.Fit.Back(a[0], a[1]), q = one.Fit.Back(b[0], b[1]);
            if (Math.Abs(p[0] - q[0]) < 1e-3 || Math.Abs(p[1] - q[1]) < 1e-3) return;
            SetBox(new[] { Math.Min(p[0], q[0]), Math.Min(p[1], q[1]), Math.Max(p[0], q[0]), Math.Max(p[1], q[1]) });
        }

        internal void SetBox(double[] box)
        {
            Sheet.Box = box;
            Sheet.Cut();
            Keep();
            ShowSheets();
        }

        private async void Turn(int page)
        {
            Linked one = Sheet;
            int was = one.Page;
            if (page == was) return;
            one.Page = page;
            double[] box = one.Box;
            one.Box = null;
            if (await Read(Work.Folder, Plan, one)) { if (Sheets.Contains(one)) { one.Refit(one.Fit, ""); one.Before.Clear(); Keep(); } }
            else { one.Page = was; one.Box = box; }
            ShowSheets();
        }

        private void Unlink()
        {
            if (!Prompt.Ask(this, "Remove " + Sheet.Name + "?", "The drawing and how it was lined up are taken off this plan. The original file is not touched.", "Remove", "Keep")) return;
            Linked one = Sheet;
            Sheets.Remove(one);
            Sheet = Sheets.FirstOrDefault();
            Keep();
            Drawings.Remove(Work.Folder, Plan, one);
            Canvas.Cancel();
            ShowSheets();
        }

        private bool Typed(TextBox box, out double value)
        {
            if (double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0) return true;
            said.Text = "Type a number above zero.";
            box.Focus();
            return false;
        }

        // ============================================================ the tab

        private static string Mm(double mm) { return mm.ToString("0.#", CultureInfo.InvariantCulture) + " mm"; }
        private static string Lamp(double mm) { return mm <= Good ? "GreenBrush" : mm <= Fair ? "OrangeBrush" : "RedBrush"; }

        private static Panel Row(params UIElement[] parts)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (UIElement part in parts.Where(one => one != null)) { if (part is FrameworkElement one) one.Margin = new Thickness(0, 0, 6, 4); row.Children.Add(part); }
            return row;
        }

        private static TextBox Field(string text, double width) { return new TextBox { Text = text, Width = width, VerticalAlignment = VerticalAlignment.Center }; }

        private void FillDrawing()
        {
            StackPanel into = DrawingPanel;
            into.Children.Clear();
            if (Sheets.Count == 0)
            {
                into.Children.Add(At(Text("No drawing on this plan yet", 13, true), 0, 0, 0, 6));
                into.Children.Add(At(Text("Press Link PDF or DWG above the plan, or drop a file on it. Then line it up here.", 12, false, "MutedBrush"), 0, 0, 0, 0));
                return;
            }
            Heading(into, "Drawings on this plan");
            foreach (Linked one in Sheets)
            {
                var words = new StackPanel();
                words.Children.Add(Text(one.Name, 12.5, one == Sheet));
                double? worst = one.Worst;
                string state = one.Trouble.Length > 0 ? one.Trouble : one.Lines == null ? "Reading..." : one.Accepted ? "Accepted" + (worst == null ? ", not checked" : ", within " + Mm(worst.Value)) : one.How.Length == 0 ? "Not lined up yet" : worst == null ? "Lined up, not checked" : "Lined up, within " + Mm(worst.Value);
                words.Children.Add(Text(state, 11, false, one.Trouble.Length > 0 ? "RedBrush" : one.How.Length == 0 || worst == null ? "OrangeBrush" : Lamp(worst.Value)));
                var show = new CheckBox { IsChecked = one.Shown, ToolTip = "Show this drawing", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                show.Click += (s, e) => { one.Shown = show.IsChecked == true; Keep(); ShowSheets(); };
                DockPanel.SetDock(show, Dock.Left);
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 5), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = one.From };
                row.Children.Add(show);
                row.Children.Add(words);
                row.MouseLeftButtonUp += (s, e) => { if (Sheet == one) return; Canvas.Cancel(); Sheet = one; ShowSheets(); };
                into.Children.Add(row);
            }
            Linked it = Sheet;
            if (it == null) return;
            if (it.Lines == null || it.Fit == null) { into.Children.Add(Row(Press("Remove", Unlink, "Takes the drawing off this plan."))); return; }
            foreach (string note in it.Sheet.Notes) into.Children.Add(At(Text(note, 11.5, false, "OrangeBrush"), 0, 2, 0, 4));

            if (it.Pages > 1)
            {
                var pages = new ComboBox { Width = 110 };
                for (int n = 1; n <= it.Pages; n++) pages.Items.Add("Page " + n);
                pages.SelectedIndex = it.Page;
                pages.IsEnabled = !it.Accepted;
                pages.SelectionChanged += (s, e) => Turn(pages.SelectedIndex);
                into.Children.Add(Row(pages));
            }

            Heading(into, "Drawing or Revit");
            into.Children.Add(fade.Parent == null ? fade : Loose(fade));
            var ends = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            TextBlock right = Text("Drawing", 11, false, "MutedBrush");
            DockPanel.SetDock(right, Dock.Right);
            ends.Children.Add(right);
            ends.Children.Add(Text("Revit", 11, false, "MutedBrush"));
            into.Children.Add(ends);
            into.Children.Add(Loose(plain));

            if (it.Accepted)
            {
                Heading(into, "Lined up");
                into.Children.Add(At(Text(it.How + "  ·  " + Size(it), 12, false, "MutedBrush"), 0, 0, 0, 8));
                into.Children.Add(Row(Press("Change the alignment", () => { it.Accepted = false; Keep(); ShowSheets(); }, "Unlocks it."), Press("Remove", Unlink, "Takes the drawing off this plan.")));
                return;
            }

            Heading(into, "1. Line it up");
            Button auto = Press("Match grids", AutoGrids, "Finds the grid bubbles on the drawing and fits them all to Revit's grids of the same name."),
                   two = Press("Two points", async () => await TwoPoints(), "Two points on the drawing, then the same two on the plan. Sets place, turn and size. For drawings without grids: use wall corners.");
            two.SetResourceReference(StyleProperty, "OrangeButton");
            into.Children.Add(Row(auto, two, Press("One point", async () => await OnePoint(), "Moves the drawing. Its size and turn stay.")));

            TextBox scale = Field(it.Fit.Scale.ToString("0.####", CultureInfo.InvariantCulture), 70), known = Field("1000", 70);
            into.Children.Add(Row(Text(it.Cad ? "Size x" : "Scale 1:"), scale, Press("Set", () =>
            {
                if (!Typed(scale, out double value)) return;
                Refit(it.Fit.About(it.Fit.To((Drawings.Extent(it)[0] + Drawings.Extent(it)[2]) / 2, (Drawings.Extent(it)[1] + Drawings.Extent(it)[3]) / 2), value, it.Fit.Turn), "Typed scale", "The drawing is now " + Size(it) + ". Put it in place with One point.");
            }, it.Cad ? "How many millimetres one of the drawing's is. 1000 when it was drawn in metres and does not say so." : "The scale printed on the sheet.")));
            into.Children.Add(Row(Text("Known distance"), known, Text("mm"), Press("Pick it", () => Measure(known), "Type a distance written on the drawing, then click its two ends.")));

            List<Linked> others = Sheets.Where(one => one != it && one.Fit != null && one.How.Length > 0 && one.Cad == it.Cad).ToList();
            var names = others.Select(one => one.Name).ToList();
            foreach (var other in Work.Plans.Where(pair => pair.Key != Plan)) foreach (Linked one in Drawings.Load(Work.Folder, other.Key).Where(one => one.Fit != null && one.How.Length > 0 && one.Cad == it.Cad)) { others.Add(one); names.Add(other.Value.Name + ": " + one.Name); }
            if (others.Count > 0)
            {
                var same = new ComboBox { Width = 200, ToolTip = "For sheets laid out alike: takes the place, turn and size of a drawing that is lined up. Check it after." };
                same.Items.Add("Same as...");
                foreach (string name in names) same.Items.Add(name);
                same.SelectedIndex = 0;
                same.SelectionChanged += (s, e) => { if (same.SelectedIndex > 0) Refit(others[same.SelectedIndex - 1].Fit, "Same as " + names[same.SelectedIndex - 1], "Lined up the same. Now check a point."); };
                into.Children.Add(Row(same));
            }

            Heading(into, "2. Fine tune");
            TextBox by = Field(step, 52), angle = Field(turn, 52);
            by.TextChanged += (s, e) => step = by.Text;
            angle.TextChanged += (s, e) => turn = angle.Text;
            Button Nudge(string sign, int x, int y, string tip) { return Press(sign, () => { if (Typed(by, out double mm)) { MrPlan plan = Work.Plans[Plan]; Refit(it.Fit.Moved((x * plan.Right[0] + y * plan.Up[0]) * mm, (x * plan.Right[1] + y * plan.Up[1]) * mm), How(it), ""); } }, tip); }
            Button Rotate(string sign, int way, string tip) { return Press(sign, () => { if (Typed(angle, out double degrees)) Refit(it.Fit.About(Canvas.Middle(), it.Fit.Scale, it.Fit.Turn + way * degrees * Math.PI / 180), How(it), ""); }, tip); }
            into.Children.Add(Row(Text("Move"), by, Text("mm"), Nudge("←", -1, 0, "Left"), Nudge("→", 1, 0, "Right"), Nudge("↑", 0, 1, "Up"), Nudge("↓", 0, -1, "Down")));
            into.Children.Add(Row(Text("Turn"), angle, Text("degrees"), Rotate("↺", 1, "Anticlockwise, about the middle of what is on the screen"), Rotate("↻", -1, "Clockwise, about the middle of what is on the screen")));
            if (it.Before.Count > 0) into.Children.Add(Row(Press("Undo", () => { Fit was = it.Before.Pop(); it.Fit = null; it.Refit(was, it.Before.Count == 0 ? "" : "Undone"); Keep(); ShowSheets(); }, "The last change to the alignment.")));

            Heading(into, "3. Check it");
            into.Children.Add(Row(Press("Check a point", async () => await CheckPoint(), "Click a point on the drawing that was not used to line it up, then the same point on the plan.")));
            if (it.Check != null) into.Children.Add(Text("Out by " + Mm(it.Check.Value) + " at the point checked", 12.5, true, Lamp(it.Check.Value)));
            if (it.Grids.Count > 0)
            {
                into.Children.Add(At(Text("Error at each grid, with that grid left out of the fit", 11.5, false, "MutedBrush"), 0, 4, 0, 2));
                var each = new WrapPanel();
                foreach (GridMiss miss in it.Grids) each.Children.Add(At(Text(miss.Name + "  " + Mm(miss.Mm), 12, false, Lamp(miss.Mm)), 0, 1, 14, 1));
                into.Children.Add(each);
            }

            Heading(into, "4. Accept");
            Button accept = Press("Accept the alignment", () => { it.Accepted = true; Keep(); ShowSheets(); said.Text = "The alignment is locked."; }, "Locks it, so it cannot be moved by accident. The modelling starts from this.");
            accept.SetResourceReference(StyleProperty, "GreenButton");
            accept.IsEnabled = it.How.Length > 0;
            into.Children.Add(Row(accept));

            Heading(into, "This drawing");
            into.Children.Add(Row(Press("Box round the plan", DrawBox, "Keeps only what is inside a box: leaves out legends, details and the title block."),
                                  it.Box == null ? null : Press("Whole sheet", () => SetBox(null), "Takes the box away."), Press("Remove", Unlink, "Takes the drawing off this plan.")));
        }

        /// <summary>A nudge does not make a drawing lined up, or change by what it was.</summary>
        private static string How(Linked one) { return one.How.Length == 0 ? "By eye" : one.How.EndsWith("adjusted") || one.How == "By eye" ? one.How : one.How + ", adjusted"; }

        /// <summary>Taken out of the panel it was in the last time, which is thrown away.</summary>
        private static UIElement Loose(FrameworkElement part) { (part.Parent as Panel)?.Children.Remove(part); return part; }
    }
}
