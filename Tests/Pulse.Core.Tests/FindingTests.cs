using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Graph;
using Pulse.Core.Modules;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Rules;
using Pulse.Core.Settings;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Pulse.Modules.Lighting;
using Xunit;

namespace Pulse.Core.Tests
{
    /// <summary>What the Checks page says about the rules' findings: a name, a place, a cause and one count.</summary>
    public class FindingTests
    {
        [Fact]
        public void EveryRuleHasWordsForTheScreen()
        {
            var rules = new FireAlarmRulePack().Rules.Concat(new LightingRulePack().Rules);
            foreach (IRule rule in rules)
            {
                string label = FindingCatalogue.LabelOf(rule.Name);
                Assert.NotEqual(rule.Name, label);
                Assert.Contains(" ", label);

                var item = new HealthIssueItem { RuleName = rule.Name, Status = HealthStatus.Warning, Count = 1 };
                FindingCatalogue.Explain(item);
                Assert.False(string.IsNullOrWhiteSpace(item.Advice), rule.Name + " has no advice");
            }
        }

        [Fact]
        public void ACheckWithoutFindingsHasNoAdvice()
        {
            var item = new HealthIssueItem { RuleName = "MissingAddress", Status = HealthStatus.Ok };

            FindingCatalogue.Explain(item);

            Assert.True(string.IsNullOrEmpty(item.Advice));
            Assert.Equal(HealthFix.None, item.Fix);
        }

        [Fact]
        public void AMissingAddressIsCountedOnce()
        {
            var builder = new FireAlarmTestDataBuilder();
            Panel panel = builder.AddPanel();
            Loop loop = builder.AddLoop(panel);
            builder.AddDevice(loop, panel, address: " ", id: "no-address");

            new FireAlarmRulePack().Evaluate(builder.Data);

            Assert.Single(builder.Data.RuleResults, finding => finding.EntityId == "no-address");
        }

        [Fact]
        public void ASounderNeedsAnAddressOnALoopButNotOnACircuit()
        {
            var builder = new FireAlarmTestDataBuilder();
            Panel panel = builder.AddPanel();
            Loop loop = builder.AddLoop(panel);
            builder.AddDevice(loop, panel, address: "1", elementId: 10);
            builder.AddDevice(loop, panel, address: "", type: "Sounder", elementId: 11, id: "on-loop");
            builder.AddDevice(loop, panel, address: "", type: "Sounder", elementId: 12, id: "on-circuit");
            builder.AddSubCircuit(10, memberElementIds: new[] { 12 });

            new FireAlarmRulePack().Evaluate(builder.Data);

            Assert.Single(builder.Data.RuleResults,
                finding => finding.EntityId == "on-loop" && finding.RuleName == "MissingRequiredParameter");
            Assert.DoesNotContain(builder.Data.RuleResults,
                finding => finding.EntityId == "on-circuit" && finding.RuleName == "MissingRequiredParameter");
        }

        [Fact]
        public void ErrorsAreNotCountedAsWarningsToo()
        {
            var data = new ModuleData();
            data.RuleResults.Add(new RuleResult("A", Severity.Error, "a"));
            data.RuleResults.Add(new RuleResult("B", Severity.Warning, "b"));
            data.RuleResults.Add(new RuleResult("C", Severity.Info, "c"));

            Assert.Equal(1, data.ErrorCount);
            Assert.Equal(1, data.WarningCount);
        }

        [Fact]
        public void HealthRowNamesTheDevicesAndWhereTheyAre()
        {
            var builder = SystemWithDevices(10, out Panel panel, out Loop loop);
            AddressableDevice device = builder.Payload.Devices[3];
            builder.Data.RuleResults.Add(
                new RuleResult("MissingAddress", Severity.Warning, "m", device.RevitElementId, device.EntityId));

            HealthIssueItem row = SystemMetricsCalculator.ComputeHealthIssues(builder.Data)
                .Single(item => item.RuleName == "MissingAddress");

            Assert.Equal("Devices without an address", row.Description);
            Assert.Equal(1, row.ProblemCount);
            HealthSubject subject = Assert.Single(row.Subjects);
            Assert.Equal(device.DisplayName, subject.Label);
            Assert.Equal("ATS-1 \u00b7 Loop 1 \u00b7 Level 1", subject.Detail);
            Assert.Equal(device.RevitElementId, subject.ElementId);
            Assert.Equal(HealthFix.None, row.Fix);
        }

