// @local/chat-loop — инструменты петли поверх HTTP API Chat-микросервиса.
// Профиль: BudgetCqrs (Command+Query в одном процессе). Транспорт: HTTP,
// по умолчанию локальный SSH-туннель 127.0.0.1:18090 → prod loopback:8090.
// Роль отправителя/читателя — обязательный параметр тулз: один профиль DSH
// обслуживает все роли петли, роль агент передаёт сам (инструктируется в
// своём пресете). Сервис отдаёт только адресованное и новое для инбокса
// (курсор на стороне сервиса), поэтому отдельного «прочитано» в v1 нет.

const MAX_TEXT = 400

function truncate(text, max = MAX_TEXT) {
  const s = String(text ?? '')
  return s.length <= max ? s : s.slice(0, max) + `… (+${s.length - max} символов)`
}

async function chatFetch(config, path, init) {
  const response = await fetch(config.baseUrl + path, {
    ...init,
    signal: AbortSignal.timeout(config.timeoutMs),
    headers: { 'Content-Type': 'application/json', ...(init?.headers ?? {}) },
  })
  const body = await response.text()
  if (!response.ok) {
    throw new Error(`chat api ${response.status}: ${truncate(body, 600)}`)
  }
  return body
}

function parseMessages(raw, maxItems = 20) {
  let parsed
  try {
    parsed = JSON.parse(raw)
  } catch {
    return truncate(raw)
  }
  const messages = Array.isArray(parsed?.messages) ? parsed.messages : []
  const shown = messages.slice(0, maxItems)
  const lines = shown.map((m) => {
    const to = Array.isArray(m.to) && m.to.length > 0 ? ` → ${m.to.join(', ')}` : ''
    return `[${new Date(Number(m.timestamp)).toISOString()}] ${m.from}${to}: ${truncate(m.text, 200)} (${m.messageId})`
  })
  if (messages.length > shown.length) lines.push(`… ещё ${messages.length - shown.length} сообщений`)
  if (lines.length === 0) lines.push('сообщений нет')
  return lines.join('\n')
}

function buildTools(config) {
  return [
    {
      name: 'chat_send',
      description:
        'Отправить сообщение в чат петли (продукт Chat). Сообщение адресовано одной роли или списку через " + ". '
        + 'Инварианты проверяет сервис: при нарушении вернёт 400 со списком причин, запись не пройдёт. '
        + 'Возвращает messageId подтверждения.',
      parameters: {
        role: { type: 'string', required: true, description: 'Твоя роль-отправитель в петле, например "@DO" или "@LM".' },
        to: { type: 'string', required: true, description: 'Адресат: "@BE" или несколько через " + ": "@DO + @TE".' },
        text: { type: 'string', required: true, description: 'Текст сообщения (UTF-8). Одна строка без переносов.' },
      },
      output: {
        schema: {
          type: 'object',
          additionalProperties: false,
          properties: {
            sent: { type: 'boolean', required: true },
            messageId: { type: 'string' },
            detail: { type: 'string' },
          },
        },
        render: (_args, value) => [{ type: 'text', text: value.detail }],
      },
      async execute(args) {
        const raw = await chatFetch(config, '/messages/send', {
          method: 'POST',
          body: JSON.stringify({ product: config.product, role: args.role, to: args.to, text: args.text }),
        })
        const parsed = JSON.parse(raw)
        if (parsed?.success === true) {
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
        role: { type: 'string', required: true, description: 'Твоя роль-получатель, например "@LM". Возвращается только адресованное этой роли.' },
      },
      output: {
        schema: {
          type: 'object',
          additionalProperties: false,
          properties: { detail: { type: 'string', required: true } },
        },
        render: (_args, value) => [{ type: 'text', text: value.detail }],
      },
      async execute(args) {
        const raw = await chatFetch(config, `/messages/inbox?role=${encodeURIComponent(args.role)}`, { method: 'GET' })
        return { detail: truncate(`инбокс ${args.role}:\n${parseMessages(raw)}`, 3000) }
      },
    },
    {
      name: 'chat_recent',
      description:
        'Прочитать последние сообщения чата петли (общая лента, все роли) — контекст обсуждения. '
        + 'Инбокс с фильтром по адресату — tool chat_inbox.',
      parameters: {
        limit: { type: 'number', description: 'Сколько последних сообщений вернуть (по умолчанию 10).' },
      },
      output: {
        schema: {
          type: 'object',
          additionalProperties: false,
          properties: { detail: { type: 'string', required: true } },
        },
        render: (_args, value) => [{ type: 'text', text: value.detail }],
      },
      async execute(args) {
        const limit = Number.isFinite(args.limit) && args.limit > 0 ? Math.min(Math.trunc(args.limit), 50) : 10
        const raw = await chatFetch(config, `/messages/recent?limit=${limit}`, { method: 'GET' })
        return { detail: truncate(`последние сообщения:\n${parseMessages(raw, limit)}`, 3000) }
      },
    },
  ]
}

export const name = 'chat-loop'
export const inject = ['tools']

/** @type {import('@deepseek-ai/schemastery').Schema} */
export const Config = undefined

export function apply(ctx, config) {
  const merged = {
    baseUrl: config?.baseUrl ?? 'http://127.0.0.1:18090',
    product: config?.product ?? 'Chat',
    timeoutMs: Number.isFinite(config?.timeoutMs) ? config.timeoutMs : 15000,
  }
  const unregisters = buildTools(merged).map((tool) => ctx.tools.register(tool))
  return () => { for (const unregister of unregisters) unregister() }
}
