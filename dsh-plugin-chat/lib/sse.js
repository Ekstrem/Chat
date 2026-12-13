/**
 * Чистый адаптер chat.message-addressed.v1: SSE → validation → service inbox retry
 * → per-session pending → pointer followup. DSH и HTTP здесь не импортируются:
 * транспорт, inbox и пробуждение передаются через порты.
 *
 * Pending — только очередь/результат доставки в сессию. Он не является локальным
 * представлением прочитанного: после его очистки повтор поглощается сервисным
 * InboxView (`messageId` отсутствует и `storeVersion >= version`).
 */

export const MESSAGE_ADDRESSED_V1 = 'chat.message-addressed.v1';

const DEFAULT_MAX_ATTEMPTS = 8;
const DEFAULT_BACKOFF_MS = 50;
const DEFAULT_MAX_BACKOFF_MS = 5000;
const DEFAULT_PENDING_TTL_MS = 7_200_000;

const wait = (ms) => ms > 0
  ? new Promise((resolve) => setTimeout(resolve, ms))
  : Promise.resolve();

/**
 * Инкрементальный parser SSE id/event/data. Поддерживает CRLF/CR/LF, comments,
 * многострочный data и UTF-8 байты, разделённые между chunk.
 */
export class SseFrameParser {
  constructor() {
    this.buffer = '';
    this.decoder = new TextDecoder();
    this.current = this.emptyFrame();
  }

  emptyFrame() {
    return { id: '', event: '', data: [], touched: false };
  }

  write(chunk) {
    if (chunk == null || chunk === '') return [];
    this.buffer += typeof chunk === 'string'
      ? chunk
      : this.decoder.decode(chunk, { stream: true });
    return this.drain(false);
  }

  /** Завершить поток; финальный кадр без пустой строки тоже материализуется. */
  end(chunk) {
    const frames = chunk == null || chunk === '' ? [] : this.write(chunk);
    this.buffer += this.decoder.decode();
    frames.push(...this.drain(true));
    return frames;
  }

  drain(final) {
    const frames = [];
    while (this.buffer.length > 0) {
      const match = /[\r\n]/.exec(this.buffer);
      if (!match) {
        if (!final) break;
        this.consumeLine(this.buffer);
        this.buffer = '';
        break;
      }
      // CR в конце обычного chunk может быть первой половиной CRLF.
      if (!final && match[0] === '\r' && match.index + 1 === this.buffer.length) break;
      const width = match[0] === '\r' && this.buffer[match.index + 1] === '\n' ? 2 : 1;
      const line = this.buffer.slice(0, match.index);
      this.buffer = this.buffer.slice(match.index + width);
      const frame = this.consumeLine(line);
      if (frame) frames.push(frame);
    }
    if (final && this.current.touched) frames.push(this.dispatch());
    return frames;
  }

  consumeLine(line) {
    if (line === '') return this.current.touched ? this.dispatch() : undefined;
    if (line.startsWith(':')) return undefined;

    const colon = line.indexOf(':');
    const field = colon < 0 ? line : line.slice(0, colon);
    let value = colon < 0 ? '' : line.slice(colon + 1);
    if (value.startsWith(' ')) value = value.slice(1);

    if (field === 'id') {
      this.current.id = value;
      this.current.touched = true;
    } else if (field === 'event') {
      this.current.event = value;
      this.current.touched = true;
    } else if (field === 'data') {
      this.current.data.push(value);
      this.current.touched = true;
    }
    return undefined;
  }

  dispatch() {
    const frame = {
      id: this.current.id,
      event: this.current.event,
      data: this.current.data.join('\n'),
    };
    this.current = this.emptyFrame();
    return frame;
  }
}

export function parseSseFrames(input) {
  const parser = new SseFrameParser();
  const frames = parser.write(input);
  frames.push(...parser.end());
  return frames;
}

function failure(reason, errors = []) {
  return { ok: false, reason, errors };
}

function nonEmpty(value) {
  return typeof value === 'string' && value.trim().length > 0;
}

