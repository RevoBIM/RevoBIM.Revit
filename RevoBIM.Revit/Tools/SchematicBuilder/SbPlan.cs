using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RevoBIM.Tools.SchematicBuilder
{
    /// <summary>A circuit between two placed boards: the supplying one, the fed one, the circuit number.</summary>
    public sealed class SbEdge
    {
        public long Src, Dst;
        public string Label = "";
        /// <summary>What is written beside the feeder (circuit number, rating, cable).</summary>
        public string Text = "";
        public long CircuitId;
    }

    /// <summary>A duct or pipe network joining two or more placed items: one riser on the drawing.</summary>
    public sealed class SbNet
    {
        public string Label = "";
        public string System = "";
        public List<long> Members = new List<long>();
        public int Walked;
    }

    /// <summary>
    /// The lines between the items, in paper millimetres, with no Revit in it.
    ///
    /// PlanLv is the port of sb_lv.py: every circuit is its own cable, so every feeder is its own orthogonal dog leg -
    /// up out of the top of the supplying board in its own lane, across in a jog band under the fed board, up into its
    /// bottom. Boards are stacked in rows by their same-floor feeds and kept off the lanes rising through their level.
    ///
    /// PlanRisers is for ducts and pipes, where the items of one network share a trunk: each network is one vertical
    /// riser in a zone at the left of the drawing, with a branch along every row of rooms it serves and a drop into
    /// each item. Risers and branches run only where nothing is placed, so no line crosses an item it does not serve.
    /// </summary>
    public static class SbPlan
    {
        public static SbParams LvParams(SbSettings s, SbParams basis)
        {
            SbParams p = basis.Clone();
            p.Gap = s.Num("lv_line_gap_mm", 18.0);
            p.JogBase = s.Num("lv_jog_mm", 6.0);
            p.JogStep = s.Num("lv_jog_step_mm", 4.0);
            p.LaneClear = s.Num("lv_lane_clear_mm", 4.0);
            p.LevelClear = Math.Max(p.LevelClear, s.Num("lv_level_clear_mm", 30.0));
            p.RowGap = s.Num("lv_row_gap_mm", 28.0);
            return p;
        }

        public static SbParams NetParams(SbSettings s, SbParams basis)
        {
            SbParams p = basis.Clone();
            p.Gap = Math.Max(s.Num("net_stub_gap_mm", 4.0), 0.5);
            p.JogBase = Math.Max(s.Num("net_jog_mm", 5.0), 0.5);
            p.JogStep = Math.Max(s.Num("net_jog_step_mm", 3.0), 0.5);
            p.RiserGap = Math.Max(s.Num("net_riser_gap_mm", 8.0), 1.0);
            return p;
        }

        /// <summary>count positions centred on centre, gap apart.</summary>
        public static List<double> OutletXs(double centre, int count, double gap)
        {
            var xs = new List<double>();
            double start = centre - (count - 1) * gap / 2.0;
            for (int i = 0; i < count; i++) xs.Add(start + i * gap);
            return xs;
        }

        /// <summary>{item: index of its level, lowest = 0}.</summary>
        public static Dictionary<long, int> ItemLevels(List<SbLevelRow> levels, Dictionary<long, List<SbGroup>> groupsByLevel)
        {
            var order = new Dictionary<long, int>();
            for (int i = 0; i < levels.Count; i++) order[levels[i].Key] = i;
            var levelOf = new Dictionary<long, int>();
            foreach (KeyValuePair<long, List<SbGroup>> entry in groupsByLevel)
            {
                int index;
                if (!order.TryGetValue(entry.Key, out index)) index = 0;
                foreach (SbGroup group in entry.Value)
                    foreach (SbItem item in group.Items) levelOf[item.Id] = index;
            }
            return levelOf;
        }

        /// <summary>
        /// How many same-level feeds deep each board is: a board fed by another on its own level sits one row higher,
        /// so the supplying board is always below the boards it feeds. The main board is pinned to the bottom row.
        /// </summary>
        public static Dictionary<long, int> FeedDepth(List<SbEdge> edges, Dictionary<long, int> levelOf, long? mainId)
        {
            var feeders = new Dictionary<long, List<long>>();
            foreach (SbEdge e in edges)
            {
                int ls, ld;
                if (!levelOf.TryGetValue(e.Src, out ls) || !levelOf.TryGetValue(e.Dst, out ld) || ls != ld || e.Src == e.Dst) continue;
                List<long> list;
                if (!feeders.TryGetValue(e.Dst, out list)) feeders[e.Dst] = list = new List<long>();
                list.Add(e.Src);
            }
            var depth = new Dictionary<long, int>();
            Func<long, HashSet<long>, int> of = null;
            of = (id, seen) =>
            {
                int known;
                if (depth.TryGetValue(id, out known)) return known;
                if (seen.Contains(id)) return 0;           // a ring: stop rather than recurse for ever
                var next = new HashSet<long>(seen) { id };
                int best = 0;
                List<long> sources;
                if (feeders.TryGetValue(id, out sources))
                    foreach (long src in sources) best = Math.Max(best, of(src, next) + 1);
                depth[id] = best;
                return best;
            };
            foreach (long id in levelOf.Keys) of(id, new HashSet<long>());
            if (mainId.HasValue && depth.ContainsKey(mainId.Value)) depth[mainId.Value] = 0;
            return depth;
        }

        /// <summary>The row each room cluster belongs on: the shallowest item in it, so a room stays one box.</summary>
        public static List<int> GroupRows(List<SbGroup> groups, Dictionary<long, int> depth)
        {
            var rows = new List<int>();
            foreach (SbGroup group in groups)
            {
                int best = int.MaxValue;
                foreach (SbItem item in group.Items)
                {
                    int d;
                    if (!depth.TryGetValue(item.Id, out d)) d = 0;
                    best = Math.Min(best, d);
                }
                rows.Add(best == int.MaxValue ? 0 : best);
            }
            return rows;
        }

        /// <summary>Gives every board a slot wide enough for its feeders, and records how far to shift the symbol to centre it.</summary>
        public static void WidenForCircuits(Dictionary<long, List<SbGroup>> groupsByLevel, List<SbEdge> edges, Dictionary<long, int> levelOf, double gap)
        {
            var topOut = new Dictionary<long, int>();
            var bottomOut = new Dictionary<long, int>();
            var topIn = new Dictionary<long, int>();
            var bottomIn = new Dictionary<long, int>();
            Action<Dictionary<long, int>, long> bump = (map, key) =>
            {
                int n;
                map.TryGetValue(key, out n);
                map[key] = n + 1;
            };
            foreach (SbEdge e in edges)
            {
                if (!levelOf.ContainsKey(e.Src) || !levelOf.ContainsKey(e.Dst)) continue;
                if (levelOf[e.Src] <= levelOf[e.Dst])
                {
                    bump(topOut, e.Src);        // up a level, or up a row on the same level
                    bump(bottomIn, e.Dst);
                }
                else
                {
                    bump(bottomOut, e.Src);     // down and out of the bottom
                    bump(topIn, e.Dst);
                }
            }
            Func<Dictionary<long, int>, long, int> get = (map, key) =>
            {
                int n;
                return map.TryGetValue(key, out n) ? n : 0;
            };
            foreach (List<SbGroup> groups in groupsByLevel.Values)
                foreach (SbGroup group in groups)
                    foreach (SbItem item in group.Items)
                    {
                        int need = Math.Max(Math.Max(get(topOut, item.Id), get(bottomOut, item.Id)), Math.Max(get(topIn, item.Id), get(bottomIn, item.Id)));
                        if (item.SymW < 0) item.SymW = item.W;
                        double slot = need > 0 ? Math.Max(item.SymW, need * gap + gap) : item.SymW;
                        item.W = slot;
                        item.SlotPad = (slot - item.SymW) / 2.0;
                    }
        }

        /// <summary>Slides a block to the right until no lane runs through it.</summary>
        public static double ClearOfLanes(double x, double width, List<double> blocked, double laneClear)
        {
            var lanes = blocked.OrderBy(v => v).ToList();
            bool moved = true;
            int guard = 0;
            while (moved && guard++ < 10000)
            {
                moved = false;
                foreach (double lane in lanes)
                {
                    if (lane - laneClear < x + width && lane + laneClear > x)
                    {
                        x = lane + laneClear;
                        moved = true;
                    }
                }
            }
            return x;
        }

        /// <summary>Greedy interval colouring: lines with overlapping x ranges get different lane numbers.</summary>
        public static Dictionary<T, int> AssignLanes<T>(List<KeyValuePair<double[], T>> rows)
        {
            var lanes = new Dictionary<T, int>();
            var taken = new List<List<double[]>>();
            foreach (KeyValuePair<double[], T> row in rows.OrderBy(r => Math.Min(r.Key[0], r.Key[1])).ThenBy(r => Math.Max(r.Key[0], r.Key[1])))
            {
                double lo = Math.Min(row.Key[0], row.Key[1]), hi = Math.Max(row.Key[0], row.Key[1]);
                int lane = 0;
                while (lane < taken.Count && taken[lane].Any(r => r[0] < hi && r[1] > lo)) lane++;
                if (lane == taken.Count) taken.Add(new List<double[]>());
                taken[lane].Add(new[] { lo, hi });
                lanes[row.Value] = lane;
            }
            return lanes;
        }

        /// <summary>
        /// One level's clusters in rows: row 0 just above the level line, each row above it holding the boards fed from
        /// the row below. Clusters are shifted clear of the lanes rising through the level; the drawing grows to the
        /// right rather than wrapping. wantedOf gives the x a cluster would like to be centred on (the outlet of the
        /// board feeding it); rowDone is told when a row's x positions are final.
        /// </summary>
        private static SbBand BandLv(List<SbGroup> groups, double xStart, double right, Func<int, List<double>> blockedOf, SbParams p, double clear,
            List<int> rows, Func<int, double?> wantedOf, Action<SbBand, List<int>> rowDone)
        {
            double maxInnerW = Math.Max(right - xStart - 2.0 * p.Offset, 10.0);
            var band = new SbBand { Right = xStart };
            double y = clear;
            foreach (int rowIndex in rows.Distinct().OrderBy(r => r))
            {
                double cursorX = xStart, rowH = 0.0;
                var indexes = new List<int>();
                for (int i = 0; i < groups.Count; i++) if (rows[i] == rowIndex) indexes.Add(i);
                var wanted = new Dictionary<int, double?>();
                foreach (int i in indexes) wanted[i] = wantedOf(i);
                // left to right by where each cluster wants to be; the rest fill in around them
                foreach (int i in indexes.OrderBy(i => wanted[i].HasValue ? 0 : 1).ThenBy(i => wanted[i] ?? 0.0).ThenBy(i => i))
                {
                    SbBlock block = SbLogic.BlockForGroup(groups[i], maxInnerW * 4.0, p);     // never wrap inside a room
                    if (wanted[i].HasValue) cursorX = Math.Max(cursorX, wanted[i].Value - block.W / 2.0);
                    cursorX = ClearOfLanes(cursorX, block.W, blockedOf(i), p.LaneClear);
                    band.Add(groups[i], block, cursorX, y);
                    rowH = Math.Max(rowH, block.H);
                    cursorX += block.W + p.RoomGap;
                }
                if (rowDone != null) rowDone(band, indexes);
                y += rowH + p.RowGap;
            }
            band.Rows = groups.Count > 0 ? rows.Distinct().Count() : 0;
            return band;
        }

        public static SbLayout PlanLv(List<SbLevelRow> levels, Dictionary<long, List<SbGroup>> groupsByLevel, List<SbEdge> allEdges,
            double[] frame, SbParams p, long? mainId)
        {
            double left = frame[0], bottom = frame[1], right = frame[2];
            double gap = p.Gap;
            Dictionary<long, int> levelOf = ItemLevels(levels, groupsByLevel);
            var edges = new List<SbEdge>();
            var seen = new HashSet<string>();
            foreach (SbEdge e in allEdges)
            {
                if (!levelOf.ContainsKey(e.Src) || !levelOf.ContainsKey(e.Dst) || e.Src == e.Dst) continue;
                if (seen.Add(e.Src.ToString(CultureInfo.InvariantCulture) + ">" + e.Dst.ToString(CultureInfo.InvariantCulture) + ">" + e.Label)) edges.Add(e);
            }
            WidenForCircuits(groupsByLevel, edges, levelOf, gap);
            Dictionary<long, int> depth = FeedDepth(edges, levelOf, mainId);
            var rowsFor = new Dictionary<long, List<int>>();
            var itemOf = new Dictionary<long, SbItem>();
            foreach (KeyValuePair<long, List<SbGroup>> entry in groupsByLevel)
            {
                rowsFor[entry.Key] = GroupRows(entry.Value, depth);
                foreach (SbGroup group in entry.Value)
                    foreach (SbItem item in group.Items) itemOf[item.Id] = item;
            }
            double xStart = SbLogic.LabelStart(levels, left);

            // ---- x positions, bottom up and row by row, keeping clear of the lanes rising through each level.
            // A row's outlets are fixed as soon as it is placed, so the row above can sit straight over its supply.
            var laneX = new Dictionary<SbEdge, double>();
            var wantedCache = new Dictionary<long, Dictionary<int, double?>>();
            var blockedCache = new Dictionary<long, Dictionary<int, List<double>>>();
            var bands = new Dictionary<long, SbBand>();
            for (int index = 0; index < levels.Count; index++)
            {
                long key = levels[index].Key;
                List<SbGroup> groups = SbLogic.GroupsOf(groupsByLevel, key);
                List<int> rows = rowsFor.ContainsKey(key) ? rowsFor[key] : new List<int>();
                int at = index;
                // lanes rising through the level, and (for the rows above the first) the feeders leaving the rows
                // below for the levels above: a cluster is slid clear of every one that is not its own supply
                var blocked = new Dictionary<int, List<double>>();
                Func<int, List<double>> blockedOf = i =>
                {
                    var own = new HashSet<long>(groups[i].Items.Select(item => item.Id));
                    List<double> xs = laneX.Where(e => levelOf[e.Key.Dst] > at && levelOf[e.Key.Src] <= at && !own.Contains(e.Key.Src))
                        .Select(e => e.Value).ToList();
                    blocked[i] = xs;
                    return xs;
                };
                var wanted = new Dictionary<int, double?>();
                Func<int, double?> wantedOf = i =>
                {
                    var xs = new List<double>();
                    foreach (SbItem item in groups[i].Items)
                        foreach (KeyValuePair<SbEdge, double> lane in laneX)
                            if (lane.Key.Dst == item.Id) xs.Add(lane.Value);
                    double? want = xs.Count > 0 ? xs.Average() : (double?)null;
                    wanted[i] = want;
                    return want;
                };
                Action<SbBand, List<int>> rowDone = (band, indexes) =>
                {
                    foreach (int i in indexes)
                        foreach (SbItem item in groups[i].Items)
                        {
                            // boards fed on this level take the right-hand outlets, so the row above can sit clear of
                            // the feeders going on up without its own supply crossing them
                            List<SbEdge> outs = edges.Where(e => e.Src == item.Id)
                                .OrderBy(e => levelOf[e.Dst] == at ? int.MaxValue : levelOf[e.Dst])
                                .ThenBy(e => e.Dst.ToString(CultureInfo.InvariantCulture), SbLogic.NaturalComparer.Instance).ToList();
                            if (outs.Count == 0) continue;
                            double cx = band.Items[item.Id][0] + item.W / 2.0;
                            List<double> xs = OutletXs(cx, outs.Count, gap);
                            for (int n = 0; n < outs.Count; n++) laneX[outs[n]] = xs[n];
                        }
                };
                bands[key] = BandLv(groups, xStart, right, blockedOf, p, p.LevelClear, rows, wantedOf, rowDone);
                wantedCache[key] = wanted;
                blockedCache[key] = blocked;
            }

            // ---- inlets, jogs and the clearance each level needs for them
            var inletX = new Dictionary<SbEdge, double>();
            foreach (SbLevelRow level in levels)
                foreach (SbGroup group in SbLogic.GroupsOf(groupsByLevel, level.Key))
                    foreach (SbItem item in group.Items)
                    {
                        List<SbEdge> ins = edges.Where(e => e.Dst == item.Id).OrderBy(e => laneX.ContainsKey(e) ? laneX[e] : 0.0).ToList();
                        if (ins.Count == 0) continue;
                        double cx = bands[level.Key].Items[item.Id][0] + item.W / 2.0;
                        List<double> xs = OutletXs(cx, ins.Count, gap);
                        for (int n = 0; n < ins.Count; n++) inletX[ins[n]] = xs[n];
                    }

            var bottomJogs = new List<Dictionary<SbEdge, int>>();
            var rowJogs = new List<Dictionary<SbEdge, int>>();
            var topJogs = new List<Dictionary<SbEdge, int>>();
            for (int index = 0; index < levels.Count; index++)
            {
                Func<Func<SbEdge, bool>, Dictionary<SbEdge, int>> lanes = pick => AssignLanes(
                    edges.Where(e => levelOf[e.Dst] == index && pick(e))
                        .Select(e => new KeyValuePair<double[], SbEdge>(new[] { laneX[e], inletX[e] }, e)).ToList());
                bottomJogs.Add(lanes(e => levelOf[e.Src] < index));
                rowJogs.Add(lanes(e => levelOf[e.Src] == index));
                topJogs.Add(lanes(e => levelOf[e.Src] > index));
            }
            var clears = new List<double>();
            var corridors = new List<double>();
            for (int index = 0; index < levels.Count; index++)
            {
                int count = bottomJogs[index].Count > 0 ? bottomJogs[index].Values.Max() + 1 : 0;
                clears.Add(count > 0 ? Math.Max(p.LevelClear, p.JogBase + count * p.JogStep + p.JogBase) : p.LevelClear);
                int countTop = topJogs[index].Count > 0 ? topJogs[index].Values.Max() + 1 : 0;
                corridors.Add(countTop > 0 ? p.JogBase + countTop * p.JogStep : 0.0);
            }

            // ---- the same x positions with each level's real clearance, then stack the levels
            double usedRight = right;
            var pitches = new List<double>();
            for (int index = 0; index < levels.Count; index++)
            {
                long key = levels[index].Key;
                Dictionary<int, double?> wanted = wantedCache[key];
                Dictionary<int, List<double>> blocked = blockedCache[key];
                SbBand band = BandLv(SbLogic.GroupsOf(groupsByLevel, key), xStart, right,
                    i => blocked.ContainsKey(i) ? blocked[i] : new List<double>(), p, clears[index],
                    rowsFor.ContainsKey(key) ? rowsFor[key] : new List<int>(),
                    i => wanted.ContainsKey(i) ? wanted[i] : null, null);
                bands[key] = band;
                usedRight = Math.Max(usedRight, band.Right + p.RoomGap);
                pitches.Add(SbLogic.LevelPitch(band.Height + corridors[index], levels[index].LabelH, p));
            }
            double usedTop;
            bool fits;
            List<double> ys = SbLogic.StackLevels(pitches, frame, out usedTop, out fits);

            var layout = new SbLayout { Height = usedTop - bottom, Fits = fits, Right = usedRight, Depth = depth };
            var absBox = new Dictionary<long, double[]>();
            for (int index = 0; index < levels.Count; index++)
            {
                layout.AddBand(levels[index], bands[levels[index].Key], ys[index], left, usedRight, p);
                foreach (long id in bands[levels[index].Key].Items.Keys)
                {
                    SbItem item = itemOf[id];
                    double[] at = layout.Items[id];
                    layout.Pads[id] = item.SlotPad;
                    layout.Widths[id] = item.W;
                    absBox[id] = new[] { at[0], at[1], at[0] + item.W, at[1] + item.H };
                }
            }

            // ---- the routes
            foreach (SbEdge e in edges)
            {
                double[] s = absBox[e.Src], t = absBox[e.Dst];
                double xOut = laneX[e], xIn = inletX[e];
                int srcLevel = levelOf[e.Src], dstLevel = levelOf[e.Dst];
                var route = new SbRoute { Label = e.Label, Src = e.Src, Dst = e.Dst, Tag = e };
                int lane;
                if (srcLevel < dstLevel)
                {
                    bottomJogs[dstLevel].TryGetValue(e, out lane);
                    double yJog = ys[dstLevel] + p.JogBase + lane * p.JogStep;
                    route.Points.AddRange(new[] { new[] { xOut, s[3] }, new[] { xOut, yJog }, new[] { xIn, yJog }, new[] { xIn, t[1] } });
                }
                else if (srcLevel == dstLevel)
                {
                    // the supplying board is on the row below: up out of its top, across between the rows, up into the fed board
                    rowJogs[dstLevel].TryGetValue(e, out lane);
                    double yJog = s[3] + p.JogBase + lane * p.JogStep;
                    if (t[1] <= s[3])
                    {
                        yJog = Math.Max(yJog, t[3] + p.JogBase + lane * p.JogStep);
                        route.Points.AddRange(new[] { new[] { xOut, s[3] }, new[] { xOut, yJog }, new[] { xIn, yJog }, new[] { xIn, t[3] } });
                    }
                    else
                    {
                        if (yJog >= t[1]) yJog = t[1] - 1e-9;
                        route.Points.AddRange(new[] { new[] { xOut, s[3] }, new[] { xOut, yJog }, new[] { xIn, yJog }, new[] { xIn, t[1] } });
                    }
                }
                else
                {
                    // downwards: out of the bottom, into the top of the fed board
                    topJogs[dstLevel].TryGetValue(e, out lane);
                    double yC = ys[dstLevel] + bands[levels[dstLevel].Key].Height + p.JogBase + lane * p.JogStep;
                    route.Points.AddRange(new[] { new[] { xOut, s[1] }, new[] { xOut, yC }, new[] { xIn, yC }, new[] { xIn, t[3] } });
                }
                layout.Routes.Add(route);
                // a vertical run through a board it does not serve
                for (int n = 0; n + 1 < route.Points.Count; n++)
                {
                    double[] a = route.Points[n], b = route.Points[n + 1];
                    if (Math.Abs(a[0] - b[0]) > 1e-9) continue;
                    double lo = Math.Min(a[1], b[1]), hi = Math.Max(a[1], b[1]);
                    foreach (KeyValuePair<long, double[]> box in absBox)
                    {
                        if (box.Key == e.Src || box.Key == e.Dst) continue;
                        if (box.Value[0] < a[0] && a[0] < box.Value[2] && box.Value[1] < hi && box.Value[3] > lo)
                            layout.Clashes.Add(new KeyValuePair<string, long>(e.Label, box.Key));
                    }
                }
            }
            return layout;
        }

        // ------------------------------------------------------------------ ducts and pipes

        private sealed class RiserRow
        {
            public double Bottom;
            public List<int> Nets = new List<int>();
            public List<long> Items = new List<long>();
        }

        public static SbLayout PlanRisers(List<SbLevelRow> levels, Dictionary<long, List<SbGroup>> groupsByLevel, List<SbNet> allNets,
            double[] frame, SbParams p)
        {
            double left = frame[0], bottom = frame[1], right = frame[2];
            var itemOf = new Dictionary<long, SbItem>();
            foreach (List<SbGroup> groups in groupsByLevel.Values)
                foreach (SbGroup group in groups)
                    foreach (SbItem item in group.Items) itemOf[item.Id] = item;

            // a network is drawn when two or more of the items it joins are on the drawing
            var nets = new List<SbNet>();
            var netsOf = new Dictionary<long, List<int>>();
            foreach (SbNet net in allNets)
            {
                List<long> members = net.Members.Distinct().Where(itemOf.ContainsKey).ToList();
                if (members.Count < 2) continue;
                foreach (long id in members)
                {
                    List<int> list;
                    if (!netsOf.TryGetValue(id, out list)) netsOf[id] = list = new List<int>();
                    list.Add(nets.Count);
                }
                nets.Add(net);
            }
            // an item on several networks gets a slot wide enough for their drops to arrive side by side
            foreach (SbItem item in itemOf.Values)
            {
                int n = netsOf.ContainsKey(item.Id) ? netsOf[item.Id].Count : 0;
                if (item.SymW < 0) item.SymW = item.W;
                double slot = n > 1 ? Math.Max(item.SymW, n * p.Gap) : item.SymW;
                item.W = slot;
                item.SlotPad = (slot - item.SymW) / 2.0;
            }

            // the riser zone sits between the level labels and the first room
            double zone = SbLogic.LabelStart(levels, left);
            var riserX = new List<double>();
            for (int i = 0; i < nets.Count; i++) riserX.Add(zone + (i + 1) * p.RiserGap);
            double xStart = nets.Count > 0 ? zone + (nets.Count + 1) * p.RiserGap : zone;

            var bands = new List<SbBand>();
            var bandRows = new List<List<RiserRow>>();
            var pitches = new List<double>();
            double usedRight = right;
            foreach (SbLevelRow level in levels)
            {
                List<SbGroup> groups = SbLogic.GroupsOf(groupsByLevel, level.Key);
                // which row each room wraps onto; a room is never wrapped inside itself, or a drop would cross the row beneath
                var wrapped = new List<List<KeyValuePair<SbGroup, SbBlock>>>();
                var xs = new List<List<double>>();
                double cursorX = xStart;
                foreach (SbGroup group in groups)
                {
                    SbBlock block = SbLogic.BlockForGroup(group, 1e9, p);
                    if (wrapped.Count == 0 || (cursorX > xStart && cursorX + block.W > right))
                    {
                        wrapped.Add(new List<KeyValuePair<SbGroup, SbBlock>>());
                        xs.Add(new List<double>());
                        cursorX = xStart;
                    }
                    wrapped[wrapped.Count - 1].Add(new KeyValuePair<SbGroup, SbBlock>(group, block));
                    xs[xs.Count - 1].Add(cursorX);
                    cursorX += block.W + p.RoomGap;
                }
                // each row sits above a band holding one branch line per network that serves it
                var band = new SbBand { Right = xStart, Rows = wrapped.Count };
                var rows = new List<RiserRow>();
                double prevTop = 0.0;
                for (int r = 0; r < wrapped.Count; r++)
                {
                    var row = new RiserRow();
                    foreach (KeyValuePair<SbGroup, SbBlock> entry in wrapped[r])
                        foreach (SbItem item in entry.Key.Items)
                        {
                            row.Items.Add(item.Id);
                            if (netsOf.ContainsKey(item.Id))
                                foreach (int n in netsOf[item.Id]) if (!row.Nets.Contains(n)) row.Nets.Add(n);
                        }
                    row.Nets.Sort();
                    double branchBand = row.Nets.Count > 0 ? 2.0 * p.JogBase + (row.Nets.Count - 1) * p.JogStep : 0.0;
                    row.Bottom = r == 0 ? Math.Max(p.LevelClear, branchBand) : prevTop + Math.Max(p.RoomGap, branchBand);
                    double rowH = 0.0;
                    for (int g = 0; g < wrapped[r].Count; g++)
                    {
                        band.Add(wrapped[r][g].Key, wrapped[r][g].Value, xs[r][g], row.Bottom);
                        rowH = Math.Max(rowH, wrapped[r][g].Value.H);
                    }
                    prevTop = row.Bottom + rowH;
                    rows.Add(row);
                }
                bands.Add(band);
                bandRows.Add(rows);
                usedRight = Math.Max(usedRight, band.Right + p.RoomGap);
                pitches.Add(SbLogic.LevelPitch(band.Height, level.LabelH, p));
            }
            double usedTop;
            bool fits;
            List<double> ys = SbLogic.StackLevels(pitches, frame, out usedTop, out fits);

            var layout = new SbLayout { Height = usedTop - bottom, Fits = fits, Right = usedRight, Risers = nets.Count };
            for (int index = 0; index < levels.Count; index++) layout.AddBand(levels[index], bands[index], ys[index], left, usedRight, p);
            foreach (SbItem item in itemOf.Values)
            {
                if (!layout.Items.ContainsKey(item.Id)) continue;
                layout.Pads[item.Id] = item.SlotPad;
                layout.Widths[item.Id] = item.W;
            }

            // ---- each network: a branch along every row it serves, a drop into each item, and the riser joining the branches
            for (int n = 0; n < nets.Count; n++)
            {
                var branchYs = new List<double>();
                for (int index = 0; index < levels.Count; index++)
                {
                    foreach (RiserRow row in bandRows[index])
                    {
                        int lane = row.Nets.IndexOf(n);
                        if (lane < 0) continue;
                        double y = ys[index] + row.Bottom - p.JogBase - lane * p.JogStep;
                        double reach = riserX[n];
                        foreach (long id in row.Items)
                        {
                            List<int> mine;
                            if (!netsOf.TryGetValue(id, out mine) || !mine.Contains(n)) continue;
                            double[] at = layout.Items[id];
                            double x = OutletXs(at[0] + itemOf[id].W / 2.0, mine.Count, p.Gap)[mine.IndexOf(n)];
                            layout.Segments.Add(new[] { x, y, x, at[1] });
                            reach = Math.Max(reach, x);
                        }
                        layout.Segments.Add(new[] { riserX[n], y, reach, y });
                        branchYs.Add(y);
                    }
                }
                if (branchYs.Count == 0) continue;
                if (branchYs.Max() - branchYs.Min() > 1e-9) layout.Segments.Add(new[] { riserX[n], branchYs.Min(), riserX[n], branchYs.Max() });
                if (!string.IsNullOrEmpty(nets[n].Label)) layout.LineLabels.Add(new SbLabel { X = riserX[n], Y = branchYs.Min(), Text = nets[n].Label });
            }
            return layout;
        }
    }
}
