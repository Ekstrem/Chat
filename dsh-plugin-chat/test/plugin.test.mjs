import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';

/** Поддельный контекст DSH: ровно те сервисы, которые просит плагин. */
function fakeContext({ agents = new Map(), logger } = {}) {
  const ctx = {
    tools: { registered: [] },
    agents: {
      get: (id) => agents.get(id),
      list: () => [...agents.values()],
    },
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
  const agents = [];
  const rememberAgent = (init) => {
    const body = JSON.parse(init?.body ?? '{}');
    const entry = {
      role: body.role, product: body.product, session: body.sessionId,
      sessionId: body.sessionId, registered: true, registeredAt: Date.now(),
    };
    const index = agents.findIndex((item) => item.role === entry.role && item.product === entry.product);
    if (index >= 0) agents[index] = entry;
    else agents.push(entry);
  };
  const fetchMock = async (url, init = {}) => {
    if (url.includes('/agents/register')) rememberAgent(init);
    calls.push({ url, method: init.method ?? 'GET', body: init.body ? JSON.parse(init.body) : undefined, headers: init.headers ?? {} });
    for (const [pattern, handler] of routes) {
      if (url.includes(pattern)) {
        const result = await handler(init);
        if (result instanceof Error) throw result;
        return typeof result === 'string'
          ? new Response(result, { status: 200 })
          : new Response(JSON.stringify(result), { status: 200 });
      }
    }
    if (url.includes('/agents/register')) {
      const body = JSON.parse(init.body ?? '{}');
      const entry = {
        role: body.role, product: body.product, session: body.sessionId,
        sessionId: body.sessionId, registered: true, registeredAt: Date.now(),
      };
      const index = agents.findIndex((item) => item.role === entry.role && item.product === entry.product);
      if (index >= 0) agents[index] = entry;
      else agents.push(entry);
      return new Response(JSON.stringify({ success: true, agentId: '00000000-0000-0000-0000-000000000001' }), { status: 200 })
    }
    if (url.includes('/agents/deregister')) {
      const body = JSON.parse(init.body ?? '{}');
      const index = agents.findIndex((item) => item.role === body.role && item.product === body.product);
      if (index >= 0) agents.splice(index, 1);
      return new Response(JSON.stringify({ success: true }), { status: 200 })
    }
    if (url.includes('/agents/current-session')) {
      const parsed = new URL(url);
      const entry = agents.find((item) => item.product === parsed.searchParams.get('product') && item.role === parsed.searchParams.get('role'));
      return entry
        ? new Response(JSON.stringify(entry), { status: 200 })
        : new Response('not found', { status: 404 });
    }
    if (url.includes('/agents')) {
      const product = new URL(url).searchParams.get('product');
      return new Response(JSON.stringify(agents.filter((item) => !product || item.product === product)), { status: 200 })
    }
    if (url.includes('/messages/read-cursor')) {
      return new Response(JSON.stringify({ product: 'Chat', role: '@DO', lastReadAt: null }), { status: 200 })
    }
    return new Response(`not found: ${url}`, { status: 404 });
  };
  return { fetchMock, calls };
}

/** Управляемый SSE-поток для S1–S3: сервер шлёт чанки через send. */
function sseStream() {
  let controller;
  const stream = new ReadableStream({ start(c) { controller = c } });
  return {
    response: new Response(stream, { status: 200, headers: { 'Content-Type': 'text/event-stream' } }),
    send(text) { controller.enqueue(new TextEncoder().encode(text)) },
    close() { controller.close() },
  };
}

const pluginUrl = new URL('../index.js', import.meta.url).href;
async function loadPlugin() {
  const previous = globalThis.fetch;
  const loaded = await import(pluginUrl);
  // Изоляция диагностики: плагин пишет diag жизненного цикла в файл, а тесты вызывают
  // apply() десятки раз с тестовыми сессиями. Без изоляции они замусоривают РЕАЛЬНЫЙ
  // ~/.dsh/chat-push-diag.log, и прод-снимкам нельзя верить (дефект 07.12).
  const diagDir = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-push-diag-'))
  const realApply = loaded.apply
  return {
    ...loaded,
    apply: (ctx, config = {}) => realApply(ctx, {
      ...config,
      push: {
        ...(config.push ?? {}),
        diagFile: path.join(diagDir, 'diag.log'),
        // SSE по умолчанию выключен в тестах: иначе фоновые reconnect-циклы
        // переживают тест и мешают следующим. S1–S3 включают явно.
        sse: { ...(config.push?.sse ?? {}), enabled: config.push?.sse?.enabled === true },
      },
    }),
    restore: () => {
      globalThis.fetch = previous;
    },
    diagDir,
  }
}

async function tmpState() {
  return path.join(await fs.mkdtemp(path.join(os.tmpdir(), 'chat-push-')), 'state.json');
}

async function cleanup(plugin, stateFile) {
  plugin.restore()
  if (plugin.diagDir) await fs.rm(plugin.diagDir, { recursive: true, force: true })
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
    ['chat_send', 'chat_inbox', 'chat_recent', 'chat_register', 'chat_grant_access', 'chat_revoke_access', 'chat_roles'],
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
    const result = await recent.execute({ limit: 2, product: 'Chat', role: '@AR' })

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

test('chat_send retry после EPERM переиспользует тот же CorrelationToken', async () => {
  const registrationFile = await tmpState()
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const calls = []
  globalThis.fetch = async (url, init) => {
    const body = JSON.parse(init.body)
    calls.push({ url, body })
    if (calls.length === 1) {
      throw Object.assign(new TypeError('fetch failed'), { cause: { code: 'EPERM' } })
    }
    return new Response(JSON.stringify({ success: true, messageId: 'm-committed' }), { status: 200 })
  }

  try {
    plugin.apply(ctx, { product: 'Chat', registrationFile, push: { enabled: false } })
    const send = ctx.tools.registered.find((tool) => tool.name === 'chat_send')
    const result = await send.execute({ role: '@BE', to: '@DO', text: 'retry once', product: 'Chat' })

    assert.equal(result.sent, true)
    assert.equal(result.messageId, 'm-committed')
    assert.equal(calls.length, 2)
    assert.ok(calls[0].body.correlationToken)
    assert.equal(calls[0].body.correlationToken, calls[1].body.correlationToken)
  } finally {
    await cleanup(plugin, registrationFile)
  }
})

test('JWT config.tokens выбирается по role для send/inbox/recent/register', async () => {
  const registrationFile = await tmpState()
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const { fetchMock, calls } = fakeFetch([
    ['/messages/send', () => ({ success: true, messageId: 'm-token' })],
    ['/messages/inbox', () => ({ messages: [] })],
    ['/messages/search', () => []],
    ['/agents/register', () => ({ success: true, agentId: '00000000-0000-0000-0000-000000000001' })],
  ])
  globalThis.fetch = fetchMock

  try {
    plugin.apply(ctx, {
      product: 'Chat',
      token: 'fallback-jwt',
      tokens: { '@BE': 'be-jwt', '@AR': 'ar-jwt' },
      registrationFile,
      push: { enabled: false },
    })
    const tools = Object.fromEntries(ctx.tools.registered.map((tool) => [tool.name, tool]))
    await tools.chat_send.execute({ role: '@BE', to: '@AR', text: 'one', product: 'Chat' })
    await tools.chat_inbox.execute({ role: '@AR', product: 'Chat' })
    await tools.chat_recent.execute({ role: '@BE', product: 'Chat', limit: 2 })
    await tools.chat_register.execute({ role: '@AR', product: 'Chat', session: 'session-ar' })
    await tools.chat_send.execute({ role: '@OTHER', to: '@AR', text: 'fallback', product: 'Chat' })

    assert.equal(calls[0].headers.Authorization, 'Bearer be-jwt')
    assert.equal(calls[1].headers.Authorization, 'Bearer ar-jwt')
    assert.equal(calls[2].headers.Authorization, 'Bearer be-jwt')
    assert.equal(calls[3].headers.Authorization, 'Bearer ar-jwt')
    assert.equal(calls[4].headers.Authorization, 'Bearer fallback-jwt')
  } finally {
    await cleanup(plugin, registrationFile)
  }
})

test('JWT tokensFile читается по role без секретов в git', async () => {
  const registrationFile = await tmpState()
  const tokensFile = path.join(path.dirname(registrationFile), 'agent-tokens.json')
  await fs.writeFile(tokensFile, JSON.stringify({ '@BE': 'be-file-jwt', '@AR': 'ar-file-jwt' }))
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const { fetchMock, calls } = fakeFetch([
    ['/messages/send', () => ({ success: true, messageId: 'm-file-token' })],
    ['/messages/inbox', () => ({ messages: [] })],
    ['/messages/search', () => []],
    ['/agents/register', () => ({ success: true, agentId: '00000000-0000-0000-0000-000000000001' })],
  ])
  globalThis.fetch = fetchMock

  try {
    plugin.apply(ctx, {
      product: 'Chat', token: 'fallback-jwt', tokensFile, registrationFile, push: { enabled: false },
    })
    const tools = Object.fromEntries(ctx.tools.registered.map((tool) => [tool.name, tool]))
    await tools.chat_send.execute({ role: '@BE', to: '@AR', text: 'file one', product: 'Chat' })
    await tools.chat_inbox.execute({ role: '@AR', product: 'Chat' })
    await tools.chat_recent.execute({ role: '@BE', product: 'Chat', limit: 2 })
    await tools.chat_register.execute({ role: '@AR', product: 'Chat', session: 'session-ar' })
    await tools.chat_send.execute({ role: '@OTHER', to: '@AR', text: 'file fallback', product: 'Chat' })

    assert.equal(calls[0].headers.Authorization, 'Bearer be-file-jwt')
    assert.equal(calls[1].headers.Authorization, 'Bearer ar-file-jwt')
    assert.equal(calls[2].headers.Authorization, 'Bearer be-file-jwt')
    assert.equal(calls[3].headers.Authorization, 'Bearer ar-file-jwt')
    assert.equal(calls[4].headers.Authorization, 'Bearer fallback-jwt')
  } finally {
    await cleanup(plugin, registrationFile)
  }
})

test('JWT выбор по role@product и fallback на role (T4/T5)', async () => {
  const registrationFile = await tmpState()
  const tokensFile = path.join(path.dirname(registrationFile), 'agent-tokens.json')
  await fs.writeFile(tokensFile, JSON.stringify({
    '@BE': 'legacy-be', '@BE@Chat': 'be-chat', '@BE@XDiary': 'be-xdiary', '@AR': 'legacy-ar',
  }))
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const { fetchMock, calls } = fakeFetch([
    ['/messages/send', () => ({ success: true, messageId: 'm-product-token' })],
  ])
  globalThis.fetch = fetchMock
  try {
    plugin.apply(ctx, { product: 'Chat', tokensFile, registrationFile, push: { enabled: false } })
    const tools = Object.fromEntries(ctx.tools.registered.map((tool) => [tool.name, tool]))
    await tools.chat_send.execute({ role: '@BE', to: '@AR', text: 'chat', product: 'Chat' })
    await tools.chat_send.execute({ role: '@BE', to: '@AR', text: 'xdiary', product: 'XDiary' })
    await tools.chat_send.execute({ role: '@AR', to: '@BE', text: 'fallback', product: 'XDiary' })
    assert.equal(calls[0].headers.Authorization, 'Bearer be-chat')
    assert.equal(calls[1].headers.Authorization, 'Bearer be-xdiary')
    assert.equal(calls[2].headers.Authorization, 'Bearer legacy-ar')
  } finally {
    await cleanup(plugin, registrationFile)
  }
})

test('chat_recent берёт role текущей регистрации и не шлёт пустой Authorization', async () => {
  const registrationFile = await tmpState()
  const tokensFile = path.join(path.dirname(registrationFile), 'agent-tokens.json')
  await fs.writeFile(tokensFile, JSON.stringify({ '@BE@Chat': 'be-chat' }))
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const previousSession = process.env.DSH_SESSION_ID
  globalThis.exec = undefined
  delete process.env.DSH_SESSION_ID
  const { fetchMock, calls } = fakeFetch([
    ['/agents', () => [{ role: '@BE', product: 'Chat', session: 'Chat | BackEnd', sessionId: 'session-current', registered: true, registeredAt: 1 }]],
    ['/messages/search', () => []],
  ])
  globalThis.fetch = fetchMock
  try {
    plugin.apply(ctx, { product: 'Chat', tokensFile, registrationFile, push: { enabled: false } })
    // exec — второй параметр execute, как в chat_send/chat_inbox (не глобал).
    const exec = { agent: { session: { id: 'session-current' } } }
    const tools = Object.fromEntries(ctx.tools.registered.map((tool) => [tool.name, tool]))
    await tools.chat_recent.execute({ product: 'Chat' }, exec)
    const searchCalls = calls.filter((call) => call.url.includes('/messages/search'))
    assert.equal(searchCalls[0].headers.Authorization, 'Bearer be-chat')
    await tools.chat_recent.execute({ product: 'Chat', role: '@AR' }, exec)
    const secondSearchCalls = calls.filter((call) => call.url.includes('/messages/search'))
    assert.equal('Authorization' in secondSearchCalls[1].headers, false)
  } finally {
    if (previousSession === undefined) delete process.env.DSH_SESSION_ID
    else process.env.DSH_SESSION_ID = previousSession
    await cleanup(plugin, registrationFile)
  }
})

test('новая сессия: chat_register → chat_recent без exec и args.role', async () => {
  const registrationFile = await tmpState()
  const tokensFile = path.join(path.dirname(registrationFile), 'agent-tokens.json')
  await fs.writeFile(tokensFile, JSON.stringify({ '@BE@Chat': 'be-chat' }))
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const previousExec = globalThis.exec
  const previousSession = process.env.DSH_SESSION_ID
  const previousAgent = process.env.DSH_AGENT_SESSION_ID
  globalThis.exec = undefined
  delete process.env.DSH_SESSION_ID
  delete process.env.DSH_AGENT_SESSION_ID
  const { fetchMock, calls } = fakeFetch([
    ['/agents/register', () => ({ success: true, agentId: '00000000-0000-0000-0000-000000000001' })],
    ['/messages/search', () => []],
  ])
  globalThis.fetch = fetchMock
  try {
    plugin.apply(ctx, { product: 'Chat', tokensFile, registrationFile, push: { enabled: false } })
    const tools = Object.fromEntries(ctx.tools.registered.map((tool) => [tool.name, tool]))
    await tools.chat_register.execute({ role: '@BE', product: 'Chat', session: 'Chat | BackEnd' })
    await tools.chat_recent.execute({ product: 'Chat' })
    const searchCall = calls.find((call) => call.url.includes('/messages/search'))
    assert.equal(searchCall.headers.Authorization, 'Bearer be-chat')
  } finally {
    globalThis.exec = previousExec
    if (previousSession === undefined) delete process.env.DSH_SESSION_ID
    else process.env.DSH_SESSION_ID = previousSession
    if (previousAgent === undefined) delete process.env.DSH_AGENT_SESSION_ID
    else process.env.DSH_AGENT_SESSION_ID = previousAgent
    await cleanup(plugin, registrationFile)
  }
})

test('chat_grant_access/chat_revoke_access вызывают Access API с LM role@product', async () => {
  const registrationFile = await tmpState()
  const tokensFile = path.join(path.dirname(registrationFile), 'agent-tokens.json')
  await fs.writeFile(tokensFile, JSON.stringify({ '@LM@Chat': 'lm-chat-jwt' }))
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const { fetchMock, calls } = fakeFetch([
    ['/access/read/grant', () => ({ success: true, reasons: [] })],
    ['/access/write/revoke', () => ({ success: true, reasons: [] })],
    ['/access/write/grant', () => ({ success: true, reasons: [] })],
  ])
  globalThis.fetch = fetchMock
  try {
    plugin.apply(ctx, { product: 'Chat', tokensFile, registrationFile, push: { enabled: false } })
    const tools = Object.fromEntries(ctx.tools.registered.map((tool) => [tool.name, tool]))
    const expiresAt = Date.now() + 3600000
    await tools.chat_grant_access.execute({
      kind: 'read', subject: '@AR@Chat', target: 'XDiary', expiresAt, product: 'Chat', role: '@LM',
    })
    await tools.chat_revoke_access.execute({
      kind: 'write', subject: '@AR@Chat', target: '@BE@XDiary', product: 'Chat', role: '@LM',
    })
    assert.equal(calls[0].headers.Authorization, 'Bearer lm-chat-jwt')
    assert.equal(calls[0].body.subjectProduct, 'Chat')
    assert.equal(calls[0].body.subjectRole, '@AR')
    assert.equal(calls[0].body.expiresAt, expiresAt)
    assert.equal(calls[1].headers.Authorization, 'Bearer lm-chat-jwt')
    assert.equal('expiresAt' in calls[1].body, false)
    await tools.chat_grant_access.execute({
      kind: 'write', subject: '@AR@Chat', target: 'XDiary', expiresAt, product: 'Chat', role: '@LM',
      throttle: { maxPerHour: 10, maxPerWindow: 5, windowMs: 60000, escalationRole: '@LM' },
    })
    assert.equal(calls[2].body.throttle.escalationRole, '@LM')
    assert.equal('throttle' in calls[0].body, false)
    await assert.rejects(() => tools.chat_grant_access.execute({
      kind: 'write', subject: '@AR@Chat', target: 'XDiary', expiresAt, product: 'Chat', role: '@LM',
      throttle: { maxPerHour: 10, maxPerWindow: 5, windowMs: 60000 },
    }), /throttle/)
    await assert.rejects(() => tools.chat_grant_access.execute({
      kind: 'read', subject: '@AR@Chat', target: 'XDiary', expiresAt: 0, product: 'Chat', role: '@LM',
    }), /expiresAt/)
    assert.equal(calls.length, 3)
  } finally {
    await cleanup(plugin, registrationFile)
  }
})

test('неактивный тред: мост стартует без активации контекста агента (рестарт DSH, закрытый тред)', async () => {
  // P0 07.12, причина по AR 8e2808c1: push.start() жил внутри agent.ctx.effect, а эффект
  // исполняется только при АКТИВАЦИИ сессии. После рестарта DSH мост поднимался лишь у
  // открытого в GUI треда, остальные молчали без ошибки. Здесь effect НЕ исполняется вовсе.
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-inactive-'))
  const plugin = await loadPlugin()
  const agents = new Map([['session-closed', {
    session: { id: 'session-closed' },
    followup: () => {},
    // Контекст НЕ активирован: зарегистрированный эффект не исполняется (как у закрытого треда).
    ctx: { effect: () => { /* never runs the setup */ return () => {} } },
  }]])
  const ctx = fakeContext({ agents })
  const { fetchMock, calls } = fakeFetch([['/messages/recent', () => ({ since: 0, messages: [] })]])
  globalThis.fetch = fetchMock
  const previous = process.env.DSH_SESSION_ID
  delete process.env.DSH_SESSION_ID
  delete process.env.DSH_AGENT_SESSION_ID
  const unregister = plugin.apply(ctx, {
    sessionId: undefined, role: '@DO', product: 'Chat', batchWindowMs: 0,
    push: { enabled: true, stateDirectory: directory, pollMs: 20, role: '@DO', product: 'Chat', batchWindowMs: 0 },
  })
  try {
    for (let i = 0; i < 150; i += 1) {
      const polled = (await fs.readdir(directory)).filter((name) => name.endsWith('.heartbeat.json'))
      if (polled.length >= 1) break
      await new Promise((r) => setTimeout(r, 20))
    }
    const heartbeats = (await fs.readdir(directory)).filter((name) => name.endsWith('.heartbeat.json'))
    assert.equal(heartbeats.length, 1, 'мост неактивного треда обязан опрашивать ленту')
    assert.ok(calls.some((call) => call.url.includes('/messages/recent')))
  } finally {
    unregister?.()
    if (previous === undefined) delete process.env.DSH_SESSION_ID
    else process.env.DSH_SESSION_ID = previous
    plugin.restore()
    await fs.rm(directory, { recursive: true, force: true })
  }
})

test('холодный старт: ctx.agents.list() пуст — мосты поднимаются из серверного списка', async () => {
  // DO 86d556ad / §4.5 п.4: cold reconcile all attempts agents=0. Серверный список —
  // источник привязок; локального registration-файла больше нет.
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-cold-registry-'))
  const plugin = await loadPlugin()
  const ctx = fakeContext({ agents: new Map() })
  const { fetchMock, calls } = fakeFetch([
    ['/agents', () => [
      { role: '@LM', product: 'Chat', session: 'Chat | LoopMaster', sessionId: 'session-lm', registered: true, registeredAt: 1 },
      { role: '@BE', product: 'Chat', session: 'Chat | BackEnd', sessionId: 'session-be', registered: true, registeredAt: 2 },
    ]],
    ['/messages/recent', () => ({ since: 0, messages: [] })],
  ])
  globalThis.fetch = fetchMock
  const previous = process.env.DSH_SESSION_ID
  delete process.env.DSH_SESSION_ID
  delete process.env.DSH_AGENT_SESSION_ID
  const unregister = plugin.apply(ctx, {
    product: 'Chat', push: { enabled: true, stateDirectory: directory, pollMs: 20 },
  })
  try {
    for (let i = 0; i < 150; i += 1) {
      const files = (await fs.readdir(directory)).filter((name) => name.endsWith('.heartbeat.json'))
      if (files.length >= 2) break
      await new Promise((r) => setTimeout(r, 20))
    }
    const heartbeats = (await fs.readdir(directory)).filter((name) => name.endsWith('.heartbeat.json'))
    assert.equal(heartbeats.length, 2, 'каждая запись реестра должна получить heartbeat без живого агента')
    assert.ok(calls.some((call) => call.url.includes('/messages/read-cursor')))
  } finally {
    unregister?.()
    if (previous === undefined) delete process.env.DSH_SESSION_ID
    else process.env.DSH_SESSION_ID = previous
    plugin.restore()
    await fs.rm(directory, { recursive: true, force: true })
  }
})

test('серверный мост не забирается agent/created: закрытие треда не останавливает heartbeat', async () => {
  // AR 4b04e798: мост живёт на plugin ctx, а не на активации треда. Это не leak:
  // heartbeat неактивной сессии — обязанность §4.5, а не запуск владельца агента.
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-registry-owner-'))
  const plugin = await loadPlugin()
  const agents = new Map()
  const ctx = fakeContext({ agents })
  const { fetchMock } = fakeFetch([
    ['/agents', () => [{ role: '@LM', product: 'Chat', session: 'Chat | LoopMaster', sessionId: 'session-late', registered: true, registeredAt: 1 }]],
    ['/messages/recent', () => ({ since: 0, messages: [] })],
  ])
  globalThis.fetch = fetchMock
  const unregister = plugin.apply(ctx, {
    product: 'Chat', push: { enabled: true, stateDirectory: directory, pollMs: 20 },
  })
  const heartbeat = path.join(directory, 'session-late.heartbeat.json')
  try {
    for (let i = 0; i < 100 && !(await fs.stat(heartbeat).catch(() => null)); i += 1) {
      await new Promise((r) => setTimeout(r, 20))
    }
    const first = JSON.parse(await fs.readFile(heartbeat, 'utf8')).at
    // Агент появился позже: его cleanup не должен гасить реестровый мост.
    agents.set('session-late', {
      session: { id: 'session-late' }, followup: () => {},
      ctx: { effect: (setup) => { ctx.effects.push(setup) } },
    })
    const effectsBefore = ctx.effects.length
    await new Promise((r) => setTimeout(r, 50))
    // Мост уже принадлежит plugin ctx; новый агент не добавляет cleanup и не забирает его.
    assert.equal(ctx.effects.length, effectsBefore)
    for (let i = 0; i < 100; i += 1) {
      await new Promise((r) => setTimeout(r, 20))
      const current = JSON.parse(await fs.readFile(heartbeat, 'utf8')).at
      if (current > first) {
        assert.ok(current > first)
        return
      }
    }
    assert.fail('heartbeat остановился после dispose агента')
  } finally {
    unregister?.()
    plugin.restore()
    await fs.rm(directory, { recursive: true, force: true })
  }
})

test('холодный старт: list() отдаёт 1 агента, остальные появляются позже — добирает до стабилизации', async () => {
  // Снимок DO 66307dfc: на apply list()=1 из 16 (только тронутый в GUI тред). Прежний
  // reconcile выходил при bridges >= liveAgents, т.е. после ПЕРВОГО подняты 1 и выход —
  // остальные 15 не поднимались никогда без ручного reload (отказ 20:31→22:53).
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-cold-partial-'))
  const plugin = await loadPlugin()
  const sessions = ['session-a', 'session-b', 'session-c']
  const agents = new Map()
  agents.set('session-a', { session: { id: 'session-a' }, followup: () => {}, ctx: { effect: () => () => {} } })
  const ctx = fakeContext({ agents })
  const { fetchMock } = fakeFetch([['/messages/recent', () => ({ since: 0, messages: [] })]])
  globalThis.fetch = fetchMock
  const previous = process.env.DSH_SESSION_ID
  delete process.env.DSH_SESSION_ID
  delete process.env.DSH_AGENT_SESSION_ID
  const unregister = plugin.apply(ctx, {
    sessionId: undefined, role: '@DO', product: 'Chat', batchWindowMs: 0,
    push: { enabled: true, stateDirectory: directory, pollMs: 20, role: '@DO', product: 'Chat', batchWindowMs: 0 },
  })
  try {
    // Сначала в списке 1; остальные DSH восстанавливает заметно позже холодного apply.
    await new Promise((r) => setTimeout(r, 300))
    for (const id of sessions.slice(1)) {
      agents.set(id, { session: { id }, followup: () => {}, ctx: { effect: () => () => {} } })
    }
    for (let i = 0; i < 200; i += 1) {
      const polled = (await fs.readdir(directory)).filter((name) => name.endsWith('.heartbeat.json'))
      if (polled.length >= sessions.length) break
      await new Promise((r) => setTimeout(r, 20))
    }
    const heartbeats = (await fs.readdir(directory)).filter((name) => name.endsWith('.heartbeat.json'))
    assert.equal(heartbeats.length, sessions.length, 'поздно восстановленные агенты тоже должны получить мост')
  } finally {
    unregister?.()
    if (previous === undefined) delete process.env.DSH_SESSION_ID
    else process.env.DSH_SESSION_ID = previous
    plugin.restore()
    await fs.rm(directory, { recursive: true, force: true })
  }
})

test('рестарт DSH: в списке много агентов — мосты поднимаются у ВСЕХ, а не у первого', async () => {
  // P0 07.12: ранняя версия reconcile выходила после первого моста (bridges.size > 0)
  // и оставляла остальные 15 сессий без доставки. diag показал agents=16 на attempt=0.
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-restart-many-'))
  const plugin = await loadPlugin()
  const sessions = ['session-a', 'session-b', 'session-c', 'session-d']
  const agents = new Map(sessions.map((id) => [id, {
    session: { id }, followup: () => {}, ctx: { effect: (setup) => { const off = setup(); return () => off?.() } },
  }]))
  const ctx = fakeContext({ agents })
  const { fetchMock, calls } = fakeFetch([['/messages/recent', () => ({ since: 0, messages: [] })]])
  globalThis.fetch = fetchMock
  const previous = process.env.DSH_SESSION_ID
  delete process.env.DSH_SESSION_ID
  delete process.env.DSH_AGENT_SESSION_ID
  const unregister = plugin.apply(ctx, {
    sessionId: undefined, role: '@DO', product: 'Chat', batchWindowMs: 0,
    // createPush берёт stateDirectory из config.push — иначе heartbeat уйдёт в реальный ~/.dsh/chat-loop.
    push: { enabled: true, stateDirectory: directory, pollMs: 20, role: '@DO', product: 'Chat', batchWindowMs: 0 },
  })
  try {
    for (let i = 0; i < 150; i += 1) {
      const polled = (await fs.readdir(directory)).filter((name) => name.endsWith('.heartbeat.json'))
      if (polled.length >= sessions.length) break
      await new Promise((r) => setTimeout(r, 20))
    }
    const heartbeats = (await fs.readdir(directory)).filter((name) => name.endsWith('.heartbeat.json'))
    assert.equal(heartbeats.length, sessions.length, 'каждая сессия должна получить свой мост')
    assert.ok(calls.length >= sessions.length)
  } finally {
    unregister?.()
    if (previous === undefined) delete process.env.DSH_SESSION_ID
    else process.env.DSH_SESSION_ID = previous
    plugin.restore()
    await fs.rm(directory, { recursive: true, force: true })
  }
})

test('рестарт DSH: агенты появляются после apply — мосты поднимаются, а не теряются', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-restart-'))
  const plugin = await loadPlugin()
  // На момент apply (сразу после рестарта DSH) список агентов пуст.
  const agents = new Map()
  const ctx = fakeContext({ agents })
  const { fetchMock, calls } = fakeFetch([['/messages/recent', () => ({ since: 0, messages: [] })]])
  globalThis.fetch = fetchMock
  const previous = process.env.DSH_SESSION_ID
  delete process.env.DSH_SESSION_ID
  delete process.env.DSH_AGENT_SESSION_ID
  const unregister = plugin.apply(ctx, {
    sessionId: undefined, stateDirectory: directory, role: '@DO', product: 'Chat', batchWindowMs: 0, pollMs: 20,
  })
  try {
    assert.equal(calls.length, 0, 'на старте без агентов мост не должен ничего опрашивать')
    // DSH восстанавливает сессии позже — агент появляется уже после apply.
    agents.set('session-do', { session: { id: 'session-do' }, followup: () => {}, ctx: { effect: (setup) => { const off = setup(); return () => off?.() } } })
    for (let i = 0; i < 100 && !calls.some((c) => c.url.includes('/messages/recent')); i += 1) {
      await new Promise((r) => setTimeout(r, 20))
    }
    assert.ok(calls.some((call) => call.url.includes('/messages/recent')), 'мост должен подняться после появления агента')
  } finally {
    unregister?.()
    if (previous === undefined) delete process.env.DSH_SESSION_ID
    else process.env.DSH_SESSION_ID = previous
    plugin.restore()
    await fs.rm(directory, { recursive: true, force: true })
  }
})

test('таймер-пробуждение: chat_recent находит роль по exec.agent.session.id через сервер', async () => {
  const registrationFile = await tmpState()
  const tokensFile = path.join(path.dirname(registrationFile), 'agent-tokens.json')
  await fs.writeFile(tokensFile, JSON.stringify({ '@LM@Chat': 'lm-chat' }))
  // Роль зарегистрирована ранее на сервере; новый plugin-контекст не имеет локального Map.
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const previous = process.env.DSH_SESSION_ID
  delete process.env.DSH_SESSION_ID
  delete process.env.DSH_AGENT_SESSION_ID
  const { fetchMock, calls } = fakeFetch([
    ['/agents', () => [
      { role: '@LM', product: 'Chat', session: 'Chat | LoopMaster', sessionId: 'session-lm', registered: true, registeredAt: 1 },
      { role: '@BE', product: 'Chat', session: 'Chat | BackEnd', sessionId: 'session-be', registered: true, registeredAt: 2 },
    ]],
    ['/messages/search', () => []],
  ])
  globalThis.fetch = fetchMock
  try {
    // Новый plugin-контекст (пробуждение по расписанию): Map processRoles пуст.
    plugin.apply(ctx, { product: 'Chat', tokensFile, registrationFile, push: { enabled: false } })
    const tools = Object.fromEntries(ctx.tools.registered.map((tool) => [tool.name, tool]))
    const woken = { agent: { session: { id: 'session-lm' } } }
    await tools.chat_recent.execute({ product: 'Chat' }, woken)
    const searchCalls = calls.filter((call) => call.url.includes('/messages/search'))
    assert.equal(searchCalls[0].headers.Authorization, 'Bearer lm-chat')
    // Другая сессия того же product — своя роль, не первая попавшаяся.
    await tools.chat_recent.execute({ product: 'Chat' }, { agent: { session: { id: 'session-be' } } })
    const secondSearchCalls = calls.filter((call) => call.url.includes('/messages/search'))
    assert.equal('Authorization' in secondSearchCalls[1].headers, false)
    // Без sessionId роль не угадывается по product.
    await assert.rejects(() => tools.chat_recent.execute({ product: 'Chat' }, {}), /укажите role/)
  } finally {
    if (previous === undefined) delete process.env.DSH_SESSION_ID
    else process.env.DSH_SESSION_ID = previous
    await cleanup(plugin, registrationFile)
  }
})

test('MCP read tools требуют явный product', async () => {
  const registrationFile = await tmpState()
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const { fetchMock, calls } = fakeFetch([
    ['/messages/inbox', () => ({ messages: [] })],
    ['/messages/search', () => []],
  ])
  globalThis.fetch = fetchMock

  try {
    plugin.apply(ctx, { product: 'Chat', registrationFile, push: { enabled: false } })
    const inbox = ctx.tools.registered.find((tool) => tool.name === 'chat_inbox')
    const recent = ctx.tools.registered.find((tool) => tool.name === 'chat_recent')
    const send = ctx.tools.registered.find((tool) => tool.name === 'chat_send')

    await inbox.execute({ role: '@BE', product: 'Chat' })
    await recent.execute({ limit: 3, product: 'Chat', role: '@BE' })
    await inbox.execute({ role: '@BE', product: 'XDiary' })
    await recent.execute({ limit: 4, product: 'XDiary', role: '@BE' })

    assert.ok(calls.some((call) => call.url.includes('/messages/inbox?role=%40BE&product=Chat')))
    assert.ok(calls.some((call) => call.url.includes('/messages/search?limit=3&product=Chat')))
    assert.ok(calls.some((call) => call.url.includes('/messages/inbox?role=%40BE&product=XDiary')))
    assert.ok(calls.some((call) => call.url.includes('/messages/search?limit=4&product=XDiary')))
    await assert.rejects(() => inbox.execute({ role: '@BE' }), /product обязателен/)
    await assert.rejects(() => recent.execute({ limit: 2 }), /product обязателен/)
    await assert.rejects(() => send.execute({ role: '@BE', to: '@DO', text: 'без продукта' }), /product обязателен/)
  } finally {
    await cleanup(plugin, registrationFile)
  }
})

test('chat_register сохраняет биндинги; product обязателен в вызовах', async () => {
  const registrationFile = await tmpState()
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const { fetchMock, calls } = fakeFetch([
    ['/messages/send', () => ({ success: true, messageId: 'm-1' })],
    ['/messages/inbox', () => ({ messages: [] })],
  ])
  globalThis.fetch = fetchMock
  const exec = (id) => ({ agent: { session: { id } } })

  try {
    plugin.apply(ctx, { product: 'Chat', registrationFile, push: { enabled: false } })
    const register = ctx.tools.registered.find((tool) => tool.name === 'chat_register')
    await register.execute(
      { role: '@LM', product: 'XDiary', session: 'XDiary | LoopMaster' },
      exec('session-xdiary'),
    )
    await register.execute(
      { role: '@LM', product: 'Chat', session: 'Chat | LoopMaster' },
      exec('session-chat'),
    )
    const registerCalls = calls.filter((call) => call.url.includes('/agents/register'))
    assert.equal(registerCalls.length, 2)
    await assert.rejects(() => fs.stat(registrationFile), { code: 'ENOENT' })

    // S6 interim: перерегистрация той же сессии обновляет server binding без дубля.
    await register.execute(
      { role: '@LM', product: 'Chat', session: 'Chat | LoopMaster v2' },
      exec('session-chat'),
    )
    assert.equal(calls.filter((call) => call.url.includes('/agents/register')).length, 3)
    assert.equal(registerCalls[0].body.sessionId, 'session-xdiary')
    assert.equal(registerCalls[1].body.sessionId, 'session-chat')

    // Перезапуск плагина: биндинги читаются с сервера, одинаковый @LM не смешивает продукты.
    const restarted = fakeContext()
    plugin.apply(restarted, { product: 'Chat', registrationFile, push: { enabled: false } })
    const inbox = restarted.tools.registered.find((tool) => tool.name === 'chat_inbox')
    const send = restarted.tools.registered.find((tool) => tool.name === 'chat_send')
    await inbox.execute({ role: '@LM', product: 'XDiary' }, exec('session-xdiary'))
    await send.execute({ role: '@LM', to: '@BE', text: 'из Chat', product: 'Chat' }, exec('session-chat'))

    assert.ok(calls.some((call) => call.url.includes('/messages/inbox?role=%40LM&product=XDiary')))
    assert.ok(calls.some((call) => call.body?.product === 'Chat' && call.body?.text === 'из Chat'))
    await assert.rejects(() => inbox.execute({ role: '@LM' }), /product обязателен/)

    const roles = restarted.tools.registered.find((tool) => tool.name === 'chat_roles')
    const all = await roles.execute({})
    const xdiaryOnly = await roles.execute({ product: 'XDiary' })
    assert.ok(all.detail.includes('@LM → Chat'))
    assert.ok(all.detail.includes('@LM → XDiary'))
    assert.ok(xdiaryOnly.detail.includes('@LM → XDiary'))
    assert.ok(!xdiaryOnly.detail.includes('@LM → Chat'))
  } finally {
    await cleanup(plugin, registrationFile)
  }
})

test('chat_inbox подавляет только self-echo текущей сессии, чужая same-tag видит всё', async () => {
  const registrationFile = await tmpState()
  const plugin = await loadPlugin()
  const ctx = fakeContext()
  const { fetchMock } = fakeFetch([
    ['/messages/send', () => ({ success: true, messageId: 'own-1' })],
    ['/messages/inbox', () => ({ messages: [
      { messageId: 'own-1', from: '@LM', product: 'Chat', text: 'своё', timestamp: 100 },
      { messageId: 'other-2', from: '@LM', product: 'Chat', text: 'другой сессии', timestamp: 101 },
      { messageId: 'other-product-3', from: '@LM', product: 'XDiary', text: 'другого проекта', timestamp: 102 },
    ] })],
  ])
  globalThis.fetch = fetchMock
  const exec = (id) => ({ agent: { session: { id } } })

  try {
    plugin.apply(ctx, { product: 'Chat', registrationFile, push: { enabled: false } })
    const register = ctx.tools.registered.find((tool) => tool.name === 'chat_register')
    await register.execute({ role: '@LM', product: 'Chat', session: 'Chat | LoopMaster' }, exec('session-chat'))
    const send = ctx.tools.registered.find((tool) => tool.name === 'chat_send')
    await send.execute({ role: '@LM', to: '@LM', text: 'своё', product: 'Chat' }, exec('session-chat'))
    const inbox = ctx.tools.registered.find((tool) => tool.name === 'chat_inbox')

    const own = await inbox.execute({ role: '@LM', product: 'Chat' }, exec('session-chat'))
    assert.ok(!own.detail.includes('own-1'))
    assert.ok(own.detail.includes('other-2'))
    assert.ok(own.detail.includes('other-product-3'))

    const otherCtx = fakeContext()
    plugin.apply(otherCtx, { product: 'Chat', registrationFile, push: { enabled: false } })
    const otherInbox = otherCtx.tools.registered.find((tool) => tool.name === 'chat_inbox')
    const other = await otherInbox.execute({ role: '@LM', product: 'Chat' }, exec('session-other'))
    assert.ok(other.detail.includes('own-1'))
  } finally {
    await cleanup(plugin, registrationFile)
  }
})

test('push выключен: за сессиями плагин не обращается', async () => {
  const plugin = await loadPlugin()
  const ctx = fakeContext()

  plugin.apply(ctx, { push: { enabled: false } })
  await ctx.runEffects()

  assert.equal(ctx.effects.length, 1)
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
    assert.ok(calls.some((call) => call.url.includes('/messages/recent') && !call.url.includes('product=')))

    // Сервисная шина: адресату DO пришло сообщение. Сессия найдена по заголовку,
    // архив и чужой тред не задеты.
    feed = [{ messageId: 'm-1', from: '@BE', to: ['@DO'], text: longText, timestamp: 501, product: 'Chat' }]
    await bridge.poll()
    assert.ok(calls.some((call) => call.url.includes('/messages/read-cursor')))
    bridge.stop()

    assert.equal(followups.length, 1)
    assert.equal(followups[0].role, 'user')
    assert.equal(followups[0].source.kind, 'user')
    assert.equal(typeof followups[0].id, 'string')
    assert.ok(followups[0].content[0].text.includes(longText))
    assert.ok(followups[0].content[0].text.includes('messageId m-1'))
    assert.ok(followups[0].content[0].text.includes('от BE'))
    assert.ok(followups[0].content[0].text.includes('product=Chat'))
  } finally {
    await cleanup(plugin, stateFile)
  }
})

