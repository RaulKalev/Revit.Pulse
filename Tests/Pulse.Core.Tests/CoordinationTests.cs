using System;
using System.Collections.Generic;
using System.Linq;
using Pulse.Core.Coordination;
using Pulse.Core.Modules;
using Pulse.Core.Settings;
using Xunit;

namespace Pulse.Core.Tests
{
    public class CoordinationTests
    {
        [Fact]
        public void RefreshCoordinator_MergesDebouncedReasonsAndPromotesRevision()
        {
            var scheduler = new ManualScheduler();
            var runs = new List<RefreshRun>();
            var local = new List<RefreshReason>();
            var coordinator = new RefreshCoordinator(
                scheduler,
                runs.Add,
                local.Add,
                TimeSpan.FromMilliseconds(75));

            coordinator.Request(RefreshReason.DiagramOnly);
            long first = coordinator.Request(RefreshReason.ModelChanged);
            long second = coordinator.Request(RefreshReason.SettingsChanged);

            Assert.Single(local);
            Assert.Empty(runs);
            scheduler.RunAll();

            RefreshRun run = Assert.Single(runs);
            Assert.Equal(first + 1, second);
            Assert.Equal(second, run.Revision);
            Assert.True((run.Reason & RefreshReason.ModelChanged) != 0);
            Assert.True((run.Reason & RefreshReason.SettingsChanged) != 0);
        }

        [Fact]
        public void RefreshCoordinator_RetainsRequestDuringRunAndSuppressesStaleCompletion()
        {
            var scheduler = new ManualScheduler();
            var runs = new List<RefreshRun>();
            var coordinator = new RefreshCoordinator(scheduler, runs.Add);

            long first = coordinator.Request(RefreshReason.ModelChanged);
            scheduler.RunAll();
            long second = coordinator.Request(RefreshReason.SettingsChanged);
            int applied = 0;

            Assert.False(coordinator.Complete(first, () => applied++));
            Assert.Equal(0, applied);
            scheduler.RunAll();

            Assert.Equal(2, runs.Count);
            Assert.Equal(second, runs[1].Revision);
            Assert.True(coordinator.Complete(second, () => applied++));
            Assert.Equal(1, applied);
        }

        [Fact]
        public void RefreshCoordinator_RejectsCompletionThatDoesNotOwnActiveRevision()
        {
            var scheduler = new ManualScheduler();
            RefreshRun run = null;
            var coordinator = new RefreshCoordinator(scheduler, value => run = value);
            coordinator.Request(RefreshReason.ModelChanged);
            scheduler.RunAll();

            Assert.False(coordinator.Complete(run.Revision + 1, () => { }));
            Assert.True(coordinator.IsRunning);
            Assert.True(coordinator.Fail(run.Revision, null));
        }

        [Fact]
        public void ParameterQueue_PreservesFifoOwnershipAndLatestWriteWins()
        {
            var queue = new ParameterWriteQueue();
            int callbacks = 0;
            queue.Enqueue(Request(1, "doc", () => callbacks++,
                new ParameterWrite(10, "Panel", "A"),
                new ParameterWrite(11, "Loop", "1")));
            queue.Enqueue(Request(2, "doc", () => callbacks++,
                new ParameterWrite(10, "panel", "B")));

            ParameterWriteBatch batch = queue.Drain();

            Assert.Equal(new long[] { 1, 2 }, batch.Requests.Select(request => request.Revision));
            Assert.Equal(2, batch.Writes.Count);
            Assert.Equal("B", batch.Writes.Single(write => write.ElementId == 10).Value);
            foreach (ParameterWriteRequest request in batch.Requests)
                request.OnCompleted(1);
            Assert.Equal(2, callbacks);
        }

        [Fact]
        public void ParameterQueue_PartitionsDocumentMismatchAndKeepsReentrantWork()
        {
            var queue = new ParameterWriteQueue();
            queue.Enqueue(Request(1, "doc-a", null, new ParameterWrite(1, "P", "1")));
            queue.Enqueue(Request(2, "doc-b", null, new ParameterWrite(2, "P", "2")));

            ParameterWriteBatch first = queue.Drain();
            ParameterWriteRequestPartition partition = first.PartitionForDocument("doc-a");
            queue.Enqueue(Request(3, "doc-a", null, new ParameterWrite(3, "P", "3")));

            Assert.Single(partition.Matching);
            Assert.Single(partition.Rejected);
            Assert.True(queue.HasPending);
            Assert.Equal(3, Assert.Single(queue.Drain().Requests).Revision);
        }

        [Fact]
        public void LatestSnapshotQueue_KeepsNewestRevisionAndEveryCallback()
        {
            var queue = new LatestSnapshotQueue();
            int completed = 0;
            queue.Enqueue(new SnapshotSaveRequest(
                1, "doc", "old", new Action[] { () => completed++ }));
            queue.Enqueue(new SnapshotSaveRequest(
                2, "doc", "new", new Action[] { () => completed++ }));

            SnapshotSaveRequest request = queue.DrainLatest();

            Assert.Equal(2, request.Revision);
            Assert.Equal("new", request.SerializedSnapshot);
            Assert.Equal(2, request.CompletionCallbacks.Count);
            foreach (Action callback in request.CompletionCallbacks) callback();
            Assert.Equal(2, completed);
        }

