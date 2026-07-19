using Pulse.Core.Graph;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Settings;
using Xunit;

namespace Pulse.Core.Tests
{
    public class SubCircuitVDropHealthTests
    {
        [Fact]
        public void OverLimitCircuit_ProducesPanelVisibleErrorWithAffectedElements()
        {
            var fixture = CreateFixture(resistancePerMetre: 0.1);

            var issues = SystemMetricsCalculator.ComputeSubCircuitVDropIssues(
                fixture.Data,
                new TopologyAssignmentsStore(),
                fixture.Configs);

            var limitIssue = Assert.Single(issues, i => i.RuleName == "SubCircuitVDropLimit");
            Assert.Equal(HealthStatus.Error, limitIssue.Status);
            Assert.Equal(new long[] { 101, 102 }, limitIssue.AffectedElementIds);
            Assert.Contains(issues, i => i.RuleName == "SubCircuitLowVoltage");
        }

        [Fact]
        public void ApproachingLimit_ProducesWarning()
        {
            var fixture = CreateFixture(resistancePerMetre: 0.01);

            var issues = SystemMetricsCalculator.ComputeSubCircuitVDropIssues(
                fixture.Data,
                new TopologyAssignmentsStore(),
                fixture.Configs);

            var issue = Assert.Single(issues);
            Assert.Equal("SubCircuitVDropLimit", issue.RuleName);
            Assert.Equal(HealthStatus.Warning, issue.Status);
        }

        [Fact]
        public void DistributedLoadData_IsPreferredOverWorstCaseFallback()
        {
            var fixture = CreateFixture(resistancePerMetre: 0.1);
            Node node = Assert.Single(fixture.Data.Nodes);
            node.Properties["DeviceCumulativeDistFeet"] = "101:10,102:20";
            node.Properties["DeviceAlarmMa"] = "101:500,102:500";

            var issues = SystemMetricsCalculator.ComputeSubCircuitVDropIssues(
                fixture.Data,
                new TopologyAssignmentsStore(),
                fixture.Configs);

            Assert.Empty(issues);
        }

        private static VDropFixture CreateFixture(double resistancePerMetre)
        {
            var builder = new FireAlarmTestDataBuilder();
            var circuit = builder.AddSubCircuit(900, memberElementIds: new[] { 101, 102 });
            circuit.WireTypeKey = "Test Wire";
            circuit.VDropLimitPct = 10;
            circuit.MinDeviceVoltageV = 16;

            var node = new Node("subcircuit::" + circuit.Id, circuit.Name, "SubCircuit");
            node.Properties["CableLength"] = "100";
            node.Properties["TotalMaAlarm"] = "1000";
            node.Properties["NominalVoltage"] = "24";
            builder.Data.Nodes.Add(node);

            var configs = new DeviceConfigStore();
            configs.Wires.Add(new WireConfig
            {
                Name = "Test Wire",
                ResistancePerMetreOhm = resistancePerMetre,
            });

            return new VDropFixture(builder.Data, configs);
        }

        private sealed class VDropFixture
        {
            public Pulse.Core.Modules.ModuleData Data { get; }
            public DeviceConfigStore Configs { get; }

            public VDropFixture(Pulse.Core.Modules.ModuleData data, DeviceConfigStore configs)
            {
                Data = data;
                Configs = configs;
            }
        }
    }
}
