using System;
using System.IO;
using System.Text.Json;
using CodeProject.AI.Server.Backend;
using Xunit;

namespace QueueServiceTests
{
    public class TelemetryArchiveTests
    {
        [Fact]
        public void ArchivesRawMinuteTotalsWithoutResettingLiveCounters()
        {
            var clock = new FixedClock();
            var telemetry = new PerformanceTelemetry(clock);
            telemetry.RecordVision("general", true, 100);
            telemetry.RecordVision("GENERAL", false, 300);
            long minute = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
            var rows = JsonSerializer.SerializeToElement(telemetry.ArchiveMinutes(minute, minute + 1));
            Assert.Equal(1, rows.GetArrayLength());
            Assert.Equal(2L, rows[0].GetProperty("requests").GetInt64());
            Assert.Equal(1L, rows[0].GetProperty("successes").GetInt64());
            Assert.Equal(400L, rows[0].GetProperty("totalMs").GetInt64());
            Assert.Equal(300L, rows[0].GetProperty("maxMs").GetInt64());
            Assert.Empty(telemetry.ArchiveMinutes(minute - 1, minute));
            Assert.Throws<ArgumentOutOfRangeException>(() => telemetry.ArchiveMinutes(minute, minute + 6));
            Assert.Equal(2L, JsonSerializer.SerializeToElement(telemetry.Snapshot())
                .GetProperty("visionTotals").GetProperty("requests").GetInt64());
        }

        [Fact]
        public void StoreIsIdempotentAcrossInstancesAndPrunesOnlyOwnedExpiredFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            try
            {
                var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
                long minute = now.ToUnixTimeSeconds() / 60;
                var session = Guid.NewGuid();
                var store = new TelemetryArchiveStore(dir);
                store.Write(session, minute, new { requests = 1 });
                var reopened = new TelemetryArchiveStore(dir);
                reopened.Write(session, minute, new { requests = 2 });
                string path = Assert.Single(Directory.GetFiles(dir, "*.json"));
                using (var json = JsonDocument.Parse(File.ReadAllText(path)))
                    Assert.Equal(2, json.RootElement.GetProperty("requests").GetInt32());
                reopened.Write(session, minute - 31 * 1440, new { requests = 3 });
                File.WriteAllText(Path.Combine(dir, "unrelated.json"), "{}");
                reopened.Prune(now.UtcDateTime);
                Assert.True(File.Exists(path));
                Assert.True(File.Exists(Path.Combine(dir, "unrelated.json")));
                Assert.Equal(2, Directory.GetFiles(dir).Length);
                Assert.Throws<IOException>(() => reopened.Write(session, minute + 1, new { data = new string('x', 1024 * 1024) }));
                Assert.Equal(2, Directory.GetFiles(dir).Length);
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        private sealed class FixedClock : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        }
    }
}
