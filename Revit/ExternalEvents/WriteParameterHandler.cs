using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Pulse.Core.Coordination;
using Pulse.Core.Diagnostics;
using Pulse.Revit.Services;

namespace Pulse.Revit.ExternalEvents
{
    /// <summary>
    /// ExternalEvent handler that writes a string value to a named parameter
    /// on a set of Revit elements. Used to stamp device-config assignments.
    /// </summary>
    public class WriteParameterHandler : IExternalEventHandler
    {
        private readonly ParameterWriteQueue _queue = new ParameterWriteQueue();
        private Action _requestNext;

        internal bool HasPending => _queue.HasPending;

        internal void ConfigureRequestNext(Action requestNext)
        {
            _requestNext = requestNext;
        }

        public void Enqueue(ParameterWriteRequest request)
        {
            _queue.Enqueue(request);
        }

        internal void RejectPending(Exception exception)
        {
            FailAll(_queue.Drain(), exception);
        }

        public void Execute(UIApplication app)
        {
            ParameterWriteBatch batch = _queue.Drain();
            if (batch.Requests.Count == 0)
                return;
            IReadOnlyList<ParameterWriteRequest> failureTargets = batch.Requests;
            PerformanceScope performance = PerformanceTrace.Start(
                null,
                "Storage.ParameterWrite.Batch");
            performance.SetCounter("requests", batch.Requests.Count);
            performance.SetCounter("coalescedWrites", batch.Writes.Count);

            try
            {
                var doc = app.ActiveUIDocument?.Document;
                if (doc == null)
                {
                    FailAll(batch, new InvalidOperationException("No active Revit document."));
                    return;
                }

                string activeIdentity = RevitDocumentIdentity.From(doc);
                ParameterWriteRequestPartition partition =
                    batch.PartitionForDocument(activeIdentity);
                performance.SetCounter("matchingRequests", partition.Matching.Count);
                performance.SetCounter("rejectedDocuments", partition.Rejected.Count);
                foreach (ParameterWriteRequest request in partition.Rejected)
                {
                    InvokeError(request, new InvalidOperationException(
                        "The active Revit document changed before the parameter write executed."));
                }

                if (partition.Matching.Count == 0)
                    return;

                failureTargets = partition.Matching;
                var matchingBatch = new ParameterWriteBatchForExecution(partition.Matching);
                performance.SetCounter("executedWrites", matchingBatch.Writes.Count);
                performance.SetCounter("transactions", 1);

                var successfulKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var tx = new Transaction(doc, "Pulse: Write Config Parameter"))
                {
                    tx.Start();

                    foreach (ParameterWrite write in matchingBatch.Writes)
                    {
                        var element = doc.GetElement(new ElementId(write.ElementId));
                        if (element == null) continue;

                        // Try instance parameter first, then the element type.
                        // We always try both because LookupParameter on an instance can
                        // return a type parameter that appears writable but whose Set()
                        // has no effect when called via the instance — the type element
                        // must be used directly for true type parameters.
                        if (TryWriteParam(element, write.ParameterName, write.Value))
                        {
                            successfulKeys.Add(GetKey(write));
                            continue;
                        }

                        var typeId = element.GetTypeId();
                        if (typeId == null || typeId == ElementId.InvalidElementId) continue;

                        var typeElem = doc.GetElement(typeId);
                        if (typeElem == null) continue;

                        if (TryWriteParam(typeElem, write.ParameterName, write.Value))
                            successfulKeys.Add(GetKey(write));
                    }

                    tx.Commit();
                }
                performance.SetCounter("successfulWrites", successfulKeys.Count);

                foreach (ParameterWriteRequest request in partition.Matching)
                {
                    int count = request.Writes
                        .Select(GetKey)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count(successfulKeys.Contains);
                    InvokeCompleted(request, count);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Pulse] WriteParameterHandler error: {ex.Message}");
                FailRequests(failureTargets, ex);
            }
            finally
            {
                performance.Dispose();
                if (_queue.HasPending)
                    _requestNext?.Invoke();
            }
        }

        public string GetName() => "Pulse.WriteParameter";

        /// <summary>
        /// Writes a string value to a parameter whose storage type is String, Double, or Integer.
        /// For Double/Integer the value string is parsed; an unparseable string writes 0.
        /// </summary>
        private static bool TryWriteParam(Element element, string paramName, string value)
        {
            var param = element.LookupParameter(paramName);
            if (param == null || param.IsReadOnly) return false;

            switch (param.StorageType)
            {
                case StorageType.String:
                    param.Set(value ?? string.Empty);
                    return true;

                case StorageType.Double:
                    double d = 0;
                    if (!string.IsNullOrWhiteSpace(value))
                        double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out d);
                    param.Set(d);
                    return true;

                case StorageType.Integer:
                    int i = 0;
                    if (!string.IsNullOrWhiteSpace(value))
                        int.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out i);
                    param.Set(i);
                    return true;

                default:
                    return false;
            }
        }

        private static string GetKey(ParameterWrite write)
        {
            return write.ElementId + "\u001f" + write.ParameterName;
        }

        private static void InvokeCompleted(ParameterWriteRequest request, int count)
        {
            try { request.OnCompleted?.Invoke(count); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Pulse] Parameter callback failed: {ex.Message}"); }
        }

        private static void InvokeError(ParameterWriteRequest request, Exception exception)
        {
            try { request.OnError?.Invoke(exception); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Pulse] Parameter error callback failed: {ex.Message}"); }
        }

        private static void FailAll(ParameterWriteBatch batch, Exception exception)
        {
            FailRequests(batch.Requests, exception);
        }

        private static void FailRequests(
            IEnumerable<ParameterWriteRequest> requests,
            Exception exception)
        {
            foreach (ParameterWriteRequest request in requests)
                InvokeError(request, exception);
        }

        private sealed class ParameterWriteBatchForExecution
        {
            public IReadOnlyList<ParameterWrite> Writes { get; }

            public ParameterWriteBatchForExecution(IReadOnlyList<ParameterWriteRequest> requests)
            {
                var latest = new Dictionary<string, ParameterWrite>(StringComparer.OrdinalIgnoreCase);
                var order = new List<string>();
                foreach (ParameterWriteRequest request in requests)
                {
                    foreach (ParameterWrite write in request.Writes)
                    {
                        string key = GetKey(write);
                        if (!latest.ContainsKey(key)) order.Add(key);
                        latest[key] = write;
                    }
                }
                Writes = order.Select(key => latest[key]).ToList();
            }
        }
    }
}
