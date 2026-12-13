#!/usr/bin/env node
// E2E smoke трёх сервисов Chat: Messages 8090, Agents 8091, AccessControl 8092.
// Требует JWT_SIGNING_KEY; rc=0 — все проверки прошли.
import { createHmac, randomUUID } from 'node:crypto';

const env = process.env;
const messages = env.MESSAGES_URL ?? 'http://127.0.0.1:8090';
const agents = env.AGENTS_URL ?? 'http://127.0.0.1:8091';
const access = env.ACCESS_URL ?? 'http://127.0.0.1:8092';
const key = env.JWT_SIGNING_KEY;
const product = env.SMOKE_PRODUCT ?? 'Chat';
const role = env.SMOKE_ROLE ?? '@BE';
const target = env.SMOKE_TARGET ?? '@DO@Chat';
if (!key) {
  console.error('JWT_SIGNING_KEY не задан');
  process.exit(2);
}

const b64 = (value) => Buffer.from(typeof value === 'string' ? value : JSON.stringify(value)).toString('base64url');
function token(tokenRole, kind = 'agent') {
  const header = b64({ alg: 'HS256', typ: 'JWT' });
  const payload = b64({ iss: 'chat', aud: 'chat', product, role: tokenRole, kind, exp: Math.floor(Date.now() / 1000) + 600 });
  const signature = createHmac('sha256', key).update(`${header}.${payload}`).digest('base64url');
  return `${header}.${payload}.${signature}`;
}

const serviceToken = token(role, 'service');
const userToken = token(role);
const managerToken = token('@LM');
const failures = [];

async function check(name, action) {
  try {
    await action();
    console.log(`PASS ${name}`);
  } catch (error) {
    failures.push(`${name}: ${error?.message ?? error}`);
    console.log(`FAIL ${name} — ${error?.message ?? error}`);
  }
}

async function json(url, { method = 'GET', auth, body } = {}) {
  const response = await fetch(url, {
    method,
    headers: {
      ...(auth ? { Authorization: `Bearer ${auth}` } : {}),
      ...(body ? { 'Content-Type': 'application/json' } : {}),
    },
    body: body ? JSON.stringify(body) : undefined,
    signal: AbortSignal.timeout(15000),
  });
  const text = await response.text();
  if (!response.ok) throw new Error(`HTTP ${response.status}: ${text.slice(0, 200)}`);
  return text ? JSON.parse(text) : undefined;
}

for (const [name, base] of [['Messages', messages], ['Agents', agents], ['Access', access]]) {
  await check(`${name} /hc`, async () => {
    const response = await fetch(`${base}/hc`, { headers: { Authorization: `Bearer ${serviceToken}` }, signal: AbortSignal.timeout(10000) });
    if (response.status !== 200) throw new Error(`HTTP ${response.status}`);
  });
}

const sessionId = `smoke-${Date.now()}`;
await check('Agents register → current-session', async () => {
  const result = await json(`${agents}/agents/register`, {
    method: 'POST', auth: userToken, body: { correlationToken: randomUUID(), product, role, sessionId },
  });
  if (!result.success) throw new Error(result.reasons?.join('; '));
  const deadline = Date.now() + 10000;
  let current;
  while (Date.now() < deadline) {
    try {
      current = await json(`${agents}/agents/current-session?product=${encodeURIComponent(product)}&role=${encodeURIComponent(role)}`, { auth: serviceToken });
      if (current.sessionId === sessionId) break;
    } catch (error) {
      if (!String(error?.message).includes('HTTP 404')) throw error;
    }
    await new Promise((resolve) => setTimeout(resolve, 100));
  }
  if (current?.sessionId !== sessionId) throw new Error(`current=${current?.sessionId}`);
});

await check('Agents deregister', async () => {
  const result = await json(`${agents}/agents/deregister`, {
    method: 'POST', auth: userToken, body: { correlationToken: randomUUID(), product, role },
  });
  if (!result.success) throw new Error(result.reasons?.join('; '));
});

await check(`Access grant ${target}`, async () => {
  const result = await json(`${access}/access/write/grant`, {
    method: 'POST', auth: managerToken, body: {
      correlationToken: randomUUID(), subjectProduct: product, subjectRole: role,
      target, expiresAt: Date.now() + 3600_000,
    },
  });
  if (!result.success) throw new Error(result.reasons?.join('; '));
});

await check('Messages send → recent → inbox', async () => {
  const text = `smoke-${Date.now()}`;
  const sent = await json(`${messages}/messages/send`, {
    method: 'POST', auth: userToken, body: { correlationToken: randomUUID(), product, role, to: '@DO', text },
  });
  if (!sent.success) throw new Error(sent.reasons?.join('; '));
  const deadline = Date.now() + 10000;
  let found = false;
  while (Date.now() < deadline) {
    const recent = await json(`${messages}/messages/recent?limit=20`, { auth: userToken });
    found = (recent.messages ?? []).some((message) => message.text === text);
    if (found) break;
    await new Promise((resolve) => setTimeout(resolve, 100));
  }
  if (!found) throw new Error('сообщение не в recent');
});

await check('SSE /notifications/stream heartbeat', async () => {
  const controller = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 20000);
  try {
    const response = await fetch(`${messages}/notifications/stream?product=${encodeURIComponent(product)}`, {
      headers: { Authorization: `Bearer ${serviceToken}`, Accept: 'text/event-stream' }, signal: controller.signal,
    });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    let text = '';
    while (!text.includes(': heartbeat')) {
      const { done, value } = await reader.read();
      if (done) break;
      text += decoder.decode(value, { stream: true });
    }
    if (!text.includes(': heartbeat')) throw new Error('нет heartbeat за 20с');
  } finally {
    clearTimeout(timeout);
    controller.abort();
  }
});

if (failures.length) {
  console.log(`\nSMOKE FAILED: ${failures.length}`);
  for (const failure of failures) console.log(` - ${failure}`);
  process.exit(1);
}
console.log('\nSMOKE OK');
