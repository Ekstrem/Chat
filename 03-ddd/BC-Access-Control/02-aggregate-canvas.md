# Aggregate Design Canvas: AgentAccess — права агента (BC-Управление доступом)

> **Bounded Context:** Управление доступом — см. [01-context-canvas.md](01-context-canvas.md)
> **Статус:** 0. Черновик на ревью владельца (реализация — только после согласования).
> **Дата:** 2026-12-03 · **Автор:** @AR
> **Ревизия 4 (владелец):** цель доступа — **одна строка в формате чата** (`@роль@product`
> или `product`); отдельные `scopeKind`/`scopeProduct`/`scopeRole` убраны.
> **Ревизия 3 (владелец):** вместо `AccessRight` с `kind` — две VO-коллекции **WriteAccess**
> (кому можно писать) и **ReadAccess** (что можно читать); в них — цели.
> **Ревизия 2 (владелец):** корень агрегата — **агент**; права — объекты-значения внутри
> агрегата; кто управляет правами — тоже VO. Заменяет ревизию 1 (агрегаты Grant/Delegation).
> Модель принята @LM как PO (`b165340c`) по ответу @AR `b16fd335`; структура агрегата изменена
> по решению владельца 2026-12-03.

## 1. Name (Имя)

- **Имя:** AgentAccess — права агента `(product, role)`.
- **Создаётся когда:** агенту впервые выдают право, делегируют тему или назначают управляющих.
- **Завершается когда:** владелец снимает агента из продукта (права перестают действовать,
  записи остаются в истории).

## 2. Description (Описание)

Агрегат — все права и делегации **одного агента** в одном месте. Корень — плоская идентичность
агента; всё содержимое — объекты-значения: постоянные права, делегации на тему, управляющие
правами. Проверка адресации/чтения в канале читает этот агрегат (через кэш с инвалидацией по
событиям).

| Entity/VO              | Атрибут                   | Тип                             | Кард. | Обяз. | Инвариант                                              |
| ---------------------- | ------------------------- | ------------------------------- | ----- | ----- | ------------------------------------------------------ |
| AgentAccessRoot (AR)   | `product`                 | string                          | 1     | да    | агент существует (BC-Agents)                           |
| AgentAccessRoot (AR)   | `role`                    | string                          | 1     | да    | —                                                      |
| WriteAccess (VO)       | `targets[]`               | AccessTarget                    | 0..n  | —     | кому можно писать; формат — как в `to` чата            |
| ReadAccess (VO)        | `targets[]`               | AccessTarget                    | 0..n  | —     | что можно читать; тот же формат                        |
| AccessTarget (элемент) | `target`                  | string                          | 1     | —     | `@роль@product` (агент) или `product` (лента/все роли) |
| AccessTarget (элемент) | `grantedAt`               | long                            | 1     | —     | —                                                      |
| AccessTarget (элемент) | `expiresAt`               | long                            | 1     | да    | > grantedAt; **без бессрочных** (владелец 2026-12-07 через @LM `acb31443`) |
| AccessTarget (элемент) | `revokedAt`               | long \| null                    | 0..1  | нет   | null = активно (пока не истёк)                         |
| AccessTarget (элемент) | `throttle`                | Throttle \| null                | 0..1  | нет   | лимиты цели; null = безлимит (поправка @LM `c1e937b0`) |
| Throttle (VO)          | `maxPerHour`              | int                             | 1     | —     | потолок входящих реплик цели за час                    |
| Throttle (VO)          | `maxPerWindow`            | int                             | 1     | —     | кругов одной пары за окно                              |
| Throttle (VO)          | `windowMs`                | long                            | 1     | —     | длина окна                                             |
| Throttle (VO)          | `escalationRole`          | string                          | 1     | —     | координатор продукта получателя (при превышении)       |
| TopicDelegation (VO)   | `delegator`               | string                          | 0..n  | —     | `@роль@product`; делегирует только своё право          |
| TopicDelegation (VO)   | `topicKind`               | enum `Question`/`Card`/`Thread` | 0..n  | —     | —                                                      |
| TopicDelegation (VO)   | `topicId`                 | string                          | 0..n  | —     | ссылка на существующий артефакт                        |
| TopicDelegation (VO)   | `topicProduct`            | string                          | 0..n  | —     | —                                                      |
| TopicDelegation (VO)   | `expiresAt`               | long                            | 0..n  | —     | > grantedAt; без бессрочных                            |
| TopicDelegation (VO)   | `revokedAt` / `revokedBy` | long / string \| null           | 0..n  | нет   | отзывают делегатор, владелец, LM                       |
| AccessManager (VO)     | `managerRole`             | string                          | 1..n  | да    | кто управляет правами этого агента                     |
| AccessManager (VO)     | `since`                   | long                            | 1..n  | —     | —                                                      |

### Формат цели — как в чате

Цель — **одна строка в формате адресации канала** (контракт Addressee), ничего нового учить
не нужно:

| Запись | Смысл |
|---|---|
| `@DO@XDiary` | агент: писать ему / читать его инбокс |
| `XDiary` | продукт: лента (для read) или все роли продукта (для write) |

Правило чтения записи — то же, что в `to`: `@` = агент, без `@` = продукт. Проверка адресации
в канале: `to='@LM@Chat'` ищется в `WriteAccess.targets` как есть; короткая форма раскрывается
тем же правилом, что при отправке.

