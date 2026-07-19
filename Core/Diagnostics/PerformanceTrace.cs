using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Pulse.Core.Logging;

namespace Pulse.Core.Diagnostics
{
    /// <summary>
    /// Correlates all measured operations belonging to one refresh cycle.
    /// Revision zero is reserved for work that occurs outside a refresh.
    /// </summary>
    public sealed class PerformanceSession
    {
        internal static readonly PerformanceSession Global =
            new PerformanceSession(0, "Global", DateTime.UtcNow);

        public long Revision { get; }
        public string ModuleId { get; }
        public DateTime StartedUtc { get; }

        internal PerformanceSession(long revision, string moduleId, DateTime startedUtc)
        {
            Revision = revision;
            ModuleId = string.IsNullOrWhiteSpace(moduleId) ? "Unknown" : moduleId;
            StartedUtc = startedUtc;
        }
    }

    /// <summary>Immutable result emitted when a measured operation completes.</summary>
    public sealed class PerformanceOperation
    {
        public string Name { get; }
        public long RefreshRevision { get; }
        public string ModuleId { get; }
        public DateTime StartedUtc { get; }
        public TimeSpan Elapsed { get; }
        public IReadOnlyDictionary<string, long> Counters { get; }

        internal PerformanceOperation(
            string name,
            PerformanceSession session,
            DateTime startedUtc,
            TimeSpan elapsed,
            IDictionary<string, long> counters)
        {
            Name = name ?? string.Empty;
            RefreshRevision = session?.Revision ?? 0;
            ModuleId = session?.ModuleId ?? PerformanceSession.Global.ModuleId;
            StartedUtc = startedUtc;
            Elapsed = elapsed;
            Counters = new ReadOnlyDictionary<string, long>(
                new Dictionary<string, long>(
                    counters ?? new Dictionary<string, long>(),
                    StringComparer.Ordinal));
        }
    }

    /// <summary>Receives completed performance operations.</summary>
    public interface IPerformanceSink
    {
        void Record(PerformanceOperation operation);
    }

    /// <summary>Writes compact, stable performance entries through Pulse logging.</summary>
    public sealed class LoggerPerformanceSink : IPerformanceSink
    {
        private readonly ILogger _logger;

        public LoggerPerformanceSink(ILogger logger)
        {
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public void Record(PerformanceOperation operation)
        {
            if (operation == null) return;

            _logger.Info(Format(operation));
        }

        internal static string Format(PerformanceOperation operation)
        {
            if (operation == null) return string.Empty;

            string counters = operation.Counters.Count == 0
                ? string.Empty
                : " " + string.Join(" ", operation.Counters
                    .OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
                    .Select(kvp => kvp.Key + "=" + kvp.Value.ToString(CultureInfo.InvariantCulture)));

            return "PERF" +
                " revision=" + operation.RefreshRevision.ToString(CultureInfo.InvariantCulture) +
                " module=" + operation.ModuleId +
                " operation=" + operation.Name +
                " elapsedMs=" + operation.Elapsed.TotalMilliseconds.ToString("F2", CultureInfo.InvariantCulture) +
                counters;
        }
    }

    /// <summary>Sends each operation to multiple sinks.</summary>
    public sealed class CompositePerformanceSink : IPerformanceSink
    {
        private readonly IReadOnlyList<IPerformanceSink> _sinks;

        public CompositePerformanceSink(params IPerformanceSink[] sinks)
        {
            _sinks = (sinks ?? new IPerformanceSink[0])
                .Where(sink => sink != null)
                .ToList();
        }

        public void Record(PerformanceOperation operation)
        {
            foreach (IPerformanceSink sink in _sinks)
            {
                try { sink.Record(operation); }
                catch { /* diagnostics must never interrupt plugin work */ }
            }
        }
    }

    /// <summary>
    /// Queues performance lines and appends them on a worker thread. Record never performs
    /// file I/O, so nested parent scopes do not include log-write latency.
    /// </summary>
    public sealed class BufferedFilePerformanceSink : IPerformanceSink
    {
        private readonly string _path;
        private readonly int _processId;
        private readonly ConcurrentQueue<string> _pending = new ConcurrentQueue<string>();
        private int _flushScheduled;

        public BufferedFilePerformanceSink(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException(nameof(path));
            _path = path;
            using (Process process = Process.GetCurrentProcess())
                _processId = process.Id;
        }

        public string Path => _path;

        public void Record(PerformanceOperation operation)
        {
            if (operation == null) return;

            string line = operation.StartedUtc.ToString("O", CultureInfo.InvariantCulture)
                + " pid=" + _processId.ToString(CultureInfo.InvariantCulture)
                + " " + LoggerPerformanceSink.Format(operation);
            _pending.Enqueue(line);
            ScheduleFlush();
        }

        private void ScheduleFlush()
        {
            if (Interlocked.CompareExchange(ref _flushScheduled, 1, 0) == 0)
                Task.Run((Action)Flush);
        }

