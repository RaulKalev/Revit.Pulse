using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulse.Core.Settings;

namespace Pulse.Core.Graph.Canvas
{
    /// <summary>
    /// Pure, deterministic diagram layout in the style of structure diagrams drawn in Revit: loops as straight rows of
    /// symbols with address tags beside an upright panel box, floors divided by level lines. It owns all coordinate
    /// calculations and emits stable primitive IDs without referencing WPF or the Revit API.
    /// <para>
    /// The sizes in the code are those of the drawings, in millimetres of the model at 1:100. <see cref="U"/> turns them
    /// into pixels.
    /// </para>
    /// </summary>
    public sealed partial class DiagramLayoutEngine
    {
        /// <summary>Pixels for a millimetre of the drawing's paper. A detector every 5 mm is one every 26 px.</summary>
        private const double PixelsPerPaperMm = 5.2;
        private const double PixelsPerUnit = PixelsPerPaperMm / 100;
        private const double Pitch = 500;

        private const double SmallestZoom = 0.15;
        private const double EdgeOfView = 10;

        /// <summary>The names of the levels. They are larger in a large diagram, to be read when all of it is seen.</summary>
        private const double SmallestLevelName = 12;
        private const double LargestLevelName = 24;
        private const double LevelNameOnScreen = 8.5;

        /// <summary>
        /// The longest row of a loop whose rows nobody has chosen. The drawings go to 36; shorter rows are taken when the
        /// diagram is then seen clearly larger in the view or on the paper.
        /// </summary>
        private static readonly int[] RowLengths = { 36, 30, 24, 18 };
        private const double ClearlyLarger = 1.1;

        private readonly Dictionary<DiagramLayerId, List<DiagramPrimitive>> _layers;
        private readonly List<DiagramHitRegion> _hits = new List<DiagramHitRegion>();
        private readonly Dictionary<string, IReadOnlyList<string>> _sideGroups =
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _loopRows =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int _sequence;

        private DiagramLayoutRequest _request;
        private List<LevelAnchor> _levels;
        private double _pitch;
        private double _size;
        private double _wholeZoom;
        private double _nameSize;
        /// <summary>Room above and below a level line for the names of the levels.</summary>
        private double _roomForName;

        public DiagramLayoutEngine()
        {
            _layers = Enum.GetValues(typeof(DiagramLayerId))
                .Cast<DiagramLayerId>()
                .ToDictionary(layer => layer, layer => new List<DiagramPrimitive>());
        }

        public DiagramLayoutSnapshot Build(DiagramLayoutRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            foreach (List<DiagramPrimitive> layer in _layers.Values) layer.Clear();
            _hits.Clear();
            _sideGroups.Clear();
            _loopRows.Clear();
            _sequence = 0;
            _request = request;
            _wholeZoom = 1;
            _levels = request.Scene.Levels
                .Where(level => level.IncludedInLayout)
                .OrderBy(level => level.ElevationFeet)
                .ToList();
            if (_levels.Count == 0 || request.ViewportWidth < 1 || request.ViewportHeight < 1)
                return Snapshot(request.ViewportWidth, request.ViewportHeight, null,
                    new DiagramLevelScale(new LevelAnchor[0], new double[0], false, 0, 0));

            // Symbols and tags keep their size until the user puts the devices closer than that
            _pitch = request.Settings.DeviceSpacingPx > 0 ? request.Settings.DeviceSpacingPx : Pitch * PixelsPerUnit;
            _size = Math.Max(0.35, Math.Min(1, _pitch / (Pitch * PixelsPerUnit)));
            ReadSymbols();

            PaperSizeConfig paper = request.PaperSizes.FirstOrDefault(item =>
                string.Equals(item.Id, request.Settings.SelectedPaperSizeId, StringComparison.Ordinal));
            if (paper != null && !(paper.WidthMm > 0 && paper.HeightMm > 0)) paper = null;

            SizeNames(SmallestLevelName);
            int longest = 0;
            Frame frame = null;
            foreach (int length in RowLengths)
            {
                Frame around = FrameFor(MakePlan(length), paper);
                if (frame != null && around.Fit < frame.Fit * ClearlyLarger) continue;
                longest = length;
                frame = around;
            }
            SizeNames(LevelNameOnScreen / frame.Zoom);
            Plan plan = MakePlan(longest);
            frame = FrameFor(plan, paper);

            _wholeZoom = frame.Zoom;
            if (paper != null) DrawPaper(paper, frame);

            var scale = new DiagramLevelScale(_levels, plan.Needs, plan.TopIsUsed,
                frame.Inner.Y, frame.Inner.Height);
            Place(plan, scale, frame.Inner);
            DrawLevels(scale, frame.Inner);
            foreach (PanelPlan panel in plan.Panels)
            {
                DrawPanel(panel);
                foreach (LoopPlan loop in panel.Loops) DrawLoop(panel, loop);
            }
            DrawOverlays(plan);
            return Snapshot(frame.Width, frame.Height, frame.Paper, scale);
        }

