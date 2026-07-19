using System;

namespace Pulse.Revit.Storage
{
    /// <summary>
    /// Central registry of Extensible-Storage schema identifiers and field names.
    /// NEVER change an existing GUID — create a new version entry instead.
    /// V1 identifiers remain read-only migration sources; stable writes use V2.
    /// </summary>
    public static class SchemaDefinitions
    {
        // ─── Common ──────────────────────────────────────────────────────────────

        /// <summary>
        /// Name of the DataStorage element that holds Pulse settings.
        /// </summary>
        public const string DataStorageName = "PulseSettings";
        public const string PulseMarkerField = "PulseMarker";
        public const string PulseMarkerValue = "Pulse";
        public const int CurrentSchemaVersion = 2;

        // ─── Module settings schema ──────────────────────────────────────────────

        public static readonly Guid ModuleSettingsSchemaGuid =
            new Guid("A7E3B1C2-4D5F-6A7B-8C9D-0E1F2A3B4C5E");

        public static readonly Guid ModuleSettingsV2SchemaGuid =
            new Guid("1FB66B72-8149-4AAE-99C2-D0B1D1941716");

        // Briefly shipped experimental V2 identifier. Read-only migration source.
        public static readonly Guid ModuleSettingsExperimentalV2SchemaGuid =
            new Guid("A7E3B1C2-4D5F-6A7B-8C9D-1F2A3B4C5E6F");

        public const string SettingsJsonField  = "SettingsJson";
        public const string SchemaVersionField = "SchemaVersion";

        // ─── Diagram settings schema ─────────────────────────────────────────────

        public static readonly Guid DiagramSettingsSchemaGuid =
            new Guid("B8F4C2D3-5E6A-7B8C-9D0E-1F2A3B4C5D6E");

        public static readonly Guid DiagramSettingsV2SchemaGuid =
            new Guid("5DCB9C9E-7E48-4620-81F6-80994DDA0502");

        public static readonly Guid DiagramSettingsExperimentalV2SchemaGuid =
            new Guid("B8F4C2D3-5E6A-7B8C-9D0E-2F3A4B5C6D7E");

        public const string DiagramSettingsJsonField  = "DiagramSettingsJson";
        public const string DiagramSchemaVersionField = "DiagramSchemaVersion";

        // ─── Topology assignments schema ──────────────────────────────────────

        public static readonly Guid TopologyAssignmentsSchemaGuid =
            new Guid("C9D5E3F4-6A7B-8C9D-0E1F-2A3B4C5D6E7F");

        public static readonly Guid TopologyAssignmentsV2SchemaGuid =
            new Guid("27DD41D4-F426-424F-A468-3471FD3303CA");

        public static readonly Guid TopologyAssignmentsExperimentalV2SchemaGuid =
            new Guid("C9D5E3F4-6A7B-8C9D-0E1F-3A4B5C6D7E8F");

        public const string TopologyAssignmentsJsonField    = "TopologyAssignmentsJson";
        public const string TopologyAssignmentsVersionField = "TopologyAssignmentsVersion";
        // ─── BOQ settings schema ───────────────────────────────────────────────
        // GUID must never be changed — create a new versioned entry instead.

        public static readonly Guid BoqSettingsSchemaGuid =
            new Guid("D1A6F4E5-7B8C-9D0E-1F2A-3B4C5D6E7F8A");

        public static readonly Guid BoqSettingsV2SchemaGuid =
            new Guid("D2808285-F420-48C3-9B6E-8D053B751730");

        public const string BoqSettingsJsonField    = "BoqSettingsJson";
        public const string BoqSettingsVersionField = "BoqSettingsVersion";
    }
}
