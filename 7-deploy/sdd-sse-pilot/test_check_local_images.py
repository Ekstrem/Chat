import subprocess
import unittest
from unittest.mock import patch

from check_local_images import CONTENT, capture, inspect_reference, read_content
from render import IMAGES, NODE


class ImagePreflight(unittest.TestCase):
    digest = "sha256:" + "a" * 64
    config = "sha256:" + "c" * 64
    layers = ("sha256:" + "d" * 64, "sha256:" + "e" * 64)
    reference = "localhost/pilot@" + digest
    media = "application/vnd.oci.image.manifest.v1+json"

    def probe(self, *, architecture="arm64", image_id=config, manifest=True, listing=None, content=None, layers=None):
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
                return {"config": {"digest": self.config},
                        "layers": [{"digest": d} for d in self.layers] if layers is None else layers}
            self.assertEqual(arg, self.config)
            return {"os": "linux", "architecture": architecture}
        if listing is None:
            listing = f"REF TYPE DIGEST SIZE\n{self.reference}   {self.media}  {self.digest}    9 MiB"
        return inspect_reference(self.reference, listing, set(self.layers) if content is None else content, fake)

    def test_exact_resolution(self):
        self.assertEqual(self.probe(), dict(result="PASS", reference=self.reference, targetMediaType=self.media,
                                            targetDigest=self.digest, configDigest=self.config, criImageId=self.config,
                                            layersListed=2))

    def test_partial_content_stops_even_with_matching_image_id(self):
        with self.assertRaisesRegex(ValueError, "pinned layers missing"):
            self.probe(content={self.layers[0]})

    def test_invalid_layer_descriptors_are_rejected(self):
        for layers in ([], {}, [{"digest": self.layers[0]}, {"digest": "fixture-invalid"}]):
            with self.assertRaisesRegex(ValueError, "malformed layer descriptors"):
                self.probe(layers=layers)

    def test_content_listing_must_have_one_digest_per_line(self):
        with patch("check_local_images.subprocess.run") as command:
            command.return_value.stdout = "\n".join(self.layers) + "\n"
            self.assertEqual(read_content(), set(self.layers))
            command.assert_called_once_with(CONTENT, capture_output=True, check=True, timeout=15, text=True)
            command.return_value.stdout += "changed-format\n"
            with self.assertRaisesRegex(ValueError, "unexpected content listing format"):
                read_content()

    def test_capture_does_not_pass_if_content_listing_cannot_be_read(self):
        def fail():
            raise PermissionError("fixture must not be echoed")

        result = capture(NODE, list_store=lambda: "", list_content=fail, read=lambda *_: self.fail("unexpected read"))
        self.assertEqual(result["result"], "STOP")
        self.assertNotIn("fixture", str(result))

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
                inspect_reference(self.reference, row, set(), lambda *_: self.fail("should stop before CRI"))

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
            return {"config": {"digest": self.config}, "layers": [{"digest": d} for d in self.layers]}

        full = capture(NODE, list_store=lambda: listing, list_content=lambda: set(self.layers), read=fake)
        self.assertEqual(full["result"], "PASS")
        self.assertEqual(full["node"], NODE)
        self.assertEqual(set(full["images"]), set(IMAGES))
        self.assertNotIn("fixture-does-not-leak", str(full))
        incomplete = capture(NODE, list_store=lambda: "\n".join(listing.splitlines()[1:]),
                             list_content=lambda: set(self.layers), read=fake)
        self.assertEqual(incomplete["result"], "STOP")
        self.assertEqual(sum(r["result"] == "FAIL" for r in incomplete["images"].values()), 1)


if __name__ == "__main__":
    unittest.main()
