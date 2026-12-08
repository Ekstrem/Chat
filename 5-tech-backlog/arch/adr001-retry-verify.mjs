// Oracle verification: real sse.js retryProjection against adr001-retry-oracle cases.
import { retryProjection } from '../../dsh-plugin-chat/lib/sse.js';

const M = 'msg-1';
const V = 100;

const mkInbox = (storeVersion, readUpTo, messageIds) => ({
  storeVersion, readUpTo,
  messages: messageIds.map((messageId) => ({ messageId })),
});

const cases = [
  ['happy: already projected', [mkInbox(100, 100, [M])], 'deliver', 1],
  ['race: projection lags 3 attempts then lands',
    [mkInbox(99, 99, []), mkInbox(99, 99, []), mkInbox(99, 99, []), mkInbox(100, 100, [M])], 'deliver', 4],
  ['skip: store>=V, messageId absent (not addressed)', [mkInbox(101, 50, [])], 'skip', 1],
  ['pending: store never reaches V within bound', Array(8).fill(mkInbox(99, 99, [])), 'pending', 8],
  ['role cursor lags, store fixed, message PRESENT -> must NOT skip', [mkInbox(100, 40, [M])], 'deliver', 1],
  ['other message present, ours absent, store>=V -> skip (no false wake)', [mkInbox(105, 105, ['msg-OTHER'])], 'skip', 1],
  ['ours present but store<V (partial projection) -> still deliver', [mkInbox(90, 90, [M])], 'deliver', 1],
];

let fails = 0;
for (const [name, seq, expectStatus, expectAttempts] of cases) {
  let i = 0;
  const outcome = await retryProjection(
    { messageId: M, version: V },
    async () => seq[Math.min(i++, seq.length - 1)],
    { sleep: async () => {}, backoffMs: 0 },
  );
  const ok = outcome.status === expectStatus && outcome.attempts === expectAttempts
    && outcome.deliver === (expectStatus === 'deliver');
  if (!ok) fails += 1;
  console.log(`${ok ? 'OK ' : 'XX '} ${name} -> ${outcome.status}/${outcome.attempts}${ok ? '' : ` EXPECTED ${expectStatus}/${expectAttempts}`}`);
}

console.log(fails === 0 ? '\nRESULT: ALL PASS' : `\nRESULT: FAIL (${fails})`);
process.exitCode = fails === 0 ? 0 : 1;
