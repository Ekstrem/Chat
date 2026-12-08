# Reference oracle for ADR-001 BE-03: SSE Last-Event-ID replay semantics.
# Mirrors 07-notification-api.md §SSE endpoint / «Завершение и возобновление».

class UnknownCursor(Exception):
    """Server MUST NOT silently skip when Last-Event-ID cannot be continued."""


class SseLog:
    """Durable integration log ordered by sequence; eventId is the SSE id."""
    def __init__(self, entries):
        # entries: list of dicts with eventId; order = publication order
        self._seq = {e['eventId']: i for i, e in enumerate(entries)}
        self._entries = entries

    def replay_after(self, last_event_id):
        if last_event_id is None:
            return []                      # no cursor -> live stream only, no replay
        if last_event_id not in self._seq:
            raise UnknownCursor(last_event_id)   # explicit resync, never silent skip
        return self._entries[self._seq[last_event_id] + 1:]

    def frame(self, e):
        return f"id: {e['eventId']}\nevent: {e['eventType']}\ndata: {e['data']}\n\n"


def client_reduce(frames, processed):
    """Adapter dedup: frames whose id already processed are dropped."""
    out = []
    for f in frames:
        eid = f.split('\n', 1)[0][len('id: '):]
        if eid not in processed:
            out.append(f)
            processed.add(eid)
    return out


E = [{'eventId': f'e{i}', 'eventType': 'chat.message-addressed.v1', 'data': f'{{"v":{i}}}', 'v': i}
     for i in range(1, 6)]
log = SseLog(E)

CASES = []
def case(name, got, expect):
    ok = got == expect
    CASES.append((name, ok, got, expect))

# 1. no cursor -> no replay (live only)
case('no Last-Event-ID -> no replay', [e['eventId'] for e in log.replay_after(None)], [])
# 2. reconnect after 2nd -> exactly 3,4,5
case('reconnect after e2 -> e3,e4,e5', [e['eventId'] for e in log.replay_after('e2')], ['e3', 'e4', 'e5'])
# 3. reconnect after last -> nothing
case('reconnect after e5 -> nothing', [e['eventId'] for e in log.replay_after('e5')], [])
# 4. unknown cursor -> explicit error, not []
try:
    got = log.replay_after('e-UNKNOWN')
    case('unknown Last-Event-ID -> raise (no silent skip)', got, 'RAISE')
except UnknownCursor:
    case('unknown Last-Event-ID -> raise (no silent skip)', 'RAISE', 'RAISE')
# 5. dedup: e2 delivered twice (SSE replay + polling) -> processed once
proc = set()
frames = [log.frame(E[1]), log.frame(E[1]), log.frame(E[2])]
case('dedup duplicate frames (replay+polling)', [f.split('\n')[0] for f in client_reduce(frames, proc)], ['id: e2', 'id: e3'])
# 6. frame format: id == eventId, event == type, data present
f = log.frame(E[0])
case('frame fields', (f.startswith('id: e1\nevent: chat.message-addressed.v1\ndata: '), f.endswith('\n\n')), (True, True))
# 7. heartbeat is a comment, not an event
hb = ': heartbeat\n\n'
case('heartbeat is comment (no id:)', hb.startswith(':') and 'id:' not in hb, True)

fails = [n for n, ok, *_ in CASES if not ok]
for n, ok, got, exp in CASES:
    print(f'{"OK " if ok else "XX "} {n:48s} -> {got!r}' + ('' if ok else f'  EXPECTED {exp!r}'))
print()
print('RESULT:', 'ALL PASS' if not fails else f'FAIL ({len(fails)}): {fails}')
