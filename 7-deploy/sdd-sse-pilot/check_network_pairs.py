#!/usr/bin/env python3
"""Check consistency of recorded DO-P2 TCP controls; never connect to any endpoint."""

import argparse
from datetime import timedelta
from ipaddress import ip_address
import json
from pathlib import Path
import re
from uuid import UUID

from check_messages_endpoint import CONFIG, reviewed_isolation
from check_network_objects import canonical_uid
from check_postgres_storage import READY_SCOPE
from pilot_time import observed_utc
from render import IMAGES, NODE, NS, labels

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
DIGEST = re.compile(r'sha256:[a-f0-9]{64}')
PINNED_REF = re.compile(r'[a-z0-9][a-z0-9.:/_-]*@sha256:[a-f0-9]{64}')
# Review candidate only: the existing legacy image is used as an inert toolbox.
IDLE_COMMAND = ['/usr/bin/sleep']
IDLE_SECONDS = 120
IDLE_ARGS = [str(IDLE_SECONDS)]
IDLE_RESOURCES = {'requests': {'cpu': '20m', 'memory': '32Mi'}, 'limits': {'cpu': '100m', 'memory': '96Mi'}}


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def pilot_ip(value):
    ip = ip_address(value)
    require(isinstance(value, str) and not (ip.is_multicast or ip.is_unspecified
            or ip.is_loopback or ip.is_link_local or getattr(ip, 'scope_id', None)), 'invalid endpoint IP')
    return ip


def http_control(row, source_ip, target_ip):
    witness = row['httpWitness']
    require(type(witness['exitCode']) is int and witness['exitCode'] == 0, 'HTTP probe did not complete')
    record = witness['summary']
    fields = re.fullmatch(r'net03\|([^|\s]+)\|([^|\s]+)\|8092\|([2-5][0-9]{2})\|0\|1\|([^|\s]+)\n?', record)
    require(fields is not None, 'wrong HTTP receipt, response or connection count')
    client, server, _, url = fields.groups()
    expected_host = str(target_ip) if target_ip.version == 4 else f'[{target_ip}]'
    require(url == f'http://{expected_host}:8092/hc'
            and pilot_ip(client) == source_ip and pilot_ip(server) == target_ip,
            'HTTP receipt does not match the direct checked route')


def negative_control(row):
    witness = row['tcpWitness']
    started = f"{row['id']}|{pilot_ip(row['targetIp'])}|{row['port']}|begin"
    refused = started + '\nconnect-error'
    summary = witness['summary']
    require(type(witness['exitCode']) is int and witness['stderrEmpty'] is True,
            'negative control lacks a clean bounded connect refusal')
    # AR decision (Chat fb61f686, Git d4aea50): a policy deny is observed
    # either as a silent drop (timeout 124, begin marker only) or as an
    # immediate TCP refusal (exit 42, connect-error marker). Both prove no
    # TCP connection was established; anything else stays NOT VERIFIED.
    require((witness['exitCode'] == 124 and summary in (started, started + '\n'))
            or (witness['exitCode'] == 42 and summary in (refused, refused + '\n')),
            'negative control is neither a bounded drop nor a TCP refusal')


def reviewed_dotnet_idle(spec, app):
    context = app.get('securityContext') or {}
    caps = context.get('capabilities') or {}
    deadline = spec.get('activeDeadlineSeconds')
    return (app.get('command') == IDLE_COMMAND and app.get('args') == IDLE_ARGS
            and app.get('resources') == IDLE_RESOURCES and type(deadline) is int and deadline == IDLE_SECONDS
            and context.get('runAsNonRoot') is True and context.get('readOnlyRootFilesystem') is True
            and all(type(context.get(k)) is int and context[k] == 65534 for k in ('runAsUser', 'runAsGroup'))
            and caps.get('drop') == ['ALL'])


