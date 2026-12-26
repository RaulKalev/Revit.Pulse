using System;
using System.Windows;
using System.Windows.Controls;

namespace Pulse.UI.Controls
{
    /// <summary>
    /// Lays cards out in as many equal columns as fit, each card under the shortest column.
    /// One column in a narrow page, two or three in a wide one, so a page never needs a
    /// horizontal scrollbar and never leaves half of a wide window empty.
    /// </summary>
    public sealed class CardColumnsPanel : Panel
    {
        public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
            nameof(MinColumnWidth), typeof(double), typeof(CardColumnsPanel),
            new FrameworkPropertyMetadata(320.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
            nameof(Gap), typeof(double), typeof(CardColumnsPanel),
            new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

        /// <summary>A column is never narrower than this while there is more than one.</summary>
        public double MinColumnWidth
        {
            get => (double)GetValue(MinColumnWidthProperty);
            set => SetValue(MinColumnWidthProperty, value);
        }

        /// <summary>Space between columns and between the cards of a column.</summary>
        public double Gap
        {
            get => (double)GetValue(GapProperty);
            set => SetValue(GapProperty, value);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsInfinity(availableSize.Width) ? MinColumnWidth : availableSize.Width;
            double[] heights = NewColumns(width, out double columnWidth);
            foreach (UIElement child in InternalChildren)
            {
                child.Measure(new Size(columnWidth, double.PositiveInfinity));
                Place(heights, child.DesiredSize.Height);
            }
            return new Size(width, Tallest(heights));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double[] heights = NewColumns(finalSize.Width, out double columnWidth);
            foreach (UIElement child in InternalChildren)
            {
                double height = child.DesiredSize.Height;
                int column = Place(heights, height);
                double top = height > 0 ? heights[column] - Gap - height : 0;
                child.Arrange(new Rect(column * (columnWidth + Gap), top, columnWidth, height));
            }
            return finalSize;
        }

        private double[] NewColumns(double width, out double columnWidth)
        {
            int visible = 0;
            foreach (UIElement child in InternalChildren)
                if (child.Visibility != Visibility.Collapsed) visible++;

            int fit = (int)Math.Floor((width + Gap) / (MinColumnWidth + Gap));
            int count = Math.Max(1, Math.Min(fit, Math.Max(1, visible)));
            columnWidth = Math.Max(0, (width - Gap * (count - 1)) / count);
            return new double[count];
        }

        /// <summary>Adds a card to the shortest column and returns that column.</summary>
        private int Place(double[] heights, double height)
        {
            int column = 0;
            for (int i = 1; i < heights.Length; i++)
                if (heights[i] < heights[column] - 0.5) column = i;
            if (height > 0) heights[column] += height + Gap;
            return column;
        }

        private double Tallest(double[] heights)
        {
            double tallest = 0;
            foreach (double height in heights) tallest = Math.Max(tallest, height);
            return Math.Max(0, tallest - Gap);
        }
    }
}
