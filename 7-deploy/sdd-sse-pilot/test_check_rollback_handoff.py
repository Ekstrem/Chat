import unittest

from check_access_ready import preflight as canwrite_preflight
from check_messages_endpoint import CONFIG, current_endpoint, stopped_endpoint
from check_network_objects import check as check_network
from check_rollback_handoff import before_stop, handoff
from compare_journal import compare as compare_journal
from check_postgres_storage import compare as compare_storage
from check_sse_ready import CONTROL_PRODUCT, OBSERVED_SCOPE, PRODUCT, admission, confirm_admission
from render import IMAGES, NS
from test_compare_journal import sample
from test_check_postgres_storage import ready_receipt, receipt
from test_check_messages_endpoint import captures as endpoint_captures, stopped_captures
from test_check_network_objects import captures as network_captures, UID, OTHER_UID
from test_check_sse_ready import fixture


def captures():
    journal_rust, journal_dotnet = sample(1), sample(5)
    for journal in (journal_rust, journal_dotnet):
        journal.update(product='Chat', recipient='@SDDSyntheticRecipient@Chat')
    storage_rust = receipt('rust', observed_at='2026-01-01T00:00:02Z')
    storage_dotnet = receipt('dotnet', observed_at='2026-01-01T00:00:06Z')
    timeline = dict(runId=storage_rust['runId'], namespaceUid=UID, messagesDeploymentUid=storage_rust['messagesDeploymentUid'],
                    rustPodUid=storage_rust['messagesPodUid'], dotnetPodUid=storage_dotnet['messagesPodUid'],
                     rustAbsentAt='2026-01-01T00:00:03Z', dotnetReadyAt='2026-01-01T00:00:04Z',
                     chatSenderRole='@SDDSyntheticSender')
    timeline['journalWindows'] = {
        'rust': dict(dbReceiptUtc=journal_rust['utc'], startedAt='2026-01-01T00:00:01Z',
                     finishedAt='2026-01-01T00:00:02Z'),
        'dotnet': dict(dbReceiptUtc=journal_dotnet['utc'], startedAt='2026-01-01T00:00:05Z',
                       finishedAt='2026-01-01T00:00:06Z'),
    }
    timeline['rustBeforeRollback'] = dict(messageIdB=journal_rust['messageB'],
                                         sseDisconnectedAt='2026-01-01T00:00:00.600Z',
                                         messageBSendStartedAt='2026-01-01T00:00:00.700Z',
                                         messageBAckAt='2026-01-01T00:00:00.900Z')
    deploy, pods, slices, previous = stopped_captures()
    deploy['metadata']['uid'] = previous['deploymentUid'] = timeline['messagesDeploymentUid']
    previous['podUid'] = timeline['rustPodUid']
    stop = stopped_endpoint('rust', deploy, pods, slices, previous, observed_at=timeline['rustAbsentAt'])
    deploy, pods, slices = endpoint_captures('dotnet')
    deploy['metadata'].update(uid=timeline['messagesDeploymentUid'], generation=storage_dotnet['messagesGeneration'])
    deploy['status']['observedGeneration'] = deploy['metadata']['generation']
    pods['items'][0]['metadata']['uid'] = slices['items'][0]['endpoints'][0]['targetRef']['uid'] = timeline['dotnetPodUid']
    ready = current_endpoint('dotnet', deploy, pods, slices, observed_at=timeline['dotnetReadyAt'])
    roles = dict(result='PASS', scope='DO-P2/database-roles-only', systemId=journal_rust['systemId'],
                 messagesDatabaseOid=journal_rust['databaseOid'], serverVersionNum=160016)
    ns, policies, services = network_captures()
    net = [check_network(ns, UID, policies, services, run_id=timeline['runId'], phase=phase, observed_at=when)
           for phase, when in (('rust', '2026-01-01T00:00:00Z'), ('dotnet', '2026-01-01T00:00:06Z'))]
    rust_ready = dict(ready, phase='rust', podUid=timeline['rustPodUid'], generation=storage_rust['messagesGeneration'],
                      imageRef=IMAGES['rust'], imageID=CONFIG['rust'], observedAt='2026-01-01T00:00:00Z')
    admissions = []
    for endpoint, network, stamp, rechecked in ((rust_ready, net[0], '2026-01-01T00:00:00Z', '2026-01-01T00:00:00.500Z'),
                                                (ready, net[1], '2026-01-01T00:00:06Z', '2026-01-01T00:00:06.500Z')):
        replies = iter([(200, ''), (401, ''), (403, ''), (200, 'text/event-stream')])
        observed = admission(endpoint, endpoint['phase'], timeline['runId'], UID, fixture(PRODUCT),
                             fixture(CONTROL_PRODUCT), network=network, read=lambda *_: next(replies),
                             now=1000, clock=lambda: stamp)
        admissions.append(confirm_admission(observed, {**endpoint, 'observedAt': rechecked},
                                            endpoint['phase'], timeline['runId'], UID, network=network))
    access_replies = iter([(401, None), (403, None), (200, True), (200, False),
                           (401, None), (403, None), (200, True)])
    chat_canwrite = canwrite_preflight(fixture(PRODUCT, role='@service', kind='service', exp=4600),
                                       fixture(CONTROL_PRODUCT), now=1000, read=lambda *_: next(access_replies),
                                       run_id=timeline['runId'], chat_sender=timeline['chatSenderRole'],
                                       chat_recipient='@SDDSyntheticRecipient')
    rust_snapshot = {**admissions[0], 'namespace': NS, 'observedAt': timeline['journalWindows']['rust']['finishedAt']}
    docs = [journal_rust, journal_dotnet, storage_rust, storage_dotnet, timeline, stop, ready, roles,
            *net, *admissions, chat_canwrite, rust_snapshot, ready_receipt()]
    docs.append(before_stop(*before_stop_captures(docs)))
    return docs


