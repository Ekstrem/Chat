// @local/chat-loop — чат петли поверх HTTP API Chat-микросервиса.
//
// Две части:
//   1. Инструменты (chat_send / chat_inbox / chat_recent / chat_register / chat_roles) — pull: роль сама
//      читает и пишет, когда ей нужно.
//   2. Push-мост — модель dsh-loopmaker: плагин сам следит за лентой Chat MS
//      и будит сессию адресата (`agent.followup`), если тред открыт. Роли не
//      нужно вручную опрашивать инбокс, чтобы узнать о новом сообщении.
//
// Профиль: BudgetCqrs (Command+Query в одном процессе). Транспорт: HTTP,
// по умолчанию локальный SSH-туннель 127.0.0.1:18090 → prod loopback:8090.
// Роль отправителя/читателя — обязательный параметр тулз: один профиль DSH
// обслуживает все роли петли, роль агент передаёт сам.

import fs from 'node:fs/promises';
import fsSync from 'node:fs';
import { randomUUID } from 'node:crypto';
import os from 'node:os';
import path from 'node:path';

import { ChatPush, productOfTarget, roleOfTarget } from './lib/push.js';
import { SseNotificationAdapter, parseSseFrames } from './lib/sse.js';
import { ApiRegistrationStore } from './lib/agent-api.js';
import { chooseTarget, collectSessions, titleMatches, wantedTitles } from './lib/sessions.js';
import { PushState } from './lib/state.js';

const MAX_TEXT = 400

/** Роли петли Chat по умолчанию: тег → имя в заголовке сессии (`Chat | BackEnd`). */
const DEFAULT_ROLES = {
  PO: 'PO',
  AR: 'Architect',
  BE: 'BackEnd',
  FE: 'FrontEnd',
  DO: 'DevOps',
  TE: 'TestEngineer',
  TL: 'TechLead',
  DR: 'DTFReviewer',
  LM: 'LoopMaster',
}

function truncate(text, max = MAX_TEXT) {
  const s = String(text ?? '')
  return s.length <= max ? s : s.slice(0, max) + `… (+${s.length - max} символов)`
}

/** Токен по правилу tokensFile[role@product] → tokensFile[role] → config.token. */
async function resolveToken(config, role, product) {
  let token = config.token
  const tokenRole = role ?? config.defaultRole
  const tokenProduct = product ?? config.product
  const compositeKey = tokenRole && tokenProduct ? `${tokenRole}@${tokenProduct}` : tokenRole
  if (!config.preferToken && compositeKey && config.tokens?.[compositeKey]) token = config.tokens[compositeKey]
  else if (!config.preferToken && tokenRole && config.tokens?.[tokenRole]) token = config.tokens[tokenRole]
  else if (!config.preferToken && tokenRole && config.tokensFile) {
    try {
      const map = JSON.parse(await fs.readFile(config.tokensFile, 'utf8'))
      if (compositeKey && map?.[compositeKey]) token = map[compositeKey]
      else if (map?.[tokenRole]) token = map[tokenRole]
    } catch (error) {
      if (error?.code !== 'ENOENT') throw error
    }
  }
  return token
}

async function chatFetch(config, path, init, role, product) {
  const token = await resolveToken(config, role, product)
  const response = await fetch(config.baseUrl + path, {
    ...init,
    signal: AbortSignal.timeout(config.timeoutMs),
    headers: {
      'Content-Type': 'application/json',
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
      ...(init?.headers ?? {})
    },
  })
  const body = await response.text()
  if (!response.ok) {
    throw new Error(`chat api ${response.status}: ${truncate(body, 600)}`)
  }
  return body
}

async function chatFetchWithRetry(config, path, init, attempts = 3, role, product) {
  let lastError
  for (let attempt = 0; attempt < attempts; attempt++) {
    try {
      return await chatFetch(config, path, init, role, product)
    } catch (error) {
      lastError = error
      const code = error?.cause?.code ?? error?.code
      const retryable = error instanceof TypeError || error?.name === 'TimeoutError' || error?.name === 'AbortError'
        || ['EPERM', 'ECONNRESET', 'ECONNREFUSED', 'ETIMEDOUT', 'EAI_AGAIN'].includes(code)
      if (!retryable || attempt === attempts - 1) throw error
      await new Promise((resolve) => setTimeout(resolve, 100 * (attempt + 1)))
    }
  }
  throw lastError
}

function parseMessages(raw, maxItems = 20) {
  let parsed
  try {
    parsed = JSON.parse(raw)
  } catch {
    return truncate(raw)
  }
  const isSearchResult = Array.isArray(parsed)
  const messages = isSearchResult
    ? [...parsed].reverse()
    : Array.isArray(parsed?.messages) ? parsed.messages : []
  const shown = messages.slice(0, maxItems)
  const lines = shown.map((m) => {
    const to = Array.isArray(m.to) && m.to.length > 0
      ? ` → ${m.to.map((item) => typeof item === 'string' ? item : `${item.role}@${item.product}`).join(', ')}`
      : ''
    const from = m.from ?? m.role
    const messageId = m.messageId ?? m.id
    return `[${new Date(Number(m.timestamp)).toISOString()}] ${from}${to}: ${m.text} (${messageId})`
  })
  if (messages.length > shown.length) lines.push(`… ещё ${messages.length - shown.length} сообщений`)
  if (lines.length === 0) lines.push('сообщений нет')
  return lines.join('\n')
}

function requiredProduct(args) {
  const product = String(args?.product ?? '').trim()
  if (!product) throw new Error('product обязателен: укажите явно Chat или XDiary')
  return product
}

function parseAccessSubject(value) {
  const subject = String(value ?? '').trim()
  const separator = subject.lastIndexOf('@')
  if (!subject.startsWith('@') || separator <= 0 || separator === subject.length - 1) {
    throw new Error('subject обязан иметь формат @роль@product')
  }
  return { subject, subjectRole: subject.slice(0, separator), subjectProduct: subject.slice(separator + 1) }
}

function filterSelfEcho(raw, registration) {
  if (!registration || !Array.isArray(registration.sentMessageIds) || registration.sentMessageIds.length === 0) return raw
  let parsed
  try {
    parsed = JSON.parse(raw)
  } catch {
    return raw
  }
  if (!Array.isArray(parsed?.messages)) return raw
  const own = new Set(registration.sentMessageIds)
  return JSON.stringify({
    ...parsed,
    messages: parsed.messages.filter((message) => !own.has(String(message.messageId ?? message.id))),
  })
}

