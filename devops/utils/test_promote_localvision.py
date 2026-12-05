import importlib.util
import pathlib
import unittest

path = pathlib.Path(__file__).with_name("promote_localvision.py")
spec = importlib.util.spec_from_file_location("promotion", path)
promotion = importlib.util.module_from_spec(spec)
spec.loader.exec_module(promotion)


class PromotionTests(unittest.TestCase):
    def test_versions(self):
        rev, digest = "a" * 40, "sha256:" + "b" * 64
        promotion.valid_inputs("beta", rev, digest, "0.1.0-beta.1")
        promotion.valid_inputs("stable", rev, digest, "0.1.0")
        for channel, version in (("stable", "0.1.0-beta.1"), ("beta", "0.1.0"),
                                 ("stable", "latest"), ("beta", "01.1.0-beta.1")):
            with self.assertRaises(ValueError):
                promotion.valid_inputs(channel, rev, digest, version)

    def test_digest(self):
        self.assertEqual(promotion.sha(b"abc"),
                         "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")


if __name__ == "__main__":
    unittest.main()
