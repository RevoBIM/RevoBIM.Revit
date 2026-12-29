using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    sealed partial class DocTab { internal Task Grows = Task.CompletedTask; }

    /// <summary>Commands started by two letters or a button, the notes that show over buttons, and what only snips can do.</summary>
    sealed partial class MainWindow
    {
        public Shortcuts Letters { get; } readonly Dictionary<FrameworkElement, (string Id, string? More)> _tips = []; readonly List<TextBlock> _words = [];

        /// <summary>The note over a button: its name, its letters and what it does. It follows the letters when they are changed.</summary>
        void Tip(FrameworkElement e, string id, string? more = null)
        {
            if (_tips.TryGetValue(e, out var had) && had == (id, more) && e.ToolTip != null) return; if (!_tips.ContainsKey(e)) { ToolTipService.SetInitialShowDelay(e, 350); ToolTipService.SetShowOnDisabled(e, true); ToolTipService.SetShowDuration(e, 20000); }
            _tips[e] = (id, more); var c = Commands.All.First(x => x.Id == id); AutomationProperties.SetName(e, c.Name); e.ToolTip = Ui.TipFor(c.Name, string.Join("  or  ", new[] { Letters[id], id == "snip" && _settings["snip"] == "1" ? _settings["snip_key"] : c.Also }.Where(k => k != "")), more == null ? c.Tip : c.Tip + " Now: " + more.ToLowerInvariant() + ".");
        }

        internal void Retip() { foreach (var (e, (id, more)) in _tips.ToList()) { e.ToolTip = null; Tip(e, id, more); } }

        /// <summary>Starts a command by its name in the list.</summary>
        internal void Run(string id)
        {
            if (Tab == null && id is not ("open" or "snip")) return; Say_Letters("");
            if (Array.Find(Tools, t => t.Id == id) is { Id: not null } tool) { FinishWords(true); if (tool.Kind == MarkKind.Cloud) Canvas.CloudCorners = id == "cloudline"; Canvas.Tool = tool.Kind; return; }
            if (Array.Find(Drafting, t => t.Id == id) is { Id: not null } draft) { Draft(draft.Kind); return; }
            switch (id)
            {
                case "delete": if (Tab is { Picked.Count: > 0 } t && Canvas.Doing == null) { t.Marks.Remove(t.Picked.ToList()); MarksChanged(); ShowPicked(); } break;
                case "snip": Snipper.Ask(); break;
                case "canvas": SwapPaper(); break;
                case "fit": Canvas.Glide(v => v.SetFit(FitMode.Page)); break;
                case "width": Canvas.Glide(v => v.SetFit(FitMode.Width)); break;
                case "zoom": Canvas.ZoomWindow = !Canvas.ZoomWindow; _window.IsChecked = Canvas.ZoomWindow; break;
                case "turn": FinishWords(true); Canvas.Go(Tab!.Page, Tab.Turn + 1); break;
                case "side": Fold(!_folded); break;
                case "info": _info.IsChecked = _info.IsChecked != true; ShowInfo(); break;
                case "open": Choose(); break;
                case "print": PrintDialog()?.W.ShowDialog(); break;
                case "save": Commented(); _ = Save(Tab); break;
                case "saveas": Commented(); _ = SaveAs(Tab); break;
                case "undo": Back(true); break;
                case "redo": Back(false); break;
            }
        }

        /// <summary>A letter pressed over the drawing. The footer shows what the first one could be the start of, as Revit does.</summary>
        bool Letter(Key key)
        {
            if (key is < Key.A or > Key.Z) return false; var (id, used) = Letters.Press((char)('A' + (key - Key.A)), DateTime.Now); if (id != null) { Run(id); return true; } Say_Letters(Letters.Typed(DateTime.Now)); return used;
        }

        string? _wasSaid; readonly System.Windows.Threading.DispatcherTimer _lettersGone = new() { Interval = TimeSpan.FromSeconds(2) };
        void Say_Letters(string typed)
        {
            _lettersGone.Stop(); if (typed != "") _lettersGone.Start();
            if (typed == "") { if (_wasSaid is { } was) { _status.Text = was; _wasSaid = null; } return; } _wasSaid ??= _status.Text;
            _status.Text = typed + "...   " + string.Join("    ", Commands.All.Where(c => Letters[c.Id].StartsWith(typed)).Select(c => $"{Letters[c.Id]} {c.Name}"));
        }

        /// <summary>Hides the words on the top bar when they don't all fit, and leaves the icons.</summary>
        internal void FitBar()
        {
            var left = W.Get<StackPanel>("ToolsLeft"); var right = W.Get<StackPanel>("ToolsRight"); var room = W.ActualWidth - 50; if (room < 100) return;
            void Words(Visibility v) { foreach (var w in _words) { if (w.Visibility == v) continue; w.Visibility = v; for (DependencyObject? e = w; e is UIElement u && e != W; e = System.Windows.Media.VisualTreeHelper.GetParent(e)) u.InvalidateMeasure(); } } // all the way up, or the bar keeps the size it had
            Words(Visibility.Visible);
            var all = new Size(double.PositiveInfinity, double.PositiveInfinity); left.Measure(all); right.Measure(all); if (left.DesiredSize.Width + right.DesiredSize.Width > room) Words(Visibility.Collapsed); left.InvalidateMeasure(); right.InvalidateMeasure();
        }

        // ---- snips ----

        /// <summary>Gives the page the size its markups now go with. Changes that come while one is being made are done after it.</summary>
        Task Grow(DocTab t) => t.Grows = t.Grows.IsCompleted ? GrowNow(t) : t.Grows;

        /// <summary>Room all round, and shown whole when it no longer fits.</summary>
        internal async Task More(DocTab t, ISnip s) { t.Marks.Grow("More canvas", Snips.More(s.Picture!.Value, t.Marks.Space ?? s.Space)); MarksChanged(); await Grow(t); if (t == Tab && (t.View.PageWidth * t.View.Zoom > t.View.Width || t.View.PageHeight * t.View.Zoom > t.View.Height)) Run("fit"); }

        async Task GrowNow(DocTab t)
        {
            try
            {
                while (t.Snip is { } s && t.Marks.Space is { } want && want != s.Space)
                {
                    var was = t == Tab ? Canvas.ToScreen(s.Picture!.Value.TopLeft) : default; await Task.Run(() => s.Resize(want)); if (t == Tab) { Canvas.Grown(was); foreach (PageThumb p in _pages.Items) p.Again(); Info(); } else t.Go(t.Page, t.Turn);
                }
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Error("canvas size", ex); Say("The canvas could not be made that size: " + ex.Message, true); }
        }

        /// <summary>The snip as it looks now, at its own sharpness, without comments that are switched off.</summary>
        internal async Task<BitmapSource> Flat(DocTab t)
        {
            await Grow(t); var s = t.Snip!; var shown = t.Marks.Now.Where(m => !t.HiddenOurs.Contains(m.Id)).ToList();
            return await Task.Run(() =>
            {
                using var doc = ((IMarkupStore)t.Doc).With(shown); var (w, h) = TileStore.Pixels(doc, 0, 0, s.Dots); if ((long)w * h > 200_000_000) throw new InvalidDataException("The canvas is too big to make a picture of."); var r = doc.Draw(0, 0, s.Dots, 0, 0, w, h);
                var b = BitmapSource.Create(w, h, s.Dots * 72, s.Dots * 72, System.Windows.Media.PixelFormats.Bgr32, null, r.Pixels, w * 4); b.Freeze(); return (BitmapSource)b;
            });
        }

        async Task CopyPicture()
        {
            if (Tab is not { Snip: not null } t) return; try { Clipboard.SetImage(await Flat(t)); Say("Picture copied, with its markups"); } catch (ObjectDisposedException) { } catch (Exception ex) { Log.Error("copy picture", ex); Say("The picture could not be copied: " + ex.Message, true); }
        }

        internal async Task<bool> SavePicture(DocTab t, string path)
        {
            try { var b = await Flat(t); BitmapEncoder e = Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using var to = new MemoryStream(); e.Save(to); await File.WriteAllBytesAsync(path, to.ToArray()); Say("Picture saved: " + Path.GetFileName(path)); return true; }
            catch (Exception ex) { Log.Error("save picture", ex); Say("Not saved: " + ex.Message, true); return false; }
        }

        Task<bool> SaveSnip(DocTab t)
        {
            var d = new Microsoft.Win32.SaveFileDialog { Title = "Save the snip with its markups", Filter = "Picture (*.png)|*.png|Picture (*.jpg)|*.jpg|PDF, markups can still be changed (*.pdf)|*.pdf", FileName = Path.GetFileNameWithoutExtension(t.Doc.Path), InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) }; if (d.ShowDialog(W) != true) return Task.FromResult(false);
            return Path.GetExtension(d.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? Save(t, d.FileName) : Both();
            async Task<bool> Both() { if (t.Marks.Dirty) await Save(t); return await SavePicture(t, d.FileName); } // the snip itself is kept too, so closing it asks nothing
        }
    }
}
