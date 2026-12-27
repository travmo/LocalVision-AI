using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

using Microsoft.Extensions.Configuration;

using CodeProject.AI.SDK.Utils;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>
    /// Builds the stability report from what is already kept in the data folder: the telemetry
    /// archive and the stability event log. Nothing new is sampled here.
    /// </summary>
    public sealed class StabilityReportReader
    {
        private const long MaxReadBytes = 256L * 1024 * 1024;
        private readonly string? _archive;
        private readonly StabilityEventLog _events;
        private readonly SemaphoreSlim _gate = new(1, 1);

        /// <summary>Uses the data folder's telemetry archive and the shared event log.</summary>
        public StabilityReportReader(IConfiguration configuration, StabilityEventLog events)
        {
            string? root = configuration["ApplicationDataDir"];
            _archive = string.IsNullOrWhiteSpace(root) ? null : Path.Combine(root, "telemetry-archive-v1");
            _events  = events;
        }

        /// <summary>
        /// Builds the report. <paramref name="sinceUtc"/> overrides the start (normally the most
        /// recent server start); <paramref name="timeZone"/> names the zone for daily rows (normally
        /// the container's TZ).
        /// </summary>
        public StabilityReportResult Build(DateTime? sinceUtc, string? timeZone, int days, CancellationToken cancellationToken)
        {
            if (!_gate.Wait(0, cancellationToken))
                throw new InvalidOperationException("A stability report is already being built.");

            try
            {
                DateTime now = DateTime.UtcNow;
                IReadOnlyList<StabilityEvent> events = _events.Read();
                DateTime? lastStart = events.LastOrDefault(e => e.Kind == StabilityEventLog.ServerStarted)?.TimeUtc;
                DateTime from = (sinceUtc ?? lastStart ?? now.AddDays(-days)).AddMinutes(-5);

                var resources = new List<StabilityResourceRow>();
                var requests  = new List<StabilityRequestRow>();
                foreach (JsonDocument doc in ReadArchive(from, now, cancellationToken))
                {
                    using (doc)
                    {
                        var (r, q) = StabilityReport.ParseBatch(doc.RootElement);
                        resources.AddRange(r);
                        requests.AddRange(q);
                    }
                }

                var criteria = new StabilityCriteria(
                    Days: Math.Clamp(days, 1, 30),
                    NormalPercent: MemoryPressureThresholds.FromEnvironment(Environment.GetEnvironmentVariable).ElevatedPercent);

                return StabilityReport.Build(resources, requests, events, now, ResolveZone(timeZone), criteria, sinceUtc);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>The named IANA or Windows zone, else the container's TZ, else UTC.</summary>
        public static TimeZoneInfo ResolveZone(string? name)
        {
            foreach (string? candidate in new[] { name, Environment.GetEnvironmentVariable("TZ") })
            {
                if (string.IsNullOrWhiteSpace(candidate))
                    continue;
                try { return TimeZoneInfo.FindSystemTimeZoneById(candidate.Trim()); }
                catch (TimeZoneNotFoundException) { }
                catch (InvalidTimeZoneException) { }
            }

            return TimeZoneInfo.Local.Id == "Etc/UTC" || TimeZoneInfo.Local.BaseUtcOffset == TimeSpan.Zero
                ? TimeZoneInfo.Utc : TimeZoneInfo.Local;
        }

        private IEnumerable<JsonDocument> ReadArchive(DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken)
        {
            if (_archive is null || !Directory.Exists(_archive))
                yield break;

            long bytes = 0;
            var files = Directory.EnumerateFiles(_archive, "*.json")
                .Select(path => (Path: path, Name: Path.GetFileNameWithoutExtension(path)))
                .Where(f => f.Name.Length == 45 && f.Name[12] == '-' && Guid.TryParseExact(f.Name.Substring(13), "N", out _))
                .Select(f => (f.Path, Stamp: DateTime.TryParseExact(f.Name.Substring(0, 12), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                                  DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime stamp) ? stamp : (DateTime?)null))
                .Where(f => f.Stamp is DateTime s && s >= fromUtc && s <= toUtc)
                .OrderBy(f => f.Stamp)
                .ToList();

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                JsonDocument? doc = null;
                try
                {
                    var info = new FileInfo(file.Path);
                    if (info.Length > 1024 * 1024 || bytes + info.Length > MaxReadBytes)
                        continue;
                    bytes += info.Length;
                    using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    doc = JsonDocument.Parse(stream);
                    if (!doc.RootElement.TryGetProperty("schemaVersion", out JsonElement v) || v.GetInt32() != 1)
                    {
                        doc.Dispose();
                        doc = null;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                                 or InvalidOperationException or FormatException)
                {
                    doc?.Dispose();
                    doc = null;
                }

                if (doc is not null)
                    yield return doc;
            }
        }
    }
}
