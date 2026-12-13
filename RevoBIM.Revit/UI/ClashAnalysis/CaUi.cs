using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.ClashAnalysis;

using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Grid = System.Windows.Controls.Grid;

namespace RevoBIM.UI.ClashAnalysis
{
    /// <summary>XAML loading, palettes and Revit's canvas theme (the file and theme parts of ca_ui.py).</summary>
    internal static class CaXaml
    {
        private const string Prefix = "RevoBIM.UI.ClashAnalysis.Layouts.";

        public static Window Load(string file)
        {
            Window window = XamlLoader.Load<Window>(Prefix + file, new Dictionary<string, Action<object, EventArgs>>());
            Dress(window);
            return window;
        }

        /// <summary>The theme dictionary under a window's (or a menu's) own resources.</summary>
        public static void Dress(FrameworkElement target)
        {
            var theme = XamlReader.Parse(XamlLoader.ReadResource(Prefix + "Theme.xaml")) as ResourceDictionary;
            if (theme != null) target.Resources.MergedDictionaries.Add(theme);
        }

        public static void ApplyPalette(FrameworkElement target, string name)
        {
            foreach (KeyValuePair<string, string> entry in CaCore.PaletteFor(name))
            {
                try
                {
                    var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(entry.Value));
                    brush.Freeze();
                    target.Resources[entry.Key] = brush;
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>Revit's canvas theme: true dark, false light, null when it cannot be read.</summary>
        public static bool? CanvasDark()
        {
            bool? system = RevoBIM.Helpers.SystemTheme.IsDark();
            if (system != null) return system;
            try { return RevitCompat.CanvasTheme() == UITheme.Dark; } catch (Exception) { return null; }
        }

        public static void WorkArea(Window window, out double left, out double top, out double width, out double height)
        {
            double right, bottom;
            RevoChrome.WorkArea(window, out left, out top, out right, out bottom);
            width = right - left;
            height = bottom - top;
        }

        public static DispatcherTimer Timer(int ms, Action onTick)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, a) => onTick();
            return timer;
        }
    }

    /// <summary>
    /// Shrink to taskbar (port of ca_drawer.WindowDrawer and ca_core.DrawerMachine): the window slides down to just its header,
    /// floating above the bottom of the work area, and back. One per window, main window and prompts alike.
    /// </summary>
    internal sealed class CaWindowDrawer
    {
        private const double Gap = 8.0;
        private readonly Window window;
        private readonly FrameworkElement header, root, grips;
        private readonly Button button;
        private readonly Action<bool> onChange;
        private double savedMin;
        private double[] saved;       // top, height before parking
        private double parkedTop;
        private DispatcherTimer timer;
        private int frame;
        private double[] start, end;
        private bool parking;

        public bool Parked { get; private set; }
        public bool Sliding { get; private set; }

        public CaWindowDrawer(Window window, FrameworkElement header, FrameworkElement root, Button button, FrameworkElement grips, Action<bool> onChange = null)
        {
            this.window = window;
            this.header = header;
            this.root = root;
            this.button = button;
            this.grips = grips;
            this.onChange = onChange;
            savedMin = window.MinHeight;
            if (button != null) button.Click += (s, a) => Toggle();
        }

        private double HeaderHeight()
        {
            try { return header.ActualHeight + 2.0; } catch (Exception) { return 44.0; }
        }

        public bool Toggle()
        {
            if (Sliding) return false;
            if (Parked) Reopen();
            else Park();
            return true;
        }

        public void Park()
        {
            if (Sliding || Parked) return;
            double h = HeaderHeight();
            saved = new[] { window.Top, window.ActualHeight };
            double wl, wt, ww, wh;
            CaXaml.WorkArea(window, out wl, out wt, out ww, out wh);
            parkedTop = wt + wh - h - Gap;
            Begin(new[] { window.Top, window.ActualHeight }, new[] { parkedTop, h }, true);
        }

