using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Newtonsoft.Json;
using Pulse.Core.Graph;
using Pulse.Core.Modules;
using Pulse.Core.Rules;
using Pulse.Core.Settings;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Pulse.Modules.Lighting;
using Xunit;

namespace Pulse.Core.Tests
{
    public class RefreshStageTests
    {
        [Fact]
        public void AnalysisRunner_ExecutesHydrationTopologyAndRulesInOrder()
        {
            var calls = new List<string>();
            RevitExtractionResult extraction = CreateExtraction(new ModuleData());

            AnalysisResult result = RefreshAnalysisRunner.Run(
                extraction,
                new DelegateHydrator((data, token) =>
                {
                    calls.Add("hydrate");
                    data.ModuleName = "hydrated";
                    return ModuleHydrationResult.Empty;
                }),
                new DelegateTopologyBuilder(data =>
                {
                    calls.Add("topology");
                    Assert.Equal("hydrated", data.ModuleName);
                    data.Nodes.Add(new Node("node", "Node", "Test"));
                }),
                new DelegateRulePack(data =>
                {
                    calls.Add("rules");
                    Assert.Single(data.Nodes);
                }),
                CancellationToken.None);

            Assert.Equal(new[] { "hydrate", "topology", "rules" }, calls);
            Assert.Same(extraction, result.Extraction);
            Assert.True(result.Extraction.Data.CanvasGraph.NodeIndex.ContainsKey("node"));
            Assert.True(result.Extraction.Data.TopologyProjection.NodesById.ContainsKey("node"));
        }

        [Fact]
        public void AnalysisRunner_CancellationStopsBeforeLaterStagesAndReturnsNoResult()
        {
            var calls = new List<string>();
            var cancellation = new CancellationTokenSource();

            Assert.Throws<OperationCanceledException>(() => RefreshAnalysisRunner.Run(
                CreateExtraction(new ModuleData()),
                new DelegateHydrator((data, token) =>
                {
                    calls.Add("hydrate");
                    cancellation.Cancel();
                    return ModuleHydrationResult.Empty;
                }),
                new DelegateTopologyBuilder(data => calls.Add("topology")),
                new DelegateRulePack(data => calls.Add("rules")),
                cancellation.Token));

            Assert.Equal(new[] { "hydrate" }, calls);
        }

        [Fact]
        public void AnalysisRunner_ReportsTheFailingStage()
        {
            RefreshAnalysisException exception = Assert.Throws<RefreshAnalysisException>(() =>
                RefreshAnalysisRunner.Run(
                    CreateExtraction(new ModuleData()),
                    null,
                    new DelegateTopologyBuilder(data =>
                        throw new InvalidOperationException("broken graph")),
                    new DelegateRulePack(data => { }),
                    CancellationToken.None));

            Assert.Equal(RefreshAnalysisStage.Topology, exception.Stage);
            Assert.IsType<InvalidOperationException>(exception.InnerException);
        }

        [Fact]
        public void FireAlarmHydrator_UsesDetachedInputsAndReturnsConditionalCleanup()
        {
            var payload = new FireAlarmPayload();
            payload.Panels.Add(new Panel("panel-1", "Panel A"));
            payload.Loops.Add(new Loop("loop-1", "Loop A") { PanelId = "panel-1" });
            payload.Devices.Add(new AddressableDevice("host", "Output")
            {
                RevitElementId = 10,
                DeviceType = "Output type"
            });
            payload.Devices.Add(new AddressableDevice("member", "Sounder")
            {
                RevitElementId = 11,
                DeviceType = "Sounder type"
            });
            var data = new ModuleData { Payload = payload };

            var deviceStore = new DeviceConfigStore();
            deviceStore.LoopModules.Add(new LoopModuleConfig
            {
                Name = "Loop Card",
                AddressesPerLoop = 250
            });
            var configuration = new ConfigurationSnapshot(
                4,
                deviceStore,
                new List<CustomSymbolDefinition>(),
                new DiagramCanvasSettings());

            var assignments = new TopologyAssignmentsStore();
            assignments.LoopAssignments["Loop A"] = "Loop Card";
            assignments.ModuleBlobs[FireAlarmDeviceRoleService.BlobKey] =
                JsonConvert.SerializeObject(new Dictionary<string, string>
                {
                    ["Sounder type"] = DeviceRole.Sounder.ToString()
                });
            assignments.ModuleBlobs[FireAlarmSubCircuitService.BlobKey] =
                JsonConvert.SerializeObject(new Dictionary<string, SubCircuit>
                {
                    ["valid"] = new SubCircuit("valid", 10, "NAC-01")
                    {
                        DeviceElementIds = new List<int> { 11, 999 }
                    },
                    ["orphan"] = new SubCircuit("orphan", 888, "NAC-02")
                });
            string originalBlob = assignments.ModuleBlobs[
                FireAlarmSubCircuitService.BlobKey];

            ModuleHydrationResult result = new FireAlarmDataHydrator().Hydrate(
                data,
                configuration,
                assignments,
                CancellationToken.None);

            Assert.Equal(DeviceRole.Sounder, payload.DeviceTypeRoles["Sounder type"]);
            Assert.Equal(250, payload.LoopAddressCapacities["loop-1"]);
            SubCircuit hydrated = Assert.Single(payload.SubCircuits);
            Assert.Equal("valid", hydrated.Id);
            Assert.Equal(new[] { 11 }, hydrated.DeviceElementIds);
            AssignmentCleanup cleanup = Assert.Single(result.AssignmentCleanups);
            Assert.Equal(originalBlob, cleanup.ExpectedValue);
            Assert.Equal(originalBlob, assignments.ModuleBlobs[
                FireAlarmSubCircuitService.BlobKey]);

            Dictionary<string, SubCircuit> cleaned =
                JsonConvert.DeserializeObject<Dictionary<string, SubCircuit>>(
                    cleanup.ReplacementValue);
            Assert.Single(cleaned);
            Assert.True(cleaned.ContainsKey("valid"));
        }

