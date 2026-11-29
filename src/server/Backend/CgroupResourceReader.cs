using System;
using System.Globalization;
using System.IO;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>Reads the current Linux cgroup v2; unsupported environments return no data.</summary>
    public static class CgroupResourceReader
    {
        /// <summary>A cumulative CPU counter and current memory and CPU limits.</summary>
        public readonly record struct Reading(long CpuUsageMicroseconds, long MemoryBytes,
            long? MemoryLimitBytes, double? CpuQuotaCores);

        /// <summary>Reads the current cgroup if its standard v2 mount is accessible.</summary>
        public static Reading? Read()
        {
            if (!OperatingSystem.IsLinux()) return null;
            return Read(File.ReadAllText, File.ReadLines);
        }

        /// <summary>Reads cgroup data through injectable file readers for deterministic validation.</summary>
        public static Reading? Read(Func<string, string> readText,
                                    Func<string, System.Collections.Generic.IEnumerable<string>> readLines)
        {
            try
            {
                string? group = null;
                foreach (string line in readLines("/proc/self/cgroup"))
                    if (line.StartsWith("0::", StringComparison.Ordinal))
                    {
                        group = line.Substring(3);
                        break;
                    }
                if (group is null || !group.StartsWith("/", StringComparison.Ordinal)) return null;

                // Only accept the standard cgroup2 mount. Its mount root can differ
                // from the namespace-relative path reported by /proc/self/cgroup.
                string? mountRoot = null;
                foreach (string line in readLines("/proc/self/mountinfo"))
                {
                    string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    int separator = Array.IndexOf(parts, "-");
                    if (parts.Length > 5 && separator >= 0 && separator + 1 < parts.Length
                        && parts[4] == "/sys/fs/cgroup" && parts[separator + 1] == "cgroup2")
                    {
                        mountRoot = parts[3];
                        break;
                    }
                }
                if (mountRoot is null) return null;
                string relative;
                if (group == "/") relative = "";
                else if (mountRoot == "/") relative = group.TrimStart('/');
                else if (group == mountRoot) relative = "";
                else if (group.StartsWith(mountRoot + "/", StringComparison.Ordinal))
                    relative = group.Substring(mountRoot.Length + 1);
                else return null;

                if (relative.StartsWith("/", StringComparison.Ordinal) || relative.Contains('\\')
                    || relative.Split('/').ContainsTraversal()) return null;
                string directory = Path.Combine("/sys/fs/cgroup", relative);
                long? usage = null;
                foreach (string line in readLines(Path.Combine(directory, "cpu.stat")))
                {
                    if (line.StartsWith("usage_usec ", StringComparison.Ordinal)
                        && long.TryParse(line.Substring(11), NumberStyles.None, CultureInfo.InvariantCulture, out long value))
                        usage = value;
                }
                if (usage is null || !long.TryParse(readText(Path.Combine(directory, "memory.current")).Trim(),
                    NumberStyles.None, CultureInfo.InvariantCulture, out long memory)) return null;

                long? limit = null;
                string? memoryMax = ReadOptional(readText, Path.Combine(directory, "memory.max"));
                if (long.TryParse(memoryMax?.Trim(),
                    NumberStyles.None, CultureInfo.InvariantCulture, out long max)) limit = max;

                double? quota = null;
                string[] cpuMax = (ReadOptional(readText, Path.Combine(directory, "cpu.max")) ?? "")
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (cpuMax.Length == 2 && long.TryParse(cpuMax[0], NumberStyles.None,
                    CultureInfo.InvariantCulture, out long budget) && long.TryParse(cpuMax[1],
                    NumberStyles.None, CultureInfo.InvariantCulture, out long period) && period > 0)
                    quota = (double)budget / period;

                return new Reading(usage.Value, memory, limit, quota);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static string? ReadOptional(Func<string, string> readText, string path)
        {
            try { return readText(path); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static bool ContainsTraversal(this string[] segments)
        {
            foreach (string segment in segments)
                if (segment == "." || segment == "..") return true;
            return false;
        }
    }
}