test('push: одинаковый тег отправителя и адресата не блокирует доставку', async () => {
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
    const bridge = plugin.createPush(ctx, { stateFile, batchWindowMs: 0, history: 'skip' }, defaultTransport())
    provideSessions(ctx)
    await bridge.start()
    // @LM XDiary → @LM Chat и обычный self-send имеют одинаковый tag: оба доставляются.
    feed = [{ messageId: 'm-same-tag', from: '@DO', to: ['@DO'], text: 'другой сессии того же тега', timestamp: 501 }]
    await bridge.poll()
    bridge.stop()

    assert.equal(followups.length, 1)
    assert.ok(followups[0].content[0].text.includes('другой сессии того же тега'))
  } finally {
    await cleanup(plugin, stateFile)
  }
})

test('R4: новая сессия той же (role, product) заменяет старую без fanout-дубля', async () => {
  const stateFile = await tmpState()
  const registrationFile = path.join(path.dirname(stateFile), 'registrations.json')
  const { RegistrationStore } = await import('./memory-registration.js')
  const registrations = new RegistrationStore({ file: registrationFile, fs })
  await registrations.register({ role: '@LM', product: 'Chat', session: 'Chat', sessionId: 'session-do' })
  await registrations.register({ role: '@LM', product: 'Chat', session: 'Chat second', sessionId: 'other' })
  const plugin = await loadPlugin()
  const calls = []
  const agent = (id) => ({ followup: (message) => calls.push({ id, message }) })
  const ctx = fakeContext({
    agents: new Map([['session-do', agent('session-do')], ['other', agent('other')]]),
  })
  let feed = []
  const { fetchMock } = fakeFetch([
    ['/messages/last-timestamp', () => '500'],
    ['/messages/recent', () => ({ since: 0, messages: feed })],
  ])
  globalThis.fetch = fetchMock

  try {
    const bridge = plugin.createPush(ctx, { stateFile, batchWindowMs: 0, history: 'skip' }, defaultTransport(), registrations)
    provideSessions(ctx)
    await bridge.start()
    feed = [{ messageId: 'm-fanout', from: '@LM', to: ['@LM'], text: 'обеим LM', timestamp: 501, product: 'Chat' }]
    await bridge.poll()
    await bridge.poll()
    bridge.stop()

    // §4.7 R4: (role, product) имеет одну активную сессию; старая не получает дубль.
    assert.deepEqual(calls.map((call) => call.id).sort(), ['other'])
    assert.ok(calls.every((call) => call.message.content[0].text.includes('обеим LM')))
    assert.ok(calls.every((call) => call.message.content[0].text.includes('product=Chat')))
  } finally {
    await cleanup(plugin, stateFile)
  }
})

