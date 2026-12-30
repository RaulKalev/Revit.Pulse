using System.Windows;
using System.Windows.Controls;

namespace Pulse.UI.Controls
{
    /// <summary>Which cards a <see cref="SystemMetricsPanel"/> shows.</summary>
    public enum MetricsPanelMode
    {
        /// <summary>Everything, beside the details of the Topology page.</summary>
        All,
        /// <summary>Loads, addresses, batteries and cables.</summary>
        Capacity,
        /// <summary>Health status and what the system consists of.</summary>
        Checks,
    }

    /// <summary>
    /// System-level metrics of the chosen panel, loop or sub-circuit, or of the whole system.
    /// Every instance shows the same view model, so a card folded on one page is folded on the others.
    /// </summary>
    public partial class SystemMetricsPanel : UserControl
    {
        public static readonly DependencyProperty ContentMarginProperty = DependencyProperty.Register(
            nameof(ContentMargin), typeof(Thickness), typeof(SystemMetricsPanel),
            new PropertyMetadata(new Thickness(16, 14, 16, 14)));

        private MetricsPanelMode _mode = MetricsPanelMode.All;

        public SystemMetricsPanel()
        {
            InitializeComponent();
        }

        /// <summary>Space around the cards, inside the scrolling area.</summary>
        public Thickness ContentMargin
        {
            get => (Thickness)GetValue(ContentMarginProperty);
            set => SetValue(ContentMarginProperty, value);
        }

        /// <summary>Set once, in XAML: the cards of other modes are taken out.</summary>
        public MetricsPanelMode Mode
        {
            get => _mode;
            set
            {
                _mode = value;
                if (value == MetricsPanelMode.Capacity)
                {
                    Cards.Children.Remove(HealthCard);
                    Cards.Children.Remove(DistributionCard);
                    QuickActions.Children.Remove(HighlightButton);
                    QuickActions.Children.Remove(PromptButton);
                }
                else if (value == MetricsPanelMode.Checks)
                {
                    Cards.Children.Remove(OverviewCard);
                    Cards.Children.Remove(CapacityCard);
                    Cards.Children.Remove(BatteryCard);
                    Cards.Children.Remove(CablingCard);
                    QuickActions.Children.Remove(RoutingButton);
                }
            }
        }
    }
}
