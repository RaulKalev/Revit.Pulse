using System;
using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Settings;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Pulse.Modules.Lighting;

namespace Pulse.Core.Modules.Setup
{
    /// <summary>What a set-up step is about. The window decides from it where its button leads.</summary>
    public enum SetupStepKind
    {
        /// <summary>The model has no elements in the category Pulse reads.</summary>
        NoDevices,

        /// <summary>A parameter Pulse needs has no value on (nearly) any device.</summary>
        EmptyParameter,

        /// <summary>Panels or loops have no type, so their capacity is not known.</summary>
        NoTypes,

        /// <summary>Device types have no symbol in the diagram.</summary>
        NoSymbols
    }

    /// <summary>One thing that is left to set up, said the way it is shown.</summary>
    public sealed class SetupStep
    {
        public SetupStepKind Kind { get; set; }

        /// <summary>What is missing.</summary>
        public string Title { get; set; }

        /// <summary>Why it matters or where Pulse looked.</summary>
        public string Text { get; set; }

        /// <summary>What the button says.</summary>
        public string Action { get; set; }

        /// <summary>The logical keys of the parameters without a value.</summary>
        public IReadOnlyList<string> ParameterKeys { get; set; } = Array.Empty<string>();

        /// <summary>The panel or loop to start with.</summary>
        public string EntityId { get; set; }

        /// <summary>True when there are no types to choose from yet.</summary>
        public bool LibraryIsEmpty { get; set; }
    }

    /// <summary>
    /// Looks at what Pulse read from the model and tells what is left to set up, the most important first. Without it, a
    /// parameter that is mapped wrongly looks like hundreds of separate warnings.
    /// </summary>
    public static class SetupGuide
    {
        /// <summary>The share of devices without a value from which the parameter is taken to be the wrong one.</summary>
        public const double EmptyShare = 0.9;

        /// <summary>With fewer devices than this, an empty value is more likely work that is not done yet.</summary>
        public const int FewestDevices = 3;

        public static IReadOnlyList<SetupStep> Build(
            ModuleData data,
            ModuleSettings settings,
            TopologyAssignmentsStore assignments,
            DeviceConfigStore library)
        {
            var steps = new List<SetupStep>();
            if (data == null) return steps;

            var fireAlarm = data.GetPayload<FireAlarmPayload>();
            var lighting  = data.GetPayload<LightingPayload>();
            List<AddressableDevice> devices = fireAlarm?.Devices ?? lighting?.Devices;
            if (devices == null) return steps;

            string noun = lighting != null ? "luminaires" : "devices";
            if (devices.Count == 0)
            {
                string categories = Quoted(settings?.GetDistinctCategories());
                steps.Add(new SetupStep
                {
                    Kind   = SetupStepKind.NoDevices,
                    Title  = $"No {noun} found in this model",
                    Text   = categories.Length > 0
                        ? $"Pulse looks in the category {categories}. Choose the category your {noun} are in, or place them in Revit and refresh."
                        : $"Choose the category your {noun} are in.",
                    Action = "Choose category",
                });
                return steps;
            }

            SetupStep parameters = lighting != null
                ? EmptyParameters(devices, settings, noun,
                    Reading(LightingParameterKeys.Controller, "controller", HasPanel),
                    Reading(LightingParameterKeys.Line, "line", HasLoop),
                    Reading(LightingParameterKeys.Address, "address", HasAddress))
                : EmptyParameters(devices, settings, noun,
                    Reading(FireAlarmParameterKeys.Panel, "panel", HasPanel),
                    Reading(FireAlarmParameterKeys.Loop, "loop", HasLoop),
                    Reading(FireAlarmParameterKeys.Address, "address", HasAddress));
            if (parameters != null) steps.Add(parameters);

            if (fireAlarm != null && assignments != null)
            {
                SetupStep types = MissingTypes(fireAlarm, assignments, library);
                if (types != null) steps.Add(types);

                SetupStep symbols = MissingSymbols(fireAlarm, assignments);
                if (symbols != null) steps.Add(symbols);
            }

            return steps;
        }

        // ── Parameters ──────────────────────────────────────────────────────

        private sealed class Needed
        {
            public string Key;
            public string Name;
            public Func<AddressableDevice, bool> HasValue;
        }

        private static Needed Reading(string key, string name, Func<AddressableDevice, bool> hasValue)
            => new Needed { Key = key, Name = name, HasValue = hasValue };

        private static bool HasPanel(AddressableDevice device)
            => !string.IsNullOrWhiteSpace(device.PanelId)
               && device.PanelId.IndexOf("(No ", StringComparison.OrdinalIgnoreCase) < 0;

        private static bool HasLoop(AddressableDevice device)
            => !string.IsNullOrWhiteSpace(device.LoopId)
               && device.LoopId.IndexOf("(No Loop)", StringComparison.OrdinalIgnoreCase) < 0
               && device.LoopId.IndexOf("(No Line)", StringComparison.OrdinalIgnoreCase) < 0;

        private static bool HasAddress(AddressableDevice device) => !string.IsNullOrWhiteSpace(device.Address);

