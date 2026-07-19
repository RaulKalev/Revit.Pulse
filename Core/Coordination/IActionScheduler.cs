using System;
using System.Threading.Tasks;

namespace Pulse.Core.Coordination
{
    /// <summary>Schedules a single action after a delay; injectable for deterministic tests.</summary>
    public interface IActionScheduler
    {
        void Schedule(TimeSpan delay, Action action);
    }

    public sealed class ThreadPoolActionScheduler : IActionScheduler
    {
        public void Schedule(TimeSpan delay, Action action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            Task.Delay(delay).ContinueWith(
                _ => action(),
                TaskScheduler.Default);
        }
    }
}
