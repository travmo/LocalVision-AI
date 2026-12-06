import unittest
from evaluate_detection_quality import assess, local_endpoint


def prediction(label="person", confidence=.74):
    return {"label": label, "confidence": confidence, "x_min": 10, "y_min": 20, "x_max": 30, "y_max": 40}


class QualityTests(unittest.TestCase):
    def test_negative_case(self):
        self.assertTrue(assess([], {"person": (0, 0)})["pass"])
        result = assess([prediction()], {"person": (0, 0)})
        self.assertFalse(result["pass"])
        self.assertEqual(result["issues"][0]["kind"], "above_expected_count")

    def test_positive_case(self):
        self.assertFalse(assess([], {"person": (1, None)})["pass"])
        self.assertTrue(assess([prediction("PERSON")], {"person": (1, None)})["pass"])

    def test_other_labels_are_unscored(self):
        self.assertTrue(assess([prediction("car")], {"person": (0, 0)})["pass"])

    def test_invalid_confidence_or_box(self):
        for row in (prediction(confidence=float("nan")), dict(prediction(), x_max=10)):
            with self.assertRaises(ValueError):
                assess([row], {"person": (0, 0)})

    def test_private_endpoint(self):
        self.assertEqual(local_endpoint("http://192.168.1.1:32173/"), "http://192.168.1.1:32173")
        self.assertEqual(local_endpoint("http://127.0.0.1:32173"), "http://127.0.0.1:32173")
        for url in ("http://example.com:80", "http://8.8.8.8:80", "http://127.0.0.1:32173/path",
                    "http://user@127.0.0.1:32173", "https://127.0.0.1:32173"):
            with self.assertRaises(ValueError):
                local_endpoint(url)


if __name__ == "__main__":
    unittest.main()
