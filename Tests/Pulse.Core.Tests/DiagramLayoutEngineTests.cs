using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pulse.Core.Graph.Canvas;
using Pulse.Core.Rules;
using Pulse.Core.Settings;
using Pulse.UI.Controls;
using Pulse.UI.Services;
using Xunit;

namespace Pulse.Core.Tests
{
    public class DiagramLayoutEngineTests
    {
        [Fact]
        public void Build_IsDeterministicAndUsesStablePrimitiveIds()
        {
            DiagramLayoutRequest request = CreateRequest();
            var engine = new DiagramLayoutEngine();

            DiagramLayoutSnapshot first = engine.Build(request);
            DiagramLayoutSnapshot second = engine.Build(request);

            Assert.Equal(first.Width, second.Width, 6);
            Assert.Equal(first.Height, second.Height, 6);
            Assert.Equal(first.PrimitiveCount, second.PrimitiveCount);
            foreach (DiagramLayerId layer in Enum.GetValues(typeof(DiagramLayerId)))
            {
                Assert.Equal(
                    first.GetLayer(layer).Select(item => item.Id),
                    second.GetLayer(layer).Select(item => item.Id));
            }
        }

        [Fact]
        public void Build_PreservesPaperBoundsVisibilityFlipRankAndOverlayAnchors()
        {
            DiagramLayoutSnapshot snapshot = new DiagramLayoutEngine().Build(CreateRequest());

            Assert.True(snapshot.PaperBounds.HasValue);
            Assert.Equal(2, snapshot.GetLayer(DiagramLayerId.Levels)
                .OfType<DiagramLinePrimitive>().Count());
            Assert.Contains(snapshot.HitRegions, item => item.ActionKey == "loop::Panel A::Loop 1");
            Assert.Contains(snapshot.HitRegions, item => item.ActionKey.StartsWith("overlay::", StringComparison.Ordinal));
            Assert.Equal(new[] { "Panel A::Loop 2", "Panel A::Loop 1" },
                snapshot.LoopSideGroups["Panel A::Loop 1"]);

            DiagramRect box = BoxOf(snapshot, "Panel A");
            Assert.All(PointsOf(snapshot, "Panel A::Loop 1"), point => Assert.True(point.X >= box.Right));
            Assert.All(PointsOf(snapshot, "Panel A::Loop 3"), point => Assert.True(point.X <= box.X));
        }

        [Fact]
        public void DeletedLevel_IsExcludedFromPaperLayoutRange()
        {
            DiagramLayoutRequest baseRequest = CreateRequest();
            var levels = new List<LevelAnchor>
            {
                new LevelAnchor("Basement", -10, true, true, false, "Basement", null,
                    includedInLayout: false),
                new LevelAnchor("L1", 0, true, true, false, "L1", null),
                new LevelAnchor("L2", 10, true, true, true, "L2", "L1")
            };
            var request = new DiagramLayoutRequest(
                new DiagramScene(levels, baseRequest.Scene.Panels, baseRequest.Scene.Overlays),
                baseRequest.Settings, baseRequest.PaperSizes, baseRequest.Symbols,
                baseRequest.ViewportWidth, baseRequest.ViewportHeight);

            DiagramLayoutSnapshot snapshot = new DiagramLayoutEngine().Build(request);

            Assert.Equal(0, snapshot.MinimumElevation, 6);
            Assert.Equal(10, snapshot.ElevationRange, 6);
            Assert.DoesNotContain(snapshot.HitRegions,
                item => item.ActionKey.StartsWith("Basement|", StringComparison.Ordinal));
        }

        [Fact]
        public void VisualHost_SelectionRedrawsOnlyRetainedSelectionLayer()
        {
            RunSta(() =>
            {
                DiagramLayoutSnapshot snapshot = new DiagramLayoutEngine().Build(CreateRequest());
                var host = new DiagramVisualHost();
                host.SetSnapshot(snapshot, DiagramDirtyLayers.All);
                host.Measure(new Size(snapshot.Width, snapshot.Height));
                host.Arrange(new Rect(0, 0, snapshot.Width, snapshot.Height));
                Dictionary<DiagramLayerId, int> before = host.LayerRedrawCounts
                    .ToDictionary(pair => pair.Key, pair => pair.Value);

                host.UpdateSelection(null, "Panel A::Loop 1", null);

                foreach (KeyValuePair<DiagramLayerId, int> pair in before)
                {
                    int expected = pair.Key == DiagramLayerId.Selection
                        ? pair.Value + 1
                        : pair.Value;
                    Assert.Equal(expected, host.LayerRedrawCounts[pair.Key]);
                }
                Assert.Equal(6, host.VisualLayerCount);
            });
        }

