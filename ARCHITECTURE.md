# Pulse — Architecture Guide

> Last updated after **V-drop health rows (plan item 1.4)** — `ComputeSubCircuitVDropIssues` now checks the per-SubCircuit `VDropLimitPct` (Warning ≥ 70 % of limit, Error over it), uses the same distributed-load model as the Circuit Metrics gauge (worst-case fallback), carries `AffectedElementIds` for Highlight, and is appended to panel-level Health Status. Follows **Loop rules (1.3)**, **Zone modelling (1.2)**, and **Device roles (1.1)**.

This document describes the runtime pipeline, module system, storage
strategy, and diagram scene-graph that form the backbone of Pulse.

---

## 1. Layer Map

```
┌────────────────────────────────────────────────────┐
│  UI/                                               │
│    MainWindow, Panels, ViewModels                  │
│    (WPF + Material Design, MVVM)                   │
├────────────────────────────────────────────────────┤
│  Revit/                                            │
│    Services       — RefreshPipeline,               │
│                     SelectionHighlightFacade,      │
│                     StorageFacade                   │
│    ExternalEvents — IExternalEventHandler impls    │
│    Storage        — ExtensibleStorageService,      │
│                     SchemaDefinitions               │
├────────────────────────────────────────────────────┤
│  Modules/                                          │
│    FireAlarm/     — Collector, TopologyBuilder,     │
│                     RulePack, ParameterKeys         │
│                     SubCircuit (entity + CRUD),     │
│                     FireAlarmSubCircuitService       │
│                     DeviceRole, FireAlarmDeviceRole- │
│                     Service (type → role blob)       │
│    Lighting/      — Collector, TopologyBuilder,     │
│                     RulePack, ParameterKeys,        │
│                     LightingDeviceConfig             │
├────────────────────────────────────────────────────┤
│  Core/            — NO Revit dependency             │
│    Modules        — PulseAppController, ModuleCatalog│
│                     IModuleDefinition, Capabilities  │
│                     ModuleData (Payload slot)         │
│                     TopologyAssignmentsService        │
│                     (lifecycle only — no FA types)   │
│                     SymbolMappingOrchestrator         │
│    Modules/Metrics — SystemMetricsCalculator,         │
│                     CapacityMetrics, HealthIssueItem  │
│                     DistributionGroup, CablingMetrics │
│                     BatteryMetrics                    │
│                     (RecommendedCapacitySummary,       │
│                      FormulaBreakdown)                │
│    Graph          — Node, Edge (topology tree)       │
│    Graph/Canvas   — DiagramScene, CanvasGraphModel,  │
│                     LevelAnchor, PanelCluster …      │
│    SystemModel    — Panel, Loop, Zone, Device        │
│    Rules          — IRule, RuleResult, Severity      │
│    Settings       — ModuleSettings, TopologyAssignmentsStore│
│                     (ModuleBlobs dict — opaque per-module   │
│                      blobs, e.g. "FireAlarm.SubCircuits")   │
│                     DeviceConfigStore                        │
│                     (ModuleConfigBlobs dict — opaque per-   │
│                      module hardware blobs, keyed by ModuleId│
│                      e.g. "FireAlarm" → FireAlarmDeviceConfig│
│                      JSON; loaded via DeviceConfigService)  │
│                     IModuleDeviceConfig (marker interface)  │
│                     LevelVisibility│
│    Logging        — ILogger abstraction             │
└────────────────────────────────────────────────────┘
```

**Dependency rule:** arrows always point downward.
`Core` has zero references to `Revit`, `UI`, or `Modules`.

---

## 2. Runtime Pipeline

### 2.1 Startup