        public void Reopen()
        {
            if (Sliding || !Parked) return;
            double h = HeaderHeight();
            double wl, wt, ww, wh;
            CaXaml.WorkArea(window, out wl, out wt, out ww, out wh);
            // if the bar has not been moved the window goes back where it was; if it has, it opens upward from the bar
            double top = Math.Abs(window.Top - parkedTop) < 1.0 ? saved[0] : window.Top + h - saved[1];
            double height = saved[1];
            if (top < wt) top = wt;
            if (top + height > wt + wh) top = Math.Max(wt, wt + wh - height);
            Begin(new[] { window.Top, window.ActualHeight }, new[] { top, height }, false);
        }

        private void Begin(double[] from, double[] to, bool park)
        {
            Sliding = true;
            parking = park;
            start = from;
            end = to;
            frame = 0;
            try
            {
                if (park)
                {
                    savedMin = window.MinHeight;
                    window.MinHeight = 0;
                    window.SizeToContent = SizeToContent.Manual;
                    // pin the body so the grid is not re-measured every frame
                    root.Height = root.ActualHeight;
                    root.VerticalAlignment = VerticalAlignment.Top;
                    if (grips != null) grips.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                timer = CaXaml.Timer(CaCore.DrawerTickMs, Tick);
                timer.Start();
            }
            catch (Exception)
            {
                Land();
            }
        }

        private void Tick()
        {
            try
            {
                frame++;
                if (frame >= CaCore.DrawerFrames)
                {
                    Land();
                    return;
                }
                double t = CaCore.Ease((double)frame / CaCore.DrawerFrames);
                window.Top = start[0] + (end[0] - start[0]) * t;
                window.Height = Math.Max(1.0, start[1] + (end[1] - start[1]) * t);
            }
            catch (Exception)
            {
                Land();
            }
        }

        private void Land()
        {
            try { timer?.Stop(); } catch (Exception) { }
            timer = null;
            try
            {
                window.Top = end[0];
                window.Height = Math.Max(1.0, end[1]);
            }
            catch (Exception)
            {
            }
            Parked = parking;
            Sliding = false;
            try
            {
                if (Parked) button.Tag = "shrunk";
                else
                {
                    button.Tag = null;
                    root.Height = double.NaN;
                    root.VerticalAlignment = VerticalAlignment.Stretch;
                    window.MinHeight = savedMin;
                    if (grips != null) grips.Visibility = Visibility.Visible;
                }
            }
            catch (Exception)
            {
            }
            onChange?.Invoke(Parked);
        }

        /// <summary>Ctrl+Shift+H toggles; while parked Escape, Enter and F11 reopen instead of doing what they do on an open window.</summary>
        public bool HandleKey(KeyEventArgs args)
        {
            if (args.Key == Key.H && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                Toggle();
                args.Handled = true;
                return true;
            }
            if (Parked && (args.Key == Key.Escape || args.Key == Key.Enter || args.Key == Key.F11))
            {
                Reopen();
                args.Handled = true;
                return true;
            }
            return false;
        }
    }

    /// <summary>A collapsible section with the same slide as the window (ca_drawer.SectionDrawer and ca_core.SectionMachine).</summary>
    internal sealed class CaSectionDrawer
    {
        private readonly FrameworkElement body;
        private readonly RowDefinition row;
        private readonly Action<bool> onChange;
        private readonly RotateTransform turn = new RotateTransform();
        private DispatcherTimer timer;
        private int frame;
        private double start, end;

        public bool IsOpen { get; private set; }
        public bool Sliding { get; private set; }

        public CaSectionDrawer(FrameworkElement body, UIElement chevron, RowDefinition row, bool isOpen, Action<bool> onChange)
        {
            this.body = body;
            this.row = row;
            this.onChange = onChange;
            try { chevron.RenderTransform = turn; } catch (Exception) { }
            IsOpen = isOpen;
            Land(isOpen, true);
        }

        private void Row(bool star)
        {
            if (row != null) row.Height = star ? new GridLength(1.0, GridUnitType.Star) : GridLength.Auto;
        }

        public bool Toggle() { return SetOpen(!IsOpen); }

