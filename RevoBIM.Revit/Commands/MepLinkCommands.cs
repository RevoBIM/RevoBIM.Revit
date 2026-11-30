using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.MepLink;
using RevoBIM.UI.MepLink;

namespace RevoBIM.Commands
{
    /// <summary>
    /// MEP Link (pyRevit: MEP Link.pulldown, mep_link_core 2.4.0). Riser Link, Corner Link and Centreline Snap open no window:
    /// they read the saved settings and go straight to the picks, so a keyboard shortcut makes the tool keys, click, click.
    /// Code in Tools\MepLink\MlCore.cs, the settings window in UI\MepLink\.
    /// </summary>
    internal static class MepLinkRun
    {
        public static Result Run(ExternalCommandData data, string command, string verb, string prompt1, string prompt2,
                                 Func<MlEngine, Dictionary<string, string>, MlEngine.PairAction> action)
        {
            string stage = "starting up";
            MlLog log = null;
            try
            {
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null)
                {
                    TaskDialog.Show("RevoBIM - " + command, "Open a project first.");
                    return Result.Cancelled;
                }
                stage = "reading the settings";
                Dictionary<string, string> settings = MlSettings.Load();
                log = new MlLog(command, settings);
                log.Add("model: " + uidoc.Document.Title + " | view: " + uidoc.ActiveView.Name);
                var engine = new MlEngine(uidoc, log);
                var problems = new List<string>();
                stage = "picking";
                int done = engine.RunPairLoop(action(engine, settings), prompt1, prompt2, "RevoBIM - " + command,
                                              MlSettings.Get(settings, "keep_going") == "yes", problems);
                log.Add("result: " + done + " done, " + problems.Count + " left alone");
                log.Save();
                MlEngine.Report(done, problems, verb, settings, "RevoBIM - " + command);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                if (log != null)
                {
                    log.Add("error while " + stage + ": " + err);
                    log.Save();
                }
                ShowError(command, stage, err.ToString());
                return Result.Failed;
            }
        }

        public static void ShowError(string command, string stage, string text)
        {
            string message = command + " stopped while " + stage + ".\n\n" + text;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(MlSettings.ErrorPath(), message + "\n\n" + RevoBuild.Info(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try { TaskDialog.Show("RevoBIM - " + command, message); } catch (Exception) { }
        }
    }

    /// <summary>Riser Link: two level runs on the same X-Y line at different elevations, joined with a pair of bends.</summary>
    [Transaction(TransactionMode.Manual)]
    public class MepRiserLinkCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return MepLinkRun.Run(data, "Riser Link", "Linked",
                "Riser Link - pick the FIRST element (Esc to finish)", "Riser Link - pick the SECOND element to connect to",
                (engine, settings) =>
                {
                    double angle = MlSettings.Angle(settings, "riser_angle");
                    return (MlEngine.PairAction)((Element a, Element b, out string m) => engine.RiserLinkPair(a, b, angle, out m));
                });
        }
    }

    /// <summary>Corner Link: two runs at any rotation, slope or level, the route worked out from the geometry.</summary>
    [Transaction(TransactionMode.Manual)]
    public class MepCornerLinkCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return MepLinkRun.Run(data, "Corner Link", "Corners made",
                "Corner Link - pick the FIRST element (Esc to finish)", "Corner Link - pick the SECOND element to turn into",
                (engine, settings) =>
                {
                    double angle = MlSettings.Angle(settings, "corner_angle");
                    return (MlEngine.PairAction)((Element a, Element b, out string m) => engine.CornerLinkPair(a, b, angle, out m));
                });
        }
    }

    /// <summary>Centreline Snap: rotate an element parallel to another and set it on its centreline.</summary>
    [Transaction(TransactionMode.Manual)]
    public class MepCentrelineSnapCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return MepLinkRun.Run(data, "Centreline Snap", "Snapped",
                "Centreline Snap - pick the element to align TO (Esc to finish)", "Centreline Snap - pick the element to MOVE",
                (engine, settings) =>
                {
                    string mode = MlSettings.Get(settings, "align_mode");
                    return (MlEngine.PairAction)((Element a, Element b, out string m) => engine.SnapPair(a, b, mode, out m));
                });
        }
    }

    /// <summary>Link Settings: the angles, the Centreline Snap plane, reporting and keep-going for the three MEP Link commands.</summary>
    [Transaction(TransactionMode.Manual)]
    public class MepLinkSettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                MlSettingsWindow.Show(data.Application);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                MepLinkRun.ShowError("Link Settings", "showing the settings", err.ToString());
                return Result.Failed;
            }
        }
    }
}
