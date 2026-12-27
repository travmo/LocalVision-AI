using System;
using System.Collections.Concurrent;
using System.Threading;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>
    /// Caps how many requests per queue may be in progress (waiting or running) at once. It is
    /// checked before the request body is read, so a request turned away never loads its image
    /// into memory. For a camera system a fast "busy" is worth more than an answer about a frame
    /// that is already stale.
    /// </summary>
    public sealed class AdmissionLimiter
    {
        private readonly int _limit;
        private readonly ConcurrentDictionary<string, StrongBox> _counts = new(StringComparer.OrdinalIgnoreCase);

        private sealed class StrongBox { public int Value; }

        /// <summary>Creates a limiter. A limit of 0 or less means no limit.</summary>
        public AdmissionLimiter(int limit) => _limit = limit;

        /// <summary>The per-queue limit, or 0 for none.</summary>
        public int Limit => Math.Max(0, _limit);

        /// <summary>Requests now admitted to <paramref name="queueName"/>.</summary>
        public int InFlight(string queueName)
            => _counts.TryGetValue(queueName, out StrongBox? box) ? Volatile.Read(ref box.Value) : 0;

        /// <summary>
        /// Admits a request when the queue has room. Dispose the returned lease when the request
        /// finishes, however it finishes. Returns null when the queue is full.
        /// </summary>
        public IDisposable? TryEnter(string queueName)
        {
            if (_limit <= 0)
                return NoLimitLease.Instance;

            StrongBox box = _counts.GetOrAdd(queueName, _ => new StrongBox());
            while (true)
            {
                int current = Volatile.Read(ref box.Value);
                if (current >= _limit)
                    return null;
                if (Interlocked.CompareExchange(ref box.Value, current + 1, current) == current)
                    return new Lease(box);
            }
        }

        private sealed class Lease : IDisposable
        {
            private StrongBox? _box;
            public Lease(StrongBox box) => _box = box;

            public void Dispose()
            {
                StrongBox? box = Interlocked.Exchange(ref _box, null);
                if (box is not null)
                    Interlocked.Decrement(ref box.Value);
            }
        }

        private sealed class NoLimitLease : IDisposable
        {
            public static readonly NoLimitLease Instance = new();
            public void Dispose() { }
        }
    }
}
