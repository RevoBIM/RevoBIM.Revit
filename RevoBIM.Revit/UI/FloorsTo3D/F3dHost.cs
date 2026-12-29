using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.FloorsTo3D;

namespace RevoBIM.UI.FloorsTo3D
{
    /// <summary>
    /// Between the Floors to 3D window and Revit. The window stays open while Revit is used, so everything it asks for goes
    /// through an ExternalEvent, and only to the model it was opened on. One window at a time.
    /// </summary>
    internal sealed class F3dHost
    {
        private static F3dHost current;

        private readonly Document doc;
        private readonly F3dProject project;
        private readonly F3dWindow window;
        private readonly ApiRunner runner;

        /// <summary>Opens the window, or brings back the one already open on this model. Call it from the command.</summary>
        public static void Show(UIApplication uiapp)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            if (current != null && ModelGuard.IsSame(current.doc, doc))
            {
                if (current.window.Drawer.Parked) current.window.Drawer.Expand();
                current.window.Win.Activate();
                return;
            }
            if (current != null) current.window.Win.Close();   // it was opened on another model
            current = new F3dHost(uiapp, doc);
        }

        private F3dHost(UIApplication uiapp, Document doc)
        {
            this.doc = doc;
            F3dLog.Start();
            F3dSettings.Load();
            project = F3dRevit.Read(doc, uiapp.ActiveUIDocument.Selection.GetElementIds());
            window = new F3dWindow(project, Make, Open);
            runner = new ApiRunner("RevoBIM Floors to 3D")
            {
                Dispatcher = window.Win.Dispatcher,
                Log = F3dLog.Add,
                DropOnWatchdog = true,
                OnBusy = window.SetBusy,
                OnWatchdog = dropped => window.Failed("Revit is busy - finish what it is doing and press again"),
            }.CreateEvent();
            window.Gone = () =>
            {
                runner.Alive = false;
                runner.OnBusy = null;
                runner.OnWatchdog = null;
                if (current == this) current = null;
            };
            RevoChrome.OwnToRevit(window.Win, uiapp);
            RevoChrome.ReturnToRevitOnClose(window.Win, uiapp);
            window.Win.Show();
        }

        private void Make(IList<F3dRow> rows, F3dOptions options, Action<string> done)
        {
            Send("make", app =>
            {
                F3dRevit.Reread(doc, project);
                F3dCore.Refresh(rows, project, options);
                F3dRevit.Make(doc, rows, options);
            }, done);
        }

        private void Open(List<long> ids, Action<string> done)
        {
            Send("open", app =>
            {
                if (F3dRevit.Open(app.ActiveUIDocument, ids) == 0) throw new InvalidOperationException("none of them could be opened");
            }, done);
        }

        private void Send(string name, Action<UIApplication> work, Action<string> done)
        {
            // the reason is kept apart: the runner's own error is the whole stack, which is for the log
            string why = null;
            bool taken = runner.Submit(name, app =>
            {
                try
                {
                    ModelGuard.RequireSame(doc, app.ActiveUIDocument == null ? null : app.ActiveUIDocument.Document);
                    work(app);
                }
                catch (Exception err)
                {
                    why = "Not done: " + err.Message;
                    throw;
                }
                return null;
            }, (result, error) =>
            {
                done(error == null ? null : why ?? "Not done - press Copy debug");
                F3dLog.Write();
            });
            if (!taken) done("Revit refused the request - close any dialog in Revit and press again");
        }
    }
}
