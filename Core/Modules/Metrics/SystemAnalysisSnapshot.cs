using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Pulse.Core.Graph;
using Pulse.Core.Rules;
using Pulse.Core.SystemModel;
using Pulse.Modules.FireAlarm;

namespace Pulse.Core.Modules.Metrics
{
    /// <summary>Revision tuple that identifies every input to shared system analysis.</summary>
    public sealed class SystemAnalysisKey : IEquatable<SystemAnalysisKey>
    {
        public long DataRevision { get; }
        public long AssignmentRevision { get; }
        public long ConfigurationRevision { get; }
        public long RoutingRevision { get; }

        public SystemAnalysisKey(
            long dataRevision,
            long assignmentRevision,
            long configurationRevision,
            long routingRevision)
        {
            DataRevision = dataRevision;
            AssignmentRevision = assignmentRevision;
            ConfigurationRevision = configurationRevision;
            RoutingRevision = routingRevision;
        }

        public bool Equals(SystemAnalysisKey other)
        {
            return other != null
                && DataRevision == other.DataRevision
                && AssignmentRevision == other.AssignmentRevision
                && ConfigurationRevision == other.ConfigurationRevision
                && RoutingRevision == other.RoutingRevision;
        }

        public override bool Equals(object obj) => Equals(obj as SystemAnalysisKey);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = DataRevision.GetHashCode();
                hash = (hash * 397) ^ AssignmentRevision.GetHashCode();
                hash = (hash * 397) ^ ConfigurationRevision.GetHashCode();
                hash = (hash * 397) ^ RoutingRevision.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>One calculated NAC voltage-drop result and its derived health findings.</summary>
    public sealed class SubCircuitVoltageDropResult
    {
        public string SubCircuitId { get; }
        public double CableLengthMetres { get; }
        public double AlarmCurrentMa { get; }
        public double NominalVoltage { get; }
        public double VoltageDrop { get; }
        public double VoltageDropLimit { get; }
        public double RemainingVoltage { get; }
        public bool UsedDistributedLoad { get; }
        public IReadOnlyList<HealthIssueItem> Issues { get; }

        public SubCircuitVoltageDropResult(
            string subCircuitId,
            double cableLengthMetres,
            double alarmCurrentMa,
            double nominalVoltage,
            double voltageDrop,
            double voltageDropLimit,
            bool usedDistributedLoad,
            IReadOnlyList<HealthIssueItem> issues)
        {
            SubCircuitId = subCircuitId ?? string.Empty;
            CableLengthMetres = cableLengthMetres;
            AlarmCurrentMa = alarmCurrentMa;
            NominalVoltage = nominalVoltage;
            VoltageDrop = voltageDrop;
            VoltageDropLimit = voltageDropLimit;
            RemainingVoltage = Math.Max(0, nominalVoltage - voltageDrop);
            UsedDistributedLoad = usedDistributedLoad;
            Issues = issues ?? new List<HealthIssueItem>().AsReadOnly();
        }
    }

    /// <summary>Revit-free warning/capacity value consumed by the diagram scene builder.</summary>
    public sealed class AnalysisOverlay
    {
        public string Kind { get; }
        public string TargetKey { get; }
        public string Message { get; }
        public int Count { get; }
        public Severity Severity { get; }
        public long? RevitElementId { get; }
        public double? Fraction { get; }

        public AnalysisOverlay(
            string kind,
            string targetKey,
            string message,
            int count,
            Severity severity,
            long? revitElementId,
            double? fraction = null)
        {
            Kind = kind ?? string.Empty;
            TargetKey = targetKey ?? string.Empty;
            Message = message ?? string.Empty;
            Count = count;
            Severity = severity;
            RevitElementId = revitElementId;
            Fraction = fraction;
        }
    }

    /// <summary>
    /// Shared, read-only analysis publication. Values are constructed by one worker and then
    /// consumed through stable-ID dictionary lookups by UI, diagram, BOQ, report, and prompt code.
    /// </summary>
    public sealed class SystemAnalysisSnapshot
    {
        public const string SystemScopeId = "$system";

