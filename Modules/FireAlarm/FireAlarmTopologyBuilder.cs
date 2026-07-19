using System;
using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Graph;
using Pulse.Core.Modules;
using Pulse.Core.SystemModel;

namespace Pulse.Modules.FireAlarm
{
    /// <summary>
    /// Builds the topology graph for the Fire Alarm module.
    /// Produces a hierarchical graph: Panel -> Loop -> Device.
    /// Zones are optional and added when zone data is available.
    /// </summary>
    public class FireAlarmTopologyBuilder : ITopologyBuilder
    {
        public void Build(ModuleData data)
        {
            data.Nodes.Clear();
            data.Edges.Clear();

            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return;

            // Create panel nodes
            foreach (Panel panel in fa.Panels)
            {
                var node = new Node(panel.EntityId, panel.DisplayName, "Panel")
                {
                    RevitElementId = panel.RevitElementId,
                };
                // Write raw elevation (feet) so CanvasGraphBuilder can read it without the entity.
                if (panel.Elevation.HasValue)
                    node.Properties["_ElevationFt"] = panel.Elevation.Value.ToString(
                        "R", System.Globalization.CultureInfo.InvariantCulture);
                data.Nodes.Add(node);
            }

            // Create loop nodes and connect to panels
            // Pre-calculate cable lengths for all loops (keyed by loop EntityId).
            var cableLengths = CableLengthCalculator.CalculateAll(fa.Panels);

            // Pre-build panel lookup for routing-key reconstruction.
            var panelById = new Dictionary<string, Panel>(StringComparer.Ordinal);
            foreach (var p in fa.Panels)
                panelById[p.EntityId] = p;

            foreach (Loop loop in fa.Loops)
            {
                var node = new Node(loop.EntityId, loop.DisplayName, "Loop")
                {
                    RevitElementId = loop.RevitElementId,
                };
                node.Properties["DeviceCount"] = loop.Devices.Count.ToString();

                // Address capacity resolved from the assigned config (pre-build hook).
                if (fa.LoopAddressCapacities.TryGetValue(loop.EntityId, out int addressCapacity))
                    node.Properties["_AddressCapacity"] = addressCapacity.ToString(
                        System.Globalization.CultureInfo.InvariantCulture);

                // Prefer routed wire length (from "Pulse Wire – " model lines) over Manhattan.
                string loopParentName = panelById.TryGetValue(loop.PanelId ?? string.Empty, out var loopPanel)
                    ? (loopPanel.DisplayName ?? string.Empty) : string.Empty;
                string loopWireKey = MakeWireRoutingKey(loopParentName, loop.DisplayName ?? string.Empty);
                if (data.RoutedWireLengths.TryGetValue(loopWireKey, out double routedLoopMetres)
                    && routedLoopMetres > 0)
                {
                    node.Properties["CableLength"] = routedLoopMetres.ToString(
                        "F1", System.Globalization.CultureInfo.InvariantCulture);
                }
                else if (cableLengths.TryGetValue(loop.EntityId, out var cableResult)
                    && cableResult.RoutedDeviceCount > 0)
                {
                    node.Properties["CableLength"] = cableResult.TotalLengthMetres.ToString(
                        "F1", System.Globalization.CultureInfo.InvariantCulture);
                }

                data.Nodes.Add(node);

                if (!string.IsNullOrEmpty(loop.PanelId))
                {
                    data.Edges.Add(new Edge(loop.PanelId, loop.EntityId, "contains"));
                }
            }

            // Zones are intentionally NOT emitted as graph nodes: the tree projection
            // treats every edge as parent → child, so zone "includes" edges would give
            // devices two parents (duplicating them under Zone roots).  Zones live in
            // the payload (fa.Zones) for the zone rules, and each device node carries a
            // visible "Zone" property below.

            // Create device nodes and connect to loops
            foreach (AddressableDevice device in fa.Devices)
            {
                var node = new Node(device.EntityId, device.DisplayName, "Device")
                {
                    RevitElementId = device.RevitElementId,
                };


                // ── Pinned top-7 properties (inserted first to control display order) ──

                // 1. "Name" = device type label.
                if (!string.IsNullOrEmpty(device.DeviceType))
                    node.Properties["Name"] = device.DeviceType;
                else if (device.Properties.TryGetValue("_Name", out string rawName))
                    node.Properties["Name"] = rawName;

                // 2. "Level" = Revit level name the device is placed on.
                if (device.Properties.TryGetValue("_LevelName", out string levelName)
                    && !string.IsNullOrEmpty(levelName))
                    node.Properties["Level"] = levelName;

                // 3. "Elevation" = offset from level, converted from feet to metres.
                if (device.Elevation.HasValue)
                {
                    double metres = device.Elevation.Value * 0.3048;
                    node.Properties["Elevation"] = metres.ToString("F2",
                        System.Globalization.CultureInfo.InvariantCulture) + " m";
                }

                // Write raw elevation (feet) and loopId so CanvasGraphBuilder can group devices
                // without accessing the entity collections directly.
                if (device.Elevation.HasValue)
                    node.Properties["_ElevationRaw"] = device.Elevation.Value.ToString(
                        "R", System.Globalization.CultureInfo.InvariantCulture);
                node.Properties["_LoopId"] = device.LoopId ?? string.Empty;

                // 4. "Panel" = the panel display name the device is assigned to.
                Panel panel = null;
                if (!string.IsNullOrEmpty(device.PanelId))
                    panel = fa.Panels.Find(p => p.EntityId == device.PanelId);
                if (panel != null)
                    node.Properties["Panel"] = panel.DisplayName;

                // 5. "Panel type" = the PanelConfig value from the device's own param (written by topology assignments).
                device.Properties.TryGetValue("_PanelConfig", out string panelConfig);
                node.Properties["Panel type"] = panelConfig ?? string.Empty;

                // 6. "Loop" = the loop number/label the device belongs to.
                if (device.Properties.TryGetValue("_LoopValue", out string loopValue)
                    && !string.IsNullOrEmpty(loopValue))
                    node.Properties["Loop"] = loopValue;

                // 7. "Address" = device address within the loop.
                if (!string.IsNullOrEmpty(device.Address))
                    node.Properties["Address"] = device.Address;

                // 8. "Zone" = detection-zone assignment from the mapped zone parameter.
                if (device.Properties.TryGetValue("_Zone", out string zoneValue)
                    && !string.IsNullOrEmpty(zoneValue))
                    node.Properties["Zone"] = zoneValue;

                // 9. "Role" = explicit device role assigned in the Symbol Mapping window.
                if (fa.DeviceTypeRoles.TryGetValue(DeviceRoles.NormalizeType(device.DeviceType), out var role)
                    && role != DeviceRole.None)
                {
                    node.Properties["Role"] = DeviceRoles.DisplayName(role);
                    node.Properties["_Role"] = role.ToString();
                }


                // ── Remaining Revit parameters ──
                // Skip internal "_" keys and any already-pinned keys above.
                foreach (var kvp in device.Properties)
                {
                    if (kvp.Key.StartsWith("_"))
                        continue;
                    if (string.Equals(kvp.Key, "DeviceType", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!node.Properties.ContainsKey(kvp.Key))
                        node.Properties[kvp.Key] = kvp.Value;
                }

                // Emit relabeled semantic properties after the bulk copy.
                device.Properties.TryGetValue("_CurrentDrawNormal", out string currentDrawNormal);
                device.Properties.TryGetValue("_CurrentDrawAlarm", out string currentDrawAlarm);
                node.Properties["Current draw normal"] = currentDrawNormal ?? string.Empty;
                node.Properties["Current draw alarm"] = currentDrawAlarm ?? string.Empty;
                if (device.Properties.TryGetValue("_Wire", out string wire) && !string.IsNullOrEmpty(wire))
                    node.Properties["Wire"] = wire;
                if (device.Properties.TryGetValue("_LoopModuleConfig", out string loopModule) && !string.IsNullOrEmpty(loopModule))
                    node.Properties["Loop module"] = loopModule;

                data.Nodes.Add(node);
            }

            // Build lookups for sub-device reparenting.
            // Panel is often a read-only circuit-derived param that cannot be written,
            // so the sub-device may land in a different LoopId bucket than its host.
            // We therefore build three fallback tiers:
            //   1. loopId|address          — exact (panel+loop+address)
            //   2. loopValue|address       — loop value + address, ignoring panel (most useful fallback)
            //   3. address                 — address only, preferring real-panel devices
            var deviceByLoopAndAddress      = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var deviceByLoopValueAndAddress = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var deviceByAddressOnly         = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var device in fa.Devices)
            {
                if (!string.IsNullOrEmpty(device.LoopId) && !string.IsNullOrEmpty(device.Address))
                    deviceByLoopAndAddress[device.LoopId + "|" + device.Address] = device.EntityId;
                if (!string.IsNullOrEmpty(device.Address))
                {
                    // Tier-2 key: raw loop value (e.g. "1") stored by the collector as "_LoopValue"
                    device.Properties.TryGetValue("_LoopValue", out string rawLoopVal);
                    string lvKey = (rawLoopVal ?? string.Empty) + "|" + device.Address;
                    if (!deviceByLoopValueAndAddress.TryGetValue(lvKey, out var lvList))
                        deviceByLoopValueAndAddress[lvKey] = lvList = new List<string>();
                    lvList.Add(device.EntityId);

                    // Tier-3 key: address only
                    if (!deviceByAddressOnly.TryGetValue(device.Address, out var addrList))
                        deviceByAddressOnly[device.Address] = addrList = new List<string>();
                    addrList.Add(device.EntityId);
                }
            }

            // Emit edges: dotted-address devices (e.g. "001.1") become children of
            // the base-address device ("001") in the same loop; others connect to loop.
            foreach (var device in fa.Devices)
            {
                if (string.IsNullOrEmpty(device.LoopId)) continue;

                string parentId = null;
                if (!string.IsNullOrEmpty(device.Address))
                {
                    int lastDot = device.Address.LastIndexOf('.');
                    if (lastDot > 0)
                    {
                        string parentAddress = device.Address.Substring(0, lastDot);

                        // Tier 1 — exact loopId + address
                        if (!deviceByLoopAndAddress.TryGetValue(device.LoopId + "|" + parentAddress, out parentId))
                        {
                            // Tier 2 — same loop value (e.g. "1") + address, ignoring panel.
                            // This handles the common case where Panel is circuit-derived/read-only
                            // so the sub-device ends up in "(No Panel)::1" while the host is in
                            // "ATS panel::1" — both share loop value "1".
                            device.Properties.TryGetValue("_LoopValue", out string subLoopVal);
                            string tier2Key = (subLoopVal ?? string.Empty) + "|" + parentAddress;
                            if (deviceByLoopValueAndAddress.TryGetValue(tier2Key, out var tier2Candidates))
                            {
                                // Pick the candidate in a real panel (not "(No Panel)") over placeholders
                                foreach (var cId in tier2Candidates)
                                {
                                    if (cId == device.EntityId) continue; // skip self
                                    var cand = fa.Devices.FirstOrDefault(d => d.EntityId == cId);
                                    if (cand != null
                                        && !string.IsNullOrEmpty(cand.LoopId)
                                        && !cand.LoopId.Contains("(No Panel)")
                                        && !cand.LoopId.Contains("(No Loop)"))
                                    {
                                        parentId = cId;
                                        break;
                                    }
                                }
                                // Fallback within tier 2: take first non-self
                                if (parentId == null)
                                    parentId = tier2Candidates.FirstOrDefault(id => id != device.EntityId);
                            }

                            // Tier 3 — address only, prefer real-panel, as last resort
                            if (parentId == null
                                && deviceByAddressOnly.TryGetValue(parentAddress, out var tier3Candidates))
                            {
                                foreach (var cId in tier3Candidates)
                                {
                                    if (cId == device.EntityId) continue;
                                    var cand = fa.Devices.FirstOrDefault(d => d.EntityId == cId);
                                    if (cand != null
                                        && !string.IsNullOrEmpty(cand.LoopId)
                                        && !cand.LoopId.Contains("(No Panel)")
                                        && !cand.LoopId.Contains("(No Loop)"))
                                    {
                                        parentId = cId;
                                        break;
                                    }
                                }
                                if (parentId == null)
                                    parentId = tier3Candidates.FirstOrDefault(id => id != device.EntityId);
                            }
                        }
                    }
                }

                string sourceId = parentId ?? device.LoopId;
                data.Edges.Add(new Edge(sourceId, device.EntityId, "contains"));

                // Mark this node as a sub-device so the UI can treat it like a SubCircuit member.
                // Also inherit Panel / Panel type from the host device so that:
                //   (a) the Inspector shows the correct panel for the sub-device, and
                //   (b) validation rules (MissingPanel) don't flag it as unassigned.
                if (parentId != null)
                {
                    var subNode = data.Nodes.Find(n => n.Id == device.EntityId);
                    if (subNode != null)
                    {
                        subNode.Properties["IsSubDevice"] = "true";

                        // Propagate Panel name and type from the host device's node.
                        var parentNode = data.Nodes.Find(n => n.Id == parentId);
                        if (parentNode != null)
                        {
                            if (parentNode.Properties.TryGetValue("Panel", out string parentPanel)
                                && !string.IsNullOrEmpty(parentPanel))
                                subNode.Properties["Panel"] = parentPanel;

                            if (parentNode.Properties.TryGetValue("Panel type", out string parentPanelType))
                                subNode.Properties["Panel type"] = parentPanelType;
                        }

                        // Propagate PanelId onto the device data object so rule evaluation sees a valid panel.
                        var parentDevice = fa.Devices.Find(d => d.EntityId == parentId);
                        if (parentDevice != null
                            && !string.IsNullOrEmpty(parentDevice.PanelId)
                            && !parentDevice.PanelId.Contains("(No Panel)"))
                        {
                            if (string.IsNullOrEmpty(device.PanelId) || device.PanelId.Contains("(No Panel)"))
                                device.PanelId = parentDevice.PanelId;
                        }
                    }
                }
            }

            // ── Prune loops that became empty after sub-device reparenting ──────────────
            // When every device in a loop is a sub-element (IsSubDevice=true), the loop
            // node has no children in the graph and the parent panel may also be empty.
            // Remove those nodes/edges and the corresponding data objects so the UI doesn't
            // show phantom "(No Panel)" entries with nothing inside.
            PruneEmptySubDeviceLoops(data, fa);

            // ── SubCircuit projection ────────────────────────────────────────────────
            // SubCircuits are virtual grouping nodes attached to host Output Module devices.
            // They do NOT re-parent loop devices — they add a summary child under the host.
            if (fa.SubCircuits != null && fa.SubCircuits.Count > 0)
                BuildSubCircuitNodes(data, fa);
        }

