# Pulse — Fire Alarm Improvement Plan (Implementation)

> Created: July 19, 2026.
> Companion to [PulseProposals.md](PulseProposals.md) (the idea backlog). This document
> turns the prioritised proposals into concrete, ordered work items with file-level
> designs and acceptance criteria. Tick the checkboxes as items ship and mirror
> status back into PulseProposals.md.
>
> Runtime performance and responsiveness work is tracked separately in
> [PERFORMANCE_IMPLEMENTATION_PLAN.md](PERFORMANCE_IMPLEMENTATION_PLAN.md).

**Sequencing logic:** Phase 1 deepens the validation engine (Pulse's core value),
Phase 2 makes outputs shareable deliverables, Phase 3 locks in correctness with
tests, Phase 4 polishes UX. Item 1.1 (device roles) must land before 1.3's isolator
rule; everything else can be reordered freely.

| Phase | Item | Depends on | Size |
|-------|------|-----------|------|
| 1 | 1.1 Device role field | — | M |
| 1 | 1.2 Zone modelling + EN 54-14 rules | — | L |
| 1 | 1.3 Loop capacity / address gap / isolator rules | 1.1 (isolator only) | M |
| 1 | 1.4 V-drop as health rows | — | S |
| 2 | 2.1 Diagram PNG / print export | — | M |
| 2 | 2.2 Battery report export | — | S |
| 2 | 2.3 BOQ Excel (.xlsx) export | — | S |
| 3 | 3.1 Unit test project (Core) | — | M |
| 3 | 3.2 Storage hardening V2 | 3.1 | M |
| 4 | 4.1 Diagram warning overlays | 1.x helpful | M |
| 4 | 4.2 PSU assignment write-back | — | S |

Size legend: S ≈ ≤1 day, M ≈ 2–4 days, L ≈ 1–2 weeks.

---

## Phase 1 — Validation depth

### 1.1 Device role field (replaces keyword matching)

**Problem.** `SubCircuitMissingFaultMonitorRule` infers device purpose from
keywords (`"psu"`, `"fault"`, `"monitor"`, …) in the `DeviceType` string. This is
fragile and blocks any rule that needs to know what a device *is* (isolator
coverage, MCP checks, sounder counts).

**Design.**

- [x] New enum `Modules/FireAlarm/DeviceRole.cs`:
      `None, Detector, ManualCallPoint, Sounder, Beacon, InputModule,
      OutputModule, Isolator, PsuFaultMonitor, Interface, Other`.
      Module-scoped — Core stays role-agnostic.
- [x] New service `Modules/FireAlarm/FireAlarmDeviceRoleService.cs`, modelled on
      `FireAlarmSubCircuitService`: owns a `Dictionary<string deviceType, DeviceRole>`
      serialised into `TopologyAssignmentsStore.ModuleBlobs["FireAlarm.DeviceRoles"]`
      (per-document, zero Core changes — this is exactly what `ModuleBlobs` exists for).
- [x] UI: add a **Role** column (enum ComboBox) to the existing Symbol Mapping
      window (`SymbolMappingViewModel` already lists every discovered device type —
      natural home; one new column, no new window).
- [x] `FireAlarmTopologyBuilder`: stamp resolved role as node property `_Role`
      (plus visible `Role` for the Inspector) so rules, Inspector, and metrics
      can read it without re-resolving.
- [x] Update `SubCircuitMissingFaultMonitorRule`: check for any device with
      `PsuFaultMonitor` role first; **fall back to keyword matching only when no
      roles have been assigned at all** (so existing projects keep working), and
      lower the fallback's confidence wording.
- [x] *(Bonus)* `SubCircuitRuleHelpers.IsSounderType` role-aware overload —
      explicit Sounder/Beacon roles win, any other assigned role opts out of
      sounder treatment; adopted by MissingPanel/Loop/Address + OrphanSounder rules.

**Acceptance criteria.**

- Assigning a role persists per-document through close/reopen (ES round-trip).
- Rule fires correctly with roles assigned; legacy keyword path still works in
  a project with zero role assignments.
- README + ARCHITECTURE module tables updated; SMOKE_TEST gains a role-assignment step.

> **Status: implemented** (July 19, 2026) — both build targets compile clean; docs
> and SMOKE_TEST §10 updated. **Pending:** manual verification in a live Revit
> session (role assignment → Save → close/reopen document → role persists, and the
> `SubCircuitMissingFaultMonitor` role-first behaviour) — see the five new
> checklist items in SMOKE_TEST §10.

### 1.2 Zone modelling + EN 54-14 compliance rules

**Problem.** `Core/SystemModel/Zone.cs` exists but nothing populates it —
`FireAlarmPayload.Zones` is always empty. Zone checks are the biggest missing
code-compliance feature (EVS-EN 54-14 relevance for detection zones).

**Design — data path.**

- [x] Add `Zone` logical key to `FireAlarmParameterKeys` and a default mapping
      (Revit parameter `FA_Zone`) in `FireAlarmModuleDefinition.GetDefaultSettings()`.
- [x] `FireAlarmCollector`: read the zone value per device (`_Zone` device
      property); group into `Zone` instances in `FireAlarmPayload.Zones`
      (`Zone.DeviceIds` ← device entity ids) via a `BuildZones` post-pass.
- [x] `FireAlarmTopologyBuilder`: stamp visible `Zone` node property on device
      nodes. Tree stays Panel → Loop → Device — the dormant zone-node emission
      was **removed** (the tree projection treats every edge as parent → child,
      so zone "includes" edges would have duplicated devices under Zone roots).
- [x] New `FireAlarmComplianceLimits` block on `FireAlarmDeviceConfig`
      (machine-wide hardware library — same place as `PsuUnits`):
      `MaxDevicesPerZone` (default 32), `MaxZoneSpanLevels` (default 1),
      per-rule enable flags; hydrated into `FireAlarmPayload.ComplianceLimits`
      in the pre-build hook. Editable later in the Device Config window; shipped
      with defaults first (JSON-editable at `%APPDATA%\Pulse\device-config.json`).

**Design — rules** (each a new class in `Modules/FireAlarm/Rules/`, registered in
`FireAlarmRulePack`; pipeline order Collect → Build → Evaluate means node
properties from the builder are available to rules):

- [x] `ZoneMissingRule` — devices with no zone value, only when the project uses
      zones; sounder-types and SubCircuit members exempt. Severity: Warning.
- [x] `ZoneDeviceCountRule` — zone exceeds `MaxDevicesPerZone`. Severity: Warning.
- [x] `ZoneLevelSpanRule` — zone contains devices on more than
      `MaxZoneSpanLevels` levels (stairwell zones are the legitimate exception —
      wording says "verify intentional"). Severity: Warning.

**Acceptance criteria.**

- A model with zoned devices shows zones in Inspector and zone rule rows in
  Health Status; the AI System Check prompt includes zone findings.
- A model with no zone parameter behaves exactly as today (rules return empty
  when the mapping resolves to nothing — no noise).
- Docs updated (README features, MANUAL zone setup section).

> **Status: implemented** (July 19, 2026) — both build targets compile clean;
> MANUAL §3 (Zone mapping) + §18 (zone rules table), README, ARCHITECTURE,
> SMOKE_TEST §10b updated. **Pending:** manual verification in a live Revit
> session — see SMOKE_TEST §10b checklist. **Deferred within 1.2:** Device Config
> window editor for `complianceLimits` (JSON-editable for now) and the optional
> zone distribution breakdown in the dashboard.

### 1.3 Loop capacity, address gap, isolator coverage rules

All three are small `IRule` classes using data the builder already stamps.

- [x] `LoopAddressCapacityRule` — device count on a loop approaches/exceeds
      `AddressesPerLoop` of the assigned `LoopModuleConfig` (preferred) or panel
      `ControlPanelConfig` (fallback — same resolution as the Inspector gauges).
      Capacities are hydrated per-loop into `FireAlarmPayload.LoopAddressCapacities`
      by the pre-build hook and stamped as `_AddressCapacity` on loop nodes.
      Severity: Error at >100 %, Warning at ≥ `MetricsThresholds.WarningFraction`
      (0.70). Loops without an assigned config are not checked.
- [x] `AddressGapRule` — parse numeric addresses per loop, report missing
      integers in the used range ("Loop L1: addresses 5, 12 missing — possible
      decommissioned devices"). Severity: Info. Skips loops with any non-numeric
      address, fewer than two addressed devices, or an implausible range (>1000).
- [x] `LoopIsolatorCoverageRule` *(needed 1.1 — satisfied)* — no isolator device
      on a loop with more than `MaxDevicesBetweenIsolators` (default 32, in
      `FireAlarmComplianceLimits`) devices. Isolator detection is role-first
      (`DeviceRole.Isolator`) with an "isol" keyword fallback for unmapped types.
      Severity: Warning. (True segment-level analysis between isolators needs
      wiring order — out of scope; count-based check is the honest first step.)

**Acceptance criteria.** Each rule has positive + negative coverage in the 3.1
test suite; rows appear in Health Status and highlight offending elements via
the existing `HealthIssueItem.ElementIds` path.

> **Status: implemented** (July 19, 2026) — both build targets compile clean;
> MANUAL §18 loop-rules table, README, ARCHITECTURE, SMOKE_TEST §10c updated;
> the deferred "address gap detection" backlog item is closed. **Pending:**
> manual verification in a live Revit session (SMOKE_TEST §10c) and unit
> coverage is included in the 3.1 test project. All three rules are gated by
> `complianceLimits` flags in `%APPDATA%\Pulse\device-config.json`.

### 1.4 V-drop surfaced as health rows

**Problem.** V-drop is computed and shown per-SubCircuit gauge, but an over-limit
circuit is invisible unless that node is selected — unlike capacity overreach,
which `ComputeCapacityHealthIssues` injects into Health Status.

**Design.**

- [x] Extended the existing `SystemMetricsCalculator.ComputeSubCircuitVDropIssues`
      (rather than adding a parallel `ComputeVdropHealthIssues` — it already had
      the right shape) with a `SubCircuitVDropLimit` check against the
      per-SubCircuit editable `VDropLimitPct`: Error over the limit, Warning from
      `MetricsThresholds.WarningFraction` (70 %) of it. Also ported the
      **distributed-load model** from the gauge (per-device segment walk over
      `DeviceCumulativeDistFeet`/`DeviceAlarmMa`, worst-case fallback) so the
      health row and the V-Drop gauge can never disagree, and populated
      `AffectedElementIds` so rows highlight the circuit's devices.
- [x] `MetricsPanelViewModel.BuildHealth()` appends the result in the
      panel-level path (alongside battery issues) — an over-limit NAC now
      surfaces without selecting the SubCircuit. The SubCircuit-selected path
      already used the same method and picks the new checks up automatically.
- Loop-side V-drop was **scoped out**: loops carry no nominal voltage or V-drop
  limit anywhere in the model, so no limit is derivable — SLC circuits are data
  loops, not load circuits. Revisit only if a loop voltage model is added.

**Acceptance criteria.** A SubCircuit exceeding its V-drop limit produces a
Warning/Error row at panel level without selecting the SubCircuit; unit-tested
in 3.1.

> **Status: implemented** (July 19, 2026) — both build targets compile clean;
> MANUAL §18 derived-issues table, ARCHITECTURE, SMOKE_TEST §10d, PulseProposals
> updated. **Pending:** manual verification in a live Revit session
> (SMOKE_TEST §10d). Unit coverage is included in the 3.1 test project.

---

## Phase 2 — Deliverables

### 2.1 Diagram export (PNG + print/PDF)

**Design.**

- [x] New `UI/Services/DiagramExportService.cs`:
      - **PNG:** render the diagram canvas to `RenderTargetBitmap` at a chosen
        DPI (150/300), sized from the active `PaperSizeConfig` (mm → px), encode
        with `PngBitmapEncoder` to a `SaveFileDialog` path.
      - **Print/PDF:** `PrintDialog.PrintVisual` of a re-rendered off-screen
        canvas laid out to the paper size + margins. Users pick "Microsoft
        Print to PDF" for PDF output — no new dependency. (A true vector PDF
        writer is a later upgrade if needed.)
- [x] Export button + DPI/paper picker in the Diagram panel header (next to the
      existing canvas settings toggles).
- [x] Render for export with overlays and level lines exactly as on screen —
      whatever visibility toggles say, the export honours.

**Acceptance criteria.** A3 landscape at 300 DPI produces a correctly scaled PNG;
print path produces a PDF via the system printer; both respect
level-visibility settings. SMOKE_TEST gains an export step.

> **Status: implemented** (July 19, 2026) — the active paper bounds render to
> PNG at 150/300 DPI, and the system print dialog supports printer or Microsoft
> Print to PDF output. Automated pixel-size coverage is green. **Pending:** live
> Revit verification in SMOKE_TEST §4.

### 2.2 Battery / PSU report export

**Design.**

- [x] `Modules/FireAlarm/BatteryReportBuilder.cs` — builds a plain-text (or
      simple HTML) report per PSU/FACP from data already computed:
      inputs (Is, Ia, ts, ta, f), `FormulaBreakdown` (4-step trace),
      `RecommendedCapacitySummary`, assigned SubCircuits with loads.
      FA-specific, so it lives beside `SystemCheckPromptBuilder` (same precedent).
- [x] "Copy report" / "Save report…" buttons in the dashboard Battery/PSU
      section, reusing the `AiPromptInfoWindow` confirmation pattern.

**Acceptance criteria.** Report content matches dashboard values exactly (same
calculator call, not re-derived); saved file is UTF-8.

> **Status: implemented** (July 19, 2026) — FACP and field-PSU reports consume
> the dashboard's `BatteryMetrics` snapshot, include formulas, recommendations,
> loads, and circuit assignments, and can be copied or saved as UTF-8 text.
> **Pending:** live Revit verification in SMOKE_TEST §10e.

### 2.3 BOQ Excel (.xlsx) export

**Design.**

- [x] Add `ClosedXML` PackageReference (netstandard2.0 — works for both `net48`
      and `net8.0-windows`; Costura merges it for net48. Verify merged size is
      acceptable; if not, gate the feature to keep CSV as fallback).
- [x] `ExportXlsxCommand` on `BoqWindowViewModel` beside `ExportCsvCommand`,
      reusing the exact visible-columns/grouping/sorting pipeline the CSV export
      walks. Add: bold group header rows, auto-filter, frozen header, column
      auto-width, number formats for quantity/length columns.

**Acceptance criteria.** Xlsx opens clean in Excel with grouping intact; CSV
export unchanged.

> **Status: implemented** (July 19, 2026) — XLSX export uses the current visible
> columns and sorted/grouped view, with styled group rows, filters, a frozen
> header, bounded auto-width, and numeric formats. The existing CSV path now
> walks the same sorted view. Both targets build clean and workbook round-trip
> coverage is green. **Pending:** open the result in desktop Excel per
> SMOKE_TEST §17.

---

## Phase 3 — Reliability

### 3.1 Unit test project for Core

**Why now-ish.** Before this item, the repository had no automated tests; battery
sizing and rules encode normative formulas where silent regressions are worst.
Core is kept free of Revit API types so its business logic can run in a normal
test host without Revit installed.

**Design.**

- [x] Removed the remaining Core → Revit API leak from
      `TopologyAssignmentsService`; synchronous ES flushing now stays in
      `MainViewModel` / `StorageFacade` on the Revit API thread.
- [x] New project `Tests/Pulse.Core.Tests/Pulse.Core.Tests.csproj`:
      `net8.0-windows`, xUnit + `Microsoft.NET.Test.Sdk`, `ProjectReference` to
      `Pulse.csproj` (Revit API comes from Nice3point NuGet packages, so the
      reference builds without Revit installed; tests only touch Core/Modules
      types so no Revit assembly ever loads at runtime). Add to `Pulse.sln`.
- [x] Initial suites, in value order:
      1. **Battery math** — `SystemMetricsCalculator.ComputePsuBatteryMetrics`
         golden cases: known Is/Ia/ts/ta/f → `RequiredCapacityAh`, even-count
         recommendation, formula-breakdown strings.
      2. **Capacity metrics** — `ComputeForPanel` / `ComputeForLoop` incl.
         `MaxAddresses` override and threshold status transitions at 0.70/0.85.
      3. **Rule pack** — every rule in `Modules/FireAlarm/Rules/` against
         synthetic `ModuleData` + `FireAlarmPayload` fixtures (a small
         `TestDataBuilder` helper makes these cheap to add — build it first).
      4. **`CableLengthCalculator`** — Manhattan routing arithmetic.
      5. **Storage migration shims** — `TopologyAssignmentsStore` legacy
         `SubCircuits` / `SubCircuitsJson` JSON round-trips into `ModuleBlobs`.
- [x] Phase 1 additions — role persistence/precedence, all zone/loop rules, and
      panel-visible SubCircuit V-drop Warning/Error behavior including affected IDs.
- [x] GitHub Actions workflow (`windows-latest`, `dotnet test`) so the
      suite gates PRs.

**Acceptance criteria.** `dotnet test` green locally without Revit installed;
every Phase 1 rule has positive + negative regression coverage.

> **Status: implemented** (July 19, 2026) — 51 tests pass in Release; all 15
> Fire Alarm rules have positive/negative coverage; battery, capacity, V-drop,
> Manhattan routing, device-role persistence, and legacy storage migration are
> covered. Both production targets build with zero warnings. The tests run with
> no Revit API assemblies in their output. The first run caught and fixed a
> negative `RoutedDeviceCount` edge case when every loop device lacked coordinates.

### 3.2 Storage hardening V2

- [x] Stable V2 GUID per settings category; V1 and the briefly shipped
      experimental V2 GUIDs remain read-only fallback sources.
- [x] `PulseMarker = "Pulse"` on every V2 entity, validated before reading.
- [x] Idempotent `MigrateV1ToV2()` transaction on plugin startup; stable V2
      wins, and legacy entities remain intact as a rollback path.
- [x] Revit-free sequential JSON migration chain with all four V1→V2 payload
      categories covered by tests; future versions fail closed until a step exists.
- [ ] Vendor-only write access. The current ricaun App Loader manifest uses
      vendor ID `RK`, while Revit requires at least four characters for a
      vendor-restricted schema. V2 therefore remains public-write until the
      production/test deployment identity is moved to one stable valid ID.

> **Status: implemented with deployment gate** (July 19, 2026) — marker,
> versioning, stable GUIDs, V1/experimental-V2 fallback, and transactional
> migration are complete. Both build targets and 51 tests are green. Vendor
> access is deliberately deferred so storage remains writable in the current
> ricaun App Loader workflow. **Pending:** live migration verification in
> SMOKE_TEST §13.

---

## Phase 4 — UX polish

### 4.1 Diagram warning overlays

**Design.** Activate the existing `DiagramOverlay` / `CanvasOverlay` model.

- [x] `DiagramSceneBuilder.Build()`: populate `DiagramScene.Overlays` from
      `ModuleData.RuleResults` (warning badge per panel/loop with issue count)
      and from `CapacityMetrics` (utilisation chip on panels ≥ Warning threshold).
- [x] `DrawLevels()`: render badges — small circle + count at the panel/loop
      anchor, colour from the existing severity brushes; click selects the
      element (reuse `SelectionHighlightFacade` path).
- [x] Canvas-settings toggle "Show warnings" (persisted with the other canvas
      settings); export from 2.1 honours it.

Pairs with 2.1: the exported drawing then carries validation state.

> **Status: implemented** (July 19, 2026) — rule findings aggregate once per
> parent loop/panel, system and zone findings are projected to affected panels,
> and configured panels at warning/critical utilisation receive a capacity chip.
> Badges select their Revit target, the local toggle persists, and PNG/print uses
> the same rendered visual. **Pending:** live verification in SMOKE_TEST §4.

### 4.2 PSU assignment write-back to Revit parameter

**Design.** Mirrors the shipped Lighting DALI write-back.

- [x] New logical key `FireAlarmParameterKeys.PsuConfig` + default mapping.
- [x] On PSU assignment change (host-element propagation path already exists),
      raise the existing `WriteParameterHandler` external event to write the PSU
      config name to the host element's mapped parameter.

**Acceptance criteria.** Assigning a PSU updates the Revit parameter inside one
Refresh cycle; clearing the assignment clears the parameter; schedule-able in
Revit like the panel/loop config parameters.

> **Status: implemented** (July 19, 2026) — `PsuConfig` defaults to
> `FA_PSU_Config`; assigning or clearing a PSU writes the same value to the host
> element through `WriteParameterHandler` and its transaction. **Pending:** live
> shared-parameter/schedule verification in SMOKE_TEST §10f.

---

## Explicitly out of scope (for this plan)

| Item | Reason |
|------|--------|
| Interactive drag/drop canvas (proposal 11) | High effort; overlays + export deliver more visible value first |
| Real-time model sync via `IUpdater` | High complexity, low stability gain (already deferred) |
| New modules (emergency lighting, security) | Hold until FA validation depth is done — FA is the template every module copies |
| True vector PDF writer | Print-to-PDF covers the need; revisit only on demand |
| Wiring-order-aware isolator segment analysis | Needs device sequence data the collector doesn't have; count-based rule first |

---

## Working conventions for this plan

- One work item per branch/PR; update README + ARCHITECTURE + MANUAL in the same
  change (repo convention), and add a SMOKE_TEST step when the item has UI.
- Every new rule or calculator method lands with unit tests once 3.1 exists —
  consider pulling 3.1 forward if Phase 1 starts to feel risky.
- Mark completed items here **and** in PulseProposals.md to keep the two in sync.
