using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Tools.ExcelForRevit;

namespace RevoBIM.Tools.DataLink
{
    /// <summary>A schedule as the Schedules list shows it.</summary>
    public sealed class DlScheduleInfo
    {
        public long Id;
        public string Name = "";
        public string Category = "";
        public string Kind = "";
        public int Fields;
        public bool Supported = true;
    }

    /// <summary>A category with elements, as the Categories list shows it.</summary>
    public sealed class DlCategoryInfo
    {
        public long Id;
        public string Name = "";
        public string Group = "";
        public int Count;
    }

    /// <summary>One kind of project data (sheets, views, levels...) as the Project data list shows it, with its elements.</summary>
    public sealed class DlKindInfo
    {
        public string Key = "";
        public string Name = "";
        public string Group = "";
        public List<Element> Elements = new List<Element>();
    }

    /// <summary>A schedule read once: its per-element table and its per-type table.</summary>
    public sealed class DlSchedulePair
    {
        public DlTable Instance, Type;
        /// <summary>How many of the schedule's fields are type parameters (0 = no type table worth exporting).</summary>
        public int TypeFields;
        /// <summary>The schedule's visible field ids, one per instance column; null when its fields cannot be edited here.</summary>
        public List<ScheduleFieldId> FieldIds;
    }

    /// <summary>A parameter the picked categories carry.</summary>
    public sealed class DlParamInfo
    {
        public string Key = "";
        public string Name = "";
        public bool IsType;
        public bool Writable;
        public string Label { get { return Name + (IsType ? "  (type)" : ""); } }
    }

    /// <summary>Data Link, the Revit side: what can be exported, the tables, and writing an import back (creating the
    /// sheets, rooms and spaces its rows marked NEW ask for).</summary>
    public static class DlRevit
    {
        // ----------------------------------------------------------------- lists