```
PulseFireAlarm.Execute() / PulseLighting.Execute()  ← IExternalCommand entry points
  └─ PulseWindowManager.OpenOrFocus(commandData, moduleId)
       ├─ If window already open: calls ViewModel.SwitchModule(moduleId) + brings to front
       └─ If window closed: creates MainWindow(uiApp, moduleId)
            └─ MainViewModel(uiApp, initialModuleId)
                 ├─ PulseAppController    — module registry + state
                 ├─ RefreshPipeline       — CollectDevicesHandler + ExternalEvent
                 ├─ SelectionHighlightFacade
                 ├─ StorageFacade         — read/write ES + JSON persistence
                 ├─ TopologyAssignmentsService — per-document assignment lifecycle
                 ├─ SymbolMappingOrchestrator  — custom symbol library + mapping
                 ├─ DiagramFeatureService      — diagram wire orchestration
                 ├─ MetricsPanelViewModel      — System Intelligence Dashboard
                 │
                 ├─ ModuleCatalog.Discover(expectedModuleIds, [FA + Lighting fallback])
                 │    └─ reflection scan → register into PulseAppController
                 │
                 ├─ Capability guards wired (Diagram, Wiring, SymbolMapping, ConfigAssignment)
                 │
                 ├─ ConfigurationSnapshotProvider.Shared.GetSnapshot()
                 │    ├─ DeviceConfigService.Load()       ← once per invalidated revision
                 │    ├─ CustomSymbolLibraryService.Load()
                 │    ├─ DiagramCanvasSettingsService.Load()
                 │    └─ PulseAppController.ApplySettings() → cloned parameter mappings applied
                 │
                 ├─ StorageFacade.ReadDiagramSettings(doc) → DiagramViewModel.LoadVisibility
                 ├─ StorageFacade.ReadTopologyAssignments(doc) → TopologyAssignmentsService.Load
                 ├─ StorageFacade.ReadBoqSettings(doc) → MainViewModel._boqSettings
                 │
                 └─ Automatic first refresh via RefreshPipeline
```

### 2.2 Refresh Cycle

```
RefreshCoordinator.Request(reason)
  │
  └─ RefreshPipeline.Execute(captured services + snapshots)
       │
       ├─ CollectDevicesHandler.Execute(UIApplication) ← Revit API thread
       │    ├─ module.CreateCollector().Collect(context)
       │    ├─ context.GetLevels()
       │    └─ callback → RevitExtractionResult
       │
       ├─ Task.Run                                     ← worker thread, Revit-free
       │    ├─ IModuleDataHydrator.Hydrate(data, config, assignments)
       │    ├─ ITopologyBuilder.Build(data)
       │    ├─ IRulePack.Evaluate(data)
       │    ├─ CanvasGraphBuilder.Build(data)
       │    ├─ TopologyProjectionBuilder.Build(data)
       │    └─ AnalysisResult → UiRefreshSnapshot
       │
       └─ Dispatcher.BeginInvoke                       ← exactly one final callback
            └─ MainViewModel.OnDataCollected(snapshot)
                 ├─ apply compare-and-swap assignment cleanups
                 ├─ PulseAppController.OnRefreshCompleted(data)
                 ├─ DiagramViewModel.LoadLevels / LoadPanels
                 ├─ TopologyViewModel.LoadFromModuleData
                 │    ├─ consume staged ModuleData.CanvasGraph
                 │    └─ retain stable node view-models by ID
                 ├─ InspectorViewModel.LoadNode
                 └─ StatusStrip counts
```

`RevitExtractionResult`, `AnalysisResult`, and `UiRefreshSnapshot` expose only
Core/module DTOs—never Revit API or WPF objects. `ModuleData` uses single-writer
construction: collection writes it on the Revit thread, the worker exclusively
adds hydration/topology/rule results, and UI consumers receive it only after all
worker stages complete. A newer collection request cancels the active analysis;
the refresh coordinator suppresses stale completion without displaying an error.
Fire Alarm SubCircuit cleanup is computed against the detached assignment copy
and is persisted only if the live blob still equals the captured value.

### 2.3 Selection & Highlight

```
User clicks topology node / diagram element
  → SelectionHighlightFacade.SelectElement(elementId)
  → SelectionHighlightFacade.HighlightElements(ids)
  → InspectorViewModel shows details
```

All Revit writes (select, highlight, reset) go through
`IExternalEventHandler` + `ExternalEvent`.

---

## 3. Module System

### 3.1 Discovery

`ModuleCatalog.Discover()` scans all loaded assemblies for public classes
implementing `IModuleDefinition`, validates against a set of expected
module IDs, and returns them sorted by `DisplayName`. If none are found,
a hardcoded fallback list is used.

### 3.2 IModuleDefinition Contract

