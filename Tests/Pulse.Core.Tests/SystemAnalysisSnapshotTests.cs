using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulse.Core.Graph;
using Pulse.Core.Graph.Canvas;
using Pulse.Core.Boq;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Rules;
using Pulse.Core.Settings;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Pulse.Modules.FireAlarm.Metrics;
using Pulse.UI.ViewModels;
using Xunit;

namespace Pulse.Core.Tests
{
    public class SystemAnalysisSnapshotTests
    {
        [Fact]
        public void Build_MatchesCalculatorValuesAndCreatesStableIndexes()
        {
            SnapshotFixture fixture = CreateFixture();
            CapacityMetrics expectedPanel = SystemMetricsCalculator.ComputeForPanel(
                fixture.Panel, fixture.Assignments, fixture.Configuration.DeviceConfig);
            CapacityMetrics expectedLoop = SystemMetricsCalculator.ComputeForLoop(
                fixture.Loop, fixture.Assignments, fixture.Configuration.DeviceConfig);

            SystemAnalysisSnapshot snapshot = SystemAnalysisSnapshotBuilder.Build(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration,
                new SystemAnalysisKey(10, 3, 4, 2));

            CapacityMetrics panel = snapshot.CapacityByEntityId[fixture.Panel.EntityId];
            CapacityMetrics loop = snapshot.CapacityByEntityId[fixture.Loop.EntityId];
            Assert.Equal(expectedPanel.AddressesUsed, panel.AddressesUsed);
            Assert.Equal(expectedPanel.AddressesMax, panel.AddressesMax);
            Assert.Equal(expectedPanel.MaUsed, panel.MaUsed, 6);
            Assert.Equal(expectedLoop.AddressesUsed, loop.AddressesUsed);
            Assert.Equal(expectedLoop.AddressesMax, loop.AddressesMax);
            Assert.Same(fixture.Panel, snapshot.PanelsById[fixture.Panel.EntityId]);
            Assert.Same(fixture.Loop, snapshot.LoopsById[fixture.Loop.EntityId]);
            Assert.Equal(fixture.Device.EntityId, snapshot.EntityIdByRevitElementId[300]);
            Assert.Equal(fixture.Panel.EntityId, snapshot.ParentByChildId[fixture.Loop.EntityId]);
            Assert.Equal(fixture.Loop.EntityId, snapshot.ParentByChildId[fixture.Device.EntityId]);
            Assert.NotEmpty(snapshot.GetDistribution(fixture.Panel.EntityId));
            Assert.True(snapshot.CablingByScopeId.ContainsKey(fixture.Loop.EntityId));
            Assert.Contains(snapshot.Overlays, item => item.Kind == "Warning");
            Assert.Equal(10, snapshot.Key.DataRevision);
            Assert.Equal(3, snapshot.Key.AssignmentRevision);
            Assert.Equal(4, snapshot.Key.ConfigurationRevision);
            Assert.Equal(2, snapshot.Key.RoutingRevision);
        }

        [Fact]
        public void AssignmentRebuild_ReusesUnchangedDistributionCablingAndIndexes()
        {
            SnapshotFixture fixture = CreateFixture();
            SystemAnalysisSnapshot first = SystemAnalysisSnapshotBuilder.Build(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration,
                new SystemAnalysisKey(1, 1, 1, 0));

            fixture.Assignments.PanelAssignments[fixture.Panel.DisplayName] = "Panel B";
            SystemAnalysisSnapshot second = SystemAnalysisSnapshotBuilder.RebuildForAssignments(
                first,
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration,
                new SystemAnalysisKey(1, 2, 1, 0));

            Assert.Equal(20, second.CapacityByEntityId[fixture.Panel.EntityId].AddressesMax);
            Assert.Same(
                first.DistributionByScopeId[fixture.Panel.EntityId],
                second.DistributionByScopeId[fixture.Panel.EntityId]);
            Assert.Same(
                first.CablingByScopeId[fixture.Panel.EntityId],
                second.CablingByScopeId[fixture.Panel.EntityId]);
            Assert.Same(
                first.PanelsById[fixture.Panel.EntityId],
                second.PanelsById[fixture.Panel.EntityId]);
        }

