# Pulse — Performance and Responsiveness Implementation Plan

> Created: July 19, 2026.
> Scope: runtime performance, UI responsiveness, refresh correctness, and
> scalability for the Fire Alarm and Lighting modules in Revit 2024/.NET
> Framework 4.8 and Revit 2026/.NET 8.

This plan turns the performance review into ordered, independently verifiable
work. It supplements `IMPLEMENTATION_PLAN.md`; it does not reopen completed
feature phases.

## Goals and non-negotiable constraints

- Keep Revit API access on the Revit API thread.
- Keep every model mutation inside a `Transaction` raised through an
  `ExternalEvent`.
- Move only Revit-free DTO processing to worker threads.
- Keep the modeless WPF window responsive throughout refresh and editing.
- Preserve Revit 2021+ backportability, C# 7.3 compatibility, and both current
  build targets.
- Preserve diagram appearance, exports, assignments, expansion state, and
  selection behavior.
- Make performance changes measurable; do not accept an optimization solely
  because it appears faster on a small model.

## Current hotspots

1. `CollectDevicesHandler.Execute` performs collection, payload hydration,
   topology building, rule evaluation, level collection, and completion on the
   Revit thread.
2. `RevitCollectorService.GetElements` repeatedly resolves categories, levels,
   types, mapped parameters, and then all instance/type parameters.
3. `DiagramPanel.DrawLevels` reloads JSON configuration, clears the canvas, and
   recreates the complete WPF visual tree. Selection and level dragging can
   trigger the same full path.
4. `MainViewModel`, `TopologyViewModel`, `DiagramPanel`, and metrics code load
   the same device configuration independently.
5. Refreshes, writes, and Extensible Storage saves use mutable handler state and
   have no shared coalescing policy.
6. Metrics, diagram overlays, BOQ, and reports independently recompute related
   system analysis.
7. The topology UI clears and recreates all view models and uses deeply nested,
   non-virtualized `ItemsControl` instances.

## Delivery map

| Phase | Work item | Depends on | Size | Primary result |
|---|---|---:|:---:|---|
| 0 | Baseline instrumentation | — | S | Trustworthy timings and counts |
| 1 | Configuration snapshots | 0 | M | No repeated JSON reads in hot UI paths |
| 2 | Revit collector optimization | 0 | M–L | Less Revit-thread work per element |
| 3 | Refresh and write coordination | 0 | L | No dropped/duplicated refresh or write work |
| 4 | Staged refresh pipeline | 1–3 | L | Revit thread released before Core analysis |
| 5 | Shared analysis snapshot | 4 | L | Metrics computed once per revision |
| 6 | Layered diagram renderer | 0–1, 5 helpful | XL | Smooth interaction without full redraws |
| 7 | Incremental, virtualized topology | 3–5 | L–XL | Scalable navigation for large systems |
| 8 | Routed-wire invalidation | 2–4 | M | Avoid full curve scans when unchanged |
| 9 | Stabilization and rollout | all | M | Regression protection and documented budgets |

Size legend: S ≈ ≤1 day, M ≈ 2–4 days, L ≈ 1–2 weeks, XL ≈ 2+ weeks.

---

## Phase 0 — Baseline instrumentation

### 0.1 Performance trace primitives

Add Revit-free timing utilities under `Core/Diagnostics/`:

- [x] `PerformanceOperation`: immutable result containing operation name,
      elapsed milliseconds, refresh revision, module ID, and integer counters.
- [x] `IPerformanceSink`: accepts completed operations.
- [x] `PerformanceScope`: `IDisposable` wrapper around `Stopwatch`.
- [x] `PerformanceSession`: correlates nested operations for one refresh.
- [x] Default sink writes concise entries through the existing `ILogger` path.
- [x] Make tracing cheap when disabled; no per-device log messages.

Required timing points:

- [x] ExternalEvent wait time and Revit extraction time.
- [x] Pre-build hydration, topology build, and rule evaluation.
- [x] UI snapshot application.
- [x] topology view-model construction/reconciliation.
- [x] metrics/analysis calculation.
- [x] diagram logical-scene construction and diagram rendering separately.
- [x] configuration load/save and routed-wire scan.