        [Fact]
        public void WhenMostDevicesHaveNoValueTheParameterIsBlamed()
        {
            var builder = SystemWithDevices(10, out Panel panel, out Loop loop);
            foreach (AddressableDevice device in builder.Payload.Devices.Take(8))
                builder.Data.RuleResults.Add(
                    new RuleResult("MissingAddress", Severity.Warning, "m", device.RevitElementId, device.EntityId));

            HealthIssueItem row = SystemMetricsCalculator.ComputeHealthIssues(builder.Data)
                .Single(item => item.RuleName == "MissingAddress");

            Assert.Equal(HealthFix.Parameters, row.Fix);
            Assert.Contains("wrong parameter", row.Advice);
        }

        [Fact]
        public void FindingsOfEveryRuleHaveARowAndBothSeveritiesAreKeptApart()
        {
            var builder = SystemWithDevices(2, out Panel panel, out Loop loop);
            builder.Data.RuleResults.Add(new RuleResult("LoopAddressCapacity", Severity.Error, "full", null, loop.EntityId));
            builder.Data.RuleResults.Add(new RuleResult("LoopAddressCapacity", Severity.Warning, "nearly", null, "loop-2"));
            builder.Data.RuleResults.Add(new RuleResult("SomethingNew", Severity.Warning, "new"));

            List<HealthIssueItem> system = SystemMetricsCalculator.ComputeHealthIssues(builder.Data);

            Assert.Equal(new[] { HealthStatus.Error, HealthStatus.Warning },
                system.Where(item => item.RuleName == "LoopAddressCapacity").Select(item => item.Status));
            Assert.Contains(system, item => item.RuleName == "SomethingNew" && item.Description == "SomethingNew");
            Assert.Contains(system, item => item.RuleName == "DuplicateAddress" && item.Status == HealthStatus.Ok);
            // A tick beside "Duplicate addresses" could mean either
            Assert.Contains(system, item => item.Description == "No address is used twice");

            List<HealthIssueItem> ofLoop = SystemMetricsCalculator.ComputeHealthIssues(builder.Data, panel, loop);
            Assert.Single(ofLoop, item => item.RuleName == "LoopAddressCapacity");
            Assert.DoesNotContain(ofLoop, item => item.RuleName == "SomethingNew");
        }

        [Fact]
        public void ANoteIsNotAProblem()
        {
            var builder = SystemWithDevices(2, out Panel panel, out Loop loop);
            builder.Data.RuleResults.Add(new RuleResult("AddressGap", Severity.Info, "gap", null, loop.EntityId));

            HealthIssueItem row = SystemMetricsCalculator.ComputeHealthIssues(builder.Data)
                .Single(item => item.RuleName == "AddressGap");

            Assert.True(row.IsNote);
            Assert.Equal(0, row.ProblemCount);
            Assert.False(string.IsNullOrEmpty(row.Advice));
        }

        [Fact]
        public void SubjectIndexNamesLoopsAndCircuitsAndLeavesOutTheSystem()
        {
            var builder = SystemWithDevices(1, out Panel panel, out Loop loop);
            builder.AddSubCircuit(1, "sc-7", "NAC east");
            var index = new HealthSubjectIndex(builder.Data);

            Assert.Equal("ATS-1 \u00b7 Loop 1",
                index.Describe(new RuleResult("X", Severity.Warning, "m", null, loop.EntityId)).Label);
            Assert.Equal("NAC east",
                index.Describe(new RuleResult("X", Severity.Warning, "m", null, "subcircuit::sc-7")).Label);
            Assert.Null(index.Describe(new RuleResult("X", Severity.Warning, "m")));
        }

        [Fact]
        public void LightingSystemHasChecksAndLineCapacity()
        {
            ModuleData data = LightingSystem(luminaires: 70, current: 2, out Panel controller, out Loop line);
            new LightingRulePack().Evaluate(data);

            SystemAnalysisSnapshot snapshot = SystemAnalysisSnapshotBuilder.Build(
                data, new TopologyAssignmentsStore(), Empty(), new SystemAnalysisKey(1, 1, 1, 0));

            HealthIssueItem tooMany = snapshot.GetHealth(null).Single(item => item.RuleName == "LineAddressOverCapacity");
            Assert.NotEqual(HealthStatus.Ok, tooMany.Status);
            Assert.Contains(snapshot.GetHealth(null), item => item.RuleName == "MissingController");
            CapacityMetrics capacity = snapshot.CapacityByEntityId[line.EntityId];
            Assert.Equal(70, capacity.AddressesUsed);
            Assert.Equal(64, capacity.AddressesMax);
            Assert.Equal(140, capacity.MaUsed, 6);
            Assert.Equal(250, capacity.MaMax, 6);
            Assert.NotEmpty(snapshot.GetHealth(controller.EntityId));
        }

