using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.FamilyRecipes.Core;

namespace RevoBIM.FamilyRecipes.UI
{
    public sealed class FileTile : INotifyPropertyChanged
    {
        public Attachment Item; public string Path; public int Pages = 1;
        public string Label { get { return Item.Original ?? Item.File; } }
        public Visibility RemoveVisible { get; set; }
        ImageSource _thumb;
        public ImageSource Thumb { get { return _thumb; } set { _thumb = value; if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Thumb")); } }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>A strip of attached files with a large, zoomable preview of the one selected.</summary>
    public sealed class AttachmentPane
    {
        public Grid Root { get; private set; }
        public event Action Changed;
        public event Action<string> Said;
        /// <summary>Raised with true when the preview should fill the window.</summary>
        public event Action<AttachmentPane, bool> Enlarged;

        /// <summary>Set by the page that owns the Symbols column. Null means a new sketch.</summary>
        public Action<Attachment> OpenSketch;

        readonly JobStore _store; readonly FamilyJob _job; readonly Slot _slot; readonly bool _readOnly; readonly string _hint;
        readonly ObservableCollection<FileTile> _tiles = new ObservableCollection<FileTile>();
        readonly ListBox _files; readonly Image _image; readonly ScrollViewer _scroll; readonly TextBlock _hintText, _pageText;
        readonly Button _prev, _next, _fit, _expand; readonly DockPanel _tools; readonly FrameworkElement _dropLine;
        int _page, _token; double _zoom = 1; bool _big; double _shownWidth;

        public AttachmentPane(JobStore store, FamilyJob job, Slot slot, string title, string hint, bool readOnly)
        {
            _store = store; _job = job; _slot = slot; _readOnly = readOnly; _hint = hint;
            Root = Ui.Load<Grid>("AttachmentPane.xaml");
            Root.Get<TextBlock>("TitleText").Text = title;
            if (slot == Slot.Symbols) Root.Get<Border>("Tick").SetResourceReference(Border.BackgroundProperty, "GreenFill");
            _files = Root.Get<ListBox>("Files"); _image = Root.Get<Image>("PreviewImage"); _scroll = Root.Get<ScrollViewer>("PreviewScroll");
            _hintText = Root.Get<TextBlock>("HintText"); _pageText = Root.Get<TextBlock>("PageText"); _tools = Root.Get<DockPanel>("Tools");
            _prev = Root.Get<Button>("PrevPage"); _next = Root.Get<Button>("NextPage"); _fit = Root.Get<Button>("ZoomFit"); _expand = Root.Get<Button>("Expand");
            _dropLine = Root.Get<FrameworkElement>("DropLine");
            var attach = Root.Get<Button>("AttachButton"); var paste = Root.Get<Button>("PasteButton");
            attach.Visibility = paste.Visibility = readOnly ? Visibility.Collapsed : Visibility.Visible;

            if (slot == Slot.Symbols && !readOnly)
            {
                var draw = Root.Get<Button>("SketchButton"); draw.Visibility = Visibility.Visible; draw.Click += (s, e) => { if (OpenSketch != null) OpenSketch(null); };
                paste.Content = "Paste"; Root.Get<Button>("EditSketch").Click += (s, e) => { if (OpenSketch != null && Current != null) OpenSketch(Current.Item); };
                _files.MouseDoubleClick += (s, e) => { if (OpenSketch != null && IsSketch(Current)) OpenSketch(Current.Item); };
            }
            _files.ItemsSource = _tiles;
            _files.SelectionChanged += (s, e) => { _page = 0; _zoom = 1; Refresh(); };
            _files.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((s, e) =>
            {
                var b = e.OriginalSource as Button; var tile = b == null ? null : b.DataContext as FileTile;
                if (tile != null) { e.Handled = true; Remove(tile); }
            }));
            _files.KeyDown += (s, e) => { if (e.Key == Key.Delete && !_readOnly && Current != null) { Remove(Current); e.Handled = true; } };
            attach.Click += (s, e) =>
            {
                var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Attach to " + title, Filter = JobStore.DialogFilter };
                if (d.ShowDialog(Window.GetWindow(Root)) == true) Add(d.FileNames);
            };
            paste.Click += (s, e) => Paste();
            _prev.Click += (s, e) => Turn(-1); _next.Click += (s, e) => Turn(1);
            _fit.Click += (s, e) => Zoom(1);
            Root.Get<Button>("ZoomIn").Click += (s, e) => Zoom(_zoom * 1.25);
            Root.Get<Button>("ZoomOut").Click += (s, e) => Zoom(_zoom / 1.25);
            _expand.Click += (s, e) => { _big = !_big; _expand.Content = _big ? "Back" : "Enlarge"; if (Enlarged != null) Enlarged(this, _big); };
            _scroll.PreviewMouseWheel += (s, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Control) return;
                Zoom(_zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15)); e.Handled = true;
            };
            _scroll.SizeChanged += (s, e) => { if (Math.Abs(e.NewSize.Width - _shownWidth) > 1) Refresh(); };
            if (!readOnly)
            {
                DragEventHandler over = (s, e) => { e.Effects = CanTake(e.Data) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; Highlight(e.Effects != DragDropEffects.None); };
                Root.PreviewDragEnter += over; Root.PreviewDragOver += over;
                Root.PreviewDragLeave += (s, e) => Highlight(false);
                Root.PreviewDrop += (s, e) => { Highlight(false); e.Handled = true; Take(e.Data); };
            }
            foreach (var a in JobStore.ListOf(job, slot)) AddTile(a);
            if (_tiles.Count > 0) _files.SelectedIndex = 0; else Refresh();
        }