        [Fact]
        public void PngExport_HasExpectedPixelDimensionsAndNonEmptyDiagram()
        {
            RunSta(() =>
            {
                DiagramLayoutRequest request = CreateRequest();
                DiagramLayoutSnapshot snapshot = new DiagramLayoutEngine().Build(request);
                var host = new DiagramVisualHost();
                host.SetSnapshot(snapshot, DiagramDirtyLayers.All);
                host.Measure(new Size(snapshot.Width, snapshot.Height));
                host.Arrange(new Rect(0, 0, snapshot.Width, snapshot.Height));
                string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
                try
                {
                    PaperSizeConfig paper = request.PaperSizes[0];
                    DiagramRect source = snapshot.PaperBounds.Value;
                    DiagramExportService.SavePng(host,
                        new Rect(source.X, source.Y, source.Width, source.Height),
                        paper, 96, Brushes.White, path);

                    using (FileStream stream = File.OpenRead(path))
                    {
                        var decoder = new PngBitmapDecoder(stream,
                            BitmapCreateOptions.PreservePixelFormat,
                            BitmapCacheOption.OnLoad);
                        BitmapFrame frame = decoder.Frames[0];
                        Assert.Equal(1123, frame.PixelWidth);
                        Assert.Equal(794, frame.PixelHeight);
                        int stride = frame.PixelWidth * 4;
                        var pixels = new byte[stride * frame.PixelHeight];
                        BitmapSource converted = new FormatConvertedBitmap(
                            frame, PixelFormats.Bgra32, null, 0);
                        converted.CopyPixels(pixels, stride, 0);
                        Assert.Contains(Enumerable.Range(0, frame.PixelWidth * frame.PixelHeight), index =>
                        {
                            int offset = index * 4;
                            return pixels[offset] < 245 || pixels[offset + 1] < 245 || pixels[offset + 2] < 245;
                        });
                    }
                }
                finally
                {
                    if (File.Exists(path)) File.Delete(path);
                }
            });
        }

        // ── Several panels ──────────────────────────────────────────────────

        [Fact]
        public void PanelsOnOneLevel_StandSideBySide()
        {
            DiagramLayoutSnapshot snapshot = Build(1100,
                Panel("A", 0, LoopOn("A", 0, false)),
                Panel("B", 0, LoopOn("B", 0, false)));

            DiagramRect a = BoxOf(snapshot, "A"), b = BoxOf(snapshot, "B");
            Assert.True(a.Right < b.X);
            Assert.True(PointsOf(snapshot, "B::Loop 1").Min(point => point.X) > a.Right);
        }

        [Fact]
        public void LoopsOfALowerPanel_DoNotCrossTheBoxOfAHigherOne()
        {
            DiagramLayoutSnapshot snapshot = Build(1100,
                Panel("Low", 0, LoopOn("Low", 10, false)),
                Panel("High", 10, LoopOn("High", 10, true)));

            Assert.DoesNotContain(WiresOf(snapshot, "Low::Loop 1"), wire => Crosses(wire, BoxOf(snapshot, "High")));
        }

        [Fact]
        public void PanelsThatDoNotMeet_StayAboveEachOther()
        {
            DiagramLayoutSnapshot snapshot = Build(500,
                Panel("Low", 0, LoopOn("Low", 0, false)), Panel("High", 10, LoopOn("High", 10, false)));

            DiagramRect low = BoxOf(snapshot, "Low"), high = BoxOf(snapshot, "High");
            Assert.Equal(low.X, high.X, 6);
            Assert.True(high.Bottom < low.Y);
        }

        [Fact]
        public void ANarrowPane_GetsASmallerPictureAndNothingLeavesIt()
        {
            DiagramLayoutSnapshot snapshot = Build(500, new[] { "A", "B", "C" }
                .Select(name => Panel(name, 0, LoopOn(name, 0, false), LoopOn(name, 0, true, number: 2))).ToArray());

            Assert.True(snapshot.WholeZoom < 1);
            Assert.True(snapshot.Width * snapshot.WholeZoom <= 501);
            foreach (string loop in new[] { "A::Loop 1", "B::Loop 2", "C::Loop 2" })
                Assert.All(PointsOf(snapshot, loop), point =>
                {
                    Assert.InRange(point.X, 0, snapshot.Width);
                    Assert.InRange(point.Y, 0, snapshot.Height);
                });
        }

