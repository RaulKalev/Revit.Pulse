using System;
using Pulse.Core.Settings;
using Xunit;

namespace Pulse.Core.Tests
{
    public class StoragePayloadMigratorTests
    {
        [Theory]
        [InlineData(StoragePayloadKind.ModuleSettings)]
        [InlineData(StoragePayloadKind.DiagramSettings)]
        [InlineData(StoragePayloadKind.TopologyAssignments)]
        [InlineData(StoragePayloadKind.BoqSettings)]
        public void MigrateV1ToV2_PreservesJsonPayload(StoragePayloadKind kind)
        {
            const string json = "{\"legacy\":true}";

            string migrated = StoragePayloadMigrator.Migrate(kind, json, 1);

            Assert.Equal(json, migrated);
        }

        [Fact]
        public void Migrate_RejectsDowngrade()
        {
            Assert.Throws<InvalidOperationException>(() =>
                StoragePayloadMigrator.Migrate(
                    StoragePayloadKind.TopologyAssignments,
                    "{}",
                    2,
                    1));
        }

        [Fact]
        public void Migrate_RejectsUnknownFutureVersion()
        {
            Assert.Throws<NotSupportedException>(() =>
                StoragePayloadMigrator.Migrate(
                    StoragePayloadKind.DiagramSettings,
                    "{}",
                    2,
                    3));
        }
    }
}
