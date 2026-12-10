import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';

const pluginUrl = new URL('../index.js', import.meta.url).href;
const registrationsUrl = new URL('./memory-registration.js', import.meta.url).href;

function context(agents) {
  const ctx = {
    agents: { get: (id) => agents.get(id) },
    lazy: [],
    effects: [],
    get: () => ({ archivedSessionIds: [] }),
    inject(services, callback) { ctx.lazy.push(callback); },
    effect(setup) { ctx.effects.push(setup); },
  };
  return ctx;
}

function provideSessions(ctx, sessions) {
  const [persistence, projection] = ctx.lazy;
  persistence({
    sessionPersistence: { list: async () => sessions.map((row) => ({ header: { id: row.id, createdAt: 1 } })) },
  });
  projection({
    sessionProjectionCache: {
      cachedSnapshot: (header) => ({ values: { title: sessions.find((row) => row.id === header.id)?.title ?? rowTitle(header.id) } }),
    },
  });
}

function rowTitle(id) { return id; }

async function harness({ registrations, sessions, options = {} }) {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-matrix-'));
  const { RegistrationStore } = await import(registrationsUrl);
  const store = new RegistrationStore({ file: path.join(directory, 'registrations.json'), fs });
  for (const entry of registrations) await store.register(entry);
  const plugin = await import(pluginUrl);
  const calls = [];
  const escalations = [];
  const agents = new Map(sessions.map((row) => [row.id, {
    followup: (message) => calls.push({ id: row.id, text: message.content[0].text }),
  }]));
  const ctx = context(agents);
  const feed = [];
  const previousFetch = globalThis.fetch;
  globalThis.fetch = async (url, init = {}) => {
    if (url.includes('/messages/send')) {
      escalations.push(JSON.parse(init.body));
      return new Response(JSON.stringify({ success: true, messageId: 'escalation' }), { status: 200 });
    }
    if (url.includes('/messages/recent')) {
      return new Response(JSON.stringify({ messages: feed }), { status: 200 });
    }
    if (url.includes('/messages/read-cursor')) {
      return new Response(JSON.stringify({ lastReadAt: null }), { status: 200 })
    }
    if (url.includes('/messages/last-timestamp')) return new Response('0', { status: 200 });
    return new Response(JSON.stringify({ messages: [] }), { status: 200 });
  };
  const bridge = plugin.createPush(ctx, {
    stateFile: path.join(directory, 'state.json'),
    batchWindowMs: 0,
    history: 'deliver',
    broadcast: true,
    maxHops: 1000,
    maxPerHour: 1000,
    roles: {
      A: 'A', B: 'B', C: 'C', BE: 'BackEnd', DO: 'DevOps', LM: 'LoopMaster',
      PO: 'PO', AR: 'Architect', FE: 'FrontEnd', TE: 'TestEngineer', TL: 'TechLead', DR: 'DTFReviewer',
    },
    ...options,
  }, { baseUrl: 'http://matrix.test', product: 'Chat', timeoutMs: 5000 }, store);
  provideSessions(ctx, sessions);
  await bridge.start();
  return {
    store,
    calls,
    escalations,
    feed,
    bridge,
    reset() { calls.length = 0; },
    async stop() {
      bridge.stop();
      globalThis.fetch = previousFetch;
      await fs.rm(directory, { recursive: true, force: true });
    },
  };
}

function message(id, product, from, to, timestamp, text = id) {
  return {
    messageId: id,
    product,
    from,
    to: to.map(([targetProduct, role]) => ({ product: targetProduct, role })),
    text,
    timestamp,
  };
}

function recipients(harness) { return harness.calls.map((call) => call.id).sort(); }

test('M1: XD A → Chat B, ответ B → A будит только адресата каждого хода', async () => {
  const h = await harness({
    registrations: [
      { role: '@A', product: 'XDiary', session: 'A', sessionId: 'a' },
      { role: '@B', product: 'Chat', session: 'B', sessionId: 'b' },
    ],
    sessions: [{ id: 'a', title: 'XDiary | A' }, { id: 'b', title: 'Chat | B' }],
  });
  try {
    h.feed.push(message('m1', 'XDiary', '@A', [['Chat', '@B']], 1));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), ['b']);
    h.reset();
    h.feed.push(message('m2', 'Chat', '@B', [['XDiary', '@A']], 2));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), ['a']);
  } finally { await h.stop(); }
});

test('M2: same-tag DO Chat↔DO XD доставляется только в продукт адресата', async () => {
  const h = await harness({
    registrations: [
      { role: '@DO', product: 'Chat', session: 'Chat DO', sessionId: 'do-chat' },
      { role: '@DO', product: 'XDiary', session: 'XD DO', sessionId: 'do-xd' },
    ],
    sessions: [{ id: 'do-chat', title: 'Chat | DevOps' }, { id: 'do-xd', title: 'XDiary | DevOps' }],
  });
  try {
    h.feed.push(message('m1', 'XDiary', '@DO', [['Chat', '@DO']], 1));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), ['do-chat']);
    h.reset();
    h.feed.push(message('m2', 'Chat', '@DO', [['XDiary', '@DO']], 2));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), ['do-xd']);
  } finally { await h.stop(); }
});

