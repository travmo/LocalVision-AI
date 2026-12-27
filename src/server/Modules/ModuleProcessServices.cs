using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using CodeProject.AI.SDK;
using CodeProject.AI.SDK.Utils;
using CodeProject.AI.Server.Backend;
using CodeProject.AI.Server.Models;
using CodeProject.AI.SDK.Modules;
using CodeProject.AI.SDK.Backend;
using CodeProject.AI.SDK.Common;

namespace CodeProject.AI.Server.Modules
{
    /// <summary>
    /// Manages the ModuleProcesses.
    /// </summary>
    public class ModuleProcessServices
    {
        private static readonly ConcurrentDictionary<string, ProcessStatus> _processStatuses  = new();
        private static readonly ConcurrentDictionary<string, Process>       _runningProcesses = new();

        private readonly VersionConfig                  _versionConfig;
        private readonly ServerOptions                  _serverOptions;
        private readonly QueueServices                  _queueServices;
        private readonly ILogger<ModuleProcessServices> _logger;
        private readonly ModuleSettings                 _moduleSettings;
        private readonly ModelDownloader                _modelDownloader;
        private readonly BackendRouteMap                _routeMap;
        private const string OpenVinoModuleId = "ObjectDetectionYOLOv5Net";
        private Process? _warmedOpenVinoProcess;
        private ModuleConfig? _openVinoModule;
        private int _openVinoRestartAttempt;
        private readonly RestartGate _openVinoRestartGate = new();
        private volatile bool _hostStopping;
        private readonly object _restartHistoryLock = new();
        private readonly Queue<OpenVinoRestartEvent> _restartHistory = new();
        private const int RestartHistoryLength = 20;

        /// <summary>One entry in the OpenVINO worker's exit and restart history.</summary>
        /// <param name="TimeUtc">When it happened.</param>
        /// <param name="Event">"exited", "startup-failed" or "restarted".</param>
        /// <param name="Detail">The exit code explanation or other detail.</param>
        /// <param name="RanForSeconds">How long the worker had run, when known.</param>
        public sealed record OpenVinoRestartEvent(DateTime TimeUtc, string Event, string Detail, double? RanForSeconds);

        /// <summary>
        /// Initializes a new instance of the ModuleProcessServices class.
        /// </summary>
        /// <param name="versionOptions">The server version Options</param>
        /// <param name="serverOptions">The Server Options.</param>
        /// <param name="queueServices">The QueueServices instance.</param>
        /// <param name="logger">The Logger.</param>
        /// <param name="moduleSettings">The module settings.</param>
        /// <param name="modelDownloader">The model downloader</param>
        /// <param name="routeMap">The BackendRouteMap.</param>
        public ModuleProcessServices(IOptions<VersionConfig> versionOptions,
                                     IOptions<ServerOptions> serverOptions,
                                     QueueServices queueServices, 
                                     ILogger<ModuleProcessServices> logger,
                                     ModuleSettings moduleSettings,
                                     ModelDownloader modelDownloader,
                                     BackendRouteMap routeMap)
        {
            _versionConfig   = versionOptions.Value;
            _serverOptions   = serverOptions.Value;
            _queueServices   = queueServices;
            _logger          = logger;
            _moduleSettings  = moduleSettings;
            _modelDownloader = modelDownloader;
            _routeMap        = routeMap;
        }

        /// <summary>
        /// Gets the count of processes.
        /// </summary>
        public int Count => _processStatuses.Count;

        internal bool RequiresOpenVinoWarmup(string moduleId)
            => _serverOptions.RequireOpenVinoWarmup && moduleId.EqualsIgnoreCase(OpenVinoModuleId);

        internal bool OpenVinoWarmupEnabled => _serverOptions.RequireOpenVinoWarmup;

        internal bool IsOpenVinoReady()
        {
            if (!TryGetProcessStatus(OpenVinoModuleId, out ProcessStatus? status) || status is null)
                return false;

            lock (status)
            {
                if (status.Status != ProcessStatusType.Started ||
                    !_runningProcesses.TryGetValue(OpenVinoModuleId, out Process? process) ||
                    !ReferenceEquals(process, _warmedOpenVinoProcess))
                    return false;

                return !process.HasExited;
            }
        }

        /// <summary>Reads bounded resource measurements from registered local module processes.</summary>
        public static IReadOnlyList<WorkerProcessReading> SampleWorkerResources()
        {
            var readings = new List<WorkerProcessReading>();
            foreach (var entry in _runningProcesses.Take(64))
            {
                try
                {
                    var process = entry.Value;
                    process.Refresh();
                    if (process.HasExited) continue;
                    readings.Add(new WorkerProcessReading(entry.Key, process.Id, process.StartTime.ToUniversalTime(),
                        process.WorkingSet64, process.TotalProcessorTime.TotalSeconds));
                }
                catch (InvalidOperationException) { } // Process may have exited or been disposed.
                catch (System.ComponentModel.Win32Exception) { }
                catch (NotSupportedException) { }
                catch (UnauthorizedAccessException) { }
            }
            return readings;
        }

        /// <summary>
        /// An event that is raised when a module's state changes.
        /// </summary>
        public Func<ModuleConfig, Task>? OnModuleStateChange { get; set; } = null;

        /// <summary>
        /// Gets the environment variables applied to all processes.
        /// </summary>
        public Dictionary<string, object>? GlobalEnvironmentVariables
        {
            get { return _serverOptions?.EnvironmentVariables; }
        }

        /// <summary>
        /// Adds a ProcessProcessStatus for a module.
        /// </summary>
        /// <param name="moduleId">The ModuleId.</param>
        /// <param name="processStatus">The ProcessStatus</param>
        public void Add(string moduleId, ProcessStatus processStatus)
        {
            _processStatuses.TryAdd(moduleId, processStatus);
        }

