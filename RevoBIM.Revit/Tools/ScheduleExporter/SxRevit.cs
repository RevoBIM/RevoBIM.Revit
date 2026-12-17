using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Tools.ExcelForRevit;

namespace RevoBIM.Tools.ScheduleExporter
{
    /// <summary>A schedule as the Schedules list shows it.</summary>
    public sealed class SxScheduleInfo
    {
        public long Id;
        public string Name = "";
        public string Category = "";
        public string Kind = "";
        public int Fields;
        public bool Supported = true;
    }

    /// <summary>A category with elements, as the Categories list shows it.</summary>
    public sealed class SxCategoryInfo
    {
        public long Id;
        public string Name = "";
        public string Group = "";
        public int Count;
    }

    /// <summary>A parameter the picked categories carry.</summary>
    public sealed class SxParamInfo
    {
        public string Key = "";
        public string Name = "";
        public bool IsType;
        public bool Writable;
        public string Label { get { return Name + (IsType ? "  (type)" : ""); } }
    }

    /// <summary>Schedule Exporter, the Revit side: what can be exported, the tables, and writing an import back.</summary>
    public static class SxRevit
    {
        // ----------------------------------------------------------------- lists

        public static List<SxScheduleInfo> Schedules(Document doc)
        {
            var list = new List<SxScheduleInfo>();
            foreach (ViewSchedule vs in new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>())
            {
                try
                {
                    if (vs.IsTemplate || vs.IsTitleblockRevisionSchedule || vs.IsInternalKeynoteSchedule) continue;
                    ScheduleDefinition d = vs.Definition;
                    var info = new SxScheduleInfo { Id = vs.Id.Value, Name = vs.Name, Fields = CountVisible(d) };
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

        public static List<SxCategoryInfo> Categories(List<Element> elements)
        {
            var byId = new Dictionary<long, SxCategoryInfo>();
            foreach (Element e in elements)
            {
                Category c = e.Category;
                long id = c.Id.Value;
                SxCategoryInfo info;
                if (!byId.TryGetValue(id, out info))
                {
                    info = new SxCategoryInfo { Id = id, Name = c.Name, Group = c.CategoryType == CategoryType.Model ? "Model" : "Annotation" };
                    byId[id] = info;
                }
                info.Count++;
            }
            return byId.Values.OrderBy(c => c.Group == "Model" ? 0 : 1).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Every parameter the elements of these categories (a sample of each) and their types carry.</summary>
        public static List<SxParamInfo> Parameters(Document doc, List<Element> elements, ICollection<long> categoryIds, int sample = 300)
        {
            var found = new Dictionary<string, SxParamInfo>();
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

        private static void Gather(Element e, bool isType, Dictionary<string, SxParamInfo> found)
        {
            if (e == null) return;
            foreach (Parameter p in e.Parameters)
            {
                try
                {
                    string key = (isType ? "T:" : "I:") + p.Id.Value.ToString(CultureInfo.InvariantCulture);
                    bool writable = Writable(p);
                    SxParamInfo info;
                    if (found.TryGetValue(key, out info))
                    {
                        info.Writable = info.Writable || writable;
                        continue;
                    }
                    found[key] = new SxParamInfo { Key = key, Name = p.Definition.Name, IsType = isType, Writable = writable };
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

        /// <summary>A schedule as a table, read by Excel for Revit's own schedule reader (calculated columns included,
        /// with the value Revit works out). Null with a message when the schedule cannot be read.</summary>
        public static SxTable ScheduleTable(Document doc, ViewSchedule vs, out string error)
        {
            error = null;
            var model = new ScheduleModel(doc, vs);
            if (model.Error != null)
            {
                error = model.Error;
                return null;
            }
            var table = new SxTable { Name = vs.Name, Source = "schedule", Note = string.Join(" ", model.Notes) + " " + model.CalcNote };
            foreach (FieldInfo fi in model.Fields)
            {
                string key = fi.ParamId != null && Efr.IsValidId(fi.ParamId) && fi.Supported
                    ? (fi.IsType ? "T:" : "I:") + Efr.EidValue(fi.ParamId).ToString(CultureInfo.InvariantCulture)
                    : "X:" + fi.Name;
                table.Columns.Add(new SxColumn { Heading = fi.Name, Key = key, IsType = fi.IsType, Editable = fi.Supported, Calculated = fi.Calculated });
            }
            foreach (RowInfo r in model.Rows)
            {
                var row = new SxRow { Id = Efr.EidValue(r.ElemId) };
                for (int i = 0; i < model.Fields.Count; i++)
                {
                    CellInfo ci = r.Cells[i];
                    row.Values.Add(ci.Original ?? "");
                    row.Editable.Add(ci.Editable);
                    row.Present.Add(ci.Editable || !(ci.Reason ?? "").StartsWith("parameter not present", StringComparison.Ordinal));
                }
                table.Rows.Add(row);
            }
            return table;
        }

        /// <summary>
        /// One category's elements (or, by type, its types) with the parameters picked. Family and Type come first as
        /// information columns. Instance parameters are dropped in a by-type table.
        /// </summary>
        public static SxTable CategoryTable(Document doc, SxCategoryInfo cat, List<Element> elements, List<SxParamInfo> picked, bool byType)
        {
            var table = new SxTable { Name = cat.Name + (byType ? " (types)" : ""), Source = "category" };
            table.Columns.Add(new SxColumn { Heading = "Family", Key = "X:Family" });
            table.Columns.Add(new SxColumn { Heading = "Type", Key = "X:Type" });
            List<SxParamInfo> cols = byType ? picked.Where(p => p.IsType).ToList() : picked;
            foreach (SxParamInfo p in cols)
                table.Columns.Add(new SxColumn { Heading = p.Name, Key = p.Key, IsType = p.IsType, Editable = p.Writable });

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
                var row = new SxRow { Id = e.Id.Value };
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
                foreach (SxParamInfo p in cols)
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
        public static int Apply(Document doc, List<SxChange> changes)
        {
            int written = 0;
            List<(string Name, int Id)> worksets = null;
            var cache = new Dictionary<long, Dictionary<long, Parameter>>();
            using (var t = new Transaction(doc, "Schedule Exporter: import from Excel"))
            {
                t.Start();
                foreach (SxChange ch in changes)
                {
                    try
                    {
                        Element e = doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(ch.Id));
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
                    foreach (SxChange ch in changes) if (ch.Error == null) ch.Error = "Revit rolled the import back";
                    return 0;
                }
            }
            return written;
        }
    }
}
