using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Binding = System.Windows.Data.Binding;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.FabConnect;
using RevoBIM.Tools.FabHealthCheck;
using RevoBIM.Tools.FabTools;
using RevoBIM.UI.FabTools;

namespace RevoBIM.UI.FabHealthCheck
{
    public sealed class FhcRow
    {
        public string Check { get; set; }
        public string Level { get; set; }
        public string Parts { get; set; }
        public string Detail { get; set; }
        public FhcIssue Issue;
    }

    /// <summary>
    /// The FAB Health Check window, modeless: scope (entire project, active view or one floor), categories and checks,
    /// Run, then the list of problems. Show selects and zooms to the rows picked; Connect near-misses joins them with
    /// FAB Connect. Duplicate GUIDs are only reported: the API call that fixes them is not public. Every Revit read and write goes through one
    /// ExternalEvent.
    /// </summary>
    public sealed class FhcWindow : FabWindow
    {
        private static FhcWindow _open;

        private readonly ApiRunner _runner;
        private readonly FabSettings _s;
        private readonly RadioButton _project, _view, _floor;
        private readonly ComboBox _level;
        private readonly List<ElementId> _levelIds = new List<ElementId>();
        private readonly CheckBox _duct, _pipe, _cont, _cOpen, _cNear, _cLoose, _cShort, _cGuid, _cHanger, _cInvalid;
        private readonly TextBox _near, _shortMm;
        private readonly TextBlock _summary;
        private readonly ListView _list;
        private readonly ObservableCollection<FhcRow> _rows = new ObservableCollection<FhcRow>();
        private readonly List<Button> _actions = new List<Button>();

        public static void ShowFor(UIApplication uiapp)
        {
            if (_open != null)
            {
                try { _open.Activate(); return; } catch (Exception) { _open = null; }
            }
            var runner = new ApiRunner("RevoBIM FAB Health Check").CreateEvent();
            var w = new FhcWindow(uiapp, runner);
            _open = w;
            w.Closed += (s, e) => { runner.Alive = false; _open = null; };
            w.Show();
        }

        private FhcWindow(UIApplication uiapp, ApiRunner runner)
            : base(FhcCore.Tool, "Find open ends, near-misses and other problems in fabrication parts.", "FabHealthCheck", FhcCore.Version, 720, uiapp)
        {
            _runner = runner;
            _runner.Dispatcher = Dispatcher;
            _runner.OnBusy = busy => Dispatcher.BeginInvoke(new Action(() => SetBusy(busy)));
            _s = new FabSettings(FhcCore.SettingsFile, "scope", "view", "near_mm", "100", "duct", "1", "pipe", "1", "containment", "1",
                                 "open", "1", "near", "1", "loose", "1", "short", "0", "short_mm", "150", "guid", "1", "hanger", "1", "invalid", "1");
            Document doc = uiapp.ActiveUIDocument.Document;

            Heading("Where");
            var scope = new WrapPanel();
            _project = Radio("scope", "Entire project", _s.Get("scope") == "project", scope);
            _view = Radio("scope", "Active view", _s.Get("scope") == "view", scope);
            _floor = Radio("scope", "Floor:", _s.Get("scope") == "floor", scope);
            foreach (RadioButton r in new[] { _project, _view, _floor }) r.Margin = new Thickness(0, 3, 16, 3);
            var levels = Fab.Levels(doc);
            _levelIds.AddRange(levels.Select(l => l.Id));
            string current = doc.ActiveView != null && doc.ActiveView.GenLevel != null ? doc.ActiveView.GenLevel.Name : _s.Get("level");
            _level = Combo(levels.Select(l => l.Name), current);
            _level.SelectionChanged += (s, e) => _floor.IsChecked = true;
            scope.Children.Add(_level);
            Body.Children.Add(scope);

            Heading("Categories");
            var cats = new WrapPanel();
            _duct = Check("Ductwork", _s.On("duct"), cats);
            _pipe = Check("Pipework", _s.On("pipe"), cats);
            _cont = Check("Containment", _s.On("containment"), cats);
            foreach (CheckBox c in new[] { _duct, _pipe, _cont }) c.Margin = new Thickness(0, 3, 16, 3);
            Body.Children.Add(cats);

            Heading("Checks");
            var checks = new UniformGrid2();
            _cNear = Check("Near-misses (open ends close together)", _s.On("near"), checks);
            _cOpen = Check("Other open ends", _s.On("open"), checks);
            _cLoose = Check("Parts connected to nothing", _s.On("loose"), checks);
            _cHanger = Check("Hangers on no host", _s.On("hanger"), checks);
            _cInvalid = Check("Parts not valid for fabrication", _s.On("invalid"), checks);
            _cGuid = Check("Duplicate part GUIDs", _s.On("guid"), checks);
            _cShort = Check("Short straights (closing pieces)", _s.On("short"), checks);
            Body.Children.Add(checks);
            _near = Box(_s.Get("near_mm", "100"), 70);
            Row("Near-miss distance (mm)", _near);
            _shortMm = Box(_s.Get("short_mm", "150"), 70);
            Row("Short straight: under (mm)", _shortMm);

            var run = new Button { Content = "Run check", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 8, 0, 6),
                                   HorizontalAlignment = HorizontalAlignment.Left, Background = P.Accent, Foreground = System.Windows.Media.Brushes.White };
            run.Click += (s, e) => RunCheck();
            Body.Children.Add(run);
            _actions.Add(run);

