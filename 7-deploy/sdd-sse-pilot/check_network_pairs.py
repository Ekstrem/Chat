#!/usr/bin/env python3
"""Check consistency of recorded DO-P2 TCP controls; never connect to any endpoint."""

import argparse
from ipaddress import ip_address
import json
from pathlib import Path
from uuid import UUID

from check_postgres_storage import READY_SCOPE
from pilot_time import observed_utc
from render import IMAGES, NS

EXPECTED = {
    'NET-01': ('messages', 'postgres', 5432, 'sql-read'),
    'NET-02': ('access', 'postgres', 5432, 'sql-read'),
    'NET-03': ('messages', 'access', 8092, 'http-response'),
    'NET-05': ('synthetic', 'postgres', 5432, 'no-tcp-response'),
    'NET-06': ('synthetic', 'access', 8092, 'no-tcp-response'),
}
PAIRS = {'NET-05': ('NET-01', 'NET-02'), 'NET-06': ('NET-03',)}
DATABASES = {'NET-01': 'messages_sdd', 'NET-02': 'access_sdd'}
ROLE_OIDS = {'messages_sdd': 'messagesDatabaseOid', 'access_sdd': 'accessDatabaseOid'}


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def pilot_ip(value):
    ip = ip_address(value)
    require(isinstance(value, str) and not (ip.is_multicast or ip.is_unspecified
            or ip.is_loopback or ip.is_link_local or getattr(ip, 'scope_id', None)), 'invalid endpoint IP')
    return ip


def pairs(doc, max_gap, namespace_uid, postgres, messages, access, database_roles):
    require(type(max_gap) is int and max_gap > 0, 'pair gap must be a positive number of seconds')
    require(doc['namespace'] == NS and isinstance(namespace_uid, str) and namespace_uid
            and doc['namespaceUid'] == namespace_uid
            and str(UUID(doc['runId'])) == doc['runId'], 'wrong pilot namespace or run')
    require(len(doc['checks']) == len(EXPECTED), 'wrong set of TCP checks')
    oids = {role: database_roles[key] for role, key in ROLE_OIDS.items()}
    require((database_roles['result'], database_roles['scope']) == ('PASS', 'DO-P2/database-roles-only')
            and type(database_roles['serverVersionNum']) is int and 160000 <= database_roles['serverVersionNum'] <= 169999
            and all(type(oid) is int and 0 < oid <= 0xffffffff for oid in oids.values())
            and len(set(oids.values())) == len(oids), 'invalid baseline for the two PostgreSQL databases')
    checks = {}
    uids = {}
    targets = {}

    def remember(role, uid):
        require(isinstance(uid, str) and uid and uids.setdefault(role, uid) == uid,
                'source or destination pod UID changed')

    for row in doc['checks']:
        name = row['id']
        require(name in EXPECTED and name not in checks, 'missing, repeated or unrelated control')
        source, target, port, result = EXPECTED[name]
        require((row['source'], row['target'], row['port'], row['result'], row['protocol'])
                == (source, target, port, result, 'TCP') and type(row['port']) is int,
                'wrong route or result class')
        if name in DATABASES:
            db = DATABASES[name]
            require(row['database'] == row['role'] == db, 'wrong database or SQL role')
            witness = row['sqlWitness']
            require((witness['result'], witness['scope'], witness['database'], witness['role'])
                    == ('PASS', 'DO-P2/tcp-sql-session-only', db, db), 'wrong database or SQL role in session')
            require(type(witness['databaseOid']) is int and witness['databaseOid'] == oids[db],
                    'SQL session is not for the initially checked database OID')
            source_ip = (messages if source == 'messages' else access)['podIp']
            require(pilot_ip(witness['clientIp']) == pilot_ip(source_ip)
                    and pilot_ip(witness['serverIp']) == pilot_ip(row['targetIp'])
                    and type(witness['serverPort']) is int and witness['serverPort'] == port,
                    'SQL TCP session addresses differ from the checked route')
        remember(source, row['sourceUid'])
        remember(target, row['targetUid'])
        ip = pilot_ip(row['targetIp'])
        require(targets.setdefault(target, ip) == ip, 'target IP changed')
        checks[name] = observed_utc(row['observedAt']), row.get('pairedWith')

    require(len(set(uids.values())) == len(uids), 'pod UID used by different sources')
    require(len(set(targets.values())) == len(targets), 'two distinct pilot endpoints use the same IP')
    require((postgres['result'], postgres['scope'], postgres['namespace'], postgres['runId'], postgres['imageRef'],
             postgres['postgresPodUid'], pilot_ip(postgres['postgresPodIp']))
            == ('PASS', READY_SCOPE, NS, doc['runId'], IMAGES['postgres'], uids['postgres'], targets['postgres']),
            'PostgreSQL target differs from the checked pod')
    for role, phase, port, receipt in (('messages', 'rust', 8080, messages), ('access', 'access', 8092, access)):
        require((receipt['result'], receipt['phase'], receipt['namespace'], receipt['imageRef'], receipt['port'],
                 receipt['podUid']) == ('PASS', phase, NS, IMAGES[phase], port, uids[role]),
                'Messages or AccessControl endpoint differs from the checked pod')
    require(pilot_ip(access['podIp']) == targets['access'], 'AccessControl target IP differs from the checked pod')
    require(max(observed_utc(r['observedAt']) for r in (postgres, messages, access)) <= min(t for t, _ in checks.values()),
            'TCP observations predate the checked endpoints')
    matched = {}
    for negative, allowed in PAIRS.items():
        time, positive = checks[negative]
        require(positive in allowed and abs((time - checks[positive][0]).total_seconds()) <= max_gap,
                'missing matching positive control within agreed gap')
        matched[negative] = positive

    # A matched receipt is not a DNS check, CNI observation or attestation.
    return {'result': 'PASS', 'scope': 'DO-P2/tcp-pair-consistency-only', 'runId': doc['runId'],
             'namespaceUid': namespace_uid, 'pairs': matched, 'dns': 'NOT VERIFIED', 'maxGapSeconds': max_gap}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('receipt', type=Path)
    parser.add_argument('--namespace-uid', required=True, help='UID returned when the pilot namespace was created')
    for name in ('postgres-ready', 'messages-ready', 'access-ready', 'database-roles'):
        parser.add_argument('--' + name, type=Path, required=True)
    parser.add_argument('--max-gap-seconds', type=int, required=True, help='gap agreed before the check')
    args = parser.parse_args()
    try:
        doc, *evidence = [json.loads(p.read_text(encoding='utf-8-sig')) for p in (
            args.receipt, args.postgres_ready, args.messages_ready, args.access_ready, args.database_roles)]
        result = pairs(doc, args.max_gap_seconds, args.namespace_uid, *evidence)
    except (OSError, KeyError, TypeError, ValueError, AttributeError):
        print('{"result":"STOP","reason":"incomplete or inconsistent TCP control evidence"}')
        return 1
    print(json.dumps(result, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
