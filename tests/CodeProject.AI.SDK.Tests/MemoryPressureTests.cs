using System;
using System.Collections.Generic;

using CodeProject.AI.SDK.Utils;

using Xunit;

namespace CodeProject.AI.SDK.Tests
{
    public class MemoryPressureTests
    {
        private static Func<string, string?> Env(Dictionary<string, string> values)
            => name => values.TryGetValue(name, out string? value) ? value : null;

        private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

        [Fact]
        public void DefaultsMatchTheDocumentedTargets()
        {
            var t = MemoryPressureThresholds.FromEnvironment(Env(new()));
            Assert.Equal((70, 80, 85, 92, 30),
                         (t.ElevatedPercent, t.HighPercent, t.CriticalPercent, t.EmergencyPercent, t.SustainSeconds));
        }

        [Fact]
        public void ThresholdsComeFromTheEnvironment()
        {
            var t = MemoryPressureThresholds.FromEnvironment(Env(new()
            {
                [MemoryPressureThresholds.ElevatedVariable]  = "60",
                [MemoryPressureThresholds.HighVariable]      = "75",
                [MemoryPressureThresholds.CriticalVariable]  = "82",
                [MemoryPressureThresholds.EmergencyVariable] = "95",
                [MemoryPressureThresholds.SustainVariable]   = "45",
            }));
            Assert.Equal((60, 75, 82, 95, 45),
                         (t.ElevatedPercent, t.HighPercent, t.CriticalPercent, t.EmergencyPercent, t.SustainSeconds));
        }

        [Theory]
        [InlineData("85", "80")]   // shed above restart
        [InlineData("80", "80")]   // equal
        public void OutOfOrderThresholdsFallBackToAllDefaults(string shed, string recover)
        {
            var t = MemoryPressureThresholds.FromEnvironment(Env(new()
            {
                [MemoryPressureThresholds.HighVariable]     = shed,
                [MemoryPressureThresholds.CriticalVariable] = recover,
            }));
            Assert.Equal(new MemoryPressureThresholds(), t);
        }

        [Theory]
        [InlineData("0")]
        [InlineData("100")]
        [InlineData("abc")]
        public void AnInvalidValueUsesItsOwnDefault(string shed)
        {
            var t = MemoryPressureThresholds.FromEnvironment(Env(new()
            {
                [MemoryPressureThresholds.HighVariable] = shed,
            }));
            Assert.Equal(80, t.HighPercent);
        }

        [Theory]
        [InlineData(null, true)]
        [InlineData("", true)]
        [InlineData("on", true)]
        [InlineData("off", false)]
        [InlineData("OFF", false)]
        [InlineData("false", false)]
        [InlineData("0", false)]
        public void ProtectionCanBeTurnedOff(string? value, bool expected)
        {
            var env = new Dictionary<string, string>();
            if (value is not null)
                env[MemoryPressureThresholds.ProtectionVariable] = value;
            Assert.Equal(expected, MemoryPressureThresholds.IsProtectionEnabled(Env(env)));
        }

        [Theory]
        [InlineData(null, MemoryPressureLevel.Unknown)]
        [InlineData(10.0, MemoryPressureLevel.Normal)]
        [InlineData(69.9, MemoryPressureLevel.Normal)]
        [InlineData(70.0, MemoryPressureLevel.Elevated)]
        [InlineData(80.0, MemoryPressureLevel.High)]
        [InlineData(85.0, MemoryPressureLevel.Critical)]
        [InlineData(92.0, MemoryPressureLevel.Emergency)]
        [InlineData(100.0, MemoryPressureLevel.Emergency)]
        public void LevelsFollowThresholds(double? percent, MemoryPressureLevel expected)
            => Assert.Equal(expected, new MemoryPressureThresholds().LevelFor(percent));

        [Fact]
        public void ABriefSpikeDoesNothing()
        {
            var tracker = new MemoryPressureTracker(new MemoryPressureThresholds());
            Assert.False(tracker.Update(50, S(0)).ShedLoad);
            var spike = tracker.Update(88, S(5));
            Assert.Equal(MemoryPressureLevel.Critical, spike.Level);
            Assert.False(spike.ShedLoad);
            Assert.False(spike.Recover);
            Assert.False(tracker.Update(60, S(10)).ShedLoad);
            Assert.False(tracker.Update(88, S(15)).ShedLoad); // the clock restarted after the dip
        }

        [Fact]
        public void SustainedHighShedsLoadButDoesNotRestart()
        {
            var tracker = new MemoryPressureTracker(new MemoryPressureThresholds());
            for (int t = 0; t < 30; t += 5)
                Assert.False(tracker.Update(81, S(t)).ShedLoad);

            var decision = tracker.Update(81, S(30));
            Assert.True(decision.ShedLoad);
            Assert.False(decision.Recover);

            Assert.False(tracker.Update(75, S(35)).ShedLoad); // stops as soon as it drops
        }

        [Fact]
        public void SustainedCriticalRestartsAfterSheddingStarted()
        {
            var tracker = new MemoryPressureTracker(new MemoryPressureThresholds());
            tracker.Update(81, S(0));                          // High since 0
            Assert.True(tracker.Update(86, S(30)).ShedLoad);   // shedding; critical since 30
            Assert.False(tracker.Update(86, S(55)).Recover);
            var decision = tracker.Update(86, S(60));
            Assert.True(decision.Recover);
            Assert.False(decision.Emergency);
        }

        [Fact]
        public void EmergencyNeedsTwoReadingsInARow()
        {
            var tracker = new MemoryPressureTracker(new MemoryPressureThresholds());
            Assert.False(tracker.Update(95, S(0)).Recover);
            var decision = tracker.Update(93, S(5));
            Assert.True(decision.Recover);
            Assert.True(decision.Emergency);
            Assert.True(decision.ShedLoad);

            tracker.Reset();
            Assert.False(tracker.Update(95, S(10)).Recover);
            tracker.Update(70, S(15));
            Assert.False(tracker.Update(95, S(20)).Recover);
        }

        [Fact]
        public void NoReadingNeverActs()
        {
            var tracker = new MemoryPressureTracker(new MemoryPressureThresholds());
            for (int t = 0; t < 600; t += 5)
            {
                var decision = tracker.Update(null, S(t));
                Assert.Equal(MemoryPressureLevel.Unknown, decision.Level);
                Assert.False(decision.ShedLoad || decision.Recover);
            }
        }

        [Fact]
        public void TheOriginalUnraidOomWouldBeCaughtByContainerMemory()
        {
            // Dec 14 trial: 4 GiB limit, about 0.9 GiB outside the worker. The old worker-only
            // check fired at 3.2 GiB of worker memory, which is 4.1 GiB for the container: too late.
            const double limitMiB = 4096, otherMiB = 900;
            var tracker = new MemoryPressureTracker(new MemoryPressureThresholds());
            MemoryPressureDecision decision = default;
            double workerMiB = 1200;
            for (int t = 0; !decision.Recover; t += 5)
            {
                workerMiB += 15; // steady growth
                decision = tracker.Update((workerMiB + otherMiB) * 100 / limitMiB, S(t));
                Assert.True(workerMiB + otherMiB < limitMiB, "the container ran out before recovery");
            }

            Assert.True(workerMiB < 0.8 * limitMiB, "recovery came before the old worker-only budget");
        }
    }
}