        public static List<DlScheduleInfo> Schedules(Document doc)
        {
            var list = new List<DlScheduleInfo>();
            foreach (ViewSchedule vs in new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>())
            {
                try
                {
                    if (vs.IsTemplate || vs.IsTitleblockRevisionSchedule || vs.IsInternalKeynoteSchedule) continue;
                    ScheduleDefinition d = vs.Definition;
                    var info = new DlScheduleInfo { Id = vs.Id.Value, Name = vs.Name, Fields = CountVisible(d) };
                    try
                    {
                        Category cat = Category.GetCategory(doc, d.CategoryId);
                        info.Category = cat != null ? cat.Name : "Multi-Category";
                    }
                    catch (Exception) { info.Category = ""; }
                    if (d.IsMaterialTakeoff) { info.Kind = "Material takeoff"; info.Supported = false; }
                    else if (d.IsKeySchedule) info.Kind = "Key schedule";
                    else info.Kind = d.IsItemized ? "Itemized" : "Grouped";
                    list.Add(info);
                }
                catch (Exception)
                {
                }
            }
            return list.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static int CountVisible(ScheduleDefinition d)
        {
            int n = 0;
            for (int i = 0; i < d.GetFieldCount(); i++)
            {
                try { if (!d.GetField(i).IsHidden) n++; } catch (Exception) { }
            }
            return n;
        }

        /// <summary>The elements in scope: "model", "view" (the active view) or "selection".</summary>
        public static List<Element> ElementsInScope(Document doc, View activeView, ICollection<ElementId> selection, string scope)
        {
            FilteredElementCollector col;
            if (scope == "selection")
            {
                if (selection == null || selection.Count == 0) return new List<Element>();
                col = new FilteredElementCollector(doc, selection);
            }
            else if (scope == "view" && activeView != null && !(activeView is ViewSchedule) && !(activeView is ViewSheet))
                col = new FilteredElementCollector(doc, activeView.Id);
            else
                col = new FilteredElementCollector(doc);
            var list = new List<Element>();
            foreach (Element e in col.WhereElementIsNotElementType())
            {
                try
                {
                    Category c = e.Category;
                    if (c == null || c.Id.Value == (long)BuiltInCategory.OST_Cameras) continue;
                    if (c.CategoryType != CategoryType.Model && c.CategoryType != CategoryType.Annotation) continue;
                    if (e is View || e is ViewSheet) continue;
                    list.Add(e);
                }
                catch (Exception)
                {
                }
            }
            return list;
        }

        public static List<DlCategoryInfo> Categories(List<Element> elements)
        {
            var byId = new Dictionary<long, DlCategoryInfo>();
            foreach (Element e in elements)
            {
                Category c = e.Category;
                long id = c.Id.Value;
                DlCategoryInfo info;
                if (!byId.TryGetValue(id, out info))
                {
                    info = new DlCategoryInfo { Id = id, Name = c.Name, Group = c.CategoryType == CategoryType.Model ? "Model" : "Annotation" };
                    byId[id] = info;
                }
                info.Count++;
            }
            return byId.Values.OrderBy(c => c.Group == "Model" ? 0 : 1).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Every parameter the elements of these categories (a sample of each) and their types carry.</summary>
        public static List<DlParamInfo> Parameters(Document doc, List<Element> elements, ICollection<long> categoryIds, int sample = 300)
        {
            var found = new Dictionary<string, DlParamInfo>();
            var seenTypes = new HashSet<long>();
            foreach (var group in elements.Where(e => categoryIds.Contains(e.Category.Id.Value)).GroupBy(e => e.Category.Id.Value))
            {
                foreach (Element e in group.Take(sample))
                {
                    Gather(e, false, found);
                    ElementId tid = SafeTypeId(e);
                    if (tid != null && seenTypes.Add(tid.Value)) Gather(doc.GetElement(tid), true, found);
                }
            }
            return found.Values.OrderBy(p => p.IsType ? 1 : 0).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static void Gather(Element e, bool isType, Dictionary<string, DlParamInfo> found)
        {
            if (e == null) return;
            foreach (Parameter p in e.Parameters)
            {
                try
                {
                    string key = (isType ? "T:" : "I:") + p.Id.Value.ToString(CultureInfo.InvariantCulture);
                    bool writable = Writable(p);
                    DlParamInfo info;
                    if (found.TryGetValue(key, out info))
                    {
                        info.Writable = info.Writable || writable;
                        continue;
                    }
                    found[key] = new DlParamInfo { Key = key, Name = p.Definition.Name, IsType = isType, Writable = writable };
                }
                catch (Exception)
                {
                }
            }
        }

        public static bool Writable(Parameter p)
        {
            try
            {
                if (p.IsReadOnly) return false;
                if (p.StorageType == StorageType.ElementId)
                    return p.Id.Value == Efr.PartitionParamId();
                return p.StorageType != StorageType.None;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static ElementId SafeTypeId(Element e)
        {
            try
            {
                ElementId id = e.GetTypeId();
                return id != null && id != ElementId.InvalidElementId ? id : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // ----------------------------------------------------------------- tables

        /// <summary>
        /// A schedule as two tables from one read (Excel for Revit's schedule reader; calculated columns carry the value
        /// Revit works out). Instance: one row per element and every field, the type fields marked as type. Type: one row
        /// per type of those elements and the type fields only, after Family, Type and Count. Null with a message when
        /// the schedule cannot be read.
        /// </summary>
        public static DlSchedulePair SchedulePair(Document doc, ViewSchedule vs, out string error)
        {
            error = null;
            var model = new ScheduleModel(doc, vs);
            if (model.Error != null)
            {
                error = model.Error;
                return null;
            }
            string note = (string.Join(" ", model.Notes.Where(n => n.IndexOf(" fields (", StringComparison.Ordinal) < 0)) + " " + model.CalcNote).Trim();
            var inst = new DlTable { Name = vs.Name, Suffix = " (instance)", Source = "schedule", Note = note, Kind = ScheduleKind(vs) };
            var type = new DlTable { Name = vs.Name, Suffix = " (type)", Source = "schedule", Note = note, ByType = true };
            type.Columns.Add(new DlColumn { Heading = "Family", Key = "X:Family", IsType = true });
            type.Columns.Add(new DlColumn { Heading = "Type", Key = "X:Type", IsType = true });
            type.Columns.Add(new DlColumn { Heading = "Count", Key = "X:Count", IsType = true });
            var typeFields = new List<int>();
            // where each cell's parameter sits, then each field as a whole
            var onType = new List<bool[]>(model.Rows.Count);
            var instancePids = new Dictionary<long, HashSet<long>>();
            foreach (RowInfo r in model.Rows) onType.Add(CellsOnType(doc, model, r, instancePids));
            bool[] mixed;
            bool[] isType = FieldsOnType(doc, model, onType, out mixed);
            for (int i = 0; i < model.Fields.Count; i++)
            {
                FieldInfo fi = model.Fields[i];
                string key = fi.ParamId != null && Efr.IsValidId(fi.ParamId) && fi.Supported
                    ? (isType[i] ? "T:" : "I:") + Efr.EidValue(fi.ParamId).ToString(CultureInfo.InvariantCulture)
                    : "X:" + fi.Name;
                inst.Columns.Add(new DlColumn { Heading = fi.Name, Key = key, IsType = isType[i], Mixed = mixed[i], Editable = fi.Supported, Calculated = fi.Calculated, Field = i });
                if (!isType[i] || fi.Calculated) continue;
                typeFields.Add(i);
                type.Columns.Add(new DlColumn { Heading = fi.Name, Key = key, IsType = true, Mixed = mixed[i], Editable = fi.Supported, Field = i });
            }
            var typeRows = new Dictionary<long, DlRow>();
            var counts = new Dictionary<long, int>();
            for (int n = 0; n < model.Rows.Count; n++)
            {
                RowInfo r = model.Rows[n];
                bool[] cellType = onType[n];
                var row = new DlRow { Id = Efr.EidValue(r.ElemId) };
                for (int i = 0; i < model.Fields.Count; i++) AddCell(row, r.Cells[i], cellType[i]);
                inst.Rows.Add(row);

                if (r.TypeId == null || !Efr.IsValidId(r.TypeId)) continue;
                long tid = Efr.EidValue(r.TypeId);
                if (counts.ContainsKey(tid))
                {
                    counts[tid]++;
                    continue;
                }
                counts[tid] = 1;
                Element typeElem = doc.GetElement(r.TypeId);
                var trow = new DlRow { Id = tid };
                AddInfo(trow, FamilyName(null, typeElem));
                AddInfo(trow, typeElem != null ? Safe(() => typeElem.Name) : "");
                AddInfo(trow, "");
                foreach (int i in typeFields)
                {
                    // a family that carries the parameter on the element itself has nothing to give its type's row
                    if (cellType[i] || !row.Present[i]) AddCell(trow, r.Cells[i], true);
                    else
                    {
                        trow.Values.Add("");
                        trow.Editable.Add(false);
                        trow.Present.Add(false);
                        trow.OnType.Add(true);
                    }
                }
                typeRows[tid] = trow;
                type.Rows.Add(trow);
            }
            foreach (var pair in typeRows) pair.Value.Values[2] = counts[pair.Key].ToString(CultureInfo.InvariantCulture);
            // the schedule's own field ids, one per column, for editing its fields from the preview
            List<ScheduleFieldId> ids = null;
            try
            {
                ids = DlSchedule.VisibleFieldIds(vs);
                if (ids.Count != model.Fields.Count) ids = null;
            }
            catch (Exception)
            {
                ids = null;
            }
            return new DlSchedulePair { Instance = inst, Type = type, TypeFields = typeFields.Count, FieldIds = ids };
        }

        /// <summary>
        /// For one row, whether each field's parameter sits on the element's type. Every element of a type carries the
        /// same parameters, so one element per type is listed in full (instancePids keeps the answer) and the field is on
        /// the type when that listing does not have it.
        /// </summary>
        private static bool[] CellsOnType(Document doc, ScheduleModel model, RowInfo r, Dictionary<long, HashSet<long>> instancePids)
        {
            var result = new bool[model.Fields.Count];
            HashSet<long> own = null;
            if (r.TypeId != null && Efr.IsValidId(r.TypeId))
            {
                long tid = Efr.EidValue(r.TypeId);
                if (!instancePids.TryGetValue(tid, out own))
                {
                    try
                    {
                        Element e = doc.GetElement(r.ElemId);
                        own = e != null && !(e is ElementType) ? new HashSet<long>(Efr.ParamMap(e).Keys) : null;
                    }
                    catch (Exception)
                    {
                        own = null;
                    }
                    instancePids[tid] = own;
                }
            }
            for (int i = 0; i < model.Fields.Count; i++)
            {
                FieldInfo fi = model.Fields[i];
                if (!fi.Supported) continue;
                CellInfo ci = r.Cells[i];
                if ((ci.Reason ?? "").StartsWith("parameter not present", StringComparison.Ordinal)) continue;
                result[i] = own != null ? !own.Contains(Efr.EidValue(fi.ParamId)) : ci.IsType;
            }
            return result;
        }

        /// <summary>
        /// Which of the schedule's fields are type parameters. Neither the schedule's own field type nor the project's
        /// binding is a guide: Revit lists a type parameter as an ordinary field, and a shared parameter is type or
        /// instance as each family made it, whatever the project binds it as. So a field is what its rows show: on the
        /// types, on the elements, or on both (mixed: a type column whose cells say where each value sits). The binding
        /// decides only when no row has the parameter.
        /// </summary>
        private static bool[] FieldsOnType(Document doc, ScheduleModel model, List<bool[]> onType, out bool[] mixed)
        {
            var result = new bool[model.Fields.Count];
            mixed = new bool[model.Fields.Count];
            var log = new List<string>();
            for (int i = 0; i < model.Fields.Count; i++)
            {
                FieldInfo fi = model.Fields[i];
                if (!fi.Supported)
                {
                    // combined and calculated fields belong to the row
                    continue;
                }
                int types = 0, elements = 0;
                var typeFamilies = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
                var elementFamilies = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
                for (int n = 0; n < model.Rows.Count; n++)
                {
                    RowInfo r = model.Rows[n];
                    CellInfo ci = r.Cells[i];
                    if ((ci.Reason ?? "").StartsWith("parameter not present", StringComparison.Ordinal)) continue;
                    if (onType[n][i]) types++; else elements++;
                    SortedSet<string> names = onType[n][i] ? typeFamilies : elementFamilies;
                    if (names.Count < 40 && r.TypeId != null && Efr.IsValidId(r.TypeId)) names.Add(FamilyName(null, doc.GetElement(r.TypeId)));
                }
                bool? bound = BoundToType(doc, fi.ParamId);
                string binding = bound == null ? "no project binding" : bound.Value ? "project binds it as type" : "project binds it as instance";
                string how;
                if (types > 0 && elements > 0)
                {
                    result[i] = true;
                    mixed[i] = true;
                    how = "MIXED, " + types + " rows on types, " + elements + " on elements; on the type in: " + string.Join(", ", typeFamilies.Take(4)) +
                          "; on the element in: " + string.Join(", ", elementFamilies.Take(4));
                }
                else if (types + elements > 0)
                {
                    result[i] = types > 0;
                    how = types + " rows on types, " + elements + " on elements";
                }
                else
                {
                    result[i] = bound ?? fi.IsType;
                    how = "no row has it";
                }
                log.Add((fi.Name ?? "").Replace("\r", " ").Replace("\n", " ") + " = " + (mixed[i] ? "type / instance" : result[i] ? "type" : "instance") + " (" + how + "; " + binding + ")");
            }
            DlCore.Log("type / instance: " + string.Join("; ", log));
            return result;
        }
        /// <summary>For a project or shared parameter: true when it is bound to types, false to instances; null when it
        /// is neither (a built-in parameter) or has no binding.</summary>
        private static bool? BoundToType(Document doc, ElementId paramId)
        {
            try
            {
                var pe = doc.GetElement(paramId) as ParameterElement;
                if (pe == null) return null;
                Binding b = doc.ParameterBindings.get_Item(pe.GetDefinition());
                if (b is TypeBinding) return true;
                if (b is InstanceBinding) return false;
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static void AddCell(DlRow row, CellInfo ci, bool onType)
        {
            row.OnType.Add(onType);
            row.Values.Add(ci.Original ?? "");
            row.Editable.Add(ci.Editable);
            row.Present.Add(ci.Editable || !(ci.Reason ?? "").StartsWith("parameter not present", StringComparison.Ordinal));
        }

        private static void AddInfo(DlRow row, string value)
        {
            row.Values.Add(value ?? "");
            row.Editable.Add(false);
            row.Present.Add(true);
        }

        // ----------------------------------------------------------------- project data

        /// <summary>
        /// The project data beyond schedules and model categories that Ideate BIMLink links: project information, sheets,
        /// views, view templates, levels, grids, rooms, spaces, areas, materials, revisions, phases, links, scope boxes,
        /// viewports and the MEP systems. Only the kinds this project has; each keeps its elements for the window's life.
        /// </summary>
        public static List<DlKindInfo> Kinds(Document doc)
        {
            var list = new List<DlKindInfo>();
            Action<string, string, string, Func<IEnumerable<Element>>> add = (key, name, group, read) =>
            {
                try
                {
                    List<Element> found = read().Where(e => e != null).ToList();
                    if (found.Count > 0) list.Add(new DlKindInfo { Key = key, Name = name, Group = group, Elements = found });
                }
                catch (Exception ex)
                {
                    DlCore.Log("project data '" + name + "' could not be read: " + ex.Message);
                }
            };
            Func<Type, IEnumerable<Element>> ofClass = t => new FilteredElementCollector(doc).OfClass(t);
            Func<BuiltInCategory, IEnumerable<Element>> ofCat = c => new FilteredElementCollector(doc).OfCategory(c).WhereElementIsNotElementType();
            Func<Element, string> name1 = e => Safe(() => e.Name);

            add("project", "Project information", "Project", () => new Element[] { doc.ProjectInformation });
            add("sheets", "Sheets", "Documentation", () => ofClass(typeof(ViewSheet)).OrderBy(e => Safe(() => ((ViewSheet)e).SheetNumber), StringComparer.CurrentCultureIgnoreCase));
            add("views", "Views", "Documentation", () => ofClass(typeof(View)).Where(e => IsUserView((View)e, false))
                .OrderBy(e => Safe(() => ((View)e).ViewType.ToString())).ThenBy(name1, StringComparer.CurrentCultureIgnoreCase));
            add("templates", "View templates", "Documentation", () => ofClass(typeof(View)).Where(e => IsUserView((View)e, true)).OrderBy(name1, StringComparer.CurrentCultureIgnoreCase));
            add("viewports", "Viewports", "Documentation", () => ofClass(typeof(Viewport)));
            add("revisions", "Revisions", "Documentation", () => ofClass(typeof(Revision)).OrderBy(e => Safe(() => ((Revision)e).SequenceNumber.ToString("D6", CultureInfo.InvariantCulture))));
            add("levels", "Levels", "Datums", () => ofClass(typeof(Level)).OrderBy(e => ((Level)e).Elevation));
            add("grids", "Grids", "Datums", () => ofClass(typeof(Grid)).OrderBy(name1, StringComparer.CurrentCultureIgnoreCase));
            add("scopeboxes", "Scope boxes", "Datums", () => ofCat(BuiltInCategory.OST_VolumeOfInterest).OrderBy(name1, StringComparer.CurrentCultureIgnoreCase));
            add("rooms", "Rooms (placed or not)", "Spatial", () => ofCat(BuiltInCategory.OST_Rooms));
            add("spaces", "Spaces (placed or not)", "Spatial", () => ofCat(BuiltInCategory.OST_MEPSpaces));
            add("areas", "Areas", "Spatial", () => ofCat(BuiltInCategory.OST_Areas));
            add("ductsystems", "Duct systems", "MEP systems", () => ofClass(typeof(Autodesk.Revit.DB.Mechanical.MechanicalSystem)).OrderBy(name1, StringComparer.CurrentCultureIgnoreCase));
            add("pipesystems", "Piping systems", "MEP systems", () => ofClass(typeof(Autodesk.Revit.DB.Plumbing.PipingSystem)).OrderBy(name1, StringComparer.CurrentCultureIgnoreCase));
            add("circuits", "Electrical circuits", "MEP systems", () => ofClass(typeof(Autodesk.Revit.DB.Electrical.ElectricalSystem)).OrderBy(name1, StringComparer.CurrentCultureIgnoreCase));
            add("materials", "Materials", "Project", () => ofClass(typeof(Material)).OrderBy(name1, StringComparer.CurrentCultureIgnoreCase));
            add("phases", "Phases", "Project", () => ofClass(typeof(Phase)));
            add("links", "Revit links", "Project", () => ofClass(typeof(RevitLinkType)).OrderBy(name1, StringComparer.CurrentCultureIgnoreCase));
            return list;
        }

        private static bool IsUserView(View v, bool templates)
        {
            try
            {
                if (v.IsTemplate != templates || v is ViewSheet) return false;
                switch (v.ViewType)
                {
                    case ViewType.Internal:
                    case ViewType.Undefined:
                    case ViewType.ProjectBrowser:
                    case ViewType.SystemBrowser:
                    case ViewType.DrawingSheet:
                        return false;
                }
                var vs = v as ViewSchedule;
                return vs == null || !(vs.IsTitleblockRevisionSchedule || vs.IsInternalKeynoteSchedule);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The parameters put first in a project data table, in this order; the rest follow by name.</summary>
        private static readonly BuiltInParameter[] FirstParams =
        {
            BuiltInParameter.PROJECT_NUMBER, BuiltInParameter.PROJECT_NAME, BuiltInParameter.CLIENT_NAME, BuiltInParameter.PROJECT_ADDRESS,
            BuiltInParameter.PROJECT_STATUS, BuiltInParameter.PROJECT_ISSUE_DATE,
            BuiltInParameter.SHEET_NUMBER, BuiltInParameter.SHEET_NAME, BuiltInParameter.VIEW_NAME, BuiltInParameter.VIEW_DESCRIPTION,
            BuiltInParameter.VIEWPORT_DETAIL_NUMBER, BuiltInParameter.ROOM_NUMBER, BuiltInParameter.ROOM_NAME,
            BuiltInParameter.DATUM_TEXT, BuiltInParameter.LEVEL_ELEV, BuiltInParameter.MATERIAL_NAME, BuiltInParameter.PHASE_NAME,
            BuiltInParameter.PROJECT_REVISION_REVISION_DATE, BuiltInParameter.PROJECT_REVISION_REVISION_DESCRIPTION,
            BuiltInParameter.PROJECT_REVISION_REVISION_ISSUED_TO, BuiltInParameter.PROJECT_REVISION_REVISION_ISSUED_BY,
            BuiltInParameter.RBS_SYSTEM_NAME_PARAM, BuiltInParameter.ALL_MODEL_MARK,
        };

        /// <summary>
        /// One kind of project data as a table: one row per element, an information column or two saying which element
        /// it is, then every parameter those elements carry that can be edited (the read-only ones too when asked).
        /// maxRows cuts the rows short for the preview (0 = all); the columns are always those of every element.
        /// </summary>
        public static DlTable KindTable(Document doc, DlKindInfo kind, bool readOnlyToo, int maxRows = 0)
        {
            var table = new DlTable { Name = kind.Name.Replace(" (placed or not)", ""), Source = "project", Kind = CanCreate(kind.Key) ? kind.Key : "" };
            var info = new List<KeyValuePair<string, Func<Element, string>>>();
            if (kind.Key == "viewports")
            {
                info.Add(new KeyValuePair<string, Func<Element, string>>("Sheet", e =>
                {
                    var sheet = doc.GetElement(((Viewport)e).SheetId) as ViewSheet;
                    return sheet != null ? sheet.SheetNumber + " - " + sheet.Name : "";
                }));
                info.Add(new KeyValuePair<string, Func<Element, string>>("View", e =>
                {
                    Element view = doc.GetElement(((Viewport)e).ViewId);
                    return view != null ? view.Name : "";
                }));
            }
            else
            {
                info.Add(new KeyValuePair<string, Func<Element, string>>("Element", e => e.Name));
                if (kind.Key == "views") info.Add(new KeyValuePair<string, Func<Element, string>>("View type", e => ((View)e).ViewType.ToString()));
                if (kind.Key == "sheets")
                {
                    // read for an existing sheet; on a row marked NEW it names the title block the new sheet gets
                    Dictionary<long, string> blocks = null;
                    info.Add(new KeyValuePair<string, Func<Element, string>>("Title block", e =>
                    {
                        if (blocks == null) blocks = TitleBlocksBySheet(doc);
                        string name;
                        return blocks.TryGetValue(e.Id.Value, out name) ? name : "";
                    }));
                }
            }
            foreach (var i in info) table.Columns.Add(new DlColumn { Heading = i.Key, Key = "X:" + i.Key });

            var found = new Dictionary<string, DlParamInfo>();
            foreach (Element e in kind.Elements.Take(3000)) Gather(e, false, found);
            var first = new Dictionary<long, int>();
            for (int i = 0; i < FirstParams.Length; i++) first[(long)(int)FirstParams[i]] = i;
            List<DlParamInfo> cols = found.Values.Where(p => readOnlyToo || p.Writable)
                .OrderBy(p => { int at; return first.TryGetValue(ParamIdOf(p.Key), out at) ? at : int.MaxValue; })
                .ThenBy(p => p.Writable ? 0 : 1).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (DlParamInfo p in cols)
                table.Columns.Add(new DlColumn { Heading = p.Name, Key = p.Key, Editable = p.Writable });
            List<long> pids = cols.Select(p => ParamIdOf(p.Key)).ToList();

            IEnumerable<Element> rowsOf = kind.Elements;
            if (maxRows > 0 && kind.Elements.Count > maxRows)
            {
                rowsOf = kind.Elements.Take(maxRows);
                table.TotalRows = kind.Elements.Count;
            }
            foreach (Element e in rowsOf)
            {
                var row = new DlRow { Id = e.Id.Value };
                foreach (var i in info) AddInfo(row, Safe(() => i.Value(e)));
                Dictionary<long, Parameter> map = Efr.ParamMap(e);
                foreach (long pid in pids)
                {
                    Parameter param;
                    map.TryGetValue(pid, out param);
                    row.Values.Add(param != null ? Efr.ReadParam(doc, param) : "");
                    row.Editable.Add(param != null && Writable(param));
                    row.Present.Add(param != null);
                }
                table.Rows.Add(row);
            }
            return table;
        }

        // ----------------------------------------------------------------- new elements

        /// <summary>The map key of the Sheets table's Title block column.</summary>
        public const string TitleBlockKey = "X:Title block";

        /// <summary>The map key of a room's or space's Phase column (there when read-only parameters were exported).</summary>
        public static readonly string PhaseKey = "I:" + ((long)(int)BuiltInParameter.ROOM_PHASE).ToString(CultureInfo.InvariantCulture);

        /// <summary>True for the kinds a row marked NEW can create.</summary>
        public static bool CanCreate(string kind)
        {
            return kind == "sheets" || kind == "rooms" || kind == "spaces";
        }

        public static string CreateNoun(string kind)
        {
            return kind == "sheets" ? "sheet" : kind == "rooms" ? "room" : kind == "spaces" ? "space" : "element";
        }

        private static string CategoryKind(long categoryId)
        {
            if (categoryId == (long)(int)BuiltInCategory.OST_Sheets) return "sheets";
            if (categoryId == (long)(int)BuiltInCategory.OST_Rooms) return "rooms";
            if (categoryId == (long)(int)BuiltInCategory.OST_MEPSpaces) return "spaces";
            return "";
        }

        /// <summary>A sheet list, room schedule or space schedule takes NEW rows too (not a key schedule).</summary>
        private static string ScheduleKind(ViewSchedule vs)
        {
            try
            {
                ScheduleDefinition d = vs.Definition;
                return d.IsKeySchedule ? "" : CategoryKind(d.CategoryId.Value);
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static string TitleBlockName(FamilySymbol symbol)
        {
            return symbol == null ? "" : Safe(() => symbol.FamilyName) + ": " + Safe(() => symbol.Name);
        }

        /// <summary>Sheet id -> the title block on it ("Family: Type"; the first, where a sheet has several).</summary>
        private static Dictionary<long, string> TitleBlocksBySheet(Document doc)
        {
            var map = new Dictionary<long, string>();
            foreach (FamilyInstance fi in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                try
                {
                    long owner = fi.OwnerViewId.Value;
                    if (!map.ContainsKey(owner)) map[owner] = TitleBlockName(fi.Symbol);
                }
                catch (Exception)
                {
                }
            }
            return map;
        }

        /// <summary>
        /// The title block type a new sheet gets: the one named ("Family: Type", or a type or family name on its own), else
        /// the one most sheets use, else the first loaded, else none. A name that matches nothing is an error, not a guess.
        /// </summary>
        private static ElementId ResolveTitleBlock(Document doc, string wanted)
        {
            List<FamilySymbol> symbols = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().ToList();
            wanted = (wanted ?? "").Trim();
            if (wanted.Length > 0)
            {
                Func<string, string> norm = s => (s ?? "").Replace(" ", "").ToUpperInvariant();
                string w = norm(wanted);
                FamilySymbol hit = symbols.FirstOrDefault(s => norm(TitleBlockName(s)) == w)
                                   ?? symbols.FirstOrDefault(s => norm(Safe(() => s.Name)) == w)
                                   ?? symbols.FirstOrDefault(s => norm(Safe(() => s.FamilyName)) == w);
                if (hit == null) throw new InvalidOperationException("no title block named \"" + wanted + "\" is loaded");
                return hit.Id;
            }
            var used = new Dictionary<long, int>();
            foreach (FamilyInstance fi in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                long id = fi.GetTypeId().Value;
                int n;
                used[id] = used.TryGetValue(id, out n) ? n + 1 : 1;
            }
            if (used.Count > 0)
            {
                long most = used.OrderByDescending(p => p.Value).First().Key;
                return RevoBIM.Helpers.RevitCompat.Id(most);
            }
            return symbols.Count > 0 ? symbols[0].Id : ElementId.InvalidElementId;
        }

        /// <summary>The phase a new room or space goes in: the one named, else the project's last.</summary>
        private static Phase ResolvePhase(Document doc, string wanted)
        {
            var phases = new List<Phase>();
            foreach (Phase p in doc.Phases) phases.Add(p);
            if (phases.Count == 0) throw new InvalidOperationException("the project has no phases");
            wanted = (wanted ?? "").Trim();
            if (wanted.Length == 0) return phases[phases.Count - 1];
            Phase hit = phases.FirstOrDefault(p => string.Equals(p.Name, wanted, StringComparison.CurrentCultureIgnoreCase));
            if (hit == null) throw new InvalidOperationException("no phase named \"" + wanted + "\"");
            return hit;
        }

        /// <summary>Makes the element a row marked NEW asks for: a sheet, or an unplaced room or space. Inside a transaction.</summary>
        private static Element Create(Document doc, DlNewRow nr)
        {
            switch (nr.Kind)
            {
                case "sheets": return ViewSheet.Create(doc, ResolveTitleBlock(doc, nr.TitleBlock));
                case "rooms": return doc.Create.NewRoom(ResolvePhase(doc, nr.Phase));
                case "spaces": return doc.Create.NewSpace(ResolvePhase(doc, nr.Phase));
            }
            throw new InvalidOperationException("rows marked NEW create sheets, rooms and spaces only");
        }

        private static long ParamIdOf(string key)
        {
            return long.Parse(key.Substring(2), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// One category's elements (or, by type, its types) with the parameters picked. Family and Type come first as
        /// information columns. Instance parameters are dropped in a by-type table.
        /// </summary>
        public static DlTable CategoryTable(Document doc, DlCategoryInfo cat, List<Element> elements, List<DlParamInfo> picked, bool byType)
        {
            var table = new DlTable { Name = cat.Name, Suffix = byType ? " (type)" : " (instance)", Source = "category", ByType = byType, Kind = byType ? "" : CategoryKind(cat.Id) };
            table.Columns.Add(new DlColumn { Heading = "Family", Key = "X:Family" });
            table.Columns.Add(new DlColumn { Heading = "Type", Key = "X:Type" });
            List<DlParamInfo> cols = byType ? picked.Where(p => p.IsType).ToList() : picked;
            foreach (DlParamInfo p in cols)
                table.Columns.Add(new DlColumn { Heading = p.Name, Key = p.Key, IsType = p.IsType, Editable = p.Writable });

            List<Element> rowsOf = elements.Where(e => e.Category.Id.Value == cat.Id).ToList();
            if (byType)
            {
                var types = new List<Element>();
                var seen = new HashSet<long>();
                foreach (Element e in rowsOf)
                {
                    ElementId tid = SafeTypeId(e);
                    if (tid != null && seen.Add(tid.Value))
                    {
                        Element t = doc.GetElement(tid);
                        if (t != null) types.Add(t);
                    }
                }
                rowsOf = types;
            }
            var typeMaps = new Dictionary<long, Dictionary<long, Parameter>>();
            foreach (Element e in rowsOf)
            {
                var row = new DlRow { Id = e.Id.Value };
                Element typeElem = byType ? e : (SafeTypeId(e) is ElementId tid ? doc.GetElement(tid) : null);
                row.Values.Add(FamilyName(e, typeElem));
                row.Editable.Add(false);
                row.Present.Add(true);
                row.Values.Add(typeElem != null ? Safe(() => typeElem.Name) : "");
                row.Editable.Add(false);
                row.Present.Add(true);
                Dictionary<long, Parameter> inst = byType ? null : Efr.ParamMap(e);
                Dictionary<long, Parameter> tmap = null;
                if (typeElem != null && !typeMaps.TryGetValue(typeElem.Id.Value, out tmap))
                {
                    tmap = Efr.ParamMap(typeElem);
                    typeMaps[typeElem.Id.Value] = tmap;
                }
                foreach (DlParamInfo p in cols)
                {
                    long pid = long.Parse(p.Key.Substring(2), CultureInfo.InvariantCulture);
                    Dictionary<long, Parameter> map = p.IsType ? tmap : inst;
                    Parameter param = null;
                    if (map != null) map.TryGetValue(pid, out param);
                    row.Values.Add(param != null ? Efr.ReadParam(doc, param) : "");
                    row.Editable.Add(param != null && Writable(param));
                    row.Present.Add(param != null);
                }
                table.Rows.Add(row);
            }
            return table;
        }

        private static string FamilyName(Element e, Element typeElem)
        {
            try
            {
                if (typeElem is ElementType et) return et.FamilyName ?? "";
            }
            catch (Exception) { }
            return "";
        }

        private static string Safe(Func<string> read)
        {
            try { return read() ?? ""; } catch (Exception) { return ""; }
        }

        // ----------------------------------------------------------------- import

        /// <summary>The parameter a column key names on this element (its type for a "T:" key), or null.</summary>
        public static Parameter Find(Document doc, Element element, string key, Dictionary<long, Dictionary<long, Parameter>> cache, out Element owner)
        {
            owner = null;
            if (element == null || key == null || key.Length < 3 || (key[0] != 'I' && key[0] != 'T')) return null;
            long pid;
            if (!long.TryParse(key.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out pid)) return null;
            owner = element;
            if (key[0] == 'T' && !(element is ElementType))
            {
                ElementId tid = SafeTypeId(element);
                owner = tid != null ? doc.GetElement(tid) : null;
                if (owner == null) return null;
            }
            Dictionary<long, Parameter> map;
            if (!cache.TryGetValue(owner.Id.Value, out map))
            {
                map = Efr.ParamMap(owner);
                cache[owner.Id.Value] = map;
            }
            Parameter p;
            if (map.TryGetValue(pid, out p)) return p;
            // a type column whose parameter this element's family carries on the element itself
            if (key[0] == 'T' && !(element is ElementType))
            {
                if (!cache.TryGetValue(element.Id.Value, out map))
                {
                    map = Efr.ParamMap(element);
                    cache[element.Id.Value] = map;
                }
                if (map.TryGetValue(pid, out p))
                {
                    owner = element;
                    return p;
                }
            }
            // an instance column whose parameter lives on the type for this element (as schedules show it)
            if (key[0] == 'I' && !(element is ElementType))
            {
                ElementId tid = SafeTypeId(element);
                Element t = tid != null ? doc.GetElement(tid) : null;
                if (t != null)
                {
                    if (!cache.TryGetValue(t.Id.Value, out map))
                    {
                        map = Efr.ParamMap(t);
                        cache[t.Id.Value] = map;
                    }
                    if (map.TryGetValue(pid, out p))
                    {
                        owner = t;
                        return p;
                    }
                }
            }
            return null;
        }

        /// <summary>The parameter named by a heading, on the element and then its type (for workbooks without a column map).</summary>
        public static string KeyByName(Document doc, Element element, string heading)
        {
            if (element == null || string.IsNullOrWhiteSpace(heading)) return null;
            try
            {
                Parameter p = element.LookupParameter(heading);
                if (p != null) return "I:" + p.Id.Value.ToString(CultureInfo.InvariantCulture);
                ElementId tid = SafeTypeId(element);
                Element t = tid != null ? doc.GetElement(tid) : null;
                p = t != null ? t.LookupParameter(heading) : null;
                if (p != null) return "T:" + p.Id.Value.ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
            }
            return null;
        }

        public static string Label(Element e)
        {
            if (e == null) return "";
            string name = Safe(() => e.Name);
            string cat = Safe(() => e.Category != null ? e.Category.Name : "");
            return (cat.Length > 0 ? cat + ": " : "") + name + " [" + e.Id.Value.ToString(CultureInfo.InvariantCulture) + "]";
        }

        /// <summary>
        /// Writes the changes in one transaction; each refusal is kept on its change (Error) and the rest still go in.
        /// A type parameter is written once per type. Returns the number written.
        /// </summary>
        public static int Apply(Document doc, List<DlChange> changes)
        {
            int written = 0;
            List<(string Name, int Id)> worksets = null;
            var cache = new Dictionary<long, Dictionary<long, Parameter>>();
            using (Transaction t = RevoBIM.Helpers.RevoTransaction.Start(doc, "Data Link: import from Excel"))
            {
                foreach (DlChange ch in changes)
                {
                    try
                    {
                        Element e;
                        if (ch.Create != null)
                        {
                            // a row marked NEW: its element is made once, by the first of its changes to get here
                            DlNewRow nr = ch.Create;
                            if (!nr.Tried)
                            {
                                nr.Tried = true;
                                try
                                {
                                    nr.Made = Create(doc, nr);
                                    doc.Regenerate();
                                }
                                catch (Exception ex)
                                {
                                    nr.Error = ex.Message;
                                    DlCore.Log("create failed (" + nr.Kind + ", sheet " + nr.Sheet + "): " + ex.Message);
                                }
                            }
                            e = nr.Made as Element;
                            if (e == null)
                            {
                                ch.Error = ch.Key.Length == 0 ? "not created: " + (nr.Error ?? "Revit made nothing") : "its element was not created";
                                continue;
                            }
                            ch.Id = e.Id.Value;
                            if (ch.Key.Length == 0)
                            {
                                written++;
                                continue;
                            }
                        }
                        else
                        {
                            e = doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(ch.Id));
                        }
                        Element owner;
                        Parameter p = Find(doc, e, ch.Key, cache, out owner);
                        if (p == null)
                        {
                            ch.Error = "parameter not found on the element";
                            continue;
                        }
                        (bool Ok, string Message) result;
                        if (p.Id.Value == Efr.PartitionParamId())
                        {
                            if (worksets == null) worksets = Efr.ReadWorksets(doc);
                            result = Efr.WriteWorkset(p, ch.New, worksets);
                        }
                        else
                        {
                            result = Efr.WriteParam(p, ch.New);
                        }
                        if (result.Ok) written++;
                        else ch.Error = string.IsNullOrEmpty(result.Message) ? "Revit refused the value" : result.Message;
                    }
                    catch (Exception ex)
                    {
                        ch.Error = ex.Message;
                    }
                }
                if (written == 0)
                {
                    t.RollBack();
                    return 0;
                }
                if (t.Commit() != TransactionStatus.Committed)
                {
                    foreach (DlChange ch in changes) if (ch.Error == null) ch.Error = "Revit rolled the import back";
                    return 0;
                }
            }
            // a new element is named as it ended up (its number and name are among the values just written)
            foreach (DlChange ch in changes)
            {
                Element made = ch.Create != null ? ch.Create.Made as Element : null;
                if (made != null) ch.Element = "NEW  " + Label(made);
            }
            return written;
        }
    }
}
