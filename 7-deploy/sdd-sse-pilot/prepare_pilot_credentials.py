#!/usr/bin/env python3
"""Prepare private files for the reviewed synthetic pilot; never call Kubernetes."""

import argparse
import base64
import hashlib
import hmac
import json
import os
from pathlib import Path
import secrets
import stat
import sys
import tempfile
import time

from check_sse_ready import CONTROL_PRODUCT, PRODUCT, ROLE
from render import NS

PREFIX = 'do168-credentials-'
PURPOSE = 'chat-sdd-pilot/do-168'
SERVICE_TTL = 7200
PROBE_TTL = 900


def b64(data):
    return base64.urlsafe_b64encode(data).rstrip(b'=').decode('ascii')


def encode_json(value):
    return json.dumps(value, separators=(',', ':')).encode('utf-8')


def token(key, *, purpose, now):
    product, role, kind, ttl = {
        'access-service': (PRODUCT, '@service', 'service', SERVICE_TTL),
        'probe': (PRODUCT, ROLE, 'agent', PROBE_TTL),
        'control': (CONTROL_PRODUCT, ROLE, 'agent', PROBE_TTL),
    }[purpose]
    if not isinstance(key, str) or len(key.encode('utf-8')) < 32:
        raise ValueError('invalid pilot signing key')
    body = {
        'iss': 'chat', 'aud': 'chat', 'product': product, 'role': role, 'kind': kind,
        'iat': now, 'exp': now + ttl,
    }
    raw = b64(encode_json({'alg': 'HS256', 'typ': 'JWT'})) + '.' + b64(encode_json(body))
    # Both servers use the literal UTF-8 bytes of the Secret value.
    return raw + '.' + b64(hmac.new(key.encode('utf-8'), raw.encode('ascii'), hashlib.sha256).digest())


def secret(name, data):
    return {'apiVersion': 'v1', 'kind': 'Secret', 'type': 'Opaque',
            'metadata': {'namespace': NS, 'name': name, 'annotations': {'sdd.chat/purpose': PURPOSE}},
            'stringData': data}


def credentials(now, random_value=secrets.token_urlsafe):
    values = [random_value(32) for _ in range(4)]
    if len(set(values)) != 4:
        raise ValueError('pilot credentials must be distinct')
    admin, messages, access, key = values
    return (secret('sdd-db', {'admin': admin, 'messages': messages, 'access': access}),
            secret('sdd-auth', {'signing-key': key,
                                'access-service': token(key, purpose='access-service', now=now)}))


def write_private(path, data):
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600)
    with os.fdopen(fd, 'wb') as stream:
        stream.write(data)


def read_signing_key(folder):
    if folder.parent != Path('/tmp') or not folder.name.startswith(PREFIX):
        raise ValueError('not an isolated pilot credential directory')
    meta = folder.lstat()
    if not stat.S_ISDIR(meta.st_mode) or meta.st_uid != os.getuid() or meta.st_mode & 0o077:
        raise ValueError('credential directory is not private')
    fd = os.open(folder / 'sdd-auth.json', os.O_RDONLY | os.O_NOFOLLOW)
    with os.fdopen(fd, 'rb') as stream:
        meta = os.fstat(stream.fileno())
        if not stat.S_ISREG(meta.st_mode) or meta.st_uid != os.getuid() or meta.st_mode & 0o077:
            raise ValueError('credential file is not private')
        spec = json.loads(stream.read(4096))
    m = spec['metadata']
    if (spec['kind'], m['namespace'], m['name'], m['annotations']['sdd.chat/purpose']) != (
            'Secret', NS, 'sdd-auth', PURPOSE):
        raise ValueError('not a synthetic pilot secret')
    return spec['stringData']['signing-key']


def main():
    p = argparse.ArgumentParser(description=__doc__)
    sub = p.add_subparsers(dest='operation', required=True)
    sub.add_parser('init')
    sub.add_parser('probe').add_argument('directory', type=Path)
    args = p.parse_args()
    if not sys.platform.startswith('linux'):
        p.error('credential files must be made on an isolated Linux operator host')
    now = int(time.time())
    folder = None
    try:
        if args.operation == 'init':
            folder = Path(tempfile.mkdtemp(prefix=PREFIX, dir='/tmp'))
            for spec in credentials(now):
                write_private(folder / (spec['metadata']['name'] + '.json'), encode_json(spec) + b'\n')
            print(folder)
        else:
            key = read_signing_key(args.directory)
            target = args.directory / f'probe-{now}.env'
            own, ctl = (token(key, purpose=p, now=now) for p in ('probe', 'control'))
            write_private(target, f'SDD_PROBE_JWT={own}\nSDD_OTHER_PRODUCT_JWT={ctl}\n'.encode('ascii'))
            print(target)
    except (OSError, KeyError, TypeError, ValueError):
        if folder is not None:
            print(f'Partial private bundle, do not apply: {folder}', file=sys.stderr)
        print('STOP: private pilot credentials could not be prepared', file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
