# Pulse Performance Test Worksheet

Use this worksheet to capture repeatable before/after measurements for
`PERFORMANCE_IMPLEMENTATION_PLAN.md`. Do not commit customer project names,
paths, screenshots, or model data.

## Enable tracing

Performance tracing is disabled by default. Before launching Revit, set the
environment variable for future processes:

```powershell
setx PULSE_PERF_TRACE 1
```

Close every Revit process and launch Revit again. Load Pulse through ricaun App
Loader as usual. Pulse asynchronously appends measurements to:

```text
%APPDATA%\Pulse\pulse-performance.log
```

It also emits the same entries through `System.Diagnostics.Debug`. Entries begin
with:

```text
[Pulse.Performance] INFO: PERF revision=...
```

Disable tracing after the test run:

```powershell
setx PULSE_PERF_TRACE 0
```

The setting affects newly started processes only.

Delete or archive `pulse-performance.log` before a new baseline run so results
from different builds are not mixed. The asynchronous file sink performs no
file I/O inside the measured operation.

## Operation reference

| Operation | Meaning |
|---|---|
| `Refresh.ExternalEventWait` | Time from `ExternalEvent.Raise()` until Revit begins the handler |
| `Refresh.RevitExtraction` | Module collector work on the Revit API thread |
| `Revit.GetElements` | One category extraction call |
| `Revit.GetLevels` | Project-level collection |
| `Revit.RoutedWireScan` | Full scan for Pulse model-line routing lengths |
| `Refresh.DataHydration` | Worker-thread roles, configuration, capacity, and SubCircuit hydration |
| `Refresh.WorkerAnalysis` | Complete Revit-free hydration, topology, and rules stage |
| `Refresh.SharedAnalysis` | One worker-built metrics/health/cabling/overlay snapshot |
| `Analysis.AssignmentsRebuild` | Selective local rebuild after assignment changes |
| `Refresh.TopologyBuild` | Module topology graph construction |
| `Refresh.RuleEvaluation` | Rule-pack evaluation |
| `UI.ApplyRefreshSnapshot` | Topology, diagram, metrics, filter, and routing UI application |
| `UI.TopologyProjection` | Topology view-model reconstruction |
| `UI.MetricsRebuild` | Metrics panel projection and calculations |
| `Diagram.SceneBuild` | Logical diagram scene construction |
| `Diagram.Render` | Current WPF diagram canvas reconstruction |
| `Config.*.Load/Save` | JSON-backed configuration access |
| `Config.ModuleSettings.Save` | One executed latest-revision module-settings save |
| `Storage.ParameterWrite.Batch` | One coalesced parameter-write transaction (`requests`, `coalescedWrites`, `successfulWrites`) |
| `Storage.Assignments.Save` | One latest-revision assignment save (`revision`, callbacks, `transactions`) |
| `Storage.DiagramSettings.Save` / `Storage.BoqSettings.Save` | Latest-revision Extensible Storage saves |
| `Routing.Wire.Batch` | One independent routing transaction (`requests`, `coalescedLoops`, `executedLoops`) |
| `Refresh.Total` | ExternalEvent wait/extraction, worker analysis, and final UI callback |

All operations from a refresh share the same `revision`. Work outside a refresh
uses revision zero or the most recently active revision.

## Test environments

Fill one row per machine/Revit combination.

| Run ID | Date | Pulse commit | Revit | .NET target | CPU | RAM | Windows | Notes |
|---|---|---|---|---|---|---|---|---|
| | | | 2024 / 2026 | net48 / net8 | | | | |

## Project scenarios

Use anonymized labels. Device count is the primary size discriminator.

| Scenario | Target size | Actual devices | Panels/controllers | Loops/lines | Levels | Routed segments | Notes |
|---|---:|---:|---:|---:|---:|---:|---|
| Small | <200 | | | | | | |
| Medium | ~1,000 | | | | | | |
| Large | ~5,000, when available | | | | | | |