function buildTools(config, registrations) {
  const processRoles = new Map()
  // exec — второй параметр tool execute: sessionId текущей сессии; lookup идёт в серверный /agents.
  const resolveRole = async (args, productName, exec) => {
    if (args.role) return args.role
    const sessionId = exec?.agent?.session?.id || process.env.DSH_AGENT_SESSION_ID || process.env.DSH_SESSION_ID || ''
    return (sessionId ? await registrations.roleForSession(sessionId, productName) : undefined) ?? processRoles.get(productName)
  }
  const accessCommand = async (args, revoke, exec) => {
    const kind = String(args.kind ?? '').toLowerCase()
    if (kind !== 'read' && kind !== 'write') throw new Error('kind обязан быть read или write')
    const productName = requiredProduct(args)
    const role = await resolveRole(args, productName, exec)
    if (!role) throw new Error('укажите role или выполните chat_register для текущей сессии')
    const { subject, subjectRole, subjectProduct } = parseAccessSubject(args.subject)
    const target = String(args.target ?? '').trim()
    if (!target) throw new Error('target обязателен')
    const expiresAt = Number(args.expiresAt)
    if (!revoke && (!Number.isSafeInteger(expiresAt) || expiresAt <= 0)) {
      throw new Error('expiresAt обязателен: Unix time milliseconds')
    }
    const throttle = args.throttle && typeof args.throttle === 'object'
      ? {
          maxPerHour: Number(args.throttle.maxPerHour),
          maxPerWindow: Number(args.throttle.maxPerWindow),
          windowMs: Number(args.throttle.windowMs),
          escalationRole: String(args.throttle.escalationRole ?? ''),
        }
      : undefined
    if (throttle && !(throttle.maxPerHour > 0 && throttle.maxPerWindow > 0 && throttle.windowMs > 0 && throttle.escalationRole)) {
      throw new Error('throttle: maxPerHour, maxPerWindow, windowMs > 0 и escalationRole обязательны')
    }
    const body = JSON.stringify({
      correlationToken: randomUUID(), subjectProduct, subjectRole, target,
      ...(revoke ? {} : { expiresAt, ...(throttle ? { throttle } : {}) }),
    })
    const raw = await chatFetchWithRetry(
      config, `/access/${kind}/${revoke ? 'revoke' : 'grant'}`, { method: 'POST', body }, 3, role, productName)
    const result = JSON.parse(raw)
    if (!result.success) throw new Error((result.reasons ?? ['отказ доступа']).join('; '))
    return { detail: `${revoke ? 'revoked' : 'granted'} ${kind}: ${subject} → ${target}${revoke ? '' : ` до ${expiresAt}`}` }
  }
  return [
    {
      name: 'chat_send',
      description:
        'Отправить сообщение в чат петли (продукт Chat). Сообщение адресовано одной роли или списком через " + ". '
        + 'Инварианты проверяет сервис: при нарушении вернёт 400 со списком причин, запись не пройдёт. '
        + 'Возвращает messageId подтверждения.',
      parameters: {
        type: 'object',
        properties: {
          role: { type: 'string', description: 'Твоя роль-отправитель в петле, например "@DO" или "@LM".' },
          to: { type: 'string', description: 'Адресат: "@BE" или несколько через " + ": "@DO + @TE".' },
          text: { type: 'string', description: 'Текст сообщения (UTF-8). Одна строка без переносов.' },
          product: { type: 'string', description: 'Проект обязательно и явно: Chat или XDiary.' },
        },
        required: ['role', 'to', 'text', 'product'],
        additionalProperties: false,
      },
      output: {
        schema: {
          type: 'object',
          additionalProperties: false,
          properties: {
            sent: { type: 'boolean' },
            messageId: { type: 'string' },
            detail: { type: 'string' },
          },
        },
        render: (_args, value) => [{ type: 'text', text: value.detail }],
      },
      async execute(args, exec) {
        const product = requiredProduct(args)
        const body = JSON.stringify({
          correlationToken: randomUUID(), product, role: args.role, to: args.to, text: args.text,
        })
        const raw = await chatFetchWithRetry(config, '/messages/send', { method: 'POST', body }, 3, args.role, product)
        const parsed = JSON.parse(raw)
        if (parsed?.success === true) {
          await registrations.recordSent(exec?.agent?.session?.id, parsed.messageId)
          return { sent: true, messageId: parsed.messageId, detail: `отправлено как ${args.role} → ${args.to} (messageId ${parsed.messageId})` }
        }
        const reasons = Array.isArray(parsed?.reasons) ? parsed.reasons.join('; ') : truncate(raw)
        return { sent: false, detail: `не отправлено: ${truncate(reasons, 400)}` }
      },
    },
    {
      name: 'chat_inbox',
      description:
        'Прочитать свой инбокс в чате петли: только сообщения, адресованные указанной роли, новее её курсора '
        + '(курсор читаемости хранит сервис). Пустой ответ = новых сообщений нет.',
      parameters: {
        type: 'object',
        properties: {
          role: { type: 'string', description: 'Твоя роль-получатель, например "@LM". Возвращается только адресованное этой роли.' },
          product: { type: 'string', description: 'Проект обязательно и явно: Chat или XDiary.' },
        },
        required: ['role', 'product'],
        additionalProperties: false,
      },
      output: {
        schema: {
          type: 'object',
          additionalProperties: false,
          properties: { detail: { type: 'string' } },
        },
        render: (_args, value) => [{ type: 'text', text: value.detail }],
      },
      async execute(args, exec) {
        const productName = requiredProduct(args)
        const product = encodeURIComponent(productName)
        const registration = await registrations.current(args.role, exec?.agent?.session?.id)
        const raw = await chatFetch(config, `/messages/inbox?role=${encodeURIComponent(args.role)}&product=${product}`, { method: 'GET' }, args.role, product)
        return { detail: truncate(`инбокс ${args.role}:\n${parseMessages(filterSelfEcho(raw, registration))}`, 12000) }
      },
    },
    {
      name: 'chat_recent',
      description:
        'Прочитать последние сообщения чата петли (общая лента, все роли) — контекст обсуждения. '
        + 'Инбокс с фильтром по адресату — tool chat_inbox.',
      parameters: {
        type: 'object',
        properties: {
          limit: { type: 'number', description: 'Сколько последних сообщений вернуть (по умолчанию 10).' },
          product: { type: 'string', description: 'Проект обязательно и явно: Chat или XDiary.' },
          role: { type: 'string', description: 'Роль; если не указана — берётся из регистрации текущей сессии.' },
        },
        required: ['product'],
        additionalProperties: false,
      },
      output: {
        schema: {
          type: 'object',
          additionalProperties: false,
          properties: { detail: { type: 'string' } },
        },
        render: (_args, value) => [{ type: 'text', text: value.detail }],
      },
      async execute(args, exec) {
        const limit = Number.isFinite(args.limit) && args.limit > 0 ? Math.min(Math.trunc(args.limit), 50) : 10
        const productName = requiredProduct(args)
        const product = encodeURIComponent(productName)
        const role = await resolveRole(args, productName, exec)
        if (!role) throw new Error('chat_recent: укажите role или выполните chat_register для текущей сессии')
        const raw = await chatFetch(config, `/messages/search?limit=${limit}&product=${product}`, { method: 'GET' }, role, productName)
        return { detail: truncate(`последние сообщения:\n${parseMessages(raw, limit)}`, 12000) }
      },
    },
    {
      name: 'chat_register',
      description: 'Зарегистрировать роль текущей сессии для role→session/push. Product в chat_send/chat_inbox/chat_recent указывается явно.',
      parameters: {
        type: 'object',
        properties: {
          role: { type: 'string', description: 'Тег роли, например "@LM".' },
          product: { type: 'string', description: 'Проект, например Chat или XDiary.' },
          session: { type: 'string', description: 'Человекочитаемое имя текущей сессии.' },
        },
        required: ['role', 'product', 'session'],
        additionalProperties: false,
      },
      output: {
        schema: {
          type: 'object',
          additionalProperties: false,
          properties: { detail: { type: 'string' } },
        },
        render: (_args, value) => [{ type: 'text', text: value.detail }],
      },
      async execute(args, exec) {
        const role = String(args.role ?? '').trim()
        const product = String(args.product ?? '').trim()
        const session = String(args.session ?? '').trim()
        if (!role.startsWith('@') || !product || !session || /[\r\n]/.test(session)) {
          throw new Error('chat_register: role=@тег, product и однострочный session обязательны')
        }
        const sessionId = (typeof exec !== 'undefined' ? exec?.agent?.session?.id : undefined) ?? session
        await registrations.register({ role, product, session, sessionId })
        processRoles.set(product, args.role)
        return { detail: `зарегистрировано: ${role} → ${product}, сессия ${session}` }
      },
    },
    {
      name: 'chat_grant_access',
      description: 'Выдать временное read/write право от @LM. expiresAt — Unix time milliseconds.',
      parameters: {
        type: 'object',
        properties: {
          kind: { type: 'string', enum: ['read', 'write'] },
          subject: { type: 'string', description: 'Кому: @роль@product.' },
          target: { type: 'string', description: 'Цель: @роль@product или product.' },
          expiresAt: { type: 'number', description: 'Срок в Unix time milliseconds.' },
          throttle: {
            type: 'object',
            description: 'Опциональные лимиты цели; задаёт только @LM.',
            properties: {
              maxPerHour: { type: 'number' },
              maxPerWindow: { type: 'number' },
              windowMs: { type: 'number' },
              escalationRole: { type: 'string' },
            },
            additionalProperties: false,
          },
          product: { type: 'string', description: 'Продукт инициатора: Chat или XDiary.' },
          role: { type: 'string', description: 'Роль инициатора, обычно @LM.' },
        },
        required: ['kind', 'subject', 'target', 'expiresAt', 'product'],
        additionalProperties: false,
      },
      output: {
        schema: { type: 'object', additionalProperties: false, properties: { detail: { type: 'string' } } },
        render: (_args, value) => [{ type: 'text', text: value.detail }],
      },
      execute: (args, exec) => accessCommand(args, false, exec),
    },
    {
      name: 'chat_revoke_access',
      description: 'Отозвать read/write право от @LM; действует на следующий запрос.',
      parameters: {
        type: 'object',
        properties: {
          kind: { type: 'string', enum: ['read', 'write'] },
          subject: { type: 'string', description: 'У кого: @роль@product.' },
          target: { type: 'string', description: 'Цель: @роль@product или product.' },
          product: { type: 'string', description: 'Продукт инициатора: Chat или XDiary.' },
          role: { type: 'string', description: 'Роль инициатора, обычно @LM.' },
        },
        required: ['kind', 'subject', 'target', 'product'],
        additionalProperties: false,
      },
      output: {
        schema: { type: 'object', additionalProperties: false, properties: { detail: { type: 'string' } } },
        render: (_args, value) => [{ type: 'text', text: value.detail }],
      },
      execute: (args, exec) => accessCommand(args, true, exec),
    },
    {
      name: 'chat_roles',
      description: 'Показать зарегистрированные роли и проекты, чтобы понять, кто кому может писать.',
      parameters: {
        type: 'object',
        properties: {
          product: { type: 'string', description: 'Опциональный фильтр по проекту.' },
        },
        additionalProperties: false,
      },
      output: {
        schema: {
          type: 'object',
          additionalProperties: false,
          properties: { detail: { type: 'string' } },
        },
        render: (_args, value) => [{ type: 'text', text: value.detail }],
      },
      async execute(args) {
        const entries = await registrations.list(args.product)
        if (entries.length === 0) return { detail: 'регистраций нет' }
        const lines = entries.map((entry) => `${entry.role} → ${entry.product} (${entry.session})`)
        return { detail: lines.join('\n') }
      },
    },
  ]
}

