using System;
using System.Collections.Generic;

namespace Pulse.Core.Coordination
{
    public sealed class SnapshotSaveRequest
    {
        public long Revision { get; }
        public string DocumentIdentity { get; }
        public string SerializedSnapshot { get; }
        public IReadOnlyList<Action> CompletionCallbacks { get; }
        public IReadOnlyList<Action<Exception>> ErrorCallbacks { get; }

        public SnapshotSaveRequest(
            long revision,
            string documentIdentity,
            string serializedSnapshot,
            IEnumerable<Action> completionCallbacks = null,
            IEnumerable<Action<Exception>> errorCallbacks = null)
        {
            Revision = revision;
            DocumentIdentity = documentIdentity ?? string.Empty;
            SerializedSnapshot = serializedSnapshot ?? string.Empty;
            CompletionCallbacks = new List<Action>(completionCallbacks ?? Array.Empty<Action>());
            ErrorCallbacks = new List<Action<Exception>>(errorCallbacks ?? Array.Empty<Action<Exception>>());
        }
    }

    /// <summary>Keeps the newest snapshot while retaining callbacks from superseded requests.</summary>
    public sealed class LatestSnapshotQueue
    {
        private readonly object _gate = new object();
        private SnapshotSaveRequest _pending;

        public bool HasPending
        {
            get { lock (_gate) return _pending != null; }
        }

        public void Enqueue(SnapshotSaveRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            lock (_gate)
            {
                if (_pending == null || request.Revision >= _pending.Revision)
                {
                    var completed = new List<Action>();
                    var errors = new List<Action<Exception>>();
                    if (_pending != null)
                    {
                        completed.AddRange(_pending.CompletionCallbacks);
                        errors.AddRange(_pending.ErrorCallbacks);
                    }
                    completed.AddRange(request.CompletionCallbacks);
                    errors.AddRange(request.ErrorCallbacks);
                    _pending = new SnapshotSaveRequest(
                        request.Revision,
                        request.DocumentIdentity,
                        request.SerializedSnapshot,
                        completed,
                        errors);
                }
                else
                {
                    var completed = new List<Action>(_pending.CompletionCallbacks);
                    var errors = new List<Action<Exception>>(_pending.ErrorCallbacks);
                    completed.AddRange(request.CompletionCallbacks);
                    errors.AddRange(request.ErrorCallbacks);
                    _pending = new SnapshotSaveRequest(
                        _pending.Revision,
                        _pending.DocumentIdentity,
                        _pending.SerializedSnapshot,
                        completed,
                        errors);
                }
            }
        }

        public SnapshotSaveRequest DrainLatest()
        {
            lock (_gate)
            {
                SnapshotSaveRequest request = _pending;
                _pending = null;
                return request;
            }
        }
    }
}
