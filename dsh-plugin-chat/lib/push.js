/**
 * Push-мост «Chat MS → сессии ролей».
 *
 * Один проход: прочитать новые сообщения ленты (`/messages/recent` после курсора),
 * поставить адресованным в очередь и доставить пачкой в сессию роли. Логика
 * намеренно не знает ни про DSH, ни про HTTP: `fetchRecent`, `resolveSession`,
 * `send` и `escalate` приходят снаружи, поэтому маршрутизацию можно проверить
 * тестом без поднятого Harness.
 *
 * Модель та же, что у dsh-loopmaker, только источник — микросервис, а не файлы.
 */

const PREVIEW = 120;

const preview = (text) => {
  const value = String(text ?? '');
  return value.length <= PREVIEW ? value : `${value.slice(0, PREVIEW - 1)}…`;
};

/** Тег роли: `@DO` → `DO`. */
export function tagOf(value) {
  return String(value ?? '').trim().replace(/^@/, '').toUpperCase();
}

export function render(template, vars) {
  return String(template ?? '').replace(/\{(\w+)\}/g, (_, key) => String(vars[key] ?? ''));
}

export class ChatPush {
  /**
   * @param {object} deps
   * @param {object} deps.options нормализованный конфиг (см. `normalizeOptions` в index.js)
   * @param {{info: Function, warn: Function, error: Function, debug?: Function}} deps.logger
   * @param {import('./state.js').PushState} deps.state
   * @param {(since: number, limit: number) => Promise<Array<object>>} deps.fetchRecent
   * @param {(role: string, product: string) => Promise<{lastReadAt?: number | null}>} deps.fetchReadCursor
   * @param {() => Promise<{role: string, product: string} | undefined>} [deps.getScope]
   * @param {(tag: string) => Promise<string | undefined>} deps.resolveSession
   * @param {(sessionId: string, text: string) => Promise<void>} deps.send
   * @param {(text: string, to: string) => Promise<void>} deps.escalate
   * @param {() => number} [deps.now]
   */
  constructor(deps) {
    this.options = deps.options;
    this.logger = deps.logger;
    this.state = deps.state;
    this.now = deps.now ?? (() => Date.now());
    // Журнал доставки и очередь считают время теми же часами, что и мост.
    this.state.now = this.now;
    this.fetchRecent = deps.fetchRecent;
    this.fetchReadCursor = deps.fetchReadCursor;
    this.heartbeat = deps.heartbeat ?? (async () => {});
    this.getScope = deps.getScope ?? (async () => undefined);
    this.resolveSession = deps.resolveSession;
    this.send = deps.send;
    this.escalate = deps.escalate;
    /** Канонический серверный маркер last_read; inbox здесь запрещён. */
    this.expandTarget = deps.expandTarget ?? (async (tag) => [tag]);
    this.suppressDelivery = deps.suppressDelivery ?? (async () => false);
    this.now = deps.now ?? (() => Date.now());
    this.timer = undefined;
    this.stopped = true;
    this.stopRequested = false;
    this.pollingPaused = false;
    this.running = false;
    this.inFlight = undefined;
    /** Когда последний раз писали в лог про одно и то же, чтобы не спамить каждый проход. */
    this.loggedAt = new Map();
  }

  async start() {
    await this.state.load();
    this.stopped = false;
    this.stopRequested = false;
    this.pollingPaused = false;
    await this.safePoll();
    this.schedule();
    return this;
  }

  /** Немедленный проход (SSE-событие); in-flight коалессируется. */
  pollNow() {
    if (this.stopRequested) return { skipped: true };
    return this.safePoll();
  }

  /** S1: при живом SSE steady-state таймер не крутится. */
  pausePolling() {
    this.pollingPaused = true;
    if (this.timer) {
      clearTimeout(this.timer);
      this.timer = undefined;
    }
  }

  /** S2: SSE недоступен — возвращаем поллинг как fallback. */
  resumePolling() {
    this.pollingPaused = false;
    if (!this.stopped) this.schedule();
  }

