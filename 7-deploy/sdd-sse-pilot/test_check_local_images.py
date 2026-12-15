import subprocess
import unittest

from check_local_images import check


class ImagePreflight(unittest.TestCase):
    reference = "localhost/pilot@sha256:manifest"

    def probe(self, *, architecture="arm64", image_id="sha256:config", manifest=True):
        def fake(*command):
            action, arg = command[-2:]
            if action == "inspecti":
                self.assertEqual(arg, self.reference)
                if image_id is None:
                    raise subprocess.CalledProcessError(1, command)
                return {"status": {"id": image_id}}
            self.assertEqual(action, "get")
            if arg == "sha256:manifest":
                if not manifest:
                    raise subprocess.CalledProcessError(1, command)
                return {"config": {"digest": "sha256:config"}}
            self.assertEqual(arg, "sha256:config")
            return {"os": "linux", "architecture": architecture}
        return check(self.reference, fake)

    def test_exact_resolution(self):
        self.assertIsNone(self.probe())

    def test_missing_manifest(self):
        self.assertEqual(self.probe(manifest=False), "manifest or config unavailable")

    def test_wrong_platform(self):
        self.assertEqual(self.probe(architecture="amd64"), "not a linux/arm64 manifest")

    def test_no_fallback_to_tag(self):
        self.assertEqual(self.probe(image_id=None), "exact digest reference not resolved by CRI")

    def test_reject_config_mismatch(self):
        self.assertEqual(self.probe(image_id="sha256:other"), "CRI image ID does not match pinned manifest config")


if __name__ == "__main__":
    unittest.main()
