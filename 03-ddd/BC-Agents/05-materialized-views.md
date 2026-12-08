# Materialized Views: Агенты (Agents)

> **Статус:** 0. Черновик на согласование владельца (этап 4 поэтапного пайплайна).
> Замысел проекций, не состояние БД. Вход: события [02-aggregate-canvas.md](02-aggregate-canvas.md).

## Проекции

| Store | Тип | Обслуживает |
|---|---|---|
| `agents` | ReadModel (key `(product, role)`) | Resolve, CurrentSession, ListByProduct |

## Store: agents

| Поле | Тип | Источник |
|---|---|---|
| `product` | string | AgentRoot |
| `role` | string | AgentRoot |
| `registered` | bool | есть активная SessionBinding |
| `sessionId` | string \| null | SessionBinding |
| `registeredAt` | long \| null | SessionBinding |
| `removed` | bool | `AgentRemoved` |

## Проекционные правила (событие → действие)

| Событие | `agents` |
|---|---|
| `SessionRegistered` | upsert: `registered=true`, `sessionId`, `registeredAt` (замена старой сессии) |
| `SessionDeregistered` | `registered=false`, `sessionId=null` |
| `AgentRemoved` | `removed=true`, `registered=false`, `sessionId=null` |

## Индексы

- `(product, role)` — первичный ключ/поиск.
- `product` — список агентов продукта.

## Вне скоупа

- История регистраций (кто был за тегом раньше) — открытый вопрос BC-Agents (аудит);
  решается отдельно, этой MV нет.
