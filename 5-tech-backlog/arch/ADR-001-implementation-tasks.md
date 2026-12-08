# Задачи реализации ADR-001: уведомления через SSE

> **Источник:** [ADR-001](../../04-architecture/ADL/ADR-001-event-notification-transport.md) · статус «2. Принято».  
> **Дата:** 2026-12-01 · **Автор:** @AR.  
> **Назначение:** сформулировать задачи для @BE, @DO, @TE с критериями приёмки. @TL присваивает номера.

## BE-01. Интеграционное событие `chat.message-addressed.v1`

**Вход:** доменный факт о зафиксированном сообщении.  
**Контракт:** [ADR-001 §2](#2-публичное-интеграционное-событие).

| Критерий | Как проверить |
|---|---|
| Перевод выполняется после успешной доменной фиксации | юнит: домен не зафиксирован → событие отсутствует |
| `eventId` стабилен при повторной публикации того же факта | юнит: два вызова с одним исходным событием → одинаковый `eventId` |
| Fan-out по адресатам до публикации; один факт на `to` | юнит: multi-адресат даёт два факта с разными `to`, одинаковыми `messageId` |
| В событии нет `text`, `attachments`, `extendedFields`, внутренних VO и DSH `sessionId` | сравнение JSON интеграционного события с доменным; лишние поля отсутствуют |
| Совместимость: additive optional → consumer ignores | юнит: payload с одним лишним полем → валидно |

## BE-02. Durable integration event log

| Критерий | Как проверить |
|---|---|
| Integration log физически сохранён до публикации в SSE | интеграционный: перезапуск после записи log, но до SSE → replay отдаёт событие |
| Нет окна «домен зафиксирован, log — нет» | атомарный outbox с доменным commit либо восстановление из Event Store |
| Replay по `eventId` отдаёт ровно те же поля | интеграционный: запись → чтение по `eventId` → поля byte-в-byte |
| Повторная запись того же `eventId` не создаёт вторую строку | юнит: идемпотентный upsert/unique constraint |

## BE-03. SSE notification endpoint

**Маршрут:** `GET /notifications/stream?product=Chat` (логический; точный URI и DTO — @BE).

| Критерий | Как проверить |
|---|---|
| `Content-Type: text/event-stream`, UTF-8, без cache | интеграционный: HTTP-заголовки ответа |
| `id` = `eventId`, `event` = тип, `data` = полный JSON **с `version`** | интеграционный: парсинг трёх полей SSE-фрейма; `version` — версия агрегата из `CommandVersion.Resolve`, не `UtcNow` адаптера |
| `Last-Event-ID` при reconnect: replay последующих событий | интеграционный: три события, disconnect после второго, reconnect с `id` второго → получено третье |
| Нет молчаливого пропуска при невозможности продолжить cursor | интеграционный: несуществующий `Last-Event-ID` → 400 или явный resync-маркер |
| Heartbeat — SSE comment, интервал настраиваем | интеграционный: idle без событий → приходит `: heartbeat\n\n`; не считается событием |
| Bounded in-memory buffer; медленный потребитель отключается | нагрузочный: клиент завис → сервер не растёт в памяти; disconnect; replay возможен |
| Один stream на подписку; роли мультиплексируются по `to` | интеграционный: два адресата в одном stream → разные `to` в data |

## BE-04. DSH notification adapter

> **Место:** `dsh-plugin-chat`, расширение существующего push-адаптера либо новый модуль.
> **Зависит от BE-002** ([маркер прочитанного в сервисе](../back-end/BE-002.md)): адаптер
> **не заводит** локальный `cursor`/`seen` — `Last-Event-ID` → серверный integration log,
> «прочитано» → `ReadCursor`, pending → per-сессия файл. Иначе второй EPERM.

| Критерий | Как проверить |
|---|---|
| Исходящее SSE-соединение; не входящий HTTP/gRPC listener | проверка запущенного процесса: нет новых слушающих портов |
| Валидация `eventType`, обязательных полей и `product` | юнит: невалидный JSON / неизвестный тип → не будит |
| Durable локальный pending-state ДО пробуждения | интеграционный: crash после записи pending → старт → followup отправлен |
| Dedup по `eventId`: повтор SSE/replay/polling → один followup | интеграционный: три повтора одного `eventId` → один вызов `agent.followup` |
| TTL pending не позволяет старому replay будить роль повторно | временной: запись → ждать > TTL → replay того же `eventId` → не будит |
| Роль → сессия через существующую карту; если сессия закрыта — pending | интеграционный: закрытая сессия → pending; открытие через другой механизм → followup |
| `agent.followup()` с pointer-нотификацией | интеграционный: текст содержит `messageId`, не полный текст сообщения |
| При недоступности SSE — polling fallback без дублей | интеграционный: stop SSE → polling active; dedup по `eventId`/`messageId` |
| **Retry до фиксации проекции**: получив `event(version=V, messageId=M)`, адаптер циклически `chat_inbox`; **порядок критичен**: (1) `M ∈ inbox.messages` → будим; (2) иначе `inbox.storeVersion >= V` → skip; (3) иначе backoff + retry | интеграционный: событие раньше проекции → после фиксации одно пробуждение; **роль отстаёт (`readUpTo<V`), хранилище зафиксировало, M в выдаче → deliver, НЕ skip**; `storeVersion>=V` и M нет → skip без пробуждения. Oracle: `adr001-retry-oracle.py` 7/7 |
| **Превышение retry-bound** → pending + polling fallback, не потерять | интеграционный: проекция не фиксируется N попыток → pending; после фиксации — одно пробуждение |

## BE-05. Тесты реализации (юнит и интеграционные)

| # | Что тестируется | Тип | Ключевой кейс |
|---|---|---|---|
| T-BE-01 | Translation: domain → integration event | юнит | поля, fan-out, отсутствие VO, стабильный eventId |
| T-BE-02 | Translation: additive field → consumer ignores unknown | юнит | лишнее поле не ломает валидацию |
| T-BE-03 | Integration log: запись и replay по `eventId` | интеграционный | поля совпадают byte-в-byte |
| T-BE-04 | Integration log: атомарность с доменным commit | интеграционный | нет окна «commit есть, log — нет» после перезапуска |
| T-BE-05 | Integration log: идемпотентность повторной записи | юнит | тот же `eventId` → одна строка |
| T-BE-06 | SSE endpoint: заголовки, кодировка, фреймы | интеграционный | `Content-Type`, `id/event/data`, UTF-8 |
| T-BE-07 | SSE endpoint: `Last-Event-ID` и replay | интеграционный | reconnect → пропущенные события, без дублей |
| T-BE-08 | SSE endpoint: неизвестный `Last-Event-ID` | интеграционный | явная ошибка/маркер, не молчаливый skip |
| T-BE-09 | SSE endpoint: heartbeat | интеграционный | idle → comment, не считается событием |
| T-BE-10 | SSE endpoint: bounded buffer при медленном клиенте | нагрузочный | память не растёт, клиент отключён, replay возможен |
| T-BE-11 | Adapter: dedup по `eventId` | юнит | три одинаковых → один вызов followup |
| T-BE-12 | Adapter: pending-state переживает crash | интеграционный | запись pending → crash → старт → followup |
| T-BE-13 | Adapter: TTL pending блокирует старый replay | временной | старый eventId после TTL → не будит |
| T-BE-14 | Adapter: закрытая сессия → pending | интеграционный | нет открытой сессии → pending; открытие → ровно один followup |

## DO-01. Прокси-конфигурация для SSE

| Критерий | Как проверить |
|---|---|
| SSH-туннель и (TOBE) Caddy **не буферизуют** `text/event-stream` | открыть stream → отправить событие → задержка на клиенте ≤ 1с |
| Таймауты идла выше heartbeat-интервала | stream без событий живёт > 2× heartbeat без разрыва |
| Сжатие отключено для `text/event-stream` | заголовки ответа не содержат `Content-Encoding` для SSE |
| Прокси не добавляет chunked transfer, ломающий фреймы | интеграционный: SSE-парсер клиента не видит лишних границ чанков |
| При обрыве stream не залипает в half-open; reconnect работает | оборвать SSH → wait < heartbeat → reconnect успешен |

## DO-02. Эксплуатация и наблюдаемость SSE

| Критерий | Как проверить |
|---|---|
| Метрика «активные SSE streams» и «reconnect count» доступна | `GET /hc` или metrics endpoint — значение ≥ 0 |
| `deploy-chat.sh` не ломает активные SSE-потоки при выкатке | выкатка с одним подключённым stream → reconnect, без потери событий |
| Ранбук описывает, как диагностировать «SSE не идёт» | команда/скрипт показывает: stream открыт, последний eventId, heartbeat ok |
| Polling fallback описан и включается без ручного вмешательства | выключить SSE-серверную часть → адаптер переходит на polling |

## TE-01. End-to-end приёмочные тесты

**Стенд:** dev (VPS-2), реальный PostgreSQL и реальный DSH-профиль. Каждый тест — негативный кейс при провале.

| # | Сценарий | Given | When | Then |
|---|---|---|---|---|
| T-E2E-01 | Счастливый путь | роль @BE отправляет сообщение → @DO | доменный commit прошёл | `chat.message-addressed.v1` в SSE, `agent.followup` вызван, `chat_inbox` содержит тот же `messageId`; текст в integration event отсутствует |
| T-E2E-02 | Reconnect и replay | три сообщения; stream разорван после второго | reconnect с `Last-Event-ID` второго | получено третье; первые два не пришли повторно; нового followup по ним нет |
| T-E2E-03 | Рестарт DSH | сообщение отправлено, DSH выключен | DSH запущен, адаптер стартует | resume: пропущенное событие получено, `messageId` в inbox, ровно один followup |
| T-E2E-04 | Закрытая сессия → открытие | сессия адресата закрыта | send → событие pending; затем сессия открывается | открытие → один followup, `messageId` виден |
| T-E2E-05 | Дубликат SSE + polling | SSE активно, polling включён параллельно | дубликат приходит и по SSE, и по polling | один вызов `agent.followup`; dedup по `eventId` |
| T-E2E-06 | Multi-адресат → отдельные факты | send `to="@DO + @TE"` | домен фиксирует одно сообщение | два integration факта с разными `to`; пробуждены только @DO и @TE |
| T-E2E-07 | Неизвестная `eventType` / версия | сервер шлёт `chat.message-addressed.v99` | адаптер получает | **не** будит; логирует/поднимает наблюдаемый сбой; polling fallback не ломается |
| T-E2E-08 | Невалидный JSON в SSE data | `data:` не парсится | адаптер получает | не будит, не роняет stream; логирует однократно |
| T-E2E-09 | Прокси НЕ буферизует SSE | Caddy/SSH настроен | send → стоп-секундомер на стороне клиента | событие получено ≤ 1с после `occurredAt` |
| T-E2E-10 | Graceful degradation | SSE endpoint выключен | send → адаптер не может открыть stream | автоматический переход на polling; сообщение доставлено; при восстановлении SSE — возврат без дубля |
| **T-E2E-11** | **Уведомление раньше проекции** | проектор MV `inbox` искусственно задержан (или send сразу после старта) | send → SSE-событие `version=V` пришло **до** строки в `inbox` | адаптер retry: `chat_inbox` возвращает `storeVersion < V`, `messageId` нет → ждёт; после фиксации `messageId` в выдаче → **ровно одно** пробуждение; сообщение не потеряно |
| **T-E2E-12** | **`storeVersion` skip** | сообщение адресовано другой роли | `chat_inbox` → `storeVersion >= V`, `messageId` **отсутствует** | адаптер skip без пробуждения, без бесконечного retry |
| **T-E2E-13** | **Курсор роли отстаёт** | роль давно не читала: `readUpTo < V`, но `storeVersion >= V` и `messageId` **в выдаче** | `chat_inbox` | адаптер **deliver**, не skip — проверка `messageId` идёт **до** `storeVersion`. Регресс на oracle-кейс «must NOT skip» |

## TE-02. Инфраструктурные гейты

| # | Гейт | Где | Критерий |
|---|---|---|---|
| G-01 | Dev smoke с SSE | VPS-2 | T-E2E-01..T-E2E-06 зелёные |
| G-02 | SSH buffering gate | VPS-2 (через туннель) | T-E2E-09 зелёный |
| G-03 | Tailnet/Caddy buffering gate | VPS-2 (TOBE; отдельно от основного цикла) | T-E2E-09 зелёный через Caddy |
| G-04 | Prod после dev | по AGENTS.md | dev → smoke rc=0 → prod; post-deploy round-trip; при падении — откат |

---

## Сводка для @TL — зарегистрировано

> Регистрация @TL `10858403` (2026-12-02 22:45): карточки в зонах XDiary, статус ToDo, P2.
> Порядок для @BE — после раскатки SeedWorks (`#role/be-161-seedworks-rollout`, зелёный CI),
> затем SSE по BE-170..174. Contract-fix (version из Resolve, storeVersion) зафиксирован в BE-170/BE-173.

| Спецификация | Карточка | Исполнитель | Зависит от | Квитанция |
|---|---|---|---|---|
| BE-01 integration event translation | **BE-170** | @BE | — | ✅ `5b6e67f4` (после SeedWorks) |
| BE-02 durable integration log | **BE-171** | @BE | BE-170 | ✅ |
| BE-03 SSE notification endpoint | **BE-172** | @BE | BE-171 | ✅ |
| BE-04 DSH notification adapter + retry | **BE-173** | @BE | BE-172, **BE-002** | ✅ |
| BE-05 implementation tests T-BE-01..14 | **BE-174** | @BE | BE-170..173 | ✅ |
| DO-01 proxy configuration | **DO-160** | @DO | BE-172 | ✅ `7f813cc3` (подготовка сразу) |
| DO-02 runbook and observability | **DO-161** | @DO | DO-160 | ✅ |
| TE-01 end-to-end T-E2E-01..13 | **TE-113** | @TE | BE-170..173, DO-160 | ожидается |
| TE-02 infrastructure gates G-01..04 | **TE-114** | @TE + @DO | TE-113 | ожидается |

**Оракулы для верификации @AR:** `adr001-retry-oracle.py` (BE-173, 7/7), `adr001-sse-replay-oracle.py` (BE-172, 7/7).