        [Fact]
        public void DiagramBadgeAndChecksPageShowTheSameNumber()
        {
            var builder = SystemWithDevices(12, out Panel panel, out Loop loop);
            var assignments = new TopologyAssignmentsStore();
            assignments.PanelAssignments[panel.DisplayName] = "Panel type";
            assignments.LoopAssignments[loop.DisplayName] = "Loop type";
            var library = new DeviceConfigStore();
            library.ControlPanels.Add(new ControlPanelConfig { Name = "Panel type", MaxAddresses = 100, MaxMaPerLoop = 1000 });
            library.LoopModules.Add(new LoopModuleConfig { Name = "Loop type", AddressesPerLoop = 10, MaxMaPerLoop = 1000 });
            builder.Data.Nodes.Add(new Node(panel.EntityId, panel.DisplayName, "Panel"));
            builder.Data.Nodes.Add(new Node(loop.EntityId, loop.DisplayName, "Loop"));
            builder.Data.Edges.Add(new Edge(panel.EntityId, loop.EntityId));
            AddressableDevice device = builder.Payload.Devices[0];
            builder.Data.RuleResults.Add(new RuleResult("MissingAddress", Severity.Warning, "m", 1, device.EntityId));
            builder.Data.RuleResults.Add(new RuleResult("LoopAddressCapacity", Severity.Error, "full", null, loop.EntityId));

            SystemAnalysisSnapshot snapshot = SystemAnalysisSnapshotBuilder.Build(
                builder.Data, assignments, Configuration(library), new SystemAnalysisKey(1, 1, 1, 0));

            IReadOnlyList<HealthIssueItem> health = snapshot.GetHealth(loop.EntityId);
            // The loop's own capacity row says it already
            Assert.DoesNotContain(health, item => item.RuleName == "LoopAddressCapacity");
            Assert.Contains(health, item => item.RuleName == "CapacityAddresses" && item.Status == HealthStatus.Error);

            int problems = health.Sum(item => item.ProblemCount);
            Assert.Contains(snapshot.Overlays, overlay => overlay.TargetKey == panel.DisplayName + "::" + loop.DisplayName && overlay.Count == problems);
        }

        // ── Data ────────────────────────────────────────────────────────────

        private static FireAlarmTestDataBuilder SystemWithDevices(int count, out Panel panel, out Loop loop)
        {
            var builder = new FireAlarmTestDataBuilder();
            panel = builder.AddPanel(name: "ATS-1");
            loop = builder.AddLoop(panel);
            for (int i = 0; i < count; i++) builder.AddDevice(loop, panel);
            return builder;
        }

        private static ModuleData LightingSystem(int luminaires, double current, out Panel controller, out Loop line)
        {
            var payload = new LightingPayload();
            controller = new Panel("controller-1", "C1");
            line = new Loop("line-1", "Line 1") { PanelId = controller.EntityId };
            controller.Loops.Add(line);
            payload.Controllers.Add(controller);
            payload.Lines.Add(line);
            for (int i = 1; i <= luminaires; i++)
            {
                var luminaire = new AddressableDevice("luminaire-" + i, "Luminaire " + i)
                {
                    Address = i.ToString(),
                    RevitElementId = i,
                    PanelId = controller.EntityId,
                    LoopId = line.EntityId,
                    CurrentDraw = current,
                };
                payload.Devices.Add(luminaire);
                line.Devices.Add(luminaire);
            }
            return new ModuleData { ModuleName = "Lighting", Payload = payload };
        }

        private static ConfigurationSnapshot Empty() => Configuration(new DeviceConfigStore());

        private static ConfigurationSnapshot Configuration(DeviceConfigStore library)
            => new ConfigurationSnapshot(1, library, new List<CustomSymbolDefinition>(), new DiagramCanvasSettings());
    }
}
