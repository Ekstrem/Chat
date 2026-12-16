import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from check_network_pairs import pairs
from check_postgres_storage import READY_SCOPE
from render import IMAGES, NS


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
    for row, oid, client in ((checks[0], 20014, '192.0.2.4'), (checks[1], 20019, '192.0.2.2')):
        row['sqlWitness'] = dict(result='PASS', scope='DO-P2/tcp-sql-session-only', database=row['database'],
                                 role=row['role'], databaseOid=oid, clientIp=client, serverIp=row['targetIp'],
                                 serverPort=row['port'])
    checks[-1]['observedAt'] = '2026-01-01T00:00:09Z'
    return dict(namespace='chat-sdd-pilot', namespaceUid='fixture-ns', checks=checks,
                 runId='00000000-0000-0000-0000-000000000001')


def ready_inputs():
    common = dict(result='PASS', namespace=NS, observedAt='2026-01-01T00:00:08Z')
    pg = dict(common, scope=READY_SCOPE, runId='00000000-0000-0000-0000-000000000001',
              imageRef=IMAGES['postgres'], postgresPodUid='fixture-postgres', postgresPodIp='192.0.2.3')
    rust = dict(common, phase='rust', imageRef=IMAGES['rust'], podUid='fixture-messages', podIp='192.0.2.4', port=8080)
    access = dict(common, phase='access', imageRef=IMAGES['access'], podUid='fixture-access', podIp='192.0.2.2', port=8092)
    roles = dict(result='PASS', scope='DO-P2/database-roles-only', serverVersionNum=160016,
                 messagesDatabaseOid=20014, accessDatabaseOid=20019)
    return 'fixture-ns', pg, rust, access, roles


def check(doc, gap):
    return pairs(doc, gap, *ready_inputs())


class TestPairs(unittest.TestCase):
    def test_pairs_allow_positive_on_either_side_and_do_not_claim_dns(self):
        after = check(sample(), 1)
        self.assertEqual(after['result'], 'PASS')
        self.assertEqual(after['dns'], 'NOT VERIFIED')
        self.assertEqual(after['pairs'], {'NET-05': 'NET-02', 'NET-06': 'NET-03'})

    def test_wrong_address_port_or_uid_fails_despite_reported_timeout(self):
        for field, value in (('targetIp', '192.0.2.17'), ('port', 8080),
                             ('targetUid', 'fixture-replaced'), ('sourceUid', 'fixture-other')):
            doc = sample()
            doc['checks'][-1][field] = value
            with self.assertRaises(ValueError):
                check(doc, 2)

    def test_only_recent_matching_positives_count(self):
        for field, value in (('pairedWith', 'NET-01'), ('observedAt', '2026-01-01T00:00:14Z')):
            doc = sample()
            doc['checks'][-1][field] = value
            with self.assertRaisesRegex(ValueError, 'within agreed gap'):
                check(doc, 2)

    def test_auth_failure_and_connect_only_do_not_prove_required_outcomes(self):
        for index, value in ((0, 'connected'), (1, 'auth-rejected'), (3, 'auth-rejected'), (4, 'http-response')):
            doc = sample()
            doc['checks'][index]['result'] = value
            with self.assertRaisesRegex(ValueError, 'wrong route or result class'):
                check(doc, 2)

    def test_sql_read_with_role_from_another_pilot_database_is_rejected(self):
        doc = sample()
        doc['checks'][1]['role'] = 'messages_sdd'
        with self.assertRaisesRegex(ValueError, 'wrong database or SQL role'):
            check(doc, 2)

    def test_self_consistent_target_substitution_cannot_pass(self):
        for role, field, value in (('postgres', 'targetIp', '192.0.2.17'),
                                   ('postgres', 'targetUid', 'fixture-other-postgres'),
                                   ('access', 'targetIp', '192.0.2.19'),
                                   ('messages', 'sourceUid', 'fixture-other-messages')):
            doc = sample()
            role_field = 'source' if field == 'sourceUid' else 'target'
            for row in doc['checks']:
                if row[role_field] == role:
                    row[field] = value
                    if field == 'targetIp' and 'sqlWitness' in row:
                        row['sqlWitness']['serverIp'] = value
            with self.assertRaisesRegex(ValueError, 'differs from the checked pod'):
                check(doc, 2)

    def test_namespace_and_pg_run_cannot_be_substituted(self):
        ns, pg, rust, access, roles = ready_inputs()
        with self.assertRaisesRegex(ValueError, 'wrong pilot namespace or run'):
            pairs(sample(), 2, 'replacement-ns', pg, rust, access, roles)
        pg['runId'] = '00000000-0000-0000-0000-000000000010'
        with self.assertRaisesRegex(ValueError, 'PostgreSQL target differs'):
            pairs(sample(), 2, ns, pg, rust, access, roles)

    def test_network_checks_cannot_precede_ready_receipts(self):
        ns, pg, rust, access, roles = ready_inputs()
        for receipt in (pg, rust, access):
            original = receipt['observedAt']
            receipt['observedAt'] = '2026-01-01T00:00:10Z'
            with self.assertRaisesRegex(ValueError, 'predate the checked endpoints'):
                pairs(sample(), 2, ns, pg, rust, access, roles)
            receipt['observedAt'] = original

    def test_sql_witness_rejects_clone_and_unrelated_tcp_route_with_same_names(self):
        for field, value, reason in (('databaseOid', 25000, 'checked database OID'),
                                     ('clientIp', '192.0.2.100', 'addresses differ'),
                                     ('serverIp', '192.0.2.100', 'addresses differ'),
                                     ('serverPort', 15432, 'addresses differ')):
            doc = sample()
            doc['checks'][1]['sqlWitness'][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, reason):
                check(doc, 2)

    def test_old_roles_receipt_and_reused_oid_fail_closed(self):
        for value in (None, 20014, True):
            ns, pg, rust, access, roles = ready_inputs()
            roles['accessDatabaseOid'] = value
            with self.assertRaisesRegex(ValueError, 'invalid baseline'):
                pairs(sample(), 2, ns, pg, rust, access, roles)

    def test_cli_returns_sanitized_stop_on_wrong_result(self):
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp) / 'fixture.json'
            doc = sample()
            cmd = [sys.executable, '-B', str(Path(__file__).with_name('check_network_pairs.py')),
                    str(p), '--max-gap-seconds', '2']
            ns, pg, rust, access, roles = ready_inputs()
            cmd += ['--namespace-uid', ns]
            for name, value in (('postgres-ready', pg), ('messages-ready', rust), ('access-ready', access),
                                ('database-roles', roles)):
                target = Path(tmp) / (name + '.json')
                target.write_text(json.dumps(value), encoding='utf-8')
                cmd += ['--' + name, str(target)]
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