Required counters:

- [x] configured categories and requested parameter names.
- [x] elements, unique types, levels, nodes, edges, panels, loops, and devices.
- [x] rule findings and analysis entries.
- [x] diagram primitives, hit-test elements, and WPF `UIElement` count.
- [x] topology rows and visible rows.

### 0.2 Repeatable scenarios

Create `PERFORMANCE_TEST.md` with a manual matrix:

- [x] Small project: fewer than 200 devices.
- [x] Medium project: approximately 1,000 devices.
- [x] Large project: 5,000 devices where available.
- [x] Cold start and first refresh.
- [x] Ten consecutive refreshes with no model changes.
- [x] Rapid loop/panel selection.
- [x] Open and navigate topology and metrics.
- [x] Pan/zoom diagram and drag a level for five seconds.
- [x] Assign panel/loop/wire/PSU values rapidly.
- [x] Draw, clear, and then refresh routed wiring.
- [x] Export diagram and BOQ after the renderer changes.

Record median and slowest timings for each scenario. Retain raw logs with the
test notes; do not commit customer model data.

### Acceptance criteria

- [x] One refresh produces one correlated timing record with all main stages.
- [x] Instrumentation builds under `net48` and `net8.0-windows`.
- [x] Disabled tracing uses a singleton no-op scope and performs no per-item logging.
- [x] Baseline numbers are recorded before Phase 1 begins.

> **Status: complete** (July 19, 2026) — 54 tests pass, both production targets
> build with zero warnings, and the Revit 2026 baseline is recorded in
> `PERFORMANCE_TEST.md`. Nine refreshes confirm a 1,399.20 ms warm median, of
> which Revit extraction consumes 1,303.74 ms. Phase 1 may begin.

---

## Phase 1 — Configuration snapshots and hot-path I/O removal

### 1.1 Session configuration provider

Add `Core/Settings/ConfigurationSnapshotProvider.cs` and an interface usable by
view models and module services.

- [x] Load `DeviceConfigStore`, custom symbols, and canvas settings once per
      session/revision.
- [x] Expose a monotonically increasing `ConfigurationRevision`.
- [x] Return a stable snapshot for the duration of a refresh; consumers must not
      independently call `Load()`.
- [x] Invalidate after the corresponding save operation or existing save event.
- [x] On an explicit user Refresh, compare `LastWriteTimeUtc` so
      externally edited JSON files are detected without reading them on every
      interaction.
- [x] Keep parsing and fallback/default behavior in the existing services; the
      provider owns caching, not file-format rules.
- [x] Ensure event subscription is paired on `Loaded`/`Unloaded`, or use a weak
      subscription, so a reloaded control receives future invalidations.

Update consumers:

- [x] `MainViewModel` obtains one config snapshot for refresh hydration and UI
      application.
- [x] `TopologyViewModel.LoadFromModuleData` receives configuration/options
      rather than loading them.
- [x] `DiagramViewModel` and `DiagramPanel` receive symbol, paper, and canvas
      snapshots rather than reading files.
- [x] `InspectorViewModel`, `MetricsPanelViewModel`, BOQ, and report paths reuse
      the same revision.
- [x] `SymbolMappingOrchestrator` and configuration editors invalidate or
      replace the cached snapshot after a successful save.

### 1.2 Module configuration parsing

- [x] Parse each `ModuleConfigBlobs[moduleId]` once per configuration revision.
- [x] Cache module-specific objects by `(configurationRevision, moduleId,
      targetType)`.
- [x] Remove nested calls where `LoadModuleConfig<T>(moduleId)` reloads the
      complete device configuration.

### Tests

- [x] Unit tests prove repeated reads return the same revision without another
      file load.
- [x] Saving invalidates the snapshot exactly once.
- [x] A changed file timestamp is detected on explicit refresh.
- [x] Invalid JSON still produces the same safe defaults as today.
- [x] Concurrent readers never observe a partially replaced snapshot.

