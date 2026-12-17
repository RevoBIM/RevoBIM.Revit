using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

using static RevoBIM.Tools.StyleManager.SmCore;

namespace RevoBIM.Tools.StyleManager
{
    /// <summary>Object styles (categories and subcategories, with family-editing merge) and materials.</summary>
    public static class SmObjects
    {
        /// <summary>Revit's own subcategories carry a negative built-in id; anything a project, family or import made is positive.</summary>
        public static bool IsBuiltinSubcategory(Category sub)
        {
            return Eid(sub.Id) < 0;
        }

        /// <summary>Every model category and subcategory, as Revit's Object Styles dialog shows. Usage is counted by Analyze.</summary>
        public static List<SmRow> GatherObjectStyles(Document doc)
        {
            var patternNames = SmStyles.LinePatternMap(doc).Item2;

            Func<Category, string, Dictionary<string, object>> read = (cat, parentName) =>
            {
                string name;
                try { name = S(cat.Name); } catch (Exception) { return null; }
                if (name.Length == 0) return null;
                Func<GraphicsStyleType, string> weight = st =>
                {
                    try
                    {
                        int? v = cat.GetLineWeight(st);
                        return v == null ? "" : v.Value.ToString(Inv);
                    }
                    catch (Exception)
                    {
                        return "";
                    }
                };
                Func<GraphicsStyleType, string> pattern = st =>
                {
                    try
                    {
                        long pid = Eid(cat.GetLinePatternId(st));
                        string n;
                        return patternNames.TryGetValue(pid, out n) ? n : (pid < 0 ? "Solid" : "");
                    }
                    catch (Exception)
                    {
                        return "";
                    }
                };
                string colour;
                try { colour = ColourText(cat.LineColor); } catch (Exception) { colour = ""; }
                string material;
                try { material = ElementName(cat.Material); } catch (Exception) { material = ""; }
                string full = parentName.Length > 0 ? parentName + " : " + name : name;
                return new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "Name", name },
                    { "Parent", parentName },
                    { "FullName", full },
                    { "ProjWeight", weight(GraphicsStyleType.Projection) },
                    { "CutWeight", weight(GraphicsStyleType.Cut) },
                    { "Colour", colour },
                    { "ProjPattern", pattern(GraphicsStyleType.Projection) },
                    { "CutPattern", pattern(GraphicsStyleType.Cut) },
                    { "Material", material },
                };
            };

            var rows = new List<SmRow>();
            List<Category> categories;
            try { categories = doc.Settings.Categories.Cast<Category>().ToList(); } catch (Exception) { categories = new List<Category>(); }
            foreach (Category cat in categories)
            {
                try
                {
                    if (cat.CategoryType != CategoryType.Model) continue;
                    if (S(cat.Name) == "Lines") continue;
                    if (!cat.IsVisibleInUI) continue;
                }
                catch (Exception)
                {
                    continue;
                }
                string parentName = S(cat.Name);
                var entries = new List<Tuple<Category, string, bool>> { Tuple.Create(cat, "", false) };
                try
                {
                    foreach (Category sub in cat.SubCategories) entries.Add(Tuple.Create(sub, parentName, IsBuiltinSubcategory(sub)));
                }
                catch (Exception)
                {
                }
                foreach (var entry in entries)
                {
                    var values = read(entry.Item1, entry.Item2);
                    if (values == null) continue;
                    long cid = Eid(entry.Item1.Id);
                    bool isCategory = entry.Item2 == "";
                    bool builtin = isCategory || entry.Item3;
                    values["Kind"] = isCategory ? "Category" : (entry.Item3 ? "Built-in subcategory" : "Subcategory");
                    values["Uses"] = builtin ? "-" : "?";
                    values["Status"] = !builtin ? "Not analysed" : "Usage not reported";
                    values["ElemId"] = cid.ToString(Inv);
                    var row = new SmRow
                    {
                        Id = cid,
                        Name = (string)values["FullName"],
                        Usage = null,
                        Deletable = !builtin,
                        Builtin = builtin,
                        Signature = builtin ? null : "OBJ||" + entry.Item2.ToLowerInvariant() + "||" + values["ProjWeight"] + "||" +
                                                     values["CutWeight"] + "||" + ((string)values["Colour"]).ToLowerInvariant() + "||" +
                                                     ((string)values["ProjPattern"]).ToLowerInvariant() + "||" +
                                                     ((string)values["CutPattern"]).ToLowerInvariant(),
                        Status = (string)values["Status"],
                        Values = values,
                    };
                    row.X["parent"] = entry.Item2;
                    row.X["is_category"] = isCategory;
                    row.X["analysed"] = false;
                    rows.Add(row);
                }
            }
            return rows.OrderBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static string Parent(SmRow row) { return row.Get("parent", ""); }
        public static bool IsCategory(SmRow row) { return row.Get("is_category", false); }

