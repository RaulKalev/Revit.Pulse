using System.Collections.Generic;
using Newtonsoft.Json;
using Pulse.Core.Settings;

namespace Pulse.Modules.FireAlarm
{
    /// <summary>
    /// Hardware device configuration for the Fire Alarm module.
    /// Contains the control panel library, loop module library, and wire library
    /// used by the Fire Alarm system.
    ///
    /// Stored as a JSON blob in
    /// <see cref="DeviceConfigStore.ModuleConfigBlobs"/>["FireAlarm"] and
    /// accessed via <see cref="DeviceConfigService.LoadModuleConfig{T}"/> /
    /// <see cref="DeviceConfigService.SaveModuleConfig"/>.
    ///
    /// The legacy top-level <c>ControlPanels</c>, <c>LoopModules</c>, and <c>Wires</c>
    /// fields on <see cref="DeviceConfigStore"/> remain for backward compatibility
    /// with existing consumers until those are migrated to read from this type.
    /// </summary>
    public class FireAlarmDeviceConfig : IModuleDeviceConfig
    {
        public string ModuleId => "FireAlarm";

        [JsonProperty("controlPanels")]
        public List<ControlPanelConfig> ControlPanels { get; set; } = new List<ControlPanelConfig>();

        [JsonProperty("loopModules")]
        public List<LoopModuleConfig> LoopModules { get; set; } = new List<LoopModuleConfig>();

        [JsonProperty("wires")]
        public List<WireConfig> Wires { get; set; } = new List<WireConfig>();

        /// <summary>User-defined ancillary NAC/sounder PSU definitions.</summary>
        [JsonProperty("psuUnits")]
        public List<PsuConfig> PsuUnits { get; set; } = new List<PsuConfig>();

        /// <summary>Compliance thresholds used by the zone/loop validation rules.</summary>
        [JsonProperty("complianceLimits")]
        public FireAlarmComplianceLimits ComplianceLimits { get; set; } = new FireAlarmComplianceLimits();
    }

    /// <summary>
    /// Configurable compliance thresholds for Fire Alarm validation rules
    /// (EN 54-14 detection-zone limits). Machine-wide — lives in the device
    /// config JSON next to the hardware libraries. Each check can be disabled
    /// individually; a limit of 0 also disables its check.
    /// </summary>
    public class FireAlarmComplianceLimits
    {
        /// <summary>Maximum devices per detection zone (EN 54-14 guidance: 32). 0 disables the check.</summary>
        [JsonProperty("maxDevicesPerZone")]
        public int MaxDevicesPerZone { get; set; } = 32;

        /// <summary>
        /// Maximum number of building levels a single zone may span (typically 1 —
        /// stairwell/shaft zones are the legitimate exception). 0 disables the check.
        /// </summary>
        [JsonProperty("maxZoneSpanLevels")]
        public int MaxZoneSpanLevels { get; set; } = 1;

        /// <summary>Enable the "device has no zone" check (only fires when the project uses zones).</summary>
        [JsonProperty("checkZoneMissing")]
        public bool CheckZoneMissing { get; set; } = true;

        /// <summary>Enable the per-zone device-count check.</summary>
        [JsonProperty("checkZoneDeviceCount")]
        public bool CheckZoneDeviceCount { get; set; } = true;

        /// <summary>Enable the zone level-span check.</summary>
        [JsonProperty("checkZoneLevelSpan")]
        public bool CheckZoneLevelSpan { get; set; } = true;

        /// <summary>
        /// Maximum devices that may be lost to a single short circuit before an
        /// isolator is expected on the loop (EN 54-14 guidance: 32).
        /// 0 disables the isolator-coverage check.
        /// </summary>
        [JsonProperty("maxDevicesBetweenIsolators")]
        public int MaxDevicesBetweenIsolators { get; set; } = 32;

        /// <summary>Enable the loop address-capacity check (assigned config vs device count).</summary>
        [JsonProperty("checkLoopAddressCapacity")]
        public bool CheckLoopAddressCapacity { get; set; } = true;

        /// <summary>Enable the address-gap detection check (Info severity).</summary>
        [JsonProperty("checkAddressGaps")]
        public bool CheckAddressGaps { get; set; } = true;

        /// <summary>Enable the loop isolator-coverage check.</summary>
        [JsonProperty("checkLoopIsolatorCoverage")]
        public bool CheckLoopIsolatorCoverage { get; set; } = true;
    }
}
