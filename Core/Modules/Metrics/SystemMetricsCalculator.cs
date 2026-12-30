using System;
using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Modules;
using Pulse.Core.Rules;
using Pulse.Core.Settings;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;
using Pulse.Modules.Lighting.Rules;

namespace Pulse.Core.Modules.Metrics
{
    /// <summary>
    /// Stateless calculator that derives all Metrics-panel data from raw module data.
    /// Keeps business logic out of the ViewModel and the UI layer.
    /// </summary>
    public static class SystemMetricsCalculator
    {
        // ── Capacity ─────────────────────────────────────────────────────────

        /// <summary>
        /// Compute capacity metrics for the selected panel.  Returns null when no
        /// panel config has been assigned (gauges cannot be shown).
        /// </summary>
        public static CapacityMetrics ComputeForPanel(
            Panel panel,
            TopologyAssignmentsStore assignments,
            DeviceConfigStore deviceStore)
        {
            if (panel == null) return null;

            if (!assignments.PanelAssignments.TryGetValue(panel.DisplayName, out string assignedName)) return null;

            var cfg = deviceStore.ControlPanels.FirstOrDefault(p => p.Name == assignedName);
            if (cfg == null) return null;

            int loopCount = Math.Max(panel.Loops.Count, 1);
            int addrMax   = cfg.MaxAddresses > 0 ? cfg.MaxAddresses : cfg.AddressesPerLoop * loopCount;

            return new CapacityMetrics
            {
                AddressesMax  = addrMax,
                MaMax         = cfg.MaxMaPerLoop * loopCount,
                AddressesUsed = panel.Loops.Sum(l => l.Devices.Count),
                MaUsed        = panel.Loops.Sum(l => l.Devices.Sum(d => d.CurrentDraw ?? 0))
            };
        }

        /// <summary>
        /// Compute capacity metrics for the selected loop.  Returns null when no
        /// loop module config has been assigned.
        /// </summary>
        public static CapacityMetrics ComputeForLoop(
            Loop loop,
            TopologyAssignmentsStore assignments,
            DeviceConfigStore deviceStore)
        {
            if (loop == null) return null;

            if (!assignments.LoopAssignments.TryGetValue(loop.DisplayName, out string assignedName)) return null;

            var cfg = deviceStore.LoopModules.FirstOrDefault(m => m.Name == assignedName);
            if (cfg == null) return null;

            return new CapacityMetrics
            {
                AddressesMax  = cfg.AddressesPerLoop,
                MaMax         = cfg.MaxMaPerLoop,
                AddressesUsed = loop.Devices.Count,
                MaUsed        = loop.Devices.Sum(d => d.CurrentDraw ?? 0)
            };
        }

        /// <summary>Addresses and current of a DALI line, against the same limits as the checks.</summary>
        public static CapacityMetrics ComputeForLine(Loop line)
        {
            if (line == null) return null;
            return new CapacityMetrics
            {
                AddressesMax  = LineAddressOverCapacityRule.MaxAddresses,
                MaMax         = LineCurrentOverCapacityRule.MaxMa,
                AddressesUsed = line.Devices.Count(device => !string.IsNullOrWhiteSpace(device.Address)),
                MaUsed        = line.Devices.Sum(device => device.CurrentDraw ?? 0)
            };
        }

        // ── Health Issues ─────────────────────────────────────────────────────

