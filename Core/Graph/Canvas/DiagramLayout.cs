using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Pulse.Core.Settings;

namespace Pulse.Core.Graph.Canvas
{
    [Flags]
    public enum DiagramDirtyLayers
    {
        None = 0,
        Background = 1,
        Levels = 2,
        Entities = 4,
        Wires = 8,
        Overlays = 16,
        Selection = 32,
        HitRegions = 64,
        Layout = Background | Levels | Entities | Wires | Overlays | HitRegions,
        All = Layout | Selection
    }

    public enum DiagramLayerId
    {
        Background,
        Levels,
        Entities,
        Wires,
        Overlays,
        Selection,
        HitRegions
    }

    public struct DiagramPoint
    {
        public double X { get; }
        public double Y { get; }
        public DiagramPoint(double x, double y) { X = x; Y = y; }
    }

    public struct DiagramRect
    {
        public double X { get; }
        public double Y { get; }
        public double Width { get; }
        public double Height { get; }
        public double Right => X + Width;
        public double Bottom => Y + Height;

        public DiagramRect(double x, double y, double width, double height)
        {
            X = x;
            Y = y;
            Width = Math.Max(0, width);
            Height = Math.Max(0, height);
        }

        public bool Contains(DiagramPoint point)
            => point.X >= X && point.X <= Right && point.Y >= Y && point.Y <= Bottom;
    }

    public abstract class DiagramPrimitive
    {
        public string Id { get; }
        public DiagramLayerId Layer { get; }
        public string TargetKey { get; }

        protected DiagramPrimitive(string id, DiagramLayerId layer, string targetKey)
        {
            Id = id ?? string.Empty;
            Layer = layer;
            TargetKey = targetKey;
        }
    }

    public sealed class DiagramLinePrimitive : DiagramPrimitive
    {
        public DiagramPoint Start { get; }
        public DiagramPoint End { get; }
        public string Stroke { get; }
        public double Thickness { get; }
        public IReadOnlyList<double> Dash { get; }

        public DiagramLinePrimitive(string id, DiagramLayerId layer, string targetKey,
            DiagramPoint start, DiagramPoint end, string stroke, double thickness = 1,
            IReadOnlyList<double> dash = null)
            : base(id, layer, targetKey)
        {
            Start = start;
            End = end;
            Stroke = stroke;
            Thickness = thickness;
            Dash = dash ?? Array.Empty<double>();
        }
    }

    public sealed class DiagramRectanglePrimitive : DiagramPrimitive
    {
        public DiagramRect Bounds { get; }
        public string Stroke { get; }
        public string Fill { get; }
        public double Thickness { get; }
        public double Radius { get; }
        public IReadOnlyList<double> Dash { get; }

        public DiagramRectanglePrimitive(string id, DiagramLayerId layer, string targetKey,
            DiagramRect bounds, string stroke, string fill = null, double thickness = 1,
            double radius = 0, IReadOnlyList<double> dash = null)
            : base(id, layer, targetKey)
        {
            Bounds = bounds;
            Stroke = stroke;
            Fill = fill;
            Thickness = thickness;
            Radius = radius;
            Dash = dash ?? Array.Empty<double>();
        }
    }

    public sealed class DiagramEllipsePrimitive : DiagramPrimitive
    {
        public DiagramRect Bounds { get; }
        public string Stroke { get; }
        public string Fill { get; }
        public double Thickness { get; }

        public DiagramEllipsePrimitive(string id, DiagramLayerId layer, string targetKey,
            DiagramRect bounds, string stroke, string fill = null, double thickness = 1)
            : base(id, layer, targetKey)
        {
            Bounds = bounds;
            Stroke = stroke;
            Fill = fill;
            Thickness = thickness;
        }
    }

    public sealed class DiagramPolylinePrimitive : DiagramPrimitive
    {
        public IReadOnlyList<DiagramPoint> Points { get; }
        public string Stroke { get; }
        public string Fill { get; }
        public double Thickness { get; }
        public bool Closed { get; }

        public DiagramPolylinePrimitive(string id, DiagramLayerId layer, string targetKey,
            IReadOnlyList<DiagramPoint> points, string stroke, string fill,
            double thickness, bool closed)
            : base(id, layer, targetKey)
        {
            Points = points ?? Array.Empty<DiagramPoint>();
            Stroke = stroke;
            Fill = fill;
            Thickness = thickness;
            Closed = closed;
        }
    }

    public sealed class DiagramTextPrimitive : DiagramPrimitive
    {
        public string Text { get; }
        public DiagramPoint Position { get; }
        public string Foreground { get; }
        public double FontSize { get; }
        public bool Bold { get; }
        public double Rotation { get; }
        public double MaxWidth { get; }
        public bool Centered { get; }

        public DiagramTextPrimitive(string id, DiagramLayerId layer, string targetKey,
            string text, DiagramPoint position, string foreground, double fontSize,
            bool bold = false, double rotation = 0, double maxWidth = 0, bool centered = false)
            : base(id, layer, targetKey)
        {
            Text = text ?? string.Empty;
            Position = position;
            Foreground = foreground;
            FontSize = fontSize;
            Bold = bold;
            Rotation = rotation;
            MaxWidth = maxWidth;
            Centered = centered;
        }
    }

    public sealed class DiagramWarningBadgePrimitive : DiagramPrimitive
    {
        public DiagramRect Bounds { get; }
        public string Text { get; }
        public string Fill { get; }
        public string ToolTip { get; }

        public DiagramWarningBadgePrimitive(string id, string targetKey, DiagramRect bounds,
            string text, string fill, string toolTip)
            : base(id, DiagramLayerId.Overlays, targetKey)
        {
            Bounds = bounds;
            Text = text ?? string.Empty;
            Fill = fill;
            ToolTip = toolTip;
        }
    }

    public sealed class DiagramHitRegion
    {
        public string Id { get; }
        public DiagramRect Bounds { get; }
        public string ActionKey { get; }
        public string ToolTip { get; }
        public long? RevitElementId { get; }

        public DiagramHitRegion(string id, DiagramRect bounds, string actionKey,
            string toolTip = null, long? revitElementId = null)
        {
            Id = id ?? string.Empty;
            Bounds = bounds;
            ActionKey = actionKey ?? string.Empty;
            ToolTip = toolTip;
            RevitElementId = revitElementId;
        }
    }

