import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from check_network_pairs import pairs


def sample():
    common = dict(protocol='TCP', observedAt='2026-01-01T00:00:10Z')
    rows = [('NET-01', 'messages', 'postgres', 5432, 'sql-read', None),
            ('NET-02', 'access', 'postgres', 5432, 'sql-read', None),
            ('NET-03', 'messages', 'access', 8092, 'http-response', None),
            ('NET-05', 'synthetic', 'postgres', 5432, 'no-tcp-response', 'NET-02'),
            ('NET-06', 'synthetic', 'access', 8092, 'no-tcp-response', 'NET-03')]
    checks = [dict(common, id=name, source=source, sourceUid=f'fixture-{source}', target=target,
                   targetUid=f'fixture-{target}', port=port, result=result, pairedWith=positive,
                   targetIp='192.0.2.3' if target == 'postgres' else '192.0.2.2')
              for name, source, target, port, result, positive in rows]
    checks[0].update(database='messages_sdd', role='messages_sdd')
    checks[1].update(database='access_sdd', role='access_sdd')
    checks[-1]['observedAt'] = '2026-01-01T00:00:09Z'
    return dict(namespace='chat-sdd-pilot', namespaceUid='fixture-ns', checks=checks,
                runId='00000000-0000-0000-0000-000000000001')


class TestPairs(unittest.TestCase):
    def test_pairs_allow_positive_on_either_side_and_do_not_claim_dns(self):
        after = pairs(sample(), 1)
        self.assertEqual(after['result'], 'PASS')
        self.assertEqual(after['dns'], 'NOT VERIFIED')
        self.assertEqual(after['pairs'], {'NET-05': 'NET-02', 'NET-06': 'NET-03'})

    def test_wrong_address_port_or_uid_fails_despite_reported_timeout(self):
        for field, value in (('targetIp', '192.0.2.17'), ('port', 8080),
                             ('targetUid', 'fixture-replaced'), ('sourceUid', 'fixture-other')):
            doc = sample()
            doc['checks'][-1][field] = value
            with self.assertRaises(ValueError):
                pairs(doc, 2)

    def test_only_recent_matching_positives_count(self):
        for field, value in (('pairedWith', 'NET-01'), ('observedAt', '2026-01-01T00:00:14Z')):
            doc = sample()
            doc['checks'][-1][field] = value
            with self.assertRaisesRegex(ValueError, 'within agreed gap'):
                pairs(doc, 2)

    def test_auth_failure_and_connect_only_do_not_prove_required_outcomes(self):
        for index, value in ((0, 'connected'), (1, 'auth-rejected'), (3, 'auth-rejected'), (4, 'http-response')):
            doc = sample()
            doc['checks'][index]['result'] = value
            with self.assertRaisesRegex(ValueError, 'wrong route or result class'):
                pairs(doc, 2)

    def test_sql_read_with_role_from_another_pilot_database_is_rejected(self):
        doc = sample()
        doc['checks'][1]['role'] = 'messages_sdd'
        with self.assertRaisesRegex(ValueError, 'wrong database or SQL role'):
            pairs(doc, 2)

    def test_cli_returns_sanitized_stop_on_wrong_result(self):
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp) / 'fixture.json'
            doc = sample()
            cmd = [sys.executable, '-B', str(Path(__file__).with_name('check_network_pairs.py')),
                   str(p), '--max-gap-seconds', '2']
            p.write_text(json.dumps(doc), encoding='utf-8')
            ok = subprocess.run(cmd, capture_output=True, check=True, timeout=5)
            self.assertEqual(json.loads(ok.stdout)['scope'], 'DO-P2/tcp-pair-consistency-only')
            doc['checks'][-1]['result'] = 'fixture-unreviewed-value'
            p.write_text(json.dumps(doc), encoding='utf-8')
            stop = subprocess.run(cmd, capture_output=True, timeout=5)
            self.assertEqual(stop.returncode, 1)
            self.assertEqual(json.loads(stop.stdout)['result'], 'STOP')
            self.assertNotIn(b'fixture-unreviewed-value', stop.stdout + stop.stderr)


if __name__ == '__main__':
    unittest.main()
