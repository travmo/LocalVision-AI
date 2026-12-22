using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;

using SkiaSharp;
using Yolov5Net.Scorer;
using Yolov5Net.Scorer.Models;

using CodeProject.AI.SDK.API;
using CodeProject.AI.SDK.Client;
using CodeProject.AI.SDK.Utils;

namespace CodeProject.AI.Modules.ObjectDetection.YOLOv5
{
    /// <summary>
    /// An Custom Object 'List available models' Response.
    /// </summary>
    public class CustomModuleListResponse : ModuleResponse
    {
        public string[]? Models { get; set; }
    }

    /// <summary>
    /// An Object Detection Response.
    /// </summary>
    public class ObjectDetectionResponse : ModuleResponse
    {
        public string? Message { get; set; }
        public int Count { get; set; }
        public DetectedObject[]? Predictions { get; set; }
    }

    /// <summary>
    /// An YoloV5 object detector.
    /// </summary>
    public class ObjectDetector : IDisposable
    {
        private readonly YoloScorer<YoloCocoP5Model>? _scorer = null;
        private readonly ILogger<ObjectDetector>      _logger;

        /// <summary>
        /// Gets or sets the library in use to power the hardware.
        /// </summary>
        public string InferenceLibrary { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the hardware type (CPU or GPU).
        /// </summary>
        public string InferenceDevice { get; set; } = "CPU";

        /// <summary>
        /// Gets or sets a value indicating whether or not this detector can use the current GPU
        /// </summary>
        public bool CanUseGPU { get; set; } = false;

        /// <summary>
        /// True when the model file was found and an inference session was created.
        /// </summary>
        public bool IsLoaded => _scorer is not null;

        /// <summary>
        /// Why the model could not be loaded, when <see cref="IsLoaded"/> is false.
        /// </summary>
        public string? LoadError { get; private set; }

#if LOCALVISION_OPENVINO_PLUGIN
        private const string OpenVinoProvider = "OpenVINOExecutionProvider";

        private static readonly Lazy<OrtEpDevice> OpenVinoGpu = new(() =>
        {
            OrtEnv env = OrtEnv.Instance();
            string libraryPath = Path.Combine(AppContext.BaseDirectory,
                                              "libonnxruntime_providers_openvino_plugin.so");
            env.RegisterExecutionProviderLibrary(OpenVinoProvider, libraryPath);

            return env.GetEpDevices().FirstOrDefault(device =>
                device.EpName == OpenVinoProvider &&
                device.EpMetadata.Entries.TryGetValue("ov_device", out string? name) &&
                (name == "GPU" || name == "GPU.0"))
                ?? throw new InvalidOperationException("OpenVINO did not find the Intel GPU.");
        });

        // The integrated GPU is shared with other work on the host (Plex transcoding, for one).
        // Submitting one inference at a time keeps the driver's queue short, and lets the worker's
        // watchdog tell when a single run has stalled.
        private static readonly object OpenVinoGpuLock = new();
        private static long _openVinoInferenceStarted;

        /// <summary>
        /// The Stopwatch timestamp at which the current OpenVINO GPU inference started, or 0 when
        /// no inference is running.
        /// </summary>
        public static long OpenVinoInferenceStartedTimestamp => Interlocked.Read(ref _openVinoInferenceStarted);

        private SessionOptions CreateOpenVinoSessionOptions()
        {
            var options = new SessionOptions();
            try
            {
                // Input and output buffers are small and fixed in size. Without the CPU arena,
                // freed buffers go back to the system instead of growing a cache.
                options.EnableCpuMemArena = false;
                options.AppendExecutionProvider(OrtEnv.Instance(), new[] { OpenVinoGpu.Value },
                    new Dictionary<string, string>
                    {
                        ["load_config"] = """
                            {"GPU":{"INFERENCE_PRECISION_HINT":"f32","PERFORMANCE_HINT":"LATENCY"}}
                            """
                    });
                options.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
            }
            catch
            {
                options.Dispose();
                throw;
            }

            InferenceLibrary = "OpenVINO";
            InferenceDevice = "GPU";
            CanUseGPU = true;
            return options;
        }
#endif

        public ObjectDetector(string modelPath, ILogger<ObjectDetector> logger)
        {
            _logger = logger;

            try
            {
                var modelFileInfo = new FileInfo(modelPath);
                using SessionOptions sessionOpts = GetSessionOptions();

                if (modelFileInfo.Exists)
                {
                    try
                    {
                        _scorer = new YoloScorer<YoloCocoP5Model>(modelPath, sessionOpts);
                    }
                    catch (Exception ex) // something went wrong, probably the device is too old and no longer supported.
                    {
#if LOCALVISION_OPENVINO_PLUGIN
                        if (InferenceLibrary == "OpenVINO")
                        {
                            // Strict GPU builds must report a failed session instead of falling back.
                            throw;
                        }
#endif
                        // fall back to CPU only
                        if (InferenceDevice != "CPU")
                        {
                            _logger.LogError($"Unable to load the model with {InferenceLibrary}. Falling back to CPU.");
                            _scorer = new YoloScorer<YoloCocoP5Model>(modelPath);
    
                            InferenceLibrary = string.Empty;
                            InferenceDevice  = "CPU";
                        }
                        else
                        {
                            LoadError = ex.Message;
                            _logger.LogError(ex, $"Unable to load the model at {modelPath}");
                        }
                    }
                }
                else
                {
                    LoadError = "Model file not found.";
                    _logger.LogError("Unable to load the model at " + modelPath);
                }
            }
            catch (Exception e)
            {
                LoadError = e.Message;
                _logger.LogError(e, "Unable to initialise the YOLO scorer");
            }
        }

        private static int ReadThreadCount(string variable)
        {
            return int.TryParse(Environment.GetEnvironmentVariable(variable), out int count)
                   && count >= 1 && count <= 64 ? count : 0;
        }

        private SessionOptions GetSessionOptions()
        {
            bool enableGPU = (Environment.GetEnvironmentVariable("CPAI_MODULE_ENABLE_GPU") ?? "true").ToLower() == "true";
            _logger.LogDebug($"ObjectDetection (.NET) enableGPU = {enableGPU}");
#if LOCALVISION_OPENVINO_PLUGIN
            if (enableGPU)
                return CreateOpenVinoSessionOptions();
#endif

            var sessionOpts = new SessionOptions();
//#if !CPU
            string[]? providers = null;
            try
            {
                providers = OrtEnv.Instance().GetAvailableProviders();
            }
            catch
            {
            }
            foreach (var providerName in providers ?? Array.Empty<string>())
                _logger.LogDebug($"ObjectDetection (.NET) provider: {providerName}");
//#endif
//#if CUDA
            // Enable CUDA  -------------------
            if (providers?.Any(p => p.StartsWithIgnoreCase("CUDA")) ?? false)
            {
                if (enableGPU)
                {
                    try
                    {
                        _logger.LogDebug($"ObjectDetection (.NET) setting ExecutionProvider = \"CUDA\"");

                        sessionOpts.AppendExecutionProvider_CUDA();

                        InferenceLibrary = "CUDA";
                        InferenceDevice  = "GPU";
                        CanUseGPU        = true;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, $"Exception setting ExecutionProvider = \"CUDA\"");
                        // do nothing, the provider didn't work so keep going
                    }
                }
                else
                    CanUseGPU = true;
            }
//#endif
//#if OpenVINO
            // Enable OpenVINO -------------------
            if (providers?.Any(p => p.StartsWithIgnoreCase("OpenVINO")) ?? false)
            {
                if (enableGPU)
                {
                    try
                    {
                        _logger.LogDebug($"ObjectDetection (.NET) setting ExecutionProvider = \"OpenVINO\"");
                        sessionOpts.AppendExecutionProvider_OpenVINO("GPU_FP16");
                        //sessionOpts.EnableMemoryPattern = false;
                        //sessionOpts.ExecutionMode = ExecutionMode.ORT_PARALLEL;

                        InferenceLibrary = "OpenVINO";
                        InferenceDevice  = "GPU";
                        CanUseGPU        = true;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, $"Exception setting ExecutionProvider = \"OpenVINO\"");
                        // do nothing, the provider didn't work so keep going
                    }
                }
                else
                    CanUseGPU = true;
            }
//#endif
//#if DirectML
            // Enable DirectML -------------------
            if (providers?.Any(p => p.StartsWithIgnoreCase("DML")) ?? false)
            {
                if (enableGPU)
                {
                    try
                    {
                        _logger.LogDebug($"ObjectDetection (.NET) setting ExecutionProvider = \"DirectML\"");
                        sessionOpts.EnableMemoryPattern    = false;
                        sessionOpts.ExecutionMode          = ExecutionMode.ORT_SEQUENTIAL;
                        sessionOpts.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL;
                        sessionOpts.AppendExecutionProvider_DML(); // Or set the device Id here in order to choose a card

                        InferenceLibrary = "DirectML";
                        InferenceDevice  = "GPU";
                        CanUseGPU        = true;
                    }
                    catch(Exception ex)
                    {
                        // do nothing, the provider didn't work so keep going
                        _logger.LogDebug(ex, $"Exception setting ExecutionProvider = \"DirectML\"");
                    }
                }
                else
                    CanUseGPU = true;
            }
//#endif
            // Opt-in CPU session tuning. Unset variables retain existing runtime defaults.
            if (InferenceDevice == "CPU")
            {
                int intra = ReadThreadCount("CPAI_ONNX_INTRA_OP_THREADS");
                int inter = ReadThreadCount("CPAI_ONNX_INTER_OP_THREADS");
                if (intra > 0)
                    sessionOpts.IntraOpNumThreads = intra;
                if (inter > 0)
                    sessionOpts.InterOpNumThreads = inter;

                bool disableSpinning = Environment.GetEnvironmentVariable("CPAI_ONNX_DISABLE_SPINNING") == "1";
                if (disableSpinning)
                {
                    sessionOpts.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
                    sessionOpts.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
                }

                if (intra > 0 || inter > 0 || disableSpinning)
                {
                    sessionOpts.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
                    sessionOpts.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL;
                    _logger.LogInformation("ONNX CPU configuration: intra-op {Intra}, inter-op {Inter}, spinning disabled {Spinning}",
                                           intra, inter, disableSpinning);
                }
            }
            sessionOpts.AppendExecutionProvider_CPU();
            return sessionOpts;
        }

