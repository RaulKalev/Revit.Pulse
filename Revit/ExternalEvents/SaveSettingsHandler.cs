using System;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Pulse.Core.Coordination;
using Pulse.Core.Diagnostics;
using Pulse.Core.Settings;

namespace Pulse.Revit.ExternalEvents
{
    /// <summary>
    /// Persists immutable module-settings snapshots to the local JSON store.
    /// The newest pending revision wins while callbacks from superseded requests
    /// remain attached to the eventual save.
    /// </summary>
    public class SaveSettingsHandler : IExternalEventHandler
    {
        private readonly LatestSnapshotQueue _queue = new LatestSnapshotQueue();
        private Action _requestNext;

        internal void ConfigureRequestNext(Action requestNext)
        {
            _requestNext = requestNext;
        }

        internal void Enqueue(SnapshotSaveRequest request)
        {
            _queue.Enqueue(request);
        }

        internal void RejectPending(Exception exception)
        {
            SnapshotSaveRequest request = _queue.DrainLatest();
            if (request == null) return;
            InvokeErrors(request, exception);
        }

        public void Execute(UIApplication app)
        {
            SnapshotSaveRequest request = _queue.DrainLatest();
            if (request == null) return;

            PerformanceScope performance = PerformanceTrace.Start(
                null,
                "Config.ModuleSettings.Save");
            performance.SetCounter("revision", request.Revision);
            performance.SetCounter("completionCallbacks", request.CompletionCallbacks.Count);
            performance.SetCounter("errorCallbacks", request.ErrorCallbacks.Count);

            try
            {
                ModuleSettings settings = JsonConvert.DeserializeObject<ModuleSettings>(
                    request.SerializedSnapshot);
                if (settings == null)
                    throw new InvalidOperationException(
                        "The queued module-settings snapshot could not be restored.");

                DeviceConfigStore jsonStore = DeviceConfigService.Load();
                jsonStore.ModuleSettings[settings.ModuleId] = settings;
                DeviceConfigService.Save(jsonStore);

                foreach (Action callback in request.CompletionCallbacks)
                {
                    try { callback?.Invoke(); }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[Pulse] Settings callback failed: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                InvokeErrors(request, ex);
            }
            finally
            {
                performance.Dispose();
                if (_queue.HasPending)
                    _requestNext?.Invoke();
            }
        }

        private static void InvokeErrors(
            SnapshotSaveRequest request,
            Exception exception)
        {
            foreach (Action<Exception> callback in request.ErrorCallbacks)
            {
                try { callback?.Invoke(exception); }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[Pulse] Settings error callback failed: {ex.Message}");
                }
            }
        }

        public string GetName() => "Pulse: Save Settings";
    }
}
