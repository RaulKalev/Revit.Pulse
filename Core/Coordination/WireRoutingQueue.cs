using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse.Core.Coordination
{
    public sealed class WireRoutingPoint
    {
        public double X { get; }
        public double Y { get; }
        public double Z { get; }

        public WireRoutingPoint(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }
    }

    public sealed class WireRoutingRequest
    {
        public long Revision { get; }
        public string DocumentIdentity { get; }
        public string LoopKey { get; }
        public IReadOnlyList<WireRoutingPoint> Waypoints { get; }
        public bool ClearOnly { get; }
        public Action<int> OnCompleted { get; }
        public Action<Exception> OnError { get; }

        public WireRoutingRequest(
            long revision,
            string documentIdentity,
            string loopKey,
            IEnumerable<WireRoutingPoint> waypoints,
            bool clearOnly,
            Action<int> onCompleted = null,
            Action<Exception> onError = null)
        {
            Revision = revision;
            DocumentIdentity = documentIdentity ?? string.Empty;
            LoopKey = loopKey ?? string.Empty;
            Waypoints = (waypoints ?? Enumerable.Empty<WireRoutingPoint>()).ToArray();
            ClearOnly = clearOnly;
            OnCompleted = onCompleted;
            OnError = onError;
        }
    }

    public sealed class WireRoutingBatch
    {
        public IReadOnlyList<WireRoutingRequest> Requests { get; }
        public IReadOnlyList<WireRoutingRequest> Operations { get; }

        internal WireRoutingBatch(IReadOnlyList<WireRoutingRequest> requests)
        {
            Requests = requests ?? new WireRoutingRequest[0];

            var latest = new Dictionary<string, WireRoutingRequest>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (WireRoutingRequest request in Requests)
            {
                if (!latest.ContainsKey(request.LoopKey))
                    order.Add(request.LoopKey);
                latest[request.LoopKey] = request;
            }

            Operations = order.Select(key => latest[key]).ToArray();
        }

        public WireRoutingRequestPartition PartitionForDocument(string activeDocumentIdentity)
        {
            var matching = new List<WireRoutingRequest>();
            var rejected = new List<WireRoutingRequest>();
            foreach (WireRoutingRequest request in Requests)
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

            return new WireRoutingRequestPartition(matching, rejected);
        }
    }

    public sealed class WireRoutingRequestPartition
    {
        public IReadOnlyList<WireRoutingRequest> Matching { get; }
        public IReadOnlyList<WireRoutingRequest> Rejected { get; }

        internal WireRoutingRequestPartition(
            IReadOnlyList<WireRoutingRequest> matching,
            IReadOnlyList<WireRoutingRequest> rejected)
        {
            Matching = matching;
            Rejected = rejected;
        }
    }

    /// <summary>
    /// Owns wire-routing work until Revit executes it. Requests retain FIFO callback
    /// ownership while repeated work for the same loop is reduced to the latest shape.
    /// </summary>
    public sealed class WireRoutingQueue
    {
        private readonly object _gate = new object();
        private readonly Queue<WireRoutingRequest> _requests =
            new Queue<WireRoutingRequest>();

        public bool HasPending
        {
            get { lock (_gate) return _requests.Count > 0; }
        }

        public void Enqueue(WireRoutingRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            lock (_gate) _requests.Enqueue(request);
        }

        public WireRoutingBatch Drain()
        {
            lock (_gate)
            {
                var requests = _requests.ToArray();
                _requests.Clear();
                return new WireRoutingBatch(requests);
            }
        }
    }
}
