using System.Collections.Generic;
using Pulse.Core.Modules;
using Pulse.Core.Rules;

namespace Pulse.Modules.FireAlarm.Rules
{
    /// <summary>
    /// Flags devices that have no detection-zone assignment — but only in projects
    /// that use zones at all (at least one zone exists).  Projects without a zone
    /// parameter mapping, or where no device carries a zone value, produce no
    /// results, so existing models stay noise-free.
    ///
    /// Sounder/notification devices and SubCircuit members are exempt: they belong
    /// to alarm circuits, not detection zones.
    ///
    /// Severity: Warning.
    /// </summary>
    public class ZoneMissingRule : IRule
    {
        public string Name => "ZoneMissing";
        public string Description => "Device has no detection-zone assignment.";
        public Severity DefaultSeverity => Severity.Warning;

        public IReadOnlyList<RuleResult> Evaluate(ModuleData data)
        {
            var results = new List<RuleResult>();
            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return results;

            // Zones not in use → stay silent.
            if (fa.Zones == null || fa.Zones.Count == 0) return results;
            if (fa.ComplianceLimits != null && !fa.ComplianceLimits.CheckZoneMissing) return results;

            var nacMemberIds = new HashSet<long>();
            foreach (var sc in fa.SubCircuits)
                foreach (var id in sc.DeviceElementIds)
                    nacMemberIds.Add(id);

            foreach (var device in fa.Devices)
            {
                if (device.RevitElementId.HasValue && nacMemberIds.Contains(device.RevitElementId.Value))
                    continue;

                if (SubCircuitRuleHelpers.IsSounderType(device.DeviceType, fa.DeviceTypeRoles))
                    continue;

                if (!device.Properties.TryGetValue("_Zone", out string zone)
                    || string.IsNullOrWhiteSpace(zone))
                {
                    results.Add(new RuleResult(
                        Name,
                        DefaultSeverity,
                        $"Device '{device.DisplayName}' has no detection-zone assignment.",
                        device.RevitElementId,
                        device.EntityId));
                }
            }

            return results;
        }
    }
}
