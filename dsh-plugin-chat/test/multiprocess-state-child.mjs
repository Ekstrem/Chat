import fs from 'node:fs/promises';
import path from 'node:path';
import { PushState } from '../lib/state.js';

const { sessionId, directory, durationMs, product, role } = process.env;
const duration = Number(durationMs ?? 2000);
const started = Date.now();
const errors = [];
const deliveries = [];
const state = new PushState({
  file: path.join(directory, `${sessionId}.json`),
  role,
  product,
  logger: { warn: (line) => errors.push(String(line)) },
  fs,
  now: () => Date.now(),
});
await state.load();

for (let index = 0; Date.now() - started < duration; index += 1) {
  const messageId = `${sessionId}-${index}`;
  state.enqueue({ key: messageId, target: role, from: 'BE', text: `stress ${messageId}`, ts: Date.now(), firstAt: Date.now() });
  state.markDelivered([{ key: messageId, target: role, from: 'BE', text: `stress ${messageId}` }]);
  deliveries.push(messageId);
  await state.flush();
  await new Promise((resolve) => setTimeout(resolve, 100));
}

await state.flush();
const raw = await fs.readFile(path.join(directory, `${sessionId}.json`), 'utf8');
const parsed = JSON.parse(raw);
await fs.writeFile(
  path.join(directory, `${sessionId}.result.json`),
  JSON.stringify({ sessionId, errors, deliveries, hasLegacyCursor: Object.hasOwn(parsed, 'cursor') || Object.hasOwn(parsed, 'edge') || Object.hasOwn(parsed, 'seen') }),
  'utf8',
);
