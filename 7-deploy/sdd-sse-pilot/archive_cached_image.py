#!/usr/bin/env python3
"""Export only pinned pilot blobs from local containerd CAS into an OCI archive."""

import argparse
from contextlib import contextmanager
import gzip
import hashlib
import io
import json
import os
from pathlib import Path
import re
import subprocess
import tarfile
import tempfile

from render import IMAGES

TARGETS = ('dotnet', 'access', 'postgres')
INDEX = 'application/vnd.oci.image.index.v1+json'
MANIFESTS = {'application/vnd.oci.image.manifest.v1+json',
             'application/vnd.docker.distribution.manifest.v2+json'}
CTR = ('sudo', '-n', 'k3s', 'ctr', '-n', 'k8s.io', 'content', 'get')
META_LIMIT = 4 * 1024 * 1024


def blob_name(digest):
    if not re.fullmatch(r'sha256:[a-f0-9]{64}', digest):
        raise ValueError('invalid SHA-256 descriptor')
    return 'blobs/' + digest.replace(':', '/')


@contextmanager
def cached_blob(digest):
    blob_name(digest)
    with subprocess.Popen([*CTR, digest], stdout=subprocess.PIPE) as proc:
        try:
            yield proc.stdout
        finally:
            proc.stdout.close()
        if proc.wait(timeout=10) != 0:
            raise ValueError('containerd content is unavailable')


def metadata(read, digest, size=None):
    with read(digest) as stream:
        data = stream.read(META_LIMIT + 1)
    if (len(data) > META_LIMIT or (size is not None and len(data) != size)
            or 'sha256:' + hashlib.sha256(data).hexdigest() != digest):
        raise ValueError('metadata digest or size mismatch')
    return data, json.loads(data)


class DigestReader:
    def __init__(self, stream):
        self.stream = stream
        self.hash = hashlib.sha256()

    def read(self, n):
        data = self.stream.read(n)
        self.hash.update(data)
        return data


def info(name, size):
    t = tarfile.TarInfo(name)
    t.size = size
    t.mode = 0o644
    return t


def write_blob(tar, name, data):
    tar.addfile(info(name, len(data)), io.BytesIO(data))


def write_archive(output, digest, read=cached_blob):
    manifest_raw, manifest = metadata(read, digest)
    if manifest.get('schemaVersion') != 2 or manifest.get('mediaType') not in MANIFESTS:
        raise ValueError('expected a platform manifest, not an index')
    cf = manifest['config']
    config_raw, config = metadata(read, cf['digest'], cf['size'])
    if (config['os'], config['architecture']) != ('linux', 'arm64'):
        raise ValueError('expected linux/arm64 image')
    index = dict(schemaVersion=2, mediaType=INDEX, manifests=[{
        'mediaType': manifest['mediaType'], 'digest': digest, 'size': len(manifest_raw),
        'platform': {'architecture': 'arm64', 'os': 'linux'},
    }])
    # Keep every descriptor and blob intact. Gzip wraps the entire tar; it does
    # not recompress or rename the content-addressed blobs inside the archive.
    index_raw = json.dumps(index, sort_keys=True, separators=(',', ':')).encode() + b'\n'
    with gzip.GzipFile(filename='', mode='wb', fileobj=output, mtime=0, compresslevel=3) as gz:
        with tarfile.open(fileobj=gz, mode='w|', format=tarfile.USTAR_FORMAT) as tar:
            write_blob(tar, 'oci-layout', b'{"imageLayoutVersion":"1.0.0"}\n')
            write_blob(tar, 'index.json', index_raw)
            write_blob(tar, blob_name(digest), manifest_raw)
            write_blob(tar, blob_name(cf['digest']), config_raw)
            seen = {digest, cf['digest']}
            for layer in manifest['layers']:
                pin, size = layer['digest'], layer['size']
                if pin in seen:
                    continue
                seen.add(pin)
                with read(pin) as stream:
                    source = DigestReader(stream)
                    tar.addfile(info(blob_name(pin), size), source)
                    if source.read(1) or 'sha256:' + source.hash.hexdigest() != pin:
                        raise ValueError('layer digest or size mismatch')
    return {'manifest': digest, 'config': cf['digest'], 'layers': len(manifest['layers']),
            'index': 'sha256:' + hashlib.sha256(index_raw).hexdigest()}


def export(output, digest):
    # Atomically publish without overwriting an existing archive. An interrupted
    # export never leaves a normal-looking output path with unverified contents.
    with tempfile.NamedTemporaryFile(prefix='.oci-candidate-', dir=output.parent) as temp:
        result = write_archive(temp, digest)
        result['bytes'] = temp.tell()
        temp.seek(0)
        hash_ = hashlib.sha256()
        for chunk in iter(lambda: temp.read(1024 * 1024), b''):
            hash_.update(chunk)
        result['archiveSha256'] = hash_.hexdigest()
        os.link(temp.name, output)
    return result


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('target', choices=TARGETS)
    p.add_argument('output', type=Path, help='new archive path in operator-owned scratch')
    args = p.parse_args()
    if args.output.exists() or args.output.is_symlink():
        p.error('output already exists')
    digest = IMAGES[args.target].rsplit('@', 1)[1]
    print(json.dumps(export(args.output, digest), separators=(',', ':')))


if __name__ == '__main__':
    main()
