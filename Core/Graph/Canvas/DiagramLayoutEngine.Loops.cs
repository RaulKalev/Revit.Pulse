using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulse.Core.Settings;

namespace Pulse.Core.Graph.Canvas
{
    // The loops: wires, symbols, address tags and the boxes around devices on another floor.
    public sealed partial class DiagramLayoutEngine
    {
        private const double WireThickness = 1.4;
        private const double SymbolThickness = 0.7;
        private const double DashOfControl = 60;

        private const double TagWidth = 190;
        private const double TagLetters = 145;
        private const double TagOverSymbol = 40;

        /// <summary>A box around devices on another floor: its line above the tags, and the name below the symbols.</summary>
        private const double FloorBoxEdge = 80;
        private const double FloorBoxName = 260;
        private const double FloorBoxLetters = 190;

        // ── Symbols ─────────────────────────────────────────────────────────

        /// <summary>A symbol in the size it is drawn.</summary>
        private sealed class SymbolLook
        {
            public CustomSymbolDefinition Definition;
            /// <summary>Pixels for a millimetre of the symbol.</summary>
            public double Scale;
            public double Above;
            public double Below;
            public double Left;
            public double Right;
            /// <summary>The colour of its lines, or null for a plain circle: that takes the colour of the wire.</summary>
            public string Color;
        }

        private const double CircleRadius = 100;
        private Dictionary<string, SymbolLook> _looks;
        private SymbolLook _circle;

        private void ReadSymbols()
        {
            _circle = new SymbolLook { Above = U(CircleRadius), Below = U(CircleRadius) };
            _looks = _request.Symbols
                .Where(symbol => symbol != null && !string.IsNullOrWhiteSpace(symbol.Name) && symbol.Elements != null)
                .GroupBy(symbol => symbol.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => Measure(group.First()), StringComparer.OrdinalIgnoreCase);
        }

        private SymbolLook LookOf(DeviceSlot device)
        {
            SymbolLook look;
            return !string.IsNullOrWhiteSpace(device.SymbolKey) && _looks.TryGetValue(device.SymbolKey, out look)
                ? look
                : _circle;
        }

        private SymbolLook Measure(CustomSymbolDefinition symbol)
        {
            double left = 0, right = 0, above = 0, below = 0;
            foreach (SymbolElement element in symbol.Elements.Where(element => element.Points != null))
            {
                double radius = element.Type == SymbolElementType.Circle && element.Points.Count > 1
                    ? Distance(element.Points[0], element.Points[1])
                    : 0;
                foreach (SymbolPoint point in element.Type == SymbolElementType.Circle ? element.Points.Take(1) : element.Points)
                {
                    left = Math.Max(left, symbol.SnapOriginXMm - point.X + radius);
                    right = Math.Max(right, point.X - symbol.SnapOriginXMm + radius);
                    above = Math.Max(above, symbol.SnapOriginYMm - point.Y + radius);
                    below = Math.Max(below, point.Y - symbol.SnapOriginYMm + radius);
                }
            }

            // Symbols are as large as they were drawn, and only a wider one than its place gets smaller
            double scale = U(BuiltInSymbols.DrawingUnitsPerMm);
            double width = (left + right) * scale;
            if (width > 0.94 * _pitch) scale *= 0.94 * _pitch / width;
            return new SymbolLook
            {
                Definition = symbol,
                Scale = scale,
                Above = above * scale,
                Below = below * scale,
                Left = left * scale,
                Right = right * scale,
                Color = symbol.Elements.Select(element => NormalizeColor(element.StrokeColor, null))
                    .FirstOrDefault(color => color != null)
            };
        }

        /// <summary>One symbol by itself in the middle of a small picture, as it looks in the diagram.</summary>
        public DiagramLayoutSnapshot Picture(CustomSymbolDefinition symbol, double width, double height)
        {
            foreach (List<DiagramPrimitive> layer in _layers.Values) layer.Clear();
            _hits.Clear();
            _wholeZoom = 1;
            _size = 1;
            _pitch = double.MaxValue;
            if (symbol != null && symbol.Elements != null && symbol.Elements.Count > 0)
            {
                SymbolLook look = Measure(symbol);
                double fit = Math.Min(width / Math.Max(1, look.Left + look.Right), height / Math.Max(1, look.Above + look.Below));
                look.Scale *= fit;
                DrawSymbol("symbol", null, (width + (look.Left - look.Right) * fit) / 2,
                    (height + (look.Above - look.Below) * fit) / 2, look);
            }
            return Snapshot(width, height, null, new DiagramLevelScale(new LevelAnchor[0], new double[0], false, 0, 0));
        }

