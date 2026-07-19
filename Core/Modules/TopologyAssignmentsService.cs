using System;
using Pulse.Core.Coordination;
using Pulse.Core.Settings;

namespace Pulse.Core.Modules
{
    /// <summary>
    /// Owns the in-memory <see cref="TopologyAssignmentsStore"/> lifecycle:
    ///   - initial load from Extensible Storage
    ///   - provides the current store for consumers (Topology, Diagram, Inspector)
    ///   - persists via a supplied save callback (StorageFacade.SaveTopologyAssignments)
    ///
    /// SubCircuit CRUD has been extracted to <c>FireAlarmSubCircuitService</c>
    /// (Modules/FireAlarm) so that Core carries no dependency on FA-specific types.
    /// </summary>
    public sealed class TopologyAssignmentsService
    {
        private TopologyAssignmentsStore _store;
        private readonly object _saveGate = new object();
        private readonly IActionScheduler _scheduler;
        private readonly TimeSpan _saveDebounce;
        private TopologyAssignmentsStore _pendingSnapshot;
        private long _latestRevision;
        private long _enqueuedRevision;
        private long _persistedRevision;

        /// <summary>Current in-memory assignments (never null).</summary>
        public TopologyAssignmentsStore Store => _store;

        /// <summary>
        /// Callback used to persist the current store asynchronously to
        /// Revit Extensible Storage via <c>StorageFacade.SaveTopologyAssignments</c>.
        /// Set once during MainViewModel construction.
        /// </summary>
        public Action<TopologyAssignmentsStore, Action, Action<Exception>> SaveRequested { get; set; }

        public long LatestRevision
        {
            get { lock (_saveGate) return _latestRevision; }
        }

        public long PersistedRevision
        {
            get { lock (_saveGate) return _persistedRevision; }
        }

        public TopologyAssignmentsService(
            IActionScheduler scheduler = null,
            TimeSpan? saveDebounce = null)
        {
            _store = new TopologyAssignmentsStore();
            _scheduler = scheduler ?? new ThreadPoolActionScheduler();
            _saveDebounce = saveDebounce ?? TimeSpan.FromMilliseconds(350);
        }

        /// <summary>
        /// Replace the in-memory store with one loaded from Extensible Storage.
        /// Called once during startup while on the Revit API thread.
        /// </summary>
        public void Load(TopologyAssignmentsStore store)
        {
            _store = store ?? new TopologyAssignmentsStore();
            lock (_saveGate)
            {
                _pendingSnapshot = null;
                _latestRevision = 0;
                _enqueuedRevision = 0;
                _persistedRevision = 0;
            }
        }

        /// <summary>
        /// Trigger an asynchronous persist of the current store.
        /// Delegates to <see cref="SaveRequested"/>.
        /// </summary>
        public void RequestSave()
        {
            long revision;
            lock (_saveGate)
            {
                revision = ++_latestRevision;
                _pendingSnapshot = _store.Clone();
            }

            _scheduler.Schedule(_saveDebounce, () => PersistIfLatest(revision));
        }

        /// <summary>Immediately enqueue the newest detached snapshot, if it is unsaved.</summary>
        public bool FlushPending()
        {
            TopologyAssignmentsStore snapshot;
            long revision;
            lock (_saveGate)
            {
                if (_pendingSnapshot == null || _enqueuedRevision >= _latestRevision)
                    return false;

                snapshot = _pendingSnapshot;
                revision = _latestRevision;
                _pendingSnapshot = null;
                _enqueuedRevision = revision;
            }

            DispatchSave(snapshot, revision);
            return true;
        }

        /// <summary>Marks the current store as synchronously persisted at a safe API boundary.</summary>
        public void MarkCurrentPersisted()
        {
            lock (_saveGate)
            {
                _pendingSnapshot = null;
                _enqueuedRevision = _latestRevision;
                _persistedRevision = _latestRevision;
            }
        }

        private void PersistIfLatest(long revision)
        {
            TopologyAssignmentsStore snapshot;
            lock (_saveGate)
            {
                if (revision != _latestRevision || revision <= _enqueuedRevision
                    || _pendingSnapshot == null)
                {
                    return;
                }

                snapshot = _pendingSnapshot;
                _pendingSnapshot = null;
                _enqueuedRevision = revision;
            }

            DispatchSave(snapshot, revision);
        }

        private void DispatchSave(TopologyAssignmentsStore snapshot, long revision)
        {
            Action<TopologyAssignmentsStore, Action, Action<Exception>> save = SaveRequested;
            if (save == null)
            {
                MarkFailed(revision, snapshot);
                return;
            }

            try
            {
                save(
                    snapshot,
                    () => MarkPersisted(revision),
                    _ => MarkFailed(revision, snapshot));
            }
            catch
            {
                MarkFailed(revision, snapshot);
            }
        }

        private void MarkPersisted(long revision)
        {
            lock (_saveGate)
            {
                if (revision > _persistedRevision)
                    _persistedRevision = revision;
                if (_persistedRevision >= _latestRevision)
                    _pendingSnapshot = null;
            }
        }

        private void MarkFailed(long revision, TopologyAssignmentsStore snapshot)
        {
            lock (_saveGate)
            {
                if (revision <= _persistedRevision)
                    return;

                if (_enqueuedRevision >= revision)
                    _enqueuedRevision = revision - 1;
                if (revision == _latestRevision && _pendingSnapshot == null)
                    _pendingSnapshot = snapshot;
            }
        }
    }
}
