using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Bring Windows In: every open RevoBIM tool window is brought onto the monitor Revit is on, un-minimised,
    /// shrunk to fit if it is bigger than that monitor, and centred. For a window left off-screen when a monitor was
    /// unplugged, or one whose title bar has ended up out of reach. Changes nothing in the model.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class BringWindowsInCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            int moved = ScreenFit.BringAllIn(data.Application.MainWindowHandle);
            if (moved == 0)
                TaskDialog.Show("Bring Windows In", "No RevoBIM tool windows are open.");
            return Result.Succeeded;
        }
    }
}
