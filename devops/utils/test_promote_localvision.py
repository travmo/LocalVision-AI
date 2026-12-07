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

    def test_release_evidence_gate(self):
        revision = "a" * 40
        run = dict(head_sha=revision, head_branch="develop", conclusion="success", event="push")
        jobs = [dict(name=n, conclusion="success")
                for n in ("telemetry", "candidate", "security-inventory")]
        artifacts = [dict(name="localvision-" + n + "-" + revision, expired=False, size_in_bytes=12)
                     for n in ("dependencies", "nuget", "security")]
        self.assertTrue(promotion.validated_run(run, revision, jobs, artifacts))
        for state in ("failure", "cancelled", None):
            with self.subTest(conclusion=state):
                self.assertFalse(promotion.validated_run(dict(run, conclusion=state), revision, jobs, artifacts))
        self.assertFalse(promotion.validated_run(run, revision, jobs[:-1], artifacts))
        self.assertFalse(promotion.validated_run(run, revision, jobs, artifacts[:-1]))
        self.assertFalse(promotion.validated_run(run, revision, jobs, artifacts[:-1] + [
            dict(artifacts[-1], expired=True)]))
        self.assertFalse(promotion.validated_run(run, revision, jobs[:-1] + [
            dict(jobs[-1], conclusion="skipped")], artifacts))
        self.assertFalse(promotion.validated_run(dict(run, head_sha="b" * 40), revision, jobs, artifacts))

    def test_digest(self):
        self.assertEqual(promotion.sha(b"abc"),
                         "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")


if __name__ == "__main__":
    unittest.main()
