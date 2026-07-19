using Pulse.Core.Modules.Metrics;
using Pulse.Core.Settings;
using Pulse.Modules.FireAlarm;
using Xunit;

namespace Pulse.Core.Tests
{
    public class BatteryMetricsTests
    {
        [Fact]
        public void ComputePsuBatteryMetrics_UsesStandbyAlarmDurationsAndSafetyFactor()
        {
            var builder = new FireAlarmTestDataBuilder();
            var first = builder.AddDevice(elementId: 101);
            first.CurrentDraw = 100;
            first.SetProperty("_CurrentDrawAlarm", "300");
            var second = builder.AddDevice(elementId: 102);
            second.CurrentDraw = 200;
            second.SetProperty("_CurrentDrawAlarm", "500");
            var circuit = builder.AddSubCircuit(900, memberElementIds: new[] { 101, 102 });
            var config = new PsuConfig
            {
                BatteryUnitAh = 7.2,
                VoltageV = 24,
                OutputCurrentA = 1.0,
                RequiredStandbyHours = 24,
                RequiredAlarmMinutes = 30,
                BatterySafetyFactor = 1.25,
            };

            BatteryMetrics result = SystemMetricsCalculator.ComputePsuBatteryMetrics(
                new[] { circuit }, builder.Payload, config);

            Assert.NotNull(result);
            Assert.Equal(300, result.StandbyCurrentMa, 6);
            Assert.Equal(800, result.AlarmCurrentMa, 6);
            Assert.Equal(9.5, result.RequiredCapacityAh, 6);
            Assert.Equal(2, result.RecommendedBatteryCount);
            Assert.Equal(7.0, result.RecommendedBatteryUnitAh, 6);
            Assert.Equal(
                "2× 12V/7.0Ah = 14.0 Ah  (req. 9.50 Ah)",
                result.RecommendedCapacitySummary.Replace(',', '.'));
            Assert.Equal(4, result.FormulaBreakdown.Split('\n').Length);
            Assert.EndsWith("= 9.50 Ah", result.FormulaBreakdown.Replace(',', '.'));
        }

        [Fact]
        public void ComputePsuBatteryMetrics_ReturnsNullWhenBatteryIsNotConfigured()
        {
            var builder = new FireAlarmTestDataBuilder();
            var result = SystemMetricsCalculator.ComputePsuBatteryMetrics(
                new SubCircuit[0], builder.Payload, new PsuConfig { BatteryUnitAh = 0 });

            Assert.Null(result);
        }

        [Fact]
        public void Recommendation_AlwaysUsesAnEvenBatteryCount()
        {
            var metrics = new BatteryMetrics
            {
                StandbyCurrentMa = 5000,
                AlarmCurrentMa = 5000,
                RequiredStandbyHours = 24,
                RequiredAlarmMinutes = 30,
                SafetyFactor = 1.25,
            };

            Assert.True(metrics.RecommendedBatteryCount >= 2);
            Assert.Equal(0, metrics.RecommendedBatteryCount % 2);
            Assert.True(metrics.RecommendedBatteryCount * metrics.RecommendedBatteryUnitAh
                        >= metrics.RequiredCapacityAh);
        }
    }
}
