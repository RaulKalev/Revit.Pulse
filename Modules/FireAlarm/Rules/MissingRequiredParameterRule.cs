using System.Collections.Generic;
using Pulse.Core.Modules;
using Pulse.Core.Rules;

namespace Pulse.Modules.FireAlarm.Rules
{
    /// <summary>
    /// Flags devices where required parameters (Panel, Loop, Address) have no value.
    /// Unlike MissingPanelRule and MissingLoopRule which check entity assignment,
    /// this rule checks whether the raw parameter values were populated in Revit.
    /// </summary>
    public class MissingRequiredParameterRule : IRule
    {
        public string Name => "MissingRequiredParameter";
        public string Description => "A required parameter value is missing on a device.";
        public Severity DefaultSeverity => Severity.Warning;

        /// <summary>
        /// The logical parameter keys that are considered required.
        /// </summary>
        private static readonly string[] RequiredKeys = new[]
        {
            FireAlarmParameterKeys.Panel,
            FireAlarmParameterKeys.Loop,
            FireAlarmParameterKeys.Address,
        };

        public IReadOnlyList<RuleResult> Evaluate(ModuleData data)
        {
            var results = new List<RuleResult>();
            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return results;

            foreach (var device in fa.Devices)
            {
                foreach (string key in RequiredKeys)
                {
                    // Use the typed fields directly
                    string value = null;
                    switch (key)
                    {
                        case FireAlarmParameterKeys.Panel:
                            value = device.PanelId;
                            break;
                        case FireAlarmParameterKeys.Loop:
                            value = device.LoopId;
                            break;
                        case FireAlarmParameterKeys.Address:
                            value = device.Address;
                            break;
                    }

                    if (string.IsNullOrWhiteSpace(value) || value.StartsWith("(No "))
                    {
                        results.Add(new RuleResult(
                            Name,
                            DefaultSeverity,
                            $"This device has no {key.ToLowerInvariant()}.",
                            device.RevitElementId,
                            device.EntityId)
                        {
                            ParameterKey = key,
                        });
                    }
                }
            }

            return results;
        }
    }
}
