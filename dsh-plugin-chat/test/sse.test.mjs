import assert from 'node:assert/strict';
import test from 'node:test';

import {
  MESSAGE_ADDRESSED_V1,
  SseFrameParser,
  SseNotificationAdapter,
  parseMessageAddressedFrame,
  parseSseFrames,
  pointerFor,
  retryProjection,
  validateMessageAddressedEvent,
} from '../lib/sse.js';
import { PushState } from '../lib/state.js';

const EVENT_ID = 'evt-1';
const MESSAGE_ID = 'msg-1';

function makeEvent(overrides = {}) {
  return {
    eventId: EVENT_ID,
    eventType: MESSAGE_ADDRESSED_V1,
    occurredAt: 1000,
    version: 100,
    product: 'Chat',
    messageId: MESSAGE_ID,
    from: '@BE',
    to: '@DO',
    ...overrides,
  };
}

function makeInbox(storeVersion, readUpTo, messageIds = []) {
  return {
    storeVersion,
    readUpTo,
    messages: messageIds.map((messageId) => ({ messageId })),
  };
}

function sseFrame(event) {
  return {
    id: event.eventId,
    event: event.eventType,
    data: JSON.stringify(event),
  };
}

function sseText(event) {
  return `id: ${event.eventId}\nevent: ${event.eventType}\ndata: ${JSON.stringify(event)}\n\n`;
}

function makeHarness({ maxAttempts = 3, pendingTtlMs = 1000, followupImpl } = {}) {
  const clock = { now: 10_000 };
  const state = new PushState({ now: () => clock.now });
  const followups = [];
  const harness = {
    clock,
    state,
    followups,
    live: true,
    inbox: makeInbox(100, 100, [MESSAGE_ID]),
    inboxCalls: 0,
  };
  harness.inboxFn = async () => harness.inbox;

  const adapter = new SseNotificationAdapter({
    state,
    expectedProduct: 'Chat',
    maxAttempts,
    backoffMs: 0,
    sleep: async () => {},
    now: () => clock.now,
    pendingTtlMs,
    inboxFn: async (event, attempt) => {
      harness.inboxCalls += 1;
      return harness.inboxFn(event, attempt);
    },
    followup: async (pointer, event) => {
      if (followupImpl) return followupImpl(pointer, event, harness);
      if (!harness.live) throw Object.assign(new Error('закрыта'), { code: 'NOT_LIVE' });
      followups.push({ pointer, event });
      return true;
    },
  });
  harness.adapter = adapter;
  return harness;
}

function memoryFs() {
  const files = new Map();
  return {
    files,
    async readFile(file) {
      if (!files.has(file)) throw Object.assign(new Error('not found'), { code: 'ENOENT' });
      return files.get(file);
    },
    async writeFile(file, text) { files.set(file, text); },
    async mkdir() {},
    async rename(from, to) {
      files.set(to, files.get(from));
      files.delete(from);
    },
  };
}

test('SSE parser: id/event/data, comments, multiline data и chunked CRLF', () => {
  const parser = new SseFrameParser();
  const frames = [];
  for (const chunk of [
    ': heartbeat\r',
    '\nid: evt-1\r',
    `\nevent: ${MESSAGE_ADDRESSED_V1}\n`,
    'data: {"eventId":\n',
    'data: "evt-1",\n',
    'data: "from":"@BE"}\n',
    'ignored: value\n\n',
  ]) {
    frames.push(...parser.write(chunk));
  }

  assert.deepEqual(frames, [{
    id: 'evt-1',
    event: MESSAGE_ADDRESSED_V1,
    data: '{"eventId":\n"evt-1",\n"from":"@BE"}',
  }]);
  assert.deepEqual(parseSseFrames(': heartbeat\n\n'), []);
});

test('SSE parser: UTF-8 можно разрезать между байтами, end закрывает финальный frame', () => {
  const event = makeEvent({ from: '@БЕ' });
  const bytes = new TextEncoder().encode(sseText(event));
  const parser = new SseFrameParser();
  const frames = [];
  const split = 37;
  frames.push(...parser.write(bytes.slice(0, split)));
  frames.push(...parser.end(bytes.slice(split)));

  assert.equal(frames.length, 1);
  assert.equal(parseMessageAddressedFrame(frames[0]).event.from, '@БЕ');
});

test('validation: обязательные поля, eventType, product и additive-поля', () => {
  const additive = { optionalFutureField: { accepted: true } };
  const valid = validateMessageAddressedEvent(makeEvent(additive), { expectedProduct: 'Chat' });
  assert.equal(valid.ok, true);
  assert.deepEqual(valid.event.optionalFutureField, additive.optionalFutureField);

  for (const field of ['eventId', 'version', 'product', 'messageId', 'from', 'to', 'eventType', 'occurredAt']) {
    const event = makeEvent();
    delete event[field];
    assert.equal(validateMessageAddressedEvent(event).ok, false, field);
  }
  assert.equal(validateMessageAddressedEvent(makeEvent(), { expectedProduct: 'XDiary' }).ok, false);
  assert.equal(validateMessageAddressedEvent(makeEvent({ version: 1.5 })).ok, false);
  assert.equal(validateMessageAddressedEvent(makeEvent({ eventType: 'chat.message-addressed.v99' })).reason, 'unknown-event-type');
});

