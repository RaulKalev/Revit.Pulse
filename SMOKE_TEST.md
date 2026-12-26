# Pulse Smoke Test Checklist

Manual verification steps to run after each refactor commit.
Every item must pass before the commit is considered safe.

---

## 1. Plugin Load
- [ ] Revit starts without errors.
- [ ] "RK Tools" ribbon tab exists with "Fire Alarm" button.
- [ ] Clicking "Fire Alarm" opens the Pulse main window.
- [ ] Re-clicking "Fire Alarm" brings existing window to front (singleton pattern).
- [ ] Module discovery resolves `FireAlarmModuleDefinition` (status bar shows "Fire Alarm").

## 2. Refresh / Data Collection
- [ ] Press **Refresh** — status bar shows "Collecting data from Revit...".
- [ ] After collection completes, status bar shows device/panel/loop/warning/error counts.
- [ ] Topology tree is populated with Panel > Loop > Device hierarchy.
- [ ] Device counts in loop sub-info match actual devices.
- [ ] Panels and loops are sorted numerically (Panel 1, Panel 2, …; Loop 1, Loop 2, …).
- [ ] Devices are sorted by address within each loop.

## 3. Topology Interaction
- [ ] Clicking a device in the tree selects it in Revit and zooms to it.
- [ ] Previous/next device neighbours are included in selection context.
- [ ] Inspector panel shows device properties, warnings, and capacity gauges for loops.
- [ ] Expanding/collapsing nodes persists across refresh (UI state saved to ui-state.json).
- [ ] Panel/Loop config combo-boxes show available configs from device-config.json.
- [ ] Assigning a panel config writes the value to Revit parameters on the FACP element (or descendant devices).
- [ ] Assigning a loop module config writes the value to all descendant devices.
- [ ] Wire combo-box on loop nodes shows available wires from device-config.json.
- [ ] Assigning a wire writes the value to all descendant devices in Revit.

## 4. Diagram View
- [ ] Diagram renders level lines at correct elevations.
- [ ] Panel boxes draw with battery + PSU symbols.
- [ ] Loop wires follow serpentine pattern through device symbols.
- [ ] Flipping a loop (right-click > Flip) moves wire to opposite side.
- [ ] Adding/removing extra wire lines works via context menu (max 8 total).
- [ ] Wire assignments persist and show correct wire color from WireConfig.Color.
- [ ] Zoom (Ctrl+Scroll) and pan (middle-drag) work smoothly.
- [ ] Double-click middle-mouse fits canvas to paper.
- [ ] Canvas settings (wire spacing, device spacing, address labels, repetitions) apply.
- [ ] A device warning shows one numbered badge on its loop and one on its panel; counts and amber/red severity are correct.
- [ ] A configured panel at ≥70% utilisation shows a percentage chip; ≥85% is red.
- [ ] Clicking a badge selects its Revit target; hovering shows the finding text.
- [ ] **Show warnings and capacity** persists after reopening Pulse and controls both canvas and PNG/print output.
- [ ] Paper size selection from Device Configurator reflects in diagram.
- [ ] Level line visibility toggles (hide/delete/restore) work and persist in ES.
- [ ] Level elevation offset drag updates the level position and persists to assignments.
- [ ] A3 Landscape at 300 DPI exports a 4961 × 3508 PNG; 150 DPI exports 2481 × 1754.
- [ ] PNG export includes the currently visible level lines, labels, symbols, and canvas settings, independent of interactive zoom/pan.
- [ ] **Print** opens the system dialog; Microsoft Print to PDF creates a correctly scaled A3 landscape PDF.

## 5. Diagram ↔ Topology Wire Sync
- [ ] Assigning a wire in the **topology** combobox updates the diagram canvas immediately.
- [ ] Assigning a wire in the **diagram** (canvas context menu) updates the topology combobox silently.
- [ ] Both directions write the wire value to Revit parameters on loop devices.

## 6. Loop Rank Overrides
- [ ] Swapping loop ranks via the diagram reorders the loops visually.
- [ ] Rank overrides persist to ES and survive refresh.

## 7. Selection & Highlighting
- [ ] Selecting a device in topology highlights it in Revit with color override.
- [ ] **Reset view colours** clears all temporary highlights.
- [ ] **Warnings only** shows only entities with warnings (ancestors visible).
- [ ] Clearing **Warnings only** restores all nodes.
- [ ] The **View** list above the tree selects the whole system, a panel or a loop, and follows a selection made in the tree or the diagram.

