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
    assert.deepEqual(entries, ['session-a', 'session-b', 'session-c']);

    await b.deregister({ role: '@B', product: 'Chat', sessionId: 'session-b' });
    const after = (await a.list()).map((entry) => entry.sessionId).sort();
    assert.deepEqual(after, ['session-a', 'session-c']);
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
