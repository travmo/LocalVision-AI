using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

using CodeProject.AI.Modules.ObjectDetection.YOLOv5;
using CodeProject.AI.SDK.Common;

namespace CodeProject.AI.SDK.Tests
{
    public class DetectionRequestOptionsTests
    {
        private static RequestPayload Payload(params (string Key, string? Value)[] values)
        {
            var list = new List<KeyValuePair<string, string?[]>>();
            foreach (var (key, value) in values)
                list.Add(new KeyValuePair<string, string?[]>(key, new[] { value }));

            return new RequestPayload("detect") { values = list };
        }

        [Theory]
        [InlineData("min_confidence")]   // documented API input, sent by Blue Iris and Explorer
        [InlineData("minConfidence")]    // legacy module spelling
        [InlineData("minconfidence")]    // module self test
        [InlineData("MIN_CONFIDENCE")]
        public void MinConfidenceAcceptsDocumentedAndLegacyKeys(string key)
        {
            Assert.Equal(0.75f, DetectionRequestOptions.GetMinConfidence(Payload((key, "0.75"))));
        }

        [Fact]
        public void MinConfidencePrefersDocumentedKey()
        {
            var payload = Payload(("minConfidence", "0.2"), ("min_confidence", "0.6"));
            Assert.Equal(0.6f, DetectionRequestOptions.GetMinConfidence(payload));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("abc")]
        [InlineData("-0.1")]
        [InlineData("1.5")]
        [InlineData("NaN")]
        public void MinConfidenceFallsBackToDefault(string? raw)
        {
            Assert.Equal(DetectionRequestOptions.DefaultMinConfidence,
                         DetectionRequestOptions.GetMinConfidence(Payload(("min_confidence", raw))));
        }

        [Fact]
        public void MinConfidenceDefaultsWithoutValues()
        {
            Assert.Equal(DetectionRequestOptions.DefaultMinConfidence, DetectionRequestOptions.GetMinConfidence(null));
            Assert.Equal(DetectionRequestOptions.DefaultMinConfidence, DetectionRequestOptions.GetMinConfidence(new RequestPayload("detect")));
        }

        [Fact]
        public void MinConfidenceIgnoresServerCulture()
        {
            CultureInfo original = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE"); // decimal comma
                Assert.Equal(0.55f, DetectionRequestOptions.GetMinConfidence(Payload(("min_confidence", "0.55"))));
            }
            finally
            {
                CultureInfo.CurrentCulture = original;
            }
        }

        [Theory]
        [InlineData("ipcam-general", true)]
        [InlineData("IPcam-combined", true)]
        [InlineData("license_plate.v2", true)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("..", false)]
        [InlineData(".hidden", false)]
        [InlineData("a..b", false)]
        [InlineData("../etc/model", false)]
        [InlineData("..\\model", false)]
        [InlineData("sub/model", false)]
        [InlineData("/abs", false)]
        [InlineData("C:model", false)]
        [InlineData("name with space", false)]
        public void ModelNameValidation(string? name, bool valid)
        {
            Assert.Equal(valid, DetectionRequestOptions.IsValidModelName(name));
        }

        [Theory]
        [InlineData("tiny", "yolov5n.onnx")]
        [InlineData("Small", "yolov5s.onnx")]
        [InlineData("MEDIUM", "yolov5m.onnx")]
        [InlineData("Large", "yolov5l.onnx")]
        [InlineData(" large ", "yolov5l.onnx")]
        [InlineData(null, "yolov5m.onnx")]
        [InlineData("huge", "yolov5m.onnx")]
        public void ModelSizeIsCaseInsensitive(string? size, string expected)
        {
            Assert.Equal(expected, DetectionRequestOptions.GetStandardModelFileName(size));
        }

        [Fact]
        public void TrailingSeparatorAddedOnce()
        {
            Assert.Equal("models" + Path.DirectorySeparatorChar, DetectionRequestOptions.WithTrailingSeparator("models"));
            Assert.Equal("models/", DetectionRequestOptions.WithTrailingSeparator("models/"));
            Assert.Equal("models\\", DetectionRequestOptions.WithTrailingSeparator("models\\"));
        }

