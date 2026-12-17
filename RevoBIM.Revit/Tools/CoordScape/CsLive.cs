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
                return live;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (FormatException) { return null; }
            catch (OverflowException) { return null; }
        }

        private static string Clean(string text) { return (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }
    }
}