        /// <summary>
        /// Gets the ProcessStatus for a module.
        /// </summary>
        /// <param name="moduleId">The moduleId</param>
        /// <returns>The ProcessStatus or null if not available.</returns>
        public ProcessStatus? GetProcessStatus(string moduleId)
        {
            _processStatuses.TryGetValue(moduleId, out ProcessStatus? processStatus);
            return processStatus;
        }

        /// <summary>
        /// Try and get a modules ProcessStatus.
        /// </summary>
        /// <param name="moduleId">The Module Id.</param>
        /// <param name="status">The ProcessStatus object to hold the result.</param>
        /// <returns>True if successful.</returns>
        public bool TryGetProcessStatus(string moduleId, out ProcessStatus? status)
        {
            return _processStatuses.TryGetValue(moduleId, out status) && status is not null;
        }

        /// <summary>
        /// Gets an IEnumerable of the ProcessStatuses.
        /// </summary>
        /// <returns>The list of ProcessStatuses.</returns>
        public IEnumerable<ProcessStatus> ListProcessStatuses()
        {
            return _processStatuses.Values;
        }

        /// <summary>
        /// Removes the ProcessStatus for a module.
        /// </summary>
        /// <param name="moduleId">The module id.</param>
        /// <returns>True if successful.</returns>
        public bool RemoveProcessStatus(string moduleId)
        {
            if (_processStatuses.ContainsKey(moduleId))
                return _processStatuses.TryRemove(moduleId, out _);

            return true;
        }

        /// <summary>
        /// Updates info on when the given module was last seen.
        /// </summary>
        /// <param name="moduleId">The Id of the module</param>
        /// <returns>True on success; false otherwise</returns>
        public bool UpdateModuleLastSeen(string moduleId)
        {
            if (string.IsNullOrEmpty(moduleId))
                return false;

            if (!TryGetProcessStatus(moduleId, out ProcessStatus? processStatus))
                return false;

            if (!RequiresOpenVinoWarmup(moduleId) && processStatus!.Status != ProcessStatusType.Stopping
                && processStatus.Status != ProcessStatusType.Started)
                processStatus.Status = ProcessStatusType.Started;

            processStatus!.Started ??= DateTime.UtcNow;
            processStatus.LastSeen = DateTime.UtcNow;

            return true;
        }

        /// <summary>
        /// Updates the count of the number of times the given module has processed a request. In
        /// doing so it will also update the time we last saw the module.
        /// </summary>
        /// <param name="moduleId">The Id of the module</param>
        /// <returns>True on success; false otherwise</returns>
        public bool UpdateModuleProcessingCount(string moduleId)
        {
            if (string.IsNullOrEmpty(moduleId))
                return false;

            if (!TryGetProcessStatus(moduleId, out ProcessStatus? processStatus))
                return false;

            lock (processStatus!)
            {
                processStatus.IncrementRequestCount();
            }

            return false;
        }

        /// <summary>
        /// Advises that this module may (or may not) be shutting down. This allows the ProcessStatus
        /// 'Status' property to have up-to-date info for when it next reports back to the UI.
        /// </summary>
        /// <param name="moduleId">The ID of the module</param>
        /// <param name="signalShutdown">Whether or not this process is shutting down</param>
        /// <returns>True on success; false otherwise</returns>
        public bool AdviseProcessShutdown(string moduleId, bool signalShutdown = true)
        {
            if (string.IsNullOrEmpty(moduleId))
                return false;

            if (!TryGetProcessStatus(moduleId, out ProcessStatus? processStatus))
                return false;

            lock (processStatus!)
            {
                processStatus.Status = signalShutdown ? ProcessStatusType.Stopping : ProcessStatusType.Started;
            }

            return true;
        }

        /// <summary>
        /// Updates the inferenceDevice, bool canUseGPU information for a module.
        /// HACK: This is a legacy hack for Modules for server &lt;= 2.5.1. Remove when server &gt;= 2.6
        /// </summary>
        /// <param name="moduleId">The ID of the module</param>
        /// <param name="inferenceDevice">The execution provider, typically the GPU library in use</param>
        /// <param name="canUseGPU">Whether or not the module can use the current GPU</param>
        /// <returns>True on success; false otherwise</returns>
        public bool UpdateProcessStatusData(string moduleId, string? inferenceDevice, bool? canUseGPU)
        {
            if (string.IsNullOrEmpty(moduleId))
                return false;

            if (!TryGetProcessStatus(moduleId, out ProcessStatus? processStatus))
                return false;

            lock (processStatus!)
            {
                processStatus.StatusData?.TryAdd("InferenceDevice", inferenceDevice);
                processStatus.StatusData?.TryAdd("CanUseGPU",       canUseGPU);
            }

            return true;
        }

        /// <summary>
        /// Updates the status information for a module. This info is passed back from a module and
        /// is ad-hoc data: nothing can be assumed. It's just the bag of info the module has decided
        /// to share with the world.
        /// </summary>
        /// <param name="moduleId">The ID of the module</param>
        /// <param name="statusData">The status data bag</param>
        /// <returns>True on success; false otherwise</returns>
        public bool UpdateProcessStatusData(string moduleId, JsonObject? statusData)
        {
            if (string.IsNullOrEmpty(moduleId))
                return false;

            if (!TryGetProcessStatus(moduleId, out ProcessStatus? processStatus))
                return false;

            lock (processStatus!)
            {
                processStatus.StatusData = statusData;
            }

            return true;
        }

        /// <summary>
        /// Kills a process
        /// </summary>
        /// <param name="module">The module for the process to be killed</param>
        /// <returns>true on success</returns>
        public Task<bool> KillProcess(ModuleConfig module)
            => KillProcess(module, false, CancellationToken.None);

