using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

using static RevoBIM.Tools.StyleManager.SmCore;

namespace RevoBIM.Tools.StyleManager
{
    /// <summary>Resolves parameter names, storage types and display units, with caching.</summary>
    public sealed class ParamResolver
    {
        public readonly Document Doc;
        private readonly Dictionary<long, string> _names = new Dictionary<long, string>();
        private readonly Dictionary<long, Tuple<string, ForgeTypeId>> _kinds = new Dictionary<long, Tuple<string, ForgeTypeId>>();

        public ParamResolver(Document doc)
        {
            Doc = doc;
        }

        public string Name(ElementId pid)
        {
            long key = Eid(pid);
            string label;
            if (_names.TryGetValue(key, out label)) return label;
            label = "Parameter " + key;
            try
            {
                if (key < 0)
                {
                    label = LabelUtils.GetLabelFor((BuiltInParameter)(int)key);
                }
                else
                {
                    Element el = Doc.GetElement(pid);
                    if (el != null) label = el.Name;
                }
            }
            catch (Exception)
            {
            }
            _names[key] = label;
            return label;
        }

        /// <summary>(storage kind, unit): kind is string, double, int, elementid or null.</summary>
        public Tuple<string, ForgeTypeId> Kind(ElementId pid, IList<ElementId> catIds)
        {
            long key = Eid(pid);
            Tuple<string, ForgeTypeId> hit;
            if (_kinds.TryGetValue(key, out hit)) return hit;
            string kind = null;
            ForgeTypeId unit = null;
            ForgeTypeId spec = null;
            try
            {
                var el = Doc.GetElement(pid) as ParameterElement;
                if (el != null)
                {
                    spec = el.GetDefinition().GetDataType();
                    kind = KindFromSpec(spec);
                }
            }
            catch (Exception)
            {
            }
            if (kind == null)
            {
                Parameter param = SampleParameter(pid, catIds);
                if (param != null)
                {
                    try
                    {
                        switch (param.StorageType)
                        {
                            case StorageType.String: kind = "string"; break;
                            case StorageType.Double: kind = "double"; break;
                            case StorageType.Integer: kind = "int"; break;
                            case StorageType.ElementId: kind = "elementid"; break;
                        }
                    }
                    catch (Exception)
                    {
                    }
                    try { spec = param.Definition.GetDataType(); } catch (Exception) { }
                }
            }
            if (spec != null)
            {
                try
                {
                    if (UnitUtils.IsMeasurableSpec(spec))
                        unit = Doc.GetUnits().GetFormatOptions(spec).GetUnitTypeId();
                }
                catch (Exception)
                {
                    unit = null;
                }
            }
            var result = Tuple.Create(kind, unit);
            _kinds[key] = result;
            return result;
        }

        private static string KindFromSpec(ForgeTypeId spec)
        {
            try
            {
                if (UnitUtils.IsMeasurableSpec(spec)) return "double";
            }
            catch (Exception)
            {
            }
            try
            {
                if (spec == SpecTypeId.String.Text || spec == SpecTypeId.String.MultilineText) return "string";
                if (spec == SpecTypeId.Boolean.YesNo) return "int";
                if (spec == SpecTypeId.Int.Integer) return "int";
                if (spec == SpecTypeId.Reference.Material) return "elementid";
            }
            catch (Exception)
            {
            }
            return null;
        }

        private Parameter SampleParameter(ElementId pid, IList<ElementId> catIds)
        {
            BuiltInParameter? bip = null;
            long key = Eid(pid);
            if (key < 0) bip = (BuiltInParameter)(int)key;
            foreach (ElementId cid in catIds ?? new List<ElementId>())
            {
                foreach (bool isType in new[] { false, true })
                {
                    Element el = null;
                    try
                    {
                        var col = new FilteredElementCollector(Doc).OfCategoryId(cid);
                        col = isType ? col.WhereElementIsElementType() : col.WhereElementIsNotElementType();
                        el = col.FirstElement();
                    }
                    catch (Exception)
                    {
                        el = null;
                    }
                    if (el == null) continue;
                    Parameter param = Lookup(el, bip, pid);
                    if (param == null)
                    {
                        try
                        {
                            Element tp = Doc.GetElement(el.GetTypeId());
                            if (tp != null) param = Lookup(tp, bip, pid);
                        }
                        catch (Exception)
                        {
                        }
                    }
                    if (param != null) return param;
                }
            }
            return null;
        }

        private static Parameter Lookup(Element el, BuiltInParameter? bip, ElementId pid)
        {
            try
            {
                if (bip != null) return el.get_Parameter(bip.Value);
                foreach (Parameter p in el.Parameters)
                    if (p.Id == pid) return p;
            }
            catch (Exception)
            {
            }
            return null;
        }

        public string ToDisplay(double value, ForgeTypeId unit)
        {
            if (unit == null) return FmtNum(value);
            try { return FmtNum(UnitUtils.ConvertFromInternalUnits(value, unit)); }
            catch (Exception) { return FmtNum(value); }
        }
    }

    /// <summary>A pending new filter from an Excel import.</summary>
    public sealed class SmNewFilter
    {
        public string Name, Cats, Logic, Rules, Row;
    }

