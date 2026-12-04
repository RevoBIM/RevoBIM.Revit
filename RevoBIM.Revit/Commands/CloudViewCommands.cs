using System;
using System.Windows.Input;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.CloudView;
using RevoBIM.UI.CloudView;

namespace RevoBIM.Commands
{
    /// <summary>
    /// The nine Cloud View tools (pyRevit: Point Cloud panel &gt; Cloud View pulldown, 1.3.0). Each command is staged like the
    /// pyRevit script.py: a failure names its stage, shows a dialog and writes %APPDATA%\RevoBIM\cloud_&lt;tool&gt;_last_error.txt.
    /// Shift+click is read from the keyboard when the button is pressed (pyRevit's __shiftclick__).
    /// Code in Tools\CloudView\, windows in UI\CloudView\.
    /// </summary>
    internal static class CloudViewRun
    {
        public static bool Shift()
        {
            try
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift) return true;
            }
            catch (Exception)
            {
            }
            try
            {
                return (System.Windows.Forms.Control.ModifierKeys & System.Windows.Forms.Keys.Shift) == System.Windows.Forms.Keys.Shift;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static UIDocument Project(ExternalCommandData data, string tool)
        {
            UIDocument uidoc = data.Application.ActiveUIDocument;
            if (uidoc == null || uidoc.Document == null)
            {
                CvRevit.Info(tool, "No project is open. Open a project and run the tool again.");
                return null;
            }
            if (uidoc.Document.IsFamilyDocument)
            {
                CvRevit.Info(tool, "Run this tool in a project, not the family editor.");
                return null;
            }
            return uidoc;
        }

        /// <summary>A pick-only tool: runs straight away in the command.</summary>
        public static Result Pick(ExternalCommandData data, string tool, Func<UIDocument, bool, string> run)
        {
            string stage = "reading the project";
            try
            {
                UIDocument uidoc = Project(data, tool);
                if (uidoc == null) return Result.Cancelled;
                bool shift = Shift();
                CvCore.LogStart(tool, "view '" + CvRevit.SafeName(uidoc.Document.ActiveView) + "' (" + uidoc.Document.ActiveView.ViewType + "), shift=" + shift +
                                      ", " + CvRevit.Clouds(uidoc.Document).Count + " point cloud(s)");
                stage = "run";
                string status = run(uidoc, shift);
                CvCore.Log(tool, "result: " + status);
                return status == "cancelled" ? Result.Cancelled : Result.Succeeded;
            }
            catch (Exception err)
            {
                Fail(tool, stage, err);
                return Result.Failed;
            }
        }

        /// <summary>A windowed tool: a second press brings the open window back.</summary>
        public static Result Window(ExternalCommandData data, string tool, Func<UIApplication, CvWindow> make)
        {
            string stage = "reading the project";
            try
            {
                UIDocument uidoc = Project(data, tool);
                if (uidoc == null) return Result.Cancelled;
                if (CvWindow.BringBackOpen(tool)) return Result.Succeeded;
                CvCore.LogStart(tool, "view '" + CvRevit.SafeName(uidoc.Document.ActiveView) + "', " + CvRevit.Clouds(uidoc.Document).Count + " point cloud(s)");
                stage = "opening the window";
                CvWindow window = make(data.Application);
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                Fail(tool, stage, err);
                return Result.Failed;
            }
        }

        private static void Fail(string tool, string stage, Exception err)
        {
            CvCore.WriteError(tool, stage, err.ToString());
            CvCore.Log(tool, "failed at stage " + stage + ": " + err);
            try
            {
                string text = "Failed at stage: " + stage + "\n\n" + err.Message + "\n\nDetails: " + CvCore.ErrorPath(tool);
                TaskDialog.Show(CvCore.Title(tool), text);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>Review View: your own review 3D view boxed to the area you were looking at; again to go back. Shift: clear its colours.</summary>
    [Transaction(TransactionMode.Manual)]
    public class CloudReviewViewCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => CloudViewRun.Pick(data, CvReview.Tool, CvReview.Run);
    }

    /// <summary>Colour Cycle: RGB, Elevation, Intensity, Normals, Single colour. Shift: back to RGB.</summary>
    [Transaction(TransactionMode.Manual)]
    public class CloudColourCycleCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => CloudViewRun.Pick(data, CvColour.Tool, CvColour.Run);
    }

    /// <summary>Scan Navigator window.</summary>
    [Transaction(TransactionMode.Manual)]
    public class CloudScanNavigatorCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => CloudViewRun.Window(data, CvScans.Tool, app => new CvScanWindow(app));
    }

    /// <summary>Cloud Slice: two clicks make a thin section slice. Shift: a horizontal slab.</summary>
    [Transaction(TransactionMode.Manual)]
    public class CloudSliceCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => CloudViewRun.Pick(data, CvSlice.Tool, CvSlice.Run);
    }

    /// <summary>Clip Cloud: section box round the selection, a picked element or the plan's level range. Shift: box off.</summary>
    [Transaction(TransactionMode.Manual)]
    public class CloudClipCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => CloudViewRun.Pick(data, CvClip.Tool, CvClip.Run);
    }

    /// <summary>Cloud Deviation window.</summary>
    [Transaction(TransactionMode.Manual)]
    public class CloudDeviationCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => CloudViewRun.Window(data, CvDeviation.Tool, app => new CvDeviationWindow(app));
    }

    /// <summary>Cloud View Settings window.</summary>
    [Transaction(TransactionMode.Manual)]
    public class CloudViewSettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => CloudViewRun.Window(data, CvSettingsWindow.ToolName, app => new CvSettingsWindow(app));
    }

    /// <summary>Cloud Cleaner window.</summary>
    [Transaction(TransactionMode.Manual)]
    public class CloudCleanerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => CloudViewRun.Window(data, CvCleaner.Tool, app => new CvCleanerWindow(app));
    }

    /// <summary>Point Cloud 3D Selection: click points, Finish, a reused 3D view opens boxed round them.</summary>
    [Transaction(TransactionMode.Manual)]
    public class CloudSelect3DCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => CloudViewRun.Pick(data, CvSelect3D.Tool, CvSelect3D.Run);
    }
}
