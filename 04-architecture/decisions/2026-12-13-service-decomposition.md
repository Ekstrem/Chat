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

## 1. Раскладка: отдельный репозиторий на микросервис

Норма edm-net: **один микросервис = один репозиторий**, внутри `src/{Context}.sln` и
проекты `src/{Context}.*` (`implementation-guide.md`, `github-actions.md`).
Код микросервисов **не складывается в `src/` репозитория Chat**. Целевые пути:

```
C:\Users\About\Documents\GitHub\
  Chat\                  # платформа: 03-ddd, 04-architecture, 7-deploy, dsh-plugin-chat, LoopMaker
                         # (кода микросервисов больше нет)
  Chat.Messages\         # репозиторий микросервиса Messages
  Chat.Agents\           # репозиторий микросервиса Agents
  Chat.AccessControl\    # репозиторий микросервиса AccessControl
  Chat.Shared\           # общий NuGet-пакет: JWT/identity/service-token
```

Каждый репозиторий микросервиса повторяет структуру edm-net:

```
{Repo}\
  .github\workflows\ci.yml      # шаблон edm-net github-actions.md, {Context}
  Dockerfile                    # шаблон edm-net github-actions.md, {Context}
  Directory.Build.props         # NU1603 в WarningsAsErrors
  src\
    {Context}.sln
    {Context}.Api\
    {Context}.Application\
    {Context}.Domain\
    {Context}.DomainServices\
    {Context}.Storage\
    {Context}.InternalContracts\
    {Context}.Domain.Tests\
    {Context}.IntegrationTests\
```

Конкретно:

| Репозиторий (папка) | solution | проекты |
|---|---|---|
| `C:\Users\About\Documents\GitHub\Chat.Messages` | `src\Messages.sln` | `Messages.Api`, `Messages.Application`, `Messages.Domain`, `Messages.DomainServices`, `Messages.Storage`, `Messages.InternalContracts`, `Messages.Domain.Tests`, `Messages.IntegrationTests` |
| `C:\Users\About\Documents\GitHub\Chat.Agents` | `src\Agents.sln` | `Agents.Api`, `Agents.Application`, `Agents.Domain`, `Agents.DomainServices`, `Agents.Storage`, `Agents.InternalContracts`, `Agents.Domain.Tests`, `Agents.IntegrationTests` |
| `C:\Users\About\Documents\GitHub\Chat.AccessControl` | `src\AccessControl.sln` | `AccessControl.Api`, `AccessControl.Application`, `AccessControl.Domain`, `AccessControl.DomainServices`, `AccessControl.Storage`, `AccessControl.InternalContracts`, `AccessControl.Domain.Tests`, `AccessControl.IntegrationTests` |
| `C:\Users\About\Documents\GitHub\Chat.Shared` | `src\Chat.Shared.sln` | `Chat.Shared` (NuGet: JWT-миддлвар, identity, service-token) |

`Chat.Shared` подключается в три сервиса как versioned NuGet-пакет (не project reference
между репозиториями): каждый сервис собирается независимо.

### Сохранение истории при переносе

- `Chat.Agents.Domain` / `Chat.AccessControl.Domain` / Messages-проекты переносятся в новые
  репозитории через `git subtree split -P <path>` → отдельная ветка → новый репозиторий.
- `Chat.Api` не переносится целиком: контроллеры делятся по сервисам, history сохраняется
  только для доменных проектов; композиционные проекты создаются заново по шаблону.

### Таблица «контекст → дискавери → репозиторий кода»

