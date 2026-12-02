using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.TransferSingle;
using RevoBIM.UI.TransferSingle;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Transfer Single: copies settings and standards (Transfer Settings tab) and loadable families (Transfer Families tab)
    /// from any project open in the session, links included, into the ticked models open for editing. New RevoBIM tool, no
    /// pyRevit original. Modeless; every write goes through an ExternalEvent. Code in Tools\TransferSingle\, window in
    /// UI\TransferSingle\. A failure names its stage and writes %APPDATA%\RevoBIM\transfer_single_last_error.txt.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class TransferSingleCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "reading the project";
            try
            {
                UIApplication uiapp = data.Application;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null || uidoc.Document.IsFamilyDocument)
                {
                    Fail(stage, "Open a project and run the tool again.", "");
                    return Result.Cancelled;
                }
                TsSettings.Load();

                stage = "existing window";
                TsWindow live = TsWindow.Current;
                if (live != null && !live.Closed)
                {
                    live.Relist(uiapp);
                    live.BringBack();
                    return Result.Succeeded;
                }

                stage = "showing the window";
                var window = new TsWindow(uiapp);
                TsWindow.Current = window;
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                TsWindow.Current = null;
                TsLog.Write("error at stage '" + stage + "': " + err);
                Fail(stage, "Transfer Single failed while " + stage + ".", err.ToString());
                return Result.Failed;
            }
        }

        private static void Fail(string stage, string text, string detail)
        {
            try
            {
                Directory.CreateDirectory(TsSettings.Dir());
                File.WriteAllText(TsSettings.ErrorPath(), TsSettings.BuildInfo() + "\nStage: " + stage + "\n\n" + text + "\n\n" + detail, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                string content = detail ?? "";
                new TaskDialog("RevoBIM - Transfer Single")
                {
                    MainInstruction = text,
                    MainContent = content.Length > 1800 ? content.Substring(0, 1800) : content,
                }.Show();
            }
            catch (Exception)
            {
            }
        }
    }
}
