using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.Exceptions;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

using InvalidOperationException = System.InvalidOperationException;
using OperationCanceledException = Autodesk.Revit.Exceptions.OperationCanceledException;

namespace RevoBIM.Tools.MepSystemManager
{
    public static partial class MsmOps
    {
        private static long E(ElementId id)
        {
            return MsmModel.Eid(id);
        }

        private static Element Get(Document doc, long number)
        {
            return doc.GetElement(MsmModel.MakeId(number));
        }

        /// <summary>A pipe's (or round duct's, or conduit's) diameter in mm, or null where it has none.</summary>
        public static double? DiameterMm(Element element)
        {
            try
            {
                var curve = element as MEPCurve;
                if (curve == null) return null;
                return MsmCore.FeetToMm(curve.Diameter);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static readonly string[] ChangeLists =
        {
            "failed", "locked", "not_restored", "size_changed", "fitting_failed", "wrong_kind", "group_skipped", "groups_reclosed", "log_ok",
            "log_err", "accessories_left", "disconnected",
        };

        private static readonly string[] ChangeCounts =
        {
            "changed", "fittings_swapped", "fittings_left", "already", "values_restored", "replaced_fittings", "accessories_resized", "fittings_already",
            "resized", "to_resize", "accessories_seen", "retried",
        };

        /// <summary>Change the type of the given elements, keeping the parameter data chosen in Settings (change_type_job).</summary>
        public static Action<UIApplication, MsmJob> ChangeTypeJob(List<long> pipeIds, long typeId, MsmSettings settings, Dictionary<long, double> sizeMap)
        {
            List<string> retain = MsmCore.SplitList(settings.Get("retain", ""));
            bool keepSize = MsmCore.ToBool(settings.Get("keep_size"));
            bool swap = MsmCore.ToBool(settings.Get("swap_fittings"));
            string domain = settings.Domain;
            return (uiapp, result) =>
            {
                Document doc = uiapp.ActiveUIDocument.Document;
                ElementId target = MsmModel.MakeId(typeId);
                Element pipeType = doc.GetElement(target);
                MsmJob data = result;
                foreach (string key in ChangeLists) data[key] = new List<string>();
                foreach (string key in ChangeCounts) data[key] = 0;
                data["swapped_ids"] = new List<long>();
                data["_accessory_ids"] = new List<long>();
                if (pipeType == null)
                {
                    result.Error = "The chosen type no longer exists.";
                    return;
                }
                string toName = MsmModel.ElemName(pipeType);
                var todo = new List<long>();
                var wanted = new List<long>();
                var before = new Dictionary<long, KeyValuePair<string, double?>>();
                var groupPlans = new Dictionary<long, GroupPlan>();

                Action<long, Element> consider = (number, pipe) =>
                {
                    if (before.ContainsKey(number) || pipe == null) return;
                    wanted.Add(number);
                    double? dia = DiameterMm(pipe);
                    before[number] = new KeyValuePair<string, double?>(MsmModel.ElemName(doc.GetElement(pipe.GetTypeId())), dia);
                    double mapped;
                    bool resize = sizeMap != null && sizeMap.TryGetValue(number, out mapped) && dia != null && Math.Abs(dia.Value - mapped) > 0.5;
                    if (E(pipe.GetTypeId()) == typeId && !resize) data.Add("already");
                    else todo.Add(number);
                };

                foreach (long number in pipeIds)
                {
                    Element pipe = Get(doc, number);
                    if (pipe == null) continue;
                    if (!MsmModel.Accepts(pipeType, pipe))
                    {
                        string kind = MsmModel.ElementKind(pipe);
                        string tkind = MsmModel.TypeKind(pipeType);
                        data.L("wrong_kind").Add(number + " - " + (kind.Length > 0 ? kind : "element") + " cannot take a " +
                                                 (tkind.Length > 0 ? tkind : "different") + " type");
                        continue;
                    }
                    int instances;
                    bool nested;
                    Group group = MsmModel.GroupOf(doc, pipe, out instances, out nested);
                    if (group != null)
                    {
                        if (nested)
                        {
                            string why;
                            MsmCore.GroupDecision(true, "", out why);
                            data.L("group_skipped").Add(number + " - " + why);
                            continue;
                        }
                        long tid = E(group.GroupType.Id);
                        GroupPlan plan;
                        if (!groupPlans.TryGetValue(tid, out plan)) groupPlans[tid] = plan = new GroupPlan { Type = group.GroupType };
                        long gid = E(group.Id);
                        plan.Copies[gid] = group;
                        List<long> picked;
                        if (!plan.Picked.TryGetValue(gid, out picked)) plan.Picked[gid] = picked = new List<long>();
                        picked.Add(number);
                        continue;
                    }
                    consider(number, pipe);
                }

                List<GroupWork> groups = PlanGroups(doc, groupPlans, sizeMap, data, consider);

                var fittings = new List<long>();
                if (swap)
                {
                    var changing = new HashSet<long>(wanted);
                    var seen = new HashSet<long>();
                    foreach (long number in wanted)
                    {
                        Element pipe = Get(doc, number);
                        if (pipe == null) continue;
                        foreach (Element owner in MsmModel.Neighbours(pipe))
                        {
                            long oid = E(owner.Id);
                            if (seen.Contains(oid) || !MsmModel.IsFitting(owner)) continue;
                            seen.Add(oid);
                            var around = MsmModel.Neighbours(owner).Where(MsmModel.IsCurve).Select(n => (long?)E(n.Id));
                            if (MsmCore.FittingSwapAllowed(around, changing)) fittings.Add(oid);
                            else data.Add("fittings_left");
                        }
                    }
                }

                Dictionary<long, AttachedSnap> attached = SnapshotAttached(doc, todo, retain);
                Dictionary<long, string> locked = Borrow(doc, todo.Concat(fittings).Concat(attached.Keys).Distinct().OrderBy(n => n));
                foreach (var pair in locked) data.L("locked").Add(pair.Key + " - held by " + pair.Value);
                todo = todo.Where(n => !locked.ContainsKey(n)).ToList();
                fittings = fittings.Where(n => !locked.ContainsKey(n)).ToList();
                foreach (long number in attached.Keys.ToList())
                    if (locked.ContainsKey(number)) attached.Remove(number);

                var pipeSnaps = new Dictionary<long, Dictionary<string, KeyValuePair<string, object>>>();
                foreach (long number in todo)
                {
                    var values = SnapshotParams(Get(doc, number), retain);
                    if (values.Count > 0) pipeSnaps[number] = values;
                }

                Dictionary<long, KeyValuePair<ElementId, string>> slotParts = domain == "cont" ? SlotPartsFor(doc, fittings, pipeType) : null;
                Func<long, KeyValuePair<ElementId, string>?> slotOf = n =>
                {
                    KeyValuePair<ElementId, string> slot;
                    if (slotParts != null && slotParts.TryGetValue(n, out slot)) return slot;
                    return null;
                };

                List<GroupWork> opened = new List<GroupWork>();
                using (var tg = new TransactionGroup(doc, "RevoBIM MEP System Manager - Change Type"))
                {
                    tg.Start();
                    try
                    {
                        opened = OpenGroups(doc, groups, data);
                        bool allowDisconnect = MsmCore.ToBool(settings.Get("allow_disconnect"));
                        string mode = settings.Get("fitting_mode", "size_second");
                        if (!swap) mode = "none";
                        data["fitting_mode"] = mode;
                        Dictionary<long, List<long>> byPipe = mode == "together" || mode == "size_second"
                            ? FittingsByPipe(doc, fittings, new HashSet<long>(todo)) : new Dictionary<long, List<long>>();
                        if (mode == "size_second")
                        {
                            ChangeBatches(doc, todo, target, true, data, null, mode, byPipe, pipeType, slotParts, true, allowDisconnect);
                            List<long> resize = MsmCore.PipesToResize(before, sizeMap);
                            data["to_resize"] = resize.Count;
                            if (resize.Count > 0)
                            {
                                ChangeBatches(doc, resize, target, false, data, sizeMap, mode, byPipe, pipeType, slotParts, false, allowDisconnect);
                                var sizes = new Dictionary<long, double>();
                                foreach (long number in resize)
                                {
                                    double? dia = DiameterMm(Get(doc, number));
                                    if (dia != null) sizes[number] = dia.Value;
                                }
                                List<long> again = MsmCore.RetryCandidates(MsmCore.StillWrongSize(sizes, sizeMap), data.L("failed"));
                                data["retried"] = again.Count;
                                if (again.Count > 0)
                                    ChangeBatches(doc, again, target, false, data, sizeMap, mode, byPipe, pipeType, slotParts, false, allowDisconnect);
                            }
                        }
                        else
                        {
                            ChangeBatches(doc, todo, target, keepSize, data, sizeMap, mode, byPipe, pipeType, slotParts, true, allowDisconnect);
                        }
                        try
                        {
                            if (mode == "after")
                            {
                                foreach (long number in fittings) SwapFitting(doc, number, pipeType, data, slotOf(number));
                            }
                            else if (mode == "together" || mode == "size_second")
                            {
                                var done = new HashSet<long>(data.Ids("swapped_ids"));
                                foreach (long number in fittings)
                                    if (!done.Contains(number)) SwapFitting(doc, number, pipeType, data, slotOf(number));
                            }
                        }
                        catch (Exception error)
                        {
                            data.L("fitting_failed").Add("swapping the fittings stopped: " + error.Message);
                        }
                        try
                        {
                            RestorePass(doc, pipeSnaps, attached, data);
                        }
                        catch (Exception error)
                        {
                            data.L("not_restored").Add("putting the values back stopped: " + error.Message);
                        }
                        try
                        {
                            var sized = new Dictionary<long, KeyValuePair<double?, double?>>();
                            foreach (long number in wanted)
                            {
                                double? now = DiameterMm(Get(doc, number));
                                if (now == null) continue;
                                KeyValuePair<string, double?> was;
                                sized[number] = new KeyValuePair<double?, double?>(before.TryGetValue(number, out was) ? was.Value : null, now);
                            }
                            ResizeAccessories(doc, sized, data, MsmCore.SplitList(settings.Get("accessory_params", "")));
                        }
                        catch (Exception error)
                        {
                            data.L("accessories_left").Add("the accessories stopped: " + error.Message);
                        }
                        CloseGroups(doc, opened, data);
                        tg.Assimilate();
                    }
                    catch (Exception error)
                    {
                        try
                        {
                            CloseGroups(doc, opened, data);
                        }
                        catch (Exception)
                        {
                        }
                        try
                        {
                            tg.Assimilate();
                        }
                        catch (Exception)
                        {
                            RollBackIfOpen(tg);
                        }
                        data.L("failed").Add("the run stopped: " + error.Message);
                        result["stopped"] = error.Message;
                        result["_stopped_at"] = error.ToString();
                    }
                }

                if (data.S("fitting_mode") == "reapply" && (todo.Count > 0 || fittings.Count > 0))
                {
                    if (!ReapplyTypeCommand(uiapp, todo.Concat(fittings).ToList(), data))
                        foreach (long number in fittings) SwapFitting(doc, number, pipeType, data, slotOf(number));
                }

                int onType = wanted.Count(n =>
                {
                    Element pipe = Get(doc, n);
                    return pipe != null && E(pipe.GetTypeId()) == typeId;
                });
                data["on_type"] = onType;
                data["asked"] = wanted.Count;
                ChangeLog(doc, wanted, before, typeId, toName, sizeMap, keepSize, data);
            };
        }

        // ---------------- groups

        private sealed class GroupPlan
        {
            public GroupType Type;
            public readonly Dictionary<long, Group> Copies = new Dictionary<long, Group>();
            public readonly Dictionary<long, List<long>> Picked = new Dictionary<long, List<long>>();
        }

        private sealed class OtherCopy
        {
            public long Id;
            public List<KeyValuePair<long, double[]>> Points;
            public double[][] Extents;
        }

        private sealed class GroupWork
        {
            public string Name;
            public ElementId TypeId;
            public Group Group;
            public List<OtherCopy> Others = new List<OtherCopy>();
            public Dictionary<long, List<long>> Via = new Dictionary<long, List<long>>();
            public List<long> Members = new List<long>();
            public bool Closed;
        }

        private static readonly double GroupMatchFt = 10.0 / 304.8;
        private static readonly double GroupMovedFt = 250.0 / 304.8;

        private static List<KeyValuePair<long, double[]>> MemberPoints(Document doc, Group group)
        {
            var output = new List<KeyValuePair<long, double[]>>();
            foreach (long member in MsmModel.GroupMembers(group))
            {
                Element element = Get(doc, member);
                if (element == null || !MsmModel.IsCurve(element)) continue;
                double[] point = MsmModel.MidPoint(element);
                if (point != null) output.Add(new KeyValuePair<long, double[]>(member, point));
            }
            return output;
        }

        private static Dictionary<long, double[]> MemberFrame(Document doc, Group group, out double[] centre, out double angle)
        {
            var points = MemberPoints(doc, group);
            centre = MsmCore.LocalFrame(points.Select(p => p.Value).ToList(), out angle);
            var local = new Dictionary<long, double[]>();
            if (centre != null)
                foreach (var pair in points) local[pair.Key] = MsmCore.ToLocal(pair.Value, centre, angle);
            return local;
        }

        private static Dictionary<long, List<long>> FittingsByPipe(Document doc, IEnumerable<long> fittings, HashSet<long> changing)
        {
            var output = new Dictionary<long, List<long>>();
            foreach (long number in fittings)
            {
                Element fitting = Get(doc, number);
                if (fitting == null) continue;
                foreach (Element owner in MsmModel.Neighbours(fitting))
                {
                    long oid = E(owner.Id);
                    if (!changing.Contains(oid)) continue;
                    List<long> list;
                    if (!output.TryGetValue(oid, out list)) output[oid] = list = new List<long>();
                    list.Add(number);
                }
            }
            return output;
        }

        private static List<long> FittingsFor(Dictionary<long, List<long>> byPipe, IEnumerable<long> numbers)
        {
            var output = new List<long>();
            foreach (long number in numbers)
            {
                List<long> list;
                if (!byPipe.TryGetValue(number, out list)) continue;
                foreach (long fid in list)
                    if (!output.Contains(fid)) output.Add(fid);
            }
            return output;
        }

        private static List<GroupWork> PlanGroups(Document doc, Dictionary<long, GroupPlan> groupPlans, Dictionary<long, double> sizeMap, MsmJob data,
                                                  Action<long, Element> consider)
        {
            var work = new List<GroupWork>();
            foreach (var pair in groupPlans)
            {
                long tid = pair.Key;
                GroupPlan plan = pair.Value;
                string name = MsmModel.ElemName(plan.Type);
                List<long> copies;
                try
                {
                    copies = new List<long>();
                    foreach (Group g in plan.Type.Groups) copies.Add(E(g.Id));
                }
                catch (Exception)
                {
                    copies = plan.Copies.Keys.ToList();
                }
                Dictionary<long, string> held = Borrow(doc, copies.Concat(new[] { tid }).Distinct().OrderBy(n => n));
                if (held.Count > 0)
                {
                    string owner = held.Values.Distinct().OrderBy(o => o, StringComparer.Ordinal).First();
                    string why;
                    MsmCore.GroupDecision(false, owner, out why);
                    foreach (List<long> ids in plan.Picked.Values)
                        foreach (long number in ids) data.L("group_skipped").Add(number + " - " + why);
                    continue;
                }
                long edited = plan.Picked.OrderByDescending(p => p.Value.Count).First().Key;
                Group group = plan.Copies[edited];
                double[] c0;
                double a0;
                Dictionary<long, double[]> local = MemberFrame(doc, group, out c0, out a0);
                foreach (long number in plan.Picked[edited]) consider(number, Get(doc, number));
                var via = new Dictionary<long, List<long>>();
                foreach (var picked in plan.Picked)
                {
                    if (picked.Key == edited) continue;
                    double[] centre;
                    double angle;
                    MemberFrame(doc, plan.Copies[picked.Key], out centre, out angle);
                    foreach (long number in picked.Value)
                    {
                        double[] point = MsmModel.MidPoint(Get(doc, number));
                        long? match = null;
                        if (point != null && centre != null) match = MsmCore.Counterpart(MsmCore.ToLocal(point, centre, angle), local, GroupMatchFt);
                        if (match == null)
                        {
                            data.L("group_skipped").Add(number + " - no matching pipe in the copy of group '" + name + "' being edited");
                            continue;
                        }
                        double size;
                        if (sizeMap != null && sizeMap.TryGetValue(number, out size) && !sizeMap.ContainsKey(match.Value)) sizeMap[match.Value] = size;
                        consider(match.Value, Get(doc, match.Value));
                        List<long> list;
                        if (!via.TryGetValue(picked.Key, out list)) via[picked.Key] = list = new List<long>();
                        list.Add(number);
                    }
                }
                var others = new List<OtherCopy>();
                foreach (long cid in copies)
                {
                    if (cid == edited) continue;
                    var copy = Get(doc, cid) as Group;
                    if (copy == null) continue;
                    others.Add(new OtherCopy { Id = cid, Points = MemberPoints(doc, copy), Extents = MsmModel.Extents(copy) });
                }
                work.Add(new GroupWork { Name = name, TypeId = plan.Type.Id, Group = group, Others = others, Via = via });
            }
            return work;
        }

        private static List<GroupWork> OpenGroups(Document doc, List<GroupWork> work, MsmJob data)
        {
            var opened = new List<GroupWork>();
            if (work.Count == 0) return opened;
            using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - open groups")))
            {
                t.Start();
                try
                {
                    foreach (GroupWork item in work)
                    {
                        try
                        {
                            long gid = E(item.Group.Id);
                            try
                            {
                                item.Members = item.Group.UngroupMembers().Select(E).ToList();
                                opened.Add(item);
                            }
                            catch (Exception error)
                            {
                                data.L("failed").Add(gid + " - its group could not be opened: " + error.Message);
                            }
                        }
                        catch (Exception)
                        {
                        }
                    }
                    t.Commit();
                }
                catch (Exception)
                {
                    RollBackIfOpen(t);
                    throw;
                }
            }
            return opened;
        }

        private static List<long> GroupReplacements(Document doc, IEnumerable<long> alive, IEnumerable<long> known)
        {
            var knownSet = new HashSet<long>(known ?? new long[0]);
            var found = new List<long>();
            foreach (long number in alive)
            {
                Element element = Get(doc, number);
                if (element == null) continue;
                foreach (Element owner in MsmModel.Neighbours(element))
                {
                    try
                    {
                        long oid = E(owner.Id);
                        if (knownSet.Contains(oid) || found.Contains(oid)) continue;
                        if (E(owner.GroupId) > 0) continue;
                        if (!(MsmModel.IsCurve(owner) || MsmModel.IsFittingOrAccessory(owner))) continue;
                        found.Add(oid);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return found;
        }

        private static Group RebuildGroup(Document doc, GroupWork item, MsmJob data)
        {
            string name = item.Name;
            List<long> alive = item.Members.Where(n => Get(doc, n) != null).ToList();
            List<long> replacements = GroupReplacements(doc, alive, item.Members);
            List<long> members = MsmCore.GroupMembersNow(item.Members, alive, replacements);
            if (replacements.Count > 0)
                data.L("groups_reclosed").Add(name + " - " + replacements.Count + " element" + (replacements.Count == 1 ? "" : "s") +
                                              " Revit replaced during the change went back into the group");
            var refused = new List<long>();
            while (members.Count > 0)
            {
                using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - close group")))
                {
                    t.Start();
                    try
                    {
                        Group newGroup = doc.Create.NewGroup(IdList(members));
                        if (Committed(t.Commit()))
                        {
                            if (refused.Count > 0)
                                data.L("failed").Add("group '" + name + "' - " + refused.Count + " element" + (refused.Count == 1 ? "" : "s") +
                                                     " Revit would not take back into it: " + string.Join(", ", refused.Take(20)));
                            return newGroup;
                        }
                        throw new InvalidOperationException("Revit rolled the group back");
                    }
                    catch (Exception error)
                    {
                        RollBackIfOpen(t);
                        string text = error.Message ?? "";
                        List<long> named = members.Where(n => text.Contains(n.ToString(CultureInfo.InvariantCulture))).ToList();
                        long drop = named.Count > 0 ? named[0] : members[members.Count - 1];
                        refused.Add(drop);
                        members = members.Where(n => n != drop).ToList();
                    }
                }
            }
            data.L("failed").Add("group '" + name + "' could not be put back together, so its elements are left ungrouped: " +
                                 string.Join(", ", alive.Take(30)));
            return null;
        }

        private static void CloseGroups(Document doc, List<GroupWork> opened, MsmJob data)
        {
            foreach (GroupWork item in opened)
            {
                if (item.Closed) continue;
                item.Closed = true;
                string name = item.Name;
                Group newGroup;
                try
                {
                    newGroup = RebuildGroup(doc, item, data);
                }
                catch (Exception error)
                {
                    data.L("failed").Add("group '" + name + "' - putting it back stopped: " + error.Message);
                    continue;
                }
                if (newGroup == null) continue;
                GroupType newType = newGroup.GroupType;
                var stuck = new List<long>();
                foreach (OtherCopy other in item.Others)
                {
                    if (MoveCopy(doc, other, newType)) continue;
                    stuck.Add(other.Id);
                    data.L("failed").Add(other.Id + " - this copy of group '" + name + "' would not land where it was on the changed group, so it was left as it was");
                }
                using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - name group")))
                {
                    t.Start();
                    try
                    {
                        Element oldType = doc.GetElement(item.TypeId);
                        if (stuck.Count == 0)
                        {
                            try
                            {
                                doc.Delete(item.TypeId);
                            }
                            catch (Exception)
                            {
                            }
                        }
                        else if (oldType != null)
                        {
                            oldType.Name = name + " (copies not changed)";
                        }
                        try
                        {
                            newType.Name = name;
                        }
                        catch (Exception)
                        {
                        }
                        t.Commit();
                    }
                    catch (Exception)
                    {
                        RollBackIfOpen(t);
                    }
                }
                int updated = item.Others.Count - stuck.Count;
                data.L("groups_reclosed").Add(name + " - edited, and " + updated + " of " + item.Others.Count + " other cop" +
                                              (item.Others.Count == 1 ? "y" : "ies") + " updated");
                foreach (var pair in item.Via)
                    foreach (long number in pair.Value)
                    {
                        if (stuck.Contains(pair.Key)) data.L("group_skipped").Add(number + " - its copy of group '" + name + "' was left as it was");
                        else data.L("log_ok").Add(number + " - changed through its group '" + name + "'");
                    }
            }
        }

        private static bool MoveCopy(Document doc, OtherCopy other, GroupType newType)
        {
            var copy = Get(doc, other.Id) as Group;
            if (copy == null || other.Points.Count == 0) return false;
            using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - update group copy")))
            {
                t.Start();
                try
                {
                    copy.GroupType = newType;
                    doc.Regenerate();
                    var was = other.Points.Select(p => p.Value).ToList();
                    var now = MemberPoints(doc, copy).Select(p => p.Value).ToList();
                    Tuple<double, double[], double[]> alignment = MsmCore.AlignTransform(was, now);
                    if (alignment == null)
                    {
                        t.RollBack();
                        return false;
                    }
                    double turn = alignment.Item1;
                    double[] about = alignment.Item2, move = alignment.Item3;
                    if (Math.Abs(turn) > 1e-9)
                    {
                        var centre = new XYZ(about[0], about[1], about[2]);
                        Line axis = Line.CreateBound(centre, new XYZ(centre.X, centre.Y, centre.Z + 1.0));
                        ElementTransformUtils.RotateElement(doc, copy.Id, axis, turn);
                    }
                    if (Math.Abs(move[0]) + Math.Abs(move[1]) + Math.Abs(move[2]) > 1e-9)
                        ElementTransformUtils.MoveElement(doc, copy.Id, new XYZ(move[0], move[1], move[2]));
                    doc.Regenerate();
                    if (MsmCore.BboxMoved(other.Extents, MsmModel.Extents(copy), GroupMovedFt))
                    {
                        t.RollBack();
                        return false;
                    }
                    return Committed(t.Commit());
                }
                catch (Exception)
                {
                    RollBackIfOpen(t);
                    return false;
                }
            }
        }

        // ---------------- accessories

        private static List<MsmCore.FitParam> AccessoryParams(Element element)
        {
            var output = new List<MsmCore.FitParam>();
            try
            {
                foreach (Parameter p in element.Parameters)
                {
                    try
                    {
                        if (p.StorageType != StorageType.Double) continue;
                        output.Add(new MsmCore.FitParam { Name = p.Definition.Name, Value = MsmCore.FeetToMm(p.AsDouble()), Writable = !p.IsReadOnly, Instance = true });
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
                return output;
            }
            try
            {
                Element type = element.Document.GetElement(element.GetTypeId());
                foreach (Parameter p in type.Parameters)
                {
                    try
                    {
                        if (p.StorageType != StorageType.Double) continue;
                        output.Add(new MsmCore.FitParam { Name = p.Definition.Name, Value = MsmCore.FeetToMm(p.AsDouble()), Writable = !p.IsReadOnly, Instance = false });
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

        private static List<Element> AccessoriesNear(Document doc, long number, int depth = 2)
        {
            var found = new List<Element>();
            var seen = new HashSet<long>();
            var edge = new List<Element> { Get(doc, number) };
            for (int step = 0; step < depth; step++)
            {
                var next = new List<Element>();
                foreach (Element element in edge)
                {
                    if (element == null) continue;
                    foreach (Element owner in MsmModel.Neighbours(element))
                    {
                        long oid = E(owner.Id);
                        if (!seen.Add(oid)) continue;
                        if (MsmModel.IsFitting(owner)) next.Add(owner);
                        else if (MsmModel.IsFittingOrAccessory(owner)) found.Add(owner);
                    }
                }
                edge = next;
            }
            return found;
        }

        private static void ResizeAccessories(Document doc, Dictionary<long, KeyValuePair<double?, double?>> sized, MsmJob data, List<string> names)
        {
            var seen = new Dictionary<long, Tuple<Element, double, double>>();
            foreach (var pair in sized)
            {
                double? oldMm = pair.Value.Key, newMm = pair.Value.Value;
                if (oldMm == null || newMm == null || Math.Abs(oldMm.Value - newMm.Value) <= 0.5) continue;
                if (Get(doc, pair.Key) == null) continue;
                foreach (Element owner in AccessoriesNear(doc, pair.Key))
                {
                    long oid = E(owner.Id);
                    if (!seen.ContainsKey(oid)) seen[oid] = Tuple.Create(owner, oldMm.Value, newMm.Value);
                }
            }
            data["accessories_seen"] = seen.Count;
            if (seen.Count == 0) return;
            Dictionary<long, string> locked = Borrow(doc, seen.Keys.OrderBy(n => n));
            foreach (var pair in locked) data.L("locked").Add(pair.Key + " - held by " + pair.Value);
            using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - accessories")))
            {
                t.Start();
                try
                {
                    foreach (var pair in seen)
                    {
                        long number = pair.Key;
                        if (locked.ContainsKey(number)) continue;
                        Element accessory = pair.Value.Item1;
                        double oldMm = pair.Value.Item2, newMm = pair.Value.Item3;
                        List<MsmCore.FitParam> parameters = AccessoryParams(accessory);
                        List<string> left;
                        List<KeyValuePair<string, double>> todo = MsmCore.AccessoryNamedPlan(parameters, names, newMm, out left);
                        if (todo.Count == 0)
                        {
                            List<string> why;
                            todo = MsmCore.AccessorySizePlan(parameters, oldMm, newMm, out why);
                            left = left.Concat(why).ToList();
                        }
                        int done = 0;
                        foreach (var item in todo)
                        {
                            try
                            {
                                accessory.LookupParameter(item.Key).Set(MsmCore.MmToFeet(item.Value));
                                done++;
                            }
                            catch (Exception error)
                            {
                                data.L("accessories_left").Add(number + " - " + item.Key + " would not take the new size (" + error.Message + ")");
                            }
                        }
                        if (done > 0)
                        {
                            data.Add("accessories_resized");
                            data.Ids("_accessory_ids").Add(number);
                        }
                        else if (left.Count > 0)
                        {
                            data.L("accessories_left").Add(number + " - " + string.Join("; ", left));
                        }
                        else
                        {
                            string carried = string.Join(", ", parameters.Where(p => p.Instance).Select(p => p.Name).Take(12));
                            data.L("accessories_left").Add(number + " - none of the named parameters, and no instance size parameter holding " +
                                                           MsmCore.FormatSize(oldMm) + "; it carries: " + (carried.Length > 0 ? carried : "no length parameters"));
                        }
                    }
                    doc.Regenerate();
                    t.Commit();
                }
                catch (Exception error)
                {
                    RollBackIfOpen(t);
                    data.L("accessories_left").Add("resizing the accessories stopped: " + error.Message);
                }
            }
        }

        // ---------------- the change log

        private static readonly string[] ReasonKeys = { "failed", "locked", "fitting_failed", "group_skipped", "not_restored", "wrong_kind", "size_changed" };

        private static bool LeadingId(string line, out long number, out string rest)
        {
            number = 0;
            rest = "";
            string[] head = (line ?? "").Split(new[] { " - " }, 2, StringSplitOptions.None);
            string first = head[0].Trim();
            if (head.Length != 2 || first.Length == 0 || !first.All(char.IsDigit)) return false;
            if (!long.TryParse(first, out number)) return false;
            rest = head[1];
            return true;
        }

        private static void ChangeLog(Document doc, List<long> wanted, Dictionary<long, KeyValuePair<string, double?>> before, long typeId, string toName,
                                      Dictionary<long, double> sizeMap, bool keepSize, MsmJob data)
        {
            var reasons = new SortedDictionary<long, List<string>>();
            foreach (string key in ReasonKeys)
                foreach (string line in data.L(key))
                {
                    long number;
                    string rest;
                    if (!LeadingId(line, out number, out rest)) continue;
                    List<string> list;
                    if (!reasons.TryGetValue(number, out list)) reasons[number] = list = new List<string>();
                    list.Add(rest);
                }
            foreach (long number in reasons.Keys.ToList()) reasons[number] = MsmCore.UniqueReasons(reasons[number]);
            var okIds = new List<long>();
            Action<long, string> reason = (n, text) =>
            {
                List<string> list;
                if (!reasons.TryGetValue(n, out list)) reasons[n] = list = new List<string>();
                list.Add(text);
            };
            foreach (long number in wanted)
            {
                Element pipe = Get(doc, number);
                KeyValuePair<string, double?> was;
                if (!before.TryGetValue(number, out was)) was = new KeyValuePair<string, double?>("", null);
                if (pipe == null)
                {
                    reason(number, "no longer in the model");
                    continue;
                }
                double? now = DiameterMm(pipe);
                double mapped;
                double? expected = sizeMap != null && sizeMap.TryGetValue(number, out mapped) ? mapped : (keepSize ? was.Value : now);
                bool onType = E(pipe.GetTypeId()) == typeId;
                bool rightSize = expected == null || now == null || Math.Abs(now.Value - expected.Value) <= 0.5;
                if (onType && rightSize && !reasons.ContainsKey(number))
                {
                    okIds.Add(number);
                    data.L("log_ok").Add(number + " - " + was.Key + " " + MsmCore.FormatSize(was.Value) + " → " + toName + " " + MsmCore.FormatSize(now));
                }
                else if (!onType && !reasons.ContainsKey(number))
                {
                    reason(number, "still " + MsmModel.ElemName(doc.GetElement(pipe.GetTypeId())));
                }
                else if (!rightSize && !reasons.ContainsKey(number))
                {
                    reason(number, "size is " + MsmCore.FormatSize(now) + ", wanted " + MsmCore.FormatSize(expected));
                }
            }
            foreach (long number in data.Ids("swapped_ids"))
            {
                okIds.Add(number);
                data.L("log_ok").Add(number + " - fitting swapped to the routing preferences");
            }
            foreach (long number in data.Ids("_accessory_ids"))
            {
                okIds.Add(number);
                data.L("log_ok").Add(number + " - accessory resized with its pipe");
            }
            foreach (var pair in reasons)
            {
                string note = "";
                try
                {
                    Element element = Get(doc, pair.Key);
                    if (element != null && MsmModel.IsCurve(element)) note = MsmCore.LengthNote(((LocationCurve)element.Location).Curve.Length);
                }
                catch (Exception)
                {
                    note = "";
                }
                data.L("log_err").Add(pair.Key + " - " + string.Join("; ", pair.Value) + note);
            }
            foreach (string line in data.L("failed"))
            {
                long number;
                string rest;
                if (!LeadingId(line, out number, out rest)) data.L("log_err").Add(line);
            }
            data["failed"] = MsmCore.UniqueReasons(data.L("failed"));
            data["_success_ids"] = okIds.Distinct().OrderBy(n => n).ToList();
            data["_error_ids"] = reasons.Keys.ToList();
            try
            {
                data["_system_ids"] = MsmModel.WholeSystemIds(doc, wanted, "pipe");
            }
            catch (Exception)
            {
                data["_system_ids"] = new List<long>(wanted);
            }
        }

        // ---------------- the chunks

        private static bool PipeChunk(Document doc, List<long> numbers, ElementId target, bool keepSize, MsmJob data, bool batch,
                                      Dictionary<long, double> sizeMap, List<long> fittings, Element pipeType,
                                      Dictionary<long, KeyValuePair<ElementId, string>> slotParts, bool changeType, bool allowDisconnect)
        {
            var pendingSizeChanged = new List<string>();
            var pendingSwapped = new List<long>();
            var pendingFittingFailed = new List<string>();
            int changed = 0, resized = 0, swapped = 0, already = 0;
            TransactionStatus status;
            FailureRecorder recorder;
            using (var t = new Transaction(doc, "RevoBIM MEP System Manager - change type"))
            {
                recorder = Recorded(t, allowDisconnect);
                t.Start();
                try
                {
                    var snaps = new Dictionary<long, Dictionary<string, double>>();
                    foreach (long number in numbers)
                    {
                        Element pipe = Get(doc, number);
                        snaps[number] = MsmModel.SizeState(pipe);
                        if (changeType && !ChangeTypeOf(pipe, target)) throw new InvalidOperationException("type did not change");
                    }
                    doc.Regenerate();
                    var wantedSize = new Dictionary<long, Dictionary<string, double>>();
                    foreach (long number in numbers)
                    {
                        Element pipe = Get(doc, number);
                        double mapped;
                        bool inMap = sizeMap != null && sizeMap.TryGetValue(number, out mapped);
                        if (inMap)
                            wantedSize[number] = new Dictionary<string, double> { { "RBS_PIPE_DIAMETER_PARAM", MsmCore.MmToFeet(sizeMap[number]) } };
                        else wantedSize[number] = snaps[number];
                        if ((keepSize || inMap) && !MsmCore.SizesEqual(wantedSize[number], MsmModel.SizeState(pipe)))
                            MsmModel.SetSizeState(pipe, wantedSize[number]);
                    }
                    doc.Regenerate();
                    foreach (long number in numbers)
                    {
                        Element pipe = Get(doc, number);
                        Dictionary<string, double> now = MsmModel.SizeState(pipe);
                        bool inMap = sizeMap != null && sizeMap.ContainsKey(number);
                        Dictionary<string, double> expected = keepSize || inMap ? wantedSize[number] : now;
                        if (!MsmCore.SizesEqual(expected, now))
                            pendingSizeChanged.Add(number + " - " + MsmModel.SizeLabel(expected) + " became " + MsmModel.SizeLabel(now));
                        if (changeType) changed++;
                        else resized++;
                    }
                    foreach (long number in fittings ?? new List<long>())
                    {
                        KeyValuePair<ElementId, string> slot;
                        KeyValuePair<ElementId, string>? slotPart = slotParts != null && slotParts.TryGetValue(number, out slot) ? slot : (KeyValuePair<ElementId, string>?)null;
                        ApplyFitting(doc, number, pipeType, slotPart, pendingFittingFailed, pendingSwapped, ref swapped, ref already);
                    }
                    if (fittings != null && fittings.Count > 0) doc.Regenerate();
                    status = t.Commit();
                }
                catch (Exception error)
                {
                    RollBackIfOpen(t);
                    if (batch) return false;
                    data.L("failed").Add(numbers[0] + " - " + error.Message);
                    return true;
                }
            }
            if (!Committed(status))
            {
                if (batch) return false;
                data.L("failed").Add(numbers[0] + " - " + MsmCore.FailureText(recorder.Errors, recorder.Warnings, status.ToString()));
                return true;
            }
            data.Add("changed", changed);
            data.Add("resized", resized);
            data.Add("fittings_swapped", swapped);
            data.Add("fittings_already", already);
            data.L("size_changed").AddRange(pendingSizeChanged);
            data.Ids("swapped_ids").AddRange(pendingSwapped);
            data.L("fitting_failed").AddRange(pendingFittingFailed);
            foreach (var d in recorder.Disconnected)
            {
                string ids = string.Join(", ", d.Value.Take(8));
                string text = d.Key ?? "";
                data.L("disconnected").Add((ids.Length > 0 ? ids : "an element") + " - " + (text.Length > 160 ? text.Substring(0, 160) : text));
            }
            return true;
        }

        private static void ApplyFitting(Document doc, long number, Element pipeType, KeyValuePair<ElementId, string>? slotPart, List<string> failed,
                                         List<long> swappedIds, ref int swapped, ref int already)
        {
            Element fitting = Get(doc, number);
            if (fitting == null) return;
            ElementId partId;
            string reason;
            if (slotPart != null)
            {
                partId = slotPart.Value.Key;
                reason = slotPart.Value.Value;
            }
            else partId = RoutingPartFor(pipeType, fitting, out reason);
            if (partId == null)
            {
                failed.Add(number + " - " + reason);
                return;
            }
            if (E(fitting.GetTypeId()) == E(partId))
            {
                already++;
                return;
            }
            int joined = MsmModel.ConnectedCount(fitting);
            fitting.ChangeTypeId(partId);
            doc.Regenerate();
            if (MsmModel.ConnectedCount(fitting) < joined) throw new InvalidOperationException(number + " - the new fitting would not stay connected");
            swapped++;
            swappedIds.Add(number);
        }

        private static bool ReapplyTypeCommand(UIApplication uiapp, List<long> ids, MsmJob data)
        {
            try
            {
                uiapp.ActiveUIDocument.Selection.SetElementIds(IdList(ids.OrderBy(n => n)));
            }
            catch (Exception error)
            {
                data.L("fitting_failed").Add("the selection for Reapply Type failed: " + error.Message);
                return false;
            }
            foreach (string name in new[] { "ReapplyType", "MEPReapplyType", "PipeReapplyType" })
            {
                PostableCommand member;
                if (!Enum.TryParse(name, out member)) continue;
                try
                {
                    RevitCommandId command = RevitCommandId.LookupPostableCommandId(member);
                    if (command != null && uiapp.CanPostCommand(command))
                    {
                        uiapp.PostCommand(command);
                        data["reapplied"] = ids.Count;
                        return true;
                    }
                }
                catch (Exception)
                {
                }
            }
            data.L("fitting_failed").Add("this Revit does not let an add-in post Reapply Type, so the fittings were changed with the pipes instead");
            return false;
        }

        private static void ChangeBatches(Document doc, List<long> todo, ElementId target, bool keepSize, MsmJob data, Dictionary<long, double> sizeMap,
                                          string mode, Dictionary<long, List<long>> byPipe, Element pipeType,
                                          Dictionary<long, KeyValuePair<ElementId, string>> slotParts, bool changeType, bool allowDisconnect)
        {
            bool withFittings = mode == "together" || mode == "size_second";
            foreach (List<long> chunk in MsmCore.Chunks(todo, 25))
            {
                try
                {
                    List<long> fittings = withFittings ? FittingsFor(byPipe, chunk) : null;
                    if (PipeChunk(doc, chunk, target, keepSize, data, true, sizeMap, fittings, pipeType, slotParts, changeType, allowDisconnect)) continue;
                }
                catch (Exception error)
                {
                    data.L("failed").Add("a batch of " + chunk.Count + " stopped: " + error.Message);
                }
                foreach (long number in chunk)
                {
                    try
                    {
                        List<long> one = withFittings ? FittingsFor(byPipe, new[] { number }) : null;
                        PipeChunk(doc, new List<long> { number }, target, keepSize, data, false, sizeMap, one, pipeType, slotParts, changeType, allowDisconnect);
                    }
                    catch (Exception error)
                    {
                        data.L("failed").Add(number + " - " + error.Message);
                    }
                }
            }
        }

        private static void SwapFitting(Document doc, long number, Element pipeType, MsmJob data, KeyValuePair<ElementId, string>? slotPart)
        {
            Element fitting = Get(doc, number);
            if (fitting == null) return;
            ElementId partId;
            string reason;
            if (slotPart != null)
            {
                partId = slotPart.Value.Key;
                reason = slotPart.Value.Value;
            }
            else partId = RoutingPartFor(pipeType, fitting, out reason);
            if (partId == null)
            {
                data.L("fitting_failed").Add(number + " - " + reason);
                return;
            }
            if (E(fitting.GetTypeId()) == E(partId))
            {
                if (data.Has("fittings_already")) data.Add("fittings_already");
                return;
            }
            TransactionStatus status;
            using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - fitting")))
            {
                t.Start();
                try
                {
                    int joined = MsmModel.ConnectedCount(fitting);
                    fitting.ChangeTypeId(partId);
                    doc.Regenerate();
                    if (MsmModel.ConnectedCount(fitting) < joined)
                    {
                        t.RollBack();
                        data.L("fitting_failed").Add(number + " - the new fitting would not stay connected, left as it was");
                        return;
                    }
                    status = t.Commit();
                }
                catch (Exception error)
                {
                    RollBackIfOpen(t);
                    data.L("fitting_failed").Add(number + " - " + error.Message);
                    return;
                }
            }
            if (Committed(status))
            {
                data.Add("fittings_swapped");
                if (data.Has("swapped_ids")) data.Ids("swapped_ids").Add(number);
            }
            else
            {
                data.L("fitting_failed").Add(number + " - rolled back (" + status + ")");
            }
        }

        // ============================================================ containment: resize runs

        private sealed class Run
        {
            public List<long> Curves, All;
            public int Selected;
        }

        private static SortedDictionary<long, Run> RunsFor(Document doc, HashSet<long> ids, bool wholeRun, MsmSettings settings)
        {
            var runs = new SortedDictionary<long, Run>();
            var placed = new HashSet<long>();
            foreach (long number in ids.OrderBy(n => n))
            {
                if (placed.Contains(number)) continue;
                Element element = Get(doc, number);
                if (element == null) continue;
                string kind = MsmModel.ElementKind(element);
                if (kind != "tray" && kind != "conduit") continue;
                List<long> curves, fittings;
                MsmModel.WalkRun(element, settings, null, out curves, out fittings);
                placed.UnionWith(curves);
                List<long> chosen = wholeRun ? curves.OrderBy(n => n).ToList() : curves.Where(ids.Contains).OrderBy(n => n).ToList();
                if (chosen.Count > 0)
                    runs[curves.Min()] = new Run
                    {
                        Curves = chosen, All = curves.Concat(fittings).Distinct().OrderBy(n => n).ToList(), Selected = curves.Count(ids.Contains),
                    };
            }
            return runs;
        }

        private static Dictionary<string, double> SizeMmOf(Element element)
        {
            return MsmModel.SizeState(element).ToDictionary(p => p.Key, p => MsmCore.FeetToMm(p.Value));
        }

        private sealed class Outcome
        {
            public long Run;
            public List<long> All;
            public Dictionary<long, Dictionary<string, double>> Plan;
            public readonly List<long> Left = new List<long>();
            public readonly List<long> Named = new List<long>();
            public readonly List<string> Messages = new List<string>();
            public readonly List<string> Warnings = new List<string>();
            public int Tries;
            public string Mode;
            public bool Fittings;
            public readonly Dictionary<string, int> Params = new Dictionary<string, int>();
            public List<long> FittingsLeft = new List<long>();
        }

        public sealed class FailedRun
        {
            public long Run;
            public List<long> All, Broken, Left;
            public List<string> Messages;
            public int Resized;
            public string Mode;
        }

        public static Action<UIApplication, MsmJob> ResizeJob(List<long> ids, double? width, double? height, double? diameter, bool wholeRun,
                                                            MsmSettings settings, string mode, bool withFittings)
        {
            return (uiapp, result) =>
            {
                Document doc = uiapp.ActiveUIDocument.Document;
                MsmJob data = result;
                foreach (string key in new[] { "runs", "runs_done", "resized", "unchanged", "no_input", "fittings_resized" }) data[key] = 0;
                foreach (string key in new[] { "locked", "warnings", "not_taken", "run_sizes", "partial_runs", "run_detail", "fittings_left", "fitting_params" })
                    data[key] = new List<string>();
                data["failed_runs"] = new List<FailedRun>();
                data["_done_all"] = new List<long>();
                data["_outcomes"] = new List<Outcome>();
                data["mode"] = mode;
                data["with_fittings"] = withFittings;
                SortedDictionary<long, Run> runs = RunsFor(doc, new HashSet<long>(ids), wholeRun, settings);
                foreach (var pair in runs)
                    data.L("run_sizes").Add("Run " + pair.Key + " - " + pair.Value.Curves.Count + " to resize (" + pair.Value.Selected + " selected), " +
                                            pair.Value.All.Count + " elements with its fittings");
                data["runs"] = runs.Count;
                var every = runs.Values.SelectMany(r => r.Curves).Distinct().OrderBy(n => n).ToList();
                Dictionary<long, string> locked = Borrow(doc, every);
                foreach (var pair in locked) data.L("locked").Add(pair.Key + " - held by " + pair.Value);
                using (var group = new TransactionGroup(doc, "RevoBIM MEP System Manager - Resize runs"))
                {
                    group.Start();
                    try
                    {
                        foreach (var pair in runs)
                        {
                            var elements = new List<MsmCore.ResizeElement>();
                            foreach (long number in pair.Value.Curves)
                            {
                                if (locked.ContainsKey(number)) continue;
                                Element element = Get(doc, number);
                                elements.Add(new MsmCore.ResizeElement { Id = number, Kind = MsmModel.ElementKind(element), Size = SizeMmOf(element) });
                            }
                            int unchanged, noInput;
                            var plan = MsmCore.ResizePlan(elements, width, height, diameter, out unchanged, out noInput);
                            data.Add("unchanged", unchanged);
                            data.Add("no_input", noInput);
                            if (plan.Count == 0) continue;
                            ResizeRun(doc, pair.Key, pair.Value, plan, data, mode);
                        }
                        data["before_close"] = CountAtTarget(doc, data);
                        group.Assimilate();
                        FinishResize(doc, data);
                        data["after_close"] = data.N("resized");
                    }
                    catch (Exception)
                    {
                        RollBackIfOpen(group);
                        throw;
                    }
                }
            };
        }

        private static Dictionary<string, double> TrayDims(Element element)
        {
            Dictionary<string, double> state = element != null ? MsmModel.SizeState(element) : new Dictionary<string, double>();
            var output = new Dictionary<string, double>();
            foreach (var pair in new[] { Tuple.Create(MsmCore.TrayWidth, "width"), Tuple.Create(MsmCore.TrayHeight, "height"), Tuple.Create(MsmCore.ConduitDiameter, "diameter") })
            {
                double v;
                if (state.TryGetValue(pair.Item1, out v)) output[pair.Item2] = MsmCore.FeetToMm(v);
            }
            return output;
        }

        private static Dictionary<long, Element> FittingsJoined(Document doc, IEnumerable<long> trayIds)
        {
            var output = new Dictionary<long, Element>();
            foreach (long number in trayIds)
            {
                Element tray = Get(doc, number);
                if (tray == null) continue;
                foreach (Element owner in MsmModel.Neighbours(tray))
                    if (MsmModel.IsFitting(owner)) output[E(owner.Id)] = owner;
            }
            return output;
        }

        private static List<MsmCore.FitParam> FittingParams(Element fitting)
        {
            var output = new List<MsmCore.FitParam>();
            try
            {
                foreach (Parameter p in fitting.Parameters)
                {
                    try
                    {
                        if (p.StorageType != StorageType.Double) continue;
                        output.Add(new MsmCore.FitParam { Name = p.Definition.Name, Value = MsmCore.FeetToMm(p.AsDouble()), Writable = !p.IsReadOnly });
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

        private static List<KeyValuePair<string, double>> FittingPlan(Element fitting, out Dictionary<string, double> targets, out List<string> missing)
        {
            var trays = MsmModel.Neighbours(fitting).Where(MsmModel.IsCurve).Select(TrayDims).ToList();
            targets = MsmCore.FittingSizeTargets(trays);
            return MsmCore.FittingParamPlan(FittingParams(fitting), targets, out missing);
        }

        private static void SizeFitting(Element fitting, Dictionary<string, int> stats)
        {
            Dictionary<string, double> targets;
            List<string> missing;
            foreach (var item in FittingPlan(fitting, out targets, out missing))
            {
                try
                {
                    fitting.LookupParameter(item.Key).Set(MsmCore.MmToFeet(item.Value));
                    int n;
                    stats.TryGetValue(item.Key, out n);
                    stats[item.Key] = n + 1;
                }
                catch (Exception)
                {
                }
            }
            if (missing.Count > 0)
            {
                string key = "(no parameter for " + string.Join("/", missing) + ")";
                int n;
                stats.TryGetValue(key, out n);
                stats[key] = n + 1;
            }
        }

        private static bool TryResize(Document doc, Dictionary<long, Dictionary<string, double>> plan, string name, bool withFittings,
                                      Dictionary<string, int> stats, out FailureRecorder recorder, out string error)
        {
            error = "";
            TransactionStatus status;
            using (var t = new Transaction(doc, "RevoBIM MEP System Manager - " + name))
            {
                recorder = Recorded(t);
                t.Start();
                try
                {
                    foreach (var pair in plan)
                    {
                        Element element = Get(doc, pair.Key);
                        foreach (var change in pair.Value)
                        {
                            Parameter p = element.get_Parameter(MsmModel.Bip(change.Key).Value);
                            if (p == null || p.IsReadOnly) throw new InvalidOperationException(pair.Key + " has no writable " + change.Key);
                            p.Set(MsmCore.MmToFeet(change.Value));
                        }
                    }
                    doc.Regenerate();
                    if (withFittings)
                    {
                        foreach (Element fitting in FittingsJoined(doc, plan.Keys).Values) SizeFitting(fitting, stats);
                        doc.Regenerate();
                    }
                    status = t.Commit();
                }
                catch (Exception failure)
                {
                    RollBackIfOpen(t);
                    status = TransactionStatus.RolledBack;
                    error = failure.Message;
                }
            }
            return Committed(status);
        }

        private static bool AtTarget(Document doc, long number, Dictionary<string, double> changes, out Dictionary<string, double> now)
        {
            Element element = Get(doc, number);
            now = new Dictionary<string, double>();
            if (element == null) return false;
            now = SizeMmOf(element);
            var current = now;
            return changes.All(c => current.ContainsKey(c.Key) && Math.Abs(current[c.Key] - c.Value) <= 0.01);
        }

        private static List<long> ResizeParts(Document doc, Dictionary<long, Dictionary<string, double>> plan, Outcome outcome, int[] budget)
        {
            if (plan.Count == 0) return new List<long>();
            if (budget[0] <= 0)
            {
                outcome.Left.AddRange(plan.Keys.OrderBy(n => n));
                outcome.Messages.Add("gave up after too many attempts");
                return new List<long>();
            }
            budget[0]--;
            outcome.Tries++;
            FailureRecorder recorder;
            string error;
            bool ok = TryResize(doc, plan, "Resize run", outcome.Fittings, outcome.Params, out recorder, out error);
            foreach (var w in recorder.Warnings) outcome.Warnings.Add(w.Key);
            if (ok) return plan.Keys.OrderBy(n => n).ToList();
            var named = new HashSet<long>(recorder.Errors.SelectMany(e => e.Value));
            outcome.Named.AddRange(named.OrderBy(n => n));
            foreach (string text in recorder.Errors.Select(e => e.Key).Concat(error.Length > 0 ? new[] { error } : new string[0]))
                if (!string.IsNullOrEmpty(text) && !outcome.Messages.Contains(text)) outcome.Messages.Add(text);
            var culprits = plan.Keys.Where(named.Contains).OrderBy(n => n).ToList();
            if (culprits.Count > 0 && culprits.Count < plan.Count)
            {
                outcome.Left.AddRange(culprits);
                var rest = plan.Where(p => !named.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
                return ResizeParts(doc, rest, outcome, budget);
            }
            if (plan.Count == 1)
            {
                outcome.Left.AddRange(plan.Keys);
                return new List<long>();
            }
            var ordered = plan.Keys.OrderBy(n => n).ToList();
            int half = ordered.Count / 2;
            var first = ordered.Take(half).ToDictionary(n => n, n => plan[n]);
            var second = ordered.Skip(half).ToDictionary(n => n, n => plan[n]);
            return ResizeParts(doc, first, outcome, budget).Concat(ResizeParts(doc, second, outcome, budget)).ToList();
        }

        private static void ResizeRun(Document doc, long key, Run run, Dictionary<long, Dictionary<string, double>> plan, MsmJob data, string mode)
        {
            var outcome = new Outcome { Run = key, All = run.All, Plan = plan, Mode = mode, Fittings = data.B("with_fittings") };
            if (mode == "partial")
            {
                ResizeParts(doc, plan, outcome, new[] { Math.Max(6, 3 * plan.Count) });
            }
            else
            {
                outcome.Tries = 1;
                FailureRecorder recorder;
                string error;
                bool ok = TryResize(doc, plan, "Resize run", outcome.Fittings, outcome.Params, out recorder, out error);
                outcome.Warnings.AddRange(recorder.Warnings.Select(w => w.Key));
                if (!ok)
                {
                    outcome.Left.AddRange(plan.Keys.OrderBy(n => n));
                    outcome.Named.AddRange(recorder.Errors.SelectMany(e => e.Value));
                    outcome.Messages.AddRange(recorder.Errors.Select(e => e.Key).Concat(error.Length > 0 ? new[] { error } : new string[0]));
                }
            }
            foreach (string text in outcome.Warnings) data.L("warnings").Add("Run " + key + " - " + text);
            ((List<Outcome>)data["_outcomes"]).Add(outcome);
        }

        private static int CountAtTarget(Document doc, MsmJob data)
        {
            int total = 0;
            foreach (Outcome outcome in (List<Outcome>)data["_outcomes"])
                foreach (var pair in outcome.Plan)
                {
                    Dictionary<string, double> now;
                    if (AtTarget(doc, pair.Key, pair.Value, out now)) total++;
                }
            return total;
        }

        private static void FinishResize(Document doc, MsmJob data)
        {
            var failedRuns = (List<FailedRun>)data["failed_runs"];
            foreach (Outcome outcome in (List<Outcome>)data["_outcomes"])
            {
                long key = outcome.Run;
                var took = new List<long>();
                var reverted = new List<long>();
                var finals = new List<string>();
                foreach (long number in outcome.Plan.Keys.OrderBy(n => n))
                {
                    Dictionary<string, double> now;
                    bool ok = AtTarget(doc, number, outcome.Plan[number], out now);
                    string sizes = string.Join("x", now.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => MsmCore.FormatSize(p.Value)));
                    finals.Add(number + "=" + (sizes.Length > 0 ? sizes : "-"));
                    if (ok) took.Add(number);
                    else if (!outcome.Left.Contains(number)) reverted.Add(number);
                }
                data.Add("resized", took.Count);
                var fittingsLeft = new List<long>();
                if (outcome.Fittings && took.Count > 0)
                {
                    foreach (var pair in FittingsJoined(doc, took))
                    {
                        Dictionary<string, double> targets;
                        List<string> missing;
                        List<KeyValuePair<string, double>> todo = FittingPlan(pair.Value, out targets, out missing);
                        if (todo.Count == 0 && missing.Count == 0)
                        {
                            data.Add("fittings_resized");
                            continue;
                        }
                        fittingsLeft.Add(pair.Key);
                        var why = new List<string>();
                        if (todo.Count > 0) why.Add(string.Join(", ", todo.Select(t => t.Key + " is not " + MsmCore.FormatSize(t.Value))));
                        if (missing.Count > 0) why.Add("no " + string.Join("/", missing) + " parameter to set");
                        data.L("fittings_left").Add(pair.Key + " - " + string.Join("; ", why));
                    }
                }
                foreach (var pair in outcome.Params.OrderBy(p => p.Key, StringComparer.Ordinal))
                    data.L("fitting_params").Add("Run " + key + " - " + pair.Key + " set on " + pair.Value + " fitting" + (pair.Value == 1 ? "" : "s"));
                outcome.FittingsLeft = fittingsLeft;
                foreach (long number in reverted)
                    data.L("not_taken").Add(number + " - changed, then put back by Revit when the trays around it changed");
                data.L("run_detail").Add("Run " + key + " - " + outcome.Tries + " tr" + (outcome.Tries == 1 ? "y" : "ies") + ", " + took.Count + " of " +
                                         outcome.Plan.Count + " at the new size; sizes now: " + string.Join(", ", finals.Take(40)));
                if (took.Count > 0) data.Ids("_done_all").AddRange(outcome.All);
                var left = outcome.Plan.Keys.Where(n => !took.Contains(n)).Distinct().OrderBy(n => n).ToList();
                if (left.Count == 0 && fittingsLeft.Count == 0)
                {
                    data.Add("runs_done");
                    continue;
                }
                if (left.Count == 0)
                {
                    failedRuns.Add(new FailedRun
                    {
                        Run = key, All = outcome.All, Broken = fittingsLeft.OrderBy(n => n).ToList(),
                        Messages = new List<string> { "the trays resized, but " + fittingsLeft.Count + " fitting" + (fittingsLeft.Count == 1 ? "" : "s") + " kept the old size" },
                        Resized = took.Count, Left = new List<long>(), Mode = outcome.Mode,
                    });
                    continue;
                }
                failedRuns.Add(new FailedRun
                {
                    Run = key, All = outcome.All, Broken = outcome.Named.Concat(left).Concat(fittingsLeft).Distinct().OrderBy(n => n).ToList(),
                    Messages = outcome.Messages.Count > 0 ? outcome.Messages : new List<string> { "Revit put the size back" },
                    Resized = took.Count, Left = left, Mode = outcome.Mode,
                });
            }
        }

        public static Action<UIApplication, MsmJob> HighlightJob(IEnumerable<long> runIds, IEnumerable<long> brokenIds, long viewId, MsmSettings settings)
        {
            List<long> runList = runIds.ToList(), broken = brokenIds.ToList();
            return (uiapp, result) =>
            {
                UIDocument uidoc = uiapp.ActiveUIDocument;
                Document doc = uidoc.Document;
                View view;
                int painted;
                List<long> live;
                using (var group = new TransactionGroup(doc, "RevoBIM MEP System Manager - Show broken runs"))
                {
                    group.Start();
                    try
                    {
                        live = runList.Concat(broken).Distinct().OrderBy(n => n).Where(n => Get(doc, n) != null).ToList();
                        bool made;
                        TransactionStatus? status;
                        view = IsolateChecked(doc, uiapp, viewId, live, settings, result, PreviousView(settings), out made, out status);
                        if (view == null)
                        {
                            group.RollBack();
                            return;
                        }
                        if (status == null || !Committed(status.Value))
                        {
                            group.RollBack();
                            result.Error = "Revit rolled the isolate back (" + status + ").";
                            return;
                        }
                        using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - Highlight")))
                        {
                            t.Start();
                            painted = PaintRed(doc, view, broken.Where(live.Contains));
                            t.Commit();
                        }
                        group.Assimilate();
                    }
                    catch (Exception)
                    {
                        RollBackIfOpen(group);
                        throw;
                    }
                }
                result["count"] = live.Count;
                result["painted"] = painted;
                result["view_name"] = MsmModel.ElemName(view);
                result["highlighted"] = MsmCore.EncodeHighlight(E(view.Id), broken);
                try
                {
                    uidoc.ActiveView = view;
                }
                catch (Exception)
                {
                    try
                    {
                        uidoc.RequestViewChange(view);
                    }
                    catch (Exception)
                    {
                    }
                }
                try
                {
                    uidoc.Selection.SetElementIds(IdList(broken.Where(live.Contains)));
                }
                catch (Exception)
                {
                }
                ZoomTo(uidoc, view, doc, live);
                ShowNow(uidoc, view, result);
            };
        }

        // ============================================================ Workset Assigner: apply

        private static bool SetWorksets(Document doc, List<Tuple<string, long, int>> work, List<string> failed, out TransactionStatus status)
        {
            using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - worksets")))
            {
                t.Start();
                try
                {
                    foreach (var item in work)
                    {
                        Element element = Get(doc, item.Item2);
                        if (element == null) continue;
                        try
                        {
                            Parameter p = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                            if (p == null || p.IsReadOnly)
                            {
                                failed.Add(item.Item2 + " - its workset cannot be changed (" + item.Item1 + ")");
                                continue;
                            }
                            p.Set(item.Item3);
                        }
                        catch (Exception error)
                        {
                            failed.Add(item.Item2 + " - " + error.Message);
                        }
                    }
                    status = t.Commit();
                }
                catch (Exception)
                {
                    RollBackIfOpen(t);
                    throw;
                }
            }
            return Committed(status);
        }

        /// <summary>assignments: (label, element ids, workset number). Read back afterwards: a system counts only when all of it moved.</summary>
        public static Action<UIApplication, MsmJob> WorksetJob(List<Tuple<string, List<long>, int>> assignments)
        {
            return (uiapp, result) =>
            {
                Document doc = uiapp.ActiveUIDocument.Document;
                MsmJob data = result;
                data["systems"] = assignments.Count;
                foreach (string key in new[] { "systems_done", "changed", "already", "elements" }) data[key] = 0;
                foreach (string key in new[] { "failed", "locked", "not_taken" }) data[key] = new List<string>();
                var timing = new List<string>();
                var clock = Stopwatch.StartNew();
                var work = new List<Tuple<string, long, int>>();
                foreach (var a in assignments)
                    foreach (long number in a.Item2)
                    {
                        data.Add("elements");
                        Element element = Get(doc, number);
                        if (element == null) continue;
                        if (MsmModel.WorksetNumber(element.WorksetId) == a.Item3) data.Add("already");
                        else work.Add(Tuple.Create(a.Item1, number, a.Item3));
                    }
                timing.Add("sorted " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s");
                clock.Restart();
                Dictionary<long, string> locked = Borrow(doc, work.Select(w => w.Item2).Distinct().OrderBy(n => n));
                foreach (var pair in locked) data.L("locked").Add(pair.Key + " - held by " + pair.Value);
                work = work.Where(w => !locked.ContainsKey(w.Item2)).ToList();
                timing.Add("borrowed " + work.Count + " in " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s");
                clock.Restart();
                if (work.Count > 0)
                {
                    using (var group = new TransactionGroup(doc, "RevoBIM MEP System Manager - Assign worksets"))
                    {
                        group.Start();
                        try
                        {
                            var failed = new List<string>();
                            TransactionStatus status;
                            if (SetWorksets(doc, work, failed, out status))
                            {
                                data.L("failed").AddRange(failed);
                            }
                            else
                            {
                                data["batched"] = "Revit refused the lot (" + status + ") - done in batches";
                                foreach (var chunk in MsmCore.Chunks(work, 200))
                                {
                                    var chunkFailed = new List<string>();
                                    bool ok = SetWorksets(doc, chunk, chunkFailed, out status);
                                    data.L("failed").AddRange(chunkFailed);
                                    if (!ok) data.L("failed").Add("a batch of " + chunk.Count + " was rolled back by Revit (" + status + ")");
                                }
                            }
                            group.Assimilate();
                        }
                        catch (Exception)
                        {
                            RollBackIfOpen(group);
                            throw;
                        }
                    }
                }
                timing.Add("wrote " + work.Count + " in " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s");
                clock.Restart();
                var changing = new HashSet<long>(work.Select(w => w.Item2));
                foreach (var a in assignments)
                {
                    int on = 0;
                    foreach (long number in a.Item2)
                    {
                        Element element = Get(doc, number);
                        if (element != null && MsmModel.WorksetNumber(element.WorksetId) == a.Item3)
                        {
                            on++;
                            if (changing.Contains(number)) data.Add("changed");
                        }
                    }
                    if (on == a.Item2.Count) data.Add("systems_done");
                    else data.L("not_taken").Add(a.Item1 + " - " + on + " of " + a.Item2.Count + " elements on the new workset");
                }
                timing.Add("proved in " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s");
                data["timing"] = string.Join(", ", timing);
            };
        }

        // ============================================================ containment: change service type

        public static Action<UIApplication, MsmJob> ServiceJob(List<long> curveIds, string value, bool withFittings, MsmSettings settings)
        {
            return (uiapp, result) =>
            {
                Document doc = uiapp.ActiveUIDocument.Document;
                MsmJob data = result;
                foreach (string key in new[] { "changed", "already", "fittings" }) data[key] = 0;
                foreach (string key in new[] { "failed", "locked", "not_taken" }) data[key] = new List<string>();
                bool custom = settings.Get("group_by") == "param";
                string name = custom ? settings.Get("group_param", "") : "Service Type";
                data["parameter"] = name;
                var targets = new List<long>(curveIds);
                if (withFittings)
                {
                    var seen = new HashSet<long>(targets);
                    foreach (long number in curveIds)
                    {
                        Element element = Get(doc, number);
                        if (element == null) continue;
                        string old = MsmModel.ServiceOf(element, settings);
                        List<long> curves, fittings;
                        MsmModel.WalkRun(element, settings, null, out curves, out fittings);
                        foreach (long fid in fittings)
                        {
                            if (seen.Contains(fid)) continue;
                            Element fitting = Get(doc, fid);
                            string service = fitting != null ? MsmModel.ServiceOf(fitting, settings) : "";
                            if (service.Length == 0 || service == old)
                            {
                                seen.Add(fid);
                                targets.Add(fid);
                                data.Add("fittings");
                            }
                        }
                    }
                }
                var todo = new List<long>();
                foreach (long number in targets)
                {
                    Element element = Get(doc, number);
                    if (element == null) continue;
                    if (MsmModel.ServiceOf(element, settings) == value) data.Add("already");
                    else todo.Add(number);
                }
                targets = todo;
                Dictionary<long, string> locked = Borrow(doc, targets);
                foreach (var pair in locked) data.L("locked").Add(pair.Key + " - held by " + pair.Value);
                TransactionStatus status;
                using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - Change service type")))
                {
                    t.Start();
                    try
                    {
                        foreach (long number in targets)
                        {
                            if (locked.ContainsKey(number)) continue;
                            Element element = Get(doc, number);
                            if (element == null) continue;
                            Parameter p = custom ? FindParam(element, name) : element.get_Parameter(BuiltInParameter.RBS_CTC_SERVICE_TYPE);
                            if (p == null || p.IsReadOnly)
                            {
                                data.L("failed").Add(number + " - " + name + " is missing or read only here (a type parameter cannot be set per run)");
                                continue;
                            }
                            try
                            {
                                p.Set(value);
                            }
                            catch (Exception error)
                            {
                                data.L("failed").Add(number + " - " + error.Message);
                            }
                        }
                        status = t.Commit();
                    }
                    catch (Exception)
                    {
                        RollBackIfOpen(t);
                        throw;
                    }
                }
                if (!Committed(status))
                {
                    result.Error = "Revit rolled the change back (" + status + ").";
                    return;
                }
                foreach (long number in targets)
                {
                    if (locked.ContainsKey(number)) continue;
                    Element element = Get(doc, number);
                    if (element == null) continue;
                    string now = MsmModel.ServiceOf(element, settings);
                    if (now == value) data.Add("changed");
                    else data.L("not_taken").Add(number + " - still reads '" + now + "'");
                }
            };
        }

        // ============================================================ Pick System

        private sealed class PickFilter : ISelectionFilter
        {
            private readonly Document doc;
            private readonly bool lookupLinked;

            public PickFilter(Document doc, bool lookupLinked)
            {
                this.doc = doc;
                this.lookupLinked = lookupLinked;
            }

            public bool AllowElement(Element element)
            {
                try
                {
                    if (element is RevitLinkInstance) return MsmCore.PickAllowed(true, false, false, lookupLinked);
                    try
                    {
                        if (element.Document.IsLinked) return MsmCore.PickAllowed(false, true, MsmModel.DomainOf(element).Length > 0, lookupLinked);
                    }
                    catch (Exception)
                    {
                    }
                    return MsmCore.PickAllowed(false, false, MsmModel.DomainOf(element).Length > 0, lookupLinked);
                }
                catch (Exception)
                {
                    return false;
                }
            }

            public bool AllowReference(Reference reference, XYZ position)
            {
                if (!lookupLinked) return false;
                try
                {
                    var link = (RevitLinkInstance)doc.GetElement(reference.ElementId);
                    Element inner = link.GetLinkDocument().GetElement(reference.LinkedElementId);
                    return MsmCore.PickAllowed(false, true, MsmModel.DomainOf(inner).Length > 0, true);
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        private static long LinkedId(Reference reference)
        {
            try
            {
                return E(reference.LinkedElementId);
            }
            catch (Exception)
            {
                return 0;
            }
        }

        public static Action<UIApplication, MsmJob> PickJob(bool lookupLinked)
        {
            return (uiapp, result) =>
            {
                UIDocument uidoc = uiapp.ActiveUIDocument;
                Document doc = uidoc.Document;
                result["lookup_linked"] = lookupLinked;
                var filter = new PickFilter(doc, lookupLinked);
                Reference reference;
                try
                {
                    reference = uidoc.Selection.PickObject(ObjectType.Element, filter, "Pick a pipe, duct, cable tray or conduit - Esc to cancel");
                }
                catch (OperationCanceledException)
                {
                    result["cancelled"] = true;
                    return;
                }
                Element element = doc.GetElement(reference.ElementId);
                if (element == null)
                {
                    result.Error = "The picked element could not be read.";
                    return;
                }
                if (element is RevitLinkInstance || LinkedId(reference) > 0)
                {
                    if (!lookupLinked)
                    {
                        result["linked_refused"] = true;
                        return;
                    }
                    PickInsideLink(uidoc, doc, filter, result);
                    return;
                }
                long number = E(element.Id);
                result["id"] = number;
                result["domain"] = MsmModel.DomainOf(element);
                try
                {
                    result["category"] = element.Category.Name;
                }
                catch (Exception)
                {
                    result["category"] = "";
                }
                var near = new List<long> { number };
                if (!MsmModel.IsCurve(element)) near.AddRange(MsmModel.Neighbours(element).Where(MsmModel.IsCurve).Select(n => E(n.Id)));
                result["near"] = near;
            };
        }

        private static void PickInsideLink(UIDocument uidoc, Document doc, PickFilter filter, MsmJob result)
        {
            Reference reference;
            try
            {
                reference = uidoc.Selection.PickObject(ObjectType.LinkedElement, filter,
                                                       "Now pick the pipe, duct, tray or conduit inside the linked model - Esc to cancel");
            }
            catch (OperationCanceledException)
            {
                result["cancelled"] = true;
                return;
            }
            RevitLinkInstance link;
            Document linkDoc;
            Element inner;
            try
            {
                link = (RevitLinkInstance)doc.GetElement(reference.ElementId);
                linkDoc = link.GetLinkDocument();
                inner = linkDoc.GetElement(reference.LinkedElementId);
            }
            catch (Exception)
            {
                result.Error = "The element in the linked model could not be read.";
                return;
            }
            var info = new Dictionary<string, string> { { "link", MsmModel.ElemName(link) }, { "id", E(inner.Id).ToString(CultureInfo.InvariantCulture) } };
            try
            {
                info["category"] = inner.Category.Name;
            }
            catch (Exception)
            {
                info["category"] = "";
            }
            try
            {
                var curve = inner as MEPCurve;
                info["system"] = curve != null && curve.MEPSystem != null ? MsmModel.ElemName(curve.MEPSystem) : "";
            }
            catch (Exception)
            {
                info["system"] = "";
            }
            if (info["system"].Length == 0)
            {
                string text = MsmModel.BuiltinText(inner, "RBS_SYSTEM_NAME_PARAM");
                info["system"] = text.Length > 0 ? text : MsmModel.BuiltinText(inner, "RBS_CTC_SERVICE_TYPE");
            }
            try
            {
                info["type"] = MsmModel.ElemName(linkDoc.GetElement(inner.GetTypeId()));
            }
            catch (Exception)
            {
                info["type"] = "";
            }
            try
            {
                double? n;
                info["size"] = MsmModel.SizeOf(inner, out n);
            }
            catch (Exception)
            {
                info["size"] = "";
            }
            result["linked"] = info;
        }

        // ============================================================ Re-apply Type

        public static Action<UIApplication, MsmJob> ReapplyJob(List<long> pipeIds, MsmSettings settings)
        {
            return (uiapp, result) =>
            {
                Document doc = uiapp.ActiveUIDocument.Document;
                MsmJob data = result;
                List<string> retain = MsmCore.SplitList(settings.Get("retain", ""));
                foreach (string key in new[] { "pipes", "fittings_swapped", "fittings_already", "values_restored", "replaced_fittings", "not_selected", "mixed_types" })
                    data[key] = 0;
                foreach (string key in new[] { "fitting_failed", "locked", "not_restored", "failed" }) data[key] = new List<string>();
                var selected = new HashSet<long>();
                var joined = new Dictionary<long, List<KeyValuePair<long, long>>>();
                foreach (long number in pipeIds)
                {
                    Element pipe = Get(doc, number);
                    if (pipe == null || !MsmModel.IsCurve(pipe)) continue;
                    selected.Add(number);
                    foreach (Element owner in MsmModel.Neighbours(pipe))
                    {
                        if (!MsmModel.IsFitting(owner)) continue;
                        long fid = E(owner.Id);
                        if (joined.ContainsKey(fid)) continue;
                        joined[fid] = MsmModel.Neighbours(owner).Where(MsmModel.IsCurve).Select(n => new KeyValuePair<long, long>(E(n.Id), E(n.GetTypeId()))).ToList();
                    }
                }
                data["pipes"] = selected.Count;
                int notSelected, mixed;
                Dictionary<long, long> plan = MsmCore.ReapplyPlan(joined, selected, out notSelected, out mixed);
                data["not_selected"] = notSelected;
                data["mixed_types"] = mixed;
                data["fittings"] = plan.Count;
                Dictionary<long, AttachedSnap> attached = SnapshotAttached(doc, selected.OrderBy(n => n), retain);
                Dictionary<long, string> locked = Borrow(doc, plan.Keys.Concat(attached.Keys).Distinct().OrderBy(n => n));
                foreach (var pair in locked) data.L("locked").Add(pair.Key + " - held by " + pair.Value);
                foreach (long number in attached.Keys.ToList())
                    if (locked.ContainsKey(number)) attached.Remove(number);
                using (var group = new TransactionGroup(doc, "RevoBIM MEP System Manager - Re-apply type"))
                {
                    group.Start();
                    try
                    {
                        foreach (long fid in plan.Keys.OrderBy(n => n))
                        {
                            if (locked.ContainsKey(fid)) continue;
                            Element pipeType = Get(doc, plan[fid]);
                            if (pipeType == null) continue;
                            SwapFitting(doc, fid, pipeType, data, null);
                        }
                        RestorePass(doc, new Dictionary<long, Dictionary<string, KeyValuePair<string, object>>>(), attached, data);
                        group.Assimilate();
                    }
                    catch (Exception)
                    {
                        RollBackIfOpen(group);
                        throw;
                    }
                }
            };
        }

        // ============================================================ Change Type: the errors in 3D

        public static Action<UIApplication, MsmJob> IsolateErrorsJob(IEnumerable<long> systemIds, IEnumerable<long> successIds, IEnumerable<long> errorIds,
                                                                   long viewId, MsmSettings settings)
        {
            List<long> systems = systemIds.ToList(), success = successIds.ToList(), errors = errorIds.ToList();
            return (uiapp, result) =>
            {
                UIDocument uidoc = uiapp.ActiveUIDocument;
                Document doc = uidoc.Document;
                List<long> show = systems.Concat(errors).Where(n => Get(doc, n) != null).Distinct().OrderBy(n => n).ToList();
                var showSet = new HashSet<long>(show);
                View view;
                int faded, marked;
                using (var group = new TransactionGroup(doc, "RevoBIM MEP System Manager - Show change errors"))
                {
                    group.Start();
                    try
                    {
                        bool made;
                        TransactionStatus? status;
                        view = IsolateChecked(doc, uiapp, viewId, show, settings, result, PreviousView(settings), out made, out status);
                        if (view == null || status == null || !Committed(status.Value))
                        {
                            group.RollBack();
                            if (string.IsNullOrEmpty(result.Error)) result.Error = "The isolate did not take (" + status + ").";
                            return;
                        }
                        using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - Override graphics")))
                        {
                            t.Start();
                            faded = Override(view, success.Where(showSet.Contains), Transparent(60));
                            marked = Override(view, errors.Where(showSet.Contains), MagentaLines());
                            t.Commit();
                        }
                        group.Assimilate();
                    }
                    catch (Exception)
                    {
                        RollBackIfOpen(group);
                        throw;
                    }
                }
                result["count"] = show.Count;
                result["faded"] = faded;
                result["marked"] = marked;
                result["view_name"] = MsmModel.ElemName(view);
                result["highlighted"] = MsmCore.EncodeHighlight(E(view.Id), success.Concat(errors));
                try
                {
                    uidoc.ActiveView = view;
                }
                catch (Exception)
                {
                }
                ZoomTo(uidoc, view, doc, show);
                ShowNow(uidoc, view, result);
            };
        }

        private static OverrideGraphicSettings Transparent(int percent)
        {
            var ogs = new OverrideGraphicSettings();
            try
            {
                ogs.SetSurfaceTransparency(percent);
            }
            catch (Exception)
            {
            }
            return ogs;
        }

        private static OverrideGraphicSettings MagentaLines()
        {
            var ogs = new OverrideGraphicSettings();
            try
            {
                ogs.SetProjectionLinePatternId(LinePatternElement.GetSolidPatternId());
            }
            catch (Exception)
            {
            }
            try
            {
                ogs.SetProjectionLineColor(new Color(255, 0, 255));
            }
            catch (Exception)
            {
            }
            return ogs;
        }

        private static int Override(View view, IEnumerable<long> ids, OverrideGraphicSettings ogs)
        {
            int done = 0;
            foreach (long number in ids)
            {
                try
                {
                    view.SetElementOverrides(MsmModel.MakeId(number), ogs);
                    done++;
                }
                catch (Exception)
                {
                }
            }
            return done;
        }
    }
}
