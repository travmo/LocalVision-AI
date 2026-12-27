using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

using CodeProject.AI.Server.Backend;

using Xunit;

namespace QueueServiceTests
{
    public class StabilityEventLogTests
    {
        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "lv-events-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public void EventsSurviveANewLogInstance()
        {
            string dir = TempDir();
            try
            {
                var now = new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc);
                var log = new StabilityEventLog(dir, () => now);
                log.Record(StabilityEventLog.ServerStarted);
                log.Record(StabilityEventLog.WorkerExited, "exit code 137: killed", 137, 3600.5);

                var reopened = new StabilityEventLog(dir, () => now).Read();
                Assert.Equal(2, reopened.Count);
                Assert.Equal(StabilityEventLog.ServerStarted, reopened[0].Kind);
                Assert.Equal(137, reopened[1].ExitCode);
                Assert.Equal(3600.5, reopened[1].RanForSeconds);
                Assert.Equal(DateTimeKind.Utc, reopened[1].TimeUtc.Kind);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void RequestsTurnedAwayAreCountedPerMinute()
        {
            string dir = TempDir();
            try
            {
                var now = new DateTime(2026, 12, 27, 6, 0, 10, DateTimeKind.Utc);
                var log = new StabilityEventLog(dir, () => now);
                for (int i = 0; i < 50; i++)
                    log.CountTurnedAway();
                now = now.AddMinutes(1);
                log.CountTurnedAway();
                log.Flush();

                var counts = log.Read().Where(e => e.Kind == StabilityEventLog.RequestsTurnedAway).ToList();
                Assert.Equal(2, counts.Count);
                Assert.Equal(50, counts[0].Count);
                Assert.Equal(new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc), counts[0].TimeUtc);
                Assert.Equal(1, counts[1].Count);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void ACutOffLineIsSkipped()
        {
            string dir = TempDir();
            try
            {
                var now = new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc);
                var log = new StabilityEventLog(dir, () => now);
                log.Record(StabilityEventLog.ServerStarted);
                File.AppendAllText(log.FilePath!, "{\"timeUtc\":\"2026-12-27T06:00");
                log.Record(StabilityEventLog.StartupFailed, "busy GPU");

                var events = log.Read();
                Assert.Equal(new[] { StabilityEventLog.ServerStarted, StabilityEventLog.StartupFailed }, events.Select(e => e.Kind));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void OldEventsAreIgnoredAndLargeFilesRotate()
        {
            string dir = TempDir();
            try
            {
                var now = new DateTime(2026, 12, 27, 6, 0, 0, DateTimeKind.Utc);
                var log = new StabilityEventLog(dir, () => now);
                File.WriteAllText(log.FilePath!, new string(' ', 6 * 1024 * 1024) + "\n");
                log.Record(StabilityEventLog.ServerStarted);
                Assert.True(File.Exists(log.FilePath + ".old"));
                Assert.True(new FileInfo(log.FilePath!).Length < 1024);

                now = now.AddDays(31);
                Assert.Empty(log.Read());
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void NoDataFolderKeepsNothingAndNeverThrows()
        {
            var log = new StabilityEventLog(null);
            log.Record(StabilityEventLog.ServerStarted);
            log.CountTurnedAway();
            Assert.Empty(log.Read());
            Assert.Null(log.FilePath);
        }
    }

    public class StabilityReportTests
    {
        private const long MiB = 1024 * 1024;
        private static readonly DateTime Start = new(2026, 12, 27, 6, 5, 0, DateTimeKind.Utc); // 10:05 PM Pacific on Dec 26
        private static readonly TimeZoneInfo Pacific = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");

        private static List<StabilityResourceRow> Memory(double hours, Func<double, double> mibAt, long limitMiB = 4096)
        {
            var rows = new List<StabilityResourceRow>();
            for (int minute = 0; minute <= hours * 60; minute += 5)
            {
                double mib = mibAt(minute / 60.0);
                rows.Add(new StabilityResourceRow(Start.AddMinutes(minute), (long)(mib * MiB), (long)((mib + 500) * MiB), limitMiB * MiB));
            }
            return rows;
        }

        private static List<StabilityRequestRow> Traffic(double hours, long perMinute = 60, long failuresPerHour = 0)
        {
            var rows = new List<StabilityRequestRow>();
            for (int minute = 0; minute < hours * 60; minute++)
            {
                long failed = minute % 60 == 0 ? failuresPerHour : 0;
                rows.Add(new StabilityRequestRow(Start.AddMinutes(minute), perMinute, perMinute - failed, perMinute * 86, 120));
            }
            return rows;
        }

        private static StabilityEvent Started => new(Start, StabilityEventLog.ServerStarted);

        private static StabilityReportResult Report(double hours, Func<double, double>? mib = null,
                                                    IEnumerable<StabilityEvent>? extra = null, long failuresPerHour = 0)
            => StabilityReport.Build(Memory(hours, mib ?? (_ => 730)), Traffic(hours, 60, failuresPerHour),
                                     new[] { Started }.Concat(extra ?? Array.Empty<StabilityEvent>()),
                                     Start.AddHours(hours), Pacific, new StabilityCriteria());

        private static string StatusOf(StabilityReportResult report, string id) => report.Checks.Single(c => c.Id == id).Status;

        [Fact]
        public void EarlyInTheTestEverythingIsPending()
        {
            var report = Report(10);
            Assert.Equal(StabilityReport.Status.Pending, report.Verdict);
            Assert.Equal(StabilityReport.Status.Pending, StatusOf(report, "running-time"));
            Assert.Equal(StabilityReport.Status.Pending, StatusOf(report, "memory-trend"));
            Assert.Equal(StabilityReport.Status.Manual, StatusOf(report, "plex-transcode"));
            Assert.Equal(Start, report.SinceUtc);
        }

        [Fact]
        public void ASteadyWeekPasses()
        {
            var report = Report(7 * 24 + 1, h => 730 + 20 * Math.Sin(h)); // level, with daily wobble
            Assert.All(report.Checks.Where(c => c.Id != "plex-transcode"),
                       c => Assert.True(c.Status == StabilityReport.Status.Pass, $"{c.Id}: {c.Status} {c.Detail}"));
            Assert.Equal(StabilityReport.Status.Pass, report.Verdict);
        }

        [Fact]
        public void SlowGrowthFailsTheTrendEvenBelowTheLimit()
        {
            var report = Report(5 * 24, h => 730 + 2.5 * h); // +60 MiB a day
            Assert.Equal(StabilityReport.Status.Fail, StatusOf(report, "memory-trend"));
            Assert.Equal(StabilityReport.Status.Fail, report.Verdict);
            Assert.Equal(StabilityReport.Status.Pending, StatusOf(report, "normal-memory")); // still under 70%
        }

        [Fact]
        public void MemoryAboveSeventyPercentFails()
        {
            var report = Report(30, h => h < 20 ? 800 : 3000); // 3000 of 4096 = 73%
            Assert.Equal(StabilityReport.Status.Fail, StatusOf(report, "normal-memory"));
            Assert.Contains("73.2%", report.Checks.Single(c => c.Id == "normal-memory").Detail);
        }

        [Fact]
        public void AnOomKillFailsTwoChecks()
        {
            var exit = new StabilityEvent(Start.AddHours(30), StabilityEventLog.WorkerExited,
                                          "exit code 137: killed", 137, 108000);
            var report = Report(48, extra: new[] { exit });
            Assert.Equal(StabilityReport.Status.Fail, StatusOf(report, "worker-restarts"));
            Assert.Equal(StabilityReport.Status.Fail, StatusOf(report, "oom-kills"));
            Assert.Equal(1, report.Days.Sum(d => d.WorkerRestarts));
            Assert.Contains(report.Events, e => e.ExitCode == 137);
        }

        [Fact]
        public void RequestsTurnedAwayFail()
        {
            var shed = new[]
            {
                new StabilityEvent(Start.AddHours(5), StabilityEventLog.SheddingStarted, "3300 MiB"),
                new StabilityEvent(Start.AddHours(5), StabilityEventLog.RequestsTurnedAway, Count: 12),
                new StabilityEvent(Start.AddHours(5.1), StabilityEventLog.SheddingStopped),
            };
            var report = Report(10, extra: shed);
            Assert.Equal(StabilityReport.Status.Fail, StatusOf(report, "no-requests-turned-away"));
            Assert.Equal(12, report.Days.Sum(d => d.TurnedAway));
            Assert.DoesNotContain(report.Events, e => e.Kind == StabilityEventLog.RequestsTurnedAway); // counts stay in the table
        }

        [Fact]
        public void FailedRequestsBelowTheTargetFail()
        {
            var report = Report(10, failuresPerHour: 10); // 10 of 3600 an hour = 99.72%
            Assert.Equal(StabilityReport.Status.Fail, StatusOf(report, "success-rate"));
        }

        [Fact]
        public void DaysFollowTheOperatorsTimeZone()
        {
            var report = Report(26); // 10:05 PM Dec 26 to 12:05 AM Dec 28, Pacific
            Assert.Equal(new[] { "2026-12-26", "2026-12-27", "2026-12-28" }, report.Days.Select(d => d.Date));
            Assert.Equal(2 * 60 * 60 - 5 * 60, report.Days[0].Requests); // 115 minutes on the first evening
            Assert.Equal(86, report.Days[1].AverageLatencyMs);
            Assert.Equal(730, report.Days[1].AverageMemoryMiB);
        }

        [Fact]
        public void TheWindowStartsAtTheLatestServerStart()
        {
            var restartedAt = Start.AddHours(20);
            var report = Report(30, extra: new[] { new StabilityEvent(restartedAt, StabilityEventLog.ServerStarted) });
            Assert.Equal(restartedAt, report.SinceUtc);
            Assert.Contains("0.4 of 7 days", report.Checks.Single(c => c.Id == "running-time").Detail);
        }

        [Fact]
        public void ArchiveRowsPreferWorkingSetOverUsage()
        {
            using var doc = JsonDocument.Parse("""
                {"schemaVersion":1,
                 "resources":[{"timestampUtc":"2026-12-27T06:10:00Z","cgroupMemoryBytes":1300000000,"cgroupWorkingSetBytes":760000000,"cgroupMemoryLimitBytes":4294967296},
                              {"timestampUtc":"2026-12-27T06:11:00Z","cgroupMemoryBytes":1200000000,"cgroupMemoryLimitBytes":4294967296}],
                 "performance":[{"series":"objectdetection_queue/custom","minuteUtc":"2026-12-27T06:10:00Z","requests":60,"successes":60,"totalMs":5160,"maxMs":95}]}
                """);
            var (resources, requests) = StabilityReport.ParseBatch(doc.RootElement);
            Assert.Equal(760000000, resources[0].MemoryBytes);
            Assert.Equal(1200000000, resources[1].MemoryBytes); // older archives: usage only
            Assert.Equal(60, requests.Single().Requests);
            Assert.Equal(DateTimeKind.Utc, resources[0].TimestampUtc.Kind);
        }

        [Fact]
        public void CsvHasOneRowPerDay()
        {
            string csv = StabilityReport.ToCsv(Report(26));
            string[] lines = csv.TrimEnd('\n').Split('\n');
            Assert.StartsWith("date,average_memory_mib,", lines[0]);
            Assert.Equal(4, lines.Length);
            Assert.StartsWith("2026-12-27,730,730,17.8,86400,100,86,120,0,0", lines[2]);
        }
    }
}
