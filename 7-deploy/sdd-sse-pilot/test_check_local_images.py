import subprocess
import unittest

from check_local_images import capture, inspect_reference
from render import IMAGES, NODE


class ImagePreflight(unittest.TestCase):
    digest = "sha256:" + "a" * 64
    config = "sha256:" + "c" * 64
    reference = "localhost/pilot@" + digest
    media = "application/vnd.oci.image.manifest.v1+json"

    def probe(self, *, architecture="arm64", image_id=config, manifest=True, listing=None):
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
                return {"config": {"digest": self.config}}
            self.assertEqual(arg, self.config)
            return {"os": "linux", "architecture": architecture}
        if listing is None:
            listing = f"REF TYPE DIGEST SIZE\n{self.reference}   {self.media}  {self.digest}    9 MiB"
        return inspect_reference(self.reference, listing, fake)

    def test_exact_resolution(self):
        self.assertEqual(self.probe(), dict(result="PASS", reference=self.reference, targetMediaType=self.media,
                                           targetDigest=self.digest, configDigest=self.config, criImageId=self.config))

    def test_missing_manifest(self):
        with self.assertRaisesRegex(ValueError, "manifest or config unavailable"):
            self.probe(manifest=False)

    def test_wrong_platform(self):
        with self.assertRaisesRegex(ValueError, "not a linux/arm64 manifest"):
            self.probe(architecture="amd64")

    def test_no_fallback_to_tag(self):
        with self.assertRaisesRegex(ValueError, "exact digest reference not resolved by CRI"):
            self.probe(image_id=None)

    def test_reject_config_mismatch(self):
        with self.assertRaisesRegex(ValueError, "CRI image ID does not match pinned manifest config"):
            self.probe(image_id="sha256:" + "b" * 64)

    def test_exact_record_cannot_be_substituted_by_same_config_index(self):
        for media, digest in (("application/vnd.oci.image.index.v1+json", self.digest),
                              (self.media, "sha256:" + "b" * 64)):
            row = f"{self.reference} {media} {digest}"
            with self.assertRaisesRegex(ValueError, "containerd target is not the pinned platform manifest"):
                inspect_reference(self.reference, row, lambda *_: self.fail("should stop before CRI"))

    def test_tag_only_or_ambiguous_store_records_fail_closed(self):
        with self.assertRaisesRegex(ValueError, "exact digest reference missing from containerd image store"):
            self.probe(listing=f"localhost/pilot:tag {self.media} {self.digest}")
        row = f"{self.reference} {self.media} {self.digest}"
        with self.assertRaisesRegex(ValueError, "ambiguous or invalid containerd image record"):
            self.probe(listing=row + "\n" + row)

    def test_wrong_host_does_not_read_runtime_and_has_no_observed_node(self):
        result = capture("wrong-node", list_store=lambda: self.fail("runtime accessed"))
        self.assertEqual(result["result"], "STOP")
        self.assertEqual(result["expectedNode"], NODE)
        self.assertNotIn("node", result)

    def test_receipt_requires_all_four_and_keeps_failures_visible(self):
        listing = "\n".join(f"{ref} {self.media} {ref.split('@')[1]}" for ref in IMAGES.values())

        def fake(*command):
            if command[-2] == "inspecti":
                return {"status": {"id": self.config}, "raw": "fixture-does-not-leak"}
            if command[-1] == self.config:
                return {"os": "linux", "architecture": "arm64"}
            return {"config": {"digest": self.config}}

        full = capture(NODE, list_store=lambda: listing, read=fake)
        self.assertEqual(full["result"], "PASS")
        self.assertEqual(full["node"], NODE)
        self.assertEqual(set(full["images"]), set(IMAGES))
        self.assertNotIn("fixture-does-not-leak", str(full))
        incomplete = capture(NODE, list_store=lambda: "\n".join(listing.splitlines()[1:]), read=fake)
        self.assertEqual(incomplete["result"], "STOP")
        self.assertEqual(sum(r["result"] == "FAIL" for r in incomplete["images"].values()), 1)


if __name__ == "__main__":
    unittest.main()