        /// <summary>
        /// Project SubCircuits from <see cref="FireAlarmPayload.SubCircuits"/> into the graph.
        ///
        /// Each SubCircuit becomes a <c>"SubCircuit"</c> node that is attached to its host
        /// device node via a <c>"hosts"</c> edge.  Device nodes that belong to the SubCircuit
        /// are NOT re-parented — they remain children of their loop — but the SubCircuit node
        /// stores aggregate Properties (DeviceCount, TotalMa) for UI display and rule evaluation.
        /// </summary>
        private static void BuildSubCircuitNodes(ModuleData data, FireAlarmPayload fa)
        {
            // Build a fast map: RevitElementId → Node (for host resolution + mA lookup)
            var nodeByElementId = new Dictionary<long, Node>();
            foreach (var node in data.Nodes)
                if (node.RevitElementId.HasValue)
                    nodeByElementId[node.RevitElementId.Value] = node;

            // Build a fast map: RevitElementId → AddressableDevice (for mA aggregation)
            var deviceByElementId = new Dictionary<long, AddressableDevice>();
            foreach (var dev in fa.Devices)
                if (dev.RevitElementId.HasValue)
                    deviceByElementId[dev.RevitElementId.Value] = dev;

            // Build a reverse map: sub-device node id → parent Device node id.
            // The XAML device-row template only renders one level of Device children;
            // a SubCircuit hosted by a sub-device ("001.1") must therefore be attached
            // to the parent Output Module ("001") so it is visible.  The HostElementId
            // is preserved on the node property for routing/coordinate purposes.
            var nodeByIdTemp = new Dictionary<string, Node>(StringComparer.Ordinal);
            foreach (var n in data.Nodes)
                nodeByIdTemp[n.Id] = n;

            var parentDeviceOfNode = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var edge in data.Edges)
            {
                if (nodeByIdTemp.TryGetValue(edge.SourceId, out var src)
                    && nodeByIdTemp.TryGetValue(edge.TargetId, out var tgt)
                    && src.NodeType == "Device"
                    && tgt.NodeType == "Device")
                {
                    parentDeviceOfNode[edge.TargetId] = edge.SourceId;
                }
            }

