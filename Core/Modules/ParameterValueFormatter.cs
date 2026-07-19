using System.Globalization;
using System.Text.RegularExpressions;

namespace Pulse.Core.Modules
{
    /// <summary>Revit-free formatting rules shared by parameter extraction and tests.</summary>
    public static class ParameterValueFormatter
    {
        private static readonly Regex LeadingNumber = new Regex(
            @"^[+-]?\d+([.,]\d+)?",
            RegexOptions.CultureInvariant);

        public static string FormatString(string value) => value;

        public static string FormatInteger(int value) => value.ToString(CultureInfo.InvariantCulture);

        public static string FormatElementId(long value) => value.ToString(CultureInfo.InvariantCulture);

        public static string FormatDouble(string displayValue, double rawValue)
        {
            if (!string.IsNullOrWhiteSpace(displayValue))
            {
                Match match = LeadingNumber.Match(displayValue.Trim());
                if (match.Success)
                    return match.Value.Replace(",", ".");
            }

            return rawValue.ToString(CultureInfo.InvariantCulture);
        }

        public static string FormatOther(string displayValue) => displayValue;
    }
}
