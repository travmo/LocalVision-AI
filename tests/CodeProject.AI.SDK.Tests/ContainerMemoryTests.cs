using System.Collections.Generic;
using System.IO;

using CodeProject.AI.SDK.Utils;

using Xunit;

namespace CodeProject.AI.SDK.Tests
{
    public class ContainerMemoryTests
    {
        private const long MiB = 1024 * 1024;

        private static System.Func<string, string> Files(Dictionary<string, string> files)
            => path => files.TryGetValue(path.Replace('\\', '/'), out string? text)
                       ? text : throw new FileNotFoundException(path);

        [Fact]
        public void CgroupV2WorkingSetExcludesReclaimableCache()
        {
            var files = new Dictionary<string, string>
            {
                ["/cg/memory.current"] = "2254857830\n",                       // 2150.5 MiB
                ["/cg/memory.stat"]    = "anon 1900000000\nfile 300000000\ninactive_file 209715200\nactive_file 90000000\n",
                ["/cg/memory.max"]     = "4294967296\n",
            };

            ContainerMemorySample? sample = ContainerMemory.Read("/cg", Files(files));

            Assert.NotNull(sample);
            Assert.Equal(2254857830L, sample!.Value.UsageBytes);
            Assert.Equal(200 * MiB, sample.Value.InactiveFileBytes);
            Assert.Equal(2254857830L - 200 * MiB, sample.Value.WorkingSetBytes);
            Assert.Equal(4096 * MiB, sample.Value.LimitBytes);
            Assert.InRange(sample.Value.PercentOfLimit!.Value, 47.6, 47.7);
        }

        [Fact]
        public void CgroupV2WithoutALimitHasNoPercentage()
        {
            var files = new Dictionary<string, string>
            {
                ["/cg/memory.current"] = "1048576",
                ["/cg/memory.max"]     = "max",
            };

            ContainerMemorySample? sample = ContainerMemory.Read("/cg", Files(files));

            Assert.NotNull(sample);
            Assert.Null(sample!.Value.LimitBytes);
            Assert.Null(sample.Value.PercentOfLimit);
            Assert.Equal(0, sample.Value.InactiveFileBytes); // memory.stat missing
        }

        [Fact]
        public void FallsBackToCgroupV1()
        {
            var files = new Dictionary<string, string>
            {
                ["/cg/memory/memory.usage_in_bytes"] = "3221225472",
                ["/cg/memory/memory.stat"]           = "cache 500000000\ninactive_file 1\ntotal_inactive_file 1073741824\n",
                ["/cg/memory/memory.limit_in_bytes"] = "4294967296",
            };

            ContainerMemorySample? sample = ContainerMemory.Read("/cg", Files(files));

            Assert.NotNull(sample);
            Assert.Equal(2048 * MiB, sample!.Value.WorkingSetBytes); // uses total_inactive_file, not inactive_file
            Assert.Equal(50.0, sample.Value.PercentOfLimit!.Value, 3);
        }

        [Fact]
        public void CgroupV1UnlimitedIsNoLimit()
        {
            var files = new Dictionary<string, string>
            {
                ["/cg/memory/memory.usage_in_bytes"] = "1048576",
                ["/cg/memory/memory.limit_in_bytes"] = "9223372036854771712",
            };

            Assert.Null(ContainerMemory.Read("/cg", Files(files))!.Value.LimitBytes);
        }

        [Fact]
        public void ReclaimableCacheNeverExceedsUsage()
        {
            var files = new Dictionary<string, string>
            {
                ["/cg/memory.current"] = "1000",
                ["/cg/memory.stat"]    = "inactive_file 5000\n",
                ["/cg/memory.max"]     = "10000",
            };

            ContainerMemorySample sample = ContainerMemory.Read("/cg", Files(files))!.Value;
            Assert.Equal(1000, sample.InactiveFileBytes);
            Assert.Equal(0, sample.WorkingSetBytes);
        }

        [Fact]
        public void NoCgroupFilesGiveNoReading()
            => Assert.Null(ContainerMemory.Read("/cg", Files(new Dictionary<string, string>())));

        [Theory]
        [InlineData("garbage")]
        [InlineData("")]
        [InlineData("-5")]
        public void UnreadableUsageGivesNoReading(string usage)
        {
            var files = new Dictionary<string, string> { ["/cg/memory.current"] = usage };
            Assert.Null(ContainerMemory.Read("/cg", Files(files)));
        }

        [Fact]
        public void StatParsingIgnoresSimilarKeys()
        {
            const string stat = "total_inactive_file 99\ninactive_file_extra 7\ninactive_file 42\n";
            Assert.Equal(42, ContainerMemory.ParseStat(stat, "inactive_file"));
            Assert.Equal(99, ContainerMemory.ParseStat(stat, "total_inactive_file"));
            Assert.Null(ContainerMemory.ParseStat(stat, "active_file"));
            Assert.Null(ContainerMemory.ParseStat(null, "inactive_file"));
        }
    }
}
