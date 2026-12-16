#!/usr/bin/env python3
"""Recheck NET-01–06 against shared snapshots; no calls to Kubernetes or endpoints."""

import argparse
import json
from pathlib import Path

from check_dns_matrix import matrix, read_document, require
from check_network_pairs import pairs
from pilot_time import observed_utc

SCOPE = 'DO-P2/network-preflight-consistency-only'


def preflight(tcp_doc, dns_doc, postgres, rust, access, roles, synthetic, network, *,
              run_id, namespace_uid, service_name, service_ip, resolvers, max_span_seconds, max_gap_seconds,
              synthetic_uid, synthetic_image, synthetic_observed_at, synthetic_config_id=None):
    # Re-evaluate the raw receipts; do not combine caller-supplied PASS flags.
    require(tcp_doc['runId'] == run_id, 'TCP witness is from a different run')
    tcp = pairs(tcp_doc, max_gap_seconds, namespace_uid, postgres, rust, access, roles, synthetic,
                synthetic_uid=synthetic_uid, synthetic_image=synthetic_image,
                synthetic_observed_at=synthetic_observed_at, synthetic_config_id=synthetic_config_id)
    dns = matrix(dns_doc, rust, access, network, run_id=run_id, namespace_uid=namespace_uid,
                 service_name=service_name, service_ip=service_ip, resolvers=resolvers,
                 max_span_seconds=max_span_seconds)
    times = [observed_utc(row['observedAt']) for doc in (tcp_doc, dns_doc) for row in doc['checks']]
    first, last = min(times), max(times)
    require(first >= observed_utc(network['observedAt']), 'TCP evidence predates the shared Rust network inventory')
    require((last-first).total_seconds() <= max_span_seconds, 'combined NET-01–06 window exceeds the agreed span')
    return {'result': 'PASS', 'scope': SCOPE, 'runId': run_id, 'namespaceUid': namespace_uid,
            'firstProbeAt': first.isoformat(), 'lastProbeAt': last.isoformat(),
            'maxSpanSeconds': max_span_seconds, 'maxGapSeconds': max_gap_seconds,
            'servicesObservedAt': dns['servicesObservedAt'], 'dnsServiceUid': dns['serviceUid'],
            'podUids': dns['podUids'], 'syntheticPodUid': tcp['syntheticPodUid'], 'tcpPairs': tcp['pairs'],
            'dnsLiveVerified': False, 'networkIsolationLiveVerified': False}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    files = ('tcp-receipt', 'dns-receipt', 'postgres-ready', 'rust-ready', 'access-ready',
             'database-roles', 'synthetic-pod', 'network-rust')
    for name in files:
        parser.add_argument('--'+name, type=Path, required=True)
    for name in ('run-id', 'namespace-uid', 'service-name', 'service-ip', 'messages-dns-ip', 'access-dns-ip',
                 'synthetic-uid', 'synthetic-image', 'synthetic-observed-at'):
        parser.add_argument('--'+name, required=True)
    parser.add_argument('--synthetic-config-id')
    for name in ('max-gap-seconds', 'max-span-seconds'):
        parser.add_argument('--'+name, type=int, required=True)
    args = parser.parse_args()
    try:
        docs = [read_document(getattr(args, name.replace('-', '_'))) for name in files]
        keys = ('run_id', 'namespace_uid', 'service_name', 'service_ip', 'max_gap_seconds', 'max_span_seconds',
                'synthetic_uid', 'synthetic_image', 'synthetic_observed_at', 'synthetic_config_id')
        result = preflight(*docs, **{key: getattr(args, key) for key in keys},
                           resolvers={'messages': args.messages_dns_ip, 'access': args.access_dns_ip})
    except (OSError, KeyError, TypeError, ValueError, AttributeError, OverflowError, RecursionError):
        result = {'result': 'STOP', 'scope': SCOPE, 'reason': 'incomplete or inconsistent NET-01–06 evidence'}
    print(json.dumps(result, separators=(',', ':')))
    return int(result['result'] != 'PASS')


if __name__ == '__main__':
    raise SystemExit(main())
