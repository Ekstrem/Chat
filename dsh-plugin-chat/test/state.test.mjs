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

test('курсор помнит id сообщений на своей метке и общую историю id', () => {
  const state = new PushState();
  state.remember('old');

  assert.equal(state.isSeen('old'), true);
  assert.equal(state.isSeen('new'), false);

  state.setCursor(500, ['edge-a', 'edge-b']);

  assert.equal(state.cursor, 500);
  assert.equal(state.isSeen('edge-a'), true);
  assert.equal(state.isSeen('old'), true);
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

test('состояние переживает перезапуск: курсор, очередь, заморозка', async () => {
  const fs = memoryFs();
  const first = new PushState({ file: 'state/push.json', fs });
  first.setCursor(900, ['m9']);
  first.enqueue({ key: 'm9', target: 'DO', from: 'BE', text: 'ждёт открытия', ts: 900 });
  first.freeze('BE->DO', 5000);
  await first.flush();

  const second = new PushState({ file: 'state/push.json', fs });
  await second.load();

  assert.equal(second.cursor, 900);
  assert.equal(second.isSeen('m9'), true);
  assert.deepEqual(second.pendingList().map((item) => item.text), ['ждёт открытия']);
  assert.equal(second.frozenUntil('BE->DO'), 5000);
});

test('битый файл состояния не мешает старту', async () => {
  const fs = memoryFs();
  fs.files.set('push.json', '{ это не json');
  const warnings = [];
  const state = new PushState({ file: 'push.json', fs, logger: { warn: (message) => warnings.push(message) } });

  await state.load();

  assert.equal(state.cursor, 0);
  assert.deepEqual(state.pendingList(), []);
  assert.equal(warnings.length, 1);
});
