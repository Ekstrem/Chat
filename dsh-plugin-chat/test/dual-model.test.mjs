import assert from 'node:assert/strict';
import test from 'node:test';

import { ChatPush } from '../lib/push.js';
import { PushState } from '../lib/state.js';

const silent = { info() {}, warn() {}, error() {}, debug() {} };

function harness(overrides = {}) {
  const clock = { now: 1_000_000 };
  const sent = [];
  const state = new PushState();
  const inboxCache = {};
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
      deduplicateWithInbox: false,
      maxHops: 1000, maxPerHour: 10000, freezeMs: 1, pendingTtlMs: 100000, maxAttempts: 20,
      batchWindowMs: 0, history: 'deliver', pollMs: 500, limit: 100, broadcast: false,
      ...overrides.options,
    },
    logger: overrides.logger ?? silent,
    state,
    now: () => clock.now,
    fetchRecent: async () => [],
    fetchLastTimestamp: async () => 0,
    resolveSession: async (tag) => overrides.sessions?.[tag],
    send: async (sessionId, text) => { sent.push({ sessionId, text }); },
    escalate: async () => {},
    fetchInbox: overrides.fetchInbox,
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

test('deduplicateWithInbox: пропускает доставку если сообщений нет в серверном inbox', async () => {
  let inboxCall = null;
  const { push, sent } = harness({
    options: { deduplicateWithInbox: true },
    sessions: { DO: 's-do' },
    fetchInbox: async (role) => { inboxCall = role; return []; }, // inbox пуст
  });
  push.state.enqueue({ key: 'm1', target: 'DO', from: 'BE', text: 'привет', ts: 100 });

  const result = await push.retryPending();

  assert.equal(result.delivered, 1); // доставка ЗАСЧИТАНА (сообщение снято)
  assert.equal(sent.length, 0);       // но НЕ ОТПРАВЛЕНО — уже прочитано
  assert.equal(inboxCall, 'DO');
});

test('deduplicateWithInbox: доставляет если сообщение есть в серверном inbox', async () => {
  const { push, sent } = harness({
    options: { deduplicateWithInbox: true },
    sessions: { DO: 's-do' },
    fetchInbox: async () => [{ messageId: 'm1' }], // сообщение ещё в inbox
  });
  push.state.enqueue({ key: 'm1', target: 'DO', from: 'BE', text: 'привет', ts: 100 });

  await push.retryPending();

  assert.equal(sent.length, 1);
  assert.ok(sent[0].text.includes('привет'));
});

test('deduplicateWithInbox: ошибка проверки не блокирует доставку', async () => {
  const { push, sent } = harness({
    options: { deduplicateWithInbox: true },
    sessions: { DO: 's-do' },
    fetchInbox: async () => { throw new Error('chat api 502'); },
  });
  push.state.enqueue({ key: 'm1', target: 'DO', from: 'BE', text: 'привет', ts: 100 });

  await push.retryPending();

  assert.equal(sent.length, 1);
});