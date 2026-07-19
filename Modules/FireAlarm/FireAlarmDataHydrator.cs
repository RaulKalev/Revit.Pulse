using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using Pulse.Core.Modules;
using Pulse.Core.Settings;

namespace Pulse.Modules.FireAlarm
{
    /// <summary>
    /// Adds Fire Alarm configuration and assignment data to a detached collection result.
    /// This type is intentionally free of Revit, WPF, service, and file-system dependencies.
    /// </summary>
    public sealed class FireAlarmDataHydrator : IModuleDataHydrator
    {
        public ModuleHydrationResult Hydrate(
            ModuleData data,
            ConfigurationSnapshot configuration,
            TopologyAssignmentsStore assignments,
            CancellationToken cancellationToken)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));
            if (assignments == null) throw new ArgumentNullException(nameof(assignments));

            FireAlarmPayload payload = data.GetPayload<FireAlarmPayload>();
            if (payload == null) return ModuleHydrationResult.Empty;

            cancellationToken.ThrowIfCancellationRequested();
            HydrateRoles(payload, assignments);
            HydrateConfiguration(payload, configuration, assignments);

            cancellationToken.ThrowIfCancellationRequested();
            AssignmentCleanup cleanup = HydrateSubCircuits(payload, assignments);
            if (cleanup == null) return ModuleHydrationResult.Empty;

            return new ModuleHydrationResult(
                new List<AssignmentCleanup> { cleanup }.AsReadOnly());
        }

        private static void HydrateRoles(
            FireAlarmPayload payload,
            TopologyAssignmentsStore assignments)
        {
            if (assignments.ModuleBlobs == null
                || !assignments.ModuleBlobs.TryGetValue(
                    FireAlarmDeviceRoleService.BlobKey,
                    out string json)
                || string.IsNullOrEmpty(json))
            {
                return;
            }

            try
            {
                Dictionary<string, string> roles =
                    JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
                if (roles == null) return;

                foreach (KeyValuePair<string, string> role in roles)
                {
                    DeviceRole parsed = DeviceRoles.Parse(role.Value);
                    if (parsed != DeviceRole.None)
                    {
                        payload.DeviceTypeRoles[DeviceRoles.NormalizeType(role.Key)] = parsed;
                    }
                }
            }
            catch (JsonException)
            {
                // Preserve existing behavior: corrupt optional role data does not fail refresh.
            }
        }

        private static void HydrateConfiguration(
            FireAlarmPayload payload,
            ConfigurationSnapshot configuration,
            TopologyAssignmentsStore assignments)
        {
            try
            {
                DeviceConfigStore deviceStore = configuration.DeviceConfig;
                FireAlarmDeviceConfig fireAlarmConfig =
                    configuration.GetModuleConfig<FireAlarmDeviceConfig>("FireAlarm");
                if (fireAlarmConfig?.ComplianceLimits != null)
                    payload.ComplianceLimits = fireAlarmConfig.ComplianceLimits;

                foreach (Core.SystemModel.Loop loop in payload.Loops)
                {
                    int capacity = ResolveLoopCapacity(
                        loop,
                        payload,
                        deviceStore,
                        assignments);
                    if (capacity > 0)
                        payload.LoopAddressCapacities[loop.EntityId] = capacity;
                }
            }
            catch (JsonException)
            {
                // Optional config remains at defaults when its cached JSON is unreadable.
            }
        }

        private static int ResolveLoopCapacity(
            Core.SystemModel.Loop loop,
            FireAlarmPayload payload,
            DeviceConfigStore deviceStore,
            TopologyAssignmentsStore assignments)
        {
            int capacity = 0;
            string loopConfigName;
            if (assignments.LoopAssignments != null
                && assignments.LoopAssignments.TryGetValue(loop.DisplayName, out loopConfigName)
                && !string.IsNullOrEmpty(loopConfigName))
            {
                LoopModuleConfig loopConfig = deviceStore.LoopModules?
                    .Find(item => item.Name == loopConfigName);
                if (loopConfig != null) capacity = loopConfig.AddressesPerLoop;
            }

            if (capacity > 0) return capacity;

            Core.SystemModel.Panel panel = payload.Panels
                .Find(item => item.EntityId == loop.PanelId);
            string panelConfigName;
            if (panel != null
                && assignments.PanelAssignments != null
                && assignments.PanelAssignments.TryGetValue(
                    panel.DisplayName,
                    out panelConfigName)
                && !string.IsNullOrEmpty(panelConfigName))
            {
                ControlPanelConfig panelConfig = deviceStore.ControlPanels?
                    .Find(item => item.Name == panelConfigName);
                if (panelConfig != null) capacity = panelConfig.AddressesPerLoop;
            }

            return capacity;
        }

        private static AssignmentCleanup HydrateSubCircuits(
            FireAlarmPayload payload,
            TopologyAssignmentsStore assignments)
        {
            if (assignments.ModuleBlobs == null
                || !assignments.ModuleBlobs.TryGetValue(
                    FireAlarmSubCircuitService.BlobKey,
                    out string originalJson)
                || string.IsNullOrEmpty(originalJson))
            {
                return null;
            }

            Dictionary<string, SubCircuit> subCircuits;
            try
            {
                subCircuits = JsonConvert.DeserializeObject<Dictionary<string, SubCircuit>>(
                    originalJson);
            }
            catch (JsonException)
            {
                return null;
            }

            if (subCircuits == null || subCircuits.Count == 0) return null;

            foreach (SubCircuit subCircuit in subCircuits.Values.Where(value => value != null))
            {
                if (subCircuit.DeviceElementIds == null)
                    subCircuit.DeviceElementIds = new List<int>();
            }

            var collectedElementIds = new HashSet<int>(payload.Devices
                .Where(device => device.RevitElementId.HasValue)
                .Select(device => (int)device.RevitElementId.Value));
            bool changed = false;

            foreach (SubCircuit subCircuit in subCircuits.Values.Where(value => value != null))
            {
                int before = subCircuit.DeviceElementIds.Count;
                subCircuit.DeviceElementIds.RemoveAll(
                    elementId => !collectedElementIds.Contains(elementId));
                changed |= before != subCircuit.DeviceElementIds.Count;
            }

            List<string> orphanIds = subCircuits
                .Where(pair => pair.Value == null
                    || !collectedElementIds.Contains(pair.Value.HostElementId))
                .Select(pair => pair.Key)
                .ToList();
            foreach (string orphanId in orphanIds)
            {
                subCircuits.Remove(orphanId);
                changed = true;
            }

            foreach (SubCircuit subCircuit in subCircuits.Values.Where(value => value != null))
                payload.SubCircuits.Add(subCircuit);

            if (!changed) return null;

            return new AssignmentCleanup(
                FireAlarmSubCircuitService.BlobKey,
                originalJson,
                JsonConvert.SerializeObject(subCircuits));
        }
    }
}
