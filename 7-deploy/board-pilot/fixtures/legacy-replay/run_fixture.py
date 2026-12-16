#!/usr/bin/env python3
"""Run exact legacy DLLs in a disposable local PostgreSQL fixture; no service or cluster."""

import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import secrets
import shutil
import socket
import struct
import subprocess
import tarfile
import tempfile

ARCHIVE_SHA256 = '9ff1277e7d204a7ffa6053322ed6b98d5a30e18aa2693062aaf51c2b64047f8a'
MANIFEST_SHA256 = 'e211e8a2a7ca2b36c348b2a646db70f9bec65cdbdfad566c71753795ac27e6fb'
ENDPOINT_REV = 'ddc4fd96cf363fabf574dfa49287597e6698b17a'
ENDPOINT_PATH = 'src/Messages.Api/Notifications/NotificationStreamEndpoint.cs'
ENDPOINT_PDB_SHA256 = 'aa25da2761dfd1267a0f12c34a34f0ad1b5b6b77e309c1d2872e3ac333c9e07b'
KEY_DLLS = {
    'Messages.Storage.dll': '4203b8cc23b564eb9eb4aa6588604bdca6bd8f6a0ef8c37c94604c5827731af2',
    'Messages.InternalContracts.dll': '6a4855c8b6ec7c38ed28a5c931bd8277729efaba008c72593cd07b4a24c4c92e',
    'Npgsql.dll': '1186a2b2cf826a65850159c25ee2a072d481b98eb48daa4a505ea3a0c8f6fb2b',
    'Npgsql.EntityFrameworkCore.PostgreSQL.dll': 'e0a329c94ca198007947d38e89b38fa7f332e65b8a63a2035d06143e759b7d3c',
    'Microsoft.EntityFrameworkCore.dll': 'a54a559c5b4c5569e6c6bf8a6e6cb3001651e188eb0feae6f3b73a281dde1b0f',
    'Microsoft.EntityFrameworkCore.Relational.dll': 'ef8c53753b7853b37054a7ff5855cc7b3d36692810ac303bb0639bd063c80bb0',
    'Chat.Shared.dll': 'f7d753f8f891821894b553c0792752665bd0c18608c0a408cd90e0132252f7e8',
}
PREFIX = 'do168-replay-sql-'


def sha256(path):
    digest = hashlib.sha256()
    with path.open('rb') as stream:
        for buf in iter(lambda: stream.read(1024 * 1024), b''):
            digest.update(buf)
    return digest.hexdigest()


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def dlls(archive_path, destination):
    require(sha256(archive_path) == ARCHIVE_SHA256, 'expected the pinned legacy OCI archive')
    files = {}
    with tarfile.open(archive_path, 'r:*') as archive:
        with archive.extractfile('blobs/sha256/' + MANIFEST_SHA256) as raw:
            manifest = raw.read()
        require(hashlib.sha256(manifest).hexdigest() == MANIFEST_SHA256, 'wrong manifest')
        for layer in json.loads(manifest)['layers']:
            with archive.extractfile('blobs/' + layer['digest'].replace(':', '/')) as data, \
                    tarfile.open(fileobj=data, mode='r|*') as tar:
                for entry in tar:
                    path = PurePosixPath(entry.name)
                    if path.parent.as_posix() != 'app' or not re.fullmatch(r'[A-Za-z0-9._-]+\.dll', path.name):
                        continue
                    require(entry.isfile() and path.name not in files, 'unexpected duplicate or non-file DLL')
                    with tar.extractfile(entry) as stream:
                        binary = stream.read()
                    # The exact ARM64 web entry assembly is not started. Dependencies
                    # for this fixture are the managed, x64-loadable PE candidates.
                    if binary.startswith(b'MZ'):
                        off = struct.unpack_from('<I', binary, 0x3c)[0]
                        require(binary[off:off+4] == b'PE\x00\x00', 'malformed PE')
                        if struct.unpack_from('<H', binary, off+4)[0] == 0x14c:
                            files[path.name] = binary
    require(set(KEY_DLLS) <= files.keys() and 'Messages.Api.dll' not in files, 'wrong fixture DLL set')
    require(all(hashlib.sha256(files[n]).hexdigest() == h for n, h in KEY_DLLS.items()), 'wrong key DLL hash')
    destination.mkdir()
    for name, binary in files.items():
        with (destination / name).open('xb') as stream:
            stream.write(binary)
    return {name: hashlib.sha256(binary).hexdigest() for name, binary in files.items()}


def endpoint_source(repo):
    env = dict(os.environ, GIT_NO_LAZY_FETCH='1', GIT_NO_REPLACE_OBJECTS='1')
    blob = subprocess.check_output(['git', '-C', str(repo), 'cat-file', 'blob', f'{ENDPOINT_REV}:{ENDPOINT_PATH}'],
                                   env=env, timeout=15)
    lf = blob.replace(b'\r\n', b'\n')
    matching = [b for b in {blob, lf, lf.replace(b'\n', b'\r\n')}
                if hashlib.sha256(b).hexdigest() == ENDPOINT_PDB_SHA256]
    require(len(matching) == 1, 'legacy SSE source does not match the archived PDB document')
    return matching[0]


