using System;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Xunit;

namespace Pulse.Core.Tests
{
    public class BatteryReportBuilderTests
    {
        [Fact]
        public void PanelReport_UsesExactMetricSummaries()
        {
            var panel = new Panel("panel-1", "FACP-1");
            panel.Loops.Add(new Loop("loop-1", "1"));
            var metrics = CreateMetrics();

            string report = BatteryReportBuilder.BuildPanelReport(
                panel,
                "Panel Config A",
                metrics,
                new DateTime(2026, 7, 19, 12, 30, 0));

            Assert.Contains("FACP-1", report);
            Assert.Contains("Panel Config A", report);
            Assert.Contains(metrics.CapacitySummary, report);
            Assert.Contains(metrics.RecommendedBatterySummary, report);
            Assert.Contains(metrics.FormulaBreakdown, report);
            Assert.Contains("2026-07-19 12:30", report);
        }

        [Fact]
        public void PsuReport_ListsAssignedSubCircuitsAndExactRecommendation()
        {
            var circuit = new SubCircuit("sc-1", 42, "NAC-01")
            {
                WireTypeKey = "FP200"
            };
            circuit.DeviceElementIds.AddRange(new[] { 100, 101 });
            var metrics = CreateMetrics();
            var circuitMetrics = new BatteryMetrics
            {
                StandbyCurrentMa = 125,
                AlarmCurrentMa = 410,
                BatteryUnitAh = 7.2,
                IsConfigured = true
            };

            string report = BatteryReportBuilder.BuildPsuReport(
                "PSU-A",
                new[] { new BatteryReportCircuit(circuit, circuitMetrics) },
                metrics,
                new DateTime(2026, 7, 19, 12, 30, 0));

            Assert.Contains("PSU-A", report);
            Assert.Contains(
                "NAC-01: 2 device(s), wire FP200, standby 125 mA, alarm 410 mA",
                report);
            Assert.Contains(metrics.RecommendedCapacitySummary, report);
            Assert.Contains(metrics.FormulaBreakdown, report);
        }

        private static BatteryMetrics CreateMetrics()
            => new BatteryMetrics
            {
                StandbyCurrentMa = 250,
                AlarmCurrentMa = 750,
                BatteryUnitAh = 7.2,
                OutputCurrentA = 2.0,
                RequiredStandbyHours = 24,
                RequiredAlarmMinutes = 30,
                SafetyFactor = 1.25,
                IsConfigured = true
            };
    }
}