export const name = 'chat-loop'

/**
 * `agents` и `workspaceRegistry` нужны push-мосту (оживить сессию, знать архив).
 * `sessionPersistence` и `sessionProjectionCache` резолвятся лениво: без них
 * мост не падает на старте, а честно пишет в лог, что сессию не найти.
 */
export const inject = ['tools', 'agents', 'workspaceRegistry']

/** @type {import('@deepseek-ai/schemastery').Schema} */
export const Config = undefined

export function apply(ctx, config) {
  const transport = {
    baseUrl: config?.baseUrl ?? 'http://127.0.0.1:18090',
    product: config?.product ?? 'Chat',
    timeoutMs: Number.isFinite(config?.timeoutMs) ? config.timeoutMs : 15000,
    token: config?.token ?? '',
    tokens: config?.tokens ?? {},
    tokensFile: config?.tokensFile ?? path.join(os.homedir(), '.dsh', 'chat-jwt', 'agent-tokens.json'),
  }
  const registrations = new ApiRegistrationStore({
    transport,
    request: chatFetch,
    requestWithRetry: chatFetchWithRetry,
  })
  const unregisters = buildTools(transport, registrations).map((tool) => ctx.tools.register(tool))

  const bridges = new Map()
  // Диагностика жизненного цикла моста в отдельный файл: stderr DSH-desktop на диск НЕ
  // персистится (DO 03804a12: уходят в GUI-консоль и теряются), поэтому инцидент
  // «мост молчал N часов без ошибки» иначе не расследуется. Только инструмент, не логика.
  // Путь настраивается: тесты пишут во временный каталог, иначе реальный diag замусоривается
  // тестовыми сессиями и ему нельзя верить (дефект 07.12).
  const diagFile = config?.push?.diagFile ?? path.join(os.homedir(), '.dsh', 'chat-push-diag.log')
  const diag = (line) => {
    try {
      fsSync.appendFileSync(diagFile, `${new Date().toISOString()} ${line}\n`)
    } catch { /* диагностика не должна ронять плагин */ }
  }
  const startForSession = async (sessionId, owner) => {
    if (!sessionId || bridges.has(sessionId)) return
    let push
    try {
      push = createPush(ctx, { ...config?.push, sessionId },
        { ...transport, token: config?.push?.serviceToken ?? transport.token, defaultRole: '@service', preferToken: Boolean(config?.push?.serviceToken) }, registrations)
    } catch (error) {
      console.error('[chat-push] мост не запустился:', error?.stack ?? error)
      diag(`start failed session=${sessionId} error=${String(error?.stack ?? error)}`)
      return
    }
    if (!push) return
    // Мост стартует НЕМЕДЛЕННО, не в эффекте контекста агента: эффект agent.ctx исполняется
    // только при АКТИВАЦИИ сессии (факт 07.12: после рестарта DSH «лента:» появилась лишь у
    // открытого в GUI треда, остальные 15 сессий молчали до их активации). Мост опрашивает
    // ленту по своему таймеру и не должен зависеть от того, открыт ли тред.
    await push.start()
    bridges.set(sessionId, push)
    diag(`start session=${sessionId} bridges=${bridges.size}`)
    // Эффект нужен ТОЛЬКО для cleanup: остановить мост при выгрузке владельца.
    owner.effect(async () => {
      return async () => {
        diag(`stop session=${sessionId} via owner dispose stack=${new Error().stack?.split('\n').slice(2, 5).join(' <- ')}`)
        await push.stop()
        bridges.delete(sessionId)
      }
    })
  }
  const startForAgent = async (agent) => startForSession(agent?.session?.id, agent.ctx ?? ctx)
  const offCreated = typeof ctx.on === 'function'
    ? ctx.on('agent/created', (agent) => {
      diag(`agent/created session=${agent?.session?.id}`)
      void startForAgent(agent)
    })
    : undefined

  // После рестарта DSH агент/created для восстановленных сессий не приходит, а список
  // ctx.agents.list() на холодном старте может быть ПУСТЫМ или частичным (факт 08.12:
  // cold reconcile all attempts agents=0). Серверный /agents — второй, обязательный источник:
  // мосты поднимаются по Bound-записям даже без живого агента, без локального registration-файла.
  // Выход: объединённый список (агенты + реестр) стабилен несколько проходов подряд
  // и все из него подняты. Таймер unref: цикл не держит процесс.
  let stopped = false
  let reconcileTimer
  const readServerAgents = async () => {
    try {
      return await registrations.listWithSessions()
    } catch (error) {
      diag(`registry read failed: ${String(error?.message ?? error)}`)
      return []
    }
  }
  const reconcile = async () => {
    let previousSignature = ''
    let stableFor = 0
    for (let attempt = 0; attempt < 600 && !stopped; attempt += 1) {
      const liveAgents = typeof ctx.agents.list === 'function' ? ctx.agents.list() : []
      const desired = new Map()
      for (const agent of liveAgents) {
        if (agent?.session?.id) desired.set(agent.session.id, { owner: agent.ctx ?? ctx })
      }
      const entries = await readServerAgents()
      for (const entry of entries) {
        if (entry.sessionId && !desired.has(entry.sessionId)) desired.set(entry.sessionId, { owner: ctx })
      }
      for (const { 0: sessionId, 1: { owner } } of desired) await startForSession(sessionId, owner)
      if (attempt < 5 || attempt % 30 === 0) {
        diag(`reconcile attempt=${attempt} agents=${liveAgents.length} registry=${entries.length} bridges=${bridges.size}`)
      }
      const signature = [...desired.keys()].sort().join(',')
      stableFor = signature === previousSignature ? stableFor + 1 : 0
      previousSignature = signature
      if (desired.size > 0 && stableFor >= 2 && bridges.size >= desired.size) return
      await new Promise((resolve) => {
        reconcileTimer = setTimeout(resolve, 1000)
        reconcileTimer?.unref?.()
      })
    }
    if (!stopped) {
      const liveAgents = typeof ctx.agents.list === 'function' ? ctx.agents.list() : []
      const entries = await readServerAgents()
      const missing = [...new Set([
        ...liveAgents.map((agent) => agent?.session?.id),
        ...entries.map((entry) => entry.sessionId),
      ])].filter((sessionId) => sessionId && !bridges.has(sessionId))
      diag(`reconcile timeout bridges=${bridges.size} missing=${missing.join(',')}`)
    }
  }
  if (config?.push?.enabled !== false) void reconcile()

  ctx.effect(async () => {
    return () => {
      stopped = true
      if (reconcileTimer) clearTimeout(reconcileTimer)
      offCreated?.()
      for (const push of bridges.values()) push.stop()
      bridges.clear()
    }
  })

  return () => {
    stopped = true
    if (reconcileTimer) clearTimeout(reconcileTimer)
    for (const unregister of unregisters) unregister()
    offCreated?.()
    for (const push of bridges.values()) push.stop()
    bridges.clear()
  }
}