        [Fact]
        public void AWideDeviceSpacing_WidensTheDrawing()
        {
            var settings = new DiagramCanvasSettings { DeviceSpacingPx = 60, ShowRepetitions = false };
            DiagramLayoutSnapshot snapshot = Build(500, settings,
                Panel("A", 0, LoopOn("A", 0, false, devices: 20)),
                Panel("B", 0, LoopOn("B", 0, false)));

            double[] places = PointsOf(snapshot, "A::Loop 1").Select(point => point.X).ToArray();
            Assert.True(places.Max() - places.Min() >= 9 * 60);
            Assert.True(places.Min() >= 0);
            Assert.True(BoxOf(snapshot, "B").Right <= snapshot.Width);
        }

        // ── The look of the Revit drawings ──────────────────────────────────

        [Fact]
        public void ALongRunOfOneKind_IsItsFirstDotsAndItsLast()
        {
            DiagramLayoutSnapshot snapshot = Build(900, Panel("A", 0, LoopOn("A", 0, false, devices: 9)));

            Assert.Equal(new[] { "device:A::Loop 1:0", "device:A::Loop 1:8" }, DevicesOf(snapshot, "A::Loop 1"));
            Assert.Equal(5, snapshot.GetLayer(DiagramLayerId.Entities).Count(item => item.Id.StartsWith("device:dots:")));
            Assert.Equal(new[] { "01.001", "01.009" }, snapshot.GetLayer(DiagramLayerId.Entities)
                .OfType<DiagramTextPrimitive>().Where(text => text.Id.StartsWith("device:address:")).Select(text => text.Text));

            // The wire has a gap where the dots are
            Assert.Equal(2, snapshot.GetLayer(DiagramLayerId.Wires).Count(item => item.Id.StartsWith("loop:wire:")));
        }

        [Fact]
        public void SirensAndModules_AreAllDrawn()
        {
            DiagramLayoutSnapshot snapshot = Build(900, Panel("A", 0,
                Loop("A", 1, true, Devices(9, _ => 0, canShorten: false))));

            Assert.Equal(9, DevicesOf(snapshot, "A::Loop 1").Count);
        }

        [Fact]
        public void ALoopThatGoesOnUpstairs_HasARowOnBothFloors()
        {
            DiagramLayoutSnapshot snapshot = Build(900, Panel("A", 0,
                Loop("A", 1, false, Devices(20, i => i < 12 ? 0 : 10))));

            double line = snapshot.LevelY("L2").Value;
            Assert.All(Enumerable.Range(0, 12), i => Assert.True(YOfDevice(snapshot, "A::Loop 1", i) > line));
            Assert.All(Enumerable.Range(12, 8), i => Assert.True(YOfDevice(snapshot, "A::Loop 1", i) < line));
            Assert.Empty(FloorNames(snapshot));
        }

        [Fact]
        public void AFewDevicesOnAnotherFloor_StayInTheRowInABoxWithItsName()
        {
            DiagramLayoutSnapshot snapshot = Build(900, Panel("A", 0,
                Loop("A", 1, false, Devices(20, i => i >= 4 && i < 7 ? 10 : 0))));

            double line = snapshot.LevelY("L2").Value;
            Assert.All(Enumerable.Range(0, 20), i => Assert.True(YOfDevice(snapshot, "A::Loop 1", i) > line));
            Assert.Equal(new[] { "L2" }, FloorNames(snapshot));
        }

        [Fact]
        public void DevicesOnAnotherFloorHereAndThere_DoNotSplitTheLoop()
        {
            // The last few hold one of the other floor, and so do some in the middle
            DiagramLayoutSnapshot snapshot = Build(900, Panel("A", 0,
                Loop("A", 1, false, Devices(90, i => i % 9 == 0 || i > 86 ? 10 : 0))));

            double line = snapshot.LevelY("L2").Value;
            Assert.All(Enumerable.Range(0, 90), i => Assert.True(YOfDevice(snapshot, "A::Loop 1", i) > line));
        }

