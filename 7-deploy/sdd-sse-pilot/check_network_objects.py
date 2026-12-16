#!/usr/bin/env python3
"""Check local NetworkPolicy and Service inventories; never invoke Kubernetes."""

import argparse
from copy import deepcopy
from ipaddress import ip_address
import json
from pathlib import Path
from uuid import UUID

from pilot_time import observed_utc
from render import NS, base

SCOPE = 'DO-P2/network-object-specs-only'
PHASES = ('bootstrap', 'rust', 'dotnet')


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def canonical_uid(value):
    parsed = UUID(value)
    return parsed.int != 0 and str(parsed) == value


def reviewed_objects():
    return {kind: {obj['metadata']['name']: obj for obj in base() if obj['kind'] == kind}
            for kind in ('NetworkPolicy', 'Service')}


def capture_objects(capture, kind, expected):
    require(capture['kind'] in ('List', kind + 'List'), 'wrong inventory kind')
    objects = capture['items']
    require(isinstance(objects, list), 'invalid inventory')
    require(not (capture.get('metadata') or {}).get('continue'), 'incomplete inventory page')
    by_name = {}
    for obj in objects:
        meta = obj['metadata']
        name = meta['name']
        require(name in expected and name not in by_name, 'unexpected or repeated object')
        require(obj['kind'] == kind and obj['apiVersion'] == expected[name]['apiVersion']
                and meta['namespace'] == NS and not meta.get('deletionTimestamp'), 'object not in pilot scope')
        by_name[name] = obj
    require(by_name.keys() == expected.keys(), 'missing reviewed object')
    return by_name


def check_policy(actual, reviewed):
    # API serialization can omit empty directions. Do not equate [{}] (allow all) with [].
    spec = dict(actual['spec'])
    for direction in ('ingress', 'egress'):
        spec.setdefault(direction, [])
    require(spec == reviewed, 'NetworkPolicy spec differs')


def check_service(actual, reviewed):
    spec = deepcopy(actual['spec'])
    primary = spec.pop('clusterIP')
    require(isinstance(primary, str), 'invalid ClusterIP')
    addresses = spec.pop('clusterIPs', [primary])
    require(isinstance(addresses, list) and 1 <= len(addresses) <= 2 and addresses[0] == primary
            and all(isinstance(a, str) for a in addresses), 'invalid ClusterIP inventory')
    ips = tuple(ip_address(a) for a in addresses)
    families = [f'IPv{ip.version}' for ip in ips]
    require(len(set(families)) == len(families) and all(not (ip.is_unspecified or ip.is_loopback or ip.is_multicast
                                                          or ip.is_link_local) for ip in ips), 'invalid ClusterIPs')
    require(spec.pop('ipFamilies', families) == families, 'ClusterIP families differ')
    family_policy = spec.pop('ipFamilyPolicy', 'SingleStack')
    require(family_policy in ('SingleStack', 'PreferDualStack', 'RequireDualStack')
            and (family_policy != 'SingleStack' or len(ips) == 1)
            and (family_policy != 'RequireDualStack' or len(ips) == 2), 'invalid IP family policy')
    require(spec.pop('sessionAffinity', 'None') == 'None'
            and spec.pop('internalTrafficPolicy', 'Cluster') == 'Cluster', 'unexpected traffic policy')
    for port in spec['ports']:
        require(port.pop('protocol', 'TCP') == 'TCP', 'unexpected Service transport')
    require(spec == reviewed and not (actual.get('status') or {}).get('loadBalancer', {}).get('ingress'),
            'Service spec differs from reviewed ClusterIP scope')
    return ips


def check(namespace, expected_uid, policies, services, *, run_id, phase, observed_at):
    require(canonical_uid(expected_uid) and canonical_uid(run_id), 'invalid pilot namespace or run UID')
    require(phase in PHASES, 'unknown capture phase')
    observed_utc(observed_at)
    meta = namespace['metadata']
    require((namespace['apiVersion'], namespace['kind'], meta['name'], meta['uid'], namespace['status']['phase'])
            == ('v1', 'Namespace', NS, expected_uid, 'Active') and not meta.get('deletionTimestamp'), 'wrong namespace')
    expected = reviewed_objects()
    checked_policies = capture_objects(policies, 'NetworkPolicy', expected['NetworkPolicy'])
    checked_services = capture_objects(services, 'Service', expected['Service'])
    for name, obj in checked_policies.items():
        check_policy(obj, expected['NetworkPolicy'][name]['spec'])
    all_ips = set()
    for name, obj in checked_services.items():
        ips = check_service(obj, expected['Service'][name]['spec'])
        require(not all_ips.intersection(ips), 'repeated ClusterIP across Services')
        all_ips.update(ips)
    uids = {kind: {name: obj['metadata']['uid'] for name, obj in entries.items()}
            for kind, entries in (('NetworkPolicy', checked_policies), ('Service', checked_services))}
    validate_uids(uids, expected_uid)
    return {'result': 'PASS', 'scope': SCOPE, 'namespaceUid': expected_uid,
            'runId': run_id, 'phase': phase, 'observedAt': observed_at, 'objectUids': uids}


def validate_uids(uids, namespace_uid):
    expected = reviewed_objects()
    require(uids.keys() == expected.keys(), 'network object kinds differ')
    seen = {namespace_uid}
    for kind, entries in uids.items():
        require(entries.keys() == expected[kind].keys(), 'network object names differ')
        for uid in entries.values():
            require(canonical_uid(uid) and uid not in seen, 'invalid or repeated network object UID')
            seen.add(uid)


def compare_phases(rust, dotnet, *, run_id, namespace_uid, rust_absent, dotnet_ready):
    require(canonical_uid(namespace_uid), 'invalid pilot namespace UID')
    for receipt, phase in ((rust, 'rust'), (dotnet, 'dotnet')):
        require((receipt['result'], receipt['scope'], receipt['runId'], receipt['namespaceUid'], receipt['phase'])
                == ('PASS', SCOPE, run_id, namespace_uid, phase), 'network receipt is for another run, namespace or phase')
        validate_uids(receipt['objectUids'], namespace_uid)
    require(rust['objectUids'] == dotnet['objectUids'], 'network objects were replaced')
    require(observed_utc(rust['observedAt']) < rust_absent < dotnet_ready <= observed_utc(dotnet['observedAt']),
            'network captures do not bracket the recorded rollback')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('namespace', type=Path)
    parser.add_argument('policies', type=Path)
    parser.add_argument('services', type=Path)
    parser.add_argument('--namespace-uid', required=True)
    parser.add_argument('--run-id', required=True)
    parser.add_argument('--phase', choices=PHASES, required=True)
    parser.add_argument('--observed-at', required=True)
    args = parser.parse_args()
    try:
        ns, policies, services = [json.loads(p.read_text(encoding='utf-8-sig'))
                                  for p in (args.namespace, args.policies, args.services)]
        result = check(ns, args.namespace_uid, policies, services, run_id=args.run_id, phase=args.phase,
                       observed_at=args.observed_at)
    except (OSError, ValueError, TypeError, KeyError, AttributeError):
        print(json.dumps({'result': 'STOP', 'scope': SCOPE, 'reason': 'incomplete or unexpected network inventory'}))
        return 1
    print(json.dumps(result, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
