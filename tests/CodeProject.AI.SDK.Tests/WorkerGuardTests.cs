using System;

using CodeProject.AI.SDK.Common;
using CodeProject.AI.SDK.Utils;

using Xunit;

namespace CodeProject.AI.SDK.Tests
{
    public class WorkerGuardTests
    {
        [Theory]
        [InlineData("4294967296\n", 4294967296L)]
        [InlineData(" 1073741824 ", 1073741824L)]
        public void ReadsACgroupLimit(string text, long expected)
            => Assert.Equal(expected, WorkerGuard.ParseCgroupMemoryLimit(text));

        [Theory]
        [InlineData("max\n")]
        [InlineData("9223372036854771712")] // cgroup v1 "unlimited"
        [InlineData("")]
        [InlineData(null)]
        [InlineData("0")]
        [InlineData("-1")]
        [InlineData("4G")]
        public void TreatsMissingOrUnlimitedAsNoLimit(string? text)
            => Assert.Null(WorkerGuard.ParseCgroupMemoryLimit(text));

        [Fact]
        public void BudgetIsAShareOfTheLimit()
        {
            long gib4 = 4L * 1024 * 1024 * 1024;
            Assert.Equal((long)(gib4 * 0.8), WorkerGuard.MemoryBudget(gib4, 80));
            Assert.Null(WorkerGuard.MemoryBudget(null, 80));
            Assert.Null(WorkerGuard.MemoryBudget(gib4, 0));
            Assert.Null(WorkerGuard.MemoryBudget(gib4, 100));
        }

        [Fact]
        public void TheOomKillFromTheUnraidTrialWouldHaveBeenCaughtFirst()
        {
            // Dec 14: the worker was killed at about 3.4 GB resident under a 4 GiB limit.
            long? budget = WorkerGuard.MemoryBudget(4L * 1024 * 1024 * 1024, 80);
            Assert.True(WorkerGuard.IsOverMemoryBudget(3_410_744L * 1024, budget));
            Assert.False(WorkerGuard.IsOverMemoryBudget(900L * 1024 * 1024, budget));
            Assert.False(WorkerGuard.IsOverMemoryBudget(long.MaxValue, null));
        }

        [Fact]
        public void StallNeedsARunningInferencePastTheLimit()
        {
            const long frequency = 1_000;
            var limit = TimeSpan.FromSeconds(30);
            Assert.False(WorkerGuard.IsStalled(0, 999_999, frequency, limit));          // idle
            Assert.False(WorkerGuard.IsStalled(1_000, 1_000 + 29_999, frequency, limit));
            Assert.True(WorkerGuard.IsStalled(1_000, 1_000 + 30_000, frequency, limit));
            Assert.False(WorkerGuard.IsStalled(1_000, 900_000, frequency, TimeSpan.Zero));
        }

        [Fact]
        public void RestartDelaysGrowAndThenHold()
        {
            Assert.Equal(TimeSpan.FromSeconds(5), WorkerGuard.RestartDelay(0));
            Assert.Equal(TimeSpan.FromSeconds(15), WorkerGuard.RestartDelay(1));
            Assert.Equal(TimeSpan.FromMinutes(5), WorkerGuard.RestartDelay(5));
            Assert.Equal(TimeSpan.FromMinutes(5), WorkerGuard.RestartDelay(500));
            Assert.Equal(TimeSpan.FromSeconds(5), WorkerGuard.RestartDelay(-1));
        }

        [Theory]
        [InlineData("45", 45)]
        [InlineData("4", 30)]
        [InlineData("601", 30)]
        [InlineData("abc", 30)]
        [InlineData(null, 30)]
        public void SettingsOutsideTheirRangeUseTheDefault(string? value, int expected)
            => Assert.Equal(expected, WorkerGuard.ReadSetting(value, 30, 5, 600));

        [Fact]
        public void ExitCodesAreExplained()
        {
            Assert.Contains("out of memory", WorkerGuard.DescribeExitCode(137));
            Assert.Contains("stalled", WorkerGuard.DescribeExitCode(Constants.ExitStalled));
            Assert.Contains("memory reached", WorkerGuard.DescribeExitCode(Constants.ExitMemory));
            Assert.Contains("signal 6", WorkerGuard.DescribeExitCode(134));
            Assert.Equal("exit code unknown", WorkerGuard.DescribeExitCode(null));
        }
    }
}
