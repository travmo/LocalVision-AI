using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CodeProject.AI.SDK.Modules;
using CodeProject.AI.Server;
using CodeProject.AI.Server.Modules;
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

        [Fact]
        public async Task StopOfUnregisteredModuleIsIdempotent()
        {
            var service = new ModuleProcessServices(Options.Create(new VersionConfig()),
                Options.Create(new ServerOptions()), null!, NullLogger<ModuleProcessServices>.Instance,
                null!, null!, null!);
            Assert.True(await service.KillProcess(new ModuleConfig { ModuleId = "test-" + Guid.NewGuid().ToString("N") }));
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