    public sealed class DiagramLayoutRequest
    {
        public DiagramScene Scene { get; }
        public DiagramCanvasSettings Settings { get; }
        public IReadOnlyList<PaperSizeConfig> PaperSizes { get; }
        public IReadOnlyList<CustomSymbolDefinition> Symbols { get; }
        public double ViewportWidth { get; }
        public double ViewportHeight { get; }
        public string Foreground { get; }

        public DiagramLayoutRequest(DiagramScene scene, DiagramCanvasSettings settings,
            IReadOnlyList<PaperSizeConfig> paperSizes,
            IReadOnlyList<CustomSymbolDefinition> symbols,
            double viewportWidth, double viewportHeight,
            string foreground = "#FFFFFFFF")
        {
            Scene = scene ?? DiagramScene.Empty;
            Settings = settings ?? new DiagramCanvasSettings();
            PaperSizes = paperSizes ?? Array.Empty<PaperSizeConfig>();
            Symbols = symbols ?? Array.Empty<CustomSymbolDefinition>();
            ViewportWidth = Math.Max(0, viewportWidth);
            ViewportHeight = Math.Max(0, viewportHeight);
            Foreground = string.IsNullOrWhiteSpace(foreground) ? "#FFFFFFFF" : foreground;
        }
    }

    public sealed class DiagramLayoutSnapshot
    {
        private readonly IReadOnlyDictionary<DiagramLayerId, IReadOnlyList<DiagramPrimitive>> _layers;

        public double Width { get; }
        public double Height { get; }
        public DiagramRect? PaperBounds { get; }
        public double MinimumElevation { get; }
        public double ElevationRange { get; }
        public double DrawTop { get; }
        public double DrawHeight { get; }
        public IReadOnlyList<DiagramHitRegion> HitRegions { get; }
        public IReadOnlyDictionary<string, IReadOnlyList<string>> LoopSideGroups { get; }
        public int PrimitiveCount => _layers.Values.Sum(items => items.Count);

        public DiagramLayoutSnapshot(double width, double height, DiagramRect? paperBounds,
            double minimumElevation, double elevationRange, double drawTop, double drawHeight,
            IDictionary<DiagramLayerId, List<DiagramPrimitive>> layers,
            IList<DiagramHitRegion> hitRegions,
            IDictionary<string, IReadOnlyList<string>> loopSideGroups)
        {
            Width = width;
            Height = height;
            PaperBounds = paperBounds;
            MinimumElevation = minimumElevation;
            ElevationRange = elevationRange;
            DrawTop = drawTop;
            DrawHeight = drawHeight;
            _layers = new ReadOnlyDictionary<DiagramLayerId, IReadOnlyList<DiagramPrimitive>>(
                layers.ToDictionary(pair => pair.Key,
                    pair => (IReadOnlyList<DiagramPrimitive>)new ReadOnlyCollection<DiagramPrimitive>(
                        new List<DiagramPrimitive>(pair.Value))));
            HitRegions = new ReadOnlyCollection<DiagramHitRegion>(new List<DiagramHitRegion>(hitRegions));
            LoopSideGroups = new ReadOnlyDictionary<string, IReadOnlyList<string>>(
                new Dictionary<string, IReadOnlyList<string>>(loopSideGroups, StringComparer.OrdinalIgnoreCase));
        }

        public IReadOnlyList<DiagramPrimitive> GetLayer(DiagramLayerId layer)
        {
            IReadOnlyList<DiagramPrimitive> result;
            return _layers.TryGetValue(layer, out result)
                ? result
                : Array.Empty<DiagramPrimitive>();
        }

        public DiagramHitRegion HitTest(DiagramPoint point)
        {
            for (int i = HitRegions.Count - 1; i >= 0; i--)
                if (HitRegions[i].Bounds.Contains(point)) return HitRegions[i];
            return null;
        }
    }

    /// <summary>
    /// Pure, deterministic diagram layout. It owns all coordinate calculations and
    /// emits stable primitive IDs without referencing WPF or the Revit API.
    /// </summary>
    public sealed class DiagramLayoutEngine
    {
        private const double MarginTop = 16;
        private const double MarginBottom = 16;
        private readonly Dictionary<DiagramLayerId, List<DiagramPrimitive>> _layers;
        private readonly List<DiagramHitRegion> _hits = new List<DiagramHitRegion>();
        private readonly Dictionary<string, IReadOnlyList<string>> _sideGroups =
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        private int _sequence;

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
            _sequence = 0;

            DiagramScene scene = request.Scene;
            List<LevelAnchor> levels = scene.Levels
                .Where(level => level.IncludedInLayout)
                .OrderBy(level => level.ElevationFeet)
                .ToList();
            if (levels.Count == 0 || request.ViewportWidth < 1 || request.ViewportHeight < 1)
                return Snapshot(request.ViewportWidth, request.ViewportHeight, null, 0, 1, 0, 0);

            double minElev = levels[0].ElevationFeet;
            double maxElev = levels[levels.Count - 1].ElevationFeet;
            double range = Math.Max(1.0, maxElev - minElev);
            PaperSizeConfig paper = request.PaperSizes.FirstOrDefault(item =>
                string.Equals(item.Id, request.Settings.SelectedPaperSizeId, StringComparison.Ordinal));
            bool hasPaper = paper != null && paper.WidthMm > 0 && paper.HeightMm > 0;
            const double paperPad = 10;
            double pLeft = 0, pTop = 0, pW = 0, pH = 0;
            double ml = 0, mt = 0, mr = 0, mb = 0;
            if (hasPaper)
            {
                double availW = request.ViewportWidth - 2 * paperPad;
                double availH = request.ViewportHeight - 2 * paperPad;
                double scale = Math.Min(availW * 0.85 / 297.0, availH * 0.85 / 210.0);
                pW = paper.WidthMm * scale;
                pH = paper.HeightMm * scale;
                pLeft = paperPad + (availW - pW) / 2.0;
                pTop = paperPad + (availH - pH) / 2.0;
                ml = paper.MarginLeftMm * scale;
                mt = paper.MarginTopMm * scale;
                mr = paper.MarginRightMm * scale;
                mb = paper.MarginBottomMm * scale;
            }