def execute(archive, pg_bin, dotnet, *, sse_repo=None):
    sse = endpoint_source(sse_repo) if sse_repo is not None else None
    suffix = '.exe' if os.name == 'nt' else ''
    pg_tools = {name: (pg_bin / (name + suffix)).resolve(strict=True)
                for name in ('initdb', 'pg_ctl', 'psql', 'postgres')}
    sources = Path(__file__).resolve().parent
    parent = Path(tempfile.gettempdir()).resolve(strict=True)
    root = Path(tempfile.mkdtemp(prefix=PREFIX, dir=parent)).resolve(strict=True)
    data = root / 'pgdata'
    password = root / 'init-password'
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith(('PG', 'DO168_FIXTURE_'))}
    env.update(DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1')

    def pg(name, *args, **kwargs):
        return subprocess.run([str(pg_tools[name]), *map(str, args)], cwd=root, env=env,
                              check=True, timeout=30, **kwargs)

    try:
        for name in ('Probe.csproj', 'Program.cs'):
            shutil.copyfile(sources / name, root / name)
        build_args = []
        if sse is not None:
            shutil.copyfile(sources / 'EndpointFixture.cs', root / 'EndpointFixture.cs')
            (root / 'NotificationStreamEndpoint.cs').write_bytes(sse)
            build_args.append('-p:IncludeSseHandler=true')
        hashes = dlls(archive, root / 'lib')
        nuget = root / 'NuGet.Config'
        nuget.write_text('<configuration><packageSources><clear /></packageSources></configuration>\n', encoding='utf-8')
        subprocess.run([str(dotnet), 'build', 'Probe.csproj', '--nologo', '-v:q', '--configfile', str(nuget), *build_args],
                       cwd=root, env=env, check=True, timeout=45)
        build = root / 'bin' / 'Debug' / 'net8.0'
        # Check both locations available to the loader; no recompiled storage DLLs.
        for name, digest in hashes.items():
            require(sha256(build / 'lib' / name) == digest, 'fixture output DLL changed')
            local = build / name
            require(not local.is_file() or sha256(local) == digest, 'reference output DLL changed')

        with socket.socket() as test:
            test.bind(('127.0.0.1', 0))
            port = test.getsockname()[1]
        secret = 'disposable-replay-' + secrets.token_hex(24)
        fd = os.open(password, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
        with os.fdopen(fd, 'w', encoding='ascii') as stream:
            stream.write(secret + '\n')
        pg('initdb', '-D', data, '-U', 'do168_fixture_admin', '--pwfile', password,
           '-A', 'scram-sha-256', '--no-locale', '--encoding=UTF8', capture_output=True)
        password.unlink()
        env.update(PGPASSWORD=secret, PGCONNECT_TIMEOUT='2')
        with (root / 'pg-ctl.log').open('ab') as log:
            pg('pg_ctl', '-D', data, '-l', root / 'postgres.log', '-o',
               f'-h 127.0.0.1 -p {port} -c unix_socket_directories=', '-w', '-t', '12', 'start', stdout=log, stderr=log)
        pg('psql', '-X', '-qAtw', '-v', 'ON_ERROR_STOP=1', '-h', '127.0.0.1', '-p', port,
           '-U', 'do168_fixture_admin', '-d', 'postgres', '-c', 'CREATE DATABASE do168_legacy_replay_fixture;')
        subprocess.run([str(dotnet), str(build / 'Probe.dll')], cwd=root,
                       env=dict(env, DO168_FIXTURE_PORT=str(port), DO168_FIXTURE_PASSWORD=secret),
                       check=True, timeout=25)
    finally:
        if (data / 'postmaster.pid').exists():
            with (root / 'pg-ctl.log').open('ab') as log:
                pg('pg_ctl', '-D', data, '-w', '-t', '12', '-m', 'fast', 'stop', stdout=log, stderr=log)
        if ((data / 'postmaster.pid').exists() or root.resolve(strict=True) != root
                or root.parent != parent or not root.name.startswith(PREFIX)):
            raise RuntimeError(f'fixture identity or shutdown unclear; retained {root}')
        shutil.rmtree(root)
    with socket.socket() as test:
        test.settimeout(1)
        require(test.connect_ex(('127.0.0.1', port)) != 0, 'fixture port still listening')
    print('Disposable PostgreSQL stopped; no application host, HTTP or Kubernetes calls')


if __name__ == '__main__':
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--archive', type=Path, required=True, help='local verified e211... OCI archive')
    p.add_argument('--pg-bin', type=Path, required=True, help='trusted local PostgreSQL binaries')
    p.add_argument('--dotnet', type=Path, required=True, help='trusted local .NET SDK executable')
    p.add_argument('--sse-repo', type=Path, help='also test the SSE handler from the fixed PDB-matched local Git blob')
    a = p.parse_args()
    execute(a.archive.resolve(strict=True), a.pg_bin.resolve(strict=True), a.dotnet.resolve(strict=True),
            sse_repo=a.sse_repo.resolve(strict=True) if a.sse_repo is not None else None)
