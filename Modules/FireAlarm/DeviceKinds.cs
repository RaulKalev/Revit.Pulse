using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Pulse.Core.Graph.Canvas;
using Pulse.Core.Settings;
using Pulse.Core.SystemModel;

namespace Pulse.Modules.FireAlarm
{
    /// <summary>
    /// Picks one of Pulse's own symbols for a device type, so that the diagram reads before anybody has chosen a symbol.
    /// The role the user gave the type decides first, then the words in the name of the type and of its family, in
    /// Estonian or in English. What it cannot tell stays without a symbol.
    /// </summary>
    public static class DeviceKinds
    {
        private static readonly string[] CallPoint =
        {
            "kasiteadusti", "teadustusnupp", "tulekahjunupp", "hairenupp", "valjumisnupp",
            "call point", "callpoint", "break glass", "pull station", "mcp"
        };
        private static readonly string[] Line      = { "konventsionaal", "liinimoodul", "conventional", "zone module", "zone monitor" };
        private static readonly string[] Output    = { "valjund", "output", "relay", "relee", "control module" };
        private static readonly string[] Input     = { "sisend", "input", "monitor module" };
        private static readonly string[] Smoke     = { "suits", "smoke", "optical", "optiline", "multisensor", "multi-sensor", "multi sensor" };
        private static readonly string[] Heat      = { "temperatuur", "soojus", "heat", "thermal", "termo" };
        private static readonly string[] Rise      = { "diff", "rate of rise", "rate-of-rise", "ror" };
        private static readonly string[] Detector  = { "andur", "detector" };
        private static readonly string[] Module    = { "moodul", "module" };
        private static readonly string[] Sound     = { "sireen", "siren", "sounder", "hairesead", "bell", "kell", "horn" };
        private static readonly string[] Light     = { "vilku", "beacon", "strobe", "flash" };
        private static readonly string[] Power     = { "toiteplokk", "toiteallik", "power supply", "psu" };

        /// <summary>The name of the built-in symbol for a device type, or null when nothing says what it is.</summary>
        public static string SymbolFor(string deviceType, string family = null, DeviceRole role = DeviceRole.None)
        {
            string byType = FromWords(Plain(deviceType), role);
            return byType ?? FromWords(Plain(family) + " " + Plain(deviceType), role) ?? FromRole(role);
        }

        /// <summary>The same for a device of the model, with the roles the user gave the types.</summary>
        public static string SymbolFor(AddressableDevice device, IReadOnlyDictionary<string, DeviceRole> roles)
        {
            if (device == null) return null;
            DeviceRole role = DeviceRole.None;
            roles?.TryGetValue(DeviceRoles.NormalizeType(device.DeviceType), out role);
            device.Properties.TryGetValue("_FamilyName", out string family);
            return SymbolFor(device.DeviceType, family, role);
        }

        private static string FromWords(string text, DeviceRole role)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            bool sound = Has(text, Sound), light = Has(text, Light), smoke = Has(text, Smoke), heat = Has(text, Heat);

            switch (role)
            {
                case DeviceRole.Detector:
                    return DetectorSymbol(text, smoke, heat, sound) ?? BuiltInSymbols.SmokeDetector;
                case DeviceRole.ManualCallPoint: return BuiltInSymbols.ManualCallPoint;
                case DeviceRole.Sounder:
                case DeviceRole.Beacon:
                    return light || role == DeviceRole.Beacon ? BuiltInSymbols.SirenBeacon : BuiltInSymbols.Siren;
                case DeviceRole.OutputModule: return BuiltInSymbols.OutputModule;
                case DeviceRole.InputModule:
                case DeviceRole.PsuFaultMonitor:
                    return Has(text, Line) ? BuiltInSymbols.LineModule : BuiltInSymbols.InputModule;
                case DeviceRole.Isolator:
                case DeviceRole.Interface:
                case DeviceRole.Other:
                    return null;
            }

            if (Has(text, CallPoint)) return BuiltInSymbols.ManualCallPoint;

