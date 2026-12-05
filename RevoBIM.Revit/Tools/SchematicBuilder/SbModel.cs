using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Electrical;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.SchematicBuilder
{
    public sealed class SbFamilyRow
    {
        public string Category = "", Family = "", Type = "";
        public int Count;
        public long TypeId = -1;
    }

    public sealed class SbLevelInfo
    {
        public long Id;
        public string Name = "", Abbr = "", Label = "";
        public double Elev;
    }

    public sealed class SbPanelInfo
    {
        public long Id;
        public string Label = "", Family = "";
        public bool Scheduled;
    }

    /// <summary>What the windows need from the model, read once at open and again on Refresh.</summary>
    public sealed class SbSnapshot
    {
        public string Title = "";
        public List<SbLevelInfo> Levels = new List<SbLevelInfo>();
        public List<string> LineStyles = new List<string>();
        public List<string> TextTypes = new List<string>();
        public List<string> RoomParams = new List<string>();
        public List<SbFamilyRow> Families = new List<SbFamilyRow>();
        public List<SbFamilyRow> Details = new List<SbFamilyRow>();
        public List<string> ViewParams = new List<string>();
        public Dictionary<string, List<string>> ViewValues = new Dictionary<string, List<string>>();
        public List<SbPanelInfo> Panels = new List<SbPanelInfo>();
        public Dictionary<string, List<string>> CategoryParams = new Dictionary<string, List<string>>();
        public List<string> ViewNames = new List<string>();
        /// <summary>"family\ntype" of a detail item -> [its length instance parameters, its length type parameters].</summary>
        public Dictionary<string, List<string>[]> DetailLengths = new Dictionary<string, List<string>[]>();
        /// <summary>Parameter names found on placed detail items, plus everything bound to Detail Items.</summary>
        public List<string> DetailParams = new List<string>();
    }

    /// <summary>One model element on its way onto the schematic.</summary>
    public sealed class SbRecord
    {
        public Element Element;
        public long Id, LevelId = -1, SymbolId = -1;
        public string Family = "", Type = "", RoomKey, RoomLabel = "", Mark = "", TypeMark = "", LevelName = "", LevelAbbr = "";
        public List<string> Problems = new List<string>();
        public string[] Equipment;
        public bool NoLevel;
        public double W, H, MinX, MinY;
        /// <summary>Extra transfer tokens: the circuit feeding a board, the systems an item is drawn on.</summary>
        public Dictionary<string, string> Extra = new Dictionary<string, string>();
    }

    public sealed class SbMarriedRow
    {
        public long DetailId, ViewId, ModelId;
        public long? LinkId;
        public string Detail = "", View = "", LinkText = "", Model = "", Status = "";
    }

    /// <summary>Revit-bound helpers shared by the reads and the build. Port of sb_core.py.</summary>
    public static class SbCore
    {
        /// <summary>A BuiltInParameter by name, looked up at call time, so a name one release lacks costs a blank, not a build.</summary>
        public static BuiltInParameter? Bip(string name)
        {
            BuiltInParameter value;
            return Enum.TryParse(name, out value) ? value : (BuiltInParameter?)null;
        }

        public static double MmToFt(double mm) { return UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters); }
        public static double FtToMm(double ft) { return UnitUtils.ConvertFromInternalUnits(ft, UnitTypeId.Millimeters); }

        public static string ElName(Element element)
        {
            if (element == null) return "";
            try
            {
                return element.Name ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static string CategoryName(Element element)
        {
            try
            {
                return element.Category == null ? "" : element.Category.Name ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>Instance parameter by name, then the type's. GetParameters first: LookupParameter can hand back the wrong one when names collide.</summary>
        public static Parameter FindParam(Element element, string name, bool includeType = true)
        {
            if (element == null || string.IsNullOrEmpty(name)) return null;
            try
            {
                foreach (Parameter param in element.GetParameters(name)) return param;
            }
            catch (Exception)
            {
            }
            try
            {
                Parameter param = element.LookupParameter(name);
                if (param != null) return param;
            }
            catch (Exception)
            {
            }
            if (includeType)
            {
                try
                {
                    ElementId typeId = element.GetTypeId();
                    if (typeId != null && typeId.Value > 0) return FindParam(element.Document.GetElement(typeId), name, false);
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        /// <summary>The parameter as the text Revit shows; null when there is no parameter.</summary>
        public static string ParamText(Parameter param)
        {
            if (param == null) return null;
            try
            {
                if (param.StorageType == StorageType.String) return param.AsString() ?? "";
                if (param.StorageType == StorageType.ElementId)
                {
                    Element target = param.Element.Document.GetElement(param.AsElementId());
                    return target != null ? ElName(target) : "";
                }
                return param.AsValueString() ?? param.AsString() ?? "";
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string BuiltinText(Element element, string bipName)
        {
            BuiltInParameter? bip = Bip(bipName);
            if (element == null || bip == null) return null;
            try
            {
                return ParamText(element.get_Parameter(bip.Value));
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string TypeBuiltinText(Element element, string bipName)
        {
            try
            {
                return BuiltinText(element.Document.GetElement(element.GetTypeId()), bipName);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Write and read back: "ok", "read_only", "bad_type" or "failed".</summary>
        public static string SetParam(Parameter param, string value)
        {
            if (param == null) return "failed";
            try
            {
                if (param.IsReadOnly) return "read_only";
            }
            catch (Exception)
            {
            }
            string text = value ?? "";
            try
            {
                switch (param.StorageType)
                {
                    case StorageType.String:
                        param.Set(text);
                        return (param.AsString() ?? "") == text ? "ok" : "failed";
                    case StorageType.Integer:
                        param.Set((int)double.Parse(text, CultureInfo.InvariantCulture));
                        return "ok";
                    case StorageType.Double:
                        param.SetValueString(text);
                        return "ok";
                }
            }
            catch (Exception)
            {
                return "failed";
            }
            return "bad_type";
        }

        private sealed class WarningSwallower : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                try
                {
                    foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
                        if (failure.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(failure);
                }
                catch (Exception)
                {
                }
                return FailureProcessingResult.Continue;
            }
        }

        public static void QuietTransaction(Transaction transaction)
        {
            try
            {
                FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(new WarningSwallower());
                options.SetClearAfterRollback(true);
                transaction.SetFailureHandlingOptions(options);
            }
            catch (Exception)
            {
            }
        }

        public static string LastLine(Exception err)
        {
            string text = (err.Message ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return text.Length > 140 ? text.Substring(0, 140) : text;
        }
    }

    /// <summary>Everything read out of the model. Port of sb_model.py, plus the duct and pipe networks.</summary>
    public static class SbModel
    {
        private static readonly IComparer<string> Natural = SbLogic.NaturalComparer.Instance;

        // ------------------------------------------------------------------ levels, styles, text types

        public static List<SbLevelInfo> ReadLevels(Document doc)
        {
            var levels = new List<SbLevelInfo>();
            try
            {
                foreach (Level level in new FilteredElementCollector(doc).OfClass(typeof(Level)).WhereElementIsNotElementType().Cast<Level>())
                    levels.Add(new SbLevelInfo { Id = level.Id.Value, Name = SbCore.ElName(level), Elev = level.Elevation });
            }
            catch (Exception)
            {
            }
            return levels.OrderBy(l => l.Elev).ToList();
        }

        public static Dictionary<string, GraphicsStyle> ReadLineStyles(Document doc)
        {
            var styles = new Dictionary<string, GraphicsStyle>();
            try
            {
                Category lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
                foreach (Category sub in lines.SubCategories)
                {
                    GraphicsStyle style = sub.GetGraphicsStyle(GraphicsStyleType.Projection);
                    if (style != null) styles[sub.Name ?? ""] = style;
                }
            }
            catch (Exception)
            {
            }
            return styles;
        }

        public static Dictionary<string, TextNoteType> ReadTextTypes(Document doc)
        {
            var types = new Dictionary<string, TextNoteType>();
            try
            {
                foreach (TextNoteType type in new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>())
                    types[SbCore.ElName(type)] = type;
            }
            catch (Exception)
            {
            }
            return types;
        }

        public static double TextSizeMm(TextNoteType type)
        {
            try
            {
                return SbCore.FtToMm(type.get_Parameter(BuiltInParameter.TEXT_SIZE).AsDouble());
            }
            catch (Exception)
            {
                return 2.5;
            }
        }

        public static double TextWidthFactor(TextNoteType type)
        {
            try
            {
                double value = type.get_Parameter(BuiltInParameter.TEXT_WIDTH_SCALE).AsDouble();
                return value > 0 ? value : 1.0;
            }
            catch (Exception)
            {
                return 1.0;
            }
        }

        // ------------------------------------------------------------------ links and rooms

        public sealed class LinkInfo
        {
            public Document Doc;
            public string Title = "";
            public Transform Inverse;
        }

        public static List<LinkInfo> ReadLinks(Document doc)
        {
            var links = new List<LinkInfo>();
            try
            {
                foreach (RevitLinkInstance link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    Document linkDoc = link.GetLinkDocument();
                    if (linkDoc == null) continue;
                    Transform inverse = null;
                    try
                    {
                        inverse = link.GetTotalTransform().Inverse;
                    }
                    catch (Exception)
                    {
                    }
                    links.Add(new LinkInfo { Doc = linkDoc, Title = linkDoc.Title ?? "", Inverse = inverse });
                }
            }
            catch (Exception)
            {
            }
            return links;
        }

        public static List<string> ReadRoomParams(Document doc, List<LinkInfo> links)
        {
            var names = new HashSet<string> { "Name", "Number" };
            var sources = new List<Document> { doc };
            sources.AddRange(links.Select(l => l.Doc));
            foreach (Document source in sources)
            {
                try
                {
                    Element room = new FilteredElementCollector(source).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().FirstElement();
                    if (room == null) continue;
                    foreach (Parameter param in room.Parameters)
                        if (param.StorageType == StorageType.String && param.Definition != null) names.Add(param.Definition.Name);
                    break;
                }
                catch (Exception)
                {
                }
            }
            return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static Phase LastPhase(Document doc)
        {
            try
            {
                PhaseArray phases = doc.Phases;
                return phases.get_Item(phases.Size - 1);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string RoomLabel(Element room, string paramName)
        {
            if (room == null) return "";
            string text = string.IsNullOrEmpty(paramName) ? null : SbCore.ParamText(SbCore.FindParam(room, paramName, false));
            if (string.IsNullOrEmpty(text)) text = SbCore.BuiltinText(room, "ROOM_NAME");
            if (string.IsNullOrEmpty(text)) text = SbCore.BuiltinText(room, "ROOM_NUMBER");
            return (text ?? "").Trim();
        }

        /// <summary>The room at the point: the host model first, then every link.</summary>
        private static Element FindRoom(Document doc, List<LinkInfo> links, XYZ point, Phase phase, out string docTitle)
        {
            docTitle = "";
            if (point == null) return null;
            try
            {
                Room room = phase != null ? doc.GetRoomAtPoint(point, phase) : doc.GetRoomAtPoint(point);
                if (room != null)
                {
                    docTitle = doc.Title ?? "";
                    return room;
                }
            }
            catch (Exception)
            {
            }
            foreach (LinkInfo link in links)
            {
                try
                {
                    Room room = link.Doc.GetRoomAtPoint(link.Inverse != null ? link.Inverse.OfPoint(point) : point);
                    if (room != null)
                    {
                        docTitle = link.Title;
                        return room;
                    }
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        // ------------------------------------------------------------------ families in the project

        private static Dictionary<long, SbFamilyRow> SymbolRows(Document doc, BuiltInCategory? category, bool modelOnly)
        {
            var rows = new Dictionary<long, SbFamilyRow>();
            try
            {
                var collector = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).WhereElementIsNotElementType();
                if (category.HasValue) collector = collector.OfCategory(category.Value);
                foreach (FamilyInstance inst in collector.Cast<FamilyInstance>())
                {
                    try
                    {
                        FamilySymbol symbol = inst.Symbol;
                        if (symbol == null) continue;
                        if (modelOnly && (inst.ViewSpecific || inst.Category == null)) continue;
                        SbFamilyRow row;
                        if (!rows.TryGetValue(symbol.Id.Value, out row))
                        {
                            row = new SbFamilyRow { Category = SbCore.CategoryName(inst), Family = symbol.FamilyName ?? "", Type = SbCore.ElName(symbol), TypeId = symbol.Id.Value };
                            rows[symbol.Id.Value] = row;
                        }
                        row.Count++;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return rows;
        }

        /// <summary>Every loadable family type with placed model instances, plus an '(all types)' row per family (Type "*").</summary>
        public static List<SbFamilyRow> ReadModelFamilies(Document doc)
        {
            var list = new List<SbFamilyRow>();
            var byFamily = new Dictionary<string, SbFamilyRow>();
            foreach (SbFamilyRow row in SymbolRows(doc, null, true).Values)
            {
                list.Add(row);
                string key = row.Category + "\n" + row.Family;
                SbFamilyRow all;
                if (!byFamily.TryGetValue(key, out all))
                    byFamily[key] = all = new SbFamilyRow { Category = row.Category, Family = row.Family, Type = "*" };
                all.Count += row.Count;
            }
            list.AddRange(byFamily.Values);
            return list.OrderBy(r => r.Category, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Family, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Type == "*" ? 0 : 1).ThenBy(r => r.Type, Natural).ToList();
        }

        /// <summary>Every Detail Item family type loaded, with how many are placed.</summary>
        public static List<SbFamilyRow> ReadDetailItems(Document doc)
        {
            Dictionary<long, SbFamilyRow> used = SymbolRows(doc, BuiltInCategory.OST_DetailComponents, false);
            var list = new List<SbFamilyRow>();
            try
            {
                foreach (FamilySymbol symbol in DetailSymbols(doc))
                {
                    SbFamilyRow row;
                    list.Add(new SbFamilyRow
                    {
                        Category = SbCore.CategoryName(symbol).Length > 0 ? SbCore.CategoryName(symbol) : "Detail Items",
                        Family = symbol.FamilyName ?? "", Type = SbCore.ElName(symbol), TypeId = symbol.Id.Value,
                        Count = used.TryGetValue(symbol.Id.Value, out row) ? row.Count : 0,
                    });
                }
            }
            catch (Exception)
            {
            }
            return list.OrderBy(r => r.Family, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Type, Natural).ToList();
        }

        private static IEnumerable<FamilySymbol> DetailSymbols(Document doc)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).OfCategory(BuiltInCategory.OST_DetailComponents).Cast<FamilySymbol>();
        }

        private static IEnumerable<FamilyInstance> DetailInstances(Document doc)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).OfCategory(BuiltInCategory.OST_DetailComponents)
                .WhereElementIsNotElementType().Cast<FamilyInstance>();
        }

        private static IEnumerable<FamilyInstance> ModelInstances(Document doc)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).WhereElementIsNotElementType().Cast<FamilyInstance>();
        }

        /// <summary>Placed model instances of a family (type "*" = every type).</summary>
        public static List<FamilyInstance> CollectInstances(Document doc, string family, string type)
        {
            var found = new List<FamilyInstance>();
            try
            {
                foreach (FamilyInstance inst in ModelInstances(doc))
                {
                    try
                    {
                        if (inst.ViewSpecific) continue;
                        FamilySymbol symbol = inst.Symbol;
                        if (symbol == null || (symbol.FamilyName ?? "") != family) continue;
                        if (type != "*" && SbCore.ElName(symbol) != type) continue;
                        found.Add(inst);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return found;
        }

        // ------------------------------------------------------------------ parameter names for the dropdowns

        public static HashSet<string> ParamNamesOf(Element element, bool lengthsOnly = false)
        {
            var names = new HashSet<string>();
            if (element == null) return names;
            try
            {
                foreach (Parameter param in element.Parameters)
                {
                    try
                    {
                        if (param.Definition == null || param.StorageType == StorageType.None) continue;
                        if (lengthsOnly && param.StorageType != StorageType.Double) continue;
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
            return names;
        }

        /// <summary>Calls visit(definition name, category) for every project or shared parameter binding.</summary>
        private static void EachBinding(Document doc, Action<string, Category> visit)
        {
            try
            {
                DefinitionBindingMapIterator it = doc.ParameterBindings.ForwardIterator();
                it.Reset();
                while (it.MoveNext())
                {
                    try
                    {
                        var binding = it.Current as ElementBinding;
                        if (binding == null || it.Key == null) continue;
                        foreach (Category category in binding.Categories) visit(it.Key.Name ?? "", category);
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

        public static HashSet<string> BindingParamNames(Document doc, ICollection<long> categoryIds)
        {
            var names = new HashSet<string>();
            if (categoryIds.Count == 0) return names;
            EachBinding(doc, (name, category) =>
            {
                if (categoryIds.Contains(category.Id.Value)) names.Add(name);
            });
            return names;
        }

        private static List<string> Sorted(IEnumerable<string> names)
        {
            return names.Where(n => !string.IsNullOrEmpty(n)).Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>{category: its parameters} from the bindings plus one sampled instance of each placed category.</summary>
        public static Dictionary<string, List<string>> ParamsByCategory(Document doc)
        {
            var catNames = new Dictionary<long, string>();
            var names = new Dictionary<long, HashSet<string>>();
            EachBinding(doc, (name, category) =>
            {
                long key = category.Id.Value;
                catNames[key] = category.Name ?? "";
                HashSet<string> set;
                if (!names.TryGetValue(key, out set)) names[key] = set = new HashSet<string>();
                set.Add(name);
            });
            try
            {
                var seen = new HashSet<long>();
                foreach (FamilyInstance inst in ModelInstances(doc))
                {
                    try
                    {
                        if (inst.Category == null || !seen.Add(inst.Category.Id.Value)) continue;
                        long key = inst.Category.Id.Value;
                        catNames[key] = SbCore.CategoryName(inst);
                        HashSet<string> set;
                        if (!names.TryGetValue(key, out set)) names[key] = set = new HashSet<string>();
                        set.UnionWith(ParamNamesOf(inst));
                        set.UnionWith(ParamNamesOf(doc.GetElement(inst.GetTypeId())));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            var merged = new Dictionary<string, HashSet<string>>();
            foreach (KeyValuePair<long, HashSet<string>> entry in names)
            {
                string name = catNames.ContainsKey(entry.Key) && catNames[entry.Key].Length > 0 ? catNames[entry.Key] : "Category " + entry.Key;
                HashSet<string> set;
                if (!merged.TryGetValue(name, out set)) merged[name] = set = new HashSet<string>();
                set.UnionWith(entry.Value);
            }
            return merged.ToDictionary(e => e.Key, e => Sorted(e.Value));
        }

        private static FamilySymbol DetailSymbol(Document doc, string family, string type)
        {
            try
            {
                foreach (FamilySymbol symbol in DetailSymbols(doc))
                    if ((symbol.FamilyName ?? "") == family && SbCore.ElName(symbol) == type) return symbol;
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static FamilyInstance FirstDetailInstance(Document doc, FamilySymbol symbol)
        {
            try
            {
                foreach (FamilyInstance inst in DetailInstances(doc))
                    if (inst.GetTypeId().Value == symbol.Id.Value) return inst;
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>The length parameters of a detail item type, for stretching it: instance names, then type names.</summary>
        public static void DimensionParams(Document doc, string family, string type, out List<string> instanceNames, out List<string> typeNames)
        {
            var inst = new HashSet<string>();
            var typ = new HashSet<string>();
            FamilySymbol symbol = DetailSymbol(doc, family, type);
            if (symbol != null)
            {
                typ = ParamNamesOf(symbol, true);
                inst = ParamNamesOf(FirstDetailInstance(doc, symbol), true);
            }
            instanceNames = Sorted(inst);
            typeNames = Sorted(typ);
        }

        /// <summary>Parameter names across the families paired on equipment rows, plus everything bound to their categories.</summary>
        public static List<string> FamilyParamNames(Document doc, List<KeyValuePair<string, string>> pairs)
        {
            var names = new HashSet<string>();
            var wanted = new HashSet<string>(pairs.Select(p => p.Key + "\n" + p.Value));
            var done = new HashSet<string>();
            var categories = new HashSet<long>();
            if (wanted.Count == 0) return new List<string>();
            try
            {
                foreach (FamilyInstance inst in ModelInstances(doc))
                {
                    try
                    {
                        if (inst.ViewSpecific || inst.Symbol == null) continue;
                        string family = inst.Symbol.FamilyName ?? "";
                        foreach (string key in new[] { family + "\n" + SbCore.ElName(inst.Symbol), family + "\n*" })
                        {
                            if (!wanted.Contains(key) || !done.Add(key)) continue;
                            names.UnionWith(ParamNamesOf(inst));
                            names.UnionWith(ParamNamesOf(doc.GetElement(inst.GetTypeId())));
                            if (inst.Category != null) categories.Add(inst.Category.Id.Value);
                        }
                    }
                    catch (Exception)
                    {
                    }
                    if (done.Count == wanted.Count) break;
                }
            }
            catch (Exception)
            {
            }
            names.UnionWith(BindingParamNames(doc, categories));
            return Sorted(names);
        }

        /// <summary>Instance parameter names of a detail item type (off a placed instance, where there is one) plus the bound ones.</summary>
        public static List<string> DetailParamNames(Document doc, string family, string type, out bool sampled)
        {
            var names = new HashSet<string>();
            sampled = false;
            FamilySymbol symbol = DetailSymbol(doc, family, type);
            if (symbol != null)
            {
                FamilyInstance inst = FirstDetailInstance(doc, symbol);
                if (inst != null)
                {
                    names.UnionWith(ParamNamesOf(inst));
                    sampled = true;
                }
            }
            names.UnionWith(BindingParamNames(doc, new[] { new ElementId(BuiltInCategory.OST_DetailComponents).Value }));
            return Sorted(names);
        }

        // ------------------------------------------------------------------ per-instance data

        private static readonly string[] LevelBips =
        {
            "FAMILY_LEVEL_PARAM", "INSTANCE_REFERENCE_LEVEL_PARAM", "INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM", "SCHEDULE_LEVEL_PARAM", "FAMILY_BASE_LEVEL_PARAM",
        };

        public static XYZ InstancePoint(Element inst)
        {
            try
            {
                var lp = inst.Location as LocationPoint;
                if (lp != null) return lp.Point;
                var lc = inst.Location as LocationCurve;
                if (lc != null) return lc.Curve.Evaluate(0.5, true);
            }
            catch (Exception)
            {
            }
            try
            {
                BoundingBoxXYZ box = inst.get_BoundingBox(null);
                if (box != null) return (box.Min + box.Max) / 2.0;
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>LevelId, then the level parameters, then the nearest level at or below the element.</summary>
        private static long LevelOf(Element inst, List<SbLevelInfo> levels, XYZ point)
        {
            var ids = new HashSet<long>(levels.Select(l => l.Id));
            try
            {
                long value = inst.LevelId.Value;
                if (ids.Contains(value)) return value;
            }
            catch (Exception)
            {
            }
            foreach (string name in LevelBips)
            {
                try
                {
                    BuiltInParameter? bip = SbCore.Bip(name);
                    Parameter param = bip == null ? null : inst.get_Parameter(bip.Value);
                    if (param != null && param.StorageType == StorageType.ElementId && ids.Contains(param.AsElementId().Value))
                        return param.AsElementId().Value;
                }
                catch (Exception)
                {
                }
            }
            if (point != null && levels.Count > 0)
            {
                long best = levels[0].Id;
                foreach (SbLevelInfo level in levels) if (level.Elev <= point.Z + 0.01) best = level.Id;
                return best;
            }
            return -1;
        }

        /// <summary>
        /// Reads one element for the schematic. Every field is read on its own, so an awkward element loses a room name
        /// or a mark rather than dropping out, and whatever would not read is named in Problems.
        /// </summary>
        public static SbRecord InstanceRecord(Document doc, Element inst, List<SbLevelInfo> levels, List<LinkInfo> links, Phase phase,
            string roomParam, string roomSource, string elementRoomParam)
        {
            var rec = new SbRecord { Element = inst };
            Action<string, Action> read = (label, work) =>
            {
                try
                {
                    work();
                }
                catch (Exception err)
                {
                    rec.Problems.Add(label + " (" + SbCore.LastLine(err) + ")");
                }
            };
            var fi = inst as FamilyInstance;
            read("element id", () => rec.Id = inst.Id.Value);
            read("family name", () => rec.Family = fi != null && fi.Symbol != null ? fi.Symbol.FamilyName ?? "" : "");
            read("type name", () => rec.Type = fi != null && fi.Symbol != null ? SbCore.ElName(fi.Symbol) : SbCore.ElName(doc.GetElement(inst.GetTypeId())));

            XYZ point = null;
            read("location", () => point = InstancePoint(inst));
            if (point == null && rec.Problems.Count == 0) rec.Problems.Add("no location point or bounding box");
            read("level", () => rec.LevelId = LevelOf(inst, levels, point));

            if (roomSource == "element")
            {
                // the room name is read straight off the element, not from a room
                read("room parameter '" + elementRoomParam + "'", () => rec.RoomLabel = (SbCore.ParamText(SbCore.FindParam(inst, elementRoomParam, true)) ?? "").Trim());
                rec.RoomKey = SbLogic.RoomKeyOf(rec.RoomLabel);
            }
            else
            {
                Element room = null;
                string roomDoc = "";
                read("room lookup", () => room = FindRoom(doc, links, point, phase, out roomDoc));
                if (room == null && fi != null)
                {
                    try
                    {
                        room = fi.Room;
                        roomDoc = doc.Title ?? "";
                    }
                    catch (Exception)
                    {
                        room = null;
                    }
                }
                if (room != null)
                {
                    read("room id", () => rec.RoomKey = roomDoc + ":" + room.Id.Value.ToString(CultureInfo.InvariantCulture));
                    read("room name", () => rec.RoomLabel = RoomLabel(room, roomParam));
                }
            }
            read("Mark", () => rec.Mark = SbCore.BuiltinText(inst, "ALL_MODEL_MARK") ?? "");
            read("Type Mark", () => rec.TypeMark = SbCore.TypeBuiltinText(inst, "ALL_MODEL_TYPE_MARK") ?? "");
            return rec;
        }

        // ------------------------------------------------------------------ electrical

        /// <summary>Ids of every piece of electrical equipment that has a panel schedule.</summary>
        public static HashSet<long> PanelIds(Document doc)
        {
            var ids = new HashSet<long>();
            try
            {
                foreach (PanelScheduleView view in new FilteredElementCollector(doc).OfClass(typeof(PanelScheduleView)).Cast<PanelScheduleView>())
                {
                    try
                    {
                        if (view.IsPanelScheduleTemplate()) continue;
                        long id = view.GetPanel().Value;
                        if (id > 0) ids.Add(id);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return ids;
        }

        /// <summary>What a board is called: Panel Name, else Mark, else the type name.</summary>
        public static string PanelLabel(Element element)
        {
            foreach (string name in new[] { "RBS_ELEC_PANEL_NAME", "ALL_MODEL_MARK" })
            {
                string text = (SbCore.BuiltinText(element, name) ?? "").Trim();
                if (text.Length > 0) return text;
            }
            var fi = element as FamilyInstance;
            return fi != null && fi.Symbol != null ? SbCore.ElName(fi.Symbol) : SbCore.ElName(element);
        }

        public static List<SbPanelInfo> ReadPanels(Document doc)
        {
            HashSet<long> scheduled = PanelIds(doc);
            var list = new List<SbPanelInfo>();
            try
            {
                foreach (FamilyInstance inst in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance))
                             .OfCategory(BuiltInCategory.OST_ElectricalEquipment).WhereElementIsNotElementType().Cast<FamilyInstance>())
                {
                    try
                    {
                        if (inst.ViewSpecific) continue;
                        list.Add(new SbPanelInfo
                        {
                            Id = inst.Id.Value, Label = PanelLabel(inst), Family = inst.Symbol == null ? "" : inst.Symbol.FamilyName ?? "",
                            Scheduled = scheduled.Contains(inst.Id.Value),
                        });
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return list.OrderBy(p => p.Label, Natural).ToList();
        }

        public sealed class CircuitNotes
        {
            public int Circuits, WithBase, BasePlaced, Edges;
        }

        private static readonly Dictionary<string, string> CircuitTokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "number", "RBS_ELEC_CIRCUIT_NUMBER" }, { "name", "RBS_ELEC_CIRCUIT_NAME" }, { "rating", "RBS_ELEC_CIRCUIT_RATING_PARAM" },
            { "poles", "RBS_ELEC_NUMBER_OF_POLES" }, { "wire", "RBS_ELEC_CIRCUIT_WIRE_SIZE_PARAM" }, { "wire_type", "RBS_ELEC_CIRCUIT_WIRE_TYPE_PARAM" },
            { "load", "RBS_ELEC_APPARENT_LOAD" }, { "current", "RBS_ELEC_APPARENT_CURRENT_PARAM" }, { "length", "RBS_ELEC_CIRCUIT_LENGTH_PARAM" },
            { "vd", "RBS_ELEC_VOLTAGE_DROP_PARAM" },
        };

        /// <summary>One value off a circuit: a known token, or any parameter of the circuit by its name.</summary>
        public static string CircuitValue(ElectricalSystem system, string token, string from, string to)
        {
            if (string.Equals(token, "from", StringComparison.OrdinalIgnoreCase)) return from;
            if (string.Equals(token, "to", StringComparison.OrdinalIgnoreCase)) return to;
            string bipName;
            string text = CircuitTokens.TryGetValue(token, out bipName) ? SbCore.BuiltinText(system, bipName) : SbCore.ParamText(SbCore.FindParam(system, token, false));
            if (string.IsNullOrEmpty(text) && string.Equals(token, "number", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    text = system.CircuitNumber;
                }
                catch (Exception)
                {
                }
            }
            return text ?? "";
        }

        /// <summary>
        /// (supplying board, fed board, circuit) for every circuit that feeds one placed piece of equipment from another.
        /// The circuits are read straight out of the document: BaseEquipment is the supplier, Elements the loads.
        /// </summary>
        public static List<SbEdge> CircuitEdges(Document doc, List<SbRecord> records, string labelTemplate, CircuitNotes notes)
        {
            var placed = new Dictionary<long, SbRecord>();
            foreach (SbRecord rec in records) placed[rec.Id] = rec;
            var edges = new List<SbEdge>();
            var seen = new HashSet<string>();
            List<ElectricalSystem> systems;
            try
            {
                systems = new FilteredElementCollector(doc).OfClass(typeof(ElectricalSystem)).WhereElementIsNotElementType().Cast<ElectricalSystem>().ToList();
            }
            catch (Exception)
            {
                systems = new List<ElectricalSystem>();
            }
            foreach (ElectricalSystem system in systems)
            {
                notes.Circuits++;
                FamilyInstance supplier = null;
                try
                {
                    supplier = system.BaseEquipment;
                }
                catch (Exception)
                {
                }
                if (supplier == null) continue;
                notes.WithBase++;
                long baseId = supplier.Id.Value;
                if (placed.ContainsKey(baseId)) notes.BasePlaced++;
                else continue;
                string number = CircuitValue(system, "number", "", "");
                try
                {
                    foreach (Element load in system.Elements)
                    {
                        if (load == null) continue;
                        long loadId = load.Id.Value;
                        if (!placed.ContainsKey(loadId) || loadId == baseId || !seen.Add(baseId + ">" + loadId + ">" + number)) continue;
                        string from = PanelLabel(supplier), to = PanelLabel(load);
                        var edge = new SbEdge { Src = baseId, Dst = loadId, Label = number, CircuitId = system.Id.Value };
                        edge.Text = SbLogic.FormatLabel(labelTemplate, token => CircuitValue(system, token, from, to));
                        edges.Add(edge);
                        // the circuit feeding a board, for the parameter transfer
                        Dictionary<string, string> extra = placed[loadId].Extra;
                        if (!extra.ContainsKey("{circuit}"))
                        {
                            extra["{supply_from}"] = from;
                            extra["{circuit}"] = number;
                            extra["{rating}"] = CircuitValue(system, "rating", from, to);
                            extra["{wire}"] = CircuitValue(system, "wire", from, to);
                            extra["{load}"] = CircuitValue(system, "load", from, to);
                        }
                    }
                }
                catch (Exception)
                {
                }
            }
            notes.Edges = edges.Count;
            return edges;
        }

        // ------------------------------------------------------------------ duct and pipe networks

        public sealed class NetNotes
        {
            public int Connected, Unconnected, Networks, OneEnded, Filtered;
            public bool Capped;
        }

        private static ConnectorManager ManagerOf(Element element)
        {
            try
            {
                var fi = element as FamilyInstance;
                if (fi != null) return fi.MEPModel == null ? null : fi.MEPModel.ConnectorManager;
                var curve = element as MEPCurve;
                if (curve != null) return curve.ConnectorManager;
                var part = element as FabricationPart;
                if (part != null) return part.ConnectorManager;
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static bool OfDomain(Connector connector, Domain domain)
        {
            try
            {
                return connector.Domain == domain;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static MEPSystem SystemOf(Element element, Connector connector)
        {
            try
            {
                if (connector != null && connector.MEPSystem != null) return connector.MEPSystem;
            }
            catch (Exception)
            {
            }
            try
            {
                var curve = element as MEPCurve;
                if (curve != null) return curve.MEPSystem;
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>name, type, classification and abbreviation of a system: what the tab's keywords are matched against.</summary>
        private static string[] SystemFacts(Document doc, MEPSystem system)
        {
            if (system == null) return new[] { "", "", "", "" };
            string name = SbCore.ElName(system), type = "", klass = "", abbr = "";
            try
            {
                Element systemType = doc.GetElement(system.GetTypeId());
                type = SbCore.ElName(systemType);
                abbr = SbCore.BuiltinText(systemType, "RBS_SYSTEM_ABBREVIATION_PARAM") ?? "";
            }
            catch (Exception)
            {
            }
            try
            {
                klass = SbCore.BuiltinText(system, "RBS_SYSTEM_CLASSIFICATION_PARAM") ?? "";
            }
            catch (Exception)
            {
            }
            return new[] { name, type, klass, abbr };
        }

        /// <summary>
        /// The duct or pipe networks that join the placed items. From each connector of each placed item the network is
        /// walked through ducts, pipes, fittings and anything else that is not on the drawing; the walk stops at the
        /// next placed item. Everything one walk reaches is one network: two or more placed items on it make a riser.
        /// </summary>
        public static List<SbNet> ReadNets(Document doc, List<SbRecord> records, bool ducts, string keywords, string labelTemplate, NetNotes notes)
        {
            Domain domain = ducts ? Domain.DomainHvac : Domain.DomainPiping;
            var placed = new Dictionary<long, SbRecord>();
            foreach (SbRecord rec in records) placed[rec.Id] = rec;
            var claimed = new HashSet<string>();      // "element:connector" already on a network
            var nets = new List<SbNet>();
            const int cap = 400000;
            int walkedTotal = 0;
            foreach (SbRecord rec in records)
            {
                ConnectorManager manager = ManagerOf(rec.Element);
                if (manager == null) continue;
                bool any = false;
                foreach (Connector start in manager.Connectors)
                {
                    if (!OfDomain(start, domain)) continue;
                    if (!claimed.Add(rec.Id + ":" + start.Id)) { any = true; continue; }
                    bool connected = false;
                    try
                    {
                        connected = start.IsConnected;
                    }
                    catch (Exception)
                    {
                    }
                    if (!connected) continue;
                    any = true;
                    var members = new List<long> { rec.Id };
                    var visited = new HashSet<long>();
                    var queue = new Queue<Element>();
                    MEPSystem system = SystemOf(rec.Element, start);
                    Action<Connector, long> expand = (connector, selfId) =>
                    {
                        ConnectorSet refs;
                        try
                        {
                            refs = connector.AllRefs;
                        }
                        catch (Exception)
                        {
                            return;
                        }
                        foreach (Connector other in refs)
                        {
                            try
                            {
                                Element owner = other.Owner;
                                if (owner == null || owner is MEPSystem || owner is InsulationLiningBase) continue;
                                if (other.ConnectorType == ConnectorType.Logical) continue;
                                long ownerId = owner.Id.Value;
                                if (ownerId == selfId) continue;
                                if (placed.ContainsKey(ownerId))
                                {
                                    claimed.Add(ownerId + ":" + other.Id);
                                    if (!members.Contains(ownerId)) members.Add(ownerId);
                                }
                                else if (visited.Add(ownerId)) queue.Enqueue(owner);
                            }
                            catch (Exception)
                            {
                            }
                        }
                    };
                    expand(start, rec.Id);
                    int walked = 0;
                    while (queue.Count > 0 && walkedTotal < cap)
                    {
                        Element element = queue.Dequeue();
                        walked++;
                        walkedTotal++;
                        if (system == null) system = SystemOf(element, null);
                        ConnectorManager through = ManagerOf(element);
                        if (through == null) continue;
                        foreach (Connector connector in through.Connectors)
                            if (OfDomain(connector, domain)) expand(connector, element.Id.Value);
                    }
                    if (walkedTotal >= cap) notes.Capped = true;
                    string[] facts = SystemFacts(doc, system);
                    if (!SbLogic.SystemMatches(keywords, string.Join(" ", facts)))
                    {
                        notes.Filtered++;
                        continue;
                    }
                    if (members.Count < 2)
                    {
                        notes.OneEnded++;
                        continue;
                    }
                    var net = new SbNet { Members = members, System = facts[0], Walked = walked };
                    int count = members.Count;
                    net.Label = SbLogic.FormatLabel(labelTemplate, token =>
                    {
                        switch (token.ToLowerInvariant())
                        {
                            case "system": return facts[0];
                            case "type": return facts[1];
                            case "class": return facts[2];
                            case "abbr": return facts[3];
                            case "count": return count.ToString(CultureInfo.InvariantCulture);
                            default: return system == null ? "" : SbCore.ParamText(SbCore.FindParam(system, token, true)) ?? "";
                        }
                    });
                    nets.Add(net);
                }
                if (any) notes.Connected++;
                else notes.Unconnected++;
            }
            nets = nets.OrderBy(n => n.Label, Natural).ThenBy(n => n.System, Natural).ToList();
            notes.Networks = nets.Count;
            // the systems each item is drawn on, for the parameter transfer
            foreach (SbNet net in nets)
            {
                string name = net.System.Length > 0 ? net.System : net.Label;
                if (name.Length == 0) continue;
                foreach (long id in net.Members)
                {
                    Dictionary<string, string> extra = placed[id].Extra;
                    string have;
                    extra.TryGetValue("{systems}", out have);
                    if (string.IsNullOrEmpty(have)) extra["{systems}"] = name;
                    else if (!have.Split(new[] { ", " }, StringSplitOptions.None).Contains(name)) extra["{systems}"] = have + ", " + name;
                }
            }
            return nets;
        }

        // ------------------------------------------------------------------ married detail items

        /// <summary>'Category - Family : Type' for a model element.</summary>
        public static string DescribeElement(Element element)
        {
            if (element == null) return "";
            string family = "", type;
            var fi = element as FamilyInstance;
            if (fi != null && fi.Symbol != null)
            {
                family = fi.Symbol.FamilyName ?? "";
                type = SbCore.ElName(fi.Symbol);
            }
            else
            {
                try
                {
                    type = SbCore.ElName(element.Document.GetElement(element.GetTypeId()));
                }
                catch (Exception)
                {
                    type = SbCore.ElName(element);
                }
            }
            string category = SbCore.CategoryName(element);
            if (family.Length > 0 && type.Length > 0) return category + " - " + family + " : " + type;
            return string.Join(" - ", new[] { category, family, type }.Where(p => p.Length > 0));
        }

        /// <summary>Every detail item whose link parameter holds a value, sorted by view then detail item.</summary>
        public static List<SbMarriedRow> ReadMarried(Document doc, string linkParam)
        {
            var rows = new List<SbMarriedRow>();
            if (string.IsNullOrEmpty(linkParam)) return rows;
            var viewNames = new Dictionary<long, string>();
            try
            {
                foreach (FamilyInstance inst in DetailInstances(doc))
                {
                    try
                    {
                        Parameter param = SbCore.FindParam(inst, linkParam, false);
                        if (param == null) continue;
                        string text = (SbCore.ParamText(param) ?? "").Trim();
                        if (text.Length == 0) continue;
                        long? linkId = SbLogic.LinkIdOf(text);
                        long viewId = inst.OwnerViewId.Value;
                        if (!viewNames.ContainsKey(viewId)) viewNames[viewId] = SbCore.ElName(doc.GetElement(inst.OwnerViewId));
                        Element model = linkId.HasValue ? doc.GetElement(RevitCompat.Id(linkId.Value)) : null;
                        rows.Add(new SbMarriedRow
                        {
                            DetailId = inst.Id.Value,
                            Detail = (inst.Symbol == null ? "" : inst.Symbol.FamilyName ?? "") + " : " + SbCore.ElName(inst.Symbol),
                            ViewId = viewId, View = viewNames[viewId], LinkId = linkId, LinkText = text,
                            ModelId = model != null ? model.Id.Value : 0, Model = DescribeElement(model),
                            Status = !linkId.HasValue ? "not an element id" : model == null ? "element " + linkId.Value + " no longer exists" : "ok",
                        });
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return rows.OrderBy(r => r.View, Natural).ThenBy(r => r.Detail, Natural).ThenBy(r => r.DetailId).ToList();
        }

        /// <summary>
        /// (names to read from, names to write to) for the married pairs: one element per distinct type is sampled, and
        /// everything bound to each category is added on top.
        /// </summary>
        public static void MarriedParamNames(Document doc, List<SbMarriedRow> rows, out List<string> fromNames, out List<string> toNames)
        {
            var from = new HashSet<string>();
            var to = new HashSet<string>();
            var modelCats = new HashSet<long>();
            var detailCats = new HashSet<long>();
            var modelTypes = new HashSet<long>();
            var detailTypes = new HashSet<long>();
            int sampled = 0;
            foreach (SbMarriedRow row in rows)
            {
                if (row.Status != "ok") continue;
                try
                {
                    Element model = doc.GetElement(RevitCompat.Id(row.ModelId)), detail = doc.GetElement(RevitCompat.Id(row.DetailId));
                    if (model == null || detail == null) continue;
                    if (model.Category != null) modelCats.Add(model.Category.Id.Value);
                    if (detail.Category != null) detailCats.Add(detail.Category.Id.Value);
                    bool fresh = false;
                    if (modelTypes.Add(model.GetTypeId().Value))
                    {
                        from.UnionWith(ParamNamesOf(model));
                        from.UnionWith(ParamNamesOf(doc.GetElement(model.GetTypeId())));
                        fresh = true;
                    }
                    if (detailTypes.Add(detail.GetTypeId().Value))
                    {
                        to.UnionWith(ParamNamesOf(detail));
                        fresh = true;
                    }
                    if (fresh && ++sampled >= 60) break;
                }
                catch (Exception)
                {
                }
            }
            from.UnionWith(BindingParamNames(doc, modelCats));
            to.UnionWith(BindingParamNames(doc, detailCats));
            fromNames = Sorted(from);
            toNames = Sorted(to);
        }

        // ------------------------------------------------------------------ views

        public static ElementId DraftingViewTypeId(Document doc)
        {
            try
            {
                foreach (ViewFamilyType type in new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>())
                    if (type.ViewFamily == ViewFamily.Drafting) return type.Id;
            }
            catch (Exception)
            {
            }
            return null;
        }

        public static List<string> ReadViewNames(Document doc)
        {
            var names = new List<string>();
            try
            {
                foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()) names.Add(SbCore.ElName(view));
            }
            catch (Exception)
            {
            }
            return names;
        }

        /// <summary>Project parameters bound to Views, with the text values already in use.</summary>
        public static void ReadViewParams(Document doc, SbSnapshot snapshot)
        {
            long viewsCat = new ElementId(BuiltInCategory.OST_Views).Value;
            var names = new HashSet<string>();
            EachBinding(doc, (name, category) =>
            {
                if (category.Id.Value == viewsCat) names.Add(name);
            });
            var values = names.ToDictionary(n => n, n => new HashSet<string>());
            if (names.Count > 0)
            {
                try
                {
                    foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                    {
                        if (view.IsTemplate) continue;
                        foreach (string name in names)
                        {
                            try
                            {
                                Parameter param = view.LookupParameter(name);
                                if (param == null || param.StorageType != StorageType.String) continue;
                                string text = (param.AsString() ?? "").Trim();
                                if (text.Length > 0) values[name].Add(text);
                            }
                            catch (Exception)
                            {
                            }
                        }
                    }
                }
                catch (Exception)
                {
                }
            }
            snapshot.ViewParams = Sorted(names);
            snapshot.ViewValues = values.ToDictionary(e => e.Key, e => Sorted(e.Value));
        }

        /// <summary>
        /// What the Equipment and Templates windows offer for detail items, read in one pass so those windows never
        /// need the API: each type's length parameters (to stretch it by) and the names a template can write to.
        /// </summary>
        public static void ReadDetailParams(Document doc, SbSnapshot snapshot)
        {
            var firstByType = new Dictionary<long, FamilyInstance>();
            try
            {
                foreach (FamilyInstance inst in DetailInstances(doc))
                {
                    long typeId = inst.GetTypeId().Value;
                    if (!firstByType.ContainsKey(typeId)) firstByType[typeId] = inst;
                }
            }
            catch (Exception)
            {
            }
            var all = new HashSet<string>();
            try
            {
                foreach (FamilySymbol symbol in DetailSymbols(doc))
                {
                    try
                    {
                        FamilyInstance inst;
                        firstByType.TryGetValue(symbol.Id.Value, out inst);
                        snapshot.DetailLengths[(symbol.FamilyName ?? "") + "\n" + SbCore.ElName(symbol)] =
                            new[] { Sorted(ParamNamesOf(inst, true)), Sorted(ParamNamesOf(symbol, true)) };
                        if (inst != null) all.UnionWith(ParamNamesOf(inst));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            all.UnionWith(BindingParamNames(doc, new[] { new ElementId(BuiltInCategory.OST_DetailComponents).Value }));
            snapshot.DetailParams = Sorted(all);
        }

        public static SbSnapshot ReadProject(Document doc)
        {
            List<LinkInfo> links = ReadLinks(doc);
            var snapshot = new SbSnapshot
            {
                Title = doc.Title ?? "",
                Levels = ReadLevels(doc),
                LineStyles = Sorted(ReadLineStyles(doc).Keys),
                TextTypes = Sorted(ReadTextTypes(doc).Keys),
                RoomParams = ReadRoomParams(doc, links),
                Families = ReadModelFamilies(doc),
                Details = ReadDetailItems(doc),
                Panels = ReadPanels(doc),
                CategoryParams = ParamsByCategory(doc),
            };
            ReadViewParams(doc, snapshot);
            ReadDetailParams(doc, snapshot);
            snapshot.ViewNames = ReadViewNames(doc);
            return snapshot;
        }
    }
}
