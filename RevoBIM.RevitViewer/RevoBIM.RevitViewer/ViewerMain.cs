using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.CoordScape;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.RevitViewer
{
    /// <summary>
    /// The app's window. The page (Viewer\viewer.js) does everything there is to do with models on show; this finds the models, has Revit read the
    /// RVTs and Navisworks the NWCs it has not read yet, and works out where each lies beside the first. An IFC the page reads by itself.
    /// </summary>
    internal sealed class ViewerMain : ViewerWindow
    {
        private sealed class Entry
        {
            internal string Key, File;
            /// <summary>Where the model lies. Of an IFC it is known once the page has read it.</summary>
            internal I2rScene Scene;
            /// <summary>The IFC's copy, in the one folder the page may read from, until the page has read it.</summary>
            internal string Copy = "";
            internal bool Touched;
            internal int Way;
            internal double Off;
            /// <summary>A part of the live model (CoordScape): its key in the live file. Null for a model of its own.</summary>
            internal string Part;
            /// <summary>The part's earlier file, still on show until this one is.</summary>
            internal Entry Replaces;
        }

        private static readonly Version FirstSheets = new Version(0, 141, 0);
        private const double Metre = 0.3048, Far = 3000;
        private const string Empty = "Open a Revit, IFC or NWC model, or drop one here.";

        private readonly List<Entry> models = new List<Entry>();
        private readonly TextBlock about = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 860, Margin = new Thickness(0, 0, 10, 0) };
        private readonly ProgressBar bar = new ProgressBar { Width = 180, Height = 10, Maximum = 1, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button stop = new Button { Content = "Stop", ToolTip = "Stop reading", Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed };
        /// <summary>The first model put up since the window was empty: the others are placed by it.</summary>
        private I2rScene frame;
        private string frameFile = "";
        private Batch reading;
        private Process navisworks;
        private readonly SheetPictures sheets = new SheetPictures();
        private bool asking, stopped, closed;
        private string idle = Empty;
        private double share = 1;
        private int made;

        internal ViewerMain() : base("RevoBIM Revit Viewer", "Revit Viewer", true)
        {
            MinWidth = 1120;
            MinHeight = 680;
            stop.SetResourceReference(StyleProperty, "RedGhostButton");
            about.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            foreach (FrameworkElement one in new FrameworkElement[] { about, bar, stop }) Strip.Children.Add(one);
            Strip.Visibility = Visibility.Collapsed;
            stop.Click += (s, e) => { stopped = true; reading?.Stop(); End(navisworks); };
            Closed += (s, e) =>
            {
                closed = stopped = true;
                // Revit would open the viewer again at the next change.
                if (current != null && current.Auto) AskAuto(false);
                EndLive();
                reading?.StopAndWait();
                End(navisworks);
                foreach (Entry one in models) Forget(one);
            };
            Clear();
        }

        protected override string Models
        {
            get
            {
                string folder = LiveFile.Length > 0 ? Path.GetDirectoryName(LiveFile) : Scenes.Folder;
                Directory.CreateDirectory(folder);
                return folder;
            }
        }
        protected override string Unharmed { get { return "Open fewer models at once. The models themselves are not affected."; } }

        // On a computer with two, Windows would give the page the slower graphics card. And an older card is still faster than none.
        protected override void Attach(Microsoft.Web.WebView2.Core.CoreWebView2 core) { sheets.Attach(core); }

        // ============================================================ which models

        internal void Ask(bool append)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = append ? "Choose the models to append" : "Choose the models to open", Multiselect = true,
                Filter = "Models (*.rvt, *.ifc, *.nwc)|*.rvt;*.ifc;*.nwc|Revit models (*.rvt)|*.rvt|IFC files (*.ifc)|*.ifc|Navisworks cache files (*.nwc)|*.nwc",
            };
            if (dialog.ShowDialog(this) == true) Open(dialog.FileNames, append);
        }

        private static bool Same(string one, string other) { return string.Equals(one, other, StringComparison.OrdinalIgnoreCase); }
        private static bool Is(string file, string kind) { return Same(Path.GetExtension(file), kind); }

        /// <summary>Shows those that can be shown at once, and has the others read. way: how they are lined up, or -1 to ask when there is anything to line up.</summary>
        internal void Open(IEnumerable<string> files, bool append, int way = -1)
        {
            List<string> given = files.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            List<string> all = given.Where(file => Is(file, ".rvt") || Is(file, ".ifc") || Is(file, ".nwc")).ToList();
            if (append) all.RemoveAll(file => models.Any(one => Same(one.File, file)));
            string other = string.Join(", ", given.Where(file => !Is(file, ".rvt") && !Is(file, ".ifc") && !Is(file, ".nwc")).Select(Path.GetFileName));
            if (all.Count == 0)
            {
                if (other.Length > 0) Status(other + " cannot be shown. The viewer opens RVT, IFC and NWC files.");
                return;
            }
            bool beside = append && models.Count > 0;
            if (way < 0)
            {
                way = InsertionPoint.Automatic;
                if (beside || all.Count > 1)
                {
                    way = InsertionPoint.Ask(this, beside ? all : all.Skip(1).ToList(), beside ? frameFile : all[0]);
                    if (way < 0) return;
                }
            }
            if (!append) foreach (Entry one in models.ToList()) Remove(one);
            var unread = new List<string>();
            foreach (string file in all) if (!Show(file, way)) unread.Add(file);
            About();
            if (unread.Count > 0) Read(unread, false, way);
        }

        private void Remove(Entry one)
        {
            if (one.Replaces != null) Remove(one.Replaces);
            one.Replaces = null;
            models.Remove(one);
            Forget(one);
            if (models.Count == 0) frame = null;
            Send(new { type = "remove", key = one.Key });
            About();
        }

        /// <summary>False when the model has to be read first.</summary>
        private bool Show(string file, int way)
        {
            bool ifc = Is(file, ".ifc"), touched = false;
            I2rScene scene = ifc ? null : Scenes.Find(file, false, out touched);
            if (!ifc && scene == null) return false;
            Entry one = models.FirstOrDefault(entry => Same(entry.File, file));
            if (one == null) models.Add(one = new Entry { Key = "m" + ++made, File = file, Way = way });
            one.Scene = scene;
            one.Touched = touched;
            // Read again and alone: nothing is left of what it was placed by.
            if (models.Count == 1) frame = null;
            if (ifc) Bring(one);
            else Put(one);
            return true;
        }

        /// <summary>Copies an IFC to where the page may read it. The model itself is only ever read.</summary>
        private async void Bring(Entry one)
        {
            string copy = Path.Combine(Models, "viewer_" + Process.GetCurrentProcess().Id + "_" + one.Key + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".ifc"), trouble = "";
            if (models.Count == 1) Status("Opening " + Path.GetFileName(one.File), 0);
            await Task.Run(() =>
            {
                try
                {
                    using (var from = new FileStream(one.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan))
                    using (FileStream to = File.Create(copy)) from.CopyTo(to, 1 << 20);
                }
                catch (Exception error) { trouble = error.Message; }
            });
            if (trouble.Length > 0 || closed || !models.Contains(one))
            {
                Delete(copy);
                if (closed || !models.Remove(one)) return;
                Send(new { type = "remove", key = one.Key });
                if (models.Count == 0) frame = null;
                Status(Path.GetFileName(one.File) + " could not be opened. " + trouble);
                return;
            }
            Forget(one);
            one.Copy = copy;
            Put(one);
            About();
        }

        private static void Delete(string file)
        {
            try { File.Delete(file); }
            catch (IOException) { /* the page still has it: Clear takes it another time */ }
            catch (UnauthorizedAccessException) { }
        }

        private static void Forget(Entry one)
        {
            if (one.Copy.Length > 0) Delete(one.Copy);
            one.Copy = "";
        }

        /// <summary>Copies left by a viewer that did not end as it should.</summary>
        private void Clear()
        {
            try { foreach (string copy in Directory.GetFiles(Models, "viewer_*.ifc")) if (File.GetLastWriteTimeUtc(copy) < DateTime.UtcNow.AddHours(-6)) Delete(copy); }
            catch (IOException error) { Trace.WriteLine(error); }
        }

        private void Ground() { if (frame != null) Send(new { type = "ground", height = frame.Origin[2] * Metre }); }

        /// <summary>By IFC class in capitals: its name as it is spelt, and the Revit category it becomes when converted.</summary>
        private static readonly Dictionary<string, string[]> Kinds = I2rMap.Classes.Select(one => one.Class).Concat(new[] { "IfcElementAssembly", "IfcSite", "IfcGeographicElement", "IfcCivilElement", "IfcAnnotation", "IfcVirtualElement", "IfcDistributionPort" })
            .Distinct().ToDictionary(name => name.ToUpperInvariant(), name => new[] { name, NavisReader.Category(name) });

        private void Put(Entry one)
        {
            string name = Path.GetFileNameWithoutExtension(one.File);
            if (Is(one.File, ".ifc"))
            {
                if (one.Copy.Length > 0) Send(new { type = "load", key = one.Key, name, url = Address(one.Copy), kinds = Kinds, about = one.File });
                return;
            }
            if (one.Part != null)
            {
                // A part of the live model: listed as one model with the others, and put up where the camera is.
                Send(new
                {
                    type = "load", key = one.Key, name = LiveName, url = Address(one.Scene.Path), list = Address(I2rScene.ListOf(one.Scene.Path)), group = "live", stay = true, bytes = Bytes(one.Scene.Path),
                    skins = File.Exists(I2rScene.MaterialsOf(one.Scene.Path)) ? Address(I2rScene.FilesOf(one.Scene.Path)) + "/materials.txt" : "",
                    lights = File.Exists(I2rScene.LightsOf(one.Scene.Path)) ? Address(I2rScene.FilesOf(one.Scene.Path)) + "/lights.txt" : "",
                    about = "Live from Revit " + current.Revit + " by CoordScape: the 3D view " + current.View + " of " + current.Model + "\nUpdate " + current.Update + " at " + current.Time.ToString("HH:mm:ss") + ": " + current.Said,
                });
                return;
            }
            Send(new
            {
                type = "load", key = one.Key, name, url = Address(one.Scene.Path), list = Address(I2rScene.ListOf(one.Scene.Path)), drawings = Drawings(one), bytes = Bytes(one.Scene.Path),
                skins = File.Exists(I2rScene.MaterialsOf(one.Scene.Path)) ? Address(I2rScene.FilesOf(one.Scene.Path)) + "/materials.txt" : "",
                    lights = File.Exists(I2rScene.LightsOf(one.Scene.Path)) ? Address(I2rScene.FilesOf(one.Scene.Path)) + "/lights.txt" : "",
                about = one.File + "\nRead by " + (one.Scene.Revit.StartsWith("Navisworks") ? "" : "Revit ") + one.Scene.Revit + (one.Scene.Shapeless > 0 ? ". " + one.Scene.Shapeless.ToString("N0") + " elements have nothing to draw" : "") +
                        (one.Touched ? "\nIts date has changed since. Read again if you saved it." : ""),
            });
        }

        /// <summary>The sheets read of a Revit model, for the page. Only those have any.</summary>
        private static object Drawings(Entry one)
        {
            if (!Is(one.File, ".rvt") || one.Scene == null) return null;
            I2rSheets found = I2rSheets.Read(one.Scene.Path) ?? new I2rSheets { All = -1 };
            return new
            {
                read = found.All >= 0, all = Math.Max(0, found.All), published = found.Published, finished = found.Finished, links = found.LinksMissing, url = SheetPictures.Address(one.Scene.Path),
                sheets = found.Sheets.Select(sheet => new { file = sheet.File, number = sheet.Number, name = sheet.Name, revision = sheet.Revision, trouble = sheet.Trouble }).ToArray(),
            };
        }

        // ============================================================ where they go

        /// <summary>The page has read a model and waits to be told where it goes.</summary>
        private void Measured(Entry one, Dictionary<string, object> message)
        {
            double[] Numbers(string name) { return ((IEnumerable)message[name]).Cast<object>().Select(Convert.ToDouble).ToArray(); }
            if (one.Scene == null) one.Scene = new I2rScene { Origin = Numbers("origin"), Shared = Numbers("shared") };
            Forget(one);
            if (frame == null) { frame = one.Scene; frameFile = one.File; frameLive = one.Part != null; Ground(); }
            Send(new { type = "at", key = one.Key, at = At(one), how = How(one) });
            // The first part of the live model is up: the camera can be placed by it now.
            if (one.Part != null && !told) Aim();
            About();
        }

        private double[] At(Entry one)
        {
            double[] at = Place(frame, one.Scene, one.Way);
            one.Off = Math.Sqrt(at[0] * at[0] + at[1] * at[1] + at[2] * at[2]);
            return at;
        }

        /// <summary>The first model has no insertion point: it is what the others are put beside.</summary>
        private string How(Entry one) { return Same(one.File, frameFile) || one.Part != null && frameLive ? "" : InsertionPoint.Name(one.Way); }

        private void Move(Entry one)
        {
            int way = InsertionPoint.Ask(this, new[] { one.File }, frameFile, one.Way);
            if (way < 0 || one.Scene == null || !models.Contains(one)) return;
            one.Way = way;
            Send(new { type = "places", places = new[] { new { key = one.Key, at = At(one), how = How(one) } } });
            About();
        }

        /// <summary>
        /// Where a model goes beside the first one, whose corner of the world the page uses: x, y (up) and z in metres, and the turn seen from above.
        /// Way 1 is by shared coordinates, 2 by the internal origins, and 0 by shared coordinates unless they put it kilometres further off.
        /// </summary>
        internal static double[] Place(I2rScene first, I2rScene other, int way)
        {
            if (first == other) return new double[4];
            double[] a = first.Shared, b = other.Shared, o = other.Origin, f = first.Origin;
            var inner = new[] { (o[0] - f[0]) * Metre, (o[2] - f[2]) * Metre, (f[1] - o[1]) * Metre, 0 };
            if (way == InsertionPoint.Origin) return inner;
            // Into shared coordinates by the one, and out of them by the other.
            double east = b[0] + b[3] * o[0] - b[4] * o[1] - a[0], north = b[1] + b[4] * o[0] + b[3] * o[1] - a[1], height = b[2] + o[2] - a[2];
            double x = a[3] * east + a[4] * north, y = a[3] * north - a[4] * east;
            var shared = new[] { (x - f[0]) * Metre, (height - f[2]) * Metre, (f[1] - y) * Metre, Math.Atan2(b[4], b[3]) - Math.Atan2(a[4], a[3]) };
            double Off(double[] at) { return Math.Sqrt(at[0] * at[0] + at[1] * at[1] + at[2] * at[2]); }
            return way == InsertionPoint.Automatic && Off(shared) > Far && Off(inner) < Off(shared) ? inner : shared;
        }

        // ============================================================ having Revit and Navisworks read some

        private void Status(string text, double part = 1)
        {
            about.Text = text;
            about.ToolTip = text.Length > 0 ? text : null;
            bar.Value = part;
            idle = text.Length == 0 ? Empty : text;
            share = part;
            Send(new { type = "idle", text = idle, share });
            Line();
        }

        /// <summary>The line over the model, when nothing is under way.</summary>
        private void About()
        {
            if (reading != null || navisworks != null || asking) return;
            string touched = string.Join(", ", models.Where(one => one.Touched).Select(one => Path.GetFileName(one.File)));
            Entry far = models.FirstOrDefault(one => one.Scene != null && one.Off > Far);
            Status(far != null ? Path.GetFileName(far.File) + " is " + (far.Off / 1000).ToString("N0") + " km from the first model. Try the other insertion point: click " + InsertionPoint.Name(far.Way).Split(' ')[0] + " beside its name." :
                   touched.Length > 0 ? "The date of " + touched + " has changed since it was read. Use its read again button if you saved it." :
                   current != null ? "CoordScape, live from Revit: " + current.View + " of " + current.Model + ". Update " + current.Update + " at " + current.Time.ToString("HH:mm:ss") + ": " + current.Said +
                                     (models.Any(one => one.Replaces != null) ? ". Loading the changed parts..." : "") + (asked ? " Asked Revit for an update: it sends it when it is free." : "") : "");
        }

        /// <summary>The strip is only there when it has something to say.</summary>
        private void Line() { Strip.Visibility = about.Text.Length > 0 || stop.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed; }

        private void Busy(bool on)
        {
            asking = on;
            bar.Visibility = stop.Visibility = on && (reading != null || navisworks != null) ? Visibility.Visible : Visibility.Collapsed;
            Line();
        }

        private static string And(string one, string other) { return one.Length == 0 || other.Length == 0 ? one + other : one + " " + other; }

        /// <summary>NWCs by Navisworks, which takes seconds, and then RVTs by a Revit on copies of them, after asking. Each one is shown as soon as it has been read.</summary>
        private async void Read(List<string> files, bool known, int way)
        {
            if (reading != null || navisworks != null || asking)
            {
                Prompt.Ask(this, "Another model is still being read.", "Add the next one when it has finished.", "Close");
                return;
            }
            asking = true;
            stopped = false;
            string trouble = "";
            try
            {
                List<string> caches = files.Where(file => Is(file, ".nwc")).ToList(), rvts = files.Where(file => Is(file, ".rvt")).ToList();
                if (caches.Count > 0) trouble = await Caches(caches, way);
                Busy(true);
                if (rvts.Count > 0 && !stopped && !closed) trouble = And(trouble, await Rvts(rvts, known, way));
            }
            catch (Exception error) { trouble = And(trouble, error.Message); }
            finally
            {
                Busy(false);
                if (!closed) { if (trouble.Length > 0) Status(trouble); else About(); }
            }
        }

        private async Task<string> Rvts(List<string> files, bool known, int way)
        {
            string trouble = "", names = string.Join("\n", files.Take(8).Select(Path.GetFileName)) + (files.Count > 8 ? "\nand " + (files.Count - 8) + " more" : "");
            if (Batch.AnyRunning())
            {
                Prompt.Ask(this, "Revit is busy converting or reading other files.", "It has to read this first:\n" + names + "\n\nTwo Revits at once would slow both down. Open it again when the other has finished.", "Close");
                return "";
            }
            var years = new Dictionary<string, int>();
            await Task.Run(() => { foreach (string file in files) { try { years[file] = Scenes.SavedIn(file); } catch (Exception) { years[file] = 0; } } });
            if (closed) return "";
            List<RevitInstall> revits = RevitInstall.Find();
            var groups = files.GroupBy(file => Scenes.Reader(revits, years[file])).ToList();
            foreach (var none in groups.Where(group => group.Key == null))
                trouble = string.Join(", ", none.Select(Path.GetFileName)) + " cannot be read: that needs Revit " + none.Max(file => years[file]) + " or later on this computer, with the RevoBIM add-in " + I2rJob.FirstAddin + " or later.";
            groups.RemoveAll(group => group.Key == null);
            if (groups.Count == 0) return trouble;
            bool go = false, drawings = false;
            Window ask = Prompt.Make(known ? "Read this model again?" : files.Count == 1 ? "Revit has to read this model first." : "Revit has to read these models first.",
                names + "\n\nRevit " + string.Join(" and ", groups.Select(group => group.Key.Year).OrderBy(year => year)) + " is started in the background, opens " + (files.Count == 1 ? "a copy and hands its" : "copies and hands their") +
                " shapes over. That takes a minute or more for each, by its size. After that " + (files.Count == 1 ? "it opens" : "they open") + " here at once, until saved again. The models themselves are not changed.\n\n" +
                "The 2D sheets can be read with it: those in the model's Publish Settings, or all sheets if none are set there. That takes some seconds more for each sheet. If you stop during the sheets, the 3D model and the sheets read so far are kept." +
                (trouble.Length > 0 ? "\n\n" + trouble : ""), "3D and 2D sheets", "Cancel", () => go = drawings = true, "3D only", () => go = true);
            ask.Owner = this;
            ask.ShowDialog();
            if (!go) return trouble;
            await Task.Run(() => Scenes.Tidy());
            foreach (var group in groups)
            {
                if (stopped || closed) break;
                List<BatchRow> rows = group.Select(file => new BatchRow { Source = file, Scene = Scenes.For(file), Sheets = drawings }).ToList();
                await Run(rows, group.Key.Exe, "/nosplash", way);
                if (drawings && !closed && rows.Any(row => row.State == RowState.Done && I2rSheets.Read(row.Scene) == null))
                    trouble = And(trouble, "The sheets could not be read. Revit " + group.Key.Year + " needs the RevoBIM add-in " + FirstSheets + " or later for that.");
                foreach (BatchRow row in rows.Where(row => row.State == RowState.Failed)) trouble = And(trouble, Path.GetFileName(row.Source) + " could not be read: " + row.Text);
            }
            return trouble;
        }

        internal async Task Run(List<BatchRow> rows, string exe, string arguments, int way = InsertionPoint.Automatic)
        {
            var over = new TaskCompletionSource<bool>();
            var up = new HashSet<BatchRow>();
            Batch mine = reading = new Batch(rows, exe, arguments, false, false);
            Busy(true);
            mine.Changed = () => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (closed) { over.TrySetResult(false); return; }
                foreach (BatchRow row in rows.Where(row => row.State == RowState.Done && up.Add(row)))
                    if (!Show(row.Source, way)) { row.State = RowState.Failed; row.Text = "its file changed while it was read"; }
                if (!mine.Running) { over.TrySetResult(true); return; }
                BatchRow now = rows.FirstOrDefault(row => row.State == RowState.Running);
                Status(now == null || now.Text.Length == 0 ? mine.Headline : Path.GetFileName(now.Source) + ": " + char.ToLowerInvariant(now.Text[0]) + now.Text.Substring(1), (rows.Count(row => row.State == RowState.Done || row.State == RowState.Failed) + (now == null ? 0 : now.Progress)) / rows.Count);
            }));
            Status("Starting Revit", 0);
            DateTime begun = DateTime.UtcNow;
            mine.Start();
            await over.Task;
            // Stopped, or Revit went down, after the shapes: those are whole, and so are the sheets read so far.
            if (!closed) foreach (BatchRow row in rows.Where(row => (row.State == RowState.Stopped || row.State == RowState.Failed) && File.GetLastWriteTimeUtc(I2rScene.ListOf(row.Scene)) >= begun)) if (Show(row.Source, way) && row.State == RowState.Failed) row.Text = "only a part of its sheets. " + row.Text;
            reading = null;
        }

        private async Task<string> Caches(List<string> files, int way)
        {
            string home = NavisReader.Home(), trouble = "";
            if (home.Length == 0)
            {
                Prompt.Ask(this, "NWC files need Navisworks.", "Only Navisworks can read an NWC, and it was not found on this computer. It has to be Navisworks Manage or Simulate: the free Navisworks Freedom cannot do it.\n\n" +
                    "The RVT or IFC the NWC was made from can be opened instead.", "Close");
                return "";
            }
            await Task.Run(() => Scenes.Tidy());
            for (int index = 0; index < files.Count && !stopped && !closed; index++)
            {
                string file = files[index], scene = Scenes.For(file), name = Path.GetFileName(file), said = "";
                var start = new ProcessStartInfo(typeof(ViewerMain).Assembly.Location, "--navisworks \"" + home + "\" \"" + file + "\" \"" + scene + "\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
                using (Process process = navisworks = Process.Start(start))
                {
                    Busy(true);
                    void Tell(double part) { if (!closed) Status("Navisworks " + NavisReader.Year(home) + " is reading " + name, (index + part) / files.Count); }
                    Tell(0);
                    for (string line = await process.StandardOutput.ReadLineAsync(); line != null; line = await process.StandardOutput.ReadLineAsync())
                    {
                        if (line.StartsWith("trouble ")) said = line.Substring(8);
                        else if (line.StartsWith("share ") && double.TryParse(line.Substring(6), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double part)) Tell(part);
                    }
                    await Task.Run(() => process.WaitForExit());
                    navisworks = null;
                    if (process.ExitCode != 0)
                    {
                        Delete(scene + ".new");
                        if (!stopped) trouble = And(trouble, name + " could not be read: " + (said.Length > 0 ? said : "Navisworks stopped (" + process.ExitCode + ")") + ".");
                        continue;
                    }
                }
                if (!closed && !Show(file, way)) trouble = And(trouble, name + " could not be read: its file changed while it was read.");
            }
            return trouble;
        }

        private static void End(Process process)
        {
            try { process?.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        // ============================================================ live from Revit (CoordScape)

        /// <summary>CoordScape's live file (CsLive.cs), set before the window opens, or "".</summary>
        internal string LiveFile = "";
        private CsLive current;
        private FileSystemWatcher watcher;
        private System.Windows.Threading.DispatcherTimer poll;
        private DateTime seen;
        /// <summary>Revit's camera, until the live model is up to be placed by.</summary>
        private double[] aim;
        private bool asked, frameLive;
        /// <summary>The page has been told this update's camera, Auto Sync and section box.</summary>
        private bool told;

        private string LiveName { get { return current == null ? "Revit" : current.Model + " - " + current.View; } }

        /// <summary>Shows the live file now and each time Revit writes it again.</summary>
        internal void Live()
        {
            if (LiveFile.Length == 0) return;
            watcher = new FileSystemWatcher(Path.GetDirectoryName(LiveFile), Path.GetFileName(LiveFile)) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
            FileSystemEventHandler changed = (s, e) => Dispatcher.BeginInvoke(new Action(Apply));
            watcher.Created += changed;
            watcher.Changed += changed;
            watcher.Renamed += (s, e) => Dispatcher.BeginInvoke(new Action(Apply));
            watcher.EnableRaisingEvents = true;
            // A watcher can miss a change: a look every second as well.
            poll = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            poll.Tick += (s, e) => { Apply(); Answered(); };
            poll.Start();
            Apply();
        }

        private void Apply()
        {
            if (closed || LiveFile.Length == 0 || !File.Exists(LiveFile)) return;
            DateTime stamp = File.GetLastWriteTimeUtc(LiveFile);
            if (stamp == seen) return;
            CsLive now = CsLive.Read(LiveFile);
            if (now == null) return; // being written: the next look has it
            seen = stamp;
            if (current != null && now.Update == current.Update) return;
            current = now;
            asked = false;
            Send(new { type = "liveOn" });
            string folder = Path.GetDirectoryName(LiveFile);
            var wanted = new HashSet<string>(now.Parts.Select(part => part.Key));
            // Parts gone from the view.
            foreach (Entry gone in models.Where(one => one.Part != null && !wanted.Contains(one.Part)).ToList()) Remove(gone);
            int fresh = 0;
            foreach (CsPart part in now.Parts)
            {
                // The newest entry of the part: an older one may still be on show while it loads.
                Entry was = models.LastOrDefault(one => one.Part == part.Key);
                string path = Path.Combine(folder, part.File);
                if (was != null && Same(was.File, path)) continue;
                I2rScene scene = I2rScene.Read(path, false);
                if (scene == null) continue; // gone already: a later update has it
                var one = new Entry { Key = "m" + ++made, File = path, Part = part.Key, Scene = scene, Way = InsertionPoint.Automatic };
                // One still loading is not on show: it can go at once. One on show stays until the new one is.
                if (was != null && was.Replaces != null) { Entry older = was.Replaces; was.Replaces = null; one.Replaces = older; Remove(was); }
                else one.Replaces = was;
                models.Add(one);
                Put(one);
                fresh++;
            }
            Extras();
            aim = now.Camera;
            told = false;
            if (frame != null && models.Any(one => one.Part != null && one.Replaces == null)) Aim();
            Trace.WriteLine("live update " + now.Update + ": " + fresh + " parts to load of " + now.Parts.Count);
            About();
        }

        /// <summary>The DWG linework and point clouds of the live view (CoordScape 1.12): the page reads those whose file is new.</summary>
        private void Extras()
        {
            if (current == null || LiveFile.Length == 0) return;
            string folder = Path.GetDirectoryName(LiveFile);
            Send(new
            {
                type = "extras",
                list = current.Extras.Where(one => File.Exists(Path.Combine(folder, one.File)))
                    .Select(one => new { kind = one.Kind, key = one.Key, name = one.Name, count = one.Count, url = Address(Path.Combine(folder, one.File)) }).ToArray(),
            });
        }

        /// <summary>The page's Points list: Revit is asked for the point clouds with so many million points.</summary>
        private void AskCloud(double millions)
        {
            try { File.WriteAllText(CsLive.CloudOf(LiveFile), millions.ToString("R", System.Globalization.CultureInfo.InvariantCulture)); }
            catch (IOException error) { Status("Revit could not be asked: " + error.Message); return; }
            asked = true;
            About();
        }

        /// <summary>
        /// Revit's feet, Z up, into the page's metres, Y up, turned and moved as the live model is: a point, or with point false a direction.
        /// Null until the live model is up.
        /// </summary>
        private Func<double[], int, bool, double[]> Turner()
        {
            Entry live = models.FirstOrDefault(one => one.Part != null && one.Scene != null);
            if (live == null || frame == null) return null;
            double[] at = Place(frame, live.Scene, live.Way), o = live.Scene.Origin;
            double cos = Math.Cos(at[3]), sin = Math.Sin(at[3]);
            return (v, i, point) =>
            {
                double x = v[i], y = v[i + 1], z = v[i + 2];
                double px = point ? (x - o[0]) * Metre : x, py = point ? (z - o[2]) * Metre : z, pz = point ? (o[1] - y) * Metre : -y;
                double tx = px * cos + pz * sin, tz = -px * sin + pz * cos;
                return point ? new[] { tx + at[0], py + at[1], tz + at[2] } : new[] { tx, py, tz };
            };
        }

        /// <summary>Tells the page where Revit looks from, Auto Sync and the section box, in the page's metres beside the first model.</summary>
        private void Aim()
        {
            var turn = Turner();
            if (turn == null || current == null) return;
            double[] c = aim, b = current.Box;
            aim = null;
            told = true;
            if (c != null) Send(new { type = "camera", eye = turn(c, 0, true), ahead = turn(c, 3, false), up = turn(c, 6, false), parallel = c[9] < 0.5, half = c[10] * Metre });
            // The box: its corner of Revit's origin and its three axes on the page, and how far it goes along each, metres.
            object box = b == null ? null : new
            {
                o = turn(b, 0, true), axes = new[] { turn(b, 3, false), turn(b, 6, false), turn(b, 9, false) },
                low = new[] { b[12] * Metre, b[13] * Metre, b[14] * Metre }, high = new[] { b[15] * Metre, b[16] * Metre, b[17] * Metre },
            };
            // Revit's X, Y and Z on the page: the edit arrows go along them.
            double[] x = { 1, 0, 0 }, y = { 0, 1, 0 }, z = { 0, 0, 1 };
            // And where Revit's origin is on the page: with the axes, any point Revit gives in feet can be put on the page.
            Send(new { type = "live", auto = current.Auto, box, update = current.Update, axes = new[] { turn(x, 0, false), turn(y, 0, false), turn(z, 0, false) }, zero = turn(new double[3], 0, true) });
        }

        /// <summary>The page's metres back into Revit's feet: a point on the page as Revit has it. Null until the live model is up.</summary>
        private double[] Unturn(double[] p)
        {
            Entry live = models.FirstOrDefault(one => one.Part != null && one.Scene != null);
            if (live == null || frame == null || p == null || p.Length < 3) return null;
            double[] at = Place(frame, live.Scene, live.Way), o = live.Scene.Origin;
            double cos = Math.Cos(at[3]), sin = Math.Sin(at[3]), tx = p[0] - at[0], ty = p[1] - at[1], tz = p[2] - at[2];
            double px = tx * cos - tz * sin, pz = tx * sin + tz * cos;
            return new[] { px / Metre + o[0], o[1] - pz / Metre, ty / Metre + o[2] };
        }

        // ============================================================ changes asked of Revit (CoordScape)

        private FileSystemWatcher answers;

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);

        /// <summary>How big a scene file is, for the page to know which it may read ahead whole.</summary>
        private static double Bytes(string path) { try { return new FileInfo(path).Length; } catch (Exception) { return 0; } }

        /// <summary>
        /// The page asks Revit to change the model: verb, Revit element ids, numbers in the page's terms (metres along Revit's axes, radians,
        /// points on the page, a gap in mm), a family file. Written for Revit as CsAsk, in feet and Revit's coordinates.
        /// </summary>
        private void AskEdit(Dictionary<string, object> message)
        {
            try
            {
                double[] Numbers(string name) { return message.TryGetValue(name, out object v) && v is IEnumerable list ? list.Cast<object>().Select(Convert.ToDouble).ToArray() : new double[0]; }
                string verb = Convert.ToString(message["verb"]);
                var ask = new CsAsk
                {
                    Verb = verb, Number = Convert.ToInt32(message["number"]),
                    Ids = message["ids"] is IEnumerable ids ? ids.Cast<object>().Select(one => long.Parse(Convert.ToString(one), System.Globalization.CultureInfo.InvariantCulture)).ToList() : new List<long>(),
                    Text = message.TryGetValue("text", out object text) ? Convert.ToString(text) : "",
                    About = message.TryGetValue("about", out object about) ? Convert.ToString(about) : "",
                };
                double[] n = Numbers("numbers"), point = Unturn(Numbers("point"));
                switch (verb)
                {
                    case "move": case "copy": ask.Numbers = n.Take(3).Select(v => v / Metre).ToArray(); break;
                    case "rotate": ask.Numbers = n.Take(3).ToArray(); break;
                    case "place":
                    {
                        // Where it goes, and the face's normal (or the run's way) as a second point: both in Revit's terms. Then the turn, and the
                        // elevation it is locked at above the level below (feet; -1e9: not locked, CoordScape 1.9).
                        double[] towards = Unturn(Numbers("point2"));
                        if (point == null) throw new InvalidOperationException("the point clicked could not be found in Revit's terms");
                        ask.Numbers = point.Concat(towards ?? point).Concat(new[] { n.Length > 0 ? n[0] : 0, n.Length > 1 ? n[1] : -1e9 }).ToArray();
                        break;
                    }
                    case "split":
                        if (point == null) throw new InvalidOperationException("the point clicked could not be found in Revit's terms");
                        ask.Numbers = point.Concat(new[] { (n.Length > 0 ? n[0] : 0) / 304.8 }).ToArray();
                        break;
                    case "spheres":
                    {
                        // Clash spheres (CoordScape 1.10): whether the family may be loaded, then each clash's point on the page, each into Revit's terms.
                        var all = new List<double> { n.Length > 0 ? n[0] : 0 };
                        for (int k = 1; k + 2 < n.Length; k += 3)
                        {
                            double[] p = Unturn(new[] { n[k], n[k + 1], n[k + 2] });
                            if (p == null) throw new InvalidOperationException("the clashes could not be found in Revit's terms");
                            all.AddRange(p);
                        }
                        ask.Numbers = all.ToArray();
                        break;
                    }
                    case "issue":
                        if (point == null) throw new InvalidOperationException("the middle of the elements could not be found in Revit's terms");
                        ask.Numbers = point.Concat(new[] { n.Length > 0 ? n[0] : 0 }).ToArray();
                        break;
                    case "run":
                        // A RevoBIM tool that wants clicks in Revit: Revit may come to the front, over this window.
                        ask.Numbers = n.Take(1).ToArray();
                        if (n.Length > 0 && n[0] > 0.5) { AllowSetForegroundWindow(-1); Topmost = false; }
                        break;
                    case "undo": case "redo":
                        // Revit's Undo and Redo are pressed in Revit (CoordScape 1.10.2): it comes to the front for a moment, and this window comes back
                        // when Revit is idle again.
                        AllowSetForegroundWindow(-1); Topmost = false;
                        break;
                    case "show":
                        // Show in 3D view: Revit comes to the front, and this window no longer keeps itself over it.
                        AllowSetForegroundWindow(-1); Topmost = false;
                        break;
                }
                if (answers == null)
                {
                    answers = new FileSystemWatcher(Path.GetDirectoryName(LiveFile), Path.GetFileName(CsLive.DoneOf(LiveFile))) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName };
                    FileSystemEventHandler heard = (s, e) => Dispatcher.BeginInvoke(new Action(Answered));
                    answers.Created += heard;
                    answers.Changed += heard;
                    answers.Renamed += (s, e) => Dispatcher.BeginInvoke(new Action(Answered));
                    answers.EnableRaisingEvents = true;
                }
                Post(ask);
                Trace.WriteLine("asked Revit: " + verb + " " + ask.Number + " " + string.Join(",", ask.Ids) + " | " + string.Join(" ", ask.Numbers.Select(v => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture))));
            }
            catch (Exception error)
            {
                Send(new { type = "answer", verb = message.TryGetValue("verb", out object v) ? v : "", number = message.TryGetValue("number", out object k) ? k : 0, ok = false, can = "", text = "Revit could not be asked: " + error.Message });
            }
        }

        // An ask waits while the last is still there for Revit to take, so a quick run of them (the family pictures, a selection while they
        // come) never has one written over another; it goes as soon as Revit has taken the last, or has answered it.
        private readonly Queue<CsAsk> asksWaiting = new Queue<CsAsk>();
        private System.Windows.Threading.DispatcherTimer askTimer;

        private void Post(CsAsk ask)
        {
            asksWaiting.Enqueue(ask);
            NextAsk();
            if (askTimer == null)
            {
                askTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                askTimer.Tick += (s, e) => NextAsk();
                askTimer.Start();
            }
        }

        private void NextAsk()
        {
            if (asksWaiting.Count == 0 || closed || LiveFile.Length == 0) return;
            string file = CsLive.DoOf(LiveFile);
            if (File.Exists(file)) return;
            asksWaiting.Dequeue().Write(file);
        }

        /// <summary>Revit's answer to the last ask, for the page.</summary>
        private void Answered()
        {
            if (closed || LiveFile.Length == 0) return;
            string file = CsLive.DoneOf(LiveFile);
            if (!File.Exists(file)) return;
            CsAnswer answer = CsAnswer.Read(file);
            if (answer == null) return;
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            // A tool started from here is done in Revit (which let this window to the front): back to the front, over Revit.
            if (answer.Verb == "ran")
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                bool was = Topmost;
                Topmost = true; Activate(); Topmost = was;
            }
            Send(new { type = "answer", verb = answer.Verb, number = answer.Number, ok = answer.Ok, can = answer.Can, text = answer.Text, lines = answer.Lines });
            NextAsk();
        }

        /// <summary>The page's Browse button for the coordination issue family.</summary>
        private void BrowseFamily(string now)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "The coordination issue family", Filter = "Revit families (*.rfa)|*.rfa", CheckFileExists = true };
            try { if (now.Length > 0 && Directory.Exists(Path.GetDirectoryName(now))) dialog.InitialDirectory = Path.GetDirectoryName(now); } catch (ArgumentException) { }
            if (dialog.ShowDialog(this) == true) Send(new { type = "family", path = dialog.FileName });
        }

        /// <summary>
        /// The Debug button: one file with what the viewer and Revit know of the live session (versions, the live file, the page's state and its
        /// last messages, the end of Revit's CoordScape log), opened in Notepad. Kept in %AppData%\RevoBIM\logs.
        /// </summary>
        private void DebugReport(Dictionary<string, object> message)
        {
            try
            {
                var text = new System.Text.StringBuilder();
                System.Reflection.Assembly me = System.Reflection.Assembly.GetExecutingAssembly();
                text.AppendLine("RevoBIM Revit Viewer debug report, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                text.AppendLine("viewer " + FileVersionInfo.GetVersionInfo(me.Location).ProductVersion + " | " + me.Location + " | written " + File.GetLastWriteTime(me.Location).ToString("yyyy-MM-dd HH:mm:ss"));
                text.AppendLine("Windows " + Environment.OSVersion.Version + ", " + (Environment.Is64BitProcess ? "64" : "32") + " bit");
                text.AppendLine().AppendLine("== live file: " + (LiveFile.Length > 0 ? LiveFile : "none (not a CoordScape window)"));
                if (LiveFile.Length > 0 && File.Exists(LiveFile)) { try { text.AppendLine(string.Join(Environment.NewLine, CsLive.ReadLines(LiveFile))); } catch (IOException error) { text.AppendLine("not read: " + error.Message); } }
                if (LiveFile.Length > 0)
                    foreach (string side in new[] { CsLive.AskOf(LiveFile), CsLive.AutoOf(LiveFile), CsLive.BoxOf(LiveFile), CsLive.DoOf(LiveFile), CsLive.DoneOf(LiveFile) })
                        text.AppendLine(Path.GetFileName(side) + ": " + (File.Exists(side) ? "waiting since " + File.GetLastWriteTime(side).ToString("HH:mm:ss") + " (Revit has not taken it: is Revit busy, or closed?)" : "none"));
                text.AppendLine().AppendLine("== models on show");
                foreach (Entry one in models) text.AppendLine(one.Key + " " + (one.Part ?? "file") + " " + Path.GetFileName(one.File) + (one.Replaces != null ? " (replacing " + one.Replaces.Key + ")" : ""));
                text.AppendLine().AppendLine("== the page");
                foreach (var pair in message.Where(pair => pair.Key != "type")) text.AppendLine(pair.Key + ": " + (pair.Value is IEnumerable list && !(pair.Value is string) ? string.Join(Environment.NewLine + "  ", list.Cast<object>()) : Convert.ToString(pair.Value)));
                string revitLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "logs", "coordscape.txt");
                text.AppendLine().AppendLine("== Revit's CoordScape log, the end: " + revitLog);
                if (File.Exists(revitLog)) { try { text.AppendLine(string.Join(Environment.NewLine, CsLive.ReadLines(revitLog).Take(1).Concat(CsLive.ReadLines(revitLog).Reverse().Take(400).Reverse()))); } catch (IOException error) { text.AppendLine("not read: " + error.Message); } }
                else text.AppendLine("not there: Revit has not run CoordScape on this computer");
                string report = Path.Combine(Path.GetDirectoryName(revitLog), "coordscape_viewer_debug.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(report));
                File.WriteAllText(report, text.ToString());
                Process.Start(new ProcessStartInfo(report) { UseShellExecute = true });
                // Its folder too, with the file picked, so it can be dragged into a message; and its path on the clipboard.
                try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + report + "\"") { UseShellExecute = true }); } catch (Exception) { }
                try { Clipboard.SetText(report); } catch (Exception) { }
                Status("Debug report written: " + report);
            }
            catch (Exception error) { Status("The debug report could not be written: " + error.Message); }
        }

        /// <summary>The page's Auto Sync button: Revit is asked, and the live file it writes says whether it is on.</summary>
        private void AskAuto(bool on)
        {
            try { File.WriteAllText(CsLive.AutoOf(LiveFile), on ? "1" : "0"); }
            catch (Exception error) { Status("Revit could not be asked to " + (on ? "start" : "stop") + " Auto Sync: " + error.Message); }
        }

        /// <summary>The section box's faces pulled in the page: how far each of Min X, Y, Z and Max X, Y, Z went, metres along the box's axes. Revit gets feet.</summary>
        private void AskBox(double[] by)
        {
            try
            {
                File.WriteAllText(CsLive.BoxOf(LiveFile), string.Join("\t", by.Select(one => (one / Metre).ToString("R", System.Globalization.CultureInfo.InvariantCulture))));
                asked = true;
                About();
            }
            catch (Exception error) { Status("The section box could not be sent to Revit: " + error.Message); }
        }

        /// <summary>The viewer's update button: Revit is asked through a file beside the live one, and updates when it is free.</summary>
        private void AskRevit()
        {
            try
            {
                File.WriteAllText(CsLive.AskOf(LiveFile), DateTime.Now.ToString("o"));
                asked = true;
                About();
            }
            catch (Exception error) { Status("Revit could not be asked for an update: " + error.Message); }
        }

        /// <summary>The live model is taken out of the view, and the file no longer followed.</summary>
        private void StopLive()
        {
            EndLive();
            foreach (Entry one in models.Where(entry => entry.Part != null).ToList()) Remove(one);
            if (current != null && current.Auto) AskAuto(false);
            current = null;
            Send(new { type = "liveOff" });
            LiveFile = "";
            About();
        }

        private void EndLive()
        {
            poll?.Stop();
            poll = null;
            watcher?.Dispose();
            watcher = null;
            answers?.Dispose();
            answers = null;
        }

        // ============================================================ to and from the page

        protected override void Begun()
        {
            Send(new { type = "idle", text = idle, share });
            Ground();
            // A page begun again is told the live state again once the live model is up.
            if (current != null) { aim = current.Camera; told = false; Send(new { type = "liveOn" }); }
            foreach (Entry one in models) Put(one);
            Extras();
        }

        protected override void Hear(string type, Dictionary<string, object> message)
        {
            Entry one = message.TryGetValue("key", out object key) ? models.FirstOrDefault(entry => entry.Key == (string)key) : null;
            // Not from within the page's own message: a dialog would hold the page up.
            void Later(Action what) { Dispatcher.BeginInvoke(what); }
            if (type == "debug") { Later(() => DebugReport(message)); return; }
            // Always in front (CoordScape): over Revit and every other window while it is on.
            if (type == "front") { bool on = Equals(message["on"], true); Later(() => Topmost = on); return; }
            if (type == "browseFamily") { Later(() => BrowseFamily(message.TryGetValue("now", out object now) ? Convert.ToString(now) : "")); return; }
            if (LiveFile.Length > 0 && type == "edit") { AskEdit(message); return; }
            if (LiveFile.Length > 0 && type == "auto") { AskAuto(Equals(message["on"], true)); return; }
            if (LiveFile.Length > 0 && type == "cloudDensity") { AskCloud(Convert.ToDouble(message["millions"])); return; }
            if (LiveFile.Length > 0 && type == "sectionbox" && message["by"] is IEnumerable by) { AskBox(by.Cast<object>().Select(Convert.ToDouble).ToArray()); return; }
            if (one != null && one.Part != null && type != "measured")
            {
                switch (type)
                {
                    case "loaded":
                        // The part's new file is on show: its old one goes.
                        if (one.Replaces != null) { Entry old = one.Replaces; one.Replaces = null; Remove(old); }
                        About();
                        break;
                    case "again": AskRevit(); break;
                    case "remove": Later(StopLive); break;
                    case "failed":
                        // Its old file, if it had one, stays on show.
                        models.Remove(one);
                        one.Replaces = null;
                        Status("A part of the live view could not be shown. " + message["text"]);
                        break;
                }
                return;
            }
            switch (type)
            {
                case "open": Later(() => Ask(false)); break;
                case "append": Later(() => Ask(true)); break;
                case "drop": if (message.TryGetValue("files", out object files)) Later(() => Open((string[])files, true)); break;
                case "measured": if (one != null) Measured(one, message); break;
                case "place": if (one != null) Later(() => Move(one)); break;
                case "remove": if (one != null) Remove(one); break;
                case "again": case "sheets":
                    if (one == null) break;
                    if (!File.Exists(one.File)) Later(() => Prompt.Ask(this, "This model is not there any more.", one.File, "Close"));
                    else if (Is(one.File, ".ifc")) Show(one.File, one.Way);
                    else Later(() => Read(new List<string> { one.File }, true, one.Way));
                    break;
                case "failed":
                    if (one == null) break;
                    models.Remove(one);
                    Forget(one);
                    if (models.Count == 0) frame = null;
                    Status(Path.GetFileName(one.File) + " could not be shown. " + message["text"]);
                    break;
            }
        }
    }
}
