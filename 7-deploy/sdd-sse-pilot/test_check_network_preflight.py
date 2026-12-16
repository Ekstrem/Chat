import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from check_network_preflight import preflight, SCOPE
from test_check_dns_matrix import captures, CONTROL, DNS, NAME, RUN_ID, SERVICE, UID
from test_check_network_pairs import sample, ready_inputs, synthetic_fixture, SYNTHETIC_AT, SYNTHETIC_UID, SYNTHETIC_IMAGE


def fixtures():
    dns, rust, access, network = captures()
    tcp = sample()
    tcp.update(runId=RUN_ID, namespaceUid=UID)
    _, postgres, tcp_rust, tcp_access, roles = ready_inputs()
    postgres['runId'] = RUN_ID
    for role, ready, tcp_ready in (('messages', rust, tcp_rust), ('access', access, tcp_access)):
        ready.update(podUid=tcp_ready['podUid'], podIp=tcp_ready['podIp'])
        for row in dns['checks']:
            if row['source'] == role:
                row['podUid'] = ready['podUid']
    docs = [tcp, dns, postgres, rust, access, roles, synthetic_fixture(), network]
    args = dict(run_id=RUN_ID, namespace_uid=UID, service_name=NAME, service_ip=SERVICE,
                resolvers={'messages': DNS, 'access': CONTROL}, max_gap_seconds=2, max_span_seconds=8,
                synthetic_uid=SYNTHETIC_UID, synthetic_image=SYNTHETIC_IMAGE, synthetic_observed_at=SYNTHETIC_AT)
    return docs, args


class TestNetworkPreflight(unittest.TestCase):
    def test_same_run_rust_inventory_and_exact_combined_window_pass_offline_only(self):
        docs, args = fixtures()
        result = preflight(*docs, **args)
        self.assertEqual((result['scope'], result['firstProbeAt'], result['lastProbeAt']),
                         (SCOPE, '2026-01-01T00:00:02+00:00', '2026-01-01T00:00:10+00:00'))
        self.assertFalse(result['dnsLiveVerified'])
        self.assertFalse(result['networkIsolationLiveVerified'])
        self.assertEqual(result['tcpPairs']['NET-06'], 'NET-03')
        args['max_span_seconds'] = 7
        with self.assertRaisesRegex(ValueError, 'combined NET-01–06 window'):
            preflight(*docs, **args)

    def test_valid_local_pairs_cannot_predate_shared_network_inventory(self):
        docs, args = fixtures()
        tcp, dns, postgres, _, _, _, _, network = docs
        network['observedAt'] = '2026-01-01T00:00:10Z'
        for i, row in enumerate(dns['checks']):
            row['observedAt'] = f'2026-01-01T00:00:{10+i:02}Z'
        self.assertLess(tcp['checks'][-1]['observedAt'], network['observedAt'])
        self.assertLess(postgres['observedAt'], network['observedAt'])
        with self.assertRaisesRegex(ValueError, 'predates the shared Rust network inventory'):
            preflight(*docs, **args)

    def test_cross_run_and_different_rust_pod_rejected(self):
        docs, args = fixtures()
        docs[0]['runId'] = '00000000-0000-0000-0000-000000000033'
        with self.assertRaisesRegex(ValueError, 'different run'):
            preflight(*docs, **args)
        docs, args = fixtures()
        docs[1]['checks'][0]['podUid'] = 'different-rust-pod'
        with self.assertRaisesRegex(ValueError, 'another pod'):
            preflight(*docs, **args)

    def test_cli_rechecks_raw_receipt_instead_of_accepting_pass_label(self):
        docs, inputs = fixtures()
        with tempfile.TemporaryDirectory() as tmp:
            cmd = [sys.executable, '-B', str(Path(__file__).with_name('check_network_preflight.py'))]
            for name, value in zip(('tcp-receipt', 'dns-receipt', 'postgres-ready', 'rust-ready', 'access-ready',
                                    'database-roles', 'synthetic-pod', 'network-rust'), docs):
                p = Path(tmp)/f'{name}.json'
                p.write_text(json.dumps(value), encoding='utf-8')
                cmd.extend(('--'+name, str(p)))
            inputs.pop('resolvers')
            inputs.update(messages_dns_ip=DNS, access_dns_ip=CONTROL)
            for name, value in inputs.items():
                cmd.extend(('--'+name.replace('_', '-'), str(value)))
            good = subprocess.run(cmd, check=True, capture_output=True, timeout=6)
            self.assertEqual(json.loads(good.stdout)['scope'], SCOPE)
            (Path(tmp)/'dns-receipt.json').write_text(json.dumps({'result': 'PASS', 'claimed': 'fixture-secret-ish'}),
                                                     encoding='utf-8')
            stop = subprocess.run(cmd, capture_output=True, timeout=6)
            self.assertEqual(stop.returncode, 1)
            self.assertEqual(json.loads(stop.stdout)['result'], 'STOP')
            self.assertNotIn(b'fixture-secret-ish', stop.stdout + stop.stderr)
