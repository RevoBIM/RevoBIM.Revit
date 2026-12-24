using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.FabConvert;
using RevoBIM.Tools.FabTools;
using RevoBIM.UI.FabTools;

namespace RevoBIM.UI.FabConvert
{
    /// <summary>
    /// Joins the FAB Convert window to Revit: every read and write goes through one ExternalEvent, in the model the window was
    /// filled from. The window itself has no Revit code in it.
    /// </summary>
    public sealed class FcvController : IFcvHost
    {
        private static FcvWindow _open;

        private readonly ApiRunner _runner;
        private readonly FabLog _log = new FabLog(FcvCore.DebugFile, FcvCore.Tool, FcvCore.Version);
        private FcvWindow _w;
        private Document _doc;          // the model that was read
        private FcvScope _scope = new FcvScope();
        private ElementId _view = ElementId.InvalidElementId;
        private string _title;

        private FcvController(ApiRunner runner, string title)
        {
            _runner = runner;
            _title = title;
        }

        public static void ShowFor(UIApplication app)
        {
            if (_open != null)
            {
                try { _open.Activate(); return; } catch (Exception) { _open = null; }
            }
            ApiRunner runner = new ApiRunner("RevoBIM FAB Convert").CreateEvent();
            var c = new FcvController(runner, app.ActiveUIDocument.Document.Title);
            bool dark = false;
            try { dark = UIThemeManager.CurrentTheme == UITheme.Dark; } catch (Exception) { }
            var w = new FcvWindow(c, dark, FcvCore.Version, FabWindow.Icon("FabConvert"));
            c._w = w;
            runner.Log = c._log.Write;
            runner.Dispatcher = w.Dispatcher;
            runner.DropOnWatchdog = true;
            runner.OnWatchdog = n => w.Fail("Revit was busy and did not start that. Finish what is open in Revit, then try again.");
            runner.OnBusy = b => w.Dispatcher.BeginInvoke(new Action(() => w.SetBusy(b)));
            try { RevoChrome.OwnToRevit(w, app); } catch (Exception) { }
            try { EggHook.Attach(w, () => dark ? "dark" : "light", w.LogoHost); } catch (Exception) { }
            _open = w;
            w.Closed += (s, e) => { runner.Alive = false; _open = null; };
            w.Show();
        }

        public string RulesPath { get { return FcvCore.RulesPath(); } }

