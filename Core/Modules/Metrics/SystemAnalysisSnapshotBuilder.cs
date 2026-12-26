using System;
using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Graph;
using Pulse.Core.Rules;
using Pulse.Core.Settings;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Pulse.Modules.Lighting;
using Newtonsoft.Json;

namespace Pulse.Core.Modules.Metrics
{
    /// <summary>
    /// Orchestrates existing calculator formulas once, then indexes their results for consumers.
    /// This builder is Revit-free and safe to execute in the refresh worker stage.
    /// </summary>
    public static class SystemAnalysisSnapshotBuilder
    {
        public const string AllSubCircuitsScopeId = "$subcircuits";

        public static SystemAnalysisSnapshot Build(
            ModuleData data,
            TopologyAssignmentsStore assignments,
            ConfigurationSnapshot configuration,
            SystemAnalysisKey key)
        {
            return BuildCore(data, assignments, configuration, key, null);
        }

        /// <summary>
        /// Rebuilds assignment-dependent capacity, battery, health, voltage-drop, and overlays
        /// while retaining distribution, cabling, and entity indexes from the data revision.
        /// </summary>
        public static SystemAnalysisSnapshot RebuildForAssignments(
            SystemAnalysisSnapshot previous,
            ModuleData data,
            TopologyAssignmentsStore assignments,
            ConfigurationSnapshot configuration,
            SystemAnalysisKey key)
        {
            return BuildCore(data, assignments, configuration, key, previous);
        }

        /// <summary>
        /// Recomputes only SubCircuit wire/voltage-drop projections. Capacity, battery,
        /// distribution, cabling geometry, rule-derived overlays, and indexes are retained.
        /// </summary>
        public static SystemAnalysisSnapshot RebuildForWireSelection(
            SystemAnalysisSnapshot previous,
            ModuleData data,
            TopologyAssignmentsStore assignments,
            ConfigurationSnapshot configuration,
            SystemAnalysisKey key)
        {
            if (previous == null)
                return Build(data, assignments, configuration, key);

            var voltageDrop = NewStringDictionary<SubCircuitVoltageDropResult>();
            var voltageIssues = new List<HealthIssueItem>();
            foreach (SubCircuitVoltageDropResult result in
                SystemMetricsCalculator.ComputeSubCircuitVoltageDropResults(
                    data,
                    GetCurrentSubCircuits(data, assignments),
                    configuration.DeviceConfig))
            {
                voltageDrop[result.SubCircuitId] = result;
                voltageIssues.AddRange(result.Issues);
            }
            foreach (HealthIssueItem issue in voltageIssues) FindingCatalogue.Explain(issue);

            var health = NewStringDictionary<IReadOnlyList<HealthIssueItem>>();
            foreach (KeyValuePair<string, IReadOnlyList<HealthIssueItem>> slice in
                previous.HealthByScopeId)
            {
                var retained = slice.Value.Where(issue =>
                    !string.Equals(issue.RuleName, "SubCircuitVDropLimit", StringComparison.Ordinal)
                    && !string.Equals(issue.RuleName, "SubCircuitLowVoltage", StringComparison.Ordinal))
                    .ToList();
                if (slice.Key == SystemAnalysisSnapshot.SystemScopeId
                    || previous.PanelsById.ContainsKey(slice.Key))
                {
                    retained.AddRange(voltageIssues);
                }
                health[slice.Key] = ReadOnly(retained);
            }
            health[AllSubCircuitsScopeId] = ReadOnly(voltageIssues);
            foreach (SubCircuitVoltageDropResult result in voltageDrop.Values)
                health["subcircuit::" + result.SubCircuitId] = result.Issues;

            return new SystemAnalysisSnapshot(
                key,
                Copy(previous.CapacityByEntityId),
                Copy(previous.BatteryByPanelId),
                Copy(previous.BatteryByPsuName),
                CopyDictionary(previous.BatteryByPsuHostElementId),
                Copy(previous.BatteryBySubCircuitId),
                health,
                Copy(previous.DistributionByScopeId),
                Copy(previous.CablingByScopeId),
                CopyDictionary(previous.RoutedLengthMetresByKey),
                voltageDrop,
                previous.Overlays.ToList(),
                Copy(previous.PanelsById),
                Copy(previous.LoopsById),
                Copy(previous.DevicesById),
                CopyDictionary(previous.EntityIdByRevitElementId),
                Copy(previous.ParentByChildId),
                Copy(previous.NodesById));
        }

