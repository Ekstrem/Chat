import { randomUUID } from 'node:crypto';

/**
 * Серверная привязка ролей. Ни одного локального registration-файла:
 * чтения идут в /agents, запись — в /agents/register. sentMessageIds — только
 * оперативный self-echo guard текущего процесса, не реестр и не персистентный кэш.
 */
export class ApiRegistrationStore {
  constructor({ transport, request, requestWithRetry }) {
    this.transport = transport;
    this.request = request;
    this.requestWithRetry = requestWithRetry;
    this.sent = new Map();
  }

  async list(product) {
    const raw = await this.request(
      this.transport,
      product ? `/agents?product=${encodeURIComponent(product)}` : '/agents',
      { method: 'GET' },
      '@service',
      product,
    );
    const agents = JSON.parse(raw);
    return agents.filter((agent) => agent?.registered);
  }

  async listWithSessions(product) {
    const agents = await this.list(product);
    return Promise.all(agents.map(async (agent) => {
      if (agent.sessionId) return agent;
      try {
        const raw = await this.request(
          this.transport,
          `/agents/current-session?product=${encodeURIComponent(agent.product)}&role=${encodeURIComponent(agent.role)}`,
          { method: 'GET' },
          '@service',
          agent.product,
        );
        return { ...agent, ...JSON.parse(raw) };
      } catch {
        return agent;
      }
    }));
  }

  async register({ role, product, session, sessionId }) {
    await this.requestWithRetry(this.transport, '/agents/register', {
      method: 'POST',
      body: JSON.stringify({
        correlationToken: randomUUID(),
        product,
        role,
        sessionId: sessionId || session,
      }),
    }, 3, role, product);
    return { role, product, session, sessionId: sessionId || session, registered: true };
  }

  async deregister({ role, product }) {
    await this.requestWithRetry(this.transport, '/agents/deregister', {
      method: 'POST',
      body: JSON.stringify({
        correlationToken: randomUUID(),
        product,
        role,
      }),
    }, 3, role, product);
  }

  async resolve(role, sessionId) {
    const normalized = normalizeRole(role);
    const matches = (await this.list()).filter((entry) => normalizeRole(entry.role) === normalized);
    return matches.find((entry) => entry.sessionId === sessionId)
      ?? (matches.length === 1 ? matches[0] : undefined);
  }

  async sessionForRole(role, product) {
    const normalized = normalizeRole(role);
    return (await this.listWithSessions(product))
      .filter((entry) => normalizeRole(entry.role) === normalized)
      .sort((left, right) => (right.registeredAt ?? 0) - (left.registeredAt ?? 0))[0];
  }

  async sessionsForRole(role) {
    const normalized = normalizeRole(role);
    return (await this.listWithSessions())
      .filter((entry) => normalizeRole(entry.role) === normalized)
      .sort((left, right) => (right.registeredAt ?? 0) - (left.registeredAt ?? 0));
  }

  async current(role, sessionId) {
    // Для явной роли не читаем /agents: self-echo IDs локальны только для текущего процесса.
    if (!sessionId || !this.sent.has(sessionId)) return undefined;
    return {
      role, product: this.transport.product, sessionId,
      sentMessageIds: [...(this.sent.get(sessionId) ?? [])],
    };
  }

  async roleForSession(sessionId, product) {
    if (!sessionId) return undefined;
    return (await this.listWithSessions(product)).find((entry) => entry.sessionId === sessionId)?.role;
  }

  async recordSent(sessionId, messageId) {
    if (!sessionId || !messageId) return;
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
