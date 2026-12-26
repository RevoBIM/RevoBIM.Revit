using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using RevoBIM.Helpers;
using RevoBIM.Tools.ModelCleanup;

namespace RevoBIM.Tools.TemplateBuilder
{
    /// <summary>
    /// Reads a project into categories and items. It only reads. The same code reads the main file for the window, the copy before
    /// and after it is stripped, and every finished template, so they can be compared.
    /// </summary>
    public sealed class TbScan
    {
        /// <summary>The order of removal: sheets, views, groups, model, links, project content, datums, view set-up, types, styles, parameters.</summary>
        private const int Sheets = 0, Views = 1, Groups = 2, Model = 3, Links = 4, Content = 5, Datums = 6, SetUp = 7, Types = 8, Styles = 9, Parameters = 10;

        private const string GSheets = "Sheets and views", GSetUp = "View set-up", GFamilies = "Families and types", GMep = "MEP", GStyles = "Styles",
                             GParameters = "Parameters", GModel = "Modelled elements", GDatums = "Datums", GContent = "Project content", GLinks = "Links and imports";

        private static readonly string[] GroupOrder = { GSheets, GSetUp, GFamilies, GMep, GStyles, GParameters, GModel, GDatums, GContent, GLinks };

        private static readonly HashSet<BuiltInCategory> MepTypes = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_FlexDuctCurves, BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_FlexPipeCurves, BuiltInCategory.OST_CableTray,
            BuiltInCategory.OST_Conduit, BuiltInCategory.OST_DuctInsulations, BuiltInCategory.OST_DuctLinings, BuiltInCategory.OST_PipeInsulations, BuiltInCategory.OST_PipeSegments, BuiltInCategory.OST_Wire,
        };

        private readonly Document doc;
        private readonly TbProject project = new TbProject();
        private readonly Dictionary<string, TbCategory> categories = new Dictionary<string, TbCategory>();
        /// <summary>Elements already in a category, so the general collectors take only what the particular ones left.</summary>
        private readonly HashSet<long> seen = new HashSet<long>();
        private HashSet<long> unused = new HashSet<long>();

        private TbScan(Document doc) { this.doc = doc; }

        public static TbProject Read(Document doc, Action<string> log)
        {
            var scan = new TbScan(doc);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            scan.Facts();
            try { scan.unused = new HashSet<long>(doc.GetUnusedElements(new HashSet<ElementId>()).Select(McuModel.Eid)); }
            catch (Exception error) { log("Revit could not list what is unused: " + error.Message); }
            // One part that cannot be read leaves its categories out, and so keeps them: nothing goes that is not listed.
            foreach (Action part in new Action[] { scan.ReadLinks, scan.ReadSheetsAndViews, scan.ReadSetUp, scan.ReadGroups, scan.ReadContent, scan.ReadDatums, scan.ReadMep, scan.ReadStyles, scan.ReadParameters, scan.ReadFamilies, scan.ReadModel })
            {
                try { part(); }
                catch (Exception error) { log("scan: " + part.Method.Name + " failed: " + error); }
            }
            scan.project.Categories = scan.categories.Values.Where(c => c.Items.Count > 0)
                .OrderBy(c => Array.IndexOf(GroupOrder, c.Group)).ThenBy(c => c.Group == GSheets ? c.Stage : 0).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (TbCategory category in scan.project.Categories) category.Items.Sort(ByFolderThenName);
            log("read " + doc.Title + " in " + watch.Elapsed.TotalSeconds.ToString("0.0") + " s: " + scan.project.Categories.Count + " categories, " + scan.project.Items.Count() + " items, " + scan.unused.Count + " unused");
            return scan.project;
        }

        private static int ByFolderThenName(TbItem a, TbItem b)
        {
            int folder = McuCore.NaturalCompare(a.Folder, b.Folder);
            return folder != 0 ? folder : McuCore.NaturalCompare(a.Name, b.Name);
        }