        [Theory]
        [InlineData(1, 0, false)]
        [InlineData(4, 4, false)]
        [InlineData(8, 0, true)]
        [InlineData(3, 5, true)]
        [InlineData(0, 6, true)]
        public void NoWireCrossesAnotherLoopOrTheBox(int left, int right, bool upstairs)
        {
            var random = new Random(left * 10 + right);
            LoopCluster[] loops = Enumerable.Range(1, left + right).Select(number =>
            {
                int count = 6 + random.Next(60), split = upstairs && number % 3 == 0 ? count / 2 : count;
                return Loop("A", number, number > left, Devices(count, i => i < split ? 0 : 10, canShorten: number % 2 == 0));
            }).ToArray();
            DiagramLayoutSnapshot snapshot = Build(900, Panel("A", 0, loops));

            // The wires end on the edge of the box
            DiagramRect edge = BoxOf(snapshot, "A"), box = new DiagramRect(edge.X + 1, edge.Y + 1, edge.Width - 2, edge.Height - 2);
            var wires = loops.ToDictionary(loop => loop.Key, loop => WiresOf(snapshot, loop.Key));
            foreach (string one in wires.Keys)
            {
                Assert.DoesNotContain(wires[one], wire => Crosses(wire, box));
                foreach (string other in wires.Keys.Where(key => string.CompareOrdinal(key, one) > 0))
                    Assert.DoesNotContain(wires[one], wire => wires[other].Any(next => Crosses(wire, next)));
            }
        }

        [Fact]
        public void TheRowsAUserChose_AreDrawn()
        {
            LoopCluster loop = Loop("A", 1, false, Devices(24, _ => 0), rows: 4);
            DiagramLayoutSnapshot snapshot = Build(900, Panel("A", 0, loop));

            Assert.Equal(4, snapshot.LoopRows["A::Loop 1"]);
            Assert.Equal(4, Enumerable.Range(0, 24).Select(i => Math.Round(YOfDevice(snapshot, "A::Loop 1", i), 3)).Distinct().Count());
        }

        [Fact]
        public void AMovedLevel_StandsWhereItWasPut()
        {
            PanelCluster panel = Panel("A", 0, LoopOn("A", 0, false));
            DiagramLayoutSnapshot before = Build(900, panel);
            double wanted = before.LevelY("L2").Value - 40;
            DiagramLevelMove move = before.MoveLevel("L2", wanted);

            var levels = Levels().Select(level => level.Name != "L2" ? level
                : new LevelAnchor("L2", move.Elevation, true, true, true, "L2", "L1")).ToList();
            DiagramLayoutSnapshot after = new DiagramLayoutEngine().Build(new DiagramLayoutRequest(
                new DiagramScene(levels, new[] { panel }, new List<DiagramOverlay>()), new DiagramCanvasSettings(),
                new List<PaperSizeConfig>(), new List<CustomSymbolDefinition>(), 900, 700));

            Assert.True(move.Elevation > 10);
            Assert.Equal(wanted, move.Y, 1);
            Assert.Equal(wanted, after.LevelY("L2").Value, 1);
        }

        [Theory]
        [InlineData(700, 5)]
        [InlineData(1600, 5)]
        [InlineData(1600, 12)]
        [InlineData(700, 0)]
        public void TheMarksOfAPanel_HideNoNameOnIt(double width, int outputs)
        {
            LoopCluster[] loops = Enumerable.Range(1, 7)
                .Select(number => LoopOn("A", 0, number > 3, 30, number)).ToArray();
            var panel = new PanelCluster("A", 0, 10, loops);
            var overlays = new List<DiagramOverlay>
            {
                new DiagramOverlay(OverlayKind.CapacityGauge, "A", "Addresses", 1, Severity.Error, fraction: 0.95),
                new DiagramOverlay(OverlayKind.Warning, "A", "Check the panel", 500, Severity.Error),
            };
            var settings = new DiagramCanvasSettings { ShowWarnings = true };
            settings.PanelSettings["A"] = new PanelDiagramSettings { OutCount = outputs };
            DiagramLayoutSnapshot snapshot = new DiagramLayoutEngine().Build(new DiagramLayoutRequest(
                new DiagramScene(Levels(), new[] { panel }, overlays), settings,
                new List<PaperSizeConfig>(), new List<CustomSymbolDefinition>(), width, 700));

            List<DiagramTextPrimitive> names = snapshot.GetLayer(DiagramLayerId.Entities).OfType<DiagramTextPrimitive>()
                .Where(text => text.Id.StartsWith("panel:")).ToList();
            Assert.Contains(names, text => text.Id.StartsWith("panel:loop-free:"));
            List<DiagramRect> marks = snapshot.GetLayer(DiagramLayerId.Overlays).OfType<DiagramWarningBadgePrimitive>()
                .Select(badge => badge.Bounds).ToList();
            Assert.Equal(2, marks.Count);
            foreach (DiagramRect mark in marks)
                Assert.All(names, name => Assert.False(Crosses(mark, Around(name)), name.Id));
        }

