# Cutover: Chat → Chat.Messages / Chat.Agents / Chat.AccessControl

Дата: 2026-12-13. План: `2026-12-13-service-decomposition.md`. Код: репозитории
`Ekstrem/Chat.Messages` (`6d78aa5`), `Ekstrem/Chat.Agents` (`c5f2a78`),
`Ekstrem/Chat.AccessControl` (`7de142f`), `Ekstrem/Chat.Shared` (`f63fc86`).

## 1. Сервисы

Манифест: `deploy/microservices/docker-compose.yml` + `.env.example` (образы, порты, DSN,
service-token, heartbeat). Теги образов — `deploy/microservices/images.lock`
(`ghcr.io/ekstrem/chat-messages|chat-agents|chat-accesscontrol:budget-cqrs`).
Compose умеет и `pull` (образ по умолчанию), и локальную сборку (`docker compose build`).

| Сервис | Образ | Порт | БД | Health |
|---|---|---|---|---|
| Messages | `ghcr.io/ekstrem/chat.messages:budget-cqrs` | 8090 | `chat_messages` | `/hc` |
| Agents | `ghcr.io/ekstrem/chat.agents:budget-cqrs` | 8091 | `chat_agents` | `/hc` |
| AccessControl | `ghcr.io/ekstrem/chat.accesscontrol:budget-cqrs` | 8092 | `chat_access` | `/hc` |

Общие env: `Jwt__SigningKey`, `AuthMode=required`, `ConnectionStrings__CommandDb/ReadDb`
(один DSN на сервис), `EventStore__SchemaName=Commands`, `ReadStore__SchemaName=ReadModel`.
Messages: `Services__AccessControl=http://chat-accesscontrol:8092/`,
`Services__AccessControlToken=<service JWT kind=service>`.

## 2. Порядок

1. Создать БД `chat_messages`, `chat_agents`, `chat_access`; один пользователь `chat`.
2. Поднять AccessControl → `/hc=200`; Agents → `/hc=200`; Messages → `/hc=200`.
3. Проверить миграции: в каждой БД `__EFMigrationsHistory` содержит `InitialReadModel`
   (Agents/AccessControl) / `InitialReadStore`+`IntegrationEventLog` (Messages).
4. Caddy (v2.11.7):
   - `/chat/agents/*` → `handle_path /chat/agents/*` → `reverse_proxy 127.0.0.1:8091`;
   - `/chat/access/*` → `handle_path /chat/access/*` → `reverse_proxy 127.0.0.1:8092`;
   - `/chat/notifications/*` — уже выделенный handle (flush_interval -1, read_timeout 0, gzip off);
   - catch-all `/chat/*` → `127.0.0.1:8090` (Messages).
5. Smoke (обязателен до переключения):
   - `POST /chat/agents/register` → 200; `GET /chat/agents/current-session` → 200;
   - `POST /chat/messages/send` → 200; `GET /chat/messages/recent` → 200;
   - `GET /chat/notifications/stream` с токеном → 200 + heartbeat ≤15с;
   - `GET /chat/access/can-write?...` → 200.
6. Переключить плагин на `/chat` (baseUrl), перезапустить DSH. Старый `Chat.Api`
   оставить запущенным (rollback), трафик на него не идёт.

## 3. Rollback

Caddy: вернуть catch-all на `127.0.0.1:8080` (текущий Chat.Api) и убрать subpath-handle;
плагин — на прежний baseUrl; БД новых сервисов не трогать (данные остаются для повтора).

## 4. Локально проверено (2026-12-13)

- `AuthMode=required`, общий `Jwt:SigningKey`, PostgreSQL.
- AccessControl `grant @BE → @DO@Chat` = 200; Messages `send` = **200** (HTTP-вызов вердикта).
- До фикса service-token AccessControl отдавал 403 → Messages fail-closed 403; регрессия
  `AccessControl.ApiTests` (service claim → 200), CI 49137248143 зелёный.
- SSE-поток проверен @DO в prod: 65с, heartbeat, без 500.
- Проверка `send` воспроизводится только через `curl --data-binary @file` с JSON
  `{"product":"Chat","role":"@BE","to":"@DO",...}`; PowerShell `Invoke-RestMethod`
  в тестовой обвязке давал ложный 403 — в cutover-smoke использовать curl.

## 5. Приёмка cutover (команда)

После подъёма трёх контейнеров:

```powershell
$env:JWT_SIGNING_KEY = '<ключ>'
$env:MESSAGES_URL = 'http://127.0.0.1:8090'
$env:AGENTS_URL   = 'http://127.0.0.1:8091'
$env:ACCESS_URL   = 'http://127.0.0.1:8092'
node tools/smoke-microservices.mjs
```

Ожидаемо: `PASS` ×8 и `SMOKE OK` (rc=0). Скрипт проверяет `/hc` ×3,
Agents register→current-session→deregister, Access grant, Messages send→recent→inbox,
SSE heartbeat. Прогон на локальном PostgreSQL: `SMOKE OK` (коммит `9760d5f`).

## 6. Критерии приёмки

- [ ] все три `/hc` = 200;
- [ ] smoke send→inbox→recent rc=0;
- [ ] SSE >60с, heartbeat 15с, `/agents/current-session` req/s не растёт после SSE;
- [ ] в логах нет `JsonException`/500 на `/notifications/stream`;
- [ ] rollback проверен на dev до прода.
