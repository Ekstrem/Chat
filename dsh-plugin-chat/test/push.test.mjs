import assert from 'node:assert/strict';
import test from 'node:test';

import { ChatPush, render, roleOfTarget, tagOf } from '../lib/push.js';
import { PushState } from '../lib/state.js';

const silent = { info() {}, warn() {}, error() {}, debug() {} };

/** Стенд: лента в памяти, сессии по тегу, доставка в массив. */
function makeHarness({ feed = [], options = {}, sessions = {}, live = true, logger = silent, autoRead = true, scope = { role: '@DO', product: 'Chat' } } = {}) {
  const clock = { now: 1_000_000 };
  const sent = [];
  const escalations = [];
  const resolved = [];
  const harness = {
    feed,
    sent,
    escalations,
    clock,
    live,
    fetchCalls: [],
    readCursorCalls: [],
    cursors: new Map(),
    autoRead,
  };
  const state = new PushState();
  const push = new ChatPush({
    options: {
      history: 'deliver',
      pollMs: 500,
      limit: 100,
      batchWindowMs: 0,
      roles: { BE: 'BackEnd', DO: 'DevOps', TL: 'TechLead', PO: 'PO' },
      escalateTo: 'TL',
      messageTemplate: 'от {from}: «{text}» (messageId {messageId})',
      batchHeader: 'пачка {count} от {from}:',
      escalationTemplate: 'лимит {from} ↔ {to} ({reason}), в очереди {count}',
      maxHops: 4,
      hopWindowMs: 1_800_000,
      maxPerHour: 40,
      freezeMs: 600_000,
      pendingTtlMs: 7_200_000,
      maxAttempts: 20,
      broadcast: false,
      ...options,
    },
    logger,
    state,
    now: () => clock.now,
    getScope: async () => scope,
    fetchRecent: async (since, limit) => {
      harness.fetchCalls.push({ since, limit });
      return feed.filter((row) => row.timestamp > since).sort((a, b) => a.timestamp - b.timestamp).slice(0, limit);
    },
    fetchReadCursor: async (role, product = 'Chat') => {
      harness.readCursorCalls.push({ role: tagOf(role), product });
      if (harness.readCursorError) throw harness.readCursorError;
      return {
        product,
        role,
        lastReadAt: harness.cursors.get(`${product}|${tagOf(role)}`) ?? null,
      };
    },
    resolveSession: async (tag) => {
      resolved.push(tag);
      return sessions[roleOfTarget(tag)];
    },
    send: async (sessionId, text) => {
      if (!harness.live) {
        throw Object.assign(new Error('сессия закрыта'), { code: 'NOT_LIVE' });
      }
      sent.push({ sessionId, text });
      if (harness.autoRead) {
        const role = Object.entries(sessions).find(([, id]) => id === sessionId)?.[0];
        if (role) {
          let latest = harness.cursors.get(`Chat|${role}`) ?? 0;
          for (const match of text.matchAll(/messageId\s+([A-Za-z0-9_-]+)/g)) {
            const row = feed.find((item) => item.messageId === match[1]);
            if (row) latest = Math.max(latest, row.timestamp);
          }
          harness.cursors.set(`Chat|${role}`, latest);
        }
      }
    },
    escalate: async (text, to) => {
      escalations.push({ text, to });
    },
  });
  harness.push = push;
  harness.resolved = resolved;
  return harness;
}

const message = (messageId, from, to, text, timestamp, extra = {}) => ({
  messageId,
  from,
  to,
  text,
  timestamp,
  product: 'Chat',
  ...extra,
});

test('tagOf: @DO → DO, регистр и пробелы не важны', () => {
  assert.equal(tagOf('@DO'), 'DO');
  assert.equal(tagOf(' be '), 'BE');
  assert.equal(tagOf(null), '');
});

test('render подставляет переменные шаблона', () => {
  assert.equal(render('от {from} к {to} ({count})', { from: 'BE', to: 'DO', count: 2 }), 'от BE к DO (2)');
  assert.equal(render('{nope}|{zero}', { zero: 0 }), '|0');
});