| Member | Purpose |
|--------|---------|
| `ModuleId` | Unique string identifier |
| `DisplayName` | User-facing name || `Description` | Short description of the module |
| `Version` | Version string (semver) || `Capabilities` | `ModuleCapabilities` flags |
| `GetDefaultSettings()` | Default categories + parameter mappings |
| `CreateCollector()` | Factory → `IModuleCollector` |
| `CreateTopologyBuilder()` | Factory → `ITopologyBuilder` |
| `CreateRulePack()` | Factory → `IRulePack` |

### 3.3 Capabilities

`ModuleCapabilities` is a `[Flags]` enum:

| Flag | Value | Meaning |
|------|-------|---------|
| `Diagram` | 1 | Module supports schematic diagram rendering |
| `Wiring` | 2 | Module supports wire parameter assignment |
| `SymbolMapping` | 4 | Module supports custom device symbols |
| `CapacityGauges` | 8 | Module produces capacity data |
| `ConfigAssignment` | 16 | Module uses control-panel config assignment |
| `All` | 31 | All flags combined |

Capabilities are queried via `PulseAppController.HasCapability()`.
Optional feature interfaces (`IProvidesDiagramFeatures`,
`IProvidesWiringFeatures`, `IProvidesSymbolMapping`,
`IProvidesDeviceConfig`) are retrieved via
`PulseAppController.GetFeature<T>()`.

### 3.4 Registered Modules

| Module | ModuleId | Capabilities |
|--------|----------|-------------|
| Fire Alarm | `FireAlarm` | `Diagram \| Wiring \| SymbolMapping \| ConfigAssignment` |
| Lighting | `Lighting` | `CapacityGauges \| ConfigAssignment` |

### 3.5 Runtime Module Switching

`PulseWindowManager` is a shared singleton command entry-point for all module `IExternalCommand` implementations. When a Revit button is pressed:

- If the window is **already open** it calls `MainViewModel.SwitchModule(moduleId)` — which activates the new module, reloads settings, and fires a refresh — then brings the window to the foreground.
- If the window is **closed** it creates a new `MainWindow(uiApp, moduleId)`.

`MainViewModel.ModuleIconKind` (`PackIconKind`) is updated whenever the active module changes. The toolbar and settings dialog header bind to this property, showing `PackIconKind.Fire` for Fire Alarm and `PackIconKind.LightbulbOn` for Lighting.

### 3.6 Ribbon Button Theming

`App.cs` subscribes to `ricaun.Revit.UI.Utils.RibbonThemeUtils.ThemeChanged`. On startup it reads `RibbonThemeUtils.IsDark` to choose the initial icon variant; on each theme change it swaps both button images between `Light - Pulse - Fire.tiff` / `Dark - Pulse - Fire.tiff` and `Light - Pulse - Lighting.tiff` / `Dark - Pulse - Lighting.tiff`.

---

## 4. Extensible Storage Strategy

### 4.1 Schema Registry

Each data category has a stable **V2 GUID** defined in `SchemaDefinitions`.
V1 GUIDs and the briefly shipped experimental V2 GUIDs are retained only as
migration sources.

| Schema | GUID | Schema Name | Fields |
|--------|------|-------------|--------|
| Module Settings V2 | `1FB66B72-8149-4AAE-99C2-D0B1D1941716` | `PulseModuleSettingsV2` | `SchemaVersion` + `SettingsJson` + `PulseMarker` |
| Diagram Settings V2 | `5DCB9C9E-7E48-4620-81F6-80994DDA0502` | `PulseDiagramSettingsV2` | `DiagramSchemaVersion` + `DiagramSettingsJson` + `PulseMarker` |
| Topology Assignments V2 | `27DD41D4-F426-424F-A468-3471FD3303CA` | `PulseTopologyAssignmentsV2` | `TopologyAssignmentsVersion` + `TopologyAssignmentsJson` + `PulseMarker` |
| BOQ Settings V2 | `D2808285-F420-48C3-9B6E-8D053B751730` | `PulseBoqSettingsV2` | `BoqSettingsVersion` + `BoqSettingsJson` + `PulseMarker` |

All schemas are attached to a single `DataStorage` element named
`"PulseSettings"`, located via `FilteredElementCollector`.

### 4.2 Access Level

