using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Pulse.Core.Boq;
using Pulse.Core.Coordination;
using Pulse.Core.Logging;
using Pulse.Core.Modules;
using Pulse.Core.Settings;
using Pulse.Revit.ExternalEvents;
using Pulse.Revit.Storage;

namespace Pulse.Revit.Services
{
    /// <summary>
    /// Wraps <see cref="ExtensibleStorageService"/> with safe-read/write helpers
    /// and owns the ExternalEvent handlers that persist data to Revit ES.
    /// Extracted from MainViewModel so storage operations are centralised.
    ///
    /// Read operations can execute on the Revit API thread directly.
    /// Write operations must go through ExternalEvent handlers.
    /// </summary>
    public class StorageFacade
    {
        // Save-settings handler (writes to JSON file, not ES)
        private readonly SaveSettingsHandler _saveSettingsHandler;
        private readonly ExternalEvent _saveSettingsEvent;

        // Write-parameter handler
        private readonly WriteParameterHandler _writeParamHandler;
        private readonly ExternalEvent _writeParamEvent;

        // Save diagram visibility (writes to ES)
        private readonly SaveDiagramSettingsHandler _saveDiagramHandler;
        private readonly ExternalEvent _saveDiagramEvent;

        // Save topology assignments (writes to ES)
        private readonly SaveTopologyAssignmentsHandler _saveAssignmentsHandler;
        private readonly ExternalEvent _saveAssignmentsEvent;

        // Save BOQ settings (writes to ES)
        private readonly SaveBoqSettingsHandler _saveBoqSettingsHandler;
        private readonly ExternalEvent _saveBoqSettingsEvent;

        // Pick element from Revit viewport
        private readonly PickElementHandler _pickElementHandler;
        private readonly ExternalEvent _pickElementEvent;

        // Pick multiple elements from Revit viewport (SubCircuit device assignment)
        private readonly PickMultipleElementsHandler _pickMultipleHandler;
        private readonly ExternalEvent _pickMultipleEvent;

        // Draw wire routing visualisation (model lines)
        private readonly DrawWireRoutingHandler _drawWireHandler;
        private readonly ExternalEvent _drawWireEvent;

        // Fetch all parameter names for a Revit category (BOQ picker)
        private readonly FetchCategoryParametersHandler _fetchCategoryParamsHandler;
        private readonly ExternalEvent _fetchCategoryParamsEvent;

        // What the parameters of a category hold (parameters window)
        private readonly ScanParametersHandler _scanParametersHandler;
        private readonly ExternalEvent _scanParametersEvent;

        // Lighting: assign current selection to a DALI line
        private readonly AssignToLineHandler _assignToLineHandler;
        private readonly ExternalEvent _assignToLineEvent;

        // Lighting: interactive pick + assign to a DALI line
        private readonly InteractiveLightingAssignHandler _interactiveAssignHandler;
        private readonly ExternalEvent _interactiveAssignEvent;

        // Lighting: highlight elements belonging to a line in the active view
        private readonly HighlightLightingLineHandler _highlightLineHandler;
        private readonly ExternalEvent _highlightLineEvent;

        private readonly ILogger _logger;
        private readonly string _documentIdentity;
        private long _parameterWriteRevision;
        private long _settingsSaveRevision;
        private long _assignmentSaveRevision;
        private long _diagramSaveRevision;
        private long _boqSaveRevision;
        private long _wireRoutingRevision;
        private int _pickElementPending;
        private int _pickMultiplePending;
        private int _categoryScanPending;
        private int _parameterScanPending;
        private int _assignToLinePending;
        private int _interactiveAssignPending;

        public StorageFacade(ILogger logger = null)
            : this(null, logger)
        {
        }

