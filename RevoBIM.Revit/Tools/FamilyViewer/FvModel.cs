using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.FamilyViewer
{
    /// <summary>One line in the list: a family heading, a type under it, an instance under that, or a group heading (Row in fv_model).</summary>
    public sealed class FvRow
    {
        public string Kind;
        public string FamilyName = "";
        public long FamilyId;
        public string TypeName = "";
        public long TypeId;
        public string Category = "";
        public long CategoryId;
        public bool IsSystem;
        public int Count;
        public Dictionary<string, string> Values = new Dictionary<string, string>();
        public List<FvRow> Children = new List<FvRow>();
        public FvRow Parent;
        public bool Open = true;
        public long PreviewId;
        public string Note = "";
        public long ElementId;
        public string Mark = "";
        public List<FvRow> Instances = new List<FvRow>();
        public bool Loaded;
        public string GroupKey = "";
        /// <summary>The Family Catalogue's discipline of the row's category (FhvGroups.Classify).</summary>
        public string Discipline = "";
        /// <summary>A discipline or category heading: its words, and the key its open state is kept under.</summary>
        public string Head = "";
        public string HeadKey = "";
        /// <summary>How far in the row is drawn; set when the list is flattened.</summary>
        public int Depth;

        public bool IsHeading
        {
            get { return Kind == FvModel.DisciplineRow || Kind == FvModel.CategoryRow; }
        }

        public FvRow(string kind)
        {
            Kind = kind;
        }

        public string Label
        {
            get
            {
                if (Kind == FvModel.FamilyRow) return FamilyName;
                if (IsHeading) return Head;
                if (Kind == FvModel.GroupRow) return string.IsNullOrEmpty(GroupKey) ? "(blank)" : GroupKey;
                if (Kind == FvModel.InstanceRow) return !string.IsNullOrEmpty(Mark) ? Mark : "Element " + ElementId;
                return TypeName;
            }
        }

        public string Cell(string key)
        {
            if (key == FvModel.KeyName) return Label;
            if (key == FvModel.KeyCategory) return Category;
            if (key == FvModel.KeyCount) return Kind == FvModel.InstanceRow ? "" : Count.ToString(CultureInfo.InvariantCulture);
            string value;
            return Values.TryGetValue(key, out value) ? value : "";
        }

        public string SearchText()
        {
            var parts = new List<string> { FamilyName, TypeName, Category, Count.ToString(CultureInfo.InvariantCulture) };
            parts.AddRange(Values.Values);
            return string.Join(" ", parts.Where(p => !string.IsNullOrEmpty(p)));
        }
    }

    public sealed class FvCategory
    {
        public string Name;
        public long Id;
        public int Types;
        public bool Annotation;
        public string Discipline = "";
    }

    public sealed class FvPhase
    {
        public string Name;
        public long Id;
        public int Sequence;
    }

    public sealed class FvReadResult
    {
        public List<FvRow> Families = new List<FvRow>();
        public Dictionary<long, FvRow> TypeIds = new Dictionary<long, FvRow>();
        public List<string> ParamNames = new List<string>();
        public List<FvCategory> Categories = new List<FvCategory>();
        public List<FvPhase> Phases = new List<FvPhase>();
        public List<string> Notes = new List<string>();
        public int InstanceTotal, NoPhase, TypesFound, InstancesSeen, NoTypeMatch, InScopeSeen, InScopeNoMatch, NestedOut, PhasedOut;
        public HashSet<string> TypeLevel = new HashSet<string>();
        public Dictionary<string, int> ByCategory = new Dictionary<string, int>();
        public bool Truncated;
    }

    /// <summary>The read of the model and the writes (port of fv_model.py). One pass over the types and one over the instances.</summary>
    public static class FvModel
    {
        public const string FamilyRow = "family";
        public const string TypeRow = "type";
        public const string InstanceRow = "instance";
        public const string GroupRow = "group";
        /// <summary>Headings above the families: a discipline, and a category inside it. They hold nothing to edit.</summary>
        public const string DisciplineRow = "discipline";
        public const string CategoryRow = "category";
        public const string KeyName = "__name__";
        public const string KeyCategory = "__category__";
        public const string KeyCount = "__count__";
        public const string WorksetKey = "Workset";
        public const string ScopeProject = "project";
        public const string ScopeView = "view";
        public const string ScopeAll = "all";

        public static long Eid(ElementId id)
        {
            return id == null ? 0 : id.Value;
        }

        // ---------------- categories and phases

        public static Category CategoryOf(Element element)
        {
            try
            {
                return element.Category;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string CategoryName(Element element)
        {
            Category cat = CategoryOf(element);
            if (cat == null) return "";
            try
            {
                return cat.Name ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static long CategoryId(Element element)
        {
            Category cat = CategoryOf(element);
            return cat == null ? 0 : Eid(cat.Id);
        }

        /// <summary>The discipline the Family Catalogue (and the Harvester) files this category under.</summary>
        public static string DisciplineOf(Category cat)
        {
            try
            {
                bool isSystem;
                List<string> found = RevoBIM.Tools.FamilyHarvester.FhvGroups.Classify(cat, out isSystem);
                if (found.Count > 0 && !string.IsNullOrWhiteSpace(found[0])) return found[0];
            }
            catch (Exception)
            {
            }
            return RevoBIM.Tools.FamilyCatalogue.FcCore.NoDiscipline;
        }

        public static bool IsAnnotation(Category cat)
        {
            try
            {
                return cat.CategoryType == CategoryType.Annotation;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static List<FvCategory> ListCategories(Document doc, bool includeSystem, bool includeAnnotation)
        {
            var found = new Dictionary<long, FvCategory>();
            foreach (Element element in new FilteredElementCollector(doc).WhereElementIsElementType())
            {
                if (!(element is ElementType)) continue;
                bool loadable = element is FamilySymbol;
                if (!loadable && !includeSystem) continue;
                Category cat = CategoryOf(element);
                if (cat == null) continue;
                string name;
                try
                {
                    name = cat.Name;
                }
                catch (Exception)
                {
                    continue;
                }
                if (string.IsNullOrEmpty(name)) continue;
                if (IsAnnotation(cat) && !includeAnnotation) continue;
                long key = Eid(cat.Id);
                FvCategory entry;
                if (!found.TryGetValue(key, out entry)) found[key] = new FvCategory { Name = name, Id = key, Types = 1, Annotation = IsAnnotation(cat), Discipline = DisciplineOf(cat) };
                else entry.Types++;
            }
            return found.Values.OrderBy(c => c.Name, FvCore.Natural).ToList();
        }

        public static HashSet<long> CategoriesInView(Document doc, View view)
        {
            var found = new HashSet<long>();
            if (view == null) return found;
            try
            {
                foreach (Element element in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType())
                {
                    Category cat = CategoryOf(element);
                    if (cat != null) found.Add(Eid(cat.Id));
                }
            }
            catch (Exception)
            {
            }
            return found;
        }

        public sealed class FvWorkset
        {
            public int Id;
            public string Name;
        }

        public static List<FvWorkset> ListWorksets(Document doc)
        {
            var found = new List<FvWorkset>();
            try
            {
                if (!doc.IsWorkshared) return found;
                foreach (Workset workset in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
                    found.Add(new FvWorkset { Id = workset.Id.IntegerValue, Name = workset.Name });
            }
            catch (Exception error)
            {
                FvCore.Log("could not list worksets:\n" + error);
            }
            return found.OrderBy(w => w.Name, FvCore.Natural).ToList();
        }

        public static string WorksetOf(Element element, Document doc)
        {
            if (element == null) return "";
            try
            {
                Parameter param = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                if (param != null)
                {
                    string text = TextOrBlank(param.AsValueString());
                    if (text.Length > 0) return text;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                return TextOrBlank(doc.GetWorksetTable().GetWorkset(element.WorksetId).Name);
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static Dictionary<string, int> WorksetIds(Document doc)
        {
            var found = new Dictionary<string, int>();
            foreach (FvWorkset w in ListWorksets(doc)) found[w.Name] = w.Id;
            return found;
        }

        public static bool SetWorkset(Element element, string name, Document doc, Dictionary<string, int> byName, out string message)
        {
            message = "";
            if (element == null)
            {
                message = "the element could not be found";
                return false;
            }
            string wanted = (name ?? "").Trim();
            if (wanted.Length == 0)
            {
                message = "pick a workset";
                return false;
            }
            if (byName == null) byName = WorksetIds(doc);
            int target;
            if (!byName.TryGetValue(wanted, out target))
            {
                message = "there is no workset called \"" + wanted + "\"";
                return false;
            }
            Parameter param = null;
            try
            {
                param = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
            }
            catch (Exception)
            {
            }
            if (param == null)
            {
                message = "this element does not sit on a workset";
                return false;
            }
            try
            {
                if (param.IsReadOnly)
                {
                    message = "its workset is read-only here";
                    return false;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                param.Set(target);
            }
            catch (Exception)
            {
                message = "Revit would not move it";
                return false;
            }
            if (WorksetOf(element, doc) == wanted) return true;
            message = "it read back on \"" + WorksetOf(element, doc) + "\"";
            return false;
        }

        public static List<FvPhase> ListPhases(Document doc)
        {
            var phases = new List<FvPhase>();
            try
            {
                int index = 0;
                foreach (Phase phase in doc.Phases)
                {
                    string name = "";
                    try
                    {
                        name = phase.Name;
                    }
                    catch (Exception)
                    {
                    }
                    phases.Add(new FvPhase { Name = name, Id = Eid(phase.Id), Sequence = index });
                    index++;
                }
            }
            catch (Exception)
            {
            }
            return phases;
        }

        private static Dictionary<long, int> PhaseSequenceMap(Document doc)
        {
            var order = new Dictionary<long, int>();
            List<FvPhase> phases = ListPhases(doc);
            for (int i = 0; i < phases.Count; i++) order[phases[i].Id] = i;
            return order;
        }

        private static long? PhaseOf(Element element, BuiltInParameter builtin)
        {
            Parameter param;
            try
            {
                param = element.get_Parameter(builtin);
            }
            catch (Exception)
            {
                return null;
            }
            if (param == null) return null;
            try
            {
                long value = Eid(param.AsElementId());
                return value <= 0 ? (long?)null : value;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>True where the element belongs in the chosen phase: its own Phase Created, or standing in it ("existing").</summary>
        public static bool PhaseKeeps(Element element, long wantedId, string mode, Dictionary<long, int> order)
        {
            if (wantedId == 0) return true;
            long? created = PhaseOf(element, BuiltInParameter.PHASE_CREATED);
            if (created == null) return false;
            if (mode != "existing") return created.Value == wantedId;
            int wantedSeq, createdSeq;
            if (!order.TryGetValue(wantedId, out wantedSeq)) wantedSeq = -1;
            if (!order.TryGetValue(created.Value, out createdSeq)) createdSeq = -1;
            if (createdSeq < 0 || wantedSeq < 0) return created.Value == wantedId;
            if (createdSeq > wantedSeq) return false;
            long? demolished = PhaseOf(element, BuiltInParameter.PHASE_DEMOLISHED);
            if (demolished == null) return true;
            int demolishedSeq;
            if (!order.TryGetValue(demolished.Value, out demolishedSeq)) return true;
            return demolishedSeq > wantedSeq;
        }

        // ---------------- parameter reading

        private static string AsText(Parameter param, Document doc)
        {
            if (param == null) return null;
            try
            {
                if (!param.HasValue) return "";
            }
            catch (Exception)
            {
            }
            try
            {
                StorageType storage = param.StorageType;
                if (storage == StorageType.ElementId)
                {
                    ElementId target = param.AsElementId();
                    if (target == null || Eid(target) <= 0) return "";
                    Element element = doc.GetElement(target);
                    if (element == null) return Eid(target).ToString(CultureInfo.InvariantCulture);
                    try
                    {
                        return element.Name;
                    }
                    catch (Exception)
                    {
                        return Eid(target).ToString(CultureInfo.InvariantCulture);
                    }
                }
                string text = param.AsValueString();
                if (!string.IsNullOrEmpty(text)) return text;
                if (storage == StorageType.String) return param.AsString() ?? "";
                if (storage == StorageType.Integer) return param.AsInteger().ToString(CultureInfo.InvariantCulture);
                if (storage == StorageType.Double) return FvCore.PyFloat(Math.Round(param.AsDouble(), 6, MidpointRounding.ToEven));
            }
            catch (Exception)
            {
                return null;
            }
            return "";
        }

        /// <summary>Every route to a parameter is tried: GetParameters and LookupParameter do not always hand back the same object.</summary>
        public static string ReadParam(Element element, string name, Document doc)
        {
            if (element == null) return null;
            IList<Parameter> found = null;
            try
            {
                found = element.GetParameters(name);
            }
            catch (Exception)
            {
            }
            if (found != null && found.Count > 0)
            {
                foreach (Parameter param in found)
                {
                    string text = AsText(param, doc);
                    if (!string.IsNullOrEmpty(text)) return text;
                }
                return AsText(found[0], doc);
            }
            Parameter one = null;
            try
            {
                one = element.LookupParameter(name);
            }
            catch (Exception)
            {
            }
            return one != null ? AsText(one, doc) : null;
        }

        private static string TextOrBlank(string value)
        {
            if (value == null) return "";
            string text = value.Trim();
            if (text.Length == 0) return "";
            if (text.StartsWith("<", StringComparison.Ordinal) && text.EndsWith(">", StringComparison.Ordinal)) return "";
            return text;
        }

        public static string TypeNameOf(Element element)
        {
            if (element == null) return "";
            try
            {
                string name = TextOrBlank(element.Name);
                if (name.Length > 0) return name;
            }
            catch (Exception)
            {
            }
            foreach (BuiltInParameter builtin in new[] { BuiltInParameter.SYMBOL_NAME_PARAM, BuiltInParameter.ALL_MODEL_TYPE_NAME, BuiltInParameter.ELEM_TYPE_PARAM })
            {
                try
                {
                    Parameter param = element.get_Parameter(builtin);
                    if (param == null) continue;
                    string name = TextOrBlank(param.AsString());
                    if (name.Length > 0) return name;
                }
                catch (Exception)
                {
                }
            }
            return "";
        }

        public static string FamilyNameOf(Element element)
        {
            if (element == null) return "";
            var type = element as ElementType;
            if (type != null)
            {
                try
                {
                    string name = TextOrBlank(type.FamilyName);
                    if (name.Length > 0) return name;
                }
                catch (Exception)
                {
                }
            }
            var symbol = element as FamilySymbol;
            if (symbol != null)
            {
                try
                {
                    string name = TypeNameOf(symbol.Family);
                    if (name.Length > 0) return name;
                }
                catch (Exception)
                {
                }
            }
            foreach (BuiltInParameter builtin in new[] { BuiltInParameter.SYMBOL_FAMILY_NAME_PARAM, BuiltInParameter.ALL_MODEL_FAMILY_NAME })
            {
                try
                {
                    Parameter param = element.get_Parameter(builtin);
                    if (param == null) continue;
                    string name = TextOrBlank(param.AsString());
                    if (name.Length > 0) return name;
                }
                catch (Exception)
                {
                }
            }
            return "";
        }

        private static string BuiltinName(Element elementType, string name, Document doc)
        {
            if (name == "Type Name") return TypeNameOf(elementType);
            if (name == "Family Name") return FamilyNameOf(elementType);
            if (name == WorksetKey)
            {
                string w = WorksetOf(elementType, doc);
                return w.Length > 0 ? w : null;
            }
            return null;
        }

        private static bool BindingCovers(Binding binding, HashSet<long> wanted)
        {
            var element = binding as ElementBinding;
            if (element == null || element.Categories == null) return true;
            try
            {
                foreach (Category category in element.Categories)
                    if (wanted.Contains(Eid(category.Id))) return true;
            }
            catch (Exception)
            {
                return true;
            }
            return false;
        }

        public static List<string> ParameterNames(Document doc, IEnumerable<Element> typeElements, IEnumerable<Element> sampleInstances, ICollection<long> categoryIds)
        {
            var names = new HashSet<string> { "Type Name", "Family Name" };
            try
            {
                if (doc.IsWorkshared) names.Add(WorksetKey);
            }
            catch (Exception)
            {
            }
            HashSet<long> wanted = categoryIds != null && categoryIds.Count > 0 ? new HashSet<long>(categoryIds) : null;
            try
            {
                DefinitionBindingMapIterator iterator = doc.ParameterBindings.ForwardIterator();
                iterator.Reset();
                while (iterator.MoveNext())
                {
                    try
                    {
                        Definition definition = iterator.Key;
                        if (definition == null || string.IsNullOrEmpty(definition.Name)) continue;
                        if (wanted != null && !BindingCovers(iterator.Current as Binding, wanted)) continue;
                        names.Add(definition.Name);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            foreach (Element element in typeElements.Take(2000).Concat(sampleInstances.Take(2000)))
            {
                try
                {
                    foreach (Parameter param in element.Parameters)
                    {
                        try
                        {
                            if (param.Definition != null && !string.IsNullOrEmpty(param.Definition.Name)) names.Add(param.Definition.Name);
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
            return names.OrderBy(n => n, FvCore.Natural).ToList();
        }

        // ---------------- the read

        /// <summary>(count in the active view only, keep types with nothing placed).</summary>
        public static void ScopeRules(string scope, out bool viewOnly, out bool includeUnused)
        {
            viewOnly = scope == ScopeView;
            includeUnused = scope == ScopeAll;
        }

        public static FvReadResult Read(Document doc, View view, string scope, ICollection<long> wantedCategoryIds, IList<string> columns, bool includeSystem,
                                        bool includeAnnotation, bool ignoreNested, long phaseId, string phaseMode, Action<double, string> progress = null)
        {
            columns = columns ?? new List<string>();
            bool viewOnly, includeUnused;
            ScopeRules(scope, out viewOnly, out includeUnused);
            if (!viewOnly) view = null;
            // the categories and phases are listed by their own job ("lists"): listing them again here walked every type twice
            var result = new FvReadResult();
            if (viewOnly && view == null)
            {
                result.Notes.Add("There is no active view to read, so nothing could be counted.");
                return result;
            }
            Dictionary<long, int> order = PhaseSequenceMap(doc);
            HashSet<long> wanted = wantedCategoryIds != null && wantedCategoryIds.Count > 0 ? new HashSet<long>(wantedCategoryIds) : null;
            if (progress != null) progress(0.0, "Reading types");

            var families = new Dictionary<string, FvRow>();
            var familyOrder = new List<FvRow>();
            var typeRows = new Dictionary<long, FvRow>();
            var typeElements = new List<Element>();
            var disciplines = new Dictionary<long, string>();
            foreach (Element element in new FilteredElementCollector(doc).WhereElementIsElementType())
            {
                if (!(element is ElementType)) continue;
                bool loadable = element is FamilySymbol;
                if (!loadable && !includeSystem) continue;
                Category cat = CategoryOf(element);
                if (cat == null) continue;
                string catName;
                try
                {
                    catName = cat.Name;
                }
                catch (Exception)
                {
                    continue;
                }
                if (string.IsNullOrEmpty(catName)) continue;
                if (IsAnnotation(cat) && !includeAnnotation) continue;
                long catKey = Eid(cat.Id);
                if (wanted != null && !wanted.Contains(catKey)) continue;
                string discipline;
                if (!disciplines.TryGetValue(catKey, out discipline)) disciplines[catKey] = discipline = DisciplineOf(cat);
                string famName = FamilyNameOf(element);
                long famId = 0;
                if (loadable)
                {
                    try
                    {
                        Family family = ((FamilySymbol)element).Family;
                        if (family != null) famId = Eid(family.Id);
                    }
                    catch (Exception)
                    {
                    }
                }
                if (famName.Length == 0) famName = !loadable ? catName : "(no family name)";
                string groupKey = catKey + "\u0001" + famName + "\u0001" + famId + "\u0001" + !loadable;
                FvRow parent;
                if (!families.TryGetValue(groupKey, out parent))
                {
                    parent = new FvRow(FamilyRow) { FamilyName = famName, FamilyId = famId, Category = catName, CategoryId = catKey, IsSystem = !loadable, Discipline = discipline };
                    families[groupKey] = parent;
                    familyOrder.Add(parent);
                }
                var row = new FvRow(TypeRow)
                {
                    FamilyName = famName, FamilyId = famId, Category = catName, CategoryId = catKey, IsSystem = !loadable, TypeId = Eid(element.Id),
                    TypeName = TypeNameOf(element), Discipline = discipline,
                };
                if (row.TypeName.Length == 0)
                {
                    row.TypeName = famName.Length > 0 ? famName : "type " + row.TypeId;
                    row.Note = "Revit would not give up a name for this type.";
                }
                row.Parent = parent;
                parent.Children.Add(row);
                typeRows[row.TypeId] = row;
                typeElements.Add(element);
                foreach (string name in columns)
                {
                    string value = BuiltinName(element, name, doc) ?? ReadParam(element, name, doc);
                    if (value == null) continue;
                    row.Values[name] = value;
                    if (name != WorksetKey) result.TypeLevel.Add(name);
                }
            }
            result.TypeIds = typeRows;

            if (progress != null) progress(0.35, "Counting elements");
            FilteredElementCollector instances = (view != null ? new FilteredElementCollector(doc, view.Id) : new FilteredElementCollector(doc)).WhereElementIsNotElementType();
            var pending = new Dictionary<long, Dictionary<string, List<string>>>();
            int counted = 0, noPhase = 0, lookedAt = 0, noTypeMatch = 0, nestedOut = 0, phasedOut = 0, inScopeSeen = 0, inScopeNoMatch = 0;
            var paramSample = new List<Element>();
            var byCategory = new Dictionary<string, int>();
            // counted by category id, and each category named once: asking every element for its category's name was most of this loop
            var countById = new Dictionary<long, int>();
            var nameById = new Dictionary<long, string>();
            foreach (Element element in instances)
            {
                lookedAt++;
                Category category = CategoryOf(element);
                long catId = category == null ? 0 : Eid(category.Id);
                bool inScope = wanted == null || wanted.Contains(catId);
                if (inScope)
                {
                    inScopeSeen++;
                    int n;
                    if (!countById.TryGetValue(catId, out n))
                    {
                        string name = "";
                        try
                        {
                            if (category != null) name = category.Name ?? "";
                        }
                        catch (Exception)
                        {
                        }
                        nameById[catId] = name.Length == 0 ? "(no category)" : name;
                    }
                    countById[catId] = n + 1;
                }
                long typeId;
                try
                {
                    typeId = Eid(element.GetTypeId());
                }
                catch (Exception)
                {
                    noTypeMatch++;
                    if (inScope) inScopeNoMatch++;
                    continue;
                }
                FvRow row;
                if (!typeRows.TryGetValue(typeId, out row))
                {
                    noTypeMatch++;
                    if (inScope) inScopeNoMatch++;
                    continue;
                }
                var instance = element as FamilyInstance;
                if (ignoreNested && instance != null)
                {
                    try
                    {
                        if (instance.SuperComponent != null)
                        {
                            nestedOut++;
                            continue;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
                if (phaseId != 0 && !PhaseKeeps(element, phaseId, phaseMode, order))
                {
                    if (PhaseOf(element, BuiltInParameter.PHASE_CREATED) == null) noPhase++;
                    phasedOut++;
                    continue;
                }
                row.Count++;
                counted++;
                if (paramSample.Count < 600) paramSample.Add(element);
                foreach (string name in columns)
                {
                    if (row.Values.ContainsKey(name)) continue;
                    Dictionary<string, List<string>> byName;
                    if (!pending.TryGetValue(typeId, out byName)) pending[typeId] = byName = new Dictionary<string, List<string>>();
                    List<string> seen;
                    if (!byName.TryGetValue(name, out seen)) byName[name] = seen = new List<string>();
                    if (seen.Count > 1) continue;
                    string value = BuiltinName(element, name, doc) ?? ReadParam(element, name, doc);
                    if (value == null) continue;
                    if (!seen.Contains(value)) seen.Add(value);
                }
            }
            result.InstanceTotal = counted;
            result.NoPhase = noPhase;
            result.TypesFound = typeRows.Count;
            result.InstancesSeen = lookedAt;
            result.NoTypeMatch = noTypeMatch;
            result.NestedOut = nestedOut;
            result.PhasedOut = phasedOut;
            result.InScopeSeen = inScopeSeen;
            result.InScopeNoMatch = inScopeNoMatch;
            foreach (var pair in countById)
            {
                int n;
                byCategory.TryGetValue(nameById[pair.Key], out n);
                byCategory[nameById[pair.Key]] = n + pair.Value;
            }
            result.ByCategory = byCategory;

            if (typeRows.Count > 0 && counted == 0)
            {
                string where = view != null ? "the active view" : "this project";
                if (lookedAt == 0)
                    result.Notes.Add("Revit returned no elements at all for " + where + ". " + typeRows.Count + " types were read.");
                else if (inScopeSeen == 0)
                    result.Notes.Add("None of the " + lookedAt + " elements in " + where + " are in the categories you have ticked. Nothing of those categories is placed there.");
                else if (inScopeNoMatch >= inScopeSeen)
                    result.Notes.Add("All " + inScopeSeen + " elements of those categories in " + where + " belong to types that were not read. That is a bug - please send a debug report.");
                else if (phasedOut > 0)
                    result.Notes.Add(phasedOut + " elements were left out by the phase filter and nothing was left. Set the phase to every phase.");
                else if (nestedOut > 0)
                    result.Notes.Add(nestedOut + " elements are nested inside another family and nothing was left. Turn off \"ignore nested\" in Settings.");
                else
                    result.Notes.Add("No placed elements were found in " + where + " for any of the " + typeRows.Count + " types read.");
            }

            foreach (var pair in pending)
            {
                FvRow row;
                if (!typeRows.TryGetValue(pair.Key, out row)) continue;
                foreach (var entry in pair.Value)
                {
                    if (entry.Value.Count == 1) row.Values[entry.Key] = entry.Value[0];
                    else if (entry.Value.Count > 1) row.Values[entry.Key] = FvCore.Varies;
                }
            }

            if (progress != null) progress(0.8, "Grouping");
            var parents = new List<FvRow>();
            foreach (FvRow parent in familyOrder)
            {
                List<FvRow> kept = includeUnused ? parent.Children : parent.Children.Where(c => c.Count > 0).ToList();
                if (kept.Count == 0) continue;
                parent.Children = kept.OrderBy(c => c.TypeName, FvCore.Natural).ToList();
                parent.Count = parent.Children.Sum(c => c.Count);
                parent.PreviewId = parent.Children[0].TypeId;
                foreach (string name in columns)
                    parent.Values[name] = FvCore.Agree(parent.Children.Select(c =>
                    {
                        string v;
                        return c.Values.TryGetValue(name, out v) ? v : null;
                    }));
                parents.Add(parent);
            }
            result.Families = parents.OrderBy(p => p.Category, FvCore.Natural).ThenBy(p => p.FamilyName, FvCore.Natural).ToList();
            var shownIds = new HashSet<long>(parents.Select(p => p.CategoryId));
            result.ParamNames = ParameterNames(doc, typeElements, paramSample, shownIds);
            if (progress != null) progress(1.0, "Done");
            return result;
        }

        /// <summary>The families in order, with their types under them and, where a type is open, its instances under those.</summary>
        public static List<FvRow> Flatten(IEnumerable<FvRow> families, int depth = 0)
        {
            var rows = new List<FvRow>();
            foreach (FvRow parent in families)
            {
                parent.Depth = depth;
                rows.Add(parent);
                if (!parent.Open) continue;
                foreach (FvRow child in parent.Children)
                {
                    child.Depth = depth + 1;
                    rows.Add(child);
                    if (child.Kind != TypeRow || !child.Open) continue;
                    foreach (FvRow under in child.Instances)
                    {
                        under.Depth = depth + 2;
                        rows.Add(under);
                        if (under.Kind != GroupRow || !under.Open) continue;
                        foreach (FvRow element in under.Children)
                        {
                            element.Depth = depth + 3;
                            rows.Add(element);
                        }
                    }
                }
            }
            return rows;
        }

        public static List<FvRow> SortInstances(IEnumerable<FvRow> instances, string key, int direction = 1)
        {
            List<FvRow> rows;
            if (string.IsNullOrEmpty(key) || key == KeyName) rows = instances.OrderBy(r => r.Label, FvCore.Natural).ToList();
            else rows = instances.OrderBy(r => r.Cell(key) ?? "", FvCore.Natural).ThenBy(r => r.Label, FvCore.Natural).ToList();
            if (direction < 0) rows.Reverse();
            return rows;
        }

        public static List<FvRow> GroupInstances(List<FvRow> instances, string key)
        {
            if (string.IsNullOrEmpty(key)) return new List<FvRow>(instances);
            var order = new List<string>();
            var buckets = new Dictionary<string, List<FvRow>>();
            foreach (FvRow row in instances)
            {
                string value = (row.Cell(key) ?? "").Trim();
                List<FvRow> list;
                if (!buckets.TryGetValue(value, out list))
                {
                    buckets[value] = list = new List<FvRow>();
                    order.Add(value);
                }
                list.Add(row);
            }
            var made = new List<FvRow>();
            foreach (string value in order.OrderBy(v => v, FvCore.Natural))
            {
                var heading = new FvRow(GroupRow)
                {
                    GroupKey = value.Length > 0 ? value : "(blank)",
                    FamilyName = instances.Count > 0 ? instances[0].FamilyName : "",
                    TypeName = instances.Count > 0 ? instances[0].TypeName : "",
                    Category = instances.Count > 0 ? instances[0].Category : "",
                    Count = buckets[value].Count,
                    Children = buckets[value],
                    Open = true,
                };
                foreach (FvRow row in buckets[value]) row.Parent = heading;
                made.Add(heading);
            }
            return made;
        }

        /// <summary>One row per placed element, for the types asked for. Returns how many were read (capped).</summary>
        public static Dictionary<long, List<FvRow>> ReadInstances(Document doc, IEnumerable<long> typeIds, IList<string> columns, View view, bool ignoreNested,
                                                                long phaseId, string phaseMode, int cap, out int seen)
        {
            columns = columns ?? new List<string>();
            var wanted = new HashSet<long>(typeIds ?? Array.Empty<long>());
            var found = wanted.ToDictionary(v => v, v => new List<FvRow>());
            seen = 0;
            if (wanted.Count == 0) return found;
            Dictionary<long, int> order = PhaseSequenceMap(doc);
            FilteredElementCollector collector = (view != null ? new FilteredElementCollector(doc, view.Id) : new FilteredElementCollector(doc)).WhereElementIsNotElementType();
            foreach (Element element in collector)
            {
                long typeId;
                try
                {
                    typeId = Eid(element.GetTypeId());
                }
                catch (Exception)
                {
                    continue;
                }
                if (!wanted.Contains(typeId)) continue;
                var instance = element as FamilyInstance;
                if (ignoreNested && instance != null)
                {
                    try
                    {
                        if (instance.SuperComponent != null) continue;
                    }
                    catch (Exception)
                    {
                    }
                }
                if (phaseId != 0 && !PhaseKeeps(element, phaseId, phaseMode, order)) continue;
                if (seen >= cap) break;
                seen++;
                var row = new FvRow(InstanceRow)
                {
                    ElementId = Eid(element.Id), TypeId = typeId, Mark = TextOrBlank(ReadParam(element, "Mark", doc)), Category = CategoryName(element),
                    CategoryId = CategoryId(element),
                };
                foreach (string name in columns)
                {
                    string value = ReadParam(element, name, doc);
                    if (value == null && name == WorksetKey) value = WorksetOf(element, doc);
                    if (value != null) row.Values[name] = value;
                }
                found[typeId].Add(row);
            }
            foreach (long typeId in found.Keys.ToList()) found[typeId] = found[typeId].OrderBy(r => r.Label, FvCore.Natural).ToList();
            return found;
        }

        // ---------------- writing (the caller owns the transaction; every write is read back)

        public static bool RenameElement(Element element, string wanted, out string message)
        {
            message = "";
            if (element == null)
            {
                message = "the element could not be found";
                return false;
            }
            wanted = (wanted ?? "").Trim();
            if (wanted.Length == 0)
            {
                message = "a name cannot be blank";
                return false;
            }
            try
            {
                element.Name = wanted;
            }
            catch (Exception)
            {
            }
            if (TypeNameOf(element) == wanted) return true;
            message = "Revit would not take the name (it is usually already used)";
            return false;
        }

        private static bool Writable(Parameter param)
        {
            if (param == null) return false;
            try
            {
                return !param.IsReadOnly;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static List<Parameter> AllParams(Element element, string name)
        {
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
                Parameter one = element.LookupParameter(name);
                if (one != null) found.Add(one);
            }
            catch (Exception)
            {
            }
            return found;
        }

        /// <summary>Set a parameter from typed text, and read it back.</summary>
        public static bool SetParam(Element element, string name, string text, Document doc, out string message)
        {
            message = "";
            if (element == null)
            {
                message = "the element could not be found";
                return false;
            }
            List<Parameter> all = AllParams(element, name);
            List<Parameter> parameters = all.Where(Writable).ToList();
            if (parameters.Count == 0)
            {
                message = all.Count > 0 ? "that parameter is read-only here" : "this element does not carry that parameter";
                return false;
            }
            string wanted = text ?? "";
            string problem = "";
            foreach (Parameter param in parameters)
            {
                try
                {
                    switch (param.StorageType)
                    {
                        case StorageType.String:
                            param.Set(wanted);
                            break;
                        case StorageType.Integer:
                            param.Set(AsInt(wanted));
                            break;
                        case StorageType.Double:
                            if (!param.SetValueString(wanted)) param.Set(double.Parse(wanted, CultureInfo.InvariantCulture));
                            break;
                        case StorageType.ElementId:
                            param.Set(RevitCompat.Id(AsInt(wanted)));
                            break;
                        default:
                            param.Set(wanted);
                            break;
                    }
                }
                catch (Exception)
                {
                    try
                    {
                        if (!param.SetValueString(wanted)) problem = "Revit would not take that value";
                    }
                    catch (Exception)
                    {
                        problem = "Revit would not take that value";
                    }
                }
            }
            string back = ReadParam(element, name, doc);
            if (SameValue(back, wanted)) return true;
            message = problem.Length > 0 ? problem : "it read back as \"" + (back ?? "") + "\"";
            return false;
        }

        private static int AsInt(string text)
        {
            string cleaned = (text ?? "").Trim().ToLowerInvariant();
            if (cleaned == "yes" || cleaned == "true" || cleaned == "on") return 1;
            if (cleaned == "no" || cleaned == "false" || cleaned == "off" || cleaned == "") return 0;
            return (int)double.Parse(cleaned, CultureInfo.InvariantCulture);
        }

        private static readonly Regex FirstNumber = new Regex(@"-?\d+(\.\d+)?");

        public static bool SameValue(string got, string wanted)
        {
            string left = (got ?? "").Trim(), right = (wanted ?? "").Trim();
            if (left == right) return true;
            Match a = FirstNumber.Match(left), b = FirstNumber.Match(right);
            if (!a.Success || !b.Success) return false;
            return Math.Abs(double.Parse(a.Value, CultureInfo.InvariantCulture) - double.Parse(b.Value, CultureInfo.InvariantCulture)) < 1e-6;
        }

        /// <summary>Every instance of a set of types, found in ONE pass of the model, built on the first lookup.</summary>
        public sealed class InstanceIndex
        {
            private readonly Document doc;
            private readonly HashSet<long> wanted;
            private Dictionary<long, List<Element>> found;

            public InstanceIndex(Document doc, IEnumerable<long> typeIds)
            {
                this.doc = doc;
                wanted = new HashSet<long>(typeIds);
            }

            public List<Element> Of(long typeId)
            {
                if (found == null) Build();
                List<Element> list;
                return found.TryGetValue(typeId, out list) ? list : new List<Element>();
            }

            private void Build()
            {
                found = wanted.ToDictionary(v => v, v => new List<Element>());
                if (wanted.Count == 0) return;
                foreach (Element element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                {
                    long typeId;
                    try
                    {
                        typeId = Eid(element.GetTypeId());
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    if (wanted.Contains(typeId)) found[typeId].Add(element);
                }
            }
        }

        public static List<ElementId> InstanceIds(Document doc, IEnumerable<long> typeIds, View view, bool ignoreNested, long phaseId, string phaseMode)
        {
            var wanted = new HashSet<long>(typeIds);
            var found = new List<ElementId>();
            if (wanted.Count == 0) return found;
            Dictionary<long, int> order = PhaseSequenceMap(doc);
            FilteredElementCollector collector = (view != null ? new FilteredElementCollector(doc, view.Id) : new FilteredElementCollector(doc)).WhereElementIsNotElementType();
            foreach (Element element in collector)
            {
                long typeId;
                try
                {
                    typeId = Eid(element.GetTypeId());
                }
                catch (Exception)
                {
                    continue;
                }
                if (!wanted.Contains(typeId)) continue;
                var instance = element as FamilyInstance;
                if (ignoreNested && instance != null)
                {
                    try
                    {
                        if (instance.SuperComponent != null) continue;
                    }
                    catch (Exception)
                    {
                    }
                }
                if (phaseId != 0 && !PhaseKeeps(element, phaseId, phaseMode, order)) continue;
                found.Add(element.Id);
            }
            return found;
        }
    }
}