        [Fact]
        public void ASymbolByItself_FillsItsPicture()
        {
            foreach (CustomSymbolDefinition symbol in BuiltInSymbols.All)
            {
                DiagramLayoutSnapshot picture = new DiagramLayoutEngine().Picture(symbol, 32, 32);
                Assert.Equal(symbol.Elements.Count, picture.PrimitiveCount);
                Assert.All(picture.GetLayer(DiagramLayerId.Entities).OfType<DiagramPolylinePrimitive>()
                    .SelectMany(line => line.Points), point =>
                {
                    Assert.InRange(point.X, -0.01, 32.01);
                    Assert.InRange(point.Y, -0.01, 32.01);
                });
            }
        }

        private static DiagramLayoutSnapshot Build(double width, params PanelCluster[] panels)
            => Build(width, new DiagramCanvasSettings(), panels);

        private static DiagramLayoutSnapshot Build(double width, DiagramCanvasSettings settings, params PanelCluster[] panels)
            => new DiagramLayoutEngine().Build(new DiagramLayoutRequest(Scene(panels), settings,
                new List<PaperSizeConfig>(), new List<CustomSymbolDefinition>(), width, 700));

        private static DiagramScene Scene(params PanelCluster[] panels)
            => new DiagramScene(Levels(), panels, new List<DiagramOverlay>());

        private static List<LevelAnchor> Levels() => new List<LevelAnchor>
        {
            new LevelAnchor("L1", 0, true, true, false, "L1", null),
            new LevelAnchor("L2", 10, true, true, true, "L2", "L1"),
            new LevelAnchor("Roof", 20, true, true, true, "Roof", "L2"),
        };

        private static PanelCluster Panel(string name, double elevation, params LoopCluster[] loops)
            => new PanelCluster(name, elevation, loops.Length, loops);

        /// <summary>A loop with devices of one kind that do not say where they are.</summary>
        private static LoopCluster LoopOn(string panel, double elevation, bool flipped, int devices = 6, int number = 1)
            => new LoopCluster("Loop " + number, panel + "::Loop " + number, flipped, 2, 0, null,
                new[] { new DeviceRow(elevation, devices, new[] { ("Detector", devices) }) },
                Enumerable.Range(1, devices).Select(i => new DeviceSlot(i.ToString(), "Detector", null)).ToArray());

        private static LoopCluster Loop(string panel, int number, bool flipped, DeviceSlot[] devices, int rows = 0)
            => new LoopCluster("Loop " + number, panel + "::Loop " + number, flipped, Math.Max(2, rows), number, null,
                devices.GroupBy(device => device.ElevationFeet.Value)
                    .Select(group => new DeviceRow(group.Key, group.Count(), new[] { ("Detector", group.Count()) })).ToArray(),
                devices, hasOwnWireCount: rows > 0);

        /// <summary>Devices that take turns between two kinds, so that none of them hides behind dots.</summary>
        private static DeviceSlot[] Devices(int count, Func<int, double> elevation, bool canShorten = true)
            => Enumerable.Range(0, count).Select(i => new DeviceSlot((i + 1).ToString(), i % 2 == 0 ? "Smoke" : "Heat", null,
                elevation(i), canShorten)).ToArray();

        private static DiagramRect BoxOf(DiagramLayoutSnapshot snapshot, string panel)
            => snapshot.HitRegions.Single(item => item.ActionKey == "panel::" + panel).Bounds;

        /// <summary>About the place a text on the panel takes.</summary>
        private static DiagramRect Around(DiagramTextPrimitive text)
        {
            double length = text.Text.Length * text.FontSize * .5;
            if (text.FitWidth > 0) length = Math.Min(length, text.FitWidth);
            double from = text.Align == DiagramTextAlign.Start ? 0 : text.Align == DiagramTextAlign.End ? -length : -length / 2;
            double half = text.FontSize / 2;
            return text.Rotation == 0
                ? new DiagramRect(text.Position.X + from, text.Position.Y - half, length, 2 * half)
                : new DiagramRect(text.Position.X - half, text.Position.Y - from - length, 2 * half, length);
        }

