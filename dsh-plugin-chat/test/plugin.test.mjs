import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';

/** Поддельный контекст DSH: ровно те сервисы, которые просит плагин. */
function fakeContext({ agents = new Map(), logger } = {}) {
  const ctx = {
    tools: { registered: [] },
    agents: { get: (id) => agents.get(id) },
    logger,
    effects: [],
    lazy: [],
    disposeEffect: undefined,
    get(name) {
      return name === 'workspaceRegistry' ? { archivedSessionIds: ['archived-1'] } : undefined;
    },
  };
  ctx.tools.register = (tool) => {
    ctx.tools.registered.push(tool);
    return () => {};
  };
  ctx.inject = (services, callback) => {
    // Сервис появляется позже — как в настоящем DSH; тест подаёт его явно.
    ctx.lazy.push((servicesOf) => callback(servicesOf));
  };
  ctx.effect = (setup) => {
    ctx.effects.push(setup);
  };
  ctx.runEffects = async () => {
    for (const setup of ctx.effects) ctx.disposeEffect = await setup();
  };
  return ctx;
}

function fakeFetch(routes) {
  const calls = [];
  const fetchMock = async (url, init = {}) => {
    calls.push({ url, method: init.method ?? 'GET', body: init.body ? JSON.parse(init.body) : undefined });
    for (const [pattern, handler] of routes) {
      if (url.includes(pattern)) {
        const result = handler(init);
        if (result instanceof Error) throw result;
        return typeof result === 'string'
          ? new Response(result, { status: 200 })
          : new Response(JSON.stringify(result), { status: 200 });
      }
    }
    return new Response('not found', { status: 404 });
  };
  return { fetchMock, calls };
}

const pluginUrl = new URL('../index.js', import.meta.url).href;

async function loadPlugin() {
  const previous = globalThis.fetch;
  const loaded = await import(pluginUrl);
  return {
    ...loaded,
    restore: () => {
      globalThis.fetch = previous;
    },
  }
}

async function tmpState() {
  return path.join(await fs.mkdtemp(path.join(os.tmpdir(), 'chat-push-')), 'state.json');
}

async function cleanup(plugin, stateFile) {
  plugin.restore()
  await fs.rm(path.dirname(stateFile), { recursive: true, force: true })
}

/** Сессии, как их отдаёт DSH: DevOps — живой тред, ещё один — в архиве. Отдаются последнему собранному мосту. */
function provideSessions(ctx, title = 'Chat | DevOps') {
  const [persistenceHook, projectionHook] = ctx.lazy.slice(-2)
  persistenceHook({
    sessionPersistence: {
      list: async () => [
        { header: { id: 'session-do', createdAt: 1 } },
        { header: { id: 'archived-1', createdAt: 2 } },
        { header: { id: 'other', createdAt: 3 } },
      ],
    },
  })
  projectionHook({
    sessionProjectionCache: {
      cachedSnapshot: (header) => ({
        values: { title: header.id === 'session-do' ? title : header.id === 'other' ? 'Chat | TechLead' : 'Чужой тред' },
      }),
    },
  })
}

test('плагин объявляет имя и сервисы, регистрирует три инструмента', async () => {
  const plugin = await loadPlugin()
  const ctx = fakeContext()

  const dispose = plugin.apply(ctx, { push: { enabled: false } })

  assert.equal(plugin.name, 'chat-loop')
  assert.deepEqual(plugin.inject, ['tools', 'agents', 'workspaceRegistry'])
  assert.deepEqual(
    ctx.tools.registered.map((tool) => tool.name),
    ['chat_send', 'chat_inbox', 'chat_recent'],
  )
  dispose()
  plugin.restore()
})

test('инструменты имеют канонический JSON Schema (type:object, properties, required — не flat map)', async () => {
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const dispose = plugin.apply(ctx, { push: { enabled: false } })

  for (const tool of ctx.tools.registered) {
    const p = tool.parameters
    assert.ok(p, `${tool.name}: parameters должен быть`)
    assert.equal(p.type, 'object', `${tool.name}: parameters.type должен быть "object"`)
    assert.ok(typeof p.properties === 'object' && p.properties !== null, `${tool.name}: parameters.properties должен быть объектом`)
    assert.ok(
      !p.required || (Array.isArray(p.required) && p.required.every((r) => typeof r === 'string')),
      `${tool.name}: parameters.required должен быть массивом строк`,
    )
    // Внутри properties не должно быть плоского required: true
    for (const [key, prop] of Object.entries(p.properties)) {
      assert.ok(!prop.required, `${tool.name}.${key}: required: true не должно быть внутри свойства — только на уровне parameters.required[]`)
    }
  }

  dispose()
  plugin.restore()
})