        public bool SetOpen(bool want)
        {
            if (Sliding || want == IsOpen) return false;
            IsOpen = want;
            Sliding = true;
            frame = 0;
            try
            {
                start = body.Visibility != Visibility.Visible ? 0.0 : body.ActualHeight;
                if (want)
                {
                    // lay the section out fully open, read its height, and slide from wherever it is now
                    Row(true);
                    body.Visibility = Visibility.Visible;
                    body.Height = double.NaN;
                    body.UpdateLayout();
                    end = body.ActualHeight;
                }
                else end = 0.0;
                Row(false);
                body.Visibility = Visibility.Visible;
                body.Height = Math.Max(0.0, start);
                turn.Angle = CaCore.ChevronAngle(want, 0.0);
            }
            catch (Exception)
            {
                Finish();
                return true;
            }
            if (Math.Abs(end - start) < 1.0)
            {
                Finish();
                return true;
            }
            try
            {
                timer = CaXaml.Timer(CaCore.DrawerTickMs, Tick);
                timer.Start();
            }
            catch (Exception)
            {
                Finish();
            }
            return true;
        }

        private void Tick()
        {
            try
            {
                frame++;
                if (frame >= CaCore.DrawerFrames)
                {
                    Finish();
                    return;
                }
                double t = (double)frame / CaCore.DrawerFrames;
                body.Height = Math.Max(0.0, start + (end - start) * CaCore.Ease(t));
                turn.Angle = CaCore.ChevronAngle(IsOpen, t);
            }
            catch (Exception)
            {
                Finish();
            }
        }

        private void Finish()
        {
            try { timer?.Stop(); } catch (Exception) { }
            timer = null;
            Sliding = false;
            Land(IsOpen, false);
        }

        private void Land(bool isOpen, bool quiet)
        {
            body.Height = double.NaN;
            body.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
            Row(isOpen);
            turn.Angle = isOpen ? CaCore.ChevronOpen : CaCore.ChevronShut;
            if (!quiet)
            {
                try { onChange?.Invoke(isOpen); } catch (Exception) { }
            }
        }
    }

    /// <summary>
    /// The ExternalEvent runner (ca_ui.Runner): queues work for Revit's API context. A Pending answer from Raise() means an earlier
    /// request is still waiting, so the job stays queued; only a refused job is taken back off.
    /// </summary>
    internal sealed class CaRunner : IExternalEventHandler
    {
        private readonly List<Tuple<Func<UIApplication, object>, Action<object, string>>> jobs = new List<Tuple<Func<UIApplication, object>, Action<object, string>>>();
        public ExternalEvent Event;
        public Action<string> Log = s => { };

        public void Execute(UIApplication uiapp)
        {
            var batch = jobs.ToList();
            jobs.Clear();
            foreach (var job in batch)
            {
                object result = null;
                string error = null;
                try { result = job.Item1(uiapp); }
                catch (Exception ex) { error = ex.ToString(); }
                try { job.Item2(result, error); }
                catch (Exception ex) { Log("callback failed: " + ex); }
            }
        }

        public string GetName() { return "RevoBIM Clash Analysis"; }

        public bool Submit(Func<UIApplication, object> work, Action<object, string> done)
        {
            var job = Tuple.Create(work, done);
            jobs.Add(job);
            ExternalEventRequest status;
            try { status = Event.Raise(); } catch (Exception) { status = ExternalEventRequest.Denied; }
            if (status == ExternalEventRequest.Accepted || status == ExternalEventRequest.Pending) return true;
            jobs.Remove(job);
            Log("ExternalEvent refused: " + status);
            return false;
        }
    }

    /// <summary>DataTable bound through DefaultView, read only (the table helpers of ca_ui.py).</summary>
    internal static class CaTable
    {
        /// <summary>A column: key, header, kind ('s' text, 'i' int, 'blob' review status), star weight, minimum width.</summary>
        public sealed class Col
        {
            public string Key, Header, Kind;
            public double Weight, MinWidth;
            public Col(string key, string header, string kind, double weight, double minWidth) { Key = key; Header = header; Kind = kind; Weight = weight; MinWidth = minWidth; }
        }

