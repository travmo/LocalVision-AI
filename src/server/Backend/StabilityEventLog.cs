using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>One thing that matters for long-run stability, kept across container restarts.</summary>
    /// <param name="TimeUtc">When it happened.</param>
    /// <param name="Kind">One of the <see cref="StabilityEventLog"/> kind constants.</param>
    /// <param name="Detail">A short explanation.</param>
    /// <param name="ExitCode">The worker's exit code, for exits.</param>
    /// <param name="RanForSeconds">How long the worker had run, for exits.</param>
    /// <param name="Count">How many, for counted events such as requests turned away.</param>
    public sealed record StabilityEvent(DateTime TimeUtc, string Kind, string? Detail = null,
                                        int? ExitCode = null, double? RanForSeconds = null, long? Count = null);

    /// <summary>
    /// Appends stability events to a JSON-lines file in the data folder, so the stability report
    /// covers container restarts too. The file is bounded: past 5 MB it is renamed to .old and a
    /// new one started, and events older than 30 days are ignored when read. Writing never
    /// throws; a full disk must not affect detection.
    /// </summary>
    public sealed class StabilityEventLog
    {
        /// <summary>The server started (a container start or restart).</summary>
        public const string ServerStarted = "server-started";
        /// <summary>The OpenVINO worker stopped.</summary>
        public const string WorkerExited = "worker-exited";
        /// <summary>The OpenVINO worker failed to warm up.</summary>
        public const string StartupFailed = "startup-failed";
        /// <summary>The OpenVINO worker was started again and is warm.</summary>
        public const string WorkerRestarted = "worker-restarted";
        /// <summary>Memory pressure started turning requests away.</summary>
        public const string SheddingStarted = "shedding-started";
        /// <summary>Memory settled and requests are accepted again.</summary>
        public const string SheddingStopped = "shedding-stopped";
        /// <summary>Requests answered 503 in one minute (memory or request limit).</summary>
        public const string RequestsTurnedAway = "requests-turned-away";

        /// <summary>The file name inside the data folder.</summary>
        public const string FileName = "stability-events-v1.jsonl";

        private const long MaxBytes = 5 * 1024 * 1024;
        private static readonly TimeSpan Retention = TimeSpan.FromDays(30);
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly string? _path;
        private readonly Func<DateTime> _clock;
        private readonly object _gate = new();
        private long _turnedAwayMinute = -1;
        private long _turnedAwayCount;

        /// <summary>Creates a log in <paramref name="directory"/>; null keeps nothing.</summary>
        public StabilityEventLog(string? directory, Func<DateTime>? clock = null)
        {
            _path  = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, FileName);
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <summary>The file events are written to, or null when none is kept.</summary>
        public string? FilePath => _path;

        /// <summary>Records an event now.</summary>
        public void Record(string kind, string? detail = null, int? exitCode = null, double? ranForSeconds = null)
        {
            lock (_gate)
            {
                FlushTurnedAway(long.MaxValue);
                Append(new StabilityEvent(_clock(), kind, detail, exitCode, ranForSeconds));
            }
        }

        /// <summary>
        /// Counts a request answered 503. Counts are written once a minute rather than per request,
        /// so a burst can't flood the file.
        /// </summary>
        public void CountTurnedAway()
        {
            lock (_gate)
            {
                long minute = MinuteOf(_clock());
                FlushTurnedAway(minute);
                _turnedAwayMinute = minute;
                _turnedAwayCount++;
            }
        }

        /// <summary>Writes any pending count; call on shutdown and before reading.</summary>
        public void Flush()
        {
            lock (_gate)
                FlushTurnedAway(long.MaxValue);
        }

        /// <summary>Events from the last 30 days (or since <paramref name="sinceUtc"/>), oldest first.</summary>
        public IReadOnlyList<StabilityEvent> Read(DateTime? sinceUtc = null)
        {
            var events = new List<StabilityEvent>();
            if (_path is null)
                return events;

            Flush();
            DateTime cutoff = sinceUtc ?? _clock() - Retention;
            lock (_gate)
            {
                foreach (string file in new[] { _path + ".old", _path })
                {
                    try
                    {
                        if (!File.Exists(file))
                            continue;
                        foreach (string line in File.ReadLines(file))
                        {
                            if (line.Length == 0)
                                continue;
                            try
                            {
                                var item = JsonSerializer.Deserialize<StabilityEvent>(line, Json);
                                if (item is not null && item.TimeUtc >= cutoff)
                                    events.Add(item);
                            }
                            catch (JsonException)
                            {
                                // A line cut short by a crash or full disk is skipped, not fatal.
                            }
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            events.Sort((a, b) => a.TimeUtc.CompareTo(b.TimeUtc));
            return events;
        }

        private void FlushTurnedAway(long currentMinute)
        {
            if (_turnedAwayCount == 0 || _turnedAwayMinute == currentMinute)
                return;

            DateTime minuteStart = DateTime.UnixEpoch.AddMinutes(_turnedAwayMinute);
            Append(new StabilityEvent(minuteStart, RequestsTurnedAway, null, null, null, _turnedAwayCount));
            _turnedAwayCount = 0;
            _turnedAwayMinute = -1;
        }

        private void Append(StabilityEvent item)
        {
            if (_path is null)
                return;

            try
            {
                var info = new FileInfo(_path);
                if (info.Exists && info.Length > MaxBytes)
                {
                    File.Move(_path, _path + ".old", overwrite: true);
                    info.Refresh();
                }

                // A line cut short by a crash must not swallow the next event.
                string prefix = info.Exists && info.Length > 0 && !EndsWithNewline(_path) ? "\n" : "";
                File.AppendAllText(_path, prefix + JsonSerializer.Serialize(item, Json) + "\n");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static bool EndsWithNewline(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length == 0)
                return true;
            stream.Seek(-1, SeekOrigin.End);
            return stream.ReadByte() == '\n';
        }

        private static long MinuteOf(DateTime utc) => (long)Math.Floor((utc - DateTime.UnixEpoch).TotalMinutes);
    }
}
