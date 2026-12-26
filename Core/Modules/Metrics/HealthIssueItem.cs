using System.Collections.Generic;

namespace Pulse.Core.Modules.Metrics
{
    /// <summary>
    /// Status levels for a health issue category.
    /// </summary>
    public enum HealthStatus
    {
        Ok,      // no violations
        Warning, // warning-level violations
        Error    // error-level violations
    }

    /// <summary>
    /// The window that puts a finding right when the cause is in Pulse's own set-up and not in the model.
    /// </summary>
    public enum HealthFix
    {
        None,
        Parameters,
        DeviceConfigurator,
        Symbols
    }

    /// <summary>
    /// One device, loop, zone or circuit that a finding is about, so that it can be shown and opened.
    /// </summary>
    public sealed class HealthSubject
    {
        /// <summary>Id of the entity in the system tree. Null when it has none.</summary>
        public string EntityId { get; set; }

        /// <summary>The element in Revit, when there is one.</summary>
        public long? ElementId { get; set; }

        /// <summary>What a person calls it, such as "Heat detector [1.005]".</summary>
        public string Label { get; set; }

        /// <summary>Where it is or what is wrong with it, such as "ATS-1 · Loop 1 · Level 2".</summary>
        public string Detail { get; set; }
    }

    /// <summary>
    /// A single row in the Health Status section of the Metrics Panel.
    /// Maps to one rule category (e.g. "Duplicate addresses") and aggregates
    /// all violations within the current scope.
    /// </summary>
    public sealed class HealthIssueItem
    {
        /// <summary>Matches a <see cref="Pulse.Core.Rules.IRule.Name"/> value.</summary>
        public string RuleName { get; set; }

        /// <summary>Human-readable label shown in the UI.</summary>
        public string Description { get; set; }

        /// <summary>What to do about it, in one or two sentences. Empty when there is nothing to do.</summary>
        public string Advice { get; set; }

        /// <summary>Where in Pulse it is put right, when it is not put right in the model.</summary>
        public HealthFix Fix { get; set; }

        /// <summary>Number of violations found for this category in the current scope.</summary>
        public int Count { get; set; }

        /// <summary>Severity of violations (Error &gt; Warning &gt; Ok).</summary>
        public HealthStatus Status { get; set; }

        /// <summary>
        /// True when the check was not performed because required configuration is missing.
        /// Displayed with an info icon instead of a green checkmark.
        /// </summary>
        public bool IsSkipped { get; set; }

        /// <summary>
        /// True when the finding is worth knowing but nothing is wrong. It is shown with an info icon and does not
        /// count as a warning.
        /// </summary>
        public bool IsNote { get; set; }

        /// <summary>The panel, loop or circuit that the whole row is about. Null when it is about several.</summary>
        public string EntityId { get; set; }

        /// <summary>Element IDs of affected Revit elements, for highlighting.</summary>
        public IReadOnlyList<long> AffectedElementIds { get; set; }
            = System.Array.Empty<long>();

        /// <summary>The devices, loops, zones or circuits that are affected, by name.</summary>
        public IReadOnlyList<HealthSubject> Subjects { get; set; }
            = System.Array.Empty<HealthSubject>();

        /// <summary>
        /// How many problems the row stands for. A row without a count of its own, such as "current nearly at the
        /// limit", is one problem.
        /// </summary>
        public int ProblemCount => Status == HealthStatus.Ok ? 0 : (Count > 0 ? Count : 1);
    }
}