def before_stop_captures(data=None):
    if data is None:
        data = captures()
    return [data[0], data[4], data[7], data[8], data[10], data[12], data[13], data[2], data[14]]


class TestHandoff(unittest.TestCase):
    def test_before_stop_works_without_dotnet_observations(self):
        data = captures()
        docs = before_stop_captures(data)
        for field in ('dotnetReadyAt', 'dotnetPodUid', 'rustAbsentAt'):
            del docs[1][field]
        del docs[1]['journalWindows']['dotnet']
        out = before_stop(*docs)
        self.assertEqual((out['result'], out['scope'], out['eventIdB']),
                         ('PASS', 'DO-P3/before-stop-inputs-only', docs[0]['events'][1]['eventId']))
        self.assertEqual(out['pvUid'], docs[8]['volumeUid'])
        self.assertEqual(out, data[-1])

    def test_before_stop_rejects_ready_older_than_sql_and_changed_rust_identity(self):
        for field, value, reason in (('observedAt', '2026-01-01T00:00:01.999999Z', 'must follow the first A/B read'),
                                     ('podUid', OTHER_UID, 'another run instance'),
                                     ('podIp', '192.0.2.77', 'endpoint changed after admission')):
            docs = before_stop_captures()
            docs[6][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, reason):
                before_stop(*docs)

    def test_before_stop_does_not_accept_a_pre_disconnect_send_or_wrong_network(self):
        docs = before_stop_captures()
        order = docs[1]['rustBeforeRollback']
        order['messageBSendStartedAt'] = order['sseDisconnectedAt']
        with self.assertRaisesRegex(ValueError, 'B send must follow'):
            before_stop(*docs)
        docs = before_stop_captures()
        docs[3]['serviceClusterIPs']['messages'] = ['192.0.2.77']
        with self.assertRaisesRegex(ValueError, 'wrong Rust network snapshot'):
            before_stop(*docs)

    def test_before_stop_requires_original_postgres_mount_and_rust_snapshot(self):
        for field in ('claimUid', 'volumeUid', 'postgresPodUid', 'postgresContainerId', 'configMapUid'):
            docs = before_stop_captures()
            docs[7][field] = 'recreated'
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, 'original ready receipt'):
                before_stop(*docs)
        for index, field, value, reason in (
                (7, 'messagesGeneration', 8, 'another Rust instance'),
                (7, 'observedAt', '2026-01-01T00:00:01.999999Z', 'predates the Rust endpoint snapshot'),
                (8, 'observedAt', '2026-01-01T00:00:02.000001Z', 'original ready receipt')):
            docs = before_stop_captures()
            docs[index][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, reason):
                before_stop(*docs)
        docs = before_stop_captures()
        docs[7]['volumePathSha256'] = docs[8]['volumePathSha256'] = 'f' * 64
        with self.assertRaisesRegex(ValueError, 'does not bind the reviewed PV path'):
            before_stop(*docs)

    def test_scoped_receipt_does_not_claim_replay(self):
        data = captures()
        report = handoff(*data)
        self.assertEqual(report['result'], 'PASS')
        self.assertEqual(report['scope'], 'DO-P3/P4-inputs-only')
        self.assertEqual(report['replayProduct'], 'Chat')
        self.assertEqual(report['chatCanWriteScope'], 'DO-P2/access-chat-pair-canwrite-only')
        self.assertEqual(report['beforeStopInputsSha256'], data[-1]['inputsSha256'])
        self.assertEqual(report['messageBAckAt'], data[4]['rustBeforeRollback']['messageBAckAt'])
        self.assertEqual(report['eventIdB'], data[0]['events'][1]['eventId'])
        self.assertEqual(report['messagesStoppedGeneration'], data[5]['generation'])
        self.assertEqual(report['dotnetReadyAt'], data[6]['observedAt'])
        self.assertEqual(report['postgresInitConfigMapUid'], data[2]['configMapUid'])
        self.assertEqual(report['postgresInitScriptSha256'], data[2]['scriptSha256'])
        self.assertEqual(report['pvSource'], data[2]['volumeSource'])
        self.assertEqual(report['pvPathSha256'], data[2]['volumePathSha256'])
        self.assertEqual(report['messagesDatabaseOid'], data[7]['messagesDatabaseOid'])
        self.assertEqual(report['journalOid'], data[0]['journalOid'])
        self.assertEqual(report['namespaceUid'], UID)
        self.assertEqual(report['networkDotnetObservedAt'], data[9]['observedAt'])
        self.assertEqual(report['dotnetAdmissionFinishedAt'], data[11]['finishedAt'])
        self.assertEqual(report['dotnetEndpointRecheckedAt'], data[11]['endpointRecheckedAt'])

    def test_handoff_requires_original_before_stop_inputs_even_if_both_journals_match(self):
        data = captures()
        for doc in data[:2]:
            doc['events'][1]['payloadSha256'] = 'f' * 64
        self.assertEqual(compare_journal(*data[:2])['result'], 'PASS')
        self.assertNotEqual(before_stop(*before_stop_captures(data))['inputsSha256'], data[-1]['inputsSha256'])
        with self.assertRaisesRegex(ValueError, 'before-stop receipt differs'):
            handoff(*data)
        data = captures()
        data[13] = dict(reversed(list(data[13].items())))
        data[4]['operatorNoteAfterRollback'] = 'appended after stop'
        self.assertEqual(handoff(*data)['result'], 'PASS')
        data[-1] = {'result': 'PASS', 'scope': 'DO-P3/before-stop-inputs-only'}
        with self.assertRaisesRegex(ValueError, 'before-stop receipt differs'):
            handoff(*data)

    def test_matching_admission_product_journals_do_not_pass_as_chat_replay(self):
        data = captures()
        for doc in data[:2]:
            doc.update(product=PRODUCT, recipient=f'@SyntheticRecipient@{PRODUCT}')
        self.assertEqual(compare_journal(*data[:2])['result'], 'PASS')
        with self.assertRaisesRegex(ValueError, 'synthetic Chat experiment'):
            handoff(*data)

    def test_chat_canwrite_must_match_run_and_actual_journal_pair(self):
        for field, value in (('scope', 'DO-P2/access-canwrite-only'), ('runId', OTHER_UID),
                             ('senderRole', '@SDDOther'), ('recipient', '@SDDOther@Chat')):
            data = captures()
            data[12][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, 'another run or Chat pair'):
                handoff(*data)
        data = captures()
        for doc in data[:2]:
            doc['recipient'] = '@SDDOther@Chat'
        self.assertEqual(compare_journal(*data[:2])['result'], 'PASS')
        with self.assertRaisesRegex(ValueError, 'another run or Chat pair'):
            handoff(*data)

    def test_chat_canwrite_rejects_claimed_pass_without_controls_or_reserve(self):
        data = captures()
        data[12]['checks'][-1]['allowed'] = 1
        with self.assertRaisesRegex(ValueError, 'incomplete Chat CanWrite controls'):
            handoff(*data)
        data = captures()
        data[12]['requiredServiceSeconds'] = data[12]['remainingServiceSeconds'] + 1
        with self.assertRaisesRegex(ValueError, 'invalid Chat CanWrite service JWT reserve'):
            handoff(*data)

    def test_rejects_complete_admission_from_another_pod_run_or_generation(self):
        for field, value in (('podUid', 'unrelated'), ('runId', OTHER_UID), ('generation', 9),
                             ('imageRef', IMAGES['rust']), ('checks', [{'check': 'health', 'status': 200}])):
            data = captures()
            data[11][field] = value
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, 'admission receipt is for another endpoint'):
                handoff(*data)

    def test_admission_not_reusable_from_other_phase_or_readiness_capture(self):
        data = captures()
        data[11]['endpointObservedAt'] = '2026-01-01T00:00:03Z'
        with self.assertRaisesRegex(ValueError, 'admission captures do not match'):
            handoff(*data)
        data = captures()
        data[10]['endpointRecheckedAt'] = '2026-01-01T00:00:02Z'
        with self.assertRaisesRegex(ValueError, 'admission captures do not match'):
            handoff(*data)

    def test_headers_alone_or_legacy_admission_cannot_pass_handoff(self):
        observed = captures()
        observed[11]['scope'] = OBSERVED_SCOPE
        with self.assertRaisesRegex(ValueError, 'admission receipt is for another endpoint'):
            handoff(*observed)
        legacy = captures()
        del legacy[11]['endpointRecheckedAt']
        with self.assertRaisesRegex(ValueError, 'recheck evidence is missing'):
            handoff(*legacy)

    def test_requires_current_monotonic_admission_timing_in_both_phases(self):
        for index in (10, 11):
            for value in (None, 45000000):
                data = captures()
                if value is None:
                    del data[index]['timing']
                else:
                    data[index]['timing']['elapsedUs'] = value
                with self.subTest(index=index, value=value), self.assertRaisesRegex(ValueError, 'monotonic timing evidence'):
                    handoff(*data)

    def test_unchanged_specs_do_not_hide_a_recreated_service_or_policy(self):
        for inventory in (1, 2):
            data = captures()
            docs = network_captures()
            docs[inventory]['items'][0]['metadata']['uid'] = OTHER_UID
            data[9] = check_network(docs[0], UID, *docs[1:], run_id=data[4]['runId'], phase='dotnet',
                                    observed_at=data[9]['observedAt'])
            self.assertEqual(data[9]['result'], 'PASS')
            with self.assertRaisesRegex(ValueError, 'network objects were replaced'):
                handoff(*data)

    def test_same_network_object_uids_do_not_hide_changed_cluster_ip(self):
        data = captures()
        data[9]['serviceClusterIPs']['messages'] = ['192.0.2.14']
        self.assertEqual(data[8]['objectUids'], data[9]['objectUids'])
        with self.assertRaisesRegex(ValueError, 'Service ClusterIPs changed'):
            handoff(*data)

    def test_consistent_network_replacement_cannot_be_substituted_after_sse_admission(self):
        data = captures()
        for index in (8, 9):
            data[index]['serviceClusterIPs']['messages'] = ['192.0.2.14']
        with self.assertRaisesRegex(ValueError, 'differs from the one used before SSE admission'):
            handoff(*data)

    def test_rejects_network_receipts_not_from_this_run_namespace_or_phase(self):
        for field, value in (('runId', OTHER_UID), ('namespaceUid', OTHER_UID), ('phase', 'bootstrap'),
                             ('scope', 'other'), ('result', 'STOP')):
            data = captures()
            data[9][field] = value
            with self.assertRaisesRegex(ValueError, 'network receipt is for another'):
                handoff(*data)

    def test_network_receipts_must_bracket_rollback(self):
        for index, when in ((8, '2026-01-01T00:00:03Z'), (9, '2026-01-01T00:00:03Z')):
            data = captures()
            data[index]['observedAt'] = when
            with self.assertRaisesRegex(ValueError, 'network captures do not bracket'):
                handoff(*data)

    def test_network_receipts_must_precede_admission_after_phase_readiness(self):
        self.assertEqual(handoff(*captures())['result'], 'PASS')  # Equal capture/start stamps are allowed.
        for index, when in ((8, '2025-12-31T23:59:59.999999Z'), (8, '2026-01-01T00:00:00.000001Z'),
                            (9, '2026-01-01T00:00:06.000001Z')):
            data = captures()
            data[index]['observedAt'] = when
            with self.subTest(index=index, when=when), self.assertRaisesRegex(ValueError, 'precede SSE admission'):
                handoff(*data)

    def test_independent_pass_without_same_run_is_rejected(self):
        data = captures()
        data[0]['runId'] = data[1]['runId'] = '00000000-0000-0000-0000-000000000022'
        self.assertEqual(compare_journal(*data[:2])['result'], 'PASS')
        self.assertEqual(compare_storage(*data[2:4])['result'], 'PASS')
        with self.assertRaisesRegex(ValueError, 'different pilot'):
            handoff(*data)

    def test_same_ready_endpoints_cannot_hide_a_changed_payload(self):
        data = captures()
        data[1]['events'][1]['payloadSha256'] = 'f' * 64
        self.assertEqual(compare_storage(*data[2:4])['result'], 'PASS')
        with self.assertRaisesRegex(ValueError, 'journal rows or observation order differ'):
            handoff(*data)

    def test_two_consistent_journals_cannot_hide_a_wrong_initial_database(self):
        for key, value in (('systemId', '7770000000000000002'), ('databaseOid', 36278)):
            data = captures()
            data[0][key] = data[1][key] = value
            self.assertEqual(compare_journal(*data[:2])['result'], 'PASS')
            with self.assertRaisesRegex(ValueError, 'initial PostgreSQL 16 database receipt'):
                handoff(*data)

    def test_rejects_unscoped_or_wrong_family_initial_database_receipt(self):
        for field, value in (('result', 'STOP'), ('scope', 'other'), ('serverVersionNum', 170012),
                             ('serverVersionNum', '160016'), ('messagesDatabaseOid', 12343.0)):
            data = captures()
            data[7][field] = value
            with self.assertRaisesRegex(ValueError, 'initial PostgreSQL 16 database receipt'):
                handoff(*data)
    def test_late_before_capture_does_not_pass_combined_check(self):
        data = captures()
        data[4]['journalWindows']['rust']['finishedAt'] = '2026-01-01T00:00:03Z'
        self.assertEqual(compare_journal(*data[:2])['result'], 'PASS')
        with self.assertRaisesRegex(ValueError, 'do not bracket'):
            handoff(*data)

    def test_b_send_must_follow_disconnect_and_finish_by_first_read(self):
        for field, stamp in (('sseDisconnectedAt', '2026-01-01T00:00:00.499999Z'),
                             ('messageBSendStartedAt', '2026-01-01T00:00:00.599999Z'),
                             ('messageBSendStartedAt', '2026-01-01T00:00:00.600Z'),
                             ('messageBAckAt', '2026-01-01T00:00:00.699999Z'),
                             ('messageBAckAt', '2026-01-01T00:00:01.000001Z')):
            data = captures()
            data[4]['rustBeforeRollback'][field] = stamp
            with self.subTest(field=field, stamp=stamp), self.assertRaisesRegex(ValueError, 'B send must follow'):
                handoff(*data)
        data = captures()
        data[4]['rustBeforeRollback']['messageBAckAt'] = data[4]['journalWindows']['rust']['startedAt']
        data[-1] = before_stop(*before_stop_captures(data))
        self.assertEqual(handoff(*data)['result'], 'PASS')

    def test_b_send_ack_must_refer_to_row_b_and_is_not_inferred(self):
        data = captures()
        data[4]['rustBeforeRollback']['messageIdB'] = data[0]['messageA']
        with self.assertRaisesRegex(ValueError, 'another journal message'):
            handoff(*data)
        data = captures()
        del data[4]['rustBeforeRollback']['messageBAckAt']
        with self.assertRaisesRegex(KeyError, 'messageBAckAt'):
            handoff(*data)

    def test_postgres_clock_offset_does_not_change_phase_order(self):
        for before, after in (('2026-01-01T00:00:05Z', '2026-01-01T00:00:09Z'),
                              ('2025-12-31T23:59:57Z', '2026-01-01T00:00:01Z')):
            data = captures()
            windows = data[4]['journalWindows']
            data[0]['utc'] = windows['rust']['dbReceiptUtc'] = before
            data[1]['utc'] = windows['dotnet']['dbReceiptUtc'] = after
            data[-1] = before_stop(*before_stop_captures(data))
            self.assertEqual(handoff(*data)['result'], 'PASS')

    def test_after_query_must_start_after_ready_on_operator_clock(self):
        data = captures()
        data[4]['journalWindows']['dotnet']['startedAt'] = '2026-01-01T00:00:03Z'
        with self.assertRaisesRegex(ValueError, 'do not bracket'):
            handoff(*data)

    def test_rejects_reversed_window_or_other_journal_receipt(self):
        data = captures()
        data[4]['journalWindows']['rust']['startedAt'] = '2026-01-01T00:00:03Z'
        with self.assertRaisesRegex(ValueError, 'window is reversed'):
            handoff(*data)
        data = captures()
        data[4]['journalWindows']['rust']['dbReceiptUtc'] = '2026-01-01T00:00:00Z'
        with self.assertRaisesRegex(ValueError, 'another journal receipt'):
            handoff(*data)

    def test_out_of_order_or_unrelated_timeline(self):
        data = captures()
        data[4]['dotnetReadyAt'] = data[6]['observedAt'] = '2026-01-01T00:00:02Z'
        with self.assertRaisesRegex(ValueError, 'do not bracket'):
            handoff(*data)
        data = captures()
        data[4]['dotnetPodUid'] = 'old-pod'
        with self.assertRaisesRegex(ValueError, 'other Messages instances'):
            handoff(*data)

    def test_unrelated_stop_receipt_is_rejected(self):
        for field, value in (('previousPodUid', 'unrelated'), ('deploymentUid', 'unrelated'),
                             ('previousImplementation', 'dotnet'), ('phase', 'rust')):
            data = captures()
            data[5][field] = value
            with self.assertRaisesRegex(ValueError, 'stop receipt refers to another'):
                handoff(*data)

    def test_stop_generation_must_join_the_exact_ready_phases(self):
        for field, value in (('previousGeneration', 5), ('generation', 7), ('generation', 10)):
            data = captures()
            data[5][field] = value
            with self.assertRaisesRegex(ValueError, 'stop generation is unrelated'):
                handoff(*data)

    def test_timeline_cannot_override_either_endpoint_timestamp(self):
        for field in ('rustAbsentAt', 'dotnetReadyAt'):
            data = captures()
            data[4][field] = data[4][field].replace('Z', '.125Z')
            with self.assertRaisesRegex(ValueError, 'does not match the two endpoint observations'):
                handoff(*data)

    def test_rejects_ready_receipt_from_another_endpoint(self):
        for field, value in (('phase', 'rust'), ('podUid', 'unrelated'), ('generation', 9),
                             ('imageID', 'unrelated'), ('imageRef', 'unrelated')):
            data = captures()
            data[6][field] = value
            with self.assertRaisesRegex(ValueError, 'another .NET endpoint'):
                handoff(*data)

    def test_both_endpoint_timestamps_are_required(self):
        for index in (5, 6):
            data = captures()
            del data[index]['observedAt']
            with self.assertRaisesRegex(KeyError, 'observedAt'):
                handoff(*data)


if __name__ == '__main__':
    unittest.main()
