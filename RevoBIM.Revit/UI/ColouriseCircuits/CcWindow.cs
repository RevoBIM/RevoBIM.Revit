using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.CircuitManager;
using RevoBIM.Tools.ColouriseCircuits;
using RevoBIM.UI.CircuitManager;

using Button = System.Windows.Controls.Button;

namespace RevoBIM.UI.ColouriseCircuits
{
    /// <summary>
    /// The Colourise Circuits in View window: one row per circuit coloured in the view, with its colour and what
    /// is on it. Select rows and press Isolate to isolate those circuits in the view and zoom to them; the same button then reads Unisolate; Done -
    /// reset view (or closing the window) takes the colours and the isolate off and closes. Modeless: Revit is
    /// reached through an ExternalEvent. The chrome, theme and message boxes are Circuit Manager's.
    /// </summary>
    internal sealed class CcWindow : ThemedWindow
    {
        private static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.CircuitManager.Layouts.",   // shares Circuit Manager's Theme.xaml
            IconResource = "RevoBIM.Resources.ColouriseCircuits.icon.png",
            Version = CcModel.Version,
            ThemeSetting = () => CmSettings.Get("theme"),
            SetThemeSetting = s => CmSettings.Set("theme", s),
            Palette = CmUi.Config.Palette,
            Log = CcLog.Write,
        };

        public static CcWindow Current;

        private readonly UIApplication uiapp;
        private readonly Document doc;
        private readonly long viewId;
        private readonly string viewName;
        private readonly Dictionary<long, Dictionary<long, OverrideGraphicSettings>> memory;
        private readonly CmRunner runner;
        private readonly DataGrid dg;
        private readonly TextBlock status;
        private bool isolated;
        private HashSet<long> isolatedIds = new HashSet<long>();   // the circuits the view is isolated to
        private bool resetDone;    // the view has been put back: the window may close
        private bool closing;

        public CcWindow(UIApplication uiapp, Document doc, CcStart start,
                        Dictionary<long, Dictionary<long, OverrideGraphicSettings>> memory) : base(Config, "ColouriseCircuits.xaml")
        {
            this.uiapp = uiapp;
            this.doc = doc;
            this.memory = memory;
            viewId = start.ViewId;
            viewName = start.ViewName;
            runner = new CmRunner(CcLog.Write);

            dg = Find<DataGrid>("dg");
            status = Find<TextBlock>("status_text");
            dg.ItemsSource = start.Rows;
            int over = start.Rows.Count(r => r.Over);
            SetText("view_text", "\"" + viewName + "\": " + start.Rows.Count + " circuit" + (start.Rows.Count == 1 ? "" : "s") + " coloured" +
                                 (over > 0 ? ", " + over + " over " + CcModel.ElementLimit + " elements" : ""));
            string drawn = start.Drawn >= 0 && start.Drawn < start.Elements
                ? start.Drawn + " of " + start.Elements + " elements drawn here" : start.Elements + " element" + (start.Elements == 1 ? "" : "s");
            SetStatus("Coloured " + drawn + ", " + start.Wires + " wire" + (start.Wires == 1 ? "" : "s") + ", " + start.Tags + " tag" +
                      (start.Tags == 1 ? "" : "s") + ". Done - reset view puts the view back.");

            // nothing is isolated until the button is pressed: selecting rows only chooses what it will isolate
            dg.SelectionChanged += (s, a) => RefreshCounts();
            Find<Button>("isolate_btn").Click += (s, a) =>
            {
                if (ShowsUnisolate()) Unisolate();
                else IsolateSelected();
            };
            Find<Button>("done_btn").Click += (s, a) => Win.Close();
            Win.Closing += OnClosing;
            RefreshCounts();
        }

