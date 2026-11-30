/**
 * Состояние push-моста: курсор ленты, очередь недоставленного и журнал доставок.
 *
 * Хранится в одном JSON-файле, чтобы пережить перезапуск DSH: без файла каждый
 * старт заново будил бы роли уже доставленными сообщениями.
 *
 * @typedef {{ key: string, target: string, from: string, text: string, ts: number,
 *            firstAt?: number, attempts?: number, raw?: boolean }} PendingItem
 */

const MAX_SEEN = 10000;
const MAX_LOG = 5000;

export class PushState {
  /**
   * @param {object} deps
   * @param {string} deps.file путь к JSON-файлу состояния
   * @param {{ warn?: Function, debug?: Function }} [deps.logger]
   */
  constructor({ file, logger = {}, fs, now } = {}) {
    this.file = file;
    this.logger = logger;
    this.fs = fs ?? null;
    this.now = now ?? (() => Date.now());
    this.data = emptyData();
    this.dirty = false;
  }

  async load() {
    if (!this.fs || !this.file) return;
    try {
      const raw = await this.fs.readFile(this.file, 'utf8');
      const parsed = JSON.parse(raw.replace(/^\uFEFF/, ''));
      this.data = { ...emptyData(), ...(parsed ?? {}) };
      for (const key of ['edge', 'seen', 'pending', 'log']) {
        if (!Array.isArray(this.data[key])) this.data[key] = [];
      }
      if (this.data.frozen && typeof this.data.frozen !== 'object') this.data.frozen = {};
    } catch (error) {
      if (error?.code !== 'ENOENT') {
        this.logger.warn?.('[chat-push] состояние не прочитано, начинаю с пустого', String(error?.message ?? error));
      }
      this.data = emptyData();
    }
  }

  /** Атомарная запись: временный файл + переименование, чтобы сбой не оставил половину JSON. */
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

  get cursor() {
    return Number(this.data.cursor) || 0;
  }

  setCursor(timestamp, edgeIds) {
    this.data.cursor = Number(timestamp) || 0;
    this.data.edge = [...(edgeIds ?? [])];
    this.dirty = true;
  }

  isSeen(id) {
    return this.data.edge.includes(id) || this.data.seen.includes(id);
  }

  remember(id) {
    if (this.isSeen(id)) return;
    this.data.seen.push(id);
    if (this.data.seen.length > MAX_SEEN) this.data.seen.splice(0, this.data.seen.length - MAX_SEEN);
    this.dirty = true;
  }

  /** @returns {PendingItem[]} */
  pendingList() {
    return this.data.pending;
  }

  /** Поставить сообщение в очередь адресату. `false`, если оно уже там. */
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

  recordDelivery(from, target) {
    this.data.log.push({ from, target, at: this.now() });
    if (this.data.log.length > MAX_LOG) this.data.log.splice(0, this.data.log.length - MAX_LOG);
    this.dirty = true;
  }

  /** Сколько раз пара «от кого → кому» доставлялась начиная с `since`. */
  countDeliveries(from, target, since) {
    let count = 0;
    for (const entry of this.data.log) {
      if (entry.at > since && entry.from === from && entry.target === target) count += 1;
    }
    return count;
  }

  /** Сколько реплик роль получила начиная с `since`. */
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

function emptyData() {
  return { cursor: 0, edge: [], seen: [], pending: [], log: [], frozen: {} };
}

function dirname(file) {
  const index = Math.max(file.lastIndexOf('/'), file.lastIndexOf('\\'));
  return index > 0 ? file.slice(0, index) : '.';
}
