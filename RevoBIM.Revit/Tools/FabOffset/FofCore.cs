using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;
using RevoBIM.Tools.FabConnect;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Tools.FabOffset
{
    public sealed class FofResult
    {
        public int Moved, Boundaries, Rejoined;
        public List<ElementId> Open = new List<ElementId>();
        public List<string> Notes = new List<string>();
    }

    /// <summary>
    /// FAB Offset (new, not in pyRevit): move the selected fabrication parts by a distance (up, down, or across the view)
    /// and join them back to the run they came off. Where the run meets the moved parts it is cut, the parts are moved,
    /// and each joint is remade with FAB Connect's methods: Revit's Stretch and Fit from a fitting on either side, which
    /// adds the offset fittings and straights the service has. A straight meeting a straight across an offset cannot be
    /// filled that way: include the fitting next to it, or that joint is left open and reported.
    /// </summary>
    public static class FofCore
    {
        public const string Version = "1.0.1";
        public const string Tool = "FAB Offset";
        public const string SettingsFile = "fab_offset.txt";
        public const string DebugFile = "fab_offset_debug.txt";
        public const string ErrorFile = "fab_offset_last_error.txt";

        public static FofResult Move(Document doc, List<FabricationPart> parts, XYZ by, bool rejoin, FabLog log)
        {
            var r = new FofResult();
            var set = new HashSet<ElementId>(parts.Select(p => p.Id));

            // Hangers on the moved parts go with them.
            var hangers = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_FabricationHangers).WhereElementIsNotElementType()
                .Cast<Element>().OfType<FabricationPart>()
                .Where(h =>
                {
                    try { FabricationHostedInfo hi = h.GetHostedInfo(); return hi != null && set.Contains(hi.HostId); } catch (Exception) { return false; }
                }).Select(h => h.Id).ToList();

            // Where the moved parts meet the rest of the run.
            var cuts = new List<Tuple<ElementId, int, ElementId, int>>();
            foreach (FabricationPart p in parts)
                foreach (Connector c in Fab.Ends(p))
                {
                    if (!c.IsConnected) continue;
                    foreach (Connector o in c.AllRefs)
                    {
                        var op = o.Owner as FabricationPart;
                        if (op == null || set.Contains(op.Id) || Fab.IsHanger(op) || o.ConnectorType != ConnectorType.End) continue;
                        cuts.Add(Tuple.Create(p.Id, c.Id, op.Id, o.Id));
                    }
                }
            r.Boundaries = cuts.Count;
            log.Write("move: " + parts.Count + " part(s), " + hangers.Count + " hanger(s), " + cuts.Count + " joint(s) to the rest of the run, by " + Fab.Pt(by));

            using (var t = new Transaction(doc, "RevoBIM FAB Offset"))
            {
                Fab.Quiet(t);
                t.Start();
                foreach (var cut in cuts)
                {
                    Connector a = Lookup(doc, cut.Item1, cut.Item2), b = Lookup(doc, cut.Item3, cut.Item4);
                    if (a != null && b != null && a.IsConnectedTo(b)) a.DisconnectFrom(b);
                }
                var ids = new List<ElementId>(set);
                ids.AddRange(hangers);
                ElementTransformUtils.MoveElements(doc, ids, by);
                doc.Regenerate();
                r.Moved = set.Count;

                if (rejoin && cuts.Count > 0)
                {
                    Dictionary<string, string> settings = FcnCore.Load();
                    settings["max_gap_mm"] = (Fab.Mm(by.GetLength()) * 2 + 1000).ToString(CultureInfo.InvariantCulture);
                    settings["allow_fill"] = "1";
                    settings["allow_move_loose"] = "0";
                    var flog = new FcnLog();
                    foreach (var cut in cuts)
                    {
                        var stay = doc.GetElement(cut.Item3) as FabricationPart;
                        var moved = doc.GetElement(cut.Item1) as FabricationPart;
                        if (stay == null || moved == null) continue;
                        FcnResult j = FcnRevit.Join(doc, stay, moved, settings, flog);
                        log.Write("rejoin: " + stay.Id + " (" + Fab.Kind(stay) + ") + " + moved.Id + " (" + Fab.Kind(moved) + ") -> " + (j.Ok ? j.Method : "no"));
                        if (j.Ok) r.Rejoined++;
                        else
                        {
                            r.Open.Add(stay.Id);
                            r.Open.Add(moved.Id);
                            r.Notes.Add(stay.Id + " to " + moved.Id + ": " + (Fab.IsStraight(stay) && Fab.IsStraight(moved)
                                ? "a straight meets a straight - include the fitting next to it in the selection"
                                : j.Reason.Split('\n')[0]));
                        }
                    }
                }
                t.CommitOrThrow();
            }
            log.Write("result: moved " + r.Moved + ", rejoined " + r.Rejoined + " of " + r.Boundaries);
            return r;
        }

        private static Connector Lookup(Document doc, ElementId id, int connector)
        {
            var p = doc.GetElement(id) as FabricationPart;
            try { return p == null ? null : p.ConnectorManager.Lookup(connector); } catch (Exception) { return null; }
        }
    }
}
