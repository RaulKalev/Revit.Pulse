using System.Collections.Generic;
using Pulse.Core.Modules;
using Pulse.Core.Rules;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Pulse.Modules.FireAlarm.Rules;
using Xunit;

namespace Pulse.Core.Tests
{
    public class FireAlarmRuleTests
    {
        [Fact]
        public void MissingPanelRule_HasPositiveAndNegativeCoverage()
        {
            var broken = new FireAlarmTestDataBuilder();
            broken.AddDevice();
            Assert.Single(Evaluate(new MissingPanelRule(), broken));

            Assert.Empty(Evaluate(new MissingPanelRule(), HealthySystem()));
        }

        [Fact]
        public void MissingLoopRule_HasPositiveAndNegativeCoverage()
        {
            var broken = new FireAlarmTestDataBuilder();
            var panel = broken.AddPanel();
            broken.AddDevice(panel: panel);
            Assert.Single(Evaluate(new MissingLoopRule(), broken));

            Assert.Empty(Evaluate(new MissingLoopRule(), HealthySystem()));
        }

        [Fact]
        public void MissingAddressRule_HasPositiveAndNegativeCoverage()
        {
            var broken = SystemWithLoop(out Panel panel, out Loop loop);
            broken.AddDevice(loop, panel, address: " ");
            Assert.Single(Evaluate(new MissingAddressRule(), broken));

            Assert.Empty(Evaluate(new MissingAddressRule(), HealthySystem()));
        }

        [Fact]
        public void DuplicateAddressRule_HasPositiveAndNegativeCoverage()
        {
            var broken = SystemWithLoop(out Panel panel, out Loop loop);
            broken.AddDevice(loop, panel, address: "12");
            broken.AddDevice(loop, panel, address: "12");
            Assert.Equal(2, Evaluate(new DuplicateAddressRule(), broken).Count);

            Assert.Empty(Evaluate(new DuplicateAddressRule(), HealthySystem()));
        }

        [Fact]
        public void MissingRequiredParameterRule_HasPositiveAndNegativeCoverage()
        {
            var broken = new FireAlarmTestDataBuilder();
            broken.AddDevice(address: " ");
            Assert.Equal(3, Evaluate(new MissingRequiredParameterRule(), broken).Count);

            Assert.Empty(Evaluate(new MissingRequiredParameterRule(), HealthySystem()));
        }

        [Fact]
        public void SubCircuitMissingTriggerRule_HasPositiveAndNegativeCoverage()
        {
            var broken = new FireAlarmTestDataBuilder();
            broken.AddDevice(elementId: 99);
            broken.AddSubCircuit(99);
            Assert.Single(Evaluate(new SubCircuitMissingTriggerRule(), broken));

            var healthy = SystemWithLoop(out Panel panel, out Loop loop);
            healthy.AddDevice(loop, panel, elementId: 99);
            healthy.AddSubCircuit(99);
            Assert.Empty(Evaluate(new SubCircuitMissingTriggerRule(), healthy));
        }

        [Fact]
        public void SubCircuitMissingFaultMonitorRule_PrefersRolesAndCoversBothOutcomes()
        {
            var broken = HealthySystem();
            broken.AddSubCircuit(1);
            broken.Payload.DeviceTypeRoles["Detector"] = DeviceRole.Detector;
            Assert.Single(Evaluate(new SubCircuitMissingFaultMonitorRule(), broken));

            var healthy = HealthySystem();
            healthy.AddSubCircuit(1);
            AddressableDevice monitor = healthy.Payload.Devices[0];
            monitor.DeviceType = "Custom input";
            healthy.Payload.DeviceTypeRoles["Custom input"] = DeviceRole.PsuFaultMonitor;
            Assert.Empty(Evaluate(new SubCircuitMissingFaultMonitorRule(), healthy));
        }

        [Fact]
        public void SubCircuitDuplicateMemberRule_HasPositiveAndNegativeCoverage()
        {
            var broken = HealthySystem();
            broken.AddSubCircuit(1, "sc-1", "NAC-1", 55);
            broken.AddSubCircuit(2, "sc-2", "NAC-2", 55);
            Assert.Single(Evaluate(new SubCircuitDuplicateMemberRule(), broken));

            var healthy = HealthySystem();
            healthy.AddSubCircuit(1, "sc-1", "NAC-1", 55);
            healthy.AddSubCircuit(2, "sc-2", "NAC-2", 56);
            Assert.Empty(Evaluate(new SubCircuitDuplicateMemberRule(), healthy));
        }

        [Fact]
        public void SubCircuitOrphanSounderRule_HasPositiveAndNegativeCoverage()
        {
            var broken = new FireAlarmTestDataBuilder();
            broken.AddDevice(type: "Sounder", elementId: 77);
            Assert.Single(Evaluate(new SubCircuitOrphanSounderRule(), broken));

            var healthy = new FireAlarmTestDataBuilder();
            healthy.AddDevice(type: "Sounder", elementId: 77);
            healthy.AddSubCircuit(1, memberElementIds: new[] { 77 });
            Assert.Empty(Evaluate(new SubCircuitOrphanSounderRule(), healthy));
        }

