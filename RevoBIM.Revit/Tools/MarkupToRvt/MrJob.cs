using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;

namespace RevoBIM.Tools.MarkupToRvt
{
    // Markup to RVT: what Revit and the app share, as files in one folder for each project (a job). Compiled into both, so it must never
    // reference the Revit API. Millimetres throughout, X and Y Revit's internal ones; heights are from the internal origin.
    //
    //   Jobs\<project>\job.json            the project and the plans sent (Revit writes it)
    //   Jobs\<project>\catalogue.json      its systems, types and families (Revit writes it)
    //   Jobs\<project>\pictures\<id>.png   family types' pictures, as they are asked for
    //   Jobs\<project>\views\<key>\plan.json and <name>.mrl   a plan and its linework
    //   Jobs\<project>\link.json           there while the project is open in Revit and listening
    //   Jobs\<project>\asks\<id>.json      what the app asks Revit; answers\<id>.json what came of it
    //   Jobs\<project>\favourites.json     the app's own

    /// <summary>JSON files, written whole or not at all.</summary>
    public static class MrFile
    {
        public static T Read<T>(string path) where T : class
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    byte[] bytes;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var copy = new MemoryStream()) { stream.CopyTo(copy); bytes = copy.ToArray(); }
                    using (var stream = new MemoryStream(bytes)) return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
                }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
                catch (IOException) when (attempt < 10) { Thread.Sleep(30); }
                catch (SerializationException) { return null; }
            }
        }

        public static void Write<T>(string path, T value)
        {
            Whole(path, fresh => { using (FileStream stream = File.Create(fresh)) new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value); });
        }

        /// <summary>Has the file written under another name, then moves it in place, so nobody reads half of it.</summary>
        public static void Whole(string path, Action<string> write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string fresh = path + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".new";
            try
            {
                write(fresh);
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path)) File.Replace(fresh, path, null);
                        else File.Move(fresh, path);
                        return;
                    }
                    catch (IOException) when (attempt < 20) { Thread.Sleep(50); } // being read
                    catch (UnauthorizedAccessException) when (attempt < 20) { Thread.Sleep(50); }
                }
            }
            finally { Delete(fresh); }
        }

        public static void Delete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A project's plans in the app.</summary>
    [DataContract]
    public sealed class MrJob
    {
        public const int CurrentSchema = 1;
        [DataMember(Name = "schema")] public int Schema = CurrentSchema;
        [DataMember(Name = "project")] public string Project = "";
        /// <summary>Where the model is, for showing.</summary>
        [DataMember(Name = "model")] public string Model = "";
        [DataMember(Name = "revit")] public string Revit = "";
        [DataMember(Name = "sent")] public string Sent = "";
        [DataMember(Name = "plans")] public List<string> Plans = new List<string>();

        [OnDeserialized] private void Filled(StreamingContext context) { Plans = Plans ?? new List<string>(); }

        private static string root;
        /// <summary>Set by the app's own checks, which must not touch the user's jobs.</summary>
        public static string Root
        {
            get { return root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "MarkupToRvt", "Jobs"); }
            set { root = value; }
        }

        public static string FileOf(string folder) { return Path.Combine(folder, "job.json"); }
        public static string CatalogueOf(string folder) { return Path.Combine(folder, "catalogue.json"); }
        public static string PictureOf(string folder, long id) { return Path.Combine(folder, "pictures", id.ToString(CultureInfo.InvariantCulture) + ".png"); }
        public static string LinkOf(string folder) { return Path.Combine(folder, "link.json"); }
        public static string AsksOf(string folder) { return Path.Combine(folder, "asks"); }
        public static string AnswersOf(string folder) { return Path.Combine(folder, "answers"); }
        public static string ViewOf(string folder, string key) { return Path.Combine(folder, "views", key); }
        public static string PlanOf(string folder, string key) { return Path.Combine(ViewOf(folder, key), "plan.json"); }

        /// <summary>A project's folder: its name to read, and a number from where it is, so two models of one name stay apart.</summary>
        public static string FolderFor(string project, string where) { return Path.Combine(Root, Safe(project, 60) + "_" + Hash(where)); }

        /// <summary>A plan's folder name, always the same for the same view.</summary>
        public static string KeyFor(string viewId) { return Hash(viewId); }

        public static string Safe(string text, int longest)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            string safe = new string((text ?? "").Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().Trim('.');
            if (safe.Length > longest) safe = safe.Substring(0, longest).Trim().Trim('.');
            return safe.Length == 0 ? "project" : safe;
        }

        public static string Hash(string text)
        {
            ulong hash = 14695981039346656037;
            foreach (char c in (text ?? "").ToLowerInvariant()) { hash ^= c; hash *= 1099511628211; }
            return hash.ToString("x16", CultureInfo.InvariantCulture).Substring(4);
        }

        public static string Now() { return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); }
    }

    /// <summary>A point with a name: a room, for reading the plan.</summary>
    [DataContract]
    public sealed class MrSpot
    {
        [DataMember(Name = "name")] public string Name = "";
        [DataMember(Name = "number", EmitDefaultValue = false)] public string Number;
        [DataMember(Name = "from", EmitDefaultValue = false)] public string From;
        [DataMember(Name = "at")] public double[] At;
    }

    /// <summary>A grid as the plan shows it: its line, an arc as many short ones.</summary>
    [DataContract]
    public sealed class MrGrid
    {
        [DataMember(Name = "name")] public string Name = "";
        /// <summary>The link it is in; nothing for the model's own.</summary>
        [DataMember(Name = "from", EmitDefaultValue = false)] public string From;
        [DataMember(Name = "points")] public double[][] Points;
    }

    /// <summary>An element of the model itself that the plan shows: a duct, a fitting, a terminal. In millimetres.</summary>
    [DataContract]
    public sealed class MrElement
    {
        [DataMember(Name = "id")] public long Id;
        [DataMember(Name = "category")] public string Category = "";
        /// <summary>Family and type.</summary>
        [DataMember(Name = "name")] public string Name = "";
        [DataMember(Name = "size", EmitDefaultValue = false)] public string Size;
        [DataMember(Name = "system", EmitDefaultValue = false)] public string System;
        /// <summary>The type mark, or the mark when there is none.</summary>
        [DataMember(Name = "mark", EmitDefaultValue = false)] public string Mark;
        /// <summary>Its underside and top, from the plan's level.</summary>
        [DataMember(Name = "low")] public double Low;
        [DataMember(Name = "high")] public double High;
        /// <summary>Left, low, right, high on the plan, square to the model.</summary>
        [DataMember(Name = "box")] public double[] Box;
        /// <summary>A straight run's middle line: x1 y1 x2 y2.</summary>
        [DataMember(Name = "line", EmitDefaultValue = false)] public double[] Line;
    }

    [DataContract]
    public sealed class MrElements { [DataMember(Name = "elements")] public List<MrElement> Elements = new List<MrElement>(); }

    /// <summary>One plan as it was in Revit when it was sent.</summary>
    [DataContract]
    public sealed class MrPlan
    {
        [DataMember(Name = "schema")] public int Schema = MrJob.CurrentSchema;
        [DataMember(Name = "id")] public string Id = "";
        [DataMember(Name = "name")] public string Name = "";
        [DataMember(Name = "kind")] public string Kind = "";
        [DataMember(Name = "level")] public string Level = "";
        [DataMember(Name = "levelMm")] public double LevelMm;
        [DataMember(Name = "scale")] public int Scale;
        /// <summary>Which way is right and up on the plan, in the model's X and Y: a turned plan is shown turned.</summary>
        [DataMember(Name = "right")] public double[] Right = { 1, 0 };
        [DataMember(Name = "up")] public double[] Up = { 0, 1 };
        /// <summary>The crop region's outline, when it is on.</summary>
        [DataMember(Name = "crop", EmitDefaultValue = false)] public double[][] Crop;
        [DataMember(Name = "grids")] public List<MrGrid> Grids = new List<MrGrid>();
        [DataMember(Name = "rooms")] public List<MrSpot> Rooms = new List<MrSpot>();
        /// <summary>The linework, beside this file (MrLines). A new name each time it is sent.</summary>
        [DataMember(Name = "lines")] public string Lines = "";
        [DataMember(Name = "sent")] public string Sent = "";
        /// <summary>Straight walls, ducts and pipes whose lines were checked against where Revit says they are, and how many agreed.</summary>
        [DataMember(Name = "checked")] public int Checked;
        [DataMember(Name = "agreed")] public int Agreed;
        /// <summary>The file with its elements, beside this one; null from an add-in before 0.189.</summary>
        [DataMember(Name = "elements", EmitDefaultValue = false)] public string Elements;
        /// <summary>The models whose lines are not where Revit says their elements are; null when all are.</summary>
        [DataMember(Name = "astray", EmitDefaultValue = false)] public string Astray;
        /// <summary>What could not be read, for showing.</summary>
        [DataMember(Name = "notes")] public List<string> Notes = new List<string>();

        [OnDeserialized]
        private void Filled(StreamingContext context)
        {
            Grids = (Grids ?? new List<MrGrid>()).Where(one => one?.Points != null && one.Points.Length > 1 && one.Points.All(p => p != null && p.Length > 1)).ToList();
            Rooms = (Rooms ?? new List<MrSpot>()).Where(one => one?.At != null && one.At.Length > 1).ToList();
            Notes = Notes ?? new List<string>();
            if (Right == null || Right.Length < 2) Right = new double[] { 1, 0 };
            if (Up == null || Up.Length < 2) Up = new double[] { 0, 1 };
        }

        /// <summary>False when lines were checked and too many are not where they belong: then nothing may be aligned to this plan.</summary>
        public bool Proven { get { return string.IsNullOrEmpty(Astray); } }
    }

    /// <summary>The lines of one category of a plan, from the model or one of its links: x1, y1, x2, y2 for each, from the drawing's origin.</summary>
    public sealed class MrLayer
    {
        public string Name = "", From = "";
        /// <summary>0xRRGGBB, as Revit draws the category; -1 when it has none of its own.</summary>
        public int Colour = -1;
        public float[] Xy = new float[0];
        public int Count { get { return Xy.Length / 4; } }
    }

    /// <summary>A plan's linework, layer by layer. Floats measured from an origin near it, so nothing is lost far from Revit's own.</summary>
    public sealed class MrLines
    {
        private const string Mark = "MRLINES1";
        public double OriginX, OriginY;
        public List<MrLayer> Layers = new List<MrLayer>();

        public int Count { get { return Layers.Sum(one => one.Count); } }

        public void Write(string path)
        {
            MrFile.Whole(path, fresh =>
            {
                using (var file = new BinaryWriter(new BufferedStream(File.Create(fresh), 1 << 20), Encoding.UTF8))
                {
                    file.Write(Encoding.ASCII.GetBytes(Mark));
                    file.Write(OriginX); file.Write(OriginY); file.Write(Layers.Count);
                    foreach (MrLayer layer in Layers)
                    {
                        file.Write(layer.Name); file.Write(layer.From); file.Write(layer.Colour); file.Write(layer.Count);
                        var bytes = new byte[layer.Count * 16];
                        Buffer.BlockCopy(layer.Xy, 0, bytes, 0, bytes.Length);
                        file.Write(bytes);
                    }
                }
            });
        }

        /// <summary>Null when there is none, or it is not one.</summary>
        public static MrLines Read(string path)
        {
            try
            {
                using (var file = new BinaryReader(new BufferedStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), 1 << 20), Encoding.UTF8))
                {
                    if (Encoding.ASCII.GetString(file.ReadBytes(Mark.Length)) != Mark) return null;
                    var lines = new MrLines { OriginX = file.ReadDouble(), OriginY = file.ReadDouble() };
                    int layers = file.ReadInt32();
                    if (layers < 0 || layers > 100000) return null;
                    for (int n = 0; n < layers; n++)
                    {
                        var layer = new MrLayer { Name = file.ReadString(), From = file.ReadString(), Colour = file.ReadInt32() };
                        long size = file.ReadInt32() * 16L;
                        if (size < 0 || size > file.BaseStream.Length - file.BaseStream.Position) return null;
                        byte[] bytes = file.ReadBytes((int)size);
                        layer.Xy = new float[size / 4];
                        Buffer.BlockCopy(bytes, 0, layer.Xy, 0, bytes.Length);
                        lines.Layers.Add(layer);
                    }
                    return lines;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>A system type.</summary>
    [DataContract]
    public sealed class MrSystem
    {
        [DataMember(Name = "id")] public long Id;
        [DataMember(Name = "name")] public string Name = "";
        [DataMember(Name = "for")] public string For = ""; // Duct, Pipe
        [DataMember(Name = "classification")] public string Classification = "";
        [DataMember(Name = "abbreviation")] public string Abbreviation = "";
        /// <summary>0xRRGGBB, or -1.</summary>
        [DataMember(Name = "colour")] public int Colour = -1;
        /// <summary>How many systems of it there are in the model.</summary>
        [DataMember(Name = "used")] public int Used;
    }

    /// <summary>One group of a type's routing preferences: Bends, Junctions and so on, with its families in Revit's order.</summary>
    [DataContract]
    public sealed class MrRoute
    {
        [DataMember(Name = "group")] public string Group = "";
        [DataMember(Name = "parts")] public List<string> Parts = new List<string>();
    }

    /// <summary>A duct, flex duct, pipe, cable tray, conduit, insulation or lining type.</summary>
    [DataContract]
    public sealed class MrType
    {
        [DataMember(Name = "id")] public long Id;
        [DataMember(Name = "kind")] public string Kind = "";
        [DataMember(Name = "family")] public string Family = "";
        [DataMember(Name = "name")] public string Name = "";
        [DataMember(Name = "shape", EmitDefaultValue = false)] public string Shape;
        [DataMember(Name = "junction", EmitDefaultValue = false)] public string Junction;
        [DataMember(Name = "routes", EmitDefaultValue = false)] public List<MrRoute> Routes;
        /// <summary>Why something about it could not be read.</summary>
        [DataMember(Name = "note", EmitDefaultValue = false)] public string Note;
    }

    /// <summary>The sizes the project allows, mm: Rectangular, Round and Oval ducts, each pipe segment, cable tray, each conduit standard.</summary>
    [DataContract]
    public sealed class MrSizes
    {
        [DataMember(Name = "of")] public string Of = "";
        [DataMember(Name = "mm")] public List<double> Mm = new List<double>();
    }

    /// <summary>A type of a loaded family that can be placed.</summary>
    [DataContract]
    public sealed class MrFamily
    {
        [DataMember(Name = "id")] public long Id;
        [DataMember(Name = "family")] public string Family = "";
        [DataMember(Name = "name")] public string Name = "";
        [DataMember(Name = "category")] public string Category = "";
        [DataMember(Name = "discipline")] public string Discipline = "";
        /// <summary>On a level; Needs a host; On a face or plane; Between two levels; Along a line; Adaptive.</summary>
        [DataMember(Name = "places")] public string Places = "";
        /// <summary>How many are in the model.</summary>
        [DataMember(Name = "used")] public int Used;
        /// <summary>Known only when one is placed: its box (mm) and its connectors.</summary>
        [DataMember(Name = "size", EmitDefaultValue = false)] public double[] Size;
        [DataMember(Name = "connectors", EmitDefaultValue = false)] public string Connectors;
    }

    [DataContract]
    public sealed class MrLevel
    {
        [DataMember(Name = "id")] public long Id;
        [DataMember(Name = "name")] public string Name = "";
        [DataMember(Name = "mm")] public double Mm;
    }

    /// <summary>Everything the project has to model with.</summary>
    [DataContract]
    public sealed class MrStock
    {
        [DataMember(Name = "schema")] public int Schema = MrJob.CurrentSchema;
        [DataMember(Name = "read")] public string Read = "";
        [DataMember(Name = "systems")] public List<MrSystem> Systems = new List<MrSystem>();
        [DataMember(Name = "types")] public List<MrType> Types = new List<MrType>();
        [DataMember(Name = "sizes")] public List<MrSizes> Sizes = new List<MrSizes>();
        [DataMember(Name = "families")] public List<MrFamily> Families = new List<MrFamily>();
        [DataMember(Name = "levels")] public List<MrLevel> Levels = new List<MrLevel>();
        [DataMember(Name = "worksets")] public List<string> Worksets = new List<string>();
        [DataMember(Name = "phases")] public List<string> Phases = new List<string>();
        [DataMember(Name = "materials")] public List<string> Materials = new List<string>();
        /// <summary>Family types left out and why ("Tags and annotation: 210"), so the count can be compared with Revit's.</summary>
        [DataMember(Name = "left")] public List<string> Left = new List<string>();
        [DataMember(Name = "notes")] public List<string> Notes = new List<string>();

        [OnDeserialized]
        private void Filled(StreamingContext context)
        {
            Systems = Systems ?? new List<MrSystem>(); Types = Types ?? new List<MrType>(); Sizes = Sizes ?? new List<MrSizes>(); Families = Families ?? new List<MrFamily>();
            Levels = Levels ?? new List<MrLevel>(); Worksets = Worksets ?? new List<string>(); Phases = Phases ?? new List<string>(); Materials = Materials ?? new List<string>();
            Left = Left ?? new List<string>(); Notes = Notes ?? new List<string>();
        }
    }

    /// <summary>Says that a Revit has the project open and answers. The file goes when it is closed; a Revit that went down leaves it, so the process is asked too.</summary>
    [DataContract]
    public sealed class MrLink
    {
        [DataMember(Name = "process")] public int Process;
        [DataMember(Name = "started")] public string Started = "";
        [DataMember(Name = "revit")] public string Revit = "";

        public static MrLink Mine(string revit)
        {
            using (Process own = System.Diagnostics.Process.GetCurrentProcess()) return new MrLink { Process = own.Id, Started = Stamp(own), Revit = revit };
        }

        private static string Stamp(Process process) { return process.StartTime.ToUniversalTime().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture); }

        public bool Alive
        {
            get
            {
                try { using (Process other = System.Diagnostics.Process.GetProcessById(Process)) return !other.HasExited && Stamp(other) == Started; }
                catch (ArgumentException) { return false; }
                catch (InvalidOperationException) { return false; }
                catch (System.ComponentModel.Win32Exception) { return false; }
            }
        }

        public static bool Listening(string folder) { return MrFile.Read<MrLink>(MrJob.LinkOf(folder))?.Alive == true; }
    }

    /// <summary>
    /// What the app asks of Revit. Reading only: "pictures" (family types' pictures, by id), "catalogue" (read it again), "plan" (send a plan
    /// again, by its view's id). A push is none of these.
    /// </summary>
    [DataContract]
    public sealed class MrAsk
    {
        public const string Pictures = "pictures", Catalogue = "catalogue", Plan = "plan";
        [DataMember(Name = "id")] public string Id = "";
        [DataMember(Name = "verb")] public string Verb = "";
        [DataMember(Name = "ids", EmitDefaultValue = false)] public List<long> Ids;
        [DataMember(Name = "view", EmitDefaultValue = false)] public string View;

        /// <summary>Written for Revit; gives the id its answer will have.</summary>
        public string Send(string folder)
        {
            Id = DateTime.Now.ToString("HHmmssfff", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N").Substring(0, 6);
            MrFile.Write(Path.Combine(MrJob.AsksOf(folder), Id + ".json"), this);
            return Id;
        }

        /// <summary>What has been asked and not taken yet, in order. Taking them removes the files.</summary>
        public static List<MrAsk> Take(string folder)
        {
            var asks = new List<MrAsk>();
            if (!Directory.Exists(MrJob.AsksOf(folder))) return asks;
            foreach (string file in Directory.GetFiles(MrJob.AsksOf(folder), "*.json").OrderBy(name => name, StringComparer.Ordinal))
            {
                MrAsk ask = MrFile.Read<MrAsk>(file);
                MrFile.Delete(file);
                // The id becomes a file name: only one this class made is used.
                if (ask != null && ask.Id == Path.GetFileNameWithoutExtension(file)) asks.Add(ask);
            }
            return asks;
        }
    }

    [DataContract]
    public sealed class MrAnswer
    {
        [DataMember(Name = "id")] public string Id = "";
        [DataMember(Name = "verb")] public string Verb = "";
        [DataMember(Name = "ok")] public bool Ok;
        [DataMember(Name = "text")] public string Text = "";

        public void Send(string folder) { MrFile.Write(Path.Combine(MrJob.AnswersOf(folder), Id + ".json"), this); }

        public static MrAnswer Take(string folder, string id)
        {
            string file = Path.Combine(MrJob.AnswersOf(folder), id + ".json");
            MrAnswer answer = MrFile.Read<MrAnswer>(file);
            if (answer != null) MrFile.Delete(file);
            return answer;
        }
    }
}