            double drawLeft = hasPaper ? pLeft + ml : 8;
            double drawTop = hasPaper ? pTop + mt : MarginTop;
            double drawBottom = hasPaper ? pTop + pH - mb : request.ViewportHeight - MarginBottom;
            double drawH = Math.Max(1, drawBottom - drawTop);
            double effectiveW = hasPaper ? pW - ml - mr : request.ViewportWidth - drawLeft - 8;
            double laneCenter = drawLeft + effectiveW / 2.0;
            double totalW = hasPaper ? pLeft + pW + pLeft : request.ViewportWidth;
            double preRight = hasPaper ? pLeft + pW - mr : totalW - 4;

            IReadOnlyList<PanelColumn> columns = Columns(scene, levels);
            if (columns.Count > 1)
            {
                double width = Arrange(columns, request.Settings, drawLeft, effectiveW, !hasPaper);
                if (!hasPaper) totalW = Math.Max(totalW, drawLeft + width + 8);
            }

            foreach (PanelCluster panel in columns.Count > 1 ? Array.Empty<PanelCluster>() : scene.Panels)
            {
                if (!panel.ElevationFeet.HasValue) continue;
                int loopCount = Math.Min(panel.ConfigLoopCount > 0 ? panel.ConfigLoopCount : panel.Loops.Count, 16);
                if (loopCount == 0) continue;
                double slot = 174.0 / loopCount;
                double rectLeft = laneCenter - 100;
                for (int i = 0; i < Math.Min(panel.Loops.Count, loopCount); i++)
                {
                    LoopCluster loop = panel.Loops[i];
                    if (!loop.IsFlipped || loop.Rows.Count == 0 || loop.Devices.Count == 0) continue;
                    int maxPerRow = (int)Math.Ceiling((double)loop.Devices.Count / Math.Max(2, loop.WireCount));
                    double laneX = rectLeft + slot * (i + 0.5);
                    double spacing = request.Settings.DeviceSpacingPx > 0
                        ? request.Settings.DeviceSpacingPx
                        : (preRight - laneX) / (maxPerRow + 1);
                    totalW = Math.Max(totalW,
                        laneX + spacing * (maxPerRow + 1 + (loop.WireCount > 2 ? 1 : 0)) + 10);
                }
            }

            double drawRight = hasPaper ? pLeft + pW - mr : totalW - 4;
            effectiveW = drawRight - drawLeft;
            DiagramRect? paperBounds = null;
            if (hasPaper)
            {
                paperBounds = new DiagramRect(pLeft, pTop, pW, pH);
                Rect("paper:border", DiagramLayerId.Background, null, paperBounds.Value,
                    "#55BBBBBB", null, 1, 0, new[] { 6.0, 4.0 });
                Text("paper:label", DiagramLayerId.Background, null, paper.Name,
                    pLeft + 5, pTop - 14, "#55BBBBBB", 8);
            }

            var yByElevation = new Dictionary<double, double>();
            for (int i = 0; i < levels.Count; i++)
            {
                LevelAnchor level = levels[i];
                double y = ElevationToY(level.ElevationFeet, minElev, range, drawTop, drawH);
                yByElevation[level.ElevationFeet] = y;
                if (level.LineVisible)
                {
                    string target = level.Name + "|line";
                    Line("level:line:" + level.Name, DiagramLayerId.Levels, target,
                        drawLeft, y, drawRight, y, "#55FFFFFF", 1, new[] { 10.0, 4.0, 4.0, 4.0 });
                    _hits.Add(new DiagramHitRegion("hit:" + target,
                        new DiagramRect(drawLeft, y - 5, drawRight - drawLeft, 10), target));
                }
                if (level.TextAboveVisible)
                {
                    string target = level.Name + "|text-above";
                    Text("level:above:" + level.Name, DiagramLayerId.Levels, target,
                        level.TextAbove, drawLeft, y - 13, "#AAFFFFFF", 8, true, 0, effectiveW - 16);
                    _hits.Add(new DiagramHitRegion("hit:" + target,
                        new DiagramRect(drawLeft, y - 14, Math.Min(effectiveW, EstimateTextWidth(level.TextAbove, 8) + 8), 14), target));
                }
                if (i > 0 && levels[i - 1].TextBelowVisible)
                {
                    string name = levels[i - 1].Name;
                    string target = name + "|text-below";
                    Text("level:below:" + name + ":" + i, DiagramLayerId.Levels, target,
                        name, drawLeft, y + 1, "#AAFFFFFF", 8, true, 0, effectiveW - 16);
                    _hits.Add(new DiagramHitRegion("hit:" + target,
                        new DiagramRect(drawLeft, y, Math.Min(effectiveW, EstimateTextWidth(name, 8) + 8), 14), target));
                }
            }

            var panelBounds = new Dictionary<string, DiagramRect>(StringComparer.OrdinalIgnoreCase);
            var loopAnchors = new Dictionary<string, DiagramPoint>(StringComparer.OrdinalIgnoreCase);
            var symbols = request.Symbols
                .Where(item => item != null && !string.IsNullOrWhiteSpace(item.Name))
                .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

            foreach (PanelCluster panel in scene.Panels)
            {
                PanelColumn column = columns.Count > 1
                    ? columns.FirstOrDefault(item => item.Panels.Contains(panel))
                    : null;
                double left = column?.Left ?? drawLeft;
                double right = column?.Right ?? drawRight;
                double panelLeft = column?.PanelLeft ?? drawLeft + (effectiveW - PanelWidth) / 2.0;
                BuildPanel(request, panel, levels, minElev, range, left, right,
                    drawTop, drawH, panelLeft, symbols, panelBounds, loopAnchors);
            }

            BuildOverlays(request, panelBounds, loopAnchors);
            return Snapshot(totalW, request.ViewportHeight, paperBounds, minElev, range, drawTop, drawH);
        }

        // ── Columns ─────────────────────────────────────────────────────────

        private const double PanelWidth = 200;

        /// <summary>Beside the box: the earth symbol and the name of the supply.</summary>
        private const double RoomRightOfPanel = 44;

        private const double GapBetweenColumns = 14;

        /// <summary>The least room for a panel with its loops when several stand side by side.</summary>
        private const double SmallestColumn = 350;

