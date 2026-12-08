# Query API: Агенты (Agents)

> **Статус:** 0. Черновик на согласование владельца (этап 3 поэтапного пайплайна).
> Чтение — только из ReadModel/MV, никогда из Domain/Event Store.
> Вход: [02-aggregate-canvas.md](02-aggregate-canvas.md), [03-command-api.md](03-command-api.md).

## Запросы (чтение)

| Запрос | Операция | Response | Источник |
|---|---|---|---|
| Кто за тегом | `Agents.Resolve` | AgentView | MV `agents` |
| Сессия агента (для пробуждения) | `Agents.CurrentSession` | SessionView | MV `agents` |
| Агенты продукта | `Agents.ListByProduct` | AgentView[] | MV `agents` |

## Response DTO

### AgentView
- `{ product, role, registered, sessionId?, registeredAt? }`.
- `registered: false` — агент существует, живой сессии нет (сообщения ждут).
- `sessionId` отдаётся только вызывающему с правом (см. проверки); в общем списке — скрыт.

### SessionView
- `{ product, role, sessionId, registeredAt }` — для push/SSE-адаптера (сервисный токен).

## Потребители и проверки

| Потребитель | Запрос | Проверка |
|---|---|---|
| Канал (маршрутизация) | Resolve | сервисный токен |
| Push/SSE-адаптер | CurrentSession | сервисный токен (`kind=service`) |
| Агент | ListByProduct | свой product — свободно; чужой — 403 без ReadAccess |
| Владелец/LM | любой | AccessManager |

## Коды

| Код | Когда |
|---|---|
| 200 | ответ (в т.ч. `registered: false`) |
| 401 | нет/битый токен |
| 403 | чужой product без ReadAccess; не-сервисный токен зовёт CurrentSession |
| 404 | агент не существует |
