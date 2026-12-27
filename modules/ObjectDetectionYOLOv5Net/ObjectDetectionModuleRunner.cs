using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Threading;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;

using CodeProject.AI.SDK.API;
using CodeProject.AI.SDK.Backend;
using CodeProject.AI.SDK.Client;
using CodeProject.AI.SDK.Common;
using CodeProject.AI.SDK.Utils;

#if LOCALVISION_OPENVINO_PLUGIN
using SkiaSharp;
#endif
using Yolov5Net.Scorer;

#pragma warning disable CS0162 // unreachable code

namespace CodeProject.AI.Modules.ObjectDetection.YOLOv5
{
    /// <summary>
    /// The is a .NET implementation of an Analysis module for Object Detection. This module will
    /// interact with the CodeProject.AI API Server backend, in that it will grab, process,
    /// and send back analysis requests and responses from and to the server backend.
    /// While intended for development and tests, this also demonstrates how a backend service can
    /// be created with the .NET Core framework.
    /// </summary>
    public class ObjectDetectionModuleRunner : ModuleRunnerBase
    {
        private const bool ShowTrace = false;

        private readonly ConcurrentDictionary<string, ObjectDetector> _detectors = new ();
        private readonly object _detectorLoadLock = new ();

        private readonly ILogger<ObjectDetector> _logger;
        private readonly string _mode;
        private readonly string _modelDir;
        private readonly string _customDir;
#if LOCALVISION_OPENVINO_PLUGIN
        // Restarting the worker only helps when it holds a real share of the container's memory.
        private const double MinWorkerShareForRecovery = 0.25;

        private readonly bool _requireOpenVinoWarmup =
            Environment.GetEnvironmentVariable(Constants.OpenVinoWarmupVariable) == "true";
        private readonly IHostApplicationLifetime _startupLifetime;
        private Dictionary<string, string>? _warmedModelPaths;
        private IReadOnlyList<string> _warmedModelNames = Array.Empty<string>();
        private Timer? _openVinoWatchdog;
        private int _watchdogBusy;
        private MemoryPressureTracker? _memoryTracker;
        private bool _memoryProtection;
        private long? _workerBudget;
        private TimeSpan _memoryReportInterval;
        private long _lastRoutineReport;
        private long _lastDetailedReport;
        private MemoryPressureLevel _lastReportedLevel = MemoryPressureLevel.Unknown;
        private volatile WorkerMemoryReport? _lastMemory;
#endif
        
        private long _numItemsFound;
        private readonly Dictionary<string, long> _histogram = new Dictionary<string, long>();
        private readonly object _histogramLock = new ();
        private readonly object _customListLock = new ();
        private string[] _customFileList  = Array.Empty<string>();
        private DateTime _lastTimeCustomFileListGenerated = DateTime.MinValue;

        /// <summary>
        /// Initializes a new instance of the ObjectDetectionWorker.
        /// </summary>
        /// <param name="logger">The Logger.</param>
        /// <param name="config">The app configuration values.</param>
        /// <param name="hostApplicationLifetime">The applicationLifetime object</param>
        public ObjectDetectionModuleRunner(ILogger<ObjectDetector> logger, IConfiguration config,
                                     IHostApplicationLifetime hostApplicationLifetime)
            : base(logger, config, hostApplicationLifetime)
        {
            _logger = logger;

            _mode      = config.GetValue("MODEL_SIZE", "Medium") ?? "Medium";
            _modelDir  = config.GetValue("MODELS_DIR", Path.Combine(ModuleDirPath!, "assets")) ?? "assets";
            _customDir = config.GetValue("CUSTOM_MODELS_DIR", Path.Combine(ModuleDirPath!, "custom-models")) ?? "custom-models";

            _modelDir  = Text.FixSlashes(DetectionRequestOptions.WithTrailingSeparator(_modelDir));
            _customDir = Text.FixSlashes(DetectionRequestOptions.WithTrailingSeparator(_customDir));

#if LOCALVISION_OPENVINO_PLUGIN
            _startupLifetime = hostApplicationLifetime;
            if (_requireOpenVinoWarmup)
                return;
#endif
            // Determine the GPU Hardware/ExecutionProvider
            var modelPath = GetStandardModelPath();
            using var detector = GetDetector(modelPath, addToCache: false);
            UpdateGpuInfo(detector);
        }

