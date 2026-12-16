using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.CloudView
{
    /// <summary>Something kept per open document. Closed documents are dropped when the next one is asked for.</summary>
    public sealed class DocMap<T> where T : class, new()
    {
        private readonly List<KeyValuePair<Document, T>> items = new List<KeyValuePair<Document, T>>();

        public T For(Document doc)
        {
            items.RemoveAll(kv => !kv.Key.IsValidObject);
            foreach (var kv in items)
                if (kv.Key.Equals(doc)) return kv.Value;
            var made = new T();
            items.Add(new KeyValuePair<Document, T>(doc, made));
            return made;
        }
    }

    /// <summary>
    /// The one filter a cloud has, shared by Cloud Manager (its zone and storeys) and Cloud Cleaner (its cuts): each changes its own
    /// part here and the two are put on the clouds together, so neither wipes the other's. Planes keep the side their normal
    /// points at, in model feet.
    /// </summary>
    public static class CvCut
    {
        private sealed class Parts
        {
            public List<CutPlane> Zone = new List<CutPlane>(), Cleaner = new List<CutPlane>();
            public int CleanerSteps;
        }

        private static readonly DocMap<PartsBox> Docs = new DocMap<PartsBox>();

        private sealed class PartsBox
        {
            public Parts Now = new Parts();
        }

        /// <summary>How many Cloud Cleaner steps are on.</summary>
        public static int CleanerSteps(Document doc) => Docs.For(doc).Now.CleanerSteps;

        /// <summary>Is the filter Revit holds the one that was asked for? An undo in Revit, or a cloud reloaded, can drop it.</summary>
        public static bool Standing(Document doc)
        {
            Parts p = Docs.For(doc).Now;
            if (p.Zone.Count + p.Cleaner.Count == 0) return true;
            List<Autodesk.Revit.DB.PointCloudInstance> clouds = CvRevit.Clouds(doc);
            return clouds.Count > 0 && clouds.All(c => CvRevit.FilterState(c) == "Isolate");
        }

        /// <summary>The cuts showing now, or none when Revit no longer has them on.</summary>
        public static List<CutPlane> Active(Document doc)
        {
            Parts p = Docs.For(doc).Now;
            return Standing(doc) ? p.Zone.Concat(p.Cleaner).ToList() : new List<CutPlane>();
        }

        /// <summary>Forget both parts without touching the clouds: Revit has already dropped them.</summary>
        public static void Forget(Document doc) => Docs.For(doc).Now = new Parts();

        public static bool SetZone(Document doc, List<CutPlane> zone, string tool, out string why)
        {
            Parts p = Docs.For(doc).Now;
            return Push(doc, new Parts { Zone = zone, Cleaner = p.Cleaner, CleanerSteps = p.CleanerSteps }, tool, "Cloud Manager", out why);
        }

        public static bool SetCleaner(Document doc, List<CutPlane> cuts, int steps, string tool, string transaction, out string why)
        {
            return Push(doc, new Parts { Zone = Docs.For(doc).Now.Zone, Cleaner = cuts, CleanerSteps = steps }, tool, transaction, out why);
        }

        /// <summary>One transaction over every cloud, read back after the commit.</summary>
        private static bool Push(Document doc, Parts want, string tool, string transaction, out string why)
        {
            List<Autodesk.Revit.DB.PointCloudInstance> clouds = CvRevit.Clouds(doc);
            if (clouds.Count == 0)
            {
                why = "This model has no point clouds";
                return false;
            }
            List<CutPlane> planes = want.Zone.Concat(want.Cleaner).ToList();
            int sign = planes.Count > 0 ? CvCleaner.PlaneSignFor(clouds, planes) : 1;
            List<CutPlane> signed = CvCore.Signed(planes, sign);
            bool ok = CvRevit.Transact(doc, transaction, () =>
            {
                foreach (var c in clouds)
                {
                    if (signed.Count > 0) CvRevit.Isolate(c, signed);
                    else CvRevit.ClearFilter(c);
                }
            }, out why);
            List<string> states = clouds.Select(CvRevit.FilterState).ToList();
            string expect = planes.Count > 0 ? "Isolate" : "None";
            int good = states.Count(s => s == expect);
            CvCore.Log(tool, "filter: " + want.Zone.Count + " zone + " + want.Cleaner.Count + " cleaner plane(s), sign " + sign + " on " + clouds.Count +
                             " cloud(s): ok=" + ok + ", read back [" + string.Join(", ", states.Select(s => s ?? "?")) + "] " + why);
            if (!ok) return false;
            if (good != clouds.Count)
            {
                why = "Revit accepted it but " + (clouds.Count - good) + " of " + clouds.Count + " clouds did not change";
                return false;
            }
            Docs.For(doc).Now = want;
            why = "";
            return true;
        }

        public static void Refresh(UIDocument uidoc)
        {
            try
            {
                uidoc.RefreshActiveView();
            }
            catch (Exception)
            {
            }
        }
    }
}