Read and write access remain `AccessLevel.Public`. Every V2 read requires the
`PulseMarker` value to equal `"Pulse"`, guarding against accidental entity
misidentification. Vendor-only write access is gated on replacing the current
two-character ricaun App Loader vendor identity (`RK`) with a stable valid
deployment vendor ID; Revit requires at least four characters.

### 4.3 Read / Write Flow

```
Read:
  1. Find DataStorage element named "PulseSettings"
  2. Prefer stable V2 and validate PulseMarker
  3. Fall back to experimental V2, then V1
  4. Run StoragePayloadMigrator version steps → deserialise JSON
  5. If no valid entity exists → return null / defaults

Startup migration (inside IExternalCommand context):
  1. Detect categories with legacy data but no stable V2 entity
  2. Transform payloads through the version chain
  3. Write all required V2 entities in one Transaction
  4. Retain legacy entities for rollback

Write (async path — normal operation):
  StorageFacade raises ExternalEvent
    → handler calls ExtensibleStorageService
      → opens Transaction
      → serialises to JSON
      → sets Entity on DataStorage
      → commits

Write (sync path — flush on re-entry):
  TopologyAssignmentsService.FlushToRevit(doc)
    → StorageFacade.SyncWriteTopologyAssignments(doc, store)
```

### 4.4 Fallback Strategy

- JSON fields store the full object graph; stable entities use schema version `2`.
- If the DataStorage element does not exist yet, it is created inside
  the write transaction.
- Unsupported future payload versions fail closed and return defaults rather
  than being silently downgraded.
- Stable V2 data wins over all legacy data. V1 entities are never deleted.

### 4.5 Storage Hardening Status

- [x] **Marker field** validated on every stable V2 read.
- [ ] **Vendor access level**: switch write access to
      `AccessLevel.Vendor` with the Pulse vendor ID to prevent
      accidental overwrites by third-party tools.
- [x] **V2 GUIDs + migration** with one startup transaction and retained legacy entities.
- [x] **Schema version chain** isolated in Revit-free `StoragePayloadMigrator`.

---

## 5. Diagram Scene Graph

### 5.1 Purpose

The **DiagramScene** is a logical, position-free snapshot of what the
diagram canvas should render. It sits between the ViewModel data
(`PanelInfo`, `LoopDrawInfo`) and the deterministic layout engine.

```
DiagramViewModel data → DiagramSceneBuilder.Build() → DiagramScene
                                                          ↓
                                               DiagramLayoutEngine
                                                          ↓
                                               DiagramLayoutSnapshot
                                                          ↓
                                               DiagramVisualHost layers
```

`DiagramLayoutEngine` contains no WPF or Revit references. It calculates paper,
level, panel, loop, wire, device, custom-symbol, overlay, and hit-region
coordinates with stable primitive IDs. The old imperative `DrawLevelsCore()`
implementation remains behind a temporary fallback flag until live visual and
export parity are accepted.

### 5.2 Scene Types

| Type | Description |
|------|-------------|
| `DiagramScene` | Root container: levels + panels + overlays |
| `LevelAnchor` | Horizontal level line with name, elevation, visibility |
| `PanelCluster` | Panel column with config, loop count, child loops |
| `LoopCluster` | Loop wire: flip, rank, wire count, colour, device rows + flat device list |
| `DeviceRow` | Devices at one elevation (grouped, with type breakdown) |
| `DeviceSlot` | Single device: address, type, resolved symbol key |
| `DiagramOverlay` | Warning/capacity annotation with count, severity, target Revit id, and optional utilisation fraction |
| `OverlayKind` | Enum: Warning, CapacityGauge, Info |
| `DiagramLayoutRequest` | Scene, configuration, symbols, paper choices, and viewport inputs |
| `DiagramLayoutSnapshot` | Immutable positioned primitives, paper bounds, hit regions, and loop-side groups |
| `DiagramVisualHost` | Six retained `DrawingVisual` layers plus central spatial hit testing |

The scene is rebuilt via `DiagramSceneBuilder.Build(vm)` at the end of
every data/overlay mutation and exposed as `DiagramViewModel.Scene`.

Rule findings walk graph parents and aggregate once onto each affected loop and
panel. Zone findings resolve through zone device IDs; system-level findings are
shown on every panel. `SystemMetricsCalculator.ComputeForPanel()` adds a
capacity chip when address or current utilisation reaches Warning. The persisted
`DiagramCanvasSettings.ShowWarnings` toggle controls rendering, so PNG/print
exports automatically match the canvas.

