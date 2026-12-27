using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using CodeProject.AI.SDK.Utils;
using CodeProject.AI.Server.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace QueueServiceTests
{
    public class AdmissionLimiterTests
    {
        [Fact]
        public void ZeroMeansNoLimitSoCpuBehaviourIsUnchanged()
        {
            var limiter = new AdmissionLimiter(0);
            var leases = new List<IDisposable>();
            for (int i = 0; i < 2000; i++)
                leases.Add(Assert.IsAssignableFrom<IDisposable>(limiter.TryEnter("objectdetection_queue")));
            Assert.Equal(0, limiter.Limit);
            leases.ForEach(l => l.Dispose());
        }

        [Fact]
        public void RequestsOverTheLimitAreTurnedAway()
        {
            var limiter = new AdmissionLimiter(2);
            IDisposable? a = limiter.TryEnter("q");
            IDisposable? b = limiter.TryEnter("q");
            Assert.NotNull(a);
            Assert.NotNull(b);
            Assert.Null(limiter.TryEnter("q"));
            Assert.Equal(2, limiter.InFlight("q"));

            a!.Dispose();
            Assert.Equal(1, limiter.InFlight("q"));
            Assert.NotNull(limiter.TryEnter("q"));
        }

        [Fact]
        public void DisposingTwiceReleasesOnce()
        {
            var limiter = new AdmissionLimiter(1);
            IDisposable lease = limiter.TryEnter("q")!;
            lease.Dispose();
            lease.Dispose();
            Assert.Equal(0, limiter.InFlight("q"));
            Assert.NotNull(limiter.TryEnter("q"));
            Assert.Null(limiter.TryEnter("q"));
        }

        [Fact]
        public void QueuesAreCountedSeparatelyIgnoringCase()
        {
            var limiter = new AdmissionLimiter(1);
            Assert.NotNull(limiter.TryEnter("ObjectDetection_Queue"));
            Assert.Null(limiter.TryEnter("objectdetection_queue"));
            Assert.NotNull(limiter.TryEnter("facedetection_queue"));
        }

        [Fact]
        public void TheLimitHoldsUnderConcurrency()
        {
            var limiter = new AdmissionLimiter(16);
            int inside = 0, peak = 0, rejected = 0;

            Parallel.For(0, 5000, _ =>
            {
                using IDisposable? lease = limiter.TryEnter("q");
                if (lease is null)
                {
                    Interlocked.Increment(ref rejected);
                    return;
                }

                int now = Interlocked.Increment(ref inside);
                int seen;
                while ((seen = Volatile.Read(ref peak)) < now && Interlocked.CompareExchange(ref peak, now, seen) != seen) { }
                Thread.SpinWait(200);
                Interlocked.Decrement(ref inside);
            });

            Assert.InRange(peak, 1, 16);
            Assert.Equal(0, limiter.InFlight("q"));
        }
    }

    public class MemoryPressureMonitorTests
    {
        private const long MiB = 1024 * 1024;

        private static MemoryPressureMonitor Monitor(bool enabled, bool protection, Func<double> percent)
            => new(enabled, new MemoryPressureThresholds(), protection,
                   () => new ContainerMemorySample((long)(percent() * 40.96 * MiB), 0, 4096 * MiB),
                   NullLogger<MemoryPressureMonitor>.Instance);

        [Fact]
        public void SustainedHighMemoryShedsLoad()
        {
            var monitor = Monitor(true, true, () => 82);
            for (int t = 0; t < 30; t += 5)
            {
                monitor.Sample(TimeSpan.FromSeconds(t));
                Assert.False(monitor.ShouldShedLoad);
            }

            monitor.Sample(TimeSpan.FromSeconds(30));
            Assert.True(monitor.ShouldShedLoad);
            Assert.Equal(MemoryPressureLevel.High, monitor.Latest.Decision.Level);
        }

        [Fact]
        public void SheddingStopsWhenMemorySettles()
        {
            double percent = 82;
            var monitor = Monitor(true, true, () => percent);
            for (int t = 0; t <= 30; t += 5)
                monitor.Sample(TimeSpan.FromSeconds(t));
            Assert.True(monitor.ShouldShedLoad);

            percent = 60;
            monitor.Sample(TimeSpan.FromSeconds(35));
            Assert.False(monitor.ShouldShedLoad);
        }

        [Fact]
        public void ProtectionOffOnlyObserves()
        {
            var monitor = Monitor(true, false, () => 95);
            for (int t = 0; t <= 60; t += 5)
                monitor.Sample(TimeSpan.FromSeconds(t));
            Assert.Equal(MemoryPressureLevel.Emergency, monitor.Latest.Decision.Level);
            Assert.False(monitor.ShouldShedLoad);
        }

        [Fact]
        public void DisabledMonitorNeverSheds()
        {
            var monitor = Monitor(false, true, () => 95);
            for (int t = 0; t <= 60; t += 5)
                monitor.Sample(TimeSpan.FromSeconds(t));
            Assert.False(monitor.ShouldShedLoad);
        }

        [Fact]
        public void NoCgroupReadingNeverSheds()
        {
            var monitor = new MemoryPressureMonitor(true, new MemoryPressureThresholds(), true, () => null,
                                                    NullLogger<MemoryPressureMonitor>.Instance);
            for (int t = 0; t <= 60; t += 5)
                monitor.Sample(TimeSpan.FromSeconds(t));
            Assert.False(monitor.ShouldShedLoad);
            Assert.Equal(MemoryPressureLevel.Unknown, monitor.Latest.Decision.Level);
        }
    }
}
