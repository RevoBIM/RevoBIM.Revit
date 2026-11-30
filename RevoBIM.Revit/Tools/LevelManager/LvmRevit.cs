using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.LevelManager
{
    /// <summary>Everything read from the project for the table.</summary>
    public sealed class LvmProjectData
    {
        public List<LvmLevel> Levels = new List<LvmLevel>();
        public List<LvmElement> Elements = new List<LvmElement>();
        public Dictionary<long, ElementId> Ids = new Dictionary<long, ElementId>();
        public string DocKey = "";
        public string Title = "";
        public bool Workshared;
        public int Skipped;
    }

    /// <summary>Revit's selection, described the way the table describes elements (Level Autoset).</summary>
    public sealed class LvmSelectionData
    {
        public List<LvmElement> Infos = new List<LvmElement>();
        public Dictionary<long, ElementId> Ids = new Dictionary<long, ElementId>();
        public List<LvmLevel> Levels = new List<LvmLevel>();
        public string DocKey = "";
        public bool Cancelled;
    }

    public sealed class LvmIsolateReport
    {
        public string View = "";
        public bool Created;
        public int Isolated;
        public bool LevelsShown;
        public List<string> Notes = new List<string>();
        public bool Ok;
    }

    /// <summary>
    /// Level Manager - every read of the model, and the adapter the assign algorithm in LvmCore drives (port of lvm_revit.py).
    /// Built-in parameters and categories are looked up by name, so a member missing from one Revit release is just skipped.
    /// </summary>
    public static class LvmRevit
    {
        // =========================================================================
        // Small helpers
        // =========================================================================

        public static long IdValue(ElementId id)
        {
            return id == null ? 0 : id.Value;
        }

        public static BuiltInParameter? Bip(string name)
        {
            BuiltInParameter value;
            return Enum.TryParse(name, out value) ? value : (BuiltInParameter?)null;
        }

        public static BuiltInCategory? Bic(string name)
        {
            BuiltInCategory value;
            return Enum.TryParse(name, out value) ? value : (BuiltInCategory?)null;
        }

        public static string NameOf(Element element)
        {
            if (element == null) return "";
            try
            {
                return element.Name ?? "";
            }
            catch (Exception)
            {
            }
            try
            {
                Parameter p = element.get_Parameter(BuiltInParameter.SYMBOL_NAME_PARAM);
                if (p != null) return p.AsString() ?? "";
            }
            catch (Exception)
            {
            }
            return "";
        }

        public static Parameter ParamFor(Element element, string route)
        {
            if (element == null || string.IsNullOrEmpty(route)) return null;
            try
            {
                if (route.StartsWith("name:", StringComparison.Ordinal)) return element.LookupParameter(route.Substring(5));
                BuiltInParameter? member = Bip(route);
                return member == null ? null : element.get_Parameter(member.Value);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string DocKey(Document doc)
        {
            try
            {
                if (!string.IsNullOrEmpty(doc.PathName)) return doc.PathName;
            }
            catch (Exception)
            {
            }
            try
            {
                return doc.Title ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>True / false from Revit's canvas theme (the background colour where that cannot be read); null if unreadable.</summary>
        public static bool? CanvasIsDark(UIApplication uiapp)
        {
            bool? fromTheme = ChromeConfig.CanvasIsDark();
            if (fromTheme != null) return fromTheme;
            try
            {
                Color colour = uiapp.Application.BackgroundColor;
                return LvmCore.ColourIsDark(colour.Red, colour.Green, colour.Blue);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // =========================================================================
        // Positions
        // =========================================================================

        /// <summary>Where an element is: its location then its bounding box. The first three numbers are the anchor point.</summary>
        public static double[] Snapshot(Element element)
        {
            if (element == null) return null;
            var vals = new List<double>();
            try
            {
                Location loc = element.Location;
                var lp = loc as LocationPoint;
                var lc = loc as LocationCurve;
                if (lp != null)
                {
                    XYZ p = lp.Point;
                    vals.AddRange(new[] { p.X, p.Y, p.Z });
                }
                else if (lc != null)
                {
                    XYZ a = lc.Curve.GetEndPoint(0), b = lc.Curve.GetEndPoint(1);
                    vals.AddRange(new[] { a.X, a.Y, a.Z, b.X, b.Y, b.Z });
                }
            }
            catch (Exception)
            {
                vals.Clear();
            }
            try
            {
                BoundingBoxXYZ bb = element.get_BoundingBox(null);
                if (bb != null)
                {
                    if (vals.Count == 0) vals.AddRange(new[] { bb.Min.X, bb.Min.Y, bb.Min.Z });
                    vals.AddRange(new[] { bb.Min.X, bb.Min.Y, bb.Min.Z, bb.Max.X, bb.Max.Y, bb.Max.Z });
                }
            }
            catch (Exception)
            {
            }
            return vals.Count > 0 ? vals.ToArray() : null;
        }

        /// <summary>The elevation shown: a point family's insertion point, an MEP run's centreline at mid length, else the bottom of its box.</summary>
        public static double? AnchorZ(Element element)
        {
            try
            {
                Location loc = element.Location;
                var lp = loc as LocationPoint;
                if (lp != null) return lp.Point.Z;
                var lc = loc as LocationCurve;
                if (element is MEPCurve && lc != null) return lc.Curve.Evaluate(0.5, true).Z;
            }
            catch (Exception)
            {
            }
            try
            {
                BoundingBoxXYZ bb = element.get_BoundingBox(null);
                if (bb != null) return bb.Min.Z;
            }
            catch (Exception)
            {
            }
            try
            {
                var lc = element.Location as LocationCurve;
                if (lc != null) return lc.Curve.Evaluate(0.5, true).Z;
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static ConnectorManager ConnectorsOf(Element element)
        {
            try
            {
                var curve = element as MEPCurve;
                if (curve != null && curve.ConnectorManager != null) return curve.ConnectorManager;
                var fab = element as FabricationPart;
                if (fab != null && fab.ConnectorManager != null) return fab.ConnectorManager;
                var fi = element as FamilyInstance;
                if (fi != null && fi.MEPModel != null) return fi.MEPModel.ConnectorManager;
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>The pipes, ducts, trays and fittings joined to this element.</summary>
        public static List<ElementId> NeighbourIds(Element element)
        {
            var output = new List<ElementId>();
            ConnectorManager cm = ConnectorsOf(element);
            if (cm == null) return output;
            try
            {
                long own = IdValue(element.Id);
                foreach (Connector c in cm.Connectors)
                {
                    try
                    {
                        if (!c.IsConnected) continue;
                        foreach (Connector r in c.AllRefs)
                        {
                            Element owner = r.Owner;
                            if (owner == null || IdValue(owner.Id) == own) continue;
                            if (owner is MEPCurve || owner is FamilyInstance || owner is FabricationPart) output.Add(owner.Id);
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return output;
        }

        // =========================================================================
        // Reading the project
        // =========================================================================

        /// <summary>
        /// (route, level id, note). The route is the first level parameter that holds a level and can be written; hints
        /// remember per category which route hit last, so most elements need one lookup.
        /// </summary>
        private static string FindRoute(Element element, long catId, Dictionary<long, int> hints, out long levelId, out string note)
        {
            var order = Enumerable.Range(0, LvmCore.Routes.Length).ToList();
            int hint;
            if (hints.TryGetValue(catId, out hint))
            {
                order.Remove(hint);
                order.Insert(0, hint);
            }
            long firstReadOnly = 0;
            foreach (int idx in order)
            {
                string route = LvmCore.Routes[idx].Key;
                Parameter p = ParamFor(element, route);
                if (p == null || p.StorageType != StorageType.ElementId) continue;
                long lid;
                try
                {
                    lid = IdValue(p.AsElementId());
                }
                catch (Exception)
                {
                    continue;
                }
                if (lid <= 0) continue;
                bool readOnly;
                try
                {
                    readOnly = p.IsReadOnly;
                }
                catch (Exception)
                {
                    readOnly = true;
                }
                if (readOnly)
                {
                    if (firstReadOnly == 0) firstReadOnly = lid;
                    continue;
                }
                hints[catId] = idx;
                levelId = lid;
                note = "";
                return route;
            }
            if (firstReadOnly != 0)
            {
                levelId = firstReadOnly;
                note = "Level is read-only - set by its host or by Revit";
                return null;
            }
            try
            {
                levelId = IdValue(element.LevelId);
            }
            catch (Exception)
            {
                levelId = 0;
            }
            note = "Level is not editable";
            return null;
        }

        public static List<LvmLevel> ReadLevels(Document doc, Dictionary<long, ElementId> ids)
        {
            var levels = new List<LvmLevel>();
            foreach (Level lv in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>())
            {
                double proj;
                try
                {
                    proj = lv.ProjectElevation;
                }
                catch (Exception)
                {
                    continue;
                }
                double disp = proj;
                try
                {
                    Parameter p = lv.get_Parameter(BuiltInParameter.LEVEL_ELEV);
                    if (p != null) disp = p.AsDouble();
                }
                catch (Exception)
                {
                }
                long lid = IdValue(lv.Id);
                ids[lid] = lv.Id;
                levels.Add(new LvmLevel { Id = lid, Name = NameOf(lv), Proj = proj, Disp = disp });
            }
            return levels;
        }

        /// <summary>Elevations are shown on the basis Revit shows the levels on (project or survey): the shift most levels share.</summary>
        public static double DisplayShift(List<LvmLevel> levels)
        {
            var counts = new Dictionary<double, int>();
            foreach (LvmLevel lv in levels)
            {
                double key = Math.Round(lv.Disp - lv.Proj, 6);
                int c;
                counts.TryGetValue(key, out c);
                counts[key] = c + 1;
            }
            if (counts.Count == 0) return 0.0;
            return counts.OrderByDescending(kv => kv.Value).First().Key;
        }

        /// <summary>What the per-element reads share: caches, exclusions, workset table.</summary>
        private sealed class Context
        {
            public HashSet<long> Excluded = new HashSet<long>();
            public bool Workshared;
            public WorksetTable WsTable;
            public Dictionary<long, int> Hints = new Dictionary<long, int>();
            public Dictionary<long, string[]> TypeCache = new Dictionary<long, string[]>();
            public Dictionary<int, string> WsCache = new Dictionary<int, string>();
            public double Shift;
            public HashSet<long> LevelIds = new HashSet<long>();
        }

        private static Context ReadContext(Document doc, List<LvmLevel> levels)
        {
            var ctx = new Context();
            foreach (string name in LvmCore.ExcludedCategories)
            {
                BuiltInCategory? member = Bic(name);
                if (member != null) ctx.Excluded.Add(Convert.ToInt64(member.Value));
            }
            try
            {
                ctx.Workshared = doc.IsWorkshared;
            }
            catch (Exception)
            {
            }
            if (ctx.Workshared)
            {
                try
                {
                    ctx.WsTable = doc.GetWorksetTable();
                }
                catch (Exception)
                {
                    ctx.WsTable = null;
                }
            }
            ctx.Shift = DisplayShift(levels);
            foreach (LvmLevel lv in levels) ctx.LevelIds.Add(lv.Id);
            return ctx;
        }

        /// <summary>
        /// One element as the tool sees it, or null when it is not a model element on a level. keepUnlevelled (Level
        /// Autoset) describes those too, with level 0 and a note saying why, so a selection is reported in full.
        /// </summary>
        private static LvmElement ElementInfo(Document doc, Element e, Context ctx, bool keepUnlevelled = false)
        {
            Category cat = e.Category;
            if (cat == null || e is Level) return Unlevelled(e, "", "Not a model element", keepUnlevelled);
            long cid = IdValue(cat.Id);
            if (ctx.Excluded.Contains(cid) || e.ViewSpecific || cat.CategoryType != CategoryType.Model)
                return Unlevelled(e, cat.Name, "Not a model element - it has no level", keepUnlevelled);
            long lid;
            string note;
            string route = FindRoute(e, cid, ctx.Hints, out lid, out note);
            if (!ctx.LevelIds.Contains(lid)) return Unlevelled(e, cat.Name, "Not associated with a level", keepUnlevelled);
            bool assignable = route != null;
            long gid;
            try
            {
                gid = IdValue(e.GroupId);
            }
            catch (Exception)
            {
                gid = 0;
            }
            if (gid > 0)
            {
                assignable = false;
                route = null;
                note = "In group '" + NameOf(doc.GetElement(e.GroupId)) + "' - assign the group";
            }
            string fam = "", tname = "";
            try
            {
                ElementId tid = e.GetTypeId();
                long tkey = IdValue(tid);
                if (tkey > 0)
                {
                    string[] cached;
                    if (!ctx.TypeCache.TryGetValue(tkey, out cached))
                    {
                        Element t = doc.GetElement(tid);
                        string tf = "";
                        try
                        {
                            var et = t as ElementType;
                            if (et != null) tf = et.FamilyName ?? "";
                        }
                        catch (Exception)
                        {
                        }
                        ctx.TypeCache[tkey] = cached = new[] { tf, NameOf(t) };
                    }
                    fam = cached[0];
                    tname = cached[1];
                }
            }
            catch (Exception)
            {
            }
            string label;
            if (fam.Length > 0 && tname.Length > 0) label = fam + " : " + tname;
            else
            {
                label = NameOf(e);
                if (label.Length == 0) label = tname;
                if (label.Length == 0) label = cat.Name;
            }
            string ws = "";
            if (ctx.WsTable != null)
            {
                try
                {
                    int wid = e.WorksetId.IntegerValue;
                    if (!ctx.WsCache.TryGetValue(wid, out ws))
                    {
                        ws = ctx.WsTable.GetWorkset(e.WorksetId).Name ?? "";
                        ctx.WsCache[wid] = ws;
                    }
                }
                catch (Exception)
                {
                    ws = "";
                }
            }
            double? z = AnchorZ(e);
            return new LvmElement
            {
                Id = IdValue(e.Id), Level = lid, Category = cat.Name ?? "", Family = fam, Type = tname, Name = label, Workset = ws,
                Z = z, ZDisp = z == null ? (double?)null : z.Value + ctx.Shift, Route = route, Assignable = assignable, Note = note ?? "",
            };
        }

        private static LvmElement Unlevelled(Element e, string category, string note, bool keep)
        {
            if (!keep) return null;
            return new LvmElement
            {
                Id = IdValue(e.Id), Level = 0, Category = string.IsNullOrEmpty(category) ? "(no category)" : category, Name = NameOf(e),
                Route = null, Assignable = false, Note = note,
            };
        }

        /// <summary>Every level, and every model element associated with one.</summary>
        public static LvmProjectData ReadProject(Document doc, List<string> paramNames, Action<string> log = null)
        {
            log = log ?? (s => { });
            var watch = Stopwatch.StartNew();
            var data = new LvmProjectData();
            data.Levels = ReadLevels(doc, data.Ids);
            Context ctx = ReadContext(doc, data.Levels);
            foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                try
                {
                    LvmElement info = ElementInfo(doc, e, ctx);
                    if (info == null) continue;
                    data.Ids[info.Id] = e.Id;
                    data.Elements.Add(info);
                }
                catch (Exception)
                {
                    data.Skipped++;
                }
            }
            data.DocKey = DocKey(doc);
            data.Title = doc.Title ?? "";
            data.Workshared = ctx.Workshared;
            foreach (string name in paramNames ?? new List<string>())
            {
                Dictionary<long, string> values = ParamValues(doc, data.Elements.Select(el => el.Id).ToList(), data.Ids, name);
                foreach (LvmElement el in data.Elements)
                {
                    string v;
                    el.Params[name] = values.TryGetValue(el.Id, out v) ? v : "";
                }
            }
            log("read: " + data.Levels.Count + " levels, " + data.Elements.Count + " elements in " +
                (watch.Elapsed.TotalSeconds).ToString("0.0", LvmCore.Inv) + "s (" + data.Skipped + " unreadable)");
            return data;
        }

        // =========================================================================
        // Level Autoset - the Revit selection
        // =========================================================================

        /// <summary>Every selected element, described as the table describes it - including the ones with no level.</summary>
        public static LvmSelectionData DescribeSelection(Document doc, IEnumerable<ElementId> elementIds, Action<string> log = null)
        {
            log = log ?? (s => { });
            var data = new LvmSelectionData();
            data.Levels = ReadLevels(doc, data.Ids);
            Context ctx = ReadContext(doc, data.Levels);
            foreach (ElementId eid in elementIds)
            {
                try
                {
                    Element e = doc.GetElement(eid);
                    if (e == null) continue;
                    LvmElement info = ElementInfo(doc, e, ctx, true);
                    data.Ids[info.Id] = eid;
                    data.Infos.Add(info);
                }
                catch (Exception ex)
                {
                    log("selection: could not read element " + IdValue(eid) + ": " + ex.Message);
                }
            }
            data.DocKey = DocKey(doc);
            log("selection: " + data.Infos.Count + " element(s), " + data.Infos.Count(i => i.Level != 0) + " on a level");
            return data;
        }

        public static List<ElementId> SelectionIds(UIDocument uidoc)
        {
            try
            {
                return uidoc.Selection.GetElementIds().ToList();
            }
            catch (Exception)
            {
                return new List<ElementId>();
            }
        }

        /// <summary>Only model elements can be picked - no annotation, no links.</summary>
        private sealed class ModelPickFilter : ISelectionFilter
        {
            public bool AllowElement(Element e)
            {
                try
                {
                    Category cat = e.Category;
                    if (cat == null || e.ViewSpecific || e is Level) return false;
                    return cat.CategoryType == CategoryType.Model;
                }
                catch (Exception)
                {
                    return false;
                }
            }

            public bool AllowReference(Reference reference, XYZ position)
            {
                return false;
            }
        }

        /// <summary>
        /// PickObjects with the current selection already picked, so the user adds to it or takes from it. Null on Esc. The
        /// pick is put back into Revit's selection so the model shows what was chosen.
        /// </summary>
        public static List<ElementId> PickElements(UIDocument uidoc, IEnumerable<ElementId> preselected)
        {
            Document doc = uidoc.Document;
            var flt = new ModelPickFilter();
            var refs = new List<Reference>();
            foreach (ElementId eid in preselected)
            {
                try
                {
                    Element e = doc.GetElement(eid);
                    // a pre-picked tag or dimension the filter refuses fails the pick
                    if (e != null && flt.AllowElement(e)) refs.Add(new Reference(e));
                }
                catch (Exception)
                {
                }
            }
            IList<Reference> picked;
            try
            {
                picked = uidoc.Selection.PickObjects(ObjectType.Element, flt, "Select the elements to set a level on, then click Finish (Esc cancels)", refs);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return null;
            }
            var output = new List<ElementId>();
            var seen = new HashSet<long>();
            foreach (Reference r in picked)
            {
                if (seen.Add(IdValue(r.ElementId))) output.Add(r.ElementId);
            }
            SelectInRevit(uidoc, output, false);
            return output;
        }

        // =========================================================================
        // Parameters
        // =========================================================================

        public static string ParamText(Document doc, Parameter p)
        {
            if (p == null) return "";
            try
            {
                if (!p.HasValue) return "";
            }
            catch (Exception)
            {
            }
            try
            {
                switch (p.StorageType)
                {
                    case StorageType.String:
                        return p.AsString() ?? "";
                    case StorageType.ElementId:
                        string text = p.AsValueString();
                        if (!string.IsNullOrEmpty(text)) return text;
                        return NameOf(doc.GetElement(p.AsElementId()));
                }
                string vs = p.AsValueString();
                if (vs != null) return vs;
                if (p.StorageType == StorageType.Integer) return p.AsInteger().ToString(LvmCore.Inv);
                if (p.StorageType == StorageType.Double) return Math.Round(p.AsDouble(), 6).ToString("R", LvmCore.Inv);
            }
            catch (Exception)
            {
            }
            return "";
        }

        /// <summary>name's value on each element, falling back to its type.</summary>
        public static Dictionary<long, string> ParamValues(Document doc, List<long> eids, Dictionary<long, ElementId> idmap, string name)
        {
            var output = new Dictionary<long, string>();
            var typeCache = new Dictionary<long, string>();
            foreach (long i in eids)
            {
                try
                {
                    Element e = doc.GetElement(idmap[i]);
                    Parameter p = e.LookupParameter(name);
                    if (p == null)
                    {
                        ElementId tid = e.GetTypeId();
                        long tkey = IdValue(tid);
                        if (tkey > 0)
                        {
                            string cached;
                            if (!typeCache.TryGetValue(tkey, out cached))
                            {
                                Element t = doc.GetElement(tid);
                                cached = ParamText(doc, t != null ? t.LookupParameter(name) : null);
                                typeCache[tkey] = cached;
                            }
                            output[i] = cached;
                            continue;
                        }
                    }
                    output[i] = ParamText(doc, p);
                }
                catch (Exception)
                {
                    output[i] = "";
                }
            }
            return output;
        }

        /// <summary>Instance and type parameter names, sampled per category: (name, "Instance" / "Type" / "Instance + Type").</summary>
        public static List<KeyValuePair<string, string>> ParameterNames(Document doc, IEnumerable<LvmElement> infos, Dictionary<long, ElementId> idmap, int perCategory = 12)
        {
            var seen = new Dictionary<string, HashSet<string>>();
            var sampled = new Dictionary<string, int>();
            var doneTypes = new HashSet<long>();
            foreach (LvmElement info in infos)
            {
                string cat = info.Category ?? "";
                int n;
                sampled.TryGetValue(cat, out n);
                if (n >= perCategory) continue;
                sampled[cat] = n + 1;
                Element e;
                try
                {
                    e = doc.GetElement(idmap[info.Id]);
                }
                catch (Exception)
                {
                    continue;
                }
                if (e == null) continue;
                AddNames(seen, e, "Instance");
                try
                {
                    ElementId tid = e.GetTypeId();
                    long tkey = IdValue(tid);
                    if (tkey > 0 && doneTypes.Add(tkey))
                    {
                        Element t = doc.GetElement(tid);
                        if (t != null) AddNames(seen, t, "Type");
                    }
                }
                catch (Exception)
                {
                }
            }
            var output = new List<KeyValuePair<string, string>>();
            foreach (var kv in seen)
            {
                if (string.IsNullOrEmpty(kv.Key)) continue;
                output.Add(new KeyValuePair<string, string>(kv.Key, kv.Value.Count > 1 ? "Instance + Type" : kv.Value.First()));
            }
            return output.OrderBy(kv => kv.Key, LvmCore.Natural).ToList();
        }

        private static void AddNames(Dictionary<string, HashSet<string>> seen, Element e, string kind)
        {
            try
            {
                foreach (Parameter p in e.Parameters)
                {
                    try
                    {
                        string name = p.Definition.Name ?? "";
                        HashSet<string> kinds;
                        if (!seen.TryGetValue(name, out kinds)) seen[name] = kinds = new HashSet<string>();
                        kinds.Add(kind);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        // =========================================================================
        // Selection
        // =========================================================================

        public static List<long> CurrentSelection(UIDocument uidoc)
        {
            try
            {
                return uidoc.Selection.GetElementIds().Select(IdValue).ToList();
            }
            catch (Exception)
            {
                return new List<long>();
            }
        }

        public static int SelectInRevit(UIDocument uidoc, IEnumerable<ElementId> elementIds, bool show)
        {
            var ids = new List<ElementId>(elementIds);
            uidoc.Selection.SetElementIds(ids);
            if (show && ids.Count > 0)
            {
                try
                {
                    uidoc.ShowElements(ids);
                }
                catch (Exception)
                {
                }
            }
            return ids.Count;
        }

        // =========================================================================
        // The adapter the assign algorithm drives
        // =========================================================================

        /// <summary>Warnings deleted; errors recorded and the transaction rolled back.</summary>
        public sealed class Swallow : IFailuresPreprocessor
        {
            public readonly List<string> Messages = new List<string>();

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                bool errors = false;
                try
                {
                    foreach (FailureMessageAccessor f in accessor.GetFailureMessages())
                    {
                        try
                        {
                            if (f.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(f);
                            else
                            {
                                errors = true;
                                Messages.Add(f.GetDescriptionText() ?? "");
                            }
                        }
                        catch (Exception)
                        {
                            errors = true;
                        }
                    }
                }
                catch (Exception)
                {
                }
                return errors ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
            }
        }

        /// <summary>Revit side of LvmCore.AssignLevels. Ids are numbers; the ElementId objects are kept in idmap, never rebuilt.</summary>
        public sealed class Adapter : LvmCore.IAdapter
        {
            private readonly Document doc;
            private readonly Dictionary<long, ElementId> idmap;
            private readonly Action<string> log;
            private readonly Dictionary<long, List<long>> nb = new Dictionary<long, List<long>>();
            private readonly List<TransactionGroup> groups = new List<TransactionGroup>();
            private Transaction t;
            private Swallow pre;

            public Adapter(Document doc, Dictionary<long, ElementId> idmap, Action<string> log = null)
            {
                this.doc = doc;
                this.idmap = new Dictionary<long, ElementId>(idmap);
                this.log = log ?? (s => { });
            }

            private ElementId IdOf(long i)
            {
                ElementId eid;
                return idmap.TryGetValue(i, out eid) ? eid : RevitCompat.Id(i);
            }

            private Element Elem(long i)
            {
                ElementId eid;
                if (!idmap.TryGetValue(i, out eid)) return null;
                try
                {
                    return doc.GetElement(eid);
                }
                catch (Exception)
                {
                    return null;
                }
            }

            public void Checkout(List<long> ids, out List<long> held, out List<KeyValuePair<long, string>> refused)
            {
                refused = new List<KeyValuePair<long, string>>();
                bool workshared = false;
                try
                {
                    workshared = doc.IsWorkshared;
                }
                catch (Exception)
                {
                }
                if (!workshared)
                {
                    held = new List<long>(ids);
                    return;
                }
                var wanted = new List<ElementId>();
                foreach (long i in ids)
                    if (idmap.ContainsKey(i)) wanted.Add(idmap[i]);
                var got = new HashSet<long>();
                try
                {
                    foreach (ElementId eid in WorksharingUtils.CheckoutElements(doc, wanted)) got.Add(IdValue(eid));
                }
                catch (Exception ex)
                {
                    log("CheckoutElements failed: " + ex.Message);
                }
                foreach (long i in ids)
                {
                    if (got.Contains(i)) continue;
                    string owner = "";
                    try
                    {
                        owner = WorksharingUtils.GetWorksharingTooltipInfo(doc, idmap[i]).Owner ?? "";
                    }
                    catch (Exception)
                    {
                    }
                    refused.Add(new KeyValuePair<long, string>(i, owner.Length > 0 ? "Owned by " + owner : "Could not be borrowed"));
                }
                held = got.ToList();
            }

            public List<long> Neighbours(long i)
            {
                List<long> cached;
                if (nb.TryGetValue(i, out cached)) return cached;
                var output = new List<long>();
                Element e = Elem(i);
                if (e != null)
                {
                    foreach (ElementId eid in NeighbourIds(e))
                    {
                        long n = IdValue(eid);
                        if (!idmap.ContainsKey(n)) idmap[n] = eid;
                        output.Add(n);
                    }
                }
                nb[i] = output;
                return output;
            }

            public double[] Snapshot(long i)
            {
                return LvmRevit.Snapshot(Elem(i));
            }

            public bool SetLevel(long i, string route, long target)
            {
                Parameter p = ParamFor(Elem(i), route);
                if (p == null || p.IsReadOnly) return false;
                return p.Set(IdOf(target));
            }

            public List<string> Compensate(long i, string route, double dz)
            {
                Element e = Elem(i);
                if (e == null) return new List<string>();
                foreach (string entry in LvmCore.OffsetsFor(route))
                {
                    List<string> names = LvmCore.OffsetMembers(entry);
                    List<Parameter> members = names.Select(m => ParamFor(e, m)).ToList();
                    if (members.Count == 0 || members.Any(p => p == null)) continue;
                    if (members.Any(p => p.IsReadOnly || p.StorageType != StorageType.Double)) continue;
                    foreach (Parameter p in members) p.Set(LvmCore.CompensatedOffset(p.AsDouble(), dz));
                    return names.Select(LvmCore.RouteLabel).ToList();
                }
                return new List<string>();
            }

            public bool Move(long i, double dz)
            {
                Element e = Elem(i);
                if (e == null) return false;
                try
                {
                    if (e.Pinned) return false;
                }
                catch (Exception)
                {
                }
                try
                {
                    ElementTransformUtils.MoveElement(doc, e.Id, new XYZ(0, 0, dz));
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }

            public void Regenerate()
            {
                doc.Regenerate();
            }

            public void Begin(string name)
            {
                pre = new Swallow();
                t = new Transaction(doc, name);
                FailureHandlingOptions opts = t.GetFailureHandlingOptions();
                opts.SetFailuresPreprocessor(pre);
                opts.SetClearAfterRollback(true);
                t.SetFailureHandlingOptions(opts);
                t.Start();
            }

            public bool Commit()
            {
                return t.Commit() == TransactionStatus.Committed;
            }

            public void Rollback()
            {
                try
                {
                    t.RollBack();
                }
                catch (Exception)
                {
                }
            }

            public List<string> LastErrors()
            {
                return pre != null ? new List<string>(pre.Messages) : new List<string>();
            }

            public void GroupStart(string name)
            {
                var tg = new TransactionGroup(doc, name);
                tg.Start();
                groups.Add(tg);
            }

            /// <summary>A group cannot be rolled back while a transaction in it is open.</summary>
            private void CloseOpenTransaction()
            {
                try
                {
                    if (t != null && t.HasStarted() && !t.HasEnded()) t.RollBack();
                }
                catch (Exception)
                {
                }
            }

            public void GroupCommit()
            {
                TransactionGroup tg = groups[groups.Count - 1];
                groups.RemoveAt(groups.Count - 1);
                tg.Assimilate();
            }

            public void GroupRollback()
            {
                CloseOpenTransaction();
                TransactionGroup tg = groups[groups.Count - 1];
                groups.RemoveAt(groups.Count - 1);
                tg.RollBack();
            }

            /// <summary>Delete the level in its own transaction; refused (rolled back) if Revit would take any protected element with it.</summary>
            public string DeleteLevel(long level, HashSet<long> protect, out List<long> ids, out List<string> errors)
            {
                ids = new List<long>();
                errors = new List<string>();
                Begin("RevoBIM Level Manager - delete level");
                ICollection<ElementId> deleted;
                try
                {
                    deleted = doc.Delete(IdOf(level));
                }
                catch (Exception ex)
                {
                    Rollback();
                    errors.Add(ex.Message);
                    return "error";
                }
                var all = new HashSet<long>(deleted.Select(IdValue));
                List<long> hit = all.Where(protect.Contains).OrderBy(i => i).ToList();
                if (hit.Count > 0)
                {
                    Rollback();
                    ids = hit;
                    return "blocked";
                }
                if (!Commit())
                {
                    errors = LastErrors();
                    return "commit";
                }
                ids = all.OrderBy(i => i).ToList();
                return "ok";
            }

            public long LevelOf(long i, string route)
            {
                Element e = Elem(i);
                if (e == null) return 0;
                if (!string.IsNullOrEmpty(route))
                {
                    Parameter p = ParamFor(e, route);
                    if (p != null && p.StorageType == StorageType.ElementId)
                    {
                        try
                        {
                            return IdValue(p.AsElementId());
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                foreach (string r in LvmCore.RouteNames())
                {
                    Parameter p = ParamFor(e, r);
                    if (p == null || p.StorageType != StorageType.ElementId) continue;
                    long lid;
                    try
                    {
                        lid = IdValue(p.AsElementId());
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    if (lid > 0) return lid;
                }
                try
                {
                    return IdValue(e.LevelId);
                }
                catch (Exception)
                {
                    return 0;
                }
            }
        }

        // =========================================================================
        // Delete preview - Revit's own answer to "what goes with this level"
        // =========================================================================

        /// <summary>doc.Delete(level) inside a transaction that is rolled back, then each returned id classified once it exists again.</summary>
        public static LvmCore.Preview PreviewDelete(Document doc, long levelId, Dictionary<long, ElementId> idmap, ElementId activeViewId)
        {
            var preview = new LvmCore.Preview();
            // Revit will not delete the view you are in: check before asking it to
            if (activeViewId != null)
            {
                try
                {
                    var av = doc.GetElement(activeViewId) as View;
                    if (av != null && av.GenLevel != null && IdValue(av.GenLevel.Id) == levelId)
                    {
                        preview.ActiveBlocked = true;
                        preview.ActiveName = NameOf(av);
                        return preview;
                    }
                }
                catch (Exception)
                {
                }
            }
            ElementId target;
            if (!idmap.TryGetValue(levelId, out target)) target = RevitCompat.Id(levelId);
            List<ElementId> deleted;
            using (var t = new Transaction(doc, "RevoBIM Level Manager - delete preview"))
            {
                FailureHandlingOptions opts = t.GetFailureHandlingOptions();
                opts.SetFailuresPreprocessor(new Swallow());
                t.SetFailureHandlingOptions(opts);
                t.Start();
                try
                {
                    deleted = doc.Delete(target).ToList();
                }
                catch (Exception ex)
                {
                    t.RollBack();
                    preview.Error = ex.Message;
                    return preview;
                }
                t.RollBack();
            }
            long active = activeViewId != null ? IdValue(activeViewId) : long.MinValue;
            foreach (ElementId eid in deleted)
            {
                long i = IdValue(eid);
                if (i == levelId) continue;
                Element e = doc.GetElement(eid);
                if (e == null) continue;
                var item = new LvmCore.PreviewItem { Id = i, Kind = "other", Name = NameOf(e), Sheet = "" };
                try
                {
                    var sheet = e as ViewSheet;
                    var vp = e as Viewport;
                    var view = e as View;
                    if (sheet != null)
                    {
                        item.Kind = "sheet";
                        item.Name = sheet.SheetNumber + " - " + NameOf(sheet);
                    }
                    else if (vp != null)
                    {
                        item.Kind = "viewport";
                        var host = doc.GetElement(vp.SheetId) as ViewSheet;
                        if (host != null) item.Sheet = host.SheetNumber + " - " + NameOf(host);
                    }
                    else if (view != null)
                    {
                        item.Kind = view.IsTemplate ? "other" : "view";
                        if (i == active)
                        {
                            preview.ActiveBlocked = true;
                            preview.ActiveName = NameOf(view);
                        }
                    }
                    else
                    {
                        Category cat = e.Category;
                        if (cat != null && cat.CategoryType == CategoryType.Model && !e.ViewSpecific)
                        {
                            item.Kind = "model";
                            string tname = "";
                            try
                            {
                                tname = NameOf(doc.GetElement(e.GetTypeId()));
                            }
                            catch (Exception)
                            {
                            }
                            item.Name = cat.Name + ": " + (item.Name.Length > 0 ? item.Name : tname);
                        }
                    }
                }
                catch (Exception)
                {
                }
                preview.Items.Add(item);
            }
            return preview;
        }

        // =========================================================================
        // Isolate in 3D
        // =========================================================================

        /// <summary>The user's default 3D view, if there is one.</summary>
        public static View3D Default3d(Document doc)
        {
            string user = "";
            try
            {
                user = doc.Application.Username ?? "";
            }
            catch (Exception)
            {
            }
            var found = new Dictionary<string, View3D>();
            foreach (View3D v in new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>())
            {
                try
                {
                    if (v.IsTemplate || v.IsPerspective) continue;
                }
                catch (Exception)
                {
                    continue;
                }
                found[NameOf(v)] = v;
            }
            foreach (string name in LvmCore.Default3dNames(user))
            {
                View3D v;
                if (found.TryGetValue(name, out v)) return v;
            }
            return null;
        }

        public static View3D CreateDefault3d(Document doc)
        {
            ViewFamilyType vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
            if (vft == null) return null;
            string user = "";
            try
            {
                user = doc.Application.Username ?? "";
            }
            catch (Exception)
            {
            }
            using (var t = new Transaction(doc, "RevoBIM Level Manager - default 3D view"))
            {
                t.Start();
                try
                {
                    View3D view = View3D.CreateIsometric(doc, vft.Id);
                    try
                    {
                        view.Name = LvmCore.Default3dNames(doc.IsWorkshared ? user : "")[0];
                    }
                    catch (Exception)
                    {
                    }
                    t.Commit();
                    return view;
                }
                catch (Exception)
                {
                    try
                    {
                        t.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    return null;
                }
            }
        }

        /// <summary>
        /// Open the default 3D view, fit its section box round the elements, and temporarily isolate the elements with the
        /// levels and the section box. The reset is its own committed transaction, then the isolate, both in one
        /// TransactionGroup: a leftover isolate otherwise shows through the new one. The section box element is kept in the
        /// isolate list, or the isolate hides it.
        /// </summary>
        public static LvmIsolateReport IsolateIn3d(UIDocument uidoc, List<ElementId> elementIds, List<ElementId> levelIds, Action<string> log = null)
        {
            log = log ?? (s => { });
            Document doc = uidoc.Document;
            var report = new LvmIsolateReport();
            View3D view = Default3d(doc);
            if (view == null)
            {
                view = CreateDefault3d(doc);
                report.Created = true;
            }
            if (view == null)
            {
                report.Notes.Add("No 3D view type in the project to make a 3D view from.");
                return report;
            }
            report.View = NameOf(view);
            try
            {
                if (IdValue(uidoc.ActiveView.Id) != IdValue(view.Id)) uidoc.ActiveView = view;
            }
            catch (Exception ex)
            {
                report.Notes.Add("Could not open the view: " + ex.Message);
            }

            var boxes = new List<double[][]>();
            var keepElements = new List<ElementId>();
            foreach (ElementId eid in elementIds)
            {
                Element e = doc.GetElement(eid);
                if (e == null) continue;
                keepElements.Add(eid);
                try
                {
                    BoundingBoxXYZ bb = e.get_BoundingBox(null);
                    if (bb != null) boxes.Add(new[] { new[] { bb.Min.X, bb.Min.Y, bb.Min.Z }, new[] { bb.Max.X, bb.Max.Y, bb.Max.Z } });
                }
                catch (Exception)
                {
                }
            }
            double[][] box = LvmCore.BoxAround(boxes, LvmCore.SectionMarginMm / LvmCore.MmPerFt);

            using (var tg = new TransactionGroup(doc, "RevoBIM Level Manager - isolate in 3D"))
            {
                tg.Start();
                try
                {
                    using (var t = new Transaction(doc, "RevoBIM Level Manager - reset temporary view"))
                    {
                        t.Start();
                        foreach (TemporaryViewMode mode in new[] { TemporaryViewMode.TemporaryHideIsolate, TemporaryViewMode.RevealHiddenElements })
                        {
                            try
                            {
                                view.DisableTemporaryViewMode(mode);
                            }
                            catch (Exception)
                            {
                            }
                        }
                        t.Commit();
                    }

                    using (var t = new Transaction(doc, "RevoBIM Level Manager - isolate in 3D"))
                    {
                        var pre = new Swallow();
                        FailureHandlingOptions opts = t.GetFailureHandlingOptions();
                        opts.SetFailuresPreprocessor(pre);
                        t.SetFailureHandlingOptions(opts);
                        t.Start();
                        if (box != null)
                        {
                            var bbx = new BoundingBoxXYZ
                            {
                                Min = new XYZ(box[0][0], box[0][1], box[0][2]),
                                Max = new XYZ(box[1][0], box[1][1], box[1][2]),
                            };
                            try
                            {
                                view.IsSectionBoxActive = true;
                            }
                            catch (Exception)
                            {
                            }
                            view.SetSectionBox(bbx);
                        }
                        doc.Regenerate();
                        var keep = new List<ElementId>(keepElements);
                        keep.AddRange(levelIds);
                        try
                        {
                            keep.AddRange(view.GetDependentElements(new ElementCategoryFilter(BuiltInCategory.OST_SectionBox)));
                        }
                        catch (Exception ex)
                        {
                            report.Notes.Add("Section box element not found: " + ex.Message);
                        }
                        try
                        {
                            Category cat = Category.GetCategory(doc, BuiltInCategory.OST_Levels);
                            if (cat != null && view.GetCategoryHidden(cat.Id))
                            {
                                if (view.CanCategoryBeHidden(cat.Id))
                                {
                                    view.SetCategoryHidden(cat.Id, false);
                                    report.LevelsShown = true;
                                }
                                else report.Notes.Add("Levels are hidden by the view's template.");
                            }
                        }
                        catch (Exception)
                        {
                            report.Notes.Add("Levels are hidden in this view and could not be shown.");
                        }
                        view.IsolateElementsTemporary(keep);
                        if (t.Commit() != TransactionStatus.Committed)
                        {
                            report.Notes.Add("Revit refused the isolate: " + string.Join("; ", pre.Messages));
                            tg.RollBack();
                            return report;
                        }
                    }
                    tg.Assimilate();
                }
                catch (Exception ex)
                {
                    try
                    {
                        if (tg.HasStarted() && !tg.HasEnded()) tg.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    report.Notes.Add("Isolate failed: " + ex.Message);
                    return report;
                }
            }
            try
            {
                report.Ok = view.IsTemporaryHideIsolateActive();
            }
            catch (Exception)
            {
                report.Ok = true;
            }
            report.Isolated = keepElements.Count;
            try
            {
                uidoc.RefreshActiveView();
            }
            catch (Exception)
            {
            }
            if (box != null)
            {
                try
                {
                    foreach (UIView uiview in uidoc.GetOpenUIViews())
                        if (IdValue(uiview.ViewId) == IdValue(view.Id))
                            uiview.ZoomAndCenterRectangle(new XYZ(box[0][0], box[0][1], box[0][2]), new XYZ(box[1][0], box[1][1], box[1][2]));
                }
                catch (Exception)
                {
                }
            }
            try
            {
                uidoc.Selection.SetElementIds(keepElements);
            }
            catch (Exception)
            {
            }
            log("isolate: " + report.Isolated + " element(s) in " + report.View + "; section box " + (box != null ? "fitted" : "unchanged"));
            return report;
        }
    }

    /// <summary>
    /// Revit's SelectionChanged (2023+), hooked once with one delegate and removed with the same one. Revit only lets an
    /// event be removed in API context; outside it the removal throws, the watch stays hooked, and the next attempt (an
    /// ExternalEvent job, or the next launch) finishes it.
    /// </summary>
    public sealed class LvmSelectionWatch
    {
        private readonly UIApplication uiapp;
        public Action Callback;
        private EventHandler<SelectionChangedEventArgs> handler;
        public bool Hooked;

        public LvmSelectionWatch(UIApplication uiapp, Action callback)
        {
            this.uiapp = uiapp;
            Callback = callback;
        }

        public bool Hook()
        {
            if (Hooked) return true;
            try
            {
                handler = (s, a) =>
                {
                    try
                    {
                        if (Callback != null) Callback();
                    }
                    catch (Exception)
                    {
                    }
                };
                uiapp.SelectionChanged += handler;
                Hooked = true;
            }
            catch (Exception)
            {
                Hooked = false;
            }
            return Hooked;
        }

        public bool Unhook()
        {
            if (!Hooked) return true;
            try
            {
                uiapp.SelectionChanged -= handler;
            }
            catch (Exception)
            {
                return false;
            }
            Hooked = false;
            handler = null;
            return true;
        }
    }
}
