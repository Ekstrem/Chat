import assert from 'node:assert/strict';
import { fork } from 'node:child_process';
import fs from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';

const duration = Number(process.env.BE002_STRESS_MS ?? 2000);

test(`BE-002: три процесса DSH на одну product (${duration} ms) — per-session state без EPERM и дублей`, { timeout: duration + 15000 }, async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'be002-state-stress-'));
  const sessions = ['be-1', 'be-2', 'be-3'];
  const children = sessions.map((sessionId) => fork(
    path.join(process.cwd(), 'test', 'multiprocess-state-child.mjs'),
    [],
    {
      env: {
        ...process.env,
        sessionId,
        directory,
        durationMs: String(duration),
        product: 'XDiary',
        role: '@BE@XDiary',
      },
      silent: true,
    },
  ));
  await Promise.all(children.map((child) => new Promise((resolve, reject) => {
    child.once('error', reject);
    child.once('exit', (code) => code === 0 ? resolve() : reject(new Error(`child exit ${code}`)));
  })));

  const deliveries = [];
  for (const sessionId of sessions) {
    const result = JSON.parse(await fs.readFile(path.join(directory, `${sessionId}.result.json`), 'utf8'));
    assert.deepEqual(result.errors, [], `${sessionId}: ${result.errors.join('; ')}`);
    assert.equal(result.hasLegacyCursor, false);
    deliveries.push(...result.deliveries);
  }
  assert.ok(deliveries.length > 0);
  assert.equal(new Set(deliveries).size, deliveries.length, 'каждое сообщение доставлено ровно один раз');
  await fs.rm(directory, { recursive: true, force: true });
});
