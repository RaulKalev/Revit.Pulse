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

    /// <summary>Colours of the layout that are not colours of their own but the theme's or the paper's.</summary>
    public static class DiagramColors
    {
        /// <summary>The drawing's own lines and texts: the theme's text colour on screen, black on paper.</summary>
        public const string Ink = "#FFFFFFFF";
        public const string FaintInk = "#66FFFFFF";
        /// <summary>What lies behind the drawing. Symbols are filled with it where a wire must not show through.</summary>
        public const string Paper = "paper";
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
        public IReadOnlyList<double> Dash { get; }

        public DiagramPolylinePrimitive(string id, DiagramLayerId layer, string targetKey,
            IReadOnlyList<DiagramPoint> points, string stroke, string fill,
            double thickness, bool closed, IReadOnlyList<double> dash = null)
            : base(id, layer, targetKey)
        {
            Dash = dash ?? Array.Empty<double>();
            Points = points ?? Array.Empty<DiagramPoint>();
            Stroke = stroke;
            Fill = fill;
            Thickness = thickness;
            Closed = closed;
        }
    }

    /// <summary>Where the text stands from its position, along the line it is written on.</summary>
    public enum DiagramTextAlign
    {
        Start,
        Centre,
        End
    }

    public sealed class DiagramTextPrimitive : DiagramPrimitive
    {
        public string Text { get; }
        public DiagramPoint Position { get; }
        public string Foreground { get; }
        public double FontSize { get; }
        public bool Bold { get; }
        /// <summary>Degrees, clockwise around <see cref="Position"/>. -90 reads upwards.</summary>
        public double Rotation { get; }
        /// <summary>A longer text is written smaller to fit. 0 for no limit.</summary>
        public double FitWidth { get; }
        public DiagramTextAlign Align { get; }
        /// <summary>The position is the middle of the letters' height instead of their top.</summary>
        public bool Middle { get; }
        /// <summary>Narrow letters, as in the address tags of the drawings.</summary>
        public bool Narrow { get; }

        public DiagramTextPrimitive(string id, DiagramLayerId layer, string targetKey,
            string text, DiagramPoint position, string foreground, double fontSize,
            bool bold = false, double rotation = 0, double fitWidth = 0,
            DiagramTextAlign align = DiagramTextAlign.Start, bool middle = false, bool narrow = false)
            : base(id, layer, targetKey)
        {
            Text = text ?? string.Empty;
            Position = position;
            Foreground = foreground;
            FontSize = fontSize;
            Bold = bold;
            Rotation = rotation;
            FitWidth = fitWidth;
            Align = align;
            Middle = middle;
            Narrow = narrow;
        }
    }

    public sealed class DiagramWarningBadgePrimitive : DiagramPrimitive
    {
        public DiagramRect Bounds { get; }
        public string Text { get; }
        public string Fill { get; }
        public string ToolTip { get; }
        public double FontSize { get; }

        public DiagramWarningBadgePrimitive(string id, string targetKey, DiagramRect bounds,
            string text, string fill, string toolTip, double fontSize = 8)
            : base(id, DiagramLayerId.Overlays, targetKey)
        {
            FontSize = fontSize;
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
        /// <summary>The room the whole drawing is seen in, at a zoom of 1.</summary>
        public double ViewportWidth { get; }
        public double ViewportHeight { get; }

        public DiagramLayoutRequest(DiagramScene scene, DiagramCanvasSettings settings,
            IReadOnlyList<PaperSizeConfig> paperSizes,
            IReadOnlyList<CustomSymbolDefinition> symbols,
            double viewportWidth, double viewportHeight)
        {
            Scene = scene ?? DiagramScene.Empty;
            Settings = settings ?? new DiagramCanvasSettings();
            PaperSizes = paperSizes ?? Array.Empty<PaperSizeConfig>();
            Symbols = symbols ?? Array.Empty<CustomSymbolDefinition>();
            ViewportWidth = Math.Max(0, viewportWidth);
            ViewportHeight = Math.Max(0, viewportHeight);
        }
    }

    public sealed class DiagramLayoutSnapshot
    {
        private readonly IReadOnlyDictionary<DiagramLayerId, IReadOnlyList<DiagramPrimitive>> _layers;
        private readonly DiagramLevelScale _levels;

        public double Width { get; }
        public double Height { get; }
        /// <summary>The zoom at which the whole drawing fits the view.</summary>
        public double WholeZoom { get; }
        public DiagramRect? PaperBounds { get; }
        public double MinimumElevation => _levels.MinimumElevation;
        public double ElevationRange => _levels.ElevationRange;
        public IReadOnlyList<DiagramHitRegion> HitRegions { get; }
        public IReadOnlyDictionary<string, IReadOnlyList<string>> LoopSideGroups { get; }
        /// <summary>How many rows of devices each loop is drawn with.</summary>
        public IReadOnlyDictionary<string, int> LoopRows { get; }
        public int PrimitiveCount => _layers.Values.Sum(items => items.Count);

        public DiagramLayoutSnapshot(double width, double height, double wholeZoom, DiagramRect? paperBounds,
            DiagramLevelScale levels,
            IDictionary<DiagramLayerId, List<DiagramPrimitive>> layers,
            IList<DiagramHitRegion> hitRegions,
            IDictionary<string, IReadOnlyList<string>> loopSideGroups,
            IDictionary<string, int> loopRows)
        {
            Width = width;
            Height = height;
            WholeZoom = wholeZoom;
            PaperBounds = paperBounds;
            _levels = levels;
            _layers = new ReadOnlyDictionary<DiagramLayerId, IReadOnlyList<DiagramPrimitive>>(
                layers.ToDictionary(pair => pair.Key,
                    pair => (IReadOnlyList<DiagramPrimitive>)new ReadOnlyCollection<DiagramPrimitive>(
                        new List<DiagramPrimitive>(pair.Value))));
            HitRegions = new ReadOnlyCollection<DiagramHitRegion>(new List<DiagramHitRegion>(hitRegions));
            LoopSideGroups = new ReadOnlyDictionary<string, IReadOnlyList<string>>(
                new Dictionary<string, IReadOnlyList<string>>(loopSideGroups, StringComparer.OrdinalIgnoreCase));
            LoopRows = new ReadOnlyDictionary<string, int>(
                new Dictionary<string, int>(loopRows, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>The height of a level's line, or null when the level is not drawn.</summary>
        public double? LevelY(string levelName) => _levels.YOf(levelName);

        /// <summary>
        /// The elevation that puts a level's line at a height of the drawing, and the height it really gets: a level keeps
        /// between its neighbours, and a floor is never lower than what is drawn on it.
        /// </summary>
        public DiagramLevelMove MoveLevel(string levelName, double y) => _levels.Move(levelName, y);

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
}
