using System.Collections.Generic;
using Newtonsoft.Json;
using Pulse.Core.Modules;
using Pulse.Core.Settings;
using Pulse.Modules.FireAlarm;
using Xunit;

namespace Pulse.Core.Tests
{
    public class StorageCompatibilityTests
    {
        [Fact]
        public void LegacySubCircuitsObject_MigratesIntoModuleBlob()
        {
            const string json =
                "{\"SubCircuits\":{\"sc-1\":{\"Id\":\"sc-1\",\"HostElementId\":42,\"Name\":\"NAC-1\"}}}";

            var store = JsonConvert.DeserializeObject<TopologyAssignmentsStore>(json);

            Assert.NotNull(store);
            Assert.True(store.ModuleBlobs.ContainsKey("FireAlarm.SubCircuits"));
            Assert.Contains("\"HostElementId\":42", store.ModuleBlobs["FireAlarm.SubCircuits"]);
        }

        [Fact]
        public void LegacySubCircuitsJson_MigratesIntoModuleBlob()
        {
            const string legacyBlob = "{\"sc-1\":{\"Id\":\"sc-1\"}}";
            string json = JsonConvert.SerializeObject(new { SubCircuitsJson = legacyBlob });

            var store = JsonConvert.DeserializeObject<TopologyAssignmentsStore>(json);

            Assert.Equal(legacyBlob, store.ModuleBlobs["FireAlarm.SubCircuits"]);
        }

        [Fact]
        public void ExistingModuleBlob_WinsOverLegacyFields()
        {
            const string json =
                "{\"ModuleBlobs\":{\"FireAlarm.SubCircuits\":\"current\"}," +
                "\"SubCircuitsJson\":\"legacy\"}";

            var store = JsonConvert.DeserializeObject<TopologyAssignmentsStore>(json);

            Assert.Equal("current", store.ModuleBlobs["FireAlarm.SubCircuits"]);
        }

        [Fact]
        public void DeviceRoles_RoundTripThroughOpaqueModuleBlob()
        {
            var assignments = new TopologyAssignmentsService();
            var roles = new FireAlarmDeviceRoleService(assignments);
            roles.ApplyRoles(new Dictionary<string, DeviceRole>
            {
                ["  Smoke Detector  "] = DeviceRole.Detector,
                ["Unused"] = DeviceRole.None,
            });

            string serializedStore = JsonConvert.SerializeObject(assignments.Store);
            var reloadedStore = JsonConvert.DeserializeObject<TopologyAssignmentsStore>(serializedStore);
            var reloadedAssignments = new TopologyAssignmentsService();
            reloadedAssignments.Load(reloadedStore);
            var reloadedRoles = new FireAlarmDeviceRoleService(reloadedAssignments);

            Assert.Equal(DeviceRole.Detector, reloadedRoles.GetRole("Smoke Detector"));
            Assert.Equal(DeviceRole.None, reloadedRoles.GetRole("Unused"));
        }

        [Fact]
        public void AssignmentService_RequestsPersistenceWithoutRevitTypes()
        {
            var service = new TopologyAssignmentsService();
            TopologyAssignmentsStore saved = null;
            service.SaveRequested = (store, onSaved, onError) =>
            {
                saved = store;
                onSaved();
            };
            service.Store.PanelAssignments["Panel A"] = "Config A";

            service.RequestSave();

            Assert.Null(saved);
            Assert.True(service.FlushPending());
            Assert.NotSame(service.Store, saved);
            Assert.Equal("Config A", saved.PanelAssignments["Panel A"]);
        }
    }
}