        public StorageFacade(UIApplication uiApplication, ILogger logger = null)
        {
            _logger = logger ?? new DebugLogger("Pulse.Storage");
            _documentIdentity = RevitDocumentIdentity.From(
                uiApplication?.ActiveUIDocument?.Document);

            _saveSettingsHandler = new SaveSettingsHandler();
            _saveSettingsEvent = ExternalEvent.Create(_saveSettingsHandler);

            _writeParamHandler = new WriteParameterHandler();
            _writeParamEvent = ExternalEvent.Create(_writeParamHandler);

            _saveDiagramHandler = new SaveDiagramSettingsHandler();
            _saveDiagramEvent = ExternalEvent.Create(_saveDiagramHandler);

            _saveAssignmentsHandler = new SaveTopologyAssignmentsHandler();
            _saveAssignmentsEvent = ExternalEvent.Create(_saveAssignmentsHandler);

            _saveBoqSettingsHandler = new SaveBoqSettingsHandler();
            _saveBoqSettingsEvent = ExternalEvent.Create(_saveBoqSettingsHandler);

            _pickElementHandler = new PickElementHandler();
            _pickElementEvent = ExternalEvent.Create(_pickElementHandler);

            _pickMultipleHandler = new PickMultipleElementsHandler();
            _pickMultipleEvent   = ExternalEvent.Create(_pickMultipleHandler);

            _drawWireHandler = new DrawWireRoutingHandler();
            _drawWireEvent = ExternalEvent.Create(_drawWireHandler);

            _fetchCategoryParamsHandler = new FetchCategoryParametersHandler();
            _fetchCategoryParamsEvent   = ExternalEvent.Create(_fetchCategoryParamsHandler);

            _scanParametersHandler = new ScanParametersHandler();
            _scanParametersEvent   = ExternalEvent.Create(_scanParametersHandler);

            _assignToLineHandler = new AssignToLineHandler();
            _assignToLineEvent   = ExternalEvent.Create(_assignToLineHandler);

            _interactiveAssignHandler = new InteractiveLightingAssignHandler();
            _interactiveAssignEvent   = ExternalEvent.Create(_interactiveAssignHandler);

            _highlightLineHandler = new HighlightLightingLineHandler();
            _highlightLineEvent   = ExternalEvent.Create(_highlightLineHandler);

            _writeParamHandler.ConfigureRequestNext(() =>
            {
                if (!RaiseChecked(_writeParamEvent, "parameter write"))
                    _writeParamHandler.RejectPending(new InvalidOperationException(
                        "Revit rejected the queued parameter-write ExternalEvent request."));
            });
            _saveSettingsHandler.ConfigureRequestNext(() =>
            {
                if (!RaiseChecked(_saveSettingsEvent, "module settings save"))
                    _saveSettingsHandler.RejectPending(new InvalidOperationException(
                        "Revit rejected the queued module-settings ExternalEvent request."));
            });
            _saveAssignmentsHandler.ConfigureRequestNext(() =>
            {
                if (!RaiseChecked(_saveAssignmentsEvent, "assignment save"))
                    _saveAssignmentsHandler.RejectPending(new InvalidOperationException(
                        "Revit rejected the queued assignment-save ExternalEvent request."));
            });
            _saveDiagramHandler.ConfigureRequestNext(() =>
            {
                if (!RaiseChecked(_saveDiagramEvent, "diagram settings save"))
                    _saveDiagramHandler.RejectPending(new InvalidOperationException(
                        "Revit rejected the queued diagram-save ExternalEvent request."));
            });
            _saveBoqSettingsHandler.ConfigureRequestNext(() =>
            {
                if (!RaiseChecked(_saveBoqSettingsEvent, "BOQ settings save"))
                    _saveBoqSettingsHandler.RejectPending(new InvalidOperationException(
                        "Revit rejected the queued BOQ-save ExternalEvent request."));
            });
            _drawWireHandler.ConfigureRequestNext(() =>
            {
                if (!RaiseChecked(_drawWireEvent, "wire routing"))
                    _drawWireHandler.RejectPending(new InvalidOperationException(
                        "Revit rejected the queued wire-routing ExternalEvent request."));
            });
        }

        // ─── Read helpers (call from Revit API thread or construction) ───────

        /// <summary>
        /// Read all settings from a Revit document's Extensible Storage.
        /// Safe to call from the Revit API thread (e.g. during IExternalCommand.Execute).
        /// Returns null on any failure.
        /// </summary>
        public Dictionary<string, ModuleSettings> ReadSettings(Document doc)
        {
            if (doc == null) return null;
            try
            {
                return new ExtensibleStorageService(doc, _logger).ReadSettings();
            }
            catch (Exception ex)
            {
                _logger.Error("StorageFacade.ReadSettings failed.", ex);
                return null;
            }
        }

        /// <summary>
        /// Read diagram visibility settings from ES. Returns null on failure.
        /// </summary>
        public LevelVisibilitySettings ReadDiagramSettings(Document doc)
        {
            if (doc == null) return null;
            try
            {
                return new ExtensibleStorageService(doc, _logger).ReadDiagramSettings();
            }
            catch (Exception ex)
            {
                _logger.Error("StorageFacade.ReadDiagramSettings failed.", ex);
                return null;
            }
        }