        [Fact]
        public void ResolvesCustomModelsSafely()
        {
            string root = Path.Combine(Path.GetTempPath(), "lv-models-" + Guid.NewGuid().ToString("N"));
            string models = Path.Combine(root, "custom-models");
            Directory.CreateDirectory(models);
            try
            {
                File.WriteAllText(Path.Combine(models, "ipcam-general.onnx"), "x");
                File.WriteAllText(Path.Combine(root, "outside.onnx"), "x");

                Assert.Equal(Path.Combine(models, "ipcam-general.onnx"),
                             DetectionRequestOptions.ResolveCustomModelPath(models, "ipcam-general"));

                // Blue Iris names are matched regardless of case on case-sensitive file systems.
                string? resolved = DetectionRequestOptions.ResolveCustomModelPath(models, "IPcam-General");
                Assert.NotNull(resolved);
                Assert.Equal("ipcam-general.onnx", Path.GetFileName(resolved), ignoreCase: true);

                Assert.Null(DetectionRequestOptions.ResolveCustomModelPath(models, "missing"));
                Assert.Null(DetectionRequestOptions.ResolveCustomModelPath(models, "../outside"));
                Assert.Null(DetectionRequestOptions.ResolveCustomModelPath(models, "..%2Foutside"));
                Assert.Null(DetectionRequestOptions.ResolveCustomModelPath(Path.Combine(root, "absent"), "ipcam-general"));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public void StandardModelFallsBackToCustomModelsFolder()
        {
            string root = Path.Combine(Path.GetTempPath(), "lv-standard-" + Guid.NewGuid().ToString("N"));
            string assets = Path.Combine(root, "assets");
            string custom = Path.Combine(root, "custom-models");
            Directory.CreateDirectory(assets);
            Directory.CreateDirectory(custom);
            try
            {
                // Neither folder has the model: the assets path is returned so the load reports it missing.
                Assert.Equal(Path.Combine(assets, "yolov5m.onnx"),
                             DetectionRequestOptions.ResolveStandardModelPath(assets, custom, "medium"));

                // A model in the mounted custom models folder is used when assets has none.
                File.WriteAllText(Path.Combine(custom, "YOLOv5m.onnx"), "x");
                string resolved = DetectionRequestOptions.ResolveStandardModelPath(assets, custom, "Medium");
                Assert.Equal("yolov5m.onnx", Path.GetFileName(resolved), ignoreCase: true);
                Assert.StartsWith(custom, resolved);

                // The bundled assets model still wins when present.
                File.WriteAllText(Path.Combine(assets, "yolov5m.onnx"), "x");
                Assert.Equal(Path.Combine(assets, "yolov5m.onnx"),
                             DetectionRequestOptions.ResolveStandardModelPath(assets, custom, "medium"));

                Assert.Equal(Path.Combine(assets, "yolov5s.onnx"),
                             DetectionRequestOptions.ResolveStandardModelPath(assets, null, "small"));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        [Fact]
        public void ModelListParsesTrimsAndDeduplicates()
        {
            Assert.Equal(new[] { "IPcam-combined", "delivery" },
                         DetectionRequestOptions.ParseModelList(" IPcam-combined , delivery;ipcam-COMBINED,, "));
            Assert.Equal(new[] { "IPcam-combined" }, DetectionRequestOptions.ParseModelList("IPcam-combined"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData(" , ; ")]
        [InlineData("IPcam-combined,../etc/model")]   // one bad name rejects the list
        [InlineData("IPcam combined")]
        public void InvalidOrEmptyModelListsFallBackToDefaults(string? value)
            => Assert.Null(DetectionRequestOptions.ParseModelList(value));

        [Fact]
        public void DefaultOpenVinoModelsAreUnchanged()
            => Assert.Equal(new[] { "IPcam-general", "IPcam-dark", "IPcam-combined", "delivery" },
                            DetectionRequestOptions.DefaultOpenVinoModels);

        [Fact]
        public void StandardDetectionPrefersIPcamGeneral()
        {
            Assert.Equal("ipcam-general",
                         DetectionRequestOptions.StandardFallbackModel(new[] { "delivery", "ipcam-general" }));
            Assert.Equal("IPcam-combined",
                         DetectionRequestOptions.StandardFallbackModel(new[] { "IPcam-combined", "delivery" }));
            Assert.Null(DetectionRequestOptions.StandardFallbackModel(System.Array.Empty<string>()));
        }
    }
}