        /// <summary>
        /// Rebuilds routing and voltage-drop projections against a newly extracted data DTO,
        /// retaining battery, capacity, rule health, distribution, and formula results that do
        /// not depend on routed model lines.
        /// </summary>
        public static SystemAnalysisSnapshot RebuildForRouting(
            SystemAnalysisSnapshot previous,
            ModuleData data,
            TopologyAssignmentsStore assignments,
            ConfigurationSnapshot configuration,
            SystemAnalysisKey key)
        {
            if (previous == null)
                return Build(data, assignments, configuration, key);

            SystemAnalysisSnapshot wire = RebuildForWireSelection(
                previous, data, assignments, configuration, key);
            var panels = NewStringDictionary<Panel>();
            var loops = NewStringDictionary<Loop>();
            var devices = NewStringDictionary<AddressableDevice>();
            var nodes = NewStringDictionary<Node>();
            var parents = NewStringDictionary<string>();
            var revitIndex = new Dictionary<long, string>();

            foreach (Node node in data.Nodes)
            {
                nodes[node.Id] = node;
                if (node.RevitElementId.HasValue)
                    revitIndex[node.RevitElementId.Value] = node.Id;
            }
            foreach (Core.Graph.Edge edge in data.Edges)
            {
                if (!parents.ContainsKey(edge.TargetId))
                    parents[edge.TargetId] = edge.SourceId;
            }

            FireAlarmPayload fireAlarm = data.GetPayload<FireAlarmPayload>();
            if (fireAlarm != null)
            {
                foreach (Panel panel in fireAlarm.Panels)
                {
                    panels[panel.EntityId] = panel;
                    if (panel.RevitElementId.HasValue)
                        revitIndex[panel.RevitElementId.Value] = panel.EntityId;
                }
                foreach (Loop loop in fireAlarm.Loops)
                {
                    loops[loop.EntityId] = loop;
                    if (loop.RevitElementId.HasValue)
                        revitIndex[loop.RevitElementId.Value] = loop.EntityId;
                }
                foreach (AddressableDevice device in fireAlarm.Devices)
                {
                    devices[device.EntityId] = device;
                    if (device.RevitElementId.HasValue)
                        revitIndex[device.RevitElementId.Value] = device.EntityId;
                }
            }

            return new SystemAnalysisSnapshot(
                key,
                Copy(previous.CapacityByEntityId),
                Copy(previous.BatteryByPanelId),
                Copy(previous.BatteryByPsuName),
                CopyDictionary(previous.BatteryByPsuHostElementId),
                Copy(previous.BatteryBySubCircuitId),
                Copy(wire.HealthByScopeId),
                Copy(previous.DistributionByScopeId),
                Copy(previous.CablingByScopeId),
                new Dictionary<string, double>(data.RoutedWireLengths, StringComparer.Ordinal),
                Copy(wire.VoltageDropBySubCircuitId),
                previous.Overlays.ToList(),
                panels,
                loops,
                devices,
                revitIndex,
                parents,
                nodes);
        }

