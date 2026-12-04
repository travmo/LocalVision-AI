using System;
using CodeProject.AI.Server.Backend;
using Xunit;

namespace QueueServiceTests
{
    public class WorkerResourceTrackerTests
    {
        private static WorkerProcessReading Read(int pid = 123, int start = 0, double cpu = 10)
            => new("worker", pid, new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc).AddMinutes(start), 123456, cpu);

        [Fact]
        public void TracksCpuAndIdentityWithoutInventingFirstSample()
        {
            var tracker = new WorkerResourceTracker();
            var first = Assert.Single(tracker.Sample(new[] { Read() }, 10));
            Assert.Null(first.CpuPercent);
            Assert.Equal(0, first.ObservedReplacements);
            var next = Assert.Single(tracker.Sample(new[] { Read(cpu: 40) }, 70));
            Assert.Equal(50.0, next.CpuPercent);
            Assert.Equal(123456L, next.WorkingSetBytes);
            var replaced = Assert.Single(tracker.Sample(new[] { Read(start: 1, cpu: 1) }, 130));
            Assert.Null(replaced.CpuPercent);
            Assert.Equal(1, replaced.ObservedReplacements);
            Assert.Equal(1, Assert.Single(tracker.Sample(new[] { Read(start: 1, cpu: 2) }, 190)).ObservedReplacements);
        }

        [Fact]
        public void GapsDoNotInventCpuOrRestartCounts()
        {
            var tracker = new WorkerResourceTracker();
            tracker.Sample(new[] { Read() }, 10);
            Assert.Empty(tracker.Sample(Array.Empty<WorkerProcessReading>(), 70));
            var same = Assert.Single(tracker.Sample(new[] { Read(cpu: 20) }, 130));
            Assert.Null(same.CpuPercent);
            Assert.Equal(0, same.ObservedReplacements);
            var replaced = Assert.Single(tracker.Sample(new[] { Read(pid: 456) }, 190));
            Assert.Equal(1, replaced.ObservedReplacements);
        }
    }
}
