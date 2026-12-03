import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import fs from 'node:fs/promises';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import test from 'node:test';

const childScript = fileURLToPath(new URL('./fixtures/push-child.mjs', import.meta.url));

function message(id, role, timestamp) {
  return {
    messageId: id,
    product: 'Chat',
    from: '@BE',
    to: [{ product: 'Chat', role }],
    text: id,
    timestamp,
  };
}

async function body(request) {
  const chunks = [];
  for await (const chunk of request) chunks.push(chunk);
  return JSON.parse(Buffer.concat(chunks).toString('utf8') || '{}');
}

async function runChild(config) {
  const child = spawn(process.execPath, [childScript, JSON.stringify(config)], { stdio: 'inherit' });
  const exitCode = await new Promise((resolve, reject) => {
    child.once('error', reject);
    child.once('close', resolve);
  });
  assert.equal(exitCode, 0, `child ${config.sessionId} exited ${exitCode}`);
}

test('BE-002: 3 ОС-процесса × 360 polls, restart и pending закрытой сессии', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-be002-'));
  const deliveries = [];
  const logs = [];
  const cursors = new Map();
  const feed = [message('m-a', '@A', 1), message('m-b', '@B', 2), message('m-c', '@C', 3)];
  const server = http.createServer(async (request, response) => {
    try {
      const url = new URL(request.url, 'http://127.0.0.1');
      if (url.pathname === '/messages/recent') {
        const since = Number(url.searchParams.get('since')) || 0;
        const limit = Number(url.searchParams.get('limit')) || 100;
        const messages = feed.filter((row) => row.timestamp > since).slice(0, limit);
        response.writeHead(200, { 'Content-Type': 'application/json' });
        response.end(JSON.stringify({ since, messages }));
        return;
      }
      if (url.pathname === '/messages/read-cursor') {
        const role = String(url.searchParams.get('role') ?? '').replace(/^@/, '').toUpperCase();
        const product = url.searchParams.get('product') ?? 'Chat';
        response.writeHead(200, { 'Content-Type': 'application/json' });
        response.end(JSON.stringify({ product, role, lastReadAt: cursors.get(`${product}|${role}`) ?? null }));
        return;
      }
      if (url.pathname === '/delivery' && request.method === 'POST') {
        deliveries.push(await body(request));
        response.writeHead(200).end('{}');
        return;
      }
      if (url.pathname === '/logs' && request.method === 'POST') {
        logs.push(await body(request));
        response.writeHead(200).end('{}');
        return;
      }
      response.writeHead(404).end();
    } catch (error) {
      response.writeHead(500).end(String(error?.stack ?? error));
    }
  });
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  const address = server.address();
  const baseUrl = `http://127.0.0.1:${address.port}`;

  try {
    const configs = ['A', 'B', 'C'].map((role) => ({
      baseUrl,
      role: `@${role}`,
      sessionId: `session-${role.toLowerCase()}`,
      stateFile: path.join(directory, `session-${role.toLowerCase()}.json`),
      polls: 360,
      live: true,
    }));
    await Promise.all(configs.map(runChild));

    for (const role of ['a', 'b', 'c']) {
      assert.equal(deliveries.filter((row) => row.sessionId === `session-${role}`).length, 1);
    }
    assert.ok(logs.every((entry) => entry.logs.every((line) => !line.includes('EPERM'))));
    for (const config of configs) {
      const persisted = JSON.parse(await fs.readFile(config.stateFile, 'utf8'));
      assert.equal('cursor' in persisted, false);
      assert.equal('edge' in persisted, false);
      assert.equal('seen' in persisted, false);
      assert.equal(persisted.pending[0].deliveredAt > 0, true);
    }

    // Роль прочитала через inbox: серверный маркер, не файл. Restart не даёт дубля.
    cursors.set('Chat|A', 1);
    await runChild({ ...configs[0], polls: 10 });
    assert.equal(deliveries.filter((row) => row.sessionId === 'session-a').length, 1);

    // Pending закрытой сессии переживает restart и доставляется при открытии.
    feed.push(message('m-c-next', '@C', 4));
    const closed = {
      baseUrl,
      role: '@C',
      sessionId: 'session-c-closed',
      stateFile: path.join(directory, 'session-c-closed.json'),
      polls: 2,
      live: false,
    };
    await runChild(closed);
    const pending = JSON.parse(await fs.readFile(closed.stateFile, 'utf8'));
    assert.equal(pending.pending.length, 2);
    assert.ok(pending.pending.every((item) => !item.deliveredAt));

    await runChild({ ...closed, polls: 1, live: true });
    const reopened = deliveries.filter((row) => row.sessionId === 'session-c-closed');
    assert.equal(reopened.length, 1);
    assert.ok(reopened[0].text.includes('m-c'));
    assert.ok(reopened[0].text.includes('m-c-next'));
    assert.ok(logs.every((entry) => entry.logs.every((line) => !line.includes('EPERM'))));
  } finally {
    await new Promise((resolve) => server.close(resolve));
    await fs.rm(directory, { recursive: true, force: true });
  }
});