**Throttle — эксплуатационная политика, не доменное право** (@LM `c1e937b0`): значения задаёт
LM при grant; канал проверяет при адресации, превышение → эскалация `escalationRole`
(координатор продукта получателя). Существующая политика push-моста
([BC-Messages/02](../BC-Messages/02-aggregate-canvas.md) §5) переносится сюда: лимит живёт
у права, не в конфиге плагина.

Цель внутри коллекции идентифицируется строкой; делегация — `(delegator, topicKind, topicId,
topicProduct)`. Дублей в списках нет.

## 3. State Transitions (Переходы)

Агрегат не имеет жизненного цикла состояний — это набор VO, меняющийся командами:

| Переход (команда) | Эффект |
|---|---|
| `GrantWriteAccess` / `GrantReadAccess` | +target в соответствующую коллекцию (no-op при существующем активном) |
| `RevokeWriteAccess` / `RevokeReadAccess` | target.revokedAt := now (немедленно) |
| `DelegateTopic` | +TopicDelegation |
| `RevokeDelegation` | TopicDelegation.revokedAt := now (немедленно) |
| ExpireDelegation → ExpireRight | пометка по времени: expiresAt прошёл (политика; проверка в канале и так откажет) |
| SetManagers | замена **дополнительного** списка AccessManager; базовые (владелец, LM@product субъекта) неубираемы |

## 4. Enforced Invariants (Обязательные инварианты)

| # | Инвариант | Проверка |
|---|---|---|
| AC1 | Выдаёт/отзывает права только AccessManager агента: **базовые — владелец и LM@product субъекта (ВСЕГДА, не заменяются списком)**; AccessManager[] — дополнительные менеджеры. SetManagers меняет только дополнительный список (канон @AR `e44d9297`, уточнение к дрейфу кода от модели) | все команды прав |
| AC2 | Делегирует только своё право: у делегатора есть покрывающее право на тему | `DelegateTopic` |
| AC3 | `expiresAt` обязателен для **прав, выданных после контракта** (владелец: «временное
разрешение»); **унаследованные без срока (legacy, expiresAt=0) — неактивны по AC6 и не
блокируют новые команды**, заменяются при перевыдаче (уточнение @LM `301e7a38` к фиксу
`4bc083b`; backfill покрывает только ReadModel — Event Store хранит историю как есть) | `Grant*`/`DelegateTopic` |
| AC4 | Отозвать делегацию могут делегатор, владелец или LM | `RevokeDelegation` |
| AC5 | Дублей VO нет: повторный grant активной цели / той же делегации — no-op; **историческая (отозванная/истёкшая) запись — одна на target и ЗАМЕНЯЕТСЯ новой при re-grant** (новые grantedAt/expiresAt, revokedAt=null) — не копится и не блокирует выдачу (канон @AR `86512d2b`, @LM `5b83230e`) | `GrantWriteAccess`/`GrantReadAccess`/`DelegateTopic` |
| AC6 | Просроченное/отозванное не действует: проверка читает только `revokedAt == null` **И** `expiresAt > now` | при чтении |
| AC7 | LM↔LM не требует права (мета-канал координации — политика, не данные) | проверка в канале |

## 5. Corrective Policies (Компенсирующие действия)

| Триггер | Действие |
|---|---|
| Часы ≥ `expiresAt` при активной делегации | `ExpireDelegation`; проверка в канале отказывает и без события (AC6) |
| Агент снят (`AgentRemoved` из BC-Agents) | все его права/делегации перестают пропускать (субъект не существует) |
| Команда (product) заархивирована | scope этой команды не пропускает |
| Делегация использована в адресации | запись в аудит чата: «делегат пишет по делегации X» |

## 6. Handled Commands (Обрабатываемые команды)

| Команда | Входные VO | Инициатор | Событие |
|---|---|---|---|
| `GrantWriteAccess(scope…)` | AccessTarget | владелец/LM (AccessManager) | `WriteAccessGranted` |
| `RevokeWriteAccess(scope…)` | ключ цели | владелец/LM | `WriteAccessRevoked` |
| `GrantReadAccess(scope…)` | AccessTarget | владелец/LM (AccessManager) | `ReadAccessGranted` |
| `RevokeReadAccess(scope…)` | ключ цели | владелец/LM | `ReadAccessRevoked` |
| `DelegateTopic(delegate, topic, expiresAt)` | TopicDelegation | делегатор | `TopicDelegated` |
| `RevokeDelegation()` | ключ делегации | делегатор/владелец/LM | `DelegationRevoked` |
| `ExpireDelegation()` | ключ делегации | политика времени | `DelegationExpired` |
| `SetManagers(roles[])` | AccessManager[] | владелец | `ManagersChanged` |

## 7. Created Events (Порождаемые события)

`WriteAccessGranted`, `WriteAccessRevoked`, `ReadAccessGranted`, `ReadAccessRevoked`,
`TopicDelegated`, `DelegationRevoked`, `DelegationExpired`,
`ManagersChanged` — все с `(product, role)` агента и actor из JWT claim. Канал инвалидирует
кэш прав по этим событиям: **отзыв действует немедленно** (главный аргумент против прав
в JWT-claims, модель BC-Access-Control §8в).

## 8. Throughput (Пропускная способность)

Записи редки (выдача/отзыв/делегирование); **чтение горячее** — на каждую адресацию и чтение.
Кэш в канале с инвалидацией по событиям.

## 9. Size (Размер)

Единицы–десятки событий на агента. FullEventSourcing, снапшоты не нужны.

## Границы

**Внутри:** права агента, делегации, управляющие. **Снаружи:** идентичность и сессии
(BC-Agents), запись/чтение сообщений (BC-Messages), содержимое тем (внешние артефакты),
выпуск JWT (ADR-002).
