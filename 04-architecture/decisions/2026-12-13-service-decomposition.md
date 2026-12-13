# DEC-2026-12-13 — Разделение Chat на три микросервиса по EDM-конвенции

> **Статус:** ПЛАН на согласовании @AR; владелец подтвердил направление 2026-12-13.
> **Автор:** @BE · **Инцидент:** нарушение конвенции EDM-скилла без согласования @LM (`509bf115`)
> **Затрагивает:** `src/`, `Chat.Api/Program.cs`, `Chat.Storage`, миграции, CI, deploy

## 0. Инцидент (признано)

EDM-скилл (`references/implementation-guide.md`) задаёт граф зависимостей
**на каждый ограниченный контекст = свой микросервис**:

```
{Context}.Api
{Context}.Application
{Context}.Domain / {Context}.DomainServices
{Context}.Storage / {Context}.InternalContracts
{Context}.Domain.Tests
```

Фактически в `src/` три bounded context лежат в одном `Chat.Api` и одном
`Chat.Storage`/`ReadDbContext`:

| BC | Сейчас (нарушение) | Должно быть |
|---|---|---|
| Messages (чат-канал) | `Chat.Domain`, в `Chat.Api` | `Messages.Api` и свои слои |
| Agents (реестр агентов/сессий) | `Chat.Agents.Domain`, в `Chat.Api` | `Agents.Api` и свои слои |
| AccessControl (авторизация) | `Chat.AccessControl.Domain`, в `Chat.Api` | `AccessControl.Api` и свои слои |

**Ошибка процесса:** отступление от правила не согласовано с @LM.
**Причина:** следовал внутренним документам (`ADR-002`, `REQUIREMENTS N-12`,
`bounded-context-map`), которые описывали единый сервис с несколькими BC,
вместо того чтобы поднять конфликт «документы vs скилл» на согласование.
**Последствие:** требуется разделение на 3 микросервиса — крупный реворк.

## 1. Целевое состояние

Три самостоятельных микросервиса, каждый по EDM-конвенции:

| Микросервис | BC-маркер | Проекты |
|---|---|---|
| **Messages** | `IMessages : IBoundedContext` (переименование `IChat`) | `Messages.Api`, `Messages.Application`, `Messages.Domain`, `Messages.DomainServices`, `Messages.Storage`, `Messages.InternalContracts` |
| **Agents** | `IAgents` | `Agents.Api`, `Agents.Application`, `Agents.Domain`, `Agents.DomainServices`, `Agents.Storage`, `Agents.InternalContracts` |
| **AccessControl** | `IAccessControl` | `AccessControl.Api`, `AccessControl.Application`, `AccessControl.Domain`, `AccessControl.DomainServices`, `AccessControl.Storage`, `AccessControl.InternalContracts` |

Общее выносится в переиспользуемый модуль (не отдельный сервис):
`Chat.Shared` — JWT-миддлвар, identity, общие контракты ошибок.

> **Переименование подтверждено владельцем (2026-12-13):** по скиллу — да.

## 2. Транспорт между сервисами

**Решение владельца: HTTP.** Синхронные вызовы между сервисами:

- `Messages → Agents`: `GET /agents/resolve?product&role`, `GET /agents/current-session?product&role`
- `Messages → AccessControl`: `GET /access/verdict?subject&target&kind`
- `AccessControl → Agents`: `GET /agents/resolve`

Event bus остаётся внутри каждого сервиса (InMemory, BudgetCqrs-профиль).

## 3. Порты и маршруты

Норма транспорта/портов — в каноне: [2026-12-13-bc-microservices-canon.md](2026-12-13-bc-microservices-canon.md)
(§«три порта 8090/8091/8092»). Здесь — только исполнение инфраструктурой.

**Решение @DO (13.12, проверено на dev+prod):** 8091/8092 свободны (заняты: 8080, 8090, 8081 Caddy,
8096-8099 XDiary). Внешний вход — **существующий префикс `/chat`** (Caddy `handle_path /chat/*` уже
работает, tailnet `https://xdiary-vps1.taile0b6ee.ts.net:8443/chat`); разводим по ПОДпутям, чтобы не
сломать плагин/роли/фронт:

| Сервис | Порт (loopback) | Внешний путь (Caddy) |
|---|---|---|
| Messages | 8090 | `/chat/messages/*` + legacy `/chat/hc`, `/chat/metrics` (catch-all `/chat/*` → 8090) |
| Agents | 8091 | `/chat/agents/*` |
| AccessControl | 8092 | `/chat/access/*` |

