using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CodeProject.AI.Server.Backend;
using Xunit;

namespace QueueServiceTests
{
    public class PerformanceTelemetryTests
    {
        private static JsonElement Series(PerformanceTelemetry telemetry)
        {
            return JsonSerializer.SerializeToElement(telemetry.Snapshot()).GetProperty("series");
        }

        [Fact]
        public void EmptySnapshotHasNoSeries()
        {
            Assert.Empty(Series(new PerformanceTelemetry()).EnumerateObject());
        }

        [Fact]
        public void RecordsCountsAndLatencyUpperBounds()
        {
            var telemetry = new PerformanceTelemetry();
            for (int i = 0; i < 95; i++) telemetry.Record("general", true, 80);
            for (int i = 0; i < 4; i++) telemetry.Record("GENERAL", true, 210);
            telemetry.Record("general", false, 900);
            var stats = Series(telemetry).GetProperty("general");
            Assert.Equal(100L, stats.GetProperty("requests").GetInt64());
            Assert.Equal(99L, stats.GetProperty("successes").GetInt64());
            Assert.Equal(1L, stats.GetProperty("failures").GetInt64());
            Assert.Equal(93.4, stats.GetProperty("meanMs").GetDouble(), 6);
            Assert.Equal(100L, stats.GetProperty("p95UpperBoundMs").GetInt64());
            Assert.Equal(250L, stats.GetProperty("p99UpperBoundMs").GetInt64());
            Assert.Equal(900L, stats.GetProperty("maxMs").GetInt64());
        }

        [Fact]
        public void ConcurrentRequestsDoNotLoseCounts()
        {
            var telemetry = new PerformanceTelemetry();
            Parallel.For(0, 10000, i =>
            {
                telemetry.Record("general", i % 2 == 0, 100);
                if (i % 100 == 0) telemetry.Snapshot();
            });
            var stats = Series(telemetry).GetProperty("general");
            Assert.Equal(10000L, stats.GetProperty("requests").GetInt64());
            Assert.Equal(5000L, stats.GetProperty("successes").GetInt64());
            Assert.Equal(5000L, stats.GetProperty("failures").GetInt64());
        }

        [Fact]
        public void CapsSeriesAndAggregatesOverflow()
        {
            var telemetry = new PerformanceTelemetry();
            for (int i = 0; i < 1000; i++) telemetry.Record("model-" + i, true, 25);
            telemetry.Record(new string('x', 101), false, 10);
            var series = Series(telemetry);
            Assert.Equal(65, series.EnumerateObject().Count());
            Assert.Equal(937L, series.GetProperty("(other)").GetProperty("requests").GetInt64());
            Assert.Equal(1L, series.GetProperty("(other)").GetProperty("failures").GetInt64());
        }

        [Fact]
        public void SnapshotIsDetachedAndExtremeLatenciesAreHandled()
        {
            var telemetry = new PerformanceTelemetry();
            telemetry.Record("general", true, -1);
            var before = telemetry.Snapshot();
            telemetry.Record("general", false, 45000);
            Assert.Equal(1L, JsonSerializer.SerializeToElement(before).GetProperty("series")
                .GetProperty("general").GetProperty("requests").GetInt64());
            var stats = Series(telemetry).GetProperty("general");
            Assert.Equal(22500.0, stats.GetProperty("meanMs").GetDouble());
            Assert.Equal(45000L, stats.GetProperty("p99UpperBoundMs").GetInt64());
        }
    }
}