test('сообщение адресату доставляется в его сессию с полным текстом', async () => {
  const text = 'длинный текст '.repeat(400);
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO'], text, 100)],
    sessions: { DO: 'session-do' },
  });

  const stats = await harness.push.poll();

  assert.equal(stats.enqueued, 1);
  assert.equal(stats.delivered, 1);
  assert.equal(harness.sent.length, 1);
  assert.equal(harness.sent[0].sessionId, 'session-do');
  assert.equal(harness.sent[0].text, `от BE: «${text}» (messageId m1)`);
  assert.equal(harness.push.state.pendingList().length, 0);
});

test('несколько адресатов получают каждый своё, включая одинаковый тег', async () => {
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO', '@BE', '@TL'], 'привет', 100)],
    sessions: { DO: 's-do', BE: 's-be', TL: 's-tl' },
  });

  await harness.push.poll();

  assert.deepEqual(harness.sent.map((item) => item.sessionId).sort(), ['s-be', 's-do', 's-tl']);
});

test('роль вне карты roles не получает ничего', async () => {
  const harness = makeHarness({ feed: [message('m1', '@BE', ['@XX'], 'привет', 100)] });

  const stats = await harness.push.poll();

  assert.equal(stats.enqueued, 0);
  assert.equal(harness.sent.length, 0);
});

test('ALL рассылается всем, кроме автора, только при broadcast', async () => {
  const feed = [message('m1', '@BE', ['ALL'], 'всем', 100)];

  const off = makeHarness({ feed });
  await off.push.poll();
  assert.equal(off.sent.length, 0);

  const on = makeHarness({ feed, options: { broadcast: true }, sessions: { DO: 's-do', TL: 's-tl', PO: 's-po' } });
  await on.push.poll();
  assert.deepEqual(on.sent.map((item) => item.sessionId).sort(), ['s-do', 's-po', 's-tl']);
});

test('одно и то же сообщение не доставляется дважды', async () => {
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO'], 'привет', 100)],
    sessions: { DO: 's-do' },
  });

  await harness.push.poll();
  await harness.push.poll();
  await harness.push.poll();

  assert.equal(harness.sent.length, 1);
});

test('два сообщения с одной меткой времени не теряются', async () => {
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO'], 'первое', 500), message('m2', '@BE', ['@DO'], 'второе', 500)],
    sessions: { DO: 's-do' },
  });

  await harness.push.poll();
  await harness.push.poll();

  assert.equal(harness.sent.length, 1);
  assert.match(harness.sent[0].text, /первое/);
  assert.match(harness.sent[0].text, /второе/);
  assert.equal(harness.cursors.get('Chat|DO'), 500);
  assert.equal(harness.push.state.pendingList().length, 0);
  assert.equal('cursor' in harness.push.state.data, false);
  assert.equal('seen' in harness.push.state.data, false);
});

test('пачка сообщений одному адресату уходит одним ходом', async () => {
  const harness = makeHarness({
    feed: [
      message('m1', '@BE', ['@DO'], 'первое', 100),
      message('m2', '@TL', ['@DO'], 'второе', 200),
      message('m3', '@BE', ['@DO'], 'третье', 300),
    ],
    sessions: { DO: 's-do' },
  });

  await harness.push.poll();

  assert.equal(harness.sent.length, 1);
  assert.equal(harness.sent[0].text.split('\n')[0], 'пачка 3 от BE, TL:');
  assert.equal(harness.sent[0].text.split('\n').length, 4);
});

test('дебаунс: пачка ждёт batchWindowMs и уходит одним ходом', async () => {
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO'], 'первое', 100)],
    sessions: { DO: 's-do' },
    options: { batchWindowMs: 8000 },
  });

  await harness.push.poll();
  assert.equal(harness.sent.length, 0);

  harness.feed.push(message('m2', '@BE', ['@DO'], 'второе', 200));
  harness.clock.now += 3000;
  await harness.push.poll();
  assert.equal(harness.sent.length, 0);

  harness.clock.now += 9000;
  await harness.push.poll();
  assert.equal(harness.sent.length, 1);
  assert.match(harness.sent[0].text, /первое/);
  assert.match(harness.sent[0].text, /второе/);
});

