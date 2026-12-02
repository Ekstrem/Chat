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
   * @param {() => Promise<number>} deps.fetchLastTimestamp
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
    this.fetchLastTimestamp = deps.fetchLastTimestamp;
    this.resolveSession = deps.resolveSession;
    this.send = deps.send;
    this.escalate = deps.escalate;
    /** Опционально: проверка серверного inbox (п.4 требований плагина). */
    this.fetchInbox = deps.fetchInbox;
    this.expandTarget = deps.expandTarget ?? (async (tag) => [tag]);
    this.suppressDelivery = deps.suppressDelivery ?? (async () => false);
    this.now = deps.now ?? (() => Date.now());
    this.timer = undefined;
    this.stopped = true;
    this.running = false;
    /** Когда последний раз писали в лог про одно и то же, чтобы не спамить каждый проход. */
    this.loggedAt = new Map();
  }

  async start() {
    await this.state.load();
    this.stopped = false;
    await this.safePoll();
    this.schedule();
    return this;
  }

  stop() {
    this.stopped = true;
    if (this.timer) {
      clearTimeout(this.timer);
      this.timer = undefined;
    }
  }

  schedule() {
    if (this.stopped) return;
    this.timer = setTimeout(async () => {
      await this.safePoll();
      this.schedule();
    }, this.options.pollMs);
    // Не держим процесс живым только из-за опроса.
    this.timer?.unref?.();
  }

  /** Ошибка одного прохода не должна убивать мост. */
  async safePoll() {
    if (this.running) return { skipped: true };
    this.running = true;
    try {
      return await this.poll();
    } catch (error) {
      this.logger.error?.('[chat-push] проход упал', String(error?.stack ?? error));
      return { failed: true };
    } finally {
      this.running = false;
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
   * Новые сообщения ленты после курсора.
   *
   * Сервис читает строго `timestamp > since`, а две команды могут получить одну
   * метку (миллисекунда). Поэтому спрашиваем на единицу раньше и отбрасываем
   * уже виденное по id — иначе второе сообщение той же метки терялось бы.
   */
  async readFresh() {
    if (this.state.cursor <= 0 && this.options.history === 'skip') {
      // История в ленте — «что уже было», а не «что случилось»: иначе первый запуск
      // будил бы роли всей прошлой перепиской. Пока метка не получена (туннель лежит),
      // ленту не читаем — иначе после подъёма сервиса ушла бы вся история. Этот
      // проход пропускаем целиком, а сообщения на самой метке курсора считаем
      // историей и в следующем (их id мосту ещё не известны).
      if (!(await this.armCursor())) return [];
      this.justArmed = true;
    }
    const cursor = this.state.cursor;
    const since = cursor > 0 ? cursor - 1 : 0;
    const rows = await this.fetchRecent(since, this.options.limit);
    const ordered = [...(rows ?? [])]
      .filter((row) => row && row.messageId != null)
      .sort((left, right) => (Number(left.timestamp) || 0) - (Number(right.timestamp) || 0));
    const edge = [];
    const fresh = [];
    let latest = cursor;

    for (const row of ordered) {
      const id = String(row.messageId);
      const timestamp = Number(row.timestamp) || 0;
      if (this.state.isSeen(id)) {
        if (timestamp > latest) latest = timestamp;
        if (timestamp === latest) edge.push(id);
        continue;
      }
      if (this.justArmed && timestamp <= cursor) {
        this.state.remember(id);
        continue;
      }
      this.state.remember(id);
      if (timestamp > latest) {
        latest = timestamp;
        edge.length = 0;
      }
      if (timestamp === latest) edge.push(id);
      fresh.push(row);
    }

    if (latest !== cursor || edge.length > 0) this.state.setCursor(latest, edge);
    this.justArmed = false;
    return fresh;
  }

  /** Установить курсор на последнюю метку ленты. `false` — метка недоступна. */
  async armCursor() {
    try {
      const latest = Number(await this.fetchLastTimestamp()) || 0;
      this.state.setCursor(latest, []);
      return true;
    } catch (error) {
      this.logOnce('arm', 60000, () =>
        this.logger.warn?.('[chat-push] последняя метка ленты не получена — история пропущена не будет', String(error?.message ?? error)),
      );
      return false;
    }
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

      // Пара уже отправлена координатору — не подливаем масла, пока идёт разбор.
      if (this.isFrozen(items, target, now)) continue;

      const reason = this.overLimit(items, target, now);
      if (reason) {
        await this.escalatePair(target, items, reason);
        escalated += 1;
        continue;
      }

      if (await this.deliverBatch(target, items)) delivered += 1;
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

    // Двойная модель: перед доставкой проверяем, не прочитала ли роль через MCP.
    if (this.options.deduplicateWithInbox && typeof this.fetchInbox === 'function') {
      const alreadyRead = await this.wasReadViaInbox(
        roleOfTarget(target), productOfTarget(target), items);
      if (alreadyRead) {
        this.closeItems(items);
        this.logger.info?.(`[chat-push] → ${target}: роль уже прочитала через MCP, доставка пропущена`);
        return true;
      }
    }

    if (this.options.dryRun) {
      this.logger.info?.(`[chat-push][dry-run] → ${target} (${sessionId}): ${preview(text)}`);
      this.closeItems(items);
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

    this.closeItems(items);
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

  /** Проверка: прочитала ли роль эти сообщения через MCP-инбокс. */
  async wasReadViaInbox(role, product, items) {
    try {
      const inbox = await this.fetchInbox(role, product);
      if (!inbox || !Array.isArray(inbox) || inbox.length === 0) {
        return true; // инбокс пуст — роль всё прочитала
      }
      const pendingIds = new Set(items.map((item) => item.key));
      const inInbox = inbox.some((msg) => pendingIds.has(String(msg.messageId)));
      return !inInbox; // если наших сообщений нет в инбоксе — уже прочитаны
    } catch {
      // Ошибка проверки не должна блокировать доставку — пропускаем.
      return false;
    }
  }

  closeItems(items) {
    for (const item of items) {
      this.state.drop(item.key, item.target);
      this.state.recordDelivery(item.from || 'unknown', item.target);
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