### Acceptance criteria

- [x] Zero configuration file reads during selection, pan, zoom, popup open,
      level drag, or metrics-only rebuild.
- [x] At most one read of each configuration file per revision.
- [x] Saving in Device Config or Symbol Designer updates open views without
      restarting Pulse.

> **Status: complete** (July 19, 2026) — 60 tests pass and both build targets
> compile with zero warnings. In the matched nine-refresh Revit 2026 run,
> device-config reads fell from 643 to 1, symbol reads from 115 to 1, and canvas
> reads from 113 to 1. All three reads occurred at startup (`revision=0`), with
> none during refresh or interaction. Warm total refresh improved 1.7% and UI
> snapshot application improved 14.2%. A live Device Config save caused one
> post-save provider reload, advanced refresh revision 10 to 11, and updated the
> open views without restarting Pulse.

---

## Phase 2 — Revit collector optimization

### 2.1 Per-refresh extraction context

Extend or replace `RevitCollectorService` internals with a
`RevitExtractionContext`. It exists only during one ExternalEvent execution.

- [x] Cache category resolution by case-insensitive category name.
- [x] Deduplicate configured category names before creating collectors.
- [x] Change `ModuleSettings.GetAllRevitParameterNames()` to return distinct,
      non-empty names using case-insensitive comparison.
- [x] Cache `LevelSnapshot` by `ElementId`; retrieve a host level once.
- [x] Cache element type and its parameter snapshot by type `ElementId`.
- [x] Cache stable family/type display metadata used by BOQ.
- [x] Keep all cached values Revit-free before returning from the handler.

### 2.2 Parameter extraction plan

Add a Revit-free `ParameterExtractionPlan` generated from:

- module parameter mappings;
- standard Pulse metadata fields;
- visible/custom BOQ fields;
- module-specific requirements.

Implementation:

- [x] Build a distinct requested-name set once per refresh.
- [x] Enumerate instance parameters once and type parameters once, materializing
      a case-insensitive value dictionary.
- [x] Resolve requested values from the dictionaries instead of performing a
      separate `LookupParameter` and type lookup for every name.
- [x] Prefer stable built-in parameter access for the existing elevation offset
      fallback; keep localized-name lookup last.
- [x] Preserve instance-over-type precedence.
- [x] Preserve the current string conversion semantics for all storage types.

### 2.3 BOQ field scope

- [x] Pass configured BOQ columns into the extraction plan.
- [x] Stop copying every instance and type parameter during a normal refresh.
- [x] Keep the existing sampled parameter-discovery ExternalEvent for the BOQ
      picker.
- [x] When a user adds a newly discovered BOQ field, request a refresh carrying
      that field before showing its values.

### 2.4 Category collection

- [x] Use one `FilteredElementCollector` per distinct configured category.
- [x] Deduplicate elements by `ElementId` if categories/settings overlap.
- [x] Pre-size result collections where a cheap count is already available; do
      not add a second Revit enumeration solely to obtain a count.

### Tests and verification

- [x] Revit-free tests for plan deduplication and instance/type precedence.
- [x] Characterization tests for numeric, integer, string, and ElementId value
      formatting.
- [x] Live test compares collected device, panel, loop, property, and BOQ values
      before and after the refactor.
- [x] Add counters for type-cache hits and requested versus enumerated fields.

### Acceptance criteria

- [x] Each unique type and host level is resolved at most once per refresh.
- [x] No duplicate requested parameter names.
- [x] Default refresh does not capture unrelated parameters.
- [x] Medium-project Revit extraction time improves by at least 25% without a
      property or BOQ regression; otherwise retain the cleaner implementation
      only if measurements identify a later dependent benefit.