test('chat_recent возвращает последние сообщения через Search и нормализует DTO', async () => {
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const { fetchMock, calls } = fakeFetch([
    ['/messages/search', () => [
      { id: 'new', role: '@BE', to: ['@DO'], text: 'новое', timestamp: 200 },
      { id: 'old', role: '@LM', to: ['@BE'], text: 'старое', timestamp: 100 },
    ]],
  ])
  globalThis.fetch = fetchMock

  try {
    plugin.apply(ctx, { push: { enabled: false } })
    const recent = ctx.tools.registered.find((tool) => tool.name === 'chat_recent')
    const result = await recent.execute({ limit: 2 })

    assert.ok(calls.some((call) => call.url.includes('/messages/search?limit=2')))
    assert.ok(result.detail.includes('старое'))
    assert.ok(result.detail.includes('новое'))
    assert.ok(result.detail.indexOf('старое') < result.detail.indexOf('новое'))
    assert.ok(result.detail.includes('@LM'))
    assert.ok(result.detail.includes('@BE'))
  } finally {
    plugin.restore()
  }
})

test('push выключен: за сессиями плагин не обращается', async () => {
  const plugin = await loadPlugin()
  const ctx = fakeContext()

  plugin.apply(ctx, { push: { enabled: false } })
  await ctx.runEffects()

  assert.equal(ctx.effects.length, 0)
  assert.equal(ctx.lazy.length, 0)
  plugin.restore()
})

test('push: новое сообщение будит сессию адресата и доходит целиком', async () => {
  const stateFile = await tmpState()
  const plugin = await loadPlugin()
  const followups = []
  const ctx = fakeContext({
    agents: new Map([
      ['session-do', { followup: (message) => followups.push(message) }],
      ['other', { followup: () => assert.fail('чужая сессия не должна просыпаться') }],
    ]),
  })
  const longText = 'сообщение, которое дойдёт целиком. '.repeat(60)
  let feed = []
  const { fetchMock, calls } = fakeFetch([
    ['/messages/last-timestamp', () => '500'],
    ['/messages/recent', () => ({ since: 0, messages: feed })],
  ])
  globalThis.fetch = fetchMock

  try {
    const bridge = plugin.createPush(ctx, { stateFile, batchWindowMs: 0, history: 'skip' }, defaultTransport())
    provideSessions(ctx)
    await bridge.start()
    assert.ok(calls.some((call) => call.url.includes('/messages/last-timestamp')))

    // Сервисная шина: адресату DO пришло сообщение. Сессия найдена по заголовку,
    // архив и чужой тред не задеты.
    feed = [{ messageId: 'm-1', from: '@BE', to: ['@DO'], text: longText, timestamp: 501 }]
    await bridge.poll()
    bridge.stop()

    assert.equal(followups.length, 1)
    assert.equal(followups[0].role, 'user')
    assert.equal(followups[0].source.kind, 'user')
    assert.equal(typeof followups[0].id, 'string')
    assert.ok(followups[0].content[0].text.includes(longText))
    assert.ok(followups[0].content[0].text.includes('messageId m-1'))
    assert.ok(followups[0].content[0].text.includes('от BE'))
  } finally {
    await cleanup(plugin, stateFile)
  }
})

test('apply: push стартует в эффекте и останавливается при выгрузке плагина', async () => {
  const stateFile = await tmpState()
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const { fetchMock } = fakeFetch([
    ['/messages/last-timestamp', () => '500'],
    ['/messages/recent', () => ({ since: 500, messages: [] })],
  ])
  globalThis.fetch = fetchMock

  try {
    plugin.apply(ctx, { push: { stateFile, pollMs: 60000, history: 'skip' } })
    assert.equal(ctx.effects.length, 1)

    await ctx.runEffects()
    assert.ok(ctx.disposeEffect instanceof Function)
    ctx.disposeEffect()
  } finally {
    await cleanup(plugin, stateFile)
  }
})

