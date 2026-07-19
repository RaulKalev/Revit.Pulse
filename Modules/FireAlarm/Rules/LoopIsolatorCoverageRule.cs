using System.Collections.Generic;
using Pulse.Core.Modules;
using Pulse.Core.Rules;

namespace Pulse.Modules.FireAlarm.Rules
{
    /// <summary>
    /// Warns when a loop carries more devices than a single short circuit may
    /// disable (<see cref="FireAlarmComplianceLimits.MaxDevicesBetweenIsolators"/>,
    /// default 32 — EN 54-14) yet contains no short-circuit isolator.
    ///
    /// This is a count-based presence check: true segment-level analysis (devices
    /// *between* isolators) requires wiring-order data the collector does not have,
    /// so a loop that has at least one isolator passes.  Isolator detection is
    /// role-first (<see cref="DeviceRole.Isolator"/>) with an "isol" keyword
    /// fallback for unmapped device types.
    ///
    /// Severity: Warning.
    /// </summary>
    public class LoopIsolatorCoverageRule : IRule
    {
        public string Name => "LoopIsolatorCoverage";
        public string Description => "Loop exceeds the short-circuit device limit but has no isolator.";
        public Severity DefaultSeverity => Severity.Warning;

        public IReadOnlyList<RuleResult> Evaluate(ModuleData data)
        {
            var results = new List<RuleResult>();
            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return results;

            var limits = fa.ComplianceLimits;
            if (limits == null || !limits.CheckLoopIsolatorCoverage || limits.MaxDevicesBetweenIsolators <= 0)
                return results;

            foreach (var loop in fa.Loops)
            {
                int count = loop.Devices.Count;
                if (count <= limits.MaxDevicesBetweenIsolators) continue;

                bool hasIsolator = false;
                foreach (var device in loop.Devices)
                {
                    if (SubCircuitRuleHelpers.IsIsolatorType(device.DeviceType, fa.DeviceTypeRoles))
                    {
                        hasIsolator = true;
                        break;
                    }
                }
                if (hasIsolator) continue;

                string panelName = fa.Panels.Find(p => p.EntityId == loop.PanelId)?.DisplayName ?? "?";

                results.Add(new RuleResult(
                    Name,
                    DefaultSeverity,
                    $"Loop '{loop.DisplayName}' on panel '{panelName}' has {count} devices but no " +
                    $"short-circuit isolator was found — a single short could disable more than " +
                    $"{limits.MaxDevicesBetweenIsolators} devices (EN 54-14). Add isolator modules, " +
                    "or assign the 'Isolator' role to the isolator device type in the Symbol Mapping window.",
                    loop.RevitElementId,
                    loop.EntityId));
            }

            return results;
        }
    }
}