        public bool IsFor(Document other)
        {
            try
            {
                return other != null && doc.IsValidObject && doc.Equals(other);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void Show()
        {
            RevoChrome.OwnToRevit(Win, uiapp);
            // out of the way of the view it is about: top right of the screen's work area
            try
            {
                double left, top, right, bottom;
                RevoChrome.WorkArea(Win, out left, out top, out right, out bottom);
                Win.Left = Math.Max(left, right - Win.Width - 60);
                Win.Top = Math.Max(top, top + 140);
            }
            catch (Exception)
            {
                Win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            Win.Show();
        }

        private void SetStatus(string text)
        {
            try
            {
                status.Text = text;
                status.ToolTip = text;
            }
            catch (Exception)
            {
            }
        }

        private List<CcRow> Selected()
        {
            return dg.SelectedItems.Cast<object>().OfType<CcRow>().ToList();
        }

        private void RefreshCounts()
        {
            try
            {
                int n = dg.SelectedItems.Count;
                SetText("sel_text", dg.Items.Count + " circuits  |  " + n + " selected" + (isolated ? "  |  " + isolatedIds.Count + " isolated" : ""));
                bool un = ShowsUnisolate();
                SetText("isolate_text", un ? "Unisolate" : "Isolate");
                FrameworkElement btn = Find("isolate_btn");
                btn.IsEnabled = un || n > 0;
                btn.ToolTip = un ? "Unisolate: show the whole view again. The circuit colours stay on."
                                 : "Isolate the selected circuits in the view (elements, wires and tags) and zoom to them. Ctrl / Shift selects more than one.";
                if (un) btn.ClearValue(FrameworkElement.StyleProperty);
                else btn.SetResourceReference(FrameworkElement.StyleProperty, "OrangeBtn");
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// The one button is Unisolate while the view is isolated to exactly what is selected (or nothing is
        /// selected); with a different selection it is Isolate again, for the new selection.
        /// </summary>
        private bool ShowsUnisolate()
        {
            if (!isolated) return false;
            List<CcRow> rows = Selected();
            return rows.Count == 0 || (rows.Count == isolatedIds.Count && rows.All(r => isolatedIds.Contains(r.Id)));
        }

        private static string Brief(string error)
        {
            string line = (error ?? "").Replace("\r", "").Split('\n')[0];
            int cut = line.IndexOf("Exception: ", StringComparison.Ordinal);
            if (cut >= 0) line = line.Substring(cut + "Exception: ".Length);
            return line.Trim();
        }

        /// <summary>Isolates the selected circuits in the coloured view (their elements, wires and tags).</summary>
        private void IsolateSelected()
        {
            if (closing) return;
            if (runner.Busy)
            {
                SetStatus("Still busy with the last request...");
                return;
            }
            List<CcRow> rows = Selected();
            if (rows.Count == 0) return;
            List<long> ids = rows.Select(r => r.Id).ToList();
            string what = rows.Count == 1 ? rows[0].Circuit : rows.Count + " circuits";
            SetStatus("Isolating " + what + "...");
            Func<UIApplication, object> job = app =>
            {
                if (!doc.IsValidObject) throw new InvalidOperationException("The project this window was opened on has been closed.");
                bool ok;
                string summary = CcModel.Isolate(app.ActiveUIDocument, doc, viewId, ids, out ok);
                Refresh(app);
                return Tuple.Create(ok, summary);
            };
            Action<object, string> done = (result, error) => RevoChrome.Later(Win, () =>
            {
                if (error != null)
                {
                    CcLog.Write("isolate: " + error);
                    SetStatus("Not isolated: " + Brief(error));
                    return;
                }
                var outcome = (Tuple<bool, string>)result;
                if (outcome.Item1)
                {
                    isolated = true;
                    isolatedIds = new HashSet<long>(ids);
                }
                SetStatus(outcome.Item1 ? "Isolated " + what + " in \"" + viewName + "\" and zoomed to " + (ids.Count == 1 ? "it" : "them") + ". Unisolate shows the whole view again." : outcome.Item2);
                RefreshCounts();
            });
            runner.Submit(job, done);
        }

        private void Unisolate()
        {
            if (runner.Busy)
            {
                SetStatus("Still busy with the last request...");
                return;
            }
            SetStatus("Showing the whole view again...");
            Func<UIApplication, object> job = app =>
            {
                if (!doc.IsValidObject) throw new InvalidOperationException("The project this window was opened on has been closed.");
                string problem = CcModel.Unisolate(doc, viewId);
                Refresh(app);
                return problem;
            };
            Action<object, string> done = (result, error) => RevoChrome.Later(Win, () =>
            {
                string problem = error != null ? Brief(error) : (string)result;
                if (!string.IsNullOrEmpty(problem))
                {
                    CcLog.Write("unisolate: " + (error ?? problem));
                    SetStatus(problem);
                    return;
                }
                isolated = false;
                isolatedIds.Clear();
                SetStatus("The whole view is showing again. The circuit colours are still on.");
                RefreshCounts();
            });
            runner.Submit(job, done);
        }

        private static void Refresh(UIApplication app)
        {
            try
            {
                if (app.ActiveUIDocument != null) app.ActiveUIDocument.RefreshActiveView();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Puts the view back from Revit's API context, right now, and closes. For the ribbon button pressed
        /// again while the window is open: the command is already inside Revit, so no ExternalEvent is needed.
        /// </summary>
        public void ResetAndCloseNow()
        {
            try
            {
                if (doc.IsValidObject && !resetDone)
                {
                    string problem = CcModel.Reset(doc, viewId, memory);
                    if (problem.Length > 0) CcLog.Write("reset (restart): " + problem);
                }
            }
            catch (Exception err)
            {
                CcLog.Write("reset (restart): " + err);
            }
            resetDone = true;
            try
            {
                Win.Close();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Done - reset view, and the X: the view is put back first, then the window closes.</summary>
        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs args)
        {
            if (resetDone) return;
            args.Cancel = true;
            if (closing) return;
            closing = true;
            SetStatus("Resetting the view...");
            foreach (string name in new[] { "body", "footer" })
            {
                FrameworkElement el = Find(name);
                if (el != null) el.IsHitTestVisible = false;
            }
            Func<UIApplication, object> job = app =>
            {
                if (!doc.IsValidObject) return "";   // the project was closed: nothing left to put back
                string problem = CcModel.Reset(doc, viewId, memory);
                Refresh(app);
                return problem;
            };
            Action<object, string> done = (result, error) => RevoChrome.Later(Win, () =>
            {
                string problem = error != null ? Brief(error) : (string)result;
                if (!string.IsNullOrEmpty(problem))
                {
                    CcLog.Write("reset: " + (error ?? problem));
                    string choice = CmDialogs.Ask(this, "The view was not fully reset", problem + "\n\nClose anyway? What is left can be undone in Revit (Ctrl+Z), " +
                                                  "or reset from the view's temporary hide/isolate and element overrides.",
                                                  new[] { "Keep open" }, new[] { "Close anyway", "GreenBtn" });
                    if (choice != "Close anyway")
                    {
                        closing = false;
                        foreach (string name in new[] { "body", "footer" })
                        {
                            FrameworkElement el = Find(name);
                            if (el != null) el.IsHitTestVisible = true;
                        }
                        SetStatus("The view was not fully reset.");
                        return;
                    }
                }
                resetDone = true;
                Win.Close();
            });
            runner.Submit(job, done);
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key == Key.Escape)
            {
                Win.Close();
                args.Handled = true;
            }
        }

        protected override void OnClosed()
        {
            if (Current == this) Current = null;
            CcLog.Write("closed");
        }
    }
}