        private static SystemAnalysisSnapshot BuildCore(
            ModuleData data,
            TopologyAssignmentsStore assignments,
            ConfigurationSnapshot configuration,
            SystemAnalysisKey key,
            SystemAnalysisSnapshot reusableStatic)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            assignments = assignments ?? new TopologyAssignmentsStore();
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));
            if (key == null) throw new ArgumentNullException(nameof(key));

            var capacity = NewStringDictionary<CapacityMetrics>();
            var panelBattery = NewStringDictionary<BatteryMetrics>();
            var psuBattery = NewStringDictionary<BatteryMetrics>();
            var psuHostBattery = new Dictionary<long, BatteryMetrics>();
            var subCircuitBattery = NewStringDictionary<BatteryMetrics>();
            var health = NewStringDictionary<IReadOnlyList<HealthIssueItem>>();
            var distribution = reusableStatic == null
                ? NewStringDictionary<IReadOnlyList<DistributionGroup>>()
                : Copy(reusableStatic.DistributionByScopeId);
            var cabling = reusableStatic == null
                ? NewStringDictionary<CablingMetrics>()
                : Copy(reusableStatic.CablingByScopeId);
            var voltageDrop = NewStringDictionary<SubCircuitVoltageDropResult>();
            var panels = reusableStatic == null
                ? NewStringDictionary<Panel>()
                : Copy(reusableStatic.PanelsById);
            var loops = reusableStatic == null
                ? NewStringDictionary<Loop>()
                : Copy(reusableStatic.LoopsById);
            var devices = reusableStatic == null
                ? NewStringDictionary<AddressableDevice>()
                : Copy(reusableStatic.DevicesById);
            var nodes = reusableStatic == null
                ? NewStringDictionary<Node>()
                : Copy(reusableStatic.NodesById);
            var revitIndex = reusableStatic == null
                ? new Dictionary<long, string>()
                : CopyDictionary(reusableStatic.EntityIdByRevitElementId);
            var parents = reusableStatic == null
                ? NewStringDictionary<string>()
                : Copy(reusableStatic.ParentByChildId);

            if (reusableStatic == null)
            {
                foreach (Node node in data.Nodes)
                {
                    nodes[node.Id] = node;
                    if (node.RevitElementId.HasValue)
                        revitIndex[node.RevitElementId.Value] = node.Id;
                }
                foreach (Core.Graph.Edge edge in data.Edges)
                {
                    if (!parents.ContainsKey(edge.TargetId))
                        parents[edge.TargetId] = edge.SourceId;
                }
            }

            FireAlarmPayload fireAlarm = data.GetPayload<FireAlarmPayload>();
            if (fireAlarm != null)
            {
                BuildFireAlarm(
                    data,
                    fireAlarm,
                    assignments,
                    configuration,
                    capacity,
                    panelBattery,
                    psuBattery,
                    psuHostBattery,
                    subCircuitBattery,
                    health,
                    distribution,
                    cabling,
                    voltageDrop,
                    panels,
                    loops,
                    devices,
                    revitIndex,
                    reusableStatic == null);
            }

            LightingPayload lighting = data.GetPayload<LightingPayload>();
            if (lighting != null)
                BuildLighting(data, lighting, health, distribution, panels, loops, devices, revitIndex);

            List<AnalysisOverlay> overlays = BuildOverlays(
                data,
                fireAlarm,
                capacity,
                health,
                nodes,
                parents);

            // After the overlays: the diagram of a lighting system does not mark full lines
            if (lighting != null)
                foreach (Loop line in lighting.Lines)
                    capacity[line.EntityId] = SystemMetricsCalculator.ComputeForLine(line);

            return new SystemAnalysisSnapshot(
                key,
                capacity,
                panelBattery,
                psuBattery,
                psuHostBattery,
                subCircuitBattery,
                health,
                distribution,
                cabling,
                new Dictionary<string, double>(
                    data.RoutedWireLengths,
                    StringComparer.Ordinal),
                voltageDrop,
                overlays,
                panels,
                loops,
                devices,
                revitIndex,
                parents,
                nodes);
        }

        /// <summary>Checks and device types of a lighting system, as a whole and per controller and line.</summary>
        private static void BuildLighting(
            ModuleData data,
            LightingPayload lighting,
            IDictionary<string, IReadOnlyList<HealthIssueItem>> health,
            IDictionary<string, IReadOnlyList<DistributionGroup>> distribution,
            IDictionary<string, Panel> panels,
            IDictionary<string, Loop> loops,
            IDictionary<string, AddressableDevice> devices,
            IDictionary<long, string> revitIndex)
        {
            foreach (AddressableDevice device in lighting.Devices)
            {
                devices[device.EntityId] = device;
                if (device.RevitElementId.HasValue) revitIndex[device.RevitElementId.Value] = device.EntityId;
            }

            var subjects = new HealthSubjectIndex(data);
            health[SystemAnalysisSnapshot.SystemScopeId] = ReadOnly(
                SystemMetricsCalculator.ComputeHealthIssues(data, subjects: subjects));
            distribution[SystemAnalysisSnapshot.SystemScopeId] = ReadOnly(
                SystemMetricsCalculator.ComputeDistribution(lighting.Devices));

            foreach (Panel controller in lighting.Controllers)
            {
                panels[controller.EntityId] = controller;
                health[controller.EntityId] = ReadOnly(
                    SystemMetricsCalculator.ComputeHealthIssues(data, controller, subjects: subjects));
                distribution[controller.EntityId] = ReadOnly(
                    SystemMetricsCalculator.ComputeDistribution(controller.Loops.SelectMany(line => line.Devices)));
                foreach (Loop line in controller.Loops)
                {
                    loops[line.EntityId] = line;
                    health[line.EntityId] = ReadOnly(
                        SystemMetricsCalculator.ComputeHealthIssues(data, controller, line, subjects));
                    distribution[line.EntityId] = ReadOnly(
                        SystemMetricsCalculator.ComputeDistribution(line.Devices));
                }
            }
        }

        private static List<HealthIssueItem> Explained(List<HealthIssueItem> issues)
        {
            foreach (HealthIssueItem issue in issues) FindingCatalogue.Explain(issue);
            return issues;
        }

        private static void BuildFireAlarm(
            ModuleData data,
            FireAlarmPayload fireAlarm,
            TopologyAssignmentsStore assignments,
            ConfigurationSnapshot configuration,
            IDictionary<string, CapacityMetrics> capacity,
            IDictionary<string, BatteryMetrics> panelBattery,
            IDictionary<string, BatteryMetrics> psuBattery,
            IDictionary<long, BatteryMetrics> psuHostBattery,
            IDictionary<string, BatteryMetrics> subCircuitBattery,
            IDictionary<string, IReadOnlyList<HealthIssueItem>> health,
            IDictionary<string, IReadOnlyList<DistributionGroup>> distribution,
            IDictionary<string, CablingMetrics> cabling,
            IDictionary<string, SubCircuitVoltageDropResult> voltageDrop,
            IDictionary<string, Panel> panels,
            IDictionary<string, Loop> loops,
            IDictionary<string, AddressableDevice> devices,
            IDictionary<long, string> revitIndex,
            bool rebuildStatic)
        {
            DeviceConfigStore deviceStore = configuration.DeviceConfig;
            foreach (Panel panel in fireAlarm.Panels)
            {
                panels[panel.EntityId] = panel;
                if (panel.RevitElementId.HasValue)
                    revitIndex[panel.RevitElementId.Value] = panel.EntityId;

                CapacityMetrics panelCapacity = SystemMetricsCalculator.ComputeForPanel(
                    panel, assignments, deviceStore);
                if (panelCapacity != null) capacity[panel.EntityId] = panelCapacity;

                string configName;
                if (assignments.PanelAssignments.TryGetValue(panel.DisplayName, out configName))
                {
                    ControlPanelConfig panelConfig = deviceStore.ControlPanels?.FirstOrDefault(item =>
                        string.Equals(item.Name, configName, StringComparison.OrdinalIgnoreCase));
                    BatteryMetrics battery = SystemMetricsCalculator.ComputePanelBatteryMetrics(
                        panel, fireAlarm, panelConfig);
                    if (battery != null) panelBattery[panel.EntityId] = battery;
                }

                if (rebuildStatic)
                    cabling[panel.EntityId] = SystemMetricsCalculator.ComputeCabling(panel);

                foreach (Loop loop in panel.Loops)
                {
                    loops[loop.EntityId] = loop;
                    if (loop.RevitElementId.HasValue)
                        revitIndex[loop.RevitElementId.Value] = loop.EntityId;

                    CapacityMetrics loopCapacity = SystemMetricsCalculator.ComputeForLoop(
                        loop, assignments, deviceStore);
                    if (loopCapacity != null) capacity[loop.EntityId] = loopCapacity;
                    if (rebuildStatic)
                    {
                        cabling[loop.EntityId] = SystemMetricsCalculator.ComputeCabling(panel, loop);
                        distribution[loop.EntityId] = ReadOnly(
                            SystemMetricsCalculator.ComputeDistribution(loop.Devices));
                    }

                    foreach (AddressableDevice device in loop.Devices)
                    {
                        devices[device.EntityId] = device;
                        if (device.RevitElementId.HasValue)
                            revitIndex[device.RevitElementId.Value] = device.EntityId;
                    }
                }

                if (rebuildStatic)
                {
                    distribution[panel.EntityId] = ReadOnly(
                        SystemMetricsCalculator.ComputeDistribution(
                            panel.Loops.SelectMany(loop => loop.Devices)));
                }
            }

            foreach (AddressableDevice device in fireAlarm.Devices)
            {
                devices[device.EntityId] = device;
                if (device.RevitElementId.HasValue)
                    revitIndex[device.RevitElementId.Value] = device.EntityId;
            }
            if (rebuildStatic)
            {
                distribution[SystemAnalysisSnapshot.SystemScopeId] = ReadOnly(
                    SystemMetricsCalculator.ComputeDistribution(fireAlarm.Devices));
            }

            List<SubCircuitVoltageDropResult> voltageResults =
                SystemMetricsCalculator.ComputeSubCircuitVoltageDropResults(
                    data, GetCurrentSubCircuits(data, assignments), deviceStore);
            var allVoltageIssues = new List<HealthIssueItem>();
            foreach (SubCircuitVoltageDropResult result in voltageResults)
            {
                voltageDrop[result.SubCircuitId] = result;
                health["subcircuit::" + result.SubCircuitId] = result.Issues;
                allVoltageIssues.AddRange(result.Issues);
            }
            health[AllSubCircuitsScopeId] = ReadOnly(allVoltageIssues);

            BuildPsuBattery(
                fireAlarm,
                assignments,
                configuration,
                psuBattery,
                psuHostBattery,
                subCircuitBattery);

            List<HealthIssueItem> batteryIssues =
                SystemMetricsCalculator.ComputeBatteryHealthIssues(
                    data, assignments, deviceStore);
            foreach (HealthIssueItem issue in batteryIssues.Concat(allVoltageIssues))
                FindingCatalogue.Explain(issue);

            var subjects = new HealthSubjectIndex(data);
            var systemHealth = SystemMetricsCalculator.ComputeHealthIssues(data, subjects: subjects);
            systemHealth.AddRange(SystemMetricsCalculator.ComputeSystemCurrentIssues(
                fireAlarm.Panels, capacity));
            systemHealth.AddRange(batteryIssues);
            systemHealth.AddRange(allVoltageIssues);

            foreach (Panel panel in fireAlarm.Panels)
            {
                var panelHealth = SystemMetricsCalculator.ComputeHealthIssues(
                    data, panel, subjects: subjects);
                CapacityMetrics panelCapacity;
                capacity.TryGetValue(panel.EntityId, out panelCapacity);
                panelHealth.AddRange(
                    Explained(SystemMetricsCalculator.ComputeCapacityHealthIssues(panelCapacity)));
                // Only this panel's own batteries, and those of the NAC power supplies, which belong to no panel
                panelHealth.AddRange(batteryIssues.Where(issue =>
                    issue.EntityId == null || issue.EntityId == panel.EntityId));
                panelHealth.AddRange(allVoltageIssues);
                List<HealthIssueItem> balance =
                    SystemMetricsCalculator.ComputeLoopBalanceHealthIssues(
                        panel, assignments, deviceStore);
                foreach (HealthIssueItem issue in balance) FindingCatalogue.Explain(issue);
                panelHealth.AddRange(balance);
                systemHealth.AddRange(balance);
                health[panel.EntityId] = ReadOnly(panelHealth);

                foreach (Loop loop in panel.Loops)
                {
                    var loopHealth = SystemMetricsCalculator.ComputeHealthIssues(
                        data, panel, loop, subjects);
                    CapacityMetrics loopCapacity;
                    capacity.TryGetValue(loop.EntityId, out loopCapacity);
                    List<HealthIssueItem> loopLimits =
                        Explained(SystemMetricsCalculator.ComputeCapacityHealthIssues(loopCapacity)).ToList();
                    // The rule and the capacity find the same thing. One of them is enough, the one with the numbers
                    if (loopLimits.Any(issue => issue.RuleName == "CapacityAddresses"))
                        loopHealth.RemoveAll(issue => issue.RuleName == "LoopAddressCapacity");
                    loopHealth.AddRange(loopLimits);
                    health[loop.EntityId] = ReadOnly(loopHealth);
                }
            }
            health[SystemAnalysisSnapshot.SystemScopeId] = ReadOnly(systemHealth);
        }

        private static void BuildPsuBattery(
            FireAlarmPayload fireAlarm,
            TopologyAssignmentsStore assignments,
            ConfigurationSnapshot configuration,
            IDictionary<string, BatteryMetrics> psuBattery,
            IDictionary<long, BatteryMetrics> psuHostBattery,
            IDictionary<string, BatteryMetrics> subCircuitBattery)
        {
            FireAlarmDeviceConfig fireAlarmConfig =
                configuration.GetModuleConfig<FireAlarmDeviceConfig>("FireAlarm");
            if (fireAlarmConfig?.PsuUnits == null) return;

            var byName = new Dictionary<string, List<SubCircuit>>(StringComparer.OrdinalIgnoreCase);
            var byHost = new Dictionary<long, List<SubCircuit>>();
            foreach (SubCircuit circuit in fireAlarm.SubCircuits)
            {
                string psuName;
                if (!assignments.SubCircuitPsuAssignments.TryGetValue(circuit.Id, out psuName)
                    || string.IsNullOrEmpty(psuName))
                {
                    continue;
                }

                List<SubCircuit> named;
                if (!byName.TryGetValue(psuName, out named))
                    byName[psuName] = named = new List<SubCircuit>();
                named.Add(circuit);

                List<SubCircuit> hosted;
                if (!byHost.TryGetValue(circuit.HostElementId, out hosted))
                    byHost[circuit.HostElementId] = hosted = new List<SubCircuit>();
                hosted.Add(circuit);

                PsuConfig config = fireAlarmConfig.PsuUnits.FirstOrDefault(item =>
                    string.Equals(item.Name, psuName, StringComparison.OrdinalIgnoreCase));
                BatteryMetrics circuitMetrics = SystemMetricsCalculator.ComputePsuBatteryMetrics(
                    new[] { circuit }, fireAlarm, config);
                if (circuitMetrics != null) subCircuitBattery[circuit.Id] = circuitMetrics;
            }

            foreach (KeyValuePair<string, List<SubCircuit>> item in byName)
            {
                PsuConfig config = fireAlarmConfig.PsuUnits.FirstOrDefault(value =>
                    string.Equals(value.Name, item.Key, StringComparison.OrdinalIgnoreCase));
                BatteryMetrics metrics = SystemMetricsCalculator.ComputePsuBatteryMetrics(
                    item.Value, fireAlarm, config);
                if (metrics != null) psuBattery[item.Key] = metrics;
            }

            foreach (KeyValuePair<long, List<SubCircuit>> item in byHost)
            {
                string psuName;
                if (!assignments.SubCircuitPsuAssignments.TryGetValue(
                        item.Value[0].Id, out psuName))
                {
                    continue;
                }
                PsuConfig config = fireAlarmConfig.PsuUnits.FirstOrDefault(value =>
                    string.Equals(value.Name, psuName, StringComparison.OrdinalIgnoreCase));
                BatteryMetrics metrics = SystemMetricsCalculator.ComputePsuBatteryMetrics(
                    item.Value, fireAlarm, config);
                if (metrics != null) psuHostBattery[item.Key] = metrics;
            }
        }

        private static List<AnalysisOverlay> BuildOverlays(
            ModuleData data,
            FireAlarmPayload fireAlarm,
            IReadOnlyDictionary<string, CapacityMetrics> capacity,
            IReadOnlyDictionary<string, IReadOnlyList<HealthIssueItem>> health,
            IReadOnlyDictionary<string, Node> nodes,
            IReadOnlyDictionary<string, string> parents)
        {
            var overlays = new List<AnalysisOverlay>();
            var aggregates = NewStringDictionary<OverlayAggregate>();
            foreach (RuleResult finding in data.RuleResults.Where(
                result => result.Severity >= Severity.Warning))
            {
                var findingTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string startingId in ResolveFindingEntityIds(finding, fireAlarm, nodes))
                {
                    string currentId = startingId;
                    var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    while (!string.IsNullOrEmpty(currentId) && visited.Add(currentId))
                    {
                        Node node;
                        if (!nodes.TryGetValue(currentId, out node)) break;
                        if (node.NodeType == "Panel" || node.NodeType == "Loop")
                        {
                            string targetKey = GetTargetKey(node, nodes, parents);
                            if (!string.IsNullOrEmpty(targetKey)
                                && findingTargets.Add(targetKey))
                            {
                                OverlayAggregate aggregate;
                                if (!aggregates.TryGetValue(targetKey, out aggregate))
                                {
                                    aggregate = new OverlayAggregate
                                    {
                                        TargetKey = targetKey,
                                        EntityId = node.Id,
                                        Severity = finding.Severity,
                                        RevitElementId = finding.ElementId ?? node.RevitElementId
                                    };
                                    aggregates[targetKey] = aggregate;
                                }
                                aggregate.Count++;
                                if (finding.Severity > aggregate.Severity)
                                    aggregate.Severity = finding.Severity;
                                if (!aggregate.RevitElementId.HasValue)
                                    aggregate.RevitElementId = finding.ElementId ?? node.RevitElementId;
                                if (!aggregate.Messages.Contains(finding.Message))
                                    aggregate.Messages.Add(finding.Message);
                            }
                        }
                        parents.TryGetValue(currentId, out currentId);
                    }
                }
            }

            foreach (OverlayAggregate aggregate in aggregates.Values.OrderBy(item => item.TargetKey))
            {
                string message = string.Join("\n", aggregate.Messages.Take(3));
                if (aggregate.Messages.Count > 3)
                    message += "\n+" + (aggregate.Messages.Count - 3) + " more";
                // The same number as on the Checks page and in the list of devices, where it has one
                IReadOnlyList<HealthIssueItem> issues;
                int problems = health.TryGetValue(aggregate.EntityId, out issues) ? issues.Sum(issue => issue.ProblemCount) : 0;
                overlays.Add(new AnalysisOverlay(
                    "Warning",
                    aggregate.TargetKey,
                    message,
                    problems > 0 ? problems : aggregate.Count,
                    aggregate.Severity,
                    aggregate.RevitElementId));
            }

            if (fireAlarm == null) return overlays;
            foreach (Panel panel in fireAlarm.Panels)
            {
                CapacityMetrics metrics;
                if (!capacity.TryGetValue(panel.EntityId, out metrics)) continue;
                double fraction = Math.Max(metrics.AddressFraction, metrics.MaFraction);
                CapacityStatus status = fraction == metrics.AddressFraction
                    ? metrics.AddressStatus
                    : metrics.MaStatus;
                if (status == CapacityStatus.Normal) continue;
                overlays.Add(new AnalysisOverlay(
                    "CapacityGauge",
                    panel.DisplayName,
                    (metrics.MaFraction > metrics.AddressFraction ? "current" : "addresses")
                        + ": " + Math.Round(fraction * 100) + "% utilised",
                    0,
                    status == CapacityStatus.Critical ? Severity.Error : Severity.Warning,
                    panel.RevitElementId,
                    fraction));
            }
            return overlays;
        }

        private static IEnumerable<string> ResolveFindingEntityIds(
            RuleResult finding,
            FireAlarmPayload fireAlarm,
            IReadOnlyDictionary<string, Node> nodes)
        {
            if (!string.IsNullOrEmpty(finding.EntityId) && nodes.ContainsKey(finding.EntityId))
                return new[] { finding.EntityId };
            if (fireAlarm != null && !string.IsNullOrEmpty(finding.EntityId))
            {
                Zone zone = fireAlarm.Zones.FirstOrDefault(item =>
                    string.Equals(item.EntityId, finding.EntityId, StringComparison.OrdinalIgnoreCase));
                if (zone != null) return zone.DeviceIds;
            }
            return nodes.Values.Where(node => node.NodeType == "Panel").Select(node => node.Id).ToList();
        }

        private static string GetTargetKey(
            Node node,
            IReadOnlyDictionary<string, Node> nodes,
            IReadOnlyDictionary<string, string> parents)
        {
            if (node.NodeType == "Panel") return node.Label;
            if (node.NodeType != "Loop") return null;
            string parentId;
            if (!parents.TryGetValue(node.Id, out parentId)) return node.Label;
            Node parent;
            return nodes.TryGetValue(parentId, out parent)
                ? parent.Label + "::" + node.Label
                : node.Label;
        }

        private static Dictionary<string, TValue> NewStringDictionary<TValue>()
        {
            return new Dictionary<string, TValue>(StringComparer.OrdinalIgnoreCase);
        }

        private static IEnumerable<SubCircuit> GetCurrentSubCircuits(
            ModuleData data,
            TopologyAssignmentsStore assignments)
        {
            string json;
            if (assignments?.ModuleBlobs != null
                && assignments.ModuleBlobs.TryGetValue(
                    FireAlarmSubCircuitService.BlobKey,
                    out json)
                && !string.IsNullOrEmpty(json))
            {
                try
                {
                    Dictionary<string, SubCircuit> values =
                        JsonConvert.DeserializeObject<Dictionary<string, SubCircuit>>(json);
                    if (values != null) return values.Values.Where(value => value != null).ToList();
                }
                catch (JsonException)
                {
                    // Fall back to the last complete data snapshot.
                }
            }
            return data?.GetPayload<FireAlarmPayload>()?.SubCircuits
                ?? Enumerable.Empty<SubCircuit>();
        }

        private static Dictionary<string, TValue> Copy<TValue>(
            IReadOnlyDictionary<string, TValue> source)
        {
            var result = NewStringDictionary<TValue>();
            if (source == null) return result;
            foreach (KeyValuePair<string, TValue> item in source)
                result[item.Key] = item.Value;
            return result;
        }

        private static Dictionary<TKey, TValue> CopyDictionary<TKey, TValue>(
            IReadOnlyDictionary<TKey, TValue> source)
        {
            var result = new Dictionary<TKey, TValue>();
            if (source == null) return result;
            foreach (KeyValuePair<TKey, TValue> item in source)
                result[item.Key] = item.Value;
            return result;
        }

        private static IReadOnlyList<T> ReadOnly<T>(IEnumerable<T> values)
        {
            return (values ?? Enumerable.Empty<T>()).ToList().AsReadOnly();
        }

        private sealed class OverlayAggregate
        {
            public string TargetKey { get; set; }
            public string EntityId { get; set; }
            public int Count { get; set; }
            public Severity Severity { get; set; }
            public long? RevitElementId { get; set; }
            public List<string> Messages { get; } = new List<string>();
        }
    }
}
