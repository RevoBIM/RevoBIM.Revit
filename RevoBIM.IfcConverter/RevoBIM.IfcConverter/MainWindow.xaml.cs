using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.IfcConverter
{
    /// <summary>A row as the list shows it.</summary>
    internal sealed class RowView : INotifyPropertyChanged
    {
        internal readonly BatchRow Row;
        /// <summary>How many of each class the file holds, for the categories window. Null until it has been counted.</summary>
        internal Dictionary<string, int> Classes;

        internal RowView(BatchRow row)
        {
            Row = row;
            try { if (row.Megabytes <= 0) row.Megabytes = new FileInfo(row.Source).Length / 1048576.0; }
            catch (Exception) { }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public string File { get { return Path.GetFileName(Row.Source); } }
        public string Info
        {
            get
            {
                return Row.Megabytes.ToString("0.0", CultureInfo.CurrentCulture) + " MB" + (Row.Elements > 0 ? ", " + Row.Elements.ToString("N0") + " elements"
                    : Classes == null && Row.State == RowState.Waiting ? ", counting the elements" : "");
            }
        }
        /// <summary>Its number in the queue, or nothing.</summary>
        public string Place { get; internal set; } = "";
        internal bool Removable = true;
        public Visibility RemoveShown { get { return Removable ? Visibility.Visible : Visibility.Hidden; } }
        public string State { get { return Row.State.ToString(); } }
        public double Progress { get { return Row.Progress; } }
        public string Percent { get { return Row.State == RowState.Waiting ? "" : Math.Floor(Row.Progress * 100).ToString("0") + "%"; } }
        public string Made { get { return Row.State == RowState.Waiting ? "-" : Row.Made.ToString("N0"); } }
        public string ToGo { get { return Row.Elements > 0 ? Math.Max(0, Row.Elements - Row.Made).ToString("N0") : "-"; } }
        public string Time
        {
            get
            {
                switch (Row.State)
                {
                    case RowState.Running: return Row.Left < 0 ? "" : Clock.About(Row.Left);
                    case RowState.Waiting: return Classes == null || Row.Megabytes <= 0 ? "" : Clock.About(new Estimate(Row.Megabytes).Whole(Row.Elements));
                    default: return Row.Took.TotalSeconds < 1 ? "" : "took " + Clock.Exact(Row.Took);
                }
            }
        }
        public string Text { get { return (Row.Text ?? "").Replace("\r", "").Replace("\n", " "); } }
        public string Tip { get { return Row.Source + (Row.Target.Length > 0 ? "\nto " + Row.Target : "") + (Row.Text.Length > 0 ? "\n\n" + Row.Text : ""); } }
        internal void Refresh() { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("")); }
    }

    internal static class Clock
    {
        internal static string Exact(TimeSpan time) { return (time.TotalHours >= 1 ? (int)time.TotalHours + ":" + time.Minutes.ToString("00") : time.Minutes.ToString()) + ":" + time.Seconds.ToString("00"); }

        /// <summary>No more exact than the guess is.</summary>
        internal static string About(double seconds)
        {
            if (seconds < 20) return "a few seconds";
            if (seconds < 55) return "about " + (int)(Math.Round(seconds / 10) * 10) + " s";
            int minutes = (int)Math.Round(seconds / 60);
            return minutes < 60 ? "about " + minutes + " min" : "about " + minutes / 60 + " h " + minutes % 60 + " min";
        }
    }

    public partial class MainWindow : Window
    {
        private const string Beside = "Beside each IFC file";
        private readonly ObservableCollection<RowView> rows = new ObservableCollection<RowView>();
        private Batch batch;
        private string folder = "";

        public MainWindow()
        {
            InitializeComponent();
            Shell.Dress(this, "IFC Converter", true);
            List.ItemsSource = rows;
            folder = Settings.Get("folder");
            if (folder.Length > 0 && !Directory.Exists(folder)) folder = "";
            FolderBox.Text = folder.Length > 0 ? folder : Beside;
            FullBox.IsChecked = Settings.Get("full", "1") == "1";
            ShowBox.IsChecked = Settings.Get("show") == "1";
            HeadingsBox.IsChecked = Settings.Get("drop headings", "1") == "1";
            HolesBox.IsChecked = Settings.Get("drop holes", "1") == "1";
            HeadingsBox.Click += (s, e) => Settings.Set("drop headings", HeadingsBox.IsChecked == true ? "1" : "0");
            HolesBox.Click += (s, e) => Settings.Set("drop holes", HolesBox.IsChecked == true ? "1" : "0");
            List<RevitInstall> revits = RevitInstall.Find();
            RevitBox.ItemsSource = revits;
            string year = Settings.Get("revit");
            // Revit 2023 cannot change a shape's category in place, so it is not the first choice.
            RevitBox.SelectedItem = revits.FirstOrDefault(r => r.Problem.Length == 0 && r.Year == year) ?? revits.FirstOrDefault(r => r.Problem.Length == 0 && r.Year != "2023") ??
                                    revits.FirstOrDefault(r => r.Problem.Length == 0) ?? revits.FirstOrDefault();

            AddButton.Click += (s, e) => Add();
            ArmOrder();
            ClearButton.Click += (s, e) => { rows.Clear(); Update(); };
            CategoriesButton.Click += (s, e) => Categories();
            InspectButton.Click += (s, e) => Inspect();
            FolderButton.Click += (s, e) => ChooseFolder();
            BesideButton.Click += (s, e) => SaveTo("");
            FullBox.Click += (s, e) => Settings.Set("full", FullBox.IsChecked == true ? "1" : "0");
            ShowBox.Click += (s, e) => Settings.Set("show", ShowBox.IsChecked == true ? "1" : "0");
            StartButton.Click += (s, e) => Begin();
            StopButton.Click += (s, e) =>
            {
                if (Busy && Prompt.Ask(this, "Stop converting?", "The file being converted is given up. Files already converted are kept.", "Stop", "Carry on") && Busy) batch.Stop();
            };
            ReviewButton.Click += (s, e) => Review(Reviewable(), false);
            OpenReviewButton.Click += (s, e) => Review(new string[0], true);
            LogButton.Click += (s, e) => Open(Batch.LogPath());
            ReportButton.Click += (s, e) => Open(Selected() == null ? "" : Selected().Row.Report);
            OpenFolderButton.Click += (s, e) => Open(Selected() == null ? "" : Path.GetDirectoryName(Selected().Row.Target));
            List.SelectionChanged += (s, e) => Update();
            RevitBox.SelectionChanged += (s, e) =>
            {
                if (RevitBox.SelectedItem is RevitInstall chosen) Settings.Set("revit", chosen.Year);
                Update();
            };
            DragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += (s, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files); };
            Closing += (s, e) =>
            {
                if (!Busy) return;
                if (Prompt.Ask(this, "Files are still being converted.", "Closing stops them. Files already converted are kept.", "Stop and close", "Carry on"))
                {
                    if (Busy) batch.Stop();
                }
                else e.Cancel = true;
            };
            Closed += (s, e) => { if (Busy) batch.StopAndWait(); };
            Update();
        }

        private bool Busy { get { return batch != null && batch.Running; } }

        private RowView Selected() { return List.SelectedItem as RowView ?? (rows.Count == 1 ? rows[0] : null); }

        private void Add()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose the IFC files", Filter = "IFC files (*.ifc;*.ifczip;*.ifcxml)|*.ifc;*.ifczip;*.ifcxml", Multiselect = true };
            if (dialog.ShowDialog(this) == true) AddFiles(dialog.FileNames);
        }

        internal void AddFiles(IEnumerable<string> files)
        {
            var added = new List<RowView>();
            List<string> all = files.ToList();
            Review(all.Where(file => string.Equals(Path.GetExtension(file), ".rvt", StringComparison.OrdinalIgnoreCase)), false);
            foreach (string file in all)
            {
                string kind = Path.GetExtension(file).ToLowerInvariant();
                if (kind != ".ifc" && kind != ".ifczip" && kind != ".ifcxml") continue;
                if (rows.Any(row => string.Equals(row.Row.Source, file, StringComparison.OrdinalIgnoreCase))) continue;
                var view = new RowView(new BatchRow { Source = file });
                rows.Add(view);
                added.Add(view);
                Task.Run(() =>
                {
                    Dictionary<string, int> classes;
                    try { classes = I2rMap.Scan(file); }
                    catch (Exception) { classes = new Dictionary<string, int>(); }
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        view.Classes = classes;
                        if (view.Row.Elements == 0) view.Row.Elements = classes.Values.Sum();
                        Update();
                    }));
                });
            }
            // While files convert, new ones join the end of the queue once they have somewhere to go.
            if (Busy && added.Count > 0)
            {
                if (Prepare(added)) Requeue();
                else foreach (RowView view in added) rows.Remove(view);
            }
            Update();
        }

        private void Categories()
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in rows.Where(row => row.Classes != null).SelectMany(row => row.Classes))
            {
                counts.TryGetValue(pair.Key, out int count);
                counts[pair.Key] = count + pair.Value;
            }
            new CategoriesWindow(I2rMap.UserFile(), counts) { Owner = this }.ShowDialog();
        }

        private void Inspect()
        {
            RowView first = Selected() ?? rows.FirstOrDefault();
            if (first != null) new InspectWindow(I2rMap.UserFile(), rows.Select(row => row.Row.Source), first.Row.Source) { Owner = this }.ShowDialog();
        }

        private void SaveTo(string path)
        {
            folder = path;
            FolderBox.Text = folder.Length > 0 ? folder : Beside;
            Settings.Set("folder", folder);
        }

        private void ChooseFolder()
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Where the Revit models are saved", SelectedPath = folder })
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) SaveTo(dialog.SelectedPath);
        }

        /// <summary>Where each file is to be saved, and the questions that go with it. False when the user thinks better of it.</summary>
        private bool Prepare(List<RowView> chosen)
        {
            var taken = new HashSet<string>(Busy ? batch.Rows.Select(row => row.Target) : new string[0], StringComparer.OrdinalIgnoreCase);
            var targets = new List<string>();
            foreach (RowView view in chosen)
            {
                string into = folder.Length > 0 ? folder : Path.GetDirectoryName(view.Row.Source);
                string name = Path.GetFileNameWithoutExtension(view.Row.Source);
                string target = Path.Combine(into, name + ".rvt");
                // Two files of one name from different folders, going to the same place.
                for (int number = 2; !taken.Add(target); number++) target = Path.Combine(into, name + " (" + number + ").rvt");
                targets.Add(target);
            }
            // A Revit already at work has its memory, so that is only asked at the start.
            double needed = Power.MemoryFor(chosen.Max(view => view.Row.Megabytes)), free = Power.FreeMemory();
            if (!Busy && free > 0 && free < needed && !Prompt.Ask(this, "Memory is short.",
                "The largest file needs about " + needed.ToString("0.0") + " GB and this computer has " + free.ToString("0.0") + " GB free. Revit can crash when memory runs out.\n\n" +
                "Close other Revits and heavy programs first, and leave the computer alone while this runs.", "Convert anyway", "Cancel")) return false;
            List<string> existing = targets.Where(File.Exists).ToList();
            if (existing.Count > 0 && !Prompt.Ask(this, existing.Count == 1 ? "This model already exists and will be replaced." : "These models already exist and will be replaced.",
                string.Join("\n", existing.Take(10)) + (existing.Count > 10 ? "\nand " + (existing.Count - 10) + " more" : ""), "Replace", "Cancel")) return false;
            for (int index = 0; index < chosen.Count; index++)
            {
                chosen[index].Row.Target = targets[index];
                chosen[index].Row.Scene = Scenes.For(targets[index]);
            }
            return true;
        }

        private void Begin()
        {
            var revit = RevitBox.SelectedItem as RevitInstall;
            if (revit == null || Busy) return;
            // Everything not yet converted goes again; with nothing left, everything does.
            List<RowView> chosen = rows.Where(row => row.Row.State != RowState.Done).ToList();
            if (chosen.Count == 0) chosen = rows.ToList();
            if (Batch.AnyRunning())
            {
                Prompt.Ask(this, "Revit is busy reading a model.", "The Revit Viewer, or another IFC Converter, has a Revit at work. Two at once would slow both down. Start again when it has finished, or stop it there.", "Close");
                return;
            }
            if (!Prepare(chosen)) return;
            foreach (RowView view in chosen) view.Row.Reset();
            batch = new Batch(chosen.Select(view => view.Row).ToList(), revit.Exe, "/nosplash", ShowBox.IsChecked == true, FullBox.IsChecked == true)
            {
                Options = new I2rOptions { DropHeadings = HeadingsBox.IsChecked == true, DropHoles = HolesBox.IsChecked == true },
            };
            Batch mine = batch;
            bool offered = false;
            batch.Changed = () => Dispatcher.BeginInvoke(new Action(() =>
            {
                Update();
                if (mine.Running || offered) return;
                offered = true;
                OfferFolder(mine);
            }));
            Task.Run(() => Scenes.Tidy());
            batch.Start();
            Update();
        }

        /// <summary>The folders that models were saved to, each once.</summary>
        internal static List<string> Folders(IEnumerable<BatchRow> rows)
        {
            return rows.Where(row => row.State == RowState.Done && row.Target.Length > 0).Select(row => Path.GetDirectoryName(row.Target)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static Window FolderPrompt(Batch batch, Action review, Action folder)
        {
            List<string> folders = Folders(batch.Rows);
            List<BatchRow> failed = batch.Rows.Where(row => row.State == RowState.Failed).ToList();
            string text = (folders.Count == 1 ? "Saved to " : "Saved to these folders:\n") + string.Join("\n", folders.Take(8)) + (folders.Count > 8 ? "\nand " + (folders.Count - 8) + " more" : "");
            if (failed.Count > 0) text += "\n\nNot converted:\n" + string.Join("\n", failed.Take(8).Select(row => Path.GetFileName(row.Source))) + (failed.Count > 8 ? "\nand " + (failed.Count - 8) + " more" : "");
            int count = batch.Rows.Count(row => row.State == RowState.Done);
            text += "\n\nThe Revit Viewer shows " + (count == 1 ? "the model" : "the models together") + " in 3D, with " + (count == 1 ? "its" : "their") + " Revit categories in a list to isolate or hide.";
            return Prompt.Make(batch.Headline, text, "Open in Revit Viewer", "Close", review, folders.Count == 1 ? "Open folder" : "Open folders", folder);
        }

        private void OfferFolder(Batch done)
        {
            // Nothing saved, or the window was closed to stop it.
            List<BatchRow> saved = done.Rows.Where(row => row.State == RowState.Done).ToList();
            if (saved.Count == 0 || !IsVisible) return;
            bool open = false, review = false;
            Window window = FolderPrompt(done, () => review = true, () => open = true);
            // Out of sight, the answer waits in the middle of the screen rather than in a minimised window.
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            window.Owner = this;
            window.ShowDialog();
            if (review) Review(saved.Select(row => row.Target), false);
            if (!open) return;
            List<string> folders = Folders(saved);
            if (folders.Count == 1 && File.Exists(saved[0].Target))
            {
                // With the first model picked out.
                try { Process.Start("explorer.exe", "/select,\"" + saved[0].Target + "\""); }
                catch (Exception) { Open(folders[0]); }
            }
            else foreach (string one in folders.Take(8)) Open(one);
        }

        // ============================================================ the Revit Viewer, a program of its own

        /// <summary>The installed one or, when this is run from where it was built, the one built beside it.</summary>
        internal static string ViewerExe()
        {
            string own = Path.GetDirectoryName(typeof(MainWindow).Assembly.Location);
            return new[]
            {
                Path.Combine(own, "..", "RevitViewerApp", "RevoBIM.RevitViewer.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "RevitViewerApp", "RevoBIM.RevitViewer.exe"),
            }.Select(Path.GetFullPath).FirstOrDefault(File.Exists) ?? "";
        }

        /// <summary>The models of the selected files, or of every one that is done.</summary>
        private List<string> Reviewable()
        {
            List<string> Done(IEnumerable<RowView> views) { return views.Where(view => view.Row.State == RowState.Done && view.Row.Target.Length > 0).Select(view => view.Row.Target).ToList(); }
            List<string> selected = Done(List.SelectedItems.Cast<RowView>());
            return selected.Count > 0 ? selected : Done(rows);
        }

        /// <param name="ask">With no files: the viewer asks for them.</param>
        private void Review(IEnumerable<string> files, bool ask)
        {
            List<string> all = files.ToList();
            if (all.Count == 0 && !ask) return;
            string exe = ViewerExe();
            if (exe.Length == 0)
            {
                Prompt.Ask(this, "The Revit Viewer is not installed.", "It is a program of its own, RevoBIM Revit Viewer, and it was not found on this computer.", "Close");
                return;
            }
            try { Process.Start(new ProcessStartInfo(exe, all.Count == 0 ? "--open" : string.Join(" ", all.Select(file => "\"" + file + "\""))) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) }); }
            catch (Exception error) { Prompt.Ask(this, "The Revit Viewer would not start.", error.Message, "Close"); }
        }

        internal void Update()
        {
            Number();
            bool busy = Busy;
            List<RowView> selected = List.SelectedItems.Cast<RowView>().ToList();
            var revit = RevitBox.SelectedItem as RevitInstall;
            EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FolderButton.IsEnabled = BesideButton.IsEnabled = RevitBox.IsEnabled = ShowBox.IsEnabled = FullBox.IsEnabled = HeadingsBox.IsEnabled = HolesBox.IsEnabled = !busy;
            ClearButton.IsEnabled = !busy && rows.Count > 0;
            RemoveButton.IsEnabled = selected.Any(row => row.Removable);
            UpButton.IsEnabled = DownButton.IsEnabled = rows.Count > 1 && selected.Any(CanMove);
            StartButton.IsEnabled = !busy && rows.Count > 0 && revit != null && revit.Problem.Length == 0;
            StopButton.IsEnabled = busy;
            InspectButton.IsEnabled = rows.Count > 0;
            ReviewButton.IsEnabled = Reviewable().Count > 0;
            ReportButton.IsEnabled = Selected() != null && File.Exists(Selected().Row.Report);
            OpenFolderButton.IsEnabled = Selected() != null && Selected().Row.Target.Length > 0;
            LogButton.IsEnabled = File.Exists(Batch.LogPath());
            StatusText.Text = revit == null ? "No Revit from 2023 to 2027 was found on this computer."
                : revit.Problem.Length > 0 ? "This Revit cannot be used: " + revit.Problem + "."
                : busy ? "" : Ready();
            ShowWhole(busy);
        }

        private string Ready()
        {
            List<RowView> waiting = rows.Where(row => row.Row.State == RowState.Waiting).ToList();
            if (waiting.Count == 0) return "";
            string text = waiting.Count + (waiting.Count == 1 ? " file" : " files");
            if (waiting.Any(row => row.Classes == null)) return text + ", counting the elements";
            int elements = waiting.Sum(row => row.Row.Elements);
            double seconds = Estimate.StartSeconds + waiting.Sum(row => new Estimate(row.Row.Megabytes).Whole(row.Row.Elements));
            return text + (elements > 0 ? ", " + elements.ToString("N0") + " elements" : "") + ", " + Clock.About(seconds) + " to convert";
        }

        private void ShowWhole(bool busy)
        {
            ProgressPanel.Visibility = batch == null ? Visibility.Collapsed : Visibility.Visible;
            if (batch == null) return;
            Advice.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            WholeBar.Value = batch.Progress;
            WholePercent.Text = Math.Floor(batch.Progress * 100).ToString("0") + "%";
            Headline.Text = batch.Headline;
            int made = batch.Rows.Sum(row => row.Made);
            // What is left of a file that failed is not going to be converted.
            int toGo = batch.Rows.Where(row => row.State == RowState.Waiting || row.State == RowState.Running).Sum(row => Math.Max(0, row.Elements - row.Made));
            WholeElements.Text = made + toGo > 0 ? made.ToString("N0") + " elements converted, " + toGo.ToString("N0") + " to go" : "";
            string left = !busy || batch.Left < 0 ? "" : Clock.About(batch.Left) + " left, done by " + DateTime.Now.AddSeconds(batch.Left).ToString("t", CultureInfo.CurrentCulture);
            WholeLeft.Text = left.Length > 0 ? char.ToUpper(left[0]) + left.Substring(1) : "";
        }

        private void Open(string path)
        {
            try { if (!string.IsNullOrEmpty(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception error) { Prompt.Ask(this, "That could not be opened.", error.Message, "Close"); }
        }
    }
}