Порядок `handle` в Caddy: сначала `/chat/agents/*`, `/chat/access/*`, затем catch-all `/chat/*` —
иначе catch-all перехватит. Каждый сервис: свой `/hc` и `/metrics`; метка `service` в метриках:
`chat` (Messages — сохранить, чтобы дашборды не сломались), `chat-agents`, `chat-access`.
Внутренние вызовы — только loopback/машинный service-token (канон, §JWT).

## 4. JWT (вопрос к архитектору)

Сейчас JWT валидирует `Chat.Api` (ADR-002 «JWT в Chat MS»). После разделения варианты:

- (а) общий `Chat.Shared` JWT-миддлвар, подключённый в каждом сервисе — единый ключ;
- (б) валидация только в Messages, Agents/AccessControl доверяют только internal-сети;
- (в) APIM/gateway валидирует, сервисы — нет.

**Решение принимает @AR**; от него зависит объём `Chat.Shared`.

## 5. Фазы

### Фаза 0 — канон
- @AR согласует этот документ.
- @LM фиксирует в плане; @BE/DO получают задачи.

### Фаза 1 — механическое разделение проектов
- Создать `Messages.*`, `Agents.*`, `AccessControl.*`; разнести файлы по контекстам.
- Сменить root namespace и BC-маркеры, переименовать `IChat` → `IMessages`.
- `Chat.Shared`: JWT/identity/общие ошибки.
- `dotnet build` зелёный; тесты компилируются.

### Фаза 2 — раздельные точки композиции
- `Messages.Api`, `Agents.Api`, `AccessControl.Api` с отдельными `Program.cs`.
- Убрать прямые ссылки Application→чужой DbContext; только HTTP-клиенты.

### Фаза 3 — раздельные Storage и миграции
- `Messages.Storage` / `Agents.Storage` / `AccessControl.Storage`.
- Разнести `ReadDbContext` на три контекста; миграции — по сервисам.
- Таблицы: `messages/inbox/last_read` → Messages; `agents/agent_session_reservations` → Agents; `agent_access/delegation_audit` → AccessControl.

### Фаза 4 — межсервисные HTTP-клиенты
- `Messages` → Agents (resolve/current-session), → AccessControl (verdict).
- Таймауты, ретраи, деградация (fail-closed для verdict).
- Интеграционные тесты на реальном PostgreSQL по каждому сервису.

### Фаза 5 — CI/Docker/deploy
- CI matrix на 3 сервиса; отдельные образы и тэги.
- `deploy-chat.sh` и `smoke-chat-api.ps1` — по сервисам.
- Плагин `dsh-plugin-chat`: baseUrl на три сервиса (если порты разошлись).

### Фаза 6 — cutover
- `dev → smoke rc=0 → prod` по очереди: Agents → AccessControl → Messages.
- Бэкап и откат на каждом шаге.
- Финальный гейт: 17 ролей, heartbeat, доставка в неактивный тред, A5/A6/A7, 401/403.

## 6. Критерии приёмки

- [ ] В `src/` нет BC, вложенных в чужой `.Api`.
- [ ] Три сервиса собираются и поднимаются независимо.
- [ ] Соответствие «один BC = один `.Api`» подтверждено @AR по структуре проекта.
- [ ] Межсервисные вызовы только HTTP.
- [ ] Миграции применяются на чистой БД по каждому сервису.
- [ ] Полный smoke rc=0 на dev, затем prod.
- [ ] Функциональные инварианты A5/A6/A7, 401/403, доставка — без регресса.

## 7. Риски

| Риск | Митигация |
|---|---|
| Прод работает на слитом сервисе | cutover по одному сервису, бэкап, откат |
| HTTP-вызовы добавляют отказную точку | fail-closed verdict, ретраи, таймауты, мониторинг |
| Дублирование JWT-логики | единый `Chat.Shared` (решение @AR) |
| Смешение миграций | отдельные `Migrations/` на сервис, проверка на чистой БД |

## 8. Открытые вопросы

1. Порты/маршруты и Caddy — @DO + @AR (§3).
2. JWT — @AR (§4).
3. Имя сервиса сообщений: `Messages` (подтверждено владельцем «переименовываем»).