        /// <summary>
        /// Build a health-issue list scoped to a panel, loop, or the whole system.
        /// Passing null for both panel/loop returns system-wide issues.
        ///
        /// Every finding has a row: the basic checks always, the others when they found something. Findings that are
        /// not about one panel, loop or device are listed for the whole system only.
        /// </summary>
        public static List<HealthIssueItem> ComputeHealthIssues(
            ModuleData data,
            Panel panel = null,
            Loop  loop  = null,
            HealthSubjectIndex subjects = null)
        {
            if (data == null) return new List<HealthIssueItem>();

            // Determine which entity IDs are in scope
            HashSet<string> scopeIds = null;
            if (loop != null)
            {
                scopeIds = new HashSet<string>(
                    loop.Devices.Select(d => d.EntityId),
                    StringComparer.OrdinalIgnoreCase);
                scopeIds.Add(loop.EntityId);
            }
            else if (panel != null)
            {
                scopeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                scopeIds.Add(panel.EntityId);
                foreach (var l in panel.Loops)
                {
                    scopeIds.Add(l.EntityId);
                    foreach (var d in l.Devices) scopeIds.Add(d.EntityId);
                }
            }

            if (subjects == null) subjects = new HealthSubjectIndex(data);
            int deviceCount = loop != null
                ? loop.Devices.Count
                : panel != null ? panel.Loops.Sum(l => l.Devices.Count) : subjects.DeviceCount;

            var byRule = new Dictionary<string, List<RuleResult>>(StringComparer.OrdinalIgnoreCase);
            var ruleOrder = new List<string>(subjects.IsLighting
                ? FindingCatalogue.LightingBasics
                : FindingCatalogue.FireAlarmBasics);
            foreach (RuleResult finding in data.RuleResults)
            {
                if (scopeIds != null && (finding.EntityId == null || !scopeIds.Contains(finding.EntityId)))
                    continue;
                List<RuleResult> list;
                if (!byRule.TryGetValue(finding.RuleName, out list))
                    byRule[finding.RuleName] = list = new List<RuleResult>();
                list.Add(finding);
                if (!ruleOrder.Contains(finding.RuleName, StringComparer.OrdinalIgnoreCase))
                    ruleOrder.Add(finding.RuleName);
            }

            var result = new List<HealthIssueItem>();
            foreach (string ruleName in ruleOrder)
            {
                List<RuleResult> matching;
                if (!byRule.TryGetValue(ruleName, out matching))
                {
                    result.Add(new HealthIssueItem
                    {
                        RuleName    = ruleName,
                        Description = FindingCatalogue.LabelOf(ruleName, HealthStatus.Ok),
                        Status      = HealthStatus.Ok,
                    });
                    continue;
                }

                // A rule can find both errors and warnings (a loop over its capacity and one close to it)
                foreach (IGrouping<Severity, RuleResult> group in matching
                    .GroupBy(finding => finding.Severity)
                    .OrderByDescending(group => group.Key))
                {
                    HealthStatus status = group.Key == Severity.Error
                        ? HealthStatus.Error
                        : group.Key == Severity.Warning ? HealthStatus.Warning : HealthStatus.Ok;
                    var item = new HealthIssueItem
                    {
                        RuleName           = ruleName,
                        Description        = FindingCatalogue.LabelOf(ruleName, status == HealthStatus.Ok ? HealthStatus.Error : status),
                        Count              = group.Count(),
                        Status             = status,
                        IsNote             = status == HealthStatus.Ok,
                        AffectedElementIds = group
                            .Where(finding => finding.ElementId.HasValue)
                            .Select(finding => finding.ElementId.Value)
                            .Distinct()
                            .ToList(),
                        Subjects           = group.Select(subjects.Describe).Where(s => s != null).ToList(),
                    };
                    FindingCatalogue.Explain(item, deviceCount > 0 ? (double)item.Count / deviceCount : 0);
                    result.Add(item);
                }
            }

            return result;
        }

        /// <summary>
        /// One row for all panels and loops whose current is close to or over the limit, for the whole system. The
        /// addresses are covered by a rule of their own.
        /// </summary>
        public static List<HealthIssueItem> ComputeSystemCurrentIssues(
            IEnumerable<Panel> panels,
            IDictionary<string, CapacityMetrics> capacityByEntityId)
        {
            var result = new List<HealthIssueItem>();
            if (panels == null || capacityByEntityId == null) return result;

            var full  = new List<HealthSubject>();
            var close = new List<HealthSubject>();
            foreach (Panel panel in panels)
            {
                foreach (Loop loop in panel.Loops)
                {
                    CapacityMetrics capacity;
                    if (!capacityByEntityId.TryGetValue(loop.EntityId, out capacity)
                        || capacity.MaStatus == CapacityStatus.Normal)
                        continue;
                    (capacity.MaStatus == CapacityStatus.Critical ? full : close).Add(new HealthSubject
                    {
                        EntityId  = loop.EntityId,
                        ElementId = loop.RevitElementId,
                        Label     = $"{panel.DisplayName} \u00b7 {loop.DisplayName}",
                        Detail    = capacity.MaSummary,
                    });
                }
            }

            foreach (List<HealthSubject> group in new[] { full, close })
            {
                if (group.Count == 0) continue;
                bool isFull = ReferenceEquals(group, full);
                var item = new HealthIssueItem
                {
                    RuleName    = "CapacityMa",
                    Description = isFull ? "Loops at the current limit" : "Loops close to the current limit",
                    Count       = group.Count,
                    Status      = isFull ? HealthStatus.Error : HealthStatus.Warning,
                    Subjects    = group,
                };
                FindingCatalogue.Explain(item);
                result.Add(item);
            }
            return result;
        }

