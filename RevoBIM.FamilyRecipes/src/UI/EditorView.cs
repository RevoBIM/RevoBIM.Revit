using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RevoBIM.FamilyRecipes.Core;
using Path = System.Windows.Shapes.Path;

namespace RevoBIM.FamilyRecipes.UI
{
    /// <summary>
    /// The Add family page. It only needs a store and a job, so the Family Catalogue's request window
    /// can host the same page and send the result with JobStore.Export.
    /// </summary>
    public sealed class EditorView
    {
        public Grid Root { get; private set; }
        public FamilyJob Job { get; private set; }
        public AttachmentPane Basis { get; private set; }
        public AttachmentPane Symbols { get; private set; }
        public event Action<string> Said;
        /// <summary>Raised whenever anything on the page changes.</summary>
        public event Action Edited;

        readonly TextBox _name, _description, _notes; readonly TextBlock _chosen; readonly string _original;
        readonly List<ToggleButton> _heads = new List<ToggleButton>();

        readonly JobStore _store; readonly Settings _settings;

        public EditorView(JobStore store, FamilyJob job, Settings settings)
        {
            _store = store; _settings = settings; Job = job; _original = job.InputKey();
            Root = Ui.Load<Grid>("EditorView.xaml");
            _name = Root.Get<TextBox>("NameBox"); _description = Root.Get<TextBox>("DescriptionBox"); _notes = Root.Get<TextBox>("SymbolNotesBox"); _chosen = Root.Get<TextBlock>("ChosenText");
            _name.Text = job.Name; _description.Text = job.Description; _notes.Text = job.SymbolNotes;
            var asked = Root.Get<TextBox>("RequestText"); // read only, so the address and web page can be copied
            asked.Text = job.RequestedBy.Length == 0 ? "" : "Requested by " + job.RequestedBy + (job.RequestEmail.Length > 0 ? ", " + job.RequestEmail : "") + (job.WebLink.Length > 0 ? "\n" + job.WebLink : "");
            asked.Visibility = asked.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _name.TextChanged += (s, e) => { job.Name = _name.Text.Trim(); Touch(); };
            _description.TextChanged += (s, e) => { job.Description = _description.Text; Touch(); };
            _notes.TextChanged += (s, e) => { job.SymbolNotes = _notes.Text; Touch(); };

            Basis = new AttachmentPane(store, job, Slot.Basis, "Family Basis", "Drop datasheets, dimension drawings or photos here.\nPDF, PNG, JPG, GIF, BMP, TIFF or DWG.", false);
            Symbols = new AttachmentPane(store, job, Slot.Symbols, "Symbols", "Drop the symbols here, or press Sketch symbol to draw one.\nPDF, PNG, JPG, GIF, BMP, TIFF or DWG.", false);
            Symbols.OpenSketch = a => OpenSketch(a);
            Root.Get<Border>("PaneB").Child = Basis.Root;
            Root.Get<ContentControl>("SymbolHost").Content = Symbols.Root;
            foreach (var pane in new[] { Basis, Symbols }) { pane.Said += t => { if (Said != null) Said(t); }; pane.Changed += Touch; pane.Enlarged += Enlarge; }

            BuildCategories();
            Root.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control) return;
                // Ctrl+V in a text box pastes text as usual; a picture goes to the column the mouse is over.
                try { if (Keyboard.FocusedElement is TextBox && Clipboard.ContainsText()) return; } catch { return; }
                (Root.Get<Border>("PaneC").IsMouseOver ? Symbols : Basis).Paste(); e.Handled = true;
            };
            Root.Loaded += (s, e) => _name.Focus();
        }

        /// <summary>For the bench, which cannot answer a modal window.</summary>
        public static Action<SketchWindow> TestSketch;

        void OpenSketch(Attachment existing)
        {
            SymbolSketch sketch;
            try { sketch = existing == null ? new SymbolSketch { Name = Job.Name.Length > 0 ? Job.Name + " symbol" : "Symbol", TextTypes = Kept(TypesFile, new SymbolSketch().TextTypes), LineStyles = LineStyle.Clean(Kept(StylesFile, LineStyle.Defaults())) } : SymbolSketch.Load(_store.PathOf(Job, Slot.Symbols, existing)); }
            catch (Exception ex) { Log.Error("sketch", ex); if (Said != null) Said(ex.Message); return; }
            string why; var use = SymbolUse.Suggest(Job.BuiltInCategory, Job.Category, out why); if (existing == null) SymbolUse.Change(sketch, use);
            Func<string, string> path = f => { var a = Job.Symbols.FirstOrDefault(x => x.File == f); return a != null ? _store.PathOf(Job, Slot.Symbols, a) : System.IO.Path.Combine(_store.SlotFolder(Job, Slot.Basis), f); };
            var w = new SketchWindow(sketch, _settings, () => Job.Symbols.Concat(Job.Basis).ToList(), path, f => _store.Attach(Job, Slot.Symbols, f), why);
            var before = Job.Symbols.Count;
            if (TestSketch != null) TestSketch(w);
            else { var owner = Window.GetWindow(Root); if (owner != null) w.Window.Owner = owner; w.Window.ShowDialog(); }
            if (!w.Saved) { if (Job.Symbols.Count != before) Symbols.Reload(null); return; }
            try { Symbols.Reload(_store.SaveSketch(Job, sketch, existing)); Keep(TypesFile, sketch.TextTypes.Take(40).ToList()); Keep(StylesFile, sketch.LineStyles.Take(60).ToList()); }
            catch (Exception ex) { Log.Error("save sketch", ex); if (Said != null) Said("The sketch could not be saved: " + ex.Message); }
        }

        // Text types and line styles set up once are offered again in the next sketch.
        static string TypesFile { get { return System.IO.Path.Combine(AppInfo.Home, "revit_family_recipes_text_types.json"); } }
        static string StylesFile { get { return System.IO.Path.Combine(AppInfo.Home, "revit_family_recipes_line_styles.json"); } }
        static List<T> Kept<T>(string file, List<T> fallback) { try { if (System.IO.File.Exists(file)) { var l = Json.Read<List<T>>(System.IO.File.ReadAllText(file)); if (l != null && l.Count > 0 && l.All(x => x != null)) return l; } } catch (Exception ex) { Log.Error("kept styles", ex); } return fallback; }
        static void Keep<T>(string file, List<T> list) { try { JobStore.WriteSafely(file, Json.Write(list)); } catch (Exception ex) { Log.Error("keep styles", ex); } }

        void Touch() { if (Edited != null) Edited(); }
        public bool Dirty { get { return Job.InputKey() != _original; } }
        public void FocusName() { _name.Focus(); _name.SelectAll(); }

        void BuildCategories()
        {
            var panel = Root.Get<StackPanel>("CategoryPanel");
            foreach (var d in Disciplines.All)
            {
                var discipline = d;
                var icon = new Path { Data = Geometry.Parse(d.Icon), Width = 24, Height = 24, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Margin = new Thickness(0, 0, 10, 0) };
                icon.SetResourceReference(Shape.StrokeProperty, TradeKey(d.Trade));
                var label = Ui.Text(d.Name); label.FontWeight = FontWeights.SemiBold; label.TextWrapping = TextWrapping.NoWrap; label.TextTrimming = TextTrimming.CharacterEllipsis;
                var row = new DockPanel(); row.Children.Add(icon); row.Children.Add(label);
                var body = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 4) };
                var head = new ToggleButton { Content = row };
                head.SetResourceReference(FrameworkElement.StyleProperty, "DisciplineStyle");
                System.Windows.Automation.AutomationProperties.SetName(head, d.Name);
                head.Checked += (s, e) => { foreach (var h in _heads) if (h != head) h.IsChecked = false; body.Visibility = Visibility.Visible; };
                head.Unchecked += (s, e) => body.Visibility = Visibility.Collapsed;
                foreach (var c in d.Categories)
                {
                    var category = c;
                    var option = new RadioButton { Content = CategoryIcons.Label(c.Key, TradeKey(d.Trade)), Tag = c.Key, GroupName = "category" }; System.Windows.Automation.AutomationProperties.SetName(option, c.Key);
                    option.SetResourceReference(FrameworkElement.StyleProperty, "CategoryStyle");
                    option.Checked += (s, e) => { Job.Discipline = discipline.Name; Job.Category = category.Key; Job.BuiltInCategory = category.Value; ShowChosen(); Touch(); };
                    body.Children.Add(option);
                    if (Job.Discipline == d.Name && Job.BuiltInCategory == c.Value) { option.IsChecked = true; option.Loaded += (s, e) => option.BringIntoView(); }
                }
                _heads.Add(head); panel.Children.Add(head); panel.Children.Add(body);
                if (Job.Discipline == d.Name) head.IsChecked = true;
            }
            ShowChosen();
        }

        void ShowChosen() { _chosen.Text = Job.Category.Length == 0 ? "" : Job.Discipline + " / " + Job.Category; _chosen.ToolTip = _chosen.Text; }
        public static string TradeKey(string trade)
        { return trade == "mechanical" ? "MechanicalFill" : trade == "plumbing" ? "PlumbingFill" : trade == "electrical" ? "ElectricalFill" : "OtherFill"; }

        GridLength[] _widths;
        void Enlarge(AttachmentPane pane, bool big)
        {
            var cols = Root.ColumnDefinitions; var keep = pane == Basis ? 2 : 4;
            var panes = new[] { "PaneA", "SplitA", "PaneB", "SplitB", "PaneC" };
            if (big) _widths = cols.Select(c => c.Width).ToArray();
            for (var i = 0; i < 5; i++)
            {
                if (i % 2 == 0) { cols[i].MinWidth = big && i != keep ? 0 : (i == 0 ? 270 : 300); cols[i].Width = big ? new GridLength(i == keep ? 1 : 0, GridUnitType.Star) : _widths[i]; }
                Root.Get<FrameworkElement>(panes[i]).Visibility = big && i != keep ? Visibility.Collapsed : Visibility.Visible;
            }
            Root.Get<StackPanel>("NotesPanel").Visibility = big ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
