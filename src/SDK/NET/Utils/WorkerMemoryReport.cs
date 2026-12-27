using System.Globalization;

namespace CodeProject.AI.SDK.Utils
{
    /// <summary>One memory reading taken by a worker's watchdog: the container and the worker itself.</summary>
    /// <param name="Container">Container-wide memory, or null when no cgroup data is available.</param>
    /// <param name="Decision">The pressure level and action for this reading.</param>
    /// <param name="WorkerResidentBytes">The worker's resident memory.</param>
    /// <param name="ManagedBytes">Bytes the GC considers allocated.</param>
    /// <param name="GcHeapSizeBytes">Total size of the GC heap after the last collection.</param>
    /// <param name="FragmentedBytes">Free space inside the GC heap after the last collection.</param>
    /// <param name="Gen2Collections">Full collections so far.</param>
    public sealed record WorkerMemoryReport(ContainerMemorySample? Container, MemoryPressureDecision Decision,
                                            long WorkerResidentBytes, long ManagedBytes, long GcHeapSizeBytes,
                                            long FragmentedBytes, int Gen2Collections)
    {
        private const double MiB = 1024 * 1024;

        /// <summary>A one-line summary for the log.</summary>
        public string Format()
        {
            string container = Container is { } c
                ? $"container {Mb(c.WorkingSetBytes)}"
                  + (c.LimitBytes is long limit ? $" of {Mb(limit)} MiB ({c.PercentOfLimit!.Value.ToString("0.0", CultureInfo.InvariantCulture)}%" : " MiB (no limit")
                  + $", {Decision.Level}), reclaimable cache {Mb(c.InactiveFileBytes)} MiB"
                : "container memory unavailable";

            return $"{container}; worker {Mb(WorkerResidentBytes)} MiB; managed {Mb(ManagedBytes)} MiB, "
                 + $"GC heap {Mb(GcHeapSizeBytes)} MiB, fragmented {Mb(FragmentedBytes)} MiB, gen2 collections {Gen2Collections}"
                 + (Decision.ShedLoad ? "; turning new requests away" : "");
        }

        private static string Mb(long bytes) => (bytes / MiB).ToString("0", CultureInfo.InvariantCulture);
    }
}
