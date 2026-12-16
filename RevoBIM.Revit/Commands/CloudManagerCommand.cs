using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.CloudManager;
using RevoBIM.UI.CloudManager;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Cloud Manager: opens the docked pane that shows the point clouds by zone and storey and sets how each view draws them.
    /// Logic in Tools\CloudManager\, the pane in UI\CloudManager\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class CloudManagerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => CloudViewRun.Pick(data, CmgCore.Tool, (uidoc, shift) =>
            {
                CmgDock.Open(data.Application);
                return "pane shown";
            });
    }
}
