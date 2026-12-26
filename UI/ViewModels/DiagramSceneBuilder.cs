using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Graph.Canvas;
using Pulse.Core.Modules;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Rules;
using Pulse.Modules.FireAlarm;

namespace Pulse.UI.ViewModels
{
    /// <summary>
    /// Builds a <see cref="DiagramScene"/> snapshot from the current state of a
    /// <see cref="DiagramViewModel"/>.  The resulting scene is a pure-data description
    /// of what the canvas should display — no pixel positions, no WPF types.
    ///
    /// Call <see cref="Build"/> after every data mutation that should be reflected
    /// on the canvas (LoadPanels, flip, wire change, etc.).
    /// </summary>
    public static class DiagramSceneBuilder
    {
        /// <summary>
        /// Create a complete <see cref="DiagramScene"/> from the view-model's current state.
        /// </summary>
        public static DiagramScene Build(DiagramViewModel vm)
        {
            if (vm == null) return DiagramScene.Empty;

            var levels   = BuildLevels(vm);
            var panels   = BuildPanels(vm);
            var overlays = BuildOverlays(vm);

            return new DiagramScene(levels, panels, overlays);
        }

        // ─── Levels ──────────────────────────────────────────────────────

        private static List<LevelAnchor> BuildLevels(DiagramViewModel vm)
        {
            var sorted = vm.Levels.OrderBy(l => l.Elevation).ToList();
            var anchors = new List<LevelAnchor>(sorted.Count);

            for (int i = 0; i < sorted.Count; i++)
            {
                var level     = sorted[i];
                LevelState lineState = vm.GetLineState(level.Name);
                string above  = level.Name;
                string below  = (i > 0) ? sorted[i - 1].Name : null;

                bool lineVis      = lineState == LevelState.Visible;
                bool textAboveVis = vm.GetTextAboveState(level.Name) == LevelState.Visible;
                bool textBelowVis = below != null
                                    && vm.GetTextBelowState(below) == LevelState.Visible;

                anchors.Add(new LevelAnchor(
                    level.Name, level.Elevation,
                    lineVis, textAboveVis, textBelowVis,
                    above, below,
                    includedInLayout: lineState != LevelState.Deleted));
            }

            return anchors;
        }

        // ─── Panels / Loops / Devices ────────────────────────────────────

        private static List<PanelCluster> BuildPanels(DiagramViewModel vm)
        {
            var clusters = new List<PanelCluster>();
            var levels = new Dictionary<string, double>(System.StringComparer.OrdinalIgnoreCase);
            foreach (LevelInfo level in vm.Levels) levels[level.Name] = level.Elevation;

            foreach (var p in vm.Panels)
            {
                var loops = new List<LoopCluster>();
                int naturalIndex = 0;

                foreach (var loop in p.LoopInfos)
                {
                    string key       = p.Name + "::" + loop.Name;
                    bool   flipped   = vm.IsLoopFlipped(p.Name, loop.Name);
                    int    wireCount = vm.GetLoopWireCount(p.Name, loop.Name);
                    int    rank      = vm.GetLoopRank(p.Name, loop.Name, naturalIndex);
                    string wireColor = vm.GetLoopWireColor(p.Name, loop.Name);

                    // A device is on its level wherever that level was moved to
                    var devices = new List<DeviceSlot>(loop.Devices.Count);
                    foreach (DeviceDrawInfo device in loop.Devices)
                    {
                        double? elevation = device.LevelName != null && levels.TryGetValue(device.LevelName, out double level)
                            ? level
                            : device.Elevation;
                        devices.Add(new DeviceSlot(device.Address, device.DeviceType, vm.GetSymbol(device), elevation,
                            DeviceKinds.CanShorten(vm.GetSuggestedSymbol(device))));
                    }
                    var rows = devices
                        .Where(device => device.ElevationFeet.HasValue)
                        .GroupBy(device => device.ElevationFeet.Value)
                        .OrderBy(group => group.Key)
                        .Select(group => new DeviceRow(group.Key, group.Count(), group
                            .GroupBy(device => device.DeviceType, System.StringComparer.OrdinalIgnoreCase)
                            .OrderBy(type => type.Key, System.StringComparer.OrdinalIgnoreCase)
                            .Select(type => (type.Key, type.Count()))
                            .ToList()))
                        .ToList();

                    // The cable's own colour wins. Without one the loop looks as what it is for
                    DeviceDuty duty = vm.GetLoopDuty(p.Name, loop.Name);
                    loops.Add(new LoopCluster(
                        loop.Name, key, flipped,
                        wireCount, rank, wireColor ?? (vm.IsFireAlarm ? LoopLook.ColorOf(duty) : DiagramColors.Ink),
                        rows, devices,
                        subCircuits: vm.GetSubCircuitsForLoop(key),
                        isDashed: LoopLook.IsDashed(duty),
                        hasOwnWireCount: vm.HasOwnRowCount(p.Name, loop.Name)));

                    naturalIndex++;
                }

                clusters.Add(new PanelCluster(
                    p.Name, p.Elevation, p.ConfigLoopCount, loops));
            }

            return clusters;
        }

        // ─── Warning and capacity overlays ──────────────────────────────

