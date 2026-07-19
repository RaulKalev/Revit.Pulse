using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using Pulse.Core.Diagnostics;
using Pulse.Core.Modules;
using Pulse.Core.Settings;
using Pulse.Core.Modules.Metrics;
using Pulse.Revit.ExternalEvents;

namespace Pulse.Revit.Services
{
    /// <summary>
    /// Runs refreshes as a short Revit extraction followed by cancellable Revit-free analysis.
    /// Each request publishes exactly one complete UI snapshot, error, or cancellation callback.
    /// </summary>
    public sealed class RefreshPipeline
    {
        private readonly CollectDevicesHandler _handler;
        private readonly ExternalEvent _event;
        private readonly Dispatcher _dispatcher;
        private readonly object _gate = new object();
        private readonly Queue<RefreshPipelineRequest> _pending =
            new Queue<RefreshPipelineRequest>();
        private readonly string _documentIdentity;
        private RefreshPipelineRequest _active;
        private long _nextRequestId;

        public RefreshPipeline(UIApplication uiApplication = null)
        {
            _handler = new CollectDevicesHandler();
            _event = ExternalEvent.Create(_handler);
            _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
            _documentIdentity = RevitDocumentIdentity.From(
                uiApplication?.ActiveUIDocument?.Document);
            _handler.OnCompleted = OnHandlerCompleted;
            _handler.OnError = OnHandlerError;
        }

        public void Execute(
            long refreshRevision,
            IModuleDefinition module,
            ModuleSettings settings,
            ConfigurationSnapshot configuration,
            TopologyAssignmentsStore assignments,
            Action<UiRefreshSnapshot> onCompleted,
            Action<Exception> onError,
            Action onCancelled,
            ParameterExtractionPlan extractionPlan = null,
            bool coordinated = true,
            long assignmentRevision = 0,
            long routingRevision = 0,
            SystemAnalysisSnapshot reusableAnalysis = null)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            if (configuration == null) throw new ArgumentNullException(nameof(configuration));
            if (assignments == null) throw new ArgumentNullException(nameof(assignments));

            IProvidesDataHydration hydrationProvider = module as IProvidesDataHydration;
            var request = new RefreshPipelineRequest(
                Interlocked.Increment(ref _nextRequestId),
                refreshRevision,
                module.ModuleId,
                module.CreateCollector(),
                hydrationProvider?.CreateDataHydrator(),
                module.CreateTopologyBuilder(),
                module.CreateRulePack(),
                settings?.Clone(),
                extractionPlan ?? ParameterExtractionPlan.Create(settings),
                configuration,
                assignments.Clone(),
                new SystemAnalysisKey(
                    refreshRevision,
                    assignmentRevision,
                    configuration.Revision,
                    routingRevision),
                reusableAnalysis,
                _documentIdentity,
                coordinated,
                onCompleted,
                onError,
                onCancelled);

            bool startNow;
            lock (_gate)
            {
                startNow = _active == null;
                if (startNow)
                    _active = request;
                else
                    _pending.Enqueue(request);
            }

            if (startNow) Start(request);
        }

        /// <summary>
        /// Cancels the active coordinated analysis when a newer collection request supersedes it.
        /// Revit extraction itself is allowed to finish because Revit API calls cannot be cancelled.
        /// </summary>
        public bool CancelActiveCoordinated()
        {
            lock (_gate)
            {
                if (_active == null || !_active.Coordinated) return false;
                _active.Cancellation.Cancel();
                return true;
            }
        }

        private void Start(RefreshPipelineRequest request)
        {
            request.PerformanceSession = PerformanceTrace.StartSession(request.ModuleId);
            request.TotalRefreshScope = PerformanceTrace.Start(
                request.PerformanceSession,
                "Refresh.Total");

            _handler.Collector = request.Collector;
            _handler.Settings = request.Settings;
            _handler.ExtractionPlan = request.ExtractionPlan;
            _handler.ExpectedDocumentIdentity = request.DocumentIdentity;
            _handler.RefreshRevision = request.RefreshRevision;
            _handler.Configuration = request.Configuration;
            _handler.Assignments = request.Assignments;
            _handler.AnalysisKey = request.AnalysisKey;
            _handler.ReusableAnalysis = request.ReusableAnalysis;
            _handler.PerformanceSession = request.PerformanceSession;
            _handler.ExternalEventWaitScope = PerformanceTrace.Start(
                request.PerformanceSession,
                "Refresh.ExternalEventWait");

            try
            {
                ExternalEventRequest result;
                using (PerformanceScope raise = PerformanceTrace.Start(
                    request.PerformanceSession,
                    "Refresh.ExternalEventRaise"))
                {
                    result = _event.Raise();
                    raise.SetCounter("result", (long)result);
                }

                if (result != ExternalEventRequest.Accepted
                    && result != ExternalEventRequest.Pending)
                {
                    RejectActive(request, new InvalidOperationException(
                        "Revit rejected the refresh ExternalEvent request: " + result + "."));
                }
            }
            catch (Exception ex)
            {
                RejectActive(request, ex);
            }
        }

