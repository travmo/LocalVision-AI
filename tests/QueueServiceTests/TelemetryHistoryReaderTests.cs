using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using CodeProject.AI.Server.Backend;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace QueueServiceTests
{
    public class TelemetryHistoryReaderTests
    {
        [Fact]
        public void ReadsLegacyBatchesAndExcludesLiveCoverage()
        {
            string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            try
            {
                var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                    { ["ApplicationDataDir"] = dir }).Build();
                var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
                var old = now.AddMinutes(-20);
                var recent = now.AddMinutes(-2);
                var store = new TelemetryArchiveStore(Path.Combine(dir, "telemetry-archive-v1"));
                void Write(DateTime stamp)
                {
                    store.Write(Guid.NewGuid(), new DateTimeOffset(stamp).ToUnixTimeSeconds()/60, new
                    {
                        schemaVersion = 1,
                        performance = new[] { new { series = "general", minuteUtc = stamp, requests = 2L,
                            successes = 1L, totalMs = 300L, maxMs = 200L } },
                        resources = new[] { new { timestampUtc = stamp, workingSetBytes = 100L } }
                    });
                }
                Write(old);
                Write(recent);
                var reader = new TelemetryHistoryReader(config);
                var result = JsonSerializer.SerializeToElement(reader.Read("general", 60, now, now.AddMinutes(-10), CancellationToken.None));
                var point = result.GetProperty("latency")[0];
                Assert.Equal(1, result.GetProperty("latency").GetArrayLength());
                Assert.Equal(150.0, point.GetProperty("meanMs").GetDouble());
                Assert.Equal(1L, point.GetProperty("failures").GetInt64());
                Assert.Equal(JsonValueKind.Null, result.GetProperty("resources")[0].GetProperty("workerWorkingSetBytes").ValueKind);
                Assert.Equal("general", result.GetProperty("series")[0].GetString());
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }
    }
}
