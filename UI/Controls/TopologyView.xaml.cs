using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Pulse.UI.ViewModels;

namespace Pulse.UI.Controls
{
    /// <summary>
    /// Displays the system as a tree: panel, loop, device. With the search and the filter over it.
    /// </summary>
    public partial class TopologyView : UserControl
    {
        private const double MinRowComboWidth = 108;
        private const double MaxRowComboWidth = 280;

        /// <summary>Width of the type lists in the rows: a wide window has room for the whole name.</summary>
        public static readonly DependencyProperty RowComboWidthProperty = DependencyProperty.Register(
            nameof(RowComboWidth), typeof(double), typeof(TopologyView), new PropertyMetadata(MinRowComboWidth));

        public double RowComboWidth
        {
            get => (double)GetValue(RowComboWidthProperty);
            set => SetValue(RowComboWidthProperty, value);
        }

        /// <summary>Set to true on a row, it scrolls the row into view once.</summary>
        public static readonly DependencyProperty RevealProperty = DependencyProperty.RegisterAttached(
            "Reveal", typeof(bool), typeof(TopologyView), new PropertyMetadata(false, OnRevealChanged));

        public static bool GetReveal(DependencyObject element) => (bool)element.GetValue(RevealProperty);
        public static void SetReveal(DependencyObject element, bool value) => element.SetValue(RevealProperty, value);

        private static void OnRevealChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(bool)e.NewValue || !(d is FrameworkElement row)) return;

            // The branch may have been opened just now: its rows have no place before the next layout
            row.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                row.BringIntoView();
                if (row.DataContext is TopologyNodeViewModel node) node.IsRevealRequested = false;
            }));
        }

        public TopologyView()
        {
            InitializeComponent();
            SizeChanged += (s, e) =>
                RowComboWidth = Math.Max(MinRowComboWidth, Math.Min(MaxRowComboWidth, Math.Round(ActualWidth * 0.2)));
        }

        /// <summary>Puts the cursor in the search box, with its text selected so that typing replaces it.</summary>
        public void FocusSearch()
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }

        private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || SearchBox.Text.Length == 0) return;
            SearchBox.Text = string.Empty;
            SearchBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            e.Handled = true;
        }
    }
}
