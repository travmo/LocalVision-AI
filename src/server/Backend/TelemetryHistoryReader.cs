using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Extensions.Configuration;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>Reads bounded historical aggregate batches without changing live telemetry counters.</summary>
    public sealed class TelemetryHistoryReader
    {
        private readonly string? _directory;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private const int MaxFiles = 9000;
        private const long MaxReadBytes = 128L * 1024 * 1024;

        /// <summary>Uses the existing archive directory.</summary>
        public TelemetryHistoryReader(IConfiguration configuration)
        {
            var root = configuration["ApplicationDataDir"];
            if (!string.IsNullOrWhiteSpace(root))
                _directory = Path.Combine(root, "telemetry-archive-v1");
        }

        /// <summary>Returns archived measurements for a selected series and window, excluding current live coverage.</summary>
        public object Read(string? series, int minutes, DateTime capturedUtc, DateTime liveStartedUtc, CancellationToken cancellationToken)
        {
            if (minutes < 1 || minutes > 43200) throw new ArgumentOutOfRangeException(nameof(minutes));
            if (!_gate.Wait(0, cancellationToken)) throw new InvalidOperationException("Historical query already running.");
            try
            {
                long end = new DateTimeOffset(capturedUtc).ToUnixTimeSeconds() / 60;
                long start = end - minutes + 1;
                long liveStart = new DateTimeOffset(liveStartedUtc).ToUnixTimeSeconds() / 60;
                long cutoff = Math.Max(liveStart, end - 1439);
                int interval = minutes <= 1440 ? 1 : minutes <= 10080 ? 15 : minutes <= 20160 ? 30 : 60;
                var resources = new SortedDictionary<long, ResourceBucket>();
                var latency = new SortedDictionary<long, LatencyBucket>();
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int skipped = 0, scanned = 0;
                long bytes = 0;
                bool truncated = false;
                if (_directory is not null && Directory.Exists(_directory))
                {
                    var files = Directory.EnumerateFiles(_directory, "*.json")
                        .Select(p => (Path: p, Name: Path.GetFileNameWithoutExtension(p)))
                        .Where(f => f.Name.Length == 45 && f.Name[12] == '-' &&
                            Guid.TryParseExact(f.Name.Substring(13), "N", out _) &&
                            DateTime.TryParseExact(f.Name.Substring(0, 12), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _))
                        .OrderByDescending(f => f.Name, StringComparer.Ordinal).Take(MaxFiles + 1).ToArray();
                    if (files.Length > MaxFiles) truncated = true;
                    foreach (var file in files.Take(MaxFiles))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var stamp = DateTime.ParseExact(file.Name.Substring(0, 12), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                        long first = new DateTimeOffset(stamp).ToUnixTimeSeconds() / 60;
                        if (first + 5 <= start || first > end) continue;
                        try
                        {
                            using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                            if (stream.Length > 1024 * 1024) { skipped++; continue; }
                            if (bytes + stream.Length > MaxReadBytes) { truncated = true; break; }
                            bytes += stream.Length;
                            using var document = JsonDocument.Parse(stream);
                            var root = document.RootElement;
                            if (root.GetProperty("schemaVersion").GetInt32() != 1) { skipped++; continue; }
                            scanned++;
                            foreach (var row in root.GetProperty("performance").EnumerateArray())
                            {
                                string? name = row.GetProperty("series").GetString();
                                long minute = Minute(row, "minuteUtc");
                                if (minute < start || minute > end || string.IsNullOrWhiteSpace(name) || name.Length > 100) continue;
                                if (names.Count < 256) names.Add(name);
                                if (minute >= cutoff || !string.Equals(name, series, StringComparison.OrdinalIgnoreCase)) continue;
                                long count = row.GetProperty("requests").GetInt64();
                                long success = row.GetProperty("successes").GetInt64();
                                long total = row.GetProperty("totalMs").GetInt64();
                                long max = row.GetProperty("maxMs").GetInt64();
                                if (count <= 0 || success < 0 || success > count || total < 0 || max < 0) continue;
                                long key = start + (minute - start) / interval * interval;
                                if (!latency.TryGetValue(key, out var bucket)) latency.Add(key, bucket = new());
                                bucket.Count += count; bucket.Success += success; bucket.Total += total; bucket.Max = Math.Max(bucket.Max, max);
                            }
                            foreach (var row in root.GetProperty("resources").EnumerateArray())
                            {
                                long minute = Minute(row, "timestampUtc");
                                if (minute < start || minute >= cutoff || minute > end) continue;
                                long key = start + (minute - start) / interval * interval;
                                if (!resources.TryGetValue(key, out var bucket)) resources.Add(key, bucket = new());
                                bucket.Add(row);
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
                        { skipped++; }
                    }
                }
                return new
                {
                    capturedUtc, windowMinutes = minutes, intervalSeconds = interval * 60,
                    archiveOnly = true, liveCoverageStartUtc = Stamp(cutoff), truncated, skippedFiles = skipped, scannedFiles = scanned,
                    series = names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray(),
                    latency = latency.Select(p => new { minuteUtc = Stamp(p.Key), requests = p.Value.Count,
                        successes = p.Value.Success, failures = p.Value.Count - p.Value.Success,
                        meanMs = p.Value.Total / (double)p.Value.Count, maxMs = p.Value.Max }).ToArray(),
                    resources = resources.Select(p => p.Value.Describe(Stamp(p.Key))).ToArray()
                };
            }
            finally { _gate.Release(); }
        }

        /// <summary>Analyzes raw worker samples over seven days, using the same bounded archive read gate.</summary>
        public object MemoryTrends(JsonElement live, DateTime captured, CancellationToken cancellationToken)
        {
            if (!_gate.Wait(0, cancellationToken)) throw new InvalidOperationException("Historical query already running.");
            try
            {
                var trends = new WorkerMemoryTrends(live, captured);
                bool incomplete = false;
                long bytes = 0;
                if (_directory is not null && Directory.Exists(_directory))
                {
                    var files = Directory.EnumerateFiles(_directory, "*.json")
                        .Select(p => (Path: p, Name: Path.GetFileNameWithoutExtension(p)))
                        .Where(f => f.Name.Length == 45 && f.Name[12] == '-' &&
                            Guid.TryParseExact(f.Name.Substring(13), "N", out _) &&
                            DateTime.TryParseExact(f.Name.Substring(0, 12), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _))
                        .OrderByDescending(f => f.Name, StringComparer.Ordinal).Take(MaxFiles + 1).ToArray();
                    incomplete = files.Length > MaxFiles;
                    foreach (var file in files.Take(MaxFiles))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var stamp = DateTime.ParseExact(file.Name.Substring(0, 12), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                        if (stamp < captured.AddDays(-7).AddMinutes(-5)) break;
                        if (stamp > captured) continue;
                        try
                        {
                            using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                            if (stream.Length > 1024 * 1024) { incomplete = true; continue; }
                            if (bytes + stream.Length > MaxReadBytes) { incomplete = true; break; }
                            bytes += stream.Length;
                            using var doc = JsonDocument.Parse(stream);
                            if (doc.RootElement.GetProperty("schemaVersion").GetInt32() != 1) { incomplete = true; continue; }
                            foreach (var row in doc.RootElement.GetProperty("resources").EnumerateArray()) trends.Add(row);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
                        { incomplete = true; }
                    }
                }
                return trends.Describe(incomplete);
            }
            finally { _gate.Release(); }
        }

        /// <summary>Exports original minute rows, without graph downsampling. Fails rather than silently returning partial files.</summary>
        public byte[] ExportCsv(string kind, string? series, int minutes, DateTime captured, DateTime liveStarted,
            JsonElement livePoints, CancellationToken cancellationToken)
        {
            if (!_gate.Wait(0, cancellationToken)) throw new InvalidOperationException("Historical query already running.");
            try
            {
                var csv = new TelemetryCsv(kind, series);
                long end = new DateTimeOffset(captured).ToUnixTimeSeconds()/60;
                long start = end - minutes + 1;
                long cutoff = Math.Max(new DateTimeOffset(liveStarted).ToUnixTimeSeconds()/60, end-1439);
                string field = kind == "inference" ? "minuteUtc" : "timestampUtc";
                string collection = kind == "inference" ? "performance" : "resources";
                long bytes = 0;
                if (_directory is not null && Directory.Exists(_directory))
                {
                    var files = Directory.EnumerateFiles(_directory, "*.json")
                        .Select(p => (Path:p, Name:Path.GetFileNameWithoutExtension(p)))
                        .Where(f => f.Name.Length == 45 && f.Name[12] == '-' &&
                            Guid.TryParseExact(f.Name.Substring(13), "N", out _) &&
                            DateTime.TryParseExact(f.Name.Substring(0,12), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _))
                        .OrderBy(f => f.Name,StringComparer.Ordinal).Take(MaxFiles+1).ToArray();
                    if (files.Length > MaxFiles) throw new IOException("Archive file limit exceeded.");
                    foreach (var file in files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var stamp = DateTime.ParseExact(file.Name.Substring(0,12),"yyyyMMddHHmm",CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                        long first = new DateTimeOffset(stamp).ToUnixTimeSeconds()/60;
                        if (first+5 <= start || first >= cutoff || first > end) continue;
                        using var stream = new FileStream(file.Path,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete);
                        if (stream.Length > 1024*1024 || bytes+stream.Length > MaxReadBytes)
                            throw new IOException("Archive read limit exceeded; select a shorter window.");
                        bytes += stream.Length;
                        using var doc = JsonDocument.Parse(stream);
                        if (doc.RootElement.GetProperty("schemaVersion").GetInt32() != 1)
                            throw new IOException("Unsupported archive schema.");
                        foreach (var row in doc.RootElement.GetProperty(collection).EnumerateArray())
                        {
                            long minute = Minute(row,field);
                            if (minute >= start && minute < cutoff && minute <= end) csv.Add(row,"archive");
                        }
                    }
                }
                foreach (var row in livePoints.EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    long minute = Minute(row,field);
                    if (minute >= start && minute >= cutoff && minute <= end) csv.Add(row,"live");
                }
                return csv.ToBytes();
            }
            finally { _gate.Release(); }
        }

        private static DateTime Stamp(long minute) => DateTimeOffset.FromUnixTimeSeconds(minute * 60).UtcDateTime;
        private static long Minute(JsonElement row, string name) => row.GetProperty(name).GetDateTimeOffset().ToUnixTimeSeconds() / 60;
        private sealed class LatencyBucket { public long Count, Success, Total, Max; }

        private sealed class ResourceBucket
        {
            private static readonly string[] Fields = { "cpuPercent", "workingSetBytes", "managedHeapBytes", "cgroupCpuPercent",
                "cgroupMemoryBytes", "workerWorkingSetBytes", "workerCpuPercent" };
            private readonly double[] _sum = new double[Fields.Length];
            private readonly int[] _count = new int[Fields.Length];
            public void Add(JsonElement row)
            {
                for (int i = 0; i < Fields.Length; i++)
                    if (row.TryGetProperty(Fields[i], out var value) && value.ValueKind == JsonValueKind.Number &&
                        value.TryGetDouble(out double n) && double.IsFinite(n) && n >= 0)
                    { _sum[i] += n; _count[i]++; }
            }
            private double? Mean(int i) => _count[i] == 0 ? null : _sum[i] / _count[i];
            public object Describe(DateTime timestampUtc) => new { timestampUtc, cpuPercent = Mean(0),
                workingSetBytes = Mean(1), managedHeapBytes = Mean(2), cgroupCpuPercent = Mean(3),
                cgroupMemoryBytes = Mean(4), workerWorkingSetBytes = Mean(5), workerCpuPercent = Mean(6) };
        }
    }
}
