using System;
using System.Collections.Generic;
using Pulse.Modules.FireAlarm;
using Pulse.Modules.Lighting;

namespace Pulse.Core.Modules.Setup
{
    /// <summary>Where a parameter stands in the parameters window.</summary>
    public enum ParameterGroup
    {
        /// <summary>Without it Pulse cannot put the devices in order.</summary>
        Needed,

        /// <summary>Pulse shows or works out more with it.</summary>
        Extra,

        /// <summary>Pulse writes the user's choices into it.</summary>
        Written,

        /// <summary>About the panels or controllers that are placed in the model.</summary>
        Panels
    }

    /// <summary>How the window calls a parameter and what it is good for.</summary>
    public sealed class ParameterText
    {
        internal ParameterText(ParameterGroup group, string title, string hint, bool isCategory = false)
        {
            Group = group;
            Title = title;
            Hint = hint;
            IsCategory = isCategory;
        }

        public ParameterGroup Group { get; }
        public string Title { get; }
        public string Hint { get; }

        /// <summary>True when a Revit category is chosen and not a parameter.</summary>
        public bool IsCategory { get; }
    }

    /// <summary>
    /// The logical parameters of the modules in the words of the user. The keys are stored in the models; the words here are
    /// only shown.
    /// </summary>
    public static class ParameterGuide
    {
        private static readonly Dictionary<string, ParameterText> FireAlarm =
            new Dictionary<string, ParameterText>(StringComparer.OrdinalIgnoreCase)
            {
                [FireAlarmParameterKeys.Panel] = new ParameterText(ParameterGroup.Needed,
                    "Panel", "The control panel a device belongs to."),
                [FireAlarmParameterKeys.Loop] = new ParameterText(ParameterGroup.Needed,
                    "Loop", "The loop a device is on."),
                [FireAlarmParameterKeys.Address] = new ParameterText(ParameterGroup.Needed,
                    "Address", "The number of a device on its loop."),
                [FireAlarmParameterKeys.DeviceType] = new ParameterText(ParameterGroup.Extra,
                    "Device type", "Names the device and gives it a symbol in the diagram."),
                [FireAlarmParameterKeys.CurrentDrawNormal] = new ParameterText(ParameterGroup.Extra,
                    "Current in normal state", "In mA. For the current of loops and for batteries."),
                [FireAlarmParameterKeys.CurrentDrawAlarm] = new ParameterText(ParameterGroup.Extra,
                    "Current in alarm", "In mA. For the current of loops and for batteries."),
                [FireAlarmParameterKeys.NominalVoltage] = new ParameterText(ParameterGroup.Extra,
                    "Supply voltage", "Of power supplies and output modules, for the voltage drop."),
                [FireAlarmParameterKeys.Zone] = new ParameterText(ParameterGroup.Extra,
                    "Zone", "The detection zone of a device."),
                [FireAlarmParameterKeys.DeviceId] = new ParameterText(ParameterGroup.Extra,
                    "Device ID", "Your own number for a device."),
                [FireAlarmParameterKeys.CircuitElementId] = new ParameterText(ParameterGroup.Extra,
                    "Circuit", "The element ID of the electrical circuit a device is on."),
                [FireAlarmParameterKeys.PanelConfig] = new ParameterText(ParameterGroup.Written,
                    "Panel type", "Gets the panel type you choose."),
                [FireAlarmParameterKeys.LoopModuleConfig] = new ParameterText(ParameterGroup.Written,
                    "Loop type", "Gets the loop type you choose."),
                [FireAlarmParameterKeys.PsuConfig] = new ParameterText(ParameterGroup.Written,
                    "Power supply", "Gets the power supply you choose for a NAC circuit."),
                [FireAlarmParameterKeys.Wire] = new ParameterText(ParameterGroup.Written,
                    "Wire", "Gets the wire you choose for a loop."),
                [FireAlarmParameterKeys.PanelElementCategory] = new ParameterText(ParameterGroup.Panels,
                    "Category", "The Revit category your control panels are in.", isCategory: true),
                [FireAlarmParameterKeys.PanelElementNameParam] = new ParameterText(ParameterGroup.Panels,
                    "Name of the panel", "The same name as the devices have for their panel."),
            };