> **Status: complete** (July 19, 2026) — 69 tests pass and both Release targets
> compile with zero warnings. The corrected matched Revit 2026 run reduced warm
> extraction from 1,314.66 ms to 153.96 ms (88.3%) and warm total refresh from
> 1,375.64 ms to 204.28 ms (85.2%). Normal refreshes requested 16 mapped fields;
> the BOQ refresh requested 17 and populated the selected field. Exactly 27 type
> misses matched 27 unique types, two host-level misses served 542 hits, and all
> nine main revisions preserved devices, panels, loops, topology, and findings.

---

## Phase 3 — Refresh, write, and save coordination

### 3.1 Refresh coordinator

Add `Revit/Services/RefreshCoordinator.cs` with flags:

- `ModelChanged`
- `SettingsChanged`
- `AssignmentsChanged`
- `DiagramOnly`
- `MetricsOnly`
- `RoutingChanged`

Behavior:

- [x] Replace direct `ExecuteRefresh()` calls with `RequestRefresh(reason)`.
- [x] Merge compatible requests received during a short debounce window.
- [x] If a request arrives while a refresh is running, retain the strongest
      pending reason and run it after completion; never silently drop it because
      `IsLoading` is true.
- [x] Diagram-only and metrics-only changes never start a Revit collection.
- [x] Assignment changes update local snapshots immediately, then persist and
      recompute only their affected projections.
- [x] Expose refresh state and status text from one owner.
- [x] Tag each run with a revision; a completion from an older revision cannot
      overwrite newer UI state.

### 3.2 Responsibility-specific ExternalEvent queues

Retain one handler per responsibility, but replace public mutable pending fields
with immutable work items and owned queues.

Parameter writes:

- [x] `ParameterWriteRequest` contains document identity, immutable writes, and
      its own completion/error callbacks.
- [x] Coalesce duplicate `(ElementId, ParameterName)` writes so the latest value
      wins before execution.
- [x] Drain one logical batch in one transaction.
- [x] Preserve callbacks for every accepted request.
- [x] Reject or cancel requests when the active document no longer matches.

Extensible Storage saves:

- [x] Clone/serialize an immutable assignment snapshot before enqueueing.
- [x] Debounce assignment saves by 250–500 ms.
- [x] Keep only the newest unsaved assignment revision.
- [x] Use the existing synchronous, Revit-thread flush path at safe command/window
      shutdown boundaries.
- [x] Apply the same latest-revision pattern to diagram and BOQ settings where
      rapid edits are possible.

Other handlers:

- [x] Wire routing, element picking, and highlighting remain separate because
      their transaction and interaction semantics differ.
- [x] Check every `ExternalEvent.Raise()` result and log rejected/pending states.

### Tests

- [x] Deterministic queue tests: FIFO, coalescing, callback ownership, failure,
      document mismatch, and re-entrant enqueue.
- [x] Refresh tests: idle request, request while running, reason promotion,
      stale completion, and multiple rapid requests.
- [x] Assignment save tests confirm the latest revision wins and close flushes.

### Acceptance criteria

- [x] Ten rapid edits produce one coalesced save and the minimum required model
      transactions.
- [x] No callback is replaced by a later request.
- [x] A refresh requested during an active refresh always runs or is safely
      subsumed by a newer, stronger refresh.
- [x] Switching documents prevents queued work from touching the wrong document.

> Completed July 19, 2026. The deterministic suite has 80 passing tests,
> including a ten-edit/one-save debounce test, failed-save retention, callback
> ownership, re-entrant enqueue, document partitioning, reason promotion, and
> stale completion suppression. The first live run exposed a redundant WPF
> dispatcher hop that left a manual refresh pending until the Pulse window
> closed; `RefreshPipeline` now raises directly from the coordinated request and
> traces every raise result. The corrected Revit 2026 run completed nine accepted
> refresh revisions without stale counts or a stuck state. The first manual warm
> refresh completed in 243.16 ms; the seven-request stress sequence settled with
> a 198.11 ms median and 174.24 ms final refresh. Six live routing batches each
> executed one matching-document transaction with zero rejected documents.
> Human assignment toggles were spaced beyond the 350 ms debounce and therefore
> persisted individually; all 16 saves completed in 10.13–13.83 ms, while the
> exact sub-350 ms coalescing contract remains covered deterministically.

