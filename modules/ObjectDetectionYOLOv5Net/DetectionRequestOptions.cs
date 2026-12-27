using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using CodeProject.AI.SDK.Common;

namespace CodeProject.AI.Modules.ObjectDetection.YOLOv5
{
    /// <summary>
    /// Request parsing and model path rules for the object detection module. Kept free of
    /// ONNX and module runtime dependencies so it can be unit tested on its own.
    /// </summary>
    public static class DetectionRequestOptions
    {
        public const float DefaultMinConfidence = 0.4f;

        // The documented API input (and what Blue Iris sends) is min_confidence. Older callers of
        // this module used minConfidence, and the self test uses minconfidence.
        private static readonly string[] MinConfidenceKeys = { "min_confidence", "minConfidence", "minconfidence" };

        private static readonly Regex ValidModelName = new("^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$", RegexOptions.CultureInvariant);

        /// <summary>
        /// Reads the minimum confidence from a request. Accepts the documented key and legacy
        /// spellings, parses with the invariant culture, and falls back to the default for
        /// missing, unparsable or out-of-range values.
        /// </summary>
        public static float GetMinConfidence(RequestPayload? payload)
        {
            if (payload?.values is null)
                return DefaultMinConfidence;

            foreach (string key in MinConfidenceKeys)
            {
                string? raw = payload.values
                                     .Where(pair => string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                                     .Select(pair => pair.Value?.FirstOrDefault())
                                     .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
                if (raw is null)
                    continue;

                if (float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
                    && !float.IsNaN(value) && value >= 0f && value <= 1f)
                {
                    return value;
                }

                return DefaultMinConfidence;
            }

            return DefaultMinConfidence;
        }

        /// <summary>
        /// Returns true if the name is safe to use as a custom model file name: letters, digits,
        /// underscore, dot and hyphen only, no leading dot, and never a path.
        /// </summary>
        public static bool IsValidModelName(string? name)
        {
            return !string.IsNullOrEmpty(name) && ValidModelName.IsMatch(name) && !name.Contains("..");
        }

        /// <summary>
        /// Finds the .onnx file for a custom model name. An exact match wins; otherwise a single
        /// case-insensitive match is used, so names behave the same on Linux as on Windows.
        /// Returns null for invalid names, missing files, or ambiguous case-only matches.
        /// </summary>
        public static string? ResolveCustomModelPath(string directory, string? modelName)
        {
            if (!IsValidModelName(modelName) || !Directory.Exists(directory))
                return null;

            string exact = Path.Combine(directory, modelName + ".onnx");
            if (File.Exists(exact))
                return exact;

            string wanted = modelName + ".onnx";
            string[] matches = Directory.EnumerateFiles(directory, "*.onnx")
                                        .Where(path => string.Equals(Path.GetFileName(path), wanted, StringComparison.OrdinalIgnoreCase))
                                        .Take(2)
                                        .ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        /// <summary>
        /// Parses a comma or semicolon separated list of custom model names, such as
        /// "IPcam-combined,delivery". Names are trimmed and de-duplicated ignoring case. Returns
        /// null when the value is empty, or when any name is invalid, so a typo falls back to the
        /// defaults instead of silently dropping a model.
        /// </summary>
        public static IReadOnlyList<string>? ParseModelList(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            var names = new List<string>();
            var seen  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = part.Trim();
                if (name.Length == 0)
                    continue;
                if (!IsValidModelName(name))
                    return null;
                if (seen.Add(name))
                    names.Add(name);
            }

            return names.Count == 0 ? null : names;
        }

        /// <summary>The custom models the OpenVINO worker warms when none are configured.</summary>
        public static readonly IReadOnlyList<string> DefaultOpenVinoModels =
            new[] { "IPcam-general", "IPcam-dark", "IPcam-combined", "delivery" };

        /// <summary>
        /// The warmed model that standard detection uses when no standard YOLOv5 model is
        /// installed: IPcam-general if it was warmed, otherwise the first warmed model.
        /// </summary>
        public static string? StandardFallbackModel(IReadOnlyList<string> warmedModels)
        {
            foreach (string name in warmedModels)
                if (name.Equals("IPcam-general", StringComparison.OrdinalIgnoreCase))
                    return name;

            return warmedModels.Count > 0 ? warmedModels[0] : null;
        }

        /// <summary>
        /// Maps the configured model size to the standard model file name. Case-insensitive;
        /// unknown values use the medium model.
        /// </summary>
        public static string GetStandardModelFileName(string? modelSize)
        {
            return (modelSize ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "large"  => "yolov5l.onnx",
                "medium" => "yolov5m.onnx",
                "small"  => "yolov5s.onnx",
                "tiny"   => "yolov5n.onnx",
                _        => "yolov5m.onnx"
            };
        }

        /// <summary>
        /// Finds the standard detection model. The bundled assets folder is used first; when the
        /// model is not there (the Docker image ships without weights), the custom models folder
        /// is tried with the same file name, so a single mounted folder can hold every model.
        /// Returns the assets path when neither exists, so the caller reports a missing model.
        /// </summary>
        public static string ResolveStandardModelPath(string modelDirectory, string? customDirectory, string? modelSize)
        {
            string fileName = GetStandardModelFileName(modelSize);
            string primary  = Path.Combine(modelDirectory, fileName);
            if (File.Exists(primary) || string.IsNullOrEmpty(customDirectory))
                return primary;

            return ResolveCustomModelPath(customDirectory, Path.GetFileNameWithoutExtension(fileName)) ?? primary;
        }

        /// <summary>
        /// Ensures a directory path ends with exactly one separator.
        /// </summary>
        public static string WithTrailingSeparator(string directory)
        {
            if (directory.EndsWith('/') || directory.EndsWith('\\'))
                return directory;

            return directory + Path.DirectorySeparatorChar;
        }
    }
}
