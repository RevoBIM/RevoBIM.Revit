using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Commands
{
    /// <summary>
    /// The Fabrication Tools folder (new, not in pyRevit): one command class per button. The work is in Tools\Fab*\ and
    /// the windows in UI\Fab*\; each command only checks for a project and hands over.
    /// </summary>
    internal static class FabCommand
    {
        public static Result Run(ExternalCommandData data, string tool, string errorFile, Action<UIApplication> work)
        {
            try
            {
                if (data.Application.ActiveUIDocument == null || data.Application.ActiveUIDocument.Document.IsFamilyDocument)
                {
                    TaskDialog.Show("RevoBIM " + tool, "Open a project first.");
                    return Result.Cancelled;
                }
                work(data.Application);
                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception err)
            {
                FabLog.Fail(tool, errorFile, "running", err);
                return Result.Failed;
            }
        }
    }

    /// <summary>FAB Health Check: open ends, near-misses and other problems, in the project, the active view or one floor.</summary>
    [Transaction(TransactionMode.Manual)]
    public class FabHealthCheckCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return FabCommand.Run(data, Tools.FabHealthCheck.FhcCore.Tool, Tools.FabHealthCheck.FhcCore.ErrorFile,
                                  app => UI.FabHealthCheck.FhcWindow.ShowFor(app));
        }
    }

    /// <summary>FAB Convert: match design systems and fittings to fabrication parts in a node graph, check, try, convert, rejoin.</summary>
    [Transaction(TransactionMode.Manual)]
    public class FabConvertCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return FabCommand.Run(data, Tools.FabConvert.FcvCore.Tool, Tools.FabConvert.FcvCore.ErrorFile, app => UI.FabConvert.FcvController.ShowFor(app));
        }
    }

    /// <summary>FAB Split: split straights every so many mm, at levels, at grids or at clicked points.</summary>
    [Transaction(TransactionMode.Manual)]
    public class FabSplitCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return FabCommand.Run(data, Tools.FabSplit.FspCore.Tool, Tools.FabSplit.FspCore.ErrorFile, app => UI.FabSplit.FspWindow.Run(app));
        }
    }

    /// <summary>FAB Cut-In: put a damper, access door or any fitting from a service button into straights.</summary>
    [Transaction(TransactionMode.Manual)]
    public class FabCutInCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return FabCommand.Run(data, Tools.FabCutIn.FciCore.Tool, Tools.FabCutIn.FciCore.ErrorFile, app => UI.FabCutIn.FciWindow.Run(app));
        }
    }

    /// <summary>FAB Resize / Change Service: Revit's change service and size, then the broken joints rejoined.</summary>
    [Transaction(TransactionMode.Manual)]
    public class FabResizeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return FabCommand.Run(data, Tools.FabResize.FrsCore.Tool, Tools.FabResize.FrsCore.ErrorFile, app => UI.FabResize.FrsWindow.Run(app));
        }
    }

    /// <summary>FAB Offset: move parts up, down or across and join them back to the run.</summary>
    [Transaction(TransactionMode.Manual)]
    public class FabOffsetCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return FabCommand.Run(data, Tools.FabOffset.FofCore.Tool, Tools.FabOffset.FofCore.ErrorFile, app => UI.FabOffset.FofWindow.Run(app));
        }
    }

    /// <summary>FAB Spool / Section: group parts into numbered spools by run and floor.</summary>
    [Transaction(TransactionMode.Manual)]
    public class FabSpoolCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return FabCommand.Run(data, Tools.FabSpool.FspoCore.Tool, Tools.FabSpool.FspoCore.ErrorFile, app => UI.FabSpool.FspoWindow.Run(app));
        }
    }

    /// <summary>FAB Spec Setter: size rules for specification, material, insulation (and seams / stiffeners on 2027).</summary>
    [Transaction(TransactionMode.Manual)]
    public class FabSpecCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return FabCommand.Run(data, Tools.FabSpec.FspcCore.Tool, Tools.FabSpec.FspcCore.ErrorFile, app => UI.FabSpec.FspcWindow.Run(app));
        }
    }

    /// <summary>FAB Rotate 90: turn a connected fitting or tap a quarter on the end it is joined by.</summary>
    [Transaction(TransactionMode.Manual)]
    public class FabRotate90Command : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return FabCommand.Run(data, Tools.FabRotate.FroCore.Tool, Tools.FabRotate.FroCore.ErrorFile,
                                  app => Tools.FabRotate.FroCore.Run(app, Tools.FabRotate.FroAction.Rotate90));
        }
    }

    /// <summary>FAB Rotate 45: as Rotate 90, by 45 degrees (round parts only).</summary>
    [Transaction(TransactionMode.Manual)]
    public class FabRotate45Command : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return FabCommand.Run(data, Tools.FabRotate.FroCore.Tool, Tools.FabRotate.FroCore.ErrorFile,
                                  app => Tools.FabRotate.FroCore.Run(app, Tools.FabRotate.FroAction.Rotate45));
        }
    }

    /// <summary>FAB Flip: reverse a tee, damper or valve, or turn a tap 180 degrees.</summary>
    [Transaction(TransactionMode.Manual)]
    public class FabFlipCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return FabCommand.Run(data, Tools.FabRotate.FroCore.Tool, Tools.FabRotate.FroCore.ErrorFile,
                                  app => Tools.FabRotate.FroCore.Run(app, Tools.FabRotate.FroAction.Flip));
        }
    }
}