        /// <summary>
        /// Derives capacity-related health-issue items from a <see cref="CapacityMetrics"/> snapshot.
        /// Returns an empty list when capacity is within normal limits.
        /// </summary>
        public static List<HealthIssueItem> ComputeCapacityHealthIssues(CapacityMetrics cap)
        {
            var result = new List<HealthIssueItem>();
            if (cap == null) return result;

            if (cap.AddressStatus == CapacityStatus.Warning)
                result.Add(new HealthIssueItem
                {
                    RuleName    = "CapacityAddresses",
                    Description = $"Few addresses left \u00b7 {cap.AddressSummary}",
                    Count       = 0,
                    Status      = HealthStatus.Warning,
                });
            else if (cap.AddressStatus == CapacityStatus.Critical)
                result.Add(new HealthIssueItem
                {
                    RuleName    = "CapacityAddresses",
                    Description = (cap.AddressesUsed > cap.AddressesMax ? "More devices than addresses" : "Almost no addresses left")
                                  + $" \u00b7 {cap.AddressSummary}",
                    Count       = 0,
                    Status      = HealthStatus.Error,
                });

            if (cap.MaStatus == CapacityStatus.Warning)
                result.Add(new HealthIssueItem
                {
                    RuleName    = "CapacityMa",
                    Description = $"Current close to the limit \u00b7 {cap.MaSummary}",
                    Count       = 0,
                    Status      = HealthStatus.Warning,
                });
            else if (cap.MaStatus == CapacityStatus.Critical)
                result.Add(new HealthIssueItem
                {
                    RuleName    = "CapacityMa",
                    Description = (cap.MaUsed > cap.MaMax ? "Current over the limit" : "Current at the limit")
                                  + $" \u00b7 {cap.MaSummary}",
                    Count       = 0,
                    Status      = HealthStatus.Error,
                });

            return result;
        }

        // ── Distribution ──────────────────────────────────────────────────────

        /// <summary>
        /// Group devices by DeviceType for the selected scope.
        /// </summary>
        public static List<DistributionGroup> ComputeDistribution(
            IEnumerable<AddressableDevice> devices)
        {
            if (devices == null) return new List<DistributionGroup>();

            var deviceList = devices.ToList();
            if (deviceList.Count == 0) return new List<DistributionGroup>();

            var groups = deviceList
                .GroupBy(d => string.IsNullOrWhiteSpace(d.DeviceType) ? "No type" : d.DeviceType,
                         StringComparer.OrdinalIgnoreCase)
                .Select(g => new DistributionGroup
                {
                    Name  = g.Key,
                    Count = g.Count(),
                })
                .OrderByDescending(g => g.Count)
                .ToList();

            int total = deviceList.Count;
            foreach (var g in groups)
                g.Fraction = total > 0 ? (double)g.Count / total : 0;

            return groups;
        }

        // ── Cabling ───────────────────────────────────────────────────────────

