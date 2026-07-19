using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse.Core.Settings
{
    /// <summary>
    /// Configuration for a single module instance.
    /// Stored in Extensible Storage per Revit document.
    /// </summary>
    public class ModuleSettings
    {
        /// <summary>Module identifier this settings block belongs to.</summary>
        public string ModuleId { get; set; }

        /// <summary>Schema version — used for safe upgrade paths.</summary>
        public int SchemaVersion { get; set; } = 1;

        /// <summary>
        /// Revit categories to collect elements from.
        /// Users can customize which categories the module scans.
        /// </summary>
        public List<string> Categories { get; set; } = new List<string>();

        /// <summary>
        /// Parameter mappings: logical name -> Revit parameter name.
        /// </summary>
        public List<ParameterMapping> ParameterMappings { get; set; } = new List<ParameterMapping>();

        /// <summary>
        /// Lookup a Revit parameter name by its logical key.
        /// Returns null if the logical name is not mapped.
        /// </summary>
        public string GetRevitParameterName(string logicalName)
        {
            var mapping = ParameterMappings.Find(m =>
                string.Equals(m.LogicalName, logicalName, StringComparison.OrdinalIgnoreCase));
            return mapping?.RevitParameterName;
        }

        /// <summary>
        /// Get all Revit parameter names currently mapped.
        /// </summary>
        public List<string> GetAllRevitParameterNames()
        {
            return (ParameterMappings ?? new List<ParameterMapping>())
                .Where(mapping => mapping != null && !string.IsNullOrWhiteSpace(mapping.RevitParameterName))
                .Select(mapping => mapping.RevitParameterName.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Configured category names, normalized and deduplicated for one collection pass.</summary>
        public List<string> GetDistinctCategories()
        {
            return (Categories ?? new List<string>())
                .Where(category => !string.IsNullOrWhiteSpace(category))
                .Select(category => category.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public ModuleSettings Clone() => new ModuleSettings
        {
            ModuleId = ModuleId,
            SchemaVersion = SchemaVersion,
            Categories = new List<string>(Categories ?? new List<string>()),
            ParameterMappings = (ParameterMappings ?? new List<ParameterMapping>())
                .Select(mapping => mapping.Clone())
                .ToList()
        };
    }
}