---

## Phase 4 — Staged refresh pipeline

### 4.1 Define stage boundaries

Refactor the refresh lifecycle into explicit results:

1. `RevitExtractionResult` — populated on the Revit thread.
2. `AnalysisResult` — populated by Revit-free Core/module code.
3. `UiRefreshSnapshot` — complete, immutable input for UI application.

The Revit stage includes:

- collector calls;
- project level extraction;
- any required Extensible Storage reads;
- copying session configuration and in-memory assignments into DTO values.

The worker stage includes only after a thread-safety audit:

- module topology builder;
- rule pack evaluation;
- canvas graph/layout-model preparation that has no WPF dependency;
- shared system analysis from Phase 5.

### 4.2 Remove UI-owned pre-build work

- [x] Replace `MainViewModel`'s `PreBuildHook` lambda with a module-level,
      Revit-free hydration service receiving explicit configuration and
      assignment snapshots.
- [x] Hydrate roles, compliance limits, address capacities, and SubCircuits
      without disk reads or WPF references.
- [x] Keep stale SubCircuit cleanup explicit: compute cleanup candidates in
      analysis, then queue persistence separately if data changed.

### 4.3 Worker execution and stale-result protection

- [x] `RefreshPipeline` captures the required module services and immutable
      inputs before starting work.
- [x] Use `Task.Run` only for the Revit-free stage.
- [x] Carry a cancellation token and refresh revision.
- [x] Do not publish partially built `ModuleData`.
- [x] Marshal exactly one final UI-apply callback through `Dispatcher.BeginInvoke`.
- [x] Drop stale results without showing an error.
- [x] Report genuine failures by stage and always restore loading state.

### 4.4 DTO safety audit

- [x] Verify `ModuleData`, payloads, nodes, edges, rule results, levels, and
      `ElementData` contain no `Autodesk.Revit.DB` or WPF objects.
- [x] Add an architecture test that scans Core/module public DTO property types
      for Revit API assemblies.
- [x] Treat published results as immutable. Where full immutability is too large
      a change, enforce single-writer construction and read-only publication.

### Tests and acceptance criteria

- [x] Unit test stage ordering, cancellation, stale-result dropping, and errors.
- [x] Existing 51+ Core tests remain green on the worker thread.
- [x] Live test proves Revit remains interactive during topology/rule analysis.
- [x] Revit-thread duration ends after extraction and required document reads.
- [x] UI applies one completed revision; no partial topology/diagram state appears.

Implementation and live acceptance completed on 2026-07-19. Release verification
passes for both `net8.0-windows` and `net48`; 85 Core tests pass. Seven live
revisions each produced one worker result and one complete UI snapshot.

---

## Phase 5 — Shared system analysis snapshot

### 5.1 Analysis model

Add `Core/Modules/Metrics/SystemAnalysisSnapshot.cs` and
`SystemAnalysisSnapshotBuilder.cs`.

The snapshot is keyed by stable entity IDs and contains:

- [x] panel and loop capacity metrics;
- [x] panel and PSU battery metrics;
- [x] health issues grouped by system, panel, loop, and SubCircuit;
- [x] device distributions;
- [x] cable summaries and routed/calculated lengths;
- [x] SubCircuit voltage-drop results;
- [x] warning/capacity overlay inputs;
- [x] lookup indexes for panel, loop, device, Revit element, and parent relation.

Snapshot key:

`(dataRevision, assignmentRevision, configurationRevision, routingRevision)`.

### 5.2 Consumer migration

- [x] `MetricsPanelViewModel` selects precomputed slices instead of executing all
      calculators on every selection.
- [x] `DiagramSceneBuilder` reads overlay values from the snapshot.
- [x] BOQ battery rows and `BatteryReportBuilder` consume the same battery result.
- [x] `SystemCheckPromptBuilder` reads shared health/distribution values.
- [x] Keep calculator methods as the single formula implementation; the builder
      orchestrates and indexes them rather than duplicating formulas.