| Имя контекста | Артефакты дискавери | Репозиторий кода микросервиса |
|---|---|---|
| **Messages** | `03-ddd/BC-Messages/` (`01`–`08`) | `C:\Users\About\Documents\GitHub\Chat.Messages\` → `src\Messages.*` |
| **Agents** | `03-ddd/BC-Agents/` (`01`–`06`) | `C:\Users\About\Documents\GitHub\Chat.Agents\` → `src\Agents.*` |
| **AccessControl** | `03-ddd/BC-Access-Control/` (`01`–`05` + `client-paths.md`) | `C:\Users\About\Documents\GitHub\Chat.AccessControl\` → `src\AccessControl.*` |
| **Communication** | `03-ddd/BC-Communication/01-context-canvas.md` | кода нет (только дискавери) |
| **Registry** (заменён Agents) | `03-ddd/BC-Registry/01-context-canvas.md` | кода нет (легаси) |
| **Board** (TOBE) | `03-ddd/BC-Board/01-context-canvas.md` | кода нет (analysis) |

> **Принято этим планом:** репозиторий `Chat` остаётся платформенным (документы, deploy,
> плагин); три микросервиса получают отдельные репозитории-папки. Если владелец захочет
> иное имя/место — это правится здесь одной строкой до старта Фазы 1.

## 1.2 Статус исполнения

> **2026-12-13, решение владельца (вариант В):** отдельные репозитории отменены.
> Все сервисы живут в одном репозитории (monorepo), границы BC/порты/БД/образы
> сохраняются. Актуальная раскладка: `2026-12-13-monorepo-layout.md`. Таблица ниже —
> история исполнения до решения; целевой репозиторий (Chat или Chat.Services)
> определяется владельцем, рекомендация @AR — существующий Chat.

| Репозиторий | Статус | Коммит | CI |
|---|---|---|---|
| `Chat.Shared` | JWT/identity пакет 0.1.0 | `f63fc86` | — (библиотека) |
| `Chat.Agents` | Domain+Storage+Api+8091+Docker+CI+integration | `c5f2a78` | [49132882796](https://github.com/Ekstrem/Chat.Agents/actions/runs/49132882796) ✅ |
| `Chat.AccessControl` | Domain+Storage+Api+8092+Docker+CI | `7de142f` | [49133460041](https://github.com/Ekstrem/Chat.AccessControl/actions/runs/49133460041) ✅ |
| `Chat.Messages` | Domain+Storage+Api+8090+Docker+CI+SSE | `6d78aa5` | [49136263691](https://github.com/Ekstrem/Chat.Messages/actions/runs/49136263691) ✅ |
| blue-green cutover | требует инфраструктуры @DO | — | — |

## 1.1 Целевое состояние проектов

Три самостоятельных микросервиса, каждый по EDM-конвенции:

| Микросервис | BC-маркер | Проекты |
|---|---|---|
| **Messages** | `IMessages : IBoundedContext` (переименование `IChat`) | `Messages.Api`, `Messages.Application`, `Messages.Domain`, `Messages.DomainServices`, `Messages.Storage`, `Messages.InternalContracts` |
| **Agents** | `IAgents` | `Agents.Api`, `Agents.Application`, `Agents.Domain`, `Agents.DomainServices`, `Agents.Storage`, `Agents.InternalContracts` |
| **AccessControl** | `IAccessControl` | `AccessControl.Api`, `AccessControl.Application`, `AccessControl.Domain`, `AccessControl.DomainServices`, `AccessControl.Storage`, `AccessControl.InternalContracts` |

Общее выносится в отдельный пакет `Chat.Shared` (репозиторий `Chat.Shared`).


## 2. Транспорт между сервисами

**Решение владельца: HTTP.** Синхронные вызовы между сервисами:

- `Messages → Agents`: `GET /agents/resolve?product&role`, `GET /agents/current-session?product&role`
- `Messages → AccessControl`: `GET /access/verdict?subject&target&kind`
- `AccessControl → Agents`: `GET /agents/resolve`

Event bus остаётся внутри каждого сервиса (InMemory, BudgetCqrs-профиль).

## 3. Порты и маршруты

Норма транспорта/портов — в решении: [2026-12-13-bc-microservices.md](2026-12-13-bc-microservices.md)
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
Внутренние вызовы — только loopback/машинный service-token (решение, §JWT).

## 4. JWT

Норма — [2026-12-13-bc-microservices.md](2026-12-13-bc-microservices.md): вариант **(а)**
общий `Chat.Shared` JWT-миддлвар в каждом сервисе, единый `iss=chat`/`aud=chat`, внутренние
вызовы — машинный `service-token` (`kind=service`). Здесь только следствие для раскладки:
`Chat.Shared` — отдельный репозиторий/пакет, подключается в три сервиса.

## 5. Фазы

### Фаза 0 — согласование решения
- @AR согласует этот документ.
- @LM фиксирует в плане; @BE/DO получают задачи.

### Фаза 1 — репозиторий `Chat.Agents` (первый сервис)
- Создать папку-репозиторий `C:\Users\About\Documents\GitHub\Chat.Agents` (git init + remote).
- `src\Agents.sln` и проекты: `Agents.Api/.Application/.Domain/.DomainServices/.Storage/.InternalContracts`,
  тесты `Agents.Domain.Tests/.IntegrationTests`.
- Перенести `Chat.Agents.Domain` через `git subtree split` (история сохраняется).
- `Chat.Shared` как NuGet (JWT/identity/service-token).
- Своя БД `chat_agents`, порт 8091, свой `Dockerfile`, свои `Migrations/`, свой CI.
- Старый `Chat` продолжает работать; маршрут `/chat/agents/*` включается blue-green.
- Критерий: сборка, тесты, smoke rc=0, обратная совместимость.

### Фаза 2 — репозиторий `Chat.AccessControl`
- Аналогично: `C:\Users\About\Documents\GitHub\Chat.AccessControl`, `src\AccessControl.sln`.
- БД `chat_access`, порт 8092, маршрут `/chat/access/*`.

### Фаза 3 — репозиторий `Chat.Messages`
- `C:\Users\About\Documents\GitHub\Chat.Messages`, `src\Messages.sln`.
- Перенос Messages-проектов; БД `chat_messages`, порт 8090.
- После cutover старый `Chat\src` очищается: в `Chat` остаются только docs/deploy/plugin.

> **Порядок:** Agents → AccessControl → Messages (Agents — upstream для остальных).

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

- [ ] Каждый микросервис лежит в **своём репозитории-папке**: `Chat.Messages`, `Chat.Agents`, `Chat.AccessControl`.
- [ ] В каждом репозитории есть `src/{Context}.sln` и полный набор `{Context}.*` по edm-net.
- [ ] В `Chat\src` не остаётся кода чужих контекстов; `Chat` — платформа (docs/deploy/plugin).
- [ ] `Chat.Shared` — отдельный NuGet-пакет, три сервиса собираются независимо.
- [ ] Межсервисные вызовы только HTTP; общих таблиц/БД нет (database per service).
- [ ] У каждого сервиса свой `Dockerfile`, свой CI, свой `/hc` и `/metrics`.
- [ ] Миграции применяются на чистой БД каждого сервиса.
- [ ] Полный smoke rc=0 на dev, затем prod; A5/A6/A7, 401/403, доставка — без регресса.

## 7. Риски

| Риск | Митигация |
|---|---|
| Прод работает на слитом сервисе | cutover по одному сервису, бэкап, откат |
| HTTP-вызовы добавляют отказную точку | fail-closed verdict, ретраи, таймауты, мониторинг |
| Дублирование JWT-логики | единый `Chat.Shared` NuGet-пакет |
| Потеря git-истории при переносе | `git subtree split` для доменных проектов |
| Смешение миграций | отдельные `Migrations/` в каждом репозитории |

## 8. Зафиксированные решения

1. **Раскладка:** отдельные репозитории-папки `Chat.Messages`, `Chat.Agents`, `Chat.AccessControl`, `Chat.Shared`; `Chat` — платформенный (docs/deploy/plugin).
2. **Имена:** `Messages` / `Agents` / `AccessControl` (владелец: «переименовываем»).
3. **Порты/маршруты:** 8090/8091/8092; Caddy `/chat/messages|agents|access` (§3).
4. **JWT:** вариант (а) по норме, `Chat.Shared` в каждом сервисе, service-token для внутренних вызовов (§4).
5. **Порядок:** Agents → AccessControl → Messages; непрерывность чата до Фазы 6 (runbook §6).
