using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using CodeProject.AI.SDK.Utils;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>
    /// Samples the container's memory every few seconds and tells the request path when to turn
    /// new work away. This is the step before the worker's own watchdog restarts it: shedding
    /// load gives memory a chance to settle without losing the warmed GPU models.
    /// Runs only for the strict OpenVINO build, so CPU behaviour is unchanged.
    /// </summary>
    public sealed class MemoryPressureMonitor : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

        private readonly ILogger<MemoryPressureMonitor> _logger;
        private readonly MemoryPressureTracker _tracker;
        private readonly Func<ContainerMemorySample?> _read;
        private readonly object _gate = new();
        private ContainerMemorySample? _sample;
        private MemoryPressureDecision _decision;
        private DateTime? _sampledUtc;

        /// <summary>Creates the monitor from server options and the process environment.</summary>
        public MemoryPressureMonitor(IOptions<ServerOptions> serverOptions, ILogger<MemoryPressureMonitor> logger)
            : this(serverOptions.Value.RequireOpenVinoWarmup,
                   MemoryPressureThresholds.FromEnvironment(Environment.GetEnvironmentVariable),
                   MemoryPressureThresholds.IsProtectionEnabled(Environment.GetEnvironmentVariable),
                   ContainerMemory.Read, logger)
        {
        }

        /// <summary>Creates a monitor with explicit settings and memory source, for tests.</summary>
        public MemoryPressureMonitor(bool enabled, MemoryPressureThresholds thresholds, bool protection,
                                     Func<ContainerMemorySample?> read, ILogger<MemoryPressureMonitor> logger)
        {
            Enabled    = enabled;
            Protection = protection;
            _tracker   = new MemoryPressureTracker(thresholds);
            _read      = read;
            _logger    = logger;
        }

        /// <summary>Raised with true when requests start being turned away for memory, false when it stops.</summary>
        public event Action<bool, string>? SheddingChanged;

        /// <summary>True when the monitor runs (the strict OpenVINO build).</summary>
        public bool Enabled { get; }

        /// <summary>True unless CPAI_MEMORY_PROTECTION turned shedding off.</summary>
        public bool Protection { get; }

        /// <summary>The thresholds in use.</summary>
        public MemoryPressureThresholds Thresholds => _tracker.Thresholds;

        /// <summary>True when new inference requests should get HTTP 503 for now.</summary>
        public bool ShouldShedLoad
        {
            get { lock (_gate) return Enabled && Protection && _decision.ShedLoad; }
        }

        /// <summary>The latest reading, for the readiness endpoint and logs.</summary>
        public (ContainerMemorySample? Sample, MemoryPressureDecision Decision, DateTime? SampledUtc) Latest
        {
            get { lock (_gate) return (_sample, _decision, _sampledUtc); }
        }

        /// <summary>Takes one reading. The background loop calls this; tests call it directly.</summary>
        public MemoryPressureDecision Sample(TimeSpan now)
        {
            ContainerMemorySample? sample = _read();
            MemoryPressureDecision previous;
            MemoryPressureDecision decision;
            lock (_gate)
            {
                previous    = _decision;
                decision    = _tracker.Update(sample?.PercentOfLimit, now);
                _sample     = sample;
                _decision   = decision;
                _sampledUtc = DateTime.UtcNow;
            }

            if (decision.Level != previous.Level || decision.ShedLoad != previous.ShedLoad)
            {
                string detail = sample is { } s
                    ? $"{s.WorkingSetBytes / (1024 * 1024)} MiB of {(s.LimitBytes is long l ? l / (1024 * 1024) + " MiB" : "no limit")}"
                      + (s.PercentOfLimit is double p ? $" ({p:0.0}%)" : "")
                    : "no reading";
                LogLevel level = decision.Level >= MemoryPressureLevel.High ? LogLevel.Warning : LogLevel.Information;
                _logger.Log(level, "Container memory {Level}: {Detail}{Shed}", decision.Level, detail,
                            decision.ShedLoad && Protection ? "; turning new inference requests away" : "");

                if (Enabled && Protection && decision.ShedLoad != previous.ShedLoad)
                {
                    try { SheddingChanged?.Invoke(decision.ShedLoad, detail); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Unable to record a stability event"); }
                }
            }

            return decision;
        }

        /// <inheritdoc />
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!Enabled)
                return;

            MemoryPressureThresholds t = Thresholds;
            _logger.LogInformation("Container memory monitor: diagnostics at {Elevated}%, shed load at {High}% after {Sustain} s{Off}",
                                   t.ElevatedPercent, t.HighPercent, t.SustainSeconds,
                                   Protection ? "" : " (protection off: logging only)");
            _logger.LogInformation("Server {Gc}", WorkerGuard.DescribeGc());

            long started = Stopwatch.GetTimestamp();
            using var timer = new PeriodicTimer(Interval);
            do
            {
                try
                {
                    Sample(Stopwatch.GetElapsedTime(started));
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Container memory reading failed");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
    }
}