function validLong(value) {
  return Number.isSafeInteger(value) && value >= 0;
}

function allowedProduct(actual, expected) {
  if (expected == null) return true;
  if (typeof expected === 'string') return actual === expected;
  if (Array.isArray(expected) || expected instanceof Set) return [...expected].includes(actual);
  return false;
}

/**
 * Валидировать Published Language. Неизвестные additive-поля сохраняются.
 * Возврат: { ok:true, event } | { ok:false, reason, errors }.
 */
export function validateMessageAddressedEvent(event, { expectedProduct } = {}) {
  if (!event || typeof event !== 'object' || Array.isArray(event)) {
    return failure('invalid-event', ['payload должен быть JSON object']);
  }
  if (event.eventType !== MESSAGE_ADDRESSED_V1) return failure('unknown-event-type');

  const errors = [];
  for (const field of ['eventId', 'product', 'messageId', 'from', 'to']) {
    if (!nonEmpty(event[field])) errors.push(`${field} обязателен и должен быть непустой строкой`);
  }
  for (const field of ['occurredAt', 'version']) {
    if (!validLong(event[field])) errors.push(`${field} обязателен и должен быть non-negative safe integer`);
  }
  if (!allowedProduct(event.product, expectedProduct)) errors.push(`product ${event.product} не разрешён подпиской`);
  return errors.length > 0 ? failure('invalid-event', errors) : { ok: true, event };
}

/** Разобрать data JSON и сверить SSE id/event с eventId/eventType payload. */
export function parseMessageAddressedFrame(frame, options = {}) {
  if (!frame || typeof frame !== 'object') return failure('invalid-frame');
  if (frame.event !== MESSAGE_ADDRESSED_V1) return failure('unknown-event-type');

  let event;
  try {
    event = JSON.parse(frame.data);
  } catch {
    return failure('invalid-json');
  }

  const validated = validateMessageAddressedEvent(event, options);
  if (!validated.ok) return validated;
  if (frame.id !== event.eventId) return failure('event-id-mismatch');
  if (frame.event !== event.eventType) return failure('event-type-mismatch');
  return validated;
}

/**
 * ADR-001 retry oracle. Порядок проверок намеренно: messageId → storeVersion.
 * inboxFn(event, attempt) возвращает { messages, storeVersion, readUpTo }.
 *
 * Возврат: { status:'deliver'|'skip'|'pending', attempts, deliver, inbox }.
 */
export async function retryProjection(event, inboxFn, {
  maxAttempts = DEFAULT_MAX_ATTEMPTS,
  backoffMs = DEFAULT_BACKOFF_MS,
  maxBackoffMs = DEFAULT_MAX_BACKOFF_MS,
  sleep = wait,
} = {}) {
  if (!Number.isInteger(maxAttempts) || maxAttempts < 1) throw new RangeError('maxAttempts >= 1');
  if (!Number.isFinite(backoffMs) || backoffMs < 0) throw new RangeError('backoffMs >= 0');
  if (!Number.isFinite(maxBackoffMs) || maxBackoffMs < 0) throw new RangeError('maxBackoffMs >= 0');
  if (typeof inboxFn !== 'function') throw new TypeError('inboxFn обязателен');

  let inbox;
  for (let attempt = 1; attempt <= maxAttempts; attempt += 1) {
    inbox = await inboxFn(event, attempt);
    const messages = Array.isArray(inbox?.messages) ? inbox.messages : [];
    if (messages.some((message) => message?.messageId === event.messageId)) {
      return { status: 'deliver', attempts: attempt, deliver: true, inbox };
    }
    if (Number(inbox?.storeVersion) >= event.version) {
      return { status: 'skip', attempts: attempt, deliver: false, inbox };
    }
    if (attempt < maxAttempts) {
      const delay = Math.min(maxBackoffMs, backoffMs * (2 ** (attempt - 1)));
      await sleep(delay, attempt, event);
    }
  }
  return { status: 'pending', attempts: maxAttempts, deliver: false, inbox };
}

