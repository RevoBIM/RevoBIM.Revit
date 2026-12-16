using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Input;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Tools.OpenCadLink;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Open CAD Link (new, not in pyRevit; after RushForth Tools' Open CAD Link): opens the source file of each selected CAD
    /// link (DWG, DXF, DGN...) in the app Windows has for it - each distinct file once however many links point at it. With no
    /// CAD link selected it asks for one to be picked. Ctrl + click shows the files in File Explorer instead. Missing files,
    /// imports, cloud and Desktop Connector paths are explained in one dialog, with the paths to copy. Logic in
    /// Tools\OpenCadLink\; every run rewrites %APPDATA%\RevoBIM\logs\open_cad_link.txt.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class OpenCadLinkCommand : IExternalCommand
    {
        /// <summary>True for Open CAD File Folder: show the files in File Explorer rather than open them.</summary>
        protected virtual bool FolderMode => false;

        private string ToolName => FolderMode ? "Open CAD File Folder" : "Open CAD Link";

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var log = new List<string>();
            string stage = "reading the selection";
            try
            {
                UIDocument uidoc = data.Application.ActiveUIDocument;
                if (uidoc == null || uidoc.Document == null)
                {
                    TaskDialog.Show(OclCore.Title, "No model is open. Open a model, select a CAD link and run the tool again.");
                    return Result.Cancelled;
                }
                Document doc = uidoc.Document;
                bool folders = FolderMode || CtrlHeld();
                log.Add(ToolName + " | model: " + doc.Title + " | " +
                        (FolderMode ? "show in folder" : folders ? "Ctrl held: show in folder" : "open the files"));

                ICollection<ElementId> ids = uidoc.Selection.GetElementIds();
                List<OclSource> sources = OclRevit.Read(doc, ids);
                log.Add("selected: " + ids.Count + " element(s), " + sources.Count + " CAD type(s) among them");

                if (sources.Count == 0)
                {
                    stage = "picking a CAD link";
                    Reference picked;
                    try
                    {
                        picked = uidoc.Selection.PickObject(ObjectType.Element, new OclRevit.CadFilter(),
                            ToolName + ": pick a linked CAD file in the view (Esc to cancel)");
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                    {
                        log.Add("pick cancelled");
                        OclCore.WriteLog(log);
                        return Result.Cancelled;
                    }
                    sources = OclRevit.Read(doc, new[] { picked.ElementId });
                    log.Add("picked: " + picked.ElementId.Value);
                }

                stage = "finding the files";
                foreach (OclSource source in sources)
                {
                    OclCore.Resolve(source);
                    log.AddRange(OclCore.Describe(source));
                }
                List<string> files = OclCore.DistinctFiles(sources);
                // Folders: one File Explorer window per folder, not per file.
                if (folders)
                    files = files.GroupBy(f => System.IO.Path.GetDirectoryName(f), StringComparer.OrdinalIgnoreCase)
                                 .Select(group => group.First()).ToList();

                if (files.Count > OclCore.AskAbove)
                {
                    var ask = new TaskDialog(OclCore.Title)
                    {
                        MainInstruction = folders ? "Open " + files.Count + " File Explorer windows?" : "Open " + files.Count + " CAD files?",
                        MainContent = string.Join("\n", files.Select(f => System.IO.Path.GetFileName(f))),
                        CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                        DefaultButton = TaskDialogResult.Yes,
                    };
                    if (ask.Show() != TaskDialogResult.Yes)
                    {
                        log.Add("the user chose not to open " + files.Count + " files");
                        OclCore.WriteLog(log);
                        return Result.Cancelled;
                    }
                }

                stage = "opening the files";
                var failed = new List<string>();
                foreach (string file in files)
                {
                    string why = folders ? OclCore.ShowInFolder(file) : OclCore.OpenFile(file);
                    log.Add((why == null ? "opened " : "FAILED ") + file + (why == null ? "" : ": " + why));
                    if (why != null) failed.Add(System.IO.Path.GetFileName(file) + ": " + why);
                }

                List<OclSource> problems = sources.Where(s => s.File == null).ToList();
                if (problems.Count > 0 || failed.Count > 0)
                    ShowProblems(sources, problems, failed, files.Count - failed.Count, folders);

                OclCore.WriteLog(log);
                return files.Count > failed.Count ? Result.Succeeded : Result.Cancelled;
            }
            catch (Exception err)
            {
                log.Add("FAILED while " + stage + ": " + err);
                OclCore.WriteLog(log);
                TaskDialog.Show(OclCore.Title, ToolName + " failed while " + stage + ".\n\n" + err.Message +
                                               "\n\nDetails: " + OclCore.LogPath());
                return Result.Failed;
            }
        }

        /// <summary>One dialog for everything that could not be opened, with the paths to copy and the folder that is there.</summary>
        private static void ShowProblems(List<OclSource> sources, List<OclSource> problems, List<string> failed, int opened, bool folders)
        {
            var text = new StringBuilder();
            foreach (OclSource source in problems)
                text.Append("• ").Append(source.TypeName).Append(": ").Append(source.Problem).Append("\n\n");
            foreach (string line in failed)
                text.Append("• Could not ").Append(folders ? "show " : "open ").Append(line).Append("\n\n");

            int notOpened = problems.Count + failed.Count;
            var dialog = new TaskDialog(OclCore.Title)
            {
                MainInstruction = opened > 0
                    ? opened + " file" + (opened == 1 ? "" : "s") + (folders ? " shown" : " opened") + ", " + notOpened + " could not be"
                    : notOpened == 1 ? "The CAD file could not be " + (folders ? "shown" : "opened") : "None of the CAD files could be " + (folders ? "shown" : "opened"),
                MainContent = text.ToString().TrimEnd(),
                FooterText = "Details: " + OclCore.LogPath(),
                CommonButtons = TaskDialogCommonButtons.Close,
            };
            string folder = problems.Select(OclCore.NearestFolder).FirstOrDefault(f => f != null);
            if (folder != null)
                dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Show the folder that is there", folder);
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Copy the paths", "Every CAD link's stored path and where it was looked for");

            TaskDialogResult result = dialog.Show();
            if (result == TaskDialogResult.CommandLink1 && folder != null)
            {
                OclCore.ShowInFolder(folder);
            }
            else if (result == TaskDialogResult.CommandLink2)
            {
                var paths = new StringBuilder();
                foreach (OclSource source in sources)
                    foreach (string line in OclCore.Describe(source)) paths.AppendLine(line);
                try
                {
                    System.Windows.Clipboard.SetText(paths.ToString());
                }
                catch (Exception)
                {
                }
            }
        }

        private static bool CtrlHeld()
        {
            try
            {
                return (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Open CAD File Folder: Open CAD Link's flow, but each selected CAD link's file is shown, selected, in File Explorer
    /// (one window per folder). A missing file's dialog offers the nearest folder that is there.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class OpenCadFileFolderCommand : OpenCadLinkCommand
    {
        protected override bool FolderMode => true;
    }

    /// <summary>Open CAD Link's buttons: enabled whenever a model (project or family) is open.</summary>
    public class OpenCadLinkAvailability : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication app, CategorySet selectedCategories)
        {
            return app.ActiveUIDocument?.Document != null;
        }
    }
}
