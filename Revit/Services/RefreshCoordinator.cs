using System;
using System.Windows.Threading;
using Pulse.Core.Coordination;

namespace Pulse.Revit.Services
{
    /// <summary>WPF-dispatcher adapter for the Revit-free refresh state machine.</summary>
    public sealed class RevitRefreshCoordinator
    {
        private readonly RefreshCoordinator _coordinator;

        public event Action StateChanged
        {
            add { _coordinator.StateChanged += value; }
            remove { _coordinator.StateChanged -= value; }
        }

        public bool IsRunning => _coordinator.IsRunning;
        public bool HasPending => _coordinator.HasPending;
        public long LatestRequestedRevision => _coordinator.LatestRequestedRevision;

        public RevitRefreshCoordinator(
            Dispatcher dispatcher,
            Action<RefreshRun> startRun,
            Action<RefreshReason> applyLocal = null,
            TimeSpan? debounce = null)
        {
            _coordinator = new RefreshCoordinator(
                new DispatcherActionScheduler(dispatcher),
                startRun,
                applyLocal,
                debounce);
        }

        public long Request(RefreshReason reason) => _coordinator.Request(reason);

        public bool Complete(long revision, Action applyResult) =>
            _coordinator.Complete(revision, applyResult);

        public bool Fail(long revision, Action reportError) =>
            _coordinator.Fail(revision, reportError);

        private sealed class DispatcherActionScheduler : IActionScheduler
        {
            private readonly Dispatcher _dispatcher;

            public DispatcherActionScheduler(Dispatcher dispatcher)
            {
                _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            }

            public void Schedule(TimeSpan delay, Action action)
            {
                _dispatcher.BeginInvoke((Action)(() =>
                {
                    if (delay <= TimeSpan.Zero)
                    {
                        action();
                        return;
                    }

                    var timer = new DispatcherTimer(
                        DispatcherPriority.Background,
                        _dispatcher)
                    {
                        Interval = delay
                    };
                    EventHandler handler = null;
                    handler = (sender, args) =>
                    {
                        timer.Tick -= handler;
                        timer.Stop();
                        action();
                    };
                    timer.Tick += handler;
                    timer.Start();
                }));
            }
        }
    }
}
