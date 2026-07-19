using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Pulse.Core.Settings;
using Pulse.Modules.FireAlarm;
using Xunit;

namespace Pulse.Core.Tests
{
    public class ConfigurationSnapshotProviderTests
    {
        [Fact]
        public void RepeatedReads_ReturnSameSnapshotAndLoadEachSourceOnce()
        {
            var source = new FakeSource();
            using (var provider = new ConfigurationSnapshotProvider(source))
            {
                ConfigurationSnapshot first = provider.GetSnapshot();
                ConfigurationSnapshot second = provider.GetSnapshot();

                Assert.Same(first, second);
                Assert.Equal(1, first.Revision);
                Assert.Equal(1, source.DeviceLoads);
                Assert.Equal(1, source.SymbolLoads);
                Assert.Equal(1, source.CanvasLoads);
            }
        }

        [Fact]
        public void SourceSave_InvalidatesExactlyOnceAndReloadsOnlyChangedComponent()
        {
            var source = new FakeSource();
            using (var provider = new ConfigurationSnapshotProvider(source))
            {
                ConfigurationSnapshot first = provider.GetSnapshot();
                int notifications = 0;
                provider.SnapshotChanged += (_, __) => notifications++;

                source.DeviceStore = new DeviceConfigStore();
                source.RaiseChanged(ConfigurationSnapshotKind.DeviceConfig);

                Assert.Equal(2, provider.ConfigurationRevision);
                Assert.Equal(1, notifications);

                ConfigurationSnapshot second = provider.GetSnapshot();
                Assert.Equal(2, second.Revision);
                Assert.NotSame(first, second);
                Assert.NotSame(first.DeviceConfig, second.DeviceConfig);
                Assert.Same(first.CustomSymbols, second.CustomSymbols);
                Assert.Same(first.DiagramCanvas, second.DiagramCanvas);
                Assert.Equal(2, source.DeviceLoads);
                Assert.Equal(1, source.SymbolLoads);
                Assert.Equal(1, source.CanvasLoads);
            }
        }

        [Fact]
        public void ExplicitRefresh_DetectsChangedTimestamp()
        {
            var source = new FakeSource();
            using (var provider = new ConfigurationSnapshotProvider(source))
            {
                ConfigurationSnapshot first = provider.GetSnapshot();
                source.DeviceTimestampUtc = source.DeviceTimestampUtc.AddSeconds(1);

                ConfigurationSnapshot second = provider.GetSnapshot(checkForExternalChanges: true);

                Assert.Equal(first.Revision + 1, second.Revision);
                Assert.Equal(2, source.DeviceLoads);
                Assert.Equal(1, source.SymbolLoads);
                Assert.Equal(1, source.CanvasLoads);
            }
        }

        [Fact]
        public void ConcurrentReaders_ObserveOneCompleteSnapshot()
        {
            var source = new FakeSource();
            using (var provider = new ConfigurationSnapshotProvider(source))
            {
                var snapshots = new ConcurrentBag<ConfigurationSnapshot>();
                Parallel.For(0, 32, _ => snapshots.Add(provider.GetSnapshot()));

                ConfigurationSnapshot first = snapshots.First();
                Assert.All(snapshots, snapshot => Assert.Same(first, snapshot));
                Assert.Equal(1, source.DeviceLoads);
                Assert.Equal(1, source.SymbolLoads);
                Assert.Equal(1, source.CanvasLoads);
            }
        }

        [Fact]
        public void ModuleConfig_IsParsedOncePerSnapshotStore()
        {
            var source = new FakeSource();
            source.DeviceStore.ModuleConfigBlobs["FireAlarm"] = "{}";
            using (var provider = new ConfigurationSnapshotProvider(source))
            {
                ConfigurationSnapshot snapshot = provider.GetSnapshot();
                FireAlarmDeviceConfig first = snapshot.GetModuleConfig<FireAlarmDeviceConfig>("FireAlarm");
                FireAlarmDeviceConfig second = snapshot.GetModuleConfig<FireAlarmDeviceConfig>("FireAlarm");

                Assert.Same(first, second);
            }
        }

        [Fact]
        public void InvalidDeviceConfigJson_ReturnsSafeDefaults()
        {
            DeviceConfigStore result = DeviceConfigService.DeserializeOrDefault("{ not-json }");

            Assert.NotNull(result);
            Assert.NotNull(result.ControlPanels);
            Assert.NotNull(result.ModuleConfigBlobs);
        }

        private sealed class FakeSource : IConfigurationSnapshotSource
        {
            public event Action<ConfigurationSnapshotKind> Changed;

            public int DeviceLoads;
            public int SymbolLoads;
            public int CanvasLoads;

            public DeviceConfigStore DeviceStore { get; set; } = new DeviceConfigStore();
            public IReadOnlyList<CustomSymbolDefinition> Symbols { get; set; } =
                new List<CustomSymbolDefinition>();
            public DiagramCanvasSettings Canvas { get; set; } = new DiagramCanvasSettings();

            public DateTime DeviceTimestampUtc { get; set; } = new DateTime(2026, 1, 1);
            public DateTime SymbolsTimestampUtc { get; set; } = new DateTime(2026, 1, 1);
            public DateTime CanvasTimestampUtc { get; set; } = new DateTime(2026, 1, 1);

            public DeviceConfigStore LoadDeviceConfig()
            {
                Interlocked.Increment(ref DeviceLoads);
                return DeviceStore;
            }

            public IReadOnlyList<CustomSymbolDefinition> LoadCustomSymbols()
            {
                Interlocked.Increment(ref SymbolLoads);
                return Symbols;
            }

            public DiagramCanvasSettings LoadDiagramCanvasSettings()
            {
                Interlocked.Increment(ref CanvasLoads);
                return Canvas;
            }

            public DateTime GetDeviceConfigLastWriteTimeUtc() => DeviceTimestampUtc;
            public DateTime GetCustomSymbolsLastWriteTimeUtc() => SymbolsTimestampUtc;
            public DateTime GetDiagramCanvasLastWriteTimeUtc() => CanvasTimestampUtc;

            public void RaiseChanged(ConfigurationSnapshotKind kind)
                => Changed?.Invoke(kind);
        }
    }
}
