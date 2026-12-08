# Reference retry-loop for ADR-001 BE-04 verification (adapter side).
# Mirrors 07-notification-api.md "гонка уведомление раньше проекции".
# Usage: adapt to @BE's actual adapter (JS) once committed; keep the oracle invariants.

import itertools
import random


def adapter_retry(event, inbox_fn, *, max_attempts=8, backoff_ms=50):
    """Oracle per 07-notification-api.md (order is critical):
    1. messageId present in inbox.messages -> deliver (regardless of cursors)
    2. storeVersion >= V and messageId absent -> skip (not addressed / already read)
    3. else retry; bound exceeded -> pending."""
    V = event['version']
    M = event['messageId']
    for attempt in range(1, max_attempts + 1):
        inbox = inbox_fn()  # {'readUpTo', 'storeVersion', 'messages': [{'messageId',...}]}
        if any(m.get('messageId') == M for m in inbox['messages']):
            return 'deliver', attempt, True
        if inbox['storeVersion'] >= V:
            return 'skip', attempt, False
    return 'pending', max_attempts, False


def mk_inbox(store_version, read_up_to, message_ids):
    return {'storeVersion': store_version, 'readUpTo': read_up_to,
            'messages': [{'messageId': m} for m in message_ids]}


M = 'msg-1'
CASES = [
    # (name, event_version, inbox sequence per attempt, expected)
    ('happy: already projected', 100,
     [mk_inbox(100, 100, [M])], ('deliver', 1, True)),
    ('race: projection lags 3 attempts then lands', 100,
     [mk_inbox(99, 99, []), mk_inbox(99, 99, []), mk_inbox(99, 99, []), mk_inbox(100, 100, [M])],
     ('deliver', 4, True)),
    ('skip: store>=V, messageId absent (not addressed)', 100,
     [mk_inbox(101, 50, []), mk_inbox(101, 50, [])], ('skip', 1, False)),
    ('pending: store never reaches V within bound', 100,
     [mk_inbox(99, 99, [])] * 8, ('pending', 8, False)),
    ('role cursor lags, store fixed, message PRESENT -> must NOT skip', 100,
     [mk_inbox(100, 40, [M])], ('deliver', 1, True)),
    ('other message present, ours absent, store>=V -> skip (no false wake)', 100,
     [mk_inbox(105, 105, ['msg-OTHER'])], ('skip', 1, False)),
    ('ours present but store<V (partial projection) -> still deliver', 100,
     [mk_inbox(90, 90, [M])], ('deliver', 1, True)),
]


def run():
    fails = []
    for name, V, seq, expect in CASES:
        seq_iter = itertools.chain(seq, itertools.repeat(seq[-1]))
        got = adapter_retry({'version': V, 'messageId': M}, lambda: next(seq_iter))
        ok = got == expect
        if not ok:
            fails.append(name)
        print(f'{"OK " if ok else "XX "} {name:55s} -> {got}  {"" if ok else "EXPECTED " + str(expect)}')
    print()
    print('RESULT:', 'ALL PASS' if not fails else f'FAIL ({len(fails)}): {fails}')


if __name__ == '__main__':
    run()
