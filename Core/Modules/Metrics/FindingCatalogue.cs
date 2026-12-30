using System;
using System.Collections.Generic;

namespace Pulse.Core.Modules.Metrics
{
    /// <summary>
    /// What each check is called on the screen and what a designer does about a finding. The rules keep their own names,
    /// which are never shown.
    /// </summary>
    public static class FindingCatalogue
    {
        /// <summary>
        /// The share of devices without a value from which the parameter Pulse reads is the likelier cause than the
        /// devices.
        /// </summary>
        public const double WrongParameterShare = 0.5;

        private sealed class Entry
        {
            public string Label;
            public string WarningLabel;

            /// <summary>What a tick beside it says. "Devices without a panel" with a tick could mean either.</summary>
            public string OkLabel;
            public string Advice;
            public HealthFix Fix;

            /// <summary>The advice when most devices have no value.</summary>
            public string ParameterAdvice;
        }

        private static readonly Dictionary<string, Entry> Entries =
            new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase)
            {
                ["DuplicateAddress"] = new Entry
                {
                    Label  = "Duplicate addresses",
                    OkLabel = "No address is used twice",
                    Advice = "Two devices cannot have the same address. Click one of them to select it, then change its address in Revit.",
                },
                ["MissingAddress"] = new Entry
                {
                    Label  = "Devices without an address",
                    OkLabel = "Every device has an address",
                    Advice = "Click a device to select it, then fill in its address in Revit.",
                    ParameterAdvice = "Most devices have no address, so Pulse is probably reading the wrong parameter.",
                },
                ["MissingLoop"] = new Entry
                {
                    Label  = "Devices without a loop",
                    OkLabel = "Every device has a loop",
                    Advice = "Click a device to select it, then fill in its loop in Revit.",
                    ParameterAdvice = "Most devices have no loop, so Pulse is probably reading the wrong parameter.",
                },
                ["MissingPanel"] = new Entry
                {
                    Label  = "Devices without a panel",
                    OkLabel = "Every device has a panel",
                    Advice = "Click a device to select it, then fill in its panel in Revit.",
                    ParameterAdvice = "Most devices have no panel, so Pulse is probably reading the wrong parameter.",
                },
                ["MissingRequiredParameter"] = new Entry
                {
                    Label  = "Sounders on a loop without an address",
                    Advice = "A sounder on a loop needs an address like any other device. One on a NAC circuit does not.",
                },
                ["LoopAddressCapacity"] = new Entry
                {
                    Label        = "Loops with more devices than addresses",
                    WarningLabel = "Loops with few addresses left",
                    Advice       = "Move devices to another loop, or choose a larger type for the loop.",
                },
                ["AddressGap"] = new Entry
                {
                    Label  = "Loops with unused addresses in between",
                    Advice = "Nothing is wrong if you left the numbers free on purpose.",
                },
                ["LoopIsolatorCoverage"] = new Entry
                {
                    Label  = "Loops without a short-circuit isolator",
                    Advice = "Add isolators to the loop. If it has them already, give their device type the role Isolator in Symbols.",
                    Fix    = HealthFix.Symbols,
                },
                ["SubCircuitMissingTrigger"] = new Entry
                {
                    Label  = "NAC circuits that nothing triggers",
                    Advice = "The device that feeds the circuit is not on a loop. Put it on a loop, so that the panel can start the circuit.",
                },
                ["SubCircuitMissingFaultMonitor"] = new Entry
                {
                    Label  = "NAC power supplies without fault monitoring",
                    Advice = "Add an input module that monitors the power supply. If there is one already, give its device type the role PSU Fault Monitor in Symbols.",
                    Fix    = HealthFix.Symbols,
                },
                ["SubCircuitDuplicateMember"] = new Entry
                {
                    Label  = "Devices on more than one NAC circuit",
                    Advice = "A device can be on one circuit only. Remove it from the others.",
                },
                ["SubCircuitOrphanSounder"] = new Entry
                {
                    Label  = "Sounders without a loop or circuit",
                    Advice = "Nothing would start them in an alarm. Put them on a loop or add them to a NAC circuit.",
                },
                ["ZoneMissing"] = new Entry
                {
                    Label  = "Devices without a detection zone",
                    Advice = "Other devices in the project have a zone. Click a device to select it, then fill in its zone in Revit.",
                },
                ["ZoneDeviceCount"] = new Entry
                {
                    Label  = "Zones with too many devices",
                    Advice = "Split the zone, or change the limit in the device configurator.",
                    Fix    = HealthFix.DeviceConfigurator,
                },
                ["ZoneLevelSpan"] = new Entry
                {
                    Label  = "Zones over too many levels",
                    Advice = "Split the zone by level, or change the limit in the device configurator. Stairs and shafts may be one zone.",
                    Fix    = HealthFix.DeviceConfigurator,
                },

                // Lighting
                ["MissingController"] = new Entry
                {
                    Label  = "Luminaires without a controller",
                    OkLabel = "Every luminaire has a controller",
                    Advice = "Click a luminaire to select it, then fill in its controller in Revit.",
                    ParameterAdvice = "Most luminaires have no controller, so Pulse is probably reading the wrong parameter.",
                },
                ["MissingLine"] = new Entry
                {
                    Label  = "Luminaires without a line",
                    OkLabel = "Every luminaire has a line",
                    Advice = "Click a luminaire to select it, then fill in its line in Revit.",
                    ParameterAdvice = "Most luminaires have no line, so Pulse is probably reading the wrong parameter.",
                },
                ["LineAddressOverCapacity"] = new Entry
                {
                    Label  = "Lines with too many addresses",
                    OkLabel = "No line has too many addresses",
                    Advice = "Move luminaires to another line.",
                },
                ["LineCurrentOverCapacity"] = new Entry
                {
                    Label  = "Lines that draw too much current",
                    OkLabel = "No line draws too much current",
                    Advice = "Move luminaires to another line.",
                },

                // Calculated, not from a rule. They name the panel or loop themselves, so only the advice is here.
                ["CapacityAddresses"] = new Entry
                {
                    Advice = "Move devices to another loop, or choose a larger type.",
                },
                ["CapacityMa"] = new Entry
                {
                    Label        = "Loops close to the current limit",
                    Advice       = "Move devices to another loop, or choose a type that supplies more current.",
                },
                ["LoopImbalance"] = new Entry
                {
                    Advice = "Move devices to a loop with more room, so that both can still grow.",
                },
                ["BatteryPanelUnconfigured"] = new Entry
                {
                    Advice = "Choose a type for the panel and give the type a battery size in the device configurator.",
                    Fix    = HealthFix.DeviceConfigurator,
                },
                ["BatteryPsuUnconfigured"] = new Entry
                {
                    Advice = "Give the power supply a battery size in the device configurator.",
                    Fix    = HealthFix.DeviceConfigurator,
                },
                ["BatteryPanelPsuOverload"] = new Entry
                {
                    Advice = "Move devices to another panel, or choose a panel type with a larger power supply.",
                },
                ["BatteryPsuOverload"] = new Entry
                {
                    Advice = "Split the circuits over more power supplies, or choose a larger one.",
                },
                ["SubCircuitVDropLimit"] = new Entry
                {
                    Advice = "Shorten the circuit, choose a thicker wire, or change the limit in the circuit's details.",
                },
                ["SubCircuitLowVoltage"] = new Entry
                {
                    Advice = "Shorten the circuit or choose a thicker wire.",
                },
            };