/* ============================ push-мост ============================ */

function normalizeOptions(raw = {}) {
  const num = (value, fallback, min = 0) => (Number.isFinite(Number(value)) ? Math.max(min, Number(value)) : fallback)
  const roles = {}
  for (const [key, value] of Object.entries(raw.roles ?? DEFAULT_ROLES)) {
    const tag = String(key).trim().replace(/^@/, '').toUpperCase()
    if (!tag) continue
    roles[tag] = typeof value === 'string' ? value : String(value?.title ?? tag)
  }
  return {
    enabled: raw.enabled !== false,
    dryRun: raw.dryRun === true,
    project: String(raw.project ?? 'Chat'),
    titleTemplate: String(raw.titleTemplate ?? '{project} | {role}'),
    roles,
    sessions: raw.sessions ?? {},
    minTitleSimilarity: num(raw.minTitleSimilarity, 0.85),
    matchTag: raw.matchTag !== false,
    cwdPrefix: String(raw.cwdPrefix ?? ''),
    history: raw.history === 'deliver' ? 'deliver' : 'skip',
    pollMs: num(raw.pollMs, 15000, 1000),
    limit: Math.round(num(raw.limit, 100, 1)),
    broadcast: raw.broadcast === true,
    messageTemplate: String(
      raw.messageTemplate ?? 'сообщение от {from} (product={product}) в чате петли (messageId {messageId}): «{text}»',
    ),
    notifyStyle: raw.notifyStyle === 'pointer' ? 'pointer' : 'copy',
    pointerTemplate: String(
      raw.pointerTemplate ?? 'в чате есть сообщение от {from} ({ts}, product={product}) — прочитай в инбоксе',
    ),
    pointerBatchTemplate: String(
      raw.pointerBatchTemplate ?? 'в чате {count} сообщений от {from} ({product}, последнее {ts}) — прочитай в инбоксе',
    ),
    batchHeader: String(raw.batchHeader ?? 'сообщения из чата петли ({product}, {count}, авторы: {from}):'),
    batchWindowMs: num(raw.batchWindowMs, 8000),
    maxHops: num(raw.maxHops, 4, 1),
    hopWindowMs: num(raw.hopWindowMs, 1800000, 1),
    maxPerHour: num(raw.maxPerHour, 40, 1),
    escalateTo: String(raw.escalateTo ?? 'LM').replace(/^@/, '').toUpperCase(),
    escalationTemplate: String(
      raw.escalationTemplate ??
        'Chat MS: переписка {from} ↔ {to} — превышен лимит ({reason}). Сообщений в очереди: {count}. ' +
          'Разберись, пожалуйста: техническое реши сам, бизнесовое передай PO, архитектурное — AR.',
    ),
    freezeMs: num(raw.freezeMs, 3600000, 1),
    pendingTtlMs: num(raw.pendingTtlMs, 7200000, 1),
    maxAttempts: num(raw.maxAttempts, 20, 1),
    sessionId: String(raw.sessionId ?? ''),
    role: String(raw.role ?? ''),
    product: String(raw.product ?? ''),
    allowUnscoped: raw.allowUnscoped === undefined ? Boolean(raw.stateFile) : raw.allowUnscoped === true,
    stateDirectory: String(raw.stateDirectory ?? path.join(os.homedir(), '.dsh', 'chat-loop')),
    // Только для изолированных тестов legacy-конфигов; production использует stateDirectory/sessionId.
    stateFile: raw.stateFile ? String(raw.stateFile) : '',
    logFile: String(raw.logFile ?? ''),
    systemRole: String(raw.systemRole ?? 'chat-loop'),
    sse: {
      enabled: raw.sse?.enabled !== false,
      reconnectMs: num(raw.sse?.reconnectMs, 5000, 500),
      staleMs: num(raw.sse?.staleMs, 45000, 10000),
      agentsUrl: String(raw.sse?.agentsUrl ?? ''),
    },
  }
}