        private static SetupStep EmptyParameters(
            List<AddressableDevice> devices,
            ModuleSettings settings,
            string noun,
            params Needed[] needed)
        {
            if (devices.Count < FewestDevices) return null;

            var empty = new List<Needed>();
            int without = 0;
            foreach (Needed value in needed)
            {
                int missing = devices.Count(device => !value.HasValue(device));
                if (missing < devices.Count * EmptyShare) continue;
                empty.Add(value);
                without = Math.Max(without, missing);
            }
            if (empty.Count == 0) return null;

            string names = Listed(empty.Select(value => WithArticle(value.Name)), "or");
            string read  = Quoted(empty
                .Select(value => settings?.GetRevitParameterName(value.Key))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase));
            string them = empty.Count == 1 ? "it" : "them";

            return new SetupStep
            {
                Kind  = SetupStepKind.EmptyParameter,
                Title = without == devices.Count
                    ? $"None of the {devices.Count} {noun} has {names}"
                    : $"{without} of {devices.Count} {noun} have no {Listed(empty.Select(value => value.Name), "or")}",
                Text  = read.Length > 0
                    ? $"Pulse reads {them} from {read}. Choose the parameter your {noun} use."
                    : $"Choose the parameter to read {them} from.",
                Action        = empty.Count == 1 ? "Choose parameter" : "Choose parameters",
                ParameterKeys = empty.Select(value => value.Key).ToList(),
            };
        }

        // ── Types of panels and loops ───────────────────────────────────────

        private static SetupStep MissingTypes(
            FireAlarmPayload fireAlarm,
            TopologyAssignmentsStore assignments,
            DeviceConfigStore library)
        {
            List<Panel> panels = fireAlarm.Panels
                .Where(panel => !IsPlaceholder(panel.DisplayName) && !HasValue(assignments.PanelAssignments, panel.DisplayName))
                .ToList();
            List<Loop> loops = fireAlarm.Loops
                .Where(loop => !IsPlaceholder(loop.DisplayName)
                               && loop.PanelId?.Contains("(No Panel)") != true
                               && !HasValue(assignments.LoopAssignments, loop.DisplayName))
                .ToList();
            if (panels.Count == 0 && loops.Count == 0) return null;

            bool libraryIsEmpty = (panels.Count > 0 && !(library?.ControlPanels?.Count > 0))
                               || (panels.Count == 0 && !(library?.LoopModules?.Count > 0));

            string what = panels.Count > 0 && loops.Count > 0
                ? $"{Counted(panels.Count, "panel")} and {Counted(loops.Count, "loop")} have no type"
                : panels.Count > 0
                    ? $"{Counted(panels.Count, "panel")} {(panels.Count == 1 ? "has" : "have")} no type"
                    : $"{Counted(loops.Count, "loop")} {(loops.Count == 1 ? "has" : "have")} no type";

            return new SetupStep
            {
                Kind   = SetupStepKind.NoTypes,
                Title  = what,
                Text   = libraryIsEmpty
                    ? "Pulse needs the types to work out free addresses, current and batteries. Add the ones you use first."
                    : "Pulse needs the types to work out free addresses, current and batteries.",
                Action         = libraryIsEmpty ? "Add types" : "Choose types",
                EntityId       = panels.Count > 0 ? panels[0].EntityId : loops[0].EntityId,
                LibraryIsEmpty = libraryIsEmpty,
            };
        }

        // ── Symbols ─────────────────────────────────────────────────────────

        private static SetupStep MissingSymbols(FireAlarmPayload fireAlarm, TopologyAssignmentsStore assignments)
        {
            // Pulse has symbols of its own for the types it can tell apart, and a symbol the user took away is their choice
            var types = fireAlarm.Devices
                .GroupBy(device => DeviceRoles.NormalizeType(device.DeviceType), StringComparer.OrdinalIgnoreCase)
                .ToList();
            int without = types.Count(type => assignments.SymbolMappings?.ContainsKey(type.Key) != true
                && DeviceKinds.SymbolFor(type.First(), fireAlarm.DeviceTypeRoles) == null);
            if (without == 0) return null;

            return new SetupStep
            {
                Kind   = SetupStepKind.NoSymbols,
                Title  = without == types.Count
                    ? "The device types have no symbols yet"
                    : $"{without} of {types.Count} device types have no symbol",
                Text   = "They are drawn as plain circles in the diagram.",
                Action = "Choose symbols",
            };
        }

        // ── Words ───────────────────────────────────────────────────────────

        private static bool HasValue(IDictionary<string, string> map, string key)
        {
            string value;
            return map != null && key != null && map.TryGetValue(key, out value) && !string.IsNullOrWhiteSpace(value);
        }

        private static bool IsPlaceholder(string name)
            => string.IsNullOrWhiteSpace(name) || name.StartsWith("(No ", StringComparison.OrdinalIgnoreCase);

        private static string Counted(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

        private static string WithArticle(string noun)
            => ("aeiou".IndexOf(char.ToLowerInvariant(noun[0])) >= 0 ? "an " : "a ") + noun;

        private static string Quoted(IEnumerable<string> names)
            => Listed((names ?? Enumerable.Empty<string>()).Select(name => "\u201c" + name + "\u201d"), "and");

        /// <summary>"a", "a or b", "a, b or c".</summary>
        private static string Listed(IEnumerable<string> parts, string last)
        {
            List<string> list = parts.ToList();
            if (list.Count == 0) return string.Empty;
            if (list.Count == 1) return list[0];
            return string.Join(", ", list.Take(list.Count - 1)) + " " + last + " " + list[list.Count - 1];
        }
    }
}