## 8. Settings
- [ ] **Parameters** (sidebar) opens with current parameter mappings for Fire Alarm.
- [ ] Editing a parameter name and saving persists to device-config.json.
- [ ] **Reset to defaults** restores original parameter names.
- [ ] Missing parameter keys from newer versions are merged in from defaults.

## 9. Device Configurator
- [ ] Opens with the sections Panels, Loop modules, Wires, Paper sizes and Power units in its sidebar.
- [ ] A number typed with a decimal comma (`1,5`) is read as `1.5`.
- [ ] Add/Edit/Delete operations work for each tab.
- [ ] Saving persists to %APPDATA%\Pulse\device-config.json.
- [ ] Closing the configurator triggers diagram redraw if config changed.

## 10. Symbol Mapping
- [ ] Opens with device-type to symbol grid.
- [ ] Search filters device types (matches device type, symbol name, and role).
- [ ] Assigning a symbol persists to topology assignments in ES.
- [ ] Launching Symbol Designer from mapping window works.
- [ ] SymbolMappingOrchestrator.UpsertSymbol adds/replaces library entries.
- [ ] **Role** dropdown assigns a device role per type; "(None)" clears it.
- [ ] Assigned roles survive Save → close window → reopen (ES round-trip via `ModuleBlobs["FireAlarm.DeviceRoles"]`).
- [ ] After Refresh, devices with a role show a "Role" property in the Inspector.
- [ ] With a "PSU Fault Monitor" role assigned to an input-module type, the `SubCircuitMissingFaultMonitor` warning clears (or fires if no type has the role).
- [ ] In a project with zero role assignments, keyword-based rule behaviour is unchanged.

## 10b. Detection Zones
- [ ] With the **Zone** parameter mapped and filled, devices show a "Zone" property in the Inspector after Refresh.
- [ ] Topology tree stays Panel → Loop → Device — no zone nodes, no duplicated devices.
- [ ] A device without a zone value (in a project that uses zones) produces a `ZoneMissing` warning; sounders and SubCircuit members are exempt.
- [ ] A zone with more than 32 devices produces a `ZoneDeviceCount` warning (limit configurable via `complianceLimits.maxDevicesPerZone`).
- [ ] A zone spanning 2+ levels produces a `ZoneLevelSpan` warning (limit configurable via `complianceLimits.maxZoneSpanLevels`).
- [ ] A project with no Zone parameter mapped (or mapped but unused) produces zero zone findings.
- [ ] Zone findings appear in the AI System Check prompt.

## 10c. Loop Rules
- [ ] With a panel/loop-module config assigned, a loop at ≥ 70 % of `AddressesPerLoop` produces a `LoopAddressCapacity` Warning; over 100 % produces an Error.
- [ ] A loop with no assigned config produces no capacity finding.
- [ ] A loop with numeric addresses 1..N and one removed device produces an `AddressGap` Info finding listing the missing address.
- [ ] A loop containing any non-numeric address (e.g. "A5") produces no gap finding.
- [ ] A loop with > 32 devices and no isolator produces a `LoopIsolatorCoverage` Warning; adding a device whose type has the **Isolator** role (or contains "isol") clears it.
- [ ] Disabling checks via `complianceLimits` flags in `device-config.json` silences the corresponding rules after Refresh.

## 10d. NAC V-Drop Health Rows
- [ ] A SubCircuit whose V-drop exceeds its editable limit shows a red `SubCircuitVDropLimit` Error row in Health Status **with the panel selected** (no need to select the SubCircuit).
- [ ] The same row appears when the SubCircuit node itself is selected.
- [ ] V-drop between 70 % and 100 % of the limit shows a Warning row instead.
- [ ] The row's V-drop value matches the V-Drop gauge for the same SubCircuit (distributed-load model when routing distances exist).
- [ ] Clicking the row highlights the SubCircuit's devices in Revit.
- [ ] Raising the SubCircuit's V-drop limit in the topology card clears the row on next selection change.

## 10e. Battery / PSU Report Export
- [ ] On a selected FACP, **Copy report** matches the Battery section values and four-line formula exactly.
- [ ] **Save report…** writes readable UTF-8 text with the configured and recommended capacities.
- [ ] On a selected PSU host, the report includes rated output/status and every assigned SubCircuit with its wire, device count, and loads.

## 10f. PSU Configuration Write-Back
- [ ] Map `PsuConfig` to a writable shared text parameter on the PSU host family (default `FA_PSU_Config`).
- [ ] Assigning a PSU config writes its name to the host element after the ExternalEvent completes.
- [ ] Clearing the assignment clears the mapped host parameter.
- [ ] The parameter can be added to a normal Revit schedule and survives Refresh/save/reopen.