        private void SizeNames(double size)
        {
            _nameSize = Math.Max(SmallestLevelName, Math.Min(LargestLevelName, size));
            _roomForName = _nameSize * 1.4;
        }

        // ── The view and the paper ──────────────────────────────────────────

        /// <summary>The drawing's place on the canvas and the zoom at which all of it is seen.</summary>
        private sealed class Frame
        {
            public double Width;
            public double Height;
            /// <summary>Where the drawing goes: the view without its edge, or the paper without its margins.</summary>
            public DiagramRect Inner;
            public DiagramRect? Paper;
            /// <summary>The zoom that would show the whole drawing, also when it is larger or smaller than allowed.</summary>
            public double Fit;
            public double Zoom;
        }

        private Frame FrameFor(Plan plan, PaperSizeConfig paper)
        {
            double viewWidth = _request.ViewportWidth, viewHeight = _request.ViewportHeight;
            if (paper == null)
            {
                double fit = Math.Min(viewWidth / (plan.Width + 2 * EdgeOfView), viewHeight / (plan.Height + 2 * EdgeOfView));
                double zoom = Math.Max(SmallestZoom, Math.Min(1, fit));
                double width = Math.Max(plan.Width + 2 * EdgeOfView, viewWidth / zoom);
                double height = Math.Max(plan.Height + 2 * EdgeOfView, viewHeight / zoom);
                return new Frame
                {
                    Width = width,
                    Height = height,
                    Inner = new DiagramRect(EdgeOfView, EdgeOfView, width - 2 * EdgeOfView, height - 2 * EdgeOfView),
                    Fit = Math.Min(1, fit),
                    Zoom = zoom
                };
            }

            // The paper keeps the drawing's 1:100 as long as everything fits on it
            double innerWidth = Math.Max(10, paper.WidthMm - paper.MarginLeftMm - paper.MarginRightMm);
            double innerHeight = Math.Max(10, paper.HeightMm - paper.MarginTopMm - paper.MarginBottomMm);
            double perMm = Math.Max(PixelsPerPaperMm, Math.Max(plan.Width / innerWidth, plan.Height / innerHeight));
            double paperWidth = paper.WidthMm * perMm, paperHeight = paper.HeightMm * perMm;
            double around = 3 * perMm;
            double whole = Math.Min(viewWidth / (paperWidth + 2 * around), viewHeight / (paperHeight + 2 * around));
            double shown = Math.Max(SmallestZoom / 3, Math.Min(1, whole));
            double canvasWidth = Math.Max(paperWidth + 2 * around, viewWidth / shown);
            double canvasHeight = Math.Max(paperHeight + 2 * around, viewHeight / shown);
            double left = (canvasWidth - paperWidth) / 2, top = (canvasHeight - paperHeight) / 2;
            return new Frame
            {
                Width = canvasWidth,
                Height = canvasHeight,
                Paper = new DiagramRect(left, top, paperWidth, paperHeight),
                Inner = new DiagramRect(left + paper.MarginLeftMm * perMm, top + paper.MarginTopMm * perMm,
                    innerWidth * perMm, innerHeight * perMm),
                Fit = PixelsPerPaperMm / perMm,
                Zoom = shown
            };
        }