        static bool IsSketch(FileTile t) { return t != null && t.Item.File.EndsWith(SymbolSketch.Extension, StringComparison.OrdinalIgnoreCase); }

        /// <summary>Shows the list again after the job's attachments were changed elsewhere, with one selected.</summary>
        public void Reload(Attachment select)
        {
            _tiles.Clear(); foreach (var a in JobStore.ListOf(_job, _slot)) AddTile(a);
            var at = JobStore.ListOf(_job, _slot).IndexOf(select); if (_tiles.Count > 0) _files.SelectedIndex = Math.Max(0, at); Refresh();
            if (Changed != null) Changed();
        }

        FileTile Current { get { return _files.SelectedItem as FileTile; } }
        public int Count { get { return _tiles.Count; } }

        void Highlight(bool on) { ((System.Windows.Shapes.Rectangle)_dropLine).SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, on ? "BlueFill" : "MutedFill"); _dropLine.Visibility = on || _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed; }

        static bool CanTake(IDataObject d) { return d.GetDataPresent(DataFormats.FileDrop) || d.GetDataPresent(DataFormats.Bitmap); }

        bool Take(IDataObject d)
        {
            var files = d.GetDataPresent(DataFormats.FileDrop) ? d.GetData(DataFormats.FileDrop) as string[] : null;
            if (files != null && files.Length > 0) { Add(files); return true; }
            var bmp = d.GetDataPresent(DataFormats.Bitmap) ? d.GetData(DataFormats.Bitmap) as BitmapSource : null;
            if (bmp == null) return false;
            try { AddTile(_store.AttachImage(_job, _slot, bmp)); After(); }
            catch (Exception ex) { Log.Error("paste", ex); Say("The picture could not be attached: " + ex.Message); }
            return true;
        }

        public void Paste()
        {
            try { if (!Take(Clipboard.GetDataObject())) Say("There is no picture or file on the clipboard."); }
            catch (Exception ex) { Log.Error("clipboard", ex); Say("The clipboard could not be read. Try again."); }
        }