        private static double Distance(SymbolPoint one, SymbolPoint other)
            => Math.Sqrt((one.X - other.X) * (one.X - other.X) + (one.Y - other.Y) * (one.Y - other.Y));

        private void DrawSymbol(string id, string target, double cx, double cy, SymbolLook look)
        {
            CustomSymbolDefinition symbol = look.Definition;
            double scale = look.Scale;
            Func<SymbolPoint, DiagramPoint> at = point => new DiagramPoint(
                cx + (point.X - symbol.SnapOriginXMm) * scale, cy + (point.Y - symbol.SnapOriginYMm) * scale);
            for (int i = 0; i < symbol.Elements.Count; i++)
            {
                SymbolElement element = symbol.Elements[i];
                if (element.Points == null || element.Points.Count < 2) continue;
                string part = id + ":" + i;
                string stroke = LineColor(element.StrokeColor);
                string fill = element.IsFilled ? FillColor(element.FillColor) : null;
                double thickness = Math.Max(0.5, element.StrokeThicknessMm * scale);
                DiagramPoint first = at(element.Points[0]), second = at(element.Points[1]);
                switch (element.Type)
                {
                    case SymbolElementType.Line:
                        Line(part, DiagramLayerId.Entities, target, first.X, first.Y, second.X, second.Y, stroke, thickness);
                        break;
                    case SymbolElementType.Circle:
                        double radius = Distance(element.Points[0], element.Points[1]) * scale;
                        Ellipse(part, DiagramLayerId.Entities, target,
                            new DiagramRect(first.X - radius, first.Y - radius, 2 * radius, 2 * radius), stroke, fill, thickness);
                        break;
                    case SymbolElementType.Rectangle:
                        Rect(part, DiagramLayerId.Entities, target,
                            new DiagramRect(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y),
                                Math.Abs(second.X - first.X), Math.Abs(second.Y - first.Y)), stroke, fill, thickness);
                        break;
                    default:
                        Path(part, DiagramLayerId.Entities, target, element.Points.Select(at).ToList(),
                            stroke, fill, thickness, element.IsClosed || element.IsFilled);
                        break;
                }
            }
        }

        /// <summary>Black lines and white lines are the drawing's ink: which of them reads depends on the theme.</summary>
        private static string LineColor(string color)
        {
            string plain = NormalizeColor(color, DiagramColors.Ink);
            return IsColor(plain, "000000") || IsColor(plain, "FFFFFF") ? DiagramColors.Ink : plain;
        }

        /// <summary>A white fill hides what is behind it: it is the paper.</summary>
        private static string FillColor(string color)
        {
            string plain = NormalizeColor(color, null);
            if (plain == null) return null;
            return IsColor(plain, "FFFFFF") ? DiagramColors.Paper : IsColor(plain, "000000") ? DiagramColors.Ink : plain;
        }

        private static bool IsColor(string value, string rgb)
            => value.Length == 9 && value.StartsWith("#FF", StringComparison.OrdinalIgnoreCase)
                && string.Equals(value.Substring(3), rgb, StringComparison.OrdinalIgnoreCase);

        // ── Loops ───────────────────────────────────────────────────────────

        private static double SlotX(LoopPlan loop, double pitch, int place) => loop.NearX + loop.Side * pitch * place;

        /// <summary>The place of a slot from the panel outwards. A wire that runs back has its last device nearest.</summary>
        private static int PlaceOf(RowPlan row, int slot) => row.IsBackwards ? row.Slots.Count - 1 - slot : slot;

        private void DrawLoop(PanelPlan panel, LoopPlan loop)
        {
            string color = LineColor(loop.Loop.WireColor ?? LoopLook.DetectionColor);
            DrawWire(loop, color);

            string target = loop.Loop.Key;
            for (int row = 0; row < loop.Rows.Count; row++)
            {
                RowPlan line = loop.Rows[row];
                DrawFloorBoxes(loop, line, row);
                for (int i = 0; i < line.Slots.Count; i++)
                {
                    Slot slot = line.Slots[i];
                    DeviceSlot device = loop.Loop.Devices[slot.Device];
                    SymbolLook look = LookOf(device);
                    double x = SlotX(loop, _pitch, PlaceOf(line, i));
                    if (slot.IsDots)
                    {
                        DrawDots(target, slot.Device, x, line.Y, look.Color ?? color);
                        continue;
                    }
                    if (look.Definition != null) DrawSymbol("symbol:" + target + ":" + slot.Device, target, x, line.Y, look);
                    else Ellipse("device:" + target + ":" + slot.Device, DiagramLayerId.Entities, target,
                        new DiagramRect(x - look.Above, line.Y - look.Above, 2 * look.Above, 2 * look.Above),
                        color, DiagramColors.Paper, SymbolThickness);
                    if (_request.Settings.ShowAddressLabels) DrawTag(loop.Loop, slot.Device, x, line.Y, look, look.Color ?? color);
                }
            }
            AddLoopHits(loop);
        }