        private void DrawPaper(PaperSizeConfig paper, Frame frame)
        {
            double onScreen = 1 / frame.Zoom;
            DiagramRect bounds = frame.Paper.Value;
            Rect("paper:border", DiagramLayerId.Background, null, bounds,
                "#55BBBBBB", null, onScreen, 0, new[] { 6.0, 4.0 });
            Text("paper:label", DiagramLayerId.Background, null, paper.Name,
                bounds.X, bounds.Y - 13 * onScreen, "#88BBBBBB", 9 * onScreen);
        }

        // ── Levels ──────────────────────────────────────────────────────────

        private void DrawLevels(DiagramLevelScale scale, DiagramRect inner)
        {
            const double thickness = 0.8;
            double[] dash = { 67 / thickness, 30 / thickness, 30 / thickness, 30 / thickness };
            for (int i = 0; i < _levels.Count; i++)
            {
                LevelAnchor level = _levels[i];
                double y = scale.Line(i);
                if (level.LineVisible)
                {
                    string target = level.Name + "|line";
                    Line("level:line:" + level.Name, DiagramLayerId.Levels, target,
                        inner.X, y, inner.Right, y, DiagramColors.Ink, thickness, dash);
                    double reach = Math.Max(5, 5 / _wholeZoom);
                    _hits.Add(new DiagramHitRegion("hit:" + target,
                        new DiagramRect(inner.X, y - reach, inner.Width, 2 * reach), target));
                }
                if (level.TextAboveVisible)
                    LevelName("level:above:" + level.Name, level.Name + "|text-above", level.TextAbove, y - _nameSize * 1.36, inner);
                if (i > 0 && _levels[i - 1].TextBelowVisible)
                    LevelName("level:below:" + _levels[i - 1].Name + ":" + i, _levels[i - 1].Name + "|text-below",
                        _levels[i - 1].Name, y + 1, inner);
            }
        }

        private double NameWidth(string name) => EstimateTextWidth(name, _nameSize) + 10;

        /// <summary>A level's name stands at both ends of the line.</summary>
        private void LevelName(string id, string target, string name, double y, DiagramRect inner)
        {
            double width = Math.Min(inner.Width / 3, NameWidth(name)), height = _nameSize * 1.35;
            Text(id, DiagramLayerId.Levels, target, name, inner.X + 4, y, DiagramColors.Ink, _nameSize,
                fitWidth: width);
            Text(id + ":right", DiagramLayerId.Levels, target, name, inner.Right - 4, y, DiagramColors.Ink, _nameSize,
                fitWidth: width, align: DiagramTextAlign.End);
            _hits.Add(new DiagramHitRegion("hit:" + target, new DiagramRect(inner.X, y, width, height), target));
            _hits.Add(new DiagramHitRegion("hit:" + target + ":right",
                new DiagramRect(inner.Right - width, y, width, height), target));
        }

        // ── Overlays ────────────────────────────────────────────────────────

        private void DrawOverlays(Plan plan)
        {
            if (!_request.Settings.ShowWarnings) return;
            var boxes = new Dictionary<string, PanelPlan>(StringComparer.OrdinalIgnoreCase);
            var loops = new Dictionary<string, DiagramPoint>(StringComparer.OrdinalIgnoreCase);
            foreach (PanelPlan panel in plan.Panels)
            {
                boxes[panel.Panel.Name] = panel;
                foreach (LoopPlan loop in panel.Loops) loops[loop.Loop.Key] = loop.Badge;
            }

            // A badge is to be seen when the whole diagram is, so it grows as the view zooms out
            double size = Math.Max(1, Math.Min(2, 0.62 / _wholeZoom));
            int index = 0;
            foreach (DiagramOverlay overlay in _request.Scene.Overlays)
            {
                DiagramRect bounds;
                PanelPlan panel;
                DiagramPoint anchor;
                string text;
                if (overlay.Kind == OverlayKind.CapacityGauge)
                {
                    if (!boxes.TryGetValue(overlay.TargetKey, out panel)) continue;
                    text = Math.Round((overlay.Fraction ?? 0) * 100).ToString(CultureInfo.InvariantCulture) + "%";
                    double width = Math.Max(26, EstimateTextWidth(text, 8) + 8) * size;
                    // On top of the box, not across its edge: the names of the loops stand right below. Beside the outputs.
                    double left = Math.Min(panel.Box.X - 4 * size, OutputsFrom(panel) - 2 * size - width);
                    bounds = new DiagramRect(left, panel.Box.Y - 14 * size, width, 14 * size);
                }
                else
                {
                    if (boxes.TryGetValue(overlay.TargetKey, out panel))
                        anchor = new DiagramPoint(Math.Max(panel.Box.Right, OutputsTo(panel) + 11 * size), panel.Box.Y - 9 * size);
                    else if (!loops.TryGetValue(overlay.TargetKey, out anchor)) continue;
                    bounds = new DiagramRect(anchor.X - 9 * size, anchor.Y - 9 * size, 18 * size, 18 * size);
                    text = overlay.Count.ToString(CultureInfo.InvariantCulture);
                }
                string fill = overlay.Severity == Core.Rules.Severity.Error ? "#FFDC6B6B"
                    : overlay.Severity == Core.Rules.Severity.Warning ? "#FFFFC107" : "#FF64B5F6";
                string id = "overlay:" + index++ + ":" + overlay.TargetKey;
                _layers[DiagramLayerId.Overlays].Add(new DiagramWarningBadgePrimitive(
                    id, overlay.TargetKey, bounds, text, fill, overlay.Message, 9 * size));
                _hits.Add(new DiagramHitRegion("hit:" + id, bounds,
                    "overlay::" + id, overlay.Message, overlay.RevitElementId));
            }
        }

