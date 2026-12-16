using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.IFC;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>What one conversion came to.</summary>
    public sealed class I2rResult
    {
        public string RvtPath = "";
        public string ReportPath = "";
        public int Elements, GenericBefore, GenericAfter, Moved, Failed, Unresolved, ValuesLost, Headings, Holes, Dropped;
        /// <summary>Why there is no RVT to show for it, or null.</summary>
        public Exception Error;

        public string Summary()
        {
            return Elements + " elements, " + Moved + " moved to another category, Generic Models " + GenericBefore + " -> " + GenericAfter +
                   (Headings + Holes > 0 ? " (" + (Headings + Holes) + " of them only tree headings and holes)" : "") + (Dropped > 0 ? ", " + Dropped + " tree headings and holes left out" : "") +
                   ", no rule for " + Unresolved + (Failed > 0 ? ", could not move " + Failed : "");
        }
    }

    /// <summary>Who to tell as a conversion goes along. Any may be left out.</summary>
    public sealed class I2rHooks
    {
        /// <summary>Each stage, in a few words for showing.</summary>
        public Action<string> Stage = text => { };
        /// <summary>Every line of the log as it is written.</summary>
        public Action<string> Log = text => { };
        /// <summary>Phase (I2rStatus.Geometry...), elements read, elements made, elements in the file. Can come on another thread.</summary>
        public Action<string, int, int, int> Progress = (phase, read, made, total) => { };
    }

    /// <summary>
    /// One IFC to one RVT: Revit's own importer in its reference mode (accurate fixed shapes), then each element's category put right
    /// by I2rRules, then saved with a report. The report says which category each element went to, and why.
    /// Nothing open in Revit is touched: the import makes a document of its own, closed again at the end.
    /// </summary>
    public sealed class I2rConvert
    {
        public const string ToolName = "IFC to Revit";
        public const string Version = "0.9.0";

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private readonly UIApplication uiapp;
        private readonly string source;
        private readonly I2rResult result = new I2rResult();
        private readonly StringBuilder notes = new StringBuilder();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Dictionary<string, int> warnings = new Dictionary<string, int>();

        private readonly List<string> debug = new List<string>();
        private readonly I2rHooks hooks;
        private readonly I2rOptions options;
        private readonly string scene;
        private string phase = "";
        private int total;
        private I2rModel model;

        private I2rConvert(UIApplication uiapp, string source, string target, I2rHooks hooks, I2rOptions options, string scene)
        {
            this.scene = scene;
            this.options = options ?? new I2rOptions();
            this.hooks = hooks ?? new I2rHooks();
            this.uiapp = uiapp;
            this.source = source;
            result.RvtPath = target;
            result.ReportPath = Path.Combine(Path.GetDirectoryName(target), Path.GetFileNameWithoutExtension(target) + "_IFC report.txt");
        }

        /// <summary>The running log of the last run, written as it goes, so it is there even if Revit goes down with it.</summary>
        public static string DebugPath() { return Path.Combine(RevoBuild.DataDir(), "ifc_to_revit_debug.txt"); }

        /// <summary>Never throws: a failure is in the result's Error. The report is written either way. With a scene, what the app's 3D review shows goes there.</summary>
        public static I2rResult Run(UIApplication uiapp, string source, string target, I2rHooks hooks = null, I2rOptions options = null, string scene = "")
        {
            var run = new I2rConvert(uiapp, source, target, hooks, options, scene);
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(DebugPath(), run.Header(), new UTF8Encoding(true));
            }
            catch (Exception) { }
            string journal = Text(() => uiapp.Application.RecordingJournalFilename);
            long from = I2rDebug.Length(journal);
            List<Entry> entries = null;
            try { run.Go(ref entries); }
            catch (Exception error)
            {
                run.result.Error = error;
                run.Note("STOPPED: " + error);
            }
            run.Note("journal: " + journal);
            List<string> lines = I2rDebug.Journal(journal, from);
            run.debug.Add("REVIT'S JOURNAL, THE LINES THAT TELL OF TROUBLE (" + lines.Count + ")");
            run.debug.AddRange(lines.Select(line => "  " + line));
            // The model is saved by now, so trouble with the report is never allowed to call the conversion a failure.
            try { run.WriteReport(entries); }
            catch (Exception error)
            {
                run.Note("THE REPORT COULD NOT BE WRITTEN: " + error);
                run.result.ReportPath = DebugPath();
            }
            return run.result;
        }

        private void Stage(string text, string at)
        {
            Note("== " + text);
            try { hooks.Stage(text); }
            catch (Exception) { }
            Progress(at, at == I2rStatus.Geometry ? 0 : total, at == I2rStatus.Geometry ? 0 : total);
        }

        private void Progress(string at, int read, int made)
        {
            if (at != phase)
            {
                phase = at;
                Note("-- " + at + ": read " + read + ", made " + made + " of " + total);
            }
            try { hooks.Progress(at, read, made, total); }
            catch (Exception) { }
        }

        private void Note(string text)
        {
            string memory = "";
            try { using (Process me = Process.GetCurrentProcess()) memory = (me.WorkingSet64 / 1073741824.0).ToString("0.0", Inv) + " GB"; }
            catch (Exception) { }
            string line = clock.Elapsed.TotalSeconds.ToString("0.0", Inv).PadLeft(7) + "s " + memory.PadLeft(8) + "  " + text;
            lock (notes) // the probe has a thread of its own
            {
                notes.Append(line).Append("\r\n");
                try { File.AppendAllText(DebugPath(), line + "\r\n", new UTF8Encoding(false)); }
                catch (Exception) { }
                try { hooks.Log(line); }
                catch (Exception) { }
            }
        }

        private void Go(ref List<Entry> entries)
        {
            var app = uiapp.Application;
            Note(source + " (" + (new FileInfo(source).Length / 1048576.0).ToString("0.0", Inv) + " MB), schema " + Schema(source));
            Note("to: " + result.RvtPath);
            Note("IFC template: " + Text(() => app.DefaultIFCProjectTemplate) + " | project template: " + Text(() => app.DefaultProjectTemplate) +
                 " | category table: " + Text(() => app.ImportIFCCategoryTable));
            Note("open in this Revit: " + app.Documents.Size);
            try
            {
                Dictionary<string, int> inside = I2rMap.Scan(source);
                total = inside.Values.Sum();
                Note("in the file: " + total + " elements - " + string.Join(", ", inside.OrderByDescending(p => p.Value).Take(25).Select(p => p.Key + " " + p.Value)));
            }
            catch (Exception error) { Note("the file could not be counted: " + error.Message); }

            // The importer writes a log and a shared parameter file beside the IFC, so it is given a copy to do that to.
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "IfcToRevit");
            ClearOld(root);
            string work = Path.Combine(root, Guid.NewGuid().ToString("N").Substring(0, 8));
            string sharedParameters = Text(() => app.SharedParametersFilename);
            Document doc = null;
            app.FailuresProcessing += OnFailures;
            try
            {
                using (new DialogGuard(uiapp, Note))
                {
                    doc = Import(work);
                    Stage("Reading the elements", I2rStatus.Sorting);
                    entries = Collect(doc);
                    Decide(doc, entries);
                    Stage("Putting categories right", I2rStatus.Sorting);
                    Recategorise(doc, entries);
                    LeaveOut(doc, entries);
                    Add3DView(doc);
                    Stage("Saving the model", I2rStatus.Saving);
                    Save(doc);
                    Review(doc);
                }
            }
            finally
            {
                app.FailuresProcessing -= OnFailures;
                try { if (doc != null && doc.IsValidObject) doc.Close(false); }
                catch (Exception error) { Note("the model would not close: " + error.Message); }
                try { app.SharedParametersFilename = sharedParameters; }
                catch (Exception) { }
                try { Directory.Delete(work, true); }
                catch (Exception) { }
            }
        }

        /// <summary>Working folders left by a Revit that went down. One still in use is locked and stays.</summary>
        private static void ClearOld(string root)
        {
            if (!Directory.Exists(root)) return;
            foreach (string folder in Directory.GetDirectories(root))
            {
                try { if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-2)) Directory.Delete(folder, true); }
                catch (Exception) { }
            }
        }

        private static string Text(Func<string> read)
        {
            try { return read() ?? ""; }
            catch (Exception error) { return "(" + error.Message + ")"; }
        }

        private static string Schema(string path)
        {
            try
            {
                if (!path.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase)) return "?";
                string line = File.ReadLines(path).Take(60).FirstOrDefault(l => l.Contains("FILE_SCHEMA"));
                return line == null ? "?" : line.Trim();
            }
            catch (Exception) { return "?"; }
        }

        private void OnFailures(object sender, FailuresProcessingEventArgs args)
        {
            try
            {
                FailuresAccessor accessor = args.GetFailuresAccessor();
                foreach (FailureMessageAccessor message in accessor.GetFailureMessages())
                {
                    string text = message.GetSeverity() + ": " + message.GetDescriptionText();
                    warnings.TryGetValue(text, out int count);
                    warnings[text] = count + 1;
                }
                accessor.DeleteAllWarnings();
            }
            catch (Exception) { }
        }

        // ============================================================ import

        /// <summary>Each way of importing in turn, until one gives a model. Every one gets a folder and a copy of the IFC to itself.</summary>
        private Document Import(string work)
        {
            var problems = new List<string>();
            I2rImport.Route[] routes = new I2rImport(uiapp.Application, Note).Routes();
            for (int index = 0; index < routes.Length; index++)
            {
                I2rImport.Route route = routes[index];
                Stage("Importing " + route.Label + " (way " + (index + 1) + " of " + routes.Length + ")", I2rStatus.Geometry);
                string folder = Path.Combine(work, route.Key);
                Directory.CreateDirectory(folder);
                string copy = Path.Combine(folder, Path.GetFileName(source));
                File.Copy(source, copy, true);
                File.SetAttributes(copy, FileAttributes.Normal);
                Document doc = null;
                try
                {
                    using (new I2rProbe(total, Progress)) doc = route.Import(copy);
                    Note("imported: \"" + doc.Title + "\"");
                }
                catch (Exception error)
                {
                    Note("THIS WAY FAILED: " + error);
                    problems.Add(route.Label + ": " + error.Message.Trim());
                }
                string keep = Path.Combine(RevoBuild.DataDir(), "logs", "ifc_to_revit_importer_" + route.Key + ".html");
                List<string> lines = I2rDebug.ImporterLog(folder, keep, out string kept);
                debug.Add("REVIT'S IMPORTER LOG, " + route.Label.ToUpperInvariant() + (kept.Length > 0 ? " - whole log: " + kept : " - none was written"));
                debug.AddRange(lines.Select(line => "  " + line));
                debug.Add("");
                if (doc != null) return doc;
            }
            throw new InvalidOperationException("Revit's importer could not make a model of this IFC file.\n\n" + string.Join("\n", problems));
        }

        // ============================================================ reading

        private sealed class Entry
        {
            public ElementId Id;
            public ElementId Before;
            public string BeforeName = "";
            public string AfterName = "";
            public I2rFacts Facts;
            public I2rDecision Decision;
            public Category Target;
            // Kept as text: the report is written once the model is closed, when a Category has nothing left to answer with.
            public string TargetName = "";
            public List<Value> Values;
            public string Error = "";
            public bool Moved, Dropped;
        }

        private struct Value
        {
            public Definition Definition;
            public string Name;
            public ElementId Id;
            public object Content;
        }

        private List<Entry> Collect(Document doc)
        {
            var entries = new List<Entry>();
            var types = new Dictionary<ElementId, string[]>();
            using (var collector = new FilteredElementCollector(doc).OfClass(typeof(DirectShape)))
            {
                foreach (Element element in collector)
                {
                    if (element.Category == null) continue;
                    var facts = new I2rFacts
                    {
                        Class = Read(element, BuiltInParameter.IFC_EXPORT_ELEMENT_AS),
                        Name = First(Read(element, "IfcName"), element.Name),
                        ObjectType = Read(element, "ObjectTypeOverride"),
                        Description = Read(element, "IfcDescription"),
                        System = Read(element, "IfcSystem"),
                        Layer = Read(element, "IfcPresentationLayer"),
                        Material = Read(element, "IfcMaterial"),
                    };
                    ElementId typeId = element.GetTypeId();
                    if (typeId != null && typeId != ElementId.InvalidElementId)
                    {
                        if (!types.TryGetValue(typeId, out string[] type))
                        {
                            Element found = doc.GetElement(typeId);
                            type = found == null ? new[] { "", "" }
                                : new[] { found.Name, Read(found, BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS) };
                            types[typeId] = type;
                        }
                        facts.TypeName = type[0];
                        facts.TypeClass = type[1];
                    }
                    entries.Add(new Entry { Id = element.Id, Before = element.Category.Id, BeforeName = element.Category.Name, Facts = facts });
                }
            }
            ReadTree(doc, entries);
            Note(entries.Count + " imported shapes, " + types.Count + " types; IFC class read on " + entries.Count(e => e.Facts.Class.Length > 0) +
                 ", type class on " + entries.Count(e => e.Facts.TypeClass.Length > 0) + ", system on " + entries.Count(e => e.Facts.System.Length > 0) +
                 ", object type on " + entries.Count(e => e.Facts.ObjectType.Length > 0));

            // What else came in, in case an import does not make plain shapes of everything.
            using (var others = new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                var counts = others.Where(e => !(e is DirectShape) && e.Category != null && e.Category.CategoryType == CategoryType.Model && e.Location != null)
                                   .GroupBy(e => e.GetType().Name + " / " + e.Category.Name).OrderByDescending(g => g.Count()).Take(15).ToList();
                if (counts.Count > 0) Note("not plain shapes: " + string.Join(", ", counts.Select(g => g.Key + " x" + g.Count())));
            }
            return entries;
        }

        /// <summary>Each shape is joined to the same thing in the IFC's own text, for its tree and properties: Revit keeps only the name just above it.</summary>
        private void ReadTree(Document doc, List<Entry> entries)
        {
            try
            {
                model = I2rModel.Read(source);
                if (model == null)
                {
                    Note("the tree and properties can only be read from an .ifc, so groups and properties that were matched are not used");
                    return;
                }
                foreach (Entry entry in entries)
                {
                    Element element = doc.GetElement(entry.Id);
                    string guid = First(Read(element, "IfcGUID"), Read(element, BuiltInParameter.IFC_GUID));
                    if (guid.Length > 0) model.ByGuid.TryGetValue(guid, out entry.Facts.Element);
                }
                List<Entry> headings = entries.Where(e => I2rRules.IsHeading(e.Facts.Element)).ToList();
                int drawn = 0;
                foreach (Entry entry in headings)
                {
                    var shape = new List<GeometryObject>();
                    Flatten(doc.GetElement(entry.Id).get_Geometry(new Options()), shape);
                    if (shape.Count > 0) drawn++;
                }
                Note("the IFC's text: " + model.ByGuid.Count + " things, " + model.Elements.Count + " with a shape; found for " + entries.Count(e => e.Facts.Element != null) + " of " +
                     entries.Count + "; headings in the tree " + headings.Count + ", of which Revit gave a shape " + drawn);
            }
            catch (Exception error) { Note("THE IFC'S TREE AND PROPERTIES COULD NOT BE READ, so groups and properties that were matched are not used: " + error); }
        }

        private static string First(string one, string two) { return one.Length > 0 ? one : two ?? ""; }

        private static string Read(Element element, BuiltInParameter id)
        {
            Parameter parameter = element.get_Parameter(id);
            return parameter == null || parameter.StorageType != StorageType.String ? "" : (parameter.AsString() ?? "").Trim();
        }

        private static string Read(Element element, string name)
        {
            Parameter parameter = element.LookupParameter(name);
            return parameter == null || parameter.StorageType != StorageType.String ? "" : (parameter.AsString() ?? "").Trim();
        }

        // ============================================================ deciding

        private void Decide(Document doc, List<Entry> entries)
        {
            I2rRules rules = I2rRules.Load();
            Note("your rules: " + rules.MineCount + " from " + I2rRules.UserFile());
            foreach (string problem in rules.Problems) Note("YOUR RULE NOT READ: " + problem);

            NoteAccepted(doc);
            ElementId generic = new ElementId(BuiltInCategory.OST_GenericModel);
            var targets = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
            foreach (Entry entry in entries)
            {
                bool isGeneric = entry.Before == generic;
                if (isGeneric) result.GenericBefore++;
                if (isGeneric && Stray(doc, entry))
                {
                    strays.Add(entry);
                    entry.Decision = new I2rDecision { Why = "only lines, with no name or number from the IFC" };
                    continue;
                }
                entry.Decision = rules.Decide(entry.Facts, isGeneric);
                if (entry.Decision.Guessed) CheckSize(doc, entry);
                string name = entry.Decision.Target;
                if (name.Length == 0) continue;
                if (!targets.TryGetValue(name, out Category category))
                {
                    category = FindCategory(doc, name);
                    if (category == null) Note("CATEGORY NOT USABLE: \"" + name + "\" is not in this model, or cannot hold an imported shape");
                    targets[name] = category;
                }
                if (category == null) entry.Error = "category " + name + " cannot be used";
                else if (category.Id != entry.Before)
                {
                    entry.Target = category;
                    entry.TargetName = category.Name;
                }
            }
            result.Elements = entries.Count;
            result.Unresolved = entries.Count(e => e.Decision.Unresolved);
            Note("to move: " + entries.Count(e => e.Target != null) + ", no rule for: " + result.Unresolved);
        }

        /// <summary>The app offers what is on this list, so it is always what Revit really takes.</summary>
        private void NoteAccepted(Document doc)
        {
            try
            {
                var names = new List<string>();
                foreach (Category one in doc.Settings.Categories)
                {
                    string own = ((BuiltInCategory)one.Id.Value).ToString();
                    if (one.CategoryType == CategoryType.Model && own.StartsWith("OST_", StringComparison.Ordinal) && DirectShape.IsValidCategoryId(one.Id, doc)) names.Add(one.Name + "=" + own);
                }
                names.Sort(StringComparer.OrdinalIgnoreCase);
                Note("categories this Revit lets an imported shape be in: " + names.Count + ": " + string.Join("; ", names));
                if (names.Count > 0) System.IO.File.WriteAllLines(I2rMap.AcceptedFile(System.IO.Path.GetDirectoryName(I2rMap.UserFile()), doc.Application.VersionNumber), names);
            }
            catch (Exception error) { Note("the categories could not be noted: " + error.Message); }
        }

        private readonly List<Entry> strays = new List<Entry>();

        /// <summary>Where an element has lines beside its solids, Revit makes a second shape of some of them that nothing in the file answers to.</summary>
        private bool Stray(Document doc, Entry entry)
        {
            if (model == null || entry.Facts.Element != null || entry.Facts.Class.Length > 0) return false;
            var shape = new List<GeometryObject>();
            Flatten(doc.GetElement(entry.Id).get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine }), shape);
            bool lines = shape.Count > 0 && shape.All(one => one is Curve);
            Note("a shape with no IFC number, id " + entry.Id.Value.ToString(Inv) + ": " + (shape.Count == 0 ? "nothing in it" : string.Join(", ", shape.GroupBy(one => one.GetType().Name).Select(g => g.Key + " x" + g.Count()))) + (lines ? "" : ", kept"));
            return lines;
        }

        // Big things by their nature. A "COLUMN" the size of a hand is a fixing that was given the name of what it is cast into.
        private static readonly HashSet<string> Big = new HashSet<string> { "OST_Walls", "OST_Floors", "OST_Columns", "OST_StructuralColumns", "OST_StructuralFraming",
                                                                             "OST_StructuralFoundation", "OST_Roofs", "OST_Stairs", "OST_Ramps" };
        private const double Small = 0.3 / 0.3048;

        private static void CheckSize(Document doc, Entry entry)
        {
            if (!Big.Contains(entry.Decision.Target)) return;
            BoundingBoxXYZ box = doc.GetElement(entry.Id).get_BoundingBox(null);
            if (box == null) return;
            XYZ size = box.Max - box.Min;
            if (Math.Max(size.X, Math.Max(size.Y, size.Z)) >= Small) return;
            entry.Decision = new I2rDecision { Target = "OST_StructConnections", Why = "worked out: under 300 mm every way, so a fixing and not " + I2rMap.Label(entry.Decision.Target) };
        }

        /// <summary>The next best where a Revit does not let an imported shape be in a category.</summary>
        private static readonly Dictionary<string, string> NextBest = new Dictionary<string, string>
        {
            { "OST_StructConnections", "OST_StructuralFraming" }, { "OST_StructuralStiffener", "OST_StructuralFraming" }, { "OST_CurtainWallPanels", "OST_Walls" },
            { "OST_CurtainWallMullions", "OST_StructuralFraming" }, { "OST_StairsRailing", "OST_Stairs" },
            { "OST_StructuralTruss", "OST_StructuralFraming" }, { "OST_StructuralFramingSystem", "OST_StructuralFraming" }, { "OST_BridgeFraming", "OST_StructuralFraming" },
            { "OST_MEPAncillaryFraming", "OST_StructuralFraming" }, { "OST_StructuralTendons", "OST_Rebar" }, { "OST_Coupler", "OST_Rebar" }, { "OST_AreaRein", "OST_Rebar" },
            { "OST_PathRein", "OST_Rebar" }, { "OST_FabricAreas", "OST_Rebar" }, { "OST_FabricReinforcement", "OST_Rebar" }, { "OST_CurtaSystem", "OST_CurtainWallPanels" },
            { "OST_BridgeDecks", "OST_Floors" }, { "OST_Toposolid", "OST_Topography" }, { "OST_DuctInsulations", "OST_DuctCurves" }, { "OST_DuctLinings", "OST_DuctCurves" },
            { "OST_PipeInsulations", "OST_PipeCurves" }, { "OST_FabricationDuctwork", "OST_DuctCurves" }, { "OST_FabricationPipework", "OST_PipeCurves" },
            { "OST_FabricationContainment", "OST_CableTray" }, { "OST_PlumbingEquipment", "OST_MechanicalEquipment" },
        };

        /// <summary>Takes out what only repeats other elements. A heading goes only when Revit has a shape for every part under it.</summary>
        private void LeaveOut(Document doc, List<Entry> entries)
        {
            try
            {
                List<Entry> headings = entries.Where(e => I2rRules.IsHeading(e.Facts.Element)).ToList();
                List<Entry> holes = entries.Where(e => I2rRules.IsVoid(e.Facts.Element == null ? e.Facts.Class : e.Facts.Element.Class)).ToList();
                result.Headings = headings.Count + strays.Count;
                result.Holes = holes.Count;
                var keep = new HashSet<I2rElement>();
                var shapes = new HashSet<I2rElement>(entries.Where(e => e.Facts.Element != null && e.Facts.Element.Shape && doc.GetElement(e.Id).get_BoundingBox(null) != null).Select(e => e.Facts.Element));
                if (model != null)
                    foreach (I2rElement part in model.Elements.Where(part => !shapes.Contains(part)))
                        for (I2rElement above = part.Above; above != null && keep.Add(above); above = above.Above) { }
                int needed = headings.Count(e => keep.Contains(e.Facts.Element));
                var going = new List<Entry>();
                if (options.DropHeadings) going.AddRange(headings.Where(e => !keep.Contains(e.Facts.Element)));
                if (options.DropHeadings) going.AddRange(strays);
                if (options.DropHoles) going.AddRange(holes);
                Note("stray lines " + strays.Count + ", headings " + headings.Count + " (" + needed + " kept because Revit shows no shape for something under them), holes " + holes.Count + ", leaving out " + going.Count);
                if (going.Count == 0) return;
                using (var transaction = new Transaction(doc, "RevoBIM: IFC headings and holes"))
                {
                    transaction.Start();
                    var ids = new HashSet<ElementId>(going.Select(e => e.Id));
                    // Their types can go with them; another element never may.
                    var known = new HashSet<ElementId>(entries.Select(e => e.Id));
                    int others = doc.Delete(ids).Count(id => !ids.Contains(id) && known.Contains(id));
                    if (others > 0)
                    {
                        transaction.RollBack();
                        Note("NOTHING WAS LEFT OUT: Revit would have taken " + others + " other elements with them");
                        return;
                    }
                    if (transaction.Commit() != TransactionStatus.Committed) { Note("NOTHING WAS LEFT OUT: Revit undid it"); return; }
                }
                foreach (Entry entry in going) entry.Dropped = true;
                result.Dropped = going.Count;
                result.Headings = headings.Count(e => !e.Dropped) + strays.Count(e => !e.Dropped);
                result.Holes = holes.Count(e => !e.Dropped);
            }
            catch (Exception error) { Note("HEADINGS AND HOLES COULD NOT BE LEFT OUT: " + error); }
        }

        private static Category FindCategory(Document doc, string name)
        {
            Category category = Usable(doc, name);
            return category == null && NextBest.TryGetValue(name, out string next) ? Usable(doc, next) : category;
        }

        private static Category Usable(Document doc, string name)
        {
            Category category = null;
            try
            {
                if (name.StartsWith("OST_", StringComparison.OrdinalIgnoreCase))
                {
                    if (Enum.TryParse(name, true, out BuiltInCategory id)) category = Category.GetCategory(doc, id);
                }
                else
                {
                    foreach (Category one in doc.Settings.Categories)
                        if (string.Equals(one.Name, name, StringComparison.OrdinalIgnoreCase)) { category = one; break; }
                }
                return category != null && DirectShape.IsValidCategoryId(category.Id, doc) ? category : null;
            }
            catch (Exception) { return null; }
        }

        // ============================================================ moving

        private void Recategorise(Document doc, List<Entry> entries)
        {
            List<Entry> moving = entries.Where(e => e.Target != null).ToList();
            if (moving.Count == 0) return;
            foreach (Entry entry in moving) entry.Values = Values(doc.GetElement(entry.Id));
            Note("values noted on the elements to move: " + moving.Sum(e => e.Values.Count));

            BindParameters(doc, moving);
            MethodInfo update = UpdateMethod();

            using (var transaction = new Transaction(doc, "RevoBIM: IFC categories"))
            {
                transaction.Start();
                int refused = 0;
                if (update != null)
                {
                    foreach (Entry entry in moving)
                    {
                        try { update.Invoke(null, new object[] { doc.GetElement(entry.Id), entry.Target.Id }); }
                        catch (Exception error)
                        {
                            refused++;
                            entry.Error = (error.InnerException ?? error).Message;
                        }
                    }
                    doc.Regenerate();
                }
                foreach (Entry entry in moving) entry.Moved = InTarget(doc, entry);
                int direct = moving.Count(e => e.Moved);
                Note("changed in place: " + direct + " of " + moving.Count + ", refused: " + refused);

                // No such function (Revit 2023), or it did not take: the same shape made again in the right category.
                int remade = 0;
                foreach (Entry entry in moving.Where(e => !e.Moved))
                {
                    try
                    {
                        Remake(doc, entry);
                        entry.Error = "";
                        remade++;
                    }
                    catch (Exception error) { entry.Error = (entry.Error.Length > 0 ? entry.Error + " / " : "") + "remake: " + error.Message; }
                }
                if (remade > 0)
                {
                    doc.Regenerate();
                    foreach (Entry entry in moving.Where(e => !e.Moved)) entry.Moved = InTarget(doc, entry);
                }
                Note("made again in the new category: " + remade);

                int restored = 0;
                foreach (Entry entry in moving.Where(e => e.Moved)) restored += Restore(doc.GetElement(entry.Id), entry);
                Note("values put back: " + restored + ", lost: " + result.ValuesLost);

                if (transaction.Commit() != TransactionStatus.Committed)
                {
                    foreach (Entry entry in moving)
                    {
                        entry.Moved = false;
                        entry.Error = "Revit undid the change";
                    }
                    Note("THE CATEGORY CHANGES WERE ROLLED BACK BY REVIT");
                }
            }
            result.Moved = moving.Count(e => e.Moved);
            result.Failed = moving.Count - result.Moved;

            // A type keeps the category it was made in, which is worth knowing before schedules by type are relied on.
            int mismatch = 0;
            foreach (Entry entry in moving.Where(e => e.Moved))
            {
                Element type = doc.GetElement(doc.GetElement(entry.Id).GetTypeId());
                if (type != null && type.Category != null && type.Category.Id != entry.Target.Id) mismatch++;
            }
            Note("moved elements whose type is still in another category: " + mismatch);
        }

        private static bool InTarget(Document doc, Entry entry)
        {
            Element element = doc.GetElement(entry.Id);
            return element != null && element.Category != null && element.Category.Id == entry.Target.Id;
        }

        /// <summary>ImporterIFCUtils.UpdateDirectShapeCategory(DirectShape, ElementId), Revit 2024 on. Looked up, so Revit 2023 runs without it.</summary>
        private MethodInfo UpdateMethod()
        {
            try
            {
                Assembly library = I2rImport.Library("RevitAPIIFC");
                Type utils = library.GetType("Autodesk.Revit.DB.IFC.ImporterIFCUtils");
                MethodInfo method = utils == null ? null : utils.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(m =>
                {
                    ParameterInfo[] p = m.GetParameters();
                    return m.Name == "UpdateDirectShapeCategory" && p.Length == 2 &&
                           p[0].ParameterType.IsAssignableFrom(typeof(DirectShape)) && p[1].ParameterType == typeof(ElementId);
                });
                Note("recategorise function: " + (method == null ? "not in this Revit" : method.ToString()));
                return method;
            }
            catch (Exception error)
            {
                Note("recategorise function could not be reached: " + error.Message);
                return null;
            }
        }

        private static void Remake(Document doc, Entry entry)
        {
            var old = (DirectShape)doc.GetElement(entry.Id);
            var shape = new List<GeometryObject>();
            Flatten(old.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine }), shape);
            if (shape.Count == 0) throw new InvalidOperationException("it has no geometry to copy");
            DirectShape made = DirectShape.CreateElement(doc, entry.Target.Id);
            try
            {
                made.ApplicationId = old.ApplicationId;
                made.ApplicationDataId = old.ApplicationDataId;
                made.SetShape(shape);
                try { made.Name = old.Name; }
                catch (Exception) { }
                doc.Delete(old.Id);
                entry.Id = made.Id;
            }
            catch (Exception)
            {
                doc.Delete(made.Id);
                throw;
            }
        }

        private static void Flatten(GeometryElement geometry, List<GeometryObject> into)
        {
            if (geometry == null) return;
            foreach (GeometryObject one in geometry)
            {
                if (one is GeometryInstance instance) Flatten(instance.GetInstanceGeometry(), into);
                else if (one is Solid solid) { if (solid.Faces.Size > 0) into.Add(solid); }
                else if (one is Mesh || one is Curve) into.Add(one);
            }
        }

        // ============================================================ parameter values

        private static List<Value> Values(Element element)
        {
            var values = new List<Value>();
            foreach (Parameter parameter in element.Parameters)
            {
                if (parameter.IsReadOnly || !parameter.HasValue) continue;
                object content = Content(parameter);
                if (content == null || (content as string) == "") continue;
                values.Add(new Value { Definition = parameter.Definition, Name = parameter.Definition.Name, Id = parameter.Id, Content = content });
            }
            return values;
        }

        private static object Content(Parameter parameter)
        {
            switch (parameter.StorageType)
            {
                case StorageType.String: return parameter.AsString();
                case StorageType.Integer: return parameter.AsInteger();
                case StorageType.Double: return parameter.AsDouble();
                default: return null;
            }
        }

        /// <summary>The importer gives a parameter only to the categories it met, so the new ones are added or the IFC data would go.</summary>
        private void BindParameters(Document doc, List<Entry> moving)
        {
            var needed = new Dictionary<ElementId, Dictionary<ElementId, Category>>();
            foreach (Entry entry in moving)
                foreach (Value value in entry.Values)
                {
                    if (value.Id.Value < 0) continue; // Revit's own
                    if (!needed.TryGetValue(value.Id, out var categories)) needed[value.Id] = categories = new Dictionary<ElementId, Category>();
                    categories[entry.Target.Id] = entry.Target;
                }

            var found = new List<KeyValuePair<InternalDefinition, ElementBinding>>();
            DefinitionBindingMapIterator iterator = doc.ParameterBindings.ForwardIterator();
            while (iterator.MoveNext())
            {
                if (iterator.Key is InternalDefinition definition && needed.ContainsKey(definition.Id) && iterator.Current is InstanceBinding binding)
                    found.Add(new KeyValuePair<InternalDefinition, ElementBinding>(definition, binding));
            }

            int widened = 0, failed = 0;
            using (var transaction = new Transaction(doc, "RevoBIM: IFC parameters on the new categories"))
            {
                transaction.Start();
                foreach (var pair in found)
                {
                    bool changed = false;
                    foreach (Category category in needed[pair.Key.Id].Values)
                        if (category.AllowsBoundParameters && !pair.Value.Categories.Contains(category)) changed |= pair.Value.Categories.Insert(category);
                    if (!changed) continue;
                    try
                    {
#if REVIT2023
                        bool ok = doc.ParameterBindings.ReInsert(pair.Key, pair.Value, pair.Key.ParameterGroup);
#else
                        bool ok = doc.ParameterBindings.ReInsert(pair.Key, pair.Value, pair.Key.GetGroupTypeId());
#endif
                        if (ok) widened++; else failed++;
                    }
                    catch (Exception) { failed++; }
                }
                transaction.Commit();
            }
            Note("parameters in use: " + needed.Count + ", given to the new categories: " + widened + ", could not be: " + failed);
        }

        private int Restore(Element element, Entry entry)
        {
            int restored = 0;
            foreach (Value value in entry.Values)
            {
                Parameter parameter = null;
                try { parameter = element.get_Parameter(value.Definition); }
                catch (Exception) { }
                if (parameter == null) { result.ValuesLost++; continue; }
                if (parameter.HasValue && Equals(Content(parameter), value.Content)) continue;
                bool ok = false;
                try
                {
                    if (!parameter.IsReadOnly)
                    {
                        if (value.Content is string text) ok = parameter.Set(text);
                        else if (value.Content is int whole) ok = parameter.Set(whole);
                        else if (value.Content is double number) ok = parameter.Set(number);
                    }
                }
                catch (Exception) { }
                if (ok) restored++; else result.ValuesLost++;
            }
            return restored;
        }

        // ============================================================ finishing

        private void Add3DView(Document doc)
        {
            try
            {
                if (new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>().Any(v => !v.IsTemplate)) return;
                ViewFamilyType type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                    .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
                if (type == null) return;
                using (var transaction = new Transaction(doc, "RevoBIM: 3D view"))
                {
                    transaction.Start();
                    View3D.CreateIsometric(doc, type.Id);
                    transaction.Commit();
                }
            }
            catch (Exception error) { Note("no 3D view could be added: " + error.Message); }
        }

        /// <summary>The model is saved, so trouble here only costs the app its ready-made 3D review.</summary>
        private void Review(Document doc)
        {
            if (scene.Length == 0) return;
            Stage("Preparing the 3D review", I2rStatus.Reviewing);
            try { I2rReview.Make(doc, result.RvtPath, scene, (done, all) => Progress(I2rStatus.Reviewing, all == 0 ? total : (int)((long)total * done / all), total), Note); }
            catch (Exception error) { Note("THE 3D REVIEW COULD NOT BE PREPARED: " + error); }
        }

        private void Save(Document doc)
        {
            var options = new SaveAsOptions { OverwriteExistingFile = true, MaximumBackups = 1, Compact = true };
            DateTime started = DateTime.UtcNow.AddSeconds(-5);
            doc.SaveAs(result.RvtPath, options);
            // Revit can answer its own "could not save" question without throwing.
            var file = new FileInfo(result.RvtPath);
            if (!file.Exists || file.LastWriteTimeUtc < started) throw new IOException("Revit did not write " + result.RvtPath);
            Note("saved: " + result.RvtPath + " (" + (file.Length / 1048576.0).ToString("0.0", Inv) + " MB)");
            ElementId generic = new ElementId(BuiltInCategory.OST_GenericModel);
            result.GenericAfter = new FilteredElementCollector(doc).OfClass(typeof(DirectShape)).Count(e => e.Category != null && e.Category.Id == generic);
        }

        // ============================================================ the report

        private string Header()
        {
            return ToolName + " " + Version + " | Revit " + uiapp.Application.VersionNumber + " build " + uiapp.Application.VersionBuild + "\r\n" +
                   RevoBuild.Info() + "\r\n" + DateTime.Now.ToString("yyyy-MM-dd HH:mm", Inv) + "\r\n";
        }

        private void WriteReport(List<Entry> entries)
        {
            var text = new StringBuilder(Header());
            if (result.Error != null)
            {
                text.AppendLine().AppendLine("NOT CONVERTED: " + result.Error.Message);
                entries = null; // stopped part way, so nothing in them is settled
            }
            if (entries != null)
            {
                foreach (Entry entry in entries) entry.AfterName = entry.Dropped ? "(left out)" : entry.Moved ? entry.TargetName : entry.BeforeName;

                text.AppendLine().AppendLine("SUMMARY");
                text.AppendLine("  Imported elements            " + result.Elements);
                text.AppendLine("  Generic Models before        " + result.GenericBefore);
                text.AppendLine("  Generic Models after         " + result.GenericAfter);
                text.AppendLine("    only headings of the tree  " + result.Headings);
                text.AppendLine("    only holes                 " + result.Holes);
                text.AppendLine("  Left out (headings, holes)   " + result.Dropped);
                text.AppendLine("  Moved to another category    " + result.Moved);
                text.AppendLine("  Could not be moved           " + result.Failed);
                text.AppendLine("  Still generic, no rule       " + result.Unresolved);
                text.AppendLine("  Parameter values lost        " + result.ValuesLost);

                text.AppendLine().AppendLine("CATEGORIES (before -> after)");
                foreach (string name in entries.SelectMany(e => new[] { e.BeforeName, e.AfterName }).Distinct().OrderBy(n => n))
                    text.AppendLine("  " + name.PadRight(32) + entries.Count(e => e.BeforeName == name).ToString(Inv).PadLeft(8) + " -> " +
                                    entries.Count(e => e.AfterName == name).ToString(Inv).PadLeft(8));

                text.AppendLine().AppendLine("WHAT MOVED, AND WHY");
                foreach (var group in entries.Where(e => e.Moved).GroupBy(e => e.TargetName + "  <-  " + e.Decision.Why).OrderByDescending(g => g.Count()))
                    text.AppendLine("  " + group.Count().ToString(Inv).PadLeft(6) + "  " + group.Key + "   e.g. " + Label(group.First()));

                text.AppendLine().AppendLine("STILL GENERIC, NO RULE (match these in the RevoBIM IFC Converter, Inspect and match)");
                Groups(text, entries.Where(e => e.Decision.Unresolved && !e.Moved), e => e.Decision.Why);

                text.AppendLine().AppendLine("LEFT OUT, OR IN GENERIC MODELS ON PURPOSE");
                Groups(text, entries.Where(e => (e.Dropped || e.BeforeName == e.AfterName) && e.Decision.Target.Length == 0 && !e.Decision.Unresolved &&
                                                e.Decision.Why != "Revit's own mapping"), e => e.Decision.Why);

                text.AppendLine().AppendLine("COULD NOT BE MOVED");
                foreach (var group in entries.Where(e => e.Error.Length > 0 && !e.Moved).GroupBy(e => e.Error).OrderByDescending(g => g.Count()).Take(30))
                    text.AppendLine("  " + group.Count().ToString(Inv).PadLeft(6) + "  " + group.Key + "   e.g. " + Label(group.First()));
            }

            text.AppendLine().AppendLine("LOG").Append(notes);
            if (warnings.Count > 0)
            {
                text.AppendLine().AppendLine("REVIT'S WARNINGS");
                foreach (var pair in warnings.OrderByDescending(p => p.Value).Take(30)) text.AppendLine("  " + pair.Value.ToString(Inv).PadLeft(6) + "  " + pair.Key);
            }
            text.AppendLine();
            foreach (string line in debug) text.AppendLine(line);
            if (entries != null)
            {
                // Every value on a few elements, for seeing what a rule could go by.
                text.AppendLine().AppendLine("SAMPLES");
                foreach (Entry entry in entries.Where(e => e.Values != null && e.Moved).Take(2).Concat(entries.Where(e => e.Decision.Unresolved).Take(3)))
                {
                    text.AppendLine("  " + Label(entry) + "  [" + entry.BeforeName + " -> " + entry.AfterName + "]  class " + entry.Facts.Class +
                                    ", type " + entry.Facts.TypeName + " (" + entry.Facts.TypeClass + "), object type " + entry.Facts.ObjectType +
                                    ", system " + entry.Facts.System + ", layer " + entry.Facts.Layer + ", material " + entry.Facts.Material +
                                    ", tree " + (entry.Facts.Element == null ? "not found" : string.Join(" < ", entry.Facts.Element.Tree())));
                    if (entry.Values != null)
                        foreach (Value value in entry.Values.Take(60))
                            text.AppendLine("      " + value.Name + " = " + Convert.ToString(value.Content, Inv));
                }
            }
            try { File.WriteAllText(result.ReportPath, text.ToString(), new UTF8Encoding(true)); }
            catch (Exception)
            {
                result.ReportPath = Path.Combine(RevoBuild.DataDir(), "ifc_to_revit_report.txt");
                try
                {
                    Directory.CreateDirectory(RevoBuild.DataDir());
                    File.WriteAllText(result.ReportPath, text.ToString(), new UTF8Encoding(true));
                }
                catch (Exception) { result.ReportPath = ""; }
            }
        }

        private static void Groups(StringBuilder text, IEnumerable<Entry> entries, Func<Entry, string> why)
        {
            var groups = entries.GroupBy(e => (e.Facts.Class.Length > 0 ? e.Facts.Class : "(no class)") + " | " + Stem(e.Facts.Name) +
                                              (e.Facts.System.Length > 0 ? " | system " + e.Facts.System : "") + "   - " + why(e))
                                .OrderByDescending(g => g.Count()).ToList();
            foreach (var group in groups.Take(80)) text.AppendLine("  " + group.Count().ToString(Inv).PadLeft(6) + "  " + group.Key);
            if (groups.Count > 80) text.AppendLine("  and " + (groups.Count - 80) + " more kinds");
        }

        /// <summary>A name without the element number Revit's exporter puts on the end, so the same thing groups together.</summary>
        private static string Stem(string name)
        {
            int colon = name.LastIndexOf(':');
            return colon > 0 && name.Substring(colon + 1).Trim().All(char.IsDigit) ? name.Substring(0, colon) : name;
        }

        private static string Label(Entry entry) { return "\"" + entry.Facts.Name + "\" (id " + entry.Id.Value.ToString(Inv) + ")"; }
    }
}
