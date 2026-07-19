using System.Collections.Generic;
using Pulse.Core.Diagnostics;
using Xunit;

namespace Pulse.Core.Tests
{
    public class PerformanceTraceTests
    {
        [Fact]
        public void Scope_RecordsCorrelationAndCounters()
        {
            var sink = new RecordingSink();
            PerformanceTrace.Configure(sink);

            try
            {
                PerformanceSession session = PerformanceTrace.StartSession("FireAlarm");
                using (PerformanceTrace.UseSession(session))
                using (PerformanceScope scope = PerformanceTrace.Start("Refresh.Collect"))
                {
                    scope.SetCounter("elements", 42);
                    scope.AddCounter("cacheHits", 2);
                    scope.AddCounter("cacheHits", 3);
                }

                PerformanceOperation operation = Assert.Single(sink.Operations);
                Assert.Equal("Refresh.Collect", operation.Name);
                Assert.Equal("FireAlarm", operation.ModuleId);
                Assert.Equal(session.Revision, operation.RefreshRevision);
                Assert.Equal(42, operation.Counters["elements"]);
                Assert.Equal(5, operation.Counters["cacheHits"]);
                Assert.True(operation.Elapsed.TotalMilliseconds >= 0);
            }
            finally
            {
                PerformanceTrace.Configure(null);
            }
        }

        [Fact]
        public void DisabledTrace_DoesNotCreateSessionOrRecord()
        {
            PerformanceTrace.Configure(null);

            Assert.Null(PerformanceTrace.StartSession("FireAlarm"));
            using (PerformanceScope scope = PerformanceTrace.Start("Disabled"))
            {
                Assert.False(scope.IsEnabled);
                scope.SetCounter("ignored", 1);
            }
        }

        [Fact]
        public void OperationCounters_AreSnapshotAtDisposal()
        {
            var sink = new RecordingSink();
            PerformanceTrace.Configure(sink);

            try
            {
                using (PerformanceScope scope = PerformanceTrace.Start("Snapshot"))
                    scope.SetCounter("nodes", 7);

                PerformanceOperation operation = Assert.Single(sink.Operations);
                Assert.Equal(7, operation.Counters["nodes"]);
                Assert.Throws<System.NotSupportedException>(() =>
                    ((IDictionary<string, long>)operation.Counters).Add("later", 1));
            }
            finally
            {
                PerformanceTrace.Configure(null);
            }
        }

        private sealed class RecordingSink : IPerformanceSink
        {
            public List<PerformanceOperation> Operations { get; } =
                new List<PerformanceOperation>();

            public void Record(PerformanceOperation operation)
            {
                Operations.Add(operation);
            }
        }
    }
}
