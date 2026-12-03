/**
 * Per-session состояние push-моста: только обвязка сессии и pending доставки.
 * Прочитанное хранится исключительно в Chat MS (MV last_read); cursor/edge/seen запрещены.
 *
 * @typedef {{ key: string, target: string, from: string, text: string, ts: number,
 *            firstAt?: number, attempts?: number, deliveredAt?: number,
 *            product?: string, targetProduct?: string, raw?: boolean }} PendingItem
 */

const MAX_LOG = 5000;

export class PushState {
  constructor({ file, role = '', product = '', logger = {}, fs, now } = {}) {
    this.file = file;
    this.role = role;
    this.product = product;
    this.logger = logger;
    this.fs = fs ?? null;
    this.now = now ?? (() => Date.now());
    this.data = emptyData(role, product);
    this.dirty = false;
  }

  async load() {
    if (!this.fs || !this.file) return;
    try {
      const raw = await this.fs.readFile(this.file, 'utf8');
      const parsed = JSON.parse(raw.replace(/^\uFEFF/, ''));
      this.data = {
        role: String(parsed?.role ?? this.role),
        product: String(parsed?.product ?? this.product),
        pending: Array.isArray(parsed?.pending) ? parsed.pending : [],
        log: Array.isArray(parsed?.log) ? parsed.log : [],
        frozen: parsed?.frozen && typeof parsed.frozen === 'object' ? parsed.frozen : {},
      };
    } catch (error) {
      if (error?.code !== 'ENOENT') {
        this.logger.warn?.('[chat-push] состояние не прочитано, начинаю с пустого', String(error?.message ?? error));
      }
      this.data = emptyData(this.role, this.product);
    }
  }

  /** Атомарная запись только в файл этой сессии: один процесс = один писатель. */
  async flush() {
    if (!this.fs || !this.file || !this.dirty) return;
    this.dirty = false;
    try {
      await this.fs.mkdir(dirname(this.file), { recursive: true });
      const tmp = `${this.file}.${process.pid}.tmp`;
      await this.fs.writeFile(tmp, JSON.stringify(this.data), 'utf8');
      await this.fs.rename(tmp, this.file);
    } catch (error) {
      this.dirty = true;
      this.logger.warn?.('[chat-push] состояние не сохранено', String(error?.message ?? error));
    }
  }

  pendingList() {
    return this.data.pending;
  }

  enqueue(item) {
    const exists = this.data.pending.some(
      (pending) => pending.key === item.key && pending.target === item.target,
    );
    if (exists) return false;
    this.data.pending.push({
      attempts: 0,
      firstAt: item.firstAt ?? this.now(),
      ...item,
    });
    this.dirty = true;
    return true;
  }

  drop(key, target) {
    const before = this.data.pending.length;
    this.data.pending = this.data.pending.filter(
      (pending) => !(pending.key === key && pending.target === target),
    );
    if (this.data.pending.length !== before) this.dirty = true;
  }

  attempted(item) {
    const found = this.data.pending.find(
      (pending) => pending.key === item.key && pending.target === item.target,
    );
    if (!found) return;
    found.attempts = (found.attempts ?? 0) + 1;
    this.dirty = true;
  }

  attemptsOf(item) {
    const found = this.data.pending.find(
      (pending) => pending.key === item.key && pending.target === item.target,
    );
    return found?.attempts ?? 0;
  }

  /** Followup доставлен, но pending остаётся, пока серверный last_read не подтвердит чтение. */
  markDelivered(items) {
    for (const item of items) {
      const found = this.data.pending.find(
        (pending) => pending.key === item.key && pending.target === item.target,
      );
      if (found) found.deliveredAt = this.now();
      this.recordDelivery(item.from || 'unknown', item.target);
    }
    this.dirty = true;
  }

  recordDelivery(from, target) {
    this.data.log.push({ from, target, at: this.now() });
    if (this.data.log.length > MAX_LOG) this.data.log.splice(0, this.data.log.length - MAX_LOG);
    this.dirty = true;
  }

  countDeliveries(from, target, since) {
    let count = 0;
    for (const entry of this.data.log) {
      if (entry.at > since && entry.from === from && entry.target === target) count += 1;
    }
    return count;
  }

  countIncoming(target, since) {
    let count = 0;
    for (const entry of this.data.log) {
      if (entry.at > since && entry.target === target) count += 1;
    }
    return count;
  }

  freeze(pair, until) {
    this.data.frozen = { ...(this.data.frozen ?? {}), [pair]: until };
    this.dirty = true;
  }

  frozenUntil(pair) {
    return Number(this.data.frozen?.[pair]) || 0;
  }
}

function emptyData(role = '', product = '') {
  return { role, product, pending: [], log: [], frozen: {} };
}

function dirname(file) {
  const index = Math.max(file.lastIndexOf('/'), file.lastIndexOf('\\'));
  return index > 0 ? file.slice(0, index) : '.';
}