        /// <summary>
        /// Predicts the objects in an image file.
        /// </summary>
        /// <param name="filename">The filename of the image.</param>
        /// <returns>The predicted objects with bounding boxes and confidences.</returns>
        public List<YoloPrediction>? Predict(string filename, float minConfidence = 0.2F)
        {
            var fi = new FileInfo(filename);
            if (!fi.Exists)
                return null;

            using SKImage? image = ImageUtils.GetImage(filename);
            try
            {
                List<YoloPrediction>? predictions = Predict(image, minConfidence: minConfidence);

                return predictions;
            }
            finally
            {
                image?.Dispose();
            }
        }

        /// <summary>
        /// Predicts the objects in an image.
        /// </summary>
        /// <param name="image"></param>
        /// <returns>The predicted objects with bounding boxes and confidences.</returns>
        public List<YoloPrediction>? Predict(SKImage? image, float minConfidence = 0.2F)
        {
            if (image == null)
                return null;

            if (_scorer is null)
                return null;

            try
            {
                return RunScorer(image, minConfidence);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to run prediction");
                return null;
            }
        }

        public List<YoloPrediction>? Predict(byte[]? imageData, float minConfidence = 0.2F)
            => Predict(imageData, minConfidence, out _);

        /// <summary>
        /// Predicts the objects in an image, returning null and a reason when detection fails.
        /// </summary>
        public List<YoloPrediction>? Predict(byte[]? imageData, float minConfidence, out string? error)
        {
            error = null;
            if (imageData == null)
            {
                error = "No image data supplied.";
                return null;
            }

            if (_scorer is null)
            {
                error = LoadError ?? "Model is not loaded.";
                return null;
            }

            SKImage? image = ImageUtils.GetImage(imageData);
            if (image is null)
            {
                error = "The image could not be decoded.";
                return null;
            }

            try
            {
                return RunScorer(image, minConfidence);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                _logger.LogError(ex, "Unable to run prediction");
                return null;
            }
            finally
            { 
                image?.Dispose(); 
            }
        }

        private List<YoloPrediction> RunScorer(SKImage image, float minConfidence)
        {
#if LOCALVISION_OPENVINO_PLUGIN
            if (InferenceLibrary == "OpenVINO")
            {
                lock (OpenVinoGpuLock)
                {
                    Interlocked.Exchange(ref _openVinoInferenceStarted, Stopwatch.GetTimestamp());
                    try
                    {
                        return _scorer!.Predict(image, minConfidence: minConfidence);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _openVinoInferenceStarted, 0);
                    }
                }
            }
#endif
            return _scorer!.Predict(image, minConfidence: minConfidence);
        }

        public void Dispose()
        {
            _scorer?.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
