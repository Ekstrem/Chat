import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from check_messages_endpoint import CONFIG
from check_network_pairs import pairs, synthetic_source
from check_postgres_storage import READY_SCOPE
from render import IMAGES, NODE, NS, labels

SYNTHETIC_UID = 'd90fbf7f-7c47-438c-b271-cbe64d5ef2d4'
SYNTHETIC_IMAGE = 'localhost/do168-test-source@sha256:' + 'b'*64
SYNTHETIC_IP = '192.0.2.5'
SYNTHETIC_AT = '2026-01-01T00:00:08Z'


def synthetic_fixture():
    app = dict(name='probe', image=SYNTHETIC_IMAGE, imagePullPolicy='Never', command=['fixture-idle'],
               securityContext={'allowPrivilegeEscalation': False})
    return dict(apiVersion='v1', kind='Pod', metadata=dict(namespace=NS, name='fixture-negative', uid=SYNTHETIC_UID),
                spec=dict(nodeName=NODE, nodeSelector={'kubernetes.io/hostname': NODE}, containers=[app],
                          restartPolicy='Never', automountServiceAccountToken=False, enableServiceLinks=False,
                          securityContext={'seccompProfile': {'type': 'RuntimeDefault'}}),
                status=dict(phase='Running', podIP=SYNTHETIC_IP, conditions=[{'type': 'Ready', 'status': 'True'}],
                            containerStatuses=[dict(name='probe', ready=True, state={'running': {}},
                                                    imageID=SYNTHETIC_IMAGE)]))


def dotnet_candidate_fixture():
    pod = synthetic_fixture()
    pod['spec']['activeDeadlineSeconds'] = 120
    app, = pod['spec']['containers']
    app.update(image=IMAGES['dotnet'], command=['/usr/bin/sleep'], args=['120'], resources={
        'requests': {'cpu': '20m', 'memory': '32Mi'}, 'limits': {'cpu': '100m', 'memory': '96Mi'}})
    app['securityContext'].update(runAsNonRoot=True, readOnlyRootFilesystem=True, runAsUser=65534, runAsGroup=65534,
                                  capabilities={'drop': ['ALL']})
    status = pod['status']
    status['startTime'] = '2026-01-01T00:00:00Z'
    status['containerStatuses'][0].update(imageID='containerd://' + CONFIG['dotnet'], restartCount=0,
                                         state={'running': {'startedAt': '2026-01-01T00:00:02Z'}})
    return pod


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
    checks[2]['httpWitness'] = dict(exitCode=0, summary='net03|192.0.2.4|192.0.2.2|8092|200|0|1|http://192.0.2.2:8092/hc\n')
    for row in checks[-2:]:
        row.update(sourceUid=SYNTHETIC_UID, sourceIp=SYNTHETIC_IP, tcpWitness=dict(
            exitCode=124, summary=f"{row['id']}|{row['targetIp']}|{row['port']}|begin\n", stderrEmpty=True))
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
    return with_source(doc, gap, *ready_inputs())


def with_source(doc, gap, *ready, pod=None, **overrides):
    args = dict(synthetic_uid=SYNTHETIC_UID, synthetic_image=SYNTHETIC_IMAGE, synthetic_observed_at=SYNTHETIC_AT)
    return pairs(doc, gap, *ready, synthetic_fixture() if pod is None else pod, **(args | overrides))