test('закрытый тред: сообщение ждёт и попытки не сгорают', async () => {
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO'], 'привет', 100)],
    sessions: { DO: 's-do' },
    live: false,
  });

  for (let round = 0; round < 30; round += 1) await harness.push.poll();
  assert.equal(harness.sent.length, 0);
  assert.equal(harness.push.state.pendingList().length, 1);
  assert.equal(harness.push.state.attemptsOf(harness.push.state.pendingList()[0]), 0);

  harness.live = true;
  await harness.push.poll();
  assert.equal(harness.sent.length, 1);
});

test('сессия не найдена: сообщение ждёт, попытки считаются и после maxAttempts снимается', async () => {
  const warnings = [];
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO'], 'привет', 100)],
    sessions: {},
    options: { maxAttempts: 3 },
    logger: { ...silent, warn: (line) => warnings.push(line) },
  });

  await harness.push.poll();
  await harness.push.poll();
  await harness.push.poll();
  assert.equal(harness.push.state.pendingList().length, 1);

  await harness.push.poll();
  assert.equal(harness.push.state.pendingList().length, 0);
  assert.ok(warnings.some((line) => line.includes('не найдена')));
  assert.ok(warnings.some((line) => line.includes('не доставлено за 3 попыток')));
});

test('сбой доставки считается попыткой, после — сообщение доставляется', async () => {
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO'], 'привет', 100)],
    sessions: { DO: 's-do' },
  });
  let fail = true;
  harness.push.send = async (sessionId, text) => {
    if (fail) throw new Error('агент недоступен');
    harness.sent.push({ sessionId, text });
  };

  await harness.push.poll();
  assert.equal(harness.push.state.attemptsOf(harness.push.state.pendingList()[0]), 1);

  fail = false;
  await harness.push.poll();
  assert.equal(harness.sent.length, 1);
});

test('устаревшее сообщение снимается с очереди по TTL', async () => {
  const warnings = [];
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO'], 'привет', 100)],
    sessions: {},
    options: { pendingTtlMs: 1000 },
    logger: { ...silent, warn: (line) => warnings.push(line) },
  });

  await harness.push.poll();
  harness.clock.now += 5000;
  await harness.push.poll();

  assert.equal(harness.push.state.pendingList().length, 0);
  assert.ok(warnings.some((line) => line.includes('устарело')));
});

test('server last_read: старт не будит историю до lastReadAt, новое доставляется', async () => {
  const harness = makeHarness({
    feed: [message('old-1', '@BE', ['@DO'], 'старое', 10), message('old-2', '@BE', ['@DO'], 'свежее', 50)],
    sessions: { DO: 's-do' },
  });
  harness.cursors.set('Chat|DO', 50);

  await harness.push.start();
  harness.push.stop();

  assert.equal(harness.sent.length, 0);
  assert.deepEqual(harness.fetchCalls, [{ since: 49, limit: 100 }]);
  assert.equal('cursor' in harness.push.state.data, false);
  assert.equal('seen' in harness.push.state.data, false);

  harness.feed.push(message('new', '@BE', ['@DO'], 'новое', 60));
  await harness.push.poll();
  assert.equal(harness.sent.length, 1);
  assert.match(harness.sent[0].text, /новое/);
  assert.doesNotMatch(harness.sent[0].text, /старое|свежее/);
});

test('server last_read: ошибка курсора не читает ленту; после сбоя история не уходит', async () => {
  const errors = [];
  const harness = makeHarness({
    feed: [message('old-1', '@BE', ['@DO'], 'старое', 10)],
    sessions: { DO: 's-do' },
    logger: { ...silent, error: (line) => errors.push(line) },
  });
  harness.readCursorError = new Error('туннель лежит');

  await harness.push.start();
  harness.push.stop();
  const failed = await harness.push.safePoll();

  assert.equal(failed.failed, true);
  assert.equal(harness.sent.length, 0);
  assert.equal(harness.fetchCalls.length, 0);
  assert.ok(errors.some((line) => line.includes('проход упал')));

  delete harness.readCursorError;
  harness.cursors.set('Chat|DO', 10);
  await harness.push.poll();
  assert.equal(harness.sent.length, 0);
  assert.deepEqual(harness.fetchCalls, [{ since: 9, limit: 100 }]);

  harness.feed.push(message('new', '@BE', ['@DO'], 'новое', 20));
  await harness.push.poll();
  assert.equal(harness.sent.length, 1);
  assert.match(harness.sent[0].text, /новое/);
  assert.doesNotMatch(harness.sent[0].text, /старое/);
});

