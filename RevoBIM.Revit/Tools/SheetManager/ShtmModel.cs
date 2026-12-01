using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.SheetManager
{
    /// <summary>Everything that reads the Revit model, in one pass per collector (port of shtm_model.py).</summary>
    public static class ShtmModel
    {
        public static ElementId NewId(long value)
        {
            return RevitCompat.Id(value);
        }

        public static long Eid(ElementId id)
        {
            return id == null ? 0 : id.Value;
        }

        public static string Text(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The value of a parameter as the user would read it.</summary>
        public static string ParamText(Parameter param)
        {
            if (param == null) return "";
            try
            {
                if (param.StorageType == StorageType.String) return param.AsString() ?? "";
                string text = param.AsValueString();
                if (!string.IsNullOrEmpty(text)) return text;
                if (param.StorageType == StorageType.Integer) return param.AsInteger().ToString(CultureInfo.InvariantCulture);
                if (param.StorageType == StorageType.Double) return ShtmCore.FloatText(param.AsDouble());
                if (param.StorageType == StorageType.ElementId) return Text(Eid(param.AsElementId()));
            }
            catch (Exception)
            {
            }
            return "";
        }

        /// <summary>GetParameters first: a family can carry two parameters of the same name, one of them read only.</summary>
        public static Parameter FindParameter(Element element, string name)
        {
            Parameter best = null;
            try
            {
                foreach (Parameter param in element.GetParameters(name))
                {
                    if (!param.IsReadOnly) return param;
                    if (best == null) best = param;
                }
            }
            catch (Exception)
            {
            }
            if (best != null) return best;
            try
            {
                return element.LookupParameter(name);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string ElementName(Element element)
        {
            try
            {
                return element == null ? "" : element.Name ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static string SheetNumber(ViewSheet sheet)
        {
            try
            {
                return sheet.SheetNumber ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        // ====================== the browser organisation ======================

        public static string ParameterNameFromId(Document doc, ElementId id)
        {
            long value = Eid(id);
            if (value == 0) return "";
            if (value < 0)
            {
                try
                {
                    string label = LabelUtils.GetLabelFor((BuiltInParameter)(int)value);
                    if (!string.IsNullOrEmpty(label)) return label;
                }
                catch (Exception)
                {
                }
                return "";
            }
            try
            {
                Element element = doc.GetElement(id);
                if (element != null) return ElementName(element);
            }
            catch (Exception)
            {
            }
            return "";
        }

        /// <summary>The grouping parameters the project browser is using for sheets, outermost first.</summary>
        public static List<string> BrowserOrganisation(Document doc)
        {
            var names = new List<string>();
            BrowserOrganization org;
            try
            {
                org = BrowserOrganization.GetCurrentBrowserOrganizationForSheets(doc);
            }
            catch (Exception)
            {
                return names;
            }
            if (org == null) return names;
            ViewSheet sheet = null;
            try
            {
                sheet = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().FirstOrDefault();
            }
            catch (Exception)
            {
            }
            if (sheet == null) return names;
            try
            {
                foreach (FolderItemInfo item in org.GetFolderItems(sheet.Id))
                {
                    string name = ParameterNameFromId(doc, GetFolderParameterId(item));
                    if (name.Length > 0 && !names.Contains(name)) names.Add(name);
                }
            }
            catch (Exception)
            {
            }
            return names;
        }

        private static ElementId GetFolderParameterId(FolderItemInfo item)
        {
            try
            {
                // FolderItemInfo.ElementId is the grouping parameter's id (the pyRevit tool called a GetFolderParameterId that the
                // API does not have, so its read always came back empty and fell through to Settings or the BGL four)
                // deprecated in Revit 2026 (still present in 2027) in favour of a grouping path; one level is all this needs
#pragma warning disable CS0618
                return item.ElementId;
#pragma warning restore CS0618
            }
            catch (Exception)
            {
                return ElementId.InvalidElementId;
            }
        }

        public static string BrowserOrganisationName(Document doc)
        {
            try
            {
                BrowserOrganization org = BrowserOrganization.GetCurrentBrowserOrganizationForSheets(doc);
                if (org != null) return ElementName(org);
            }
            catch (Exception)
            {
            }
            return "";
        }

        // ====================== sheets ======================

        /// <summary>Every parameter a sheet in this project carries, by name.</summary>
        public static List<string> SheetParameterNames(Document doc)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
                    foreach (Parameter param in sheet.Parameters)
                    {
                        try
                        {
                            names.Add(param.Definition.Name);
                        }
                        catch (Exception)
                        {
                        }
                    }
            }
            catch (Exception)
            {
            }
            return names.OrderBy(n => n.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        /// <summary>One record per sheet, with every parameter value read once.</summary>
        public static List<ShtmSheet> ReadSheets(Document doc, Dictionary<string, string> settings)
        {
            bool includePlaceholders = ShtmCore.AsBool(ShtmCore.Get(settings, "include_placeholders"));
            bool onlyInList = ShtmCore.AsBool(ShtmCore.Get(settings, "only_in_sheet_list"));
            var sheets = new List<ShtmSheet>();
            List<ViewSheet> collected;
            try
            {
                collected = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().ToList();
            }
            catch (Exception)
            {
                collected = new List<ViewSheet>();
            }
            Dictionary<long, int> counts = PlacedCounts(doc);
            foreach (ViewSheet sheet in collected)
            {
                bool placeholder = false;
                try
                {
                    placeholder = sheet.IsPlaceholder;
                }
                catch (Exception)
                {
                }
                if (placeholder && !includePlaceholders) continue;
                if (onlyInList)
                {
                    Parameter scheduled = sheet.get_Parameter(BuiltInParameter.SHEET_SCHEDULED);
                    if (scheduled != null && scheduled.AsInteger() == 0) continue;
                }
                var record = new ShtmSheet
                {
                    Id = Eid(sheet.Id), Key = Text(Eid(sheet.Id)), Number = SheetNumber(sheet), Name = ElementName(sheet), Placeholder = placeholder,
                };
                try
                {
                    foreach (Parameter param in sheet.Parameters)
                    {
                        string name;
                        try
                        {
                            name = param.Definition.Name;
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        string text = ParamText(param);
                        string held;
                        if (!record.Values.TryGetValue(name, out held) || (string.IsNullOrEmpty(held) && text.Length > 0)) record.Values[name] = text;
                        try
                        {
                            if (param.IsReadOnly) record.ReadOnly.Add(name);
                            else record.ReadOnly.Remove(name);
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                catch (Exception)
                {
                }
                int views;
                counts.TryGetValue(record.Id, out views);
                record.Views = views;
                record.Values["Sheet Number"] = record.Number;
                record.Values["Sheet Name"] = record.Name;
                record.Values["Views on sheet"] = views.ToString(CultureInfo.InvariantCulture);
                record.ReadOnly.Remove("Sheet Number");
                record.ReadOnly.Remove("Sheet Name");
                record.ReadOnly.Add("Views on sheet");
                sheets.Add(record);
            }
            return sheets.OrderBy(r => r.Number, ShtmCore.Natural).ToList();
        }

        /// <summary>How many viewports and schedule instances sit on each sheet.</summary>
        public static Dictionary<long, int> PlacedCounts(Document doc)
        {
            var counts = new Dictionary<long, int>();
            try
            {
                foreach (Viewport viewport in new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>())
                {
                    long key = Eid(viewport.SheetId);
                    int count;
                    counts.TryGetValue(key, out count);
                    counts[key] = count + 1;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                foreach (ScheduleSheetInstance instance in new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>())
                {
                    try
                    {
                        if (instance.IsTitleblockRevisionSchedule) continue;
                    }
                    catch (Exception)
                    {
                    }
                    long key = Eid(instance.OwnerViewId);
                    int count;
                    counts.TryGetValue(key, out count);
                    counts[key] = count + 1;
                }
            }
            catch (Exception)
            {
            }
            return counts;
        }

        /// <summary>Every value that parameter already holds across the project's sheets.</summary>
        public static List<string> ProjectValues(Document doc, string parameterName)
        {
            var values = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
                {
                    string text = ParamText(FindParameter(sheet, parameterName));
                    if (text.Length > 0) values.Add(text);
                }
            }
            catch (Exception)
            {
            }
            return values.OrderBy(v => v, ShtmCore.Natural).ToList();
        }

        // ====================== views ======================

        public static string ViewKind(View view)
        {
            if (view is ViewSchedule) return "schedule";
            try
            {
                if (view.ViewType == ViewType.Legend) return "legend";
                if (view.ViewType == ViewType.DraftingView) return "drafting";
            }
            catch (Exception)
            {
            }
            return "model";
        }

        public static long PrimaryOf(View view)
        {
            try
            {
                long primary = Eid(view.GetPrimaryViewId());
                if (primary > 0) return primary;
            }
            catch (Exception)
            {
            }
            return 0;
        }

        public static string ViewTypeName(View view)
        {
            try
            {
                return view.ViewType.ToString();
            }
            catch (Exception)
            {
                return "View";
            }
        }

        /// <summary>Every non-template view, keyed by id.</summary>
        public static Dictionary<long, ShtmView> ReadViews(Document doc)
        {
            var views = new Dictionary<long, ShtmView>();
            try
            {
                foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                {
                    try
                    {
                        if (view.IsTemplate) continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    long key = Eid(view.Id);
                    views[key] = new ShtmView { Id = key, Name = ElementName(view), Kind = ViewKind(view), Type = ViewTypeName(view), Primary = PrimaryOf(view) };
                }
            }
            catch (Exception)
            {
            }
            return views;
        }

        /// <summary>What is on each of the given sheets: viewports and schedules (title block revision schedules left out).</summary>
        public static List<ShtmPlacement> PlacedOnSheets(Document doc, IEnumerable<long> sheetIds)
        {
            var wanted = new HashSet<long>(sheetIds);
            var viewports = new List<ShtmPlacement>();
            var schedules = new List<ShtmPlacement>();
            try
            {
                foreach (Viewport viewport in new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>())
                {
                    long sheet = Eid(viewport.SheetId);
                    if (!wanted.Contains(sheet)) continue;
                    viewports.Add(new ShtmPlacement { Sheet = sheet, View = Eid(viewport.ViewId), Kind = "viewport", Src = Eid(viewport.Id) });
                }
            }
            catch (Exception)
            {
            }
            try
            {
                foreach (ScheduleSheetInstance instance in new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>())
                {
                    try
                    {
                        if (instance.IsTitleblockRevisionSchedule) continue;
                    }
                    catch (Exception)
                    {
                    }
                    long sheet = Eid(instance.OwnerViewId);
                    if (!wanted.Contains(sheet)) continue;
                    schedules.Add(new ShtmPlacement { Sheet = sheet, View = Eid(instance.ScheduleId), Kind = "schedule", Src = Eid(instance.Id) });
                }
            }
            catch (Exception)
            {
            }
            viewports.AddRange(schedules);
            return viewports;
        }

        /// <summary>The browser grouping parameters: Settings, then the project browser's own, then the BGL four.</summary>
        public static List<string> GroupingParameters(Document doc, Dictionary<string, string> settings)
        {
            List<string> names = ShtmCore.SplitList(ShtmCore.Get(settings, "grouping_parameters"));
            if (names.Count == 0)
            {
                try
                {
                    names = BrowserOrganisation(doc);
                }
                catch (Exception)
                {
                    names = new List<string>();
                }
            }
            return names.Count > 0 ? names : new List<string>(ShtmCore.DefaultGrouping);
        }

        /// <summary>Templates grouped by the view type they can be put on: {type: [(id, name)]}, by name.</summary>
        public static Dictionary<string, List<KeyValuePair<long, string>>> ViewTemplates(Document doc)
        {
            var grouped = new Dictionary<string, List<KeyValuePair<long, string>>>(StringComparer.Ordinal);
            try
            {
                foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                {
                    try
                    {
                        if (!view.IsTemplate) continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    string key = ViewTypeName(view);
                    List<KeyValuePair<long, string>> list;
                    if (!grouped.TryGetValue(key, out list)) grouped[key] = list = new List<KeyValuePair<long, string>>();
                    list.Add(new KeyValuePair<long, string>(Eid(view.Id), ElementName(view)));
                }
            }
            catch (Exception)
            {
            }
            foreach (string key in grouped.Keys.ToList()) grouped[key] = grouped[key].OrderBy(t => t.Value, ShtmCore.Natural).ToList();
            return grouped;
        }

        /// <summary>The title block (type id, instance id) on a sheet.</summary>
        public static long[] TitleblockOf(Document doc, long sheetId)
        {
            try
            {
                foreach (Element instance in new FilteredElementCollector(doc, NewId(sheetId)).OfCategory(BuiltInCategory.OST_TitleBlocks)
                                                                                               .WhereElementIsNotElementType())
                    return new[] { Eid(instance.GetTypeId()), Eid(instance.Id) };
            }
            catch (Exception)
            {
            }
            return new long[] { 0, 0 };
        }

        // ====================== worksharing ======================

        public static bool IsWorkshared(Document doc)
        {
            try
            {
                return doc.IsWorkshared;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Two different things lock an element and both are asked about.</summary>
        public static string LockedBy(Document doc, Element element)
        {
            if (!IsWorkshared(doc)) return "";
            try
            {
                if (WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
                {
                    WorksharingTooltipInfo info = WorksharingUtils.GetWorksharingTooltipInfo(doc, element.Id);
                    return "borrowed by " + (string.IsNullOrEmpty(info.Owner) ? "another user" : info.Owner);
                }
            }
            catch (Exception)
            {
            }
            try
            {
                Workset workset = doc.GetWorksetTable().GetWorkset(element.WorksetId);
                string owner = workset.Owner;
                if (!string.IsNullOrWhiteSpace(owner) && owner != doc.Application.Username)
                    return "workset \"" + workset.Name + "\" is owned by " + owner;
            }
            catch (Exception)
            {
            }
            return "";
        }

        /// <summary>Borrow before writing: an element not borrowed writes nothing and says nothing.</summary>
        public static void Borrow(Document doc, IEnumerable<long> elementIds)
        {
            if (!IsWorkshared(doc)) return;
            var ids = elementIds.Where(i => i != 0).Distinct().Select(NewId).ToList();
            if (ids.Count == 0) return;
            try
            {
                WorksharingUtils.CheckoutElements(doc, ids);
            }
            catch (Exception)
            {
            }
        }
    }
}
