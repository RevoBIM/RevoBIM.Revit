using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.TemplateBuilder
{
    /// <summary>
    /// The settings kept in the main file, as JSON on one DataStorage element, and the only two things ever written to the main
    /// file: those, and the version. Taken out of the copy, so that no project started from a master carries them.
    /// </summary>
    public static class TbStore
    {
        private static readonly Guid SchemaGuid = new Guid("b3d0f6c4-7a1e-4d58-9c27-61e8a4f3d9b2");
        private const string FieldData = "Data";

        private static Schema GetSchema(bool create)
        {
            Schema schema = Schema.Lookup(SchemaGuid);
            if (schema != null || !create) return schema;
            var builder = new SchemaBuilder(SchemaGuid);
            builder.SetSchemaName("RevoBIMTemplateBuilder");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.SetDocumentation("RevoBIM Project Template Builder: its settings.");
            builder.AddSimpleField(FieldData, typeof(string));
            return builder.Finish();
        }

        private static List<DataStorage> Storages(Document doc)
        {
            Schema schema = GetSchema(false);
            if (schema == null) return new List<DataStorage>();
            return new FilteredElementCollector(doc).OfClass(typeof(DataStorage)).WherePasses(new ExtensibleStorageFilter(schema.GUID)).Cast<DataStorage>().ToList();
        }

        public static string ReadText(Document doc)
        {
            foreach (DataStorage storage in Storages(doc))
            {
                Entity entity = storage.GetEntity(GetSchema(false));
                if (entity != null && entity.IsValid()) return entity.Get<string>(FieldData) ?? "";
            }
            return "";
        }

        public static void Write(Document doc, TbStoreData data)
        {
            Schema schema = GetSchema(true);
            using (Transaction transaction = RevoTransaction.Start(doc, "RevoBIM Template Builder settings", new RevoWarningsDeleted(TbLog.Add)))
            {
                DataStorage storage = Storages(doc).FirstOrDefault() ?? DataStorage.Create(doc);
                var entity = new Entity(schema);
                entity.Set(FieldData, TbJson.Write(data));
                storage.SetEntity(entity);
                transaction.CommitOrThrow();
            }
        }

        /// <summary>
        /// Takes Project Information and the settings for this user now, so that writing the version at the end cannot be refused.
        /// "" when they are ours, or who has them.
        /// </summary>
        public static string Borrow(Document doc)
        {
            if (!doc.IsWorkshared) return "";
            var wanted = new List<ElementId> { doc.ProjectInformation.Id };
            wanted.AddRange(Storages(doc).Select(s => s.Id));
            ICollection<ElementId> got = WorksharingUtils.CheckoutElements(doc, wanted);
            foreach (ElementId id in wanted)
            {
                if (!got.Contains(id))
                {
                    string owner = "";
                    WorksharingUtils.GetCheckoutStatus(doc, id, out owner);
                    return (id == doc.ProjectInformation.Id ? "Project Information" : "The settings") + " cannot be changed: " + (string.IsNullOrEmpty(owner) ? "someone else has it" : owner + " has it") + ". Ask them to sync and relinquish";
                }
                ModelUpdatesStatus updates = WorksharingUtils.GetModelUpdatesStatus(doc, id);
                if (updates == ModelUpdatesStatus.UpdatedInCentral || updates == ModelUpdatesStatus.DeletedInCentral) return "Someone has changed " + (id == doc.ProjectInformation.Id ? "Project Information" : "the settings") + " since you last synced. Sync first";
            }
            return "";
        }

        /// <summary>Writes one Project Information value. Needs an open transaction. Throws with the reason when Revit will not take it.</summary>
        public static void SetInfo(Document doc, string name, string value)
        {
            Parameter parameter = TbScan.InfoParameter(doc, name);
            if (parameter == null) throw new InvalidOperationException("There is no \"" + name + "\" in Project Information");
            if (parameter.IsReadOnly) throw new InvalidOperationException("\"" + name + "\" is read-only");
            bool taken;
            if (parameter.StorageType == StorageType.Integer)
            {
                int number;
                if (!int.TryParse(string.IsNullOrWhiteSpace(value) ? "0" : value, out number)) throw new InvalidOperationException("\"" + name + "\" only takes a whole number");
                taken = parameter.Set(number);
            }
            else taken = parameter.Set(value ?? "");
            if (!taken) throw new InvalidOperationException("Revit did not take the value for \"" + name + "\"");
        }

        /// <summary>The version, and the date and publisher when those are switched on. The same in the copy as in the main file.</summary>
        public static void WriteVersion(Document doc, TbSettings settings, string version, string user)
        {
            SetInfo(doc, settings.VersionParameter, version);
            if (settings.DateParameter.Length > 0) SetInfo(doc, settings.DateParameter, DateTime.Now.ToString("dd/MM/yyyy"));
            if (settings.PublisherParameter.Length > 0) SetInfo(doc, settings.PublisherParameter, user);
        }

        /// <summary>Takes the settings out altogether. Needs an open transaction.</summary>
        public static void Remove(Document doc)
        {
            List<ElementId> ids = Storages(doc).Select(s => s.Id).ToList();
            if (ids.Count > 0) doc.Delete(ids);
            Schema schema = GetSchema(false);
            if (schema != null) doc.EraseSchemaAndAllEntities(schema);
        }
    }
}