        public void Add(string[] paths)
        {
            // A dropped folder means the files directly inside it.
            var all = paths.SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p).Where(JobStore.Supported) : new[] { p }).ToArray();
            string trouble = null; var added = 0;
            foreach (var p in all)
                try { AddTile(_store.Attach(_job, _slot, p)); added++; }
                catch (Exception ex) { Log.Error("attach " + p, ex); trouble = ex.Message; }
            if (added > 0) After();
            if (trouble != null) Say(trouble); else if (added == 0) Say("No PDFs, images or drawings there.");
        }

        void After() { _files.SelectedIndex = _tiles.Count - 1; _files.ScrollIntoView(_files.SelectedItem); if (Changed != null) Changed(); }
        void Say(string text) { if (Said != null) Said(text); }

        void AddTile(Attachment a)
        {
            var tile = new FileTile { Item = a, Path = _store.PathOf(_job, _slot, a), RemoveVisible = _readOnly ? Visibility.Collapsed : Visibility.Visible };
            _tiles.Add(tile);
            LoadTile(tile).Fire("thumbnail");
        }

        async Task LoadTile(FileTile tile)
        {
            try
            {
                var got = await Task.Run(() => new { Pages = Previews.PageCount(tile.Path), Thumb = Previews.Render(tile.Path, 0, 200) });
                tile.Pages = got.Pages; tile.Thumb = got.Thumb;
                if (tile == Current) Bar();
            }
            catch (Exception ex) { Log.Error("thumbnail " + tile.Path, ex); Say(tile.Label + ": " + ex.Message); }
        }

        void Remove(FileTile tile)
        {
            // The file itself goes when the family is saved, so Cancel can still bring it back.
            var at = _tiles.IndexOf(tile);
            _tiles.Remove(tile); JobStore.ListOf(_job, _slot).Remove(tile.Item);
            if (_tiles.Count > 0) _files.SelectedIndex = Math.Min(at, _tiles.Count - 1);
            Refresh();
            if (Changed != null) Changed();
        }

        /// <summary>Shows a file by name and page. Used to jump to where a dimension was read.</summary>
        public bool Show(string file, int page)
        {
            var name = (file ?? "").Replace('\\', '/').Split('/').Last();
            var tile = _tiles.FirstOrDefault(t => string.Equals(t.Item.File, name, StringComparison.OrdinalIgnoreCase) || string.Equals(t.Label, name, StringComparison.OrdinalIgnoreCase));
            if (tile == null) return false;
            _files.SelectedItem = tile;
            _page = Math.Max(0, Math.Min(tile.Pages - 1, page - 1));
            Refresh();
            return true;
        }

        void Turn(int by) { if (Current == null) return; _page = Math.Max(0, Math.Min(Current.Pages - 1, _page + by)); _scroll.ScrollToTop(); Refresh(); }
        void Zoom(double z) { _zoom = Math.Max(0.25, Math.Min(8, z)); if (Math.Abs(_zoom - 1) < 0.02) _zoom = 1; Refresh(); }

        void Bar()
        {
            var tile = Current; var pages = tile == null ? 0 : tile.Pages;
            _tools.Visibility = tile == null ? Visibility.Hidden : Visibility.Visible;
            _prev.Visibility = _next.Visibility = _pageText.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
            Root.Get<Button>("EditSketch").Visibility = !_readOnly && IsSketch(tile) ? Visibility.Visible : Visibility.Collapsed;
            _pageText.Text = "Page " + (_page + 1) + " of " + pages;
            _prev.IsEnabled = _page > 0; _next.IsEnabled = _page < pages - 1;
            _fit.Content = _zoom == 1 ? "Fit" : Math.Round(_zoom * 100) + "%";
        }

        void Refresh() { RefreshAsync().Fire("preview"); }

        async Task RefreshAsync()
        {
            var token = ++_token; var tile = Current;
            _files.Visibility = _tiles.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            _dropLine.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Bar();
            _shownWidth = _scroll.ActualWidth;
            if (tile == null) { _image.Source = null; _hintText.Text = _hint; return; }
            if (_scroll.ActualWidth < 40) return; // not laid out yet; SizeChanged brings us back
            var source = PresentationSource.FromVisual(_scroll);
            var dpi = source == null ? 1.0 : source.CompositionTarget.TransformToDevice.M11;
            double viewW = Math.Max(40, _scroll.ActualWidth - 26), viewH = Math.Max(40, _scroll.ActualHeight - 14);
            var page = _page; var zoom = _zoom;
            try
            {
                var bmp = await Task.Run(() => Previews.Render(tile.Path, page, (int)Math.Min(6000, viewW * zoom * dpi)));
                if (token != _token) return; // something newer was asked for
                // PDFs fit the width so the text is readable; pictures fit the whole box and are not blown up.
                double ratio = (double)bmp.PixelHeight / bmp.PixelWidth, width = viewW;
                if (!tile.Item.IsPdf) { width = Math.Min(width, viewH / ratio); if (bmp.PixelWidth < viewW * zoom * dpi * 0.99) width = Math.Min(width, bmp.PixelWidth / dpi * 2); }
                _image.Source = bmp; _image.Width = width * zoom; _image.Height = width * zoom * ratio;
                _hintText.Text = "";
            }
            catch (Exception ex)
            {
                if (token != _token) return;
                Log.Error("preview " + tile.Path, ex);
                _image.Source = null; _hintText.Text = tile.Label + " cannot be shown.\n" + ex.Message;
            }
        }
    }
}
