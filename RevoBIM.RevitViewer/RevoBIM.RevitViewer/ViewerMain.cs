using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.RevitViewer
{
    /// <summary>
    /// The app's window. The page (Viewer\viewer.js) does everything there is to do with models on show; this finds the models, has Revit read
    /// those it has not read yet, and works out where each lies beside the first.
    /// </summary>
    internal sealed class ViewerMain : ViewerWindow
    {
        private sealed class Entry
        {
            internal string Key, File;
            internal I2rScene Scene;
            internal bool Touched;
        }

        private const double Metre = 0.3048;
        private static readonly string[] Ways = { "Automatic", "Shared coordinates", "Internal origin" };

        private readonly List<Entry> models = new List<Entry>();
        private readonly ComboBox line = new ComboBox { MinWidth = 160, ItemsSource = Ways };
        private readonly TextBlock about = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 760, Margin = new Thickness(16, 0, 10, 0) };
        private readonly ProgressBar bar = new ProgressBar { Width = 180, Height = 10, Maximum = 1, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button stop = new Button { Content = "Stop", ToolTip = "Stop reading", Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed };
        /// <summary>The first model put up since the window was empty: the others are placed by it.</summary>
        private I2rScene frame;
        private Batch reading;
        private bool asking, stopped, closed;
        private string idle = Empty;
        private double share = 1;
        private int made;

        private const string Empty = "Open a Revit model, or drop one here.";

        internal ViewerMain() : base("RevoBIM Revit Viewer", "Revit Viewer", true)
        {
            MinWidth = 1120;
            MinHeight = 680;
            var label = new TextBlock { Text = "Line up models by", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            line.SelectedIndex = Math.Max(0, Array.IndexOf(Ways, Settings.Get("line up", Ways[0])));
            line.ToolTip = "Where appended models go. Automatic uses shared coordinates, or the internal origin when those would put a model far away from the others.";
            stop.SetResourceReference(StyleProperty, "RedGhostButton");
            about.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            foreach (FrameworkElement one in new FrameworkElement[] { label, line, about, bar, stop }) Strip.Children.Add(one);
            line.SelectionChanged += (s, e) =>
            {
                Settings.Set("line up", Ways[line.SelectedIndex]);
                if (models.Count > 1) Send(new { type = "places", places = models.Select(one => new { key = one.Key, at = At(one.Scene) }) });
            };
            stop.Click += (s, e) => { stopped = true; reading?.Stop(); };
            Closed += (s, e) => { closed = stopped = true; reading?.StopAndWait(); };
        }

        protected override string Models { get { Directory.CreateDirectory(Scenes.Folder); return Scenes.Folder; } }
        protected override string Unharmed { get { return "Open fewer models at once. The models themselves are not affected."; } }

        // ============================================================ which models

        internal void Ask(bool append)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = append ? "Choose the Revit models to append" : "Choose the Revit models to open", Filter = "Revit models (*.rvt)|*.rvt", Multiselect = true };
            if (dialog.ShowDialog(this) == true) Open(dialog.FileNames, append);
        }

        private static bool Same(string one, string other) { return string.Equals(one, other, StringComparison.OrdinalIgnoreCase); }

        /// <summary>Shows those that Revit has read already, and has it read the others.</summary>
        internal void Open(IEnumerable<string> files, bool append)
        {
            List<string> all = files.Where(file => Same(Path.GetExtension(file), ".rvt")).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (all.Count == 0) return;
            if (!append) foreach (Entry one in models.ToList()) Remove(one);
            var unread = new List<string>();
            foreach (string file in all.Where(file => !models.Any(one => Same(one.File, file)))) if (!Show(file)) unread.Add(file);
            About();
            if (unread.Count > 0) Read(unread, false);
        }

        private void Remove(Entry one)
        {
            models.Remove(one);
            if (models.Count == 0) frame = null;
            Send(new { type = "remove", key = one.Key });
            About();
        }

        private bool Show(string file)
        {
            I2rScene scene = Scenes.Find(file, false, out bool touched);
            if (scene == null) return false;
            Entry one = models.FirstOrDefault(entry => Same(entry.File, file));
            if (one == null) models.Add(one = new Entry { Key = "m" + ++made, File = file });
            one.Scene = scene;
            one.Touched = touched;
            // Read again and alone: nothing is left of what it was placed by.
            if (frame == null || models.Count == 1) { frame = scene; Ground(); }
            Put(one);
            return true;
        }

        private void Ground() { if (frame != null) Send(new { type = "ground", height = frame.Origin[2] * Metre }); }

        private void Put(Entry one)
        {
            Send(new
            {
                type = "load", key = one.Key, name = Path.GetFileNameWithoutExtension(one.File), url = Address(one.Scene.Path), list = Address(I2rScene.ListOf(one.Scene.Path)), at = At(one.Scene),
                about = one.File + "\nRead by Revit " + one.Scene.Revit + (one.Scene.Shapeless > 0 ? ". " + one.Scene.Shapeless.ToString("N0") + " elements have nothing to draw" : "") +
                        (one.Touched ? "\nIts date has changed since. Read again if you saved it." : ""),
            });
        }

        private double[] At(I2rScene scene) { return Place(frame, scene, line.SelectedIndex); }

        /// <summary>
        /// Where a model goes beside the first one, whose corner of the world the page uses: x, y (up) and z in metres, and the turn seen from above.
        /// Way 1 is by shared coordinates, 2 by the internal origins, and 0 by shared coordinates unless they put it kilometres further off.
        /// </summary>
        internal static double[] Place(I2rScene first, I2rScene other, int way)
        {
            if (first == other) return new double[4];
            double[] a = first.Shared, b = other.Shared, o = other.Origin, f = first.Origin;
            var inner = new[] { (o[0] - f[0]) * Metre, (o[2] - f[2]) * Metre, (f[1] - o[1]) * Metre, 0 };
            if (way == 2) return inner;
            // Into shared coordinates by the one, and out of them by the other.
            double east = b[0] + b[3] * o[0] - b[4] * o[1] - a[0], north = b[1] + b[4] * o[0] + b[3] * o[1] - a[1], height = b[2] + o[2] - a[2];
            double x = a[3] * east + a[4] * north, y = a[3] * north - a[4] * east;
            var shared = new[] { (x - f[0]) * Metre, (height - f[2]) * Metre, (f[1] - y) * Metre, Math.Atan2(b[4], b[3]) - Math.Atan2(a[4], a[3]) };
            double Far(double[] at) { return Math.Sqrt(at[0] * at[0] + at[1] * at[1] + at[2] * at[2]); }
            return way == 0 && Far(shared) > 3000 && Far(inner) < Far(shared) ? inner : shared;
        }

        // ============================================================ having Revit read some

        private void Status(string text, double part = 1)
        {
            about.Text = about.ToolTip as string == text ? about.Text : text;
            about.ToolTip = text;
            bar.Value = part;
            idle = text.Length == 0 ? Empty : text;
            share = part;
            Send(new { type = "idle", text = idle, share });
        }

        /// <summary>The line over the model, when nothing is under way.</summary>
        private void About()
        {
            if (reading != null || asking) return;
            List<string> touched = models.Where(one => one.Touched).Select(one => Path.GetFileName(one.File)).ToList();
            Status(touched.Count > 0 ? "The date of " + string.Join(", ", touched) + " has changed since it was read. Use its read again button if you saved it." : "");
        }

        private void Busy(bool on)
        {
            asking = on;
            bar.Visibility = stop.Visibility = on && reading != null ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Starts a Revit on copies of the models, after asking. Each one is shown as soon as it has been read.</summary>
        private async void Read(List<string> files, bool known)
        {
            if (reading != null || asking)
            {
                Prompt.Ask(this, "Revit is still reading a model.", "Add the next one when it has finished.", "Close");
                return;
            }
            string names = string.Join("\n", files.Take(8).Select(Path.GetFileName)) + (files.Count > 8 ? "\nand " + (files.Count - 8) + " more" : "");
            if (Batch.AnyRunning())
            {
                Prompt.Ask(this, "Revit is busy converting or reading other files.", "It has to read this first:\n" + names + "\n\nTwo Revits at once would slow both down. Open it again when the other has finished.", "Close");
                return;
            }
            asking = true;
            stopped = false;
            string trouble = "";
            try
            {
                var years = new Dictionary<string, int>();
                await Task.Run(() => { foreach (string file in files) { try { years[file] = Scenes.SavedIn(file); } catch (Exception) { years[file] = 0; } } });
                if (closed) return;
                List<RevitInstall> revits = RevitInstall.Find();
                var groups = files.GroupBy(file => Scenes.Reader(revits, years[file])).ToList();
                foreach (var none in groups.Where(group => group.Key == null))
                    trouble = string.Join(", ", none.Select(Path.GetFileName)) + " cannot be read: that needs Revit " + none.Max(file => years[file]) + " or later on this computer, with the RevoBIM add-in " + I2rJob.FirstAddin + " or later.";
                groups.RemoveAll(group => group.Key == null);
                if (groups.Count == 0) return;
                if (!Prompt.Ask(this, known ? "Read this model again?" : files.Count == 1 ? "Revit has to read this model first." : "Revit has to read these models first.",
                    names + "\n\nRevit " + string.Join(" and ", groups.Select(group => group.Key.Year).OrderBy(year => year)) + " is started in the background, opens " + (files.Count == 1 ? "a copy and hands its" : "copies and hands their") +
                    " shapes over. That takes a minute or more for each, by its size. After that " + (files.Count == 1 ? "it opens" : "they open") + " here at once, until saved again. The models themselves are not changed." +
                    (trouble.Length > 0 ? "\n\n" + trouble : ""), "Read", "Cancel")) return;
                await Task.Run(() => Scenes.Tidy());
                foreach (var group in groups)
                {
                    if (stopped || closed) break;
                    List<BatchRow> rows = group.Select(file => new BatchRow { Source = file, Scene = Scenes.For(file) }).ToList();
                    await Run(rows, group.Key.Exe, "/nosplash");
                    foreach (BatchRow row in rows.Where(row => row.State == RowState.Failed)) trouble += (trouble.Length > 0 ? " " : "") + Path.GetFileName(row.Source) + " could not be read: " + row.Text;
                }
            }
            catch (Exception error) { trouble = error.Message; }
            finally
            {
                Busy(false);
                if (!closed) { if (trouble.Length > 0) Status(trouble); else About(); }
            }
        }

        internal async Task Run(List<BatchRow> rows, string exe, string arguments)
        {
            var over = new TaskCompletionSource<bool>();
            var up = new HashSet<BatchRow>();
            Batch mine = reading = new Batch(rows, exe, arguments, false, false);
            Busy(true);
            mine.Changed = () => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (closed) { over.TrySetResult(false); return; }
                foreach (BatchRow row in rows.Where(row => row.State == RowState.Done && up.Add(row)))
                    if (!Show(row.Source)) { row.State = RowState.Failed; row.Text = "its file changed while it was read"; }
                if (!mine.Running) { over.TrySetResult(true); return; }
                BatchRow now = rows.FirstOrDefault(row => row.State == RowState.Running);
                Status(now == null || now.Text.Length == 0 ? mine.Headline : Path.GetFileName(now.Source) + ": " + char.ToLowerInvariant(now.Text[0]) + now.Text.Substring(1), (rows.Count(row => row.State == RowState.Done || row.State == RowState.Failed) + (now == null ? 0 : now.Progress)) / rows.Count);
            }));
            Status("Starting Revit", 0);
            mine.Start();
            await over.Task;
            reading = null;
        }

        // ============================================================ to and from the page

        protected override void Begun()
        {
            Send(new { type = "idle", text = idle, share });
            Ground();
            foreach (Entry one in models) Put(one);
        }

        protected override void Hear(string type, Dictionary<string, object> message)
        {
            Entry one = message.TryGetValue("key", out object key) ? models.FirstOrDefault(entry => entry.Key == (string)key) : null;
            // Not from within the page's own message: a dialog would hold the page up.
            void Later(Action what) { Dispatcher.BeginInvoke(what); }
            switch (type)
            {
                case "open": Later(() => Ask(false)); break;
                case "append": Later(() => Ask(true)); break;
                case "drop": if (message.TryGetValue("files", out object files)) Later(() => Open((string[])files, true)); break;
                case "remove": if (one != null) Remove(one); break;
                case "again":
                    if (one == null) break;
                    if (File.Exists(one.File)) Later(() => Read(new List<string> { one.File }, true));
                    else Later(() => Prompt.Ask(this, "This model is not there any more.", one.File, "Close"));
                    break;
                case "failed":
                    if (one == null) break;
                    models.Remove(one);
                    if (models.Count == 0) frame = null;
                    Status(Path.GetFileName(one.File) + " could not be shown. " + message["text"]);
                    break;
            }
        }
    }
}
