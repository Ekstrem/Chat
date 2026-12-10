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
      if (error?.code === 'ENOENT') {
        this.entries = [];
        return;
      }
      if (error instanceof SyntaxError) {
        // R7: повреждённый JSON не затираем пустым; сохраняем .corrupt и начинаем с сервера.
        await this.fs.rename(this.file, `${this.file}.corrupt-${Date.now()}`).catch(() => {});
        this.entries = [];
        return;
      }
      throw error;
    }
  }

  async register({ role, product, session, sessionId }) {
    return this.mutate((entries) => {
      const entry = {
        role,
        product,
        session,
        sessionId: sessionId || session,
        updatedAt: Date.now(),
      };
      // Смена продукта — перенос ЭТОЙ ЖЕ сессии, а не вторая привязка. Иначе fanout
      // продолжит доставлять в старый продукт (регрессия M7).
      for (let index = entries.length - 1; index >= 0; index -= 1) {
        if (entries[index].sessionId === entry.sessionId && entries[index].product !== product) {
          entries.splice(index, 1);
        }
      }
      const index = entries.findIndex((item) =>
        normalizeRole(item.role) === normalizeRole(role) && item.product === product);
      if (index >= 0) {
        // R4: ключ (role, product); новая сессия заменяет старую без дубля.
        const previous = entries[index];
        entries[index] = { ...previous, ...entry, sentMessageIds: previous.sentMessageIds };
      } else {
        entries.push(entry);
      }
      return entry;
    });
  }

  /** Удаляет только точную запись этой сессии (либо role+product, если sessionId нет). */
  async deregister({ role, product, sessionId }) {
    const normalized = normalizeRole(role);
    return this.mutate((entries) => {
      const retained = entries.filter((item) => sessionId
        ? item.sessionId !== sessionId
        : !(normalizeRole(item.role) === normalized && item.product === product));
      entries.splice(0, entries.length, ...retained);
      return retained.length;
    });
  }

  /**
   * R6: файл — кэш, сервер авторитетен. Восстанавливаем Bound-записи, отсутствующие
   * локально; локальные записи, которых на сервере нет (legacy), не удаляем.
   */
  async reconcileFromServer(fetchAgents) {
    const remote = await fetchAgents();
    return this.mutate((entries) => {
      for (const agent of remote) {
        if (!agent?.registered || !agent.sessionId || !agent.role || !agent.product) continue;
        const index = entries.findIndex((item) =>
          normalizeRole(item.role) === normalizeRole(agent.role) && item.product === agent.product);
        if (index < 0) {
          entries.push({
            role: agent.role,
            product: agent.product,
            session: agent.session ?? '',
            sessionId: agent.sessionId,
            registeredAt: agent.registeredAt,
            updatedAt: agent.registeredAt ?? Date.now(),
          });
          continue;
        }
        const local = entries[index];
        // Серверный Bound — текущая активная сессия; sentMessageIds локальные сохраняем.
        entries[index] = {
          ...local,
          session: agent.session ?? local.session,
          sessionId: agent.sessionId,
          registeredAt: agent.registeredAt ?? local.registeredAt,
          updatedAt: Math.max(local.updatedAt ?? 0, agent.registeredAt ?? 0),
          sentMessageIds: local.sentMessageIds,
        };
      }
      return entries.length;
    });
  }

  async resolve(role, sessionId) {
    await this.load();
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
    await this.load();
    const normalized = normalizeRole(role);
    return this.entries
      .filter((item) => normalizeRole(item.role) === normalized && item.product === product)
      .sort((left, right) => right.updatedAt - left.updatedAt)[0];
  }

  async sessionsForRole(role) {
    await this.load();
    const normalized = normalizeRole(role);
    return this.entries
      .filter((item) => normalizeRole(item.role) === normalized)
      .sort((left, right) => right.updatedAt - left.updatedAt);
  }

  async current(role, sessionId) {
    await this.load();
    if (!sessionId) return undefined;
    const normalized = normalizeRole(role);
    return this.entries.find((item) => item.sessionId === sessionId && normalizeRole(item.role) === normalized);
  }

  async roleForSession(sessionId, product) {
    await this.load();
    if (!sessionId) return undefined;
    return this.entries
      .filter((item) => item.sessionId === sessionId && item.product === product)
      .sort((left, right) => right.updatedAt - left.updatedAt)[0]?.role;
  }

  async recordSent(sessionId, messageId) {
    if (!sessionId || !messageId) return;
    return this.mutate((entries) => {
      const entry = entries.find((item) => item.sessionId === sessionId);
      if (!entry) return;
      entry.sentMessageIds = [...new Set([...(entry.sentMessageIds ?? []), String(messageId)])].slice(-1000);
      entry.updatedAt = Date.now();
      return entry;
    });
  }

  async list(product) {
    await this.load();
    return product
      ? this.entries.filter((item) => item.product === product)
      : [...this.entries];
  }

  async ownsMessage(sessionId, messageId) {
    await this.load();
    const entry = this.entries.find((item) => item.sessionId === sessionId);
    return entry?.sentMessageIds?.includes(String(messageId)) === true;
  }

  /**
   * Read-merge-write под per-file блокировкой. Без неё процесс перезаписывает файл
   * из устаревшего in-memory снапшота и стирает записи других сессий (дефект 08.12).
   * Лок-файл защищает и несколько экземпляров store, и разные процессы DSH.
   */
  async mutate(mutator) {
    const release = await this.acquireLock();
    try {
      await this.load();
      const entries = this.entries;
      const result = await mutator(entries);
      await this.fs.mkdir(dirname(this.file), { recursive: true });
      const tmp = `${this.file}.${process.pid}.tmp`;
      await this.fs.writeFile(tmp, JSON.stringify({ version: 1, entries }), 'utf8');
      await this.fs.rename(tmp, this.file);
      this.entries = entries;
      return result;
    } finally {
      await release();
    }
  }

  async acquireLock() {
    const lockFile = `${this.file}.lock`;
    const startedAt = Date.now();
    while (true) {
      try {
        const handle = await this.fs.open(lockFile, 'wx');
        await handle.writeFile(String(process.pid));
        return async () => {
          await handle.close().catch(() => {});
          await this.fs.unlink(lockFile).catch(() => {});
        };
      } catch (error) {
        if (error?.code !== 'EEXIST') throw error;
        // Мёртвый владелец после kill/restart не держит реестр навсегда.
        const ownerPid = Number(await this.fs.readFile(lockFile, 'utf8').catch(() => ''));
        if (ownerPid > 0 && !processAlive(ownerPid)) {
          await this.fs.unlink(lockFile).catch(() => {});
          continue;
        }
        if (Date.now() - startedAt > 10000) {
          throw new Error(`реестр: lock timeout ${lockFile}`);
        }
        await new Promise((resolve) => setTimeout(resolve, 25));
      }
    }
  }
}

function processAlive(pid) {
  try {
    process.kill(pid, 0);
    return true;
  } catch {
    return false;
  }
}

function normalizeRole(value) {
  return String(value ?? '').trim().replace(/^@/, '').toUpperCase();
}

function dirname(file) {
  const index = Math.max(file.lastIndexOf('/'), file.lastIndexOf('\\'));
  return index > 0 ? file.slice(0, index) : '.';
}