## Measurement procedure

For each available project scenario:

1. Restart Revit before the cold-start measurement.
2. Open the project and launch Pulse.
3. Capture the first automatic refresh as the cold run.
4. Trigger Refresh ten times without modifying the model.
5. Select panels and loops rapidly for 20 seconds.
6. Expand/collapse topology branches and scroll for 20 seconds.
7. Open the diagram, pan/zoom for 20 seconds, then drag a level for five seconds.
8. Assign panel, loop, wire, and PSU values in quick succession where applicable.
9. Draw routing for one loop, clear it, redraw it, and refresh again.
10. Export the diagram and BOQ; confirm output remains correct.
11. Record the median and slowest value for each relevant operation.

For Phase 3 acceptance, make ten assignment edits within 350 ms, wait for Revit
to become idle, and confirm the trace contains one `Storage.Assignments.Save`
entry for the burst. Repeated routing requests for the same loop should appear as
one `Routing.Wire.Batch` operation with `requests` greater than
`coalescedLoops`. Press Refresh repeatedly during a running refresh and confirm a
newer revision completes afterward without an exception or stale UI rollback.

Keep Revit foreground state, zoom level, Pulse window size, and project view as
consistent as practical between before/after runs.

## Refresh results

Times are milliseconds. Add rows for each project/run combination.

| Run ID | Scenario | Sample | Event wait | Revit extraction | Pre-build | Topology build | Rules | UI apply | Diagram render | Total |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| | | Cold | | | | | | | | |
| | | Median of 10 | | | | | | | | |
| | | Slowest of 10 | | | | | | | | |

## Interaction results

| Run ID | Scenario | Interaction | Median ms | Slowest ms | UI element/row count | Visible freeze or lag |
|---|---|---|---:|---:|---:|---|
| | | Panel/loop selection | | | | |
| | | Topology expand/collapse | | | | |
| | | Diagram pan/zoom | transform-only | transform-only | | |
| | | Level drag render | | | | |
| | | Assignment burst | | | | |

For level dragging, also record approximate frames per second if available.

## Collector and allocation proxies

| Run ID | Scenario | Elements | Unique types* | Requested parameters | Nodes | Edges | Diagram UI elements | Routing curve elements |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| | | | | | | | | |

Phase 2 traces also record `typeCacheHits`, `typeCacheMisses`,
`levelCacheHits`, `levelCacheMisses`, `enumeratedInstanceParameters`,
`enumeratedTypeParameters`, `materializedInstanceParameters`,
`materializedTypeParameters`, and `requestedValues` on
`Refresh.RevitExtraction` and category operations.

## Correctness checks

- [ ] Device, panel/controller, loop/line, warning, and error counts match the UI.
- [ ] Topology content and expansion restoration are correct.
- [ ] Metrics match the pre-change values.
- [ ] Diagram symbols, levels, wires, overlays, selection, and theme are correct.
- [ ] PNG and print/PDF output are correct.
- [ ] BOQ values and custom fields are populated.
- [ ] Assignment changes persist after closing and reopening Pulse.
- [ ] Routed lengths update after draw and clear.
- [ ] Revit remains interactive and no transaction/API exception appears.

## Baseline summary

Complete this section before Phase 1 optimization work.

| Metric | Small | Medium | Large | Priority observation |
|---|---:|---:|---:|---|
| Cold `Refresh.Total` median | | | | |
| Unchanged `Refresh.Total` median | | | | |
| `Refresh.RevitExtraction` median | | | | |
| `UI.ApplyRefreshSnapshot` median | | | | |
| `Diagram.Render` median | | | | |
| Panel/loop selection median | | | | |
| Level drag approximate FPS | | | | |

### Recorded baseline — July 19, 2026

Environment: Revit 2026 (`20251103_1515`, .NET 8 build), Pulse commit
`23e4ba3` plus the Phase 0 working tree. The anonymized test model contains 513
devices, 2 panels, 11 loops, 4 levels, 526 nodes, and 524 edges. Nine refreshes
were captured: one cold/automatic refresh and eight manual warm refreshes.

