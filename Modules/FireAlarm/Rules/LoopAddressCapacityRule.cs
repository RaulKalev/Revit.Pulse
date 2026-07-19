using System.Collections.Generic;
using Pulse.Core.Modules;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Rules;

namespace Pulse.Modules.FireAlarm.Rules
{
    /// <summary>
    /// Flags loops whose device count approaches or exceeds the SLC address
    /// capacity of their assigned config (LoopModuleConfig first, panel
    /// ControlPanelConfig fallback — hydrated into
    /// <see cref="FireAlarmPayload.LoopAddressCapacities"/> by the pre-build hook,
    /// mirroring the Inspector gauge resolution).
    ///
    /// Loops without a resolvable config produce no results — assign a panel or
    /// loop-module config to activate the check.
    ///
    /// Severity: Warning at ≥ <see cref="MetricsThresholds.WarningFraction"/>
    /// utilisation, Error when the capacity is exceeded outright.
    /// </summary>
    public class LoopAddressCapacityRule : IRule
    {
        public string Name => "LoopAddressCapacity";
        public string Description => "Loop device count approaches or exceeds the assigned config's address capacity.";
        public Severity DefaultSeverity => Severity.Warning;

        public IReadOnlyList<RuleResult> Evaluate(ModuleData data)
        {
            var results = new List<RuleResult>();
            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return results;

            var limits = fa.ComplianceLimits;
            if (limits != null && !limits.CheckLoopAddressCapacity) return results;

            foreach (var loop in fa.Loops)
            {
                if (!fa.LoopAddressCapacities.TryGetValue(loop.EntityId, out int capacity) || capacity <= 0)
                    continue;

                int count = loop.Devices.Count;
                double fraction = (double)count / capacity;
                if (fraction < MetricsThresholds.WarningFraction) continue;

                string panelName = fa.Panels.Find(p => p.EntityId == loop.PanelId)?.DisplayName ?? "?";
                int percent = (int)System.Math.Round(fraction * 100);

                if (count > capacity)
                {
                    results.Add(new RuleResult(
                        Name,
                        Severity.Error,
                        $"Loop '{loop.DisplayName}' on panel '{panelName}' has {count} devices — " +
                        $"exceeds the {capacity}-address capacity of its assigned config. " +
                        "Move devices to another loop or assign a larger loop card.",
                        loop.RevitElementId,
                        loop.EntityId));
                }
                else
                {
                    results.Add(new RuleResult(
                        Name,
                        Severity.Warning,
                        $"Loop '{loop.DisplayName}' on panel '{panelName}' uses {count} of {capacity} " +
                        $"addresses ({percent} %) — approaching the assigned config's capacity.",
                        loop.RevitElementId,
                        loop.EntityId));
                }
            }

            return results;
        }
    }
}
