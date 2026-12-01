using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.SpaceNameToElement
{
    /// <summary>
    /// Version, settings, the debug log, spaces, geometry, parameter discovery and the read of the model
    /// (port of snte_core.py 2.0.2).
    /// </summary>
    public static class SnteCore
    {
        /// <summary>The tool's own version: 2.1.0 is the C# port of pyRevit 2.0.2, in the house dark chrome.</summary>
        public const string Version = "2.1.1";

        public const string ToolName = "Space Name To Element";
        public const string PartDelim = " - ";   // between space name and space number
        public const string SpaceDelim = " / ";  // between several spaces
        public const string NoType = "<no type>";

        /// <summary>Built-in instance text parameters offered alongside the project parameters.</summary>
        private static readonly BuiltInParameter[] BuiltinTextParams =
        {
            BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS,
            BuiltInParameter.ALL_MODEL_MARK,
        };

        /// <summary>Categories never offered or processed (looked up by name, so one missing on a release is skipped).</summary>
        private static readonly string[] SkippedBicNames =
        {
            "OST_MEPSpaces", "OST_MEPSpaceSeparationLines",
            "OST_Rooms", "OST_RoomSeparationLines",
            "OST_Areas", "OST_AreaSchemeLines",
            "OST_RvtLinks", "OST_Levels", "OST_Grids", "OST_Cameras",
            "OST_ProjectBasePoint", "OST_SharedBasePoint", "OST_IOSModelGroups",
            "OST_SectionBox", "OST_Viewers",
        };

        public static HashSet<long> SkippedIds()
        {
            var output = new HashSet<long>();
            foreach (string name in SkippedBicNames)
            {
                BuiltInCategory bic;
                if (Enum.TryParse(name, out bic)) output.Add((long)(int)bic);
            }
            return output;
        }

        public static long IdValue(ElementId id)
        {
            return id == null ? 0 : id.Value;
        }

        private static readonly Regex Digits = new Regex(@"(\d+)");

        /// <summary>Sort 1, 2, 10 rather than 1, 10, 2.</summary>
        public static int NaturalCompare(string a, string b)
        {
            string[] pa = Digits.Split(a ?? ""), pb = Digits.Split(b ?? "");
            int n = Math.Min(pa.Length, pb.Length);
            for (int i = 0; i < n; i++)
            {
                if (pa[i] == pb[i]) continue;
                bool da = pa[i].Length > 0 && char.IsDigit(pa[i][0]), db = pb[i].Length > 0 && char.IsDigit(pb[i][0]);
                if (da && db)
                {
                    decimal x, y;
                    if (decimal.TryParse(pa[i], out x) && decimal.TryParse(pb[i], out y) && x != y) return x.CompareTo(y);
                }
                int c = string.Compare(pa[i], pb[i], StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
            }
            return pa.Length.CompareTo(pb.Length);
        }

        // ------------------------------------------------------------------
        //  Spaces
        // ------------------------------------------------------------------

        /// <summary>"Name - Number" for a space.</summary>
        public static string SpaceLabel(Element space)
        {
            string name = null, number = null;
            try
            {
                Parameter p = space.get_Parameter(BuiltInParameter.ROOM_NAME);
                if (p != null) name = p.AsString();
            }
            catch (Exception)
            {
            }
            try
            {
                Parameter p = space.get_Parameter(BuiltInParameter.ROOM_NUMBER);
                if (p != null) number = p.AsString();
            }
            catch (Exception)
            {
            }
            if (string.IsNullOrEmpty(name))
            {
                Parameter p = space.LookupParameter("Name");
                name = p != null ? p.AsString() : null;
            }
            if (string.IsNullOrEmpty(number))
            {
                Parameter p = space.LookupParameter("Number");
                number = p != null ? p.AsString() : null;
            }
            name = (name ?? "").Trim();
            number = (number ?? "").Trim();
            if (name.Length > 0 && number.Length > 0) return name + PartDelim + number;
            return name.Length > 0 ? name : number;
        }

        public static List<SpatialElement> GetPlacedSpaces(Document doc)
        {
            var placed = new List<SpatialElement>();
            foreach (Element e in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_MEPSpaces).WhereElementIsNotElementType())
            {
                try
                {
                    var space = e as SpatialElement;
                    if (space != null && space.Area > 0 && space.Location != null) placed.Add(space);
                }
                catch (Exception)
                {
                }
            }
            return placed;
        }

        // ------------------------------------------------------------------
        //  Geometry
        // ------------------------------------------------------------------

        public static Options GeometryOptions()
        {
            return new Options { ComputeReferences = false, IncludeNonVisibleObjects = false, DetailLevel = ViewDetailLevel.Medium };
        }

        private static void HarvestSolids(GeometryObject obj, List<Solid> output)
        {
            var solid = obj as Solid;
            if (solid != null)
            {
                try
                {
                    if (solid.Volume > 1e-6 && solid.Faces.Size > 0) output.Add(solid);
                }
                catch (Exception)
                {
                }
                return;
            }
            var inst = obj as GeometryInstance;
            if (inst == null) return;
            try
            {
                foreach (GeometryObject sub in inst.GetInstanceGeometry()) HarvestSolids(sub, output);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Fallback volume when a space returns no geometry.</summary>
        public static Solid SolidFromBox(BoundingBoxXYZ box)
        {
            if (box == null) return null;
            try
            {
                XYZ mn = box.Min, mx = box.Max;
                double height = mx.Z - mn.Z;
                if (height < 1e-6) return null;
                var pts = new[] { new XYZ(mn.X, mn.Y, mn.Z), new XYZ(mx.X, mn.Y, mn.Z), new XYZ(mx.X, mx.Y, mn.Z), new XYZ(mn.X, mx.Y, mn.Z) };
                var curves = new List<Curve>();
                for (int i = 0; i < 4; i++) curves.Add(Line.CreateBound(pts[i], pts[(i + 1) % 4]));
                var loops = new List<CurveLoop> { CurveLoop.Create(curves) };
                return GeometryCreationUtilities.CreateExtrusionGeometry(loops, XYZ.BasisZ, height);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static List<Solid> GetSpaceSolids(Element space, Options opts)
        {
            var solids = new List<Solid>();
            try
            {
                GeometryElement geo = space.get_Geometry(opts);
                if (geo != null)
                    foreach (GeometryObject obj in geo) HarvestSolids(obj, solids);
            }
            catch (Exception)
            {
            }
            if (solids.Count == 0)
            {
                Solid fallback = SolidFromBox(space.get_BoundingBox(null));
                if (fallback != null) solids.Add(fallback);
            }
            return solids;
        }

        // ------------------------------------------------------------------
        //  Parameters
        // ------------------------------------------------------------------

        /// <summary>True for Text / Multiline Text definitions.</summary>
        public static bool IsTextDefinition(Definition definition)
        {
            try
            {
                ForgeTypeId type = definition.GetDataType();
                if (type == null) return false;
                return type.Equals(SpecTypeId.String.Text) || type.Equals(SpecTypeId.String.MultilineText);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Every instance-bound text parameter in the project by name, plus Comments and Mark.</summary>
        public static List<ParamOption> GetInstanceTextParams(Document doc)
        {
            var found = new Dictionary<string, ParamOption>();
            DefinitionBindingMapIterator it = doc.ParameterBindings.ForwardIterator();
            it.Reset();
            while (it.MoveNext())
            {
                Definition definition;
                ElementBinding binding;
                try
                {
                    definition = it.Key;
                    binding = it.Current as ElementBinding;
                }
                catch (Exception)
                {
                    continue;
                }
                // type bindings are left out on purpose: a type parameter would stamp every instance of a type with one space
                if (definition == null || !(binding is InstanceBinding)) continue;
                if (!IsTextDefinition(definition)) continue;

                var catIds = new HashSet<long>();
                try
                {
                    foreach (Category cat in binding.Categories) catIds.Add(IdValue(cat.Id));
                }
                catch (Exception)
                {
                }

                bool shared = false;
                try
                {
                    var internalDef = definition as InternalDefinition;
                    if (internalDef != null) shared = doc.GetElement(internalDef.Id) is SharedParameterElement;
                }
                catch (Exception)
                {
                }

                string name = definition.Name;
                ParamOption existing;
                if (!found.TryGetValue(name, out existing) || (shared && !existing.Shared))
                    found[name] = new ParamOption(name, definition, catIds, shared, false);
            }

            foreach (BuiltInParameter bip in BuiltinTextParams)
            {
                string label;
                try
                {
                    label = LabelUtils.GetLabelFor(bip);
                }
                catch (Exception)
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(label) && !found.ContainsKey(label))
                    found[label] = new ParamOption(label, null, new HashSet<long>(), false, true);
            }
            return found.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// A writeable text parameter of that name on the element, else null. LookupParameter and Parameters do not always
        /// hand back the same object and a family can carry two of one name, so every route is tried.
        /// </summary>
        public static Parameter GetTargetParam(Element element, string paramName)
        {
            Parameter prm = null;
            try
            {
                prm = element.LookupParameter(paramName);
            }
            catch (Exception)
            {
                prm = null;
            }
            if (prm == null || prm.IsReadOnly || prm.StorageType != StorageType.String)
            {
                string wanted = paramName.Trim().ToLowerInvariant();
                foreach (Parameter candidate in element.Parameters)
                {
                    try
                    {
                        Definition d = candidate.Definition;
                        if (d == null || d.Name.Trim().ToLowerInvariant() != wanted) continue;
                        if (candidate.IsReadOnly || candidate.StorageType != StorageType.String) continue;
                        return candidate;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            if (prm == null || prm.IsReadOnly || prm.StorageType != StorageType.String) return null;
            return prm;
        }

        // ------------------------------------------------------------------
        //  The category / family / type tree
        // ------------------------------------------------------------------

        /// <summary>
        /// One pass over every placed instance, building categories, families and types and collecting the element ids as
        /// it goes, so nothing has to be collected again when the run starts.
        /// </summary>
        public static List<CategoryNode> ReadModelTree(Document doc, Action<int, int> progress)
        {
            HashSet<long> skipped = SkippedIds();
            var cats = new Dictionary<long, CategoryNode>();
            var refused = new HashSet<long>();
            var typeCache = new Dictionary<long, string[]>();

            IList<Element> elements = new FilteredElementCollector(doc).WhereElementIsNotElementType().WhereElementIsViewIndependent().ToElements();
            int total = elements.Count;
            for (int index = 0; index < total; index++)
            {
                if (progress != null && (index % 2000 == 0 || index == total - 1)) progress(index + 1, total);
                Element element = elements[index];
                Category cat;
                long cid;
                try
                {
                    cat = element.Category;
                    if (cat == null) continue;
                    cid = IdValue(cat.Id);
                }
                catch (Exception)
                {
                    continue;
                }
                if (cid >= 0 || skipped.Contains(cid) || refused.Contains(cid)) continue;

                CategoryNode cnode;
                if (!cats.TryGetValue(cid, out cnode))
                {
                    try
                    {
                        if (cat.CategoryType != CategoryType.Model || !cat.AllowsBoundParameters)
                        {
                            refused.Add(cid);
                            continue;
                        }
                        cnode = new CategoryNode(cat.Id, cat.Name);
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    cats[cid] = cnode;
                }

                // family and type name, cached per type id
                ElementId tid = null;
                long tkey = 0;
                try
                {
                    tid = element.GetTypeId();
                    tkey = IdValue(tid);
                }
                catch (Exception)
                {
                }
                string[] pair;
                if (!typeCache.TryGetValue(tkey, out pair))
                {
                    string famName = NoType, typeName = NoType;
                    if (tkey > 0)
                    {
                        try
                        {
                            var etype = doc.GetElement(tid) as ElementType;
                            if (etype != null)
                            {
                                try
                                {
                                    famName = string.IsNullOrEmpty(etype.FamilyName) ? NoType : etype.FamilyName;
                                }
                                catch (Exception)
                                {
                                }
                                try
                                {
                                    typeName = string.IsNullOrEmpty(etype.Name) ? NoType : etype.Name;
                                }
                                catch (Exception)
                                {
                                }
                            }
                        }
                        catch (Exception)
                        {
                        }
                    }
                    pair = new[] { famName, typeName };
                    typeCache[tkey] = pair;
                }

                FamilyNode fnode;
                if (!cnode.Families.TryGetValue(pair[0], out fnode))
                {
                    fnode = new FamilyNode(pair[0], cnode);
                    cnode.Families[pair[0]] = fnode;
                }
                TypeNode tnode;
                if (!fnode.Types.TryGetValue(tkey, out tnode))
                {
                    tnode = new TypeNode(tkey, pair[1], fnode);
                    fnode.Types[tkey] = tnode;
                }
                tnode.ElementIds.Add(element.Id);
            }
            var list = cats.Values.ToList();
            list.Sort((a, b) => NaturalCompare(a.Name, b.Name));
            return list;
        }

        /// <summary>Category nodes with at least one ticked type.</summary>
        public static List<CategoryNode> SelectedCategories(IEnumerable<CategoryNode> nodes)
        {
            return nodes.Where(c => c.State() != false).ToList();
        }

        /// <summary>Every element id under a ticked type.</summary>
        public static List<ElementId> SelectedElementIds(IEnumerable<CategoryNode> nodes)
        {
            var output = new List<ElementId>();
            foreach (CategoryNode c in nodes)
                foreach (FamilyNode f in c.Families.Values)
                    foreach (TypeNode t in f.Types.Values)
                        if (t.Checked) output.AddRange(t.ElementIds);
            return output;
        }

        /// <summary>(categories, types, elements) currently ticked.</summary>
        public static void SelectionCounts(IEnumerable<CategoryNode> nodes, out int cats, out int types, out int elements)
        {
            cats = types = elements = 0;
            foreach (CategoryNode c in nodes)
            {
                bool hit = false;
                foreach (FamilyNode f in c.Families.Values)
                    foreach (TypeNode t in f.Types.Values)
                    {
                        if (!t.Checked) continue;
                        hit = true;
                        types++;
                        elements += t.Count;
                    }
                if (hit) cats++;
            }
        }

        public static string Plural(int n, string one, string many)
        {
            return n == 1 ? one : many;
        }
    }

    /// <summary>One selectable target parameter.</summary>
    public sealed class ParamOption
    {
        public readonly string Name;
        public readonly Definition Definition;
        public readonly HashSet<long> CatIds;
        public readonly bool Shared;
        public readonly bool Builtin;

        public ParamOption(string name, Definition definition, HashSet<long> catIds, bool shared, bool builtin)
        {
            Name = name;
            Definition = definition;
            CatIds = catIds ?? new HashSet<long>();
            Shared = shared;
            Builtin = builtin;
        }

        public string Kind
        {
            get
            {
                if (Builtin) return "built-in instance parameter";
                return Shared ? "shared instance parameter" : "project instance parameter";
            }
        }

        public bool BoundTo(long catId)
        {
            return CatIds.Contains(catId);
        }
    }

    /// <summary>A node of the tree: ticked (true), clear (false) or mixed (null).</summary>
    public abstract class TreeNode
    {
        public string Name;
        public abstract int Count { get; }
        public abstract bool? State();
        public abstract void SetState(bool value);
        public abstract bool Match(string keyword);
    }

    public sealed class TypeNode : TreeNode
    {
        public readonly long Key;
        public readonly FamilyNode Family;
        public readonly List<ElementId> ElementIds = new List<ElementId>();
        public bool Checked;

        public TypeNode(long key, string name, FamilyNode family)
        {
            Key = key;
            Name = name;
            Family = family;
        }

        public override int Count { get { return ElementIds.Count; } }
        public override bool? State() { return Checked; }
        public override void SetState(bool value) { Checked = value; }
        public override bool Match(string keyword) { return Name.ToLowerInvariant().Contains(keyword); }
    }

    public sealed class FamilyNode : TreeNode
    {
        public readonly CategoryNode Category;
        public readonly Dictionary<long, TypeNode> Types = new Dictionary<long, TypeNode>();

        public FamilyNode(string name, CategoryNode category)
        {
            Name = name;
            Category = category;
        }

        public List<TypeNode> TypeList
        {
            get
            {
                var list = Types.Values.ToList();
                list.Sort((a, b) => SnteCore.NaturalCompare(a.Name, b.Name));
                return list;
            }
        }

        public override int Count { get { return Types.Values.Sum(t => t.Count); } }

        public override bool? State()
        {
            if (Types.Count == 0) return false;
            bool all = Types.Values.All(t => t.Checked), none = !Types.Values.Any(t => t.Checked);
            if (all) return true;
            if (none) return false;
            return null;
        }

        public override void SetState(bool value)
        {
            foreach (TypeNode t in Types.Values) t.SetState(value);
        }

        public override bool Match(string keyword)
        {
            return Name.ToLowerInvariant().Contains(keyword) || Types.Values.Any(t => t.Match(keyword));
        }
    }

    public sealed class CategoryNode : TreeNode
    {
        public readonly ElementId CatId;
        public readonly long CatIdValue;
        public readonly Dictionary<string, FamilyNode> Families = new Dictionary<string, FamilyNode>();

        public CategoryNode(ElementId catId, string name)
        {
            CatId = catId;
            CatIdValue = SnteCore.IdValue(catId);
            Name = name;
        }

        public List<FamilyNode> FamilyList
        {
            get
            {
                var list = Families.Values.ToList();
                list.Sort((a, b) => SnteCore.NaturalCompare(a.Name, b.Name));
                return list;
            }
        }

        public override int Count { get { return Families.Values.Sum(f => f.Count); } }

        public override bool? State()
        {
            if (Families.Count == 0) return false;
            var states = Families.Values.Select(f => f.State()).ToList();
            if (states.All(s => s == true)) return true;
            if (states.All(s => s == false)) return false;
            return null;
        }

        public override void SetState(bool value)
        {
            foreach (FamilyNode f in Families.Values) f.SetState(value);
        }

        public override bool Match(string keyword)
        {
            return Name.ToLowerInvariant().Contains(keyword) || Families.Values.Any(f => f.Match(keyword));
        }
    }

    /// <summary>
    /// Plain key=value settings in %APPDATA%\RevoBIM\space_name_to_element.txt, the file the pyRevit tool used, so both
    /// share it. Unknown keys are ignored, missing ones fall back to the defaults.
    /// </summary>
    public static class SnteSettings
    {
        private static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", "2" },
            { "theme", "follow" },
            { "parameter", "BGL_Room name" },
            { "overwrite", "1" },
            { "clear_empty", "0" },
            { "auto_bind", "1" },
            { "chunk_size", "200" },
        };

        private static Dictionary<string, string> data;

        public static string Dir() { return RevoBuild.DataDir(); }
        public static string FilePath() { return Path.Combine(Dir(), "space_name_to_element.txt"); }
        public static string ErrorPath() { return Path.Combine(Dir(), "snte_last_error.txt"); }
        public static string LogPath() { return Path.Combine(Dir(), "space_name_to_element.log"); }

        public static void Load()
        {
            data = new Dictionary<string, string>(Defaults);
            try
            {
                if (!File.Exists(FilePath())) return;
                foreach (string raw in File.ReadAllLines(FilePath()))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    if (Defaults.ContainsKey(key)) data[key] = line.Substring(eq + 1).Trim();
                }
            }
            catch (Exception)
            {
            }
        }

        public static string Get(string key)
        {
            if (data == null) Load();
            string value;
            return data.TryGetValue(key, out value) ? value : "";
        }

        public static bool GetBool(string key)
        {
            string v = Get(key).Trim().ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }

        public static int GetInt(string key, int fallback)
        {
            int v;
            return int.TryParse(Get(key), out v) && v > 0 ? v : fallback;
        }

        public static void Set(string key, string value)
        {
            if (data == null) Load();
            if (data.ContainsKey(key) && data[key] == value) return;
            data[key] = value;
            Save();
        }

        public static void SetBool(string key, bool value)
        {
            Set(key, value ? "1" : "0");
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir());
                var sb = new StringBuilder("# RevoBIM - Space Name To Element\n");
                foreach (string key in Defaults.Keys.OrderBy(k => k, StringComparer.Ordinal))
                    sb.Append(key).Append('=').Append(data.ContainsKey(key) ? data[key] : Defaults[key]).Append('\n');
                File.WriteAllText(FilePath(), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static string BuildInfo()
        {
            return "Space Name To Element " + SnteCore.Version + " | " + RevoBuild.Info();
        }
    }

    /// <summary>The debug log: each session opens with the build line, then compact prefix: lines.</summary>
    public static class SnteLog
    {
        private static bool started;

        public static void Write(string message)
        {
            try
            {
                Directory.CreateDirectory(SnteSettings.Dir());
                var sb = new StringBuilder();
                if (!started)
                {
                    started = true;
                    // keep the file small: a new session starts it again
                    File.WriteAllText(SnteSettings.LogPath(), "", new UTF8Encoding(false));
                    sb.Append("==== ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(" ====\n")
                      .Append(SnteSettings.BuildInfo()).Append('\n')
                      .Append("runtime: ").Append(System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription).Append('\n');
                }
                sb.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append("  ").Append(message).Append('\n');
                File.AppendAllText(SnteSettings.LogPath(), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
