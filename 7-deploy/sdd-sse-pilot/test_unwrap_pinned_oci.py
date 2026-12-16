from dataclasses import replace
import gzip
import hashlib
import io
from pathlib import Path
import tarfile
import tempfile
import unittest
from unittest.mock import patch

from unwrap_pinned_oci import Pin, verify_or_unwrap


class TestOuterWrapper(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.outer = self.root / 'input.tar.gz'
        self.output = self.root / 'output.tar'
        buffet = io.BytesIO()
        with tarfile.open(fileobj=buffet, mode='w') as archive:
            info = tarfile.TarInfo('synthetic-layer')
            info.size = 3
            archive.addfile(info, io.BytesIO(b'abc'))
        self.tar = buffet.getvalue()
        self.gzip = gzip.compress(self.tar, mtime=0)
        self.outer.write_bytes(self.gzip)
        self.pin = Pin(len(self.gzip), hashlib.sha256(self.gzip).hexdigest(),
                       len(self.tar), hashlib.sha256(self.tar).hexdigest())

    def test_verify_only_then_unwrap_exact_tar_without_unpacking_entries(self):
        report = verify_or_unwrap(self.outer, self.pin)
        self.assertEqual(report['mode'], 'verified')
        self.assertEqual(set(self.root.iterdir()), {self.outer})
        report = verify_or_unwrap(self.outer, self.pin, self.output)
        self.assertEqual(report['tarSha256'], self.pin.tar_sha256)
        self.assertEqual(self.output.read_bytes(), self.tar)
        self.assertEqual(set(self.root.iterdir()), {self.outer, self.output})

    def test_rejects_outer_wrong_hash_before_creating_staging_file(self):
        self.outer.write_bytes(bytes([self.gzip[0] ^ 1]) + self.gzip[1:])
        with patch('unwrap_pinned_oci.tempfile.TemporaryDirectory') as stage:
            with self.assertRaisesRegex(ValueError, 'outer gzip SHA-256'):
                verify_or_unwrap(self.outer, self.pin, self.output)
            stage.assert_not_called()

    def test_wrong_tar_hash_or_overrun_leaves_no_output(self):
        for bad in (replace(self.pin, tar_sha256='0' * 64), replace(self.pin, tar_bytes=self.pin.tar_bytes - 1)):
            with self.assertRaisesRegex(ValueError, 'unwrapped tar'):
                verify_or_unwrap(self.outer, bad, self.output)
            self.assertEqual(set(self.root.iterdir()), {self.outer})

    def test_truncated_gzip_with_matching_outer_hash_leaves_no_output(self):
        chopped = self.gzip[:-4]
        self.outer.write_bytes(chopped)
        pin = replace(self.pin, gzip_bytes=len(chopped), gzip_sha256=hashlib.sha256(chopped).hexdigest())
        with self.assertRaises(EOFError):
            verify_or_unwrap(self.outer, pin, self.output)
        self.assertEqual(set(self.root.iterdir()), {self.outer})

    def test_never_overwrites_existing_destination(self):
        self.output.write_bytes(b'preexisting')
        with self.assertRaises(FileExistsError):
            verify_or_unwrap(self.outer, self.pin, self.output)
        self.assertEqual(self.output.read_bytes(), b'preexisting')

    def test_no_overwrite_when_destination_appears_before_publication(self):
        import os
        link = os.link

        def intervene(source, destination):
            destination.write_bytes(b'replacement')
            return link(source, destination)

        with patch('unwrap_pinned_oci.os.link', side_effect=intervene), self.assertRaises(FileExistsError):
            verify_or_unwrap(self.outer, self.pin, self.output)
        self.assertEqual(self.output.read_bytes(), b'replacement')
        self.assertEqual(set(self.root.iterdir()), {self.outer, self.output})


if __name__ == '__main__':
    unittest.main()