        private static readonly Dictionary<string, ParameterText> Lighting =
            new Dictionary<string, ParameterText>(StringComparer.OrdinalIgnoreCase)
            {
                [LightingParameterKeys.Controller] = new ParameterText(ParameterGroup.Needed,
                    "Controller", "The controller a luminaire belongs to."),
                [LightingParameterKeys.Line] = new ParameterText(ParameterGroup.Needed,
                    "Line", "The DALI line a luminaire is on."),
                [LightingParameterKeys.Address] = new ParameterText(ParameterGroup.Needed,
                    "Address", "The number of a luminaire on its line."),
                [LightingParameterKeys.DeviceType] = new ParameterText(ParameterGroup.Extra,
                    "Device type", "Names the luminaire."),
                [LightingParameterKeys.CurrentDraw] = new ParameterText(ParameterGroup.Extra,
                    "Current", "In mA. For the current of the line."),
                [LightingParameterKeys.SystemType] = new ParameterText(ParameterGroup.Extra,
                    "System", "For example DALI, which Pulse takes when it is empty."),
                [LightingParameterKeys.DeviceId] = new ParameterText(ParameterGroup.Extra,
                    "Device ID", "Your own number for a luminaire."),
                [LightingParameterKeys.ControllerElementCategory] = new ParameterText(ParameterGroup.Panels,
                    "Category", "The Revit category your controllers are in.", isCategory: true),
                [LightingParameterKeys.ControllerElementNameParam] = new ParameterText(ParameterGroup.Panels,
                    "Name of the controller", "The same name as the luminaires have for their controller."),
            };

        /// <summary>The words for a key. A key added later is shown under its own name until it gets words.</summary>
        public static ParameterText For(string logicalName, bool isLighting, bool isRequired)
        {
            ParameterText text;
            if (logicalName != null && (isLighting ? Lighting : FireAlarm).TryGetValue(logicalName, out text)) return text;
            return new ParameterText(isRequired ? ParameterGroup.Needed : ParameterGroup.Extra, logicalName ?? string.Empty, string.Empty);
        }

        /// <summary>What a parameter for the key is likely to be called, in English and in Estonian.</summary>
        private static readonly Dictionary<string, string[]> LikelyNames =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                [FireAlarmParameterKeys.Panel]      = new[] { "panel", "keskseade", "keskus" },
                [FireAlarmParameterKeys.Loop]       = new[] { "loop", "ahel", "silmus" },
                [FireAlarmParameterKeys.Address]    = new[] { "address", "aadress" },
                [LightingParameterKeys.Controller]  = new[] { "controller", "kontroller" },
                [LightingParameterKeys.Line]        = new[] { "dali_line", "line", "liin" },
            };

        /// <summary>
        /// A parameter with a value on most elements whose name says it is the one, for when the chosen one is empty.
        /// Null when nothing fits clearly: then the user recognises it by the examples in the list.
        /// </summary>
        public static ScannedParameter Suggest(string logicalName, string defaultName, ParameterScan scan)
        {
            if (scan == null || scan.ScannedCount == 0) return null;

            ScannedParameter byDefault = scan.Find(defaultName);
            if (IsWellFilled(byDefault, scan)) return byDefault;

            string[] names;
            if (logicalName == null || !LikelyNames.TryGetValue(logicalName, out names)) return null;
            foreach (string name in names)
                foreach (ScannedParameter parameter in scan.Parameters)
                    if (IsWellFilled(parameter, scan)
                        && parameter.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                        return parameter;
            return null;
        }

        private static bool IsWellFilled(ScannedParameter parameter, ParameterScan scan)
            => parameter != null && parameter.Filled * 2 > scan.ScannedCount;

        /// <summary>The order in which the window shows the parameters of a group.</summary>
        public static IReadOnlyList<string> Order(bool isLighting)
            => new List<string>((isLighting ? Lighting : FireAlarm).Keys);
    }
}