        /// <summary>Panels that stand above each other in the drawing, with the room they have.</summary>
        private sealed class PanelColumn
        {
            public readonly List<PanelCluster> Panels = new List<PanelCluster>();
            public double Left;
            public double Right;
            public double PanelLeft;
        }

        /// <summary>
        /// The width the drawing needs to stay readable: 0 when one column is enough and any width does. The view zooms out
        /// to it.
        /// </summary>
        public static double WidthNeeded(DiagramScene scene)
        {
            if (scene == null) return 0;
            int columns = Columns(scene, scene.Levels
                .Where(level => level.IncludedInLayout)
                .OrderBy(level => level.ElevationFeet)
                .ToList()).Count;
            return columns < 2 ? 0 : columns * SmallestColumn + 16;
        }

        /// <summary>
        /// Panels stand above each other as long as they do not meet. Two panels on one level would be drawn on top of each
        /// other, and the loops of a lower panel would run across the box of a higher one: those stand side by side.
        /// </summary>
        private static IReadOnlyList<PanelColumn> Columns(DiagramScene scene, IReadOnlyList<LevelAnchor> levels)
        {
            var columns = new List<PanelColumn>();
            foreach (PanelCluster panel in scene.Panels)
            {
                if (!FloorOf(panel, levels).HasValue) continue;
                PanelColumn free = columns.FirstOrDefault(column =>
                    column.Panels.All(other => !Meet(panel, other, levels)));
                if (free == null) columns.Add(free = new PanelColumn());
                free.Panels.Add(panel);
            }
            return columns;
        }

        private static double? FloorOf(PanelCluster panel, IReadOnlyList<LevelAnchor> levels)
            => panel.ElevationFeet.HasValue
                ? levels.LastOrDefault(level => level.ElevationFeet <= panel.ElevationFeet.Value + 0.001)?.ElevationFeet
                : null;

        private static bool Meet(PanelCluster one, PanelCluster other, IReadOnlyList<LevelAnchor> levels)
        {
            double floorOne = FloorOf(one, levels).Value, floorOther = FloorOf(other, levels).Value;
            if (Math.Abs(floorOne - floorOther) < 0.001) return true;
            PanelCluster lower = floorOne < floorOther ? one : other;
            double upperFloor = Math.Max(floorOne, floorOther);
            return lower.Loops.Any(loop => loop.Rows.Count > 0
                && LevelOf(loop, levels) >= upperFloor - 0.001);
        }

        /// <summary>The level a loop is drawn on: the one nearest to where most of its devices are.</summary>
        private static double LevelOf(LoopCluster loop, IReadOnlyList<LevelAnchor> levels)
        {
            double elevation = loop.Rows.OrderByDescending(row => row.DeviceCount).First().ElevationFeet;
            return levels.OrderBy(level => Math.Abs(level.ElevationFeet - elevation)).First().ElevationFeet;
        }

        /// <summary>
        /// Gives each column its place and returns the width of all of them. The boxes stand at the side of the column that
        /// the loops leave free. With <paramref name="mayGrow"/> a column gets the room its loops need; paper has the width
        /// it has.
        /// </summary>
        private static double Arrange(IReadOnlyList<PanelColumn> columns, DiagramCanvasSettings settings,
            double drawLeft, double width, bool mayGrow)
        {
            double share = width / columns.Count;
            if (mayGrow) share = Math.Max(SmallestColumn, share);

            double x = drawLeft;
            foreach (PanelColumn column in columns)
            {
                double gap = column == columns[0] ? 0 : GapBetweenColumns;
                bool loopsLeft = false, loopsRight = false;
                double needLeft = 0, needRight = RoomRightOfPanel;
                foreach (PanelCluster panel in column.Panels)
                {
                    int loopCount = Math.Min(panel.ConfigLoopCount > 0 ? panel.ConfigLoopCount : panel.Loops.Count, 16);
                    for (int i = 0; i < Math.Min(panel.Loops.Count, loopCount); i++)
                    {
                        LoopCluster loop = panel.Loops[i];
                        if (loop.Rows.Count == 0 || loop.Devices.Count == 0) continue;
                        loopsLeft |= !loop.IsFlipped;
                        loopsRight |= loop.IsFlipped;
                        if (!mayGrow || settings.DeviceSpacingPx <= 0) continue;

                        int wires = Math.Max(2, loop.WireCount);
                        int perRow = BuildDisplayRows(loop, wires, settings.ShowRepetitions).Max(row => row.Count);
                        double length = settings.DeviceSpacingPx * (perRow + 1 + (wires > 2 ? 1 : 0)) + 10;
                        double lane = 174.0 / loopCount * (i + 0.5);
                        if (loop.IsFlipped) needRight = Math.Max(needRight, lane + length - PanelWidth);
                        else needLeft = Math.Max(needLeft, length - lane);
                    }
                }

                double free = Math.Max(0, share - gap - PanelWidth - RoomRightOfPanel);
                double roomLeft = loopsLeft && loopsRight ? free / 2 : loopsRight ? 0 : free;
                roomLeft = Math.Max(roomLeft, needLeft);
                double roomRight = Math.Max(share - gap - PanelWidth - roomLeft, needRight);

                column.Left = x + gap;
                column.PanelLeft = column.Left + roomLeft;
                column.Right = column.PanelLeft + PanelWidth + roomRight;
                x = mayGrow ? column.Right : x + share;
            }
            return x - drawLeft;
        }

