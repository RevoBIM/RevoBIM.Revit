using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.TableGen
{
    /// <summary>
    /// The links live IN the model, in Extensible Storage: one DataStorage element per linked table, so the list travels
    /// with the project and anyone with the tool can update it. One element per link rather than one for the lot, because
    /// on a workshared model two people adding tables at once would otherwise fight over borrowing a single element.
    /// Writes are made inside the caller's transaction.
    /// </summary>
    public static class TgStore
    {
        public static readonly Guid SchemaGuid = new Guid("b7f1c9a4-3e52-4d86-9a0b-6c2f8e417d35");
        public const string SchemaName = "RevoBIMTableGen";
        public const string FieldData = "Data";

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
                b.SetDocumentation("RevoBIM Table Gen: an Excel range linked to a drafting view, legend or schedule.");
            }
            catch (Exception)
            {
            }
            b.AddSimpleField(FieldData, typeof(string));
            return b.Finish();
        }

        private static List<DataStorage> Storages(Document doc, Schema schema)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(DataStorage))
                .WherePasses(new ExtensibleStorageFilter(schema.GUID)).Cast<DataStorage>().ToList();
        }

        /// <summary>Cheap enough to ask on every document open: no schema in the session means no links anywhere.</summary>
        public static bool HasAny(Document doc)
        {
            try
            {
                Schema schema = GetSchema(false);
                return schema != null && Storages(doc, schema).Count > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static List<TgLink> ReadAll(Document doc)
        {
            var links = new List<TgLink>();
            Schema schema = GetSchema(false);
            if (schema == null) return links;
            Field data = schema.GetField(FieldData);
            foreach (DataStorage ds in Storages(doc, schema))
            {
                try
                {
                    Entity ent = ds.GetEntity(schema);
                    if (ent == null || !ent.IsValid()) continue;
                    TgLink link = TgLink.FromText(ent.Get<string>(data) ?? "");
                    if (link.Path.Length == 0 && link.ViewUid.Length == 0) continue;
                    link.StorageId = ds.Id.Value;
                    links.Add(link);
                }
                catch (Exception err)
                {
                    TgLog.Write("store: a record could not be read: " + err.Message);
                }
            }
            return links.OrderBy(l => l.ViewName, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Id, StringComparer.Ordinal).ToList();
        }

        /// <summary>Creates or rewrites the link's record. Needs an open transaction.</summary>
        public static void Write(Document doc, TgLink link)
        {
            Schema schema = GetSchema(true);
            DataStorage ds = link.StorageId >= 0 ? doc.GetElement(RevitCompat.Id(link.StorageId)) as DataStorage : null;
            if (ds == null)
            {
                ds = DataStorage.Create(doc);
                link.StorageId = ds.Id.Value;
                try
                {
                    ds.Name = "RevoBIM Table Gen " + link.Id;
                }
                catch (Exception)
                {
                }
            }
            var ent = new Entity(schema);
            ent.Set<string>(schema.GetField(FieldData), link.ToText());
            ds.SetEntity(ent);
        }

        /// <summary>Removes the link's record. Needs an open transaction.</summary>
        public static void Delete(Document doc, TgLink link)
        {
            if (link.StorageId < 0) return;
            ElementId id = RevitCompat.Id(link.StorageId);
            if (doc.GetElement(id) != null) doc.Delete(id);
            link.StorageId = -1;
        }
    }
}