        /// <summary>
        /// Read topology assignments from ES. Returns empty store on failure.
        /// </summary>
        public TopologyAssignmentsStore ReadTopologyAssignments(Document doc)
        {
            if (doc == null) return new TopologyAssignmentsStore();
            try
            {
                return new ExtensibleStorageService(doc, _logger).ReadTopologyAssignments();
            }
            catch (Exception ex)
            {
                _logger.Error("StorageFacade.ReadTopologyAssignments failed.", ex);
                return new TopologyAssignmentsStore();
            }
        }

        /// <summary>
        /// Read BOQ settings from ES. Returns null if not yet saved.
        /// Must be called from the Revit API thread.
        /// </summary>
        public BoqSettings ReadBoqSettings(Document doc)
        {
            if (doc == null) return null;
            try
            {
                return new ExtensibleStorageService(doc, _logger).ReadBoqSettings();
            }
            catch (Exception ex)
            {
                _logger.Error("StorageFacade.ReadBoqSettings failed.", ex);
                return null;
            }
        }

        /// <summary>
        /// Upgrade legacy Pulse ES entities while the caller is in a valid Revit
        /// API context. The migration is idempotent and preserves V1 entities.
        /// </summary>
        public bool MigrateStorageToV2(Document doc)
        {
            if (doc == null) return false;
            try
            {
                return new ExtensibleStorageService(doc, _logger).MigrateV1ToV2();
            }
            catch (Exception ex)
            {
                _logger.Error("StorageFacade.MigrateStorageToV2 failed.", ex);
                return false;
            }
        }

        // ─── Synchronous write helpers (call from the Revit API thread only) ────

        /// <summary>
        /// Synchronously write topology assignments to ES.
        /// Must only be called from the Revit API thread (e.g. inside IExternalCommand.Execute).
        /// Used to flush in-memory state before a new MainViewModel reads it back.
        /// </summary>
        public void SyncWriteTopologyAssignments(Document doc, TopologyAssignmentsStore store)
        {
            if (doc == null || store == null) return;
            try { new ExtensibleStorageService(doc, _logger).WriteTopologyAssignments(store); }
            catch (Exception ex) { _logger.Error("SyncWriteTopologyAssignments failed.", ex); }
        }

        /// <summary>
        /// Synchronously write diagram visibility settings to ES.
        /// Must only be called from the Revit API thread (e.g. inside IExternalCommand.Execute).
        /// </summary>
        public void SyncWriteDiagramSettings(Document doc, LevelVisibilitySettings settings)
        {
            if (doc == null || settings == null) return;
            try { new ExtensibleStorageService(doc, _logger).WriteDiagramSettings(settings); }
            catch (Exception ex) { _logger.Error("SyncWriteDiagramSettings failed.", ex); }
        }

        // ─── Write helpers (raise ExternalEvents) ───────────────────────────

        /// <summary>
        /// Save module settings to the JSON file (device-config.json).
        /// Runs on the Revit thread via ExternalEvent.
        /// </summary>
        public void SaveSettings(ModuleSettings settings, Action onSaved = null, Action<Exception> onError = null)
        {
            if (settings == null) return;
            _saveSettingsHandler.Enqueue(new SnapshotSaveRequest(
                Interlocked.Increment(ref _settingsSaveRevision),
                _documentIdentity,
                JsonConvert.SerializeObject(settings, Formatting.None),
                onSaved == null ? null : new[] { onSaved },
                onError == null ? null : new[] { onError }));
            if (!RaiseChecked(_saveSettingsEvent, "module settings save"))
                _saveSettingsHandler.RejectPending(new InvalidOperationException(
                    "Revit rejected the module-settings ExternalEvent request."));
        }

        /// <summary>
        /// Write parameter values to Revit elements via transaction.
        /// </summary>
        public void WriteParameters(
            List<(long ElementId, string ParameterName, string Value)> writes,
            Action<int> onCompleted = null,
            Action<Exception> onError = null)
        {
            long revision = Interlocked.Increment(ref _parameterWriteRevision);
            var request = new ParameterWriteRequest(
                revision,
                _documentIdentity,
                (writes ?? new List<(long ElementId, string ParameterName, string Value)>())
                    .Select(write => new ParameterWrite(
                        write.ElementId,
                        write.ParameterName,
                        write.Value)),
                onCompleted,
                onError);
            _writeParamHandler.Enqueue(request);
            if (!RaiseChecked(_writeParamEvent, "parameter write"))
                _writeParamHandler.RejectPending(new InvalidOperationException(
                    "Revit rejected the parameter-write ExternalEvent request."));
        }

