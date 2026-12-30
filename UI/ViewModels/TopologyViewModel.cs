using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using Pulse.Core.Collections;
using Pulse.Core.Diagnostics;
using Pulse.Core.Graph;
using Pulse.Core.Graph.Canvas;
using Pulse.Core.Modules;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Settings;
using Pulse.Modules.FireAlarm;

namespace Pulse.UI.ViewModels
{
    /// <summary>
    /// ViewModel for the topology tree view.
    /// Displays the hierarchical Panel -> Loop -> Device structure.
    ///
    /// Internally holds a <see cref="CanvasGraphModel"/> built from <see cref="ModuleData"/>
    /// during each refresh.  The TreeView is a projection of this internal model.
    /// A future visual canvas can consume the same <see cref="CanvasGraph"/> directly.
    /// </summary>
    public partial class TopologyViewModel : ViewModelBase
    {
        private readonly IConfigurationSnapshotProvider _configurationSnapshots;

        public TopologyViewModel(IConfigurationSnapshotProvider configurationSnapshots = null)
        {
            _configurationSnapshots = configurationSnapshots
                ?? ConfigurationSnapshotProvider.Shared;
        }

        /// <summary>
        /// Internal canvas graph model rebuilt on every refresh.
        /// Consumed by the TreeView projection (this class) and, in the future,
        /// by a visual canvas renderer.
        /// </summary>
        public CanvasGraphModel CanvasGraph { get; private set; } = CanvasGraphModel.Empty;

        /// <summary>
        /// Root-level nodes displayed in the TreeView (typically panels).
        /// </summary>
        public BulkObservableCollection<TopologyNodeViewModel> RootNodes { get; }
            = new BulkObservableCollection<TopologyNodeViewModel>();

        /// <summary>
        /// Flattened expanded projection consumed by the recycling topology list.
        /// The collection contains only rows which can currently be seen.
        /// </summary>
        public BulkObservableCollection<TopologyNodeViewModel> VisibleRows { get; }
            = new BulkObservableCollection<TopologyNodeViewModel>();

        /// <summary>
        /// All nodes (flat list for searching).
        /// </summary>
        private List<TopologyNodeViewModel> _allNodes = new List<TopologyNodeViewModel>();
        private readonly HashSet<TopologyNodeViewModel> _subscribedNodes
            = new HashSet<TopologyNodeViewModel>();
        private bool _isApplyingProjection;
        private int _lastRetainedCount;
        private int _lastAddedCount;
        private int _lastRemovedCount;

        /// <summary>
        /// Node IDs that must be expanded on the next <see cref="RestoreExpandState"/> call,
        /// regardless of whether they were in the snapshot.
        /// Set by MainViewModel before triggering a refresh (e.g. after assigning a sub-device).
        /// Consumed and cleared by <see cref="RestoreExpandState"/>.
        /// </summary>
        private readonly HashSet<string> _scheduledExpandIds = new HashSet<string>();

        /// <summary>Marks a node ID to be force-expanded on the next RestoreExpandState call.</summary>
        public void ScheduleExpand(string nodeId)
        {
            if (!string.IsNullOrEmpty(nodeId))
                _scheduledExpandIds.Add(nodeId);
        }

        /// <summary>Current device config store — kept in sync after each load (library data only).</summary>
        private DeviceConfigStore _deviceStore = new DeviceConfigStore();

        /// <summary>Current topology assignments store — per-document, from Extensible Storage.</summary>
        private TopologyAssignmentsStore _assignmentsStore = new TopologyAssignmentsStore();

        /// <summary>
        /// FA SubCircuit service — provides typed access to SubCircuits stored as a JSON blob.
        /// Set by MainViewModel after construction.
        /// </summary>
        public FireAlarmSubCircuitService SubCircuitService { get; set; }

        /// <summary>
        /// Raised after any assignment mutation so that MainViewModel can persist
        /// the updated store to Revit Extensible Storage via an ExternalEvent.
        /// </summary>
        public Action AssignmentsSaveRequested { get; set; }

        /// <summary>Apply topology assignments loaded from Extensible Storage.
        /// Must be called before <see cref="LoadFromModuleData"/> so initial combobox values are correct.
        /// </summary>
        public void LoadAssignments(TopologyAssignmentsStore store)
        {
            _assignmentsStore = store ?? new TopologyAssignmentsStore();
        }

        /// <summary>
        /// Fired when a node is selected in the topology.
        /// </summary>
        public event Action<Node> NodeSelected;

        /// <summary>
        /// Fired when the user picks a config in a panel/loop combobox.
        /// MainViewModel handles the ExternalEvent write.
        /// </summary>
        public event Action<TopologyNodeViewModel> ConfigAssigned;

        /// <summary>
        /// Fired when the user picks a wire type in a loop wire combobox.
        /// MainViewModel handles the ExternalEvent write.
        /// </summary>
        public event Action<TopologyNodeViewModel> WireAssigned;
        public event Action WireAnalysisInvalidated;

        /// <summary>
        /// Fired when the user picks a PSU in a SubCircuit PSU combobox.
        /// MainViewModel saves assignments and rebuilds metrics.
        /// </summary>
        public event Action<TopologyNodeViewModel> PsuAssigned;

        /// <summary>Fired whenever the user edits the V-Drop limit % on a SubCircuit node.
        /// MainViewModel subscribes and calls Metrics.RebuildMetrics() via BeginInvoke.</summary>
        public event Action<TopologyNodeViewModel> VDropPctChanged;

        /// <summary>
        /// Fired when the user selects an unassigned device to attach beneath a host device.
        /// Carries: (hostDeviceVm, selectedOption).
        /// MainViewModel writes Loop + Address to Revit and calls <see cref="TopologyNodeViewModel.MarkSubDeviceAdded"/> on success.
        /// </summary>
        public event Action<TopologyNodeViewModel, UnassignedDeviceOption> SubDeviceAssignRequested;
        /// <summary>
        /// Fired when the user clicks "Pick from Revit" on a device row.
        /// MainViewModel minimises the window, opens the Revit pick session, then writes
        /// Loop + Address when an element is selected.
        /// </summary>
        public event Action<TopologyNodeViewModel> PickElementForDeviceRequested;

        /// <summary>
        /// Fired when the user clicks the "-" button on a sub-device row.
        /// MainViewModel clears Loop + Address params in Revit and calls ExecuteRefresh.
        /// </summary>
        public event Action<TopologyNodeViewModel> SubDeviceRemoveRequested;

        /// <summary>
        /// Fired when the user toggles wire routing visibility for a loop.
        /// MainViewModel draws or clears the model lines and persists the state.
        /// </summary>
        public event Action<TopologyNodeViewModel> WireRoutingToggled;

        // ── SubCircuit actions ────────────────────────────────────────────────────────

        /// <summary>
        /// Fired when the user clicks "Add SubCircuit" on a sub-device node.
        /// Carries the sub-device's TopologyNodeViewModel so MainViewModel can resolve
        /// the Revit element ID from live data even if the graph node cache is stale.
        /// </summary>
        public event Action<TopologyNodeViewModel> CreateSubCircuitRequested;

        /// <summary>
        /// Fired when the user clicks "Delete" on a SubCircuit node.
        /// Carries the SubCircuit ID string (the portion after "subcircuit::").
        /// MainViewModel calls <see cref="TopologyAssignmentsService.DeleteSubCircuit"/> and refreshes.
        /// </summary>
        public event Action<string> DeleteSubCircuitRequested;

        /// <summary>
        /// Fired when the user clicks the "−" button on a SubCircuitMember row.
        /// MainViewModel calls <see cref="TopologyAssignmentsService.RemoveDevicesFromSubCircuit"/> and refreshes.
        /// </summary>
        public event Action<TopologyNodeViewModel> RemoveFromSubCircuitRequested;

        /// <summary>
        /// Fired when the user clicks "Pick in Revit" on a SubCircuit add-slot panel.
        /// MainViewModel minimises the window, runs a multi-pick session, then stores
        /// the selected element IDs via <see cref="TopologyAssignmentsService.AddDevicesToSubCircuit"/>.
        /// </summary>
        public event Action<TopologyNodeViewModel> PickMultipleForSubCircuitRequested;

