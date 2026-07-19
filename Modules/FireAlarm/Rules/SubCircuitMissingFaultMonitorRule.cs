using System.Collections.Generic;
using Pulse.Core.Modules;
using Pulse.Core.Rules;

namespace Pulse.Modules.FireAlarm.Rules
{
    /// <summary>
    /// Warns when SubCircuits exist in the project but no PSU fault input monitoring
    /// module is detectable.
    ///
    /// A SubCircuit sounder line should have its PSU monitored by an input module
    /// on a loop.
    ///
    /// Detection is role-first: when any device roles are assigned (Symbol Mapping
    /// window), the rule looks for a device type with the
    /// <see cref="DeviceRole.PsuFaultMonitor"/> role. Only when no roles are
    /// assigned at all does it fall back to the legacy keyword heuristic, so
    /// existing projects keep working unchanged.
    ///
    /// Severity: Warning.
    /// </summary>
    public class SubCircuitMissingFaultMonitorRule : IRule
    {
        // Legacy fallback: keywords that suggest a device is intended as a PSU/fault monitor.
        private static readonly string[] _faultKeywords =
        {
            "psu", "fault", "monitor", "input", "sounder fault", "nac monitor"
        };

        public string Name => "SubCircuitMissingFaultMonitor";
        public string Description => "SubCircuits exist but no PSU fault monitoring input device was found.";
        public Severity DefaultSeverity => Severity.Warning;

        public IReadOnlyList<RuleResult> Evaluate(ModuleData data)
        {
            var results = new List<RuleResult>();
            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return results;

            if (fa.SubCircuits == null || fa.SubCircuits.Count == 0)
                return results;

            bool rolesAssigned = fa.DeviceTypeRoles != null && fa.DeviceTypeRoles.Count > 0;

            bool hasFaultMonitor = rolesAssigned
                ? HasDeviceWithFaultMonitorRole(fa)
                : HasDeviceMatchingKeywords(fa);

            if (!hasFaultMonitor)
            {
                string hint = rolesAssigned
                    ? "No device type has the 'PSU Fault Monitor' role. Assign the role in the " +
                      "Symbol Mapping window to the input module that monitors each PSU/NAC circuit."
                    : "No device with a PSU/fault monitoring role could be detected (keyword match). " +
                      "Assign device roles in the Symbol Mapping window for reliable checking.";

                results.Add(new RuleResult(
                    Name,
                    DefaultSeverity,
                    $"{fa.SubCircuits.Count} SubCircuit(s) found but no PSU fault monitoring input module " +
                    $"was detected in the system. {hint}",
                    elementId: null,
                    entityId: null));
            }

            return results;
        }

        private static bool HasDeviceWithFaultMonitorRole(FireAlarmPayload fa)
        {
            foreach (var device in fa.Devices)
            {
                if (fa.DeviceTypeRoles.TryGetValue(DeviceRoles.NormalizeType(device.DeviceType), out var role)
                    && role == DeviceRole.PsuFaultMonitor)
                    return true;
            }
            return false;
        }

        private static bool HasDeviceMatchingKeywords(FireAlarmPayload fa)
        {
            foreach (var device in fa.Devices)
            {
                string typeLabel = (device.DeviceType ?? string.Empty).ToLowerInvariant();
                foreach (string keyword in _faultKeywords)
                {
                    if (typeLabel.Contains(keyword))
                        return true;
                }
            }
            return false;
        }
    }
}
