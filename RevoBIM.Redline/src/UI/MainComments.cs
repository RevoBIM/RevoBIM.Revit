using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    sealed partial class DocTab
    {
        /// <summary>Comments switched off: our own by id, other programs' by where they are in the file.</summary>
        public HashSet<string> HiddenOurs { get; } = []; public HashSet<(int Page, int Index)> HiddenOthers { get; } = []; internal HashSet<(int, int)> HiddenNow = []; public Dictionary<string, List<Reply>> Replies = [];
        public bool IsOn(Comment c) => c.Id != null ? !HiddenOurs.Contains(c.Id) : !HiddenOthers.Contains((c.Other!.Page, c.Other.Index));
        public void Switch(Comment c, bool on) { if (c.Id != null) { if (on) HiddenOurs.Remove(c.Id); else { HiddenOurs.Add(c.Id); Picked.Remove(c.Id); } } else { var k = (c.Other!.Page, c.Other.Index); if (on) HiddenOthers.Remove(k); else HiddenOthers.Add(k); } }
    }

    /// <summary>A line in the list: a group's heading, or one comment.</summary>
    sealed class CommentRow(string title, string below, List<Comment> items, bool group, Func<bool?> on, Action<bool> turn) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Title => title; public string Below => below; public List<Comment> Items => items; public bool IsGroup => group; public string? Id => group ? null : items[0].Id;
        public string Replies { get; } = group ? "" : string.Join("\n", items[0].Replies.Select(r => $"{(r.Author == "" ? "Reply" : r.Author)}{(r.When is { } w ? w.ToString(", d MMM yyyy HH:mm", CultureInfo.CurrentCulture) : "")}: {r.Words}"));
        /// <summary>Null when some of a group are on and some off.</summary>
        public bool? On { get => on(); set => turn(on() != true); }
        public void Again() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(On)));
    }

    /// <summary>The Comments panel: every comment in the drawing, who made it and when, and switches to show or hide them.</summary>
    sealed partial class MainWindow
    {
        static readonly (string Key, string Text)[] Groupings = [("person", "By person"), ("date", "By date"), ("page", "By page")];
        readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(120) }; bool _hiding; readonly CheckBox _allOn = new() { Content = "Show comments", IsThreeState = false };

        void CommentTools()
        {
            var top = W.Get<StackPanel>("CommentTools"); var by = new ComboBox { Height = 28, Margin = new Thickness(0, 6, 8, 6), ToolTip = "How the list is grouped. The newest comes first." }; foreach (var g in Groupings) by.Items.Add(g.Text); by.SelectedIndex = Math.Max(0, Array.FindIndex(Groupings, g => g.Key == _settings["comments_by"]));
            by.SelectionChanged += (s, e) => { _settings["comments_by"] = Groupings[by.SelectedIndex].Key; _settings.Save(); MarkupList(); };
            _allOn.ToolTip = "Every comment, on or off. Hidden ones stay in the file; they are left out of the screen and of prints."; _allOn.Click += (s, e) => { var all = AllComments(); Turn(all, !all.All(c => Tab!.IsOn(c))); };
            var row = new DockPanel { Margin = new Thickness(0, 0, 8, 0) }; var send = Ui.Button("Export", "ButtonStyle", ExportComments, "Save the comments listed below as a table for Excel (CSV)"); send.Height = 26; send.FontSize = 12; DockPanel.SetDock(send, Dock.Right); row.Children.Add(send); row.Children.Add(_allOn); _allOn.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(row); top.Children.Add(by); _hide.Tick += (s, e) => { _hide.Stop(); _ = HideOthers(); };
        }

        List<Comment> AllComments() => Tab is { } t ? Comments.All(t.Marks.Now, t.Others, t.Replies) : [];

        void MarkupList()
        {
            var list = W.Get<ListBox>("MarkupRows"); var words = W.Get<TextBox>("MarkupFilter").Text.Trim(); var t = Tab; var all = AllComments(); var rows = new List<CommentRow>(); var by = _settings["comments_by"];
            string Line(params string[] parts) => string.Join(", ", parts.Where(p => p != ""));
            if (t != null) foreach (var g in Comments.Group(all.Where(c => words == "" || $"{c.Words} {c.Author} {c.Kind} {c.Status} {string.Join(" ", c.Replies.Select(r => r.Words + " " + r.Author))}".Contains(words, StringComparison.CurrentCultureIgnoreCase)), by, DateTime.Now))
            {
                rows.Add(new CommentRow(g.Name, g.Items.Count == 1 ? "1 comment" : g.Items.Count + " comments", g.Items, true, () => g.Items.All(t.IsOn) ? true : g.Items.Any(t.IsOn) ? null : false, on => Turn(g.Items, on)));
                foreach (var c in g.Items)
                    rows.Add(new CommentRow(c.Words.Trim() == "" ? c.Kind : c.Words.Trim(), Line(by == "person" ? "" : c.Author, c.When is { } w ? w.ToString(by == "date" ? "HH:mm" : "d MMM yyyy HH:mm", CultureInfo.CurrentCulture) : "", by == "page" ? "" : "Page\u00a0" + (c.Page + 1), c.Kind, c.Status), [c], false, () => t.IsOn(c), on => Turn([c], on)));
            }
            var was = _showing; _showing = true; list.ItemsSource = rows; _showing = was; _sides["Markups"].Content = all.Count > 0 ? $"Comments ({all.Count})" : "Comments"; var any = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed; W.Get<TextBox>("MarkupFilter").Visibility = any; W.Get<StackPanel>("CommentTools").Visibility = any; Switches();
            Empty("NoMarkups", t == null ? "" : !t.CanMark ? t.Why : all.Count == 0 ? "No comments yet. Choose a tool beside the drawing, such as Cloud (C)." : rows.Count == 0 ? "None match." : "");
        }

        void Switches() { var all = AllComments(); _allOn.IsChecked = all.Count == 0 || all.All(c => Tab!.IsOn(c)) ? true : all.Any(c => Tab!.IsOn(c)) ? null : false; foreach (var r in W.Get<ListBox>("MarkupRows").Items.Cast<CommentRow>()) r.Again(); }

        internal void Turn(IReadOnlyCollection<Comment> which, bool on)
        {
            if (Tab is not { } t) return; Canvas.Stop(); foreach (var c in which) t.Switch(c, on); if (t.Shown is { } o && t.HiddenOthers.Contains((o.Page, o.Index))) t.Shown = null; Switches(); ShowPicked(); Canvas.Again(); if (!t.HiddenOthers.SetEquals(t.HiddenNow)) { _hide.Stop(); _hide.Start(); }
            var off = AllComments().Count(c => !t.IsOn(c)); Say(off == 0 ? "All comments shown" : $"{off} comment{(off == 1 ? "" : "s")} hidden, on screen and in prints. They stay in the file.");
        }

        /// <summary>Other programs' comments are in the page's own picture, so it is drawn again without them.</summary>
        async Task HideOthers()
        {
            if (_hiding) { _hide.Start(); return; } _hiding = true;
            try
            {
                foreach (var t in Open_.ToList())
                {
                    if (t.Doc is not IMarkupStore store || t.HiddenOthers.SetEquals(t.HiddenNow)) continue; var want = t.HiddenOthers.ToHashSet(); await Task.Run(() => store.HideOthers(want)); t.HiddenNow = want; if (t == Tab) { Canvas.Settle(); foreach (PageThumb p in _pages.Items) p.Again(); }
                }
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Error("comments", ex); Say("The comments could not be switched: " + ex.Message, true); if (Tab is { } t) { t.HiddenOthers.Clear(); t.HiddenOthers.UnionWith(t.HiddenNow); Switches(); } }
            finally { _hiding = false; }
        }

        void ShowRow(CommentRow r)
        {
            if (Tab is not { } t || r.IsGroup) return; var c = r.Items[0]; if (!t.IsOn(c)) Turn([c], true); if (c.Other is { } o) { Canvas.Pick(); t.Shown = o; Canvas.ShowBox(o.Page, o.Box); return; }
            if (t.Marks.Now.FirstOrDefault(m => m.Id == c.Id) is not { } mark) return; Canvas.ShowBox(mark.Page, Shape.Of(mark, t.Doc.Transform(mark.Page, 0).Rotate).Bounds); Canvas.Pick(mark.Id);
        }

        void ExportComments()
        {
            if (Tab is not { } t) return; var rows = W.Get<ListBox>("MarkupRows").Items.Cast<CommentRow>().Where(r => !r.IsGroup).SelectMany(r => r.Items).ToList(); var d = new Microsoft.Win32.SaveFileDialog { Title = "Save the list of comments", Filter = "Table for Excel (*.csv)|*.csv", FileName = Path.GetFileNameWithoutExtension(t.Doc.Path) + " - comments.csv", InitialDirectory = Path.GetDirectoryName(t.Doc.Path) };
            if (d.ShowDialog(W) != true) return; try { File.WriteAllText(d.FileName, Comments.Csv(rows), new System.Text.UTF8Encoding(true)); Say($"Saved {rows.Count} comments to {Path.GetFileName(d.FileName)}"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say("Not saved: " + ex.Message, true); }
        }
    }
}
