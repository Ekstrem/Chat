#!/usr/bin/env python3
"""Verify or unwrap only pinned DO-168 outer gzip wrappers. Never import or unpack layers."""

import argparse
from contextlib import nullcontext
from dataclasses import dataclass
import gzip
import hashlib
import json
import os
from pathlib import Path
import stat
import tempfile
import zlib


@dataclass(frozen=True)
class Pin:
    gzip_bytes: int
    gzip_sha256: str
    tar_bytes: int
    tar_sha256: str


PINS = {
    'dotnet': Pin(96_185_802, '9ff1277e7d204a7ffa6053322ed6b98d5a30e18aa2693062aaf51c2b64047f8a',
                  267_673_600, 'ccce38e7d8bd5a8951a49a8e0fa86b004e76c15861d359fc9bff0a3f4fd8498c'),
    'access': Pin(96_135_407, '077fa231b6c0218cbc77fed40d2522eabf40544d69826d0153e538b0d899ebfa',
                  267_571_200, 'f89beae174150d43bf8564450d5cf0b4e4eb449bb5ac44fb0f9b8fc841d99242'),
}
CHUNK = 1024 * 1024


def checked_gzip(source, pin):
    info = os.fstat(source.fileno())
    if not stat.S_ISREG(info.st_mode) or info.st_size != pin.gzip_bytes:
        raise ValueError('wrong outer gzip size')
    h = hashlib.sha256()
    size = 0
    for data in iter(lambda: source.read(CHUNK), b''):
        size += len(data)
        if size > pin.gzip_bytes:
            raise ValueError('wrong outer gzip size')
        h.update(data)
    if size != pin.gzip_bytes or h.hexdigest() != pin.gzip_sha256:
        raise ValueError('wrong outer gzip SHA-256 or size')
    source.seek(0)


def checked_tar(source, pin, output=None):
    h = hashlib.sha256()
    size = 0
    with gzip.GzipFile(fileobj=source, mode='rb') as wrapper:
        for data in iter(lambda: wrapper.read(CHUNK), b''):
            size += len(data)
            if size > pin.tar_bytes:
                raise ValueError('unwrapped tar exceeds pinned size')
            h.update(data)
            if output is not None:
                output.write(data)
    if size != pin.tar_bytes or h.hexdigest() != pin.tar_sha256:
        raise ValueError('wrong unwrapped tar SHA-256 or size')


def verify_or_unwrap(source, pin, destination=None):
    source = source.resolve(strict=True)
    if not source.is_file():
        raise ValueError('input must be a regular file')
    if destination is not None:
        destination = destination.parent.resolve(strict=True) / destination.name
        if destination.exists() or destination.is_symlink():
            raise FileExistsError('output already exists')
    with source.open('rb') as stream:
        checked_gzip(stream, pin)
        stage = (tempfile.TemporaryDirectory(prefix='.do168-unwrap-', dir=destination.parent)
                 if destination is not None else nullcontext())
        with stage as tmp:
            if tmp is None:
                checked_tar(stream, pin)
            else:
                candidate = Path(tmp) / 'verified.tar'
                with os.fdopen(os.open(candidate, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600), 'wb') as output:
                    checked_tar(stream, pin, output)
                    output.flush()
                    os.fsync(output.fileno())
                # Same filesystem, atomic no-clobber publication; no second full copy.
                os.link(candidate, destination)
    return {'result': 'PASS', 'scope': 'DO-168/outer-oci-wrapper-only',
            'mode': 'verified' if destination is None else 'unwrapped',
            'gzipBytes': pin.gzip_bytes, 'gzipSha256': pin.gzip_sha256,
            'tarBytes': pin.tar_bytes, 'tarSha256': pin.tar_sha256}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('target', choices=tuple(PINS))
    parser.add_argument('archive', type=Path, help='existing local gzip archive')
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument('--verify-only', action='store_true', help='stream-check both hashes without writing anything')
    mode.add_argument('--output', type=Path, help='new tar in an existing operator-owned staging directory')
    args = parser.parse_args()
    try:
        result = verify_or_unwrap(args.archive, PINS[args.target], args.output)
    except (OSError, ValueError, RuntimeError, EOFError, zlib.error):
        print('{"result":"STOP","scope":"DO-168/outer-oci-wrapper-only","reason":"archive verification or publication failed"}')
        return 1
    print(json.dumps(result, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