        private static List<DiagramOverlay> BuildOverlays(DiagramViewModel vm)
        {
            var result = new List<DiagramOverlay>();
            ModuleData data = vm.OverlayData;
            if (data == null) return result;

            if (vm.AnalysisSnapshot != null)
            {
                foreach (AnalysisOverlay overlay in vm.AnalysisSnapshot.Overlays)
                {
                    OverlayKind kind = string.Equals(
                        overlay.Kind,
                        "CapacityGauge",
                        System.StringComparison.Ordinal)
                        ? OverlayKind.CapacityGauge
                        : string.Equals(
                            overlay.Kind,
                            "Info",
                            System.StringComparison.Ordinal)
                            ? OverlayKind.Info
                            : OverlayKind.Warning;
                    result.Add(new DiagramOverlay(
                        kind,
                        overlay.TargetKey,
                        overlay.Message,
                        overlay.Count,
                        overlay.Severity,
                        overlay.RevitElementId,
                        overlay.Fraction));
                }
                return result;
            }

            var nodeIndex = data.Nodes.ToDictionary(n => n.Id, System.StringComparer.OrdinalIgnoreCase);
            var parentByChild = data.Edges
                .GroupBy(e => e.TargetId, System.StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SourceId, System.StringComparer.OrdinalIgnoreCase);
            var fa = data.GetPayload<FireAlarmPayload>();

            var aggregates = new Dictionary<string, OverlayAggregate>(System.StringComparer.OrdinalIgnoreCase);
            foreach (var finding in data.RuleResults.Where(r => r.Severity >= Severity.Warning))
            {
                var startingIds = ResolveFindingEntityIds(finding, fa, nodeIndex);
                var findingTargets = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
                foreach (string startingId in startingIds)
                {
                    string currentId = startingId;
                    var visited = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
                    while (!string.IsNullOrEmpty(currentId) && visited.Add(currentId))
                    {
                        if (!nodeIndex.TryGetValue(currentId, out var node)) break;
                        if (node.NodeType == "Panel" || node.NodeType == "Loop")
                        {
                            string targetKey = GetTargetKey(node, nodeIndex, parentByChild);
                            if (!string.IsNullOrEmpty(targetKey) && findingTargets.Add(targetKey))
                            {
                                if (!aggregates.TryGetValue(targetKey, out var aggregate))
                                {
                                    aggregate = new OverlayAggregate
                                    {
                                        TargetKey = targetKey,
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

                        parentByChild.TryGetValue(currentId, out currentId);
                    }
                }
            }

            foreach (var aggregate in aggregates.Values.OrderBy(a => a.TargetKey))
            {
                string message = string.Join("\n", aggregate.Messages.Take(3));
                if (aggregate.Messages.Count > 3)
                    message += $"\n+{aggregate.Messages.Count - 3} more";
                result.Add(new DiagramOverlay(
                    OverlayKind.Warning,
                    aggregate.TargetKey,
                    message,
                    aggregate.Count,
                    aggregate.Severity,
                    aggregate.RevitElementId));
            }

            if (fa == null || vm.OverlayAssignments == null || vm.OverlayDeviceStore == null)
                return result;

            foreach (var panel in fa.Panels)
            {
                CapacityMetrics metrics = SystemMetricsCalculator.ComputeForPanel(
                    panel,
                    vm.OverlayAssignments,
                    vm.OverlayDeviceStore);
                if (metrics == null) continue;

                double fraction = System.Math.Max(metrics.AddressFraction, metrics.MaFraction);
                CapacityStatus status = fraction == metrics.AddressFraction
                    ? metrics.AddressStatus
                    : metrics.MaStatus;
                if (status == CapacityStatus.Normal) continue;

                string governing = metrics.MaFraction > metrics.AddressFraction
                    ? "current"
                    : "addresses";
                result.Add(new DiagramOverlay(
                    OverlayKind.CapacityGauge,
                    panel.DisplayName,
                    $"{governing}: {System.Math.Round(fraction * 100)}% utilised",
                    severity: status == CapacityStatus.Critical ? Severity.Error : Severity.Warning,
                    revitElementId: panel.RevitElementId,
                    fraction: fraction));
            }

            return result;
        }

        private static IEnumerable<string> ResolveFindingEntityIds(
            RuleResult finding,
            FireAlarmPayload fa,
            IReadOnlyDictionary<string, Pulse.Core.Graph.Node> nodeIndex)
        {
            if (!string.IsNullOrEmpty(finding.EntityId) && nodeIndex.ContainsKey(finding.EntityId))
                return new[] { finding.EntityId };

            if (fa != null && !string.IsNullOrEmpty(finding.EntityId))
            {
                var zone = fa.Zones.FirstOrDefault(z =>
                    string.Equals(z.EntityId, finding.EntityId, System.StringComparison.OrdinalIgnoreCase));
                if (zone != null) return zone.DeviceIds;
            }

            // System-level findings (for example missing PSU fault monitoring)
            // belong on each panel so they remain visible in the diagram.
            return nodeIndex.Values
                .Where(n => n.NodeType == "Panel")
                .Select(n => n.Id)
                .ToList();
        }

        private static string GetTargetKey(
            Pulse.Core.Graph.Node node,
            IReadOnlyDictionary<string, Pulse.Core.Graph.Node> nodeIndex,
            IReadOnlyDictionary<string, string> parentByChild)
        {
            if (node.NodeType == "Panel") return node.Label;
            if (node.NodeType != "Loop") return null;
            if (!parentByChild.TryGetValue(node.Id, out string parentId)) return node.Label;
            return nodeIndex.TryGetValue(parentId, out var parent)
                ? parent.Label + "::" + node.Label
                : node.Label;
        }

        private sealed class OverlayAggregate
        {
            public string TargetKey { get; set; }
            public int Count { get; set; }
            public Severity Severity { get; set; }
            public long? RevitElementId { get; set; }
            public List<string> Messages { get; } = new List<string>();
        }
    }
}