test('history deliver: на первом запуске уходит вся лента', async () => {
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO'], 'первое', 10), message('m2', '@BE', ['@DO'], 'второе', 20)],
    sessions: { DO: 's-do' },
  });

  await harness.push.start();
  harness.push.stop();

  assert.equal(harness.sent.length, 1);
  assert.match(harness.sent[0].text, /первое/);
  assert.match(harness.sent[0].text, /второе/);
});

test('лимит страниц: длинная лента вычитается за несколько проходов без потерь', async () => {
  const feed = Array.from({ length: 7 }, (_, index) => message(`m${index}`, '@BE', ['@DO'], `текст ${index}`, index + 1));
  const harness = makeHarness({ feed, sessions: { DO: 's-do' }, options: { limit: 3, maxHops: 1000 } });

  await harness.push.poll();
  await harness.push.poll();
  await harness.push.poll();
  await harness.push.poll();

  const delivered = harness.sent.flatMap((item) => item.text.split('\n')).join('\n');
  for (let index = 0; index < 7; index += 1) assert.ok(delivered.includes(`текст ${index}`));
});

test('dryRun: доставка только логируется, сессия не будится', async () => {
  const lines = [];
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO'], 'привет', 100)],
    sessions: { DO: 's-do' },
    options: { dryRun: true },
    logger: { ...silent, info: (line) => lines.push(line), warn: (line) => lines.push(line) },
  });

  const stats = await harness.push.poll();

  assert.equal(stats.delivered, 1);
  assert.equal(harness.sent.length, 0);
  assert.equal(harness.push.state.pendingList().length, 1);
  assert.equal(harness.push.state.pendingList()[0].deliveredAt, harness.clock.now);
  assert.ok(lines.some((line) => line.includes('dry-run') && line.includes('s-do')));

  // dry-run не двигает серверный last_read; подтверждение приходит отдельно.
  harness.cursors.set('Chat|DO', 100);
  await harness.push.poll();
  assert.equal(harness.push.state.pendingList().length, 0);
  assert.equal(lines.filter((line) => line.includes('dry-run')).length, 1);
});

test('пинг-понг: после maxHops кругов пары переписка уходит координатору, пара замораживается', async () => {
  const harness = makeHarness({
    sessions: { DO: 's-do', BE: 's-be', TL: 's-tl' },
    options: { maxHops: 2, maxPerHour: 1000 },
  });
  const exchange = async (index) => {
    harness.feed.push(message(`d${index}`, '@BE', ['@DO'], 'вопрос', 100 + index * 10));
    harness.feed.push(message(`b${index}`, '@DO', ['@BE'], 'ответ', 105 + index * 10));
    harness.clock.now += 1000;
    await harness.push.poll();
  };

  // Обе пары (BE -> DO и DO -> BE) прошли два круга — лимит достигнут, третий уходит координатору.
  await exchange(1);
  await exchange(2);
  assert.equal(harness.escalations.length, 0);
  const sentBefore = harness.sent.length;

  await exchange(3);

  assert.equal(harness.sent.length, sentBefore);
  assert.deepEqual(
    harness.escalations.map((item) => item.text).sort(),
    [
      'лимит BE ↔ @DO@Chat (2 кругов за 30 мин), в очереди 1',
      'лимит DO ↔ @BE@Chat (2 кругов за 30 мин), в очереди 1',
    ],
  );
  // Замороженные сообщения остались в очереди — они уйдут адресатам после разморозки.
  assert.equal(harness.push.state.pendingList().length, 2);
  assert.equal(harness.push.state.frozenUntil('BE->@DO@Chat') > harness.clock.now, true);
  assert.equal(harness.push.state.frozenUntil('DO->@BE@Chat') > harness.clock.now, true);
});

