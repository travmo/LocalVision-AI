using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>Analyzes memory observations for one continuous worker identity, not across restarts.</summary>
    public sealed class WorkerMemoryTrends
    {
        private readonly Dictionary<(string Module, int Pid, DateTime Start), SortedDictionary<long, long>> _workers = new();
        private readonly DateTime _captured;
        private readonly long _startMinute;
        private readonly long _endMinute;

        /// <summary>Seeds the analysis with the most recent live workers. Historical identities are never substituted.</summary>
        public WorkerMemoryTrends(JsonElement live, DateTime captured)
        {
            _captured = captured;
            _endMinute = new DateTimeOffset(captured).ToUnixTimeSeconds() / 60;
            _startMinute = _endMinute - 10079;
            var points = live.GetProperty("points");
            if (points.GetArrayLength() == 0) return;
            var last = points[points.GetArrayLength() - 1];
            if (!last.TryGetProperty("timestampUtc", out var timestamp) ||
                !timestamp.TryGetDateTime(out var stamp) || stamp < captured.AddMinutes(-3) || stamp > captured ||
                !last.TryGetProperty("workers", out var workers) || workers.ValueKind != JsonValueKind.Array) return;
            foreach (var worker in workers.EnumerateArray().Take(64))
                if (TryIdentity(worker, out var identity)) _workers.TryAdd(identity, new());
            foreach (var row in points.EnumerateArray()) Add(row);
        }

        private static bool TryIdentity(JsonElement worker, out (string Module, int Pid, DateTime Start) identity)
        {
            identity = default;
            if (!worker.TryGetProperty("moduleId", out var module) || module.ValueKind != JsonValueKind.String ||
                !worker.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out int id) || id <= 0 ||
                !worker.TryGetProperty("startedUtc", out var start) || !start.TryGetDateTime(out var started)) return false;
            var name = module.GetString();
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100) return false;
            identity = (name, id, started.ToUniversalTime());
            return true;
        }

        /// <summary>Accepts only matching process identities after a two-hour warm-up; retains at most one value per minute.</summary>
        public void Add(JsonElement row)
        {
            if (!row.TryGetProperty("timestampUtc", out var timestamp) || !timestamp.TryGetDateTime(out var stamp) ||
                !row.TryGetProperty("workers", out var workers) || workers.ValueKind != JsonValueKind.Array) return;
            long minute = new DateTimeOffset(stamp).ToUnixTimeSeconds() / 60;
            if (minute < _startMinute || minute > _endMinute || stamp > _captured) return;
            foreach (var worker in workers.EnumerateArray().Take(64))
            {
                if (!TryIdentity(worker, out var identity) || !_workers.TryGetValue(identity, out var samples) ||
                    stamp < identity.Start.AddHours(2) ||
                    !worker.TryGetProperty("workingSetBytes", out var rss) || !rss.TryGetInt64(out long bytes) || bytes < 0) continue;
                samples.TryAdd(minute, bytes); // live samples were seeded first
            }
        }

        /// <summary>Compares six-hour median baselines from well-covered hourly medians. Advisory only.</summary>
        public object Describe(bool incomplete)
        {
            var result = new List<object>();
            const double MiB = 1048576.0;
            foreach (var entry in _workers)
            {
                var hours = entry.Value.GroupBy(p => p.Key / 60)
                    .Where(g => g.Count() >= 30)
                    .Select(g => (Hour: g.Key, Median: Median(g.Select(p => (double)p.Value)))).ToArray();
                double? baseline = null, recent = null, change = null, rate = null, percent = null;
                var state = "insufficient-data";
                double days = hours.Length < 2 ? 0 : (hours[^1].Hour - hours[0].Hour) / 24.0;
                if (hours.Length >= 18 && days >= 1 && hours.Length >= (hours[^1].Hour - hours[0].Hour + 1) * 0.75 &&
                    _endMinute / 60 - hours[^1].Hour <= 2 &&
                    hours.Take(6).Last().Hour - hours[0].Hour <= 8 &&
                    hours[^1].Hour - hours.TakeLast(6).First().Hour <= 8)
                {
                    baseline = Median(hours.Take(6).Select(h => h.Median));
                    recent = Median(hours.TakeLast(6).Select(h => h.Median));
                    double elapsedDays = (hours.TakeLast(6).Average(h => h.Hour) - hours.Take(6).Average(h => h.Hour)) / 24;
                    change = recent - baseline;
                    rate = change / MiB / elapsedDays;
                    percent = baseline > 0 ? change / baseline * 100 : null;
                    state = "observing";
                    if (!incomplete && days >= 3)
                    {
                        bool rising = change >= 128 * MiB && percent >= 25 && rate >= 32;
                        // Require elevated daily medians as well as elevated endpoints.
                        var daily = hours.GroupBy(h => h.Hour / 24).Where(g => g.Count() >= 12)
                            .Select(g => Median(g.Select(h => h.Median))).ToArray();
                        bool persistent = daily.Length >= 3 && daily[^1] >= daily[^2] && daily[^2] > daily[0] &&
                            daily[^2] >= baseline + 64 * MiB;
                        state = rising && persistent ? "growth-advisory" : "no-threshold-exceeded";
                    }
                }
                result.Add(new { moduleId = entry.Key.Module, pid = entry.Key.Pid, startedUtc = entry.Key.Start,
                    sampleCount = entry.Value.Count, coveredHours = hours.Length, spanDays = days, baselineBytes = baseline,
                    recentBytes = recent, changeBytes = change, changePercent = percent, mibPerDay = rate, state });
            }
            return new { capturedUtc = _captured, windowDays = 7, warmupHours = 2, incomplete, workers = result };
        }

        private static double Median(IEnumerable<double> values)
        {
            var a = values.OrderBy(v => v).ToArray();
            return (a[(a.Length - 1) / 2] + a[a.Length / 2]) / 2;
        }
    }
}