### 5.3 Incremental invalidation

- [x] Assignment changes invalidate only dependent metrics where practical.
- [x] Wire selection invalidates cabling/voltage-drop projections, not unrelated
      battery or rule data.
- [x] Configuration changes may conservatively rebuild the whole analysis
      snapshot initially; optimize finer invalidation only after measurement.

### Tests and acceptance criteria

- [x] Snapshot values equal the existing calculators for representative systems.
- [x] Metrics, overlay, BOQ, report, and AI prompt show identical values.
- [x] Selection performs dictionary/index lookup plus view-model projection only.
- [x] Repeated panel/loop selection has a median response below 50 ms on the
      medium scenario.

Implementation and live acceptance completed on 2026-07-19. In the Revit 2026
medium scenario, 21 metrics projections completed with a 0.99 ms median,
2.77 ms P95, and 10.11 ms maximum. The shared analysis took 18.85 ms on the
cold revision and 4.15 ms on the warm revision. Diagram overlays and BOQ were
also verified manually, and the deterministic suite contains 93 passing tests.

---

## Phase 6 — Layered diagram renderer

This phase is intentionally incremental. Preserve the current renderer behind a
temporary fallback until export and visual parity are verified.

### 6.1 Extract deterministic layout

Add Revit-free diagram layout types under `Core/Graph/Canvas/`:

- [x] `DiagramLayoutRequest`
- [x] `DiagramLayoutSnapshot`
- [x] primitives for lines, rectangles, text, symbols, warning badges, and hit
      regions
- [x] stable primitive IDs and layer IDs
- [x] `DiagramLayoutEngine`

Move coordinate, level, paper, panel, loop, SubCircuit, wiring, and overlay
placement out of `DiagramPanel.DrawLevels`. The engine must not reference WPF.

- [x] Preserve loop flip/rank behavior and stored offsets.
- [x] Preserve paper scaling and visibility rules.
- [x] Preserve warning overlay targets.
- [x] Add deterministic layout tests for small representative scenes.

### 6.2 DrawingVisual host

Add `UI/Controls/DiagramVisualHost.cs`:

- [x] Render non-interactive primitives with `DrawingContext` or retained
      `DrawingVisual` layers.
- [x] Use frozen, shared brushes, pens, geometries, and typefaces.
- [x] Keep only true controls/popups as WPF elements.
- [x] Maintain a spatial hit-region index and route pointer events centrally.
- [x] Keep the existing transform-based pan/zoom behavior.

Layers:

1. paper/background;
2. levels;
3. panels/devices/symbols;
4. wires;
5. warning/capacity overlays;
6. selection and drag feedback;
7. hit regions.

### 6.3 Dirty-layer invalidation

- [x] Selection changes redraw only selection/overlay layers.
- [x] Popup open/close does not rebuild layout.
- [x] Pan/zoom changes transforms only.
- [x] Level dragging updates at most once per dispatcher render frame and avoids
      configuration reads.
- [x] Paper/config/data changes rebuild the necessary layout layers once.
- [x] Coalesce collection-change notifications from `LoadLevels`, `LoadPanels`,
      and `LoadSubCircuits` into one scene update.

### 6.4 Export compatibility

- [x] Update `DiagramExportService` to render the visual host or the layout
      snapshot directly.
- [x] PNG dimensions, print/PDF scale, warning overlays, and visibility settings
      remain unchanged.
- [x] Keep export independent from the current viewport pan/zoom unless the
      existing command explicitly exports the viewport.

### Tests and acceptance criteria

- [x] Unit-test layout coordinates, stable IDs, visibility, flip state, paper
      bounds, and overlay anchors.
- [x] Add pixel-dimension and non-empty render tests for PNG.
- [x] Manual side-by-side visual comparison on light and dark themes.
- [x] Selecting a loop or panel does not run full layout and creates no new base
      visual elements.
- [x] Level dragging sustains at least 30 FPS on the medium scenario, targeting
      60 FPS on normal hardware.
