import hashlib
import io
import json
import tarfile
import unittest

import archive_cached_image as exporter


class TestCachedImageArchive(unittest.TestCase):
    def fixture(self, arch='arm64', media='application/vnd.docker.distribution.manifest.v2+json'):
        blobs = {}

        def add(data):
            digest = 'sha256:' + hashlib.sha256(data).hexdigest()
            blobs[digest] = data
            return {'digest': digest, 'size': len(data)}

        layer = add(b'original layer bytes')
        config = add(json.dumps({'os': 'linux', 'architecture': arch}).encode())
        manifest = add(json.dumps({
            'schemaVersion': 2, 'mediaType': media, 'config': config, 'layers': [layer],
        }).encode())
        return blobs, manifest, config, layer

    def test_preserves_manifest_and_blob_bytes(self):
        blobs, manifest, config, layer = self.fixture()
        output = io.BytesIO()
        result = exporter.write_archive(output, manifest['digest'], lambda d: io.BytesIO(blobs[d]))
        self.assertEqual(result['config'], config['digest'])
        output.seek(0)
        with tarfile.open(fileobj=output) as t:
            index = json.load(t.extractfile('index.json'))
            self.assertEqual(index['manifests'][0]['digest'], manifest['digest'])
            self.assertEqual(index['manifests'][0]['mediaType'], 'application/vnd.docker.distribution.manifest.v2+json')
            for d in (manifest, config, layer):
                pin = d['digest']
                self.assertEqual(t.extractfile(exporter.blob_name(pin)).read(), blobs[pin])

    def test_rejects_index_and_wrong_platform(self):
        for kwargs in ({'arch': 'amd64'}, {'media': exporter.INDEX}):
            blobs, manifest, _, _ = self.fixture(**kwargs)
            out = io.BytesIO()
            with self.assertRaises(ValueError):
                exporter.write_archive(out, manifest['digest'], lambda d: io.BytesIO(blobs[d]))
            self.assertEqual(out.getvalue(), b'')

    def test_rejects_changed_layer_same_length(self):
        blobs, manifest, _, layer = self.fixture()
        blobs[layer['digest']] = b'X' * layer['size']
        with self.assertRaisesRegex(ValueError, 'layer digest'):
            exporter.write_archive(io.BytesIO(), manifest['digest'], lambda d: io.BytesIO(blobs[d]))


if __name__ == '__main__':
    unittest.main()
