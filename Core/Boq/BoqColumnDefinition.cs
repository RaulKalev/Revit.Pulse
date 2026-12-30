using System;
using System.Collections.Generic;

namespace Pulse.Core.Boq
{
    /// <summary>
    /// Describes one column in the BOQ DataGrid.
    ///
    /// Standard columns use the well-known FieldKey values ("Category", "FamilyName",
    /// "TypeName", "Level", "Panel", "Loop").  Discovered parameters use the raw
    /// Revit parameter name as the FieldKey.  Custom computed columns are identified
    /// by their user-defined <see cref="FieldKey"/> (must be unique).
    /// </summary>
    public class BoqColumnDefinition
    {
        /// <summary>
        /// Unique key used to look up the value on a <see cref="BoqItem"/>.
        /// For standard fields this equals the property name; for parameters it equals
        /// the Revit parameter name; for custom columns it equals the user-supplied name.
        /// </summary>
        public string FieldKey { get; set; } = string.Empty;

        /// <summary>User-visible column header text.</summary>
        public string Header { get; set; } = string.Empty;

        /// <summary>Whether the column is visible in the DataGrid.</summary>
        public bool IsVisible { get; set; } = true;

        /// <summary>Display order (0 = leftmost). -1 means unset.</summary>
        public int DisplayOrder { get; set; } = -1;

        /// <summary>True if this column was discovered from element parameters (not a fixed standard field).</summary>
        public bool IsDiscovered { get; set; }

        /// <summary>True if this is a computed custom column defined by a <see cref="BoqCustomColumnDefinition"/>.</summary>
        public bool IsCustom { get; set; }

        /// <summary>
        /// The names of Pulse's own fields for people. The keys are stored in the settings and stay as they are; a
        /// parameter from Revit keeps its name.
        /// </summary>
        private static readonly Dictionary<string, string> Headers =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["FamilyName"]          = "Family",
                ["TypeName"]            = "Type",
                ["CurrentDraw_mA"]      = "Current (mA)",
                ["MaxAddresses"]        = "Max addresses",
                ["MaxLoopCount"]        = "Max loops",
                ["MaxMaPerLoop"]        = "Max loop current (mA)",
                ["AddressesPerLoop"]    = "Addresses per loop",
                ["CableLength_m"]       = "Cable length (m)",
                ["CoreCount"]           = "Cores",
                ["CoreSizeMm2"]         = "Core size (mm\u00b2)",
                ["FireResistance"]      = "Fire resistance",
                ["Color"]               = "Colour",
                ["RequiredCapacity_Ah"] = "Battery needed (Ah)",
                ["TotalCapacity_Ah"]    = "Battery installed (Ah)",
                ["BatteryUnitAh"]       = "Battery size (Ah)",
                ["_Count"]              = "Count",
            };

        /// <summary>What a field is called in the window and in the exported file.</summary>
        public static string HeaderOf(string fieldKey)
        {
            string header;
            return fieldKey != null && Headers.TryGetValue(fieldKey, out header) ? header : fieldKey ?? string.Empty;
        }

        public BoqColumnDefinition() { }

        public BoqColumnDefinition(string fieldKey, string header, bool isVisible = true)
        {
            FieldKey    = fieldKey;
            Header      = header;
            IsVisible   = isVisible;
        }
    }
}