- [x] Full medium-scene diagram render improves by at least 50%, or meets a
      measured sub-150 ms target, while preserving output.

Implementation and live acceptance completed on 2026-07-19. The accepted
Revit 2026 run rendered 473 primitives through six retained visual layers in
39.10 ms cold and 5.14 ms warm median. Selection-layer updates had a 0.22 ms
median and created no base visuals or layouts. Across 165 drag frames, the
active P95 frame interval was 18.37 ms (54.4 FPS floor), clearing the 30 FPS
requirement. The first live pass exposed sparse WPF hit testing and repeated
hover updates; it was rejected, corrected with a transparent input surface and
hover-state deduplication, then retested successfully.

---

## Phase 7 — Incremental and virtualized topology UI

### 7.1 Stable topology projection

- [x] Add a pure `TopologyProjectionBuilder` producing stable row/node records
      from `ModuleData`, assignments, options, and analysis.
- [x] Index existing `TopologyNodeViewModel` instances by stable node ID.
- [x] Update retained nodes in place, add new nodes, and remove missing nodes.
- [ ] Preserve expansion, selection, checkbox state, multi-selection, and scroll
      anchor without saving/loading them through disk during refresh.
- [x] Publish collection changes in a batch/reset rather than hundreds of
      individual notifications.
- [x] Do not rebuild `CanvasGraph` twice; consume the staged refresh result.

### 7.2 Virtualized hierarchy

Replace the nested root/child `ItemsControl` structure with a flattened visible
row projection hosted by a virtualized WPF `DataGrid` or `ListBox`.

- [ ] Each row carries depth, expanded state, node type, and stable ID.
- [ ] Expanding/collapsing changes only the flattened visible range.
- [ ] Enable recycling virtualization and content scrolling.
- [ ] Preserve all assignment ComboBoxes, action buttons, warning badges, and
      checkboxes through row templates.
- [ ] Support multi-row selection.
- [ ] Checkbox state remains per row and is not silently overwritten by a
      check-all action.
- [ ] Avoid a variable-height layout where possible so virtualization remains
      reliable.

### 7.3 Metrics/UI notification control

- [x] Selection changes update metrics once after selection stabilizes.
- [x] Use bulk replacement for health, distribution, cabling, and SubCircuit
      member rows.
- [x] Avoid dispatching multiple `RebuildMetrics` calls for one assignment.

### Tests and acceptance criteria

- [x] Projection and diff tests cover insert, remove, move, rename, expansion,
      selection, and checkbox preservation.
- [ ] Manual tests cover keyboard navigation and multi-selection.
- [ ] Number of realized row containers stays proportional to viewport size.
- [ ] A 5,000-node topology opens and scrolls without multi-second UI stalls.
- [ ] BOQ DataGrid virtualization remains unchanged and green.

Phase 7.1 and 7.3 were implemented on 2026-07-19: the pure structural
projection is enriched from refresh-stable configuration/assignment snapshots,
stable row instances are retained, CanvasGraph is staged once, selection work
is coalesced, and metrics rows publish in bulk. The initial Phase 7.2 flattened
row template caused an unacceptable visual regression and was rolled back to
the exact pre-Phase-7 topology view. Virtualization, multi-selection, scroll
anchor preservation, and their live acceptance criteria remain incomplete and
must be redesigned with strict visual parity. The former topology had no row
checkbox or check-all surface; no new check-all behavior was introduced.

---

## Phase 8 — Routed-wire scan and reconciliation

### 8.1 Routing revision

- [ ] Add a per-document `RoutingRevision` maintained by Pulse routing writes.
- [ ] Cache routed length results by document identity and revision.
- [ ] Invalidate after successful create, replace, or clear routing operations.
- [ ] Invalidate conservatively on document change signals affecting relevant
      `CurveElement`/line-style elements, with a throttled check.
- [ ] Do not use an unthrottled `Idling` handler.

### 8.2 Targeted reconciliation

