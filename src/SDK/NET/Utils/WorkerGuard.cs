using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime;
using System.Text.RegularExpressions;

using CodeProject.AI.SDK.Common;

namespace CodeProject.AI.SDK.Utils
{
    /// <summary>
    /// Small, testable rules used to keep a long-running worker healthy: how close it may get to
    /// the container memory limit, how long one inference may run, and how long to wait before
    /// restarting a worker that stopped unexpectedly.
    /// </summary>
    public static class WorkerGuard
    {
        // cgroup v1 reports "no limit" as a very large number rather than "max".
        private const long UnlimitedThreshold = long.MaxValue / 2;

        private static readonly TimeSpan[] RestartDelays =
        {
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(15),
            TimeSpan.FromSeconds(30),
            TimeSpan.FromSeconds(60),
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(5),
        };

        /// <summary>A worker that ran at least this long is treated as healthy before it stopped.</summary>
        public static readonly TimeSpan HealthyRunTime = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Parses the contents of a cgroup memory limit file. Returns null when there is no limit.
        /// </summary>
        public static long? ParseCgroupMemoryLimit(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            text = text.Trim();
            if (text.Equals("max", StringComparison.OrdinalIgnoreCase))
                return null;

            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value))
                return null;

            return value <= 0 || value >= UnlimitedThreshold ? null : value;
        }

        /// <summary>
        /// Reads the memory limit of the current container (cgroup v2, then v1). Returns null when
        /// there is no limit or it can't be read.
        /// </summary>
        public static long? ReadCgroupMemoryLimit()
        {
            foreach (string path in new[] { "/sys/fs/cgroup/memory.max",
                                            "/sys/fs/cgroup/memory/memory.limit_in_bytes" })
            {
                try
                {
                    if (File.Exists(path))
                        return ParseCgroupMemoryLimit(File.ReadAllText(path));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            return null;
        }

        /// <summary>The number of bytes a worker may use before it should restart itself.</summary>
        public static long? MemoryBudget(long? limitBytes, int percent)
        {
            if (limitBytes is null || limitBytes <= 0 || percent <= 0 || percent >= 100)
                return null;

            return (long)(limitBytes.Value * (percent / 100.0));
        }

        /// <summary>True when the worker's resident memory has reached its budget.</summary>
        public static bool IsOverMemoryBudget(long residentBytes, long? budgetBytes)
            => budgetBytes is not null && residentBytes >= budgetBytes.Value;

        /// <summary>
        /// True when an inference that started at <paramref name="startedTimestamp"/> (a
        /// <see cref="System.Diagnostics.Stopwatch"/> timestamp, 0 meaning idle) has run longer than
        /// <paramref name="limit"/>.
        /// </summary>
        public static bool IsStalled(long startedTimestamp, long nowTimestamp, long timestampFrequency,
                                     TimeSpan limit)
        {
            if (startedTimestamp == 0 || limit <= TimeSpan.Zero || timestampFrequency <= 0)
                return false;

            double seconds = (nowTimestamp - startedTimestamp) / (double)timestampFrequency;
            return seconds >= limit.TotalSeconds;
        }

        /// <summary>How long to wait before restart attempt number <paramref name="attempt"/> (0-based).</summary>
        public static TimeSpan RestartDelay(int attempt)
            => RestartDelays[Math.Clamp(attempt, 0, RestartDelays.Length - 1)];

        /// <summary>Reads a whole-number setting, falling back when it's missing or out of range.</summary>
        public static int ReadSetting(string? value, int fallback, int min, int max)
            => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
               && parsed >= min && parsed <= max ? parsed : fallback;

        /// <summary>Prefix for environment variables that set .NET GC options for module workers only.</summary>
        public const string WorkerGcPrefix = "CPAI_WORKER_";

        private static readonly Regex WorkerGcVariable =
            new("^CPAI_WORKER_DOTNET_(GC[A-Za-z0-9_]+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>
        /// Maps <c>CPAI_WORKER_DOTNET_GC*</c> variables to the <c>DOTNET_GC*</c> variables a worker
        /// should start with, so GC settings can be benchmarked on workers without changing the
        /// server. Only GC settings pass through, keeping the setting's own spelling (for example
        /// <c>CPAI_WORKER_DOTNET_gcServer=0</c> gives the worker <c>DOTNET_gcServer=0</c>).
        /// Empty values are ignored.
        /// </summary>
        public static IReadOnlyList<KeyValuePair<string, string>> WorkerGcOverrides(IDictionary environment)
        {
            var overrides = new List<KeyValuePair<string, string>>();
            foreach (DictionaryEntry entry in environment)
            {
                if (entry.Key is not string key || entry.Value is not string value || value.Trim().Length == 0)
                    continue;

                Match match = WorkerGcVariable.Match(key);
                if (match.Success)
                    overrides.Add(new KeyValuePair<string, string>("DOTNET_" + match.Groups[1].Value, value.Trim()));
            }

            overrides.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            return overrides;
        }

        /// <summary>
        /// The garbage collector settings this process is actually running with, as the runtime
        /// reports them (so environment variables and runtimeconfig.json are both reflected).
        /// </summary>
        public static string DescribeGc()
        {
            var parts = new List<string> { GCSettings.IsServerGC ? "server GC" : "workstation GC",
                                           $"{GCSettings.LatencyMode} latency" };
            foreach (var setting in GC.GetConfigurationVariables())
            {
                string value = Convert.ToString(setting.Value, CultureInfo.InvariantCulture) ?? "";
                if (IsReportedGcSetting(setting.Key, value))
                    parts.Add($"{setting.Key}={value}");
            }

            return string.Join(", ", parts);
        }

        private static readonly string[] ReportedGcSettings =
            { "Concurrent", "Conserve", "HardLimit", "HeapCount", "DynamicAdaptation", "RegionSize" };

        /// <summary>
        /// True for GC settings worth showing in a memory report. Unset limits (a value of 0) are
        /// left out; conserve-memory and dynamic adaptation are always shown.
        /// </summary>
        public static bool IsReportedGcSetting(string name, string value = "")
        {
            bool alwaysShown = name.Contains("Conserve", StringComparison.OrdinalIgnoreCase)
                               || name.Contains("DynamicAdaptation", StringComparison.OrdinalIgnoreCase);
            if (!alwaysShown && value == "0")
                return false;

            foreach (string fragment in ReportedGcSettings)
                if (name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>A short explanation of a worker exit code, for the server log.</summary>
        public static string DescribeExitCode(int? exitCode) => exitCode switch
        {
            null                    => "exit code unknown",
            0                       => "exit code 0",
            137 or -9               => $"exit code {exitCode}: killed, usually because the container ran out of memory",
            Constants.ExitStalled   => $"exit code {exitCode}: an inference stalled, so the worker restarted itself",
            Constants.ExitMemory    => $"exit code {exitCode}: memory reached its limit, so the worker restarted itself",
            Constants.ExitContainerMemory => $"exit code {exitCode}: container memory stayed critical, so the worker restarted itself",
            _ when exitCode > 128   => $"exit code {exitCode}: stopped by signal {exitCode - 128}",
            _                       => $"exit code {exitCode}",
        };
    }
}