class TestPairs(unittest.TestCase):
    def test_exact_legacy_candidate_only_passes_as_inert_bounded_nonroot_pod(self):
        kwargs = dict(expected_uid=SYNTHETIC_UID, image=IMAGES['dotnet'], config_id=CONFIG['dotnet'],
                      observed_at=SYNTHETIC_AT)
        self.assertEqual(str(synthetic_source(dotnet_candidate_fixture(), **kwargs)[0]), SYNTHETIC_IP)
        for case in ('entrypoint', 'args', 'root', 'writable', 'capabilities', 'deadline', 'resources'):
            pod = dotnet_candidate_fixture()
            spec = pod['spec']; app, = spec['containers']; security = app['securityContext']
            if case == 'entrypoint': del app['command']
            elif case == 'args': app['args'] = ['infinity']
            elif case == 'root': security['runAsUser'] = 0
            elif case == 'writable': security['readOnlyRootFilesystem'] = False
            elif case == 'capabilities': del security['capabilities']
            elif case == 'deadline': spec['activeDeadlineSeconds'] = 121
            else: del app['resources']
            with self.subTest(case=case), self.assertRaisesRegex(ValueError, 'not the reviewed inert profile'):
                synthetic_source(pod, **kwargs)

    def test_self_consistent_wrong_config_cannot_repin_legacy_candidate(self):
        pod = dotnet_candidate_fixture()
        other = 'sha256:' + 'c'*64
        pod['status']['containerStatuses'][0]['imageID'] = 'containerd://' + other
        with self.assertRaisesRegex(ValueError, 'unexpected config digest'):
            synthetic_source(pod, expected_uid=SYNTHETIC_UID, image=IMAGES['dotnet'], config_id=other,
                             observed_at=SYNTHETIC_AT)

    def test_self_consistent_alias_cannot_select_generic_profile_for_legacy_digest(self):
        pod = synthetic_fixture()
        alias = 'localhost/another-name@' + IMAGES['dotnet'].split('@')[1]
        pod['spec']['containers'][0]['image'] = alias
        pod['status']['containerStatuses'][0]['imageID'] = alias
        with self.assertRaisesRegex(ValueError, 'exact reviewed reference'):
            synthetic_source(pod, expected_uid=SYNTHETIC_UID, image=alias, config_id=None,
                             observed_at=SYNTHETIC_AT)

    def test_candidate_snapshot_must_follow_initial_start_and_precede_deadline(self):
        for observed_at, restarted in (('2026-01-01T00:00:01Z', False), ('2026-01-01T00:02:00Z', False),
                                       (SYNTHETIC_AT, True)):
            pod = dotnet_candidate_fixture()
            pod['status']['containerStatuses'][0]['restartCount'] = int(restarted)
            with self.subTest(observed_at=observed_at, restarted=restarted), self.assertRaisesRegex(
                    ValueError, 'outside the initial pod lifetime'):
                synthetic_source(pod, expected_uid=SYNTHETIC_UID, image=IMAGES['dotnet'], config_id=CONFIG['dotnet'],
                                 observed_at=observed_at)

    def test_candidate_negative_probes_must_complete_strictly_before_deadline(self):
        for timestamp, allowed in (('2026-01-01T00:01:59.999999Z', True), ('2026-01-01T00:02:00Z', False)):
            doc = sample()
            for row in doc['checks']: row['observedAt'] = timestamp
            kwargs = dict(pod=dotnet_candidate_fixture(), synthetic_image=IMAGES['dotnet'],
                          synthetic_config_id=CONFIG['dotnet'])
            if allowed:
                self.assertEqual(with_source(doc, 2, *ready_inputs(), **kwargs)['syntheticPodDeadlineAt'],
                                 '2026-01-01T00:02:00+00:00')
            else:
                with self.assertRaisesRegex(ValueError, 'at or after the synthetic pod deadline'):
                    with_source(doc, 2, *ready_inputs(), **kwargs)

    def test_pairs_allow_positive_on_either_side_and_do_not_claim_dns(self):
        after = check(sample(), 1)
        self.assertEqual(after['result'], 'PASS')
        self.assertEqual(after['dns'], 'NOT VERIFIED')
        self.assertEqual(after['pairs'], {'NET-05': 'NET-02', 'NET-06': 'NET-03'})
        self.assertEqual(after['syntheticPodUid'], SYNTHETIC_UID)

    def test_net03_uses_exact_direct_receipt_not_an_application_auth_verdict(self):
        for code in ('200', '302', '403', '503'):
            doc = sample()
            witness = doc['checks'][2]['httpWitness']
            witness['summary'] = witness['summary'].replace('|200|', f'|{code}|')
            self.assertEqual(check(doc, 2)['pairs']['NET-06'], 'NET-03')

    def test_net03_rejects_replayed_or_misdirected_http_receipt(self):
        substitutions = (('192.0.2.4', '192.0.2.100'), ('192.0.2.2', '192.0.2.101'), ('|8092|', '|8080|'),
                         ('|200|', '|000|'), ('|0|1|', '|1|2|'), ('|0|1|', '|0|0|'), ('/hc', '/another'),
                         ('\n', '\nnet03|extra\n'))
        for old, new in substitutions:
            doc = sample(); witness = doc['checks'][2]['httpWitness']
            witness['summary'] = witness['summary'].replace(old, new)
            with self.subTest(new=new), self.assertRaisesRegex(ValueError, 'HTTP receipt'):
                check(doc, 2)
        doc = sample(); doc['checks'][2]['httpWitness']['exitCode'] = 28
        with self.assertRaisesRegex(ValueError, 'did not complete'):
            check(doc, 2)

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

    def test_negative_tcp_receipt_rejects_non_timeout_or_wrong_route(self):
        for field, value in (('exitCode', 0), ('exitCode', 42), ('exitCode', 126), ('exitCode', 137),
                             ('stderrEmpty', False), ('summary', ''), ('summary', 'NET-05|192.0.2.3|5432|begin\n'),
                             ('summary', 'NET-06|192.0.2.2|8092|begin\nconnected\n'),
                             ('summary', 'NET-06|192.0.2.2|8092|begin\nconnect-error\n')):
            doc = sample()
            doc['checks'][-1]['tcpWitness'][field] = value
            with self.subTest(field=field, value=value), self.assertRaisesRegex(ValueError, 'negative control'):
                check(doc, 2)

    def test_immediate_tcp_refusal_counts_as_isolation(self):
        # AR decision (Chat fb61f686, Git d4aea50): an RST refusal with the
        # begin+connect-error markers and empty stderr is isolation evidence
        # equal to the silent 2s drop.
        for row, index in (('NET-05', -2), ('NET-06', -1)):
            doc = sample()
            negative = doc['checks'][index]
            negative['tcpWitness'] = dict(
                exitCode=42, summary=f"{row}|{negative['targetIp']}|{negative['port']}|begin\nconnect-error",
                stderrEmpty=True)
            self.assertEqual(check(doc, 2)['result'], 'PASS')
        for row, index, mutation in (('NET-05', -2, {'exitCode': 124}),
                                     ('NET-06', -1, {'summary': 'extra'})):
            doc = sample()
            witness = doc['checks'][index]['tcpWitness']
            witness.update(exitCode=42, summary=witness['summary'].rstrip('\n') + '\nconnect-error\n')
            witness.update(mutation)
            with self.subTest(row=row, mutation=mutation), self.assertRaisesRegex(ValueError, 'bounded drop nor a TCP refusal'):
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
                    before = row[field]
                    row[field] = value
                    if field == 'targetIp' and 'sqlWitness' in row:
                        row['sqlWitness']['serverIp'] = value
                    if field == 'targetIp' and 'httpWitness' in row:
                        report = row['httpWitness']
                        report['summary'] = report['summary'].replace(before, value)
                    if field == 'targetIp' and 'tcpWitness' in row:
                        report = row['tcpWitness']
                        report['summary'] = report['summary'].replace(before, value)
            with self.assertRaisesRegex(ValueError, 'differs from the checked pod'):
                check(doc, 2)

    def test_namespace_and_pg_run_cannot_be_substituted(self):
        ns, pg, rust, access, roles = ready_inputs()
        with self.assertRaisesRegex(ValueError, 'wrong pilot namespace or run'):
            with_source(sample(), 2, 'replacement-ns', pg, rust, access, roles)
        pg['runId'] = '00000000-0000-0000-0000-000000000010'
        with self.assertRaisesRegex(ValueError, 'PostgreSQL target differs'):
            with_source(sample(), 2, ns, pg, rust, access, roles)

    def test_network_checks_cannot_precede_ready_receipts(self):
        ns, pg, rust, access, roles = ready_inputs()
        for receipt in (pg, rust, access):
            original = receipt['observedAt']
            receipt['observedAt'] = '2026-01-01T00:00:10Z'
            with self.assertRaisesRegex(ValueError, 'predate the checked endpoints'):
                with_source(sample(), 2, ns, pg, rust, access, roles)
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
                with_source(sample(), 2, ns, pg, rust, access, roles)

    def test_both_negative_rows_matching_each_other_is_not_enough(self):
        for field, value in (('sourceUid', 'another'), ('sourceIp', '192.0.2.111'),
                             ('observedAt', '2026-01-01T00:00:07Z')):
            doc = sample()
            for row in doc['checks'][-2:]: row[field] = value
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, 'checked synthetic pod'):
                check(doc, 2)

    def test_synthetic_source_cannot_match_service_selector_or_gain_host_access(self):
        for case in ('labels', 'hostNetwork', 'token', 'secret-env', 'second-container', 'pull-secret'):
            pod = synthetic_fixture(); spec = pod['spec']; app = spec['containers'][0]
            if case == 'labels': pod['metadata']['labels'] = labels('access')
            elif case == 'hostNetwork': spec['hostNetwork'] = True
            elif case == 'token': spec['automountServiceAccountToken'] = True
            elif case == 'secret-env': app['env'] = [{'name':'KEY','valueFrom':{'secretKeyRef':{'name':'synthetic'}}}]
            elif case == 'second-container': spec['containers'].append(dict(app, name='another'))
            else: spec['imagePullSecrets'] = [{'name': 'synthetic'}]
            with self.subTest(case=case), self.assertRaises(ValueError):
                with_source(sample(), 2, *ready_inputs(), pod=pod)

    def test_config_id_requires_independent_pin(self):
        pod = synthetic_fixture()
        config_id = 'sha256:' + 'c'*64
        pod['status']['containerStatuses'][0]['imageID'] = 'containerd://' + config_id
        with self.assertRaisesRegex(ValueError, 'wrong image'):
            with_source(sample(), 2, *ready_inputs(), pod=pod)
        self.assertEqual(with_source(sample(), 2, *ready_inputs(), pod=pod,
                                     synthetic_config_id=config_id)['result'], 'PASS')

    def test_cli_returns_sanitized_stop_on_wrong_result(self):
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp) / 'fixture.json'
            doc = sample()
            cmd = [sys.executable, '-B', str(Path(__file__).with_name('check_network_pairs.py')),
                    str(p), '--max-gap-seconds', '2']
            ns, pg, rust, access, roles = ready_inputs()
            cmd += ['--namespace-uid', ns, '--synthetic-uid', SYNTHETIC_UID, '--synthetic-image', SYNTHETIC_IMAGE,
                    '--synthetic-observed-at', SYNTHETIC_AT]
            for name, value in (('postgres-ready', pg), ('messages-ready', rust), ('access-ready', access),
                                 ('database-roles', roles), ('synthetic-pod', synthetic_fixture())):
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
