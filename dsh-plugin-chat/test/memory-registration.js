/** Test-only store для прямых вызовов createPush. Не используется production apply. */
export class RegistrationStore {
  constructor() {
    this.entries = [];
    this.sent = new Map();
  }

  async register({ role, product, session, sessionId }) {
    const entry = { role, product, session, sessionId: sessionId || session, registered: true, updatedAt: Date.now() };
    for (let i = this.entries.length - 1; i >= 0; i -= 1) {
      if (this.entries[i].sessionId === entry.sessionId && this.entries[i].product !== product) this.entries.splice(i, 1);
    }
    const index = this.entries.findIndex((item) => item.role === role && item.product === product);
    if (index >= 0) this.entries[index] = { ...this.entries[index], ...entry, sentMessageIds: this.entries[index].sentMessageIds };
    else this.entries.push(entry);
    return entry;
  }

  async list(product) {
    return product ? this.entries.filter((entry) => entry.product === product) : [...this.entries];
  }

  async listWithSessions(product) { return this.list(product); }

  async sessionForRole(role, product) {
    return this.entries.find((entry) => normalizeRole(entry.role) === normalizeRole(role) && entry.product === product);
  }

  async sessionsForRole(role) {
    return this.entries.filter((entry) => normalizeRole(entry.role) === normalizeRole(role));
  }

  async current(role, sessionId) {
    const entry = this.entries.find((item) => normalizeRole(item.role) === normalizeRole(role) && item.sessionId === sessionId);
    return entry ? { ...entry, sentMessageIds: [...(this.sent.get(sessionId) ?? [])] } : undefined;
  }

  async roleForSession(sessionId, product) {
    return this.entries.find((entry) => entry.sessionId === sessionId && entry.product === product)?.role;
  }

  async recordSent(sessionId, messageId) {
    const current = this.sent.get(sessionId) ?? [];
    this.sent.set(sessionId, [...new Set([...current, String(messageId)])].slice(-1000));
  }

  async ownsMessage(sessionId, messageId) {
    return this.sent.get(sessionId)?.includes(String(messageId)) === true;
  }
}

function normalizeRole(value) {
  return String(value ?? '').trim().replace(/^@/, '').toUpperCase();
}