        protected override void Initialize()
        {
            // Logger.LogWarning("Please ensure you don't enable this module along side any other " +
            //                  "Object Detection module using the 'vision/detection' route and " +
            //                  "'objectdetection_queue' queue (eg. ObjectDetectionYOLOv5-6.2). " +
            //                  "There will be conflicts");
#if LOCALVISION_OPENVINO_PLUGIN
            Console.WriteLine("ObjectDetection (.NET) built with the OpenVINO plugin");
            if (_requireOpenVinoWarmup)
            {
                WarmUpOpenVinoModels();
                StartOpenVinoWatchdog();
            }
#elif CPU
            Console.WriteLine("ObjectDetection (.NET) built for CPU");
#elif CUDA
            Console.WriteLine("ObjectDetection (.NET) built for CUDA");
#elif OpenVINO
            Console.WriteLine("ObjectDetection (.NET) built for OpenVINO");
#elif DirectML
            Console.WriteLine("ObjectDetection (.NET) built for DirectML");
#endif
            base.Initialize();
        }

#if LOCALVISION_OPENVINO_PLUGIN
        private void WarmUpOpenVinoModels()
        {
            var files = Directory.EnumerateFiles(_customDir)
                .Where(path => Path.GetExtension(path).EqualsIgnoreCase(".onnx"))
                .ToLookup(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase);
            string? configured = Environment.GetEnvironmentVariable(Constants.OpenVinoModelsVariable);
            IReadOnlyList<string>? parsed = DetectionRequestOptions.ParseModelList(configured);
            IReadOnlyList<string> required = parsed ?? DetectionRequestOptions.DefaultOpenVinoModels;
            if (parsed is null && !string.IsNullOrWhiteSpace(configured))
                Console.WriteLine($"{Constants.OpenVinoModelsVariable} is not a valid list of model names; warming the default models.");
            Console.WriteLine($"OpenVINO models to warm: {string.Join(", ", required)}");

            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in required)
            {
                string[] matches = files[name].ToArray();
                if (matches.Length != 1)
                    throw new InvalidOperationException($"OpenVINO warmup requires exactly one {name}.onnx model.");
                paths.Add(name, matches[0]);
            }

            using var bitmap = new SKBitmap(640, 640);
            bitmap.Erase(SKColors.Black);
            using var image = SKImage.FromBitmap(bitmap);
            foreach (var model in paths)
            {
                _startupLifetime.ApplicationStopping.ThrowIfCancellationRequested();
                var timer = Stopwatch.StartNew();
                ObjectDetector detector = GetDetector(model.Value);
                if (!detector.IsLoaded)
                {
                    detector.Dispose();
                    throw new InvalidOperationException($"OpenVINO could not load {model.Key}: {detector.LoadError}");
                }
                if (detector.InferenceDevice != "GPU" || detector.InferenceLibrary != "OpenVINO"
                    || detector.Predict(image) is null)
                    throw new InvalidOperationException($"OpenVINO GPU warmup failed for {model.Key}.");

                UpdateGpuInfo(detector);
                Console.WriteLine($"OpenVINO GPU warmed {model.Key} in {timer.ElapsedMilliseconds} ms.");
            }

            _startupLifetime.ApplicationStopping.ThrowIfCancellationRequested();
            _warmedModelPaths = paths;
            _warmedModelNames = required;
            Console.WriteLine(Constants.OpenVinoWarmupComplete);
        }

