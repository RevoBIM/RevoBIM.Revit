using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.IfcConverter
{
    /// <summary>The shapes Revit has written of the models reviewed on this computer, one set for each RVT. Only copies: anything here can go.</summary>
    internal static class Scenes
    {
        private const long Room = 4L << 30;

        internal static string Folder
        {
            get
            {
                return Settings.Keep ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "RvtReviews")
                    : Path.Combine(Path.GetTempPath(), "revobim_rvt_reviews_selftest");
            }
        }

        /// <summary>Where the scene of a model is, or will be.</summary>
        internal static string For(string rvt)
        {
            using (SHA1 hash = SHA1.Create())
            {
                string key = string.Concat(hash.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(rvt).ToUpperInvariant())).Take(8).Select(one => one.ToString("x2")));
                return Path.Combine(Folder, key + ".r3d");
            }
        }

        /// <summary>The scene of the model as it is now, or null. A model with the same size but another time is shown, with touched true: a sync sets the time too.</summary>
        internal static I2rScene Find(string rvt, bool parts, out bool touched)
        {
            touched = false;
            string path = For(rvt);
            I2rScene scene = I2rScene.Read(path, false);
            var file = new FileInfo(rvt);
            if (scene == null || !file.Exists || scene.Length != file.Length) return null;
            touched = scene.Modified != file.LastWriteTimeUtc.Ticks;
            return parts ? I2rScene.Read(path) : scene;
        }

        /// <summary>Those not made for a month go, and the oldest when there is too much.</summary>
        internal static void Tidy()
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                long sum = 0;
                foreach (FileInfo file in new DirectoryInfo(Folder).GetFiles("*.r3d*").OrderByDescending(one => one.LastWriteTimeUtc))
                {
                    sum += file.Length;
                    if (sum <= Room && file.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-30)) continue;
                    try
                    {
                        file.Delete();
                        if (file.Extension == ".r3d") File.Delete(I2rScene.ListOf(file.FullName));
                    }
                    catch (IOException) { }
                }
            }
            catch (Exception error) { Trace.WriteLine(error); }
        }

        /// <summary>The Revit year a model was saved in, or 0 when the file does not say. It is plain text in every RVT: "Format: 2024".</summary>
        internal static int SavedIn(string rvt)
        {
            const string mark = "F\0o\0r\0m\0a\0t\0:\0 \0";
            const int most = 1 << 22, over = 64;
            Encoding bytes = Encoding.GetEncoding(28591);
            var buffer = new byte[most + over];
            using (var stream = new FileStream(rvt, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
            {
                int kept = 0;
                for (int read = stream.Read(buffer, 0, most); read > 0; read = stream.Read(buffer, kept, most))
                {
                    string text = bytes.GetString(buffer, 0, kept + read);
                    for (int at = text.IndexOf(mark, StringComparison.Ordinal); at >= 0; at = text.IndexOf(mark, at + 1, StringComparison.Ordinal))
                        if (at + mark.Length + 8 <= text.Length && int.TryParse(text.Substring(at + mark.Length, 8).Replace("\0", ""), NumberStyles.None, CultureInfo.InvariantCulture, out int year) && year > 2000 && year < 2100) return year;
                    // The end goes before the next part, in case the mark is cut in two.
                    int all = kept + read;
                    kept = Math.Min(over, all);
                    Buffer.BlockCopy(buffer, all - kept, buffer, 0, kept);
                }
            }
            return 0;
        }

        /// <summary>The Revit to read a model with: the one it was saved in, or the next newer. An older one cannot open it.</summary>
        internal static RevitInstall Reader(List<RevitInstall> revits, int year)
        {
            return revits.Where(one => one.Problem.Length == 0 && int.Parse(one.Year, CultureInfo.InvariantCulture) >= year).OrderBy(one => one.Year).FirstOrDefault();
        }
    }

    /// <summary>
    /// Revit models in 3D, for going over their categories: the list on the left, one or more isolated by clicking them, the rest see-through.
    /// No library outside Revit reads the shapes of an RVT reliably, so Revit writes them out: the converter does as it saves a model, and for
    /// any other one the app has a Revit of its own read a copy. The model itself is never opened here or changed.
    /// </summary>
    internal sealed class ReviewWindow : ViewerWindow
    {
        private static readonly string[] Ways = { "Revit category", "Category and type", "IFC class", "Level" };

        private readonly ComboBox models = new ComboBox { MinWidth = 320, MaxWidth = 620 };
        private readonly TextBlock about = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(14, 0, 14, 0) };
        private readonly Button again, stop;
        private readonly Func<bool> busy;
        private I2rScene scene;
        private Batch reading;
        private string current = "", say = "";
        private double share = 1;
        private int way;
        private bool filling, closed;

        private sealed class Model
        {
            internal string File;
            public override string ToString() { return Path.GetFileName(File); }
        }

        /// <param name="busy">Whether the app is converting, when a second Revit would be too much.</param>
        internal ReviewWindow(Func<bool> busy) : base("RevoBIM IFC Converter - 3D review", "3D review")
        {
            this.busy = busy;
            Button Make(string text, string tip, string style, Action click)
            {
                var button = new Button { Content = text, ToolTip = tip, Margin = new Thickness(6, 0, 0, 0) };
                button.SetResourceReference(StyleProperty, style);
                button.Click += (s, e) => click();
                return button;
            }
            var label = new TextBlock { Text = "Revit model", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            again = Make("Read again", "Have Revit read the model once more, for what was changed in it since", "BaseButton", () => Read(current, true));
            stop = Make("Stop", "Stop reading this model", "RedGhostButton", () => reading?.Stop());
            stop.Visibility = Visibility.Collapsed;
            about.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            foreach (FrameworkElement one in new FrameworkElement[] { label, models, Make("Open RVT...", "Review another Revit model", "BaseButton", Pick), again, stop }) Strip.Children.Add(one);
            Strip.Children.Add(about);
            models.SelectionChanged += (s, e) => { if (!filling && models.SelectedItem is Model model) Turn(model.File); };
            AllowDrop = true;
            Closed += (s, e) => { closed = true; reading?.Stop(); };
        }

        internal static string[] Ask(Window owner)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose the Revit models to review", Filter = "Revit models (*.rvt)|*.rvt", Multiselect = true };
            return dialog.ShowDialog(owner) == true ? dialog.FileNames : new string[0];
        }

        private void Pick()
        {
            string[] files = Ask(this);
            if (files.Length > 0) Open(files);
        }

        /// <summary>Puts the models in the list and shows the first.</summary>
        internal void Open(IEnumerable<string> files)
        {
            List<string> all = files.ToList();
            if (all.Count == 0) return;
            filling = true;
            foreach (string file in all.Where(file => models.Items.Cast<Model>().All(one => !Same(one.File, file)))) models.Items.Add(new Model { File = file });
            models.SelectedItem = models.Items.Cast<Model>().First(one => Same(one.File, all[0]));
            filling = false;
            Turn(all[0]);
        }

        private static bool Same(string one, string other) { return string.Equals(one, other, StringComparison.OrdinalIgnoreCase); }

        private void Turn(string file)
        {
            if (reading != null) { Reselect(); return; }
            current = file;
            if (!Show(file)) Read(file, false);
        }

        private void Reselect()
        {
            filling = true;
            models.SelectedItem = models.Items.Cast<Model>().FirstOrDefault(one => Same(one.File, current));
            filling = false;
        }

        private bool Show(string file)
        {
            scene = Scenes.Find(file, true, out bool touched);
            if (scene == null) return false;
            about.Text = scene.Parts.Count.ToString("N0") + " elements, " + scene.Parts.Select(part => part.Category).Distinct().Count() + " categories, read by Revit " + scene.Revit +
                         (scene.Shapeless > 0 ? ". " + scene.Shapeless.ToString("N0") + " more have nothing to draw" : "") + (touched ? ". The file's date has changed since: Read again if you saved it." : ".");
            about.ToolTip = about.Text + "\n" + file;
            Restart();
            return true;
        }

        private void Blank(string text, double part = 1)
        {
            say = text;
            share = part;
            if (scene != null) { scene = null; Restart(); }
            else Say(say, share);
        }

        // ============================================================ having Revit read one

        /// <summary>Starts a Revit on a copy of the model, after asking. The window shows how it gets on.</summary>
        private async void Read(string file, bool known)
        {
            if (reading != null || file.Length == 0) return;
            about.Text = "";
            if (!File.Exists(file)) { Blank("This model is not there any more:\n" + file); return; }
            if (busy())
            {
                if (known) Prompt.Ask(this, "Files are being converted.", "Revit has to read this model first, and two Revits at once would slow both down. Try again when the conversion is finished.", "Close");
                else Blank("Revit has to read this model first. Choose Read again once the conversion is finished.");
                return;
            }
            int year = await Task.Run(() => { try { return Scenes.SavedIn(file); } catch (Exception) { return 0; } });
            if (closed || reading != null || !Same(file, current)) return;
            RevitInstall revit = Scenes.Reader(RevitInstall.Find(), year);
            if (revit == null)
            {
                Blank("This model was saved in Revit " + year + ". Reading it needs Revit " + year + " or later on this computer, with the RevoBIM add-in " + I2rJob.FirstAddin + " or later.");
                return;
            }
            if (!Prompt.Ask(this, known ? "Read this model again?" : "Revit has to read this model first.",
                Path.GetFileName(file) + "\n\nRevit " + revit.Year + " is started in the background, opens a copy and hands the shapes over. That takes a minute or more, by the size of the model. " +
                "After that it opens here at once, until it is saved again. The model itself is not changed.", "Read it", "Cancel"))
            {
                if (!known) Blank("This model has not been read yet. Choose Read again to have Revit read it.");
                return;
            }
            if (closed || busy()) return;
            var row = new BatchRow { Source = file, Scene = Scenes.For(file) };
            reading = new Batch(new List<BatchRow> { row }, revit.Exe, "/nosplash", false, false);
            Batch mine = reading;
            again.IsEnabled = models.IsEnabled = false;
            stop.Visibility = Visibility.Visible;
            mine.Changed = () => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (reading != mine || closed) return;
                if (mine.Running) { Blank((row.State == RowState.Running ? row.Text : mine.Headline) + "\n" + Path.GetFileName(file), row.Progress); return; }
                reading = null;
                again.IsEnabled = models.IsEnabled = true;
                stop.Visibility = Visibility.Collapsed;
                if (row.State == RowState.Done && Show(file)) return;
                Blank(row.State == RowState.Stopped ? "Stopped. Choose Read again to have Revit read this model." : "Revit could not read this model. " + row.Text);
            }));
            Blank("Starting Revit\n" + Path.GetFileName(file), 0);
            mine.Start();
        }

        // ============================================================ to and from the page

        protected override string Source { get { return scene == null ? "" : scene.Path; } }
        protected override string Caption { get { return Path.GetFileName(current); } }
        protected override bool Review { get { return true; } }

        protected override void Begun()
        {
            if (scene == null) Say(say, share);
            else Send(Groups());
        }

        private static string Key(I2rPart part, int way)
        {
            switch (way)
            {
                case 1: return part.Category + (part.Type.Length > 0 || part.Family.Length > 0 ? ": " + (part.Family.Length > 0 && part.Family != part.Category ? part.Family + " - " : "") + part.Type : "");
                case 2: return part.Class.Length > 0 ? part.Class : "(no IFC class)";
                case 3: return part.Level.Length > 0 ? part.Level : "(no level)";
                default: return part.Category;
            }
        }

        internal static List<Dictionary<string, object>> Rows(I2rScene scene, int way)
        {
            var rows = new List<Dictionary<string, object>>();
            foreach (var group in scene.Parts.Select((part, index) => new { part, id = index + 1 }).GroupBy(one => Key(one.part, way)).OrderByDescending(one => one.Count()).ThenBy(one => one.Key, StringComparer.OrdinalIgnoreCase))
            {
                int[] generic = group.Where(one => one.part.Category == "Generic Models").Select(one => one.id).ToArray();
                int kinds = group.Select(one => Key(one.part, 1)).Distinct().Count();
                List<string> categories = group.Select(one => one.part.Category).Distinct().Take(4).ToList();
                rows.Add(new Dictionary<string, object>
                {
                    ["key"] = group.Key, ["title"] = group.Key, ["count"] = group.Count(), ["number"] = rows.Count, ["ids"] = group.Select(one => one.id).ToArray(),
                    ["lost"] = generic.Length, ["lostIds"] = generic, ["choice"] = "", ["choiceName"] = "", ["hint"] = "", ["hintValue"] = "",
                    ["now"] = way == 0 ? kinds + (kinds == 1 ? " type" : " types") : way == 1 ? group.First().part.Category : string.Join(", ", categories.Take(3)) + (categories.Count > 3 ? "..." : ""),
                });
            }
            return rows;
        }

        private object Groups() { return new { type = "groups", file = scene.Path, ways = Ways, way, picks = new string[0][], rows = Rows(scene, way) }; }

        protected override void Hear(string type, Dictionary<string, object> message)
        {
            if (scene == null) return;
            if (type == "way") { way = Math.Max(0, Math.Min(Ways.Length - 1, (int)message["index"])); Send(Groups()); }
            if (type != "facts") return;
            int id = Convert.ToInt32(message["id"]);
            if (id < 1 || id > scene.Parts.Count) return;
            I2rPart part = scene.Parts[id - 1];
            var facts = new List<string[]> { new[] { "Category", part.Category }, new[] { "Family", part.Family }, new[] { "Type", part.Type }, new[] { "Level", part.Level }, new[] { "IFC class", part.Class },
                                             new[] { "IFC GUID", part.Guid }, new[] { "Element id", part.Id } };
            Send(new { type = "facts", id, name = part.Name.Length > 0 ? part.Name : part.Category, facts = facts.Where(one => one[1].Length > 0) });
        }
    }
}
