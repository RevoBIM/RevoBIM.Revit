// Pro Sheets templates kept in the model (1.60.0).
//
// A template saved from the window lives on this computer only
// (%APPDATA%\RevoBIM\pro_sheets_profiles\<project>\). The project's own
// templates are stored in the model instead - Extensible Storage on one
// DataStorage element, the same way the Document Register's issue data is - so
// everyone who opens the model, from any local copy, gets the same list and the
// same default. On open the window copies them into the user's own list
// (Sync) and loads the project's default.
//
// Same text as a template bundle (PsConfig.BundleText), so what is stored can
// be read by eye in a snoop tool and a bundle file and the model never
// disagree on format.
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace RevoBIM.Tools.ProSheets
{
    public static class PsProjectTemplates
    {
        public const string SchemaGuid = "669d7ec5-5502-4eb7-8dcd-f89d382ee150";
        public const string SchemaName = "RevoBIMProSheetsTemplates";

        /// <summary>The key a local copy taken from the model carries, so a sync
        /// knows it may replace or remove it. A template saved by hand has no
        /// such key and is never touched by a sync.</summary>
        public const string SourceKey = "project.source";
        public const string SourceModel = "model";

        /// <summary>What the model holds: {name: values} and the default's name ("" for none).</summary>
        public class Stored
        {
            public Dictionary<string, Dictionary<string, string>> Templates =
                new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            public string Default = "";
            public string Stamp = "";
            public string Problem = "";
        }

        internal static Schema SchemaCore()
        {
            var found = Schema.Lookup(new Guid(SchemaGuid));
            if (found != null)
                return found;
            var builder = new SchemaBuilder(new Guid(SchemaGuid));
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.SetSchemaName(SchemaName);
            builder.SetDocumentation("RevoBIM Pro Sheets: the project's export templates and its default");
            builder.AddSimpleField("templates", typeof(string));
            builder.AddSimpleField("default", typeof(string));
            builder.AddSimpleField("stamp", typeof(string));
            return builder.Finish();
        }

        internal static DataStorage Store(Document doc, Schema schema)
        {
            try
            {
                foreach (var element in new FilteredElementCollector(doc).OfClass(typeof(DataStorage)))
                {
                    try
                    {
                        if (element.GetEntity(schema).IsValid())
                            return (DataStorage)element;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>The project's templates and default. Never throws: a model with
        /// none, or one that cannot be read, gives an empty list (and Problem).</summary>
        public static Stored Read(Document doc)
        {
            var result = new Stored();
            try
            {
                var schema = Schema.Lookup(new Guid(SchemaGuid));
                if (schema == null || doc == null)
                    return result;
                var element = Store(doc, schema);
                if (element == null)
                    return result;
                var entity = element.GetEntity(schema);
                result.Templates = PsConfig.ParseBundle(entity.Get<string>("templates") ?? "", "Project template");
                string chosen = entity.Get<string>("default") ?? "";
                result.Default = result.Templates.ContainsKey(chosen) ? chosen : "";
                result.Stamp = entity.Get<string>("stamp") ?? "";
            }
            catch (Exception err)
            {
                result.Problem = err.Message;
            }
            return result;
        }

        /// <summary>The staged changes from the Templates manager.</summary>
        public class Plan
        {
            public Dictionary<string, Dictionary<string, string>> Writes =
                new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            public List<string> Deletes = new List<string>();
            // null: leave the default as it is; "": no default.
            public string Default;

            public bool Empty => Writes.Count == 0 && Deletes.Count == 0 && Default == null;
        }

        /// <summary>The stored list with a plan played over it. Pure.</summary>
        public static Stored Applied(Stored now, Plan plan)
        {
            var result = new Stored { Default = now?.Default ?? "", Stamp = now?.Stamp ?? "" };
            if (now != null)
                foreach (var pair in now.Templates)
                    result.Templates[pair.Key] = pair.Value;
            foreach (string name in plan.Deletes)
                result.Templates.Remove(name);
            foreach (var pair in plan.Writes)
                result.Templates[pair.Key] = Clean(pair.Value);
            if (plan.Default != null)
                result.Default = plan.Default;
            if (!result.Templates.ContainsKey(result.Default ?? ""))
                result.Default = "";
            return result;
        }

        /// <summary>A template as the model keeps it: without the local copy's marker.</summary>
        public static Dictionary<string, string> Clean(IDictionary<string, string> values)
        {
            var copy = new Dictionary<string, string>(StringComparer.Ordinal);
            if (values != null)
                foreach (var pair in values)
                    if (pair.Key != SourceKey)
                        copy[pair.Key] = pair.Value ?? "";
            return copy;
        }

        /// <summary>The same settings, the local copy's marker aside.</summary>
        public static bool SameValues(IDictionary<string, string> a, IDictionary<string, string> b)
        {
            var left = Clean(a);
            var right = Clean(b);
            if (left.Count != right.Count)
                return false;
            foreach (var pair in left)
                if (!right.TryGetValue(pair.Key, out string other) || other != pair.Value)
                    return false;
            return true;
        }

        /// <summary>Write the plan into the model in one transaction. On Revit's
        /// thread. (ok, message) - a workshared model whose storage another user
        /// has borrowed fails here and is rolled back.</summary>
        public static (bool Ok, string Message) Write(Document doc, Plan plan, string user)
        {
            if (doc == null || plan == null || plan.Empty)
                return (true, "Nothing to write.");
            if (doc.IsReadOnly)
                return (false, "The model is read-only, so the project templates cannot be changed.");
            using (var transaction = new Transaction(doc, "RevoBIM - Pro Sheets project templates"))
            {
                try
                {
                    transaction.Start();
                }
                catch (Exception err)
                {
                    return (false, "The transaction would not start: " + err.Message);
                }
                try
                {
                    var result = Applied(Read(doc), plan);
                    var schema = SchemaCore();
                    Element element = Store(doc, schema) ?? DataStorage.Create(doc);
                    var entity = new Entity(schema);
                    entity.Set<string>("templates", PsConfig.BundleText(result.Templates));
                    entity.Set<string>("default", result.Default ?? "");
                    entity.Set<string>("stamp", string.Format("{0} {1:yyyy-MM-dd HH:mm}", user ?? "", DateTime.Now).Trim());
                    element.SetEntity(entity);
                    var status = transaction.Commit();
                    if (status != TransactionStatus.Committed)
                        return (false, "Revit did not commit the change (" + status + ").");
                    return (true, string.Format("{0} template{1} in the project{2}.", result.Templates.Count,
                                                result.Templates.Count == 1 ? "" : "s",
                                                result.Default.Length > 0 ? ", default \"" + result.Default + "\"" : ", no default"));
                }
                catch (Exception err)
                {
                    try
                    {
                        if (transaction.GetStatus() == TransactionStatus.Started)
                            transaction.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    return (false, "The project templates could not be written: " + err.Message +
                                   (doc.IsWorkshared ? " (in a workshared model another user may have the project " +
                                                       "templates borrowed - sync with central and try again)" : ""));
                }
            }
        }

        /// <summary>What a sync did, for the status line and the debug log.</summary>
        public class SyncResult
        {
            public List<string> Added = new List<string>();
            public List<string> Updated = new List<string>();
            public List<string> Removed = new List<string>();
            // A template saved on this computer under a project template's name,
            // with different settings: left alone.
            public List<string> Kept = new List<string>();
        }

        /// <summary>Bring the user's own list for this project in line with the model:
        /// a project template missing here is copied in, a copy taken earlier
        /// is refreshed or (once gone from the model) removed. A template saved
        /// by hand is never overwritten.</summary>
        public static SyncResult Sync(Document doc, Stored stored)
        {
            var result = new SyncResult();
            if (doc == null || stored == null)
                return result;
            var local = PsConfig.ProfileNames(doc);
            foreach (var pair in stored.Templates)
            {
                string name = pair.Key;
                var copy = Clean(pair.Value);
                copy[SourceKey] = SourceModel;
                if (!local.Contains(name))
                {
                    if (PsConfig.SaveProfile(doc, name, copy))
                        result.Added.Add(name);
                    continue;
                }
                var mine = PsConfig.ReadProfileRaw(doc, name);
                if (SameValues(mine, pair.Value))
                    continue;
                if (mine.TryGetValue(SourceKey, out string source) && source == SourceModel)
                {
                    if (PsConfig.SaveProfile(doc, name, copy))
                        result.Updated.Add(name);
                }
                else
                {
                    result.Kept.Add(name);
                }
            }
            foreach (string name in local)
            {
                if (stored.Templates.ContainsKey(name))
                    continue;
                var mine = PsConfig.ReadProfileRaw(doc, name);
                if (mine.TryGetValue(SourceKey, out string source) && source == SourceModel
                    && PsConfig.DeleteProfile(doc, name))
                    result.Removed.Add(name);
            }
            return result;
        }
    }
}