test('push product filter: Chat не будит XDiary-сессию', async () => {
  const stateFile = await tmpState()
  const registrationFile = path.join(path.dirname(stateFile), 'registrations.json')
  const { RegistrationStore } = await import('./memory-registration.js')
  const registrations = new RegistrationStore({ file: registrationFile, fs })
  await registrations.register({ role: '@DO', product: 'Chat', session: 'Chat', sessionId: 'session-do' })
  await registrations.register({ role: '@DO', product: 'XDiary', session: 'XDiary', sessionId: 'other' })
  const plugin = await loadPlugin()
  const calls = []
  const agent = (id) => ({ followup: (message) => calls.push({ id, message }) })
  const ctx = fakeContext({
    agents: new Map([['session-do', agent('session-do')], ['other', agent('other')]]),
  })
  let feed = []
  const { fetchMock } = fakeFetch([
    ['/messages/last-timestamp', () => '500'],
    ['/messages/recent', () => ({ since: 0, messages: feed })],
  ])
  globalThis.fetch = fetchMock

  try {
    const bridge = plugin.createPush(ctx, { stateFile, batchWindowMs: 0, history: 'skip' }, defaultTransport(), registrations)
    provideSessions(ctx)
    await bridge.start()
    feed = [{ messageId: 'm-chat-only', from: '@BE', to: ['@DO'], text: 'только Chat', timestamp: 501, product: 'Chat' }]
    await bridge.poll()
    await bridge.poll()
    bridge.stop()

    assert.deepEqual(calls.map((call) => call.id), ['session-do'])
    assert.ok(calls[0].message.content[0].text.includes('product=Chat'))
  } finally {
    await cleanup(plugin, stateFile)
  }
})

