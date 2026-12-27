using System.Threading;
using System.Threading.Tasks;

using CodeProject.AI.SDK.Utils;

using Xunit;

namespace CodeProject.AI.SDK.Tests
{
    public class RestartGateTests
    {
        [Fact]
        public void OnlyOneRoutineRunsAtATime()
        {
            var gate = new RestartGate();
            Assert.True(gate.TryBegin());
            Assert.True(gate.IsRunning);
            Assert.False(gate.TryBegin());
        }

        [Fact]
        public void AQuietRunEndsWithoutAnotherRun()
        {
            var gate = new RestartGate();
            Assert.True(gate.TryBegin());
            Assert.False(gate.End());
            Assert.False(gate.IsRunning);
            Assert.True(gate.TryBegin());
        }

        [Fact]
        public void ARequestWhileRunningIsNotLost()
        {
            // The race from the review: the new worker exits while the routine that started it is
            // still finishing. Its restart request must survive.
            var gate = new RestartGate();
            Assert.True(gate.TryBegin());   // routine running
            Assert.False(gate.TryBegin());  // worker exits: request recorded
            Assert.True(gate.End());        // routine finishing sees it
            Assert.True(gate.TryBegin());   // and runs again
            Assert.False(gate.End());
        }

        [Fact]
        public void ConcurrentRequestsAreAlwaysServed()
        {
            // Many exits racing with routines ending: after the dust settles, every request was
            // followed by a run that began after it.
            var gate = new RestartGate();
            long requests = 0, servedUpTo = 0;
            int running = 0, overlaps = 0;

            void RunRoutine()
            {
                while (true)
                {
                    if (Interlocked.Increment(ref running) > 1)
                        Interlocked.Increment(ref overlaps);
                    long seen = Interlocked.Read(ref requests);
                    InterlockedMax(ref servedUpTo, seen);
                    Thread.SpinWait(50);
                    Interlocked.Decrement(ref running);
                    if (!gate.End() || !gate.TryBegin())
                        return;
                }
            }

            Parallel.For(0, 20000, _ =>
            {
                Interlocked.Increment(ref requests);
                if (gate.TryBegin())
                    RunRoutine();
            });

            Assert.Equal(0, overlaps);
            Assert.False(gate.IsRunning);
            Assert.Equal(Interlocked.Read(ref requests), Interlocked.Read(ref servedUpTo));
        }

        private static void InterlockedMax(ref long target, long value)
        {
            long current;
            while ((current = Interlocked.Read(ref target)) < value)
                if (Interlocked.CompareExchange(ref target, value, current) == current)
                    return;
        }
    }
}
