import assert from 'node:assert/strict';
import test from 'node:test';
import { ApiRegistrationStore } from '../lib/agent-api.js';

function server() {
  const agents = [];
  const sessions = new Map();
  const calls = [];
  const request = async (_transport, path, init = {}, role) => {
    calls.push({ path, init, role });
    if (path === '/agents/register') {
      const body = JSON.parse(init.body);
      const entry = { role: body.role, product: body.product, sessionId: body.sessionId, registered: true, registeredAt: Date.now() };
      const index = agents.findIndex((item) => item.role === entry.role && item.product === entry.product);
      if (index >= 0) agents[index] = entry;
      else agents.push(entry);
      sessions.set(`${entry.product}|${entry.role}`, entry.sessionId);
      return JSON.stringify({ success: true });
    }
    if (path.startsWith('/agents/current-session')) {
      const url = new URL('http://test' + path);
      const entry = agents.find((item) => item.role === url.searchParams.get('role') && item.product === url.searchParams.get('product'));
      return entry ? JSON.stringify({ ...entry, sessionId: sessions.get(`${entry.product}|${entry.role}`) }) : JSON.stringify({});
    }
    const url = new URL('http://test' + path);
    const product = url.searchParams.get('product');
    return JSON.stringify(agents
      .filter((entry) => !product || entry.product === product)
      .map(({ sessionId, ...entry }) => entry));
  };
  return { agents, sessions, calls, request, requestWithRetry: request };
}

function storeFor(s) {
  return new ApiRegistrationStore({
    transport: { product: 'Chat' }, request: s.request, requestWithRetry: s.requestWithRetry,
  });
}

test('реестр не кэшируется: изменения сервера видны при следующем чтении', async () => {
  const s = server();
  const store = storeFor(s);
  s.agents.push({ role: '@A', product: 'Chat', sessionId: 'a', registered: true, registeredAt: 1 });
  assert.equal((await store.list('Chat')).length, 1);
  s.agents.push({ role: '@B', product: 'Chat', sessionId: 'b', registered: true, registeredAt: 2 });
  assert.equal((await store.list('Chat')).length, 2);
});

test('для мостов sessionId добирается через current-session, а не из общего списка', async () => {
  const s = server();
  s.agents.push({ role: '@A', product: 'Chat', sessionId: 'a', registered: true, registeredAt: 1 });
  s.sessions.set('Chat|@A', 'a');
  const store = storeFor(s);
  const listed = await store.listWithSessions('Chat');
  assert.equal(listed[0].sessionId, 'a');
  assert.ok(s.calls.some((call) => call.path.includes('/agents/current-session')));
});

test('recordSent не вызывает API и не создаёт registration-файл', async () => {
  const s = server();
  const store = storeFor(s);
  await store.recordSent('a', 'm1');
  assert.equal(await store.ownsMessage('a', 'm1'), true);
  assert.equal(s.calls.length, 0);
});
