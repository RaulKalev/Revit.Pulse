using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pulse.Core.Settings;

namespace Pulse.UI.Services
{
    /// <summary>
    /// Exports the already-rendered diagram visual without re-implementing the
    /// diagram layout. The selected paper rectangle is mapped to the requested
    /// output size so exports preserve every visible diagram option.
    /// </summary>
    public static class DiagramExportService
    {
        private const double DipsPerInch = 96.0;
        private const double MillimetresPerInch = 25.4;
        private const long MaxPixelCount = 100000000;

        public static void SavePng(
            FrameworkElement source,
            Rect sourceBounds,
            PaperSizeConfig paper,
            int dpi,
            Brush background,
            string filePath)
        {
            ValidateInputs(source, sourceBounds, paper);
            if (dpi <= 0) throw new ArgumentOutOfRangeException(nameof(dpi));
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("An export path is required.", nameof(filePath));

            int pixelWidth = (int)Math.Ceiling(paper.WidthMm / MillimetresPerInch * dpi);
            int pixelHeight = (int)Math.Ceiling(paper.HeightMm / MillimetresPerInch * dpi);
            if ((long)pixelWidth * pixelHeight > MaxPixelCount)
                throw new InvalidOperationException(
                    "The selected paper size and DPI would create an image that is too large. " +
                    "Choose a lower DPI or a smaller paper size.");

            double targetWidthDip = paper.WidthMm / MillimetresPerInch * DipsPerInch;
            double targetHeightDip = paper.HeightMm / MillimetresPerInch * DipsPerInch;

            var bitmap = RenderBitmap(
                source,
                sourceBounds,
                pixelWidth,
                pixelHeight,
                dpi,
                new Rect(0, 0, targetWidthDip, targetHeightDip),
                background);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(filePath))
                encoder.Save(stream);
        }

        /// <summary>
        /// Opens the system print dialog. Selecting Microsoft Print to PDF produces
        /// a PDF while physical printers use the same paper-cropped diagram visual.
        /// </summary>
        public static bool Print(
            FrameworkElement source,
            Rect sourceBounds,
            PaperSizeConfig paper,
            Brush background,
            string jobName)
        {
            ValidateInputs(source, sourceBounds, paper);

            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true) return false;

            double availableWidth = dialog.PrintableAreaWidth;
            double availableHeight = dialog.PrintableAreaHeight;
            if (availableWidth <= 0 || availableHeight <= 0)
                throw new InvalidOperationException("The selected printer did not report a printable area.");

            double scale = Math.Min(
                availableWidth / paper.WidthMm,
                availableHeight / paper.HeightMm);
            double width = paper.WidthMm * scale;
            double height = paper.HeightMm * scale;
            var destination = new Rect(
                (availableWidth - width) / 2.0,
                (availableHeight - height) / 2.0,
                width,
                height);

            Transform previousTransform = source.RenderTransform;
            Point previousOrigin = source.RenderTransformOrigin;
            try
            {
                SetLogicalTransform(source);
                var visual = CreateDrawingVisual(source, sourceBounds, destination, background);
                dialog.PrintVisual(visual, string.IsNullOrWhiteSpace(jobName) ? "Pulse diagram" : jobName);
            }
            finally
            {
                RestoreTransform(source, previousTransform, previousOrigin);
            }
            return true;
        }

        private static RenderTargetBitmap RenderBitmap(
            FrameworkElement source,
            Rect sourceBounds,
            int pixelWidth,
            int pixelHeight,
            int dpi,
            Rect destination,
            Brush background)
        {
            Transform previousTransform = source.RenderTransform;
            Point previousOrigin = source.RenderTransformOrigin;
            try
            {
                SetLogicalTransform(source);
                var visual = CreateDrawingVisual(source, sourceBounds, destination, background);
                var bitmap = new RenderTargetBitmap(
                    pixelWidth,
                    pixelHeight,
                    dpi,
                    dpi,
                    PixelFormats.Pbgra32);
                bitmap.Render(visual);
                bitmap.Freeze();
                return bitmap;
            }
            finally
            {
                RestoreTransform(source, previousTransform, previousOrigin);
            }
        }

        private static DrawingVisual CreateDrawingVisual(
            FrameworkElement source,
            Rect sourceBounds,
            Rect destination,
            Brush background)
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.DrawRectangle(background ?? Brushes.White, null, destination);

                // Drawn line by line. A brush of the source would be a picture of limited size, and blurred on a large paper
                dc.PushClip(new RectangleGeometry(destination));
                var onPaper = Matrix.Identity;
                onPaper.Translate(-sourceBounds.X, -sourceBounds.Y);
                onPaper.Scale(destination.Width / sourceBounds.Width, destination.Height / sourceBounds.Height);
                onPaper.Translate(destination.X, destination.Y);
                dc.PushTransform(new MatrixTransform(onPaper));
                DrawContents(dc, source);
                dc.Pop();
                dc.Pop();
            }
            return visual;
        }

        private static void DrawContents(DrawingContext dc, Visual visual)
        {
            DrawingGroup drawing = VisualTreeHelper.GetDrawing(visual);
            if (drawing != null) dc.DrawDrawing(drawing);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++)
            {
                if (!(VisualTreeHelper.GetChild(visual, i) is Visual child)) continue;
                if (child is UIElement element && element.Visibility != Visibility.Visible) continue;
                Vector offset = VisualTreeHelper.GetOffset(child);
                Geometry clip = VisualTreeHelper.GetClip(child);
                dc.PushTransform(new TranslateTransform(offset.X, offset.Y));
                dc.PushTransform(VisualTreeHelper.GetTransform(child) ?? Transform.Identity);
                dc.PushOpacity(VisualTreeHelper.GetOpacity(child));
                if (clip != null) dc.PushClip(clip);
                DrawContents(dc, child);
                if (clip != null) dc.Pop();
                dc.Pop();
                dc.Pop();
                dc.Pop();
            }
        }

        private static void SetLogicalTransform(FrameworkElement source)
        {
            // DiagramCanvas carries the interactive zoom/pan transform. Export the
            // logical diagram, not the user's current viewport transform.
            source.RenderTransform = Transform.Identity;
            source.RenderTransformOrigin = new Point(0, 0);
            source.UpdateLayout();
        }

        private static void RestoreTransform(
            FrameworkElement source,
            Transform previousTransform,
            Point previousOrigin)
        {
            source.RenderTransform = previousTransform;
            source.RenderTransformOrigin = previousOrigin;
        }

        private static void ValidateInputs(
            FrameworkElement source,
            Rect sourceBounds,
            PaperSizeConfig paper)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (paper == null) throw new ArgumentNullException(nameof(paper));
            if (paper.WidthMm <= 0 || paper.HeightMm <= 0)
                throw new ArgumentException("The selected paper size is invalid.", nameof(paper));
            if (sourceBounds.Width <= 0 || sourceBounds.Height <= 0)
                throw new ArgumentException("The diagram has no exportable bounds.", nameof(sourceBounds));
        }
    }
}
