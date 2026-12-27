using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using CodeProject.AI.Server.Modules;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>Samples server process resources and, when available, its Linux cgroup.</summary>
    public sealed class ResourceTelemetry : BackgroundService
    {
        private const int Capacity = 1440;
        private readonly object _gate = new();
        private readonly Sample[] _samples = new Sample[Capacity];
        private readonly ILogger<ResourceTelemetry> _logger;
        private readonly long _started = Stopwatch.GetTimestamp();
        private int _next, _count;
        private long _peakWorkingSet;
        private double _peakCpu;
        private long? _peakCgroupMemory;
        private double? _peakCgroupCpu;
        private readonly WorkerResourceTracker _workers = new();

        private readonly record struct Sample(DateTime TimestampUtc, double CpuPercent,
            long WorkingSetBytes, long ManagedHeapBytes, double? CgroupCpuPercent,
            long? CgroupMemoryBytes, long? CgroupMemoryLimitBytes, double? CgroupCpuQuotaCores,
            WorkerResourceSample[] Workers, long? WorkerWorkingSetBytes, double? WorkerCpuPercent,
            long? CgroupWorkingSetBytes);

        /// <summary>Initializes the resource sampler.</summary>
        public ResourceTelemetry(ILogger<ResourceTelemetry> logger) => _logger = logger;

        /// <summary>Collects one sample every minute independently of inference traffic.</summary>
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var process = Process.GetCurrentProcess();
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            var previousCpu = process.TotalProcessorTime;
            long previousTimestamp = Stopwatch.GetTimestamp();
            var previousCgroup = CgroupResourceReader.Read();
            long previousCgroupTimestamp = Stopwatch.GetTimestamp();
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    process.Refresh();
                    var cpu = process.TotalProcessorTime;
                    long timestamp = Stopwatch.GetTimestamp();
                    double seconds = Stopwatch.GetElapsedTime(previousTimestamp, timestamp).TotalSeconds;
                    double cpuPercent = Math.Max(0, (cpu - previousCpu).TotalSeconds / seconds * 100);
                    previousCpu = cpu;
                    previousTimestamp = timestamp;
                    var cgroup = CgroupResourceReader.Read();
                    long cgroupTimestamp = Stopwatch.GetTimestamp();
                    double? cgroupCpu = null;
                    double cgroupSeconds = Stopwatch.GetElapsedTime(previousCgroupTimestamp, cgroupTimestamp).TotalSeconds;
                    if (cgroup is { } current && previousCgroup is { } previous
                        && current.CpuUsageMicroseconds >= previous.CpuUsageMicroseconds && cgroupSeconds > 0)
                        cgroupCpu = (current.CpuUsageMicroseconds - previous.CpuUsageMicroseconds) / 1000000.0 / cgroupSeconds * 100;
                    previousCgroup = cgroup;
                    previousCgroupTimestamp = cgroupTimestamp;
                    var workers = _workers.Sample(ModuleProcessServices.SampleWorkerResources(),
                        Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
                    long? workerMemory = workers.Length == 0 ? null : 0L;
                    double? workerCpu = workers.Length == 0 ? null : 0.0;
                    foreach (var worker in workers)
                    {
                        workerMemory += worker.WorkingSetBytes;
                        workerCpu += worker.CpuPercent;
                    }
                    // Usage minus reclaimable page cache: what docker stats shows, and what the
                    // memory protection judges. Usage alone overstates memory by the cache.
                    long? workingSet = CodeProject.AI.SDK.Utils.ContainerMemory.Read()?.WorkingSetBytes;
                    var sample = new Sample(DateTime.UtcNow, cpuPercent,
                        process.WorkingSet64, GC.GetTotalMemory(false), cgroupCpu,
                        cgroup?.MemoryBytes, cgroup?.MemoryLimitBytes, cgroup?.CpuQuotaCores,
                        workers, workerMemory, workerCpu, workingSet);

                    lock (_gate)
                    {
                        _samples[_next] = sample;
                        _next = (_next + 1) % Capacity;
                        _count = Math.Min(_count + 1, Capacity);
                        _peakWorkingSet = Math.Max(_peakWorkingSet, sample.WorkingSetBytes);
                        _peakCpu = Math.Max(_peakCpu, sample.CpuPercent);
                        if (sample.CgroupMemoryBytes is long memory)
                            _peakCgroupMemory = Math.Max(_peakCgroupMemory ?? 0, memory);
                        if (sample.CgroupCpuPercent is double cpuUsage)
                            _peakCgroupCpu = Math.Max(_peakCgroupCpu ?? 0, cpuUsage);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Unable to collect server process resource sample");
                }
            }
        }

        /// <summary>Copies resource samples in a bounded archive interval without holding the lock during disk I/O.</summary>
        public IReadOnlyList<object> ArchiveMinutes(long firstMinute, long endMinuteExclusive)
        {
            if (endMinuteExclusive <= firstMinute || endMinuteExclusive - firstMinute > 5)
                throw new ArgumentOutOfRangeException(nameof(endMinuteExclusive));
            var from = DateTimeOffset.FromUnixTimeSeconds(firstMinute * 60).UtcDateTime;
            var to = DateTimeOffset.FromUnixTimeSeconds(endMinuteExclusive * 60).UtcDateTime;
            var rows = new List<object>();
            lock (_gate)
            {
                for (int i = 0; i < _count; i++)
                {
                    var sample = _samples[(_next - _count + i + Capacity) % Capacity];
                    if (sample.TimestampUtc < from || sample.TimestampUtc >= to) continue;
                    rows.Add(new
                    {
                        timestampUtc = sample.TimestampUtc, cpuPercent = sample.CpuPercent,
                        workingSetBytes = sample.WorkingSetBytes, managedHeapBytes = sample.ManagedHeapBytes,
                        cgroupCpuPercent = sample.CgroupCpuPercent, cgroupMemoryBytes = sample.CgroupMemoryBytes,
                        cgroupMemoryLimitBytes = sample.CgroupMemoryLimitBytes, cgroupCpuQuotaCores = sample.CgroupCpuQuotaCores,
                        cgroupWorkingSetBytes = sample.CgroupWorkingSetBytes,
                        workerWorkingSetBytes = sample.WorkerWorkingSetBytes,
                        workerCpuPercent = sample.WorkerCpuPercent,
                        workers = Array.ConvertAll(sample.Workers, worker => new
                        {
                            moduleId = worker.ModuleId, pid = worker.Pid, startedUtc = worker.StartedUtc,
                            workingSetBytes = worker.WorkingSetBytes, cpuPercent = worker.CpuPercent,
                            observedReplacements = worker.ObservedReplacements
                        })
                    });
                }
            }
            return rows;
        }

        /// <summary>Returns process resource history and sampled lifetime peaks.</summary>
        public object Snapshot(int minutes)
        {
            minutes = Math.Clamp(minutes, 1, Capacity);
            lock (_gate)
            {
                var captured = DateTime.UtcNow;
                var cutoff = captured.AddMinutes(-minutes);
                var points = new List<object>(Math.Min(minutes, _count));
                for (int i = 0; i < _count; i++)
                {
                    var sample = _samples[(_next - _count + i + Capacity) % Capacity];
                    if (sample.TimestampUtc < cutoff || sample.TimestampUtc > captured) continue;
                    points.Add(new
                    {
                        timestampUtc = sample.TimestampUtc,
                        cpuPercent = sample.CpuPercent,
                        workingSetBytes = sample.WorkingSetBytes,
                        managedHeapBytes = sample.ManagedHeapBytes,
                        cgroupCpuPercent = sample.CgroupCpuPercent,
                        cgroupMemoryBytes = sample.CgroupMemoryBytes,
                        cgroupMemoryLimitBytes = sample.CgroupMemoryLimitBytes,
                        cgroupCpuQuotaCores = sample.CgroupCpuQuotaCores,
                        workerWorkingSetBytes = sample.WorkerWorkingSetBytes,
                        workerCpuPercent = sample.WorkerCpuPercent,
                        workers = Array.ConvertAll(sample.Workers, worker => new
                        {
                            moduleId = worker.ModuleId, pid = worker.Pid, startedUtc = worker.StartedUtc,
                            workingSetBytes = worker.WorkingSetBytes, cpuPercent = worker.CpuPercent,
                            observedReplacements = worker.ObservedReplacements
                        })
                    });
                }
                return new
                {
                    scope = "server-process-only",
                    workerScope = "registered-local-module-processes",
                    cgroupScope = "current-linux-cgroup-when-available",
                    cpuBasis = "100-percent-per-logical-core",
                    capturedUtc = captured,
                    uptimeSeconds = Stopwatch.GetElapsedTime(_started).TotalSeconds,
                    windowMinutes = minutes,
                    sampleIntervalSeconds = 60,
                    peakSampledWorkingSetBytes = _count == 0 ? (long?)null : _peakWorkingSet,
                    peakSampledCpuPercent = _count == 0 ? (double?)null : _peakCpu,
                    peakSampledCgroupMemoryBytes = _peakCgroupMemory,
                    peakSampledCgroupCpuPercent = _peakCgroupCpu,
                    points
                };
            }
        }
    }
}