- [ ] When only one loop/SubCircuit routing changes, recompute its length and
      affected cabling/v-drop analysis rather than scanning all model lines.
- [ ] Store/resolve the sanitized routing key once.
- [ ] Batch deletion and creation for one routing command in one transaction.
- [ ] Do not redraw model lines during a normal data refresh.

### Tests and acceptance criteria

- [ ] Key normalization and revision-cache tests.
- [ ] Live test external deletion/edit of a Pulse model line is eventually
      detected without permanent stale results.
- [ ] Repeated unchanged refreshes perform zero full curve-element scans after
      the initial routing snapshot.

---

## Phase 9 — Stabilization, documentation, and rollout

### 9.1 Automated verification

- [ ] Run `dotnet test` after every work item.
- [ ] Build both `net48` and `net8.0-windows` after every Revit/UI work item.
- [ ] Add architecture tests preventing Revit/WPF types from entering worker DTOs.
- [ ] Add deterministic concurrency tests; avoid timing-dependent sleeps.
- [ ] Keep performance thresholds out of general CI until runner variance is
      measured. Functional invariants and allocation/count limits may gate CI.

### 9.2 Manual verification

Extend `SMOKE_TEST.md` for:

- [ ] Refresh during rapid edits.
- [ ] Active-document switch with pending refresh/write work.
- [ ] Close/reopen persistence after debounced saves.
- [ ] Light/dark diagram parity and selection hit testing.
- [ ] Level drag, pan, zoom, export, and print/PDF.
- [ ] Topology expansion, multi-selection, checkboxes, assignments, and scrolling.
- [ ] BOQ custom parameter selection after scoped extraction.
- [ ] Routed-wire create/edit/delete/cache invalidation.
- [ ] Revit 2024 and Revit 2026 App Loader runs.

### 9.3 Documentation and cleanup

- [ ] Update `ARCHITECTURE.md` with the staged refresh flow, snapshot revisions,
      handler queues, analysis cache, and diagram layers.
- [ ] Update `MANUAL.md` only where user-visible behavior changes.
- [ ] Remove the legacy diagram renderer after one successful release/test cycle.
- [ ] Remove temporary comparison telemetry after budgets are stable, retaining
      lightweight production timing hooks.

### Release gates

- [ ] No regression in collected devices, rules, assignments, BOQ values, or
      diagram exports.
- [ ] No Revit API access appears on a worker thread.
- [ ] No model write occurs outside a transaction.
- [ ] No lost refresh, write callback, or final assignment revision in stress tests.
- [ ] Cold refresh does not regress by more than 5% unless a documented feature
      tradeoff is approved.
- [ ] Medium-project unchanged refresh improves by at least 30% from baseline.
- [ ] Selection-only interactions remain below 50 ms median.
- [ ] Diagram pan/zoom remains transform-only and visually smooth.

---

## Recommended branch/commit sequence

1. `codex/perf-telemetry-baseline`
2. `codex/perf-config-snapshots`
3. `codex/perf-collector-context`
4. `codex/perf-refresh-coordinator`
5. `codex/perf-external-event-queues`
6. `codex/perf-staged-refresh`
7. `codex/perf-analysis-snapshot`
8. `codex/perf-diagram-layout`
9. `codex/perf-diagram-visual-host`
10. `codex/perf-topology-projection`
11. `codex/perf-topology-virtualization`
12. `codex/perf-routing-revision`
13. `codex/perf-stabilization`

Each change should be independently buildable and preserve the fallback path
until its replacement is verified. Update this plan's checkboxes and record the
before/after measurements in `PERFORMANCE_TEST.md` as work ships.

## Definition of done for the programme

- [ ] All phase acceptance criteria are met or explicitly deferred with evidence.
- [ ] Both supported targets build with zero new warnings.
- [ ] Core and new performance/concurrency tests pass.
- [ ] The full smoke test passes in Revit 2024 and Revit 2026.
- [ ] Before/after results are recorded for at least the small and medium models.
- [ ] Remaining hotspots are measurement-backed rather than inferred.
