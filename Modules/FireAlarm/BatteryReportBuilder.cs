using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.SystemModel;

namespace Pulse.Modules.FireAlarm
{
    /// <summary>Precomputed SubCircuit values included in a PSU report.</summary>
    public sealed class BatteryReportCircuit
    {
        public SubCircuit Circuit { get; }
        public BatteryMetrics Metrics { get; }

        public BatteryReportCircuit(SubCircuit circuit, BatteryMetrics metrics)
        {
            Circuit = circuit ?? throw new ArgumentNullException(nameof(circuit));
            Metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        }
    }

    /// <summary>
    /// Builds shareable battery-sizing reports from the same immutable metric
    /// snapshots displayed by the System Metrics dashboard.
    /// </summary>
    public static class BatteryReportBuilder
    {
        public static string BuildPanelReport(
            Panel panel,
            string configName,
            BatteryMetrics metrics,
            DateTime? generatedAt = null)
        {
            if (panel == null) throw new ArgumentNullException(nameof(panel));
            if (metrics == null) throw new ArgumentNullException(nameof(metrics));

            var sb = BeginReport(generatedAt);
            sb.AppendLine("Context: Fire Alarm Control Panel");
            sb.AppendLine($"Name: {panel.DisplayName}");
            sb.AppendLine($"Configuration: {ValueOrDash(configName)}");
            sb.AppendLine($"Supervised loops: {panel.Loops.Count}");
            sb.AppendLine($"Supervised devices: {panel.Loops.Sum(l => l.Devices.Count)}");
            sb.AppendLine();

            AppendInputs(sb, metrics);
            AppendCalculation(sb, metrics);

            sb.AppendLine("Battery recommendation");
            sb.AppendLine($"Configured installation: {metrics.CapacitySummary}");
            sb.AppendLine($"Recommended standard size: {metrics.RecommendedBatterySummary}");
            AppendPsuResult(sb, metrics);
            return sb.ToString();
        }

        public static string BuildPsuReport(
            string psuName,
            IEnumerable<BatteryReportCircuit> circuitReports,
            BatteryMetrics metrics,
            DateTime? generatedAt = null)
        {
            if (metrics == null) throw new ArgumentNullException(nameof(metrics));
            var circuits = (circuitReports ?? Enumerable.Empty<BatteryReportCircuit>()).ToList();

            var sb = BeginReport(generatedAt);
            sb.AppendLine("Context: Ancillary NAC PSU");
            sb.AppendLine($"Name: {ValueOrDash(psuName)}");
            sb.AppendLine($"Assigned SubCircuits: {circuits.Count}");
            sb.AppendLine($"Assigned devices: {circuits.Sum(c => c.Circuit.DeviceElementIds?.Count ?? 0)}");
            sb.AppendLine();

            AppendInputs(sb, metrics);
            AppendCalculation(sb, metrics);

            sb.AppendLine("Battery recommendation");
            sb.AppendLine(metrics.RecommendedCapacitySummary);
            AppendPsuResult(sb, metrics);

            sb.AppendLine();
            sb.AppendLine("Assigned SubCircuits");
            if (circuits.Count == 0)
            {
                sb.AppendLine("— none");
            }
            else
            {
                foreach (var item in circuits.OrderBy(c => c.Circuit.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var circuit = item.Circuit;
                    int deviceCount = circuit.DeviceElementIds?.Count ?? 0;
                    sb.AppendLine(
                        $"- {ValueOrDash(circuit.Name)}: {deviceCount} device(s), " +
                        $"wire {ValueOrDash(circuit.WireTypeKey)}, " +
                        $"standby {item.Metrics.StandbyCurrentMa:F0} mA, " +
                        $"alarm {item.Metrics.AlarmCurrentMa:F0} mA");
                }
            }

            return sb.ToString();
        }

        private static StringBuilder BeginReport(DateTime? generatedAt)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Pulse — Battery / PSU Report");
            sb.AppendLine($"Generated: {(generatedAt ?? DateTime.Now):yyyy-MM-dd HH:mm}");
            sb.AppendLine();
            return sb;
        }

        private static void AppendInputs(StringBuilder sb, BatteryMetrics metrics)
        {
            sb.AppendLine("Inputs");
            sb.AppendLine($"Standby current (Is): {metrics.StandbyCurrentMa:F0} mA");
            sb.AppendLine($"Alarm current (Ia): {metrics.AlarmCurrentMa:F0} mA");
            sb.AppendLine($"Standby duration (ts): {metrics.RequiredStandbyHours:F0} h");
            sb.AppendLine($"Alarm duration (ta): {metrics.RequiredAlarmMinutes:F0} min");
            sb.AppendLine($"Safety factor (f): {metrics.SafetyFactor:F2}");
            sb.AppendLine($"Configured battery unit: {metrics.BatteryUnitAh:F1} Ah");
            sb.AppendLine($"Rated PSU output: {(metrics.OutputCurrentA > 0 ? metrics.OutputCurrentA.ToString("F2") + " A" : "—")}");
            sb.AppendLine();
        }

        private static void AppendCalculation(StringBuilder sb, BatteryMetrics metrics)
        {
            sb.AppendLine("Capacity calculation");
            sb.AppendLine(metrics.FormulaBreakdown);
            sb.AppendLine();
        }

        private static void AppendPsuResult(StringBuilder sb, BatteryMetrics metrics)
        {
            sb.AppendLine($"PSU output check: {(string.IsNullOrEmpty(metrics.PsuSummary) ? "— not configured" : metrics.PsuSummary)}");
            sb.AppendLine($"PSU status: {metrics.PsuStatus}");
        }

        private static string ValueOrDash(string value)
            => string.IsNullOrWhiteSpace(value) ? "—" : value;
    }
}
