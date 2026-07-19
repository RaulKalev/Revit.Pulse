using System.Collections.Generic;
using Pulse.Core.SystemModel;

namespace Pulse.Modules.FireAlarm
{
    /// <summary>
    /// Module-specific payload for the Fire Alarm module.
    /// Attached to <see cref="Pulse.Core.Modules.ModuleData.Payload"/> by
    /// <see cref="FireAlarmCollector"/> and consumed by topology builders, rules,
    /// BOQ providers, and (via cast) by UI ViewModels.
    ///
    /// Access via <c>data.GetPayload&lt;FireAlarmPayload&gt;()</c>.
    /// Returns null for any non-FA <see cref="Pulse.Core.Modules.ModuleData"/>.
    /// </summary>
    public sealed class FireAlarmPayload
    {
        /// <summary>All panels discovered by the collector.</summary>
        public List<Panel> Panels { get; } = new List<Panel>();

        /// <summary>All loops discovered by the collector.</summary>
        public List<Loop> Loops { get; } = new List<Loop>();

        /// <summary>All zones discovered by the collector (may be empty).</summary>
        public List<Zone> Zones { get; } = new List<Zone>();

        /// <summary>All devices discovered by the collector.</summary>
        public List<AddressableDevice> Devices { get; } = new List<AddressableDevice>();

        /// <summary>
        /// SubCircuits hydrated from <see cref="Core.Settings.TopologyAssignmentsStore"/>
        /// by <see cref="FireAlarmDataHydrator"/>. Empty by default — safe if no
        /// SubCircuits exist yet.
        /// </summary>
        public List<SubCircuit> SubCircuits { get; } = new List<SubCircuit>();

        /// <summary>
        /// Normalised DeviceType → <see cref="DeviceRole"/> assignments hydrated from
        /// the detached assignment snapshot by <see cref="FireAlarmDataHydrator"/>.
        /// Empty when no roles have been assigned — rules then fall back to their
        /// legacy keyword heuristics.
        /// </summary>
        public Dictionary<string, DeviceRole> DeviceTypeRoles { get; }
            = new Dictionary<string, DeviceRole>(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Compliance thresholds for the zone rules, hydrated from the machine-wide
        /// device config during data hydration. Never null — defaults apply when
        /// the config has not been customised.
        /// </summary>
        public FireAlarmComplianceLimits ComplianceLimits { get; set; }
            = new FireAlarmComplianceLimits();

        /// <summary>
        /// Loop EntityId → SLC address capacity, hydrated during data hydration
        /// from the loop's assigned <see cref="Core.Settings.LoopModuleConfig"/>
        /// (preferred) or its panel's <see cref="Core.Settings.ControlPanelConfig"/>
        /// (fallback) — the same resolution the Inspector gauges use. Loops with no
        /// resolvable config are absent, so the capacity rule stays silent for them.
        /// </summary>
        public Dictionary<string, int> LoopAddressCapacities { get; }
            = new Dictionary<string, int>(System.StringComparer.Ordinal);
    }
}