### 5.3 Retained Layers and Invalidation

The visual host owns one stable `DrawingVisual` for background, levels,
entities, wires, overlays, and selection/drag feedback. Hit regions remain pure
data and are resolved centrally by the host. Full data or configuration changes
replace the immutable layout snapshot once; panel/loop/level selection redraws
only the selection visual. Pan and zoom modify the existing transform only.

Level dragging records the latest pointer position and redraws one feedback
line at `DispatcherPriority.Render`. The level elevation and full layout are
updated once when the user commits the drag. Collection notifications from
levels, panels, SubCircuits, and overlays are coalesced through one scheduled
scene render.

PNG and print/PDF export render `DiagramVisualHost` directly with its logical
paper bounds, so viewport pan and zoom remain excluded from output.

### 5.4 Canvas Graph Model (Hybrid Canvas Readiness)

The **CanvasGraphModel** (`Core/Graph/Canvas/CanvasGraphModel.cs`) is a
topology-oriented internal model that sits between `ModuleData` and the
presentation layer.  It is built once per refresh by `CanvasGraphBuilder.Build()`.

```
ModuleData → CanvasGraphBuilder.Build() → CanvasGraphModel
                                              │
                    ┌─────────────────────────┼───────────────────────┐
                    ▼                         ▼                       ▼
          TopologyViewModel           Diagram renderer           CanvasOverlay list
          (retained card projection)  (retained visuals)         (warnings, capacity)
```

`CanvasGraphModel` is staged on the analysis worker and consumed by
`TopologyViewModel`; the UI does not rebuild it. `TopologyProjectionBuilder`
creates stable hierarchy records, and the view-model retains matching rows by
node ID. The topology currently uses its original nested card templates. A
flattened recycling-list prototype was rolled back because it did not preserve
the established visual design; virtualization remains future work.

#### Canvas Graph Types

| Type | Description |
|------|-------------|
| `CanvasGraphModel` | Root: panels, zones, overlays, node index |
| `PanelAnchor` | Panel with elevation, warning count, child loops |
| `LoopAnchor` | Loop with device count, warning count, device clusters |
| `ZoneAnchor` | Zone with device count, warning count |
| `DeviceCluster` | Devices at one elevation |
| `DeviceChip` | Single device: address, type, Revit id, warning count |
| `CanvasOverlay` | Warning / capacity / info annotation |
| `CanvasOverlayKind` | Enum: Warning, CapacityGauge, Info |

This model contains **no pixel positions or layout** — it is a pure
data graph.  A future layout engine will assign positions for the visual
canvas while the TreeView projection ignores them.

---

## 6. Settings Persistence

| Store | Backend | Scope |
|-------|---------|-------|
| Module settings (categories, param maps) | ES — ModuleSettings schema | Per-document |
| Diagram visibility (level line/text) | ES — DiagramSettings schema | Per-document |
| Topology assignments (configs, flips, wires, ranks) + `ModuleBlobs` generic per-module blobs (e.g. `"FireAlarm.SubCircuits"`, `"FireAlarm.DeviceRoles"`) | ES — TopologyAssignments schema | Per-document |
| BOQ settings (column visibility, grouping, sorting, custom columns) | ES — BoqSettings schema | Per-document |
| Device config (panels, wires, symbols) | JSON `%APPDATA%\Pulse\` | Per-machine |
| Diagram canvas settings (spacing, paper) | JSON `%APPDATA%\Pulse\` | Per-machine |
| Custom symbol definitions | JSON `%APPDATA%\Pulse\` | Per-machine |

All Extensible Storage writes go through `StorageFacade` → `ExternalEvent`
handlers → `ExtensibleStorageService` → Revit transaction.

---

## 7. Build Targets

| Target | Revit Version | Notes |
|--------|--------------|-------|
| `net48` | Revit 2024 | .NET Framework, Costura.Fody IL-merges dependencies |
| `net8.0-windows` | Revit 2026 | .NET 8, WPF |

---

## 8. Metrics Pipeline

### 8.1 Overview

The **System Intelligence Dashboard** runs on `MainViewModel.LoadNode` /
`Refresh` and is entirely stateless in the calculation layer.

```
MainViewModel.LoadNode(node) / Refresh()
  └─ MetricsPanelViewModel.LoadPanel(panelInfo, loopInfos, data, cfg)
       ├─ BuildCapacity()     → SystemMetricsCalculator.ComputeForPanel / ComputeForLoop
       ├─ BuildHealth()       → SystemMetricsCalculator.ComputeHealthIssues
       │                         + ComputeCapacityHealthIssues(_lastCap)
       ├─ BuildDistribution() → SystemMetricsCalculator.ComputeDistribution
       └─ BuildCabling()      → SystemMetricsCalculator.ComputeCabling (loops sorted numerically)