        /// <summary>
        /// Save diagram visibility settings to ES.
        /// </summary>
        public void SaveDiagramSettings(
            LevelVisibilitySettings settings,
            Action onSaved = null,
            Action<Exception> onError = null)
        {
            if (settings == null) return;
            EnqueueSnapshot(
                _saveDiagramHandler,
                _saveDiagramEvent,
                Interlocked.Increment(ref _diagramSaveRevision),
                settings,
                "diagram settings save",
                onSaved,
                onError);
        }

        /// <summary>
        /// Save topology assignments to ES.
        /// </summary>
        public void SaveTopologyAssignments(
            TopologyAssignmentsStore store,
            Action onSaved = null,
            Action<Exception> onError = null)
        {
            if (store == null) return;
            EnqueueSnapshot(
                _saveAssignmentsHandler,
                _saveAssignmentsEvent,
                Interlocked.Increment(ref _assignmentSaveRevision),
                store,
                "assignment save",
                onSaved,
                onError);
        }

        /// <summary>
        /// Save BOQ settings to ES via ExternalEvent (safe to call from WPF thread).
        /// </summary>
        public void SaveBoqSettings(BoqSettings settings, Action onSaved = null, Action<Exception> onError = null)
        {
            if (settings == null) return;
            EnqueueSnapshot(
                _saveBoqSettingsHandler,
                _saveBoqSettingsEvent,
                Interlocked.Increment(ref _boqSaveRevision),
                settings,
                "BOQ settings save",
                onSaved,
                onError);
        }

        private void EnqueueSnapshot<T>(
            QueuedSnapshotSaveHandler<T> handler,
            ExternalEvent externalEvent,
            long revision,
            T snapshot,
            string operation,
            Action onSaved,
            Action<Exception> onError)
            where T : class
        {
            string serialized = JsonConvert.SerializeObject(snapshot, Formatting.None);
            handler.Enqueue(new SnapshotSaveRequest(
                revision,
                _documentIdentity,
                serialized,
                onSaved == null ? null : new[] { onSaved },
                onError == null ? null : new[] { onError }));
            if (!RaiseChecked(externalEvent, operation))
                handler.RejectPending(new InvalidOperationException(
                    "Revit rejected the " + operation + " ExternalEvent request."));
        }

        private bool RaiseChecked(ExternalEvent externalEvent, string operation)
        {
            try
            {
                ExternalEventRequest result = externalEvent.Raise();
                if (result == ExternalEventRequest.Accepted)
                    return true;
                if (result == ExternalEventRequest.Pending)
                {
                    _logger.Info($"ExternalEvent '{operation}' is already pending; queued work will be drained.");
                    return true;
                }

                _logger.Error($"ExternalEvent '{operation}' was rejected: {result}.");
                return false;
            }
            catch (Exception ex)
            {
                _logger.Error($"ExternalEvent '{operation}' raise failed.", ex);
                return false;
            }
        }

        /// <summary>
        /// Lets the user pick a single element in the Revit viewport.
        /// Minimise the plugin window before calling; restore it in the callbacks.
        /// </summary>
        public void PickElement(
            string prompt,
            Action<long> onPicked,
            Action onCancelled = null,
            Action<Exception> onError = null)
        {
            if (!TryBeginInteraction(ref _pickElementPending, onError, "element pick"))
                return;
            _pickElementHandler.PromptMessage = prompt ?? "Select an element";
            _pickElementHandler.OnPicked = elementId =>
            {
                EndInteraction(ref _pickElementPending);
                onPicked?.Invoke(elementId);
            };
            _pickElementHandler.OnCancelled = () =>
            {
                EndInteraction(ref _pickElementPending);
                onCancelled?.Invoke();
            };
            _pickElementHandler.OnError = exception =>
            {
                EndInteraction(ref _pickElementPending);
                onError?.Invoke(exception);
            };
            if (!RaiseChecked(_pickElementEvent, "single-element pick"))
            {
                EndInteraction(ref _pickElementPending);
                onError?.Invoke(new InvalidOperationException(
                    "Revit rejected the element-pick ExternalEvent request."));
            }
        }
        /// <summary>
        /// Lets the user pick multiple elements in the Revit viewport (multi-select session).
        /// Minimise the plugin window before calling; restore it in the callbacks.
        /// </summary>
        public void PickMultipleElements(
            string prompt,
            Action<System.Collections.Generic.List<long>> onPicked,
            Action onCancelled = null,
            Action<Exception> onError = null)
        {
            if (!TryBeginInteraction(ref _pickMultiplePending, onError, "multi-element pick"))
                return;
            _pickMultipleHandler.PromptMessage = prompt ?? "Select elements (finish to confirm)";
            _pickMultipleHandler.OnPicked = elementIds =>
            {
                EndInteraction(ref _pickMultiplePending);
                onPicked?.Invoke(elementIds);
            };
            _pickMultipleHandler.OnCancelled = () =>
            {
                EndInteraction(ref _pickMultiplePending);
                onCancelled?.Invoke();
            };
            _pickMultipleHandler.OnError = exception =>
            {
                EndInteraction(ref _pickMultiplePending);
                onError?.Invoke(exception);
            };
            if (!RaiseChecked(_pickMultipleEvent, "multiple-element pick"))
            {
                EndInteraction(ref _pickMultiplePending);
                onError?.Invoke(new InvalidOperationException(
                    "Revit rejected the multi-pick ExternalEvent request."));
            }
        }

