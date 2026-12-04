using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>Writes small, independently recoverable telemetry batches using same-directory atomic replacement.</summary>
    public sealed class TelemetryArchiveStore
    {
        private readonly string _directory;
        private const int MaxBytes = 1024 * 1024;
        private const int MaxFiles = 9000;

        /// <summary>Creates a store rooted in a dedicated telemetry directory.</summary>
        public TelemetryArchiveStore(string directory) => _directory = directory;

        /// <summary>Writes a versioned aggregate batch. Repeating the same session and start minute replaces the batch.</summary>
        public void Write(Guid session, long firstMinute, object batch)
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(batch);
            if (data.Length > MaxBytes) throw new IOException("Telemetry archive batch exceeds its size limit.");
            Directory.CreateDirectory(_directory);
            string prefix = DateTimeOffset.FromUnixTimeSeconds(firstMinute * 60).UtcDateTime.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
            string path = Path.Combine(_directory, prefix + "-" + session.ToString("N") + ".json");
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, data);
                File.Move(temporary, path, true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        /// <summary>Removes expired batches and bounds retained file count; ignores unrelated filenames.</summary>
        public void Prune(DateTime utcNow)
        {
            if (!Directory.Exists(_directory)) return;
            var cutoff = utcNow.AddDays(-30);
            var files = Directory.EnumerateFiles(_directory, "*.json")
                .Select(path => (Path: path, Name: Path.GetFileNameWithoutExtension(path)))
                .Where(x => x.Name.Length == 45 && x.Name[12] == '-' &&
                    Guid.TryParseExact(x.Name.Substring(13), "N", out _) &&
                    DateTime.TryParseExact(x.Name.Substring(0, 12), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _))
                .OrderByDescending(x => x.Name, StringComparer.Ordinal);
            int retained = 0;
            foreach (var file in files)
            {
                var timestamp = DateTime.ParseExact(file.Name.Substring(0, 12), "yyyyMMddHHmm",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                if (timestamp < cutoff || retained >= MaxFiles) File.Delete(file.Path);
                else retained++;
            }

            foreach (var path in Directory.EnumerateFiles(_directory, "*.json.*.tmp"))
            {
                string name = Path.GetFileName(path);
                if (name.Length == 87 && name[12] == '-' && name.Substring(45, 6) == ".json." &&
                    Guid.TryParseExact(name.Substring(13, 32), "N", out _) &&
                    Guid.TryParseExact(name.Substring(51, 32), "N", out _) &&
                    DateTime.TryParseExact(name.Substring(0, 12), "yyyyMMddHHmm", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _) &&
                    File.GetLastWriteTimeUtc(path) < utcNow.AddDays(-1))
                    File.Delete(path);
            }
        }
    }

    /// <summary>Persists aggregate telemetry off the inference path, without storing images or individual requests.</summary>
    public sealed class TelemetryArchive : BackgroundService
    {
        private readonly PerformanceTelemetry _performance;
        private readonly ResourceTelemetry _resources;
        private readonly ILogger<TelemetryArchive> _logger;
        private readonly TelemetryArchiveStore? _store;
        private readonly Guid _session = Guid.NewGuid();
        private readonly DateTime _startedUtc = DateTime.UtcNow;
        private long _nextMinute = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;
        private DateTime _lastPrune = DateTime.MinValue;

        /// <summary>Uses the existing application data directory; can be disabled via TelemetryArchive:Enabled.</summary>
        public TelemetryArchive(PerformanceTelemetry performance, ResourceTelemetry resources,
            IConfiguration configuration, ILogger<TelemetryArchive> logger)
        {
            _performance = performance;
            _resources = resources;
            _logger = logger;
            var directory = configuration["ApplicationDataDir"];
            if (configuration.GetValue("TelemetryArchive:Enabled", true) && !string.IsNullOrWhiteSpace(directory))
                _store = new TelemetryArchiveStore(Path.Combine(directory, "telemetry-archive-v1"));
        }

        /// <summary>Archives every five minutes and attempts a final flush on orderly shutdown.</summary>
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (_store is null) return;
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
            try
            {
                TryFlush(false);
                while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                    TryFlush(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            finally { TryFlush(true); }
        }

        private void TryFlush(bool includeCurrentMinute)
        {
            if (_store is null) return;
            try
            {
                var now = DateTimeOffset.UtcNow;
                long minute = now.ToUnixTimeSeconds() / 60;
                // Allow one minute for the resource sampler to publish its most recent sample.
                long end = includeCurrentMinute ? minute + 1 : minute - 1;
                long oldest = minute - 1439;
                if (_nextMinute < oldest)
                {
                    _logger.LogWarning("Telemetry archive could not retain some samples before {Minute}", oldest);
                    _nextMinute = oldest;
                }

                if (_lastPrune.Date != now.UtcDateTime.Date)
                {
                    _store.Prune(now.UtcDateTime);
                    _lastPrune = now.UtcDateTime;
                }

                // Bound catch-up work per pass. Advance only after a complete batch is stored.
                for (int batchIndex = 0; batchIndex < 12 && _nextMinute < end; batchIndex++)
                {
                    long batchEnd = Math.Min(_nextMinute + 5, end);
                    var performance = _performance.ArchiveMinutes(_nextMinute, batchEnd);
                    var resources = _resources.ArchiveMinutes(_nextMinute, batchEnd);
                    if (performance.Count != 0 || resources.Count != 0)
                    {
                        _store.Write(_session, _nextMinute, new
                        {
                            schemaVersion = 1, sessionId = _session, startedUtc = _startedUtc,
                            firstMinuteUtc = DateTimeOffset.FromUnixTimeSeconds(_nextMinute * 60).UtcDateTime,
                            endMinuteExclusiveUtc = DateTimeOffset.FromUnixTimeSeconds(batchEnd * 60).UtcDateTime,
                            performance, resources
                        });
                    }
                    _nextMinute = batchEnd;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unable to persist telemetry archive; live inference and monitoring continue");
            }
        }
    }
}