## 11. Symbol Designer
- [ ] Drawing tools: Line, Polyline, Circle, Rectangle all function.
- [ ] Undo/Redo works (Ctrl+Z / Ctrl+Y).
- [ ] DXF import loads geometry correctly.
- [ ] SVG import loads geometry correctly.
- [ ] Saving a symbol adds it to custom-symbols.json.
- [ ] Snap grid and rulers render correctly.

## 12. Window Management
- [ ] Window position and size persist across sessions (window_placement.json).
- [ ] Borderless resize works in all 5 directions.
- [ ] Title bar drag-to-move, minimize, close all function.
- [ ] **Light appearance** / **Dark appearance** in the sidebar recolours the main window and every open dialog, and the choice is remembered after a restart.
- [ ] With Windows high contrast on, all windows are readable.
- [ ] The sidebar shows icons only below about 1240 px, and Details and Metrics become tabs in a narrow page.
- [ ] The diagram can be hidden with **»**, shown again, and resized; its width is remembered.
- [ ] **Capacity** and **Checks** show the sections of the item chosen in the tree.

## 13. Extensible Storage Persistence
- [ ] Topology assignments (panel/loop configs, flip states, wire assignments, rank overrides, level offsets, symbol mappings) survive Revit save/close/reopen.
- [ ] Diagram settings (level visibility states) survive Revit save/close/reopen.
- [ ] No data loss when opening a document saved with an older plugin version.
- [ ] Opening a V1 document once creates stable V2 entities without changing any visible settings or assignments.
- [ ] Reopening the migrated document uses V2 data and does not run another migration transaction.
- [ ] V1 entities remain present after migration as a rollback path.
- [ ] FlushPendingToRevit syncs in-memory state before a second MainViewModel reads it.

## 14. Capabilities & Feature Guards
- [ ] All features active for FireAlarm module (Capabilities = All).
- [ ] Symbol Mapping command is enabled (SymbolMapping capability).
- [ ] Diagram visibility saves are wired (Diagram capability).
- [ ] Wire-assignment writes are wired (Wiring capability).
- [ ] Config-assignment writes are wired (ConfigAssignment capability).

## 15. Internal Graph Model (CanvasGraphModel)
- [ ] After refresh, `TopologyViewModel.CanvasGraph` is populated (not Empty).
- [ ] `CanvasGraph.Panels` count matches data panel count.
- [ ] Each `PanelAnchor` has correct `LoopAnchor` children.
- [ ] `DeviceCluster` groups devices by elevation.
- [ ] `CanvasOverlay` list contains entries for rule results with warnings.

## 16. Multi-Target Build
- [ ] `dotnet build -c Debug` succeeds for both net48 and net8.0-windows.
- [ ] No warnings related to target-framework mismatches.
- [ ] Zero CS errors after each commit.

## 17. BOQ Window
- [ ] **Bill of quantities** in the sidebar opens the modeless BOQ window.
- [ ] Clicking it again brings existing window to front (no duplicates).
- [ ] DataGrid is populated with one row per device after initial refresh.
- [ ] Standard columns visible by default: Category, Family, Type, Level, Panel, Loop.
- [ ] Family column shows Revit **family name**; Type column shows Revit **type name**.
- [ ] Discovered Revit parameter columns appear in the settings panel (hidden by default).
- [ ] Toggling column visibility in the settings panel shows/hides the column in the grid.
- [ ] **Apply** button in settings panel persists and re-applies column, grouping, and sorting state.
- [ ] Column visibility, grouping rules, and sorting rules survive Revit save/close/reopen.
- [ ] Grouping/sorting field-key dropdowns only list **visible** columns.
- [ ] Adding a grouping rule and pressing Apply aggregates rows; Count column appears at far right.
- [ ] Count value equals the number of individual devices in that group.
- [ ] Removing all grouping rules restores individual device rows; Count column disappears.
- [ ] Grouping and sorting rules are **preserved** when pressing Refresh — not cleared.
- [ ] Adding a sorting rule sorts grid rows in the chosen direction after Apply.
- [ ] Custom Column editor opens and the new formula column appears in the grid.
- [ ] **CSV** still writes the visible columns in the active sorted/grouped row order.
- [ ] **Export to Excel** opens cleanly in desktop Excel with the same rows and columns.
- [ ] The XLSX header is frozen and filterable; group rows are bold; quantity/length cells are numeric; column widths are readable.
- [ ] **Export** under the settings writes a valid JSON file; **Import** restores that state.
- [ ] Closing the BOQ window auto-saves settings; re-opening shows last saved state.