        private void BuildPanel(DiagramLayoutRequest request, PanelCluster panel,
            IReadOnlyList<LevelAnchor> levels, double minElev, double range,
            double drawLeft, double drawRight, double drawTop, double drawH, double panelLeft,
            IReadOnlyDictionary<string, CustomSymbolDefinition> symbols,
            IDictionary<string, DiagramRect> panelBounds,
            IDictionary<string, DiagramPoint> loopAnchors)
        {
            if (!panel.ElevationFeet.HasValue) return;
            LevelAnchor floor = levels.LastOrDefault(level => level.ElevationFeet <= panel.ElevationFeet.Value + 0.001);
            if (floor == null) return;
            LevelAnchor ceiling = levels.FirstOrDefault(level => level.ElevationFeet > panel.ElevationFeet.Value + 0.001);
            double zoneBottom = ElevationToY(floor.ElevationFeet, minElev, range, drawTop, drawH);
            double zoneTop = ceiling == null ? drawTop : ElevationToY(ceiling.ElevationFeet, minElev, range, drawTop, drawH);
            const double panelW = PanelWidth, panelH = 80, rightW = 26;
            if (zoneBottom - zoneTop < panelH + 8) return;
            PanelDiagramSettings cfg;
            if (!request.Settings.PanelSettings.TryGetValue(panel.Name, out cfg)) cfg = new PanelDiagramSettings();
            int labelled = cfg.OutputLabels.Take(cfg.OutCount).Count(label => !string.IsNullOrWhiteSpace(label));
            double belowH = cfg.OutCount == 0 ? 0 : labelled == 0 ? 13 : 21 + (labelled - 1) * 12;
            double left = panelLeft;
            double top = zoneBottom - 10 - belowH - panelH;
            DiagramRect bounds = new DiagramRect(left, top, panelW, panelH);
            panelBounds[panel.Name] = bounds;
            string target = "panel::" + panel.Name;
            string strong = "#CCFFFFFF", dim = "#66FFFFFF", dimmer = "#33FFFFFF";
            Rect("panel:border:" + panel.Name, DiagramLayerId.Entities, target, bounds,
                strong, "#18FFFFFF", 1, 3);
            _hits.Add(new DiagramHitRegion("hit:" + target, bounds, target));

            int loopCount = Math.Min(panel.ConfigLoopCount > 0 ? panel.ConfigLoopCount : panel.Loops.Count, 16);
            double leftW = panelW - rightW;
            double headerH = 43;
            if (loopCount > 0 && panelH > headerH + 12)
            {
                double slot = leftW / loopCount;
                Line(null, DiagramLayerId.Entities, target, left + 1, top + headerH,
                    left + leftW, top + headerH, dim);
                for (int i = 0; i < loopCount; i++)
                {
                    double cellLeft = left + slot * i;
                    if (i < loopCount - 1)
                        Line(null, DiagramLayerId.Entities, target, cellLeft + slot, top + 1,
                            cellLeft + slot, top + headerH - 1, dimmer);
                    string raw = i < panel.Loops.Count ? panel.Loops[i].LoopName : (i + 1).ToString(CultureInfo.InvariantCulture);
                    // A bare number says what it is. A name of its own, such as "Line 1.1", says so already
                    string label = raw.Length > 3 ? raw : "Loop " + raw;
                    Text("panel:loop-label:" + panel.Name + ":" + i, DiagramLayerId.Entities, target,
                        label, cellLeft + slot / 2, top + headerH - 3, strong, 7, false, -90, headerH - 4, true);
                }
            }

            double rightLeft = left + leftW;
            Line(null, DiagramLayerId.Entities, target, rightLeft, top + 1, rightLeft, top + panelH - 1, dim);
            double divY = top + panelH / 2;
            Line(null, DiagramLayerId.Entities, target, rightLeft + 1, divY, left + panelW - 1, divY, dim);
            DrawBattery(panel.Name, rightLeft + rightW / 2, top + panelH / 4, strong, dim, target);
            DrawPsu(panel.Name, rightLeft + 2, divY + 2, rightW - 4, panelH / 2 - 4, strong, dim, target);

            double groundX = left + panelW + 14;
            Line(null, DiagramLayerId.Entities, target, left + panelW, divY, groundX, divY, dim);
            Line(null, DiagramLayerId.Entities, target, groundX, divY, groundX, divY + 14, dim);
            Line(null, DiagramLayerId.Entities, target, groundX - 6, divY + 14, groundX + 6, divY + 14, strong);
            Line(null, DiagramLayerId.Entities, target, groundX - 4, divY + 18, groundX + 4, divY + 18, strong);
            Line(null, DiagramLayerId.Entities, target, groundX - 2, divY + 22, groundX + 2, divY + 22, strong);

            string[] nameParts = (cfg.Name ?? string.Empty).Split('\n');
            double bodyTop = loopCount > 0 ? top + headerH + 2 : top;
            Text("panel:subtitle1:" + panel.Name, DiagramLayerId.Entities, target,
                nameParts.Length > 0 ? nameParts[0] : string.Empty,
                left + leftW / 2, bodyTop + 3, dim, 5.5, true, 0, leftW - 4, true);
            Text("panel:subtitle2:" + panel.Name, DiagramLayerId.Entities, target,
                nameParts.Length > 1 ? nameParts[1] : string.Empty,
                left + leftW / 2, bodyTop + 11, dim, 5.5, false, 0, leftW - 4, true);
            Text("panel:name:" + panel.Name, DiagramLayerId.Entities, target,
                panel.Name, left + leftW / 2, bodyTop + 28, strong, 11, true, 0, leftW - 8, true);
            Text("panel:supply:" + panel.Name, DiagramLayerId.Entities, target,
                cfg.Supply, left + panelW + 5, top + panelH - 10, dim, 6);

            double outStart = left + 4, outY = top + panelH - 1;
            var labelledOuts = new List<int>();
            for (int i = 0; i < cfg.OutCount; i++)
            {
                double x = outStart + i * 11;
                Rect("panel:out:" + panel.Name + ":" + i, DiagramLayerId.Entities, target,
                    new DiagramRect(x, outY, 11, 14), dim, "#10FFFFFF");
                Text("panel:out-label:" + panel.Name + ":" + i, DiagramLayerId.Entities, target,
                    "Out" + (i + 1), x + 5.5, outY + 12, strong, 4.5, false, -90, 12, true);
                if (cfg.OutputLabels.Count > i && !string.IsNullOrWhiteSpace(cfg.OutputLabels[i]))
                    labelledOuts.Add(i);
            }
            labelledOuts.Sort((a, b) => b.CompareTo(a));
            for (int slot = 0; slot < labelledOuts.Count; slot++)
            {
                int index = labelledOuts[slot];
                double x = outStart + index * 11 + 5.5;
                double y = outY + 22 + slot * 12;
                Line(null, DiagramLayerId.Entities, target, x, outY + 14, x, y, strong, .8);
                Line(null, DiagramLayerId.Entities, target, x, y, outStart + 200, y, strong, .8);
                Text(null, DiagramLayerId.Entities, target, cfg.OutputLabels[index], x + 2, y - 7.5, strong, 5.5);
            }

            BuildLoops(request, panel, bounds, levels, minElev, range, drawLeft, drawRight,
                drawTop, drawH, symbols, loopAnchors);
        }

