using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace RevoBIM.Tools.MarkupToRvt
{
    /// <summary>
    /// Markup to RVT: the build list (build.json), what the add-in is to build in one plan. Fixed code builds from it; nothing in it is run.
    /// To be compiled into both the add-in and the Markup to RVT app, so it must never reference the Revit API.
    /// Millimetres throughout; X and Y are Revit's internal ones, measured from the point picked when Origin is "pick". Heights are above the
    /// plan's level.
    /// </summary>
    [DataContract]
    public sealed class MrBuildList
    {
        public const int CurrentSchema = 1;

        [DataMember(Name = "schema", Order = 0)] public int Schema;
        [DataMember(Name = "note", Order = 1, EmitDefaultValue = false)] public string Note;
        /// <summary>"pick": the points are measured from a point picked in Revit. "internal": Revit's internal coordinates.</summary>
        [DataMember(Name = "origin", Order = 2)] public string Origin;
        [DataMember(Name = "items", Order = 3)] public List<MrItem> Items;
        [DataMember(Name = "joins", Order = 4)] public List<MrJoin> Joins;

        [OnDeserialized]
        private void Filled(StreamingContext context)
        {
            Items = (Items ?? new List<MrItem>()).Where(one => one != null).ToList();
            Joins = (Joins ?? new List<MrJoin>()).Where(one => one != null).ToList();
        }

        public MrItem Find(string id) { return Items.FirstOrDefault(one => one.Id == id); }

        public static MrBuildList Parse(string text)
        {
            // By way of a string: a file saved by hand may begin with a byte order mark, which the serializer refuses.
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes((text ?? "").TrimStart('\uFEFF'))))
                return (MrBuildList)new DataContractJsonSerializer(typeof(MrBuildList)).ReadObject(stream);
        }

        /// <summary>Why the list cannot be built as it is, one line each. Something missing is said here and never filled in.</summary>
        public List<string> Problems()
        {
            var wrong = new List<string>();
            if (Schema != CurrentSchema) wrong.Add("This build list is version " + Schema + "; this add-in reads version " + CurrentSchema + ".");
            if (Origin != "pick" && Origin != "internal") wrong.Add("\"origin\" must be \"pick\" or \"internal\".");
            if (Items.Count == 0) wrong.Add("The build list has no items.");
            foreach (var twice in Items.GroupBy(one => one.Id ?? "").Where(group => group.Count() > 1)) wrong.Add("Two items are called \"" + twice.Key + "\".");
            foreach (MrItem item in Items)
            {
                string name = string.IsNullOrWhiteSpace(item.Id) ? "An item with no id" : item.Id;
                if (string.IsNullOrWhiteSpace(item.Id)) wrong.Add("An item has no id.");
                if (item.Kind == "duct")
                {
                    if (item.Size == null || (item.Size.Round ? item.Size.Width.HasValue || item.Size.Height.HasValue || !Good(item.Size.Diameter) : !Good(item.Size.Width) || !Good(item.Size.Height))) wrong.Add(name + ": no size (w and h in mm for a rectangular duct, or d alone for a round one).");
                    if (item.Height == null || !Finite(item.Height.Mm)) wrong.Add(name + ": no height.");
                    else if (item.Height.Ref != "bottom" && item.Height.Ref != "centre" && item.Height.Ref != "top") wrong.Add(name + ": the height does not say bottom, centre or top.");
                    if (item.Points == null || item.Points.Length != 2 || item.Points.Any(p => p == null || p.Length != 2 || !p.All(v => Finite(v)))) wrong.Add(name + ": a duct needs two points, each x and y.");
                    else if (MrGeom.Distance(item.Points[0], item.Points[1]) < 100) wrong.Add(name + ": the duct is under 100 mm long.");
                }
                else if (item.Kind == "airTerminal")
                {
                    if (item.At == null || item.At.Length != 2 || !item.At.All(v => Finite(v))) wrong.Add(name + ": no position (\"at\": x and y).");
                }
                else wrong.Add(name + ": \"" + item.Kind + "\" cannot be built yet, only duct and airTerminal.");
            }
            foreach (MrJoin join in Joins)
            {
                string name = "Join " + join.Id;
                MrItem a = Find(join.A), b = Find(join.B);
                if (a == null || b == null || a == b) { wrong.Add(name + ": \"a\" and \"b\" must name two different items in the list."); continue; }
                bool flex = join.Kind == "flex";
                if (!flex && join.Kind != "bend" && join.Kind != "reducer" && join.Kind != "takeoff") wrong.Add(name + ": \"" + join.Kind + "\" is not a kind of join.");
                if (a.Kind != "duct" || b.Kind != (flex ? "airTerminal" : "duct")) wrong.Add(name + ": " + (flex ? "a flex goes from a duct (a) to an air terminal (b)." : "both must be ducts."));
                if (flex && (!Finite(join.CutBack) || join.CutBack < 0)) wrong.Add(name + ": no cut back (\"cutBack\" in mm).");
            }
            return wrong;
        }

        private static bool Good(double? value) { return Finite(value) && value > 0 && value <= 10000; }
        private static bool Finite(double? value) { return value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value) && Math.Abs(value.Value) < 1e8; }

        /// <summary>
        /// The stage 0 test, written to build.json the first time. A main that reduces and turns, and a branch taken off the uncut main to an air
        /// terminal, and a round branch to another. All ducts have their bottom at 2700, so the reducer has a flat bottom.
        /// </summary>
        public const string Sample = @"{
  ""schema"": 1,
  ""note"": ""Stage 0 test. Millimetres, measured from the point you click. Heights are above the plan's level."",
  ""origin"": ""pick"",
  ""items"": [
    { ""id"": ""D-001"", ""kind"": ""duct"", ""size"": { ""w"": 800, ""h"": 400 }, ""height"": { ""mm"": 2700, ""ref"": ""bottom"" }, ""points"": [[0, 0], [6000, 0]] },
    { ""id"": ""D-002"", ""kind"": ""duct"", ""size"": { ""w"": 600, ""h"": 300 }, ""height"": { ""mm"": 2700, ""ref"": ""bottom"" }, ""points"": [[6000, 0], [11000, 0]] },
    { ""id"": ""D-003"", ""kind"": ""duct"", ""size"": { ""w"": 600, ""h"": 300 }, ""height"": { ""mm"": 2700, ""ref"": ""bottom"" }, ""points"": [[11000, 0], [11000, -4000]] },
    { ""id"": ""D-004"", ""kind"": ""duct"", ""size"": { ""w"": 300, ""h"": 200 }, ""height"": { ""mm"": 2700, ""ref"": ""bottom"" }, ""points"": [[2500, 0], [2500, 4000]] },
    { ""id"": ""D-005"", ""kind"": ""duct"", ""size"": { ""d"": 250 }, ""height"": { ""mm"": 2700, ""ref"": ""bottom"" }, ""points"": [[4000, 0], [4000, -4000]] },
    { ""id"": ""T-001"", ""kind"": ""airTerminal"", ""at"": [2500, 4000], ""rotation"": 0 },
    { ""id"": ""T-002"", ""kind"": ""airTerminal"", ""at"": [4000, -4000], ""rotation"": 0 }
  ],
  ""joins"": [
    { ""id"": ""J-001"", ""kind"": ""reducer"", ""a"": ""D-001"", ""b"": ""D-002"" },
    { ""id"": ""J-002"", ""kind"": ""bend"", ""a"": ""D-002"", ""b"": ""D-003"" },
    { ""id"": ""J-003"", ""kind"": ""takeoff"", ""a"": ""D-001"", ""b"": ""D-004"" },
    { ""id"": ""J-004"", ""kind"": ""flex"", ""a"": ""D-004"", ""b"": ""T-001"", ""cutBack"": 500 },
    { ""id"": ""J-005"", ""kind"": ""takeoff"", ""a"": ""D-001"", ""b"": ""D-005"" },
    { ""id"": ""J-006"", ""kind"": ""flex"", ""a"": ""D-005"", ""b"": ""T-002"", ""cutBack"": 500 }
  ]
}
";
    }

    /// <summary>A straight duct or an air terminal.</summary>
    [DataContract]
    public sealed class MrItem
    {
        [DataMember(Name = "id", Order = 0)] public string Id;
        [DataMember(Name = "kind", Order = 1)] public string Kind;
        [DataMember(Name = "size", Order = 2, EmitDefaultValue = false)] public MrSize Size;
        [DataMember(Name = "height", Order = 3, EmitDefaultValue = false)] public MrHeight Height;
        [DataMember(Name = "points", Order = 4, EmitDefaultValue = false)] public double[][] Points;
        [DataMember(Name = "at", Order = 5, EmitDefaultValue = false)] public double[] At;
        /// <summary>Degrees, anticlockwise.</summary>
        [DataMember(Name = "rotation", Order = 6, EmitDefaultValue = false)] public double Rotation;
    }

    /// <summary>A rectangular duct has w and h, a round one d alone. The shape decides which of the two default duct types it is built in.</summary>
    [DataContract]
    public sealed class MrSize
    {
        [DataMember(Name = "w", EmitDefaultValue = false)] public double? Width;
        [DataMember(Name = "h", EmitDefaultValue = false)] public double? Height;
        [DataMember(Name = "d", EmitDefaultValue = false)] public double? Diameter;

        public bool Round { get { return Diameter.HasValue; } }
        public double Across { get { return Round ? Diameter.Value : Width.Value; } }
        public double High { get { return Round ? Diameter.Value : Height.Value; } }
    }

    [DataContract]
    public sealed class MrHeight
    {
        [DataMember(Name = "mm")] public double? Mm;
        /// <summary>bottom, centre or top.</summary>
        [DataMember(Name = "ref")] public string Ref;
    }

    /// <summary>reducer, bend: a and b end to end. takeoff: b comes off the uncut a. flex: duct a, cut back, to air terminal b.</summary>
    [DataContract]
    public sealed class MrJoin
    {
        [DataMember(Name = "id", Order = 0)] public string Id;
        [DataMember(Name = "kind", Order = 1)] public string Kind;
        [DataMember(Name = "a", Order = 2)] public string A;
        [DataMember(Name = "b", Order = 3)] public string B;
        [DataMember(Name = "cutBack", Order = 4, EmitDefaultValue = false)] public double? CutBack;
    }

    /// <summary>The arithmetic of the build list: plan points as x, y in mm.</summary>
    public static class MrGeom
    {
        public static double Distance(double[] a, double[] b) { return Math.Sqrt(Math.Pow(a[0] - b[0], 2) + Math.Pow(a[1] - b[1], 2)); }

        /// <summary>The duct's centreline above the level.</summary>
        public static double Centre(MrItem duct)
        {
            double half = duct.Size.High / 2, at = duct.Height.Mm.Value;
            return duct.Height.Ref == "bottom" ? at + half : duct.Height.Ref == "top" ? at - half : at;
        }

        /// <summary>How far along a run (mm from its first point) the point lies, measured square to it.</summary>
        public static double Along(double[][] run, double[] point)
        {
            double length = Distance(run[0], run[1]);
            return ((point[0] - run[0][0]) * (run[1][0] - run[0][0]) + (point[1] - run[0][1]) * (run[1][1] - run[0][1])) / length;
        }

        /// <summary>The end (0 or 1) of the run nearest the point.</summary>
        public static int EndNear(double[][] run, double[] point) { return Distance(run[0], point) <= Distance(run[1], point) ? 0 : 1; }

        /// <summary>The two ends that meet: which end of a, and which of b.</summary>
        public static int[] Meeting(double[][] a, double[][] b)
        {
            var best = new[] { 0, 0 };
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                    if (Distance(a[i], b[j]) < Distance(a[best[0]], b[best[1]])) best = new[] { i, j };
            return best;
        }

        /// <summary>
        /// The run with its end at the air terminal cut back, so that it stops cutBack short of the terminal's middle. A run that already stops
        /// further away is left as drawn. Null when nothing would be left of it.
        /// </summary>
        public static double[][] CutBack(double[][] run, double[] terminal, double cutBack)
        {
            int end = EndNear(run, terminal);
            double[] stays = run[1 - end], goes = run[end];
            double length = Distance(stays, goes), wanted = Along(new[] { stays, goes }, terminal) - cutBack;
            if (wanted >= length) return run;
            if (wanted < 100) return null;
            var cut = new[] { stays[0] + (goes[0] - stays[0]) * wanted / length, stays[1] + (goes[1] - stays[1]) * wanted / length };
            return end == 1 ? new[] { stays, cut } : new[] { cut, stays };
        }
    }

    /// <summary>What Revit did with a build list (result.json).</summary>
    [DataContract]
    public sealed class MrResult
    {
        [DataMember(Name = "schema", Order = 0)] public int Schema = 1;
        [DataMember(Name = "tool", Order = 1)] public string Tool;
        [DataMember(Name = "revit", Order = 2)] public string Revit;
        [DataMember(Name = "time", Order = 3)] public string Time;
        [DataMember(Name = "view", Order = 4)] public string View;
        [DataMember(Name = "level", Order = 5)] public string Level;
        [DataMember(Name = "originMm", Order = 6)] public double[] OriginMm;
        [DataMember(Name = "ductType", Order = 7)] public string DuctType;
        [DataMember(Name = "roundType", Order = 7)] public string RoundType;
        [DataMember(Name = "system", Order = 8)] public string System;
        [DataMember(Name = "flexType", Order = 9)] public string FlexType;
        [DataMember(Name = "terminal", Order = 10)] public string Terminal;
        [DataMember(Name = "terminalHeight", Order = 11)] public double TerminalHeight;
        [DataMember(Name = "items", Order = 12)] public List<MrOutcome> Items = new List<MrOutcome>();
        [DataMember(Name = "joins", Order = 13)] public List<MrOutcome> Joins = new List<MrOutcome>();

        public IEnumerable<MrOutcome> All { get { return Items.Concat(Joins); } }
    }

    /// <summary>One item or join. State: built, warning (built, but look at it) or refused.</summary>
    [DataContract]
    public sealed class MrOutcome
    {
        [DataMember(Name = "id", Order = 0)] public string Id;
        [DataMember(Name = "kind", Order = 1)] public string Kind;
        [DataMember(Name = "state", Order = 2)] public string State = "refused";
        [DataMember(Name = "elements", Order = 3)] public List<long> Elements = new List<long>();
        [DataMember(Name = "asked", Order = 4)] public string Asked = "";
        /// <summary>Read back from the model once everything was built.</summary>
        [DataMember(Name = "got", Order = 5)] public string Got = "";
        [DataMember(Name = "messages", Order = 6)] public List<string> Messages = new List<string>();

        /// <summary>Built, but with something to look at. One that was refused stays refused.</summary>
        public void Warn(string message)
        {
            if (!Messages.Contains(message)) Messages.Add(message);
            if (State == "built") State = "warning";
        }
    }
}