| Metric | Samples | Median | Slowest | Observation |
|---|---:|---:|---:|---|
| Cold `Refresh.Total` | 1 | 1,808.70 ms | 1,808.70 ms | Startup/JIT sample |
| Warm `Refresh.Total` | 8 | 1,399.20 ms | 2,038.66 ms | Slowest includes a 669.29 ms ExternalEvent wait |
| Warm `Refresh.RevitExtraction` | 8 | 1,303.74 ms | 1,440.22 ms | Approximately 93% of the warm median |
| Warm `Refresh.ExternalEventWait` | 8 | 5.06 ms | 669.29 ms | Normally small; Revit-busy outlier captured |
| Warm topology build | 8 | 13.14 ms | 27.94 ms | Core build is not a primary bottleneck |
| Warm rule evaluation | 8 | 0.93 ms | 7.98 ms | 1,088 findings; not a primary bottleneck |
| Warm UI snapshot application | 8 | 26.18 ms | 74.77 ms | Includes topology, diagram, metrics, and filters |
| Warm topology projection | 8 | 11.38 ms | 61.38 ms | 526 view models, 2 initially visible rows |
| Metrics rebuild | 17 | 1.10 ms | 10.17 ms | Selection path is currently within target |
| Logical diagram scene build | 24 | 3.62 ms | 9.04 ms | Not a primary bottleneck at this size |
| Full diagram render | 43 | 26.70 ms | 59.15 ms | 505 WPF elements and 32 hit-test elements |

Collector breakdown:

| Category | Elements | Unique types | Requested fields | Median | Slowest |
|---|---:|---:|---:|---:|---:|
| Fire Alarm Devices | 513 | 13 | 16 | 695.56 ms | 839.42 ms |
| Electrical Equipment | 51 | 14 | 1 | 605.76 ms | 651.18 ms |
| Pulse routed-wire scan | — | — | — | 16.29 ms | 18.04 ms |

Hot-path repetition observed across the run:

- 643 `DeviceConfigService.Load()` calls, 0.21 ms median and 20.44 ms slowest.
- 115 custom-symbol library loads of a 123,333-byte JSON file.
- 113 diagram-canvas settings loads.
- 111 diagram render requests: 43 full renders and 68 empty/intermediate renders.
- Full renders created 505 WPF elements each; median render-time ceiling is
  approximately 37 FPS before input/dispatcher overhead.

Priority conclusion: Phase 1 configuration snapshots have strong direct
evidence. Phase 2 collector work remains the largest end-to-end opportunity;
the 51 Electrical Equipment elements taking nearly as long as 513 Fire Alarm
devices strongly supports eliminating repeated type/all-parameter enumeration.

## Comparison summary

Use one table per completed optimization phase.

### Phase 1 configuration snapshots — July 19, 2026

The same Revit 2026 model and interaction sequence produced one automatic and
eight warm refreshes. The three configuration loads occurred only at startup
(`revision=0`); no device, symbol, or canvas configuration file was read during
the nine refreshes or the subsequent selection and diagram interactions.

| Metric | Baseline | After | Change | Acceptance target | Pass |
|---|---:|---:|---:|---:|:---:|
| Device-config reads | 643 | 1 | -99.8% | No hot-path reads | Yes |
| Custom-symbol reads | 115 | 1 | -99.1% | No hot-path reads | Yes |
| Diagram-canvas reads | 113 | 1 | -99.1% | No hot-path reads | Yes |
| Cold `Refresh.Total` | 1,808.70 ms | 1,768.67 ms | -2.2% | No regression >5% | Yes |
| Warm `Refresh.Total` median | 1,399.20 ms | 1,375.64 ms | -1.7% | No regression >5% | Yes |
| Warm `Refresh.RevitExtraction` median | 1,303.74 ms | 1,314.66 ms | +0.8% | No regression >5% | Yes |
| Warm UI snapshot application median | 26.18 ms | 22.47 ms | -14.2% | Improve hot UI work | Yes |
| Metrics rebuild median | 1.10 ms | 1.06 ms | -3.6% | Below 50 ms | Yes |
| Logical diagram scene build median | 3.62 ms | 2.39 ms | -34.0% | No regression | Yes |
| Full diagram render median | 26.70 ms | 20.18 ms | -24.4% | No regression | Yes |

