using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>
    /// PDFs of a model's sheets for the Revit Viewer, made by Revit's own exporter from the temporary copy. Those of the sets ticked in Publish
    /// Settings (Collaborate tab), or every sheet when the model has none ticked.
    /// </summary>
    internal static class I2rSheetReader
    {
        /// <summary>What it came to, in a line. Trouble with one sheet costs only that sheet.</summary>
        internal static string Make(Document doc, string model, string scene, Action<int, int> progress, Action<string> note)
        {
            Stopwatch clock = Stopwatch.StartNew();
            var sheets = new I2rSheets();
            List<ViewSheet> chosen = Published(doc, note);
            sheets.Published = chosen.Count > 0;
            if (chosen.Count == 0)
                using (var all = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet))) chosen = all.Cast<ViewSheet>().ToList();
            chosen = chosen.Where(one => !one.IsPlaceholder && one.CanBePrinted).OrderBy(one => one.SheetNumber, Comparer<string>.Create(Natural)).ToList();
            sheets.All = chosen.Count;
            note("sheets: " + chosen.Count + (sheets.Published ? " in the model's publish settings" : " in the model, which has no publish settings with sheets"));
            if (chosen.Count > 0) sheets.LinksMissing = Links(doc, model, note);
            sheets.Write(scene);
            string folder = I2rScene.FilesOf(scene);
            for (int index = 0; index < chosen.Count; index++)
            {
                progress(index, chosen.Count);
                ViewSheet sheet = chosen[index];
                var one = new I2rSheet { Number = sheet.SheetNumber ?? "", Name = sheet.Name ?? "" };
                try
                {
                    one.Revision = sheet.get_Parameter(BuiltInParameter.SHEET_CURRENT_REVISION)?.AsString() ?? "";
                    string name = "sheet" + (index + 1).ToString("0000", CultureInfo.InvariantCulture);
                    // One at a time with Combine on: the only way to have a say in the file's name.
                    using (var options = new PDFExportOptions
                    {
                        Combine = true, FileName = name, PaperFormat = ExportPaperFormat.Default, ZoomType = ZoomType.Zoom, ZoomPercentage = 100, PaperPlacement = PaperPlacementType.Center,
                        ColorDepth = ColorDepthType.Color, RasterQuality = RasterQualityType.High, AlwaysUseRaster = false, StopOnError = false,
                        ViewLinksInBlue = false, HideReferencePlane = true, HideScopeBoxes = true, HideCropBoundaries = true, HideUnreferencedViewTags = true,
                    }) doc.Export(folder, new List<ElementId> { sheet.Id }, options);
                    if (new FileInfo(Path.Combine(folder, name + ".pdf")) is FileInfo made && made.Exists && made.Length > 0) one.File = made.Name;
                    else one.Trouble = "Revit made no PDF of it";
                }
                catch (Exception error) { one.Trouble = error.Message; }
                if (one.Trouble.Length > 0) note("sheet " + one.Number + " could not be read: " + one.Trouble);
                sheets.Sheets.Add(one);
                sheets.Write(scene);
            }
            progress(chosen.Count, chosen.Count);
            sheets.Finished = true;
            sheets.Write(scene);
            string text = sheets.Sheets.Count(one => one.File.Length > 0) + " of " + chosen.Count + " sheets, " + clock.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s";
            note("sheets: " + text);
            return text;
        }

        /// <summary>The sheets of the sets ticked in Publish Settings.</summary>
        private static List<ViewSheet> Published(Document doc, Action<string> note)
        {
            var found = new Dictionary<ElementId, ViewSheet>();
            foreach (ViewSheetSet set in PublishedSets(doc, note))
                try
                {
                    int before = found.Count;
                    foreach (View view in set.Views) if (view is ViewSheet sheet) found[sheet.Id] = sheet;
                    note("sheets: published set " + set.Name + ", " + (found.Count - before) + " more sheets");
                }
                catch (Exception error) { note("sheets: a published set could not be read: " + error.Message); }
            return found.Values.ToList();
        }

        /// <summary>The sets ticked in Publish Settings. Revit keeps their ids in a schema of its own on the project information. Night Shift asks for these too.</summary>
        internal static List<ViewSheetSet> PublishedSets(Document doc, Action<string> note)
        {
            var found = new List<ViewSheetSet>();
            try
            {
                foreach (Schema schema in Schema.ListSchemas().Where(one => one.SchemaName == "ExportViewSheetSetListSchema"))
                {
                    Entity entity = doc.ProjectInformation.GetEntity(schema);
                    if (entity == null || !entity.IsValid()) continue;
                    foreach (Field field in schema.ListFields().Where(one => one.ContainerType == ContainerType.Array))
                    {
                        IEnumerable ids = field.ValueType == typeof(int) ? entity.Get<IList<int>>(field) : field.ValueType == typeof(ElementId) ? (IEnumerable)entity.Get<IList<ElementId>>(field) : null;
                        if (ids == null) { note("sheets: the publish settings are kept as " + field.ValueType.Name + ", which is not known"); continue; }
                        foreach (object id in ids)
                        {
                            if (doc.GetElement(id as ElementId ?? RevitCompat.Id((int)id)) is ViewSheetSet set && found.All(one => one.Id != set.Id)) found.Add(set);
                        }
                    }
                }
            }
            catch (Exception error) { note("sheets: the publish settings could not be read: " + error.Message); }
            return found;
        }

        /// <summary>The copy lies elsewhere than the model, so links given by where they are from there are not found. How many are still not there.</summary>
        private static int Links(Document doc, string model, Action<string> note)
        {
            int without = 0;
            List<RevitLinkType> types;
            using (var all = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkType))) types = all.Cast<RevitLinkType>().Where(one => !one.IsNestedLink).ToList();
            foreach (RevitLinkType type in types)
            {
                string name = "";
                try
                {
                    name = type.Name;
                    if (RevitLinkType.IsLoaded(doc, type.Id)) continue;
                    ExternalFileReference reference = type.IsExternalFileReference() ? type.GetExternalFileReference() : null;
                    // Unloaded on purpose: the sheets are meant to be without it.
                    if (reference != null && reference.GetLinkedFileStatus() == LinkedFileStatus.Unloaded) continue;
                    string path = reference == null ? "" : ModelPathUtils.ConvertModelPathToUserVisiblePath(reference.GetPath()), home = Path.GetDirectoryName(model);
                    string there = new[] { path.Length == 0 ? "" : Path.GetFullPath(Path.Combine(home, path)), Path.Combine(home, path.Length == 0 ? name : Path.GetFileName(path)) }.FirstOrDefault(File.Exists);
                    if (there != null)
                    {
                        type.LoadFrom(ModelPathUtils.ConvertUserVisiblePathToModelPath(there), new WorksetConfiguration());
                        if (RevitLinkType.IsLoaded(doc, type.Id)) { note("sheets: link " + name + " loaded from " + there); continue; }
                    }
                    note("sheets: link " + name + " was not found" + (path.Length > 0 ? ": " + path : ""));
                }
                catch (Exception error) { note("sheets: link " + name + " could not be loaded: " + error.Message); }
                without++;
            }
            return without;
        }

        /// <summary>A-2 before A-10.</summary>
        internal static int Natural(string one, string other)
        {
            one = one ?? ""; other = other ?? "";
            int a = 0, b = 0;
            while (a < one.Length && b < other.Length)
            {
                int compared;
                if (char.IsDigit(one[a]) && char.IsDigit(other[b]))
                {
                    int endA = a, endB = b;
                    while (endA < one.Length && char.IsDigit(one[endA])) endA++;
                    while (endB < other.Length && char.IsDigit(other[endB])) endB++;
                    string x = one.Substring(a, endA - a).TrimStart('0'), y = other.Substring(b, endB - b).TrimStart('0');
                    compared = x.Length != y.Length ? x.Length - y.Length : string.CompareOrdinal(x, y);
                    a = endA; b = endB;
                }
                else compared = char.ToUpperInvariant(one[a++]).CompareTo(char.ToUpperInvariant(other[b++]));
                if (compared != 0) return compared;
            }
            return (one.Length - a) - (other.Length - b);
        }
    }
}