        // ── Primitives ──────────────────────────────────────────────────────

        private DiagramLayoutSnapshot Snapshot(double width, double height, DiagramRect? paper, DiagramLevelScale levels)
            => new DiagramLayoutSnapshot(width, height, _wholeZoom, paper, levels, _layers, _hits, _sideGroups, _loopRows);

        /// <summary>Pixels for a length of the drawing.</summary>
        private double U(double drawingUnits) => drawingUnits * PixelsPerUnit * _size;

        private void Line(string id, DiagramLayerId layer, string target,
            double x1, double y1, double x2, double y2, string stroke,
            double thickness = 1, IReadOnlyList<double> dash = null)
            => _layers[layer].Add(new DiagramLinePrimitive(id ?? NextId("line"), layer, target,
                new DiagramPoint(x1, y1), new DiagramPoint(x2, y2), stroke, thickness, dash));

        private void Path(string id, DiagramLayerId layer, string target, IReadOnlyList<DiagramPoint> points,
            string stroke, string fill, double thickness, bool closed, IReadOnlyList<double> dash = null)
            => _layers[layer].Add(new DiagramPolylinePrimitive(id ?? NextId("path"), layer, target,
                points, stroke, fill, thickness, closed, dash));

        private void Rect(string id, DiagramLayerId layer, string target, DiagramRect bounds,
            string stroke, string fill = null, double thickness = 1, double radius = 0,
            IReadOnlyList<double> dash = null)
            => _layers[layer].Add(new DiagramRectanglePrimitive(id ?? NextId("rect"), layer,
                target, bounds, stroke, fill, thickness, radius, dash));

        private void Ellipse(string id, DiagramLayerId layer, string target, DiagramRect bounds,
            string stroke, string fill = null, double thickness = 1)
            => _layers[layer].Add(new DiagramEllipsePrimitive(id ?? NextId("ellipse"), layer,
                target, bounds, stroke, fill, thickness));

        private void Text(string id, DiagramLayerId layer, string target, string value,
            double x, double y, string foreground, double fontSize, double rotation = 0, double fitWidth = 0,
            DiagramTextAlign align = DiagramTextAlign.Start, bool middle = false, bool narrow = false)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            _layers[layer].Add(new DiagramTextPrimitive(id ?? NextId("text"), layer, target,
                value, new DiagramPoint(x, y), foreground, fontSize, false, rotation, fitWidth, align, middle, narrow));
        }

        private string NextId(string prefix) => prefix + ":" + (_sequence++).ToString(CultureInfo.InvariantCulture);

        private static double EstimateTextWidth(string text, double fontSize)
            => (text ?? string.Empty).Length * fontSize * .56;

        /// <summary>A colour of the settings as it is drawn: in full strength.</summary>
        private static string NormalizeColor(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value) || value[0] != '#') return fallback;
            if (value.Length == 7) return "#FF" + value.Substring(1);
            return value.Length == 9 ? value : fallback;
        }
    }
}
