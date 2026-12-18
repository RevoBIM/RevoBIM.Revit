using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>One element of a Revit model, as the 3D review lists it.</summary>
    public sealed class I2rPart
    {
        public string Id = "", Category = "", Family = "", Type = "", Name = "", Class = "", Level = "", Guid = "";
        /// <summary>The colour the view gives it over its material (CoordScape: view filters and overrides), "#rrggbb", or "".</summary>
        public string Tint = "";
        /// <summary>What Revit's filters are made on, for the viewer's (CoordScape 1.11: Clash Analysis filters): the MEP system's type, its name and
        /// classification (or a cable tray's service type), the workset, Mark and Comments. "" where the element has none.</summary>
        public string SystemType = "", SystemName = "", SystemClass = "", Workset = "", Mark = "", Comments = "";

        internal string[] Fields() { return new[] { Id, Category, Family, Type, Name, Class, Level, Guid, Tint, SystemType, SystemName, SystemClass, Workset, Mark, Comments }; }

        internal static I2rPart From(string[] fields)
        {
            string At(int index) { return index < fields.Length ? fields[index] : ""; }
            return new I2rPart { Id = At(0), Category = At(1), Family = At(2), Type = At(3), Name = At(4), Class = At(5), Level = At(6), Guid = At(7), Tint = At(8),
                SystemType = At(9), SystemName = At(10), SystemClass = At(11), Workset = At(12), Mark = At(13), Comments = At(14) };
        }
    }

    /// <summary>How a material looks beyond its plain colour: how smooth it is, whether it is a metal, its picture and the size of that.</summary>
    public sealed class I2rFinish
    {
        /// <summary>0 is dull, 1 a mirror.</summary>
        public double Gloss = 0.4;
        public bool Metal;
        /// <summary>The picture file on this computer, or "".</summary>
        public string Picture = "";
        /// <summary>The size the picture has on the model, in metres, and its turn in degrees.</summary>
        public double Wide = 1, High = 1, Turn;
        /// <summary>The picture is multiplied by this: red, green, blue, 0 to 1.</summary>
        public double[] Tint = { 1, 1, 1 };
        /// <summary>How much of the picture shows over the colour, 0 to 1.</summary>
        public double Fade = 1;
        /// <summary>The colour it has when rendered, where that is not the one of a shaded view: red, green, blue, 0 to 1. Or null.</summary>
        public double[] Paint;
        /// <summary>The bump map's picture on this computer, or "": light is height. Its depth in metres (less than nought: dents), its size and turn.</summary>
        public string Bump = "";
        public double BumpDepth, BumpWide = 1, BumpHigh = 1, BumpTurn;
        /// <summary>How much it reflects looked at straight on and from the side, 0 to 1; less than nought when the material does not say.</summary>
        public double Reflect0 = -1, Reflect90 = -1;
        /// <summary>Self illumination: candelas a square metre, 0 for none, and its colour.</summary>
        public double Glow;
        public double[] GlowColour = { 1, 1, 1 };
    }

    /// <summary>
    /// A light fitting's light source, as Revit renders it: where it is (feet, Z up), the way it shines (Revit's "down" for the light) and its
    /// photometric web's 0 degree plane, how it spreads, how strong and its colour.
    /// </summary>
    public sealed class I2rLight
    {
        /// <summary>0 all round, 1 a hemisphere, 2 a spot, 3 a photometric web.</summary>
        public int Kind;
        public double[] At = { 0, 0, 0 }, Down = { 0, 0, -1 }, Across = { 1, 0, 0 };
        /// <summary>Lumens, with the light loss factor.</summary>
        public double Lumens = 1000;
        public double[] Colour = { 1, 0.9, 0.78 };
        /// <summary>A spot's full angles, degrees.</summary>
        public double Hotspot = 60, Spill = 90;
        /// <summary>The IES file on this computer, or "".</summary>
        public string Web = "";
    }

    /// <summary>One sheet of the model, as a PDF beside its scene.</summary>
    public sealed class I2rSheet
    {
        /// <summary>The PDF in the scene's folder, or "" when Revit could not make it; Trouble says why.</summary>
        public string File = "", Number = "", Name = "", Revision = "", Trouble = "";
    }

    /// <summary>
    /// The sheets Revit has made PDFs of. The list is written again after each one, so those made before a stop are there to see.
    /// </summary>
    public sealed class I2rSheets
    {
        private const string Mark = "RevoBIM sheets 1";
        /// <summary>All that were to be made, and whether they are the ones of the model's Publish Settings; links that were not found, which the sheets are without.</summary>
        public int All, LinksMissing;
        public bool Published, Finished;
        public List<I2rSheet> Sheets = new List<I2rSheet>();

        private static string ListOf(string scene) { return Path.Combine(I2rScene.FilesOf(scene), "sheets.txt"); }

        public void Write(string scene)
        {
            string fresh = ListOf(scene) + ".new", list = ListOf(scene);
            Directory.CreateDirectory(Path.GetDirectoryName(list));
            var lines = new List<string> { Mark, string.Join("\t", All.ToString(CultureInfo.InvariantCulture), Published ? "1" : "0", Finished ? "1" : "0", LinksMissing.ToString(CultureInfo.InvariantCulture)) };
            lines.AddRange(Sheets.Select(one => string.Join("\t", new[] { one.File, one.Number, one.Name, one.Revision, one.Trouble }.Select(I2rScene.Clean))));
            File.WriteAllLines(fresh, lines, new UTF8Encoding(false));
            File.Delete(list);
            File.Move(fresh, list);
        }

        /// <summary>Null when none have been made.</summary>
        public static I2rSheets Read(string scene)
        {
            try
            {
                if (!File.Exists(ListOf(scene))) return null;
                string[] lines = File.ReadAllLines(ListOf(scene), Encoding.UTF8);
                string[] head = lines.Length > 1 && lines[0] == Mark ? lines[1].Split('\t') : Array.Empty<string>();
                if (head.Length < 4) return null;
                var sheets = new I2rSheets { All = int.Parse(head[0], CultureInfo.InvariantCulture), Published = head[1] == "1", Finished = head[2] == "1", LinksMissing = int.Parse(head[3], CultureInfo.InvariantCulture) };
                foreach (string[] cells in lines.Skip(2).Select(line => line.Split('\t')).Where(cells => cells.Length >= 5))
                    sheets.Sheets.Add(new I2rSheet { File = Path.GetFileName(cells[0]), Number = cells[1], Name = cells[2], Revision = cells[3], Trouble = cells[4] });
                return sheets;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (FormatException) { return null; }
        }
    }

    /// <summary>
    /// What the 3D review shows of an RVT: nothing but Revit can read the shapes in one, so Revit writes them out (I2rReview.cs) and the app's
    /// viewer draws them. Two files: name.r3d, the shapes as the graphics card takes them, read by Viewer\loader.js; and name.txt, the elements in
    /// the same order, written last, so a half-written one is never taken for whole. Beside them a folder, name.files, with what a model need not
    /// have: materials.txt with its pictures, and sheets.txt with the sheets as PDFs.
    /// Compiled into both the add-in and the app, so it must never reference the Revit API.
    /// </summary>
    public sealed class I2rScene
    {
        internal const string Mark = "RevoBIM review 2";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public string Path = "", Model = "", Revit = "";
        public long Length, Modified;
        /// <summary>Elements of the model with nothing to draw.</summary>
        public int Shapeless;
        /// <summary>The point of the model that the shapes are measured from, in Revit's internal coordinates: feet, Z up.</summary>
        public double[] Origin = { 0, 0, 0 };
        /// <summary>Where the internal origin is in shared coordinates (east, north, elevation, feet), and the way its X points there (east, north).</summary>
        public double[] Shared = { 0, 0, 0, 1, 0 };
        public List<I2rPart> Parts = new List<I2rPart>();

        public static string ListOf(string scene) { return System.IO.Path.ChangeExtension(scene, ".txt"); }

        public static string FilesOf(string scene) { return System.IO.Path.ChangeExtension(scene, ".files"); }
        public static string MaterialsOf(string scene) { return System.IO.Path.Combine(FilesOf(scene), "materials.txt"); }
        /// <summary>The light fittings' light sources: one a line (I2rSceneWriter.Light).</summary>
        public static string LightsOf(string scene) { return System.IO.Path.Combine(FilesOf(scene), "lights.txt"); }

        /// <summary>Null when there is none, or it is not whole.</summary>
        public static I2rScene Read(string path, bool parts = true)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var scene = new I2rScene { Path = path };
                using (var reader = new StreamReader(ListOf(path), Encoding.UTF8))
                {
                    if (reader.ReadLine() != Mark) return null;
                    string[] head = (reader.ReadLine() ?? "").Split('\t');
                    if (head.Length < 14) return null;
                    scene.Model = head[0];
                    scene.Length = long.Parse(head[1], Inv);
                    scene.Modified = long.Parse(head[2], Inv);
                    scene.Revit = head[3];
                    scene.Shapeless = int.Parse(head[4], Inv);
                    int count = int.Parse(head[5], Inv);
                    scene.Origin = head.Skip(6).Take(3).Select(one => double.Parse(one, Inv)).ToArray();
                    scene.Shared = head.Skip(9).Take(5).Select(one => double.Parse(one, Inv)).ToArray();
                    if (!parts) return scene;
                    for (string line = reader.ReadLine(); line != null; line = reader.ReadLine()) scene.Parts.Add(I2rPart.From(line.Split('\t')));
                    return scene.Parts.Count == count ? scene : null;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (FormatException) { return null; }
        }

        internal void WriteList()
        {
            using (var writer = new StreamWriter(ListOf(Path), false, new UTF8Encoding(false)))
            {
                writer.WriteLine(Mark);
                writer.WriteLine(string.Join("\t", new[] { Clean(Model), Length.ToString(Inv), Modified.ToString(Inv), Clean(Revit), Shapeless.ToString(Inv), Parts.Count.ToString(Inv) }
                    .Concat(Origin.Concat(Shared).Select(one => one.ToString("R", Inv)))));
                foreach (I2rPart part in Parts) writer.WriteLine(string.Join("\t", part.Fields().Select(Clean)));
            }
        }

        internal static string Clean(string text) { return (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }
    }

    /// <summary>Writes a scene, element by element, never holding more than one lump of shapes. Points come in as Revit has them: feet, Z up.</summary>
    public sealed class I2rSceneWriter : IDisposable
    {
        private const int Most = 400000; // corners in one lump
        private const double Feet = 0.3048;

        private readonly I2rScene scene;
        private readonly string path;
        private BinaryWriter file;
        private bool finished;
        private double[] away;

        private readonly List<float> points = new List<float>(), boxes = new List<float>();
        private readonly List<sbyte> normals = new List<sbyte>();
        private readonly List<int> owners = new List<int>(), triangles = new List<int>(), coats = new List<int>();
        private readonly float[] lump = Empty(), own = Empty();
        private I2rPart part;
        private int faces;
        private bool drawn;

        // Finishes by what they come to, numbered from 1. The number goes with each corner, in the spare byte of its normal.
        private const int MostFinishes = 254;
        private readonly Dictionary<string, int> finishes = new Dictionary<string, int>();
        private readonly Dictionary<string, string> pictures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> looks = new List<string>();
        /// <summary>Puts a picture in the scene's folder under a name (without its ending) and returns the whole name, or "" when it cannot be read.</summary>
        public Func<string, string, string> Copy = (from, to) => "";

        // One shape's corners, and the copies made of each where faces meet at an edge.
        private readonly List<int> next = new List<int>(), from = new List<int>();
        private readonly List<double> sums = new List<double>(), firsts = new List<double>();

        public int Count { get { return scene.Parts.Count; } }
        public int Faces { get { return faces; } }

        public I2rSceneWriter(string path)
        {
            this.path = path;
            scene = new I2rScene { Path = path };
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.Delete(I2rScene.ListOf(path));
            // What was read of the model before is of no use any more, its sheets included.
            for (int attempt = 0; Directory.Exists(I2rScene.FilesOf(path)); attempt++)
            {
                try { Directory.Delete(I2rScene.FilesOf(path), true); }
                catch (IOException) { if (attempt >= 20) throw; System.Threading.Thread.Sleep(100); } // the viewer is showing one of them
            }
            file = new BinaryWriter(File.Create(path + ".new"));
            file.Write(Encoding.ASCII.GetBytes("RVOBIM3D"));
            file.Write(2);
        }

        /// <summary>Where the model lies in shared coordinates, as I2rScene.Shared has it.</summary>
        public void Place(double[] shared) { scene.Shared = shared; }

        /// <summary>
        /// The point the shapes are measured from, feet, Z up. Unless set before the first shape, the first corner of that. CoordScape sets one
        /// for all the parts of a live model, so they lie together.
        /// </summary>
        public double[] Origin { get { return away; } set { away = value; } }

        /// <summary>A material's colour as Shape takes it. Transparency is 0 to 100, as in Revit.</summary>
        public static int Coat(int red, int green, int blue, int transparency) { return red | green << 8 | blue << 16 | (255 - Math.Max(0, Math.Min(100, transparency)) * 255 / 100) << 24; }

        /// <summary>The number of a finish, as Shape takes it. 0, for none of its own, when there are too many.</summary>
        public int Finish(I2rFinish one)
        {
            string Number(double value) { return Math.Round(value, 4).ToString("R", CultureInfo.InvariantCulture); }
            string picture = "";
            if (one.Picture.Length > 0 && !pictures.TryGetValue(one.Picture, out picture))
            {
                Directory.CreateDirectory(I2rScene.FilesOf(path));
                pictures[one.Picture] = picture = Copy(one.Picture, Path.Combine(I2rScene.FilesOf(path), "picture" + (pictures.Count + 1)));
            }
            double[] paint = one.Paint ?? new double[] { -1, -1, -1 };
            string bump = "";
            if (one.Bump.Length > 0 && !pictures.TryGetValue(one.Bump, out bump))
            {
                Directory.CreateDirectory(I2rScene.FilesOf(path));
                pictures[one.Bump] = bump = Copy(one.Bump, Path.Combine(I2rScene.FilesOf(path), "picture" + (pictures.Count + 1)));
            }
            // The first thirteen cells as before (older viewers read only those), then the bump map, reflectance and self illumination.
            string look = string.Join("\t", new[] { one.Gloss, one.Metal ? 1 : 0, one.Wide, one.High, one.Turn, one.Fade }.Concat(one.Tint).Concat(paint).Select(Number)) + "\t" + picture +
                          "\t" + bump + "\t" + string.Join("\t", new[] { bump.Length > 0 ? one.BumpDepth : 0, one.BumpWide, one.BumpHigh, one.BumpTurn, one.Reflect0, one.Reflect90, one.Glow }.Concat(one.GlowColour ?? new double[] { 1, 1, 1 }).Select(Number));
            if (finishes.TryGetValue(look, out int number)) return number;
            if (looks.Count >= MostFinishes) return 0;
            looks.Add(look);
            return finishes[look] = looks.Count;
        }

        private readonly List<KeyValuePair<int, I2rLight>> lights = new List<KeyValuePair<int, I2rLight>>();
        private readonly List<I2rLight> waiting = new List<I2rLight>();
        private readonly Dictionary<string, string> webs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A light source of the element begun, in feet. It goes with the element if that is drawn.</summary>
        public void Light(I2rLight one) { if (one != null) waiting.Add(one); }

        /// <summary>Whether the element begun has a light source yet.</summary>
        public bool HasLight { get { return waiting.Count > 0; } }

        /// <summary>
        /// For a light fitting whose light source Revit did not report: one just under the middle of what was drawn of it, shining down. The
        /// writer's own box is in the page's metres, so this is worked back into feet.
        /// </summary>
        public void LightUnder(I2rLight one)
        {
            if (one == null || !drawn || away == null) return;
            double x = (own[0] + own[3]) / 2 / Feet + away[0], y = away[1] - (own[2] + own[5]) / 2 / Feet, z = own[1] / Feet + away[2] - 0.05;
            one.At = new[] { x, y, z };
            waiting.Add(one);
        }

        private static float[] Empty() { return new[] { float.MaxValue, float.MaxValue, float.MaxValue, float.MinValue, float.MinValue, float.MinValue }; }

        public void Begin(I2rPart one)
        {
            if (points.Count / 3 >= Most) Send();
            part = one;
            drawn = false;
            Empty().CopyTo(own, 0);
        }

        /// <summary>A face or a mesh of the element begun: corners x, y, z after each other, triangles as places among them, its material's Coat and the number of its Finish.</summary>
        public void Shape(double[] corners, int[] faceCorners, int coat, int finish = 0)
        {
            int count = corners.Length / 3;
            var head = new int[count];
            for (int index = 0; index < count; index++) head[index] = -1;
            next.Clear(); from.Clear(); sums.Clear(); firsts.Clear();
            int start = points.Count / 3, kept = 0;
            for (int at = 0; at + 2 < faceCorners.Length; at += 3)
            {
                int a = faceCorners[at] * 3, b = faceCorners[at + 1] * 3, c = faceCorners[at + 2] * 3;
                double ux = corners[b] - corners[a], uy = corners[b + 1] - corners[a + 1], uz = corners[b + 2] - corners[a + 2];
                double vx = corners[c] - corners[a], vy = corners[c + 1] - corners[a + 1], vz = corners[c + 2] - corners[a + 2];
                double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx, size = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (!(size > 1e-14)) continue; // nothing to see of it, or not a number
                for (int corner = 0; corner < 3; corner++) triangles.Add(start + Corner(head, faceCorners[at + corner], nx, ny, nz, size));
                kept++;
            }
            if (kept == 0) return;
            for (int index = 0; index < from.Count; index++)
            {
                int at = from[index] * 3;
                if (away == null) away = new[] { corners[at], corners[at + 1], corners[at + 2] }; // far from nought the small digits are lost on the graphics card
                // Revit's up is Z, the viewer's Y.
                Point((float)((corners[at] - away[0]) * Feet), (float)((corners[at + 2] - away[2]) * Feet), (float)((away[1] - corners[at + 1]) * Feet));
                double x = sums[index * 3], y = sums[index * 3 + 1], z = sums[index * 3 + 2], scale = 127 / Math.Max(1e-30, Math.Sqrt(x * x + y * y + z * z));
                normals.Add((sbyte)(x * scale)); normals.Add((sbyte)(z * scale)); normals.Add((sbyte)(-y * scale)); normals.Add((sbyte)(finish > 127 ? 127 - finish : finish));
                owners.Add(scene.Parts.Count);
                coats.Add(coat);
            }
            drawn = true;
            faces += kept;
        }

        /// <summary>The corner's copy that this triangle can share: round shapes are shaded smoothly, edges over 30 degrees stay sharp.</summary>
        private int Corner(int[] head, int corner, double nx, double ny, double nz, double size)
        {
            int found = head[corner];
            while (found >= 0 && firsts[found * 3] * nx + firsts[found * 3 + 1] * ny + firsts[found * 3 + 2] * nz < 0.866 * size) found = next[found];
            if (found < 0)
            {
                found = from.Count;
                from.Add(corner);
                next.Add(head[corner]);
                head[corner] = found;
                firsts.Add(nx / size); firsts.Add(ny / size); firsts.Add(nz / size);
                sums.Add(0); sums.Add(0); sums.Add(0);
            }
            sums[found * 3] += nx; sums[found * 3 + 1] += ny; sums[found * 3 + 2] += nz;
            return found;
        }

        private void Point(float x, float y, float z)
        {
            points.Add(x); points.Add(y); points.Add(z);
            own[0] = Math.Min(own[0], x); own[1] = Math.Min(own[1], y); own[2] = Math.Min(own[2], z);
            own[3] = Math.Max(own[3], x); own[4] = Math.Max(own[4], y); own[5] = Math.Max(own[5], z);
        }

        /// <summary>The element is complete. False: it had nothing to draw, and is only counted.</summary>
        public bool End()
        {
            if (!drawn) { scene.Shapeless++; waiting.Clear(); return false; }
            foreach (I2rLight one in waiting) lights.Add(new KeyValuePair<int, I2rLight>(scene.Parts.Count, one));
            waiting.Clear();
            scene.Parts.Add(part);
            drawn = false;
            boxes.AddRange(own);
            for (int axis = 0; axis < 3; axis++) { lump[axis] = Math.Min(lump[axis], own[axis]); lump[axis + 3] = Math.Max(lump[axis + 3], own[axis + 3]); }
            return true;
        }

        private void Send()
        {
            if (triangles.Count > 0)
            {
                file.Write(points.Count / 3);
                file.Write(triangles.Count);
                Put(lump, 4); Put(points.ToArray(), 4); Put(normals.ToArray(), 1); Put(owners.ToArray(), 4); Put(coats.ToArray(), 4); Put(triangles.ToArray(), 4);
            }
            points.Clear(); normals.Clear(); owners.Clear(); coats.Clear(); triangles.Clear();
            Empty().CopyTo(lump, 0);
        }

        private void Put(Array values, int size)
        {
            var bytes = new byte[values.Length * size];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            file.Write(bytes);
        }

        /// <summary>All elements are in. The model's file is noted as it is now, so a later save of it is seen.</summary>
        public void Finish(string model, string revit)
        {
            Send();
            file.Write(0);
            file.Write(scene.Parts.Count);
            file.Write(faces);
            Put(boxes.ToArray(), 4);
            file.Dispose();
            file = null;
            File.Delete(path);
            File.Move(path + ".new", path);
            var info = new FileInfo(model);
            scene.Model = model;
            scene.Revit = revit;
            if (away != null) scene.Origin = away;
            scene.Length = info.Length;
            scene.Modified = info.LastWriteTimeUtc.Ticks;
            if (looks.Count > 0)
            {
                Directory.CreateDirectory(I2rScene.FilesOf(path));
                File.WriteAllLines(I2rScene.MaterialsOf(path), looks, new UTF8Encoding(false));
            }
            if (lights.Count > 0 && away != null) WriteLights();
            scene.WriteList();
            finished = true;
        }

        /// <summary>
        /// One a line: the element's number in the scene; where the light is, the way down for it and its 0 degree plane, in the page's metres
        /// (Y up); its kind, lumens, colour, spot angles and IES file, copied beside the scene.
        /// </summary>
        private void WriteLights()
        {
            string Number(double value) { return Math.Round(value, 5).ToString("R", CultureInfo.InvariantCulture); }
            double[] Spot(double[] p) { return new[] { (p[0] - away[0]) * Feet, (p[2] - away[2]) * Feet, (away[1] - p[1]) * Feet }; }
            double[] Way(double[] v) { return new[] { v[0], v[2], -v[1] }; }
            Directory.CreateDirectory(I2rScene.FilesOf(path));
            var lines = new List<string>();
            foreach (KeyValuePair<int, I2rLight> pair in lights)
            {
                I2rLight one = pair.Value;
                string web = "";
                if (one.Web.Length > 0 && !webs.TryGetValue(one.Web, out web))
                {
                    web = "web" + (webs.Count + 1) + ".ies";
                    try { File.Copy(one.Web, Path.Combine(I2rScene.FilesOf(path), web), true); }
                    catch (Exception) { web = ""; }
                    webs[one.Web] = web;
                }
                // A web that could not be had shines as a hemisphere does.
                double kind = web.Length > 0 ? 3 : one.Kind == 3 ? 1 : one.Kind;
                lines.Add(pair.Key.ToString(CultureInfo.InvariantCulture) + "\t" + string.Join("\t", Spot(one.At).Concat(Way(one.Down)).Concat(Way(one.Across))
                    .Concat(new[] { kind, one.Lumens }).Concat(one.Colour).Concat(new[] { one.Hotspot, one.Spill }).Select(Number)) + "\t" + web);
            }
            File.WriteAllLines(I2rScene.LightsOf(path), lines, new UTF8Encoding(false));
        }

        public void Dispose()
        {
            if (file != null) file.Dispose();
            file = null;
            if (finished) return;
            try { File.Delete(path + ".new"); }
            catch (Exception) { }
        }
    }
}