        // the review blob is coloured from the palette by the number in the column (0 not reviewed, 1 reviewed, 2 OK)
        private const string BlobTemplate =
            "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" +
            "<Ellipse x:Name=\"Blob\" Width=\"12\" Height=\"12\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" Fill=\"{DynamicResource Red}\" ToolTip=\"Not reviewed\"/>" +
            "<DataTemplate.Triggers>" +
            "<DataTrigger Binding=\"{Binding KEY}\" Value=\"1\"><Setter TargetName=\"Blob\" Property=\"Fill\" Value=\"{DynamicResource Orange}\"/>" +
            "<Setter TargetName=\"Blob\" Property=\"ToolTip\" Value=\"Reviewed\"/></DataTrigger>" +
            "<DataTrigger Binding=\"{Binding KEY}\" Value=\"2\"><Setter TargetName=\"Blob\" Property=\"Fill\" Value=\"{DynamicResource Green}\"/>" +
            "<Setter TargetName=\"Blob\" Property=\"ToolTip\" Value=\"OK\"/></DataTrigger>" +
            "</DataTemplate.Triggers></DataTemplate>";

        public static DataTable Make(Col[] cols)
        {
            var table = new DataTable();
            foreach (Col c in cols) table.Columns.Add(c.Key, c.Kind == "s" ? typeof(string) : typeof(int));
            table.Columns.Add("idx", typeof(int));
            table.Columns.Add("search", typeof(string));
            return table;
        }

        public static void Setup(DataGrid grid, Col[] cols, DataTable table)
        {
            grid.Columns.Clear();
            foreach (Col c in cols)
            {
                DataGridColumn col;
                if (c.Kind == "blob")
                    col = new DataGridTemplateColumn
                    {
                        Header = c.Header, CellTemplate = (DataTemplate)XamlReader.Parse(BlobTemplate.Replace("KEY", c.Key)), SortMemberPath = c.Key,
                    };
                else col = new DataGridTextColumn { Header = c.Header, Binding = new Binding(c.Key), SortMemberPath = c.Key };
                col.Width = new DataGridLength(c.Weight, DataGridLengthUnitType.Star);
                col.MinWidth = c.MinWidth;
                grid.Columns.Add(col);
            }
            grid.ItemsSource = table.DefaultView;
        }

        /// <summary>rows: value lists matching the columns, then idx, then search.</summary>
        public static void Fill(DataTable table, IEnumerable<object[]> rows)
        {
            table.BeginLoadData();
            table.Rows.Clear();
            foreach (object[] values in rows) table.Rows.Add(values);
            table.EndLoadData();
        }

        public static string SearchText(IEnumerable<object> values)
        {
            return string.Join(" ", values.Select(v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture))).ToLowerInvariant();
        }

        public static List<int> SelectedIndexes(DataGrid grid)
        {
            var output = new List<int>();
            try
            {
                foreach (object item in grid.SelectedItems)
                {
                    var row = item as DataRowView;
                    if (row != null) output.Add((int)row["idx"]);
                }
            }
            catch (Exception)
            {
            }
            return output;
        }
    }

    /// <summary>Every dialog takes its owner here: centred on it, unless the owner is parked as a bar at the bottom of the screen.</summary>
    internal static class CaOwn
    {
        public static void Dialog(Window dialog, Window owner, CaWindowDrawer ownerDrawer)
        {
            try { dialog.Owner = owner; } catch (Exception) { }
            dialog.WindowStartupLocation = ownerDrawer != null && ownerDrawer.Parked ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        }

        /// <summary>A modal dialog shrunk alone would leave its owner over Revit: shrinking it takes the owner too, and reopening brings it back.</summary>
        public static Action<bool> FollowOwner(CaWindowDrawer ownerDrawer, Func<bool> getParkedOwner, Action<bool> setParkedOwner)
        {
            return parked =>
            {
                if (ownerDrawer == null) return;
                if (parked && !ownerDrawer.Parked)
                {
                    ownerDrawer.Park();
                    setParkedOwner(true);
                }
                else if (!parked && getParkedOwner() && ownerDrawer.Parked)
                {
                    ownerDrawer.Reopen();
                    setParkedOwner(false);
                }
            };
        }
    }

