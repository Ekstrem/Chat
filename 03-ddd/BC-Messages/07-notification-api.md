# Notification API: Сообщения (Messages) — SSE server-push

> **Статус:** TOBE — контракт принят ADR-001, реализация предстоит.  
> **Источник:** [ADR-001](../../04-architecture/ADL/ADR-001-event-notification-transport.md).  
> **Назначение:** Published Language канала: серверная инициатива «новое сообщение адресовано роли».  
> **Граница:** не заменяет команды/запросы (03/04); не содержит доменные VO. Полное сообщение
> читается агентом через MCP `chat_inbox`.

## Место в API-поверхности

| Тип | Файл | Инициатива |
|---|---|---|
| Команды | [03-command-api.md](03-command-api.md) | агент → Chat MS |
| Запросы чтения | [04-query-api.md](04-query-api.md) | агент → Chat MS |
| **Уведомления** | **07-notification-api.md** | **Chat MS → DSH-адаптер** |

Уведомления — не pull, а server-push. DSH-адаптер открывает долгоживущий HTTP-запрос.
Авторитетное состояние сообщения и читаемости остаётся в командах/запросах и MCP.

## Интеграционное событие `chat.message-addressed.v1`

Публикуется **после успешной доменной фиксации** `SendMessage`. Одно событие на одного
фактического адресата; `ALL` разрешается в роли до публикации.

```json
{
  "eventId": "4c6f2f46-9a13-4b0f-a43c-b3adf58f3d64",
  "eventType": "chat.message-addressed.v1",
  "occurredAt": 1796112000000,
  "version": 1796112000000,
  "product": "Chat",
  "messageId": "c83263bc-980b-406d-aad7-8698fbba6494",
  "from": "@BE",
  "to": "@AR",
  "correlationId": "d4a9671e-f7a7-4e5f-9567-934eb4e2bb58"
}
```

| Поле | Тип | Обяз. | Назначение |
|---|---|---|---|
| `eventId` | UUIDv4 string | да | ключ dedup/replay; стабилен при повторе того же факта |
| `eventType` | string | да | ровно `"chat.message-addressed.v1"`; версионирование Published Language |
| `occurredAt` | long | да | время доменного факта, Unix ms; не гарантия глобального порядка |
| **`version`** | long | да | **версия агрегата после `SendMessage`** (DTF `Version`, монотонная, ставится `CommandVersion.Resolve`). Условие завершения для адаптера: уведомление «доехало», когда Read Store зафиксировал `version ≥ version` |
| `product` | string | да | проект **отправителя** (штамп); граница подписки на stream |
| `messageId` | UUIDv4 string | да | pointer для последующего `chat_inbox` |
| `from` | string | да | роль автора для pointer-уведомления |
| `to` | string | да | адресат `(product, role)` получателя — по контракту `02-aggregate-canvas` §Addressee |
| `correlationId` | UUIDv4 string | нет | сквозная трассировка; не ключ доставки |

**`version` ≠ `occurredAt`.** При обычной отправке они равны (метка = версия). Различаются при
коррекции монотонности (`CommandVersion.Resolve` поднял `version` выше запрошенной метки) и после
будущих событий агрегата. Адаптер сравнивает по `version`, не по времени.

**Правила расширения:** additive optional поля допустимы, потребитель их игнорирует.
Несовместимое изменение получает новый `eventType` с `v2` и отдельный endpoint/stream.

### Почему в событии нужна версия: гонка «уведомление раньше проекции»

SSE-уведомление приходит из integration log **сразу после** commit. Read Store (MV `inbox`)
обновляется **асинхронно** проектором. Без версии адаптер делает один `chat_inbox`, видит пусто —
и теряет сообщение. С версией появляется **проверяемое условие**:

```text
получено event(version=V, messageId=M)
  loop (bounded, backoff):
    inbox = chat_inbox(product, role)
    if M ∈ inbox.messages:          ← сообщение в выдаче — будим (независимо от курсоров)
        deliver pointer; exit
    if inbox.storeVersion >= V:     ← хранилище зафиксировало V, но M нет → не адресовано / уже прочитано
        skip; exit
    sleep(backoff); retry
  on bound exceeded → pending, polling fallback (не терять)
```

