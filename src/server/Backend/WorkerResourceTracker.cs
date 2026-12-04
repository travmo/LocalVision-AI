using System;
using System.Collections.Generic;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>A detached reading of one registered local module process.</summary>
    public readonly record struct WorkerProcessReading(string ModuleId, int Pid, DateTime StartedUtc,
        long WorkingSetBytes, double TotalCpuSeconds);

    /// <summary>One sampled worker identity and its resources. Replacement count is since sampler startup.</summary>
    public readonly record struct WorkerResourceSample(string ModuleId, int Pid, DateTime StartedUtc,
        long WorkingSetBytes, double? CpuPercent, int ObservedReplacements);

    /// <summary>Tracks bounded worker identities and derives CPU use from adjacent monotonic samples.</summary>
    public sealed class WorkerResourceTracker
    {
        private const int Capacity = 64;
        private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);
        private long _sequence;

        private readonly record struct State(WorkerProcessReading Reading, double Seconds, long Sequence, int Replacements);

        /// <summary>Samples at most 64 tracked modules. Missing readings do not imply zero resource use.</summary>
        public WorkerResourceSample[] Sample(IReadOnlyList<WorkerProcessReading> readings, double monotonicSeconds)
        {
            _sequence++;
            var result = new List<WorkerResourceSample>(Math.Min(readings.Count, Capacity));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var reading in readings)
            {
                if (result.Count >= Capacity) break;
                if (string.IsNullOrWhiteSpace(reading.ModuleId) || reading.ModuleId.Length > 100 ||
                    reading.Pid <= 0 || reading.WorkingSetBytes < 0 || !double.IsFinite(reading.TotalCpuSeconds) ||
                    reading.TotalCpuSeconds < 0 || !seen.Add(reading.ModuleId)) continue;
                double? cpu = null;
                int replacements = 0;
                if (_states.TryGetValue(reading.ModuleId, out var previous))
                {
                    bool same = previous.Reading.Pid == reading.Pid && previous.Reading.StartedUtc == reading.StartedUtc;
                    replacements = previous.Replacements;
                    if (!same && replacements < int.MaxValue) replacements++;
                    double elapsed = monotonicSeconds - previous.Seconds;
                    if (same && previous.Sequence == _sequence - 1 && elapsed > 0 &&
                        reading.TotalCpuSeconds >= previous.Reading.TotalCpuSeconds)
                        cpu = (reading.TotalCpuSeconds - previous.Reading.TotalCpuSeconds) / elapsed * 100;
                }
                else if (_states.Count >= Capacity) continue;
                _states[reading.ModuleId] = new State(reading, monotonicSeconds, _sequence, replacements);
                result.Add(new WorkerResourceSample(reading.ModuleId, reading.Pid, reading.StartedUtc,
                    reading.WorkingSetBytes, cpu, replacements));
            }
            return result.ToArray();
        }
    }
}
