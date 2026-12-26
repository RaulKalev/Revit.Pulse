using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse.Core.Settings
{
    /// <summary>
    /// The fire alarm symbols that come with Pulse, taken line by line from structure diagrams drawn in Revit.
    /// They are ordinary symbols: they can be chosen for a device type and opened in the symbol designer. A symbol the
    /// user saves under the same name is theirs and stands in for the one here.
    /// </summary>
    public static class BuiltInSymbols
    {
        public const string SmokeDetector            = "Smoke detector";
        public const string SmokeDetectorSounder     = "Smoke detector with sounder";
        public const string HeatDetector             = "Heat detector";
        public const string HeatDetectorDifferential = "Heat detector, differential";
        public const string ManualCallPoint          = "Manual call point";
        public const string Siren                    = "Siren";
        public const string SirenBeacon              = "Siren with beacon";
        public const string OutputModule             = "Output module";
        public const string InputModule              = "Input module";
        public const string InputModulePowerSupply   = "Input module with power supply";
        public const string LineModule               = "Conventional line module";
        public const string LineModuleHeatCable      = "Conventional line module with heat cable";
        public const string PowerSupply              = "Power supply";

        /// <summary>
        /// Model millimetres of the drawing in one millimetre of a symbol. A detector, 350 mm wide in the drawing at
        /// 1:100, is 10 mm wide as a symbol: the size the diagram takes as a symbol's normal one.
        /// </summary>
        public const double DrawingUnitsPerMm = 35;

        private const string IdPrefix = "pulse:";
        private const string Red = "#FF0000", Blue = "#0000FF", Paper = "#FFFFFF";
        private const double Thin = 0.3, Thick = 0.55;

        private static readonly Lazy<IReadOnlyList<CustomSymbolDefinition>> _all =
            new Lazy<IReadOnlyList<CustomSymbolDefinition>>(Create);

        /// <summary>The symbols as they come with Pulse. Do not change them, take a copy.</summary>
        public static IReadOnlyList<CustomSymbolDefinition> All => _all.Value;

        /// <summary>True for the id of a symbol that comes with Pulse. A changed copy is saved under an id of its own.</summary>
        public static bool IsBuiltIn(string id) => id != null && id.StartsWith(IdPrefix, StringComparison.Ordinal);

        /// <summary>The user's symbols and those of Pulse. The user's come first and stand in for one of the same name.</summary>
        public static IReadOnlyList<CustomSymbolDefinition> With(IEnumerable<CustomSymbolDefinition> library)
        {
            List<CustomSymbolDefinition> result = (library ?? Enumerable.Empty<CustomSymbolDefinition>())
                .Where(symbol => symbol != null).ToList();
            var taken = new HashSet<string>(result.Select(symbol => symbol.Name ?? string.Empty), StringComparer.OrdinalIgnoreCase);
            result.AddRange(All.Where(symbol => !taken.Contains(symbol.Name)));
            return result;
        }

        // ── The drawings ────────────────────────────────────────────────────
        // Coordinates are the drawing's: millimetres from the point where the wire passes, y upwards.

        private static IReadOnlyList<CustomSymbolDefinition> Create()
        {
            return new List<CustomSymbolDefinition>
            {
                Symbol("smoke-detector", SmokeDetector, 20, 6.5, p => { Cross(p); SmokeHead(p); }),
                Symbol("smoke-detector-sounder", SmokeDetectorSounder, 21, 9.5, p => { Cross(p); SmokeHead(p); Sound(p); }),
                Symbol("heat-detector", HeatDetector, 20, 10, p => { Cross(p); Diamond(p, Paper); }),
                Symbol("heat-detector-differential", HeatDetectorDifferential, 20, 10, p =>
                {
                    Cross(p);
                    Diamond(p, Paper);
                    p.Fill(Red, -87.5, 175, 87.5, 175, 0, 87.5);
                    p.Fill(Red, -87.5, -175, 87.5, -175, 0, -87.5);
                }),
                Symbol("manual-call-point", ManualCallPoint, 20, 10, p =>
                {
                    p.Box(Paper, -125, -125, 125, 125);
                    p.Dot(0, 0, 50);
                }),
                Symbol("siren", Siren, 20, 12, SirenBody, Blue),
                Symbol("siren-beacon", SirenBeacon, 20, 14, p =>
                {
                    SirenBody(p);
                    foreach (int side in new[] { -1, 1 })
                    {
                        p.Line(side * 95, 251.8, side * 155, 251.8);
                        p.Line(side * 82.3, 299.3, side * 134.2, 329.3);
                        p.Line(side * 47.5, 334.1, side * 77.5, 386);
                    }
                    p.Line(0, 346.8, 0, 406.8);
                }, Blue),
                Symbol("output-module", OutputModule, 20, 10, p =>
                {
                    p.Box(Paper, -219.4, -150, 219.4, 150);
                    p.Box(Red, 168.2, -150, 219.4, 150);
                    p.Line(-42.4, 0, -120.2, 0);
                    p.Fill(Red, -120.2, 41.7, -120.2, -41.7, -192.4, 0);
                    p.Path(125.5, 91.8, -27.7, -61.4, -71.6, -61.4);
                    p.Path(101.1, 24.3, 101.1, -61.4, 140, -61.4);
                }),
                Symbol("input-module", InputModule, 20, 8, Input),
                Symbol("input-module-power-supply", InputModulePowerSupply, 34, 6, p =>
                {
                    Input(p);
                    p.Line(0, -306.2, 0, -472.8, Thick);
                    Supply(p, -700);
                }),
                Symbol("line-module", LineModule, 20, 8, LineModuleBody),
                Symbol("line-module-heat-cable", LineModuleHeatCable, 46, 6, p =>
                {
                    LineModuleBody(p);
                    var cable = new List<double> { 0, -305 };
                    for (int turn = 0; turn < 14; turn++)
                    {
                        cable.Add(turn % 2 == 0 ? -50 : 50);
                        cable.Add(-335 - 60 * turn);
                    }
                    cable.AddRange(new double[] { 0, -1140 });
                    p.Path(Thick, cable.ToArray());
                    p.Box(null, -50, -1140, 50, -1340);
                    p.Line(-50, -1140, 50, -1340);
                    p.Line(50, -1140, -50, -1340);
                }),
                Symbol("power-supply", PowerSupply, 20, 10, p => Supply(p, 0)),
            };
        }

        private static void Cross(Pen p)
        {
            p.Line(-87.5, 175, 175, -87.5);
            p.Line(-175, 87.5, 87.5, -175);
            p.Line(87.5, 175, -175, -87.5);
            p.Line(175, 87.5, -87.5, -175);
        }

        private static void Diamond(Pen p, string fill) => p.Fill(fill, 0, 87.5, 87.5, 0, 0, -87.5, -87.5, 0);

        /// <summary>The filled middle, and the smoke that rises to it.</summary>
        private static void SmokeHead(Pen p)
        {
            Diamond(p, Red);
            p.Fill(Red, 0, -87.5, 43.75, -131.25, -43.75, -131.25);
            p.Path(0, -87.5, 0, -200, 23, -210, 35, -231, 35, -252, 20, -273, -23, -292, -40, -311, -46, -335, -41, -359,
                -23, -378, 0, -387, 0, -396);
        }

        /// <summary>The bell and the light of a detector that also warns.</summary>
        private static void Sound(Pen p)
        {
            var arc = new List<double>();
            for (int step = 0; step <= 12; step++)
            {
                double angle = Math.PI * (10.5 + 159 * step / 12.0) / 180;
                arc.Add(93.33 * Math.Cos(angle));
                arc.Add(215.2 + 93.33 * Math.Sin(angle));
            }
            p.Path(arc.ToArray());
            p.Line(46.4, 211.7, -65.1, 323.2);
            p.Path(-27.5, 313.1, -65.1, 323.2, -56.3, 295.9);
            p.Line(13.9, 185.4, -92.8, 292.1);
            p.Path(-63, 284.1, -92.8, 292.1, -82.2, 259.5);
        }

        private static void SirenBody(Pen p)
        {
            p.Path(-125, -37.5, 125, -37.5, 125, 37.5, 107, 243.6, -107, 243.6, -125, 37.5, -125, -37.5);
            p.Line(-125, 37.5, 125, 37.5);
            p.Line(-110, 208.6, 110, 208.6);
        }

        private static void Input(Pen p)
        {
            p.Box(Paper, -150.4, 133.8, 150.4, -306.2);
            p.Box(Red, -150.4, -250.5, 150.4, -306.2);
            p.Line(0, 169.2, 0, -159.4);
            p.Fill(Red, -41.8, -159.4, 41.8, -159.4, 0, -231.8);
            p.Path(-89.1, 56.6, -89.1, -27, 72.4, -27, 91, -132.6);
            p.Path(95, -118.2, 91, -132.6, 82.4, -120.4);
        }

        private static void LineModuleBody(Pen p)
        {
            p.Box(Paper, -150, 133.9, 150, -305);
            p.Box(Red, -150, -249.4, 150, -305);
            p.Line(0, 169.2, 0, -158.6);
            p.Fill(Red, -41.7, -158.6, 41.7, -158.6, 0, -230.8);
            p.Path(Bow(108.2, -19.7, -44));
            p.Path(Bow(-19.7, -147.5, 44));
        }

        /// <summary>Half an ellipse on the vertical line x = 0.</summary>
        private static double[] Bow(double top, double bottom, double bulge)
        {
            var points = new List<double>();
            for (int step = 0; step <= 10; step++)
            {
                double angle = Math.PI * step / 10;
                points.Add(bulge * Math.Sin(angle));
                points.Add((top + bottom) / 2 + (top - bottom) / 2 * Math.Cos(angle));
            }
            return points.ToArray();
        }

        /// <summary>From mains to direct current: 500 wide and 454 high around the height given.</summary>
        private static void Supply(Pen p, double middle)
        {
            p.Box(Paper, -250, middle + 227.2, 250, middle - 227.2);
            p.Line(-250, middle - 227.2, 250, middle + 227.2);
            var wave = new List<double>();
            for (int step = 0; step <= 16; step++)
            {
                wave.Add(-217.8 + 227.2 * step / 16);
                wave.Add(middle + 135.5 + 38 * Math.Sin(2 * Math.PI * step / 16));
            }
            p.Path(wave.ToArray());
            p.Line(-22.7, middle - 106.6, 204.5, middle - 106.6);
            p.Line(-22.7, middle - 167.7, 204.5, middle - 167.7);
        }

        private static CustomSymbolDefinition Symbol(string id, string name, double heightMm, double wireFromTopMm,
            Action<Pen> draw, string stroke = Red)
        {
            var pen = new Pen(stroke, 10, wireFromTopMm);
            draw(pen);
            return new CustomSymbolDefinition
            {
                Id = IdPrefix + id,
                Name = name,
                ViewboxWidthMm = 20,
                ViewboxHeightMm = heightMm,
                SnapOriginXMm = 10,
                SnapOriginYMm = wireFromTopMm,
                Elements = pen.Elements
            };
        }

        /// <summary>Draws in the drawing's millimetres and writes them as the symbol's.</summary>
        private sealed class Pen
        {
            private readonly string _stroke;
            private readonly double _x, _y;
            public readonly List<SymbolElement> Elements = new List<SymbolElement>();

            public Pen(string stroke, double x, double y)
            {
                _stroke = stroke;
                _x = x;
                _y = y;
            }

            public void Line(double x1, double y1, double x2, double y2, double thickness = Thin)
                => Add(SymbolElementType.Line, null, false, thickness, x1, y1, x2, y2);

            public void Path(params double[] points) => Path(Thin, points);

            public void Path(double thickness, double[] points) => Add(SymbolElementType.Polyline, null, false, thickness, points);

            public void Fill(string fill, params double[] points) => Add(SymbolElementType.Polyline, fill, true, Thin, points);

            public void Box(string fill, double x1, double y1, double x2, double y2)
                => Add(SymbolElementType.Rectangle, fill, false, Thin,
                    Math.Min(x1, x2), Math.Max(y1, y2), Math.Max(x1, x2), Math.Min(y1, y2));

            public void Dot(double x, double y, double radius)
                => Add(SymbolElementType.Circle, _stroke, false, Thin, x, y, x + radius, y);

            private void Add(SymbolElementType type, string fill, bool closed, double thickness, params double[] points)
            {
                var element = new SymbolElement
                {
                    Type = type,
                    StrokeColor = _stroke,
                    StrokeThicknessMm = thickness,
                    IsFilled = fill != null,
                    FillColor = fill ?? _stroke,
                    IsClosed = closed
                };
                for (int i = 0; i + 1 < points.Length; i += 2)
                    element.Points.Add(new SymbolPoint(
                        Math.Round(_x + points[i] / DrawingUnitsPerMm, 3),
                        Math.Round(_y - points[i + 1] / DrawingUnitsPerMm, 3)));
                Elements.Add(element);
            }
        }
    }
}
