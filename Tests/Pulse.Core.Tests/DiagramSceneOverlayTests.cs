using System.Linq;
using Newtonsoft.Json;
using Pulse.Core.Graph;
using Pulse.Core.Graph.Canvas;
using Pulse.Core.Modules;
using Pulse.Core.Rules;
using Pulse.Core.Settings;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Pulse.UI.ViewModels;
using Xunit;

namespace Pulse.Core.Tests
{
    public class DiagramSceneOverlayTests
    {
        [Fact]
        public void WarningOnDevice_PropagatesBadgesToLoopAndPanel()
        {
            var data = CreateData(out Panel panel, out Loop loop);
            data.RuleResults.Add(new RuleResult(
                "MissingAddress",
                Severity.Error,
                "Device has no address",
                elementId: 300,
                entityId: "device-1"));

            var vm = new DiagramViewModel();
            vm.LoadOverlayData(data, new TopologyAssignmentsStore(), new DeviceConfigStore());

            var warnings = vm.Scene.Overlays
                .Where(o => o.Kind == OverlayKind.Warning)
                .ToList();
            Assert.Equal(2, warnings.Count);
            Assert.Contains(warnings, o => o.TargetKey == panel.DisplayName && o.Count == 1);
            Assert.Contains(warnings, o => o.TargetKey == panel.DisplayName + "::" + loop.DisplayName);
            Assert.All(warnings, o => Assert.Equal(Severity.Error, o.Severity));
            Assert.All(warnings, o => Assert.Equal(300, o.RevitElementId));
        }

        [Fact]
        public void PanelAtWarningThreshold_GetsCapacityChip()
        {
            var data = CreateData(out Panel panel, out Loop loop);
            for (int i = 1; i < 7; i++)
            {
                var device = new AddressableDevice("device-" + (i + 1), "Device " + (i + 1));
                loop.Devices.Add(device);
            }

            var assignments = new TopologyAssignmentsStore();
            assignments.PanelAssignments[panel.DisplayName] = "Panel A";
            var store = new DeviceConfigStore();
            store.ControlPanels.Add(new ControlPanelConfig
            {
                Name = "Panel A",
                MaxAddresses = 10,
                MaxMaPerLoop = 1000
            });

            var vm = new DiagramViewModel();
            vm.LoadOverlayData(data, assignments, store);

            DiagramOverlay chip = Assert.Single(vm.Scene.Overlays);
            Assert.Equal(OverlayKind.CapacityGauge, chip.Kind);
            Assert.Equal(panel.DisplayName, chip.TargetKey);
            Assert.Equal(0.7, chip.Fraction.Value, 6);
            Assert.Equal(Severity.Warning, chip.Severity);
            Assert.Equal(panel.RevitElementId, chip.RevitElementId);
        }

        [Fact]
        public void FireAlarmDefaults_IncludePsuConfigMapping()
        {
            ModuleSettings settings = new FireAlarmModuleDefinition().GetDefaultSettings();

            Assert.Equal(
                "FA_PSU_Config",
                settings.GetRevitParameterName(FireAlarmParameterKeys.PsuConfig));
        }

        [Fact]
        public void SystemLevelWarning_AppearsOnPanel()
        {
            var data = CreateData(out Panel panel, out Loop loop);
            data.RuleResults.Add(new RuleResult(
                "SubCircuitMissingFaultMonitor",
                Severity.Warning,
                "No PSU fault monitor was found."));

            var vm = new DiagramViewModel();
            vm.LoadOverlayData(data, new TopologyAssignmentsStore(), new DeviceConfigStore());

            DiagramOverlay badge = Assert.Single(vm.Scene.Overlays);
            Assert.Equal(panel.DisplayName, badge.TargetKey);
            Assert.Equal(panel.RevitElementId, badge.RevitElementId);
        }

        [Fact]
        public void CanvasSettings_RoundTripShowWarningsToggle()
        {
            var settings = new DiagramCanvasSettings { ShowWarnings = false };

            string json = JsonConvert.SerializeObject(settings);
            var restored = JsonConvert.DeserializeObject<DiagramCanvasSettings>(json);

            Assert.False(restored.ShowWarnings);
        }

        private static ModuleData CreateData(out Panel panel, out Loop loop)
        {
            panel = new Panel("panel-1", "FACP-1") { RevitElementId = 100 };
            loop = new Loop("loop-1", "Loop 1") { PanelId = panel.EntityId, RevitElementId = 200 };
            var device = new AddressableDevice("device-1", "Device 1") { RevitElementId = 300 };
            loop.Devices.Add(device);
            panel.Loops.Add(loop);

            var payload = new FireAlarmPayload();
            payload.Panels.Add(panel);
            payload.Loops.Add(loop);
            payload.Devices.Add(device);

            var data = new ModuleData { ModuleName = "Fire Alarm", Payload = payload };
            data.Nodes.Add(new Node(panel.EntityId, panel.DisplayName, "Panel") { RevitElementId = 100 });
            data.Nodes.Add(new Node(loop.EntityId, loop.DisplayName, "Loop") { RevitElementId = 200 });
            data.Nodes.Add(new Node(device.EntityId, device.DisplayName, "Device") { RevitElementId = 300 });
            data.Edges.Add(new Edge(panel.EntityId, loop.EntityId));
            data.Edges.Add(new Edge(loop.EntityId, device.EntityId));
            return data;
        }
    }
}