        private void BuildLoops(DiagramLayoutRequest request, PanelCluster panel, DiagramRect panelBounds,
            IReadOnlyList<LevelAnchor> levels, double minElev, double range,
            double drawLeft, double drawRight, double drawTop, double drawH,
            IReadOnlyDictionary<string, CustomSymbolDefinition> symbols,
            IDictionary<string, DiagramPoint> loopAnchors)
        {
            int loopCount = Math.Min(panel.ConfigLoopCount > 0 ? panel.ConfigLoopCount : panel.Loops.Count, 16);
            if (loopCount == 0) return;
            double slotWire = 174.0 / loopCount;
            var majority = new Dictionary<int, double>();
            for (int i = 0; i < panel.Loops.Count; i++)
                if (panel.Loops[i].Rows.Count > 0)
                    majority[i] = panel.Loops[i].Rows.OrderByDescending(row => row.DeviceCount).First().ElevationFeet;
            var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            foreach (KeyValuePair<int, double> item in majority)
            {
                LoopCluster loop = panel.Loops[item.Key];
                string key = item.Value.ToString("F3", CultureInfo.InvariantCulture) + (loop.IsFlipped ? "|R" : "|L");
                List<int> list;
                if (!groups.TryGetValue(key, out list)) groups[key] = list = new List<int>();
                list.Add(item.Key);
            }
            foreach (List<int> group in groups.Values)
            {
                group.Sort((a, b) => panel.Loops[a].Rank.CompareTo(panel.Loops[b].Rank));
                IReadOnlyList<string> keys = new ReadOnlyCollection<string>(group.Select(i => panel.Loops[i].Key).ToList());
                foreach (string key in keys) _sideGroups[key] = keys;
            }

            foreach (KeyValuePair<int, double> item in majority)
            {
                int index = item.Key;
                LoopCluster loop = panel.Loops[index];
                string groupKey = item.Value.ToString("F3", CultureInfo.InvariantCulture) + (loop.IsFlipped ? "|R" : "|L");
                List<int> group = groups[groupKey];
                int rank = Math.Max(0, group.IndexOf(index));
                double levelY = levels.Select(level => new
                    {
                        Level = level,
                        Y = ElevationToY(level.ElevationFeet, minElev, range, drawTop, drawH)
                    })
                    .OrderBy(value => Math.Abs(value.Level.ElevationFeet - item.Value)).First().Y;
                double zoneTopY = levels.Select(level => ElevationToY(level.ElevationFeet, minElev, range, drawTop, drawH))
                    .Where(y => y < levelY - 1).DefaultIfEmpty(drawTop).Max();
                int wireCount = Math.Max(2, loop.WireCount);
                List<DisplaySlot>[] displayRows = BuildDisplayRows(
                    loop, wireCount, request.Settings.ShowRepetitions);
                double spacingY = Math.Max(4, request.Settings.WireSpacingPx);
                var heights = group.ToDictionary(i => i, i => spacingY * (Math.Max(2, panel.Loops[i].WireCount) - 1));
                double maxHeight = heights.Values.Max();
                double effectiveLevelY = Math.Min(levelY, panelBounds.Y - maxHeight - 2);
                double zoneAvailable = effectiveLevelY - zoneTopY;
                double loopHeight = heights[index];
                if (zoneAvailable < loopHeight + 4) continue;
                double gap = Math.Max(2, (zoneAvailable - heights.Values.Sum()) / (group.Count + 1));
                double below = 0;
                for (int i = 0; i < rank; i++) below += heights[group[i]];
                double bottomY = effectiveLevelY - gap * (rank + 1) - below;
                double topY = bottomY - loopHeight;
                double laneX = panelBounds.X + slotWire * (index + .5);
                int total = loop.Devices.Count;
                int maxPerRow = displayRows.Length == 0
                    ? 0
                    : displayRows.Max(row => row.Count);
                double naturalSpan = loop.IsFlipped ? drawRight - laneX : laneX - drawLeft;
                double spacingX = request.Settings.DeviceSpacingPx > 0 && total > 0
                    ? request.Settings.DeviceSpacingPx
                    : maxPerRow > 0 ? naturalSpan / (maxPerRow + 1) : naturalSpan;
                double direction = loop.IsFlipped ? 1 : -1;
                double far = total > 0
                    ? laneX + direction * spacingX * (maxPerRow + 1 + (wireCount > 2 ? 1 : 0))
                    : laneX;
                string wireColor = NormalizeColor(loop.WireColor, "#99FFFFFF");
                string target = loop.Key;
                double[] wireY = new double[wireCount];
                for (int i = 0; i < wireCount; i++) wireY[i] = bottomY - i * spacingY;
                Line(null, DiagramLayerId.Wires, target, laneX, panelBounds.Y, laneX, wireY[wireCount - 1], wireColor);
                double near = laneX + direction * spacingX;
                for (int i = 0; i < wireCount; i++)
                {
                    bool spine = i == 0 || i == wireCount - 1;
                    double start = spine ? laneX : near;
                    Line("loop:wire:" + target + ":" + i, DiagramLayerId.Wires, target,
                        Math.Min(start, far), wireY[i], Math.Max(start, far), wireY[i], wireColor);
                }
                for (int i = 0; i + 1 < wireCount; i += 2)
                    Line(null, DiagramLayerId.Wires, target, far, wireY[i], far, wireY[i + 1], wireColor);
                for (int i = 1; i + 1 < wireCount; i += 2)
                    Line(null, DiagramLayerId.Wires, target, near, wireY[i], near, wireY[i + 1], wireColor);
                DiagramRect hit = new DiagramRect(Math.Min(laneX, far), topY - 2,
                    Math.Max(8, Math.Abs(far - laneX)), loopHeight + 4);
                _hits.Add(new DiagramHitRegion("hit:loop:" + target, hit, "loop::" + target));
                loopAnchors[target] = new DiagramPoint(laneX + direction * 10, topY);
                DrawDevices(request, loop, displayRows, symbols, laneX, wireY,
                    spacingX, direction, wireColor);
            }
        }