        // ── Lighting line events ───────────────────────────────────────────────────────

        /// <summary>Fired when the user clicks "Assign" on a Lighting Line node.
        /// MainViewModel writes the current Revit selection to the Line + Controller params.</summary>
        public event Action<TopologyNodeViewModel> LightingLineAssignRequested;

        /// <summary>Fired when the user clicks "Pick" on a Lighting Line node.
        /// MainViewModel starts an interactive Revit pick session then writes params.</summary>
        public event Action<TopologyNodeViewModel> LightingLinePickAssignRequested;

        /// <summary>Fired when the user clicks the "Highlight" button on a Lighting Line node.
        /// MainViewModel applies temporary overrides in the active Revit view.</summary>
        public event Action<TopologyNodeViewModel> LightingLineHighlightRequested;

        /// <summary>Fired when the user changes the color of a Lighting Line node (second arg = new hex).</summary>
        public event Action<TopologyNodeViewModel, string> LightingLineColorChangeRequested;

        /// <summary>Set by MainViewModel to provide line color lookups to the topology builder.</summary>
        public Modules.Lighting.LightingLinesColorService LightingLinesColor { get; set; }

        /// <summary>
        /// Returns the Loop node whose parent matches <paramref name="panelName"/> and
        /// label matches <paramref name="loopName"/>, or null if not found.
        /// </summary>
        public TopologyNodeViewModel FindLoopNode(string panelName, string loopName)
        {
            return _allNodes.FirstOrDefault(n =>
                n.NodeType == "Loop" &&
                string.Equals(n.Label, loopName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(n.ParentLabel, panelName, StringComparison.OrdinalIgnoreCase));
        }

        private TopologyNodeViewModel _selectedNode;
        public TopologyNodeViewModel SelectedNode
        {
            get => _selectedNode;
            set
            {
                var prev = _selectedNode;
                if (SetField(ref _selectedNode, value))
                {
                    if (prev != null) prev.IsSelected = false;
                    if (value != null) value.IsSelected = true;
                    NodeSelected?.Invoke(value?.GraphNode);
                }
            }
        }

        /// <summary>
        /// Load the topology from collected module data.
        /// Builds a tree of TopologyNodeViewModel instances.
        /// </summary>
        public void LoadFromModuleData(
            ModuleData data,
            ConfigurationSnapshot configuration = null)
        {
            using (PerformanceScope scope = PerformanceTrace.Start("UI.TopologyProjection"))
            {
                LoadFromModuleDataCore(data, configuration);
                scope.SetCounter("sourceNodes", data?.Nodes?.Count ?? 0);
                scope.SetCounter("sourceEdges", data?.Edges?.Count ?? 0);
                scope.SetCounter("rootNodes", RootNodes.Count);
                scope.SetCounter("viewModels", _allNodes.Count);
                scope.SetCounter("visibleRows", VisibleRows.Count);
                scope.SetCounter("retained", _lastRetainedCount);
                scope.SetCounter("added", _lastAddedCount);
                scope.SetCounter("removed", _lastRemovedCount);
            }
        }

        /// <summary>
        /// Applies extended ListBox selection without collapsing it to the active row.
        /// Metrics and Revit selection follow the last selected row once per gesture.
        /// </summary>
        public void SelectRows(IReadOnlyList<TopologyNodeViewModel> rows)
        {
            var selected = new HashSet<TopologyNodeViewModel>(
                rows ?? Array.Empty<TopologyNodeViewModel>());
            foreach (TopologyNodeViewModel node in _allNodes)
                node.IsSelected = selected.Contains(node);

            TopologyNodeViewModel active = rows != null && rows.Count > 0
                ? rows[rows.Count - 1]
                : null;
            _selectedNode = active;
            OnPropertyChanged(nameof(SelectedNode));
            NodeSelected?.Invoke(active?.GraphNode);
        }

        private void LoadFromModuleDataCore(
            ModuleData data,
            ConfigurationSnapshot configuration)
        {
            var previousById = _allNodes
                .GroupBy(n => n.GraphNode.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            string selectedId = _selectedNode?.GraphNode?.Id;
            _allNodes = new List<TopologyNodeViewModel>();
            CanvasGraph = data?.CanvasGraph ?? CanvasGraphModel.Empty;

            if (data == null)
            {
                ApplyRetainedProjection(new List<TopologyNodeViewModel>(), previousById, selectedId);
                return;
            }

            TopologyProjectionSnapshot projection = data.TopologyProjection
                ?? TopologyProjectionBuilder.Build(data);
            var nodeMap = projection.NodesById.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Node,
                StringComparer.Ordinal);
            var children = new Dictionary<string, List<string>>();
            foreach (TopologyProjectionNode projectedNode in projection.NodesById.Values)
            {
                children[projectedNode.StableId] = projectedNode.ChildIds.ToList();
            }
            IReadOnlyList<string> rootIds = projection.RootIds;

            Action<TopologyNodeViewModel> onSelect = node => SelectedNode = node;

            // Use the refresh-stable config snapshot for combobox options and assignments.
            configuration = configuration ?? _configurationSnapshots.GetSnapshot();
            _deviceStore = configuration.DeviceConfig;
            var panelOptions = _deviceStore.ControlPanels.Select(p => p.Name).ToList();
            var loopOptions  = _deviceStore.LoopModules.Select(m => m.Name).ToList();
            var wireOptions  = _deviceStore.Wires.Select(w => w.Name).ToList();
            var faDevCfg     = configuration.GetModuleConfig<FireAlarmDeviceConfig>("FireAlarm");
            var psuOptions   = faDevCfg?.PsuUnits.Select(p => p.Name).ToList() ?? new List<string>();

            Action<TopologyNodeViewModel> onAssignConfig = vm =>
            {
                // Persist assignment to per-document store
                if (vm.NodeType == "Panel")
                    _assignmentsStore.PanelAssignments[vm.Label] = vm.AssignedConfig ?? string.Empty;
                else if (vm.NodeType == "Loop")
                    _assignmentsStore.LoopAssignments[vm.Label] = vm.AssignedConfig ?? string.Empty;
                AssignmentsSaveRequested?.Invoke();

                // Notify MainViewModel so it can write to Revit
                ConfigAssigned?.Invoke(vm);
            };

            Action<TopologyNodeViewModel> onAssignWire = vm =>
            {
                if (vm.NodeType == "SubCircuit")
                {
                    // Save wire directly to SubCircuit model
                    string scId = vm.GraphNode.Id.StartsWith("subcircuit::")
                        ? vm.GraphNode.Id.Substring("subcircuit::".Length)
                        : vm.GraphNode.Id;
                    var scDef = SubCircuitService?.GetSubCircuit(scId);
                    if (scDef != null)
                    {
                        scDef.WireTypeKey = vm.AssignedWire ?? string.Empty;
                        SubCircuitService.PersistToStore();
                    }
                }
                else
                {
                    // Loop: vm.ParentLabel + "::" + vm.Label is the key used by DiagramViewModel
                    string key = (vm.ParentLabel ?? string.Empty) + "::" + vm.Label;
                    if (string.IsNullOrEmpty(vm.AssignedWire))
                        _assignmentsStore.LoopWireAssignments.Remove(key);
                    else
                        _assignmentsStore.LoopWireAssignments[key] = vm.AssignedWire;
                }
                WireAnalysisInvalidated?.Invoke();
                AssignmentsSaveRequested?.Invoke();

                WireAssigned?.Invoke(vm);
            };

            Action<TopologyNodeViewModel> onAssignPsu = vm =>
            {
                if (vm.NodeType == "SubCircuit")
                {
                    // Direct SubCircuit assignment (not currently used but retained for safety)
                    string scId = vm.GraphNode.Id.StartsWith("subcircuit::")
                        ? vm.GraphNode.Id.Substring("subcircuit::".Length)
                        : vm.GraphNode.Id;
                    if (string.IsNullOrEmpty(vm.AssignedPsu))
                        _assignmentsStore.SubCircuitPsuAssignments.Remove(scId);
                    else
                        _assignmentsStore.SubCircuitPsuAssignments[scId] = vm.AssignedPsu;
                }
                else if (vm.NodeType == "Device" && vm.GraphNode.RevitElementId.HasValue)
                {
                    // Host device: propagate PSU assignment to all hosted SubCircuits.
                    // NOTE: SubCircuits are NOT in vm.Children — they're siblings in the graph.
                    // Use the host-element index on the service to find hosted SubCircuits.
                    var hosted = SubCircuitService?.GetSubCircuitsByHost((int)vm.GraphNode.RevitElementId.Value);
                    if (hosted != null)
                    {
                        foreach (var sc in hosted)
                        {
                            if (string.IsNullOrEmpty(vm.AssignedPsu))
                                _assignmentsStore.SubCircuitPsuAssignments.Remove(sc.Id);
                            else
                                _assignmentsStore.SubCircuitPsuAssignments[sc.Id] = vm.AssignedPsu;
                        }
                    }
                }
                AssignmentsSaveRequested?.Invoke();

                PsuAssigned?.Invoke(vm);
            };

            Action<TopologyNodeViewModel> onVDropPctChanged = vm =>
            {
                string scId = vm.GraphNode.Id.StartsWith("subcircuit::")
                    ? vm.GraphNode.Id.Substring("subcircuit::".Length)
                    : vm.GraphNode.Id;
                var scDef = SubCircuitService?.GetSubCircuit(scId);
                if (scDef != null)
                {
                    scDef.VDropLimitPct = vm.VDropLimitPct;
                    SubCircuitService.PersistToStore();
                }
                AssignmentsSaveRequested?.Invoke();
                VDropPctChanged?.Invoke(vm);
            };

            // Build unassigned device pool (devices not connected to any loop)
            var unassignedOptions = (data.GetPayload<FireAlarmPayload>()?.Devices ?? new System.Collections.Generic.List<Pulse.Core.SystemModel.AddressableDevice>())
                .Where(d => string.IsNullOrEmpty(d.LoopId) && d.RevitElementId.HasValue)
                .Select(d => new UnassignedDeviceOption(d.DisplayName, d.RevitElementId.Value))
                .ToList();

            Action<TopologyNodeViewModel, UnassignedDeviceOption> onSubDeviceAssign = (vm, option) =>
                SubDeviceAssignRequested?.Invoke(vm, option);

            Action<TopologyNodeViewModel> onPickElementForDevice = vm =>
                PickElementForDeviceRequested?.Invoke(vm);

            Action<TopologyNodeViewModel> onRemoveSubDevice = vm =>
                SubDeviceRemoveRequested?.Invoke(vm);

            Action<TopologyNodeViewModel> onRemoveFromSubCircuit = vm =>
                RemoveFromSubCircuitRequested?.Invoke(vm);

            Action<TopologyNodeViewModel> onToggleWireRouting = vm =>
            {
                string key = (vm.ParentLabel ?? string.Empty) + "::" + vm.Label;
                if (vm.IsWireRoutingVisible)
                    _assignmentsStore.LoopWireRoutingVisible[key] = true;
                else
                    _assignmentsStore.LoopWireRoutingVisible.Remove(key);
                AssignmentsSaveRequested?.Invoke();

                WireRoutingToggled?.Invoke(vm);
            };

            // SubCircuit action delegates
            Action<TopologyNodeViewModel> onAddSubCircuit = vm =>
                CreateSubCircuitRequested?.Invoke(vm);

            Action<string> onDeleteSubCircuit = subCircuitId =>
                DeleteSubCircuitRequested?.Invoke(subCircuitId);

            Action<TopologyNodeViewModel> onPickMultipleForSubCircuit = vm =>
                PickMultipleForSubCircuitRequested?.Invoke(vm);

            // ── Lighting line callbacks (null for non-Lighting modules) ────────────────────
            bool isLighting = data.GetPayload<Modules.Lighting.LightingPayload>() != null;
            Action<TopologyNodeViewModel> onAssignToLine     = isLighting ? vm => LightingLineAssignRequested?.Invoke(vm) : (Action<TopologyNodeViewModel>)null;
            Action<TopologyNodeViewModel> onAssignInteractive = isLighting ? vm => LightingLinePickAssignRequested?.Invoke(vm) : (Action<TopologyNodeViewModel>)null;
            Action<TopologyNodeViewModel> onHighlightLine    = isLighting ? vm => LightingLineHighlightRequested?.Invoke(vm) : (Action<TopologyNodeViewModel>)null;
            Action<TopologyNodeViewModel, string> onColorChange = isLighting
                ? (vm, hex) => LightingLineColorChangeRequested?.Invoke(vm, hex)
                : (Action<TopologyNodeViewModel, string>)null;

            var candidateRoots = new List<TopologyNodeViewModel>();
            foreach (string rootId in rootIds)
            {
                if (nodeMap.TryGetValue(rootId, out var rootNode))
                {
                    var vm = BuildNodeTree(rootNode, nodeMap, children, data, onSelect,
                                          onAssignConfig, onAssignWire,
                                          panelOptions, loopOptions, wireOptions,
                                          parentLabel: null,
                                          unassignedOptions: unassignedOptions,
                                          onSubDeviceAssign: onSubDeviceAssign,
                                          onPickElementForDevice: onPickElementForDevice,
                                          onRemoveSubDevice: onRemoveSubDevice,
                                          onToggleWireRouting: onToggleWireRouting,
                                          onAddSubCircuit: onAddSubCircuit,
                                          onDeleteSubCircuit: onDeleteSubCircuit,
                                          onPickMultipleForSubCircuit: onPickMultipleForSubCircuit,
                                          onRemoveFromSubCircuit: onRemoveFromSubCircuit,
                                          onVDropPctChanged: onVDropPctChanged,
                                          onAssignPsu: onAssignPsu,
                                          psuOptions: psuOptions,
                                          onAssignToLine: onAssignToLine,
                                          onAssignInteractive: onAssignInteractive,
                                          onHighlightLine: onHighlightLine,
                                          onColorChange: onColorChange);
                    candidateRoots.Add(vm);
                }
            }

            ApplyRetainedProjection(candidateRoots, previousById, selectedId);
        }

        private void ApplyRetainedProjection(
            IReadOnlyList<TopologyNodeViewModel> candidateRoots,
            IDictionary<string, TopologyNodeViewModel> previousById,
            string selectedId)
        {
            _isApplyingProjection = true;
            try
            {
                _lastRetainedCount = 0;
                _lastAddedCount = 0;
                var retainedRoots = new List<TopologyNodeViewModel>(candidateRoots.Count);
                for (int i = 0; i < candidateRoots.Count; i++)
                    retainedRoots.Add(RetainNode(candidateRoots[i], previousById, ref _lastRetainedCount, ref _lastAddedCount));

                var retainedAll = new List<TopologyNodeViewModel>();
                for (int i = 0; i < retainedRoots.Count; i++)
                    AppendPreorder(retainedRoots[i], 0, retainedAll);
                _allNodes = retainedAll;
                _lastRemovedCount = Math.Max(0, previousById.Count - _lastRetainedCount);

                foreach (TopologyNodeViewModel node in _subscribedNodes)
                    node.PropertyChanged -= OnNodeProjectionPropertyChanged;
                _subscribedNodes.Clear();
                foreach (TopologyNodeViewModel node in _allNodes)
                {
                    node.PropertyChanged += OnNodeProjectionPropertyChanged;
                    _subscribedNodes.Add(node);
                }

                RootNodes.ReplaceAll(retainedRoots);
                _selectedNode = selectedId == null
                    ? null
                    : _allNodes.FirstOrDefault(n => n.GraphNode.Id == selectedId);
                OnPropertyChanged(nameof(SelectedNode));
            }
            finally
            {
                _isApplyingProjection = false;
            }
            RebuildVisibleRows();
        }

        private static TopologyNodeViewModel RetainNode(
            TopologyNodeViewModel candidate,
            IDictionary<string, TopologyNodeViewModel> previousById,
            ref int retainedCount,
            ref int addedCount)
        {
            TopologyNodeViewModel retained;
            if (previousById.TryGetValue(candidate.GraphNode.Id, out TopologyNodeViewModel previous)
                && string.Equals(previous.NodeType, candidate.NodeType, StringComparison.Ordinal)
                && previous.IsSubDevice == candidate.IsSubDevice
                && previous.IsLightingLine == candidate.IsLightingLine)
            {
                retained = previous;
                retained.UpdateProjection(candidate);
                retainedCount++;
            }
            else
            {
                retained = candidate;
                addedCount++;
            }

            var retainedChildren = new List<TopologyNodeViewModel>(candidate.Children.Count);
            for (int i = 0; i < candidate.Children.Count; i++)
                retainedChildren.Add(RetainNode(candidate.Children[i], previousById, ref retainedCount, ref addedCount));
            retained.ReplaceChildren(retainedChildren);
            if (retained.NodeType == "Device" && retained.Children.Count > 0
                && !previousById.ContainsKey(retained.GraphNode.Id))
                retained.IsExpanded = true;
            return retained;
        }

        private static void AppendPreorder(
            TopologyNodeViewModel node,
            int depth,
            ICollection<TopologyNodeViewModel> result)
        {
            node.Depth = depth;
            result.Add(node);
            foreach (TopologyNodeViewModel child in node.Children)
                AppendPreorder(child, depth + 1, result);
        }

        private void OnNodeProjectionPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_isApplyingProjection) return;
            if (e.PropertyName == nameof(TopologyNodeViewModel.IsExpanded)
                || e.PropertyName == nameof(TopologyNodeViewModel.IsVisible))
                RebuildVisibleRows();
        }