        [Fact]
        public void RefreshDtos_DoNotExposeRevitOrWpfTypes()
        {
            Type[] roots =
            {
                typeof(RevitExtractionResult),
                typeof(AnalysisResult),
                typeof(UiRefreshSnapshot),
                typeof(AssignmentCleanup),
                typeof(ModuleData),
                typeof(ElementData),
                typeof(LevelInfo),
                typeof(Node),
                typeof(Edge),
                typeof(RuleResult),
                typeof(FireAlarmPayload),
                typeof(LightingPayload),
                typeof(SubCircuit)
            };
            var visited = new HashSet<Type>();
            var violations = new List<string>();

            foreach (Type root in roots)
                InspectPublicPropertyGraph(root, root.Name, visited, violations);

            Assert.True(
                violations.Count == 0,
                "Refresh DTO boundary exposes framework types: "
                    + string.Join(", ", violations));
        }

        private static RevitExtractionResult CreateExtraction(ModuleData data)
        {
            return new RevitExtractionResult(
                7,
                data,
                new ConfigurationSnapshot(
                    1,
                    new DeviceConfigStore(),
                    new List<CustomSymbolDefinition>(),
                    new DiagramCanvasSettings()),
                new TopologyAssignmentsStore());
        }

        private static void InspectPublicPropertyGraph(
            Type type,
            string path,
            ISet<Type> visited,
            ICollection<string> violations)
        {
            if (type == null) return;
            if (type.IsArray)
            {
                InspectPublicPropertyGraph(
                    type.GetElementType(), path + "[]", visited, violations);
                return;
            }

            if (type.IsGenericType)
            {
                foreach (Type argument in type.GetGenericArguments())
                    InspectPublicPropertyGraph(argument, path, visited, violations);
            }

            string typeNamespace = type.Namespace ?? string.Empty;
            if (typeNamespace.StartsWith("Autodesk.Revit", StringComparison.Ordinal)
                || typeNamespace.Equals("System.Windows", StringComparison.Ordinal)
                || typeNamespace.StartsWith("System.Windows.", StringComparison.Ordinal))
            {
                violations.Add(path + " -> " + type.FullName);
                return;
            }

            if (type.Assembly != typeof(ModuleData).Assembly
                || type.IsPrimitive
                || type.IsEnum
                || type == typeof(string)
                || !visited.Add(type))
            {
                return;
            }

            foreach (PropertyInfo property in type.GetProperties(
                BindingFlags.Instance | BindingFlags.Public))
            {
                InspectPublicPropertyGraph(
                    property.PropertyType,
                    path + "." + property.Name,
                    visited,
                    violations);
            }
        }

        private sealed class DelegateHydrator : IModuleDataHydrator
        {
            private readonly Func<ModuleData, CancellationToken, ModuleHydrationResult> _action;

            public DelegateHydrator(
                Func<ModuleData, CancellationToken, ModuleHydrationResult> action)
            {
                _action = action;
            }

            public ModuleHydrationResult Hydrate(
                ModuleData data,
                ConfigurationSnapshot configuration,
                TopologyAssignmentsStore assignments,
                CancellationToken cancellationToken)
            {
                return _action(data, cancellationToken);
            }
        }

        private sealed class DelegateTopologyBuilder : ITopologyBuilder
        {
            private readonly Action<ModuleData> _action;

            public DelegateTopologyBuilder(Action<ModuleData> action)
            {
                _action = action;
            }

            public void Build(ModuleData data)
            {
                _action(data);
            }
        }

        private sealed class DelegateRulePack : IRulePack
        {
            private readonly Action<ModuleData> _action;

            public DelegateRulePack(Action<ModuleData> action)
            {
                _action = action;
            }

            public IReadOnlyList<IRule> Rules { get; } = new List<IRule>();

            public void Evaluate(ModuleData data)
            {
                _action(data);
            }
        }
    }
}
