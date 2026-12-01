// @local/chat-loop-delivery — пуш-доставка чата петли.
//
// Poller (по умолчанию раз в pollMs=60с) для каждой роли из roles.json:
//   GET {baseUrl}/messages/inbox?role=@X
// Новые сообщения (дедуп по messageId в seen-store с TTL pendingTtlHours)
// доставляются в привязанную сессию: ctx.agents.get(sessionId) → если жив —
// agent.followup(createUserMessage(...)) (агент просыпается на ближайшем шаге);
// если сессия закрыта — pending-очередь (TTL), доставится при открытии.
// seen-хранилище: файл delivery-seen.json рядом с roles.json (атомарная запись).
//
// Решение @LM 2026-12-01: порог «4 круга / 30 мин» файловой эпохи к дымовому
// тестированию API неприменим — throttleExemptRoles (@DO/@TE) доставляются
// без лимита на период live-приёмки.
//
// Безопасный дефолт: roles.json отсутствует/пуст → poller простаивает.

import { mkdir, readFile, rename, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createUserMessage } from '@deepseek-ai/dsh-llm';

const PLUGIN_DIR = path.dirname(fileURLToPath(import.meta.url));

const DEFAULTS = {
  enabled: true,
  baseUrl: 'http://127.0.0.1:18090',
  pollMs: 60000,
  rolesFile: '',
  pendingTtlHours: 6,
  timeoutMs: 15000,
  throttle: {
    maxPerWindow: 4,
    windowMs: 1800000,
    throttleExemptRoles: ['@DO', '@TE'],
  },
}

function truncate(s, max = 1200) {
  const t = String(s ?? '')
  return t.length <= max ? t : t.slice(0, max) + `… (+${t.length - max})`
}

class JsonStore {
  constructor(file) { this.file = file; this.cache = undefined }
  async load() {
    if (this.cache) return this.cache
    try { this.cache = JSON.parse(await readFile(this.file, 'utf8')) } catch { this.cache = {} }
    return this.cache
  }
  async save(obj) {
    await mkdir(path.dirname(this.file), { recursive: true })
    const tmp = `${this.file}.${process.pid}.tmp`
    await writeFile(tmp, JSON.stringify(obj, null, 2), 'utf8')
    await rename(tmp, this.file)
    this.cache = obj
  }
}

export const name = 'chat-loop-delivery'
export const inject = ['agents']

export function apply(ctx, config) {
  const cfg = {
    ...DEFAULTS,
    ...(config ?? {}),
    throttle: { ...DEFAULTS.throttle, ...(config?.throttle ?? {}) },
  }
  const log = (m) => ctx.logger?.info?.(`[chat-loop-delivery] ${m}`) ?? console.log(`[chat-loop-delivery] ${m}`)
  const warn = (m) => ctx.logger?.warn?.(`[chat-loop-delivery] ${m}`) ?? console.warn(`[chat-loop-delivery] ${m}`)

  if (!cfg.enabled) { log('disabled — poller не запускается'); return }

  const rolesFile = cfg.rolesFile || path.join(PLUGIN_DIR, 'chat-delivery.roles.json')
  const seenFile = rolesFile.replace(/\.json$/, '') + '.seen.json'
  const pendingFile = rolesFile.replace(/\.json$/, '') + '.pending.json'
  const roles = new JsonStore(rolesFile)
  const seen = new JsonStore(seenFile)
  const pending = new JsonStore(pendingFile)

  let fetching = false
  async function pollOnce() {
    if (fetching) return
    fetching = true
    try {
      const bindings = await roles.load()
      const roleEntries = Object.entries(bindings ?? {}).filter(([k, v]) => k.startsWith('@') && v?.sessionId)
      if (roleEntries.length === 0) return

      const now = Date.now()
      const seenData = await seen.load()
      const pendingData = await pending.load()
      const ttlMs = cfg.pendingTtlHours * 3600_000

      for (const [role, binding] of roleEntries) {
        let raw
        try {
          const res = await fetch(`${cfg.baseUrl}/messages/inbox?role=${encodeURIComponent(role)}`, {
            signal: AbortSignal.timeout(cfg.timeoutMs),
          })
          if (!res.ok) { warn(`${role}: inbox http ${res.status}`); continue }
          raw = await res.text()
        } catch (e) {
          warn(`${role}: inbox недоступен (${truncate(String(e?.message ?? e), 120)})`)
          continue
        }

        let messages = []
        try { messages = JSON.parse(raw)?.messages ?? [] } catch { warn(`${role}: inbox ответ не JSON`); continue }

        const live = ctx.agents.get(binding.sessionId)?.agent ?? ctx.agents.get(binding.sessionId)

        // pending: доставить, если сессия открылась
        const queue = pendingData[role]?.messages ?? []
        pendingData[role] = pendingData[role] ?? { messages: [] }
        pendingData[role].messages = queue.filter((p) => now - p.at < ttlMs)

        for (const m of messages) {
          if (seenData[m.messageId]) continue
          seenData[m.messageId] = now
          if (m.from === role) continue // сам себе не доставляем
          const line = `[chat] ${m.from}${Array.isArray(m.to) && m.to.length ? ` → ${m.to.join(', ')}` : ''}: ${m.text} (${m.messageId})`
          pendingData[role].messages.push({ messageId: m.messageId, text: line, at: now })
        }

        // доставка: живая сессия — followup; throttle для не-исключённых ролей
        const sent = []
        const left = []
        let deliveredCount = 0
        for (const p of pendingData[role].messages) {
          const exempt = (cfg.throttle.throttleExemptRoles ?? []).includes(role)
          if (!exempt && deliveredCount >= cfg.throttle.maxPerWindow) { left.push(p); continue }
          if (!live) { left.push(p); continue }
          live.followup?.({
            ...createUserMessage({ content: [{ type: 'text', text: p.text }], source: { kind: 'user' } }),
          }) ?? warn(`${role}: followup недоступен — сообщение остаётся в pending`)
          sent.push(p)
          deliveredCount++
        }
        pendingData[role].messages = left

        // чистка seen-хранилища (TTL)
        for (const [id, at] of Object.entries(seenData)) {
          if (now - at > ttlMs) delete seenData[id]
        }
      }

      await seen.save(seenData)
      await pending.save(pendingData)
    } finally {
      fetching = false
    }
  }

  const timer = setInterval(() => { pollOnce().catch((e) => warn(`poll: ${truncate(String(e?.message ?? e), 200)}`)) }, Math.max(5000, cfg.pollMs))
  pollOnce().catch((e) => warn(`первый poll: ${truncate(String(e?.message ?? e), 200)}`))

  return () => {
    clearInterval(timer)
    log('poller остановлен')
  }
}
