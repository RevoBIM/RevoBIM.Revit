using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.TagAll;
using RevoBIM.UI.TagAll;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Tag All (pyRevit: Annotation.panel\Tag All.pushbutton, 1.10.1): tag every family or room across one view or many - pick the
    /// categories, families and types, the tag for each, the offset, leader and elbow, and place them in one run, in this model or
    /// linked ones. Modeless; a second press brings the open window back. Code in Tools\TagAll\, the window in UI\TagAll\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class TagAllCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "checking for an open window";
            try
            {
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null)
                {
                    TaskDialog.Show("RevoBIM Tag All", "No open project. Open a model and run it again.");
                    return Result.Cancelled;
                }
                if (uidoc.Document.IsFamilyDocument)
                {
                    TaskDialog.Show("RevoBIM Tag All", "Tag All runs on a project, not on a family document.");
                    return Result.Cancelled;
                }
                if (TaWindow.BringBack()) return Result.Succeeded;
                stage = "reading the project";
                TaWindow window = TaWindow.Create(data.Application);
                stage = "showing the window";
                window.Show();
                // nothing failed, so the breadcrumb goes: a file left behind is always the record of a load that did not finish
                TaCore.RemoveFile(TaWindow.ErrorPath());
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                string text = "RevoBIM Tag All could not start.\n\nStage: " + stage + "\n\n" + err;
                try
                {
                    Directory.CreateDirectory(RevoBuild.DataDir());
                    File.WriteAllText(TaWindow.ErrorPath(), text + "\n\n" + RevoBuild.Info(), new UTF8Encoding(false));
                }
                catch (Exception)
                {
                }
                TaCore.Log("could not start at " + stage + ":\n" + err);
                try
                {
                    var dialog = new TaskDialog("RevoBIM Tag All")
                    {
                        MainInstruction = "Tag All could not start", MainContent = "It failed at: " + stage, ExpandedContent = err.ToString(),
                    };
                    dialog.Show();
                }
                catch (Exception)
                {
                }
                return Result.Failed;
            }
        }
    }
}
