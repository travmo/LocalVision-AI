using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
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
    }
}