            foreach (var sc in fa.SubCircuits)
            {
                if (string.IsNullOrEmpty(sc.Id)) continue;

                // ── Aggregate device metrics ──────────────────────────────────────────
                int deviceCount  = 0;
                double totalMaNormal = 0;
                double totalMaAlarm  = 0;
                bool hasMaData       = false;

                foreach (int elemId in sc.DeviceElementIds)
                {
                    deviceCount++;
                    if (deviceByElementId.TryGetValue(elemId, out var dev)
                        && dev.CurrentDraw.HasValue)
                    {
                        totalMaNormal += dev.CurrentDraw.Value;
                        hasMaData = true;
                        // Alarm draw: read from raw property, fall back to normal draw
                        if (dev.Properties.TryGetValue("_CurrentDrawAlarm", out string alarmStr)
                            && double.TryParse(alarmStr,
                                System.Globalization.NumberStyles.Any,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out double alarmMa))
                            totalMaAlarm += alarmMa;
                        else
                            totalMaAlarm += dev.CurrentDraw.Value;
                    }
                }

                // ── Cable length estimate (host → devices, Manhattan routing) ──────────
                double cableLengthFeet = 0;
                bool hasCableRoute = false;
                double prevX = 0, prevY = 0, prevZ = 0;

                // Per-device cumulative distances from the host (feet), stored as
                // "elemId:distFeet" CSV so MetricsPanelViewModel can do distributed V-drop.
                // Also store alarm mA per device for the same purpose.
                var deviceDistPairs  = new System.Text.StringBuilder();
                var deviceMaPairs    = new System.Text.StringBuilder();

                if (deviceByElementId.TryGetValue(sc.HostElementId, out var hostDevLen)
                    && hostDevLen.LocationX.HasValue
                    && hostDevLen.LocationY.HasValue
                    && hostDevLen.LocationZ.HasValue)
                {
                    prevX = hostDevLen.LocationX.Value;
                    prevY = hostDevLen.LocationY.Value;
                    prevZ = hostDevLen.LocationZ.Value;
                    double runningFeet = 0;

                    foreach (int elemId in sc.DeviceElementIds)
                    {
                        if (deviceByElementId.TryGetValue(elemId, out var lenDev)
                            && lenDev.LocationX.HasValue
                            && lenDev.LocationY.HasValue
                            && lenDev.LocationZ.HasValue)
                        {
                            double segFeet = Math.Abs(lenDev.LocationX.Value - prevX)
                                           + Math.Abs(lenDev.LocationY.Value - prevY)
                                           + Math.Abs(lenDev.LocationZ.Value - prevZ);
                            cableLengthFeet += segFeet;
                            runningFeet     += segFeet;
                            prevX = lenDev.LocationX.Value;
                            prevY = lenDev.LocationY.Value;
                            prevZ = lenDev.LocationZ.Value;
                            hasCableRoute = true;

                            // Cumulative distance entry
                            if (deviceDistPairs.Length > 0) deviceDistPairs.Append(',');
                            deviceDistPairs.Append(elemId);
                            deviceDistPairs.Append(':');
                            deviceDistPairs.Append(runningFeet.ToString(
                                "F4", System.Globalization.CultureInfo.InvariantCulture));

                            // Alarm mA entry
                            double alarmMaEntry = 0;
                            if (deviceByElementId.TryGetValue(elemId, out var maDev))
                            {
                                double normalMaEntry = maDev.CurrentDraw ?? 0;
                                alarmMaEntry = normalMaEntry;
                                if (maDev.Properties.TryGetValue("_CurrentDrawAlarm", out string aStr)
                                    && double.TryParse(aStr,
                                        System.Globalization.NumberStyles.Any,
                                        System.Globalization.CultureInfo.InvariantCulture,
                                        out double parsedA))
                                    alarmMaEntry = parsedA;
                            }
                            if (deviceMaPairs.Length > 0) deviceMaPairs.Append(',');
                            deviceMaPairs.Append(elemId);
                            deviceMaPairs.Append(':');
                            deviceMaPairs.Append(alarmMaEntry.ToString(
                                "F4", System.Globalization.CultureInfo.InvariantCulture));
                        }
                    }
                }

                // ── Create SubCircuit node ────────────────────────────────────────────
                var scNode = new Node(
                    id:       "subcircuit::" + sc.Id,
                    label:    sc.Name ?? sc.Id,
                    nodeType: "SubCircuit")
                {
                    // No RevitElementId — this is a virtual node
                };

                scNode.Properties["DeviceCount"] = deviceCount.ToString();
                scNode.Properties["HostElementId"] = sc.HostElementId.ToString();
                if (!string.IsNullOrEmpty(sc.WireTypeKey))
                    scNode.Properties["WireType"] = sc.WireTypeKey;
                // Prefer routed wire length (from "Pulse Wire – " model lines) over Manhattan.
                string hostName = deviceByElementId.TryGetValue(sc.HostElementId, out var hostDev)
                    ? (hostDev.DisplayName ?? string.Empty) : string.Empty;
                string scWireKey = MakeWireRoutingKey(hostName, sc.Name ?? string.Empty);
                if (data.RoutedWireLengths.TryGetValue(scWireKey, out double routedScMetres)
                    && routedScMetres > 0)
                {
                    scNode.Properties["CableLength"] = routedScMetres.ToString(
                        "F1", System.Globalization.CultureInfo.InvariantCulture);
                }
                else if (hasCableRoute)
                    scNode.Properties["CableLength"] = (cableLengthFeet * 0.3048).ToString(
                        "F1", System.Globalization.CultureInfo.InvariantCulture);
                if (hasMaData)
                {
                    scNode.Properties["TotalMaNormal"] = totalMaNormal.ToString(
                        "F1", System.Globalization.CultureInfo.InvariantCulture);
                    scNode.Properties["TotalMaAlarm"] = totalMaAlarm.ToString(
                        "F1", System.Globalization.CultureInfo.InvariantCulture);
                }

                // Distributed V-drop data: cumulative distances + per-device alarm mA
                if (deviceDistPairs.Length > 0)
                    scNode.Properties["DeviceCumulativeDistFeet"] = deviceDistPairs.ToString();
                if (deviceMaPairs.Length > 0)
                    scNode.Properties["DeviceAlarmMa"] = deviceMaPairs.ToString();

                // Nominal voltage from host device (if mapped parameter is populated)
                if (deviceByElementId.TryGetValue(sc.HostElementId, out var hostDevNomV)
                    && hostDevNomV.Properties.TryGetValue("_NominalVoltage", out string scNomVoltStr)
                    && !string.IsNullOrEmpty(scNomVoltStr))
                {
                    scNode.Properties["NominalVoltage"] = scNomVoltStr;
                }

                // Output current maximum from host device (requires "_OutputCurrentMaxMa"
                // mapped as a Pulse ParameterKey on the PSU / Output Module family).
                // When present enables the Normal Load and Alarm Load capacity gauges.
                if (deviceByElementId.TryGetValue(sc.HostElementId, out var hostDevOutMax)
                    && hostDevOutMax.Properties.TryGetValue("_OutputCurrentMaxMa", out string outMaxStr)
                    && !string.IsNullOrEmpty(outMaxStr))
                {
                    scNode.Properties["OutputCurrentMaxMa"] = outMaxStr;
                }

                data.Nodes.Add(scNode);

                // ── Edge: host device → SubCircuit ────────────────────────────────────
                // If the host is a sub-device ("001.1"), attach to its parent Output Module
                // ("001") so the SubCircuit is rendered at the correct XAML level.
                // HostElementId is stored on the node for cable routing.
                if (nodeByElementId.TryGetValue(sc.HostElementId, out var hostNode))
                {
                    string edgeSourceId = parentDeviceOfNode.TryGetValue(hostNode.Id, out string parentId)
                        ? parentId
                        : hostNode.Id;
                    data.Edges.Add(new Edge(edgeSourceId, scNode.Id, "hosts"));
                }
                // If host is deleted/missing, SubCircuit node is added as a root orphan.
                // Rule engine can flag it; UI will show it under "(No Host)".

                // ── Member reference nodes (one per assigned device) ───────────────────
                // These are virtual display-only nodes so devices appear listed under
                // the SubCircuit card in the topology panel without being re-parented.
                foreach (int elemId in sc.DeviceElementIds)
                {
                    string memberLabel = deviceByElementId.TryGetValue(elemId, out var memberDev)
                        ? (memberDev.DisplayName ?? elemId.ToString())
                        : elemId.ToString();

                    var memberNode = new Node(
                        id:       "scmember::" + sc.Id + "::" + elemId,
                        label:    memberLabel,
                        nodeType: "SubCircuitMember");

                    memberNode.Properties["SubCircuitId"]    = sc.Id;
                    memberNode.Properties["MemberElementId"] = elemId.ToString();

                    if (deviceByElementId.TryGetValue(elemId, out var mDev))
                    {
                        if (mDev.CurrentDraw.HasValue)
                        {
                            memberNode.Properties["CurrentDraw"] =
                                mDev.CurrentDraw.Value.ToString("F1",
                                System.Globalization.CultureInfo.InvariantCulture) + " mA";

                            // Alarm draw: use device-specific property if available, else fall back to normal
                            double alarmMa = mDev.CurrentDraw.Value;
                            if (mDev.Properties.TryGetValue("_CurrentDrawAlarm", out string alarmStr)
                                && double.TryParse(alarmStr,
                                    System.Globalization.NumberStyles.Any,
                                    System.Globalization.CultureInfo.InvariantCulture,
                                    out double parsedAlarm))
                                alarmMa = parsedAlarm;
                            memberNode.Properties["CurrentDrawAlarm"] =
                                alarmMa.ToString("F1",
                                System.Globalization.CultureInfo.InvariantCulture) + " mA";
                        }
                    }

                    data.Nodes.Add(memberNode);
                    data.Edges.Add(new Edge(scNode.Id, memberNode.Id, "member"));
                }
            }
        }