The refresh total remains dominated by Revit extraction, which is effectively
unchanged within run-to-run variance. This is expected: Phase 1 removes JSON
I/O from UI and refresh consumers, while Phase 2 targets collector cost. The
live save/invalidation check also passed. Saving Device Config produced one
post-save provider reload, advanced the active refresh from revision 10 to 11,
and reapplied the open views with all 513 devices and 524 edges without
restarting Pulse.

Record the commit before and after, and explain any result whose variance is
greater than approximately 10% between repeated runs.

### Phase 2 scoped Revit extraction — July 19, 2026

The corrected Release run used the same Revit 2026 model. Revisions 1–9 are the
matched main-window sequence (one cold and eight warm refreshes). Revisions
10–12 are BOQ-window refreshes and are reported separately. The first Phase 2
attempt was rejected after tracing showed that 128 persisted hidden BOQ fields
were being requested; the plan was narrowed to visible fields and active
rule/custom-column dependencies before this accepted run.

| Metric | Phase 1 | Phase 2 | Change | Acceptance target | Pass |
|---|---:|---:|---:|---:|:---:|
| Cold `Refresh.Total` | 1,768.67 ms | 505.24 ms | -71.4% | No regression >5% | Yes |
| Warm `Refresh.Total` median | 1,375.64 ms | 204.28 ms | -85.2% | No regression >5% | Yes |
| Warm `Refresh.RevitExtraction` median | 1,314.66 ms | 153.96 ms | -88.3% | At least -25% | Yes |
| Fire Alarm Devices category median | 695.56 ms | 95.96 ms | -86.2% | Improve | Yes |
| Electrical Equipment category median | 605.76 ms | 40.32 ms | -93.3% | Improve | Yes |
| Warm UI snapshot application median | 22.47 ms | 27.64 ms | +23.0% | Below 50 ms | Yes |
| Normal requested fields | 16 | 16 | 0 | Distinct/scoped | Yes |
| BOQ requested fields | — | 17 | +1 visible field | Selected field populated | Yes |

Per matched refresh, 20,988 instance and 1,422 type parameters were enumerated,
but only 2,550 instance and 30 type values were materialized. Type-cache misses
were 27 (exactly the 13 Fire Alarm plus 14 Electrical Equipment unique types),
with 537 hits and zero plan extensions. Two host-level misses served 542 hits.

Correctness remained stable across all nine main revisions: 513 devices, 2
panels, 11 loops, 526 nodes, 524 edges, and 1,088 findings. The BOQ-scoped
refresh requested the one additional visible field and populated it without
restoring broad parameter capture.

### Phase 3 refresh/write coordination — July 19, 2026

The first live run exposed a redundant dispatcher hop: a manual refresh entered
the coordinator but its ExternalEvent remained pending until the Pulse window
closed. That trace was rejected and archived. `RefreshPipeline` was simplified
to raise directly from the coordinated UI request, and
`Refresh.ExternalEventRaise` now records every Revit request result.

The corrected Release run completed nine accepted revisions. The first manual
warm refresh took 243.16 ms; the seven-request stress sequence had a 198.11 ms
median and finished at 174.24 ms. Every applied snapshot retained 513 devices,
2 panels, 11 loops, 526 nodes, and 524 edges. No stale completion or stuck state
remained.

