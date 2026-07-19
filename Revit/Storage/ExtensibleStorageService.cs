using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Newtonsoft.Json;
using Pulse.Core.Boq;
using Pulse.Core.Logging;
using Pulse.Core.Modules;
using Pulse.Core.Settings;

namespace Pulse.Revit.Storage
{
    /// <summary>
    /// Manages reading and writing Pulse settings to Revit Extensible Storage.
    /// Settings are stored as versioned JSON blobs on a named DataStorage element.
    /// Stable V2 schemas carry an ownership marker; V1 and experimental V2
    /// entities remain read-only migration sources and are never deleted.
    /// All writes happen inside a Revit transaction.
    /// </summary>
    public class ExtensibleStorageService
    {
        private readonly Document _doc;
        private readonly ILogger _logger;

        public ExtensibleStorageService(Document doc, ILogger logger = null)
        {
            _doc = doc ?? throw new ArgumentNullException(nameof(doc));
            _logger = logger ?? new DebugLogger("Pulse.Storage");
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  Module settings
        // ═══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Read module settings from Extensible Storage.
        /// Returns null if no settings have been stored yet.
        /// </summary>
        public Dictionary<string, ModuleSettings> ReadSettings()
        {
            try
            {
                var dataStorage = FindDataStorage();
                if (dataStorage == null)
                {
                    _logger.Info("No Pulse settings DataStorage found. Will use defaults.");
                    return null;
                }

                string json = ReadMigratedJson(
                    dataStorage,
                    StoragePayloadKind.ModuleSettings,
                    SchemaDefinitions.ModuleSettingsV2SchemaGuid,
                    SchemaDefinitions.ModuleSettingsExperimentalV2SchemaGuid,
                    SchemaDefinitions.ModuleSettingsSchemaGuid,
                    SchemaDefinitions.SettingsJsonField,
                    SchemaDefinitions.SchemaVersionField);

                if (string.IsNullOrWhiteSpace(json)) return null;

                var settings = JsonConvert.DeserializeObject<Dictionary<string, ModuleSettings>>(json);
                _logger.Info($"Loaded settings for {settings?.Count ?? 0} module(s) from ES.");
                return settings;
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to read settings from Extensible Storage.", ex);
                return null;
            }
        }

        /// <summary>
        /// Write module settings to Extensible Storage.
        /// Must be called from within a Revit API context.
        /// </summary>
        public bool WriteSettings(Dictionary<string, ModuleSettings> settings)
        {
            try
            {
                string json = JsonConvert.SerializeObject(settings, Formatting.Indented);
                var schema = GetOrCreateModuleSettingsV2Schema();

                using (var tx = new Transaction(_doc, "Pulse: Save Settings"))
                {
                    tx.Start();
                    var dataStorage = FindDataStorage() ?? CreateDataStorage();
                    var entity = new Entity(schema);
                    entity.Set(SchemaDefinitions.SchemaVersionField, SchemaDefinitions.CurrentSchemaVersion);
                    entity.Set(SchemaDefinitions.SettingsJsonField, json);
                    entity.Set(SchemaDefinitions.PulseMarkerField, SchemaDefinitions.PulseMarkerValue);
                    dataStorage.SetEntity(entity);
                    tx.Commit();
                }

                _logger.Info($"Saved settings for {settings.Count} module(s) to ES.");
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to write settings to Extensible Storage.", ex);
                return false;
            }
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  Diagram settings
        // ═══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Read per-project diagram display preferences from Extensible Storage.
        /// Returns null if nothing has been saved yet.
        /// </summary>
        public LevelVisibilitySettings ReadDiagramSettings()
        {
            try
            {
                var dataStorage = FindDataStorage();
                if (dataStorage == null) return null;

                string json = ReadMigratedJson(
                    dataStorage,
                    StoragePayloadKind.DiagramSettings,
                    SchemaDefinitions.DiagramSettingsV2SchemaGuid,
                    SchemaDefinitions.DiagramSettingsExperimentalV2SchemaGuid,
                    SchemaDefinitions.DiagramSettingsSchemaGuid,
                    SchemaDefinitions.DiagramSettingsJsonField,
                    SchemaDefinitions.DiagramSchemaVersionField);

                if (string.IsNullOrWhiteSpace(json)) return null;

                return JsonConvert.DeserializeObject<LevelVisibilitySettings>(json);
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to read diagram settings from Extensible Storage.", ex);
                return null;
            }
        }

        /// <summary>
        /// Write diagram display preferences to Extensible Storage.
        /// Must be called from within a Revit API context.
        /// </summary>
        public bool WriteDiagramSettings(LevelVisibilitySettings settings)
        {
            try
            {
                string json = JsonConvert.SerializeObject(settings, Formatting.None);
                var schema = GetOrCreateDiagramSettingsV2Schema();

                using (var tx = new Transaction(_doc, "Pulse: Save Diagram Settings"))
                {
                    tx.Start();
                    var dataStorage = FindDataStorage() ?? CreateDataStorage();
                    var entity = new Entity(schema);
                    entity.Set(SchemaDefinitions.DiagramSchemaVersionField, SchemaDefinitions.CurrentSchemaVersion);
                    entity.Set(SchemaDefinitions.DiagramSettingsJsonField, json);
                    entity.Set(SchemaDefinitions.PulseMarkerField, SchemaDefinitions.PulseMarkerValue);
                    dataStorage.SetEntity(entity);
                    tx.Commit();
                }

                _logger.Info("Saved diagram settings to ES.");
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to write diagram settings to Extensible Storage.", ex);
                return false;
            }
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  Topology assignments
        // ═══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Read per-document topology assignments from Extensible Storage.
        /// Returns a fresh empty store if nothing has been saved yet.
        /// </summary>
        public TopologyAssignmentsStore ReadTopologyAssignments()
        {
            try
            {
                var dataStorage = FindDataStorage();
                if (dataStorage == null) return new TopologyAssignmentsStore();

                string json = ReadMigratedJson(
                    dataStorage,
                    StoragePayloadKind.TopologyAssignments,
                    SchemaDefinitions.TopologyAssignmentsV2SchemaGuid,
                    SchemaDefinitions.TopologyAssignmentsExperimentalV2SchemaGuid,
                    SchemaDefinitions.TopologyAssignmentsSchemaGuid,
                    SchemaDefinitions.TopologyAssignmentsJsonField,
                    SchemaDefinitions.TopologyAssignmentsVersionField);

                if (string.IsNullOrWhiteSpace(json))
                    return new TopologyAssignmentsStore();

                return JsonConvert.DeserializeObject<TopologyAssignmentsStore>(json)
                       ?? new TopologyAssignmentsStore();
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to read topology assignments from Extensible Storage.", ex);
                return new TopologyAssignmentsStore();
            }
        }

        /// <summary>
        /// Write per-document topology assignments to Extensible Storage.
        /// Must be called from within a Revit API context.
        /// </summary>
        public bool WriteTopologyAssignments(TopologyAssignmentsStore store)
        {
            try
            {
                string json = JsonConvert.SerializeObject(store, Formatting.None);
                var schema = GetOrCreateTopologyAssignmentsV2Schema();

                using (var tx = new Transaction(_doc, "Pulse: Save Topology Assignments"))
                {
                    tx.Start();
                    var dataStorage = FindDataStorage() ?? CreateDataStorage();
                    var entity = new Entity(schema);
                    entity.Set(SchemaDefinitions.TopologyAssignmentsVersionField, SchemaDefinitions.CurrentSchemaVersion);
                    entity.Set(SchemaDefinitions.TopologyAssignmentsJsonField, json);
                    entity.Set(SchemaDefinitions.PulseMarkerField, SchemaDefinitions.PulseMarkerValue);
                    dataStorage.SetEntity(entity);
                    tx.Commit();
                }

                _logger.Info("Saved topology assignments to ES.");
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to write topology assignments to Extensible Storage.", ex);
                return false;
            }
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  BOQ settings
        // ═══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Read per-document BOQ settings from Extensible Storage.
        /// Returns null if nothing has been saved yet.
        /// </summary>
        public BoqSettings ReadBoqSettings()
        {
            try
            {
                var dataStorage = FindDataStorage();
                if (dataStorage == null) return null;

                string json = ReadMigratedJson(
                    dataStorage,
                    StoragePayloadKind.BoqSettings,
                    SchemaDefinitions.BoqSettingsV2SchemaGuid,
                    Guid.Empty,
                    SchemaDefinitions.BoqSettingsSchemaGuid,
                    SchemaDefinitions.BoqSettingsJsonField,
                    SchemaDefinitions.BoqSettingsVersionField);

                if (string.IsNullOrWhiteSpace(json)) return null;

                return JsonConvert.DeserializeObject<BoqSettings>(json);
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to read BOQ settings from Extensible Storage.", ex);
                return null;
            }
        }

        /// <summary>
        /// Write BOQ settings to Extensible Storage.
        /// Must be called from within a Revit API context (ExternalEvent handler).
        /// </summary>
        public bool WriteBoqSettings(BoqSettings settings)
        {
            try
            {
                string json = JsonConvert.SerializeObject(settings, Formatting.None);
                var schema = GetOrCreateBoqSettingsV2Schema();

                using (var tx = new Transaction(_doc, "Pulse: Save BOQ Settings"))
                {
                    tx.Start();
                    var dataStorage = FindDataStorage() ?? CreateDataStorage();
                    var entity = new Entity(schema);
                    entity.Set(SchemaDefinitions.BoqSettingsVersionField, SchemaDefinitions.CurrentSchemaVersion);
                    entity.Set(SchemaDefinitions.BoqSettingsJsonField, json);
                    entity.Set(SchemaDefinitions.PulseMarkerField, SchemaDefinitions.PulseMarkerValue);
                    dataStorage.SetEntity(entity);
                    tx.Commit();
                }

                _logger.Info("Saved BOQ settings to ES.");
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to write BOQ settings to Extensible Storage.", ex);
                return false;
            }
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  DataStorage helpers
        // ═══════════════════════════════════════════════════════════════════════

        private DataStorage FindDataStorage()
        {
            foreach (DataStorage ds in new FilteredElementCollector(_doc).OfClass(typeof(DataStorage)))
            {
                if (ds.Name == SchemaDefinitions.DataStorageName)
                    return ds;
            }
            return null;
        }

        private DataStorage CreateDataStorage()
        {
            var ds = DataStorage.Create(_doc);
            ds.Name = SchemaDefinitions.DataStorageName;
            _logger.Info("Created new Pulse DataStorage element.");
            return ds;
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  Schema builders
        // ═══════════════════════════════════════════════════════════════════════

        private static Schema GetOrCreateModuleSettingsV2Schema()
        {
            var schema = Schema.Lookup(SchemaDefinitions.ModuleSettingsV2SchemaGuid);
            if (schema != null) return schema;

            var builder = CreateV2SchemaBuilder(
                SchemaDefinitions.ModuleSettingsV2SchemaGuid,
                "PulseModuleSettingsV2",
                "Stores Pulse module configuration with a versioned ownership marker.");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField(SchemaDefinitions.SchemaVersionField, typeof(int));
            builder.AddSimpleField(SchemaDefinitions.SettingsJsonField, typeof(string));
            builder.AddSimpleField(SchemaDefinitions.PulseMarkerField, typeof(string));
            return builder.Finish();
        }

        /// <summary>
        /// Copies any legacy V1 or experimental-V2 payloads into the stable V2
        /// schemas in one transaction. Existing valid stable V2 entities win and
        /// legacy entities are retained as a rollback path.
        /// </summary>
        public bool MigrateV1ToV2()
        {
            try
            {
                var dataStorage = FindDataStorage();
                if (dataStorage == null) return false;

                string moduleJson = ReadMigrationSource(
                    dataStorage,
                    StoragePayloadKind.ModuleSettings,
                    SchemaDefinitions.ModuleSettingsV2SchemaGuid,
                    SchemaDefinitions.ModuleSettingsExperimentalV2SchemaGuid,
                    SchemaDefinitions.ModuleSettingsSchemaGuid,
                    SchemaDefinitions.SettingsJsonField,
                    SchemaDefinitions.SchemaVersionField);
                string diagramJson = ReadMigrationSource(
                    dataStorage,
                    StoragePayloadKind.DiagramSettings,
                    SchemaDefinitions.DiagramSettingsV2SchemaGuid,
                    SchemaDefinitions.DiagramSettingsExperimentalV2SchemaGuid,
                    SchemaDefinitions.DiagramSettingsSchemaGuid,
                    SchemaDefinitions.DiagramSettingsJsonField,
                    SchemaDefinitions.DiagramSchemaVersionField);
                string topologyJson = ReadMigrationSource(
                    dataStorage,
                    StoragePayloadKind.TopologyAssignments,
                    SchemaDefinitions.TopologyAssignmentsV2SchemaGuid,
                    SchemaDefinitions.TopologyAssignmentsExperimentalV2SchemaGuid,
                    SchemaDefinitions.TopologyAssignmentsSchemaGuid,
                    SchemaDefinitions.TopologyAssignmentsJsonField,
                    SchemaDefinitions.TopologyAssignmentsVersionField);
                string boqJson = ReadMigrationSource(
                    dataStorage,
                    StoragePayloadKind.BoqSettings,
                    SchemaDefinitions.BoqSettingsV2SchemaGuid,
                    Guid.Empty,
                    SchemaDefinitions.BoqSettingsSchemaGuid,
                    SchemaDefinitions.BoqSettingsJsonField,
                    SchemaDefinitions.BoqSettingsVersionField);

                if (moduleJson == null && diagramJson == null
                    && topologyJson == null && boqJson == null)
                    return false;

                Schema moduleSchema = moduleJson == null ? null : GetOrCreateModuleSettingsV2Schema();
                Schema diagramSchema = diagramJson == null ? null : GetOrCreateDiagramSettingsV2Schema();
                Schema topologySchema = topologyJson == null ? null : GetOrCreateTopologyAssignmentsV2Schema();
                Schema boqSchema = boqJson == null ? null : GetOrCreateBoqSettingsV2Schema();

                using (var tx = new Transaction(_doc, "Pulse: Migrate Storage to V2"))
                {
                    tx.Start();
                    if (moduleJson != null)
                        SetMigratedEntity(dataStorage, moduleSchema,
                            SchemaDefinitions.SchemaVersionField,
                            SchemaDefinitions.SettingsJsonField, moduleJson);
                    if (diagramJson != null)
                        SetMigratedEntity(dataStorage, diagramSchema,
                            SchemaDefinitions.DiagramSchemaVersionField,
                            SchemaDefinitions.DiagramSettingsJsonField, diagramJson);
                    if (topologyJson != null)
                        SetMigratedEntity(dataStorage, topologySchema,
                            SchemaDefinitions.TopologyAssignmentsVersionField,
                            SchemaDefinitions.TopologyAssignmentsJsonField, topologyJson);
                    if (boqJson != null)
                        SetMigratedEntity(dataStorage, boqSchema,
                            SchemaDefinitions.BoqSettingsVersionField,
                            SchemaDefinitions.BoqSettingsJsonField, boqJson);
                    tx.Commit();
                }

                _logger.Info("Migrated Pulse Extensible Storage payloads to stable V2 schemas.");
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error("Failed to migrate Pulse Extensible Storage to V2.", ex);
                return false;
            }
        }

        private static Schema GetOrCreateDiagramSettingsV2Schema()
        {
            var schema = Schema.Lookup(SchemaDefinitions.DiagramSettingsV2SchemaGuid);
            if (schema != null) return schema;

            var builder = CreateV2SchemaBuilder(
                SchemaDefinitions.DiagramSettingsV2SchemaGuid,
                "PulseDiagramSettingsV2",
                "Stores Pulse diagram preferences with a versioned ownership marker.");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField(SchemaDefinitions.DiagramSchemaVersionField, typeof(int));
            builder.AddSimpleField(SchemaDefinitions.DiagramSettingsJsonField, typeof(string));
            builder.AddSimpleField(SchemaDefinitions.PulseMarkerField, typeof(string));
            return builder.Finish();
        }

        private static Schema GetOrCreateTopologyAssignmentsV2Schema()
        {
            var schema = Schema.Lookup(SchemaDefinitions.TopologyAssignmentsV2SchemaGuid);
            if (schema != null) return schema;

            var builder = CreateV2SchemaBuilder(
                SchemaDefinitions.TopologyAssignmentsV2SchemaGuid,
                "PulseTopologyAssignmentsV2",
                "Stores Pulse topology assignments with a versioned ownership marker.");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField(SchemaDefinitions.TopologyAssignmentsVersionField, typeof(int));
            builder.AddSimpleField(SchemaDefinitions.TopologyAssignmentsJsonField, typeof(string));
            builder.AddSimpleField(SchemaDefinitions.PulseMarkerField, typeof(string));
            return builder.Finish();
        }

        private static Schema GetOrCreateBoqSettingsV2Schema()
        {
            var schema = Schema.Lookup(SchemaDefinitions.BoqSettingsV2SchemaGuid);
            if (schema != null) return schema;

            var builder = CreateV2SchemaBuilder(
                SchemaDefinitions.BoqSettingsV2SchemaGuid,
                "PulseBoqSettingsV2",
                "Stores Pulse BOQ preferences with a versioned ownership marker.");
            builder.SetReadAccessLevel(AccessLevel.Public);
            builder.SetWriteAccessLevel(AccessLevel.Public);
            builder.AddSimpleField(SchemaDefinitions.BoqSettingsVersionField, typeof(int));
            builder.AddSimpleField(SchemaDefinitions.BoqSettingsJsonField, typeof(string));
            builder.AddSimpleField(SchemaDefinitions.PulseMarkerField, typeof(string));
            return builder.Finish();
        }

        private static SchemaBuilder CreateV2SchemaBuilder(
            Guid guid,
            string name,
            string documentation)
        {
            var builder = new SchemaBuilder(guid);
            builder.SetSchemaName(name);
            builder.SetDocumentation(documentation);
            return builder;
        }

        private static void SetMigratedEntity(
            DataStorage dataStorage,
            Schema schema,
            string versionFieldName,
            string jsonFieldName,
            string json)
        {
            var entity = new Entity(schema);
            entity.Set(versionFieldName, SchemaDefinitions.CurrentSchemaVersion);
            entity.Set(jsonFieldName, json);
            entity.Set(SchemaDefinitions.PulseMarkerField, SchemaDefinitions.PulseMarkerValue);
            dataStorage.SetEntity(entity);
        }

        // ═══════════════════════════════════════════════════════════════════════
        //  Read helper
        // ═══════════════════════════════════════════════════════════════════════

        private string ReadMigratedJson(
            DataStorage dataStorage,
            StoragePayloadKind kind,
            Guid v2SchemaGuid,
            Guid experimentalV2SchemaGuid,
            Guid v1SchemaGuid,
            string jsonFieldName,
            string versionFieldName)
        {
            int version;
            string json = TryReadJsonFromStorage(
                dataStorage,
                v2SchemaGuid,
                jsonFieldName,
                versionFieldName,
                validateMarker: true,
                out version);

            if (json == null && experimentalV2SchemaGuid != Guid.Empty)
            {
                json = TryReadJsonFromStorage(
                    dataStorage,
                    experimentalV2SchemaGuid,
                    jsonFieldName,
                    versionFieldName,
                    validateMarker: true,
                    out version);
            }

            if (json == null)
            {
                json = TryReadJsonFromStorage(
                    dataStorage,
                    v1SchemaGuid,
                    jsonFieldName,
                    versionFieldName,
                    validateMarker: false,
                    out version);
                if (json != null && version < 1) version = 1;
            }

            if (json == null) return null;
            return StoragePayloadMigrator.Migrate(kind, json, version);
        }

        private string ReadMigrationSource(
            DataStorage dataStorage,
            StoragePayloadKind kind,
            Guid stableV2SchemaGuid,
            Guid experimentalV2SchemaGuid,
            Guid v1SchemaGuid,
            string jsonFieldName,
            string versionFieldName)
        {
            int version;
            string stable = TryReadJsonFromStorage(
                dataStorage,
                stableV2SchemaGuid,
                jsonFieldName,
                versionFieldName,
                validateMarker: true,
                out version);
            if (stable != null) return null;

            string source = null;
            if (experimentalV2SchemaGuid != Guid.Empty)
            {
                source = TryReadJsonFromStorage(
                    dataStorage,
                    experimentalV2SchemaGuid,
                    jsonFieldName,
                    versionFieldName,
                    validateMarker: true,
                    out version);
            }

            if (source == null)
            {
                source = TryReadJsonFromStorage(
                    dataStorage,
                    v1SchemaGuid,
                    jsonFieldName,
                    versionFieldName,
                    validateMarker: false,
                    out version);
                if (source != null && version < 1) version = 1;
            }

            return source == null
                ? null
                : StoragePayloadMigrator.Migrate(kind, source, version);
        }

        private string TryReadJsonFromStorage(
            DataStorage dataStorage,
            Guid schemaGuid,
            string jsonFieldName,
            string versionFieldName,
            bool validateMarker,
            out int version)
        {
            version = 0;
            var schema = Schema.Lookup(schemaGuid);
            if (schema == null || !dataStorage.IsValidObject) return null;

            var entity = dataStorage.GetEntity(schema);
            if (entity == null || !entity.IsValid()) return null;

            if (validateMarker)
            {
                var markerField = schema.GetField(SchemaDefinitions.PulseMarkerField);
                if (markerField == null) return null;

                string marker = entity.Get<string>(SchemaDefinitions.PulseMarkerField);
                if (!string.Equals(
                    marker,
                    SchemaDefinitions.PulseMarkerValue,
                    StringComparison.Ordinal))
                {
                    _logger.Warning($"Ignoring storage schema {schemaGuid}: Pulse marker validation failed.");
                    return null;
                }
            }

            version = entity.Get<int>(versionFieldName);
            string json = entity.Get<string>(jsonFieldName);
            return string.IsNullOrWhiteSpace(json) ? null : json;
        }
    }
}
