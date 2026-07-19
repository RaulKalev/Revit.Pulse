using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Pulse.Core.Coordination;
using Pulse.Core.Diagnostics;
using Pulse.Revit.Services;

namespace Pulse.Revit.ExternalEvents
{
    public abstract class QueuedSnapshotSaveHandler<T> : IExternalEventHandler
        where T : class
    {
        private readonly LatestSnapshotQueue _queue = new LatestSnapshotQueue();
        private Action _requestNext;

        internal bool HasPending => _queue.HasPending;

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
            if (request == null)
                return;

            foreach (Action<Exception> callback in request.ErrorCallbacks)
            {
                try { callback?.Invoke(exception); }
                catch { }
            }
        }

        public void Execute(UIApplication app)
        {
            SnapshotSaveRequest request = _queue.DrainLatest();
            if (request == null)
                return;
            PerformanceScope performance = PerformanceTrace.Start(null, OperationName);
            performance.SetCounter("revision", request.Revision);
            performance.SetCounter("completionCallbacks", request.CompletionCallbacks.Count);
            performance.SetCounter("errorCallbacks", request.ErrorCallbacks.Count);

            try
            {
                Document document = app.ActiveUIDocument?.Document;
                if (document == null)
                    throw new InvalidOperationException("No active Revit document.");

                if (!string.Equals(
                    request.DocumentIdentity,
                    RevitDocumentIdentity.From(document),
                    StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "The active Revit document changed before the save executed.");
                }

                T snapshot = JsonConvert.DeserializeObject<T>(request.SerializedSnapshot);
                if (snapshot == null)
                    throw new InvalidOperationException("The queued save snapshot could not be restored.");

                Write(document, snapshot);
                performance.SetCounter("transactions", 1);
                foreach (Action callback in request.CompletionCallbacks)
                {
                    try { callback?.Invoke(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Pulse] Save callback failed: {ex.Message}"); }
                }
            }
            catch (Exception ex)
            {
                foreach (Action<Exception> callback in request.ErrorCallbacks)
                {
                    try { callback?.Invoke(ex); }
                    catch (Exception callbackError)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[Pulse] Save error callback failed: {callbackError.Message}");
                    }
                }
            }
            finally
            {
                performance.Dispose();
                if (_queue.HasPending)
                    _requestNext?.Invoke();
            }
        }

        protected abstract string OperationName { get; }
        protected abstract void Write(Document document, T snapshot);

        public abstract string GetName();
    }
}
