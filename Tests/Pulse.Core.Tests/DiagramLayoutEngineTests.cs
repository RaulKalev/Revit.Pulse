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

            AssertLoopDirection(snapshot, "Panel A::Loop 1", right: true);
            AssertLoopDirection(snapshot, "Panel A::Loop 3", right: false);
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

        private static void AssertLoopDirection(
            DiagramLayoutSnapshot snapshot, string loopKey, bool right)
        {
            List<DiagramLinePrimitive> lines = snapshot.GetLayer(DiagramLayerId.Wires)
                .OfType<DiagramLinePrimitive>()
                .Where(item => item.TargetKey == loopKey)
                .ToList();
            DiagramLinePrimitive spine = lines
                .Where(item => Math.Abs(item.Start.X - item.End.X) < .001)
                .OrderByDescending(item => Math.Abs(item.Start.Y - item.End.Y))
                .First();
            List<DiagramLinePrimitive> horizontal = lines
                .Where(item => Math.Abs(item.Start.Y - item.End.Y) < .001)
                .ToList();
            if (right)
                Assert.Contains(horizontal, item => item.End.X > spine.Start.X + 1);
            else
                Assert.Contains(horizontal, item => item.Start.X < spine.Start.X - 1);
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