        /// <summary>Every id a subcategory can be referenced by: its own, and its graphics styles.</summary>
        public static HashSet<long> SubcategoryIds(Category cat)
        {
            var ids = new HashSet<long>();
            try { ids.Add(Eid(cat.Id)); } catch (Exception) { }
            foreach (GraphicsStyleType st in new[] { GraphicsStyleType.Projection, GraphicsStyleType.Cut })
            {
                try
                {
                    GraphicsStyle gs = cat.GetGraphicsStyle(st);
                    if (gs != null) ids.Add(Eid(gs.Id));
                }
                catch (Exception)
                {
                }
            }
            return ids;
        }

        public static long? ElementSubcategoryId(Element element)
        {
            try
            {
                Category sub = ElementSubcategory(element);
                if (sub != null) return Eid(sub.Id);
            }
            catch (Exception)
            {
            }
            try
            {
                Parameter p = element.get_Parameter(BuiltInParameter.FAMILY_ELEM_SUBCATEGORY);
                if (p != null) return Eid(p.AsElementId());
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>element.Subcategory, which only some element classes have (GenericForm, CurveElement ...); asked by name.</summary>
        static Category ElementSubcategory(Element element)
        {
            var prop = element.GetType().GetProperty("Subcategory");
            return prop != null ? prop.GetValue(element, null) as Category : null;
        }

        public static Category FindCategory(Document doc, long cid)
        {
            try
            {
                foreach (Category cat in doc.Settings.Categories)
                {
                    if (Eid(cat.Id) == cid) return cat;
                    try
                    {
                        foreach (Category sub in cat.SubCategories)
                            if (Eid(sub.Id) == cid) return sub;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        public static Category FindSubcategoryByName(Category parent, string name)
        {
            try
            {
                foreach (Category sub in parent.SubCategories)
                    if (S(sub.Name) == S(name)) return sub;
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>Assign an element to a subcategory; null means the parent category.</summary>
        public static bool SetSubcategory(Element element, Category target)
        {
            try
            {
                var prop = element.GetType().GetProperty("Subcategory");
                if (prop != null && prop.CanWrite)
                {
                    prop.SetValue(element, target, null);
                    return true;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                Parameter p = element.get_Parameter(BuiltInParameter.FAMILY_ELEM_SUBCATEGORY);
                if (p == null || p.IsReadOnly) return false;
                if (target == null)
                {
                    p.Set(ElementId.InvalidElementId);
                    return true;
                }
                GraphicsStyle gs = null;
                try { gs = target.GetGraphicsStyle(GraphicsStyleType.Projection); } catch (Exception) { gs = null; }
                p.Set(gs != null ? gs.Id : target.Id);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public sealed class Analysis
        {
            public int Count;
            public List<string> Where = new List<string>();
        }

        /// <summary>Count what actually uses each selected object style: project elements, then every family of the parents.</summary>
        public static List<string> AnalyzeObjectStyles(Document doc, IList<SmRow> rows, IList<SmRow> targets,
                                                       out Dictionary<long, Analysis> found, SmReport report = null)
        {
            SmReport note = report ?? ((d, t, x) => { });
            var lines = new List<string>();
            found = new Dictionary<long, Analysis>();
            var wanted = targets.Where(r => !r.Builtin).ToList();
            if (wanted.Count == 0) return new List<string> { "Nothing to analyse - built-in styles do not report their usage." };

            var byParent = new Dictionary<string, List<SmRow>>(StringComparer.Ordinal);
            var parentOrder = new List<string>();
            foreach (SmRow row in wanted)
            {
                string p = Parent(row);
                if (!byParent.ContainsKey(p))
                {
                    byParent[p] = new List<SmRow>();
                    parentOrder.Add(p);
                }
                byParent[p].Add(row);
            }
            foreach (SmRow r in wanted) found[r.Id] = new Analysis();

            var idLookup = new Dictionary<long, long>();
            foreach (SmRow row in wanted)
            {
                Category cat = FindCategory(doc, row.Id);
                if (cat == null) continue;
                foreach (long key in SubcategoryIds(cat)) idLookup[key] = row.Id;
            }
            try
            {
                foreach (Element element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                {
                    Category sub;
                    try { sub = ElementSubcategory(element); } catch (Exception) { continue; }
                    if (sub == null) continue;
                    long target;
                    if (idLookup.TryGetValue(Eid(sub.Id), out target))
                    {
                        found[target].Count++;
                        if (found[target].Where.Count < 40) found[target].Where.Add("project element " + Eid(element.Id));
                    }
                }
            }
            catch (Exception)
            {
            }

            List<Family> allFamilies = Collect(() => new FilteredElementCollector(doc).OfClass(typeof(Family))).OfType<Family>().ToList();
            foreach (string parentName in parentOrder)
            {
                var group = byParent[parentName];
                var families = new List<Family>();
                foreach (Family family in allFamilies)
                {
                    try
                    {
                        Category fc = family.FamilyCategory;
                        if (fc != null && S(fc.Name) == parentName && family.IsEditable) families.Add(family);
                    }
                    catch (Exception)
                    {
                    }
                }
                var names = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (SmRow r in group) names[r.Value("Name")] = r.Id;
                note(0, families.Count, "Analysing " + families.Count + " \"" + parentName + "\" family(ies)...");
                for (int i = 0; i < families.Count; i++)
                {
                    Family family = families[i];
                    string famName = ElementName(family);
                    note(i, families.Count, "Analysing " + famName + " (" + (i + 1) + " of " + families.Count + ")");
                    Document famDoc = null;
                    try
                    {
                        famDoc = doc.EditFamily(family);
                        var counts = CountFamilySubcategoryUse(famDoc, names);
                        foreach (var kv in counts)
                        {
                            found[kv.Key].Count += kv.Value;
                            if (kv.Value > 0 && found[kv.Key].Where.Count < 40) found[kv.Key].Where.Add(famName + " (" + kv.Value + ")");
                        }
                    }
                    catch (Exception ex)
                    {
                        lines.Add("  Could not open \"" + famName + "\" - " + ex.Message);
                    }
                    finally
                    {
                        CloseQuietly(famDoc);
                    }
                }
            }
            foreach (SmRow row in wanted) lines.Add(row.Name + ": " + found[row.Id].Count + " use(s)");
            lines.Insert(0, "Analysed " + wanted.Count + " object style(s).");
            note(0, 0);
            return lines;
        }

        static void CloseQuietly(Document famDoc)
        {
            try
            {
                if (famDoc != null && famDoc.IsValidObject) famDoc.Close(false);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Count elements on each named subcategory in a family and its nested families.</summary>
        public static Dictionary<long, int> CountFamilySubcategoryUse(Document famDoc, Dictionary<string, long> names, int depth = 0)
        {
            var found = new Dictionary<long, int>();
            Category parent;
            try { parent = famDoc.OwnerFamily.FamilyCategory; } catch (Exception) { return found; }
            if (parent == null) return found;
            var lookup = new Dictionary<long, long>();
            foreach (var kv in names)
            {
                Category sub = FindSubcategoryByName(parent, kv.Key);
                if (sub != null)
                    foreach (long key in SubcategoryIds(sub)) lookup[key] = kv.Value;
            }
            if (lookup.Count > 0)
            {
                try
                {
                    foreach (Element element in new FilteredElementCollector(famDoc).WhereElementIsNotElementType())
                    {
                        long? current = ElementSubcategoryId(element);
                        long target;
                        if (current != null && lookup.TryGetValue(current.Value, out target))
                            found[target] = (found.ContainsKey(target) ? found[target] : 0) + 1;
                    }
                }
                catch (Exception)
                {
                }
            }
            if (depth < 3)
            {
                foreach (Family family in Collect(() => new FilteredElementCollector(famDoc).OfClass(typeof(Family))).OfType<Family>())
                {
                    Document nested = null;
                    try
                    {
                        if (!family.IsEditable) continue;
                        nested = famDoc.EditFamily(family);
                        foreach (var kv in CountFamilySubcategoryUse(nested, names, depth + 1))
                            found[kv.Key] = (found.ContainsKey(kv.Key) ? found[kv.Key] : 0) + kv.Value;
                    }
                    catch (Exception)
                    {
                    }
                    finally
                    {
                        CloseQuietly(nested);
                    }
                }
            }
            return found;
        }

        public static SmResult WriteObjectStyleChanges(Document doc, IList<SmRow> rows, Dictionary<long, SmChange> pending)
        {
            var result = new SmResult();
            var lines = result.Lines;
            var snapshot = ById(rows);
            var patternLookup = SmStyles.LinePatternMap(doc).Item1;
            var materialLookup = new Dictionary<string, ElementId>(StringComparer.Ordinal);
            foreach (Element mat in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(Material))))
                materialLookup[ElementName(mat).Trim().ToLowerInvariant()] = mat.Id;

            foreach (long cid in pending.Keys.OrderBy(x => x).ToList())
            {
                SmChange change = pending[cid];
                SmRow row;
                snapshot.TryGetValue(cid, out row);
                Category cat = FindCategory(doc, cid);
                if (row == null || cat == null)
                {
                    lines.Add("Skipped object style id " + cid + " - no longer in the model");
                    continue;
                }
                var done = new List<string>();
                if (change.Has("Name"))
                {
                    if (row.Builtin)
                    {
                        lines.Add("\"" + row.Name + "\": Revit categories cannot be renamed, only their subcategories.");
                    }
                    else
                    {
                        try
                        {
                            SmStyles.RenameSubcategory(cat, S(change.Get("Name")).Trim());
                            done.Add("renamed to \"" + S(change.Get("Name")).Trim() + "\"");
                        }
                        catch (Exception ex)
                        {
                            lines.Add("Could not rename \"" + row.Name + "\" - " + ex.Message);
                        }
                    }
                }
                foreach (var pair in new[] { Tuple.Create("ProjWeight", GraphicsStyleType.Projection), Tuple.Create("CutWeight", GraphicsStyleType.Cut) })
                {
                    if (!change.Has(pair.Item1)) continue;
                    try
                    {
                        int weight = RoundInt(Float(change.Get(pair.Item1)));
                        if (weight < 1 || weight > 16) throw new Exception("line weight must be 1-16");
                        cat.SetLineWeight(weight, pair.Item2);
                        done.Add(pair.Item1 + " -> " + weight);
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": " + pair.Item1 + " not changed - " + ex.Message);
                    }
                }
                if (change.Has("Colour"))
                {
                    try
                    {
                        cat.LineColor = ParseColour(change.Get("Colour"));
                        done.Add("colour -> " + change.Get("Colour"));
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": colour not changed - " + ex.Message);
                    }
                }
                foreach (var pair in new[] { Tuple.Create("ProjPattern", GraphicsStyleType.Projection), Tuple.Create("CutPattern", GraphicsStyleType.Cut) })
                {
                    if (!change.Has(pair.Item1)) continue;
                    string wanted = S(change.Get(pair.Item1)).Trim();
                    ElementId pid;
                    if (!patternLookup.TryGetValue(wanted.ToLowerInvariant(), out pid))
                    {
                        lines.Add("\"" + row.Name + "\": " + pair.Item1 + " not changed - \"" + wanted + "\" is not a line pattern in this project");
                        continue;
                    }
                    try
                    {
                        cat.SetLinePatternId(pid, pair.Item2);
                        done.Add(pair.Item1 + " -> " + wanted);
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": " + pair.Item1 + " not changed - " + ex.Message);
                    }
                }
                if (change.Has("Material"))
                {
                    string wanted = S(change.Get("Material")).Trim();
                    ElementId mid;
                    if (!materialLookup.TryGetValue(wanted.ToLowerInvariant(), out mid))
                    {
                        lines.Add("\"" + row.Name + "\": material not changed - \"" + wanted + "\" is not a material in this project");
                    }
                    else
                    {
                        try
                        {
                            cat.Material = doc.GetElement(mid) as Material;
                            done.Add("material -> " + wanted);
                        }
                        catch (Exception ex)
                        {
                            lines.Add("\"" + row.Name + "\": material not changed - " + ex.Message);
                        }
                    }
                }
                if (done.Count > 0)
                {
                    result.Ids.Add(cid);
                    lines.Add(row.Name + ": " + string.Join("; ", done));
                }
            }
            return result;
        }

        /// <summary>
        /// Move everything off the dropped subcategories onto the kept one (null = the parent category), in this family and
        /// every family nested inside it, then delete the spares. Returns (moved, changed, error).
        /// </summary>
        public static Tuple<int, bool, string> RemapFamilySubcategories(Document famDoc, string keepName, IList<string> dropNames,
                                                                         int depth, Action<string> report)
        {
            Action<string> note = report ?? (t => { });
            Category parent;
            try { parent = famDoc.OwnerFamily.FamilyCategory; } catch (Exception) { return Tuple.Create(0, false, "no family category"); }
            if (parent == null) return Tuple.Create(0, false, "no family category");
            int moved = 0;
            bool changed = false;

            if (depth < 3)
            {
                foreach (Family family in Collect(() => new FilteredElementCollector(famDoc).OfClass(typeof(Family))).OfType<Family>())
                {
                    Document nested = null;
                    try
                    {
                        if (!family.IsEditable) continue;
                        string famName = ElementName(family);
                        nested = famDoc.EditFamily(family);
                        var inner = RemapFamilySubcategories(nested, keepName, dropNames, depth + 1, report);
                        if (inner.Item3.Length > 0)
                        {
                            note("    nested \"" + famName + "\": " + inner.Item3);
                        }
                        else if (inner.Item2)
                        {
                            nested.LoadFamily(famDoc, new FamilyOverwriteOptions());
                            moved += inner.Item1;
                            changed = true;
                            note("    nested \"" + famName + "\": " + inner.Item1 + " element(s) moved");
                        }
                    }
                    catch (Exception ex)
                    {
                        note("    nested family failed - " + ex.Message);
                    }
                    finally
                    {
                        CloseQuietly(nested);
                    }
                }
            }

            var present = new Dictionary<string, Category>(StringComparer.Ordinal);
            foreach (string name in dropNames)
            {
                Category sub = FindSubcategoryByName(parent, name);
                if (sub != null) present[name] = sub;
            }
            if (present.Count == 0) return Tuple.Create(moved, changed, "");

            using (var trans = new Transaction(famDoc, "RevoBIM - Merge subcategories"))
            {
                trans.Start();
                Quiet(trans);
                try
                {
                    Category keepSub = null;
                    if (!string.IsNullOrEmpty(keepName))
                    {
                        keepSub = FindSubcategoryByName(parent, keepName) ?? famDoc.Settings.Categories.NewSubcategory(parent, keepName);
                    }
                    var wanted = new HashSet<long>();
                    foreach (Category sub in present.Values) wanted.UnionWith(SubcategoryIds(sub));
                    foreach (Element element in new FilteredElementCollector(famDoc).WhereElementIsNotElementType().ToElements())
                    {
                        long? current = ElementSubcategoryId(element);
                        if (current == null || !wanted.Contains(current.Value)) continue;
                        if (SetSubcategory(element, keepSub)) moved++;
                    }
                    foreach (Category sub in present.Values)
                    {
                        try { famDoc.Delete(sub.Id); } catch (Exception) { }
                    }
                    trans.CommitOrThrow();
                    return Tuple.Create(moved, true, "");
                }
                catch (Exception ex)
                {
                    try { trans.RollBack(); } catch (Exception) { }
                    return Tuple.Create(moved, changed, ex.Message);
                }
            }
        }

        /// <summary>Merge subcategories by editing and reloading the families that use them. Runs with no transaction open.</summary>
        public static SmResult MergeObjectStyles(Document doc, IList<SmRow> rows, long keepId, IList<long> dropIds, bool deleteAfter = true,
                                                 SmReport report = null)
        {
            var lines = new List<string>();
            SmReport note = report ?? ((d, t, x) => { });
            try
            {
                if (doc.IsModifiable)
                    return SmResult.Abort("Merge aborted - a Revit transaction is still open. Editing families needs the document idle; try again in a moment.");
            }
            catch (Exception)
            {
            }
            var byId = ById(rows);
            SmRow keep;
            if (!byId.TryGetValue(keepId, out keep)) return SmResult.Abort("Merge aborted - the kept object style is no longer in the model.");
            var drops = dropIds.Where(byId.ContainsKey).Select(d => byId[d]).Where(d => !d.Builtin).ToList();
            if (drops.Count == 0)
                return SmResult.Abort("Merge aborted - only custom subcategories can be merged away. Revit categories and its own built-in subcategories cannot be removed.");

            bool keepIsCategory = IsCategory(keep);
            string parentName = keepIsCategory ? keep.Name : Parent(keep);
            foreach (SmRow drop in drops)
            {
                if (Parent(drop) != parentName)
                    return SmResult.Abort("Merge aborted - \"" + drop.Name + "\" is not a subcategory of \"" + parentName +
                                          "\". Revit can only merge subcategories that share a parent category.");
            }
            string keepName = keepIsCategory ? null : keep.Value("Name");
            var dropNames = drops.Select(d => d.Values.ContainsKey("Name") ? d.Value("Name") : d.Name).ToList();
            string quoted = string.Join(", ", dropNames.Select(n => "\"" + n + "\""));
            if (keepIsCategory)
                lines.Add("Merging " + quoted + " into the parent category \"" + parentName + "\" - elements revert to the category style, " +
                          "which is what Revit does when a subcategory is deleted.");
            else
                lines.Add("Merging " + quoted + " into \"" + parentName + " : " + keepName + "\".");

            // 1. elements placed directly in the project
            var wanted = new HashSet<long>();
            foreach (SmRow drop in drops)
            {
                Category cat = FindCategory(doc, drop.Id);
                if (cat != null) wanted.UnionWith(SubcategoryIds(cat));
            }
            Category keepCat = keepIsCategory ? null : FindCategory(doc, keepId);
            int projectMoved = 0;
            if (wanted.Count > 0)
            {
                using (var trans = new Transaction(doc, "RevoBIM - Repoint object style"))
                {
                    trans.Start();
                    Quiet(trans);
                    try
                    {
                        foreach (Element element in new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElements())
                        {
                            long? current = ElementSubcategoryId(element);
                            if (current == null || !wanted.Contains(current.Value)) continue;
                            if (SetSubcategory(element, keepCat)) projectMoved++;
                        }
                        trans.CommitOrThrow();
                    }
                    catch (Exception ex)
                    {
                        try { trans.RollBack(); } catch (Exception) { }
                        lines.Add("Project-level repoint failed: " + ex.Message);
                    }
                }
            }
            if (projectMoved > 0) lines.Add("Repointed " + projectMoved + " element(s) placed directly in the project.");

            // 2. families, and families nested inside them
            var families = new List<Family>();
            foreach (Family family in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(Family))).OfType<Family>())
            {
                try
                {
                    Category fc = family.FamilyCategory;
                    if (fc == null || S(fc.Name) != parentName) continue;
                    if (!family.IsEditable)
                    {
                        lines.Add("  \"" + ElementName(family) + "\" is not editable (in-place or system family) - skipped.");
                        continue;
                    }
                    families.Add(family);
                }
                catch (Exception)
                {
                }
            }
            lines.Add("Checking " + families.Count + " \"" + parentName + "\" family(ies), including any nested inside them...");
            note(0, families.Count, "Checking " + families.Count + " family(ies)...");

            int edited = 0, movedTotal = 0, failures = 0;
            for (int i = 0; i < families.Count; i++)
            {
                Family family = families[i];
                string famName = ElementName(family);
                note(i, families.Count, "Opening " + famName + " (" + (i + 1) + " of " + families.Count + ")");
                Document famDoc;
                try
                {
                    famDoc = doc.EditFamily(family);
                }
                catch (Exception ex)
                {
                    lines.Add("  Could not open \"" + famName + "\" - " + ex.Message);
                    failures++;
                    continue;
                }
                try
                {
                    var r = RemapFamilySubcategories(famDoc, keepName, dropNames, 0, t => lines.Add(t));
                    if (r.Item3.Length > 0)
                    {
                        lines.Add("  \"" + famName + "\" left untouched - " + r.Item3);
                        failures++;
                    }
                    else if (r.Item2)
                    {
                        famDoc.LoadFamily(doc, new FamilyOverwriteOptions());
                        edited++;
                        movedTotal += r.Item1;
                        lines.Add("  \"" + famName + "\": " + r.Item1 + " element(s) moved, family reloaded.");
                        note(i + 1, families.Count, "Reloaded " + famName);
                    }
                }
                catch (Exception ex)
                {
                    lines.Add("  \"" + famName + "\" failed - " + ex.Message);
                    failures++;
                }
                finally
                {
                    CloseQuietly(famDoc);
                }
            }
            lines.Add(edited + " family(ies) updated, " + movedTotal + " element(s) moved.");
            note(0, 0);

            // 3. remove the now-unused subcategories
            var deleted = new List<long>();
            if (deleteAfter)
            {
                if (failures > 0)
                {
                    lines.Add("Not deleting the merged subcategories: " + failures + " family(ies) could not be updated and may still use them.");
                }
                else
                {
                    using (var trans = new Transaction(doc, "RevoBIM - Delete merged object styles"))
                    {
                        trans.Start();
                        Quiet(trans);
                        try
                        {
                            var names = drops.ToDictionary(d => d.Id, d => d.Name);
                            SmResult del = DeleteElements(doc, drops.Select(d => d.Id).ToList(), "Object style", names);
                            lines.AddRange(del.Lines);
                            deleted = del.Ids;
                            trans.CommitOrThrow();
                        }
                        catch (Exception ex)
                        {
                            try { trans.RollBack(); } catch (Exception) { }
                            lines.Add("Could not delete the merged subcategories: " + ex.Message);
                        }
                    }
                }
            }
            return new SmResult(lines, deleted);
        }

        // ---------------------------------------------------------------- materials
        public static List<SmRow> GatherMaterials(Document doc)
        {
            var fillNames = new Dictionary<long, string>();
            foreach (Element fp in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement))))
                fillNames[Eid(fp.Id)] = ElementName(fp);
            var usage = new Dictionary<long, int>();
            try
            {
                foreach (Element element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                {
                    try
                    {
                        foreach (ElementId mid in element.GetMaterialIds(false))
                        {
                            long key = Eid(mid);
                            usage[key] = (usage.ContainsKey(key) ? usage[key] : 0) + 1;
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
            Func<long, string> fill = id =>
            {
                string n;
                return fillNames.TryGetValue(id, out n) ? n : "";
            };
            var rows = new List<SmRow>();
            foreach (Material mat in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(Material))).OfType<Material>())
            {
                long mid = Eid(mat.Id);
                string name = ElementName(mat);
                if (name.Length == 0) continue;
                Func<Func<string>, string> safe = fn =>
                {
                    try { return fn(); } catch (Exception) { return ""; }
                };
                string colour = safe(() => ColourText(mat.Color));
                string surfaceColour = safe(() => ColourText(mat.SurfaceForegroundPatternColor));
                string cutColour = safe(() => ColourText(mat.CutForegroundPatternColor));
                string surfacePattern = safe(() => fill(Eid(mat.SurfaceForegroundPatternId)));
                string cutPattern = safe(() => fill(Eid(mat.CutForegroundPatternId)));
                string transparency = safe(() => mat.Transparency.ToString(Inv));
                string shininess = safe(() => mat.Shininess.ToString(Inv));
                string smoothness = safe(() => mat.Smoothness.ToString(Inv));
                int uses = usage.ContainsKey(mid) ? usage[mid] : 0;
                var values = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "Name", name },
                    { "Class", safe(() => S(mat.MaterialClass)) },
                    { "Category", safe(() => S(mat.MaterialCategory)) },
                    { "Colour", colour },
                    { "Transparency", transparency },
                    { "Shininess", shininess },
                    { "Smoothness", smoothness },
                    { "SurfacePattern", surfacePattern },
                    { "SurfaceColour", surfaceColour },
                    { "CutPattern", cutPattern },
                    { "CutColour", cutColour },
                    { "Uses", uses },
                    { "Status", uses == 0 ? "Unused" : "OK" },
                    { "ElemId", mid.ToString(Inv) },
                };
                rows.Add(new SmRow
                {
                    Id = mid,
                    Name = name,
                    Usage = uses,
                    Signature = "MAT||" + colour.ToLowerInvariant() + "||" + transparency + "||" + surfacePattern.ToLowerInvariant() + "||" +
                                surfaceColour.ToLowerInvariant() + "||" + cutPattern.ToLowerInvariant() + "||" + cutColour.ToLowerInvariant(),
                    Status = (string)values["Status"],
                    Values = values,
                });
            }
            return rows.OrderBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static SmResult WriteMaterialChanges(Document doc, IList<SmRow> rows, Dictionary<long, SmChange> pending)
        {
            var result = new SmResult();
            var lines = result.Lines;
            var snapshot = ById(rows);
            var names = NameSet(rows);
            var fillLookup = new Dictionary<string, ElementId>(StringComparer.Ordinal);
            foreach (Element fp in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement))))
                fillLookup[ElementName(fp).Trim().ToLowerInvariant()] = fp.Id;

            foreach (long mid in pending.Keys.OrderBy(x => x).ToList())
            {
                SmChange change = pending[mid];
                SmRow row;
                snapshot.TryGetValue(mid, out row);
                var mat = doc.GetElement(Id(mid)) as Material;
                if (row == null || mat == null)
                {
                    lines.Add("Skipped material id " + mid + " - no longer in the model");
                    continue;
                }
                string why;
                if (!IsWritable(doc, mat, out why))
                {
                    lines.Add("Skipped \"" + row.Name + "\" - " + why);
                    continue;
                }
                var done = new List<string>();
                Rename(row, change, "Name", names, n => mat.Name = n, done, lines);

                foreach (var pair in new[] { Tuple.Create<string, Action<string>>("Class", v => mat.MaterialClass = v),
                                             Tuple.Create<string, Action<string>>("Category", v => mat.MaterialCategory = v) })
                {
                    if (!change.Has(pair.Item1)) continue;
                    try
                    {
                        pair.Item2(S(change.Get(pair.Item1)).Trim());
                        done.Add(pair.Item1.ToLowerInvariant() + " -> " + change.Get(pair.Item1));
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": " + pair.Item1 + " not changed - " + ex.Message);
                    }
                }
                foreach (var pair in new[] { Tuple.Create<string, Action<Color>>("Colour", c => mat.Color = c),
                                             Tuple.Create<string, Action<Color>>("SurfaceColour", c => mat.SurfaceForegroundPatternColor = c),
                                             Tuple.Create<string, Action<Color>>("CutColour", c => mat.CutForegroundPatternColor = c) })
                {
                    if (!change.Has(pair.Item1)) continue;
                    try
                    {
                        pair.Item2(ParseColour(change.Get(pair.Item1)));
                        done.Add(pair.Item1 + " -> " + change.Get(pair.Item1));
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": " + pair.Item1 + " not changed - " + ex.Message);
                    }
                }
                foreach (var spec in new[] { Tuple.Create<string, Action<int>, int, int>("Transparency", v => mat.Transparency = v, 0, 100),
                                             Tuple.Create<string, Action<int>, int, int>("Shininess", v => mat.Shininess = v, 0, 128),
                                             Tuple.Create<string, Action<int>, int, int>("Smoothness", v => mat.Smoothness = v, 0, 100) })
                {
                    if (!change.Has(spec.Item1)) continue;
                    try
                    {
                        int value = RoundInt(Float(change.Get(spec.Item1)));
                        if (value < spec.Item3 || value > spec.Item4) throw new Exception("must be " + spec.Item3 + "-" + spec.Item4);
                        spec.Item2(value);
                        done.Add(spec.Item1.ToLowerInvariant() + " -> " + value);
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": " + spec.Item1 + " not changed - " + ex.Message);
                    }
                }
                foreach (var pair in new[] { Tuple.Create<string, Action<ElementId>>("SurfacePattern", id => mat.SurfaceForegroundPatternId = id),
                                             Tuple.Create<string, Action<ElementId>>("CutPattern", id => mat.CutForegroundPatternId = id) })
                {
                    if (!change.Has(pair.Item1)) continue;
                    string wanted = S(change.Get(pair.Item1)).Trim();
                    ElementId pid;
                    if (!fillLookup.TryGetValue(wanted.ToLowerInvariant(), out pid))
                    {
                        lines.Add("\"" + row.Name + "\": " + pair.Item1 + " not changed - \"" + wanted + "\" is not a fill pattern in this project");
                        continue;
                    }
                    try
                    {
                        pair.Item2(pid);
                        done.Add(pair.Item1 + " -> " + wanted);
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": " + pair.Item1 + " not changed - " + ex.Message);
                    }
                }
                if (done.Count > 0)
                {
                    result.Ids.Add(mid);
                    lines.Add((change.Has("Name") ? change.Get("Name") : row.Name) + ": " + string.Join("; ", done));
                }
            }
            return result;
        }

        /// <summary>Repoint every material-valued parameter from the dropped materials to the kept one. Caller owns the transaction.</summary>
        public static SmResult MergeMaterials(Document doc, IList<SmRow> rows, long keepId, IList<long> dropIds, bool deleteAfter = true)
        {
            var lines = new List<string>();
            var byId = ById(rows);
            SmRow keep;
            if (!byId.TryGetValue(keepId, out keep)) return SmResult.Abort("Merge aborted - the kept material is no longer in the model.");
            var dropSet = new HashSet<long>(dropIds);
            ElementId keepEid = Id(keepId);
            int moved = 0, touched = 0, failed = 0;
            var elements = new List<Element>();
            try
            {
                elements.AddRange(new FilteredElementCollector(doc).WhereElementIsNotElementType().ToElements());
                elements.AddRange(new FilteredElementCollector(doc).WhereElementIsElementType().ToElements());
            }
            catch (Exception)
            {
                elements = new List<Element>();
            }
            foreach (Element element in elements)
            {
                HashSet<long> mids;
                try { mids = new HashSet<long>(element.GetMaterialIds(false).Select(Eid)); } catch (Exception) { continue; }
                if (!mids.Overlaps(dropSet)) continue;
                bool hit = false;
                try
                {
                    foreach (Parameter param in element.Parameters)
                    {
                        try
                        {
                            if (param.StorageType != StorageType.ElementId || param.IsReadOnly) continue;
                            if (!dropSet.Contains(Eid(param.AsElementId()))) continue;
                            param.Set(keepEid);
                            moved++;
                            hit = true;
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                catch (Exception)
                {
                }
                if (hit) touched++;
                else failed++;
            }
            lines.Add("Repointed " + moved + " material parameter(s) across " + touched + " element(s) onto \"" + keep.Name + "\".");
            if (failed > 0)
                lines.Add(failed + " element(s) reference a replaced material through geometry or a read-only parameter (compound " +
                          "structure layers, paint) and could not be repointed from the API.");
            var deleted = new List<long>();
            if (deleteAfter)
            {
                if (failed > 0)
                {
                    lines.Add("Not deleting the replaced materials while " + failed + " element(s) still reference them.");
                }
                else
                {
                    var names = rows.Where(r => dropSet.Contains(r.Id)).ToDictionary(r => r.Id, r => r.Name);
                    SmResult del = DeleteElements(doc, dropIds, "Material", names);
                    lines.AddRange(del.Lines);
                    deleted = del.Ids;
                }
            }
            return new SmResult(lines, deleted);
        }
    }
}
