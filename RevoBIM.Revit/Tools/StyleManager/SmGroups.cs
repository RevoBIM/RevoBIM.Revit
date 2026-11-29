using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

using static RevoBIM.Tools.StyleManager.SmCore;

namespace RevoBIM.Tools.StyleManager
{
    /// <summary>
    /// Group-aware editing. Revit refuses to modify an element inside a group and has no "edit group" API, so
    /// one instance is ungrouped, changed, grouped back up under the original type name, and every other
    /// instance of the old type is repointed onto the rebuilt one.
    /// </summary>
    public static class SmGroups
    {
        /// <summary>The group instance an element sits in, or null.</summary>
        public static long? GroupInstanceId(Element element)
        {
            ElementId gid;
            try { gid = element.GroupId; } catch (Exception) { return null; }
            if (gid == null || gid == ElementId.InvalidElementId || Eid(gid) <= 0) return null;
            return Eid(gid);
        }

        /// <summary>(elements not in a group, {group instance id: [element ids]})</summary>
        public static List<Element> SplitByGroup(IEnumerable<Element> elements, out Dictionary<long, List<long>> grouped)
        {
            var free = new List<Element>();
            grouped = new Dictionary<long, List<long>>();
            foreach (Element element in elements)
            {
                long? gid = GroupInstanceId(element);
                if (gid == null)
                {
                    free.Add(element);
                    continue;
                }
                List<long> list;
                if (!grouped.TryGetValue(gid.Value, out list))
                {
                    list = new List<long>();
                    grouped[gid.Value] = list;
                }
                list.Add(Eid(element.Id));
            }
            return free;
        }

        static string GroupTypeName(Document doc, ElementId typeId)
        {
            try { return S(doc.GetElement(typeId).Name); } catch (Exception) { return ""; }
        }