  async stop() {
    this.stopped = true;
    this.stopRequested = true;
    if (this.timer) {
      clearTimeout(this.timer);
      this.timer = undefined;
    }
    // H1: «остановлен» означает, что текущий poll завершён и больше никто не запишет heartbeat.
    if (this.inFlight) await this.inFlight;
  }

  schedule() {
    if (this.stopped || this.pollingPaused) return;
    this.timer = setTimeout(async () => {
      await this.safePoll();
      this.schedule();
    }, this.options.pollMs);
    // Не держим процесс живым только из-за опроса.
    this.timer?.unref?.();
  }

  /** Ошибка одного прохода не должна убивать мост. */
  async safePoll() {
    if (this.inFlight) return { skipped: true };
    this.running = true;
    const task = (async () => {
      let outcome;
      try {
        outcome = await this.poll();
        return outcome;
      } catch (error) {
        outcome = { failed: true };
        this.logger.error?.('[chat-push] проход упал', String(error?.stack ?? error));
        return outcome;
      } finally {
        this.running = false;
        if (!this.stopRequested) {
          try {
            await this.heartbeat({ ok: !outcome?.failed });
          } catch (error) {
            this.logOnce('heartbeat', 60000, () =>
              this.logger.warn?.('[chat-push] heartbeat не записан', String(error?.message ?? error)),
            );
          }
        }
      }
    })();
    this.inFlight = task;
    try {
      return await task;
    } finally {
      if (this.inFlight === task) this.inFlight = undefined;
    }
  }

  async poll() {
    const stats = { fetched: 0, fresh: 0, enqueued: 0, delivered: 0, escalated: 0, pending: 0 };
    const rows = await this.readFresh();
    stats.fetched = rows.length;

    for (const row of rows) {
      stats.fresh += 1;
      for (const role of this.targetsFor(row.to, row.from, row.product)) {
        for (const target of await this.expandTarget(role, row)) {
          if (await this.suppressDelivery(target, row)) continue;
          if (
            this.state.enqueue({
              key: String(row.messageId),
              target,
              from: tagOf(row.from),
              product: String(row.product ?? ''),
              targetProduct: productOfTarget(target),
              text: String(row.text ?? ''),
              ts: Number(row.timestamp) || 0,
              firstAt: this.now(),
            })
          ) {
            stats.enqueued += 1;
          }
        }
      }
    }

    const result = await this.retryPending();
    stats.delivered = result.delivered;
    stats.escalated = result.escalated;
    stats.pending = result.left;
    // Один сброс на проход, а не на каждое сообщение.
    await this.state.flush();
    return stats;
  }

  /**
   * Непрочитанные сообщения для текущей (product, role) сессии.
   * Маркер всегда приходит из Chat MS; локального cursor/edge/seen нет.
   */
  async readFresh() {
    const scope = await this.getScope();
    let lastReadAt = 0;
    if (scope && typeof this.fetchReadCursor === 'function') {
      try {
        const cursor = await this.fetchReadCursor(scope.role, scope.product);
        lastReadAt = Number(cursor?.lastReadAt) || 0;
      } catch {
        // Маркер временно недоступен: читаем ленту и не создаём локальный заменитель.
        lastReadAt = 0;
      }
    }
    const since = Math.max(0, lastReadAt - 1);
    const rows = await this.fetchRecent(since, this.options.limit);
    return [...(rows ?? [])]
      .filter((row) => row && row.messageId != null && (Number(row.timestamp) || 0) > lastReadAt)
      .sort((left, right) => (Number(left.timestamp) || 0) - (Number(right.timestamp) || 0));
  }

