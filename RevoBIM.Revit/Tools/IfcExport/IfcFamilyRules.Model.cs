using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.IfcExport
{
    /// <summary>The family rules at work on a Revit model. The rules themselves are in IfcFamilyRules.cs.</summary>
    public static partial class IfcFamilyRules
    {
        /// <summary>The family types placed in the model (or shown in one view) that a rule may act on.</summary>
        internal static List<FamilySymbol> UsedTypes(Document doc, ElementId viewId)
        {
            bool one = viewId != null && viewId != ElementId.InvalidElementId && doc.GetElement(viewId) is View;
            var seen = new HashSet<long>();
            var types = new List<FamilySymbol>();
            using (var collector = one ? new FilteredElementCollector(doc, viewId) : new FilteredElementCollector(doc))
            {
                foreach (Element element in collector.OfClass(typeof(FamilyInstance)))
                {
                    Category category = element.Category;
                    if (category == null || !Categories.ContainsKey(category.Id.Value)) continue;
                    ElementId id = element.GetTypeId();
                    if (id == null || !seen.Add(id.Value)) continue;
                    var type = doc.GetElement(id) as FamilySymbol;
                    if (type != null) types.Add(type);
                }
            }
            return types;
        }

        internal static string NameOf(FamilySymbol type) { return type.FamilyName + ": " + type.Name; }

        /// <summary>"Family: Type" of every type in use that the rules may act on and that has no class of its own. For the editor.</summary>
        public static List<string> NamesInUse(Document doc)
        {
            if (doc == null) return new List<string>();
            return UsedTypes(doc, null).Where(t => OwnClass(t).Length == 0).Select(NameOf).Distinct()
                                       .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string OwnClass(Element type)
        {
            Parameter parameter = type.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS);
            return parameter == null ? "" : (parameter.AsString() ?? "").Trim();
        }

        /// <summary>One export's worth of rules. Apply inside the open transaction, Restore before it ends, whatever happened between.</summary>
        internal sealed class Session
        {
            private readonly Document doc;
            private readonly Action<string> log;
            private readonly List<(ElementId Type, string Before)> changed = new List<(ElementId, string)>();
            /// <summary>Anything the user should hear about. "" when there is nothing.</summary>
            public string Problem = "";

            public Session(Document doc, Action<string> log)
            {
                this.doc = doc;
                this.log = log ?? (text => { });
            }

            public void Apply(ElementId viewId, string stored, bool ifc4)
            {
                List<FamilyRule> rules = Read(stored);
                if (rules.Count == 0) return;
                try { ApplyRules(viewId, rules, ifc4); }
                catch (Exception error)
                {
                    Problem = "The family rules stopped part way: " + error.Message;
                    log("IFC family rules: stopped - " + error);
                }
            }

            private void ApplyRules(ElementId viewId, List<FamilyRule> rules, bool ifc4)
            {
                var watch = Stopwatch.StartNew();
                int own = 0, none = 0;
                var unmatched = new List<string>();
                var blocked = new List<string>();
                foreach (FamilySymbol type in UsedTypes(doc, viewId))
                {
                    string name = NameOf(type);
                    Parameter parameter = type.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS);
                    if (parameter == null) { none++; continue; }
                    if ((parameter.AsString() ?? "").Trim().Length > 0) { own++; continue; }
                    FamilyRule rule = Find(rules, name);
                    if (rule == null) { unmatched.Add(name); continue; }
                    string before = parameter.AsString();
                    try
                    {
                        if (parameter.IsReadOnly || !Editable(type.Id) || !parameter.Set(ClassFor(rule.Class, ifc4)))
                        {
                            blocked.Add(name);
                            continue;
                        }
                    }
                    catch (Exception error)
                    {
                        blocked.Add(name);
                        log("IFC family rules: " + name + " - " + error.Message);
                        continue;
                    }
                    changed.Add((type.Id, before));
                    log("IFC family rules: " + name + " -> " + ClassFor(rule.Class, ifc4) + " (" + rule.Words + ")");
                }
                log("IFC family rules: " + rules.Count + " rules, " + changed.Count + " types matched, " + own + " have their own class, " +
                    unmatched.Count + " matched nothing, " + blocked.Count + " could not be changed, " + none + " without the parameter, " +
                    watch.ElapsedMilliseconds + " ms");
                if (unmatched.Count > 0) log("IFC family rules: no rule for " + string.Join(", ", unmatched));
                if (blocked.Count > 0)
                    Problem = blocked.Count + " family type" + (blocked.Count == 1 ? "" : "s") + " could not take the class of a family rule" +
                              (doc.IsWorkshared ? " (another user has them borrowed, or they are newer in the central model)" : "") + ": " +
                              string.Join(", ", blocked.Take(5)) + (blocked.Count > 5 ? " and " + (blocked.Count - 5) + " more" : "") + ".";
                else if (none > 0 && changed.Count == 0)
                    Problem = "The family rules had no effect: these family types have no \"Export Type to IFC As\" parameter.";
            }

            /// <summary>False for a type another user holds, or that has changed in the central model since: Revit would refuse the change.</summary>
            private bool Editable(ElementId id)
            {
                if (!doc.IsWorkshared || doc.IsDetached) return true;
                if (WorksharingUtils.GetCheckoutStatus(doc, id) == CheckoutStatus.OwnedByOtherUser) return false;
                ModelUpdatesStatus status = WorksharingUtils.GetModelUpdatesStatus(doc, id);
                return status == ModelUpdatesStatus.CurrentWithCentral || status == ModelUpdatesStatus.NotYetInCentral;
            }

            /// <summary>Put every type back. The rollback does it too; this is for the export that has to be committed.</summary>
            public void Restore()
            {
                foreach (var item in changed)
                {
                    try
                    {
                        Parameter parameter = doc.GetElement(item.Type)?.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS);
                        if (parameter != null) parameter.Set(item.Before ?? "");
                    }
                    catch (Exception error) { log("IFC family rules: a type could not be put back - " + error.Message); }
                }
                changed.Clear();
            }
        }
    }
}
