using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>One minute of resource data from the telemetry archive.</summary>
    public readonly record struct StabilityResourceRow(DateTime TimestampUtc, long? WorkingSetBytes,
                                                        long? UsageBytes, long? LimitBytes)
    {
        /// <summary>Working set when recorded; older archives only have usage, which includes cache.</summary>
        public long? MemoryBytes => WorkingSetBytes ?? UsageBytes;
    }

    /// <summary>One minute of request counts for one series from the telemetry archive.</summary>
    public readonly record struct StabilityRequestRow(DateTime MinuteUtc, long Requests, long Successes,
                                                       long TotalMs, long MaxMs);

    /// <summary>The thresholds a soak test is judged against.</summary>
    /// <param name="Days">How long it must run.</param>
    /// <param name="NormalPercent">Memory must stay below this share of the limit.</param>
    /// <param name="TrendPercent">The last day may be at most this much above the second day.</param>
    /// <param name="SuccessPercent">The share of requests that must succeed.</param>
    public sealed record StabilityCriteria(int Days = 7, double NormalPercent = 70, double TrendPercent = 10,
                                           double SuccessPercent = 99.9);

    /// <summary>
    /// Builds the soak-test report: one row per local day and a pass, fail or pending verdict for
    /// each criterion, from the telemetry archive and the stability event log. The window starts
    /// at the most recent server start, because a container restart restarts the test.
    /// </summary>
    public static class StabilityReport
    {
        private const double MiB = 1024 * 1024;

        /// <summary>Pass, fail, pending (not enough time yet) or manual (needs a person).</summary>
        public static class Status
        {
            /// <summary>Met.</summary>
            public const string Pass = "pass";
            /// <summary>Not met.</summary>
            public const string Fail = "fail";
            /// <summary>Not enough data yet.</summary>
            public const string Pending = "pending";
            /// <summary>Can't be measured here.</summary>
            public const string Manual = "manual";
        }

        /// <summary>Reads the resource and request rows from one archive batch.</summary>
        public static (List<StabilityResourceRow> Resources, List<StabilityRequestRow> Requests) ParseBatch(JsonElement root)
        {
            var resources = new List<StabilityResourceRow>();
            var requests  = new List<StabilityRequestRow>();

            if (root.TryGetProperty("resources", out JsonElement res) && res.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement row in res.EnumerateArray())
                {
                    if (!row.TryGetProperty("timestampUtc", out JsonElement t) || !t.TryGetDateTime(out DateTime time))
                        continue;
                    resources.Add(new StabilityResourceRow(time.ToUniversalTime(), Long(row, "cgroupWorkingSetBytes"),
                                                           Long(row, "cgroupMemoryBytes"), Long(row, "cgroupMemoryLimitBytes")));
                }
            }

            if (root.TryGetProperty("performance", out JsonElement perf) && perf.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement row in perf.EnumerateArray())
                {
                    if (!row.TryGetProperty("minuteUtc", out JsonElement m) || !m.TryGetDateTime(out DateTime minute))
                        continue;
                    requests.Add(new StabilityRequestRow(minute.ToUniversalTime(), Long(row, "requests") ?? 0,
                                                         Long(row, "successes") ?? 0, Long(row, "totalMs") ?? 0,
                                                         Long(row, "maxMs") ?? 0));
                }
            }

            return (resources, requests);
        }

        /// <summary>Builds the report.</summary>
        /// <param name="resources">Archived resource rows (any order, may span several sessions).</param>
        /// <param name="requests">Archived request rows.</param>
        /// <param name="events">Stability events, oldest first or in any order.</param>
        /// <param name="nowUtc">The current time.</param>
        /// <param name="zone">The time zone that defines a day.</param>
        /// <param name="criteria">The thresholds.</param>
        /// <param name="sinceUtc">Start of the window; defaults to the most recent server start.</param>
        public static StabilityReportResult Build(IEnumerable<StabilityResourceRow> resources,
                                                  IEnumerable<StabilityRequestRow> requests,
                                                  IEnumerable<StabilityEvent> events, DateTime nowUtc,
                                                  TimeZoneInfo zone, StabilityCriteria criteria,
                                                  DateTime? sinceUtc = null)
        {
            var allEvents = events.OrderBy(e => e.TimeUtc).ToList();
            DateTime? lastStart = allEvents.LastOrDefault(e => e.Kind == StabilityEventLog.ServerStarted)?.TimeUtc;
            DateTime start = sinceUtc ?? lastStart ?? nowUtc;

            var memory = resources.Where(r => r.TimestampUtc >= start && r.TimestampUtc <= nowUtc && r.MemoryBytes is not null)
                                  .OrderBy(r => r.TimestampUtc).ToList();
            var traffic = requests.Where(r => r.MinuteUtc >= start && r.MinuteUtc <= nowUtc).ToList();
            var windowEvents = allEvents.Where(e => e.TimeUtc >= start && e.TimeUtc <= nowUtc).ToList();

            // Days, in the operator's zone.
            var days = new List<StabilityDay>();
            DateTime firstDay = TimeZoneInfo.ConvertTimeFromUtc(start, zone).Date;
            DateTime lastDay  = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone).Date;
            for (DateTime day = firstDay; day <= lastDay; day = day.AddDays(1))
            {
                bool InDay(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, zone).Date == day;
                var dayMemory  = memory.Where(r => InDay(r.TimestampUtc)).ToList();
                var dayTraffic = traffic.Where(r => InDay(r.MinuteUtc)).ToList();
                var dayEvents  = windowEvents.Where(e => InDay(e.TimeUtc)).ToList();

                long requestsTotal = dayTraffic.Sum(r => r.Requests);
                long successes     = dayTraffic.Sum(r => r.Successes);
                days.Add(new StabilityDay(
                    Date: day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    AverageMemoryMiB: dayMemory.Count == 0 ? null : Round(dayMemory.Average(r => (double)r.MemoryBytes!.Value) / MiB, 0),
                    PeakMemoryMiB: dayMemory.Count == 0 ? null : Round(dayMemory.Max(r => r.MemoryBytes!.Value) / MiB, 0),
                    PeakPercentOfLimit: PeakPercent(dayMemory),
                    Requests: requestsTotal,
                    SuccessPercent: requestsTotal == 0 ? null : Round(successes * 100.0 / requestsTotal, 3),
                    AverageLatencyMs: requestsTotal == 0 ? null : Round(dayTraffic.Sum(r => r.TotalMs) / (double)requestsTotal, 0),
                    MaxLatencyMs: dayTraffic.Count == 0 ? null : dayTraffic.Max(r => r.MaxMs),
                    WorkerRestarts: dayEvents.Count(e => e.Kind == StabilityEventLog.WorkerExited),
                    TurnedAway: dayEvents.Where(e => e.Kind == StabilityEventLog.RequestsTurnedAway).Sum(e => e.Count ?? 0)));
            }

            // Criteria.
            var checks = new List<StabilityCheck>();
            TimeSpan ran = nowUtc - start;
            TimeSpan needed = TimeSpan.FromDays(criteria.Days);
            checks.Add(new StabilityCheck("running-time", $"{criteria.Days} days without a container restart",
                ran >= needed ? Status.Pass : Status.Pending,
                $"{ran.TotalDays:0.0} of {criteria.Days} days since {(lastStart is null && sinceUtc is null ? "the report began" : "the server started")}"));

            var exits = windowEvents.Where(e => e.Kind == StabilityEventLog.WorkerExited).ToList();
            checks.Add(new StabilityCheck("worker-restarts", "No unexpected worker restarts",
                exits.Count == 0 ? (ran >= needed ? Status.Pass : Status.Pending) : Status.Fail,
                exits.Count == 0 ? "none" : string.Join("; ", exits.Select(e => $"{e.TimeUtc:u}: {e.Detail}"))));

            int oomKills = exits.Count(e => e.ExitCode == 137);
            checks.Add(new StabilityCheck("oom-kills", "No out-of-memory kills (exit code 137)",
                oomKills == 0 ? (ran >= needed ? Status.Pass : Status.Pending) : Status.Fail,
                oomKills == 0 ? "none" : $"{oomKills}"));

            double? peak = PeakPercent(memory);
            checks.Add(new StabilityCheck("normal-memory", $"Memory below {criteria.NormalPercent:0}% of the limit",
                peak is null ? Status.Pending
                    : peak >= criteria.NormalPercent ? Status.Fail
                    : ran >= needed ? Status.Pass : Status.Pending,
                peak is null ? "no memory readings yet" : $"peak {peak:0.0}%"));

            checks.Add(TrendCheck(memory, start, nowUtc, criteria));

            long turnedAway = windowEvents.Where(e => e.Kind == StabilityEventLog.RequestsTurnedAway).Sum(e => e.Count ?? 0);
            int sheds = windowEvents.Count(e => e.Kind == StabilityEventLog.SheddingStarted);
            checks.Add(new StabilityCheck("no-requests-turned-away", "No requests turned away",
                turnedAway == 0 && sheds == 0 ? (ran >= needed ? Status.Pass : Status.Pending) : Status.Fail,
                turnedAway == 0 && sheds == 0 ? "none" : $"{turnedAway} requests answered 503; memory shed load {sheds} times"));

            long total = traffic.Sum(r => r.Requests), ok = traffic.Sum(r => r.Successes);
            double? successRate = total == 0 ? null : ok * 100.0 / total;
            checks.Add(new StabilityCheck("success-rate", $"At least {criteria.SuccessPercent}% of requests succeed",
                successRate is null ? Status.Pending
                    : successRate < criteria.SuccessPercent ? Status.Fail
                    : ran >= needed ? Status.Pass : Status.Pending,
                successRate is null ? "no requests yet" : $"{Round(successRate.Value, 3)}% of {total:N0}"));

            checks.Add(new StabilityCheck("plex-transcode", "A Plex hardware transcode ran during the test",
                Status.Manual, "check by hand"));

            string verdict = checks.Any(c => c.Status == Status.Fail) ? Status.Fail
                           : checks.All(c => c.Status is Status.Pass or Status.Manual) ? Status.Pass
                           : Status.Pending;

            return new StabilityReportResult(verdict, start, nowUtc, zone.Id, criteria, checks, days,
                                             windowEvents.Where(e => e.Kind != StabilityEventLog.RequestsTurnedAway).ToList());
        }

        /// <summary>The daily rows as CSV, for a spreadsheet.</summary>
        public static string ToCsv(StabilityReportResult report)
        {
            var csv = new StringBuilder("date,average_memory_mib,peak_memory_mib,peak_percent_of_limit,requests,success_percent,average_latency_ms,max_latency_ms,worker_restarts,turned_away\n");
            foreach (StabilityDay d in report.Days)
            {
                csv.Append(string.Join(",", new object?[] { d.Date, d.AverageMemoryMiB, d.PeakMemoryMiB, d.PeakPercentOfLimit,
                    d.Requests, d.SuccessPercent, d.AverageLatencyMs, d.MaxLatencyMs, d.WorkerRestarts, d.TurnedAway }
                    .Select(v => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "")));
                csv.Append('\n');
            }
            return csv.ToString();
        }

        private static StabilityCheck TrendCheck(List<StabilityResourceRow> memory, DateTime start, DateTime now,
                                                 StabilityCriteria criteria)
        {
            const string name = "memory-trend";
            string label = $"Memory level: the last 24 hours within {criteria.TrendPercent:0}% of the second day";

            // Day one includes warm-up, so the second 24 hours are the baseline.
            if (now - start < TimeSpan.FromHours(72))
                return new StabilityCheck(name, label, Status.Pending, "needs 3 days of readings");

            double? Average(DateTime from, DateTime to)
            {
                var rows = memory.Where(r => r.TimestampUtc >= from && r.TimestampUtc < to).ToList();
                return rows.Count == 0 ? null : rows.Average(r => (double)r.MemoryBytes!.Value);
            }

            double? baseline = Average(start.AddHours(24), start.AddHours(48));
            double? latest   = Average(now.AddHours(-24), now);
            if (baseline is null || latest is null || baseline <= 0)
                return new StabilityCheck(name, label, Status.Pending, "not enough readings");

            double change = (latest.Value - baseline.Value) * 100 / baseline.Value;
            string detail = $"{baseline.Value / MiB:0} MiB on day 2, {latest.Value / MiB:0} MiB in the last 24 h ({change:+0.0;-0.0;0.0}%)";
            if (change > criteria.TrendPercent)
                return new StabilityCheck(name, label, Status.Fail, detail);

            return new StabilityCheck(name, label,
                now - start >= TimeSpan.FromDays(criteria.Days) ? Status.Pass : Status.Pending, detail);
        }

        private static double? PeakPercent(IEnumerable<StabilityResourceRow> rows)
        {
            double? peak = null;
            foreach (var r in rows)
            {
                if (r.LimitBytes is long limit && limit > 0 && r.MemoryBytes is long used)
                    peak = Math.Max(peak ?? 0, used * 100.0 / limit);
            }
            return peak is null ? null : Round(peak.Value, 1);
        }

        private static long? Long(JsonElement row, string name)
            => row.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : null;

        private static double Round(double value, int digits) => Math.Round(value, digits, MidpointRounding.AwayFromZero);
    }

    /// <summary>One criterion and how it stands.</summary>
    public sealed record StabilityCheck(string Id, string Label, string Status, string Detail);

    /// <summary>One local day of the soak test.</summary>
    public sealed record StabilityDay(string Date, double? AverageMemoryMiB, double? PeakMemoryMiB, double? PeakPercentOfLimit,
                                      long Requests, double? SuccessPercent, double? AverageLatencyMs, long? MaxLatencyMs,
                                      int WorkerRestarts, long TurnedAway);

    /// <summary>The whole report.</summary>
    public sealed record StabilityReportResult(string Verdict, DateTime SinceUtc, DateTime GeneratedUtc, string TimeZone,
                                               StabilityCriteria Criteria, IReadOnlyList<StabilityCheck> Checks,
                                               IReadOnlyList<StabilityDay> Days, IReadOnlyList<StabilityEvent> Events);
}
