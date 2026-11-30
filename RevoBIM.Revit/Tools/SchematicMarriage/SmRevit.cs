using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace RevoBIM.Tools.SchematicMarriage
{
    /// <summary>
    /// Schematic Marriage - everything that touches the Revit document (port of sm_revit.py).
    ///
    /// The database lives IN the model, in Extensible Storage: one DataStorage element per marriage and one per template,
    /// all carrying the same schema (Kind + Data text). One element per record rather than one big element, because on a
    /// workshared ACC model two people adding marriages at once would otherwise fight over borrowing a single element.
    /// The schema GUID is the pyRevit one, so marriages made by either version are the same records.
    ///
    /// Only called from inside the ExternalEvent handler (or the launching command), so every write is in API context.
    /// </summary>
    public static class SmRevit
    {
        public static readonly Guid SchemaGuid = new Guid("6ecae81b-a7d7-4a19-b519-2ce6515d1ec1");
        public const string SchemaName = "RevoBIMSchematicMarriage";
        public const string FieldKind = "Kind";
        public const string FieldData = "Data";
        public const int Chunk = 25;

        // ------------------------------------------------------------------ version-safe helpers

        public static long IdValue(ElementId id)
        {
            if (id == null) return 0;
            try
            {
                return id.Value;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        public static string IdText(ElementId id)
        {
            return IdValue(id).ToString(CultureInfo.InvariantCulture);
        }

        public static string ElemName(Element e)
        {
            if (e == null) return "";
            try
            {
                return e.Name ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static Element ByUid(Document doc, string uid)
        {
            if (string.IsNullOrEmpty(uid)) return null;
            try
            {
                Element e = doc.GetElement(uid);
                if (e != null && e.IsValidObject) return e;
            }
            catch (Exception)
            {
            }
            return null;
        }

        private sealed class WarningSwallower : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                try
                {
                    foreach (FailureMessageAccessor f in accessor.GetFailureMessages().ToList())
                        if (f.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(f);
                }
                catch (Exception)
                {
                }
                return FailureProcessingResult.Continue;
            }
        }

        private static void Quiet(Transaction t)
        {
            try
            {
                FailureHandlingOptions opts = t.GetFailureHandlingOptions();
                opts.SetFailuresPreprocessor(new WarningSwallower());
                t.SetFailureHandlingOptions(opts);
            }
            catch (Exception)
            {
            }
        }

        private static Transaction Start(Document doc, string name)
        {
            var t = new Transaction(doc, name);
            Quiet(t);
            t.Start();
            return t;
        }

        // ------------------------------------------------------------------ describing elements

        public sealed class ElementDesc
        {
            public string Uid = "", Eid = "", CatId = "", CatName = "", Label = "", View = "", How = "";
        }

        public static string FamilyType(Document doc, Element e)
        {
            try
            {
                var fi = e as FamilyInstance;
                if (fi != null && fi.Symbol != null) return fi.Symbol.Family.Name + " : " + ElemName(fi.Symbol);
            }
            catch (Exception)
            {
            }
            try
            {
                ElementId tid = e.GetTypeId();
                if (IdValue(tid) > 0)
                {
                    Element t = doc.GetElement(tid);
                    string fam = "";
                    try
                    {
                        var et = t as ElementType;
                        if (et != null) fam = et.FamilyName ?? "";
                    }
                    catch (Exception)
                    {
                    }
                    if (fam.Length > 0) return fam + " : " + ElemName(t);
                    return ElemName(t);
                }
            }
            catch (Exception)
            {
            }
            return ElemName(e);
        }

        public static string OwnerViewName(Document doc, Element e)
        {
            try
            {
                ElementId vid = e.OwnerViewId;
                if (IdValue(vid) > 0) return ElemName(doc.GetElement(vid));
            }
            catch (Exception)
            {
            }
            return "";
        }

        /// <summary>Used by both pick cards and table rows.</summary>
        public static ElementDesc Describe(Document doc, Element e)
        {
            Category cat = null;
            try
            {
                cat = e.Category;
            }
            catch (Exception)
            {
            }
            return new ElementDesc
            {
                Uid = e.UniqueId ?? "",
                Eid = IdText(e.Id),
                CatId = cat != null ? IdText(cat.Id) : "",
                CatName = cat != null ? cat.Name : "(no category)",
                Label = FamilyType(doc, e),
                View = OwnerViewName(doc, e),
            };
        }

        /// <summary>Fill the runtime labels on each marriage; flag missing elements.</summary>
        public static void Resolve(Document doc, IEnumerable<Marriage> marriages)
        {
            foreach (Marriage m in marriages)
            {
                Element s = ByUid(doc, m.SrcUid);
                Element t = ByUid(doc, m.TgtUid);
                m.SrcMissing = s == null;
                m.TgtMissing = t == null;
                if (s != null)
                {
                    ElementDesc d = Describe(doc, s);
                    m.SrcLabel = d.Label;
                    m.SrcEid = d.Eid;
                    m.SrcView = d.View;
                }
                else
                {
                    m.SrcLabel = "(deleted from the model)";
                    m.SrcEid = "";
                    m.SrcView = "";
                }
                if (t != null)
                {
                    ElementDesc d = Describe(doc, t);
                    m.TgtLabel = d.Label;
                    m.TgtEid = d.Eid;
                    m.TgtView = d.View;
                }
                else
                {
                    m.TgtLabel = "(deleted from the model)";
                    m.TgtEid = "";
                    m.TgtView = "";
                }
            }
        }

        // ------------------------------------------------------------------ the database - Extensible Storage

        public static Schema GetSchema(bool create)
        {
            Schema schema = Schema.Lookup(SchemaGuid);
            if (schema != null || !create) return schema;
            var b = new SchemaBuilder(SchemaGuid);
            b.SetSchemaName(SchemaName);
            b.SetReadAccessLevel(AccessLevel.Public);
            b.SetWriteAccessLevel(AccessLevel.Public);
            try
            {
                b.SetDocumentation("RevoBIM Schematic Marriage records (marriages and parameter push templates).");
            }
            catch (Exception)
            {
            }
            b.AddSimpleField(FieldKind, typeof(string));
            b.AddSimpleField(FieldData, typeof(string));
            return b.Finish();
        }

        private static List<DataStorage> Storages(Document doc, Schema schema)
        {
            try
            {
                return new FilteredElementCollector(doc).OfClass(typeof(DataStorage))
                    .WherePasses(new ExtensibleStorageFilter(schema.GUID)).Cast<DataStorage>().ToList();
            }
            catch (Exception)
            {
                return new FilteredElementCollector(doc).OfClass(typeof(DataStorage)).Cast<DataStorage>().ToList();
            }
        }

        /// <summary>Empty lists when the model has none yet.</summary>
        public static void ReadAll(Document doc, out List<Marriage> marriages, out List<Template> templates)
        {
            marriages = new List<Marriage>();
            templates = new List<Template>();
            Schema schema = GetSchema(false);
            if (schema == null) return;
            Field fKind = schema.GetField(FieldKind);
            Field fData = schema.GetField(FieldData);
            foreach (DataStorage ds in Storages(doc, schema))
            {
                try
                {
                    Entity ent = ds.GetEntity(schema);
                    if (ent == null || !ent.IsValid()) continue;
                    string kind = ent.Get<string>(fKind) ?? "";
                    string data = ent.Get<string>(fData) ?? "";
                    if (kind == SmStore.KindMarriage)
                    {
                        Marriage m = Marriage.FromText(data);
                        m.StorageId = ds.Id;
                        marriages.Add(m);
                    }
                    else if (kind == SmStore.KindTemplate)
                    {
                        Template t = Template.FromText(data);
                        t.StorageId = ds.Id;
                        templates.Add(t);
                    }
                }
                catch (Exception)
                {
                }
            }
            marriages = marriages.OrderBy(m => m.Created ?? "", StringComparer.Ordinal).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
            templates = templates.OrderBy(t => t.Name, SmStore.Natural).ToList();
        }

        private static void WriteEntity(DataStorage ds, Schema schema, string kind, string text)
        {
            var ent = new Entity(schema);
            ent.Set<string>(schema.GetField(FieldKind), kind ?? "");
            ent.Set<string>(schema.GetField(FieldData), text ?? "");
            ds.SetEntity(ent);
        }

        private static string ReadBack(Document doc, ElementId storageId, Schema schema)
        {
            var ds = doc.GetElement(storageId) as DataStorage;
            if (ds == null) return null;
            Entity ent = ds.GetEntity(schema);
            if (ent == null || !ent.IsValid()) return null;
            return ent.Get<string>(schema.GetField(FieldData)) ?? "";
        }

        /// <summary>Held values and refused {value: owner}. Not workshared: all held.</summary>
        public static Dictionary<long, string> Borrow(Document doc, ICollection<ElementId> ids)
        {
            var refused = new Dictionary<long, string>();
            if (ids == null || ids.Count == 0 || !doc.IsWorkshared) return refused;
            var held = new HashSet<long>();
            try
            {
                foreach (ElementId got in WorksharingUtils.CheckoutElements(doc, ids)) held.Add(IdValue(got));
            }
            catch (Exception)
            {
            }
            foreach (ElementId i in ids)
            {
                long v = IdValue(i);
                if (held.Contains(v)) continue;
                string owner = "";
                try
                {
                    owner = WorksharingUtils.GetWorksharingTooltipInfo(doc, i).Owner ?? "";
                }
                catch (Exception)
                {
                }
                refused[v] = owner.Length > 0 ? owner : "another user";
            }
            return refused;
        }

        public sealed class SaveReport
        {
            public readonly List<ISmRecord> Done = new List<ISmRecord>();
            public readonly List<KeyValuePair<ISmRecord, string>> Failed = new List<KeyValuePair<ISmRecord, string>>();

            public bool IsDone(ISmRecord r)
            {
                return Done.Contains(r);
            }

            public string FirstReason
            {
                get { return Failed.Count > 0 ? Failed[0].Value : "unknown"; }
            }
        }

        /// <summary>One transaction for a batch of record changes.</summary>
        public static SaveReport SaveRecords(Document doc, string label, IList<ISmRecord> creates = null, IList<ISmRecord> updates = null,
                                             IList<ISmRecord> deletes = null)
        {
            creates = creates ?? new List<ISmRecord>();
            updates = updates ?? new List<ISmRecord>();
            deletes = deletes ?? new List<ISmRecord>();
            var report = new SaveReport();
            Schema schema = GetSchema(true);

            var existing = updates.Concat(deletes).Where(o => o.StorageId != null).Select(o => o.StorageId).ToList();
            Dictionary<long, string> refused = Borrow(doc, existing);
            var liveUpdates = new List<ISmRecord>();
            var liveDeletes = new List<ISmRecord>();
            foreach (ISmRecord o in updates)
            {
                if (o.StorageId != null && refused.ContainsKey(IdValue(o.StorageId)))
                    report.Failed.Add(new KeyValuePair<ISmRecord, string>(o, "held by " + refused[IdValue(o.StorageId)]));
                else liveUpdates.Add(o);
            }
            foreach (ISmRecord o in deletes)
            {
                if (o.StorageId != null && refused.ContainsKey(IdValue(o.StorageId)))
                    report.Failed.Add(new KeyValuePair<ISmRecord, string>(o, "held by " + refused[IdValue(o.StorageId)]));
                else liveDeletes.Add(o);
            }

            var pending = new List<ISmRecord>();
            TransactionStatus status;
            using (Transaction t = Start(doc, "Schematic Marriage - " + label))
            {
                try
                {
                    foreach (ISmRecord obj in creates)
                    {
                        try
                        {
                            DataStorage ds = DataStorage.Create(doc);
                            WriteEntity(ds, schema, obj.Kind, obj.ToText());
                            obj.StorageId = ds.Id;
                            pending.Add(obj);
                        }
                        catch (Exception ex)
                        {
                            report.Failed.Add(new KeyValuePair<ISmRecord, string>(obj, "could not create: " + ex.Message));
                        }
                    }
                    foreach (ISmRecord obj in liveUpdates)
                    {
                        try
                        {
                            var ds = obj.StorageId != null ? doc.GetElement(obj.StorageId) as DataStorage : null;
                            if (ds == null)
                            {
                                ds = DataStorage.Create(doc);
                                obj.StorageId = ds.Id;
                            }
                            WriteEntity(ds, schema, obj.Kind, obj.ToText());
                            pending.Add(obj);
                        }
                        catch (Exception ex)
                        {
                            report.Failed.Add(new KeyValuePair<ISmRecord, string>(obj, "could not update: " + ex.Message));
                        }
                    }
                    foreach (ISmRecord obj in liveDeletes)
                    {
                        try
                        {
                            if (obj.StorageId != null && doc.GetElement(obj.StorageId) != null) doc.Delete(obj.StorageId);
                            pending.Add(obj);
                        }
                        catch (Exception ex)
                        {
                            report.Failed.Add(new KeyValuePair<ISmRecord, string>(obj, "could not delete: " + ex.Message));
                        }
                    }
                    status = t.Commit();
                }
                catch (Exception ex)
                {
                    try
                    {
                        if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    foreach (ISmRecord obj in pending) report.Failed.Add(new KeyValuePair<ISmRecord, string>(obj, "rolled back: " + ex.Message));
                    return report;
                }
            }

            if (status != TransactionStatus.Committed)
            {
                foreach (ISmRecord obj in pending) report.Failed.Add(new KeyValuePair<ISmRecord, string>(obj, "Revit did not commit (" + status + ")"));
                return report;
            }

            // a void call is not evidence - read every write back
            foreach (ISmRecord obj in pending)
            {
                if (liveDeletes.Contains(obj))
                {
                    if (obj.StorageId != null && doc.GetElement(obj.StorageId) != null)
                        report.Failed.Add(new KeyValuePair<ISmRecord, string>(obj, "still in the model after delete"));
                    else
                    {
                        obj.StorageId = null;
                        report.Done.Add(obj);
                    }
                    continue;
                }
                string back = ReadBack(doc, obj.StorageId, schema);
                if (back == obj.ToText())
                {
                    var m = obj as Marriage;
                    if (m != null) m.AppliedTid = m.TemplateId;     // now what the model holds
                    report.Done.Add(obj);
                }
                else report.Failed.Add(new KeyValuePair<ISmRecord, string>(obj, "did not read back"));
            }
            return report;
        }

        // ------------------------------------------------------------------ picking

        private sealed class AnyCategorised : ISelectionFilter
        {
            public bool AllowElement(Element e)
            {
                try
                {
                    return e.Category != null;
                }
                catch (Exception)
                {
                    return false;
                }
            }

            public bool AllowReference(Reference reference, XYZ position)
            {
                return false;
            }
        }

        public sealed class PickCancelled : Exception
        {
        }

        /// <summary>
        /// A single pre-selected element counts as the pick (then the selection is cleared, so the next pick does not
        /// reuse it). Otherwise one PickObject - the click completes it, Escape cancels.
        /// </summary>
        public static Element PickElement(UIDocument uidoc, string prompt, out string how)
        {
            Document doc = uidoc.Document;
            List<ElementId> ids;
            try
            {
                ids = uidoc.Selection.GetElementIds().ToList();
            }
            catch (Exception)
            {
                ids = new List<ElementId>();
            }
            if (ids.Count == 1)
            {
                Element e = doc.GetElement(ids[0]);
                if (e != null && e.Category != null)
                {
                    try
                    {
                        uidoc.Selection.SetElementIds(new List<ElementId>());
                    }
                    catch (Exception)
                    {
                    }
                    how = "selection";
                    return e;
                }
            }
            Reference r;
            try
            {
                r = uidoc.Selection.PickObject(ObjectType.Element, new AnyCategorised(), prompt);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                throw new PickCancelled();
            }
            how = "pick";
            return doc.GetElement(r.ElementId);
        }

        /// <summary>Select it and bring it into view. A detail item opens its own view. Returns missing, view or shown.</summary>
        public static string ShowElement(UIDocument uidoc, string uid)
        {
            Document doc = uidoc.Document;
            Element e = ByUid(doc, uid);
            if (e == null) return "missing";
            try
            {
                uidoc.Selection.SetElementIds(new List<ElementId> { e.Id });
            }
            catch (Exception)
            {
            }
            try
            {
                ElementId owner = e.OwnerViewId;
                if (IdValue(owner) > 0 && IdValue(owner) != IdValue(uidoc.ActiveView.Id))
                {
                    uidoc.RequestViewChange(doc.GetElement(owner) as View);
                    return "view";
                }
            }
            catch (Exception)
            {
            }
            try
            {
                uidoc.ShowElements(e.Id);
            }
            catch (Exception)
            {
            }
            return "shown";
        }

        // ------------------------------------------------------------------ categories and parameters (for the template editor)

        public static Category CategoryByValue(Document doc, string value)
        {
            foreach (Category cat in doc.Settings.Categories)
            {
                try
                {
                    if (IdText(cat.Id) == value) return cat;
                }
                catch (Exception)
                {
                }
            }
            // sub-categories are not in the top level; a built-in category id can still be looked up directly
            try
            {
                long v;
                if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v < 0)
                    return Category.GetCategory(doc, Helpers.RevitCompat.Id(v));
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static void Tick(Action<int, int> progress, int done, int total, int every)
        {
            if (progress != null && (done % every == 0 || done == total))
            {
                try
                {
                    progress(done, total);
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>
        /// The categories the template editor offers: MEP plus the two schematic targets. Looked up by name at call time -
        /// a name missing on an older release is simply skipped. Order here is the order of the groups.
        /// </summary>
        public static readonly KeyValuePair<string, string[]>[] CategoryGroups =
        {
            new KeyValuePair<string, string[]>("Mechanical", new[]
            {
                "OST_DuctCurves", "OST_DuctFitting", "OST_DuctAccessory", "OST_DuctTerminal",
                "OST_FlexDuctCurves", "OST_DuctInsulations", "OST_DuctLinings", "OST_PlaceHolderDucts",
                "OST_MechanicalEquipment", "OST_MechanicalControlDevices", "OST_MEPSpaces",
                "OST_FabricationDuctwork", "OST_FabricationHangers",
            }),
            new KeyValuePair<string, string[]>("Plumbing", new[]
            {
                "OST_PipeCurves", "OST_PipeFitting", "OST_PipeAccessory", "OST_FlexPipeCurves",
                "OST_PipeInsulations", "OST_PlaceHolderPipes", "OST_PlumbingFixtures",
                "OST_PlumbingEquipment", "OST_Sprinklers", "OST_FireProtection", "OST_FabricationPipework",
            }),
            new KeyValuePair<string, string[]>("Electrical", new[]
            {
                "OST_CableTray", "OST_CableTrayFitting", "OST_CableTrayRun", "OST_Conduit",
                "OST_ConduitFitting", "OST_ConduitRun", "OST_ElectricalEquipment", "OST_ElectricalFixtures",
                "OST_LightingFixtures", "OST_LightingDevices", "OST_CommunicationDevices", "OST_DataDevices",
                "OST_FireAlarmDevices", "OST_NurseCallDevices", "OST_SecurityDevices", "OST_TelephoneDevices",
                "OST_AudioVisualDevices", "OST_ElectricalCircuit", "OST_Wire", "OST_FabricationContainment",
            }),
            new KeyValuePair<string, string[]>("Schematic", new[] { "OST_DetailComponents", "OST_GenericAnnotation" }),
        };

        /// <summary>One category the template editor offers: id, name, element count, group.</summary>
        public sealed class CategoryEntry
        {
            public string Id, Name, Group;
            public int Count;
        }

        /// <summary>
        /// The MEP categories plus Detail Items and Generic Annotations that have elements in the model. About 50 quick
        /// category counts instead of one per category in the model (400+).
        /// </summary>
        public static List<CategoryEntry> ListCategories(Document doc, Action<int, int> progress = null)
        {
            var cats = new List<KeyValuePair<Category, string>>();
            var seen = new HashSet<long>();
            foreach (var group in CategoryGroups)
            {
                foreach (string name in group.Value)
                {
                    BuiltInCategory bic;
                    if (!Enum.TryParse(name, false, out bic) || !Enum.IsDefined(typeof(BuiltInCategory), bic)) continue;
                    Category cat = null;
                    try
                    {
                        cat = doc.Settings.Categories.get_Item(bic);
                    }
                    catch (Exception)
                    {
                        cat = null;
                    }
                    if (cat == null) continue;
                    long key = IdValue(cat.Id);
                    if (!seen.Add(key)) continue;
                    cats.Add(new KeyValuePair<Category, string>(cat, group.Key));
                }
            }
            var outList = new List<CategoryEntry>();
            int total = cats.Count;
            for (int i = 0; i < cats.Count; i++)
            {
                Tick(progress, i + 1, total, 4);
                Category cat = cats[i].Key;
                try
                {
                    int n = new FilteredElementCollector(doc).OfCategoryId(cat.Id).WhereElementIsNotElementType().GetElementCount();
                    if (n > 0) outList.Add(new CategoryEntry { Id = IdText(cat.Id), Name = cat.Name, Count = n, Group = cats[i].Value });
                }
                catch (Exception)
                {
                }
            }
            var order = new Dictionary<string, int>();
            for (int k = 0; k < CategoryGroups.Length; k++) order[CategoryGroups[k].Key] = k;
            return outList.OrderBy(c => order.ContainsKey(c.Group) ? order[c.Group] : 99).ThenBy(c => c.Name, SmStore.Natural).ToList();
        }

        private static string StorageOf(Parameter p)
        {
            try
            {
                StorageType s = p.StorageType;
                return s == StorageType.None ? "" : s.ToString();
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>A parameter the editor lists: name, instance or type, storage, writable, shared.</summary>
        public sealed class ParamDef
        {
            public string Name, Scope, Storage;
            public bool Writable, Shared;
        }

        /// <summary>Parameters seen on up to `limit` elements of the category and their types, sorted by name.</summary>
        public static List<ParamDef> DiscoverParams(Document doc, string catValue, int limit = 80, int typeLimit = 25, Action<int, int> progress = null)
        {
            Category cat = CategoryByValue(doc, catValue);
            if (cat == null) return new List<ParamDef>();
            var found = new Dictionary<string, ParamDef>();

            Action<Parameter, string> add = (p, scope) =>
            {
                string name;
                try
                {
                    name = p.Definition.Name;
                }
                catch (Exception)
                {
                    return;
                }
                string storage = StorageOf(p);
                if (string.IsNullOrEmpty(name) || storage.Length == 0) return;
                string key = name + "\u0001" + scope;
                ParamDef info;
                if (!found.TryGetValue(key, out info))
                {
                    info = new ParamDef { Name = name, Scope = scope, Storage = storage };
                    found[key] = info;
                }
                try
                {
                    if (!p.IsReadOnly) info.Writable = true;
                }
                catch (Exception)
                {
                }
                try
                {
                    if (p.IsShared) info.Shared = true;
                }
                catch (Exception)
                {
                }
            };

            var seenTypes = new HashSet<long>();
            int n = 0;
            foreach (Element e in new FilteredElementCollector(doc).OfCategoryId(cat.Id).WhereElementIsNotElementType())
            {
                n++;
                if (n > limit) break;
                Tick(progress, n, limit, 4);
                try
                {
                    foreach (Parameter p in e.Parameters) add(p, "instance");
                }
                catch (Exception)
                {
                }
                try
                {
                    ElementId tid = e.GetTypeId();
                    long tv = IdValue(tid);
                    if (tv > 0 && !seenTypes.Contains(tv) && seenTypes.Count < typeLimit)
                    {
                        seenTypes.Add(tv);
                        Element t = doc.GetElement(tid);
                        foreach (Parameter p in t.Parameters) add(p, "type");
                    }
                }
                catch (Exception)
                {
                }
            }
            Tick(progress, limit, limit, 1);
            return found.Values.OrderBy(d => d.Name, SmStore.Natural).ThenBy(d => d.Scope, StringComparer.Ordinal).ToList();
        }

        // ------------------------------------------------------------------ reading and writing parameter values

        /// <summary>Instance first unless scope says type. scope null = either.</summary>
        public static Parameter FindParam(Document doc, Element e, string name, string scope, out string foundScope)
        {
            foundScope = "";
            if (e == null || string.IsNullOrEmpty(name)) return null;
            if (scope != "type")
            {
                try
                {
                    Parameter p = e.LookupParameter(name);
                    if (p != null)
                    {
                        foundScope = "instance";
                        return p;
                    }
                }
                catch (Exception)
                {
                }
            }
            if (scope != "instance")
            {
                try
                {
                    ElementId tid = e.GetTypeId();
                    if (IdValue(tid) > 0)
                    {
                        Element t = doc.GetElement(tid);
                        Parameter p = t != null ? t.LookupParameter(name) : null;
                        if (p != null)
                        {
                            foundScope = "type";
                            return p;
                        }
                    }
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        public static ParamInfo ReadParam(Document doc, Parameter p)
        {
            var info = new ParamInfo { Storage = StorageOf(p) };
            string s = info.Storage;
            try
            {
                info.VString = p.AsValueString();
            }
            catch (Exception)
            {
            }
            try
            {
                if (s == SmStore.SString)
                {
                    string text = p.AsString();
                    info.Text = text;
                    info.HasValue = !string.IsNullOrEmpty(text);
                }
                else if (s == SmStore.SDouble)
                {
                    info.Raw = p.AsDouble();
                    info.HasValue = p.HasValue;
                }
                else if (s == SmStore.SInt)
                {
                    info.Raw = (long)p.AsInteger();
                    info.HasValue = p.HasValue;
                }
                else if (s == SmStore.SId)
                {
                    ElementId eid = p.AsElementId();
                    long raw = IdValue(eid);
                    info.Raw = raw;
                    info.HasValue = raw != -1;
                    if (raw > 0) info.Name = ElemName(doc.GetElement(eid));
                    if (string.IsNullOrEmpty(info.Name)) info.Name = info.VString ?? "";
                }
            }
            catch (Exception)
            {
            }
            return info;
        }

        /// <summary>How a value reads in Revit, for the report.</summary>
        private static string Shown(ParamInfo info)
        {
            if (info.Storage == SmStore.SString) return info.Text ?? "";
            if (info.Storage == SmStore.SId) return info.Name ?? "";
            if (!string.IsNullOrEmpty(info.VString)) return info.VString;
            return info.Raw == null ? "None" : SmStore.NumberText(info.Raw);
        }

        private static string PayloadText(object payload)
        {
            if (payload == null) return "None";
            if (payload is string) return (string)payload;
            return SmStore.NumberText(payload);
        }

        private static string ValueText(string action, object payload, Parameter srcParam)
        {
            if (action == SmStore.AId)
            {
                try
                {
                    return IdText(srcParam.AsElementId());
                }
                catch (Exception)
                {
                    return "";
                }
            }
            return PayloadText(payload);
        }

        private static bool Apply(Parameter p, string action, object payload, Parameter srcParam)
        {
            if (action == SmStore.AString) return p.Set(Convert.ToString(payload, CultureInfo.InvariantCulture) ?? "");
            if (action == SmStore.ADouble) return p.Set(Convert.ToDouble(payload, CultureInfo.InvariantCulture));
            if (action == SmStore.AInt) return p.Set((int)Convert.ToInt64(payload, CultureInfo.InvariantCulture));
            if (action == SmStore.AVString) return p.SetValueString(Convert.ToString(payload, CultureInfo.InvariantCulture) ?? "");
            if (action == SmStore.AId) return p.Set(srcParam.AsElementId());
            return false;
        }

        private static bool Verify(Document doc, Parameter p, string action, object payload, Parameter srcParam, bool returned)
        {
            ParamInfo now = ReadParam(doc, p);
            try
            {
                if (action == SmStore.AString) return (now.Text ?? "") == (Convert.ToString(payload, CultureInfo.InvariantCulture) ?? "");
                if (action == SmStore.ADouble)
                    return now.Raw != null && Math.Abs(Convert.ToDouble(now.Raw, CultureInfo.InvariantCulture) - Convert.ToDouble(payload, CultureInfo.InvariantCulture)) < 1e-9;
                if (action == SmStore.AInt)
                    return now.Raw != null && Convert.ToInt64(now.Raw, CultureInfo.InvariantCulture) == Convert.ToInt64(payload, CultureInfo.InvariantCulture);
                if (action == SmStore.AVString) return returned && now.HasValue;
                if (action == SmStore.AId) return now.Raw != null && Convert.ToInt64(now.Raw, CultureInfo.InvariantCulture) == IdValue(srcParam.AsElementId());
            }
            catch (Exception)
            {
            }
            return false;
        }

        private static bool SameId(Parameter p, Parameter srcParam)
        {
            try
            {
                return IdValue(p.AsElementId()) == IdValue(srcParam.AsElementId());
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>A numbered line for the report: which marriage and why.</summary>
        public sealed class Note
        {
            public int No;
            public string Text;

            public Note(int no, string text)
            {
                No = no;
                Text = text;
            }
        }

        public sealed class PushReport
        {
            public int Marriages, Writes, Unchanged;
            public readonly List<Note> Failed = new List<Note>();
            public readonly List<Note> Skipped = new List<Note>();
            public readonly List<Note> Empty = new List<Note>();
            public readonly List<Note> Conflicts = new List<Note>();
            public readonly List<Note> Refused = new List<Note>();
            public string Timing = "";
        }

        private sealed class Write
        {
            public int No;
            public ElementId Owner;
            public string Scope, Name, Action, SrcUid, SrcName, Text, Was;
            public object Payload;
            public int? Clash;
            public string Refused;

            public bool Live
            {
                get { return Clash == null && Refused == null; }
            }
        }

        private sealed class Plan
        {
            public int No;
            public Marriage M;
            public List<Write> Writes;
            public List<string> Notes;
            public int Same;
        }

        /// <summary>Let WPF repaint. Only ever called BETWEEN transactions.</summary>
        public static void DoEvents()
        {
            try
            {
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Update Data. Plans every write first (no transaction), skips writes that would change nothing, borrows only what
        /// is left, then writes in chunks of CHUNK marriages per transaction inside one TransactionGroup - one undo.
        /// Every write is read back before it is counted.
        /// </summary>
        public static PushReport Push(Document doc, IList<Marriage> marriages, Dictionary<string, Template> templatesById,
                                      Action<int, int> progress, List<string> log)
        {
            var clock = Stopwatch.StartNew();
            log = log ?? new List<string>();
            var rep = new PushReport();
            var details = new Dictionary<int, List<string>>();

            // ---- plan
            var plans = new List<Plan>();
            var flat = new List<Write>();
            for (int idx = 0; idx < marriages.Count; idx++)
            {
                int no = idx + 1;
                Marriage m = marriages[idx];
                if (string.IsNullOrEmpty(m.TemplateId)) continue;
                Template tpl;
                if (!templatesById.TryGetValue(m.TemplateId, out tpl) || tpl == null)
                {
                    m.Status = "Template missing";
                    m.StatusKind = "bad";
                    rep.Failed.Add(new Note(no, "its template no longer exists"));
                    continue;
                }
                Element src = ByUid(doc, m.SrcUid);
                Element tgt = ByUid(doc, m.TgtUid);
                if (src == null || tgt == null)
                {
                    m.Status = src == null ? "Source missing" : "Target missing";
                    m.StatusKind = "bad";
                    rep.Failed.Add(new Note(no, m.Status.ToLowerInvariant()));
                    continue;
                }
                rep.Marriages++;
                var writes = new List<Write>();
                var notes = new List<string>();
                int same = 0;
                List<string> lines;
                if (!details.TryGetValue(no, out lines))
                {
                    lines = new List<string> { "   template \"" + tpl.Name + "\"" };
                    details[no] = lines;
                }
                foreach (Mapping mp in tpl.Mappings)
                {
                    string ss;
                    Parameter sp = FindParam(doc, src, mp.SrcName, null, out ss);
                    if (sp == null)
                    {
                        notes.Add("source has no \"" + mp.SrcName + "\"");
                        continue;
                    }
                    string tscope;
                    Parameter tp = FindParam(doc, tgt, mp.TgtName, mp.TgtScope, out tscope);
                    if (tp == null)
                    {
                        notes.Add("target has no \"" + mp.TgtName + "\"");
                        continue;
                    }
                    try
                    {
                        if (tp.IsReadOnly)
                        {
                            notes.Add("\"" + mp.TgtName + "\" is read-only on the target");
                            continue;
                        }
                    }
                    catch (Exception)
                    {
                    }
                    ParamInfo sinfo = ReadParam(doc, sp);
                    ParamInfo tinfo = ReadParam(doc, tp);
                    string nowText = Shown(tinfo);
                    object payload;
                    string note;
                    string action = SmStore.PlanValue(sinfo, StorageOf(tp), tpl.ClearEmpty, out payload, out note);
                    if (action == SmStore.ASkip)
                    {
                        if (!sinfo.HasValue)
                        {
                            // an empty source is left alone on purpose - information, not a fault
                            rep.Empty.Add(new Note(no, mp.SrcName));
                            lines.Add("   " + mp.SrcName + " > " + mp.TgtName + ": source empty, target left as \"" + nowText + "\"");
                        }
                        else
                        {
                            notes.Add(mp.SrcName + ": " + note);
                            lines.Add("   " + mp.SrcName + " > " + mp.TgtName + ": SKIPPED - " + note);
                        }
                        continue;
                    }
                    if (action == SmStore.AId)
                    {
                        if (SameId(tp, sp))
                        {
                            same++;
                            lines.Add("   " + mp.SrcName + " > " + mp.TgtName + ": already \"" + nowText + "\"");
                            continue;
                        }
                    }
                    else if (SmStore.AlreadyEqual(action, payload, tinfo))
                    {
                        same++;
                        lines.Add("   " + mp.SrcName + " > " + mp.TgtName + ": already \"" + nowText + "\"");
                        continue;
                    }
                    var w = new Write
                    {
                        No = no,
                        Owner = tscope == "instance" ? tgt.Id : tgt.GetTypeId(),
                        Scope = tscope,
                        Name = mp.TgtName,
                        Action = action,
                        Payload = payload,
                        SrcUid = m.SrcUid,
                        SrcName = mp.SrcName,
                    };
                    w.Text = ValueText(action, payload, sp);
                    w.Was = nowText;
                    string shownNew = action == SmStore.AId ? (string.IsNullOrEmpty(sinfo.Name) ? w.Text : sinfo.Name) : w.Text;
                    lines.Add("   " + mp.SrcName + " > " + mp.TgtName + " (" + tscope + "): \"" + nowText + "\" -> \"" + shownNew + "\"");
                    writes.Add(w);
                    flat.Add(w);
                }
                rep.Unchanged += same;
                foreach (string n in notes) rep.Skipped.Add(new Note(no, n));
                plans.Add(new Plan { No = no, M = m, Writes = writes, Notes = notes, Same = same });
            }
            double tPlan = clock.Elapsed.TotalMilliseconds;

            // ---- one value per target parameter
            Dictionary<int, int> clashes = SmStore.FindConflicts(flat.Select(w => new SmStore.PlannedWrite
            {
                Owner = IdValue(w.Owner), Name = w.Name, Value = w.Text, No = w.No,
            }).ToList());
            foreach (int i in clashes.Keys.OrderBy(k => k))
            {
                Write w = flat[i];
                w.Clash = clashes[i];
                rep.Conflicts.Add(new Note(w.No, "\"" + w.Name + "\" already gets a different value from marriage " +
                                                 clashes[i].ToString(CultureInfo.InvariantCulture) + " (shared type parameter?) - left alone"));
            }

            // ---- borrow only what will change
            double tBorrow0 = clock.Elapsed.TotalMilliseconds;
            var owners = new Dictionary<long, ElementId>();
            foreach (Write w in flat)
                if (w.Clash == null) owners[IdValue(w.Owner)] = w.Owner;
            Dictionary<long, string> refused = Borrow(doc, owners.Values.ToList());
            foreach (Write w in flat)
            {
                string who;
                if (w.Clash == null && refused.TryGetValue(IdValue(w.Owner), out who))
                {
                    w.Refused = who;
                    rep.Refused.Add(new Note(w.No, "\"" + w.Name + "\" not written - element held by " + who));
                }
            }
            double tBorrow = clock.Elapsed.TotalMilliseconds;

            // ---- write
            List<Plan> todo = plans.Where(p => p.Writes.Any(w => w.Live)).ToList();
            int total = todo.Count;
            int doneCount = 0;
            var results = new Dictionary<int, KeyValuePair<int, List<string>>>();
            using (var tg = new TransactionGroup(doc, "Schematic Marriage - Update Data"))
            {
                if (total > 0) tg.Start();      // nothing to change: no empty undo step in Revit
                try
                {
                    for (int start = 0; start < total; start += Chunk)
                    {
                        List<Plan> chunk = todo.Skip(start).Take(Chunk).ToList();
                        var chunkWritten = new List<int>();
                        using (Transaction t = Start(doc, "Schematic Marriage - push"))
                        {
                            try
                            {
                                foreach (Plan plan in chunk)
                                {
                                    int okN = 0;
                                    var bad = new List<string>();
                                    Element srcEl = ByUid(doc, plan.M.SrcUid);      // once per marriage, not per write
                                    foreach (Write w in plan.Writes)
                                    {
                                        if (!w.Live) continue;
                                        try
                                        {
                                            Element owner = doc.GetElement(w.Owner);
                                            Parameter p = owner != null ? owner.LookupParameter(w.Name) : null;
                                            Parameter sp = null;
                                            if (w.Action == SmStore.AId)          // only an element reference needs the source param
                                            {
                                                string s2;
                                                sp = FindParam(doc, srcEl, w.SrcName, null, out s2);
                                            }
                                            if (p == null)
                                            {
                                                bad.Add("\"" + w.Name + "\" not found at write time");
                                                continue;
                                            }
                                            bool returned = Apply(p, w.Action, w.Payload, sp);
                                            Parameter p2 = owner.LookupParameter(w.Name);
                                            if (Verify(doc, p2, w.Action, w.Payload, sp, returned)) okN++;
                                            else bad.Add("\"" + w.Name + "\" did not take \"" + w.Text + "\"");
                                        }
                                        catch (Exception ex)
                                        {
                                            bad.Add("\"" + w.Name + "\": " + ex.Message);
                                        }
                                    }
                                    results[plan.No] = new KeyValuePair<int, List<string>>(okN, bad);
                                    chunkWritten.Add(plan.No);
                                }
                                TransactionStatus status = t.Commit();
                                if (status != TransactionStatus.Committed)
                                    foreach (int no in chunkWritten)
                                        results[no] = new KeyValuePair<int, List<string>>(0, new List<string> { "Revit did not commit (" + status + ")" });
                            }
                            catch (Exception ex)
                            {
                                try
                                {
                                    if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                                }
                                catch (Exception)
                                {
                                }
                                foreach (int no in chunkWritten)
                                    results[no] = new KeyValuePair<int, List<string>>(0, new List<string> { "rolled back: " + ex.Message });
                            }
                        }
                        doneCount += chunk.Count;
                        if (progress != null)
                        {
                            try
                            {
                                progress(doneCount, total);
                            }
                            catch (Exception)
                            {
                            }
                        }
                    }
                    if (total > 0) tg.Assimilate();
                }
                catch (Exception ex)
                {
                    try
                    {
                        if (tg.HasStarted() && !tg.HasEnded()) tg.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    log.Add("TransactionGroup rolled back: " + ex.Message);
                    rep.Failed.Add(new Note(0, "the whole update was rolled back: " + ex.Message));
                    return rep;
                }
            }
            double tWrite = clock.Elapsed.TotalMilliseconds;

            // ---- status per marriage
            string stamp = SmStore.NowText();
            stamp = stamp.Substring(stamp.Length - 5);
            var emptyBy = new Dictionary<int, int>();
            foreach (Note e in rep.Empty)
            {
                int c;
                emptyBy.TryGetValue(e.No, out c);
                emptyBy[e.No] = c + 1;
            }
            foreach (Plan plan in plans)
            {
                KeyValuePair<int, List<string>> res;
                if (!results.TryGetValue(plan.No, out res)) res = new KeyValuePair<int, List<string>>(0, new List<string>());
                int okN = res.Key;
                List<string> bad = res.Value;
                rep.Writes += okN;
                foreach (string b in bad) rep.Failed.Add(new Note(plan.No, b));
                int extra = plan.Writes.Count(w => !w.Live);
                int empty;
                emptyBy.TryGetValue(plan.No, out empty);
                string tail = (empty > 0 ? ", " + empty.ToString(CultureInfo.InvariantCulture) + " source empty" : "") + "  " + stamp;
                Marriage m = plan.M;
                if (bad.Count > 0 || extra > 0)
                {
                    m.Status = okN + " written, " + (bad.Count + extra) + " need a look" + tail;
                    m.StatusKind = "bad";
                }
                else if (plan.Notes.Count > 0)
                {
                    m.Status = okN + " written, " + plan.Notes.Count + " skipped" + tail;
                    m.StatusKind = "warn";
                }
                else if (okN > 0)
                {
                    m.Status = okN + " written" + tail;
                    m.StatusKind = "ok";
                }
                else
                {
                    m.Status = (empty == 0 ? "Up to date" : "Up to date, " + empty + " source empty") + "  " + stamp;
                    m.StatusKind = "ok";
                }
                log.Add("#" + plan.No + "  " + m.SrcLabel + " [" + m.SrcEid + "]  ->  " + m.TgtLabel + " [" + m.TgtEid + "]   written " + okN +
                        ", already " + plan.Same + ", empty " + empty + ", skipped " + plan.Notes.Count + ", failed " + (bad.Count + extra));
                List<string> det;
                if (details.TryGetValue(plan.No, out det)) log.AddRange(det);
                foreach (string b in bad) log.Add("   FAILED: " + b);
            }
            int transactions = total > 0 ? (total + Chunk - 1) / Chunk : 0;
            rep.Timing = string.Format(CultureInfo.InvariantCulture, "plan {0:0} ms, borrow {1:0} ms, write {2:0} ms ({3} transaction(s)), total {4:0} ms",
                                       tPlan, tBorrow - tBorrow0, tWrite - tBorrow, transactions, tWrite);
            return rep;
        }

        // ------------------------------------------------------------------ magenta highlights - the tool's own "temporary" overrides
        // Revit has no temporary per-element override in the API, so the tool records what each element's override was in
        // that view before it paints it magenta, and puts exactly that back when the highlight is released (new pick, pick
        // cleared, marriage added, Clear Highlights, window closed). The registry is keyed (view, element) and each entry
        // carries the tags that hold it (src, tgt, view), so an element highlighted twice is only restored once nothing
        // holds it, and always to its ORIGINAL override.

        public sealed class HighlightRecord
        {
            public ElementId View, El;
            public OverrideGraphicSettings Prev;
            public readonly HashSet<string> Tags = new HashSet<string>();
        }

        private static string HlKey(ElementId view, ElementId el)
        {
            return IdText(view) + ":" + IdText(el);
        }

        private static ElementId SolidFillId(Document doc)
        {
            foreach (FillPatternElement fp in new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>())
            {
                try
                {
                    if (fp.GetFillPattern().IsSolidFill) return fp.Id;
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        public static OverrideGraphicSettings MagentaOverrides(Document doc)
        {
            var ogs = new OverrideGraphicSettings();
            var c = new Color(255, 0, 255);
            Action<Action> safe = a =>
            {
                try
                {
                    a();
                }
                catch (Exception)
                {
                }
            };
            safe(() => ogs.SetProjectionLineColor(c));
            safe(() => ogs.SetCutLineColor(c));
            safe(() => ogs.SetProjectionLineWeight(6));
            safe(() => ogs.SetCutLineWeight(6));
            safe(() => ogs.SetSurfaceForegroundPatternColor(c));
            safe(() => ogs.SetCutForegroundPatternColor(c));
            safe(() => ogs.SetSurfaceForegroundPatternVisible(true));
            safe(() => ogs.SetCutForegroundPatternVisible(true));
            ElementId solid = SolidFillId(doc);
            if (solid != null)
            {
                safe(() => ogs.SetSurfaceForegroundPatternId(solid));
                safe(() => ogs.SetCutForegroundPatternId(solid));
            }
            return ogs;
        }

        /// <summary>Paint elements magenta in view. Returns the count painted; problem says why not.</summary>
        public static int Highlight(Document doc, View view, IEnumerable<Element> elements, Dictionary<string, HighlightRecord> registry, string tag,
                                    out string problem)
        {
            problem = "";
            List<Element> list = elements.Where(e => e != null).ToList();
            if (view == null || list.Count == 0) return 0;
            Dictionary<long, string> refused = Borrow(doc, new List<ElementId> { view.Id });
            if (refused.Count > 0)
            {
                problem = "the view is held by " + refused.Values.First();
                return 0;
            }
            OverrideGraphicSettings ogs = MagentaOverrides(doc);
            int n = 0;
            // a highlight that did not commit leaves the registry as it was
            var touched = new List<Tuple<string, bool, bool>>();
            Action untouch = () =>
            {
                foreach (var tch in touched)
                {
                    if (tch.Item2) registry.Remove(tch.Item1);
                    else if (!tch.Item3 && registry.ContainsKey(tch.Item1)) registry[tch.Item1].Tags.Remove(tag);
                }
            };
            TransactionStatus status;
            using (Transaction t = Start(doc, "Schematic Marriage - highlight"))
            {
                try
                {
                    foreach (Element e in list)
                    {
                        string key = HlKey(view.Id, e.Id);
                        HighlightRecord rec;
                        registry.TryGetValue(key, out rec);
                        try
                        {
                            bool isNew = rec == null;
                            if (isNew) rec = new HighlightRecord { View = view.Id, El = e.Id, Prev = view.GetElementOverrides(e.Id) };
                            view.SetElementOverrides(e.Id, ogs);
                            bool had = rec.Tags.Contains(tag);
                            rec.Tags.Add(tag);
                            registry[key] = rec;
                            touched.Add(Tuple.Create(key, isNew, had));
                            n++;
                        }
                        catch (Exception ex)
                        {
                            problem = ex.Message;
                        }
                    }
                    status = t.Commit();
                }
                catch (Exception ex)
                {
                    try
                    {
                        if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    untouch();
                    problem = ex.Message;
                    return 0;
                }
            }
            if (status != TransactionStatus.Committed)
            {
                untouch();
                problem = "Revit did not commit the highlight";
                return 0;
            }
            return n;
        }

        /// <summary>Put back the overrides held by tag (every tag when null). Returns the count restored.</summary>
        public static int Release(Document doc, Dictionary<string, HighlightRecord> registry, string tag = null)
        {
            List<string> keys = registry.Where(kv => tag == null || kv.Value.Tags.Contains(tag)).Select(kv => kv.Key).ToList();
            if (keys.Count == 0) return 0;
            var restore = new List<string>();
            foreach (string k in keys)
            {
                HighlightRecord rec = registry[k];
                if (tag == null) rec.Tags.Clear();
                else rec.Tags.Remove(tag);
                if (rec.Tags.Count == 0) restore.Add(k);
            }
            if (restore.Count == 0) return 0;
            var views = new Dictionary<long, ElementId>();
            foreach (string k in restore) views[IdValue(registry[k].View)] = registry[k].View;
            Borrow(doc, views.Values.ToList());
            int n = 0;
            using (Transaction t = Start(doc, "Schematic Marriage - clear highlight"))
            {
                try
                {
                    foreach (string k in restore)
                    {
                        HighlightRecord rec = registry[k];
                        registry.Remove(k);
                        try
                        {
                            var v = doc.GetElement(rec.View) as View;
                            if (v != null && doc.GetElement(rec.El) != null)
                            {
                                v.SetElementOverrides(rec.El, rec.Prev);
                                n++;
                            }
                        }
                        catch (Exception)
                        {
                        }
                    }
                    t.Commit();
                }
                catch (Exception)
                {
                    try
                    {
                        if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return n;
        }

        /// <summary>The elements the view actually contains.</summary>
        public static List<Element> VisibleInView(Document doc, View view, IEnumerable<Element> elements)
        {
            HashSet<long> ids;
            try
            {
                ids = new HashSet<long>(new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElementIds().Select(IdValue));
            }
            catch (Exception)
            {
                return new List<Element>();
            }
            return elements.Where(e => e != null && ids.Contains(IdValue(e.Id))).ToList();
        }

        public static List<Element> MarriageElements(Document doc, IEnumerable<Marriage> marriages)
        {
            var outList = new List<Element>();
            var seen = new HashSet<long>();
            foreach (Marriage m in marriages)
            {
                foreach (string uid in new[] { m.SrcUid, m.TgtUid })
                {
                    Element e = ByUid(doc, uid);
                    if (e != null && seen.Add(IdValue(e.Id))) outList.Add(e);
                }
            }
            return outList;
        }

        public static bool IsModelElement(Element e)
        {
            try
            {
                return IdValue(e.OwnerViewId) <= 0;
            }
            catch (Exception)
            {
                return true;
            }
        }

        // ------------------------------------------------------------------ isolate in the default 3D view

        public const string Fallback3D = "Schematic Marriage 3D";

        /// <summary>
        /// The user's own default 3D ({3D - user} on a workshared model, {3D} otherwise), else the one this tool made
        /// earlier. Null when neither exists.
        /// </summary>
        public static View3D FindDefault3D(UIApplication uiapp, Document doc)
        {
            string user = "";
            try
            {
                user = uiapp.Application.Username ?? "";
            }
            catch (Exception)
            {
            }
            var found = new Dictionary<string, View3D>();
            foreach (View3D v in new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>())
            {
                try
                {
                    if (!v.IsTemplate) found[ElemName(v)] = v;
                }
                catch (Exception)
                {
                }
            }
            foreach (string name in new[] { "{3D - " + user + "}", "{3D}", Fallback3D })
            {
                View3D v;
                if (found.TryGetValue(name, out v)) return v;
            }
            return null;
        }

        private static View3D Create3D(Document doc)
        {
            ViewFamilyType vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
            View3D v = View3D.CreateIsometric(doc, vft.Id);
            try
            {
                v.Name = Fallback3D;      // braces are not allowed in names set through the API
            }
            catch (Exception)
            {
            }
            return v;
        }

        private static BoundingBoxXYZ UnionBox(IEnumerable<Element> elements, double margin)
        {
            double[] lo = null, hi = null;
            foreach (Element e in elements)
            {
                BoundingBoxXYZ bb = null;
                try
                {
                    bb = e.get_BoundingBox(null);
                }
                catch (Exception)
                {
                }
                if (bb == null) continue;
                if (lo == null)
                {
                    lo = new[] { bb.Min.X, bb.Min.Y, bb.Min.Z };
                    hi = new[] { bb.Max.X, bb.Max.Y, bb.Max.Z };
                }
                else
                {
                    lo = new[] { Math.Min(lo[0], bb.Min.X), Math.Min(lo[1], bb.Min.Y), Math.Min(lo[2], bb.Min.Z) };
                    hi = new[] { Math.Max(hi[0], bb.Max.X), Math.Max(hi[1], bb.Max.Y), Math.Max(hi[2], bb.Max.Z) };
                }
            }
            if (lo == null) return null;
            return new BoundingBoxXYZ
            {
                Min = new XYZ(lo[0] - margin, lo[1] - margin, lo[2] - margin),
                Max = new XYZ(hi[0] + margin, hi[1] + margin, hi[2] + margin),
            };
        }

        public sealed class IsolateResult
        {
            public string ViewName;
            public int Count, Skipped;
        }

        /// <summary>
        /// Open the default 3D, fit its section box round the model elements and temporarily isolate them (with the
        /// section box, so it stays visible). Detail items are left out (they only exist in their own view).
        /// </summary>
        public static IsolateResult IsolateIn3D(UIDocument uidoc, IList<Element> elements, double marginMm = 500.0)
        {
            Document doc = uidoc.Document;
            List<Element> model = elements.Where(e => e != null && IsModelElement(e)).ToList();
            int skipped = elements.Count(e => e != null) - model.Count;
            if (model.Count == 0) return new IsolateResult { ViewName = null, Count = 0, Skipped = skipped };
            View3D view = FindDefault3D(uidoc.Application, doc);
            if (view != null)
            {
                Dictionary<long, string> refused = Borrow(doc, new List<ElementId> { view.Id });
                if (refused.Count > 0) throw new InvalidOperationException("The default 3D view is held by " + refused.Values.First());
            }
            using (var tg = new TransactionGroup(doc, "Schematic Marriage - isolate in 3D"))
            {
                tg.Start();
                try
                {
                    if (view == null)
                    {
                        using (Transaction t0 = Start(doc, "Schematic Marriage - 3D view"))
                        {
                            view = Create3D(doc);
                            t0.Commit();
                        }
                    }
                    // reset unconditionally, in its own transaction, before isolating - a leftover isolate otherwise shows through
                    using (Transaction t1 = Start(doc, "Schematic Marriage - reset isolate"))
                    {
                        foreach (TemporaryViewMode mode in new[] { TemporaryViewMode.TemporaryHideIsolate, TemporaryViewMode.RevealHiddenElements })
                        {
                            try
                            {
                                view.DisableTemporaryViewMode(mode);
                            }
                            catch (Exception)
                            {
                            }
                        }
                        t1.Commit();
                    }
                    using (Transaction t2 = Start(doc, "Schematic Marriage - isolate"))
                    {
                        BoundingBoxXYZ box = UnionBox(model, marginMm / 304.8);
                        if (box != null)
                        {
                            try
                            {
                                view.SetSectionBox(box);
                                view.IsSectionBoxActive = true;
                            }
                            catch (Exception)
                            {
                            }
                        }
                        doc.Regenerate();
                        var ids = model.Select(e => e.Id).ToList();
                        try
                        {
                            foreach (ElementId d in view.GetDependentElements(new ElementCategoryFilter(BuiltInCategory.OST_SectionBox))) ids.Add(d);
                        }
                        catch (Exception)
                        {
                        }
                        view.IsolateElementsTemporary(ids);
                        t2.Commit();
                    }
                    tg.Assimilate();
                }
                catch (Exception)
                {
                    try
                    {
                        if (tg.HasStarted() && !tg.HasEnded()) tg.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    throw;
                }
            }
            try
            {
                uidoc.ActiveView = view;
            }
            catch (Exception)
            {
                uidoc.RequestViewChange(view);
            }
            try
            {
                foreach (UIView uv in uidoc.GetOpenUIViews())
                    if (IdValue(uv.ViewId) == IdValue(view.Id)) uv.ZoomToFit();
            }
            catch (Exception)
            {
            }
            return new IsolateResult { ViewName = ElemName(view), Count = model.Count, Skipped = skipped };
        }
    }
}
