using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Pulse.Core.Graph.Canvas;

namespace Pulse.UI.Controls
{
    /// <summary>
    /// Retained visual host for diagram primitives. The host owns one stable
    /// DrawingVisual per rendered layer and redraws only explicitly dirty layers.
    /// </summary>
    public sealed class DiagramVisualHost : FrameworkElement
    {
        private static readonly DiagramLayerId[] RenderedLayers =
        {
            DiagramLayerId.Background,
            DiagramLayerId.Levels,
            DiagramLayerId.Entities,
            DiagramLayerId.Wires,
            DiagramLayerId.Overlays,
            DiagramLayerId.Selection
        };

        private readonly VisualCollection _children;
        private readonly Dictionary<DiagramLayerId, DrawingVisual> _visuals =
            new Dictionary<DiagramLayerId, DrawingVisual>();
        private readonly Dictionary<string, SolidColorBrush> _brushes =
            new Dictionary<string, SolidColorBrush>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Pen> _pens =
            new Dictionary<string, Pen>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<DiagramLayerId, int> _redrawCounts =
            new Dictionary<DiagramLayerId, int>();
        private readonly Typeface _regularTypeface = new Typeface(
            new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private readonly Typeface _boldTypeface = new Typeface(
            new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        /// <summary>
        /// Colour of the diagram's own lines and texts. The layout engine describes them as white
        /// in different strengths; here they become the theme's text colour, so the diagram reads
        /// on a light surface too. Colours that mean something (wires, symbols, warnings) stay.
        /// </summary>
        public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
            nameof(Ink), typeof(Brush), typeof(DiagramVisualHost),
            new PropertyMetadata(Brushes.White, OnThemeColorChanged));

        /// <summary>Colour of the selected panel, loop or level.</summary>
        public static readonly DependencyProperty SelectionInkProperty = DependencyProperty.Register(
            nameof(SelectionInk), typeof(Brush), typeof(DiagramVisualHost),
            new PropertyMetadata(new SolidColorBrush(Color.FromRgb(0x4F, 0xC3, 0xF7)), OnThemeColorChanged));

        public Brush Ink
        {
            get => (Brush)GetValue(InkProperty);
            set => SetValue(InkProperty, value);
        }

        public Brush SelectionInk
        {
            get => (Brush)GetValue(SelectionInkProperty);
            set => SetValue(SelectionInkProperty, value);
        }

        private DiagramLayoutSnapshot _snapshot;
        private string _selectedPanelKey;
        private string _selectedLoopKey;
        private string _highlightKey;
        private double? _dragY;

        public DiagramVisualHost()
        {
            IsHitTestVisible = true;
            Focusable = false;
            SetResourceReference(InkProperty, "Text.Primary");
            SetResourceReference(SelectionInkProperty, "Accent");
            _children = new VisualCollection(this);
            foreach (DiagramLayerId layer in RenderedLayers)
            {
                var visual = new DrawingVisual();
                _visuals[layer] = visual;
                _children.Add(visual);
                _redrawCounts[layer] = 0;
            }
        }

        public DiagramLayoutSnapshot Snapshot => _snapshot;
        public int VisualLayerCount => _visuals.Count;
        public IReadOnlyDictionary<DiagramLayerId, int> LayerRedrawCounts => _redrawCounts;

        protected override int VisualChildrenCount => _children.Count;
        protected override Visual GetVisualChild(int index) => _children[index];

        protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters)
        {
            DiagramHitRegion region = HitTestRegion(hitTestParameters.HitPoint);
            return region == null
                ? null
                : new PointHitTestResult(this, hitTestParameters.HitPoint);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (_snapshot == null) return new Size(0, 0);
            return new Size(_snapshot.Width, _snapshot.Height);
        }

        protected override Size ArrangeOverride(Size finalSize) => finalSize;

        protected override void OnRender(DrawingContext drawingContext)
        {
            // A transparent surface ensures WPF routes pointer input to the host
            // even when the pointer is between sparse DrawingVisual strokes.
            drawingContext.DrawRectangle(Brushes.Transparent, null,
                new Rect(new Point(0, 0), RenderSize));
        }

        public void SetSnapshot(DiagramLayoutSnapshot snapshot, DiagramDirtyLayers dirtyLayers)
        {
            _snapshot = snapshot;
            Width = snapshot?.Width ?? 0;
            Height = snapshot?.Height ?? 0;
            InvalidateMeasure();
            if (snapshot == null)
            {
                foreach (DiagramLayerId layer in RenderedLayers) ClearLayer(layer);
                return;
            }

            RenderIfDirty(DiagramLayerId.Background, DiagramDirtyLayers.Background, dirtyLayers);
            RenderIfDirty(DiagramLayerId.Levels, DiagramDirtyLayers.Levels, dirtyLayers);
            RenderIfDirty(DiagramLayerId.Entities, DiagramDirtyLayers.Entities, dirtyLayers);
            RenderIfDirty(DiagramLayerId.Wires, DiagramDirtyLayers.Wires, dirtyLayers);
            RenderIfDirty(DiagramLayerId.Overlays, DiagramDirtyLayers.Overlays, dirtyLayers);
            if ((dirtyLayers & DiagramDirtyLayers.Selection) != 0)
                RenderSelection();
        }

