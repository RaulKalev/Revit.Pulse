using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse.Core.Graph.Canvas
{
    // The panel: an upright box with its loops on the side, mains and batteries at the foot.
    public sealed partial class DiagramLayoutEngine
    {
        private const string PanelColor = "#FFFF0000";
        private const string OutputColor = "#FF008080";

        private const double BoxWidth = 1500;
        private const double LoopStep = 400;
        private const double TerminalStep = 150;
        /// <summary>The lowest terminal, from the foot of the box.</summary>
        private const double FirstTerminal = 1350;
        private const int FewestLoops = 5;

        private const double PowerHeight = 400;
        private const double TerminalLetters = 150;
        private const double TitleLetters = 215;
        private const double NameLetters = 170;
        private const double SmallLetters = 145;
        private const double OutputStep = 195;
        private const double OutputHeight = 1000;

        /// <summary>A bare number says what it is. A name of its own, such as "Line 1.1", says so already.</summary>
        public static string LoopTitle(string name) => (name ?? string.Empty).Length > 3 ? name : "Loop " + name;

        private void SizeBox(PanelPlan panel)
        {
            bool isLeft = panel.HasLoopsOn(-1) || !panel.HasLoopsOn(1), isRight = panel.HasLoopsOn(1);
            int left = panel.On(-1).Count() + panel.FreeLoops.Count, right = panel.On(1).Count();
            int most = Math.Max(FewestLoops, Math.Max(left, right));
            double labels = panel.Loops.Select(loop => LoopTitle(loop.Loop.LoopName)).Concat(panel.FreeLoops)
                .Select(name => EstimateTextWidth(name, U(TerminalLetters))).DefaultIfEmpty(0).Max();
            labels = Math.Min(labels + U(100), U(900));

            panel.OutputsOnTop = isRight;
            panel.BoxHeight = U(FirstTerminal + (most - 1) * LoopStep + TerminalStep + 200);
            panel.BoxWidth = Math.Max(U(BoxWidth), (isLeft ? labels : 0) + (isRight ? labels : 0) + U(700));
            if (isRight && panel.Config.OutCount > 0)
                panel.BoxWidth = Math.Max(panel.BoxWidth, U(panel.Config.OutCount * OutputStep + 100));
            panel.RoomAbove = isRight && panel.Config.OutCount > 0 ? U(OutputHeight + 150) : U(150);
            panel.RoomBelow = U(150 + 200);
        }

        /// <summary>What stands beside the box: the earth on the left, the outputs and the supply on the right.</summary>
        private double PanelReach(PanelPlan panel, int side)
        {
            if (side < 0) return U(320);
            double outputs = panel.OutputsOnTop || panel.Config.OutCount == 0 ? 0 : 355 + OutputStep * (panel.Config.OutCount - 1);
            return U(Math.Max(320, outputs + 60));
        }

        private void DrawPanel(PanelPlan panel)
        {
            DiagramRect box = panel.Box;
            string name = panel.Panel.Name, target = "panel::" + name;
            Rect("panel:border:" + name, DiagramLayerId.Entities, target, box, PanelColor, null,
                Math.Max(0.9, WireThickness * _size));
            _hits.Add(new DiagramHitRegion("hit:" + target, box, target));

            DrawTerminals(panel, target);
            DrawPower(panel, target);
            DrawOutputs(panel, target);

            // The title reads upwards, in the half the loops leave free
            string[] title = (panel.Config.Name ?? string.Empty).Split('\n');
            double letters = U(TitleLetters), foot = box.Bottom - U(1020), length = foot - box.Y - U(150);
            double middle = panel.OutputsOnTop
                ? panel.HasLoopsOn(-1) || panel.FreeLoops.Count > 0 ? box.X + box.Width / 2 : box.X + U(435)
                : box.Right - U(315);
            for (int i = 0; i < Math.Min(2, title.Length); i++)
                Text("panel:title" + (i + 1) + ":" + name, DiagramLayerId.Entities, target, title[i],
                    title.Length > 1 ? middle + (i == 0 ? -1 : 1) * U(120) : middle, foot,
                    DiagramColors.Ink, letters, rotation: -90, fitWidth: length, middle: true);
            Text("panel:name:" + name, DiagramLayerId.Entities, target, name,
                box.X + box.Width / 2, box.Bottom - U(PowerHeight + 150), DiagramColors.Ink, U(NameLetters),
                fitWidth: box.Width - U(120), align: DiagramTextAlign.Centre, middle: true);
        }

        private void DrawTerminals(PanelPlan panel, string target)
        {
            DiagramRect box = panel.Box;
            foreach (LoopPlan loop in panel.Loops)
            {
                bool isLeft = loop.Side < 0;
                double x = isLeft ? box.X + U(60) : box.Right - U(60);
                foreach (DiagramPoint[] wire in new[] { loop.StartWire, loop.EndWire })
                    Text("panel:loop-label:" + loop.Loop.Key + ":" + (wire == loop.StartWire ? "start" : "end"),
                        DiagramLayerId.Entities, target, LoopTitle(loop.Loop.LoopName), x, wire[0].Y,
                        DiagramColors.Ink, U(TerminalLetters), fitWidth: U(840),
                        align: isLeft ? DiagramTextAlign.Start : DiagramTextAlign.End, middle: true);
            }

            // Free places stand above the used ones
            double next = box.Bottom - U(FirstTerminal + LoopStep * panel.On(-1).Count());
            foreach (string free in panel.FreeLoops)
            {
                Text("panel:loop-free:" + panel.Panel.Name + ":" + free, DiagramLayerId.Entities, target, free,
                    box.X + U(60), next - U(TerminalStep) / 2, DiagramColors.FaintInk, U(TerminalLetters),
                    fitWidth: U(840), middle: true);
                next -= U(LoopStep);
            }
        }

        /// <summary>The mains unit and the batteries at the foot of the box, the earth and the supply cable.</summary>
        private void DrawPower(PanelPlan panel, string target)
        {
            DiagramRect box = panel.Box;
            double foot = box.Bottom, middle = box.X + box.Width / 2, thin = SymbolThickness;
            Action<double, double, double, double, string, double> line = (x1, y1, x2, y2, color, thickness)
                => Line(null, DiagramLayerId.Entities, target, x1, y1, x2, y2, color, thickness);

            line(box.X, foot - U(PowerHeight), box.Right, foot - U(PowerHeight), PanelColor, thin);
            line(middle, foot - U(PowerHeight), middle, foot, PanelColor, thin);

            line(box.X, foot, middle, foot - U(PowerHeight), PanelColor, thin);
            var wave = new List<DiagramPoint>();
            for (int step = 0; step <= 12; step++)
                wave.Add(new DiagramPoint(box.X + U(95 + 200 * step / 12.0),
                    foot - U(300 + 50 * Math.Sin(2 * Math.PI * step / 12.0))));
            Path(null, DiagramLayerId.Entities, target, wave, PanelColor, null, thin, false);
            line(middle - U(290), foot - U(100), middle - U(85), foot - U(100), PanelColor, thin);

            double cells = middle + (box.Right - middle) / 2, height = foot - U(PowerHeight / 2);
            line(middle, height, cells - U(150), height, PanelColor, thin);
            line(cells - U(150), height - U(146), cells - U(150), height + U(146), PanelColor, thin);
            line(cells - U(115), height - U(100), cells - U(115), height + U(100), PanelColor, thin);
            Line(null, DiagramLayerId.Entities, target, cells - U(115), height, cells + U(115), height, PanelColor, thin,
                new[] { U(45) / thin, U(30) / thin });
            line(cells + U(115), height - U(100), cells + U(115), height + U(100), PanelColor, thin);
            line(cells + U(150), height - U(146), cells + U(150), height + U(146), PanelColor, thin);
            line(cells + U(150), height, box.Right, height, PanelColor, thin);

            double earth = box.X - U(190), from = foot - U(560), to = from + U(250);
            Path(null, DiagramLayerId.Entities, target, new[]
            {
                new DiagramPoint(box.X, from), new DiagramPoint(earth, from), new DiagramPoint(earth, to)
            }, DiagramColors.Ink, null, thin, false);
            line(earth - U(90), to, earth + U(90), to, DiagramColors.Ink, thin);
            line(earth - U(70), to + U(35), earth + U(70), to + U(35), DiagramColors.Ink, thin);
            line(earth - U(50), to + U(70), earth + U(50), to + U(70), DiagramColors.Ink, thin);

            if (string.IsNullOrWhiteSpace(panel.Config.Supply)) return;
            double start = box.X + box.Width / 4, end = box.Right + U(215);
            Path("panel:supply-wire:" + panel.Panel.Name, DiagramLayerId.Entities, target, new[]
            {
                new DiagramPoint(start, foot), new DiagramPoint(start, foot + U(150)), new DiagramPoint(end, foot + U(150))
            }, DiagramColors.Ink, null, Math.Max(0.9, WireThickness * _size), false);
            Text("panel:supply:" + panel.Panel.Name, DiagramLayerId.Entities, target, panel.Config.Supply,
                start + U(10), foot + U(250), DiagramColors.Ink, U(TerminalLetters), fitWidth: end - start, middle: true);
        }

        private double FirstOutput(PanelPlan panel)
            => panel.Box.X + panel.Box.Width / 2 - U(OutputStep) * (panel.Config.OutCount - 1) / 2 + U(OutputStep) * 0.25;

        /// <summary>Where the outputs on top of the box begin, their names included.</summary>
        private double OutputsFrom(PanelPlan panel)
            => panel.OutputsOnTop && panel.Config.OutCount > 0
                ? FirstOutput(panel) - U(90 + SmallLetters / 2) : double.PositiveInfinity;

        private double OutputsTo(PanelPlan panel)
            => panel.OutputsOnTop && panel.Config.OutCount > 0
                ? FirstOutput(panel) + U(OutputStep * (panel.Config.OutCount - 1) + 28) : double.NegativeInfinity;

        /// <summary>The outputs lead up beside the box, or from its top where loops stand on the right.</summary>
        private void DrawOutputs(PanelPlan panel, string target)
        {
            int count = Math.Max(0, panel.Config.OutCount);
            if (count == 0) return;
            DiagramRect box = panel.Box;
            double thickness = Math.Max(0.9, WireThickness * _size);
            double step = U(Math.Min(TerminalStep, 750.0 / Math.Max(1, count - 1)));
            double top = panel.OutputsOnTop ? box.Y - U(OutputHeight) : box.Y - U(110);
            double first = FirstOutput(panel);
            for (int i = 0; i < count; i++)
            {
                double x = panel.OutputsOnTop ? first + U(OutputStep) * i : box.Right + U(355 + OutputStep * i);
                double from = panel.OutputsOnTop ? box.Y : box.Bottom - U(FirstTerminal - 50) + step * i;
                var wire = new List<DiagramPoint>();
                if (!panel.OutputsOnTop) wire.Add(new DiagramPoint(box.Right, from));
                wire.Add(new DiagramPoint(x, from));
                wire.Add(new DiagramPoint(x, top + U(100)));
                Path("panel:out:" + panel.Panel.Name + ":" + i, DiagramLayerId.Entities, target, wire,
                    OutputColor, null, thickness, false);
                Path(null, DiagramLayerId.Entities, target, new[]
                {
                    new DiagramPoint(x - U(28), top + U(150)), new DiagramPoint(x + U(28), top + U(150)), new DiagramPoint(x, top)
                }, DiagramColors.Ink, DiagramColors.Ink, 0.4, true);

                IList<string> labels = panel.Config.OutputLabels;
                bool isNamed = labels != null && labels.Count > i && !string.IsNullOrWhiteSpace(labels[i]);
                Text("panel:out-label:" + panel.Panel.Name + ":" + i, DiagramLayerId.Entities, target,
                    isNamed ? labels[i] : "Out " + (i + 1), x - U(90), from - U(50),
                    isNamed ? DiagramColors.Ink : DiagramColors.FaintInk, U(SmallLetters), rotation: -90,
                    fitWidth: from - top - U(150), middle: true);
            }
        }
    }
}
