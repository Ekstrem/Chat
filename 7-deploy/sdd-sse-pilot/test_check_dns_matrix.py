from copy import deepcopy
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from check_dns_matrix import matrix
from check_messages_endpoint import current_endpoint
from render import NS
from test_check_dns_reply import DNS, GOOD, NAME, SERVICE
from test_check_messages_endpoint import captures as endpoint_captures
from test_check_network_objects import (RUN_ID, UID, OTHER_UID, captures as network_captures,
                                        check_network)


CONTROL = '192.0.2.54'


def captures():
    rust = current_endpoint('rust', *endpoint_captures('rust'), observed_at='2026-01-01T00:00:00Z')
    access = current_endpoint('access', *endpoint_captures('access'), observed_at='2026-01-01T00:00:01Z')
    access['podUid'] = 'another-pod'
    probes = []
    for role, ready, resolver in (('messages', rust, DNS), ('access', access, CONTROL)):
        for transport in ('UDP', 'TCP'):
            i = len(probes)
            stdout = GOOD.replace(DNS, resolver).replace('(UDP)', f'({transport})').replace('id: 937', f'id: {937+i}')
            probes.append(dict(source=role, podUid=ready['podUid'], protocol=transport, exitCode=0, stdout=stdout,
                               observedAt=f'2026-01-01T00:00:0{i+2}Z'))
    namespace, policies, services = network_captures()
    svc, = [obj for obj in services['items'] if obj['metadata']['name'] == 'messages']
    svc['spec'].update(clusterIP=SERVICE, clusterIPs=[SERVICE])
    network = check_network(namespace, UID, policies, services, run_id=RUN_ID, phase='rust',
                            observed_at='2026-01-01T00:00:01Z')
    return [dict(runId=RUN_ID, namespace=NS, namespaceUid=UID, checks=probes), rust, access, network]


def check(*docs):
    return matrix(*docs, run_id=RUN_ID, namespace_uid=UID, service_name=NAME, service_ip=SERVICE,
                  resolvers={'messages': DNS, 'access': CONTROL}, max_span_seconds=3)


class TestDnsMatrix(unittest.TestCase):
    def test_exact_four_observations_are_not_live_attestation(self):
        docs = captures()
        docs[0]['checks'].reverse()
        result = check(*docs)
        self.assertEqual(result['checks'], {'messages': ['UDP', 'TCP'], 'access': ['UDP', 'TCP']})
        self.assertEqual(result['scope'], 'DO-P2/dns-matrix-consistency-only')
        self.assertEqual(result['serviceUid'], docs[3]['objectUids']['Service']['messages'])
        self.assertIs(result['dnsLiveVerified'], False)

    def test_wrong_pod_or_run_cannot_use_plausible_transcripts(self):
        docs = captures()
        docs[0]['checks'][0]['podUid'] = docs[2]['podUid']
        with self.assertRaisesRegex(ValueError, 'another pod'):
            check(*docs)
        docs = captures()
        docs[0]['runId'] = OTHER_UID
        with self.assertRaisesRegex(ValueError, 'wrong pilot namespace or run'):
            check(*docs)

    def test_missing_or_duplicate_source_protocol_fails(self):
        docs = captures()
        docs[0]['checks'].pop()
        with self.assertRaisesRegex(ValueError, 'wrong number'):
            check(*docs)
        docs = captures()
        docs[0]['checks'][3] = deepcopy(docs[0]['checks'][2])
        with self.assertRaisesRegex(ValueError, 'expected one UDP and one TCP'):
            check(*docs)

    def test_matching_udp_cannot_be_reused_for_another_source(self):
        docs = captures()
        docs[0]['checks'][2]['stdout'] = docs[0]['checks'][0]['stdout']
        with self.assertRaisesRegex(ValueError, 'reused dig transcript'):
            matrix(*docs, run_id=RUN_ID, namespace_uid=UID, service_name=NAME, service_ip=SERVICE,
                   resolvers={'messages': DNS, 'access': DNS}, max_span_seconds=3)

    def test_service_dns_and_command_status_checked_separately(self):
        for wrong in ('resolver', 'transport', 'answer', 'exitCode'):
            docs = captures()
            row = docs[0]['checks'][3]
            if wrong == 'exitCode': row['exitCode'] = False
            else:
                previous,replacement = {'resolver': (CONTROL, DNS), 'transport': ('(TCP)', '(UDP)'),
                                        'answer': (SERVICE, '192.0.2.111')}[wrong]
                row['stdout'] = row['stdout'].replace(previous, replacement)
            with self.subTest(wrong=wrong), self.assertRaises(ValueError):
                check(*docs)

    def test_probes_must_follow_pod_readiness_and_fit_agreed_span(self):
        docs = captures()
        docs[0]['checks'][2]['observedAt'] = '2026-01-01T00:00:00Z'
        with self.assertRaisesRegex(ValueError, 'predates checked pod'):
            check(*docs)
        docs = captures()
        docs[0]['checks'][3]['observedAt'] = '2026-01-01T00:00:06Z'
        with self.assertRaisesRegex(ValueError, 'capture span'):
            check(*docs)

    def test_matching_transcripts_do_not_override_the_service_receipt(self):
        docs = captures()
        another_ip = docs[3]['serviceClusterIPs']['postgres'][0]
        for row in docs[0]['checks']:
            row['stdout'] = row['stdout'].replace(SERVICE, another_ip)
        with self.assertRaisesRegex(ValueError, 'is not an address of the checked pilot Service'):
            matrix(*docs, run_id=RUN_ID, namespace_uid=UID, service_name=NAME, service_ip=another_ip,
                   resolvers={'messages': DNS, 'access': CONTROL}, max_span_seconds=3)

    def test_network_snapshot_must_be_same_run_and_precede_probes(self):
        for field, value, reason in (('observedAt', '2026-01-01T00:00:03Z', 'predates checked pilot Services'),
                                     ('runId', OTHER_UID, 'another run'), ('phase', 'dotnet', 'another run')):
            docs = captures()
            docs[3][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, reason):
                check(*docs)

    def test_cli_stops_without_recording_transcripts(self):
        with tempfile.TemporaryDirectory() as tmp:
            paths = [Path(tmp)/f'{i}.json' for i in range(4)]
            cmd = [sys.executable, '-B', str(Path(__file__).with_name('check_dns_matrix.py').resolve()), str(paths[0]),
                   '--rust-ready', str(paths[1]), '--access-ready', str(paths[2]), '--network-rust', str(paths[3]), '--run-id', RUN_ID,
                   '--namespace-uid', UID, '--service-name', NAME, '--service-ip', SERVICE,
                   '--messages-dns-ip', DNS, '--access-dns-ip', CONTROL, '--max-span-seconds', '3']
            docs = captures()
            for code in (0, 1):
                for path, doc in zip(paths, docs): path.write_text(json.dumps(doc), encoding='utf-8')
                got = subprocess.run(cmd, check=False, capture_output=True, timeout=10)
                self.assertEqual(got.returncode, code, got.stderr)
                self.assertEqual(json.loads(got.stdout)['result'], 'STOP' if code else 'PASS')
                self.assertNotIn(b'HEADER', got.stdout)
                docs[0]['checks'][3]['stdout'] = 'do not echo this raw output'
            self.assertNotIn(b'do not echo', got.stdout)


if __name__ == '__main__':
    unittest.main()
