#!/usr/bin/env python3
"""Opt-in regression of journal_witness.sql on a new local loopback database."""

import argparse
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
import tempfile
from uuid import UUID

from compare_journal import validate


PROBE = Path(__file__).with_name('journal_witness.sql').resolve()
PREFIX = 'do168-synthetic-postgres-'


def uid(n):
    return str(UUID(int=n))


def exercise(query):
    query('CREATE DATABASE messages_sdd;', database='postgres')
    query('''CREATE SCHEMA "ReadModel";
      CREATE TABLE "ReadModel"."integration_events" (
        "Id" uuid PRIMARY KEY, "Sequence" bigint UNIQUE NOT NULL, "Payload" jsonb NOT NULL);''')
    product, address = "Sdd'Fixture", "@Recipient@Sdd'Fixture"
    system_id = query('SELECT system_identifier FROM pg_catalog.pg_control_system();')
    a, b = uid(2), uid(3)
    a_event, b_event = uid(4), uid(5)
    base = dict(run_id=uid(1), system_id=system_id, product=product, recipient=address,
                message_a=a, message_b=b, event_a=a_event)

    def insert(event, position, msg, *, pascal=False, recipient=address, **override):
        pointer = dict(messageId=msg, eventId=event, product=product, to=recipient,
                       eventType='chat.message-addressed.v1')
        if pascal:
            pointer = {k[0].upper() + k[1:]: v for k, v in pointer.items()}
        pointer.update(override)
        literal = json.dumps(pointer).replace("'", "''")
        query(f'''INSERT INTO "ReadModel"."integration_events" VALUES ('{event}', {position}, '{literal}');''')

    def remove(event):
        query(f'''DELETE FROM "ReadModel"."integration_events" WHERE "Id" = '{event}';''')

    def witness(**override):
        variables = [f'{key}={value}' for key, value in {**base, **override}.items()]
        cmd = [part for var in variables for part in ('-v', var)] + ['-f', str(PROBE)]
        text = query(args=cmd)
        return json.loads(text) if text else None

    def require_invalid(doc, label):
        try:
            validate(doc)
        except ValueError:
            return
        raise AssertionError(f'accepted invalid fixture: {label}')

    def original_B():
        doc = witness()
        validate(doc)
        assert doc['events'][1]['eventId'] == b_event and doc['events'][1]['sequence'] == 16

    insert(a_event, 11, a, pascal=True)
    require_invalid(witness(), 'missing B')
    insert(b_event, 16, b)
    insert(uid(6), 17, b, recipient='@Other@SddFixture')
    original_B()
    require_invalid(witness(system_id=str(int(system_id) + 1)), 'wrong PostgreSQL identity')
    require_invalid(witness(event_a=a), 'wrong cursor type')

    insert(uid(7), 21, b, pascal=True)
    require_invalid(witness(), 'duplicate B')
    remove(uid(7))
    insert(uid(8), 22, b, recipient='@Other@SddFixture', To=address)
    assert witness() is None, 'accepted conflicting spelling on otherwise hidden B'
    remove(uid(8))

    remove(b_event)
    insert(b_event, 16, b, Product='WrongProduct')
    assert witness() is None, 'accepted a contradictory product field'
    remove(b_event)
    insert(b_event, 16, b, eventId=uid(9))
    assert witness() is None, 'accepted a pointer whose eventId differed from its row ID'
    remove(b_event)
    insert(b_event, 16, b, Product=product, EventId=b_event)
    original_B()


def run_fixture(bin_dir):
    if not PROBE.is_file():
        raise FileNotFoundError(PROBE)
    suffix = '.exe' if os.name == 'nt' else ''
    executables = {name: (bin_dir / (name + suffix)).resolve(strict=True)
                   for name in ('initdb', 'pg_ctl', 'psql', 'postgres')}
    with socket.socket() as test_socket:
        test_socket.bind(('127.0.0.1', 0))
        port = test_socket.getsockname()[1]
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith('PG')}
    env.update(PGPASSWORD='isolated-fixture-' + secrets.token_hex(24), PGCONNECT_TIMEOUT='2')
    parent = Path(tempfile.gettempdir()).resolve(strict=True)
    root = Path(tempfile.mkdtemp(prefix=PREFIX, dir=parent)).resolve(strict=True)
    data = root / 'pgdata'
    passfile = root / 'init-password'

    def control(*args):
        # A detached Windows postmaster can inherit pipes. Use a private file.
        with (root / 'pg-ctl.log').open('ab') as log:
            subprocess.run([str(executables['pg_ctl']), '-D', str(data), *args], env=env,
                           stdout=log, stderr=log, check=True, timeout=18)

    def query(text=None, *, database='messages_sdd', args=()):
        cmd = [str(executables['psql']), '-X', '-qAtw', '-v', 'ON_ERROR_STOP=1', '-h', '127.0.0.1',
               '-p', str(port), '-U', 'sdd_admin', '-d', database, *args]
        result = subprocess.run(cmd, input=text, capture_output=True, check=True,
                                env=env, encoding='utf-8', errors='replace', timeout=10)
        return result.stdout.strip()

    try:
        fd = os.open(passfile, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
        with os.fdopen(fd, 'w', encoding='ascii') as stream:
            stream.write(env['PGPASSWORD'] + '\n')
        subprocess.run([str(executables['initdb']), '-D', str(data), '-U', 'sdd_admin',
                        '--pwfile', str(passfile), '-A', 'scram-sha-256', '--no-locale', '--encoding=UTF8'],
                       env=env, capture_output=True, check=True, timeout=25)
        passfile.unlink()
        control('-l', str(root / 'postgres.log'), '-o',
                f'-h 127.0.0.1 -p {port} -c unix_socket_directories=', '-w', '-t', '10', 'start')
        exercise(query)
    finally:
        if (data / 'postmaster.pid').exists():
            control('-w', '-t', '10', '-m', 'fast', 'stop')
        # Do not remove anything if the fixture identity or shutdown is uncertain.
        if ((data / 'postmaster.pid').exists() or root.resolve(strict=True) != root
                or root.parent != parent or not root.name.startswith(PREFIX)):
            raise RuntimeError('fixture cleanup identity not verified')
        shutil.rmtree(root)
    with socket.socket() as test_socket:
        test_socket.settimeout(1)
        if test_socket.connect_ex(('127.0.0.1', port)) == 0:
            raise RuntimeError('fixture listener still responds')


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--pg-bin', type=Path, required=True, help='local PostgreSQL binaries, never a connection string')
    args = p.parse_args()
    if not __debug__:
        p.error('run the fixture with assertions enabled')
    run_fixture(args.pg_bin)
    print('PASS: isolated SQL witness cases, database stopped; no pilot or Kubernetes access')


if __name__ == '__main__':
    main()