        private void DrawDevices(DiagramLayoutRequest request, LoopCluster loop,
            IReadOnlyList<DisplaySlot>[] displayRows,
            IReadOnlyDictionary<string, CustomSymbolDefinition> symbols,
            double laneX, double[] wireY, double spacingX, double direction, string wireColor)
        {
            int total = loop.Devices.Count;
            if (total == 0) return;
            int wireCount = wireY.Length;
            const double radius = 3.5;
            for (int row = 0; row < wireCount; row++)
            {
                bool reverse = row % 2 == 1;
                int columnOffset = row == 0 || row == wireCount - 1 ? 1 : 2;
                IReadOnlyList<DisplaySlot> rowSlots = displayRows[row];
                for (int display = 0; display < rowSlots.Count; display++)
                {
                    int physical = reverse ? rowSlots.Count - 1 - display : display;
                    DisplaySlot slot = rowSlots[physical];
                    int index = slot.DeviceIndex;
                    double x = laneX + direction * (spacingX * columnOffset + spacingX * display);
                    double y = wireY[row];
                    if (slot.IsDots)
                    {
                        for (int dot = -1; dot <= 1; dot++)
                            Ellipse("device:dots:" + loop.Key + ":" + row + ":" + display + ":" + dot,
                                DiagramLayerId.Entities, loop.Key,
                                new DiagramRect(x + dot * spacingX * .286 - 1.5, y - 1.5, 3, 3),
                                null, wireColor, 0);
                        continue;
                    }
                    DeviceSlot device = loop.Devices[index];
                    if (request.Settings.ShowAddressLabels)
                    {
                        string loopName = loop.LoopName.StartsWith("Loop ", StringComparison.OrdinalIgnoreCase)
                            ? loop.LoopName.Substring(5).Trim() : loop.LoopName;
                        int number;
                        if (int.TryParse(loopName, out number)) loopName = number.ToString("D2", CultureInfo.InvariantCulture);
                        string address = device.Address;
                        if (int.TryParse(address, out number)) address = number.ToString("D3", CultureInfo.InvariantCulture);
                        Text("device:address:" + loop.Key + ":" + index, DiagramLayerId.Entities, loop.Key,
                            loopName + "." + address, x, Math.Max(MarginTop - 2, y - radius - request.Settings.LabelOffsetPx),
                            wireColor, 7, false, -90, 0, true);
                    }
                    CustomSymbolDefinition symbol;
                    if (!string.IsNullOrWhiteSpace(device.SymbolKey) && symbols.TryGetValue(device.SymbolKey, out symbol))
                        AddSymbol(loop.Key, index, x, y, radius * 2.8, symbol, "#CCFFFFFF");
                    else
                        Ellipse("device:" + loop.Key + ":" + index, DiagramLayerId.Entities, loop.Key,
                            new DiagramRect(x - radius, y - radius, radius * 2, radius * 2),
                            "#CCFFFFFF", "#44FFFFFF");
                }
            }
        }

        private static List<DisplaySlot>[] BuildDisplayRows(
            LoopCluster loop, int wireCount, bool compress)
        {
            var all = new List<DisplaySlot>();
            if (!compress)
            {
                for (int i = 0; i < loop.Devices.Count; i++)
                    all.Add(new DisplaySlot(i, false));
            }
            else
            {
                int start = 0;
                while (start < loop.Devices.Count)
                {
                    int end = start + 1;
                    string type = loop.Devices[start].DeviceType;
                    while (end < loop.Devices.Count
                        && string.Equals(loop.Devices[end].DeviceType, type, StringComparison.Ordinal))
                        end++;
                    int length = end - start;
                    if (length >= 4)
                    {
                        all.Add(new DisplaySlot(start, false));
                        all.Add(new DisplaySlot(-1, true));
                        all.Add(new DisplaySlot(end - 1, false));
                    }
                    else
                    {
                        for (int i = start; i < end; i++)
                            all.Add(new DisplaySlot(i, false));
                    }
                    start = end;
                }
            }

            var rows = new List<DisplaySlot>[wireCount];
            int remaining = all.Count;
            int offset = 0;
            for (int source = wireCount - 1; source >= 0; source--)
            {
                int count = (remaining + source) / (source + 1);
                int row = wireCount - 1 - source;
                rows[row] = all.GetRange(offset, count);
                offset += count;
                remaining -= count;
            }
            for (int row = 0; row + 1 < rows.Length; row++)
            {
                if (rows[row].Count > 0 && rows[row][rows[row].Count - 1].IsDots
                    && rows[row + 1].Count > 0)
                {
                    rows[row].Add(rows[row + 1][0]);
                    rows[row + 1].RemoveAt(0);
                }
            }
            return rows;
        }

        private sealed class DisplaySlot
        {
            public int DeviceIndex { get; }
            public bool IsDots { get; }
            public DisplaySlot(int deviceIndex, bool isDots)
            {
                DeviceIndex = deviceIndex;
                IsDots = isDots;
            }
        }

