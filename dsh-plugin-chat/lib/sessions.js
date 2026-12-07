/**
 * Поиск сессии роли по заголовку.
 *
 * Та же модель адресации, что у dsh-loopmaker: заголовок треда — единственный
 * «адрес» роли. Ожидаемый заголовок собирается из шаблона (`Chat | BackEnd`),
 * затем мягко сравнивается с заголовками живых сессий: точное совпадение
 * приоритетнее вхождения, при нескольких кандидатах побеждает самый свежий.
 *
 * Дополнительно к шаблону роль узнаётся по тегу в заголовке (`Chat | @BE`,
 * `@BE`) — чтобы не заводить карту `roles` там, где треды названы тегом.
 */

function levenshtein(left, right) {
  const rows = left.length + 1;
  const cols = right.length + 1;
  const grid = Array.from({ length: rows }, (_, i) => [i, ...new Array(cols - 1).fill(0)]);
  for (let j = 1; j < cols; j += 1) grid[0][j] = j;
  for (let i = 1; i < rows; i += 1) {
    for (let j = 1; j < cols; j += 1) {
      const cost = left[i - 1] === right[j - 1] ? 0 : 1;
      grid[i][j] = Math.min(grid[i - 1][j] + 1, grid[i][j - 1] + 1, grid[i - 1][j - 1] + cost);
    }
  }
  return grid[rows - 1][cols - 1];
}

