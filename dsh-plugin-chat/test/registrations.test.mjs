import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { RegistrationStore } from '../lib/registrations.js';

test('два писателя: register B сохраняет A, deregister B не трогает A', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-registry-writers-'));
  const file = path.join(directory, 'registrations.json');
  const a = new RegistrationStore({ file, fs });
  const b = new RegistrationStore({ file, fs });
  try {
    await Promise.all([
      a.register({ role: '@A', product: 'Chat', session: 'A', sessionId: 'session-a' }),
      b.register({ role: '@B', product: 'Chat', session: 'B', sessionId: 'session-b' }),
    ]);

    // Третий процесс пишет между регистрациями — его запись тоже не должна теряться.
    const c = new RegistrationStore({ file, fs });
    await c.register({ role: '@C', product: 'XDiary', session: 'C', sessionId: 'session-c' });
    const d = new RegistrationStore({ file, fs });
    const entries = (await d.list()).map((entry) => entry.sessionId).sort();
    assert.deepEqual(entries, ['session-a', 'session-b', 'session-c'], await fs.readFile(file, 'utf8'));

    await b.deregister({ role: '@B', product: 'Chat', sessionId: 'session-b' });
    const after = (await a.list()).map((entry) => entry.sessionId).sort();
    assert.deepEqual(after, ['session-a', 'session-c']);
  } finally {
    await fs.rm(directory, { recursive: true, force: true });
  }
});

test('recordSent другого писателя не затирает регистрации (T2)', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-registry-sent-'));
  const file = path.join(directory, 'registrations.json');
  const a = new RegistrationStore({ file, fs });
  const b = new RegistrationStore({ file, fs });
  try {
    await a.register({ role: '@A', product: 'Chat', session: 'A', sessionId: 'session-a' });
    await b.register({ role: '@B', product: 'Chat', session: 'B', sessionId: 'session-b' });
    await b.recordSent('session-b', 'm-1');
    const entries = await a.list();
    assert.deepEqual(entries.map((entry) => entry.sessionId).sort(), ['session-a', 'session-b']);
    assert.deepEqual(entries.find((entry) => entry.sessionId === 'session-b').sentMessageIds, ['m-1']);
    assert.equal(entries.find((entry) => entry.sessionId === 'session-a').sentMessageIds, undefined);
  } finally {
    await fs.rm(directory, { recursive: true, force: true });
  }
});

test('повторный register той же (role, product) заменяет сессию без дубля (T4)', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-registry-rebind-'));
  const file = path.join(directory, 'registrations.json');
  const first = new RegistrationStore({ file, fs });
  const second = new RegistrationStore({ file, fs });
  try {
    await first.register({ role: '@A', product: 'Chat', session: 'old', sessionId: 'session-old' });
    await first.recordSent('session-old', 'old-message');
    await second.register({ role: '@A', product: 'Chat', session: 'new', sessionId: 'session-new' });
    const entries = await first.list();
    assert.equal(entries.length, 1);
    assert.equal(entries[0].sessionId, 'session-new');
    assert.deepEqual(entries[0].sentMessageIds, ['old-message']);
  } finally {
    await fs.rm(directory, { recursive: true, force: true });
  }
});

test('перенос сессии в другой продукт удаляет старую привязку (M7)', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-registry-product-'));
  const file = path.join(directory, 'registrations.json');
  const store = new RegistrationStore({ file, fs });
  try {
    await store.register({ role: '@A', product: 'XDiary', session: 'A', sessionId: 'session-a' });
    await store.register({ role: '@A', product: 'Chat', session: 'A', sessionId: 'session-a' });
    const entries = await store.list();
    assert.equal(entries.length, 1);
    assert.equal(entries[0].product, 'Chat');
    assert.equal(entries[0].sessionId, 'session-a');
  } finally {
    await fs.rm(directory, { recursive: true, force: true });
  }
});

test('повреждённый JSON сохраняется как .corrupt, реестр восстанавливается с сервера (T6)', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-registry-corrupt-'));
  const file = path.join(directory, 'registrations.json');
  await fs.writeFile(file, '{broken-json', 'utf8');
  const store = new RegistrationStore({ file, fs });
  try {
    await store.reconcileFromServer(async () => [
      { registered: true, role: '@A', product: 'Chat', session: 'server-a', sessionId: 'session-server-a', registeredAt: 123 },
    ]);
    const names = await fs.readdir(directory);
    assert.ok(names.some((name) => name.startsWith('registrations.json.corrupt-')));
    const entries = await store.list();
    assert.equal(entries.length, 1);
    assert.equal(entries[0].sessionId, 'session-server-a');
    assert.equal(entries[0].registeredAt, 123);
  } finally {
    await fs.rm(directory, { recursive: true, force: true });
  }
});

test('осиротевший lock мёртвого процесса не блокирует регистрацию', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-registry-stale-lock-'));
  const file = path.join(directory, 'registrations.json');
  await fs.writeFile(`${file}.lock`, '999999999');
  const store = new RegistrationStore({ file, fs });
  try {
    await store.register({ role: '@A', product: 'Chat', session: 'A', sessionId: 'session-a' });
    assert.deepEqual((await store.list()).map((entry) => entry.sessionId), ['session-a']);
  } finally {
    await fs.rm(directory, { recursive: true, force: true });
  }
});