        private static List<string> DevicesOf(DiagramLayoutSnapshot snapshot, string loop)
            => snapshot.GetLayer(DiagramLayerId.Entities).OfType<DiagramEllipsePrimitive>()
                .Where(item => item.Id.StartsWith("device:" + loop)).Select(item => item.Id).ToList();

        private static double YOfDevice(DiagramLayoutSnapshot snapshot, string loop, int device)
        {
            DiagramRect bounds = snapshot.GetLayer(DiagramLayerId.Entities).OfType<DiagramEllipsePrimitive>()
                .Single(item => item.Id == "device:" + loop + ":" + device).Bounds;
            return bounds.Y + bounds.Height / 2;
        }

        private static string[] FloorNames(DiagramLayoutSnapshot snapshot)
            => snapshot.GetLayer(DiagramLayerId.Entities).OfType<DiagramTextPrimitive>()
                .Where(text => text.Id.StartsWith("floor:name:")).Select(text => text.Text).ToArray();

        private static List<DiagramPoint> PointsOf(DiagramLayoutSnapshot snapshot, string loop)
            => snapshot.GetLayer(DiagramLayerId.Wires).OfType<DiagramPolylinePrimitive>()
                .Where(wire => wire.TargetKey == loop).SelectMany(wire => wire.Points).ToList();

        /// <summary>The straight parts of a loop's wire, each as the rectangle it fills.</summary>
        private static List<DiagramRect> WiresOf(DiagramLayoutSnapshot snapshot, string loop)
            => snapshot.GetLayer(DiagramLayerId.Wires).OfType<DiagramPolylinePrimitive>()
                .Where(wire => wire.TargetKey == loop)
                .SelectMany(wire => wire.Points.Skip(1).Zip(wire.Points, (to, from) => new DiagramRect(
                    Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), Math.Abs(from.X - to.X), Math.Abs(from.Y - to.Y))))
                .ToList();

        private static bool Crosses(DiagramRect one, DiagramRect other)
            => one.X < other.Right - 0.01 && other.X < one.Right - 0.01
                && one.Y < other.Bottom + 0.01 && other.Y < one.Bottom + 0.01
                || one.X < other.Right + 0.01 && other.X < one.Right + 0.01
                && one.Y < other.Bottom - 0.01 && other.Y < one.Bottom - 0.01;

        private static DiagramLayoutRequest CreateRequest()
        {
            var levels = new List<LevelAnchor>
            {
                new LevelAnchor("L1", 0, true, true, false, "L1", null),
                new LevelAnchor("L2", 10, true, true, true, "L2", "L1")
            };
            var rows = new[] { new DeviceRow(0, 3, new[] { ("Detector", 3) }) };
            var devices = new[]
            {
                new DeviceSlot("1", "Detector", null),
                new DeviceSlot("2", "Detector", null),
                new DeviceSlot("3", "Detector", null)
            };
            var loops = new[]
            {
                new LoopCluster("Loop 1", "Panel A::Loop 1", true, 2, 1, "#E53935", rows, devices),
                new LoopCluster("Loop 2", "Panel A::Loop 2", true, 2, 0, null, rows, devices),
                new LoopCluster("Loop 3", "Panel A::Loop 3", false, 2, 0, null, rows, devices)
            };
            var panels = new[] { new PanelCluster("Panel A", 0, 3, loops) };
            var overlays = new[]
            {
                new DiagramOverlay(OverlayKind.Warning, "Panel A::Loop 1", "Check loop",
                    2, Severity.Warning, 42)
            };
            var scene = new DiagramScene(levels, panels, overlays);
            var paper = new PaperSizeConfig
            {
                Id = "a4",
                Name = "A4",
                WidthMm = 297,
                HeightMm = 210,
                MarginLeftMm = 10,
                MarginTopMm = 10,
                MarginRightMm = 10,
                MarginBottomMm = 10
            };
            var settings = new DiagramCanvasSettings
            {
                SelectedPaperSizeId = "a4",
                WireSpacingPx = 13,
                DeviceSpacingPx = 20,
                ShowWarnings = true,
                ShowAddressLabels = true,
                ShowRepetitions = true
            };
            return new DiagramLayoutRequest(scene, settings,
                new[] { paper }, Array.Empty<CustomSymbolDefinition>(), 1200, 800);
        }

        private static void RunSta(Action action)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }
}
