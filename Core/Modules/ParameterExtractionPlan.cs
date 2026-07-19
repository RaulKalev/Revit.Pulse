using System;
using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Boq;
using Pulse.Core.Settings;

namespace Pulse.Core.Modules
{
    /// <summary>
    /// Revit-free description of the parameter values required by one refresh.
    /// Names are normalized once and retain first-seen display casing.
    /// </summary>
    public sealed class ParameterExtractionPlan
    {
        private static readonly HashSet<string> StandardBoqFields = new HashSet<string>(
            new[]
            {
                "Category", "FamilyName", "TypeName", "Level", "Panel", "Loop",
                "Address", "CurrentDraw_mA", "Quantity", "MaxAddresses", "MaxLoopCount",
                "MaxMaPerLoop", "AddressesPerLoop", "CableLength_m", "CoreCount",
                "CoreSizeMm2", "FireResistance", "Color", "RequiredCapacity_Ah",
                "TotalCapacity_Ah", "BatteryUnitAh", "_Count"
            },
            StringComparer.OrdinalIgnoreCase);

        private readonly string[] _requestedNames;
        private readonly HashSet<string> _requestedNameSet;

        public static ParameterExtractionPlan Empty { get; } =
            new ParameterExtractionPlan(Array.Empty<string>());

        public IReadOnlyList<string> RequestedNames => _requestedNames;

        public int Count => _requestedNames.Length;

        public ParameterExtractionPlan(IEnumerable<string> requestedNames)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new List<string>();
            foreach (string candidate in requestedNames ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(candidate))
                    continue;

                string name = candidate.Trim();
                if (seen.Add(name))
                    names.Add(name);
            }

            _requestedNames = names.ToArray();
            _requestedNameSet = seen;
        }

        public bool Contains(string name)
        {
            return !string.IsNullOrWhiteSpace(name) && _requestedNameSet.Contains(name);
        }

        public bool Covers(ParameterExtractionPlan other)
        {
            if (other == null || other.Count == 0)
                return true;

            return other._requestedNames.All(Contains);
        }

        public ParameterExtractionPlan WithAdditional(IEnumerable<string> names)
        {
            if (names == null)
                return this;

            var combined = new List<string>(_requestedNames);
            combined.AddRange(names);
            var result = new ParameterExtractionPlan(combined);
            return result.Count == Count ? this : result;
        }

        public static ParameterExtractionPlan Create(
            ModuleSettings settings,
            BoqSettings boqSettings = null,
            IEnumerable<string> additionalNames = null)
        {
            var names = new List<string>();
            if (settings != null)
                names.AddRange(settings.GetAllRevitParameterNames());

            if (boqSettings != null)
            {
                var discovered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (BoqColumnDefinition column in boqSettings.VisibleColumns
                    ?? new List<BoqColumnDefinition>())
                {
                    if (column != null && column.IsDiscovered && !column.IsCustom
                        && !string.IsNullOrWhiteSpace(column.FieldKey))
                    {
                        discovered.Add(column.FieldKey);
                        if (column.IsVisible)
                            names.Add(column.FieldKey);
                    }
                }

                var customKeys = new HashSet<string>(
                    (boqSettings.CustomColumns ?? new List<BoqCustomColumnDefinition>())
                        .Where(column => column != null && !string.IsNullOrWhiteSpace(column.ColumnKey))
                        .Select(column => column.ColumnKey),
                    StringComparer.OrdinalIgnoreCase);

                foreach (BoqCustomColumnDefinition custom in boqSettings.CustomColumns
                    ?? new List<BoqCustomColumnDefinition>())
                {
                    if (custom == null)
                        continue;

                    foreach (string source in custom.SourceKeys ?? new List<string>())
                    {
                        if (!StandardBoqFields.Contains(source) && !customKeys.Contains(source))
                            names.Add(source);
                    }
                }

                AddDiscoveredRuleFields(names, discovered, boqSettings.GroupingRules?.Select(r => r.FieldKey));
                AddDiscoveredRuleFields(names, discovered, boqSettings.SortingRules?.Select(r => r.FieldKey));
            }

            if (additionalNames != null)
                names.AddRange(additionalNames);

            return new ParameterExtractionPlan(names);
        }

        /// <summary>
        /// Projects requested fields with instance values taking precedence over type values.
        /// Missing values are represented by an empty string, matching collector semantics.
        /// </summary>
        public Dictionary<string, string> Resolve(
            IReadOnlyDictionary<string, string> instanceValues,
            IReadOnlyDictionary<string, string> typeValues)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ResolveInto(result, instanceValues, typeValues);
            return result;
        }

        public void ResolveInto(
            IDictionary<string, string> destination,
            IReadOnlyDictionary<string, string> instanceValues,
            IReadOnlyDictionary<string, string> typeValues)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            foreach (string name in _requestedNames)
            {
                string value;
                if (instanceValues != null && instanceValues.TryGetValue(name, out value))
                    destination[name] = value ?? string.Empty;
                else if (typeValues != null && typeValues.TryGetValue(name, out value))
                    destination[name] = value ?? string.Empty;
                else
                    destination[name] = string.Empty;
            }
        }

        private static void AddDiscoveredRuleFields(
            ICollection<string> destination,
            ISet<string> discovered,
            IEnumerable<string> fields)
        {
            if (fields == null)
                return;

            foreach (string field in fields)
                if (!string.IsNullOrWhiteSpace(field) && discovered.Contains(field))
                    destination.Add(field);
        }
    }
}