        /// <summary>The whole wire from the panel and back to it, with a gap where dots stand for devices.</summary>
        private void DrawWire(LoopPlan loop, string color)
        {
            var runs = new List<List<DiagramPoint>> { new List<DiagramPoint>(loop.StartWire) };
            Action<double, double> go = (x, y) => runs[runs.Count - 1].Add(new DiagramPoint(x, y));
            double link = loop.NearX - loop.Side * _pitch * 0.85;
            for (int row = 0; row < loop.Rows.Count; row++)
            {
                RowPlan line = loop.Rows[row];
                bool isLast = row == loop.Rows.Count - 1;
                if (row > 0) go(line.IsBackwards ? loop.FarX : link, line.Y);
                for (int i = 1; i + 1 < line.Slots.Count; i++)
                {
                    if (!line.Slots[i].IsDots) continue;
                    go(SlotX(loop, _pitch, PlaceOf(line, i - 1)), line.Y);
                    runs.Add(new List<DiagramPoint>());
                    go(SlotX(loop, _pitch, PlaceOf(line, i + 1)), line.Y);
                }
                if (!isLast) go(line.IsBackwards ? link : loop.FarX, line.Y);
            }
            runs[runs.Count - 1].AddRange(Enumerable.Reverse(loop.EndWire));

            double thickness = Math.Max(0.9, WireThickness * _size);
            double[] dash = loop.Loop.IsDashed ? new[] { U(DashOfControl) / thickness, U(DashOfControl) / thickness } : null;
            for (int i = 0; i < runs.Count; i++)
                Path("loop:wire:" + loop.Loop.Key + ":" + i, DiagramLayerId.Wires, loop.Loop.Key,
                    runs[i], color, null, thickness, false, dash);
        }

        private void DrawDots(string target, int device, double x, double y, string color)
        {
            double radius = Math.Max(0.7, U(16));
            for (int dot = -2; dot <= 2; dot++)
                Ellipse("device:dots:" + target + ":" + device + ":" + dot, DiagramLayerId.Entities, target,
                    new DiagramRect(x + dot * _pitch * 0.298 - radius, y - radius, 2 * radius, 2 * radius), null, color, 0);
        }

        // ── Address tags ────────────────────────────────────────────────────

        private double TagBottom(SymbolLook look)
            => Math.Max(_request.Settings.LabelOffsetPx * _size, look.Above + U(TagOverSymbol));

        private double TagLength(string text)
            => Math.Max(U(Pitch), EstimateTextWidth(text, U(TagLetters)) * 0.9 + U(110));

        private void DrawTag(LoopCluster loop, int device, double x, double y, SymbolLook look, string color)
        {
            string text = TagText(loop, loop.Devices[device]);
            double length = TagLength(text), width = U(TagWidth), bottom = y - TagBottom(look);
            Rect("device:tag:" + loop.Key + ":" + device, DiagramLayerId.Entities, loop.Key,
                new DiagramRect(x - width / 2, bottom - length, width, length), color, null, SymbolThickness, width / 2);
            Text("device:address:" + loop.Key + ":" + device, DiagramLayerId.Entities, loop.Key,
                text, x, bottom - length / 2, color, U(TagLetters), rotation: -90, fitWidth: length - U(90),
                align: DiagramTextAlign.Centre, middle: true, narrow: true);
        }

        /// <summary>The loop and the address as they are written on the drawings: 04.023.</summary>
        private static string TagText(LoopCluster loop, DeviceSlot device)
        {
            string address = device.Address.Trim();
            if (address.Length == 0) address = "?";
            if (address.IndexOf('.') >= 0 || address.IndexOf('/') >= 0) return address;

            // "Loop 4" and "Line 1.1" are 04 and 1.1
            string name = loop.LoopName ?? string.Empty;
            int digit = name.IndexOfAny("0123456789".ToCharArray());
            string prefix = digit < 0 ? name : name.Substring(digit).Trim();
            int number;
            if (int.TryParse(prefix, NumberStyles.None, CultureInfo.InvariantCulture, out number))
                prefix = number.ToString("D2", CultureInfo.InvariantCulture);
            if (int.TryParse(address, NumberStyles.None, CultureInfo.InvariantCulture, out number))
                address = number.ToString("D3", CultureInfo.InvariantCulture);
            return prefix + "." + address;
        }