test('validation: SSE id/event должны совпадать с payload', () => {
  const event = makeEvent();
  assert.equal(parseMessageAddressedFrame({ ...sseFrame(event), id: 'other' }).reason, 'event-id-mismatch');
  assert.equal(parseMessageAddressedFrame({ ...sseFrame(event), event: 'chat.message-addressed.v99' }).reason, 'unknown-event-type');
  assert.equal(parseMessageAddressedFrame({ ...sseFrame(event), data: '{bad json' }).reason, 'invalid-json');
});

test('unknown eventType / invalid JSON: no followup, stream продолжает работать', async () => {
  const h = makeHarness();
  const unknown = makeEvent({ eventType: 'chat.message-addressed.v99' });

  const unknownResult = await h.adapter.handleFrame(sseFrame(unknown));
  const jsonResult = await h.adapter.handleFrame({ id: EVENT_ID, event: MESSAGE_ADDRESSED_V1, data: '{broken' });

  assert.equal(unknownResult.status, 'invalid');
  assert.equal(jsonResult.status, 'invalid');
  assert.equal(jsonResult.reason, 'invalid-json');
  assert.equal(h.followups.length, 0);
  assert.equal(h.inboxCalls, 0);
  assert.equal(h.state.pendingList().length, 0);

  const validResult = await h.adapter.handleFrame(sseFrame(makeEvent()));
  assert.equal(validResult.status, 'deliver');
  assert.equal(h.followups.length, 1);
});

// Перенос семи случаев 5-tech-backlog/arch/adr001-retry-oracle.py без изменения инвариантов.
test('ADR-001 retry oracle: 7/7, messageId проверяется до storeVersion', async (t) => {
  const cases = [
    ['happy: already projected', [makeInbox(100, 100, [MESSAGE_ID])], ['deliver', 1, true]],
    ['race: projection lags 3 attempts then lands', [
      makeInbox(99, 99), makeInbox(99, 99), makeInbox(99, 99), makeInbox(100, 100, [MESSAGE_ID]),
    ], ['deliver', 4, true]],
    ['skip: store>=V, messageId absent (not addressed)', [
      makeInbox(101, 50), makeInbox(101, 50),
    ], ['skip', 1, false]],
    ['pending: store never reaches V within bound', Array.from({ length: 8 }, () => makeInbox(99, 99)), ['pending', 8, false]],
    ['role cursor lags, store fixed, message PRESENT -> must NOT skip', [
      makeInbox(100, 40, [MESSAGE_ID]),
    ], ['deliver', 1, true]],
    ['other message present, ours absent, store>=V -> skip', [
      makeInbox(105, 105, ['msg-OTHER']),
    ], ['skip', 1, false]],
    ['ours present but store<V (partial projection) -> still deliver', [
      makeInbox(90, 90, [MESSAGE_ID]),
    ], ['deliver', 1, true]],
  ];

  for (const [name, sequence, expected] of cases) {
    await t.test(name, async () => {
      let index = 0;
      const delays = [];
      const result = await retryProjection(
        { version: 100, messageId: MESSAGE_ID },
        async () => sequence[Math.min(index++, sequence.length - 1)],
        { maxAttempts: 8, backoffMs: 50, sleep: async (ms) => delays.push(ms) },
      );
      assert.deepEqual([result.status, result.attempts, result.deliver], expected);
      assert.equal(delays.length, result.attempts - 1);
      if (result.attempts === 4) assert.deepEqual(delays, [50, 100, 200]);
    });
  }
});

test('dedup: повтор SSE + replay + polling даёт один followup через pending eventId', async () => {
  const h = makeHarness();
  const event = makeEvent();

  assert.equal((await h.adapter.handleChunk(sseText(event)))[0].status, 'deliver');
  assert.equal((await h.adapter.handleChunk(sseText(event)))[0].status, 'duplicate');
  assert.equal((await h.adapter.handleEvent({ ...event })).status, 'duplicate');

  assert.equal(h.followups.length, 1);
  assert.equal(h.inboxCalls, 1);
  assert.equal(h.state.pendingList()[0].key, EVENT_ID);
  assert.ok(h.state.pendingList()[0].deliveredAt > 0);
});

test('dedup: одновременные SSE/polling коалесцируются по in-flight eventId', async () => {
  let release;
  const gate = new Promise((resolve) => { release = resolve; });
  const h = makeHarness({
    followupImpl: async (pointer, event, harness) => {
      await gate;
      harness.followups.push({ pointer, event });
      return true;
    },
  });
  const event = makeEvent();

  const first = h.adapter.handleChunk(sseText(event));
  const second = h.adapter.handleEvent({ ...event });
  const replay = h.adapter.handleFrame(sseFrame(event));
  release();
  await Promise.all([first, second, replay]);

  assert.equal(h.followups.length, 1);
});