        private void AddSymbol(string target, int deviceIndex, double cx, double cy, double size,
            CustomSymbolDefinition symbol, string defaultStroke)
        {
            if (symbol.Elements == null) return;
            double scale = size / 10.0;
            double ox = cx - symbol.SnapOriginXMm * scale;
            double oy = cy - symbol.SnapOriginYMm * scale;
            for (int i = 0; i < symbol.Elements.Count; i++)
            {
                SymbolElement element = symbol.Elements[i];
                if (element.Points == null || element.Points.Count < 2) continue;
                string stroke = NormalizeColor(element.StrokeColor, defaultStroke);
                string fill = element.IsFilled ? NormalizeColor(element.FillColor, "#00000000") : null;
                double thickness = Math.Max(.6, element.StrokeThicknessMm * scale);
                string id = "symbol:" + target + ":" + deviceIndex + ":" + i;
                if (element.Type == SymbolElementType.Line)
                    Line(id, DiagramLayerId.Entities, target,
                        ox + element.Points[0].X * scale, oy + element.Points[0].Y * scale,
                        ox + element.Points[1].X * scale, oy + element.Points[1].Y * scale,
                        stroke, thickness);
                else if (element.Type == SymbolElementType.Circle)
                {
                    double x = ox + element.Points[0].X * scale;
                    double y = oy + element.Points[0].Y * scale;
                    double dx = (element.Points[1].X - element.Points[0].X) * scale;
                    double dy = (element.Points[1].Y - element.Points[0].Y) * scale;
                    double radius = Math.Sqrt(dx * dx + dy * dy);
                    Ellipse(id, DiagramLayerId.Entities, target,
                        new DiagramRect(x - radius, y - radius, radius * 2, radius * 2), stroke, fill, thickness);
                }
                else if (element.Type == SymbolElementType.Rectangle)
                {
                    double x = ox + Math.Min(element.Points[0].X, element.Points[1].X) * scale;
                    double y = oy + Math.Min(element.Points[0].Y, element.Points[1].Y) * scale;
                    Rect(id, DiagramLayerId.Entities, target,
                        new DiagramRect(x, y,
                            Math.Abs(element.Points[1].X - element.Points[0].X) * scale,
                            Math.Abs(element.Points[1].Y - element.Points[0].Y) * scale),
                        stroke, fill, thickness);
                }
                else
                {
                    List<DiagramPoint> points = element.Points
                        .Select(point => new DiagramPoint(ox + point.X * scale, oy + point.Y * scale)).ToList();
                    _layers[DiagramLayerId.Entities].Add(new DiagramPolylinePrimitive(
                        id, DiagramLayerId.Entities, target, points, stroke, fill, thickness,
                        element.IsClosed || element.IsFilled));
                }
            }
        }

        private void BuildOverlays(DiagramLayoutRequest request,
            IReadOnlyDictionary<string, DiagramRect> panelBounds,
            IReadOnlyDictionary<string, DiagramPoint> loopAnchors)
        {
            if (!request.Settings.ShowWarnings) return;
            int index = 0;
            foreach (DiagramOverlay overlay in request.Scene.Overlays)
            {
                DiagramRect bounds;
                DiagramRect panel;
                DiagramPoint anchor;
                string text;
                if (overlay.Kind == OverlayKind.CapacityGauge)
                {
                    if (!panelBounds.TryGetValue(overlay.TargetKey, out panel)) continue;
                    text = Math.Round((overlay.Fraction ?? 0) * 100).ToString(CultureInfo.InvariantCulture) + "%";
                    double width = Math.Max(26, EstimateTextWidth(text, 7) + 8);
                    bounds = new DiagramRect(panel.X + 4, panel.Y - 6, width, 12);
                }
                else
                {
                    if (panelBounds.TryGetValue(overlay.TargetKey, out panel))
                        anchor = new DiagramPoint(panel.Right, panel.Y);
                    else if (!loopAnchors.TryGetValue(overlay.TargetKey, out anchor)) continue;
                    bounds = new DiagramRect(anchor.X - 9, anchor.Y - 9, 18, 18);
                    text = overlay.Count.ToString(CultureInfo.InvariantCulture);
                }
                string fill = overlay.Severity == Core.Rules.Severity.Error ? "#FFDC6B6B"
                    : overlay.Severity == Core.Rules.Severity.Warning ? "#FFFFC107" : "#FF64B5F6";
                string id = "overlay:" + index++ + ":" + overlay.TargetKey;
                _layers[DiagramLayerId.Overlays].Add(new DiagramWarningBadgePrimitive(
                    id, overlay.TargetKey, bounds, text, fill, overlay.Message));
                _hits.Add(new DiagramHitRegion("hit:" + id, bounds,
                    "overlay::" + id, overlay.Message, overlay.RevitElementId));
            }
        }

        private void DrawBattery(string panel, double cx, double cy, string strong, string dim, string target)
        {
            Line(null, DiagramLayerId.Entities, target, cx - 6, cy - 5, cx - 6, cy + 5, strong, 1.2);
            Line(null, DiagramLayerId.Entities, target, cx - 2, cy - 8, cx - 2, cy + 8, strong, 1.2);
            Line(null, DiagramLayerId.Entities, target, cx + 2, cy - 5, cx + 2, cy + 5, strong, 1.2);
            Line(null, DiagramLayerId.Entities, target, cx + 6, cy - 8, cx + 6, cy + 8, strong, 1.2);
            Line(null, DiagramLayerId.Entities, target, cx - 11, cy, cx - 6, cy, dim);
            Line(null, DiagramLayerId.Entities, target, cx + 6, cy, cx + 11, cy, dim);
        }

        private void DrawPsu(string panel, double x, double y, double width, double height,
            string strong, string dim, string target)
        {
            Rect(null, DiagramLayerId.Entities, target, new DiagramRect(x, y, width, height), dim, null, .8);
            Line(null, DiagramLayerId.Entities, target, x, y + height, x + width, y, strong);
        }

        private DiagramLayoutSnapshot Snapshot(double width, double height, DiagramRect? paper,
            double minElev, double range, double drawTop, double drawHeight)
            => new DiagramLayoutSnapshot(width, height, paper, minElev, range, drawTop, drawHeight,
                _layers, _hits, _sideGroups);

        private void Line(string id, DiagramLayerId layer, string target,
            double x1, double y1, double x2, double y2, string stroke,
            double thickness = 1, IReadOnlyList<double> dash = null)
            => _layers[layer].Add(new DiagramLinePrimitive(id ?? NextId("line"), layer, target,
                new DiagramPoint(x1, y1), new DiagramPoint(x2, y2), stroke, thickness, dash));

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
            double x, double y, string foreground, double fontSize, bool bold = false,
            double rotation = 0, double maxWidth = 0, bool centered = false)
            => _layers[layer].Add(new DiagramTextPrimitive(id ?? NextId("text"), layer, target,
                value, new DiagramPoint(x, y), foreground, fontSize, bold, rotation, maxWidth, centered));

        private string NextId(string prefix) => prefix + ":" + (_sequence++).ToString(CultureInfo.InvariantCulture);

        private static double ElevationToY(double elevation, double minimum, double range,
            double drawTop, double drawHeight)
            => drawTop + (1 - (elevation - minimum) / range) * drawHeight;

        private static double EstimateTextWidth(string text, double fontSize)
            => (text ?? string.Empty).Length * fontSize * .56;

        private static string NormalizeColor(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value) || value[0] != '#') return fallback;
            if (value.Length == 7) return "#DD" + value.Substring(1);
            return value.Length == 9 ? value : fallback;
        }
    }
}
