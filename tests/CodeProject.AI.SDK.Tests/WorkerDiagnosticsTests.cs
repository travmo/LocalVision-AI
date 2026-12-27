using System.Collections;

using CodeProject.AI.SDK.Common;
using CodeProject.AI.SDK.Utils;

using Xunit;

namespace CodeProject.AI.SDK.Tests
{
    public class WorkerDiagnosticsTests
    {
        private const long MiB = 1024 * 1024;

        [Fact]
        public void WorkerGcOverridesPassOnlyGcSettings()
        {
            var env = new Hashtable
            {
                ["CPAI_WORKER_DOTNET_gcServer"]             = "0",
                ["CPAI_WORKER_DOTNET_GCConserveMemory"]     = " 5 ",
                ["CPAI_WORKER_DOTNET_GCHeapHardLimitPercent"] = "",   // empty: ignored
                ["CPAI_WORKER_DOTNET_TieredPGO"]            = "0",    // not a GC setting
                ["CPAI_WORKER_PATH"]                        = "/tmp", // never passed through
                ["DOTNET_gcServer"]                         = "1",    // server-wide, not a worker override
                ["cpai_worker_dotnet_GCgen0size"]           = "0x4000000",
            };

            var overrides = WorkerGuard.WorkerGcOverrides(env);

            Assert.Equal(3, overrides.Count);
            Assert.Contains(overrides, o => o.Key == "DOTNET_gcServer" && o.Value == "0");
            Assert.Contains(overrides, o => o.Key == "DOTNET_GCConserveMemory" && o.Value == "5");
            Assert.Contains(overrides, o => o.Key == "DOTNET_GCgen0size" && o.Value == "0x4000000");
        }

        [Fact]
        public void NoOverridesByDefault()
            => Assert.Empty(WorkerGuard.WorkerGcOverrides(new Hashtable { ["PATH"] = "/usr/bin" }));

        [Fact]
        public void GcDescriptionNamesTheMode()
        {
            string description = WorkerGuard.DescribeGc();
            Assert.True(description.StartsWith("server GC") || description.StartsWith("workstation GC"), description);
        }

        [Theory]
        [InlineData("GCConserveMemory", true)]
        [InlineData("GCHeapHardLimit", true)]
        [InlineData("GCHeapCount", true)]
        [InlineData("GCDynamicAdaptationMode", true)]
        [InlineData("GCNoAffinitize", false)]
        public void ReportsTheGcSettingsThatAffectMemory(string name, bool expected)
            => Assert.Equal(expected, WorkerGuard.IsReportedGcSetting(name));

        [Theory]
        [InlineData("GCHeapHardLimit", "0", false)]          // unset limit: noise
        [InlineData("GCHeapHardLimitPercent", "0", false)]
        [InlineData("GCHeapHardLimit", "2147483648", true)]
        [InlineData("GCConserveMem", "0", true)]             // always shown
        [InlineData("GCDynamicAdaptationMode", "0", true)]
        [InlineData("HeapCount", "4", true)]
        public void UnsetLimitsAreLeftOutOfTheReport(string name, string value, bool expected)
            => Assert.Equal(expected, WorkerGuard.IsReportedGcSetting(name, value));

        [Fact]
        public void ContainerMemoryExitHasItsOwnExplanation()
        {
            Assert.Contains("container memory", WorkerGuard.DescribeExitCode(Constants.ExitContainerMemory));
            Assert.Equal(77, Constants.ExitContainerMemory);
        }

        [Fact]
        public void MemoryReportShowsContainerWorkerAndHeap()
        {
            var report = new WorkerMemoryReport(
                new ContainerMemorySample(2300 * MiB, 200 * MiB, 4096 * MiB),
                new MemoryPressureDecision(MemoryPressureLevel.Normal, false, false, false),
                1200 * MiB, 80 * MiB, 96 * MiB, 10 * MiB, 12);

            string line = report.Format();

            Assert.Contains("container 2100 of 4096 MiB (51.3%, Normal)", line);
            Assert.Contains("reclaimable cache 200 MiB", line);
            Assert.Contains("worker 1200 MiB", line);
            Assert.Contains("GC heap 96 MiB", line);
            Assert.Contains("gen2 collections 12", line);
            Assert.DoesNotContain("turning new requests away", line);
        }

        [Fact]
        public void MemoryReportWithoutCgroupOrLimit()
        {
            var shedding = new MemoryPressureDecision(MemoryPressureLevel.High, true, false, false);
            Assert.StartsWith("container memory unavailable",
                new WorkerMemoryReport(null, default, MiB, 0, 0, 0, 0).Format());
            Assert.Contains("(no limit",
                new WorkerMemoryReport(new ContainerMemorySample(MiB, 0, null), default, MiB, 0, 0, 0, 0).Format());
            Assert.Contains("turning new requests away",
                new WorkerMemoryReport(new ContainerMemorySample(MiB, 0, 2 * MiB), shedding, MiB, 0, 0, 0, 0).Format());
        }
    }
}
