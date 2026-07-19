using System;

namespace Pulse.Core.Settings
{
    public enum StoragePayloadKind
    {
        ModuleSettings,
        DiagramSettings,
        TopologyAssignments,
        BoqSettings
    }

    /// <summary>
    /// Revit-free, sequential migration chain for Extensible Storage JSON payloads.
    /// V1 to V2 changes only the ES envelope, so the JSON is intentionally unchanged.
    /// Future JSON shape changes must add one explicit version step here.
    /// </summary>
    public static class StoragePayloadMigrator
    {
        public const int CurrentVersion = 2;

        public static string Migrate(
            StoragePayloadKind kind,
            string json,
            int fromVersion,
            int toVersion = CurrentVersion)
        {
            if (string.IsNullOrWhiteSpace(json)) return json;
            if (fromVersion < 1)
                throw new ArgumentOutOfRangeException(nameof(fromVersion));
            if (toVersion < fromVersion)
                throw new InvalidOperationException(
                    $"Cannot downgrade {kind} storage from v{fromVersion} to v{toVersion}.");
            if (toVersion > CurrentVersion)
                throw new NotSupportedException(
                    $"{kind} storage v{toVersion} is newer than this Pulse build supports.");

            string migrated = json;
            int version = fromVersion;
            while (version < toVersion)
            {
                switch (version)
                {
                    case 1:
                        migrated = MigrateV1ToV2(kind, migrated);
                        version = 2;
                        break;
                    default:
                        throw new NotSupportedException(
                            $"No {kind} storage migration is registered from v{version}.");
                }
            }

            return migrated;
        }

        private static string MigrateV1ToV2(StoragePayloadKind kind, string json)
        {
            // The V2 change adds GUID isolation, versioning, and an ownership marker
            // around the existing payload. No category changes its JSON shape.
            switch (kind)
            {
                case StoragePayloadKind.ModuleSettings:
                case StoragePayloadKind.DiagramSettings:
                case StoragePayloadKind.TopologyAssignments:
                case StoragePayloadKind.BoqSettings:
                    return json;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }
    }
}