        /// <summary>Stops a module; host shutdown uses a shorter quit acknowledgement budget.</summary>
        public async Task<bool> KillProcess(ModuleConfig module, bool hostShutdown,
                                            CancellationToken cancellationToken)
        {
            if (module is null || string.IsNullOrWhiteSpace(module.ModuleId))
                return false;

            // Once the host is shutting down, recovery must not start workers again.
            if (hostShutdown)
                _hostStopping = true;

            // If we can't find this module as a running process then let's claim
            // success (It's not running, after all!) and sneak off.
            if (!_runningProcesses.TryGetValue(module.ModuleId, out Process? process))
            {
                _logger.LogDebug($"{module.ModuleId} doesn't appear in the Process list, so can't stop it.");
                return true;
            }

            TryGetProcessStatus(module.ModuleId, out ProcessStatus? processStatus);           
            if (processStatus is not null)
            {
                lock (processStatus)
                {
                    if (_runningProcesses.TryGetValue(module.ModuleId, out var registered) &&
                        ReferenceEquals(registered, process))
                        processStatus.Status = ProcessStatusType.Stopping;
                }
            }

            bool hasExited;
            try
            {
                hasExited = process.HasExited;
            }
            catch (Exception ex)
            {
                // Unknown is not stopped. Do not lose the registered process or
                // permit a replacement while its exit cannot be established.
                _logger.LogError(ex, "Unable to establish exit state for {ModuleId}", module.ModuleId);
                return false;
            }

            if (!hasExited)
            {
                _logger.LogInformation($"Sending shutdown request to {module.ModuleId}");
                  
                // Send a 'Quit' request but give it time to wrap things up before we step in further
                var payload = new RequestPayload("Quit");
                payload.SetValue("moduleId", module.ModuleId);
                using var quitBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                if (hostShutdown)
                {
                    // The HTTP listener may already be stopping, so a worker may be unable
                    // to acknowledge Quit. Do not consume the normal inference timeout.
                    quitBudget.CancelAfter(TimeSpan.FromSeconds(5));
                    _logger.LogInformation("Host shutdown: waiting at most 5 seconds for module quit acknowledgement");
                }

                try
                {
                    await _queueServices.SendRequestAsync(module.LaunchSettings!.Queue!,
                                                          new BackendRequest(payload), quitBudget.Token)
                                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Quit request failed for {ModuleId}; continuing stop", module.ModuleId);
                }

                // The worker may exit before the queue wait completes. Its OS process
                // name may no longer be available, so log its known module ID.
                _logger.LogInformation("Shutdown request for {ModuleId} complete: Waiting for cleanup...", module.ModuleId);

                int shutdownServerDelaySecs = _moduleSettings.DelayAfterStoppingModulesSecs;
                if (shutdownServerDelaySecs > 0)
                {
                    if (hostShutdown)
                    {
                        // Finish immediately if the worker exits; otherwise preserve the
                        // configured cleanup grace, capped during host shutdown.
                        using var cleanupBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        cleanupBudget.CancelAfter(TimeSpan.FromSeconds(Math.Min(shutdownServerDelaySecs, 5)));
                        try
                        {
                            await process.WaitForExitAsync(cleanupBudget.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (cleanupBudget.IsCancellationRequested)
                        {
                            // Fall through to the existing forced-exit fallback.
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Cleanup wait failed for {ModuleId}; checking exit", module.ModuleId);
                        }
                    }
                    else
                    {
                        await Task.Delay(TimeSpan.FromSeconds(shutdownServerDelaySecs))
                                  .ConfigureAwait(false);
                    }
                }

                try
                {
                    if (!process.HasExited)
                    {
                        _logger.LogInformation("Forcing shutdown of {ModuleId}", module.ModuleId);
                        process.Kill(true);

                        Stopwatch stopWatch = Stopwatch.StartNew();
                        _logger.LogDebug($"Waiting for {module.ModuleId} to end.");
        
                        if (hostShutdown)
                        {
                            using var exitBudget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            await process.WaitForExitAsync(exitBudget.Token).ConfigureAwait(false);
                        }
                        else
                        {
                            await process.WaitForExitAsync().ConfigureAwait(false);
                        }
                        hasExited = true;

                        stopWatch.Stop();
                        _logger.LogDebug($"{module.ModuleId} ended after {stopWatch.ElapsedMilliseconds} ms");
                    }
                    else
                    {
                        hasExited = true;
                        _logger.LogInformation($"{module.ModuleId} shut down correctly");
                    }
                }
                catch(Exception ex)
                {
                    _logger.LogError(ex, $"Error trying to stop {module.Name} ({module.LaunchSettings!.FilePath})");
                    _logger.LogError("Error is: " + ex.Message);
                    _logger.LogError(ex.StackTrace);
                }
                // Kill may race with natural exit. Recheck before claiming success.
                if (!hasExited)
                {
                    try { hasExited = process.HasExited; }
                    catch (Exception) { }
                }
            }
            else
            {
                hasExited = true;
                _logger.LogInformation($"{module.ModuleId} has left the building");
            }

            if (hasExited)
            {
                // Remove only this process, never a replacement registered under
                // the same module ID. A natural-exit callback may already have removed it.
                if (processStatus is not null)
                {
                    lock (processStatus)
                    {
                        if (_runningProcesses.TryRemove(new KeyValuePair<string, Process>(module.ModuleId, process)))
                            processStatus.Status = ProcessStatusType.Stopped;
                    }
                }
                else
                    _runningProcesses.TryRemove(new KeyValuePair<string, Process>(module.ModuleId, process));
                process.Dispose();
            }
            else
            {
                _logger.LogError("Module {ModuleId} has not confirmed exit; retaining process registration", module.ModuleId);
            }

            // fire the event
            if (OnModuleStateChange != null)
                await OnModuleStateChange(module);

            return hasExited;
        }

        /// <summary>
        /// Sets up the process queue and creates a ProcessStatus entry.
        /// </summary>
        /// <param name="module">The module to be started</param>
        /// <param name="launchingProcess">Whether or not we will be actually launching the module's
        /// process</param>
        /// <param name="installSummary">The installation summary, in case we want to display this
        /// later on</param>
        /// <param name="allowOverwrite">If true, we can replace an existing process in the list
        /// with updated info</param>
        public void AddProcess(ModuleConfig module, bool launchingProcess, string? installSummary,
                               bool allowOverwrite = false)
        {
            if (module?.ModuleId is null)
                return;
                
            if (!allowOverwrite && TryGetProcessStatus(module?.ModuleId!, out ProcessStatus? _))
                return;

            // TODO: The menus may change depending on state (eg GPU goes offline, so GPU options no
            // longer available). Enable Menus to be updated
            var    menus   = module!.UIElements?.Menus;
            var    models  = module!.InstallOptions?
                                    .DownloadableModels.Select(m => ModelDownload.FromConfig(m))?
                                    .ToArray();
            string summary = module!.SettingsSummary(_moduleSettings) ?? string.Empty;

            ProcessStatus status = new ProcessStatus()
            {
                ModuleId           = module!.ModuleId,
                Name               = module.Name,
                Version            = module.Version,
                Queue              = module.LaunchSettings!.Queue,
                Menus              = menus,
                DownloadableModels = models,
                Status             = ProcessStatusType.Unknown,
                StartupSummary     = summary,
                InstallSummary     = installSummary ?? string.Empty,
            };

            if (allowOverwrite)
                RemoveProcessStatus(module.ModuleId);
            _processStatuses.TryAdd(module.ModuleId, status);

            // Set the status of the Process prior to launching. This will be updated post launch.
            SetPreLaunchProcessStatus(module, launchingProcess);

            SetupQueueAndRoutes(module);
        }
        
        /// <summary>
        /// Starts, or restarts (if necessary and possible) a process. 
        /// </summary>
        /// <param name="module">The module to be started</param>
        /// <param name="installSummary">The installation summary, in case we want to display this
        /// later on. This is only provided in cases where we have the install summary, and we know
        /// we may not have a process already in place for this module. We'll use this value when
        /// creating a new process.</param>
        /// <returns>True on success; false otherwise</returns>
        public async Task<bool> StartProcess(ModuleConfig module, string? installSummary)
        {
            bool started = await StartProcessCore(module, installSummary).ConfigureAwait(false);

            // A strict OpenVINO worker that fails to warm up (the GPU busy at boot, a slow driver,
            // a crash during warmup) would otherwise leave detection unavailable until someone
            // restarts the container. Keep trying with the same back-off as a crash.
            if (!started && module?.ModuleId is string moduleId &&
                ShouldRecoverFailedStart(moduleId, GetStatusType(moduleId)))
            {
                _openVinoModule ??= module;
                RecordRestartEvent("startup-failed", "the worker did not finish warming its models", null);
                ScheduleOpenVinoRestart(TimeSpan.Zero);
            }

            return started;
        }

        /// <summary>
        /// Whether a failed start should be retried by the server: only the strict OpenVINO
        /// worker, and only when nobody asked it to stop.
        /// </summary>
        internal bool ShouldRecoverFailedStart(string moduleId, ProcessStatusType? status)
            => !_hostStopping && RequiresOpenVinoWarmup(moduleId) && status == ProcessStatusType.FailedStart;

        private ProcessStatusType? GetStatusType(string moduleId)
        {
            if (!TryGetProcessStatus(moduleId, out ProcessStatus? status) || status is null)
                return null;
            lock (status)
                return status.Status;
        }

        /// <summary>
        /// Raised for each OpenVINO exit, startup failure and restart: kind ("exited",
        /// "startup-failed", "restarted"), detail, exit code and how long the worker ran.
        /// </summary>
        public event Action<string, string, int?, TimeSpan?>? OpenVinoEventRecorded;

        /// <summary>The OpenVINO worker's recent exits and restarts, newest last.</summary>
        public IReadOnlyList<OpenVinoRestartEvent> OpenVinoRestartHistory()
        {
            lock (_restartHistoryLock)
                return _restartHistory.ToArray();
        }

        private void RecordRestartEvent(string kind, string detail, TimeSpan? ranFor, int? exitCode = null)
        {
            lock (_restartHistoryLock)
            {
                _restartHistory.Enqueue(new OpenVinoRestartEvent(DateTime.UtcNow, kind, detail,
                                                                 ranFor is TimeSpan r ? Math.Round(r.TotalSeconds, 1) : null));
                while (_restartHistory.Count > RestartHistoryLength)
                    _restartHistory.Dequeue();
            }

            try
            {
                OpenVinoEventRecorded?.Invoke(kind, detail, exitCode, ranFor);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unable to record a stability event");
            }
        }

        private async Task<bool> StartProcessCore(ModuleConfig module, string? installSummary)
        {
            if (module is null || string.IsNullOrWhiteSpace(module.ModuleId))
                return false;

            // TODO: The menus may change depending on state (eg GPU goes offline, so GPU options no
            // longer available). Enable Menus to be updated
            var    menus   = module!.UIElements?.Menus;
            var    models  = module!.InstallOptions?
                                    .DownloadableModels.Select(m => ModelDownload.FromConfig(m))?
                                    .ToArray();
            string summary = module!.SettingsSummary(_moduleSettings) ?? string.Empty;

            if (TryGetProcessStatus(module.ModuleId, out ProcessStatus? processStatus) &&
                processStatus is not null)
            {
                if (!string.IsNullOrWhiteSpace(summary))
                    processStatus.StartupSummary = summary;
            }
            else
            {
                processStatus = new ProcessStatus()
                {
                    ModuleId           = module.ModuleId,
                    Name               = module.Name,
                    Version            = module.Version,
                    Queue              = module.LaunchSettings!.Queue,
                    Menus              = menus,
                    DownloadableModels = models,
                    Status             = ProcessStatusType.Unknown,
                    StartupSummary     = summary,
                    InstallSummary     = installSummary ?? string.Empty,
                };

                processStatus = _processStatuses.GetOrAdd(module.ModuleId, processStatus);
            }

            // The module will need its status to be "AutoStart" in order to be launched. We set
            // "launchModules" = true here since this method will be called after the server has
            // already started. Only on server start do we entertain the possibility that we won't
            // actually start a module. At all other times we ensure they start.
            lock (processStatus!)
            {
                if (_runningProcesses.ContainsKey(module.ModuleId))
                {
                    _logger.LogWarning("A process is already registered for {ModuleId}; refusing duplicate launch", module.ModuleId);
                    return false;
                }
                if (!SetPreLaunchProcessStatus(module, true) || processStatus.Status != ProcessStatusType.AutoStart)
                    return false;
            }

            Process? process = null;
            try
            {
                ProcessStartInfo procStartInfo = CreateProcessStartInfo(module);
                foreach (var setting in WorkerGuard.WorkerGcOverrides(Environment.GetEnvironmentVariables()))
                {
                    procStartInfo.Environment[setting.Key] = setting.Value;
                    _logger.LogInformation("Starting {ModuleId} with {Name}={Value}", module.ModuleId, setting.Key, setting.Value);
                }
                var warmup = RequiresOpenVinoWarmup(module.ModuleId)
                    ? new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
                    : null;
                if (warmup is not null)
                {
                    procStartInfo.Environment[Constants.OpenVinoWarmupVariable] = "true";
                    _openVinoModule = module;
                }

                _logger.LogDebug("");
                _logger.LogDebug($"Attempting to start {module.ModuleId} with {procStartInfo.FileName} {procStartInfo.Arguments}");

                process = new Process
                {
                    StartInfo = procStartInfo,
                    EnableRaisingEvents = true
                };
                process.OutputDataReceived += SendOutputToLog;
                if (warmup is not null)
                {
                    process.OutputDataReceived += (_, data) =>
                    {
                        if (data.Data == Constants.OpenVinoWarmupComplete)
                            warmup.TrySetResult(true);
                    };
                    process.Exited += (_, _) => warmup.TrySetResult(false);
                }
                process.ErrorDataReceived  += SendErrorToLog;
                // Capture the known module ID rather than re-reading settings
                // from disk when the process exits (they may have been removed).
                string moduleId = module.ModuleId;
                process.Exited             += (sender, _) => ModuleExecutionComplete(moduleId, sender);

                lock (processStatus)
                {
                    if (!_runningProcesses.TryAdd(module.ModuleId, process))
                    {
                        process.Dispose();
                        _logger.LogWarning("A process is already registered for {ModuleId}; refusing duplicate launch", module.ModuleId);
                        return false;
                    }
                    processStatus.Status = ProcessStatusType.Starting;
                }

                // Start the process
                _logger.LogTrace($"Starting {Text.ShrinkPath(process.StartInfo.FileName, 50)} {Text.ShrinkPath(process.StartInfo.Arguments, 50)}");

                string[] lines = summary.Split('\n');

                _logger.LogInformation("");
                foreach (string line in lines)
                    _logger.LogInformation($"** {line.Trim()}");
                _logger.LogInformation("");

                if (!process.Start())
                {
                    _runningProcesses.TryRemove(new KeyValuePair<string, Process>(module.ModuleId, process));
                    process.Dispose();
                    process = null;
                    processStatus.Status = ProcessStatusType.FailedStart;
                }

                if (process is not null)
                {
                    processStatus.Started = DateTime.UtcNow;
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();

                    _logger.LogInformation($"Started {module.Name} module");

                    int postStartPauseSecs = module.LaunchSettings!.PostStartPauseSecs ?? 3;

                    // Trying to reduce startup CPU and instantaneous memory use for low resource
                    // environments such as Docker or RPi
                    if (warmup is null)
                        await Task.Delay(TimeSpan.FromSeconds(postStartPauseSecs));
                    else if (!await warmup.Task.WaitAsync(TimeSpan.FromSeconds(90)).ConfigureAwait(false))
                        throw new InvalidOperationException("The OpenVINO worker exited before warmup completed.");

                    bool started;
                    lock (processStatus)
                    {
                        started = TryConfirmWorkerStarted(module.ModuleId, process, processStatus);
                        if (started && warmup is not null)
                            _warmedOpenVinoProcess = process;
                    }

                    if (!started)
                    {
                        _logger.LogWarning("Module {ModuleId} exited or stopped during startup", module.ModuleId);
                        process = null;
                    }
                }
                else
                {
                    _logger.LogError($"Unable to start {module.Name} module");
                }
            }
            catch (Exception ex)
            {
                lock (processStatus)
                {
                    if (processStatus.Status != ProcessStatusType.Stopping)
                        processStatus.Status = ProcessStatusType.FailedStart;
                }
                if (process is not null)
                {
                    bool registeredProcessStarted;
                    try { _ = process.Id; registeredProcessStarted = true; }
                    catch (InvalidOperationException) { registeredProcessStarted = false; }
                    if (!registeredProcessStarted)
                    {
                        _runningProcesses.TryRemove(new KeyValuePair<string, Process>(module.ModuleId, process));
                        process.Dispose();
                    }
                    // If startup failed after launch, retain the process so an
                    // explicit stop can clean it up before another launch.
                    process = null;
                }

                _logger.LogError(ex, $"Error trying to start {module.Name} ({module.LaunchSettings!.FilePath})");
                _logger.LogError("Error is: " + ex.Message);
                _logger.LogError(ex.StackTrace);
#if DEBUG
                _logger.LogError($" *** Did you setup the Development environment?");
                if (SystemInfo.IsWindows)
                    _logger.LogError($"     Run \\src\\setup.bat");
                else
                    _logger.LogError($"     In /src, run 'bash setup.sh'");

                _logger.LogError($"StartProcess Exception: {ex.Message}");
#else
                _logger.LogError($"*** Please check the CodeProject.AI installation completed successfully");
#endif
            }

            // Failed startup cleanup is identity-specific. A concurrent
            // replacement must not be removed by this attempt.
            // fire the event
            if (OnModuleStateChange != null)
                await OnModuleStateChange(module);

            return process != null;
        }

        /// <summary>
        /// Stops, if necessary, and then restarts a process. Handy if settings have changed and we
        /// need the process to be updated.
        /// </summary>
        /// <param name="module">The module to be restarted</param>
        /// <returns>True on success; false otherwise</returns>
        public async Task<bool> RestartProcess(ModuleConfig module)
        {
            if (module is null || string.IsNullOrWhiteSpace(module.ModuleId))
                return false;

            if (string.IsNullOrEmpty(module.LaunchSettings!.FilePath))
                return false;

            ProcessStatus? status = GetProcessStatus(module.ModuleId);
            if (status == null)
                return false;

            status.Status = module.LaunchSettings?.AutoStart == false 
                          ? ProcessStatusType.Stopping : ProcessStatusType.Restarting;

            // We can't reuse a process (easily). Kill the old and create a brand new one
            if (_runningProcesses.TryGetValue(module.ModuleId, out Process? process) && process != null)
            {
                status.Status = ProcessStatusType.Stopping;
                if (!await KillProcess(module).ConfigureAwait(false))
                    return false;
                status.Status = ProcessStatusType.Stopped;
            }
            else
                status.Status = ProcessStatusType.Stopped;

            // If we're actually meant to be killing this process, then just leave now.
            if (module.LaunchSettings?.AutoStart == false || !module.IsCompatible(_versionConfig.VersionInfo?.Version))
                return true;

            status.Status = ProcessStatusType.Restarting;

            return await StartProcess(module, null).ConfigureAwait(false);
        }

        /// <summary>
        /// Sets the current status of the module just before it's to be started
        /// </summary>
        /// <param name="module">The module to be restarted</param>
        /// <param name="launchingProcess">Whether or not we will be actually launch the module's
        /// process</param>
        /// <returns>True on success; false otherwise</returns>
        public bool SetPreLaunchProcessStatus(ModuleConfig module, bool launchingProcess)
        {
            ProcessStatus? status = GetProcessStatus(module.ModuleId!);
            if (status == null)
            {
                _logger.LogWarning($"No process status found defined for {module.Name}");
                return false;
            }

            // setup the routes for this module.
            if (module.IsCompatible(_versionConfig.VersionInfo?.Version))
            {
                if (!module.LaunchSettings!.AutoStart == true)
                    status.Status = ProcessStatusType.NoAutoStart;
                else if (launchingProcess)
                    status.Status = ProcessStatusType.AutoStart;
                else
                    status.Status = ProcessStatusType.NotStarted;
            }
            else
                status.Status = ProcessStatusType.NotAvailable;

            return true;
        }

        /// <summary>
        /// Setups up the Queues and Routes for a module.
        /// </summary>
        /// <param name="module">The Module Configuration.</param>
        /// <returns>True if successful.</returns>
        public bool SetupQueueAndRoutes(ModuleConfig module)
        {
            if (string.IsNullOrWhiteSpace(module.LaunchSettings!.Queue))
            {
                _logger.LogWarning($"No queue specified for {module.Name}");
                return false;
            }
                
            if (module.RouteMaps?.Any() != true)
            {
                _logger.LogWarning($"No routes defined for {module.Name}");
                return false;
            }

            _queueServices.EnsureQueueExists(module.LaunchSettings!.Queue);

            // Add the routes the module has defined
            foreach (ModuleRouteInfo routeInfo in module.RouteMaps)
                _routeMap.Register(routeInfo, module.LaunchSettings!.Queue!, module.ModuleId);

            // Add the system routes
            foreach (ModuleRouteInfo routeInfo in ModuleRouteInfo.SystemDefaultRouteMaps)
                _routeMap.Register(routeInfo, module.LaunchSettings!.Queue!, module.ModuleId);

            return true;
        }

        private ProcessStartInfo CreateProcessStartInfo(ModuleConfig module)
        {
            // We could combine these into a single method that returns a tuple
            // but this is not a place that needs optimisation. It needs clarity.
            // string moduleDirPath = _moduleSettings.GetModuleDirPath(module);
            string moduleDirPath = module.ModuleDirPath;
            string workingDir    = module.WorkingDirectory;
            string filePath      = _moduleSettings.GetFilePath(module);
            string? command      = _moduleSettings.GetCommandPath(module);

            _logger.LogTrace($"Running module using: {command}");

            // Setup the process we're going to launch
#if Windows
            // Windows paths can have spaces so need quotes
            var executableName = $"\"{filePath}\"";
#else
            // HACK: We are assuming the directories don't have spaces in Linux and MacOS
            // because the Process.Start is choking on the quotes
            var executableName = filePath;
#endif
            bool useLauncher = command == "execute" || command == "launcher";
            if (SystemInfo.IsWindows && command == "dotnet")
                useLauncher = true;

            ProcessStartInfo? procStartInfo = useLauncher ? 
                new ProcessStartInfo(executableName)
                {
                    UseShellExecute        = false,
                    WorkingDirectory       = workingDir,
                    CreateNoWindow         = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError  = true
                }
                :
                new ProcessStartInfo($"{command}", $"\"{filePath}\"")
                {
                    UseShellExecute        = false,
                    WorkingDirectory       = workingDir,
                    CreateNoWindow         = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError  = true
                };

            // Set the environment variables
            Dictionary<string, string?> environmentVars = BuildBackendEnvironmentVar(module);
            foreach (var kv in environmentVars)
                procStartInfo.Environment.TryAdd(kv.Key.ToUpper(), kv.Value);

            return procStartInfo;
        }

        private void SendOutputToLog(object sender, DataReceivedEventArgs data)
        {
            string? message = data?.Data;

            string filename = string.Empty;
            if (sender is Process process)
            {
                filename = Path.GetFileName(process.StartInfo.Arguments.Replace("\"", ""));
                if (string.IsNullOrWhiteSpace(filename))
                    filename = Path.GetFileName(process.StartInfo.FileName.Replace("\"", ""));

                if (process.HasExited && string.IsNullOrEmpty(message))
                    message = "has exited";
            }

            if (string.IsNullOrWhiteSpace(message))
                return;

            if (!string.IsNullOrEmpty(filename))
                filename += ": ";

            var testString = message.ToLower();

            // We're picking up messages written to the console so let's provide a little help for
            // messages that are trying to get themselves categorised properly.
            // Optimisation: We probably should order these by info/trace/debug/warn/error/crit, but
            // for sanity we'll keep them in order of anxiety.
            if (testString.StartsWith("crit: "))
                _logger.LogCritical(filename + message.Substring("crit: ".Length));
            else if (testString.StartsWith("critical: "))
                _logger.LogCritical(filename + message.Substring("critical: ".Length));
            else if (testString.StartsWith("err: "))
                _logger.LogError(filename + message.Substring("err: ".Length));
            else if (testString.StartsWith("error: "))
                _logger.LogError(filename + message.Substring("error: ".Length));
            else if (testString.StartsWith("warn: "))
                _logger.LogWarning(filename + message.Substring("warn: ".Length));
            else if (testString.StartsWith("warning: "))
                _logger.LogWarning(filename + message.Substring("warning: ".Length));
            else if (testString.StartsWith("info: "))
                _logger.LogInformation(filename + message.Substring("info: ".Length));
            else if (testString.StartsWith("information: "))
                _logger.LogInformation(filename + message.Substring("information: ".Length));
            else if (testString.StartsWith("dbg: "))
                _logger.LogDebug(filename + message.Substring("dbg: ".Length));
            else if (testString.StartsWith("debug: "))
                _logger.LogDebug(filename + message.Substring("debug: ".Length));
            else if (testString.StartsWith("trc: "))
                _logger.LogTrace(filename + message.Substring("trc: ".Length));
            else if (testString.StartsWith("trace: "))
                _logger.LogTrace(filename + message.Substring("trace: ".Length));
            else
                _logger.LogInformation(filename + message);
        }

        private void SendErrorToLog(object sender, DataReceivedEventArgs data)
        {
            string? error = data?.Data;

            string filename = string.Empty;
            if (sender is Process process)
            {
                filename = Path.GetFileName(process.StartInfo.Arguments.Replace("\"", ""));
                if (string.IsNullOrWhiteSpace(filename))
                    filename = Path.GetFileName(process.StartInfo.FileName.Replace("\"", ""));

                // This same logic (and output) is sent to stdout so no need to duplicate here.
                // if (process.HasExited && string.IsNullOrEmpty(error))
                //    error = "has exited";
            }

            if (string.IsNullOrWhiteSpace(error))
                return;

            if (!string.IsNullOrEmpty(filename))
                filename += ": ";

            if (string.IsNullOrEmpty(error))
                error = "No error provided";

             _logger.LogError(filename + error);
        }

        // Startup and exit notifications use the same status lock so that a
        // completed worker cannot be marked Started after its exit callback.
        private static bool TryConfirmWorkerStarted(string moduleId, Process process, ProcessStatus status)
        {
            lock (status)
            {
                if (!_runningProcesses.TryGetValue(moduleId, out var registered) ||
                    !ReferenceEquals(registered, process) ||
                    (status.Status != ProcessStatusType.Starting && status.Status != ProcessStatusType.Started))
                    return false;

                try
                {
                    if (!process.HasExited)
                    {
                        status.Status = ProcessStatusType.Started;
                        return true;
                    }
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }

                if (_runningProcesses.TryGetValue(moduleId, out registered) &&
                    ReferenceEquals(registered, process) &&
                    (status.Status == ProcessStatusType.Starting || status.Status == ProcessStatusType.Started))
                    status.Status = ProcessStatusType.FailedStart;

                return false;
            }
        }

        /// <summary>
        /// This is called once the module's execution has completed (shutdown or crash).
        /// </summary>
        private void ModuleExecutionComplete(string moduleId, object? sender)
        {
            if (sender is not Process process)
                return;

            TryGetProcessStatus(moduleId, out ProcessStatus? processStatus);
            if (processStatus is null)
            {
                _runningProcesses.TryRemove(new KeyValuePair<string, Process>(moduleId, process));
                return;
            }

            bool restart = false;
            TimeSpan? ranFor = null;
            lock (processStatus)
            {
                if (_runningProcesses.TryRemove(new KeyValuePair<string, Process>(moduleId, process)))
                {
                    if (ReferenceEquals(_warmedOpenVinoProcess, process))
                        _warmedOpenVinoProcess = null;

                    // A worker that stops while it is serving requests, rather than because it
                    // was asked to stop, has crashed or been killed.
                    restart = ShouldRestartAfterExit(moduleId, processStatus.Status);
                    if (processStatus.Started is DateTime started)
                        ranFor = DateTime.UtcNow - started;

                    processStatus.Status = processStatus.Status == ProcessStatusType.Starting ||
                                           processStatus.Status == ProcessStatusType.FailedStart
                        ? ProcessStatusType.FailedStart : ProcessStatusType.Stopped;
                    _logger.LogInformation($"** Module {moduleId} has shutdown ({WorkerGuard.DescribeExitCode(TryGetExitCode(process))})");
                    // Only unexpected exits count; a requested stop or a warmup failure (recorded
                    // as startup-failed) is not a crash.
                    if (RequiresOpenVinoWarmup(moduleId) && restart)
                        RecordRestartEvent("exited", WorkerGuard.DescribeExitCode(TryGetExitCode(process)), ranFor,
                                           TryGetExitCode(process));
                }
            }

            if (restart)
                ScheduleOpenVinoRestart(ranFor);
        }

        /// <summary>
        /// Whether a worker that just exited should be started again by the server. Only the
        /// strict OpenVINO worker is restarted, and only when it exits while it was running.
        /// </summary>
        internal bool ShouldRestartAfterExit(string moduleId, ProcessStatusType statusAtExit)
            => RequiresOpenVinoWarmup(moduleId) && statusAtExit == ProcessStatusType.Started;

        private static int? TryGetExitCode(Process process)
        {
            try { return process.ExitCode; }
            catch (InvalidOperationException) { return null; }
        }

        /// <summary>
        /// Starts the OpenVINO worker again after it stopped unexpectedly or failed to start,
        /// waiting a little longer after each failed attempt. A worker that had been running for a
        /// while starts over from the shortest wait. Only one restart routine runs at a time; a
        /// worker that exits while one is finishing is not lost (see <see cref="RestartGate"/>).
        /// </summary>
        private void ScheduleOpenVinoRestart(TimeSpan? ranFor)
        {
            ModuleConfig? module = _openVinoModule;
            string moduleId = module?.ModuleId ?? string.Empty;
            if (module is null || moduleId.Length == 0 || !_openVinoRestartGate.TryBegin())
                return;

            if (ranFor is null || ranFor >= WorkerGuard.HealthyRunTime)
                _openVinoRestartAttempt = 0;

            _ = Task.Run(async () =>
            {
                try
                {
                    await RestartOpenVinoUntilReady(module, moduleId).ConfigureAwait(false);
                }
                finally
                {
                    // A worker that exited while this routine was finishing asked for another run.
                    if (_openVinoRestartGate.End())
                        ScheduleOpenVinoRestart(TimeSpan.Zero);
                }
            });
        }

        private async Task RestartOpenVinoUntilReady(ModuleConfig module, string moduleId)
        {
            while (true)
            {
                TimeSpan delay = WorkerGuard.RestartDelay(_openVinoRestartAttempt++);
                _logger.LogWarning("Restarting {ModuleId} in {Seconds} s", moduleId, delay.TotalSeconds);
                await Task.Delay(delay).ConfigureAwait(false);

                if (_hostStopping ||
                    !TryGetProcessStatus(moduleId, out ProcessStatus? status) || status is null ||
                    status.Status == ProcessStatusType.Stopping ||
                    module.LaunchSettings?.AutoStart == false)
                {
                    _logger.LogInformation("Not restarting {ModuleId}: it was stopped", moduleId);
                    return;
                }

                if (IsOpenVinoReady())
                    return; // Started some other way in the meantime.

                try
                {
                    // A worker that timed out during warmup is kept registered; clear it first.
                    if (_runningProcesses.ContainsKey(moduleId) &&
                        !await KillProcess(module).ConfigureAwait(false))
                        continue;

                    if (await StartProcessCore(module, null).ConfigureAwait(false) && IsOpenVinoReady())
                    {
                        RecordRestartEvent("restarted", "the GPU models are warm again", null);
                        _logger.LogInformation("Restarted {ModuleId}; the GPU models are warm again", moduleId);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    // One failed attempt must not end recovery; the next attempt waits longer.
                    _logger.LogError(ex, "Restart attempt for {ModuleId} failed", moduleId);
                }
            }
        }

        /// <summary>
        /// Creates the collection of backend environment variables.
        /// </summary>
        /// <param name="module">The current module</param>
        private Dictionary<string, string?> BuildBackendEnvironmentVar(ModuleConfig module)
        {
            Dictionary<string, string?> processEnvironmentVars = new();
            _serverOptions.AddEnvironmentVariables(processEnvironmentVars);
            module.AddEnvironmentVariables(processEnvironmentVars);

            // Now perform the macro expansions

            // We could do this. But why waste the allocations...
            // processEnvironmentVars = processEnvironmentVars.ToDictionary(kvp => kvp.Key.ToUpper(),
            //                                                              kvp => ExpandOption(kvp.Value));

            List<string> keys = processEnvironmentVars.Keys.ToList();
            foreach (string key in keys)
            {
                string? value = processEnvironmentVars[key.ToUpper()];

                // don't expand if it starts with @
                if (value != null && value.StartsWith("@"))
                    value = value.Substring(1);
                else
                    value = _moduleSettings.ExpandOption(value, module.ModuleDirPath);

                processEnvironmentVars[key.ToUpper()] = value;
            }

            // And now add general vars
            bool enableGPU = (module.GpuOptions?.InstallGPU ?? false) && (module.GpuOptions?.EnableGPU ?? false);

            processEnvironmentVars.TryAdd("CPAI_MODULE_SERVER_LAUNCHED", "true");
            processEnvironmentVars.TryAdd("CPAI_MODULE_ID",          module.ModuleId);
            processEnvironmentVars.TryAdd("CPAI_MODULE_NAME",        module.Name);
            processEnvironmentVars.TryAdd("CPAI_MODULE_PATH",        module.ModuleDirPath);

            processEnvironmentVars.TryAdd("CPAI_MODULE_QUEUENAME",   module.LaunchSettings?.Queue);
            if ((module.LaunchSettings?.RequiredMb ?? 0) > 0)
                processEnvironmentVars.TryAdd("CPAI_MODULE_REQUIRED_MB", module.LaunchSettings?.RequiredMb?.ToString());
            processEnvironmentVars.TryAdd("CPAI_LOG_VERBOSITY",      (module.LaunchSettings?.LogVerbosity ?? LogVerbosity.Quiet).ToString());

            processEnvironmentVars.TryAdd("CPAI_MODULE_PARALLELISM", (module.LaunchSettings?.Parallelism ?? 0).ToString());
            processEnvironmentVars.TryAdd("CPAI_MODULE_ENABLE_GPU",  enableGPU.ToString());
            processEnvironmentVars.TryAdd("CPAI_ACCEL_DEVICE_NAME",  module.GpuOptions?.AcceleratorDeviceName);
            processEnvironmentVars.TryAdd("CPAI_HALF_PRECISION",     module.GpuOptions?.HalfPrecision);

            // Make sure the runtime environment variables used by the server are passed to the
            // child process. Otherwise the NET module may start in Production mode. We *hope* the
            // environment vars are passed down to to spawned processes, but we'll add these two
            // just in case.
            string? aspnetEnv = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
            if (aspnetEnv != null)
                processEnvironmentVars.TryAdd("ASPNETCORE_ENVIRONMENT", aspnetEnv);

            string? dotnetEnv = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
            if (dotnetEnv != null)
                processEnvironmentVars.TryAdd("DOTNET_ENVIRONMENT", dotnetEnv);

            return processEnvironmentVars;
        }
    }
}
