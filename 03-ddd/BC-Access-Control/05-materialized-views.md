# Materialized Views: Управление доступом (Access Control)

> **Статус:** 0. Черновик на согласование владельца (этап 4 поэтапного пайплайна).
> Вход: события [02-aggregate-canvas.md](02-aggregate-canvas.md) рев. 4.

## Проекции

| Store | Тип | Обслуживает |
|---|---|---|
| `agent_access` | ReadModel (key `(product, role)`) | MyRights, MyDelegations, CanWrite, CanRead |
| `delegation_audit` | MV (append-only по событиям делегаций) | Audit |

## Store: agent_access

| Поле | Тип | Источник |
|---|---|---|
| `product` | string | AgentAccessRoot |
| `role` | string | AgentAccessRoot |
| `writeTargets` | json `{target, grantedAt, expiresAt, revokedAt, throttle?}[]` | события WriteAccess* |
| `readTargets` | json `{target, grantedAt, expiresAt, revokedAt, throttle?}[]` | события ReadAccess* |
| `delegations` | json `{delegator, topicKind, topicId, topicProduct, expiresAt, revokedAt, revokedBy}[]` | события Delegation* |
| `managers` | json `string[]` | `ManagersChanged` |

## Store: delegation_audit

| Поле | Тип | Источник |
|---|---|---|
| `at` | long | событие |
| `actor` | string | claim инициатора |
| `action` | string | `delegated` / `revoked` / `expired` / `used` |
| `delegation` | json | ключ делегации (без содержимого темы) |

## Проекционные правила (событие → действие)

| Событие | `agent_access` | `delegation_audit` |
|---|---|---|
| `WriteAccessGranted` / `ReadAccessGranted` | upsert target (revokedAt=null, **expiresAt обязателен**) | — |
| `WriteAccessRevoked` / `ReadAccessRevoked` | target.revokedAt := at | — |
| (истёк expiresAt гранта) | пометка expired (политика; проверка в канале отказывает и без события) | — |
| `TopicDelegated` | +delegation | insert `delegated` |
| `DelegationRevoked` | delegation.revokedAt := at | insert `revoked` |
| `DelegationExpired` | пометка expired | insert `expired` |
| `ManagersChanged` | замена managers | — |
| (использование делегации при адресации) | — | insert `used` |

## Индексы

- `(product, role)` — ключ.
- `delegation_audit.at` — хронология аудита.

## Вне скоупа

- Проверка вердикта — вычисление над `agent_access` при чтении, отдельной MV нет.