        /// <summary>
        /// Reconstructs the sanitized composite key used as the "Pulse Wire – " model line
        /// subcategory suffix, matching the sanitization logic in DrawWireRoutingHandler.
        /// </summary>
        private static string MakeWireRoutingKey(string parentLabel, string childLabel)
        {
            string raw = (parentLabel ?? string.Empty) + "::" + (childLabel ?? string.Empty);
            return raw
                .Replace("::", " - ")
                .Replace("\\", "_").Replace(":", "_")
                .Replace("{", "_").Replace("}", "_")
                .Replace("[", "_").Replace("]", "_")
                .Replace(";", "_").Replace("<", "_")
                .Replace(">", "_").Replace("?", "_")
                .Replace("`", "_").Replace("~", "_");
        }

        /// <summary>
        /// Removes loop nodes (and their parent panel nodes) that contain only sub-devices.
        /// Such loops have no children in the graph because all their devices were reparented
        /// to host device nodes.  Without this cleanup, the UI shows empty loop rows under
        /// a phantom "(No Panel)" panel entry.
        /// </summary>
        private static void PruneEmptySubDeviceLoops(ModuleData data, FireAlarmPayload fa)
        {
            // Build set of device node IDs that are direct children of a loop node
            // (i.e. they have an incoming "contains" edge whose source is a Loop node).
            var loopNodeIds = new HashSet<string>(
                data.Nodes.Where(n => n.NodeType == "Loop").Select(n => n.Id),
                StringComparer.OrdinalIgnoreCase);

            var devicesDirectlyUnderLoop = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var edge in data.Edges)
            {
                if (loopNodeIds.Contains(edge.SourceId))
                    devicesDirectlyUnderLoop.Add(edge.TargetId);
            }