        // ── Devices on another floor ────────────────────────────────────────

        private void DrawFloorBoxes(LoopPlan loop, RowPlan row, int index)
        {
            string target = loop.Loop.Key;
            double namedTo = double.NegativeInfinity;
            string named = null;
            var runs = new List<int[]>();
            for (int start = 0; start < row.Slots.Count;)
            {
                int end = start + 1;
                while (end < row.Slots.Count && row.Slots[end].Floor == row.Slots[start].Floor) end++;
                if (row.Slots[start].Floor != row.Floor) runs.Add(new[] { start, end - 1 });
                start = end;
            }

            foreach (int[] run in runs.OrderBy(run => Math.Min(SlotX(loop, _pitch, PlaceOf(row, run[0])),
                SlotX(loop, _pitch, PlaceOf(row, run[1])))))
            {
                double one = SlotX(loop, _pitch, PlaceOf(row, run[0])), other = SlotX(loop, _pitch, PlaceOf(row, run[1]));
                double left = Math.Min(one, other) - _pitch * 0.5, right = Math.Max(one, other) + _pitch * 0.5;
                string name = _levels[row.Slots[run[0]].Floor].Name;
                double letters = U(FloorBoxLetters), symbols = row.Y + row.Below - U(FloorBoxName);
                double top = row.Y - row.Above + U(FloorBoxEdge) * 0.3;
                bool isInside = EstimateTextWidth(name, letters * 0.62) <= right - left - U(100);
                double bottom = isInside ? row.Y + row.Below - U(20) : symbols + U(30);

                const double thickness = SymbolThickness;
                Rect("floor:box:" + target + ":" + index + ":" + run[0], DiagramLayerId.Entities, target,
                    new DiagramRect(left, top, right - left, bottom - top), DiagramColors.Ink, null, thickness, 0,
                    new[] { U(640) / thickness, U(235) / thickness });

                double middle = bottom + (isInside ? -1 : 1) * U(isInside ? 115 : 110);
                if (isInside)
                {
                    Text("floor:name:" + target + ":" + index + ":" + run[0], DiagramLayerId.Entities, target, name,
                        left + U(60), middle, DiagramColors.Ink, letters, fitWidth: right - left - U(100), middle: true);
                    continue;
                }

                // Next to a narrow box the name stands below it. Two boxes side by side share one name
                double width = Math.Max(right - left, Math.Min(EstimateTextWidth(name, letters * 0.8), 3 * _pitch));
                double centre = (left + right) / 2;
                if (centre - width / 2 < namedTo)
                {
                    if (string.Equals(named, name, StringComparison.Ordinal)) continue;
                    width = right - left;
                }
                Text("floor:name:" + target + ":" + index + ":" + run[0], DiagramLayerId.Entities, target, name,
                    centre, middle, DiagramColors.Ink, letters * 0.8, fitWidth: width, align: DiagramTextAlign.Centre, middle: true);
                namedTo = centre + width / 2;
                named = name;
            }
        }

        // ── Clicks ──────────────────────────────────────────────────────────

        private void AddLoopHits(LoopPlan loop)
        {
            string id = "hit:loop:" + loop.Loop.Key, action = "loop::" + loop.Loop.Key;
            double left = Math.Min(loop.NearX, loop.FarX) - _pitch * 0.5, right = Math.Max(loop.NearX, loop.FarX) + _pitch * 0.5;

            // Rows on one floor are one place to click; the wires between them and the panel are places of their own
            foreach (IGrouping<int, RowPlan> floor in loop.Rows.GroupBy(row => row.Floor))
            {
                double top = floor.Min(row => row.Y - row.Above), bottom = floor.Max(row => row.Y + row.Below);
                _hits.Add(new DiagramHitRegion(id + ":" + floor.Key,
                    new DiagramRect(left, top, right - left, bottom - top), action));
            }
            double reach = Math.Min(U(WireStep) / 2, 4);
            foreach (DiagramPoint[] wire in new[] { loop.StartWire, loop.EndWire })
                for (int i = 0; i + 1 < wire.Length; i++)
                    _hits.Add(new DiagramHitRegion(id + ":wire", new DiagramRect(
                        Math.Min(wire[i].X, wire[i + 1].X) - reach, Math.Min(wire[i].Y, wire[i + 1].Y) - reach,
                        Math.Abs(wire[i + 1].X - wire[i].X) + 2 * reach, Math.Abs(wire[i + 1].Y - wire[i].Y) + 2 * reach), action));
        }
    }
}