        /// <summary>
        /// Watches for the ways the GPU worker has failed in use: one inference that never
        /// returns, and memory that grows until the container's limit kills it. Memory is judged
        /// for the whole container, because the server shares the limit and GPU driver memory
        /// doesn't show up in the worker's own figures. A restart is the last step: the server
        /// turns new requests away first (see MemoryPressureMonitor), and the worker exits only
        /// when pressure stays critical or reaches an emergency.
        /// </summary>
        private void StartOpenVinoWatchdog()
        {
            var stallLimit = TimeSpan.FromSeconds(WorkerGuard.ReadSetting(
                Environment.GetEnvironmentVariable("CPAI_OPENVINO_STALL_SECONDS"), 30, 5, 600));
            // The worker-only budget is superseded by container-wide protection, which sheds load
            // before it restarts anything. It stays available, off by default, for comparison.
            int memoryPercent = WorkerGuard.ReadSetting(
                Environment.GetEnvironmentVariable("CPAI_OPENVINO_MEMORY_PERCENT"), 0, 0, 99);
            long? limit = WorkerGuard.ReadCgroupMemoryLimit();
            _workerBudget = WorkerGuard.MemoryBudget(limit, memoryPercent);

            _memoryTracker  = new MemoryPressureTracker(
                MemoryPressureThresholds.FromEnvironment(Environment.GetEnvironmentVariable));
            _memoryProtection = MemoryPressureThresholds.IsProtectionEnabled(Environment.GetEnvironmentVariable);
            _memoryReportInterval = TimeSpan.FromMinutes(WorkerGuard.ReadSetting(
                Environment.GetEnvironmentVariable(Constants.MemoryReportMinutesVariable), 15, 1, 1440));

            MemoryPressureThresholds t = _memoryTracker.Thresholds;
            Console.WriteLine($"OpenVINO watchdog: restart after a {stallLimit.TotalSeconds:0} s stall"
                + (_workerBudget is null ? "" : $", or if the worker alone reaches {_workerBudget.Value / (1024 * 1024)} MiB"));
            Console.WriteLine(limit is null
                ? "Container memory: no limit found, so memory pressure isn't judged."
                : $"Container memory: limit {limit.Value / (1024 * 1024)} MiB; diagnostics at {t.ElevatedPercent}%, "
                + $"turn requests away at {t.HighPercent}%, restart the worker at {t.CriticalPercent}% "
                + $"(each after {t.SustainSeconds} s), emergency restart at {t.EmergencyPercent}%"
                + (_memoryProtection ? "." : $". Protection is off ({MemoryPressureThresholds.ProtectionVariable}), so only diagnostics run."));
            Console.WriteLine($"Worker {WorkerGuard.DescribeGc()}");

            _lastRoutineReport = Stopwatch.GetTimestamp();
            _openVinoWatchdog = new Timer(_ => CheckOpenVinoWorker(stallLimit), null,
                                          TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        }

        private void CheckOpenVinoWorker(TimeSpan stallLimit)
        {
            // Timer callbacks can overlap if one runs long; one check at a time is enough.
            if (Interlocked.Exchange(ref _watchdogBusy, 1) == 1)
                return;

            try
            {
                long now = Stopwatch.GetTimestamp();
                if (WorkerGuard.IsStalled(ObjectDetector.OpenVinoInferenceStartedTimestamp, now,
                                          Stopwatch.Frequency, stallLimit))
                {
                    ExitNow(Constants.ExitStalled,
                            $"OpenVINO watchdog: an inference has run for more than {stallLimit.TotalSeconds:0} s. Restarting the worker.");
                }

                WorkerMemoryReport report = SampleMemory(now);
                _lastMemory = report;
                LogMemory(report, now);

                if (WorkerGuard.IsOverMemoryBudget(report.WorkerResidentBytes, _workerBudget))
                {
                    ExitNow(Constants.ExitMemory,
                            $"OpenVINO watchdog: worker memory is {report.WorkerResidentBytes / (1024 * 1024)} MiB, at or over its {_workerBudget!.Value / (1024 * 1024)} MiB budget. Restarting the worker. {report.Format()}");
                }

                if (_memoryProtection && report.Decision.Recover)
                {
                    long workingSet = report.Container?.WorkingSetBytes ?? 0;
                    bool workerMatters = report.WorkerResidentBytes >= workingSet * MinWorkerShareForRecovery;
                    if (report.Decision.Emergency || workerMatters)
                    {
                        ExitNow(Constants.ExitContainerMemory,
                                $"OpenVINO watchdog: container memory {(report.Decision.Emergency ? "reached an emergency" : "stayed critical")}. Restarting the worker. {report.Format()}");
                    }

                    if (Stopwatch.GetElapsedTime(_lastDetailedReport, now) >= TimeSpan.FromMinutes(1))
                    {
                        _lastDetailedReport = now;
                        Console.WriteLine("OpenVINO watchdog: container memory is critical, but the worker holds too little of it for a restart to help. "
                                          + report.Format());
                    }
                }
            }
            catch (Exception ex)
            {
                // The watchdog must keep running; a failed reading is reported and retried.
                Console.WriteLine($"OpenVINO watchdog check failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _watchdogBusy, 0);
            }
        }

        private WorkerMemoryReport SampleMemory(long now)
        {
            long resident;
            using (var self = System.Diagnostics.Process.GetCurrentProcess())
                resident = self.WorkingSet64;

            GCMemoryInfo gc = GC.GetGCMemoryInfo();
            ContainerMemorySample? container = ContainerMemory.Read();
            MemoryPressureDecision decision = _memoryTracker!.Update(
                container?.PercentOfLimit, TimeSpan.FromSeconds(now / (double)Stopwatch.Frequency));

            return new WorkerMemoryReport(container, decision, resident, GC.GetTotalMemory(false),
                                          gc.HeapSizeBytes, gc.FragmentedBytes, GC.CollectionCount(2));
        }

        private void LogMemory(WorkerMemoryReport report, long now)
        {
            MemoryPressureLevel level = report.Decision.Level;
            bool changed  = level != _lastReportedLevel;
            bool detailed = level >= MemoryPressureLevel.Elevated
                            && Stopwatch.GetElapsedTime(_lastDetailedReport, now) >= TimeSpan.FromMinutes(1);
            bool routine  = Stopwatch.GetElapsedTime(_lastRoutineReport, now) >= _memoryReportInterval;
            if (!changed && !detailed && !routine)
                return;

            if (changed)
                Console.WriteLine($"OpenVINO memory pressure: {_lastReportedLevel} -> {level}");

            _lastReportedLevel = level;
            _lastRoutineReport = now;
            if (level >= MemoryPressureLevel.Elevated)
                _lastDetailedReport = now;

            // "OpenVINO worker memory:" is kept at the start of the line for existing log searches.
            Console.WriteLine($"OpenVINO worker memory: {report.WorkerResidentBytes / (1024 * 1024)} MiB. {report.Format()}");
        }

        private static void ExitNow(int exitCode, string message)
        {
            // The stuck thread holds a lock inside the GPU driver, so an orderly shutdown could
            // wait forever. Write the reason and leave at once.
            try
            {
                Console.WriteLine(message);
                Console.Out.Flush();
            }
            finally
            {
                SysExit(exitCode);
            }
        }

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "_exit")]
        private static extern void SysExit(int status);