        /// <summary>Checks that always have a row on a fire alarm system, also when nothing is wrong.</summary>
        public static readonly IReadOnlyList<string> FireAlarmBasics = new[]
        {
            "MissingPanel", "MissingLoop", "MissingAddress", "DuplicateAddress",
        };

        /// <summary>Checks that always have a row on a lighting system, also when nothing is wrong.</summary>
        public static readonly IReadOnlyList<string> LightingBasics = new[]
        {
            "MissingController", "MissingLine", "MissingAddress", "DuplicateAddress",
            "LineAddressOverCapacity", "LineCurrentOverCapacity",
        };

        /// <summary>The name of a check on the screen. A check that is not in the list keeps its own name.</summary>
        public static string LabelOf(string ruleName, HealthStatus status = HealthStatus.Error)
        {
            Entry entry;
            if (ruleName == null || !Entries.TryGetValue(ruleName, out entry) || entry.Label == null)
                return ruleName ?? string.Empty;
            if (status == HealthStatus.Ok) return entry.OkLabel ?? entry.Label;
            return status == HealthStatus.Warning && entry.WarningLabel != null
                ? entry.WarningLabel
                : entry.Label;
        }

        /// <summary>
        /// Fills in what to do about a finding, unless the finding says so itself.
        /// <paramref name="shareOfDevices"/> is how many of all devices it is about, from 0 to 1.
        /// </summary>
        public static void Explain(HealthIssueItem item, double shareOfDevices = 0)
        {
            Entry entry;
            if (item?.RuleName == null || !string.IsNullOrEmpty(item.Advice)) return;
            if (item.Status == HealthStatus.Ok && !item.IsNote && !item.IsSkipped) return;
            if (!Entries.TryGetValue(item.RuleName, out entry)) return;

            if (entry.ParameterAdvice != null && shareOfDevices >= WrongParameterShare)
            {
                item.Advice = entry.ParameterAdvice;
                item.Fix    = HealthFix.Parameters;
                return;
            }

            item.Advice = entry.Advice;
            item.Fix    = entry.Fix;
        }
    }
}
