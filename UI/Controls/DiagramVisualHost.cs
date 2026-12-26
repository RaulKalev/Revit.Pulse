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
            DiagramLayerId.Wires,
            DiagramLayerId.Entities,
            DiagramLayerId.Selection,
            DiagramLayerId.Overlays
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
        private readonly Typeface _narrowTypeface = new Typeface(
            new FontFamily("Arial Narrow, Arial"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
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

        /// <summary>What lies behind the drawing. Symbols hide the wire under them with it.</summary>
        public static readonly DependencyProperty PaperProperty = DependencyProperty.Register(
            nameof(Paper), typeof(Brush), typeof(DiagramVisualHost),
            new PropertyMetadata(Brushes.Black, OnThemeColorChanged));

        public Brush Paper
        {
            get => (Brush)GetValue(PaperProperty);
            set => SetValue(PaperProperty, value);
        }

        /// <summary>
        /// For print and export: every colour as it is in the drawing. On screen a dark colour on a dark surface, such as
        /// the blue of the sirens, is lightened until it can be read.
        /// </summary>
        public bool IsOnPaper { get; set; }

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

        /// <summary>Of its thickness in the drawing, a line keeps at least this much on screen.</summary>
        private const double LeastOfThickness = 0.62;
        private double _thicker = 1;

        /// <summary>
        /// Tells at which zoom the diagram is seen. As in Revit, lines do not get thinner without end when the view zooms
        /// out: the drawing is made again with thicker ones when that is due.
        /// </summary>
        public void ShowAtZoom(double zoom)
        {
            double thicker = Math.Max(1, LeastOfThickness / Math.Max(0.01, zoom));
            if (thicker / _thicker < 1.2 && _thicker / thicker < 1.2 && (thicker > 1 || _thicker == 1)) return;
            _thicker = thicker;
            _pens.Clear();
            if (_snapshot != null) SetSnapshot(_snapshot, DiagramDirtyLayers.All);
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
            SetResourceReference(PaperProperty, "Viewer.CanvasBrush");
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
            if (color.A == 0) return color;
            Color ink = (Ink as SolidColorBrush)?.Color ?? Colors.White;
            return isInk ? Color.FromArgb(color.A, ink.R, ink.G, ink.B) : IsOnPaper ? color : Readable(color, ink);
        }

        /// <summary>The least contrast of a line with the surface behind it.</summary>
        private const double LeastContrast = 3.6;

        /// <summary>A colour of the drawing, moved towards the ink as far as it takes to be seen on this surface.</summary>
        private Color Readable(Color color, Color ink)
        {
            Color paper = (Paper as SolidColorBrush)?.Color ?? Colors.Black;
            Color result = color;
            for (double share = 0.1; share <= 0.8 && Contrast(result, paper) < LeastContrast; share += 0.05)
                result = Color.FromArgb(color.A, Mix(color.R, ink.R, share), Mix(color.G, ink.G, share), Mix(color.B, ink.B, share));
            return result;
        }

        private static byte Mix(byte from, byte to, double share) => (byte)Math.Round(from + (to - from) * share);

        private static double Contrast(Color one, Color other)
        {
            double a = Luminance(one), b = Luminance(other);
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }

        private static double Luminance(Color color)
        {
            Func<byte, double> linear = value =>
            {
                double part = value / 255.0;
                return part <= 0.03928 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
            };
            return 0.2126 * linear(color.R) + 0.7152 * linear(color.G) + 0.0722 * linear(color.B);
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
                        DiagramLayerId.Wires,
                        DiagramLayerId.Entities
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

        /// <summary>How much thicker the lines of the selected panel, loop or level are.</summary>
        private const double SelectionExtra = 0.6;

        /// <summary>In the selection a filled part takes its colour, and a part that hides the wire goes on hiding it.</summary>
        private Brush GetFill(string fill, string overrideStroke)
            => overrideStroke == null || string.IsNullOrEmpty(fill) || fill == DiagramColors.Paper
                ? GetBrush(fill)
                : GetBrush(overrideStroke);

        private void DrawPrimitive(DrawingContext context, DiagramPrimitive primitive,
            string overrideStroke)
        {
            var line = primitive as DiagramLinePrimitive;
            if (line != null)
            {
                context.DrawLine(GetPen(overrideStroke ?? line.Stroke,
                        line.Thickness + (overrideStroke == null ? 0 : SelectionExtra), line.Dash),
                    ToPoint(line.Start), ToPoint(line.End));
                return;
            }

            var rectangle = primitive as DiagramRectanglePrimitive;
            if (rectangle != null)
            {
                Rect bounds = ToRect(rectangle.Bounds);
                Brush fill = GetFill(rectangle.Fill, overrideStroke);
                Pen pen = GetPen(overrideStroke ?? rectangle.Stroke,
                    rectangle.Thickness + (overrideStroke == null ? 0 : SelectionExtra), rectangle.Dash);
                context.DrawRoundedRectangle(fill, pen, bounds,
                    rectangle.Radius, rectangle.Radius);
                return;
            }

            var ellipse = primitive as DiagramEllipsePrimitive;
            if (ellipse != null)
            {
                Rect bounds = ToRect(ellipse.Bounds);
                context.DrawEllipse(GetFill(ellipse.Fill, overrideStroke),
                    GetPen(overrideStroke ?? ellipse.Stroke,
                        ellipse.Thickness + (overrideStroke == null ? 0 : SelectionExtra), null),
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
                context.DrawGeometry(GetFill(polyline.Fill, overrideStroke),
                    GetPen(overrideStroke ?? polyline.Stroke,
                        polyline.Thickness + (overrideStroke == null ? 0 : SelectionExtra), polyline.Dash), geometry);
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
            Typeface typeface = primitive.Narrow ? _narrowTypeface : primitive.Bold ? _boldTypeface : _regularTypeface;
            Brush brush = GetBrush(overrideForeground ?? primitive.Foreground) ?? Ink ?? Brushes.White;
            Func<double, FormattedText> write = size => new FormattedText(primitive.Text, CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, typeface, size, brush, pixelsPerDip);
            FormattedText formatted = write(primitive.FontSize);
            if (primitive.FitWidth > 0 && formatted.Width > primitive.FitWidth)
                formatted = write(Math.Max(1, primitive.FontSize * primitive.FitWidth / formatted.Width));
            Point position = ToPoint(primitive.Position);
            if (primitive.Align == DiagramTextAlign.Centre) position.X -= formatted.Width / 2;
            else if (primitive.Align == DiagramTextAlign.End) position.X -= formatted.Width;
            if (primitive.Middle) position.Y -= formatted.Height / 2;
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
            context.DrawRoundedRectangle(GetExactBrush(badge.Fill), GetPen("#EEFFFFFF", .75, null),
                bounds, radius, radius);
            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var formatted = new FormattedText(badge.Text, CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, _boldTypeface, badge.FontSize, Brushes.Black, pixelsPerDip);
            context.DrawText(formatted, new Point(
                bounds.X + (bounds.Width - formatted.Width) / 2,
                bounds.Y + (bounds.Height - formatted.Height) / 2));
        }

        /// <summary>The colour of a badge: it carries its own text, so the surface behind it does not matter.</summary>
        private SolidColorBrush GetExactBrush(string value)
        {
            string key = "exact:" + value;
            if (_brushes.TryGetValue(key, out SolidColorBrush brush)) return brush;
            brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
            brush.Freeze();
            return _brushes[key] = brush;
        }

        private SolidColorBrush GetBrush(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            SolidColorBrush brush;
            if (_brushes.TryGetValue(value, out brush)) return brush;
            if (value == DiagramColors.Paper)
            {
                Color paper = (Paper as SolidColorBrush)?.Color ?? Colors.Transparent;
                brush = new SolidColorBrush(paper);
                brush.Freeze();
                _brushes[value] = brush;
                return brush;
            }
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
            pen = new Pen(GetBrush(color), thickness * _thicker);
            if (dash != null && dash.Count > 0)
                pen.DashStyle = new DashStyle(dash.Select(part => part / _thicker), 0);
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