test('M3: цепочка XD A → Chat B → Chat C не дёргает A на втором ходе', async () => {
  const h = await harness({
    registrations: [
      { role: '@A', product: 'XDiary', session: 'A', sessionId: 'a' },
      { role: '@B', product: 'Chat', session: 'B', sessionId: 'b' },
      { role: '@C', product: 'Chat', session: 'C', sessionId: 'c' },
      { role: '@C', product: 'XDiary', session: 'C XD', sessionId: 'c-xd' },
    ],
    sessions: [{ id: 'a', title: 'A' }, { id: 'b', title: 'B' }, { id: 'c', title: 'C' }, { id: 'c-xd', title: 'C XD' }],
  });
  try {
    h.feed.push(message('m1', 'XDiary', '@A', [['Chat', '@B']], 1));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), ['b']);
    h.reset();
    h.feed.push(message('m2', 'Chat', '@B', [['Chat', '@C']], 2));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), ['c']);
  } finally { await h.stop(); }
});

test('M4: ALL@Chat будит только Chat-сессии', async () => {
  const h = await harness({
    registrations: [
      { role: '@DO', product: 'Chat', session: 'Chat DO', sessionId: 'do-chat' },
      { role: '@LM', product: 'Chat', session: 'Chat LM', sessionId: 'lm-chat' },
      { role: '@DO', product: 'XDiary', session: 'XD DO', sessionId: 'do-xd' },
      { role: '@LM', product: 'XDiary', session: 'XD LM', sessionId: 'lm-xd' },
    ],
    sessions: [
      { id: 'do-chat', title: 'Chat DO' }, { id: 'lm-chat', title: 'Chat LM' },
      { id: 'do-xd', title: 'XD DO' }, { id: 'lm-xd', title: 'XD LM' },
    ],
  });
  try {
    h.feed.push(message('all', 'Chat', '@TL', [['Chat', 'ALL']], 1));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), ['do-chat', 'lm-chat']);
    h.reset();
    h.feed.push(message('all-xd', 'Chat', '@TL', [['XDiary', 'ALL']], 2));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), ['do-xd', 'lm-xd']);
  } finally { await h.stop(); }
});

test('M5: cross-product throttle per(from,target), эскалация в product получателя', async () => {
  const h = await harness({
    registrations: [
      { role: '@A', product: 'XDiary', session: 'A', sessionId: 'a' },
      { role: '@B', product: 'Chat', session: 'B', sessionId: 'b' },
      { role: '@LM', product: 'Chat', session: 'LM Chat', sessionId: 'lm-chat' },
      { role: '@LM', product: 'XDiary', session: 'LM XD', sessionId: 'lm-xd' },
    ],
    sessions: [
      { id: 'a', title: 'A' }, { id: 'b', title: 'B' },
      { id: 'lm-chat', title: 'LM Chat' }, { id: 'lm-xd', title: 'LM XD' },
    ],
    options: { maxHops: 1, maxPerHour: 1000, escalateTo: 'LM' },
  });
  try {
    h.feed.push(message('a1', 'XDiary', '@A', [['Chat', '@B']], 1));
    h.feed.push(message('b1', 'Chat', '@B', [['XDiary', '@A']], 2));
    await h.bridge.poll();
    h.feed.push(message('a2', 'XDiary', '@A', [['Chat', '@B']], 3));
    h.feed.push(message('b2', 'Chat', '@B', [['XDiary', '@A']], 4));
    await h.bridge.poll();

    assert.equal(h.escalations.length, 2);
    assert.ok(h.escalations.some((body) => body.product === 'Chat' && body.to === '@LM@Chat'
      && body.text.includes('A') && body.text.includes('@B@Chat')));
    assert.ok(h.escalations.some((body) => body.product === 'XDiary' && body.to === '@LM@XDiary'
      && body.text.includes('B') && body.text.includes('@A@XDiary')));
  } finally { await h.stop(); }
});

test('M6: XD meta → @LM@Chat будит только Chat, inbox остаётся ручным', async () => {
  const h = await harness({
    registrations: [
      { role: '@LM', product: 'Chat', session: 'Chat LM', sessionId: 'lm-chat' },
      { role: '@LM', product: 'XDiary', session: 'XD LM', sessionId: 'lm-xd' },
    ],
    sessions: [{ id: 'lm-chat', title: 'Chat LM' }, { id: 'lm-xd', title: 'XD LM' }],
  });
  try {
    h.feed.push(message('meta', 'XDiary', '@LM', [['Chat', '@LM']], 1));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), ['lm-chat']);
    assert.ok(h.calls[0].text.includes('product=XDiary'));
  } finally { await h.stop(); }
});

test('M7: перерегистрация сессии в другой продукт меняет маршрут', async () => {
  const h = await harness({
    registrations: [{ role: '@A', product: 'XDiary', session: 'A', sessionId: 'a' }],
    sessions: [{ id: 'a', title: 'A' }],
  });
  try {
    h.feed.push(message('before', 'XDiary', '@BE', [['XDiary', '@A']], 1));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), ['a']);
    h.reset();
    await h.store.register({ role: '@A', product: 'Chat', session: 'A', sessionId: 'a' });
    h.feed.push(message('wrong-product', 'XDiary', '@BE', [['XDiary', '@A']], 2));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), []);
    h.feed.push(message('after', 'Chat', '@BE', [['Chat', '@A']], 3));
    await h.bridge.poll();
    assert.deepEqual(recipients(h), ['a']);
  } finally { await h.stop(); }
});
