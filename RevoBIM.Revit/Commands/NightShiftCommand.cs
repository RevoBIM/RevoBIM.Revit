using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.IfcExport;
using RevoBIM.Tools.ModelCleanup;
using RevoBIM.Tools.NightShift;
using RevoBIM.Tools.ProSheets;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Night Shift, from the BIM Tools dropdown. Notes down the open model for the RevoBIM Night Shift app (where it is, its worksets,
    /// sheet parameters, 3D views, templates and IFC setups) and opens the app. The model is only read.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class NightShiftCommand : IExternalCommand
    {
        private const int MostValues = 80;

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "NightShiftApp", "RevoBIM.NightShift.exe");
            if (!File.Exists(exe))
            {
                TaskDialog.Show("Night Shift", "The RevoBIM Night Shift app is not installed.\n\nRun the RevoBIM Tools installer again and tick Night Shift.");
                return Result.Cancelled;
            }
            string card = "";
            Document doc = data.Application.ActiveUIDocument?.Document;
            if (doc != null && !doc.IsFamilyDocument)
            {
                if (doc.PathName.Length == 0 || doc.IsDetached) TaskDialog.Show("Night Shift", "This model has not been saved" + (doc.IsDetached ? " since it was detached" : "") + ", so Night Shift could not open it later. Save it and press Night Shift again to add it.");
                else
                    try { card = Read(doc, data.Application.Application.VersionNumber).Store(); }
                    catch (Exception error) { TaskDialog.Show("Night Shift", "The model could not be added to Night Shift: " + error.Message); }
            }
            try { Process.Start(new ProcessStartInfo(exe, card.Length > 0 ? "--model \"" + card + "\"" : "") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) }); }
            catch (Exception error)
            {
                TaskDialog.Show("Night Shift", "The app could not be started: " + error.Message);
                return Result.Cancelled;
            }
            return Result.Succeeded;
        }

        private static NsCard Read(Document doc, string year)
        {
            var card = new NsCard { Year = year };
            if (doc.IsModelInCloud)
            {
                ModelPath cloud = doc.GetCloudModelPath();
                card.Model = new NsModel { Name = doc.Title, Region = cloud.Region, Project = cloud.GetProjectGUID().ToString(), Model = cloud.GetModelGUID().ToString() };
            }
            else
            {
                string path = doc.IsWorkshared ? McuModel.VisiblePath(McuModel.CentralPath(doc)) : "";
                if (path.Length == 0) path = doc.PathName;
                card.Model = new NsModel { Name = Path.GetFileNameWithoutExtension(path), Path = path };
            }
            if (doc.IsWorkshared) card.Worksets = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).Select(workset => workset.Name).OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
            // With their ids, so a shift or wake-up can choose worksets by name before the model opens, without reading it from Autodesk Docs first.
            NsModels.RememberWorksets(doc, card.Model, new NsShift(), line => { });

            List<PsModel.Row> sheets = PsModel.ReadRows(doc).Where(row => !row.IsPlaceholder).ToList();
            Dictionary<string, HashSet<long>> sets = PsModel.ReadSheetSets(doc);
            card.Sets = sets.Keys.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
            card.Published = Tools.IfcToRevit.I2rSheetReader.PublishedSets(doc, note => { }).Select(set => set.Name).ToList();
            if (sets.Count > 0) card.Fields[NsRule.SheetSet] = card.Sets;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (PsModel.Row row in sheets) names.UnionWith(PsModel.ParameterNames(row.Element));
            foreach (string name in names.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase))
            {
                // Values worth choosing from: some, and not a different one on every sheet.
                List<string> values = sheets.Select(row => PsModel.ParamText(row.Element, name)).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct().Take(MostValues + 1).ToList();
                if (values.Count == 0) continue;
                values = values.Count > MostValues ? new List<string>() : values.OrderBy(value => PsModel.NaturalKey(value)).ToList();
                card.Fields[name] = values.Where(value => value.Length < 200).ToList();
            }
            card.Views = PsModel.ReadRows(doc, "views").Where(PsModel.IsThreeD).Select(row => row.Name).Distinct().ToList();
            card.Templates = PsProjectTemplates.Read(doc).Templates.Keys.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
            card.Setups = IfcSetups.Labels(doc);
            return card;
        }
    }
}
