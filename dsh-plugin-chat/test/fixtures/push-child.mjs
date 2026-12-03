import fs from 'node:fs/promises';
import { ChatPush, roleOfTarget, tagOf } from '../../lib/push.js';
import { PushState } from '../../lib/state.js';

const config = JSON.parse(process.argv[2]);
const logs = [];
const state = new PushState({ file: config.stateFile, role: config.role, product: 'Chat', fs });
await state.load();
const push = new ChatPush({
  options: {
    pollMs: 5000,
    limit: 100,
    batchWindowMs: 0,
    roles: { A: 'A', B: 'B', C: 'C', BE: 'BackEnd' },
    escalateTo: 'LM',
    maxHops: 1000,
    maxPerHour: 1000,
    hopWindowMs: 1800000,
    freezeMs: 3600000,
    pendingTtlMs: 7200000,
    maxAttempts: 20,
    broadcast: false,
    messageTemplate: 'messageId {messageId}: {text}',
    batchHeader: 'batch {count}',
    escalationTemplate: 'limit',
  },
  logger: {
    info: (line) => logs.push(`info ${line}`),
    warn: (line) => logs.push(`warn ${line}`),
    error: (line) => logs.push(`error ${line}`),
  },
  state,
  getScope: async () => ({ role: config.role, product: 'Chat' }),
  expandTarget: async (tag) => roleOfTarget(tag) === tagOf(config.role) ? [`${tag}#${config.sessionId}`] : [],
  resolveSession: async () => config.live === false ? undefined : config.sessionId,
  fetchRecent: async (since, limit) => {
    const response = await fetch(`${config.baseUrl}/messages/recent?since=${since}&limit=${limit}`);
    if (!response.ok) throw new Error(`recent ${response.status}`);
    return (await response.json()).messages;
  },
  fetchReadCursor: async (role, product) => {
    const response = await fetch(`${config.baseUrl}/messages/read-cursor?role=${encodeURIComponent(role)}&product=${encodeURIComponent(product)}`);
    if (!response.ok) throw new Error(`read-cursor ${response.status}`);
    return response.json();
  },
  send: async (sessionId, text) => {
    if (config.live === false) throw Object.assign(new Error('closed'), { code: 'NOT_LIVE' });
    const response = await fetch(`${config.baseUrl}/delivery`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ sessionId, role: config.role, text }),
    });
    if (!response.ok) throw new Error(`delivery ${response.status}`);
  },
  escalate: async () => {},
});

for (let index = 0; index < config.polls; index += 1) await push.poll();
await state.flush();
await fetch(`${config.baseUrl}/logs`, {
  method: 'POST',
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify({ sessionId: config.sessionId, logs }),
});