```

### 8.2 Metrics Layer

| Type | Location | Purpose |
|------|----------|---------|
| `MetricsThresholds` | `Core/Modules/Metrics/` | Warning=0.70, Critical=0.85 |
| `CapacityMetrics` | `Core/Modules/Metrics/` | Address/mA usage, status enum, computed summaries |
| `HealthIssueItem` | `Core/Modules/Metrics/` | Single health row: rule name, description, count, status, element ids |
| `DistributionGroup` | `Core/Modules/Metrics/` | Device-type group with name, count, fraction |
| `CablingMetrics` | `Core/Modules/Metrics/` | Per-loop cable data + aggregate total |
| `SystemMetricsCalculator` | `Core/Modules/Metrics/` | Stateless calculator — all `Compute*` methods |
| `SystemCheckPromptBuilder` | `Modules/FireAlarm/` | Builds structured AI review prompt string (FA-specific; moved out of Core) |

### 8.3 MaxAddresses Override

`ControlPanelConfig.MaxAddresses` (default `0`) lets users specify a
fixed address ceiling per panel. When non-zero it replaces the automatic
`AddressesPerLoop × loopCount` calculation in both `SystemMetricsCalculator`
and `InspectorViewModel`. Setting it back to `0` restores automatic behaviour.

### 8.4 Capacity Health Integration

After `BuildCapacity()` stores the computed `CapacityMetrics` in `_lastCap`,
`BuildHealth()` appends `ComputeCapacityHealthIssues(_lastCap)` to the
rule-based health items. This means address or mA overreach automatically
appears as Warning/Error rows in the Health Status section without any
duplication of threshold logic.

### 8.5 NAC Circuit Metrics Pipeline

When a SubCircuit node is selected, `MetricsPanelViewModel` computes four
circuit-level gauges from the node's properties and sub-device list:

| Property | Source |
|----------|--------|
| `MaNormal` | Sum of standby current draws across all assigned sounder devices (pure device current — EOL supervisory is **not** included) |
| `MaUsed` (Alarm Load) | Sum of alarm current draws across all assigned sounder devices |
| `ScMaMax` | Priority: (1) `OutputCurrentMaxMa` node property from `FireAlarmTopologyBuilder`; (2) assigned PSU config `OutputCurrentA × 1000`; (3) `max(MaNormal, MaUsed) × 1.25` |
| V-Drop / Remaining V | Derived from wire parameters (ρ, A) and cable length — unchanged |

When a **PSU host element** (`IsSubDeviceNode` = true) is selected, the same metrics pipeline aggregates across **all hosted SubCircuits** via `SubCircuitService.GetSubCircuitsByHost()`, and the dashboard also renders the Battery / PSU section (see §9.6).

**`GaugeControl` display when `Maximum = 0`:** shows `"value unit"` only
(e.g. `"425 mA"`), omitting the denominator and percent text, so an
unknown ceiling is still readable.

**3D Route toggle in Quick Actions:** `Metrics.Toggle3DRoutingRequested`
toggled `IsWireRoutingVisible` on the currently selected Loop or
SubCircuit node; if no compatible node is selected, a status-bar prompt
is shown instead.

---

### 8.6 Battery Metrics Pipeline

When a PSU host element is selected and a PSU config is assigned:

```
MetricsPanelViewModel.BuildBattery()
  └─ IsSubDeviceNode(_selectedNode)
       └─ SubCircuitService.GetSubCircuitsByHost(hostElementId)
            └─ SubCircuitPsuAssignments[hosted[0].Id] → psuName
                 └─ DeviceConfigService.LoadModuleConfig<FireAlarmDeviceConfig>()
                      └─ faDevCfg.PsuUnits.FirstOrDefault(p => p.Name == psuName)
                           └─ SystemMetricsCalculator.ComputePsuBatteryMetrics(hosted, fa, psuCfg)
                                └─ BatteryMetrics  (StandbyCurrentMa, AlarmCurrentMa, BatteryVoltageV, ...)
                                     └─ RecommendedCapacitySummary  e.g. "2× 12V/12.0Ah = 24.0 Ah  (req. 15.47 Ah)"
                                     └─ FormulaBreakdown            four-step equation trace
                                     └─ BatteryReportBuilder        FACP/PSU text deliverable
