using Pulse.Core.Modules.Metrics;
using Pulse.Core.Settings;
using Xunit;

namespace Pulse.Core.Tests
{
    public class CapacityMetricsTests
    {
        [Fact]
        public void ComputeForPanel_UsesMaxAddressesOverride()
        {
            var builder = new FireAlarmTestDataBuilder();
            var panel = builder.AddPanel();
            var firstLoop = builder.AddLoop(panel, "loop-1", "Loop 1");
            var secondLoop = builder.AddLoop(panel, "loop-2", "Loop 2");
            for (int i = 0; i < 4; i++) builder.AddDevice(firstLoop, panel);
            for (int i = 0; i < 3; i++) builder.AddDevice(secondLoop, panel);

            var assignments = new TopologyAssignmentsStore();
            assignments.PanelAssignments[panel.DisplayName] = "Panel Config";
            var configs = new DeviceConfigStore();
            configs.ControlPanels.Add(new ControlPanelConfig
            {
                Name = "Panel Config",
                AddressesPerLoop = 127,
                MaxAddresses = 10,
                MaxMaPerLoop = 100,
            });

            CapacityMetrics result = SystemMetricsCalculator.ComputeForPanel(panel, assignments, configs);

            Assert.NotNull(result);
            Assert.Equal(7, result.AddressesUsed);
            Assert.Equal(10, result.AddressesMax);
            Assert.Equal(CapacityStatus.Warning, result.AddressStatus);
            Assert.Equal(70, result.MaUsed, 6);
            Assert.Equal(200, result.MaMax, 6);
        }

        [Fact]
        public void ComputeForLoop_UsesAssignedLoopModule()
        {
            var builder = new FireAlarmTestDataBuilder();
            var panel = builder.AddPanel();
            var loop = builder.AddLoop(panel);
            for (int i = 0; i < 9; i++) builder.AddDevice(loop, panel);

            var assignments = new TopologyAssignmentsStore();
            assignments.LoopAssignments[loop.DisplayName] = "Loop Card";
            var configs = new DeviceConfigStore();
            configs.LoopModules.Add(new LoopModuleConfig
            {
                Name = "Loop Card",
                AddressesPerLoop = 10,
                MaxMaPerLoop = 100,
            });

            CapacityMetrics result = SystemMetricsCalculator.ComputeForLoop(loop, assignments, configs);

            Assert.NotNull(result);
            Assert.Equal(9, result.AddressesUsed);
            Assert.Equal(CapacityStatus.Critical, result.AddressStatus);
            Assert.Equal(90, result.MaUsed, 6);
            Assert.Equal(CapacityStatus.Critical, result.MaStatus);
        }

        [Theory]
        [InlineData(69, CapacityStatus.Normal)]
        [InlineData(70, CapacityStatus.Warning)]
        [InlineData(84, CapacityStatus.Warning)]
        [InlineData(85, CapacityStatus.Critical)]
        public void StatusTransitions_AreStableAtConfiguredThresholds(
            int used,
            CapacityStatus expected)
        {
            var metrics = new CapacityMetrics
            {
                AddressesUsed = used,
                AddressesMax = 100,
                MaUsed = used,
                MaMax = 100,
            };

            Assert.Equal(expected, metrics.AddressStatus);
            Assert.Equal(expected, metrics.MaStatus);
        }
    }
}
