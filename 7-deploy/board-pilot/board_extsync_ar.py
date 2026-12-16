#!/usr/bin/env python3
"""Run the official @AR QueryProbe through the private Windows SSH transport."""

import argparse
import base64
import json
import os
from pathlib import Path
import re
import socket
import subprocess
import sys
import time
from urllib.error import HTTPError
from urllib.request import ProxyHandler, build_opener

HOST = 'orangepi@10.10.30.10'
BOARD = '127.0.0.1:18300'
ROLE = '@AR'
SIGNER = 'chat'


def ticket_path():
    return Path(os.environ['LOCALAPPDATA']) / 'ChatBoardExtsyncDev' / 'ar.jwt'


def check_ticket(token, now):
    try:
        header, payload, _ = token.split('.')
        if not re.fullmatch(r'[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+', token):
            raise ValueError()
        data = json.loads(base64.urlsafe_b64decode(payload + '=' * (-len(payload) % 4)))
        wanted = {'iss': SIGNER, 'aud': SIGNER, 'product': 'Chat', 'kind': 'agent', 'role': ROLE}
        if not isinstance(data, dict) or any(data.get(k) != v for k, v in wanted.items()):
            raise ValueError()
        iat, exp = data['iat'], data['exp']
        if type(iat) is not int or type(exp) is not int or not (iat - 5 <= now < exp <= iat + 300):
            raise ValueError()
        if header != 'eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9':
            raise ValueError()
    except (ValueError, KeyError, TypeError):
        raise RuntimeError('The local @AR ticket is invalid or expired; no authenticated request sent.') from None


def read_ticket():
    path = ticket_path()
    if not path.is_file() or path.is_symlink():
        raise RuntimeError('No local @AR ticket for board-extsync-dev. Do not copy a token from Chat or another board.')
    if path.stat().st_size > 2048:
        raise RuntimeError('Unexpected local @AR ticket format.')
    token = path.read_text(encoding='ascii').strip()
    check_ticket(token, int(time.time()))
    return path, token


def owned_listener(port, pid):
    output = subprocess.check_output(['netstat.exe', '-ano', '-p', 'tcp'], timeout=3)
    return any(len(fields) == 5 and fields[0] == b'TCP'
               and fields[1] == f'127.0.0.1:{port}'.encode()
               and fields[2] == b'0.0.0.0:0' and fields[4] == str(pid).encode()
               for fields in (line.split() for line in output.splitlines()))


def status(base_url, path):
    opener = build_opener(ProxyHandler({}))
    try:
        with opener.open(base_url + path, timeout=4) as response:
            return response.status
    except HTTPError as error:
        with error:
            return error.code


def run(probe, health_only):
    if os.name != 'nt':
        raise RuntimeError('This launcher uses the existing Windows SSH transport.')
    ticket = None if health_only else read_ticket()
    if not health_only and not probe.is_file():
        raise RuntimeError('Build the pinned Release QueryProbe before running it.')

    ssh_key = Path.home() / '.ssh/id_ed25519'
    if not ssh_key.is_file():
        raise RuntimeError('The established SSH identity for the private dev host is not available.')
    with socket.socket() as reservation:
        reservation.bind(('127.0.0.1', 0))
        port = reservation.getsockname()[1]
    base_url = f'http://127.0.0.1:{port}'
    # Keep the bearer out of the transport process as well as arguments and output.
    transport_env = {key: val for key, val in os.environ.items() if key.upper() != 'BOARD_TOKEN'}
    with subprocess.Popen([
        'ssh.exe', '-NT', '-F', 'NUL', '-o', 'BatchMode=yes', '-o', 'IdentitiesOnly=yes',
        '-o', 'StrictHostKeyChecking=yes', '-o', 'ConnectTimeout=5', '-o', 'ExitOnForwardFailure=yes',
        '-i', str(ssh_key), '-L', f'127.0.0.1:{port}:{BOARD}', HOST,
    ], env=transport_env, stdin=subprocess.DEVNULL) as tunnel:
        try:
            deadline = time.monotonic() + 8
            while tunnel.poll() is None and not owned_listener(port, tunnel.pid):
                if time.monotonic() >= deadline:
                    raise RuntimeError('Private SSH listener did not become ready.')
                time.sleep(0.15)
            if tunnel.poll() is not None:
                raise RuntimeError('Private SSH tunnel failed.')
            if status(base_url, '/hc') != 200 or status(base_url, '/api/boards/Chat/my-actions') != 401:
                raise RuntimeError('Private Board health or anonymous denial did not match.')
            print('board-extsync-dev: /hc=200; anonymous my-actions=401', flush=True)
            if health_only:
                return 0
            path, token = ticket
            check_ticket(token, int(time.time()))
            config = dict(os.environ, BOARD_URL=base_url, BOARD_ROLE=ROLE, BOARD_PRODUCT='Chat',
                          BOARD_TOKEN=token, NO_PROXY='127.0.0.1,localhost')
            rc = subprocess.run(['dotnet', str(probe.resolve())], env=config, timeout=90, check=False).returncode
            if rc == 0 and path.is_file() and path.read_text(encoding='ascii').strip() == token:
                path.unlink()
            return rc
        finally:
            if tunnel.poll() is None:
                tunnel.terminate()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument('--health-only', action='store_true', help='check transport without a JWT or queue read')
    mode.add_argument('--probe', type=Path, help='path to the Release Board.QueryProbe.dll from the pinned source')
    args = parser.parse_args()
    try:
        return run(args.probe, args.health_only)
    except (OSError, RuntimeError, UnicodeError, subprocess.SubprocessError) as error:
        # Never pass a request/response body, environment or credential to output.
        print(f'Board launcher: {type(error).__name__}' + (f': {error}' if type(error) is RuntimeError else ''), file=sys.stderr)
        return 2


if __name__ == '__main__':
    sys.exit(main())
