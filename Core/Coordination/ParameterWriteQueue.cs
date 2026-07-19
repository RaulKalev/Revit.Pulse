using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse.Core.Coordination
{
    public sealed class ParameterWrite
    {
        public long ElementId { get; }
        public string ParameterName { get; }
        public string Value { get; }

        public ParameterWrite(long elementId, string parameterName, string value)
        {
            ElementId = elementId;
            ParameterName = parameterName ?? string.Empty;
            Value = value ?? string.Empty;
        }
    }

    public sealed class ParameterWriteRequest
    {
        public long Revision { get; }
        public string DocumentIdentity { get; }
        public IReadOnlyList<ParameterWrite> Writes { get; }
        public Action<int> OnCompleted { get; }
        public Action<Exception> OnError { get; }

        public ParameterWriteRequest(
            long revision,
            string documentIdentity,
            IEnumerable<ParameterWrite> writes,
            Action<int> onCompleted,
            Action<Exception> onError)
        {
            Revision = revision;
            DocumentIdentity = documentIdentity ?? string.Empty;
            Writes = (writes ?? Enumerable.Empty<ParameterWrite>()).ToArray();
            OnCompleted = onCompleted;
            OnError = onError;
        }
    }

    public sealed class ParameterWriteBatch
    {
        public IReadOnlyList<ParameterWriteRequest> Requests { get; }
        public IReadOnlyList<ParameterWrite> Writes { get; }

        internal ParameterWriteBatch(IReadOnlyList<ParameterWriteRequest> requests)
        {
            Requests = requests;
            var latest = new Dictionary<string, ParameterWrite>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            foreach (ParameterWriteRequest request in requests)
            {
                foreach (ParameterWrite write in request.Writes)
                {
                    string key = write.ElementId + "\u001f" + write.ParameterName;
                    if (!latest.ContainsKey(key))
                        order.Add(key);
                    latest[key] = write;
                }
            }
            Writes = order.Select(key => latest[key]).ToArray();
        }

        public ParameterWriteRequestPartition PartitionForDocument(string activeDocumentIdentity)
        {
            var matching = new List<ParameterWriteRequest>();
            var rejected = new List<ParameterWriteRequest>();
            foreach (ParameterWriteRequest request in Requests)
            {
                if (string.Equals(
                    request.DocumentIdentity,
                    activeDocumentIdentity ?? string.Empty,
                    StringComparison.Ordinal))
                {
                    matching.Add(request);
                }
                else
                {
                    rejected.Add(request);
                }
            }
            return new ParameterWriteRequestPartition(matching, rejected);
        }
    }

    public sealed class ParameterWriteRequestPartition
    {
        public IReadOnlyList<ParameterWriteRequest> Matching { get; }
        public IReadOnlyList<ParameterWriteRequest> Rejected { get; }

        internal ParameterWriteRequestPartition(
            IReadOnlyList<ParameterWriteRequest> matching,
            IReadOnlyList<ParameterWriteRequest> rejected)
        {
            Matching = matching;
            Rejected = rejected;
        }
    }

    /// <summary>FIFO request ownership with latest-value coalescing per element/parameter key.</summary>
    public sealed class ParameterWriteQueue
    {
        private readonly object _gate = new object();
        private readonly Queue<ParameterWriteRequest> _requests =
            new Queue<ParameterWriteRequest>();

        public bool HasPending
        {
            get { lock (_gate) return _requests.Count > 0; }
        }

        public void Enqueue(ParameterWriteRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            lock (_gate) _requests.Enqueue(request);
        }

        public ParameterWriteBatch Drain()
        {
            lock (_gate)
            {
                var requests = _requests.ToArray();
                _requests.Clear();
                return new ParameterWriteBatch(requests);
            }
        }
    }
}
