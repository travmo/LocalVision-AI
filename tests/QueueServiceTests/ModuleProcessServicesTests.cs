using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CodeProject.AI.SDK.Modules;
using CodeProject.AI.Server;
using CodeProject.AI.Server.Backend;
using CodeProject.AI.Server.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace QueueServiceTests
{
    public class ModuleProcessServicesTests
    {
        // An unstarted Process has no observable exit state. Exercise the
        // failure path without spawning or killing a real worker.
        [Fact]
        public async Task UnknownExitStateDoesNotDiscardWorkerOrReportSuccess()
        {
            var service = new ModuleProcessServices(Options.Create(new VersionConfig()),
                Options.Create(new ServerOptions()), null!, NullLogger<ModuleProcessServices>.Instance,
                null!, null!, null!);
            string id = "test-" + Guid.NewGuid().ToString("N");
            var module = new ModuleConfig { ModuleId = id };
            var status = new ProcessStatus { ModuleId = id, Status = ProcessStatusType.Started };
            var registry = (ConcurrentDictionary<string, Process>)typeof(ModuleProcessServices)
                .GetField("_runningProcesses", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            using var process = new Process();
            service.Add(id, status);
            Assert.True(registry.TryAdd(id, process));
            try
            {
                Assert.False(await service.KillProcess(module));
                Assert.True(registry.TryGetValue(id, out var registered));
                Assert.Same(process, registered);
                Assert.NotEqual(ProcessStatusType.Stopped, status.Status);
            }
            finally
            {
                registry.TryRemove(id, out _);
                service.RemoveProcessStatus(id);
            }
        }

        [Theory]
        [InlineData(true,  "ObjectDetectionYOLOv5Net", ProcessStatusType.Started,  true)]
        [InlineData(true,  "ObjectDetectionYOLOv5Net", ProcessStatusType.Stopping, false)]
        [InlineData(true,  "ObjectDetectionYOLOv5Net", ProcessStatusType.Starting, false)]
        [InlineData(true,  "ObjectDetectionYOLOv5Net", ProcessStatusType.FailedStart, false)]
        [InlineData(true,  "SomeOtherModule",          ProcessStatusType.Started,  false)]
        [InlineData(false, "ObjectDetectionYOLOv5Net", ProcessStatusType.Started,  false)]
        public void OnlyARunningOpenVinoWorkerIsRestartedAfterItExits(bool openVino, string moduleId,
                                                                      ProcessStatusType statusAtExit,
                                                                      bool expected)
        {
            var service = new ModuleProcessServices(Options.Create(new VersionConfig()),
                Options.Create(new ServerOptions { RequireOpenVinoWarmup = openVino }), null!,
                NullLogger<ModuleProcessServices>.Instance, null!, null!, null!);
            var method = typeof(ModuleProcessServices).GetMethod("ShouldRestartAfterExit",
                BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.Equal(expected, (bool)method.Invoke(service, new object[] { moduleId, statusAtExit })!);
        }

        private static ModuleProcessServices OpenVinoService(bool openVino = true)
            => new(Options.Create(new VersionConfig()),
                   Options.Create(new ServerOptions { RequireOpenVinoWarmup = openVino }), null!,
                   NullLogger<ModuleProcessServices>.Instance, null!, null!, null!);

        private static bool ShouldRecover(ModuleProcessServices service, string moduleId, ProcessStatusType? status)
            => (bool)typeof(ModuleProcessServices)
                .GetMethod("ShouldRecoverFailedStart", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(service, new object?[] { moduleId, status })!;

        [Theory]
        [InlineData(true,  "ObjectDetectionYOLOv5Net", ProcessStatusType.FailedStart, true)]
        [InlineData(true,  "ObjectDetectionYOLOv5Net", ProcessStatusType.Stopping,    false)]
        [InlineData(true,  "ObjectDetectionYOLOv5Net", ProcessStatusType.Stopped,     false)]
        [InlineData(true,  "ObjectDetectionYOLOv5Net", ProcessStatusType.Started,     false)]
        [InlineData(true,  "SomeOtherModule",          ProcessStatusType.FailedStart, false)]
        [InlineData(false, "ObjectDetectionYOLOv5Net", ProcessStatusType.FailedStart, false)]
        public void OnlyAFailedOpenVinoStartIsRetried(bool openVino, string moduleId,
                                                      ProcessStatusType status, bool expected)
            => Assert.Equal(expected, ShouldRecover(OpenVinoService(openVino), moduleId, status));

        [Fact]
        public void UnknownStatusIsNotRetried()
            => Assert.False(ShouldRecover(OpenVinoService(), "ObjectDetectionYOLOv5Net", null));

        [Fact]
        public async Task HostShutdownStopsStartupRecovery()
        {
            var service = OpenVinoService();
            Assert.True(ShouldRecover(service, "ObjectDetectionYOLOv5Net", ProcessStatusType.FailedStart));

            var module = new ModuleConfig { ModuleId = "test-" + Guid.NewGuid().ToString("N") };
            Assert.True(await service.KillProcess(module, hostShutdown: true, CancellationToken.None));

            Assert.False(ShouldRecover(service, "ObjectDetectionYOLOv5Net", ProcessStatusType.FailedStart));
        }

        [Fact]
        public void RestartHistoryKeepsTheLatestTwenty()
        {
            var service = OpenVinoService();
            Assert.Empty(service.OpenVinoRestartHistory());

            MethodInfo record = typeof(ModuleProcessServices)
                .GetMethod("RecordRestartEvent", BindingFlags.NonPublic | BindingFlags.Instance)!;
            for (int i = 0; i < 25; i++)
                record.Invoke(service, new object?[] { "exited", $"exit {i}", TimeSpan.FromSeconds(i), 137 });

            var history = service.OpenVinoRestartHistory();
            Assert.Equal(20, history.Count);
            Assert.Equal("exit 5", history[0].Detail);
            Assert.Equal("exit 24", history[^1].Detail);
            Assert.Equal(24, history[^1].RanForSeconds);
        }

        [Fact]
        public async Task StopOfUnregisteredModuleIsIdempotent()
        {
            var service = new ModuleProcessServices(Options.Create(new VersionConfig()),
                Options.Create(new ServerOptions()), null!, NullLogger<ModuleProcessServices>.Instance,
                null!, null!, null!);
            Assert.True(await service.KillProcess(new ModuleConfig { ModuleId = "test-" + Guid.NewGuid().ToString("N") }));
        }

        [Fact]
        public async Task WorkerThatExitsBeforeQuitResponseStopsCleanly()
        {
            string id = "test-" + Guid.NewGuid().ToString("N");
            var module = new ModuleConfig { ModuleId = id, LaunchSettings = new LaunchSettings { Queue = id } };
            var status = new ProcessStatus { ModuleId = id, Status = ProcessStatusType.Started };
            var queue = new QueueServices(Options.Create(new QueueProcessingOptions()),
                NullLogger<QueueServices>.Instance);
            var serverOptions = Options.Create(new ServerOptions());
            string directory = Path.GetTempPath();
            var settings = new ModuleSettings(new ConfigurationBuilder().Build(), serverOptions,
                Options.Create(new ModuleOptions
                {
                    DelayAfterStoppingModulesSecs = 0,
                    RuntimesDirPath = directory,
                    ModulesDirPath = directory,
                    PreInstalledModulesDirPath = directory,
                    DemoModulesDirPath = directory,
                    ExternalModulesDirPath = directory,
                    DownloadedModulePackagesDirPath = directory,
                    DownloadedModelsPackagesDirPath = directory,
                    ModuleInstallerScriptsDirPath = directory
                }), NullLogger<ModuleSettings>.Instance);
            var service = new ModuleProcessServices(Options.Create(new VersionConfig()),
                serverOptions, queue, NullLogger<ModuleProcessServices>.Instance, settings, null!, null!);
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
                    Arguments = OperatingSystem.IsWindows() ? "/d /c set /p line=" : "-c \"read -r line\"",
                    RedirectStandardInput = true,
                    UseShellExecute = false
                }
            };

            Assert.True(process.Start());
            using var input = process.StandardInput;
            service.Add(id, status);
            Assert.True(Registry.TryAdd(id, process));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                Task<bool> stop = service.KillProcess(module, hostShutdown: true, timeout.Token);
                var quit = await queue.DequeueRequestAsync(id, timeout.Token);
                Assert.NotNull(quit);
                Assert.Equal("quit", quit.reqtype, ignoreCase: true);

                // The queue wait may finish after the process has already exited.
                input.Close();
                await process.WaitForExitAsync(timeout.Token);
                Assert.True(queue.SetResult(quit.reqid, "{}"));

                Assert.True(await stop.WaitAsync(timeout.Token));
                Assert.False(Registry.ContainsKey(id));
                Assert.Equal(ProcessStatusType.Stopped, status.Status);
            }
            finally
            {
                Registry.TryRemove(id, out _);
                service.RemoveProcessStatus(id);
            }
        }

        private static ConcurrentDictionary<string, Process> Registry =>
            (ConcurrentDictionary<string, Process>)typeof(ModuleProcessServices)
                .GetField("_runningProcesses", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

        private static bool ConfirmStartup(string id, Process process, ProcessStatus status)
            => (bool)typeof(ModuleProcessServices)
                .GetMethod("TryConfirmWorkerStarted", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object[] { id, process, status })!;

        [Fact]
        public async Task WorkerThatExitsDuringStartupIsNotReportedAsStarted()
        {
            string id = "test-" + Guid.NewGuid().ToString("N");
            var status = new ProcessStatus { ModuleId = id, Status = ProcessStatusType.Starting };
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
                    Arguments = OperatingSystem.IsWindows() ? "/c exit 7" : "-c \"exit 7\"",
                    UseShellExecute = false
                }
            };
            Assert.True(process.Start());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(timeout.Token);
            Assert.True(Registry.TryAdd(id, process));
            try
            {
                Assert.False(ConfirmStartup(id, process, status));
                Assert.Equal(ProcessStatusType.FailedStart, status.Status);
            }
            finally { Registry.TryRemove(id, out _); }
        }

        [Fact]
        public void LiveRegisteredWorkerCanBeConfirmedButStoppingWorkerCannot()
        {
            string id = "test-" + Guid.NewGuid().ToString("N");
            var status = new ProcessStatus { ModuleId = id, Status = ProcessStatusType.Starting };
            using var process = Process.GetCurrentProcess();
            Assert.True(Registry.TryAdd(id, process));
            try
            {
                Assert.True(ConfirmStartup(id, process, status));
                Assert.Equal(ProcessStatusType.Started, status.Status);
                status.Status = ProcessStatusType.Stopping;
                Assert.False(ConfirmStartup(id, process, status));
                Assert.Equal(ProcessStatusType.Stopping, status.Status);
            }
            finally { Registry.TryRemove(id, out _); }
        }

        [Fact]
        public void OldStartupCannotOverwriteReplacementStatus()
        {
            string id = "test-" + Guid.NewGuid().ToString("N");
            var status = new ProcessStatus { ModuleId = id, Status = ProcessStatusType.Starting };
            using var previous = new Process();
            using var replacement = Process.GetCurrentProcess();
            Assert.True(Registry.TryAdd(id, replacement));
            try
            {
                Assert.False(ConfirmStartup(id, previous, status));
                Assert.Equal(ProcessStatusType.Starting, status.Status);
                Assert.Same(replacement, Registry[id]);
            }
            finally { Registry.TryRemove(id, out _); }
        }
    }
}