**Порядок проверок критичен.** Сначала — наличие `messageId` в выдаче, только потом `storeVersion`.
`readUpTo` (курсор **роли**) и `storeVersion` (граница **хранилища**) независимы: роль может
отставать (`readUpTo < V`) при уже зафиксированной проекции. Проверка «`storeVersion >= V` и
`readUpTo < V` → skip» **теряет адресованное сообщение**. `storeVersion` — критерий skip только
при **отсутствии** `messageId` в `messages`. Это проверяется кейсом
`adr001-retry-oracle.py` «role cursor lags but store fixed AND message present → must NOT skip».

Для этого `InboxView` должен вернуть **границу зафиксированного состояния Read Store**, а не
только курсор роли. Курсор `readUpTo` — «до чего прочитала роль»; `storeVersion` — «до чего
доехала проекция». Это разные величины: роль может отставать, хранилище — нет.

## SSE endpoint

```
GET /notifications/stream?product=Chat
Accept: text/event-stream
Last-Event-ID: 4c6f2f46-9a13-4b0f-a43c-b3adf58f3d64
```

| Атрибут | Значение |
|---|---|
| Content-Type | `text/event-stream`; кодировка UTF-8 |
| Cache | `Cache-Control: no-cache` / `no-store` |
| Heartbeat | SSE comment `: heartbeat\n\n`; интервал настраиваемый, меньше прокси-idle |
| Replay | по `eventId` из durable integration log; события после переданного `Last-Event-ID` |
| Отсутствующий `Last-Event-ID` | клиент без начальной позиции получает текущий поток без replay |
| Невозможность продолжить | явный resync-маркер или `400`, а не молчаливый skip |

### Формат SSE-фрейма

```text
id: 4c6f2f46-9a13-4b0f-a43c-b3adf58f3d64
event: chat.message-addressed.v1
data: {"eventId":"4c6f2f46-9a13-4b0f-a43c-b3adf58f3d64","eventType":"chat.message-addressed.v1","occurredAt":1796112000000,"version":1796112000000,"product":"Chat","messageId":"c83263bc-980b-406d-aad7-8698fbba6494","from":"@BE","to":"@AR"}
```

- `id` — равен `eventId`, используется клиентом для dedup и `Last-Event-ID`.
- `event` — `eventType`.
- `data` — полный JSON integration event.
- Пустая строка завершает фрейм.

### Завершение и возобновление

- Сервер может закрыть stream (перегрузка, деплой, таймаут). Клиент переподключается с
  `Last-Event-ID` последнего успешно обработанного события.
- При каждом успешном событии клиент **физически сохраняет pending-state** (событие + cursor)
  до `agent.followup`.
- Дубликат того же `eventId` через SSE, replay или параллельный polling **не должен**
  вызывать повторный `agent.followup`.
- После reconnect клиенту нужен `resync` только если серверный cursor ушёл дальше, чем
  позволяет локальный TTL.

### Ограничения сервера

- Один stream на подписку `product`; роли мультиплексируются.
- Bounded in-memory buffer на медленного/недоступного потребителя; disconnect вместо
  неограниченного роста.
- Максимальное количество одновременных streams настраиваемо.

## Коды ответов

| Код | Когда |
|---|---|
| 200 | stream установлен, события передаются |
| 400 | невалидный параметр подписки (например, неизвестный `product`) |
| 503 | слишком много streams / перегрузка; клиент должен отступить и попробовать позже |
| 5xx | ошибка сервера; `X-Correlation-Id` по общим правилам api-index |

## Потребители

| Потребитель | Использование |
|---|---|
| DSH notification adapter | получает `chat.message-addressed.v1` → dedup → `agent.followup(pointer)` |
| Polling fallback (тот же адаптер) | при недоступности SSE возвращается к `GET /messages/recent` |
| Будущие внешние системы | могут подписаться на тот же Published Language без DSH |

## Не в контракте (остаётся в ADR-001)

- Внутренняя реализация durable log и перевода домен → интеграция;
- DSH notification adapter, pending-state и `agent.followup`;
- proxy tuning, heartbeat-интервал, bounded buffer;
- конкретные метрики, логи и алерты.