test('push same-tag: отправителю тихо, чужая сессия получает уведомление', async () => {
  const stateFile = await tmpState()
  const registrationFile = path.join(path.dirname(stateFile), 'registrations.json')
  const { RegistrationStore } = await import('./memory-registration.js')
  const registrations = new RegistrationStore({ file: registrationFile, fs })
  await registrations.register({ role: '@DO', product: 'Chat', session: 'Chat', sessionId: 'session-do' })
  await registrations.register({ role: '@DO', product: 'Chat', session: 'Chat second', sessionId: 'other' })
  await registrations.recordSent('session-do', 'm-own')
  const plugin = await loadPlugin()
  const calls = []
  const agent = (id) => ({ followup: (message) => calls.push({ id, message }) })
  const ctx = fakeContext({
    agents: new Map([['session-do', agent('session-do')], ['other', agent('other')]]),
  })
  let feed = []
  const { fetchMock } = fakeFetch([
    ['/messages/last-timestamp', () => '500'],
    ['/messages/recent', () => ({ since: 0, messages: feed })],
  ])
  globalThis.fetch = fetchMock

  try {
    const bridge = plugin.createPush(ctx, { stateFile, batchWindowMs: 0, history: 'skip' }, defaultTransport(), registrations)
    provideSessions(ctx)
    await bridge.start()
    feed = [{ messageId: 'm-own', from: '@DO', to: ['@DO'], text: 'cross same-tag', timestamp: 501, product: 'Chat' }]
    await bridge.poll()
    await bridge.poll()
    bridge.stop()

    assert.deepEqual(calls.map((call) => call.id), ['other'])
    assert.ok(calls[0].message.content[0].text.includes('cross same-tag'))
  } finally {
    await cleanup(plugin, stateFile)
  }
})

