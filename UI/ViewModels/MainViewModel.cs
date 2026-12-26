using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using MaterialDesignThemes.Wpf;
using Pulse.Core.Boq;
using Pulse.Core.Coordination;
using Pulse.Core.Diagnostics;
using Pulse.Core.Logging;
using Pulse.Core.Modules;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Rules;
using Pulse.Core.Settings;
using Pulse.Core.Graph;
using Pulse.Modules.FireAlarm;
using Pulse.Modules.Lighting;
using Pulse.Revit.Services;
using Pulse.UI;
using Pulse.UI.Boq;

namespace Pulse.UI.ViewModels
{
    /// <summary>
    /// Root ViewModel for the Pulse main window.
    /// Owns UI bindings and commands; delegates orchestration to extracted services:
    ///   - <see cref="PulseAppController"/>               — module registry, active module, settings state
    ///   - <see cref="RefreshPipeline"/>                   — collect/build/evaluate via ExternalEvent
    ///   - <see cref="SelectionHighlightFacade"/>          — select/highlight/reset in Revit
    ///   - <see cref="StorageFacade"/>                     — safe ES and JSON persistence
    ///   - <see cref="TopologyAssignmentsService"/>        — per-document assignment lifecycle
    ///   - <see cref="SymbolMappingOrchestrator"/>         — custom symbol library + mapping
    ///   - <see cref="DiagramFeatureService"/>             — diagram wire orchestration
    /// </summary>
    public partial class MainViewModel : ViewModelBase
    {
        private readonly UIApplication _uiApp;

        // ── Orchestration services ───────────────────────────────────────────
        private readonly PulseAppController _appController;
        private readonly RefreshPipeline _refreshPipeline;
        private readonly RevitRefreshCoordinator _refreshCoordinator;
        private readonly SelectionHighlightFacade _selectionFacade;
        private readonly StorageFacade _storageFacade;
        private readonly IConfigurationSnapshotProvider _configurationSnapshots;
        private ConfigurationSnapshot _activeRefreshConfiguration;
        private long _standaloneRefreshRevision;
        private long _routingRevision;
        private bool _wireAnalysisInvalidationPending;
        private Node _pendingTopologySelection;
        private bool _topologySelectionUpdateQueued;

        // ── Feature services ─────────────────────────────────────────────────
        private readonly TopologyAssignmentsService _assignmentsService;
        private readonly FireAlarmSubCircuitService _scService;
        private readonly FireAlarmDeviceRoleService _roleService;
        private readonly SymbolMappingOrchestrator _symbolOrchestrator;
        private readonly DiagramFeatureService _diagramFeatureService;
        private readonly BoqSettingsService _boqSettingsService;
        private readonly Modules.Lighting.LightingLinesColorService _linesColorService;
        private readonly Modules.Lighting.LightingDeviceDatabaseService _deviceCatalogService;

        // ── BOQ state ────────────────────────────────────────────────────────
        private BoqSettings _boqSettings;
        private BoqWindow   _boqWindow;

        /// <summary>Compatibility shortcut — returns the live store from the assignments service.</summary>
        private TopologyAssignmentsStore _topologyAssignments => _assignmentsService.Store;

        /// <summary>
        /// When set, OnDataCollected will check whether this element ID was collected
        /// and produce a diagnostic status message so the user knows exactly why a
        /// sub-device assignment did or did not appear in the tree.
        /// </summary>
        private long? _pendingSubDeviceElementId;

        // Child ViewModels
        public TopologyViewModel Topology { get; }
        public InspectorViewModel Inspector { get; }
        public DiagramViewModel Diagram { get; }
        public MetricsPanelViewModel Metrics { get; }

        // Commands
        public ICommand RefreshCommand { get; }
        public ICommand ResetOverridesCommand { get; }
        public ICommand FilterWarningsCommand { get; }
        public ICommand OpenSettingsCommand { get; }
        public ICommand OpenDeviceConfiguratorCommand { get; }
        public ICommand OpenSymbolMappingCommand { get; }
        public ICommand OpenBOQCommand { get; }
        public ICommand OpenLightingDeviceManagerCommand { get; }

        // Status
        private string _statusText = "Ready";
        public string StatusText
        {
            get => _statusText;
            set => SetField(ref _statusText, value);
        }

        private int _totalDevices;
        public int TotalDevices
        {
            get => _totalDevices;
            set => SetField(ref _totalDevices, value);
        }

        private int _totalWarnings;
        public int TotalWarnings
        {
            get => _totalWarnings;
            set => SetField(ref _totalWarnings, value);
        }

        private int _totalErrors;
        public int TotalErrors
        {
            get => _totalErrors;
            set => SetField(ref _totalErrors, value);
        }

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            set
            {
                SetField(ref _isLoading, value);
                RelayCommand.RaiseCanExecuteChanged();
            }
        }

        private bool _showWarningsOnly;
        public bool ShowWarningsOnly
        {
            get => _showWarningsOnly;
            set
            {
                if (SetField(ref _showWarningsOnly, value))
                {
                    ApplyFilter();
                }
            }
        }

        private string _activeModuleName = "Fire Alarm";
        public string ActiveModuleName
        {
            get => _activeModuleName;
            set => SetField(ref _activeModuleName, value);
        }

        private PackIconKind _moduleIconKind = PackIconKind.Fire;
        public PackIconKind ModuleIconKind
        {
            get => _moduleIconKind;
            set => SetField(ref _moduleIconKind, value);
        }

        private bool _isLightingModule;
        /// <summary>True for the Lighting module, whose DALI devices have a window of their own.</summary>
        public bool IsLightingModule
        {
            get => _isLightingModule;
            private set => SetField(ref _isLightingModule, value);
        }

        private static PackIconKind IconForModule(string moduleId) =>
            string.Equals(moduleId, "Lighting", StringComparison.OrdinalIgnoreCase)
                ? PackIconKind.LightbulbOn
                : PackIconKind.Fire;

        // Owner window — set via Initialize() so settings dialog can use it as parent
        private Window _ownerWindow;

        /// <summary>
        /// Synchronously flush in-memory assignments and diagram visibility directly to
        /// Extensible Storage. Call from the Revit API thread (IExternalCommand.Execute)
        /// before creating a new window — ensures the new instance reads up-to-date data
        /// instead of whatever stale state was last written by an async ExternalEvent.
        /// </summary>
        internal void FlushPendingToRevit(Document doc)
        {
            if (doc == null) return;
            _storageFacade.SyncWriteTopologyAssignments(doc, _assignmentsService.Store);
            _assignmentsService.MarkCurrentPersisted();
            _storageFacade.SyncWriteDiagramSettings(doc, Diagram.Visibility);
        }

        internal void FlushPendingAssignments()
        {
            _assignmentsService.FlushPending();
        }

        public MainViewModel(UIApplication uiApp, string initialModuleId = null)
        {
            _uiApp = uiApp ?? throw new ArgumentNullException(nameof(uiApp));

            // Disabled unless PULSE_PERF_TRACE=1/true/yes is set before Revit starts.
            PerformanceTrace.ConfigureFromEnvironment(new DebugLogger("Pulse.Performance"));
            _configurationSnapshots = ConfigurationSnapshotProvider.Shared;

            // ── Initialise orchestration services ────────────────────────────
            _appController = new PulseAppController();

            // Use reflection-based module discovery with manual fallback.
            // The fallback list ensures that if reflection fails to find
            // module definitions, the modules are still registered.
            var fallback = new IModuleDefinition[]
            {
                new FireAlarmModuleDefinition(),
                new Modules.Lighting.LightingModuleDefinition()
            };
            _appController.DiscoverModules(fallback);

            // Activate the requested module (if specified and found)
            if (!string.IsNullOrEmpty(initialModuleId))
                _appController.SetActiveModule(initialModuleId);

            ActiveModuleName = _appController.ActiveModule.DisplayName;
            ModuleIconKind = IconForModule(_appController.ActiveModule.ModuleId);
            IsLightingModule = string.Equals(
                _appController.ActiveModule.ModuleId, "Lighting", StringComparison.OrdinalIgnoreCase);

            _refreshPipeline = new RefreshPipeline(uiApp);
            _selectionFacade = new SelectionHighlightFacade();
            _storageFacade = new StorageFacade(uiApp);
            _refreshCoordinator = new RevitRefreshCoordinator(
                Application.Current.Dispatcher,
                StartRefresh,
                ApplyLocalRefresh);
            _refreshCoordinator.StateChanged += () =>
            {
                IsLoading = _refreshCoordinator.IsRunning || _refreshCoordinator.HasPending;
                if (IsLoading)
                    StatusText = _refreshCoordinator.IsRunning
                        ? "Reading the model…"
                        : "Reading the model again…";
            };

            // ── Feature services ─────────────────────────────────────────
            _assignmentsService = new TopologyAssignmentsService
            {
                SaveRequested = (store, onSaved, onError) =>
                    _storageFacade.SaveTopologyAssignments(store, onSaved, onError)
            };
            _scService = new FireAlarmSubCircuitService(_assignmentsService);
            _roleService = new FireAlarmDeviceRoleService(_assignmentsService);
            _symbolOrchestrator = new SymbolMappingOrchestrator(_configurationSnapshots);
            _diagramFeatureService = new DiagramFeatureService(_appController);
            _boqSettingsService = new BoqSettingsService(_storageFacade);
            _linesColorService = new Modules.Lighting.LightingLinesColorService(_assignmentsService);
            _deviceCatalogService = new Modules.Lighting.LightingDeviceDatabaseService();

            // Create child ViewModels
            Topology  = new TopologyViewModel(_configurationSnapshots);
            Topology.SubCircuitService = _scService;
            Topology.LightingLinesColor = _linesColorService;
            Inspector = new InspectorViewModel();
            Inspector.SubCircuitService = _scService;
            Inspector.CurrentDrawValueCommitted += OnCurrentDrawValueCommitted;
            Inspector.SubCircuitLabelCommitted  += OnSubCircuitLabelCommitted;
            Inspector.VDropLimitPctCommitted    += OnInspectorVDropPctCommitted;
            Inspector.CableTempCommitted        += OnInspectorCableTempCommitted;
            Inspector.EolResistorCommitted      += OnInspectorEolResistorCommitted;
            Topology.SubDeviceAssignRequested      += OnSubDeviceAssignRequested;
            Topology.PickElementForDeviceRequested += OnPickElementForDeviceRequested;
            Topology.SubDeviceRemoveRequested      += OnSubDeviceRemoveRequested;

            // SubCircuit CRUD events
            Topology.CreateSubCircuitRequested          += OnCreateSubCircuitRequested;
            Topology.DeleteSubCircuitRequested          += OnDeleteSubCircuitRequested;
            Topology.PickMultipleForSubCircuitRequested  += OnPickMultipleForSubCircuitRequested;
            Topology.RemoveFromSubCircuitRequested       += OnRemoveFromSubCircuitRequested;

            // Lighting line events
            Topology.LightingLineAssignRequested      += OnLightingLineAssignRequested;
            Topology.LightingLinePickAssignRequested  += OnLightingLinePickAssignRequested;
            Topology.LightingLineHighlightRequested   += OnLightingLineHighlightRequested;
            Topology.LightingLineColorChangeRequested += OnLightingLineColorChangeRequested;
            Diagram   = new DiagramViewModel(_configurationSnapshots);
            Diagram.OverlayElementSelected = elementId =>
                _selectionFacade.SelectElement(elementId);

            // Metrics panel ViewModel — highlight callback is wired here so it can
            // reach the SelectionHighlightFacade without coupling the ViewModel to Revit.
            Metrics = new MetricsPanelViewModel();
            Metrics.SubCircuitService = _scService;
            Metrics.HighlightElementsRequested = ids =>
                _selectionFacade.HighlightElements(ids ?? System.Linq.Enumerable.Empty<long>());
            Metrics.Toggle3DRoutingRequested = () =>
            {
                var vm = Topology.SelectedNode;
                if (vm?.NodeType == "Loop" || vm?.NodeType == "SubCircuit")
                    vm.IsWireRoutingVisible = !vm.IsWireRoutingVisible;
                else
                    Say("Choose a loop or a NAC circuit first, then its cable route can be drawn in the model.");
            };
            Metrics.OpenBOQRequested = ExecuteOpenBOQ;

            // Wire up topology selection events
            Topology.NodeSelected     += OnTopologyNodeSelected;

            // Guard config-assignment wiring with capability check
            if (_appController.HasCapability(ModuleCapabilities.ConfigAssignment))
                Topology.ConfigAssigned += OnTopologyConfigAssigned;

            // Guard wire-assignment wiring with capability check
            if (_appController.HasCapability(ModuleCapabilities.Wiring))
                Topology.WireAssigned += OnTopologyWireAssigned;
            Topology.WireAnalysisInvalidated += () =>
                _wireAnalysisInvalidationPending = true;

            // PSU assignment on SubCircuit nodes — save + rebuild metrics
            Topology.PsuAssigned += OnPsuAssigned;

            // SubCircuit V-drop limit percentage edited by user → rebuild metrics
            Topology.VDropPctChanged += _ =>
                RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);

