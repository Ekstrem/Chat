#!/usr/bin/env python3
"""Join four saved NET-04 probe transcripts; never query DNS or attest their source."""

import argparse
import hashlib
import json
from pathlib import Path

from check_dns_reply import MAX_OUTPUT, require, verify
from check_messages_endpoint import matches_image_id
from check_network_objects import canonical_uid, validate_receipt
from check_network_pairs import pilot_ip
from pilot_time import observed_utc
from render import IMAGES, NS

SCOPE = 'DO-P2/dns-matrix-consistency-only'
SOURCES = {'messages': ('rust', 8080), 'access': ('access', 8092)}
PROTOCOLS = ('UDP', 'TCP')
MAX_RECEIPT_BYTES = 192 * 1024


def matrix(doc, rust, access, network, *, run_id, namespace_uid, service_name, service_ip, resolvers, max_span_seconds):
    require(canonical_uid(run_id) and canonical_uid(namespace_uid)
            and (doc['runId'], doc['namespace'], doc['namespaceUid']) == (run_id, NS, namespace_uid),
            'wrong pilot namespace or run')
    require(type(max_span_seconds) is int and max_span_seconds > 0, 'capture span must be positive')
    require(slots_of(doc['checks']) == {(source, protocol) for source in SOURCES for protocol in PROTOCOLS},
            'expected one UDP and one TCP probe from each pilot source')
    require(resolvers.keys() == SOURCES.keys(), 'expected resolver IP for each pilot source')
    service_ip = str(pilot_ip(service_ip))
    service = service_name.split('.', 1)[0]
    network_time = validate_receipt(network, phase='rust', run_id=run_id, namespace_uid=namespace_uid)
    require(service in network['serviceClusterIPs'] and service_ip in network['serviceClusterIPs'][service],
            'expected answer is not an address of the checked pilot Service')
    resolvers = {role: str(pilot_ip(ip)) for role, ip in resolvers.items()}
    endpoints = {'messages': rust, 'access': access}
    pod_uids, times, transcripts = {}, [], set()
    for role, (phase, port) in SOURCES.items():
        ready = endpoints[role]
        require((ready['result'], ready['namespace'], ready['phase'], ready['imageRef'], ready['port'])
                == ('PASS', NS, phase, IMAGES[phase], port) and matches_image_id(phase, ready['imageID'])
                and isinstance(ready['podUid'], str) and ready['podUid'], 'wrong pinned ready endpoint')
        pod_uids[role] = ready['podUid']
    require(len(set(pod_uids.values())) == len(pod_uids), 'pod UID used by both sources')

    for row in doc['checks']:
        source, protocol = row['source'], row['protocol']
        require(row['podUid'] == pod_uids[source], 'probe is for another pod')
        require(type(row['exitCode']) is int and row['exitCode'] == 0, 'dig command failed')
        timestamp = observed_utc(row['observedAt'])
        require(timestamp >= observed_utc(endpoints[source]['observedAt']), 'probe predates checked pod')
        require(timestamp >= network_time, 'probe predates checked pilot Services')
        text = row['stdout']
        require(isinstance(text, str) and text.isascii() and len(text) <= MAX_OUTPUT, 'invalid dig transcript size')
        digest = hashlib.sha256(text.encode('ascii')).hexdigest()
        require(digest not in transcripts, 'reused dig transcript')
        verify(text, service_name=service_name, service_ip=service_ip, dns_ip=resolvers[source], protocol=protocol)
        transcripts.add(digest)
        times.append(timestamp)
    require((max(times)-min(times)).total_seconds() <= max_span_seconds, 'probes exceed the agreed capture span')
    return {'result': 'PASS', 'scope': SCOPE, 'runId': run_id, 'namespaceUid': namespace_uid,
             'serviceName': service_name, 'serviceIp': service_ip, 'podUids': pod_uids,
             'serviceUid': network['objectUids']['Service'][service], 'servicesObservedAt': network['observedAt'],
            'checks': {role: list(PROTOCOLS) for role in SOURCES}, 'dnsLiveVerified': False}


def slots_of(rows):
    require(isinstance(rows, list) and len(rows) == len(SOURCES)*len(PROTOCOLS), 'wrong number of DNS checks')
    return {(row['source'], row['protocol']) for row in rows}


def read_document(path):
    with path.open('rb') as stream:
        data = stream.read(MAX_RECEIPT_BYTES + 1)
    require(len(data) <= MAX_RECEIPT_BYTES, 'excessive DNS evidence size')
    return json.loads(data.decode('utf-8-sig'))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('receipt', type=Path)
    parser.add_argument('--rust-ready', type=Path, required=True)
    parser.add_argument('--access-ready', type=Path, required=True)
    parser.add_argument('--network-rust', type=Path, required=True)
    for name in ('run-id', 'namespace-uid', 'service-name', 'service-ip', 'messages-dns-ip', 'access-dns-ip'):
        parser.add_argument('--'+name, required=True)
    parser.add_argument('--max-span-seconds', type=int, required=True)
    args = parser.parse_args()
    try:
        docs = [read_document(p) for p in (args.receipt, args.rust_ready, args.access_ready, args.network_rust)]
        result = matrix(*docs, run_id=args.run_id, namespace_uid=args.namespace_uid,
                        service_name=args.service_name, service_ip=args.service_ip,
                        resolvers={'messages': args.messages_dns_ip, 'access': args.access_dns_ip},
                        max_span_seconds=args.max_span_seconds)
    except (OSError, KeyError, TypeError, ValueError, AttributeError, RecursionError):
        result = {'result': 'STOP', 'scope': SCOPE, 'reason': 'incomplete or inconsistent NET-04 evidence'}
    print(json.dumps(result, separators=(',', ':')))
    return int(result['result'] != 'PASS')


if __name__ == '__main__':
    raise SystemExit(main())