        [Fact]
        public void WireRebuild_ChangesOnlyVoltageDependentSlices()
        {
            SnapshotFixture fixture = CreateFixture(includeSubCircuit: true);
            SystemAnalysisSnapshot first = SystemAnalysisSnapshotBuilder.Build(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration,
                new SystemAnalysisKey(1, 1, 1, 0));
            double firstDrop = first.VoltageDropBySubCircuitId["sc-1"].VoltageDrop;

            fixture.Circuit.WireTypeKey = "High Resistance";
            fixture.Assignments.ModuleBlobs[FireAlarmSubCircuitService.BlobKey] =
                JsonConvert.SerializeObject(new Dictionary<string, SubCircuit>
                {
                    [fixture.Circuit.Id] = fixture.Circuit
                });
            SystemAnalysisSnapshot second =
                SystemAnalysisSnapshotBuilder.RebuildForWireSelection(
                    first,
                    fixture.Data,
                    fixture.Assignments,
                    fixture.Configuration,
                    new SystemAnalysisKey(1, 2, 1, 0));

            Assert.True(second.VoltageDropBySubCircuitId["sc-1"].VoltageDrop > firstDrop);
            Assert.Same(
                first.CapacityByEntityId[fixture.Panel.EntityId],
                second.CapacityByEntityId[fixture.Panel.EntityId]);
            Assert.Same(
                first.BatteryByPanelId[fixture.Panel.EntityId],
                second.BatteryByPanelId[fixture.Panel.EntityId]);
            Assert.Same(
                first.CablingByScopeId[fixture.Panel.EntityId],
                second.CablingByScopeId[fixture.Panel.EntityId]);
            Assert.Equal(first.Overlays.Count, second.Overlays.Count);
            Assert.Same(first.Overlays[0], second.Overlays[0]);
        }

        [Fact]
        public void RoutingRebuild_UpdatesRoutedLengthsWithoutRecomputingBatteryOrRules()
        {
            SnapshotFixture fixture = CreateFixture(includeSubCircuit: true);
            fixture.Data.RoutedWireLengths["Panel_A - Loop_A"] = 10;
            SystemAnalysisSnapshot first = SystemAnalysisSnapshotBuilder.Build(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration,
                new SystemAnalysisKey(1, 1, 1, 1));

            fixture.Data.RoutedWireLengths["Panel_A - Loop_A"] = 25;
            SystemAnalysisSnapshot second = SystemAnalysisSnapshotBuilder.RebuildForRouting(
                first,
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration,
                new SystemAnalysisKey(2, 1, 1, 2));

            Assert.Equal(25, second.RoutedLengthMetresByKey["Panel_A - Loop_A"]);
            Assert.Same(
                first.CapacityByEntityId[fixture.Panel.EntityId],
                second.CapacityByEntityId[fixture.Panel.EntityId]);
            Assert.Same(
                first.BatteryByPanelId[fixture.Panel.EntityId],
                second.BatteryByPanelId[fixture.Panel.EntityId]);
            Assert.Same(first.Overlays[0], second.Overlays[0]);
        }

        [Fact]
        public void Prompt_IsIdenticalWhenSharedSnapshotIsPresent()
        {
            SnapshotFixture fixture = CreateFixture();
            string direct = SystemCheckPromptBuilder.Build(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration.DeviceConfig);

            fixture.Data.Analysis = SystemAnalysisSnapshotBuilder.Build(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration,
                new SystemAnalysisKey(1, 1, 1, 0));
            string shared = SystemCheckPromptBuilder.Build(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration.DeviceConfig);

            Assert.Equal(direct, shared);
        }