            // Per-loop wire routing toggle (draw/clear model lines)
            Topology.WireRoutingToggled += OnWireRoutingToggled;

            // Wire diagram visibility saves (guarded by Diagram capability)
            if (_appController.HasCapability(ModuleCapabilities.Diagram))
            {
                Diagram.VisibilityChanged = () =>
                {
                    _storageFacade.SaveDiagramSettings(Diagram.Visibility);
                    RequestRefresh(RefreshReason.DiagramOnly);
                };
            }

            // Wire topology assignment saves (panel/loop configs, flip states, etc.)
            Action saveAssignments = () =>
            {
                _assignmentsService.RequestSave();
                if (_wireAnalysisInvalidationPending)
                {
                    _wireAnalysisInvalidationPending = false;
                    RebuildSharedAnalysis(wireSelectionOnly: true);
                    Metrics.RebuildMetrics();
                    Diagram.LoadOverlayData(
                        _appController.CurrentData,
                        _topologyAssignments,
                        _configurationSnapshots.GetSnapshot().DeviceConfig);
                }
                else
                {
                    RequestRefresh(RefreshReason.AssignmentsChanged);
                }
            };
            Topology.AssignmentsSaveRequested = saveAssignments;
            Diagram.AssignmentsSaveRequested = saveAssignments;

            // Wire diagram wire-assignment writes (guarded by Wiring capability)
            if (_appController.HasCapability(ModuleCapabilities.Wiring))
                Diagram.WireAssigned = OnDiagramWireAssigned;

            // Create commands
            RefreshCommand = new RelayCommand(ExecuteRefresh);
            ResetOverridesCommand = new RelayCommand(ExecuteResetOverrides);
            FilterWarningsCommand = new RelayCommand(_ => ShowWarningsOnly = !ShowWarningsOnly);
            OpenSettingsCommand = new RelayCommand(ExecuteOpenSettings);
            OpenDeviceConfiguratorCommand = new RelayCommand(ExecuteOpenDeviceConfigurator);
            OpenSymbolMappingCommand = new RelayCommand(
                ExecuteOpenSymbolMapping,
                () => _appController.HasCapability(ModuleCapabilities.SymbolMapping));
            OpenBOQCommand = new RelayCommand(ExecuteOpenBOQ);
            OpenLightingDeviceManagerCommand = new RelayCommand(ExecuteOpenLightingDeviceManager);
            CreateGuidanceCommands();

