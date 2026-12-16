#!/usr/bin/env python3
"""Compare two local DO-P3/P4 JSON witnesses; no database or network access."""

import argparse
import json
from pathlib import Path
import re
from uuid import UUID

from pilot_time import observed_utc

REPLAY_PRODUCT = 'Chat'


def require_replay_product(*docs):
    if any(doc.get('product') != REPLAY_PRODUCT for doc in docs):
        raise ValueError('A/B journal must be for the synthetic Chat experiment, not SSE admission')


def canonical_uuid(value):
    return isinstance(value, str) and str(UUID(value)) == value


def valid_oid(value):
    return type(value) is int and 0 < value <= 2**32 - 1


def match_initial_database(doc, roles):
    version = roles['serverVersionNum']
    if ((roles['result'], roles['scope'], roles['systemId'], roles['messagesDatabaseOid'])
            != ('PASS', 'DO-P2/database-roles-only', doc['systemId'], doc['databaseOid'])
            or not valid_oid(roles['messagesDatabaseOid']) or type(version) is not int or not 160000 <= version < 170000):
        raise ValueError('journal differs from the initial PostgreSQL 16 database receipt')


def validate(doc):
    keys = ('runId', 'eventA', 'messageA', 'messageB')
    if not isinstance(doc, dict) or not all(canonical_uuid(doc[k]) for k in keys):
        raise ValueError('invalid identifiers')
    if doc['database'] != 'messages_sdd' or not re.fullmatch(r'[1-9][0-9]{0,19}', doc['systemId']):
        raise ValueError('wrong database or invalid system ID')
    for field in ('databaseOid', 'journalOid', 'sequenceOid'):
        if not valid_oid(doc.get(field)):
            raise ValueError(f'invalid PostgreSQL journal identity: {field}')
    if doc['messageA'] == doc['messageB'] or not all(isinstance(doc[k], str) and doc[k]
                                                     for k in ('product', 'recipient')):
        raise ValueError('ambiguous request scope')
    ts = observed_utc(doc['utc'])
    a, b = doc['events']
    if (a['slot'], b['slot'], a['messageId'], b['messageId'], a['eventId']) != (
            'A', 'B', doc['messageA'], doc['messageB'], doc['eventA']):
        raise ValueError('missing or ambiguous A/B identity')
    if (not canonical_uuid(b['eventId']) or a['eventId'] == b['eventId']
            or type(a['sequence']) is not int or type(b['sequence']) is not int
            or not 0 < a['sequence'] < b['sequence']):
        raise ValueError('invalid B identity or journal order')
    if not all(isinstance(e.get('payloadSha256'), str) and re.fullmatch(r'[0-9a-f]{64}', e['payloadSha256'])
               for e in (a, b)):
        raise ValueError('missing or malformed journal payload hash')
    scope = tuple(doc[k] for k in (*keys, 'database', 'systemId', 'databaseOid', 'journalOid', 'sequenceOid',
                                   'product', 'recipient'))
    events = tuple((e['eventId'], e['messageId'], e['sequence'], e['payloadSha256']) for e in (a, b))
    return scope, events, ts


def compare(before, after):
    scope_before, events_before, ts_before = validate(before)
    scope_after, events_after, ts_after = validate(after)
    if scope_before != scope_after or events_before != events_after or ts_before >= ts_after:
        raise ValueError('scope, journal rows or observation order differ')
    return {'result': 'PASS', 'eventIdB': events_before[1][0], 'sequenceB': events_before[1][2]}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('before', type=Path)
    p.add_argument('after', type=Path, nargs='?')
    p.add_argument('--database-roles', type=Path, required=True)
    args = p.parse_args()
    try:
        before = json.loads(args.before.read_text(encoding='utf-8-sig'))
        roles = json.loads(args.database_roles.read_text(encoding='utf-8-sig'))
        match_initial_database(before, roles)
        require_replay_product(before)
        if args.after is None:
            _, events, _ = validate(before)
            result = {'result': 'PASS', 'scope': 'before-only',
                      'eventIdB': events[1][0], 'sequenceB': events[1][2]}
        else:
            after = json.loads(args.after.read_text(encoding='utf-8-sig'))
            require_replay_product(after)
            result = compare(before, after)
    except (OSError, KeyError, TypeError, ValueError, AttributeError):
        print('{"result":"STOP","reason":"invalid, absent or mismatched journal witnesses"}')
        return 1
    print(json.dumps(result, separators=(',', ':')))
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
