using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using Pulse.Core.Collections;
using Pulse.Core.Graph;
using Pulse.Core.Modules;
using Pulse.Core.Settings;
using Pulse.UI.ViewModels;
using Xunit;

namespace Pulse.Core.Tests
{
    public sealed class TopologyProjectionTests
    {
        [Fact]
        public void BuilderProducesStableNumericPreorderAndDepth()
        {
            ModuleData data = BuildData("Panel A", includeSecondDevice: true);

            TopologyProjectionSnapshot projection = TopologyProjectionBuilder.Build(data);

            Assert.Equal(new[] { "panel", "loop", "device-2", "device-10" }, projection.PreorderIds);
            Assert.Equal(0, projection.NodesById["panel"].Depth);
            Assert.Equal(2, projection.NodesById["device-10"].Depth);
            Assert.Equal("loop", projection.NodesById["device-2"].ParentId);
        }

        [Fact]
        public void BuilderReflectsInsertRemoveMoveAndRenameWithoutChangingStableIds()
        {
            ModuleData first = BuildData("Panel A", includeSecondDevice: true);
            TopologyProjectionSnapshot before = TopologyProjectionBuilder.Build(first);

            var second = new ModuleData();
            second.Nodes.Add(new Node("panel", "Renamed Panel", "Panel"));
            second.Nodes.Add(new Node("loop", "Loop 1", "Loop"));
            second.Nodes.Add(new Node("device-10", "Device 10", "Device"));
            second.Nodes.Add(new Node("device-3", "Device 3", "Device"));
            second.Edges.Add(new Edge("panel", "loop"));
            second.Edges.Add(new Edge("panel", "device-10"));
            second.Edges.Add(new Edge("loop", "device-3"));

            TopologyProjectionSnapshot after = TopologyProjectionBuilder.Build(second);

            Assert.Equal("panel", before.NodesById["panel"].StableId);
            Assert.Equal("Renamed Panel", after.NodesById["panel"].Node.Label);
            Assert.Equal("panel", after.NodesById["device-10"].ParentId);
            Assert.False(after.NodesById.ContainsKey("device-2"));
            Assert.True(after.NodesById.ContainsKey("device-3"));
        }

        [Fact]
        public void RetainedViewModelsPreserveExpansionAndSelectionAcrossRefresh()
        {
            var viewModel = new TopologyViewModel();
            ConfigurationSnapshot configuration = EmptyConfiguration();
            viewModel.LoadFromModuleData(BuildData("Panel A", includeSecondDevice: false), configuration);
            TopologyNodeViewModel panel = viewModel.RootNodes[0];
            TopologyNodeViewModel loop = panel.Children[0];
            panel.IsExpanded = true;
            loop.IsExpanded = true;
            TopologyNodeViewModel device = loop.Children[0];
            viewModel.SelectRows(new[] { loop, device });

            viewModel.LoadFromModuleData(BuildData("Renamed Panel", includeSecondDevice: true), configuration);

            Assert.Same(panel, viewModel.RootNodes[0]);
            Assert.Same(loop, viewModel.RootNodes[0].Children[0]);
            Assert.Equal("Renamed Panel", panel.Label);
            Assert.True(panel.IsExpanded);
            Assert.True(loop.IsExpanded);
            Assert.Same(device, viewModel.SelectedNode);
            Assert.True(loop.IsSelected);
            Assert.True(device.IsSelected);
            Assert.Equal(4, viewModel.VisibleRows.Count);
        }

        [Fact]
        public void FiveThousandNodeProjectionKeepsCollapsedVisibleRangeSmall()
        {
            var data = new ModuleData();
            data.Nodes.Add(new Node("panel", "Panel", "Panel"));
            data.Nodes.Add(new Node("loop", "Loop", "Loop"));
            data.Edges.Add(new Edge("panel", "loop"));
            for (int i = 0; i < 5000; i++)
            {
                string id = "device-" + i;
                var node = new Node(id, "Device " + i, "Device");
                node.Properties["Address"] = i.ToString();
                data.Nodes.Add(node);
                data.Edges.Add(new Edge("loop", id));
            }

            var viewModel = new TopologyViewModel();
            viewModel.LoadFromModuleData(data, EmptyConfiguration());

            Assert.Single(viewModel.VisibleRows);
            viewModel.RootNodes[0].IsExpanded = true;
            Assert.Equal(2, viewModel.VisibleRows.Count);
            viewModel.RootNodes[0].Children[0].IsExpanded = true;
            Assert.Equal(5002, viewModel.VisibleRows.Count);
        }

        [Fact]
        public void BulkReplacementRaisesSingleReset()
        {
            var collection = new BulkObservableCollection<int>();
            int resetCount = 0;
            collection.CollectionChanged += (sender, args) =>
            {
                if (args.Action == NotifyCollectionChangedAction.Reset) resetCount++;
            };

            collection.ReplaceAll(new[] { 1, 2, 3, 4 });

            Assert.Equal(1, resetCount);
            Assert.Equal(new[] { 1, 2, 3, 4 }, collection);
        }

        private static ModuleData BuildData(string panelLabel, bool includeSecondDevice)
        {
            var data = new ModuleData();
            data.Nodes.Add(new Node("panel", panelLabel, "Panel"));
            data.Nodes.Add(new Node("loop", "Loop 1", "Loop"));
            var device10 = new Node("device-10", "Device 10", "Device");
            device10.Properties["Address"] = "10";
            data.Nodes.Add(device10);
            data.Edges.Add(new Edge("panel", "loop"));
            data.Edges.Add(new Edge("loop", "device-10"));
            if (includeSecondDevice)
            {
                var device2 = new Node("device-2", "Device 2", "Device");
                device2.Properties["Address"] = "2";
                data.Nodes.Add(device2);
                data.Edges.Add(new Edge("loop", "device-2"));
            }
            return data;
        }

        private static ConfigurationSnapshot EmptyConfiguration()
        {
            return new ConfigurationSnapshot(
                1,
                new DeviceConfigStore(),
                new List<CustomSymbolDefinition>(),
                new DiagramCanvasSettings());
        }
    }
}
