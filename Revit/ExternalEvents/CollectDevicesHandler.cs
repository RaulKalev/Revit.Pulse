using System;
using Autodesk.Revit.UI;
using Pulse.Core.Diagnostics;
using Pulse.Core.Modules;
using Pulse.Core.Settings;
using Pulse.Core.Modules.Metrics;

namespace Pulse.Revit.ExternalEvents
{
    /// <summary>
    /// ExternalEvent handler that collects device data from the active Revit document.
    /// This is the main data refresh mechanism — triggered by the Refresh button in the UI.
    /// </summary>
    public class CollectDevicesHandler : IExternalEventHandler
    {
        /// <summary>The module collector to use.</summary>
        internal IModuleCollector Collector { get; set; }

        /// <summary>The module settings (categories + parameter mapping).</summary>
        internal ModuleSettings Settings { get; set; }

        /// <summary>Deduplicated parameter projection for this refresh.</summary>
        internal ParameterExtractionPlan ExtractionPlan { get; set; }

        /// <summary>Document captured when the immutable refresh request was accepted.</summary>
        internal string ExpectedDocumentIdentity { get; set; }

        /// <summary>Client revision copied into the detached extraction result.</summary>
        internal long RefreshRevision { get; set; }

        /// <summary>Read-only configuration captured before raising the external event.</summary>
        internal ConfigurationSnapshot Configuration { get; set; }

        /// <summary>Detached assignments captured before raising the external event.</summary>
        internal TopologyAssignmentsStore Assignments { get; set; }

        /// <summary>Revision tuple for the shared analysis snapshot.</summary>
        internal SystemAnalysisKey AnalysisKey { get; set; }
        internal SystemAnalysisSnapshot ReusableAnalysis { get; set; }

        /// <summary>
        /// Callback invoked on the UI thread after collection completes.
        /// Receives the populated ModuleData.
        /// </summary>
        internal Action<RevitExtractionResult> OnCompleted { get; set; }

        /// <summary>
        /// Callback invoked if collection fails.
        /// </summary>
        internal Action<Exception> OnError { get; set; }

        /// <summary>Performance correlation supplied by <see cref="Services.RefreshPipeline"/>.</summary>
        internal PerformanceSession PerformanceSession { get; set; }

        /// <summary>Measures time between ExternalEvent.Raise and handler execution.</summary>
        internal PerformanceScope ExternalEventWaitScope { get; set; } = PerformanceScope.Disabled;

        public void Execute(UIApplication app)
        {
            ExternalEventWaitScope.Dispose();

            using (PerformanceTrace.UseSession(PerformanceSession))
            try
            {
                var doc = app.ActiveUIDocument?.Document;
                if (doc == null)
                {
                    OnError?.Invoke(new InvalidOperationException("No active document."));
                    return;
                }

                if (!string.IsNullOrEmpty(ExpectedDocumentIdentity)
                    && !string.Equals(
                        ExpectedDocumentIdentity,
                        Services.RevitDocumentIdentity.From(doc),
                        StringComparison.Ordinal))
                {
                    OnError?.Invoke(new InvalidOperationException(
                        "The active Revit document changed before the refresh executed."));
                    return;
                }

                // Create the Revit collector context
                ParameterExtractionPlan extractionPlan = ExtractionPlan
                    ?? ParameterExtractionPlan.Create(Settings);
                var context = new Services.RevitCollectorService(
                    doc,
                    PerformanceSession,
                    extractionPlan);

                // Run the module collector
                ModuleData data;
                using (PerformanceScope scope = PerformanceTrace.Start("Refresh.RevitExtraction"))
                {
                    if (scope.IsEnabled)
                    {
                        scope.SetCounter("categories", Settings?.GetDistinctCategories()?.Count ?? 0);
                        scope.SetCounter("requestedParameters", extractionPlan.Count);
                    }
                    data = Collector.Collect(context, Settings);
                    context.WritePerformanceCounters(scope);
                }

                // Collect project levels for the diagram
                using (PerformanceScope scope = PerformanceTrace.Start("Refresh.LevelCollection"))
                {
                    var levels = context.GetLevels();
                    data.Levels.AddRange(levels);
                    scope.SetCounter("levels", levels.Count);
                }

                // Return only detached DTOs. Topology and rule work continues off-thread.
                OnCompleted?.Invoke(new RevitExtractionResult(
                    RefreshRevision,
                    data,
                    Configuration,
                    Assignments,
                    AnalysisKey,
                    ReusableAnalysis));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Pulse] CollectDevicesHandler error: {ex.Message}");
                OnError?.Invoke(ex);
            }
            finally
            {
                ExternalEventWaitScope = PerformanceScope.Disabled;
                PerformanceSession = null;
                ExtractionPlan = null;
                ExpectedDocumentIdentity = null;
                Configuration = null;
                Assignments = null;
                AnalysisKey = null;
                ReusableAnalysis = null;
            }
        }

        public string GetName() => "Pulse.CollectDevices";
    }
}
