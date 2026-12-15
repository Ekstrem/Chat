import subprocess
import unittest

from check_local_images import check


class ImagePreflight(unittest.TestCase):
    digest = "sha256:" + "a" * 64
    reference = "localhost/pilot@" + digest
    media = "application/vnd.oci.image.manifest.v1+json"

    def probe(self, *, architecture="arm64", image_id="sha256:config", manifest=True, listing=None):
        def fake(*command):
            action, arg = command[-2:]
            if action == "inspecti":
                self.assertEqual(arg, self.reference)
                if image_id is None:
                    raise subprocess.CalledProcessError(1, command)
                return {"status": {"id": image_id}}
            self.assertEqual(action, "get")
            if arg == self.digest:
                if not manifest:
                    raise subprocess.CalledProcessError(1, command)
                return {"config": {"digest": "sha256:config"}}
            self.assertEqual(arg, "sha256:config")
            return {"os": "linux", "architecture": architecture}
        if listing is None:
            listing = f"REF TYPE DIGEST SIZE\n{self.reference}   {self.media}  {self.digest}    9 MiB"
        return check(self.reference, listing, fake)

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

    def test_exact_record_cannot_be_substituted_by_same_config_index(self):
        for media, digest in (("application/vnd.oci.image.index.v1+json", self.digest),
                              (self.media, "sha256:" + "b" * 64)):
            row = f"{self.reference} {media} {digest}"
            err = check(self.reference, row, lambda *_: self.fail("should stop before CRI"))
            self.assertEqual(err, "containerd target is not the pinned platform manifest")

    def test_tag_only_or_ambiguous_store_records_fail_closed(self):
        self.assertEqual(self.probe(listing=f"localhost/pilot:tag {self.media} {self.digest}"),
                         "exact digest reference missing from containerd image store")
        row = f"{self.reference} {self.media} {self.digest}"
        self.assertEqual(self.probe(listing=row + "\n" + row), "ambiguous or invalid containerd image record")


if __name__ == "__main__":
    unittest.main()
