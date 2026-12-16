using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using RevoBIM.Tools.ProSheets;

namespace RevoBIM.Tools.IfcExport
{
    /// <summary>
    /// The IFC setups on offer: RevoBIM's recommended one, the ones stored in the project by Revit's own IFC dialog, and the setup
    /// files on this computer. Shared by Pro Sheets and Model Cleanup.
    ///
    /// A project setup is read and written in Autodesk's own format (one DataStorage each, the whole setup as JSON), so one saved here
    /// shows in File > Export > IFC > Modify setup for everybody on the project, and the other way round. Whatever it holds that has no
    /// control here travels in "ifc.extra": it is sent to the exporter and written back unchanged.
    /// </summary>
    public static class IfcSetups
    {
        public const string Recommended = "RevoBIM MEP (recommended)";
        public const string ProjectPrefix = "Project: ";
        public const string ExtraKey = "ifc.extra";

        // Autodesk's, not ours: these have to stay exactly as Revit's IFC exporter declares them.
        private const string JsonSchemaGuid = "C2A3E6FE-CE51-4F35-8FF1-20C34567B687";
        private const string MapSchemaGuid = "DCB88B13-594F-44F6-8F5D-AE9477305AC3";
        private const string FirstSchemaGuid = "A1E672E5-AC88-4933-A019-F9068402CFA7";
        private const string MapField = "MapField";

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>(Autodesk's name, our key, Autodesk's value where a setup does not say).</summary>
        private static readonly (string Name, string Key, bool Default)[] Flags =
        {
            ("SplitWallsAndColumns", "ifc.split_by_level", false), ("IncludeSteelElements", "ifc.steel", true),
            ("Export2DElements", "ifc.export_2d", false), ("VisibleElementsOfCurrentView", "ifc.visible_only", false),
            ("ExportRoomsInView", "ifc.rooms_in_3d", false), ("ExportInternalRevitPropertySets", "ifc.revit_psets", false),
            ("ExportIFCCommonPropertySets", "ifc.common_psets", true), ("ExportBaseQuantities", "ifc.base_quantities", false),
            ("ExportMaterialPsets", "ifc.material_psets", false), ("ExportSchedulesAsPsets", "ifc.schedule_psets", false),
            ("ExportSpecificSchedules", "ifc.specific_schedules", false), ("ExportUserDefinedPsets", "ifc.user_psets", false),
            ("UseTypePropertiesInInstacePSets", "ifc.type_properties", false), ("ExportUserDefinedParameterMapping", "ifc.parameter_map", false),
            ("ExportPartsAsBuildingElements", "ifc.parts_as_elements", false), ("ExportSolidModelRep", "ifc.solid_model", false),
            ("UseActiveViewGeometry", "ifc.active_view_geometry", false),
            ("UseFamilyAndTypeNameForReference", "ifc.family_type_reference", false),
            ("Use2DRoomBoundaryForVolume", "ifc.room_boundary_2d", false), ("IncludeSiteElevation", "ifc.site_elevation", false),
            ("StoreIFCGUID", "ifc.store_guid", false), ("ExportBoundingBox", "ifc.bounding_box", false),
            ("UseOnlyTriangulation", "ifc.triangulation", false), ("UseTypeNameOnlyForIfcType", "ifc.type_name_only", false),
            ("UseVisibleRevitNameAsEntityName", "ifc.visible_name", false),
        };

        private static readonly (string Name, string Key)[] Texts =
        {
            ("ExportUserDefinedPsetsFileName", "ifc.user_psets_file"),
            ("ExportUserDefinedParameterMappingFileName", "ifc.parameter_map_file"),
        };

        // Ours, beside Autodesk's: their dialog skips a name it does not know.
        private const string ClassesName = "RevoBIMCorrectClasses";
        private const string FamilyRulesName = "RevoBIMFamilyRules";

        // About the setup or the session, not about the export.
        private static readonly HashSet<string> NotOptions = new HashSet<string>(StringComparer.Ordinal)
            { "Name", "IsBuiltIn", "IsInSession", "ActiveViewId", "FileVersionDescription" };

