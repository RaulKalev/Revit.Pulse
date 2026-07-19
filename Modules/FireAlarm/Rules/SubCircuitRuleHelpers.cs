using System.Collections.Generic;

namespace Pulse.Modules.FireAlarm.Rules
{
    /// <summary>
    /// Shared utilities for SubCircuit-aware validation rules.
    /// </summary>
    internal static class SubCircuitRuleHelpers
    {
        private static readonly string[] _sounderKeywords =
        {
            "sounder", "nac", "notification", "horn", "bell", "siren",
            "speaker", "strobe", "annunciator", "buzzer"
        };

        /// <summary>
        /// Returns true when the device type indicates a notification appliance
        /// (sounder, strobe, horn, etc.) that lives on a NAC/SubCircuit rather than
        /// on an addressable loop.  These devices do not require Panel / Loop / Address
        /// parameters — they are validated by the SubCircuit rules instead.
        ///
        /// An explicit <see cref="DeviceRole"/> assignment for the type always wins:
        /// <see cref="DeviceRole.Sounder"/> / <see cref="DeviceRole.Beacon"/> → true,
        /// any other assigned role → false.  Types without an assigned role fall back
        /// to keyword matching so unmapped projects behave as before.
        /// </summary>
        public static bool IsSounderType(string deviceType, IReadOnlyDictionary<string, DeviceRole> roles)
        {
            if (roles != null
                && roles.TryGetValue(DeviceRoles.NormalizeType(deviceType), out var role)
                && role != DeviceRole.None)
            {
                return role == DeviceRole.Sounder || role == DeviceRole.Beacon;
            }
            return IsSounderType(deviceType);
        }

        /// <summary>Keyword-only variant used when no role data is available.</summary>
        public static bool IsSounderType(string deviceType)
        {
            if (string.IsNullOrWhiteSpace(deviceType)) return false;
            string lower = deviceType.ToLowerInvariant();
            foreach (string keyword in _sounderKeywords)
                if (lower.Contains(keyword)) return true;
            return false;
        }

        /// <summary>
        /// Returns true when the device type indicates a short-circuit isolator.
        /// An explicit <see cref="DeviceRole"/> assignment always wins
        /// (<see cref="DeviceRole.Isolator"/> → true, any other assigned role → false);
        /// unmapped types fall back to a "isol" keyword match, which covers
        /// "Isolator", "Isolation module", and Estonian "Isolaator".
        /// </summary>
        public static bool IsIsolatorType(string deviceType, IReadOnlyDictionary<string, DeviceRole> roles)
        {
            if (roles != null
                && roles.TryGetValue(DeviceRoles.NormalizeType(deviceType), out var role)
                && role != DeviceRole.None)
            {
                return role == DeviceRole.Isolator;
            }

            return !string.IsNullOrWhiteSpace(deviceType)
                && deviceType.ToLowerInvariant().Contains("isol");
        }
    }
}
