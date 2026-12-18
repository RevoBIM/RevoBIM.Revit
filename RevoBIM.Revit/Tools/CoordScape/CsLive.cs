using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RevoBIM.Tools.CoordScape
{
    /// <summary>One part of the live model: a scene file (I2rScene.cs) with the elements of one category of one model, or a share of them.</summary>
    public sealed class CsPart
    {
        /// <summary>Which part it is: stays the same from one update to the next.</summary>
        public string Key = "";
        /// <summary>The scene file, beside the live file. A part written again gets a new name, so the viewer never reads one half written.</summary>
        public string File = "";
        public int Count;
    }

    /// <summary>
    /// What is in the view beside the elements' shapes (CoordScape 1.12): the linework of a DWG ("lines") or the points of a point cloud
    /// ("cloud"), each in a file of its own beside the live file (CsExtraWriter).
    /// </summary>
    public sealed class CsExtra
    {
        public string Kind = "", Key = "", File = "", Name = "";
        /// <summary>Line ends (two a line) or points.</summary>
        public int Count;
    }

    /// <summary>
    /// Writes a DWG's linework or a point cloud's points for the viewer (Viewer\extras.js reads it): 8 letters, the version, how many, the point
    /// they are measured from (three doubles: feet, Revit's internal coordinates), then each one as x, y, z (floats, feet from that point) and
    /// red, green, blue and a spare byte. Lines are two ends after each other. Written to a new file, then moved in place.
    /// </summary>
    public sealed class CsExtraWriter : IDisposable
    {
        public const string Mark = "RVOBIMX1";
        private readonly string path;
        private BinaryWriter file;
        private double[] origin;
        private bool finished;
        public int Count { get; private set; }

        public CsExtraWriter(string path)
        {
            this.path = path;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            file = new BinaryWriter(new BufferedStream(System.IO.File.Create(path + ".new"), 1 << 20));
            file.Write(Encoding.ASCII.GetBytes(Mark));
            file.Write(1);
            file.Write(0);
            for (int n = 0; n < 3; n++) file.Write(0.0);
        }

        public static string NameOf(string session, string key, int update, bool cloud)
        {
            return "coordscape_" + session + "_x" + key + "_u" + update.ToString(CultureInfo.InvariantCulture) + (cloud ? ".rpc" : ".rln");
        }

        public void Add(double x, double y, double z, byte red, byte green, byte blue)
        {
            if (origin == null) origin = new[] { x, y, z };
            file.Write((float)(x - origin[0])); file.Write((float)(y - origin[1])); file.Write((float)(z - origin[2]));
            file.Write(red); file.Write(green); file.Write(blue); file.Write((byte)255);
            Count++;
        }

        public void Finish()
        {
            file.Flush();
            file.Seek(12, SeekOrigin.Begin);
            file.Write(Count);
            foreach (double value in origin ?? new double[3]) file.Write(value);
            file.Dispose();
            file = null;
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            System.IO.File.Move(path + ".new", path);
            finished = true;
        }

        public void Dispose()
        {
            if (file != null) file.Dispose();
            file = null;
            if (finished) return;
            try { System.IO.File.Delete(path + ".new"); }
            catch (Exception) { }
        }
    }

    /// <summary>
    /// CoordScape's live file: what the RevoBIM Revit Viewer is to show of the active 3D view in Revit. Revit writes it after each update
    /// (Tools\CoordScape\CsSession.cs), the viewer watches it (RevoBIM.RevitViewer\ViewerMain.cs) and loads only the parts whose file changed.
    /// Compiled into both the add-in and the viewer, so it must never reference the Revit API.
    /// </summary>
    public sealed class CsLive
    {
        private const string Mark = "RevoBIM live 2";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>The model's and the view's names, for showing.</summary>
        public string Model = "", View = "", Revit = "";
        /// <summary>Counts up with every update.</summary>
        public int Update;
        public DateTime Time = DateTime.Now;
        /// <summary>
        /// Revit's camera, feet in Revit's internal coordinates, Z up: eye, forward, up, then 1 for a perspective view, then the half height
        /// of what is seen of an orthographic view (0 when not known). Null: the camera is not to be followed.
        /// </summary>
        public double[] Camera;
        /// <summary>
        /// The view's section box, feet in Revit's internal coordinates: its transform's origin, X, Y and Z, then its Min and Max along those.
        /// Null when the view has none.
        /// </summary>
        public double[] Box;
        /// <summary>Auto Sync: Revit sends every change by itself, as soon as it is idle.</summary>
        public bool Auto;
        public List<CsPart> Parts = new List<CsPart>();
        /// <summary>DWG linework and point clouds in the view. Each is a line beginning with "+", which an older viewer passes over.</summary>
        public List<CsExtra> Extras = new List<CsExtra>();
        /// <summary>What the last update came to, in a line.</summary>
        public string Said = "";

        /// <summary>The folder the viewer reads Revit's scenes from: the RVT reviews' one, so the page can read them.</summary>
        public static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "RvtReviews"); } }

        /// <summary>The live file of a Revit session's model.</summary>
        public static string FileOf(string session) { return Path.Combine(Folder, "coordscape_" + session + ".live"); }

        /// <summary>The file the viewer writes to ask Revit for an update.</summary>
        public static string AskOf(string live) { return live + ".ask"; }

        /// <summary>The file the viewer writes to turn Auto Sync on ("1") or off ("0").</summary>
        public static string AutoOf(string live) { return live + ".auto"; }

        /// <summary>The file the viewer writes to move the section box's faces: how far each of Min X, Y, Z and Max X, Y, Z goes, feet along the box's own axes.</summary>
        public static string BoxOf(string live) { return live + ".box"; }

        /// <summary>The file the viewer writes to have the point clouds read again with more or fewer points: how many, in millions.</summary>
        public static string CloudOf(string live) { return live + ".cloud"; }

        /// <summary>The name of a part's scene file for an update.</summary>
        public static string SceneName(string session, int part, int update) { return "coordscape_" + session + "_p" + part.ToString(Inv) + "_u" + update.ToString(Inv) + ".r3d"; }

        public int Elements { get { return Parts.Sum(part => part.Count); } }

        /// <summary>Written whole or not at all.</summary>
        public void Write(string path)
        {
            var lines = new List<string>
            {
                Mark,
                string.Join("\t", Clean(Model), Clean(View), Clean(Revit), Update.ToString(Inv), Time.ToString("o", Inv), Clean(Said), Auto ? "1" : "0"),
                Camera == null ? "" : string.Join("\t", Camera.Select(value => value.ToString("R", Inv))),
                Box == null ? "" : string.Join("\t", Box.Select(value => value.ToString("R", Inv))),
            };
            lines.AddRange(Parts.Select(part => string.Join("\t", Clean(part.Key), Clean(part.File), part.Count.ToString(Inv))));
            lines.AddRange(Extras.Select(one => "+" + string.Join("|", Bar(one.Kind), Bar(one.Key), Bar(one.File), one.Count.ToString(Inv), Clean(one.Name))));
            string fresh = path + ".new";
            System.IO.File.WriteAllLines(fresh, lines, new UTF8Encoding(false));
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (System.IO.File.Exists(path)) System.IO.File.Replace(fresh, path, null);
                    else System.IO.File.Move(fresh, path);
                    return;
                }
                catch (IOException) when (attempt < 20) { System.Threading.Thread.Sleep(50); } // the viewer is reading it
                catch (UnauthorizedAccessException) when (attempt < 20) { System.Threading.Thread.Sleep(50); }
            }
        }

        /// <summary>Null when there is none, or it is not one.</summary>
        public static CsLive Read(string path)
        {
            try
            {
                string[] lines;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    lines = reader.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                if (lines.Length < 4 || lines[0] != Mark) return null;
                string[] head = lines[1].Split('\t');
                if (head.Length < 7) return null;
                var live = new CsLive { Model = head[0], View = head[1], Revit = head[2], Update = int.Parse(head[3], Inv), Time = DateTime.Parse(head[4], Inv, DateTimeStyles.RoundtripKind), Said = head[5], Auto = head[6] == "1" };
                if (lines[2].Length > 0)
                {
                    double[] camera = lines[2].Split('\t').Select(one => double.Parse(one, Inv)).ToArray();
                    if (camera.Length >= 11) live.Camera = camera;
                }
                if (lines[3].Length > 0)
                {
                    double[] box = lines[3].Split('\t').Select(one => double.Parse(one, Inv)).ToArray();
                    if (box.Length >= 18) live.Box = box;
                }
                foreach (string[] cells in lines.Skip(4).Where(line => line.Length > 0).Select(line => line.Split('\t')).Where(cells => cells.Length >= 3))
                    live.Parts.Add(new CsPart { Key = cells[0], File = Path.GetFileName(cells[1]), Count = int.Parse(cells[2], Inv) });
                foreach (string[] cells in lines.Skip(4).Where(line => line.StartsWith("+", StringComparison.Ordinal)).Select(line => line.Substring(1).Split(new[] { '|' }, 5)).Where(cells => cells.Length >= 5))
                    live.Extras.Add(new CsExtra { Kind = cells[0], Key = cells[1], File = Path.GetFileName(cells[2]), Count = int.Parse(cells[3], Inv), Name = cells[4] });
                return live;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (FormatException) { return null; }
            catch (OverflowException) { return null; }
        }

        private static string Clean(string text) { return (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }
        private static string Bar(string text) { return Clean(text).Replace('|', ' '); }

        /// <summary>The file the viewer writes to ask Revit to change the model (CsAsk).</summary>
        public static string DoOf(string live) { return live + ".do"; }

        /// <summary>The file Revit writes with what came of the viewer's last ask (CsAnswer).</summary>
        public static string DoneOf(string live) { return live + ".done"; }

        /// <summary>Written to a new file, then moved in place: the other side never reads one half written.</summary>
        internal static void WriteWhole(string path, IEnumerable<string> lines)
        {
            string fresh = path + ".new";
            System.IO.File.WriteAllLines(fresh, lines, new UTF8Encoding(false));
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (System.IO.File.Exists(path)) System.IO.File.Replace(fresh, path, null);
                    else System.IO.File.Move(fresh, path);
                    return;
                }
                catch (IOException) when (attempt < 20) { System.Threading.Thread.Sleep(50); }
                catch (UnauthorizedAccessException) when (attempt < 20) { System.Threading.Thread.Sleep(50); }
            }
        }

        internal static string[] ReadLines(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        }
    }

    /// <summary>
    /// A change to the model asked for in the viewer: what is to be done, to which host elements, and with what. Distances and points are feet in
    /// Revit's internal coordinates (the viewer turns its metres into them), angles radians.
    /// Verbs: "can" (which changes each element allows: the answer's Can), "move" and "copy" (Numbers: X, Y, Z), "rotate" (Numbers: the axis,
    /// 0 X, 1 Y, 2 Z, then the angle about the middle of the elements), "split" (one element; Numbers: the point, then the gap),
    /// "issue" (a coordination issue family at a point; Numbers: the point, then 1 when the family may be loaded; Text: the family's file),
    /// "families" (the types that can be placed: the answer's Lines), "previews" (Ids: types; their pictures' files), "place" (Ids: the type,
    /// then what it goes on; Numbers: the point, a point the normal away, the turn; Text: free, face or break). "rotate" may have a third
    /// number, 1: each element about its own middle.
    /// </summary>
    public sealed class CsAsk
    {
        private const string Mark = "RevoBIM ask 1";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public string Verb = "";
        /// <summary>Counts up in the viewer: the answer has the same.</summary>
        public int Number;
        public List<long> Ids = new List<long>();
        public double[] Numbers = new double[0];
        /// <summary>What the elements are, for the coordination issue's comment.</summary>
        public string Text = "", About = "";

        public void Write(string path)
        {
            CsLive.WriteWhole(path, new[]
            {
                Mark, Verb + "\t" + Number.ToString(Inv), string.Join("\t", Ids.Select(id => id.ToString(Inv))),
                string.Join("\t", Numbers.Select(value => value.ToString("R", Inv))), Clean(Text), Clean(About),
            });
        }

        public static CsAsk Read(string path)
        {
            try
            {
                string[] lines = CsLive.ReadLines(path);
                if (lines.Length < 6 || lines[0] != Mark) return null;
                string[] head = lines[1].Split('\t');
                return new CsAsk
                {
                    Verb = head[0], Number = head.Length > 1 ? int.Parse(head[1], Inv) : 0,
                    Ids = lines[2].Split('\t').Where(one => one.Length > 0).Select(one => long.Parse(one, Inv)).ToList(),
                    Numbers = lines[3].Split('\t').Where(one => one.Length > 0).Select(one => double.Parse(one, Inv)).ToArray(),
                    Text = lines[4], About = lines[5],
                };
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (FormatException) { return null; }
            catch (OverflowException) { return null; }
        }

        private static string Clean(string text) { return (text ?? "").Replace('\r', ' ').Replace('\n', ' '); }
    }

    /// <summary>What came of an ask: done or not, why, and for "can" what the elements allow ("move,copy,rotate:xyz,split").</summary>
    public sealed class CsAnswer
    {
        private const string Mark = "RevoBIM answer 1";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public string Verb = "";
        public int Number;
        public bool Ok;
        /// <summary>For "can": what may be done. For "issue": "nofamily" when the family is not in the project.</summary>
        public string Can = "";
        public string Text = "";
        /// <summary>For "can" with one element: its parameters as Revit's Properties palette has them, one a line: group, name, value, 1 for a type's.</summary>
        public List<string> Lines = new List<string>();

        public void Write(string path)
        {
            CsLive.WriteWhole(path, new[] { Mark, Verb + "\t" + Number.ToString(Inv) + "\t" + (Ok ? "1" : "0"), Can.Replace('\n', ' '), Text.Replace('\r', ' ').Replace('\n', ' ') }
                .Concat(Lines.Select(line => line.Replace('\r', ' ').Replace('\n', ' '))).ToArray());
        }

        public static CsAnswer Read(string path)
        {
            try
            {
                string[] lines = CsLive.ReadLines(path);
                if (lines.Length < 4 || lines[0] != Mark) return null;
                string[] head = lines[1].Split('\t');
                if (head.Length < 3) return null;
                return new CsAnswer { Verb = head[0], Number = int.Parse(head[1], Inv), Ok = head[2] == "1", Can = lines[2], Text = lines[3], Lines = lines.Skip(4).Where(line => line.Contains("\t")).ToList() };
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (FormatException) { return null; }
            catch (OverflowException) { return null; }
        }
    }
}