  /** Адресаты (product, role); legacy строки раскрываются в product сообщения. */
  targetsFor(to, from, sourceProduct = '') {
    const list = Array.isArray(to) ? to : [to];
    const sender = tagOf(from);
    const targets = new Set();
    for (const raw of list) {
      let role;
      let product;
      if (raw && typeof raw === 'object') {
        role = String(raw.role ?? '');
        product = String(raw.product ?? sourceProduct);
      } else {
        const value = String(raw ?? '');
        const separator = value.lastIndexOf('@');
        if (value.startsWith('@') && separator > 0) {
          role = value.slice(0, separator);
          product = value.slice(separator + 1);
        } else if (value.toUpperCase().startsWith('ALL@')) {
          role = 'ALL';
          product = value.slice(4);
        } else {
          role = value;
          product = String(sourceProduct ?? '');
        }
      }
      const tag = tagOf(role);
      const targetProduct = product || 'Chat'; // исторические строки до product = Chat
      if (!tag) continue;
      if (tag === 'ALL') {
        if (!this.options.broadcast) continue;
        for (const candidate of Object.keys(this.options.roles ?? {})) {
          if (candidate !== sender) targets.add(`@${candidate}@${targetProduct}`);
        }
        continue;
      }
      if (!this.options.roles?.[tag]) continue;
      targets.add(`@${tag}@${targetProduct}`);
    }
    return [...targets];
  }

  /** Доставить очередь пачкой на адресата: пять сообщений за проход — один ход роли. */
  async retryPending() {
    const now = this.now();
    const byTarget = new Map();

    for (const item of this.state.pendingList()) {
      if (item.deliveredAt) {
        const delivered = byTarget.get(item.target) ?? [];
        delivered.push(item);
        byTarget.set(item.target, delivered);
        continue;
      }
      if (now - (item.firstAt ?? now) > this.options.pendingTtlMs) {
        this.logger.warn?.(
          `[chat-push] сообщение для ${item.target} устарело за ${Math.round(this.options.pendingTtlMs / 60000)} мин: ${preview(item.text)}`,
        );
        this.state.drop(item.key, item.target);
        continue;
      }
      if ((item.attempts ?? 0) >= this.options.maxAttempts) {
        this.logger.warn?.(
          `[chat-push] сообщение для ${item.target} не доставлено за ${item.attempts} попыток: ${preview(item.text)}`,
        );
        this.state.drop(item.key, item.target);
        continue;
      }
      const list = byTarget.get(item.target) ?? [];
      list.push(item);
      byTarget.set(item.target, list);
    }

    let delivered = 0;
    let escalated = 0;

    for (const [target, items] of byTarget) {
      // Дебаунс: ждём, пока пачка перестанет пополняться.
      if (this.options.batchWindowMs > 0) {
        const freshest = Math.max(...items.map((item) => item.firstAt ?? 0));
        if (now - freshest < this.options.batchWindowMs) continue;
      }

      const unread = await this.filterUnread(target, items);
      const undelivered = unread.filter((item) => !item.deliveredAt);
      if (undelivered.length === 0) continue;

      // Пара уже отправлена координатору — не подливаем масла, пока идёт разбор.
      if (this.isFrozen(undelivered, target, now)) continue;

      const reason = this.overLimit(undelivered, target, now);
      if (reason) {
        await this.escalatePair(target, undelivered, reason);
        escalated += 1;
        continue;
      }

      if (await this.deliverBatch(target, undelivered)) {
        delivered += 1;
        // Если followup уже привёл к chat_inbox, серверный маркер успел вырасти.
        await this.filterUnread(target, undelivered);
      }
    }

    return { delivered, escalated, left: this.state.pendingList().length };
  }

  pairKey(from, target) {
    return `${from || 'unknown'}->${target}`;
  }

  isFrozen(items, target, now) {
    for (const item of items) {
      const pair = this.pairKey(item.from, target);
      if (this.state.frozenUntil(pair) > now) {
        this.logOnce(`frozen:${pair}`, 60000, () =>
          this.logger.info?.(
            `[chat-push] пара ${pair} на паузе до ${new Date(this.state.frozenUntil(pair)).toISOString()} (эскалация координатору)`,
          ),
        );
        return true;
      }
    }
    return false;
  }