Six live routing requests executed six separate responsibility-specific
transactions. Every batch had one matching request, one executed loop, and zero
document rejections. Draw batches took 188–237 ms and clear batches 35–48 ms.
Sixteen human assignment toggles were spaced 1.7 seconds or more apart, outside
the 350 ms debounce window; each therefore persisted correctly in its own
10.13–13.83 ms transaction. The exact ten-edits-to-one-save timing contract is
covered by the deterministic 80-test suite, alongside failed-save retention,
callback ownership, document mismatch, re-entrant enqueue, request promotion,
and stale-result suppression.

### Phase 4 staged refresh pipeline — July 19, 2026

The Revit 2026 live run completed seven revisions with the same stable result:
513 devices, 2 panels, 11 loops, 526 nodes, 524 edges, and 1,088 findings. Every
revision recorded exactly one worker-analysis result and exactly one final UI
snapshot. No partial, missing, duplicate, or failed UI publication appeared.

| Metric | Seven-run median | Range | Observation |
|---|---:|---:|---|
| `Refresh.RevitExtraction` | 148.88 ms | 131.86–230.26 ms | Revit-thread collector work |
| `Refresh.LevelCollection` | 8.18 ms | 7.31–9.81 ms | Final required Revit read |
| `Refresh.WorkerAnalysis` | 3.63 ms | 3.26–24.85 ms | Revit-free hydration, topology, and rules |
| `UI.ApplyRefreshSnapshot` | 28.32 ms | 17.53–48.55 ms | One complete snapshot per revision |
| `Refresh.Total` | 248.88 ms | 167.99–1,614.68 ms | Includes ExternalEvent scheduling |
| Total excluding ExternalEvent wait | 190.65 ms | 165.16–316.07 ms | Processing-only comparison |

The trace ordering is explicit on every revision: extraction and level reads
finish first, then `Refresh.DataHydration`, `Refresh.TopologyBuild`, and
`Refresh.RuleEvaluation` execute inside `Refresh.WorkerAnalysis`, followed by
one dispatcher UI apply. Revision 4 spent 1,416.21 ms waiting for Revit to
accept the ExternalEvent while Revit was busy; its extraction (153.32 ms),
worker analysis (3.26 ms), and UI apply (24.85 ms) remained normal. This is an
expected scheduling delay rather than pipeline work or a stuck refresh.

The deterministic suite now contains 85 passing tests, including stage order,
cancellation, stage-specific failure reporting, DTO framework-boundary checks,
and stale completion suppression.

### Phase 5 shared system analysis snapshot — July 19, 2026

The Revit 2026 medium-model run used 513 devices, 2 panels, 11 loops, 526
topology nodes, and 524 edges. The cold revision built the shared capacity,
battery, health, distribution, cabling, voltage-drop, and overlay snapshot in
18.85 ms. A subsequent warm refresh rebuilt it in 4.15 ms; both revisions
published 10 capacity slices, 15 health slices, and 14 overlays.

The live interaction sequence included 20 panel/loop selections after the
initial empty-state projection. All 21 `UI.MetricsRebuild` samples used the
shared snapshot and completed below the 50 ms acceptance target.

| Metric | Result | Acceptance target | Pass |
|---|---:|---:|:---:|
| Metrics projection median | 0.99 ms | Below 50 ms | Yes |
| Metrics projection P95 | 2.77 ms | Below 50 ms | Yes |
| Metrics projection maximum | 10.11 ms | Below 50 ms | Yes |
| Cold `Refresh.SharedAnalysis` | 18.85 ms | No visible UI stall | Yes |
| Warm `Refresh.SharedAnalysis` | 4.15 ms | No visible UI stall | Yes |

Diagram overlays and BOQ loading were manually verified during the same run.
The automated suite contains 93 passing tests covering calculator parity,
consumer parity, revision keys, and selective assignment, wire, and routing
invalidation. Both .NET 8 and .NET Framework 4.8 Release builds, plus the
dual-target Debug build used by AppLoader, completed with zero warnings and
zero errors.

### Phase 6 layered diagram renderer — July 19, 2026