test('dedup после очистки pending: сервисный InboxView поглощает уже прочитанный replay', async () => {
  const h = makeHarness();
  const event = makeEvent();
  await h.adapter.handleEvent(event);
  assert.equal(h.followups.length, 1);

  // Имитация очистки обвязки сессии: локального архива обработанных id не остаётся.
  h.state.drop(EVENT_ID, '@DO');
  h.inbox = makeInbox(100, 100, []);

  const replay = await h.adapter.handleEvent(event);
  assert.equal(replay.status, 'skip');
  assert.equal(h.followups.length, 1);
  assert.equal(h.state.pendingList().length, 0);
});

test('retry bound exceeded → pending; после фиксации проекции ровно один followup', async () => {
  const h = makeHarness({ maxAttempts: 2 });
  h.inbox = makeInbox(99, 99, []);

  const first = await h.adapter.handleEvent(makeEvent());
  assert.equal(first.status, 'pending');
  assert.equal(first.attempts, 2);
  assert.equal(h.inboxCalls, 2);
  assert.equal(h.followups.length, 0);
  assert.equal(h.state.pendingList().length, 1);

  h.inbox = makeInbox(100, 100, [MESSAGE_ID]);
  const drained = await h.adapter.retryPending();
  assert.equal(drained[0].status, 'deliver');
  assert.equal(h.followups.length, 1);

  const duplicate = await h.adapter.handleEvent(makeEvent());
  assert.equal(duplicate.status, 'duplicate');
  assert.equal(h.followups.length, 1);
});

test('закрытая сессия: pending остаётся без deliveredAt и не сжигает попытки', async () => {
  const h = makeHarness();
  h.live = false;

  const closed = await h.adapter.handleEvent(makeEvent());
  assert.equal(closed.status, 'pending');
  assert.equal(closed.reason, 'session-closed');
  assert.equal(h.followups.length, 0);
  assert.equal(h.state.pendingList().length, 1);
  assert.equal(h.state.pendingList()[0].deliveredAt, undefined);
  assert.equal(h.state.attemptsOf(h.state.pendingList()[0]), 0);

  h.live = true;
  const opened = await h.adapter.retryPending();
  assert.equal(opened[0].status, 'deliver');
  assert.equal(h.followups.length, 1);
  await h.adapter.retryPending();
  assert.equal(h.followups.length, 1);
});

test('TTL old replay: TTL не отменяет dedup; очистка только после service confirmation', async () => {
  const h = makeHarness({ pendingTtlMs: 1000 });
  const event = makeEvent();
  await h.adapter.handleEvent(event);
  assert.equal(h.followups.length, 1);

  h.clock.now += 1001;
  // Сервис ещё считает сообщение доступным: старый replay не будит повторно.
  const unreadReplay = await h.adapter.handleEvent(event);
  assert.equal(unreadReplay.status, 'duplicate');
  assert.equal(h.state.pendingList().length, 1);

  // Сервис подтвердил чтение: delivered pending можно убрать, replay всё равно skip.
  h.inbox = makeInbox(100, 100, []);
  const confirmed = await h.adapter.handleEvent(event);
  assert.equal(confirmed.status, 'skip');
  assert.equal(confirmed.reason, 'service-confirmed');
  assert.equal(h.state.pendingList().length, 0);

  const afterCleanup = await h.adapter.handleEvent(event);
  assert.equal(afterCleanup.status, 'skip');
  assert.equal(h.followups.length, 1);
});

test('pending физически сохранён до followup; pointer содержит messageId, но не текст', async () => {
  const fs = memoryFs();
  const state = new PushState({ file: 'session/state.json', fs, now: () => 10_000 });
  let persistedAtFollowup;
  const adapter = new SseNotificationAdapter({
    state,
    inboxFn: async () => makeInbox(100, 100, [MESSAGE_ID]),
    backoffMs: 0,
    followup: async (pointer) => {
      persistedAtFollowup = JSON.parse(fs.files.get('session/state.json'));
      assert.equal(pointer.includes('секретный полный текст'), false);
      assert.match(pointer, /msg-1/);
      return true;
    },
  });
  const event = makeEvent({ text: 'секретный полный текст' });

  const result = await adapter.handleEvent(event);

  assert.equal(result.status, 'deliver');
  assert.equal(persistedAtFollowup.pending[0].key, EVENT_ID);
  assert.equal(persistedAtFollowup.pending[0].deliveredAt, undefined);
  assert.match(pointerFor(event), /@BE/);
  for (const forbidden of ['cursor', 'edge', 'seen']) {
    assert.equal(forbidden in persistedAtFollowup, false);
    assert.equal(forbidden in state.pendingList()[0], false);
  }
});
