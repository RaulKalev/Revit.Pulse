using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Pulse.Core.Modules;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Settings;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;

namespace Pulse.Modules.FireAlarm.Metrics
{
    /// <summary>
    /// Builds a structured English prompt describing the current fire alarm system
    /// configuration.  The prompt can be pasted into an AI assistant for compliance
    /// review or optimisation advice.
    ///
    /// No AI API is called — this is prompt-export only.
    /// </summary>
    public static class SystemCheckPromptBuilder
    {
        /// <summary>
        /// Generate the prompt for the full system (all panels and loops).
        /// </summary>
        public static string Build(
            ModuleData data,
            TopologyAssignmentsStore assignments,
            DeviceConfigStore deviceStore)
        {
            if (data == null) return string.Empty;
            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return string.Empty;
            SystemAnalysisSnapshot analysis = data.Analysis;

            var sb = new StringBuilder();

            sb.AppendLine("You are a fire alarm system design reviewer.");
            sb.AppendLine("Analyze the following system configuration for compliance, capacity, and design quality.");
            sb.AppendLine();

            int totalDevices = fa.Devices.Count;
            int totalErrors  = data.ErrorCount;
            int totalWarnings = data.WarningCount;

            sb.AppendLine($"System Summary:");
            sb.AppendLine($"- Total devices: {totalDevices}");
            sb.AppendLine($"- Panels: {fa.Panels.Count}");
            sb.AppendLine($"- Loops: {fa.Loops.Count}");
            sb.AppendLine($"- Rule violations: {totalErrors} errors, {totalWarnings} warnings");
            sb.AppendLine();

            foreach (var panel in fa.Panels)
            {
                sb.AppendLine($"Panel: {panel.DisplayName}");
                sb.AppendLine($"  Total Loops: {panel.Loops.Count}");

                // Panel config
                if (assignments.PanelAssignments.TryGetValue(panel.DisplayName, out string panelConfigName)
                    && !string.IsNullOrEmpty(panelConfigName))
                {
                    sb.AppendLine($"  Assigned Config: {panelConfigName}");
                    var cfg = deviceStore.ControlPanels.FirstOrDefault(c => c.Name == panelConfigName);
                    if (cfg != null)
                    {
                        CapacityMetrics sharedCapacity = null;
                        analysis?.CapacityByEntityId.TryGetValue(
                            panel.EntityId,
                            out sharedCapacity);
                        int loopCount = Math.Max(panel.Loops.Count, 1);
                        int addrMax = sharedCapacity?.AddressesMax
                            ?? (cfg.MaxAddresses > 0
                                ? cfg.MaxAddresses
                                : cfg.AddressesPerLoop * loopCount);
                        double maMax = sharedCapacity?.MaMax ?? cfg.MaxMaPerLoop * loopCount;
                        int addrUsed = sharedCapacity?.AddressesUsed
                            ?? panel.Loops.Sum(l => l.Devices.Count);
                        double maUsed = sharedCapacity?.MaUsed
                            ?? panel.Loops.Sum(l => l.Devices.Sum(d => d.CurrentDraw ?? 0));

                        sb.AppendLine($"  Addresses: {addrUsed} / {addrMax} ({(addrMax > 0 ? Math.Round((double)addrUsed / addrMax * 100) : 0)}%)");
                        sb.AppendLine($"  mA load:   {Math.Round(maUsed)} / {Math.Round(maMax)} mA ({(maMax > 0 ? Math.Round(maUsed / maMax * 100) : 0)}%)");

                        // Battery / PSU
                        BatteryMetrics batMetrics;
                        if (analysis == null
                            || !analysis.BatteryByPanelId.TryGetValue(
                                panel.EntityId,
                                out batMetrics))
                        {
                            batMetrics = SystemMetricsCalculator.ComputePanelBatteryMetrics(
                                panel, fa, cfg);
                        }
                        if (batMetrics != null)
                        {
                            sb.AppendLine($"  Battery ({batMetrics.StandardSummary}):");
                            sb.AppendLine($"    Standby load:    {batMetrics.StandbyCurrentSummary}");
                            sb.AppendLine($"    Alarm load:      {batMetrics.AlarmCurrentSummary}");
                            sb.AppendLine($"    Batteries needed: {batMetrics.CapacitySummary}");
                            if (cfg.PsuOutputCurrentA > 0)
                                sb.AppendLine($"    PSU output:      {batMetrics.PsuSummary} — {batMetrics.PsuStatus}");
                        }
                        else if (cfg.BatteryUnitAh <= 0)
                        {
                            sb.AppendLine($"  Battery: unit size not configured in \"{panelConfigName}\"");
                        }
                    }
                }

                sb.AppendLine();

                foreach (var loop in panel.Loops)
                {
                    AppendLoop(sb, loop, assignments, deviceStore, data, panel, analysis);
                }

                // Distribution for this panel
                var panelDevices = panel.Loops.SelectMany(l => l.Devices).ToList();
                if (panelDevices.Count > 0)
                {
                    AppendDistribution(
                        sb,
                        analysis?.GetDistribution(panel.EntityId)
                            ?? SystemMetricsCalculator.ComputeDistribution(panelDevices),
                        "  ");
                }

                sb.AppendLine();
            }

            // Health warnings
            sb.AppendLine("Health Issues:");
            IReadOnlyList<HealthIssueItem> issues = analysis != null
                ? analysis.GetHealth(SystemAnalysisSnapshot.SystemScopeId)
                : SystemMetricsCalculator.ComputeHealthIssues(data);
            bool hasIssues = false;
            foreach (var issue in issues)
            {
                if (issue.Count > 0 || issue.Status != HealthStatus.Ok)
                {
                    hasIssues = true;
                    string mark = issue.IsNote ? "INFO" : issue.Status.ToString().ToUpperInvariant();
                    sb.AppendLine($"  - [{mark}] {issue.Description}: {issue.Count} occurrence(s)");
                }
            }

            // Battery / PSU health issues
            var batteryIssues = analysis == null
                ? SystemMetricsCalculator.ComputeBatteryHealthIssues(data, assignments, deviceStore)
                : new List<HealthIssueItem>();
            foreach (var issue in batteryIssues.Where(i => i.Status != HealthStatus.Ok))
            {
                hasIssues = true;
                sb.AppendLine($"  - [{issue.Status.ToString().ToUpperInvariant()}] {issue.Description}");
            }

            // Loop balance warnings (per panel)
            foreach (var panel in analysis == null ? fa.Panels : new List<Panel>())
            {
                foreach (var issue in SystemMetricsCalculator.ComputeLoopBalanceHealthIssues(
                    panel, assignments, deviceStore))
                {
                    hasIssues = true;
                    sb.AppendLine($"  - [WARNING] {issue.Description}");
                }
            }

            if (!hasIssues) sb.AppendLine("  - No issues detected.");

            sb.AppendLine();
            sb.AppendLine("Please review the above system for:");
            sb.AppendLine("1. Compliance with NFPA 72 / EN 54 standards (or applicable regional standard)");
            sb.AppendLine("2. Capacity headroom adequacy");
            sb.AppendLine("3. Loop balance / device distribution");
            sb.AppendLine("4. Cable length concerns");
            sb.AppendLine("5. Any optimisation recommendations");
            sb.AppendLine("6. Battery standby / alarm duration compliance (EN 54-4 / NFPA 72)");
            sb.AppendLine("7. PSU output current sufficiency under full alarm load");

            return sb.ToString();
        }