        // ---------------------------------------------------------- helpers

        private static T Try<T>(Func<T> read, T otherwise)
        {
            try { return read(); }
            catch (Exception) { return otherwise; }
        }

        private IEnumerable<T> All<T>() where T : Element
        {
            return Try(() => new FilteredElementCollector(doc).OfClass(typeof(T)).ToElements(), new List<Element>()).OfType<T>();
        }

        private string UidOf(ElementId id)
        {
            if (id == null || id == ElementId.InvalidElementId) return "";
            Element element = doc.GetElement(id);
            return element == null ? "" : element.UniqueId;
        }

        private TbCategory Category(string key, string group, string name, int stage, string start, bool canBeUnused = false)
        {
            TbCategory category;
            if (!categories.TryGetValue(key, out category))
                categories.Add(key, category = new TbCategory { Key = key, Group = group, Name = name, Stage = stage, Start = start, Mode = start, CanBeUnused = canBeUnused });
            return category;
        }

        private TbItem Add(TbCategory category, Element element, string name, string folder = "", string key = null)
        {
            long id = McuModel.Eid(element.Id);
            if (string.IsNullOrEmpty(name) || !seen.Add(id)) return null;
            var item = new TbItem { Uid = element.UniqueId, Name = name, Key = key ?? name, Folder = folder ?? "", Used = !unused.Contains(id) };
            item.Ids.Add(id);
            category.Items.Add(item);
            return item;
        }

        private static void Need(TbItem item, string uid)
        {
            if (item != null && !string.IsNullOrEmpty(uid) && !item.Needs.Contains(uid)) item.Needs.Add(uid);
        }

        // ---------------------------------------------------------- the file itself

        private void Facts()
        {
            project.Title = McuModel.ModelTitle(doc);
            project.Path = doc.PathName ?? "";
            project.Year = doc.Application.VersionNumber;
            project.User = Try(() => doc.Application.Username, Environment.UserName);
            project.Workshared = doc.IsWorkshared;
            project.Cloud = McuModel.IsCloud(doc);
            project.Modified = Try(() => doc.IsModified, true);
            project.Route = project.Cloud ? "on Autodesk Docs" : project.Workshared ? "workshared" : "not workshared";
            project.Stamp = StampOf(doc);
            foreach (Parameter parameter in doc.ProjectInformation.Parameters)
            {
                try
                {
                    if (parameter.StorageType != StorageType.String && parameter.StorageType != StorageType.Integer) continue;
                    if (parameter.Definition.GetDataType() == SpecTypeId.Boolean.YesNo) continue;
                    if (project.Parameters.Any(p => p.Name == parameter.Definition.Name)) continue;
                    project.Parameters.Add(new TbParameter { Name = parameter.Definition.Name, Value = ValueOf(parameter), Whole = parameter.StorageType == StorageType.Integer, ReadOnly = parameter.IsReadOnly });
                }
                catch (Exception) { }
            }
            project.Parameters.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            project.AlwaysKept.AddRange(new[] { "Shared coordinates", "Survey point and project base point", "Project units", "Phases and phase filters", "Starting view" });
        }

        public static string StampOf(Document doc)
        {
            return Try(() =>
            {
                DocumentVersion version = Document.GetDocumentVersion(doc);
                return version.VersionGUID + "/" + version.NumberOfSaves;
            }, "");
        }

        public static Parameter InfoParameter(Document doc, string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            return doc.ProjectInformation.Parameters.Cast<Parameter>().FirstOrDefault(p => p.Definition != null && p.Definition.Name == name && (p.StorageType == StorageType.String || p.StorageType == StorageType.Integer));
        }

        public static string ValueOf(Parameter parameter)
        {
            if (parameter == null || !parameter.HasValue) return "";
            return parameter.StorageType == StorageType.Integer ? parameter.AsInteger().ToString() : parameter.AsString() ?? "";
        }

        public static string InfoValue(Document doc, string name) { return ValueOf(InfoParameter(doc, name)); }

