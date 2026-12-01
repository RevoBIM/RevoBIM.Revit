using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.SheetManager;
using RevoBIM.UI.SheetManager;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Sheet Manager: every sheet in the project in one table, with grouping, filters, staged editing, an Excel round trip, and
    /// template-driven duplication of sheets with the views on them. Port of the pyRevit tool (version 1.10.0), staged like script.py: a
    /// failure names its stage and is written to %APPDATA%\RevoBIM\sheet_manager_last_error.txt. Code in Tools\SheetManager\, windows
    /// in UI\SheetManager\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class SheetManagerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string stage = "reading the project";
            try
            {
                UIApplication uiapp = data.Application;
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null) throw new InvalidOperationException("no document is open");
                Document doc = uidoc.Document;

                // what is selected in Revit right now - sheets picked in the Project Browser come through here
                List<long> picked;
                try
                {
                    picked = uidoc.Selection.GetElementIds().Select(ShtmModel.Eid).ToList();
                }
                catch (Exception)
                {
                    picked = new List<long>();
                }

                stage = "showing the window";
                ShtmWindow open = ShtmWindow.Current;
                if (open != null)
                {
                    try
                    {
                        if (open.Window.IsVisible)
                        {
                            open.BringForward();
                            // opened again with sheets selected: the open window takes them
                            if (picked.Count > 0) open.UseRevitSelection(picked, true);
                            return Result.Succeeded;
                        }
                    }
                    catch (Exception)
                    {
                    }
                    ShtmWindow.Current = null;
                }
                Dictionary<string, string> settings = ShtmCore.LoadSettings();
                var window = new ShtmWindow(uiapp, doc, settings, picked);
                window.Show();
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                ShtmWindow.Current = null;
                ShtmCore.WriteError(stage, error.ToString());
                try
                {
                    string text = error.ToString();
                    new TaskDialog("RevoBIM Sheet Manager")
                    {
                        MainInstruction = "Sheet Manager could not start",
                        MainContent = "It failed at the '" + stage + "' stage.\n\n" + (text.Length > 1800 ? text.Substring(text.Length - 1800) : text),
                        FooterText = "The same text is in %APPDATA%\\RevoBIM\\sheet_manager_last_error.txt",
                    }.Show();
                }
                catch (Exception)
                {
                }
                return Result.Failed;
            }
        }
    }
}