        // ─────────────────────────────────────────────────────────────────────

        private static void AppendLoop(
            StringBuilder sb,
            Loop loop,
            TopologyAssignmentsStore assignments,
            DeviceConfigStore deviceStore,
            ModuleData data,
            Panel parentPanel,
            SystemAnalysisSnapshot analysis)
        {
            sb.AppendLine($"  Loop: {loop.DisplayName}");
            sb.AppendLine($"    Devices: {loop.Devices.Count}");

            CapacityMetrics sharedCapacity = null;
            analysis?.CapacityByEntityId.TryGetValue(loop.EntityId, out sharedCapacity);
            if (sharedCapacity != null)
            {
                sb.AppendLine($"    Addresses: {sharedCapacity.AddressesUsed} / {sharedCapacity.AddressesMax} ({Math.Round(sharedCapacity.AddressFraction * 100)}%)");
                sb.AppendLine($"    mA load:   {Math.Round(sharedCapacity.MaUsed)} / {Math.Round(sharedCapacity.MaMax)} mA ({Math.Round(sharedCapacity.MaFraction * 100)}%)");
            }
            else if (assignments.LoopAssignments.TryGetValue(loop.DisplayName, out string loopConfig)
                && !string.IsNullOrEmpty(loopConfig))
            {
                var cfg = deviceStore.LoopModules.FirstOrDefault(m => m.Name == loopConfig);
                if (cfg != null)
                {
                    int    addrUsed = loop.Devices.Count;
                    double maUsed   = loop.Devices.Sum(d => d.CurrentDraw ?? 0);
                    sb.AppendLine($"    Addresses: {addrUsed} / {cfg.AddressesPerLoop} ({(cfg.AddressesPerLoop > 0 ? Math.Round((double)addrUsed / cfg.AddressesPerLoop * 100) : 0)}%)");
                    sb.AppendLine($"    mA load:   {Math.Round(maUsed)} / {cfg.MaxMaPerLoop} mA ({(cfg.MaxMaPerLoop > 0 ? Math.Round(maUsed / cfg.MaxMaPerLoop * 100) : 0)}%)");
                }
            }

            // Cable length
            try
            {
                CablingMetrics sharedCabling;
                if (analysis != null
                    && analysis.CablingByScopeId.TryGetValue(
                        loop.EntityId,
                        out sharedCabling))
                {
                    sb.AppendLine($"    Cable length: {sharedCabling.TotalLengthMetres:F1} m");
                }
                else
                {
                    var cable = CableLengthCalculator.Calculate(loop, parentPanel);
                    sb.AppendLine($"    Cable length: {cable.TotalLengthMetres:F1} m");
                }
            }
            catch { /* skip if routing fails */ }

            // Rule violations on this loop
            var loopIssues = data.RuleResults
                .Where(r => r.EntityId == loop.EntityId
                         || loop.Devices.Any(d => d.EntityId == r.EntityId))
                .ToList();

            int dupes  = loopIssues.Count(r => r.RuleName == "DuplicateAddress");
            int noAddr = loopIssues.Count(r => r.RuleName == "MissingAddress");
            if (dupes > 0)  sb.AppendLine($"    Duplicate addresses: {dupes}");
            if (noAddr > 0) sb.AppendLine($"    Devices without address: {noAddr}");

            // Wire type
            string key = $"{parentPanel.DisplayName}::{loop.DisplayName}";
            if (assignments.LoopWireAssignments.TryGetValue(key, out string wire)
                && !string.IsNullOrEmpty(wire))
            {
                sb.AppendLine($"    Wire type: {wire}");
            }

            // Distribution for this loop
            AppendDistribution(
                sb,
                analysis?.GetDistribution(loop.EntityId)
                    ?? SystemMetricsCalculator.ComputeDistribution(loop.Devices),
                "    ");

            sb.AppendLine();
        }

        private static void AppendDistribution(StringBuilder sb, IEnumerable<AddressableDevice> devices, string indent)
        {
            var groups = SystemMetricsCalculator.ComputeDistribution(devices);
            AppendDistribution(sb, groups, indent);
        }

        private static void AppendDistribution(
            StringBuilder sb,
            IEnumerable<DistributionGroup> groups,
            string indent)
        {
            var groupList = (groups ?? Enumerable.Empty<DistributionGroup>()).ToList();
            if (groupList.Count == 0) return;
            sb.AppendLine($"{indent}Distribution:");
            foreach (var g in groupList)
                sb.AppendLine($"{indent}  {g.Name}: {g.Count}");
        }
    }
}