            _summary = Note("Pick where to look and press Run check.");
            var grid = new GridView();
            grid.Columns.Add(Col("Check", "Check", 150));
            grid.Columns.Add(Col("Level", "Level", 90));
            grid.Columns.Add(Col("Parts", "Parts", 110));
            grid.Columns.Add(Col("Detail", "Detail", 320));
            _list = new ListView { View = grid, ItemsSource = _rows, Height = 300, Background = P.Field, Foreground = P.Text, BorderBrush = P.Line,
                                   SelectionMode = SelectionMode.Extended };
            _list.MouseDoubleClick += (s, e) => ShowSelected();
            Body.Children.Add(_list);

            _actions.Add(AddButton("Show", false, (s, e) => ShowSelected()));
            _actions.Add(AddButton("Connect near-misses", false, (s, e) => ConnectNear()));
            AddButton("Close", false, (s, e) => Close());
            Status.Text = "Show: select rows (Ctrl/Shift for several). Connect works on the selected near-misses, or all of them.";
        }

        private static GridViewColumn Col(string header, string path, double width)
        {
            return new GridViewColumn { Header = header, Width = width, DisplayMemberBinding = new Binding(path) };
        }

        private void SetBusy(bool busy)
        {
            foreach (Button b in _actions) b.IsEnabled = !busy;
            Cursor = busy ? System.Windows.Input.Cursors.Wait : null;
        }

        private FhcOptions Options()
        {
            var o = new FhcOptions
            {
                Scope = _project.IsChecked == true ? Fab.Scope.Project : _floor.IsChecked == true ? Fab.Scope.Level : Fab.Scope.ActiveView,
                LevelId = _level.SelectedIndex >= 0 ? _levelIds[_level.SelectedIndex] : ElementId.InvalidElementId,
                Cats = new Fab.Cats { Duct = _duct.IsChecked == true, Pipe = _pipe.IsChecked == true, Containment = _cont.IsChecked == true },
                OpenEnds = _cOpen.IsChecked == true, NearMiss = _cNear.IsChecked == true, Loose = _cLoose.IsChecked == true,
                Short = _cShort.IsChecked == true, ShortMm = Num(_shortMm, 150), DupGuid = _cGuid.IsChecked == true, Hangers = _cHanger.IsChecked == true,
                Invalid = _cInvalid.IsChecked == true, NearMm = Num(_near, 100),
            };
            _s.Set("scope", o.Scope == Fab.Scope.Project ? "project" : o.Scope == Fab.Scope.Level ? "floor" : "view");
            _s.Set("level", _level.SelectedItem as string ?? "");
            _s.Set("near_mm", o.NearMm);
            _s.Set("duct", o.Cats.Duct); _s.Set("pipe", o.Cats.Pipe); _s.Set("containment", o.Cats.Containment);
            _s.Set("open", o.OpenEnds); _s.Set("near", o.NearMiss); _s.Set("loose", o.Loose); _s.Set("short", o.Short); _s.Set("short_mm", o.ShortMm);
            _s.Set("guid", o.DupGuid); _s.Set("hanger", o.Hangers); _s.Set("invalid", o.Invalid);
            _s.Save();
            return o;
        }