        private void RebuildVisibleRows()
        {
            if (_isApplyingProjection) return;
            var visible = new List<TopologyNodeViewModel>();
            foreach (TopologyNodeViewModel root in RootNodes)
                AppendVisible(root, visible);
            VisibleRows.ReplaceAll(visible);
        }

        private static void AppendVisible(
            TopologyNodeViewModel node,
            ICollection<TopologyNodeViewModel> visible)
        {
            if (!node.IsVisible) return;
            visible.Add(node);
            if (!node.IsExpanded) return;
            foreach (TopologyNodeViewModel child in node.Children)
                AppendVisible(child, visible);
        }

        /// <summary>
        /// Recursively build the tree of TopologyNodeViewModel instances.
        /// </summary>
        private TopologyNodeViewModel BuildNodeTree(
            Node node,
            Dictionary<string, Node> nodeMap,
            Dictionary<string, List<string>> children,
            ModuleData data,
            Action<TopologyNodeViewModel> onSelect,
            Action<TopologyNodeViewModel> onAssignConfig,
            Action<TopologyNodeViewModel> onAssignWire,
            IReadOnlyList<string> panelOptions,
            IReadOnlyList<string> loopOptions,
            IReadOnlyList<string> wireOptions,
            string parentLabel,
            IReadOnlyList<UnassignedDeviceOption> unassignedOptions = null,
            Action<TopologyNodeViewModel, UnassignedDeviceOption> onSubDeviceAssign = null,
            Action<TopologyNodeViewModel> onPickElementForDevice = null,
            Action<TopologyNodeViewModel> onRemoveSubDevice = null,
            Action<TopologyNodeViewModel> onToggleWireRouting = null,
            Action<TopologyNodeViewModel> onAddSubCircuit = null,
            Action<string> onDeleteSubCircuit = null,
            Action<TopologyNodeViewModel> onPickMultipleForSubCircuit = null,
            Action<TopologyNodeViewModel> onRemoveFromSubCircuit = null,
            Action<TopologyNodeViewModel> onVDropPctChanged = null,
            bool isSubDevice = false,
            Action<TopologyNodeViewModel> onAssignPsu = null,
            IReadOnlyList<string> psuOptions = null,
            // Lighting-specific
            Action<TopologyNodeViewModel> onAssignToLine = null,
            Action<TopologyNodeViewModel> onAssignInteractive = null,
            Action<TopologyNodeViewModel> onHighlightLine = null,
            Action<TopologyNodeViewModel, string> onColorChange = null)
        {
            // Determine available config options and current assignment for this node type
            IReadOnlyList<string> availableConfigs = null;
            string initialAssignment = null;
            IReadOnlyList<string> availableWires = null;
            string initialWire = null;
            IReadOnlyList<string> availablePsus = null;
            string initialPsu = null;
            double initialVDropPct = 16.7;

            if (node.NodeType == "Panel")
            {
                availableConfigs = panelOptions;
                _assignmentsStore.PanelAssignments.TryGetValue(node.Label, out initialAssignment);
            }
            else if (node.NodeType == "Loop")
            {
                availableConfigs = loopOptions;
                _assignmentsStore.LoopAssignments.TryGetValue(node.Label, out initialAssignment);

                availableWires = wireOptions;
                // Wire key uses "panelName::loopName" to match DiagramViewModel convention
                string wireKey = (parentLabel ?? string.Empty) + "::" + node.Label;
                _assignmentsStore.LoopWireAssignments.TryGetValue(wireKey, out initialWire);
            }
            else if (node.NodeType == "SubCircuit")
            {
                availableWires = wireOptions;
                string scId = node.Id.StartsWith("subcircuit::")
                    ? node.Id.Substring("subcircuit::".Length)
                    : node.Id;
                var scDef = SubCircuitService?.GetSubCircuit(scId);
                if (scDef != null)
                {
                    if (!string.IsNullOrEmpty(scDef.WireTypeKey))
                        initialWire = scDef.WireTypeKey;
                    initialVDropPct = scDef.VDropLimitPct;
                }
            }
            else if (isSubDevice && node.NodeType == "Device" && node.RevitElementId.HasValue)
            {
                // NOTE: In the topology graph, SubCircuit edges run from the *parent* device
                // to the SubCircuit node (not from the sub-device), so children[node.Id]
                // won't contain SubCircuits. Use the host-element index on the service instead.
                var hosted = SubCircuitService?.GetSubCircuitsByHost((int)node.RevitElementId.Value);
                if (hosted != null && hosted.Count > 0)
                {
                    availablePsus = psuOptions;
                    // Seed the combobox from the first hosted SubCircuit's PSU assignment
                    _assignmentsStore.SubCircuitPsuAssignments.TryGetValue(hosted[0].Id, out initialPsu);
                }
            }

            // Seed wire routing visibility from stored state (Loop and SubCircuit nodes)
            bool initialWireRoutingVisible = false;
            if (node.NodeType == "Loop" || node.NodeType == "SubCircuit")
            {
                string wrKey = (parentLabel ?? string.Empty) + "::" + node.Label;
                _assignmentsStore.LoopWireRoutingVisible.TryGetValue(wrKey, out initialWireRoutingVisible);
            }

            var vm = new TopologyNodeViewModel(
                node, onSelect, onAssignConfig, availableConfigs, initialAssignment,
                onAssignWire, availableWires, initialWire, parentLabel,
                availableUnassigned:      (node.NodeType == "Device" || node.NodeType == "SubCircuit") ? unassignedOptions : null,
                onSubDeviceAssign:        (node.NodeType == "Device" || node.NodeType == "SubCircuit") ? onSubDeviceAssign : null,
                onPickElementForDevice:   node.NodeType == "Device" ? onPickElementForDevice : null,
                onRemoveSubDevice:        node.NodeType == "Device" ? onRemoveSubDevice : null,
                onToggleWireRouting:      (node.NodeType == "Loop" || node.NodeType == "SubCircuit") ? onToggleWireRouting : null,
                initialWireRoutingVisible: initialWireRoutingVisible,
                onAddSubCircuit:          (isSubDevice && node.NodeType == "Device") ? onAddSubCircuit : null,
                isSubDevice:              isSubDevice && node.NodeType == "Device",
                onDeleteSubCircuit:       node.NodeType == "SubCircuit" ? onDeleteSubCircuit : null,
                onPickMultipleForSubCircuit: node.NodeType == "SubCircuit" ? onPickMultipleForSubCircuit : null,
                onRemoveFromSubCircuit:   node.NodeType == "SubCircuitMember" ? onRemoveFromSubCircuit : null,
                onVDropPctChanged:        node.NodeType == "SubCircuit" ? onVDropPctChanged : null,
                initialVDropPct:          initialVDropPct,
                onAssignPsu:              availablePsus != null ? onAssignPsu : null,
                availablePsus:            availablePsus,
                initialPsu:               initialPsu,
                // Lighting: only wire callbacks on Loop nodes
                onAssignToLine:           node.NodeType == "Loop" ? onAssignToLine : null,
                onAssignInteractive:      node.NodeType == "Loop" ? onAssignInteractive : null,
                onHighlightLine:          node.NodeType == "Loop" ? onHighlightLine : null,
                onColorChange:            node.NodeType == "Loop" ? onColorChange : null,
                initialColorHex:          node.NodeType == "Loop"
                    ? LightingLinesColor?.GetColor(parentLabel, node.Label)
                    : null);

            // Count warnings for this entity
            foreach (var result in data.RuleResults)
            {
                if (result.EntityId != node.Id || result.Severity < Core.Rules.Severity.Warning) continue;
                vm.WarningCount++;
                if (result.Severity == Core.Rules.Severity.Error) vm.HasErrors = true;
            }

            // Add child count info and cable length for loops
            if (node.NodeType == "Loop")
            {
                string info = "";
                if (node.Properties.TryGetValue("DeviceCount", out string dc))
                    info = dc == "1" ? "(1 device)" : $"({dc} devices)";
                if (node.Properties.TryGetValue("CableLength", out string cl))
                    info += (info.Length > 0 ? "  " : "") + $"~{cl} m";
                if (info.Length > 0)
                    vm.SubInfo = info;
            }

            // SubCircuit summary info: device count + mA load + cable length
            if (node.NodeType == "SubCircuit")
            {
                node.Properties.TryGetValue("DeviceCount", out string scDc);
                node.Properties.TryGetValue("TotalMaAlarm", out string scMa);
                node.Properties.TryGetValue("CableLength",  out string scCl);
                string scInfo = string.IsNullOrEmpty(scDc) ? "" : $"{scDc} devices";
                if (!string.IsNullOrEmpty(scMa) && scMa != "0.0")
                    scInfo += (scInfo.Length > 0 ? "  " : "") + $"~{scMa} mA alarm";
                if (!string.IsNullOrEmpty(scCl))
                    scInfo += (scInfo.Length > 0 ? "  " : "") + $"~{scCl} m";
                if (scInfo.Length > 0)
                    vm.SubInfo = scInfo;
            }

            _allNodes.Add(vm);

            if (children.TryGetValue(node.Id, out var childIds))
            {
                // Collect child nodes, sort numerically by type-appropriate key,
                // then build their sub-trees.
                var childNodes = new List<(string id, Node node, int sortKey)>();
                foreach (string childId in childIds)
                {
                    if (nodeMap.TryGetValue(childId, out var childNode))
                    {
                        int key = GetNumericSortKey(childNode);
                        childNodes.Add((childId, childNode, key));
                    }
                }

                childNodes.Sort((a, b) => a.sortKey.CompareTo(b.sortKey));

                foreach (var (_, childNode, _) in childNodes)
                {
                    var childVm = BuildNodeTree(childNode, nodeMap, children, data, onSelect,
                                               onAssignConfig, onAssignWire,
                                               panelOptions, loopOptions, wireOptions,
                                               parentLabel: node.Label,
                                               unassignedOptions: unassignedOptions,
                                               onSubDeviceAssign: onSubDeviceAssign,
                                               onPickElementForDevice: onPickElementForDevice,
                                               onRemoveSubDevice: onRemoveSubDevice,
                                               onToggleWireRouting: onToggleWireRouting,
                                               onAddSubCircuit: onAddSubCircuit,
                                               onDeleteSubCircuit: onDeleteSubCircuit,
                                               onPickMultipleForSubCircuit: onPickMultipleForSubCircuit,
                                               onRemoveFromSubCircuit: onRemoveFromSubCircuit,
                                               onVDropPctChanged: onVDropPctChanged,
                                               isSubDevice: node.NodeType == "Device",
                                               onAssignPsu: onAssignPsu,
                                               psuOptions: psuOptions,
                                               onAssignToLine: onAssignToLine,
                                               onAssignInteractive: onAssignInteractive,
                                               onHighlightLine: onHighlightLine,
                                               onColorChange: onColorChange);
                    vm.Children.Add(childVm);
                    vm.WarningCount += childVm.WarningCount;
                    vm.HasErrors |= childVm.HasErrors;
                }
            }

            // A panel, loop or circuit shows the number its Checks page shows: some problems are not of one device
            if (data.Analysis != null
                && (node.NodeType == "Panel" || node.NodeType == "Loop" || node.NodeType == "SubCircuit"))
            {
                IReadOnlyList<HealthIssueItem> issues = data.Analysis.GetHealth(node.Id);
                if (issues.Count > 0)
                {
                    vm.WarningCount = issues.Sum(issue => issue.ProblemCount);
                    vm.HasErrors = issues.Any(issue => issue.Status == HealthStatus.Error);
                }
            }

            // Collect device ElementIds for this node so the write handler knows which elements to stamp
            if (node.NodeType == "Panel" || node.NodeType == "Loop")
                CollectDescendantDeviceIds(vm);

            // Auto-expand device nodes that have sub-device children
            if (node.NodeType == "Device" && vm.Children.Count > 0)
                vm.IsExpanded = true;

            return vm;
        }

