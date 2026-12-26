using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Pulse.UI.Converters
{
    /// <summary>Converts a hex colour string (e.g. "#FF0000") to a <see cref="SolidColorBrush"/>.
    /// Returns <see cref="DependencyProperty.UnsetValue"/> when the string is null/empty or unparseable.</summary>
    public class ColorHexToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var hex = value as string;
            if (string.IsNullOrWhiteSpace(hex)) return DependencyProperty.UnsetValue;
            try
            {
                var color = (Color)ColorConverter.ConvertFromString(hex);
                return new SolidColorBrush(color);
            }
            catch { return DependencyProperty.UnsetValue; }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>Inverts a boolean value.</summary>
    public class InverseBooleanConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is bool b ? !b : value;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is bool b ? !b : value;
        }
    }

    /// <summary>Returns Visibility.Visible when value > 0, otherwise Collapsed. Pass ConverterParameter=Invert to reverse.</summary>
    public class CountToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool invert = string.Equals(parameter as string, "Invert", StringComparison.OrdinalIgnoreCase);
            bool hasItems = value is int count && count > 0;
            if (invert) hasItems = !hasItems;
            return hasItems ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>Returns Visibility.Collapsed when value is true, Visible when false.</summary>
    public class InverseBoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Returns a <see cref="GridLength"/> star unit when the bool value is <c>true</c>
    /// (column participates equally in layout), or 0 when <c>false</c> (column collapses).
    /// </summary>
    public class BoolToGridLengthConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b
                ? new GridLength(1, GridUnitType.Star)
                : new GridLength(0);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>Returns Visibility.Collapsed when value is null or empty string. Pass ConverterParameter=Invert to reverse.</summary>
    public class NullToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool hasValue = value is string s ? !string.IsNullOrWhiteSpace(s) : value != null;
            if (string.Equals(parameter as string, "Invert", StringComparison.OrdinalIgnoreCase)) hasValue = !hasValue;
            return hasValue ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// Makes a stored name readable: "_AddressCapacity" becomes "Address capacity". Names that are already written in words,
    /// such as "Panel type", stay as they are.
    /// </summary>
    public class PropertyNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string name = (value as string)?.TrimStart('_');
            if (string.IsNullOrEmpty(name) || name.IndexOf(' ') >= 0) return name;
            if (name == "SubCircuit") return "NAC circuit";
            if (name == "SubCircuitMember") return "Device on a NAC circuit";

            var text = new System.Text.StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool startsWord = i > 0 && char.IsUpper(c) && char.IsLower(name[i - 1]);
                if (!startsWord) { text.Append(c == '_' ? ' ' : c); continue; }

                // "HostID" keeps its abbreviation, "AddressCapacity" does not keep the capital
                bool abbreviation = i + 1 < name.Length && char.IsUpper(name[i + 1]);
                text.Append(' ').Append(abbreviation ? c : char.ToLowerInvariant(c));
            }
            return text.ToString();
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>A count with its word: ConverterParameter=warning gives "1 warning" and "3 warnings".</summary>
    public class CountTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int count = value is int n ? n : 0;
            return count + " " + parameter + (count == 1 ? string.Empty : "s");
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>A zero-based place in a list as people count it: 0 becomes "1.".</summary>
    public class OrdinalConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is int index ? (index + 1) + "." : string.Empty;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>The name of a field of the bill of quantities for people, see <c>BoqColumnDefinition.HeaderOf</c>.</summary>
    public class BoqFieldNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => Pulse.Core.Boq.BoqColumnDefinition.HeaderOf(value as string);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
