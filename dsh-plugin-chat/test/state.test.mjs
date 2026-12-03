import assert from 'node:assert/strict';
import test from 'node:test';

import { PushState } from '../lib/state.js';

function memoryFs() {
  const files = new Map();
  return {
    files,
    async readFile(file) {
      if (!files.has(file)) throw Object.assign(new Error('not found'), { code: 'ENOENT' });
      return files.get(file);
    },
    async writeFile(file, text) {
      files.set(file, text);
    },
    async mkdir() {},
    async rename(from, to) {
      files.set(to, files.get(from));
      files.delete(from);
    },
  };
}

test('enqueue добавляет сообщение адресату один раз', () => {
  const state = new PushState();

  assert.equal(state.enqueue({ key: 'm1', target: 'DO', from: 'BE', text: 'а', ts: 1 }), true);
  assert.equal(state.enqueue({ key: 'm1', target: 'DO', from: 'BE', text: 'а', ts: 1 }), false);
  assert.equal(state.enqueue({ key: 'm1', target: 'TE', from: 'BE', text: 'а', ts: 1 }), true);
  assert.equal(state.pendingList().length, 2);
});

test('drop снимает только сообщение этого адресата', () => {
  const state = new PushState();
  state.enqueue({ key: 'm1', target: 'DO', from: 'BE', text: 'а', ts: 1 });
  state.enqueue({ key: 'm1', target: 'TE', from: 'BE', text: 'а', ts: 1 });

  state.drop('m1', 'DO');

  assert.deepEqual(state.pendingList().map((item) => item.target), ['TE']);
});

test('attempted считает попытки на сообщение', () => {
  const state = new PushState();
  state.enqueue({ key: 'm1', target: 'DO', from: 'BE', text: 'а', ts: 1 });
  const [item] = state.pendingList();

  state.attempted(item);
  state.attempted(item);

  assert.equal(state.attemptsOf(item), 2);
  assert.equal(state.attemptsOf({ key: 'nope', target: 'DO' }), 0);
});

test('legacy cursor/edge/seen не загружаются и не сохраняются в state', async () => {
  const fs = memoryFs();
  fs.files.set('push.json', JSON.stringify({
    role: '@DO',
    product: 'Chat',
    cursor: 500,
    edge: ['edge-a', 'edge-b'],
    seen: ['old'],
    pending: [],
    log: [],
    frozen: {},
  }));
  const state = new PushState({ file: 'push.json', fs });

  await state.load();
  state.enqueue({ key: 'new', target: '@DO@Chat#session-a', from: 'BE', text: 'новое', ts: 501 });
  await state.flush();

  assert.deepEqual(Object.keys(state.data).sort(), ['frozen', 'log', 'pending', 'product', 'role']);
  const persisted = JSON.parse(fs.files.get('push.json'));
  assert.equal('cursor' in persisted, false);
  assert.equal('edge' in persisted, false);
  assert.equal('seen' in persisted, false);
  assert.deepEqual(persisted.pending.map((item) => item.key), ['new']);
});

test('журнал доставок считает круги пары и входящие роли', () => {
  const state = new PushState();
  const realNow = Date.now;
  let clock = 1000;
  Date.now = () => clock;
  try {
    state.recordDelivery('BE', 'DO');
    clock = 2000;
    state.recordDelivery('BE', 'DO');
    state.recordDelivery('TL', 'DO');

    assert.equal(state.countDeliveries('BE', 'DO', 0), 2);
    assert.equal(state.countDeliveries('BE', 'DO', 1500), 1);
    assert.equal(state.countIncoming('DO', 0), 3);
    assert.equal(state.countIncoming('TE', 0), 0);
  } finally {
    Date.now = realNow;
  }
});

test('состояние переживает перезапуск: pending, журнал и заморозка per-session', async () => {
  const fs = memoryFs();
  const first = new PushState({
    file: 'state/session-a.json',
    role: '@DO',
    product: 'Chat',
    fs,
    now: () => 1000,
  });
  first.enqueue({ key: 'm9', target: '@DO@Chat#session-a', from: 'BE', text: 'ждёт открытия', ts: 900 });
  first.markDelivered(first.pendingList());
  first.freeze('BE->@DO@Chat#session-a', 5000);
  await first.flush();

  const second = new PushState({ file: 'state/session-a.json', fs, now: () => 1000 });
  await second.load();

  assert.equal(second.data.role, '@DO');
  assert.equal(second.data.product, 'Chat');
  assert.deepEqual(second.pendingList().map((item) => item.text), ['ждёт открытия']);
  assert.equal(second.pendingList()[0].deliveredAt, 1000);
  assert.equal(second.countDeliveries('BE', '@DO@Chat#session-a', 0), 1);
  assert.equal(second.frozenUntil('BE->@DO@Chat#session-a'), 5000);
  assert.deepEqual(Object.keys(second.data).sort(), ['frozen', 'log', 'pending', 'product', 'role']);

  const otherSession = new PushState({ file: 'state/session-b.json', role: '@DO', product: 'XDiary', fs });
  await otherSession.load();
  assert.deepEqual(otherSession.pendingList(), []);
  assert.equal(otherSession.countIncoming('@DO@Chat#session-a', 0), 0);
  assert.equal(otherSession.frozenUntil('BE->@DO@Chat#session-a'), 0);
  assert.deepEqual([...fs.files.keys()], ['state/session-a.json']);
});

test('битый файл состояния не мешает старту', async () => {
  const fs = memoryFs();
  fs.files.set('push.json', '{ это не json');
  const warnings = [];
  const state = new PushState({
    file: 'push.json',
    role: '@DO',
    product: 'Chat',
    fs,
    logger: { warn: (message) => warnings.push(message) },
  });

  await state.load();

  assert.deepEqual(state.data, { role: '@DO', product: 'Chat', pending: [], log: [], frozen: {} });
  assert.equal('cursor' in state.data, false);
  assert.equal('seen' in state.data, false);
  assert.equal(warnings.length, 1);
});