```

**`BatteryMetrics` key computed properties:**

| Property | Formula |
|----------|---------|
| `RequiredCapacityAh` | `(Is/1000 × ts + Ia/1000 × ta/60) × f` (EN 54-4) |
| `RecommendedBatteryCount` | Smallest even integer (2, 4, 6…) where `count × size ≥ reqAh` |
| `RecommendedBatteryUnitAh` | Matching standard size from sorted VRLA/AGM array |
| `RecommendedCapacitySummary` | `N× VV/X.XAh = Y.Y Ah  (req. Z.ZZ Ah)` with `unitV = VoltageV / 2` |
| `FormulaBreakdown` | Four lines: symbolic → values substituted → terms evaluated → result Ah |

---

## 9. Automated Verification

`Tests/Pulse.Core.Tests` is a C# 7.3-compatible xUnit project targeting
`net8.0-windows`. It references `Pulse.csproj` but exercises only Revit-free
Core and Fire Alarm domain types; Revit API packages remain compile-only and no
Revit API DLL is copied to the test output.

The 98-test suite covers battery and capacity calculations, every Fire Alarm
rule, SubCircuit V-drop health rows, Manhattan cable routing, device-role blob
round-trips, legacy topology-assignment migrations, report content, paper-sized
PNG rendering, formatted XLSX round-trips, and the performance-tracing
configuration-snapshot, extraction-plan, precedence, and value-formatting
primitives. It also verifies staged refresh ordering, cancellation, stage-specific
errors, DTO framework safety, shared-analysis parity and selective invalidation,
refresh request merging and stale-result suppression,
parameter and wire-routing queue coalescing, callback ownership, document
partitioning, assignment-save debounce, failure retention, and close flushes.
Core must not import
`Autodesk.Revit.*`; Revit document access and synchronous ES flushes belong in
`UI` / `Revit` services.

CI runs the Release test suite on `windows-latest` and separately builds the
`net48` Revit 2024 target.

---

## 10. Performance Diagnostics

`Core/Diagnostics/PerformanceTrace.cs` provides optional, Revit-free timing:

```
PerformanceSession (one refresh revision)
  └─ PerformanceScope (one measured operation)
       └─ PerformanceOperation (immutable elapsed time + aggregate counters)
            └─ IPerformanceSink
                 └─ CompositePerformanceSink
                      ├─ LoggerPerformanceSink → existing ILogger
                      └─ BufferedFilePerformanceSink → %APPDATA%/Pulse/pulse-performance.log
