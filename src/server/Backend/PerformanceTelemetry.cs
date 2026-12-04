using System;
using System.Collections.Generic;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>Bounded, thread-safe, process-lifetime latency and outcome counters.</summary>
    public sealed class PerformanceTelemetry
    {
        private static readonly int[] Bounds = { 10, 25, 50, 75, 100, 150, 200, 250, 350, 500, 750, 1000, 2000, 5000, 10000, 30000 };
        private readonly object _gate = new();
        private readonly Dictionary<string, Counters> _series = new(StringComparer.OrdinalIgnoreCase);
        private readonly Counters _overflow = new();
        private long _visionRequests, _visionSuccesses, _visionTotalMs;
        private readonly DateTime _startedUtc;
        private const int MaxSeries = 64;
        private const int HistoryMinutes = 24 * 60;
        private readonly TimeProvider _clock;

        /// <summary>Creates the collector using the system clock.</summary>
        public PerformanceTelemetry() : this(TimeProvider.System) { }

        /// <summary>Creates the collector with an injectable clock for deterministic testing.</summary>
        public PerformanceTelemetry(TimeProvider clock)
        {
            _clock = clock;
            _startedUtc = clock.GetUtcNow().UtcDateTime;
        }

        private sealed class Counters
        {
            public long Count, Success, TotalMs, MaxMs;
            public readonly long[] Buckets = new long[Bounds.Length + 1];
            public readonly MinuteBucket[] History = new MinuteBucket[HistoryMinutes];
        }

        private struct MinuteBucket
        {
            public long Minute, Count, Success, TotalMs, MaxMs;
        }

        /// <summary>Records one completed operation; no request data is retained.</summary>
        public void Record(string key, bool success, long elapsedMs)
        {
            elapsedMs = Math.Max(0, elapsedMs);
            lock (_gate)
            {
                Counters counters;
                if (key.Length > 100 || string.Equals(key, "(other)", StringComparison.OrdinalIgnoreCase))
                    counters = _overflow;
                else if (_series.TryGetValue(key, out var existing))
                    counters = existing;
                else if (_series.Count < MaxSeries)
                    _series.Add(key, counters = new Counters());
                else
                    counters = _overflow;

                counters.Count++;
                if (success) counters.Success++;
                counters.TotalMs += elapsedMs;
                counters.MaxMs = Math.Max(counters.MaxMs, elapsedMs);
                int bucket = 0;
                while (bucket < Bounds.Length && elapsedMs > Bounds[bucket]) bucket++;
                counters.Buckets[bucket]++;

                long minute = _clock.GetUtcNow().ToUnixTimeSeconds() / 60;
                int index = (int)((minute % HistoryMinutes + HistoryMinutes) % HistoryMinutes);
                ref MinuteBucket sample = ref counters.History[index];
                if (sample.Minute != minute)
                    sample = new MinuteBucket { Minute = minute };
                sample.Count++;
                if (success) sample.Success++;
                sample.TotalMs += elapsedMs;
                sample.MaxMs = Math.Max(sample.MaxMs, elapsedMs);
            }
        }

        /// <summary>Records a completed vision request and its round-trip series exactly once.</summary>
        public void RecordVision(string key, bool success, long elapsedMs)
        {
            lock (_gate)
            {
                Record(key, success, elapsedMs);
                _visionRequests++;
                if (success) _visionSuccesses++;
                _visionTotalMs += Math.Max(0, elapsedMs);
            }
        }

        private static long? Percentile(Counters c, double fraction)
        {
            if (c.Count == 0) return null;
            long rank = (long)Math.Ceiling(c.Count * fraction);
            long cumulative = 0;
            for (int i = 0; i < c.Buckets.Length; i++)
            {
                cumulative += c.Buckets[i];
                if (cumulative >= rank)
                    return i < Bounds.Length ? Math.Min(Bounds[i], c.MaxMs) : c.MaxMs;
            }
            return null;
        }

        private static object Describe(Counters c) => new
        {
            requests = c.Count,
            successes = c.Success,
            failures = c.Count - c.Success,
            meanMs = c.Count == 0 ? (double?)null : (double)c.TotalMs / c.Count,
            p95UpperBoundMs = Percentile(c, 0.95),
            p99UpperBoundMs = Percentile(c, 0.99),
            maxMs = c.Count == 0 ? (long?)null : c.MaxMs
        };

        private static object DescribeHistory(Counters counters, long now, int minutes)
        {
            var points = new List<object>(minutes);
            for (long minute = now - minutes + 1; minute <= now; minute++)
            {
                int index = (int)((minute % HistoryMinutes + HistoryMinutes) % HistoryMinutes);
                var sample = counters.History[index];
                if (sample.Minute != minute || sample.Count == 0) continue;
                points.Add(new
                {
                    minuteUtc = DateTimeOffset.FromUnixTimeSeconds(minute * 60).UtcDateTime,
                    requests = sample.Count,
                    successes = sample.Success,
                    failures = sample.Count - sample.Success,
                    meanMs = (double)sample.TotalMs / sample.Count,
                    maxMs = sample.MaxMs
                });
            }
            return points;
        }

        /// <summary>Returns sparse one-minute aggregates for the selected series and time range.</summary>
        public object History(string key, int minutes)
        {
            minutes = Math.Clamp(minutes, 1, HistoryMinutes);
            lock (_gate)
            {
                var captured = _clock.GetUtcNow();
                long now = captured.ToUnixTimeSeconds() / 60;
                Counters? counters = string.Equals(key, "(other)", StringComparison.OrdinalIgnoreCase)
                    ? _overflow : _series.GetValueOrDefault(key);
                return new
                {
                    startedUtc = _startedUtc,
                    capturedUtc = captured.UtcDateTime,
                    windowMinutes = minutes,
                    intervalSeconds = 60,
                    points = counters is null ? Array.Empty<object>() : DescribeHistory(counters, now, minutes)
                };
            }
        }

        /// <summary>Copies completed or partial minute aggregates for a bounded archive batch.</summary>
        public IReadOnlyList<object> ArchiveMinutes(long firstMinute, long endMinuteExclusive)
        {
            if (endMinuteExclusive <= firstMinute || endMinuteExclusive - firstMinute > 5)
                throw new ArgumentOutOfRangeException(nameof(endMinuteExclusive));
            var rows = new List<object>();
            lock (_gate)
            {
                void Copy(string key, Counters counters)
                {
                    for (long minute = firstMinute; minute < endMinuteExclusive; minute++)
                    {
                        int index = (int)((minute % HistoryMinutes + HistoryMinutes) % HistoryMinutes);
                        var sample = counters.History[index];
                        if (sample.Minute != minute || sample.Count == 0) continue;
                        rows.Add(new { series = key, minuteUtc = DateTimeOffset.FromUnixTimeSeconds(minute * 60).UtcDateTime,
                            requests = sample.Count, successes = sample.Success, totalMs = sample.TotalMs, maxMs = sample.MaxMs });
                    }
                }
                foreach (var entry in _series) Copy(entry.Key, entry.Value);
                Copy("(other)", _overflow);
            }
            return rows;
        }

        /// <summary>Returns a detached snapshot without exposing mutable counters.</summary>
        public object Snapshot()
        {
            lock (_gate)
            {
                var series = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in _series) series.Add(entry.Key, Describe(entry.Value));
                if (_overflow.Count > 0) series.Add("(other)", Describe(_overflow));
                return new
                {
                    startedUtc = _startedUtc,
                    capturedUtc = _clock.GetUtcNow().UtcDateTime,
                    visionTotals = new
                    {
                        requests = _visionRequests,
                        successes = _visionSuccesses,
                        failures = _visionRequests - _visionSuccesses,
                        meanMs = _visionRequests == 0 ? (double?)null : (double)_visionTotalMs / _visionRequests
                    },
                    series
                };
            }
        }
    }
}