        /// <summary>
        /// Filter the displayed topology to only show nodes in the specified set (and their ancestors).
        /// </summary>
        public void FilterToEntities(HashSet<string> entityIds)
        {
            _onlyEntities = entityIds;
            ApplyVisibility();
        }

        /// <summary>Clear the filter. A search that is on stays on.</summary>
        public void ClearFilter()
        {
            _onlyEntities = null;
            ApplyVisibility();
        }

        /// <summary>
        /// Populate DescendantDeviceElementIds on a panel/loop node by walking its children.
        /// </summary>
        private static void CollectDescendantDeviceIds(TopologyNodeViewModel vm)
        {
            foreach (var child in vm.Children)
            {
                if (child.NodeType == "Device" && child.GraphNode.RevitElementId.HasValue)
                    vm.DescendantDeviceElementIds.Add(child.GraphNode.RevitElementId.Value);
                else
                    CollectDescendantDeviceIds(child);
            }
        }

        /// <summary>Returns the IDs of all currently expanded nodes (for UI state persistence).</summary>
        public List<string> GetExpandedNodeIds()
            => _expandedBeforeSearch != null
                ? new List<string>(_expandedBeforeSearch)
                : _allNodes.Where(n => n.IsExpanded).Select(n => n.GraphNode.Id).ToList();