  /**
   * Два независимых порога: `maxHops` — кругов одной пары за `hopWindowMs`,
   * `maxPerHour` — общий потолок входящих реплик роли. Координатор из счёта
   * исключён: он по роли раздаёт задачи всем, для него это норма, а не пинг-понг.
   */
  overLimit(items, target, now) {
    const coordinator = tagOf(this.options.escalateTo);
    if (!coordinator || roleOfTarget(target) === coordinator) return undefined;
    const hopSince = now - this.options.hopWindowMs;
    for (const item of items) {
      if (item.from === coordinator) continue;
      const count = this.state.countDeliveries(item.from, target, hopSince);
      if (count >= this.options.maxHops) return { kind: 'hops', count, from: item.from };
    }
    const incoming = this.state.countIncoming(target, now - 60 * 60 * 1000);
    if (incoming >= this.options.maxPerHour) return { kind: 'budget', count: incoming, from: items[0].from };
    return undefined;
  }

  /** Передать переписку координатору и заморозить пару; сообщения остаются в очереди. */
  async escalatePair(target, items, reason) {
    const coordinator = tagOf(this.options.escalateTo);
    const reasonText =
      reason.kind === 'hops'
        ? `${reason.count} кругов за ${Math.round(this.options.hopWindowMs / 60000)} мин`
        : `${reason.count} реплик за час`;
    const text = render(this.options.escalationTemplate, {
      from: reason.from,
      to: target,
      count: items.length,
      reason: reasonText,
      messages: items.map((item) => `- [${new Date(item.ts || 0).toISOString()}] ${item.from}: ${item.text}`).join('\n'),
    });

    if (!this.options.dryRun) {
      try {
        await this.escalate(
          text,
          coordinator,
          items[items.length - 1]?.targetProduct || productOfTarget(target) || items[items.length - 1]?.product,
        );
      } catch (error) {
        this.logger.error?.('[chat-push] эскалация не отправлена', String(error?.message ?? error));
        return false;
      }
    }

    const until = this.now() + this.options.freezeMs;
    for (const item of items) this.state.freeze(this.pairKey(item.from, target), until);
    this.logger.warn?.(
      `[chat-push] ${reason.from} ↔ ${target}: ${reasonText} — передано координатору (${coordinator}), пара заморожена на ${Math.round(this.options.freezeMs / 60000)} мин`,
    );
    return true;
  }

  async deliverBatch(target, items) {
    let sessionId;
    try {
      sessionId = await this.resolveSession(target);
    } catch (error) {
      for (const item of items) this.state.attempted(item);
      this.logger.warn?.(`[chat-push] не удалось найти сессию роли ${target}`, String(error?.message ?? error));
      return false;
    }

    if (!sessionId) {
      const attempts = this.state.attemptsOf(items[0]) + 1;
      for (const item of items) this.state.attempted(item);
      if (attempts === 1 || attempts % 10 === 0) {
        this.logger.warn?.(
          `[chat-push] сессия роли ${target} («${this.titleOf(target)}») не найдена (попытка ${attempts}); ${items.length} сообщ. ждут в очереди`,
        );
      }
      return false;
    }

    const text = this.buildText(target, items);

    if (this.options.dryRun) {
      this.logger.info?.(`[chat-push][dry-run] → ${target} (${sessionId}): ${preview(text)}`);
      this.state.markDelivered(items);
      return true;
    }

    try {
      await this.send(sessionId, text);
    } catch (error) {
      if (error?.code === 'NOT_LIVE') {
        // Тред закрыт — это ожидание, а не сбой: попытки не жжём, иначе сообщение
        // сгорит раньше, чем тред откроют.
        this.logOnce(`not-live:${target}`, 60000, () =>
          this.logger.info?.(`[chat-push] ${target}: тред закрыт, ${items.length} сообщ. ждут открытия сессии`),
        );
        return false;
      }
      for (const item of items) this.state.attempted(item);
      this.logger.error?.(`[chat-push] доставка в ${target} не удалась`, String(error?.message ?? error));
      return false;
    }

    this.state.markDelivered(items);
    this.logger.info?.(
      `[chat-push] → ${target}${items.length > 1 ? ` (${items.length} сообщ.)` : ''}: ${preview(text)}`,
    );
    return true;
  }