        public void UpdateSelection(string panelName, string loopKey, string highlightKey)
        {
            _selectedPanelKey = string.IsNullOrEmpty(panelName) ? null : "panel::" + panelName;
            _selectedLoopKey = loopKey;
            _highlightKey = highlightKey;
            RenderSelection();
        }

        public void UpdateDragFeedback(double? canvasY)
        {
            _dragY = canvasY;
            RenderSelection();
        }

        public DiagramHitRegion HitTestRegion(Point point)
            => _snapshot?.HitTest(new DiagramPoint(point.X, point.Y));

        private static void OnThemeColorChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var host = (DiagramVisualHost)sender;
            host._brushes.Clear();
            host._pens.Clear();
            if (host._snapshot != null)
                host.SetSnapshot(host._snapshot, DiagramDirtyLayers.All);
        }

        /// <summary>The colour on screen for a colour of the layout: white in any strength is the ink.</summary>
        private Color OnScreen(Color color)
        {
            bool isInk = (color.R == 0xFF && color.G == 0xFF && color.B == 0xFF)
                      || (color.R == 0xBB && color.G == 0xBB && color.B == 0xBB && color.A != 0xFF);
            if (!isInk || color.A == 0) return color;
            Color ink = (Ink as SolidColorBrush)?.Color ?? Colors.White;
            return Color.FromArgb(color.A, ink.R, ink.G, ink.B);
        }

        private string SelectionColor
            => ((SelectionInk as SolidColorBrush)?.Color ?? Color.FromRgb(0x4F, 0xC3, 0xF7))
                .ToString(CultureInfo.InvariantCulture);

        private void RenderIfDirty(DiagramLayerId layer, DiagramDirtyLayers flag,
            DiagramDirtyLayers dirtyLayers)
        {
            if ((dirtyLayers & flag) == 0) return;
            DrawingVisual visual = _visuals[layer];
            using (DrawingContext context = visual.RenderOpen())
            {
                foreach (DiagramPrimitive primitive in _snapshot.GetLayer(layer))
                    DrawPrimitive(context, primitive, null);
            }
            _redrawCounts[layer]++;
        }

        private void RenderSelection()
        {
            DrawingVisual visual = _visuals[DiagramLayerId.Selection];
            using (DrawingContext context = visual.RenderOpen())
            {
                if (_snapshot != null)
                {
                    foreach (DiagramLayerId layer in new[]
                    {
                        DiagramLayerId.Levels,
                        DiagramLayerId.Entities,
                        DiagramLayerId.Wires
                    })
                    {
                        foreach (DiagramPrimitive primitive in _snapshot.GetLayer(layer))
                        {
                            if (MatchesSelection(primitive.TargetKey))
                                DrawPrimitive(context, primitive, SelectionColor);
                        }
                    }

                    if (_dragY.HasValue)
                    {
                        Pen pen = GetPen("#FFFFC107", 2, null);
                        context.DrawLine(pen,
                            new Point(0, _dragY.Value),
                            new Point(_snapshot.Width, _dragY.Value));
                    }
                }
            }
            _redrawCounts[DiagramLayerId.Selection]++;
        }

