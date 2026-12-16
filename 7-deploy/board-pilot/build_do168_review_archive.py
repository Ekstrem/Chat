#!/usr/bin/env python3
"""Assemble the DO-168 review-only ZIP from local, pinned Git objects (no cluster access)."""

import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import zipfile

PLAN = '2aed5120aa9f49029e600231679434461e59f856'
DRAFT = '85f569c36db09869ad89151de22ec764ad352f3e'
RENDER_BASE = '227e34849e8ed040e985a3c40072ce21d995d106'
EVIDENCE = '1451a9d4bbdf4f84c4ab43693ac753907b0378b6'
LOCK = 'b75935499fc4d43ca744c97ba0f88fda898ba729'
BOARD = '5e6f3cc5c3b235cf533a5745c0db5e4cbd18aeef'
REPLAY_EVIDENCE = '00d6770f77b3bb9746ee261ae9884e87f4deb3c3'
SSE_EVIDENCE = '9175f5af53b6d66e5f17a651f78138dc0b12ac5b'
PILOT = '7-deploy/sdd-sse-pilot/'
AUDIT = '7-deploy/board-pilot/audits/'
REPLAY_FIXTURE = '7-deploy/board-pilot/fixtures/legacy-replay/'
ADDENDUM = 'REVIEW-ADDENDUM/'
CARD = '5-tech-backlog/dev-ops/DO-168.md'
INDEX = AUDIT + 'do-168-review-inputs-20261215.md'
LOCK_PATH = AUDIT + 'do-168-image-review-lock.json'
NS = 'chat-sdd-pilot'
PHASES = {'base': 12, 'bootstrap': 11, 'dotnet': 1, 'rust': 1}
KINDS = {'Namespace', 'Deployment', 'Service', 'PersistentVolumeClaim', 'ConfigMap', 'NetworkPolicy'}


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def build(repo, draft, *, include_replay_fixture=False, include_sse_handler=False):
    require(re.fullmatch(r'[0-9a-f]{40}', draft), 'expected a full Git commit SHA')
    require(not (include_replay_fixture and include_sse_handler), 'choose one fixture variant')
    env = dict(os.environ, GIT_NO_LAZY_FETCH='1', GIT_NO_REPLACE_OBJECTS='1')

    def git(*args):
        return subprocess.check_output(['git', '-C', str(repo), *args], env=env, timeout=15)

    def blob(ref, name):
        return git('cat-file', 'blob', f'{ref}:{name}')

    require(git('cat-file', '-t', draft).strip() == b'commit', 'draft is not a commit')
    files = {path: blob(PLAN, path) for path in (CARD, '5-tech-backlog/arch/TE-002.md',
                                                '5-tech-backlog/arch/sdd-sse-rollback-acceptance.md')}
    for path in ('do-168-dotnet-rebuild-candidate.md', 'do-168-dotnet-return-source.md',
                 'do-168-legacy-json-case-20261215.md', 'do-168-te-002-projection-20261215.md',
                 'do-168-review-inputs-20261215.md'):
        files[AUDIT + path] = blob(EVIDENCE, AUDIT + path)
    files[LOCK_PATH] = blob(LOCK, LOCK_PATH)
    require(f'/blob/{EVIDENCE}/{INDEX}'.encode() in files[CARD], 'wrong evidence link in DO plan')

    entries = git('ls-tree', '-r', '-z', draft, '--', PILOT).decode('ascii').strip('\0').split('\0')
    for entry in entries:
        detail, name = entry.split('\t', 1)
        require(detail.split()[:2] in (['100644', 'blob'], ['100755', 'blob'])
                and re.fullmatch(re.escape(PILOT) + r'[A-Za-z0-9_-]+\.(?:md|py|sql)', name),
                'unexpected draft entry; review package contents before changing packaging rules')
        files[name] = blob(draft, name)

    # Never execute a renderer supplied by an arbitrary revision. Changing it
    # requires separately reviewing and updating this fixed baseline.
    renderer = blob(RENDER_BASE, PILOT + 'render.py')
    require(files[PILOT + 'render.py'] == renderer, 'renderer differs from reviewed baseline')
    pins = {item['reference'] for item in json.loads(files[LOCK_PATH])['images'].values()}
    observed_images = set()
    with tempfile.TemporaryDirectory(prefix='do168-review-render-') as tmp:
        program = Path(tmp) / 'render.py'
        program.write_bytes(renderer)
        for phase, count in PHASES.items():
            data = subprocess.check_output([sys.executable, '-I', '-B', str(program), phase], cwd=tmp, timeout=10)
            data = data.replace(b'\r\n', b'\n')
            items = json.loads(data)['items']
            require(len(items) == count, 'unexpected manifest count')
            for item in items:
                kind, metadata = item['kind'], item['metadata']
                require(kind in KINDS and (metadata['name'] == NS if kind == 'Namespace'
                                           else metadata.get('namespace') == NS), 'object outside pilot scope')
                if kind == 'Deployment':
                    spec = item['spec']
                    container, = spec['template']['spec']['containers']
                    require(type(spec['replicas']) is int and spec['replicas'] == 0
                            and container['imagePullPolicy'] == 'Never' and container['image'] in pins,
                            'deployment is not inert or uses an unpinned reference')
                    observed_images.add(container['image'])
            files[f'REVIEW-ONLY/{phase}.json'] = data
    require(len(pins) == 4 and observed_images == pins, 'render and OCI-lock pins differ')

    files['REVIEW-ONLY/README.txt'] = (
        b'DO-168 review-only inputs; not deployment or approval evidence. TE-002 is an architectural brief.\n'
        b'Do not apply these renders before joint review of the two author plans. No images or live credentials.\n'
        b'Snapshot verification compares the pre-start PVC and ConfigMap identities with both rollback phases.\n'
    )
    inventory = dict(stage='review-only', doPlan=PLAN, deploymentDraft=draft, archiveLockCommit=LOCK,
                     scope=NS, objects=PHASES['base'] + PHASES['dotnet'] + PHASES['rust'],
                     bootstrapObjects=PHASES['bootstrap'], evidenceCommit=EVIDENCE, evidenceIndex=INDEX,
                     boardProjectionEvidenceCommit=BOARD)
    if include_replay_fixture or include_sse_handler:
        # Keep the original Board-linked evidence index and companion files byte-for-byte.
        # This newer evidence and the synthetic fixture are deliberately separate.
        evidence = SSE_EVIDENCE if include_sse_handler else REPLAY_EVIDENCE
        paths = (AUDIT + 'do-168-legacy-json-case-20261215.md', AUDIT + 'do-168-dotnet-return-source.md',
                 AUDIT + 'do-168-dotnet-return-source.json', REPLAY_FIXTURE + 'Probe.csproj',
                 REPLAY_FIXTURE + 'Program.cs', REPLAY_FIXTURE + 'run_fixture.py')
        if include_sse_handler:
            paths += (REPLAY_FIXTURE + 'EndpointFixture.cs',)
        for path in paths:
            files[ADDENDUM + path] = blob(evidence, path)
        files[ADDENDUM + 'README.txt'] = (
            f'Source-only replay/backfill evidence from Git {evidence}.\n'
            f'Open {AUDIT}do-168-legacy-json-case-20261215.md here for observations and usage.\n'
            f'Fixture path in this addendum: {REPLAY_FIXTURE}run_fixture.py.\n'
            'Use this addendum as the working directory for the documented fixture command.\n'
            'The optional fixture requires the pinned local OCI archive and disposable loopback tools.\n'
            'No images, credentials, binaries, or live replay evidence. This does not replace the Board-linked index.\n'
        ).encode()
        if include_sse_handler:
            files[ADDENDUM + 'README.txt'] += (
                b'The optional in-process SSE mode requires the PDB-matched local Git object. '
                b'It does not start an HTTP server or test live SSE.\n'
            )
        inventory['replayAddendumCommit'] = evidence
    inventory['files'] = {k: sha256(v) for k, v in sorted(files.items())}
    files['REVIEW-ONLY/inventory.json'] = (json.dumps(inventory, indent=2) + '\n').encode()
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, 'w', compression=zipfile.ZIP_STORED) as archive:
        for name, data in sorted(files.items()):
            entry = zipfile.ZipInfo(name, date_time=(2020, 1, 1, 0, 0, 0))
            entry.create_system = 3  # Stable on Windows and Linux.
            entry.external_attr = 0o100644 << 16
            archive.writestr(entry, data)
    return buffer.getvalue(), len(inventory['files'])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--repo', type=Path, default=Path('.'))
    parser.add_argument('--draft', default=DRAFT, help='trusted draft commit SHA; renderer must match baseline')
    fixtures = parser.add_mutually_exclusive_group()
    fixtures.add_argument('--include-replay-fixture', action='store_true',
                          help='include the original pinned source-only replay addendum')
    fixtures.add_argument('--include-sse-handler', action='store_true',
                          help='include the pinned replay addendum with the optional in-process SSE mode')
    parser.add_argument('output', type=Path, help='new ZIP file; existing files are not overwritten')
    args = parser.parse_args()
    data, count = build(args.repo, args.draft, include_replay_fixture=args.include_replay_fixture,
                        include_sse_handler=args.include_sse_handler)
    with args.output.open('xb') as f:
        f.write(data)
    print(f'{args.output.name}: {len(data)} bytes; SHA-256 {sha256(data)}; {count} inventoried files')


if __name__ == '__main__':
    main()
