using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Modules;
using Pulse.Core.Modules.Setup;
using Pulse.Core.Settings;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Pulse.Modules.Lighting;
using Xunit;

namespace Pulse.Core.Tests
{
    /// <summary>What Pulse says is the next step, and how it helps to choose parameters.</summary>
    public class SetupTests
    {
        private static readonly ModuleSettings Settings = new FireAlarmModuleDefinition().GetDefaultSettings();

        // ── The next step ───────────────────────────────────────────────────

        [Fact]
        public void AnEmptyModelSaysWhereItLooked()
        {
            SetupStep step = Assert.Single(Build(new FireAlarmTestDataBuilder()));

            Assert.Equal(SetupStepKind.NoDevices, step.Kind);
            Assert.Contains("Fire Alarm Devices", step.Text);
        }

        [Fact]
        public void AParameterThatIsEmptyEverywhereIsOneStepAndComesFirst()
        {
            FireAlarmTestDataBuilder builder = SystemWithDevices(20, address: "");

            SetupStep step = Build(builder).First();

            Assert.Equal(SetupStepKind.EmptyParameter, step.Kind);
            Assert.Equal("None of the 20 devices has an address", step.Title);
            Assert.Contains("Aadress", step.Text);
            Assert.Equal(new[] { FireAlarmParameterKeys.Address }, step.ParameterKeys);
        }

        [Fact]
        public void SomeDevicesWithoutAnAddressAreNotAWrongParameter()
        {
            FireAlarmTestDataBuilder builder = SystemWithDevices(20, address: null);
            foreach (AddressableDevice device in builder.Payload.Devices.Take(10)) device.Address = "";

            Assert.DoesNotContain(Build(builder), step => step.Kind == SetupStepKind.EmptyParameter);
        }

        [Fact]
        public void TwoDevicesAreTooFewToBlameTheParameter()
        {
            Assert.DoesNotContain(Build(SystemWithDevices(2, address: "")),
                step => step.Kind == SetupStepKind.EmptyParameter);
        }

        [Fact]
        public void TypesAreAddedFirstWhenThereAreNone()
        {
            FireAlarmTestDataBuilder builder = SystemWithDevices(5, address: null);

            SetupStep without = Build(builder).Single(step => step.Kind == SetupStepKind.NoTypes);
            Assert.True(without.LibraryIsEmpty);
            Assert.Equal("Add types", without.Action);

            var library = new DeviceConfigStore();
            library.ControlPanels.Add(new ControlPanelConfig { Name = "Panel type" });
            SetupStep with = Build(builder, library: library).Single(step => step.Kind == SetupStepKind.NoTypes);
            Assert.False(with.LibraryIsEmpty);
            Assert.Equal("Choose types", with.Action);
            Assert.Equal(builder.Payload.Panels[0].EntityId, with.EntityId);
        }

        [Fact]
        public void NothingIsLeftWhenEverythingIsChosen()
        {
            FireAlarmTestDataBuilder builder = SystemWithDevices(5, address: null);
            var assignments = new TopologyAssignmentsStore();
            assignments.PanelAssignments["Panel 1"] = "Panel type";
            assignments.LoopAssignments["Loop 1"] = "Loop type";
            assignments.SymbolMappings["Detector"] = "Smoke";

            Assert.Empty(Build(builder, assignments));
        }

        [Fact]
        public void ATypePulseHasASymbolFor_IsNotMissingOne()
        {
            FireAlarmTestDataBuilder builder = SystemWithDevices(5, address: null);
            var assignments = new TopologyAssignmentsStore();
            assignments.PanelAssignments["Panel 1"] = "Panel type";
            assignments.LoopAssignments["Loop 1"] = "Loop type";

            Assert.Single(Build(builder, assignments));
            foreach (AddressableDevice device in builder.Payload.Devices) device.DeviceType = "Optiline suitsuandur";
            Assert.Empty(Build(builder, assignments));
        }

        [Fact]
        public void LightingSpeaksOfLuminairesAndLines()
        {
            var payload = new LightingPayload();
            for (int i = 1; i <= 4; i++)
                payload.Devices.Add(new AddressableDevice("l" + i, "L" + i) { Address = i.ToString(), RevitElementId = i });

            SetupStep step = SetupGuide.Build(
                new ModuleData { ModuleName = "Lighting", Payload = payload },
                new LightingModuleDefinition().GetDefaultSettings(),
                new TopologyAssignmentsStore(),
                new DeviceConfigStore()).Single();

            Assert.Equal("None of the 4 luminaires has a controller or a line", step.Title);
            Assert.Equal(new[] { LightingParameterKeys.Controller, LightingParameterKeys.Line }, step.ParameterKeys);
        }

        // ── Choosing a parameter ────────────────────────────────────────────

        [Fact]
        public void ScanCountsAnElementOnceForItsOwnAndItsTypesValue()
        {
            var scan = new ParameterScan("Fire Alarm Devices");
            scan.BeginElement();
            scan.Add("Mark", "  A \n 1 ", isOnType: false, isWritable: true);
            scan.Add("Mark", "type mark", isOnType: true, isWritable: true);
            scan.Add("_Internal", "x", isOnType: false, isWritable: true);
            scan.BeginElement();
            scan.Add("mark", "", isOnType: false, isWritable: true);
            scan.Add("Model", "X-1", isOnType: true, isWritable: true);

            Assert.Equal(2, scan.ScannedCount);
            ScannedParameter mark = scan.Find(" MARK ");
            Assert.Equal(1, mark.Filled);
            Assert.Equal("A 1", mark.Example);
            Assert.False(mark.IsOnType);
            Assert.True(mark.IsWritable);
            ScannedParameter model = scan.Find("Model");
            Assert.True(model.IsOnType);
            Assert.False(model.IsWritable);
            Assert.Null(scan.Find("_Internal"));
            Assert.Null(scan.Find(""));
        }