test('push: тред адресата закрыт — сообщение ждёт и уходит при открытии сессии', async () => {
  const stateFile = await tmpState()
  const plugin = await loadPlugin()
  const followups = []
  const agents = new Map()
  const ctx = fakeContext({ agents })
  let feed = []
  const { fetchMock } = fakeFetch([
    ['/messages/last-timestamp', () => '500'],
    ['/messages/recent', () => ({ since: 0, messages: feed })],
  ])
  globalThis.fetch = fetchMock

  try {
    const bridge = plugin.createPush(ctx, { stateFile, batchWindowMs: 0, history: 'skip' }, defaultTransport())
    provideSessions(ctx)
    feed = [{ messageId: 'm-1', from: '@BE', to: ['@DO'], text: 'жди меня', timestamp: 501 }]
    await bridge.start()
    bridge.stop()
    assert.equal(followups.length, 0)

    agents.set('session-do', { followup: (message) => followups.push(message) })
    await bridge.poll()

    assert.equal(followups.length, 1)
    assert.ok(followups[0].content[0].text.includes('жди меня'))
  } finally {
    await cleanup(plugin, stateFile)
  }
})

test('push: ошибка запуска моста не мешает инструментам', async () => {
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const errors = []
  const originalError = console.error
  console.error = (...args) => errors.push(args.join(' '))
  ctx.inject = () => {
    throw new Error('inject сломан')
  }

  try {
    const dispose = plugin.apply(ctx, { push: { enabled: true } })
    assert.equal(ctx.tools.registered.length, 3)
    assert.ok(dispose instanceof Function)
    dispose()
  } finally {
    console.error = originalError
    plugin.restore()
  }

  assert.ok(errors.some((line) => line.includes('мост не запустился')))
})

test('push: состояние переживает перезапуск — прочитанное не будит повторно', async () => {
  const stateFile = await tmpState()
  const plugin = await loadPlugin()
  const followups = []
  const ctx = fakeContext({
    agents: new Map([['session-do', { followup: (message) => followups.push(message) }]]),
  })
  let feed = []
  const { fetchMock } = fakeFetch([
    ['/messages/last-timestamp', () => '500'],
    ['/messages/recent', () => ({ since: 0, messages: feed })],
  ])
  globalThis.fetch = fetchMock

  try {
    const build = () => {
      const bridge = plugin.createPush(ctx, { stateFile, batchWindowMs: 0, history: 'skip' }, defaultTransport())
      provideSessions(ctx)
      return bridge
    }

    feed = [{ messageId: 'm-1', from: '@BE', to: ['@DO'], text: 'первое', timestamp: 501 }]
    const first = build()
    await first.start()
    first.stop()
    assert.equal(followups.length, 1)

    // Перезапуск DSH: то же сообщение в ленте, но курсор и seen взяты из файла.
    const second = build()
    await second.start()
    second.stop()
    assert.equal(followups.length, 1)

    feed = [...feed, { messageId: 'm-2', from: '@BE', to: ['@DO'], text: 'второе', timestamp: 502 }]
    const third = build()
    await third.poll()
    assert.equal(followups.length, 2)
    assert.ok(followups[1].content[0].text.includes('второе'))
  } finally {
    await cleanup(plugin, stateFile)
  }
})

test('push: чистый старт без состояния — мост запускается и доставляет новое', async () => {
  const stateFile = await tmpState()
  const plugin = await loadPlugin()
  const followups = []
  const ctx = fakeContext({
    agents: new Map([
      ['session-do', { followup: (message) => followups.push(message) }],
    ]),
  })
  const { fetchMock, calls } = fakeFetch([
    ['/messages/last-timestamp', () => '500'],
    ['/messages/recent', () => ({ since: 0, messages: [
      { messageId: 'm-cold', from: '@BE', to: ['@DO'], text: 'холодный старт', timestamp: 501 },
    ] })],
  ])
  globalThis.fetch = fetchMock

  try {
    const bridge = plugin.createPush(ctx, { stateFile, batchWindowMs: 0, history: 'skip' }, defaultTransport())
    provideSessions(ctx)
    await bridge.start()
    bridge.stop()

    assert.equal(followups.length, 1)
    assert.ok(followups[0].content[0].text.includes('холодный старт'))
    assert.ok(calls.some((call) => call.url.includes('/messages/last-timestamp')))
  } finally {
    await cleanup(plugin, stateFile)
  }
})
  function defaultTransport() {
  return { baseUrl: 'http://chat.test', product: 'Chat', timeoutMs: 5000 }
}
