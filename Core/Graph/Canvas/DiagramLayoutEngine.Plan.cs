using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Pulse.Core.Graph.Canvas
{
    // What is drawn where: panels in columns, loops on the sides of their panel, rows on their floors.
    public sealed partial class DiagramLayoutEngine
    {
        /// <summary>Between two wires that run side by side.</summary>
        private const double WireStep = 150;
        /// <summary>From the panel's box to the first upright wire. The earth symbol stands in between.</summary>
        private const double FirstWire = 330;
        /// <summary>The height of a row when there is room: the rows of the drawings stand this far apart.</summary>
        private const double RoomyRow = 2300;
        private const double GapBetweenRows = 130;
        private const double GapBetweenColumns = 600;
        private const int MostLoops = 16;

        private sealed class Plan
        {
            public readonly List<ColumnPlan> Columns = new List<ColumnPlan>();
            public IEnumerable<PanelPlan> Panels => Columns.SelectMany(column => column.Panels);
            /// <summary>What each floor needs, from the lowest level.</summary>
            public double[] Needs;
            public bool TopIsUsed;
            public double Width;
            public double Height => Needs.Sum();
        }

        /// <summary>Panels that stand above each other.</summary>
        private sealed class ColumnPlan
        {
            public readonly List<PanelPlan> Panels = new List<PanelPlan>();
            /// <summary>What is needed on each side of the middle of the boxes.</summary>
            public double Left;
            public double Right;
        }

        private sealed class PanelPlan
        {
            public PanelCluster Panel;
            public Settings.PanelDiagramSettings Config;
            public int Floor;
            public readonly List<LoopPlan> Loops = new List<LoopPlan>();
            /// <summary>Names of the loops without devices and of the free places for loops.</summary>
            public readonly List<string> FreeLoops = new List<string>();
            public double BoxWidth;
            public double BoxHeight;
            public double RoomAbove;
            public double RoomBelow;
            public bool OutputsOnTop;
            public DiagramRect Box;

            public IEnumerable<LoopPlan> On(int side) => Loops.Where(loop => loop.Side == side);
            public bool HasLoopsOn(int side) => Loops.Any(loop => loop.Side == side);
        }

        private sealed class LoopPlan
        {
            public LoopCluster Loop;
            /// <summary>-1 on the left of the panel, 1 on the right.</summary>
            public int Side;
            public int Floor;
            /// <summary>One half on this floor and the other on the next one.</summary>
            public bool IsSplit;
            /// <summary>In the order of the wire, from the panel and back to it: an even number.</summary>
            public readonly List<RowPlan> Rows = new List<RowPlan>();
            /// <summary>Loops split at the same level line go around each other: how many this one goes around.</summary>
            public int Around;
            public int LongestRow => Rows.Max(row => row.Slots.Count);

            public double NearX;
            public double FarX;
            public DiagramPoint[] StartWire;
            public DiagramPoint[] EndWire;
            /// <summary>The upper corner away from the panel: a badge hides no device there.</summary>
            public DiagramPoint Badge;
        }

        private sealed class RowPlan
        {
            public LoopPlan Loop;
            public int Floor;
            /// <summary>In the order of the wire.</summary>
            public List<Slot> Slots = new List<Slot>();
            /// <summary>Only a wire without devices, to the other end of the loop.</summary>
            public bool IsReturn;
            /// <summary>The wire runs back towards the panel along this row.</summary>
            public bool IsBackwards;
            public double Above;
            public double Below;
            public double Y;
        }

        /// <summary>A place on a row: a device, or the dots that stand for the ones between two devices.</summary>
        private sealed class Slot
        {
            public int Device;
            public bool IsDots;
            /// <summary>The floor the device is on; that of the loop when it is not known.</summary>
            public int Floor;
        }

        private Plan MakePlan(int longestRow)
        {
            var plan = new Plan();
            foreach (PanelCluster panel in _request.Scene.Panels)
            {
                PanelPlan next = PlanPanel(panel, longestRow);
                ColumnPlan free = plan.Columns.FirstOrDefault(column => column.Panels.All(other => !Meet(next, other)));
                if (free == null) plan.Columns.Add(free = new ColumnPlan());
                free.Panels.Add(next);
            }

            foreach (ColumnPlan column in plan.Columns)
            {
                column.Left = column.Panels.Max(panel => Reach(panel, -1));
                column.Right = column.Panels.Max(panel => Reach(panel, 1));
            }
            if (plan.Columns.Count > 0)
            {
                // A wire that goes through a level line keeps clear of the names at its ends
                double names = _levels.Max(level => NameWidth(level.Name)) + _pitch * 0.3;
                ColumnPlan first = plan.Columns[0], last = plan.Columns[plan.Columns.Count - 1];
                first.Left = Math.Max(first.Left, first.Panels.Max(panel => Reach(panel, -1, true)) + names);
                last.Right = Math.Max(last.Right, last.Panels.Max(panel => Reach(panel, 1, true)) + names);
            }
            plan.Width = plan.Columns.Sum(column => column.Left + column.Right)
                + Math.Max(0, plan.Columns.Count - 1) * U(GapBetweenColumns);

            plan.Needs = new double[_levels.Count];
            for (int floor = 0; floor < _levels.Count; floor++)
            {
                double content = plan.Panels.Select(panel => FloorNeeds(panel, floor)).DefaultIfEmpty(0).Max();
                plan.Needs[floor] = content > 0 || floor + 1 < _levels.Count
                    ? content + 2 * _roomForName
                    : _roomForName;
                if (floor + 1 == _levels.Count) plan.TopIsUsed = content > 0;
            }
            return plan;
        }

        // ── Floors ──────────────────────────────────────────────────────────

        private int NearestLevel(double elevation)
        {
            int nearest = 0;
            for (int i = 1; i < _levels.Count; i++)
                if (Math.Abs(_levels[i].ElevationFeet - elevation) < Math.Abs(_levels[nearest].ElevationFeet - elevation))
                    nearest = i;
            return nearest;
        }

        /// <summary>The floor most devices of a loop are on, or null when no device says.</summary>
        private int? FloorOf(LoopCluster loop)
            => loop.Rows.Count == 0
                ? (int?)null
                : NearestLevel(loop.Rows.OrderByDescending(row => row.DeviceCount).First().ElevationFeet);

        private int FloorOf(PanelCluster panel)
        {
            if (panel.ElevationFeet.HasValue)
                return Math.Max(0, _levels.FindLastIndex(level => level.ElevationFeet <= panel.ElevationFeet.Value + 0.001));

            // A panel whose place is not known stands where the devices of its first loop are
            return panel.Loops.Select(FloorOf).FirstOrDefault(floor => floor.HasValue) ?? 0;
        }

        /// <summary>Whether two panels would be drawn on the same floors, themselves or their loops.</summary>
        private static bool Meet(PanelPlan one, PanelPlan other)
        {
            int[] a = Floors(one), b = Floors(other);
            return a.Min() <= b.Max() && b.Min() <= a.Max();
        }

        private static int[] Floors(PanelPlan panel)
            => panel.Loops.SelectMany(loop => loop.Rows).Select(row => row.Floor).Concat(new[] { panel.Floor }).ToArray();

        // ── Panels ──────────────────────────────────────────────────────────

        private PanelPlan PlanPanel(PanelCluster panel, int longestRow)
        {
            var plan = new PanelPlan { Panel = panel, Floor = FloorOf(panel) };
            Settings.PanelDiagramSettings config;
            if (!_request.Settings.PanelSettings.TryGetValue(panel.Name, out config)) config = new Settings.PanelDiagramSettings();
            plan.Config = config;

            foreach (LoopCluster loop in panel.Loops.Take(MostLoops))
            {
                if (loop.Devices.Count > 0) plan.Loops.Add(PlanLoop(loop, plan.Floor, longestRow));
                else plan.FreeLoops.Add(LoopTitle(loop.LoopName));
            }
            var names = new HashSet<string>(panel.Loops.Select(loop => LoopTitle(loop.LoopName)), StringComparer.OrdinalIgnoreCase);
            int places = Math.Min(MostLoops, panel.ConfigLoopCount);
            for (int number = 1; number <= places && plan.Loops.Count + plan.FreeLoops.Count < places; number++)
                if (names.Add(LoopTitle(number.ToString()))) plan.FreeLoops.Add(LoopTitle(number.ToString()));

            foreach (int side in new[] { -1, 1 })
            {
                foreach (IGrouping<int, LoopPlan> group in plan.On(side).Where(loop => !loop.IsSplit).GroupBy(loop => loop.Floor))
                    RememberOrder(group);
                foreach (IGrouping<int, LoopPlan> group in plan.On(side).Where(loop => loop.IsSplit)
                    .GroupBy(loop => loop.Rows.Min(row => row.Floor)))
                {
                    RememberOrder(group);
                    int around = 0;
                    foreach (LoopPlan loop in group.OrderBy(loop => loop.Loop.Rank)) loop.Around = around++;
                }
            }
            SizeBox(plan);
            return plan;
        }

        /// <summary>Loops that stand on each other can change places. The first is the lowest.</summary>
        private void RememberOrder(IEnumerable<LoopPlan> group)
        {
            IReadOnlyList<string> keys = new ReadOnlyCollection<string>(
                group.OrderBy(loop => loop.Loop.Rank).Select(loop => loop.Loop.Key).ToList());
            foreach (string key in keys) _sideGroups[key] = keys;
        }

        /// <summary>How far the drawing goes to one side of the middle of the box: all of it, or what crosses a floor.</summary>
        private double Reach(PanelPlan panel, int side, bool onlySplit = false)
        {
            double reach = onlySplit ? 0 : panel.BoxWidth / 2 + PanelReach(panel, side);
            foreach (LoopPlan loop in panel.On(side).Where(loop => loop.IsSplit || !onlySplit))
                reach = Math.Max(reach, panel.BoxWidth / 2 + RowsStart(panel.On(side).Count() * 2)
                    + _pitch * loop.LongestRow + U(WireStep) * loop.Around + _pitch * 0.2);
            return reach;
        }

        /// <summary>From the box to the first device: the upright wires stand in between.</summary>
        private double RowsStart(int wires) => U(FirstWire + WireStep * Math.Max(0, wires - 1)) + _pitch * 1.1;

        private double FloorNeeds(PanelPlan panel, int floor)
        {
            double needs = panel.Floor == floor ? panel.RoomAbove + panel.BoxHeight + panel.RoomBelow : 0;
            foreach (int side in new[] { -1, 1 })
            {
                List<RowPlan> stack = Stack(panel, side, floor);
                if (stack.Count == 0) continue;
                needs = Math.Max(needs, stack.Sum(row => row.Above + row.Below) + (stack.Count + 1) * U(GapBetweenRows));
            }
            return needs;
        }

        // ── Loops ───────────────────────────────────────────────────────────

        private LoopPlan PlanLoop(LoopCluster loop, int panelFloor, int longestRow)
        {
            var plan = new LoopPlan { Loop = loop, Side = loop.IsFlipped ? 1 : -1, Floor = FloorOf(loop) ?? panelFloor };
            List<int> floors = loop.Devices
                .Select(device => device.ElevationFeet.HasValue ? NearestLevel(device.ElevationFeet.Value) : plan.Floor)
                .ToList();
            int chosen = loop.HasOwnWireCount ? Math.Max(2, loop.WireCount) : 0;
            Func<int, int> rowsFor = count => Math.Max(1, (count + longestRow - 1) / longestRow);

            int split = SplitBetweenFloors(floors);
            if (split == 0)
            {
                List<Slot> slots = Slots(loop, floors, 0, floors.Count);
                AddRows(plan, slots, chosen > 0 ? chosen : Math.Max(2, rowsFor(slots.Count)), plan.Floor, false);
            }
            else
            {
                // Out along the one floor, over to the other at the far end and back along that one
                plan.IsSplit = true;
                List<Slot> first = Slots(loop, floors, 0, split), second = Slots(loop, floors, split, floors.Count);
                int firstRows = chosen == 0
                    ? rowsFor(first.Count)
                    : Math.Max(1, Math.Min(chosen - 1,
                        (int)Math.Round((double)chosen * first.Count / (first.Count + second.Count))));
                int secondRows = chosen == 0 ? rowsFor(second.Count) : chosen - firstRows;
                AddRows(plan, first, firstRows, MostOf(floors.Take(split)), true);
                AddRows(plan, second, secondRows, MostOf(floors.Skip(split)), true);
            }
            _loopRows[loop.Key] = plan.Rows.Count(row => row.Slots.Count > 0 || !row.IsReturn);
            return plan;
        }

        /// <summary>
        /// Shares the devices of a loop, or of its half on one floor, between rows. A whole loop ends at the panel again and
        /// a half at the far end, so some numbers of rows need a wire that only leads there.
        /// </summary>
        private void AddRows(LoopPlan loop, List<Slot> slots, int rows, int floor, bool isHalf)
        {
            bool needsReturn = isHalf == (rows % 2 == 0);
            int from = 0;
            for (int row = 0; row < rows; row++)
            {
                int left = slots.Count - from;
                int count = row == rows - 1 ? left : (left + rows - row - 1) / (rows - row);

                // The dots stay between their two devices
                while (count > 0 && count < left && (slots[from + count].IsDots || slots[from + count - 1].IsDots)) count++;

                if (needsReturn && !isHalf && row == rows - 1) AddRow(loop, new List<Slot>(), floor, true);
                AddRow(loop, slots.GetRange(from, count), floor);
                from += count;
            }
            if (needsReturn && isHalf) AddRow(loop, new List<Slot>(), floor, true);
        }

        private void AddRow(LoopPlan loop, List<Slot> slots, int floor, bool isReturn = false)
        {
            var row = new RowPlan
            {
                Loop = loop, Floor = floor, Slots = slots, IsReturn = isReturn, IsBackwards = loop.Rows.Count % 2 == 1
            };
            loop.Rows.Add(row);
            row.Above = row.Below = U(60);
            foreach (Slot slot in slots)
            {
                if (slot.IsDots) continue;
                DeviceSlot device = loop.Loop.Devices[slot.Device];
                SymbolLook look = LookOf(device);
                row.Above = Math.Max(row.Above, _request.Settings.ShowAddressLabels
                    ? TagBottom(look) + TagLength(TagText(loop.Loop, device))
                    : look.Above);
                row.Below = Math.Max(row.Below, look.Below);
            }
            if (slots.Any(slot => slot.Floor != floor))
            {
                row.Above += U(FloorBoxEdge);
                row.Below += U(FloorBoxName);
            }
            double least = Math.Max(0, _request.Settings.WireSpacingPx) - U(GapBetweenRows);
            if (slots.Count > 0 && row.Above + row.Below < least) row.Above = least - row.Below;
        }

        /// <summary>
        /// The place where a loop goes on to the next floor, or 0. The first devices are on one floor and the rest on the
        /// one above or below it, but for a few.
        /// </summary>
        private static int SplitBetweenFloors(IReadOnlyList<int> floors)
        {
            const int least = 5;
            const double agree = 0.85;
            var most = floors.GroupBy(floor => floor).OrderByDescending(group => group.Count()).ThenBy(group => group.Key)
                .Take(2).ToList();
            if (most.Count < 2 || Math.Abs(most[0].Key - most[1].Key) != 1) return 0;

            int best = 0, bestCount = 0;
            foreach (int first in new[] { most[0].Key, most[1].Key })
            {
                int second = first == most[0].Key ? most[1].Key : most[0].Key;
                int before = 0, after = floors.Count(floor => floor == second);
                for (int split = 1; split < floors.Count; split++)
                {
                    if (floors[split - 1] == first) before++;
                    if (floors[split - 1] == second) after--;
                    int left = floors.Count - split;
                    if (split < least || left < least || before < agree * split || after < agree * left
                        || before + after <= bestCount) continue;
                    best = split;
                    bestCount = before + after;
                }
            }
            return best;
        }

        private static int MostOf(IEnumerable<int> floors)
            => floors.GroupBy(floor => floor).OrderByDescending(group => group.Count()).First().Key;

        /// <summary>The devices as they are drawn: four or more of a kind in a row as the first, dots and the last.</summary>
        private List<Slot> Slots(LoopCluster loop, IReadOnlyList<int> floors, int from, int to)
        {
            var slots = new List<Slot>();
            int start = from;
            while (start < to)
            {
                DeviceSlot first = loop.Devices[start];
                int end = start + 1;
                while (end < to && floors[end] == floors[start]
                    && string.Equals(loop.Devices[end].DeviceType, first.DeviceType, StringComparison.Ordinal)) end++;
                if (_request.Settings.ShowRepetitions && first.CanShorten && end - start >= 4)
                {
                    slots.Add(new Slot { Device = start, Floor = floors[start] });
                    slots.Add(new Slot { Device = start, Floor = floors[start], IsDots = true });
                    slots.Add(new Slot { Device = end - 1, Floor = floors[start] });
                }
                else
                {
                    for (int i = start; i < end; i++) slots.Add(new Slot { Device = i, Floor = floors[i] });
                }
                start = end;
            }
            return slots;
        }

        // ── Places ──────────────────────────────────────────────────────────

        /// <summary>
        /// The rows on one floor beside a panel, from the top. A loop that goes on to another floor stands next to the line
        /// it goes through.
        /// </summary>
        private static List<RowPlan> Stack(PanelPlan panel, int side, int floor)
        {
            var stack = new List<RowPlan>();
            List<LoopPlan> loops = panel.On(side).Where(loop => loop.Rows.Any(row => row.Floor == floor)).ToList();
            List<LoopPlan> split = loops.Where(loop => loop.IsSplit).OrderBy(loop => loop.Around).ToList();
            stack.AddRange(split.Where(loop => loop.Rows.Any(row => row.Floor > floor))
                .SelectMany(loop => FromTop(loop).Where(row => row.Floor == floor)));
            stack.AddRange(loops.Where(loop => !loop.IsSplit).OrderByDescending(loop => loop.Loop.Rank)
                .SelectMany(FromTop));
            stack.AddRange(Enumerable.Reverse(split).Where(loop => loop.Rows.Any(row => row.Floor < floor))
                .SelectMany(loop => FromTop(loop).Where(row => row.Floor == floor)));
            return stack;
        }

        /// <summary>The first row of a loop is its lowest, unless the loop goes on to a lower floor.</summary>
        private static IEnumerable<RowPlan> FromTop(LoopPlan loop)
            => loop.Rows[0].Floor > loop.Rows[loop.Rows.Count - 1].Floor ? loop.Rows : Enumerable.Reverse(loop.Rows);

        private void Place(Plan plan, DiagramLevelScale scale, DiagramRect inner)
        {
            double x = inner.X + Math.Max(0, (inner.Width - plan.Width) / 2);
            foreach (ColumnPlan column in plan.Columns)
            {
                double middle = x + column.Left;
                foreach (PanelPlan panel in column.Panels) PlacePanel(panel, middle, scale);
                x = middle + column.Right + U(GapBetweenColumns);
            }
        }

        private void PlacePanel(PanelPlan panel, double middle, DiagramLevelScale scale)
        {
            double top = scale.Ceiling(panel.Floor) + _roomForName;
            double bottom = scale.Line(panel.Floor) - _roomForName;
            double height = panel.RoomAbove + panel.BoxHeight + panel.RoomBelow;
            panel.Box = new DiagramRect(middle - panel.BoxWidth / 2,
                top + Math.Max(0, (bottom - top - height) / 2) + panel.RoomAbove, panel.BoxWidth, panel.BoxHeight);

            foreach (int side in new[] { -1, 1 })
            {
                if (!panel.HasLoopsOn(side)) continue;
                for (int floor = 0; floor < _levels.Count; floor++)
                    PlaceRows(Stack(panel, side, floor),
                        scale.Ceiling(floor) + _roomForName, scale.Line(floor) - _roomForName);
                ConnectLoops(panel, side);
            }
        }

        /// <summary>Spreads the rows over the floor: as roomy as in the drawings, and what is left goes between the loops.</summary>
        private void PlaceRows(List<RowPlan> stack, double top, double bottom)
        {
            if (stack.Count == 0) return;
            double free = Math.Max(0, bottom - top - stack.Sum(row => row.Above + row.Below));
            double gap = free / (stack.Count + 1);
            int inside = Enumerable.Range(1, stack.Count - 1).Count(i => stack[i].Loop == stack[i - 1].Loop);
            double tallest = stack.Max(row => row.Above + row.Below);
            double within = Math.Min(gap, Math.Max(U(GapBetweenRows), U(RoomyRow) - tallest));
            double between = (free - inside * within) / (stack.Count + 1 - inside);

            double y = top;
            for (int i = 0; i < stack.Count; i++)
            {
                y += i > 0 && stack[i].Loop == stack[i - 1].Loop ? within : between;
                stack[i].Y = y + stack[i].Above;
                y = stack[i].Y + stack[i].Below;
            }
        }

        /// <summary>
        /// Gives the wires of one side their places on the box and beside it. The terminals stand in the order of the rows,
        /// and a wire that goes further up or down turns nearer to the box: so no wire crosses another.
        /// </summary>
        private void ConnectLoops(PanelPlan panel, int side)
        {
            var ends = panel.On(side)
                .SelectMany(loop => new[]
                {
                    new { Loop = loop, IsStart = true, Row = loop.Rows[0] },
                    new { Loop = loop, IsStart = false, Row = loop.Rows[loop.Rows.Count - 1] }
                })
                .OrderByDescending(end => end.Row.Y).ToList();

            var terminals = new double[ends.Count];
            double y = panel.Box.Bottom - U(FirstTerminal);
            for (int i = 0; i < ends.Count; i++)
            {
                if (i > 0) y -= U(ends[i].Loop == ends[i - 1].Loop ? TerminalStep : LoopStep - TerminalStep);
                terminals[i] = y;
            }

            // The lowest first among the wires going down, the highest first among those going up
            var turns = new double[ends.Count];
            int down = 0, up = 0;
            for (int i = 0; i < ends.Count; i++)
                if (ends[i].Row.Y >= terminals[i]) turns[i] = U(FirstWire + WireStep * down++);
            for (int i = ends.Count - 1; i >= 0; i--)
                if (ends[i].Row.Y < terminals[i]) turns[i] = U(FirstWire + WireStep * up++);

            double edge = side < 0 ? panel.Box.X : panel.Box.Right;
            double near = edge + side * RowsStart(Math.Max(down, up));
            for (int i = 0; i < ends.Count; i++)
            {
                double turn = edge + side * turns[i];
                var wire = new[]
                {
                    new DiagramPoint(edge, terminals[i]), new DiagramPoint(turn, terminals[i]),
                    new DiagramPoint(turn, ends[i].Row.Y)
                };
                if (ends[i].IsStart) ends[i].Loop.StartWire = wire;
                else ends[i].Loop.EndWire = wire;
            }
            foreach (LoopPlan loop in panel.On(side))
            {
                loop.NearX = near;
                double longest = panel.On(side).Where(other => other.IsSplit && loop.IsSplit && other.Around < loop.Around
                        && other.Rows.Min(row => row.Floor) == loop.Rows.Min(row => row.Floor))
                    .Select(other => other.LongestRow).Concat(new[] { loop.LongestRow }).Max();
                loop.FarX = near + side * (_pitch * longest + U(WireStep) * loop.Around);
                loop.Badge = new DiagramPoint(loop.FarX, loop.Rows.Min(row => row.Y));
            }
        }
    }
}