        public string MatchesPath
        {
            get
            {
                string name = string.Concat((_title ?? "project").Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
                return Path.Combine(FcvCore.Folder(), name + ".txt");
            }
        }

        /// <summary>Runs work in Revit, then done in the window. A failure is shown and logged, never thrown at Revit.</summary>
        private void Ask(string what, Func<UIApplication, object> work, Action<object> done)
        {
            bool taken = _runner.Submit(what, work, (r, error) =>
            {
                if (error != null)
                {
                    string first = error.Split('\n')[0].Trim();
                    int colon = first.IndexOf(": ", StringComparison.Ordinal);
                    _w.Fail("Could not " + what + ": " + (colon > 0 ? first.Substring(colon + 2) : first) + " (details in " + _log.Path_ + ")");
                    return;
                }
                done(r);
            });
            if (!taken) _w.Fail("Revit is busy. Finish what is open in Revit, then try again.");
        }

        private Document Same(UIApplication app)
        {
            Document doc = app.ActiveUIDocument == null ? null : app.ActiveUIDocument.Document;
            ModelGuard.RequireSame(_doc, doc);
            return doc;
        }

        public void Read(string scope, bool ducts, bool pipes, bool perSystem)
        {
            Ask("read the model", app =>
            {
                UIDocument ui = app.ActiveUIDocument;
                if (ui == null || ui.Document.IsFamilyDocument) throw new InvalidOperationException("open a project first");
                _scope = new FcvScope
                {
                    Scope = scope == "Whole project" ? Fab.Scope.Project : scope == "Selection" ? Fab.Scope.Selection : Fab.Scope.ActiveView,
                    Ducts = ducts, Pipes = pipes, PerSystem = perSystem,
                };
                View view = ui.ActiveGraphicalView ?? ui.Document.ActiveView;
                if (_scope.Scope == Fab.Scope.ActiveView && view is ViewSheet) throw new InvalidOperationException("the active view is a sheet. Open a plan, section or 3D view");
                _view = view.Id;
                _doc = ui.Document;
                _title = _doc.Title;
                return FcvRevit.Read(_doc, view, ui.Selection.GetElementIds(), _scope, _log);
            }, r => _w.SetModel((FcvSnapshot)r, false));
        }

        /// <summary>What Find looks at: the design elements read, and the fabrication parts in the same place.</summary>
        private List<ElementId> InScope(Document doc, FcvGraph g)
        {
            List<ElementId> ids = g.Model.Systems.SelectMany(s => s.Elements).Select(e => RevitCompat.Id(e.Id)).Where(id => doc.GetElement(id) != null).ToList();
            var cats = new Fab.Cats { Duct = _scope.Ducts, Pipe = _scope.Pipes, Containment = false };
            var view = doc.GetElement(_view) as View;
            if (_scope.Scope != Fab.Scope.Selection) ids.AddRange(Fab.Collect(doc, view, _scope.Scope, ElementId.InvalidElementId, cats).Select(p => p.Id));
            return ids;
        }

        public void Preflight(FcvGraph g, FcvRules rules, double nearMm)
        {
            Ask("run the preflight", app =>
            {
                Document doc = Same(app);
                List<ElementId> ids = g.Model.Systems.SelectMany(s => s.Elements).Select(e => RevitCompat.Id(e.Id)).ToList();
                int gone = ids.Count(id => doc.GetElement(id) == null);
                if (gone > 0) throw new InvalidOperationException(gone + " element(s) have been deleted since the model was read. Press Read again");
                List<FcvDisconnect> gaps = FcvJoin.Find(doc, ids, nearMm, _log);
                return Tuple.Create(FcvRevit.Check(doc, g, rules, gaps, _log), gaps);
            }, r =>
            {
                var t = (Tuple<List<FcvIssue>, List<FcvDisconnect>>)r;
                _w.SetGaps(t.Item2);
                _w.SetPreflight(t.Item1);
            });
        }

        public void Run(FcvGraph g, FcvRules rules, bool trial, double nearMm)
        {
            Ask(trial ? "do the trial run" : "convert", app =>
            {
                Document doc = Same(app);
                if (doc.IsReadOnly) throw new InvalidOperationException("the model is read-only");
                FcvRunResult r = FcvRevit.Run(doc, g, rules, trial, nearMm, _log);
                FcvSnapshot after = trial ? null : FcvRevit.Read(doc, doc.GetElement(_view) as View ?? doc.ActiveView, new List<ElementId>(), _scope, _log);
                return Tuple.Create(r, after);
            }, r =>
            {
                var t = (Tuple<FcvRunResult, FcvSnapshot>)r;
                if (t.Item2 != null) _w.SetModel(t.Item2, true);
                _w.SetRun(t.Item1);
            });
        }

        public void Find(FcvGraph g, double nearMm)
        {
            if (_doc == null) { _w.Say("Press Read first."); return; }
            Ask("look for disconnects", app =>
            {
                Document doc = Same(app);
                return FcvJoin.Find(doc, InScope(doc, g), nearMm, _log);
            }, r => _w.SetFound((List<FcvDisconnect>)r));
        }

        public void Connect(List<FcvDisconnect> rows, bool test)
        {
            Ask(test ? "test the joints" : "connect", app => FcvJoin.Connect(Same(app), rows, test, _log), r => _w.SetConnected((int)r, rows.Count, test));
        }

        private static object Zoom(UIDocument ui, List<ElementId> ids)
        {
            List<ElementId> live = ids.Where(id => ui.Document.GetElement(id) != null).ToList();
            if (live.Count == 0) return 0;
            ui.Selection.SetElementIds(live);
            ui.ShowElements(live);
            return live.Count;
        }

        private void Shown(object n) { _w.Say((int)n == 0 ? "They are no longer in the model." : "Selected and zoomed to " + n + " element(s)."); }

        public void Show(List<long> ids)
        {
            Ask("show them", app => { Same(app); return Zoom(app.ActiveUIDocument, ids.Select(RevitCompat.Id).ToList()); }, Shown);
        }

        public void ShowAt(FcvDisconnect d)
        {
            Ask("show it", app =>
            {
                Document doc = Same(app);
                return Zoom(app.ActiveUIDocument, d.Stale ? FcvRevit.At(doc, d.X, d.Y, d.Z) : new[] { d.A, d.B }.Where(x => x != 0).Select(RevitCompat.Id).ToList());
            }, Shown);
        }

        public void Images(List<FcvButton> buttons)
        {
            Ask("load the part pictures", app =>
            {
                Document doc = Same(app);
                foreach (FcvButton b in buttons) b.Png = FcvRevit.Image(doc, b);
                return null;
            }, r => _w.SetImages());
        }
    }
}
