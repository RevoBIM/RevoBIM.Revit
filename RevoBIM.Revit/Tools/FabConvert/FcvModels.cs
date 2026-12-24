using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RevoBIM.Tools.FabConvert
{
    // FAB Convert's data, with no Revit API in it: the window, the matching and the DW/144 checks are built on these, so
    // they can be run and tested without Revit. FcvRevit.cs fills them from the model. Lengths are mm, ids are longs.

    public enum FcvKind { Straight, Bend, Tee, Cross, Transition, Offset, Tap, Cap, Union, Damper, Valve, Accessory, Flex, Other }

    public enum FcvShape { Any, Rect, Round, Oval }

    public enum FcvLevel { Blocker, Warning, Info }

    /// <summary>One duct, pipe, fitting or accessory of the design model.</summary>
    public sealed class FcvElement
    {
        public long Id;
        public string SystemKey = "";
        public string FamilyKey = "";
        public FcvKind Kind;
        public FcvShape Shape;
        public double W, H, W2, H2;
        public double LengthMm;
        /// <summary>Bends only: inside radius worked out from the two ends; NaN when it cannot be.</summary>
        public double ThroatMm = double.NaN;
        public double BendWidthMm;
        /// <summary>Transitions only: the steepest side, in degrees off the centreline.</summary>
        public double TaperDeg = double.NaN;
        public double VelocityMs;
        public int OpenEnds;
        public bool OutsideScope;
        public bool Insulated;
        public bool HasText;
        /// <summary>Why this element is left out of the conversion (in a group, owned by someone else...), or empty.</summary>
        public string Hold = "";

        public string Size { get { return FcvText.Size(Shape, W, H); } }
    }

    /// <summary>One line on a system's node: a family type (or duct type) and how many the system has.</summary>
    public sealed class FcvRow
    {
        public string FamilyKey = "";
        public string Label = "";
        public FcvKind Kind;
        public FcvShape Shape;
        public int Count;
        /// <summary>True for in-line items, which Revit swaps by family type; the rest are steered by which parts are allowed.</summary>
        public bool Inline;
        public long SymbolId;
    }

    public sealed class FcvSystem
    {
        public string Key = "";
        public string Name = "";
        public bool Pipe;
        public double PressurePa;
        public List<FcvRow> Rows = new List<FcvRow>();
        public List<FcvElement> Elements = new List<FcvElement>();

        public double MaxVelocity { get { return Elements.Count == 0 ? 0 : Elements.Max(e => e.VelocityMs); } }
        public string RowKey(FcvRow r) { return Key + "\u001f" + r.FamilyKey; }
    }

    public sealed class FcvButton
    {
        public int ServiceId;
        public string ServiceName = "";
        public int Palette, Index;
        public string PaletteName = "", Name = "";
        public FcvKind Kind;
        public FcvShape Shape;
        public bool Excluded;
        public byte[] Png;
        public bool ImageAsked;

        public string Key { get { return ServiceId + "|" + Palette + "|" + Index; } }
    }

    public sealed class FcvService
    {
        public int Id;
        public string Name = "";
        public bool Duct, Pipe;
        public List<FcvButton> Buttons = new List<FcvButton>();
    }

    /// <summary>What was read from the model, and where from.</summary>
    public sealed class FcvSnapshot
    {
        public string Project = "";
        public string Scope = "";
        public bool ViewOnly;
        public bool HasConfiguration;
        public List<FcvSystem> Systems = new List<FcvSystem>();
        public List<FcvService> Services = new List<FcvService>();
    }

    public sealed class FcvIssue
    {
        public FcvLevel Level { get; set; }
        public string Check { get; set; }
        public string System { get; set; }
        public string SystemKey = "";
        public string Detail { get; set; }
        public string Fix { get; set; }
        public List<long> Ids = new List<long>();
        public int Count { get { return Ids.Count; } }
        public string CountText { get { return Ids.Count == 0 ? "" : Ids.Count.ToString(); } }
    }

    public sealed class FcvSystemResult
    {
        public string System { get; set; }
        public string SystemKey = "";
        public string Service { get; set; }
        public string Outcome { get; set; }
        public int Asked { get; set; }
        public int Converted { get; set; }
        public int Left { get; set; }
        public int Parts { get; set; }
        public string Detail { get; set; }
        public bool Bad;
        public List<long> LeftIds = new List<long>();
        public List<long> PartIds = new List<long>();
    }

    public sealed class FcvRunResult
    {
        public bool Trial;
        public double Seconds;
        public List<FcvSystemResult> Systems = new List<FcvSystemResult>();
        public List<FcvDisconnect> Disconnects = new List<FcvDisconnect>();
        public List<FcvIssue> Preflight = new List<FcvIssue>();
    }

    /// <summary>Two ends that should meet and do not, or an end with nothing near it.</summary>
    public sealed class FcvDisconnect
    {
        public long A, B;
        public int ConnectorA = -1, ConnectorB = -1;
        public double X, Y, Z;
        public bool Stale;          // found in a trial run, so A and B no longer exist
        public string Side { get; set; }
        public string Where { get; set; }
        public string From { get; set; }
        public string To { get; set; }
        public string Gap { get; set; }
        public string Why { get; set; }
        public string Status { get; set; }
        public List<string> Ways { get; set; } = new List<string>();
        public string Way { get; set; }
        public bool CanFix { get { return !Stale && Ways.Count > 0; } }
    }

    /// <summary>The names of the ways to connect, shared by the list and the code that does them.</summary>
    public static class FcvWays
    {
        public const string Auto = "Auto: first that works";
        // design side
        public const string JoinEnds = "Join the ends";
        public const string Extend = "Extend the duct or pipe";
        public const string Transition = "Add a transition";
        public const string Elbow = "Add a bend";
        public const string Takeoff = "Tap into the side";
        // fabrication side (FAB Connect's ways)
        public const string FabJoin = "Join in place";
        public const string FabLength = "Lengthen or shorten a straight";
        public const string FabMove = "Move the loose part";
        public const string FabFill = "Stretch and fit";

        /// <summary>FAB Connect's own name for a way; null tries them all.</summary>
        public static string FabKey(string way)
        {
            switch (way)
            {
                case FabJoin: return "join";
                case FabLength: return "lengthen";
                case FabMove: return "move";
                case FabFill: return "stretch";
                default: return null;
            }
        }
    }

    /// <summary>The matches: which service each system goes to, which parts each fitting may become, and where the nodes sit.</summary>
    public sealed class FcvGraph
    {
        public FcvSnapshot Model = new FcvSnapshot();
        public Dictionary<string, int> SystemService = new Dictionary<string, int>();
        public Dictionary<string, List<string>> RowButtons = new Dictionary<string, List<string>>();
        /// <summary>DW/144 class chosen for a system: A, B or C; missing means worked out.</summary>
        public Dictionary<string, string> SystemClass = new Dictionary<string, string>();
        public HashSet<string> SystemOff = new HashSet<string>();
        public HashSet<int> ShownServices = new HashSet<int>();
        public HashSet<string> ShownButtons = new HashSet<string>();
        public Dictionary<string, double[]> Positions = new Dictionary<string, double[]>();

        public FcvService Service(int id) { return Model.Services.FirstOrDefault(s => s.Id == id); }

        public FcvService ServiceOf(FcvSystem s)
        {
            int id;
            return SystemService.TryGetValue(s.Key, out id) ? Service(id) : null;
        }

        public FcvButton Button(string key)
        {
            foreach (FcvService s in Model.Services)
                foreach (FcvButton b in s.Buttons)
                    if (b.Key == key) return b;
            return null;
        }

        public List<FcvButton> ButtonsOf(FcvSystem s, FcvRow r)
        {
            List<string> keys;
            if (!RowButtons.TryGetValue(s.RowKey(r), out keys)) return new List<FcvButton>();
            return keys.Select(Button).Where(b => b != null).ToList();
        }

        public void Wire(FcvSystem s, FcvRow r, FcvButton b)
        {
            string k = s.RowKey(r);
            List<string> keys;
            if (!RowButtons.TryGetValue(k, out keys)) RowButtons[k] = keys = new List<string>();
            if (r.Inline) keys.Clear();      // a family type becomes one part type; a fitting may be allowed several
            if (!keys.Contains(b.Key)) keys.Add(b.Key);
            ShownButtons.Add(b.Key);
        }

        public void Unwire(string rowKey, string buttonKey)
        {
            List<string> keys;
            if (!RowButtons.TryGetValue(rowKey, out keys)) return;
            keys.Remove(buttonKey);
            if (keys.Count == 0) RowButtons.Remove(rowKey);
        }

        /// <summary>
        /// The buttons to switch off while a system is converted, so its wired fittings get the parts they were married to:
        /// for each wired kind and shape, every other part of that kind and shape in the service. Straights and fittings only.
        /// </summary>
        public Dictionary<string, bool> Exclusions(FcvSystem s)
        {
            var result = new Dictionary<string, bool>();
            FcvService service = ServiceOf(s);
            if (service == null) return result;
            var wired = new List<FcvButton>();
            foreach (FcvRow r in s.Rows.Where(r => !r.Inline))
                wired.AddRange(ButtonsOf(s, r).Where(b => b.ServiceId == service.Id));
            foreach (FcvButton b in service.Buttons)
            {
                if (wired.Any(w => w.Key == b.Key)) { if (b.Excluded) result[b.Key] = false; continue; }
                if (b.Excluded) continue;
                // Exactly the same shape: a taper match must not take away square to round, which has no one shape.
                if (wired.Any(w => w.Kind == b.Kind && w.Shape == b.Shape)) result[b.Key] = true;
            }
            return result;
        }

        /// <summary>A line that changes whenever a match does, to tell whether a trial run is still about these matches.</summary>
        public string Signature()
        {
            var parts = new List<string>();
            foreach (var kv in SystemService.OrderBy(k => k.Key)) parts.Add(kv.Key + ">" + kv.Value + (SystemOff.Contains(kv.Key) ? "off" : ""));
            foreach (var kv in RowButtons.OrderBy(k => k.Key)) parts.Add(kv.Key + ">" + string.Join(",", kv.Value.OrderBy(x => x)));
            return string.Join(";", parts);
        }
    }

    public static class FcvText
    {
        public static string F(double v, string format = "0.#") { return v.ToString(format, CultureInfo.InvariantCulture); }

        public static string Size(FcvShape shape, double w, double h)
        {
            if (w <= 0) return "?";
            return shape == FcvShape.Round ? "\u00d8" + F(w, "0") : F(w, "0") + "x" + F(h, "0");
        }

        public static bool SameShape(FcvShape a, FcvShape b) { return a == FcvShape.Any || b == FcvShape.Any || a == b; }

        public static string Shape(FcvShape s)
        {
            return s == FcvShape.Rect ? "rectangular" : s == FcvShape.Round ? "round" : s == FcvShape.Oval ? "oval" : "any shape";
        }

        public static string Kind(FcvKind k)
        {
            switch (k)
            {
                case FcvKind.Tap: return "Branch / tap";
                case FcvKind.Cap: return "End cap";
                default: return k.ToString();
            }
        }
    }

    /// <summary>Bend and taper geometry from two ends: origin, outward direction, width direction, size. Any one unit throughout.</summary>
    public static class FcvGeom
    {
        private static double Dot(double[] a, double[] b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }
        private static double[] Sub(double[] a, double[] b) { return new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] }; }
        private static double[] Neg(double[] a) { return new[] { -a[0], -a[1], -a[2] }; }
        private static double[] Cross(double[] a, double[] b)
        {
            return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        }

        /// <summary>
        /// Inside radius of a bend, taking it as one arc with no necks (a neck makes the answer larger than it really is).
        /// A mitred square bend comes out near zero. NaN when the ends are in line.
        /// </summary>
        public static double Throat(double[] o1, double[] z1, double[] x1, double w, double h, double[] o2, double[] z2, out double inPlane)
        {
            inPlane = w;
            double[] a = Neg(z1), b = z2, d = Sub(o2, o1);
            double c = Dot(a, b);
            if (Math.Abs(c) > 0.9999) return double.NaN;
            double[] n = Cross(z1, z2);
            double nl = Math.Sqrt(Dot(n, n));
            inPlane = Math.Abs(Dot(x1, n)) / nl > 0.7 ? h : w;
            double t = (Dot(d, a) - c * Dot(d, b)) / (1 - c * c);
            double angle = Math.Acos(Math.Max(-1, Math.Min(1, c)));
            return t / Math.Tan(angle / 2) - inPlane / 2;
        }

        /// <summary>The steepest side of a transition, in degrees off the centreline. NaN when the ends do not face apart.</summary>
        public static double Taper(double[] o1, double[] z1, double[] x1, double w1, double h1, double[] o2, double[] z2, double[] x2, double w2, double h2)
        {
            if (Dot(z1, z2) > -0.99) return double.NaN;
            double[] a = Neg(z1), d = Sub(o2, o1), y1 = Cross(z1, x1);
            double len = Dot(d, a);
            if (len <= 1e-9) return double.NaN;
            if (Math.Abs(Dot(x1, x2)) < 0.7) { double s = w2; w2 = h2; h2 = s; }
            double dx = Dot(d, x1), dy = Dot(d, y1);
            double worst = Math.Max(
                Math.Max(Math.Abs(dx + (w2 - w1) / 2), Math.Abs(dx - (w2 - w1) / 2)),
                Math.Max(Math.Abs(dy + (h2 - h1) / 2), Math.Abs(dy - (h2 - h1) / 2)));
            return Math.Atan2(worst, len) * 180 / Math.PI;
        }
    }
}
