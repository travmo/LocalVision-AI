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
        private readonly DateTime _startedUtc = DateTime.UtcNow;
        private const int MaxSeries = 64;

        private sealed class Counters
        {
            public long Count, Success, TotalMs, MaxMs;
            public readonly long[] Buckets = new long[Bounds.Length + 1];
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

        /// <summary>Returns a detached snapshot without exposing mutable counters.</summary>
        public object Snapshot()
        {
            lock (_gate)
            {
                var series = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in _series) series.Add(entry.Key, Describe(entry.Value));
                if (_overflow.Count > 0) series.Add("(other)", Describe(_overflow));
                return new { startedUtc = _startedUtc, capturedUtc = DateTime.UtcNow, series };
            }
        }
    }
}