        /// <summary>
        /// Draw (or clear) Manhattan-routed model lines for a single loop.
        /// </summary>
        public void DrawWireRouting(
            string loopKey,
            List<(double X, double Y, double Z)> waypoints,
            bool clearOnly = false,
            Action<int> onCompleted = null,
            Action<Exception> onError = null)
        {
            var request = new WireRoutingRequest(
                Interlocked.Increment(ref _wireRoutingRevision),
                _documentIdentity,
                loopKey,
                (waypoints ?? new List<(double X, double Y, double Z)>())
                    .Select(point => new WireRoutingPoint(point.X, point.Y, point.Z)),
                clearOnly,
                onCompleted,
                onError);
            _drawWireHandler.Enqueue(request);
            if (!RaiseChecked(_drawWireEvent, "wire routing"))
                _drawWireHandler.RejectPending(new InvalidOperationException(
                    "Revit rejected the wire-routing ExternalEvent request."));
        }

        /// <summary>
        /// Scan the specified Revit category and return all unique parameter names found.
        /// Callbacks are marshalled back to the WPF dispatcher with BeginInvoke.
        /// </summary>
        public void FetchCategoryParameters(
            string categoryName,
            Action<IReadOnlyList<string>> onCompleted,
            Action<Exception> onError = null)
        {
            if (!TryBeginInteraction(ref _categoryScanPending, onError, "category parameter scan"))
                return;
            _fetchCategoryParamsHandler.CategoryName = categoryName;
            _fetchCategoryParamsHandler.OnCompleted = names =>
            {
                EndInteraction(ref _categoryScanPending);
                onCompleted?.Invoke(names);
            };
            _fetchCategoryParamsHandler.OnError = exception =>
            {
                EndInteraction(ref _categoryScanPending);
                onError?.Invoke(exception);
            };
            if (!RaiseChecked(_fetchCategoryParamsEvent, "category parameter scan"))
            {
                EndInteraction(ref _categoryScanPending);
                onError?.Invoke(new InvalidOperationException(
                    "Revit rejected the parameter-scan ExternalEvent request."));
            }
        }

        /// <summary>
        /// Reads which parameters the elements of a category have and what is in them. Changes nothing in the model.
        /// The callbacks come on the UI thread.
        /// </summary>
        public void ScanParameters(
            string categoryName,
            Action<Pulse.Core.Modules.Setup.ParameterScan> onCompleted,
            Action<Exception> onError = null)
        {
            if (!TryBeginInteraction(ref _parameterScanPending, onError, "parameter scan"))
                return;
            _scanParametersHandler.CategoryName = categoryName;
            _scanParametersHandler.OnCompleted = scan =>
            {
                EndInteraction(ref _parameterScanPending);
                onCompleted?.Invoke(scan);
            };
            _scanParametersHandler.OnError = exception =>
            {
                EndInteraction(ref _parameterScanPending);
                onError?.Invoke(exception);
            };
            if (!RaiseChecked(_scanParametersEvent, "parameter scan"))
            {
                EndInteraction(ref _parameterScanPending);
                onError?.Invoke(new InvalidOperationException("Revit rejected the parameter scan."));
            }
        }

        // ─── Lighting write-back helpers ───────────────────────────────────