        private Document _scanDoc;   // the model the list was made from

        private void RunCheck()
        {
            FhcOptions o = Options();
            _summary.Text = "Checking...";
            _runner.Submit("scan", app =>
            {
                var log = new FabLog(FhcCore.DebugFile, FhcCore.Tool, FhcCore.Version);
                Document doc = app.ActiveUIDocument.Document;
                var found = FhcCore.Scan(doc, doc.ActiveView, o, log);
                _scanDoc = doc;
                return found;
            }, (result, error) =>
            {
                if (error != null) { _summary.Text = "The check failed: " + error.Split('\n')[0]; return; }
                Fill((List<FhcIssue>)result);
            });
        }

        private void Fill(List<FhcIssue> issues)
        {
            _rows.Clear();
            foreach (FhcIssue i in issues)
                _rows.Add(new FhcRow { Check = i.Check, Level = i.Level, Parts = string.Join(", ", i.Ids.Select(x => x.ToString())), Detail = i.Detail, Issue = i });
            _summary.Text = issues.Count == 0
                ? "No problems found."
                : issues.Count + " problem(s): " + string.Join(", ", issues.GroupBy(i => i.Check).Select(g => g.Count() + " " + g.Key.ToLowerInvariant()));
        }

        private List<FhcRow> Picked(bool allIfNone, string check = null)
        {
            List<FhcRow> rows = _list.SelectedItems.Cast<FhcRow>().ToList();
            if (rows.Count == 0 && allIfNone) rows = _rows.ToList();
            if (check != null) rows = rows.Where(r => r.Check == check).ToList();
            return rows;
        }

        private void ShowSelected()
        {
            List<ElementId> ids = Picked(false).SelectMany(r => r.Issue.Ids).Distinct().ToList();
            if (ids.Count == 0) { Status.Text = "Select one or more rows first."; return; }
            _runner.Submit("show", app =>
            {
                UIDocument uidoc = app.ActiveUIDocument;
                ModelGuard.RequireSame(_scanDoc, uidoc.Document);
                List<ElementId> live = ids.Where(id => uidoc.Document.GetElement(id) != null).ToList();
                uidoc.Selection.SetElementIds(live);
                if (live.Count > 0) uidoc.ShowElements(live);
                return live.Count;
            }, (r, e) => Status.Text = e != null ? "Could not show them: " + e.Split('\n')[0] : "Selected and zoomed to " + r + " part(s).");
        }

        private void ConnectNear()
        {
            List<FhcRow> rows = Picked(true, FhcCore.CNear);
            if (rows.Count == 0) { Status.Text = "There are no near-misses to connect."; return; }
            _runner.Submit("connect", app =>
            {
                Document doc = app.ActiveUIDocument.Document;
                ModelGuard.RequireSame(_scanDoc, doc);
                var settings = FcnCore.Load();
                var log = new FcnLog();
                int ok = 0;
                var done = new List<FhcRow>();
                using (var tg = new TransactionGroup(doc, "RevoBIM FAB Health Check: connect near-misses"))
                {
                    tg.Start();
                    foreach (FhcRow r in rows)
                    {
                        var a = doc.GetElement(r.Issue.Ids[0]) as FabricationPart;
                        var b = doc.GetElement(r.Issue.Ids[1]) as FabricationPart;
                        if (a == null || b == null) continue;
                        if (FcnRevit.Join(doc, a, b, settings, log).Ok) { ok++; done.Add(r); }
                    }
                    tg.Assimilate();
                }
                return done;
            }, (result, error) =>
            {
                if (error != null) { Status.Text = "Connecting failed: " + error.Split('\n')[0]; return; }
                var done = (List<FhcRow>)result;
                foreach (FhcRow r in done) _rows.Remove(r);
                Status.Text = "Connected " + done.Count + " of " + rows.Count + " near-miss(es)." +
                              (done.Count < rows.Count ? " The rest are explained in " + FcnCore.DebugPath() + "." : "");
            });
        }
    }

    /// <summary>Two columns of check boxes.</summary>
    public sealed class UniformGrid2 : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGrid2() { Columns = 2; }
    }
}