        [Fact]
        public void ZoneMissingRule_HasPositiveAndNegativeCoverage()
        {
            var broken = SystemWithLoop(out Panel panel, out Loop loop);
            AddressableDevice zoned = broken.AddDevice(loop, panel);
            broken.AddDevice(loop, panel);
            broken.AddZone("zone-1", "Zone 1", zoned);
            Assert.Single(Evaluate(new ZoneMissingRule(), broken));

            var healthy = SystemWithLoop(out panel, out loop);
            AddressableDevice first = healthy.AddDevice(loop, panel);
            AddressableDevice second = healthy.AddDevice(loop, panel);
            healthy.AddZone("zone-1", "Zone 1", first, second);
            Assert.Empty(Evaluate(new ZoneMissingRule(), healthy));
        }

        [Fact]
        public void ZoneDeviceCountRule_HasPositiveAndNegativeCoverage()
        {
            var builder = SystemWithLoop(out Panel panel, out Loop loop);
            AddressableDevice first = builder.AddDevice(loop, panel);
            AddressableDevice second = builder.AddDevice(loop, panel);
            builder.AddZone("zone-1", "Zone 1", first, second);
            builder.Payload.ComplianceLimits.MaxDevicesPerZone = 1;
            Assert.Single(Evaluate(new ZoneDeviceCountRule(), builder));

            builder.Payload.ComplianceLimits.MaxDevicesPerZone = 2;
            Assert.Empty(Evaluate(new ZoneDeviceCountRule(), builder));
        }

        [Fact]
        public void ZoneLevelSpanRule_HasPositiveAndNegativeCoverage()
        {
            var builder = SystemWithLoop(out Panel panel, out Loop loop);
            AddressableDevice first = builder.AddDevice(loop, panel);
            AddressableDevice second = builder.AddDevice(loop, panel);
            second.LevelName = "Level 2";
            builder.AddZone("zone-1", "Zone 1", first, second);
            builder.Payload.ComplianceLimits.MaxZoneSpanLevels = 1;
            Assert.Single(Evaluate(new ZoneLevelSpanRule(), builder));

            second.LevelName = "Level 1";
            Assert.Empty(Evaluate(new ZoneLevelSpanRule(), builder));
        }

        [Fact]
        public void LoopAddressCapacityRule_CoversErrorAndNormalOutcomes()
        {
            var builder = SystemWithLoop(out Panel panel, out Loop loop);
            builder.AddDevice(loop, panel);
            builder.AddDevice(loop, panel);
            builder.Payload.LoopAddressCapacities[loop.EntityId] = 1;

            RuleResult issue = Assert.Single(Evaluate(new LoopAddressCapacityRule(), builder));
            Assert.Equal(Severity.Error, issue.Severity);

            builder.Payload.LoopAddressCapacities[loop.EntityId] = 10;
            Assert.Empty(Evaluate(new LoopAddressCapacityRule(), builder));
        }

        [Fact]
        public void AddressGapRule_HasPositiveAndNegativeCoverage()
        {
            var builder = SystemWithLoop(out Panel panel, out Loop loop);
            builder.AddDevice(loop, panel, address: "1");
            builder.AddDevice(loop, panel, address: "3");
            RuleResult issue = Assert.Single(Evaluate(new AddressGapRule(), builder));
            Assert.Equal(Severity.Info, issue.Severity);

            loop.Devices[1].Address = "2";
            Assert.Empty(Evaluate(new AddressGapRule(), builder));
        }

        [Fact]
        public void LoopIsolatorCoverageRule_UsesExplicitRoleAndCoversBothOutcomes()
        {
            var builder = SystemWithLoop(out Panel panel, out Loop loop);
            builder.AddDevice(loop, panel);
            AddressableDevice candidate = builder.AddDevice(loop, panel, type: "ISO-200");
            builder.Payload.ComplianceLimits.MaxDevicesBetweenIsolators = 1;
            builder.Payload.DeviceTypeRoles["ISO-200"] = DeviceRole.Detector;
            Assert.Single(Evaluate(new LoopIsolatorCoverageRule(), builder));

            builder.Payload.DeviceTypeRoles["ISO-200"] = DeviceRole.Isolator;
            Assert.Empty(Evaluate(new LoopIsolatorCoverageRule(), builder));
            Assert.Equal("ISO-200", candidate.DeviceType);
        }

        [Fact]
        public void ExplicitDetectorRole_OverridesSounderKeywordExemption()
        {
            var builder = SystemWithLoop(out Panel panel, out Loop loop);
            builder.AddDevice(loop, panel, address: " ", type: "Sounder interface");
            builder.Payload.DeviceTypeRoles["Sounder interface"] = DeviceRole.Detector;

            Assert.Single(Evaluate(new MissingAddressRule(), builder));
        }

        [Fact]
        public void CompleteHealthySystem_PassesEntireRulePack()
        {
            var builder = HealthySystem();
            new FireAlarmRulePack().Evaluate(builder.Data);

            Assert.Empty(builder.Data.RuleResults);
        }

        private static IReadOnlyList<RuleResult> Evaluate(
            IRule rule,
            FireAlarmTestDataBuilder builder)
        {
            return rule.Evaluate(builder.Data);
        }

        private static FireAlarmTestDataBuilder HealthySystem()
        {
            var builder = SystemWithLoop(out Panel panel, out Loop loop);
            builder.AddDevice(loop, panel, address: "1");
            builder.AddDevice(loop, panel, address: "2");
            return builder;
        }

        private static FireAlarmTestDataBuilder SystemWithLoop(
            out Panel panel,
            out Loop loop)
        {
            var builder = new FireAlarmTestDataBuilder();
            panel = builder.AddPanel();
            loop = builder.AddLoop(panel);
            return builder;
        }
    }
}
