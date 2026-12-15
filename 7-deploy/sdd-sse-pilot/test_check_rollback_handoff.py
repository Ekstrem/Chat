import unittest

from check_rollback_handoff import handoff
from compare_journal import compare as compare_journal
from check_postgres_storage import compare as compare_storage
from test_compare_journal import sample
from test_check_postgres_storage import receipt


def captures():
    journal_rust, journal_dotnet = sample(1), sample(5)
    storage_rust = receipt('rust', observed_at='2026-01-01T00:00:02Z')
    storage_dotnet = receipt('dotnet', observed_at='2026-01-01T00:00:06Z')
    timeline = dict(runId=storage_rust['runId'], messagesDeploymentUid=storage_rust['messagesDeploymentUid'],
                    rustPodUid=storage_rust['messagesPodUid'], dotnetPodUid=storage_dotnet['messagesPodUid'],
                    rustAbsentAt='2026-01-01T00:00:03Z', dotnetReadyAt='2026-01-01T00:00:04Z')
    return [journal_rust, journal_dotnet, storage_rust, storage_dotnet, timeline]


class TestHandoff(unittest.TestCase):
    def test_scoped_receipt_does_not_claim_replay(self):
        data = captures()
        report = handoff(*data)
        self.assertEqual(report['result'], 'PASS')
        self.assertEqual(report['scope'], 'DO-P3/P4-inputs-only')
        self.assertEqual(report['eventIdB'], data[0]['events'][1]['eventId'])

    def test_independent_pass_without_same_run_is_rejected(self):
        data = captures()
        data[0]['runId'] = data[1]['runId'] = '00000000-0000-0000-0000-000000000022'
        self.assertEqual(compare_journal(*data[:2])['result'], 'PASS')
        self.assertEqual(compare_storage(*data[2:4])['result'], 'PASS')
        with self.assertRaisesRegex(ValueError, 'different pilot'):
            handoff(*data)

    def test_late_before_capture_does_not_pass_combined_check(self):
        data = captures()
        data[0]['utc'] = '2026-01-01T00:00:03Z'
        self.assertEqual(compare_journal(*data[:2])['result'], 'PASS')
        with self.assertRaisesRegex(ValueError, 'do not bracket'):
            handoff(*data)

    def test_out_of_order_or_unrelated_timeline(self):
        data = captures()
        data[-1]['dotnetReadyAt'] = '2026-01-01T00:00:02Z'
        with self.assertRaisesRegex(ValueError, 'do not bracket'):
            handoff(*data)
        data = captures()
        data[-1]['dotnetPodUid'] = 'old-pod'
        with self.assertRaisesRegex(ValueError, 'other Messages instances'):
            handoff(*data)


if __name__ == '__main__':
    unittest.main()
