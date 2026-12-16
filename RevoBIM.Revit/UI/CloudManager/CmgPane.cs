using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.Tools.CloudManager;
using RevoBIM.Tools.CloudView;
using RevoBIM.UI.CloudView;

namespace RevoBIM.UI.CloudManager
{
    /// <summary>
    /// What the docked Cloud Manager looks like. No Revit types: it draws a <see cref="CmgSnap"/> and sends each press back as a
    /// word with its arguments (<see cref="Send"/>), so it can be drawn and checked outside Revit.
    /// </summary>
    public sealed class CmgPane
    {
        public readonly Border View = new Border();
        public Image Logo;
        /// <summary>(what was asked, its arguments). False when Revit could not take it.</summary>
        public Func<string, string[], bool> Send = (verb, args) => false;
        public Func<bool> AutoDark = () => true;

        private readonly StackPanel body = new StackPanel { Margin = new Thickness(10, 4, 8, 12) };
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 6, 10, 7) };
        private readonly TextBlock themeText = new TextBlock();
        private readonly HashSet<string> folded = new HashSet<string>();
        private readonly List<Border> bandRows = new List<Border>();
        private readonly HashSet<string> boxPicks = new HashSet<string>();

        private CmgSnap snap = new CmgSnap();
        private string themeMode;
        private string renaming;
        private bool scopeOpen, boxHeights = true;
        private int anchor = -1, dragTo = -1;
        private bool dragging, busy;

        public string Theme { get; private set; } = "dark";
        /// <summary>True while a name is being typed or storeys dragged: a refresh now would take it away.</summary>
        public bool Editing => renaming != null || dragging;

        public CmgPane()
        {
            string xaml = CvXaml.Window;
            int a = xaml.IndexOf("<Window.Resources>", StringComparison.Ordinal) + "<Window.Resources>".Length;
            int b = xaml.IndexOf("</Window.Resources>", StringComparison.Ordinal);
            View.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(
                "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
                + xaml.Substring(a, b - a) + "</ResourceDictionary>"));
            System.Windows.Documents.TextElement.SetFontFamily(View, new FontFamily("Segoe UI"));
            System.Windows.Documents.TextElement.SetFontSize(View, 12);
            View.SetResourceReference(Border.BackgroundProperty, "Body");

            themeMode = CvCore.Get(CvCore.LoadSettings(CmgCore.Tool), "theme", "follow");
            var root = new DockPanel();
            UIElement head = Header();
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            var foot = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = status };
            foot.SetResourceReference(Border.BackgroundProperty, "Bar");
            foot.SetResourceReference(Border.BorderBrushProperty, "Line");
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(foot);
            root.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = body,
            });
            View.Child = root;
            View.MouseLeftButtonUp += (s, e) => EndDrag();
            RefreshTheme();
            Status("Ready");
            Draw();
        }

        // ------------------------------------------------------------------ outside calls

        public void Show(CmgSnap s)
        {
            snap = s;
            if (s.Message.Length > 0) Status(s.Message, s.Bad ? "Red" : "Green");
            boxPicks.IntersectWith(s.ScopeBoxes);
            Draw();
        }

        public void Status(string text, string colour = "SubText")
        {
            status.Text = text;
            status.SetResourceReference(TextBlock.ForegroundProperty, colour);
        }

        public void Busy(bool on)
        {
            busy = on;
            body.IsEnabled = !on;
        }

        public void RefreshTheme()
        {
            Theme = CvCore.ResolveTheme(themeMode, AutoDark());
            foreach (var kv in CvCore.Palettes[Theme])
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(kv.Value));
                brush.Freeze();
                View.Resources[kv.Key] = brush;
            }
            themeText.Text = CvCore.ThemeLabel(themeMode);
        }

        // ------------------------------------------------------------------ small parts

        private void Ask(string verb, params string[] args)
        {
            if (busy) return;
            if (!Send(verb, args)) Status("Revit is busy: finish what it is doing and try again", "Orange");
        }

        private static TextBlock Text(string text, string colour = "Text", double size = 12, bool bold = false)
        {
            var t = new TextBlock
            {
                Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            t.SetResourceReference(TextBlock.ForegroundProperty, colour);
            return t;
        }

        private static TextBlock Note(string text, string colour = "SubText")
        {
            TextBlock t = Text(text, colour, 11.5);
            t.TextWrapping = TextWrapping.Wrap;
            t.Margin = new Thickness(2, 2, 2, 4);
            return t;
        }

        private Button Btn(string label, string tip, Action click, bool primary = false, bool on = true)
        {
            var b = new Button { Content = label, ToolTip = tip, Margin = new Thickness(0, 0, 4, 4), Padding = new Thickness(9, 4, 9, 4), IsEnabled = on };
            b.SetResourceReference(FrameworkElement.StyleProperty, "RbButton");
            if (primary)
            {
                b.SetResourceReference(Control.BackgroundProperty, "Green");
                b.SetResourceReference(Control.ForegroundProperty, "OnAccent");
                b.FontWeight = FontWeights.SemiBold;
            }
            ToolTipService.SetShowOnDisabled(b, true);
            b.Click += (s, e) =>
            {
                e.Handled = true;
                click();
            };
            return b;
        }

        private Button Icon(string path, string tip, Action click, string colour = "SubText", bool on = true)
        {
            var p = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(path), StrokeThickness = 1.5, Width = 16, Height = 16,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            };
            p.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, colour);
            var b = new Button { Content = p, ToolTip = tip, IsEnabled = on, Opacity = on ? 1 : 0.35 };
            b.SetResourceReference(FrameworkElement.StyleProperty, "RbIcon");
            b.Width = 25;
            b.Height = 24;
            b.Margin = new Thickness(0);
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            b.Click += (s, e) =>
            {
                e.Handled = true;
                click();
            };
            return b;
        }

        private const string Undo = "M3,6 L11,6 C15,6 15,13 11,13 L7,13 M6,3 L3,6 L6,9";
        private const string Redo = "M13,6 L5,6 C1,6 1,13 5,13 L9,13 M10,3 L13,6 L10,9";
        private const string Pen = "M3,13 L4,10 L11,3 L13,5 L6,12 Z";
        private const string Frame = "M2,5 L2,2 L5,2 M11,2 L14,2 L14,5 M14,11 L14,14 L11,14 M5,14 L2,14 L2,11";
        private const string Copy = "M5,5 L13,5 L13,13 L5,13 Z M3,11 L3,3 L11,3";
        private const string Bin = "M3,4 L13,4 M6,4 L6,2 L10,2 L10,4 M4,4 L5,14 L11,14 L12,4";
        private const string Disk = "M3,3 L11,3 L13,5 L13,13 L3,13 Z M6,3 L6,6 L10,6 L10,3 M5,13 L5,9 L11,9 L11,13";
        private const string Eye = "M1,8 C4,3 12,3 15,8 C12,13 4,13 1,8 M8,6 A2,2 0 1 1 7.99,6";
        private const string EyeOff = "M1,8 C4,3 12,3 15,8 C12,13 4,13 1,8 M3,14 L13,2";
        private const string Target = "M8,3 A5,5 0 1 1 7.99,3 M8,1 L8,5 M8,11 L8,15 M1,8 L5,8 M11,8 L15,8";
        private const string One = "M8,6 A2,2 0 1 1 7.99,6 M3,2 L2,2 L2,14 L3,14 M13,2 L14,2 L14,14 L13,14";

        private UIElement Header()
        {
            var bar = new DockPanel { Margin = new Thickness(10, 7, 8, 7) };
            Logo = new Image { Width = 22, Height = 22, Margin = new Thickness(0, 0, 8, 0) };
            try
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("RevoBIM.Resources.CloudManager.icon.png"))
                {
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.StreamSource = stream;
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.EndInit();
                    img.Freeze();
                    Logo.Source = img;
                }
            }
            catch (Exception)
            {
            }
            bar.Children.Add(Logo);
            var chip = new Button { Content = themeText, ToolTip = "Theme: Auto, Dark or Light", Padding = new Thickness(8, 2, 8, 2) };
            chip.SetResourceReference(FrameworkElement.StyleProperty, "RbButton");
            chip.Click += (s, e) =>
            {
                themeMode = CvCore.NextTheme(themeMode);
                SaveSetting("theme", themeMode);
                RefreshTheme();
            };
            DockPanel.SetDock(chip, Dock.Right);
            bar.Children.Add(chip);
            var words = new StackPanel { Orientation = Orientation.Horizontal };
            words.Children.Add(Text(CvCore.Title(CmgCore.Tool), "Text", 14, true));
            TextBlock version = Text("v" + CvCore.Version(CmgCore.Tool), "SubText", 11);
            version.Margin = new Thickness(7, 2, 0, 0);
            words.Children.Add(version);
            bar.Children.Add(words);
            var box = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
            box.SetResourceReference(Border.BackgroundProperty, "Bar");
            box.SetResourceReference(Border.BorderBrushProperty, "Line");
            return box;
        }

        private static void SaveSetting(string key, string value)
        {
            Dictionary<string, string> s = CvCore.LoadSettings(CmgCore.Tool);
            s[key] = value;
            CvCore.SaveSettings(CmgCore.Tool, s);
        }

        /// <summary>A heading that folds what is under it. Null when folded.</summary>
        private StackPanel Section(string title, string count = "")
        {
            bool shut = folded.Contains(title);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 12, 0, 5) };
            var arrow = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(shut ? "M2,1 L6,5 L2,9" : "M1,3 L5,7 L9,3"), StrokeThickness = 1.6, Width = 10, Height = 10, Margin = new Thickness(0, 1, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            arrow.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "SubText");
            row.Children.Add(arrow);
            row.Children.Add(Text(title, "Text", 12.5, true));
            if (count.Length > 0)
            {
                TextBlock c = Text(count, "SubText", 11.5);
                c.Margin = new Thickness(7, 1, 0, 0);
                row.Children.Add(c);
            }
            row.MouseLeftButtonDown += (s, e) =>
            {
                if (!folded.Remove(title)) folded.Add(title);
                Draw();
            };
            body.Children.Add(row);
            if (shut) return null;
            var inner = new StackPanel();
            body.Children.Add(inner);
            return inner;
        }

        /// <summary>A row of a list: name on the left, icons on the right, the whole of it a button.</summary>
        private Border Row(UIElement left, IEnumerable<UIElement> right, bool on, Action click, string tip)
        {
            var dock = new DockPanel { MinHeight = 26 };
            var icons = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (UIElement r in right) icons.Children.Add(r);
            DockPanel.SetDock(icons, Dock.Right);
            dock.Children.Add(icons);
            dock.Children.Add(left);
            var row = new Border
            {
                Child = dock, Padding = new Thickness(8, 0, 3, 0), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 3), ToolTip = tip, Cursor = click == null ? Cursors.Arrow : Cursors.Hand,
            };
            Paint(row, on);
            if (click != null)
            {
                row.MouseEnter += (s, e) => row.SetResourceReference(Border.BorderBrushProperty, "Blue");
                row.MouseLeave += (s, e) => Paint(row, on);
                row.MouseLeftButtonUp += (s, e) => click();
            }
            return row;
        }

        private static void Paint(Border row, bool on)
        {
            row.SetResourceReference(Border.BackgroundProperty, on ? "Select" : "Field");
            row.SetResourceReference(Border.BorderBrushProperty, on ? "Blue" : "Line");
        }

        private static WrapPanel Wrap(params UIElement[] items)
        {
            var w = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            foreach (UIElement i in items) w.Children.Add(i);
            return w;
        }

        // ------------------------------------------------------------------ drawing

        private void Draw()
        {
            body.Children.Clear();
            bandRows.Clear();
            if (!snap.HasProject)
            {
                body.Children.Add(Note("Open a project to manage its point clouds."));
                return;
            }
            if (snap.Clouds.Count == 0)
            {
                body.Children.Add(Note("This project has no point clouds. Link one with Insert > Point Cloud; clouds inside linked models are not listed."));
                return;
            }
            DrawShowing();
            DrawStoreys();
            DrawZones();
            DrawPresets();
            DrawClouds();
            DrawLooks();
            DrawTools();
        }

        private void DrawShowing()
        {
            string zone = snap.Records.Where(r => r.Id == snap.State.ZoneId).Select(r => r.Name).FirstOrDefault();
            int[] p = CmgCore.Picked(snap.Bands, snap.State);
            string storeys = p == null ? null : p[0] == p[1] ? snap.Bands[p[0]].Name : snap.Bands[p[0]].Name + " to " + snap.Bands[p[1]].Name;
            string words = snap.State.Empty ? "Whole cloud" : string.Join(", ", new[] { zone, storeys }.Where(x => x != null));
            var bar = new DockPanel();
            var icons = new StackPanel { Orientation = Orientation.Horizontal };
            icons.Children.Add(Icon(Undo, "Undo the last zone or storey change", () => Ask("undo"), "Text", snap.CanUndo));
            icons.Children.Add(Icon(Redo, "Redo", () => Ask("redo"), "Text", snap.CanRedo));
            Button whole = Btn("Show all", "Zone and storeys off: the whole cloud again", () => Ask("reset"), false, !snap.State.Empty);
            whole.Margin = new Thickness(4, 0, 0, 0);
            icons.Children.Add(whole);
            DockPanel.SetDock(icons, Dock.Right);
            bar.Children.Add(icons);
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(Text("Showing in every view", "SubText", 11));
            TextBlock now = Text(words, snap.State.Empty ? "Text" : "Blue", 13, true);
            now.ToolTip = words;
            now.TextWrapping = TextWrapping.Wrap;
            left.Children.Add(now);
            bar.Children.Add(left);
            var card = new Border { Child = bar, Padding = new Thickness(10, 7, 7, 7), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Margin = new Thickness(0, 6, 0, 0) };
            Paint(card, false);
            body.Children.Add(card);
            if (snap.State.Empty && snap.Last != null)
                body.Children.Add(Wrap(Btn("Show last zone again", "What was showing when this model was last used", () => Apply(snap.Last))));
            if (snap.CleanerSteps > 0)
                body.Children.Add(Note("Cloud Cleaner is also hiding points (" + snap.CleanerSteps + (snap.CleanerSteps == 1 ? " step)." : " steps)."), "Orange"));
            if (snap.Warning.Length > 0) body.Children.Add(Note(snap.Warning, "Orange"));
        }

        private void Apply(CmgState s) => Ask("apply", s.ZoneId, s.Bottom, s.Top);

        private void DrawStoreys()
        {
            StackPanel box = Section("Storeys");
            if (box == null) return;
            if (snap.Bands.Count == 0)
            {
                box.Children.Add(Note("This project has no levels."));
                return;
            }
            int[] p = CmgCore.Picked(snap.Bands, snap.State);
            for (int i = 0; i < snap.Bands.Count; i++) bandRows.Add(null);
            for (int i = snap.Bands.Count - 1; i >= 0; i--)
            {
                CmgBand band = snap.Bands[i];
                int at = i;
                bool on = p != null && i >= p[0] && i <= p[1];
                var dock = new DockPanel();
                TextBlock h = Text(band.HasCloud ? band.Height : "no cloud", "SubText", 11);
                DockPanel.SetDock(h, Dock.Right);
                dock.Children.Add(h);
                dock.Children.Add(Text(band.Name, band.HasCloud ? "Text" : "SubText"));
                var row = new Border { Child = dock, Padding = new Thickness(10, 4, 8, 4), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, -1), Cursor = Cursors.Hand };
                Paint(row, on);
                row.MouseLeftButtonDown += (s, e) =>
                {
                    if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0 || anchor < 0) anchor = at;
                    dragTo = at;
                    dragging = true;
                    Mark();
                };
                row.MouseEnter += (s, e) =>
                {
                    if (!dragging) return;
                    if (e.LeftButton != MouseButtonState.Pressed)
                    {
                        dragging = false;   // let go outside the pane
                        Draw();
                        return;
                    }
                    dragTo = at;
                    Mark();
                };
                bandRows[i] = row;
                box.Children.Add(row);
            }
            TextBlock note = Note("Click a storey, or drag across several. Shift+click extends; click a lone storey again to clear it.");
            note.Margin = new Thickness(2, 5, 2, 0);
            box.Children.Add(note);
        }

        private void Mark()
        {
            for (int i = 0; i < bandRows.Count; i++) Paint(bandRows[i], i >= Math.Min(anchor, dragTo) && i <= Math.Max(anchor, dragTo));
        }

        private void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            int[] p = CmgCore.Picked(snap.Bands, snap.State);
            CmgState s = CmgCore.WithBands(snap.State, snap.Bands, anchor, dragTo);
            if (p != null && p[0] == p[1] && anchor == p[0] && dragTo == p[0])
            {
                s.Bottom = "";
                s.Top = "";
            }
            if (s.Same(snap.State)) Draw();
            else Apply(s);
        }

        /// <summary>The name, or a box to type a new one into.</summary>
        private UIElement Name(CmgRecord r)
        {
            if (renaming != r.Id)
            {
                return Text(r.Name);
            }
            var t = new TextBox { Text = r.Name, Width = double.NaN, Height = 23, Margin = new Thickness(0, 1, 6, 1) };
            Action<bool> end = keep =>
            {
                if (renaming != r.Id) return;
                renaming = null;
                string name = t.Text.Trim();
                if (keep && name.Length > 0 && name != r.Name) Ask("rename", r.Id, name);
                else Draw();
            };
            t.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter && e.Key != Key.Escape) return;
                e.Handled = true;
                end(e.Key == Key.Enter);
            };
            t.LostKeyboardFocus += (s, e) => end(true);
            t.Loaded += (s, e) =>
            {
                t.Focus();
                t.SelectAll();
            };
            return t;
        }

        private Button RenameIcon(CmgRecord r) => Icon(Pen, "Rename", () =>
        {
            renaming = r.Id;
            Draw();
        });

        private void DrawZones()
        {
            List<CmgRecord> zones = snap.Of(CmgRecord.Zone).ToList();
            StackPanel box = Section("Zones", zones.Count > 0 ? zones.Count.ToString(CultureInfo.InvariantCulture) : "");
            if (box == null) return;
            foreach (CmgRecord z in zones)
            {
                bool on = z.Id == snap.State.ZoneId;
                string id = z.Id;
                Action click = renaming == id ? (Action)null : () =>
                {
                    CmgState s = snap.State.Copy();
                    s.ZoneId = on ? "" : id;
                    Apply(s);
                };
                box.Children.Add(Row(Name(z), new UIElement[]
                {
                    RenameIcon(z),
                    Icon(Frame, "Redraw: drag a new box for this zone in the open view", () => Ask("draw", id)),
                    Icon(Copy, "Duplicate", () => Ask("duplicate", id)),
                    Icon(Bin, "Delete", () => Ask("delete", id)),
                }, on, click, (on ? "Showing. Click to turn it off" : "Click to show only this zone") + (z.From.Length > 0 ? "\n" + z.From : "")));
            }
            if (zones.Count == 0) box.Children.Add(Note("A zone is a part of the building you can show on its own. Zones are saved in the model for the whole team."));
            box.Children.Add(Wrap(
                Btn("Draw box", "Drag a rectangle in a plan, section, elevation or orthographic 3D view", () => Ask("draw", ""), true),
                Btn("Click corners", "Click round an area in a plan, for a building at an angle. Inward corners are straightened.", () => Ask("click")),
                Btn("From selection", "A zone for each selected room or space, or one round the selected elements", () => Ask("selection")),
                Btn("Scope boxes", snap.ScopeBoxes.Count == 0 ? "This project has no scope boxes" : "A zone for each scope box you tick", () =>
                {
                    scopeOpen = !scopeOpen;
                    Draw();
                }, false, snap.ScopeBoxes.Count > 0)));
            if (scopeOpen && snap.ScopeBoxes.Count > 0) box.Children.Add(ScopeList());
        }

        private UIElement ScopeList()
        {
            var list = new StackPanel();
            Button make = null;
            foreach (string name in snap.ScopeBoxes)
            {
                string n = name;
                var tick = new CheckBox { Content = n, IsChecked = boxPicks.Contains(n), Margin = new Thickness(0, 3, 0, 3) };
                tick.Click += (s, e) =>
                {
                    if (tick.IsChecked == true) boxPicks.Add(n);
                    else boxPicks.Remove(n);
                    make.IsEnabled = boxPicks.Count > 0;
                };
                list.Children.Add(tick);
            }
            var heights = new CheckBox { Content = "Keep to the box's height", IsChecked = boxHeights, Margin = new Thickness(0, 0, 8, 4), ToolTip = "Off: the zone runs the full height of the cloud" };
            heights.Click += (s, e) => boxHeights = heights.IsChecked == true;
            make = Btn("Make zones", "One zone for each ticked scope box", () =>
            {
                string[] args = new[] { boxHeights ? "1" : "0" }.Concat(boxPicks).ToArray();
                scopeOpen = false;
                boxPicks.Clear();
                Ask("scope", args);
            }, true, boxPicks.Count > 0);
            Button all = Btn("Tick all", "Tick every scope box", () =>
            {
                boxPicks.UnionWith(snap.ScopeBoxes);
                Draw();
            });
            var inner = new StackPanel();
            inner.Children.Add(new ScrollViewer { MaxHeight = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list, Margin = new Thickness(0, 0, 0, 6) });
            inner.Children.Add(Wrap(heights, all, make));
            var card = new Border { Child = inner, Padding = new Thickness(9, 6, 6, 4), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Margin = new Thickness(0, 2, 0, 0) };
            Paint(card, false);
            return card;
        }

        private void DrawPresets()
        {
            List<CmgRecord> presets = snap.Of(CmgRecord.Preset).ToList();
            StackPanel box = Section("Presets", presets.Count > 0 ? presets.Count.ToString(CultureInfo.InvariantCulture) : "");
            if (box == null) return;
            foreach (CmgRecord r in presets)
            {
                string id = r.Id;
                box.Children.Add(Row(Name(r), new UIElement[]
                {
                    RenameIcon(r),
                    Icon(Disk, "Update this preset to what is showing now", () => Ask("preset", id), "SubText", !snap.State.Empty),
                    Icon(Bin, "Delete", () => Ask("delete", id)),
                }, !snap.State.Empty && r.State.Same(snap.State), renaming == id ? (Action)null : () => Apply(r.State), "Show this zone and these storeys"));
            }
            box.Children.Add(Wrap(Btn("Save as preset", "Save the zone and storeys showing now, for the whole team", () => Ask("preset", ""), false, !snap.State.Empty)));
        }

        private void DrawClouds()
        {
            StackPanel box = Section("Clouds in this view", snap.View);
            if (box == null) return;
            if (!snap.CanShow)
            {
                box.Children.Add(Note("This view cannot show point clouds. Open a plan, section, elevation or 3D view."));
                return;
            }
            foreach (CmgCloud c in snap.Clouds)
            {
                string id = c.Id.ToString(CultureInfo.InvariantCulture);
                bool hidden = c.Hidden;
                box.Children.Add(Row(Text(c.Name, hidden ? "SubText" : "Text"), new UIElement[]
                {
                    Icon(One, "Show only this cloud", () => Ask("only", id)),
                    Icon(Target, "Select and zoom to it", () => Ask("zoom", id)),
                    Icon(hidden ? EyeOff : Eye, hidden ? "Show" : "Hide", () => Ask("show", id, hidden ? "1" : "0"), hidden ? "SubText" : "Blue", hidden || c.CanHide),
                }, false, null, c.Name));
            }
            if (snap.Clouds.Count > 1)
                box.Children.Add(Wrap(Btn("Show all clouds", "In this view", () => Ask("showall", "1")), Btn("Hide all clouds", "In this view", () => Ask("showall", "0"))));

            TextBlock colour = Text("Colour", "SubText", 11.5);
            colour.Margin = new Thickness(2, 6, 0, 3);
            box.Children.Add(colour);
            var modes = new WrapPanel();
            foreach (string mode in new[] { "NoOverride", CmgCore.Scans, "Elevation", "Intensity", "Normals", "FixedColor" })
            {
                string m = mode;
                var chip = new RadioButton { Content = CmgCore.ModeLabel(m), IsChecked = snap.Mode == m, Margin = new Thickness(0, 0, 4, 4), GroupName = "CmgMode" };
                chip.SetResourceReference(FrameworkElement.StyleProperty, "RbToggle");
                chip.Click += (s, e) => Ask("mode", m);
                modes.Children.Add(chip);
            }
            box.Children.Add(modes);

            var half = new CheckBox { Content = "Halftone", IsChecked = snap.Halftone, Margin = new Thickness(2, 2, 14, 4) };
            half.Click += (s, e) => Ask("graphics", half.IsChecked == true ? "1" : "0", snap.Weight.ToString(CultureInfo.InvariantCulture));
            TextBlock size = Text("Point size", "SubText");
            size.Margin = new Thickness(0, 0, 3, 4);
            Action<int> weight = w => Ask("graphics", snap.Halftone ? "1" : "0", w.ToString(CultureInfo.InvariantCulture));
            TextBlock value = Text(snap.Weight == 0 ? "Normal" : snap.Weight.ToString(CultureInfo.InvariantCulture));
            value.MinWidth = 44;
            value.TextAlignment = TextAlignment.Center;
            value.Margin = new Thickness(0, 0, 0, 4);
            box.Children.Add(Wrap(half, size,
                Icon("M3,8 L13,8", "Smaller", () => weight(snap.Weight - 1), "Text", snap.Weight > 0), value,
                Icon("M3,8 L13,8 M8,3 L8,13", "Larger", () => weight(snap.Weight + 1), "Text", snap.Weight < CmgCore.MaxWeight)));
        }

        private void DrawLooks()
        {
            List<CmgRecord> looks = snap.Of(CmgRecord.Look).ToList();
            StackPanel box = Section("Looks", looks.Count > 0 ? looks.Count.ToString(CultureInfo.InvariantCulture) : "");
            if (box == null) return;
            foreach (CmgRecord r in looks)
            {
                string id = r.Id;
                box.Children.Add(Row(Name(r), new UIElement[]
                {
                    RenameIcon(r),
                    Icon(Disk, "Update this look from the open view", () => Ask("look", id), "SubText", snap.CanShow),
                    Icon(Bin, "Delete", () => Ask("delete", id)),
                }, false, renaming == id || !snap.CanShow ? (Action)null : () => Ask("applylook", id), "Use on the open view"));
            }
            box.Children.Add(Wrap(Btn("Save this view's look", "Colour, halftone, point size and which clouds are hidden, to use in other views", () => Ask("look", ""), false, snap.CanShow)));
        }

        private void DrawTools()
        {
            StackPanel box = Section("Work in this area");
            if (box != null)
            {
                box.Children.Add(Wrap(
                    Btn("Click to RVT", "Model from the scan: only the points showing are used for the box you drag", () => Ask("convert")),
                    Btn("Check model", "Select the modelled elements in this area and open Cloud Deviation with them", () => Ask("check")),
                    Btn("Cloud Cleaner", "Cut away clutter as well, without losing the zone", () => Ask("cleaner"))));
            }
            var tick = new CheckBox
            {
                Content = "Put the zone back when a model opens", Margin = new Thickness(2, 12, 0, 0),
                IsChecked = CvCore.Get(CvCore.LoadSettings(CmgCore.Tool), "reapply", "on") == "on",
                ToolTip = "Revit does not save what part of a cloud is showing. With this on, your last zone and storeys come back by themselves.",
            };
            tick.Click += (s, e) => SaveSetting("reapply", tick.IsChecked == true ? "on" : "off");
            body.Children.Add(tick);
        }
    }
}