    /// <summary>View filters: reading, rules, Excel diff, merge and writing (the FILTER sections of script.py).</summary>
    public static class SmFilters
    {
        static readonly Dictionary<string, string> OpFromEvaluator = new Dictionary<string, string>
        {
            { "FilterStringEquals", "equals" },
            { "FilterStringContains", "contains" },
            { "FilterStringBeginsWith", "begins with" },
            { "FilterStringEndsWith", "ends with" },
            { "FilterStringGreater", ">" },
            { "FilterStringGreaterOrEqual", ">=" },
            { "FilterStringLess", "<" },
            { "FilterStringLessOrEqual", "<=" },
            { "FilterNumericEquals", "equals" },
            { "FilterNumericGreater", ">" },
            { "FilterNumericGreaterOrEqual", ">=" },
            { "FilterNumericLess", "<" },
            { "FilterNumericLessOrEqual", "<=" },
        };

        static readonly Dictionary<string, string> NegatedOp = new Dictionary<string, string>
        {
            { "equals", "not equals" },
            { "contains", "does not contain" },
            { "begins with", "does not begin with" },
            { "ends with", "does not end with" },
            { ">", "<=" },
            { ">=", "<" },
            { "<", ">=" },
            { "<=", ">" },
            { "has value", "has no value" },
        };

        /// <summary>Longest first so parsing is unambiguous.</summary>
        static readonly string[] ParseOps =
        {
            "does not begin with", "does not end with", "does not contain",
            "not equals", "has no value", "has value",
            "begins with", "ends with", "contains", "equals",
            ">=", "<=", "!=", ">", "<", "=",
        };

        public sealed class FilterState
        {
            public string Logic;
            public List<FilterRule> Rules = new List<FilterRule>();
            public bool Complex;
            public List<string> Other = new List<string>();
        }

        static bool IsCategoryOrClass(ElementFilter f)
        {
            return f is ElementMulticategoryFilter || f is ElementCategoryFilter || f is ElementClassFilter;
        }

        /// <summary>Flatten a Revit ElementFilter into a list of FilterRule objects.</summary>
        public static void ExtractElementFilter(ElementFilter ef, FilterState state, int depth = 0)
        {
            if (ef == null || depth > 6)
            {
                state.Complex = true;
                return;
            }
            try
            {
                var epf = ef as ElementParameterFilter;
                if (epf != null)
                {
                    try { if (epf.Inverted) state.Complex = true; } catch (Exception) { }
                    foreach (FilterRule rule in epf.GetRules()) state.Rules.Add(rule);
                    return;
                }
                if (ef is LogicalAndFilter || ef is LogicalOrFilter)
                {
                    string logic = ef is LogicalAndFilter ? "AND" : "OR";
                    var children = ((ElementLogicalFilter)ef).GetFilters().ToList();
                    var real = children.Where(c => !IsCategoryOrClass(c)).ToList();
                    if (real.Count > 1)
                    {
                        if (state.Logic == null) state.Logic = logic;
                        else if (state.Logic != logic) state.Complex = true;
                    }
                    foreach (ElementFilter child in real) ExtractElementFilter(child, state, depth + 1);
                    return;
                }
                if (IsCategoryOrClass(ef)) return;
            }
            catch (Exception)
            {
            }
            state.Complex = true;
            state.Other.Add(ef != null ? ef.GetType().Name : "None");
        }

        public sealed class RuleParts
        {
            public string Param, Op, Value;
            public bool Ok;
        }

        /// <summary>FilterRule to (param name, operator, value text, ok).</summary>
        public static RuleParts RuleToParts(FilterRule rule, ParamResolver resolver, IList<ElementId> catIds)
        {
            bool negate = false;
            var inverse = rule as FilterInverseRule;
            if (inverse != null)
            {
                try
                {
                    rule = inverse.GetInnerRule();
                    negate = true;
                }
                catch (Exception)
                {
                }
            }
            ElementId pid = null;
            try { pid = rule.GetRuleParameter(); } catch (Exception) { pid = null; }
            if (pid == null) return new RuleParts { Param = "?", Op = rule.GetType().Name, Value = "", Ok = false };

            string pname = resolver.Name(pid);
            string cls = rule.GetType().Name;
            string op = null;
            string value = "";
            try
            {
                // the evaluator sits on different rule classes across Revit releases: ask by name
                var getter = rule.GetType().GetMethod("GetEvaluator", Type.EmptyTypes);
                object evaluator = getter != null ? getter.Invoke(rule, null) : null;
                if (evaluator != null) OpFromEvaluator.TryGetValue(evaluator.GetType().Name, out op);
            }
            catch (Exception)
            {
                op = null;
            }
            if (op == null)
            {
                string low = cls.ToLowerInvariant();
                if (low.Contains("hasnovalue")) op = "has no value";
                else if (low.Contains("hasvalue")) op = "has value";
            }

            try
            {
                if (rule is FilterStringRule) value = S(((FilterStringRule)rule).RuleString);
                else if (rule is FilterDoubleRule)
                {
                    var ku = resolver.Kind(pid, catIds);
                    value = resolver.ToDisplay(((FilterDoubleRule)rule).RuleValue, ku.Item2);
                }
                else if (rule is FilterIntegerRule) value = FmtNum(((FilterIntegerRule)rule).RuleValue);
                else if (rule is FilterElementIdRule)
                {
                    ElementId rid = ((FilterElementIdRule)rule).RuleValue;
                    Element el = resolver.Doc.GetElement(rid);
                    string nm = "";
                    try { nm = el != null ? el.Name : ""; } catch (Exception) { nm = ""; }
                    value = !string.IsNullOrEmpty(nm) ? nm + " [" + Eid(rid) + "]" : "[" + Eid(rid) + "]";
                }
            }
            catch (Exception)
            {
                value = "";
            }

            if (op == null) return new RuleParts { Param = pname, Op = cls, Value = value, Ok = false };
            if (negate)
            {
                string neg;
                op = NegatedOp.TryGetValue(op, out neg) ? neg : "not " + op;
            }
            return new RuleParts { Param = pname, Op = op, Value = value, Ok = true };
        }