        /// <summary>
        /// Assigns the current Revit selection to a DALI line.
        /// Writes Line + Controller instance parameters to every selected element.
        /// </summary>
        public void RaiseAssignToLine(
            string controllerName,
            string lineName,
            string lineParamName,
            string controllerParamName,
            Action<Pulse.Modules.Lighting.AssignLineFeedback> onComplete = null)
        {
            if (!TryBeginLightingInteraction(
                ref _assignToLinePending,
                onComplete,
                "lighting line assignment"))
            {
                return;
            }
            _assignToLineHandler.ControllerName     = controllerName;
            _assignToLineHandler.LineName           = lineName;
            _assignToLineHandler.LineParamName      = lineParamName;
            _assignToLineHandler.ControllerParamName = controllerParamName;
            _assignToLineHandler.OnComplete = feedback =>
            {
                EndInteraction(ref _assignToLinePending);
                onComplete?.Invoke(feedback);
            };
            if (!RaiseChecked(_assignToLineEvent, "lighting line assignment"))
            {
                EndInteraction(ref _assignToLinePending);
                onComplete?.Invoke(CreateFailureFeedback(
                    "Revit rejected the lighting line assignment request."));
            }
        }

        /// <summary>
        /// Opens an interactive Revit pick session; writes Line + Controller params after the user picks.
        /// </summary>
        public void RaiseInteractiveLightingAssign(
            string controllerName,
            string lineName,
            string lineParamName,
            string controllerParamName,
            string promptMessage = null,
            Action<Pulse.Modules.Lighting.AssignLineFeedback> onComplete = null)
        {
            if (!TryBeginLightingInteraction(
                ref _interactiveAssignPending,
                onComplete,
                "interactive lighting assignment"))
            {
                return;
            }
            _interactiveAssignHandler.ControllerName      = controllerName;
            _interactiveAssignHandler.LineName            = lineName;
            _interactiveAssignHandler.LineParamName       = lineParamName;
            _interactiveAssignHandler.ControllerParamName = controllerParamName;
            if (!string.IsNullOrEmpty(promptMessage))
                _interactiveAssignHandler.PromptMessage   = promptMessage;
            _interactiveAssignHandler.OnComplete = feedback =>
            {
                EndInteraction(ref _interactiveAssignPending);
                onComplete?.Invoke(feedback);
            };
            if (!RaiseChecked(_interactiveAssignEvent, "interactive lighting assignment"))
            {
                EndInteraction(ref _interactiveAssignPending);
                onComplete?.Invoke(CreateFailureFeedback(
                    "Revit rejected the interactive lighting assignment request."));
            }
        }

        /// <summary>
        /// Highlights all devices on the specified DALI line in the active view.
        /// </summary>
        public void RaiseHighlightLightingLine(
            string controllerName,
            string lineName,
            string lineParamName,
            string controllerParamName,
            string colorHex = null)
        {
            _highlightLineHandler.ControllerName      = controllerName;
            _highlightLineHandler.LineName            = lineName;
            _highlightLineHandler.LineParamName       = lineParamName;
            _highlightLineHandler.ControllerParamName = controllerParamName;
            if (!string.IsNullOrEmpty(colorHex))
                _highlightLineHandler.ColorHex        = colorHex;
            RaiseChecked(_highlightLineEvent, "lighting line highlight");
        }

        private bool TryBeginInteraction(
            ref int pending,
            Action<Exception> onError,
            string operation)
        {
            if (Interlocked.CompareExchange(ref pending, 1, 0) == 0)
                return true;

            var exception = new InvalidOperationException(
                "A " + operation + " request is already pending.");
            _logger.Info(exception.Message);
            onError?.Invoke(exception);
            return false;
        }

        private bool TryBeginLightingInteraction(
            ref int pending,
            Action<Pulse.Modules.Lighting.AssignLineFeedback> onComplete,
            string operation)
        {
            if (Interlocked.CompareExchange(ref pending, 1, 0) == 0)
                return true;

            string message = "A " + operation + " request is already pending.";
            _logger.Info(message);
            onComplete?.Invoke(CreateFailureFeedback(message));
            return false;
        }

        private static void EndInteraction(ref int pending)
        {
            Interlocked.Exchange(ref pending, 0);
        }

        private static Pulse.Modules.Lighting.AssignLineFeedback CreateFailureFeedback(
            string message)
        {
            return new Pulse.Modules.Lighting.AssignLineFeedback
            {
                Success = false,
                Message = message
            };
        }
    }
}