```

Tracing is disabled by default. `MainViewModel` enables it only when
`PULSE_PERF_TRACE=1`, `true`, or `yes` was set before Revit started. Disabled
calls return a singleton no-op scope; loops must record aggregate counters rather
than allocate or log once per element. The refresh pipeline correlates ExternalEvent
wait, Revit extraction, worker hydration/build/rules, final UI application, diagram,
metrics, configuration I/O, and routing-scan operations by revision.

### 10.1 Shared System Analysis

`SystemAnalysisSnapshotBuilder` runs after topology and rules inside the Revit-free
worker stage. It invokes `SystemMetricsCalculator` as the single formula source and
publishes one `SystemAnalysisSnapshot` on `ModuleData.Analysis`, keyed by:

```text
(dataRevision, assignmentRevision, configurationRevision, routingRevision)
```

The snapshot indexes panels, loops, devices, Revit element IDs, graph parents,
capacity, battery, health, distribution, calculated/routed cable lengths,
SubCircuit voltage drop, and diagram overlays. `MetricsPanelViewModel` selection
therefore performs stable-ID lookups and view-model projection only. Diagram, BOQ,
battery reports, and the system-check prompt consume the same published results.

Assignment-only rebuilds retain distribution, cabling geometry, and entity indexes.
SubCircuit wire changes recompute only voltage-dependent health; routing refreshes
reuse capacity, battery, distribution, rules, and overlays while updating routed
lengths, voltage drop, and indexes from the new extraction.

See `PERFORMANCE_TEST.md` for the operation reference and repeatable baseline
worksheet. No customer model paths or element values are emitted by the
performance sink.

`ConfigurationSnapshotProvider.Shared` owns the process-session cache for
`DeviceConfigStore`, custom symbols, and diagram canvas settings. A successful
save invalidates only its corresponding component and increments one monotonic
configuration revision. Explicit Refresh checks file timestamps for external
edits. `MainViewModel` captures one snapshot before raising the refresh event and
passes it to topology, diagram, inspector, metrics, BOQ, and report consumers.
Module-config blobs are parsed once per snapshot store/module/type tuple through
the `DeviceConfigService` weak cache. Editors continue to load mutable working
copies and publish one coherent save.

`ParameterExtractionPlan` combines deduplicated module mappings with configured
BOQ fields before an ExternalEvent is raised. One `RevitExtractionContext` then
owns category, type-parameter, family/type display, and host-level caches for
that refresh. Instance parameters are enumerated once per element, type
parameters once per unique type, and only requested values are materialized into
the Revit-free `ElementData` result. The separate 30-element BOQ parameter scan
remains discovery-only; selecting a new field requests a scoped refresh before
the BOQ rows are repopulated.

`Core/Coordination/RefreshCoordinator.cs` is the single refresh state machine.
It applies diagram-, metrics-, and assignment-only projections locally, merges
collection reasons across a 75 ms debounce window, retains requests received
during an active run, and uses monotonic revisions to prevent stale results from
replacing newer UI state. `Revit/Services/RefreshPipeline.cs` serializes the
remaining Revit collection requests and validates the captured document identity.

ExternalEvent writers own immutable request queues rather than exposing mutable
pending payloads. Parameter writes coalesce by element/parameter key and execute
one transaction per drained batch. Assignment, diagram, BOQ, and module-settings
saves retain only the latest serialized snapshot while preserving every request
callback. Assignment edits are detached and debounced for 350 ms; persistence is
acknowledged only after the Revit save callback, and a failed revision remains
available for a safe flush. Wire-routing requests remain a separate transaction
responsibility, coalescing only repeated work for the same loop. Every queued
model request carries a process-stable document identity and refuses to execute
against another active document.

---

## 11. How to Add a Module

1. Create `Modules/YourModule/` with a class implementing `IModuleDefinition`.
2. Declare `Capabilities` flags for the features your module supports.
3. Optionally implement feature interfaces:
   - `IProvidesWiringFeatures` — wire parameter key for Revit write-back
   - `IProvidesSymbolMapping` — custom device-type symbol library
   - `IProvidesDeviceConfig` — hardware device config; return your `IModuleDeviceConfig`
     subclass from `GetDefaultDeviceConfig()`; load/save via
     `DeviceConfigService.LoadModuleConfig<T>(moduleId)` /
     `DeviceConfigService.SaveModuleConfig(moduleId, config)` — stored as a JSON blob in
     `DeviceConfigStore.ModuleConfigBlobs[moduleId]`; Core never inspects the value.
4. Implement `IModuleCollector`, `ITopologyBuilder`, `IRulePack`.
5. In your `IModuleCollector.Collect()`, create a module-specific payload class
   (e.g. `YourModulePayload`) and assign it: `data.Payload = new YourModulePayload()`.
6. In your `ITopologyBuilder`, `IRulePack`, and any UI consumers, retrieve it with
   `data.GetPayload<YourModulePayload>()` — returns `null` for other modules.
7. `ModuleCatalog.Discover()` finds it automatically via reflection.

> **`ModuleData.Payload` pattern** — `ModuleData` carries only a single `object Payload`
> slot plus the generic graph (`Nodes`, `Edges`) and cross-cutting fields (`Levels`,
> `RuleResults`, etc.). All module-specific typed entities live in the payload class,
> keeping `ModuleData` module-agnostic.