        private void OnHandlerCompleted(RevitExtractionResult extraction)
        {
            RefreshPipelineRequest request = GetActive();
            if (request == null) return;

            Task.Run(
                    () => Analyze(request, extraction),
                    request.Cancellation.Token)
                .ContinueWith(
                    task => OnAnalysisCompleted(request, task),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
        }

        private AnalysisResult Analyze(
            RefreshPipelineRequest request,
            RevitExtractionResult extraction)
        {
            using (PerformanceTrace.UseSession(request.PerformanceSession))
            using (PerformanceScope scope = PerformanceTrace.Start("Refresh.WorkerAnalysis"))
            {
                AnalysisResult result = RefreshAnalysisRunner.Run(
                    extraction,
                    request.Hydrator,
                    request.TopologyBuilder,
                    request.RulePack,
                    request.Cancellation.Token);
                scope.SetCounter("nodes", result.Extraction.Data.Nodes.Count);
                scope.SetCounter("edges", result.Extraction.Data.Edges.Count);
                return result;
            }
        }

        private void OnAnalysisCompleted(
            RefreshPipelineRequest request,
            Task<AnalysisResult> task)
        {
            if (task.IsCanceled || request.Cancellation.IsCancellationRequested)
            {
                CompleteOnDispatcher(request, null, null, true);
                return;
            }

            if (task.IsFaulted)
            {
                Exception exception = task.Exception?.GetBaseException()
                    ?? new InvalidOperationException("Refresh analysis failed.");
                if (exception is OperationCanceledException)
                    CompleteOnDispatcher(request, null, null, true);
                else
                    CompleteOnDispatcher(request, null, exception, false);
                return;
            }

            CompleteOnDispatcher(
                request,
                new UiRefreshSnapshot(task.Result),
                null,
                false);
        }

        private void OnHandlerError(Exception exception)
        {
            RefreshPipelineRequest request = GetActive();
            if (request != null)
                CompleteOnDispatcher(request, null, exception, false);
        }

        private void RejectActive(RefreshPipelineRequest request, Exception exception)
        {
            _handler.ExternalEventWaitScope.Dispose();
            _handler.ExternalEventWaitScope = PerformanceScope.Disabled;
            CompleteOnDispatcher(request, null, exception, false);
        }

        private void CompleteOnDispatcher(
            RefreshPipelineRequest request,
            UiRefreshSnapshot snapshot,
            Exception exception,
            bool cancelled)
        {
            _dispatcher.BeginInvoke((Action)(() =>
            {
                if (!TakeActive(request)) return;

                try
                {
                    if (cancelled)
                        request.OnCancelled?.Invoke();
                    else if (exception != null)
                        request.OnError?.Invoke(exception);
                    else
                        request.OnCompleted?.Invoke(snapshot);
                }
                finally
                {
                    request.TotalRefreshScope.Dispose();
                    request.Cancellation.Dispose();
                    StartPending();
                }
            }));
        }

        private RefreshPipelineRequest GetActive()
        {
            lock (_gate) return _active;
        }

        private bool TakeActive(RefreshPipelineRequest expected)
        {
            lock (_gate)
            {
                if (_active == null || _active.RequestId != expected.RequestId)
                    return false;
                _active = null;
                return true;
            }
        }

        private void StartPending()
        {
            RefreshPipelineRequest next;
            lock (_gate)
            {
                if (_active != null || _pending.Count == 0) return;
                next = _pending.Dequeue();
                _active = next;
            }
            Start(next);
        }

        private sealed class RefreshPipelineRequest
        {
            public long RequestId { get; }
            public long RefreshRevision { get; }
            public string ModuleId { get; }
            public IModuleCollector Collector { get; }
            public IModuleDataHydrator Hydrator { get; }
            public ITopologyBuilder TopologyBuilder { get; }
            public IRulePack RulePack { get; }
            public ModuleSettings Settings { get; }
            public ParameterExtractionPlan ExtractionPlan { get; }
            public ConfigurationSnapshot Configuration { get; }
            public TopologyAssignmentsStore Assignments { get; }
            public SystemAnalysisKey AnalysisKey { get; }
            public SystemAnalysisSnapshot ReusableAnalysis { get; }
            public string DocumentIdentity { get; }
            public bool Coordinated { get; }
            public Action<UiRefreshSnapshot> OnCompleted { get; }
            public Action<Exception> OnError { get; }
            public Action OnCancelled { get; }
            public CancellationTokenSource Cancellation { get; }
            public PerformanceSession PerformanceSession { get; set; }
            public PerformanceScope TotalRefreshScope { get; set; }

            public RefreshPipelineRequest(
                long requestId,
                long refreshRevision,
                string moduleId,
                IModuleCollector collector,
                IModuleDataHydrator hydrator,
                ITopologyBuilder topologyBuilder,
                IRulePack rulePack,
                ModuleSettings settings,
                ParameterExtractionPlan extractionPlan,
                ConfigurationSnapshot configuration,
                TopologyAssignmentsStore assignments,
                SystemAnalysisKey analysisKey,
                SystemAnalysisSnapshot reusableAnalysis,
                string documentIdentity,
                bool coordinated,
                Action<UiRefreshSnapshot> onCompleted,
                Action<Exception> onError,
                Action onCancelled)
            {
                RequestId = requestId;
                RefreshRevision = refreshRevision;
                ModuleId = moduleId ?? string.Empty;
                Collector = collector;
                Hydrator = hydrator;
                TopologyBuilder = topologyBuilder;
                RulePack = rulePack;
                Settings = settings;
                ExtractionPlan = extractionPlan;
                Configuration = configuration;
                Assignments = assignments;
                AnalysisKey = analysisKey;
                ReusableAnalysis = reusableAnalysis;
                DocumentIdentity = documentIdentity ?? string.Empty;
                Coordinated = coordinated;
                OnCompleted = onCompleted;
                OnError = onError;
                OnCancelled = onCancelled;
                Cancellation = new CancellationTokenSource();
                TotalRefreshScope = PerformanceScope.Disabled;
            }
        }
    }
}