test('после разморозки и выхода кругов за окно сообщения доставляются', async () => {
  const harness = makeHarness({
    sessions: { DO: 's-do' },
    options: { maxHops: 1, maxPerHour: 1000, freezeMs: 600_000, hopWindowMs: 300_000 },
  });
  harness.feed.push(message('m1', '@BE', ['@DO'], 'первый', 100));
  await harness.push.poll();
  assert.equal(harness.sent.length, 1);

  harness.feed.push(message('m2', '@BE', ['@DO'], 'второй', 110));
  await harness.push.poll();
  assert.equal(harness.escalations.length, 1);
  assert.equal(harness.sent.length, 1);

  // Заморозка ещё действует.
  harness.clock.now += 400_000;
  await harness.push.poll();
  assert.equal(harness.sent.length, 1);

  harness.clock.now += 300_000;
  await harness.push.poll();
  assert.equal(harness.sent.length, 2);
  assert.match(harness.sent[1].text, /второй/);
});

test('потолок входящих в час защищает роль от шторма от разных авторов', async () => {
  const harness = makeHarness({
    sessions: { DO: 's-do', PO: 's-po' },
    options: { maxHops: 1000, maxPerHour: 2 },
  });
  harness.feed.push(message('m1', '@BE', ['@DO'], 'раз', 100));
  harness.feed.push(message('m2', '@PO', ['@DO'], 'два', 110));
  await harness.push.poll();
  assert.equal(harness.sent.length, 1);

  harness.feed.push(message('m3', '@BE', ['@DO'], 'три', 120));
  await harness.push.poll();

  assert.equal(harness.sent.length, 1);
  assert.equal(harness.escalations.length, 1);
  assert.match(harness.escalations[0].text, /реплик за час/);
});

test('координатор-адресат не лимитируется и не эскалируется на самого себя', async () => {
  const harness = makeHarness({
    sessions: { DO: 's-do', TL: 's-tl' },
    options: { maxHops: 1, maxPerHour: 1 },
  });

  for (let index = 0; index < 5; index += 1) {
    harness.feed.push(message(`d${index}`, '@DO', ['@TL'], 'отчёт', 100 + index * 10));
    harness.clock.now += 1000;
    await harness.push.poll();
  }

  assert.equal(harness.escalations.length, 0);
  assert.equal(harness.sent.filter((item) => item.sessionId === 's-tl').length, 5);
});

test('dryRun: эскалация не отправляется в чат', async () => {
  const harness = makeHarness({
    sessions: { DO: 's-do' },
    options: { maxHops: 1, maxPerHour: 1000, dryRun: true },
  });
  harness.feed.push(message('m1', '@BE', ['@DO'], 'первый', 100));
  await harness.push.poll();
  harness.feed.push(message('m2', '@BE', ['@DO'], 'второй', 110));
  await harness.push.poll();

  assert.equal(harness.escalations.length, 0);
});

test('ошибка источника в одном проходе не останавливает мост', async () => {
  const errors = [];
  const harness = makeHarness({
    feed: [message('m1', '@BE', ['@DO'], 'привет', 100)],
    sessions: { DO: 's-do' },
    logger: { ...silent, error: (line) => errors.push(line) },
  });
  const original = harness.push.fetchRecent;
  harness.push.fetchRecent = async () => {
    throw new Error('chat api 502');
  };

  const failed = await harness.push.safePoll();
  assert.equal(failed.failed, true);
  assert.equal(errors.length, 1);

  harness.push.fetchRecent = original;
  const stats = await harness.push.safePoll();
  assert.equal(stats.delivered, 1);
  assert.equal(harness.sent.length, 1);
});

test('safePoll не заходит в новый проход, пока идёт предыдущий', async () => {
  const harness = makeHarness({ feed: [], sessions: {} });
  let release;
  let markFetchStarted;
  const fetchStarted = new Promise((resolve) => { markFetchStarted = resolve; });
  harness.push.fetchRecent = () => new Promise((resolve) => {
    release = () => resolve([]);
    markFetchStarted();
  });

  const first = harness.push.safePoll();
  const second = await harness.push.safePoll();
  await fetchStarted;
  release();

  assert.equal(second.skipped, true);
  await first;
});

test('start/stop: опрос планируется и останавливается', async () => {
  const harness = makeHarness({ feed: [], sessions: {}, options: { pollMs: 500 } });

  await harness.push.start();
  assert.ok(harness.push.timer);
  const timer = harness.push.timer;

  harness.push.stop();
  assert.equal(harness.push.timer, undefined);
  clearTimeout(timer);
});
