using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.DuctAccessoryResize
{
    /// <summary>
    /// Duct Accessory Resize - everything that reads or writes the model (port of dar_revit.py). Every function here runs
    /// in a valid API context: the command's first read, or a job on the window's ExternalEvent.
    /// </summary>
    public static class DarRevit
    {
        private static readonly Dictionary<string, BuiltInParameter> DuctBip = new Dictionary<string, BuiltInParameter>
        {
            { "w", BuiltInParameter.RBS_CURVE_WIDTH_PARAM },
            { "h", BuiltInParameter.RBS_CURVE_HEIGHT_PARAM },
            { "d", BuiltInParameter.RBS_CURVE_DIAMETER_PARAM },
        };

        private static readonly Dictionary<string, BuiltInCategory> KindCategory = new Dictionary<string, BuiltInCategory>
        {
            { DarCore.KindAcc, BuiltInCategory.OST_DuctAccessory },
            { DarCore.KindTerm, BuiltInCategory.OST_DuctTerminal },
        };

        public const string TransactionName = "RevoBIM Duct Accessory Resize";

        // ============================================================
        // lookups
        // ============================================================

        public static long Eid(ElementId id)
        {
            return id == null ? 0 : id.Value;
        }

        private static bool IsCat(Element element, BuiltInCategory bic)
        {
            try
            {
                Category cat = element == null ? null : element.Category;
                return cat != null && cat.Id.Value == (long)bic;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool IsDuct(Element e) { return IsCat(e, BuiltInCategory.OST_DuctCurves); }

        /// <summary>DarCore.KindAcc / KindTerm, or null for anything else.</summary>
        public static string FamilyKind(Element e)
        {
            if (IsCat(e, BuiltInCategory.OST_DuctAccessory)) return DarCore.KindAcc;
            if (IsCat(e, BuiltInCategory.OST_DuctTerminal)) return DarCore.KindTerm;
            return null;
        }

        public static bool Allowed(Element e)
        {
            return IsDuct(e) || FamilyKind(e) != null;
        }

        public static string SafeName(Element element)
        {
            if (element == null) return "";
            try
            {
                return element.Name ?? "";
            }
            catch (Exception)
            {
            }
            foreach (BuiltInParameter bip in new[] { BuiltInParameter.SYMBOL_NAME_PARAM, BuiltInParameter.ALL_MODEL_TYPE_NAME })
            {
                try
                {
                    Parameter p = element.get_Parameter(bip);
                    if (p != null && p.HasValue) return p.AsString() ?? "";
                }
                catch (Exception)
                {
                }
            }
            return "";
        }

        public static Element TypeOf(Document doc, Element element)
        {
            try
            {
                return doc.GetElement(element.GetTypeId());
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IsDouble(Parameter p)
        {
            try
            {
                return p != null && p.StorageType == StorageType.Double;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static double? ReadMm(Parameter p)
        {
            if (!IsDouble(p)) return null;
            try
            {
                if (!p.HasValue) return null;
                return DarCore.FtToMm(p.AsDouble());
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool ReadOnly(Parameter p)
        {
            try
            {
                return p.IsReadOnly;
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>
        /// Every route to a named length parameter. LookupParameter and GetParameters do not always hand back the same
        /// object, and a family can carry two parameters of one name, so a writable one is preferred.
        /// </summary>
        private static Parameter Lookup(Element element, string name)
        {
            if (element == null || string.IsNullOrEmpty(name)) return null;
            var found = new List<Parameter>();
            try
            {
                found.AddRange(element.GetParameters(name));
            }
            catch (Exception)
            {
            }
            try
            {
                Parameter p = element.LookupParameter(name);
                if (p != null) found.Add(p);
            }
            catch (Exception)
            {
            }
            List<Parameter> doubles = found.Where(IsDouble).ToList();
            if (doubles.Count == 0) return null;
            foreach (Parameter p in doubles)
            {
                try
                {
                    if (!p.IsReadOnly) return p;
                }
                catch (Exception)
                {
                }
            }
            return doubles[0];
        }

        /// <summary>The parameter and where it was found, "instance" or "type" - instance first.</summary>
        private static Parameter AccParam(Document doc, Element element, string name, out string where)
        {
            Parameter p = Lookup(element, name);
            if (p != null)
            {
                where = "instance";
                return p;
            }
            p = Lookup(TypeOf(doc, element), name);
            where = p != null ? "type" : null;
            return p;
        }

        private static Parameter LookupAny(Document doc, Element element, string name)
        {
            return Lookup(element, name) ?? Lookup(TypeOf(doc, element), name);
        }

        private static string DuctShape(Document doc, Element element)
        {
            try
            {
                var type = TypeOf(doc, element) as DuctType;
                if (type != null)
                {
                    string shape = type.Shape.ToString().ToLowerInvariant();
                    if (shape.Contains("rect")) return DarCore.ShapeRect;
                    if (shape.Contains("round")) return DarCore.ShapeRound;
                    if (shape.Contains("oval")) return "oval";
                }
            }
            catch (Exception)
            {
            }
            double? diameter = ReadMm(element.get_Parameter(DuctBip["d"]));
            if (diameter != null && diameter.Value != 0) return DarCore.ShapeRound;
            double? width = ReadMm(element.get_Parameter(DuctBip["w"]));
            if (width != null && width.Value != 0) return DarCore.ShapeRect;
            return null;
        }

        // ============================================================
        // connectors
        // ============================================================

        /// <summary>
        /// A duct carries its ConnectorManager directly, a family instance through MEPModel - reading only one of them
        /// silently finds nothing on the other.
        /// </summary>
        private static List<Connector> Connectors(Element element)
        {
            var list = new List<Connector>();
            ConnectorManager manager = null;
            try
            {
                var curve = element as MEPCurve;
                if (curve != null) manager = curve.ConnectorManager;
                var instance = element as FamilyInstance;
                if (manager == null && instance != null && instance.MEPModel != null) manager = instance.MEPModel.ConnectorManager;
                if (manager == null) return list;
                foreach (Connector c in manager.Connectors) list.Add(c);
            }
            catch (Exception)
            {
            }
            return list;
        }

        private static double[] Xyz(XYZ point)
        {
            return new[] { point.X, point.Y, point.Z };
        }

        /// <summary>(own connector, other connector, other element) for every physical connection - logical (system) ones are left out.</summary>
        private static List<Tuple<Connector, Connector, Element>> PhysicalLinks(Element element)
        {
            var result = new List<Tuple<Connector, Connector, Element>>();
            long own = Eid(element.Id);
            foreach (Connector connector in Connectors(element))
            {
                var refs = new List<Connector>();
                try
                {
                    if (!connector.IsConnected) continue;
                    foreach (Connector other in connector.AllRefs) refs.Add(other);
                }
                catch (Exception)
                {
                    continue;
                }
                foreach (Connector other in refs)
                {
                    Element owner;
                    try
                    {
                        owner = other.Owner;
                        if (owner == null || Eid(owner.Id) == own) continue;
                        if (other.ConnectorType.ToString().ToLowerInvariant().Contains("logical")) continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    result.Add(Tuple.Create(connector, other, owner));
                }
            }
            return result;
        }

        private static string ConnectionSummary(Element element)
        {
            var parts = new List<string>();
            foreach (Tuple<Connector, Connector, Element> link in PhysicalLinks(element))
            {
                string kind = FamilyKind(link.Item3) ?? (IsDuct(link.Item3) ? "duct" : "fitting/other");
                parts.Add(kind + " " + Eid(link.Item3.Id));
            }
            return parts.Count > 0 ? string.Join(", ", parts) : "nothing";
        }

        private sealed class Pair
        {
            public ElementId A, B;
            public double[] PA, PB;
        }

        /// <summary>
        /// Disconnect every connection between these elements and a duct accessory or air terminal - either end being the
        /// family. Revit otherwise tries to push a duct's new size through the connector into the family, and one that
        /// cannot follow is answered with 'connected in a network and can no longer keep the connectivity'.
        /// </summary>
        private static List<Pair> DetachAccessories(IEnumerable<Element> elements, DarLog log)
        {
            var pairs = new List<Pair>();
            var seen = new HashSet<string>();
            foreach (Element element in elements)
            {
                bool elementIsFamily = FamilyKind(element) != null;
                foreach (Tuple<Connector, Connector, Element> link in PhysicalLinks(element))
                {
                    if (!(elementIsFamily || FamilyKind(link.Item3) != null)) continue;
                    double[] pa = Xyz(link.Item1.Origin), pb = Xyz(link.Item2.Origin);
                    string key = DarCore.PairKey(Eid(element.Id), pa, Eid(link.Item3.Id), pb);
                    if (!seen.Add(key)) continue;
                    pairs.Add(new Pair { A = element.Id, PA = pa, B = link.Item3.Id, PB = pb });
                    link.Item1.DisconnectFrom(link.Item2);
                }
            }
            if (pairs.Count > 0) log.Add("  detached " + pairs.Count + " accessory connections");
            return pairs;
        }

        private static Connector ConnectorNear(Element element, double[] point)
        {
            List<Connector> found = Connectors(element);
            int index = DarCore.Nearest(found.Select(c => Xyz(c.Origin)).ToList(), point);
            return index < 0 ? null : found[index];
        }

        /// <summary>
        /// Reconnect what DetachAccessories took apart, finding each end again by position, and prove every one is
        /// connected. Anything that will not reconnect throws, so the transaction rolls back rather than leaving a broken system.
        /// </summary>
        private static void Reattach(Document doc, List<Pair> pairs, DarLog log)
        {
            var failed = new List<string>();
            foreach (Pair pair in pairs)
            {
                Connector a = ConnectorNear(doc.GetElement(pair.A), pair.PA);
                Connector b = ConnectorNear(doc.GetElement(pair.B), pair.PB);
                string label = Eid(pair.A) + " to " + Eid(pair.B);
                if (a == null || b == null)
                {
                    failed.Add(label + " (connector moved)");
                    continue;
                }
                try
                {
                    if (!a.IsConnectedTo(b)) a.ConnectTo(b);
                }
                catch (Exception err)
                {
                    failed.Add(label + " (" + err.Message + ")");
                    continue;
                }
                try
                {
                    if (!a.IsConnectedTo(b)) failed.Add(label + " (did not hold)");
                }
                catch (Exception)
                {
                }
            }
            if (pairs.Count > 0) log.Add("  reconnected " + (pairs.Count - failed.Count) + " of " + pairs.Count);
            if (failed.Count > 0) throw new InvalidOperationException("could not reconnect " + string.Join("; ", failed));
        }

        // ============================================================
        // formula-driven parameters
        // ============================================================

        /// <summary>
        /// (document, family id) -> {parameter name: (formula, reporting)}, or null where the family could not be opened.
        /// Opening a family is the slow part, so each is opened once; Re-read parameters clears it.
        /// </summary>
        private static readonly Dictionary<string, Dictionary<string, Tuple<string, bool>>> Formulas =
            new Dictionary<string, Dictionary<string, Tuple<string, bool>>>();

        public static void ForgetFormulas()
        {
            Formulas.Clear();
        }

        /// <summary>
        /// Every parameter of the element's family with its formula, read from the family itself (EditFamily, closed
        /// unsaved). Must run with no transaction open - it is only called while reading.
        /// </summary>
        private static Dictionary<string, Tuple<string, bool>> FamilyFormulas(Document doc, Element element, DarLog log)
        {
            Family family = null;
            try
            {
                var symbol = TypeOf(doc, element) as FamilySymbol;
                if (symbol != null) family = symbol.Family;
            }
            catch (Exception)
            {
            }
            if (family == null) return null;
            string docKey;
            try
            {
                docKey = string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName;
            }
            catch (Exception)
            {
                docKey = "";
            }
            string key = docKey + "|" + Eid(family.Id);
            Dictionary<string, Tuple<string, bool>> cached;
            if (Formulas.TryGetValue(key, out cached)) return cached;
            Dictionary<string, Tuple<string, bool>> result = null;
            Document familyDoc = null;
            try
            {
                if (family.IsInPlace) throw new InvalidOperationException("an in-place family");
                familyDoc = doc.EditFamily(family);
                result = new Dictionary<string, Tuple<string, bool>>();
                foreach (FamilyParameter fp in familyDoc.FamilyManager.Parameters)
                {
                    string name;
                    try
                    {
                        name = fp.Definition.Name;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    string formula = "";
                    bool reporting = false;
                    try
                    {
                        formula = fp.Formula ?? "";
                    }
                    catch (Exception)
                    {
                    }
                    try
                    {
                        reporting = fp.IsReporting;
                    }
                    catch (Exception)
                    {
                    }
                    result[name] = Tuple.Create(formula, reporting);
                }
                log.Add("read " + result.Count + " parameters and their formulas from family '" + SafeName(family) + "'");
            }
            catch (Exception err)
            {
                log.Add("could not open family '" + SafeName(family) + "' to read its formulas: " + err.Message);
                result = null;
            }
            finally
            {
                if (familyDoc != null)
                {
                    try
                    {
                        familyDoc.Close(false);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            Formulas[key] = result;
            return result;
        }

        /// <summary>The length parameters an instance and its type carry - the only ones a size can be driven through.</summary>
        private static HashSet<string> LengthNames(Document doc, Element element)
        {
            var names = new HashSet<string>();
            foreach (Element owner in new[] { element, TypeOf(doc, element) })
            {
                if (owner == null) continue;
                try
                {
                    foreach (Parameter p in owner.Parameters)
                        if (IsDouble(p)) names.Add(p.Definition.Name);
                }
                catch (Exception)
                {
                }
            }
            return names;
        }

        /// <summary>
        /// A read-only size parameter is set by a formula in the family - the Mandik fire damper's BGL_Duct Width reads its
        /// Width. Find the parameter at the end of that formula and check it can be written here. A driver, or null with the reason.
        /// </summary>
        private static DarDriver FindDriver(Document doc, Element element, string name, string dim, DarLog log, out string reason)
        {
            reason = "";
            Dictionary<string, Tuple<string, bool>> formulas = FamilyFormulas(doc, element, log);
            if (formulas == null)
            {
                reason = "the family could not be opened to read its formula";
                return null;
            }
            List<string> chain;
            string driver = DarCore.ResolveDriver(name, dim, formulas, LengthNames(doc, element), out chain, out reason);
            if (driver.Length == 0) return null;
            string where;
            Parameter param = AccParam(doc, element, driver, out where);
            if (param == null)
            {
                reason = "it reads '" + driver + "', which this element does not carry";
                return null;
            }
            try
            {
                if (param.IsReadOnly)
                {
                    reason = "it reads '" + driver + "', which is read-only too";
                    return null;
                }
            }
            catch (Exception)
            {
            }
            Tuple<string, bool> own;
            return new DarDriver
            {
                Name = driver,
                Where = where,
                Chain = chain,
                Formula = formulas.TryGetValue(name, out own) ? own.Item1 ?? "" : "",
            };
        }

        // ============================================================
        // reading
        // ============================================================

        /// <summary>One row, as the rules in DarCore understand it.</summary>
        public static DarRow Describe(Document doc, Element element, Dictionary<string, string> settings, DarLog log)
        {
            log = log ?? new DarLog(false);
            Element type = TypeOf(doc, element);
            string family = "";
            try
            {
                var elementType = type as ElementType;
                if (elementType != null) family = elementType.FamilyName ?? "";
            }
            catch (Exception)
            {
            }
            var row = new DarRow
            {
                Id = Eid(element.Id),
                TypeId = Eid(element.GetTypeId()),
                Family = family,
                Type = SafeName(type),
            };
            if (IsDuct(element))
            {
                row.Kind = DarCore.KindDuct;
                row.Category = "Duct";
                row.ElShape = DuctShape(doc, element);
                foreach (string dim in DarCore.AllDims)
                {
                    Parameter param = null;
                    try
                    {
                        param = element.get_Parameter(DuctBip[dim]);
                    }
                    catch (Exception)
                    {
                    }
                    double? value = ReadMm(param);
                    if (value != null && value.Value != 0) row.Current[dim] = value.Value;
                    if (param != null) row.Sources[dim] = new DarSource { Where = "instance", Writable = !ReadOnly(param) };
                }
                return row;
            }
            string kind = FamilyKind(element);
            if (kind == null) return row;
            row.Kind = kind;
            row.Category = DarCore.KindLabel[kind];
            Dictionary<string, string> names = DarCore.SettingsNames(settings, kind);
            foreach (string dim in DarCore.AllDims)
            {
                string name;
                names.TryGetValue(dim, out name);
                name = name ?? "";
                row.ParamNames[dim] = name;
                if (name.Length == 0) continue;
                string where;
                Parameter param = AccParam(doc, element, name, out where);
                if (param == null) continue;
                bool writable = !ReadOnly(param);
                double? value = ReadMm(param);
                if (value != null) row.Current[dim] = value.Value;
                if (writable)
                {
                    row.Sources[dim] = new DarSource { Where = where, Writable = true };
                    continue;
                }
                // read-only: written through whatever its formula reads
                string reason;
                DarDriver driver = FindDriver(doc, element, name, dim, log, out reason);
                if (driver != null)
                {
                    row.Sources[dim] = new DarSource { Where = driver.Where, Writable = true };
                    row.Drivers[dim] = driver;
                }
                else
                {
                    row.Sources[dim] = new DarSource { Where = where, Writable = false };
                    row.RoReason[dim] = reason ?? "";
                }
            }
            return row;
        }

        private static string DictText<T>(Dictionary<string, T> map, Func<T, string> show)
        {
            return "{" + string.Join(", ", map.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + ": " + show(p.Value))) + "}";
        }

        public static List<DarRow> ReadRows(Document doc, IEnumerable<ElementId> ids, Dictionary<string, string> settings, DarLog log, out int skipped)
        {
            var rows = new List<DarRow>();
            skipped = 0;
            foreach (ElementId id in ids)
            {
                Element element = doc.GetElement(id);
                if (element == null || !Allowed(element))
                {
                    skipped++;
                    continue;
                }
                DarRow row;
                try
                {
                    row = Describe(doc, element, settings, log);
                }
                catch (Exception err)
                {
                    skipped++;
                    log.Add("could not read " + Eid(id) + ": " + err);
                    continue;
                }
                rows.Add(row);
                log.Add(row.Kind + " " + row.Id + " | " + row.Family + " : " + row.Type + " | shape " + (row.ElShape ?? "None")
                        + " | current " + DarCore.SizesText(row.Current)
                        + " | sources " + DictText(row.Sources, s => s.ToString())
                        + " | params " + DictText(row.ParamNames, s => "'" + s + "'")
                        + " | drivers " + DictText(row.Drivers, d => string.Join(" <- ", d.Chain))
                        + " | read-only " + DictText(row.RoReason, s => s)
                        + " | connected to " + ConnectionSummary(element));
            }
            var order = new Dictionary<string, int> { { DarCore.KindAcc, 0 }, { DarCore.KindTerm, 1 }, { DarCore.KindDuct, 2 } };
            return rows.OrderBy(r => order.ContainsKey(r.Kind ?? "") ? order[r.Kind] : 3)
                       .ThenBy(r => r.Family, StringComparer.Ordinal)
                       .ThenBy(r => r.Type, StringComparer.Ordinal)
                       .ThenBy(r => r.Id)
                       .ToList();
        }

        /// <summary>
        /// Every length parameter carried by the duct accessories, or the air terminals, actually in the project - instance
        /// and type. One instance per type is enough. info is {name: how many types carry it, where, on how many it is
        /// read-only}, which the dropdown shows beside each name and ranks by.
        /// </summary>
        public static List<string> CollectParams(Document doc, string kind, out Dictionary<string, DarParamInfo> info, out int typeCount)
        {
            info = new Dictionary<string, DarParamInfo>();
            var seen = new HashSet<long>();
            var collector = new FilteredElementCollector(doc).OfCategory(KindCategory[kind]).WhereElementIsNotElementType();
            foreach (Element element in collector)
            {
                long typeId = Eid(element.GetTypeId());
                if (!seen.Add(typeId)) continue;
                var found = new Dictionary<string, Tuple<string, bool>>();
                foreach (Tuple<string, Element> owner in new[] { Tuple.Create("instance", element), Tuple.Create("type", TypeOf(doc, element)) })
                {
                    if (owner.Item2 == null) continue;
                    var parameters = new List<Parameter>();
                    try
                    {
                        foreach (Parameter p in owner.Item2.Parameters) parameters.Add(p);
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    foreach (Parameter p in parameters)
                    {
                        if (!IsDouble(p)) continue;
                        string spec = "";
                        try
                        {
                            spec = p.Definition.GetDataType().TypeId;
                        }
                        catch (Exception)
                        {
                        }
                        if (!DarCore.IsSizeSpec(spec)) continue;
                        string name;
                        try
                        {
                            name = p.Definition.Name;
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        bool driven;
                        try
                        {
                            driven = p.IsReadOnly;
                        }
                        catch (Exception)
                        {
                            driven = false;
                        }
                        if (!found.ContainsKey(name)) found[name] = Tuple.Create(owner.Item1, driven);
                    }
                }
                foreach (KeyValuePair<string, Tuple<string, bool>> entry in found)
                {
                    DarParamInfo item;
                    if (!info.TryGetValue(entry.Key, out item))
                    {
                        item = new DarParamInfo();
                        info[entry.Key] = item;
                    }
                    item.Types++;
                    if (entry.Value.Item1 == "instance") item.Instance++;
                    else item.Type++;
                    if (entry.Value.Item2) item.Driven++;
                }
            }
            typeCount = seen.Count;
            return info.Keys.OrderBy(n => n.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static List<string> Environment(UIApplication uiapp)
        {
            var lines = new List<string>();
            try
            {
                lines.Add("Revit " + uiapp.Application.VersionNumber + " build " + uiapp.Application.VersionBuild);
            }
            catch (Exception)
            {
                lines.Add("Revit version unreadable");
            }
            try
            {
                Document doc = uiapp.ActiveUIDocument.Document;
                lines.Add("model: " + doc.Title + " | workshared: " + doc.IsWorkshared);
            }
            catch (Exception)
            {
            }
            return lines;
        }

        // ============================================================
        // selection
        // ============================================================

        private sealed class DuctAndAccessoryFilter : ISelectionFilter
        {
            public bool AllowElement(Element element)
            {
                try
                {
                    return Allowed(element);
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

        public static List<ElementId> SelectedIds(UIApplication uiapp, out int dropped)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            var keep = new List<ElementId>();
            dropped = 0;
            foreach (ElementId id in uidoc.Selection.GetElementIds())
            {
                if (Allowed(doc.GetElement(id))) keep.Add(id);
                else dropped++;
            }
            return keep;
        }

        /// <summary>PickObjects, with whatever ducts and accessories are already selected pre-loaded into the pick. Null when cancelled.</summary>
        public static List<ElementId> PickElements(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            var pre = new List<Reference>();
            int dropped;
            foreach (ElementId id in SelectedIds(uiapp, out dropped))
            {
                try
                {
                    pre.Add(new Reference(doc.GetElement(id)));
                }
                catch (Exception)
                {
                }
            }
            IList<Reference> refs;
            try
            {
                refs = uidoc.Selection.PickObjects(ObjectType.Element, new DuctAndAccessoryFilter(),
                                                   "RevoBIM Duct Accessory Resize - select ducts, duct accessories and air terminals, then Finish", pre);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return null;
            }
            List<ElementId> ids = refs.Select(r => r.ElementId).ToList();
            try
            {
                uidoc.Selection.SetElementIds(ids);
            }
            catch (Exception)
            {
            }
            return ids;
        }

        public static void ShowElement(UIApplication uiapp, long id)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            ElementId eid = RevitCompat.Id(id);
            uidoc.Selection.SetElementIds(new List<ElementId> { eid });
            try
            {
                uidoc.ShowElements(eid);
            }
            catch (Exception)
            {
            }
        }

        // ============================================================
        // writing
        // ============================================================

        /// <summary>Deletes warnings, records errors and rolls back on them, so Revit never raises a dialog in the middle of a run.</summary>
        private sealed class Swallower : IFailuresPreprocessor
        {
            public readonly List<string> Errors = new List<string>();
            public int Warnings;

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                bool hasError = false;
                var messages = new List<FailureMessageAccessor>();
                try
                {
                    messages.AddRange(accessor.GetFailureMessages());
                }
                catch (Exception)
                {
                }
                foreach (FailureMessageAccessor message in messages)
                {
                    FailureSeverity? severity = null;
                    string text;
                    try
                    {
                        severity = message.GetSeverity();
                    }
                    catch (Exception)
                    {
                    }
                    try
                    {
                        text = message.GetDescriptionText();
                    }
                    catch (Exception)
                    {
                        text = "(no description)";
                    }
                    if (severity == FailureSeverity.Warning)
                    {
                        try
                        {
                            accessor.DeleteWarning(message);
                            Warnings++;
                            continue;
                        }
                        catch (Exception)
                        {
                        }
                    }
                    hasError = true;
                    if (!Errors.Contains(text)) Errors.Add(text);
                }
                return hasError ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
            }
        }

        private static Transaction StartTransaction(Document doc, string name, out Swallower swallower)
        {
            var transaction = new Transaction(doc, name);
            transaction.Start();
            swallower = new Swallower();
            try
            {
                FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(swallower);
                options.SetClearAfterRollback(true);
                try
                {
                    options.SetForcedModalHandling(false);
                }
                catch (Exception)
                {
                }
                transaction.SetFailureHandlingOptions(options);
            }
            catch (Exception)
            {
            }
            return transaction;
        }

        private static void SetMm(Parameter param, double mm)
        {
            if (param == null) throw new InvalidOperationException("parameter missing");
            if (param.IsReadOnly) throw new InvalidOperationException("parameter '" + param.Definition.Name + "' is read-only");
            if (!param.Set(DarCore.MmToFt(mm))) throw new InvalidOperationException("Revit would not take " + DarCore.FmtMm(mm) + "mm");
        }

        /// <summary>The parameter actually written for a dimension: its driver when the chosen one is read-only, the chosen one otherwise.</summary>
        private static string WriteName(DarRow row, string dim, Dictionary<string, string> names)
        {
            DarDriver driver;
            if (row != null && row.Drivers.TryGetValue(dim, out driver) && !string.IsNullOrEmpty(driver.Name)) return driver.Name;
            return names[dim];
        }

        /// <summary>A driver written with the target, still to be proved: whether the size lands depends on the formula.</summary>
        private sealed class Solve
        {
            public long Id;
            public string Driven, Driver, Where, Formula;
            public double Target;
            public readonly List<double> Xs = new List<double>();
            public readonly List<double?> Ys = new List<double?>();
        }

        /// <summary>
        /// Read each driven parameter back, correct the ones that missed (DarCore.SolveStep), regenerate once per pass for
        /// the whole batch, and throw naming the formula where one never lands - the transaction then rolls that batch back
        /// rather than leaving a size nobody asked for.
        /// </summary>
        private static void SettleDrivers(Document doc, List<Solve> solves, DarLog log, int passes = DarCore.SolvePasses)
        {
            List<Solve> pending = solves.ToList();
            for (int pass = 0; pass < passes; pass++)
            {
                var missed = new List<Solve>();
                foreach (Solve solve in pending)
                {
                    Element element = doc.GetElement(RevitCompat.Id(solve.Id));
                    double? got = ReadMm(LookupAny(doc, element, solve.Driven));
                    solve.Ys.Add(got);
                    if (got != null && DarCore.SameMm(got, solve.Target)) continue;
                    double? next = DarCore.SolveStep(solve.Xs, solve.Ys, solve.Target);
                    if (next == null)
                        throw new InvalidOperationException("'" + solve.Driven + "' does not follow '" + solve.Driver + "' - formula: "
                                                            + (string.IsNullOrEmpty(solve.Formula) ? "(none)" : solve.Formula));
                    Element owner = solve.Where == "instance" ? element : TypeOf(doc, element);
                    SetMm(Lookup(owner, solve.Driver), next.Value);
                    solve.Xs.Add(next.Value);
                    log.Add("  " + solve.Id + ": '" + solve.Driven + "' read " + DarCore.FmtMm(got) + ", setting '" + solve.Driver + "' to "
                            + DarCore.FmtMm(next));
                    missed.Add(solve);
                }
                if (missed.Count == 0) return;
                doc.Regenerate();
                pending = missed;
            }
            foreach (Solve solve in pending)
            {
                Element element = doc.GetElement(RevitCompat.Id(solve.Id));
                double? got = ReadMm(LookupAny(doc, element, solve.Driven));
                if (got == null || !DarCore.SameMm(got, solve.Target))
                    throw new InvalidOperationException("'" + solve.Driven + "' would not reach " + DarCore.FmtMm(solve.Target) + " through '"
                                                        + solve.Driver + "' (reads " + DarCore.FmtMm(got) + ") - formula: "
                                                        + (string.IsNullOrEmpty(solve.Formula) ? "(none)" : solve.Formula));
            }
        }

        /// <summary>
        /// The type an instance moves to when its size lives on the type: one already named for the size, else the same type
        /// in another size, else a duplicate of its own type. Never edits a type other instances use.
        /// </summary>
        private static ElementId SwitchType(Document doc, Element element, string shape, Dictionary<string, double> target, List<string> dims,
                                            Dictionary<string, string> names, Dictionary<string, ElementId> cache, DarLog log, DarRow row)
        {
            var currentType = TypeOf(doc, element) as ElementType;
            if (currentType == null) throw new InvalidOperationException("the element has no type");
            string key = Eid(currentType.Id) + "|" + string.Join(",", DarCore.Dims(shape).Select(d =>
                (DarCore.Get(target, d) ?? 0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)));
            ElementId hit;
            if (cache.TryGetValue(key, out hit)) return hit;

            Func<Element, bool> fits = candidate =>
            {
                foreach (string dim in dims)
                    if (!DarCore.SameMm(ReadMm(Lookup(candidate, names[dim])), DarCore.Get(target, dim))) return false;
                return true;
            };

            string baseName = SafeName(currentType);
            string wanted = DarCore.TypeNameFor(shape, baseName, target);
            string stem = DarCore.StripSize(shape, baseName).ToLowerInvariant();
            var siblings = new List<Element>();
            try
            {
                var symbol = currentType as FamilySymbol;
                if (symbol != null)
                {
                    foreach (ElementId sid in symbol.Family.GetFamilySymbolIds())
                    {
                        Element sibling = doc.GetElement(sid);
                        if (sibling != null) siblings.Add(sibling);
                    }
                }
            }
            catch (Exception)
            {
            }
            Element chosen = siblings.FirstOrDefault(s => string.Equals(SafeName(s), wanted, StringComparison.OrdinalIgnoreCase) && fits(s));
            if (chosen == null)
            {
                long own = Eid(currentType.Id);
                chosen = siblings.FirstOrDefault(s => Eid(s.Id) != own && DarCore.StripSize(shape, SafeName(s)).ToLowerInvariant() == stem && fits(s));
            }
            if (chosen != null)
            {
                log.Add("  type " + baseName + " -> existing type '" + SafeName(chosen) + "'");
                cache[key] = chosen.Id;
                return chosen.Id;
            }
            string newName = DarCore.UniqueName(wanted, siblings.Select(SafeName));
            ElementType newType = currentType.Duplicate(newName);
            foreach (string dim in dims) SetMm(Lookup(newType, WriteName(row, dim, names)), target[dim]);
            log.Add("  type " + baseName + " -> duplicated as '" + newName + "'");
            cache[key] = newType.Id;
            return newType.Id;
        }

        /// <summary>
        /// Write one row's new size. byKind is {family kind: {dim: parameter name}} - a duct accessory and an air terminal
        /// rarely name their sizes the same way. Returns the driver writes still to be proved.
        /// </summary>
        private static List<Solve> WriteRow(Document doc, DarRow row, string shape, Dictionary<string, double> target,
                                            Dictionary<string, Dictionary<string, string>> byKind, string typeMode,
                                            Dictionary<string, ElementId> cache, DarLog log)
        {
            Dictionary<string, string> names;
            if (!byKind.TryGetValue(row.Kind ?? "", out names)) names = new Dictionary<string, string>();
            Element element = doc.GetElement(RevitCompat.Id(row.Id));
            if (element == null) throw new InvalidOperationException("element " + row.Id + " no longer exists");
            List<string> changed = DarCore.Dims(shape).Where(d => !DarCore.SameMm(DarCore.Get(row.Current, d), DarCore.Get(target, d))).ToList();
            log.Add("write " + row.Kind + " " + row.Id + ": " + DarCore.FmtSize(shape, row.Current) + " -> " + DarCore.FmtSize(shape, target));
            var solves = new List<Solve>();
            if (row.Kind == DarCore.KindDuct)
            {
                foreach (string dim in changed) SetMm(element.get_Parameter(DuctBip[dim]), target[dim]);
                return solves;
            }
            Func<string, string> whereOf = d =>
            {
                DarSource s;
                return row.Sources.TryGetValue(d, out s) ? s.Where : null;
            };
            List<string> typeDims = changed.Where(d => whereOf(d) == "type").ToList();
            List<string> instDims = changed.Where(d => whereOf(d) == "instance").ToList();
            if (typeDims.Count > 0)
            {
                if (typeMode == "edit")
                {
                    Element elementType = TypeOf(doc, element);
                    foreach (string dim in typeDims) SetMm(Lookup(elementType, WriteName(row, dim, names)), target[dim]);
                }
                else
                {
                    ElementId newTypeId = SwitchType(doc, element, shape, target, typeDims, names, cache, log, row);
                    if (Eid(newTypeId) != Eid(element.GetTypeId())) element.ChangeTypeId(newTypeId);
                }
            }
            foreach (string dim in instDims) SetMm(Lookup(element, WriteName(row, dim, names)), target[dim]);
            foreach (string dim in changed)
            {
                DarDriver driver;
                if (!row.Drivers.TryGetValue(dim, out driver)) continue;
                var solve = new Solve
                {
                    Id = row.Id,
                    Driven = names[dim],
                    Driver = driver.Name,
                    Where = whereOf(dim) ?? "instance",
                    Target = target[dim],
                    Formula = driver.Formula ?? "",
                };
                solve.Xs.Add(target[dim]);
                solves.Add(solve);
                log.Add("  " + names[dim] + " through '" + driver.Name + "' (" + string.Join(" <- ", driver.Chain) + ")");
            }
            return solves;
        }

        private static string OwnerOf(Document doc, ElementId id)
        {
            try
            {
                string owner = WorksharingUtils.GetWorksharingTooltipInfo(doc, id).Owner;
                if (!string.IsNullOrEmpty(owner)) return owner;
            }
            catch (Exception)
            {
            }
            try
            {
                Element element = doc.GetElement(id);
                Workset workset = doc.GetWorksetTable().GetWorkset(element.WorksetId);
                if (!string.IsNullOrEmpty(workset.Owner)) return "workset \"" + workset.Name + "\" owned by " + workset.Owner;
            }
            catch (Exception)
            {
            }
            return "another user";
        }

        /// <summary>
        /// Borrow before writing: an unborrowed element writes nothing and says nothing, because Revit asks in a dialog.
        /// Returns {id: reason} for what could not be borrowed. Owners are only asked about for those.
        /// </summary>
        private static Dictionary<long, string> Borrow(Document doc, List<ElementId> ids, DarLog log)
        {
            var locked = new Dictionary<long, string>();
            if (ids.Count == 0) return locked;
            try
            {
                if (!doc.IsWorkshared) return locked;
            }
            catch (Exception)
            {
                return locked;
            }
            HashSet<long> held = null;
            try
            {
                held = new HashSet<long>(WorksharingUtils.CheckoutElements(doc, ids).Select(Eid));
            }
            catch (Exception err)
            {
                log.Add("CheckoutElements failed: " + err);
            }
            foreach (ElementId id in ids)
            {
                long value = Eid(id);
                if (held != null && held.Contains(value)) continue;
                if (held == null)
                {
                    try
                    {
                        if (WorksharingUtils.GetCheckoutStatus(doc, id) != CheckoutStatus.OwnedByOtherUser) continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                }
                locked[value] = "LOCKED - held by " + OwnerOf(doc, id);
            }
            if (locked.Count > 0)
                log.Add("could not borrow: " + string.Join(", ", locked.Select(p => p.Key + ": " + p.Value)));
            return locked;
        }

        /// <summary>
        /// Resize every row the plan changes. Everything is tried in one transaction first, halving on refusal; the whole run
        /// is one undo step; sizes are read back only after the group has closed, because a commit regenerates and Revit can
        /// put a size back.
        /// </summary>
        public static DarResizeResult ApplyResize(UIApplication uiapp, List<DarRow> rows, string shape, Dictionary<string, double> typed,
                                                  Dictionary<string, string> settings, DarLog log)
        {
            Document doc = uiapp.ActiveUIDocument.Document;
            DarFlags flags = DarFlags.From(settings);
            string typeMode;
            if (!settings.TryGetValue("type_mode", out typeMode) || string.IsNullOrEmpty(typeMode)) typeMode = "switch";
            var names = new Dictionary<string, Dictionary<string, string>>();
            foreach (string kind in DarCore.FamilyKinds) names[kind] = DarCore.SettingsNames(settings, kind);
            var result = new DarResizeResult();
            Dictionary<string, string> clashes = DarCore.AllClashes(settings, shape);
            if (clashes.Count > 0)
            {
                string message = DarCore.JoinClashes(clashes);
                log.Add("stopped before writing: " + message);
                result.Stopped = message;
                return result;
            }

            var targets = new Dictionary<long, Dictionary<string, double>>();
            var plan = new List<DarRow>();
            foreach (DarRow r in rows)
            {
                string note;
                Dictionary<string, double> target;
                string state = DarCore.RowPlan(r, shape, typed, flags, out note, out target);
                if (!DarCore.ChangeStates.Contains(state)) continue;
                plan.Add(r);
                targets[r.Id] = target;
            }
            result.Asked = plan.Count;
            log.Section("resize " + DarCore.ShapeWord(shape) + ", " + plan.Count + " elements");
            log.Add("new sizes typed: " + DarCore.SizesText(typed) + " | type mode: " + typeMode + " | names: "
                    + string.Join("; ", names.Select(k => k.Key + " " + DictText(k.Value, s => "'" + s + "'"))));
            if (plan.Count == 0) return result;

            var byId = new Dictionary<long, DarRow>();
            foreach (DarRow r in plan) byId[r.Id] = r;

            var toBorrow = new List<ElementId>();
            var seen = new HashSet<long>();
            foreach (DarRow row in plan)
            {
                if (seen.Add(row.Id)) toBorrow.Add(RevitCompat.Id(row.Id));
                if (typeMode == "edit" && DarCore.IsFamilyKind(row.Kind))
                {
                    Element element = doc.GetElement(RevitCompat.Id(row.Id));
                    ElementId typeId = element == null ? null : element.GetTypeId();
                    if (typeId != null && typeId != ElementId.InvalidElementId && seen.Add(Eid(typeId))) toBorrow.Add(typeId);
                }
            }
            Dictionary<long, string> locked = Borrow(doc, toBorrow, log);

            var todo = new List<long>();
            foreach (DarRow row in plan)
            {
                string reason;
                locked.TryGetValue(row.Id, out reason);
                if (reason == null && typeMode == "edit")
                {
                    locked.TryGetValue(row.TypeId, out reason);
                    if (reason != null) reason = "type " + reason;
                }
                if (reason != null) result.Refused[row.Id] = reason;
                else todo.Add(row.Id);
            }

            Func<List<long>, Tuple<bool, string>> attempt = chunk =>
            {
                Swallower swallower;
                using (Transaction transaction = StartTransaction(doc, TransactionName + " (" + chunk.Count + ")", out swallower))
                {
                    var cache = new Dictionary<string, ElementId>();
                    try
                    {
                        List<Element> elements = chunk.Select(id => doc.GetElement(RevitCompat.Id(id))).Where(e => e != null).ToList();
                        List<Pair> pairs = DetachAccessories(elements, log);
                        var solves = new List<Solve>();
                        foreach (long id in chunk) solves.AddRange(WriteRow(doc, byId[id], shape, targets[id], names, typeMode, cache, log));
                        doc.Regenerate();
                        SettleDrivers(doc, solves, log);
                        Reattach(doc, pairs, log);
                    }
                    catch (Exception err)
                    {
                        try
                        {
                            if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                        }
                        catch (Exception)
                        {
                        }
                        log.Add("  write failed: " + err);
                        return Tuple.Create(false, err.Message);
                    }
                    TransactionStatus status;
                    try
                    {
                        status = transaction.Commit();
                    }
                    catch (Exception err)
                    {
                        try
                        {
                            if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                        }
                        catch (Exception)
                        {
                        }
                        return Tuple.Create(false, err.Message);
                    }
                    result.Warnings += swallower.Warnings;
                    if (swallower.Errors.Count > 0) log.Add("  Revit errors: " + string.Join(" | ", swallower.Errors));
                    if (status == TransactionStatus.Committed) return Tuple.Create(true, "");
                    return Tuple.Create(false, swallower.Errors.Count > 0 ? string.Join("; ", swallower.Errors) : "Revit rolled it back (" + status + ")");
                }
            };

            List<long> accepted;
            List<KeyValuePair<long, string>> refused;
            using (var group = new TransactionGroup(doc, TransactionName))
            {
                group.Start();
                try
                {
                    DarCore.RunBatches(todo, attempt, log, out accepted, out refused);
                }
                catch (Exception)
                {
                    try
                    {
                        if (group.HasStarted() && !group.HasEnded()) group.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    throw;
                }
                if (accepted.Count > 0) group.Assimilate();
                else group.RollBack();
            }
            foreach (KeyValuePair<long, string> entry in refused) result.Refused[entry.Key] = entry.Value;

            log.Section("read back");
            foreach (long id in accepted)
            {
                Element element = doc.GetElement(RevitCompat.Id(id));
                if (element == null)
                {
                    result.Refused[id] = "element gone after the resize";
                    continue;
                }
                DarRow fresh = Describe(doc, element, settings, log);
                if (DarCore.SizesMatch(shape, fresh.Current, targets[id]))
                {
                    result.Changed.Add(id);
                    log.Add(id + " now " + DarCore.FmtSize(shape, fresh.Current) + " - ok");
                }
                else
                {
                    string reason = "Revit took it but it reads back as " + DarCore.FmtSize(shape, fresh.Current);
                    result.Refused[id] = reason;
                    log.Add(id + " " + reason);
                }
            }
            log.Add("changed " + result.Changed.Count + " of " + plan.Count + ", refused " + result.Refused.Count + ", warnings deleted " + result.Warnings);
            return result;
        }
    }

    /// <summary>What a resize did: how many it was asked to change, which changed, which were refused and why.</summary>
    public sealed class DarResizeResult
    {
        public int Asked;
        public readonly List<long> Changed = new List<long>();
        public readonly Dictionary<long, string> Refused = new Dictionary<long, string>();
        public int Warnings;
        /// <summary>Set when the run stopped before writing (two dimensions on one parameter).</summary>
        public string Stopped;
    }
}
