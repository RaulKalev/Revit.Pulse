using Pulse.Modules.FireAlarm;
using Xunit;

namespace Pulse.Core.Tests
{
    public class CableLengthCalculatorTests
    {
        [Fact]
        public void Calculate_UsesClosedThreeDimensionalManhattanRoute()
        {
            var builder = new FireAlarmTestDataBuilder();
            var panel = builder.AddPanel();
            panel.LocationX = 0;
            panel.LocationY = 0;
            panel.LocationZ = 0;
            var loop = builder.AddLoop(panel);

            var second = builder.AddDevice(loop, panel, address: "2");
            second.LocationX = 3;
            second.LocationY = 2;
            second.LocationZ = 1;
            var first = builder.AddDevice(loop, panel, address: "1");
            first.LocationX = 1;
            first.LocationY = 2;
            first.LocationZ = 0;

            CableLengthCalculator.LoopCableResult result =
                CableLengthCalculator.Calculate(loop, panel);

            Assert.True(result.PanelOriginAvailable);
            Assert.Equal(2, result.RoutedDeviceCount);
            Assert.Equal(0, result.SkippedDeviceCount);
            Assert.Equal(12 * 0.3048, result.TotalLengthMetres, 6);
        }

        [Fact]
        public void Calculate_SkipsDevicesWithIncompleteCoordinates()
        {
            var builder = new FireAlarmTestDataBuilder();
            var panel = builder.AddPanel();
            panel.LocationX = panel.LocationY = panel.LocationZ = 0;
            var loop = builder.AddLoop(panel);
            var device = builder.AddDevice(loop, panel);
            device.LocationX = 1;
            device.LocationY = 2;

            CableLengthCalculator.LoopCableResult result =
                CableLengthCalculator.Calculate(loop, panel);

            Assert.Equal(0, result.RoutedDeviceCount);
            Assert.Equal(1, result.SkippedDeviceCount);
            Assert.Equal(0, result.TotalLengthMetres, 6);
        }
    }
}