def synthetic_source(pod, *, expected_uid, image, config_id, observed_at):
    require(canonical_uid(expected_uid) and PINNED_REF.fullmatch(image)
            and (config_id is None or DIGEST.fullmatch(config_id)), 'missing independent synthetic pod pin')
    timestamp = observed_utc(observed_at)
    meta, spec, state = pod['metadata'], pod['spec'], pod['status']
    require((pod['kind'], pod['apiVersion'], meta['namespace'], meta['uid'], spec['nodeName'])
            == ('Pod', 'v1', NS, expected_uid, NODE) and not meta.get('deletionTimestamp')
            and not meta.get('ownerReferences'), 'wrong synthetic pod identity')
    pod_labels = meta.get('labels', {})
    require(not any(all(pod_labels.get(k) == v for k, v in labels(role).items())
                    for role in ('messages', 'access', 'postgres')), 'synthetic pod impersonates a pilot Service selector')
    app, = spec['containers']
    live, = state['containerStatuses']
    # A repository alias must not select the generic profile for these same bytes.
    if image.rsplit('@', 1)[1] == IMAGES['dotnet'].rsplit('@', 1)[1]:
        require(image == IMAGES['dotnet'], 'legacy .NET candidate must use the exact reviewed reference')
    if image == IMAGES['dotnet']:
        require(config_id is None or config_id == CONFIG['dotnet'], 'unexpected config digest for the .NET candidate')
        require(reviewed_dotnet_idle(spec, app), 'legacy .NET candidate is not the reviewed inert profile')
    image_id = live['imageID'].removeprefix('containerd://').removeprefix('docker-pullable://')
    allowed = {image, image.rsplit('@', 1)[1]}
    if config_id is not None:
        allowed.add(config_id)
    require(app['image'] == image and image_id in allowed and app['name'] == live['name']
            and state['phase'] == 'Running' and live['ready'] is True and 'running' in live['state']
            and any(c['type'] == 'Ready' and c['status'] == 'True' for c in state['conditions']),
            'wrong image or unready synthetic pod')
    require(reviewed_isolation(spec) and spec.get('restartPolicy') == 'Never'
            and spec.get('serviceAccountName', 'default') == 'default' and not spec.get('imagePullSecrets')
            and isinstance(app.get('command'), list) and app['command']
            and all(isinstance(part, str) and part for part in app['command'])
            and not app.get('env') and not app.get('envFrom') and not app.get('ports')
            and all(app.get(k) is None for k in ('lifecycle', 'readinessProbe', 'startupProbe', 'livenessProbe')),
            'synthetic pod differs from the credential-free isolated scope')
    expires = None
    if image == IMAGES['dotnet']:
        start = observed_utc(state['startTime'])
        started = observed_utc(live['state']['running']['startedAt'])
        expires = start + timedelta(seconds=IDLE_SECONDS)
        require(start <= started <= timestamp < expires and type(live['restartCount']) is int
                and live['restartCount'] == 0, 'synthetic snapshot is outside the initial pod lifetime')
    return pilot_ip(state['podIP']), timestamp, expires


def pairs(doc, max_gap, namespace_uid, postgres, messages, access, database_roles, synthetic, *,
          synthetic_uid, synthetic_image, synthetic_observed_at, synthetic_config_id=None):
    require(type(max_gap) is int and max_gap > 0, 'pair gap must be a positive number of seconds')
    require(doc['namespace'] == NS and isinstance(namespace_uid, str) and namespace_uid
            and doc['namespaceUid'] == namespace_uid
            and str(UUID(doc['runId'])) == doc['runId'], 'wrong pilot namespace or run')
    require(len(doc['checks']) == len(EXPECTED), 'wrong set of TCP checks')
    negative_ip, negative_ready, negative_expires = synthetic_source(
        synthetic, expected_uid=synthetic_uid, image=synthetic_image,
        config_id=synthetic_config_id, observed_at=synthetic_observed_at)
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
        timestamp = observed_utc(row['observedAt'])
        if source == 'synthetic':
            require(row['sourceUid'] == synthetic_uid and pilot_ip(row['sourceIp']) == negative_ip
                    and timestamp >= negative_ready, 'negative probe is not from the checked synthetic pod')
            require(negative_expires is None or timestamp < negative_expires,
                    'negative probe completed at or after the synthetic pod deadline')
            negative_control(row)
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
        if name == 'NET-03':
            http_control(row, pilot_ip(messages['podIp']), pilot_ip(row['targetIp']))
        remember(source, row['sourceUid'])
        remember(target, row['targetUid'])
        ip = pilot_ip(row['targetIp'])
        require(targets.setdefault(target, ip) == ip, 'target IP changed')
        checks[name] = timestamp, row.get('pairedWith')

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
    require(negative_ip not in (*targets.values(), pilot_ip(messages['podIp'])), 'synthetic pod IP overlaps a pilot service pod')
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
             'namespaceUid': namespace_uid, 'pairs': matched, 'dns': 'NOT VERIFIED', 'maxGapSeconds': max_gap,
             'syntheticPodUid': synthetic_uid, 'syntheticPodObservedAt': synthetic_observed_at,
             'syntheticPodDeadlineAt': negative_expires.isoformat() if negative_expires is not None else None}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('receipt', type=Path)
    parser.add_argument('--namespace-uid', required=True, help='UID returned when the pilot namespace was created')
    for name in ('postgres-ready', 'messages-ready', 'access-ready', 'database-roles', 'synthetic-pod'):
        parser.add_argument('--' + name, type=Path, required=True)
    for name in ('synthetic-uid', 'synthetic-image', 'synthetic-observed-at'):
        parser.add_argument('--' + name, required=True)
    parser.add_argument('--synthetic-config-id', help='independently verified config digest, if the runtime reports it')
    parser.add_argument('--max-gap-seconds', type=int, required=True, help='gap agreed before the check')
    args = parser.parse_args()
    try:
        doc, *evidence = [json.loads(p.read_text(encoding='utf-8-sig')) for p in (
            args.receipt, args.postgres_ready, args.messages_ready, args.access_ready, args.database_roles, args.synthetic_pod)]
        result = pairs(doc, args.max_gap_seconds, args.namespace_uid, *evidence, synthetic_uid=args.synthetic_uid,
                       synthetic_image=args.synthetic_image, synthetic_observed_at=args.synthetic_observed_at,
                       synthetic_config_id=args.synthetic_config_id)
    except (OSError, KeyError, TypeError, ValueError, AttributeError, OverflowError):
        print('{"result":"STOP","reason":"incomplete or inconsistent TCP control evidence"}')
        return 1
    print(json.dumps(result, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