        /// <summary>
        /// Build cabling metrics using the existing CableLengthCalculator.
        /// Scoped to a single loop or all loops in a panel.
        /// </summary>
        public static CablingMetrics ComputeCabling(
            Panel panel,
            Loop  selectedLoop = null)
        {
            var metrics = new CablingMetrics();
            if (panel == null) return metrics;

            var loopsToProcess = selectedLoop != null
                ? new List<Loop> { selectedLoop }
                : panel.Loops
                    .OrderBy(l => ExtractLeadingInt(l.DisplayName))
                    .ThenBy(l => l.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

            foreach (var loop in loopsToProcess)
            {
                var calc = CableLengthCalculator.Calculate(loop, panel);
                metrics.LoopInfos.Add(new LoopCablingInfo
                {
                    LoopName     = loop.DisplayName,
                    LengthMetres = Math.Round(calc.TotalLengthMetres, 1),
                    DeviceCount  = calc.RoutedDeviceCount,
                });
            }

            return metrics;
        }

        // ── SubCircuit V-Drop Health ──────────────────────────────────────────

        private const double CopperRho20 = 0.0175; // Ω·mm²/m at 20 °C

        /// <summary>
        /// Returns <see cref="HealthIssueItem"/> entries for SubCircuit voltage-drop
        /// problems:
        ///
        ///   • <c>SubCircuitVDropLimit</c> — computed V-drop exceeds the SubCircuit's
        ///     editable limit (<see cref="SubCircuit.VDropLimitPct"/> of nominal
        ///     voltage): Error when over the limit, Warning from
        ///     <see cref="MetricsThresholds.WarningFraction"/> of it.
        ///   • <c>SubCircuitLowVoltage</c> — end-of-circuit voltage falls below
        ///     <see cref="SubCircuit.MinDeviceVoltageV"/> (default 16 V).
        ///
        /// The V-drop itself uses the same model as the Circuit Metrics gauge:
        /// distributed load per device segment when the topology node carries
        /// <c>DeviceCumulativeDistFeet</c>/<c>DeviceAlarmMa</c>, otherwise the
        /// worst case (all load at the far end).
        ///
        /// Requires assignment + wire-config data so is called from the ViewModel layer,
        /// not the rule-pack pipeline.
        /// </summary>
        public static List<HealthIssueItem> ComputeSubCircuitVDropIssues(
            ModuleData data,
            TopologyAssignmentsStore assignments,
            DeviceConfigStore deviceStore)
        {
            return ComputeSubCircuitVoltageDropResults(data, assignments, deviceStore)
                .SelectMany(item => item.Issues)
                .ToList();
        }

        /// <summary>
        /// Computes reusable voltage-drop values and their derived findings once per SubCircuit.
        /// </summary>
        public static List<SubCircuitVoltageDropResult> ComputeSubCircuitVoltageDropResults(
            ModuleData data,
            TopologyAssignmentsStore assignments,
            DeviceConfigStore deviceStore)
        {
            return ComputeSubCircuitVoltageDropResults(
                data,
                data?.GetPayload<FireAlarmPayload>()?.SubCircuits,
                deviceStore);
        }

        public static List<SubCircuitVoltageDropResult> ComputeSubCircuitVoltageDropResults(
            ModuleData data,
            IEnumerable<SubCircuit> subCircuits,
            DeviceConfigStore deviceStore)
        {
            var results = new List<SubCircuitVoltageDropResult>();
            if (data == null || subCircuits == null || deviceStore == null) return results;

            foreach (var sc in subCircuits)
            {
                // Must have a wire type assigned
                if (string.IsNullOrEmpty(sc.WireTypeKey)) continue;

                var wire = deviceStore.Wires.FirstOrDefault(w =>
                    string.Equals(w.Name, sc.WireTypeKey, StringComparison.OrdinalIgnoreCase));
                if (wire == null) continue;
                if (wire.CoreSizeMm2 <= 0 && wire.ResistancePerMetreOhm <= 0) continue;

                double rPerMetreAt20 = wire.ResistancePerMetreOhm > 0
                    ? wire.ResistancePerMetreOhm
                    : CopperRho20 / wire.CoreSizeMm2;
                if (rPerMetreAt20 <= 0) continue;

                // Temperature derating
                double rPerMetre = rPerMetreAt20 * (1.0 + 0.00393 * (sc.CableTemperatureDegC - 20.0));

                // Find the corresponding topology node for cable length + mA + nominal voltage
                string nodeId = "subcircuit::" + sc.Id;
                var node = data.Nodes.FirstOrDefault(n => n.Id == nodeId);
                if (node == null) continue;

                if (!node.Properties.TryGetValue("CableLength", out string clStr)) continue;
                if (!double.TryParse(clStr,
                        System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double cableLengthMetres) || cableLengthMetres <= 0) continue;

                if (!node.Properties.TryGetValue("TotalMaAlarm", out string maStr)) continue;
                if (!double.TryParse(maStr,
                        System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double maAlarm) || maAlarm <= 0) continue;

                if (!node.Properties.TryGetValue("NominalVoltage", out string nomVStr)) continue;
                if (!double.TryParse(nomVStr,
                        System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double nomVolts) || nomVolts <= 0) continue;

                // ── V-drop: distributed per-segment when distance data exists,
                //    otherwise worst-case (all load at far end) — same as the gauge.
                double? distributedDrop = ComputeDistributedVDrop(node, rPerMetre);
                double vDrop = distributedDrop
                    ?? (maAlarm / 1000.0) * 2.0 * rPerMetre * cableLengthMetres;
                double endVoltage = nomVolts - vDrop;
                double vDropLimitV = sc.VDropLimitPct > 0
                    ? nomVolts * (sc.VDropLimitPct / 100.0)
                    : 0;
                var issues = new List<HealthIssueItem>();

                var affectedIds = sc.DeviceElementIds != null && sc.DeviceElementIds.Count > 0
                    ? sc.DeviceElementIds.Select(i => (long)i).ToList()
                    : (IReadOnlyList<long>)System.Array.Empty<long>();

                // ── Check 1: user-editable V-drop limit (% of nominal voltage) ──
                if (sc.VDropLimitPct > 0)
                {
                    if (vDrop > vDropLimitV)
                    {
                        issues.Add(new HealthIssueItem
                        {
                            RuleName    = "SubCircuitVDropLimit",
                            EntityId    = nodeId,
                            Description = $"{sc.Name ?? sc.Id}: voltage drop {vDrop:F1} V is over the " +
                                          $"{sc.VDropLimitPct:F1} % limit ({vDropLimitV:F1} V on {nomVolts:F0} V supply)",
                            Count       = 1,
                            Status      = HealthStatus.Error,
                            AffectedElementIds = affectedIds,
                        });
                    }
                    else if (vDrop >= vDropLimitV * MetricsThresholds.WarningFraction)
                    {
                        issues.Add(new HealthIssueItem
                        {
                            RuleName    = "SubCircuitVDropLimit",
                            EntityId    = nodeId,
                            Description = $"{sc.Name ?? sc.Id}: voltage drop {vDrop:F1} V is close to the " +
                                          $"{sc.VDropLimitPct:F1} % limit ({vDropLimitV:F1} V on {nomVolts:F0} V supply)",
                            Count       = 1,
                            Status      = HealthStatus.Warning,
                            AffectedElementIds = affectedIds,
                        });
                    }
                }

                // ── Check 2: minimum device voltage at end of circuit ──
                if (endVoltage < sc.MinDeviceVoltageV)
                {
                    issues.Add(new HealthIssueItem
                    {
                        RuleName    = "SubCircuitLowVoltage",
                        EntityId    = nodeId,
                        Description = $"{sc.Name ?? sc.Id}: the voltage at the last device " +
                                      $"{endVoltage:F1} V is below the {sc.MinDeviceVoltageV:F1} V it needs " +
                                      $"(voltage drop {vDrop:F1} V on {nomVolts:F0} V supply)",
                        Count       = 1,
                        Status      = HealthStatus.Warning,
                        AffectedElementIds = affectedIds,
                    });
                }

                results.Add(new SubCircuitVoltageDropResult(
                    sc.Id,
                    cableLengthMetres,
                    maAlarm,
                    nomVolts,
                    vDrop,
                    vDropLimitV,
                    distributedDrop.HasValue,
                    issues.AsReadOnly()));
            }

            return results;
        }

        /// <summary>
        /// Distributed-load V-drop from the node's per-device distance/current CSVs
        /// (<c>DeviceCumulativeDistFeet</c> / <c>DeviceAlarmMa</c>, both
        /// "elemId:value,…"). Each segment carries only the current of devices
        /// beyond it: V = Σ [ I_beyond × 2 × R/m × segment ]. Returns null when the
        /// data is absent or inconsistent so callers fall back to the worst case.
        /// Mirrors the Circuit Metrics gauge computation in MetricsPanelViewModel.
        /// </summary>
        private static double? ComputeDistributedVDrop(Core.Graph.Node node, double rPerMetre)
        {
            if (!node.Properties.TryGetValue("DeviceCumulativeDistFeet", out string distCsv)
                || !node.Properties.TryGetValue("DeviceAlarmMa", out string maCsv)
                || string.IsNullOrEmpty(distCsv) || string.IsNullOrEmpty(maCsv))
                return null;

            var distEntries = ParseCsvPairs(distCsv);
            var maEntries = new Dictionary<int, double>();
            foreach (var kvp in ParseCsvPairs(maCsv))
                maEntries[kvp.Key] = kvp.Value;

            if (distEntries.Count == 0 || distEntries.Count != maEntries.Count)
                return null;

            distEntries.Sort((a, b) => a.Value.CompareTo(b.Value));

            double totalAlarmA = maEntries.Values.Sum() / 1000.0;
            double prevDistMetres = 0;
            double currentBeyondA = totalAlarmA;
            double vDrop = 0;

            foreach (var entry in distEntries)
            {
                double segMetres = entry.Value * 0.3048 - prevDistMetres;
                if (segMetres < 0) segMetres = 0;

                vDrop += currentBeyondA * 2.0 * rPerMetre * segMetres;

                if (maEntries.TryGetValue(entry.Key, out double devMa))
                    currentBeyondA -= devMa / 1000.0;
                if (currentBeyondA < 0) currentBeyondA = 0;

                prevDistMetres = entry.Value * 0.3048;
            }

            return vDrop;
        }

        /// <summary>Parses "elemId:value,elemId:value,…" pairs (invariant culture).</summary>
        private static List<KeyValuePair<int, double>> ParseCsvPairs(string csv)
        {
            var result = new List<KeyValuePair<int, double>>();
            foreach (var part in csv.Split(','))
            {
                int colon = part.IndexOf(':');
                if (colon < 0) continue;
                if (int.TryParse(part.Substring(0, colon), out int key)
                    && double.TryParse(part.Substring(colon + 1),
                           System.Globalization.NumberStyles.Any,
                           System.Globalization.CultureInfo.InvariantCulture, out double val))
                    result.Add(new KeyValuePair<int, double>(key, val));
            }
            return result;
        }

        // ── Battery / PSU ─────────────────────────────────────────────────────

        /// <summary>
        /// Computes battery sizing metrics for the given FACP panel.
        /// Returns null when no config is assigned OR when BatteryUnitAh is zero.
        /// </summary>
        public static BatteryMetrics ComputePanelBatteryMetrics(
            Panel panel,
            FireAlarmPayload fa,
            Core.Settings.ControlPanelConfig cfg)
        {
            if (panel == null || fa == null || cfg == null) return null;
            if (cfg.BatteryUnitAh <= 0) return null;

            var devices = panel.Loops.SelectMany(l => l.Devices).ToList();

            double standbyMa = devices.Sum(d => d.CurrentDraw ?? 0.0);
            double alarmMa   = devices.Sum(d => ParseAlarmCurrent(d));

            return new BatteryMetrics
            {
                StandbyCurrentMa    = standbyMa,
                AlarmCurrentMa      = alarmMa,
                BatteryUnitAh       = cfg.BatteryUnitAh,
                OutputCurrentA      = cfg.PsuOutputCurrentA,
                RequiredStandbyHours= cfg.RequiredStandbyHours,
                RequiredAlarmMinutes= cfg.RequiredAlarmMinutes,
                SafetyFactor        = cfg.BatterySafetyFactor > 0 ? cfg.BatterySafetyFactor : 1.0,
                IsConfigured        = true,
            };
        }

        /// <summary>
        /// Computes battery sizing metrics for a group of SubCircuits assigned to the same NAC PSU config.
        /// Returns null when BatteryUnitAh is zero.
        /// </summary>
        public static BatteryMetrics ComputePsuBatteryMetrics(
            System.Collections.Generic.IEnumerable<SubCircuit> subCircuits,
            FireAlarmPayload fa,
            Core.Settings.PsuConfig cfg)
        {
            if (subCircuits == null || fa == null || cfg == null) return null;
            if (cfg.BatteryUnitAh <= 0) return null;

            // Build device lookup by Revit element ID
            var deviceById = new System.Collections.Generic.Dictionary<long, AddressableDevice>();
            foreach (var d in fa.Devices)
                if (d.RevitElementId.HasValue)
                    deviceById[d.RevitElementId.Value] = d;

            double standbyMa = 0.0;
            double alarmMa   = 0.0;

            foreach (var sc in subCircuits)
            {
                foreach (var id in sc.DeviceElementIds)
                {
                    if (!deviceById.TryGetValue(id, out var device)) continue;
                    standbyMa += device.CurrentDraw ?? 0.0;
                    alarmMa   += ParseAlarmCurrent(device);
                }
            }

            return new BatteryMetrics
            {
                StandbyCurrentMa    = standbyMa,
                AlarmCurrentMa      = alarmMa,
                BatteryUnitAh       = cfg.BatteryUnitAh,
                BatteryVoltageV     = cfg.VoltageV,
                OutputCurrentA      = cfg.OutputCurrentA,
                RequiredStandbyHours= cfg.RequiredStandbyHours,
                RequiredAlarmMinutes= cfg.RequiredAlarmMinutes,
                SafetyFactor        = cfg.BatterySafetyFactor > 0 ? cfg.BatterySafetyFactor : 1.0,
                IsConfigured        = true,
            };
        }

        /// <summary>
        /// Returns <see cref="HealthIssueItem"/> entries for battery and PSU issues
        /// across all panels and NAC PSUs with configs assigned.
        /// Follows the same pattern as <see cref="ComputeSubCircuitVDropIssues"/> —
        /// intended to be merged into the health section by the ViewModel.
        /// </summary>
        public static List<HealthIssueItem> ComputeBatteryHealthIssues(
            ModuleData data,
            TopologyAssignmentsStore assignments,
            DeviceConfigStore deviceStore)
        {
            var result = new List<HealthIssueItem>();
            if (data == null || assignments == null || deviceStore == null) return result;

            var fa = data.GetPayload<FireAlarmPayload>();
            if (fa == null) return result;

            // ── Per-panel (FACP) battery check ────────────────────────────────
            foreach (var panel in fa.Panels)
            {
                string panelLabel = panel.DisplayName;

                if (!assignments.PanelAssignments.TryGetValue(panelLabel, out string cfgName)
                    || string.IsNullOrEmpty(cfgName))
                {
                    result.Add(new HealthIssueItem
                    {
                        RuleName    = "BatteryPanelUnconfigured",
                        EntityId    = panel.EntityId,
                        Description = $"{panelLabel}: batteries not checked, the panel has no type",
                        Count       = 0,
                        Status      = HealthStatus.Ok,
                        IsSkipped   = true,
                    });
                    continue;
                }

                var cfg = deviceStore.ControlPanels.FirstOrDefault(
                    p => string.Equals(p.Name, cfgName, StringComparison.OrdinalIgnoreCase));
                if (cfg == null) continue;

                if (cfg.BatteryUnitAh <= 0)
                {
                    result.Add(new HealthIssueItem
                    {
                        RuleName    = "BatteryPanelUnconfigured",
                        EntityId    = panel.EntityId,
                        Description = $"{panelLabel}: batteries not checked, the type {cfgName} has no battery size",
                        Count       = 0,
                        Status      = HealthStatus.Ok,
                        IsSkipped   = true,
                    });
                    continue;
                }

                var metrics = ComputePanelBatteryMetrics(panel, fa, cfg);
                if (metrics == null) continue;

                result.Add(new HealthIssueItem
                {
                    RuleName    = "BatteryPanelNeeded",
                    EntityId    = panel.EntityId,
                    Description = $"{panelLabel} needs {metrics.BatteriesNeeded} \u00d7 {metrics.BatteryUnitAh:0.#} Ah batteries "
                                + $"({metrics.RequiredCapacityAh:F2} Ah required · {metrics.StandardSummary})",
                    Count       = 0,
                    Status      = HealthStatus.Ok,
                });

                if (metrics.IsPsuOverloaded)
                {
                    result.Add(new HealthIssueItem
                    {
                        RuleName    = "BatteryPanelPsuOverload",
                        EntityId    = panel.EntityId,
                        Description = $"{panelLabel}: power supply overloaded in alarm, "
                                    + $"{Math.Round(metrics.AlarmCurrentMa)} mA load exceeds "
                                    + $"{Math.Round(metrics.OutputCurrentA * 1000)} mA output",
                        Count       = 1,
                        Status      = HealthStatus.Error,
                    });
                }
            }

            // ── Per-PSU (NAC) battery check ───────────────────────────────────
            var faDevConfig = Core.Settings.DeviceConfigService.LoadModuleConfig<Pulse.Modules.FireAlarm.FireAlarmDeviceConfig>(deviceStore, "FireAlarm");
            if (faDevConfig == null) return result;

            // Group SubCircuits by their assigned PsuConfig name
            var scsByPsuName = new System.Collections.Generic.Dictionary<string,
                System.Collections.Generic.List<SubCircuit>>(StringComparer.OrdinalIgnoreCase);

            foreach (var sc in fa.SubCircuits)
            {
                if (!assignments.SubCircuitPsuAssignments.TryGetValue(sc.Id, out string psuName)
                    || string.IsNullOrEmpty(psuName))
                    continue;

                if (!scsByPsuName.TryGetValue(psuName, out var list))
                    scsByPsuName[psuName] = list = new System.Collections.Generic.List<SubCircuit>();
                list.Add(sc);
            }

            foreach (var kvp in scsByPsuName)
            {
                string psuName = kvp.Key;
                var psuCfg = faDevConfig.PsuUnits.FirstOrDefault(
                    p => string.Equals(p.Name, psuName, StringComparison.OrdinalIgnoreCase));

                if (psuCfg == null) continue;

                if (psuCfg.BatteryUnitAh <= 0)
                {
                    result.Add(new HealthIssueItem
                    {
                        RuleName    = "BatteryPsuUnconfigured",
                        Description = $"{psuName}: batteries not checked, the power supply has no battery size",
                        Count       = 0,
                        Status      = HealthStatus.Ok,
                        IsSkipped   = true,
                    });
                    continue;
                }

                var metrics = ComputePsuBatteryMetrics(kvp.Value, fa, psuCfg);
                if (metrics == null) continue;

                result.Add(new HealthIssueItem
                {
                    RuleName    = "BatteryPsuNeeded",
                    Description = $"{psuName} needs {metrics.BatteriesNeeded} \u00d7 {metrics.BatteryUnitAh:0.#} Ah batteries "
                                + $"({metrics.RequiredCapacityAh:F2} Ah required · {metrics.StandardSummary})",
                    Count       = 0,
                    Status      = HealthStatus.Ok,
                });

                if (metrics.IsPsuOverloaded)
                {
                    result.Add(new HealthIssueItem
                    {
                        RuleName    = "BatteryPsuOverload",
                        Description = $"{psuName} overloaded in alarm, "
                                    + $"{Math.Round(metrics.AlarmCurrentMa)} mA load exceeds "
                                    + $"{Math.Round(metrics.OutputCurrentA * 1000)} mA output",
                        Count       = 1,
                        Status      = HealthStatus.Error,
                    });
                }
            }

            return result;
        }

        /// <summary>
        /// Returns a <see cref="HealthIssueItem"/> for each loop that is significantly
        /// more loaded than the least-loaded loop on the same panel, helping the designer
        /// redistribute devices before a loop fills up.
        ///
        /// Utilisation is measured by address fraction (devices / max-addresses).
        /// When a loop module config is not assigned the raw device count fraction
        /// (devices / panel-total) is used for every loop on that panel so that
        /// fractions remain comparable across the same panel.
        /// </summary>
        public static List<HealthIssueItem> ComputeLoopBalanceHealthIssues(
            Panel panel,
            TopologyAssignmentsStore assignments,
            DeviceConfigStore deviceStore)
        {
            var result = new List<HealthIssueItem>();
            if (panel == null || panel.Loops.Count < 2) return result;

            // Build per-loop utilisation fractions.
            // Try config-based fractions first; fall back to raw counts for the whole panel.
            var fractions = new double[panel.Loops.Count];
            bool allConfigured = true;

            for (int i = 0; i < panel.Loops.Count; i++)
            {
                var cap = ComputeForLoop(panel.Loops[i], assignments, deviceStore);
                if (cap != null && cap.AddressesMax > 0)
                    fractions[i] = cap.AddressFraction;
                else
                    allConfigured = false;
            }

            if (!allConfigured)
            {
                // Mixed or absent configs — use raw device-count fraction of panel total.
                int totalDevices = panel.Loops.Sum(l => l.Devices.Count);
                if (totalDevices == 0) return result;
                for (int i = 0; i < panel.Loops.Count; i++)
                    fractions[i] = panel.Loops[i].Devices.Count / (double)totalDevices;
            }

            double maxFraction = fractions.Max();
            double minFraction = fractions.Min();
            double spread      = maxFraction - minFraction;

            if (spread < MetricsThresholds.LoopImbalanceSpreadThreshold) return result;

            // Emit a warning for every over-loaded loop.
            for (int i = 0; i < panel.Loops.Count; i++)
            {
                if (fractions[i] < MetricsThresholds.WarningFraction) continue;

                var loop = panel.Loops[i];
                var elementIds = loop.Devices
                    .Where(d => d.RevitElementId.HasValue)
                    .Select(d => d.RevitElementId.Value)
                    .ToList();

                result.Add(new HealthIssueItem
                {
                    RuleName           = "LoopImbalance",
                    EntityId           = loop.EntityId,
                    Description        = $"{panel.DisplayName} \u00b7 {loop.DisplayName} is much fuller than the panel's other loops ({Math.Round(fractions[i] * 100)}% against {Math.Round(minFraction * 100)}%)",
                    Count              = 0,
                    Status             = HealthStatus.Warning,
                    AffectedElementIds = elementIds,
                });
            }

            return result;
        }

        /// <summary>
        /// Parses the alarm-mode current draw for a device.
        /// Reads "_CurrentDrawAlarm" from Properties first; falls back to standby CurrentDraw
        /// (conservative — treats both modes as equal when alarm draw is unknown).
        /// </summary>
        private static double ParseAlarmCurrent(AddressableDevice device)
        {
            if (device.Properties.TryGetValue("_CurrentDrawAlarm", out string alarmStr)
                && !string.IsNullOrEmpty(alarmStr)
                && double.TryParse(alarmStr,
                       System.Globalization.NumberStyles.Any,
                       System.Globalization.CultureInfo.InvariantCulture,
                       out double alarmMa))
            {
                return alarmMa;
            }
            return device.CurrentDraw ?? 0.0;
        }

        // ── Overall Status ────────────────────────────────────────────────────

        /// <summary>
        /// Derive the overall system status from a health issue list and capacity data.
        /// </summary>
        public static HealthStatus ComputeOverallStatus(
            IEnumerable<HealthIssueItem> issues,
            CapacityMetrics capacity = null)
        {
            if (issues == null) return HealthStatus.Ok;

            if (issues.Any(i => i.Status == HealthStatus.Error))     return HealthStatus.Error;
            if (issues.Any(i => i.Status == HealthStatus.Warning))   return HealthStatus.Warning;
            if (capacity != null && (capacity.AddressStatus == CapacityStatus.Critical
                                  || capacity.MaStatus      == CapacityStatus.Critical))
                return HealthStatus.Error;
            if (capacity != null && (capacity.AddressStatus == CapacityStatus.Warning
                                  || capacity.MaStatus      == CapacityStatus.Warning))
                return HealthStatus.Warning;

            return HealthStatus.Ok;
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        /// <summary>
        /// Extracts the first contiguous run of digits from a string as an integer
        /// for numeric-aware sorting.  Returns <see cref="int.MaxValue"/> when no
        /// digits are found so non-numeric names sort last.
        /// </summary>
        private static int ExtractLeadingInt(string s)
        {
            if (string.IsNullOrEmpty(s)) return int.MaxValue;
            int i = 0;
            while (i < s.Length && !char.IsDigit(s[i])) i++;
            int j = i;
            while (j < s.Length && char.IsDigit(s[j])) j++;
            if (i < j && int.TryParse(s.Substring(i, j - i), out int n)) return n;
            return int.MaxValue;
        }
    }
}
