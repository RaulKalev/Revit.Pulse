using System;

namespace Pulse.Core.Coordination
{
    [Flags]
    public enum RefreshReason
    {
        None = 0,
        MetricsOnly = 1 << 0,
        DiagramOnly = 1 << 1,
        AssignmentsChanged = 1 << 2,
        RoutingChanged = 1 << 3,
        ModelChanged = 1 << 4,
        SettingsChanged = 1 << 5
    }

    public sealed class RefreshRun
    {
        public long Revision { get; }
        public RefreshReason Reason { get; }

        public RefreshRun(long revision, RefreshReason reason)
        {
            Revision = revision;
            Reason = reason;
        }
    }

    /// <summary>
    /// Serial refresh state machine. Collection requests are debounced and merged;
    /// requests received during a run are retained for the next run. Local-only
    /// reasons are applied immediately and never invoke Revit collection.
    /// </summary>
    public sealed class RefreshCoordinator
    {
        private const RefreshReason CollectionReasons =
            RefreshReason.ModelChanged |
            RefreshReason.SettingsChanged |
            RefreshReason.RoutingChanged;

        private const RefreshReason LocalReasons =
            RefreshReason.MetricsOnly |
            RefreshReason.DiagramOnly |
            RefreshReason.AssignmentsChanged;

        private readonly object _gate = new object();
        private readonly IActionScheduler _scheduler;
        private readonly TimeSpan _debounce;
        private readonly Action<RefreshRun> _startRun;
        private readonly Action<RefreshReason> _applyLocal;
        private RefreshReason _pendingReason;
        private long _latestRequestedRevision;
        private long _activeRevision;
        private bool _scheduled;
        private bool _running;

        public event Action StateChanged;

        public bool IsRunning
        {
            get { lock (_gate) return _running; }
        }

        public bool HasPending
        {
            get { lock (_gate) return _pendingReason != RefreshReason.None; }
        }

        public long LatestRequestedRevision
        {
            get { lock (_gate) return _latestRequestedRevision; }
        }

        public RefreshCoordinator(
            IActionScheduler scheduler,
            Action<RefreshRun> startRun,
            Action<RefreshReason> applyLocal = null,
            TimeSpan? debounce = null)
        {
            _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
            _startRun = startRun ?? throw new ArgumentNullException(nameof(startRun));
            _applyLocal = applyLocal;
            _debounce = debounce ?? TimeSpan.FromMilliseconds(75);
        }

        public long Request(RefreshReason reason)
        {
            if (reason == RefreshReason.None)
                return LatestRequestedRevision;

            RefreshReason local = reason & LocalReasons;
            if (local != RefreshReason.None)
                _applyLocal?.Invoke(local);

            if ((reason & CollectionReasons) == RefreshReason.None)
                return LatestRequestedRevision;

            bool schedule = false;
            long revision;
            lock (_gate)
            {
                revision = ++_latestRequestedRevision;
                _pendingReason |= reason;
                if (!_running && !_scheduled)
                {
                    _scheduled = true;
                    schedule = true;
                }
            }

            if (schedule)
                _scheduler.Schedule(_debounce, TryStartPending);
            StateChanged?.Invoke();
            return revision;
        }

        public bool Complete(long revision, Action applyResult)
        {
            bool apply;
            bool scheduleNext;
            lock (_gate)
            {
                if (!_running || revision != _activeRevision)
                    return false;

                _running = false;
                apply = revision == _latestRequestedRevision
                    && _pendingReason == RefreshReason.None;
                scheduleNext = SchedulePendingLocked();
            }

            if (apply)
                applyResult?.Invoke();
            if (scheduleNext)
                _scheduler.Schedule(TimeSpan.Zero, TryStartPending);
            StateChanged?.Invoke();
            return apply;
        }

        public bool Fail(long revision, Action reportError)
        {
            bool report;
            bool scheduleNext;
            lock (_gate)
            {
                if (!_running || revision != _activeRevision)
                    return false;

                _running = false;
                report = revision == _latestRequestedRevision
                    && _pendingReason == RefreshReason.None;
                scheduleNext = SchedulePendingLocked();
            }

            if (report)
                reportError?.Invoke();
            if (scheduleNext)
                _scheduler.Schedule(TimeSpan.Zero, TryStartPending);
            StateChanged?.Invoke();
            return report;
        }

        private void TryStartPending()
        {
            RefreshRun run;
            lock (_gate)
            {
                _scheduled = false;
                if (_running || _pendingReason == RefreshReason.None)
                    return;

                _running = true;
                _activeRevision = _latestRequestedRevision;
                run = new RefreshRun(_activeRevision, _pendingReason);
                _pendingReason = RefreshReason.None;
            }

            StateChanged?.Invoke();
            try
            {
                _startRun(run);
            }
            catch
            {
                Fail(run.Revision, null);
                throw;
            }
        }

        private bool SchedulePendingLocked()
        {
            if (_pendingReason == RefreshReason.None || _scheduled)
                return false;

            _scheduled = true;
            return true;
        }
    }
}
