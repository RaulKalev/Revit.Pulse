using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse.Core.Graph.Canvas
{
    /// <summary>Where a level goes when its line is moved.</summary>
    public struct DiagramLevelMove
    {
        public double Elevation { get; }
        public double Y { get; }

        public DiagramLevelMove(double elevation, double y)
        {
            Elevation = elevation;
            Y = y;
        }
    }

    /// <summary>
    /// Gives the floors of the drawing their heights. A floor is as high as what is drawn on it needs; what is left of the
    /// height goes to the floors by their real heights, so a high floor looks high.
    /// </summary>
    public sealed class DiagramLevelScale
    {
        private readonly List<LevelAnchor> _levels;
        private readonly double[] _needs;
        private readonly bool _topIsUsed;
        private readonly double _top;
        private readonly double _height;
        private readonly double[] _lines;

        public double MinimumElevation { get; }
        public double ElevationRange { get; }

        /// <param name="levels">The levels from the lowest to the highest.</param>
        /// <param name="needs">What the floor above each level needs, in the same order.</param>
        /// <param name="topIsUsed">Whether something is drawn above the highest level.</param>
        public DiagramLevelScale(IReadOnlyList<LevelAnchor> levels, IReadOnlyList<double> needs, bool topIsUsed,
            double top, double height)
        {
            _levels = levels.ToList();
            _needs = needs.ToArray();
            _topIsUsed = topIsUsed;
            _top = top;
            _height = Math.Max(height, _needs.Sum());
            MinimumElevation = _levels.Count == 0 ? 0 : _levels[0].ElevationFeet;
            ElevationRange = _levels.Count == 0
                ? 1
                : Math.Max(1.0, _levels[_levels.Count - 1].ElevationFeet - MinimumElevation);
            _lines = Lines(_levels.Select(level => level.ElevationFeet).ToArray());
        }

        /// <summary>The height of the line of a level, by its place from the lowest.</summary>
        public double Line(int level) => _lines[level];

        /// <summary>Where the floor above a level ends: the next line, or the top of the drawing.</summary>
        public double Ceiling(int level) => level + 1 < _lines.Length ? _lines[level + 1] : _top;

        public double? YOf(string name)
        {
            int index = IndexOf(name);
            return index < 0 ? (double?)null : _lines[index];
        }

        public DiagramLevelMove Move(string name, double y)
        {
            int index = IndexOf(name);
            if (index < 0) return new DiagramLevelMove(0, y);

            double[] elevations = _levels.Select(level => level.ElevationFeet).ToArray();
            const double apart = 0.1, beyond = 100;
            double low = index > 0 ? elevations[index - 1] + apart : elevations[index] - beyond;
            double high = index + 1 < elevations.Length ? elevations[index + 1] - apart : elevations[index] + beyond;
            if (high < low) return new DiagramLevelMove(elevations[index], _lines[index]);

            // The lowest line stays at the bottom and the highest at the top. Moving one of them makes its floor higher or
            // lower beside the others
            if (index == 0 || (index == _levels.Count - 1 && !_topIsUsed))
            {
                double moved = elevations[index] + (_lines[index] - y) * ElevationRange / Math.Max(1, _height);
                return new DiagramLevelMove(Math.Max(low, Math.Min(high, moved)), y);
            }

            // A higher elevation is a higher line, so the place is found by halving
            for (int step = 0; step < 40; step++)
            {
                elevations[index] = (low + high) / 2;
                if (Lines(elevations)[index] > y) low = elevations[index];
                else high = elevations[index];
            }
            elevations[index] = (low + high) / 2;
            return new DiagramLevelMove(elevations[index], Lines(elevations)[index]);
        }

        private int IndexOf(string name)
            => _levels.FindIndex(level => string.Equals(level.Name, name, StringComparison.OrdinalIgnoreCase));

        private double[] Lines(double[] elevations)
        {
            int count = elevations.Length;
            var lines = new double[count];
            if (count == 0) return lines;

            var gaps = new double[count];
            for (int i = 0; i + 1 < count; i++) gaps[i] = Math.Max(0, elevations[i + 1] - elevations[i]);
            if (_topIsUsed || count == 1)
                gaps[count - 1] = count > 1 && gaps.Take(count - 1).Sum() > 0 ? gaps.Take(count - 1).Average() : 10;

            // The scale that uses the whole height, when no floor may be lower than its need
            double low = 0, high = _height / Math.Max(0.01, gaps.Where(gap => gap > 0).DefaultIfEmpty(1).Min());
            for (int step = 0; step < 60; step++)
            {
                double middle = (low + high) / 2;
                if (gaps.Select((gap, i) => Math.Max(_needs[i], gap * middle)).Sum() > _height) high = middle;
                else low = middle;
            }

            double y = _top + _height;
            for (int i = 0; i < count; i++)
            {
                lines[i] = y;
                y -= Math.Max(_needs[i], gaps[i] * low);
            }
            return lines;
        }
    }
}