    /// <summary>Every question and report goes through this themed window (ca_ui.Prompt). Show() returns the key of the button pressed.</summary>
    internal sealed class CaPrompt
    {
        private readonly Window window;
        private readonly TextBox input;
        private readonly CaWindowDrawer drawer;
        private readonly CaWindowDrawer ownerDrawer;
        private bool parkedOwner;
        private string result;

        public string Value { get { return input.Text ?? ""; } }

        /// <summary>buttons: (label, key, style); the last is the default (Enter in the text box).</summary>
        public CaPrompt(Window owner, CaWindowDrawer ownerDrawer, string theme, string title, string message, IList<string[]> buttons, string text = null)
        {
            this.ownerDrawer = ownerDrawer;
            window = CaXaml.Load("Prompt.xaml");
            CaXaml.ApplyPalette(window, theme);
            ((TextBlock)window.FindName("TitleText")).Text = title;
            ((TextBlock)window.FindName("MessageText")).Text = message;
            ((TextBlock)window.FindName("VersionText")).Text = "v" + CaCore.Version;
            input = (TextBox)window.FindName("InputBox");
            string defaultKey = buttons.Count > 0 ? buttons[buttons.Count - 1][1] : null;
            if (text != null)
            {
                input.Visibility = Visibility.Visible;
                input.Text = text;
                input.KeyDown += (s, a) =>
                {
                    if (a.Key == Key.Enter && !drawer.Parked)
                    {
                        a.Handled = true;
                        result = defaultKey;
                        window.Close();
                    }
                };
                window.Loaded += (s, a) =>
                {
                    input.Focus();
                    input.SelectAll();
                };
            }
            var panel = (StackPanel)window.FindName("ButtonPanel");
            foreach (string[] b in buttons)
            {
                var btn = new Button { Content = b[0], MinWidth = 86, Tag = b[1] };
                btn.SetResourceReference(FrameworkElement.StyleProperty, b[2]);
                btn.Click += (s, a) =>
                {
                    result = (string)((Button)s).Tag;
                    window.Close();
                };
                panel.Children.Add(btn);
            }
            ((Button)window.FindName("CloseBtn")).Click += (s, a) => window.Close();
            var header = (FrameworkElement)window.FindName("HeaderBar");
            drawer = new CaWindowDrawer(window, header, (FrameworkElement)window.FindName("RootGrid"), (Button)window.FindName("ShrinkBtn"), null,
                                        CaOwn.FollowOwner(ownerDrawer, () => parkedOwner, v => parkedOwner = v));
            header.MouseLeftButtonDown += (s, a) =>
            {
                if (a.ClickCount == 2 && drawer.Parked)
                {
                    drawer.Reopen();
                    return;
                }
                try { window.DragMove(); } catch (Exception) { }
            };
            window.PreviewKeyDown += (s, a) => drawer.HandleKey(a);
            window.Closed += (s, a) =>
            {
                if (parkedOwner && ownerDrawer != null && ownerDrawer.Parked)
                {
                    ownerDrawer.Reopen();
                    parkedOwner = false;
                }
            };
            CaOwn.Dialog(window, owner, ownerDrawer);
        }

        public string Show()
        {
            window.ShowDialog();
            return result;
        }
    }

    /// <summary>Pick the floor plan to isolate clash spheres in (ca_ui.ViewPicker). Show() returns ('open', id), ('current', null) or null.</summary>
    internal sealed class CaViewPicker
    {
        private static readonly CaTable.Col[] ViewCols =
        {
            new CaTable.Col("name", "Floor plan", "s", 1.3, 160), new CaTable.Col("lv", "Level", "s", 0.7, 90), new CaTable.Col("kind", "Type", "s", 0.45, 70),
        };

        private readonly Window window;
        private readonly CaIsolateInfo info;
        private readonly DataTable table = CaTable.Make(ViewCols);
        private readonly DataGrid grid;
        private readonly TextBox search;
        private readonly CheckBox onLevel;
        private readonly Button openBtn;
        private readonly CaWindowDrawer drawer;
        private List<CaCore.PlanView> rows = new List<CaCore.PlanView>();
        private bool parkedOwner;
        private Tuple<string, Autodesk.Revit.DB.ElementId> result;