        /// <inheritdoc />
        public override void Dispose()
        {
            _openVinoWatchdog?.Dispose();
            base.Dispose();
            GC.SuppressFinalize(this);
        }
#endif

        /// <summary>
        /// The work happens here.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The response.</returns>
        protected override ModuleResponse Process(BackendRequest request)
        {
            ModuleResponse response;

            RequestPayload payload = request.payload;
            if (payload == null)
                return new ModuleErrorResponse("No payload supplied for object detection.");
            if (string.IsNullOrEmpty(payload.command))
                return new ModuleErrorResponse("No command supplied for object detection.");

            if (payload.command.EqualsIgnoreCase("list-custom") == true)               // list all models available
            {
                lock (_customListLock)
                {
                    // We'll only refresh the list of models at most once a minute
                    if (DateTime.Now - _lastTimeCustomFileListGenerated > TimeSpan.FromMinutes(1))
                    {
                        _lastTimeCustomFileListGenerated = DateTime.Now;

                        try
                        {
                            DirectoryInfo dir = new DirectoryInfo(_customDir);
                            FileInfo[] files = dir.GetFiles("*.onnx");
                            _customFileList = files.Select(f => Path.GetFileNameWithoutExtension(f.Name))
                                                   .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                                                   .ToArray();
                        }
                        catch (Exception e)
                        {
                            // Retry on the next request rather than caching the failure for a minute.
                            _lastTimeCustomFileListGenerated = DateTime.MinValue;
                            return new ModuleErrorResponse("Unable to list custom models: " + e.Message);
                        }
                    }

                    response = new CustomModuleListResponse
                    {
                        Models = _customFileList // list all available models
                    };
                }
            }
            else if (payload.command.EqualsIgnoreCase("detect") == true)               // Perform 'standard' object detection
            {
                var file = payload.files?.FirstOrDefault();
                if (file is null)
                    return new ModuleErrorResponse("No File supplied for object detection.");

                float minConfidence = DetectionRequestOptions.GetMinConfidence(payload);
                string modelPath    = GetStandardModelPath();
#if LOCALVISION_OPENVINO_PLUGIN
                if (_warmedModelPaths is not null && !File.Exists(modelPath))
                {
                    string? fallback = DetectionRequestOptions.StandardFallbackModel(_warmedModelNames);
                    if (fallback is null || !_warmedModelPaths.TryGetValue(fallback, out string? fallbackPath))
                        return new ModuleErrorResponse("No warmed model is available for standard detection.");
                    modelPath = fallbackPath;
                }
#endif

                response = DoDetection(modelPath, file, minConfidence);
            }
            else if (payload.command.EqualsIgnoreCase("custom") == true) // Perform custom object detection
            {
                var file = payload.files?.FirstOrDefault();
                if (file is null)
                    return new ModuleErrorResponse("No File supplied for custom object detection.");

                float minConfidence = DetectionRequestOptions.GetMinConfidence(payload);

                string modelName = "general";
                string modelDir  = _customDir;
                if (payload.urlSegments.Length > 0 && !string.IsNullOrEmpty(payload.urlSegments[0]))
                    modelName = payload.urlSegments[0];

                if (modelName.EqualsIgnoreCase("general"))  // Use the custom IP Cam general model
                {
                    modelName = "ipcam-general";
                    modelDir  = _customDir;
                }

                if (!DetectionRequestOptions.IsValidModelName(modelName))
                    return new ModuleErrorResponse("Invalid custom model name.");

                string? modelPath = null;
#if LOCALVISION_OPENVINO_PLUGIN
                if (_warmedModelPaths is not null && !_warmedModelPaths.TryGetValue(modelName, out modelPath))
                {
                    // Loading an unwarmed model on the GPU mid-traffic costs memory the operator
                    // chose not to spend; say which setting controls it instead.
                    return new ModuleErrorResponse(
                        $"Custom model '{modelName}' is not one of the warmed GPU models ({Constants.OpenVinoModelsVariable}).");
                }
#endif
                modelPath ??= DetectionRequestOptions.ResolveCustomModelPath(modelDir, modelName);
                if (modelPath is null)
                    return new ModuleErrorResponse($"Custom model '{modelName}' not found.");

                response = DoDetection(modelPath, file, minConfidence);
            }
            else
            {
                response = new ModuleErrorResponse($"Command '{request.reqtype ?? "<None>"}' not found");
            }

            return response;
        }