test('push использует sessionId из chat_register для role→session', async () => {
  const stateFile = await tmpState()
  const registrationFile = path.join(path.dirname(stateFile), 'registrations.json')
  const { RegistrationStore } = await import('./memory-registration.js')
  const registrations = new RegistrationStore({ file: registrationFile, fs })
  await registrations.register({ role: '@DO', product: 'Chat', session: 'custom', sessionId: 'session-do' })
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
    const bridge = plugin.createPush(ctx, { stateFile, batchWindowMs: 0, history: 'skip' }, defaultTransport(), registrations)
    provideSessions(ctx, 'Заголовок без совпадений')
    feed = [{ messageId: 'm-registered', from: '@BE', to: ['@DO'], text: 'по регистрации', timestamp: 501, product: 'Chat' }]
    await bridge.start()
    bridge.stop()

    assert.equal(followups.length, 1)
    assert.ok(followups[0].content[0].text.includes('по регистрации'))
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

test('apply: живой agent получает мост немедленно; сессии появляются позже — доставка на следующем poll', async () => {
  // Порядок прод-старта: мост стартует сразу (не в эффекте контекста), а sessionPersistence
  // поднимается позже. Первый poll — пустой (2bdd04f), доставка уходит на следующем.
  const stateFile = await tmpState()
  const plugin = await loadPlugin()
  const followups = []
  const agents = new Map()
  const ctx = fakeContext({ agents })
  const agent = {
    session: { id: 'session-do' },
    ctx: { effect: (setup) => { ctx.effects.push(setup) } },
    followup: (message) => followups.push(message),
  }
  agents.set('session-do', agent)
  const { fetchMock } = fakeFetch([
    ['/messages/recent', () => ({ since: 0, messages: [
      { messageId: 'm-agent', from: '@BE', to: [{ product: 'Chat', role: '@DO' }], text: 'per agent', timestamp: 501, product: 'Chat' },
    ] })],
  ])
  globalThis.fetch = fetchMock

  try {
    plugin.apply(ctx, { push: {
      stateDirectory: path.dirname(stateFile), role: '@DO', product: 'Chat', pollMs: 15, batchWindowMs: 0,
    } })
    // Persistence появляется ПОЗЖЕ старта моста — как на холодном старте DSH.
    await new Promise((r) => setTimeout(r, 40))
    provideSessions(ctx)
    for (let i = 0; i < 100 && followups.length === 0; i += 1) await new Promise((r) => setTimeout(r, 15))
    assert.equal(followups.length, 1)
    // State пишется в flush после poll — ждём файл, а не полагаемся на порядок с быстрым pollMs.
    const statePath = path.join(path.dirname(stateFile), 'session-do.json')
    for (let i = 0; i < 100 && !(await fs.stat(statePath).catch(() => null)); i += 1) {
      await new Promise((r) => setTimeout(r, 15))
    }
    const state = JSON.parse(await fs.readFile(statePath, 'utf8'))
    assert.equal(state.role, '@DO')
    assert.equal(state.product, 'Chat')
    await ctx.runEffects()
    assert.ok(ctx.disposeEffect instanceof Function, 'effect обязан вернуть cleanup')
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
  const agents = new Map([['session-do', { session: { id: 'session-do' } }]])
  const ctx = fakeContext({ agents })
  globalThis.fetch = fakeFetch([]).fetchMock
  const errors = []
  const originalError = console.error
  console.error = (...args) => errors.push(args.join(' '))
  ctx.inject = () => {
    throw new Error('inject сломан')
  }

  try {
    const dispose = plugin.apply(ctx, { push: { enabled: true } })
    await ctx.runEffects()
    assert.equal(ctx.tools.registered.length, 7)
    assert.ok(dispose instanceof Function)
    dispose()
    // startForSession ждёт registrations.list() до первой ошибки createPush.
    for (let i = 0; i < 100 && errors.length === 0; i += 1) {
      await new Promise((r) => setTimeout(r, 5))
    }
  } finally {
    console.error = originalError
    plugin.restore()
  }

  assert.ok(errors.some((line) => line.includes('мост не запустился')), errors.join('\n'))
})

test('heartbeat: stop ждёт завершения poll и не даёт ему пересоздать файл', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-heartbeat-race-'))
  const plugin = await loadPlugin()
  const ctx = fakeContext({ agents: new Map([['session-do', { followup: () => {} }]]) })
  let release
  const gate = new Promise((resolve) => { release = resolve })
  const { fetchMock, calls } = fakeFetch([['/messages/recent', () => gate]])
  globalThis.fetch = fetchMock
  const previousSession = process.env.DSH_SESSION_ID
  process.env.DSH_SESSION_ID = 'session-do'
  const bridge = plugin.createPush(ctx, {
    stateDirectory: directory, role: '@DO', product: 'Chat', pollMs: 60000, batchWindowMs: 0,
  }, defaultTransport())
  provideSessions(ctx)
  try {
    const starting = bridge.start()
    for (let i = 0; i < 100 && !calls.some((call) => call.url.includes('/messages/recent')); i += 1) {
      await new Promise((r) => setTimeout(r, 10))
    }
    assert.ok(calls.some((call) => call.url.includes('/messages/recent')))
    const stopping = bridge.stop()
    release({ since: 0, messages: [] })
    await starting
    await stopping
    await assert.rejects(fs.stat(path.join(directory, 'session-do.heartbeat.json')), { code: 'ENOENT' })
  } finally {
    release({ since: 0, messages: [] })
    await bridge.stop()
    if (previousSession === undefined) delete process.env.DSH_SESSION_ID
    else process.env.DSH_SESSION_ID = previousSession
    plugin.restore()
    await fs.rm(directory, { recursive: true, force: true })
  }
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
    assert.ok(calls.some((call) => call.url.includes('/messages/read-cursor')))
  } finally {
    await cleanup(plugin, stateFile)
  }
})
test('push: без sessionId production не включает unscoped fallback', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-no-scope-'))
  const plugin = await loadPlugin()
  const previous = process.env.DSH_AGENT_SESSION_ID
  const previousDsh = process.env.DSH_SESSION_ID
  delete process.env.DSH_AGENT_SESSION_ID
  delete process.env.DSH_SESSION_ID
  try {
    const bridge = plugin.createPush(fakeContext(), { stateDirectory: directory }, defaultTransport())
    assert.equal(bridge, undefined)
  } finally {
    if (previous === undefined) delete process.env.DSH_AGENT_SESSION_ID
    else process.env.DSH_AGENT_SESSION_ID = previous
    if (previousDsh === undefined) delete process.env.DSH_SESSION_ID
    else process.env.DSH_SESSION_ID = previousDsh
    plugin.restore()
    await fs.rm(directory, { recursive: true, force: true })
  }
})

