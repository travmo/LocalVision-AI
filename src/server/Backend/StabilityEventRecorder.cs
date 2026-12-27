using System;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Hosting;

using CodeProject.AI.Server.Modules;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>
    /// Writes server starts, OpenVINO worker exits and restarts, and memory load shedding to the
    /// stability event log, so the stability report can tell a quiet week from a noisy one.
    /// </summary>
    public sealed class StabilityEventRecorder : IHostedService
    {
        private readonly StabilityEventLog _log;
        private readonly ModuleProcessServices _processes;
        private readonly MemoryPressureMonitor _memory;

        /// <summary>Creates the recorder.</summary>
        public StabilityEventRecorder(StabilityEventLog log, ModuleProcessServices processes, MemoryPressureMonitor memory)
        {
            _log       = log;
            _processes = processes;
            _memory    = memory;
        }

        /// <inheritdoc />
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _log.Record(StabilityEventLog.ServerStarted);
            _processes.OpenVinoEventRecorded += OnWorkerEvent;
            _memory.SheddingChanged += OnShedding;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task StopAsync(CancellationToken cancellationToken)
        {
            _processes.OpenVinoEventRecorded -= OnWorkerEvent;
            _memory.SheddingChanged -= OnShedding;
            _log.Flush();
            return Task.CompletedTask;
        }

        private void OnWorkerEvent(string kind, string detail, int? exitCode, TimeSpan? ranFor)
        {
            string mapped = kind switch
            {
                "exited"         => StabilityEventLog.WorkerExited,
                "startup-failed" => StabilityEventLog.StartupFailed,
                "restarted"      => StabilityEventLog.WorkerRestarted,
                _                => kind
            };
            _log.Record(mapped, detail, exitCode, ranFor is TimeSpan r ? Math.Round(r.TotalSeconds, 1) : null);
        }

        private void OnShedding(bool shedding, string detail)
            => _log.Record(shedding ? StabilityEventLog.SheddingStarted : StabilityEventLog.SheddingStopped, detail);
    }
}
