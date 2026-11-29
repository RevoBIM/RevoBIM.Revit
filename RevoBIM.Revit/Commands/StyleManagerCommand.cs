using System;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.UI;
using RevoBIM.Tools.StyleManager;
using RevoBIM.UI.StyleManager;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Style Manager: one window for object styles, line styles and patterns, filled regions and fill patterns, materials and
    /// appearance assets, filters, view templates, viewports, scope boxes, tag styles, text styles and fonts, dimension styles
    /// and arrowheads, parameters and global parameters. Audit, find duplicates, merge, rename in place or in bulk, delete with an
    /// impact warning, Excel round trip; every edit is staged until APPLY CHANGES and written in one transaction. Port of the
    /// pyRevit tool (version 4.10.0). Modeless: every read and write runs in an ExternalEvent. Code in Tools\StyleManager\,
    /// windows in UI\StyleManager\.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class StyleManagerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, Autodesk.Revit.DB.ElementSet elements)
        {
            string stage = "starting up";
            try
            {
                stage = "bringing the open window forward";
                SmWindow existing = SmWindow.Current;
                if (existing != null)
                {
                    try
                    {
                        if (existing.Window.WindowState == System.Windows.WindowState.Minimized)
                            existing.Window.WindowState = System.Windows.WindowState.Normal;
                        existing.Window.Activate();
                        existing.Window.Focus();
                        return Result.Succeeded;
                    }
                    catch (Exception)
                    {
                        SmWindow.Current = null;
                    }
                }
                stage = "reaching Revit";
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null || uidoc.Document.IsFamilyDocument)
                {
                    TaskDialog.Show("RevoBIM Style Manager", "Open a project document first.");
                    return Result.Cancelled;
                }
                SmRunner.App = data.Application;
                stage = "building the window";
                var tool = new SmWindow();
                try { tool.CaptureEnvironment(data.Application); } catch (Exception) { }
                SmWindow.Current = tool;
                stage = "showing the window";
                tool.Show();
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                Report(stage, err.ToString());
                return Result.Failed;
            }
        }

        /// <summary>Says which stage failed, on screen and on disk.</summary>
        private static void Report(string stage, string errorText)
        {
            string text = "Stage: " + stage + "\n\n" + errorText;
            try
            {
                File.WriteAllText(SmCore.ErrorPath(), "style_manager " + SmCore.ToolVersion + "\n" + text + "\n\n" + SmCore.BuildInfo(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try
            {
                new TaskDialog("RevoBIM Style Manager")
                {
                    MainInstruction = "Style Manager stopped while: " + stage,
                    MainContent = "The details are saved in " + SmCore.ErrorPath(),
                    ExpandedContent = text.Length > 3500 ? text.Substring(text.Length - 3500) : text,
                }.Show();
            }
            catch (Exception)
            {
            }
        }
    }
}