        [Fact]
        public void DiagramOverlays_AreIdenticalWhenSharedSnapshotIsPresent()
        {
            SnapshotFixture fixture = CreateFixture();
            var directViewModel = new DiagramViewModel();
            directViewModel.LoadOverlayData(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration.DeviceConfig);
            List<DiagramOverlay> direct = directViewModel.Scene.Overlays.ToList();

            fixture.Data.Analysis = SystemAnalysisSnapshotBuilder.Build(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration,
                new SystemAnalysisKey(1, 1, 1, 0));
            var sharedViewModel = new DiagramViewModel();
            sharedViewModel.LoadOverlayData(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration.DeviceConfig);
            List<DiagramOverlay> shared = sharedViewModel.Scene.Overlays.ToList();

            Assert.Equal(direct.Count, shared.Count);
            for (int i = 0; i < direct.Count; i++)
            {
                Assert.Equal(direct[i].Kind, shared[i].Kind);
                Assert.Equal(direct[i].TargetKey, shared[i].TargetKey);
                Assert.Equal(direct[i].Message, shared[i].Message);
                Assert.Equal(direct[i].Count, shared[i].Count);
                Assert.Equal(direct[i].Severity, shared[i].Severity);
                Assert.Equal(direct[i].Fraction, shared[i].Fraction);
            }
        }

        [Fact]
        public void BoqBatteryRows_AreIdenticalWhenSharedSnapshotIsPresent()
        {
            SnapshotFixture fixture = CreateFixture();
            var provider = new FireAlarmBoqDataProvider(
                fixture.Assignments,
                fixture.Configuration.DeviceConfig);
            List<BoqItem> direct = provider.GetItems(fixture.Data)
                .Where(item => item.Category.StartsWith("Batteries", StringComparison.Ordinal))
                .ToList();

            fixture.Data.Analysis = SystemAnalysisSnapshotBuilder.Build(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration,
                new SystemAnalysisKey(1, 1, 1, 0));
            List<BoqItem> shared = provider.GetItems(fixture.Data)
                .Where(item => item.Category.StartsWith("Batteries", StringComparison.Ordinal))
                .ToList();

            Assert.Equal(direct.Count, shared.Count);
            Assert.Equal(
                direct.Select(item => JsonConvert.SerializeObject(item)),
                shared.Select(item => JsonConvert.SerializeObject(item)));
        }

        [Fact]
        public void BatteryReport_UsesTheSameSnapshotMetricResult()
        {
            SnapshotFixture fixture = CreateFixture();
            BatteryMetrics directMetrics = SystemMetricsCalculator.ComputePanelBatteryMetrics(
                fixture.Panel,
                fixture.Data.GetPayload<FireAlarmPayload>(),
                fixture.Configuration.DeviceConfig.ControlPanels[0]);
            SystemAnalysisSnapshot snapshot = SystemAnalysisSnapshotBuilder.Build(
                fixture.Data,
                fixture.Assignments,
                fixture.Configuration,
                new SystemAnalysisKey(1, 1, 1, 0));
            DateTime generated = new DateTime(2026, 7, 19, 12, 0, 0);

            string direct = BatteryReportBuilder.BuildPanelReport(
                fixture.Panel, "Panel A", directMetrics, generated);
            string shared = BatteryReportBuilder.BuildPanelReport(
                fixture.Panel,
                "Panel A",
                snapshot.BatteryByPanelId[fixture.Panel.EntityId],
                generated);

            Assert.Equal(direct, shared);
        }