        public CaViewPicker(Window owner, CaWindowDrawer ownerDrawer, string theme, CaIsolateInfo info)
        {
            this.info = info;
            window = CaXaml.Load("ViewPicker.xaml");
            CaXaml.ApplyPalette(window, theme);
            ((TextBlock)window.FindName("VersionText")).Text = "v" + CaCore.Version;
            string level = info.LevelName.Length > 0 ? info.LevelName : "(no level)";
            ((TextBlock)window.FindName("TitleText")).Text = "Isolate Clash Sphere - pick a floor plan";
            ((TextBlock)window.FindName("MessageText")).Text = "The clash spheres are on level \"" + level + "\", but the active view (\"" + info.ActiveName +
                                                               "\") is not a floor plan on that level. Pick the plan to open and isolate them in.";
            onLevel = (CheckBox)window.FindName("OnLevelChk");
            onLevel.Content = "Only plans on \"" + level + "\"";
            onLevel.IsEnabled = info.LevelKey != null;
            if (info.LevelKey == null) onLevel.IsChecked = false;
            grid = (DataGrid)window.FindName("ViewGrid");
            search = (TextBox)window.FindName("ViewSearch");
            openBtn = (Button)window.FindName("OpenBtn");
            CaTable.Setup(grid, ViewCols, table);
            search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => Fill());
            onLevel.Click += (s, a) => Fill();
            grid.MouseDoubleClick += (s, a) => Open();
            openBtn.Click += (s, a) => Open();
            ((Button)window.FindName("CurrentBtn")).Click += (s, a) =>
            {
                result = Tuple.Create("current", (Autodesk.Revit.DB.ElementId)null);
                window.Close();
            };
            ((Button)window.FindName("CancelBtn")).Click += (s, a) => window.Close();
            ((Button)window.FindName("CloseBtn")).Click += (s, a) => window.Close();
            var header = (FrameworkElement)window.FindName("HeaderBar");
            drawer = new CaWindowDrawer(window, header, (FrameworkElement)window.FindName("RootGrid"), (Button)window.FindName("ShrinkBtn"), null,
                                        CaOwn.FollowOwner(ownerDrawer, () => parkedOwner, v => parkedOwner = v));
            header.MouseLeftButtonDown += (s, a) =>
            {
                if (a.ClickCount == 2 && drawer.Parked)
                {
                    drawer.Reopen();
                    return;
                }
                try { window.DragMove(); } catch (Exception) { }
            };
            window.PreviewKeyDown += (s, a) =>
            {
                if (a.Key == Key.Enter && !drawer.Parked)
                {
                    a.Handled = true;
                    Open();
                    return;
                }
                drawer.HandleKey(a);
            };
            window.Closed += (s, a) =>
            {
                if (parkedOwner && ownerDrawer != null && ownerDrawer.Parked)
                {
                    ownerDrawer.Reopen();
                    parkedOwner = false;
                }
            };
            window.Loaded += (s, a) => search.Focus();
            CaOwn.Dialog(window, owner, ownerDrawer);
            Fill();
        }

        private void Fill()
        {
            rows = CaCore.PlanChoices(info.Views, search.Text, info.LevelKey, onLevel.IsChecked == true);
            CaTable.Fill(table, rows.Select((v, i) => new object[] { v.Name, v.Level, v.Kind, i, CaTable.SearchText(new object[] { v.Name, v.Level, v.Kind }) }));
            ((TextBlock)window.FindName("CountText")).Text = rows.Count + " of " + info.Views.Count + " floor plans";
            openBtn.IsEnabled = rows.Count > 0;
            if (rows.Count > 0) grid.SelectedIndex = 0;
        }

        private void Open()
        {
            List<int> idx = CaTable.SelectedIndexes(grid);
            if (idx.Count == 0 || idx[0] >= rows.Count) return;
            result = Tuple.Create("open", rows[idx[0]].Id);
            window.Close();
        }

        public Tuple<string, Autodesk.Revit.DB.ElementId> Show()
        {
            window.ShowDialog();
            return result;
        }
    }
}