/**
 * Собрать push-мост для контекста DSH (без запуска: `apply` стартует его в эффекте).
 * `undefined` — мост выключен конфигом.
 */
export function createPush(ctx, raw, transport, registrations) {
  const options = normalizeOptions(raw)
  if (!options.enabled) return undefined
  const logger = makeLogger(ctx, options.logFile)

  // Контекст плагина, а не эффекта: агент привязывается к вызвавшему файберу,
  // и агент из короткоживущего эффекта молча теряет сообщения.
  const pluginCtx = ctx

  let persistence
  ctx.inject(['sessionPersistence'], (childCtx) => {
    persistence = childCtx.sessionPersistence
    return () => {
      persistence = undefined
    }
  })

  let projection
  ctx.inject(['sessionProjectionCache'], (childCtx) => {
    projection = childCtx.sessionProjectionCache
    return () => {
      projection = undefined
    }
  })

  const runtimeSessionId = globalThis.exec?.agent?.session?.id || process.env.DSH_AGENT_SESSION_ID || process.env.DSH_SESSION_ID || ''
  // Явный stateFile используется только изолированными legacy-тестами: процессный env там не применяем.
  const ownerSessionId = options.sessionId || (options.stateFile ? '' : runtimeSessionId)
  transport = {
    ...transport,
    token: transport.serviceToken ?? transport.token,
    defaultRole: transport.defaultRole ?? '@service',
    preferToken: transport.preferToken ?? Boolean(transport.serviceToken),
  }
  if (!ownerSessionId && !options.allowUnscoped) {
    logger.warn('[chat-push] sessionId не определён; мост остановлен, чтобы не обслуживать чужие сессии')
    return undefined
  }
  const safeSessionId = ownerSessionId.replace(/[^A-Za-z0-9_-]/g, '_')
  const stateFile = ownerSessionId
    ? path.join(options.stateDirectory, `${safeSessionId}.json`)
    : options.stateFile || path.join(options.stateDirectory, 'unscoped.json')
  const registry = new Map()
  const registryKey = (product, role) => `${product}|${role}`
  const localScope = () => {
    for (const [key, sessionId] of registry) {
      if (sessionId !== ownerSessionId) continue
      const separator = key.indexOf('|')
      return { role: key.slice(separator + 1), product: key.slice(0, separator), sessionId: ownerSessionId }
    }
    const role = state.data.role || state.role
    const product = state.data.product || state.product
    return role && product ? { role, product, sessionId: ownerSessionId } : undefined
  }
  const applyRegistryEvent = (event) => {
    if (!event || (event.eventType !== 'chat.agent-registered.v1' && event.eventType !== 'chat.agent-deregistered.v1')) return false
    if (!event.product || !event.role) return false
    const key = registryKey(event.product, event.role)
    if (event.eventType === 'chat.agent-deregistered.v1') {
      registry.delete(key)
    } else if (event.sessionId) {
      registry.set(key, event.sessionId)
    }
    logger.info?.(`[chat-registry] ${event.eventType} ${key} session=${event.sessionId ?? '-'} size=${registry.size}`)
    return true
  }
  // ADR-005: seed — полный fetch реестра ОДИН раз; дальше инкремент по SSE, resync при обрыве.
  const seedRegistry = async () => {
    if (!ownerSessionId || !registrations) return localScope()
    const product = state.data.product || options.product || transport.product
    try {
      const agents = typeof registrations.list === 'function'
        ? await registrations.list(product)
        : await registrations.listWithSessions(product)
      for (const agent of agents) {
        let sessionId = agent.sessionId
        if (!sessionId) {
          try {
            const raw = await chatFetch(
              transport,
              `/agents/current-session?product=${encodeURIComponent(agent.product)}&role=${encodeURIComponent(agent.role)}`,
              { method: 'GET' },
              '@service',
              agent.product,
            )
            sessionId = JSON.parse(raw)?.sessionId
          } catch {
            sessionId = undefined
          }
        }
        if (sessionId) registry.set(registryKey(agent.product, agent.role), sessionId)
      }
      logger.info?.(`[chat-registry] seed done agents=${registry.size}`)
    } catch (error) {
      logger.warn?.('[chat-push] seed реестра не удался, работаю на локальном состоянии:', error?.message ?? error)
    }
    return localScope()
  }
  const getScope = async () => localScope()
  const state = new PushState({
    file: stateFile,
    role: options.role,
    product: options.product || transport.product,
    logger,
    fs,
  })

  const sessionCache = { at: 0, rows: [] }
  const cacheTtlMs = Math.min(Math.max(options.pollMs, 500), 2000)

  const liveSessions = async () => {
    const now = Date.now()
    if (now - sessionCache.at < cacheTtlMs && sessionCache.rows.length > 0) return sessionCache.rows
    const rows = await collectSessions({
      persistence,
      cache: projection,
      archivedIds: archivedSessionIds(ctx),
      cwdPrefix: options.cwdPrefix,
      logger,
    })
    sessionCache.at = now
    sessionCache.rows = rows
    return rows
  }

  /** Привязка «роль → id сессии»: переименование треда не сбивает адресацию. */
  const bindings = new Map()

  const expandTarget = async (tag, row) => {
    if (ownerSessionId) {
      const scope = await getScope()
      const targetProduct = productOfTarget(tag) || String(row.product ?? transport.product)
      const targetRole = roleOfTarget(tag)
      if (scope && (targetRole !== roleOfTarget(scope.role) || scope.product !== targetProduct)) return []
      const rows = await liveSessions()
      if (scope) return rows.some((entry) => entry.id === ownerSessionId) ? [`${tag}#${ownerSessionId}`] : []

      // Без chat_register выводим scope только по заголовку ЭТОГО агента, никогда по чужим.
      const owner = rows.find((entry) => entry.id === ownerSessionId)
      const titleProduct = String(owner?.title ?? '').split('|')[0].trim()
      if (!owner?.title || titleProduct !== targetProduct) return []
      const matches = titleMatches(
        owner.title,
        wantedTitles(targetRole, { ...options, project: targetProduct }),
        targetRole,
        options.minTitleSimilarity,
      )
      if (!matches) return []
      state.role = `@${targetRole}`
      state.product = targetProduct
      state.data.role = state.role
      state.data.product = state.product
      return [`${tag}#${ownerSessionId}`]
    }
    if (!registrations) return [tag]
    const entries = await registrations.sessionsForRole(roleOfTarget(tag))
    if (entries.length === 0) return [tag]
    // Push только в свой product. Cross-product meta-канал читается вручную через inbox.
    const targetProduct = productOfTarget(tag) || String(row.product ?? transport.product)
    const matching = entries.filter((entry) => entry.product === targetProduct)
    if (matching.length === 0) return []
    const rows = await liveSessions()
    return matching
      .filter((entry) => rows.some((row) => row.id === entry.sessionId))
      .map((entry) => `${tag}#${entry.sessionId}`)
  }

  const resolveSession = async (tag) => {
    // Формат role#sessionId: отдельная очередь на каждую сессию одного тега.
    if (tag.includes('#')) return tag.slice(tag.indexOf('#') + 1)
    const rows = await liveSessions()
    const registered = await registrations?.sessionForRole(
      roleOfTarget(tag), productOfTarget(tag) || transport.product)
    if (registered?.sessionId && rows.some((row) => row.id === registered.sessionId)) {
      return registered.sessionId
    }
    const role = roleOfTarget(tag)
    const chosen = chooseTarget(role, rows, bindings.get(role), options)
    if (!chosen) return undefined
    if (chosen.moved) {
      logger.info(`[chat-push] роль ${tag}: таргет переехал → ${chosen.id} (${chosen.title ?? 'без названия'})`)
    }
    bindings.set(role, chosen.id)
    return chosen.id
  }

  const send = async (sessionId, text) => {
    const agent = pluginCtx.agents.get(sessionId)
    if (!agent) {
      // Штатно для live-only: тред закрыт, сообщение ждёт в очереди.
      const error = new Error(`сессия ${sessionId} не открыта`)
      error.code = 'NOT_LIVE'
      throw error
    }
    agent.followup(await createUserMessage(text))
  }

  const push = new ChatPush({
    options,
    logger,
    state,
    getScope,
    heartbeat: async ({ ok }) => {
      if (!ownerSessionId) return
      // ARCH-TD-002: heartbeat не ходит в registrations/agents — только локальное состояние.
      const file = path.join(options.stateDirectory, `${safeSessionId}.heartbeat.json`)
      const tmp = `${file}.${process.pid}.tmp`
      const payload = {
        sessionId: ownerSessionId,
        role: state.data.role ?? state.role,
        product: state.data.product ?? state.product,
        at: Date.now(),
        pollMs: options.pollMs,
        lastPollOk: ok,
      }
      await fs.mkdir(options.stateDirectory, { recursive: true })
      await fs.writeFile(tmp, JSON.stringify(payload), 'utf8')
      await fs.rename(tmp, file)
    },
    resolveSession,
    expandTarget,
    suppressDelivery: async (target, row) => {
      if (!registrations || !target.includes('#')) return false
      const sessionId = target.slice(target.indexOf('#') + 1)
      return registrations.ownsMessage(sessionId, row.messageId)
    },
    send,
    fetchRecent: async (since, limit) => {
      const raw = await chatFetch(transport, `/messages/recent?since=${since}&limit=${limit}`, { method: 'GET' })
      const parsed = JSON.parse(raw)
      return Array.isArray(parsed?.messages) ? parsed.messages : []
    },
    fetchReadCursor: async (role, product = transport.product) => {
      const raw = await chatFetch(
        transport,
        `/messages/read-cursor?role=${encodeURIComponent(role)}&product=${encodeURIComponent(product || transport.product)}`,
        { method: 'GET' },
      )
      return JSON.parse(raw)
    },
    escalate: async (text, coordinator, product = transport.product) => {
      await chatFetch(transport, '/messages/send', {
        method: 'POST',
        body: JSON.stringify({ correlationToken: randomUUID(), product, role: options.systemRole, to: `@${coordinator}@${product}`, text }),
      })
    },
  })

  // ===== SSE primary (ADR-001 / BE-173: адаптер активирован, polling — fallback) =====
  const sseEnabled = options.sse?.enabled !== false
  const sseProduct = options.product || transport.product
  // Отдельное состояние: pending SSE не смешивается с pending polling-доставки.
  const sseState = sseEnabled
    ? new PushState({
        file: `${stateFile}.sse`,
        role: options.role || '',
        product: sseProduct,
        logger,
        fs,
      })
    : undefined
  let sseAdapter
  if (sseEnabled && sseState) {
    sseAdapter = new SseNotificationAdapter({
      state: sseState,
      expectedProduct: sseProduct,
      product: sseProduct,
      logger,
      maxAttempts: options.maxAttempts,
      pendingTtlMs: options.pendingTtlMs,
      // S3: событие может опередить проекцию — адаптер ретраит inbox, потом будит.
      inboxFn: async () => {
        const scope = await getScope()
        if (!scope) return { storeVersion: 0, readUpTo: 0, messages: [] }
        const raw = await chatFetch(
          transport,
          `/messages/inbox?role=${encodeURIComponent(scope.role)}&product=${encodeURIComponent(scope.product)}`,
          { method: 'GET' },
          scope.role,
          scope.product,
        )
        return JSON.parse(raw)
      },
      // Доставку/дедуп/очередь держит ChatPush: SSE-событие лишь будит проход.
      followup: async () => {
        void push.pollNow()
        return true
      },
    })
  }
  let sseAbort
  let sseWatchdog
  let sseReconnectTimer
  let sseStarted = false
  let sseLastChunkAt = 0
  let sseEnsureTimer

  const stopSse = () => {
    sseStarted = false
    registrySseStarted = false
    registryAbort?.abort()
    registryAbort = undefined
    sseAbort?.abort()
    sseAbort = undefined
    if (sseReconnectTimer) {
      clearTimeout(sseReconnectTimer)
      sseReconnectTimer = undefined
    }
    if (sseWatchdog) {
      clearInterval(sseWatchdog)
      sseWatchdog = undefined
    }
    if (sseEnsureTimer) {
      clearInterval(sseEnsureTimer)
      sseEnsureTimer = undefined
    }
    push.resumePolling()
  }

  const startSse = () => {
    if (!sseAdapter) {
      logger.warn?.('[chat-sse] адаптер не создан: sse.disabled в конфиге плагина')
      return
    }
    if (sseStarted || push.stopped) {
      logger.info?.(`[chat-sse] старт пропущен started=${sseStarted} stopped=${push.stopped}`)
      return
    }
    sseStarted = true
    logger.info?.(`[chat-sse] старт url=${transport.baseUrl}/notifications/stream product=${sseProduct}`)
    sseAbort = new AbortController()
    const signal = sseAbort.signal
    sseLastChunkAt = Date.now()
    sseWatchdog = setInterval(() => {
      if (Date.now() - sseLastChunkAt > options.sse.staleMs) sseAbort?.abort()
    }, Math.max(1000, Math.floor(options.sse.staleMs / 3)))
    sseWatchdog?.unref?.()

    const loop = async () => {
      try {
        await sseState.load()
      } catch (error) {
        logger.warn?.('[chat-sse] состояние не загружено:', error?.message ?? error)
      }
      while (sseStarted && !signal.aborted && !push.stopped) {
        try {
          const token = await resolveToken(transport, '@service', sseProduct)
          const response = await fetch(
            `${transport.baseUrl}/notifications/stream?product=${encodeURIComponent(sseProduct)}`,
            {
              headers: {
                Accept: 'text/event-stream',
                ...(token ? { Authorization: `Bearer ${token}` } : {}),
                ...(sseAdapter.lastEventId ? { 'Last-Event-ID': sseAdapter.lastEventId } : {}),
              },
              signal,
            },
          )
          if (!response.ok) throw new Error(`SSE ${response.status}`)
          const reader = response.body?.getReader?.()
          if (!reader) throw new Error('SSE: тело потока недоступно')
          logger.info?.('[chat-sse] поток открыт, polling пауза')
          sseLastChunkAt = Date.now()
          // S1: поток жив — steady-state polling не нужен.
          push.pausePolling()
          const decoder = new TextDecoder()
          while (sseStarted && !signal.aborted) {
            const { done, value } = await reader.read()
            if (done) break
            sseLastChunkAt = Date.now()
            const text = decoder.decode(value, { stream: true })
            if (text) {
              for (const frame of parseSseFrames(text)) {
                if (!frame.event?.startsWith('chat.agent-')) continue
                try {
                  applyRegistryEvent(JSON.parse(frame.data))
                } catch {
                  // Битый кадр не должен ронять поток; следующий resync восстановит реестр.
                }
              }
              await sseAdapter.handleChunk(text)
            }
          }
        } catch (error) {
          if (signal.aborted || push.stopped) return
          logger.warn?.('[chat-sse] поток недоступен, fallback на polling:', error?.message ?? error)
          // R3: обрыв SSE → один resync полного реестра, затем reconnect с Last-Event-ID.
          await seedRegistry()
        } finally {
          // S2: без SSE поллинг снова активен; дубли режет state ChatPush по messageId.
          push.resumePolling()
        }
        if (!sseStarted || signal.aborted || push.stopped) return
        await new Promise((resolve) => {
          sseReconnectTimer = setTimeout(resolve, options.sse.reconnectMs)
          sseReconnectTimer?.unref?.()
        })
      }
    }
    void loop()
  }

  let registrySseStarted = false
  let registryAbort
  let registryBuffer = ''
  // ADR-005: второй стрим — registry-события отдельного BC-Agents.
  const startRegistrySse = () => {
    if (!options.sse.agentsUrl || registrySseStarted || push.stopped) return
    registrySseStarted = true
    registryAbort = new AbortController()
    const signal = registryAbort.signal
    const loop = async () => {
      while (registrySseStarted && !signal.aborted && !push.stopped) {
        try {
          const token = await resolveToken(transport, '@service', sseProduct)
          const response = await fetch(
            `${options.sse.agentsUrl}/notifications/stream?product=${encodeURIComponent(sseProduct)}`,
            {
              headers: {
                Accept: 'text/event-stream',
                ...(token ? { Authorization: `Bearer ${token}` } : {}),
              },
              signal,
            },
          )
          if (!response.ok) throw new Error(`registry SSE ${response.status}`)
          const reader = response.body?.getReader?.()
          if (!reader) throw new Error('registry SSE: тело потока недоступно')
          logger.info?.('[chat-registry] SSE открыт')
          const decoder = new TextDecoder()
          while (registrySseStarted && !signal.aborted) {
            const { done, value } = await reader.read()
            if (done) break
            registryBuffer += decoder.decode(value, { stream: true }).replace(/\r\n/g, '\n')
            let boundary
            while ((boundary = registryBuffer.indexOf('\n\n')) >= 0) {
              const frame = registryBuffer.slice(0, boundary)
              registryBuffer = registryBuffer.slice(boundary + 2)
              let event = ''
              let data = ''
              for (const line of frame.split('\n')) {
                if (line.startsWith('event:')) event = line.slice(6).trim()
                else if (line.startsWith('data:')) data += line.slice(5).trim()
              }
              if (!event.startsWith('chat.agent-') || !data) continue
              try {
                applyRegistryEvent(JSON.parse(data))
              } catch {
                // Битый кадр восстановится resync-ом.
              }
            }
          }
        } catch (error) {
          if (signal.aborted || push.stopped) return
          logger.warn?.('[chat-registry] SSE недоступен, resync:', error?.message ?? error)
          await seedRegistry()
        }
        if (!registrySseStarted || signal.aborted || push.stopped) return
        await new Promise((resolve) => {
          const timer = setTimeout(resolve, options.sse.reconnectMs)
          timer?.unref?.()
        })
      }
    }
    void loop()
  }

  const heartbeatFile = path.join(options.stateDirectory, `${safeSessionId}.heartbeat.json`)
  const removeHeartbeat = async () => {
    await fs.unlink(heartbeatFile).catch((error) => {
      if (error?.code !== 'ENOENT') logger.warn('[chat-push] heartbeat cleanup:', error?.message ?? error)
    })
  }
  const originalStart = push.start.bind(push)
  push.start = async () => {
    // H2: crash без dispose не оставляет STALE от предыдущего процесса.
    await removeHeartbeat()
    // ADR-005: seed реестра один раз перед SSE; дальше инкремент событиями.
    await seedRegistry()
    let started
    try {
      started = await originalStart()
    } finally {
      // SSE не должен зависеть от успеха первого poll: запускаем в любом случае.
      startSse()
      startRegistrySse()
    }
    // Страховка после ребута/реконсиляции: если поток так и не открылся — пробуем снова.
    sseEnsureTimer = setInterval(() => {
      if (!push.stopped && !sseStarted && sseAdapter) startSse()
    }, 30000)
    sseEnsureTimer?.unref?.()
    return started
  }
  const originalStop = push.stop.bind(push)
  push.stop = async () => {
    stopSse()
    await originalStop()
    // H1: остановленный мост не оставляет файл, absent ≠ авария.
    await removeHeartbeat()
  }

  return push
}

