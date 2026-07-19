using System;
using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Modules;
using Pulse.Core.Rules;

namespace Pulse.Modules.FireAlarm.Rules
{
    /// <summary>
    /// Flags detection zones whose member devices sit on more building levels than
    /// <see cref="FireAlarmComplianceLimits.MaxZoneSpanLevels"/> allows (default 1 —
    /// EN 54-14 expects a zone to stay within one storey; stairwells and shafts are
    /// the legitimate exception, so the message asks for verification rather than
    /// declaring an error).
    ///
    /// Devices without level information are ignored for the span calculation.
    ///
    /// Severity: Warning.
    /// </summary>
    public class ZoneLevelSpanRule : IRule
    {
        public string Name => "ZoneLevelSpan";
        public string Description => "Detection zone spans more building levels than allowed.";
        public Severity DefaultSeverity => Severity.Warning;

        public IReadOnlyList<RuleResult> Evaluate(ModuleData data)
        {
            var results = new List<RuleResult>();
            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return results;
            if (fa.Zones == null || fa.Zones.Count == 0) return results;

            var limits = fa.ComplianceLimits;
            if (limits == null || !limits.CheckZoneLevelSpan || limits.MaxZoneSpanLevels <= 0)
                return results;

            // Device entity id → level name lookup.
            var levelByDevice = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var device in fa.Devices)
            {
                if (!string.IsNullOrWhiteSpace(device.LevelName))
                    levelByDevice[device.EntityId] = device.LevelName.Trim();
            }

            foreach (var zone in fa.Zones)
            {
                var levels = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string deviceId in zone.DeviceIds)
                {
                    if (levelByDevice.TryGetValue(deviceId, out string level))
                        levels.Add(level);
                }

                if (levels.Count <= limits.MaxZoneSpanLevels) continue;

                string levelList = string.Join(", ", levels.Take(6))
                                   + (levels.Count > 6 ? ", …" : string.Empty);

                results.Add(new RuleResult(
                    Name,
                    DefaultSeverity,
                    $"Zone '{zone.DisplayName}' spans {levels.Count} levels ({levelList}) — " +
                    $"more than the configured maximum of {limits.MaxZoneSpanLevels}. " +
                    "Verify this is intentional (stairwell/shaft zones excepted).",
                    elementId: null,
                    entityId: zone.EntityId));
            }

            return results;
        }
    }
}
