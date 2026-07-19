using System;
using System.Collections.Generic;

namespace Pulse.Modules.FireAlarm
{
    /// <summary>
    /// Explicit functional role of a fire-alarm device type.
    /// Assigned per DeviceType in the Symbol Mapping window and used by
    /// validation rules instead of keyword matching on the type label.
    /// <see cref="None"/> means "not assigned" — rules fall back to their
    /// legacy keyword heuristics only when no roles are assigned at all.
    /// </summary>
    public enum DeviceRole
    {
        None = 0,
        Detector,
        ManualCallPoint,
        Sounder,
        Beacon,
        InputModule,
        OutputModule,
        Isolator,
        PsuFaultMonitor,
        Interface,
        Other,
    }

    /// <summary>
    /// Helpers for <see cref="DeviceRole"/>: stable storage names, user-facing
    /// display names, and the DeviceType-string normalisation shared by the
    /// Symbol Mapping window and the rule engine.
    /// </summary>
    public static class DeviceRoles
    {
        /// <summary>Placeholder key used when a device has no DeviceType value.</summary>
        public const string UnknownTypeKey = "(Unknown)";

        private static readonly Dictionary<DeviceRole, string> _displayNames = new Dictionary<DeviceRole, string>
        {
            { DeviceRole.None,            "" },
            { DeviceRole.Detector,        "Detector" },
            { DeviceRole.ManualCallPoint, "Manual Call Point" },
            { DeviceRole.Sounder,         "Sounder" },
            { DeviceRole.Beacon,          "Beacon" },
            { DeviceRole.InputModule,     "Input Module" },
            { DeviceRole.OutputModule,    "Output Module" },
            { DeviceRole.Isolator,        "Isolator" },
            { DeviceRole.PsuFaultMonitor, "PSU Fault Monitor" },
            { DeviceRole.Interface,       "Interface" },
            { DeviceRole.Other,           "Other" },
        };

        /// <summary>User-facing name for a role. Empty string for <see cref="DeviceRole.None"/>.</summary>
        public static string DisplayName(DeviceRole role)
            => _displayNames.TryGetValue(role, out var name) ? name : role.ToString();

        /// <summary>
        /// All assignable display names in dropdown order, starting with the
        /// "(None)" clear entry.
        /// </summary>
        public static IReadOnlyList<string> AllDisplayNames { get; } = BuildAllDisplayNames();

        /// <summary>The dropdown entry that clears a role assignment.</summary>
        public const string NoneDisplayName = "(None)";

        private static List<string> BuildAllDisplayNames()
        {
            var list = new List<string> { NoneDisplayName };
            foreach (var kvp in _displayNames)
            {
                if (kvp.Key != DeviceRole.None)
                    list.Add(kvp.Value);
            }
            return list;
        }

        /// <summary>
        /// Parses either a stable enum name (storage) or a display name (UI)
        /// back to a <see cref="DeviceRole"/>. Unknown values map to
        /// <see cref="DeviceRole.None"/> so stale blobs never throw.
        /// </summary>
        public static DeviceRole Parse(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value == NoneDisplayName)
                return DeviceRole.None;

            if (Enum.TryParse(value.Trim(), ignoreCase: true, out DeviceRole parsed))
                return parsed;

            foreach (var kvp in _displayNames)
            {
                if (string.Equals(kvp.Value, value.Trim(), StringComparison.OrdinalIgnoreCase))
                    return kvp.Key;
            }
            return DeviceRole.None;
        }

        /// <summary>
        /// Normalises a raw DeviceType string to the key used for role (and symbol)
        /// mappings: trimmed, with null/whitespace becoming <see cref="UnknownTypeKey"/>.
        /// Must match the grouping performed by the Symbol Mapping window.
        /// </summary>
        public static string NormalizeType(string deviceType)
            => string.IsNullOrWhiteSpace(deviceType) ? UnknownTypeKey : deviceType.Trim();
    }
}