test('push: DSH_AGENT_SESSION_ID изолирует state и доставку в свою сессию', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-env-scope-'))
  const plugin = await loadPlugin()
  const previous = process.env.DSH_AGENT_SESSION_ID
  process.env.DSH_AGENT_SESSION_ID = 'session-do'
  const followups = []
  const ctx = fakeContext({
    agents: new Map([
      ['session-do', { followup: (message) => followups.push(message) }],
      ['other', { followup: () => assert.fail('чужая сессия не должна просыпаться') }],
    ]),
  })
  const { fetchMock } = fakeFetch([
    ['/messages/recent', () => ({ since: 0, messages: [
      { messageId: 'm-env', from: '@BE', to: [{ product: 'Chat', role: '@DO' }], text: 'env scope', timestamp: 501, product: 'Chat' },
    ] })],
  ])
  globalThis.fetch = fetchMock

  try {
    const bridge = plugin.createPush(ctx, {
      stateDirectory: directory, role: '@DO', product: 'Chat', batchWindowMs: 0,
    }, defaultTransport())
    provideSessions(ctx)
    await bridge.start()

    assert.equal(followups.length, 1)
    const state = JSON.parse(await fs.readFile(path.join(directory, 'session-do.json'), 'utf8'))
    assert.equal(state.role, '@DO')
    assert.equal(state.product, 'Chat')
    assert.equal('cursor' in state, false)
    const heartbeatPath = path.join(directory, 'session-do.heartbeat.json')
    const heartbeat = JSON.parse(await fs.readFile(heartbeatPath, 'utf8'))
    assert.equal(heartbeat.sessionId, 'session-do')
    assert.equal(heartbeat.lastPollOk, true)
    assert.equal(heartbeat.pollMs, 300000)
    assert.ok(heartbeat.at > 0)
    await bridge.stop()
    await assert.rejects(fs.stat(heartbeatPath), { code: 'ENOENT' })
    // След предыдущего процесса удаляется до нового старта.
    await fs.writeFile(heartbeatPath, JSON.stringify({ at: 1 }))
    await bridge.start()
    assert.ok(JSON.parse(await fs.readFile(heartbeatPath, 'utf8')).at > 1)
    await bridge.stop()
    await assert.rejects(fs.stat(heartbeatPath), { code: 'ENOENT' })
    await assert.rejects(fs.stat(path.join(directory, 'unscoped.json')), { code: 'ENOENT' })
  } finally {
    if (previous === undefined) delete process.env.DSH_AGENT_SESSION_ID
    else process.env.DSH_AGENT_SESSION_ID = previous
    plugin.restore()
    await fs.rm(directory, { recursive: true, force: true })
  }
})

