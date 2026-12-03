import assert from 'node:assert/strict';
import test from 'node:test';

import { ChatPush, roleOfTarget } from '../lib/push.js';
import { PushState } from '../lib/state.js';

const silent = { info() {}, warn() {}, error() {}, debug() {} };

function harness(overrides = {}) {
  const clock = { now: 1_000_000 };
  const sent = [];
  const state = new PushState();
  const push = new ChatPush({
    options: {
      roles: { BE: 'BackEnd', DO: 'DevOps', TL: 'TechLead' },
      escalateTo: 'TL',
      notifyStyle: 'copy',
      messageTemplate: 'от {from}: «{text}»',
      pointerTemplate: 'в чате есть сообщение от {from} ({ts}, messageId {messageId}) — прочитай в инбоксе',
      pointerBatchTemplate: 'в чате {count} сообщений от {from} (последнее {ts}) — прочитай в инбоксе',
      batchHeader: 'пачка:',
      escalationTemplate: 'лимит',
      maxHops: 1000, maxPerHour: 10000, freezeMs: 1, pendingTtlMs: 100000, maxAttempts: 20,
      batchWindowMs: 0, history: 'deliver', pollMs: 500, limit: 100, broadcast: false,
      ...overrides.options,
    },
    logger: overrides.logger ?? silent,
    state,
    now: () => clock.now,
    fetchRecent: async () => [],
    fetchReadCursor: overrides.fetchReadCursor ?? (async () => ({ lastReadAt: 0 })),
    resolveSession: async (tag) => overrides.sessions?.[roleOfTarget(tag)],
    send: async (sessionId, text) => { sent.push({ sessionId, text }); },
    escalate: async () => {},
  });
  return { push, state, sent, clock };
}

test('notifyStyle pointer — одно сообщение: только факт, не текст', () => {
  const { push } = harness({ options: { notifyStyle: 'pointer' } });
  const text = push.buildText('DO', [{ key: 'm1', from: 'BE', ts: 1703000000000, text: 'секретный текст' }]);
  assert.ok(text.includes('чате есть сообщение от BE'));
  assert.ok(text.includes('messageId m1'));
  assert.ok(!text.includes('секретный текст'));
});

test('notifyStyle pointer — пачка: счётчик и авторы, не текст', () => {
  const { push } = harness({ options: { notifyStyle: 'pointer' } });
  const text = push.buildText('DO', [
    { key: 'm1', from: 'BE', ts: 100, text: 'первое' },
    { key: 'm2', from: 'TL', ts: 200, text: 'второе' },
  ]);
  assert.ok(text.includes('2 сообщений'));
  assert.ok(text.includes('BE, TL'));
  assert.ok(!text.includes('первое'));
  assert.ok(!text.includes('второе'));
});

test('notifyStyle copy — полный текст', () => {
  const { push } = harness({ options: { notifyStyle: 'copy' } });
  const text = push.buildText('DO', [{ key: 'm1', from: 'BE', ts: 100, text: 'привет' }]);
  assert.ok(text.includes('привет'));
});

test('server last_read: lastReadAt > timestamp блокирует доставку и снимает pending', async () => {
  const cursorCalls = [];
  const { push, state, sent } = harness({
    sessions: { DO: 's-do' },
    fetchReadCursor: async (role, product) => {
      cursorCalls.push({ role, product });
      return { lastReadAt: 101 };
    },
  });
  state.enqueue({ key: 'm1', target: '@DO@Chat', from: 'BE', text: 'уже прочитано', ts: 100 });

  const result = await push.retryPending();

  assert.equal(result.delivered, 0);
  assert.equal(sent.length, 0);
  assert.equal(state.pendingList().length, 0);
  assert.deepEqual(cursorCalls, [{ role: 'DO', product: 'Chat' }]);
});

test('server last_read: lastReadAt=0 доставляет; pending ждёт подтверждения чтения', async () => {
  let lastReadAt = 0;
  const { push, state, sent, clock } = harness({
    sessions: { DO: 's-do' },
    fetchReadCursor: async () => ({ lastReadAt }),
  });
  state.enqueue({ key: 'm1', target: '@DO@Chat', from: 'BE', text: 'привет', ts: 100 });

  const result = await push.retryPending();

  assert.equal(result.delivered, 1);
  assert.equal(sent.length, 1);
  assert.ok(sent[0].text.includes('привет'));
  assert.equal(state.pendingList().length, 1);
  assert.equal(state.pendingList()[0].deliveredAt, clock.now);

  // chat_inbox подтвердил чтение на сервере — только теперь pending снимается.
  lastReadAt = 100;
  await push.retryPending();
  assert.equal(state.pendingList().length, 0);
  assert.equal(sent.length, 1);
});

test('server last_read: ошибка fetchReadCursor не блокирует доставку', async () => {
  const { push, state, sent } = harness({
    sessions: { DO: 's-do' },
    fetchReadCursor: async () => { throw new Error('chat api 502'); },
  });
  state.enqueue({ key: 'm1', target: '@DO@Chat', from: 'BE', text: 'привет', ts: 100 });

  const result = await push.retryPending();

  assert.equal(result.delivered, 1);
  assert.equal(sent.length, 1);
  assert.equal(state.pendingList().length, 1);
});
