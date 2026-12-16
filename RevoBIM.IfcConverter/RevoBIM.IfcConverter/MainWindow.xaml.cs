using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace RevoBIM.IfcConverter
{
    /// <summary>A row as the list shows it.</summary>
    internal sealed class RowView : INotifyPropertyChanged
    {
        internal readonly BatchRow Row;
        internal RowView(BatchRow row)
        {
            Row = row;
            try { Size = (new FileInfo(row.Source).Length / 1048576.0).ToString("0.0", CultureInfo.CurrentCulture) + " MB"; }
            catch (Exception) { Size = "?"; }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public string File { get { return Path.GetFileName(Row.Source); } }
        public string Size { get; }
        public string State { get { return Row.State.ToString(); } }
        public string Time { get { return Row.Took.TotalSeconds < 1 ? "" : ((int)Row.Took.TotalMinutes) + ":" + Row.Took.Seconds.ToString("00", CultureInfo.InvariantCulture); } }
        public string Text { get { return (Row.Text ?? "").Replace("\r", "").Replace("\n", " "); } }
        public string Tip { get { return Row.Source + (Row.Target.Length > 0 ? "\n-> " + Row.Target : "") + (Row.Text.Length > 0 ? "\n\n" + Row.Text : ""); } }
        public Brush Colour
        {
            get
            {
                switch (Row.State)
                {
                    case RowState.Done: return Brushes.MediumSeaGreen;
                    case RowState.Failed: return Brushes.Salmon;
                    case RowState.Running: return Brushes.DeepSkyBlue;
                    default: return Brushes.Silver;
                }
            }
        }
        internal void Refresh() { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("")); }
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
            List.ItemsSource = rows;
            FolderBox.Text = Beside;
            List<RevitInstall> revits = RevitInstall.Find();
            RevitBox.ItemsSource = revits;
            // Revit 2023 cannot change a shape's category in place, so it is not the first choice.
            RevitBox.SelectedItem = revits.FirstOrDefault(r => r.Problem.Length == 0 && r.Year != "2023") ??
                                    revits.FirstOrDefault(r => r.Problem.Length == 0) ?? revits.FirstOrDefault();

            AddButton.Click += (s, e) => Add();
            RemoveButton.Click += (s, e) => { foreach (RowView row in List.SelectedItems.Cast<RowView>().ToList()) rows.Remove(row); Update(); };
            ClearButton.Click += (s, e) => { rows.Clear(); Update(); };
            FolderButton.Click += (s, e) => ChooseFolder();
            BesideButton.Click += (s, e) => { folder = ""; FolderBox.Text = Beside; };
            StartButton.Click += (s, e) => Begin();
            StopButton.Click += (s, e) => { if (batch != null) batch.Stop(); };
            LogButton.Click += (s, e) => Open(Batch.LogPath());
            ReportButton.Click += (s, e) => Open(Selected() == null ? "" : Selected().Row.Report);
            OpenFolderButton.Click += (s, e) => Open(Selected() == null ? "" : Path.GetDirectoryName(Selected().Row.Target));
            List.SelectionChanged += (s, e) => Update();
            RevitBox.SelectionChanged += (s, e) => Update();
            DragOver += (s, e) =>
            {
                e.Effects = !Busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += (s, e) => { if (!Busy && e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files); };
            Closing += (s, e) =>
            {
                if (!Busy) return;
                if (MessageBox.Show(this, "Files are still being converted. Stop them and close?", Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes) batch.Stop();
                else e.Cancel = true;
            };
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
            foreach (string file in files)
            {
                string kind = Path.GetExtension(file).ToLowerInvariant();
                if (kind != ".ifc" && kind != ".ifczip" && kind != ".ifcxml") continue;
                if (rows.Any(row => string.Equals(row.Row.Source, file, StringComparison.OrdinalIgnoreCase))) continue;
                rows.Add(new RowView(new BatchRow { Source = file }));
            }
            Update();
        }

        private void ChooseFolder()
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Where the Revit models are saved" })
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                folder = dialog.SelectedPath;
                FolderBox.Text = folder;
            }
        }

        private void Begin()
        {
            var revit = RevitBox.SelectedItem as RevitInstall;
            if (revit == null || Busy) return;
            // Everything not yet converted goes again; with nothing left, everything does.
            List<RowView> chosen = rows.Where(row => row.Row.State != RowState.Done).ToList();
            if (chosen.Count == 0) chosen = rows.ToList();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RowView view in chosen)
            {
                string into = folder.Length > 0 ? folder : Path.GetDirectoryName(view.Row.Source);
                string name = Path.GetFileNameWithoutExtension(view.Row.Source);
                string target = Path.Combine(into, name + ".rvt");
                // Two files of one name from different folders, going to the same place.
                for (int number = 2; !taken.Add(target); number++) target = Path.Combine(into, name + " (" + number + ").rvt");
                view.Row.Target = target;
            }
            List<string> existing = chosen.Select(view => view.Row.Target).Where(File.Exists).ToList();
            if (existing.Count > 0 && MessageBox.Show(this, "These models already exist and will be replaced:\n\n" + string.Join("\n", existing.Take(10)) +
                (existing.Count > 10 ? "\nand " + (existing.Count - 10) + " more" : "") + "\n\nCarry on?", Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            foreach (RowView view in chosen)
            {
                view.Row.State = RowState.Waiting;
                view.Row.Text = view.Row.Report = "";
                view.Row.Took = TimeSpan.Zero;
            }
            batch = new Batch(chosen.Select(view => view.Row).ToList(), revit.Exe, "/nosplash", ShowBox.IsChecked == true);
            batch.Changed = () => Dispatcher.BeginInvoke(new Action(Update));
            batch.Start();
            Update();
        }

        internal void Update()
        {
            foreach (RowView row in rows) row.Refresh();
            bool busy = Busy;
            var revit = RevitBox.SelectedItem as RevitInstall;
            EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AddButton.IsEnabled = ClearButton.IsEnabled = FolderButton.IsEnabled = BesideButton.IsEnabled = RevitBox.IsEnabled = ShowBox.IsEnabled = !busy;
            RemoveButton.IsEnabled = !busy && List.SelectedItems.Count > 0;
            StartButton.IsEnabled = !busy && rows.Count > 0 && revit != null && revit.Problem.Length == 0;
            StopButton.IsEnabled = busy;
            ReportButton.IsEnabled = Selected() != null && File.Exists(Selected().Row.Report);
            OpenFolderButton.IsEnabled = Selected() != null && Selected().Row.Target.Length > 0;
            LogButton.IsEnabled = File.Exists(Batch.LogPath());
            Headline.Text = batch != null ? batch.Headline
                : revit == null ? "No Revit from 2023 to 2027 was found on this computer."
                : revit.Problem.Length > 0 ? "This Revit cannot be used: " + revit.Problem + "." : "";
        }

        private void Open(string path)
        {
            try { if (!string.IsNullOrEmpty(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception error) { MessageBox.Show(this, error.Message, Title); }
        }
    }
}