        private bool MatchesSelection(string targetKey)
        {
            if (string.IsNullOrEmpty(targetKey)) return false;
            return string.Equals(targetKey, _selectedPanelKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(targetKey, _selectedLoopKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(targetKey, _highlightKey, StringComparison.OrdinalIgnoreCase);
        }

        private void DrawPrimitive(DrawingContext context, DiagramPrimitive primitive,
            string overrideStroke)
        {
            var line = primitive as DiagramLinePrimitive;
            if (line != null)
            {
                context.DrawLine(GetPen(overrideStroke ?? line.Stroke,
                        line.Thickness + (overrideStroke == null ? 0 : 1), line.Dash),
                    ToPoint(line.Start), ToPoint(line.End));
                return;
            }

            var rectangle = primitive as DiagramRectanglePrimitive;
            if (rectangle != null)
            {
                Rect bounds = ToRect(rectangle.Bounds);
                Brush fill = overrideStroke == null ? GetBrush(rectangle.Fill) : null;
                Pen pen = GetPen(overrideStroke ?? rectangle.Stroke,
                    rectangle.Thickness + (overrideStroke == null ? 0 : 1), rectangle.Dash);
                context.DrawRoundedRectangle(fill, pen, bounds,
                    rectangle.Radius, rectangle.Radius);
                return;
            }

            var ellipse = primitive as DiagramEllipsePrimitive;
            if (ellipse != null)
            {
                Rect bounds = ToRect(ellipse.Bounds);
                context.DrawEllipse(overrideStroke == null ? GetBrush(ellipse.Fill) : null,
                    GetPen(overrideStroke ?? ellipse.Stroke,
                        ellipse.Thickness + (overrideStroke == null ? 0 : 1), null),
                    new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2),
                    bounds.Width / 2, bounds.Height / 2);
                return;
            }

            var polyline = primitive as DiagramPolylinePrimitive;
            if (polyline != null)
            {
                if (polyline.Points.Count < 2) return;
                var geometry = new StreamGeometry();
                using (StreamGeometryContext geometryContext = geometry.Open())
                {
                    geometryContext.BeginFigure(ToPoint(polyline.Points[0]),
                        polyline.Closed && !string.IsNullOrEmpty(polyline.Fill), polyline.Closed);
                    geometryContext.PolyLineTo(polyline.Points.Skip(1).Select(ToPoint).ToList(), true, false);
                }
                geometry.Freeze();
                context.DrawGeometry(overrideStroke == null ? GetBrush(polyline.Fill) : null,
                    GetPen(overrideStroke ?? polyline.Stroke,
                        polyline.Thickness + (overrideStroke == null ? 0 : 1), null), geometry);
                return;
            }

            var text = primitive as DiagramTextPrimitive;
            if (text != null)
            {
                DrawText(context, text, overrideStroke);
                return;
            }

            var badge = primitive as DiagramWarningBadgePrimitive;
            if (badge != null)
            {
                DrawBadge(context, badge);
            }
        }

        private void DrawText(DrawingContext context, DiagramTextPrimitive primitive,
            string overrideForeground)
        {
            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var formatted = new FormattedText(
                primitive.Text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                primitive.Bold ? _boldTypeface : _regularTypeface,
                primitive.FontSize,
                GetBrush(overrideForeground ?? primitive.Foreground) ?? Ink ?? Brushes.White,
                pixelsPerDip);
            if (primitive.MaxWidth > 0) formatted.MaxTextWidth = primitive.MaxWidth;
            Point position = ToPoint(primitive.Position);
            if (primitive.Centered) position.X -= formatted.WidthIncludingTrailingWhitespace / 2;
            if (Math.Abs(primitive.Rotation) > .001)
            {
                context.PushTransform(new RotateTransform(primitive.Rotation,
                    primitive.Position.X, primitive.Position.Y));
                context.DrawText(formatted, position);
                context.Pop();
            }
            else context.DrawText(formatted, position);
        }

        private void DrawBadge(DrawingContext context, DiagramWarningBadgePrimitive badge)
        {
            Rect bounds = ToRect(badge.Bounds);
            double radius = Math.Min(bounds.Width, bounds.Height) / 2;
            context.DrawRoundedRectangle(GetBrush(badge.Fill), GetPen("#EEFFFFFF", .75, null),
                bounds, radius, radius);
            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var formatted = new FormattedText(badge.Text, CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, _boldTypeface, 8, Brushes.Black, pixelsPerDip);
            context.DrawText(formatted, new Point(
                bounds.X + (bounds.Width - formatted.Width) / 2,
                bounds.Y + (bounds.Height - formatted.Height) / 2));
        }

        private SolidColorBrush GetBrush(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            SolidColorBrush brush;
            if (_brushes.TryGetValue(value, out brush)) return brush;
            try
            {
                Color color = (Color)ColorConverter.ConvertFromString(value);
                brush = new SolidColorBrush(OnScreen(color));
            }
            catch
            {
                brush = new SolidColorBrush(Colors.Transparent);
            }
            brush.Freeze();
            _brushes[value] = brush;
            return brush;
        }

        private Pen GetPen(string color, double thickness, IReadOnlyList<double> dash)
        {
            if (string.IsNullOrWhiteSpace(color) || thickness <= 0) return null;
            string dashKey = dash == null ? string.Empty : string.Join(",", dash);
            string key = color + "|" + thickness.ToString("R", CultureInfo.InvariantCulture) + "|" + dashKey;
            Pen pen;
            if (_pens.TryGetValue(key, out pen)) return pen;
            pen = new Pen(GetBrush(color), thickness);
            if (dash != null && dash.Count > 0)
                pen.DashStyle = new DashStyle(dash, 0);
            pen.Freeze();
            _pens[key] = pen;
            return pen;
        }

        private void ClearLayer(DiagramLayerId layer)
        {
            using (DrawingContext context = _visuals[layer].RenderOpen()) { }
            _redrawCounts[layer]++;
        }

        private static Point ToPoint(DiagramPoint point) => new Point(point.X, point.Y);
        private static Rect ToRect(DiagramRect rect) => new Rect(rect.X, rect.Y, rect.Width, rect.Height);
    }
}
