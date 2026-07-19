using System;
using System.Collections.Generic;
using System.Threading;
using Pulse.Core.Diagnostics;
using Pulse.Core.Graph;
using Pulse.Core.Modules.Metrics;
using Pulse.Core.Settings;
using Pulse.Core.Graph.Canvas;

namespace Pulse.Core.Modules
{
    /// <summary>
    /// Optional module capability that hydrates collected data from detached configuration and
    /// assignment snapshots. Implementations must not access Revit, WPF, files, or live services.
    /// </summary>
    public interface IProvidesDataHydration
    {
        IModuleDataHydrator CreateDataHydrator();
    }

    /// <summary>Revit-free module data hydration performed before topology construction.</summary>
    public interface IModuleDataHydrator
    {
        ModuleHydrationResult Hydrate(
            ModuleData data,
            ConfigurationSnapshot configuration,
            TopologyAssignmentsStore assignments,
            CancellationToken cancellationToken);
    }

    /// <summary>A conditional assignment-store replacement computed during analysis.</summary>
    public sealed class AssignmentCleanup
    {
        public string ModuleBlobKey { get; }
        public string ExpectedValue { get; }
        public string ReplacementValue { get; }

        public AssignmentCleanup(
            string moduleBlobKey,
            string expectedValue,
            string replacementValue)
        {
            ModuleBlobKey = moduleBlobKey ?? throw new ArgumentNullException(nameof(moduleBlobKey));
            ExpectedValue = expectedValue;
            ReplacementValue = replacementValue ?? string.Empty;
        }
    }

    /// <summary>Additional work to apply after a complete analysis result reaches the UI thread.</summary>
    public sealed class ModuleHydrationResult
    {
        private static readonly IReadOnlyList<AssignmentCleanup> EmptyCleanups =
            new List<AssignmentCleanup>().AsReadOnly();

        public static ModuleHydrationResult Empty { get; } =
            new ModuleHydrationResult(EmptyCleanups);

        public IReadOnlyList<AssignmentCleanup> AssignmentCleanups { get; }

        public ModuleHydrationResult(IReadOnlyList<AssignmentCleanup> assignmentCleanups)
        {
            AssignmentCleanups = assignmentCleanups ?? EmptyCleanups;
        }
    }

    /// <summary>
    /// Complete output of the Revit-thread stage. The contained data has one writer: the
    /// analysis worker. It is not published to UI consumers until analysis finishes.
    /// </summary>
    public sealed class RevitExtractionResult
    {
        public long RefreshRevision { get; }
        public ModuleData Data { get; }
        public ConfigurationSnapshot Configuration { get; }
        public TopologyAssignmentsStore Assignments { get; }
        public SystemAnalysisKey AnalysisKey { get; }
        public SystemAnalysisSnapshot ReusableAnalysis { get; }

        public RevitExtractionResult(
            long refreshRevision,
            ModuleData data,
            ConfigurationSnapshot configuration,
            TopologyAssignmentsStore assignments)
            : this(
                refreshRevision,
                data,
                configuration,
                assignments,
                new SystemAnalysisKey(
                    refreshRevision,
                    0,
                    configuration?.Revision ?? 0,
                    0))
        {
        }

        public RevitExtractionResult(
            long refreshRevision,
            ModuleData data,
            ConfigurationSnapshot configuration,
            TopologyAssignmentsStore assignments,
            SystemAnalysisKey analysisKey,
            SystemAnalysisSnapshot reusableAnalysis = null)
        {
            RefreshRevision = refreshRevision;
            Data = data ?? throw new ArgumentNullException(nameof(data));
            Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            Assignments = assignments ?? throw new ArgumentNullException(nameof(assignments));
            AnalysisKey = analysisKey ?? throw new ArgumentNullException(nameof(analysisKey));
            ReusableAnalysis = reusableAnalysis;
        }
    }

    /// <summary>Complete worker-thread result. No partially analysed data is ever returned.</summary>
    public sealed class AnalysisResult
    {
        public RevitExtractionResult Extraction { get; }
        public IReadOnlyList<AssignmentCleanup> AssignmentCleanups { get; }
        public SystemAnalysisSnapshot Analysis { get; }

        public AnalysisResult(
            RevitExtractionResult extraction,
            IReadOnlyList<AssignmentCleanup> assignmentCleanups)
        {
            Extraction = extraction ?? throw new ArgumentNullException(nameof(extraction));
            AssignmentCleanups = assignmentCleanups
                ?? ModuleHydrationResult.Empty.AssignmentCleanups;
            Analysis = extraction.Data.Analysis;
        }
    }