        // ---------------------------------------------------------- sheets and views

        private static readonly Dictionary<ViewType, string> OtherViews = new Dictionary<ViewType, string> { { ViewType.PanelSchedule, "Panel schedules" }, { ViewType.ColumnSchedule, "Graphical column schedules" } };

        private void ReadSheetsAndViews()
        {
            long starting = McuModel.StartingViewId(doc);
            BrowserOrganization sheetFolders = McuModel.BrowserOrg(doc, true), viewFolders = McuModel.BrowserOrg(doc, false);

            // What is drawn on a view or sheet and has to come with it: its pictures, and a sheet's title block.
            var needs = new Dictionary<long, HashSet<string>>();
            Action<ElementId, string> onView = (view, uid) =>
            {
                HashSet<string> list;
                if (!needs.TryGetValue(McuModel.Eid(view), out list)) needs.Add(McuModel.Eid(view), list = new HashSet<string>());
                if (uid.Length > 0) list.Add(uid);
            };
            foreach (ImageInstance image in All<ImageInstance>()) onView(image.OwnerViewId, UidOf(image.GetTypeId()));
            // A sheet that stays keeps what is placed on it.
            foreach (ViewSheet sheet in All<ViewSheet>())
                foreach (ElementId placed in Try(() => sheet.GetAllPlacedViews(), new HashSet<ElementId>())) onView(sheet.Id, UidOf(placed));
            foreach (ScheduleSheetInstance schedule in All<ScheduleSheetInstance>()) onView(schedule.OwnerViewId, UidOf(schedule.ScheduleId));
            foreach (Element element in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType())
            {
                var block = element as FamilyInstance;
                if (block == null) continue;
                if (block.Symbol != null && block.Symbol.Family != null) onView(block.OwnerViewId, block.Symbol.Family.UniqueId);
                foreach (Parameter parameter in block.Parameters)
                    if (parameter.StorageType == StorageType.ElementId && doc.GetElement(parameter.AsElementId()) is ImageType image) onView(block.OwnerViewId, image.UniqueId);
            }

            foreach (View view in All<View>())
            {
                if (Try(() => view.IsTemplate, true)) continue;
                string name = McuModel.ElementName(view), kind = view.ViewType.ToString();
                TbItem item;
                if (view is ViewSheet sheet)
                {
                    bool placeholder = Try(() => sheet.IsPlaceholder, false);
                    item = Add(Category("sheets", GSheets, "Sheets", Sheets, TbMode.KeepTicked), sheet, sheet.SheetNumber + " - " + name + (placeholder ? "  (placeholder)" : ""),
                               string.Join(" / ", McuCore.SheetFolders(McuModel.BrowserFolders(sheetFolders, sheet.Id))), sheet.SheetNumber);
                }
                else
                {
                    var schedule = view as ViewSchedule;
                    if (schedule != null && (Try(() => schedule.IsTitleblockRevisionSchedule, false) || Try(() => schedule.IsInternalKeynoteSchedule, false))) continue;
                    if (schedule != null && Try(() => schedule.Definition.IsKeySchedule, false))
                    {
                        Add(Category("key_schedules", GParameters, "Key schedules", Parameters, TbMode.KeepAll), schedule, name);
                        continue;
                    }
                    string label;
                    if (!McuCore.ViewTypeLabels.TryGetValue(kind, out label) && !OtherViews.TryGetValue(view.ViewType, out label)) continue; // Revit's own system views
                    item = Add(Category("view:" + kind, GSheets, label, Views, TbMode.KeepTicked), view, name, string.Join(" / ", McuCore.ViewFolders(McuModel.BrowserFolders(viewFolders, view.Id), kind)));
                }
                if (item == null) continue;
                if (McuModel.Eid(view.Id) == starting) item.Locked = "the starting view";
                Need(item, Try(() => view.GenLevel == null ? "" : view.GenLevel.UniqueId, ""));
                Need(item, Try(() => UidOf(view.GetPrimaryViewId()), ""));
                Need(item, Try(() => UidOf(view.GetTypeId()), ""));
                HashSet<string> drawn;
                if (needs.TryGetValue(McuModel.Eid(view.Id), out drawn)) foreach (string uid in drawn) Need(item, uid);
            }
        }