        /// <summary>
        /// Returns an object containing current stats for this module
        /// </summary>
        /// <returns>An object</returns>
        protected override ExpandoObject? ModuleStatus()
        {
            var status = base.ModuleStatus();
            if (status is null)
                status = new ExpandoObject();

            Dictionary<string, long> histogram;
            lock (_histogramLock)
                histogram = new Dictionary<string, long>(_histogram);

            status = status.Merge(new {
                Histogram     = histogram,
                NumItemsFound = Interlocked.Read(ref _numItemsFound)
            }.ToExpando());

#if LOCALVISION_OPENVINO_PLUGIN
            if (_warmedModelPaths is not null)
            {
                WorkerMemoryReport? memory = _lastMemory;
                status = status.Merge(new {
                    WarmedModels           = _warmedModelNames,
                    MemoryPressure         = memory?.Decision.Level.ToString() ?? MemoryPressureLevel.Unknown.ToString(),
                    ContainerWorkingSetMiB = memory?.Container is { } c ? c.WorkingSetBytes / (1024 * 1024) : (long?)null,
                    ContainerLimitMiB      = memory?.Container?.LimitBytes is long l ? l / (1024 * 1024) : (long?)null,
                    ContainerMemoryPercent = memory?.Container?.PercentOfLimit is double p ? Math.Round(p, 1) : (double?)null,
                    WorkerResidentMiB      = memory is null ? (long?)null : memory.WorkerResidentBytes / (1024 * 1024),
                    ManagedHeapMiB         = memory is null ? (long?)null : memory.GcHeapSizeBytes / (1024 * 1024),
                    Gen2Collections        = memory?.Gen2Collections,
                    GarbageCollector       = WorkerGuard.DescribeGc()
                }.ToExpando());
            }
#endif
            return status;
        }            