            // "Conventional smoke detector" and "detector with relay output" are detectors, not modules
            bool detector = (smoke || heat || Has(text, Detector)) && !Has(text, Module);
            if (detector) return DetectorSymbol(text, smoke, heat, sound);
            if (Has(text, Line)) return BuiltInSymbols.LineModule;
            if (Has(text, Output)) return BuiltInSymbols.OutputModule;
            if (Has(text, Input)) return BuiltInSymbols.InputModule;
            if (sound || light) return light ? BuiltInSymbols.SirenBeacon : BuiltInSymbols.Siren;
            if (Has(text, Power)) return BuiltInSymbols.PowerSupply;
            return null;
        }

        private static string DetectorSymbol(string text, bool smoke, bool heat, bool sound)
        {
            if (smoke || (!heat && sound)) return sound ? BuiltInSymbols.SmokeDetectorSounder : BuiltInSymbols.SmokeDetector;
            if (!heat) return null;
            return Has(text, Rise) ? BuiltInSymbols.HeatDetectorDifferential : BuiltInSymbols.HeatDetector;
        }

        private static string FromRole(DeviceRole role)
        {
            switch (role)
            {
                case DeviceRole.Detector:        return BuiltInSymbols.SmokeDetector;
                case DeviceRole.ManualCallPoint: return BuiltInSymbols.ManualCallPoint;
                case DeviceRole.Sounder:         return BuiltInSymbols.Siren;
                case DeviceRole.Beacon:          return BuiltInSymbols.SirenBeacon;
                case DeviceRole.InputModule:
                case DeviceRole.PsuFaultMonitor: return BuiltInSymbols.InputModule;
                case DeviceRole.OutputModule:    return BuiltInSymbols.OutputModule;
                default:                         return null;
            }
        }

        /// <summary>
        /// What a device does on its loop. Sirens and modules are drawn one by one, detectors in a row of the same kind
        /// are shortened, and a loop takes its colour from what most of its devices do.
        /// </summary>
        public static DeviceDuty DutyOf(string builtInSymbol)
        {
            switch (builtInSymbol)
            {
                case BuiltInSymbols.Siren:
                case BuiltInSymbols.SirenBeacon:
                case BuiltInSymbols.SmokeDetectorSounder:
                    return DeviceDuty.Alarm;
                case BuiltInSymbols.OutputModule:
                    return DeviceDuty.Control;
                case BuiltInSymbols.InputModule:
                case BuiltInSymbols.InputModulePowerSupply:
                case BuiltInSymbols.LineModule:
                case BuiltInSymbols.LineModuleHeatCable:
                case BuiltInSymbols.PowerSupply:
                    return DeviceDuty.Monitor;
                default:
                    return DeviceDuty.Detection;
            }
        }

        /// <summary>
        /// Whether four or more in a row are drawn as the first and the last with dots between them. Sirens and modules
        /// are not: each of them is somewhere or does something of its own.
        /// </summary>
        public static bool CanShorten(string builtInSymbol)
            => builtInSymbol == BuiltInSymbols.SmokeDetectorSounder || DutyOf(builtInSymbol) == DeviceDuty.Detection;

        // ── Words ───────────────────────────────────────────────────────────

        /// <summary>A short word such as "mcp" or "kell" counts only on its own, not inside another word.</summary>
        private static bool Has(string text, IEnumerable<string> words)
            => words.Any(word => word.Length > 4 || word == "diff" || word == "heat"
                ? text.Contains(word)
                : text.Split(' ', '-').Contains(word));

        /// <summary>Small letters without accents, and a space for every sign between the words.</summary>
        private static string Plain(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var plain = new StringBuilder();
            foreach (char letter in text.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(letter) == UnicodeCategory.NonSpacingMark) continue;
                plain.Append(char.IsLetterOrDigit(letter) || letter == '-' ? char.ToLowerInvariant(letter) : ' ');
            }
            return string.Join(" ", plain.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