        public static string RuleText(RuleParts p)
        {
            if (p.Op == "has value" || p.Op == "has no value") return "[" + p.Param + "] " + p.Op;
            if (p.Value == "") return "[" + p.Param + "] " + p.Op + " \"\"";
            return "[" + p.Param + "] " + p.Op + " " + p.Value;
        }

        // ---------------------------------------------------------------- model reading
        /// <summary>True when the view's template controls its filters. Pass a cache when asking for many views.</summary>
        public static bool TemplateControlsFilters(Document doc, View view, Dictionary<long, bool> cache = null)
        {
            try
            {
                ElementId tid = view.ViewTemplateId;
                if (tid == null || tid == ElementId.InvalidElementId) return false;
                long key = Eid(tid);
                bool answer;
                if (cache != null && cache.TryGetValue(key, out answer)) return answer;
                answer = false;
                var tpl = doc.GetElement(tid) as View;
                if (tpl != null)
                {
                    var nonControlled = new HashSet<long>(tpl.GetNonControlledTemplateParameterIds().Select(Eid));
                    answer = !nonControlled.Contains((long)(int)BuiltInParameter.VIS_GRAPHICS_FILTERS);
                }
                if (cache != null) cache[key] = answer;
                return answer;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public sealed class Usage
        {
            public List<string> Views = new List<string>();
            public List<string> Templates = new List<string>();
            public List<string> Inherited = new List<string>();
        }

        public static Dictionary<long, Usage> GatherUsage(Document doc)
        {
            var usage = new Dictionary<long, Usage>();
            var templateCache = new Dictionary<long, bool>();
            foreach (View v in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(View))).OfType<View>())
            {
                try { if (!v.AreGraphicsOverridesAllowed()) continue; } catch (Exception) { continue; }
                List<ElementId> fids;
                try { fids = v.GetFilters().ToList(); } catch (Exception) { continue; }
                if (fids.Count == 0) continue;
                bool isTpl;
                try { isTpl = v.IsTemplate; } catch (Exception) { isTpl = false; }
                bool inherited = !isTpl && TemplateControlsFilters(doc, v, templateCache);
                string vname;
                try { vname = v.Name; } catch (Exception) { vname = "View " + Eid(v.Id); }
                foreach (ElementId fid in fids)
                {
                    long key = Eid(fid);
                    Usage rec;
                    if (!usage.TryGetValue(key, out rec))
                    {
                        rec = new Usage();
                        usage[key] = rec;
                    }
                    if (isTpl) rec.Templates.Add(vname);
                    else if (inherited) rec.Inherited.Add(vname);
                    else rec.Views.Add(vname);
                }
            }
            return usage;
        }