        private static readonly HashSet<string> Known = new HashSet<string>(
            Flags.Select(f => f.Name).Concat(Texts.Select(t => t.Name)).Concat(NotOptions).Concat(new[]
            {
                "IFCVersion", "IFCFileType", "ActivePhaseId", "SpaceBoundaries", "ExportLinkedFiles", "TessellationLevelOfDetail",
                "SitePlacement", ClassesName, FamilyRulesName,
            }), StringComparer.Ordinal);

        // The older storage formats used a few other names.
        private static readonly Dictionary<string, string> OldNames = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "Version", "IFCVersion" }, { "FileFormat", "IFCFileType" }, { "SpaceBoundaryLevel", "SpaceBoundaries" },
            { "VisibleElementsInCurrentView", "VisibleElementsOfCurrentView" }, { "Use2DBoundariesForRoomVolume", "Use2DRoomBoundaryForVolume" },
            { "ActivePhase", "ActivePhaseId" },
        };

        private static readonly string[] FileTypes = { "ifc", "ifcxml", "ifczip", "ifcxmlzip" };

        // ============================================================
        // the list
        // ============================================================

        /// <summary>Everything a Current Setup list offers, after its "in session" entry.</summary>
        public static List<string> Labels(Document doc)
        {
            var labels = new List<string> { Recommended };
            labels.AddRange(ReadProject(doc).Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => ProjectPrefix + n));
            labels.AddRange(PsConfig.IfcSetupNames());
            return labels;
        }

        public static bool IsProject(string label) { return (label ?? "").StartsWith(ProjectPrefix, StringComparison.Ordinal); }

        public static string ProjectName(string label) { return IsProject(label) ? label.Substring(ProjectPrefix.Length) : ""; }

        /// <summary>Every ifc.* value of one entry of Labels, or null when there is no such setup any more.</summary>
        public static Dictionary<string, string> Values(Document doc, string label)
        {
            Dictionary<string, string> values = Defaults();
            if (label == Recommended) return values;
            if (IsProject(label))
            {
                List<KeyValuePair<string, string>> stored;
                return ReadProject(doc).TryGetValue(ProjectName(label), out stored) ? FromRevit(stored, PhaseNames(doc)) : null;
            }
            Dictionary<string, string> file = PsConfig.ReadIfcSetup(PsConfig.IfcSetupPath(label));
            if (file == null || file.Count == 0) return null;
            foreach (var pair in file) values[pair.Key] = pair.Value;
            // A phase's id belongs to the model the file was saved from; its name is looked up in this one. A file that says
            // nothing about the phase leaves the one on the page alone.
            string id;
            if (!file.ContainsKey("ifc.phase")) values.Remove("ifc.phase");
            values["ifc.phase_id"] = (PsModel.ReadPhases(doc) ?? new Dictionary<string, string>())
                .TryGetValue(PsConfig.GetText(values, "ifc.phase", ""), out id) ? id : "";
            return values;
        }

        /// <summary>The ifc.* defaults, which are the recommended setup.</summary>
        public static Dictionary<string, string> Defaults()
        {
            return PsConfig.Defaults().Where(p => p.Key.StartsWith("ifc.", StringComparison.Ordinal))
                                      .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        }

        /// <summary>{phase id: name}.</summary>
        internal static Dictionary<string, string> PhaseNames(Document doc)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in PsModel.ReadPhases(doc) ?? new Dictionary<string, string>()) names[pair.Value] = pair.Key;
            return names;
        }

        // ============================================================
        // Autodesk's format and ours
        // ============================================================

        /// <summary>A stored setup as ifc.* values. A value here can be a number, a name or a quoted word, depending on which Revit wrote it.</summary>
        public static Dictionary<string, string> FromRevit(IEnumerable<KeyValuePair<string, string>> stored, Dictionary<string, string> phases)
        {
            Dictionary<string, string> values = Defaults();
            var raw = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in stored) raw[pair.Key] = pair.Value;
            Func<string, string> text = name =>
            {
                string found;
                return raw.TryGetValue(name, out found) ? IfcJson.Unquote(found).Trim() : "";
            };

            foreach (var flag in Flags)
            {
                bool on;
                values[flag.Key] = (bool.TryParse(text(flag.Name), out on) ? on : flag.Default) ? "1" : "0";
            }
            foreach (var item in Texts) values[item.Key] = text(item.Name);
            bool correct;
            values["ifc.mep_classes"] = !bool.TryParse(text(ClassesName), out correct) || correct ? "1" : "0";
            values[IfcFamilyRules.Key] = text(FamilyRulesName);

            values["ifc.version"] = VersionKey(text("IFCVersion"));
            int number;
            string type = text("IFCFileType");
            values["ifc.file_type"] = int.TryParse(type, NumberStyles.Integer, Inv, out number)
                ? (number >= 0 && number < FileTypes.Length ? FileTypes[number] : "ifc")
                : FileTypes.Contains(type.ToLowerInvariant()) ? type.ToLowerInvariant() : "ifc";
            string level = text("SpaceBoundaries");
            values["ifc.space_boundaries"] = level == "1" || level == "2" ? level : "0";
            string links = text("ExportLinkedFiles").ToLowerInvariant();
            values["ifc.linked_files"] = links.Length == 0 || links == "false" || links == "0" || links == "dontexport" ? "none" : "separate";

            double detail;
            if (!double.TryParse(text("TessellationLevelOfDetail"), NumberStyles.Float, Inv, out detail)) detail = 0.5;
            int step = Math.Max(1, Math.Min(4, (int)Math.Round(detail * 4)));
            values["ifc.detail"] = PsExport.IfcDetailLevels[step - 1].Key;

            string origin = text("SitePlacement");
            int index = int.TryParse(origin, NumberStyles.Integer, Inv, out number)
                ? PsExport.IfcOrigins.FindIndex(o => o.Value == number.ToString(Inv))
                : Array.IndexOf(new[] { "Shared", "Site", "Project", "Internal", "ProjectInTN", "InternalInTN" }, origin);
            values["ifc.origin"] = PsExport.IfcOrigins[Math.Max(0, index)].Key;

            string phase;
            string id = text("ActivePhaseId");
            bool known = phases.TryGetValue(id, out phase);
            values["ifc.phase"] = known ? phase : "";
            values["ifc.phase_id"] = known ? id : "";

            var extra = raw.Where(p => !Known.Contains(p.Key) && p.Value != "null" && p.Value != "\"\"").ToList();
            values[ExtraKey] = extra.Count > 0 ? IfcJson.Join(extra) : "";
            return values;
        }

        private static string VersionKey(string stored)
        {
            foreach (var version in PsExport.IfcVersions)
            {
                IFCVersion? member = PsExport.FirstDefined<IFCVersion>(version.Names);
                if (version.Names.Contains(stored) || (member != null && ((int)member.Value).ToString(Inv) == stored)) return version.Key;
            }
            return "IFC2x3CV2"; // what Autodesk's own reader falls back to
        }

        /// <summary>
        /// ifc.* values as a setup Revit can read. existing is the setup being replaced, or null: what it holds that these values say
        /// nothing about stays as it is.
        /// </summary>
        public static List<KeyValuePair<string, string>> ToRevit(IDictionary<string, string> values, string name,
                                                                 IEnumerable<KeyValuePair<string, string>> existing, bool linkedIsNumber)
        {
            var output = new List<KeyValuePair<string, string>>();
            Action<string, string> set = (key, value) =>
            {
                int at = output.FindIndex(p => p.Key == key);
                var pair = new KeyValuePair<string, string>(key, value);
                if (at >= 0) output[at] = pair; else output.Add(pair);
            };
            Func<bool, string> yes = on => on ? "true" : "false";

            if (existing != null) foreach (var pair in existing) set(pair.Key, pair.Value);
            foreach (var pair in Extra(values)) set(pair.Key, pair.Value);

            set("Name", IfcJson.Quote(name));
            IFCVersion? version = PsExport.FirstDefined<IFCVersion>(
                PsExport.IfcLookup(PsExport.IfcVersions, PsConfig.GetText(values, "ifc.version", "IFC4RV"), new[] { "IFC4RV" }));
            set("IFCVersion", ((int)(version ?? IFCVersion.IFC2x3CV2)).ToString(Inv));
            set("IFCFileType", Math.Max(0, Array.IndexOf(FileTypes, PsConfig.GetText(values, "ifc.file_type", "ifc").ToLowerInvariant())).ToString(Inv));
            string phase = PsConfig.GetText(values, "ifc.phase_id", "");
            set("ActivePhaseId", phase.Length > 0 ? phase : "-1");
            string level = PsConfig.GetText(values, "ifc.space_boundaries", "0");
            set("SpaceBoundaries", level == "1" || level == "2" ? level : "0");
            foreach (var flag in Flags) set(flag.Name, yes(PsConfig.GetBool(values, flag.Key, flag.Default)));
            foreach (var item in Texts) set(item.Name, IfcJson.Quote(PsConfig.GetText(values, item.Key, "")));
            set("TessellationLevelOfDetail", PsExport.IfcLookup(PsExport.IfcDetailLevels, PsConfig.GetText(values, "ifc.detail", "low"), 2, "0.5"));
            set("SitePlacement", PsExport.IfcLookup(PsExport.IfcOrigins, PsConfig.GetText(values, "ifc.origin", "shared"), 2, "0"));

            bool separate = PsConfig.GetText(values, "ifc.linked_files", "none") == "separate";
            string before = output.Where(p => p.Key == "ExportLinkedFiles").Select(p => p.Value).FirstOrDefault() ?? "";
            // 2 and 3 are Revit's other two ways of exporting links, which show here as "separate"
            if (!(separate && (before == "2" || before == "3")))
                set("ExportLinkedFiles", linkedIsNumber ? (separate ? "1" : "0") : yes(separate));
            set(ClassesName, yes(PsConfig.GetBool(values, "ifc.mep_classes", true)));
            set(FamilyRulesName, IfcJson.Quote(PsConfig.GetText(values, IfcFamilyRules.Key, "")));
            set("IsBuiltIn", "false");
            set("IsInSession", "false");
            return output;
        }

        /// <summary>What a project setup holds that has no control here: [(Autodesk's name, raw value)].</summary>
        public static List<KeyValuePair<string, string>> Extra(IDictionary<string, string> values)
        {
            string text = PsConfig.GetText(values, ExtraKey, "").Trim();
            if (text.Length == 0) return new List<KeyValuePair<string, string>>();
            try { return IfcJson.Split(text).Where(p => !Known.Contains(p.Key)).ToList(); }
            catch (FormatException) { return new List<KeyValuePair<string, string>>(); }
        }

        /// <summary>A raw value the way the exporter's option list wants it: True and False as .NET writes them, an object as its JSON.</summary>
        public static string OptionValue(string raw)
        {
            raw = (raw ?? "").Trim();
            return raw == "true" ? "True" : raw == "false" ? "False" : IfcJson.Unquote(raw);
        }

        // ============================================================
        // the project
        // ============================================================

        /// <summary>{name: stored setup} from the model, newest storage format last so it wins. Never throws.</summary>
        public static Dictionary<string, List<KeyValuePair<string, string>>> ReadProject(Document doc)
        {
            var found = new Dictionary<string, List<KeyValuePair<string, string>>>(StringComparer.Ordinal);
            if (doc == null) return found;
            foreach (string guid in new[] { FirstSchemaGuid, MapSchemaGuid, JsonSchemaGuid })
            {
                Schema schema;
                try { schema = Schema.Lookup(new Guid(guid)); }
                catch (Exception) { continue; }
                if (schema == null) continue;
                foreach (DataStorage storage in Storages(doc, schema))
                {
                    try
                    {
                        Entity entity = storage.GetEntity(schema);
                        List<KeyValuePair<string, string>> setup =
                            guid == JsonSchemaGuid ? IfcJson.Split(entity.Get<string>(MapField))
                            : guid == MapSchemaGuid ? Renamed(entity.Get<IDictionary<string, string>>(MapField))
                            : Renamed(SimpleFields(entity, schema));
                        string name = NameOf(setup);
                        if (name.Length > 0) found[name] = setup;
                    }
                    catch (Exception) { } // one that cannot be read does not hide the others
                }
            }
            return found;
        }

        private static string NameOf(IEnumerable<KeyValuePair<string, string>> setup)
        {
            return IfcJson.Unquote(setup.Where(p => p.Key == "Name").Select(p => p.Value).FirstOrDefault() ?? "").Trim();
        }

        private static List<DataStorage> Storages(Document doc, Schema schema)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(DataStorage)).Cast<DataStorage>().Where(storage =>
            {
                try { return storage.GetEntity(schema).IsValid(); }
                catch (Exception) { return false; }
            }).ToList();
        }

        private static List<KeyValuePair<string, string>> Renamed(IEnumerable<KeyValuePair<string, string>> pairs)
        {
            return pairs.Select(p => new KeyValuePair<string, string>(OldNames.ContainsKey(p.Key) ? OldNames[p.Key] : p.Key,
                                                                      IfcJson.Quote(p.Value))).ToList();
        }

        private static IEnumerable<KeyValuePair<string, string>> SimpleFields(Entity entity, Schema schema)
        {
            foreach (Field field in schema.ListFields())
            {
                string value;
                if (field.ValueType == typeof(string)) value = entity.Get<string>(field);
                else if (field.ValueType == typeof(bool)) value = entity.Get<bool>(field) ? "true" : "false";
                else if (field.ValueType == typeof(int)) value = entity.Get<int>(field).ToString(Inv);
                else continue;
                yield return new KeyValuePair<string, string>(field.FieldName, value ?? "");
            }
        }

        /// <summary>A name Revit's list can hold, or "".</summary>
        public static string CleanName(string name)
        {
            return new string((name ?? "").Where(ch => !char.IsControl(ch) && ch != '<' && ch != '>').ToArray()).Trim();
        }

        /// <summary>Save ifc.* values into the model as a setup, replacing one of the same name. On Revit's thread. (ok, message).</summary>
        public static (bool Ok, string Message) SaveToProject(Document doc, string name, IDictionary<string, string> values)
        {
            name = CleanName(name);
            if (name.Length == 0) return (false, "A setup needs a name.");
            if (doc == null || doc.IsReadOnly) return (false, "The model is read-only, so a setup cannot be saved in it.");
            using (var transaction = new Transaction(doc, "RevoBIM - save IFC setup"))
            {
                try
                {
                    transaction.Start();
                    Schema schema = Schema.Lookup(new Guid(JsonSchemaGuid));
                    if (schema == null)
                    {
                        // exactly as Revit's IFC exporter builds it, which adds nothing more
                        var builder = new SchemaBuilder(new Guid(JsonSchemaGuid));
                        builder.SetSchemaName("IFCExportConfigurationMap");
                        builder.AddSimpleField(MapField, typeof(string));
                        schema = builder.Finish();
                    }
                    DataStorage storage = null;
                    foreach (DataStorage candidate in Storages(doc, schema))
                    {
                        try
                        {
                            if (NameOf(IfcJson.Split(candidate.GetEntity(schema).Get<string>(MapField))) == name) storage = candidate;
                        }
                        catch (Exception) { }
                    }
                    List<KeyValuePair<string, string>> existing;
                    ReadProject(doc).TryGetValue(name, out existing);
                    bool replaced = existing != null;
                    storage = storage ?? DataStorage.Create(doc);
#if REVIT2023
                    const bool linkedIsNumber = false;
#else
                    const bool linkedIsNumber = true;
#endif
                    var entity = new Entity(schema);
                    entity.Set(MapField, IfcJson.Join(ToRevit(values, name, existing, linkedIsNumber)));
                    storage.SetEntity(entity);
                    TransactionStatus status = transaction.Commit();
                    if (status != TransactionStatus.Committed) return (false, "Revit did not commit the change (" + status + ").");
                    return (true, "IFC setup \"" + name + "\" " + (replaced ? "updated" : "saved") + " in the project.");
                }
                catch (Exception error)
                {
                    try
                    {
                        if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack();
                    }
                    catch (Exception) { }
                    return (false, "The setup could not be saved in the project: " + error.Message +
                                   (doc.IsWorkshared ? " (another user may have it borrowed - sync with central and try again)" : ""));
                }
            }
        }
    }
}
