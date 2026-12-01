using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.MepSystemManager
{
    /// <summary>Everything one read gives the window (Snapshot in msm_model).</summary>
    public sealed class MsmSnapshot
    {
        public readonly List<MsmRecord> Records = new List<MsmRecord>();
        /// <summary>(name, id) - the tab's own types.</summary>
        public readonly List<KeyValuePair<string, long>> Types = new List<KeyValuePair<string, long>>();
        public List<KeyValuePair<string, long>> Views3d = new List<KeyValuePair<string, long>>();
        public List<string> ParamNames = new List<string>();
        public List<string> AllParamNames = new List<string>();
        public readonly List<string> Warnings = new List<string>();
        public readonly List<MsmWsSystem> Systems = new List<MsmWsSystem>();
        public List<KeyValuePair<string, int>> Worksets = new List<KeyValuePair<string, int>>();
        public bool Workshared = true;
    }

    /// <summary>Everything the window shows is read here (port of msm_model.py).</summary>
    public static class MsmModel
    {
        public static long Eid(ElementId id)
        {
            return id == null ? 0 : id.Value;
        }

        public static ElementId MakeId(long number)
        {
            return RevitCompat.Id(number);
        }

        // Enum.TryParse is a reflection walk over thousands of members, and the read asks for the same few names on every element:
        // each name is parsed once and kept.
        private static readonly Dictionary<string, BuiltInParameter?> BipCache = new Dictionary<string, BuiltInParameter?>(StringComparer.Ordinal);
        private static readonly Dictionary<string, BuiltInCategory?> BicCache = new Dictionary<string, BuiltInCategory?>(StringComparer.Ordinal);

        public static BuiltInParameter? Bip(string name)
        {
            if (name == null) return null;
            lock (BipCache)
            {
                BuiltInParameter? found;
                if (BipCache.TryGetValue(name, out found)) return found;
                BuiltInParameter value;
                found = Enum.TryParse(name, out value) ? value : (BuiltInParameter?)null;
                BipCache[name] = found;
                return found;
            }
        }

        public static BuiltInCategory? Bic(string name)
        {
            if (name == null) return null;
            lock (BicCache)
            {
                BuiltInCategory? found;
                if (BicCache.TryGetValue(name, out found)) return found;
                BuiltInCategory value;
                found = Enum.TryParse(name, out value) ? value : (BuiltInCategory?)null;
                BicCache[name] = found;
                return found;
            }
        }

        public static string ElemName(Element element)
        {
            if (element == null) return "";
            try
            {
                string name = element.Name;
                if (!string.IsNullOrEmpty(name)) return name;
            }
            catch (Exception)
            {
            }
            foreach (string bip in new[] { "SYMBOL_NAME_PARAM", "ALL_MODEL_TYPE_NAME" })
            {
                try
                {
                    BuiltInParameter? member = Bip(bip);
                    if (member == null) continue;
                    Parameter p = element.get_Parameter(member.Value);
                    if (p != null && !string.IsNullOrEmpty(p.AsString())) return p.AsString();
                }
                catch (Exception)
                {
                }
            }
            return "";
        }

        public static string ParamText(Element element, string name)
        {
            if (element == null || string.IsNullOrEmpty(name)) return "";
            Parameter p;
            try
            {
                p = element.LookupParameter(name);
            }
            catch (Exception)
            {
                p = null;
            }
            if (p == null) return "";
            try
            {
                if (p.StorageType == StorageType.String) return p.AsString() ?? "";
                string text = p.AsValueString();
                if (!string.IsNullOrEmpty(text)) return text;
                if (p.StorageType == StorageType.Integer) return p.AsInteger().ToString();
                if (p.StorageType == StorageType.Double) return MsmCore.Py(p.AsDouble());
            }
            catch (Exception)
            {
            }
            return "";
        }

        public static string BuiltinText(Element element, string name)
        {
            BuiltInParameter? member = Bip(name);
            if (member == null || element == null) return "";
            try
            {
                Parameter p = element.get_Parameter(member.Value);
                if (p == null) return "";
                if (p.StorageType == StorageType.String) return p.AsString() ?? "";
                return p.AsValueString() ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        // ============================================================ the three disciplines

        public static Type[] CurveClasses(string domain)
        {
            if (domain == "duct") return new[] { typeof(Duct) };
            if (domain == "cont") return new[] { typeof(CableTray), typeof(Conduit) };
            return new[] { typeof(Pipe) };
        }

        public static Type[] TypeClasses(string domain)
        {
            if (domain == "duct") return new[] { typeof(DuctType) };
            if (domain == "cont") return new[] { typeof(CableTrayType), typeof(ConduitType) };
            return new[] { typeof(PipeType) };
        }

        public static readonly Dictionary<string, string> KindLabel = new Dictionary<string, string> { { "tray", "Cable Tray" }, { "conduit", "Conduit" } };

        public static string ElementKind(Element element)
        {
            if (element is Pipe) return "pipe";
            if (element is Duct) return "duct";
            if (element is CableTray) return "tray";
            if (element is Conduit) return "conduit";
            return "";
        }

        public static string TypeKind(Element type)
        {
            if (type is PipeType) return "pipe";
            if (type is DuctType) return "duct";
            if (type is CableTrayType) return "tray";
            if (type is ConduitType) return "conduit";
            return "";
        }

        public static string TypeLabel(Element type)
        {
            string name = ElemName(type);
            string kind = TypeKind(type);
            string label;
            return KindLabel.TryGetValue(kind, out label) ? label + ": " + name : name;
        }

        public static bool Accepts(Element type, Element element)
        {
            string kind = TypeKind(type);
            return kind.Length > 0 && kind == ElementKind(element);
        }

        public static List<Element> CollectCurves(Document doc, string domain, View view = null)
        {
            var output = new List<Element>();
            foreach (Type cls in CurveClasses(domain))
            {
                FilteredElementCollector collector = view != null ? new FilteredElementCollector(doc, view.Id) : new FilteredElementCollector(doc);
                output.AddRange(collector.OfClass(cls).WhereElementIsNotElementType().ToElements());
            }
            return output;
        }

        /// <summary>
        /// Set only for the length of one <see cref="Read"/>: a tray or conduit's service is asked for by the run labelling, the record and
        /// the fitting check, and by every neighbour the run walk passes, so it is worked out once per element per read. Nothing can
        /// change the model inside a read, and outside one there is no cache, so a later call always sees the model as it is.
        /// </summary>
        [ThreadStatic] private static Dictionary<long, string> serviceCache;

        public static string ServiceOf(Element element, MsmSettings settings)
        {
            if (element == null) return "";
            Dictionary<long, string> cache = serviceCache;
            if (cache == null) return ServiceUncached(element, settings);
            long id = Eid(element.Id);
            string found;
            if (cache.TryGetValue(id, out found)) return found;
            found = ServiceUncached(element, settings);
            cache[id] = found;
            return found;
        }

        private static string ServiceUncached(Element element, MsmSettings settings)
        {
            if (settings != null && settings.Get("group_by") == "param")
            {
                string name = settings.Get("group_param", "") ?? "";
                string text = ParamText(element, name);
                if (text.Length == 0)
                {
                    try
                    {
                        text = ParamText(element.Document.GetElement(element.GetTypeId()), name);
                    }
                    catch (Exception)
                    {
                        text = "";
                    }
                }
                return text.Trim();
            }
            return BuiltinText(element, "RBS_CTC_SERVICE_TYPE").Trim();
        }

        // ============================================================ sizes

        private static double? Double(Element element, string name)
        {
            BuiltInParameter? member = Bip(name);
            if (member == null) return null;
            try
            {
                Parameter p = element.get_Parameter(member.Value);
                if (p == null || !p.HasValue) return null;
                double value = p.AsDouble();
                return value > 0 ? value : (double?)null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static List<string> SizeParams(Element element)
        {
            string kind = ElementKind(element);
            if (kind == "pipe") return new List<string> { "RBS_PIPE_DIAMETER_PARAM" };
            if (kind == "duct")
            {
                if (Double(element, "RBS_CURVE_DIAMETER_PARAM") != null) return new List<string> { "RBS_CURVE_DIAMETER_PARAM" };
                return new List<string> { "RBS_CURVE_WIDTH_PARAM", "RBS_CURVE_HEIGHT_PARAM" };
            }
            if (kind == "tray") return new List<string> { "RBS_CABLETRAY_WIDTH_PARAM", "RBS_CABLETRAY_HEIGHT_PARAM" };
            if (kind == "conduit") return new List<string> { "RBS_CONDUIT_DIAMETER_PARAM" };
            return new List<string>();
        }

        /// <summary>{parameter: feet} - what keep size puts back after a type change.</summary>
        public static Dictionary<string, double> SizeState(Element element)
        {
            var output = new Dictionary<string, double>();
            if (element == null) return output;
            foreach (string name in SizeParams(element))
            {
                double? value = Double(element, name);
                if (value != null) output[name] = value.Value;
            }
            return output;
        }

        public static bool SetSizeState(Element element, Dictionary<string, double> state)
        {
            bool ok = true;
            foreach (var pair in state ?? new Dictionary<string, double>())
            {
                try
                {
                    element.get_Parameter(Bip(pair.Key).Value).Set(pair.Value);
                }
                catch (Exception)
                {
                    ok = false;
                }
            }
            return ok;
        }

        /// <summary>(text, number to sort by): a pipe by its diameter in mm; ducts and containment by cross-section area.</summary>
        public static string SizeOf(Element element, out double? number)
        {
            number = null;
            string kind = ElementKind(element);
            Dictionary<string, double> state = SizeState(element);
            if (state.Count == 0) return "";
            var mm = state.ToDictionary(p => p.Key, p => MsmCore.FeetToMm(p.Value));
            Func<string, double> get = k =>
            {
                double v;
                return mm.TryGetValue(k, out v) ? v : 0.0;
            };
            if (kind == "pipe")
            {
                double d;
                if (!mm.TryGetValue("RBS_PIPE_DIAMETER_PARAM", out d)) return "";
                number = d;
                return MsmCore.FormatSize(d);
            }
            double diameter = get("RBS_CURVE_DIAMETER_PARAM");
            if (diameter == 0) diameter = get("RBS_CONDUIT_DIAMETER_PARAM");
            if (diameter != 0)
            {
                number = 3.14159265 * diameter * diameter / 4.0;
                return MsmCore.RoundSizeText(diameter);
            }
            double width = get("RBS_CURVE_WIDTH_PARAM");
            if (width == 0) width = get("RBS_CABLETRAY_WIDTH_PARAM");
            double height = get("RBS_CURVE_HEIGHT_PARAM");
            if (height == 0) height = get("RBS_CABLETRAY_HEIGHT_PARAM");
            if (width != 0 && height != 0)
            {
                number = width * height;
                return MsmCore.RectSizeText(width, height);
            }
            return "";
        }

        public static string SizeLabel(Dictionary<string, double> state)
        {
            var mm = (state ?? new Dictionary<string, double>()).OrderBy(p => p.Key, StringComparer.Ordinal)
                                                                .Select(p => MsmCore.FormatSize(MsmCore.FeetToMm(p.Value))).ToList();
            return mm.Count > 0 ? string.Join("x", mm) : "-";
        }

        // ============================================================ runs

        public static string RunKey(Element element, MsmSettings settings)
        {
            return ElementKind(element) + "\u0001" + ServiceOf(element, settings);
        }

        /// <summary>
        /// ([tray/conduit ids], [fitting ids]) joined to start through fittings, staying on start's kind and service. A fitting
        /// of another service is kept as the boundary but not walked through.
        /// </summary>
        public static void WalkRun(Element start, MsmSettings settings, ICollection<long> curveIds, out List<long> curves, out List<long> fittings)
        {
            string key = RunKey(start, settings);
            string keyService = ServiceOf(start, settings);
            long first = Eid(start.Id);
            var seen = new HashSet<long> { first };
            curves = new List<long> { first };
            fittings = new List<long>();
            var queue = new List<Element> { start };
            while (queue.Count > 0)
            {
                Element element = queue[queue.Count - 1];
                queue.RemoveAt(queue.Count - 1);
                foreach (Element owner in Neighbours(element))
                {
                    long oid = Eid(owner.Id);
                    if (!seen.Add(oid)) continue;
                    if (IsFittingOrAccessory(owner))
                    {
                        fittings.Add(oid);
                        string service = ServiceOf(owner, settings);
                        if (service.Length > 0 && service != keyService) continue;
                        queue.Add(owner);
                    }
                    else if (IsCurve(owner))
                    {
                        if (curveIds != null && !curveIds.Contains(oid)) continue;
                        if (RunKey(owner, settings) != key) continue;
                        curves.Add(oid);
                        queue.Add(owner);
                    }
                }
            }
        }

        public static Dictionary<long, string> RunLabels(IList<Element> curves, MsmSettings settings)
        {
            var ids = new HashSet<long>(curves.Select(c => Eid(c.Id)));
            var label = new Dictionary<long, string>();
            foreach (Element curve in curves)
            {
                if (label.ContainsKey(Eid(curve.Id))) continue;
                List<long> members, fittings;
                WalkRun(curve, settings, ids, out members, out fittings);
                string name = "Run " + members.Min();
                foreach (long n in members) label[n] = name;
            }
            return label;
        }

        // ============================================================ the read

        public static MsmSnapshot Read(Document doc, MsmSettings settings, View view, string domain)
        {
            Dictionary<long, string> outer = serviceCache;
            serviceCache = new Dictionary<long, string>();
            try
            {
                return ReadUncached(doc, settings, view, domain);
            }
            finally
            {
                serviceCache = outer;
            }
        }

        private static MsmSnapshot ReadUncached(Document doc, MsmSettings settings, View view, string domain)
        {
            var snap = new MsmSnapshot();
            // a type's own value of the grouping parameter, looked up once per type rather than once per element that falls back to it
            var typeGroupText = new Dictionary<long, string>();
            string groupBy = settings.Get("group_by", "system_type");
            string groupParam = settings.Get("group_param", "");
            string systemFrom = settings.Get("system_from", "");

            var typeNames = new Dictionary<long, string>();
            foreach (Type cls in TypeClasses(domain))
                foreach (Element type in new FilteredElementCollector(doc).OfClass(cls))
                {
                    string name = TypeLabel(type);
                    typeNames[Eid(type.Id)] = name;
                    snap.Types.Add(new KeyValuePair<string, long>(name, Eid(type.Id)));
                }
            List<KeyValuePair<string, long>> sortedTypes = snap.Types.OrderBy(t => new NatKey(t.Key)).ToList();
            snap.Types.Clear();
            snap.Types.AddRange(sortedTypes);

            var systemTypeNames = new Dictionary<long, string>();
            string typeBip = domain == "duct" ? "RBS_DUCT_SYSTEM_TYPE_PARAM" : "RBS_PIPING_SYSTEM_TYPE_PARAM";
            var health = new MsmHealth(doc, domain, settings);
            List<Element> curves = CollectCurves(doc, domain, view);
            Dictionary<long, string> runs = domain == "cont" && string.IsNullOrEmpty(systemFrom) ? RunLabels(curves, settings) : new Dictionary<long, string>();
            foreach (Element curve in curves)
            {
                var record = new MsmRecord { Id = Eid(curve.Id), Kind = ElementKind(curve) };
                if (domain == "cont")
                {
                    string service = ServiceOf(curve, settings);
                    record.SystemType = BuiltinText(curve, "RBS_CTC_SERVICE_TYPE").Trim();
                    record.SystemId = 0;
                    record.HasSystem = service.Length > 0;
                    if (!string.IsNullOrEmpty(systemFrom)) record.System = ParamText(curve, systemFrom);
                    else
                    {
                        string run;
                        record.System = runs.TryGetValue(record.Id, out run) ? run : "";
                    }
                }
                else
                {
                    MEPSystem system = null;
                    try
                    {
                        system = ((MEPCurve)curve).MEPSystem;
                    }
                    catch (Exception)
                    {
                        system = null;
                    }
                    record.SystemId = system != null ? Eid(system.Id) : 0;
                    if (!string.IsNullOrEmpty(systemFrom)) record.System = ParamText(curve, systemFrom);
                    else
                    {
                        record.System = system != null ? ElemName(system) : "";
                        if (record.System.Length == 0) record.System = BuiltinText(curve, "RBS_SYSTEM_NAME_PARAM");
                    }
                    string typeLabelText = "";
                    try
                    {
                        BuiltInParameter? member = Bip(typeBip);
                        Parameter p = member != null ? curve.get_Parameter(member.Value) : null;
                        if (p != null)
                        {
                            ElementId sid = p.AsElementId();
                            long key = Eid(sid);
                            if (key > 0)
                            {
                                if (!systemTypeNames.ContainsKey(key)) systemTypeNames[key] = ElemName(doc.GetElement(sid));
                                typeLabelText = systemTypeNames[key];
                            }
                        }
                    }
                    catch (Exception)
                    {
                    }
                    record.SystemType = typeLabelText;
                    record.Classification = BuiltinText(curve, "RBS_SYSTEM_CLASSIFICATION_PARAM");
                }

                if (groupBy == "param" && !string.IsNullOrEmpty(groupParam))
                {
                    string text = ParamText(curve, groupParam);
                    if (text.Length == 0)
                    {
                        long typeKey = 0;
                        try
                        {
                            typeKey = Eid(curve.GetTypeId());
                            if (!typeGroupText.TryGetValue(typeKey, out text))
                            {
                                text = ParamText(doc.GetElement(curve.GetTypeId()), groupParam);
                                typeGroupText[typeKey] = text;
                            }
                        }
                        catch (Exception)
                        {
                            text = "";
                        }
                    }
                    record.GroupParam = text;
                }

                string ptype;
                record.Ptype = typeNames.TryGetValue(Eid(curve.GetTypeId()), out ptype) ? ptype : "";
                double? number;
                record.SizeText = SizeOf(curve, out number);
                record.SizeNum = number;
                if (domain == "pipe" && number != null) record.SizeMm = number;
                try
                {
                    record.LengthFt = ((LocationCurve)curve.Location).Curve.Length;
                }
                catch (Exception)
                {
                    record.LengthFt = 0.0;
                }
                health.Read(curve, record);
                snap.Records.Add(record);
            }
            snap.Views3d = ReadViews(doc);
            List<string> writable, everything;
            ParameterNames(doc, curves, domain, out writable, out everything);
            snap.ParamNames = writable;
            snap.AllParamNames = everything;
            return snap;
        }

        public static List<KeyValuePair<string, long>> ReadViews(Document doc)
        {
            var output = new List<KeyValuePair<string, long>>();
            foreach (View3D v in new FilteredElementCollector(doc).OfClass(typeof(View3D)))
            {
                try
                {
                    if (v.IsTemplate) continue;
                }
                catch (Exception)
                {
                    continue;
                }
                output.Add(new KeyValuePair<string, long>(ElemName(v), Eid(v.Id)));
            }
            return output.OrderBy(t => new NatKey(t.Key)).ToList();
        }

        public static void ParameterNames(Document doc, IList<Element> pipes, string domain, out List<string> writable, out List<string> everything,
                                          int sample = 150)
        {
            var write = new HashSet<string>();
            var all = new HashSet<string>();
            var samples = pipes.Take(sample).ToList();
            string[] cats;
            if (FittingCategories.TryGetValue(domain, out cats))
                foreach (string name in cats)
                {
                    try
                    {
                        BuiltInCategory? bic = Bic(name);
                        // enumerated lazily: ToElements() first would wrap every fitting in the model to keep the first few
                        if (bic != null)
                            samples.AddRange(new FilteredElementCollector(doc).OfCategory(bic.Value).WhereElementIsNotElementType().Take(sample));
                    }
                    catch (Exception)
                    {
                    }
                }
            foreach (Element element in samples)
            {
                try
                {
                    foreach (Parameter p in element.Parameters)
                    {
                        string name;
                        try
                        {
                            name = p.Definition.Name;
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        if (string.IsNullOrEmpty(name)) continue;
                        all.Add(name);
                        try
                        {
                            if (!p.IsReadOnly && p.StorageType != StorageType.None) write.Add(name);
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
            foreach (Element pipe in pipes.Take(20))
            {
                try
                {
                    Element type = doc.GetElement(pipe.GetTypeId());
                    foreach (Parameter p in type.Parameters)
                    {
                        try
                        {
                            all.Add(p.Definition.Name);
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
            writable = write.OrderBy(n => new NatKey(n)).ToList();
            everything = all.OrderBy(n => new NatKey(n)).ToList();
        }

        // ============================================================ connectivity

        public static List<Connector> ConnectorsOf(Element element)
        {
            ConnectorManager manager = null;
            try
            {
                var curve = element as MEPCurve;
                if (curve != null) manager = curve.ConnectorManager;
            }
            catch (Exception)
            {
                manager = null;
            }
            if (manager == null)
            {
                try
                {
                    var instance = element as FamilyInstance;
                    if (instance != null && instance.MEPModel != null) manager = instance.MEPModel.ConnectorManager;
                }
                catch (Exception)
                {
                    manager = null;
                }
            }
            var output = new List<Connector>();
            if (manager == null) return output;
            try
            {
                foreach (Connector c in manager.Connectors) output.Add(c);
            }
            catch (Exception)
            {
            }
            return output;
        }

        /// <summary>Elements joined to this one through its connectors, one hop.</summary>
        public static List<Element> Neighbours(Element element)
        {
            var output = new List<Element>();
            if (element == null) return output;
            var seen = new HashSet<long>();
            long own = Eid(element.Id);
            foreach (Connector connector in ConnectorsOf(element))
            {
                try
                {
                    if (!connector.IsConnected) continue;
                    foreach (Connector other in connector.AllRefs)
                    {
                        try
                        {
                            Element owner = other.Owner;
                            long oid = Eid(owner.Id);
                            if (oid != own && seen.Add(oid)) output.Add(owner);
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
            return output;
        }

        public static int ConnectedCount(Element element)
        {
            int total = 0;
            foreach (Connector c in ConnectorsOf(element))
            {
                try
                {
                    if (c.IsConnected) total++;
                }
                catch (Exception)
                {
                }
            }
            return total;
        }

        public static readonly Dictionary<string, string[]> FittingCategories = new Dictionary<string, string[]>
        {
            { "pipe", new[] { "OST_PipeFitting" } },
            { "duct", new[] { "OST_DuctFitting" } },
            { "cont", new[] { "OST_CableTrayFitting", "OST_ConduitFitting" } },
        };

        public static readonly string[] AccessoryCategories = { "OST_PipeAccessory", "OST_DuctAccessory" };

        public static HashSet<long> CategoryNumbers(IEnumerable<string> names)
        {
            var output = new HashSet<long>();
            foreach (string name in names)
            {
                BuiltInCategory? bic = Bic(name);
                if (bic != null) output.Add((long)(int)bic.Value);
            }
            return output;
        }

        private static readonly HashSet<long> FittingNumbers = CategoryNumbers(FittingCategories.Values.SelectMany(v => v));
        private static readonly HashSet<long> FittingOrAccessoryNumbers = CategoryNumbers(FittingCategories.Values.SelectMany(v => v).Concat(AccessoryCategories));

        public static bool IsCurve(Element element)
        {
            return element is MEPCurve;
        }

        public static bool IsFitting(Element element)
        {
            try
            {
                return element is FamilyInstance && element.Category != null && FittingNumbers.Contains(Eid(element.Category.Id));
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool IsFittingOrAccessory(Element element)
        {
            try
            {
                return element is FamilyInstance && element.Category != null && FittingOrAccessoryNumbers.Contains(Eid(element.Category.Id));
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static List<long> WholeSystemIds(Document doc, IEnumerable<long> pipeIds, string domain = "pipe", MsmSettings settings = null)
        {
            if (domain == "cont") return WholeRunIds(doc, pipeIds, settings);
            var output = new HashSet<long>(pipeIds);
            var seenSystems = new HashSet<long>();
            foreach (long number in pipeIds)
            {
                try
                {
                    var pipe = doc.GetElement(MakeId(number)) as MEPCurve;
                    MEPSystem system = pipe == null ? null : pipe.MEPSystem;
                    if (system == null) continue;
                    if (!seenSystems.Add(Eid(system.Id))) continue;
                    ElementSet network = null;
                    var piping = system as PipingSystem;
                    var mech = system as MechanicalSystem;
                    if (piping != null) network = piping.PipingNetwork;
                    else if (mech != null) network = mech.DuctNetwork;
                    else network = system.Elements;
                    if (network == null) continue;
                    foreach (Element element in network) output.Add(Eid(element.Id));
                }
                catch (Exception)
                {
                }
            }
            return output.OrderBy(n => n).ToList();
        }

        public static List<long> WholeRunIds(Document doc, IEnumerable<long> ids, MsmSettings settings)
        {
            var output = new HashSet<long>();
            foreach (long number in ids)
            {
                if (output.Contains(number)) continue;
                Element element = doc.GetElement(MakeId(number));
                if (element == null) continue;
                if (!IsCurve(element))
                {
                    output.Add(number);
                    continue;
                }
                List<long> curves, fittings;
                WalkRun(element, settings, null, out curves, out fittings);
                output.UnionWith(curves);
                output.UnionWith(fittings);
            }
            return output.OrderBy(n => n).ToList();
        }

        public static List<long> WithConnectedFittings(Document doc, IEnumerable<long> pipeIds)
        {
            var output = new HashSet<long>(pipeIds);
            foreach (long number in pipeIds)
            {
                try
                {
                    foreach (Element owner in Neighbours(doc.GetElement(MakeId(number))))
                        if (IsFittingOrAccessory(owner)) output.Add(Eid(owner.Id));
                }
                catch (Exception)
                {
                }
            }
            return output.OrderBy(n => n).ToList();
        }

        // ============================================================ isolating only what is on the picked systems

        public static long? CategoryNumber(Element element)
        {
            try
            {
                return element.Category == null ? (long?)null : Eid(element.Category.Id);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static HashSet<long> IsolateCategoryNumbers(string domain = "pipe")
        {
            return CategoryNumbers(MsmCore.Info(domain).Isolate);
        }

        /// <summary>What an element belongs to, for isolating and the fitting check: its system ids, or for containment its service.</summary>
        public static HashSet<object> Membership(Element element, string domain, MsmSettings settings)
        {
            if (domain == "cont")
            {
                string service = ServiceOf(element, settings);
                return service.Length > 0 ? new HashSet<object> { service } : new HashSet<object>();
            }
            return new HashSet<object>(SystemIdsOf(element).Cast<object>());
        }

        public static HashSet<long> SystemIdsOf(Element element)
        {
            var output = new HashSet<long>();
            try
            {
                var curve = element as MEPCurve;
                if (curve != null && curve.MEPSystem != null) output.Add(Eid(curve.MEPSystem.Id));
            }
            catch (Exception)
            {
            }
            foreach (Connector connector in ConnectorsOf(element))
            {
                try
                {
                    MEPSystem system = connector.MEPSystem;
                    if (system != null) output.Add(Eid(system.Id));
                }
                catch (Exception)
                {
                }
            }
            output.Remove(0);
            return output;
        }

        public static HashSet<long> InsulationIds(Document doc, IEnumerable<long> numbers)
        {
            var output = new HashSet<long>();
            foreach (long number in numbers)
            {
                try
                {
                    foreach (ElementId iid in InsulationLiningBase.GetInsulationIds(doc, MakeId(number))) output.Add(Eid(iid));
                }
                catch (Exception)
                {
                }
                try
                {
                    foreach (ElementId iid in InsulationLiningBase.GetLiningIds(doc, MakeId(number))) output.Add(Eid(iid));
                }
                catch (Exception)
                {
                }
            }
            output.Remove(0);
            return output;
        }

        /// <summary>(kept ids, {category name: count dropped}).</summary>
        public static List<long> IsolateIds(Document doc, IList<long> pipeIds, string what, string domain, MsmSettings settings,
                                            out Dictionary<string, int> dropped)
        {
            List<long> found;
            if (what == "systems") found = WholeSystemIds(doc, pipeIds, domain, settings);
            else if (what == "fittings") found = WithConnectedFittings(doc, pipeIds);
            else found = new List<long>(pipeIds);
            var picked = new HashSet<long>(pipeIds);
            var wantedSystems = new HashSet<object>();
            foreach (long number in pipeIds)
            {
                try
                {
                    wantedSystems.UnionWith(Membership(doc.GetElement(MakeId(number)), domain, settings));
                }
                catch (Exception)
                {
                }
            }
            HashSet<long> allowed = IsolateCategoryNumbers(domain);
            var kept = new List<long>();
            dropped = new Dictionary<string, int>();
            foreach (long number in found)
            {
                Element element = doc.GetElement(MakeId(number));
                if (element == null) continue;
                bool touches = false;
                if (!picked.Contains(number))
                {
                    try
                    {
                        touches = Neighbours(element).Any(n => picked.Contains(Eid(n.Id)));
                    }
                    catch (Exception)
                    {
                        touches = false;
                    }
                }
                long? cat = CategoryNumber(element);
                if (MsmCore.KeepForIsolate(picked.Contains(number), cat != null && allowed.Contains(cat.Value), Membership(element, domain, settings),
                                           wantedSystems, touches))
                {
                    kept.Add(number);
                }
                else
                {
                    string label = "?";
                    try
                    {
                        label = element.Category.Name;
                    }
                    catch (Exception)
                    {
                    }
                    int n;
                    dropped.TryGetValue(label, out n);
                    dropped[label] = n + 1;
                }
            }
            var all = new HashSet<long>(kept);
            all.UnionWith(InsulationIds(doc, kept));
            return all.OrderBy(n => n).ToList();
        }

        public static long? SectionBoxId(Document doc, View view)
        {
            try
            {
                foreach (ElementId id in view.GetDependentElements(new ElementCategoryFilter(BuiltInCategory.OST_SectionBox)))
                    if (Eid(id) > 0) return Eid(id);
            }
            catch (Exception)
            {
            }
            try
            {
                foreach (ElementId id in new FilteredElementCollector(doc, view.Id).OfCategory(BuiltInCategory.OST_SectionBox).ToElementIds())
                    return Eid(id);
            }
            catch (Exception)
            {
            }
            return null;
        }

        // ============================================================ finding a fitting again after a type change

        public static double[] PointOf(Element element)
        {
            try
            {
                var lp = element.Location as LocationPoint;
                if (lp != null) return new[] { lp.Point.X, lp.Point.Y, lp.Point.Z };
            }
            catch (Exception)
            {
            }
            try
            {
                BoundingBoxXYZ box = element.get_BoundingBox(null);
                return new[] { (box.Min.X + box.Max.X) / 2.0, (box.Min.Y + box.Max.Y) / 2.0, (box.Min.Z + box.Max.Z) / 2.0 };
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static bool IsLive(Element element)
        {
            if (element == null) return false;
            try
            {
                return element.IsValidObject;
            }
            catch (Exception)
            {
                return true;
            }
        }

        // ============================================================ containment fitting slots

        /// <summary>{parameter name: fitting type id} for a cable tray or conduit type: every ElementId parameter pointing at a fitting type.</summary>
        public static Dictionary<string, long> FittingSlots(Element type)
        {
            var output = new Dictionary<string, long>();
            if (type == null) return output;
            Document doc;
            List<Parameter> parameters = new List<Parameter>();
            try
            {
                doc = type.Document;
                foreach (Parameter p in type.Parameters) parameters.Add(p);
            }
            catch (Exception)
            {
                return output;
            }
            foreach (Parameter p in parameters)
            {
                try
                {
                    if (p.StorageType != StorageType.ElementId) continue;
                    long number = Eid(p.AsElementId());
                    if (number <= 0) continue;
                    var target = doc.GetElement(p.AsElementId()) as FamilySymbol;
                    if (target == null) continue;
                    long? cat = CategoryNumber(target);
                    if (cat == null || !FittingNumbers.Contains(cat.Value)) continue;
                    output[p.Definition.Name] = number;
                }
                catch (Exception)
                {
                }
            }
            return output;
        }

        // ============================================================ the Workset Assigner

        public static readonly Dictionary<string, string[]> WorksetCategories = new Dictionary<string, string[]>
        {
            { "pipe", new[] { "OST_PipeCurves", "OST_PipeFitting", "OST_PipeAccessory", "OST_FlexPipeCurves" } },
            { "duct", new[] { "OST_DuctCurves", "OST_DuctFitting", "OST_DuctAccessory", "OST_FlexDuctCurves" } },
            { "cont", new[] { "OST_CableTray", "OST_Conduit", "OST_CableTrayFitting", "OST_ConduitFitting" } },
        };

        public static int WorksetNumber(WorksetId id)
        {
            try
            {
                return id.IntegerValue;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        public static List<KeyValuePair<string, int>> ReadWorksetNames(Document doc)
        {
            var output = new List<KeyValuePair<string, int>>();
            try
            {
                foreach (Workset workset in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
                    output.Add(new KeyValuePair<string, int>(workset.Name, WorksetNumber(workset.Id)));
            }
            catch (Exception)
            {
            }
            return output.OrderBy(t => new NatKey(t.Key)).ToList();
        }

        private static void Tally(IEnumerable<Element> elements, HashSet<long> wanted, out List<long> ids, out Dictionary<int, int> worksets)
        {
            ids = new List<long>();
            worksets = new Dictionary<int, int>();
            foreach (Element element in elements)
            {
                try
                {
                    long? cat = CategoryNumber(element);
                    if (cat == null || !wanted.Contains(cat.Value)) continue;
                    ids.Add(Eid(element.Id));
                    int key = WorksetNumber(element.WorksetId);
                    int n;
                    worksets.TryGetValue(key, out n);
                    worksets[key] = n + 1;
                }
                catch (Exception)
                {
                }
            }
        }

        private static List<MsmWsSystem> NetworkSystems(Document doc, Type cls, string discipline)
        {
            HashSet<long> wanted = CategoryNumbers(WorksetCategories[discipline]);
            var output = new List<MsmWsSystem>();
            foreach (Element element in new FilteredElementCollector(doc).OfClass(cls))
            {
                var system = element as MEPSystem;
                if (system == null) continue;
                ElementSet network = null;
                try
                {
                    if (system is PipingSystem) network = ((PipingSystem)system).PipingNetwork;
                    else if (system is MechanicalSystem) network = ((MechanicalSystem)system).DuctNetwork;
                }
                catch (Exception)
                {
                    network = null;
                }
                var elements = new List<Element>();
                if (network != null)
                    foreach (Element e in network) elements.Add(e);
                List<long> ids;
                Dictionary<int, int> worksets;
                Tally(elements, wanted, out ids, out worksets);
                if (ids.Count == 0) continue;
                string typeName = "";
                try
                {
                    typeName = ElemName(doc.GetElement(system.GetTypeId()));
                }
                catch (Exception)
                {
                }
                output.Add(new MsmWsSystem
                {
                    Key = discipline + ":" + Eid(system.Id), Discipline = discipline, Type = typeName, Name = ElemName(system), Ids = ids, Worksets = worksets,
                });
            }
            return output;
        }

        private static List<MsmWsSystem> ContainmentSystems(Document doc, MsmSettings settings)
        {
            HashSet<long> wanted = CategoryNumbers(WorksetCategories["cont"]);
            List<Element> curves = CollectCurves(doc, "cont");
            var ids = new HashSet<long>(curves.Select(c => Eid(c.Id)));
            var done = new HashSet<long>();
            var output = new List<MsmWsSystem>();
            foreach (Element curve in curves)
            {
                if (done.Contains(Eid(curve.Id))) continue;
                List<long> members, fittings;
                WalkRun(curve, settings, ids, out members, out fittings);
                done.UnionWith(members);
                string service = ServiceOf(curve, settings);
                var own = new List<Element>();
                foreach (long number in fittings)
                {
                    Element fitting = doc.GetElement(MakeId(number));
                    string other = fitting != null ? ServiceOf(fitting, settings) : "";
                    if (other.Length == 0 || other == service) own.Add(fitting);
                }
                var elements = members.Select(n => doc.GetElement(MakeId(n))).Concat(own).Where(e => e != null).ToList();
                List<long> runIds;
                Dictionary<int, int> worksets;
                Tally(elements, wanted, out runIds, out worksets);
                if (runIds.Count > 0)
                    output.Add(new MsmWsSystem
                    {
                        Key = "cont:" + members.Min(), Discipline = "cont", Type = service, Name = "Run " + members.Min(), Ids = runIds, Worksets = worksets,
                    });
            }
            return output;
        }

        public static MsmSnapshot ReadWorksets(Document doc, MsmSettings contSettings)
        {
            var snap = new MsmSnapshot();
            try
            {
                snap.Workshared = doc.IsWorkshared;
            }
            catch (Exception)
            {
                snap.Workshared = false;
            }
            snap.Views3d = ReadViews(doc);
            if (!snap.Workshared) return snap;
            snap.Worksets = ReadWorksetNames(doc);
            snap.Systems.AddRange(NetworkSystems(doc, typeof(PipingSystem), "pipe"));
            snap.Systems.AddRange(NetworkSystems(doc, typeof(MechanicalSystem), "duct"));
            snap.Systems.AddRange(ContainmentSystems(doc, contSettings));
            return snap;
        }

        // ============================================================ Pick System

        public static readonly Dictionary<string, string[]> DomainCategories = new Dictionary<string, string[]>
        {
            { "pipe", new[] { "OST_PipeCurves", "OST_PipeFitting", "OST_PipeAccessory", "OST_FlexPipeCurves" } },
            { "duct", new[] { "OST_DuctCurves", "OST_DuctFitting", "OST_DuctAccessory", "OST_FlexDuctCurves" } },
            { "cont", new[] { "OST_CableTray", "OST_Conduit", "OST_CableTrayFitting", "OST_ConduitFitting" } },
        };

        public static string DomainOf(Element element)
        {
            string kind = ElementKind(element), domain;
            if (MsmCore.KindDomain.TryGetValue(kind, out domain)) return domain;
            long? number = CategoryNumber(element);
            if (number == null) return "";
            foreach (var pair in DomainCategories)
                if (CategoryNumbers(pair.Value).Contains(number.Value)) return pair.Key;
            return "";
        }

        // ============================================================ Change Pipe Type: sizes offered, and groups

        public static List<double> TypeSizes(Document doc, long typeId)
        {
            List<double> feet;
            try
            {
                feet = new MsmHealth(doc).SizesFor(MakeId(typeId)) ?? new List<double>();
            }
            catch (Exception)
            {
                feet = new List<double>();
            }
            return feet.Select(f => Math.Round(MsmCore.FeetToMm(f), 1, MidpointRounding.ToEven)).Distinct().OrderBy(v => v).ToList();
        }

        /// <summary>(the group an element is in or null, instances of that group's type, nested inside another group).</summary>
        public static Group GroupOf(Document doc, Element element, out int instances, out bool nested)
        {
            instances = 0;
            nested = false;
            try
            {
                ElementId gid = element.GroupId;
                if (gid == null || Eid(gid) <= 0) return null;
                var group = doc.GetElement(gid) as Group;
                if (group == null) return null;
                instances = 1;
                try
                {
                    instances = group.GroupType.Groups.Size;
                }
                catch (Exception)
                {
                }
                try
                {
                    nested = Eid(group.GroupId) > 0;
                }
                catch (Exception)
                {
                    nested = false;
                }
                return group;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static List<long> GroupMembers(Group group)
        {
            try
            {
                return group.GetMemberIds().Select(Eid).ToList();
            }
            catch (Exception)
            {
                return new List<long>();
            }
        }

        public static double[] MidPoint(Element element)
        {
            try
            {
                XYZ p = ((LocationCurve)element.Location).Curve.Evaluate(0.5, true);
                return new[] { p.X, p.Y, p.Z };
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static double[][] Extents(Element element)
        {
            try
            {
                BoundingBoxXYZ box = element.get_BoundingBox(null);
                return new[] { new[] { box.Min.X, box.Min.Y, box.Min.Z }, new[] { box.Max.X, box.Max.Y, box.Max.Z } };
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Health checks read with the elements (Health in msm_model): open ends, fittings on another system, the fittings joined,
    /// and whether the size is one the project offers. Fitting membership and size lists are cached.
    /// </summary>
    public sealed class MsmHealth
    {
        public static readonly double SizeToleranceFt = MsmCore.MmToFeet(0.5);

        private readonly Document doc;
        private readonly string domain;
        private readonly MsmSettings settings;
        private readonly Dictionary<long, HashSet<object>> fittingSystems = new Dictionary<long, HashSet<object>>();
        private readonly Dictionary<long, List<double>> typeSizes = new Dictionary<long, List<double>>();
        private readonly Dictionary<string, List<double>> ductSizeLists = new Dictionary<string, List<double>>();

        public MsmHealth(Document doc, string domain = "pipe", MsmSettings settings = null)
        {
            this.doc = doc;
            this.domain = domain;
            this.settings = settings ?? new MsmSettings(new Dictionary<string, string>(), domain);
        }

        private HashSet<object> OwnMembership(Element curve, MsmRecord record)
        {
            if (domain == "cont") return MsmModel.Membership(curve, domain, settings);
            return record.SystemId != 0 ? new HashSet<object> { record.SystemId } : new HashSet<object>();
        }

        public void Read(Element pipe, MsmRecord record)
        {
            // one pass over the connectors gives both the open ends and the neighbours (OpenEnds and Neighbours each walked them)
            int openEnds;
            List<Element> neighbours = ScanConnectors(pipe, out openEnds);
            record.OpenEnds = openEnds;
            var fittings = new List<long>();
            int mismatch = 0;
            HashSet<object> own = OwnMembership(pipe, record);
            foreach (Element owner in neighbours)
            {
                if (!MsmModel.IsFittingOrAccessory(owner)) continue;
                long oid = MsmModel.Eid(owner.Id);
                fittings.Add(oid);
                if (own.Count > 0)
                {
                    HashSet<object> systems = SystemsOfFitting(owner, oid);
                    if (systems.Count > 0 && !own.Overlaps(systems)) mismatch++;
                }
            }
            record.Fittings = fittings;
            record.Mismatch = mismatch;
            record.SizeOk = SizeOk(pipe);
        }

        /// <summary>The same results as <see cref="OpenEnds"/> and <see cref="MsmModel.Neighbours"/>, from a single walk of the connectors.</summary>
        private static List<Element> ScanConnectors(Element element, out int openEnds)
        {
            openEnds = 0;
            var output = new List<Element>();
            if (element == null) return output;
            var seen = new HashSet<long>();
            long own = MsmModel.Eid(element.Id);
            foreach (Connector connector in MsmModel.ConnectorsOf(element))
            {
                bool connected;
                try
                {
                    connected = connector.IsConnected;
                }
                catch (Exception)
                {
                    continue;
                }
                if (!connected)
                {
                    try
                    {
                        if (connector.ConnectorType == ConnectorType.End) openEnds++;
                    }
                    catch (Exception)
                    {
                    }
                    continue;
                }
                try
                {
                    foreach (Connector other in connector.AllRefs)
                    {
                        try
                        {
                            Element owner = other.Owner;
                            long oid = MsmModel.Eid(owner.Id);
                            if (oid != own && seen.Add(oid)) output.Add(owner);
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
            return output;
        }

        public int OpenEnds(Element pipe)
        {
            int count = 0;
            foreach (Connector c in MsmModel.ConnectorsOf(pipe))
            {
                try
                {
                    if (c.ConnectorType != ConnectorType.End) continue;
                    if (!c.IsConnected) count++;
                }
                catch (Exception)
                {
                }
            }
            return count;
        }

        private HashSet<object> SystemsOfFitting(Element fitting, long oid)
        {
            HashSet<object> found;
            if (!fittingSystems.TryGetValue(oid, out found)) fittingSystems[oid] = found = MsmModel.Membership(fitting, domain, settings);
            return found;
        }

        private List<double> DuctSizes(ConnectorProfileType shape, string name)
        {
            List<double> sizes;
            if (ductSizeLists.TryGetValue(name, out sizes)) return sizes;
            sizes = null;
            try
            {
                DuctSizeSettings table = DuctSizeSettings.GetDuctSizeSettings(doc);
                var found = new List<double>();
                foreach (MEPSize size in table[(DuctShape)Enum.Parse(typeof(DuctShape), name)]) found.Add(size.NominalDiameter);
                if (found.Count > 0) sizes = found;
            }
            catch (Exception)
            {
                sizes = null;
            }
            ductSizeLists[name] = sizes;
            return sizes;
        }

        private bool? DuctSizeOk(Element duct)
        {
            Dictionary<string, double> state = MsmModel.SizeState(duct);
            if (state.Count == 0) return null;
            string shape;
            if (state.ContainsKey("RBS_CURVE_DIAMETER_PARAM")) shape = "Round";
            else
            {
                shape = "Rectangular";
                foreach (Connector c in MsmModel.ConnectorsOf(duct))
                {
                    try
                    {
                        if (c.Shape == ConnectorProfileType.Oval) shape = "Oval";
                    }
                    catch (Exception)
                    {
                    }
                    break;
                }
            }
            List<double> sizes = DuctSizes(ConnectorProfileType.Invalid, shape);
            if (sizes == null || sizes.Count == 0) return null;
            foreach (double value in state.Values)
                if (!sizes.Any(s => Math.Abs(s - value) <= SizeToleranceFt)) return false;
            return true;
        }

        /// <summary>Every nominal size the pipe type's routing preference segments offer, in feet; null when they cannot be read.</summary>
        public List<double> SizesFor(ElementId typeId)
        {
            long key = MsmModel.Eid(typeId);
            List<double> sizes;
            if (typeSizes.TryGetValue(key, out sizes)) return sizes;
            sizes = null;
            try
            {
                var pipeType = doc.GetElement(typeId) as MEPCurveType;
                RoutingPreferenceManager manager = pipeType.RoutingPreferenceManager;
                var found = new List<double>();
                int rules = manager.GetNumberOfRules(RoutingPreferenceRuleGroupType.Segments);
                for (int i = 0; i < rules; i++)
                {
                    RoutingPreferenceRule rule = manager.GetRule(RoutingPreferenceRuleGroupType.Segments, i);
                    var segment = doc.GetElement(rule.MEPPartId) as Segment;
                    if (segment == null) continue;
                    foreach (MEPSize size in segment.GetSizes()) found.Add(size.NominalDiameter);
                }
                if (found.Count > 0) sizes = found;
            }
            catch (Exception)
            {
                sizes = null;
            }
            typeSizes[key] = sizes;
            return sizes;
        }

        public bool? SizeOk(Element pipe)
        {
            if (domain == "cont") return null;
            if (domain == "duct") return DuctSizeOk(pipe);
            try
            {
                List<double> sizes = SizesFor(pipe.GetTypeId());
                if (sizes == null || sizes.Count == 0) return null;
                double diameter = ((Pipe)pipe).Diameter;
                return sizes.Any(s => Math.Abs(s - diameter) <= SizeToleranceFt);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
