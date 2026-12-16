from copy import deepcopy
import unittest
from uuid import UUID

from compare_journal import compare, require_replay_product, validate


def ident(n):
    return str(UUID(int=n))


def sample(second):
    return {
        'runId': ident(1), 'product': 'TestPilot', 'recipient': '@Test@TestPilot',
        'eventA': ident(4), 'messageA': ident(2), 'messageB': ident(3),
        'systemId': '7770000000000000001', 'database': 'messages_sdd',
        'databaseOid': 12343, 'journalOid': 12344, 'sequenceOid': 12345,
        'utc': f'2026-01-01T00:00:{second:02d}+00:00',
        'events': [
            {'slot': 'A', 'eventId': ident(4), 'messageId': ident(2), 'sequence': 11, 'payloadSha256': 'a' * 64},
            {'slot': 'B', 'eventId': ident(5), 'messageId': ident(3), 'sequence': 16, 'payloadSha256': 'b' * 64},
        ],
    }


class TestJournalWitness(unittest.TestCase):
    def test_replay_gate_accepts_exact_chat_only(self):
        chat = dict(sample(1), product='Chat')
        require_replay_product(chat)
        for product in ('chat', 'Chat ', 'SddReplayPilot', 'SddReplayControl', None):
            with self.subTest(product=product), self.assertRaisesRegex(ValueError, 'synthetic Chat experiment'):
                require_replay_product(chat, dict(sample(2), product=product))

    def test_exact_identity_across_versions(self):
        self.assertEqual(compare(sample(1), sample(2)),
                         {'result': 'PASS', 'eventIdB': ident(5), 'sequenceB': 16})

    def test_stop_before_switch_if_b_missing_or_duplicate(self):
        for size in (1, 3):
            before = sample(1)
            before['events'] = (before['events'] + [deepcopy(before['events'][1])])[:size]
            with self.assertRaises(ValueError):
                validate(before)

    def test_stop_on_changed_event_message_or_sequence(self):
        for key, value in (('eventId', ident(6)), ('messageId', ident(22)), ('sequence', 17), ('sequence', 10)):
            after = sample(2)
            after['events'][1][key] = value
            with self.assertRaises(ValueError):
                compare(sample(1), after)

    def test_require_payload_hashes_and_reject_same_id_payload_rewrite(self):
        for index in (0, 1):
            for value in (None, '', 'b' * 63, 'Z' * 64, 313):
                before = sample(1)
                before['events'][index]['payloadSha256'] = value
                with self.assertRaisesRegex(ValueError, 'missing or malformed journal payload hash'):
                    validate(before)
            before, after = sample(1), sample(2)
            after['events'][index]['payloadSha256'] = 'f' * 64
            with self.assertRaisesRegex(ValueError, 'journal rows or observation order differ'):
                compare(before, after)

    def test_stop_on_wrong_pg_or_subscription(self):
        for key, value in (('systemId', '7770000000000000002'), ('database', 'chat_messages'),
                           ('recipient', '@Other@TestPilot'), ('product', 'TestOther')):
            after = sample(2)
            after[key] = value
            with self.assertRaises(ValueError):
                compare(sample(1), after)

    def test_existing_rows_do_not_hide_recreated_database_table_or_sequence(self):
        for field in ('databaseOid', 'journalOid', 'sequenceOid'):
            after = sample(2)
            after[field] = 12346
            with self.assertRaisesRegex(ValueError, 'scope, journal rows or observation order differ'):
                compare(sample(1), after)
            for invalid in (None, False, '12345', 0, 2**32):
                after[field] = invalid
                with self.assertRaisesRegex(ValueError, 'invalid PostgreSQL journal identity'):
                    validate(after)

    def test_stop_on_wrong_a_cursor_or_receipt_order(self):
        before = sample(1)
        before['eventA'] = before['messageA']
        with self.assertRaises(ValueError):
            validate(before)
        with self.assertRaises(ValueError):
            compare(sample(2), sample(2))

    def test_utc_timestamp_accepts_z_and_explicit_zero_offset_only(self):
        before, after = sample(1), sample(2)
        before['utc'] = before['utc'].replace('+00:00', 'Z')
        self.assertEqual(compare(before, after)['result'], 'PASS')
        for suffix in ('', '+03:00'):
            before['utc'] = '2026-01-01T00:00:01' + suffix
            with self.assertRaisesRegex(ValueError, 'explicitly be UTC'):
                validate(before)


if __name__ == '__main__':
    unittest.main()