/**
 * Сообщение пользователя с новым id. Фабрика берётся из dsh-llm; если пакет
 * недоступен из каталога плагина (локальная link-установка), собирается здесь —
 * форма та же: `{ id, role: 'user', content, source }`.
 */
let createUserMessageFactory
async function createUserMessage(text) {
  if (!createUserMessageFactory) {
    try {
      const loaded = await import('@deepseek-ai/dsh-llm')
      if (typeof loaded.createUserMessage === 'function') createUserMessageFactory = loaded.createUserMessage
    } catch {
      createUserMessageFactory = undefined
    }
    if (!createUserMessageFactory) {
      createUserMessageFactory = (input) => Object.freeze({ ...input, id: randomUUID(), role: 'user' })
    }
  }
  return createUserMessageFactory({ content: [{ type: 'text', text }], source: { kind: 'user' } })
}

function archivedSessionIds(ctx) {
  try {
    return ctx.get('workspaceRegistry')?.archivedSessionIds ?? []
  } catch {
    return []
  }
}

/** Логгер Harness плюс необязательная запись в файл (у DSH нет своего лог-файла). */
function makeLogger(ctx, logFile) {
  let base
  try {
    base = typeof ctx.logger === 'function' ? ctx.logger('chat-loop') : ctx.logger
  } catch {
    base = undefined
  }
  const writeLine = (levelName, args) => {
    if (!logFile) return
    try {
      fs.appendFile(logFile, `${new Date().toISOString()} ${levelName} ${args.join(' ')}\n`, 'utf8').catch(() => {})
    } catch {
      /* файл лога не критичен: мост должен работать и без него */
    }
  }
  const level = (levelName, fallback) => {
    const method = base?.[levelName]
    return (...args) => {
      writeLine(levelName, args.map((arg) => (typeof arg === 'string' ? arg : safeStringify(arg))))
      if (typeof method === 'function') return method(...args)
      return fallback('[chat-push]', ...args)
    }
  }
  return {
    debug: level('debug', console.debug ?? console.log),
    info: level('info', console.log),
    warn: level('warn', console.warn),
    error: level('error', console.error),
  }
}

function safeStringify(value) {
  try {
    return JSON.stringify(value)
  } catch {
    return String(value)
  }
}