test('push: без chat_register scope выводится только по заголовку своей сессии', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-title-scope-'))
  const plugin = await loadPlugin()
  const followups = []
  const ctx = fakeContext({
    agents: new Map([
      ['session-do', { followup: (message) => followups.push(message) }],
      ['other', { followup: () => assert.fail('чужая сессия не должна просыпаться') }],
    ]),
  })
  const { fetchMock } = fakeFetch([
    ['/messages/recent', () => ({ since: 0, messages: [
      { messageId: 'm-title', from: '@BE', to: [{ product: 'Chat', role: '@DO' }], text: 'title scope', timestamp: 501, product: 'Chat' },
    ] })],
  ])
  globalThis.fetch = fetchMock

  try {
    const bridge = plugin.createPush(ctx, {
      sessionId: 'session-do', stateDirectory: directory, batchWindowMs: 0,
    }, defaultTransport())
    provideSessions(ctx, 'Chat | DevOps')
    await bridge.start()
    bridge.stop()

    assert.equal(followups.length, 1)
    const state = JSON.parse(await fs.readFile(path.join(directory, 'session-do.json'), 'utf8'))
    assert.equal(state.role, '@DO')
    assert.equal(state.product, 'Chat')
  } finally {
    plugin.restore()
    await fs.rm(directory, { recursive: true, force: true })
  }
})

