using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Shapes;
using MaterialDesignThemes.Wpf;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Rules;

namespace Pulse.UI
{
    /// <summary>
    /// Gives an element the palette's colour for a status: <c>ui:StatusColor.Of="{Binding OverallStatus}"</c> takes a
    /// <see cref="HealthStatus"/>, <see cref="CapacityStatus"/> or <see cref="Severity"/>. The colour follows the appearance,
    /// which a converter's own brush could not. A shape is filled, a progress bar too, a border gets the pale fill with its text in the
    /// status colour, an icon also gets the glyph (a status is never told by colour alone) and other elements get the text colour.
    /// </summary>
    public static class StatusColor
    {
        public static readonly DependencyProperty OfProperty = DependencyProperty.RegisterAttached(
            "Of", typeof(object), typeof(StatusColor), new PropertyMetadata(null, OnChanged));

        public static object GetOf(DependencyObject element) => element.GetValue(OfProperty);
        public static void SetOf(DependencyObject element, object value) => element.SetValue(OfProperty, value);

        private static void OnChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
        {
            string key = KeyOf(e.NewValue);
            if (element is Shape shape)
            {
                shape.SetResourceReference(Shape.FillProperty, key);
            }
            else if (element is Border border)
            {
                border.SetResourceReference(Border.BackgroundProperty, key + ".Subtle");
                border.SetResourceReference(TextElement.ForegroundProperty, key);
            }
            else if (element is PackIcon icon)
            {
                icon.Kind = GlyphOf(key);
                icon.SetResourceReference(Control.ForegroundProperty, key);
            }
            else if (element is ProgressBar bar)
            {
                // A bar with room left is no news: it keeps the accent
                bar.SetResourceReference(Control.ForegroundProperty, key == "Status.Ok" ? "Accent" : key);
            }
            else if (element is FrameworkElement other)
            {
                other.SetResourceReference(TextElement.ForegroundProperty, key);
            }
        }

        private static string KeyOf(object status)
        {
            switch (status)
            {
                case HealthStatus.Error:
                case CapacityStatus.Critical:
                case Severity.Error:
                    return "Status.Error";
                case HealthStatus.Warning:
                case CapacityStatus.Warning:
                case Severity.Warning:
                    return "Status.Warning";
                case HealthStatus.Ok:
                case CapacityStatus.Normal:
                    return "Status.Ok";
                case Severity.Info:
                    return "Status.Info";
                default:
                    return "Status.Neutral";
            }
        }

        private static PackIconKind GlyphOf(string key)
        {
            switch (key)
            {
                case "Status.Error": return PackIconKind.CloseCircle;
                case "Status.Warning": return PackIconKind.Alert;
                case "Status.Ok": return PackIconKind.CheckCircle;
                case "Status.Info": return PackIconKind.Information;
                default: return PackIconKind.CircleOutline;
            }
        }
    }
}
