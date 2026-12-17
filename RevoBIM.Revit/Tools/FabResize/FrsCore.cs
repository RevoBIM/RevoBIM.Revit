using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Fabrication;
using RevoBIM.Helpers;
using RevoBIM.Tools.FabConnect;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Tools.FabResize
{
    /// <summary>One straight size found in the selection, and what it is to become.</summary>
    public sealed class FrsSize
    {
        public string Label = "";
        public int ServiceId;
        public double Width, Depth; // feet, as Revit gives them
        public bool Round;
        public string NewText = "";
    }

    public sealed class FrsResult
    {
        public string Outcome = "";
        public int Failed, NotChanged, Rejoined, StillOpen;
        public List<ElementId> Problems = new List<ElementId>();
    }

    /// <summary>
    /// FAB Resize / Change Service (new, not in pyRevit): Revit's change-service and change-size tools run through the API
    /// on the selection (optionally its whole connected run), then every joint that came apart is looked for and rejoined
    /// with FAB Connect's methods: the step the forum threads say Revit leaves undone at couplings and transitions.
    /// </summary>
    public static class FrsCore
    {
        public const string Version = "1.0.1";
        public const string Tool = "FAB Resize / Change Service";
        public const string SettingsFile = "fab_resize.txt";
        public const string DebugFile = "fab_resize_debug.txt";
        public const string ErrorFile = "fab_resize_last_error.txt";

        public static string SizeText(double widthFt, double depthFt, bool round)
        {
            return round
                ? "Ø" + Fab.F(Fab.Mm(widthFt))
                : Fab.F(Fab.Mm(widthFt)) + "x" + Fab.F(Fab.Mm(depthFt));
        }

        /// <summary>The straight sizes in the selection, read from Revit's own size map.</summary>
        public static List<FrsSize> Sizes(Document doc, ISet<ElementId> ids, FabLog log)
        {
            var list = new List<FrsSize>();
            try
            {
                var svc = new FabricationNetworkChangeService(doc);
                svc.SetSelection(ids);
                foreach (FabricationPartSizeMap m in svc.GetMapOfAllSizesForStraights())
                {
                    bool round = m.ProfileType == ConnectorProfileType.Round;
                    string svcName = "";
                    try { svcName = Fab.Config(doc).GetService(m.ServiceId).Name; } catch (Exception) { }
                    list.Add(new FrsSize
                    {
                        ServiceId = m.ServiceId, Width = m.WidthDiameter, Depth = m.Depth, Round = round,
                        Label = SizeText(m.WidthDiameter, m.Depth, round) + (svcName.Length > 0 ? "  (" + svcName + ")" : ""),
                    });
                }
            }
            catch (Exception err) { log.Write("sizes: could not read them: " + err.Message); }
            return list;
        }

        /// <summary>"500x300", "500 x 300" or "315" (round) in mm, to feet. False if it cannot be read.</summary>
        public static bool ParseSize(string text, bool round, out double w, out double d)
        {
            w = d = 0;
            string[] parts = (text ?? "").ToLowerInvariant().Replace("ø", "").Replace(',', '.').Split(new[] { 'x', '*', '×' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return false;
            double a, b = 0;
            if (!double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out a) || a <= 0) return false;
            if (parts.Length > 1 && (!double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out b) || b <= 0)) return false;
            w = Fab.Ft(a);
            d = parts.Length > 1 ? Fab.Ft(b) : (round ? Fab.Ft(a) : 0);
            return parts.Length > 1 || round;
        }

        public static FrsResult Apply(Document doc, ISet<ElementId> ids, int? serviceId, int paletteIndex, List<FrsSize> sizes, double rejoinMm, FabLog log)
        {
            var result = new FrsResult();
            var before = new HashSet<ElementId>(ids);
            List<ElementId> area = ids.ToList();
            using (var t = new Transaction(doc, "RevoBIM FAB Resize / Change Service"))
            {
                Fab.Quiet(t);
                t.Start();
                var svc = new FabricationNetworkChangeService(doc);
                svc.SetSelection(ids);
                if (serviceId.HasValue)
                {
                    svc.SetServiceId(serviceId.Value);
                    svc.SetPaletteId(paletteIndex);
                    log.Write("service: to " + serviceId.Value + ", palette " + paletteIndex);
                }
                var changes = sizes.Where(s => !string.IsNullOrWhiteSpace(s.NewText)).ToList();
                if (changes.Count > 0)
                {
                    ISet<FabricationPartSizeMap> maps = svc.GetMapOfAllSizesForStraights();
                    foreach (FabricationPartSizeMap m in maps)
                    {
                        FrsSize s = changes.FirstOrDefault(c => c.ServiceId == m.ServiceId && Math.Abs(c.Width - m.WidthDiameter) < 1e-6 && Math.Abs(c.Depth - m.Depth) < 1e-6);
                        double w, d;
                        if (s == null || !ParseSize(s.NewText, s.Round, out w, out d)) continue;
                        m.MappedWidthDiameter = w;
                        m.MappedDepth = d;
                        if (serviceId.HasValue) m.MappedServiceId = serviceId.Value;
                        log.Write("size: " + s.Label + " -> " + s.NewText);
                    }
                    svc.SetMapOfSizesForStraights(maps);
                }
                FabricationNetworkChangeServiceResult r = svc.ApplyChange();
                result.Outcome = r.ToString();
                try { result.Failed = svc.GetElementsThatFailed().Count; result.Problems.AddRange(svc.GetElementsThatFailed()); } catch (Exception) { }
                try { result.NotChanged = svc.GetStraightsThatWereNotChanged().Count; result.Problems.AddRange(svc.GetStraightsThatWereNotChanged()); } catch (Exception) { }
                log.Write("apply: " + r + ", failed " + result.Failed + ", straights not changed " + result.NotChanged);
                if (r == FabricationNetworkChangeServiceResult.InvalidSelection || r == FabricationNetworkChangeServiceResult.UserAborted)
                {
                    t.RollBack();
                    return result;
                }
                doc.Regenerate();

                // Rejoin what came apart, in and around the changed parts.
                List<FabricationPart> near = Fab.Around(doc, area.Where(id => doc.GetElement(id) != null), 1000);
                var settings = FcnCore.Load();
                var flog = new FcnLog();
                foreach (KeyValuePair<FabricationPart, FabricationPart> pair in Fab.NearPairs(near, rejoinMm))
                {
                    if (!pair.Key.IsValidObject || !pair.Value.IsValidObject) continue;
                    FcnResult j = FcnRevit.Join(doc, pair.Key, pair.Value, settings, flog);
                    log.Write("rejoin: " + pair.Key.Id + " + " + pair.Value.Id + " -> " + (j.Ok ? j.Method : "no"));
                    if (j.Ok) result.Rejoined++;
                }
                near = Fab.Around(doc, area.Where(id => doc.GetElement(id) != null), 1000);
                List<KeyValuePair<FabricationPart, FabricationPart>> left = Fab.NearPairs(near, rejoinMm);
                result.StillOpen = left.Count;
                foreach (var p in left) { result.Problems.Add(p.Key.Id); result.Problems.Add(p.Value.Id); }
                t.CommitOrThrow();
            }
            result.Problems = result.Problems.Distinct().ToList();
            log.Write("result: rejoined " + result.Rejoined + ", still apart " + result.StillOpen);
            return result;
        }
    }
}
