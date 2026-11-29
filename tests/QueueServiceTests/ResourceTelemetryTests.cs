using System;
using System.Collections.Generic;
using System.IO;
using CodeProject.AI.Server.Backend;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace QueueServiceTests
{
    public class ResourceTelemetryTests
    {
        private static CgroupResourceReader.Reading? Read(
            string group = "/", string root = "/", string cpu = "400000 100000",
            string memory = "8589934592", bool missingLimits = false,
            string usage = "usage_usec 123456789", string current = "1996488704",
            bool v2 = true, string directory = "/sys/fs/cgroup")
        {
            var files = new Dictionary<string, string>
            {
                ["/proc/self/cgroup"] = v2 ? "0::" + group : "2:cpu:/docker/test",
                ["/proc/self/mountinfo"] = "35 24 0:30 " + root + " /sys/fs/cgroup ro - cgroup2 cgroup rw",
                [directory + "/cpu.stat"] = usage + "\nuser_usec 12",
                [directory + "/memory.current"] = current
            };
            if (!missingLimits)
            {
                files[directory + "/cpu.max"] = cpu;
                files[directory + "/memory.max"] = memory;
            }
            string ReadText(string path) => files.TryGetValue(path, out var value)
                ? value : throw new FileNotFoundException(path);
            return CgroupResourceReader.Read(ReadText, path => ReadText(path).Split('\n'));
        }

        [Fact]
        public void ReadsContainerCountersAndLimits()
        {
            var data = Read();
            Assert.True(data.HasValue);
            Assert.Equal(123456789L, data.Value.CpuUsageMicroseconds);
            Assert.Equal(1996488704L, data.Value.MemoryBytes);
            Assert.Equal(8589934592L, data.Value.MemoryLimitBytes);
            Assert.Equal(4.0, data.Value.CpuQuotaCores);
        }

        [Theory]
        [InlineData("/docker/test", "/", "/sys/fs/cgroup/docker/test")]
        [InlineData("/docker/test", "/docker/test", "/sys/fs/cgroup")]
        [InlineData("/docker/test/worker", "/docker/test", "/sys/fs/cgroup/worker")]
        [InlineData("/", "/docker/test", "/sys/fs/cgroup")]
        public void ResolvesMountRoots(string group, string root, string directory)
            => Assert.NotNull(Read(group: group, root: root, directory: directory));

        [Fact]
        public void UnlimitedOrMissingLimitsDoNotHideUsage()
        {
            foreach (var data in new[] { Read(cpu: "max 100000", memory: "max"), Read(missingLimits: true) })
            {
                Assert.True(data.HasValue);
                Assert.Null(data.Value.CpuQuotaCores);
                Assert.Null(data.Value.MemoryLimitBytes);
                Assert.Equal(1996488704L, data.Value.MemoryBytes);
            }
        }

        [Fact]
        public void UnsupportedOrInvalidCountersReturnUnavailable()
        {
            Assert.Null(Read(v2: false));
            Assert.Null(Read(usage: "usage_usec invalid"));
            Assert.Null(Read(current: "invalid"));
            Assert.Null(Read(group: "/../escape"));
            Assert.Null(Read(group: "/unrelated", root: "/docker/test"));
        }

        [Fact]
        public void ResourceSnapshotBeforeFirstSampleDoesNotInventMeasurements()
        {
            using var sampler = new ResourceTelemetry(NullLogger<ResourceTelemetry>.Instance);
            var result = JsonSerializer.SerializeToElement(sampler.Snapshot(9999));
            Assert.Equal(1440, result.GetProperty("windowMinutes").GetInt32());
            Assert.Equal(0, result.GetProperty("points").GetArrayLength());
            Assert.Equal(JsonValueKind.Null, result.GetProperty("peakSampledCgroupCpuPercent").ValueKind);
            Assert.Equal(JsonValueKind.Null, result.GetProperty("peakSampledWorkingSetBytes").ValueKind);
        }
    }
}
