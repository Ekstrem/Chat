# Materialized Views: Сообщения (Messages)

> Зелёное поле: физических таблиц нет — это **замысел** проекций, а не состояние. Сверка «поля ⊆ DDL» — на этапе реализации.

## Проекция (ReadModel)

| Store | Тип | Обслуживает |
|---|---|---|
| `messages` | ReadModel (keyPath `id`) | Сводка «что нового», Поиск по истории, резолв `id` для `AddAttachment`/`ReadMessage` |
| `inbox` | MV (по адресату) | `read_inbox()` — `→ @мой_тег`, только новое (F-12) |
| `last_read` | MV (последнее значение) | курсор «с последней прочитанной метки» (F-12) |

`last_timestamp` («последняя метка») — производная `MAX(messages.timestamp)`, отдельного store нет.

## Store: messages

| Поле | Тип | Источник |
|---|---|---|
| id | uuid PK | фреймворк DF (`<guid, long>`) |
| product | string | сущность (AR) |
| role | string | сущность (AR) — автор |
| timestamp | long | сущность (AR) — `Version` (Unix ms) |
| to | string[] | VO Addressee (1..n) |
| text | string | VO Text |
| attachments | uuid[] | VO Attachment (0..n) |
| replyTo | uuid\|null | VO Reply (0..1) |
| extendedFields | json (Dictionary<string, string>) | VO ExtendedFields (0..1) |
| readReceipts | json[] `{addressee: string, moment: long}` | VO ReadReceipt (0..n) |
| createdAt / updatedAt | string | системное |

## MV: inbox

| Поле | Тип | Источник |
|---|---|---|
| role | string (key) | адресат (`to`, при `MessageSent`) |
| messageId | uuid (key) | `messages.id` |
| timestamp | long | `messages.timestamp` |
| readAt | long\|null | `MessageRead.moment` (по адресату) |

## MV: last_read

| Поле | Тип | Источник |
|---|---|---|
| role | string (key) | адресат |
| lastReadAt | long\|null | `max(MessageRead.moment)` по адресату |

## Проекционные правила (событие → действие)

| Событие | `messages` | `inbox` | `last_read` |
|---|---|---|---|
| `MessageSent` | INSERT | INSERT (по каждому адресату `to`) | — |
| `AttachmentAdded` | PUT `attachments` | — | — |
| `MessageRead` | PUT `readReceipts` | PUT `readAt` (по адресату) | upsert `lastReadAt = max(moment)` |

## Индексы

- `messages.timestamp` — сортировка сводки и поиска.
- `messages.to` (multi-value) — фильтр по адресату (резервный путь без `inbox`).
- `inbox.role` + `inbox.timestamp` — `read_inbox()`.
- `inbox.readAt` — фильтр непрочитанного.

## Вне скоупа (query)

- `invariants_state` (здоровье: без потерь / без дублей / порядок / кодировка) — не проекция чтения, живёт в мониторинге.
- `Открытые запросы`, `Счётчик молчаний` — модели чтения BC-Агентская коммуникация (про `Запрос`), будут в её `05-materialized-views.md`.