The accepted Revit 2026 medium-model run rendered 473 deterministic primitives,
31 centralized hit regions, and six retained `DrawingVisual` layers. The canvas
contained one host WPF element instead of one element per primitive.

| Metric | Result | Acceptance target | Pass |
|---|---:|---:|:---:|
| Cold `Diagram.Layout` | 25.72 ms | No visible stall | Yes |
| Cold `Diagram.Render` | 39.10 ms | Below 150 ms | Yes |
| Warm `Diagram.Layout` median | 0.57 ms | Improve repeated work | Yes |
| Warm `Diagram.Render` median | 5.14 ms | Below 150 ms | Yes |
| Selection-layer median | 0.22 ms | No full layout | Yes |
| Selection-layer P95 | 1.18 ms | No visible lag | Yes |
| Selection-layer maximum | 1.50 ms | No visible lag | Yes |
| Drag-frame median work | 0.06 ms | Lightweight feedback only | Yes |
| Active drag P95 interval | 18.37 ms / 54.4 FPS | At least 30 FPS | Yes |

The accepted trace contains 26 selection updates. The final repeated click
sequence triggered no `Diagram.Layout` or base-layer render; it redrew only the
single selection visual. Pan and zoom remained transform-only. The drag test
recorded 165 feedback frames with a 7.59 ms median active interval and an
18.37 ms P95 interval.

The first live pass was rejected even though selection rendering was fast:
users had to click sparse wire geometry more than once, and repeated hover
property writes felt uneven. WPF was only routing input when the pointer landed
on a drawn pixel rather than anywhere inside the pure hit region. The corrected
host supplies a transparent input surface, deduplicates hover state, and gates
drag updates on `CompositionTarget.Rendering`. The focused retest confirmed
first-click behavior and removed the perceived stutter.

Visual parity was checked in both themes, including panels, loop wires, custom
symbols, address labels, warning overlays, popups, pan/zoom, and level drag.
Automated coverage verifies stable coordinates and IDs, visibility, flip/rank,
paper bounds, overlay anchors, selection-only invalidation, exact A4 PNG pixel
dimensions, and non-empty raster output. The full suite contains 98 passing
tests, and both supported target builds complete with zero warnings and errors.

### Phase 7 incremental topology projection — partial implementation

The implementation retains topology row view-models by stable node ID and
computes a flattened visible range for automated verification. Performance
trace rows for `UI.TopologyProjection` now include `retained`, `added`,
`removed`, and `visibleRows` counters. Selection gestures are coalesced before
the inspector, metrics panel, and Revit selection update.

The initial recycling `ListBox` presentation was rejected during live testing
because it broke the established topology layout. The original topology XAML
was restored exactly. The following acceptance protocol is deferred until a
replacement can demonstrate strict visual parity:

1. Open Pulse and refresh the medium test project twice. Confirm the second
   `UI.TopologyProjection` reports retained rows and no duplicate CanvasGraph
   construction on the UI thread.
2. Expand panels, loops, devices, and a SubCircuit; select multiple rows with
   Ctrl and Shift; refresh; confirm expansion, multi-selection, and the scroll
   position remain stable.
3. Navigate rows with the keyboard, operate config/wire/PSU ComboBoxes, toggle
   3-D routing, and exercise applicable add/remove/pick/lighting actions.
4. Scroll a large or synthetic 5,000-row topology while observing that input
   remains responsive and realized containers remain near viewport size.
5. Open BOQ and verify its DataGrid still scrolls, sorts, and multi-selects as
   before.

Automated status before live acceptance: 103 tests pass, including a functional
5,002-row flattened projection. Record live timing and UX results here after
the AppLoader run.

The live AppLoader pass rejected the flattened presentation because hierarchy,
spacing, and control alignment no longer matched the established topology UI.
After restoring the pre-Phase-7 XAML, the focused Revit 2026 retest confirmed
the UI was back to normal. The retained projection and metrics-notification
work remain enabled; topology virtualization is deferred.