        /// <summary>Restores expand state for any node whose ID is in the provided set.
        /// Device nodes that were auto-expanded by BuildNodeTree (they have children) are
        /// left expanded even if they were not in the saved snapshot.</summary>
        public void RestoreExpandState(IEnumerable<string> ids)
        {
            var idSet = new HashSet<string>(ids ?? Enumerable.Empty<string>());
            // Merge any nodes explicitly scheduled to be expanded (e.g. host device after sub-device assign)
            if (_scheduledExpandIds.Count > 0)
            {
                foreach (var id in _scheduledExpandIds)
                    idSet.Add(id);
                _scheduledExpandIds.Clear();
            }
            _isApplyingProjection = true;
            try
            {
                foreach (var node in _allNodes)
                {
                    if (idSet.Contains(node.GraphNode.Id))
                        node.IsExpanded = true;
                    else if (node.NodeType == "Device" && node.Children.Count > 0)
                        node.IsExpanded = true; // keep auto-expand set by BuildNodeTree
                    else
                        node.IsExpanded = false;
                }
            }
            finally { _isApplyingProjection = false; }
            RebuildVisibleRows();
        }

        /// <summary>
        /// Returns a numeric sort key for a node.
        /// Loops:   parse the Loop number from the label ("Loop 3" → 3).
        /// Devices:  parse the Address property as an integer.
        /// Others:  fall back to parsing the label.
        /// Strings that contain no leading integer sort after all numeric values.
        /// </summary>
        private static int GetNumericSortKey(Node node)
        {
            // SubCircuits always sort after all Device children so they appear below
            // their host device (or host sub-device) in the rendered list.
            if (node.NodeType == "SubCircuit")
                return int.MaxValue;

            if (node.NodeType == "Device")
            {
                if (node.Properties.TryGetValue("Address", out string addr) && !string.IsNullOrWhiteSpace(addr))
                    return ParseLeadingInt(addr);
                // Fall back to label when address is absent
                return ParseLeadingInt(node.Label);
            }

            // Loop, Panel, Zone — sort by the first integer found in the label
            return ParseLeadingInt(node.Label);
        }

