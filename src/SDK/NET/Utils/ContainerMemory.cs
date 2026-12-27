using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace CodeProject.AI.SDK.Utils
{
    /// <summary>
    /// One reading of the memory used by the whole container (every process in its cgroup).
    /// </summary>
    /// <param name="UsageBytes">Total memory charged to the container, including page cache.</param>
    /// <param name="InactiveFileBytes">Page cache the kernel can reclaim without pressure.</param>
    /// <param name="LimitBytes">The container's memory limit, or null when there is none.</param>
    public readonly record struct ContainerMemorySample(long UsageBytes, long InactiveFileBytes, long? LimitBytes)
    {
        /// <summary>
        /// Memory the container can't give back without swapping or being killed: usage minus
        /// reclaimable page cache. This is the figure <c>docker stats</c> shows.
        /// </summary>
        public long WorkingSetBytes => Math.Max(0, UsageBytes - InactiveFileBytes);

        /// <summary>Working set as a percentage of the limit, or null when there is no limit.</summary>
        public double? PercentOfLimit
            => LimitBytes is > 0 ? WorkingSetBytes * 100.0 / LimitBytes.Value : null;
    }

    /// <summary>
    /// Reads container-wide memory from cgroup v2, falling back to cgroup v1. GPU driver
    /// allocations that never appear in a process's resident memory are still charged here.
    /// </summary>
    public static class ContainerMemory
    {
        /// <summary>The standard cgroup mount inside a container.</summary>
        public const string DefaultRoot = "/sys/fs/cgroup";

        /// <summary>Reads the current container, or returns null when no cgroup data is available.</summary>
        public static ContainerMemorySample? Read() => Read(DefaultRoot, File.ReadAllText);

        /// <summary>Reads cgroup files below <paramref name="root"/> through an injectable reader.</summary>
        public static ContainerMemorySample? Read(string root, Func<string, string> readText)
        {
            // cgroup v2: memory.current, memory.stat (inactive_file) and memory.max.
            long? usage = ParseBytes(TryRead(readText, Path.Combine(root, "memory.current")));
            if (usage is not null)
            {
                long inactive = ParseStat(TryRead(readText, Path.Combine(root, "memory.stat")), "inactive_file") ?? 0;
                long? limit = WorkerGuard.ParseCgroupMemoryLimit(TryRead(readText, Path.Combine(root, "memory.max")));
                return new ContainerMemorySample(usage.Value, Math.Min(inactive, usage.Value), limit);
            }

            // cgroup v1: the memory controller has its own directory.
            string v1 = Path.Combine(root, "memory");
            usage = ParseBytes(TryRead(readText, Path.Combine(v1, "memory.usage_in_bytes")));
            if (usage is not null)
            {
                long inactive = ParseStat(TryRead(readText, Path.Combine(v1, "memory.stat")), "total_inactive_file") ?? 0;
                long? limit = WorkerGuard.ParseCgroupMemoryLimit(TryRead(readText, Path.Combine(v1, "memory.limit_in_bytes")));
                return new ContainerMemorySample(usage.Value, Math.Min(inactive, usage.Value), limit);
            }

            return null;
        }

        /// <summary>Parses a single non-negative byte count.</summary>
        public static long? ParseBytes(string? text)
            => long.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long value)
               ? value : null;

        /// <summary>Finds <paramref name="key"/> in the "key value" lines of a memory.stat file.</summary>
        public static long? ParseStat(string? text, string key)
        {
            if (string.IsNullOrEmpty(text))
                return null;

            foreach (string line in text.Split('\n'))
            {
                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && parts[0] == key)
                    return ParseBytes(parts[1]);
            }

            return null;
        }

        private static string? TryRead(Func<string, string> readText, string path)
        {
            try { return readText(path); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (KeyNotFoundException) { return null; }
        }
    }
}
