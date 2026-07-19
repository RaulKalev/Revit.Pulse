using System.Collections.Generic;
using Pulse.Core.Modules;
using Pulse.Core.Rules;

namespace Pulse.Modules.FireAlarm.Rules
{
    /// <summary>
    /// Flags detection zones whose device count exceeds the configured maximum
    /// (<see cref="FireAlarmComplianceLimits.MaxDevicesPerZone"/>, default 32 —
    /// EN 54-14 guidance for automatic detectors per zone).
    ///
    /// One result per over-limit zone (zone-level finding — no single element id).
    ///
    /// Severity: Warning.
    /// </summary>
    public class ZoneDeviceCountRule : IRule
    {
        public string Name => "ZoneDeviceCount";
        public string Description => "Detection zone exceeds the configured maximum device count.";
        public Severity DefaultSeverity => Severity.Warning;

        public IReadOnlyList<RuleResult> Evaluate(ModuleData data)
        {
            var results = new List<RuleResult>();
            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return results;
            if (fa.Zones == null || fa.Zones.Count == 0) return results;

            var limits = fa.ComplianceLimits;
            if (limits == null || !limits.CheckZoneDeviceCount || limits.MaxDevicesPerZone <= 0)
                return results;

            foreach (var zone in fa.Zones)
            {
                int count = zone.DeviceIds.Count;
                if (count <= limits.MaxDevicesPerZone) continue;

                results.Add(new RuleResult(
                    Name,
                    DefaultSeverity,
                    $"Zone '{zone.DisplayName}' contains {count} devices — exceeds the configured " +
                    $"maximum of {limits.MaxDevicesPerZone} per detection zone (EN 54-14). " +
                    "Split the zone or adjust the limit in the device configuration.",
                    elementId: null,
                    entityId: zone.EntityId));
            }

            return results;
        }
    }
}
