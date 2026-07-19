# Pulse — Proposals & Roadmap

> Last updated: July 19, 2026.
> PSU host element work, battery/PSU report export, BOQ CSV/XLSX export, and diagram PNG/print export are complete.

---

## ✅ Completed

| Area | Feature |
|------|---------|
| Core | `ModuleData.Payload` pattern — FA types decoupled from Core |
| Fire Alarm | Panel → Loop → Device topology, config assignment, V-drop |
| Fire Alarm | NAC SubCircuit CRUD, V-drop, wire assignment, EOL resistor |
| Fire Alarm | PSU combobox on host element (SubCircuitService lookup fix) |
| Fire Alarm | PSU host element — combined NAC load (normal + alarm) in Inspector and Circuit Metrics |
| Fire Alarm | PSU host element — Battery / PSU section with EN 54-4 sizing |
| Fire Alarm | Standard-size even-count battery recommendation (VRLA/AGM 1.2–100 Ah) |
| Fire Alarm | EN 54-4 formula breakdown displayed in dashboard (4-step trace) |
| Fire Alarm | Per-unit battery voltage derived from PSU config VoltageV |
| Fire Alarm | PSU config on host device propagates to all hosted SubCircuits in one action |
| Fire Alarm | Battery / PSU sizing data (FormulaBreakdown + RecommendedCapacitySummary) shown in dashboard |
| Fire Alarm | Loop balance health check — Warning row + Highlight when spread ≥ 40 % and overloaded loop ≥ 70 %; included in AI System Check prompt |
| Fire Alarm | Device roles — explicit DeviceType → role assignment (Role column in Symbol Mapping), rules role-first with keyword fallback |
| Fire Alarm | Detection zones — Zone parameter mapping, zone grouping in collector, Zone device property, 3 zone rules (Missing / DeviceCount / LevelSpan) with configurable EN 54-14 limits |
| Fire Alarm | Loop rules — address capacity vs assigned config (Warning/Error), address-gap detection (Info), isolator coverage (role-first, EN 54-14 short-circuit limit) |
| Fire Alarm | NAC V-drop health rows — per-SubCircuit V-drop limit check (Warning/Error) at panel level, distributed-load parity with the gauge, Highlight support |
| UI | System Intelligence Dashboard — 6 sections |
| UI | BOQ window — grouping, custom formula columns, settings export/import, CSV/XLSX data export |
| UI | BOQ window — enhanced row groups: Control Panels, Loop Modules, Cables (by wire type with length), Batteries (FACP + field PSU) |
| UI | BOQ column list shows all visible columns; − button removes selected column; structural columns auto-visible on first load |
| UI | 3D Manhattan wire routing with auto-measured cable length |
| Fire Alarm | SubCircuit cable length read back from drawn routing lines — routed length preferred over Manhattan estimate |
| UI | Custom symbol designer + mapping |
| UI | AI System Check prompt export |
| Docs | README, ARCHITECTURE, MANUAL updated for PSU host features |

---

## 🔵 High Priority — Natural Next Steps

**1. BOQ CSV/Excel Export — shipped**

CSV and formatted `.xlsx` export are implemented. Both use the current visible columns and grouped/sorted view.

**2. Diagram PDF/Image Export — shipped**
Paper-sized PNG export supports 150/300 DPI. The system print dialog provides printer and Microsoft Print to PDF output.

---

## 🟡 Medium Priority — Fire Alarm Enhancements

**5. Zone / Cause-Effect Modelling** *(zone modelling shipped — cause-effect open)*
~~Zone-to-device assignment, zone counts, and EN 54-14 zone compliance checks are implemented~~ (Zone parameter mapping → `FireAlarmCollector.BuildZones` → `ZoneMissing` / `ZoneDeviceCount` / `ZoneLevelSpan` rules with `FireAlarmComplianceLimits`). **Remaining:** cause-effect modelling (input zone → output zones) for fire-fighting mode mapping.

~~**6. Loop Balance Health Checks** — completed~~

~~**7. SubCircuit Cable Length from Routed Lines** — completed~~

~~SubCircuit routing lines are drawn and togglable; on Refresh, routed wire lengths are read back from `"Pulse Wire – "` model lines (via `RevitCollectorService.GetRoutedWireLengths`) and preferred over the Manhattan estimate in `FireAlarmTopologyBuilder`. Full parity with loop routing.~~

**8. Multi-PSU Scenarios (daisy-chained PSUs)**
Currently one PSU config per host element. Modelling scenarios where a second PSU charges the same battery bank, or where SubCircuits span two output modules, is a future topology enhancement.

~~**9. NAC Fault Monitor Health Rule Improvement** — completed~~

~~Device roles shipped: `DeviceRole` enum + Role column in the Symbol Mapping window, persisted per document in `ModuleBlobs["FireAlarm.DeviceRoles"]`. `SubCircuitMissingFaultMonitor` checks the PSU Fault Monitor role first (keyword fallback only when no roles are assigned); sounder detection in the Missing Panel/Loop/Address and OrphanSounder rules also prefers explicit Sounder/Beacon roles.~~

---

## 🟠 Medium Priority — Platform / Architecture

**10. Storage Hardening (V2 Schema) — implemented with deployment gate**
Stable V2 GUIDs, marker validation, version-step migrations, and transactional V1/experimental-V2 migration are implemented. Vendor-only writes remain gated until the ricaun/deployment manifest uses a stable vendor ID of at least four characters.

**11. Interactive Diagram Canvas (Drag/Drop)**
The `CanvasGraphModel` and `DiagramScene` are designed for a future layout engine that separates positioning from rendering. Enabling drag-to-reorder devices or loops in the diagram is architecturally ready but not yet implemented.

**12. Diagram Overlay Annotations — shipped**
The diagram renders clickable, severity-coloured validation counts on loop/panel anchors and utilisation chips on panels at warning thresholds. A persisted canvas toggle also controls exported output.

**13. Device Config Cloud Sync / Share**
Currently `device-config.json` is machine-wide only. Adding an import-from-URL or import-from-shared-network-path option would help teams keep hardware libraries in sync.

---

## 🟢 Lower Priority — Future Modules

**14. Battery Report Export — shipped**
FACP and PSU reports can be copied or saved as UTF-8 text, including the exact dashboard inputs, formula, recommendation, output status, and assigned circuits.

**15. Emergency Lighting Module**
Closest to Fire Alarm in architecture — similar circuit topology, battery standby calculations (BS 5266 / EN 50172), lux-level check per zone. The `IModuleDefinition` pattern is fully ready; no Core changes needed.

**16. Security / Access Control Module**
Door controllers, readers, lock types, zones. Different topology (reader → controller rather than device → loop) but the graph model is flexible enough.

**17. BMS / HVAC Monitoring Module**
Sensor point mapping, setpoint validation, equipment hierarchy. Likely needs a new `ZoneAnchor` renderer in the diagram canvas.

---

## 🔲 Deferred / Under Review

| Item | Reason |
|------|--------|
| Revit parameter write-back for PSU assignments | Stored in ES only. Write-back to a Revit parameter on the PSU element needs a new parameter key and mapping. |
| Automatic EOL resistor value suggestion | Would need a device-type → EOL resistor lookup table in the device configurator. |
| ~~Address gap detection rule~~ | Shipped as `AddressGapRule` (Info severity, numeric loops only) with plan item 1.3. |
| Real-time Revit model sync (no Refresh button) | Requires `IUpdater` / dynamic model events. High complexity, low stability gain. |
