import hashlib
import io
import json
import subprocess
import sys
import unittest
from unittest.mock import patch

from check_local_images import (CONTENT, CTR, READY, capture, checked_blob, inspect_reference, read_content,
                                require_ready_snapshot, verify_layer_stream)
from render import IMAGES, NODE


def encoded(obj):
    return json.dumps(obj, separators=(',', ':')).encode()


def digest_of(data):
    return 'sha256:' + hashlib.sha256(data).hexdigest()


class ImagePreflight(unittest.TestCase):
    payloads = (b'first synthetic layer', b'second synthetic layer')
    layers = tuple(map(digest_of, payloads))
    media = "application/vnd.oci.image.manifest.v1+json"

    def blobs(self, *, architecture='arm64', layers=None, config_size_delta=0, diff_ids=None):
        cfg = encoded({'os': 'linux', 'architecture': architecture,
                       'rootfs': {'type': 'layers', 'diff_ids': self.layers if diff_ids is None else diff_ids}})
        spec = encoded({'schemaVersion': 2, 'mediaType': self.media,
                        'config': {'digest': digest_of(cfg), 'size': len(cfg) + config_size_delta},
                        'layers': [{'digest': d, 'size': len(blob)} for d, blob in zip(self.layers, self.payloads)]
                        if layers is None else layers})
        return spec, cfg

    def setUp(self):
        self.manifest_data, self.config_data = self.blobs()
        self.digest, self.config = map(digest_of, (self.manifest_data, self.config_data))
        self.reference = 'localhost/pilot@' + self.digest

    def probe(self, *, architecture='arm64', image_id='same', manifest=True, listing=None, content=None, layers=None,
              config_size_delta=0, diff_ids=None, mutate=None, layer_reader=None):
        spec, cfg = self.blobs(architecture=architecture, layers=layers, config_size_delta=config_size_delta,
                               diff_ids=diff_ids)
        pin, config_pin = map(digest_of, (spec, cfg))
        ref = 'localhost/pilot@' + pin

        def fake(*command):
            action, arg = command[-2:]
            if action == "inspecti":
                self.assertEqual(arg, ref)
                if image_id is None:
                    raise subprocess.CalledProcessError(1, command)
                return encoded({"status": {"id": config_pin if image_id == 'same' else image_id}})
            self.assertEqual(action, "get")
            if arg == pin:
                if not manifest:
                    raise subprocess.CalledProcessError(1, command)
                return spec + (b' ' if mutate == 'manifest' else b'')
            self.assertEqual(arg, config_pin)
            return cfg.replace(b'arm64', b'amd64') if mutate == 'config' else cfg
        if listing is None:
            listing = f"REF TYPE DIGEST SIZE\n{ref}   {self.media}  {pin}    9 MiB"
        return inspect_reference(ref, listing, set(self.layers) if content is None else content, fake,
                                 layer_reader=layer_reader)

    def test_exact_resolution(self):
        self.assertEqual(self.probe(), dict(result="PASS", reference=self.reference, targetMediaType=self.media,
                                            targetDigest=self.digest, configDigest=self.config, criImageId=self.config,
                                            metadataDigestsVerified=True, layersListed=2, layerBlobsVerified=0,
                                            snapshotterReadiness='not-checked'))

    def test_snapshot_readiness_requires_one_exact_ready_ref_not_exit_zero(self):
        ref = IMAGES['rust']
        expected = (*READY, '--snapshotter', 'overlayfs', '--quiet', 'name=='+ref)
        seen = []

        def fake(*args):
            seen.append(args)
            return output

        output = (ref+'\n').encode()
        require_ready_snapshot(fake, ref, 'overlayfs')
        self.assertEqual(seen, [expected])
        for output in (b'', b'false\n', (ref+'\n'+ref+'\n').encode(), (ref+'\n'+IMAGES['dotnet']+'\n').encode(),
                       ref.rsplit('@', 1)[0].encode()+b':latest\n'):
            with self.subTest(output=output), self.assertRaisesRegex(ValueError, 'no unique ready exact reference'):
                require_ready_snapshot(fake, ref, 'overlayfs')

    def test_unreviewed_snapshotter_arguments_fail_before_runtime(self):
        for snapshotter, layer_reader in (('overlayfs', None), ('', lambda *_: None),
                                          ('--unpack', lambda *_: None)):
            result = capture(NODE, snapshotter=snapshotter, layer_reader=layer_reader,
                             list_store=lambda: self.fail('unexpected runtime call'))
            self.assertEqual(result['result'], 'STOP')

    def test_strict_preflight_reads_every_declared_layer(self):
        seen = []

        def verify(pin, size):
            seen.append(pin)
            checked_blob(pin, size, io.BytesIO(dict(zip(self.layers, self.payloads))[pin]).read)

        self.assertEqual(self.probe(layer_reader=verify)['layerBlobsVerified'], 2)
        self.assertEqual(seen, list(self.layers))

    def test_listing_and_config_do_not_cover_bad_layer_bytes(self):
        for data in (self.payloads[0][:-1], self.payloads[0] + b'x', b'x' * len(self.payloads[0])):
            with self.subTest(data=data), self.assertRaisesRegex(ValueError, 'layer blobs unavailable or not byte-verified'):
                self.probe(layer_reader=lambda pin, size: checked_blob(pin, size, io.BytesIO(data).read))

    @unittest.skipUnless(sys.platform == 'linux', 'runtime stream uses Linux pipe selector')
    def test_layer_command_streams_exact_bytes_and_requires_zero_exit(self):
        data = self.payloads[0]
        for code in (0, 3):
            def start(argv, **kwargs):
                self.assertEqual(argv, (*CTR, self.layers[0]))
                return subprocess.Popen([sys.executable, '-c',
                                         f'import sys; sys.stdout.buffer.write({data!r}); sys.exit({code})'], **kwargs)

            if code == 0:
                verify_layer_stream(self.layers[0], len(data), start=start, timeout=5)
            else:
                with self.assertRaisesRegex(ValueError, 'did not exit successfully'):
                    verify_layer_stream(self.layers[0], len(data), start=start, timeout=5)

    @unittest.skipUnless(sys.platform == 'linux', 'runtime stream uses Linux pipe selector')
    def test_layer_command_deadline_terminates_and_reaps_quiet_child(self):
        launched = []

        def start(argv, **kwargs):
            self.assertEqual(argv, (*CTR, self.layers[0]))
            proc = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(20)'], **kwargs)
            launched.append(proc)
            return proc

        with self.assertRaises(TimeoutError):
            verify_layer_stream(self.layers[0], len(self.payloads[0]), start=start, timeout=.2)
        self.assertIsNotNone(launched[0].poll())

    def test_same_readable_manifest_or_same_length_config_cannot_hide_byte_drift(self):
        for field in ('manifest', 'config'):
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, 'not byte-verified'):
                self.probe(mutate=field)

    def test_config_descriptor_size_checked_even_with_matching_hash(self):
        with self.assertRaisesRegex(ValueError, 'not byte-verified'):
            self.probe(config_size_delta=1)

    def test_config_rootfs_must_describe_all_layers(self):
        for diff_ids in ([], self.layers[:1], ('bogus', 'bogus')):
            with self.subTest(diff_ids=diff_ids), self.assertRaisesRegex(ValueError, 'malformed layer descriptors'):
                self.probe(diff_ids=diff_ids)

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
        pins = {name: f'localhost/{name}@{self.digest}' for name in IMAGES}
        listing = "\n".join(f"{ref} {self.media} {self.digest}" for ref in pins.values())

        def fake(*command):
            if command[:len(READY)] == READY:
                self.assertEqual(command[len(READY):-1], ('--snapshotter', 'overlayfs', '--quiet'))
                return (command[-1].removeprefix('name==')+'\n').encode()
            if command[-2] == "inspecti":
                return encoded({"status": {"id": self.config}, "raw": "fixture-does-not-leak"})
            if command[-1] == self.config:
                return self.config_data
            self.assertEqual(command[-1], self.digest)
            return self.manifest_data

        with patch('check_local_images.IMAGES', pins):
            full = capture(NODE, list_store=lambda: listing, list_content=lambda: set(self.layers), read=fake)
            incomplete = capture(NODE, list_store=lambda: "\n".join(listing.splitlines()[1:]),
                                 list_content=lambda: set(self.layers), read=fake)
            ready = capture(NODE, list_store=lambda: listing, list_content=lambda: set(self.layers), read=fake,
                            layer_reader=lambda *_: None, snapshotter='overlayfs')
            def no_snapshot(*args):
                return b'' if args[:len(READY)] == READY else fake(*args)
            not_ready = capture(NODE, list_store=lambda: listing, list_content=lambda: set(self.layers), read=no_snapshot,
                                layer_reader=lambda *_: None, snapshotter='overlayfs')
        self.assertEqual(full["result"], "PASS")
        self.assertEqual(full['layerVerification'], 'listing-only')
        self.assertEqual(full["node"], NODE)
        self.assertEqual(set(full["images"]), set(IMAGES))
        self.assertNotIn("fixture-does-not-leak", str(full))
        self.assertEqual(incomplete["result"], "STOP")
        self.assertEqual(sum(r["result"] == "FAIL" for r in incomplete["images"].values()), 1)
        self.assertEqual((ready['result'], ready['snapshotter']), ('PASS', 'overlayfs'))
        self.assertTrue(all(r['snapshotterReadiness']=='ready' for r in ready['images'].values()))
        self.assertEqual(not_ready['result'], 'STOP')


if __name__ == "__main__":
    unittest.main()
