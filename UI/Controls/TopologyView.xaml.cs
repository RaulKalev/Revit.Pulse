using System;
using System.Windows;
using System.Windows.Controls;
using Pulse.UI.ViewModels;

namespace Pulse.UI.Controls
{
    /// <summary>
    /// Displays the system topology as nested collapsible cards.
    /// Panel → Loop → Device hierarchy.
    /// </summary>
    public partial class TopologyView : UserControl
    {
        private const double MinRowComboWidth = 136;
        private const double MaxRowComboWidth = 280;

        /// <summary>Width of the type lists in the rows: a wide window has room for the whole name.</summary>
        public static readonly DependencyProperty RowComboWidthProperty = DependencyProperty.Register(
            nameof(RowComboWidth), typeof(double), typeof(TopologyView), new PropertyMetadata(MinRowComboWidth));

        public double RowComboWidth
        {
            get => (double)GetValue(RowComboWidthProperty);
            set => SetValue(RowComboWidthProperty, value);
        }

        public TopologyView()
        {
            InitializeComponent();
            SizeChanged += (s, e) =>
                RowComboWidth = Math.Max(MinRowComboWidth, Math.Min(MaxRowComboWidth, Math.Round(ActualWidth * 0.2)));
        }
    }
}