        /// <summary>Every filter in the project. Pass a previous usage map to skip the sweep of every view.</summary>
        public static List<SmRow> GatherFilters(Document doc, bool includeSelection, ref Dictionary<long, Usage> usage)
        {
            var resolver = new ParamResolver(doc);
            if (usage == null) usage = GatherUsage(doc);
            var rows = new List<SmRow>();

            foreach (ParameterFilterElement pfe in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)))
                         .OfType<ParameterFilterElement>())
            {
                long fid = Eid(pfe.Id);
                List<ElementId> catIds;
                try { catIds = pfe.GetCategories().ToList(); } catch (Exception) { catIds = new List<ElementId>(); }
                var catNames = new List<string>();
                foreach (ElementId cid in catIds)
                {
                    try
                    {
                        Category cat = Category.GetCategory(doc, cid);
                        catNames.Add(cat != null ? cat.Name : "Category " + Eid(cid));
                    }
                    catch (Exception)
                    {
                        catNames.Add("Category " + Eid(cid));
                    }
                }
                catNames.Sort(StringComparer.Ordinal);

                var state = new FilterState();
                try { ExtractElementFilter(pfe.GetElementFilter(), state); } catch (Exception) { state.Complex = true; }

                var ruleTexts = new List<string>();
                var normRules = new List<string>();
                foreach (FilterRule rule in state.Rules)
                {
                    RuleParts parts = RuleToParts(rule, resolver, catIds);
                    ruleTexts.Add(RuleText(parts));
                    if (!parts.Ok) state.Complex = true;
                    normRules.Add(parts.Param.Trim().ToLowerInvariant() + "|" + parts.Op.Trim().ToLowerInvariant() + "|" +
                                  S(parts.Value).Trim().ToLowerInvariant());
                }

                string logic = state.Logic ?? "AND";
                Usage rec;
                if (!usage.TryGetValue(fid, out rec)) rec = new Usage();

                string status;
                if (state.Complex) status = "Complex - read only";
                else if (ruleTexts.Count == 0) status = "No rules";
                else if (rec.Views.Count == 0 && rec.Templates.Count == 0) status = "Unused";
                else status = "OK";

                var sortedRules = normRules.OrderBy(x => x, StringComparer.Ordinal).ToList();
                string cats = string.Join(",", catNames.Select(c => c.ToLowerInvariant()));
                string signature = null;
                if (!state.Complex && ruleTexts.Count > 0)
                    signature = "RULES||" + cats + "||" + logic + "||" + string.Join(";", sortedRules);

                var row = new SmRow
                {
                    Id = fid,
                    Name = S(pfe.Name),
                    Kind = "Rules",
                    Complex = state.Complex,
                    Signature = signature,
                    Status = status,
                    Usage = null,
                    Dup = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        { "Categories", cats },
                        { "Logic", logic.ToLowerInvariant() },
                        { "Rules", string.Join(";", sortedRules) },
                    },
                };
                row.X["cat_names"] = catNames;
                row.X["cat_ids"] = catIds.Select(Eid).ToList();
                row.X["logic"] = logic;
                row.X["rule_texts"] = ruleTexts;
                row.X["views"] = rec.Views;
                row.X["templates"] = rec.Templates;
                row.X["inherited"] = rec.Inherited;
                rows.Add(row);
            }

            if (includeSelection)
            {
                foreach (SelectionFilterElement sfe in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(SelectionFilterElement)))
                             .OfType<SelectionFilterElement>())
                {
                    long fid = Eid(sfe.Id);
                    int count;
                    try { count = sfe.GetElementIds().Count; } catch (Exception) { count = 0; }
                    Usage rec;
                    if (!usage.TryGetValue(fid, out rec)) rec = new Usage();
                    var row = new SmRow
                    {
                        Id = fid,
                        Name = S(sfe.Name),
                        Kind = "Selection",
                        Complex = true,
                        Signature = null,
                        Status = "Selection - read only",
                        Usage = null,
                    };
                    row.X["cat_names"] = new List<string>();
                    row.X["cat_ids"] = new List<long>();
                    row.X["logic"] = "";
                    row.X["rule_texts"] = new List<string> { "(selection filter - " + count + " element(s))" };
                    row.X["views"] = rec.Views;
                    row.X["templates"] = rec.Templates;
                    row.X["inherited"] = rec.Inherited;
                    rows.Add(row);
                }
            }
            return rows.OrderBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static List<string> CatNames(SmRow row) { return row.Get("cat_names", new List<string>()); }
        public static List<long> CatIds(SmRow row) { return row.Get("cat_ids", new List<long>()); }
        public static List<string> RuleTexts(SmRow row) { return row.Get("rule_texts", new List<string>()); }
        public static string Logic(SmRow row) { return row.Get("logic", ""); }

        // ---------------------------------------------------------------- rule parsing and construction
        /// <summary>'[Param] operator value' to (param name, operator, value), or null.</summary>
        public static Tuple<string, string, string> ParseRuleLine(string line)
        {
            line = S(line).Trim();
            if (line.Length == 0) return null;
            Match m = Regex.Match(line, @"^\s*\[(?<p>[^\]]+)\]\s*(?<rest>.*)$");
            if (!m.Success) return null;
            string pname = m.Groups["p"].Value.Trim();
            string rest = m.Groups["rest"].Value.Trim();
            string low = rest.ToLowerInvariant();
            foreach (string op in ParseOps)
            {
                if (!low.StartsWith(op, StringComparison.Ordinal)) continue;
                string value = rest.Substring(op.Length).Trim();
                if (value.Length >= 2 && value.StartsWith("\"") && value.EndsWith("\"")) value = value.Substring(1, value.Length - 2);
                string name = op == "=" ? "equals" : op == "!=" ? "not equals" : op;
                return Tuple.Create(pname, name, value);
            }
            return null;
        }

        public static Dictionary<string, ElementId> BuildCategoryMap(Document doc)
        {
            var lookup = new Dictionary<string, ElementId>(StringComparer.Ordinal);
            try
            {
                foreach (ElementId cid in ParameterFilterUtilities.GetAllFilterableCategories())
                {
                    try
                    {
                        Category cat = Category.GetCategory(doc, cid);
                        if (cat != null) lookup[cat.Name.Trim().ToLowerInvariant()] = cid;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return lookup;
        }

        public static Dictionary<string, ElementId> BuildParamMap(Document doc, IList<ElementId> catIds, ParamResolver resolver)
        {
            var lookup = new Dictionary<string, ElementId>(StringComparer.Ordinal);
            try
            {
                foreach (ElementId pid in ParameterFilterUtilities.GetFilterableParametersInCommon(doc, catIds.ToList()))
                    lookup[resolver.Name(pid).Trim().ToLowerInvariant()] = pid;
            }
            catch (Exception)
            {
            }
            return lookup;
        }

        public static FilterRule MakeFilterRule(ElementId pid, string op, string value, string kind, ForgeTypeId unit, Document doc)
        {
            op = op.Trim().ToLowerInvariant();
            if (op == "has value") return ParameterFilterRuleFactory.CreateHasValueParameterRule(pid);
            if (op == "has no value") return ParameterFilterRuleFactory.CreateHasNoValueParameterRule(pid);

            if (kind == null)
            {
                double probe;
                kind = TryNum(value, out probe) ? "double" : "string";
            }

            if (kind == "string")
            {
                string v = S(value);
                switch (op)
                {
                    case "equals": return ParameterFilterRuleFactory.CreateEqualsRule(pid, v);
                    case "not equals": return ParameterFilterRuleFactory.CreateNotEqualsRule(pid, v);
                    case "contains": return ParameterFilterRuleFactory.CreateContainsRule(pid, v);
                    case "does not contain": return ParameterFilterRuleFactory.CreateNotContainsRule(pid, v);
                    case "begins with": return ParameterFilterRuleFactory.CreateBeginsWithRule(pid, v);
                    case "does not begin with": return ParameterFilterRuleFactory.CreateNotBeginsWithRule(pid, v);
                    case "ends with": return ParameterFilterRuleFactory.CreateEndsWithRule(pid, v);
                    case "does not end with": return ParameterFilterRuleFactory.CreateNotEndsWithRule(pid, v);
                    case ">": return ParameterFilterRuleFactory.CreateGreaterRule(pid, v);
                    case ">=": return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(pid, v);
                    case "<": return ParameterFilterRuleFactory.CreateLessRule(pid, v);
                    case "<=": return ParameterFilterRuleFactory.CreateLessOrEqualRule(pid, v);
                }
                throw new Exception("operator \"" + op + "\" is not valid for a text parameter");
            }

            if (kind == "elementid")
            {
                ElementId eid = null;
                Match m = Regex.Match(value, @"\[(\d+)\]\s*$");
                if (m.Success)
                {
                    eid = Id(long.Parse(m.Groups[1].Value, Inv));
                }
                else
                {
                    string name = value.Trim();
                    foreach (Element el in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                    {
                        try
                        {
                            if (el.Name == name)
                            {
                                eid = el.Id;
                                break;
                            }
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                if (eid == null) throw new Exception("could not resolve element value \"" + value + "\"");
                switch (op)
                {
                    case "equals": return ParameterFilterRuleFactory.CreateEqualsRule(pid, eid);
                    case "not equals": return ParameterFilterRuleFactory.CreateNotEqualsRule(pid, eid);
                    case ">": return ParameterFilterRuleFactory.CreateGreaterRule(pid, eid);
                    case ">=": return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(pid, eid);
                    case "<": return ParameterFilterRuleFactory.CreateLessRule(pid, eid);
                    case "<=": return ParameterFilterRuleFactory.CreateLessOrEqualRule(pid, eid);
                }
                throw new Exception("operator \"" + op + "\" is not valid for an element parameter");
            }

            if (kind == "int")
            {
                string low = value.Trim().ToLowerInvariant();
                int ival;
                if (low == "yes" || low == "true") ival = 1;
                else if (low == "no" || low == "false") ival = 0;
                else ival = RoundInt(Float(value));
                switch (op)
                {
                    case "equals": return ParameterFilterRuleFactory.CreateEqualsRule(pid, ival);
                    case "not equals": return ParameterFilterRuleFactory.CreateNotEqualsRule(pid, ival);
                    case ">": return ParameterFilterRuleFactory.CreateGreaterRule(pid, ival);
                    case ">=": return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(pid, ival);
                    case "<": return ParameterFilterRuleFactory.CreateLessRule(pid, ival);
                    case "<=": return ParameterFilterRuleFactory.CreateLessOrEqualRule(pid, ival);
                }
                throw new Exception("operator \"" + op + "\" is not valid for an integer parameter");
            }

            double d = unit == null ? Float(value) : UnitUtils.ConvertToInternalUnits(Float(value), unit);
            const double eps = 1e-06;
            switch (op)
            {
                case "equals": return ParameterFilterRuleFactory.CreateEqualsRule(pid, d, eps);
                case "not equals": return ParameterFilterRuleFactory.CreateNotEqualsRule(pid, d, eps);
                case ">": return ParameterFilterRuleFactory.CreateGreaterRule(pid, d, eps);
                case ">=": return ParameterFilterRuleFactory.CreateGreaterOrEqualRule(pid, d, eps);
                case "<": return ParameterFilterRuleFactory.CreateLessRule(pid, d, eps);
                case "<=": return ParameterFilterRuleFactory.CreateLessOrEqualRule(pid, d, eps);
            }
            throw new Exception("operator \"" + op + "\" is not valid for a numeric parameter");
        }

        public static ElementFilter BuildElementFilter(IList<FilterRule> rules, string logic)
        {
            if ((logic ?? "").Trim().ToUpperInvariant() == "OR" && rules.Count > 1)
            {
                var filters = new List<ElementFilter>();
                foreach (FilterRule r in rules) filters.Add(new ElementParameterFilter(new List<FilterRule> { r }));
                return new LogicalOrFilter(filters);
            }
            return new ElementParameterFilter(rules.ToList());
        }

        public static List<string> NormaliseRuleLines(IEnumerable<string> lines)
        {
            var outList = new List<string>();
            foreach (string line in lines)
            {
                string text = Regex.Replace(S(line).Trim(), @"\s+", " ");
                if (text.Length > 0) outList.Add(text.ToLowerInvariant());
            }
            outList.Sort(StringComparer.Ordinal);
            return outList;
        }

        /// <summary>
        /// Compare a workbook against the in-memory snapshot. Nothing is written: this only works out what would change.
        /// </summary>
        public static List<string> DiffExcelRecords(List<Dictionary<string, string>> records, IList<SmRow> rows,
                                                    Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            var lines = new List<string>();
            int ignored = 0;
            int matched = 0;
            var byId = ById(rows);
            Func<Dictionary<string, string>, string, string> get = (rec, k) =>
            {
                string v;
                return rec.TryGetValue(k, out v) ? v ?? "" : "";
            };

            foreach (var rec in records)
            {
                string excelRow = get(rec, "_excel_row");
                if (excelRow.Length == 0) excelRow = "?";
                string rawId = get(rec, "filter id").Trim();
                string name = get(rec, "filter name").Trim();
                string catsText = get(rec, "categories").Trim();
                string logic = get(rec, "logic").Trim().ToUpperInvariant();
                string rulesText = get(rec, "rules");

                if (rawId == "" || rawId.ToUpperInvariant() == "NEW")
                {
                    if (name.Length == 0)
                    {
                        lines.Add("Row " + excelRow + ": ignored - a new filter needs a name");
                        continue;
                    }
                    if (catsText.Length == 0 || S(rulesText).Trim().Length == 0)
                    {
                        lines.Add("Row " + excelRow + ": ignored - a new filter needs categories and rules");
                        continue;
                    }
                    created.Add(new SmNewFilter
                    {
                        Name = name,
                        Cats = catsText,
                        Logic = logic.Length > 0 ? logic : "AND",
                        Rules = rulesText,
                        Row = excelRow,
                    });
                    continue;
                }

                double fidD;
                if (!TryNum(rawId, out fidD))
                {
                    lines.Add("Row " + excelRow + ": ignored - unreadable Filter Id \"" + rawId + "\"");
                    continue;
                }
                long fid = (long)fidD;
                SmRow snapshot;
                if (!byId.TryGetValue(fid, out snapshot))
                {
                    lines.Add("Row " + excelRow + ": ignored - filter id " + fid + " is not in this model");
                    continue;
                }

                var change = new SmChange();
                if (name.Length > 0 && name != snapshot.Name) change["name"] = name;

                bool readOnlyRules = snapshot.Kind != "Rules" || snapshot.Complex;
                var wantedRules = NormaliseRuleLines(S(rulesText).Replace("\r", "\n").Split('\n'));
                var currentRules = NormaliseRuleLines(RuleTexts(snapshot));
                bool rulesEdited = S(rulesText).Trim().Length > 0 && !wantedRules.SequenceEqual(currentRules);

                if (readOnlyRules)
                {
                    bool catsDiffer = catsText.Length > 0 &&
                                      !SplitList(catsText).Select(c => c.ToLowerInvariant())
                                          .SequenceEqual(CatNames(snapshot).Select(c => c.ToLowerInvariant()).OrderBy(c => c, StringComparer.Ordinal));
                    if (rulesEdited || catsDiffer)
                    {
                        ignored++;
                        lines.Add("Row " + excelRow + ": rule and category edits ignored for \"" + snapshot.Name + "\" - " +
                                  (snapshot.Kind != "Rules" ? "selection filter" : "nested or inverted condition set"));
                    }
                }
                else
                {
                    if (catsText.Length > 0)
                    {
                        var wantedCats = SplitList(catsText).Select(c => c.Trim().ToLowerInvariant()).OrderBy(c => c, StringComparer.Ordinal);
                        var currentCats = CatNames(snapshot).Select(c => c.Trim().ToLowerInvariant()).OrderBy(c => c, StringComparer.Ordinal);
                        if (!wantedCats.SequenceEqual(currentCats)) change["cats"] = catsText;
                    }
                    if (rulesEdited) change["rules"] = rulesText;
                    if ((logic == "AND" || logic == "OR") && logic != Logic(snapshot)) change["logic"] = logic;
                }

                if (change.Count > 0)
                {
                    change["source"] = "Excel row " + excelRow;
                    pending[fid] = change;
                }
                else
                {
                    matched++;
                }
            }

            lines.Insert(0, pending.Count + " filter(s) with pending edits, " + created.Count + " new filter(s), " + matched +
                            " row(s) already matched the model, " + ignored + " edit(s) ignored as not writable.");
            return lines;
        }

        /// <summary>Text to ([ElementId], [unknown names]).</summary>
        public static Tuple<List<ElementId>, List<string>> ResolveCategories(Dictionary<string, ElementId> lookup, string catsText)
        {
            var ids = new List<ElementId>();
            var bad = new List<string>();
            foreach (string cname in SplitList(catsText))
            {
                ElementId cid;
                if (lookup.TryGetValue(cname.Trim().ToLowerInvariant(), out cid)) ids.Add(cid);
                else bad.Add(cname);
            }
            return Tuple.Create(ids, bad);
        }

        /// <summary>Text block to ([FilterRule], error message).</summary>
        public static List<FilterRule> BuildRules(Document doc, ParamResolver resolver, IList<ElementId> catIds, string rulesText,
                                                  Dictionary<string, ElementId> paramLookup, out string error)
        {
            error = "";
            if (paramLookup == null) paramLookup = BuildParamMap(doc, catIds, resolver);
            var rules = new List<FilterRule>();
            string text = S(rulesText).Replace("\r", "\n").Replace("|", "\n");
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                var parsed = ParseRuleLine(line);
                if (parsed == null)
                {
                    error = "cannot read rule \"" + line + "\"";
                    return new List<FilterRule>();
                }
                ElementId pid;
                if (!paramLookup.TryGetValue(parsed.Item1.Trim().ToLowerInvariant(), out pid))
                {
                    error = "parameter \"" + parsed.Item1 + "\" is not filterable for these categories";
                    return new List<FilterRule>();
                }
                var ku = resolver.Kind(pid, catIds);
                try
                {
                    rules.Add(MakeFilterRule(pid, parsed.Item2, parsed.Item3, ku.Item1, ku.Item2, doc));
                }
                catch (Exception ex)
                {
                    error = "rule \"" + line + "\" - " + ex.Message;
                    return new List<FilterRule>();
                }
            }
            return rules;
        }

        /// <summary>Repoint every view and template from the dropped filters onto the kept one.</summary>
        public static List<string> MergeFilters(Document doc, long keepId, IList<long> dropIds, bool transferOverrides = true,
                                                bool deleteAfter = true)
        {
            var lines = new List<string>();
            ElementId keepEid = Id(keepId);
            var dropSet = new HashSet<long>(dropIds);
            int repointed = 0;
            int viewHits = 0;
            var skipped = new List<string>();
            Element keepEl = doc.GetElement(keepEid);
            string keepName = keepEl != null ? keepEl.Name : keepId.ToString(Inv);

            using (var tg = new TransactionGroup(doc, "RevoBIM - Merge Filters"))
            {
                tg.Start();
                try
                {
                    foreach (View v in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(View))).OfType<View>())
                    {
                        HashSet<long> current;
                        try
                        {
                            if (!v.AreGraphicsOverridesAllowed()) continue;
                            current = new HashSet<long>(v.GetFilters().Select(Eid));
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        var present = current.Where(dropSet.Contains).ToList();
                        if (present.Count == 0) continue;
                        try { if (!v.IsTemplate && TemplateControlsFilters(doc, v)) continue; } catch (Exception) { }
                        string vname;
                        try { vname = v.Name; } catch (Exception) { vname = "View " + Eid(v.Id); }

                        using (var trans = new Transaction(doc, "Merge filters in view"))
                        {
                            trans.Start();
                            try
                            {
                                bool hasKeep = current.Contains(keepId);
                                foreach (long dropped in present)
                                {
                                    ElementId dropEid = Id(dropped);
                                    OverrideGraphicSettings overrides = null;
                                    bool visible = true;
                                    try
                                    {
                                        overrides = v.GetFilterOverrides(dropEid);
                                        visible = v.GetFilterVisibility(dropEid);
                                    }
                                    catch (Exception)
                                    {
                                        overrides = null;
                                    }
                                    if (!hasKeep)
                                    {
                                        v.AddFilter(keepEid);
                                        hasKeep = true;
                                        if (transferOverrides && overrides != null)
                                        {
                                            try
                                            {
                                                v.SetFilterOverrides(keepEid, overrides);
                                                v.SetFilterVisibility(keepEid, visible);
                                            }
                                            catch (Exception)
                                            {
                                            }
                                        }
                                    }
                                    v.RemoveFilter(dropEid);
                                    repointed++;
                                }
                                trans.CommitOrThrow();
                                viewHits++;
                                lines.Add("  " + (v.IsTemplate ? "[Template] " : "") + vname + ": " + present.Count +
                                          " filter(s) repointed to \"" + keepName + "\"");
                            }
                            catch (Exception ex)
                            {
                                try { trans.RollBack(); } catch (Exception) { }
                                skipped.Add(vname + " (" + ex.Message + ")");
                            }
                        }
                    }

                    if (deleteAfter)
                    {
                        using (var trans = new Transaction(doc, "Delete merged filters"))
                        {
                            trans.Start();
                            try
                            {
                                var ids = new List<ElementId>();
                                var names = new List<string>();
                                foreach (long dropped in dropIds)
                                {
                                    Element el = doc.GetElement(Id(dropped));
                                    if (el != null)
                                    {
                                        ids.Add(Id(dropped));
                                        names.Add(el.Name);
                                    }
                                }
                                if (ids.Count > 0)
                                {
                                    doc.Delete(ids);
                                    lines.Add("Deleted " + names.Count + " filter(s): " + string.Join(", ", names));
                                }
                                trans.CommitOrThrow();
                            }
                            catch (Exception ex)
                            {
                                try { trans.RollBack(); } catch (Exception) { }
                                lines.Add("Could not delete merged filters: " + ex.Message);
                            }
                        }
                    }
                    tg.Assimilate();
                }
                catch (Exception ex)
                {
                    try { tg.RollBack(); } catch (Exception) { }
                    lines.Add("Merge aborted: " + ex.Message);
                    throw;
                }
            }

            foreach (string sv in skipped) lines.Add("  Skipped " + sv);
            lines.Insert(0, "Merged into \"" + keepName + "\": " + repointed + " placement(s) across " + viewHits + " view(s)/template(s).");
            return lines;
        }

        /// <summary>Write staged filter edits. Runs inside the caller's transaction.</summary>
        public static SmResult WriteFilterChanges(Document doc, IList<SmRow> rows, Dictionary<long, SmChange> pending,
                                                  List<SmNewFilter> created)
        {
            var result = new SmResult();
            var lines = result.Lines;
            var snapshot = ById(rows);
            var resolver = new ParamResolver(doc);
            var catLookup = BuildCategoryMap(doc);
            var paramCache = new Dictionary<string, Dictionary<string, ElementId>>(StringComparer.Ordinal);
            var names = NameSet(rows);

            Func<IList<ElementId>, Dictionary<string, ElementId>> paramsFor = catIds =>
            {
                string key = string.Join(",", catIds.Select(Eid).OrderBy(x => x));
                Dictionary<string, ElementId> map;
                if (!paramCache.TryGetValue(key, out map))
                {
                    map = BuildParamMap(doc, catIds, resolver);
                    paramCache[key] = map;
                }
                return map;
            };

            foreach (long fid in pending.Keys.OrderBy(x => x).ToList())
            {
                SmChange change = pending[fid];
                SmRow row;
                snapshot.TryGetValue(fid, out row);
                var element = doc.GetElement(Id(fid)) as ParameterFilterElement;
                Element anyElement = doc.GetElement(Id(fid));
                if (row == null || anyElement == null)
                {
                    lines.Add("Skipped id " + fid + " - no longer in the model");
                    continue;
                }
                string why;
                if (!IsWritable(doc, anyElement, out why))
                {
                    lines.Add("Skipped \"" + row.Name + "\" - " + why);
                    continue;
                }

                var done = new List<string>();
                Rename(row, change, "name", names, n => anyElement.Name = n, done, lines);

                IList<ElementId> catIds = CatIds(row).Select(Id).ToList();
                if (change.Has("cats") && element != null)
                {
                    var parsed = ResolveCategories(catLookup, change.Get("cats"));
                    if (parsed.Item2.Count > 0)
                        lines.Add("\"" + row.Name + "\": ignored categories Revit cannot filter on - " + string.Join(", ", parsed.Item2));
                    if (parsed.Item1.Count > 0)
                    {
                        try
                        {
                            element.SetCategories(parsed.Item1);
                            catIds = parsed.Item1;
                            done.Add("categories updated");
                        }
                        catch (Exception ex)
                        {
                            lines.Add("\"" + row.Name + "\": categories not changed - " + ex.Message);
                        }
                    }
                }

                if ((change.Has("rules") || change.Has("logic")) && element != null)
                {
                    string text = change.Has("rules") ? change.Get("rules") : string.Join("\n", RuleTexts(row));
                    string wantLogic = change.Has("logic") ? change.Get("logic") : (Logic(row).Length > 0 ? Logic(row) : "AND");
                    string err;
                    var rules = BuildRules(doc, resolver, catIds, text, paramsFor(catIds), out err);
                    if (err.Length > 0) lines.Add("\"" + row.Name + "\": rules not changed - " + err);
                    else if (rules.Count == 0) lines.Add("\"" + row.Name + "\": rules not changed - nothing readable");
                    else
                    {
                        try
                        {
                            element.SetElementFilter(BuildElementFilter(rules, wantLogic));
                            done.Add(rules.Count + " rule(s) written");
                            if (change.Has("logic")) done.Add("logic " + Logic(row) + " -> " + wantLogic);
                        }
                        catch (Exception ex)
                        {
                            lines.Add("\"" + row.Name + "\": rules not changed - " + ex.Message);
                        }
                    }
                }

                if (done.Count > 0)
                {
                    result.Ids.Add(fid);
                    lines.Add((change.Has("name") ? change.Get("name") : row.Name) + ": " + string.Join("; ", done));
                }
            }

            foreach (SmNewFilter rec in created ?? new List<SmNewFilter>())
            {
                string label = string.IsNullOrEmpty(rec.Row) ? "?" : rec.Row;
                var parsed = ResolveCategories(catLookup, rec.Cats);
                if (parsed.Item2.Count > 0)
                    lines.Add("New filter \"" + rec.Name + "\": ignored categories - " + string.Join(", ", parsed.Item2));
                if (parsed.Item1.Count == 0)
                {
                    lines.Add("New filter \"" + rec.Name + "\" (row " + label + ") skipped - no valid categories");
                    continue;
                }
                string err;
                var rules = BuildRules(doc, resolver, parsed.Item1, rec.Rules, paramsFor(parsed.Item1), out err);
                if (err.Length > 0 || rules.Count == 0)
                {
                    lines.Add("New filter \"" + rec.Name + "\" (row " + label + ") skipped - " + (err.Length > 0 ? err : "no readable rules"));
                    continue;
                }
                try
                {
                    string final = UniqueNameIn(rec.Name, names);
                    ParameterFilterElement pfe = ParameterFilterElement.Create(doc, final, parsed.Item1,
                        BuildElementFilter(rules, string.IsNullOrEmpty(rec.Logic) ? "AND" : rec.Logic));
                    names.Add(final.ToLowerInvariant());
                    result.Ids.Add(Eid(pfe.Id));
                    lines.Add("Created \"" + final + "\" (id " + Eid(pfe.Id) + ")");
                }
                catch (Exception ex)
                {
                    lines.Add("New filter \"" + rec.Name + "\" (row " + label + ") failed - " + ex.Message);
                }
            }
            return result;
        }
    }
}