/** Pointer без полного текста сообщения. */
export function pointerFor(event) {
  return `в чате есть сообщение от ${event.from} `
    + `(product=${event.product}, messageId ${event.messageId}) — прочитай в инбоксе`;
}

function pendingEvent(item) {
  if (item?.event && typeof item.event === 'object') return item.event;
  return {
    eventId: item?.eventId ?? item?.key,
    eventType: item?.eventType ?? MESSAGE_ADDRESSED_V1,
    occurredAt: item?.occurredAt ?? item?.ts,
    version: item?.version,
    product: item?.product,
    messageId: item?.messageId,
    from: item?.from,
    to: item?.to ?? item?.target,
  };
}

/**
 * Порты:
 *   state — PushState-совместимый per-session store (pendingList/enqueue/drop/
 *           markDelivered/flush; attempted опционален);
 *   inboxFn(event, attempt) — сервисный InboxView;
 *   followup(pointer, event) — маршрутизация role→session и agent.followup вовне;
 *           код NOT_LIVE или возврат false оставляет pending.
 *
 * Один in-flight Promise на eventId лишь сериализует одновременные SSE/polling
 * вызовы этого процесса; постоянного локального индекса обработанных событий нет.
 */
export class SseNotificationAdapter {
  constructor({
    state,
    inboxFn,
    followup,
    expectedProduct,
    product,
    maxAttempts = DEFAULT_MAX_ATTEMPTS,
    backoffMs = DEFAULT_BACKOFF_MS,
    maxBackoffMs = DEFAULT_MAX_BACKOFF_MS,
    sleep = wait,
    now = () => Date.now(),
    pendingTtlMs = DEFAULT_PENDING_TTL_MS,
    logger = {},
  } = {}) {
    for (const method of ['pendingList', 'enqueue', 'drop', 'markDelivered', 'flush']) {
      if (typeof state?.[method] !== 'function') throw new TypeError(`state.${method} обязателен`);
    }
    if (typeof inboxFn !== 'function') throw new TypeError('inboxFn обязателен');
    if (typeof followup !== 'function') throw new TypeError('followup обязателен');
    if (!Number.isFinite(pendingTtlMs) || pendingTtlMs <= 0) throw new RangeError('pendingTtlMs > 0');

    this.state = state;
    this.inboxFn = inboxFn;
    this.followup = followup;
    this.expectedProduct = expectedProduct ?? product;
    this.maxAttempts = maxAttempts;
    this.backoffMs = backoffMs;
    this.maxBackoffMs = maxBackoffMs;
    this.sleep = sleep;
    this.now = now;
    this.pendingTtlMs = pendingTtlMs;
    this.logger = logger;
    this.parser = new SseFrameParser();
    this.inFlight = new Map();
    /** Последний id для Last-Event-ID при reconnect. */
    this.lastEventId = undefined;
  }

  async handleChunk(chunk) {
    const results = [];
    for (const frame of this.parser.write(chunk)) results.push(await this.handleFrame(frame));
    return results;
  }

  async end(chunk) {
    const results = [];
    for (const frame of this.parser.end(chunk)) results.push(await this.handleFrame(frame));
    return results;
  }

  async handleFrame(frame) {
    if (frame?.id) this.lastEventId = String(frame.id);
    const parsed = parseMessageAddressedFrame(frame, { expectedProduct: this.expectedProduct });
    if (!parsed.ok) return this.reject(parsed);
    return this.handleEvent(parsed.event);
  }

  /** Единая точка и для SSE/replay, и для polling integration event. */
  async handleEvent(event) {
    const validated = validateMessageAddressedEvent(event, { expectedProduct: this.expectedProduct });
    if (!validated.ok) return this.reject(validated);

    const eventId = validated.event.eventId;
    if (this.inFlight.has(eventId)) return this.inFlight.get(eventId);
    const work = this.process(validated.event);
    this.inFlight.set(eventId, work);
    try {
      return await work;
    } finally {
      this.inFlight.delete(eventId);
    }
  }