        /// <summary>
        /// Called after `process` is called in order to update the stats on the number of successful
        /// and failed calls as well as average inference time.
        /// </summary>
        /// <param name="response"></param>
        protected override void UpdateStatistics(ModuleResponse? response)
        {
            base.UpdateStatistics(response);
            if (response is null)
                return;

            if (response.Success && response is ObjectDetectionResponse detectResponse &&
                detectResponse.Predictions is not null)
            {
                Interlocked.Add(ref _numItemsFound, detectResponse.Count);
                lock (_histogramLock)
                {
                    foreach (var prediction in detectResponse.Predictions)
                    {
                        string label = prediction.Label ?? "unknown";
                        _histogram[label] = _histogram.TryGetValue(label, out long count) ? count + 1 : 1;
                    }
                }
            }
        }

        /// <summary>
        /// Called when the module is asked to execute a self-test to ensure it install and runs
        /// correctly
        /// </summary>
        /// <returns>True if the tests were successful; false otherwise.</returns>
        protected override int SelfTest()
        {
            RequestPayload payload = new RequestPayload("detect");
            payload.SetValue("minconfidence", "0.4");
            payload.AddFile(Path.Combine(ModuleDirPath!, "test/home-office.jpg"));

            var request = new BackendRequest(payload);
            ModuleResponse response = Process(request);

            if (response.Success)
                return 0;

            return 1;
        }
        
        private string GetStandardModelPath()
        {
            return DetectionRequestOptions.ResolveStandardModelPath(_modelDir, _customDir, _mode);
        }

