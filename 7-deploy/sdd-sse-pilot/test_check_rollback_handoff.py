import unittest

from check_messages_endpoint import stopped_endpoint
from check_rollback_handoff import handoff
from compare_journal import compare as compare_journal
from check_postgres_storage import compare as compare_storage
from test_compare_journal import sample
from test_check_postgres_storage import receipt
from test_check_messages_endpoint import stopped_captures


def captures():
    journal_rust, journal_dotnet = sample(1), sample(5)
    storage_rust = receipt('rust', observed_at='2026-01-01T00:00:02Z')
    storage_dotnet = receipt('dotnet', observed_at='2026-01-01T00:00:06Z')
    timeline = dict(runId=storage_rust['runId'], messagesDeploymentUid=storage_rust['messagesDeploymentUid'],
                    rustPodUid=storage_rust['messagesPodUid'], dotnetPodUid=storage_dotnet['messagesPodUid'],
                    rustAbsentAt='2026-01-01T00:00:03Z', dotnetReadyAt='2026-01-01T00:00:04Z')
    timeline['journalWindows'] = {
        'rust': dict(dbReceiptUtc=journal_rust['utc'], startedAt='2026-01-01T00:00:01Z',
                     finishedAt='2026-01-01T00:00:02Z'),
        'dotnet': dict(dbReceiptUtc=journal_dotnet['utc'], startedAt='2026-01-01T00:00:05Z',
                       finishedAt='2026-01-01T00:00:06Z'),
    }
    deploy, pods, slices, previous = stopped_captures()
    deploy['metadata']['uid'] = previous['deploymentUid'] = timeline['messagesDeploymentUid']
    previous['podUid'] = timeline['rustPodUid']
    stop = stopped_endpoint('rust', deploy, pods, slices, previous)
    return [journal_rust, journal_dotnet, storage_rust, storage_dotnet, timeline, stop]


class TestHandoff(unittest.TestCase):
    def test_scoped_receipt_does_not_claim_replay(self):
        data = captures()
        report = handoff(*data)
        self.assertEqual(report['result'], 'PASS')
        self.assertEqual(report['scope'], 'DO-P3/P4-inputs-only')
        self.assertEqual(report['eventIdB'], data[0]['events'][1]['eventId'])
        self.assertEqual(report['messagesStoppedGeneration'], data[-1]['generation'])
        self.assertEqual(report['postgresInitConfigMapUid'], data[2]['configMapUid'])
        self.assertEqual(report['postgresInitScriptSha256'], data[2]['scriptSha256'])

    def test_independent_pass_without_same_run_is_rejected(self):
        data = captures()
        data[0]['runId'] = data[1]['runId'] = '00000000-0000-0000-0000-000000000022'
        self.assertEqual(compare_journal(*data[:2])['result'], 'PASS')
        self.assertEqual(compare_storage(*data[2:4])['result'], 'PASS')
        with self.assertRaisesRegex(ValueError, 'different pilot'):
            handoff(*data)

    def test_late_before_capture_does_not_pass_combined_check(self):
        data = captures()
        data[-2]['journalWindows']['rust']['finishedAt'] = '2026-01-01T00:00:03Z'
        self.assertEqual(compare_journal(*data[:2])['result'], 'PASS')
        with self.assertRaisesRegex(ValueError, 'do not bracket'):
            handoff(*data)

    def test_postgres_clock_offset_does_not_change_phase_order(self):
        for before, after in (('2026-01-01T00:00:05Z', '2026-01-01T00:00:09Z'),
                              ('2025-12-31T23:59:57Z', '2026-01-01T00:00:01Z')):
            data = captures()
            windows = data[-2]['journalWindows']
            data[0]['utc'] = windows['rust']['dbReceiptUtc'] = before
            data[1]['utc'] = windows['dotnet']['dbReceiptUtc'] = after
            self.assertEqual(handoff(*data)['result'], 'PASS')

    def test_after_query_must_start_after_ready_on_operator_clock(self):
        data = captures()
        data[-2]['journalWindows']['dotnet']['startedAt'] = '2026-01-01T00:00:03Z'
        with self.assertRaisesRegex(ValueError, 'do not bracket'):
            handoff(*data)

    def test_rejects_reversed_window_or_other_journal_receipt(self):
        data = captures()
        data[-2]['journalWindows']['rust']['startedAt'] = '2026-01-01T00:00:03Z'
        with self.assertRaisesRegex(ValueError, 'window is reversed'):
            handoff(*data)
        data = captures()
        data[-2]['journalWindows']['rust']['dbReceiptUtc'] = '2026-01-01T00:00:00Z'
        with self.assertRaisesRegex(ValueError, 'another journal receipt'):
            handoff(*data)

    def test_out_of_order_or_unrelated_timeline(self):
        data = captures()
        data[-2]['dotnetReadyAt'] = '2026-01-01T00:00:02Z'
        with self.assertRaisesRegex(ValueError, 'do not bracket'):
            handoff(*data)
        data = captures()
        data[-2]['dotnetPodUid'] = 'old-pod'
        with self.assertRaisesRegex(ValueError, 'other Messages instances'):
            handoff(*data)

    def test_unrelated_stop_receipt_is_rejected(self):
        for field, value in (('previousPodUid', 'unrelated'), ('deploymentUid', 'unrelated'),
                             ('previousImplementation', 'dotnet'), ('phase', 'rust')):
            data = captures()
            data[-1][field] = value
            with self.assertRaisesRegex(ValueError, 'stop receipt refers to another'):
                handoff(*data)

    def test_stop_generation_must_join_the_exact_ready_phases(self):
        for field, value in (('previousGeneration', 5), ('generation', 7), ('generation', 10)):
            data = captures()
            data[-1][field] = value
            with self.assertRaisesRegex(ValueError, 'stop generation is unrelated'):
                handoff(*data)


if __name__ == '__main__':
    unittest.main()
