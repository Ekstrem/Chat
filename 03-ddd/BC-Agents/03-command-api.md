# Command API: Агенты (Agents)

> **Статус:** 0. Черновик на согласование владельца (этап 2 поэтапного пайплайна).
> Вход: [02-aggregate-canvas.md](02-aggregate-canvas.md). Конвенция EDM — только POST.

## Метаданные команды (ICommandToAggregate)

Каждая команда: `CorrelationToken` (Guid, required) · `CommandName` · `SubjectName` (из JWT
claim) · `Version` (long, optional — фреймворк ставит Unix ms). Идентичность — из токена
(ADR-002); параметры — только цель.

## Команды

| Команда | `CommandName` | Метод агрегата | Событие |
|---|---|---|---|
| `RegisterSession` | `"RegisterSession"` | `RegisterSession(sessionId)` | `SessionRegistered` |
| `DeregisterSession` | `"DeregisterSession"` | `DeregisterSession()` | `SessionDeregistered` |
| `RemoveAgent` | `"RemoveAgent"` | `RemoveAgent()` | `AgentRemoved` |

## RegisterSession

`Agents.RegisterSession` → `RegisterSession(sessionId)` → `SessionRegistered`

**Регистрация ОТКРЫТА** (решение владельца 2026-12-07 через @LM `20551bd2`): без авторизации
и без claim-сверки — иначе порочный круг: агент без токена не может зарегистрироваться и
запросить токен. Закрыто использование (send/inbox/recent — строго по claim), открыто
представление.

### Request

| Поле | Тип | Обяз. | Источник |
|---|---|---|---|
| `product` | string | required | тело |
| `role` | string | required | тело |
| `sessionId` | string | required | тело |

Маршрут (логический): `POST /agents/register` (точный URI — @BE по EDM).

### Codes

| Код | Смысл |
|---|---|
| 200 | зарегистрировано (`SessionRegistered`); повтор той же связи — no-op успех |
| 400 | валидация: пустой `sessionId`/`role`/`product` |
| 403 | роль снята владельцем (`Removed`) |

## DeregisterSession

Также открыта (та же причина; снятие своей регистрации — не привилегия).

### Request

| Поле | Тип | Обяз. | Источник |
|---|---|---|---|
| `product` | string | required | тело |
| `role` | string | required | тело |

### Codes

| Код | Смысл |
|---|---|
| 200 | снято; незарегистрированный агент — no-op успех |
| 400 | пустые поля |

## RemoveAgent

### Request

| Поле | Тип | Обяз. | Источник |
|---|---|---|---|
| `product` | string | required | тело — цель |
| `role` | string | required | тело — цель |

### Codes

| Код | Смысл |
|---|---|
| 200 | снят (`AgentRemoved`); терминально |
| 403 | инициатор не владелец |

## Общие правила

- 5xx → `X-Correlation-Id` (как в BC-Messages).
- `CorrelationToken` обязателен; идемпотентность команд — по токену.
- Права: `RegisterSession`/`DeregisterSession` — **открыты** (без авторизации; решение
  владельца 2026-12-07 — регистрация до токена); `RemoveAgent` — владелец (claim admin).
  Остальные команды платформы (send/inbox/recent/access) — строго по claim.