        [Fact]
        public void WireRoutingQueue_CoalescesPerLoopWithoutReplacingCallbacks()
        {
            var queue = new WireRoutingQueue();
            int callbacks = 0;
            queue.Enqueue(WireRequest(1, "doc", "Panel::1", 1, () => callbacks++));
            queue.Enqueue(WireRequest(2, "doc", "Panel::2", 2, () => callbacks++));
            queue.Enqueue(WireRequest(3, "doc", "Panel::1", 3, () => callbacks++));

            WireRoutingBatch batch = queue.Drain();

            Assert.Equal(new long[] { 1, 2, 3 }, batch.Requests.Select(request => request.Revision));
            Assert.Equal(2, batch.Operations.Count);
            WireRoutingRequest latest = batch.Operations.Single(
                request => request.LoopKey == "Panel::1");
            Assert.Equal(3, latest.Revision);
            Assert.Equal(3, latest.Waypoints.Count);

            foreach (WireRoutingRequest request in batch.Requests)
                request.OnCompleted(1);
            Assert.Equal(3, callbacks);
        }

        [Fact]
        public void WireRoutingQueue_PartitionsDocumentMismatchAndRetainsReentrantWork()
        {
            var queue = new WireRoutingQueue();
            queue.Enqueue(WireRequest(1, "doc-a", "A", 1, null));
            queue.Enqueue(WireRequest(2, "doc-b", "B", 1, null));

            WireRoutingBatch first = queue.Drain();
            WireRoutingRequestPartition partition = first.PartitionForDocument("doc-a");
            queue.Enqueue(WireRequest(3, "doc-a", "C", 1, null));

            Assert.Single(partition.Matching);
            Assert.Single(partition.Rejected);
            Assert.True(queue.HasPending);
            Assert.Equal(3, Assert.Single(queue.Drain().Requests).Revision);
        }

        [Fact]
        public void AssignmentService_TenRapidEditsProduceOneDetachedSave()
        {
            var scheduler = new ManualScheduler();
            var service = new TopologyAssignmentsService(
                scheduler,
                TimeSpan.FromMilliseconds(350));
            var saved = new List<TopologyAssignmentsStore>();
            service.SaveRequested = (store, onSaved, onError) =>
            {
                saved.Add(store);
                onSaved();
            };

            for (int index = 0; index < 10; index++)
            {
                service.Store.PanelAssignments["Panel"] = index.ToString();
                service.RequestSave();
            }
            service.Store.PanelAssignments["Panel"] = "mutated-after-request";

            scheduler.RunAll();

            TopologyAssignmentsStore snapshot = Assert.Single(saved);
            Assert.Equal("9", snapshot.PanelAssignments["Panel"]);
            Assert.Equal(10, service.PersistedRevision);
        }

        [Fact]
        public void AssignmentService_FlushPersistsLatestOnceAndCancelsScheduledDuplicate()
        {
            var scheduler = new ManualScheduler();
            var service = new TopologyAssignmentsService(scheduler);
            int saves = 0;
            service.SaveRequested = (store, onSaved, onError) =>
            {
                saves++;
                onSaved();
            };
            service.RequestSave();
            service.RequestSave();

            Assert.True(service.FlushPending());
            Assert.False(service.FlushPending());
            scheduler.RunAll();

            Assert.Equal(1, saves);
        }

        [Fact]
        public void AssignmentService_FailedSaveRetainsLatestSnapshotForFlush()
        {
            var scheduler = new ManualScheduler();
            var service = new TopologyAssignmentsService(scheduler);
            int attempts = 0;
            service.SaveRequested = (store, onSaved, onError) =>
            {
                attempts++;
                if (attempts == 1)
                    onError(new InvalidOperationException("rejected"));
                else
                    onSaved();
            };
            service.Store.PanelAssignments["Panel"] = "Latest";
            service.RequestSave();

            scheduler.RunAll();

            Assert.Equal(0, service.PersistedRevision);
            Assert.True(service.FlushPending());
            Assert.Equal(2, attempts);
            Assert.Equal(service.LatestRevision, service.PersistedRevision);
        }

        private static ParameterWriteRequest Request(
            long revision,
            string document,
            Action completed,
            params ParameterWrite[] writes)
        {
            return new ParameterWriteRequest(
                revision,
                document,
                writes,
                _ => completed?.Invoke(),
                null);
        }

        private static WireRoutingRequest WireRequest(
            long revision,
            string document,
            string loopKey,
            int pointCount,
            Action completed)
        {
            return new WireRoutingRequest(
                revision,
                document,
                loopKey,
                Enumerable.Range(0, pointCount)
                    .Select(index => new WireRoutingPoint(index, index, 0)),
                false,
                _ => completed?.Invoke());
        }

        private sealed class ManualScheduler : IActionScheduler
        {
            private readonly Queue<Action> _actions = new Queue<Action>();

            public void Schedule(TimeSpan delay, Action action)
            {
                _actions.Enqueue(action);
            }

            public void RunAll()
            {
                while (_actions.Count > 0)
                    _actions.Dequeue()();
            }
        }
    }
}