        /// <summary>
        /// Extracts the first contiguous run of digits from a string and returns
        /// it as an integer.  Returns int.MaxValue when no digit is found so that
        /// label-less items always sort to the end.
        /// </summary>
        private static int ParseLeadingInt(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return int.MaxValue;

            int start = -1;
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsDigit(text[i]))
                {
                    if (start < 0) start = i;
                }
                else if (start >= 0)
                {
                    // First run of digits ended
                    if (int.TryParse(text.Substring(start, i - start), out int v)) return v;
                    start = -1;
                }
            }

            // Digits ran to the end of the string
            if (start >= 0 && int.TryParse(text.Substring(start), out int val)) return val;

            return int.MaxValue;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    /// <summary>A device from the unassigned pool that can be dropped onto a host device.</summary>
    public class UnassignedDeviceOption
    {
        public string Label { get; }
        public long ElementId { get; }
        public UnassignedDeviceOption(string label, long elementId) { Label = label; ElementId = elementId; }
        public override string ToString() => Label;
    }

    /// <summary>
    /// ViewModel for a single node in the topology tree.
    /// </summary>
    public class TopologyNodeViewModel : ViewModelBase
    {
        public Node GraphNode { get; private set; }

        public string Label => GraphNode.Label;
        public string NodeType => GraphNode.NodeType;

        private bool _hasErrors;
        /// <summary>True when one of the problems is an error.</summary>
        public bool HasErrors
        {
            get => _hasErrors;
            set => SetField(ref _hasErrors, value);
        }

        private bool _isRevealRequested;
        /// <summary>Asks the tree to scroll to this row once.</summary>
        public bool IsRevealRequested
        {
            get => _isRevealRequested;
            set => SetField(ref _isRevealRequested, value);
        }

        private int _warningCount;
        /// <summary>Warnings and errors on this item and on everything under it.</summary>
        public int WarningCount
        {
            get => _warningCount;
            set => SetField(ref _warningCount, value);
        }

        private string _subInfo;
        public string SubInfo
        {
            get => _subInfo;
            set => SetField(ref _subInfo, value);
        }

        private bool _isVisible = true;
        public bool IsVisible
        {
            get => _isVisible;
            set => SetField(ref _isVisible, value);
        }

        private bool _isExpanded = false;
        public bool IsExpanded
        {
            get => _isExpanded;
            set => SetField(ref _isExpanded, value);
        }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetField(ref _isSelected, value);
        }

        public ICommand SelectCommand { get; }

        /// <summary>Config names available for this node type (Panel → panel configs, Loop → loop modules).</summary>
        public BulkObservableCollection<string> AvailableConfigs { get; } = new BulkObservableCollection<string>();

        /// <summary>Wire type names available (Loop nodes only).</summary>
        public BulkObservableCollection<string> AvailableWires { get; } = new BulkObservableCollection<string>();

        /// <summary>PSU names available for assignment (SubCircuit nodes only).</summary>
        public BulkObservableCollection<string> AvailablePsus { get; } = new BulkObservableCollection<string>();

        /// <summary>RevitElementIds of all leaf Device descendants — used for Revit parameter writes.</summary>
        public List<long> DescendantDeviceElementIds { get; } = new List<long>();

        /// <summary>Label of the direct parent node (e.g. panel name for a loop node).</summary>
        public string ParentLabel { get; private set; }

        private int _depth;
        /// <summary>Zero-based indentation in the flattened visible-row projection.</summary>
        public int Depth
        {
            get => _depth;
            internal set
            {
                if (SetField(ref _depth, value))
                    OnPropertyChanged(nameof(Indent));
            }
        }

        public System.Windows.Thickness Indent => new System.Windows.Thickness(Depth * 16, 0, 0, 0);

        private readonly Action<TopologyNodeViewModel> _onAssignConfig;
        private readonly Action<TopologyNodeViewModel> _onAssignWire;
        private readonly Action<TopologyNodeViewModel> _onAssignPsu;
        private readonly Action<TopologyNodeViewModel> _onPickElementForDevice;
        private readonly Action<TopologyNodeViewModel> _onToggleWireRouting;
        private readonly Action<TopologyNodeViewModel> _onVDropPctChanged;

        // ── Lighting line actions ──────────────────────────────────────
        private readonly Action<TopologyNodeViewModel> _onAssignToLine;
        private readonly Action<TopologyNodeViewModel> _onAssignInteractive;
        private readonly Action<TopologyNodeViewModel> _onHighlightLine;
        private readonly Action<TopologyNodeViewModel, string> _onColorChange;

        /// <summary>True only for Loop nodes in the Lighting module — shows Assign/Highlight buttons.</summary>
        public bool IsLightingLine => _onAssignToLine != null;

        private string _lineColorHex;
        /// <summary>Hex color string for this DALI line (used as dot tint + highlight color).</summary>
        public string LineColorHex
        {
            get => _lineColorHex;
            set
            {
                if (SetField(ref _lineColorHex, value))
                    _onColorChange?.Invoke(this, value);
            }
        }

        /// <summary>Silent setter — updates the binding without triggering the save callback.</summary>
        public void SetLineColorHexSilent(string value)
        {
            if (_lineColorHex == value) return;
            _lineColorHex = value;
            OnPropertyChanged(nameof(LineColorHex));
        }

        private static bool TryParseHexToWinFormsColor(string hex, out System.Drawing.Color color)
        {
            color = System.Drawing.Color.Empty;
            if (string.IsNullOrEmpty(hex)) return false;
            try
            {
                var wpfColor = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                color = System.Drawing.Color.FromArgb(wpfColor.R, wpfColor.G, wpfColor.B);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Assigns the current Revit selection to this DALI line.</summary>
        public ICommand AssignToLineCommand { get; private set; }

        /// <summary>Starts an interactive Revit pick session to assign elements to this line.</summary>
        public ICommand AssignInteractiveCommand { get; private set; }

        /// <summary>Highlights all elements on this line in the active Revit view.</summary>
        public ICommand HighlightLineCommand { get; private set; }

        /// <summary>Opens a color picker dialog to change this line's color.</summary>
        public ICommand PickColorCommand { get; private set; }

        private bool _isWireRoutingVisible;
        /// <summary>Whether 3-D wire routing model lines are currently shown for this loop.</summary>
        public bool IsWireRoutingVisible
        {
            get => _isWireRoutingVisible;
            set
            {
                if (SetField(ref _isWireRoutingVisible, value))
                    _onToggleWireRouting?.Invoke(this);
            }
        }

        /// <summary>Toggle wire routing visibility for this loop node.</summary>
        public ICommand ToggleWireRoutingCommand { get; }

        /// <summary>Set <see cref="IsWireRoutingVisible"/> without firing the callback (used to seed from store).</summary>
        public void SetWireRoutingVisibleSilent(bool value)
        {
            if (_isWireRoutingVisible == value) return;
            _isWireRoutingVisible = value;
            OnPropertyChanged(nameof(IsWireRoutingVisible));
        }

        private string _assignedConfig;
        /// <summary>The currently assigned config name. Setting this triggers a save + Revit write.</summary>
        public string AssignedConfig
        {
            get => _assignedConfig;
            set
            {
                if (SetField(ref _assignedConfig, value))
                    _onAssignConfig?.Invoke(this);
            }
        }

        private string _assignedWire;
        /// <summary>The currently assigned wire type name. Setting this triggers save + Revit write.</summary>
        public string AssignedWire
        {
            get => _assignedWire;
            set
            {
                if (SetField(ref _assignedWire, value))
                    _onAssignWire?.Invoke(this);
            }
        }

        private string _assignedPsu;
        /// <summary>The currently assigned PSU name (SubCircuit nodes only). Setting this triggers save + metrics rebuild.</summary>
        public string AssignedPsu
        {
            get => _assignedPsu;
            set
            {
                if (SetField(ref _assignedPsu, value))
                    _onAssignPsu?.Invoke(this);
            }
        }

        private double _vDropLimitPct;
        /// <summary>Max allowable V-drop as % of nominal supply voltage (SubCircuit only). Editable by the user.</summary>
        public double VDropLimitPct
        {
            get => _vDropLimitPct;
            set
            {
                // Clamp to a sensible range (1 %–50 %)
                double clamped = value < 1.0 ? 1.0 : value > 50.0 ? 50.0 : value;
                if (SetField(ref _vDropLimitPct, clamped))
                    _onVDropPctChanged?.Invoke(this);
            }
        }

        /// <summary>
        /// Updates <see cref="AssignedWire"/> silently — raises PropertyChanged so the
        /// combobox binding updates, but does NOT trigger the save/Revit-write callback.
        /// Used to sync the topology combobox when the diagram canvas changes.
        /// </summary>
        public void SetAssignedWireSilent(string value)
        {
            if (Equals(_assignedWire, value)) return;
            _assignedWire = value;
            OnPropertyChanged(nameof(AssignedWire));
        }

        public BulkObservableCollection<TopologyNodeViewModel> Children { get; }
            = new BulkObservableCollection<TopologyNodeViewModel>();

        public bool HasChildren => Children.Count > 0;
        public bool HasConfigOptions => AvailableConfigs.Count > 0;
        public bool HasWireOptions => AvailableWires.Count > 0;
        public bool HasPsuOptions => AvailablePsus.Count > 0;
        public bool HasWireRouting => NodeType == "Loop" || NodeType == "SubCircuit";
        public bool CanOpenAddSlot => (NodeType == "Device" && !IsSubDevice) || IsSubCircuit;
        public bool CanPickFromRevit => NodeType == "Device" && !IsSubDevice;
        public bool CanAddSubCircuit => NodeType == "Device" && IsSubDevice;
        /// <summary>True when there is something to do with this item besides looking at it.</summary>
        public bool HasActions => HasWireRouting || IsSubCircuitMember || NodeType == "Device";
        public bool ShowPickFromRevit => CanPickFromRevit && IsAddSlotOpen;
        public bool ShowPickMultipleForSubCircuit => IsSubCircuit && IsAddSlotOpen;

        // ── Sub-device assignment slot (Device nodes only) ────────────────────

        /// <summary>Unassigned devices available to assign beneath this device.</summary>
        public BulkObservableCollection<UnassignedDeviceOption> AvailableUnassigned { get; }
            = new BulkObservableCollection<UnassignedDeviceOption>();

        private bool _isAddSlotOpen;
        /// <summary>Whether the add-slot combobox row is visible beneath this device row.</summary>
        public bool IsAddSlotOpen
        {
            get => _isAddSlotOpen;
            set
            {
                if (SetField(ref _isAddSlotOpen, value))
                {
                    OnPropertyChanged(nameof(ShowPickFromRevit));
                    OnPropertyChanged(nameof(ShowPickMultipleForSubCircuit));
                }
            }
        }

        /// <summary>Toggles the add-slot row open/closed.</summary>
        public ICommand ToggleAddSlotCommand { get; private set; }

        /// <summary>Starts a Revit element pick session for this device.</summary>
        public ICommand PickFromRevitCommand { get; private set; }

        /// <summary>Removes this sub-device's Loop + Address assignment in Revit.</summary>
        public ICommand RemoveSubDeviceCommand { get; private set; }

        /// <summary>Creates a new SubCircuit attached to this device (Output Module) node.</summary>
        public ICommand AddSubCircuitCommand { get; private set; }

        /// <summary>Deletes this SubCircuit node (enabled on SubCircuit nodes only).</summary>
        public ICommand DeleteSubCircuitCommand { get; private set; }

        /// <summary>Opens a Revit multi-pick session to assign devices to this SubCircuit.</summary>
        public ICommand PickMultipleForSubCircuitCommand { get; private set; }

        /// <summary>Removes this member device from its parent SubCircuit (enabled on SubCircuitMember nodes only).</summary>
        public ICommand RemoveFromSubCircuitCommand { get; private set; }

        /// <summary>True when this node represents a member device listed under a SubCircuit.</summary>
        public bool IsSubCircuitMember => NodeType == "SubCircuitMember";

        private readonly Action<TopologyNodeViewModel, UnassignedDeviceOption> _onSubDeviceAssign;
        private int _subDeviceCount;

        /// <summary>Address suffix the next assigned sub-device will receive (e.g. "001.1").</summary>
        public string NextSubAddress
        {
            get
            {
                GraphNode.Properties.TryGetValue("Address", out string addr);
                return (addr ?? "") + "." + (_subDeviceCount + 1);
            }
        }

        private UnassignedDeviceOption _selectedUnassigned;
        /// <summary>The option the user picked in the add-slot combobox; fires the assign callback.</summary>
        public UnassignedDeviceOption SelectedUnassigned
        {
            get => _selectedUnassigned;
            set
            {
                if (SetField(ref _selectedUnassigned, value) && value != null)
                    _onSubDeviceAssign?.Invoke(this, value);
            }
        }

        /// <summary>
        /// Called by MainViewModel after the Revit write succeeds.
        /// Removes the assigned option from the combobox and resets selection.
        /// The refresh that follows will rebuild the node with the sub-device as a child.
        /// </summary>
        public void MarkSubDeviceAdded(UnassignedDeviceOption option)
        {
            _subDeviceCount++;
            OnPropertyChanged(nameof(NextSubAddress));
            AvailableUnassigned.Remove(option);
            // Reset selection without re-firing the callback
            _selectedUnassigned = null;
            OnPropertyChanged(nameof(SelectedUnassigned));
            // Do NOT close IsAddSlotOpen — the node is rebuilt on refresh anyway
        }

        /// <summary>
        /// Called after a successful "pick from Revit" assign.
        /// Increments the sub-device counter so NextSubAddress is correct if the user assigns again.
        /// </summary>
        public void IncrementSubDeviceCount()
        {
            _subDeviceCount++;
            OnPropertyChanged(nameof(NextSubAddress));
            // Do NOT close IsAddSlotOpen — the node is rebuilt on refresh anyway
        }

        /// <summary>
        /// True when this Device node is a sub-device (direct child of another Device).
        /// Controls visibility of the Add SubCircuit ("⎇") button on this row.
        /// </summary>
        public bool IsSubDevice { get; private set; }

        internal void ReplaceChildren(IReadOnlyList<TopologyNodeViewModel> children)
        {
            Children.ReplaceAll(children);
            OnPropertyChanged(nameof(HasChildren));
        }

        /// <summary>
        /// Copies refresh-derived values while preserving expansion, selection and transient UI state.
        /// Commands and callbacks remain stable because they route through this owning view-model.
        /// </summary>
        internal void UpdateProjection(TopologyNodeViewModel candidate)
        {
            GraphNode = candidate.GraphNode;
            ParentLabel = candidate.ParentLabel;
            IsSubDevice = candidate.IsSubDevice;
            WarningCount = candidate.WarningCount;
            HasErrors = candidate.HasErrors;
            SubInfo = candidate.SubInfo;
            AvailableConfigs.ReplaceAll(candidate.AvailableConfigs);
            AvailableWires.ReplaceAll(candidate.AvailableWires);
            AvailablePsus.ReplaceAll(candidate.AvailablePsus);
            AvailableUnassigned.ReplaceAll(candidate.AvailableUnassigned);
            DescendantDeviceElementIds.Clear();
            DescendantDeviceElementIds.AddRange(candidate.DescendantDeviceElementIds);
            _assignedConfig = candidate._assignedConfig;
            _assignedWire = candidate._assignedWire;
            _assignedPsu = candidate._assignedPsu;
            _vDropLimitPct = candidate._vDropLimitPct;
            _isWireRoutingVisible = candidate._isWireRoutingVisible;
            _lineColorHex = candidate._lineColorHex;
            OnPropertyChanged(nameof(GraphNode));
            OnPropertyChanged(nameof(Label));
            OnPropertyChanged(nameof(NodeType));
            OnPropertyChanged(nameof(ParentLabel));
            OnPropertyChanged(nameof(IsSubDevice));
            OnPropertyChanged(nameof(IsSubCircuitMember));
            OnPropertyChanged(nameof(IsSubCircuit));
            OnPropertyChanged(nameof(Icon));
            OnPropertyChanged(nameof(HasConfigOptions));
            OnPropertyChanged(nameof(HasWireOptions));
            OnPropertyChanged(nameof(HasPsuOptions));
            OnPropertyChanged(nameof(HasWireRouting));
            OnPropertyChanged(nameof(HasActions));
            OnPropertyChanged(nameof(CanOpenAddSlot));
            OnPropertyChanged(nameof(CanPickFromRevit));
            OnPropertyChanged(nameof(CanAddSubCircuit));
            OnPropertyChanged(nameof(ShowPickFromRevit));
            OnPropertyChanged(nameof(ShowPickMultipleForSubCircuit));
            OnPropertyChanged(nameof(AssignedConfig));
            OnPropertyChanged(nameof(AssignedWire));
            OnPropertyChanged(nameof(AssignedPsu));
            OnPropertyChanged(nameof(VDropLimitPct));
            OnPropertyChanged(nameof(IsWireRoutingVisible));
            OnPropertyChanged(nameof(LineColorHex));
            OnPropertyChanged(nameof(NextSubAddress));
        }

        public TopologyNodeViewModel(
            Node graphNode,
            Action<TopologyNodeViewModel> onSelect = null,
            Action<TopologyNodeViewModel> onAssignConfig = null,
            IReadOnlyList<string> availableConfigs = null,
            string initialAssignment = null,
            Action<TopologyNodeViewModel> onAssignWire = null,
            IReadOnlyList<string> availableWires = null,
            string initialWire = null,
            string parentLabel = null,
            IReadOnlyList<UnassignedDeviceOption> availableUnassigned = null,
            Action<TopologyNodeViewModel, UnassignedDeviceOption> onSubDeviceAssign = null,
            Action<TopologyNodeViewModel> onPickElementForDevice = null,
            Action<TopologyNodeViewModel> onRemoveSubDevice = null,
            Action<TopologyNodeViewModel> onToggleWireRouting = null,
            bool initialWireRoutingVisible = false,
            Action<TopologyNodeViewModel> onAddSubCircuit = null,
            Action<string> onDeleteSubCircuit = null,
            Action<TopologyNodeViewModel> onPickMultipleForSubCircuit = null,
            Action<TopologyNodeViewModel> onRemoveFromSubCircuit = null,
            bool isSubDevice = false,
            Action<TopologyNodeViewModel> onVDropPctChanged = null,
            double initialVDropPct = 16.7,
            Action<TopologyNodeViewModel> onAssignPsu = null,
            IReadOnlyList<string> availablePsus = null,
            string initialPsu = null,
            // Lighting-specific
            Action<TopologyNodeViewModel> onAssignToLine = null,
            Action<TopologyNodeViewModel> onAssignInteractive = null,
            Action<TopologyNodeViewModel> onHighlightLine = null,
            Action<TopologyNodeViewModel, string> onColorChange = null,
            string initialColorHex = null)
        {
            GraphNode   = graphNode ?? throw new ArgumentNullException(nameof(graphNode));
            IsSubDevice = isSubDevice;
            SelectCommand = new RelayCommand(_ => onSelect?.Invoke(this));
            _onAssignConfig         = onAssignConfig;
            _onAssignWire           = onAssignWire;
            _onAssignPsu            = onAssignPsu;
            _onSubDeviceAssign      = onSubDeviceAssign;
            _onPickElementForDevice = onPickElementForDevice;
            _onToggleWireRouting    = onToggleWireRouting;
            _onVDropPctChanged      = onVDropPctChanged;
            ParentLabel             = parentLabel;
            // Lighting
            _onAssignToLine    = onAssignToLine;
            _onAssignInteractive = onAssignInteractive;
            _onHighlightLine   = onHighlightLine;
            _onColorChange     = onColorChange;
            _lineColorHex      = initialColorHex ?? Modules.Lighting.LightingLineData.DefaultColor;
            AssignToLineCommand     = new RelayCommand(_ => _onAssignToLine?.Invoke(this),  _ => _onAssignToLine != null);
            AssignInteractiveCommand = new RelayCommand(_ => _onAssignInteractive?.Invoke(this), _ => _onAssignInteractive != null);
            HighlightLineCommand    = new RelayCommand(_ => _onHighlightLine?.Invoke(this), _ => _onHighlightLine != null);
            PickColorCommand = new RelayCommand(_ =>
            {
                if (_onColorChange == null) return;
                using (var dlg = new System.Windows.Forms.ColorDialog())
                {
                    // Seed with current color if parseable
                    if (TryParseHexToWinFormsColor(_lineColorHex, out var current))
                        dlg.Color = current;
                    dlg.FullOpen = true;
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                        LineColorHex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                }
            }, _ => _onColorChange != null);
            ToggleAddSlotCommand      = new RelayCommand(_ => IsAddSlotOpen = !IsAddSlotOpen);
            PickFromRevitCommand      = new RelayCommand(_ => { IsAddSlotOpen = false; _onPickElementForDevice?.Invoke(this); });
            PickMultipleForSubCircuitCommand = new RelayCommand(
                _ => { IsAddSlotOpen = false; onPickMultipleForSubCircuit?.Invoke(this); },
                _ => onPickMultipleForSubCircuit != null);
            RemoveSubDeviceCommand          = new RelayCommand(_ => onRemoveSubDevice?.Invoke(this), _ => onRemoveSubDevice != null);
            RemoveFromSubCircuitCommand     = new RelayCommand(_ => onRemoveFromSubCircuit?.Invoke(this), _ => onRemoveFromSubCircuit != null);
            ToggleWireRoutingCommand  = new RelayCommand(_ => IsWireRoutingVisible = !IsWireRoutingVisible);

            // SubCircuit commands
            AddSubCircuitCommand = new RelayCommand(
                _ => onAddSubCircuit?.Invoke(this),
                _ => onAddSubCircuit != null);   // always enabled for sub-device rows

            DeleteSubCircuitCommand = new RelayCommand(
                _ =>
                {
                    // Node ID is "subcircuit::{id}"
                    string scId = graphNode.Id.StartsWith("subcircuit::", StringComparison.OrdinalIgnoreCase)
                        ? graphNode.Id.Substring("subcircuit::".Length)
                        : graphNode.Id;
                    onDeleteSubCircuit?.Invoke(scId);
                },
                _ => onDeleteSubCircuit != null);

            // Populate config combobox options: blank entry first (= no assignment)
            if (availableConfigs != null && availableConfigs.Count > 0)
            {
                AvailableConfigs.Add(string.Empty);
                foreach (var c in availableConfigs)
                    AvailableConfigs.Add(c);
            }

            // Populate wire combobox options: blank entry first
            if (availableWires != null && availableWires.Count > 0)
            {
                AvailableWires.Add(string.Empty);
                foreach (var w in availableWires)
                    AvailableWires.Add(w);
            }

            // Populate PSU combobox options: blank entry first (SubCircuit nodes only)
            if (availablePsus != null && availablePsus.Count > 0)
            {
                AvailablePsus.Add(string.Empty);
                foreach (var p in availablePsus)
                    AvailablePsus.Add(p);
            }

            // Seed assignments without firing callbacks
            _assignedConfig   = initialAssignment ?? string.Empty;
            _assignedWire     = initialWire ?? string.Empty;
            _assignedPsu      = initialPsu ?? string.Empty;
            _vDropLimitPct    = initialVDropPct;
            _isWireRoutingVisible = initialWireRoutingVisible;

            // Populate unassigned pool (Device nodes only)
            if (availableUnassigned != null)
            {
                foreach (var opt in availableUnassigned)
                    AvailableUnassigned.Add(opt);
            }
        }

        /// <summary>Returns a display icon path or character based on node type.</summary>
        public string Icon
        {
            get
            {
                switch (NodeType)
                {
                    case "Panel": return "ServerNetwork";
                    case "Loop": return "VectorPolyline";
                    case "Zone": return "MapMarkerRadius";
                    case "Device": return "AccessPoint";
                    case "SubCircuit": return "VectorLink";
                    default: return "CircleOutline";
                }
            }
        }

        /// <summary>True when this node represents a SubCircuit (one-way NAC branch).</summary>
        public bool IsSubCircuit => NodeType == "SubCircuit";
    }
}