        private void Flush()
        {
            try
            {
                var lines = new List<string>();
                while (_pending.TryDequeue(out string line))
                    lines.Add(line);

                if (lines.Count > 0)
                {
                    string directory = System.IO.Path.GetDirectoryName(_path);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                    File.AppendAllLines(_path, lines, new UTF8Encoding(false));
                }
            }
            catch
            {
                // A locked/unavailable log must not affect Pulse. A later operation retries.
            }
            finally
            {
                Interlocked.Exchange(ref _flushScheduled, 0);
                if (!_pending.IsEmpty) ScheduleFlush();
            }
        }
    }

    /// <summary>
    /// Disposable timing scope. The disabled singleton avoids allocation when tracing is off.
    /// Counters are intended for aggregate values, never one scope per device.
    /// </summary>
    public sealed class PerformanceScope : IDisposable
    {
        internal static readonly PerformanceScope Disabled = new PerformanceScope();

        private readonly IPerformanceSink _sink;
        private readonly PerformanceSession _session;
        private readonly string _name;
        private readonly DateTime _startedUtc;
        private readonly Stopwatch _stopwatch;
        private Dictionary<string, long> _counters;
        private int _disposed;

        private PerformanceScope()
        {
            _disposed = 1;
        }

        internal PerformanceScope(
            IPerformanceSink sink,
            PerformanceSession session,
            string name)
        {
            _sink = sink;
            _session = session ?? PerformanceSession.Global;
            _name = name ?? string.Empty;
            _startedUtc = DateTime.UtcNow;
            _stopwatch = Stopwatch.StartNew();
        }

        public bool IsEnabled => _sink != null;

        public void SetCounter(string name, long value)
        {
            if (_sink == null || string.IsNullOrWhiteSpace(name)) return;
            if (_counters == null)
                _counters = new Dictionary<string, long>(StringComparer.Ordinal);
            _counters[name] = value;
        }

        public void AddCounter(string name, long value = 1)
        {
            if (_sink == null || string.IsNullOrWhiteSpace(name)) return;
            if (_counters == null)
                _counters = new Dictionary<string, long>(StringComparer.Ordinal);

            _counters.TryGetValue(name, out long existing);
            _counters[name] = existing + value;
        }

        public void Dispose()
        {
            if (_sink == null || Interlocked.Exchange(ref _disposed, 1) != 0) return;

            _stopwatch.Stop();
            try
            {
                _sink.Record(new PerformanceOperation(
                    _name,
                    _session,
                    _startedUtc,
                    _stopwatch.Elapsed,
                    _counters));
            }
            catch
            {
                // Diagnostics must never interrupt plugin work.
            }
        }
    }

    /// <summary>
    /// Process-wide entry point for low-overhead performance measurement.
    /// Set PULSE_PERF_TRACE=1 before launching Revit to enable the logger sink.
    /// </summary>
    public static class PerformanceTrace
    {
        private sealed class SessionCookie : IDisposable
        {
            private readonly PerformanceSession _previous;
            private int _disposed;

            public SessionCookie(PerformanceSession session)
            {
                _previous = CurrentSession.Value;
                CurrentSession.Value = session;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                    CurrentSession.Value = _previous;
            }
        }

        private static readonly AsyncLocal<PerformanceSession> CurrentSession =
            new AsyncLocal<PerformanceSession>();
        private static IPerformanceSink _sink;
        private static PerformanceSession _latestSession = PerformanceSession.Global;
        private static long _nextRevision;
        private static int _environmentConfigured;

        public static bool IsEnabled => Volatile.Read(ref _sink) != null;

        public static void Configure(IPerformanceSink sink)
        {
            Volatile.Write(ref _sink, sink);
        }

        public static void ConfigureFromEnvironment(ILogger logger)
        {
            if (Interlocked.Exchange(ref _environmentConfigured, 1) != 0) return;

            string value = Environment.GetEnvironmentVariable("PULSE_PERF_TRACE");
            bool enabled = string.Equals(value, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase);

            if (enabled)
            {
                string logPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Pulse",
                    "pulse-performance.log");
                Configure(new CompositePerformanceSink(
                    new LoggerPerformanceSink(logger ?? new DebugLogger("Pulse.Performance")),
                    new BufferedFilePerformanceSink(logPath)));
            }
        }

        public static PerformanceSession StartSession(string moduleId)
        {
            if (!IsEnabled) return null;

            var session = new PerformanceSession(
                Interlocked.Increment(ref _nextRevision),
                moduleId,
                DateTime.UtcNow);
            Volatile.Write(ref _latestSession, session);
            return session;
        }

        public static IDisposable UseSession(PerformanceSession session)
        {
            return session == null ? (IDisposable)PerformanceScope.Disabled : new SessionCookie(session);
        }

        public static PerformanceScope Start(string operationName)
        {
            return Start(CurrentSession.Value ?? Volatile.Read(ref _latestSession), operationName);
        }

        public static PerformanceScope Start(
            PerformanceSession session,
            string operationName)
        {
            IPerformanceSink sink = Volatile.Read(ref _sink);
            return sink == null
                ? PerformanceScope.Disabled
                : new PerformanceScope(sink, session ?? PerformanceSession.Global, operationName);
        }
    }
}
