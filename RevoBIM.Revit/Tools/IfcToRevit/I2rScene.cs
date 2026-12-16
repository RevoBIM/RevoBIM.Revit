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

        internal string[] Fields() { return new[] { Id, Category, Family, Type, Name, Class, Level, Guid }; }

        internal static I2rPart From(string[] fields)
        {
            string At(int index) { return index < fields.Length ? fields[index] : ""; }
            return new I2rPart { Id = At(0), Category = At(1), Family = At(2), Type = At(3), Name = At(4), Class = At(5), Level = At(6), Guid = At(7) };
        }
    }

    /// <summary>
    /// What the 3D review shows of an RVT: nothing but Revit can read the shapes in one, so Revit writes them out (I2rReview.cs) and the app's
    /// viewer draws them. Two files: name.r3d, the shapes as the graphics card takes them, read by Viewer\loader.js; and name.txt, the elements in
    /// the same order, written last, so a half-written one is never taken for whole.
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

        private static string Clean(string text) { return (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }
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
            file = new BinaryWriter(File.Create(path + ".new"));
            file.Write(Encoding.ASCII.GetBytes("RVOBIM3D"));
            file.Write(2);
        }

        /// <summary>Where the model lies in shared coordinates, as I2rScene.Shared has it.</summary>
        public void Place(double[] shared) { scene.Shared = shared; }

        /// <summary>A material's colour as Shape takes it. Transparency is 0 to 100, as in Revit.</summary>
        public static int Coat(int red, int green, int blue, int transparency) { return red | green << 8 | blue << 16 | (255 - Math.Max(0, Math.Min(100, transparency)) * 255 / 100) << 24; }

        private static float[] Empty() { return new[] { float.MaxValue, float.MaxValue, float.MaxValue, float.MinValue, float.MinValue, float.MinValue }; }

        public void Begin(I2rPart one)
        {
            if (points.Count / 3 >= Most) Send();
            part = one;
            drawn = false;
            Empty().CopyTo(own, 0);
        }

        /// <summary>A face or a mesh of the element begun: corners x, y, z after each other, triangles as places among them, and its material's Coat.</summary>
        public void Shape(double[] corners, int[] faceCorners, int coat)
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
                normals.Add((sbyte)(x * scale)); normals.Add((sbyte)(z * scale)); normals.Add((sbyte)(-y * scale)); normals.Add(0);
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
            if (!drawn) { scene.Shapeless++; return false; }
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
            scene.WriteList();
            finished = true;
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