    /// <summary>Immutable publication envelope consumed by the UI in one dispatcher callback.</summary>
    public sealed class UiRefreshSnapshot
    {
        public long RefreshRevision { get; }
        public ModuleData Data { get; }
        public ConfigurationSnapshot Configuration { get; }
        public TopologyAssignmentsStore Assignments { get; }
        public IReadOnlyList<AssignmentCleanup> AssignmentCleanups { get; }

        public UiRefreshSnapshot(AnalysisResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            RefreshRevision = result.Extraction.RefreshRevision;
            Data = result.Extraction.Data;
            Configuration = result.Extraction.Configuration;
            Assignments = result.Extraction.Assignments;
            AssignmentCleanups = result.AssignmentCleanups;
        }
    }

    public enum RefreshAnalysisStage
    {
        Hydration,
        Topology,
        Rules,
        SharedAnalysis
    }

    /// <summary>Identifies which worker stage failed without losing the original exception.</summary>
    public sealed class RefreshAnalysisException : Exception
    {
        public RefreshAnalysisStage Stage { get; }

        public RefreshAnalysisException(RefreshAnalysisStage stage, Exception innerException)
            : base("Refresh analysis failed during " + stage + ".", innerException)
        {
            Stage = stage;
        }
    }

    /// <summary>Pure, testable worker pipeline shared by Revit refresh orchestration.</summary>
    public static class RefreshAnalysisRunner
    {
        public static AnalysisResult Run(
            RevitExtractionResult extraction,
            IModuleDataHydrator hydrator,
            ITopologyBuilder topologyBuilder,
            IRulePack rulePack,
            CancellationToken cancellationToken)
        {
            if (extraction == null) throw new ArgumentNullException(nameof(extraction));

            ModuleHydrationResult hydration = ModuleHydrationResult.Empty;
            RunStage(
                RefreshAnalysisStage.Hydration,
                cancellationToken,
                "Refresh.DataHydration",
                scope => hydration = hydrator?.Hydrate(
                        extraction.Data,
                        extraction.Configuration,
                        extraction.Assignments,
                        cancellationToken)
                    ?? ModuleHydrationResult.Empty);

            RunStage(
                RefreshAnalysisStage.Topology,
                cancellationToken,
                "Refresh.TopologyBuild",
                scope =>
                {
                    topologyBuilder?.Build(extraction.Data);
                    scope.SetCounter("nodes", extraction.Data.Nodes.Count);
                    scope.SetCounter("edges", extraction.Data.Edges.Count);
                });

            RunStage(
                RefreshAnalysisStage.Rules,
                cancellationToken,
                "Refresh.RuleEvaluation",
                scope =>
                {
                    rulePack?.Evaluate(extraction.Data);
                    extraction.Data.CanvasGraph = CanvasGraphBuilder.Build(extraction.Data);
                    extraction.Data.TopologyProjection = TopologyProjectionBuilder.Build(extraction.Data);
                    scope.SetCounter("findings", extraction.Data.RuleResults.Count);
                    scope.SetCounter("warnings", extraction.Data.WarningCount);
                    scope.SetCounter("errors", extraction.Data.ErrorCount);
                });

            RunStage(
                RefreshAnalysisStage.SharedAnalysis,
                cancellationToken,
                "Refresh.SharedAnalysis",
                scope =>
                {
                    extraction.Data.Analysis = extraction.ReusableAnalysis == null
                        ? SystemAnalysisSnapshotBuilder.Build(
                            extraction.Data,
                            extraction.Assignments,
                            extraction.Configuration,
                            extraction.AnalysisKey)
                        : SystemAnalysisSnapshotBuilder.RebuildForRouting(
                            extraction.ReusableAnalysis,
                            extraction.Data,
                            extraction.Assignments,
                            extraction.Configuration,
                            extraction.AnalysisKey);
                    scope.SetCounter(
                        "capacitySlices",
                        extraction.Data.Analysis.CapacityByEntityId.Count);
                    scope.SetCounter(
                        "healthSlices",
                        extraction.Data.Analysis.HealthByScopeId.Count);
                    scope.SetCounter(
                        "overlays",
                        extraction.Data.Analysis.Overlays.Count);
                });

            cancellationToken.ThrowIfCancellationRequested();
            return new AnalysisResult(extraction, hydration.AssignmentCleanups);
        }

        private static void RunStage(
            RefreshAnalysisStage stage,
            CancellationToken cancellationToken,
            string performanceOperation,
            Action<PerformanceScope> action)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using (PerformanceScope scope = PerformanceTrace.Start(performanceOperation))
                    action(scope);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new RefreshAnalysisException(stage, ex);
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
    }
}
