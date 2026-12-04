using System;
using System.Linq;
using System.Text.Json;
using CodeProject.AI.Server.Backend;
using Xunit;

namespace QueueServiceTests
{
    public class WorkerMemoryTrendTests
    {
        private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        private static object Row(DateTime stamp, int pid, long bytes) => new
        {
            timestampUtc = stamp,
            workers = new[] { new { moduleId = "worker", pid, startedUtc = Now.AddDays(-8), workingSetBytes = bytes } }
        };

        [Theory]
        [InlineData(false, "no-threshold-exceeded")]
        [InlineData(true, "growth-advisory")]
        public void UsesContinuousIdentityAndRobustHourlyMedians(bool growing, string expected)
        {
            const long mib = 1048576;
            var live = JsonSerializer.SerializeToElement(new { points = new[] { Row(Now, 45, 1024*mib) } });
            var trends = new WorkerMemoryTrends(live, Now);
            for (int i = 1; i <= 6*1440; i++)
            {
                long bytes = growing ? (1024 - i/1440*96)*mib : 1024*mib;
                trends.Add(JsonSerializer.SerializeToElement(Row(Now.AddMinutes(-i), 45, bytes)));
                trends.Add(JsonSerializer.SerializeToElement(Row(Now.AddMinutes(-i), 99, 9000*mib)));
            }
            var result = JsonSerializer.SerializeToElement(trends.Describe(false)).GetProperty("workers")[0];
            Assert.Equal(expected, result.GetProperty("state").GetString());
            Assert.Equal(8641, result.GetProperty("sampleCount").GetInt32());
        }

        [Fact]
        public void ShortHistoryIsNotCalledHealthy()
        {
            var live = JsonSerializer.SerializeToElement(new { points = new[] { Row(Now, 45, 100) } });
            var trends = new WorkerMemoryTrends(live, Now);
            var result = JsonSerializer.SerializeToElement(trends.Describe(false)).GetProperty("workers")[0];
            Assert.Equal("insufficient-data", result.GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, result.GetProperty("mibPerDay").ValueKind);
        }
    }
}
