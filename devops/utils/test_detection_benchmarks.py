import copy
import unittest
from compare_detection_benchmarks import compare


class BenchmarkComparisonTests(unittest.TestCase):
    def setUp(self):
        stats = {"successes": 30, "errors": {}, "label_counts_match_warmup": 30,
                 "label_patterns": {"person": 30}, "roundtrip_ms": {"mean": 200, "p95": 250}}
        self.report = {"models": ["a", "b"], "requests_per_model": 30, "warmup_per_model": 3,
                       "confidence": .4, "timeout_seconds": 30,
                       "image_sha256": {"a": "a"*64, "b": "b"*64},
                       "phases": [{"workers": 1, "models": {"a": copy.deepcopy(stats), "b": copy.deepcopy(stats)}}]}

    def test_equal_reports_pass(self):
        self.assertTrue(compare(self.report, copy.deepcopy(self.report))["pass"])

    def test_changed_image_rejected(self):
        changed = copy.deepcopy(self.report)
        changed["image_sha256"]["a"] = "c"*64
        with self.assertRaisesRegex(ValueError, "image_sha256"):
            compare(self.report, changed)

    def test_both_reports_missing_model_rejected(self):
        incomplete = copy.deepcopy(self.report)
        del incomplete["phases"][0]["models"]["b"]
        with self.assertRaisesRegex(ValueError, "phase coverage"):
            compare(incomplete, incomplete)

    def test_legacy_report_requires_new_benchmark(self):
        old = copy.deepcopy(self.report)
        del old["image_sha256"]
        with self.assertRaises(KeyError):
            compare(old, old)

    def test_latency_regression_fails(self):
        changed = copy.deepcopy(self.report)
        changed["phases"][0]["models"]["a"]["roundtrip_ms"]["mean"] = 220
        self.assertFalse(compare(self.report, changed)["pass"])


if __name__ == "__main__":
    unittest.main()