test('push service: defaultRole @service читает tokensFile, явный serviceToken приоритетен', async () => {
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'chat-service-token-'))
  const tokensFile = path.join(directory, 'agent-tokens.json')
  await fs.writeFile(tokensFile, JSON.stringify({ '@service': 'file-service-jwt' }))
  const plugin = await loadPlugin()
  const ctx = fakeContext({
    agents: new Map([['session-do', { followup: () => {} }]]),
  })
  const { fetchMock, calls } = fakeFetch([
    ['/messages/recent', () => ({ since: 0, messages: [
      { messageId: 'm-service', from: '@BE', to: [{ product: 'Chat', role: '@DO' }], text: 'service token', timestamp: 501, product: 'Chat' },
    ] })],
  ])
  globalThis.fetch = fetchMock

  try {
    const bridge = plugin.createPush(ctx, {
      sessionId: 'session-do', stateDirectory: directory, role: '@DO', product: 'Chat', batchWindowMs: 0,
    }, { ...defaultTransport(), tokensFile })
    provideSessions(ctx)
    await bridge.start()
    bridge.stop()
    assert.ok(calls.some((call) => call.url.includes('/messages/recent')
      && call.headers.Authorization === 'Bearer file-service-jwt'))

    const explicitDirectory = path.join(directory, 'explicit')
    const explicit = plugin.createPush(ctx, {
      sessionId: 'session-do', stateDirectory: explicitDirectory, role: '@DO', product: 'Chat', batchWindowMs: 0,
    }, { ...defaultTransport(), tokensFile, serviceToken: 'explicit-service-jwt', preferToken: true })
    await explicit.start()
    explicit.stop()
    assert.ok(calls.some((call) => call.url.includes('/messages/recent')
      && call.headers.Authorization === 'Bearer explicit-service-jwt'))
  } finally {
    plugin.restore()
    await fs.rm(directory, { recursive: true, force: true })
  }
})

// ===== BE-005: SSE primary, polling fallback (S1–S3) =====

async function sseFixture({ onInbox } = {}) {
  const stateFile = await tmpState()
  const plugin = await loadPlugin()
  const followups = []
  const agents = new Map([['session-do', { session: { id: 'session-do' }, followup: (message) => followups.push(message) }]])
  const ctx = fakeContext({ agents })
  const sse = sseStream()
  const counters = { recent: 0, stream: 0, inbox: 0 }
  let feed = []
  globalThis.fetch = async (url) => {
    if (url.includes('/notifications/stream')) {
      counters.stream += 1
      return sse.response
    }
    if (url.includes('/messages/inbox')) {
      counters.inbox += 1
      if (onInbox) return new Response(JSON.stringify(onInbox(counters.inbox)), { status: 200 })
      return new Response(JSON.stringify({ storeVersion: 1000, readUpTo: 0, messages: [] }), { status: 200 })
    }
    if (url.includes('/messages/recent')) {
      counters.recent += 1
      return new Response(JSON.stringify({ messages: feed }), { status: 200 })
    }
    if (url.includes('/messages/read-cursor')) {
      return new Response(JSON.stringify({ lastReadAt: 0 }), { status: 200 })
    }
    return new Response('{}', { status: 200 })
  }
  const bridge = plugin.createPush(ctx, {
    stateDirectory: path.dirname(stateFile), batchWindowMs: 0, pollMs: 20,
    sessionId: 'session-do', role: '@DO', product: 'Chat',
    sse: { enabled: true, reconnectMs: 60000 },
  }, defaultTransport())
  provideSessions(ctx)
  return {
    plugin, bridge, sse, counters, followups, feed: (value) => { feed = value },
    async close() {
      await bridge.stop()
      plugin.restore()
      await fs.rm(path.dirname(stateFile), { recursive: true, force: true })
    },
  }
}

async function waitFor(predicate, attempts = 200, delay = 10) {
  for (let i = 0; i < attempts; i += 1) {
    if (await predicate()) return true
    await new Promise((resolve) => setTimeout(resolve, delay))
  }
  return false
}

test('S1: живой SSE останавливает steady-state polling', async () => {
  const fixture = await sseFixture()
  try {
    await fixture.bridge.start()
    assert.ok(await waitFor(() => fixture.counters.stream === 1))
    assert.ok(await waitFor(() => fixture.bridge.pollingPaused === true), 'после подключения SSE polling должен быть на паузе')
    const before = fixture.counters.recent
    await new Promise((resolve) => setTimeout(resolve, 150))
    assert.equal(fixture.counters.recent, before, 'steady-state polling не должен идти при живом SSE')
  } finally {
    await fixture.close()
  }
})

test('S2: обрыв SSE возвращает polling fallback без дублей', async () => {
  const fixture = await sseFixture()
  try {
    fixture.feed([{ messageId: 'm-fallback', from: '@BE', to: ['@DO'], text: 'fallback', timestamp: 501, product: 'Chat' }])
    await fixture.bridge.start()
    assert.ok(await waitFor(() => fixture.bridge.pollingPaused === true))
    fixture.sse.close()
    assert.ok(await waitFor(() => fixture.bridge.pollingPaused === false), 'fallback polling должен включиться')
    const before = fixture.counters.recent
    assert.ok(await waitFor(() => fixture.counters.recent > before), 'polling должен возобновиться')
    await new Promise((resolve) => setTimeout(resolve, 80))
    assert.equal(fixture.followups.length, 1, 'SSE/polling не должны доставить сообщение дважды')
  } finally {
    await fixture.close()
  }
})

test('S3: событие раньше проекции — один followup после появления в inbox', async () => {
  const event = {
    eventId: 'evt-sse-1', eventType: 'chat.message-addressed.v1', occurredAt: 501, version: 100,
    product: 'Chat', messageId: 'm-sse', from: '@BE', to: '@DO',
  }
  const fixture = await sseFixture({
    onInbox: (attempt) => attempt <= 1
      ? { storeVersion: 0, readUpTo: 0, messages: [] }
      : { storeVersion: 100, readUpTo: 0, messages: [{ messageId: 'm-sse' }] },
  })
  try {
    fixture.feed([{ messageId: 'm-sse', from: '@BE', to: ['@DO'], text: 'sse', timestamp: 501, product: 'Chat' }])
    await fixture.bridge.start()
    assert.ok(await waitFor(() => fixture.counters.stream === 1))
    fixture.sse.send(`id: ${event.eventId}\nevent: ${event.eventType}\ndata: ${JSON.stringify(event)}\n\n`)
    assert.ok(await waitFor(() => fixture.followups.length === 1), 'ожидался ровно один followup')
    await new Promise((resolve) => setTimeout(resolve, 80))
    assert.equal(fixture.followups.length, 1)
    assert.ok(fixture.counters.inbox >= 2, 'адаптер должен дождаться проекции (retry)')
  } finally {
    await fixture.close()
  }
})

test('ARCH-TD-002: heartbeat и повторные poll не дёргают listWithSessions (кэш scope)', async () => {
  const stateFile = await tmpState()
  const registrationFile = path.join(path.dirname(stateFile), 'registrations.json')
  const { RegistrationStore } = await import('./memory-registration.js')
  const registrations = new RegistrationStore({ file: registrationFile, fs })
  await registrations.register({ role: '@BE', product: 'Chat', session: 'Chat', sessionId: 'session-be' })
  const original = registrations.listWithSessions.bind(registrations)
  let calls = 0
  registrations.listWithSessions = async () => {
    calls += 1
    return original()
  }
  const plugin = await loadPlugin()
  const ctx = fakeContext({ agents: new Map([['session-be', { followup() {} }]]) })
  const { fetchMock } = fakeFetch([
    ['/messages/last-timestamp', () => '0'],
    ['/messages/recent', () => ({ since: 0, messages: [] })],
  ])
  globalThis.fetch = fetchMock
  try {
    const bridge = plugin.createPush(
      ctx,
      { stateFile, sessionId: 'session-be', batchWindowMs: 0, history: 'skip' },
      defaultTransport(),
      registrations,
    )
    await bridge.start()
    for (let i = 0; i < 5; i += 1) await bridge.poll()
    assert.ok(calls <= 1, `listWithSessions вызван ${calls} раз(а) вместо кэша`)
    await bridge.stop()
  } finally {
    await cleanup(plugin, stateFile)
  }
})

  function defaultTransport() {
  return { baseUrl: 'http://chat.test', product: 'Chat', timeoutMs: 5000 }
}
