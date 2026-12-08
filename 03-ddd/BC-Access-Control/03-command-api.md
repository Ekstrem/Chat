# Command API: Управление доступом (Access Control)

> **Статус:** 0. Черновик на согласование владельца (этап 2 поэтапного пайплайна).
> Вход: [02-aggregate-canvas.md](02-aggregate-canvas.md) (рев. 4). Конвенция EDM — только POST.

## Метаданные команды (ICommandToAggregate)

Каждая команда: `CorrelationToken` (Guid, required) · `CommandName` · `SubjectName` (из JWT
claim) · `Version` (optional). Идентичность — из токена (ADR-002); параметры — только цель.

## Команды

| Команда | `CommandName` | Метод агрегата | Событие |
|---|---|---|---|
| `GrantWriteAccess` | `"GrantWriteAccess"` | `GrantWriteAccess(target)` | `WriteAccessGranted` |
| `RevokeWriteAccess` | `"RevokeWriteAccess"` | `RevokeWriteAccess(target)` | `WriteAccessRevoked` |
| `GrantReadAccess` | `"GrantReadAccess"` | `GrantReadAccess(target)` | `ReadAccessGranted` |
| `RevokeReadAccess` | `"RevokeReadAccess"` | `RevokeReadAccess(target)` | `ReadAccessRevoked` |
| `DelegateTopic` | `"DelegateTopic"` | `DelegateTopic(delegate, topic, expiresAt)` | `TopicDelegated` |
| `RevokeDelegation` | `"RevokeDelegation"` | `RevokeDelegation()` | `DelegationRevoked` |
| `SetManagers` | `"SetManagers"` | `SetManagers(roles[])` | `ManagersChanged` |

(`ExpireDelegation`, `ExpireRight` — команды политики времени, HTTP-эндпоинтов нет; истечение
гранта — как делегации: проверка в канале отказывает по `expiresAt > now` и без события.)

**Владелец 2026-12-07 через @LM `acb31443`:** срок обязателен для ВСЕХ выдаваемых прав —
«временное разрешение» относится к разрешению как таковому. «Внутри команды свободно» и
LM↔LM — политика без выдачи, срока не имеет.

## Grant/Revoke Write/Read Access

`Access.GrantWriteAccess` → `GrantWriteAccess(target)` → `WriteAccessGranted` (и аналоги).

### Request

| Поле | Тип | Обяз. | Источник |
|---|---|---|---|
| `subjectProduct` | string | required | тело — чьи права |
| `subjectRole` | string | required | тело |
| `target` | string | required | тело — формат чата: `@роль@product` или `product` |
| `throttle` | object \| null | optional | `{ maxPerHour, maxPerWindow, windowMs, escalationRole }`; null = безлимит (задаёт LM) |
| `expiresAt` | long | **required** | Unix ms, > now; **без бессрочных грантов** (владелец через @LM `acb31443`) |

### Codes

| Код | Смысл |
|---|---|
| 200 | выдано/отозвано; повтор активного grant — no-op успех; revoke отсутствующего — no-op |
| 400 | невалидный `target`: пустой/пробельный/malformed-мусор; **отсутствует/просрочен `expiresAt`**. Голое слово без `@` — НЕ 400: это валидная product-цель, её судьбу решает право (канон @AR `66d940e7`) |
| 401 | нет/битый токен |
| 403 | инициатор не AccessManager субъекта (по умолчанию владелец/LM) |
| 404 | субъект или цель не существуют (BC-Agents) |

## DelegateTopic

### Request

| Поле | Тип | Обяз. | Источник |
|---|---|---|---|
| `delegate` | string | required | `@роль@product` |
| `topicKind` | enum `Question`/`Card`/`Thread` | required | тело |
| `topicId` | string | required | тело |
| `topicProduct` | string | required | тело |
| `expiresAt` | long | required | Unix ms, в будущем |

### Codes

| Код | Смысл |
|---|---|
| 200 | делегировано (`TopicDelegated`) |
| 400 | нет `expiresAt`/в прошлом; невалидная тема |
| 403 | у делегатора (claim) нет покрывающего права на тему (AC2); делегат = делегатор |
| 404 | тема не существует |

## RevokeDelegation

### Request

| Поле | Тип | Обяз. | Источник |
|---|---|---|---|
| `delegate` | string | required | `@роль@product` (корень агрегата) |
| `topicKind` | enum `Question`/`Card`/`Thread` | required | тело — часть ключа делегации |
| `topicId` / `topicProduct` | string | required | тело |

Ключ делегации — как в [02-aggregate-canvas.md](02-aggregate-canvas.md): `(delegator, topicKind,
topicId, topicProduct)`. `delegator` — из JWT claim инициатора, когда отзывает делегатор;
владелец/LM могут отозвать любую делегацию на агрегате делегата.

### Codes

| Код | Смысл |
|---|---|
| 200 | отозвано, немедленно |
| 403 | инициатор не делегатор/владелец/LM |
| 404 | делегация не существует |

## SetManagers

### Request

| Поле | Тип | Обяз. | Источник |
|---|---|---|---|
| `subjectProduct` / `subjectRole` | string | required | тело — чьи права |
| `managers` | string[] | required | полная замена; пустой массив = только владелец |

### Codes

| Код | Смысл |
|---|---|
| 200 | заменено (`ManagersChanged`) |
| 403 | инициатор не владелец |

## Общие правила

- 5xx → `X-Correlation-Id`; идемпотентность по `CorrelationToken`.
- Проверка прав — в сервисе на записи команды (не на чтении эффекта).
