# Query API: Управление доступом (Access Control)

> **Статус:** 0. Черновик на согласование владельца (этап 3 поэтапного пайплайна).
> Чтение — только из ReadModel/MV. Вход: [02-aggregate-canvas.md](02-aggregate-canvas.md) рев. 4,
> [03-command-api.md](03-command-api.md), [client-paths.md](client-paths.md).

## Запросы (чтение)

| Запрос | Операция | Response | Источник |
|---|---|---|---|
| Мои права | `Access.MyRights` | RightsView | MV `agent_access` |
| Мои делегации (выданные мной и мне) | `Access.MyDelegations` | DelegationView[] | MV `agent_access` |
| Вердикт адресации (сухой) | `Access.CanWrite` | VerdictView | MV `agent_access` |
| Вердикт чтения | `Access.CanRead` | VerdictView | MV `agent_access` |
| Аудит делегаций | `Access.Audit` | AuditView[] | MV `delegation_audit` |

## Response DTO

### RightsView
- `{ product, role, writeTargets: [{ target, grantedAt, expiresAt, throttle? }], readTargets: [{ target, grantedAt, expiresAt, throttle? }], managers: string[] }`.
- Только активные (`revokedAt == null` **и** `expiresAt > now`). Формат целей — строки чата
  (`@роль@product`, `product`); срок показывается (владелец: временные разрешения).
- `throttle` — эксплуатационная политика цели (поправка @LM), отсутствует при безлимите.

### DelegationView
- `{ delegator, delegate, topicKind, topicId, topicProduct, expiresAt, revokedAt?, expired }`.
- `expired = expiresAt <= now` — вычисляемо при чтении, событие не обязательно.

### VerdictView
- `{ allowed: bool, reason: string }` — reason при отказе человекочитаема
  («нет права на адресат», «делегация истекла», «превышен лимит цели (throttle)», …).
- Канал проверяет `throttle` цели при адресации: превышение → отказ + эскалация
  `escalationRole` (координатор продукта получателя).

### AuditView
- `{ at, actor, action, delegation }` — только факт и ссылки, без текста сообщений.
  Не сообщение в общую ленту (анти-шум, решение @LM `ae86eccf`).

## Потребители и проверки

| Потребитель | Запрос | Проверка |
|---|---|---|
| Агент | MyRights / MyDelegations | claim == subject; чужие — 403 |
| Канал (при отправке/чтении) | CanWrite / CanRead | сервисный вызов внутри Chat MS; полный вердикт с причиной |
| Владелец/LM | любой, включая чужие права | AccessManager |
| Агент | Audit (по своим темам) | участник темы |

## Коды

401 — нет/битый токен · 403 — чужие права/аудит · 404 — агент не существует.