        [Fact]
        public void ParametersWithMostValuesComeFirst()
        {
            var scan = new ParameterScan("Fire Alarm Devices");
            for (int i = 0; i < 3; i++)
            {
                scan.BeginElement();
                scan.Add("Zebra", i.ToString(), false, true);
                scan.Add("Beta", i == 0 ? "1" : "", false, true);
                scan.Add("Alpha", i == 0 ? "1" : "", false, true);
            }

            Assert.Equal(new[] { "Zebra", "Alpha", "Beta" }, scan.Parameters.Select(parameter => parameter.Name));
        }

        [Theory]
        [InlineData("Seadme aadress", "Seadme aadress")]
        [InlineData("Device Address", "Device Address")]
        [InlineData("Comments", null)]
        public void AParameterIsSuggestedOnlyWhenItsNameFits(string filled, string expected)
        {
            var scan = new ParameterScan("Fire Alarm Devices");
            for (int i = 0; i < 4; i++)
            {
                scan.BeginElement();
                scan.Add("Seadme nr.", "", false, true);
                scan.Add(filled, "00" + i, false, true);
            }

            Assert.Equal(expected, ParameterGuide.Suggest(FireAlarmParameterKeys.Address, "Aadress", scan)?.Name);
        }

        [Fact]
        public void AnEmptyParameterIsNeverSuggested()
        {
            var scan = new ParameterScan("Fire Alarm Devices");
            for (int i = 0; i < 4; i++)
            {
                scan.BeginElement();
                scan.Add("Aadress", i == 0 ? "1" : "", false, true);
            }

            Assert.Null(ParameterGuide.Suggest(FireAlarmParameterKeys.Address, "Aadress", scan));
        }

        [Fact]
        public void EveryParameterOfTheModulesHasWords()
        {
            AssertWords(new FireAlarmModuleDefinition().GetDefaultSettings(), isLighting: false);
            AssertWords(new LightingModuleDefinition().GetDefaultSettings(), isLighting: true);
        }

        private static void AssertWords(ModuleSettings settings, bool isLighting)
        {
            IReadOnlyList<string> order = ParameterGuide.Order(isLighting);
            foreach (ParameterMapping mapping in settings.ParameterMappings)
            {
                ParameterText text = ParameterGuide.For(mapping.LogicalName, isLighting, mapping.IsRequired);
                Assert.False(string.IsNullOrWhiteSpace(text.Hint), mapping.LogicalName + " has no hint");
                Assert.Equal(mapping.IsRequired, text.Group == ParameterGroup.Needed);
                Assert.Contains(mapping.LogicalName, order);
            }
        }

        // ── Names and undo ──────────────────────────────────────────────────

        [Theory]
        [InlineData("Heat detector", "12", "Heat detector [12]")]
        [InlineData("Heat detector", " ", "Heat detector (no address)")]
        [InlineData(null, "12", "Device [12]")]
        [InlineData("", null, "Device 4711 (no address)")]
        public void ADeviceIsCalledByWhatIsKnownOfIt(string type, string address, string expected)
            => Assert.Equal(expected, FireAlarmCollector.LabelOf(type, address, 4711));

        [Fact]
        public void ADeletedCircuitComesBackWithoutTheDevicesThatMovedOn()
        {
            var service = new FireAlarmSubCircuitService(new TopologyAssignmentsService());
            SubCircuit circuit = service.CreateSubCircuit(10, new List<int> { 1, 2, 3 }, "NAC east");
            circuit.WireTypeKey = "2x1.5";
            SubCircuit copy = service.CopyOf(circuit.Id);

            Assert.True(service.DeleteSubCircuit(circuit.Id));
            Assert.Null(service.GetSubCircuit(circuit.Id));
            service.CreateSubCircuit(20, new List<int> { 2 }, "NAC west");
            Assert.True(service.Restore(copy));

            SubCircuit restored = service.GetSubCircuit(circuit.Id);
            Assert.Equal("NAC east", restored.Name);
            Assert.Equal("2x1.5", restored.WireTypeKey);
            Assert.Equal(new[] { 1, 3 }, restored.DeviceElementIds);
            Assert.Contains(service.GetSubCircuitsByHost(10), item => item.Id == circuit.Id);
        }

        // ── Data ────────────────────────────────────────────────────────────

        private static IReadOnlyList<SetupStep> Build(
            FireAlarmTestDataBuilder builder,
            TopologyAssignmentsStore assignments = null,
            DeviceConfigStore library = null)
            => SetupGuide.Build(builder.Data, Settings,
                assignments ?? new TopologyAssignmentsStore(), library ?? new DeviceConfigStore());

        /// <summary>Devices on one loop, with <paramref name="address"/> or numbered when it is null.</summary>
        private static FireAlarmTestDataBuilder SystemWithDevices(int count, string address)
        {
            var builder = new FireAlarmTestDataBuilder();
            Panel panel = builder.AddPanel();
            Loop loop = builder.AddLoop(panel);
            for (int i = 0; i < count; i++) builder.AddDevice(loop, panel, address);
            return builder;
        }
    }
}