        static bool HasAttachedDetailGroups(Document doc, ElementId typeId)
        {
            try
            {
                var gtype = doc.GetElement(typeId) as GroupType;
                return gtype != null && gtype.GetAvailableAttachedDetailGroupTypeIds().Count > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Change elements that live inside a group, keeping the group. Returns (new instance id, new type id).</summary>
        public static Tuple<ElementId, ElementId> EditInsideGroup(Document doc, long groupId, IList<long> targetIds,
                                                                  Action<Element> apply, List<string> lines, int depth = 0)
        {
            var group = doc.GetElement(Id(groupId)) as Group;
            if (group == null) throw new Exception("group " + groupId + " no longer exists");
            ElementId typeId = group.GetTypeId();
            string originalName = GroupTypeName(doc, typeId);
            if (HasAttachedDetailGroups(doc, typeId))
                throw new Exception("\"" + originalName + "\" has attached detail groups, which would be detached by ungrouping");

            var others = new List<Group>();
            try
            {
                foreach (Group other in new FilteredElementCollector(doc).OfClass(typeof(Group)).WhereElementIsNotElementType().OfType<Group>())
                    if (Eid(other.GetTypeId()) == Eid(typeId) && Eid(other.Id) != groupId) others.Add(other);
            }
            catch (Exception)
            {
                others = new List<Group>();
            }

            bool wasPinned = false;
            try
            {
                wasPinned = group.Pinned;
                if (wasPinned) group.Pinned = false;
            }
            catch (Exception)
            {
                wasPinned = false;
            }

            var memberIds = group.UngroupMembers().ToList();
            doc.Regenerate();

            var nested = new Dictionary<long, List<long>>();
            foreach (long tid in targetIds)
            {
                Element element = doc.GetElement(Id(tid));
                if (element == null) continue;
                long? inner = GroupInstanceId(element);
                if (inner != null && depth < 4)
                {
                    List<long> list;
                    if (!nested.TryGetValue(inner.Value, out list))
                    {
                        list = new List<long>();
                        nested[inner.Value] = list;
                    }
                    list.Add(tid);
                }
                else
                {
                    apply(element);
                }
            }
            foreach (var kv in nested)
            {
                var rebuilt = EditInsideGroup(doc, kv.Key, kv.Value, apply, lines, depth + 1);
                memberIds = memberIds.Where(i => Eid(i) != kv.Key).ToList();
                memberIds.Add(rebuilt.Item1);
            }
            doc.Regenerate();

            var ids = memberIds.Where(e => doc.GetElement(e) != null).ToList();
            Group newGroup = doc.Create.NewGroup(ids);
            ElementId newTypeId = newGroup.GetTypeId();

            foreach (Group other in others)
            {
                try { other.ChangeTypeId(newTypeId); }
                catch (Exception ex)
                {
                    lines.Add("  Could not move another instance of \"" + originalName + "\" onto the rebuilt group: " + ex.Message);
                }
            }

            if (originalName.Length > 0)
            {
                try { doc.Delete(typeId); } catch (Exception) { }
                try
                {
                    doc.GetElement(newTypeId).Name = originalName;
                }
                catch (Exception)
                {
                    try
                    {
                        var taken = new HashSet<string>(StringComparer.Ordinal);
                        foreach (Element gt in new FilteredElementCollector(doc).OfClass(typeof(GroupType)))
                            taken.Add(S(gt.Name).ToLowerInvariant());
                        doc.GetElement(newTypeId).Name = UniqueNameIn(originalName, taken);
                        lines.Add("  Group \"" + originalName + "\" was rebuilt but the original name was still in use, so it was numbered.");
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            try { if (wasPinned) newGroup.Pinned = true; } catch (Exception) { }
            return Tuple.Create(newGroup.Id, newTypeId);
        }

        /// <summary>Run apply over grouped elements, one instance per group type. Returns (changed, skipped).</summary>
        public static Tuple<int, int> ApplyToGrouped(Document doc, Dictionary<long, List<long>> grouped, Action<Element> apply,
                                                     List<string> lines, string thing = "element")
        {
            int changed = 0;
            int skipped = 0;
            var handled = new HashSet<long>();
            foreach (long gid in grouped.Keys.OrderBy(x => x).ToList())
            {
                List<long> targets = grouped[gid];
                var group = doc.GetElement(Id(gid)) as Group;
                if (group == null) continue;
                long typeId = Eid(group.GetTypeId());
                string name = GroupTypeName(doc, group.GetTypeId());
                if (handled.Contains(typeId))
                {
                    changed += targets.Count;
                    continue;
                }
                using (var sub = new SubTransaction(doc))
                {
                    sub.Start();
                    try
                    {
                        var rebuilt = EditInsideGroup(doc, gid, targets, apply, lines);
                        sub.Commit();
                        handled.Add(typeId);
                        handled.Add(Eid(rebuilt.Item2));
                        changed += targets.Count;
                        lines.Add("  Group \"" + name + "\": " + targets.Count + " " + thing + "(s) changed, group kept together.");
                    }
                    catch (Exception ex)
                    {
                        try { sub.RollBack(); } catch (Exception) { }
                        skipped += targets.Count;
                        lines.Add("  Group \"" + name + "\" left untouched (" + targets.Count + " " + thing + "(s) skipped) - " + ex.Message);
                    }
                }
            }
            return Tuple.Create(changed, skipped);
        }

        /// <summary>Apply to every element, rebuilding groups for the grouped ones. Returns (moved, failed).</summary>
        public static Tuple<int, int> ApplyAll(Document doc, List<Element> affected, Action<Element> apply, List<string> lines,
                                               string thing, string failVerb, string groupedLine)
        {
            Dictionary<long, List<long>> grouped;
            var free = SplitByGroup(affected, out grouped);
            int moved = 0;
            int failed = 0;
            foreach (Element element in free)
            {
                try
                {
                    apply(element);
                    moved++;
                }
                catch (Exception ex)
                {
                    failed++;
                    lines.Add("  Could not " + failVerb + " " + Eid(element.Id) + " - " + ex.Message);
                }
            }
            if (grouped.Count > 0)
            {
                lines.Add(string.Format(groupedLine, grouped.Values.Sum(v => v.Count)));
                var r = ApplyToGrouped(doc, grouped, apply, lines, thing);
                moved += r.Item1;
                failed += r.Item2;
            }
            return Tuple.Create(moved, failed);
        }
    }
}