            // Find loops whose every device is a sub-device (reparented to a host).
            var loopsToRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var loop in fa.Loops)
            {
                if (loop.Devices.Count == 0) continue; // not our concern
                bool allSubDevices = loop.Devices.All(d =>
                {
                    var node = data.Nodes.Find(n => n.Id == d.EntityId);
                    return node != null && node.Properties.TryGetValue("IsSubDevice", out string v) && v == "true";
                });
                if (allSubDevices)
                    loopsToRemove.Add(loop.EntityId);
            }

            if (loopsToRemove.Count == 0) return;

            // Collect the panel IDs that own only-empty loops (candidate for pruning).
            var panelIdsOfRemovedLoops = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var loop in fa.Loops)
                if (loopsToRemove.Contains(loop.EntityId) && !string.IsNullOrEmpty(loop.PanelId))
                    panelIdsOfRemovedLoops.Add(loop.PanelId);

            // Remove loop nodes and panel→loop edges from the graph.
            data.Nodes.RemoveAll(n => loopsToRemove.Contains(n.Id));
            data.Edges.RemoveAll(e => loopsToRemove.Contains(e.TargetId) || loopsToRemove.Contains(e.SourceId));

            // Remove the loop data objects so rule/metrics code doesn't iterate them.
            fa.Loops.RemoveAll(l => loopsToRemove.Contains(l.EntityId));

            // Prune any panel that now has no loops (typically the virtual "(No Panel)" panel).
            var panelsToRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var panelId in panelIdsOfRemovedLoops)
            {
                bool stillHasLoops = fa.Loops.Any(l => string.Equals(l.PanelId, panelId, StringComparison.OrdinalIgnoreCase));
                if (!stillHasLoops)
                    panelsToRemove.Add(panelId);
            }

            if (panelsToRemove.Count > 0)
            {
                data.Nodes.RemoveAll(n => panelsToRemove.Contains(n.Id));
                data.Edges.RemoveAll(e => panelsToRemove.Contains(e.SourceId) || panelsToRemove.Contains(e.TargetId));
                fa.Panels.RemoveAll(p => panelsToRemove.Contains(p.EntityId));
            }
        }
    }
}
