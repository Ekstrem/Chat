#!/usr/bin/env python3
"""Verify a trusted, SHA-pinned DO-168 review ZIP and run its offline Python suite."""

import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import re
import subprocess
import sys
import tempfile
import zipfile

INVENTORY = 'REVIEW-ONLY/inventory.json'
PILOT = '7-deploy/sdd-sse-pilot/'
PHASES = ('base', 'dotnet', 'rust', 'bootstrap')
MAX_BYTES = 8 * 1024 * 1024
PATH_PART = re.compile(r'[A-Za-z0-9._-]+')
RESERVED = {'AUX', 'CON', 'NUL', 'PRN', *(f'{p}{i}' for p in ('COM', 'LPT') for i in range(1, 10))}


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def digest(blob):
    return hashlib.sha256(blob).hexdigest()


def valid_path(name):
    return all(PATH_PART.fullmatch(p) and not p.endswith('.') and p.split('.', 1)[0].upper() not in RESERVED
               for p in name.split('/'))


def verified_files(blob, sha256, draft):
    # The caller supplies the published hash independently; internal hashes alone are not authorization to run code.
    require(len(blob) <= MAX_BYTES and digest(blob) == sha256, 'archive hash or size did not match')
    with zipfile.ZipFile(io.BytesIO(blob)) as archive:
        entries = archive.infolist()
        names = {entry.filename for entry in entries}
        require(len(entries) == len({n.casefold() for n in names}) and INVENTORY in names,
                'missing inventory or duplicate archive paths')
        require(all(valid_path(entry.orig_filename) and entry.orig_filename == entry.filename
                    and entry.create_system == 3 and entry.external_attr >> 16 == 0o100644
                    and entry.compress_type == zipfile.ZIP_STORED for entry in entries)
                and sum(entry.file_size for entry in entries) <= MAX_BYTES, 'unexpected archive member')
        inv = json.loads(archive.read(INVENTORY))
        require((inv['stage'], inv['scope'], inv['deploymentDraft']) == ('review-only', 'chat-sdd-pilot', draft),
                'wrong review stage, scope or draft')
        hashes = inv['files']
        require(isinstance(hashes, dict) and set(hashes) == names - {INVENTORY}, 'inventory does not match archive paths')
        files = {}
        for name, expected in hashes.items():
            data = archive.read(name)
            require(digest(data) == expected, 'archive member hash did not match')
            files[name] = data
    return files


def run_offline(files, *, expected_tests, expected_skips):
    require(0 <= expected_skips < expected_tests, 'expected test and skip counts are invalid')
    with tempfile.TemporaryDirectory(prefix='do168-review-verify-') as tmp:
        pilot = Path(tmp)
        for name, data in files.items():
            if name.startswith(PILOT):
                short = name[len(PILOT):]
                require('/' not in short, 'unexpected nested file in pilot suite')
                (pilot / short).write_bytes(data)
        env = {k: v for k, v in os.environ.items() if not k.upper().startswith(('PYTHON', 'SDD_'))}
        for phase in PHASES:
            output = subprocess.check_output([sys.executable, '-I', '-B', 'render.py', phase], cwd=pilot,
                                             timeout=15, env=env)
            require(output.replace(b'\r\n', b'\n') == files[f'REVIEW-ONLY/{phase}.json'], 'render differs from archive')
        tests = subprocess.run([sys.executable, '-E', '-s', '-B', '-m', 'unittest', '-q'], cwd=pilot,
                               env=env, capture_output=True, check=True, timeout=60)
        observed, = re.findall(rb'^Ran (\d+) tests? in .+$', tests.stderr, re.MULTILINE)
        ok, = re.findall(rb'^OK(?: \(skipped=(\d+)\))?\r?$', tests.stderr, re.MULTILINE)
        require((int(observed), int(ok or b'0')) == (expected_tests, expected_skips), 'test or skip count differs')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('archive', type=Path)
    parser.add_argument('--sha256', required=True, help='published ZIP SHA-256 from the trusted evidence commit')
    parser.add_argument('--draft', required=True)
    parser.add_argument('--expected-tests', type=int, required=True)
    parser.add_argument('--expected-skips', type=int, required=True)
    parser.add_argument('--require-arm64', action='store_true', help='require Linux AArch64 and Python 3.10')
    args = parser.parse_args()
    system, machine = platform.system(), platform.machine()
    try:
        require(re.fullmatch(r'[0-9a-f]{64}', args.sha256) and re.fullmatch(r'[0-9a-f]{40}', args.draft),
                'expected SHA-256 and draft SHA are required')
        require(not args.require_arm64 or ((system, machine) == ('Linux', 'aarch64') and sys.version_info[:2] == (3, 10)),
                'expected Linux AArch64 / Python 3.10')
        with args.archive.open('rb') as stream:
            files = verified_files(stream.read(MAX_BYTES + 1), args.sha256, args.draft)
        run_offline(files, expected_tests=args.expected_tests, expected_skips=args.expected_skips)
    except (OSError, ValueError, TypeError, KeyError, zipfile.BadZipFile, subprocess.SubprocessError):
        print('{"result":"STOP","scope":"review-archive-offline-only"}')
        return 1
    print(json.dumps(dict(result='PASS', scope='review-archive-offline-only', sha256=args.sha256, draft=args.draft,
                          files=len(files), renders=len(PHASES), tests=args.expected_tests, skips=args.expected_skips,
                          platform=system, machine=machine, python=platform.python_version(), liveVerified=False)))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
