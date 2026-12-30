using System.Collections.Generic;
using Pulse.Core.Modules;
using Pulse.Core.Rules;

namespace Pulse.Modules.FireAlarm
{
    /// <summary>
    /// Rule pack containing all Fire Alarm validation rules.
    /// Evaluates each rule against the module data and appends results.
    /// </summary>
    public class FireAlarmRulePack : IRulePack
    {
        private readonly List<IRule> _rules;

        public IReadOnlyList<IRule> Rules => _rules;

        public FireAlarmRulePack()
        {
            _rules = new List<IRule>
            {
                new Rules.MissingPanelRule(),
                new Rules.MissingLoopRule(),
                new Rules.MissingAddressRule(),
                new Rules.DuplicateAddressRule(),
                new Rules.MissingRequiredParameterRule(),

                // ── SubCircuit rules (additive) ────────────────────────────────────────
                new Rules.SubCircuitMissingTriggerRule(),
                new Rules.SubCircuitMissingFaultMonitorRule(),
                new Rules.SubCircuitDuplicateMemberRule(),
                new Rules.SubCircuitOrphanSounderRule(),

                // ── Zone rules (silent unless the project uses zones) ──────────────────
                new Rules.ZoneMissingRule(),
                new Rules.ZoneDeviceCountRule(),
                new Rules.ZoneLevelSpanRule(),

                // ── Loop rules (capacity from assigned configs, gaps, isolators) ───────
                new Rules.LoopAddressCapacityRule(),
                new Rules.AddressGapRule(),
                new Rules.LoopIsolatorCoverageRule(),
            };
        }

        public void Evaluate(ModuleData data)
        {
            data.RuleResults.Clear();

            foreach (IRule rule in _rules)
            {
                var results = rule.Evaluate(data);
                if (results != null && results.Count > 0)
                {
                    data.RuleResults.AddRange(results);
                }
            }

            RemoveRepeatedFindings(data);
        }

        /// <summary>
        /// One thing that is wrong is one finding. The rule for required parameters looks at the same three values as the
        /// rules for the panel, the loop and the address, so a device without an address used to be counted twice. It keeps
        /// the one case they leave out: a sounder on a loop, which needs an address there. A sounder on a NAC circuit needs
        /// none, and one without a loop or circuit has a rule of its own.
        /// </summary>
        private static void RemoveRepeatedFindings(ModuleData data)
        {
            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return;

            var circuitMembers = new HashSet<long>();
            foreach (var circuit in fa.SubCircuits)
                foreach (var id in circuit.DeviceElementIds)
                    circuitMembers.Add(id);

            var soundersOnLoops = new HashSet<string>();
            foreach (var device in fa.Devices)
            {
                bool onLoop = !string.IsNullOrWhiteSpace(device.LoopId) && !device.LoopId.Contains("(No Loop)");
                bool onCircuit = device.RevitElementId.HasValue && circuitMembers.Contains(device.RevitElementId.Value);
                if (onLoop && !onCircuit && Pulse.Modules.FireAlarm.Rules.SubCircuitRuleHelpers.IsSounderType(device.DeviceType, fa.DeviceTypeRoles))
                    soundersOnLoops.Add(device.EntityId);
            }

            data.RuleResults.RemoveAll(finding =>
                finding.RuleName == "MissingRequiredParameter"
                && !(finding.ParameterKey == FireAlarmParameterKeys.Address
                     && finding.EntityId != null
                     && soundersOnLoops.Contains(finding.EntityId)));
        }
    }
}