        private static SnapshotFixture CreateFixture(bool includeSubCircuit = false)
        {
            var builder = new FireAlarmTestDataBuilder();
            Panel panel = builder.AddPanel("panel-1", "Panel A");
            panel.RevitElementId = 100;
            Loop loop = builder.AddLoop(panel, "loop-1", "Loop A");
            loop.RevitElementId = 200;
            AddressableDevice device = builder.AddDevice(
                loop,
                panel,
                elementId: 300,
                id: "device-1");

            builder.Data.Nodes.Add(new Node(panel.EntityId, panel.DisplayName, "Panel")
            {
                RevitElementId = panel.RevitElementId
            });
            builder.Data.Nodes.Add(new Node(loop.EntityId, loop.DisplayName, "Loop")
            {
                RevitElementId = loop.RevitElementId
            });
            builder.Data.Nodes.Add(new Node(device.EntityId, device.DisplayName, "Device")
            {
                RevitElementId = device.RevitElementId
            });
            builder.Data.Edges.Add(new Edge(panel.EntityId, loop.EntityId));
            builder.Data.Edges.Add(new Edge(loop.EntityId, device.EntityId));
            builder.Data.RuleResults.Add(new RuleResult(
                "MissingAddress",
                Severity.Warning,
                "Missing address",
                device.RevitElementId,
                device.EntityId));

            var assignments = new TopologyAssignmentsStore();
            assignments.PanelAssignments[panel.DisplayName] = "Panel A";
            assignments.LoopAssignments[loop.DisplayName] = "Loop Card";

            var store = new DeviceConfigStore();
            store.ControlPanels.Add(new ControlPanelConfig
            {
                Name = "Panel A",
                MaxAddresses = 10,
                MaxMaPerLoop = 100,
                BatteryUnitAh = 7,
                PsuOutputCurrentA = 1
            });
            store.ControlPanels.Add(new ControlPanelConfig
            {
                Name = "Panel B",
                MaxAddresses = 20,
                MaxMaPerLoop = 200,
                BatteryUnitAh = 12,
                PsuOutputCurrentA = 2
            });
            store.LoopModules.Add(new LoopModuleConfig
            {
                Name = "Loop Card",
                AddressesPerLoop = 10,
                MaxMaPerLoop = 100
            });
            store.Wires.Add(new WireConfig
            {
                Name = "Low Resistance",
                ResistancePerMetreOhm = 0.01
            });
            store.Wires.Add(new WireConfig
            {
                Name = "High Resistance",
                ResistancePerMetreOhm = 0.1
            });

            SubCircuit circuit = null;
            if (includeSubCircuit)
            {
                circuit = builder.AddSubCircuit(300, "sc-1", "NAC-1", 300);
                circuit.WireTypeKey = "Low Resistance";
                circuit.VDropLimitPct = 10;
                var circuitNode = new Node("subcircuit::sc-1", "NAC-1", "SubCircuit");
                circuitNode.Properties["CableLength"] = "100";
                circuitNode.Properties["TotalMaAlarm"] = "1000";
                circuitNode.Properties["NominalVoltage"] = "24";
                builder.Data.Nodes.Add(circuitNode);
                builder.Data.Edges.Add(new Edge(device.EntityId, circuitNode.Id));
                assignments.ModuleBlobs[FireAlarmSubCircuitService.BlobKey] =
                    JsonConvert.SerializeObject(new Dictionary<string, SubCircuit>
                    {
                        [circuit.Id] = circuit
                    });
                assignments.SubCircuitPsuAssignments[circuit.Id] = "PSU A";
                var fireAlarmConfig = new FireAlarmDeviceConfig();
                fireAlarmConfig.PsuUnits.Add(new PsuConfig
                {
                    Name = "PSU A",
                    BatteryUnitAh = 7,
                    OutputCurrentA = 1
                });
                store.ModuleConfigBlobs["FireAlarm"] =
                    JsonConvert.SerializeObject(fireAlarmConfig);
            }

            var configuration = new ConfigurationSnapshot(
                4,
                store,
                new List<CustomSymbolDefinition>(),
                new DiagramCanvasSettings());
            return new SnapshotFixture(
                builder.Data,
                panel,
                loop,
                device,
                circuit,
                assignments,
                configuration);
        }

        private sealed class SnapshotFixture
        {
            public Pulse.Core.Modules.ModuleData Data { get; }
            public Panel Panel { get; }
            public Loop Loop { get; }
            public AddressableDevice Device { get; }
            public SubCircuit Circuit { get; }
            public TopologyAssignmentsStore Assignments { get; }
            public ConfigurationSnapshot Configuration { get; }

            public SnapshotFixture(
                Pulse.Core.Modules.ModuleData data,
                Panel panel,
                Loop loop,
                AddressableDevice device,
                SubCircuit circuit,
                TopologyAssignmentsStore assignments,
                ConfigurationSnapshot configuration)
            {
                Data = data;
                Panel = panel;
                Loop = loop;
                Device = device;
                Circuit = circuit;
                Assignments = assignments;
                Configuration = configuration;
            }
        }
    }
}