        private void ReadSetUp()
        {
            var templates = McuModel.TemplateUsage(doc);
            var filters = McuModel.FilterUsage(doc);
            foreach (View view in All<View>().Where(v => Try(() => v.IsTemplate, false)))
            {
                TbItem item = Add(Category("view_templates", GSetUp, "View templates", SetUp, TbMode.KeepAll, true), view, McuModel.ElementName(view), McuCore.SplitCamel(view.ViewType.ToString()), view.ViewType + "|" + McuModel.ElementName(view));
                if (item != null) item.Used = templates.Used.Contains(item.Ids[0]) || templates.Defaults.Contains(item.Ids[0]);
            }
            foreach (Element filter in All<FilterElement>())
            {
                TbItem item = Add(Category("view_filters", GSetUp, "View filters", SetUp, TbMode.KeepAll, true), filter, McuModel.ElementName(filter), filter is SelectionFilterElement ? "Selection filters" : "Rule filters");
                if (item != null) item.Used = filters.Used.Contains(item.Ids[0]);
            }
            foreach (ViewFamilyType type in All<ViewFamilyType>())
                Add(Category("view_types", GSetUp, "View types", SetUp, TbMode.KeepAll, true), type, McuModel.ElementName(type), McuCore.SplitCamel(type.ViewFamily.ToString()), type.ViewFamily + "|" + McuModel.ElementName(type));
            foreach (BrowserOrganization one in All<BrowserOrganization>())
                Add(Category("browser", GSetUp, "Browser organisation", SetUp, TbMode.KeepAll), one, McuModel.ElementName(one));
            foreach (Element box in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_VolumeOfInterest).WhereElementIsNotElementType())
                Add(Category("scope_boxes", GSetUp, "Scope boxes", SetUp, TbMode.KeepAll), box, McuModel.ElementName(box));
        }

        // ---------------------------------------------------------- families and types

        private static string TypeKey(ElementType type) { return Try(() => type.FamilyName, "") + " : " + McuModel.ElementName(type); }

        private void ReadFamilies()
        {
            foreach (Family family in All<Family>())
            {
                if (Try(() => family.IsInPlace, false)) continue;
                Category category = Try(() => family.FamilyCategory, null);
                if (category == null) continue;
                List<long> symbols = family.GetFamilySymbolIds().Select(McuModel.Eid).ToList();
                TbItem item = Add(Category("family:" + McuModel.Eid(category.Id), GFamilies, category.Name + " (families)", Types, TbMode.KeepAll, true), family, McuModel.ElementName(family));
                if (item == null) continue;
                item.Used = !unused.Contains(item.Ids[0]) && (symbols.Count == 0 || symbols.Any(id => !unused.Contains(id)));
                foreach (ElementId id in family.GetFamilySymbolIds()) Need(item, TypeImage(doc.GetElement(id)));
            }
            foreach (ElementType type in new FilteredElementCollector(doc).WhereElementIsElementType().OfType<ElementType>())
            {
                if (type is FamilySymbol || seen.Contains(McuModel.Eid(type.Id))) continue;
                Category category = Try(() => type.Category, null);
                if (category == null || category.CategoryType == CategoryType.Internal) continue; // arrowheads and the like: always kept
                string key = "type:" + McuModel.Eid(category.Id);
                bool mep = MepTypes.Contains((BuiltInCategory)McuModel.Eid(category.Id));
                TbItem item = Add(Category(key, mep ? GMep : GFamilies, category.Name + " (system types)", Types, TbMode.KeepAll, true), type, McuModel.ElementName(type), Try(() => type.FamilyName, ""), TypeKey(type));
                Need(item, TypeImage(type));
            }
        }

        /// <summary>A type's own picture: removing it with the project's images would blank it in the type properties.</summary>
        private string TypeImage(Element type)
        {
            return Try(() =>
            {
                Parameter image = type.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_IMAGE);
                return image == null ? "" : UidOf(image.AsElementId());
            }, "");
        }

        private void ReadMep()
        {
            foreach (MEPSystemType type in All<MEPSystemType>())
                Add(Category("system_types", GMep, "System types", Types, TbMode.KeepAll, true), type, McuModel.ElementName(type), Try(() => type.FamilyName, ""), TypeKey(type));
            foreach (PanelScheduleTemplate template in All<PanelScheduleTemplate>())
                Add(Category("panel_templates", GMep, "Panel schedule templates", SetUp, TbMode.KeepAll), template, McuModel.ElementName(template));
            TbCategory electrical = Category("electrical", GMep, "Electrical settings", Types, TbMode.KeepAll, true);
            foreach (DistributionSysType one in All<DistributionSysType>()) Add(electrical, one, McuModel.ElementName(one), "Distribution systems", "Distribution|" + McuModel.ElementName(one));
            foreach (VoltageType one in All<VoltageType>()) Add(electrical, one, McuModel.ElementName(one), "Voltages", "Voltage|" + McuModel.ElementName(one));
            foreach (ElectricalLoadClassification one in All<ElectricalLoadClassification>()) Add(electrical, one, McuModel.ElementName(one), "Load classifications", "Load|" + McuModel.ElementName(one));
            foreach (ElectricalDemandFactorDefinition one in All<ElectricalDemandFactorDefinition>()) Add(electrical, one, McuModel.ElementName(one), "Demand factors", "Demand|" + McuModel.ElementName(one));
            foreach (PipeScheduleType one in All<PipeScheduleType>()) Add(Category("pipe_schedules", GMep, "Pipe schedule types", Types, TbMode.KeepAll, true), one, McuModel.ElementName(one));
            foreach (Zone zone in All<Zone>()) Add(Category("zones", GMep, "Zones", Content, TbMode.KeepAll), zone, McuModel.ElementName(zone));
        }

        private void ReadStyles()
        {
            foreach (TextNoteType type in All<TextNoteType>()) Add(Category("text_styles", GStyles, "Text styles", Styles, TbMode.KeepAll, true), type, McuModel.ElementName(type));
            foreach (DimensionType type in All<DimensionType>())
                if (McuModel.ElementName(type) != Try(() => type.FamilyName, "")) // Revit's own, one for each kind of dimension
                    Add(Category("dimension_styles", GStyles, "Dimension styles", Styles, TbMode.KeepAll, true), type, McuModel.ElementName(type), Try(() => type.FamilyName, ""), TypeKey(type));
            foreach (LinePatternElement pattern in All<LinePatternElement>()) Add(Category("line_patterns", GStyles, "Line patterns", Styles, TbMode.KeepAll, true), pattern, McuModel.ElementName(pattern));
            foreach (FillPatternElement pattern in All<FillPatternElement>())
            {
                string target = Try(() => pattern.GetFillPattern().Target.ToString(), "");
                Add(Category("fill_patterns", GStyles, "Fill patterns", Styles, TbMode.KeepAll, true), pattern, McuModel.ElementName(pattern), target, target + "|" + McuModel.ElementName(pattern));
            }
            foreach (Material material in All<Material>()) Add(Category("materials", GStyles, "Materials", Styles, TbMode.KeepAll, true), material, McuModel.ElementName(material), Try(() => material.MaterialClass, ""));
            foreach (Category parent in doc.Settings.Categories)
            {
                if (McuModel.Eid(parent.Id) > 0) continue; // a CAD file's layers go with the CAD file
                bool lines = McuModel.Eid(parent.Id) == (long)BuiltInCategory.OST_Lines;
                foreach (Category sub in parent.SubCategories)
                {
                    if (McuModel.Eid(sub.Id) <= 0) continue; // Revit's own cannot be removed
                    Element element = doc.GetElement(sub.Id);
                    if (element == null) continue;
                    if (lines) Add(Category("line_styles", GStyles, "Line styles", Styles, TbMode.KeepAll), element, sub.Name);
                    else Add(Category("object_styles", GStyles, "Object styles", Styles, TbMode.KeepAll), element, sub.Name, parent.Name, McuModel.Eid(parent.Id) + "|" + sub.Name);
                }
            }
        }

        private void ReadParameters()
        {
            var bound = new HashSet<string>();
            DefinitionBindingMapIterator each = doc.ParameterBindings.ForwardIterator();
            while (each.MoveNext()) if (each.Key != null) bound.Add(each.Key.Name);
            foreach (ParameterElement element in All<ParameterElement>())
            {
                string name = Try(() => element.GetDefinition().Name, McuModel.ElementName(element));
                if (element is GlobalParameter) Add(Category("global_parameters", GParameters, "Global parameters", Parameters, TbMode.KeepAll), element, name);
                else if (element is SharedParameterElement shared)
                    Add(Category("shared_parameters", GParameters, "Shared parameters", Parameters, TbMode.KeepAll), element, name, bound.Contains(name) ? "In the project" : "In families only", shared.GuidValue.ToString());
                else if (bound.Contains(name)) Add(Category("project_parameters", GParameters, "Project parameters", Parameters, TbMode.KeepAll), element, name);
            }
        }

        // ---------------------------------------------------------- what is in the project

        private void ReadDatums()
        {
            foreach (Level level in All<Level>()) Add(Category("levels", GDatums, "Levels", Datums, TbMode.KeepAll), level, McuModel.ElementName(level));
            foreach (Grid grid in All<Grid>()) Add(Category("grids", GDatums, "Grids", Datums, TbMode.KeepAll), grid, McuModel.ElementName(grid));
            foreach (ReferencePlane plane in All<ReferencePlane>()) Add(Category("planes", GDatums, "Reference planes", Datums, TbMode.KeepAll), plane, McuModel.ElementName(plane));
        }

        private void ReadGroups()
        {
            ILookup<long, Group> placed = All<Group>().ToLookup(g => McuModel.Eid(g.GetTypeId()));
            foreach (GroupType type in All<GroupType>())
            {
                TbItem item = Add(Category("groups", GContent, "Groups", Groups, TbMode.KeepAll), type, McuModel.ElementName(type), type.Category == null ? "" : type.Category.Name, McuModel.Eid(type.Category == null ? null : type.Category.Id) + "|" + McuModel.ElementName(type));
                if (item == null) continue;
                foreach (Group group in placed[McuModel.Eid(type.Id)])
                {
                    seen.Add(McuModel.Eid(group.Id));
                    item.Ids.Insert(0, McuModel.Eid(group.Id));
                    // A group that stays keeps what is in it.
                    foreach (ElementId member in group.GetMemberIds()) Need(item, UidOf(member));
                }
            }
        }

        private string LevelUid(Element element) { return Try(() => UidOf(element.LevelId), ""); }

        private string ViewName(ElementId id) { return McuModel.ElementName(doc.GetElement(id)); }

        private void ReadContent()
        {
            foreach (SpatialElement one in All<SpatialElement>())
            {
                TbItem item = one is Room ? Add(Category("rooms", GContent, "Rooms", Content, TbMode.KeepAll), one, McuModel.ElementName(one), Try(() => one.Level == null ? "Not placed" : one.Level.Name, ""))
                    : one is Area ? Add(Category("areas", GContent, "Areas", Content, TbMode.KeepAll), one, McuModel.ElementName(one), Try(() => one.Level == null ? "Not placed" : one.Level.Name, ""))
                    : one is Space ? Add(Category("spaces", GMep, "Spaces", Content, TbMode.KeepAll), one, McuModel.ElementName(one), Try(() => one.Level == null ? "Not placed" : one.Level.Name, "")) : null;
                Need(item, LevelUid(one));
            }
            foreach (DesignOption option in All<DesignOption>()) Add(Category("design_options", GContent, "Design options", Content, TbMode.KeepAll), option, McuModel.ElementName(option));
            foreach (Revision revision in All<Revision>())
                Add(Category("revisions", GContent, "Revisions", Content, TbMode.KeepAll), revision, Try(() => revision.SequenceNumber + " - " + revision.RevisionDate + " " + revision.Description, McuModel.ElementName(revision)));
            foreach (RevisionCloud cloud in All<RevisionCloud>())
            {
                TbItem item = Add(Category("clouds", GContent, "Revision clouds", Content, TbMode.KeepAll), cloud, "Revision cloud " + McuModel.Eid(cloud.Id), ViewName(cloud.OwnerViewId), "Revision cloud");
                Need(item, Try(() => UidOf(cloud.RevisionId), ""));
            }

            // What is drawn in the views is one item for each category: ticking thousands of notes one by one helps nobody.
            TbCategory drawn = Category("drawn", GContent, "Detail and annotation in views", Content, TbMode.KeepAll);
            var byCategory = new Dictionary<long, TbItem>();
            foreach (Element element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                if (!element.ViewSpecific || element.GroupId != ElementId.InvalidElementId || seen.Contains(McuModel.Eid(element.Id))) continue;
                if (!(element is TextElement || element is Dimension || element is IndependentTag || element is SpatialElementTag || element is CurveElement || element is FilledRegion || element is FamilyInstance)) continue;
                Category category = element.Category;
                if (category == null || (BuiltInCategory)McuModel.Eid(category.Id) == BuiltInCategory.OST_TitleBlocks || (element as FamilyInstance)?.SuperComponent != null) continue;
                TbItem item;
                if (!byCategory.TryGetValue(McuModel.Eid(category.Id), out item))
                {
                    byCategory.Add(McuModel.Eid(category.Id), item = new TbItem { Uid = "drawn:" + McuModel.Eid(category.Id), Key = "drawn:" + McuModel.Eid(category.Id), Name = category.Name });
                    drawn.Items.Add(item);
                }
                item.Ids.Add(McuModel.Eid(element.Id));
                seen.Add(McuModel.Eid(element.Id));
            }
            foreach (TbItem item in drawn.Items) item.Folder = item.Ids.Count.ToString("N0") + " placed";
        }

        private void ReadModel()
        {
            var skip = new HashSet<BuiltInCategory> { BuiltInCategory.OST_Cameras, BuiltInCategory.OST_ProjectInformation, BuiltInCategory.OST_VolumeOfInterest, BuiltInCategory.OST_HVAC_Zones, BuiltInCategory.OST_Viewers };
            foreach (Element element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                Category category = Try(() => element.Category, null);
                if (category == null || category.CategoryType != CategoryType.Model || element.ViewSpecific || seen.Contains(McuModel.Eid(element.Id))) continue;
                if (skip.Contains((BuiltInCategory)McuModel.Eid(category.Id))) continue;
                if (element is View || element is BasePoint || element is SpatialElement || element is MEPSystem || element is Material || element is Group || element is SketchPlane || element is Sketch || element is DatumPlane) continue;
                // Lines in angle brackets are parts of a sketch, but for the separation lines, which are drawn by hand.
                if (category.Name.StartsWith("<", StringComparison.Ordinal) && category.Name.IndexOf("Separation", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var instance = element as FamilyInstance;
                if (instance != null && instance.SuperComponent != null) continue; // goes with the family it is nested in
                if (instance == null && Try(() => element.get_BoundingBox(null), null) == null) continue;
                var type = doc.GetElement(element.GetTypeId()) as ElementType;
                string name = type == null ? McuModel.ElementName(element) : TypeKey(type);
                if (string.IsNullOrWhiteSpace(name)) name = category.Name;
                string level = Try(() => ViewName(element.LevelId), "");
                TbItem item = Add(Category("model:" + McuModel.Eid(category.Id), GModel, category.Name, Model, TbMode.RemoveAll), element, name + "   [" + McuModel.Eid(element.Id) + "]", level, name);
                if (item == null) continue;
                Need(item, instance != null && instance.Symbol != null ? instance.Symbol.Family.UniqueId : type == null ? "" : type.UniqueId);
                Need(item, LevelUid(element));
                if (instance != null) Need(item, Try(() => instance.Host == null ? "" : instance.Host.UniqueId, ""));
            }
        }

        // ---------------------------------------------------------- links and imports

        private void ReadLinks()
        {
            foreach (RevitLinkType link in All<RevitLinkType>())
            {
                if (Try(() => link.IsNestedLink, false)) continue;
                string name = McuModel.ElementName(link);
                bool ifc = name.IndexOf(".ifc", StringComparison.OrdinalIgnoreCase) >= 0;
                Add(ifc ? Category("links_ifc", GLinks, "IFC links", Links, TbMode.RemoveAll) : Category("links_revit", GLinks, "Revit links", Links, TbMode.RemoveAll), link, name);
            }
            ILookup<long, ImportInstance> cad = All<ImportInstance>().ToLookup(i => McuModel.Eid(i.GetTypeId()));
            foreach (Element type in All<CADLinkType>())
            {
                List<ImportInstance> placed = cad[McuModel.Eid(type.Id)].ToList();
                bool linked = placed.Count > 0 ? placed.Any(i => i.IsLinked) : Try(() => type.IsExternalFileReference(), true);
                TbItem item = Add(Cad(linked), type, McuModel.ElementName(type));
                if (item == null) continue;
                foreach (ImportInstance one in placed)
                {
                    seen.Add(McuModel.Eid(one.Id));
                    item.Ids.Insert(0, McuModel.Eid(one.Id));
                }
            }
            foreach (ImportInstance one in cad.SelectMany(g => g))
                if (!seen.Contains(McuModel.Eid(one.Id))) Add(Cad(one.IsLinked), one, Try(() => one.Category.Name, "CAD " + McuModel.Eid(one.Id)), one.ViewSpecific ? ViewName(one.OwnerViewId) : "");
            foreach (PointCloudInstance one in All<PointCloudInstance>()) seen.Add(McuModel.Eid(one.Id));
            foreach (PointCloudType type in All<PointCloudType>()) Add(Category("links_cloud", GLinks, "Point clouds", Links, TbMode.RemoveAll), type, McuModel.ElementName(type));
            foreach (ImageType type in All<ImageType>())
            {
                string path = Try(() => type.Path, "") ?? "", name = McuModel.ElementName(type);
                bool pdf = path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || name.IndexOf(".pdf", StringComparison.OrdinalIgnoreCase) >= 0;
                Add(pdf ? Category("links_pdf", GLinks, "PDFs", Links, TbMode.RemoveAll) : Category("images", GLinks, "Images", Links, TbMode.RemoveAll), type, name);
            }
            foreach (ImageInstance one in All<ImageInstance>()) seen.Add(McuModel.Eid(one.Id));
            BuiltInCategory coordination;
            if (!Enum.TryParse("OST_Coordination_Model", out coordination)) return;
            foreach (Element element in new FilteredElementCollector(doc).OfCategory(coordination))
                Add(Category("links_coordination", GLinks, "Coordination models", Links, TbMode.RemoveAll), element, McuModel.ElementName(element));
        }

        private TbCategory Cad(bool linked)
        {
            return linked ? Category("links_cad", GLinks, "CAD links", Links, TbMode.RemoveAll) : Category("imports_cad", GLinks, "CAD imports", Links, TbMode.RemoveAll);
        }
    }
}