  /** Повторить pending после открытия сессии, рестарта или polling fallback. */
  async retryPending() {
    const results = [];
    for (const item of [...this.state.pendingList()]) {
      results.push(await this.handleEvent(pendingEvent(item)));
    }
    return results;
  }

  reject(parsed) {
    this.logger.warn?.(`[chat-sse] событие отклонено: ${parsed.reason}`);
    return { status: 'invalid', deliver: false, ...parsed };
  }

  findPending(eventId) {
    return this.state.pendingList().find((item) => String(item.eventId ?? item.key) === eventId);
  }

  expired(item) {
    const deliveredAt = Number(item.deliveredAt ?? item.firstAt ?? this.now());
    return this.now() - deliveredAt >= this.pendingTtlMs;
  }

  async process(event) {
    let item = this.findPending(event.eventId);
    if (item?.deliveredAt) {
      // TTL никогда не превращает delivered pending в разрешение на новый followup.
      // После TTL только сверяемся с сервисом и, возможно, убираем завершённый pending.
      return this.expired(item) ? this.reconcileDelivered(item) : {
        status: 'duplicate', reason: 'pending-delivered', eventId: event.eventId, attempts: 0, deliver: false,
      };
    }

    if (!item) {
      this.state.enqueue({
        key: event.eventId,
        eventId: event.eventId,
        target: event.to,
        from: event.from,
        product: event.product,
        text: pointerFor(event),
        ts: event.occurredAt,
        firstAt: this.now(),
        eventType: event.eventType,
        occurredAt: event.occurredAt,
        version: event.version,
        messageId: event.messageId,
        event: { ...event },
      });
      item = this.findPending(event.eventId);
      // Durable pending физически предшествует inbox retry и followup.
      await this.state.flush();
    }

    return this.projectAndDeliver(pendingEvent(item));
  }

  retryOptions(overrides = {}) {
    return {
      maxAttempts: this.maxAttempts,
      backoffMs: this.backoffMs,
      maxBackoffMs: this.maxBackoffMs,
      sleep: this.sleep,
      ...overrides,
    };
  }

  async projectAndDeliver(event) {
    let outcome;
    try {
      outcome = await retryProjection(event, this.inboxFn, this.retryOptions());
    } catch (error) {
      return { status: 'pending', reason: 'inbox-error', eventId: event.eventId, attempts: 0, deliver: false, error };
    }

    const item = this.findPending(event.eventId);
    if (outcome.status === 'skip') {
      if (item) {
        this.state.drop(item.key, item.target);
        await this.state.flush();
      }
      return { ...outcome, eventId: event.eventId };
    }
    if (outcome.status === 'pending') return { ...outcome, eventId: event.eventId };

    try {
      const accepted = await this.followup(pointerFor(event), event);
      if (accepted === false) {
        return { status: 'pending', reason: 'session-closed', eventId: event.eventId, attempts: outcome.attempts, deliver: false };
      }
    } catch (error) {
      if (error?.code !== 'NOT_LIVE') this.state.attempted?.(item);
      return {
        status: 'pending',
        reason: error?.code === 'NOT_LIVE' ? 'session-closed' : 'delivery-error',
        eventId: event.eventId,
        attempts: outcome.attempts,
        deliver: false,
        error,
      };
    }

    if (item) this.state.markDelivered([item]);
    await this.state.flush();
    return { ...outcome, eventId: event.eventId };
  }

  async reconcileDelivered(item) {
    const event = pendingEvent(item);
    let outcome;
    try {
      // Для уже принятого followup достаточно одного service probe и никогда нет повторной доставки.
      outcome = await retryProjection(event, this.inboxFn, this.retryOptions({ maxAttempts: 1, backoffMs: 0 }));
    } catch {
      outcome = { status: 'pending', attempts: 1, deliver: false };
    }
    if (outcome.status === 'skip') {
      this.state.drop(item.key, item.target);
      await this.state.flush();
      return { ...outcome, reason: 'service-confirmed', eventId: event.eventId };
    }
    return { status: 'duplicate', reason: 'delivered-replay', eventId: event.eventId, attempts: outcome.attempts, deliver: false };
  }
}