        /// <summary>
        /// Performs detection of objects in an image using the given model
        /// </summary>
        /// <param name="modelPath">The path to the model</param>
        /// <param name="file">The file object containing the image</param>
        /// <param name="minConfidenceValue">A string rep of the minimum detection confidence</param>
        /// <returns></returns>
        protected ModuleResponse DoDetection(string modelPath, RequestFormFile file,
                                             float minConfidence)
        {
            // Logger.LogTrace($"Processing {file.filename}");

            Stopwatch traceSW = Stopwatch.StartNew();
            if (ShowTrace)
                Console.WriteLine($"Trace: Start DoDetection: {traceSW.ElapsedMilliseconds}ms");

            ObjectDetector? detector = GetDetector(modelPath);

            if (ShowTrace)
                Console.WriteLine($"Trace: Creating Detector: {traceSW.ElapsedMilliseconds}ms");

            if (detector is null || !detector.IsLoaded)
            {
                detector?.Dispose(); // failed loads are never cached, so this instance is ours to release
                string reason = detector?.LoadError is { Length: > 0 } loadError ? $": {loadError}" : string.Empty;
                return new ModuleErrorResponse($"Unable to load model {Path.GetFileNameWithoutExtension(modelPath)}{reason}");
            }

            if (ShowTrace)
                Console.WriteLine($"Trace: Setting hardware type: {traceSW.ElapsedMilliseconds}ms");

            UpdateGpuInfo(detector);

            if (ShowTrace)
                Console.WriteLine($"Trace: Start Predict: {traceSW.ElapsedMilliseconds}ms");

            Stopwatch sw = Stopwatch.StartNew();
            List<YoloPrediction>? yoloResult = detector.Predict(file.data, minConfidence, out string? predictError);
            long inferenceMs = sw.ElapsedMilliseconds;

            if (ShowTrace)
                Console.WriteLine($"Trace: End Predict: {traceSW.ElapsedMilliseconds}ms");

            if (yoloResult == null)
                return new ModuleErrorResponse($"Detection failed: {predictError ?? "the model returned no result."}");

            if (ShowTrace)
                Console.WriteLine($"Trace: Start Processing results: {traceSW.ElapsedMilliseconds}ms");

            var results = yoloResult.Where(x => x?.Rectangle != null && x.Score >= minConfidence);
            int count = results.Count();
            string message = string.Empty;
            if (count > 3)
                message = "Found " + string.Join(", ", results.Take(3).Select(x => x?.Label?.Name ?? "item")) + "...";
            else if (count > 0)
                message = "Found " + string.Join(", ", results.Select(x => x?.Label?.Name ?? "item"));
            else
                message = "No objects found";

            if (ShowTrace)
                Console.WriteLine($"Trace: Sending results: {traceSW.ElapsedMilliseconds}ms");

            return new ObjectDetectionResponse
            {
                Count           = count,
                Message         = message,
                Predictions     = results.Select(x =>
                                    new DetectedObject
                                    {
                                        Confidence = x.Score,
                                        Label      = x?.Label?.Name,
                                        X_min      = (int)x!.Rectangle.Left,
                                        Y_min      = (int)x!.Rectangle.Top,
                                        X_max      = (int)(x!.Rectangle.Right),
                                        Y_max      = (int)(x!.Rectangle.Bottom)
                                    }).ToArray(),
                InferenceMs     = inferenceMs,
                InferenceDevice = detector.InferenceDevice
            };
        }

        private void UpdateGpuInfo(ObjectDetector detector)
        {
            InferenceDevice  = detector.InferenceDevice;
            InferenceLibrary = detector.InferenceLibrary;
            CanUseGPU        = detector.CanUseGPU;
        }

        private ObjectDetector GetDetector(string modelPath, bool addToCache = true)
        {
            if (!addToCache)
                return new ObjectDetector(modelPath, _logger);

            if (_detectors.TryGetValue(modelPath, out ObjectDetector? detector))
                return detector;

            // Only one request may create a native session for a missing model.
            lock (_detectorLoadLock)
            {
                if (_detectors.TryGetValue(modelPath, out detector))
                    return detector;

                detector = new ObjectDetector(modelPath, _logger);

                // Don't cache a failed load, so a model added or fixed later works without a restart.
                if (detector.IsLoaded)
                    _detectors[modelPath] = detector;

                return detector;
            }
        }
    }
}
#pragma warning restore CS0162 // unreachable code