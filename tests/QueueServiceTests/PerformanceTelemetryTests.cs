using System;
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

        private sealed class TestClock : TimeProvider
        {
            private DateTimeOffset _now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
            public override DateTimeOffset GetUtcNow() => _now;
            public void Advance(int minutes) => _now = _now.AddMinutes(minutes);
        }

        private static JsonElement HistoryPoints(PerformanceTelemetry telemetry, string key, int minutes)
            => JsonSerializer.SerializeToElement(telemetry.History(key, minutes)).GetProperty("points");

        [Fact]
        public void HistoryAggregatesByMinuteAndKeepsSeriesSeparate()
        {
            var clock = new TestClock();
            var telemetry = new PerformanceTelemetry(clock);
            telemetry.Record("general", true, 100);
            telemetry.Record("GENERAL", false, 300);
            telemetry.Record("combined", true, 500);
            clock.Advance(2);
            telemetry.Record("general", true, 200);

            var points = HistoryPoints(telemetry, "general", 3);
            Assert.Equal(2, points.GetArrayLength());
            Assert.Equal(new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc),
                points[0].GetProperty("minuteUtc").GetDateTime());
            Assert.Equal(2L, points[0].GetProperty("requests").GetInt64());
            Assert.Equal(1L, points[0].GetProperty("successes").GetInt64());
            Assert.Equal(1L, points[0].GetProperty("failures").GetInt64());
            Assert.Equal(200.0, points[0].GetProperty("meanMs").GetDouble());
            Assert.Equal(300L, points[0].GetProperty("maxMs").GetInt64());
            Assert.Equal(1L, points[1].GetProperty("requests").GetInt64());
            Assert.Equal(500.0, HistoryPoints(telemetry, "combined", 3)[0].GetProperty("meanMs").GetDouble());
            Assert.Equal(1, HistoryPoints(telemetry, "general", 2).GetArrayLength());
            Assert.Equal(0, HistoryPoints(telemetry, "missing", 60).GetArrayLength());
        }

        [Fact]
        public void HistoryExpiresAfter24HoursWithoutResettingLifetimeCounts()
        {
            var clock = new TestClock();
            var telemetry = new PerformanceTelemetry(clock);
            telemetry.Record("general", true, 100);
            clock.Advance(1439);
            Assert.Equal(1, HistoryPoints(telemetry, "general", 1440).GetArrayLength());
            clock.Advance(1);
            Assert.Equal(0, HistoryPoints(telemetry, "general", 1440).GetArrayLength());
            telemetry.Record("general", false, 250);
            var points = HistoryPoints(telemetry, "general", 1440);
            Assert.Equal(1, points.GetArrayLength());
            Assert.Equal(1L, points[0].GetProperty("requests").GetInt64());
            Assert.Equal(250.0, points[0].GetProperty("meanMs").GetDouble());
            Assert.Equal(2L, Series(telemetry).GetProperty("general").GetProperty("requests").GetInt64());
        }

        [Fact]
        public void HistoryClampsWindowAndDoesNotExposeMutableState()
        {
            var clock = new TestClock();
            var telemetry = new PerformanceTelemetry(clock);
            telemetry.Record("general", true, 10);
            var old = telemetry.History("general", 100000);
            telemetry.Record("general", true, 20);
            var snapshot = JsonSerializer.SerializeToElement(old);
            Assert.Equal(1440, snapshot.GetProperty("windowMinutes").GetInt32());
            Assert.Equal(1L, snapshot.GetProperty("points")[0].GetProperty("requests").GetInt64());
            Assert.Equal(1, JsonSerializer.SerializeToElement(telemetry.History("general", 0))
                .GetProperty("windowMinutes").GetInt32());
        }
    }
}