export function normalizeTitle(value) {
  return String(value ?? '')
    .replace(/ё/g, 'е')
    .replace(/Ё/g, 'Е')
    .replace(/[«»"'`]/g, '')
    .replace(/\s+/g, ' ')
    .trim()
    .toLowerCase();
}

/** Последний сегмент вокруг `|` — префикс другого и не короче 3 символов: «Arch» ↔ «Architect». */
export function segmentPrefixMatch(left, right) {
  const a = normalizeTitle(left).split('|').map((part) => part.trim());
  const b = normalizeTitle(right).split('|').map((part) => part.trim());
  if (a.length !== b.length || a.length === 0) return false;
  for (let index = 0; index < a.length - 1; index += 1) {
    if (a[index] !== b[index]) return false;
  }
  const [tailA, tailB] = [a[a.length - 1], b[b.length - 1]];
  if (!tailA || !tailB) return false;
  if (tailA === tailB) return true;
  const [short, long] = tailA.length <= tailB.length ? [tailA, tailB] : [tailB, tailA];
  return short.length >= 3 && long.startsWith(short);
}

export function titleSimilarity(left, right) {
  const a = normalizeTitle(left);
  const b = normalizeTitle(right);
  if (!a || !b) return 0;
  if (a === b) return 1;
  return 1 - levenshtein(a, b) / Math.max(a.length, b.length);
}

/**
 * Ожидаемые заголовки сессии для тега роли — по возрастанию специфичности.
 *
 * @param {string} tag тег роли без `@`, в любом регистре (`BE`)
 * @param {object} options нормализованный конфиг: `project`, `titleTemplate`, `roles`, `sessions`
 */
export function wantedTitles(tag, options) {
  const code = String(tag).toUpperCase();
  const explicit = options.sessions?.[code];
  const titles = [];
  if (typeof explicit === 'string' && explicit.trim()) titles.push(explicit.trim());
  const title = options.roles?.[code] ?? code;
  titles.push(
    String(options.titleTemplate ?? '{project} | {role}')
      .replace(/\{project\}/g, options.project ?? '')
      .replace(/\{role\}/g, title)
      .replace(/\{code\}/g, code)
      .trim(),
  );
  return titles;
}

/** Тег роли упомянут в заголовке как отдельное слово: `Chat | @BE`, `(BE)`. */
function titleHasTag(title, tag) {
  const code = String(tag).toLowerCase();
  const pattern = new RegExp(`(^|[^a-zа-яё0-9])@?${code}(?=$|[^a-zа-яё0-9])`, 'i');
  return pattern.test(normalizeTitle(title));
}

export function titleMatches(title, wanted, tag, minSimilarity = 0.85) {
  const a = normalizeTitle(title);
  if (!a) return false;
  for (const candidate of Array.isArray(wanted) ? wanted : [wanted]) {
    const b = normalizeTitle(candidate);
    if (!b) continue;
    if (a === b || a.includes(b) || segmentPrefixMatch(a, b)) return true;
    if (titleSimilarity(a, b) >= minSimilarity) return true;
  }
  return tag ? titleHasTag(a, tag) : false;
}

/**
 * Выбрать сессию по заголовку.
 *
 * @param {Array<{id: string, title?: string, updatedAt?: number}>} rows
 * @returns {{ id: string, title?: string, updatedAt?: number } | undefined}
 */
export function pickSession(rows, tag, options = {}) {
  const wanted = wantedTitles(tag, options);
  const minSimilarity = Number(options.minTitleSimilarity) > 0 ? Number(options.minTitleSimilarity) : 0.85;
  const scored = [];
  for (const row of rows ?? []) {
    const title = normalizeTitle(row?.title);
    if (!title) continue;
    let score = 0;
    for (const candidate of wanted) {
      const target = normalizeTitle(candidate);
      if (title === target) {
        score = Math.max(score, 100);
      } else if (title.includes(target)) {
        // «Chat | BackEnd (v2)» — тот же тред с уточнением в названии
        score = Math.max(score, 60 + Math.round((target.length / Math.max(title.length, 1)) * 20));
      } else if (segmentPrefixMatch(title, target)) {
        score = Math.max(score, 70);
      } else {
        const similarity = titleSimilarity(title, target);
        if (similarity >= minSimilarity) score = Math.max(score, 40 + Math.round(similarity * 40));
      }
    }
    if (score === 0 && options.matchTag && titleHasTag(title, tag)) score = 50;
    if (score > 0) scored.push({ row, score });
  }
  if (scored.length === 0) return undefined;
  scored.sort((left, right) => right.score - left.score || (right.row.updatedAt ?? 0) - (left.row.updatedAt ?? 0));
  return scored[0].row;
}

/**
 * Куда писать роли с учётом «памяти» моста: помним прошлую сессию по id —
 * переименование треда не сбивает адресацию; если она ушла (архив) — ищем по заголовку.
 */
export function chooseTarget(tag, rows, remembered, options) {
  if (remembered) {
    const row = (rows ?? []).find((candidate) => candidate.id === remembered);
    if (row && titleMatches(row.title, wantedTitles(tag, options), tag, options.minTitleSimilarity)) {
      return { id: remembered, title: row.title, moved: false };
    }
  }
  const found = pickSession(rows, tag, options);
  if (!found) return undefined;
  return { id: found.id, title: found.title, moved: Boolean(remembered && remembered !== found.id) };
}

/**
 * Все сессии, которые можно «оживить», с заголовками.
 *
 * Заголовки живут в проекции, поэтому `sessionProjectionCache` необязателен:
 * без него список останется без названий и мост никого не найдёт. Архивные
 * и субагентские сессии отбрасываются — писать в них нельзя.
 */
export async function collectSessions({ persistence, cache, archivedIds = [], cwdPrefix = '', logger }) {
  if (!persistence || typeof persistence.list !== 'function') {
    // Старт DSH может обогнать sessionPersistence: пустой проход, следующий poll повторит.
    return [];
  }
  const listed = await persistence.list();
  const archived = new Set((archivedIds ?? []).map(String));
  const prefix = String(cwdPrefix ?? '').replace(/\\/g, '/').replace(/\/+$/, '').toLowerCase();
  const seen = new Set();
  const rows = [];

  for (const entry of listed ?? []) {
    const header = entry?.header ?? entry;
    const id = String(header?.id ?? '');
    if (!id || seen.has(id)) continue;
    seen.add(id);
    if (header?.origin === 'subagent') continue;
    if (archived.has(id)) continue;
    if (prefix) {
      const cwd = String(header?.cwd ?? '').replace(/\\/g, '/').toLowerCase();
      if (!cwd.startsWith(prefix)) continue;
    }

    let hints;
    if (cache) {
      try {
        hints =
          (typeof cache.cachedSnapshot === 'function' ? cache.cachedSnapshot(header) : undefined) ??
          (typeof cache.cachedPredecessorTitle === 'function'
            ? cache.cachedPredecessorTitle(header)
            : undefined);
      } catch (error) {
        logger?.debug?.('[chat-push] проекция сессии не отдала заголовок', String(error));
      }
    }
    const values = hints?.values ?? {};
    const title =
      typeof values.title === 'string' && values.title.trim() ? values.title.trim() : undefined;
    const lastPromptAt =
      typeof values.sessionListMetadata?.lastPromptAt === 'number'
        ? values.sessionListMetadata.lastPromptAt
        : 0;
    const createdAt = header?.createdAt ?? 0;
    rows.push({ id, title, cwd: header?.cwd, createdAt, updatedAt: Math.max(createdAt, lastPromptAt) });
  }

  rows.sort((left, right) => right.updatedAt - left.updatedAt);
  return rows;
}
