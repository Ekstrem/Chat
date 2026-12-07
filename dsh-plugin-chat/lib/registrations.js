/**
 * Интерим-реестр ролей плагина: role + product + human session label + live sessionId.
 * Переносится в BC-Реестр без изменения доменной модели Chat.
 */
export class RegistrationStore {
  constructor({ file, fs }) {
    this.file = file;
    this.fs = fs;
    this.entries = [];
    this.ready = this.load();
  }

  async load() {
    try {
      const raw = await this.fs.readFile(this.file, 'utf8');
      const parsed = JSON.parse(raw.replace(/^\uFEFF/, ''));
      this.entries = Array.isArray(parsed?.entries) ? parsed.entries : [];
    } catch (error) {
      if (error?.code !== 'ENOENT') throw error;
      this.entries = [];
    }
  }

  async register({ role, product, session, sessionId }) {
    await this.ready;
    const entry = {
      role,
      product,
      session,
      sessionId: sessionId || session,
      updatedAt: Date.now(),
    };
    const index = this.entries.findIndex((item) => item.sessionId === entry.sessionId);
    if (index >= 0) this.entries[index] = entry;
    else this.entries.push(entry);
    await this.flush();
    return entry;
  }

  async resolve(role, sessionId) {
    await this.ready;
    const normalized = normalizeRole(role);
    const current = this.entries.find((item) => item.sessionId === sessionId && normalizeRole(item.role) === normalized);
    if (current) return current;
    const matches = this.entries.filter((item) => normalizeRole(item.role) === normalized);
    if (matches.length === 1) return matches[0];
    if (matches.length > 1) {
      throw new Error(`роль ${role} зарегистрирована в нескольких продуктах; вызовите chat_register из текущей сессии`);
    }
    return undefined;
  }

  async sessionForRole(role, product) {
    await this.ready;
    const normalized = normalizeRole(role);
    return this.entries
      .filter((item) => normalizeRole(item.role) === normalized && item.product === product)
      .sort((left, right) => right.updatedAt - left.updatedAt)[0];
  }

  async sessionsForRole(role) {
    await this.ready;
    const normalized = normalizeRole(role);
    return this.entries
      .filter((item) => normalizeRole(item.role) === normalized)
      .sort((left, right) => right.updatedAt - left.updatedAt);
  }

  async current(role, sessionId) {
    await this.ready;
    if (!sessionId) return undefined;
    const normalized = normalizeRole(role);
    return this.entries.find((item) => item.sessionId === sessionId && normalizeRole(item.role) === normalized);
  }

  async roleForSession(sessionId, product) {
    await this.ready;
    if (!sessionId) return undefined;
    return this.entries
      .filter((item) => item.sessionId === sessionId && item.product === product)
      .sort((left, right) => right.updatedAt - left.updatedAt)[0]?.role;
  }

  async recordSent(sessionId, messageId) {
    await this.ready;
    if (!sessionId || !messageId) return;
    const entry = this.entries.find((item) => item.sessionId === sessionId);
    if (!entry) return;
    entry.sentMessageIds = [...new Set([...(entry.sentMessageIds ?? []), String(messageId)])].slice(-1000);
    entry.updatedAt = Date.now();
    await this.flush();
  }

  async list(product) {
    await this.ready;
    return product
      ? this.entries.filter((item) => item.product === product)
      : [...this.entries];
  }

  async ownsMessage(sessionId, messageId) {
    await this.ready;
    const entry = this.entries.find((item) => item.sessionId === sessionId);
    return entry?.sentMessageIds?.includes(String(messageId)) === true;
  }

  async flush() {
    await this.fs.mkdir(dirname(this.file), { recursive: true });
    const tmp = `${this.file}.${process.pid}.tmp`;
    await this.fs.writeFile(tmp, JSON.stringify({ version: 1, entries: this.entries }), 'utf8');
    await this.fs.rename(tmp, this.file);
  }
}

function normalizeRole(value) {
  return String(value ?? '').trim().replace(/^@/, '').toUpperCase();
}

function dirname(file) {
  const index = Math.max(file.lastIndexOf('/'), file.lastIndexOf('\\'));
  return index > 0 ? file.slice(0, index) : '.';
}