  /** Текст, который увидит адресат. В pointer-режиме — только факт, не текст. */
  buildText(target, items) {
    const code = roleOfTarget(target);
    const products = [...new Set(items.map((item) => item.product).filter(Boolean))];
    const product = products.length > 0 ? products.join('/') : 'не указан';
    const last = items[items.length - 1];
    const ts = new Date(last.ts || 0).toISOString().replace('T', ' ').slice(0, 16);

    if (this.options.notifyStyle === 'pointer') {
      const fromLabel = [...new Set(items.map((item) => item.from).filter(Boolean))].join(', ');
      const tpl = items.length === 1
        ? this.options.pointerTemplate
        : this.options.pointerBatchTemplate;
      return render(tpl, {
        from: fromLabel,
        to: code,
        count: items.length,
        ts,
        messageId: items.length === 1 ? last.key : '',
        product,
      });
    }

    // copy (по умолчанию) — полный текст
    if (items.length === 1) {
      const [item] = items;
      return render(this.options.messageTemplate, {
        from: item.from, to: code, text: item.text, ts, messageId: item.key, product,
      });
    }
    const authors = [...new Set(items.map((item) => item.from).filter(Boolean))];
    const fromLabel = authors.length <= 3 ? authors.join(', ') : `${authors.slice(0, 3).join(', ')} +ещё ${authors.length - 3}`;
    const header = render(this.options.batchHeader, { count: items.length, from: fromLabel, to: code, product });
    const lines = items.map(
      (item) => `- [${new Date(item.ts || 0).toISOString()}] ${item.from}: ${item.text} (messageId ${item.key})`,
    );
    return `${header}\n${lines.join('\n')}`;
  }

  titleOf(tag) {
    return wantedLabel(roleOfTarget(tag), this.options);
  }

  /** Отбросить прочитанное по серверному last_read; при ошибке query доставку не блокируем. */
  async filterUnread(target, items) {
    if (typeof this.fetchReadCursor !== 'function') return items;
    try {
      const cursor = await this.fetchReadCursor(roleOfTarget(target), productOfTarget(target));
      const lastReadAt = Number(cursor?.lastReadAt) || 0;
      const unread = [];
      for (const item of items) {
        if ((Number(item.ts) || 0) <= lastReadAt) this.state.drop(item.key, item.target);
        else unread.push(item);
      }
      return unread;
    } catch {
      return items;
    }
  }

  logOnce(key, everyMs, write) {
    const now = this.now();
    if (now - (this.loggedAt.get(key) ?? 0) < everyMs) return;
    this.loggedAt.set(key, now);
    write();
  }
}

/** Роль цели без product и session suffix (`@LM@Chat#id` → `LM`). */
export function roleOfTarget(target) {
  const base = String(target).split('#')[0];
  if (base.toUpperCase().startsWith('ALL@')) return 'ALL';
  const separator = base.lastIndexOf('@');
  if (base.startsWith('@') && separator > 0) return base.slice(1, separator).toUpperCase();
  return tagOf(base);
}

/** Product адресата из target (`@LM@Chat#id` → `Chat`). */
export function productOfTarget(target) {
  const base = String(target).split('#')[0];
  if (base.toUpperCase().startsWith('ALL@')) return base.slice(4);
  const separator = base.lastIndexOf('@');
  return base.startsWith('@') && separator > 0 ? base.slice(separator + 1) : '';
}

/** Человекочитаемое имя роли для лога. */
function wantedLabel(tag, options) {
  const code = String(tag).toUpperCase();
  if (typeof options.sessions?.[code] === 'string') return options.sessions[code];
  return String(options.titleTemplate ?? '{project} | {role}')
    .replace(/\{project\}/g, options.project ?? '')
    .replace(/\{role\}/g, options.roles?.[code] ?? code)
    .replace(/\{code\}/g, code);
}