        public SystemAnalysisKey Key { get; }
        public IReadOnlyDictionary<string, CapacityMetrics> CapacityByEntityId { get; }
        public IReadOnlyDictionary<string, BatteryMetrics> BatteryByPanelId { get; }
        public IReadOnlyDictionary<string, BatteryMetrics> BatteryByPsuName { get; }
        public IReadOnlyDictionary<long, BatteryMetrics> BatteryByPsuHostElementId { get; }
        public IReadOnlyDictionary<string, BatteryMetrics> BatteryBySubCircuitId { get; }
        public IReadOnlyDictionary<string, IReadOnlyList<HealthIssueItem>> HealthByScopeId { get; }
        public IReadOnlyDictionary<string, IReadOnlyList<DistributionGroup>> DistributionByScopeId { get; }
        public IReadOnlyDictionary<string, CablingMetrics> CablingByScopeId { get; }
        public IReadOnlyDictionary<string, double> RoutedLengthMetresByKey { get; }
        public IReadOnlyDictionary<string, SubCircuitVoltageDropResult> VoltageDropBySubCircuitId { get; }
        public IReadOnlyList<AnalysisOverlay> Overlays { get; }
        public IReadOnlyDictionary<string, Panel> PanelsById { get; }
        public IReadOnlyDictionary<string, Loop> LoopsById { get; }
        public IReadOnlyDictionary<string, AddressableDevice> DevicesById { get; }
        public IReadOnlyDictionary<long, string> EntityIdByRevitElementId { get; }
        public IReadOnlyDictionary<string, string> ParentByChildId { get; }
        public IReadOnlyDictionary<string, Node> NodesById { get; }

        internal SystemAnalysisSnapshot(
            SystemAnalysisKey key,
            IDictionary<string, CapacityMetrics> capacity,
            IDictionary<string, BatteryMetrics> panelBattery,
            IDictionary<string, BatteryMetrics> psuBattery,
            IDictionary<long, BatteryMetrics> psuHostBattery,
            IDictionary<string, BatteryMetrics> subCircuitBattery,
            IDictionary<string, IReadOnlyList<HealthIssueItem>> health,
            IDictionary<string, IReadOnlyList<DistributionGroup>> distribution,
            IDictionary<string, CablingMetrics> cabling,
            IDictionary<string, double> routedLengths,
            IDictionary<string, SubCircuitVoltageDropResult> voltageDrop,
            IList<AnalysisOverlay> overlays,
            IDictionary<string, Panel> panels,
            IDictionary<string, Loop> loops,
            IDictionary<string, AddressableDevice> devices,
            IDictionary<long, string> revitIndex,
            IDictionary<string, string> parents,
            IDictionary<string, Node> nodes)
        {
            Key = key ?? throw new ArgumentNullException(nameof(key));
            CapacityByEntityId = ReadOnly(capacity);
            BatteryByPanelId = ReadOnly(panelBattery);
            BatteryByPsuName = ReadOnly(psuBattery);
            BatteryByPsuHostElementId = ReadOnly(psuHostBattery);
            BatteryBySubCircuitId = ReadOnly(subCircuitBattery);
            HealthByScopeId = ReadOnly(health);
            DistributionByScopeId = ReadOnly(distribution);
            CablingByScopeId = ReadOnly(cabling);
            RoutedLengthMetresByKey = ReadOnly(routedLengths);
            VoltageDropBySubCircuitId = ReadOnly(voltageDrop);
            Overlays = new ReadOnlyCollection<AnalysisOverlay>(
                new List<AnalysisOverlay>(overlays ?? new List<AnalysisOverlay>()));
            PanelsById = ReadOnly(panels);
            LoopsById = ReadOnly(loops);
            DevicesById = ReadOnly(devices);
            EntityIdByRevitElementId = ReadOnly(revitIndex);
            ParentByChildId = ReadOnly(parents);
            NodesById = ReadOnly(nodes);
        }

        public IReadOnlyList<HealthIssueItem> GetHealth(string scopeId)
        {
            IReadOnlyList<HealthIssueItem> value;
            return HealthByScopeId.TryGetValue(scopeId ?? SystemScopeId, out value)
                ? value
                : new List<HealthIssueItem>().AsReadOnly();
        }

        public IReadOnlyList<DistributionGroup> GetDistribution(string scopeId)
        {
            IReadOnlyList<DistributionGroup> value;
            return DistributionByScopeId.TryGetValue(scopeId ?? SystemScopeId, out value)
                ? value
                : new List<DistributionGroup>().AsReadOnly();
        }

        private static IReadOnlyDictionary<TKey, TValue> ReadOnly<TKey, TValue>(
            IDictionary<TKey, TValue> values)
        {
            return new ReadOnlyDictionary<TKey, TValue>(
                new Dictionary<TKey, TValue>(values ?? new Dictionary<TKey, TValue>()));
        }
    }
}