            // Load previously saved settings from Extensible Storage (we are on the API thread here)
            LoadInitialSettings(uiApp.ActiveUIDocument?.Document);
        }

        /// <summary>
        /// Call this from the View's code-behind immediately after setting DataContext.
        /// Stores a reference to the parent window used to position the settings dialog.
        /// </summary>
        public void Initialize(Window owner)
        {
            _ownerWindow = owner;
        }

        /// <summary>
        /// Switch the active module at runtime (e.g. when the user clicks a different
        /// ribbon button while the Pulse window is already open).
        /// Reloads settings and triggers a refresh for the new module.
        /// </summary>
        public void SwitchModule(string moduleId)
        {
            if (string.IsNullOrEmpty(moduleId)) return;
            if (string.Equals(_appController.ActiveModule?.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase))
                return;

            if (!_appController.SetActiveModule(moduleId))
                return;

            // An open parameter window belongs to the module that was left
            _settingsWindow?.Close();
            ForgetUndo();
            _dismissedSteps.Clear();
            Topology.SearchText = string.Empty;

            ActiveModuleName = _appController.ActiveModule.DisplayName;
            ModuleIconKind = IconForModule(_appController.ActiveModule.ModuleId);
            IsLightingModule = string.Equals(
                _appController.ActiveModule.ModuleId, "Lighting", StringComparison.OrdinalIgnoreCase);
            LoadInitialSettings(_uiApp.ActiveUIDocument?.Document);
            RequestRefresh(RefreshReason.SettingsChanged);
        }

        /// <summary>
        /// Execute a data refresh from Revit.
        /// Delegates to <see cref="RefreshPipeline"/> which runs via ExternalEvent.
        /// </summary>
        private void ExecuteRefresh()
        {
            RequestRefresh(RefreshReason.ModelChanged);
        }

        private void RequestRefresh(RefreshReason reason)
        {
            if (_appController.ActiveModule == null) return;
            bool cancelActive = _refreshCoordinator.IsRunning
                && (reason & (RefreshReason.ModelChanged
                    | RefreshReason.SettingsChanged
                    | RefreshReason.RoutingChanged)) != 0;
            _refreshCoordinator.Request(reason);
            if (cancelActive)
                _refreshPipeline.CancelActiveCoordinated();
        }

        private void ApplyLocalRefresh(RefreshReason reason)
        {
            if ((reason & RefreshReason.MetricsOnly) != 0
                || (reason & RefreshReason.AssignmentsChanged) != 0)
            {
                RebuildSharedAnalysis();
                Metrics.RebuildMetrics();
                UpdateNextStep();
            }

            if ((reason & (RefreshReason.DiagramOnly | RefreshReason.AssignmentsChanged)) != 0)
            {
                Diagram.LoadAssignments(_topologyAssignments);
                Diagram.LoadLevelElevationOffsets(_topologyAssignments);
                if (_appController.CurrentData != null)
                    Diagram.LoadOverlayData(
                        _appController.CurrentData,
                        _topologyAssignments,
                        _configurationSnapshots.GetSnapshot().DeviceConfig);
            }
        }

        private void RebuildSharedAnalysis(bool wireSelectionOnly = false)
        {
            ModuleData data = _appController.CurrentData;
            if (data == null) return;

            ConfigurationSnapshot configuration = _configurationSnapshots.GetSnapshot();
            long dataRevision = data.Analysis?.Key?.DataRevision ?? 0;
            using (PerformanceScope scope = PerformanceTrace.Start(
                "Analysis.AssignmentsRebuild"))
            {
                SystemAnalysisKey key = new SystemAnalysisKey(
                    dataRevision,
                    _assignmentsService.LatestRevision,
                    configuration.Revision,
                    _routingRevision);
                data.Analysis = wireSelectionOnly && data.Analysis != null
                    ? SystemAnalysisSnapshotBuilder.RebuildForWireSelection(
                        data.Analysis,
                        data,
                        _topologyAssignments.Clone(),
                        configuration,
                        key)
                    : data.Analysis == null
                    ? SystemAnalysisSnapshotBuilder.Build(
                        data,
                        _topologyAssignments.Clone(),
                        configuration,
                        key)
                    : SystemAnalysisSnapshotBuilder.RebuildForAssignments(
                        data.Analysis,
                        data,
                        _topologyAssignments.Clone(),
                        configuration,
                        key);
                Metrics.UseAnalysisSnapshot(data.Analysis);
                UpdateProblemCounts();
                scope.SetCounter("capacitySlices", data.Analysis.CapacityByEntityId.Count);
                scope.SetCounter("healthSlices", data.Analysis.HealthByScopeId.Count);
            }
        }

        private void StartRefresh(RefreshRun run)
        {
            if (_appController.ActiveModule == null)
            {
                _refreshCoordinator.Fail(run.Revision, null);
                return;
            }

            _activeRefreshConfiguration = _configurationSnapshots.GetSnapshot(
                checkForExternalChanges: true);

            _refreshPipeline.Execute(
                run.Revision,
                _appController.ActiveModule,
                _appController.ActiveSettings,
                _activeRefreshConfiguration,
                _topologyAssignments,
                snapshot =>
                {
                    _refreshCoordinator.Complete(
                        run.Revision,
                        () =>
                        {
                            try
                            {
                                OnDataCollected(snapshot);
                            }
                            catch (Exception ex)
                            {
                                StatusText = "Pulse could not show what it read: " + ex.Message;
                            }
                        });
                },
                ex =>
                {
                    _refreshCoordinator.Fail(
                        run.Revision,
                        () => StatusText = $"Pulse could not read the model: {ex.Message}");
                },
                () => _refreshCoordinator.Fail(run.Revision, null),
                ParameterExtractionPlan.Create(
                    _appController.ActiveSettings,
                    _boqSettings),
                assignmentRevision: _assignmentsService.LatestRevision,
                routingRevision: _routingRevision,
                reusableAnalysis: run.Reason == RefreshReason.RoutingChanged
                    ? _appController.CurrentData?.Analysis
                    : null);
        }

        /// <summary>
        /// Called when the module collector completes successfully.
        /// Updates the topology view, inspector, and status.
        /// </summary>
        private void OnDataCollected(UiRefreshSnapshot snapshot)
        {
            using (PerformanceScope scope = PerformanceTrace.Start("UI.ApplyRefreshSnapshot"))
            {
                _activeRefreshConfiguration = snapshot.Configuration;
                ApplyAssignmentCleanups(snapshot.AssignmentCleanups);
                ModuleData data = snapshot.Data;
                OnDataCollectedCore(data, snapshot.Configuration);
                var fa = data?.GetPayload<FireAlarmPayload>();
                var lg = data?.GetPayload<LightingPayload>();
                scope.SetCounter("devices", fa?.Devices?.Count ?? lg?.Devices?.Count ?? 0);
                scope.SetCounter("panels", fa?.Panels?.Count ?? lg?.Controllers?.Count ?? 0);
                scope.SetCounter("loops", fa?.Loops?.Count ?? lg?.Lines?.Count ?? 0);
                scope.SetCounter("nodes", data?.Nodes?.Count ?? 0);
                scope.SetCounter("edges", data?.Edges?.Count ?? 0);
            }
        }

        /// <summary>
        /// Applies worker-computed cleanup only when the live assignment value still matches
        /// the captured value. This prevents a completed refresh from overwriting a user edit.
        /// </summary>
        private void ApplyAssignmentCleanups(
            IReadOnlyList<AssignmentCleanup> cleanups)
        {
            if (cleanups == null || cleanups.Count == 0) return;

            bool changed = false;
            foreach (AssignmentCleanup cleanup in cleanups)
            {
                string currentValue;
                if (!_topologyAssignments.ModuleBlobs.TryGetValue(
                        cleanup.ModuleBlobKey,
                        out currentValue)
                    || !string.Equals(
                        currentValue,
                        cleanup.ExpectedValue,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                _topologyAssignments.ModuleBlobs[cleanup.ModuleBlobKey] =
                    cleanup.ReplacementValue;
                changed = true;
            }

            if (!changed) return;

            _scService.OnStoreLoaded();
            _roleService.OnStoreLoaded();
            _assignmentsService.RequestSave();
        }

        private void OnDataCollectedCore(
            ModuleData data,
            ConfigurationSnapshot configuration)
        {
            _appController.OnRefreshCompleted(data);

            // NOTE: _topologyAssignments is intentionally NOT reloaded from
            // RefreshedAssignments here. The in-memory store is the source of truth:
            // it is loaded from ES once in LoadInitialSettings and kept up to date by
            // every assignment mutation (panel config, loop module, wire, flip, etc.).
            // Overwriting it from an async ES read would lose any assignments the user
            // made between the last save event firing and this refresh completing.

            // Update statistics
            var fa = data.GetPayload<FireAlarmPayload>();
            var lg = data.GetPayload<LightingPayload>();
            TotalDevices = fa?.Devices?.Count ?? lg?.Devices?.Count ?? 0;
            UpdateProblemCounts();

            // Update topology (assignments must be set before LoadFromModuleData builds the tree)
            // Capture expand state from live memory before rebuilding (disk copy may be stale).
            bool isFirstLoad = Topology.RootNodes.Count == 0;
            var previouslyExpandedIds = Topology.GetExpandedNodeIds();
            Topology.LoadAssignments(_topologyAssignments);
            Topology.LoadFromModuleData(data, configuration);
            ICollection<string> idsToRestore = previouslyExpandedIds.Count > 0
                ? (ICollection<string>)previouslyExpandedIds
                : UiStateService.Load().ExpandedNodeIds ?? new HashSet<string>();
            Topology.RestoreExpandState(idsToRestore);
            // A project that is opened for the first time shows its loops, not only the names of the panels
            if (isFirstLoad && !idsToRestore.Any(Topology.Contains))
                Topology.ExpandRoots();

            // Update diagram levels and panels
            var devStore = configuration.DeviceConfig;
            Inspector.DeviceStore = devStore;
            Inspector.AssignmentsStore = _topologyAssignments;
            Diagram.LoadLevels(data.Levels);
            Diagram.LoadAssignments(_topologyAssignments);
            Diagram.LoadLevelElevationOffsets(_topologyAssignments);
            Diagram.LoadConfigurationSnapshot(configuration);

            // Module-specific diagram population
            var panels = fa?.Panels ?? lg?.Controllers ?? new System.Collections.Generic.List<Pulse.Core.SystemModel.Panel>();
            var loops  = fa?.Loops  ?? lg?.Lines       ?? new System.Collections.Generic.List<Pulse.Core.SystemModel.Loop>();
            Diagram.LoadDeviceRoles(_roleService.Roles);
            Diagram.IsFireAlarm = fa != null;
            Diagram.LoadPanels(panels, loops, devStore);

            // Populate SubCircuit diagram blocks (additive — no-op if no SubCircuits exist)
            Diagram.LoadSubCircuits(fa?.SubCircuits ?? new System.Collections.Generic.List<Pulse.Modules.FireAlarm.SubCircuit>(), fa?.Devices ?? new System.Collections.Generic.List<Pulse.Core.SystemModel.AddressableDevice>(), panels, loops);
            Diagram.LoadOverlayData(data, _topologyAssignments, devStore);

            // Refresh metrics panel with the new data
            Metrics.Refresh(data, _topologyAssignments, devStore, configuration);

            // The details show what the model says now, and nothing when the element is gone or belongs to another module
            Node shown = Topology.SelectedNode?.GraphNode;
            if (shown == null) Inspector.Clear();
            else if (!Inspector.IsEditing) Inspector.LoadNode(shown, data);

            SayModelRead();
            if (_pendingSubDeviceElementId.HasValue)
            {
                long addedId = _pendingSubDeviceElementId.Value;
                _pendingSubDeviceElementId = null;
                StatusText = DescribeAddedSubDevice(data, addedId);
            }

            UpdateNextStep();

            // Apply current filter
            ApplyFilter();

            // Restore wire routing lines for any loops that were visible before
            RestoreWireRoutingFromStore();

        }

        /// <summary>
        /// Says whether a device that was put under another one is there now, and if not, what stands in the way.
        /// </summary>
        private string DescribeAddedSubDevice(ModuleData data, long elementId)
        {
            var devices = data.GetPayload<FireAlarmPayload>()?.Devices;
            var added = devices?.FirstOrDefault(device => device.RevitElementId == elementId);
            if (added == null)
                return "The device you picked is not in the category Pulse reads. Choose its category under Parameters.";

            string addressParameter =
                _appController.ActiveSettings?.GetRevitParameterName(FireAlarmParameterKeys.Address);
            if (string.IsNullOrEmpty(added.Address) || added.Address.IndexOf('.') < 0)
                return $"The address of {added.DisplayName} was not saved. "
                     + $"Check that its family has the parameter \u201c{addressParameter}\u201d and that it can be edited.";

            string parentId = data.Edges.FirstOrDefault(edge => edge.TargetId == added.EntityId)?.SourceId;
            var parent = devices.FirstOrDefault(device => device.EntityId == parentId);
            return parent != null
                ? $"{added.DisplayName} is now under {parent.DisplayName}."
                : $"{added.DisplayName} has the address {added.Address}, but no device with the address before the dot was found on its loop.";
        }

        /// <summary>
        /// Handle topology node selection — update inspector and select in Revit.
        /// </summary>
        private void OnTopologyNodeSelected(Node node)
        {
            _pendingTopologySelection = node;
            if (_topologySelectionUpdateQueued) return;
            _topologySelectionUpdateQueued = true;
            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                _topologySelectionUpdateQueued = false;
                Node pending = _pendingTopologySelection;
                _pendingTopologySelection = null;
                ApplyTopologyNodeSelection(pending);
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void ApplyTopologyNodeSelection(Node node)
        {
            if (node == null)
            {
                Inspector.Clear();
                ConfigurationSnapshot configuration = _configurationSnapshots.GetSnapshot();
                Metrics.LoadNode(null, _appController.CurrentData, _topologyAssignments,
                    configuration.DeviceConfig, configuration);
                return;
            }

            Inspector.LoadNode(node, _appController.CurrentData);
            ConfigurationSnapshot currentConfiguration = _configurationSnapshots.GetSnapshot();
            Metrics.LoadNode(node, _appController.CurrentData, _topologyAssignments,
                currentConfiguration.DeviceConfig, currentConfiguration);

            // If the node has a Revit element, select it in the model
            if (node.RevitElementId.HasValue)
            {
                _selectionFacade.SelectElement(
                    node.RevitElementId.Value,
                    GetNeighbourIds(node));
            }
        }

        /// <summary>
        /// For a Device node, returns the Revit element IDs of the previous and
        /// next device on the same loop (sorted by numeric address).
        /// Returns an empty list for non-device nodes or when no neighbours exist.
        /// </summary>
        private List<long> GetNeighbourIds(Node node)
        {
            var result = new List<long>();
            var currentData = _appController.CurrentData;

            if (currentData == null || node.NodeType != "Device") return result;

            // Try FireAlarm payload first, then Lighting
            var currentFa = currentData.GetPayload<FireAlarmPayload>();
            var currentLg = currentData.GetPayload<LightingPayload>();
            var allDevices = currentFa?.Devices ?? currentLg?.Devices;
            if (allDevices == null) return result;

            // Find the device entry matching this node
            var device = allDevices.Find(
                d => d.RevitElementId.HasValue && d.RevitElementId.Value == node.RevitElementId.Value);
            if (device == null) return result;

            // Get all sibling devices on the same loop, sorted by numeric address
            var siblings = allDevices
                .FindAll(d => d.LoopId == device.LoopId && d.RevitElementId.HasValue);

            siblings.Sort((a, b) => ParseAddress(a.Address).CompareTo(ParseAddress(b.Address)));

            int idx = siblings.FindIndex(d => d.RevitElementId.Value == node.RevitElementId.Value);
            if (idx < 0) return result;

            if (idx > 0)
                result.Add(siblings[idx - 1].RevitElementId.Value);
            if (idx < siblings.Count - 1)
                result.Add(siblings[idx + 1].RevitElementId.Value);

            return result;
        }

        private static int ParseAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address)) return int.MaxValue;
            for (int i = 0; i < address.Length; i++)
            {
                if (!char.IsDigit(address[i])) continue;
                int end = i;
                while (end < address.Length && char.IsDigit(address[end])) end++;
                if (int.TryParse(address.Substring(i, end - i), out int v)) return v;
            }
            return int.MaxValue;
        }

        /// <summary>
        /// Select a specific element in Revit by ElementId value.
        /// Called from the inspector or topology click.
        /// </summary>
        public void SelectInRevit(long elementId)
        {
            _selectionFacade.SelectElement(elementId);
        }

        /// <summary>
        /// Highlight elements with warnings/errors in the Revit view.
        /// </summary>
        public void HighlightWarnings()
        {
            _selectionFacade.HighlightWarnings(_appController.CurrentData);
        }

        /// <summary>
        /// Reset all temporary graphic overrides.
        /// </summary>
        private void ExecuteResetOverrides()
        {
            _selectionFacade.ResetOverrides();
        }

        /// <summary>
        /// Apply or remove the warnings-only filter on the topology.
        /// </summary>
        private void ApplyFilter()
        {
            var currentData = _appController.CurrentData;
            if (currentData == null) return;

            if (ShowWarningsOnly)
            {
                Topology.FilterToEntities(EntitiesWithProblems(currentData));
            }
            else
            {
                Topology.ClearFilter();
            }
        }

        // ─── Settings ────────────────────────────────────────────────────────────

        /// <summary>
        /// Read previously saved settings from Extensible Storage and apply them.
        /// Called once during construction while still on the Revit API thread.
        /// </summary>
        private void LoadInitialSettings(Document doc)
        {
            if (doc == null) return;
            try
            {
                // Construction runs inside IExternalCommand.Execute, so this is a
                // valid Revit API context for the one-time V1 → V2 transaction.
                _storageFacade.MigrateStorageToV2(doc);

                // Parameter mappings are always loaded from local JSON (machine-wide).
                var jsonStore = _configurationSnapshots.GetSnapshot().DeviceConfig;
                if (jsonStore.ModuleSettings.TryGetValue(
                    _appController.ActiveModule.ModuleId,
                    out var storedSettings))
                {
                    var jsonSettings = storedSettings.Clone();
                    // Prune stale keys and merge in new defaults.
                    var defaults = _appController.ActiveModule.GetDefaultSettings();
                    var defaultKeySet = new HashSet<string>(
                        defaults.ParameterMappings.ConvertAll(m => m.LogicalName),
                        StringComparer.OrdinalIgnoreCase);
                    // Remove any mappings whose LogicalName no longer exists in defaults.
                    jsonSettings.ParameterMappings.RemoveAll(m => !defaultKeySet.Contains(m.LogicalName));
                    // Add any new defaults not yet present in the stored settings.
                    var existingKeys = new HashSet<string>(
                        jsonSettings.ParameterMappings.ConvertAll(m => m.LogicalName),
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var dm in defaults.ParameterMappings)
                    {
                        if (!existingKeys.Contains(dm.LogicalName))
                            jsonSettings.ParameterMappings.Add(dm);
                    }

                    _appController.ApplySettings(jsonSettings);
                }

                var diagramSettings = _storageFacade.ReadDiagramSettings(doc);
                if (diagramSettings != null)
                    Diagram.LoadVisibility(diagramSettings);

                // Load per-document topology assignments
                _assignmentsService.Load(_storageFacade.ReadTopologyAssignments(doc));
                _scService.OnStoreLoaded();
                _roleService.OnStoreLoaded();
                Inspector.DeviceStore = _configurationSnapshots.GetSnapshot().DeviceConfig;
                Inspector.AssignmentsStore = _topologyAssignments;

                // Load BOQ settings
                _boqSettings = _storageFacade.ReadBoqSettings(doc);
            }
            catch
            {
                // Silently fall back to defaults — storage may not exist yet
            }
        }

        /// <summary>Open the Device Configurator dialog.</summary>
        private void ExecuteOpenDeviceConfigurator()
        {
            var vm = new DeviceConfigViewModel();
            bool saved = false;
            vm.Saved += () => saved = true;
            var win = new DeviceConfiguratorWindow(vm)
            {
                Owner = _ownerWindow
            };
            win.ShowDialog();
            if (saved) RequestRefresh(RefreshReason.SettingsChanged);
        }

        /// <summary>Open the Symbol Mapping dialog.</summary>
        private void ExecuteOpenSymbolMapping()
        {
            var vm = new SymbolMappingViewModel(
                _appController.CurrentData,
                _topologyAssignments.SymbolMappings,
                BuiltInSymbols.With(_symbolOrchestrator.Library),
                _roleService.Roles);

            vm.Saved += mappings =>
            {
                _symbolOrchestrator.ApplyMappings(mappings, _topologyAssignments);
                _roleService.ApplyRoles(vm.GetRoleMappings());
                _assignmentsService.RequestSave();
                Diagram.LoadDeviceRoles(_roleService.Roles);
                Diagram.ShowNewSymbols();
                UpdateNextStep();
                Say("Symbols saved.");
            };

            var win = new SymbolMappingWindow(vm)
            {
                Owner = _ownerWindow
            };

            // When the user designs a new symbol, persist it to the library file
            win.SymbolCreated += definition =>
            {
                _symbolOrchestrator.UpsertSymbol(definition);
            };

            win.ShowDialog();
        }

        /// <summary>
        /// Open the modeless BOQ window for the active module.
        /// Re-uses an existing open window instead of creating a duplicate.
        /// </summary>
        private void ExecuteOpenBOQ()
        {
            // Bring existing window to front if already open.
            if (_boqWindow != null)
            {
                try
                {
                    _boqWindow.Activate();
                    _boqWindow.WindowState = System.Windows.WindowState.Normal;
                    return;
                }
                catch
                {
                    // Window was closed externally — fall through to create a new one.
                    _boqWindow = null;
                }
            }

            var dataProvider = CreateBoqDataProvider();

            var vm = new BoqWindowViewModel(
                dataProvider:             dataProvider,
                settingsService:          _boqSettingsService,
                initialSettings:          _boqSettings,
                initialData:              _appController.CurrentData,
                requestRefresh:           (additionalParameters, onSuccess, onError) =>
                    _refreshPipeline.Execute(
                        System.Threading.Interlocked.Increment(
                            ref _standaloneRefreshRevision),
                        _appController.ActiveModule,
                        _appController.ActiveSettings,
                        _configurationSnapshots.GetSnapshot(
                            checkForExternalChanges: true),
                        _topologyAssignments,
                        snapshot => onSuccess(snapshot.Data),
                        onError,
                        () => onError(new OperationCanceledException(
                            "BOQ refresh was superseded.")),
                        ParameterExtractionPlan.Create(
                            _appController.ActiveSettings,
                            _boqSettings,
                            additionalParameters),
                        coordinated: false,
                        assignmentRevision: _assignmentsService.LatestRevision,
                        routingRevision: _routingRevision),
                categories:               _appController.ActiveSettings?.Categories?.AsReadOnly(),
                fetchCategoryParameters:  (cat, onCompleted, onError) =>
                    _storageFacade.FetchCategoryParameters(cat, onCompleted, onError));

            _boqWindow = new BoqWindow(vm);
            _boqWindow.Closed += (_, __) =>
            {
                // Keep the cached settings current so a re-opened window in the same
                // session gets the last-saved state rather than the stale startup copy.
                _boqSettings = vm.CurrentSettings;
                _boqWindow = null;
            };

            // Modeless — use Show(), not ShowDialog().
            _boqWindow.Show();
        }

        // ── Lighting line handlers ──────────────────────────────────────────────

        private void OnLightingLineAssignRequested(TopologyNodeViewModel vm)
        {
            var (lineParam, ctrlParam) = ResolveLightingParams();
            if (lineParam == null || ctrlParam == null)
            {
                Say("Choose the parameters for the line and the controller under Parameters first.");
                return;
            }
            _storageFacade.RaiseAssignToLine(
                controllerName: vm.ParentLabel, lineName: vm.Label,
                lineParamName: lineParam, controllerParamName: ctrlParam,
                onComplete: fb =>
                {
                    StatusText = fb.Message;
                    if (fb.Success && fb.AssignedCount > 0)
                        RequestRefresh(RefreshReason.ModelChanged);
                });
        }

        private void OnLightingLinePickAssignRequested(TopologyNodeViewModel vm)
        {
            var (lineParam, ctrlParam) = ResolveLightingParams();
            if (lineParam == null || ctrlParam == null)
            {
                Say("Choose the parameters for the line and the controller under Parameters first.");
                return;
            }
            _storageFacade.RaiseInteractiveLightingAssign(
                controllerName: vm.ParentLabel, lineName: vm.Label,
                lineParamName: lineParam, controllerParamName: ctrlParam,
                promptMessage: $"Select fixtures for {vm.ParentLabel} / {vm.Label} (Finish to confirm)",
                onComplete: fb =>
                {
                    StatusText = fb.Message;
                    if (fb.Success && fb.AssignedCount > 0)
                        RequestRefresh(RefreshReason.ModelChanged);
                });
        }

        private void OnLightingLineHighlightRequested(TopologyNodeViewModel vm)
        {
            var (lineParam, ctrlParam) = ResolveLightingParams();
            if (lineParam == null || ctrlParam == null) return;
            _storageFacade.RaiseHighlightLightingLine(
                controllerName: vm.ParentLabel, lineName: vm.Label,
                lineParamName: lineParam, controllerParamName: ctrlParam,
                colorHex: vm.LineColorHex);
        }

        private void OnLightingLineColorChangeRequested(TopologyNodeViewModel vm, string newHex)
        {
            _linesColorService.SetColor(vm.ParentLabel, vm.Label, newHex);
            _linesColorService.PersistToStore();
            _assignmentsService.RequestSave();
        }

        private (string lineParam, string ctrlParam) ResolveLightingParams()
        {
            var settings = _appController.ActiveSettings;
            if (settings == null) return (null, null);
            string lineParam = settings.GetRevitParameterName(Modules.Lighting.LightingParameterKeys.Line);
            string ctrlParam = settings.GetRevitParameterName(Modules.Lighting.LightingParameterKeys.Controller);
            return (string.IsNullOrEmpty(lineParam) ? null : lineParam,
                    string.IsNullOrEmpty(ctrlParam) ? null : ctrlParam);
        }

        private void ExecuteOpenLightingDeviceManager()
        {
            var vm = new LightingDeviceManagerViewModel(_deviceCatalogService);
            var win = new LightingDeviceManagerWindow(vm) { Owner = _ownerWindow };
            win.ShowDialog();
        }

        // ── End Lighting line handlers ──────────────────────────────────────────

        /// <summary>Save topology expand state to %APPDATA%\Pulse\ui-state.json.</summary>
        public void SaveExpandState()
        {
            var state = UiStateService.Load();
            state.ExpandedNodeIds = new HashSet<string>(Topology.GetExpandedNodeIds());
            UiStateService.Save(state);
        }

        /// <summary>
        /// Creates the BOQ data provider appropriate for the active module.
        /// </summary>
        private IBoqDataProvider CreateBoqDataProvider()
        {
            var store = _configurationSnapshots.GetSnapshot().DeviceConfig;
            string moduleId = _appController.ActiveModule?.ModuleId;
            if (string.Equals(moduleId, "Lighting", StringComparison.OrdinalIgnoreCase))
                return new LightingBoqDataProvider(_topologyAssignments, store);
            return new FireAlarmBoqDataProvider(_topologyAssignments, store);
        }

        /// <summary>
        /// Called when the user commits an inline edit of CurrentDrawNormal or CurrentDrawAlarm.
        /// Looks up the Revit parameter name from settings, writes the value, then refreshes.
        /// </summary>
        private void OnCurrentDrawValueCommitted(long elementId, bool isAlarm, string newValue)
        {
            var settings = _appController.ActiveSettings;
            if (settings == null) return;
            string paramKey  = isAlarm ? FireAlarmParameterKeys.CurrentDrawAlarm : FireAlarmParameterKeys.CurrentDrawNormal;
            string paramName = settings.GetRevitParameterName(paramKey);
            if (string.IsNullOrEmpty(paramName))
            {
                StatusText = "Choose the parameter for this value under Parameters first.";
                return;
            }

            string label = isAlarm ? "Current in alarm" : "Current in standby";
            StatusText = $"Saving {label.ToLowerInvariant()}…";

            _storageFacade.WriteParameters(
                new List<(long, string, string)> { (elementId, paramName, newValue) },
                count =>
                {
                    // Use BeginInvoke so this runs AFTER WriteParameterHandler.Execute() has
                    // fully returned — you cannot raise a second ExternalEvent from inside
                    // another ExternalEvent's Execute() callback.
                    Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        if (count > 0)
                        {
                            SayAfterRefresh($"{label} saved to the device in Revit.");
                            RequestRefresh(RefreshReason.ModelChanged);
                        }
                        else
                        {
                            StatusText = $"{label} was not saved. Check that the device has the parameter \u201c{paramName}\u201d and that it can be edited.";
                        }
                    }));
                },
                ex =>
                {
                    Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                        StatusText = $"{label} was not saved: {ex.Message}"));
                });
        }

        /// <summary>
        /// Called when the user commits a renamed SubCircuit label in the inspector.
        /// Persists the new name and refreshes the topology.
        /// </summary>
        private void OnSubCircuitLabelCommitted(string scNodeId, string newName)
        {
            if (string.IsNullOrWhiteSpace(scNodeId)) return;
            // scNodeId is "subcircuit::{guid}"
            string scId = scNodeId.StartsWith("subcircuit::", StringComparison.Ordinal)
                ? scNodeId.Substring("subcircuit::".Length)
                : scNodeId;
            _scService.RenameSubCircuit(scId, newName);
            _assignmentsService.RequestSave();
            RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);
        }

        /// <summary>
        /// Called when the user commits a V-Drop limit % edit in the inspector.
        /// Updates the assignments store, saves, and rebuilds metrics.
        /// </summary>
        private void OnInspectorVDropPctCommitted(string scNodeId, double newPct)
        {
            if (string.IsNullOrWhiteSpace(scNodeId)) return;
            string scId = scNodeId.StartsWith("subcircuit::", StringComparison.Ordinal)
                ? scNodeId.Substring("subcircuit::".Length)
                : scNodeId;
            var scDef = _scService.GetSubCircuit(scId);
            if (scDef != null) { scDef.VDropLimitPct = newPct; _scService.PersistToStore(); }
            _assignmentsService.RequestSave();
            RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);
        }

        /// <summary>
        /// Called when the user commits a cable temperature edit in the inspector.
        /// </summary>
        private void OnInspectorCableTempCommitted(string scNodeId, double newTempC)
        {
            if (string.IsNullOrWhiteSpace(scNodeId)) return;
            string scId = scNodeId.StartsWith("subcircuit::", StringComparison.Ordinal)
                ? scNodeId.Substring("subcircuit::".Length)
                : scNodeId;
            var scDef = _scService.GetSubCircuit(scId);
            if (scDef != null) { scDef.CableTemperatureDegC = newTempC; _scService.PersistToStore(); }
            _assignmentsService.RequestSave();
            RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);
        }

        /// <summary>
        /// Called when the user commits an EOL resistor value edit in the inspector.
        /// </summary>
        private void OnInspectorEolResistorCommitted(string scNodeId, double newOhms)
        {
            if (string.IsNullOrWhiteSpace(scNodeId)) return;
            string scId = scNodeId.StartsWith("subcircuit::", StringComparison.Ordinal)
                ? scNodeId.Substring("subcircuit::".Length)
                : scNodeId;
            var scDef = _scService.GetSubCircuit(scId);
            if (scDef != null) { scDef.EolResistorOhms = newOhms; _scService.PersistToStore(); }
            _assignmentsService.RequestSave();
            RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);
        }

        /// <summary>
        /// Called when the user picks an unassigned device from the add-slot combobox on a device row.
        /// Writes the Loop and Address parameters to Revit, then refreshes.
        /// </summary>
        private void OnSubDeviceAssignRequested(TopologyNodeViewModel hostVm, UnassignedDeviceOption option)
        {
            if (hostVm == null || option == null) return;

            // ── SubCircuit assignment ─────────────────────────────────────────────
            // SubCircuit nodes just store the device ID in the assignments store;
            // no Revit parameters need to be written.
            if (hostVm.IsSubCircuit)
            {
                string rawId = hostVm.GraphNode?.Id ?? string.Empty;
                string subCircuitId = rawId.StartsWith("subcircuit::")
                    ? rawId.Substring("subcircuit::".Length)
                    : rawId;

                if (string.IsNullOrEmpty(subCircuitId)) return;

                bool ok = _scService.AddDevicesToSubCircuit(
                    subCircuitId, new System.Collections.Generic.List<int> { (int)option.ElementId });

                if (ok)
                {
                    SayAfterRefresh($"{option.Label} added to {hostVm.Label}.");
                    hostVm.MarkSubDeviceAdded(option);
                    _assignmentsService.RequestSave();
                    RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);
                }
                else
                {
                    StatusText = $"{option.Label} was not added, because the NAC circuit is not there any more. Refresh and try again.";
                }
                return;
            }

            // ── Regular sub-device assignment (writes Loop/Address/Panel params) ──
            var settings = _appController.ActiveSettings;
            if (settings == null) return;

            string loopParamName = settings.GetRevitParameterName(FireAlarmParameterKeys.Loop);
            string addrParamName = settings.GetRevitParameterName(FireAlarmParameterKeys.Address);
            string panelParamName = settings.GetRevitParameterName(FireAlarmParameterKeys.Panel);

            if (string.IsNullOrEmpty(loopParamName) || string.IsNullOrEmpty(addrParamName))
            {
                StatusText = "Choose the parameters for the loop and the address under Parameters first.";
                return;
            }

            hostVm.GraphNode.Properties.TryGetValue("Loop", out string loopValue);
            hostVm.GraphNode.Properties.TryGetValue("Panel", out string panelValue);
            string newAddress = hostVm.NextSubAddress;

            StatusText = $"Adding {option.Label} under {hostVm.Label}…";

            // Force-expand the host device node after rebuild so the new child is visible
            Topology.ScheduleExpand(hostVm.GraphNode.Id);

            _storageFacade.WriteParameters(
                new List<(long, string, string)>
                {
                    (option.ElementId, loopParamName, loopValue ?? string.Empty),
                    (option.ElementId, addrParamName, newAddress),
                    (option.ElementId, panelParamName, panelValue ?? string.Empty),
                },
                count =>
                {
                    Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        if (count > 0)
                        {
                            StatusText = $"{option.Label} has the address {newAddress} now.";
                            _pendingSubDeviceElementId = option.ElementId;
                            hostVm.MarkSubDeviceAdded(option);
                            RequestRefresh(RefreshReason.ModelChanged);
                        }
                        else
                        {
                            StatusText = $"{option.Label} was not added, because its family does not have the parameters {ParameterList(panelParamName, loopParamName, addrParamName)}.";
                        }
                    }));
                },
                ex =>
                {
                    Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                        StatusText = $"{option.Label} was not added: {ex.Message}"));
                });
        }

        /// <summary>
        /// Called when the user clicks "Pick from Revit" on a device row.
        /// Minimises the plugin window, starts a Revit pick session, then writes
        /// Loop + Address when the user selects an element.
        /// </summary>
        private void OnRemoveFromSubCircuitRequested(TopologyNodeViewModel memberVm)
        {
            if (memberVm?.GraphNode == null) return;

            memberVm.GraphNode.Properties.TryGetValue("SubCircuitId",    out string scId);
            memberVm.GraphNode.Properties.TryGetValue("MemberElementId", out string elemIdStr);

            if (string.IsNullOrEmpty(scId) || !int.TryParse(elemIdStr, out int elemId)) return;

            SubCircuit before = _scService.CopyOf(scId);
            bool ok = _scService.RemoveDevicesFromSubCircuit(
                scId, new System.Collections.Generic.List<int> { elemId });

            if (ok)
            {
                OfferUndo($"{memberVm.Label} removed from {before.Name}", () => RestoreCircuit(before));
                _assignmentsService.RequestSave();
                RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);
            }
            else
            {
                StatusText = $"{memberVm.Label} was not removed, because the NAC circuit is not there any more. Refresh and try again.";
            }
        }

        /// <summary>Puts a NAC circuit back as it was before something was removed from it, or the circuit itself.</summary>
        private void RestoreCircuit(SubCircuit before)
        {
            if (!_scService.Restore(before)) return;
            _assignmentsService.RequestSave();
            SayAfterRefresh($"{before.Name} is back as it was.");
            RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);
        }

        /// <summary>"“Panel”, “Loop” and “Address”", for messages.</summary>
        private static string ParameterList(params string[] names)
        {
            List<string> quoted = names
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => "\u201c" + name + "\u201d")
                .ToList();
            if (quoted.Count < 2) return quoted.FirstOrDefault() ?? string.Empty;
            return string.Join(", ", quoted.Take(quoted.Count - 1)) + " and " + quoted[quoted.Count - 1];
        }

        private void OnPickMultipleForSubCircuitRequested(TopologyNodeViewModel subCircuitVm)
        {
            if (subCircuitVm == null) return;

            string rawId = subCircuitVm.GraphNode?.Id ?? string.Empty;
            string subCircuitId = rawId.StartsWith("subcircuit::")
                ? rawId.Substring("subcircuit::".Length)
                : rawId;

            if (string.IsNullOrEmpty(subCircuitId)) return;

            // Minimise the plugin window so the user can click in the Revit viewport
            _ownerWindow?.Dispatcher.Invoke(() =>
            {
                if (_ownerWindow != null)
                    _ownerWindow.WindowState = System.Windows.WindowState.Minimized;
            });

            StatusText = "Select the devices for " + subCircuitVm.Label + " in Revit, then press Finish.";

            _storageFacade.PickMultipleElements(
                "Select the sounders for " + subCircuitVm.Label + ", then press Finish",
                onPicked: pickedIds =>
                {
                    System.Windows.Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        // Restore window
                        if (_ownerWindow != null)
                        {
                            _ownerWindow.WindowState = System.Windows.WindowState.Normal;
                            _ownerWindow.Activate();
                        }

                        var intIds = new System.Collections.Generic.List<int>();
                        foreach (long id in pickedIds) intIds.Add((int)id);

                        bool ok = _scService.AddDevicesToSubCircuit(subCircuitId, intIds);
                        if (ok)
                        {
                            SayAfterRefresh($"{(intIds.Count == 1 ? "1 device" : intIds.Count + " devices")} added to {subCircuitVm.Label}.");
                            _assignmentsService.RequestSave();
                            RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);
                        }
                        else
                        {
                            StatusText = "The devices were not added, because the NAC circuit is not there any more. Refresh and try again.";
                        }
                    }));
                },
                onCancelled: () =>
                {
                    System.Windows.Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        if (_ownerWindow != null)
                        {
                            _ownerWindow.WindowState = System.Windows.WindowState.Normal;
                            _ownerWindow.Activate();
                        }
                        StatusText = "Nothing was picked.";
                    }));
                },
                onError: ex =>
                {
                    System.Windows.Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        if (_ownerWindow != null)
                        {
                            _ownerWindow.WindowState = System.Windows.WindowState.Normal;
                            _ownerWindow.Activate();
                        }
                        StatusText = $"Nothing was picked: {ex.Message}";
                    }));
                });
        }

        private void OnPickElementForDeviceRequested(TopologyNodeViewModel hostVm)
        {
            if (hostVm == null) return;

            var settings = _appController.ActiveSettings;
            if (settings == null) return;

            string loopParamName = settings.GetRevitParameterName(FireAlarmParameterKeys.Loop);
            string addrParamName = settings.GetRevitParameterName(FireAlarmParameterKeys.Address);
            string panelParamName = settings.GetRevitParameterName(FireAlarmParameterKeys.Panel);

            if (string.IsNullOrEmpty(loopParamName) || string.IsNullOrEmpty(addrParamName))
            {
                StatusText = "Choose the parameters for the loop and the address under Parameters first.";
                return;
            }

            hostVm.GraphNode.Properties.TryGetValue("Loop", out string loopValue);
            hostVm.GraphNode.Properties.TryGetValue("Panel", out string panelPickValue);
            string newAddress = hostVm.NextSubAddress;

            // Minimise the plugin window so the user can click in the Revit viewport
            _ownerWindow?.Dispatcher.Invoke(() =>
            {
                if (_ownerWindow != null)
                    _ownerWindow.WindowState = System.Windows.WindowState.Minimized;
            });

            StatusText = "Click the device in the Revit view.";

            // Force-expand the host device node after rebuild so the new child is visible
            Topology.ScheduleExpand(hostVm.GraphNode.Id);

            _storageFacade.PickElement(
                "Click the device that goes under " + (hostVm.Label ?? "this device"),
                onPicked: pickedElementId =>
                {
                    // Still on the Revit API thread — marshal to UI thread
                    Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        // Restore window
                        if (_ownerWindow != null)
                        {
                            _ownerWindow.WindowState = System.Windows.WindowState.Normal;
                            _ownerWindow.Activate();
                        }

                        StatusText = "Adding the device…";

                        _storageFacade.WriteParameters(
                            new List<(long, string, string)>
                            {
                                (pickedElementId, loopParamName, loopValue ?? string.Empty),
                                (pickedElementId, addrParamName, newAddress),
                                (pickedElementId, panelParamName, panelPickValue ?? string.Empty),
                            },
                            count =>
                            {
                                Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                                {
                                    if (count > 0)
                                    {
                                        StatusText = $"The device has the address {newAddress} now.";
                                        _pendingSubDeviceElementId = pickedElementId;
                                        hostVm.IncrementSubDeviceCount();
                                        RequestRefresh(RefreshReason.ModelChanged);
                                    }
                                    else
                                    {
                                        StatusText = $"The device was not added, because its family does not have the parameters {ParameterList(panelParamName, loopParamName, addrParamName)}.";
                                    }
                                }));
                            },
                            ex =>
                            {
                                Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                                    StatusText = $"The device was not added: {ex.Message}"));
                            });
                    }));
                },
                onCancelled: () =>
                {
                    Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        if (_ownerWindow != null)
                        {
                            _ownerWindow.WindowState = System.Windows.WindowState.Normal;
                            _ownerWindow.Activate();
                        }
                        StatusText = "Nothing was picked.";
                    }));
                },
                onError: ex =>
                {
                    Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        if (_ownerWindow != null)
                        {
                            _ownerWindow.WindowState = System.Windows.WindowState.Normal;
                            _ownerWindow.Activate();
                        }
                        StatusText = $"Nothing was picked: {ex.Message}";
                    }));
                });
        }

        /// <summary>
        /// Called when the user clicks the "-" button on a sub-device row.
        /// Clears Loop and Address params on the element, reverting it to unassigned.
        /// </summary>
        private void OnSubDeviceRemoveRequested(TopologyNodeViewModel subDeviceVm)
        {
            if (subDeviceVm?.GraphNode?.RevitElementId == null) return;

            var settings = _appController.ActiveSettings;
            if (settings == null) return;

            long elementId   = subDeviceVm.GraphNode.RevitElementId.Value;
            string loopParam = settings.GetRevitParameterName(FireAlarmParameterKeys.Loop);
            string addrParam = settings.GetRevitParameterName(FireAlarmParameterKeys.Address);

            string label = subDeviceVm.Label;
            subDeviceVm.GraphNode.Properties.TryGetValue("Loop", out string loopBefore);
            subDeviceVm.GraphNode.Properties.TryGetValue("Address", out string addressBefore);
            StatusText = $"Removing {label}\u2026";

            _storageFacade.WriteParameters(
                new List<(long, string, string)>
                {
                    (elementId, loopParam, string.Empty),
                    (elementId, addrParam, string.Empty),
                },
                count =>
                {
                    Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        if (count > 0)
                            OfferUndo($"{label} removed", () => WriteBack(label, elementId,
                                (loopParam, loopBefore), (addrParam, addressBefore)));
                        else
                            SayAfterRefresh($"{label} was not removed, because {ParameterList(loopParam, addrParam)} cannot be edited on it.");
                        RequestRefresh(RefreshReason.ModelChanged);
                    }));
                },
                ex =>
                {
                    Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                        StatusText = $"{label} was not removed: {ex.Message}"));
                });
        }

        /// <summary>Writes the values an element had before a removal.</summary>
        private void WriteBack(string label, long elementId, params (string Parameter, string Value)[] values)
        {
            _storageFacade.WriteParameters(
                values.Select(value => (elementId, value.Parameter, value.Value ?? string.Empty)).ToList(),
                count => Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                {
                    SayAfterRefresh(count > 0
                        ? $"{label} is back as it was."
                        : $"{label} could not be put back. Use Undo in Revit.");
                    RequestRefresh(RefreshReason.ModelChanged);
                })),
                ex => Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    StatusText = $"{label} could not be put back: {ex.Message}")));
        }

        // ── SubCircuit handlers ────────────────────────────────────────────────────

        /// <summary>
        /// Creates a new SubCircuit for the given host Output Module element ID,
        /// persists the store, then triggers a refresh so the new node appears in the tree.
        /// </summary>
        private void OnCreateSubCircuitRequested(TopologyNodeViewModel vm)
        {
            // Resolve the Revit element ID — first from the cached graph node value,
            // then by matching the node's EntityId in live collected data.
            long? rawId = vm.GraphNode.RevitElementId;

            if (!rawId.HasValue)
            {
                var match = _appController.CurrentData?.GetPayload<FireAlarmPayload>()
                    ?.Devices.FirstOrDefault(d => d.EntityId == vm.GraphNode.Id);
                if (match?.RevitElementId.HasValue == true)
                    rawId = match.RevitElementId.Value;
            }

            if (!rawId.HasValue)
            {
                StatusText = "The NAC circuit was not made, because the device was not found in the model. Refresh and try again.";
                return;
            }

            try
            {
                _scService.CreateSubCircuit((int)rawId.Value);
                _assignmentsService.RequestSave();
                SayAfterRefresh("NAC circuit made. Add its sounders with the plus on its row.");
                RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);
            }
            catch (Exception ex)
            {
                StatusText = $"The NAC circuit was not made: {ex.Message}";
            }
        }

        /// <summary>
        /// Deletes the SubCircuit with the given ID, persists the store, then triggers a refresh.
        /// </summary>
        private void OnDeleteSubCircuitRequested(string subCircuitId)
        {
            if (string.IsNullOrEmpty(subCircuitId)) return;
            try
            {
                SubCircuit before = _scService.CopyOf(subCircuitId);
                _scService.DeleteSubCircuit(subCircuitId);
                _assignmentsService.RequestSave();
                if (before != null)
                    OfferUndo($"{before.Name} deleted", () => RestoreCircuit(before));
                RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);
            }
            catch (Exception ex)
            {
                StatusText = $"The NAC circuit was not deleted: {ex.Message}";
            }
        }

        /// <summary>
        /// Called when the user assigns a config in a panel/loop combobox.
        /// Writes the config name to the appropriate Revit parameter on all descendant devices.
        /// </summary>
        private void OnTopologyConfigAssigned(TopologyNodeViewModel vm)
        {
            if (vm == null) return;

            var settings = _appController.ActiveSettings;
            string paramName = null;
            if (vm.NodeType == "Panel")
                paramName = settings?.GetRevitParameterName(FireAlarmParameterKeys.PanelConfig);
            else if (vm.NodeType == "Loop")
                paramName = settings?.GetRevitParameterName(FireAlarmParameterKeys.LoopModuleConfig);

            if (string.IsNullOrEmpty(paramName)) return;

            var configName = vm.AssignedConfig ?? string.Empty;

            List<(long, string, string)> writes;
            string writeTarget;

            if (vm.NodeType == "Panel")
            {
                // Panel config -> write to the panel board element itself.
                // Fall back to descendant devices if no panel element was resolved.
                if (vm.GraphNode.RevitElementId.HasValue)
                {
                    writes = new List<(long, string, string)>
                    {
                        (vm.GraphNode.RevitElementId.Value, paramName, configName)
                    };
                    writeTarget = vm.Label;
                }
                else if (vm.DescendantDeviceElementIds.Count > 0)
                {
                    writes = vm.DescendantDeviceElementIds
                        .Select(id => (id, paramName, configName))
                        .ToList();
                    writeTarget = $"the devices of {vm.Label}";
                }
                else
                {
                    StatusText = $"The type of {vm.Label} is set in Pulse. It was not written to the model, because no element was found for it.";
                    return;
                }
            }
            else // Loop
            {
                if (vm.DescendantDeviceElementIds.Count == 0)
                {
                    StatusText = $"The type of {vm.Label} is set in Pulse. It was not written to the model, because the loop has no devices.";
                    return;
                }
                writes = vm.DescendantDeviceElementIds
                    .Select(id => (id, paramName, configName))
                    .ToList();
                writeTarget = $"the devices of {vm.Label}";
            }

            _storageFacade.WriteParameters(
                writes,
                count => Application.Current?.Dispatcher?.Invoke(() =>
                    StatusText = count > 0
                        ? (configName.Length > 0
                            ? $"{vm.Label} is now {configName}. Saved to {writeTarget}."
                            : $"{vm.Label} has no type now. Saved to {writeTarget}.")
                        : $"{vm.Label} is set in Pulse, but not in the model: {writeTarget} has no text parameter \u201c{paramName}\u201d that can be edited."),
                ex => Application.Current?.Dispatcher?.Invoke(() =>
                    StatusText = $"The type was not written to the model: {ex.Message}"));
        }

        private void OnPsuAssigned(TopologyNodeViewModel vm)
        {
            Application.Current?.Dispatcher?.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.DataBind,
                (Action)(() => Metrics.RebuildMetrics()));

            if (vm?.GraphNode == null) return;
            var settings = _appController.ActiveSettings;
            string parameterName = settings?.GetRevitParameterName(FireAlarmParameterKeys.PsuConfig);
            if (string.IsNullOrWhiteSpace(parameterName))
            {
                StatusText = "Power supply set in Pulse. To write it to the model too, choose its parameter under Parameters.";
                return;
            }

            long? hostElementId = vm.GraphNode.RevitElementId;
            if (!hostElementId.HasValue && vm.NodeType == "SubCircuit")
            {
                string subCircuitId = vm.GraphNode.Id.StartsWith("subcircuit::", StringComparison.Ordinal)
                    ? vm.GraphNode.Id.Substring("subcircuit::".Length)
                    : vm.GraphNode.Id;
                var circuit = _scService.GetSubCircuit(subCircuitId);
                if (circuit != null) hostElementId = circuit.HostElementId;
            }

            if (!hostElementId.HasValue)
            {
                StatusText = "Power supply set in Pulse. It was not written to the model, because its device was not found.";
                return;
            }

            string value = vm.AssignedPsu ?? string.Empty;
            _storageFacade.WriteParameters(
                new List<(long, string, string)>
                {
                    (hostElementId.Value, parameterName, value)
                },
                count => Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                {
                    StatusText = count > 0
                        ? (string.IsNullOrEmpty(value)
                            ? $"{vm.Label} has no power supply now."
                            : $"{vm.Label} is fed from {value} now.")
                        : $"Power supply set in Pulse, but not in the model: the device has no text parameter \u201c{parameterName}\u201d that can be edited.";
                })),
                ex => Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    StatusText = $"The power supply was not written to the model: {ex.Message}")));
        }

        /// <summary>
        /// Called when the user assigns a wire type to a loop in the topology tree.
        /// Writes the wire name to the configured Revit parameter on all descendant devices.
        /// For SubCircuit nodes the wire drives voltage-drop calculation only — just
        /// triggers a metrics refresh.
        /// </summary>
        private void OnTopologyWireAssigned(TopologyNodeViewModel vm)
        {
            if (vm == null) return;

            // SubCircuit: wire is for voltage-drop calculation only — refresh metrics panel
            if (vm.NodeType == "SubCircuit")
            {
                RequestRefresh(RefreshReason.AssignmentsChanged | RefreshReason.ModelChanged);
                return;
            }

            string paramName = _appController.ActiveSettings?.GetRevitParameterName(FireAlarmParameterKeys.Wire);
            if (string.IsNullOrEmpty(paramName)) return;

            var wireName = vm.AssignedWire ?? string.Empty;

            if (vm.DescendantDeviceElementIds.Count == 0)
            {
                StatusText = $"The wire of {vm.Label} is set in Pulse. It was not written to the model, because the loop has no devices.";
                return;
            }

            _storageFacade.WriteParameters(
                vm.DescendantDeviceElementIds.Select(id => (id, paramName, wireName)).ToList(),
                count => Application.Current?.Dispatcher?.Invoke(() =>
                    StatusText = count > 0
                        ? WireSaved(vm.Label, wireName)
                        : WireNotInModel(vm.Label, paramName)),
                ex => Application.Current?.Dispatcher?.Invoke(() =>
                    StatusText = $"The wire was not written to the model: {ex.Message}"));

            // Sync diagram canvas — update in-memory assignment and redraw
            Diagram.SyncLoopWire(vm.ParentLabel ?? string.Empty, vm.Label, vm.AssignedWire);
        }

        /// <summary>
        /// Called when the user assigns a wire type to a loop in the diagram.
        /// Writes the wire name to the configured Revit parameter on all descendant devices.
        /// </summary>
        private void OnDiagramWireAssigned(string panelName, string loopName, string wireName)
        {
            // Always sync topology combobox immediately — independent of Revit write path
            var topoNode = Topology.FindLoopNode(panelName, loopName);
            topoNode?.SetAssignedWireSilent(wireName ?? string.Empty);

            var currentData = _appController.CurrentData;
            if (currentData == null) return;

            string paramName = _appController.ActiveSettings?.GetRevitParameterName(
                FireAlarmParameterKeys.Wire);
            if (string.IsNullOrEmpty(paramName)) return;

            // Find the loop by display name
            var loop = currentData.GetPayload<FireAlarmPayload>()?.Loops.Find(l =>
                string.Equals(l.DisplayName, loopName, StringComparison.OrdinalIgnoreCase));
            if (loop == null) return;

            var elementIds = loop.Devices
                .Where(d => d.RevitElementId.HasValue)
                .Select(d => d.RevitElementId.Value)
                .ToList();

            if (elementIds.Count == 0)
            {
                StatusText = $"The wire of {loopName} is set in Pulse. It was not written to the model, because the loop has no devices.";
                return;
            }

            _storageFacade.WriteParameters(
                elementIds.Select(id => (id, paramName, wireName ?? string.Empty)).ToList(),
                count => Application.Current?.Dispatcher?.Invoke(() =>
                    StatusText = count > 0
                        ? WireSaved(loopName, wireName)
                        : WireNotInModel(loopName, paramName)),
                ex => Application.Current?.Dispatcher?.Invoke(() =>
                    StatusText = $"The wire was not written to the model: {ex.Message}"));
        }

        private static string WireSaved(string loop, string wire)
            => string.IsNullOrEmpty(wire)
                ? $"{loop} has no wire now. Saved to its devices."
                : $"{loop} is wired with {wire} now. Saved to its devices.";

        private static string WireNotInModel(string loop, string parameter)
            => $"The wire of {loop} is set in Pulse, but not in the model: "
             + $"the devices have no text parameter \u201c{parameter}\u201d that can be edited.";

        private SettingsWindow _settingsWindow;

        private void ExecuteOpenSettings() => OpenSettings(null);

        /// <summary>
        /// Opens the parameters of the active module. The window stays open beside the main one, because the lists in it
        /// come from the model and Revit only answers while no dialog holds it.
        /// </summary>
        /// <param name="needsAttention">Logical names of the parameters to start with.</param>
        private void OpenSettings(IReadOnlyList<string> needsAttention)
        {
            if (_settingsWindow != null)
            {
                _settingsWindow.Activate();
                _settingsWindow.ViewModel.Point(needsAttention);
                return;
            }

            var activeModule = _appController.ActiveModule;
            var settingsVm = new SettingsViewModel(
                _appController.ActiveSettings,
                activeModule.GetDefaultSettings(),
                activeModule.DisplayName,
                activeModule.Description,
                (category, onCompleted, onError) => _storageFacade.ScanParameters(category, onCompleted, onError));

            settingsVm.SettingsSaved += OnSettingsSaved;
            settingsVm.Point(needsAttention);

            _settingsWindow = new SettingsWindow(settingsVm)
            {
                Owner = _ownerWindow
            };
            _settingsWindow.Closed += (s, e) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        /// <summary>
        /// Handle per-loop (or per-SubCircuit) wire routing toggle from the topology view.
        /// Draws or clears model lines for a single loop or NAC SubCircuit.
        /// </summary>
        private void OnWireRoutingToggled(TopologyNodeViewModel loopVm)
        {
            string loopKey = (loopVm.ParentLabel ?? string.Empty) + "::" + loopVm.Label;

            if (!loopVm.IsWireRoutingVisible)
            {
                // Clear lines for this loop/SubCircuit
                StatusText = $"Removing the cable route of {loopVm.Label} from the model…";
                _storageFacade.DrawWireRouting(
                    loopKey,
                    waypoints: null,
                    clearOnly: true,
                    onCompleted: count => Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        SayAfterRefresh($"The cable route of {loopVm.Label} is removed from the model.");
                        System.Threading.Interlocked.Increment(ref _routingRevision);
                        RequestRefresh(RefreshReason.RoutingChanged);
                    })),
                    onError: ex => Application.Current?.Dispatcher?.Invoke(() =>
                        StatusText = $"The cable route was not removed: {ex.Message}"));
                return;
            }

            // Build waypoints — different strategy for SubCircuit vs Loop
            List<(double X, double Y, double Z)> waypoints;
            if (loopVm.NodeType == "SubCircuit")
                waypoints = BuildWaypointsForSubCircuit(loopVm);
            else
                waypoints = BuildWaypointsForLoop(loopVm);

            if (waypoints == null || waypoints.Count < 2)
            {
                StatusText = loopVm.NodeType == "SubCircuit"
                    ? $"{loopVm.Label} has no cable route yet. Add a sounder to it first."
                    : $"{loopVm.Label} has no cable route yet. It needs at least two devices with a place in the model.";
                // Revert the toggle since we can't draw
                loopVm.SetWireRoutingVisibleSilent(false);
                return;
            }

            StatusText = $"Drawing the cable route of {loopVm.Label} in the model…";
            _storageFacade.DrawWireRouting(
                loopKey,
                waypoints,
                clearOnly: false,
                onCompleted: count => Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                {
                    SayAfterRefresh($"The cable route of {loopVm.Label} is drawn in the model.");
                    System.Threading.Interlocked.Increment(ref _routingRevision);
                    RequestRefresh(RefreshReason.RoutingChanged);
                })),
                onError: ex => Application.Current?.Dispatcher?.Invoke(() =>
                {
                    loopVm.SetWireRoutingVisibleSilent(false);
                    StatusText = $"The cable route was not drawn: {ex.Message}";
                }));
        }

        /// <summary>
        /// Build waypoints for a SubCircuit node.
        /// The first waypoint is always the host device (Output Module / sub-device)
        /// so the line originates from the panel output. Member devices follow in
        /// ascending address order. Line can be drawn as soon as there is ≥ 1 member.
        /// </summary>
        private List<(double X, double Y, double Z)> BuildWaypointsForSubCircuit(TopologyNodeViewModel scVm)
        {
            var data = _appController.CurrentData;
            if (data == null) return null;
            var fa = data.GetPayload<FireAlarmPayload>();

            var waypoints = new List<(double X, double Y, double Z)>();

            // ── Waypoint 0: host element (Output Module or sub-device) ────────────────
            // HostElementId is stored as a Property on the SubCircuit graph node by
            // FireAlarmTopologyBuilder.BuildSubCircuitNodes.
            if (scVm.GraphNode?.Properties.TryGetValue("HostElementId", out string hostIdStr) == true
                && int.TryParse(hostIdStr, out int hostElemId))
            {
                var hostDev = fa?.Devices.Find(d => d.RevitElementId == hostElemId);
                if (hostDev?.LocationX.HasValue == true
                    && hostDev.LocationY.HasValue
                    && hostDev.LocationZ.HasValue)
                {
                    waypoints.Add((hostDev.LocationX.Value, hostDev.LocationY.Value, hostDev.LocationZ.Value));
                }
            }

            // ── Subsequent waypoints: member devices ──────────────────────────────────
            foreach (var memberVm in scVm.Children)
            {
                if (memberVm.GraphNode?.Properties.TryGetValue("MemberElementId", out string memberIdStr) != true
                    || !int.TryParse(memberIdStr, out int memberElemId))
                    continue;
                var device = fa?.Devices.Find(d => d.RevitElementId == memberElemId);
                if (device == null || !device.LocationX.HasValue
                    || !device.LocationY.HasValue || !device.LocationZ.HasValue) continue;
                waypoints.Add((device.LocationX.Value, device.LocationY.Value, device.LocationZ.Value));
            }

            return waypoints.Count >= 2 ? waypoints : null;
        }

        /// <summary>
        /// Build ordered waypoints for a single loop node using its parent panel
        /// and child devices from the current ModuleData.
        /// </summary>
        private List<(double X, double Y, double Z)> BuildWaypointsForLoop(TopologyNodeViewModel loopVm)
        {
            var data = _appController.CurrentData;
            if (data == null) return null;
            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return null;

            // Find the matching panel + loop in the data model
            foreach (var panel in fa.Panels)
            {
                if (!string.Equals(panel.DisplayName, loopVm.ParentLabel, StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var loop in panel.Loops)
                {
                    if (!string.Equals(loop.DisplayName, loopVm.Label, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var waypoints = new List<(double X, double Y, double Z)>();

                    (double X, double Y, double Z)? panelOrigin = null;
                    if (panel.LocationX.HasValue && panel.LocationY.HasValue && panel.LocationZ.HasValue)
                        panelOrigin = (panel.LocationX.Value, panel.LocationY.Value, panel.LocationZ.Value);

                    if (panelOrigin.HasValue)
                        waypoints.Add(panelOrigin.Value);

                    var ordered = loop.Devices
                        .Where(d => d.LocationX.HasValue && d.LocationY.HasValue && d.LocationZ.HasValue)
                        .OrderBy(d => ParseAddressSortKey(d.Address))
                        .ThenBy(d => d.Address, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    foreach (var device in ordered)
                        waypoints.Add((device.LocationX.Value, device.LocationY.Value, device.LocationZ.Value));

                    if (panelOrigin.HasValue && waypoints.Count > 1)
                        waypoints.Add(panelOrigin.Value);

                    return waypoints.Count >= 2 ? waypoints : null;
                }
            }

            return null;
        }

        /// <summary>
        /// Restore wire routing model lines for all loops that were marked visible
        /// in Extensible Storage. Called after data reload.
        /// </summary>
        private void RestoreWireRoutingFromStore()
        {
            if (_topologyAssignments.LoopWireRoutingVisible.Count == 0) return;

            var data = _appController.CurrentData;
            if (data == null) return;

            // Find every loop node whose key appears in the store and redraw its wires
            foreach (var panelVm in Topology.RootNodes)
            {
                foreach (var loopVm in panelVm.Children.Where(c => c.NodeType == "Loop"))
                {
                    string key = (loopVm.ParentLabel ?? string.Empty) + "::" + loopVm.Label;
                    if (_topologyAssignments.LoopWireRoutingVisible.TryGetValue(key, out bool vis) && vis)
                    {
                        var waypoints = BuildWaypointsForLoop(loopVm);
                        if (waypoints != null && waypoints.Count >= 2)
                        {
                            _storageFacade.DrawWireRouting(key, waypoints, clearOnly: false);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Extract a numeric sort key from a device address string for routing order.
        /// </summary>
        private static int ParseAddressSortKey(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
                return int.MaxValue;
            if (int.TryParse(address, out int intVal))
                return intVal;
            for (int i = address.Length - 1; i >= 0; i--)
            {
                if (!char.IsDigit(address[i]))
                {
                    string tail = address.Substring(i + 1);
                    if (tail.Length > 0 && int.TryParse(tail, out int tailVal))
                        return tailVal;
                    break;
                }
            }
            return int.MaxValue;
        }

        /// <summary>
        /// Called when the user confirms new settings in the dialog.
        /// Updates the active settings in memory and persists them asynchronously.
        /// </summary>
        private void OnSettingsSaved(ModuleSettings newSettings)
        {
            _appController.ApplySettings(newSettings);

            // Auto-refresh so the new parameter mappings take effect immediately.
            SayAfterRefresh("Parameters saved and the model read again.");
            RequestRefresh(RefreshReason.SettingsChanged);

            _storageFacade.SaveSettings(
                newSettings,
                () => { },
                ex => Application.Current?.Dispatcher?.Invoke(() => Say($"The parameters were not saved: {ex.Message}")));
        }
    }
}
